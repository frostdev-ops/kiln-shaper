using System.Numerics;
using System.Globalization;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Ops;

namespace KilnShaper.Panel;

public sealed partial class ShaperPanel
{
    public bool PickerOpen => Palette.Open;
    public bool PickerHeld => Palette.Mode == PaletteMode.Held;
    /// <summary>The panel's own tool in one line, or null for Select.</summary>
    public string? ToolSummary { get { lock (gate) return armedTool?.Summary ?? AreaInHand?.Summary; } }

    /// <summary>G opens the current settings without choosing again, losing a preview, or requiring a held key.</summary>
    public void OpenToolSettings()
    {
        lock (gate)
        {
            if (disposed || !session.Connected || !session.Grant.CanUse) return;
            if (State.Open && !Palette.Open) { Close(); return; }
            SyncArmedSettings();
            Palette.Escape();
            if (job is null && armedTool is null) { OpenJob("area"); return; }
            OpenPanel();
        }
    }

    internal bool IsPicked(JobVariant v) => AreaTileShape(v) is { } shape
        ? job?.Id == "area" && shape == session.Area.Chosen
        : VariantOf(job)?.Id == v.Id && (KindOf(v) is not (JobKind.Aimed or JobKind.Brush) || armedTool is not null);

    /// <summary>The shape an Area tile picks (its <c>sel shape=</c> value); null for any other tile. The Area tiles show the
    /// shape the server holds, so a typed <c>//sel sphere</c> lights the Ball tile.</summary>
    internal static Selections.AreaForm? AreaTileShape(JobVariant v) =>
        v is { Kind: JobKind.Action, Op: "sel" } ? Selections.AreaGuide.OfTile(v.Value) : null;

    // Wheel changes live on the armed tool, not in the last card. Never revert them on opening settings or cycling tools.
    private void SyncArmedSettings()
    {
        if (armedTool is not BrushDabTool brush || job is null) return;
        var p = brush.Settings;
        radius = (int)Math.Clamp(Math.Ceiling(ShaperToolText.Number(p, "radius", radius)), 0, BrushPreset.MaxSize);
        strength = (int)Math.Clamp(Math.Round(ShaperToolText.Number(p, "strength", 1) * 100), 0, 100);
        brushFalloff = p.GetValueOrDefault("falloff", "none");
    }

    // The strip's last title, and when it changed (a feature's tool, such as a prop being copied, changes it without a pick).
    private string? stripTitleSeen;
    private long stripTitleChangedAt;

