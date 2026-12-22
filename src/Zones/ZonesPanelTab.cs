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
    public string Note { get; private set; } = ShaperLocale.Get("zones.panel.start");
    public string Key { get; private set; } = "area-" + Guid.NewGuid().ToString("N");
    public string Name { get; private set; } = ShaperLocale.Get("zones.panel.new_name");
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
    private long nextRefresh, deadline, nextPageAt, jumpNoteUntil;
    private bool pageQueued;
    private readonly List<ZoneEntry> incomingZones = [];
    private readonly List<string> incomingGroups = [];
    private readonly ConcurrentQueue<object> replies = new();
    private long seen;

    /// <summary>The Zones tab drew this frame.</summary>
    public void Seen(long now) => seen = Math.Max(1, now);

    /// <summary>Someone looks at the zones now: an admin in Shaper mode (they are drawn in the world), or the open tab.
    /// Nobody else needs the list asked for every few seconds.</summary>
    public bool Watched(bool admin, bool mode, long now) => mode && (admin || seen != 0 && now - seen < 500);

    public void Enqueue(ShaperResult result) => replies.Enqueue(result);
    public void Enqueue(ShaperRefusal refusal) => replies.Enqueue(refusal);
    public void Refresh(IShaperSession session, long now, bool force = false)
    {
        if (!session.Connected || !session.Grant.CanUse || (session.Grant.Tabs & ShaperTabs.Zones) == 0) { Clear(); return; }
        if (pending != 0 && now > deadline) { pending = 0; Note = ShaperLocale.Get("zones.panel.timeout"); }
        if (pageQueued)
        { if (now >= nextPageAt) { pageQueued = false; RequestPage(session, now); } return; }
        if (force) jumpNoteUntil = 0;
        if (pending != 0 || (!force && now < nextRefresh)) return;
        incomingZones.Clear(); incomingGroups.Clear(); requestedPage = 0;
        RequestPage(session, now); nextRefresh = now + 5_000;
    }
    private void RequestPage(IShaperSession session, long now)
    {
        pending = session.Send("zone.list", new ShaperArgs().Set("page", requestedPage)); deadline = now + 10_000;
        if (pending == 0) Note = ShaperLocale.Get("zones.panel.no_server");
        else if (now >= jumpNoteUntil) Note = ShaperLocale.Get("zones.panel.loading");
    }
    // The list is asked for again every few seconds; its "loading" and count don't take a jump's answer away at once.
    private void Jumped(string text, long now) { Note = text; jumpNoteUntil = now + 6_000; }
    public void ReadReplies(IShaperSession session, long now)
    {
        while (replies.TryDequeue(out var value))
        {
            if (value is ShaperRefusal f)
            { if (f.Op == "zone.jump") Jumped(f.Text, now); if (f.Id == pending) { pending = 0; Note = f.Text; } if (f.Id == positionRequest) { positionRequest = 0; Note = f.Text; } continue; }
            if (value is not ShaperResult r) continue;
            if (positionRequest != 0 && r.Id == positionRequest)
            { positionRequest = 0; if (r.Ok) Fallback = r.Data.Get("zones.fallback"); Note = r.Text; continue; }
            // The panel shows only its own previews' answers: say here where the jump went, or why it didn't.
            if (r.Op == "zone.jump") { Jumped(r.Text, now); continue; }
            if (r.Id != pending || r.Op != "zone.list") continue;
            pending = 0;
            if (!r.Ok) { Note = r.Text; continue; }
            try
            {
                var page = ZonesCatalog.Read(r.Data);
                if (page.Page != requestedPage) { Note = ShaperLocale.Get("zones.panel.changed"); continue; }
                incomingZones.AddRange(page.Zones); incomingGroups.AddRange(page.Groups);
                AvailableRules = page.AvailableRules; Room = page.Room; RoomReason = page.RoomReason;
                if (page.More && requestedPage < 255)
                {
                    requestedPage++;
                    if (session.Grant.Admin) RequestPage(session, now);
                    else { pageQueued = true; nextPageAt = now + 1100; }
                }
                else
                { HasCatalogue = true; Zones = incomingZones.DistinctBy(z => (z.Owner, z.Key)).ToArray(); Groups = incomingGroups.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(); if (now >= jumpNoteUntil) Note = page.Note; nextRefresh = now + 5000; }
            }
            catch (Exception e) when (e is System.Text.Json.JsonException or InvalidDataException or ArgumentException)
            { Note = ShaperLocale.Get("zones.panel.unreadable"); }
        }
    }
    public void Pick(ZoneEntry zone)
    {
        Key = zone.Key; Name = zone.DisplayName; Editing = true; Source = "existing"; Rules = zone.Zone.Rules;
        ExemptGroups.Clear(); ExemptGroups.UnionWith(zone.Zone.Exempt.Groups);
        Fallback = zone.Zone.RespawnFallback is { } p ? FormattableString.Invariant($"{p.X:R},{p.Y:R},{p.Z:R}") : null;
    }
    public void New()
    { Key = "area-" + Guid.NewGuid().ToString("N"); Name = ShaperLocale.Get("zones.panel.new_name"); Editing = false; Source = "selection"; Rules = ZoneRules.None; ExemptGroups.Clear(); Fallback = null; }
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
    public void ChoosePosition(IShaperSession session)
    {
        positionRequest = session.Send("zone.position");
        if (positionRequest == 0) Note = ShaperLocale.Get("zones.panel.no_server");
    }
    public void Clear()
    {
        HasCatalogue = false; pending = positionRequest = 0; requestedPage = 0; nextRefresh = jumpNoteUntil = 0; pageQueued = false; nextPageAt = 0; Zones = []; Groups = []; Room = null; RoomReason = null; AvailableRules = ZoneRules.None;
        incomingZones.Clear(); incomingGroups.Clear(); while (replies.TryDequeue(out _)) { }
        New(); Uncounted = Hidden = NoTeleport = false; Note = ShaperLocale.Get("zones.panel.start");
    }
}

