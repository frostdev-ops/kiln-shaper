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

/// <summary>A committed material payment that can be refunded cleanly if the build fails, is rolled back, or changes zero cells.</summary>
public sealed class MaterialPayment
{
    private readonly Func<Task<MaterialRefundOutcome>>? refund;
    private bool refunded;

    /// <summary>No items were charged.</summary>
    public static MaterialPayment Free { get; } = new([], null);

    /// <summary>Creates a payment backed by <paramref name="refund"/>.</summary>
    public MaterialPayment(IReadOnlyList<MaterialRequirement> requirements, Func<Task<MaterialRefundOutcome>>? refund)
    {
        Requirements = requirements;
        this.refund = refund;
    }

    /// <summary>The requirements that were paid.</summary>
    public IReadOnlyList<MaterialRequirement> Requirements { get; }

    /// <summary>Whether any items were actually deducted.</summary>
    public bool Paid => refund is not null && Requirements.Count > 0;

    /// <summary>Refunds every deducted item at most once.</summary>
    public async Task<MaterialRefundOutcome> RefundAsync()
    {
        if (refunded || refund is null) return new(true, 0, 0);
        refunded = true;
        return await refund();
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

    /// <summary>Maps a voxel material id (1..255) to its placing game item id and player-facing name in <paramref name="language"/>.</summary>
    bool TryResolveItem(byte material, string? language, out ItemId item, out string name);

    /// <summary>Checks available stock across the player's bag and accessible base Magic chests without modifying anything.</summary>
    MaterialStockCheck CheckStock(EntityId player, CellBox box, bool admin, IReadOnlyList<MaterialRequirement> requirements);

    /// <summary>Atomically deducts <paramref name="requirements"/> (bag first, then accessible base Magic chests). If any
    /// slot fails mid-way, already-taken items are refunded before returning failure.</summary>
    Task<MaterialChargeOutcome> ChargeAsync(EntityId player, CellBox box, bool admin, IReadOnlyList<MaterialRequirement> requirements, string? language);
}

/// <summary>Fallback bank when no Kiln item service is wired.</summary>
public sealed class UnavailableMaterialBank : IMaterialBank
{
    public static UnavailableMaterialBank Instance { get; } = new();
    public bool Available => false;
    public double CostMultiplier(EntityId player) => 1;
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

