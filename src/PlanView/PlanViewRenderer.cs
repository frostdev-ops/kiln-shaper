using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.PlanView;

/// <summary>Minimal 2D overlay drawing seam for Plan View so every projected cube, face highlight, cursor badge,
/// selection outline and exit bar is unit-testable without a Vulkan overlay.</summary>
public interface IPlanDrawSink
{
    void Line(Vector2 a, Vector2 b, Color color, float thickness = 1.5f);
    void Rect(float x0, float y0, float x1, float y1, Color color, float thickness = 1.5f, float rounding = 0);
    void FillRect(float x0, float y0, float x1, float y1, Color color, float rounding = 0);
    void FillPolygon(ReadOnlySpan<Vector2> points, Color color);
    void Circle(float x, float y, float radius, Color color, float thickness = 1.5f, int segments = 24);
    void FillCircle(float x, float y, float radius, Color color, int segments = 20);
    void Text(float x, float y, string text, Color color, float size, TextAlign align = TextAlign.Left, TextStyle style = TextStyle.Shadow, bool middle = false);
    float MeasureTextWidth(string text, float size);
}

/// <summary>Production <see cref="IPlanDrawSink"/> backed by Kiln's <see cref="RenderDraw"/>.</summary>
[ClientOnly]
internal sealed class RenderDrawPlanSink(RenderDraw draw) : IPlanDrawSink
{
    public void Line(Vector2 a, Vector2 b, Color color, float thickness = 1.5f) => draw.Line(a, b, color, thickness);
    public void Rect(float x0, float y0, float x1, float y1, Color color, float thickness = 1.5f, float rounding = 0) => draw.Rect(x0, y0, x1, y1, color, thickness, rounding);
    public void FillRect(float x0, float y0, float x1, float y1, Color color, float rounding = 0) => draw.FillRect(x0, y0, x1, y1, color, rounding);
    public void FillPolygon(ReadOnlySpan<Vector2> points, Color color) => draw.FillPolygon(points, color);
    public void Circle(float x, float y, float radius, Color color, float thickness = 1.5f, int segments = 24) => draw.Circle(x, y, radius, color, thickness, segments);
    public void FillCircle(float x, float y, float radius, Color color, int segments = 20) => draw.FillCircle(x, y, radius, color, segments);
    public void Text(float x, float y, string text, Color color, float size, TextAlign align = TextAlign.Left, TextStyle style = TextStyle.Shadow, bool middle = false) =>
        draw.Text(x, y, text, color, size, align, style, middle);
    public float MeasureTextWidth(string text, float size) => draw.MeasureText(text, size).Width;
}

/// <summary>Laid-out surface-pixel rectangles of Plan View's top header bar (used for both drawing and UI click/edge-pan exclusion).</summary>
public readonly record struct PlanTopBarLayout(
    PlanRect Bar,
    PlanRect ExitButton,
    PlanRect CenterButton,
    PlanRect EdgePanButton,
    float TitleX,
    float HeightX,
    float MidY,
    float Unit)
{
    /// <summary>Kiln's Text size the bar was laid out for (its words' sizes are times this).</summary>
    public float TextScale { get; init; } = 1;

    /// <summary>The words it was laid out for: drawn as measured, not put together again each frame.</summary>
    internal string Title { get; init; } = "";
    internal string Height { get; init; } = "";
    internal string Center { get; init; } = "";
    internal string EdgePan { get; init; } = "";
    internal string Exit { get; init; } = "";
}

/// <summary>The words beside the cursor, wrapped once and kept until the target, the text size or the room changes. Render
/// thread.</summary>
internal sealed class PlanPill
{
    /// <summary>The widest a line gets, in HUD units at 100 % text, before the words wrap.</summary>
    public const float MaxLine = 360f;

    private PlanTargetSnapshot? target;
    private double air;
    private string? text, laid;
    private float size, room;

    public IReadOnlyList<string> Lines { get; private set; } = [];
    public float Width { get; private set; }

