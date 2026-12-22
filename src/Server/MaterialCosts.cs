using System.Globalization;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;

namespace KilnShaper.Server;

/// <summary>One game item required to pay for placed or repainted cells in survival mode.</summary>
public sealed record MaterialRequirement(byte Material, ItemId Item, string Name, long Required);

/// <summary>One material a player lacks enough of.</summary>
public sealed record MaterialShortage(byte Material, ItemId Item, string Name, long Required, long Available)
{
    /// <summary>How many more items are needed.</summary>
    public long Missing => Math.Max(0, Required - Available);
}

/// <summary>Read-only inventory stock check result.</summary>
public sealed record MaterialStockCheck(bool Ok, IReadOnlyList<MaterialShortage> Missing);

/// <summary>Result of refunding a committed <see cref="MaterialPayment"/>.</summary>
public sealed record MaterialRefundOutcome(bool Complete, long Refunded, long Unreturned);

/// <summary>Items a player paid for an edit that ended after they left: they get them the next time they use Shaper in this
/// world (saved with it, by Steam id).</summary>
public sealed class OwedMaterials
{
    /// <summary>Item id to count.</summary>
    public Dictionary<uint, long> Items { get; set; } = [];
}

/// <summary>An item given back by <see cref="IMaterialBank.ReturnOwedAsync"/>.</summary>
public readonly record struct ReturnedMaterial(string Name, long Count);

/// <summary>A committed material payment that can be refunded cleanly if the build fails, is rolled back, or changes zero cells.</summary>
public sealed class MaterialPayment
{
    private readonly Func<Task<MaterialRefundOutcome>>? refund;
    private readonly Func<IReadOnlyDictionary<uint, long>, Task<MaterialRefundOutcome>>? refundPartial;
    private bool settled;

    /// <summary>No items were charged.</summary>
    public static MaterialPayment Free { get; } = new([], null);

    /// <summary>Creates a payment backed by <paramref name="refund"/> (and optional partial refund).</summary>
    public MaterialPayment(
        IReadOnlyList<MaterialRequirement> requirements,
        Func<Task<MaterialRefundOutcome>>? refund,
        Func<IReadOnlyDictionary<uint, long>, Task<MaterialRefundOutcome>>? refundPartial = null)
    {
        Requirements = requirements;
        this.refund = refund;
        this.refundPartial = refundPartial;
    }

    /// <summary>The requirements that were paid.</summary>
    public IReadOnlyList<MaterialRequirement> Requirements { get; }

    internal IReadOnlyDictionary<byte, long>? ChargedCells { get; private set; }
    internal double Multiplier { get; private set; } = 1.0;
    internal IReadOnlyDictionary<byte, uint>? MaterialItems { get; private set; }

    internal void SetAccounting(IReadOnlyDictionary<byte, long>? chargedCells, double multiplier, IReadOnlyDictionary<byte, uint>? materialItems)
    {
        ChargedCells = chargedCells;
        Multiplier = multiplier;
        MaterialItems = materialItems;
    }

    /// <summary>Whether any items were actually deducted.</summary>
    public bool Paid => refund is not null && Requirements.Count > 0;

    /// <summary>Refunds every deducted item at most once.</summary>
    public async Task<MaterialRefundOutcome> RefundAsync()
    {
        if (settled || refund is null) return new(true, 0, 0);
        settled = true;
        return await refund();
    }

    /// <summary>Refunds only the unused quantities per item id at most once, falling back to full refund when every
    /// item is refunded in full.</summary>
    internal async Task<MaterialRefundOutcome> RefundExcessAsync(IReadOnlyDictionary<uint, long> excessByItem)
    {
        if (settled || refund is null || excessByItem.Count == 0) return new(true, 0, 0);
        if (Requirements.All(r => excessByItem.GetValueOrDefault(r.Item.Value) >= r.Required))
            return await RefundAsync();
        settled = true;
        if (refundPartial is not null) return await refundPartial(excessByItem);
        long unreturned = 0;
        foreach (long n in excessByItem.Values) unreturned = unchecked(unreturned + Math.Max(0, n));
        return new(false, 0, unreturned);
    }
}

/// <summary>Result of attempting to charge materials for an operation.</summary>
public sealed record MaterialChargeOutcome(bool Ok, MaterialPayment Payment, IReadOnlyList<MaterialShortage> Missing, string? FailureReason = null)
{
    public static MaterialChargeOutcome Charged(MaterialPayment payment) => new(true, payment, []);
    public static MaterialChargeOutcome Short(IReadOnlyList<MaterialShortage> missing) => new(false, MaterialPayment.Free, missing);
    public static MaterialChargeOutcome Failed(string reason) => new(false, MaterialPayment.Free, [], reason);
}

/// <summary>Server seam for reading and charging survival building materials (backpack + linked base Magic chests).
/// Implemented by <see cref="KilnMaterialBank"/> on the server; faked in unit/host tests.</summary>
public interface IMaterialBank
{
    /// <summary>Whether item inventory reads and takes are available here.</summary>
    bool Available { get; }

    /// <summary>Cost multiplier for <paramref name="player"/> (0 = free via Creative mode or BuildCost=0 rule; 1 = standard).</summary>
    double CostMultiplier(EntityId player);

    /// <summary>Checks the current player against each material's own requirement. Null or absent means unknown.</summary>
    IReadOnlyDictionary<byte, bool?> CheckUnlocks(EntityId player, IReadOnlyCollection<byte> materials);

    /// <summary>Maps a voxel material id (1..255) to its placing game item id and player-facing name in <paramref name="language"/>.</summary>
    bool TryResolveItem(byte material, string? language, out ItemId item, out string name);

    /// <summary>The item <paramref name="material"/> goes by (the game names no voxel material): the one that places it, else what
    /// digging it gives. None when there is neither.</summary>
    ItemId NamedAfter(byte material) => TryResolveItem(material, null, out var item, out _) ? item : default;

