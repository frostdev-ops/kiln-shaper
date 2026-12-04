using Kiln;

namespace KilnShaper.Tools;

/// <summary>The Shaper Wand (s1-tools item 2): a Kiln item block every player with Kiln Shaper has. Held, with no Shaper mode
/// needed, left click sets corner 1, right click corner 2, Shift+wheel grows or shrinks the selection
/// (<see cref="WandController"/>). It is a wand whose attack does nothing: Kiln's tool input keeps the mouse buttons from the
/// game while it is held, and a cast that gets through anyway sends a short bolt that hits for nothing.
/// Its look is the game's ice wand with a brass tint and an icon of its own; the custom model's steps are in
/// <c>art/shaper-wand/README.md</c>.</summary>
public static class ShaperWandItem
{
    /// <summary>The block's name: the item is <c>kiln-shaper:shaper-wand</c>.</summary>
    public const string BlockName = "shaper-wand";

    /// <summary>The game item whose look it takes until the custom model is cooked.</summary>
    public const string LikeItem = "Weapon_T1_1H_Wand_02_Ice";

    /// <summary>The icon, a PNG in the mod's folder (the mod icon: a wand with an ember cube).</summary>
    public const string IconPath = "icons/shaper-wand.png";

    /// <summary>The wand's own model once it is cooked: the GUID of <c>kiln-shaper:model:assets/models/shaper-wand</c>, the
    /// model step of <c>art/shaper-wand/cook.json</c>. Not used until the steps in <c>art/shaper-wand/README.md</c> are done
    /// (then <c>Model = ModelGuid</c> in <see cref="Block"/>).</summary>
    public const string ModelGuid = "4453540d-dea5-53af-97f9-ce88613d6554";

    private static ItemId? id;

    /// <summary>The item's game id once <see cref="Define"/> made it; null where blocks are not available.</summary>
    public static ItemId? Id => id;

    /// <summary>A test's (or a later source's) way to give the wand: returns null when it was given, else why not in plain
    /// words. Null: <see cref="Items.Give(EntityId, ItemId, int, Gear?, GiveOptions, SlotId?)"/>.</summary>
    internal static Func<EntityId, Task<string?>>? GiveOverride { get; set; }
    internal static Func<EntityId, bool>? InBagOverride { get; set; }

    /// <summary>The block.</summary>
    public static WandBlock Block() => new()
    {
        Name = "Shaper Wand",
        Description = "Kiln Shaper's surveying rod. Hold it: left click sets corner 1, right click sets corner 2, and Shift with the mouse wheel grows or shrinks the selection.",
        Source = "Type /sh wand",
        Visual = new VisualBlock { Like = LikeItem, Icon = IconPath, Tint = "#c9a04a" },
        Primary = new WandAttack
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
        },
    };

    /// <summary>Defines the item (both halves, at load). False, with the reason logged, where blocks are not available here:
    /// <c>wand</c> then turns Shaper mode on instead.</summary>
    public static bool Define(Logger log)
    {
        if (id is not null) return true;
        try
        {
            if (!Blocks.Available)
            {
                log.Info("Kiln Shaper: the Shaper Wand item needs Kiln's blocks, which are off here; /sh wand turns Shaper mode on instead.");
                return false;
            }
            var handle = Blocks.Define(BlockName, Block());
            id = new ItemId(handle.Id);
            return true;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            log.Warn($"Kiln Shaper: the Shaper Wand item could not be made: {e.Message}");
            return false;
        }
    }

    /// <summary>Whether <paramref name="item"/> is the Shaper Wand.</summary>
    public static bool Is(ItemId item) => id is { } w && item.Value != 0 && item == w;

    /// <summary>Sets the wand's id (tests; a later load that finds it some other way).</summary>
    internal static void Use(ItemId item) => id = item;

    /// <summary>Forgets the id (tests).</summary>
    internal static void Forget() => id = null;

    /// <summary>Checks the bag before giving a wand. Tick thread; an unavailable inventory is not treated as a match.</summary>
    [ServerOnly]
    public static bool InBag(EntityId player) => InBagOverride?.Invoke(player) ?? (id is { } item && Items.Available &&
        Items.Read(player)?.Slots.Any(slot => slot.Item == item && slot.Count > 0) == true);

    /// <summary>Gives one wand to <paramref name="player"/>. Tick thread. Null when given, else why not in plain words.</summary>
    [ServerOnly]
    public static async Task<string?> Give(EntityId player)
    {
        if (GiveOverride is { } give) return await give(player);
        if (id is not { } item) return "The Shaper Wand isn't available on this server.";
        if (!Items.Available) return "Items can't be given on this server right now.";
        var r = await Items.Give(player, item);
        return r.Status switch
        {
            ItemsStatus.Done => null,
            ItemsStatus.NoRoom or ItemsStatus.Partial => "Your bag is full. Make room for the Shaper Wand and try again.",
            _ => string.IsNullOrWhiteSpace(r.Message) ? "The Shaper Wand couldn't be given." : "The Shaper Wand couldn't be given: " + r.Message,
        };
    }
}
