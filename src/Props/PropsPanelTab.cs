using System.Globalization;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.Props;

/// <summary>What the server said to a choice or a preview made on Props' Move &amp; copy page. The list of props has the same
/// line for its own words ("Props ready."): those are never an answer, whichever page is open when it arrives.</summary>
internal sealed class PropsAnswer
{
    private PropTemplate[]? list;
    private string quiet = "";

    /// <summary>What is said now isn't an answer: another page, a list on its way.</summary>
    public void Quiet(PropsClientSnapshot state) => quiet = state.Status;

    /// <summary>Every frame: a list that arrived brought its own words.</summary>
    public void See(PropsClientSnapshot state)
    {
        if (ReferenceEquals(list, state.Choices)) return;
        list = state.Choices; Quiet(state);
    }

    /// <summary>The answer, or nothing.</summary>
    public string To(PropsClientSnapshot state) => state.Status == quiet ? "" : state.Status;
}

/// <summary>What the Move &amp; copy page does with the props chosen.</summary>
internal enum PropChange { Move, Turn, Copy, Remove }

/// <summary>Which page of Props a change belongs to. Its preview has the card's foot, so the page about it must be the open one: with a
/// prop set down, "Place it" stood where the change page has "Preview removal", and a click there placed another one.</summary>
internal static class PropsPages
{
    internal const int Choose = 0, Position = 1, Change = 2, Hammer = 3;

    /// <summary>The server's name of a change.</summary>
    internal static string Operation(PropChange change) => change switch
    {
        PropChange.Move => "prop-move",
        PropChange.Turn => "prop-rotate",
        PropChange.Copy => "prop-duplicate",
        _ => "prop-delete",
    };

    /// <summary>Which of the change page's changes it is; null: a new prop or a held object is put down, or it is no prop's at all.</summary>
    internal static PropChange? ChangeOf(PanelDraft draft)
    {
        if (draft.Parameters?.ContainsKey("held") == true) return null;
        foreach (var change in Enum.GetValues<PropChange>()) if (Operation(change) == draft.Operation) return change;
        return null;
    }

    /// <summary>The object a change is for when nothing is selected and no area is marked: the one the player aims at, whose name and
    /// frame they see. Before 1.13.1 the button stayed off there. Null: none, one Shaper leaves alone, or an object is in the hand
    /// (<paramref name="inHand"/>), which the card names instead.</summary>
    internal static PropLook? Aimed(PropsClientSnapshot state, bool marked, bool inHand = false) =>
        state.Selected == 0 && !marked && !inHand && state.Look is { Template: not null, Entity: not 0 } look ? look : null;

    /// <summary>Why the change page's button is grey, or null while there is something to change. Aiming helps neither with an object
    /// in the hand nor at one Shaper leaves alone, so the button doesn't ask for it there.</summary>
    /// <param name="busy">What to do with the object in the hand first; null: the hand is empty.</param>
    internal static string? Missing(PropsClientSnapshot state, bool marked, string? busy) =>
        state.Selected != 0 || marked || Aimed(state, marked, busy is not null) is not null ? null
        : busy ?? (state.Look is { Template: null } left ? left.Move ?? ShaperLocale.Get("props.refusals.not_a_prop") : ShaperLocale.Get("props.panel.select_first"));

    /// <summary>An aimed object's name for the line over the button: one line at every text size, so the card keeps its height while the
    /// aim goes from one object to the next. The whole name is at the top of the page.</summary>
    internal static string Brief(string name) => name.Length <= BriefLetters ? name : name[..(BriefLetters - 1)].TrimEnd() + "…";
    internal const int BriefLetters = 40;

    /// <summary>The player went from the change page to one of the others, or to it. What was previewed or asked for there goes; the
    /// prop stays in the hand.</summary>
    internal static bool Left(int was, int page) => (was == Change) != (page == Change);

    /// <summary>The page and the change to show with <paramref name="shown"/> (<see cref="PanelTabContainer.ShownChange"/>): the ones that
    /// are open, unless it belongs to another page, as when it was set down in the world and the card is opened again.</summary>
    internal static (int Page, PropChange Change) With(PanelDraft? shown, int page, PropChange change) =>
        shown is null || !shown.Operation.StartsWith("prop-", StringComparison.Ordinal) ? (page, change)
        : ChangeOf(shown) is { } its ? (Change, its)
        : (page == Change ? Position : page, change);
}

/// <summary>Discovered by M1/M3. Only intent is edited here; world changes are frozen panel drafts sent to the server.</summary>
public sealed class PropsPanelTab : IShaperPanelTab
{
    /// <summary>The steps a click turns by, as buttons (a visual picker, no typed degrees), and what they say.</summary>
    internal static readonly double[] TurnSteps = [1, 5, 15, 45, 90];
    private static readonly string[] turnStepWords = ["1°", "5°", "15°", "45°", "90°"];

    /// <summary>The rows of pictures on the Choose page, and where its next page begins (-1: none): after the pictures shown, which
    /// can be fewer than the server sent.</summary>
    internal const int PictureRows = 2;
    internal static int NextPage(int offset, int next, int sent, int page) => sent > page ? offset + page : next;