    /// <summary>Checks available stock across the player's bag and accessible base Magic chests without modifying anything.</summary>
    MaterialStockCheck CheckStock(EntityId player, CellBox box, bool admin, IReadOnlyList<MaterialRequirement> requirements);

    /// <summary>Atomically deducts <paramref name="requirements"/> (bag first, then accessible base Magic chests). If any
    /// slot fails mid-way, already-taken items are refunded before returning failure.</summary>
    Task<MaterialChargeOutcome> ChargeAsync(EntityId player, CellBox box, bool admin, IReadOnlyList<MaterialRequirement> requirements, string? language);

    /// <summary>Gives <paramref name="player"/> what an edit of theirs could not return because they had left, and says what
    /// they got. What doesn't fit in their bag stays owed.</summary>
    Task<IReadOnlyList<ReturnedMaterial>> ReturnOwedAsync(EntityId player) => Task.FromResult<IReadOnlyList<ReturnedMaterial>>([]);

    /// <summary>How often an edit has left something for a player who was gone, since the server started.</summary>
    long Debts => 0;
}

/// <summary>Fallback bank when no Kiln item service is wired.</summary>
public sealed class UnavailableMaterialBank : IMaterialBank
{
    public static UnavailableMaterialBank Instance { get; } = new();
    public bool Available => false;
    public double CostMultiplier(EntityId player) => 1;
    public IReadOnlyDictionary<byte, bool?> CheckUnlocks(EntityId player, IReadOnlyCollection<byte> materials) => new Dictionary<byte, bool?>();
    public bool TryResolveItem(byte material, string? language, out ItemId item, out string name) { item = default; name = ""; return false; }
    public MaterialStockCheck CheckStock(EntityId player, CellBox box, bool admin, IReadOnlyList<MaterialRequirement> requirements) => new(false, []);
    public Task<MaterialChargeOutcome> ChargeAsync(EntityId player, CellBox box, bool admin, IReadOnlyList<MaterialRequirement> requirements, string? language) =>
        Task.FromResult(MaterialChargeOutcome.Failed("unavailable"));
}

/// <summary>Evaluation of material requirements for one planned edit.</summary>
public sealed record MaterialEvaluation(bool Free, bool Ok, IReadOnlyList<MaterialRequirement> Requirements, IReadOnlyList<MaterialShortage> Missing,
    byte? UnplaceableMaterial = null, string? Error = null)
{
    public static MaterialEvaluation FreeResult { get; } = new(true, true, [], []);
    internal double Multiplier { get; init; } = 1.0;
    internal IReadOnlyDictionary<byte, long>? ChargedCells { get; init; }
    internal IReadOnlyDictionary<byte, uint>? MaterialItems { get; init; }
}

/// <summary>Central survival material check, preview summary, atomic deduction and rollback refund gate.</summary>
public static class MaterialCostGate
{
    private const int MaxListedItems = 5;

    /// <summary>Whether survival material costs apply to <paramref name="ctx"/> (server setting on, not admin-bypassed,
    /// not in Creative mode / BuildCost=0).</summary>
    public static bool IsActive(OperationContext ctx)
    {
        if (ctx.Services is not { } services) return false;
        var settings = services.Settings;
        if (!settings.RequireMaterials) return false;
        if (settings.AdminsBuildFree && ctx.Grant.Admin) return false;
        return services.Materials.CostMultiplier(ctx.Caller.Player) > 0;
    }

    /// <summary>Resolves required items and checks stock without taking anything.</summary>
    public static MaterialEvaluation Evaluate(OperationContext ctx, IReadOnlyDictionary<byte, long> cellsByMaterial, CellBox box)
    {
        if (!IsActive(ctx)) return MaterialEvaluation.FreeResult;
        var positive = new List<(byte Material, long Cells)>();
        foreach (var (material, count) in cellsByMaterial)
            if (material != 0 && count > 0) positive.Add((material, count));
        if (positive.Count == 0) return MaterialEvaluation.FreeResult;
        positive.Sort((a, b) => a.Material.CompareTo(b.Material));

        var bank = ctx.Services!.Materials;
        if (!bank.Available)
            return new MaterialEvaluation(false, false, [], [], Error: ShaperLocale.In(ctx.Language, "errors.materials.unavailable"));

        double multiplier = bank.CostMultiplier(ctx.Caller.Player);
        if (multiplier <= 0) return MaterialEvaluation.FreeResult;

        var resolved = new List<(byte Material, long Cells, ItemId Item, string Name)>(positive.Count);
        foreach (var (material, cells) in positive)
        {
            if (!bank.TryResolveItem(material, ctx.Language, out var item, out var name) || item.IsNone)
            {
                string label = ctx.MaterialName(material);
                return new MaterialEvaluation(false, false, [], [], UnplaceableMaterial: material,
                    Error: ShaperLocale.In(ctx.Language, "errors.materials.unplaceable", label, material));
            }
            resolved.Add((material, cells, item, string.IsNullOrWhiteSpace(name) ? KernelArgs.MaterialName(material) : name));
        }

        var byItem = new Dictionary<uint, MaterialRequirement>();
        var ordered = new List<uint>();
        var chargedCells = new Dictionary<byte, long>(resolved.Count);
        var materialItems = new Dictionary<byte, uint>(resolved.Count);
        var unlocks = bank.CheckUnlocks(ctx.Caller.Player, resolved.Select(row => row.Material).ToArray());
        foreach (var (material, cells, item, label) in resolved)
        {
            if (!unlocks.TryGetValue(material, out bool? unlocked) || unlocked != true)
            {
                ctx.Named(label, item);
                return new MaterialEvaluation(false, false, [], [], Error: unlocked == false
                    ? ShaperLocale.In(ctx.Language, "errors.materials.locked", label, material)
                    : ShaperLocale.In(ctx.Language, "errors.materials.unknown_unlock", label, material));
            }
            long required = ScaleCount(cells, multiplier);
            chargedCells[material] = cells;
            materialItems[material] = item.Value;
            if (byItem.TryGetValue(item.Value, out var existing))
            {
                byItem[item.Value] = existing with { Required = AddSaturated(existing.Required, required) };
            }
            else
            {
                ordered.Add(item.Value);
                byItem[item.Value] = new MaterialRequirement(material, item, label, required);
            }
        }
        var requirements = ordered.Select(id => byItem[id]).ToArray();
        var stock = bank.CheckStock(ctx.Caller.Player, box, ctx.Grant.Admin, requirements);
        return new MaterialEvaluation(false, stock.Ok, requirements, stock.Missing)
        {
            Multiplier = multiplier,
            ChargedCells = chargedCells,
            MaterialItems = materialItems,
        };
    }

