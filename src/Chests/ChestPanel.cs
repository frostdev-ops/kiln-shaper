using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;

namespace KilnShaper.Chests;

public sealed record ChestPickerPage(IReadOnlyList<ChestPickerRow> Rows, int Page = 0, int Total = 0);

/// <summary>Client intent only. Requests are posted to the client thread; immutable snapshots cross into drawing.</summary>
public sealed class ChestPanelModel : IDisposable
{
    private readonly object gate = new();
    private readonly IShaperSession session;
    private readonly Action<Action> post;
    private readonly Dictionary<uint, Pending> pending = [];
    private readonly Dictionary<string, int> generations = [];
    private readonly Dictionary<string, ChestPickerPage> pickers = [];
    private readonly Dictionary<string, string> feedback = [];
    private ChestDraft draft = new();
    private IReadOnlyList<ChestListRow> chests = [];
    private uint selected;
    private string selectedName = "", said = "", message = ShaperLocale.Get("chests.panel.start");
    private int listPage, listTotal;
    private bool disposed, started;
    private static long nextSeed;
    private sealed record Pending(string Kind, int Generation);

    public ChestPanelModel(IShaperSession session, Action<Action>? post = null)
    {
        this.session = session;
        this.post = post ?? Kiln.Client.Post;
        session.Result += Result;
        session.Refusal += Refused;
        session.GrantChanged += GrantChanged;
    }

    public bool Allowed => session.Connected && session.Grant.CanUse && (session.Grant.Tabs & ShaperTabs.Chests) != 0;
    /// <summary>What Undo takes back, or that it is off here.</summary>
    public string UndoNote => ShaperPanel.UndoWorks(session.Grant) ? ShaperLocale.Get("chests.panel.undo_note") : ShaperLocale.Get("chests.undo_off");
    public ChestDraft Draft { get { lock (gate) return draft; } }
    public string Message { get { lock (gate) return message; } }
    /// <summary>What the last jump or edit came to; the lists say theirs with <see cref="LoadNote"/>.</summary>
    public string Said { get { lock (gate) return said; } }
    public uint Selected { get { lock (gate) return selected; } }
    public string SelectedName { get { lock (gate) return selectedName; } }
    public IReadOnlyList<ChestListRow> Chests { get { lock (gate) return chests; } }
    public int ListPage { get { lock (gate) return listPage; } }
    public int ListTotal { get { lock (gate) return listTotal; } }
    public void SetDraft(ChestDraft value) { lock (gate) draft = value; }
    internal void UpdateDraft(ChestDraft before, ChestDraft value)
    { lock (gate) if (ReferenceEquals(draft, before)) draft = value; }

    public void Start()
    {
        lock (gate)
        {
            if (started || disposed || !Allowed) return;
            started = true;
            message = ShaperLocale.Get("chests.panel.loading_all");
        }
        LoadPicker("looks", 0, ""); LoadPicker("loot", 0, ""); LoadPicker("items", 0, ""); Refresh(0);
    }

    public PanelDraft? Stage(string action, WorldPosition? aim, uint chest = 0)
    {
        lock (gate)
        {
            if (StageReason(action, aim, chest) is { } why) { message = why; return null; }
            var args = draft.ToArgs().Set("action", action);
            if (action is "place" or "apply" && aim is { } at)
                args.Set("x", at.X).Set("y", at.Y).Set("z", at.Z);
            else args.Set("chest", (long)(chest == 0 ? selected : chest));
            var frozen = new ReadOnlyDictionary<string, string>(args.Items.ToDictionary(p => p.Key, p => p.Value));
            return new("chest", session.Temporary, unchecked((ulong)Interlocked.Increment(ref nextSeed)), frozen);
        }
    }

