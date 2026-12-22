using Kiln;

namespace KilnShaper.Tools;

/// <summary>The Shaper Brushes (s3-brush): Kiln item blocks, separate from the Shaper Wand, numbered 1 to <see cref="Count"/>.
/// Each number is its own item with its own setup (<see cref="Ops.BrushPreset"/>), so several can stand side by side on the
/// hotbar; two brushes with one number share their setup. <c>//brush</c> sets one up and gives it when the bag has none of
/// that number; held, with no Shaper mode needed, a left click dabs and holding it repeats at the group's brush rate
/// (<see cref="BrushController"/>), Shift/Alt/Q with the wheel change size, strength and height. Putting it away hands the
/// buttons straight back to the game. They look like one of the game's own tools (<see cref="LikeItem"/>, by its item id,
/// each with its own icon and colour), and their attack does nothing (<see cref="ShaperItem.HarmlessAttack"/>).</summary>
public static class ShaperBrushItem
{
    /// <summary>How many numbered brushes there are.</summary>
    public const int Count = 8;

    /// <summary>Number 1's block name: the item is <c>kiln-shaper:shaper-brush</c>.</summary>
    public const string BlockName = "shaper-brush";

    /// <summary>The game item whose look they take: the game's wooden rake, a ground tool that reads nothing like the wand's
    /// ice wand. By id from the game's item data; no model is compiled into the mod.</summary>
    public const string LikeItem = "Tool_T0_Rake_Wooden";

    /// <summary>Number 1's icon, a PNG in the mod's folder (Codex-made, in the mod icon's style).</summary>
    public const string IconPath = "icons/shaper-brush.png";

    // One colour per number, in order.
    private static readonly string[] Tints = ["#e07a3a", "#3a8ee0", "#4fb84a", "#a45be0", "#e0c23a", "#e04a4a", "#3ac9c0", "#e06fb0"];

    /// <summary>The block's name for <paramref name="number"/>: <c>shaper-brush</c>, then <c>shaper-brush-2</c> and on.</summary>
    public static string BlockNameOf(int number) => number == 1 ? BlockName : BlockName + "-" + number;

    /// <summary>The icon of <paramref name="number"/>.</summary>
    public static string IconPathOf(int number) => number == 1 ? IconPath : $"icons/shaper-brush-{number}.png";

    /// <summary>The brush's name in <paramref name="language"/> (a player's): "Shaper Brush", "Shaper Brush 2".</summary>
    public static string NameIn(string? language, int number) => number > 1
        ? ShaperLocale.In(language, "ops.items.shaper_brush.numbered", number)
        : ShaperLocale.In(language, "ops.items.shaper_brush.name");

    /// <summary>The brush's name in the game's language (the client's).</summary>
    public static string Name(int number) => number > 1
        ? ShaperLocale.Get("ops.items.shaper_brush.numbered", number)
        : ShaperLocale.Get("ops.items.shaper_brush.name");

    /// <summary>The items' shared machinery (id, bag check, give), number 1 first.</summary>
    public static IReadOnlyList<ShaperItem> Items { get; } =
    [
        .. Enumerable.Range(1, Count).Select(n => new ShaperItem(BlockNameOf(n), NameIn(ShaperLocale.English, n),
            language => NameIn(language, n))),
    ];

    /// <summary>Number 1.</summary>
    public static ShaperItem Item => Items[0];

    /// <summary>The item of <paramref name="number"/> (1 to <see cref="Count"/>).</summary>
    public static ShaperItem Of(int number) => Items[number - 1];

    /// <summary>Number 1's game id once defined; null where blocks are not available.</summary>
    public static ItemId? Id => Item.Id;

    /// <summary>Which brush <paramref name="item"/> is, 1 to <see cref="Count"/>; 0: not a Shaper Brush.</summary>
    public static int NumberOf(ItemId item)
    {
        for (int i = 0; i < Items.Count; i++)
            if (Items[i].Is(item)) return i + 1;
        return 0;
    }

    /// <summary>Whether <paramref name="item"/> is a Shaper Brush, of any number.</summary>
    public static bool Is(ItemId item) => NumberOf(item) > 0;

    /// <summary>Tests: what a player holds, instead of Kiln.Items.</summary>
    internal static Func<EntityId, ItemId>? HandOverride { get; set; }

    /// <summary>The number of the brush <paramref name="player"/> holds now (tick thread); 0: none, or the hand can't be read
    /// here.</summary>
    [ServerOnly]
    public static int NumberInHand(EntityId player)
    {
        try { return NumberOf(HandOverride?.Invoke(player) ?? (Kiln.Items.Available ? Kiln.Items.Held(player).Item : default)); }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException or ArgumentException) { return 0; }
    }

    /// <summary>The block of <paramref name="number"/>.</summary>
    public static WandBlock Block(int number = 1) => new()
    {
        // A wand block has one text per field (no per-language Texts, Kiln 32.23) and every player gets the same
        // definition: English from en.json.
        Name = NameIn(ShaperLocale.English, number),
        Description = ShaperLocale.In(ShaperLocale.English, "ops.items.shaper_brush.description"),
        Source = ShaperLocale.In(ShaperLocale.English, "ops.items.shaper_brush.source"),
        Visual = new VisualBlock { Like = LikeItem, Icon = IconPathOf(number), Tint = Tints[number - 1] },
        Primary = ShaperItem.HarmlessAttack(),
    };

    /// <summary>Defines all the brushes (both halves, at load). False where blocks are not available here: <c>//brush</c> then
    /// sets the brush Shaper mode arms.</summary>
    public static bool Define(Logger log)
    {
        const string Without = "//brush still sets the brush Shaper mode uses.";
        for (int n = 1; n <= Count; n++)
        {
            int number = n;
            bool defined = Of(number).Define(log, () => new ItemId(Blocks.Define(BlockNameOf(number), Block(number)).Id), Without);
            if (number == 1 && !defined) return false;
        }
        return true;
    }
}