    /// <summary>What the pill says about <paramref name="shown"/>; null for nothing.</summary>
    public string? Say(PlanTargetSnapshot shown, double airDistance)
    {
        if (ReferenceEquals(target, shown) && air == airDistance) return text;
        (target, air) = (shown, airDistance);
        string? said = shown.IsBlocked && !string.IsNullOrWhiteSpace(shown.Reason)
            ? shown.Reason
            : shown.Kind switch
            {
                PlanTargetKind.Surface => PlanViewText.CursorSurface(),
                PlanTargetKind.OutsideFace => PlanViewText.CursorOutsideFace(),
                PlanTargetKind.Air => PlanViewText.CursorAir(airDistance),
                _ => shown.Reason,
            };
        return text = string.IsNullOrWhiteSpace(said) ? null : said;
    }

    public void Lay(IPlanDrawSink sink, string words, float textSize, float widest)
    {
        if (words == laid && textSize == size && widest == room) return;
        (laid, size, room) = (words, textSize, widest);
        (float Width, float Height) Measure(string t, float s) => (sink.MeasureTextWidth(t, s), s * 1.2f);
        var lines = Panel.SidePanelLayout.Wrap(words, textSize, widest, Measure);
        Lines = lines;
        Width = lines.Count == 0 ? 0 : lines.Max(l => sink.MeasureTextWidth(l, textSize));
    }
}

/// <summary>Draws Plan View's cursor targets, selection wireframes and corners on a <see cref="WorldCanvas"/> (the overhead
/// picture that is really drawn, not the player's play camera), and draws the Plan View HUD bar with distinct visual cues for Surface, OutsideFace, Air and blocked/unavailable states.</summary>
public static class PlanViewRenderer
{
    public static readonly Color SurfaceColor = new(255, 215, 90, 240);
    public static readonly Color SurfaceFill = new(255, 215, 90, 58);
    public static readonly Color OutsideFaceColor = new(80, 236, 224, 245);
    public static readonly Color OutsideAnchorColor = new(80, 236, 224, 110);
    public static readonly Color AirColor = new(135, 198, 255, 220);
    public static readonly Color BlockedColor = new(245, 96, 86, 240);
    public static readonly Color BlockedFill = new(245, 96, 86, 52);
    public static readonly Color UnavailableColor = new(215, 162, 92, 220);
    public static readonly Color SelectionColor = new(120, 200, 255, 230);
    public static readonly Color ShapeBoundsColor = new(120, 200, 255, 130);
    public static readonly Color Corner1Color = new(110, 220, 120, 240);
    public static readonly Color Corner2Color = new(90, 160, 255, 240);

    private static readonly Color Slate = new(24, 28, 42, 232);
    private static readonly Color Gold = new(224, 180, 96, 255);
    private static readonly Color Ember = new(236, 120, 44, 255);
    private static readonly Color ChipBg = new(44, 50, 72, 235);
    private static readonly Color ChipHover = new(66, 74, 104, 245);
    private static readonly Color ExitBg = new(186, 68, 44, 235);
    private static readonly Color ExitHover = new(220, 88, 56, 245);
    private static readonly Color Ink = new(255, 248, 234, 255);
    private static readonly Color Sub = new(204, 212, 224, 245);