    /// <summary>The same explanation disables the preview button and validates its draft. No client-side world writes.</summary>
    public string? StageReason(string action, WorldPosition? aim, uint chest = 0)
    {
        lock (gate)
        {
            if (disposed || !Allowed) return ShaperLocale.Get("chests.panel.no_access");
            if (action is not ("place" or "apply" or "edit" or "clear")) return ShaperLocale.Get("chests.panel.why.action");
            if (action is "place" or "apply")
            {
                if (aim is not { } at || !double.IsFinite(at.X) || !double.IsFinite(at.Y) || !double.IsFinite(at.Z))
                    return ShaperLocale.Get("chests.panel.why.aim", ShaperLocale.Key("settings"));
            }
            else if ((chest == 0 ? selected : chest) == 0) return ShaperLocale.Get("chests.panel.why.saved");
            if (action != "clear" && draft.Loot.Length == 0) return ShaperLocale.Get("chests.panel.why.loot");
            if (action == "place" && draft.Look.Length == 0) return ShaperLocale.Get("chests.panel.why.look");
            if (action == "place" && session.Temporary) return ShaperLocale.Get("chests.panel.why.temporary");
            return null;
        }
    }

    public string LoadNote(string kind)
    { lock (gate) return feedback.GetValueOrDefault(kind, ""); }

    public void LoadPicker(string kind, int page, string search)
    {
        if (kind is not ("looks" or "loot" or "items")) throw new ArgumentException("Unknown chest picker.", nameof(kind));
        Request(kind, "chest-catalog", new ShaperArgs().Set("kind", kind).Set("page", page).Set("search", search));
    }
    public ChestPickerPage Picker(string kind) { lock (gate) return pickers.GetValueOrDefault(kind) ?? new([]); }
    public void Refresh(int page) => Request("list", "chest-list", new ShaperArgs().Set("page", page));
    public void Edit(uint chest) => Request("edit", "chest-get", new ShaperArgs().Set("chest", (long)chest));
    public void Jump(uint chest) => Request("jump", "chest-jump", new ShaperArgs().Set("chest", (long)chest));

    private void Request(string kind, string op, ShaperArgs args)
    {
        int generation;
        lock (gate)
        {
            if (disposed || !Allowed) return;
            generation = generations.GetValueOrDefault(kind) + 1;
            generations[kind] = generation;
            feedback[kind] = ShaperLocale.Get("chests.panel.loading");
            // Superseded searches need no reply tracking. A slow server cannot grow this without bound.
            foreach (var id in pending.Where(p => p.Value.Kind == kind).Select(p => p.Key).ToArray()) pending.Remove(id);
        }
        post(() =>
        {
            lock (gate)
            {
                if (disposed || !Allowed || generations.GetValueOrDefault(kind) != generation) return;
                uint id = session.Send(op, args);
                if (id == 0) { feedback[kind] = message = ShaperLocale.Get("chests.panel.no_server"); return; }
                pending[id] = new(kind, generation);
            }
        });
    }

