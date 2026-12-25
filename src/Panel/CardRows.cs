using Kiln;
using KilnShaper.Client;

namespace KilnShaper.Panel;

/// <summary>What a card's rows are measured with: the panel passes Kiln's kit, the host tests a stand-in font. Asked only while
/// a row is laid out, never on a steady frame.</summary>
internal interface ICardMeasure
{
    /// <summary>The width in UI units of <paramref name="words"/>, on a button or beside a control, <paramref name="size"/> units tall.</summary>
    float Width(string words, float size, bool button);
}

/// <summary>How the rows of the Blueprints, Props, Settings and world tools cards are laid out: a label, its choices or
/// its number and the value on one row, and only where that doesn't fit the label on a line of its own. Pure, in UI units,
/// for the host tests.</summary>
internal static class CardRowRules
{
    /// <summary>The words' sizes at Text size 100 %: a note, a control's label, a button.</summary>
    public const float NoteUnits = 15, LabelUnits = 15, ButtonTextUnits = 14;

    /// <summary>The second line of a list's entry.</summary>
    public const float EntryUnits = 12.5f;

    /// <summary>A body button's height at 100 % (the footer's is 32), and the stone's edge above and under its words.</summary>
    public const float ButtonUnits = 30, ButtonEdgeUnits = 15;

    /// <summary>A text field's or a search box's height at 100 %.</summary>
    public const float FieldUnits = 36, FieldEdgeUnits = 18;

    /// <summary>What a button needs beside its words: the stone's padding (19 a side).</summary>
    public const float ButtonPadUnits = 38;

    /// <summary>Between two controls on a row, between a label and its control, and between two rows.</summary>
    public const float GapUnits = 8, LabelGapUnits = 12, RowGapUnits = 7;

    /// <summary>The least a slider with its value takes, and the most it is given.</summary>
    public const float SliderLeast = 132, SliderMost = 320;

    /// <summary>A row's height at <paramref name="text"/> (Shaper's Text size).</summary>
    public static float RowHeight(float text) => Math.Max(ButtonUnits, ButtonTextUnits * text + ButtonEdgeUnits);

    /// <inheritdoc cref="RowHeight"/>
    public static float FieldHeight(float text) => Math.Max(FieldUnits, LabelUnits * text + FieldEdgeUnits);

    /// <summary>A row of choices: where its label goes and which choice starts a new line.</summary>
    /// <param name="LabelOver">The label has a line of its own: it and all its choices don't fit one row.</param>
    /// <param name="Label">The width the label takes beside its choices, with the gap after it.</param>
    public readonly record struct ChoiceRow(bool LabelOver, float Label, float[] Widths, bool[] Breaks);

    /// <summary>Lays out <paramref name="label"/> (may be empty) and <paramref name="choices"/> in <paramref name="room"/> units.
    /// <paramref name="column"/>: the least the label takes, so the controls of rows under each other line up.
    /// <paramref name="labelBeside"/>: where the choices need more than one line anyway, the label stays beside the first
    /// unless that costs one more.</summary>
    public static ChoiceRow Choices(ICardMeasure measure, string label, ReadOnlySpan<string> choices, float room, float text, float column = 0,
        bool labelBeside = false)
    {
        var widths = new float[choices.Length];
        float all = GapUnits * Math.Max(0, choices.Length - 1);
        for (int i = 0; i < choices.Length; i++) all += widths[i] = ButtonWidth(measure, choices[i], text);
        float beside = label.Length == 0 ? 0 : Math.Max(column, MathF.Ceiling(measure.Width(label, LabelUnits * text, false)) + LabelGapUnits);
        bool over = label.Length > 0 && beside + all > room;
        // aligned with the rows around it only while that keeps it on one row
        if (over && (column > 0 || labelBeside))
        {
            float own = MathF.Ceiling(measure.Width(label, LabelUnits * text, false)) + LabelGapUnits;
            if (own + all <= room || labelBeside && own + widths.Max() <= room && Lines(widths, room - own) <= Lines(widths, room)) { beside = own; over = false; }
        }
        var breaks = PanelLayout.Wrap(widths, over || label.Length == 0 ? room : Math.Max(1, room - beside), GapUnits, out var fitted);
        return new(over, over ? 0 : beside, fitted, breaks);

        static int Lines(float[] widths, float room) => PanelLayout.Wrap(widths, room, GapUnits, out _).Count(starts => starts);
    }