    /// <summary>The bottom line in Shaper mode: the tool in hand and its settings, a small light for the preview (building,
    /// ready for Enter, being placed, placed, refused), and the keys. It slides in and out; a tool change sweeps gold across.</summary>
    private void DrawToolStrip(RenderDraw d, float width, float height, ShaperUiLayout? layout = null)
    {
        layout ??= LayoutFor(width, height);
        long now = Clock();
        float u = layout.HudUnit, alpha = motion.Strip.At(now);
        // Kiln's Text size: the words grow and the strip with them (ShaperUiLayout makes it taller, never shorter than 100 %).
        float ts = layout.TextScale, g = ShaperTextScale.Grow(ts);
        if (alpha <= .001f) return;
        var (title, settings) = StripText();
        if (stripTitleSeen is not null && stripTitleSeen != title) stripTitleChangedAt = now;
        stripTitleSeen = title;
        var status = LightNow();
        var result = StripLight.Result(Signals, now);
        bool refused = result is { Signal: UiSignal.Refused };
        float flash = result?.Pulse ?? 0;
        var flashColor = refused ? Warm : Good;
        // Slides up into place (and back down when it leaves); a refusal gives it a short shake.
        float dy = (1 - alpha) * RingLook.StripSlideUnits * u;
        float dx = refused && result is { At: var refusedAt } ? ShaperUiMotion.Shake(now, refusedAt, RingLook.ShakeMs) * RingLook.StripShakeUnits * u : 0;
        var b = layout.Strip with { X = layout.Strip.X + dx, Y = layout.Strip.Y + dy };
        Color Show(Color c, float a = 1) => PanelMotion.Fade(c, alpha * a);
        long sweepAt = StripLight.SweepAt(Signals, stripTitleChangedAt);
        float sweep = RingLook.Linear(now, sweepAt, RingLook.StripSweepMs);
        bool sweeping = sweep < 1 && sweepAt > 0;
        var edge = PanelMotion.Mix(Edge, sweeping ? Gold : flashColor, sweeping ? 1 - sweep : flash);
        d.FillRect(b.X, b.Y, b.Right, b.Bottom, Show(PanelMotion.Mix(SlateDark, flashColor, .22f * flash)), 4 * u);
        if (sweeping) DrawStripSweep(d, b, u, ShaperUiMotion.EaseInOut(sweep), alpha);
        d.Rect(b.X, b.Y, b.Right, b.Bottom, Show(edge), (1 + (sweeping ? 1 - sweep : flash)) * u, 4 * u);

        float cx = b.X + 22 * u, cy = b.Y + b.Height / 2, textX = b.X + 40 * u;
        DrawStripLight(d, cx, cy, u, now, status, result, alpha);

        // The key legends get their own column on the right, as wide as they measure; the title and the settings fit in the rest.
        // Read and measured once a second (a rebound key, another language, a font that has just loaded), not every frame.
        ReadFooterWords(now);
        if (stripKeys.Settings is null || stripKeys.At != footerWordsAt || stripKeys.Size != ts * u)
        {
            string settingsWords = ShaperLocale.Get("panel.strip.settings_key", ShaperLocale.Key("settings"));
            string toolsWords = ShaperLocale.Get("panel.strip.tools_key", ShaperLocale.Key("tools"));
            stripKeys = (footerWordsAt, ts * u, settingsWords, toolsWords, d.MeasureText(settingsWords, 15 * ts * u).Width, d.MeasureText(toolsWords, 12 * ts * u).Width);
        }
        string settingsKey = stripKeys.Settings, toolsKey = stripKeys.Tools;
        float legend = Math.Max(stripKeys.SettingsWidth, showTips ? stripKeys.ToolsWidth : 0) + 14 * u;
        float room = Math.Max(0, b.Right - legend - 16 * u - textX);
        // The title slides in from the right as the old one slides out to the left.
        float titleWidth = 0;
        foreach (var t in motion.StripTitle.Sample(title, now))
        {
            float slide = (t.Text == title ? 1 - t.Alpha : -(1 - t.Alpha)) * RingLook.StripTitleSlideUnits * u;
            string shown = FitPixels(d, t.Text, 16 * ts * u, room);
            d.Text(textX + slide, b.Y + 8 * g * u, shown, Show(Gold, t.Alpha), 16 * ts * u);
            if (t.Text == title && status == StripStatus.Ready) titleWidth = d.MeasureText(shown, 16 * ts * u).Width;
        }
        if (status == StripStatus.Ready && titleWidth > 0)
        {
            // Ready: the confirm key, breathing gold, right after the title.
            string key = ShaperLocale.Key("confirm");
            float breathe = ShaperUiMotion.Breathe(now), kw = d.MeasureText(key, 12 * ts * u).Width + 12 * u;
            float kx = textX + titleWidth + 10 * u, ky = b.Y + 8 * g * u;
            if (kx + kw < textX + room)
            {
                d.FillRect(kx, ky, kx + kw, ky + 18 * g * u, Show(Cream), 3 * u);
                d.Rect(kx - u, ky - u, kx + kw + u, ky + (18 * g + 1) * u, Show(Gold, .35f + .65f * breathe), 1.5f * u, 3 * u);
                d.Text(kx + kw / 2, ky + 2 * g * u, key, Show(DarkInk), 12 * ts * u, TextAlign.Center);
            }
        }
        foreach (var t in motion.StripSettings.Sample(settings, now))
            d.Text(textX, b.Y + 29 * g * u, FitPixels(d, t.Text, 13 * ts * u, room), Show(Sub, t.Alpha), 13 * ts * u);
        d.Text(b.Right - 14 * u, b.Y + 10 * g * u, settingsKey, Show(Ink), 15 * ts * u, TextAlign.Right);
        if (showTips) d.Text(b.Right - 14 * u, b.Y + 30 * g * u, toolsKey, Show(Sub), 12 * ts * u, TextAlign.Right);

        // Placing an edit: a thin meter along the bottom (a travelling segment while the server has not counted yet).
        if (status == StripStatus.Applying)
        {
            motion.Meter.To(Job.Fraction, now, ShaperUiMotion.HoverMs);
            float x0 = b.X + 6 * u, x1 = b.Right - 6 * u, y = b.Bottom - 4 * u, fraction = motion.Meter.At(now);
            d.FillRect(x0, y, x1, y + 2 * u, Show(Divider), u);
            if (fraction > .005f) d.FillRect(x0, y, x0 + (x1 - x0) * fraction, y + 2 * u, Show(Gold), u);
            else
            {
                float p = (float)(now % RingLook.SpinMs) / RingLook.SpinMs, seg = (x1 - x0) * .2f, at = x0 + (x1 - x0 + seg) * p - seg;
                d.FillRect(Math.Max(x0, at), y, Math.Min(x1, at + seg), y + 2 * u, Show(Gold), u);
            }
        }
        else motion.Meter.Snap(0);
    }

