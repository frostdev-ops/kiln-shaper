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
    private string selectedName = "", message = ShaperLocale.Get("chests.panel.start");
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
    public ChestDraft Draft { get { lock (gate) return draft; } }
    public string Message { get { lock (gate) return message; } }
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
                feedback[request.Kind] = message = refusal.Text;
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
    private bool showItems;
    private int page;
    private ChestRefillUnit refillUnit = ChestRefillUnit.Minutes;
    private readonly Props.SearchPause looksTyping = new(), lootTyping = new(), itemsTyping = new();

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
        TabCardControls.Pages(ui, kit, "chests.pages", TabCardControls.ChestPages, ref page);
        var aim = Aim();
        string? placeWhy = m.StageReason("place", aim), applyWhy = m.StageReason("apply", aim);
        switch (PanelButtonRow.Draw(ui, kit,
        [
            new(ShaperLocale.Get("chests.panel.preview_new") + "##chests.place", UiButtonKind.Primary, Disabled: placeWhy is not null),
            new(ShaperLocale.Get("chests.panel.use_aimed") + "##chests.apply", Disabled: applyWhy is not null),
        ]))
        {
            case 0: Stage(frame, m, "place", aim); break;
            case 1: Stage(frame, m, "apply", aim); break;
        }
        if (m.Selected != 0 && PanelLayout.Button(ui, kit, ShaperLocale.Get("chests.panel.preview_selected") + "##chests.edit",
            disabled: m.StageReason("edit", null) is not null)) Stage(frame, m, "edit", null);
        PanelLayout.Note(ui, placeWhy ?? applyWhy ?? ShaperLocale.Get("chests.panel.enter_applies", ShaperLocale.Key("confirm"), ShaperLocale.Key("back")));
        PanelLayout.Note(ui, m.Message);
        var before = m.Draft;
        var draft = before;
        if (page == 0)
            Picker(ui, kit, m, "looks", ShaperLocale.Get("chests.panel.look"), ShaperLocale.Get("chests.panel.search_looks"), ref looksSearch, looksTyping, draft.Look, row => draft = draft with { Look = row.Id });
        if (page == 1)
        {
            if (m.Selected != 0 && ui.Selectable(ShaperLocale.Get("chests.panel.keep_loot"), draft.Loot == "existing")) draft = draft with { Loot = "existing" };
            if (ui.Selectable(ShaperLocale.Get("chests.panel.lock_only"), draft.Loot == "none")) draft = draft with { Loot = "none" };
            Picker(ui, kit, m, "loot", ShaperLocale.Get("chests.panel.loot"), ShaperLocale.Get("chests.panel.search_loot"), ref lootSearch, lootTyping, draft.Loot, row => draft = draft with { Loot = row.Id });
            draft = draft with
            {
                Tier = Number(ui, kit, "tier", ShaperLocale.Get("chests.panel.gear_level"), draft.Tier, 0, 255),
                Slots = Number(ui, kit, "slots", ShaperLocale.Get("chests.panel.stacks"), draft.Slots, 0, 120),
            };
            ui.Separator(ShaperLocale.Get("chests.panel.rarest"));
            if (ui.Selectable(ShaperLocale.Get("chests.panel.own_rarity"), draft.MaxRarity is null)) draft = draft with { MaxRarity = null };
            foreach (var rarity in Enum.GetValues<ItemRarity>())
            {
                string chip = draft.MaxRarity == rarity ? ShaperLocale.Get("chests.panel.chosen") : ShaperLocale.Get("chests.panel.choose");
                string word = RarityWord(rarity);
                // A rarity and its button stay together; the pair wraps instead of running past the card (panel-fix).
                if ((int)rarity > 0) PanelLayout.SameLineIfFits(ui, ui.MeasureText(word).Width + ui.MeasureText(chip).Width + 24 * ui.Scale);
                ui.Text(RarityColor(rarity), word);
                ui.SameLine();
                if (ui.SmallButton(chip + "##rarity" + rarity)) draft = draft with { MaxRarity = rarity };
            }
        }
        if (page == 2)
        {
            draft = draft with { RefillSeconds = RefillPicker(ui, kit, draft.RefillSeconds) };
            ui.Separator(ShaperLocale.Get("chests.panel.lock"));
            bool locked = draft.LockItem != 0;
            if (ui.Checkbox(ShaperLocale.Get("chests.panel.ask_item"), ref locked))
            {
                if (!locked) draft = draft with { LockItem = 0 };
                else showItems = true;
            }
            // Showing the item picker is independent of having chosen an item yet.
            if (showItems || locked)
            {
                if (draft.LockItem == 0) PanelLayout.Note(ui, ShaperLocale.Get("chests.panel.no_lock_yet"));
                if (ui.Button(ShaperLocale.Get("chests.panel.no_lock"))) { draft = draft with { LockItem = 0 }; showItems = false; }
                if (draft.LockItem != 0)
                {
                    ui.ItemIcon(new ItemId(draft.LockItem), 40 * ui.Scale);
                    ui.SameLine(); ui.Text(ShaperLocale.Get("chests.panel.lock_item"));
                }
                Picker(ui, kit, m, "items", ShaperLocale.Get("chests.panel.item_needed"), ShaperLocale.Get("chests.panel.search_items"), ref itemsSearch, itemsTyping,
                    draft.LockItem.ToString(CultureInfo.InvariantCulture), row =>
                    {
                        if (uint.TryParse(row.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var item)) draft = draft with { LockItem = item };
                    });
                if (draft.LockItem != 0)
                {
                    draft = draft with { LockAmount = Number(ui, kit, "amount", ShaperLocale.Get("chests.panel.items_needed"), draft.LockAmount, 1, 65535) };
                    if (ui.Selectable(ShaperLocale.Get("chests.panel.pay_once"), draft.LockMode == LootChestLockMode.OneShot)) draft = draft with { LockMode = LootChestLockMode.OneShot };
                    if (ui.Selectable(ShaperLocale.Get("chests.panel.pay_each"), draft.LockMode == LootChestLockMode.Repeating)) draft = draft with { LockMode = LootChestLockMode.Repeating };
                    bool customHint = draft.Hint is not null;
                    if (ui.Checkbox(ShaperLocale.Get("chests.panel.write_hint"), ref customHint)) draft = draft with { Hint = customHint ? "" : null };
                    if (customHint)
                    {
                        string hint = draft.Hint ?? "";
                        if (ui.InputText(ShaperLocale.Get("chests.panel.hint") + "##chests.hint", ref hint, 800)) draft = draft with { Hint = hint };
                        PanelLayout.Note(ui, ShaperLocale.Get("chests.panel.hint_note"));
                    }
                }
            }
        }
        if (draft != before) m.UpdateDraft(before, draft);
        if (page == 3)
        {
            ui.Separator(ShaperLocale.Get("chests.panel.existing"));
            if (ui.Button(ShaperLocale.Get("chests.panel.refresh"))) m.Refresh(m.ListPage);
            PanelLayout.Note(ui, m.LoadNote("list"));
            if (m.Chests.Count == 0 && m.LoadNote("list").Length == 0) PanelLayout.Note(ui, ShaperLocale.Get("chests.panel.none_saved"));
            string edit = ShaperLocale.Get("chests.panel.edit"), jump = ShaperLocale.Get("chests.panel.jump"), clear = ShaperLocale.Get("chests.panel.clear");
            foreach (var chest in m.Chests)
            {
                using var id = ui.Id("chest" + chest.Chest);
                string name = chest.Locked ? ShaperLocale.Get("chests.panel.row_locked", chest.DisplayName) : ShaperLocale.Get("chests.panel.row_open", chest.DisplayName);
                ui.TextWrapped(chest.Active ? name : ShaperLocale.Get("chests.panel.row_waiting", name));
                PanelLayout.Note(ui, ShaperLocale.Get("chests.panel.row_detail", chest.Fills, chest.X, chest.Y, chest.Z));
                if (ui.SmallButton(edit + "##chests.edit")) m.Edit(chest.Chest);
                PanelLayout.SameLineIfFits(ui, ui.MeasureText(jump).Width + 20 * ui.Scale); if (ui.SmallButton(jump + "##chests.jump")) m.Jump(chest.Chest);
                PanelLayout.SameLineIfFits(ui, ui.MeasureText(clear).Width + 20 * ui.Scale); if (ui.SmallButton(clear + "##chests.clear")) Stage(frame, m, "clear", null, chest.Chest);
            }
            Pages(ui, m.ListPage, m.ListTotal, p => m.Refresh(p));
            PanelLayout.Note(ui, ShaperLocale.Get("chests.panel.clear_note"));
            PanelLayout.Note(ui, ShaperLocale.Get("chests.panel.undo_note"));
        }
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
        using var id = ui.Id("refill");
        ui.Separator(ShaperLocale.Get("chests.panel.refill"));
        var unit = seconds <= 0 ? ChestRefillUnit.Once
            : refillUnit == ChestRefillUnit.Hours && seconds >= 3600 ? ChestRefillUnit.Hours
            : refillUnit == ChestRefillUnit.Minutes && seconds <= 86400 ? ChestRefillUnit.Minutes
            : ChestRefill.UnitOf(seconds);
        if (ui.Selectable(ShaperLocale.Get("chests.panel.fill_once"), unit == ChestRefillUnit.Once)) { seconds = 0; unit = ChestRefillUnit.Once; }
        if (ui.Selectable(ShaperLocale.Get("chests.panel.wait_minutes"), unit == ChestRefillUnit.Minutes) && unit != ChestRefillUnit.Minutes)
        {
            unit = refillUnit = ChestRefillUnit.Minutes;
            seconds = ChestRefill.Seconds(unit, ChestRefill.AmountOf(seconds, unit));
        }
        if (ui.Selectable(ShaperLocale.Get("chests.panel.wait_hours"), unit == ChestRefillUnit.Hours) && unit != ChestRefillUnit.Hours)
        {
            unit = refillUnit = ChestRefillUnit.Hours;
            seconds = ChestRefill.Seconds(unit, ChestRefill.AmountOf(seconds, unit));
        }
        if (unit != ChestRefillUnit.Once)
        {
            var (min, max) = ChestRefill.Range(unit);
            int before = ChestRefill.AmountOf(seconds, unit);
            int after = unit == ChestRefillUnit.Minutes ? Number(ui, kit, "minutes", ShaperLocale.Get("chests.panel.minutes"), before, min, max)
                : Number(ui, kit, "hours", ShaperLocale.Get("chests.panel.hours"), before, min, max);
            if (after != before) seconds = ChestRefill.Seconds(unit, after);
        }
        PanelLayout.Note(ui, ChestRefill.Describe(seconds));
        return seconds;
    }

    private static int Number(UiDraw ui, UiKit kit, string id, string label, int value, int min, int max)
    {
        float n = value;
        TabCardControls.Number(ui, kit, "chests." + id, label, ref n, min, max, 1, "%.0f");
        return Math.Clamp((int)MathF.Round(n), min, max);
    }
    private static void Picker(UiDraw ui, UiKit kit, ChestPanelModel model, string kind, string label, string searchHint, ref string search, Props.SearchPause typing, string selected, Action<ChestPickerRow> choose)
    {
        using var id = ui.Id("chest-picker-" + kind);
        ui.Separator(label);
        if (ui.SearchField("search", ref search, searchHint, options: new() { Width = -1 })) typing.Typed(Environment.TickCount64);
        var page = model.Picker(kind);
        string note = model.LoadNote(kind);
        PanelLayout.Note(ui, note);
        if (page.Rows.Count == 0 && note.Length == 0) PanelLayout.Note(ui, ShaperLocale.Get("chests.panel.no_matches"));
        var cursor = ui.Cursor;
        var grid = TabCardControls.Grid(cursor.AvailWidth, kit.Scale, 64, Client.ShaperTextScale.Grow(kit));
        for (int i = 0; i < page.Rows.Count; i++)
        {
            var row = page.Rows[i];
            var tile = grid.Tile(cursor.ScreenX, cursor.ScreenY, i);
            var (clicked, item) = Panel.FeelDraw.Slot(kit, "##chest.choice." + kind + "." + row.Id, tile.X, tile.Y, tile.Right, tile.Bottom, row.Icon == 0 ? null : Ui.ItemImage(new ItemId(row.Icon)), row.Id == selected);
            if (row.Icon == 0) kit.IconOr("icons.genericIcons.build", tile.X + tile.Width * .2f, tile.Y + tile.Height * .2f, tile.Width * .6f, Color.White);
            kit.Text(tile.X, tile.Bottom + kit.U(2), kit.Fit(row.DisplayName, GameTextStyle.UiControl, ShaperTextScale.Sz(kit, 14), tile.Width), GameTextStyle.UiControl, ShaperTextScale.Sz(kit, 14));
            if (item.Hovered) kit.Tip(tile.X, tile.Y - kit.U(22), row.DisplayName, cursor.ScreenX + cursor.AvailWidth);
            if (clicked) choose(row);
        }
        if (page.Rows.Count > 0) PanelLayout.Block(ui, kit, cursor.ScreenX, cursor.ScreenY, cursor.ScreenX + grid.Width, cursor.ScreenY + grid.Height(page.Rows.Count));
        string term = search;
        Pages(ui, page.Page, page.Total, p => model.LoadPicker(kind, p, term));
        if (ui.SmallButton(ShaperLocale.Get("chests.panel.refresh_choices") + "##chests.choices")) model.LoadPicker(kind, page.Page, search);
    }
    private static void Pages(UiDraw ui, int page, int total, Action<int> load)
    {
        if (page > 0 && ui.SmallButton(ShaperLocale.Get("chests.panel.previous") + "##chests.previous")) load(page - 1);
        if (page > 0) ui.SameLine();
        ui.Text(ShaperLocale.Get("chests.panel.page", page + 1, total));
        if ((long)(page + 1) * ChestWire.PageSize < total)
        { ui.SameLine(); if (ui.SmallButton(ShaperLocale.Get("chests.panel.next") + "##chests.next")) load(page + 1); }
    }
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