    /// <summary>A button's width for its words.</summary>
    public static float ButtonWidth(ICardMeasure measure, string words, float text) =>
        MathF.Ceiling(measure.Width(CardRows.Shown(words), ButtonTextUnits * text, true)) + ButtonPadUnits + 2;

    /// <summary>A step through a few sizes: its label, −, what it is now, +.</summary>
    /// <param name="Label">The width the label takes, with the gap after it: where − starts.</param>
    /// <param name="Value">The room between − and +, without the gaps, wide enough for the widest value.</param>
    /// <param name="Width">All of it.</param>
    public readonly record struct StepperRow(float Label, float Step, float Value, float Width);

    /// <summary>Lays out a stepper whose values are never wider than <paramref name="widest"/>: two of them stand beside each
    /// other where the card has room.</summary>
    public static StepperRow Stepper(ICardMeasure measure, string label, string widest, float text)
    {
        float step = RowHeight(text), words = MathF.Ceiling(measure.Width(label, LabelUnits * text, false)) + LabelGapUnits,
            value = MathF.Ceiling(measure.Width(widest, LabelUnits * text, false)) + 2;
        return new(words, step, value, words + 2 * step + 2 * GapUnits + value);
    }

    /// <summary>A number's row: its label, −, the slider with the value, +.</summary>
    /// <param name="LabelOver">The label has a line of its own.</param>
    /// <param name="Less">Where − starts; the slider and + follow it with <see cref="GapUnits"/> between them.</param>
    public readonly record struct NumberRow(bool LabelOver, float Less, float Step, float Slider, float SliderWidth, float More);

    /// <summary>Lays out a number's row in <paramref name="room"/> units; <paramref name="column"/> as in <see cref="Choices"/>.</summary>
    public static NumberRow Number(ICardMeasure measure, string label, float room, float text, float column = 0)
    {
        float step = RowHeight(text), least = SliderLeast * Math.Max(1, text), ends = 2 * step + 2 * GapUnits;
        float beside = Math.Max(column, MathF.Ceiling(measure.Width(label, LabelUnits * text, false)) + LabelGapUnits);
        bool over = beside + ends + least > room;
        float left = over ? 0 : beside;
        float slider = Math.Clamp(room - left - ends, 1, SliderMost * Math.Max(1, text));
        return new(over, left, step, left + step + GapUnits, slider, left + step + GapUnits + slider + GapUnits);
    }
}

/// <summary>Draws the rows of <see cref="CardRowRules"/> with Kiln's own controls at a size that leaves room for the
/// card: buttons smaller than the footer's, words as tall as the footer's line. A row is laid out once and again only when its
/// words, its room or the look change. Render thread, inside <see cref="Begin"/>.</summary>
internal static class CardRows
{
    // One card draws on the render thread; the picture tests draw several on their own threads.
    [ThreadStatic] private static Dictionary<string, Row>? rows;
    [ThreadStatic] private static Dictionary<string, (float Size, float Wrap, uint Look, float Height)>? notes;
    [ThreadStatic] private static Dictionary<string, string>? capitals;
    [ThreadStatic] private static (UiTokenOverride Tokens, uint Revision, float Text, float Kiln)? look;
    [ThreadStatic] private static KitMeasure? kitMeasure;

    /// <summary>The body's controls between <see cref="Begin"/> and Dispose.</summary>
    internal readonly struct Look(UiTokenScope tokens, UiDraw.PopScope spacing) : IDisposable
    {
        public void Dispose() { spacing.Dispose(); tokens.Dispose(); }
    }

