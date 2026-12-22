using System.Globalization;
using Kiln;
using KilnShaper.Protocol;

namespace KilnShaper.Panel;

/// <summary>Direction A's options card and material flyout: two fitted, side-by-side Kiln windows, with
/// no backdrop so the world stays sharp, at the side of the screen across from the side panel and as tall as their content.
/// The card holds only the current tool: header with what the tool does, variant tiles, the context strip (area and what Enter
/// will do), the one thing the tool needs, the More options fold and the footer. Wide cards:
/// Blueprints (900) and Settings (940). Admin areas host their own tabs (IShaperPanelTab) unchanged.</summary>
public sealed partial class ShaperPanel
{
    /// <summary>A kit text size in units at Kiln's Text size (the kit draws an explicit size as given): Kiln's Creative menu's rule.</summary>
    private static float Sz(UiKit k, float units) => Client.ShaperTextScale.Sz(k, units);

    private readonly UiKit kit = new(), flyoutKit = new();
    private readonly PanelPictureCache<UiImage> art = new(96);
    private readonly Dictionary<string, byte[]?> artPng = [];
    private PanelPlacement? cardPlace, flyoutPlace;
    private (PanelSpot Card, PanelSpot Flyout)? firstSpots;
    /// <summary>Where Kiln opens the two windows when it remembers no place for them. They keep it when they are made again (the
    /// player changed their opacity): <see cref="PanelPlacement"/> knows by it that Kiln forgot their place.</summary>
    internal (PanelSpot Card, PanelSpot Flyout) FirstSpots() =>
        firstSpots ??= (PanelChrome.CardSpot(CardWidth, CardHeight), PanelChrome.FlyoutSpot(CardWidth, CardHeight));
    private ShaperRect? cardDrawn;
    private int flyoutCategory, copyAngle;
    private const float CanvasWidth = 1920, CanvasHeight = 1080;
    private static readonly string[] FillOps = ["set", "replace", "walls", "floor", "ceiling", "outline", "hollow", "overlay", "tapestry", "excavate"];

    /// <summary>The card's width in UI units: 488, or the job's wide card.</summary>
    private int CardWidth => (int)(job?.Width ?? 488);

    /// <summary>Kiln's top-right HUD box (other mods' and Kiln's status lines, y 400 at 1920 × 1080, about 44 tall) ends
    /// about here: the card stays under it (panel-fix: a 652-high card reached up to y 380 and the box showed over its top
    /// right corner).</summary>
    internal const float TopRightHudBottom = 456;

    /// <summary>A job's card height in UI units before its content is known (its first frame), and always for the cards that fill
    /// what they get (<see cref="FitsContent"/>).</summary>
    internal static int HeightFor(string? id) => id switch
    {
        null => 440,
        "history" or "area" => 560,
        _ => 576,
    };

    /// <summary>Whether the card is as tall as its content, up to the free height. Blueprints' list fills the card, and the card
    /// without a job scrolls its own material grid.</summary>
    internal static bool FitsContent(ShaperJob? j) => j is not null && j.Id != "blueprints";

    /// <summary>The cards beside whose tools the World tools belong: theirs and Settings. A tool's own card has no room for them;
    /// they stay in the menu beside the ring.</summary>
    internal static bool ShowsWorldTools(ShaperJob j) => j.Id == "settings" || j.CaptionKey == "tools.world_admin";

    /// <summary>The card's bounds on the reference canvas at its first height. Runtime placement also fits the viewport and
    /// leaves room beside the card when the material picker is open.</summary>
    internal (float X0, float Y0, float X1, float Y1) CardBounds()
    {
        lock (gate)
        {
            var b = PanelChromeLayout.Options(CanvasWidth, CanvasHeight, 1, CardWidth, CardHeight, false).Card;
            return (b.X, b.Y, b.Right, b.Bottom);
        }
    }

    private int CardHeight => job is null && armedTool is Ops.BrushDabTool ? 576 : HeightFor(job?.Id);

    private bool CompactCard;
    private int areaPage;

    // The body's content in pixels (its padding included) as it was drawn last, and the height the card asked for then.
    private float cardContent = float.PositiveInfinity, cardAsked;

    /// <summary>The edge the side panel is on: the card opens across from it.</summary>
    private SideDock CardAcrossFrom
    {
        get
        {
            if (sideState.Show == SideShow.Hidden) cardAcrossFrom = null;
            else if (sideLayout is { } shown) cardAcrossFrom = shown.Dock; // a panel being laid out again stays where it was
            return cardAcrossFrom ?? sideDock;
        }
    }
    private SideDock? cardAcrossFrom;

    /// <summary>Where Kiln drew the card this frame, and whether Shaper gives it its size (the player has not resized it).</summary>
    private bool ReadCard(UiDraw ui)
    {
        // side-panel-fit: the side panel keeps clear of the cards at the scale they really draw at
        sideCardsAtDpi = UiGameLook.Available && MathF.Abs(ui.Scale - UiGameLook.Scale.Scale) > .01f;
        if (card is null || cardPlace is null || PanelPlacement.Drawn(card.Placement, ui.Width, ui.Height, ui.Scale) is not { } drawn) return false;
        cardDrawn = drawn;
        return cardPlace.GivesSize;
    }

    /// <summary>The card stays where the player put it (Nexus 484), and at the size they gave it: Shaper lays it out across from the
    /// side panel, <paramref name="height"/> pixels tall, until the player moves it (then only its size) or resizes it (then
    /// nothing), and pulls it back on screen when the display changes (PanelPlacement).</summary>
    private void PlaceCard(UiDraw ui, float height)
    {
        if (card is null || cardPlace is null || cardDrawn is not { } drawn) return;
        cardAsked = height;
        var wanted = PanelChromeLayout.Options(ui.Width, ui.Height, ui.Scale, CardWidth, height / Math.Max(.01f, ui.Scale), flyoutOpen, CardAcrossFrom).Card;
        if (cardPlace.Decide(drawn, wanted, ui.Width, ui.Height, ui.Scale, ui.WindowMovedByUser || ui.WindowResizedByUser) is { } r)
            PanelPlacement.Give(card, r, ui.Width, ui.Height, ui.Scale);
    }

    /// <summary>The material picker: Shaper's layout beside the card while Shaper still lays the card out, else beside the
    /// card wherever the player put it; once the player moves or resizes the picker, where they put it.</summary>
    private void PlaceFlyout(UiDraw ui)
    {
        if (flyout is null || flyoutPlace is null || PanelPlacement.Drawn(flyout.Placement, ui.Width, ui.Height, ui.Scale) is not { } drawn) return;
        var wanted = cardPlace is { Following: false } && cardDrawn is { } c
            ? PanelChromeLayout.FlyoutBeside(c, ui.Width, ui.Height, ui.Scale)
            : PanelChromeLayout.Options(ui.Width, ui.Height, ui.Scale, CardWidth, CardHeight, true, CardAcrossFrom).Flyout;
        if (flyoutPlace.Decide(drawn, wanted, ui.Width, ui.Height, ui.Scale, ui.WindowMovedByUser || ui.WindowResizedByUser) is { } r)
            PanelPlacement.Give(flyout, r, ui.Width, ui.Height, ui.Scale);
    }

    private void DrawCard(UiDraw ui)
    {
        lock (gate)
        {
            if (disposed) return;
            bool menu = ui.MenuOpen || MenuOpen();
            bool bare = ui.HeldMods == KeyMods.None;
            if (!menu && ((!Shortcuts.Changed("back") && bare && ui.KeyPressed(UiKey.Escape, claim: true)) | ui.KeyPressed(UiKey.GamepadB, claim: true))) { Back(); return; }
            // The window and the tool session share one Tab gesture, driven by KeyInput rather than ImGui's copy.
            if (!menu && !Shortcuts.Changed("tools") && bare) ui.KeyPressed(UiKey.Tab, claim: true);
            if (!menu && !Shortcuts.Changed("confirm") && bare && !UiWidgets.Input.TextActive && ui.KeyPressed(UiKey.Enter, claim: true)) Apply();
            if (!menu && ui.KeyPressed(UiKey.GamepadLB, claim: true)) Wheel(-1, KeyMods.Ctrl);
            if (!menu && ui.KeyPressed(UiKey.GamepadRB, claim: true)) Wheel(1, KeyMods.Ctrl);
            if (!ui.HasLayout || !UiWidgets.Available)
            { ui.TextWrapped(ShaperLocale.Get("panel.needs_kiln_controls")); return; }
            var k = kit.Begin(ui);
            bool sized = ReadCard(ui), fits = sized && FitsContent(job);
            long now = Clock();
            ReadFooterWords(now);
            FeelCardBegin(now);
            // A card Shaper sizes can grow to the free height, so that decides; one the player sized has what they gave it.
            var (freeTop, freeBottom) = PanelChromeLayout.FreeHeight(ui.Width, ui.Height, ui.Scale, CardWidth);
            float whole = k.ContentArea.Height, grow = fits && cardDrawn is { } at ? Math.Max(0, freeBottom - freeTop - at.Height) : 0;
            CompactCard = PanelChromeLayout.Compact(whole + grow, k.Scale);
            if (job is null)
            {
                if (armedTool is Ops.BrushDabTool brush) DrawExternalBrushSettings(ui, k, brush);
                else DrawWelcome(ui, k);
                PanelLayout.End(ui);
                PlaceCard(ui, CardHeight * ui.Scale);
                return;
            }
            DrawHeader(ui, k);
            if (ShowsWorldTools(job)) DrawCardNavigation(ui, k);
            var area = k.ContentArea;
            float gap = k.U(8);
            // card-footer: the footer is laid out from its words before the body (never last frame's height), so the body
            // takes exactly what is left and the footer never scrolls or cuts its message.
            var foot = job.Id != "settings"
                ? FooterLayout(area.Width, k.Scale, Client.ShaperTextScale.Of(k), footerMeasure.For(ui, k), PanelLayout.FooterRoom(area.Height + grow, gap, k.Scale), k.Tokens.Revision)
                : null;
            var rooms = PanelLayout.CardRooms(area.Height, foot, gap, k.Scale, CompactCard, fits ? cardContent : float.PositiveInfinity);
            DrawCardBody(ui, k, area.Width, rooms.Body, fits ? area.Height + grow - gap - (foot?.Height ?? gap) : null, now);
            // As tall as the content: what the body and the footer lack (or have too much) on top of what the card has now.
            float asks = !fits || cardDrawn is not { } drawn ? CardHeight * ui.Scale
                : MathF.Ceiling(drawn.Height + cardContent + ContentSlack - rooms.Body + (foot is null ? 0 : foot.Height - rooms.Footer));
            // The regions fill the card to its last pixel and are items themselves: another item after them would add ImGui's
            // spacing, and the whole card would scroll by it.
            if (foot is not null) DrawFooterRegion(ui, k, foot, area.Width, rooms.Footer, now, grows: fits && grow > 0 && asks > cardAsked + 1);
            PlaceCard(ui, asks);
        }
    }

