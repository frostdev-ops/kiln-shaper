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
                    if (e is not OperationCanceledException) blueprintStatus = "The gallery couldn't be reached. Try again in a moment.";
                });
                return;
            }
            var items = page.Items.Take(24).ToArray();
            incoming.Enqueue(() => { if (generation == galleryGeneration) { galleryLoading = false; blueprints.SetGallery(items); } });
            foreach (var entry in items.Take(12).Where(e => !have.Contains(e.Code)))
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
        if (gallerySearchAt >= 0 && Clock() - gallerySearchAt >= GallerySearchPauseMs) RefreshGallery();
        if (refreshAfter is { IsCompleted: true }) { refreshAfter = null; RefreshServerBlueprints(); }
        if (placeStep == PlaceStep.None || placeTask is not { IsCompleted: true }) return;
        var actions = ShaperSchematicActions.Current;
        if (placeStep == PlaceStep.Importing)
        {
            library?.Rescan(true);
            RefreshLocal();
            var saved = library?.Entries.FirstOrDefault(e => string.Equals(Path.GetFileNameWithoutExtension(e.Path), placeCode, StringComparison.OrdinalIgnoreCase));
            if (saved is null || actions is null) { placeStep = PlaceStep.None; blueprintStatus = actions?.Status ?? "The blueprint could not be saved."; return; }
            placeLoadsBefore = (actions as SharePanelActions)?.LoadsDone ?? 0;
            actions.Load(saved);
            placeTask = (actions as SharePanelActions)?.Completion ?? Task.CompletedTask;
            placeStep = PlaceStep.Loading;
            return;
        }
        placeStep = PlaceStep.None;
        if (LoadedForPlace(actions, placeLoadsBefore)) ArmPlace(placeName ?? "blueprint");
        else blueprintStatus = actions?.Status ?? "";
    }

    /// <summary>True when the share bridge's load finished and the blueprint is in your clipboard on the server.</summary>
    internal static bool LoadedForPlace(ISchematicPanelActions? actions, int loadsBefore) =>
        actions is not SharePanelActions share || share.LoadsDone > loadsBefore;

    /// <summary>The blueprint is in your clipboard on the server: arm Paste so it follows the crosshair.</summary>
    private void ArmPlace(string name)
    {
        var paste = ShaperJobs.ById("copy")!.Variants.First(v => v.Op == "paste");
        if (Arm(MakeDraft(paste), "Place " + name, 0, close: true)) Message = $"Left click where {name} goes, then Enter places it.";
    }

    private bool ReadBlueprintResult(ShaperResult r)
    {
        if (r.Id == blueprintLoadId && blueprintLoadId != 0)
        {
            blueprintLoadId = 0;
            if (r.Ok) ArmPlace(placeName ?? "blueprint"); else blueprintStatus = r.Text;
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
        if (r.Id == blueprintLoadId && blueprintLoadId != 0) { blueprintLoadId = 0; blueprintStatus = r.Text; return true; }
        if (r.Id == libraryListId && libraryListId != 0) { libraryListId = 0; return true; }
        if (r.Id == copyListId && copyListId != 0) { copyListId = 0; return true; }
        return false;
    }

    private void ResetBlueprints()
    {
        libraryListId = copyListId = blueprintLoadId = 0;
        libraryRows.Clear(); copyRows.Clear(); galleryPng.Clear();
        blueprints.SetServer(true, []); blueprints.SetServer(false, []); blueprints.SetGallery([]);
        galleryGeneration++; galleryLoading = false; gallerySearchAt = -1;
        placeStep = PlaceStep.None; placeTask = refreshAfter = null; blueprintConfirm = null;
    }

    // ---- the card ----

    private void DrawBlueprints(UiDraw ui, UiKit k)
    {
        var actions = ShaperSchematicActions.Current;
        BlueprintTab[] order = [BlueprintTab.All, BlueprintTab.Mine, BlueprintTab.ThisServer, BlueprintTab.Gallery];
        string[] names = ["All", "Mine", "This server", "Gallery"];
        var labels = order.Select((t, i) => $"{names[i]} ({blueprints.Count(t):N0})").ToArray();
        int tab = Array.IndexOf(order, blueprints.Tab);
        if (ui.TabStrip("##blueprints.tabs", labels, ref tab)) { blueprints.Tab = order[Math.Clamp(tab, 0, 3)]; blueprints.Page = 0; }
        if (ui.SearchField("##blueprints.search", ref blueprintSearch, "Find a blueprint, tag or builder") && blueprints.SetSearch(blueprintSearch))
            gallerySearchAt = Clock();
        var area = k.ContentArea;
        float gridWidth = area.Width * .62f, height = Math.Max(k.U(200), area.Height - k.U(58));
        try
        {
            if (ui.BeginChild("##blueprints.grid", gridWidth, height))
            {
                // Your own uploads (with their review state) and the gallery's tag filter live in the share bridge's own list.
                if (blueprints.Tab == BlueprintTab.Gallery && actions?.Available == true)
                {
                    if (Chip(ui, "blueprints.uploads", galleryTools ? "Back to the cards" : "Your uploads and tags")) galleryTools = !galleryTools;
                    if (galleryTools) actions.DrawGallery(new PanelTabContainer(ui, k, k.ContentArea, Stage, Drop));
                    else DrawBlueprintGrid(ui, k);
                }
                else DrawBlueprintGrid(ui, k);
            }
        }
        finally { ui.EndChild(); }
        ui.SameLine();
        try { if (ui.BeginChild("##blueprints.detail", area.Width - gridWidth - k.U(12), height)) DrawBlueprintDetail(ui, k, actions); }
        finally { ui.EndChild(); }
        ui.TextBox("Share code", ref shareCodeText, "KS-XXXX-XXXX", maxBytes: 32);
        ui.SameLine();
        bool valid = SchematicShareCodes.TryNormalize(shareCodeText, out var canonical);
        if (Chip(ui, "blueprints.code", "Save to this PC", disabled: actions?.Available != true || !valid)) actions!.ImportCode(canonical!);
    }

    private void DrawBlueprintGrid(UiDraw ui, UiKit k)
    {
        var items = blueprints.PageItems;
        var c = ui.Cursor;
        float gap = k.U(10), w = (c.AvailWidth - 2 * gap) / 3, h = k.U(176);
        if (items.Count == 0)
        {
            ui.InfoLine(blueprints.Tab == BlueprintTab.Gallery && galleryLoading ? "Looking in the gallery…"
                : blueprints.Search.Length > 0 ? "Nothing matches that search."
                : blueprints.Tab == BlueprintTab.ThisServer ? "This server has no blueprints yet."
                : blueprints.Tab == BlueprintTab.Gallery ? "The gallery is empty or out of reach."
                : "No blueprints yet. Copy an area, then save it with /sh save <name>.");
        }
        var selected = blueprints.Selected?.Key;
        for (int i = 0; i < items.Count; i++)
        {
            var card = items[i];
            float x = c.ScreenX + i % 3 * (w + gap), y = c.ScreenY + i / 3 * (h + gap);
            var (clicked, item) = k.Hit("##blueprint." + card.Key, x, y, x + w, y + h);
            k.Tile(x, y, x + w, y + h, card.Key == selected, item);
            float picture = Math.Min(w - k.U(16), k.U(104));
            if (BlueprintPicture(card) is { } image) PictureAt(ui, k, image, x + (w - picture) / 2, y + k.U(8), picture);
            k.Text(x + k.U(8), y + k.U(116), k.Fit(card.Name, GameTextStyle.UiControl, 15, w - k.U(16)), GameTextStyle.UiControl, 15);
            k.Text(x + k.U(8), y + k.U(136), k.Fit(card.Badge.ToUpperInvariant(), GameTextStyle.UiCaption, 11, w - k.U(16)), GameTextStyle.UiCaption, 11);
            k.Text(x + k.U(8), y + k.U(152), k.Fit(card.Size, GameTextStyle.UiSecondary, 13, w - k.U(16)), GameTextStyle.UiSecondary, 13);
            if (clicked) { blueprints.Select(card.Key); blueprintConfirm = null; }
        }
        k.At(c.ScreenX, c.ScreenY + 2 * (h + gap));
        if (Chip(ui, "blueprints.previous", "Previous", disabled: blueprints.Page == 0)) blueprints.Page--;
        ui.SameLine();
        ui.InfoLine($"Page {blueprints.Page + 1} of {blueprints.PageCount}");
        ui.SameLine();
        if (Chip(ui, "blueprints.next", "Next", disabled: blueprints.Page >= blueprints.PageCount - 1)) blueprints.Page++;
        ui.SameLine();
        if (Chip(ui, "blueprints.refresh", "Refresh")) RefreshBlueprints();
    }

    private void DrawBlueprintDetail(UiDraw ui, UiKit k, ISchematicPanelActions? actions)
    {
        if (blueprints.Selected is not { } card)
        {
            ui.TextWrapped("Pick a blueprint to see it here. Place it puts a copy where you aim, like Paste.");
            if (blueprintStatus.Length > 0) ui.InfoLine(blueprintStatus);
            if (actions is not null && actions.Status.Length > 0) ui.InfoLine(actions.Status);
            return;
        }
        var c = ui.Cursor;
        float side = Math.Min(c.AvailWidth, k.U(200));
        if (BlueprintPicture(card) is { } image) PictureAt(ui, k, image, c.ScreenX + (c.AvailWidth - side) / 2, c.ScreenY, side);
        k.At(c.ScreenX, c.ScreenY + side + k.U(8));
        k.Text(c.ScreenX, ui.Cursor.ScreenY, k.Fit(card.Name, GameTextStyle.UiSubsection, 20, c.AvailWidth), GameTextStyle.UiSubsection, 20);
        k.At(c.ScreenX, ui.Cursor.ScreenY + k.U(30));
        ui.InfoLine(card.Badge + (card.Author.Length > 0 ? " · by " + card.Author : ""));
        ui.InfoLine(string.Join(" · ", new[] { card.Size, card.Props }.Where(x => x.Length > 0)));
        if (card.Tags.Count > 0) ui.InfoLine(string.Join(" · ", card.Tags));
        var list = BlueprintBrowser.Actions(card, session.Grant);
        for (int i = 0; i < list.Count; i++)
        {
            if (i > 0 && i != 1) ui.SameLine();
            bool busy = placeStep != PlaceStep.None || blueprintLoadId != 0;
            bool disabled = list[i] switch
            {
                BlueprintAction.Place => busy || (card.Source is BlueprintSource.ThisPc or BlueprintSource.Gallery && actions?.Available != true),
                BlueprintAction.CopyCode => card.Code is null,
                BlueprintAction.DataPack => actions?.Available != true && SchematicExportRequested is null,
                _ => actions?.Available != true,
            };
            var kind = i == 0 ? UiButtonKind.Primary : list[i] == BlueprintAction.Remove ? UiButtonKind.Destructive : UiButtonKind.Secondary;
            if (ui.ActionButton(BlueprintBrowser.Label(list[i]) + "##blueprint.action." + i, kind, new() { Disabled = disabled, Compact = i > 0 }))
                RunBlueprintAction(list[i], card, actions);
        }
        if (blueprintConfirm is { } ask && ask.Key == card.Key)
        {
            ui.InfoLine(ask.Action == BlueprintAction.Remove
                ? $"Remove {card.Name} from this server's library? This can't be undone."
                : $"Add {card.Name} to this server's library? One with the same name is replaced.");
            if (Chip(ui, "blueprint.confirm", "Yes, do it"))
            {
                (actions as SharePanelActions)?.ChangeServerLibrary(ask.Action == BlueprintAction.Remove ? "delete" : "save", card.ServerName!, confirm: true);
                refreshAfter = (actions as SharePanelActions)?.Completion;
                blueprintConfirm = null;
            }
            ui.SameLine();
            if (Chip(ui, "blueprint.keep", "Keep it as it is")) blueprintConfirm = null;
        }
        if (blueprintStatus.Length > 0) ui.InfoLine(blueprintStatus);
        if (actions is not null && actions.Status.Length > 0) ui.InfoLine(actions.Status);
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
                break;
            case BlueprintAction.AddToServerLibrary or BlueprintAction.Remove when card.ServerName is not null:
                blueprintConfirm = (action, card.Key);
                break;
            case BlueprintAction.CopyCode when card.Code is { } copied:
                _ = Kiln.Client.CopyToClipboard(copied);
                blueprintStatus = $"Copied {copied}. Friends can use it under Share code.";
                break;
        }
    }

    private UiImage? BlueprintPicture(BlueprintCard card) => card switch
    {
        { Local: { } e } => Picture("pc:" + e.Path + e.ModifiedUtc.Ticks, e.ThumbnailPng) ?? GlyphImage("blueprints", 255, 251, 236),
        { Code: { } code } when galleryPng.TryGetValue(code, out var png) => Picture("code:" + code, png),
        _ => GlyphImage("blueprints", 255, 251, 236),
    };
}
