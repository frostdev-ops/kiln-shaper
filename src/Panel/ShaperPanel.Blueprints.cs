using Kiln;
using KilnShaper.Core.Schematics;
using KilnShaper.Protocol;
using KilnShaper.Share;

namespace KilnShaper.Panel;

/// <summary>Blueprints (the old Schematics tab): one 900-wide card with All · Mine · This server · Gallery and one search
/// (owner pick 12-04). Mine is this PC's library plus your copies on the server; This server is the server library (M10b,
/// share.library list); Gallery is the online gallery (M9) through the share bridge's one client. Place it loads the
/// blueprint into your clipboard on the server, then arms Paste.</summary>
public sealed partial class ShaperPanel
{
    private const int ServerRowsMax = 96, GalleryPicturesMax = 64;
    private const long GallerySearchPauseMs = 400;
    private readonly BlueprintBrowser blueprints = new();
    private readonly CancellationTokenSource blueprintLife = new();
    private readonly List<BlueprintServerRow> libraryRows = [], copyRows = [];
    private readonly Dictionary<string, byte[]> galleryPng = [];
    private uint libraryListId, copyListId, blueprintLoadId;
    private int libraryListOffset, copyListOffset, galleryGeneration;
    private string blueprintSearch = "", shareCodeText = "", blueprintStatus = "";
    private long gallerySearchAt = -1;
    private bool galleryLoading, galleryTools;
    private (BlueprintAction Action, string Key)? blueprintConfirm;
    private enum PlaceStep { None, Importing, Loading }
    private PlaceStep placeStep;
    private string? placeCode, placeName;
    private int placeLoadsBefore;
    private Task? placeTask, refreshAfter;

    public BlueprintBrowser Blueprints => blueprints;

    private void RefreshBlueprints()
    {
        if (started && Environment.CurrentManagedThreadId != clientThread) { incoming.Enqueue(RefreshBlueprints); return; }
        if (library is { } lib) incoming.Enqueue(() => { lib.Rescan(); RefreshLocal(); });
        RefreshLocal();
        RefreshServerBlueprints();
        RefreshGallery();
    }

    private void RefreshLocal() => blueprints.SetLocal(library?.Search(maxCells: session.Grant.MaxCells) ?? []);

    private void RefreshServerBlueprints()
    {
        if (!session.Connected) return;
        ResetBlueprintPictures();
        libraryRows.Clear(); copyRows.Clear(); libraryListOffset = copyListOffset = 0;
        libraryListId = session.Send("share.library", new ShaperArgs().Set("action", "list").Set("offset", 0));
        copyListId = session.Send("share.transfer", new ShaperArgs().Set("action", "pull").Set("phase", "list").Set("offset", 0));
    }

    /// <summary>The gallery's first page for the search, off the client thread; the newest search wins.</summary>
    private void RefreshGallery()
    {
        gallerySearchAt = -1;
        if ((ShaperSchematicActions.Current as SharePanelActions)?.GalleryClient is not { } client) { blueprints.SetGallery([]); return; }
        int generation = ++galleryGeneration;
        string search = blueprints.Search;
        var cancel = blueprintLife.Token;
        var have = galleryPng.Keys.ToHashSet(StringComparer.Ordinal); // pictures already here are not fetched again
        galleryLoading = true;
        _ = Task.Run(async () =>
        {
            ShareGalleryPage page;
            try { page = await client.BrowseAsync(search, null, 0, cancel).ConfigureAwait(false); }
            catch (Exception e) when (e is OperationCanceledException or HttpRequestException or ShareGalleryException or InvalidDataException or IOException or System.Text.Json.JsonException)
            {
                incoming.Enqueue(() =>
                {
                    if (generation != galleryGeneration) return;
                    galleryLoading = false;
                    if (e is not OperationCanceledException) blueprintStatus = ShaperLocale.Get("panel.blueprints.crucible_unreachable");
                });
                return;
            }
            var items = page.Items.Take(24).ToArray();
            incoming.Enqueue(() => { if (generation == galleryGeneration) { galleryLoading = false; blueprints.SetGallery(items); } });
            foreach (var entry in items.Where(e => !have.Contains(e.Code)))
            {
                if (cancel.IsCancellationRequested || Volatile.Read(ref galleryGeneration) != generation) return;
                try
                {
                    byte[] png = await client.ThumbnailAsync(entry.Code, cancel).ConfigureAwait(false);
                    if (SafePicture(png)) incoming.Enqueue(() => { if (galleryPng.Count >= GalleryPicturesMax) galleryPng.Clear(); galleryPng[entry.Code] = png; });
                }
                catch (Exception e) when (e is OperationCanceledException or HttpRequestException or ShareGalleryException or InvalidDataException or IOException) { }
            }
        }, CancellationToken.None);
    }