    /// <summary>The body's look: its buttons, fields and words at this card's size, and less space between two rows.</summary>
    public static Look Begin(UiDraw ui, UiKit k)
    {
        float text = ShaperTextScale.Of(k), kiln = ShaperTextScale.KilnOf(k);
        var tokens = k.Tokens;
        if (look is not { } kept || kept.Revision != tokens.Revision || kept.Text != text || kept.Kiln != kiln)
        {
            var made = new UiTokenOverride()
                .SetMetric(UiMetric.ButtonHeight, CardRowRules.RowHeight(text))
                .SetMetric(UiMetric.ControlHeight, CardRowRules.FieldHeight(text))
                // Kiln multiplies a type's own size by its Text size
                .SetType(GameTextStyle.UiButton, tokens.TypeOf(GameTextStyle.UiButton) with { Size = CardRowRules.ButtonTextUnits * text / kiln })
                .SetType(GameTextStyle.UiControl, tokens.TypeOf(GameTextStyle.UiControl) with { Size = CardRowRules.LabelUnits * text / kiln });
            look = kept = (made, tokens.Revision, text, kiln);
        }
        return new(ui.TokenOverride(kept.Tokens), ui.PushVar(UiStyleVar.ItemSpacing, k.U(CardRowRules.GapUnits), k.U(CardRowRules.RowGapUnits)));
    }

    /// <summary>The part of a label a player sees ("Save##blueprint.save": Save).</summary>
    public static string Shown(string label)
    {
        int id = label.IndexOf("##", StringComparison.Ordinal);
        return id >= 0 ? label[..id] : label;
    }

    /// <summary>The room a row has, in UI units.</summary>
    public static float Room(UiDraw ui, UiKit k) => Math.Max(1, ui.Cursor.AvailWidth / Math.Max(.01f, k.Scale) - 1);

    /// <summary>Whether the pointer is over the rows drawn since the cursor was at <paramref name="top"/>.</summary>
    public static bool Pointed(UiDraw ui, float top)
    {
        if (ui.Pointer is not { } p) return false;
        var c = ui.Cursor;
        return p.Y >= top && p.Y < c.ScreenY && p.X >= c.ScreenX && p.X < c.ScreenX + c.AvailWidth;
    }

    /// <summary>A section's caption in gold capitals with the thin rule after it.</summary>
    public static void Heading(UiDraw ui, UiKit k, string caption, float above = 6)
    {
        var c = ui.Cursor;
        float size = 13 * ShaperTextScale.Of(k), line = k.LineHeight(GameTextStyle.UiCaption, size), top = c.ScreenY + k.U(above);
        capitals ??= new(StringComparer.Ordinal);
        if (!capitals.TryGetValue(caption, out var shown))
        {
            if (capitals.Count >= 128) capitals.Clear();
            capitals[caption] = shown = caption.ToUpper(System.Globalization.CultureInfo.CurrentCulture);
        }
        k.Text(c.ScreenX, top, shown, GameTextStyle.UiCaption, size, UiToken.CaptionGold);
        float x = c.ScreenX + (shown.Length == 0 ? 0 : k.Measure(shown, GameTextStyle.UiCaption, size).Width + k.U(12)), right = c.ScreenX + c.AvailWidth;
        if (x < right) k.Rule(x, right, top + line / 2, UiToken.Divider, .5f);
        PanelLayout.ClaimAt(ui, k, c.ScreenX, c.ScreenY, c.AvailWidth, k.U(above) + line);
    }

    /// <summary>A line of plain words, wrapped, as tall as the footer's.</summary>
    public static void Note(UiDraw ui, UiKit k, string? words, UiToken ink = UiToken.Sub)
    {
        if (string.IsNullOrWhiteSpace(words)) return;
        words = DrawnWords.Of(words);
        var c = ui.Cursor;
        float size = k.U(CardRowRules.NoteUnits * ShaperTextScale.Of(k)), wrap = Math.Max(1, c.AvailWidth - 1);
        ui.DrawText(UiLayer.Window, c.ScreenX, c.ScreenY, words, k.TokenColor(ink), size, wrap);
        PanelLayout.ClaimAt(ui, k, c.ScreenX, c.ScreenY, wrap, NoteHeight(ui, k, words, size, wrap));
    }

    /// <summary>What the pointed control does, in a place that is always as tall as the longest of <paramref name="all"/>: the
    /// card never changes its height under the pointer.</summary>
    public static void Explain(UiDraw ui, UiKit k, string words, ReadOnlySpan<string> all)
    {
        var c = ui.Cursor;
        float size = k.U(CardRowRules.NoteUnits * ShaperTextScale.Of(k)), wrap = Math.Max(1, c.AvailWidth - 1), height = 0;
        foreach (string each in all) height = Math.Max(height, NoteHeight(ui, k, DrawnWords.Of(each), size, wrap));
        if (words.Length > 0) ui.DrawText(UiLayer.Window, c.ScreenX, c.ScreenY, DrawnWords.Of(words), k.TokenColor(UiToken.Sub), size, wrap);
        PanelLayout.ClaimAt(ui, k, c.ScreenX, c.ScreenY, wrap, height);
    }