    private void Result(ShaperResult result)
    {
        lock (gate)
        {
            if (disposed || !pending.Remove(result.Id, out var request) || generations.GetValueOrDefault(request.Kind) != request.Generation) return;
            message = result.Text;
            if (request.Kind is "jump" or "edit") said = result.Text;
            feedback[request.Kind] = result.Ok ? "" : result.Text;
            if (!result.Ok || !Allowed) return;
            try
            {
                if (request.Kind is "looks" or "loot" or "items")
                    pickers[request.Kind] = new(ChestWire.ReadPage<ChestPickerRow>(result.Data), result.Data.GetInt("page"), result.Data.GetInt("total"));
                else if (request.Kind == "list")
                {
                    chests = ChestWire.ReadPage<ChestListRow>(result.Data);
                    listPage = result.Data.GetInt("page"); listTotal = result.Data.GetInt("total");
                }
                else if (request.Kind == "edit" && ChestDraft.TryRead(result.Data, out var values, out var error))
                {
                    draft = values!;
                    selected = (uint)result.Data.GetLong("chest");
                    selectedName = result.Data.GetString("name", ShaperLocale.Get("chests.panel.unnamed"));
                }
            }
            catch (Exception e) when (e is JsonException or InvalidDataException)
            { feedback[request.Kind] = message = ShaperLocale.Get("chests.panel.unreadable"); }
        }
    }
    private void Refused(ShaperRefusal refusal)
    {
        lock (gate)
            if (!disposed && pending.Remove(refusal.Id, out var request) && generations.GetValueOrDefault(request.Kind) == request.Generation)
            {
                feedback[request.Kind] = message = refusal.Text;
                if (request.Kind is "jump" or "edit") said = refusal.Text;
            }
    }
    private void GrantChanged(ShaperGrant grant)
    {
        lock (gate)
        {
            if (grant.CanUse && (grant.Tabs & ShaperTabs.Chests) != 0) return;
            pending.Clear(); generations.Clear(); pickers.Clear(); feedback.Clear(); chests = []; draft = new(); selected = 0;
            selectedName = ""; started = false; message = ShaperLocale.Get("chests.panel.no_access");
        }
    }
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true; pending.Clear();
            session.Result -= Result; session.Refusal -= Refused; session.GrantChanged -= GrantChanged;
        }
    }
}

public enum ChestRefillUnit { Once, Minutes, Hours }

/// <summary>The refill wait in plain units: minutes up to a day, then hours up to 30 days. Pure, for the panel.</summary>
public static class ChestRefill
{
    private const int Minute = 60, Hour = 3600, Day = 86400;

    /// <summary>Minutes up to a day, hours above it; zero is "once".</summary>
    public static ChestRefillUnit UnitOf(int seconds) => seconds <= 0 ? ChestRefillUnit.Once
        : seconds <= Day ? ChestRefillUnit.Minutes : ChestRefillUnit.Hours;

    /// <summary>The slider's range in the unit: 1..1440 minutes, 1..720 hours (30 days, the server's limit).</summary>
    public static (int Min, int Max) Range(ChestRefillUnit unit) => unit switch
    {
        ChestRefillUnit.Minutes => (1, Day / Minute),
        ChestRefillUnit.Hours => (1, 30 * Day / Hour),
        _ => (0, 0),
    };

    /// <summary>The wait in the unit, rounded and kept in range. From "once" it starts at an hour.</summary>
    public static int AmountOf(int seconds, ChestRefillUnit unit)
    {
        if (unit == ChestRefillUnit.Once) return 0;
        if (seconds <= 0) return unit == ChestRefillUnit.Minutes ? 60 : 1;
        var (min, max) = Range(unit);
        double per = unit == ChestRefillUnit.Minutes ? Minute : Hour;
        return (int)Math.Clamp(Math.Round(seconds / per, MidpointRounding.AwayFromZero), min, max);
    }

    /// <summary>Seconds for an amount of the unit, kept in range.</summary>
    public static int Seconds(ChestRefillUnit unit, int amount)
    {
        if (unit == ChestRefillUnit.Once) return 0;
        var (min, max) = Range(unit);
        return Math.Clamp(amount, min, max) * (unit == ChestRefillUnit.Minutes ? Minute : Hour);
    }

    /// <summary>"Refills every 2 hours 30 minutes." Days only above a day; seconds only when a policy has them. In the game's
    /// language (<c>chests.refill.*</c>).</summary>
    public static string Describe(int seconds)
    {
        if (seconds <= 0) return ShaperLocale.Get("chests.refill.once");
        var parts = new List<(int N, string Unit)>();
        int left = seconds;
        if (left > Day) { parts.Add((left / Day, "day")); left %= Day; }
        if (left >= Hour) { parts.Add((left / Hour, "hour")); left %= Hour; }
        if (left >= Minute) { parts.Add((left / Minute, "minute")); left %= Minute; }
        if (left > 0) parts.Add((left, "second"));
        if (parts.Count == 1 && parts[0].N == 1) return ShaperLocale.Get("chests.refill.every_" + parts[0].Unit); // text-keys: chests.refill.every_day, chests.refill.every_hour, chests.refill.every_minute, chests.refill.every_second
        return ShaperLocale.Get("chests.refill.every", string.Join(" ", parts.Select(p =>
            ShaperLocale.Get("chests.refill." + p.Unit + (p.N == 1 ? "_one" : "_other"), p.N)))); // text-keys: chests.refill.*_one, chests.refill.*_other
    }
}