    /// <summary>Pixels a body gets beyond its content: ImGui cuts a region to whole pixels, and a card within two pixels of
    /// what it asks for is left as it is.</summary>
    private const float ContentSlack = 4;

    /// <summary>The body region; it notes how tall its content is. <paramref name="room"/>: the most the body can get where the card
    /// is as tall as its content (nothing drawn in it may go by the height it has now, or the card would never settle);
    /// null: it has what it has.</summary>
    private void DrawCardBody(UiDraw ui, UiKit k, float width, float height, float? room, long now)
    {
        bool begun = PanelLayout.BeginCardRegion(ui, k, "##shaper.card.body", width, height, CardFooterLayout.PadUnits, CardFooterLayout.PadUnits);
        try
        {
            if (!begun) return;
            TabCardControls.BodyRoom = room is null || DrawsItself(job!.Id) ? room : Math.Min(room.Value, k.U(HostedUnits));
            float top = ui.Cursor.ScreenY;
            DrawBody(ui, kit);
            cardContent = ui.Cursor.ScreenY - top + 2 * k.U(CardFooterLayout.PadUnits);
            Veil(ui, kit, BodyEntered(now), fromLeft: true);
            PanelLayout.End(ui);
        }
        finally
        {
            TabCardControls.BodyRoom = null;
            ui.EndChild();
        }
    }

    /// <summary>The height a hosted tab is told it has: they were made for a body this tall and choose their short form by it.</summary>
    private const float HostedUnits = 118;

    private void DrawWelcome(UiDraw ui, UiKit k) => DrawHome(ui, k);

    private void DrawHeader(UiDraw ui, UiKit k)
    {
        var c = ui.Cursor;
        float pad = k.U(CardFooterLayout.PadUnits); // in line with the body and the footer, which leave room for a glow
        float x = c.ScreenX + pad, y = c.ScreenY, side = k.U(CompactCard ? 32 : 48), right = c.ScreenX + c.AvailWidth - pad;
        long now = Clock();
        var tile = FeelDraw.Tile(k, "##card.tools", x, y, x + side, y + side, Palette.Open, now: now);
        if (GlyphImage(job!.Icon, 255, 251, 236) is { } icon) PanelLayout.Picture(ui, k, icon, tile.X0 + k.U(8), tile.Y0 + k.U(8), tile.Width - k.U(16));
        FeelDraw.TileFront(k, tile);
        if (Pointed(k, tile.Item))
        {
            string all = ShaperLocale.Get("panel.card.all_tools", ShaperLocale.Key("tools"));
            k.Tip(x, y + side + k.U(4), all, right);
            Hint(all);
        }
        if (tile.Clicked) { if (Palette.Open) Palette.Escape(); else Palette.Browse(); }
        // a new job or variant: its title slides in from the left
        // Kiln's Text size: the caption, the title and the key line grow; the title moves down under a taller caption and
        // the header grows to hold it.
        float captionSize = Sz(k, 12), titleSize = Sz(k, 22), keySize = Sz(k, 14);
        string title = armedTool is not null && VariantOf(job) is null ? armedTool.Name : VariantOf(job)?.Label ?? job.Title;
        float tx = x + side + k.U(14) - k.U(FeelLook.TitleSlideUnits) * (1 - BodyEntered(now));
        // The key line on the right gives way to its short form before the title would be cut (a longer name at 140 %).
        string world = ShaperLocale.Get("panel.card.world", ShaperLocale.Key("settings"));
        float keyWidth = CompactCard ? 0 : Math.Max(k.U(170), k.Measure(world, GameTextStyle.UiSecondary, keySize).Width + k.U(16));
        if (CompactCard || PanelLayout.ShortKeyLine(right - x - side - k.U(14), k.Measure(title, GameTextStyle.UiSubsection, titleSize).Width, keyWidth))
        {
            world = ShaperLocale.Get("panel.card.world_short", ShaperLocale.Key("settings"));
            keyWidth = Math.Max(CompactCard ? k.U(100) : 0, k.Measure(world, GameTextStyle.UiSecondary, keySize).Width + k.U(16));
        }
        float titleY = CompactCard ? y + k.U(4) : y + k.U(2) + k.LineHeight(GameTextStyle.UiCaption, captionSize) + k.U(1.6f);
        if (!CompactCard) k.Text(tx, y + k.U(2), job.Caption.ToUpperInvariant(), GameTextStyle.UiCaption, captionSize);
        k.Text(tx, titleY, k.Fit(title, GameTextStyle.UiSubsection, titleSize, Math.Max(1, right - tx - keyWidth)), GameTextStyle.UiSubsection, titleSize);
        k.Text(right, y + k.U(8), world, GameTextStyle.UiSecondary, keySize, null, TextAlign.Right);
        float bottom = Math.Max(y + side, titleY + k.LineHeight(GameTextStyle.UiSubsection, titleSize)) + k.U(4);
        if (!CompactCard) bottom = DrawAbout(ui, k, x, bottom + k.U(4), right - x, now);
        PanelLayout.Block(ui, k, x, y, right, bottom);
    }

    private string aboutText = "";
    private (JobVariant? Tool, ShaperJob Job, int Words, object Keys)? aboutTextFor;
    private float aboutRoom;
    private (ShaperJob Job, float Width, float Size, int Words)? aboutRoomFor;

    /// <summary>What a tool does, in one short sentence (an area shape: its clicks); without one the job's own.</summary>
    internal static string About(ShaperJob j, JobVariant? v) => v is null || j.Id == "history" ? j.Description
        : AreaTileShape(v) is { } shape ? Selections.AreaGuide.Short(shape)
        : ShaperLocale.Get("panel.card.about." + v.Id); // text-keys: panel.card.about.*.*, panel.card.about.*.*.*

    /// <summary>The line under the title: what the card's tool does, or what the hovered control will do. It always has the room
    /// the card's longest sentence takes, so the tiles under it stay put; a hint that needs more isn't shown here (its control
    /// has it as a tip). Answers its bottom.</summary>
    private float DrawAbout(UiDraw ui, UiKit k, float x, float y, float width, long now)
    {
        float size = k.U(Sz(k, CardFooterLayout.TextUnits)), wrap = Math.Max(1, width);
        var v = VariantOf(job);
        object keys = Client.ShaperShortcuts.Display; // an area shape's sentence names its clicks
        if (aboutTextFor is not { } text || text != (v, job!, footerWords, keys))
        {
            aboutTextFor = (v, job!, footerWords, keys);
            aboutText = About(job!, v);
        }
        if (aboutRoomFor is not { } room || room != (job!, wrap, size, footerWords))
        {
            aboutRoomFor = (job!, wrap, size, footerWords);
            aboutRoom = ui.MeasureText(About(job!, null), size, wrap).Height;
            if (job!.Id != "history")
                foreach (var each in job.Variants) aboutRoom = Math.Max(aboutRoom, ui.MeasureText(About(job, each), size, wrap).Height);
        }
        string shown = CurrentHint(now) is { } hint && ui.MeasureText(hint, size, wrap).Height <= aboutRoom + .5f ? hint : aboutText;
        DrawFading(ui, aboutWords, shown, now, x, y, k.TokenColor(UiToken.Sub), size, wrap);
        return y + aboutRoom + k.U(2);
    }

    private void DrawBody(UiDraw ui, UiKit k)
    {
        switch (job!.Id)
        {
            case "fill": DrawFill(ui, k); break;
            case "shapes": DrawShapes(ui, k); break;
            case "ground": DrawGround(ui, k); break;
            case "copy": DrawCopy(ui, k); break;
            case "area": DrawArea(ui, k); break;
            case "history": DrawHistory(ui); break;
            case "settings": DrawSettings(ui, k); break;
            case "blueprints":
                if (CompactCard) DrawCompactBlueprints(ui, k);
                else { DrawSaveBlueprint(ui); DrawBlueprints(ui, k); }
                break;
            default: DrawHosted(ui, k); break;
        }
    }

    /// <summary>The jobs whose card the panel draws itself (DrawBody); every other job hosts a feature's tab.</summary>
    internal static bool DrawsItself(string jobId) => jobId is "fill" or "shapes" or "ground" or "copy" or "area" or "history" or "settings" or "blueprints";

    /// <summary>The tab a hosted job's card shows: a feature's own tab wins over the "not ready in this build" slot.</summary>
    internal static IShaperPanelTab? HostedTab(IEnumerable<IShaperPanelTab> tabs, ShaperTabs tab) =>
        tabs.Where(t => t.Tab == tab).OrderBy(t => t is EmptyPanelSlot ? 1 : 0).FirstOrDefault();

    // ---- the parts every card shares ----

