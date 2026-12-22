using Kiln;
using KilnShaper.Core.Schematics;
using KilnShaper.Panel;
using KilnShaper.Protocol;

namespace KilnShaper.Share;

public sealed partial class SharePanelActions
{
    private UiScreen? toolsScreen;
    private readonly UiKit toolsKit = new();
    private bool toolsWanted, galleryStarted;
    private string toolMode = "", uploadPath = "", thumbnailPath = "", sharedCode = "";
    private SchematicLibraryEntry? exportEntry, shareEntry;
    private StructureTrigger trigger;
    private bool customEvent, repeat, merge, exportTerrain = true, exportProps = true;
    private string eventName = "shaper.build";
    private float x, y, z;
    private int turns, source;
    private string search = "";
    private string? tag;
    private int galleryOffset;
    private ShareGalleryEntry? selectedGallery;
    private BlueprintImportResult? galleryConflict;
    private ShareGalleryEntry? galleryConflictEntry;
    private string? selectedServer;
    private int serverOffset, serverTotal;
    private IReadOnlyList<(string Name, string Author, long Bytes)> serverRows = [];
    private void EnsureToolsScreen()
    {
        lock (gate)
        {
            if (!toolsWanted || !Ui.Available) return;
            toolsWanted = false;
            toolsScreen ??= Ui.Screen(ShaperLocale.Get("share.tools.title"), DrawTools, new UiScreenOptions { ClassicLook = true, Width = 800, Height = 850 });
            toolsScreen.Open();
        }
    }
    /// <summary>A small button as wide as its words (cut to the region); <paramref name="beside"/>: after the last one when it
    /// fits, else under it (panel-fix: rows wrap inside the card). Needs <see cref="toolsKit"/> begun this frame.</summary>
    private bool Choose(UiDraw ui, string id, string label, bool selected = false, bool disabled = false, bool beside = false) =>
        PanelLayout.Button(ui, toolsKit, label + "##" + id, UiButtonKind.Secondary, true, selected, disabled, beside);
    private void DrawTools(UiDraw ui)
    {
        lock (gate)
        {
            if (disposed) return;
            toolsKit.Begin(ui); PanelLayout.Note(ui, status);
            if (toolMode == "share")
            {
                ui.SectionDivider(ShaperLocale.Get("share.tools.share"));
                if (shareEntry is { } sharing) ui.TextWrapped(sharing.Name);
                ui.TextWrapped(ShaperLocale.Get("share.tools.share_how"));
                ui.TextWrapped(ShaperLocale.Get("share.tools.share_as_is"));
                if (Choose(ui, "share.go", ShaperLocale.Get("share.tools.share"), disabled: Busy)) ConfirmShare();
                ui.SectionDivider(ShaperLocale.Get("share.tools.list"));
                ui.TextWrapped(ShaperLocale.Get("share.tools.list_how"));
                ui.TextWrapped(ShaperLocale.Get("share.tools.file", uploadPath));
                if (Choose(ui, "share.path", ShaperLocale.Get("share.tools.copy_path"))) desktop.Copy(uploadPath);
                if (thumbnailPath.Length > 0)
                {
                    ui.TextWrapped(ShaperLocale.Get("share.tools.picture_file", thumbnailPath));
                    if (Choose(ui, "share.picture", ShaperLocale.Get("share.tools.copy_picture"))) desktop.Copy(thumbnailPath);
                }
                if (Choose(ui, "share.open", ShaperLocale.Get("share.tools.open_blueprints"), disabled: Busy)) ListOnCrucible();
            }
            else if (toolMode == "receipt")
            {
                ui.SectionDivider(ShaperLocale.Get("share.tools.shared"));
                ui.TextWrapped(ShaperLocale.Get("share.tools.code", sharedCode));
                if (Choose(ui, "share.code", ShaperLocale.Get("share.tools.copy_code"))) desktop.Copy(sharedCode);
                if (Choose(ui, "share.page", ShaperLocale.Get("share.tools.open_page"), beside: true)) Run(async cancel => await desktop.OpenUrlAsync(ShareGalleryClient.PageOf(sharedCode)).WaitAsync(cancel).ConfigureAwait(false));
                if (Choose(ui, "share.remove", ShaperLocale.Get("share.tools.remove"), disabled: Busy, beside: true)) RemoveShared();
            }
            else if (exportEntry is { } entry)
            {
                ui.SectionDivider(ShaperLocale.Get("share.tools.export")); ui.TextWrapped(entry.Name);
                if (Choose(ui, "export.once", ShaperLocale.Get("share.tools.once"), trigger == StructureTrigger.Once)) { trigger = StructureTrigger.Once; repeat = false; }
                if (Choose(ui, "export.command", ShaperLocale.Get("share.tools.on_request"), trigger == StructureTrigger.Command, beside: true)) trigger = StructureTrigger.Command;
                if (Choose(ui, "export.event", ShaperLocale.Get("share.tools.on_event"), trigger == StructureTrigger.Event, beside: true)) trigger = StructureTrigger.Event;
                if (trigger == StructureTrigger.Event)
                {
                    if (Choose(ui, "export.event.build", ShaperLocale.Get("share.tools.build_request"), !customEvent)) customEvent = false;
                    PanelLayout.Note(ui, "/structure event shaper.build");
                    if (ui.CollapsingHeader(ShaperLocale.Get("share.tools.other_event") + "##share.other_event"))
                    {
                        ui.Toggle(ShaperLocale.Get("share.tools.exact_event"), ref customEvent);
                        if (customEvent) ui.TextBox(ShaperLocale.Get("share.tools.event_name"), ref eventName, ShaperLocale.Get("share.tools.exact_name"), maxBytes: 128);
                        ui.TextWrapped(ShaperLocale.Get("share.tools.mod_raises"));
                    }
                }
                ui.SectionDivider(ShaperLocale.Get("share.tools.place_at"));
                Coordinate(ui, "x", "X", ref x); Coordinate(ui, "y", ShaperLocale.Get("share.tools.height"), ref y); Coordinate(ui, "z", "Z", ref z);
                ui.SectionDivider(ShaperLocale.Get("share.tools.turn"));
                foreach (int turn in new[] { 0, 90, 180, 270 })
                {
                    if (Choose(ui, "export.turn." + turn, turn + "°", turns == turn, beside: turn != 0)) turns = turn;
                }
                ui.Toggle(ShaperLocale.Get("share.tools.keep_blocks"), ref merge);
                ui.Toggle(ShaperLocale.Get("share.tools.include_terrain"), ref exportTerrain);
                ui.Toggle(ShaperLocale.Get("share.tools.include_props"), ref exportProps);
                if (trigger != StructureTrigger.Once) ui.Toggle(ShaperLocale.Get("share.tools.place_again"), ref repeat);
                bool valid = trigger != StructureTrigger.Event || !customEvent || !string.IsNullOrWhiteSpace(eventName) && eventName.Trim().Length <= 128;
                ui.TextWrapped(ShaperLocale.Get("share.tools.creates", exportDirectory));
                if (Choose(ui, "export.write", ShaperLocale.Get("share.tools.write"), disabled: Busy || !valid))
                {
                    var rule = new StructureExportRule { Trigger = trigger, At = new(x, y, z), Event = trigger == StructureTrigger.Event ? customEvent ? eventName.Trim() : "shaper.build" : null,
                        Repeat = trigger != StructureTrigger.Once && repeat, RotationDegrees = turns, Mode = merge ? StructurePasteMode.Merge : StructurePasteMode.Replace, DisplayName = entry.Name };
                    bool keepTerrain = exportTerrain, keepProps = exportProps;
                    Run(cancel =>
                    {
                        byte[] bytes = ReadPersonal(entry); cancel.ThrowIfCancellationRequested(); string note = SiteNote(bytes);
                        bytes = ShareExports.FilterSchematic(bytes, keepTerrain, keepProps); cancel.ThrowIfCancellationRequested();
                        var destination = Path.Combine(exportDirectory, "building-" + Guid.NewGuid().ToString("N"));
                        var result = ShareExports.Export(destination, bytes, rule); Say(ShaperLocale.Get("share.tools.saved_in", Path.GetDirectoryName(Path.GetDirectoryName(result.SchematicPath))) + note);
                        return Task.CompletedTask;
                    });
                }
            }
        }
    }
    private void Coordinate(UiDraw ui, string id, string label, ref float value)
    {
        float room = ui.Cursor.AvailWidth / Math.Max(.01f, toolsKit.Scale) - 2 * 54 - 2 * 8 - 4;
        ui.ValueSlider(label + "##coordinate." + id, ref value, -65536, 65536, .5f, "%.1f", new() { Width = Math.Clamp(room, 120, 460) });
        if (Choose(ui, "coordinate." + id + ".less", "−", beside: true)) value = Math.Max(-65536, value - .5f);
        if (Choose(ui, "coordinate." + id + ".more", "+", beside: true)) value = Math.Min(65536, value + .5f);
    }
    private void SwitchGallerySource(int value)
    {
        galleryOffset = 0;
        selectedGallery = null;
        galleryConflict = null;
        galleryConflictEntry = null;
        SelectSource(value);
    }
    public void DrawGallery(PanelTabContainer container)
    {
        lock (gate)
        {
            if (disposed) return; var ui = container.Draw; toolsKit.Begin(ui);
            if (!session.Grant.Share && source == 1) SwitchGallerySource(0);
            if (Choose(ui, "share.public", ShaperLocale.Get("panel.blueprints.tabs.crucible"), source == 0, disabled: Busy)) SwitchGallerySource(0);
            if (session.Grant.Share && Choose(ui, "share.mine", ShaperLocale.Get("share.gallery.mine"), source == 1, disabled: Busy, beside: true)) SwitchGallerySource(1);
            if (Choose(ui, "share.server", ShaperLocale.Get("panel.blueprints.source.server_library"), source == 2, disabled: Busy, beside: true)) SwitchGallerySource(2);
            if (Choose(ui, "share.captures", ShaperLocale.Get("share.gallery.copies"), source == 3, disabled: Busy, beside: true)) SwitchGallerySource(3);
            if (source is 2 or 3) { DrawServerLibrary(ui); return; }
            if (!galleryStarted && !Busy) { galleryStarted = true; Browse(search, tag, 0, source == 1); }
            if (source == 0)
            {
                ui.SearchField("##share.search", ref search, ShaperLocale.Get("share.gallery.find"), options: new() { Width = -1 });
                if (search.Length > 100) search = search[..100];
                if (Choose(ui, "share.alltags", ShaperLocale.Get("share.gallery.all"), tag is null)) tag = null;
                foreach (var choice in ShareGalleryClient.AllowedTags)
                {
                    if (Choose(ui, "share.tag." + choice, BlueprintBrowser.TagText(choice), tag == choice, beside: true)) tag = choice;
                }
            }
            if (Choose(ui, "share.find", ShaperLocale.Get("share.gallery.search"))) { galleryOffset = 0; galleryConflict = null; galleryConflictEntry = null; Browse(search, tag, 0, source == 1); }
            if (source == 1)
            {
                // shares made from this game (no sign-in): only this game's kept key can remove them
                var saved = gallery.SavedShares;
                if (saved.Count > 0) PanelLayout.Note(ui, ShaperLocale.Get("share.gallery.from_game"));
                foreach (var share in saved)
                {
                    string code = share.Code!;
                    PanelLayout.Note(ui, $"{share.Name ?? ShaperLocale.Get("share.gallery.unnamed")} · {code} · {share.Created.ToLocalTime():d MMM yyyy}");
                    if (Choose(ui, "share.saved.copy." + code, ShaperLocale.Get("share.tools.copy_code"))) desktop.Copy(code);
                    if (Choose(ui, "share.saved.remove." + code, ShaperLocale.Get("share.tools.remove"), disabled: Busy, beside: true)) RemoveCode(code);
                }
            }
            foreach (var entry in page.Items)
            {
                UiImage? image = null;
                if (pictures.TryGetValue(entry.Code, out var bytes))
                {
                    if (images.TryGetValue(entry.Code, out var cached) && ReferenceEquals(cached.Bytes, bytes))
                    {
                        image = cached.Image;
                    }
                    else
                    {
                        cached.Image?.Dispose();
                        if (images.Count >= 48) { foreach (var old in images.Values) old.Image?.Dispose(); images.Clear(); }
                        image = Ui.LoadImage(bytes);
                        images[entry.Code] = (bytes, image);
                    }
                }
                if (ui.Card("##gallery." + entry.Code, new UiCardContent { Image = image, Title = entry.Name, Caption = $"{entry.Size.X} × {entry.Size.Y} × {entry.Size.Z}",
                    Subtitle = ShaperLocale.Get("share.gallery.card", entry.PropCount, entry.Author, entry.Downloads, ShareGalleryClient.StateText(entry.State) ?? string.Join(" · ", entry.Tags)) }, new() { Width = 300, Selected = selectedGallery?.Code == entry.Code }))
                { selectedGallery = entry; galleryConflict = null; galleryConflictEntry = null; }
            }
            if (selectedGallery is { } selected)
            {
                PanelLayout.Note(ui, selected.Code + " · " + string.Join(" · ", selected.Tags));
                if (Choose(ui, "share.fetch", ShaperLocale.Get("share.gallery.save"), disabled: Busy || ShareGalleryClient.IsUnavailableState(selected.State)))
                    SaveGalleryEntry(selected, BlueprintImportConflictMode.Ask);
                if (Choose(ui, "share.copy", ShaperLocale.Get("share.tools.copy_code"), beside: true)) desktop.Copy(selected.Code);
                if (selected.State == "hidden") PanelLayout.Note(ui, ShaperLocale.Get("share.gallery.hidden"));
                if (selected.State == "removed") PanelLayout.Note(ui, ShaperLocale.Get("share.gallery.removed"));
                if (selected.State == "expired") PanelLayout.Note(ui, ShaperLocale.Get("share.gallery.expired"));
                if (galleryConflict is { } conflict && galleryConflictEntry?.Code == selected.Code)
                {
                    PanelLayout.Note(ui, conflict.MatchKind == BlueprintLocalMatchKind.LocallyEdited
                        ? ShaperLocale.Get("panel.blueprints.conflict_local_edited", selected.Name)
                        : ShaperLocale.Get("panel.blueprints.conflict_remote_changed", selected.Name));
                    if (Choose(ui, "share.conflict.keep", ShaperLocale.Get("panel.blueprints.conflict_use_local"), disabled: Busy))
                    { galleryConflict = null; galleryConflictEntry = null; }
                    if (Choose(ui, "share.conflict.new", ShaperLocale.Get("panel.blueprints.conflict_save_new"), disabled: Busy, beside: true))
                        SaveGalleryEntry(selected, BlueprintImportConflictMode.SaveAsNewCopy, conflict.PendingBytes, conflict.ExistingPath, conflict.ExistingSha256);
                    if (Choose(ui, "share.conflict.replace", conflict.MatchKind == BlueprintLocalMatchKind.LocallyEdited
                        ? ShaperLocale.Get("panel.blueprints.conflict_replace")
                        : ShaperLocale.Get("panel.blueprints.conflict_update"), disabled: Busy, beside: true))
                        SaveGalleryEntry(selected, BlueprintImportConflictMode.ReplaceExisting, conflict.PendingBytes, conflict.ExistingPath, conflict.ExistingSha256);
                }
            }
            if (source == 0)
            {
                if (Choose(ui, "share.first", ShaperLocale.Get("share.gallery.first"), disabled: galleryOffset == 0))
                { galleryConflict = null; galleryConflictEntry = null; Browse(search, tag, 0); }
                if (Choose(ui, "share.prev", ShaperLocale.Get("share.gallery.previous"), disabled: galleryOffset < ShareGalleryClient.PageSize, beside: true))
                { galleryConflict = null; galleryConflictEntry = null; Browse(search, tag, Math.Max(0, galleryOffset - ShareGalleryClient.PageSize)); }
                if (Choose(ui, "share.next", ShaperLocale.Get("share.gallery.next"), disabled: page.NextOffset is null, beside: true))
                { galleryConflict = null; galleryConflictEntry = null; Browse(search, tag, page.NextOffset ?? 0); }
            }
        }
    }
    private void SaveGalleryEntry(ShareGalleryEntry entry, BlueprintImportConflictMode mode, byte[]? prefetched = null,
        string? expectedReplacePath = null, string? expectedReplaceSha256 = null)
    {
        galleryConflict = null; galleryConflictEntry = null;
        Run(async cancel =>
        {
            var local = new SchematicLibrary(personalDirectory);
            local.Rescan(force: true);
            var result = await ImportFromCrucibleAsync(entry, entry.Code, local.Entries, mode, prefetched, cancel,
                expectedReplacePath, expectedReplaceSha256).ConfigureAwait(false);
            if (result.Kind == BlueprintImportOutcomeKind.ConflictPending)
                lock (gate) { galleryConflict = result; galleryConflictEntry = entry; }
        });
    }
}