    /// <summary>Every client tick: the gallery search after a pause, and the Place it steps (import → load → paste).</summary>
    private void TickBlueprints()
    {
        TickBlueprintPictures();
        if (gallerySearchAt >= 0 && Clock() - gallerySearchAt >= GallerySearchPauseMs) RefreshGallery();
        if (refreshAfter is { IsCompleted: true })
        { refreshAfter = null; library?.Rescan(); RefreshLocal(); RefreshServerBlueprints(); }
        if (placeStep == PlaceStep.None || placeTask is not { IsCompleted: true }) return;
        var actions = ShaperSchematicActions.Current;
        if (placeStep == PlaceStep.Importing)
        {
            library?.Rescan(true);
            RefreshLocal();
            var saved = library?.Entries.FirstOrDefault(e => string.Equals(Path.GetFileNameWithoutExtension(e.Path), placeCode, StringComparison.OrdinalIgnoreCase));
            if (saved is null || actions is null) { placeStep = PlaceStep.None; blueprintStatus = actions?.Status ?? ShaperLocale.Get("panel.blueprints.not_saved"); return; }
            placeLoadsBefore = (actions as SharePanelActions)?.LoadsDone ?? 0;
            actions.Load(saved);
            placeTask = (actions as SharePanelActions)?.Completion ?? Task.CompletedTask;
            placeStep = PlaceStep.Loading;
            return;
        }
        placeStep = PlaceStep.None;
        if (LoadedForPlace(actions, placeLoadsBefore)) ArmPlace(placeName ?? ShaperLocale.Get("panel.blueprints.unnamed"));
        else blueprintStatus = actions?.Status ?? "";
    }

    /// <summary>True when the share bridge's load finished and the blueprint is in your clipboard on the server.</summary>
    internal static bool LoadedForPlace(ISchematicPanelActions? actions, int loadsBefore) =>
        actions is not SharePanelActions share || share.LoadsDone > loadsBefore;

    /// <summary>The blueprint is in your clipboard on the server: arm Paste so it follows the crosshair.</summary>
    private void ArmPlace(string name)
    {
        var paste = ShaperJobs.ById("copy")!.Variants.First(v => v.Op == "paste");
        if (Arm(MakeDraft(paste), ShaperLocale.Get("panel.blueprints.place_tool", name), 0, close: true)) Message = ShaperLocale.Get("panel.blueprints.place_how", name, ShaperLocale.Key("confirm"));
    }

    private bool ReadBlueprintResult(ShaperResult r)
    {
        if (ReadBlueprintPicture(r)) return true;
        if (r.Id == blueprintLoadId && blueprintLoadId != 0)
        {
            blueprintLoadId = 0;
            if (r.Ok) ArmPlace(placeName ?? ShaperLocale.Get("panel.blueprints.unnamed")); else blueprintStatus = r.Text;
            return true;
        }
        bool fromLibrary = r.Id == libraryListId && libraryListId != 0, fromCopies = r.Id == copyListId && copyListId != 0;
        if (!fromLibrary && !fromCopies) return false;
        if (fromLibrary) libraryListId = 0; else copyListId = 0;
        if (!r.Ok) return true;
        var rows = fromLibrary ? libraryRows : copyRows;
        int count = Math.Clamp(r.Data.GetInt("count"), 0, 12);
        for (int i = 0; i < count && rows.Count < ServerRowsMax; i++)
        {
            string name = r.Data.GetString($"row.{i}.name");
            if (name.Length == 0 || rows.Any(x => x.Name == name)) continue;
            rows.Add(new(name, r.Data.GetString($"row.{i}.author"), r.Data.GetLong($"row.{i}.bytes"), r.Data.GetLong($"row.{i}.saved")));
        }
        blueprints.SetServer(fromLibrary, rows);
        int next = (fromLibrary ? libraryListOffset : copyListOffset) + count, total = r.Data.GetInt("total");
        if (count > 0 && next < total && rows.Count < ServerRowsMax)
        {
            if (fromLibrary)
            { libraryListOffset = next; libraryListId = session.Send("share.library", new ShaperArgs().Set("action", "list").Set("offset", next)); }
            else
            { copyListOffset = next; copyListId = session.Send("share.transfer", new ShaperArgs().Set("action", "pull").Set("phase", "list").Set("offset", next)); }
        }
        return true;
    }