    /// <summary>The job's variants as picture tiles: the current group's first few, then More for the rest
    /// (<see cref="CardTileLayout"/>).</summary>
    private void DrawVariantTiles(UiDraw ui, UiKit k)
    {
        if (CompactCard) { DrawToolMenu(ui, k); return; }
        var current = VariantOf(job);
        var c = ui.Cursor;
        var key = (job, current?.Group ?? "", current, moreVariants, c.AvailWidth, k.Scale, Client.ShaperTextScale.Of(k), footerWords);
        if (cardTiles is null || key != cardTilesFor)
        {
            cardTilesFor = key;
            cardTiles = LayTiles(k, job!, current, c.AvailWidth);
        }
        var row = cardTiles;
        float side = row.TileWidth, high = k.U(CardTileLayout.TileHeight), picture = Math.Min(k.U(56), side - k.U(12));
        foreach (var t in row.Tiles)
        {
            float x = c.ScreenX + t.X, y = c.ScreenY + t.Y;
            var v = t.Tool;
            string? why = v is null ? null : WhyLocked(v);
            bool allowed = why is null;
            bool picked = v is not null && IsPicked(v);
            var tile = FeelDraw.Tile(k, t.Id, x, y, x + side, y + high, picked, !allowed);
            var item = tile.Item;
            byte ink = allowed ? (byte)236 : (byte)128;
            var image = v is null ? GlyphImage("more", 255, 251, ink) : VariantPicture(v, allowed ? (byte)255 : (byte)128, allowed ? (byte)251 : (byte)132, ink).Image;
            // as wide as its square whatever the tile is, moving with the tile's lift
            if (image is not null) PanelLayout.Picture(ui, k, image, (tile.X0 + tile.X1 - picture) / 2, (tile.Y0 + tile.Y1 - picture) / 2, picture);
            FeelDraw.TileFront(k, tile);
            var tone = picked ? UiToken.Gold : !allowed ? UiToken.Muted : (UiToken?)null;
            float name = y + high + k.U(CardTileLayout.NameGap);
            k.Text(x + side / 2, name, t.First, GameTextStyle.UiControl, row.NameSize, tone, TextAlign.Center);
            if (t.Second is not null) k.Text(x + side / 2, name + row.NameLine, t.Second, GameTextStyle.UiControl, row.NameSize, tone, TextAlign.Center);
            bool pointed = Pointed(k, item);
            if (pointed && why is not null) k.Tip(x, y - k.U(24), why, c.ScreenX + c.AvailWidth);
            if (pointed && v is not null) Hint(why ?? TileHint(v));
            if (!tile.Clicked) continue;
            if (v is null) moreVariants = !moreVariants;
            else if (allowed) PickTile(v);
        }
        PanelLayout.Block(ui, k, c.ScreenX, c.ScreenY, c.ScreenX + c.AvailWidth, c.ScreenY + row.Height);
    }

    private CardTileLayout LayTiles(UiKit k, ShaperJob j, JobVariant? current, float width) => CardTileLayout.Build(j.Id, j.Group(current?.Group ?? ""), current,
        moreVariants, width, k.Scale, Client.ShaperTextScale.Of(k), ShaperLocale.Get("panel.card.more"), ShaperLocale.Get("panel.card.fewer"),
        (text, size) => (k.Measure(text, GameTextStyle.UiControl, size).Width, k.LineHeight(GameTextStyle.UiControl, size)));

    /// <summary>The small card's tools: one menu.</summary>
    private void DrawToolMenu(UiDraw ui, UiKit k)
    {
        string? current = VariantOf(job)?.Id;
        var group = job!.Group(VariantOf(job)?.Group ?? "");
        int selected = Math.Max(0, group.ToList().FindIndex(v => v.Id == current));
        if (TabCardControls.Pages(ui, k, "variant." + job.Id, group.Select(v => v.Label).ToArray(), ref selected)) PickTile(group[selected]);
    }

    private CardTileLayout? cardTiles;
    private (ShaperJob? Job, string Group, JobVariant? Current, bool Expanded, float Width, float Scale, float Text, int Words) cardTilesFor;

    // the hovered tile's sentence, read once
    private (JobVariant Tool, int Words, string Text)? tileHint;
    private string TileHint(JobVariant v)
    {
        if (tileHint is not { } kept || kept.Tool != v || kept.Words != footerWords) tileHint = kept = (v, footerWords, About(job!, v));
        return kept.Text;
    }

    /// <summary>Why the player can't use a tool of the open card: no drain node or no water here (s4-water), or their group's
    /// rights; null when they can.</summary>
    private string? WhyLocked(JobVariant v) => v.Op == "drain" && WaterDenied(waterDrain) is { } dry ? dry
        : ShaperJobs.Allowed(v, session.Grant) ? null : WhyVariant(v, session.Grant);

    /// <summary>A tool chosen in the card (a tile, or the small card's menu, which can't grey one out): the footer says why
    /// when the player can't use it.</summary>
    internal void PickTile(JobVariant v)
    {
        lock (gate)
        {
            if (job is null) return;
            if (WhyLocked(v) is { } why) TurnedDown(cardRefusal = why);
            else Choose(job, v, close: false);
        }
    }

    /// <summary>The mouse is on it, or the gamepad's (or keyboard's) focus shows on it. The focus alone also stays on what the
    /// mouse clicked last, so a tip that asked only for it would stay up beside the next one.</summary>
    private static bool Pointed(UiKit k, UiItem item) => item.Hovered || item.Focused && k.NavVisible;

    /// <summary>The context strip: the marked area, then what Enter will do (or why not yet) and the preview's state.</summary>
    private void DrawContext(UiDraw ui, JobVariant v)
    {
        var s = session.Selection;
        if (KindOf(v) == JobKind.Area || job!.Id is "area" or "copy")
        {
            if (s.Selection is { } sel)
            {
                string metres = cellSize > 0 ? ShaperLocale.Get("panel.context.metres", sel.Bounds.SizeX * cellSize, sel.Bounds.SizeY * cellSize, sel.Bounds.SizeZ * cellSize) : "";
                PanelLayout.Note(ui, ShaperLocale.Get("panel.context.area", sel.Bounds.SizeX, sel.Bounds.SizeY, sel.Bounds.SizeZ, metres));
                if (Chip(ui, "area.clear", ShaperLocale.Get("panel.context.clear"), beside: true)) { Drop(); debounce.Cancel(); RequestFromUi("sel", new ShaperArgs().Set("#0", "clear")); }
            }
            else if (v.Op != "path") PanelLayout.Note(ui, ShaperLocale.Get("panel.context.no_area")); // a path asks for its curve below
        }
        var line = EnterLineFor(v);
        DrawStatusChip(ui, kit, line.Ready);
        if (!line.Ready) { PanelLayout.Note(ui, line.Reason); return; }
        string state = State.Phase == PreviewPhase.Ready ? ShaperLocale.Get("panel.context.preview_ready")
            : State.Phase == PreviewPhase.Loading || debounce.Pending ? ShaperLocale.Get("panel.context.preview_building") : "";
        PanelLayout.Note(ui, AreaContextLine(v, line, state));
    }

    /// <summary>The one material the tool needs (or Change → Into), recent picks beside it, and the mix.</summary>
    private void DrawMaterialSlot(UiDraw ui, UiKit k, JobVariant v)
    {
        bool swap = v.Op is "replace" or "tapestry" || v.Op == "brush" && v.Value == "replace";
        if (!v.NeedsMaterial && !swap) return;
        ui.SectionDivider(swap ? ShaperLocale.Get("panel.material.change_into") : ShaperLocale.Get("panel.material.heading"));
        var c = ui.Cursor;
        float x = c.ScreenX, y = c.ScreenY, side = k.U(64), gap = k.U(12), left = x, end = x + c.AvailWidth;
        if (swap)
        {
            MaterialSlot(k, "slot.from", x, y, side, fromMaterial is { } f ? (byte)f : (byte)0, ShaperLocale.Get("panel.material.change"), left, x + side + gap * 1.5f, true);
            k.Text(x + side + gap, y + side / 2 - k.LineHeight(GameTextStyle.UiSubsection, Sz(k, 22)) / 2, "→", GameTextStyle.UiSubsection, Sz(k, 22));
            x += side + gap * 3;
            left = x - gap * 1.5f;
        }
        MaterialSlot(k, "slot.into", x, y, side, material, swap ? ShaperLocale.Get("panel.material.into") : air ? AirName : water ? WaterName : Materials.Of(material)?.Name ?? ShaperLocale.Get("panel.material.pick_one"), left, end, false, water, air);
        float rx = x + side + gap * 2, small = k.U(40);
        int shownRecent = 0;
        for (int i = 0; i < recent.Count && shownRecent < 4; i++)
        {
            byte m = recent[i];
            if (m == material && !water && !air) continue;
            shownRecent++;
            var choice = Materials.Of(m);
            if (choice is null) continue;
            var (clicked, item) = FeelDraw.Slot(k, "##recent." + m, rx, y + k.U(12), rx + small, y + k.U(12) + small, Ui.ItemImage(choice.Icon), false, now: Clock());
            if (Pointed(k, item)) { k.Tip(rx, y - k.U(12), choice.Name, c.ScreenX + c.AvailWidth); Hint(ShaperLocale.Get("panel.feel.hint.recent", choice.Name)); }
            if (clicked) { SetMaterial(m); break; } // the list has a new order now
            rx += small + k.U(6);
        }
        PanelLayout.Block(ui, k, c.ScreenX, y, c.ScreenX + c.AvailWidth, y + side + k.U(3.2f) + k.LineHeight(GameTextStyle.UiControl, Sz(k, 14)));
        if (mix.Count == 0) return;
        PanelLayout.Note(ui, ShaperLocale.Get("panel.material.mix", MixWords()));
        if (Chip(ui, "mix.clear", ShaperLocale.Get("panel.material.clear_mix"), beside: true)) { mix.Clear(); OptionsChanged(); }
    }