    /// <summary>Where a prop goes, in the order of the buttons: on a surface first, as a new hand starts.</summary>
    internal static readonly PropSnap[] Snaps = [PropSnap.Surface, PropSnap.Grid, PropSnap.Free, PropSnap.Line];

    /// <summary>The hammer's materials on one page: three rows of eight at Text size 100 %.</summary>
    internal const int MaterialsOnPage = 24;

    private string search = "", category = "All", materialSearch = "";
    private readonly PropsAnswer answer = new();
    // How far the chosen objects go, in the world: turning around changes what the sliders call it, not where the objects land (as the
    // sides of Move on the Copy & Paste card). It starts as half a metre to the player's right.
    private float dx, dy, dz;
    private bool wayStarted;
    private PropChange change;
    private bool materialsRequested;
    private int page, turnAxis, turnStep = 2, materialPage;
    private uint materialWorld;
    private (PropHammerMaterial[]? Of, string Term, PropHammerMaterial[] Shown) found = (null, "", []);
    private (string[] From, string[] Words)? categoryWords;
    private readonly SearchPause typing = new();
    private readonly CardTiles tiles = new();
    // 1.13.0: the preview of an invisible piece this card asked for and what it was aimed at (another size asks for it there
    // again), the sides in words and the names under the pictures, each made again only for another language or list.
    private (IReadOnlyDictionary<string, string> Args, PieceAim Aim)? asked;
    private (string Language, string[] Words) metres = ("", []);
    private (PropTemplate[]? Of, string Language, string[] Words) names = (null, "", []);
    /// <summary>A new angle ends the preview of how the chosen objects turn: it was made with the old one. A prop that is set down stays
    /// where it is and is asked for again, as with R.</summary>
    internal static bool TurnEndsPreview(bool ofChosen, PropsToolSettings before, PropsToolSettings now) => ofChosen && now != before;