    private static long ScaleCount(long cells, double multiplier)
    {
        double scaled = cells * multiplier;
        return scaled >= long.MaxValue ? long.MaxValue : Math.Max(1L, (long)Math.Ceiling(scaled));
    }

    private static long AddSaturated(long a, long b) => a > long.MaxValue - b ? long.MaxValue : a + b;

    /// <summary>Formats a preview cost or shortage note and writes <c>cost.*</c> fields into <paramref name="data"/>.</summary>
    public static string PreviewNote(OperationContext ctx, MaterialEvaluation evaluation, ShaperArgs data)
    {
        if (evaluation.Free) return "";
        data.Set("cost.ok", evaluation.Ok);
        if (evaluation.Error is not null)
        {
            data.Set("cost.error", evaluation.Error);
            return " " + evaluation.Error;
        }
        string needed = FormatRequirements(ctx, evaluation.Requirements);
        data.Set("cost.summary", needed);
        if (evaluation.Ok)
            return " " + ShaperLocale.In(ctx.Language, "ops.cost.preview_ready", needed);
        string missing = FormatMissing(ctx, evaluation.Missing);
        data.Set("cost.missing", missing);
        return " " + ShaperLocale.In(ctx.Language, "ops.cost.preview_short", missing);
    }

    /// <summary>Evaluates and atomically deducts required materials before a world edit. Returns either a committed
    /// <see cref="MaterialPayment"/> or a clean refusal.</summary>
    public static async Task<(MaterialPayment? Payment, OperationOutcome? Refusal)> ChargeAsync(OperationContext ctx,
        IReadOnlyDictionary<byte, long> cellsByMaterial, CellBox box)
    {
        var eval = Evaluate(ctx, cellsByMaterial, box);
        if (eval.Free) return (MaterialPayment.Free, null);
        if (eval.Error is not null)
            return (null, OperationOutcome.Refused(RefusalCode.InsufficientMaterials, eval.Error));
        if (!eval.Ok)
            return (null, OperationOutcome.Refused(RefusalCode.InsufficientMaterials,
                ShaperLocale.In(ctx.Language, "errors.materials.short", FormatMissing(ctx, eval.Missing))));

        var charged = await ctx.Services!.Materials.ChargeAsync(ctx.Caller.Player, box, ctx.Grant.Admin, eval.Requirements, ctx.Language);
        if (charged.Ok)
        {
            charged.Payment.SetAccounting(eval.ChargedCells, eval.Multiplier, eval.MaterialItems);
            return (charged.Payment, null);
        }
        if (charged.Missing.Count > 0)
            return (null, OperationOutcome.Refused(RefusalCode.InsufficientMaterials,
                ShaperLocale.In(ctx.Language, "errors.materials.short", FormatMissing(ctx, charged.Missing))));
        // Kiln's reason is a technical English line: for the server's log, not for the player.
        ctx.Services.Log($"Kiln Shaper: taking survival materials from player {ctx.Caller.Player.Value} failed: {charged.FailureReason}");
        return (null, OperationOutcome.Refused(RefusalCode.InsufficientMaterials, ShaperLocale.In(ctx.Language, "errors.materials.charge_failed")));
    }

    /// <summary>Refunds <paramref name="payment"/> when the edit changed zero cells or was rolled back completely, returning
    /// a player-facing note (or empty string when no refund ran).</summary>
    public static Task<string> RefundIfUnchangedAsync(OperationContext ctx, MaterialPayment payment, bool succeeded, long cellsChanged, bool rolledBack = false) =>
        RefundUnusedAsync(ctx, payment, rolledBack, cellsChanged);

    /// <summary>Refunds unused paid materials after a rolled-back, zero-change, skipped, or partially stopped edit.</summary>
    public static async Task<string> RefundUnusedAsync(OperationContext ctx, MaterialPayment payment, bool rolledBack, long cellsChanged,
        IReadOnlyDictionary<byte, long>? writtenCells = null)
    {
        if (!payment.Paid) return "";
        MaterialRefundOutcome outcome;
        if (rolledBack || cellsChanged <= 0)
        {
            outcome = await payment.RefundAsync();
        }
        else
        {
            if (payment.ChargedCells is not { Count: > 0 } charged || payment.MaterialItems is not { } matToItem)
                return "";
            if (writtenCells is null)
            {
                if (charged.Count != 1) return "";
                var single = charged.First();
                writtenCells = new Dictionary<byte, long> { [single.Key] = Math.Min(single.Value, cellsChanged) };
            }
            var usedByItem = new Dictionary<uint, long>();
            foreach (var (mat, planned) in charged)
            {
                if (!matToItem.TryGetValue(mat, out uint itemId)) continue;
                long actual = writtenCells.TryGetValue(mat, out long w) ? Math.Min(planned, Math.Max(0L, w)) : 0L;
                if (actual <= 0) continue;
                long used = actual >= planned ? ScaleCount(planned, payment.Multiplier) : ScaleCount(actual, payment.Multiplier);
                usedByItem[itemId] = AddSaturated(usedByItem.GetValueOrDefault(itemId), used);
            }
            var excessByItem = new Dictionary<uint, long>();
            foreach (var req in payment.Requirements)
            {
                long used = Math.Min(req.Required, usedByItem.GetValueOrDefault(req.Item.Value));
                long excess = req.Required - used;
                if (excess > 0) excessByItem[req.Item.Value] = excess;
            }
            if (excessByItem.Count == 0) return "";
            outcome = await payment.RefundExcessAsync(excessByItem);
        }
        if (outcome.Complete)
            return outcome.Refunded > 0 ? " " + ShaperLocale.In(ctx.Language, "ops.cost.refunded") : "";
        ctx.Services?.Log($"Kiln Shaper: survival material refund for player {ctx.Caller.Player.Value} returned {outcome.Refunded} and could not return {outcome.Unreturned}.");
        return " " + ShaperLocale.In(ctx.Language, "ops.cost.refund_partial", outcome.Unreturned);
    }

