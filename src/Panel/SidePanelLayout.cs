using KilnShaper.Client;

namespace KilnShaper.Panel;

/// <summary>Every word the side panel shows, read once (a tool change, a language change, a key change), never per frame.</summary>
internal sealed record SideWords(
    string Terrain, string Blueprints, string Tab, string Fold, string Brush, string Area,
    IReadOnlyList<string> BrushNames, IReadOnlyList<string> AreaNames,
    string Size, string Strength, string Height, string Depth, string GroundsOwn, string Material, string Change, string Into, string MoreMaterials,
    string Eyedropper, string Undo, string Redo, string BrushHint, string AreaHint, string AreaNote, string LevelNote, string UseKey, string BackKey,
    string BlueprintsEmpty, string OpenBlueprints, string AllBlueprints, string BlueprintsReading)
{
    /// <summary>The materials the brush mixes ("Mix: Stone ×2 · Clay ×1"), in place of the material heading; null: one material.</summary>
    public string? Mix { get; init; }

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
            ShaperLocale.Get("side_panel.size"), ShaperLocale.Get("side_panel.strength"), ShaperLocale.Get("panel.row.height"),
            ShaperLocale.Get("panel.row.depth"), ShaperLocale.Get("panel.material.grounds_own"), ShaperLocale.Get("panel.material.heading"),
            ShaperLocale.Get("panel.material.change"), ShaperLocale.Get("panel.material.into"),
            ShaperLocale.Get("side_panel.more_materials"), ShaperLocale.Get("side_panel.eyedropper"),
            ShaperLocale.Get("side_panel.undo", ShaperLocale.Key("undo")), ShaperLocale.Get("side_panel.redo", ShaperLocale.Key("redo")),
            ShaperLocale.Get("side_panel.brush_hint", ShaperLocale.Key("size_pair"), ShaperLocale.Key("strength_pair")),
            ShaperLocale.Get("side_panel.area_hint", ShaperLocale.Key("confirm")), ShaperLocale.Get("side_panel.area_note"), ShaperLocale.Get("panel.ground.level_note"),
            ShaperLocale.Get("side_panel.use_key", key), ShaperLocale.Get("side_panel.back_key", key, ShaperLocale.Key("back")),
            ShaperLocale.Get("side_panel.blueprints_empty"), ShaperLocale.Get("side_panel.open_blueprints"),
            ShaperLocale.Get("side_panel.all_blueprints"), ShaperLocale.Get("panel.blueprints.reading"));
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
    /// <summary>The Raise brush: it can use the ground's own material.</summary>
    public bool Raise => !Area && Index == 0 && !Other;
}