    public ShaperTabs Tab => ShaperTabs.Props;
    public string Title => ShaperLocale.Get("props.panel.title");
    public int Order => ShaperPanelTabs.Order(Tab);
    public void Build(ShaperPanelContext context)
    {
        if (context.Container is not PanelTabContainer container) return;
        if (!context.Session.Connected || !context.Session.Grant.CanUse || !context.Session.Grant.Props || (context.Session.Grant.Tabs & ShaperTabs.Props) == 0)
        { PanelLayout.Note(container.Draw, ShaperLocale.Get("props.panel.no_access")); return; }
        var ui = container.Draw;
        var kit = container.Kit;
        var model = PropsClientModels.For(context.Session);
        model.SeenTab(); // prop-hands: the tab being shown counts as the Props tool being out (the hands-on keys work)
        var state = model.Snapshot;
        var tool = model.Tool;
        if (state.Fresh || typing.Take(Environment.TickCount64)) { typing.Clear(); model.Load(search, category); answer.Quiet(model.Snapshot); }
        var frameTool = tool;
        using var look = CardRows.Begin(ui, kit);
        int was = page;
        if (CardRows.Pages(ui, kit, "props.pages", TabCardControls.PropsPages, ref page)) answer.Quiet(state);
        if (PropsPages.Left(was, page)) container.Drop();
        else (page, change) = PropsPages.With(container.ShownChange, page, change);
        bool offered = container.Anyway is { Offered: true }; // after Drop, which takes the switch away
        answer.See(state);
        switch (page)
        {
            case PropsPages.Choose: Choose(); break;
            case PropsPages.Position: Position(); break;
            case PropsPages.Change: Change(); break;
            default: Hammer(); break;
        }
        // Only this frame's edits; never over a hands-on key's change at the same moment.
        Commit();

        // The pictures at once: a click takes one in hand.
        void Choose()
        {
            string total = state.Choices.Length == 0 ? "" : ShaperLocale.Get("props.panel.total", state.Total);
            string refresh = ShaperLocale.Get("props.panel.refresh") + "##props.refresh";
            float room = CardRows.Room(ui, kit), beside = (total.Length == 0 ? 0 : CardRows.WordUnits(kit, total) + CardRowRules.GapUnits) + CardRows.ButtonUnits(kit, refresh) + CardRowRules.GapUnits;
            if (ui.SearchField("##props.find", ref search, ShaperLocale.Get("props.panel.search"), options: new() { Width = Math.Max(1, room - beside) })) typing.Typed(Environment.TickCount64);
            if (total.Length > 0) CardRows.Words(ui, kit, total, field: true);
            if (CardRows.Button(ui, kit, refresh, beside: true)) { typing.Clear(); model.Load(search, category, state.Offset); }
            int chosen = Math.Max(0, Array.IndexOf(state.Categories, category));
            // the switch after a refusal and a piece's sizes need a row: with big letters, where the pictures fill the card, the
            // categories give theirs as a menu
            bool picked = (offered || tool.IsPiece) && Client.ShaperTextScale.Of(kit) > 1.1f ? TabCardControls.Menu(ui, "props.categories.menu", CategoryWords(state.Categories), ref chosen)
                : CardRows.Pages(ui, kit, "props.categories", CategoryWords(state.Categories), ref chosen);
            if (picked)
            { category = state.Categories[chosen]; typing.Clear(); model.Load(search, category); }
            if (state.Choices.Length == 0)
                // the categories come with the first answer: without them the list was refused, and the status says why
                CardRows.Note(ui, kit, state.Status == ShaperLocale.Get("props.panel.loading") ? ShaperLocale.Get("props.panel.pictures_loading")
                    : state.Categories.Length > 1 ? ShaperLocale.Get("props.panel.no_match") : state.Shown);
            tiles.Begin(ui, kit);
            // two rows of pictures: bigger letters make fewer in a row, and the pages follow. With big letters a refused piece keeps one:
            // its sizes and the refusal's switch both need theirs
            int page = Math.Min(PropChoiceWire.PageSize, tiles.In(offered && tool.IsPiece && Client.ShaperTextScale.Of(kit) > 1.1f ? 1 : PictureRows)), next = NextPage(state.Offset, state.Next, state.Choices.Length, page);
            string language = HandWords.Language;
            if (names.Of != state.Choices || names.Language != language) names = (state.Choices, language, [.. state.Choices.Select(PropNames.Tile)]);
            for (int i = 0; i < Math.Min(page, state.Choices.Length); i++)
            {
                var choice = state.Choices[i];
                if (!tiles.Tile("##props." + choice.Id.ToString("N"), choice.ItemId, names.Words[i], tool.Template?.Id == choice.Id,
                    InvisiblePieces.IsTile(choice) ? Frame(choice.Id == InvisiblePieces.FloorTile.Id) : null)) continue;
                if (tool.Template?.Id != choice.Id) container.Drop(); // "Place it" would still place the last one
                bool piece = InvisiblePieces.IsTile(choice);
                // a piece's picture stands the wall up or lays the floor flat
                if (piece) { Commit(); model.ChoosePiece(choice); }
                else tool = tool with { Template = choice, Refund = false, Scale = 1 };
                Renew(); // another kind gives the player's own turn back: the preview is asked for with that
                if (PropCatalogue.IsWall(choice.Name) && !(piece && model.Held?.Carried.Id == choice.Id)) Stage("prop-place", choice);
            }
            tiles.End(ui);
            Sizes();
            bool pages = state.Offset > 0 || next >= 0;
            if (pages)
            {
                if (CardRows.Button(ui, kit, ShaperLocale.Get("props.panel.previous") + "##props.previous", disabled: state.Offset == 0))
                    model.Load(search, category, Math.Max(0, state.Offset - page));
                if (CardRows.Button(ui, kit, ShaperLocale.Get("props.panel.more") + "##props.more", disabled: next < 0, beside: true)) model.Load(search, category, next);
            }
            bool always = tool.AlwaysShowWalls;
            if (CardRows.Switch(ui, kit, ShaperLocale.Get("props.panel.show_walls") + "##props.walls", ref always, beside: pages)) tool = tool with { AlwaysShowWalls = always };
            bool onWalls = ui.LastItem.Hovered;
            InHand();
            // with nothing in hand what F and C do; with a prop what becomes of it
            if (offered || tool.IsPiece) return; // the switch has their place; a piece's sizes took the room
            string hands = HandsOn(), kept = ShaperLocale.Get("props.panel.kept_note"), outlines = ShaperLocale.Get("props.panel.walls_note");
            CardRows.Explain(ui, kit, onWalls ? outlines : model.Held is null && tool.Template is null ? hands : kept, [hands, kept, outlines]);
        }

        void Position()
        {
            if (model.Held is not null) Hands();
            else Sizes();
            if (!PropScales.IsNormal(tool.Scale))
            {
                CardRows.Note(ui, kit, ShaperLocale.Get("props.panel.size", tool.Scale));
                if (model.Held is null && CardRows.Button(ui, kit, ShaperLocale.Get("props.panel.usual_size") + "##props.size.usual")) tool = tool with { Scale = 1 };
            }
            string distanceWords = ShaperLocale.Get("props.panel.distance"), heightWords = ShaperLocale.Get("props.panel.height"), where = ShaperLocale.Get("props.panel.where");
            float column = CardRows.Column(kit, "props.position.column", [where, distanceWords, heightWords]);
            int snap = CardRows.Choice(ui, kit, "props.snap", where,
                [ShaperLocale.Get("props.panel.snap.surface"), ShaperLocale.Get("props.panel.snap.grid"), ShaperLocale.Get("props.panel.snap.air"), ShaperLocale.Get("props.panel.snap.line")],
                Array.IndexOf(Snaps, tool.Snap), column: column);
            if (snap >= 0 && Snaps[snap] != tool.Snap)
            {
                // a spot along a line means nothing to the other three, and theirs nothing to it
                if (Snaps[snap] == PropSnap.Line || tool.Snap == PropSnap.Line) container.Drop();
                tool = tool with { Snap = Snaps[snap] };
            }
            float distance = (float)tool.Distance, height = (float)tool.Height;
            // along a line nothing hangs at a distance: how much goes down at once stands there
            if (tool.Snap == PropSnap.Line) Along();
            else if (CardRows.Number(ui, kit, "props.distance", distanceWords, ref distance, 2, 64, .5f, "%.1f", column)) tool = tool with { Distance = distance };
            if (CardRows.Number(ui, kit, "props.height", heightWords, ref height, -64, 64, .5f, "%.1f", column)) tool = tool with { Height = height };
            Rotation(ofChosen: false);
            bool may = context.Session.Grant.Admin || context.Session.Grant.PropsRefund, refund = tool.Refund && may;
            // an invisible piece has no item to give back, and its sizes take the room
            bool gives = may && !tool.IsPiece;
            if (gives) CardRows.Switch(ui, kit, ShaperLocale.Get("props.panel.refund") + "##props.refund", ref refund);
            tool = tool with { Refund = refund };
            InHand(beside: gives);
        }

        // "Along the line": one at a time or a whole row (a new prop only), and for a curve whether it goes straight between the points.
        // No label: the two say it themselves, and the switch needs the room beside them on a small screen.
        void Along()
        {
            if (model.Held is null)
            {
                int picked = CardRows.Choice(ui, kit, "props.line.many", "",
                    [ShaperLocale.Get("props.panel.line_one"), ShaperLocale.Get("props.panel.line_whole")], tool.WholeLine ? 1 : 0);
                if (picked >= 0 && picked == 1 != tool.WholeLine)
                {
                    container.Drop();
                    tool = tool with { WholeLine = picked == 1 };
                }
            }
            if (context.Session.Selection.Selection?.Shape != SelectionShape.Curve) return;
            bool straight = tool.Straight;
            if (!CardRows.Switch(ui, kit, ShaperLocale.Get("props.panel.line_straight") + "##props.line.straight", ref straight, beside: model.Held is null)) return;
            container.Drop();
            tool = tool with { Straight = straight };
        }

        // What is in the world already: with the hands, or everything chosen at once.
        void Change()
        {
            Hands();
            CardRows.Heading(ui, kit, ShaperLocale.Get("props.panel.change_heading"));
            if (CardRows.Button(ui, kit, ShaperLocale.Get("props.panel.select_area") + "##props.select.area")) model.Send("props-select");
            if (CardRows.Button(ui, kit, ShaperLocale.Get("props.panel.select_aimed") + "##props.select.aim", beside: true))
            {
                if (Crosshair.Available && Crosshair.TryGet(out var hit) && hit.Position is { } p)
                    model.Send("props-select", PropAim.Ask(p, hit.HasEntity));
                else model.NothingAimed();
            }
            CardRows.Say(ui, kit, state.Selected == 1 ? ShaperLocale.Get("props.panel.selected_count_one", 1) : ShaperLocale.Get("props.panel.selected_count_other", state.Selected));
            // the server's answer to a choice or a preview made on this page, never the list's
            if (!offered) CardRows.Note(ui, kit, answer.To(state)); // a refusal with the switch stands in the foot
            int now = (int)change;
            if (CardRows.Pages(ui, kit, "props.change", [ShaperLocale.Get("props.panel.change.move"), ShaperLocale.Get("props.panel.change.turn"), ShaperLocale.Get("props.panel.change.copy"), ShaperLocale.Get("props.panel.change.remove")], ref now))
            { change = (PropChange)now; container.Drop(); }
            // only what the choice uses: a move never turns, a copy goes beside its original as it stands
            if (change is PropChange.Move or PropChange.Copy)
            {
                if (!wayStarted) { wayStarted = true; (dx, dz) = SideChoice.InWorld(.5f, 0, container.ToViewer); }
                string side = ShaperLocale.Get("props.panel.move_side"), up = ShaperLocale.Get("props.panel.move_up"), away = ShaperLocale.Get("props.panel.move_away");
                float column = CardRows.Column(kit, "props.move.column", [side, up, away]);
                var (toRight, toAway) = SideChoice.Seen(dx, dz, container.ToViewer);
                bool moved = CardRows.Number(ui, kit, "props.move.side", side, ref toRight, -64, 64, .5f, "%.1f", column);
                moved |= CardRows.Number(ui, kit, "props.move.up", up, ref dy, -64, 64, .5f, "%.1f", column);
                moved |= CardRows.Number(ui, kit, "props.move.away", away, ref toAway, -64, 64, .5f, "%.1f", column);
                if (moved)
                {
                    (dx, dz) = SideChoice.InWorld(toRight, toAway, container.ToViewer);
                    container.Drop(); // a preview shows the way it was made with
                }
            }
            else if (change == PropChange.Turn) Rotation(ofChosen: true);
            // Remove objects was easy to look for here: it is a tool of its own now
            else CardRows.Note(ui, kit, ShaperLocale.Get("props.panel.remove_all", ShaperLocale.Get("tools.fill.variants.objects"), ShaperLocale.Get("tools.fill.groups.clear")));
            string label = change switch
            {
                PropChange.Move => ShaperLocale.Get("props.panel.preview_move"),
                PropChange.Turn => ShaperLocale.Get("props.panel.preview_turn"),
                PropChange.Copy => ShaperLocale.Get("props.panel.preview_copy"),
                _ => ShaperLocale.Get("props.panel.preview_removal"),
            };
            if (offered) Anyway();
            bool marked = context.Session.Selection.Selection is not null;
            string? busy = model.Held is null ? null : PropsClientModel.BusyWords;
            var aimed = PropsPages.Aimed(state, marked, busy is not null);
            string? why = PropsPages.Missing(state, marked, busy);
            if (container.Foot.Press(label + "##props.change", why, change == PropChange.Remove ? UiButtonKind.Destructive : UiButtonKind.Primary)) Stage(PropsPages.Operation(change), of: aimed);
            // the aim moves on after a change, so the object is named again once the answer to the last one was read
            if (aimed is not null && !offered) container.Foot.Next(ShaperLocale.Get("props.panel.affects_aimed", PropsPages.Brief(aimed.Name)));
            else container.Foot.Say(aimed is not null ? ShaperLocale.Get("props.panel.affects_aimed", PropsPages.Brief(aimed.Name))
                : state.Selected == 0 ? ShaperLocale.Get("props.panel.affects_area") : ShaperLocale.Get("props.panel.affects_selected"));
        }

        void Hammer()
        {
            if (!materialsRequested || materialWorld != Kiln.Client.ClientWorldSession)
            { materialsRequested = true; materialWorld = Kiln.Client.ClientWorldSession; model.LoadMaterials(); }
            bool freeHammer = tool.FreeHammer;
            if (CardRows.Button(ui, kit, ShaperLocale.Get("props.panel.own_material") + "##props.materials.own", selected: tool.Material == 0)) tool = tool with { Material = 0 };
            if (CardRows.Switch(ui, kit, ShaperLocale.Get("props.panel.free_hammer") + "##props.freeHammer", ref freeHammer, beside: true)) tool = tool with { FreeHammer = freeHammer };
            if (ui.SearchField("##props.material.find", ref materialSearch, ShaperLocale.Get("props.panel.search_materials"), options: new() { Width = CardRows.Room(ui, kit) })) materialPage = 0;
            if (state.Materials.Length == 0 && CardRows.Button(ui, kit, ShaperLocale.Get("props.panel.load_materials") + "##props.materials.load")) model.LoadMaterials();
            string term = materialSearch.Trim();
            if (found.Of != state.Materials || found.Term != term)
                found = (state.Materials, term, [.. state.Materials.Where(m => m.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase))]);
            var choices = found.Shown;
            int pages = Math.Max(1, (choices.Length + MaterialsOnPage - 1) / MaterialsOnPage);
            materialPage = Math.Clamp(materialPage, 0, pages - 1);
            tiles.Begin(ui, kit);
            foreach (var material in choices.AsSpan(materialPage * MaterialsOnPage, Math.Min(MaterialsOnPage, choices.Length - materialPage * MaterialsOnPage)))
                if (tiles.Tile("##props.material." + material.Material, material.Icon, material.DisplayName, tool.Material == material.Material)) tool = tool with { Material = material.Material };
            tiles.End(ui);
            if (pages > 1) materialPage += CardTiles.Pager(ui, kit, "props.materials", materialPage > 0, materialPage < pages - 1, ShaperLocale.Get("panel.blueprints.page", materialPage + 1, pages));
        }