/// <summary>The discoverable Chests tab. Every edit is staged in M3's preview flow; no client Build writes.</summary>
public sealed class ChestPanelTab : IShaperPanelTab
{
    public ShaperTabs Tab => ShaperTabs.Chests;
    public string Title => ShaperLocale.Get("chests.panel.title");
    public int Order => 70;
    private IShaperSession? session;
    private ChestPanelModel? model;
    private string looksSearch = "", lootSearch = "", itemsSearch = "";
    private bool asksItem, choosesItem;
    private int page;
    private ChestRefillUnit refillUnit = ChestRefillUnit.Minutes;
    private readonly Props.SearchPause looksTyping = new(), lootTyping = new(), itemsTyping = new();
    private readonly CardTiles tiles = new();
    private readonly BlueprintTexts entries = new();
    private readonly UiItem[] rarityButtons = new UiItem[Rarities.Length + 1];
    private static readonly ItemRarity[] Rarities = Enum.GetValues<ItemRarity>();
    private static readonly ItemRarity?[] rarityChoices = [null, .. Rarities];
    private string[]? rarityWords;

    public void Build(ShaperPanelContext context)
    {
        if (context.Container is not PanelTabContainer frame) return;
        if (!ReferenceEquals(session, context.Session))
        {
            model?.Dispose(); session = context.Session; model = new(session);
        }
        var m = model!;
        var ui = frame.Draw;
        if (!m.Allowed) { ui.TextWrapped(ShaperLocale.Get("chests.panel.no_access")); return; }
        m.Start();
        long now = Environment.TickCount64;
        if (looksTyping.Take(now)) m.LoadPicker("looks", 0, looksSearch);
        if (lootTyping.Take(now)) m.LoadPicker("loot", 0, lootSearch);
        if (itemsTyping.Take(now)) m.LoadPicker("items", 0, itemsSearch);
        var kit = frame.Kit;
        using var look = CardRows.Begin(ui, kit);
        entries.Begin(kit);
        CardRows.Pages(ui, kit, "chests.pages", TabCardControls.ChestPages, ref page);
        if (page == 3) { Saved(frame, m); return; }
        var before = m.Draft;
        var draft = page switch
        {
            0 => Look(ui, kit, m, before),
            1 => Loot(ui, kit, m, before),
            _ => LockAndRefill(ui, kit, m, before),
        };
        // a preview shows the choices it was made with: Enter must never save those once one is changed
        if (draft != before) { m.UpdateDraft(before, draft); frame.Drop(); }
        // a saved chest on its way, or why it can't be changed; then the one that is changed here
        CardRows.Note(ui, kit, m.LoadNote("edit"));
        if (m.Selected != 0) CardRows.Say(ui, kit, ShaperLocale.Get("chests.panel.selected", m.SelectedName));
        Actions(frame, m);
    }

    private ChestDraft Look(UiDraw ui, UiKit kit, ChestPanelModel m, ChestDraft draft) =>
        Picker(ui, kit, m, "looks", ShaperLocale.Get("chests.panel.search_looks"), ref looksSearch, looksTyping, draft.Look) is { } picked ? draft with { Look = picked } : draft;

