using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;

namespace KilnShaper.Chests;

/// <summary>A chest look, resolved on the server from the item that places it.</summary>
public sealed record ChestLook(string Id, string DisplayName, ItemId Icon, string Template);
/// <summary>A server-known loot table or a small inline loot preset.</summary>
public sealed record ChestLootChoice(string Id, string DisplayName, ItemId Icon,
    string? Table = null, IReadOnlyList<LootChestEntry>? Entries = null, int Rolls = 1, LootPick Pick = LootPick.Each);
/// <summary>An item available in the lock picker.</summary>
public sealed record ChestItemChoice(ItemId Id, string DisplayName);
/// <summary>Server-owned choices, never a client-supplied template or table.</summary>
public sealed record ChestCatalog(IReadOnlyList<ChestLook> Looks, IReadOnlyList<ChestLootChoice> Loot,
    IReadOnlyList<ChestItemChoice> Items);

/// <summary>The panel's values and the chest operation's arguments. Tier is the gear level, zero for the item's own.</summary>
public sealed record ChestDraft
{
    public string Look { get; init; } = "";
    public string Loot { get; init; } = "";
    public int Tier { get; init; }
    public int Slots { get; init; } = 4;
    public ItemRarity? MaxRarity { get; init; } = ItemRarity.Legendary;
    public int RefillSeconds { get; init; } = 3600;
    public uint LockItem { get; init; }
    public int LockAmount { get; init; } = 1;
    public LootChestLockMode LockMode { get; init; }
    public string? Hint { get; init; }

    public ShaperArgs ToArgs()
    {
        var args = new ShaperArgs().Set("look", Look).Set("loot", Loot).Set("tier", Tier).Set("slots", Slots)
            .Set("rarity", MaxRarity is { } rarity ? (int)rarity : -1).Set("refill", RefillSeconds)
            .Set("lockitem", (long)LockItem).Set("lockamount", LockAmount).Set("lockmode", (int)LockMode);
        if (Hint is not null) args.Set("hint", Hint);
        return args;
    }

    public static bool TryRead(ShaperArgs args, out ChestDraft? draft, out string error)
    {
        draft = null;
        error = "Choose whole numbers for the chest settings.";
        if (!Number(args, "tier", 0, out var tier) || !Number(args, "slots", 4, out var slots) ||
            !Number(args, "rarity", 4, out var rarity) || !Number(args, "refill", 3600, out var refill) ||
            !Number(args, "lockamount", 1, out var amount) || !Number(args, "lockmode", 0, out var mode) ||
            !args.TryGetLong("lockitem", out long item) || item < 0 || item > uint.MaxValue) return false;
        // Validate the integer before casting to a byte-backed enum (260 must not become Legendary).
        if (rarity is < -1 or > 4) { error = "Choose a rarity from Common to Legendary, or the item's own."; return false; }
        draft = new ChestDraft
        {
            Look = args.GetString("look"), Loot = args.GetString("loot"), Tier = tier, Slots = slots,
            MaxRarity = rarity == -1 ? null : (ItemRarity)rarity, RefillSeconds = refill, LockItem = (uint)item,
            LockAmount = amount, LockMode = (LootChestLockMode)mode, Hint = args.Get("hint"),
        };
        error = "";
        return true;
    }

    private static bool Number(ShaperArgs args, string key, int fallback, out int value)
    {
        value = 0;
        if (!args.TryGetLong(key, out var n, fallback) || n < int.MinValue || n > int.MaxValue) return false;
        value = (int)n;
        return true;
    }

    public static ChestDraft FromPolicy(LootChestPolicy policy) => new()
    {
        Loot = "existing", Tier = policy.GearLevel, Slots = policy.Slots, MaxRarity = policy.MaxRarity,
        RefillSeconds = policy.RefillSeconds, LockItem = policy.Lock?.Item.Value ?? 0,
        LockAmount = policy.Lock?.Amount ?? 1, LockMode = policy.Lock?.Mode ?? LootChestLockMode.OneShot,
        Hint = policy.Lock?.Hint,
    };
}

