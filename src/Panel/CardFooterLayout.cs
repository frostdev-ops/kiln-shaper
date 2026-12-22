using Kiln;

namespace KilnShaper.Panel;

/// <summary>What the card's footer layout measures with: the panel passes Kiln's kit and window (<see cref="UiKit"/>,
/// <see cref="UiDraw"/>); the host tests pass a stand-in font. Called only while a layout is built, never on a steady frame.</summary>
internal interface IFooterMeasure
{
    /// <summary>The width in UI units of <paramref name="label"/>'s words (without its "##id" part) on a Kiln button whose text
    /// is <paramref name="size"/> units tall.</summary>
    float ButtonText(string label, float size);

    /// <summary>The height in pixels of <paramref name="text"/> drawn at <paramref name="size"/> pixels wrapped at
    /// <paramref name="wrap"/> pixels: what <see cref="UiDraw.DrawText(UiLayer, float, float, string, Color, float, float)"/>
    /// draws for the same arguments (<see cref="UiDraw.MeasureText(string, float, float)"/>).</summary>
    float TextHeight(string text, float size, float wrap);
}

/// <summary>Everything the card's footer layout depends on. The panel builds a new layout only when this changes (a message,
/// a label, the card's width, the UI scale, the text size or the language), so a steady footer measures nothing; comparing
/// two inputs allocates nothing.</summary>
/// <param name="Width">The footer region's width in pixels (the card's content width).</param>
/// <param name="Scale">Pixels per UI unit.</param>
/// <param name="Active">A job runs: Cancel, the progress meter and the message.</param>
/// <param name="Apply">The first button's label with its id ("Build the walls · Enter", Back to world), or Cancel while a job runs.</param>
/// <param name="ApplyShort">Its short label, for a row that is too wide (without its key).</param>
/// <param name="Esc">The Esc button's label with its id (none while a job runs).</param>
/// <param name="EscShort">Its short label, for a row that is too wide; it still says what Esc does ("Put away · Esc").</param>
/// <param name="Undo">Undo's label with its id (none while a job runs).</param>
/// <param name="Redo">Redo's label with its id, on the card that has it.</param>
/// <param name="Message">The status line; null: no line, and no room for one.</param>
/// <param name="Words">The panel's words version: the language or a key binding changed.</param>
/// <param name="TextScale">Shaper's Text size: the line and the buttons' words grow with it.</param>
/// <param name="Room">The most the footer can get in pixels (<see cref="PanelLayout.FooterRoom"/>; 0: any height). A line too
/// long for it is drawn in smaller text, so a long refusal shows whole without scrolling.</param>
/// <param name="Tokens">Kiln's look revision: another look or theme changes the words' widths.</param>
/// <param name="Page">The open page's own main buttons.</param>
internal readonly record struct FooterInput(float Width, float Scale, bool Active, string Apply, string? ApplyShort,
    string? Esc, string? EscShort, string? Undo, string? Message, int Words, float TextScale = 1, float Room = 0, uint Tokens = 0,
    PageFoot.Row? Page = null, string? Redo = null);

/// <summary>What a button of the footer does: makes the change or goes back to the world (Cancel while a job runs), Esc's next step,
/// Undo, Redo, what the open page asked for.</summary>
internal enum FooterPart { First, Esc, Undo, Redo, Page }

/// <summary>card-footer (owner 12-21: "I hate that the bottom part of pages have a scroll. Trim the text and make them fit."):
/// the card's footer is laid out from its content before it is drawn, so it is exactly as tall as its status line and its
/// one row of buttons and never scrolls:
/// <code>
/// the rule and RuleUnits under it
/// the status line          the message, wrapped at Wrap; at least one line (none at all where a page has nothing to say)
/// GapUnits
/// one row of buttons       all as tall as each other; while a job runs Cancel and its meter
/// PadUnits                 room for the ready button's glow and Kiln's focus ring
/// </code>
/// A row that is too wide first says Esc's step in its short form, then the first button's, then takes smaller text; it never
/// wraps. Pure, for the host tests.</summary>
internal sealed class CardFooterLayout
{
    /// <summary>The clear space around a region's content in UI units: a tile's lift, a button's glow and Kiln's focus ring (5
    /// units) draw outside their control.</summary>
    public const float PadUnits = 5;

