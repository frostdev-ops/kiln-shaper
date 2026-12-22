using Kiln;

namespace KilnShaper.Panel;

/// <summary>What the card's footer layout measures with: the panel passes Kiln's kit and window (<see cref="UiKit"/>,
/// <see cref="UiDraw"/>); the host tests pass a stand-in font. Called only while a layout is built, never on a steady frame.</summary>
internal interface IFooterMeasure
{
    /// <summary>The width in UI units a Kiln button needs for <paramref name="label"/> (<see cref="PanelLayout.ButtonUnits"/>).</summary>
    float ButtonUnits(string label, bool compact);

    /// <summary>A Kiln button's height in pixels (<see cref="UiKit.ButtonHeight"/>).</summary>
    float ButtonHeight(bool compact);

    /// <summary>The height in pixels of <paramref name="text"/> drawn at <paramref name="size"/> pixels (0: the current font)
    /// wrapped at <paramref name="wrap"/> pixels: what <see cref="UiDraw.DrawText(UiLayer, float, float, string, Color, float, float)"/>
    /// draws for the same arguments (<see cref="UiDraw.MeasureText(string, float, float)"/>).</summary>
    float TextHeight(string text, float size, float wrap);
}

/// <summary>Everything the card's footer layout depends on. The panel builds a new layout only when this changes (a message,
/// a label, the card's width, the UI scale, the text size or the language), so a steady footer measures nothing; comparing
/// two inputs allocates nothing.</summary>
/// <param name="Width">The footer region's width in pixels (the card's content width).</param>
/// <param name="Scale">Pixels per UI unit.</param>
/// <param name="Compact">The compact card (a short screen): compact buttons and a smaller line.</param>
/// <param name="Active">A job runs: Cancel, the progress meter and the message.</param>
/// <param name="Apply">The first button's label with its id (Make change, Back to world), or Cancel while a job runs.</param>
/// <param name="ApplyShort">Its short label, used when the long one is wider than the footer ("Apply · Enter").</param>
/// <param name="Esc">The Esc button's label with its id (none while a job runs).</param>
/// <param name="EscShort">Its short label, used when the long one is wider than the footer ("Back · Esc").</param>
/// <param name="Undo">Undo's label with its id (none while a job runs).</param>
/// <param name="Message">The panel's message.</param>
/// <param name="Hint">The last hover hint (it takes the message's place while a control is hovered). Kept after the hover
/// ends, so the footer does not jump back while the hint fades out.</param>
/// <param name="TextSize">The line's text size in pixels (0: the current font).</param>
/// <param name="FontSize">The current font's size in pixels (Kiln's Text size and the UI scale are in it).</param>
/// <param name="MeterHeight">The progress meter's height in pixels (while a job runs).</param>
/// <param name="Words">The panel's words version: the language or a key binding changed.</param>
/// <param name="KilnTextScale">Kiln's own Text size (footer-review): the buttons' words are Kiln's kit text, which grows with it
/// even where the current font's size does not say so.</param>
/// <param name="ButtonPixels">A Kiln button's height in pixels now (footer-review): another look or theme changes it.</param>
/// <param name="Room">The most the footer can get in pixels (<see cref="PanelLayout.FooterRoom"/>; 0: any height). A line too
/// long for it is drawn in the compact card's smaller text, so a long refusal shows whole without scrolling.</param>
/// <param name="TextScale">Shaper's Text size, for that smaller text.</param>
internal readonly record struct FooterInput(float Width, float Scale, bool Compact, bool Active, string Apply, string? ApplyShort,
    string? Esc, string? EscShort, string? Undo, string? Message, string? Hint, float TextSize, float FontSize, float MeterHeight, int Words,
    float KilnTextScale = 1, float ButtonPixels = 0, float Room = 0, float TextScale = 1);

/// <summary>card-footer (owner 12-21: "I hate that the bottom part of pages have a scroll. Trim the text and make them fit."):
/// the card's footer is laid out from its content before it is drawn, so it is exactly as tall as its buttons and its
/// message and never scrolls. The region has its own padding and spacing (pushed by the panel, so they are known here):
/// <code>
/// pad Y
/// button row(s)            each row as tall as its tallest button; rows wrap to the width, ItemSpacing between them
/// ItemSpacing
/// the line                 the taller of the message and the last hint, wrapped at Wrap; at least one line
/// ItemSpacing              the region's closing item (PanelLayout.Region)
/// pad Y
/// </code>
/// While a job runs the rows are Cancel, then the meter. Pure, for the host tests.</summary>
internal sealed class CardFooterLayout
{
    /// <summary>The footer's padding in UI units: as wide as the body's (Kiln's panel padding, so the buttons line up with
    /// the body's controls), shorter at the top and bottom.</summary>
    public const float PadXUnits = 32, PadYUnits = 12;