    /// <summary>A refused list (the server library may be closed to this group) leaves that source empty, silently.</summary>
    private bool ReadBlueprintRefusal(ShaperRefusal r)
    {
        if (ReadBlueprintPictureRefusal(r)) return true;
        if (r.Id == blueprintLoadId && blueprintLoadId != 0) { blueprintLoadId = 0; blueprintStatus = r.Text; return true; }
        if (r.Id == libraryListId && libraryListId != 0) { libraryListId = 0; return true; }
        if (r.Id == copyListId && copyListId != 0) { copyListId = 0; return true; }
        return false;
    }

    private void ResetBlueprints()
    {
        ResetBlueprintPictures();
        libraryListId = copyListId = blueprintLoadId = 0;
        libraryRows.Clear(); copyRows.Clear(); galleryPng.Clear();
        blueprints.SetServer(true, []); blueprints.SetServer(false, []); blueprints.SetGallery([]);
        galleryGeneration++; galleryLoading = false; gallerySearchAt = -1;
        placeStep = PlaceStep.None; placeTask = refreshAfter = null; blueprintConfirm = null;
    }

    // ---- the card ----

    private readonly KilnShaper.Client.UiTween blueprintSelection = new(1);
    private string? blueprintSelectionKey;

    private int compactBlueprintPage;
    private void DrawCompactBlueprints(UiDraw ui, UiKit k)
    {
        TabCardControls.Pages(ui, k, "blueprints.pages", [ShaperLocale.Get("panel.blueprints.pages.browse"), ShaperLocale.Get("panel.blueprints.pages.find"), ShaperLocale.Get("panel.blueprints.pages.save")], ref compactBlueprintPage);
        if (compactBlueprintPage == 2) { DrawSaveBlueprint(ui); return; }
        DrawBlueprints(ui, k, compact: true, find: compactBlueprintPage == 1);
    }