public sealed class ZonesPanelTab : IShaperPanelTab
{
    public ShaperTabs Tab => ShaperTabs.Zones;
    private int page, rulesPage;
    public string Title => ShaperLocale.Get("zones.panel.title");
    public int Order => ShaperPanelTabs.Order(Tab);
    public void Build(ShaperPanelContext context)
    {
        if (context.Container is not PanelTabContainer c) return;
        var session = context.Session;
        if (!session.Connected || !session.Grant.CanUse || (session.Grant.Tabs & ShaperTabs.Zones) == 0)
        { PanelLayout.Note(c.Draw, ShaperLocale.Get("zones.panel.no_access")); return; }
        var model = ZonesViewModel.For(session);
        lock (model.Gate)
        {
            model.Seen(Environment.TickCount64);
            var ui = c.Draw; var kit = c.Kit;
            bool compact = PanelChromeLayout.Compact(c.Area.Height, kit.Scale);
            TabCardControls.Pages(ui, kit, "zones.pages", TabCardControls.ZonePages, ref page);
            if (page == 0)
            {
                if (Button(ui, kit, "preview", model.Editing ? ShaperLocale.Get("zones.panel.preview_changes") : ShaperLocale.Get("zones.panel.preview_new"))) c.Preview(model.Draft());
                if (model.Editing && BesideButton(ui, kit, "remove", ShaperLocale.Get("zones.panel.preview_removal"))) c.Preview(model.Draft(remove: true));
            }
            if (page == 2)
            {
                if (Button(ui, kit, "altarPreview", ShaperLocale.Get("zones.panel.preview_altar"))) c.Preview(model.AltarDraft());
                if (BesideButton(ui, kit, "altarRestore", ShaperLocale.Get("zones.panel.preview_normal_altar"))) c.Preview(model.AltarDraft(restore: true));
            }
            PanelLayout.Note(ui, ZonesText.NoUndo);
            if (!compact || page != 0)
            {
                if (Button(ui, kit, "refresh", ShaperLocale.Get("zones.panel.refresh"))) model.Refresh(session, Environment.TickCount64, true);
            }
            if (BesideButton(ui, kit, "new", ShaperLocale.Get("zones.panel.new"))) { model.New(); page = 0; c.Drop(); }
            if (model.Note.Length > 0) PanelLayout.Note(ui, model.Note);
            if (page == 1)
            {
                ui.SectionDivider(ShaperLocale.Get("zones.panel.in_world"));
                PanelLayout.Note(ui, ZonesText.Overlap);
                if (model.Zones.Count == 0 && model.HasCatalogue && !model.Loading) PanelLayout.Note(ui, ShaperLocale.Get("zones.panel.none"));
                foreach (var z in model.Zones)
                {
                    bool own = z.Owner == "kiln-shaper";
                    if (Button(ui, kit, "pick." + z.Owner + "." + z.Key, own ? z.DisplayName : ShaperLocale.Get("zones.panel.other_mod_name", z.DisplayName), model.Editing && z.Key == model.Key && own, !own))
                    { model.Pick(z); page = 0; c.Drop(); }
                    if (BesideButton(ui, kit, "jump." + z.Owner + "." + z.Key, ShaperLocale.Get("zones.panel.jump"), disabled: !own || !z.Active)) session.Send("zone.jump", new ShaperArgs().Set("key", z.Key));
                    string rules = ZonesText.Rules(z.Zone.Rules);
                    PanelLayout.Note(ui, !z.Active ? ShaperLocale.Get("zones.panel.rules_inactive", rules) : z.Enforced != z.Zone.Rules ? ShaperLocale.Get("zones.panel.rules_waiting", rules) : rules);
                    if (!own) PanelLayout.Note(ui, ShaperLocale.Get("zones.panel.other_mod"));
                    if (!string.IsNullOrWhiteSpace(z.Reason)) PanelLayout.Note(ui, z.Reason);
                }
            }
            if (page == 0)
            {
                if (compact) TabCardControls.Pages(ui, kit, "zones.rules-pages",
                    [ShaperLocale.Get("zones.panel.pages.area"), ShaperLocale.Get("zones.panel.pages.rules"), ShaperLocale.Get("zones.panel.pages.groups")], ref rulesPage);
                if (!compact || rulesPage == 0)
                {
                    if (!compact) PanelLayout.Note(ui, ShaperLocale.Get("zones.panel.enter_saves", ShaperLocale.Key("confirm"), ShaperLocale.Key("back")));
                    ui.SectionDivider(model.Editing ? ShaperLocale.Get("zones.panel.edit", model.Name) : ShaperLocale.Get("zones.panel.create"));
                    string name = model.Name;
                    if (ui.InputText(ShaperLocale.Get("zones.panel.name") + "##zones.name", ref name, 256)) { model.Rename(name); c.Drop(); }
                    if (model.Editing && Button(ui, kit, "existing", ShaperLocale.Get("zones.panel.keep_area"), model.Source == "existing")) { model.Source = "existing"; c.Drop(); }
                    if (Button(ui, kit, "selection", ShaperLocale.Get("zones.panel.use_selection"), model.Source == "selection")) { model.Source = "selection"; c.Drop(); }
                    if (BesideButton(ui, kit, "altar", ShaperLocale.Get("zones.panel.follow_altar"), model.Source == "altar")) { model.Source = "altar"; c.Drop(); }
                    PanelLayout.Note(ui, ShaperLocale.Get("zones.panel.shapes_note"));
                }
                if (!compact || rulesPage == 1)
                {
                    const ZoneRules allRules = ZoneRules.NoBuilding | ZoneRules.NoTerraforming | ZoneRules.NoGlider | ZoneRules.NoRespawn | ZoneRules.VisitorsOnly;
                    int ruleIndex = 0;
                    foreach (var (bit, label) in new[] { (ZoneRules.NoBuilding, ShaperLocale.Get("zones.panel.rules.no_building")), (ZoneRules.NoTerraforming, ShaperLocale.Get("zones.panel.rules.no_terraforming")),
                        (ZoneRules.NoGlider, ShaperLocale.Get("zones.panel.rules.no_glider")), (ZoneRules.NoRespawn, ShaperLocale.Get("zones.panel.rules.no_respawn")), (ZoneRules.VisitorsOnly, ShaperLocale.Get("zones.panel.rules.visitors_only")) })
                    {
                        if (compact && ruleIndex++ % 2 == 1) ui.SameLine(0, kit.U(16));
                        bool value = model.Rules.HasFlag(bit);
                        // Existing rules remain switchable off even while their mechanism is unavailable.
                        if (ui.Toggle(label + "##zones.rule." + bit, ref value, new() { Disabled = !value && (model.AvailableRules & bit) == 0 }))
                        { model.Rules = value ? model.Rules | bit : model.Rules & ~bit; c.Drop(); }
                        if (!compact && !value && (model.AvailableRules & bit) == 0)
                            PanelLayout.Note(ui, model.Loading || !model.HasCatalogue ? ShaperLocale.Get("zones.panel.checking_rule") : ShaperLocale.Get("zones.panel.rule_unavailable"));
                    }
                    if (compact)
                    {
                        if (model.Loading || !model.HasCatalogue) PanelLayout.Note(ui, ShaperLocale.Get("zones.panel.checking_rules"));
                        else if ((model.AvailableRules & allRules) != allRules)
                            PanelLayout.Note(ui, ShaperLocale.Get("zones.panel.some_unavailable"));
                    }
                }
                if (!compact || rulesPage == 2)
                {
                    ui.SectionDivider(ShaperLocale.Get("zones.panel.groups"));
                    PanelLayout.Note(ui, ShaperLocale.Get("zones.panel.host_allowed"));
                    if (model.Groups.Count == 0 && model.ExemptGroups.Count == 0) PanelLayout.Note(ui, model.Loading ? ShaperLocale.Get("zones.panel.loading_groups") : ShaperLocale.Get("zones.panel.no_groups"));
                    foreach (string group in model.Groups.Concat(model.ExemptGroups).Distinct(StringComparer.OrdinalIgnoreCase).ToArray())
                    {
                        bool selected = model.ExemptGroups.Contains(group);
                        if (ui.Toggle(group + "##exempt." + group, ref selected))
                        { if (selected) model.ExemptGroups.Add(group); else model.ExemptGroups.Remove(group); c.Drop(); }
                    }
                    if (model.Rules.HasFlag(ZoneRules.NoRespawn))
                    {
                        PanelLayout.Note(ui, ShaperLocale.Get("zones.panel.respawn_note"));
                        PanelLayout.Note(ui, model.Fallback is null ? ShaperLocale.Get("zones.panel.no_fallback") : ShaperLocale.Get("zones.panel.fallback", model.Fallback));
                        if (Button(ui, kit, "fallback", ShaperLocale.Get("zones.panel.use_position"))) { model.ChoosePosition(session); c.Drop(); }
                        if (BesideButton(ui, kit, "clearFallback", ShaperLocale.Get("zones.panel.clear_fallback"))) { model.Fallback = null; c.Drop(); }
                    }
                }
            }
            if (page == 2)
            {
                ui.SectionDivider(ShaperLocale.Get("zones.panel.altar.title"));
                PanelLayout.Note(ui, ShaperLocale.Get("zones.panel.altar.aim"));
                PanelLayout.Note(ui, model.ExemptGroups.Count == 0 ? ShaperLocale.Get("zones.panel.altar.host_only")
                    : ShaperLocale.Get("zones.panel.altar.groups", string.Join(", ", model.ExemptGroups)));
                PanelLayout.Note(ui, ZonesText.Room(model.Room, model.RoomReason));
                if (ui.Toggle(ShaperLocale.Get("zones.panel.altar.uncounted") + "##zones.uncounted", ref model.Uncounted)) c.Drop();
                if (ui.Toggle(ShaperLocale.Get("zones.panel.altar.hidden") + "##zones.hidden", ref model.Hidden)) c.Drop();
                if (ui.Toggle(ShaperLocale.Get("zones.panel.altar.no_teleport") + "##zones.noTeleport", ref model.NoTeleport)) c.Drop();
                PanelLayout.Note(ui, ShaperLocale.Get("zones.panel.altar.hiding_note"));
            }
        }
    }
    private static bool Button(UiDraw ui, UiKit kit, string id, string label, bool selected = false, bool disabled = false) =>
        PanelLayout.Button(ui, kit, label + "##zones." + id, UiButtonKind.Secondary, true, selected, disabled);

    /// <summary>A button beside the last one when it fits in the card, else under it.</summary>
    private static bool BesideButton(UiDraw ui, UiKit kit, string id, string label, bool selected = false, bool disabled = false) =>
        PanelLayout.Button(ui, kit, label + "##zones." + id, UiButtonKind.Secondary, true, selected, disabled, beside: true);
}
