using Kiln;

namespace KilnShaper.Panel;

/// <summary>What the layout helper asks of the window: the cursor, an empty item, wrapped text, a child region. The panel
/// passes Kiln's <see cref="UiDraw"/> (<see cref="PanelLayout.For"/>); the host tests pass a recorder, since ImGui can't
/// run without the game.</summary>
internal interface IPanelLayoutTarget
{
    /// <summary>Moves the cursor to (x, y) screen pixels (UiKit.At).</summary>
    void MoveTo(float x, float y);

    /// <summary>An empty item of this size at the cursor (ImGui's Dummy): it grows the window or child to hold it.</summary>
    void Item(float width, float height);

    /// <summary>Plain text that wraps at the region's right edge (an item).</summary>
    void Text(string text);

    /// <summary>Begins a child region; EndChild always follows.</summary>
    bool BeginChild(string id, float width, float height);

    void EndChild();
}

/// <summary>The card's layout rules in one place (panel-fix). Dear ImGui refuses a window or child that ends with the cursor
/// moved past its last item ("Code uses SetCursorPos()/SetCursorScreenPos() to extend window/parent boundaries"): so every
/// hand-drawn block claims its space with an item (<see cref="Block"/>), every child region ends with one
/// (<see cref="Region"/>), and descriptions and status lines are plain wrapped text (<see cref="Note"/>), never Kiln's
/// one-line info box. Button rows wrap to the card's width (<see cref="Wrap"/>, <see cref="PanelButtonRow"/>).
/// <c>UiKit.At</c> and <c>UiDraw.SetCursor</c> appear only here (a guard test checks the sources).</summary>
internal static class PanelLayout
{
    /// <summary>The draw's layout target (one adapter per UiDraw).</summary>
    public static IPanelLayoutTarget For(UiDraw ui, UiKit k) => new KilnTarget(ui, k);

    /// <summary>A hand-drawn block from (x0, y0) to (x1, y1) screen pixels takes its space: the cursor goes to its top left
    /// and an empty item of its size follows, so the next widget goes under it and the region grows to hold it.</summary>
    public static void Block(IPanelLayoutTarget t, float x0, float y0, float x1, float y1)
    {
        t.MoveTo(x0, y0);
        t.Item(Math.Max(1, x1 - x0), Math.Max(1, y1 - y0));
    }

    /// <inheritdoc cref="Block(IPanelLayoutTarget, float, float, float, float)"/>
    public static void Block(UiDraw ui, UiKit k, float x0, float y0, float x1, float y1) => ClaimAt(ui, k, x0, y0, x1 - x0, y1 - y0);

    /// <summary>The rows of a long list worth drawing: those between <paramref name="viewTop"/> and <paramref name="viewBottom"/>
    /// and <paramref name="margin"/> more each way (a gamepad's focus moves onto a row before it scrolls into view). The others
    /// only take their space. <paramref name="top"/>: the first row's top; <paramref name="pitch"/>: from one row to the next.</summary>
    public static (int First, int End) RowsInView(float top, float pitch, int rows, float viewTop, float viewBottom, int margin = 2)
    {
        if (rows <= 0) return (0, 0);
        if (!(pitch > 0)) return (0, rows);
        int first = Math.Clamp((int)MathF.Floor((viewTop - top) / pitch) - margin, 0, rows);
        return (first, Math.Clamp((int)MathF.Ceiling((viewBottom - top) / pitch) + margin, first, rows));
    }

    /// <summary>A description or status line: plain text wrapped inside the region. Nothing for empty text.</summary>
    public static void Note(IPanelLayoutTarget t, string? text)
    {
        if (!string.IsNullOrWhiteSpace(text)) t.Text(text);
    }

    /// <inheritdoc cref="Note(IPanelLayoutTarget, string?)"/>
    public static void Note(UiDraw ui, string? text)
    {
        if (!string.IsNullOrWhiteSpace(text)) ui.TextWrapped(text);
    }

    /// <summary>A child region whose contents always end with an item: whatever <paramref name="draw"/> did last (a
    /// hosted tab may end on a cursor move), an empty item closes it before EndChild, which is always called.</summary>
    public static void Region(IPanelLayoutTarget t, string id, float width, float height, Action draw)
    {
        try
        {
            if (t.BeginChild(id, width, height))
            {
                draw();
                t.Item(0, 0);
            }
        }
        finally { t.EndChild(); }
    }