    private void DrawBlueprints(UiDraw ui, UiKit k, bool compact = false, bool find = false)
    {
        var actions = ShaperSchematicActions.Current;
        BlueprintTab[] order = [BlueprintTab.All, BlueprintTab.Mine, BlueprintTab.ThisServer, BlueprintTab.Gallery];
        string[] names = [ShaperLocale.Get("panel.blueprints.tabs.all"), ShaperLocale.Get("panel.blueprints.tabs.mine"), ShaperLocale.Get("panel.blueprints.tabs.server"), ShaperLocale.Get("panel.blueprints.tabs.crucible")];
        var labels = order.Select((t, i) => ShaperLocale.Get("panel.blueprints.tab_count", names[i], blueprints.Count(t))).ToArray();
        int tab = Array.IndexOf(order, blueprints.Tab);
        bool changedTab;
        if (compact && !find)
        {
            ui.NextItemWidth(Math.Min(k.U(230), ui.Cursor.AvailWidth / 2));
            changedTab = ui.Combo("##blueprints.tabs", ref tab, labels);
        }
        else changedTab = ui.TabStrip("##blueprints.tabs", labels, ref tab);
        if (changedTab)
        { blueprints.Tab = order[Math.Clamp(tab, 0, 3)]; blueprints.Page = 0; blueprintConfirm = null; }
        if ((!compact || find) && ui.SearchField("##blueprints.search", ref blueprintSearch, ShaperLocale.Get("panel.blueprints.search")) && blueprints.SetSearch(blueprintSearch))
        { blueprints.SetGallery([]); gallerySearchAt = Clock(); blueprintConfirm = null; }

        // Code import is not the selected blueprint's Save action. No tempting disabled button for an empty code.
        if (!compact || find)
        {
            float codeWidth = Math.Min(330, Math.Max(100, ui.Cursor.AvailWidth / k.Scale - 220));
            ui.TextBox("##blueprints.code", ref shareCodeText, ShaperLocale.Get("panel.blueprints.code_hint"), 32, new() { Width = codeWidth });
            bool valid = ShareGalleryClient.TryCode(shareCodeText, out var canonical);
            if (valid && actions?.Available == true)
            {
                if (Chip(ui, "blueprints.code.add", ShaperLocale.Get("panel.blueprints.code_add"), beside: true))
                { actions.ImportCode(canonical!); refreshAfter = (actions as SharePanelActions)?.Completion; }
            }
            else if (shareCodeText.Length > 0)
                PanelLayout.Note(ui, actions?.Available != true ? ShaperLocale.Get("panel.blueprints.code_not_ready") : ShaperLocale.Get("panel.blueprints.code_bad"));

            if (compact) { PanelLayout.Note(ui, blueprintStatus); return; }
        }

        bool previous = blueprints.Page > 0;
        if (previous && Chip(ui, "blueprints.previous", ShaperLocale.Get("panel.blueprints.previous"), beside: compact)) blueprints.Page--;
        bool next = blueprints.Page < blueprints.PageCount - 1;
        if (next && Chip(ui, "blueprints.next", ShaperLocale.Get("panel.blueprints.next"), beside: compact || previous)) blueprints.Page++;
        if (Chip(ui, "blueprints.refresh", ShaperLocale.Get("panel.refresh"), beside: compact || previous || next)) RefreshBlueprints();
        if (blueprints.Tab == BlueprintTab.Gallery && actions?.Available == true &&
            Chip(ui, "blueprints.uploads", galleryTools ? ShaperLocale.Get("panel.blueprints.back_to_cards") : ShaperLocale.Get("panel.blueprints.shares"), beside: true)) galleryTools = !galleryTools;
        if (!compact) PanelLayout.Note(ui, ShaperLocale.Get("panel.blueprints.page", blueprints.Page + 1, blueprints.PageCount));

        var c = ui.Cursor;
        var layout = new BlueprintCardLayout(new(c.ScreenX, c.ScreenY, c.AvailWidth, Math.Max(1, c.AvailHeight)), k.Scale);
        if (blueprints.Tab == BlueprintTab.Gallery && galleryTools && actions?.Available == true)
        {
            // The legacy sharing view has its own selection and actions. Give it the whole width, not a second browser
            // squeezed beside an unrelated selection in the detail pane.
            PanelLayout.Region(ui, k, "##blueprints.sharing", c.AvailWidth, layout.Browser.Height,
                () => actions.DrawGallery(new PanelTabContainer(ui, k, k.ContentArea, Stage, Drop)));
        }
        else
        {
            PanelLayout.Region(ui, k, "##blueprints.grid", layout.Browser.Width, layout.Browser.Height, () => DrawBlueprintGrid(ui, k));
            ui.SameLine(0, k.U(10));
            PanelLayout.Region(ui, k, "##blueprints.detail", layout.Detail.Width, layout.Detail.Height, () => DrawBlueprintDetail(ui, k, actions));
        }
        // Both operation messages get a bounded, full-width status band of their own, away from the code field and from
        // the outer card's Message/footer. Claim the band with an item even when the text is empty.
        string status = string.Join(" · ", new[] { blueprintStatus, actions?.Status }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct());
        k.Paragraph(layout.Status.X, layout.Status.Y, layout.Status.Width, status, GameTextStyle.UiSecondary, 13, UiToken.Sub, maxLines: 2);
        PanelLayout.Block(ui, k, layout.Status.X, layout.Status.Y, layout.Status.Right, layout.Status.Bottom);
    }