    /// <summary>Computes the Plan View top bar layout in surface pixels.</summary>
    public static PlanTopBarLayout LayTopBar(
        float surfaceWidth,
        float u,
        string exitKey,
        string focusKey,
        bool edgePanOn,
        int heightMetres,
        Func<string, float, float> measure,
        float textScale = 1)
    {
        if (u <= 0 || !float.IsFinite(u) || surfaceWidth <= 0)
            return default;
        // Kiln's Text size: the words grow, and the bar and its buttons with them (never below their 100 % size).
        float ts = ShaperTextScale.Of(textScale), grow = ShaperTextScale.Grow(ts);

        string title = PlanViewText.BadgeTitle();
        string height = PlanViewText.BadgeHeight(heightMetres);
        string centerText = PlanViewText.BadgeCenter(string.IsNullOrWhiteSpace(focusKey) ? "Home" : focusKey);
        string edgeText = edgePanOn ? PlanViewText.BadgeEdgePanOn() : PlanViewText.BadgeEdgePanOff();
        string exitText = PlanViewText.BadgeExit(string.IsNullOrWhiteSpace(exitKey) ? "F6" : exitKey);

        float textSize = 15f * ts * u;
        float btnSize = 13.5f * ts * u;
        float pad = 12f * u;
        float gap = 10f * u;
        float btnPadX = 10f * u;
        float barH = 38f * grow * u;
        float btnH = 26f * grow * u;

        float wTitle = measure(title, textSize);
        float wHeight = measure(height, btnSize);
        float wCenter = measure(centerText, btnSize) + btnPadX * 2;
        float wEdge = measure(edgeText, btnSize) + btnPadX * 2;
        float wExit = measure(exitText, btnSize) + btnPadX * 2;

        float total = pad + wTitle + gap + wHeight + gap + wCenter + gap + wEdge + gap + wExit + pad;
        if (total > surfaceWidth - 24f * u)
        {
            float fit = MathF.Max(0.4f, (surfaceWidth - 24f * u) / total);
            return LayTopBar(surfaceWidth, u * fit, exitKey, focusKey, edgePanOn, heightMetres, measure, ts);
        }

        float top = 26f * u;
        float x0 = (surfaceWidth - total) * 0.5f;
        float midY = top + barH * 0.5f;
        float btnTop = midY - btnH * 0.5f;

        float x = x0 + pad;
        float titleX = x;
        x += wTitle + gap;
        float heightX = x;
        x += wHeight + gap;
        var centerBtn = new PlanRect(x, btnTop, wCenter, btnH);
        x += wCenter + gap;
        var edgeBtn = new PlanRect(x, btnTop, wEdge, btnH);
        x += wEdge + gap;
        var exitBtn = new PlanRect(x, btnTop, wExit, btnH);

        return new PlanTopBarLayout(
            new PlanRect(x0, top, total, barH),
            exitBtn,
            centerBtn,
            edgeBtn,
            titleX,
            heightX,
            midY,
            u) { TextScale = ts, Title = title, Height = height, Center = centerText, EdgePan = edgeText, Exit = exitText };
    }

    /// <summary>Draws the top Plan View bar with obvious Exit, Center, Edge-Pan and height readout.</summary>
    public static void DrawTopBar(
        IPlanDrawSink sink,
        PlanTopBarLayout layout,
        Vector2? pointer,
        bool edgePanOn)
    {
        if (!layout.Bar.IsValid) return;
        float u = layout.Unit;
        float textSize = 15f * layout.TextScale * u;
        float btnSize = 13.5f * layout.TextScale * u;

        sink.FillRect(layout.Bar.X, layout.Bar.Y, layout.Bar.Right, layout.Bar.Bottom, Slate, 5f * u);
        sink.Rect(layout.Bar.X, layout.Bar.Y, layout.Bar.Right, layout.Bar.Bottom, Gold, 1.5f * u, 5f * u);
        sink.FillRect(layout.Bar.X + 6f * u, layout.Bar.Bottom - 2.5f * u, layout.Bar.Right - 6f * u, layout.Bar.Bottom - 0.5f * u, Ember, u);

        sink.Text(layout.TitleX, layout.MidY, layout.Title, Ink, textSize, TextAlign.Left, TextStyle.Shadow, middle: true);
        sink.Text(layout.HeightX, layout.MidY, layout.Height, Sub, btnSize, TextAlign.Left, TextStyle.Shadow, middle: true);

        DrawChip(sink, layout.CenterButton, layout.Center,
            pointer is { } p1 && layout.CenterButton.Contains(p1) ? ChipHover : ChipBg, Gold, Ink, btnSize, u);

        DrawChip(sink, layout.EdgePanButton, layout.EdgePan,
            pointer is { } p2 && layout.EdgePanButton.Contains(p2) ? ChipHover : ChipBg, edgePanOn ? OutsideFaceColor : Sub, Ink, btnSize, u);

        DrawChip(sink, layout.ExitButton, layout.Exit,
            pointer is { } p3 && layout.ExitButton.Contains(p3) ? ExitHover : ExitBg, Gold, Ink, btnSize, u);
    }