    private static string FormatRequirements(OperationContext ctx, IReadOnlyList<MaterialRequirement> requirements)
    {
        var shown = requirements.Take(MaxListedItems)
            .Select(r => ShaperLocale.In(ctx.Language, "ops.cost.item_count", ctx.Named(r.Name, r.Item), r.Required));
        string list = string.Join(", ", shown);
        if (requirements.Count > MaxListedItems)
            list += " " + ShaperLocale.In(ctx.Language, "ops.cost.more", requirements.Count - MaxListedItems);
        return list;
    }

    private static string FormatMissing(OperationContext ctx, IReadOnlyList<MaterialShortage> missing)
    {
        var shown = missing.Take(MaxListedItems)
            .Select(s => ShaperLocale.In(ctx.Language, "ops.cost.short_item", ctx.Named(s.Name, s.Item), s.Required, s.Available, s.Missing));
        string list = string.Join(", ", shown);
        if (missing.Count > MaxListedItems)
            list += " " + ShaperLocale.In(ctx.Language, "ops.cost.more", missing.Count - MaxListedItems);
        return list;
    }
}

/// <summary>Tracks per-material cells actually written via compare-and-write chunks so partial or skipped survival builds
/// refund unused charged items cleanly without risking duplicates.</summary>
internal sealed class MaterialWriteTracker
{
    public KernelPlan? CurrentPlan { get; set; }
    public Dictionary<byte, long> Written { get; } = [];
    public Action<CellIo.ChunkWrite> Handler => Observe;

    public static MaterialWriteTracker? For(MaterialPayment payment, KernelPlan plan) =>
        payment.Paid ? new() { CurrentPlan = plan } : null;

    public void Observe(CellIo.ChunkWrite chunk)
    {
        if (CurrentPlan is not { } plan) return;
        var b = chunk.Box;
        var mask = chunk.Mask;
        int idx = 0;
        for (int z = 0; z < b.SizeZ; z++)
        for (int y = 0; y < b.SizeY; y++)
        for (int x = 0; x < b.SizeX; x++, idx++)
        {
            if (idx >= mask.Length || !mask[idx]) continue;
            if (!plan.TryGet(new CellPos(b.X + x, b.Y + y, b.Z + z), out var planned)) continue;
            var before = planned.Before;
            var after = planned.After;
            if (!after.IsAir && after.Material != 0 && (before.IsAir || before.Material != after.Material))
                Written[after.Material] = Written.GetValueOrDefault(after.Material) + 1;
        }
    }
}

/// <summary>Seam over static Kiln item, base and player rule APIs so <see cref="KilnMaterialBank"/> can be exercised
/// against fake receipts and base membership in tests.</summary>
internal interface IKilnMaterialApi
{
    bool ItemsAvailable { get; }
    bool ItemStacksAvailable { get; }
    bool BasesReadable { get; }
    IReadOnlyDictionary<byte, bool?> CheckUnlocks(EntityId player, IReadOnlyCollection<byte> materials);
    bool CreativeIsOn(EntityId player);
    double? TryBuildCost(EntityId player);
    bool TryResolvePlacingItem(byte material, string language, out ItemId item, out string? displayName);
    /// <summary>What digging the material gives, or none.</summary>
    ItemId DugItem(byte material);
    IEnumerable<ItemInfo> AllItems { get; }
    ItemInfo? GetItem(ItemId item);
    byte MaterialOfItem(uint itemId);
    InventoryContents? ReadItems(EntityId owner);
    Task<CostReceipt> TakeReceiptAsync(EntityId owner, InventorySlot slot, int count, Guid requestId);
    Task<CostReceipt> RefundReceiptAsync(CostReceipt receipt, Guid requestId);
    Task<ItemsResult> TakeItemsAsync(EntityId owner, ItemId item, int count, SlotId slot);
    Task<ItemsResult> GiveItemsAsync(EntityId owner, ItemId item, int count, SlotId? slot);
    /// <summary>The Steam id of the player who has this entity id now; 0 when nobody does or it isn't known.</summary>
    ulong SteamIdOf(EntityId player);
    /// <summary>What the account is owed in this world, or null.</summary>
    OwedMaterials? Owed(ulong steamId);
    /// <summary>Saves what the account is owed with the world (null: nothing any more). False when it can't be saved here.</summary>
    bool SaveOwed(ulong steamId, OwedMaterials? owed);
    BaseInfo? StandingBase(EntityId player);
    IReadOnlyList<BaseInfo> AllBases { get; }
    bool? CanBuildInBase(EntityId player, BaseInfo @base);
    IReadOnlyList<EntityId> BaseStorage(BaseId id);
}

