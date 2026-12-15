using System.Numerics;
using Kiln;

namespace KilnShaper.Panel;

/// <summary>Direction A's tool ring, drawn by Shaper on the render frame (under Kiln's windows, over the game's picture):
/// eight sectors, a concentric outer tool band, and a centre description.
/// Everything uses the fitted ShaperUiLayout. Kiln's UiWheel can't do this (text only, one ring), so Shaper draws it
/// with RenderDraw and hit-tests it with <see cref="PaletteGeometry"/>; the card window gives the free pointer.</summary>
public sealed partial class ShaperPanel
{
    // Look tokens (DESIGN.md §1): slate panels, ink and captions, gold focus, the cream fill for the focused sector.
    private static readonly Color Slate = new(47, 50, 69, 235), SlateDark = new(36, 38, 54, 240), Ink = new(255, 251, 236, 255),
        Sub = new(192, 205, 213, 255), Caption = new(214, 197, 166, 255), Gold = new(245, 197, 88, 255), Cream = new(214, 213, 198, 255),
        DarkInk = new(44, 47, 65, 255), Muted = new(128, 132, 148, 255), Good = new(161, 213, 157, 255), Divider = new(24, 25, 36, 255),
        Edge = new(176, 148, 92, 255), Warm = new(232, 140, 120, 255);
    private float ringUnit, ringX, ringY, ringAlpha;
    private readonly PanelMotion motion = new();
    private readonly Client.UiTextMotion centreTitle = new(), centreDescription = new(), centreCaption = new(), centreKey = new();
    private Color RingInk(Color c, float alpha = 1) => PanelMotion.Fade(c, ringAlpha * alpha);
    private bool leftWasHeld, padAWas, padSteering;
    private Vector2 lastPointer;

    /// <summary>The ring's pointer and clicks, read in the card window's draw (the only place with the free pointer).</summary>
    private void RingInput(UiDraw ui)
    {
        bool held = ui.ButtonHeld(UiMouseButton.Left), pressed = held && !leftWasHeld;
        leftWasHeld = held;
        if (Palette.Open && PadInput.Available && PadInput.Read(0) is { Connected: true } pad)
        {
            var stick = pad.LeftStick;
            // The stick's direction, on the middle of the band (a half tilt must not stop in the centre's dead zone).
            if (stick.LengthSquared() > .25f)
            {
                padSteering = true;
                var at = Vector2.Normalize(new(stick.X, -stick.Y)) * ((PaletteGeometry.InnerRadius + PaletteGeometry.OuterRadius) / 2);
                PalettePointer(at.X, at.Y);
            }
            bool a = pad.IsDown(PadButtons.A);
            if (a && !padAWas && padSteering) { Handle(Palette.Click(Palette.Hover)); padAWas = a; return; }
            padAWas = a;
        }
        RingPointerInput(ui.Width, ui.Height, ui.Pointer, pressed);
    }

    /// <summary>The mouse over the ring: <paramref name="pointer"/> in the overlay's pixels (Kiln's <c>UiDraw.Pointer</c>,
    /// the game's picture from its top left), the ring centred on that picture (<paramref name="width"/> ×
    /// <paramref name="height"/>), never on the desktop. The pointer steers only once it moved after the ring opened.</summary>
    internal void RingPointerInput(float width, float height, Vector2? pointer, bool pressed)
    {
        lock (gate)
        {
            var layout = new ShaperUiLayout(width, height, Client.ShaperHints.Scale(width, height));
            ringUnit = layout.Unit; ringX = layout.CentreX; ringY = layout.CentreY;
            if (!Palette.Open || ringUnit <= 0 || pointer is not { } raw) return;
            if (Vector2.DistanceSquared(raw, lastPointer) > 4) padSteering = false;
            lastPointer = raw;
            if (ringPointer.Follow(Palette.Opening, raw, pressed) is not { } p)
            {
                if (!padSteering) pointedSector = -1;
                return;
            }
            if (layout.Strip.Contains(p.X, p.Y))
            {
                if (!padSteering) { Palette.Move(PaletteHover.None); pointedSector = -1; }
                if (pressed) OpenToolSettings();
                return;
            }
            if (!padSteering) PalettePointer((p.X - ringX) / ringUnit, (p.Y - ringY) / ringUnit);
            if (!pressed) return;
            if (Palette.Hover.Tile >= 0 || layout.Ring.Contains(p.X, p.Y)) Handle(Palette.Click(Palette.Hover));
        }
    }
    private readonly RingPointer ringPointer = new();