        var byItem = new Dictionary<uint, MaterialRequirement>();
        var ordered = new List<uint>();
        foreach (var (material, cells) in positive)
        {
            if (!bank.TryResolveItem(material, ctx.Language, out var item, out var name) || item.IsNone)
            {
                string label = KernelArgs.MaterialName(material);
                return new MaterialEvaluation(false, false, [], [], UnplaceableMaterial: material,
                    Error: ShaperLocale.In(ctx.Language, "errors.materials.unplaceable", label, material));
            }
            double scaled = cells * multiplier;
            long required = scaled >= long.MaxValue ? long.MaxValue : Math.Max(1L, (long)Math.Ceiling(scaled));
            if (byItem.TryGetValue(item.Value, out var existing))
            {
                long sum = existing.Required > long.MaxValue - required ? long.MaxValue : existing.Required + required;
                byItem[item.Value] = existing with { Required = sum };
            }
            else
            {
                ordered.Add(item.Value);
                byItem[item.Value] = new MaterialRequirement(material, item, string.IsNullOrWhiteSpace(name) ? KernelArgs.MaterialName(material) : name, required);
            }
        }
        var requirements = ordered.Select(id => byItem[id]).ToArray();
        var stock = bank.CheckStock(ctx.Caller.Player, box, ctx.Grant.Admin, requirements);
        return new MaterialEvaluation(false, stock.Ok, requirements, stock.Missing);
    }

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
        string needed = FormatRequirements(ctx.Language, evaluation.Requirements);
        data.Set("cost.summary", needed);
        if (evaluation.Ok)
            return " " + ShaperLocale.In(ctx.Language, "ops.cost.preview_ready", needed);
        string missing = FormatMissing(ctx.Language, evaluation.Missing);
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
                ShaperLocale.In(ctx.Language, "errors.materials.short", FormatMissing(ctx.Language, eval.Missing))));

        var charged = await ctx.Services!.Materials.ChargeAsync(ctx.Caller.Player, box, ctx.Grant.Admin, eval.Requirements, ctx.Language);
        if (charged.Ok) return (charged.Payment, null);
        if (charged.Missing.Count > 0)
            return (null, OperationOutcome.Refused(RefusalCode.InsufficientMaterials,
                ShaperLocale.In(ctx.Language, "errors.materials.short", FormatMissing(ctx.Language, charged.Missing))));
        return (null, OperationOutcome.Refused(RefusalCode.InsufficientMaterials,
            ShaperLocale.In(ctx.Language, "errors.materials.charge_failed", charged.FailureReason ?? "")));
    }

    /// <summary>Refunds <paramref name="payment"/> when the edit changed zero cells or was rolled back completely, returning
    /// a player-facing note (or empty string when no refund ran).</summary>
    public static async Task<string> RefundIfUnchangedAsync(OperationContext ctx, MaterialPayment payment, bool succeeded, long cellsChanged, bool rolledBack = false)
    {
        if (!payment.Paid || (!rolledBack && succeeded && cellsChanged > 0) || (!rolledBack && cellsChanged > 0))
            return "";
        var outcome = await payment.RefundAsync();
        if (outcome.Complete)
            return outcome.Refunded > 0 ? " " + ShaperLocale.In(ctx.Language, "ops.cost.refunded") : "";
        ctx.Services?.Log($"Kiln Shaper: survival material refund for player {ctx.Caller.Player.Value} returned {outcome.Refunded} and could not return {outcome.Unreturned}.");
        return " " + ShaperLocale.In(ctx.Language, "ops.cost.refund_partial", outcome.Unreturned);
    }

    private static string FormatRequirements(string? language, IReadOnlyList<MaterialRequirement> requirements)
    {
        var shown = requirements.Take(MaxListedItems)
            .Select(r => ShaperLocale.In(language, "ops.cost.item_count", r.Name, r.Required));
        string list = string.Join(", ", shown);
        if (requirements.Count > MaxListedItems)
            list += " " + ShaperLocale.In(language, "ops.cost.more", requirements.Count - MaxListedItems);
        return list;
    }

    private static string FormatMissing(string? language, IReadOnlyList<MaterialShortage> missing)
    {
        var shown = missing.Take(MaxListedItems)
            .Select(s => ShaperLocale.In(language, "ops.cost.short_item", s.Name, s.Required, s.Available, s.Missing));
        string list = string.Join(", ", shown);
        if (missing.Count > MaxListedItems)
            list += " " + ShaperLocale.In(language, "ops.cost.more", missing.Count - MaxListedItems);
        return list;
    }
}

/// <summary>Live server implementation of <see cref="IMaterialBank"/> backed by Kiln.Items, Kiln.ItemCosts, Kiln.Blocks
/// (<c>Bases.Storage</c> Magic chests), Kiln.Content (<c>TryGetVoxelMaterials</c>) and Kiln.Rules (<c>Creative</c> /
/// <c>Rules.Of</c>). Tick thread.</summary>
[ServerOnly]
internal sealed class KilnMaterialBank(IShaperWorld world, Action<string>? log = null) : IMaterialBank
{
    private Dictionary<byte, (ItemId Item, string Name)>? fallbackMap;

    public bool Available => Items.Available;