internal sealed class LiveKilnMaterialApi : IKilnMaterialApi
{
    public static LiveKilnMaterialApi Instance { get; } = new();
    public bool ItemsAvailable => Items.Available;
    public bool ItemStacksAvailable => ItemCosts.StacksAvailable;
    public bool BasesReadable => Bases.Available && Capabilities.Is(Bases.Capability);
    public IReadOnlyDictionary<byte, bool?> CheckUnlocks(EntityId player, IReadOnlyCollection<byte> materials) =>
        MaterialUnlocks.Check(player, materials);
    public bool CreativeIsOn(EntityId player) => Creative.IsOn(player);
    public double? TryBuildCost(EntityId player) => Rules.Available ? Rules.Of(player).BuildCost : null;
    public bool TryResolvePlacingItem(byte material, string language, out ItemId item, out string? displayName)
    {
        item = default;
        displayName = null;
        if (!Content.Available || Content.TryGetVoxelMaterials(language) is not { Available: true } catalog ||
            catalog.Get(material) is not { } vm || vm.PlacingItems.Count == 0 || vm.PlacingItems[0].IsNone)
            return false;
        item = vm.PlacingItems[0];
        displayName = vm.DisplayName;
        return true;
    }
    public ItemId DugItem(byte material) =>
        Content.Available ? Content.TryGetVoxelMaterials(ShaperLocale.English)?.Get(material)?.LootItem ?? default : default;
    public IEnumerable<ItemInfo> AllItems => Items.All;
    public ItemInfo? GetItem(ItemId item) => Items.Get(item);
    public byte MaterialOfItem(uint itemId) => Build.Available ? Build.MaterialOf(itemId) : (byte)0;
    public InventoryContents? ReadItems(EntityId owner) => Items.Available ? Items.Read(owner) : null;
    public Task<CostReceipt> TakeReceiptAsync(EntityId owner, InventorySlot slot, int count, Guid requestId) =>
        ItemCosts.StacksAvailable
            ? ItemCosts.Take(ItemSelection.Of(EntityRef.Of(owner), slot), count, requestId)
            : throw new KilnUnavailableException("items.costs.exact");
    public Task<CostReceipt> RefundReceiptAsync(CostReceipt receipt, Guid requestId) =>
        ItemCosts.StacksAvailable
            ? ItemCosts.Refund(receipt, requestId)
            : throw new KilnUnavailableException("items.costs.exact");
    public Task<ItemsResult> TakeItemsAsync(EntityId owner, ItemId item, int count, SlotId slot) =>
        Items.Available
            ? Items.Take(owner, item, count, from: slot, exactSlot: true)
            : throw new KilnUnavailableException("kiln.items");
    public Task<ItemsResult> GiveItemsAsync(EntityId owner, ItemId item, int count, SlotId? slot) =>
        Items.Available
            ? Items.Give(owner, item, count, slot: slot)
            : throw new KilnUnavailableException("kiln.items");

    private const string OwedKey = "owed-materials";
    public ulong SteamIdOf(EntityId player) => Players.Available && Players.Find(player) is { } who ? who.SteamId : 0;
    public OwedMaterials? Owed(ulong steamId) =>
        Capabilities.Is("kiln.saves") && PlayerData.TryGet<OwedMaterials>(steamId, OwedKey, out var owed) ? owed : null;
    public bool SaveOwed(ulong steamId, OwedMaterials? owed)
    {
        if (!Capabilities.Is("kiln.saves")) return false;
        if (owed is null) PlayerData.Remove(steamId, OwedKey);
        else PlayerData.Set(steamId, OwedKey, owed);
        return true;
    }
    public BaseInfo? StandingBase(EntityId player) =>
        Bases.Available && Capabilities.Is(Bases.Capability) ? Bases.Of(player) : null;
    public IReadOnlyList<BaseInfo> AllBases =>
        Bases.Available && Capabilities.Is(Bases.Capability) ? Bases.All : [];
    public bool? CanBuildInBase(EntityId player, BaseInfo @base) =>
        Bases.MayBuildAvailable && Players.Available && Players.Find(player) is { } who
            ? Bases.MayBuild(who, @base).Allowed
            : null;
    public IReadOnlyList<EntityId> BaseStorage(BaseId id) =>
        Bases.Available && Capabilities.Is(Bases.Capability) ? Bases.Storage(id) : [];
}

/// <summary>Live server implementation of <see cref="IMaterialBank"/> backed by Kiln.Items, Kiln.ItemCosts, Kiln.Blocks
/// (<c>Bases.Storage</c> Magic chests), Kiln.Content (<c>TryGetVoxelMaterials</c>) and Kiln.Rules (<c>Creative</c> /
/// <c>Rules.Of</c>). Tick thread.</summary>
[ServerOnly]
internal sealed class KilnMaterialBank(IShaperWorld world, Action<string>? log = null, IKilnMaterialApi? api = null) : IMaterialBank
{
    private readonly IKilnMaterialApi api = api ?? LiveKilnMaterialApi.Instance;
    private Dictionary<byte, (ItemId Item, string Name)>? fallbackMap;

    public bool Available => api.ItemsAvailable;
    public IReadOnlyDictionary<byte, bool?> CheckUnlocks(EntityId player, IReadOnlyCollection<byte> materials) =>
        api.CheckUnlocks(player, materials);

