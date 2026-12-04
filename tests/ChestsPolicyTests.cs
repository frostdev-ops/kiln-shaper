using Kiln;
using KilnShaper.Chests;
using KilnShaper.Protocol;
using Xunit;

namespace KilnShaper.Tests;

public sealed class ChestsPolicyTests
{
    private static ChestCatalog Catalog => new(
        [new("box", "Wooden chest", new ItemId(10), "storage")],
        [new("supplies", "Supplies", new ItemId(11), Entries: [new() { Item = new(11), CountMin = 2, CountMax = 6 }]),
         new("example:treasure", "Treasure", new ItemId(12), Table: "example:treasure")],
        [new(new(20), "Key")]);

    [Fact]
    public void Chosen_values_build_the_Kiln_policy_without_changing_the_look()
    {
        var draft = new ChestDraft { Look = "box", Loot = "example:treasure", Tier = 12, Slots = 6,
            MaxRarity = ItemRarity.Epic, RefillSeconds = 600, LockItem = 20, LockAmount = 3,
            LockMode = LootChestLockMode.Repeating, Hint = "Bring three keys." };
        Assert.True(ChestPolicies.TryBuild(draft, Catalog, null, true, out var policy, out var error), error);
        Assert.Equal("example:treasure", policy!.Table);
        Assert.Null(policy.Entries);
        Assert.Equal(12, policy.GearLevel);
        Assert.Equal(6, policy.Slots);
        Assert.Equal(ItemRarity.Epic, policy.MaxRarity);
        Assert.Equal(600, policy.RefillSeconds);
        Assert.Equal(new ItemId(20), policy.Lock!.Item);
        Assert.Equal(3, policy.Lock.Amount);
        Assert.Equal(LootChestLockMode.Repeating, policy.Lock.Mode);
        Assert.Equal("Bring three keys.", policy.Lock.Hint);
        Assert.Equal("box", draft.Look);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_lock_hint_keeps_the_usual_hint_instead_of_a_silent_lock(string hint)
    {
        // Kiln reads an empty hint as "say nothing": a player would meet a locked chest with no word of what opens it.
        var draft = new ChestDraft { Loot = "supplies", LockItem = 20, Hint = hint };
        Assert.True(ChestPolicies.TryBuild(draft, Catalog, null, true, out var policy, out var error), error);
        Assert.Null(policy!.Lock!.Hint);
    }

    [Theory]
    [InlineData("slots", "121")]
    [InlineData("slots", "-1")]
    [InlineData("slots", "not a number")]
    [InlineData("slots", "9999999999999999999999999")]
    [InlineData("tier", "256")]
    [InlineData("rarity", "5")]
    [InlineData("refill", "2592001")]
    [InlineData("lockamount", "0")]
    [InlineData("lockmode", "2")]
    public void Malformed_or_out_of_range_choices_are_refused_not_clamped(string key, string value)
    {
        var args = new ChestDraft { Loot = "supplies", LockItem = 20 }.ToArgs().Set(key, value);
        bool read = ChestDraft.TryRead(args, out var draft, out var error);
        bool built = read && ChestPolicies.TryBuild(draft!, Catalog, null, true, out _, out error);
        Assert.False(built);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void A_lock_needs_a_known_item_and_the_lock_service()
    {
        Assert.False(ChestPolicies.TryBuild(new() { Loot = "supplies", LockItem = 999 }, Catalog, null, true, out _, out _));
        Assert.False(ChestPolicies.TryBuild(new() { Loot = "supplies", LockItem = 20 }, Catalog, null, false, out _, out var why));
        Assert.Contains("locks", why, StringComparison.OrdinalIgnoreCase);
        Assert.True(ChestPolicies.TryBuild(new() { Loot = "supplies" }, Catalog, null, false, out _, out _));
    }

    [Fact]
    public void An_unknown_table_is_refused_and_existing_loot_is_preserved_on_edit()
    {
        Assert.False(ChestPolicies.TryBuild(new() { Loot = "missing:table" }, Catalog, null, true, out _, out _));
        var existing = new LootChestPolicy { Entries = [new() { Item = new(99), Chance = .3 }], Rolls = 5, Pick = LootPick.One };
        Assert.True(ChestPolicies.TryBuild(new() { Loot = "existing", Slots = 7 }, Catalog, existing, true, out var edited, out _));
        Assert.Equal(existing.Entries, edited!.Entries);
        Assert.Equal(5, edited.Rolls);
        Assert.Equal(LootPick.One, edited.Pick);
        Assert.Equal(7, edited.Slots);
        Assert.False(ChestPolicies.TryBuild(new() { Loot = "existing" }, Catalog, null, true, out _, out _));
    }

    [Fact]
    public void Hint_is_optional_and_bounded_and_lock_only_is_explicit()
    {
        Assert.True(ChestPolicies.TryBuild(new() { Loot = "none", LockItem = 20 }, Catalog, null, true, out var policy, out _));
        Assert.Null(policy!.Lock!.Hint);
        Assert.Null(policy.Table);
        Assert.Null(policy.Entries);
        Assert.False(ChestPolicies.TryBuild(new() { Loot = "supplies", LockItem = 20, Hint = new string('x', 201) }, Catalog, null, true, out _, out _));
        Assert.False(ChestPolicies.TryBuild(new() { Loot = "none" }, Catalog, null, true, out _, out _));
    }

    [Fact]
    public void Draft_round_trips_all_choices_in_the_common_argument_bag()
    {
        var original = new ChestDraft { Look = "box", Loot = "supplies", Tier = 255, Slots = 0, MaxRarity = null,
            RefillSeconds = 0, LockItem = 20, LockAmount = 65535, LockMode = LootChestLockMode.OneShot, Hint = "Open sesame" };
        Assert.True(ChestDraft.TryRead(original.ToArgs(), out var copy, out var error), error);
        Assert.Equal(original, copy);
    }

    [Theory]
    [InlineData(LootChestStatus.NotAChest, "chest")]
    [InlineData(LootChestStatus.NotPersistent, "save")]
    [InlineData(LootChestStatus.NoPolicy, "set up")]
    [InlineData(LootChestStatus.NoLock, "lock")]
    [InlineData(LootChestStatus.Busy, "wait")]
    public void Refusals_are_plain_words_not_Kiln_debug_reasons(LootChestStatus status, string word)
    {
        var outcome = ChestFeedback.Outcome(new(status), "Done");
        Assert.False(outcome.Ok);
        Assert.Contains(word, outcome.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(status.ToString(), outcome.Text, StringComparison.Ordinal);
    }
}
