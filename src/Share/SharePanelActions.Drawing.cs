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
    private bool customEvent, repeat, merge;
    private string eventName = "shaper.build";
    private float x, y, z;
    private int turns, source;
    private string search = "";
    private string? tag;
    private int galleryOffset;
    private ShareGalleryEntry? selectedGallery;
    private string? selectedServer;
    private int serverOffset, serverTotal;
    private IReadOnlyList<(string Name, string Author, long Bytes)> serverRows = [];
    private void EnsureToolsScreen()
    {
        lock (gate)
        {
            if (!toolsWanted || !Ui.Available) return;
            toolsWanted = false;
            toolsScreen ??= Ui.Screen("Saved blueprint", DrawTools, new UiScreenOptions { Width = 800, Height = 850 });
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
                ui.SectionDivider("Share on Crucible");
                if (shareEntry is { } sharing) ui.TextWrapped(sharing.Name);
                ui.TextWrapped("You get a Crucible code at once. Anyone you give it to can open the build; it isn't listed on Crucible for everyone. No sign-in needed.");
                ui.TextWrapped("The file is shared as it is, with the name, description and builder saved in it. Only share builds you made or may share.");
                if (Choose(ui, "share.go", "Share on Crucible", disabled: Busy)) ConfirmShare();
                ui.SectionDivider("List it for everyone");
                ui.TextWrapped("To list it on Crucible for everyone, sign in on Crucible's Blueprints page and share its file there.");
                ui.TextWrapped("Blueprint file: " + uploadPath);
                if (Choose(ui, "share.path", "Copy file path")) desktop.Copy(uploadPath);
                if (thumbnailPath.Length > 0)
                {
                    ui.TextWrapped("Picture file: " + thumbnailPath);
                    if (Choose(ui, "share.picture", "Copy picture path")) desktop.Copy(thumbnailPath);
                }
                if (Choose(ui, "share.open", "Open Crucible's Blueprints page", disabled: Busy)) ListOnCrucible();
            }
            else if (toolMode == "receipt")
            {
                ui.SectionDivider("Shared on Crucible");
                ui.TextWrapped("Crucible code: " + sharedCode);
                if (Choose(ui, "share.code", "Copy Crucible code")) desktop.Copy(sharedCode);
                if (Choose(ui, "share.page", "Open its Crucible page", beside: true)) Run(async cancel => await desktop.OpenUrlAsync(ShareGalleryClient.PageOf(sharedCode)).WaitAsync(cancel).ConfigureAwait(false));
                if (Choose(ui, "share.remove", "Remove from Crucible", disabled: Busy, beside: true)) RemoveShared();
            }
            else if (exportEntry is { } entry)
            {
                ui.SectionDivider("Export for a data pack"); ui.TextWrapped(entry.Name);
                if (Choose(ui, "export.once", "Once per world", trigger == StructureTrigger.Once)) { trigger = StructureTrigger.Once; repeat = false; }
                if (Choose(ui, "export.command", "On request", trigger == StructureTrigger.Command, beside: true)) trigger = StructureTrigger.Command;
                if (Choose(ui, "export.event", "On an event", trigger == StructureTrigger.Event, beside: true)) trigger = StructureTrigger.Event;
                if (trigger == StructureTrigger.Event)
                {
                    if (Choose(ui, "export.event.build", "Build request", !customEvent)) customEvent = false;
                    PanelLayout.Note(ui, "/structure event shaper.build");
                    if (ui.CollapsingHeader("Other event (for mod makers)"))
                    {
                        ui.Toggle("Use an exact event name", ref customEvent);
                        if (customEvent) ui.TextBox("Event name", ref eventName, "Exact name", maxBytes: 128);
                        ui.TextWrapped("A mod has to raise this event. Shaper does not guess game events.");
                    }
                }
                ui.SectionDivider("Place at this point (metres)");
                Coordinate(ui, "X", ref x); Coordinate(ui, "Height", ref y); Coordinate(ui, "Z", ref z);
                ui.SectionDivider("Turn");
                foreach (int turn in new[] { 0, 90, 180, 270 })
                {
                    if (Choose(ui, "export.turn." + turn, turn + "°", turns == turn, beside: turn != 0)) turns = turn;
                }
                ui.Toggle("Keep existing blocks", ref merge);
                if (trigger != StructureTrigger.Once) ui.Toggle("Place again at each request", ref repeat);
                bool valid = trigger != StructureTrigger.Event || !customEvent || !string.IsNullOrWhiteSpace(eventName) && eventName.Trim().Length <= 128;
                ui.TextWrapped("Creates a new folder under " + exportDirectory + ". Add its structures and content folders to your data pack. Nothing is placed in this world.");
                if (Choose(ui, "export.write", "Create data-pack files", disabled: Busy || !valid))
                {
                    var rule = new StructureExportRule { Trigger = trigger, At = new(x, y, z), Event = trigger == StructureTrigger.Event ? customEvent ? eventName.Trim() : "shaper.build" : null,
                        Repeat = trigger != StructureTrigger.Once && repeat, RotationDegrees = turns, Mode = merge ? StructurePasteMode.Merge : StructurePasteMode.Replace, DisplayName = entry.Name };
                    Run(cancel =>
                    {
                        byte[] bytes = ReadPersonal(entry); cancel.ThrowIfCancellationRequested();
                        var destination = Path.Combine(exportDirectory, "building-" + Guid.NewGuid().ToString("N"));
                        var result = ShareExports.Export(destination, bytes, rule); Say("Data-pack files saved in " + Path.GetDirectoryName(Path.GetDirectoryName(result.SchematicPath)));
                        return Task.CompletedTask;
                    });
                }
            }
        }
    }
    private void Coordinate(UiDraw ui, string label, ref float value)
    {
        float room = ui.Cursor.AvailWidth / Math.Max(.01f, toolsKit.Scale) - 2 * 54 - 2 * 8 - 4;
        ui.ValueSlider(label, ref value, -65536, 65536, .5f, "%.1f", new() { Width = Math.Clamp(room, 120, 460) });
        if (Choose(ui, "coordinate." + label + ".less", "−", beside: true)) value = Math.Max(-65536, value - .5f);
        if (Choose(ui, "coordinate." + label + ".more", "+", beside: true)) value = Math.Min(65536, value + .5f);
    }
    public void DrawGallery(PanelTabContainer container)
    {
        lock (gate)
        {
            if (disposed) return; var ui = container.Draw; toolsKit.Begin(ui);
            if (Choose(ui, "share.public", "Crucible", source == 0, disabled: Busy)) SelectSource(0);
            if (Choose(ui, "share.mine", "Shared by you", source == 1, disabled: Busy, beside: true)) SelectSource(1);
            if (Choose(ui, "share.server", "Server library", source == 2, disabled: Busy, beside: true)) SelectSource(2);
            if (Choose(ui, "share.captures", "Your server copies", source == 3, disabled: Busy, beside: true)) SelectSource(3);
            if (source is 2 or 3) { DrawServerLibrary(ui); return; }
            if (!galleryStarted && !Busy) { galleryStarted = true; Browse(search, tag, 0, source == 1); }
            if (source == 0)
            {
                ui.SearchField("##share.search", ref search, "Find a blueprint");
                if (search.Length > 100) search = search[..100];
                if (Choose(ui, "share.alltags", "All blueprints", tag is null)) tag = null;
                foreach (var choice in ShareGalleryClient.AllowedTags)
                {
                    if (Choose(ui, "share.tag." + choice, choice, tag == choice, beside: true)) tag = choice;
                }
            }
            if (Choose(ui, "share.find", "Search / refresh", disabled: Busy)) { galleryOffset = 0; Browse(search, tag, 0, source == 1); }
            if (source == 1)
            {
                // shares made from this game (no sign-in): only this game's kept key can remove them
                var saved = gallery.SavedShares;
                if (saved.Count > 0) PanelLayout.Note(ui, "Shared from this game (link only):");
                foreach (var share in saved)
                {
                    string code = share.Code!;
                    PanelLayout.Note(ui, $"{share.Name ?? "Blueprint"} · {code} · {share.Created.ToLocalTime():d MMM yyyy}");
                    if (Choose(ui, "share.saved.copy." + code, "Copy Crucible code")) desktop.Copy(code);
                    if (Choose(ui, "share.saved.remove." + code, "Remove from Crucible", disabled: Busy, beside: true)) RemoveCode(code);
                }
            }
            foreach (var entry in page.Items)
            {
                UiImage? image = null;
                if (pictures.TryGetValue(entry.Code, out var bytes))
                {
                    if (!images.TryGetValue(entry.Code, out image))
                    {
                        if (images.Count >= 48) { foreach (var old in images.Values) old?.Dispose(); images.Clear(); }
                        images[entry.Code] = image = Ui.LoadImage(bytes);
                    }
                }
                if (ui.Card("##gallery." + entry.Code, new UiCardContent { Image = image, Title = entry.Name, Caption = $"{entry.Size.X} × {entry.Size.Y} × {entry.Size.Z}",
                    Subtitle = $"{entry.PropCount:N0} objects · {entry.Author} · {entry.Downloads:N0} downloads · {ShareGalleryClient.StateText(entry.State) ?? string.Join(" · ", entry.Tags)}" }, new() { Width = 300, Selected = selectedGallery?.Code == entry.Code })) selectedGallery = entry;
            }
            if (selectedGallery is { } selected)
            {
                PanelLayout.Note(ui, selected.Code + " · " + string.Join(" · ", selected.Tags));
                if (Choose(ui, "share.fetch", "Save to your library", disabled: Busy || selected.State is "hidden" or "removed")) ImportCode(selected.Code);
                if (Choose(ui, "share.copy", "Copy Crucible code", beside: true)) desktop.Copy(selected.Code);
                if (selected.State == "hidden") PanelLayout.Note(ui, "Hidden while the Kiln team looks at reports about it. It can't be saved until then.");
                if (selected.State == "removed") PanelLayout.Note(ui, "The Kiln team took this blueprint down. Its code no longer works.");
            }
            if (Choose(ui, "share.first", "First page", disabled: Busy || galleryOffset == 0)) { galleryOffset = 0; Browse(search, tag); }
            if (Choose(ui, "share.next", "Next page", disabled: Busy || page.NextOffset is null, beside: true)) { galleryOffset = page.NextOffset ?? 0; Browse(search, tag, galleryOffset); }
        }
    }
}
