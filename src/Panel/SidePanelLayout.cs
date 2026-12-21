using KilnShaper.Client;

namespace KilnShaper.Panel;

/// <summary>Every word the side panel shows, read once (a tool change, a language change, a key change), never per frame.</summary>
internal sealed record SideWords(
    string Terrain, string Blueprints, string Tab, string Fold, string Brush, string Area,
    IReadOnlyList<string> BrushNames, IReadOnlyList<string> AreaNames,
    string Size, string Strength, string Level, string Cells, string Material, string ChangeInto, string MoreMaterials,
    string Eyedropper, string Undo, string Redo, string BrushHint, string AreaHint, string AreaNote, string UseKey, string BackKey,
    string BlueprintsEmpty, string OpenBlueprints, string AllBlueprints)
{
    /// <summary>The words in the game's language now. <paramref name="key"/>: the side panel's key as the player has it ("F2").</summary>
    public static SideWords Read(string key)
    {
        var ground = ShaperJobs.ById("ground")!;
        return new(
            ShaperLocale.Get("side_panel.tabs.terrain"), ShaperLocale.Get("side_panel.tabs.blueprints"), ShaperLocale.Get("side_panel.tab"),
            // the Brush | Area switch and the tiles use the ring's own words: its group names (Brushes, Area) and the names its
            // groups show (an area tool without "area", which its group already says)
            ShaperLocale.Get("side_panel.fold"), ShaperLocale.Get("tools.ground.groups.brushes"), ShaperLocale.Get("tools.ground.groups.area"),
            ground.Group("").Select(v => v.InGroupLabel).ToArray(), ground.Group("area").Select(v => v.InGroupLabel).ToArray(),
            ShaperLocale.Get("side_panel.size"), ShaperLocale.Get("side_panel.strength"), ShaperLocale.Get("panel.ground.level_row"),
            ShaperLocale.Get("panel.ground.move_cells"), ShaperLocale.Get("panel.material.heading"), ShaperLocale.Get("panel.material.change_into"),
            ShaperLocale.Get("side_panel.more_materials"), ShaperLocale.Get("side_panel.eyedropper"),
            ShaperLocale.Get("side_panel.undo", ShaperLocale.Key("undo")), ShaperLocale.Get("side_panel.redo", ShaperLocale.Key("redo")),
            ShaperLocale.Get("side_panel.brush_hint", ShaperLocale.Key("size_pair"), ShaperLocale.Key("strength_pair")),
            ShaperLocale.Get("side_panel.area_hint", ShaperLocale.Key("confirm")), ShaperLocale.Get("side_panel.area_note"),
            ShaperLocale.Get("side_panel.use_key", key), ShaperLocale.Get("side_panel.back_key", key, ShaperLocale.Key("back")),
            ShaperLocale.Get("side_panel.blueprints_empty"), ShaperLocale.Get("side_panel.open_blueprints"),
            ShaperLocale.Get("side_panel.all_blueprints"));
    }
}

/// <summary>Which of the Terrain tab's pages shows: a ground brush (index 0–5: Raise, Dig, Smooth, Level, Paint, Swap), an area
/// tool (index 0–3: Smooth, Level, Raise, Lower area), or another tool from the ring or a card (<see cref="Other"/>).</summary>
internal readonly record struct SideTool(bool Area, int Index, bool Other)
{
    public static SideTool None => new(false, -1, false);
    public bool Picked => Index >= 0 && !Other;
    /// <summary>The brushes that take a material: Raise (add), Paint and Swap (replace).</summary>
    public bool Materials => !Area && Index is 0 or 4 or 5 && !Other;
    public bool Replace => !Area && Index == 5 && !Other;
}

/// <summary>Everything the layout depends on. Equal inputs give the same layout: the panel lays out again only when one changes.</summary>
internal readonly record struct SideLayoutInput(float Width, float Height, float Scale, float TextScale, SideDock Dock, bool Folded,
    SideTab Tab, SideTool Tool, bool Clickable, int MaterialTiles, int BlueprintCount, int WordsVersion);