        // After something protected stopped a change: the switch the tools' cards have under More options, for that change alone.
        void Anyway(bool beside = false)
        {
            var way = container.Anyway!;
            bool on = way.On;
            if (CardRows.Switch(ui, kit, ShaperLocale.Get("panel.options.include_protected") + "##props.anyway", ref on, disabled: way.Waits, beside: beside)) way.On = on;
        }

        // What is in hand; the button that shows it in the world is in the foot, beside the way back there (or what is still missing).
        // beside: another switch is the last thing drawn, and the page has no row to spare.
        void InHand(bool beside = false)
        {
            var held = model.Held;
            if (offered) Anyway(beside); // in the place of the line that names what is in hand
            if (held is null && tool.Template is null) return;
            bool whole = tool.WholeRow(held);
            var row = tool.OnTheLine ? model.Row(tool, held) : null;
            var spot = whole ? null : Spot(state.Aim, held);
            string? why = row is { Problem: not RowProblem.None } ? LineRow.Words(row.Problem)
                : !whole && spot is null ? ShaperLocale.Get("props.panel.why.aim", ShaperLocale.Key("settings")) : null;
            container.Foot.ToWorld();
            if (container.Foot.Press((whole ? ShaperLocale.Get("props.panel.preview_line") : held is null ? ShaperLocale.Get("props.panel.preview")
                : ShaperLocale.Get("props.panel.preview_spot")) + "##props.preview", why, UiButtonKind.Secondary))
            {
                if (held is not null && spot is { } at && model.HeldDraft(at.At, false, context.Session.Temporary, at.Turned) is { } put) Put(put, state.Aim);
                else Stage("prop-place", tool.Template);
            }
            if (offered || tool.IsPiece) return; // the line above the world names a piece, with the sizes set here
            string name = PropNames.InHand(tool, held) ?? held?.Name ?? PropNames.Of(tool.Template!);
            CardRows.Say(ui, kit, held is null ? ShaperLocale.Get("props.panel.selected", name)
                : held.Copy ? ShaperLocale.Get("props.panel.copying", name) : ShaperLocale.Get("props.panel.moving", name));
            container.Foot.Say(ShaperLocale.Get("props.panel.how", ShaperLocale.Key("confirm"), ShaperLocale.Key("back")));
        }