    /// <inheritdoc cref="Region(IPanelLayoutTarget, string, float, float, Action)"/>
    public static void Region(UiDraw ui, UiKit k, string id, float width, float height, Action draw) => Region(For(ui, k), id, width, height, draw);

    /// <summary>A positioned child card on the palette's existing input surface. Shares its input/focus, and always
    /// claims its final bounds so mouse, keyboard and controller controls see the same rectangle.</summary>
    public static void RegionAt(UiDraw ui, UiKit k, string id, UiRect area, Action draw)
    {
        k.At(area.X, area.Y);
        Region(ui, k, id, area.Width, area.Height, draw);
        Block(ui, k, area.X, area.Y, area.X + area.Width, area.Y + area.Height);
    }

    /// <summary>side-panel: a child region at <paramref name="area"/> (screen pixels) without a delegate, for a panel drawn every
    /// frame that allocates nothing. <see cref="EndChildAt"/> always follows, whatever this answered.</summary>
    public static bool BeginChildAt(UiDraw ui, UiKit k, string id, ShaperRect area)
    {
        k.At(area.X, area.Y);
        // side-panel-fit: no outline, so no padding (the 3-argument BeginChild is ImGui's bordered child: the look's window
        // padding, 14 × 12 units at the display's DPI scale, moved and clipped every part); the panel's surface shows through
        return ui.BeginChild(id, area.Width, area.Height, UiChildFlags.None, UiWindowFlags.NoBackground);
    }

    /// <summary>side-panel: ends <see cref="BeginChildAt"/>'s region with an item, and claims its bounds in the window.</summary>
    public static void EndChildAt(UiDraw ui, UiKit k, ShaperRect area)
    {
        ui.Space(0, 0);
        ui.EndChild();
        k.At(area.X, area.Y);
        ui.Space(Math.Max(1, area.Width), Math.Max(1, area.Height));
    }

    /// <summary>side-panel: a hand-drawn block's space (as <see cref="Block(UiDraw, UiKit, float, float, float, float)"/>)
    /// without the layout target's allocation.</summary>
    public static void ClaimAt(UiDraw ui, UiKit k, float x, float y, float width, float height)
    {
        k.At(x, y);
        ui.Space(Math.Max(1, width), Math.Max(1, height));
    }

    /// <summary>side-panel: the cursor to (x, y) screen pixels, for a widget placed by a layout (a slider).</summary>
    public static void MoveTo(UiKit k, float x, float y) => k.At(x, y);

    /// <summary>card-footer: a fixed bottom part at the cursor, <paramref name="width"/> × <paramref name="height"/> pixels:
    /// the card's outline and padding like <see cref="Region(UiDraw, UiKit, string, float, float, Action)"/>'s regions, but
    /// no scrollbar and no scrolling with the wheel (its height comes from its content: <see cref="CardFooterLayout"/>).
    /// <see cref="EndFixed"/> always follows, whatever this answered. No delegate: a steady footer allocates nothing.
    /// footer-review: <paramref name="scroll"/> (the region got less than its content: a tiny card, a very long refusal) lets it
    /// scroll as a last resort instead of cutting its words; <paramref name="flat"/> lets the gamepad move into and out of it
    /// like plain widgets (the material picker's Done, beside its grid).</summary>
    public static bool BeginFixed(UiDraw ui, string id, float width, float height, bool border = true, bool scroll = false, bool flat = false) =>
        ui.BeginChild(id, width, height, ChildFlags(border, flat), FixedWindow(scroll));

    /// <summary>The card's body and footer: a child region without an outline, <paramref name="padX"/> and <paramref name="padY"/>
    /// UI units inside it (room for what draws outside its control: a tile's lift, a glow, the focus ring). The padding is
    /// this region's own; a child begun inside it keeps Kiln's. <c>EndChild</c> always follows, whatever this answered.</summary>
    public static bool BeginCardRegion(UiDraw ui, UiKit k, string id, float width, float height, float padX, float padY, UiWindowFlags flags = UiWindowFlags.None)
    {
        using var pad = ui.PushVar(UiStyleVar.WindowPadding, k.U(padX), k.U(padY));
        return ui.BeginChild(id, width, height, UiChildFlags.Padding, flags | UiWindowFlags.NoBackground);
    }