/// <summary>One line of text placed in a box: its words and its top left, in pixels.</summary>
internal readonly record struct SideLine(string Text, float X, float Y, float Width);

/// <summary>A box with words in it (a tile's name, a button's label): the box and its lines, already wrapped to fit.</summary>
internal sealed record SideBox(ShaperRect Box, IReadOnlyList<SideLine> Lines, string Id);

/// <summary>A number row: its label lines, the − and + steps and the slider between them.</summary>
internal sealed record SideNumber(IReadOnlyList<SideLine> Label, ShaperRect Less, ShaperRect Slider, ShaperRect More, string Key,
    string LessId, string SliderId, string MoreId);

/// <summary>The side panel laid out in screen pixels: the window, its header, its scrolling body (body parts are relative to the
/// body's top left) and its fixed footer, or the folded edge tab. Pure: the panel draws it, the host tests check it, the
/// pictures are drawn from it. Words are wrapped to fit, never cut with "…".</summary>
internal sealed class SidePanelLayout
{
    public required SideLayoutInput Input { get; init; }
    public required ShaperRect Window { get; init; }
    /// <summary>The space the panel may use (between the HUD above and below it, beside Shaper's cards and the ring).</summary>
    public required ShaperRect Room { get; init; }
    public float Unit { get; init; }
    public float TextSize { get; init; }
    public float SmallSize { get; init; }
    public float TitleSize { get; init; }

    // the folded edge tab
    public ShaperRect TabIcon { get; init; }
    public IReadOnlyList<SideLine> TabLabel { get; init; } = [];

    // the header
    public IReadOnlyList<SideBox> Tabs { get; init; } = [];
    public ShaperRect FoldButton { get; init; }

    // the body (relative to its top left)
    public ShaperRect Body { get; init; }
    public float BodyHeight { get; init; }
    public IReadOnlyList<SideBox> Switch { get; init; } = [];
    public IReadOnlyList<SideBox> Tools { get; init; } = [];
    public float ToolIcon { get; init; }
    public IReadOnlyList<SideLine> OtherNote { get; init; } = [];
    public IReadOnlyList<SideLine> AreaNote { get; init; } = [];
    public IReadOnlyList<SideNumber> Numbers { get; init; } = [];
    public IReadOnlyList<SideLine> MaterialHeading { get; init; } = [];
    public IReadOnlyList<ShaperRect> MaterialTiles { get; init; } = [];
    public SideBox? MoreMaterials { get; init; }
    public SideBox? Eyedropper { get; init; }
    public IReadOnlyList<SideBox> BlueprintTiles { get; init; } = [];
    public IReadOnlyList<SideLine> BlueprintsEmpty { get; init; } = [];
    public SideBox? BlueprintsButton { get; init; }
    public IReadOnlyList<SideLine> BodyHints { get; init; } = [];

    // the footer
    public ShaperRect Footer { get; init; }
    public SideBox? Undo { get; init; }
    public SideBox? Redo { get; init; }
    public IReadOnlyList<SideLine> Hints { get; init; } = [];
    public IReadOnlyList<SideLine> KeyLine { get; init; } = [];

    /// <summary>The panel's preferred width in units at Text size 100 % (it grows with Text size, as far as the room allows).</summary>
    public const float PreferredUnits = 268, Margin = 12, Gap = 16, Pad = 10, Space = 6;
    /// <summary>The panel's width in units when it would scroll at <see cref="PreferredUnits"/> and the room is wider.</summary>
    public const float WideUnits = 420;
    /// <summary>Text sizes in units at Text size 100 %.</summary>
    public const float TitleUnits = 15, TextUnits = 13, SmallUnits = 12;
    /// <summary>A material tile's largest side, a tool icon's largest side, in units.</summary>
    public const float MaterialUnits = 40, IconUnits = 30;
    /// <summary>A blueprint tile's width the columns are counted from, in units (a wider panel or a bigger Text size gets more
    /// columns, not bigger pictures).</summary>
    public const float BlueprintUnits = 100;

    /// <summary>The panel's measure: a text's width and height in pixels at a size in pixels.</summary>
    public delegate (float Width, float Height) Measure(string text, float size);