    public double CostMultiplier(EntityId player)
    {
        if (player.IsNone) return 1.0;
        try
        {
            if (api.CreativeIsOn(player)) return 0.0;
        }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException) { }
        try
        {
            if (api.TryBuildCost(player) is { } cost && double.IsFinite(cost))
                return cost <= 0 ? 0.0 : cost;
        }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException) { }
        return 1.0;
    }

    public bool TryResolveItem(byte material, string? language, out ItemId item, out string name)
    {
        item = default;
        name = "";
        if (material == 0) return false;
        try
        {
            string lang = string.IsNullOrWhiteSpace(language) ? ShaperLocale.English : language;
            if (api.TryResolvePlacingItem(material, lang, out var placing, out var display) && !placing.IsNone)
            {
                item = placing;
                name = !string.IsNullOrWhiteSpace(display) ? display
                    : (api.ItemsAvailable ? api.GetItem(placing)?.DisplayName : null) ?? KernelArgs.MaterialName(material);
                return true;
            }
        }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException) { }

        if (api.ItemsAvailable)
        {
            try
            {
                if (fallbackMap is not { Count: > 0 })
                {
                    var built = new Dictionary<byte, (ItemId, string)>();
                    foreach (var info in api.AllItems)
                    {
                        byte mat = api.MaterialOfItem(info.Id.Value);
                        if (mat != 0 && !built.ContainsKey(mat))
                            built[mat] = (info.Id, !string.IsNullOrWhiteSpace(info.DisplayName) ? info.DisplayName! : KernelArgs.MaterialName(mat));
                    }
                    fallbackMap = built;
                }
                if (fallbackMap.TryGetValue(material, out var found))
                {
                    item = found.Item;
                    name = found.Name;
                    return true;
                }
            }
            catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException) { }
        }
        return false;
    }

    public ItemId NamedAfter(byte material)
    {
        if (TryResolveItem(material, null, out var item, out _) && !item.IsNone) return item;
        try { return api.DugItem(material); }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException) { return default; }
    }

    public MaterialStockCheck CheckStock(EntityId player, CellBox box, bool admin, IReadOnlyList<MaterialRequirement> requirements)
    {
        if (!api.ItemsAvailable) return new(false, requirements.Select(r => new MaterialShortage(r.Material, r.Item, r.Name, r.Required, 0)).ToArray());
        var counts = new Dictionary<uint, long>();
        foreach (var owner in Sources(player, box, admin))
        {
            InventoryContents? inv;
            try { inv = api.ReadItems(owner); }
            catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException) { continue; }
            if (inv is null) continue;
            foreach (var slot in inv.Slots)
            {
                if (slot.IsEmpty || !slot.ItemEntity.IsNone || slot.Count <= 0 || slot.Item.IsNone) continue;
                counts[slot.Item.Value] = counts.GetValueOrDefault(slot.Item.Value) + slot.Count;
            }
        }
        var missing = new List<MaterialShortage>();
        foreach (var req in requirements)
        {
            long have = counts.GetValueOrDefault(req.Item.Value);
            if (have < req.Required) missing.Add(new(req.Material, req.Item, req.Name, req.Required, have));
        }
        return new(missing.Count == 0, missing);
    }

    public async Task<MaterialChargeOutcome> ChargeAsync(EntityId player, CellBox box, bool admin, IReadOnlyList<MaterialRequirement> requirements, string? language)
    {
        if (!api.ItemsAvailable) return MaterialChargeOutcome.Failed("items unavailable");
        var sources = Sources(player, box, admin);
        var inventories = new List<(EntityId Owner, InventoryContents Contents)>(sources.Count);
        foreach (var owner in sources)
        {
            InventoryContents? inv;
            try { inv = api.ReadItems(owner); }
            catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException) { continue; }
            if (inv is not null) inventories.Add((owner, inv));
        }

        // Plan exact per-slot takes in bag-first, then Magic-chest order before taking anything.
        var plan = new List<PlannedTake>();
        var missing = new List<MaterialShortage>();
        foreach (var req in requirements)
        {
            long left = req.Required;
            long have = 0;
            foreach (var (owner, inv) in inventories)
            {
                foreach (var slot in inv.Slots)
                {
                    if (slot.IsEmpty || !slot.ItemEntity.IsNone || slot.Count <= 0 || slot.Item != req.Item) continue;
                    have += slot.Count;
                    if (left <= 0) continue;
                    int take = (int)Math.Min(left, Math.Min(slot.Count, ItemCosts.MaxCount));
                    plan.Add(new(owner, slot, take));
                    left -= take;
                }
            }
            if (left > 0) missing.Add(new(req.Material, req.Item, req.Name, req.Required, have));
        }
        if (missing.Count > 0) return MaterialChargeOutcome.Short(missing);

        var payer = new Payer(player, api.SteamIdOf(player));
        if (api.ItemStacksAvailable)
            return await ChargeExactAsync(payer, requirements, plan);
        return await ChargeFallbackAsync(payer, requirements, plan);
    }

    /// <summary>Who paid. Their entity id goes to the next player once they leave, so a refund checks the account too.</summary>
    private readonly record struct Payer(EntityId Player, ulong SteamId);

    /// <summary>The items go back to a bag whose player has left: they are owed instead. False: give them back as usual.</summary>
    private bool OweIfGone(Payer payer, EntityId owner, ItemId item, long count)
    {
        if (payer.SteamId == 0 || owner != payer.Player || count <= 0) return false;
        try
        {
            if (api.SteamIdOf(owner) == payer.SteamId) return false;
            if (!Owe(payer.SteamId, new() { [item.Value] = count })) return false;
            Debts++;
            return true;
        }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException or InvalidDataException)
        {
            log?.Invoke($"Kiln Shaper: {count} of item {item} owed to a player who left could not be saved: {e.Message}");
            return false;
        }
    }

    public long Debts { get; private set; }

    private bool Owe(ulong steamId, Dictionary<uint, long> items)
    {
        var all = new Dictionary<uint, long>(api.Owed(steamId)?.Items ?? []);
        foreach (var (item, count) in items)
        {
            all[item] = all.GetValueOrDefault(item) + count;
            if (all[item] <= 0) all.Remove(item);
        }
        return api.SaveOwed(steamId, all.Count == 0 ? null : new OwedMaterials { Items = all });
    }

    public async Task<IReadOnlyList<ReturnedMaterial>> ReturnOwedAsync(EntityId player)
    {
        ulong steamId = api.SteamIdOf(player);
        if (steamId == 0 || !api.ItemsAvailable || api.Owed(steamId) is not { Items.Count: > 0 } owed) return [];
        var given = new List<ReturnedMaterial>();
        foreach (uint id in owed.Items.Keys.ToArray())
        {
            // Giving takes a tick or more: they may have left, and their entity id gone to the next player.
            if (api.SteamIdOf(player) != steamId) break;
            // Or they left and came back, and a second look has given them this one meanwhile.
            long count = api.Owed(steamId)?.Items.GetValueOrDefault(id) ?? 0;
            if (count <= 0) continue;
            var item = new ItemId(id);
            int part = (int)Math.Min(count, ItemCosts.MaxCount); // the most Kiln gives at once; the rest comes next time
            // Off the list first, so that nothing is given twice; what doesn't fit goes back on it.
            if (!Owe(steamId, new() { [id] = -part })) break;
            int got = 0;
            try
            {
                var result = await api.GiveItemsAsync(player, item, part, null);
                if (result.Succeeded) got = result.Done;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                log?.Invoke($"Kiln Shaper: giving player {player.Value} the {part} of item {item} they are owed failed: {e.Message}");
            }
            if (got > 0) given.Add(new(api.GetItem(item)?.DisplayName is { Length: > 0 } name ? name : item.ToString(), got));
            if (got < part) Owe(steamId, new() { [id] = part - got });
        }
        return given;
    }

    private sealed record PlannedTake(EntityId Owner, InventorySlot Slot, int Count);
    private sealed record FallbackTake(EntityId Owner, ItemId Item, SlotId Slot, int Count);

    private async Task<MaterialChargeOutcome> ChargeExactAsync(Payer payer, IReadOnlyList<MaterialRequirement> requirements, List<PlannedTake> plan)
    {
        var taken = new List<(PlannedTake Step, CostReceipt Receipt)>(plan.Count);
        foreach (var step in plan)
        {
            CostReceipt receipt;
            try
            {
                receipt = await api.TakeReceiptAsync(step.Owner, step.Slot, step.Count, Guid.NewGuid());
            }
            catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException or ArgumentException)
            {
                await RefundReceiptsAsync(payer, taken);
                return MaterialChargeOutcome.Failed(e.Message);
            }
            if (receipt.Uncertain)
            {
                log?.Invoke($"Kiln Shaper survival cost uncertain for item {step.Slot.Item} (owner {step.Owner.Value}): {receipt.Reason}");
                await RefundReceiptsAsync(payer, taken);
                return MaterialChargeOutcome.Failed(string.IsNullOrWhiteSpace(receipt.Reason) ? "uncertain inventory change" : receipt.Reason);
            }
            if (!receipt.Committed || receipt.Taken < step.Count)
            {
                if (receipt.Committed && receipt.Taken > 0) taken.Add((step, receipt));
                await RefundReceiptsAsync(payer, taken);
                string why = !string.IsNullOrWhiteSpace(receipt.Reason) ? receipt.Reason : receipt.Refusal.ToString();
                return MaterialChargeOutcome.Failed(why);
            }
            taken.Add((step, receipt));
        }
        return MaterialChargeOutcome.Charged(new MaterialPayment(
            requirements,
            () => RefundReceiptsAsync(payer, taken),
            excess => RefundExcessExactAsync(payer, taken, excess)));
    }

    private async Task<(long Refunded, long Unreturned)> TryRefundReceiptAsync(Payer payer, EntityId owner, CostReceipt r, string context)
    {
        if (!r.Committed || r.Uncertain || r.Taken <= 0) return (0, 0);
        if (OweIfGone(payer, owner, r.Item, r.Taken)) return (r.Taken, 0);
        if (!api.ItemStacksAvailable) return (0, r.Taken);
        try
        {
            var back = await api.RefundReceiptAsync(r, Guid.NewGuid());
            if (back.Uncertain)
            {
                log?.Invoke($"Kiln Shaper {context} uncertain for receipt {r.RequestId}: {back.Reason}");
                return (0, r.Taken);
            }
            int got = back.Committed ? back.Taken : 0;
            return (got, got < r.Taken ? r.Taken - got : 0);
        }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException or ArgumentException)
        {
            log?.Invoke($"Kiln Shaper {context} failed for receipt {r.RequestId}: {e.Message}");
            return (0, r.Taken);
        }
    }

    private async Task<(long Refunded, long Unreturned)> TryGiveBackAsync(Payer payer, EntityId owner, ItemId item, int count, SlotId slot, string context)
    {
        if (count <= 0) return (0, 0);
        if (OweIfGone(payer, owner, item, count)) return (count, 0);
        if (!api.ItemsAvailable) return (0, count);
        try
        {
            var given = await api.GiveItemsAsync(owner, item, count, slot);
            int got = given.Succeeded ? given.Done : 0;
            return (got, got < count ? count - got : 0);
        }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException)
        {
            log?.Invoke($"Kiln Shaper {context} failed for owner {owner.Value}: {e.Message}");
            return (0, count);
        }
    }

    private async Task<MaterialRefundOutcome> RefundReceiptsAsync(Payer payer, List<(PlannedTake Step, CostReceipt Receipt)> taken)
    {
        long refunded = 0, unreturned = 0;
        for (int i = taken.Count - 1; i >= 0; i--)
        {
            var (got, lost) = await TryRefundReceiptAsync(payer, taken[i].Step.Owner, taken[i].Receipt, "survival refund");
            refunded += got;
            unreturned += lost;
        }
        return new(unreturned == 0, refunded, unreturned);
    }

    private async Task<MaterialRefundOutcome> RefundExcessExactAsync(Payer payer, List<(PlannedTake Step, CostReceipt Receipt)> taken,
        IReadOnlyDictionary<uint, long> excessByItem)
    {
        var remaining = new Dictionary<uint, long>(excessByItem);
        long refunded = 0, unreturned = 0;
        for (int i = taken.Count - 1; i >= 0; i--)
        {
            var (step, r) = taken[i];
            if (!r.Committed || r.Uncertain || r.Taken <= 0) continue;
            long need = remaining.GetValueOrDefault(r.Item.Value);
            if (need <= 0) continue;
            if (r.Taken <= need)
            {
                remaining[r.Item.Value] = need - r.Taken;
                var (got, lost) = await TryRefundReceiptAsync(payer, step.Owner, r, "survival partial refund");
                refunded += got;
                unreturned += lost;
                continue;
            }
            int give = (int)need;
            remaining[r.Item.Value] = 0;
            var (given, missing) = await TryGiveBackAsync(payer, step.Owner, step.Slot.Item, give, step.Slot.Slot, "survival partial give-back");
            refunded += given;
            unreturned += missing;
        }
        foreach (long left in remaining.Values)
            if (left > 0) unreturned += left;
        return new(unreturned == 0, refunded, unreturned);
    }

    private async Task<MaterialChargeOutcome> ChargeFallbackAsync(Payer payer, IReadOnlyList<MaterialRequirement> requirements, List<PlannedTake> plan)
    {
        var taken = new List<FallbackTake>(plan.Count);
        foreach (var step in plan)
        {
            ItemsResult res;
            try
            {
                res = await api.TakeItemsAsync(step.Owner, step.Slot.Item, step.Count, step.Slot.Slot);
            }
            catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException)
            {
                await RefundFallbackAsync(payer, taken);
                return MaterialChargeOutcome.Failed(e.Message);
            }
            if (res.Done > 0) taken.Add(new(step.Owner, step.Slot.Item, step.Slot.Slot, res.Done));
            if (!res.Ok || res.Done < step.Count)
            {
                await RefundFallbackAsync(payer, taken);
                return MaterialChargeOutcome.Failed(string.IsNullOrWhiteSpace(res.Message) ? res.Status.ToString() : res.Message);
            }
        }
        return MaterialChargeOutcome.Charged(new MaterialPayment(
            requirements,
            () => RefundFallbackAsync(payer, taken),
            excess => RefundExcessFallbackAsync(payer, taken, excess)));
    }

    private async Task<MaterialRefundOutcome> RefundFallbackAsync(Payer payer, List<FallbackTake> taken)
    {
        long refunded = 0, unreturned = 0;
        for (int i = taken.Count - 1; i >= 0; i--)
        {
            var t = taken[i];
            var (got, lost) = await TryGiveBackAsync(payer, t.Owner, t.Item, t.Count, t.Slot, "survival fallback refund");
            refunded += got;
            unreturned += lost;
        }
        return new(unreturned == 0, refunded, unreturned);
    }

    private async Task<MaterialRefundOutcome> RefundExcessFallbackAsync(Payer payer, List<FallbackTake> taken, IReadOnlyDictionary<uint, long> excessByItem)
    {
        var remaining = new Dictionary<uint, long>(excessByItem);
        long refunded = 0, unreturned = 0;
        for (int i = taken.Count - 1; i >= 0; i--)
        {
            var t = taken[i];
            long need = remaining.GetValueOrDefault(t.Item.Value);
            if (need <= 0) continue;
            int give = (int)Math.Min(need, t.Count);
            remaining[t.Item.Value] = need - give;
            var (got, lost) = await TryGiveBackAsync(payer, t.Owner, t.Item, give, t.Slot, "survival partial fallback refund");
            refunded += got;
            unreturned += lost;
        }
        foreach (long left in remaining.Values)
            if (left > 0) unreturned += left;
        return new(unreturned == 0, refunded, unreturned);
    }

    /// <summary>Lists the player's inventory first, then Magic chests from bases they stand in or edit into, always checking
    /// <see cref="Bases.MayBuild"/> (even when <paramref name="admin"/> is true) so one player never drains another player's
    /// chests.</summary>
    internal List<EntityId> Sources(EntityId player, CellBox box, bool admin)
    {
        _ = admin;
        var owners = new List<EntityId>();
        var seenOwners = new HashSet<uint>();
        if (!player.IsNone && seenOwners.Add(player.Value)) owners.Add(player);
        if (!api.BasesReadable) return owners;

        var seenBases = new HashSet<BaseId>();
        var bases = new List<BaseInfo>();
        if (!player.IsNone)
        {
            try
            {
                if (api.StandingBase(player) is { } standing && seenBases.Add(standing.Id))
                    bases.Add(standing);
            }
            catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException) { }
        }
        if (!box.IsEmpty && world.Available)
        {
            try
            {
                foreach (var b in api.AllBases)
                {
                    if (seenBases.Contains(b.Id)) continue;
                    var area = CellBox.FromCorners(world.CellOf(b.Min), world.CellOf(b.Max));
                    if (Selections.BoxMath.Overlaps(area, box) && seenBases.Add(b.Id))
                        bases.Add(b);
                }
            }
            catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException or OverflowException) { }
        }

        // Fail closed if base build permissions cannot be verified so neither players nor admins-pay can spend another player's Magic chests.
        foreach (var b in bases)
        {
            bool? allowed;
            try { allowed = api.CanBuildInBase(player, b); }
            catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException) { continue; }
            if (allowed != true) continue;
            IReadOnlyList<EntityId> chests;
            try { chests = api.BaseStorage(b.Id); }
            catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException) { continue; }
            foreach (var chest in chests)
                if (!chest.IsNone && seenOwners.Add(chest.Value)) owners.Add(chest);
        }
        return owners;
    }
}
