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

    /// <summary>Reads the draft from a request; <paramref name="error"/> says what is wrong in <paramref name="language"/> (a
    /// player's; null: English).</summary>
    public static bool TryRead(ShaperArgs args, out ChestDraft? draft, out string error, string? language = null)
    {
        draft = null;
        error = ShaperLocale.In(language, "chests.refusals.whole_numbers");
        if (!Number(args, "tier", 0, out var tier) || !Number(args, "slots", 4, out var slots) ||
            !Number(args, "rarity", 4, out var rarity) || !Number(args, "refill", 3600, out var refill) ||
            !Number(args, "lockamount", 1, out var amount) || !Number(args, "lockmode", 0, out var mode) ||
            !args.TryGetLong("lockitem", out long item) || item < 0 || item > uint.MaxValue) return false;
        // Validate the integer before casting to a byte-backed enum (260 must not become Legendary).
        if (rarity is < -1 or > 4) { error = ShaperLocale.In(language, "chests.refusals.rarity_or_own"); return false; }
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
    /// <summary>The policy of <paramref name="draft"/>, or false with <paramref name="error"/> in <paramref name="language"/> (a
    /// player's; null: English).</summary>
    public static bool TryBuild(ChestDraft draft, ChestCatalog catalog, LootChestPolicy? existing, bool locksAvailable,
        out LootChestPolicy? policy, out string error, string? language = null)
    {
        policy = null;
        error = draft.Tier is < 0 or > 255 ? ShaperLocale.In(language, "chests.refusals.gear_level")
            : draft.Slots is < 0 or > 120 ? ShaperLocale.In(language, "chests.refusals.stacks")
            : draft.MaxRarity is { } rarity && !Enum.IsDefined(rarity) ? ShaperLocale.In(language, "chests.refusals.rarity")
            : draft.RefillSeconds is < 0 or > 2592000 ? ShaperLocale.In(language, "chests.refusals.refill")
            : draft.LockAmount is < 1 or > 65535 ? ShaperLocale.In(language, "chests.refusals.lock_amount")
            : !Enum.IsDefined(draft.LockMode) ? ShaperLocale.In(language, "chests.refusals.lock_mode")
            : draft.Hint is { } hint && (hint.Length > 200 || hint.Any(char.IsControl))
                ? ShaperLocale.In(language, "chests.refusals.lock_hint") : "";
        if (error.Length != 0) return false;
        LootChestPolicy source;
        if (draft.Loot == "existing")
        {
            if (existing is null) { error = ShaperLocale.In(language, "chests.refusals.not_set_up"); return false; }
            source = existing;
        }
        else if (draft.Loot == "none") source = new();
        else
        {
            var choice = catalog.Loot.FirstOrDefault(c => c.Id == draft.Loot);
            if (choice is null) { error = ShaperLocale.In(language, "chests.refusals.loot_gone"); return false; }
            source = new LootChestPolicy { Entries = choice.Entries?.ToArray(), Table = choice.Table,
                Rolls = choice.Rolls, Pick = choice.Pick };
        }
        LootChestLock? chestLock = null;
        if (draft.LockItem != 0)
        {
            if (!locksAvailable) { error = ShaperLocale.In(language, "chests.refusals.locks_unavailable"); return false; }
            // An existing lock item may belong to a mod that is absent now. Preserve it, but never accept an unknown new item.
            if (!catalog.Items.Any(i => i.Id.Value == draft.LockItem) && existing?.Lock?.Item.Value != draft.LockItem)
            { error = ShaperLocale.In(language, "chests.refusals.lock_item_gone"); return false; }
            // Kiln reads an empty hint as "say nothing". A blank line from the panel means "the usual hint" instead.
            chestLock = new LootChestLock { Item = new(draft.LockItem), Amount = draft.LockAmount,
                Mode = draft.LockMode, Hint = string.IsNullOrWhiteSpace(draft.Hint) ? null : draft.Hint };
        }
        if (source.Table is null && source.Entries is not { Count: > 0 } && chestLock is null)
        { error = ShaperLocale.In(language, "chests.refusals.nothing_to_apply"); return false; }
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
    /// <summary>A sentence for one of Kiln's loot-chest reasons in <paramref name="language"/> (a player's); null for any
    /// other reason. Kiln's reasons are its own English: matched here, never shown.</summary>
    public static string? SentenceIn(string? language, string reason) => reason.Trim() switch
    {
        "a loot chest's policy changed since and was left alone" => ShaperLocale.In(language, "chests.history.changed_since"),
        "a loot chest is gone, so its policy was not put back" => ShaperLocale.In(language, "chests.history.gone"),
        "a loot chest was busy (a player's payment or a fill being given) and its policy was left alone" =>
            ShaperLocale.In(language, "chests.history.busy"),
        "a loot chest is not saved by the game, so its policy was not put back" => ShaperLocale.In(language, "chests.history.not_saved"),
        "loot chests are not available now, so a chest's policy was left alone" => ShaperLocale.In(language, "chests.history.unavailable"),
        "a loot chest's kept policy could not be read back" => ShaperLocale.In(language, "chests.history.unreadable"),
        _ => null,
    };
}

/// <summary>Player-facing words for every Kiln loot chest refusal.</summary>
public static class ChestFeedback
{
    /// <summary>The answer to a chest change: <paramref name="success"/>, or Kiln's refusal in <paramref name="language"/> (a
    /// player's; null: English).</summary>
    public static OperationOutcome Outcome(ChestChange result, string success, string? language = null) => result.Status switch
    {
        LootChestStatus.Ok => OperationOutcome.Done(success),
        LootChestStatus.NotAChest => OperationOutcome.Refused(RefusalCode.WorldRefused, ShaperLocale.In(language, "chests.feedback.not_a_chest")),
        LootChestStatus.NotPersistent => OperationOutcome.Refused(RefusalCode.WorldRefused, ShaperLocale.In(language, "chests.feedback.not_persistent")),
        LootChestStatus.NoPolicy => OperationOutcome.Refused(RefusalCode.Nothing, ShaperLocale.In(language, "chests.feedback.no_policy")),
        LootChestStatus.NoLock => OperationOutcome.Refused(RefusalCode.Nothing, ShaperLocale.In(language, "chests.feedback.no_lock")),
        LootChestStatus.Busy => OperationOutcome.Refused(RefusalCode.Busy, ShaperLocale.In(language, "chests.feedback.busy")),
        _ => OperationOutcome.Refused(RefusalCode.WorldRefused, ShaperLocale.In(language, "chests.feedback.failed")),
    };
}