    private void DrawBlueprintGrid(UiDraw ui, UiKit k)
    {
        var items = blueprints.PageItems;
        var c = ui.Cursor;
        var area = new ShaperRect(c.ScreenX, c.ScreenY, c.AvailWidth, Math.Max(1, c.AvailHeight));
        if (items.Count == 0)
        {
            PanelLayout.Note(ui, blueprints.Tab == BlueprintTab.Gallery && galleryLoading ? ShaperLocale.Get("panel.blueprints.looking")
                : blueprints.Search.Length > 0 ? ShaperLocale.Get("panel.blueprints.no_match")
                : blueprints.Tab == BlueprintTab.ThisServer ? ShaperLocale.Get("panel.blueprints.server_empty")
                : blueprints.Tab == BlueprintTab.Gallery ? ShaperLocale.Get("panel.blueprints.crucible_empty")
                : ShaperLocale.Get("panel.blueprints.empty"));
            return;
        }
        var grid = new BlueprintGridLayout(area, k.Scale, items.Count);
        string? selected = blueprints.Selected?.Key;
        long now = Clock();
        if (selected != blueprintSelectionKey)
        { blueprintSelectionKey = selected; blueprintSelection.Snap(0); blueprintSelection.To(1, now, KilnShaper.Client.ShaperUiMotion.OpenMs); }
        for (int i = 0; i < items.Count; i++)
        {
            var card = items[i]; var b = grid.Tile(i);
            var (clicked, item) = k.Hit("##blueprint." + card.Key, b.X, b.Y, b.Right, b.Bottom);
            bool cream = k.Tile(b.X, b.Y, b.Right, b.Bottom, card.Key == selected, item);
            float unit = Math.Min(k.Scale, b.Height / 72), textScale = unit / k.Scale;
            var artArea = new ShaperRect(b.X + 8 * unit, b.Y + 6 * unit, b.Width - 16 * unit, Math.Max(0, b.Height - 64 * unit));
            DrawBlueprintPicture(ui, k, card, artArea, placeholderNote: false);
            var ink = cream ? UiToken.FocusInk : UiToken.Ink;
            k.Text(b.X + 8 * unit, b.Bottom - 54 * unit, k.Fit(card.Name, GameTextStyle.UiControl, 15 * textScale, b.Width - 16 * unit), GameTextStyle.UiControl, 15 * textScale, ink);
            k.Text(b.X + 8 * unit, b.Bottom - 34 * unit, k.Fit(card.Badge.ToUpperInvariant(), GameTextStyle.UiCaption, 10 * textScale, b.Width - 16 * unit), GameTextStyle.UiCaption, 10 * textScale, cream ? UiToken.FocusSub : UiToken.Sub);
            k.Text(b.X + 8 * unit, b.Bottom - 18 * unit, k.Fit(card.Size, GameTextStyle.UiSecondary, 12 * textScale, b.Width - 16 * unit), GameTextStyle.UiSecondary, 12 * textScale, ink);
            if (card.Key == selected)
                ui.DrawRect(b.X, b.Y, b.Right, b.Bottom, k.TokenColor(UiToken.Gold, blueprintSelection.At(now)), k.U(1));
            if (clicked) { blueprints.Select(card.Key); blueprintConfirm = null; }
        }
        PanelLayout.Block(ui, k, area.X, area.Y, area.Right, area.Bottom);
    }