    /// <summary>The footer's item spacing in UI units (Kiln's token look: 12 across, 8 down); the button row's own gap.</summary>
    public const float SpacingXUnits = 12, SpacingYUnits = 8, ButtonGapUnits = 8;

    /// <summary>The line's text size in UI units on the compact card (the normal card's line is the current font).</summary>
    public const float CompactTextUnits = 15;

    /// <summary>Pixels of slack under the content: ImGui rounds positions down, never up.</summary>
    public const float Slack = 2;

    private CardFooterLayout(FooterInput input) => Input = input;

    public FooterInput Input { get; }

    /// <summary>The region's height in pixels: what the body leaves it.</summary>
    public float Height { get; private set; }

    /// <summary>The line's wrap width in pixels: measured and drawn with the same.</summary>
    public float Wrap { get; private set; }

    /// <summary>The line's text size in pixels (0: the current font): the input's, or smaller for a line its room can't hold.</summary>
    public float TextSize { get; private set; }

    /// <summary>The line's height in pixels (the taller of the message and the hint, at least one line).</summary>
    public float LineHeight { get; private set; }

    /// <summary>The lines the message and the hint take at <see cref="Wrap"/> (the taller of the two).</summary>
    public int Lines { get; private set; }

    /// <summary>The height of the button rows (or Cancel and the meter) in pixels.</summary>
    public float ButtonsHeight { get; private set; }

    /// <summary>The buttons in order (Apply, Esc, Undo; Cancel alone while a job runs), as <see cref="PanelButtonRow"/> draws them.</summary>
    public PanelButton[] Buttons { get; private set; } = [];

    /// <summary>Each button's width in UI units, cut to the line.</summary>
    public float[] Fitted { get; private set; } = [];

    /// <summary>Which buttons start a new row.</summary>
    public bool[] Breaks { get; private set; } = [];

    /// <summary>How many button rows.</summary>
    public int Rows { get; private set; }

    /// <summary>Whether a button's words are wider than the line (it would be cut).</summary>
    public bool LabelCut { get; private set; }

    /// <summary>The line's text size in pixels for <paramref name="compact"/> (0: the current font).</summary>
    public static float TextSizeFor(bool compact, float scale, float textScale) => compact ? CompactTextUnits * textScale * scale : 0;