    /// <summary>From the rule to the status line, and from the line to the buttons, in UI units.</summary>
    public const float RuleUnits = 11, GapUnits = 9;

    /// <summary>The space between two buttons in UI units (<see cref="PanelButtonRow"/>'s own).</summary>
    public const float ButtonGapUnits = 8;

    /// <summary>The material picker's item spacing in UI units (Kiln's token look: 12 across, 8 down).</summary>
    public const float SpacingXUnits = 12, SpacingYUnits = 8;

    /// <summary>The line's and the buttons' text in UI units at Text size 100 %, and the least a row that is too wide may use.</summary>
    public const float TextUnits = 15, ButtonTextUnits = 15, LeastButtonTextUnits = 10;

    /// <summary>A button's height in UI units at Text size 100 %: its words and the stone's edge above and under them.</summary>
    public const float ButtonHeightUnits = 32, ButtonEdgeUnits = 14;

    /// <summary>What a button needs beside its words in UI units: the stone's padding (Kiln's: 19 a side) and a little to spare.</summary>
    public const float ButtonPadUnits = 40;

    /// <summary>Pixels of slack under the content: ImGui rounds positions down, never up.</summary>
    public const float Slack = 2;

    private CardFooterLayout(FooterInput input) => Input = input;

    public FooterInput Input { get; }

    /// <summary>The region's height in pixels: what the body leaves it.</summary>
    public float Height { get; private set; }

    /// <summary>The line's wrap width in pixels: measured and drawn with the same.</summary>
    public float Wrap { get; private set; }

    /// <summary>The line's text size in pixels: Shaper's Text size, or smaller for a line its room can't hold.</summary>
    public float TextSize { get; private set; }

    /// <summary>The line's height in pixels (at least one line).</summary>
    public float LineHeight { get; private set; }

    /// <summary>The lines the message takes at <see cref="Wrap"/>.</summary>
    public int Lines { get; private set; }

    /// <summary>The status line's and the button row's tops in pixels under the region's top.</summary>
    public float LineTop { get; private set; }
    /// <inheritdoc cref="LineTop"/>
    public float ButtonsTop { get; private set; }

    /// <summary>Every button's height, and the meter's, in UI units.</summary>
    public float ButtonHeight { get; private set; }

    /// <summary>The buttons' text in UI units, Shaper's Text size in it.</summary>
    public float ButtonText { get; private set; }

    /// <summary>The buttons in order (Apply, the page's own, Esc, Undo, Redo, those the card has; Cancel alone while a job runs), as
    /// <see cref="PanelButtonRow"/> draws them.</summary>
    public PanelButton[] Buttons { get; private set; } = [];

    /// <summary>What each of the <see cref="Buttons"/> does.</summary>
    public FooterPart[] Parts { get; private set; } = [];

    /// <summary>Each button's width in UI units.</summary>
    public float[] Fitted { get; private set; } = [];

    /// <summary>Which buttons start a new row: none.</summary>
    public bool[] Breaks { get; private set; } = [];

    /// <summary>The meter beside Cancel while a job runs: its left edge under the region's content and its width in UI units.</summary>
    public (float X, float Width) Meter { get; private set; }

    /// <summary>Whether the buttons' words are cut: the row is too wide even in its short form and smallest text.</summary>
    public bool LabelCut { get; private set; }

