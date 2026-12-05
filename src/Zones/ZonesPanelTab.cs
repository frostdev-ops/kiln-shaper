using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;

namespace KilnShaper.Zones;

/// <summary>Client-only state, shared by the tab and its drawing runtime. No retained per-frame UiDraw or container.</summary>
public sealed class ZonesViewModel
{
    private static readonly ConditionalWeakTable<IShaperSession, ZonesViewModel> models = new();
    public static ZonesViewModel For(IShaperSession session) => models.GetValue(session, _ => new());
    public object Gate { get; } = new();
    public IReadOnlyList<ZoneEntry> Zones { get; private set; } = [];
    public IReadOnlyList<string> Groups { get; private set; } = [];
    public ZoneRules AvailableRules { get; private set; }
    public int? Room { get; private set; }
    public string? RoomReason { get; private set; }
    public string Note { get; private set; } = "Refresh the zone list to see this world's rules and groups.";
    public string Key { get; private set; } = "area-" + Guid.NewGuid().ToString("N");
    public string Name { get; private set; } = "New area";
    public bool Editing { get; private set; }
    public bool Loading => pending != 0 || pageQueued;
    public bool HasCatalogue { get; private set; }
    public void Rename(string name) => Name = name;
    public string Source { get; set; } = "selection";
    public ZoneRules Rules { get; set; }
    public HashSet<string> ExemptGroups { get; } = new(StringComparer.OrdinalIgnoreCase);
    private string? fallback;
    public string? Fallback
    {
        get => fallback;
        set { fallback = value; positionRequest = 0; }
    }
    public bool Uncounted, Hidden, NoTeleport;
    private uint pending, positionRequest;
    private int requestedPage;
    private long nextRefresh, deadline, nextPageAt;
    private bool pageQueued;
    private readonly List<ZoneEntry> incomingZones = [];
    private readonly List<string> incomingGroups = [];
    private readonly ConcurrentQueue<object> replies = new();
    public void Enqueue(ShaperResult result) => replies.Enqueue(result);
    public void Enqueue(ShaperRefusal refusal) => replies.Enqueue(refusal);
    public void Refresh(IShaperSession session, long now, bool force = false)
    {
        if (!session.Connected || !session.Grant.CanUse || (session.Grant.Tabs & ShaperTabs.Zones) == 0) { Clear(); return; }
        if (pending != 0 && now > deadline) { pending = 0; Note = "The zone list didn't arrive. Try Refresh."; }
        if (pageQueued)
        { if (now >= nextPageAt) { pageQueued = false; RequestPage(session, now); } return; }
        if (pending != 0 || (!force && now < nextRefresh)) return;
        incomingZones.Clear(); incomingGroups.Clear(); requestedPage = 0;
        RequestPage(session, now); nextRefresh = now + 5_000;
    }
    private void RequestPage(IShaperSession session, long now)
    {
        pending = session.Send("zone.list", new ShaperArgs().Set("page", requestedPage)); deadline = now + 10_000;
        Note = pending == 0 ? "The server could not be reached. Refresh zones to try again." : "Loading zones and available rules…";
    }
    public void ReadReplies(IShaperSession session, long now)
    {
        while (replies.TryDequeue(out var value))
        {
            if (value is ShaperRefusal f)
            { if (f.Id == pending) { pending = 0; Note = f.Text; } if (f.Id == positionRequest) { positionRequest = 0; Note = f.Text; } continue; }
            if (value is not ShaperResult r) continue;
            if (positionRequest != 0 && r.Id == positionRequest)
            { positionRequest = 0; if (r.Ok) Fallback = r.Data.Get("zones.fallback"); Note = r.Text; continue; }
            if (r.Id != pending || r.Op != "zone.list") continue;
            pending = 0;
            if (!r.Ok) { Note = r.Text; continue; }
            try
            {
                var page = ZonesCatalog.Read(r.Data);
                if (page.Page != requestedPage) { Note = "The zone list changed. Refresh it again."; continue; }
                incomingZones.AddRange(page.Zones); incomingGroups.AddRange(page.Groups);
                AvailableRules = page.AvailableRules; Room = page.Room; RoomReason = page.RoomReason;
                if (page.More && requestedPage < 255)
                {
                    requestedPage++;
                    if (session.Grant.Admin) RequestPage(session, now);
                    else { pageQueued = true; nextPageAt = now + 1100; }
                }
                else
                { HasCatalogue = true; Zones = incomingZones.DistinctBy(z => (z.Owner, z.Key)).ToArray(); Groups = incomingGroups.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(); Note = page.Note; nextRefresh = now + 5000; }
            }
            catch (Exception e) when (e is System.Text.Json.JsonException or InvalidDataException or ArgumentException)
            { Note = "The zone list couldn't be read. Update Kiln Shaper or refresh it."; }
        }
    }
    public void Pick(ZoneEntry zone)
    {
        Key = zone.Key; Name = zone.DisplayName; Editing = true; Source = "existing"; Rules = zone.Zone.Rules;
        ExemptGroups.Clear(); ExemptGroups.UnionWith(zone.Zone.Exempt.Groups);
        Fallback = zone.Zone.RespawnFallback is { } p ? FormattableString.Invariant($"{p.X:R},{p.Y:R},{p.Z:R}") : null;
    }
    public void New()
    { Key = "area-" + Guid.NewGuid().ToString("N"); Name = "New area"; Editing = false; Source = "selection"; Rules = ZoneRules.None; ExemptGroups.Clear(); Fallback = null; }
    public PanelDraft Draft(bool remove = false)
    {
        var args = RuleArgs().Set("action", remove ? "remove" : Editing ? "edit" : "set").Set("key", Key).Set("name", Name).Set("source", Source);
        return new("zone", Parameters: args.Items.ToDictionary(x => x.Key, x => x.Value));
    }
    public PanelDraft AltarDraft(bool restore = false)
    {
        var args = new ShaperArgs().Set("action", restore ? "remove" : "set").Set("uncounted", Uncounted)
            .Set("hidden", Hidden).Set("noTeleport", NoTeleport).Set("groups", string.Join(';', ExemptGroups));
        return new("altar", Parameters: args.Items.ToDictionary(x => x.Key, x => x.Value));
    }
    private ShaperArgs RuleArgs() => new ShaperArgs().Set("noBuilding", Rules.HasFlag(ZoneRules.NoBuilding))
        .Set("noTerraforming", Rules.HasFlag(ZoneRules.NoTerraforming)).Set("noGlider", Rules.HasFlag(ZoneRules.NoGlider))
        .Set("noRespawn", Rules.HasFlag(ZoneRules.NoRespawn)).Set("visitorsOnly", Rules.HasFlag(ZoneRules.VisitorsOnly))
        .Set("groups", string.Join(';', ExemptGroups)).Set("fallback", Fallback ?? "");
    public void ChoosePosition(IShaperSession session) => positionRequest = session.Send("zone.position");
    public void Clear()
    {
        HasCatalogue = false; pending = positionRequest = 0; requestedPage = 0; nextRefresh = 0; pageQueued = false; nextPageAt = 0; Zones = []; Groups = []; Room = null; RoomReason = null; AvailableRules = ZoneRules.None;
        incomingZones.Clear(); incomingGroups.Clear(); while (replies.TryDequeue(out _)) { }
        New(); Uncounted = Hidden = NoTeleport = false; Note = "Refresh the zone list to see this world's rules and groups.";
    }
}