        // 1.13.0: an invisible wall's or floor's two sides, where the player looks after picking its picture or picking one up; and
        // beside them whether it holds water (1.14.0).
        void Sizes()
        {
            if (!tool.IsPiece) return;
            string language = HandWords.Language;
            if (metres.Language != language) metres = (language, [.. InvisiblePieces.Sides.Select(side => ShaperLocale.Get("props.panel.metres", side))]);
            var sides = tool.Sides;
            int width = Side("props.piece.width", ShaperLocale.Get("props.panel.piece_width"), sides.Width, beside: false);
            // as the hint row and its name say it: a wall tilted until it lies flat has a length
            int second = Side("props.piece.second", PiecePlacing.Flat(PiecePlacing.Turn(tool, model.Held)) ? ShaperLocale.Get("props.panel.piece_length") : ShaperLocale.Get("props.panel.piece_height"),
                sides.Second, beside: true);
            bool water = tool.HoldsWater, switched = CardRows.Switch(ui, kit, ShaperLocale.Get("props.panel.piece_water") + "##props.piece.water", ref water, beside: true);
            if (width == 0 && second == 0 && !switched) return;
            tool = tool.Sized(new(InvisiblePieces.Step(sides.Width, width), InvisiblePieces.Step(sides.Second, second))) with { HoldsWater = water };
            Commit();
            Resized();

            int Side(string id, string label, int now, bool beside)
            {
                int at = InvisiblePieces.IndexOf(now);
                return CardRows.Stepper(ui, kit, id, label, metres.Words[at], metres.Words[^1], at == 0, at == metres.Words.Length - 1, beside);
            }
        }