    /// <summary>Draws the player's current selection, in its own shape, and its two corners. <paramref name="curve"/>: a curve
    /// selection's path (<see cref="CurveDisplay.Of"/>, worked out once per selection). <paramref name="pop1"/>, <paramref name="pop2"/>: how
    /// much bigger a corner's mark is right after it was set.</summary>
    internal static void DrawSelection(WorldCanvas world, IPlanDrawSink sink, ShaperGrid grid, ShaperSelectionState selection, CurveDisplay? curve, float u,
        float pop1 = 0, float pop2 = 0, bool showBlockGrid = false, bool snapToFace = false)
    {
        var memory = default(BlockGrid.StepMemory);
        DrawSelection(world, sink, grid, selection, curve, u, pop1, pop2, showBlockGrid, snapToFace, ref memory);
    }

    /// <inheritdoc cref="DrawSelection(WorldCanvas, IPlanDrawSink, ShaperGrid, ShaperSelectionState, CurveDisplay?, float, float, float, bool, bool)"/>
    internal static void DrawSelection(WorldCanvas world, IPlanDrawSink sink, ShaperGrid grid, ShaperSelectionState selection, CurveDisplay? curve, float u,
        float pop1, float pop2, bool showBlockGrid, bool snapToFace, ref BlockGrid.StepMemory gridStep)
    {
        if (curve is not null)
        {
            gridStep.Reset();
            for (int i = 1; i < curve.Line.Count; i++)
                world.Line(curve.Line[i - 1], curve.Line[i], SelectionColor, 2f * u);
            foreach (var rail in curve.Rails)
                for (int i = 1; i < rail.Count; i++)
                    world.Line(rail[i - 1], rail[i], ShapeBoundsColor, 1.4f * u);
            for (int i = 0; i < curve.Points.Count; i++)
                DrawDiamond(world, sink, curve.Points[i], i == 0 ? Corner1Color : SelectionColor, 6f * u);
        }
        else if (selection.Selection is { } sel)
        {
            if (showBlockGrid && sel.Shape != SelectionShape.Curve)
            {
                world.Eye(out var eye);
                BlockGrid.Draw(world, grid, sel.Bounds, eye, walls: false, snapToFace, ref gridStep);
            }
            else gridStep.Reset();
            var (min, max) = grid.Corners(sel.Bounds);
            float line = MathF.Max(1.5f, 1.8f * u);
            world.Box(min, max, sel.Shape == SelectionShape.Cuboid ? SelectionColor : ShapeBoundsColor, line);
            // A sphere, cylinder or outline shows its own shape inside the box of the cells it spans, as in the normal view.
            if (sel.Shape != SelectionShape.Cuboid) AimDrawer.DrawShape(world, grid, sel, SelectionColor, line);
        }
        else gridStep.Reset();

        if (selection.Pos1 is { } p1)
            DrawDiamond(world, sink, grid.CenterOf(p1), Corner1Color, (7f + pop1) * u);
        if (selection.Pos2 is { } p2 && world.ToScreen(grid.CenterOf(p2), out var s))
        {
            float r = (7f + pop2) * u;
            sink.FillRect(s.X - r, s.Y - r, s.X + r, s.Y + r, Corner2Color);
        }
    }

    /// <summary>The path a held curve sweep has recorded so far.</summary>
    internal static void DrawSweep(WorldCanvas world, ShaperGrid grid, IReadOnlyList<CellPos> sweep, float u)
    {
        int stride = Math.Max(1, sweep.Count / CurveDisplay.MaxSegments);
        var last = grid.CenterOf(sweep[0]);
        for (int i = 1; i < sweep.Count; i = i == sweep.Count - 1 ? sweep.Count : Math.Min(i + stride, sweep.Count - 1))
        {
            var next = grid.CenterOf(sweep[i]);
            world.Line(last, next, TargetLook.Gold, 2f * u);
            last = next;
        }
    }