    private (long At, float Size, string Settings, string Tools, float SettingsWidth, float ToolsWidth) stripKeys;

    /// <summary>A soft gold band crossing the strip (left to right as <paramref name="t"/> goes 0 → 1), in a few steps.</summary>
    private static void DrawStripSweep(RenderDraw d, ShaperRect b, float u, float t, float alpha)
    {
        const int steps = 6;
        float band = 90 * u, step = band / steps, centre = b.X - band / 2 + (b.Width + band) * t;
        for (int i = 0; i < steps; i++)
        {
            float x0 = centre - band / 2 + i * step, x1 = x0 + step;
            float weight = 1 - MathF.Abs((i + .5f) / steps * 2 - 1); // peaks in the middle of the band
            x0 = Math.Max(x0, b.X + 2 * u); x1 = Math.Min(x1, b.Right - 2 * u);
            if (x1 <= x0) continue;
            d.FillRect(x0, b.Y + 2 * u, x1, b.Bottom - 2 * u, PanelMotion.Fade(Gold, alpha * .28f * weight * (1 - t * .5f)));
        }
    }

    /// <summary>The strip's light at (<paramref name="x"/>, <paramref name="y"/>): a result's tick or cross while it flashes,
    /// else a spinner while building, a breathing gold dot when ready, a progress ring while placing, a faint dot at rest.</summary>
    private static void DrawStripLight(RenderDraw d, float x, float y, float u, long now, StripStatus status,
        (UiSignal Signal, float Pulse, long At)? result, float alpha)
    {
        Color Show(Color c, float a = 1) => PanelMotion.Fade(c, alpha * a);
        if (result is { } r)
        {
            float pop = ShaperUiMotion.EaseOutBack(RingLook.Linear(now, r.At, 220)), s = 7 * u * pop;
            float fade = Math.Min(1, r.Pulse * 3);
            if (r.Signal == UiSignal.Applied)
            {
                d.FillCircle(x, y, 10 * u * pop, Show(Good, .25f * fade), 24);
                Span<Vector2> tick = stackalloc Vector2[3];
                tick[0] = new(x - s, y); tick[1] = new(x - s * .3f, y + s * .7f); tick[2] = new(x + s, y - s * .7f);
                d.Polyline(tick, Show(Good, fade), 2.2f * u, false);
            }
            else
            {
                d.FillCircle(x, y, 10 * u * pop, Show(Warm, .25f * fade), 24);
                d.Line(x - s * .7f, y - s * .7f, x + s * .7f, y + s * .7f, Show(Warm, fade), 2.2f * u);
                d.Line(x - s * .7f, y + s * .7f, x + s * .7f, y - s * .7f, Show(Warm, fade), 2.2f * u);
            }
            return;
        }
        switch (status)
        {
            case StripStatus.Building:
                StripArc(d, x, y, 7 * u, (float)(now % RingLook.SpinMs) / RingLook.SpinMs * 360, 110, Show(Caption), 2 * u);
                break;
            case StripStatus.Ready:
            {
                float breathe = ShaperUiMotion.Breathe(now);
                d.FillCircle(x, y, (6 + 4 * breathe) * u, Show(Gold, .18f + .12f * (1 - breathe)), 24);
                d.FillCircle(x, y, 4.5f * u, Show(Gold), 16);
                break;
            }
            case StripStatus.Applying:
                d.Circle(x, y, 7 * u, Show(Divider), 2 * u, 24);
                StripArc(d, x, y, 7 * u, (float)(now % RingLook.SpinMs) / RingLook.SpinMs * 360, 70, Show(Gold), 2 * u);
                break;
            default:
                d.FillCircle(x, y, 2.5f * u, Show(Edge, .7f), 12);
                break;
        }
    }

    private static void StripArc(RenderDraw d, float x, float y, float radius, float startDegrees, float sweepDegrees, Color color, float thickness)
    {
        Span<Vector2> arc = stackalloc Vector2[9];
        for (int i = 0; i < arc.Length; i++)
        {
            float a = (startDegrees + sweepDegrees * i / (arc.Length - 1)) * MathF.PI / 180;
            arc[i] = new(x + radius * MathF.Cos(a), y + radius * MathF.Sin(a));
        }
        d.Polyline(arc, color, thickness, false);
    }