    private static float NoteHeight(UiDraw ui, UiKit k, string words, float size, float wrap)
    {
        notes ??= new(StringComparer.Ordinal);
        uint now = k.Tokens.Revision;
        if (notes.TryGetValue(words, out var kept) && kept.Size == size && kept.Wrap == wrap && kept.Look == now) return kept.Height;
        if (notes.Count >= 256) notes.Clear();
        float height = ui.MeasureText(words, size, wrap).Height;
        notes[words] = (size, wrap, now, height);
        return height;
    }

    /// <summary>A small button as wide as its words, beside the last item when <paramref name="beside"/> and it fits.</summary>
    public static bool Button(UiDraw ui, UiKit k, string label, UiButtonKind kind = UiButtonKind.Secondary, bool selected = false,
        bool disabled = false, bool beside = false)
    {
        float width = ButtonUnits(k, label);
        if (beside) PanelLayout.Beside(ui, k, width);
        bool clicked = ui.ActionButton(label, kind, new() { Selected = selected, Disabled = disabled, Width = Math.Min(width, Room(ui, k)) });
        FeelDraw.AfterButton(ui, label, clicked, selected, disabled);
        return clicked;
    }

    /// <summary>How wide <see cref="Button"/> makes this button, in UI units.</summary>
    public static float ButtonUnits(UiKit k, string label)
    {
        var row = Of(null, k, label, "", 0, 1);
        if (row.Stale)
        {
            row.Label = CardRowRules.ButtonWidth(Measure(k), label, ShaperTextScale.Of(k));
            row.Stale = false;
        }
        return row.Label;
    }

    /// <summary>A label and its choices as buttons, on one row where they fit; answers the choice clicked, or -1.</summary>
    /// <param name="disabled">A bit for each choice that can't be picked now.</param>
    /// <param name="drawn">Gets where each button is, when given.</param>
    /// <param name="labelBeside">See <see cref="CardRowRules.Choices"/>.</param>
    public static int Choice(UiDraw ui, UiKit k, string id, string label, ReadOnlySpan<string> choices, int selected, uint disabled = 0, float column = 0,
        UiItem[]? drawn = null, bool labelBeside = false)
    {
        var row = Of(ui, k, id, label, column, choices.Length);
        if (!row.Stale)
            for (int i = 0; i < choices.Length && !row.Stale; i++) row.Stale = !string.Equals(row.Words[i], choices[i], StringComparison.Ordinal);
        if (row.Stale)
        {
            var laid = CardRowRules.Choices(Measure(k), label, choices, row.Room, ShaperTextScale.Of(k), column, labelBeside);
            (row.LabelOver, row.Label, row.Widths, row.Breaks) = (laid.LabelOver, laid.Label, laid.Widths, laid.Breaks);
            row.Words = choices.ToArray();
            row.Buttons = new PanelButton[choices.Length];
            for (int i = 0; i < choices.Length; i++) row.Buttons[i] = new(choices[i] + "##" + id + "." + i, Compact: false);
            row.Stale = false;
        }
        for (int i = 0; i < row.Buttons.Length; i++)
        {
            bool on = i == selected, off = (disabled >> i & 1) != 0;
            if (row.Buttons[i].Selected != on || row.Buttons[i].Disabled != off) row.Buttons[i] = row.Buttons[i] with { Selected = on, Disabled = off };
        }
        if (row.Buttons.Length == 0) return -1;
        if (label.Length > 0) Label(ui, k, label, row.LabelOver, row.Label);
        return PanelButtonRow.Draw(ui, k, row.Buttons, row.Widths, row.Breaks, drawn);
    }

    /// <summary>A card's pages: a row of choices without a label. True when another page was picked.</summary>
    public static bool Pages(UiDraw ui, UiKit k, string id, ReadOnlySpan<string> labels, ref int selected)
    {
        int clicked = Choice(ui, k, id, "", labels, selected);
        if (clicked < 0 || clicked == selected) return false;
        selected = clicked;
        return true;
    }