    private (float Width, float Height, float Scale) paletteViewport;
    partial void DrawPaletteChrome(UiDraw ui);
    private void DrawPaletteInput(UiDraw ui)
    {
        lock (gate)
        {
            if (disposed || !Palette.Open) return;
            var viewport = (ui.Width, ui.Height, ui.Scale);
            if (paletteViewport != viewport && paletteWindow is not null)
            {
                paletteViewport = viewport;
                paletteWindow.Resize(ui.Width / Math.Max(.01f, ui.Scale), ui.Height / Math.Max(.01f, ui.Scale));
                paletteWindow.MoveTo(.5f, .5f);
            }
            bool menu = ui.MenuOpen || MenuOpen();
            bool bare = ui.HeldMods == KeyMods.None;
            if (!menu && ((!Shortcuts.Changed("back") && bare && ui.KeyPressed(UiKey.Escape, claim: true)) | ui.KeyPressed(UiKey.GamepadB, claim: true))) { Back(); return; }
            // KeyInput handles Tab's physical edges. ImGui also sees the opening down: claim it, never replay it.
            if (!menu && !Shortcuts.Changed("tools") && bare) ui.KeyPressed(UiKey.Tab, claim: true);
            RingInput(ui);
            DrawPaletteChrome(ui);
            PanelLayout.End(ui);
        }
    }

    private Vector2 R(float units, double degrees) =>
        new(ringX + ringUnit * units * (float)Math.Cos(degrees * Math.PI / 180), ringY + ringUnit * units * (float)Math.Sin(degrees * Math.PI / 180));

    private void DrawRing(RenderDraw d, float width, float height)
    {
        var layout = new ShaperUiLayout(width, height, Client.ShaperHints.Scale(width, height));
        ringAlpha = motion.Open.At(Clock());
        ringUnit = layout.Unit * (.96f + .04f * ringAlpha); ringX = layout.CentreX; ringY = layout.CentreY;
        float u = ringUnit;
        var hover = Palette.Hover;
        var grant = session.Grant;
        Span<Vector2> quad = stackalloc Vector2[4];
        // The band: each sector in short convex pieces (an annulus wedge is not convex).
        for (int s = 0; s < PaletteGeometry.Sectors; s++)
        {
            var j = ShaperJobs.Ring[s];
            bool allowed = ShaperJobs.Allowed(j, grant);
            var fill = RingInk(PanelMotion.Mix(allowed ? Slate : SlateDark, Cream, motion.Slice[s].At(Clock())));
            float a0 = PaletteGeometry.SectorDegrees(s) - 22.5f;
            for (int piece = 0; piece < 6; piece++)
            {
                float from = a0 + piece * 7.5f, to = from + 7.5f;
                quad[0] = R(PaletteGeometry.InnerRadius, from); quad[1] = R(PaletteGeometry.OuterRadius, from);
                quad[2] = R(PaletteGeometry.OuterRadius, to); quad[3] = R(PaletteGeometry.InnerRadius, to);
                d.FillPolygon(quad, fill);
            }
            d.Line(R(PaletteGeometry.InnerRadius, a0), R(PaletteGeometry.OuterRadius, a0), RingInk(Divider), 2 * u);
        }
        d.Circle(ringX, ringY, PaletteGeometry.OuterRadius * u, RingInk(Edge), 2.5f * u, 96);
        d.Circle(ringX, ringY, (PaletteGeometry.OuterRadius + 6) * u, RingInk(Edge), 1f * u, 96);
        d.FillCircle(ringX, ringY, (PaletteGeometry.InnerRadius - 6) * u, RingInk(SlateDark), 64);
        d.Circle(ringX, ringY, (PaletteGeometry.InnerRadius - 6) * u, RingInk(Edge), 2f * u, 64);
        Span<Vector2> arc = stackalloc Vector2[13];
        for (int sector = 0; sector < 8; sector++)
        {
            float lit = motion.Slice[sector].At(Clock());
            if (lit <= .001f) continue;
            float a0 = PaletteGeometry.SectorDegrees(sector) - 22.5f;
            for (int i = 0; i <= 12; i++) arc[i] = R(PaletteGeometry.OuterRadius, a0 + i * 3.75f);
            d.Polyline(arc, RingInk(Gold, lit), 3 * u, false);
        }
        // Icons and names.
        for (int s = 0; s < PaletteGeometry.Sectors; s++)
        {
            var j = ShaperJobs.Ring[s];
            bool allowed = ShaperJobs.Allowed(j, grant);
            var at = R((PaletteGeometry.InnerRadius + PaletteGeometry.OuterRadius) / 2, PaletteGeometry.SectorDegrees(s));
            var ink = RingInk(PanelMotion.Mix(allowed ? Ink : Muted, DarkInk, motion.Slice[s].At(Clock())));
            if (GlyphImage(j.Icon, 255, 255, 255) is { } icon) d.Image(icon, at.X - 20 * u, at.Y - 34 * u, at.X + 20 * u, at.Y + 6 * u, ink);
            d.Text(at.X, at.Y + 12 * u, j.Title.ToUpperInvariant(), ink, 15 * u, TextAlign.Center);
            string cardKey = Shortcuts.Card(j.Number);
            if (cardKey.Length > 0) d.Text(at.X, at.Y + 29 * u, cardKey, ink, 12 * u, TextAlign.Center);
        }
        DrawRingCentre(d, u, grant);
        DrawFan(d, u, hover);
    }

