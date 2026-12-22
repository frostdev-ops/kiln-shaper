using Kiln;

namespace KilnShaper.Panel;

/// <summary>Focused pages and label-first numbers for the small tool cards. Uses the normal Kiln controls (and their
/// feedback) with Shaper's feel over them (<see cref="FeelDraw"/>): the chosen page's gold underline slides between pages,
/// and a number's value pulses when it changes. Pure grid/number geometry is also used by the layout evidence.</summary>
internal static class TabCardControls
{
    // each thread that draws has its own words: the tests draw cards beside each other
    [ThreadStatic] private static string[]? props, chests, zones, tuning, settings;
    private static readonly string[] propsKeys = ["panel.pages.props.choose", "panel.pages.props.position", "panel.pages.props.move", "panel.pages.props.hammer"],
        chestKeys = ["panel.pages.chests.look", "panel.pages.chests.loot", "panel.pages.chests.lock", "panel.pages.chests.saved"],
        zoneKeys = ["panel.pages.zones.rules", "panel.pages.zones.world", "panel.pages.zones.altars"],
        tuningKeys = ["panel.pages.tuning.tools", "panel.pages.tuning.hammer"],
        settingsKeys = ["panel.pages.settings.display", "panel.pages.settings.saving", "panel.pages.settings.kept"];
    private static string PageWord(string key) => ShaperLocale.Get(key); // text-keys: panel.pages.props.*, panel.pages.chests.*, panel.pages.zones.*, panel.pages.tuning.*, panel.pages.settings.*

    internal static string[] PropsPages => CardRows.Fill(ref props, propsKeys, PageWord);
    internal static string[] ChestPages => CardRows.Fill(ref chests, chestKeys, PageWord);
    internal static string[] ZonePages => CardRows.Fill(ref zones, zoneKeys, PageWord);
    internal static string[] TuningPages => CardRows.Fill(ref tuning, tuningKeys, PageWord);
    internal static string[] SettingsPages => CardRows.Fill(ref settings, settingsKeys, PageWord);

    public static bool Pages(UiDraw ui, UiKit kit, string id, IReadOnlyList<string> labels, ref int selected)
    {
        // At large UI scales a fitted card can be narrower than its labels. A single choice menu keeps the primary
        // action visible instead of turning navigation into several screens of wrapped chips. This is never free text.
        if (CompactPages(ui.Cursor.AvailWidth, kit.Scale, labels.Count, BodyRoom ?? ui.Cursor.AvailHeight))
            return Menu(ui, id, labels, ref selected);
        int current = selected;
        int clicked = PanelButtonRow.Draw(ui, kit, labels.Select((label, i) =>
            new PanelButton(label + "##" + id + "." + i, Selected: i == current)).ToArray());
        if (clicked < 0 || clicked == selected) return false;
        selected = clicked;
        return true;
    }

    /// <summary>The choices as one menu, always one row.</summary>
    public static bool Menu(UiDraw ui, string id, IReadOnlyList<string> labels, ref int selected)
    {
        ui.NextItemWidth(Math.Max(1, ui.Cursor.AvailWidth - 2));
        return ui.Combo("##" + id, ref selected, labels);
    }

    /// <summary>The most a card's body can be in pixels while the card is as tall as its content (the card sets it around its
    /// body): there the height left under the cursor says nothing. Null: that height counts.</summary>
    [ThreadStatic] internal static float? BodyRoom;

    internal static bool CompactPages(float pixels, float scale, int count, float height = float.PositiveInfinity) =>
        pixels / Math.Max(.01f, scale) < 400 || count > 6 || height / Math.Max(.01f, scale) < 400;

    public static bool Number(UiDraw ui, UiKit kit, string id, string label, ref float value,
        float min, float max, float step, string format = "%.1f")
    {
        PanelLayout.Note(ui, label);
        var widths = NumberWidths(ui.Cursor.AvailWidth, kit.Scale);
        bool changed = false;
        string less = "−##" + id + ".less", sliderId = "##" + id + ".slider", more = "+##" + id + ".more";
        if (ui.ActionButton(less, UiButtonKind.Secondary, new() { Width = widths.Stepper, Compact = true }))
        { value = Math.Clamp(value - step, min, max); changed = true; }
        FeelDraw.AfterButton(ui, less, changed, false, false);
        ui.SameLine(0, kit.U(8));
        changed |= ui.ValueSlider(sliderId, ref value, min, max, step, format, new() { Width = widths.Slider });
        var slider = ui.LastItem;
        ui.SameLine(0, kit.U(8));
        bool up = ui.ActionButton(more, UiButtonKind.Secondary, new() { Width = widths.Stepper, Compact = true });
        FeelDraw.AfterButton(ui, more, up, false, false);
        if (up) { value = Math.Clamp(value + step, min, max); changed = true; }
        FeelDraw.ValuePulse(ui, sliderId, slider, changed);
        return changed;
    }

    // Widths are UI units; the label has its own wrapped line and never steals the slider's space.
    internal static (float Stepper, float Slider) NumberWidths(float pixels, float scale)
    {
        float available = Math.Max(1, pixels / Math.Max(.01f, scale) - 2);
        float stepper = Math.Min(40, Math.Max(1, (available - 18) / 3));
        return (stepper, Math.Max(1, Math.Min(300, available - stepper * 2 - 16)));
    }

    /// <summary>Tiles with a name under each. <paramref name="grow"/>: how much Kiln's Text size grows the name's row
    /// (UiKit.TextGrow, 1 to 1.4; the name is 15 units, a line of 18).</summary>
    internal static TabCardGrid Grid(float pixels, float scale, float preferredSide = 70, float grow = 1)
    {
        float gap = 8 * scale, side = Math.Min(preferredSide * scale, Math.Max(1, pixels));
        int columns = Math.Max(1, Math.Min(8, (int)((pixels + gap) / (side + gap))));
        return new(columns, side, gap, side + (14 + 18 * Math.Max(1, grow)) * scale);
    }
}

internal readonly record struct TabCardGrid(int Columns, float Side, float Gap, float RowHeight)
{
    public ShaperRect Tile(float x, float y, int index) => new(x + index % Columns * (Side + Gap), y + index / Columns * RowHeight, Side, Side);
    public float Height(int count) => Math.Max(1, (count + Columns - 1) / Columns) * RowHeight - Gap;
    public float Width => Columns * (Side + Gap) - Gap;
}