    public double CostMultiplier(EntityId player)
    {
        if (player.IsNone) return 1.0;
        try
        {
            if (Creative.IsOn(player)) return 0.0;
        }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException) { }
        if (Rules.Available)
        {
            try
            {
                double cost = Rules.Of(player).BuildCost;
                if (double.IsFinite(cost)) return cost <= 0 ? 0.0 : cost;
            }
            catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException) { }
        }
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
            if (Content.Available && Content.TryGetVoxelMaterials(lang) is { Available: true } catalog &&
                catalog.Get(material) is { } vm && vm.PlacingItems.Count > 0)
            {
                var placing = vm.PlacingItems[0];
                if (!placing.IsNone)
                {
                    item = placing;
                    name = !string.IsNullOrWhiteSpace(vm.DisplayName) ? vm.DisplayName
                        : (Items.Available ? Items.Get(placing)?.DisplayName : null) ?? KernelArgs.MaterialName(material);
                    return true;
                }
            }
        }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException) { }

        if (Build.Available && Items.Available)
        {
            if (fallbackMap is not { Count: > 0 })
            {
                var built = new Dictionary<byte, (ItemId, string)>();
                foreach (var info in Items.All)
                {
                    byte mat = Build.MaterialOf(info.Id.Value);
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
        return false;
    }

    public MaterialStockCheck CheckStock(EntityId player, CellBox box, bool admin, IReadOnlyList<MaterialRequirement> requirements)
    {
        if (!Items.Available) return new(false, requirements.Select(r => new MaterialShortage(r.Material, r.Item, r.Name, r.Required, 0)).ToArray());
        var counts = new Dictionary<uint, long>();
        foreach (var owner in Sources(player, box, admin))
        {
            InventoryContents? inv;
            try { inv = Items.Read(owner); }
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
        if (!Items.Available) return MaterialChargeOutcome.Failed("items unavailable");
        var sources = Sources(player, box, admin);
        var inventories = new List<(EntityId Owner, InventoryContents Contents)>(sources.Count);
        foreach (var owner in sources)
        {
            InventoryContents? inv;
            try { inv = Items.Read(owner); }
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

        if (ItemCosts.StacksAvailable)
            return await ChargeExactAsync(requirements, plan);
        return await ChargeFallbackAsync(requirements, plan);
    }

    private sealed record PlannedTake(EntityId Owner, InventorySlot Slot, int Count);
    private sealed record FallbackTake(EntityId Owner, ItemId Item, SlotId Slot, int Count);

    private async Task<MaterialChargeOutcome> ChargeExactAsync(IReadOnlyList<MaterialRequirement> requirements, List<PlannedTake> plan)
    {
        var receipts = new List<CostReceipt>(plan.Count);
        foreach (var step in plan)
        {
            CostReceipt receipt;
            try
            {
                var selection = ItemSelection.Of(EntityRef.Of(step.Owner), step.Slot);
                receipt = await ItemCosts.Take(selection, step.Count, Guid.NewGuid());
            }
            catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException or ArgumentException)
            {
                await RefundReceiptsAsync(receipts);
                return MaterialChargeOutcome.Failed(e.Message);
            }
            if (receipt.Uncertain)
            {
                log?.Invoke($"Kiln Shaper survival cost uncertain for item {step.Slot.Item} (owner {step.Owner.Value}): {receipt.Reason}");
                await RefundReceiptsAsync(receipts);
                return MaterialChargeOutcome.Failed(string.IsNullOrWhiteSpace(receipt.Reason) ? "uncertain inventory change" : receipt.Reason);
            }
            if (!receipt.Committed || receipt.Taken < step.Count)
            {
                if (receipt.Committed && receipt.Taken > 0) receipts.Add(receipt);
                await RefundReceiptsAsync(receipts);
                string why = !string.IsNullOrWhiteSpace(receipt.Reason) ? receipt.Reason : receipt.Refusal.ToString();
                return MaterialChargeOutcome.Failed(why);
            }
            receipts.Add(receipt);
        }
        return MaterialChargeOutcome.Charged(new MaterialPayment(requirements, () => RefundReceiptsAsync(receipts)));
    }

    private async Task<MaterialRefundOutcome> RefundReceiptsAsync(List<CostReceipt> receipts)
    {
        long refunded = 0, unreturned = 0;
        for (int i = receipts.Count - 1; i >= 0; i--)
        {
            var r = receipts[i];
            if (!r.Committed || r.Uncertain || r.Taken <= 0) continue;
            if (!ItemCosts.StacksAvailable)
            {
                unreturned += r.Taken;
                continue;
            }
            try
            {
                var back = await ItemCosts.Refund(r, Guid.NewGuid());
                int got = back.Committed ? back.Taken : 0;
                refunded += got;
                if (got < r.Taken) unreturned += r.Taken - got;
                if (back.Uncertain)
                    log?.Invoke($"Kiln Shaper survival refund uncertain for receipt {r.RequestId}: {back.Reason}");
            }
            catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException or ArgumentException)
            {
                unreturned += r.Taken;
                log?.Invoke($"Kiln Shaper survival refund failed for receipt {r.RequestId}: {e.Message}");
            }
        }
        return new(unreturned == 0, refunded, unreturned);
    }

    private async Task<MaterialChargeOutcome> ChargeFallbackAsync(IReadOnlyList<MaterialRequirement> requirements, List<PlannedTake> plan)
    {
        var taken = new List<FallbackTake>(plan.Count);
        foreach (var step in plan)
        {
            ItemsResult res;
            try
            {
                res = await Items.Take(step.Owner, step.Slot.Item, step.Count, from: step.Slot.Slot, exactSlot: true);
            }
            catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException)
            {
                await RefundFallbackAsync(taken);
                return MaterialChargeOutcome.Failed(e.Message);
            }
            if (res.Done > 0) taken.Add(new(step.Owner, step.Slot.Item, step.Slot.Slot, res.Done));
            if (!res.Ok || res.Done < step.Count)
            {
                await RefundFallbackAsync(taken);
                return MaterialChargeOutcome.Failed(string.IsNullOrWhiteSpace(res.Message) ? res.Status.ToString() : res.Message);
            }
        }
        return MaterialChargeOutcome.Charged(new MaterialPayment(requirements, () => RefundFallbackAsync(taken)));
    }

    private async Task<MaterialRefundOutcome> RefundFallbackAsync(List<FallbackTake> taken)
    {
        long refunded = 0, unreturned = 0;
        for (int i = taken.Count - 1; i >= 0; i--)
        {
            var t = taken[i];
            if (!Items.Available) { unreturned += t.Count; continue; }
            try
            {
                var given = await Items.Give(t.Owner, t.Item, t.Count, slot: t.Slot);
                int got = given.Succeeded ? given.Done : 0;
                refunded += got;
                if (got < t.Count) unreturned += t.Count - got;
            }
            catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException)
            {
                unreturned += t.Count;
                log?.Invoke($"Kiln Shaper survival fallback refund failed for owner {t.Owner.Value}: {e.Message}");
            }
        }
        return new(unreturned == 0, refunded, unreturned);
    }

    private List<EntityId> Sources(EntityId player, CellBox box, bool admin)
    {
        var owners = new List<EntityId>();
        var seenOwners = new HashSet<uint>();
        if (!player.IsNone && seenOwners.Add(player.Value)) owners.Add(player);
        if (!Bases.Available || !Capabilities.Is(Bases.Capability)) return owners;

        var seenBases = new HashSet<BaseId>();
        var bases = new List<BaseInfo>();
        try
        {
            if (!player.IsNone && Bases.Of(player) is { } standing && seenBases.Add(standing.Id))
                bases.Add(standing);
            if (!box.IsEmpty && world.Available)
            {
                var min = world.CornerOf(box.Min);
                var max = world.CornerOf(new CellPos(checked(box.X + box.SizeX), checked(box.Y + box.SizeY), checked(box.Z + box.SizeZ)));
                foreach (var b in Bases.All)
                {
                    if (b.Min.X <= max.X && b.Max.X >= min.X && b.Min.Y <= max.Y && b.Max.Y >= min.Y && b.Min.Z <= max.Z && b.Max.Z >= min.Z &&
                        seenBases.Add(b.Id))
                        bases.Add(b);
                }
            }
        }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException or OverflowException)
        {
            return owners;
        }

        var who = !admin && Players.Available ? Players.Find(player) : null;
        foreach (var b in bases)
        {
            if (!admin)
            {
                // Fail closed if base build permissions cannot be verified so players cannot draw from another player's Magic chests.
                if (!Bases.MayBuildAvailable || who is null) continue;
                try
                {
                    if (!Bases.MayBuild(who, b).Allowed) continue;
                }
                catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException) { continue; }
            }
            IReadOnlyList<EntityId> chests;
            try { chests = Bases.Storage(b.Id); }
            catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException) { continue; }
            foreach (var chest in chests)
                if (!chest.IsNone && seenOwners.Add(chest.Value)) owners.Add(chest);
        }
        return owners;
    }
}