    public static CardFooterLayout Build(FooterInput input, IFooterMeasure measure)
    {
        float s = input.Scale > 0 && float.IsFinite(input.Scale) ? input.Scale : 1;
        var layout = new CardFooterLayout(input);
        float inner = Math.Max(1, input.Width - 2 * PadXUnits * s);
        float gapY = SpacingYUnits * s;
        // the buttons: Make change (or Back to world), Esc, Undo; Cancel alone while a job runs
        float available = Math.Max(1, inner / s - 2);
        // a label wider than the footer gives way to its short form (a site's costs, a long Esc step at 140 %)
        string Fit(string label, string? shorter, bool compact) =>
            shorter is { Length: > 0 } && measure.ButtonUnits(label, compact) > available ? shorter : label;
        PanelButton[] Row(string apply) => input.Active
            ? [new(input.Apply, Compact: false)]
            : [new(apply, UiButtonKind.Primary, Compact: input.Compact),
               new(Fit(input.Esc ?? "", input.EscShort, input.Compact), Compact: input.Compact), new(input.Undo ?? "")];
        float[] Widths(PanelButton[] row)
        {
            var w = new float[row.Length];
            for (int i = 0; i < w.Length; i++) w[i] = measure.ButtonUnits(row[i].Label, row[i].Compact);
            return w;
        }
        static int RowsOf(bool[] breaks) => 1 + breaks.Count(b => b);
        layout.Buttons = Row(Fit(input.Apply, input.ApplyShort, input.Compact));
        var widths = Widths(layout.Buttons);
        // Make change takes its short form ("Apply · Enter") when that saves a row of buttons in a narrow card; Esc keeps
        // saying what it does next
        if (!input.Active && input.ApplyShort is { Length: > 0 } shortApply && layout.Buttons[0].Label != shortApply)
        {
            var shorter = Row(shortApply);
            var shortWidths = Widths(shorter);
            if (RowsOf(PanelLayout.Wrap(shortWidths, available, ButtonGapUnits, out _)) < RowsOf(PanelLayout.Wrap(widths, available, ButtonGapUnits, out _)))
            { layout.Buttons = shorter; widths = shortWidths; }
        }
        for (int i = 0; i < widths.Length; i++)
            if (widths[i] > available) layout.LabelCut = true;
        layout.Breaks = PanelLayout.Wrap(widths, available, ButtonGapUnits, out var fitted);
        layout.Fitted = fitted;
        float rows = 0, row = 0;
        int count = 0;
        for (int i = 0; i < widths.Length; i++)
        {
            if (i > 0 && layout.Breaks[i]) { rows += row + gapY; row = 0; }
            if (i == 0 || layout.Breaks[i]) count++;
            row = Math.Max(row, measure.ButtonHeight(layout.Buttons[i].Compact));
        }
        rows += row;
        layout.Rows = count;
        if (input.Active) rows += gapY + Math.Max(0, input.MeterHeight);
        layout.ButtonsHeight = rows;
        // the line: the message's or the hint's lines, whichever is taller, wrapped where it is drawn
        layout.Wrap = Math.Max(1, inner - 2 * s);
        void Line(float size)
        {
            layout.TextSize = size;
            float one = measure.TextHeight("Ag", size, layout.Wrap);
            float message = string.IsNullOrWhiteSpace(input.Message) ? 0 : measure.TextHeight(input.Message, size, layout.Wrap);
            float hint = input.Active || string.IsNullOrWhiteSpace(input.Hint) ? 0 : measure.TextHeight(input.Hint, size, layout.Wrap);
            layout.LineHeight = Math.Max(one, Math.Max(message, hint));
            layout.Lines = one > 0 ? (int)MathF.Round(layout.LineHeight / one) : 1;
            layout.Height = MathF.Ceiling(2 * PadYUnits * s + rows + gapY + layout.LineHeight + gapY + Slack);
        }
        Line(input.TextSize);
        // Too long for the room (an admin's protection refusal at 140 %): the compact card's text, then that at 100 %.
        if (input.Room > 0 && !layout.FitsIn(input.Room) && !input.Compact) Line(TextSizeFor(true, s, input.TextScale));
        if (input.Room > 0 && !layout.FitsIn(input.Room) && input.TextScale > 1) Line(TextSizeFor(true, s, 1));
        return layout;
    }

    /// <summary>footer-review: whether the region gets all it asks (<paramref name="given"/> pixels, what the body left it). When it
    /// doesn't (a tiny or player-shrunk card, a very long refusal), the footer scrolls rather than cutting its words.</summary>
    public bool FitsIn(float given) => given + .5f >= Height;

    /// <summary>The line in a footer that scrolls: its scrollbar takes some width, so the line wraps inside
    /// <paramref name="left"/> pixels and its block is as tall as it is drawn (or its last words could not be scrolled to).</summary>
    public (float Wrap, float Block) SqueezedLine(string shown, float left, IFooterMeasure measure)
    {
        float wrap = Math.Max(1, Math.Min(Wrap, left - 2 * Input.Scale));
        return (wrap, shown.Length > 0 ? Math.Max(LineHeight, measure.TextHeight(shown, TextSize, wrap)) : LineHeight);
    }

    /// <summary>A fixed bottom part of a note over one button (the material picker's name line and Done) without padding: its
    /// height in pixels for a note <paramref name="note"/> pixels tall (at least one line, <paramref name="line"/>).</summary>
    public static float NoteAndButton(float note, float line, float button, float scale) =>
        MathF.Ceiling(Math.Max(note, line) + SpacingYUnits * scale + button + SpacingYUnits * scale + Slack);

    /// <summary>The height in pixels the region's content takes, as Dear ImGui adds it up (for the tests): the rows, a spacing,
    /// the line and the region's closing item.</summary>
    public float ContentHeight => ButtonsHeight + SpacingYUnits * Input.Scale + LineHeight + SpacingYUnits * Input.Scale;
}