    private ChestDraft Loot(UiDraw ui, UiKit kit, ChestPanelModel m, ChestDraft draft)
    {
        // instead of a loot table: what the chest has now, or none. A new chest has only the second, beside the search.
        string none = ShaperLocale.Get("chests.panel.lock_only");
        if (m.Selected != 0)
        {
            int instead = CardRows.Choice(ui, kit, "chests.loot.instead", "", [ShaperLocale.Get("chests.panel.keep_loot"), none], draft.Loot == "existing" ? 0 : draft.Loot == "none" ? 1 : -1);
            if (instead >= 0) draft = draft with { Loot = instead == 0 ? "existing" : "none" };
        }
        if (Picker(ui, kit, m, "loot", ShaperLocale.Get("chests.panel.search_loot"), ref lootSearch, lootTyping, draft.Loot, m.Selected == 0 ? none : null) is { } picked) draft = draft with { Loot = picked };
        string gear = ShaperLocale.Get("chests.panel.gear_level"), stacks = ShaperLocale.Get("chests.panel.stacks"), rarest = ShaperLocale.Get("chests.panel.rarest");
        float column = CardRows.Column(kit, "chests.loot.column", [gear, stacks]);
        draft = draft with
        {
            Tier = Number(ui, kit, "tier", gear, draft.Tier, 0, 255, column),
            Slots = Number(ui, kit, "slots", stacks, draft.Slots, 0, 120, column),
        };
        int clicked = CardRows.Choice(ui, kit, "chests.rarity", rarest, CardRows.Fill(ref rarityWords, rarityChoices, static r => r is { } one ? RarityWord(one) : ShaperLocale.Get("chests.panel.own_rarity")),
            draft.MaxRarity is { } most ? Array.IndexOf(Rarities, most) + 1 : 0, drawn: rarityButtons, labelBeside: true);
        // the colour as a dot before the word: a line under it would look like the one under the choice that is lit
        for (int i = 0; i < Rarities.Length; i++)
        {
            var at = rarityButtons[i + 1];
            float x = at.MinX + kit.U(8), y = (at.MinY + at.MaxY) / 2, half = kit.U(3);
            kit.Rect(x, y - half, x + 2 * half, y + half, RarityColor(Rarities[i]));
        }
        return clicked < 0 ? draft : draft with { MaxRarity = clicked == 0 ? null : Rarities[clicked - 1] };
    }