    /// <summary>The space beside Shaper's own HUD for a panel on <paramref name="dock"/>: under the mode badge and toast (and
    /// Kiln's top-right status box), over the hint row (and the tool strip where it is under the room), and clear of every card in its first place (the
    /// widest card, the narrow card with its material picker), the ring with its whole outer band, and the ring's tool list.
    /// <paramref name="tall"/>: up to the mode badge and toast instead, over the top-right status box's line (the panel grows up
    /// into it only when its body would scroll otherwise: <see cref="Build(in SideLayoutInput, SideWords, IReadOnlyList{string}, string?, Measure)"/>).</summary>
    public static ShaperRect RoomFor(float width, float height, float scale, float textScale, SideDock dock, bool tall = false)
    {
        var hud = new ShaperUiLayout(width, height, scale, textScale);
        float hu = hud.HudUnit, gap = Gap * hu, margin = Margin * hu;
        float top = (tall ? hud.BadgeZone.Bottom : Math.Max(hud.BadgeZone.Bottom, ShaperPanel.TopRightHudBottom * hu)) + gap;
        var obstacles = Obstacles(width, height, scale, textScale).ToArray();
        float inner = dock == SideDock.Right ? obstacles.Max(o => o.Right) : obstacles.Min(o => o.X);
        float x0 = dock == SideDock.Right ? inner + gap : margin;
        float x1 = dock == SideDock.Right ? width - margin : inner - gap;
        // the hint row spans the screen; the tool strip is centred, so it limits the room only where it is under it
        float bottom = hud.Hint.Y - gap;
        if (hud.Strip.X < x1 && x0 < hud.Strip.Right) bottom = Math.Min(bottom, hud.Strip.Y - gap);
        return new(x0, top, Math.Max(0, x1 - x0), Math.Max(0, bottom - top));
    }

    /// <summary>What the panel must never cover, in pixels: the ring's whole envelope (every outer band), the ring's tool list
    /// beside it, and Shaper's cards and material picker in their first places.</summary>
    public static IEnumerable<ShaperRect> Obstacles(float width, float height, float scale, float textScale)
    {
        var hud = new ShaperUiLayout(width, height, scale, textScale);
        yield return hud.Menu;
        yield return PanelChromeLayout.Navigation(width, height, scale);
        foreach (var (w, h, flyout) in Cards)
        {
            var c = PanelChromeLayout.Options(width, height, scale, w, h, flyout);
            yield return c.Card;
            if (flyout) yield return c.Flyout;
        }
    }

    /// <summary>The cards' first sizes: the narrow card (488) with its material picker, and the wide ones (Settings 940,
    /// Blueprints 900, the admin cards 640).</summary>
    public static readonly (float Width, float Height, bool Flyout)[] Cards =
    [
        (488, 576, true), (488, 576, false), (940, 576, false), (900, 576, false), (640, 576, false), (488, 440, false),
    ];

    public static SidePanelLayout Build(in SideLayoutInput input, SideWords words, IReadOnlyList<string> blueprintNames, string? otherLine,
        Measure measure)
    {
        var best = Fit(input, words, blueprintNames, otherLine, measure, tall: false);
        if (input.Folded || !Scrolls(best)) return best;
        // Still taller than its room (1280 × 720, a big Text size): the panel grows up from where it sits, over the top-right
        // status box's line as far as the mode badge and toast, before its body scrolls.
        var tall = Fit(input, words, blueprintNames, otherLine, measure, tall: true);
        return Overflow(tall) < Overflow(best) - .5f ? tall : best;
    }

    private static float Overflow(SidePanelLayout l) => Math.Max(0, l.BodyHeight - l.Body.Height);
    private static bool Scrolls(SidePanelLayout l) => l.BodyHeight > l.Body.Height + .5f;

    private static SidePanelLayout Fit(in SideLayoutInput input, SideWords words, IReadOnlyList<string> blueprintNames, string? otherLine,
        Measure measure, bool tall)
    {
        var narrow = Build(input, words, blueprintNames, otherLine, measure, wide: false, tall);
        if (input.Folded || !Scrolls(narrow) || narrow.Room.Width <= narrow.Window.Width + 1) return narrow;
        // Taller than its room: where the room is wider (beside the ring at 1920 × 1080), lay the tools and materials out in
        // single rows instead of scrolling.
        var wide = Build(input, words, blueprintNames, otherLine, measure, wide: true, tall);
        return Overflow(wide) < Overflow(narrow) ? wide : narrow;
    }