public sealed class ZonesPanelTab : IShaperPanelTab
{
    public ShaperTabs Tab => ShaperTabs.Zones;
    private int page, rulesPage;
    public string Title => "Zones";
    public int Order => ShaperPanelTabs.Order(Tab);
    public void Build(ShaperPanelContext context)
    {
        if (context.Container is not PanelTabContainer c) return;
        var session = context.Session;
        if (!session.Connected || !session.Grant.CanUse || (session.Grant.Tabs & ShaperTabs.Zones) == 0)
        { PanelLayout.Note(c.Draw, "Ask an admin for access to zones."); return; }
        var model = ZonesViewModel.For(session);
        lock (model.Gate)
        {
            var ui = c.Draw; var kit = c.Kit;
            bool compact = PanelChromeLayout.Compact(c.Area.Height, kit.Scale);
            TabCardControls.Pages(ui, kit, "zones.pages", TabCardControls.ZonePages, ref page);
            if (page == 0)
            {
                if (Button(ui, kit, "preview", model.Editing ? "Preview zone changes" : "Preview new zone")) c.Preview(model.Draft());
                if (model.Editing && BesideButton(ui, kit, "remove", "Preview removal")) c.Preview(model.Draft(remove: true));
            }
            if (page == 2)
            {
                if (Button(ui, kit, "altarPreview", "Preview altar changes")) c.Preview(model.AltarDraft());
                if (BesideButton(ui, kit, "altarRestore", "Preview normal altar")) c.Preview(model.AltarDraft(restore: true));
            }
            PanelLayout.Note(ui, ZonesText.NoUndo);
            if (!compact || page != 0)
            {
                if (Button(ui, kit, "refresh", "Refresh zones")) model.Refresh(session, Environment.TickCount64, true);
            }
            if (BesideButton(ui, kit, "new", "New zone")) { model.New(); page = 0; c.Drop(); }
            if (model.Note.Length > 0) PanelLayout.Note(ui, model.Note);
            if (page == 1)
            {
                ui.SectionDivider("Zones in this world");
                PanelLayout.Note(ui, ZonesText.Overlap);
                if (model.Zones.Count == 0 && model.HasCatalogue && !model.Loading) PanelLayout.Note(ui, "No zones yet. Choose New zone to protect an area.");
                foreach (var z in model.Zones)
                {
                    bool own = z.Owner == "kiln-shaper";
                    if (Button(ui, kit, "pick." + z.Owner + "." + z.Key, z.DisplayName + (own ? "" : " · another mod"), model.Editing && z.Key == model.Key && own, !own))
                    { model.Pick(z); page = 0; c.Drop(); }
                    if (BesideButton(ui, kit, "jump." + z.Owner + "." + z.Key, "Jump to", disabled: !own || !z.Active)) session.Send("zone.jump", new ShaperArgs().Set("key", z.Key));
                    PanelLayout.Note(ui, ZonesText.Rules(z.Zone.Rules) + (!z.Active ? " · not active" : z.Enforced != z.Zone.Rules ? " · some rules are waiting" : ""));
                    if (!own) PanelLayout.Note(ui, "This zone belongs to another mod. Change it through that mod.");
                    if (!string.IsNullOrWhiteSpace(z.Reason)) PanelLayout.Note(ui, z.Reason);
                }
            }
            if (page == 0)
            {
                if (compact) TabCardControls.Pages(ui, kit, "zones.rules-pages", ["Area & name", "Rules", "Allowed groups"], ref rulesPage);
                if (!compact || rulesPage == 0)
                {
                    if (!compact) PanelLayout.Note(ui, "Enter saves the preview; Esc drops it. Changing a choice drops an older preview.");
                    ui.SectionDivider(model.Editing ? "Edit " + model.Name : "Create a zone");
                    string name = model.Name;
                    if (ui.InputText("Zone name", ref name, 256)) { model.Rename(name); c.Drop(); }
                    if (model.Editing && Button(ui, kit, "existing", "Keep this zone's area", model.Source == "existing")) { model.Source = "existing"; c.Drop(); }
                    if (Button(ui, kit, "selection", "Use current selection", model.Source == "selection")) { model.Source = "selection"; c.Drop(); }
                    if (BesideButton(ui, kit, "altar", "Follow aimed Flame Altar", model.Source == "altar")) { model.Source = "altar"; c.Drop(); }
                    PanelLayout.Note(ui, "Selections can be boxes, round balls or round columns. Oval and outline selections aren't zones.");
                }
                if (!compact || rulesPage == 1)
                {
                    const ZoneRules allRules = ZoneRules.NoBuilding | ZoneRules.NoTerraforming | ZoneRules.NoGlider | ZoneRules.NoRespawn | ZoneRules.VisitorsOnly;
                    int ruleIndex = 0;
                    foreach (var (bit, label) in new[] { (ZoneRules.NoBuilding, "No building or dismantling"), (ZoneRules.NoTerraforming, "No ground changes"),
                        (ZoneRules.NoGlider, "No gliding"), (ZoneRules.NoRespawn, "No respawning here"), (ZoneRules.VisitorsOnly, "Visitors can't take things") })
                    {
                        if (compact && ruleIndex++ % 2 == 1) ui.SameLine(0, kit.U(16));
                        bool value = model.Rules.HasFlag(bit);
                        // Existing rules remain switchable off even while their mechanism is unavailable.
                        if (ui.Toggle(label, ref value, new() { Disabled = !value && (model.AvailableRules & bit) == 0 }))
                        { model.Rules = value ? model.Rules | bit : model.Rules & ~bit; c.Drop(); }
                        if (!compact && !value && (model.AvailableRules & bit) == 0)
                            PanelLayout.Note(ui, model.Loading || !model.HasCatalogue ? "Checking this rule…" : "This rule is unavailable on this server.");
                    }
                    if (compact)
                    {
                        if (model.Loading || !model.HasCatalogue) PanelLayout.Note(ui, "Checking rules…");
                        else if ((model.AvailableRules & allRules) != allRules)
                            PanelLayout.Note(ui, "Some rules are unavailable on this server; their switches are disabled.");
                    }
                }
                if (!compact || rulesPage == 2)
                {
                    ui.SectionDivider("Groups allowed to ignore these rules");
                    PanelLayout.Note(ui, "The host is always allowed. Pick any other groups here.");
                    if (model.Groups.Count == 0 && model.ExemptGroups.Count == 0) PanelLayout.Note(ui, model.Loading ? "Loading groups…" : "No permission groups to choose. The host is still allowed.");
                    foreach (string group in model.Groups.Concat(model.ExemptGroups).Distinct(StringComparer.OrdinalIgnoreCase).ToArray())
                    {
                        bool selected = model.ExemptGroups.Contains(group);
                        if (ui.Toggle(group + "##exempt." + group, ref selected))
                        { if (selected) model.ExemptGroups.Add(group); else model.ExemptGroups.Remove(group); c.Drop(); }
                    }
                    if (model.Rules.HasFlag(ZoneRules.NoRespawn))
                    {
                        PanelLayout.Note(ui, "Respawn uses the player's last allowed point first. A fallback is used when there isn't one.");
                        PanelLayout.Note(ui, model.Fallback is null ? "No fallback chosen. A first respawn here may not be moved." : "Fallback: " + model.Fallback);
                        if (Button(ui, kit, "fallback", "Use where I'm standing")) { model.ChoosePosition(session); c.Drop(); }
                        if (BesideButton(ui, kit, "clearFallback", "Clear fallback")) { model.Fallback = null; c.Drop(); }
                    }
                }
            }
            if (page == 2)
            {
                ui.SectionDivider("Architect Flame Altar");
                PanelLayout.Note(ui, "Aim at a Flame Altar. These switches replace its current choices; they use the exempt groups on the Zone rules page.");
                PanelLayout.Note(ui, "Allowed groups: " + (model.ExemptGroups.Count == 0 ? "host only" : "host, " + string.Join(", ", model.ExemptGroups)));
                PanelLayout.Note(ui, ZonesText.Room(model.Room, model.RoomReason));
                if (ui.Toggle("Exclude from base count", ref model.Uncounted)) c.Drop();
                if (ui.Toggle("Hide from other players", ref model.Hidden)) c.Drop();
                if (ui.Toggle("Disable fast travel", ref model.NoTeleport)) c.Drop();
                PanelLayout.Note(ui, "Hiding an altar doesn't remove it from players who have already seen it until they leave its range or join again.");
            }
        }
    }
    private static bool Button(UiDraw ui, UiKit kit, string id, string label, bool selected = false, bool disabled = false) =>
        PanelLayout.Button(ui, kit, label + "##zones." + id, UiButtonKind.Secondary, true, selected, disabled);

    /// <summary>A button beside the last one when it fits in the card, else under it.</summary>
    private static bool BesideButton(UiDraw ui, UiKit kit, string id, string label, bool selected = false, bool disabled = false) =>
        PanelLayout.Button(ui, kit, label + "##zones." + id, UiButtonKind.Secondary, true, selected, disabled, beside: true);
}
