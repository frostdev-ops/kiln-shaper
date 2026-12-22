using System.Numerics;
using Kiln;
using KilnShaper.Client;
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
}

/// <summary>Projects Plan View's 3D cursor targets, selection wireframes and corners through
/// <see cref="CameraVisualSnapshot.Project"/> (matching the overridden local visual camera rather than the player's
/// play camera) and draws the Plan View HUD bar with distinct visual cues for Surface, OutsideFace, Air and blocked/unavailable states.</summary>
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

    private static readonly int[] BoxEdges =
    [
        0, 1, 1, 3, 3, 2, 2, 0,
        4, 5, 5, 7, 7, 6, 6, 4,
        0, 4, 1, 5, 2, 6, 3, 7,
    ];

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
            u) { TextScale = ts };
    }

    /// <summary>Draws the top Plan View bar with obvious Exit, Center, Edge-Pan and height readout.</summary>
    public static void DrawTopBar(
        IPlanDrawSink sink,
        PlanTopBarLayout layout,
        Vector2? pointer,
        string exitKey,
        string focusKey,
        bool edgePanOn,
        int heightMetres)
    {
        if (!layout.Bar.IsValid) return;
        float u = layout.Unit;
        float textSize = 15f * layout.TextScale * u;
        float btnSize = 13.5f * layout.TextScale * u;

        sink.FillRect(layout.Bar.X, layout.Bar.Y, layout.Bar.Right, layout.Bar.Bottom, Slate, 5f * u);
        sink.Rect(layout.Bar.X, layout.Bar.Y, layout.Bar.Right, layout.Bar.Bottom, Gold, 1.5f * u, 5f * u);
        sink.FillRect(layout.Bar.X + 6f * u, layout.Bar.Bottom - 2.5f * u, layout.Bar.Right - 6f * u, layout.Bar.Bottom - 0.5f * u, Ember, u);

        sink.Text(layout.TitleX, layout.MidY, PlanViewText.BadgeTitle(), Ink, textSize, TextAlign.Left, TextStyle.Shadow, middle: true);
        sink.Text(layout.HeightX, layout.MidY, PlanViewText.BadgeHeight(heightMetres), Sub, btnSize, TextAlign.Left, TextStyle.Shadow, middle: true);

        DrawChip(sink, layout.CenterButton, PlanViewText.BadgeCenter(string.IsNullOrWhiteSpace(focusKey) ? "Home" : focusKey),
            pointer is { } p1 && layout.CenterButton.Contains(p1) ? ChipHover : ChipBg, Gold, Ink, btnSize, u);

        DrawChip(sink, layout.EdgePanButton, edgePanOn ? PlanViewText.BadgeEdgePanOn() : PlanViewText.BadgeEdgePanOff(),
            pointer is { } p2 && layout.EdgePanButton.Contains(p2) ? ChipHover : ChipBg, edgePanOn ? OutsideFaceColor : Sub, Ink, btnSize, u);

        DrawChip(sink, layout.ExitButton, PlanViewText.BadgeExit(string.IsNullOrWhiteSpace(exitKey) ? "F6" : exitKey),
            pointer is { } p3 && layout.ExitButton.Contains(p3) ? ExitHover : ExitBg, Gold, Ink, btnSize, u);
    }

    /// <summary>Draws the player's current selection wireframe and Pos1/Pos2 markers projected through the Plan View
    /// visual camera snapshot.</summary>
    public static void DrawSelection(
        IPlanDrawSink sink,
        CameraVisualSnapshot view,
        PlanViewport viewport,
        ShaperGrid grid,
        ShaperSelectionState selection,
        float u)
    {
        if (!viewport.IsValid) return;

        if (selection.Selection is { Shape: SelectionShape.Curve } cw && CurveDisplay.Of(cw, selection.Cells, grid) is { } curve)
        {
            for (int i = 1; i < curve.Line.Count; i++)
                DrawWorldLine(sink, view, viewport, curve.Line[i - 1], curve.Line[i], SelectionColor, 2f * u);
            foreach (var rail in curve.Rails)
                for (int i = 1; i < rail.Count; i++)
                    DrawWorldLine(sink, view, viewport, rail[i - 1], rail[i], ShapeBoundsColor, 1.4f * u);
            for (int i = 0; i < curve.Points.Count; i++)
                DrawWorldDiamond(sink, view, viewport, curve.Points[i], i == 0 ? Corner1Color : SelectionColor, 6f * u);
        }
        else if (selection.Selection is { } sel)
        {
            var (min, max) = grid.Corners(sel.Bounds);
            var color = sel.Shape == SelectionShape.Cuboid ? SelectionColor : ShapeBoundsColor;
            DrawWorldBox(sink, view, viewport, min, max, color, MathF.Max(1.5f, 1.8f * u));
        }

        if (selection.Pos1 is { } p1)
            DrawWorldDiamond(sink, view, viewport, grid.CenterOf(p1), Corner1Color, 7f * u);
        if (selection.Pos2 is { } p2)
            DrawWorldSquare(sink, view, viewport, grid.CenterOf(p2), Corner2Color, 7f * u);
    }

    /// <summary>Draws distinct cursor target geometry and status pill for Surface, OutsideFace, Air, OutOfReach,
    /// Protected and Unavailable targets.</summary>
    public static void DrawCursorTarget(
        IPlanDrawSink sink,
        CameraVisualSnapshot view,
        PlanViewport viewport,
        ShaperGrid grid,
        PlanTargetSnapshot target,
        Vector2? pointer,
        double airDistance,
        float u)
    {
        if (!viewport.IsValid) return;
        float line = MathF.Max(1.5f, 1.8f * u);

        if (target.HasWorldTarget)
        {
            var min = grid.CornerOf(target.Cell);
            var max = grid.CornerOf(new CellPos(target.Cell.X + 1, target.Cell.Y + 1, target.Cell.Z + 1));

            if (target.IsBlocked)
            {
                DrawWorldBox(sink, view, viewport, min, max, BlockedColor, line * 1.2f);
                DrawFaceQuad(sink, view, viewport, min, max, target.Normal, BlockedFill);
            }
            else
            {
                switch (target.Kind)
                {
                    case PlanTargetKind.Surface:
                        DrawWorldBox(sink, view, viewport, min, max, SurfaceColor, line * 1.15f);
                        DrawFaceQuad(sink, view, viewport, min, max, target.Normal, SurfaceFill);
                        break;

                    case PlanTargetKind.OutsideFace:
                        // Distinct outside-face indicator: cyan placement cell + subtle anchor face on solid cell + normal arrow.
                        DrawWorldBox(sink, view, viewport, min, max, OutsideFaceColor, line * 1.15f);
                        if (target.SolidCell is { } solid)
                        {
                            var sMin = grid.CornerOf(solid);
                            var sMax = grid.CornerOf(new CellPos(solid.X + 1, solid.Y + 1, solid.Z + 1));
                            DrawFaceQuad(sink, view, viewport, sMin, sMax, target.Normal, OutsideAnchorColor);
                            var faceCenter = FaceCenter(sMin, sMax, target.Normal);
                            var outCenter = grid.CenterOf(target.Cell);
                            DrawWorldLine(sink, view, viewport, faceCenter, outCenter, OutsideFaceColor, line * 1.2f);
                        }
                        break;

                    case PlanTargetKind.Air:
                        // Distinct air indicator: sky-blue box + inner center diamond marker.
                        DrawWorldBox(sink, view, viewport, min, max, AirColor, line);
                        DrawWorldDiamond(sink, view, viewport, grid.CenterOf(target.Cell), AirColor, 6f * u);
                        break;
                }
            }
        }

        // The ring is the pointer: it never waits for the server.
        if (pointer is not { } px || !viewport.Rect.Contains(px)) return;

        // Cursor reticle ring + distinct badge/reason pill near the cursor.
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
            float d = 4.5f * u;
            sink.Line(new(px.X - d, px.Y - d), new(px.X + d, px.Y + d), BlockedColor, line);
            sink.Line(new(px.X - d, px.Y + d), new(px.X + d, px.Y - d), BlockedColor, line);
        }

        string? pill = target.IsBlocked && !string.IsNullOrWhiteSpace(target.Reason)
            ? target.Reason
            : target.Kind switch
            {
                PlanTargetKind.Surface => PlanViewText.CursorSurface(),
                PlanTargetKind.OutsideFace => PlanViewText.CursorOutsideFace(),
                PlanTargetKind.Air => PlanViewText.CursorAir(airDistance),
                _ => target.Reason,
            };

        if (!string.IsNullOrWhiteSpace(pill))
            DrawCursorPill(sink, px, viewport, pill!, ringColor, u);
    }

    private static void DrawCursorPill(IPlanDrawSink sink, Vector2 cursor, PlanViewport viewport, string text, Color accent, float u)
    {
        float ts = ShaperTextScale.Current;
        float size = 13f * ts * u;
        float padX = 8f * u;
        float h = 22f * ShaperTextScale.Grow(ts) * u;
        float w = sink.MeasureTextWidth(text, size) + padX * 2f;
        float x = cursor.X + 16f * u;
        float y = cursor.Y + 14f * u;
        if (x + w > viewport.Rect.Right - 6f * u) x = cursor.X - w - 14f * u;
        if (y + h > viewport.Rect.Bottom - 6f * u) y = cursor.Y - h - 14f * u;
        x = Math.Clamp(x, viewport.Rect.X + 4f * u, MathF.Max(viewport.Rect.X + 4f * u, viewport.Rect.Right - w - 4f * u));
        y = Math.Clamp(y, viewport.Rect.Y + 4f * u, MathF.Max(viewport.Rect.Y + 4f * u, viewport.Rect.Bottom - h - 4f * u));

        sink.FillRect(x, y, x + w, y + h, Slate, 3f * u);
        sink.FillRect(x, y, x + 3f * u, y + h, accent);
        sink.Text(x + padX + 1.5f * u, y + h * 0.5f, text, Ink, size, TextAlign.Left, TextStyle.Shadow, middle: true);
    }

    private static void DrawChip(IPlanDrawSink sink, PlanRect r, string label, Color bg, Color border, Color ink, float fontSize, float u)
    {
        sink.FillRect(r.X, r.Y, r.Right, r.Bottom, bg, 3f * u);
        sink.Rect(r.X, r.Y, r.Right, r.Bottom, border, MathF.Max(1f, u), 3f * u);
        sink.Text(r.X + r.Width * 0.5f, r.Y + r.Height * 0.5f, label, ink, fontSize, TextAlign.Center, TextStyle.Shadow, middle: true);
    }

    internal static void DrawWorldBox(IPlanDrawSink sink, CameraVisualSnapshot view, PlanViewport viewport, WorldPosition min, WorldPosition max, Color color, float thickness)
    {
        Span<WorldPosition> corners = stackalloc WorldPosition[8];
        for (int i = 0; i < 8; i++)
        {
            corners[i] = new WorldPosition(
                (i & 1) != 0 ? max.X : min.X,
                (i & 2) != 0 ? max.Y : min.Y,
                (i & 4) != 0 ? max.Z : min.Z);
        }
        for (int e = 0; e < BoxEdges.Length; e += 2)
            DrawWorldLine(sink, view, viewport, corners[BoxEdges[e]], corners[BoxEdges[e + 1]], color, thickness);
    }

    private static void DrawFaceQuad(IPlanDrawSink sink, CameraVisualSnapshot view, PlanViewport viewport, WorldPosition min, WorldPosition max, Vector3 normal, Color fill)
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
            if (!TryProject(view, viewport, pts[i], out screen[i])) return;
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

    private static void DrawWorldLine(IPlanDrawSink sink, CameraVisualSnapshot view, PlanViewport viewport, WorldPosition a, WorldPosition b, Color color, float thickness)
    {
        if (TryProject(view, viewport, a, out var sa) && TryProject(view, viewport, b, out var sb))
            sink.Line(sa, sb, color, thickness);
    }

    private static void DrawWorldDiamond(IPlanDrawSink sink, CameraVisualSnapshot view, PlanViewport viewport, WorldPosition p, Color color, float r)
    {
        if (!TryProject(view, viewport, p, out var s)) return;
        Span<Vector2> pts = [new(s.X, s.Y - r), new(s.X + r, s.Y), new(s.X, s.Y + r), new(s.X - r, s.Y)];
        sink.FillPolygon(pts, color);
    }

    private static void DrawWorldSquare(IPlanDrawSink sink, CameraVisualSnapshot view, PlanViewport viewport, WorldPosition p, Color color, float r)
    {
        if (!TryProject(view, viewport, p, out var s)) return;
        sink.FillRect(s.X - r, s.Y - r, s.X + r, s.Y + r, color);
    }

    internal static bool TryProject(CameraVisualSnapshot view, PlanViewport viewport, WorldPosition p, out Vector2 pixel)
    {
        pixel = default;
        if (!viewport.IsValid) return false;
        try
        {
            var proj = view.Project(p, viewport.Origin, viewport.Size);
            if (!proj.WithinDepth || proj.Pixel is not { } px) return false;
            pixel = px;
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