    private static SidePanelLayout Build(in SideLayoutInput input, SideWords words, IReadOnlyList<string> blueprintNames, string? otherLine,
        Measure measure, bool wide, bool tall)
    {
        float u = Math.Max(.001f, float.IsFinite(input.Scale) && input.Scale > 0 ? input.Scale : 1);
        float ts = ShaperTextScale.Of(input.TextScale), grow = ShaperTextScale.Grow(ts);
        float title = TitleUnits * ts * u, text = TextUnits * ts * u, small = SmallUnits * ts * u;
        var room = RoomFor(input.Width, input.Height, input.Scale, ts, input.Dock, tall);
        float pad = Pad * u, space = Space * u;

        if (input.Folded)
        {
            float tabIcon = IconUnits * u * grow;
            float labelWidth = Math.Max(tabIcon, Math.Min(room.Width - 2 * pad, 96 * u * grow));
            var label = Wrap(words.Tab, small, labelWidth, measure);
            float lw = label.Max(l => measure(l, small).Width);
            float w = Math.Min(room.Width, Math.Max(tabIcon, lw) + 2 * pad);
            float h = pad + tabIcon + space + label.Count * Line(small, measure) + pad;
            float x = input.Dock == SideDock.Right ? room.Right - w : room.X;
            float y = room.Y + Math.Max(0, (room.Height - h) / 2);
            var tabWindow = new ShaperRect(x, y, w, Math.Min(h, room.Height));
            float ly = y + pad + tabIcon + space;
            return new()
            {
                Input = input, Window = tabWindow, Room = room, Unit = u, TextSize = text, SmallSize = small, TitleSize = title,
                TabIcon = new(x + (w - tabIcon) / 2, y + pad, tabIcon, tabIcon),
                TabLabel = Lines(label, x + w / 2, ly, small, measure, centre: true),
            };
        }

        float width = Math.Min(room.Width, (wide ? WideUnits : PreferredUnits) * u * grow);
        float inner = width - 2 * pad;
        float x0 = input.Dock == SideDock.Right ? room.Right - width : room.X;

        // ---- header: the two tabs and the fold button
        float fold = Line(title, measure) + 8 * u;
        float tabsWidth = inner - fold - space;
        var tabWords = new[] { words.Terrain, words.Blueprints };
        float half = (tabsWidth - space) / 2;
        var tabLines = tabWords.Select(t => Wrap(t, title, half - 2 * space, measure)).ToArray();
        float headerRows = tabLines.Max(l => l.Count);
        float tabHeight = Math.Max(fold, headerRows * Line(title, measure) + 8 * u);
        var tabs = new List<SideBox>();
        for (int i = 0; i < 2; i++)
        {
            var box = new ShaperRect(x0 + pad + i * (half + space), 0, half, tabHeight);
            tabs.Add(new(box, Lines(tabLines[i], box.X + box.Width / 2, 0, title, measure, centre: true), i == 0 ? "##side.tab.terrain" : "##side.tab.blueprints"));
        }

        // ---- footer: undo and redo, then the hints and the key line (relative to the footer's top)
        float bw = (inner - space) / 2;
        var undoLines = Wrap(words.Undo, small, bw - 2 * space, measure);
        var redoLines = Wrap(words.Redo, small, bw - 2 * space, measure);
        float buttonHeight = Math.Max(undoLines.Count, redoLines.Count) * Line(small, measure) + 10 * u;
        var undo = new SideBox(new(x0 + pad, 0, bw, buttonHeight), Lines(undoLines, x0 + pad + bw / 2, 5 * u, small, measure, centre: true), "##side.undo");
        var redo = new SideBox(new(x0 + pad + bw + space, 0, bw, buttonHeight), Lines(redoLines, x0 + pad + bw + space + bw / 2, 5 * u, small, measure, centre: true), "##side.redo");
        string hint = input.Tab == SideTab.Blueprints ? "" : input.Tool.Area ? words.AreaHint : input.Tool.Picked ? words.BrushHint : "";
        var hintLines = hint.Length == 0 ? new List<string>() : Wrap(hint, small, inner, measure);
        var keyLines = Wrap(input.Clickable ? words.BackKey : words.UseKey, small, inner, measure);

        // ---- body (relative to its top left)
        // the number rows' labels share one column (the page's widest label, at most about a third of the row)
        string[] numberLabels = !input.Tool.Picked ? [] : !input.Tool.Area ? [words.Size, words.Strength]
            : input.Tool.Index switch { 0 => [words.Strength], 1 => [words.Level, words.Strength], _ => [words.Cells] };
        float labelColumn = numberLabels.Length == 0 ? 0 : numberLabels.Max(t => measure(t, text).Width);
        var body = new BodyBuilder(inner, u, space, text, small, measure, Math.Min(labelColumn, inner * .36f));
        IReadOnlyList<SideBox> switches = [], tools = [], blueprintTiles = [];
        IReadOnlyList<SideLine> otherNote = [], areaNote = [], materialHeading = [], empty = [];
        var numbers = new List<SideNumber>();
        IReadOnlyList<ShaperRect> materials = [];
        SideBox? more = null, eyedropper = null, blueprintsButton = null;
        float icon = Math.Min(IconUnits * u * grow, inner / 3 - 2 * pad);
        if (input.Tab == SideTab.Terrain)
        {
            switches = body.Chips([words.Brush, words.Area], ["##side.brush", "##side.area"]);
            if (input.Tool.Other && otherLine is not null) otherNote = body.Note(otherLine);
            var names = input.Tool.Area ? words.AreaNames : words.BrushNames;
            tools = body.Tiles(names, input.Tool.Area ? "##side.area." : "##side.brush.", icon);
            if (input.Tool.Picked)
            {
                if (input.Tool.Area)
                {
                    areaNote = body.Note(words.AreaNote);
                    if (input.Tool.Index == 1) numbers.Add(body.Number(words.Level, "level"));
                    if (input.Tool.Index is 2 or 3) numbers.Add(body.Number(words.Cells, "cells"));
                    if (input.Tool.Index is 0 or 1) numbers.Add(body.Number(words.Strength, "strength"));
                }
                else
                {
                    numbers.Add(body.Number(words.Size, "size"));
                    numbers.Add(body.Number(words.Strength, "strength"));
                    if (input.Tool.Materials)
                    {
                        materialHeading = body.Note(input.Tool.Replace ? words.ChangeInto : words.Material);
                        materials = body.Materials(Math.Clamp(input.MaterialTiles, 0, 8), MaterialUnits * u);
                        (more, eyedropper) = body.Buttons(words.MoreMaterials, "##side.more", words.Eyedropper, "##side.eyedropper");
                    }
                    else eyedropper = body.Button(words.Eyedropper, "##side.eyedropper");
                }
            }
        }
        else
        {
            if (blueprintNames.Count == 0) empty = body.Note(words.BlueprintsEmpty);
            else blueprintTiles = body.Blueprints(blueprintNames, BlueprintUnits * u);
            blueprintsButton = body.Button(blueprintNames.Count == 0 ? words.OpenBlueprints : words.AllBlueprints, "##side.blueprints.card");
        }

        // ---- heights: the body takes what the header and footer leave; when that is short, the hints scroll with the body
        float lineSmall = Line(small, measure);
        float footerFixed = pad + buttonHeight + space + keyLines.Count * lineSmall + pad;
        float footerHints = hintLines.Count == 0 ? 0 : space + hintLines.Count * lineSmall;
        float headerHeight = pad + tabHeight + space;
        float want = headerHeight + body.Height + footerFixed + footerHints;
        bool hintsInBody = false;
        if (want > room.Height && footerHints > 0 && room.Height - headerHeight - footerFixed - footerHints < Math.Min(body.Height, 160 * u))
        {
            hintsInBody = true;
            want -= footerHints;
            footerHints = 0;
        }
        IReadOnlyList<SideLine> bodyHints = hintsInBody ? body.Note(hint) : [];
        if (hintsInBody) want = headerHeight + body.Height + footerFixed;
        float height = Math.Min(want, room.Height);
        // centred in its room; in the tall room it keeps its bottom and grows up only as far as it needs
        float y0 = tall ? room.Bottom - height : room.Y + Math.Max(0, (room.Height - height) / 2);
        var window = new ShaperRect(x0, y0, width, height);
        float bodyTop = y0 + headerHeight, footerTop = y0 + height - footerFixed - footerHints;
        var bodyRect = new ShaperRect(x0 + pad, bodyTop, inner, Math.Max(0, footerTop - bodyTop));

        // place the header and footer on the window
        tabs = tabs.Select(t => Moved(t, 0, y0 + pad)).ToList();
        var foldRect = new ShaperRect(x0 + width - pad - fold, y0 + pad + (tabHeight - fold) / 2, fold, fold);
        float fy = footerTop + pad;
        undo = Moved(undo, 0, fy); redo = Moved(redo, 0, fy);
        float hy = fy + buttonHeight + space;
        var hints = footerHints > 0 ? Lines(hintLines, x0 + pad, hy, small, measure) : [];
        if (footerHints > 0) hy += hintLines.Count * lineSmall + space;
        var keyLine = Lines(keyLines, x0 + pad, hy, small, measure);
        return new()
        {
            Input = input, Window = window, Room = room, Unit = u, TextSize = text, SmallSize = small, TitleSize = title,
            Tabs = tabs, FoldButton = foldRect, Body = bodyRect, BodyHeight = body.Height,
            Switch = switches, Tools = tools, ToolIcon = icon, OtherNote = otherNote, AreaNote = areaNote, Numbers = numbers,
            MaterialHeading = materialHeading, MaterialTiles = materials, MoreMaterials = more, Eyedropper = eyedropper,
            BlueprintTiles = blueprintTiles, BlueprintsEmpty = empty, BlueprintsButton = blueprintsButton, BodyHints = bodyHints,
            Footer = new(x0, footerTop, width, y0 + height - footerTop), Undo = undo, Redo = redo, Hints = hints, KeyLine = keyLine,
        };
    }