    private void MaterialSlot(UiKit k, string id, float x, float y, float side, byte value, string caption, float left, float right, bool from, bool isWater = false, bool isAir = false)
    {
        var choice = isWater || isAir ? null : Materials.Of(value);
        long now = Clock();
        string slotId = "##" + id;
        // a new material in the slot (picked in the picker, a recent one, a number key): the slot pops
        var feel = PanelFeel.Ui.Get(slotId, now);
        long shown = isAir ? -1 : isWater ? -2 : value;
        if (MaterialShown(id, shown)) feel.PickAt = Math.Max(1, now);
        bool open = flyoutOpen && !siteSupportSlot && fromSlot == from;
        var (clicked, item) = FeelDraw.Slot(k, slotId, x, y, x + side, y + side, isAir ? AirPicture() : isWater ? WaterPicture() : choice is null ? null : Ui.ItemImage(choice.Icon), open, now: now, badge: false);
        // the name under its slot, moved over when it is wider: a long material name has the card's width before it is cut
        string name = k.Fit(caption, GameTextStyle.UiControl, Sz(k, 14), Math.Max(1, right - left));
        k.Text(PanelLayout.Under(x + side / 2, k.Measure(name, GameTextStyle.UiControl, Sz(k, 14)).Width, left, right), y + side + k.U(2), name,
            GameTextStyle.UiControl, Sz(k, 14), open ? UiToken.Gold : null);
        bool pointed = Pointed(k, item);
        if (pointed && (isWater || isAir || choice is not null)) k.Tip(x, y - k.U(24), isAir ? AirName : isWater ? WaterName : choice!.Name, x + k.U(420));
        if (pointed) Hint(from ? ShaperLocale.Get("panel.feel.hint.pick_from") : ShaperLocale.Get("panel.feel.hint.pick_material"));
        if (clicked) OpenFlyout(from);
    }

    private void OpenFlyout(bool from)
    {
        fromSlot = from; siteSupportSlot = false; flyoutOpen = true;
        flyoutCategory = recent.Count > 0 ? 0 : 1;
    }

    /// <summary>The More options fold: masks, a one-off temporary change, protected objects (admins).</summary>
    private void DrawMoreOptions(UiDraw ui)
    {
        if (Chip(ui, "more", moreOpen ? ShaperLocale.Get("panel.options.fewer") : ShaperLocale.Get("panel.options.more"), moreOpen)) ToggleMoreOptions();
        if (!moreOpen) return;
        bool changed = false;
        if (VariantOf(job) is { } current && WaterTool(current)) PanelLayout.Note(ui, WaterNoMask);
        else if (VariantOf(job)?.Op != "clearcube")
        {
            changed = ui.Toggle(ShaperLocale.Get("panel.options.mask_surface"), ref maskSurface) | ui.Toggle(ShaperLocale.Get("panel.options.mask_solid"), ref maskSolid) | ui.Toggle(ShaperLocale.Get("panel.options.mask_air"), ref maskAir);
            string[] categories = ["All", "Ground", "Blocks"];
            for (int i = 0; i < categories.Length; i++)
            {
                if (Chip(ui, "mask." + categories[i], categories[i] == "All" ? ShaperLocale.Get("panel.options.mask_all") : categories[i] == "Ground" ? ShaperLocale.Get("panel.options.mask_ground") : ShaperLocale.Get("panel.options.mask_blocks"), maskCategory == categories[i], beside: i > 0))
                { maskCategory = categories[i]; changed = true; }
            }
        }
        if (temporary) PanelLayout.Note(ui, ShaperLocale.Get("panel.options.temporary_note"));
        else changed |= ui.Toggle(ShaperLocale.Get("panel.options.temporary_once"), ref temporaryOnce);
        if (session.Grant.Admin)
        {
            changed |= ui.Toggle(ShaperLocale.Get("panel.options.include_protected"), ref includeProtected);
            // protect-scope (Wulfhram): the switch is one change only (it turns off when a change is made); say so.
            PanelLayout.Note(ui, ShaperLocale.Get("panel.options.include_protected_once"));
        }
        if (changed) OptionsChanged();
    }

    /// <summary>A small secondary button as wide as its words; <paramref name="beside"/>: after the last one when it fits.</summary>
    private bool Chip(UiDraw ui, string id, string label, bool selected = false, bool disabled = false, bool beside = false) =>
        PanelLayout.Button(ui, kit, ChipLabel(label, id), UiButtonKind.Secondary, true, selected, disabled, beside);

    // A card draws its chips every frame: their labels are made once.
    private readonly Dictionary<(string Label, string Id), string> chipLabels = [];
    internal string ChipLabel(string label, string id)
    {
        if (chipLabels.TryGetValue((label, id), out var whole)) return whole;
        if (chipLabels.Count >= 512) chipLabels.Clear(); // another language, a long history
        return chipLabels[(label, id)] = label + "##" + id;
    }

    /// <summary>A full-width primary Kiln button with the click flash (<see cref="FeelDraw.AfterButton"/>).</summary>
    private static bool Primary(UiDraw ui, string label, bool disabled = false)
    {
        bool clicked = ui.ActionButton(label, UiButtonKind.Primary, new() { Disabled = disabled });
        FeelDraw.AfterButton(ui, label, clicked, false, disabled);
        return clicked;
    }

    /// <summary>A number with a slider and − / + steps. A change re-previews (area tools) or re-arms (aimed tools, brushes).</summary>
    private bool Number(UiDraw ui, string label, ref int value, int min, int max, int step = 1)
    {
        float n = value;
        bool changed = TabCardControls.Number(ui, kit, label, label, ref n, min, max, step, "%.0f");
        int next = Math.Clamp((int)MathF.Round(n), min, max);
        if (!changed || next == value) return false;
        value = next; OptionsChanged();
        return true;
    }

    /// <summary>"The side you look at", up, down (and every side, for growing and shrinking).</summary>
    private void DrawDirections(UiDraw ui, bool allSides)
    {
        (string Id, string Label)[] choices = allSides
            ? [("look", ShaperLocale.Get("panel.direction.look")), ("up", ShaperLocale.Get("panel.direction.up")), ("down", ShaperLocale.Get("panel.direction.down")), ("all", ShaperLocale.Get("panel.direction.all"))]
            : [("look", ShaperLocale.Get("panel.direction.look")), ("up", ShaperLocale.Get("panel.direction.up")), ("down", ShaperLocale.Get("panel.direction.down"))];
        if (!allSides && direction == "all") direction = "look";
        if (CompactCard)
        {
            int selected = Math.Max(0, Array.FindIndex(choices, c => c.Id == direction));
            if (TabCardControls.Pages(ui, kit, "direction", choices.Select(c => c.Label).ToArray(), ref selected))
            { direction = choices[selected].Id; OptionsChanged(); }
            return;
        }
        for (int i = 0; i < choices.Length; i++)
            if (Chip(ui, "direction." + choices[i].Id, choices[i].Label, direction == choices[i].Id, beside: i > 0)) { direction = choices[i].Id; OptionsChanged(); }
    }

    // ---- the jobs ----

    private void DrawFill(UiDraw ui, UiKit k)
    {
        var v = VariantOf(job)!;
        DrawVariantTiles(ui, k);
        DrawContext(ui, v);
        if (WaterTool(v)) PanelLayout.Note(ui, WaterNote());
        // card-footer: the picker's bottom line stays short; what Air does with Replace is said here
        if (air && v.Op == "replace") PanelLayout.Note(ui, ShaperLocale.Get("panel.picker.air_replace"));
        if (v.Op == "clearcube")
        {
            PanelLayout.Note(ui, ShaperLocale.Get("panel.clearcube.note", ShaperLocale.Key("confirm"), ShaperLocale.Key("size_pair")));
            (int Cells, string Key)[] presets =
            [
                (8, "panel.clearcube.preset_small"),
                (16, "panel.clearcube.preset_medium"),
                (32, "panel.clearcube.preset_large"),
                (48, "panel.clearcube.preset_huge"),
            ];
            for (int i = 0; i < presets.Length; i++)
            {
                var (cells, key) = presets[i];
                if (Chip(ui, "clearcube.size." + cells, ShaperLocale.Get(key), clearSize == cells, beside: i > 0)) // text-keys: panel.clearcube.preset_*
                { clearSize = cells; OptionsChanged(); }
            }
            Number(ui, ShaperLocale.Get("panel.clearcube.size"), ref clearSize, Ops.ClearCubeOperation.MinSize, Ops.ClearCubeOperation.MaxSize, step: 2);
            if (cellSize > 0) PanelLayout.Note(ui, ShaperLocale.Get("panel.clearcube.metres", clearSize, clearSize * cellSize));
            if (Chip(ui, "clearcube.anchor.bottom", ShaperLocale.Get("panel.clearcube.anchor_bottom"), clearAnchor == "bottom")) { clearAnchor = "bottom"; OptionsChanged(); }
            if (Chip(ui, "clearcube.anchor.center", ShaperLocale.Get("panel.clearcube.anchor_center"), clearAnchor == "center", beside: true)) { clearAnchor = "center"; OptionsChanged(); }
            if (ui.Toggle(ShaperLocale.Get("panel.clearcube.props"), ref includeProps)) OptionsChanged();
            DrawMoreOptions(ui);
            if (Primary(ui, ShaperLocale.Get("panel.clearcube.arm"))) Arm(MakeDraft(v), v.Label, 0, close: true);
            return;
        }
        if (v.Op == "path")
        {
            PanelLayout.Note(ui, ShaperLocale.Get("panel.path.note"));
            if (Chip(ui, "path.edit_curve", ShaperLocale.Get("panel.path.edit_curve"))) Choose("area", "area.curve");
            Number(ui, ShaperLocale.Get("panel.path.depth"), ref pathDepth, Core.Ops.PathOperations.MinDepth, Core.Ops.PathOperations.MaxDepth);
            Number(ui, ShaperLocale.Get("panel.path.clear_above"), ref pathClear, 0, Core.Ops.PathOperations.MaxClearAbove);
        }
        DrawMaterialSlot(ui, k, v);
        if (v.Op == "hollow") Number(ui, ShaperLocale.Get("panel.shapes.wall_thickness"), ref thickness, 1, 32);
        DrawMoreOptions(ui);
    }

