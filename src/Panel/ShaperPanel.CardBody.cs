using System.Globalization;
using Kiln;

namespace KilnShaper.Panel;

/// <summary>The rows the tool cards are made of (<see cref="CardBody"/>'s sizes): a section's name, a line of text with a small button
/// at its end, a number in one row, small buttons in one row. They stand on Kiln's own controls; where they go comes from
/// <see cref="NumberRowLayout"/> and <see cref="ButtonRowLayout"/>. Words are measured and made once and kept: the card is drawn every
/// frame.</summary>
public sealed partial class ShaperPanel
{
    // ---- the body's look ----

    // Kiln's stone buttons, sliders and switches at the body's sizes, by the size of the buttons' words.
    private readonly Dictionary<float, UiTokenOverride> bodyTokens = [];
    private (uint Revision, float Text, float Kiln) bodyTokensFor;

    /// <summary>Kiln's controls at the body's sizes; <paramref name="words"/>: the buttons' words as a share of their size.</summary>
    private UiTokenOverride BodyTokens(UiKit k, float words = 1)
    {
        var tokens = k.Tokens;
        float text = Client.ShaperTextScale.Of(k), kiln = Client.ShaperTextScale.KilnOf(k);
        if (bodyTokensFor != (tokens.Revision, text, kiln)) { bodyTokensFor = (tokens.Revision, text, kiln); bodyTokens.Clear(); rowWords.Clear(); rowsLaid.Clear(); }
        if (bodyTokens.TryGetValue(words, out var kept)) return kept;
        return bodyTokens[words] = new UiTokenOverride()
            .SetMetric(UiMetric.ButtonHeight, CardBody.ButtonAt(text))
            // Kiln multiplies a type's own size by its Text size
            .SetType(GameTextStyle.UiButton, tokens.TypeOf(GameTextStyle.UiButton) with { Size = CardBody.ButtonText * text * words / kiln })
            .SetType(GameTextStyle.UiControl, tokens.TypeOf(GameTextStyle.UiControl) with { Size = CardBody.Text * text / kiln });
    }

    // Each text's width in UI units, by its style and size (a "##id" isn't measured).
    private readonly Dictionary<(string Text, GameTextStyle Style, float Size), float> rowWords = [];
    private float WordsWidth(UiKit k, string text, GameTextStyle style, float size)
    {
        if (rowWords.TryGetValue((text, style, size), out float kept)) return kept;
        if (rowWords.Count >= 1024) rowWords.Clear();
        int id = text.IndexOf("##", StringComparison.Ordinal);
        return rowWords[(text, style, size)] = MathF.Ceiling(k.Measure(id >= 0 ? text[..id] : text, style, size).Width / Math.Max(.01f, k.Scale));
    }

    // ---- words ----

    // Section names and the header's caption are capitals, made once.
    private readonly Dictionary<string, string> capitals = [];
    private string Capitals(string words)
    {
        if (!capitals.TryGetValue(words, out string? made)) capitals[words] = made = words.ToUpperInvariant();
        return made;
    }

    // A body that would scroll does without its sections' names and the large picture of its material, and its rows move together.
    // What that spares is noted, so that the next frame knows how tall the whole body would be.
    private bool tightBody;
    private float sparedBody;

    /// <summary>Whether a body has to do without what it can spare, where it may be <paramref name="room"/> tall.</summary>
    internal static bool TightBody(float content, float spared, float? room) => room is { } most && content + spared > most;

    /// <summary>A row ends at <paramref name="bottom"/>, closer to the next one where the body is short of room.</summary>
    private void EndRow(UiDraw ui, UiKit k, float x, float y, float right, float bottom)
    {
        if (tightBody) { float closer = k.U(CardBody.TightRows); bottom -= closer; sparedBody += closer; }
        PanelLayout.Block(ui, k, x, y, right, bottom);
    }