    /// <summary>The words of a row of choices, always in the same array: a steady row makes nothing.</summary>
    public static string[] Fill<T>(ref string[]? words, IReadOnlyList<T> of, Func<T, string> word)
    {
        if (words is null || words.Length != of.Count) words = new string[of.Count];
        for (int i = 0; i < words.Length; i++) words[i] = word(of[i]);
        return words;
    }

    /// <summary>A number on one row: its label, −, the slider with its value, +. True when it changed.</summary>
    public static bool Number(UiDraw ui, UiKit k, string id, string label, ref float value, float min, float max, float step,
        string format = "%.0f", float column = 0)
    {
        var row = Of(ui, k, id, label, column, 0);
        if (row.Stale)
        {
            row.Number = CardRowRules.Number(Measure(k), label, row.Room, ShaperTextScale.Of(k), column);
            row.Less = "##" + id + ".less"; row.More = "##" + id + ".more"; row.Slider = "##" + id + ".slider";
            row.Stale = false;
        }
        var n = row.Number;
        if (n.LabelOver) Label(ui, k, label, true, 0);
        var c = ui.Cursor;
        float x = c.ScreenX, y = c.ScreenY, high = k.U(n.Step);
        if (!n.LabelOver) LabelText(k, label, x, y, high);
        bool less = Step(k, row.Less, x + k.U(n.Less), y, high, plus: false, value <= min);
        float sx = x + k.U(n.Slider), wide = k.U(n.SliderWidth);
        PanelLayout.MoveTo(k, sx, y);
        ui.PlaceNextWidget(sx, y, sx + wide, y + high);
        float before = value;
        bool changed = ui.ValueSlider(row.Slider, ref value, min, max, step, format, new() { Width = n.SliderWidth });
        var slider = ui.LastItem;
        bool more = Step(k, row.More, x + k.U(n.More), y, high, plus: true, value >= max);
        if (less || more) { value = Math.Clamp(before + (more ? step : -step), min, max); changed |= value != before; }
        FeelDraw.ValuePulse(ui, row.Slider, slider, changed);
        PanelLayout.ClaimAt(ui, k, x, y, c.AvailWidth, high);
        return changed;
    }

    /// <summary>One of a few sizes: its label, −, <paramref name="value"/>, +; beside the last item when <paramref name="beside"/>
    /// and it fits. Answers -1 or 1 for the button clicked, else 0.</summary>
    public static int Stepper(UiDraw ui, UiKit k, string id, string label, string value, string widest, bool least, bool most, bool beside = false)
    {
        var row = Of(null, k, id, label, 0, -2);
        if (row.Stale)
        {
            row.Sized = CardRowRules.Stepper(Measure(k), label, widest, ShaperTextScale.Of(k));
            row.Less = "##" + id + ".less"; row.More = "##" + id + ".more";
            row.Stale = false;
        }
        var s = row.Sized;
        if (beside) PanelLayout.Beside(ui, k, s.Width);
        var c = ui.Cursor;
        float x = c.ScreenX, y = c.ScreenY, high = k.U(s.Step), size = CardRowRules.LabelUnits * ShaperTextScale.Of(k);
        LabelText(k, label, x, y, high);
        bool less = Step(k, row.Less, x + k.U(s.Label), y, high, plus: false, least);
        float middle = x + k.U(s.Label + s.Step + CardRowRules.GapUnits + s.Value / 2);
        k.Text(middle - k.Measure(value, GameTextStyle.UiControl, size).Width / 2, y + (high - k.LineHeight(GameTextStyle.UiControl, size)) / 2, value,
            GameTextStyle.UiControl, size);
        bool more = Step(k, row.More, x + k.U(s.Width - s.Step), y, high, plus: true, most);
        PanelLayout.ClaimAt(ui, k, x, y, k.U(s.Width), high);
        return more ? 1 : less ? -1 : 0;
    }