    private void DrawShapes(UiDraw ui, UiKit k)
    {
        var v = VariantOf(job)!;
        DrawVariantTiles(ui, k);
        if (ui.Toggle(ShaperLocale.Get("panel.shapes.fit_area"), ref useSelectionSize)) Choose(job!, v, close: false);
        if (useSelectionSize) { DrawContext(ui, v); PanelLayout.Note(ui, ShaperLocale.Get("panel.shapes.fit_area_note")); }
        else
        {
            radius = RadiusFor(v);
            Number(ui, ShaperLocale.Get("panel.shapes.radius"), ref radius, 1, 128);
            PanelLayout.Note(ui, ShaperLocale.Get("panel.shapes.across", 2 * radius + 1));
            if (ShapeChoices.HasHeight(v.Op, v.Value)) Number(ui, ShaperLocale.Get("panel.shapes.height"), ref height, 1, 256);
        }
        if (v.Op is "hollowsphere" or "arch" or "line") Number(ui, ShaperLocale.Get("panel.shapes.thickness"), ref thickness, 1, 32);
        if (v.Op == "wedge") DrawWedgeOptions(ui, k);
        DrawMaterialSlot(ui, k, v);
        DrawMoreOptions(ui);
        if (!useSelectionSize && Primary(ui, ShaperLocale.Get("panel.shapes.place"))) Arm(MakeDraft(v), v.Label, 0, close: true);
    }

    private void DrawGround(UiDraw ui, UiKit k)
    {
        var v = VariantOf(job)!;
        bool whole = v.Group == "area";
        if (Chip(ui, "ground.brush", ShaperLocale.Get("panel.ground.brush"), !whole)) SwitchGroup("");
        if (Chip(ui, "ground.area", ShaperLocale.Get("panel.ground.whole_area"), whole, disabled: !job!.Group("area").Any(x => ShaperJobs.Allowed(x, session.Grant)), beside: true)) SwitchGroup("area");
        DrawVariantTiles(ui, k);
        v = VariantOf(job)!;
        if (v.Group == "area")
        {
            if (v.Op == "smooth")
            {
                bool only = fragmentsOnly;
                if (ui.Toggle(FragmentRepairOption, ref only)) SetFragmentRepair(only);
                PanelLayout.Note(ui, FragmentRepairHelp);
            }
            DrawContext(ui, v);
            if (v.Op == "flatten") Number(ui, ShaperLocale.Get("panel.ground.level_row"), ref height, 1, 256);
            if (v.Op is "raise" or "lower") Number(ui, ShaperLocale.Get("panel.ground.move_cells"), ref amount, 1, 256);
            if (!FragmentRepair(v))
            {
                if (v.Op is "smooth" or "flatten") { strength = StrengthFor(v); Number(ui, ShaperLocale.Get("panel.ground.strength"), ref strength, 1, 100); }
                DrawMaterialSlot(ui, k, v);
            }
            DrawMoreOptions(ui);
            return;
        }
        if (CompactCard && Primary(ui, ShaperLocale.Get("panel.ground.start"))) StartShaping(MakeDraft(v), v.Label);
        Number(ui, ShaperLocale.Get("panel.ground.size"), ref radius, 0, Math.Max(64, radius));
        Number(ui, ShaperLocale.Get("panel.ground.strength"), ref strength, 0, 100);
        (string Id, string Label)[] edges = [("none", ShaperLocale.Get("panel.ground.edge.none")), ("linear", ShaperLocale.Get("panel.ground.edge.linear")), ("smooth", ShaperLocale.Get("panel.ground.edge.smooth"))];
        for (int i = 0; i < edges.Length; i++)
            if (Chip(ui, "edge." + edges[i].Id, edges[i].Label, brushFalloff == edges[i].Id, beside: i > 0)) { brushFalloff = edges[i].Id; OptionsChanged(); }
        DrawMaterialSlot(ui, k, v);
        DrawTerrainSampleNotice(ui, k, v);
        DrawMoreOptions(ui);
        PanelLayout.Note(ui, ShaperLocale.Get("panel.ground.help", ShaperLocale.Key("size_pair"), ShaperLocale.Key("strength_pair")));
        if (!CompactCard && Primary(ui, ShaperLocale.Get("panel.ground.start"))) StartShaping(MakeDraft(v), v.Label);
    }

    private void SwitchGroup(string group)
    {
        var list = job!.Variants.ToList();
        var first = list.FirstOrDefault(x => x.Group == group && ShaperJobs.Allowed(x, session.Grant));
        if (first is null || VariantOf(job)?.Group == group) return;
        Choose(job, first, close: false);
    }

    private void DrawCopy(UiDraw ui, UiKit k)
    {
        DrawSaveBlueprint(ui);
        var v = VariantOf(job)!;
        DrawVariantTiles(ui, k);
        DrawContext(ui, v);
        ui.SectionDivider(ShaperLocale.Get("panel.copy.heading"));
        PanelLayout.Note(ui, ShaperLocale.Get("panel.copy.turn"));
        TabCardControls.Pages(ui, k, "copy.turn.step", ["90°", "180°", "270°"], ref copyAngle);
        int dir = PanelButtonRow.Draw(ui, k,
        [
            new(ShaperLocale.Get("props.panel.ccw") + "##copy.turn.ccw"),
            new(ShaperLocale.Get("props.panel.cw") + "##copy.turn.cw")
        ]);
        if (dir >= 0)
        {
            Drop();
            RequestFromUi("rotate", new ShaperArgs().Set("degrees", Props.PropTurn.ClipboardDegrees((copyAngle + 1) * 90, dir == 1)));
        }
        if (Chip(ui, "copy.mirror", ShaperLocale.Get("panel.copy.mirror_east_west"))) { Drop(); RequestFromUi("flip", new ShaperArgs().Set("axis", "east-west")); }
        if (Chip(ui, "copy.mirror2", ShaperLocale.Get("panel.copy.mirror_north_south"), beside: true)) { Drop(); RequestFromUi("flip", new ShaperArgs().Set("axis", "north-south")); }
        if (Chip(ui, "copy.flip", ShaperLocale.Get("panel.copy.upside_down"), beside: true)) { Drop(); RequestFromUi("flip", new ShaperArgs().Set("axis", "up-down")); }
        bool changed = ui.Toggle(ShaperLocale.Get("panel.copy.merge"), ref merge) | ui.Toggle(ShaperLocale.Get("panel.copy.include_air"), ref includeAir) | ui.Toggle(ShaperLocale.Get("panel.copy.include_props"), ref includeProps);
        if (changed) OptionsChanged();
        DrawSiteControls(ui, k);
        if (v.Op == "stack") { Number(ui, ShaperLocale.Get("panel.copy.copies"), ref repeats, 1, 64); DrawDirections(ui, false); }
        if (v.Op == "move") { Number(ui, ShaperLocale.Get("panel.copy.move_cells"), ref amount, 1, 256); DrawDirections(ui, false); }
        DrawMoreOptions(ui);
        var paste = job!.Variants.First(x => x.Op == "paste");
        if (Primary(ui, ShaperLocale.Get("panel.copy.place"), !ShaperJobs.Allowed(paste, session.Grant)))
            Choose(job, paste, close: true);
    }

    private void DrawArea(UiDraw ui, UiKit k)
    {
        if (CompactCard) TabCardControls.Pages(ui, k, "area.pages", [ShaperLocale.Get("panel.area.pages.mark"), ShaperLocale.Get("panel.area.pages.resize")], ref areaPage);
        if (!CompactCard || areaPage == 0)
        {
            DrawVariantTiles(ui, k);
            var s = session.Selection;
            var area = session.Area;
            bool curve = area.Chosen == Selections.AreaForm.Curve || s.Selection?.Shape == Selections.SelectionShape.Curve;
            if (curve) DrawCurveArea(ui, k);
            else
            {
                DrawAreaGuide(ui, k, area, s);
                if (s.Selection is { } sel)
                {
                    PanelLayout.Note(ui, ShaperLocale.Get("panel.area.size", sel.Bounds.SizeX, sel.Bounds.SizeY, sel.Bounds.SizeZ, s.Cells));
                    if (cellSize > 0) PanelLayout.Note(ui, ShaperLocale.Get("panel.area.metres", sel.Bounds.SizeX * cellSize, sel.Bounds.SizeY * cellSize, sel.Bounds.SizeZ * cellSize));
                }
                DrawAreaButtons(ui, area, s.Selection is not null);
            }
        }
        if (CompactCard && areaPage == 0) return;
        if (CompactCard) DrawAreaResizeActions(ui);
        else ui.SectionDivider(ShaperLocale.Get("panel.area.resize_heading"));
        Number(ui, ShaperLocale.Get("panel.area.cells"), ref amount, 1, 256);
        DrawDirections(ui, true);
        if (direction == "all") PanelLayout.Note(ui, ShaperLocale.Get("panel.area.all_sides_note"));
        if (!CompactCard) DrawAreaResizeActions(ui);
    }

    // The Area card's step guide, kept while nothing it shows changed (the card draws every frame; the guide's words only
    // change on a click, an answer, a new binding or language).
    private IReadOnlyList<Selections.GuideStep> areaGuide = [];
    private (Selections.AreaForm Shape, ShaperSelectionState? Selection, Selections.AreaView? View, double Cell, object? Keys, long Minute) areaGuideFor;