    /// <summary>Draws the aimed cell in the colour of what it is (surface, outside face, air, blocked). Not while a brush is in
    /// hand: a brush shows its ring, never a box on the aimed cell.</summary>
    internal static void DrawTargetCell(WorldCanvas world, IPlanDrawSink sink, ShaperGrid grid, PlanTargetSnapshot target, float u)
    {
        if (!target.HasWorldTarget) return;
        float line = MathF.Max(1.5f, 1.8f * u);
        var min = grid.CornerOf(target.Cell);
        var max = grid.CornerOf(new CellPos(target.Cell.X + 1, target.Cell.Y + 1, target.Cell.Z + 1));
        if (target.IsBlocked)
        {
            world.Box(min, max, BlockedColor, line * 1.2f);
            DrawFaceQuad(world, sink, min, max, target.Normal, BlockedFill);
            return;
        }
        switch (target.Kind)
        {
            case PlanTargetKind.Surface:
                world.Box(min, max, SurfaceColor, line * 1.15f);
                DrawFaceQuad(world, sink, min, max, target.Normal, SurfaceFill);
                break;

            case PlanTargetKind.OutsideFace:
                // Distinct outside-face indicator: cyan placement cell + subtle anchor face on solid cell + normal arrow.
                world.Box(min, max, OutsideFaceColor, line * 1.15f);
                if (target.SolidCell is { } solid)
                {
                    var sMin = grid.CornerOf(solid);
                    var sMax = grid.CornerOf(new CellPos(solid.X + 1, solid.Y + 1, solid.Z + 1));
                    DrawFaceQuad(world, sink, sMin, sMax, target.Normal, OutsideAnchorColor);
                    world.Line(FaceCenter(sMin, sMax, target.Normal), grid.CenterOf(target.Cell), OutsideFaceColor, line * 1.2f);
                }
                break;

            case PlanTargetKind.Air:
                // Distinct air indicator: sky-blue box + inner center diamond marker.
                world.Box(min, max, AirColor, line);
                DrawDiamond(world, sink, grid.CenterOf(target.Cell), AirColor, 6f * u);
                break;
        }
    }

    /// <summary>Draws the ring at the pointer and the pill that says what it points at, or why nothing can be done there.
    /// <paramref name="onlyWhyNot"/>: only the latter, because the tool shows by itself what a click does (a brush's ring, the preview).</summary>
    internal static void DrawPointer(IPlanDrawSink sink, PlanViewport viewport, PlanTargetSnapshot target, Vector2? pointer, double airDistance,
        PlanPill pill, float u, float textScale, bool onlyWhyNot = false)
    {
        // The ring is the pointer: it never waits for the server.
        if (pointer is not { } px || !viewport.Rect.Contains(px)) return;

        Color ringColor = target.IsBlocked
            ? (target.Block is PlanBlockReason.OutOfReach or PlanBlockReason.Protected ? BlockedColor : UnavailableColor)
            : target.Kind switch
            {
                PlanTargetKind.Surface => SurfaceColor,
                PlanTargetKind.OutsideFace => OutsideFaceColor,
                PlanTargetKind.Air => AirColor,
                _ => UnavailableColor,
            };

        float radius = 9f * u;
        sink.Circle(px.X, px.Y, radius, ringColor, MathF.Max(1.25f, 1.5f * u), 24);
        if (target.Block is PlanBlockReason.OutOfReach or PlanBlockReason.Protected)
        {
            float d = 4.5f * u, line = MathF.Max(1.5f, 1.8f * u);
            sink.Line(new(px.X - d, px.Y - d), new(px.X + d, px.Y + d), BlockedColor, line);
            sink.Line(new(px.X - d, px.Y + d), new(px.X + d, px.Y - d), BlockedColor, line);
        }
        if (onlyWhyNot && target.HasWorldTarget && !target.IsBlocked) return;
        if (pill.Say(target, airDistance) is { } text) DrawCursorPill(sink, px, viewport, pill, text, ringColor, u, textScale);
    }

    // Long reasons wrap: the pill always fits on the picture whole.
    private static void DrawCursorPill(IPlanDrawSink sink, Vector2 cursor, PlanViewport viewport, PlanPill pill, string text, Color accent, float u, float ts)
    {
        float size = 13f * ts * u;
        float padX = 8f * u;
        float edge = 4f * u;
        pill.Lay(sink, text, size, MathF.Max(size, MathF.Min(PlanPill.MaxLine * ShaperTextScale.Grow(ts) * u, viewport.Rect.Width - 2 * (edge + padX))));
        float lineH = size * 1.3f;
        float h = 22f * ShaperTextScale.Grow(ts) * u + (pill.Lines.Count - 1) * lineH;
        float w = pill.Width + padX * 2f;
        float x = cursor.X + 16f * u;
        float y = cursor.Y + 14f * u;
        if (x + w > viewport.Rect.Right - 6f * u) x = cursor.X - w - 14f * u;
        if (y + h > viewport.Rect.Bottom - 6f * u) y = cursor.Y - h - 14f * u;
        x = Math.Clamp(x, viewport.Rect.X + edge, MathF.Max(viewport.Rect.X + edge, viewport.Rect.Right - w - edge));
        y = Math.Clamp(y, viewport.Rect.Y + edge, MathF.Max(viewport.Rect.Y + edge, viewport.Rect.Bottom - h - edge));

        sink.FillRect(x, y, x + w, y + h, Slate, 3f * u);
        sink.FillRect(x, y, x + 3f * u, y + h, accent);
        float mid = y + h * 0.5f - (pill.Lines.Count - 1) * lineH * 0.5f;
        for (int i = 0; i < pill.Lines.Count; i++)
            sink.Text(x + padX + 1.5f * u, mid + i * lineH, pill.Lines[i], Ink, size, TextAlign.Left, TextStyle.Shadow, middle: true);
    }

