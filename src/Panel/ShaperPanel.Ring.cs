using System.Numerics;
using Kiln;
using KilnShaper.Client;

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
    private bool leftWasHeld, padAWas, padLbWas, padRbWas, padSteering;
    private Vector2 lastPointer, steeredFrom;

    private ShaperUiLayout? uiLayout;
    private (float Width, float Height, float Scale, float TextScale) uiLayoutFor;
    /// <summary>The ring's and the strip's layout for a picture this size: made again only when the size, the UI scale or the
    /// Text size changes (both are drawn every frame).</summary>
    private ShaperUiLayout LayoutFor(float width, float height)
    {
        float scale = Client.ShaperHints.Scale(width, height), textScale = ShaperTextScale.Current;
        var key = (width, height, scale, textScale);
        if (uiLayout is null || uiLayoutFor != key) (uiLayout, uiLayoutFor) = (new(width, height, scale, textScale), key);
        return uiLayout;
    }

    /// <summary>The ring's pointer and clicks, read in the card window's draw (the only place with the free pointer).</summary>
    private void RingInput(UiDraw ui)
    {
        bool held = ui.ButtonHeld(UiMouseButton.Left), pressed = held && !leftWasHeld;
        leftWasHeld = held;
        if (PadInput.Available && PadInput.Read(0) is { Connected: true } pad
            && RingPadInput(pad.LeftStick, pad.IsDown(PadButtons.A), pad.IsDown(PadButtons.LB), pad.IsDown(PadButtons.RB))) return;
        RingPointerInput(ui.Width, ui.Height, ui.Pointer, pressed);
    }

    private int padOpening = -1;
    private Vector2? padRest;
    /// <summary>A controller over the ring, once a frame: the left stick points, LB and RB move along the band, A uses what is
    /// highlighted (true: it did). A button held since before the ring opened (the tools shortcut can be on one) is not a press in
    /// it, and a stick tilted since then (walking) points only once it moved, as the mouse does (<see cref="RingPointer"/>).</summary>
    internal bool RingPadInput(Vector2 stick, bool a, bool lb, bool rb)
    {
        lock (gate)
        {
            if (!Palette.Open) return false;
            if (padOpening != Palette.Opening)
            {
                (padOpening, padRest, padSteering) = (Palette.Opening, stick, false);
                (padAWas, padLbWas, padRbWas) = (a, lb, rb);
            }
            if (padRest is { } rest && Vector2.DistanceSquared(stick, rest) > .1f) padRest = null;
            // The stick's direction, on the middle of the band (a half tilt must not stop in the centre's dead zone).
            if (padRest is null && stick.LengthSquared() > .25f)
            {
                padSteering = true;
                var at = Vector2.Normalize(new(stick.X, -stick.Y)) * ((PaletteGeometry.InnerRadius + PaletteGeometry.OuterRadius) / 2);
                NotePointer(at.X, at.Y);
                // A stick held on the section keeps the tile LB / RB chose; turning it to another section moves on.
                if (!bandSteered || PaletteGeometry.SectorAt(at.X, at.Y) != Palette.Hover.Sector) { bandSteered = false; PalettePointer(at.X, at.Y); }
            }
            // LB / RB: along the pointed section's band (its tools, its groups, or the open group's Back and tools); A uses it.
            if (lb && !padLbWas && StepBand(-1)) padSteering = true;
            if (rb && !padRbWas && StepBand(1)) padSteering = true;
            (padLbWas, padRbWas) = (lb, rb);
            bool used = a && !padAWas && padSteering;
            padAWas = a;
            if (used) Handle(Palette.Click(Palette.Hover));
            return used;
        }
    }

    /// <summary>The mouse over the ring: <paramref name="pointer"/> in the overlay's pixels (Kiln's <c>UiDraw.Pointer</c>,
    /// the game's picture from its top left), the ring centred on that picture (<paramref name="width"/> ×
    /// <paramref name="height"/>), never on the desktop. The pointer steers only once it moved after the ring opened.</summary>
    internal void RingPointerInput(float width, float height, Vector2? pointer, bool pressed)
    {
        lock (gate)
        {
            var layout = LayoutFor(width, height);
            ringUnit = layout.Unit; ringX = layout.CentreX; ringY = layout.CentreY;
            if (!Palette.Open || ringUnit <= 0 || pointer is not { } raw) return;
            // The stick, the wheel or a shoulder button steers until the mouse moves away from where it was when they took over
            // (not from the last frame: at a high frame rate a slow mouse moves only a pixel or two in each).
            if (!padSteering && !bandSteered) steeredFrom = raw;
            else if (Vector2.DistanceSquared(raw, steeredFrom) > 4) { padSteering = bandSteered = false; steeredFrom = raw; }
            lastPointer = raw;
            bool steered = padSteering || bandSteered;
            if (ringPointer.Follow(Palette.Opening, raw, pressed) is not { } p)
            {
                if (!steered) pointedSector = -1;
                return;
            }
            if (layout.Strip.Contains(p.X, p.Y))
            {
                if (!steered) { Palette.Move(PaletteHover.None); pointedSector = -1; }
                if (pressed) OpenToolSettings();
                return;
            }
            if (!steered)
            {
                NotePointer((p.X - ringX) / ringUnit, (p.Y - ringY) / ringUnit);
                PalettePointer((p.X - ringX) / ringUnit, (p.Y - ringY) / ringUnit);
            }
            if (!pressed) return;
            // The second click of a double click on a group lands on whatever tool just took its place: not a pick. (A pointer
            // that moved on since is a real, fast pick.)
            if (Palette.Hover.Tile >= 0 && Clock() - groupChangedAt < RingLook.GroupClickGuardMs
                && Vector2.DistanceSquared(raw, groupChangedPointer) <= RingLook.GroupClickSlopPixels * RingLook.GroupClickSlopPixels) return;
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

    // Where the ring is drawn this frame (scaled and shifted by its motion). Input never reads these: ringX, ringY and
    // ringUnit stay the final layout, so a flick picks right before the opening has drawn a single frame.
    private float drawUnit, drawX, drawY;
    private Vector2 R(float units, double degrees) =>
        new(drawX + drawUnit * units * (float)Math.Cos(degrees * Math.PI / 180), drawY + drawUnit * units * (float)Math.Sin(degrees * Math.PI / 180));

    // The pointer's direction from the ring's centre (degrees, screen) and reach (UI units), for the needle; per opening.
    private float pointerDegrees, pointerReach;
    private int pointerOpening = -1;
    private void NotePointer(float dx, float dy)
    {
        if (!float.IsFinite(dx) || !float.IsFinite(dy)) return;
        pointerReach = MathF.Sqrt(dx * dx + dy * dy);
        if (pointerReach > 1) pointerDegrees = MathF.Atan2(dy, dx) * 180 / MathF.PI;
        pointerOpening = Palette.Opening;
    }

    /// <summary>One sector's look this frame.</summary>
    private struct SectorLook
    {
        public float Alpha, Lit, Pop, Outer, Press, Flash;
        public bool Allowed, Chosen;
    }

    private void DrawRing(RenderDraw d, float width, float height)
    {
        float textScale = ShaperTextScale.Current;
        var layout = LayoutFor(width, height);
        long now = Clock();
        motion.Chosen(Signals, now);
        var f = motion.Ring(now);
        if (f.Alpha <= .001f && f.Chosen <= .001f) return;
        ringUnit = layout.Unit; ringX = layout.CentreX; ringY = layout.CentreY;
        drawUnit = layout.Unit * f.Scale; drawX = ringX + f.ShiftX * layout.Unit; drawY = ringY + f.ShiftY * layout.Unit;
        ringAlpha = f.Alpha;
        float u = drawUnit;
        var measure = BandMeasure(d, ringUnit, textScale);
        var hover = Palette.Hover;
        var grant = session.Grant;
        int pointed = hover.Sector >= 0 ? hover.Sector : pointedSector;
        float dim = motion.AnyHover.At(now) * RingLook.HoverDim;
        Span<SectorLook> looks = stackalloc SectorLook[PaletteGeometry.Sectors];
        for (int s = 0; s < PaletteGeometry.Sectors; s++)
        {
            ref var l = ref looks[s];
            l.Allowed = ShaperJobs.Allowed(ShaperJobs.Ring[s], grant);
            l.Chosen = f.ChosenSector == s;
            l.Lit = motion.Slice[s].At(now);
            l.Pop = Math.Max(0, motion.Pop[s].At(now));
            float reveal = motion.SectorReveal(s, now);
            l.Press = l.Chosen && f.ChosenTile < 0 ? f.Press : 0;
            l.Flash = l.Chosen && f.ChosenTile < 0 ? f.Flash : 0;
            l.Alpha = (l.Chosen ? f.Chosen / Math.Max(.001f, f.Alpha) : 1) * reveal * (1 - dim * (1 - l.Lit));
            l.Outer = PaletteGeometry.InnerRadius + (PaletteGeometry.OuterRadius - PaletteGeometry.InnerRadius) *
                (RingLook.SectorRevealFrom + (1 - RingLook.SectorRevealFrom) * reveal) + RingLook.PopUnits * l.Pop - RingLook.PressUnits * l.Press;
        }
        // The band, flat sectors first; the ring's edges over them; then the raised (hovered or chosen) sector on top.
        for (int s = 0; s < PaletteGeometry.Sectors; s++)
            if (!Raised(looks[s])) DrawSector(d, s, looks[s], u, pointed == s);
        d.Circle(drawX, drawY, PaletteGeometry.OuterRadius * u, RingInk(Edge), 2.5f * u, 96);
        d.Circle(drawX, drawY, (PaletteGeometry.OuterRadius + 6) * u, RingInk(Edge, .7f), 1f * u, 96);
        d.FillCircle(drawX, drawY, (PaletteGeometry.InnerRadius - 6) * u, RingInk(SlateDark), 64);
        d.Circle(drawX, drawY, (PaletteGeometry.InnerRadius - 6) * u, RingInk(Edge), 2f * u, 64);
        for (int s = 0; s < PaletteGeometry.Sectors; s++)
            if (Raised(looks[s])) DrawSector(d, s, looks[s], u, pointed == s);
        if (!f.Closing) DrawNeedle(d, u, now, pointed, pointed >= 0 && looks[pointed].Allowed);
        // Icons and names, laid out for the player's Text size (RingTextLayout); the slice's pop carries them outward.
        for (int s = 0; s < PaletteGeometry.Sectors; s++)
        {
            var j = ShaperJobs.Ring[s];
            var l = looks[s];
            var label = SectorLabelFor(s, j.RingTitle, Shortcuts.Card(j.Number), textScale, measure);
            var (ox, oy) = PaletteGeometry.Point((RingLook.PopUnits * l.Pop - RingLook.PressUnits * l.Press) / 2, PaletteGeometry.SectorDegrees(s));
            var ink = RingInk(PanelMotion.Mix(l.Allowed ? Ink : Muted, DarkInk, l.Lit), l.Alpha);
            float iconUnits = label.Icon.Width, grow = 1 + (RingLook.HoverIconScale - 1) * l.Pop, half = iconUnits / 2 * u * grow;
            float iconX = drawX + (label.Icon.X + iconUnits / 2 + ox) * u, iconY = drawY + (label.Icon.Y + iconUnits / 2 + oy) * u;
            if (GlyphImage(j.Icon, 255, 255, 255) is { } icon) d.Image(icon, iconX - half, iconY - half, iconX + half, iconY + half, ink);
            if (!l.Allowed) DrawLock(d, iconX + .425f * iconUnits * u, iconY - .4f * iconUnits * u, u * iconUnits / RingTextLayout.SectorIcon,
                RingInk(pointed == s ? Warm : Muted, l.Alpha));
            for (int i = 0; i < label.Title.Count; i++) RingText(d, label.Title[i], ox, oy, u, ink, OnCream(l.Lit));
            if (label.Key is { } key) RingText(d, key, ox, oy, u, ink, OnCream(l.Lit));
        }
        DrawRingCentre(d, u, grant, f, textScale, measure);
        DrawFan(d, u, hover, f, textScale, measure);

        static bool Raised(SectorLook l) => l.Pop > .02f || l.Chosen;
    }

    private void DrawSector(RenderDraw d, int s, SectorLook l, float u, bool pointed)
    {
        if (l.Alpha <= .001f) return;
        Span<Vector2> quad = stackalloc Vector2[4];
        var fill = PanelMotion.Mix(l.Allowed ? Slate : SlateDark, Cream, l.Lit);
        if (l.Flash > 0) fill = PanelMotion.Mix(fill, Gold, .7f * l.Flash);
        var ink = RingInk(fill, l.Alpha);
        float a0 = PaletteGeometry.SectorDegrees(s) - 22.5f;
        for (int piece = 0; piece < 6; piece++)
        {
            float from = a0 + piece * 7.5f, to = from + 7.5f;
            quad[0] = R(PaletteGeometry.InnerRadius, from); quad[1] = R(l.Outer, from);
            quad[2] = R(l.Outer, to); quad[3] = R(PaletteGeometry.InnerRadius, to);
            d.FillPolygon(quad, ink);
        }
        d.Line(R(PaletteGeometry.InnerRadius, a0), R(l.Outer, a0), RingInk(Divider, l.Alpha), 2 * u);
        if (l.Pop > .02f || l.Chosen) d.Line(R(PaletteGeometry.InnerRadius, a0 + 45), R(l.Outer, a0 + 45), RingInk(Divider, l.Alpha), 2 * u);
        // The gold arc sweeps out from the sector's middle along its outer edge as it lights; a locked one shows Warm instead.
        float sweep = Math.Max(l.Lit, l.Flash);
        var edge = !l.Allowed && pointed ? Warm : Gold;
        if (!l.Allowed && pointed) sweep = 1;
        if (sweep <= .001f) return;
        Span<Vector2> arc = stackalloc Vector2[13];
        float centre = a0 + 22.5f, half = 22.5f * ShaperUiMotion.EaseInOut(sweep);
        for (int i = 0; i <= 12; i++) arc[i] = R(l.Outer, centre - half + i * half / 6);
        d.Polyline(arc, RingInk(edge, l.Alpha * Math.Min(1, sweep * 1.5f)), 3 * u, false);
    }

    /// <summary>A small wedge on the centre's rim pointing where the pointer or stick points: gold over a tool, Warm over a
    /// locked one, faint while still in the middle.</summary>
    private void DrawNeedle(RenderDraw d, float u, long now, int pointed, bool allowed)
    {
        bool live = pointerOpening == Palette.Opening && pointerReach >= PaletteGeometry.DeadZone;
        float target = pointed >= 0 ? 1 : live ? RingLook.NeedleLeast : 0;
        float show = motion.NeedleShow.At(now);
        motion.NeedleShow.To(target, now, ShaperUiMotion.HoverMs);
        float aim = live ? pointerDegrees : pointed >= 0 ? PaletteGeometry.SectorDegrees(pointed) : motion.NeedleAngle.Target;
        if (show <= .01f) motion.NeedleAngle.Snap(aim);
        else motion.NeedleAngle.To(ShaperUiMotion.NearestAngle(motion.NeedleAngle.At(now), aim), now, RingLook.NeedleMs);
        if (show <= .01f) return;
        float angle = motion.NeedleAngle.At(now), rim = RingLook.NeedleTip; // on the rim, clear of the words
        var color = RingInk(pointed < 0 ? Caption : allowed ? Gold : Warm, show);
        d.FillTriangle(R(rim, angle), R(rim - RingLook.NeedleUnits, angle - RingLook.NeedleHalfDegrees),
            R(rim - RingLook.NeedleUnits, angle + RingLook.NeedleHalfDegrees), color);
        Span<Vector2> arc = stackalloc Vector2[7];
        for (int i = 0; i < 7; i++) arc[i] = R(PaletteGeometry.InnerRadius - 6, angle - 15 + i * 5);
        d.Polyline(arc, color, 2.5f * u, false);
    }

    // The centre's words last shown, held while the ring closes (a pick must not flash "Pick a tool" on its way out).
    private string centreCaptionText = "", centreTitleText = "", centreDescriptionText = "", centreKeyText = "";
    // The caption's shorter form, where the disc has no room for it (a group's tools: the group's name alone).
    private string centreShortCaption = "";
    private bool centreLocked;

    // The centre's words in capitals, made once per text (a steady ring formats nothing per frame).
    private readonly Dictionary<string, string> upper = new(StringComparer.Ordinal);
    private string Upper(string text)
    {
        if (upper.TryGetValue(text, out var known)) return known;
        if (upper.Count >= 256) upper.Clear();
        return upper[text] = text.ToUpperInvariant();
    }

    // A locked group's reason ("Your group can't use walls & floors"), made once per group name.
    private readonly Dictionary<string, string> groupWhy = new(StringComparer.Ordinal);
    private string GroupWhy(RingGroup g)
    {
        string name = g.Name;
        if (groupWhy.TryGetValue(name, out var known)) return known;
        if (groupWhy.Count >= 64) groupWhy.Clear();
        return groupWhy[name] = ShaperLocale.Get("panel.why.group_cant_use", name.ToLowerInvariant());
    }

    /// <summary>A line of the ring's text, centred on its bounds (ring units, moved by <paramref name="ox"/>, <paramref name="oy"/>).</summary>
    private void RingText(RenderDraw d, RingLine line, float ox, float oy, float u, Color ink, TextStyle style = TextStyle.Shadow) =>
        d.Text(drawX + (line.Bounds.X + line.Bounds.Width / 2 + ox) * u, drawY + (line.Bounds.Y + oy) * u, line.Text, ink, line.Size * u,
            TextAlign.Center, style);

    /// <summary>The style of words on a slice or tile lit this far: dark ink on cream has no shadow (a dark shadow smears it).</summary>
    internal static TextStyle OnCream(float lit) => lit > .5f ? TextStyle.Plain : TextStyle.Shadow;

    // The slices' labels, laid out once per name, key and Text size (measured again each time the ring opens: BandMeasure).
    // One per slice, checked by its words, so drawing a settled ring looks them up without hashing or allocating.
    private readonly (string Title, string Key, float TextScale, SectorLabel Label)?[] sectorLabels = new (string, string, float, SectorLabel)?[PaletteGeometry.Sectors];
    private SectorLabel SectorLabelFor(int sector, string title, string key, float textScale, Func<string, float, (float, float)> measure)
    {
        if (sectorLabels[sector] is { } known && known.TextScale == textScale && known.Title == title && known.Key == key) return known.Label;
        var label = RingTextLayout.Sector(sector, title.ToUpperInvariant(), key, textScale, measure, ShaperJobs.Ring[sector].RingTwoLines);
        sectorLabels[sector] = (title, key, textScale, label);
        return label;
    }

    // The band tiles' words, chosen and measured once per tile (of each section's every level: RingBands.Slot), name and
    // Text size (ToolArcContent.Words, the costly part), and each tile's last placement: a band at rest is placed again only
    // when its wedge moves (unfolding, a hover's lift, a pick), and then without measuring. Opening a group or going back
    // shows another level's tiles, each laid out once.
    private sealed class TileText
    {
        public string Label = "";
        public float TextScale;
        public ToolArcWords? Words;
        public PaletteArc Arc;
        public ToolArcContent? Content;
    }
    private readonly TileText?[] tileTexts = new TileText?[RingBands.Slots];
    private ToolArcContent TileContent(int sector, int group, int tile, PaletteArc arc, float textScale, Func<string, float, (float, float)> measure)
    {
        var t = tileTexts[RingBands.Slot(sector, group, tile)] ??= new();
        // The tile's name as it reads now (no formatting, so a settled band allocates nothing); a change of language changes it.
        string label = BandLabel(sector, group, tile);
        if (t.Words is null || t.TextScale != textScale || t.Label != label)
        {
            var (name, caption) = BandWords(sector, group, tile);
            (t.Label, t.TextScale) = (label, textScale);
            t.Words = ToolArcContent.Words(RingBands.Arc(sector, group, tile), name, caption, measure, textScale,
                RingBands.Tile(sector, group, tile).Kind == BandTileKind.Tool);
            t.Content = null;
        }
        if (t.Content is null || t.Arc != arc) (t.Arc, t.Content) = (arc, ToolArcContent.Layout(arc, t.Words));
        return t.Content;
    }

    /// <summary>A band tile's name: a tool's (without its kind inside a group that names it: "Raise"), a group's, or Back.</summary>
    internal static string BandLabel(int sector, int group, int tile)
    {
        var j = ShaperJobs.Ring[sector];
        var t = RingBands.Tile(sector, group, tile);
        return t.Kind switch
        {
            BandTileKind.Tool => InGroup(j, group) is { NamesKind: true } ? j.Fan[t.Index].InGroupLabel : j.Fan[t.Index].Label,
            BandTileKind.Group => j.RingGroups[t.Index].Name,
            BandTileKind.Back => ShaperLocale.Get("panel.ring.back"),
            _ => "",
        };
    }

    /// <summary>A band tile's words: its name and the line under it (a group's tool count; none for a tool or Back: the centre
    /// says what a tool does and needs). Formats, so only for a tile being laid out.</summary>
    internal static (string Name, string Caption) BandWords(int sector, int group, int tile)
    {
        var j = ShaperJobs.Ring[sector];
        var t = RingBands.Tile(sector, group, tile);
        string name = BandLabel(sector, group, tile);
        return t.Kind switch
        {
            BandTileKind.Group => (name, ShaperLocale.Get("panel.ring.group_tools", RingBands.Tools(sector, t.Index).Count)),
            _ => (name, ""),
        };
    }

    private static RingGroup? InGroup(ShaperJob j, int group) => group >= 0 && group < j.RingGroups.Count ? j.RingGroups[group] : null;

    // The centre's caption over a group's tools ("GROUND · AREA"), made once per section, group and language.
    private readonly (string Section, string Group, string Caption)?[] groupCaptions = new (string, string, string)?[RingBands.Slots];
    private string GroupCaption(int sector, int group)
    {
        var j = ShaperJobs.Ring[sector];
        string section = j.RingTitle, name = j.RingGroups[group].Name;
        ref var known = ref groupCaptions[RingBands.Slot(sector, -1, group)];
        if (known is { } k && k.Section == section && k.Group == name) return k.Caption;
        string caption = ShaperLocale.Get("panel.ring.in_group", section, name).ToUpperInvariant();
        known = (section, name, caption);
        return caption;
    }

    // The same caption's short form, the group's name alone ("AREA"), for a disc too small for the whole caption.
    private readonly (string Group, string Caption)?[] groupShortCaptions = new (string, string)?[RingBands.Slots];
    private string GroupShortCaption(int sector, int group)
    {
        string name = ShaperJobs.Ring[sector].RingGroups[group].Name;
        ref var known = ref groupShortCaptions[RingBands.Slot(sector, -1, group)];
        if (known is { } k && k.Group == name) return k.Caption;
        known = (name, name.ToUpperInvariant());
        return known.Value.Caption;
    }

    /// <summary>Whether a band tile can be used: a tool by its own tab, a group when any of its tools can, Back always.</summary>
    private bool TileAllowed(int sector, int group, int tile)
    {
        var j = ShaperJobs.Ring[sector];
        var t = RingBands.Tile(sector, group, tile);
        switch (t.Kind)
        {
            case BandTileKind.Tool: return ShaperJobs.Allowed(j.Fan[t.Index], session.Grant);
            case BandTileKind.Group:
                var tools = RingBands.Tools(sector, t.Index);
                for (int i = 0; i < tools.Count; i++) if (ShaperJobs.Allowed(j.Fan[tools[i]], session.Grant)) return true;
                return false;
            default: return true;
        }
    }

    /// <summary>Whether a band tile holds the tool in hand: the tool's own tile, or the group it is in.</summary>
    private bool TileHoldsPicked(int sector, int group, int tile)
    {
        var j = ShaperJobs.Ring[sector];
        var t = RingBands.Tile(sector, group, tile);
        switch (t.Kind)
        {
            case BandTileKind.Tool: return IsPicked(j.Fan[t.Index]);
            case BandTileKind.Group:
                var tools = RingBands.Tools(sector, t.Index);
                for (int i = 0; i < tools.Count; i++) if (IsPicked(j.Fan[tools[i]])) return true;
                return false;
            default: return false;
        }
    }

    // The centre's layout for the words showing now and for the ones before (still fading out), and the layouts made since
    // the ring opened (pointing back at a tool lays nothing out again).
    private readonly record struct CentreWords(string Caption, string Title, string Description, string Key, bool Locked, float TextScale,
        string ShortCaption = "");
    private (CentreWords Words, CentreLayout Layout)? centreNow, centreBefore;
    private readonly Dictionary<CentreWords, CentreLayout> centreLayouts = new();
    private CentreLayout CentreFor(in CentreWords words, Func<string, float, (float, float)> measure)
    {
        if (centreNow is { } now && now.Words == words) return now.Layout;
        if (centreBefore is { } before && before.Words == words) { (centreNow, centreBefore) = (before, centreNow); return before.Layout; }
        centreBefore = centreNow;
        if (!centreLayouts.TryGetValue(words, out var layout))
        {
            if (centreLayouts.Count >= 256) centreLayouts.Clear();
            centreLayouts[words] = layout = RingTextLayout.Centre(words.Caption, words.Title, words.Description, words.Key, words.Locked,
                words.TextScale, measure, words.ShortCaption);
        }
        centreNow = (words, layout);
        return layout;
    }

    // The layout a fading layer of the centre belongs to: the one now, or the one before when the layer is the old words.
    private CentreLayout? CentreOf(string text, Func<CentreWords, string> part)
    {
        if (centreNow is { } now && part(now.Words) == text) return now.Layout;
        if (centreBefore is { } before && part(before.Words) == text) return before.Layout;
        return null;
    }

    /// <summary>The centre's words for what the pointer is on: nothing, a section, a tool, a group or the open group's Back.</summary>
    private void DrawRingCentreWords(Protocol.ShaperGrant grant)
    {
        var hover = Palette.Hover;
        int sector = hover.Sector >= 0 ? hover.Sector : pointedSector;
        var j = sector >= 0 ? ShaperJobs.Ring[sector] : null;
        int level = Palette.BandGroup(sector);
        var tile = j is not null && hover.Sector == sector ? RingBands.Tile(sector, level, hover.Tile) : BandTile.None;
        var v = tile.Kind == BandTileKind.Tool ? j!.Fan[tile.Index] : null;
        // The group the centre speaks of: the one pointed at in the band, else the one open.
        var g = j is null ? null : tile.Kind == BandTileKind.Group ? j.RingGroups[tile.Index] : InGroup(j, level);
        bool jobAllowed = j is null || ShaperJobs.Allowed(j, grant);
        bool tileAllowed = j is null || tile.Kind == BandTileKind.None || TileAllowed(sector, level, hover.Tile);
        bool allowed = jobAllowed && tileAllowed;
        centreLocked = !allowed;
        centreShortCaption = "";
        if (v is not null)
        {
            // A tool: its section and group ("GROUND · AREA"), its section, or for MARK AREA's tiles what they are.
            centreCaptionText = g is not null ? GroupCaption(sector, level)
                : Upper(AreaTileShape(v) is not null ? ShaperLocale.Get("panel.ring.area_shape") : j!.RingTitle);
            if (g is not null) centreShortCaption = GroupShortCaption(sector, level);
            centreTitleText = g is { NamesKind: true } ? v.InGroupLabel : v.Label;
        }
        else if (tile.Kind == BandTileKind.Back)
        {
            // Back: the way to the section's groups.
            centreCaptionText = Upper(j!.RingTitle);
            centreTitleText = ShaperLocale.Get("panel.ring.back");
        }
        else if (g is not null)
        {
            // A group pointed at, or the open one (over its section, its Back or a gap): the group, under its section.
            centreCaptionText = Upper(j!.RingTitle);
            centreTitleText = g.Name;
        }
        else
        {
            // (MARK AREA has no kind line, and its own name twice says nothing.)
            centreCaptionText = j is null ? "KILN SHAPER" : j.Id == "area" ? "" : Upper(j.KindLine);
            centreTitleText = j?.RingTitle ?? ShaperLocale.Get("panel.pick_tool");
        }
        centreDescriptionText = j is null ? CentreSentence(null, grant)
            : !jobAllowed ? CentreSentence(j, grant) : v is not null && !allowed ? CentreSentence(v, grant)
            : v is null && g is not null && !allowed ? GroupWhy(g)
            // The most specific words known: what the tool does, else the group's own summary, else the section's.
            : v is not null ? Does(v)
            : j.Id == "area" ? ShaperLocale.Get("panel.ring.mark_area")
            : tile.Kind == BandTileKind.Back ? j.Description : g?.Summary ?? j.Description;
        centreKeyText = j is null || !allowed ? "" : Shortcuts.Card(j.Number);
    }

    // The centre's formatted sentences (how the ring works, why a section or tool is locked), made once per thing, grant and
    // language or key change.
    private (object? Of, Protocol.ShaperGrant? Grant, int Words, string? Text) centreSentence;
    private string CentreSentence(object? of, Protocol.ShaperGrant grant)
    {
        ReadFooterWords(Clock());
        if (centreSentence is { Text: { } known } c && ReferenceEquals(c.Of, of) && ReferenceEquals(c.Grant, grant) && c.Words == footerWords) return known;
        string text = of switch
        {
            ShaperJob j => ShaperJobs.Why(j, grant),
            JobVariant v => WhyVariant(v, grant),
            _ => ShaperLocale.Get("panel.ring.how", ShaperLocale.Key("tools")),
        };
        centreSentence = (of, grant, footerWords, text);
        return text;
    }

    private void DrawRingCentre(RenderDraw d, float u, Protocol.ShaperGrant grant, RingFrame f, float textScale, Func<string, float, (float, float)> measure)
    {
        long now = Clock();
        if (!f.Closing) DrawRingCentreWords(grant);
        float alpha = f.CentreAlpha, slide = RingLook.CentreSlideUnits * u;
        // One layout for the words showing (RingTextLayout.Centre): the name wraps, the description takes the lines the disc
        // has room for at the player's Text size (two where it can, the key's cap and then the caption giving way for that).
        var layout = CentreFor(new(centreCaptionText, centreTitleText, centreDescriptionText, centreKeyText, centreLocked, textScale,
            centreShortCaption), measure);
        // Incoming words rise from below into place; outgoing ones keep rising as they fade.
        float Rise(UiTextLayer t, string current) => (t.Text == current ? 1 - t.Alpha : -(1 - t.Alpha)) * slide / u;
        foreach (var t in centreCaption.Sample(centreCaptionText, now))
            if (CentreOf(t.Text, static w => w.Caption)?.Caption is { } line)
                RingText(d, line, 0, Rise(t, centreCaptionText), u, RingInk(centreLocked ? Warm : Caption, alpha * t.Alpha));
        foreach (var t in centreTitle.Sample(centreTitleText, now))
            if (CentreOf(t.Text, static w => w.Title) is { } owner)
                for (int i = 0; i < owner.Title.Count; i++)
                    RingText(d, owner.Title[i], 0, Rise(t, centreTitleText), u, RingInk(centreLocked ? Sub : Ink, alpha * t.Alpha));
        foreach (var t in centreDescription.Sample(centreDescriptionText, now))
        {
            // A locked tool's reason gets the warm colour, so it reads as the reason.
            bool reason = centreLocked && t.Text == centreDescriptionText;
            if (CentreOf(t.Text, static w => w.Description) is { } owner)
                for (int i = 0; i < owner.Description.Count; i++)
                    RingText(d, owner.Description[i], 0, Rise(t, centreDescriptionText), u, RingInk(reason ? PanelMotion.Mix(Sub, Warm, .75f) : Sub, alpha * t.Alpha));
        }
        if (centreLocked && layout.Lock is { } padlock)
            DrawLock(d, drawX + (padlock.X + padlock.Width / 2) * u, drawY + (padlock.Y + padlock.Height * .53f) * u, padlock.Height / 20 * 1.3f * u, RingInk(Warm, alpha));
        foreach (var t in centreKey.Sample(centreKeyText, now))
        {
            if (t.Text.Length == 0) continue;
            if (CentreOf(t.Text, static w => w.Key) is not { KeyCap: { } cap, Key: { } key }) continue;
            float rise = Rise(t, centreKeyText);
            d.FillRect(drawX + cap.X * u, drawY + (cap.Y + rise) * u, drawX + cap.Right * u, drawY + (cap.Bottom + rise) * u, RingInk(Cream, alpha * t.Alpha), 3 * u);
            RingText(d, key, 0, rise, u, RingInk(DarkInk, alpha * t.Alpha), OnCream(1));
        }
    }

    // Each tool's key, made once (the centre reads it every frame).
    private static readonly Dictionary<string, string> doesKeys = ShaperJobs.Ring.SelectMany(j => j.Variants)
        .ToDictionary(v => v.Id, v => "panel.ring.does." + v.Id.Replace('.', '_').ToLowerInvariant(), StringComparer.Ordinal);

    /// <summary>What a tool does and needs, in one sentence: the ring's middle over its tile ("Paints a path along a curve.").
    /// Short enough for two lines at the largest Text size.</summary>
    internal static string Does(JobVariant v) => ShaperLocale.Get(doesKeys[v.Id]); // text-keys: panel.ring.does.*

    /// <summary>Why one tool of an allowed job is greyed out (its own tab is not the group's).</summary>
    internal static string WhyVariant(JobVariant v, Protocol.ShaperGrant grant) =>
        !grant.CanUse ? (string.IsNullOrWhiteSpace(grant.Text) ? ShaperLocale.Get("panel.why.not_available") : grant.Text)
        : ShaperJobs.Allowed(v, grant) ? "" : ShaperLocale.Get("panel.why.group_cant_use", v.Label.ToLowerInvariant());

    private void DrawFan(RenderDraw d, float u, PaletteHover hover, RingFrame f, float textScale, Func<string, float, (float, float)> measure)
    {
        long now = Clock();
        float reveal = motion.ArcReveal.At(now), angle = motion.ArcAngle.At(now), count = motion.ArcCount.At(now), degrees = motion.ArcDegrees.At(now);
        bool chosenShown = f.ChosenTile >= 0 && f.Chosen > .001f;
        if (reveal <= .001f && !chosenShown) return;
        // Each section's band at the level it shows (or last showed, while fading): its tools, its groups, or a group's.
        int target = motion.FanSector, targetLevel = motion.Level(target), targetCount = target >= 0 ? RingBands.Count(target, targetLevel) : 0;
        int hovered = hover.Sector, hoveredLevel = Palette.BandGroup(hovered);
        string ready = ShaperLocale.Get("panel.ring.ready");
        for (int i = 0; i < PanelMotion.MaxTiles; i++)
        {
            float weight = 0, groupOffset = 0;
            for (int s = 0; s < 8; s++)
            {
                float c = motion.Contents[s].At(now);
                if (c <= .001f) continue;
                int level = motion.Level(s), bandCount = RingBands.Count(s, level);
                if (i < bandCount) weight += c;
                groupOffset += c * RingBands.Offset(s, level, i, bandCount);
            }
            bool selected = hovered >= 0 && i < RingBands.Count(hovered, hoveredLevel) && TileHoldsPicked(hovered, hoveredLevel, i);
            motion.TileFocus[i].To(hover.Tile == i ? 1 : 0, now); motion.TileReady[i].To(selected ? 1 : 0, now);
            // The picked tool stays put and lit while the ring closes toward it; the others fold back with the band.
            bool chosen = chosenShown && f.ChosenTile == i && f.ChosenSector == target;
            if (weight <= .001f && !chosen) continue;
            float focus = motion.TileFocus[i].At(now), readyLit = motion.TileReady[i].At(now);
            float stagger = motion.TileReveal(i, now), press = chosen ? f.Press : 0, flash = chosen ? f.Flash : 0;
            // Tools rise out of the ring as they unfold; hover lifts one outward, a pick presses it in.
            float shift = focus * RingLook.TileLiftUnits - press * RingLook.TilePressUnits - (1 - stagger) * RingLook.TileRiseUnits;
            var a = chosen ? PaletteGeometry.BandArc(angle, i, count, degrees, 1, RingBands.Offset(target, targetLevel, i, count))
                : PaletteGeometry.BandArc(angle, i, count, degrees, reveal, groupOffset);
            var arc = a with { Inner = a.Inner + shift, Outer = a.Outer + shift };
            bool tileAllowed = target < 0 || i >= targetCount || TileAllowed(target, targetLevel, i);
            float tileAlpha = chosen ? f.Chosen / Math.Max(.001f, f.Alpha) : reveal * weight * stagger;
            var fill = PanelMotion.Mix(tileAllowed ? Slate : SlateDark, Cream, focus);
            if (flash > 0) fill = PanelMotion.Mix(fill, Gold, .7f * flash);
            var edge = !tileAllowed && focus > .01f ? Warm : PanelMotion.Mix(Edge, Gold, Math.Max(Math.Max(focus, readyLit), flash));
            DrawToolArc(d, arc, RingInk(fill, tileAlpha), RingInk(edge, tileAlpha), (1 + Math.Max(Math.Max(focus, readyLit), flash) * 1.5f) * u);
            for (int sector = 0; sector < 8; sector++)
            {
                var j = ShaperJobs.Ring[sector];
                int level = motion.Level(sector);
                float alpha = chosen ? (sector == target ? f.Chosen / Math.Max(.001f, f.Alpha) : 0) : motion.Contents[sector].At(now) * reveal * stagger;
                if (alpha <= .001f || i >= RingBands.Count(sector, level)) continue;
                var t = RingBands.Tile(sector, level, i);
                bool allowed = TileAllowed(sector, level, i);
                var ink = RingInk(PanelMotion.Mix(allowed ? Ink : Muted, DarkInk, focus), alpha);
                // The words are chosen for the tile once unfolded, so they do not change while it unfolds.
                var content = TileContent(sector, level, i, arc, textScale, measure);
                var image = content.Icon;
                // A tool shows its picture; a group its first tool's; Back an arrow.
                var (picture, glyph) = t.Kind switch
                {
                    BandTileKind.Tool => VariantPicture(j.Fan[t.Index], 255, 255, 255),
                    BandTileKind.Group => VariantPicture(j.Fan[RingBands.Tools(sector, t.Index)[0]], 255, 255, 255),
                    _ => (GlyphImage("back", 255, 255, 255), true),
                };
                if (picture is not null) d.Image(picture, drawX + image.X * u, drawY + image.Y * u,
                    drawX + image.Right * u, drawY + image.Bottom * u, glyph ? ink : RingInk(allowed ? Color.White : Muted, alpha));
                if (!allowed) DrawLock(d, drawX + image.Right * u, drawY + image.Y * u + 2 * u, .8f * u, RingInk(focus > .01f ? Warm : Muted, alpha));
                void Text(ShaperRect bounds, string text, float size, Color color) =>
                    d.Text(drawX + bounds.X * u, drawY + bounds.Y * u, text, color, size * u, TextAlign.Left, OnCream(focus));
                for (int n = 0; n < content.NameLines.Count; n++) Text(content.NameLines[n].Bounds, content.NameLines[n].Text, content.NameLines[n].Size, ink);
                if (content.CaptionLine is { } captionLine) Text(captionLine.Bounds, captionLine.Text, captionLine.Size, ink);
                if (t.Kind == BandTileKind.Tool && IsPicked(j.Fan[t.Index]))
                {
                    var gold = RingInk(PanelMotion.Mix(Gold, DarkInk, focus), alpha * Math.Max(readyLit, .35f));
                    var r = content.Ready;
                    float tick = r.Height * u;
                    DrawTick(d, drawX + r.X * u - (content.ReadyWord ? tick + 2 * u : 0), drawY + r.Y * u, tick, gold, 1.6f * u);
                    if (content.ReadyWord) Text(content.Ready, ready, content.ReadySize, gold);
                }
            }
        }
    }

    /// <summary>A small padlock centred on (<paramref name="x"/>, <paramref name="y"/>), about 14 × 16 units at
    /// <paramref name="u"/>.</summary>
    private static void DrawLock(RenderDraw d, float x, float y, float u, Color color)
    {
        if (color.A == 0) return;
        d.FillRect(x - 6 * u, y - 1 * u, x + 6 * u, y + 7 * u, color, 1.5f * u);
        Span<Vector2> shackle = stackalloc Vector2[11];
        shackle[0] = new(x - 3.6f * u, y - 1 * u);
        for (int i = 0; i <= 8; i++)
        {
            double a = Math.PI + Math.PI * i / 8;
            shackle[i + 1] = new(x + 3.6f * u * (float)Math.Cos(a), y - 3.5f * u + 3.6f * u * (float)Math.Sin(a));
        }
        shackle[10] = new(x + 3.6f * u, y - 1 * u);
        d.Polyline(shackle, color, 1.8f * u, false);
    }

    /// <summary>A tick mark in the <paramref name="size"/> square at (<paramref name="x"/>, <paramref name="y"/>).</summary>
    private static void DrawTick(RenderDraw d, float x, float y, float size, Color color, float thickness)
    {
        if (color.A == 0) return;
        Span<Vector2> tick = stackalloc Vector2[3];
        tick[0] = new(x, y + size * .55f); tick[1] = new(x + size * .38f, y + size * .9f); tick[2] = new(x + size, y + size * .12f);
        d.Polyline(tick, color, thickness, false);
    }

    private void DrawToolArc(RenderDraw d, PaletteArc arc, Color fill, Color edge, float line)
    {
        if (fill.A == 0 && edge.A == 0) return;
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

    // The ring's measuring function, made once (not a closure per frame or per tool): a text's size in ring units, measured
    // with this frame's draw at the ring's settled unit (not its opening motion) and remembered. The memory and the layouts
    // built on it start over when the unit or the Text size changes and each time the ring opens (the game's font may
    // have arrived since).
    private RenderDraw? measureDraw;
    private float measureUnit = 1, measureTextScale = 1;
    private int measureOpening = -1;
    private readonly Dictionary<(string, float), (float, float)> measured = new();
    private Func<string, float, (float, float)>? bandMeasure;
    private Func<string, float, (float, float)> BandMeasure(RenderDraw d, float u, float textScale)
    {
        measureDraw = d;
        if (u != measureUnit || textScale != measureTextScale || Palette.Opening != measureOpening)
        {
            (measureUnit, measureTextScale, measureOpening) = (u, textScale, Palette.Opening);
            measured.Clear(); Array.Clear(sectorLabels); centreLayouts.Clear();
            foreach (var t in tileTexts) if (t is not null) t.Words = null;
            centreNow = centreBefore = null;
        }
        return bandMeasure ??= (text, size) =>
        {
            if (measured.TryGetValue((text, size), out var known)) return known;
            if (measured.Count > 4096) measured.Clear();
            var m = measureDraw!.MeasureText(text, size * measureUnit);
            return measured[(text, size)] = (m.Width / measureUnit, m.Height / measureUnit);
        };
    }

    /// <summary>Tests: a settled tile of the band at level <paramref name="group"/> (-1: the section's first level) and a slice
    /// label as the ring would draw them now (the Text size read as DrawRing reads it, through the same caches), with
    /// <paramref name="measure"/> standing in for the game's font.</summary>
    internal (SectorLabel Label, ToolArcContent Tile) RingTextNow(int sector, int group, int tile, Func<string, float, (float, float)> measure)
    {
        float textScale = ShaperTextScale.Current;
        var j = ShaperJobs.Ring[sector];
        return (SectorLabelFor(sector, j.RingTitle, Shortcuts.Card(j.Number), textScale, measure),
            TileContent(sector, group, tile, RingBands.Arc(sector, group, tile), textScale, measure));
    }

    /// <summary>Tests: the centre's caption, name and description as the ring would show them now.</summary>
    internal (string Caption, string Title, string Description) CentreNow()
    {
        lock (gate)
        {
            DrawRingCentreWords(session.Grant);
            return (centreCaptionText, centreTitleText, centreDescriptionText);
        }
    }

    /// <summary>Tests: the centre as the ring would lay it out now (<paramref name="measure"/> standing in for the game's font).</summary>
    internal CentreLayout CentreLayoutNow(Func<string, float, (float, float)> measure)
    {
        lock (gate)
        {
            DrawRingCentreWords(session.Grant);
            return RingTextLayout.Centre(centreCaptionText, centreTitleText, centreDescriptionText, centreKeyText, centreLocked,
                ShaperTextScale.Current, measure, centreShortCaption);
        }
    }

    internal static float RingCentreKeyHalfWidth(float textWidth, float u) =>
        Math.Max(13 * u, textWidth / 2 + 8 * u);
}