    /// <summary>The chosen shape's steps: a gold disc with its number for the next step, a green disc with a check for a done
    /// one, a muted disc for a later one; notes under them in muted words.</summary>
    private void DrawAreaGuide(UiDraw ui, UiKit k, Selections.AreaView area, ShaperSelectionState s)
    {
        var key = (area.Chosen, s, area, cellSize, (object?)Client.ShaperShortcuts.Display, Clock() / 60_000);
        if (key != areaGuideFor) { areaGuideFor = key; areaGuide = Selections.AreaGuide.Steps(area.Chosen, s, area, cellSize); }
        if (areaGuide.Count == 0) return;
        var c = ui.Cursor;
        float x = c.ScreenX, y = c.ScreenY, disc = k.U(18), gap = k.U(8), line = k.U(4);
        float wrap = Math.Max(1, c.AvailWidth - disc - gap - k.U(2));
        foreach (var step in areaGuide)
        {
            float h = ui.MeasureText(step.Text, 0, wrap).Height, row = Math.Max(disc, h);
            float cx = x + disc / 2, cy = y + Math.Min(row, disc) / 2;
            if (step.Number > 0)
            {
                switch (step.State)
                {
                    case Selections.GuideState.Done:
                        FeelDraw.Disc(ui, cx, cy, disc / 2, FeelLook.Good);
                        FeelDraw.Check(ui, cx, cy, disc * .64f, Math.Max(1, k.U(2)), FeelLook.DarkInk);
                        break;
                    default:
                        string number = step.Number.ToString(CultureInfo.InvariantCulture);
                        bool now = step.State == Selections.GuideState.Now;
                        FeelDraw.Disc(ui, cx, cy, disc / 2, now ? FeelLook.Gold : FeelLook.Fade(FeelLook.Muted, .55f));
                        var size = ui.MeasureText(number, 0, 0);
                        ui.DrawText(UiLayer.Window, cx - size.Width / 2, cy - size.Height / 2, number, FeelLook.DarkInk, 0, 0);
                        break;
                }
            }
            var ink = step.State switch
            {
                Selections.GuideState.Now when step.Number > 0 => k.TokenColor(UiToken.Ink),
                Selections.GuideState.Done => k.TokenColor(UiToken.Sub),
                _ => FeelLook.Muted,
            };
            ui.DrawText(UiLayer.Window, x + disc + gap, y + Math.Max(0, (disc - Math.Min(h, disc)) / 2), step.Text, ink, 0, wrap);
            y += row + line;
        }
        PanelLayout.Block(ui, k, x, c.ScreenY, x + c.AvailWidth, y);
    }

    /// <summary>The card's buttons for the chosen shape: the two corners (a sphere's centre and edge) where I aim, or an
    /// outline's point, finish and remove; then Clear.</summary>
    private void DrawAreaButtons(UiDraw ui, Selections.AreaView area, bool held)
    {
        switch (area.Chosen)
        {
            case Selections.AreaForm.Outline:
                if (Chip(ui, "outline.add", ShaperLocale.Get("panel.area.point_here"))) AtAim("pos1");
                if (Chip(ui, "outline.finish", ShaperLocale.Get("panel.area.finish"), disabled: !area.Drawing, beside: true)) RequestFromUi("pos2");
                if (Chip(ui, "outline.undo", ShaperLocale.Get("panel.area.undo_point"), disabled: !area.Drawing || area.Points.Length == 0, beside: true))
                    RequestFromUi(Selections.PolygonOperation.ClientOp, new ShaperArgs().Set("#0", "undo"));
                break;
            case Selections.AreaForm.Sphere:
                if (Chip(ui, "corner1", ShaperLocale.Get("panel.area.centre_here"))) AtAim("pos1");
                if (Chip(ui, "corner2", ShaperLocale.Get("panel.area.edge_here"), beside: true)) AtAim("pos2");
                break;
            default:
                if (Chip(ui, "corner1", ShaperLocale.Get("panel.area.corner1"))) AtAim("pos1");
                if (Chip(ui, "corner2", ShaperLocale.Get("panel.area.corner2"), beside: true)) AtAim("pos2");
                break;
        }
        if (held && Chip(ui, "area.clear", ShaperLocale.Get("panel.area.clear"), beside: true)) { Drop(); RequestFromUi("sel", new ShaperArgs().Set("#0", "clear")); }
    }

    /// <summary>A "… where I aim" button: the corner, centre, edge or outline point goes on the cell under the crosshair, as a
    /// click in the world puts it, never where the player stands. With nothing aimed at it says why, as a click does (the aim's
    /// own reason, else "aim first"; Plan View's cursor waits while the card is open), and sends nothing.</summary>
    internal void AtAim(string op)
    {
        if (session.Aim is { } aim) { RequestFromUi(op, new ShaperArgs().Set("pos", aim)); return; }
        Message = PlanView.PlanViewClientFeature.For(session) is { Enabled: true } ? ShaperLocale.Get("toasts.plan_aim_card")
            : session.Target?.UnavailableReason is { Length: > 0 } why ? why : ShaperLocale.Get("toasts.aim_first");
        cardRefusal = Message; // goes when the button works
        Signals.Raise(Client.UiSignal.Refused, Clock(), Message);
    }

    private void DrawAreaResizeActions(UiDraw ui)
    {
        if (Chip(ui, "grow", ShaperLocale.Get("panel.area.grow"))) { Drop(); RequestFromUi("expand", new ShaperArgs().Set("cells", amount).Set("face", Direction(true))); }
        if (Chip(ui, "shrink", ShaperLocale.Get("panel.area.shrink"), beside: true)) { Drop(); RequestFromUi("contract", new ShaperArgs().Set("cells", amount).Set("face", Direction(true))); }
        if (Chip(ui, "shift", ShaperLocale.Get("panel.area.move"), disabled: direction == "all", beside: true)) { Drop(); RequestFromUi("shift", new ShaperArgs().Set("cells", amount).Set("face", Direction(false))); }
    }

    private void DrawHistory(UiDraw ui)
    {
        PanelLayout.Note(ui, ShaperLocale.Get("panel.history.intro"));
        if (Chip(ui, "history.undo", ShaperLocale.Get("panel.history.undo"))) Stage(new("undo", session.Temporary));
        if (Chip(ui, "history.redo", ShaperLocale.Get("panel.history.redo"), beside: true)) Stage(new("redo", session.Temporary));
        if (Chip(ui, "history.read", ShaperLocale.Get("panel.refresh"), beside: true)) AskHistory();
        var entries = History.Entries;
        if (entries.Count == 0) { PanelLayout.Note(ui, ShaperLocale.Get("panel.history.empty")); return; }
        // Every change the server keeps has its row, but only the rows in view are drawn. A row's height is measured from the
        // ones drawn last (the first frame draws two).
        var c = ui.Cursor;
        float top = c.ScreenY;
        var (first, end) = historyPitch > 0 ? PanelLayout.RowsInView(top, historyPitch, entries.Count, c.WindowY, c.WindowY + c.WindowHeight)
            : (0, Math.Min(2, entries.Count));
        float pitch = historyPitch;
        PanelHistoryEntry? jump = null;
        for (int i = first; i < end; i++)
        {
            var h = entries[i];
            float y = top + i * pitch;
            if (pitch > 0) PanelLayout.MoveTo(kit, c.ScreenX, y);
            else y = ui.Cursor.ScreenY;
            ui.ListRow("##history." + h.Id, new UiRowContent { Title = h.Name, Subtitle = ShaperLocale.Get("units.cells", h.Cells), Badge = h.Undone ? ShaperLocale.Get("panel.history.undone") : ShaperLocale.Get("panel.history.applied") });
            if (Chip(ui, "jump." + h.Id, h.Undone ? ShaperLocale.Get("panel.history.redo_to_here") : ShaperLocale.Get("panel.history.undo_to_here"))) jump = h;
            historyPitch = ui.Cursor.ScreenY - y;
        }
        if (pitch > 0) PanelLayout.Block(ui, kit, c.ScreenX, top, c.ScreenX + 1, top + entries.Count * pitch);
        if (jump is not null)
            Stage(new(jump.Undone ? "redo" : "undo", session.Temporary, Parameters: new Dictionary<string, string> { ["to"] = jump.Id.ToString(CultureInfo.InvariantCulture) }));
    }
    private float historyPitch;

    /// <summary>Props, loot chests, zones and tool tuning keep their own tab code: the card hosts it as the old window did.</summary>
    private void DrawHosted(UiDraw ui, UiKit k)
    {
        var tab = HostedTab(ShaperPanelTabs.For(session.Grant), job!.Tab);
        if (tab is null) { PanelLayout.Note(ui, ShaperJobs.Why(job!, session.Grant)); return; }
        // The card is as tall as the tab makes it, so the tab isn't told the height of now.
        var area = k.ContentArea;
        tab.Build(new(session, new PanelTabContainer(ui, k, TabCardControls.BodyRoom is { } room ? area with { Height = Math.Min(area.Height, room) } : area, Stage, Drop)));
    }

    // ---- the material flyout ----