    private ChestDraft LockAndRefill(UiDraw ui, UiKit kit, ChestPanelModel m, ChestDraft draft)
    {
        draft = draft with { RefillSeconds = RefillPicker(ui, kit, draft.RefillSeconds) };
        CardRows.Heading(ui, kit, ShaperLocale.Get("chests.panel.lock"));
        bool locked = draft.LockItem != 0 || asksItem;
        if (CardRows.Switch(ui, kit, ShaperLocale.Get("chests.panel.ask_item"), ref locked))
        {
            asksItem = choosesItem = locked;
            if (!locked) draft = draft with { LockItem = 0 };
        }
        if (!locked) return draft;
        // The pictures until an item is chosen; then what it asks for, with the pictures behind a button.
        if (draft.LockItem == 0 || choosesItem)
        {
            if (Picker(ui, kit, m, "items", ShaperLocale.Get("chests.panel.search_items"), ref itemsSearch, itemsTyping, draft.LockItem.ToString(CultureInfo.InvariantCulture)) is { } picked
                && uint.TryParse(picked, NumberStyles.None, CultureInfo.InvariantCulture, out var item))
            { draft = draft with { LockItem = item }; choosesItem = false; }
            if (draft.LockItem == 0) CardRows.Note(ui, kit, ShaperLocale.Get("chests.panel.no_lock_yet"));
            return draft;
        }
        var c = ui.Cursor;
        float side = kit.U(CardRowRules.RowHeight(ShaperTextScale.Of(kit)));
        kit.ItemSlot(c.ScreenX, c.ScreenY, c.ScreenX + side, c.ScreenY + side, Ui.ItemImage(new(draft.LockItem)), false, default);
        PanelLayout.ClaimAt(ui, kit, c.ScreenX, c.ScreenY, side, side);
        CardRows.Words(ui, kit, ShaperLocale.Get("chests.panel.lock_item"), ink: UiToken.Ink);
        if (CardRows.Button(ui, kit, ShaperLocale.Get("chests.panel.other_item") + "##chests.lock.other", beside: true)) choosesItem = true;
        draft = draft with { LockAmount = Number(ui, kit, "amount", ShaperLocale.Get("chests.panel.items_needed"), draft.LockAmount, 1, 65535) };
        int pay = CardRows.Choice(ui, kit, "chests.lock.pay", "", [ShaperLocale.Get("chests.panel.pay_once"), ShaperLocale.Get("chests.panel.pay_each")],
            draft.LockMode == LootChestLockMode.OneShot ? 0 : draft.LockMode == LootChestLockMode.Repeating ? 1 : -1);
        if (pay >= 0) draft = draft with { LockMode = pay == 0 ? LootChestLockMode.OneShot : LootChestLockMode.Repeating };
        bool customHint = draft.Hint is not null;
        if (CardRows.Switch(ui, kit, ShaperLocale.Get("chests.panel.write_hint"), ref customHint)) draft = draft with { Hint = customHint ? "" : null };
        if (!customHint) return draft;
        string hint = draft.Hint ?? "", label = ShaperLocale.Get("chests.panel.hint");
        CardRows.Label(ui, kit, label, over: false, CardRows.Column(kit, "chests.hint.column", [label]), field: true);
        if (ui.TextBox("##chests.hint", ref hint, "", 800, new() { Width = CardRows.Room(ui, kit) })) draft = draft with { Hint = hint };
        CardRows.Note(ui, kit, ShaperLocale.Get("chests.panel.hint_note"));
        return draft;
    }

    /// <summary>What can be done with the choices, in the card's foot on each of their pages: the one picked from the saved ones, a
    /// new chest or the aimed one, with what is still missing, or that Undo takes it back.</summary>
    private static void Actions(PanelTabContainer frame, ChestPanelModel m)
    {
        var foot = frame.Foot;
        var aim = Aim();
        bool saved = m.Selected != 0;
        if (saved && foot.Press(ShaperLocale.Get("chests.panel.preview_selected") + "##chests.edit", m.StageReason("edit", null), shorter: ShaperLocale.Get("chests.panel.short.selected") + "##chests.edit"))
            Stage(frame, m, "edit", null);
        if (foot.Press(ShaperLocale.Get("chests.panel.preview_new") + "##chests.place", m.StageReason("place", aim), saved ? UiButtonKind.Secondary : UiButtonKind.Primary, ShaperLocale.Get("chests.panel.short.new") + "##chests.place"))
            Stage(frame, m, "place", aim);
        if (foot.Press(ShaperLocale.Get("chests.panel.use_aimed") + "##chests.apply", m.StageReason("apply", aim), UiButtonKind.Secondary, ShaperLocale.Get("chests.panel.short.aimed") + "##chests.apply"))
            Stage(frame, m, "apply", aim);
        foot.Say(m.UndoNote);
    }