        // The preview this card asked for shows the old piece: it is asked for again for the same spot. What the placement tool set
        // down asks again by itself (PropsPlacementTool.Tick).
        void Resized()
        {
            if (asked is not { } was || !Same(container.ShownChange?.Parameters, was.Args)) return;
            if (model.Held is not { } held) Stage("prop-place", tool.Template, was.Aim);
            else if (Spot(was.Aim, held) is { } at && model.HeldDraft(at.At, false, context.Session.Temporary, at.Turned) is { } put) Put(put, was.Aim);
            else container.Drop();
        }

        static bool Same(IReadOnlyDictionary<string, string>? shown, IReadOnlyDictionary<string, string> sent) => shown is not null &&
            shown.GetValueOrDefault("x") == sent.GetValueOrDefault("x") && shown.GetValueOrDefault("y") == sent.GetValueOrDefault("y") &&
            shown.GetValueOrDefault("z") == sent.GetValueOrDefault("z") && shown.GetValueOrDefault("template") == sent.GetValueOrDefault("template") &&
            shown.GetValueOrDefault("entity") == sent.GetValueOrDefault("entity");

        // Where the piece in the hand goes for what is aimed at; any other prop goes to the target as it is. Along a line, the place
        // nearest the aim, with the turn it has there.
        (WorldPosition At, PropsToolSettings? Turned)? Spot(PieceAim? aim, PropHeld? held)
        {
            if (tool.OnTheLine) return aim is { } on && model.OnLine(tool, held, on.Point) is { } stand ? (stand.At, stand.Tool) : null;
            if (!tool.IsPiece) return state.Target is { } target ? (target, null) : null;
            if (aim is not { } there) return null;
            try { return (PiecePlacing.At(there, tool, held, state.Origin, state.CellSize), null); }
            catch (ArgumentException) { return null; }
        }

        // The whole row: the placement tool takes the preview over, so that it stays with what the world shows.
        void StageRow()
        {
            if (model.RowArgs(tool) is not { } args) return;
            uint before = ShaperPanelStaging.Host?.PreviewShown ?? 0;
            if (!container.Preview(new PanelDraft("prop-place", Temporary: context.Session.Temporary, Parameters: args, Refund: tool.Refund))) return;
            model.AskedByCard(new(args, context.Session.Selection.Selection), tool, before);
            tool = tool with { Refund = false }; Commit();
        }

        void Put(PanelDraft draft, PieceAim? aim)
        {
            if (tool.IsPiece && aim is { } there && draft.Parameters is { } sent) asked = (sent, there);
            container.Preview(draft);
        }