    private void DrawFlyout(UiDraw ui)
    {
        lock (gate)
        {
            if (disposed) return;
            // Esc and B are the card's (Back closes this picker first): read here too, one press could step back twice,
            // since both windows see the same key in the same frame.
            if (!ui.HasLayout || !UiWidgets.Available) return;
            var k = flyoutKit.Begin(ui);
            PlaceFlyout(ui);
            long now = Clock();
            flyoutOpening.Drawn(now);
            var c = ui.Cursor;
            k.Text(c.ScreenX, c.ScreenY, siteSupportSlot ? ShaperLocale.Get("site.panel.support_picker_caption") : fromSlot ? ShaperLocale.Get("panel.picker.caption_change") : ShaperLocale.Get("panel.picker.caption_material"), GameTextStyle.UiCaption, Sz(k, 12));
            float pickerTitle = c.ScreenY + k.LineHeight(GameTextStyle.UiCaption, Sz(k, 12)) + k.U(1.6f);
            k.Text(c.ScreenX, pickerTitle, ShaperLocale.Get("panel.picker.title"), GameTextStyle.UiSubsection, Sz(k, 22));
            PanelLayout.Block(ui, k, c.ScreenX, c.ScreenY, c.ScreenX + c.AvailWidth, pickerTitle + k.LineHeight(GameTextStyle.UiSubsection, Sz(k, 22)));
            // as wide as the picker, or its hint runs past its end
            ui.SearchField("##shaper.material.search", ref materialSearch, ShaperLocale.Get("panel.picker.search"), new() { Width = -1 });
            ReadFooterWords(now);
            var tabs = PickerTabs();
            flyoutCategory = Math.Clamp(flyoutCategory, 0, tabs.Names.Length - 1);
            ui.TabStrip("##shaper.material.tabs", tabs.Names, ref flyoutCategory);
            var page = PickerPageNow();
            var list = page.List;
            bool showWater = page.Water, showAir = page.Air;
            int lead = (showWater ? 1 : 0) + (showAir ? 1 : 0), count = list.Count + lead;
            MaterialChoice? hovered = null;
            bool hoveredWater = false, hoveredAir = false;
            byte current = siteSupportSlot ? siteSupportMaterial : fromSlot ? (byte)(fromMaterial ?? 0) : water || air ? (byte)0 : material;
            // card-footer: the picker's bottom part (the name line and Done) is fixed under the grid, sized from its words
            // (last frame's hover names it, so it is measured before the grid is drawn); only the grid scrolls.
            var named = flyoutHovered ?? Materials.Of(current);
            string note = flyoutHoveredAir ? ShaperLocale.Get("panel.picker.air_note", AirName)
                : flyoutHoveredWater ? WaterDenied(waterFill) ?? ShaperLocale.Get("panel.picker.water_note") : named?.Name ?? (air && !fromSlot && !siteSupportSlot ? AirName : water && !fromSlot && !siteSupportSlot ? WaterName
                : siteSupportSlot ? ShaperLocale.Get("site.panel.pick_support_material")
                : fromSlot ? ShaperLocale.Get("panel.picker.pick_change") : ShaperLocale.Get("panel.picker.pick"));
            var below = ui.Cursor;
            float noteWrap = Math.Max(1, below.AvailWidth - k.U(2));
            float footHeight;
            // Echo D. Void (12-21): "when hovering over the material it doesnt show the name": each tile says its name in a tip
            // over everything (no item, so nothing moves), as the slot does, while hovered or focused (a gamepad); the same cached
            // names as the line under the grid.
            var names = PickerTileNames();
            using (ui.PushVar(UiStyleVar.ItemSpacing, k.U(CardFooterLayout.SpacingXUnits), k.U(CardFooterLayout.SpacingYUnits)))
            {
                float noteHeight = Math.Max(ui.MeasureText(note, 0, noteWrap).Height, ui.MeasureText("Ag", 0, noteWrap).Height);
                footHeight = CardFooterLayout.NoteAndButton(noteHeight, noteHeight, k.ButtonHeight(true), k.Scale);
                // the grid, a spacing, the bottom part, a spacing and the window's closing item: the window itself never scrolls
                float gridHeight = Math.Max(k.U(60), below.AvailHeight - footHeight - 2 * k.U(CardFooterLayout.SpacingYUnits));
                PanelLayout.PlainRegion(ui, "##shaper.material.grid", below.AvailWidth, gridHeight, () =>
                {
                    if (PickerMoved()) ui.ScrollHere(0);
                    var grid = ui.Cursor;
                    float gap = k.U(10), side = Math.Min(k.U(96), (grid.AvailWidth - 3 * gap) / 4);
                    if (count == 0)
                        PanelLayout.Note(ui, flyoutCategory == 0 ? ShaperLocale.Get("panel.picker.recent_empty") : Materials.Choices.Count == 0 ? ShaperLocale.Get("panel.picker.loading") : ShaperLocale.Get("panel.picker.none_found"));
                    if (showWater)
                    {
                        var tile = ShaperUiLayout.MaterialTile(grid.ScreenX, grid.ScreenY, grid.AvailWidth, k.U(1), 0);
                        float x = tile.X, y = tile.Y;
                        var (clicked, item) = FeelDraw.Slot(k, "##material.water", x, y, x + side, y + side, WaterPicture(), water,
                            disabled: WaterDenied(waterFill) is not null, now: now, enter: PickerTileEnter(0, now));
                        hoveredWater = Pointed(k, item);
                        if (hoveredWater) k.Tip(x, y - k.U(24), PickerTileTip(null, true, false, names), grid.ScreenX + grid.AvailWidth);
                        if (clicked) PickWater();                            // Shift too: water is never mixed
                    }
                    if (showAir)
                    {
                        var tile = ShaperUiLayout.MaterialTile(grid.ScreenX, grid.ScreenY, grid.AvailWidth, k.U(1), showWater ? 1 : 0);
                        float x = tile.X, y = tile.Y;
                        var t = FeelDraw.Tile(k, "##material.air", x, y, x + side, y + side, air, now: now);
                        if (AirPicture() is { } empty) PanelLayout.Picture(ui, k, empty, t.X0 + t.Width * .2f, t.Y0 + t.Height * .06f, t.Width * .6f);
                        k.Text(t.X0 + t.Width / 2, t.Y1 - k.U(6.4f) - k.LineHeight(GameTextStyle.UiControl, Sz(k, 13)), ShaperLocale.Get("panel.picker.air_tile"), GameTextStyle.UiControl, Sz(k, 13), t.Cream ? UiToken.FocusInk : null, TextAlign.Center);
                        FeelDraw.TileFront(k, t);
                        hoveredAir = Pointed(k, t.Item);
                        if (hoveredAir) k.Tip(x, y - k.U(24), PickerTileTip(null, false, true, names), grid.ScreenX + grid.AvailWidth);
                        if (t.Clicked) PickAir();
                    }
                    // Every material has its place; only the rows in view (and a little more) are drawn.
                    var rows = PanelLayout.RowsInView(grid.ScreenY, side + gap, (count + 3) / 4, grid.WindowY, grid.WindowY + grid.WindowHeight);
                    for (int at = Math.Max(lead, rows.First * 4); at < count && at < rows.End * 4; at++)
                    {
                        var choice = list[at - lead];
                        var tile = ShaperUiLayout.MaterialTile(grid.ScreenX, grid.ScreenY, grid.AvailWidth, k.U(1), at);
                        float x = tile.X, y = tile.Y;
                        var (clicked, item) = FeelDraw.Slot(k, "##material." + choice.Material, x, y, x + side, y + side, Ui.ItemImage(choice.Icon),
                            current == choice.Material || (!fromSlot && !siteSupportSlot && mix.ContainsKey(choice.Material)), now: now, enter: PickerTileEnter(at, now));
                        bool pointed = Pointed(k, item); // a gamepad's focus names the tile too
                        if (pointed) hovered = choice;
                        if (pointed) k.Tip(x, y - k.U(24), PickerTileTip(choice, false, false, names), grid.ScreenX + grid.AvailWidth);
                        if (clicked) PickMaterial(choice.Material, (ui.HeldMods & KeyMods.Shift) != 0);
                    }
                    if (count > 0)
                        PanelLayout.Block(ui, k, grid.ScreenX, grid.ScreenY, grid.ScreenX + Math.Min(grid.AvailWidth, 4 * (side + gap) - gap),
                            grid.ScreenY + (count + 3) / 4 * (side + gap) - gap);
                });
                flyoutHovered = hovered; flyoutHoveredWater = hoveredWater; flyoutHoveredAir = hoveredAir;
                bool begun = PanelLayout.BeginFixed(ui, "##shaper.material.foot", below.AvailWidth, footHeight, border: false, flat: true);
                if (begun)
                {
                    var at = ui.Cursor;
                    ui.DrawText(UiLayer.Window, at.ScreenX, at.ScreenY, note, k.TokenColor(UiToken.Ink), 0, noteWrap);
                    PanelLayout.ClaimAt(ui, k, at.ScreenX, at.ScreenY, noteWrap, noteHeight);
                    if (PanelLayout.Button(ui, k, ShaperLocale.Get("panel.picker.done") + "##flyout.done")) { flyoutOpen = false; siteSupportSlot = false; }
                }
                PanelLayout.EndFixed(ui, begun);
                // the picker slides in from the card's side
                Veil(ui, k, flyoutOpening.Progress(now, FeelLook.PickerSlideMs), fromLeft: PickerRightOfCard(ui));
                PanelLayout.End(ui);
            }
        }
    }

    // The picker's tabs (their ids and names) and the page that shows, kept while nothing they come from changed: the picker
    // draws every frame.
    private (MaterialPicker From, bool Water, int Words, string[] Ids, string[] Names)? pickerTabs;
    private (string[] Ids, string[] Names) PickerTabs()
    {
        bool withWater = !fromSlot && !siteSupportSlot; // Water fills; it is never what Replace changes
        if (pickerTabs is not { } kept || !ReferenceEquals(kept.From, Materials) || kept.Water != withWater || kept.Words != footerWords)
        {
            string[] ids = ["Recent", .. Materials.Categories, .. withWater ? [WaterTab] : Array.Empty<string>()];
            pickerTabs = kept = (Materials, withWater, footerWords, ids, ids.Select(CategoryName).ToArray());
        }
        return (kept.Ids, kept.Names);
    }

    /// <summary>What the picker's open tab shows: the materials the search finds, and the Water and Air tiles before them (Water
    /// leads All, the Water tab, and Recent while Water is picked; a search finds both by name).</summary>
    internal sealed record PickerPage(IReadOnlyList<MaterialChoice> List, bool Water, bool Air);
    private PickerPage? pickerPage;
    private (string[] Ids, int Tab, string Search, long Recent, bool Water, bool Air, bool From, bool Support) pickerPageFor;
    internal PickerPage PickerPageNow()
    {
        lock (gate)
        {
            var ids = PickerTabs().Ids;
            int tab = Math.Clamp(flyoutCategory, 0, ids.Length - 1);
            long recents = 0; // at most five bytes
            foreach (byte m in recent) recents = recents << 8 | m;
            var key = (ids, tab, materialSearch, recents, water, air, fromSlot, siteSupportSlot);
            if (pickerPage is not null && key == pickerPageFor) return pickerPage;
            pickerPageFor = key;
            string term = materialSearch.Trim();
            var special = siteSupportSlot ? [] : SpecialMaterialTiles(fromSlot, ids[tab], water, air, term);
            IReadOnlyList<MaterialChoice> list = tab == 0 ? recent.Select(Materials.Of).OfType<MaterialChoice>().Where(x => MaterialPicker.Matches(x, term)).ToArray()
                : ids[tab] == WaterTab ? [] : Materials.Find(ids[tab], materialSearch);
            return pickerPage = new(list, special.Contains(WaterTab), special.Contains(AirName));
        }
    }

