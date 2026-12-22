using Kiln;

namespace KilnShaper.Tools;

/// <summary>How giving one of Shaper's items went.</summary>
public enum GiveOutcome
{
    /// <summary>It is in the bag now.</summary>
    Given,
    /// <summary>The bag had no room.</summary>
    BagFull,
    /// <summary>The item isn't defined here, or items can't be given now.</summary>
    Unavailable,
    /// <summary>The game said no for another reason (<see cref="GiveResult.Text"/>).</summary>
    Failed,
}

/// <summary>A give's outcome and, when it wasn't given, why in plain words.</summary>
public readonly record struct GiveResult(GiveOutcome Outcome, string Text)
{
    /// <summary>It is in the bag now.</summary>
    public bool Given => Outcome == GiveOutcome.Given;
}

/// <summary>One of Kiln Shaper's own items (the Shaper Wand, the Shaper Brush): its id once defined, whether it is in a
/// player's bag, and giving one. Each item keeps its own block (<see cref="ShaperWandItem"/>, <see cref="ShaperBrushItem"/>);
/// this is what they share. <see cref="InBag"/> and <see cref="Give"/> run on the tick thread.</summary>
public sealed class ShaperItem(string blockName, string displayName, Func<string?, string>? nameIn = null)
{
    private ItemId? id;

    /// <summary>The block's name: the item is <c>kiln-shaper:&lt;name&gt;</c>.</summary>
    public string BlockName { get; } = blockName;

    /// <summary>Its name in messages ("Shaper Wand"), in English (logs).</summary>
    public string DisplayName { get; } = displayName;

    /// <summary>Its name in <paramref name="language"/> (a player's): <c>ops.items.&lt;block&gt;.name</c>, unless the item
    /// names itself (the numbered brushes).</summary>
    public string NameIn(string? language) => nameIn?.Invoke(language) ??
        ShaperLocale.In(language, "ops.items." + BlockName.Replace('-', '_') + ".name"); // text-keys: ops.items.*.name

    /// <summary>The item's game id once defined; null where blocks are not available.</summary>
    public ItemId? Id => id;

    /// <summary>Tests (or a later source): gives the item instead of Kiln.Items.</summary>
    internal Func<EntityId, Task<GiveResult>>? GiveOverride { get; set; }

    /// <summary>Tests: whether the item is in a bag, instead of Kiln.Items.</summary>
    internal Func<EntityId, bool>? InBagOverride { get; set; }

    /// <summary>Defines the item once (both halves, at load) with <paramref name="define"/>, which returns the new item's id.
    /// False, with the reason logged, where blocks are not available here.</summary>
    public bool Define(Logger log, Func<ItemId> define, string withoutBlocks)
    {
        if (id is not null) return true;
        try
        {
            if (!Blocks.Available)
            {
                log.Info($"Kiln Shaper: the {DisplayName} item needs Kiln's blocks, which are off here; {withoutBlocks}");
                return false;
            }
            id = define();
            return true;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            log.Warn($"Kiln Shaper: the {DisplayName} item could not be made: {e.Message}");
            return false;
        }
    }

    /// <summary>Whether <paramref name="item"/> is this item.</summary>
    public bool Is(ItemId item) => id is { } mine && item.Value != 0 && item == mine;

    /// <summary>Sets the id (tests; a later load that finds it some other way).</summary>
    internal void Use(ItemId item) => id = item;

    /// <summary>Forgets the id (tests).</summary>
    internal void Forget() => id = null;

    /// <summary>Whether the player's bag holds one. An unavailable inventory is not a match.</summary>
    [ServerOnly]
    public bool InBag(EntityId player) => InBagOverride?.Invoke(player) ?? (id is { } item && Items.Available &&
        Items.Read(player)?.Slots.Any(slot => slot.Item == item && slot.Count > 0) == true);

    /// <summary>Gives one to <paramref name="player"/>; why not in English.</summary>
    [ServerOnly]
    public Task<GiveResult> Give(EntityId player) => Give(player, ShaperLocale.English);

    /// <summary>Gives one to <paramref name="player"/>; why not in <paramref name="language"/> (the player's).</summary>
    [ServerOnly]
    public async Task<GiveResult> Give(EntityId player, string? language)
    {
        if (GiveOverride is { } give) return await give(player);
        if (id is not { } item) return new(GiveOutcome.Unavailable, ShaperLocale.In(language, "ops.items.not_available", NameIn(language)));
        if (!Items.Available) return new(GiveOutcome.Unavailable, ShaperLocale.In(language, "ops.items.items_unavailable"));
        var r = await Items.Give(player, item);
        return r.Status switch
        {
            ItemsStatus.Done => new(GiveOutcome.Given, ""),
            ItemsStatus.NoRoom or ItemsStatus.Partial => new(GiveOutcome.BagFull, ShaperLocale.In(language, "ops.items.bag_full", NameIn(language))),
            // r.Message is the game's (Kiln's) own words
            _ => new(GiveOutcome.Failed, string.IsNullOrWhiteSpace(r.Message) ? ShaperLocale.In(language, "ops.items.not_given", NameIn(language))
                : ShaperLocale.In(language, "ops.items.not_given_because", NameIn(language), r.Message)),
        };
    }

    /// <summary>The attack Shaper's items share: no mana, a 2 m bolt that hits for nothing. Kiln's tool input holds the
    /// buttons from the game while an item is in use; a cast that gets through anyway does no harm.</summary>
    public static WandAttack HarmlessAttack() => new()
    {
        Cast = new CastBlock { ManaCost = 0 },
        Delivery = new ProjectileBlock
        {
            Speed = 20,
            Gravity = 0,
            Range = 2,
            Look = ProjectileLook.IceBolt,
            OnHit = [(EffectRef)new EffectBlock { Knockback = Knockback.None, Flinch = Flinch.None }],
        },
    };
}