    private void Saved(PanelTabContainer frame, ChestPanelModel m)
    {
        var ui = frame.Draw; var kit = frame.Kit;
        string note = m.LoadNote("list");
        if (CardRows.Button(ui, kit, ShaperLocale.Get("chests.panel.refresh") + "##chests.refresh")) m.Refresh(m.ListPage);
        // before the first try: what Clear leaves, and that Undo takes it back
        CardRows.Note(ui, kit, ShaperLocale.Get("chests.panel.clear_note"));
        CardRows.Note(ui, kit, m.UndoNote);
        // where a jump went, or why it or an edit didn't
        CardRows.Note(ui, kit, note.Length > 0 ? note : m.Said);
        if (m.Chests.Count == 0 && note.Length == 0) CardRows.Note(ui, kit, ShaperLocale.Get("chests.panel.none_saved"));
        string edit = ShaperLocale.Get("chests.panel.edit") + "##chests.edit", jump = ShaperLocale.Get("chests.panel.jump") + "##chests.jump", clear = ShaperLocale.Get("chests.panel.clear") + "##chests.clear";
        float buttons = CardRows.ButtonUnits(kit, edit) + CardRows.ButtonUnits(kit, jump) + CardRows.ButtonUnits(kit, clear) + 3 * CardRowRules.GapUnits;
        foreach (var chest in m.Chests)
        {
            using var id = ui.Id("chest" + chest.Chest);
            string name = chest.Locked ? ShaperLocale.Get("chests.panel.row_locked", chest.DisplayName) : ShaperLocale.Get("chests.panel.row_open", chest.DisplayName);
            CardRows.Entry(ui, kit, entries, chest.Active ? name : ShaperLocale.Get("chests.panel.row_waiting", name),
                ShaperLocale.Get("chests.panel.row_detail", chest.Fills, chest.X, chest.Y, chest.Z), Math.Max(120, CardRows.Room(ui, kit) - buttons));
            if (CardRows.Button(ui, kit, edit)) { m.Edit(chest.Chest); page = 0; frame.Drop(); }
            if (CardRows.Button(ui, kit, jump, beside: true)) m.Jump(chest.Chest);
            if (CardRows.Button(ui, kit, clear, beside: true)) Stage(frame, m, "clear", null, chest.Chest);
        }
        int step = Pages(ui, kit, "chests.saved", m.ListPage, m.ListTotal);
        if (step != 0) m.Refresh(m.ListPage + step);
    }

    private static WorldPosition? Aim() => Crosshair.TryGet(out var hit) && hit.IsHit ? hit.Position : null;
    private static void Stage(PanelTabContainer frame, ChestPanelModel model, string action, WorldPosition? aim, uint chest = 0)
    {
        if (model.Stage(action, aim, chest) is { } draft) frame.Preview(draft);
    }
    /// <summary>Once / minutes / hours, then a slider with arrows in that unit. The unit the player picked is kept (an
    /// hour-based wait of 12 hours stays in hours). An existing wait the steps can't show exactly (say 90 seconds) is kept
    /// until the player changes it.</summary>
    private int RefillPicker(UiDraw ui, UiKit kit, int seconds)
    {
        var unit = seconds <= 0 ? ChestRefillUnit.Once
            : refillUnit == ChestRefillUnit.Hours && seconds >= 3600 ? ChestRefillUnit.Hours
            : refillUnit == ChestRefillUnit.Minutes && seconds <= 86400 ? ChestRefillUnit.Minutes
            : ChestRefill.UnitOf(seconds);
        int picked = CardRows.Choice(ui, kit, "chests.refill.unit", ShaperLocale.Get("chests.panel.refill"),
            [ShaperLocale.Get("chests.panel.fill_once"), ShaperLocale.Get("chests.panel.wait_minutes"), ShaperLocale.Get("chests.panel.wait_hours")], (int)unit);
        if (picked >= 0 && picked != (int)unit)
        {
            unit = (ChestRefillUnit)picked;
            if (unit != ChestRefillUnit.Once) refillUnit = unit;
            seconds = unit == ChestRefillUnit.Once ? 0 : ChestRefill.Seconds(unit, ChestRefill.AmountOf(seconds, unit));
        }
        if (unit != ChestRefillUnit.Once)
        {
            var (min, max) = ChestRefill.Range(unit);
            int before = ChestRefill.AmountOf(seconds, unit);
            int after = Number(ui, kit, "refill." + unit, unit == ChestRefillUnit.Minutes ? ShaperLocale.Get("chests.panel.minutes") : ShaperLocale.Get("chests.panel.hours"), before, min, max);
            if (after != before) seconds = ChestRefill.Seconds(unit, after);
        }
        CardRows.Note(ui, kit, ChestRefill.Describe(seconds));
        return seconds;
    }