    private (string Search, int Tab, bool From, bool Support) pickerShown = ("", 0, false, false);
    /// <summary>Whether the picker shows another list than when this was last asked (a new search, tab or slot): it starts at its
    /// first row then, not where the last list was scrolled to. A pick keeps its place.</summary>
    internal bool PickerMoved()
    {
        lock (gate)
        {
            var now = (materialSearch, flyoutCategory, fromSlot, siteSupportSlot);
            bool moved = now != pickerShown;
            pickerShown = now;
            return moved;
        }
    }
    /// <summary>The picker's search box and tabs, as the player uses them (the host tests).</summary>
    internal void SearchMaterials(string search) { lock (gate) materialSearch = search; }
    internal void ShowPickerTab(int tab) { lock (gate) flyoutCategory = tab; }

    /// <summary>A click on a material in the picker (Shift: <paramref name="addToMix"/>).</summary>
    internal void PickMaterial(byte value, bool addToMix)
    {
        if (siteSupportSlot) { SetSiteSupportMaterial(value); flyoutOpen = false; siteSupportSlot = false; return; }
        if (fromSlot) { SetFromMaterial(value); flyoutOpen = false; return; }
        if (addToMix && !water && !air)                                     // Water is never mixed: Shift picks plainly
        {
            if (mix.Count == 0 && material != 0) mix[material] = 1;
            mix[value] = Math.Min(100, mix.GetValueOrDefault(value) + 1);
            OptionsChanged();
            return;
        }
        SetMaterial(value);
        flyoutOpen = false;
    }

    // ---- pictures ----

    /// <summary>A line icon in one colour (PanelArt), loaded once per colour.</summary>
    private UiImage? GlyphImage(string id, byte r, byte g, byte b)
    {
        // The keys are kept: the ring and the cards ask for the same few icons every frame.
        if (!glyphKeys.TryGetValue((id, r, g, b), out var glyph))
        {
            string name = $"g:{id}:{r},{g},{b}";
            glyphKeys[(id, r, g, b)] = glyph = (name, () => ArtPng(name, () => PanelArt.Glyph(id, r, g, b)) is { } png ? Ui.LoadImage(png) : null);
        }
        return art.Get(glyph.Key, glyph.Load);
    }
    private readonly Dictionary<(string Id, byte R, byte G, byte B), (string Key, Func<UiImage?> Load)> glyphKeys = [];

    /// <summary>A variant's picture: the shape's own model, the fill operation's voxel picture, or its line icon.</summary>
    private (UiImage? Image, bool Glyph) VariantPicture(JobVariant v, byte r, byte g, byte b)
    {
        if (v.Icon.StartsWith("shape.", StringComparison.Ordinal))
        {
            string kind = v.Icon["shape.".Length..];
            if (!shapeIndex.TryGetValue(kind, out int i)) shapeIndex[kind] = i = ShapeChoices.All.ToList().FindIndex(s => (s.Masonry?.ToString() ?? s.Id) == kind);
            if (i >= 0)
            {
                if (!shapePng.TryGetValue(i, out var png)) shapePng[i] = png = ShapeThumbnail(ShapeChoices.All[i]);
                return (Picture("shape." + i, png), false);
            }
        }
        if (v.Icon.StartsWith("op.", StringComparison.Ordinal) && FillOps.Contains(v.Op))
            return (Picture("op." + v.Op, ArtPng("op." + v.Op, () => PanelArt.OpPicture(v.Op))), false);
        string glyph = PanelArt.HasGlyph(v.Icon) ? v.Icon : ShaperJobs.Ring.FirstOrDefault(j => j.Variants.Contains(v))?.Icon ?? "more";
        return (GlyphImage(glyph, r, g, b), true);
    }

    private readonly Dictionary<string, int> shapeIndex = []; // a shape's picture, by its icon's name

    private byte[]? ArtPng(string key, Func<byte[]> make)
    {
        if (artPng.TryGetValue(key, out var png)) return png;
        try { png = make(); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException) { png = null; }
        if (artPng.Count > 256) artPng.Clear();
        return artPng[key] = png is not null && SafePicture(png) ? png : null;
    }

    private void DisposeArt() { art.Dispose(); artPng.Clear(); }

    // ---- keys the card can't see itself ----

    /// <summary>Number keys 1–8 (UiKey has no digits), G and Tab while a Kiln window has the input. Runs on the
    /// game's window thread: it only queues work for the client tick.</summary>
    private void ListenForKeys()
    {
        try { keys = KeyInput.Listen(OnPanelKey, KeyListenFlags.Mouse | KeyListenFlags.Pad); }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or DllNotFoundException or EntryPointNotFoundException) { keys = null; }
    }

    internal string AreaContextLine(JobVariant v, PanelEnterLine line, string state) =>
        (KindOf(v) == JobKind.Area && !Shortcuts["confirm"].IsNone ? Shortcuts.Label("confirm") + " · " : "") + line.Text + state;

    /// <summary>Whether Kiln's own menu is open over the card (tests override).</summary>
    internal Func<bool> MenuOpen { get; init; } = () => Ui.MenuOpen;

    private Client.ShortcutMap Shortcuts => (session as Client.ShaperClient)?.Shortcuts.Current ?? Client.ShortcutMap.Default;

    // Not a shortcut's id: the mouse's Back button doing Back by default (OnPanelKey).
    private const string MouseBackAction = "mouse4.back";

    private bool OnPanelKey(KeyPress k)
    {
        var map = Shortcuts;
        // An owned release goes to the session. Keep a captured release even if a text box just gained focus.
        if (!k.Down && map["tools"].VirtualKey != 0 && k.Code == map["tools"].VirtualKey && k.Ended == KeyOwnEnd.None)
            incoming.Enqueue(TabUp);
        if (!k.Down || k.Repeat || k.TextInput || !k.Captured || k.IsPointer || MenuOpen()) return false;
        var action = map.PanelKey(k.Chord);
        // On a controller only the cards' own buttons: the rest is Kiln's navigation in the card.
        if (k.IsPad && action?.StartsWith("card", StringComparison.Ordinal) != true) return false;
        // The bare wheel over the open ring (not bound to a panel key): the highlight steps along the pointed section's band,
        // down clockwise, up back; a click or Tab's release uses it (opens a group, goes back, picks a tool).
        if (action is null && k.Mods == KeyMods.None && k.Code is 0x100 or 0x101)
        {
            int steps = k.Code == 0x101 ? 1 : -1;
            incoming.Enqueue(() => { if (State.Open && PickerOpen && !MenuOpen()) StepBand(steps); });
            return false;
        }
        // The mouse's Back button (Mouse4), as in Kiln's own menus: one layer back per press, as Esc (an open group, the ring,
        // the picker, ...). Only while "back" keeps Esc (a rebound "back" is the player's one Back key, as for Esc) and plain
        // Mouse4 is none of Shaper's own keys; a "back" rebound to Mouse4 comes as "back" below, so one press is one step.
        if (action is null && k.Code == Client.ShaperInput.MouseBack && k.Mods == KeyMods.None && !map.Changed("back") && !map.Binds(k.Chord))
            action = MouseBackAction;
        if (action is null) return false;
        incoming.Enqueue(() =>
        {
            if (MenuOpen() || UiWidgets.Input.TextActive) return;
            // side-panel: with the panel in use (its key) and no card, Back gives the world back and G opens the tool's card,
            // as they do from a card (the panel's window has the keys, so Shaper mode's own input doesn't see them).
            if (!State.Open)
            {
                if (action is MouseBackAction || action == "back" && map.Changed("back")) SideBack();
                else if (action == "settings" && sideFocus) OpenToolSettings();
                return;
            }
            switch (action)
            {
                case "tools":
                    TabDown();
                    if (k.Code is >= 0x100 and <= 0x103) TabUp();
                    break;
                case "settings": OpenToolSettings(); break;
                // With their original keys these are taken by the card's own UiDraw keyboard navigation.
                case "back" when map.Changed("back"): Back(); break;
                case MouseBackAction: Back(); break;
                case "confirm" when map.Changed("confirm") && !PickerOpen: Apply(); break;
                default:
                    if (action.StartsWith("card", StringComparison.Ordinal)) JumpTo(action[^1] - '0');
                    break;
            }
        });
        return false;
    }
}

/// <summary>A tab that isn't built in this build: the card says so instead of hiding the job.</summary>
public abstract class EmptyPanelSlot(ShaperTabs tab, string titleKey) : IShaperPanelTab
{
    public ShaperTabs Tab => tab;
    public string Title => ShaperLocale.Get(titleKey); // text-keys: panel.slots.*
    public int Order => ShaperPanelTabs.Order(tab);
    public void Build(ShaperPanelContext context) { if (context.Container is PanelTabContainer c) PanelLayout.Note(c.Draw, ShaperLocale.Get("panel.slots.not_ready")); }
}
public sealed class PropsPanelSlot() : EmptyPanelSlot(ShaperTabs.Props, "panel.slots.props");
public sealed class ChestsPanelSlot() : EmptyPanelSlot(ShaperTabs.Chests, "panel.slots.chests");
public sealed class ZonesPanelSlot() : EmptyPanelSlot(ShaperTabs.Zones, "panel.slots.zones");
public sealed class TuningPanelSlot() : EmptyPanelSlot(ShaperTabs.Tuning, "panel.slots.tuning");