    public static CardFooterLayout Build(FooterInput input, IFooterMeasure measure)
    {
        float s = input.Scale > 0 && float.IsFinite(input.Scale) ? input.Scale : 1, ts = Client.ShaperTextScale.Of(input.TextScale);
        var layout = new CardFooterLayout(input);
        float inner = Math.Max(1, input.Width - 2 * PadUnits * s), available = Math.Max(1, inner / s - 1);
        layout.Row(input, measure, available, ts);
        layout.ButtonHeight = Math.Max(ButtonHeightUnits, layout.ButtonText + ButtonEdgeUnits);
        layout.Wrap = Math.Max(1, inner - 2 * s);
        layout.LineTop = RuleUnits * s;
        void Line(float units)
        {
            float size = layout.TextSize = units * s;
            float one = measure.TextHeight("Ag", size, layout.Wrap);
            float message = string.IsNullOrWhiteSpace(input.Message) ? 0 : measure.TextHeight(input.Message, size, layout.Wrap);
            layout.LineHeight = input.Message is null ? 0 : Math.Max(one, message);
            layout.Lines = one > 0 ? (int)MathF.Round(layout.LineHeight / one) : 1;
            layout.ButtonsTop = MathF.Ceiling(layout.LineTop + (input.Message is null ? 0 : layout.LineHeight + GapUnits * s));
            layout.Height = MathF.Ceiling(layout.ButtonsTop + (layout.ButtonHeight + PadUnits) * s + Slack);
        }
        Line(TextUnits * ts);
        // Too long for the room (an admin's protection refusal at 140 %): the text at 100 %, then a little smaller.
        if (input.Room > 0 && !layout.FitsIn(input.Room) && ts > 1) Line(TextUnits);
        if (input.Room > 0 && !layout.FitsIn(input.Room)) Line(TextUnits * .87f);
        return layout;
    }

    /// <summary>The one row: the words that fit it, their text size and each button's width.</summary>
    private void Row(FooterInput input, IFooterMeasure measure, float available, float ts)
    {
        float size = ButtonTextUnits * ts;
        List<string> labels = [];
        List<FooterPart> parts = [];
        void Add(FooterPart part, string? label) { if (label is not null) { labels.Add(label); parts.Add(part); } }
        var page = input.Active ? null : input.Page;
        if (page is not { Leads: true }) Add(FooterPart.First, input.Apply);
        int own = labels.Count;
        if (page is not null) foreach (var b in page.Buttons) Add(FooterPart.Page, b.Label);
        if (!input.Active) { Add(FooterPart.Esc, input.Esc); if (page is not { Undo: false }) Add(FooterPart.Undo, input.Undo); Add(FooterPart.Redo, input.Redo); }
        int esc = parts.IndexOf(FooterPart.Esc);
        float gaps = ButtonGapUnits * (labels.Count - 1) + ButtonPadUnits * labels.Count;
        float Words(float at)
        {
            float sum = 0;
            foreach (string label in labels) sum += MathF.Ceiling(measure.ButtonText(label, at));
            return sum;
        }
        if (esc >= 0 && Words(size) + gaps > available && input.EscShort is { Length: > 0 } shortEsc) labels[esc] = shortEsc;
        if (!input.Active && own > 0 && Words(size) + gaps > available && input.ApplyShort is { Length: > 0 } shortApply) labels[0] = shortApply;
        for (int i = 0; page is not null && i < page.Buttons.Length && Words(size) + gaps > available; i++)
            if (page.Buttons[i].Short is { Length: > 0 } shorter) labels[own + i] = shorter;
        while (Words(size) + gaps > available && size > LeastButtonTextUnits) size = Math.Max(LeastButtonTextUnits, size - .5f);
        LabelCut = Words(size) + gaps > available;
        ButtonText = size;
        Parts = [.. parts];
        Buttons = new PanelButton[labels.Count];
        Fitted = new float[labels.Count];
        Breaks = new bool[labels.Count];
        // words that can't fit share what there is
        float share = LabelCut ? Math.Max(1, available - ButtonGapUnits * (labels.Count - 1)) / (Words(size) + ButtonPadUnits * labels.Count) : 1;
        for (int i = 0; i < labels.Count; i++)
        {
            var kind = parts[i] == FooterPart.Page ? page!.Buttons[i - own].Kind : i == 0 && !input.Active ? UiButtonKind.Primary : UiButtonKind.Secondary;
            Buttons[i] = new(labels[i], kind, Compact: false);
            Fitted[i] = (MathF.Ceiling(measure.ButtonText(labels[i], size)) + ButtonPadUnits) * share;
        }
        if (input.Active) Meter = (Fitted[0] + ButtonGapUnits, Math.Max(1, available - Fitted[0] - ButtonGapUnits));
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

    /// <summary>The height in pixels the region's content takes, as Dear ImGui adds it up (for the tests): down to the buttons'
    /// lower edge and the padding under them.</summary>
    public float ContentHeight => ButtonsTop + (ButtonHeight + PadUnits) * Input.Scale;
}
