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
    private ChestDraft draft = new();
    private IReadOnlyList<ChestListRow> chests = [];
    private uint selected;
    private string selectedName = "", message = "Choose a chest look and what it should hold.";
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
        }
        LoadPicker("looks", 0, ""); LoadPicker("loot", 0, ""); LoadPicker("items", 0, ""); Refresh(0);
    }

    public PanelDraft? Stage(string action, WorldPosition? aim, uint chest = 0)
    {
        lock (gate)
        {
            if (disposed || !Allowed) return null;
            if (action is not ("place" or "apply" or "edit" or "clear")) return null;
            var args = draft.ToArgs().Set("action", action);
            if (action is "place" or "apply")
            {
                if (aim is not { } at || !double.IsFinite(at.X) || !double.IsFinite(at.Y) || !double.IsFinite(at.Z))
                { message = "Aim at a chest or a place in the world first."; return null; }
                args.Set("x", at.X).Set("y", at.Y).Set("z", at.Z);
            }
            else
            {
                uint target = chest == 0 ? selected : chest;
                if (target == 0) { message = "Choose a chest from the list first."; return null; }
                args.Set("chest", (long)target);
            }
            if (action != "clear" && draft.Loot.Length == 0)
            { message = "Choose what the chest should hold first."; return null; }
            if (action == "place" && draft.Look.Length == 0)
            { message = "Choose a chest look first."; return null; }
            if (action == "place" && session.Temporary)
            { message = "Loot chests need to be kept. Turn off Temporary before placing one."; return null; }
            var frozen = new ReadOnlyDictionary<string, string>(args.Items.ToDictionary(p => p.Key, p => p.Value));
            return new("chest", session.Temporary, unchecked((ulong)Interlocked.Increment(ref nextSeed)), frozen);
        }
    }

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
            // Superseded searches need no reply tracking. A slow server cannot grow this without bound.
            foreach (var id in pending.Where(p => p.Value.Kind == kind).Select(p => p.Key).ToArray()) pending.Remove(id);
        }
        post(() =>
        {
            lock (gate)
            {
                if (disposed || !Allowed || generations.GetValueOrDefault(kind) != generation) return;
                uint id = session.Send(op, args);
                if (id == 0) { message = "The server could not be reached. Try again in a moment."; return; }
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
                    selectedName = result.Data.GetString("name", "Chest");
                }
            }
            catch (Exception e) when (e is JsonException or InvalidDataException)
            { message = "The chest list could not be read. Refresh it and try again."; }
        }
    }
    private void Refused(ShaperRefusal refusal)
    {
        lock (gate)
            if (!disposed && pending.Remove(refusal.Id, out var request) && generations.GetValueOrDefault(request.Kind) == request.Generation)
                message = refusal.Text;
    }
    private void GrantChanged(ShaperGrant grant)
    {
        lock (gate)
        {
            if (grant.CanUse && (grant.Tabs & ShaperTabs.Chests) != 0) return;
            pending.Clear(); generations.Clear(); pickers.Clear(); chests = []; draft = new(); selected = 0;
            selectedName = ""; started = false; message = "Ask an admin for access to loot chests.";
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

    /// <summary>"Refills every 2 hours 30 minutes." Days only above a day; seconds only when a policy has them.</summary>
    public static string Describe(int seconds)
    {
        if (seconds <= 0) return "Fills once and never refills.";
        var parts = new List<(int N, string Unit)>();
        int left = seconds;
        if (left > Day) { parts.Add((left / Day, "day")); left %= Day; }
        if (left >= Hour) { parts.Add((left / Hour, "hour")); left %= Hour; }
        if (left >= Minute) { parts.Add((left / Minute, "minute")); left %= Minute; }
        if (left > 0) parts.Add((left, "second"));
        if (parts.Count == 1 && parts[0].N == 1) return "Refills every " + parts[0].Unit + ".";
        return "Refills every " + string.Join(" ", parts.Select(p =>
            p.N.ToString(CultureInfo.InvariantCulture) + " " + p.Unit + (p.N == 1 ? "" : "s"))) + ".";
    }
}

/// <summary>The discoverable Chests tab. Every edit is staged in M3's preview flow; no client Build writes.</summary>
public sealed class ChestPanelTab : IShaperPanelTab
{
    public ShaperTabs Tab => ShaperTabs.Chests;
    public string Title => "Chests";
    public int Order => 70;
    private IShaperSession? session;
    private ChestPanelModel? model;
    private string looksSearch = "", lootSearch = "", itemsSearch = "";
    private bool showLooks = true, showLoot = true, showItems;
    private ChestRefillUnit refillUnit = ChestRefillUnit.Minutes;

    public void Build(ShaperPanelContext context)
    {
        if (context.Container is not PanelTabContainer frame) return;
        if (!ReferenceEquals(session, context.Session))
        {
            model?.Dispose(); session = context.Session; model = new(session);
        }
        var m = model!;
        var ui = frame.Draw;
        if (!m.Allowed) { ui.TextWrapped("Ask an admin for access to loot chests."); return; }
        m.Start();
        ui.TextWrapped("Make a chest that fills with loot, or change an existing chest. Players need no mod to open it.");
        ui.TextWrapped(m.Message);
        var before = m.Draft;
        var draft = before;
        ui.Checkbox("Show chest looks", ref showLooks);
        if (showLooks)
            Picker(ui, m, "looks", "Chest look", ref looksSearch, draft.Look, row => draft = draft with { Look = row.Id });
        ui.Checkbox("Show loot choices", ref showLoot);
        if (showLoot)
        {
            if (m.Selected != 0 && ui.Selectable("Keep this chest's existing loot", draft.Loot == "existing")) draft = draft with { Loot = "existing" };
            if (ui.Selectable("No loot: lock only", draft.Loot == "none")) draft = draft with { Loot = "none" };
            Picker(ui, m, "loot", "Loot", ref lootSearch, draft.Loot, row => draft = draft with { Loot = row.Id });
        }
        draft = draft with
        {
            Tier = Number(ui, "Gear level (0 uses the item's own)", draft.Tier, 0, 255),
            Slots = Number(ui, "Stacks per fill (0 means all)", draft.Slots, 0, 120),
        };
        draft = draft with { RefillSeconds = RefillPicker(ui, draft.RefillSeconds) };
        ui.Separator("Rarest loot");
        if (ui.Selectable("The item's own rarity", draft.MaxRarity is null)) draft = draft with { MaxRarity = null };
        foreach (var rarity in Enum.GetValues<ItemRarity>())
        {
            string chip = draft.MaxRarity == rarity ? "Chosen" : "Choose";
            // A rarity and its button stay together; the pair wraps instead of running past the card (panel-fix).
            if ((int)rarity > 0) PanelLayout.SameLineIfFits(ui, ui.MeasureText(rarity.ToString()).Width + ui.MeasureText(chip).Width + 24 * ui.Scale);
            ui.Text(RarityColor(rarity), rarity.ToString());
            ui.SameLine();
            if (ui.SmallButton(chip + "##rarity" + rarity)) draft = draft with { MaxRarity = rarity };
        }
        ui.Separator("Lock");
        bool locked = draft.LockItem != 0;
        if (ui.Checkbox("Ask for an item to open", ref locked))
        {
            if (!locked) draft = draft with { LockItem = 0 };
            else showItems = true;
        }
        // Showing the item picker is independent of having chosen an item yet.
        if (showItems || locked)
        {
            if (ui.Button("No lock")) { draft = draft with { LockItem = 0 }; showItems = false; }
            if (draft.LockItem != 0)
            {
                ui.ItemIcon(new ItemId(draft.LockItem), 40 * ui.Scale);
                ui.SameLine(); ui.Text("Selected lock item");
            }
            Picker(ui, m, "items", "Item needed to open", ref itemsSearch,
                draft.LockItem.ToString(CultureInfo.InvariantCulture), row =>
                {
                    if (uint.TryParse(row.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var item)) draft = draft with { LockItem = item };
                });
            if (draft.LockItem != 0)
            {
                draft = draft with { LockAmount = Number(ui, "Items needed", draft.LockAmount, 1, 65535) };
                if (ui.Selectable("Pay once: stays open", draft.LockMode == LootChestLockMode.OneShot)) draft = draft with { LockMode = LootChestLockMode.OneShot };
                if (ui.Selectable("Pay after each refill", draft.LockMode == LootChestLockMode.Repeating)) draft = draft with { LockMode = LootChestLockMode.Repeating };
                bool customHint = draft.Hint is not null;
                if (ui.Checkbox("Write an optional lock hint", ref customHint)) draft = draft with { Hint = customHint ? "" : null };
                if (customHint)
                {
                    string hint = draft.Hint ?? "";
                    if (ui.InputText("Lock hint", ref hint, 800)) draft = draft with { Hint = hint };
                    ui.TextDisabled("One line, up to 200 characters. Leave the switch off for the usual item hint.");
                }
            }
        }
        if (draft != before) m.UpdateDraft(before, draft);
        ui.Separator("Preview a change");
        ui.TextDisabled("Enter applies the preview. Esc drops it. Changing a choice does not change a preview already staged.");
        if (ui.Button("Place chest at aim")) Stage(frame, m, "place", Aim());
        ui.SameLine();
        if (ui.Button("Apply to aimed chest")) Stage(frame, m, "apply", Aim());
        if (m.Selected != 0)
        {
            ui.Text("Editing " + m.SelectedName);
            if (ui.Button("Apply to selected chest")) Stage(frame, m, "edit", null);
        }
        ui.Separator("Existing loot chests");
        if (ui.Button("Refresh chests")) m.Refresh(m.ListPage);
        foreach (var chest in m.Chests)
        {
            using var id = ui.Id("chest" + chest.Chest);
            ui.TextWrapped(chest.DisplayName + (chest.Locked ? " — locked" : " — open") + (chest.Active ? "" : " — waiting for its mod"));
            ui.TextDisabled($"{chest.Fills} fills · {chest.X:0.#}, {chest.Y:0.#}, {chest.Z:0.#}");
            if (ui.SmallButton("Edit")) m.Edit(chest.Chest);
            ui.SameLine(); if (ui.SmallButton("Jump to")) m.Jump(chest.Chest);
            ui.SameLine(); if (ui.SmallButton("Clear loot settings")) Stage(frame, m, "clear", null, chest.Chest);
        }
        Pages(ui, m.ListPage, m.ListTotal, p => m.Refresh(p));
        ui.TextDisabled("Clear keeps the chest and everything inside it. Chest settings are saved with the world, not in a separate file.");
        ui.TextDisabled("Undo can remove a chest you placed. Changing loot settings on an existing chest is not in undo history.");
    }

    private static WorldPosition? Aim() => Crosshair.TryGet(out var hit) && hit.IsHit ? hit.Position : null;
    private static void Stage(PanelTabContainer frame, ChestPanelModel model, string action, WorldPosition? aim, uint chest = 0)
    {
        if (model.Stage(action, aim, chest) is { } draft) frame.Preview(draft);
    }
    /// <summary>Once / minutes / hours, then a slider with arrows in that unit. The unit the player picked is kept (an
    /// hour-based wait of 12 hours stays in hours). An existing wait the steps can't show exactly (say 90 seconds) is kept
    /// until the player changes it.</summary>
    private int RefillPicker(UiDraw ui, int seconds)
    {
        using var id = ui.Id("refill");
        ui.Separator("Refill");
        var unit = seconds <= 0 ? ChestRefillUnit.Once
            : refillUnit == ChestRefillUnit.Hours && seconds >= 3600 ? ChestRefillUnit.Hours
            : refillUnit == ChestRefillUnit.Minutes && seconds <= 86400 ? ChestRefillUnit.Minutes
            : ChestRefill.UnitOf(seconds);
        if (ui.Selectable("Fill only once", unit == ChestRefillUnit.Once)) { seconds = 0; unit = ChestRefillUnit.Once; }
        ui.SameLine();
        if (ui.Selectable("Wait in minutes", unit == ChestRefillUnit.Minutes) && unit != ChestRefillUnit.Minutes)
        {
            unit = refillUnit = ChestRefillUnit.Minutes;
            seconds = ChestRefill.Seconds(unit, ChestRefill.AmountOf(seconds, unit));
        }
        ui.SameLine();
        if (ui.Selectable("Wait in hours", unit == ChestRefillUnit.Hours) && unit != ChestRefillUnit.Hours)
        {
            unit = refillUnit = ChestRefillUnit.Hours;
            seconds = ChestRefill.Seconds(unit, ChestRefill.AmountOf(seconds, unit));
        }
        if (unit != ChestRefillUnit.Once)
        {
            var (min, max) = ChestRefill.Range(unit);
            int before = ChestRefill.AmountOf(seconds, unit);
            int after = Number(ui, unit == ChestRefillUnit.Minutes ? "Minutes (up to a day)" : "Hours (up to 30 days)", before, min, max);
            if (after != before) seconds = ChestRefill.Seconds(unit, after);
        }
        ui.TextDisabled(ChestRefill.Describe(seconds));
        return seconds;
    }

    private static int Number(UiDraw ui, string label, int value, int min, int max)
    {
        using var id = ui.Id(label);
        if (ui.SmallButton("-")) value = (int)Math.Clamp((long)value - 1, min, max);
        ui.SameLine();
        ui.NextItemWidth(-(ui.MeasureText(label).Width + ui.MeasureText("+").Width + 30 * ui.Scale)); // the label and + stay inside the card
        ui.Slider(label, ref value, min, max);
        ui.SameLine(); if (ui.SmallButton("+")) value = (int)Math.Clamp((long)value + 1, min, max);
        return value;
    }
    private static void Picker(UiDraw ui, ChestPanelModel model, string kind, string label, ref string search, string selected, Action<ChestPickerRow> choose)
    {
        using var id = ui.Id("chest-picker-" + kind);
        ui.Separator(label);
        if (ui.SearchField("search", ref search, "Search " + label.ToLowerInvariant())) model.LoadPicker(kind, 0, search);
        var page = model.Picker(kind);
        if (page.Rows.Count == 0) ui.TextDisabled("No choices to show yet. Try another search or refresh.");
        if (ui.BeginTable("choices", "", "", "", ""))
        {
            for (int i = 0; i < page.Rows.Count; i++)
            {
                if (i % 4 == 0) ui.NextRow();
                ui.NextColumn();
                var row = page.Rows[i];
                using var rowId = ui.Id(row.Id);
                var image = row.Icon == 0 ? null : Ui.ItemImage(new ItemId(row.Icon));
                bool picked = image is not null ? ui.ImageButtonTrimmed("pick", image, 48 * ui.Scale, 48 * ui.Scale)
                    : ui.Button("Choose##pick");
                if (picked) choose(row);
                ui.TextWrapped((row.Id == selected ? "Selected: " : "") + row.DisplayName);
            }
            ui.EndTable();
        }
        string term = search;
        Pages(ui, page.Page, page.Total, p => model.LoadPicker(kind, p, term));
        if (ui.SmallButton("Refresh choices")) model.LoadPicker(kind, page.Page, search);
    }
    private static void Pages(UiDraw ui, int page, int total, Action<int> load)
    {
        if (page > 0 && ui.SmallButton("Previous")) load(page - 1);
        if (page > 0) ui.SameLine();
        ui.Text($"Page {page + 1} · {total} choices");
        if ((long)(page + 1) * ChestWire.PageSize < total)
        { ui.SameLine(); if (ui.SmallButton("Next")) load(page + 1); }
    }
    private static Color RarityColor(ItemRarity rarity) => rarity switch
    {
        ItemRarity.Common => new(210, 210, 210), ItemRarity.Uncommon => new(115, 200, 115),
        ItemRarity.Rare => new(100, 165, 245), ItemRarity.Epic => new(190, 125, 235), _ => new(240, 190, 80),
    };
}
