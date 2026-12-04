using System.Numerics;
using Kiln;

namespace KilnShaper.Panel;

/// <summary>Direction A's tool ring, drawn by Shaper on the render frame (under Kiln's windows, over the game's picture):
/// eight sectors with icons around the crosshair, the hovered sector's variants fanned out on an outer arc, the centre's
/// description, and the admin pills under it. Kiln's UiWheel can't do this (text only, one ring), so Shaper draws it
/// with RenderDraw and hit-tests it with <see cref="PaletteGeometry"/>; the card window gives the free pointer.</summary>
public sealed partial class ShaperPanel
{
    // Look tokens (DESIGN.md §1): slate panels, ink and captions, gold focus, the cream fill for the focused sector.
    private static readonly Color Slate = new(47, 50, 69, 235), SlateDark = new(36, 38, 54, 240), Ink = new(255, 251, 236, 255),
        Sub = new(192, 205, 213, 255), Caption = new(214, 197, 166, 255), Gold = new(245, 197, 88, 255), Cream = new(214, 213, 198, 255),
        DarkInk = new(44, 47, 65, 255), Muted = new(128, 132, 148, 255), Good = new(161, 213, 157, 255), Divider = new(24, 25, 36, 255),
        Edge = new(176, 148, 92, 255), Warm = new(232, 140, 120, 255);
    private float ringUnit, ringX, ringY;
    private readonly List<(string Id, float X0, float Y0, float X1, float Y1)> pillRects = [];
    private bool leftWasHeld, padAWas, padSteering;
    private Vector2 lastPointer;

    /// <summary>The ring's pointer and clicks, read in the card window's draw (the only place with the free pointer).</summary>
    private void RingInput(UiDraw ui, UiKit k, UiRect cardRect)
    {
        ringUnit = k.U(1); ringX = ui.Width / 2f; ringY = ui.Height / 2f;
        bool held = ui.ButtonHeld(UiMouseButton.Left), pressed = held && !leftWasHeld;
        leftWasHeld = held;
        if (!Palette.Open || ringUnit <= 0) return;
        if (PadInput.Available && PadInput.Read(0) is { Connected: true } pad)
        {
            var stick = pad.LeftStick;
            if (stick.LengthSquared() > .25f) { padSteering = true; PalettePointer(stick.X * 200, -stick.Y * 200); }
            bool a = pad.IsDown(PadButtons.A);
            if (a && !padAWas && padSteering) { Handle(Palette.Click(Palette.Hover)); padAWas = a; return; }
            padAWas = a;
        }
        if (ui.Pointer is not { } p) return;
        bool overCard = p.X >= cardRect.X && p.X <= cardRect.X + cardRect.Width && p.Y >= cardRect.Y && p.Y <= cardRect.Y + cardRect.Height;
        if (Vector2.DistanceSquared(p, lastPointer) > 4) padSteering = false;
        lastPointer = p;
        if (overCard) return;
        if (!padSteering) PalettePointer((p.X - ringX) / ringUnit, (p.Y - ringY) / ringUnit);
        if (!pressed) return;
        foreach (var (id, x0, y0, x1, y1) in pillRects)
            if (p.X >= x0 && p.X <= x1 && p.Y >= y0 && p.Y <= y1) { OpenJob(id); return; }
        Handle(Palette.Click(Palette.Hover));
    }

    private Vector2 R(float units, double degrees) =>
        new(ringX + ringUnit * units * (float)Math.Cos(degrees * Math.PI / 180), ringY + ringUnit * units * (float)Math.Sin(degrees * Math.PI / 180));