    private void DrawRingCentre(RenderDraw d, float u, Protocol.ShaperGrant grant)
    {
        int sector = Palette.Hover.Sector >= 0 ? Palette.Hover.Sector : pointedSector;
        var j = sector >= 0 ? ShaperJobs.Ring[sector] : null;
        long now = Clock();
        string caption = j?.KindLine.ToUpperInvariant() ?? "KILN SHAPER", title = j?.Title ?? ShaperLocale.Get("panel.pick_tool");
        string description = j is null ? ShaperLocale.Get("panel.ring.how", ShaperLocale.Key("tools")) : ShaperJobs.Allowed(j, grant) ? j.Description : ShaperJobs.Why(j, grant);
        foreach (var t in centreCaption.Sample(caption, now)) d.Text(ringX, ringY - 52 * u, t.Text, RingInk(Caption, t.Alpha), 12 * u, TextAlign.Center);
        foreach (var t in centreTitle.Sample(title, now)) d.Text(ringX, ringY - 32 * u, t.Text, RingInk(Ink, t.Alpha), 22 * u, TextAlign.Center);
        foreach (var t in centreDescription.Sample(description, now))
        {
            int i = 0;
            foreach (var line in Wrap(t.Text, 26).Take(2)) d.Text(ringX, ringY - 2 * u + i++ * 18 * u, line, RingInk(Sub, t.Alpha), 15 * u, TextAlign.Center);
        }
        foreach (var t in centreKey.Sample(j is null ? "" : Shortcuts.Card(j.Number), now))
        {
            if (t.Text.Length == 0) continue;
            float y = ringY + 40 * u;
            string shown = FitPixels(d, t.Text, 15 * u, 160 * u);
            float half = RingCentreKeyHalfWidth(d.MeasureText(shown, 15 * u).Width, u);
            d.FillRect(ringX - half, y, ringX + half, y + 26 * u, RingInk(Cream, t.Alpha), 3 * u);
            d.Text(ringX, y + 3 * u, shown, RingInk(DarkInk, t.Alpha), 15 * u, TextAlign.Center);
        }
    }

