using System.Globalization;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Ops;

namespace KilnShaper.Panel;

public sealed partial class ShaperPanel
{
    public bool PickerOpen => Palette.Open;
    public bool PickerHeld => Palette.Mode == PaletteMode.Held;
    public string? ToolSummary { get { lock (gate) return armedTool?.Summary
        ?? (VariantOf(job) is { } v && FragmentRepair(v) ? FragmentRepairName + " · marked area" : null); } }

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
            OpenPanel(); placed = false;
        }
    }

    internal bool IsPicked(JobVariant v) => VariantOf(job)?.Id == v.Id &&
        (KindOf(v) is not (JobKind.Aimed or JobKind.Brush) || armedTool is not null);

    // Wheel changes live on the armed tool, not in the last card. Never revert them on opening settings or cycling tools.
    private void SyncArmedSettings()
    {
        if (armedTool is not BrushDabTool brush || job is null) return;
        var p = brush.Settings;
        radius = (int)Math.Clamp(Math.Ceiling(ShaperToolText.Number(p, "radius", radius)), 0, BrushPreset.MaxSize);
        strength = (int)Math.Clamp(Math.Round(ShaperToolText.Number(p, "strength", 1) * 100), 0, 100);
        brushFalloff = p.GetValueOrDefault("falloff", "none");
    }

    private void DrawToolStrip(RenderDraw d, float width, float height, ShaperUiLayout? layout = null)
    {
        layout ??= new(width, height, ShaperHints.Scale(width, height));
        long now = Clock();
        float u = layout.HudUnit, alpha = motion.Strip.At(now);
        var b = layout.Strip;
        d.FillRect(b.X, b.Y, b.Right, b.Bottom, PanelMotion.Fade(SlateDark, alpha), 4 * u);
        d.Rect(b.X, b.Y, b.Right, b.Bottom, PanelMotion.Fade(Edge, alpha), 4 * u, u);
        string title = armedTool?.Name ?? (VariantOf(job) is { } v && KindOf(v) == JobKind.Area ? AreaToolLabel(v) + " · marked area" : "Select");
        foreach (var t in motion.StripTitle.Sample(title, now))
            d.Text(b.X + 14 * u, b.Y + 8 * u, t.Text, PanelMotion.Fade(Gold, alpha * t.Alpha), 16 * u);
        string settings = armedTool?.Summary ?? (HasPreview ? Message : "Left click: corner 1 · Right click: corner 2");
        if (armedTool is not null && settings.StartsWith(title + " · ", StringComparison.Ordinal)) settings = settings[(title.Length + 3)..];
        // The key legends get their own reserved column; fit by measured pixels, not a character count.
        foreach (var t in motion.StripSettings.Sample(settings, now))
            d.Text(b.X + 14 * u, b.Y + 29 * u, FitPixels(d, t.Text, 13 * u, b.Width - 245 * u), PanelMotion.Fade(Sub, alpha * t.Alpha), 13 * u);
        d.Text(b.Right - 14 * u, b.Y + 10 * u, "G · Tool settings", PanelMotion.Fade(Ink, alpha), 15 * u, TextAlign.Right);
        if (showTips) d.Text(b.Right - 14 * u, b.Y + 30 * u, "Tab · Pick tools", PanelMotion.Fade(Sub, alpha), 12 * u, TextAlign.Right);
    }

    internal static string FitPixels(RenderDraw d, string text, float size, float width)
    {
        while (text.Length > 0 && d.MeasureText(text, size).Width > width)
            text = text[..^1];
        return text;
    }

    // Typed brushes retain their own draft (including fractional sizes, mixes, masks and fixed level). Edit their live
    // dictionary rather than rebuilding them from a stale ring card. All choices are visual; never a text box.
    private void DrawExternalBrushSettings(UiDraw ui, UiKit k, BrushDabTool brush)
    {
        PanelLayout.Note(ui, brush.Name + " · Tool settings");
        if (PanelLayout.Button(ui, k, "Back to world · G##external.world")) Close();
        PanelLayout.Note(ui, "G or Tab returns to the world. Shift + wheel changes size; Alt + wheel changes strength.");
        var values = new Dictionary<string, string>(brush.Settings);
        float size = (float)ShaperToolText.Number(values, "radius", ShaperToolText.Number(values, "size", 4));
        float power = (float)ShaperToolText.Number(values, "strength", 1) * 100;
        bool changed = ui.ValueSlider("Size in cells", ref size, 0, Math.Max(64, size), .5f, "%.1f");
        if (changed) values["radius"] = values["size"] = size.ToString("R", CultureInfo.InvariantCulture);
        if (ui.ValueSlider("Strength", ref power, 0, 100, 1, "%.0f%%"))
        { values["strength"] = (power / 100d).ToString("R", CultureInfo.InvariantCulture); changed = true; }
        foreach (var (id, label) in new[] { ("none", "Firm edge"), ("linear", "Fading edge"), ("smooth", "Soft edge") })
            if (Chip(ui, "external.edge." + id, label, values.GetValueOrDefault("falloff", "none") == id))
            { values["falloff"] = id; changed = true; }
        ui.SectionDivider("Material");
        if (Chip(ui, "external.ground", "Use the ground's own material", !values.ContainsKey("pattern") && !values.ContainsKey("material")))
        { values.Remove("pattern"); values.Remove("material"); changed = true; }
        var c = ui.Cursor;
        float side = k.U(48), gap = k.U(8);
        int cols = Math.Max(1, (int)(c.AvailWidth / (side + gap))), i = 0;
        foreach (var choice in Materials.Choices)
        {
            float x = c.ScreenX + i % cols * (side + gap), y = c.ScreenY + i / cols * (side + gap);
            string id = choice.Material.ToString(CultureInfo.InvariantCulture);
            var (click, item) = k.Hit("##external.material." + id, x, y, x + side, y + side);
            k.ItemSlot(x, y, x + side, y + side, Ui.ItemImage(choice.Icon), values.GetValueOrDefault("material") == id || values.GetValueOrDefault("pattern") == id, item);
            if (item.Hovered) k.Tip(x, y, choice.Name, c.ScreenX + c.AvailWidth);
            if (click) { values["material"] = id; values.Remove("pattern"); changed = true; }
            i++;
        }
        if (i > 0) PanelLayout.Block(ui, k, c.ScreenX, c.ScreenY, c.ScreenX + c.AvailWidth, c.ScreenY + ((i + cols - 1) / cols) * (side + gap));
        if (changed) incoming.Enqueue(() => brush.Use(values));
    }
}
