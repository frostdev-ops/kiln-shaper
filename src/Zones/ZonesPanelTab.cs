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
    private string note = ShaperLocale.Get("zones.panel.start");
    public string Note { get => note; private set { note = value; Listed = false; } }
    /// <summary><see cref="Note"/> only says that the list is there: nothing the other pages need to say.</summary>
    public bool Listed { get; private set; }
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
        // asked for again every few seconds: only the first time is worth saying
        else if (now >= jumpNoteUntil && !(HasCatalogue && Listed)) Note = ShaperLocale.Get("zones.panel.loading");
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
                { HasCatalogue = true; Zones = incomingZones.DistinctBy(z => (z.Owner, z.Key)).ToArray(); Groups = incomingGroups.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(); if (now >= jumpNoteUntil) { Note = page.Note; Listed = true; } nextRefresh = now + 5000; }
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
    private int page;
    private readonly BlueprintTexts entries = new();
    public string Title => ShaperLocale.Get("zones.panel.title");
    public int Order => ShaperPanelTabs.Order(Tab);

    /// <summary>The rules' switches, two in a row, in this order.</summary>
    internal static readonly (ZoneRules Bit, string Key)[] Rules =
    [
        (ZoneRules.NoBuilding, "zones.panel.rules.no_building"), (ZoneRules.NoTerraforming, "zones.panel.rules.no_terraforming"),
        (ZoneRules.NoGlider, "zones.panel.rules.no_glider"), (ZoneRules.NoRespawn, "zones.panel.rules.no_respawn"),
        (ZoneRules.VisitorsOnly, "zones.panel.rules.visitors_only"),
    ];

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
            using var look = CardRows.Begin(ui, kit);
            CardRows.Pages(ui, kit, "zones.pages", TabCardControls.ZonePages, ref page);
            switch (page)
            {
                case 0: Zone(c, session, model); break;
                case 1: World(c, session, model); break;
                default: Altar(c, model); break;
            }
        }
    }

    // One zone: where, which rules, who may ignore them. Its buttons are in the foot, with what can't be taken back over them.
    private static void Zone(PanelTabContainer c, IShaperSession session, ZonesViewModel model)
    {
        var ui = c.Draw; var kit = c.Kit;
        string name = model.Name, called = ShaperLocale.Get("zones.panel.name");
        CardRows.Label(ui, kit, called, over: false, CardRows.Column(kit, "zones.name.column", [called]), field: true);
        string another = ShaperLocale.Get("zones.panel.new") + "##zones.new";
        float room = CardRows.Room(ui, kit), left = model.Editing ? room - CardRows.ButtonUnits(kit, another) - CardRowRules.GapUnits - 2 : room;
        if (ui.TextBox("##zones.name", ref name, "", 256, new() { Width = left >= 150 ? left : room })) { model.Rename(name); c.Drop(); }
        if (model.Editing && CardRows.Button(ui, kit, another, beside: true)) { model.New(); c.Drop(); }
        string marked = ShaperLocale.Get("zones.panel.use_selection"), altar = ShaperLocale.Get("zones.panel.follow_altar");
        int first = model.Editing ? 1 : 0;
        int source = model.Editing
            ? CardRows.Choice(ui, kit, "zones.source.edit", "", [ShaperLocale.Get("zones.panel.keep_area"), marked, altar], model.Source == "existing" ? 0 : model.Source == "selection" ? 1 : 2)
            : CardRows.Choice(ui, kit, "zones.source", "", [marked, altar], model.Source == "selection" ? 0 : 1);
        if (source >= 0) { model.Source = source < first ? "existing" : source == first ? "selection" : "altar"; c.Drop(); }
        // a box is always one: the shapes are explained to who marked another
        if (model.Source == "selection" && session.Selection.Selection is { Shape: not Selections.SelectionShape.Cuboid }) CardRows.Note(ui, kit, ShaperLocale.Get("zones.panel.shapes_note"));
        CardRows.Heading(ui, kit, ShaperLocale.Get("zones.panel.pages.rules"));
        bool missing = false;
        for (int i = 0; i < Rules.Length; i++)
        {
            var (bit, key) = Rules[i];
            bool value = model.Rules.HasFlag(bit), there = (model.AvailableRules & bit) != 0;
            missing |= !there;
            // Existing rules remain switchable off even while their mechanism is unavailable.
            if (CardRows.Switch(ui, kit, ShaperLocale.Get(key) + "##zones.rule." + bit, ref value, disabled: !value && !there, beside: i > 0)) // text-keys: zones.panel.rules.*
            { model.Rules = value ? model.Rules | bit : model.Rules & ~bit; c.Drop(); }
        }
        if (missing) CardRows.Note(ui, kit, model.Loading || !model.HasCatalogue ? ShaperLocale.Get("zones.panel.checking_rules") : ShaperLocale.Get("zones.panel.some_unavailable"));
        if (model.Rules.HasFlag(ZoneRules.NoRespawn))
        {
            CardRows.Note(ui, kit, ShaperLocale.Get("zones.panel.respawn_note"));
            if (CardRows.Button(ui, kit, ShaperLocale.Get("zones.panel.use_position") + "##zones.fallback")) { model.ChoosePosition(session); c.Drop(); }
            if (model.Fallback is not null && CardRows.Button(ui, kit, ShaperLocale.Get("zones.panel.clear_fallback") + "##zones.clearFallback", beside: true)) { model.Fallback = null; c.Drop(); }
            CardRows.Say(ui, kit, model.Fallback is null ? ShaperLocale.Get("zones.panel.no_fallback") : ShaperLocale.Get("zones.panel.fallback", Place(model.Fallback)));
        }
        CardRows.Heading(ui, kit, ShaperLocale.Get("zones.panel.groups"));
        CardRows.Note(ui, kit, ShaperLocale.Get("zones.panel.host_allowed"));
        if (model.Groups.Count == 0 && model.ExemptGroups.Count == 0) CardRows.Note(ui, kit, model.Loading ? ShaperLocale.Get("zones.panel.loading_groups") : ShaperLocale.Get("zones.panel.no_groups"));
        bool next = false;
        foreach (string group in model.Groups.Concat(model.ExemptGroups).Distinct(StringComparer.OrdinalIgnoreCase).ToArray())
        {
            bool selected = model.ExemptGroups.Contains(group);
            if (CardRows.Switch(ui, kit, group + "##exempt." + group, ref selected, beside: next))
            { if (selected) model.ExemptGroups.Add(group); else model.ExemptGroups.Remove(group); c.Drop(); }
            next = true;
        }
        string? why = model.Source == "selection" && session.Selection.Selection is null ? ShaperLocale.Get("panel.enter.mark_area") : null;
        if (c.Foot.Press((model.Editing ? ShaperLocale.Get("zones.panel.preview_changes") : ShaperLocale.Get("zones.panel.preview_new")) + "##zones.preview", why)) c.Preview(model.Draft());
        if (model.Editing && c.Foot.Press(ShaperLocale.Get("zones.panel.preview_removal") + "##zones.remove", kind: UiButtonKind.Destructive)) c.Preview(model.Draft(remove: true));
        Before(c.Foot, model, ZonesText.NoUndo);
    }

    private void World(PanelTabContainer c, IShaperSession session, ZonesViewModel model)
    {
        var ui = c.Draw; var kit = c.Kit;
        c.Foot.NoUndo();
        if (CardRows.Button(ui, kit, ShaperLocale.Get("zones.panel.new") + "##zones.new")) { model.New(); page = 0; c.Drop(); }
        if (CardRows.Button(ui, kit, ShaperLocale.Get("zones.panel.refresh") + "##zones.refresh", beside: true)) model.Refresh(session, Environment.TickCount64, true);
        CardRows.Say(ui, kit, model.Note);
        CardRows.Note(ui, kit, ZonesText.Overlap);
        if (model.Zones.Count == 0 && model.HasCatalogue && !model.Loading) CardRows.Note(ui, kit, ShaperLocale.Get("zones.panel.none"));
        string edit = ShaperLocale.Get("chests.panel.edit"), jump = ShaperLocale.Get("zones.panel.jump");
        float buttons = CardRows.ButtonUnits(kit, edit) + CardRows.ButtonUnits(kit, jump) + 2 * CardRowRules.GapUnits;
        entries.Begin(kit);
        foreach (var z in model.Zones)
        {
            bool own = z.Owner == "kiln-shaper";
            string rules = ZonesText.Rules(z.Zone.Rules);
            CardRows.Entry(ui, kit, entries, own ? z.DisplayName : ShaperLocale.Get("zones.panel.other_mod_name", z.DisplayName),
                !z.Active ? ShaperLocale.Get("zones.panel.rules_inactive", rules) : z.Enforced != z.Zone.Rules ? ShaperLocale.Get("zones.panel.rules_waiting", rules) : rules,
                Math.Max(120, CardRows.Room(ui, kit) - buttons));
            string id = z.Owner + "." + z.Key;
            if (CardRows.Button(ui, kit, edit + "##zones.pick." + id, selected: own && model.Editing && z.Key == model.Key, disabled: !own)) { model.Pick(z); page = 0; c.Drop(); }
            if (CardRows.Button(ui, kit, jump + "##zones.jump." + id, disabled: !own || !z.Active, beside: true)) session.Send("zone.jump", new ShaperArgs().Set("key", z.Key));
            if (!own) CardRows.Note(ui, kit, ShaperLocale.Get("zones.panel.other_mod"));
            CardRows.Note(ui, kit, z.Reason);
        }
    }

    private static void Altar(PanelTabContainer c, ZonesViewModel model)
    {
        var ui = c.Draw; var kit = c.Kit;
        CardRows.Note(ui, kit, ShaperLocale.Get("zones.panel.altar.aim"));
        if (CardRows.Switch(ui, kit, ShaperLocale.Get("zones.panel.altar.uncounted") + "##zones.uncounted", ref model.Uncounted)) c.Drop();
        CardRows.Note(ui, kit, ZonesText.Room(model.Room, model.RoomReason));
        if (CardRows.Switch(ui, kit, ShaperLocale.Get("zones.panel.altar.hidden") + "##zones.hidden", ref model.Hidden)) c.Drop();
        CardRows.Note(ui, kit, ShaperLocale.Get("zones.panel.altar.hiding_note"));
        if (CardRows.Switch(ui, kit, ShaperLocale.Get("zones.panel.altar.no_teleport") + "##zones.noTeleport", ref model.NoTeleport)) c.Drop();
        CardRows.Note(ui, kit, model.ExemptGroups.Count == 0 ? ShaperLocale.Get("zones.panel.altar.host_only")
            : ShaperLocale.Get("zones.panel.altar.groups", string.Join(", ", model.ExemptGroups)));
        if (c.Foot.Press(ShaperLocale.Get("zones.panel.preview_altar") + "##zones.altarPreview")) c.Preview(model.AltarDraft());
        if (c.Foot.Press(ShaperLocale.Get("zones.panel.preview_normal_altar") + "##zones.altarRestore", kind: UiButtonKind.Secondary)) c.Preview(model.AltarDraft(restore: true));
        Before(c.Foot, model, ZonesText.AltarNoUndo);
    }

    /// <summary>What to know before the first try, over the buttons: that nothing here can be undone, or what the server just said.</summary>
    private static void Before(PageFoot foot, ZonesViewModel model, string noUndo)
    {
        foot.NoUndo();
        foot.Say(noUndo);
        if (!model.Listed && model.HasCatalogue) foot.Say(model.Note);
    }

    /// <summary>A stored point ("12.5,40,-7.25") in whole metres for reading.</summary>
    internal static string Place(string point)
    {
        string[] parts = point.Split(',');
        for (int i = 0; i < parts.Length; i++)
            if (double.TryParse(parts[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double n))
                parts[i] = Math.Round(n).ToString("0", System.Globalization.CultureInfo.InvariantCulture);
        return string.Join(", ", parts);
    }
}