    private void DrawRing(RenderDraw d, float width, float height)
    {
        if (ringUnit <= 0) return;
        ringX = width / 2f; ringY = height / 2f;
        float u = ringUnit;
        var hover = Palette.Hover;
        var grant = session.Grant;
        Span<Vector2> quad = stackalloc Vector2[4];
        // The band: each sector in short convex pieces (an annulus wedge is not convex).
        for (int s = 0; s < PaletteGeometry.Sectors; s++)
        {
            var j = ShaperJobs.Ring[s];
            bool allowed = ShaperJobs.Allowed(j, grant), lit = hover.Sector == s;
            var fill = lit ? Cream : allowed ? Slate : SlateDark;
            float a0 = PaletteGeometry.SectorDegrees(s) - 22.5f;
            for (int piece = 0; piece < 6; piece++)
            {
                float from = a0 + piece * 7.5f, to = from + 7.5f;
                quad[0] = R(PaletteGeometry.InnerRadius, from); quad[1] = R(PaletteGeometry.OuterRadius, from);
                quad[2] = R(PaletteGeometry.OuterRadius, to); quad[3] = R(PaletteGeometry.InnerRadius, to);
                d.FillPolygon(quad, fill);
            }
            d.Line(R(PaletteGeometry.InnerRadius, a0), R(PaletteGeometry.OuterRadius, a0), Divider, 2 * u);
        }
        d.Circle(ringX, ringY, PaletteGeometry.OuterRadius * u, Edge, 2.5f * u, 96);
        d.Circle(ringX, ringY, (PaletteGeometry.OuterRadius + 6) * u, Edge, 1f * u, 96);
        d.FillCircle(ringX, ringY, (PaletteGeometry.InnerRadius - 6) * u, SlateDark, 64);
        d.Circle(ringX, ringY, (PaletteGeometry.InnerRadius - 6) * u, Edge, 2f * u, 64);
        if (hover.Sector >= 0)
        {
            float a0 = PaletteGeometry.SectorDegrees(hover.Sector) - 22.5f;
            Span<Vector2> arc = stackalloc Vector2[13];
            for (int i = 0; i <= 12; i++) arc[i] = R(PaletteGeometry.OuterRadius, a0 + i * 3.75f);
            d.Polyline(arc, Gold, 3 * u, false);
        }
        // Icons and names.
        for (int s = 0; s < PaletteGeometry.Sectors; s++)
        {
            var j = ShaperJobs.Ring[s];
            bool allowed = ShaperJobs.Allowed(j, grant), lit = hover.Sector == s;
            var at = R((PaletteGeometry.InnerRadius + PaletteGeometry.OuterRadius) / 2, PaletteGeometry.SectorDegrees(s));
            var ink = lit ? DarkInk : allowed ? Ink : Muted;
            if (GlyphImage(j.Icon, 255, 255, 255) is { } icon) d.Image(icon, at.X - 20 * u, at.Y - 34 * u, at.X + 20 * u, at.Y + 6 * u, ink);
            d.Text(at.X, at.Y + 12 * u, j.Title.ToUpperInvariant(), ink, 15 * u, TextAlign.Center);
        }
        DrawRingCentre(d, u, grant);
        if (hover.Sector >= 0) DrawFan(d, u, hover.Sector, hover);
        DrawPills(d, u, grant);
        float hy = ringY + 414 * u;
        d.GameText(ringX, hy, "Release Tab on a tool · Click a tool to open it · Esc closes", GameTextStyle.UiSecondary, 17, TextAlign.Center);
    }

    private void DrawRingCentre(RenderDraw d, float u, Protocol.ShaperGrant grant)
    {
        int s = Palette.Hover.Sector >= 0 ? Palette.Hover.Sector : pointedSector;
        if (s < 0)
        {
            d.GameText(ringX, ringY - 40 * u, "KILN SHAPER", GameTextStyle.UiCaption, 13, TextAlign.Center);
            d.GameText(ringX, ringY - 18 * u, "Pick a tool", GameTextStyle.UiSubsection, 22, TextAlign.Center);
            d.GameText(ringX, ringY + 12 * u, "Move towards a tool,", GameTextStyle.UiSecondary, 15, TextAlign.Center);
            d.GameText(ringX, ringY + 30 * u, "then let go of Tab.", GameTextStyle.UiSecondary, 15, TextAlign.Center);
            return;
        }
        var j = ShaperJobs.Ring[s];
        d.GameText(ringX, ringY - 52 * u, j.KindLine.ToUpperInvariant(), GameTextStyle.UiCaption, 12, TextAlign.Center);
        d.GameText(ringX, ringY - 32 * u, j.Title, GameTextStyle.UiSubsection, 22, TextAlign.Center);
        string text = ShaperJobs.Allowed(j, grant) ? j.Description : ShaperJobs.Why(j, grant);
        var lines = Wrap(text, 26).Take(2).ToArray();
        for (int i = 0; i < lines.Length; i++) d.GameText(ringX, ringY - 2 * u + i * 18 * u, lines[i], GameTextStyle.UiSecondary, 15, TextAlign.Center);
        float ky = ringY + 40 * u;
        d.FillRect(ringX - 13 * u, ky, ringX + 13 * u, ky + 26 * u, Cream, 3 * u);
        d.GameText(ringX, ky + 3 * u, j.Number.ToString(System.Globalization.CultureInfo.InvariantCulture), GameTextStyle.UiKeycap, 15, TextAlign.Center);
    }