    /// <summary>A section's name in capitals and the rule after it.</summary>
    private void Section(UiDraw ui, UiKit k, string title)
    {
        string name = Capitals(title);
        var c = ui.Cursor;
        float size = Sz(k, CardBody.Caption), y = c.ScreenY + k.U(5), line = k.LineHeight(GameTextStyle.UiCaption, size), right = c.ScreenX + c.AvailWidth;
        if (tightBody) { sparedBody += y + line - c.ScreenY + k.U(CardBody.RowGap); return; }
        k.Text(c.ScreenX, y, name, GameTextStyle.UiCaption, size);
        float rule = c.ScreenX + k.U(WordsWidth(k, name, GameTextStyle.UiCaption, size) + 10);
        if (rule < right) k.Rule(rule, right, y + line / 2, UiToken.Divider, .5f);
        EndRow(ui, k, c.ScreenX, c.ScreenY, right, y + line);
    }

    /// <summary>A sentence, wrapped to the card. Nothing for empty text.</summary>
    private void Sentence(UiDraw ui, UiKit k, string? text, UiToken ink = UiToken.Sub)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        text = DrawnWords.Of(text);
        var c = ui.Cursor;
        float size = k.U(Sz(k, CardBody.Text)), wrap = Math.Max(1, c.AvailWidth - k.U(2));
        float height = ui.MeasureText(text, size, wrap).Height;
        ui.DrawText(UiLayer.Window, c.ScreenX, c.ScreenY, text, k.TokenColor(ink), size, wrap);
        EndRow(ui, k, c.ScreenX, c.ScreenY, c.ScreenX + c.AvailWidth, c.ScreenY + height);
    }

    /// <summary>A value, what repeats it in other words muted after it (<paramref name="beside"/>, under it where it doesn't fit), and a
    /// small button at the right end. True when that was clicked.</summary>
    private bool ValueLine(UiDraw ui, UiKit k, string value, string? beside = null, string? button = null)
    {
        var c = ui.Cursor;
        float size = Sz(k, CardBody.Text), small = Sz(k, CardBody.SmallText), text = Client.ShaperTextScale.Of(k);
        float width = c.AvailWidth / k.Scale, line = k.LineHeight(GameTextStyle.UiControl, size);
        float buttonWide = button is null ? 0 : WordsWidth(k, button, GameTextStyle.UiButton, Sz(k, CardBody.ButtonText)) + CardBody.ButtonPad;
        float high = button is null ? line : Math.Max(line, k.U(CardBody.ButtonAt(text))), room = width - (button is null ? 0 : buttonWide + CardBody.Gap);
        float valueWide = WordsWidth(k, value, GameTextStyle.UiControl, size);
        bool under = beside is not null && valueWide + 8 + WordsWidth(k, beside, GameTextStyle.UiControl, small) > room;
        float y = c.ScreenY + (high - line) / 2, bottom = c.ScreenY + high;
        k.Text(c.ScreenX, y, value, GameTextStyle.UiControl, size, UiToken.Ink);
        if (beside is not null)
        {
            float smaller = (line - k.LineHeight(GameTextStyle.UiControl, small)) / 2;
            k.Text(under ? c.ScreenX : c.ScreenX + k.U(valueWide + 8), under ? y + line : y + smaller, beside, GameTextStyle.UiControl, small, UiToken.Muted);
            if (under) bottom = Math.Max(bottom, y + 2 * line);
        }
        bool clicked = button is not null && SmallButton(ui, k, button, c.ScreenX + k.U(width - buttonWide), c.ScreenY, buttonWide);
        EndRow(ui, k, c.ScreenX, c.ScreenY, c.ScreenX + c.AvailWidth, bottom);
        return clicked;
    }

    // ---- buttons ----

    /// <summary>One of Kiln's buttons at the body's size at (x, y) screen pixels, <paramref name="width"/> units wide.</summary>
    private static bool SmallButton(UiDraw ui, UiKit k, string label, float x, float y, float width, bool selected = false, bool disabled = false)
    {
        PanelLayout.MoveTo(k, x, y);
        bool clicked = ui.ActionButton(label, UiButtonKind.Secondary, new() { Width = width, Selected = selected, Disabled = disabled });
        FeelDraw.AfterButton(ui, label, clicked, selected, disabled);
        return clicked;
    }

    /// <summary>One button of a <see cref="ButtonRow"/>.</summary>
    /// <param name="Hint">What it does or why it can't, under the card's title while the pointer is on it.</param>
    private readonly record struct RowButton(string Label, bool Selected = false, bool Disabled = false, string? Hint = null);

    /// <summary>Where the last <see cref="ButtonRow"/> ended, in screen pixels.</summary>
    private float rowEnd;

    private readonly record struct RowFor(string Id, float Width, float Text, string Label, int Words);
    private readonly Dictionary<RowFor, ButtonRowLayout> rowsLaid = [];

    /// <summary>Small buttons in one row, after <paramref name="label"/> when there is one. Answers which was clicked, or -1.
    /// <paramref name="id"/> names the row; its buttons have the same words until the panel's words change
    /// (<paramref name="version"/>: or until this does).</summary>
    private int ButtonRow(UiDraw ui, UiKit k, string id, ReadOnlySpan<RowButton> buttons, string? label = null, int version = 0)
    {
        if (buttons.Length == 0) return -1;
        var c = ui.Cursor;
        float text = Client.ShaperTextScale.Of(k), width = MathF.Floor(c.AvailWidth / k.Scale), size = Sz(k, CardBody.Text);
        var key = new RowFor(id, width, text, label ?? "", HashCode.Combine(footerWords, version, buttons.Length));
        if (!rowsLaid.TryGetValue(key, out var row))
        {
            if (rowsLaid.Count >= 256) rowsLaid.Clear();
            Span<float> words = stackalloc float[buttons.Length];
            for (int i = 0; i < words.Length; i++) words[i] = WordsWidth(k, buttons[i].Label, GameTextStyle.UiButton, Sz(k, CardBody.ButtonText));
            rowsLaid[key] = row = ButtonRowLayout.Build(words, width, label is null ? 0 : WordsWidth(k, label, GameTextStyle.UiControl, size), text);
        }
        float high = CardBody.ButtonAt(text), line = k.LineHeight(GameTextStyle.UiControl, size), top = c.ScreenY;
        if (label is not null)
        {
            k.Text(c.ScreenX, row.LabelAbove ? top : top + (k.U(high) - line) / 2, label, GameTextStyle.UiControl, size, UiToken.Sub);
            if (row.LabelAbove) top += line + k.U(2);
        }
        int hit = -1;
        rowEnd = c.ScreenX + k.U(row.X[^1] + row.Width[^1]);
        using (ui.TokenOverride(BodyTokens(k, row.Words)))
            for (int i = 0; i < buttons.Length; i++)
            {
                var b = buttons[i];
                if (SmallButton(ui, k, b.Label, c.ScreenX + k.U(row.X[i]), top + row.Line[i] * k.U(high + CardBody.RowGap), row.Width[i], b.Selected, b.Disabled)) hit = i;
                if (b.Hint is not null && Pointed(k, ui.LastItem)) Hint(b.Hint);
            }
        EndRow(ui, k, c.ScreenX, c.ScreenY, c.ScreenX + c.AvailWidth, top + k.U(row.Lines * (high + CardBody.RowGap) - CardBody.RowGap));
        return hit;
    }

    // ---- numbers ----

    private readonly record struct NumberIds(string Less, string Slider, string More);
    private readonly Dictionary<string, NumberIds> numberIds = [];
    private NumberIds IdsOf(string id) => numberIds.TryGetValue(id, out var ids) ? ids
        : numberIds[id] = new("−##" + id + ".less", "##" + id + ".slider", "+##" + id + ".more");

    /// <summary>A number in one row: its label, −, a slider with the value, +, and what the value is in metres
    /// (<paramref name="beside"/>, its room never less than <paramref name="widest"/>). True when it changed.</summary>
    private bool NumberRow(UiDraw ui, UiKit k, string id, string label, ref int value, int min, int max, int step = 1, string format = "%.0f",
        string? beside = null, string? widest = null)
    {
        float number = value;
        if (!NumberRow(ui, k, id, label, ref number, min, max, step, format, beside, widest)) return false;
        int next = Math.Clamp((int)MathF.Round(number), min, max);
        if (next == value) return false;
        value = next;
        return true;
    }

    private bool NumberRow(UiDraw ui, UiKit k, string id, string label, ref float value, float min, float max, float step, string format,
        string? beside, string? widest)
    {
        var c = ui.Cursor;
        float text = Client.ShaperTextScale.Of(k), size = Sz(k, CardBody.Text), small = Sz(k, CardBody.SmallText);
        float metres = Math.Max(NumberRowLayout.Metres * Math.Max(1, text), Math.Max(beside is null ? 0 : WordsWidth(k, beside, GameTextStyle.UiControl, small),
            widest is null ? 0 : WordsWidth(k, widest, GameTextStyle.UiControl, small)));
        var row = NumberRowLayout.Build(c.AvailWidth / k.Scale, WordsWidth(k, label, GameTextStyle.UiControl, size), metres, text);
        var ids = IdsOf(id);
        float x = c.ScreenX, top = c.ScreenY, line = k.LineHeight(GameTextStyle.UiControl, size), high = k.U(Math.Max(CardBody.NumberHeight, CardBody.ButtonAt(text)));
        if (row.LabelAbove) { k.Text(x, top, label, GameTextStyle.UiControl, size, UiToken.Ink); top += line; }
        else k.Text(x, top + (high - line) / 2, label, GameTextStyle.UiControl, size, UiToken.Ink);
        float button = top + (high - k.U(CardBody.ButtonAt(text))) / 2;
        float was = value;
        if (SmallButton(ui, k, ids.Less, x + k.U(row.Less), button, NumberRowLayout.Stepper, disabled: value <= min)) value = Math.Clamp(value - step, min, max);
        PanelLayout.MoveTo(k, x + k.U(row.Slider), top + (high - k.U(CardBody.SliderHeight)) / 2);
        ui.ValueSlider(ids.Slider, ref value, min, max, step, format, new() { Width = row.SliderWidth });
        var slider = ui.LastItem;
        if (SmallButton(ui, k, ids.More, x + k.U(row.More), button, NumberRowLayout.Stepper, disabled: value >= max)) value = Math.Clamp(value + step, min, max);
        bool changed = value != was;
        FeelDraw.ValuePulse(ui, ids.Slider, slider, changed);
        if (beside is not null)
            k.Text(x + k.U(row.End), top + (high - k.LineHeight(GameTextStyle.UiControl, small)) / 2, beside, GameTextStyle.UiControl, small, UiToken.Muted, TextAlign.Right);
        EndRow(ui, k, x, c.ScreenY, x + c.AvailWidth, top + high);
        return changed;
    }

    // "3.5 m" for a row's cells: made when the number, the grid or the language changes.
    private readonly Dictionary<string, (int Cells, double Cell, int Words, string? Text)> metreWords = [];
    private string? MetresOf(string id, int cells)
    {
        if (cellSize <= 0) return null;
        if (metreWords.TryGetValue(id, out var kept) && kept.Cells == cells && kept.Cell == cellSize && kept.Words == footerWords) return kept.Text;
        string text = ShaperLocale.Get("panel.row.metres", cells * cellSize);
        metreWords[id] = (cells, cellSize, footerWords, text);
        return text;
    }

    /// <summary>A number of cells and its metres in one row.</summary>
    private bool CellsRow(UiDraw ui, UiKit k, string id, string label, ref int cells, int min, int max, int step = 1) =>
        NumberRow(ui, k, id, label, ref cells, min, max, step, "%.0f", MetresOf(id, cells));

    /// <summary>A size the player knows as "9 cells across", kept as the cells from the middle (a radius).</summary>
    private bool AcrossRow(UiDraw ui, UiKit k, string id, string label, ref int fromMiddle, int min, int max)
    {
        int across = 2 * fromMiddle + 1;
        if (!NumberRow(ui, k, id, label, ref across, 2 * min + 1, 2 * max + 1, 2, "%.0f", MetresOf(id, across))) return false;
        int next = Math.Clamp((across - 1) / 2, min, max);
        if (next == fromMiddle) return false;
        fromMiddle = next;
        return true;
    }

    /// <summary>A switch with its words, at the body's size.</summary>
    private static bool Switch(UiDraw ui, string label, ref bool on) => ui.Toggle(label, ref on, new() { Compact = true });
}