    /// <summary>A child region's flags: its outline and padding, and (<paramref name="flat"/>) flat gamepad navigation.</summary>
    internal static UiChildFlags ChildFlags(bool border, bool flat) =>
        (border ? UiChildFlags.Border : UiChildFlags.None) | (flat ? UiChildFlags.NavFlattened : UiChildFlags.None);

    /// <summary>card-footer: a scrolling region without the outline or padding (the material picker's grid above its fixed
    /// bottom part); it ends with an item, as <see cref="Region(IPanelLayoutTarget, string, float, float, Action)"/> does.
    /// footer-review: flat for the gamepad, so the tiles and the fixed Done under them are reached as before the grid had its
    /// own region (no extra press to enter it).</summary>
    public static void PlainRegion(UiDraw ui, string id, float width, float height, Action draw)
    {
        try
        {
            if (ui.BeginChild(id, width, height, ChildFlags(border: false, flat: true)))
            {
                draw();
                ui.Space(0, 0);
            }
        }
        finally { ui.EndChild(); }
    }

    /// <summary>The window flags of a fixed bottom part (<see cref="BeginFixed"/>).</summary>
    internal const UiWindowFlags FixedFlags = UiWindowFlags.NoScrollbar | UiWindowFlags.NoScrollWithMouse;

    /// <summary>A fixed bottom part's window flags: it scrolls only when it got less than its content.</summary>
    internal static UiWindowFlags FixedWindow(bool scroll) => scroll ? UiWindowFlags.None : FixedFlags;

    /// <summary>Ends <see cref="BeginFixed"/>'s region with an item, as <see cref="Region(IPanelLayoutTarget, string, float, float, Action)"/> does.</summary>
    public static void EndFixed(UiDraw ui, bool begun)
    {
        if (begun) ui.Space(0, 0);
        ui.EndChild();
    }

    /// <summary>The body's least height in UI units when a footer takes the rest (half the room on a very short card).</summary>
    internal const float BodyFloorUnits = 120;

    /// <summary>footer-review: the compact card's body floor (a short screen at Kiln's largest Size): its body already pages its
    /// controls and scrolls, so it gives the footer room for its buttons and a two-line message at 140 % before the footer
    /// would have to scroll.</summary>
    internal const float CompactBodyFloorUnits = 96;

    /// <summary>The body's floor while the footer has a message that needs more than <see cref="CompactBodyFloorUnits"/> leaves
    /// it (a long refusal on a short screen): a control still shows and the body scrolls to the rest, until the message goes.</summary>
    internal const float MessageBodyFloorUnits = 72;

    /// <summary>The body's usual floor in UI units.</summary>
    internal static float FloorUnits(bool compact) => compact ? CompactBodyFloorUnits : BodyFloorUnits;

    /// <summary>The most a footer can get in pixels (<see cref="CardRooms"/>: the body then has its least,
    /// <see cref="MessageBodyFloorUnits"/>). Only a line too long for this is drawn in a smaller text.</summary>
    internal static float FooterRoom(float available, float gap, float scale) =>
        BodyAndFooter(available, float.MaxValue, gap, scale, MessageBodyFloorUnits).Footer;

    /// <summary>The card's body and footer in pixels. The footer gets what it asks above the body's usual floor; one that needs
    /// more (a long refusal) takes the body down to <see cref="MessageBodyFloorUnits"/>. No footer (Settings): only the gap.
    /// <paramref name="content"/>: the body's content in pixels where the card is as tall as it: a short body needs no more.</summary>
    internal static (float Body, float Footer) CardRooms(float available, CardFooterLayout? foot, float gap, float scale, bool compact,
        float content = float.PositiveInfinity)
    {
        float needs = content / Math.Max(.01f, scale);
        var rooms = BodyAndFooter(available, foot?.Height ?? gap, gap, scale, Math.Min(needs, FloorUnits(compact)));
        return foot is null || foot.FitsIn(rooms.Footer) ? rooms : BodyAndFooter(available, foot.Height, gap, scale, Math.Min(needs, MessageBodyFloorUnits));
    }

    /// <summary>Reserve a footer independently from the scrolling body, in screen pixels; the body keeps at least
    /// <paramref name="floorUnits"/> (default <see cref="BodyFloorUnits"/>), or half the room on a tiny card.</summary>
    internal static (float Body, float Footer) BodyAndFooter(float available, float requestedFooter, float gap, float scale, float floorUnits = BodyFloorUnits)
    {
        float room = Math.Max(2, available - gap);
        float bodyFloor = Math.Min(room / 2, floorUnits * scale);
        float footer = Math.Clamp(requestedFooter, 1, Math.Max(1, room - bodyFloor));
        return (room - footer, footer);
    }