    private void DrawFan(RenderDraw d, float u, int sector, PaletteHover hover)
    {
        var j = ShaperJobs.Ring[sector];
        int count = j.FanCount;
        float half = PaletteGeometry.TileSize / 2 * u;
        for (int i = 0; i < count; i++)
        {
            var (tx, ty) = PaletteGeometry.TileCentre(sector, i, count);
            float cx = ringX + tx * u, cy = ringY + ty * u;
            bool lit = hover.Tile == i, more = i >= j.Fan.Count;
            var v = more ? null : j.Fan[i];
            bool allowed = v is null || ShaperJobs.Allowed(v, session.Grant);
            d.FillRect(cx - half, cy - half, cx + half, cy + half, lit ? SlateDark : Slate);
            d.Rect(cx - half, cy - half, cx + half, cy + half, lit ? Gold : Edge, 0, lit ? 2.5f * u : 1 * u);
            // The first variant wears the gold diamond while nothing else is hovered: letting go picks it.
            if (i == 0 && hover.Tile < 0)
            {
                Span<Vector2> diamond = [new(cx, cy - half - 9 * u), new(cx + 5 * u, cy - half - 4 * u), new(cx, cy - half + 1 * u), new(cx - 5 * u, cy - half - 4 * u)];
                d.FillPolygon(diamond, Gold);
            }
            var (picture, glyph) = more ? (GlyphImage("more", 255, 255, 255), true) : VariantPicture(v!, 255, 255, 255);
            if (picture is not null) d.Image(picture, cx - 26 * u, cy - 40 * u, cx + 26 * u, cy + 12 * u, !allowed ? Muted : glyph ? Ink : null);
            d.GameText(cx, cy + 20 * u, more ? "More" : v!.Label, GameTextStyle.UiControl, 15, TextAlign.Center);
        }
    }

    private void DrawPills(RenderDraw d, float u, Protocol.ShaperGrant grant)
    {
        pillRects.Clear();
        var pills = ShaperJobs.VisiblePills(grant).ToArray();
        if (pills.Length == 0) return;
        float gap = 10 * u, h = 36 * u, y = ringY + 306 * u;
        var widths = pills.Select(p => d.MeasureText(p.Title, 17 * u).Width + 54 * u).ToArray();
        float x = ringX - (widths.Sum() + gap * (pills.Length - 1)) / 2;
        for (int i = 0; i < pills.Length; i++)
        {
            float x1 = x + widths[i];
            d.FillRect(x, y, x1, y + h, Slate);
            d.Rect(x, y, x1, y + h, Edge, 0, 1 * u);
            if (GlyphImage(pills[i].Icon, 255, 255, 255) is { } icon) d.Image(icon, x + 10 * u, y + 8 * u, x + 30 * u, y + 28 * u, Ink);
            d.GameText(x + 38 * u, y + 7 * u, pills[i].Title, GameTextStyle.UiControl, 17, TextAlign.Left);
            pillRects.Add((pills[i].Id, x, y, x1, y + h));
            x = x1 + gap;
        }
    }

    internal static IEnumerable<string> Wrap(string text, int width)
    {
        var line = new System.Text.StringBuilder();
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length > 0 && line.Length + 1 + word.Length > width) { yield return line.ToString(); line.Clear(); }
            if (line.Length > 0) line.Append(' ');
            line.Append(word);
        }
        if (line.Length > 0) yield return line.ToString();
    }
}