        // of: the one object a change is for, when nothing is selected or marked
        void Stage(string op, PropTemplate? template = null, PieceAim? aim = null, PropLook? of = null)
        {
            if (op == "prop-place" && tool.WholeRow(model.Held)) { StageRow(); return; }
            var args = new Dictionary<string, string>(StringComparer.Ordinal);
            void Set(string key, double value) => args[key] = value.ToString("R", CultureInfo.InvariantCulture);
            Set("yaw", tool.Yaw); Set("pitch", tool.Pitch); Set("roll", tool.Roll); args["free"] = tool.FreeRotation ? "1" : "0";
            PieceAim? aimed = null;
            if (op == "prop-place")
            {
                if (template is null) return;
                var (kind, spot) = (template, state.Target);
                if (InvisiblePieces.IsTile(template))
                {
                    // the picture stands for the size picked, with its own middle for what is aimed at
                    if (tool.Actual is not { } sized || (aim ?? state.Aim) is not { } there) return;
                    (kind, spot, aimed) = (sized, Spot(there, null)?.At, there);
                    if (tool.Quarter != 0) args["quarter"] = "1";
                }
                if (tool.OnTheLine)
                {
                    // where it goes on the line, and turned as it stands there
                    if ((aim ?? state.Aim) is not { } there || Spot(there, null) is not { Turned: { } turned } stand) return;
                    (spot, aimed) = (stand.At, there);
                    Set("yaw", turned.Yaw); Set("pitch", turned.Pitch); Set("roll", turned.Roll); args["free"] = "1";
                }
                if (spot is not { } p) return;
                args["template"] = kind.Id.ToString("D"); Set("x", p.X); Set("y", p.Y); Set("z", p.Z);
                if (!PropScales.IsNormal(tool.Scale)) Set("scale", tool.Scale);
            }
            else
            {
                Set("dx", dx); Set("dy", dy); Set("dz", dz);
                if (of is not null) args["entity"] = of.Entity.ToString(CultureInfo.InvariantCulture);
                else if (state.Selected > 0) args["picked"] = "1";
            }
            Put(new PanelDraft(op, Temporary: context.Session.Temporary, Parameters: args, Refund: tool.Refund), aimed);
            tool = tool with { Refund = false }; Commit();
        }

        string Key(PropHandKey key) => model.KeyName(key) is { } k ? " · " + k : "";
        string InBrackets(PropHandKey key) => model.KeyName(key) is { } k ? " (" + k + ")" : ""; // inside a sentence
        string HandsOn() => ShaperLocale.Get("props.panel.hands.aim_how", InBrackets(PropHandKey.PickUp), InBrackets(PropHandKey.Copy), InBrackets(PropHandKey.PlaceMore));

        // prop-hands: the object in hand, or the one aimed at, with its name and the hands-on buttons (their keys beside them).
        void Hands()
        {
            if (model.Held is { } held)
            {
                // the Position page is full with big letters: under its rows it says what is in the hand and how to put it down anyway
                bool placing = page == PropsPages.Position;
                if (!placing) Named(held.Template.ItemId, PropNames.InHand(tool, held) ?? held.Name, tool.IsPiece ? Frame(PiecePlacing.Flat(PiecePlacing.Turn(tool, held))) : null);
                if (tool.IsPiece) Sizes(); // in the place of how to put it down, which the hint row says too
                else if (!placing) CardRows.Note(ui, kit, held.Copy ? ShaperLocale.Get("props.panel.hands.copy_how", ShaperLocale.Key("confirm")) : ShaperLocale.Get("props.panel.hands.put_how", ShaperLocale.Key("confirm")));
                if (CardRows.Button(ui, kit, (held.Copy ? ShaperLocale.Get("props.panel.hands.stop_copying", ShaperLocale.Key("back")) : ShaperLocale.Get("props.panel.hands.put_back", ShaperLocale.Key("back"))) + "##props.hands.back"))
                {
                    if (page != PropsPages.Change) container.Drop(); // where it was to go; the change page's preview is another one
                    model.PutBack();
                }
                if (held.Copy)
                {
                    bool keep = tool.KeepCopying;
                    if (CardRows.Switch(ui, kit, ShaperLocale.Get("props.panel.hands.keep_copying") + "##props.hands.keep", ref keep, beside: true)) model.Edit(t => t with { KeepCopying = keep });
                }
                Renew();
                return;
            }
            if (state.Look is not { } aimed) { CardRows.Note(ui, kit, HandsOn()); return; }
            Named(aimed.Icon, aimed.Name, aimed.Template is { } kind && InvisiblePieces.Find(kind.Id) is not null ? Frame(PiecePlacing.Flat(aimed.Rotation)) : null);
            if (CardRows.Button(ui, kit, ShaperLocale.Get("props.hints.pick_up_button") + Key(PropHandKey.PickUp) + "##props.hands.pick", disabled: !aimed.CanMove)) model.PickUp(copy: false);
            if (CardRows.Button(ui, kit, ShaperLocale.Get("props.hints.copy") + Key(PropHandKey.Copy) + "##props.hands.copy", disabled: !aimed.CanCopy, beside: true)) model.PickUp(copy: true);
            if (CardRows.Button(ui, kit, ShaperLocale.Get("props.hints.place_more") + Key(PropHandKey.PlaceMore) + "##props.hands.more", disabled: !aimed.CanPlace, beside: true)) model.PlaceMore();
            if (aimed.Move is { } cantMove) CardRows.Note(ui, kit, cantMove);
            if (aimed.Copy is { } cantCopy && cantCopy != aimed.Move) CardRows.Note(ui, kit, cantCopy);
            if (aimed.Place is { } cantPlace && cantPlace != aimed.Move && cantPlace != aimed.Copy) CardRows.Note(ui, kit, cantPlace);
            Renew();
        }