    private void DrawBlueprintDetail(UiDraw ui, UiKit k, ISchematicPanelActions? actions)
    {
        if (blueprints.Selected is not { } card)
        {
            ui.TextWrapped(ShaperLocale.Get("panel.blueprints.pick"));
            return;
        }
        var c = ui.Cursor;
        var list = BlueprintBrowser.Actions(card, session.Grant);
        var layout = new BlueprintDetailLayout(new(c.ScreenX, c.ScreenY, c.AvailWidth, Math.Max(1, c.AvailHeight)), k.Scale, list.Count);
        float sizeScale = layout.Unit / k.Scale;
        k.Text(layout.Name.X, layout.Name.Y, k.Fit(card.Name, GameTextStyle.UiSubsection, 20 * sizeScale, layout.Name.Width), GameTextStyle.UiSubsection, 20 * sizeScale);
        for (int i = 0; i < list.Count; i++)
        {
            var action = list[i]; var b = layout.Action(i);
            string? why = BlueprintActionUnavailable(action, card, actions);
            var (clicked, item) = k.Hit("##blueprint.action." + i, b.X, b.Y, b.Right, b.Bottom);
            bool cream = k.Tile(b.X, b.Y, b.Right, b.Bottom, i == 0 && why is null, item);
            string label = why is null ? BlueprintBrowser.Label(action) : ShaperLocale.Get("panel.blueprints.unavailable", BlueprintBrowser.Label(action));
            var ink = cream ? UiToken.FocusInk : why is not null ? UiToken.Muted : action == BlueprintAction.Remove ? UiToken.Bad : UiToken.Ink;
            k.Text(b.X + 10 * layout.Unit, b.Y + 7 * layout.Unit, k.Fit(label, GameTextStyle.UiControl, 15 * sizeScale, b.Width - 20 * layout.Unit), GameTextStyle.UiControl, 15 * sizeScale, ink);
            if (item.Hovered || item.Focused) k.Tip(b.X, b.Bottom + k.U(2), why ?? BlueprintBrowser.Label(action), layout.Area.Right);
            if (clicked && why is null) RunBlueprintAction(action, card, actions);
        }
        string meta = card.Author.Length > 0 ? ShaperLocale.Get("panel.blueprints.by", card.Badge, card.Author) : card.Badge;
        k.Text(layout.Metadata.X, layout.Metadata.Y, k.Fit(meta, GameTextStyle.UiSecondary, 12 * sizeScale, layout.Metadata.Width), GameTextStyle.UiSecondary, 12 * sizeScale, UiToken.Sub);
        k.Text(layout.Metadata.X, layout.Metadata.Y + 16 * layout.Unit, k.Fit(string.Join(" · ", new[] { card.Size, card.Props }.Concat(card.Tags).Where(x => x.Length > 0)), GameTextStyle.UiSecondary, 12 * sizeScale, layout.Metadata.Width), GameTextStyle.UiSecondary, 12 * sizeScale);
        if (blueprintConfirm is { } ask && ask.Key == card.Key)
        {
            // Confirmation can scroll in the picture's slot; it never moves or covers the action toolbar.
            PanelLayout.For(ui, k).MoveTo(layout.Picture.X, layout.Picture.Y);
            PanelLayout.Region(ui, k, "##blueprint.confirmation", layout.Picture.Width, Math.Max(1, layout.Picture.Height), () =>
            {
                PanelLayout.Note(ui, ask.Action == BlueprintAction.Remove
                    ? ShaperLocale.Get("panel.blueprints.confirm_remove", card.Name)
                    : ShaperLocale.Get("panel.blueprints.confirm_add", card.Name));
                if (Chip(ui, "blueprint.confirm", ShaperLocale.Get("panel.blueprints.yes")))
                {
                    (actions as SharePanelActions)?.ChangeServerLibrary(ask.Action == BlueprintAction.Remove ? "delete" : "save", card.ServerName!, confirm: true);
                    refreshAfter = (actions as SharePanelActions)?.Completion; blueprintConfirm = null;
                }
                if (Chip(ui, "blueprint.keep", ShaperLocale.Get("panel.blueprints.no"), beside: true)) blueprintConfirm = null;
            });
        }
        else DrawBlueprintPicture(ui, k, card, layout.Picture, placeholderNote: true);
        PanelLayout.Block(ui, k, layout.Area.X, layout.Area.Y, layout.Area.Right, layout.Area.Bottom);
    }

    private string? BlueprintActionUnavailable(BlueprintAction action, BlueprintCard card, ISchematicPanelActions? actions) => action switch
    {
        BlueprintAction.Place when placeStep != PlaceStep.None || blueprintLoadId != 0 => ShaperLocale.Get("panel.blueprints.why.loading"),
        BlueprintAction.Place when card.Source is BlueprintSource.ThisPc or BlueprintSource.Gallery && !session.Grant.Import => ShaperLocale.Get("panel.blueprints.why.no_import"),
        BlueprintAction.Place when card.Source is BlueprintSource.ServerCopy or BlueprintSource.ServerLibrary => null,
        BlueprintAction.CopyCode => card.Code is null ? ShaperLocale.Get("panel.blueprints.why.no_code") : null,
        BlueprintAction.DataPack when SchematicExportRequested is not null => null,
        BlueprintAction.AddToServerLibrary or BlueprintAction.Remove when actions is not SharePanelActions => ShaperLocale.Get("panel.blueprints.why.library_not_ready"),
        _ => actions?.Available == true ? null : ShaperLocale.Get("panel.blueprints.why.not_ready"),
    };