    private static void DrawChip(IPlanDrawSink sink, PlanRect r, string label, Color bg, Color border, Color ink, float fontSize, float u)
    {
        sink.FillRect(r.X, r.Y, r.Right, r.Bottom, bg, 3f * u);
        sink.Rect(r.X, r.Y, r.Right, r.Bottom, border, MathF.Max(1f, u), 3f * u);
        sink.Text(r.X + r.Width * 0.5f, r.Y + r.Height * 0.5f, label, ink, fontSize, TextAlign.Center, TextStyle.Shadow, middle: true);
    }

    private static void DrawFaceQuad(WorldCanvas world, IPlanDrawSink sink, WorldPosition min, WorldPosition max, Vector3 normal, Color fill)
    {
        Span<WorldPosition> pts = stackalloc WorldPosition[4];
        if (MathF.Abs(normal.X) >= MathF.Abs(normal.Y) && MathF.Abs(normal.X) >= MathF.Abs(normal.Z))
        {
            double x = normal.X >= 0 ? max.X : min.X;
            pts[0] = new(x, min.Y, min.Z);
            pts[1] = new(x, max.Y, min.Z);
            pts[2] = new(x, max.Y, max.Z);
            pts[3] = new(x, min.Y, max.Z);
        }
        else if (MathF.Abs(normal.Z) >= MathF.Abs(normal.Y))
        {
            double z = normal.Z >= 0 ? max.Z : min.Z;
            pts[0] = new(min.X, min.Y, z);
            pts[1] = new(max.X, min.Y, z);
            pts[2] = new(max.X, max.Y, z);
            pts[3] = new(min.X, max.Y, z);
        }
        else
        {
            double y = normal.Y >= 0 ? max.Y : min.Y;
            pts[0] = new(min.X, y, min.Z);
            pts[1] = new(max.X, y, min.Z);
            pts[2] = new(max.X, y, max.Z);
            pts[3] = new(min.X, y, max.Z);
        }

        Span<Vector2> screen = stackalloc Vector2[4];
        for (int i = 0; i < 4; i++)
        {
            if (!world.ToScreen(pts[i], out screen[i])) return;
        }
        sink.FillPolygon(screen, fill);
    }

    private static WorldPosition FaceCenter(WorldPosition min, WorldPosition max, Vector3 normal)
    {
        double cx = (min.X + max.X) * 0.5, cy = (min.Y + max.Y) * 0.5, cz = (min.Z + max.Z) * 0.5;
        if (MathF.Abs(normal.X) >= MathF.Abs(normal.Y) && MathF.Abs(normal.X) >= MathF.Abs(normal.Z))
            return new(normal.X >= 0 ? max.X : min.X, cy, cz);
        if (MathF.Abs(normal.Z) >= MathF.Abs(normal.Y))
            return new(cx, cy, normal.Z >= 0 ? max.Z : min.Z);
        return new(cx, normal.Y >= 0 ? max.Y : min.Y, cz);
    }

    private static void DrawDiamond(WorldCanvas world, IPlanDrawSink sink, WorldPosition p, Color color, float r)
    {
        if (world.ToScreen(p, out var s))
            sink.FillPolygon([new(s.X, s.Y - r), new(s.X + r, s.Y), new(s.X, s.Y + r), new(s.X - r, s.Y)], color);
    }
}