    /// <summary>Ends a window's layout with an item (the card, the material picker).</summary>
    public static void End(UiDraw ui) => ui.Space(0, 0);

    /// <summary>An image in a square at (x, y) screen pixels: the cursor moves there and the image is the item.</summary>
    public static void Picture(UiDraw ui, UiKit k, UiImage image, float x, float y, float size)
    {
        k.At(x, y);
        ui.Image(image, size, size);
    }

    /// <summary>Where a name <paramref name="width"/> wide starts: centred on <paramref name="centre"/>, moved over so that it
    /// stays between <paramref name="left"/> and <paramref name="right"/>.</summary>
    internal static float Under(float centre, float width, float left, float right) =>
        Math.Clamp(centre - width / 2, left, Math.Max(left, right - width));

    /// <summary>The text size at which words <paramref name="width"/> wide at <paramref name="size"/> fit in
    /// <paramref name="room"/>: their own size, or a smaller one.</summary>
    internal static float SizeInside(float width, float room, float size) => width <= room || width <= 0 ? size : size * Math.Max(0, room) / width;

    /// <summary>The card header's key line takes its short form: the title doesn't fit in <paramref name="room"/> beside the
    /// long one.</summary>
    internal static bool ShortKeyLine(float room, float title, float longKey) => title > room - longKey;

    /// <summary>Which items of a row start a new line: items of <paramref name="widths"/> go left to right with
    /// <paramref name="spacing"/> between them, and one that would pass <paramref name="available"/> goes to the next line.
    /// An item wider than the line is cut to it (<paramref name="fitted"/>). Pure, for the host tests.</summary>
    public static bool[] Wrap(IReadOnlyList<float> widths, float available, float spacing, out float[] fitted)
    {
        var breaks = new bool[widths.Count];
        fitted = new float[widths.Count];
        float used = 0;
        for (int i = 0; i < widths.Count; i++)
        {
            float w = Math.Min(Math.Max(0, widths[i]), Math.Max(1, available));
            fitted[i] = w;
            breaks[i] = i > 0 && used + spacing + w > available;
            used = i == 0 || breaks[i] ? w : used + spacing + w;
        }
        return breaks;
    }

    /// <summary>The step from one picture tile to the next in a row of <paramref name="side"/>-wide tiles with their names
    /// centred under them (the card's tool tiles, the Wedge's sides): never less than the tile and its
    /// <paramref name="gap"/>, and wide enough for the widest name and a gap, so no name is cut with "…" at a bigger Text
    /// size (HTR: no cut words in Shaper's cards). Only a name wider than the whole row (<paramref name="available"/>) is
    /// still fitted to it. Pure, for the host tests.</summary>
    public static float TilePitch(float side, float gap, float widestName, float available) =>
        Math.Max(side + gap, Math.Min(widestName + gap, Math.Max(side + gap, available + gap)));

    /// <summary>The width in UI units a Kiln button needs for <paramref name="label"/> (the "##id" part is not shown): its
    /// words and the stone's padding (19 units a side), with room to spare.</summary>
    public static float ButtonUnits(UiKit k, string label, bool compact)
    {
        int id = label.IndexOf("##", StringComparison.Ordinal);
        string shown = id >= 0 ? label[..id] : label;
        float text = k.Measure(shown, GameTextStyle.UiControl).Width / Math.Max(.01f, k.Scale);
        return MathF.Ceiling(text + (compact ? 44 : 50));
    }

    /// <summary>Whether an item <paramref name="width"/> wide fits after the last item (its right edge
    /// <paramref name="lastRight"/>) and <paramref name="spacing"/> before the region's right edge.</summary>
    public static bool Fits(float lastRight, float right, float spacing, float width) => lastRight + spacing + width <= right;

    /// <summary>The next item (<paramref name="units"/> wide) goes beside the last one when it fits in the region, else under
    /// it: a row that wraps instead of running past the card's edge.</summary>
    public static void Beside(UiDraw ui, UiKit k, float units)
    {
        var c = ui.Cursor;
        if (Fits(ui.LastItem.MaxX, c.ScreenX + c.AvailWidth, k.U(8), k.U(units))) ui.SameLine(0, k.U(8));
    }