    private void DrawBlueprintPicture(UiDraw ui, UiKit k, BlueprintCard card, ShaperRect area, bool placeholderNote)
    {
        if (area.Width < 1 || area.Height < 1) return;
        if (BlueprintPicture(card) is { } image)
        {
            var b = BlueprintCardLayout.FitPicture(area, image.Width, image.Height, k.Scale);
            PanelLayout.For(ui, k).MoveTo(b.X, b.Y); ui.Image(image, b.Width, b.Height);
        }
        else
        {
            float side = Math.Min(32, Math.Min(area.Width, area.Height));
            var b = new ShaperRect(area.X + (area.Width - side) / 2, area.Y, side, side);
            if (GlyphImage("blueprints", 255, 251, 236) is { } glyph)
            { b = BlueprintCardLayout.FitPicture(b, glyph.Width, glyph.Height, k.Scale); PanelLayout.For(ui, k).MoveTo(b.X, b.Y); ui.Image(glyph, b.Width, b.Height); }
            if (placeholderNote && area.Height >= side + k.U(40))
                k.Paragraph(area.X, b.Bottom + k.U(6), area.Width, ShaperLocale.Get("panel.blueprints.no_picture"), GameTextStyle.UiSecondary, 12, UiToken.Sub, maxLines: 2);
        }
    }

    private void RunBlueprintAction(BlueprintAction action, BlueprintCard card, ISchematicPanelActions? actions)
    {
        blueprintStatus = "";
        var share = actions as SharePanelActions;
        switch (action)
        {
            case BlueprintAction.Place:
                placeName = card.Name;
                placeLoadsBefore = share?.LoadsDone ?? 0;
                if (card.Source == BlueprintSource.ThisPc && card.Local is { } local && actions is not null)
                { actions.Load(local); placeTask = share?.Completion ?? Task.CompletedTask; placeStep = PlaceStep.Loading; }
                else if (card.Source == BlueprintSource.Gallery && card.Code is { } code && actions is not null)
                { actions.ImportCode(code); placeCode = code; placeTask = share?.Completion ?? Task.CompletedTask; placeStep = PlaceStep.Importing; }
                else if (card.ServerName is { } name)
                    blueprintLoadId = session.Send("schem", new ShaperArgs().Set("action", "load").Set("name", name).Set("#0", "load").Set("#1", name));
                break;
            case BlueprintAction.Share when card.Local is { } mine: actions?.Share(mine); break;
            case BlueprintAction.DataPack when card.Local is { } packed:
                if (actions?.Available == true) actions.Export(packed); else SchematicExportRequested?.Invoke(packed);
                break;
            case BlueprintAction.SaveToPc:
                if (card.Code is { } galleryCode) actions?.ImportCode(galleryCode);
                else if (card.ServerName is { } serverName) share?.Pull(serverName, card.Source == BlueprintSource.ServerLibrary);
                refreshAfter = share?.Completion;
                break;
            case BlueprintAction.AddToServerLibrary or BlueprintAction.Remove when card.ServerName is not null:
                blueprintConfirm = (action, card.Key);
                break;
            case BlueprintAction.CopyCode when card.Code is { } copied:
                _ = Kiln.Client.CopyToClipboard(copied);
                blueprintStatus = ShaperLocale.Get("panel.blueprints.copied", copied);
                break;
        }
    }

    private UiImage? BlueprintPicture(BlueprintCard card) => card switch
    {
        { Local: { } e } => Picture("pc:" + e.Path + e.ModifiedUtc.Ticks, e.ThumbnailPng),
        { Code: { } code } when galleryPng.TryGetValue(code, out var png) => Picture("code:" + code, png),
        { ThumbnailPng: { } png } => Picture("server:" + card.Key + ":" + card.PictureKey, png),
        _ => null,
    };
}