    /// <summary>Every text line the layout places, with the width it may take (for the tests' "nothing is cut" check).</summary>
    public IEnumerable<(SideLine Line, float Room)> AllLines()
    {
        foreach (var l in TabLabel) yield return (l, Window.Width);
        foreach (var b in Tabs.Concat(Switch).Concat(Tools).Concat(BlueprintTiles)) foreach (var l in b.Lines) yield return (l, b.Box.Width);
        foreach (var b in new[] { MoreMaterials, Eyedropper, BlueprintsButton, Undo, Redo })
            if (b is not null) foreach (var l in b.Lines) yield return (l, b.Box.Width);
        foreach (var l in OtherNote.Concat(AreaNote).Concat(MaterialHeading).Concat(BlueprintsEmpty).Concat(BodyHints)) yield return (l, Body.Width);
        foreach (var n in Numbers) foreach (var l in n.Label) yield return (l, Body.Width);
        foreach (var l in Hints.Concat(KeyLine)) yield return (l, Window.Width - 2 * Pad * Unit);
    }

    private static SideBox Moved(SideBox b, float dx, float dy) =>
        b with { Box = b.Box with { X = b.Box.X + dx, Y = b.Box.Y + dy }, Lines = b.Lines.Select(l => l with { X = l.X + dx, Y = l.Y + dy }).ToArray() };