    private void DrawFan(RenderDraw d, float u, PaletteHover hover)
    {
        long now = Clock();
        float reveal = motion.ArcReveal.At(now), angle = motion.ArcAngle.At(now), count = motion.ArcCount.At(now);
        if (reveal <= .001f) return;
        for (int i = 0; i < ShaperJobs.Ring.Max(j => j.FanCount); i++)
        {
            float weight = 0;
            for (int s = 0; s < 8; s++) if (i < ShaperJobs.Ring[s].FanCount) weight += motion.Contents[s].At(now);
            if (weight <= .001f) continue;
            float groupOffset = Enumerable.Range(0, 8).Sum(s => motion.Contents[s].At(now) *
                PaletteGeometry.GroupOffset(s, i, ShaperJobs.Ring[s].FanCount));
            var arc = PaletteGeometry.AnimatedTileArc(angle, i, count, reveal, groupOffset);
            bool selected = hover.Sector >= 0 && i < ShaperJobs.Ring[hover.Sector].Fan.Count && IsPicked(ShaperJobs.Ring[hover.Sector].Fan[i]);
            float focus = motion.Tool("hover." + i, hover.Tile == i, now), ready = motion.Tool("selected." + i, selected, now);
            DrawToolArc(d, arc, RingInk(PanelMotion.Mix(Slate, Cream, focus), reveal * weight),
                RingInk(PanelMotion.Mix(Edge, Gold, Math.Max(focus, ready)), reveal * weight), (1 + Math.Max(focus, ready) * 1.5f) * u);
            for (int sector = 0; sector < 8; sector++)
            {
                var j = ShaperJobs.Ring[sector];
                float alpha = motion.Contents[sector].At(now) * reveal;
                if (alpha <= .001f || i >= j.FanCount) continue;
                var v = j.Fan[i];
                bool allowed = ShaperJobs.Allowed(v, session.Grant);
                var ink = RingInk(PanelMotion.Mix(allowed ? Ink : Muted, DarkInk, focus), alpha);
                string caption = v.Kind == JobKind.Brush ? ShaperLocale.Get("panel.ring.kind_brush") : v.Kind == JobKind.Area ? ShaperLocale.Get("panel.ring.kind_area") : v.Kind == JobKind.Aimed ? ShaperLocale.Get("panel.ring.kind_aimed") : ShaperLocale.Get("panel.ring.kind_action");
                var content = ToolArcContent.Layout(arc, v.Label, caption, (text, size) =>
                {
                    var measured = d.MeasureText(text, size * u);
                    return (measured.Width / u, measured.Height / u);
                });
                var image = content.Icon;
                var (picture, glyph) = VariantPicture(v, 255, 255, 255);
                if (picture is not null) d.Image(picture, ringX + image.X * u, ringY + image.Y * u,
                    ringX + image.Right * u, ringY + image.Bottom * u, glyph ? ink : RingInk(Color.White, alpha));
                void Text(ShaperRect bounds, string text, float size, Color color) =>
                    d.Text(ringX + bounds.X * u, ringY + bounds.Y * u, text, color, size * u);
                Text(content.Name, v.Label, content.NameSize, ink);
                Text(content.Caption, caption, content.CaptionSize, ink);
                if (IsPicked(v)) Text(content.Ready, ShaperLocale.Get("panel.ring.ready"), content.ReadySize, RingInk(Gold, alpha * ready));
            }
        }
    }

    private void DrawToolArc(RenderDraw d, PaletteArc arc, Color fill, Color edge, float line)
    {
        const int pieces = 8;
        Span<Vector2> quad = stackalloc Vector2[4];
        Span<Vector2> outline = stackalloc Vector2[2 * (pieces + 1)];
        for (int i = 0; i <= pieces; i++)
        {
            float a = arc.Start + arc.SweepDegrees * i / pieces;
            outline[i] = R(arc.Outer, a); outline[2 * pieces + 1 - i] = R(arc.Inner, a);
            if (i == 0) continue;
            float before = arc.Start + arc.SweepDegrees * (i - 1) / pieces;
            quad[0] = R(arc.Inner, before); quad[1] = R(arc.Outer, before);
            quad[2] = R(arc.Outer, a); quad[3] = R(arc.Inner, a);
            d.FillPolygon(quad, fill);
        }
        d.Polyline(outline, edge, line, true);
    }

    internal static float RingCentreKeyHalfWidth(float textWidth, float u) =>
        Math.Max(13 * u, textWidth / 2 + 8 * u);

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