        // after a hands-on button: this frame goes on from what it made of the settings
        void Renew() { Commit(); frameTool = tool = model.Tool; }

        // an invisible piece's picture: a frame that stands, or one that lies
        UiImage? Frame(bool flat) => container.Glyph(flat ? "piece.floor" : "piece.wall");

        void Named(uint icon, string name, UiImage? glyph)
        {
            float nx = ui.Cursor.ScreenX, ny = ui.Cursor.ScreenY, size = kit.U(40), room = ui.Cursor.AvailWidth - size - kit.U(10);
            var (_, slot) = kit.Hit("##props.hands.icon", nx, ny, nx + size, ny + size);
            kit.ItemSlot(nx, ny, nx + size, ny + size, icon == 0 ? null : Ui.ItemImage(new(icon)), false, slot);
            if (icon == 0) CardTiles.Drawn(kit, glyph, nx, ny, size);
            float heldSize = Client.ShaperTextScale.Sz(kit, 17);
            kit.Text(nx + size + kit.U(10), ny + (size - kit.LineHeight(GameTextStyle.UiControl, heldSize)) / 2, kit.Fit(name, GameTextStyle.UiControl, heldSize, room), GameTextStyle.UiControl, heldSize);
            PanelLayout.ClaimAt(ui, kit, nx, ny, size + kit.U(10) + room, size);
        }

        void Rotation(bool ofChosen)
        {
            var before = tool;
            string turn = ShaperLocale.Get("props.panel.turn"), step = ShaperLocale.Get("props.panel.turn_step");
            string angleWords = turnAxis switch { 0 => ShaperLocale.Get("props.panel.yaw"), 1 => ShaperLocale.Get("props.panel.pitch"), _ => ShaperLocale.Get("props.panel.roll") };
            float column = CardRows.Column(kit, "props.turn.column", [turn, angleWords, step]);
            int axis = CardRows.Choice(ui, kit, "props.turn.axis", turn,
                [ShaperLocale.Get("props.panel.axis_yaw"), ShaperLocale.Get("props.panel.axis_pitch"), ShaperLocale.Get("props.panel.axis_roll")], turnAxis, column: column);
            if (axis >= 0) turnAxis = axis;
            bool free = tool.FreeRotation;
            float angle = (float)PropTurn.Angle(tool, turnAxis);
            if (CardRows.Number(ui, kit, "props.turn.angle", angleWords, ref angle, -180, 180, free ? 1 : 15, "%.0f°", column))
                tool = PropTurn.Set(tool, turnAxis, free ? PropTurn.Round(angle) : PropGeometry.SnapDegrees(angle));
            int picked = CardRows.Choice(ui, kit, "props.turn.step", step, turnStepWords, turnStep, column: column);
            if (picked >= 0) turnStep = picked;
            if (CardRows.Button(ui, kit, ShaperLocale.Get("props.panel.ccw") + "##props.turn.ccw")) tool = PropTurn.By(tool, turnAxis, TurnSteps[turnStep]);
            if (CardRows.Button(ui, kit, ShaperLocale.Get("props.panel.cw") + "##props.turn.cw", beside: true)) tool = PropTurn.By(tool, turnAxis, -TurnSteps[turnStep]);
            free = tool.FreeRotation;
            if (CardRows.Switch(ui, kit, ShaperLocale.Get("props.panel.turn_freely") + "##props.free", ref free, beside: true))
                tool = free ? tool with { FreeRotation = true } : PropTurn.Snap(tool);
            if (TurnEndsPreview(ofChosen, before, tool)) container.Drop();
        }

        void Commit()
        {
            if (tool == frameTool) return;
            var (was, edited) = (frameTool, tool);
            model.Edit(now => PropsClientModel.Merge(now, was, edited));
            frameTool = tool;
        }
    }

    /// <summary>The categories' names, read again only when the server sends other categories.</summary>
    private string[] CategoryWords(string[] categories)
    {
        if (categoryWords is { } kept && ReferenceEquals(kept.From, categories)) return kept.Words;
        string[] words = [.. categories.Select(PropCatalogue.CategoryWord)];
        categoryWords = (categories, words);
        return words;
    }
}