    internal static float Line(float size, Measure measure) => Math.Max(size * 1.2f, measure("Ag", size).Height);

    /// <summary>Lines placed from (x, y) down: left-aligned at x, or centred on x.</summary>
    internal static IReadOnlyList<SideLine> Lines(IReadOnlyList<string> lines, float x, float y, float size, Measure measure, bool centre = false)
    {
        var placed = new SideLine[lines.Count];
        float lh = Line(size, measure);
        for (int i = 0; i < lines.Count; i++)
        {
            float w = measure(lines[i], size).Width;
            placed[i] = new(lines[i], centre ? x - w / 2 : x, y + i * lh, w);
        }
        return placed;
    }

    /// <summary><paramref name="text"/> in lines no wider than <paramref name="width"/>: whole words, a word wider than the line
    /// broken between its letters. Nothing is ever left out or cut with "…".</summary>
    public static List<string> Wrap(string text, float size, float width, Measure measure)
    {
        var lines = new List<string>();
        if (string.IsNullOrEmpty(text)) return lines;
        foreach (string paragraph in text.Split('\n'))
        {
            string current = "";
            foreach (string word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string longer = current.Length == 0 ? word : current + " " + word;
                if (measure(longer, size).Width <= width) { current = longer; continue; }
                if (current.Length > 0) { lines.Add(current); current = ""; }
                if (measure(word, size).Width <= width) { current = word; continue; }
                // a word wider than the line (a long name, Korean without spaces): break it between letters
                var piece = new System.Text.StringBuilder();
                var letters = System.Globalization.StringInfo.GetTextElementEnumerator(word);
                while (letters.MoveNext())
                {
                    string letter = (string)letters.Current;
                    if (piece.Length > 0 && measure(piece + letter, size).Width > width) { lines.Add(piece.ToString()); piece.Clear(); }
                    piece.Append(letter);
                }
                current = piece.ToString();
            }
            if (current.Length > 0) lines.Add(current);
        }
        return lines;
    }