    /// <summary>For plain widgets: the next one (<paramref name="width"/> pixels) goes beside the last when it fits in the region,
    /// else under it.</summary>
    public static void SameLineIfFits(UiDraw ui, float width)
    {
        var c = ui.Cursor;
        float spacing = 10 * ui.Scale;
        if (Fits(ui.LastItem.MaxX, c.ScreenX + c.AvailWidth, spacing, width)) ui.SameLine(0, spacing);
    }

    /// <summary>A Kiln button as wide as its words (cut to the region), beside the last item when <paramref name="beside"/>
    /// and it fits, else on the next line.</summary>
    public static bool Button(UiDraw ui, UiKit k, string label, UiButtonKind kind = UiButtonKind.Secondary, bool compact = true,
        bool selected = false, bool disabled = false, bool beside = false)
    {
        float w = Math.Min(ButtonUnits(k, label, compact), Math.Max(1, ui.Cursor.AvailWidth / Math.Max(.01f, k.Scale) - 2));
        if (beside) Beside(ui, k, w);
        bool clicked = ui.ActionButton(label, kind, new() { Compact = compact, Selected = selected, Disabled = disabled, Width = w });
        FeelDraw.AfterButton(ui, label, clicked, selected, disabled);
        return clicked;
    }

    private sealed class KilnTarget(UiDraw ui, UiKit k) : IPanelLayoutTarget
    {
        public void MoveTo(float x, float y) => k.At(x, y);
        public void Item(float width, float height) => ui.Space(width, height);
        public void Text(string text) => ui.TextWrapped(text);
        public bool BeginChild(string id, float width, float height) => ui.BeginChild(id, width, height);
        public void EndChild() => ui.EndChild();
    }
}

/// <summary>One button of a <see cref="PanelButtonRow"/>.</summary>
internal readonly record struct PanelButton(string Label, UiButtonKind Kind = UiButtonKind.Secondary, bool Compact = true,
    bool Selected = false, bool Disabled = false, float Units = 0);

/// <summary>A row of Kiln buttons that wraps inside the region instead of running past its right edge: each button is as
/// wide as its words (or <see cref="PanelButton.Units"/>), and one that doesn't fit beside the last goes under it.</summary>
internal static class PanelButtonRow
{
    /// <summary>Draws the buttons; answers the index of the one clicked, or -1. <paramref name="drawn"/> (when given, at
    /// least as long as <paramref name="buttons"/>) gets each button's item: where it is, hovered, held.</summary>
    public static int Draw(UiDraw ui, UiKit k, IReadOnlyList<PanelButton> buttons, UiItem[]? drawn = null)
    {
        if (buttons.Count == 0) return -1;
        float available = Math.Max(1, ui.Cursor.AvailWidth / Math.Max(.01f, k.Scale)), spacing = 8;
        var widths = new float[buttons.Count];
        for (int i = 0; i < widths.Length; i++) widths[i] = buttons[i].Units > 0 ? buttons[i].Units : PanelLayout.ButtonUnits(k, buttons[i].Label, buttons[i].Compact);
        var breaks = PanelLayout.Wrap(widths, available - 2, spacing, out var fitted);
        return Draw(ui, k, buttons, fitted, breaks, drawn);
    }

    /// <summary>card-footer: draws a row laid out before (<see cref="CardFooterLayout"/>: <paramref name="fitted"/> widths in
    /// units and <paramref name="breaks"/>), measuring and allocating nothing.</summary>
    public static int Draw(UiDraw ui, UiKit k, IReadOnlyList<PanelButton> buttons, float[] fitted, bool[] breaks, UiItem[]? drawn = null)
    {
        const float spacing = 8;
        int clicked = -1;
        for (int i = 0; i < buttons.Count && i < fitted.Length && i < breaks.Length; i++)
        {
            var b = buttons[i];
            if (i > 0 && !breaks[i]) ui.SameLine(0, k.U(spacing));
            bool hit = ui.ActionButton(b.Label, b.Kind, new() { Compact = b.Compact, Selected = b.Selected, Disabled = b.Disabled, Width = fitted[i] });
            if (drawn is not null && i < drawn.Length) drawn[i] = ui.LastItem;
            FeelDraw.AfterButton(ui, b.Label, hit, b.Selected, b.Disabled);
            if (hit) clicked = i;
        }
        return clicked;
    }
}