    // ---- what the player holds (HandState): the panel's share of it, and the strip's two lines from it ----

    private HandState? hand;
    private IShaperTool? featureTool; // the tool in use when it is a feature's (Props, a curve), not the panel's

    /// <inheritdoc/>
    public void InHand(HandState now) { lock (gate) { hand = now; featureTool = ReferenceEquals(now.Armed, armedTool) ? null : now.Armed; } }

    /// <summary>The tool strip's two lines. With no tool armed the second is the panel's own: its message while a preview shows,
    /// the slope of a Wedge in the marked area, or how the area is marked.</summary>
    internal (string Title, string Settings) StripText()
    {
        lock (gate)
            return (hand?.Title ?? ShaperLocale.Get("badge.select"),
                hand?.Values ?? (HasPreview ? Message : WedgeAreaReadout() ?? Selections.AreaGuide.Strip(session.Area.Chosen)));
    }

    private (string Name, string Title)? areaTitle; // "Walls · marked area", kept while the tool's name stays
    private (Dictionary<byte, int> Of, string Text)? areaMix;

    /// <inheritdoc/>
    public HandTool? AreaInHand
    {
        get
        {
            lock (gate)
            {
                if (armedTool is not null || VariantOf(job) is not { } v || KindOf(v) != JobKind.Area) return null;
                string name = AreaToolLabel(v);
                if (areaTitle is not { } kept || kept.Name != name) areaTitle = kept = (name, ShaperLocale.Get("panel.strip.marked_area", name));
                bool repair = FragmentRepair(v);
                return new(HandKind.AreaTool, repair ? HandWords.Fragments : v.Op, name)
                {
                    Summary = kept.Title,
                    Height = v.Op is "raise" or "lower" ? amount : null,
                    Strength = v.Op is "smooth" or "flatten" && !repair ? StrengthFor(v) / 100d : null,
                    Material = AreaMaterial(v),
                };
            }
        }
    }

    // The material MakeDraft would send for it.
    private HandMaterial AreaMaterial(JobVariant v)
    {
        if (UsesGroundsOwn(v)) return new(HandMaterialKind.Own);
        if (!v.NeedsMaterial) return default;
        if (WaterFor(v)) return new(HandMaterialKind.Water);
        if (mix.Count > 0)
        {
            if (areaMix is not { } kept || !SameMix(kept.Of)) areaMix = kept = (new(mix), string.Join(",", mix.OrderBy(x => x.Key).Select(x => $"{x.Key}:{x.Value}")));
            return new(HandMaterialKind.Mix, Mix: kept.Text);
        }
        return air ? new(HandMaterialKind.Air) : material == 0 ? default : new(HandMaterialKind.One, material);
    }

    /// <summary>The strip's light, by the rules of the card's status chip: "ready" only when Enter would really place it.</summary>
    private StripStatus LightNow() => StripLight.Status(State.Phase, Job.Active, !PreviewStale() && !SiteApplyBlocked);

    /// <inheritdoc/>
    public HandPreview PreviewInHand
    {
        get
        {
            lock (gate)
            {
                var phase = LightNow() switch
                {
                    StripStatus.Applying => HandPhase.Running,
                    StripStatus.Building => HandPhase.Building,
                    StripStatus.Ready => HandPhase.Ready,
                    // Ready but not to be placed: a blocked site, or the next preview is on its way (R, M, Q + wheel).
                    _ when State.Phase == PreviewPhase.Ready => SiteApplyBlocked ? HandPhase.Refused : HandPhase.Building,
                    _ => StripLight.Result(Signals, Clock()) is { Signal: UiSignal.Refused } ? HandPhase.Refused : HandPhase.Following,
                };
                if (State.Draft is not { } draft) return new(phase);
                var own = armedTool as PanelTool;
                bool ofHand = own?.OwnPreviewShown == true;
                // A paste, and what features stage ("prop-place"), don't use the area the preview was sent with.
                var box = draft.Operation == "paste" ? ofHand ? own!.Spot : null
                    : draft.Operation is "undo" or "redo" || draft.Operation.Contains('-') ? null
                    // Raise, Lower and Level reach past the marked area, but the marked area is what the player marked
                    : AreaReach.Reaches(draft.Operation) && session.Selection.Selection is { } marked ? marked.Bounds : frozenSelection?.Bounds;
                string id = HandWords.IdOf(draft.Operation, draft.Parameters?.GetValueOrDefault(ShaperToolIds.Material), draft.Parameters?.GetValueOrDefault("fragments"));
                return new(phase, phase == HandPhase.Running ? (int)(Job.Fraction * 100) : 0, id, box, ofHand);
            }
        }
    }