/// <summary>Pure, fail-closed translation of the panel's choices into Kiln's policy.</summary>
public static class ChestPolicies
{
    public static bool TryBuild(ChestDraft draft, ChestCatalog catalog, LootChestPolicy? existing, bool locksAvailable,
        out LootChestPolicy? policy, out string error)
    {
        policy = null;
        error = draft.Tier is < 0 or > 255 ? "Choose a gear level from 0 to 255. Zero uses the item's own level."
            : draft.Slots is < 0 or > 120 ? "Choose up to 120 stacks per fill. Zero means all stacks."
            : draft.MaxRarity is { } rarity && !Enum.IsDefined(rarity) ? "Choose a rarity from Common to Legendary."
            : draft.RefillSeconds is < 0 or > 2592000 ? "Choose a refill wait up to 30 days. Zero fills only once."
            : draft.LockAmount is < 1 or > 65535 ? "Choose between 1 and 65,535 items to open the lock."
            : !Enum.IsDefined(draft.LockMode) ? "Choose a lock paid once or paid after each refill."
            : draft.Hint is { } hint && (hint.Length > 200 || hint.Any(char.IsControl))
                ? "Keep the lock hint to one line of up to 200 characters." : "";
        if (error.Length != 0) return false;
        LootChestPolicy source;
        if (draft.Loot == "existing")
        {
            if (existing is null) { error = "This chest is not set up yet. Choose what it should hold."; return false; }
            source = existing;
        }
        else if (draft.Loot == "none") source = new();
        else
        {
            var choice = catalog.Loot.FirstOrDefault(c => c.Id == draft.Loot);
            if (choice is null) { error = "Choose loot from the list. It may have changed since you opened the panel."; return false; }
            source = new LootChestPolicy { Entries = choice.Entries?.ToArray(), Table = choice.Table,
                Rolls = choice.Rolls, Pick = choice.Pick };
        }
        LootChestLock? chestLock = null;
        if (draft.LockItem != 0)
        {
            if (!locksAvailable) { error = "Chest locks are not available on this server right now."; return false; }
            // An existing lock item may belong to a mod that is absent now. Preserve it, but never accept an unknown new item.
            if (!catalog.Items.Any(i => i.Id.Value == draft.LockItem) && existing?.Lock?.Item.Value != draft.LockItem)
            { error = "Choose a lock item from the list. That item is no longer available."; return false; }
            // Kiln reads an empty hint as "say nothing". A blank line from the panel means "the usual hint" instead.
            chestLock = new LootChestLock { Item = new(draft.LockItem), Amount = draft.LockAmount,
                Mode = draft.LockMode, Hint = string.IsNullOrWhiteSpace(draft.Hint) ? null : draft.Hint };
        }
        if (source.Table is null && source.Entries is not { Count: > 0 } && chestLock is null)
        { error = "Choose loot or add a lock before applying these settings."; return false; }
        policy = source with { GearLevel = draft.Tier, Slots = draft.Slots, MaxRarity = draft.MaxRarity,
            RefillSeconds = draft.RefillSeconds, Lock = chestLock };
        return true;
    }
}

/// <summary>The result seam, since Kiln constructs LootChestResult internally.</summary>
public sealed record ChestChange(LootChestStatus Status)
{
    public bool Ok => Status == LootChestStatus.Ok;
}

/// <summary>Plain words for why an undo or redo left a loot chest's settings alone (Kiln 32.17's loot chest history reasons,
/// joined with "; " when an entry has several).</summary>
public static class ChestWords
{
    /// <summary>A sentence for one of Kiln's loot-chest reasons; null for any other reason.</summary>
    public static string? Sentence(string reason) => reason.Trim() switch
    {
        "a loot chest's policy changed since and was left alone" => "The chest's loot settings changed since, so they were left alone.",
        "a loot chest is gone, so its policy was not put back" => "The chest is gone, so its loot settings weren't put back.",
        "a loot chest was busy (a player's payment or a fill being given) and its policy was left alone" =>
            "The chest was busy (someone paying or loot being added), so its loot settings were left alone.",
        "a loot chest is not saved by the game, so its policy was not put back" => "The game doesn't save that chest, so its loot settings weren't put back.",
        "loot chests are not available now, so a chest's policy was left alone" => "Loot chests aren't available right now, so the chest's loot settings were left alone.",
        "a loot chest's kept policy could not be read back" => "The chest's earlier loot settings couldn't be read back.",
        _ => null,
    };
}

/// <summary>Player-facing words for every Kiln loot chest refusal.</summary>
public static class ChestFeedback
{
    public static OperationOutcome Outcome(ChestChange result, string success) => result.Status switch
    {
        LootChestStatus.Ok => OperationOutcome.Done(success),
        LootChestStatus.NotAChest => OperationOutcome.Refused(RefusalCode.WorldRefused, "That is not a chest the server can use yet. Aim at a chest and try again."),
        LootChestStatus.NotPersistent => OperationOutcome.Refused(RefusalCode.WorldRefused, "The game cannot save these settings with that chest. Try another chest."),
        LootChestStatus.NoPolicy => OperationOutcome.Refused(RefusalCode.Nothing, "That chest is not set up for loot. It may have been cleared already."),
        LootChestStatus.NoLock => OperationOutcome.Refused(RefusalCode.Nothing, "That chest has no lock."),
        LootChestStatus.Busy => OperationOutcome.Refused(RefusalCode.Busy, "Please wait: someone is opening that chest, or its loot is still being added. Try again in a moment."),
        _ => OperationOutcome.Refused(RefusalCode.WorldRefused, "The chest could not be changed. Try again in a moment."),
    };
}