    /// <summary>Stacks the body's parts from its top, in body pixels.</summary>
    private sealed class BodyBuilder(float width, float u, float space, float text, float small, Measure measure, float labelColumn)
    {
        public float Height { get; private set; }
        private float Next => Height == 0 ? 0 : Height + space;

        public IReadOnlyList<SideBox> Chips(string[] labels, string[] ids)
        {
            float w = (width - space * (labels.Length - 1)) / labels.Length;
            var lines = labels.Select(l => Wrap(l, small, w - 2 * space, measure)).ToArray();
            float h = lines.Max(l => l.Count) * Line(small, measure) + 8 * u, y = Next;
            var boxes = new SideBox[labels.Length];
            for (int i = 0; i < labels.Length; i++)
            {
                var box = new ShaperRect(i * (w + space), y, w, h);
                boxes[i] = new(box, Lines(lines[i], box.X + w / 2, y + 4 * u, small, measure, centre: true), ids[i]);
            }
            Height = y + h;
            return boxes;
        }

        public IReadOnlyList<SideBox> Tiles(IReadOnlyList<string> names, string id, float icon)
        {
            // one row when every word of every name fits its tile whole; else two rows (2 or 3 columns)
            int columns = names.Count;
            float one = (width - space * (columns - 1)) / columns - 2 * space;
            foreach (string n in names)
                foreach (string word in n.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    if (measure(word, small).Width > one) columns = names.Count == 4 ? 2 : 3;
            if (one < icon + 2 * space) columns = names.Count == 4 ? 2 : 3;
            float w = (width - space * (columns - 1)) / columns, lh = Line(small, measure);
            var lines = names.Select(n => Wrap(n, small, w - 2 * space, measure)).ToArray();
            var boxes = new SideBox[names.Count];
            float y = Next;
            for (int row = 0; row * columns < names.Count; row++)
            {
                int first = row * columns, last = Math.Min(names.Count, first + columns);
                int most = 1;
                for (int i = first; i < last; i++) most = Math.Max(most, lines[i].Count);
                float h = 6 * u + icon + 3 * u + most * lh + 6 * u;
                for (int i = first; i < last; i++)
                {
                    var box = new ShaperRect((i - first) * (w + space), y, w, h);
                    boxes[i] = new(box, Lines(lines[i], box.X + w / 2, y + 6 * u + icon + 3 * u, small, measure, centre: true), id + i);
                }
                y += h + space;
            }
            Height = y - space;
            return boxes;
        }

        public IReadOnlyList<SideLine> Note(string words)
        {
            var lines = Wrap(words, text, width, measure);
            float y = Next;
            var placed = Lines(lines, 0, y, text, measure);
            Height = y + lines.Count * Line(text, measure);
            return placed;
        }

        /// <summary>A number row: its label on the left (wrapped in about a third of the row), then −, the slider and +.</summary>
        public SideNumber Number(string label, string id)
        {
            float h = Math.Max(26 * u, Line(small, measure) + 8 * u), step = h;
            float labelWidth = labelColumn;
            var lines = Wrap(label, text, labelWidth, measure);
            float y = Next, lh = Line(text, measure), rowHeight = Math.Max(h, lines.Count * lh);
            var placed = Lines(lines, 0, y + (rowHeight - lines.Count * lh) / 2, text, measure);
            float x = labelWidth + space, row = y + (rowHeight - h) / 2;
            Height = y + rowHeight;
            return new(placed, new(x, row, step, h), new(x + step + space, row, width - x - 2 * (step + space), h), new(width - step, row, step, h),
                id, "##side.n." + id + ".less", "##side.n." + id + ".slider", "##side.n." + id + ".more");
        }

        public IReadOnlyList<ShaperRect> Materials(int count, float most)
        {
            int columns = Math.Clamp((int)((width + space) / (most + space)), 4, 8);
            float side = Math.Min(most, (width - (columns - 1) * space) / columns);
            // rows of even length (8 in two rows: 4 + 4, not 7 + 1), the tiles keeping their size
            if (count > columns) { int rows = (count + columns - 1) / columns; columns = (count + rows - 1) / rows; }
            var tiles = new ShaperRect[count];
            float y = Next;
            for (int i = 0; i < count; i++) tiles[i] = new(i % columns * (side + space), y + i / columns * (side + space), side, side);
            if (count > 0) Height = y + ((count + columns - 1) / columns) * (side + space) - space;
            return tiles;
        }

        public SideBox Button(string label, string id)
        {
            var lines = Wrap(label, small, width - 4 * space, measure);
            float y = Next, h = lines.Count * Line(small, measure) + 10 * u;
            Height = y + h;
            return new(new(0, y, width, h), Lines(lines, width / 2, y + 5 * u, small, measure, centre: true), id);
        }

        /// <summary>Two buttons side by side, as tall as the taller one's words.</summary>
        public (SideBox First, SideBox Second) Buttons(string first, string firstId, string second, string secondId)
        {
            float w = (width - space) / 2;
            var a = Wrap(first, small, w - 2 * space, measure);
            var b = Wrap(second, small, w - 2 * space, measure);
            float y = Next, h = Math.Max(a.Count, b.Count) * Line(small, measure) + 10 * u;
            Height = y + h;
            return (new(new(0, y, w, h), Lines(a, w / 2, y + 5 * u, small, measure, centre: true), firstId),
                new(new(w + space, y, w, h), Lines(b, w + space + w / 2, y + 5 * u, small, measure, centre: true), secondId));
        }

        public IReadOnlyList<SideBox> Blueprints(IReadOnlyList<string> names, float most)
        {
            int columns = Math.Clamp((int)((width + space) / (most + space)), 2, 4);
            float w = (width - space * (columns - 1)) / columns, lh = Line(small, measure), picture = w - 8 * u;
            var lines = names.Select(n => Wrap(n, small, w - 8 * u, measure)).ToArray();
            var boxes = new SideBox[names.Count];
            float y = Next;
            for (int row = 0; row * columns < names.Count; row++)
            {
                int first = row * columns, last = Math.Min(names.Count, first + columns), tallest = 1;
                for (int i = first; i < last; i++) tallest = Math.Max(tallest, lines[i].Count);
                float h = 4 * u + picture + 3 * u + tallest * lh + 4 * u;
                for (int i = first; i < last; i++)
                {
                    var box = new ShaperRect((i - first) * (w + space), y, w, h);
                    boxes[i] = new(box, Lines(lines[i], box.X + w / 2, y + 4 * u + picture + 3 * u, small, measure, centre: true), "##side.blueprint." + i);
                }
                y += h + space;
            }
            Height = y - space;
            return boxes;
        }
    }
}