    /// <summary><paramref name="text"/>, or its start and "…" when wider than <paramref name="width"/> pixels at
    /// <paramref name="size"/> pixels.</summary>
    internal static string FitPixels(RenderDraw d, string text, float size, float width) =>
        RingWords.Shorten(text, size, width, d, static (draw, t, s) => draw.MeasureText(t, s).Width);

    // Typed brushes retain their own draft (including fractional sizes, mixes, masks and fixed level). Edit their live
    // dictionary rather than rebuilding them from a stale ring card. All choices are visual; never a text box.
    private void DrawExternalBrushSettings(UiDraw ui, UiKit k, BrushDabTool brush)
    {
        PanelLayout.Note(ui, ShaperLocale.Get("panel.strip.brush_settings", brush.Name));
        if (PanelLayout.Button(ui, k, ShaperLocale.Get("panel.footer.world", ShaperLocale.Key("settings")) + "##external.world")) Close();
        PanelLayout.Note(ui, ShaperLocale.Get("panel.strip.brush_help", ShaperLocale.Key("settings"), ShaperLocale.Key("tools"), ShaperLocale.Key("size_pair"), ShaperLocale.Key("strength_pair")));
        var values = brush.Settings; // read only; the first change below makes a copy
        Dictionary<string, string>? edited = null;
        Dictionary<string, string> Edit() => edited ??= new(values);
        float size = (float)ShaperToolText.Number(values, "radius", ShaperToolText.Number(values, "size", 4));
        float power = (float)ShaperToolText.Number(values, "strength", 1) * 100;
        if (ui.ValueSlider(ShaperLocale.Get("panel.strip.brush_size"), ref size, 0, Math.Max(64, size), .5f, "%.1f"))
            Edit()["radius"] = Edit()["size"] = size.ToString("R", CultureInfo.InvariantCulture);
        if (ui.ValueSlider(ShaperLocale.Get("panel.strip.brush_strength"), ref power, 0, 100, 1, "%.0f%%"))
            Edit()["strength"] = (power / 100d).ToString("R", CultureInfo.InvariantCulture);
        foreach (var (id, label) in new[] { ("none", ShaperLocale.Get("panel.ground.edge.none")), ("linear", ShaperLocale.Get("panel.ground.edge.linear")), ("smooth", ShaperLocale.Get("panel.ground.edge.smooth")) })
            if (Chip(ui, "external.edge." + id, label, values.GetValueOrDefault("falloff", "none") == id))
                Edit()["falloff"] = id;
        ui.SectionDivider(ShaperLocale.Get("panel.material.heading"));
        if (Chip(ui, "external.ground", ShaperLocale.Get("panel.strip.ground_material"), !values.ContainsKey("pattern") && !values.ContainsKey("material")))
        { Edit().Remove("pattern"); Edit().Remove("material"); }
        var c = ui.Cursor;
        float side = k.U(48), gap = k.U(8);
        int cols = Math.Max(1, (int)(c.AvailWidth / (side + gap))), count = Materials.Choices.Count;
        var rows = PanelLayout.RowsInView(c.ScreenY, side + gap, (count + cols - 1) / cols, c.WindowY, c.WindowY + c.WindowHeight);
        for (int i = rows.First * cols; i < count && i < rows.End * cols; i++)
        {
            var choice = Materials.Choices[i];
            float x = c.ScreenX + i % cols * (side + gap), y = c.ScreenY + i / cols * (side + gap);
            string id = choice.Material.ToString(CultureInfo.InvariantCulture);
            var (click, item) = FeelDraw.Slot(k, "##external.material." + id, x, y, x + side, y + side, Ui.ItemImage(choice.Icon), values.GetValueOrDefault("material") == id || values.GetValueOrDefault("pattern") == id);
            if (Pointed(k, item)) k.Tip(x, y, choice.Name, c.ScreenX + c.AvailWidth);
            if (click) { Edit()["material"] = id; Edit().Remove("pattern"); }
        }
        if (count > 0) PanelLayout.Block(ui, k, c.ScreenX, c.ScreenY, c.ScreenX + c.AvailWidth, c.ScreenY + ((count + cols - 1) / cols) * (side + gap));
        if (edited is { } next) incoming.Enqueue(() => brush.Use(next));
    }
}