    private static bool Step(UiKit k, string id, float x, float y, float side, bool plus, bool disabled)
    {
        var t = FeelDraw.Tile(k, id, x, y, x + side, y + side, false, disabled);
        float cx = (t.X0 + t.X1) / 2, cy = (t.Y0 + t.Y1) / 2, s = Math.Min(t.Width, t.Height) * .2f, width = Math.Max(1.5f, k.U(2));
        var ink = k.TokenColor(disabled ? UiToken.Muted : t.Cream ? UiToken.FocusInk : UiToken.Ink);
        FeelDraw.Stroke(k.Draw, cx - s, cy, cx + s, cy, width, ink);
        if (plus) FeelDraw.Stroke(k.Draw, cx, cy - s, cx, cy + s, width, ink);
        // a number at its end greys its sign out; a lock would say it isn't allowed
        if (t.Item.Focused) k.Focus(t.X0, t.Y0, t.X1, t.Y1);
        return t.Clicked && !disabled;
    }

    /// <summary>A switch with its words after it, beside the last item when <paramref name="beside"/> and it fits.
    /// <paramref name="column"/>: where it starts then, so that switches under each other line up.</summary>
    public static bool Switch(UiDraw ui, UiKit k, string label, ref bool value, bool disabled = false, bool beside = false, float column = 0)
    {
        if (beside)
        {
            var row = Of(null, k, label, "", 0, -1);
            if (row.Stale)
            {
                // the switch and the gap before its words (Kiln's compact one: 46 and 12 units)
                row.Label = 66 + MathF.Ceiling(Measure(k).Width(Shown(label), CardRowRules.LabelUnits * ShaperTextScale.Of(k), false));
                row.Stale = false;
            }
            if (column <= 0) PanelLayout.Beside(ui, k, row.Label);
            else
            {
                float gap = ui.Cursor.ScreenX + k.U(column) - ui.LastItem.MaxX;
                if (gap >= k.U(CardRowRules.GapUnits) && column + row.Label <= Room(ui, k)) ui.SameLine(0, gap);
            }
        }
        return ui.Toggle(label, ref value, new() { Compact = true, Disabled = disabled });
    }

    /// <summary>A label before a control on the same row (or on a line of its own). <paramref name="field"/>: that control is a
    /// text field, a little taller than a button.</summary>
    public static void Label(UiDraw ui, UiKit k, string label, bool over, float units, bool field = false)
    {
        if (over) { Note(ui, k, label, UiToken.Ink); return; }
        var c = ui.Cursor;
        float text = ShaperTextScale.Of(k), high = k.U(field ? CardRowRules.FieldHeight(text) : CardRowRules.RowHeight(text));
        LabelText(k, label, c.ScreenX, c.ScreenY, high);
        PanelLayout.ClaimAt(ui, k, c.ScreenX, c.ScreenY, k.U(units), high);
        ui.SameLine(0, 0);
    }

    /// <summary>A few words beside the last item (a page number), or under it where they don't fit.</summary>
    public static void Words(UiDraw ui, UiKit k, string words, bool field = false, UiToken ink = UiToken.Sub)
    {
        float units = WordUnits(k, words), text = ShaperTextScale.Of(k), size = CardRowRules.LabelUnits * text;
        PanelLayout.Beside(ui, k, units);
        var c = ui.Cursor;
        float high = k.U(field ? CardRowRules.FieldHeight(text) : CardRowRules.RowHeight(text));
        k.Text(c.ScreenX, c.ScreenY + (high - k.LineHeight(GameTextStyle.UiControl, size)) / 2, words, GameTextStyle.UiControl, size, ink);
        PanelLayout.ClaimAt(ui, k, c.ScreenX, c.ScreenY, k.U(units), high);
    }

    /// <summary>What came of something: beside the last item where it fits, else wrapped on lines of its own.</summary>
    public static void Say(UiDraw ui, UiKit k, string words)
    {
        if (words.Length == 0) return;
        if (WordUnits(k, words) <= Room(ui, k)) Words(ui, k, words);
        else Note(ui, k, words);
    }