/// <summary>Everything the layout depends on. Equal inputs give the same layout: the panel lays out again only when one changes.
/// <paramref name="Scale"/>: the panel's pixels per unit, the game look's (<see cref="SidePanelLayout.UnitOf"/>): Kiln draws
/// the panel's words and its slider at it, so its boxes are laid out at it too. <paramref name="NavScale"/>: the ring's tool
/// list's (Shaper's palette window's Ui.Scale), <paramref name="CardScale"/>: Shaper's cards' (their windows' Ui.Scale); 0:
/// <paramref name="Scale"/>. <paramref name="KilnSize"/>: the player's Kiln UI size (part of <paramref name="Scale"/>), which
/// says how big Shaper's default text is (<see cref="SidePanelLayout.DefaultTextScale"/>). <paramref name="SizeLocked"/>: Kiln
/// keeps the player from resizing the window (<see cref="WindowLock"/>), so its corners are the panel's.</summary>
internal readonly record struct SideLayoutInput(float Width, float Height, float Scale, float TextScale, SideDock Dock, bool Folded,
    SideTab Tab, SideTool Tool, bool Clickable, int MaterialTiles, int BlueprintCount, int WordsVersion, float NavScale = 0,
    float CardScale = 0, float KilnSize = 1, bool BlueprintsReading = false, bool SizeLocked = false)
{
    /// <summary>The input from what Kiln answers in the side window this frame: its <paramref name="uiScale"/> (the classic
    /// look's Ui.Scale, which the ring's tool list is drawn at too), the game look's <paramref name="gameScale"/> (0: none), the
    /// player's <paramref name="kilnSize"/> (Kiln's UI size, 0: not known) and the cards' Ui.Scale when one last drew
    /// (<paramref name="cardScale"/>, 0: none yet: the game look's, Kiln's default).</summary>
    public static SideLayoutInput InWindow(float width, float height, float uiScale, float gameScale, float kilnSize, float cardScale,
        float textScale, SideDock dock, bool folded, SideTab tab, SideTool tool, bool clickable, int materialTiles, int blueprintCount,
        int wordsVersion)
    {
        float unit = SidePanelLayout.UnitOf(uiScale, gameScale);
        return new(width, height, unit, textScale, dock, folded, tab, tool, clickable, materialTiles, blueprintCount, wordsVersion, uiScale,
            cardScale > 0 && float.IsFinite(cardScale) ? cardScale : unit, kilnSize > 0 && float.IsFinite(kilnSize) ? kilnSize : 1);
    }
}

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
    /// <summary>The edge it is docked to: the player's, unless the room there is too narrow (<see cref="GiveWay"/>).</summary>
    public SideDock Dock { get; init; }
    /// <summary>How many of <see cref="Cards"/> the room keeps clear of (all but where the panel's words need more room).</summary>
    public int CardsKept { get; init; }
    /// <summary>Pixels per unit: the game look's, which Kiln draws the panel's words and slider at.</summary>
    public float Unit { get; init; }
    /// <summary>The panel's Text size: the player's, or smaller where the panel's widest word would not fit whole otherwise
    /// (<see cref="GiveWay"/>).</summary>
    public float TextScale { get; init; }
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
    /// <summary>What the body holds, in whole pixels; taller than <see cref="Body"/>: it scrolls.</summary>
    public float BodyHeight { get; init; }
    /// <summary>The body's scrollbar width in pixels, 0 when it does not scroll; the body's parts are laid out beside it.</summary>
    public float Scrollbar { get; init; }
    /// <summary>The body is taller than its place and scrolls.</summary>
    public bool Scrolls => BodyHeight > Body.Height;
    /// <summary>The body's child region: <see cref="Body"/> and <see cref="Bleed"/> pixels more on every side (still inside
    /// the panel), so what a control draws outside its box (the controller's focus ring, a hovered tile's lift) is not cut at
    /// the body's edges. Its scrollbar is at its right edge.</summary>
    public ShaperRect BodyRegion => new(Body.X - Bleed(Unit), Body.Y - Bleed(Unit), Body.Width + 2 * Bleed(Unit), Body.Height + 2 * Bleed(Unit));
    /// <summary>What the body claims in <see cref="BodyRegion"/>, from <see cref="Bleed"/> inside its top left: Kiln's region
    /// scrolls once that and the margin are taller than it, which is when <see cref="Scrolls"/> says so.</summary>
    public (float Width, float Height) BodyClaim => (Body.Width - Scrollbar, Math.Max(1, BodyHeight) + Bleed(Unit));
    public IReadOnlyList<SideBox> Switch { get; init; } = [];
    public IReadOnlyList<SideBox> Tools { get; init; } = [];
    public float ToolIcon { get; init; }
    /// <summary>A chosen tool tile shows the check badge in its corner: its icon fits beside it (else the tile is too narrow
    /// and its gold outline, bar and name say it is chosen).</summary>
    public bool ToolBadge { get; init; } = true;
    public IReadOnlyList<SideLine> OtherNote { get; init; } = [];
    public IReadOnlyList<SideLine> AreaNote { get; init; } = [];
    public IReadOnlyList<SideNumber> Numbers { get; init; } = [];
    public IReadOnlyList<SideLine> MaterialHeading { get; init; } = [];
    /// <summary>Raise's "The ground's own material", over the materials it can use instead: lit while it is on.</summary>
    public SideBox? GroundsOwn { get; init; }
    /// <summary>Swap material's two slots, "Change" and "Into": each a square with its word over it. Empty for every other tool.</summary>
    public IReadOnlyList<SideBox> Slots { get; init; } = [];
    /// <summary>The arrow between them.</summary>
    public ShaperRect SlotArrow { get; init; }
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
    /// <summary>A tool icon's smallest side, in units (a tile narrower than this beside the check badge gets fewer columns).</summary>
    public const float SmallestIconUnits = 12;
    /// <summary>A blueprint tile's width the columns are counted from, in units (a wider panel or a bigger Text size gets more
    /// columns, not bigger pictures).</summary>
    public const float BlueprintUnits = 100;
    /// <summary>The body's scrollbar, in units (the side panel's own: Kiln's look's is 14 at the display's DPI scale).</summary>
    public const float ScrollbarUnits = 8;
    /// <summary>A tool icon's top in its tile, in units.</summary>
    public const float IconTopUnits = 6;

    /// <summary>The window Shaper gives Kiln for the panel: exactly the panel's surface (no frame around it).</summary>
    public static ShaperRect WindowRect(SidePanelLayout l) => l.Window;

    /// <summary>The panel's measure: a text's width and height in pixels at a size in pixels.</summary>
    public delegate (float Width, float Height) Measure(string text, float size);

    /// <summary>The panel's pixels per unit: the game look's scale (<c>UiGameLook.Scale.Scale</c>), which Kiln draws styled text
    /// and its widgets at, else (no game look) the window's <paramref name="uiScale"/>. Not the side window's Ui.Scale: that
    /// window has the classic look, whose Ui.Scale is the display's DPI rule (2 at 2560 × 1600 with Windows at 200 %), while
    /// its words draw at the game's (1.33 there): 1.7.0 laid the panel out at the one and drew its words at the other.</summary>
    public static float UnitOf(float uiScale, float gameScale) =>
        float.IsFinite(gameScale) && gameScale > 0 ? gameScale : float.IsFinite(uiScale) && uiScale > 0 ? uiScale : 1;

    /// <summary>The panel's measure from Kiln's (<c>UiKit.Measure</c>: pixels for a size in units, which Kiln draws at the game
    /// look's scale): a size in pixels goes to Kiln in the panel's units, the ones it draws its words in.</summary>
    public static Measure InUnits(Func<string, float, (float Width, float Height)> kilnMeasure, float unit) =>
        (text, size) => kilnMeasure(text, size / Math.Max(.001f, unit));

    /// <summary>How far the body's region reaches past the body, and the clear space between the body and the footer's divider,
    /// in whole pixels at <paramref name="unit"/>. Kiln's focus ring ends 5 units outside its control.</summary>
    public static float Bleed(float unit) => MathF.Floor(Space * unit);

    /// <summary>The side of the square in each lower corner of the window where ImGui takes a click as a resize, in pixels, at the
    /// window's Ui.Scale (imgui.cpp, UpdateWindowManualResize; Kiln's 17-pixel font). A window whose size is locked has
    /// none (<see cref="WindowLock"/>, Kiln 33.25). It follows Windows' display scaling, not the panel's units: at 1920 × 1080
    /// with Windows at 300 % it is 51 pixels, most of Redo.</summary>
    internal static float ResizeCorner(float uiScale) => MathF.Truncate(MathF.Truncate(17 * 1.35f * uiScale) * .75f);

    /// <summary>The body's scrollbar in whole pixels at <paramref name="unit"/>.</summary>
    public static float ScrollbarPixels(float unit) => Math.Max(4, MathF.Round(ScrollbarUnits * unit));

    /// <summary>The space beside Shaper's own HUD for a panel on <paramref name="dock"/>: under the mode badge and toast (and
    /// Kiln's top-right status box), over the hint row (and the tool strip where it is under the room), and clear of every card in its first place (the
    /// widest card, the narrow card with its material picker), the ring with its whole outer band, and the ring's tool list.
    /// <paramref name="tall"/>: up to the mode badge and toast instead, over the top-right status box's line (the panel grows up
    /// into it only when its body would scroll otherwise: <see cref="Build(in SideLayoutInput, SideWords, IReadOnlyList{string}, string?, Measure)"/>).
    /// <paramref name="scale"/>: the HUD's and ring's unit (the game look's, as the panel's); <paramref name="navScale"/> and
    /// <paramref name="cardScale"/>: as <see cref="SideLayoutInput"/>'s.</summary>
    public static ShaperRect RoomFor(float width, float height, float scale, float textScale, SideDock dock, bool tall = false,
        float navScale = 0, float cardScale = 0, int cards = int.MaxValue)
    {
        var hud = new ShaperUiLayout(width, height, scale, textScale);
        float hu = hud.HudUnit, gap = Gap * hu, margin = Margin * hu;
        float top = (tall ? hud.BadgeZone.Bottom : Math.Max(hud.BadgeZone.Bottom, ShaperPanel.TopRightHudBottom * hu)) + gap;
        float inner = dock == SideDock.Right ? float.MinValue : float.MaxValue;
        foreach (var o in Obstacles(width, height, scale, textScale, navScale, cardScale, cards, dock))
            inner = dock == SideDock.Right ? Math.Max(inner, o.Right) : Math.Min(inner, o.X);
        // Beside the tool strip too, where the panel keeps its usual width there: over it the room would end above the strip.
        // (its width is in its own unit: the HUD's stops growing on a small screen, the panel's words don't)
        float usual = PreferredUnits * Math.Max(hu, float.IsFinite(scale) ? scale : 0) * ShaperTextScale.Grow(textScale) + gap + margin;
        if (dock == SideDock.Right && width - hud.Strip.Right >= usual) inner = Math.Max(inner, hud.Strip.Right);
        else if (dock == SideDock.Left && hud.Strip.X >= usual) inner = Math.Min(inner, hud.Strip.X);
        float x0 = dock == SideDock.Right ? inner + gap : margin;
        float x1 = dock == SideDock.Right ? width - margin : inner - gap;
        // the hint row spans the screen; the tool strip is centred, so it limits the room only where it is under it
        float bottom = hud.Hint.Y - gap;
        if (hud.Strip.X < x1 && x0 < hud.Strip.Right) bottom = Math.Min(bottom, hud.Strip.Y - gap);
        return new(x0, top, Math.Max(0, x1 - x0), Math.Max(0, bottom - top));
    }

    /// <summary>What the panel must never cover, in pixels: the ring's whole envelope (every outer band), the ring's tool list
    /// beside it, and Shaper's cards and material picker in their first places (the first <paramref name="cards"/> of
    /// <see cref="Cards"/>; across from a panel on <paramref name="dock"/>), each at the scale its window draws at.</summary>
    public static IEnumerable<ShaperRect> Obstacles(float width, float height, float scale, float textScale, float navScale = 0,
        float cardScale = 0, int cards = int.MaxValue, SideDock dock = SideDock.Right)
    {
        var hud = new ShaperUiLayout(width, height, scale, textScale);
        yield return hud.Menu;
        yield return PanelChromeLayout.Navigation(width, height, Math.Max(navScale, scale));
        float cs = cardScale > 0 ? cardScale : scale;
        for (int i = 0; i < Cards.Length && i < cards; i++)
        {
            var (w, h, flyout) = Cards[i];
            var c = PanelChromeLayout.Options(width, height, cs, w, h, flyout, dock);
            yield return c.Card;
            if (flyout) yield return c.Flyout;
        }
    }

    /// <summary>The cards' first sizes: the narrow card (488) with its material picker, and the wide ones (the admin cards
    /// 640, Blueprints 900, Settings 940). In the order the panel keeps clear of them: where the room beside them all is too
    /// narrow (<see cref="GiveWay"/>) it covers the first places of the widest ones, the widest first (a player moves a card
    /// where they like). Never the ring, its tool list or the HUD.</summary>
    public static readonly (float Width, float Height, bool Flyout)[] Cards =
    [
        (488, 576, true), (488, 576, false), (488, 440, false), (640, 576, false), (900, 576, false), (940, 576, false),
    ];

    public static SidePanelLayout Build(in SideLayoutInput input, SideWords words, IReadOnlyList<string> blueprintNames, string? otherLine,
        Measure measure)
    {
        var (dock, ts, cards) = GiveWay(input, words, measure);
        var best = Fit(input, dock, ts, cards, words, blueprintNames, otherLine, measure, tall: false);
        if (input.Folded || !best.Scrolls) return best;
        // Still taller than its room (1280 × 720, a big Text size): the panel grows up from where it sits, over the top-right
        // status box's line as far as the mode badge and toast, before its body scrolls.
        var tall = Fit(input, dock, ts, cards, words, blueprintNames, otherLine, measure, tall: true);
        return Overflow(tall) < Overflow(best) - .5f ? tall : best;
    }

    private static float Overflow(SidePanelLayout l) => Math.Max(0, l.BodyHeight - l.Body.Height);

    /// <summary>The Text size at which the panel's words are as big as at Shaper's defaults (Kiln UI size x Text size = 1),
    /// within Shaper's smallest and largest.</summary>
    internal static float DefaultTextScale(float kilnSize) =>
        Math.Clamp(1 / (float.IsFinite(kilnSize) && kilnSize > 0 ? kilnSize : 1), ShaperTextScale.Min, ShaperTextScale.Max);

    /// <summary>The edge, Text size and number of <see cref="Cards"/> kept clear of. Where the room beside the ring and the
    /// cards is too narrow for the panel's words, they give way in this order (side-panel-fit: the player chose their Text
    /// size, and a card can be dragged away while a panel's words cannot):
    /// <list type="number">
    /// <item>the Text size steps down, but not below the size of Shaper's default text (<see cref="DefaultTextScale"/>; a
    /// player already at or under it gets no step here);</item>
    /// <item>then the panel covers first places of the widest cards;</item>
    /// <item>then it takes the other edge of the screen, on this screen only (the setting stays the player's);</item>
    /// <item>only then does the Text size step down to Shaper's smallest.</item>
    /// </list>
    /// Once the edge and the cards are chosen, the Text takes back as much of the player's size as that room holds.
    /// Never the ring, its tool list or the HUD. A word is broken in the middle only where none of these holds it (a player's
    /// own long name, a blueprint's). Folded, the edge tab keeps the player's Text size and sits on the edge the open panel takes,
    /// so folding and unfolding never move it across the screen.</summary>
    internal static (SideDock Dock, float TextScale, int Cards) GiveWay(in SideLayoutInput input, SideWords words, Measure measure)
    {
        var mine = input.Dock;
        var other = mine == SideDock.Right ? SideDock.Left : SideDock.Right;
        float want = ShaperTextScale.Of(input.TextScale), ts = want;
        if (input.Folded)
        {
            var open = GiveWay(input with { Folded = false }, words, measure).Dock;
            float tab = NeedOf(input, words, want, measure);
            int kept = Cards.Length;
            while (kept > 0 && !Holds(input, open, want, kept, tab)) kept--;
            return (open, want, kept);
        }
        float floor = Math.Min(ts, DefaultTextScale(input.KilnSize));
        float need = NeedOf(input, words, ts, measure);
        // 1: the Text size, beside every card
        while (ts > floor && !Holds(input, mine, ts, Cards.Length, need))
        {
            ts = StepDown(ts, floor);
            need = NeedOf(input, words, ts, measure);
        }
        while (true)
        {
            // 2, then 3: the cards, then the edge
            for (int side = 0; side < 2; side++)
                for (int keep = Cards.Length; keep >= 0; keep--)
                {
                    var dock = side == 0 ? mine : other;
                    if (!Holds(input, dock, ts, keep, need)) continue;
                    // The cards or the edge have made room: the Text takes back as much of the player's size as it now holds.
                    for (float bigger = want; bigger > ts + .001f; bigger = StepDown(bigger, ts))
                        if (Holds(input, dock, bigger, keep, NeedOf(input, words, bigger, measure))) return (dock, bigger, keep);
                    return (dock, ts, keep);
                }
            if (ts <= ShaperTextScale.Min) break;
            // 4
            ts = StepDown(ts, ShaperTextScale.Min);
            need = NeedOf(input, words, ts, measure);
        }
        // Nothing holds it: the edge with more room, beside as many cards as leave that room.
        var wider = WholeWidth(input, other, ts, 0) > WholeWidth(input, mine, ts, 0) ? other : mine;
        float widest = WholeWidth(input, wider, ts, 0);
        int most = 0;
        while (most < Cards.Length && WholeWidth(input, wider, ts, most + 1) >= widest) most++;
        return (wider, ts, most);
    }

    /// <summary>The next Text size down: a step of 0.1, never under <paramref name="floor"/>.</summary>
    private static float StepDown(float ts, float floor) => Math.Max(floor, MathF.Round(ts * 10 - 1) / 10);

    /// <summary>The room on <paramref name="dock"/>'s side beside the first <paramref name="cards"/> of <see cref="Cards"/>, in
    /// the whole pixels the window may use.</summary>
    internal static float WholeWidth(in SideLayoutInput input, SideDock dock, float textScale, int cards)
    {
        var room = RoomFor(input.Width, input.Height, input.Scale, textScale, dock, false, input.NavScale, input.CardScale, cards);
        return Math.Max(0, MathF.Floor(room.Right) - MathF.Ceiling(room.X));
    }

    private static bool Holds(in SideLayoutInput input, SideDock dock, float textScale, int cards, float need) =>
        WholeWidth(input, dock, textScale, cards) >= MathF.Floor(need);

    /// <summary>The width the panel needs at Text size <paramref name="ts"/>: its words whole (<see cref="NeedWidth"/>), or
    /// folded, its edge tab's icon and label.</summary>
    internal static float NeedOf(in SideLayoutInput input, SideWords words, float ts, Measure measure)
    {
        float u = UnitIn(input);
        if (!input.Folded) return NeedWidth(words, ts, u, measure);
        float label = 0, small = SmallUnits * ts * u;
        foreach (string word in words.Tab.Split(' ', StringSplitOptions.RemoveEmptyEntries)) label = Math.Max(label, measure(word, small).Width);
        return MathF.Ceiling(Math.Max(IconUnits * u * ShaperTextScale.Grow(ts), label) + 2 * Pad * u);
    }

    private static float UnitIn(in SideLayoutInput input) => Math.Max(.001f, float.IsFinite(input.Scale) && input.Scale > 0 ? input.Scale : 1);

    /// <summary>The panel width, in pixels, that holds every word of its own labels whole at Text size <paramref name="ts"/>:
    /// the tabs beside the fold button, the Brush | Area switch, the tools in their fewest columns, the number labels' column,
    /// the buttons, the notes and the footer, with the body's scrollbar beside them. Every page's words, so the panel keeps its
    /// width when the tool changes.</summary>
    internal static float NeedWidth(SideWords words, float ts, float u, Measure measure)
    {
        float title = TitleUnits * ts * u, text = TextUnits * ts * u, small = SmallUnits * ts * u, pad = Pad * u, space = Space * u;
        float Word(float size, params string[] labels)
        {
            float most = 0;
            foreach (string label in labels)
                foreach (string word in label.Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries))
                    most = Math.Max(most, measure(word, size).Width);
            return most;
        }
        float fold = Line(title, measure) + 8 * u;
        float header = 2 * (Word(title, words.Terrain, words.Blueprints) + 2 * space) + 2 * space + fold;
        float body = 2 * (Word(small, words.Brush, words.Area) + 2 * space) + space;
        body = Math.Max(body, 3 * (Word(small, [.. words.BrushNames]) + 2 * space) + 2 * space);
        body = Math.Max(body, 2 * (Word(small, [.. words.AreaNames]) + 2 * space) + space);
        body = Math.Max(body, Word(text, words.Size, words.Strength, words.Height, words.Depth) / LabelShare);
        body = Math.Max(body, 2 * (Word(small, words.MoreMaterials, words.Eyedropper) + 2 * space) + space);
        body = Math.Max(body, Word(small, words.Eyedropper, words.OpenBlueprints, words.AllBlueprints, words.GroundsOwn) + 4 * space);
        body = Math.Max(body, SlotsWidth(words.Change, words.Into, text, u, measure));
        body = Math.Max(body, Word(text, words.Material, words.AreaNote, words.LevelNote, words.BlueprintsEmpty, words.AreaHint, words.BrushHint));
        float footer = Math.Max(2 * (Word(small, words.Undo, words.Redo) + 2 * space) + space,
            Word(small, words.BrushHint, words.AreaHint, words.UseKey, words.BackKey));
        return 2 * pad + Math.Max(header, Math.Max(body + ScrollbarPixels(u) + space, footer)) + 1;
    }

    /// <summary>The number labels' column: at most this share of the body's width.</summary>
    private const float LabelShare = .36f;

    private static SidePanelLayout Fit(in SideLayoutInput input, SideDock dock, float ts, int cards, SideWords words,
        IReadOnlyList<string> blueprintNames, string? otherLine, Measure measure, bool tall)
    {
        var narrow = Build(input, dock, ts, cards, words, blueprintNames, otherLine, measure, wide: false, tall);
        if (input.Folded || !narrow.Scrolls || narrow.Room.Width <= narrow.Window.Width + 1) return narrow;
        // Taller than its room: where the room is wider (beside the ring at 1920 × 1080), lay the tools and materials out in
        // single rows instead of scrolling.
        var wide = Build(input, dock, ts, cards, words, blueprintNames, otherLine, measure, wide: true, tall);
        return Overflow(wide) < Overflow(narrow) ? wide : narrow;
    }

    private static SidePanelLayout Build(in SideLayoutInput input, SideDock dock, float ts, int cards, SideWords words,
        IReadOnlyList<string> blueprintNames, string? otherLine, Measure measure, bool wide, bool tall)
    {
        float u = UnitIn(input), grow = ShaperTextScale.Grow(ts);
        float title = TitleUnits * ts * u, text = TextUnits * ts * u, small = SmallUnits * ts * u;
        var room = RoomFor(input.Width, input.Height, input.Scale, ts, dock, tall, input.NavScale, input.CardScale, cards);
        float pad = Pad * u, space = Space * u, bar = ScrollbarPixels(u), clear = Bleed(u);
        // the window in whole pixels inside its room: Kiln places and clips windows on whole pixels
        float rx0 = MathF.Ceiling(room.X), rx1 = MathF.Floor(room.Right), ry0 = MathF.Ceiling(room.Y), ry1 = MathF.Floor(room.Bottom);
        float roomW = Math.Max(0, rx1 - rx0), roomH = Math.Max(0, ry1 - ry0);

        if (input.Folded)
        {
            float tabIcon = IconUnits * u * grow;
            float labelWidth = Math.Max(tabIcon, Math.Min(roomW - 2 * pad, 96 * u * grow));
            var label = Wrap(words.Tab, small, labelWidth, measure);
            float lw = label.Max(l => measure(l, small).Width);
            float w = Math.Min(roomW, MathF.Ceiling(Math.Max(tabIcon, lw) + 2 * pad));
            float h = MathF.Ceiling(pad + tabIcon + space + label.Count * Line(small, measure) + pad);
            float x = dock == SideDock.Right ? rx1 - w : rx0;
            float y = ry0 + MathF.Floor(Math.Max(0, (roomH - h) / 2));
            var tabWindow = new ShaperRect(x, y, w, Math.Min(h, roomH));
            float ly = y + pad + tabIcon + space;
            return new()
            {
                Input = input, Dock = dock, Window = tabWindow, Room = room, CardsKept = cards, Unit = u, TextScale = ts, TextSize = text, SmallSize = small, TitleSize = title,
                TabIcon = new(x + (w - tabIcon) / 2, y + pad, tabIcon, tabIcon),
                TabLabel = Lines(label, x + w / 2, ly, small, measure, centre: true),
            };
        }

        float width = MathF.Floor(Math.Min(roomW, Math.Max(NeedWidth(words, ts, u, measure), (wide ? WideUnits : PreferredUnits) * u * grow)));
        float inner = width - 2 * pad;
        float x0 = dock == SideDock.Right ? rx1 - width : rx0;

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
            tabs.Add(new(box, Lines(tabLines[i], box.X + box.Width / 2, 4 * u, title, measure, centre: true), i == 0 ? "##side.tab.terrain" : "##side.tab.blueprints"));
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

        // ---- body (relative to its top left), first as wide as the panel's inside
        float bx0 = MathF.Round(x0 + pad), bodyWidth = MathF.Round(x0 + pad + inner) - bx0;
        var body = BuildBody(input, words, blueprintNames, otherLine, measure, bodyWidth, u, space, text, small, pad, grow, null);

        // ---- heights: the body takes what the header and footer leave; when that is short, the hints scroll with the body
        float lineSmall = Line(small, measure);
        float footerHints = hintLines.Count == 0 ? 0 : space + hintLines.Count * lineSmall;
        // ImGui's resize corners take the clicks in the window's lower corners (not of a locked window): undo and redo end above them
        float corner = input.SizeLocked ? 0 : ResizeCorner(input.NavScale > 0 ? input.NavScale : input.Scale);
        float Fixed(float hintsHeight)
        {
            float under = space + keyLines.Count * lineSmall;
            return pad + buttonHeight + under + Math.Max(pad, corner - under - hintsHeight);
        }
        float footerFixed = Fixed(footerHints);
        float headerHeight = pad + tabHeight + space;
        bool hintsInBody = false;
        if (headerHeight + body.Height + clear + footerFixed + footerHints > roomH && footerHints > 0 && roomH - headerHeight - clear - footerFixed - footerHints < Math.Min(body.Height, 160 * u))
        {
            hintsInBody = true;
            footerHints = 0;
            footerFixed = Fixed(0);
            body = BuildBody(input, words, blueprintNames, otherLine, measure, bodyWidth, u, space, text, small, pad, grow, hint);
        }
        // whole pixels: the header and footer rounded up, the body as tall as it claims (or what is left of the room)
        float headerPixels = Claim(headerHeight), footerPixels = Claim(footerFixed + footerHints);
        float height = Math.Min(headerPixels + Claim(body.Height) + clear + footerPixels, roomH);
        // centred in its room; in the tall room it keeps its bottom and grows up only as far as it needs
        float y0 = tall ? ry1 - height : ry0 + MathF.Floor(Math.Max(0, (roomH - height) / 2));
        var window = new ShaperRect(x0, y0, width, height);
        float bodyTop = y0 + headerPixels, footerTop = y0 + height - footerPixels;
        var bodyRect = new ShaperRect(bx0, bodyTop, bodyWidth, Math.Max(0, footerTop - clear - bodyTop));
        // Taller than its place: the body scrolls (Kiln's child region shows its scrollbar once what it holds is taller), so its
        // parts are laid out again beside the scrollbar, never under it.
        bool scrolls = Claim(body.Height) > bodyRect.Height;
        if (scrolls)
            body = BuildBody(input, words, blueprintNames, otherLine, measure, Math.Max(1, bodyWidth - bar - space), u, space, text, small, pad, grow,
                hintsInBody ? hint : null);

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
            Input = input, Dock = dock, Window = window, Room = room, CardsKept = cards, Unit = u, TextScale = ts, TextSize = text, SmallSize = small, TitleSize = title,
            Tabs = tabs, FoldButton = foldRect, Body = bodyRect, BodyHeight = Claim(body.Height), Scrollbar = scrolls ? bar : 0,
            Switch = body.Switch, Tools = body.Tools, ToolIcon = body.Icon, ToolBadge = body.Badge, OtherNote = body.OtherNote, AreaNote = body.AreaNote, Numbers = body.Numbers,
            MaterialHeading = body.MaterialHeading, GroundsOwn = body.GroundsOwn, Slots = body.Slots, SlotArrow = body.SlotArrow, MaterialTiles = body.Materials, MoreMaterials = body.More, Eyedropper = body.Eyedropper,
            BlueprintTiles = body.BlueprintTiles, BlueprintsEmpty = body.Empty, BlueprintsButton = body.BlueprintsButton, BodyHints = body.Hints,
            Footer = new(x0, footerTop, width, y0 + height - footerTop), Undo = undo, Redo = redo, Hints = hints, KeyLine = keyLine,
        };
    }

    /// <summary>The height the body claims in its child region, in whole pixels (what Kiln's region compares with its own
    /// height to show its scrollbar).</summary>
    private static float Claim(float height) => MathF.Ceiling(height - .01f);

    /// <summary>The body's parts at <paramref name="width"/> pixels (relative to its top left); <paramref name="hints"/>: the
    /// footer's hints when they scroll with the body.</summary>
    private static BodyParts BuildBody(in SideLayoutInput input, SideWords words, IReadOnlyList<string> blueprintNames, string? otherLine,
        Measure measure, float width, float u, float space, float text, float small, float pad, float grow, string? hints)
    {
        // the number rows' labels share one column (the page's widest label, at most about a third of the row)
        string[] numberLabels = !input.Tool.Picked ? [] : !input.Tool.Area ? [words.Size, words.Strength]
            : input.Tool.Index switch { 0 or 1 => [words.Strength], 2 => [words.Height], _ => [words.Depth] };
        float labelColumn = numberLabels.Length == 0 ? 0 : numberLabels.Max(t => measure(t, text).Width);
        var body = new BodyBuilder(width, u, space, text, small, measure, Math.Min(labelColumn, width * LabelShare));
        var parts = new BodyParts();
        float icon = Math.Min(IconUnits * u * grow, width / 3 - 2 * pad);
        if (input.Tab == SideTab.Terrain)
        {
            parts.Switch = body.Chips([words.Brush, words.Area], ["##side.brush", "##side.area"]);
            if (input.Tool.Other && otherLine is not null) parts.OtherNote = body.Note(otherLine);
            var names = input.Tool.Area ? words.AreaNames : words.BrushNames;
            (parts.Tools, parts.Icon, parts.Badge) = body.Tiles(names, input.Tool.Area ? "##side.area." : "##side.brush.", icon);
            if (input.Tool.Picked)
            {
                if (input.Tool.Area)
                {
                    parts.AreaNote = body.Note(input.Tool.Index == 1 ? words.LevelNote : words.AreaNote); // (the area's first corner sets Level's height)
                    if (input.Tool.Index is 2 or 3) parts.Numbers.Add(body.Number(input.Tool.Index == 2 ? words.Height : words.Depth, "cells"));
                    if (input.Tool.Index is 0 or 1) parts.Numbers.Add(body.Number(words.Strength, "strength"));
                }
                else
                {
                    parts.Numbers.Add(body.Number(words.Size, "size"));
                    parts.Numbers.Add(body.Number(words.Strength, "strength"));
                    if (input.Tool.Materials)
                    {
                        // Swap: what changes and into what, in two slots; the tiles below fill the one that is lit
                        if (input.Tool.Replace) (parts.Slots, parts.SlotArrow) = body.Slots(words.Change, words.Into);
                        if (input.Tool.Raise) parts.GroundsOwn = body.Button(words.GroundsOwn, "##side.ground.own");
                        if (words.Mix is not null || !input.Tool.Replace && !input.Tool.Raise) parts.MaterialHeading = body.Note(words.Mix ?? words.Material);
                        parts.Materials = body.Materials(Math.Clamp(input.MaterialTiles, 0, 8), MaterialUnits * u);
                        (parts.More, parts.Eyedropper) = body.Buttons(words.MoreMaterials, "##side.more", words.Eyedropper, "##side.eyedropper");
                    }
                    else parts.Eyedropper = body.Button(words.Eyedropper, "##side.eyedropper");
                }
            }
        }
        else
        {
            // none yet and none at all are two things: the first look at the folder takes a moment
            if (blueprintNames.Count == 0) parts.Empty = body.Note(input.BlueprintsReading ? words.BlueprintsReading : words.BlueprintsEmpty);
            else parts.BlueprintTiles = body.Blueprints(blueprintNames, BlueprintUnits * u);
            parts.BlueprintsButton = body.Button(blueprintNames.Count == 0 ? words.OpenBlueprints : words.AllBlueprints, "##side.blueprints.card");
        }
        if (hints is not null) parts.Hints = body.Note(hints);
        parts.Height = body.Height;
        return parts;
    }

    private sealed class BodyParts
    {
        public IReadOnlyList<SideBox> Switch = [], Tools = [], BlueprintTiles = [], Slots = [];
        public IReadOnlyList<SideLine> OtherNote = [], AreaNote = [], MaterialHeading = [], Empty = [], Hints = [];
        public ShaperRect SlotArrow;
        public readonly List<SideNumber> Numbers = [];
        public IReadOnlyList<ShaperRect> Materials = [];
        public SideBox? GroundsOwn, More, Eyedropper, BlueprintsButton;
        public float Icon, Height;
        public bool Badge = true;
    }

    /// <summary>Every text line the layout places, with the width it may take (for the tests' "nothing is cut" check).</summary>
    public IEnumerable<(SideLine Line, float Room)> AllLines()
    {
        foreach (var l in TabLabel) yield return (l, Window.Width);
        foreach (var b in Tabs.Concat(Switch).Concat(Tools).Concat(BlueprintTiles)) foreach (var l in b.Lines) yield return (l, b.Box.Width);
        foreach (var b in new[] { GroundsOwn, MoreMaterials, Eyedropper, BlueprintsButton, Undo, Redo })
            if (b is not null) foreach (var l in b.Lines) yield return (l, b.Box.Width);
        float body = Body.Width - (Scrolls ? Scrollbar : 0);
        foreach (var l in OtherNote.Concat(AreaNote).Concat(MaterialHeading).Concat(BlueprintsEmpty).Concat(BodyHints)) yield return (l, body);
        foreach (var n in Numbers) foreach (var l in n.Label) yield return (l, body);
        foreach (var l in Slots.SelectMany(s => s.Lines)) yield return (l, body);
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

    /// <summary>The arrow's width in units. It is drawn, not written: not every font has one.</summary>
    private const float ArrowUnits = 16;
    /// <summary>The width the two slots take: each as wide as its word or its square, and the arrow between them.</summary>
    private static float SlotsWidth(string change, string into, float text, float u, Measure measure) =>
        Math.Max(measure(change, text).Width, MaterialUnits * u) + (ArrowUnits + 2 * Space) * u + Math.Max(measure(into, text).Width, MaterialUnits * u);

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

        /// <summary>The tool tiles: an icon over each name. The icon stays clear of a selected tile's check badge (in its top
        /// right corner): it is as big as <paramref name="largest"/> or as the tile leaves beside the badge, whichever is less;
        /// a tile too narrow for even a small icon beside the badge shows no badge.</summary>
        public (IReadOnlyList<SideBox> Tiles, float Icon, bool Badge) Tiles(IReadOnlyList<string> names, string id, float largest)
        {
            // one row when every word of every name fits its tile whole and the icon keeps its size; else two rows (2 or 3 columns)
            int columns = names.Count;
            float one = (width - space * (columns - 1)) / columns;
            foreach (string n in names)
                foreach (string word in n.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    if (measure(word, small).Width > one - 2 * space) columns = names.Count == 4 ? 2 : 3;
            if (one - 2 * BesideBadge(one) < largest - .5f) columns = names.Count == 4 ? 2 : 3;
            float w = (width - space * (columns - 1)) / columns, lh = Line(small, measure);
            bool badge = w - 2 * BesideBadge(w) >= SmallestIconUnits * u - .01f;
            float icon = Math.Max(0, Math.Min(largest, badge ? w - 2 * BesideBadge(w) : w - 2 * space));
            var lines = names.Select(n => Wrap(n, small, w - 2 * space, measure)).ToArray();
            var boxes = new SideBox[names.Count];
            float y = Next;
            for (int row = 0; row * columns < names.Count; row++)
            {
                int first = row * columns, last = Math.Min(names.Count, first + columns);
                int most = 1;
                for (int i = first; i < last; i++) most = Math.Max(most, lines[i].Count);
                float h = IconTopUnits * u + icon + 3 * u + most * lh + 6 * u;
                for (int i = first; i < last; i++)
                {
                    var box = new ShaperRect((i - first) * (w + space), y, w, h);
                    boxes[i] = new(box, Lines(lines[i], box.X + w / 2, y + IconTopUnits * u + icon + 3 * u, small, measure, centre: true), id + i);
                }
                y += h + space;
            }
            Height = y - space;
            return (boxes, icon, badge);
        }

        /// <summary>How far from a tile's right edge its check badge reaches, and a unit's gap (so a centred icon keeps that far
        /// from both edges).</summary>
        private float BesideBadge(float tileWidth) => tileWidth - FeelDraw.BadgeRect(tileWidth, 0, u).X0 + u;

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

        /// <summary>"Change" and "Into", each word over its slot, with the arrow between the slots.</summary>
        public (IReadOnlyList<SideBox> Slots, ShaperRect Arrow) Slots(string change, string into)
        {
            float side = MaterialUnits * u, y = Next, lh = Line(text, measure), top = y + lh + 2 * u;
            float arrow = ArrowUnits * u;
            float arrowAt = Math.Max(measure(change, text).Width, side) + space, second = arrowAt + arrow + space;
            Height = top + side;
            return ([new(new(0, top, side, side), Lines([change], 0, y, text, measure), "##side.slot.change"),
                new(new(second, top, side, side), Lines([into], second, y, text, measure), "##side.slot.into")],
                new(arrowAt, top + (side - arrow) / 2, arrow, arrow));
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
                    boxes[i] = new(box, Lines(lines[i], box.X + w / 2, y + 4 * u + picture + 3 * u, small, measure, centre: true), ""); // (its id is its blueprint's: ShaperPanel)
                }
                y += h + space;
            }
            Height = y - space;
            return boxes;
        }
    }
}