    private static int Number(UiDraw ui, UiKit kit, string id, string label, int value, int min, int max, float column = 0)
    {
        float n = value;
        CardRows.Number(ui, kit, "chests." + id, label, ref n, min, max, 1, "%.0f", column);
        return Math.Clamp((int)MathF.Round(n), min, max);
    }

    /// <summary>A search and a page of pictures; answers the id of the one clicked, or null.</summary>
    /// <param name="none">A button beside the search that answers "none", when given.</param>
    private string? Picker(UiDraw ui, UiKit kit, ChestPanelModel m, string kind, string searchHint, ref string search, Props.SearchPause typing, string selected, string? none = null)
    {
        string refresh = ShaperLocale.Get("chests.panel.refresh_choices") + "##chests.choices." + kind;
        float left = CardRows.Room(ui, kit) - CardRows.ButtonUnits(kit, refresh) - CardRowRules.GapUnits;
        if (none is not null)
        {
            none += "##chests.choices.none." + kind;
            // under the search where its hint would be cut (Kiln's field: 55 units around its words)
            float less = left - CardRows.ButtonUnits(kit, none) - CardRowRules.GapUnits;
            if (less >= entries.FieldFor(searchHint, kit.U(56), kit.U(left)).Width / kit.Scale) left = less;
        }
        if (ui.SearchField("##chests.find." + kind, ref search, searchHint, options: new() { Width = Math.Max(1, left) }))
            typing.Typed(Environment.TickCount64);
        var shown = m.Picker(kind);
        if (CardRows.Button(ui, kit, refresh, beside: true)) m.LoadPicker(kind, shown.Page, search);
        string? picked = none is not null && CardRows.Button(ui, kit, none, selected: selected == "none", beside: true) ? "none" : null;
        string note = m.LoadNote(kind);
        CardRows.Note(ui, kit, note.Length == 0 && shown.Rows.Count == 0 ? ShaperLocale.Get("chests.panel.no_matches") : note);
        tiles.Begin(ui, kit);
        foreach (var row in shown.Rows)
            if (tiles.Tile("##chest.choice." + kind + "." + row.Id, row.Icon, row.DisplayName, row.Id == selected)) picked = row.Id;
        tiles.End(ui);
        int step = Pages(ui, kit, "chests." + kind, shown.Page, shown.Total);
        if (step != 0) m.LoadPicker(kind, shown.Page + step, search);
        return picked;
    }

    private static int Pages(UiDraw ui, UiKit kit, string id, int page, int total) => total <= ChestWire.PageSize && page == 0 ? 0
        : CardTiles.Pager(ui, kit, id, page > 0, (long)(page + 1) * ChestWire.PageSize < total, ShaperLocale.Get("chests.panel.page", page + 1, total));

    /// <summary>A rarity's name in the game's language (<c>chests.rarity.*</c>).</summary>
    internal static string RarityWord(ItemRarity rarity) => rarity switch
    {
        ItemRarity.Common or ItemRarity.Uncommon or ItemRarity.Rare or ItemRarity.Epic or ItemRarity.Legendary =>
            ShaperLocale.Get("chests.rarity." + rarity.ToString().ToLowerInvariant()), // text-keys: chests.rarity.*
        _ => rarity.ToString(),
    };
    private static Color RarityColor(ItemRarity rarity) => rarity switch
    {
        ItemRarity.Common => new(210, 210, 210),
        ItemRarity.Uncommon => new(115, 200, 115),
        ItemRarity.Rare => new(100, 165, 245),
        ItemRarity.Epic => new(190, 125, 235),
        _ => new(240, 190, 80),
    };
}