    /// <summary>An entry of a list: its name with, smaller under it, what there is to know about it, <paramref name="units"/> wide.
    /// Its buttons follow on the same row.</summary>
    public static void Entry(UiDraw ui, UiKit k, BlueprintTexts texts, string name, string more, float units)
    {
        var c = ui.Cursor;
        float text = ShaperTextScale.Of(k), size = CardRowRules.LabelUnits * text, small = CardRowRules.EntryUnits * text, width = k.U(units - CardRowRules.GapUnits);
        float first = k.LineHeight(GameTextStyle.UiControl, size), second = k.LineHeight(GameTextStyle.UiControl, small);
        BlueprintTexts.Draw(k, texts.Fit(name, GameTextStyle.UiControl, size, 11, width, first, 1), c.ScreenX, c.ScreenY, GameTextStyle.UiControl, UiToken.Ink);
        BlueprintTexts.Draw(k, texts.Fit(more, GameTextStyle.UiControl, small, 10, width, second, 1), c.ScreenX, c.ScreenY + first, GameTextStyle.UiControl, UiToken.Sub);
        PanelLayout.ClaimAt(ui, k, c.ScreenX, c.ScreenY, k.U(units), Math.Max(first + second, k.U(CardRowRules.RowHeight(text))));
        ui.SameLine(0, 0);
    }

    /// <summary>How wide <see cref="Words"/> are, in UI units.</summary>
    public static float WordUnits(UiKit k, string words)
    {
        var row = Of(null, k, words, "words", 0, 0);
        if (row.Stale)
        {
            row.Label = MathF.Ceiling(Measure(k).Width(words, CardRowRules.LabelUnits * ShaperTextScale.Of(k), false)) + 2;
            row.Stale = false;
        }
        return row.Label;
    }

    private static void LabelText(UiKit k, string label, float x, float y, float high)
    {
        float size = CardRowRules.LabelUnits * ShaperTextScale.Of(k);
        k.Text(x, y + (high - k.LineHeight(GameTextStyle.UiControl, size)) / 2, label, GameTextStyle.UiControl, size);
    }

    /// <summary>The widest of <paramref name="labels"/> with the gap after it: the column the controls of these rows start at.</summary>
    public static float Column(UiKit k, string id, ReadOnlySpan<string> labels)
    {
        var row = Of(null, k, id, "", 0, labels.Length);
        if (!row.Stale)
            for (int i = 0; i < labels.Length && !row.Stale; i++) row.Stale = !string.Equals(row.Words[i], labels[i], StringComparison.Ordinal);
        if (row.Stale)
        {
            row.Words = labels.ToArray();
            row.Label = 0;
            foreach (string each in labels)
                row.Label = Math.Max(row.Label, MathF.Ceiling(Measure(k).Width(each, CardRowRules.LabelUnits * ShaperTextScale.Of(k), false)) + CardRowRules.LabelGapUnits);
            row.Stale = false;
        }
        return row.Label;
    }

    /// <summary>One row as it was laid out last, and for what.</summary>
    private sealed class Row
    {
        public (string Label, float Room, float Scale, float Text, uint Look, float Column, int Count) For;
        public float Room, Label;
        public bool Stale, LabelOver;
        public string[] Words = [];
        public PanelButton[] Buttons = [];
        public float[] Widths = [];
        public bool[] Breaks = [];
        public CardRowRules.NumberRow Number;
        public CardRowRules.StepperRow Sized;
        public string Less = "", More = "", Slider = "";
    }

    /// <param name="ui">Null: how wide the region is makes no difference to this row.</param>
    private static Row Of(UiDraw? ui, UiKit k, string id, string label, float column, int count)
    {
        rows ??= new(StringComparer.Ordinal);
        if (!rows.TryGetValue(id, out var row))
        {
            if (rows.Count >= 512) rows.Clear(); // another language, a long list
            rows[id] = row = new() { Stale = true };
        }
        float room = ui is null ? 0 : Room(ui, k);
        var now = (label, room, k.Scale, ShaperTextScale.Of(k), k.Tokens.Revision, column, count);
        if (row.For != now) { row.For = now; row.Stale = true; }
        row.Room = room;
        return row;
    }

    private static ICardMeasure Measure(UiKit k) => (kitMeasure ??= new()).For(k);

    private sealed class KitMeasure : ICardMeasure
    {
        private UiKit? kit;
        public KitMeasure For(UiKit k) { kit = k; return this; }
        public float Width(string words, float size, bool button) =>
            kit!.Measure(words, button ? GameTextStyle.UiButton : GameTextStyle.UiControl, size).Width / Math.Max(.01f, kit.Scale);
    }
}
