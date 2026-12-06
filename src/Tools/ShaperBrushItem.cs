using Kiln;

namespace KilnShaper.Tools;

/// <summary>The Shaper Brush (s3-brush): a Kiln item block, separate from the Shaper Wand. <c>//brush</c> gives one (once per
/// bag) and sets what it does; held, with no Shaper mode needed, a left click dabs and holding it repeats at the group's
/// brush rate (<see cref="BrushController"/>), Shift/Alt/Q with the wheel change size, strength and height. Putting it away
/// hands the buttons straight back to the game. It looks like one of the game's own tools (<see cref="LikeItem"/>, by its
/// item id, with the brush's own icon), and its attack does nothing (<see cref="ShaperItem.HarmlessAttack"/>).</summary>
public static class ShaperBrushItem
{
    /// <summary>The block's name: the item is <c>kiln-shaper:shaper-brush</c>.</summary>
    public const string BlockName = "shaper-brush";

    /// <summary>The game item whose look it takes: the game's wooden rake, a ground tool that reads nothing like the wand's
    /// ice wand. By id from the game's item data; no model is compiled into the mod.</summary>
    public const string LikeItem = "Tool_T0_Rake_Wooden";

    /// <summary>The icon, a PNG in the mod's folder (Codex-made, in the mod icon's style).</summary>
    public const string IconPath = "icons/shaper-brush.png";

    /// <summary>The item's shared machinery (id, bag check, give).</summary>
    public static ShaperItem Item { get; } = new(BlockName, ShaperLocale.In(ShaperLocale.English, "ops.items.shaper_brush.name"));

    /// <summary>The item's game id once defined; null where blocks are not available.</summary>
    public static ItemId? Id => Item.Id;

    /// <summary>The block.</summary>
    public static WandBlock Block() => new()
    {
        // A wand block has one text per field (no per-language Texts, Kiln 32.23) and every player gets the same
        // definition: English from en.json.
        Name = ShaperLocale.In(ShaperLocale.English, "ops.items.shaper_brush.name"),
        Description = ShaperLocale.In(ShaperLocale.English, "ops.items.shaper_brush.description"),
        Source = ShaperLocale.In(ShaperLocale.English, "ops.items.shaper_brush.source"),
        Visual = new VisualBlock { Like = LikeItem, Icon = IconPath, Tint = "#e07a3a" },
        Primary = ShaperItem.HarmlessAttack(),
    };

    /// <summary>Defines the item (both halves, at load). False where blocks are not available here: <c>//brush</c> then sets
    /// the brush Shaper mode arms.</summary>
    public static bool Define(Logger log) =>
        Item.Define(log, () => new ItemId(Blocks.Define(BlockName, Block()).Id), "//brush still sets the brush Shaper mode uses.");

    /// <summary>Whether <paramref name="item"/> is the Shaper Brush.</summary>
    public static bool Is(ItemId item) => Item.Is(item);
}
