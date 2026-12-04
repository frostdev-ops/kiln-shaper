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
    private SchematicLibraryEntry? exportEntry;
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
    private static bool Choose(UiDraw ui, string id, string label, bool selected = false, bool disabled = false) =>
        ui.ActionButton(label + "##" + id, UiButtonKind.Secondary, new() { Compact = true, Selected = selected, Disabled = disabled });
    private void DrawTools(UiDraw ui)
    {
        lock (gate)
        {
            if (disposed) return;
            toolsKit.Begin(ui); ui.InfoLine(status);
            if (toolMode == "share")
            {
                ui.TextWrapped("The original file is shared as-is. Check its saved author, description and other information before uploading. Only share work you have permission to share.");
                ui.TextWrapped("Blueprint file: " + uploadPath);
                if (Choose(ui, "share.path", "Copy blueprint path")) desktop.Copy(uploadPath);
                ui.TextWrapped("Picture file: " + thumbnailPath);
                if (Choose(ui, "share.picture", "Copy picture path")) desktop.Copy(thumbnailPath);
                if (Choose(ui, "share.open", "Open upload page")) Run(async cancel => await desktop.OpenUrlAsync(ShareGalleryClient.UploadPage + "#share").WaitAsync(cancel).ConfigureAwait(false));
            }
            else if (toolMode == "receipt")
            {
                ui.TextWrapped(sharedCode + " · Shared. It shows in the gallery once it is approved.");
                if (Choose(ui, "share.code", "Copy share code")) desktop.Copy(sharedCode);
            }
            else if (exportEntry is { } entry)
            {
                ui.SectionDivider("Export for a data pack"); ui.TextWrapped(entry.Name);
                if (Choose(ui, "export.once", "Once per world", trigger == StructureTrigger.Once)) { trigger = StructureTrigger.Once; repeat = false; }
                ui.SameLine(); if (Choose(ui, "export.command", "On request", trigger == StructureTrigger.Command)) trigger = StructureTrigger.Command;
                ui.SameLine(); if (Choose(ui, "export.event", "On an event", trigger == StructureTrigger.Event)) trigger = StructureTrigger.Event;
                if (trigger == StructureTrigger.Event)
                {
                    if (Choose(ui, "export.event.build", "Build request", !customEvent)) customEvent = false;
                    ui.InfoLine("/structure event shaper.build");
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
                    if (turn != 0) ui.SameLine();
                    if (Choose(ui, "export.turn." + turn, turn + "°", turns == turn)) turns = turn;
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
    private static void Coordinate(UiDraw ui, string label, ref float value)
    {
        ui.ValueSlider(label, ref value, -65536, 65536, .5f, "%.1f", new() { Width = 460 });
        ui.SameLine(); if (Choose(ui, "coordinate." + label + ".less", "−")) value = Math.Max(-65536, value - .5f);
        ui.SameLine(); if (Choose(ui, "coordinate." + label + ".more", "+")) value = Math.Min(65536, value + .5f);
    }
    public void DrawGallery(PanelTabContainer container)
    {
        lock (gate)
        {
            if (disposed) return; var ui = container.Draw;
            if (Choose(ui, "share.public", "Gallery", source == 0, disabled: Busy)) SelectSource(0);
            ui.SameLine(); if (Choose(ui, "share.mine", "Your uploads", source == 1, disabled: Busy)) SelectSource(1);
            ui.SameLine(); if (Choose(ui, "share.server", "Server library", source == 2, disabled: Busy)) SelectSource(2);
            ui.SameLine(); if (Choose(ui, "share.captures", "Your server copies", source == 3, disabled: Busy)) SelectSource(3);
            if (source is 2 or 3) { DrawServerLibrary(ui); return; }
            if (!galleryStarted && !Busy) { galleryStarted = true; Browse(search, tag, 0, source == 1); }
            if (source == 0)
            {
                ui.SearchField("##share.search", ref search, "Find a blueprint");
                if (search.Length > 100) search = search[..100];
                if (Choose(ui, "share.alltags", "All blueprints", tag is null)) tag = null;
                foreach (var choice in ShareGalleryClient.AllowedTags)
                {
                    ui.SameLine(); if (Choose(ui, "share.tag." + choice, choice, tag == choice)) tag = choice;
                }
            }
            if (Choose(ui, "share.find", "Search / refresh", disabled: Busy)) { galleryOffset = 0; Browse(search, tag, 0, source == 1); }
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
                    Subtitle = $"{entry.PropCount:N0} objects · {entry.Author} · {entry.Downloads:N0} downloads · {entry.State ?? string.Join(" · ", entry.Tags)}" }, new() { Width = 300, Selected = selectedGallery?.Code == entry.Code })) selectedGallery = entry;
            }
            if (selectedGallery is { } selected)
            {
                ui.InfoLine(selected.Code + " · " + string.Join(" · ", selected.Tags));
                if (Choose(ui, "share.fetch", "Save to your library", disabled: Busy || source == 1 && selected.State != "published")) ImportCode(selected.Code);
                ui.SameLine(); if (Choose(ui, "share.copy", "Copy code")) desktop.Copy(selected.Code);
                if (source == 1 && selected.State != "published") ui.InfoLine("This blueprint is not public yet. It can be fetched once it is approved.");
            }
            if (Choose(ui, "share.first", "First page", disabled: Busy || galleryOffset == 0)) { galleryOffset = 0; Browse(search, tag); }
            ui.SameLine(); if (Choose(ui, "share.next", "Next page", disabled: Busy || page.NextOffset is null)) { galleryOffset = page.NextOffset ?? 0; Browse(search, tag, galleryOffset); }
        }
    }
}
