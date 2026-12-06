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

    /// <summary>The item's shared machinery (id, bag check, give; <see cref="ShaperItem"/>).</summary>
    public static ShaperItem Item { get; } = new(BlockName, ShaperLocale.In(ShaperLocale.English, "ops.items.shaper_wand.name"));

    /// <summary>The item's game id once <see cref="Define"/> made it; null where blocks are not available.</summary>
    public static ItemId? Id => Item.Id;

    /// <summary>A test's (or a later source's) way to give the wand: returns null when it was given, else why not in plain
    /// words. Null: <see cref="ShaperItem.Give"/>.</summary>
    internal static Func<EntityId, Task<string?>>? GiveOverride { get; set; }
    internal static Func<EntityId, bool>? InBagOverride { get => Item.InBagOverride; set => Item.InBagOverride = value; }

    /// <summary>The block.</summary>
    public static WandBlock Block() => new()
    {
        // A wand block has one text per field (no per-language Texts, Kiln 32.23) and every player gets the same
        // definition: English from en.json.
        Name = ShaperLocale.In(ShaperLocale.English, "ops.items.shaper_wand.name"),
        Description = ShaperLocale.In(ShaperLocale.English, "ops.items.shaper_wand.description"),
        Source = ShaperLocale.In(ShaperLocale.English, "ops.items.shaper_wand.source"),
        Visual = new VisualBlock { Like = LikeItem, Icon = IconPath, Tint = "#c9a04a" },
        Primary = ShaperItem.HarmlessAttack(),
    };

    /// <summary>Defines the item (both halves, at load). False, with the reason logged, where blocks are not available here:
    /// <c>wand</c> then turns Shaper mode on instead.</summary>
    public static bool Define(Logger log) =>
        Item.Define(log, () => new ItemId(Blocks.Define(BlockName, Block()).Id), "/sh wand turns Shaper mode on instead.");

    /// <summary>Whether <paramref name="item"/> is the Shaper Wand.</summary>
    public static bool Is(ItemId item) => Item.Is(item);

    /// <summary>Sets the wand's id (tests; a later load that finds it some other way).</summary>
    internal static void Use(ItemId item) => Item.Use(item);

    /// <summary>Forgets the id (tests).</summary>
    internal static void Forget() => Item.Forget();

    /// <summary>Checks the bag before giving a wand. Tick thread; an unavailable inventory is not treated as a match.</summary>
    [ServerOnly]
    public static bool InBag(EntityId player) => Item.InBag(player);

    /// <summary>Gives one wand to <paramref name="player"/>. Tick thread. Null when given, else why not in English.</summary>
    [ServerOnly]
    public static Task<string?> Give(EntityId player) => Give(player, ShaperLocale.English);

    /// <summary>Gives one wand to <paramref name="player"/>. Tick thread. Null when given, else why not in
    /// <paramref name="language"/> (the player's).</summary>
    [ServerOnly]
    public static async Task<string?> Give(EntityId player, string? language)
    {
        if (GiveOverride is { } give) return await give(player);
        var r = await Item.Give(player, language);
        return r.Given ? null : r.Text;
    }
}
