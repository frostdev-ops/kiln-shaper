using Kiln;
using KilnShaper.Core.Texts;

namespace KilnShaper.Props;

/// <summary>A visual choice. ItemId provides the game's item icon when there is a matching placeable item.</summary>
public sealed record PropTemplate(Guid Id, string Name, string DisplayName, string Category, uint ItemId = 0);

/// <summary>A snapshot of the template catalogue with live, additive server exclusions.</summary>
public sealed class PropCatalogue(IEnumerable<PropTemplate> templates, Func<IReadOnlyList<string>> unsafeTemplates)
{
    // Conservative shipped exclusions for special-purpose templates, not a claim that every variant crashes.
    // Kept separate from the administrator's additive list so a config cannot enable these accidentally.
    public static IReadOnlyList<string> ShippedUnsafe { get; } = Array.AsReadOnly(new[]
    {
        "Prop_FlameAltar", "Prop_PlayerBase", "Prop_Quest", "Prop_Spawner", "Prop_Vfx", "Prop_Effect",
    });
    private readonly PropTemplate[] choices = templates.Where(t => t.Id != Guid.Empty && !string.IsNullOrWhiteSpace(t.Name))
        .DistinctBy(t => t.Id).OrderBy(t => t.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray();
    private readonly Func<IReadOnlyList<string>> exclusions = unsafeTemplates;

    public IReadOnlyList<string> Categories => Allowed().Categories;

    public IReadOnlyList<PropTemplate> Search(string search = "", string? category = null)
    {
        string term = search.Trim();
        return Allowed().Props.Where(t => (string.IsNullOrEmpty(category) || category == t.Category) &&
            (t.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase) || t.Name.Contains(term, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
    }

    /// <summary>The Props list's pictures: <see cref="Search"/>, but Shaper's invisible pieces are two pictures, not one for every
    /// size, and every invisible wall is found by the name its player reads. The two come first: in their category, and among what a
    /// search finds.</summary>
    /// <param name="language">The player's.</param>
    public IReadOnlyList<PropTemplate> Pictures(string search, string? category, string? language)
    {
        string term = search.Trim();
        var allowed = Allowed().Props;
        bool walls = string.IsNullOrEmpty(category) || category == InvisiblePieces.Category;
        var tiles = new List<PropTemplate>();
        // Each picture while the server allows one of its sizes, and under "All" only for a search: there they sort by name otherwise.
        if (walls && allowed.Any(t => InvisiblePieces.Find(t.Id) is not null))
        {
            if (Found(Words(TextRef.Of("props.pieces.wall_words"), "invisible wall"))) tiles.Add(InvisiblePieces.WallTile);
            if (Found(Words(TextRef.Of("props.pieces.floor_words"), "invisible floor roof ceiling"))) tiles.Add(InvisiblePieces.FloorTile);
        }
        var rest = allowed.Where(t => InvisiblePieces.Find(t.Id) is null && (string.IsNullOrEmpty(category) || category == t.Category) &&
            (t.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase) || t.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
             IsWall(t.Name) && PropNames.Shown(t.Name, "", null, language).Contains(term, StringComparison.OrdinalIgnoreCase)));
        if (term.Length == 0 && string.IsNullOrEmpty(category))
            return [.. rest.Concat(tiles).OrderBy(t => t.DisplayName, StringComparer.OrdinalIgnoreCase)];
        return [.. tiles, .. rest];

        // every word of the search among the picture's words, in English or the player's
        bool Found(string words) => term.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(word => words.Contains(word, StringComparison.OrdinalIgnoreCase));
        string Words(TextRef theirs, string english) => english + " " + ShaperLocale.ResolveIn(language, theirs);
    }

    private sealed record AllowedProps(string[] Blocked, PropTemplate[] Props, string[] Categories);
    private AllowedProps? allowed;

    /// <summary>The props the server lets players place, and their categories: worked out once for a list of exclusions (every
    /// page and search of the Props list asks for both).</summary>
    private AllowedProps Allowed()
    {
        var blocked = exclusions();
        if (allowed is { } kept && kept.Blocked.AsSpan().SequenceEqual(blocked.ToArray())) return kept;
        var props = Listed.Where(t => !LivingTemplates.Contains(t.Id) && !IsAnimalPlacementTemplate(t.Name) && !Unsafe(t, blocked)).ToArray();
        return allowed = new([.. blocked], props, props.Select(t => t.Category).Distinct().Order(StringComparer.OrdinalIgnoreCase).ToArray());
    }

    public PropTemplate? Resolve(string value)
    {
        var blocked = exclusions();
        bool guid = Guid.TryParse(value, out var id);
        return Listed.FirstOrDefault(t => (guid ? t.Id == id : t.Name.Equals(value, StringComparison.OrdinalIgnoreCase)) &&
            !LivingTemplates.Contains(t.Id) && !IsAnimalPlacementTemplate(t.Name) && !Unsafe(t, blocked));
    }

    /// <summary>Every kind of object an area edit takes along: copy, cut, paste, repeat, move, Blueprint save and load,
    /// <c>//set air</c> and Clear. That is the props panel's list plus anything a player can place with an item (furniture,
    /// stations, chests, lights, crops — never living animals, pets or NPCs) and the world's own objects
    /// (<see cref="IsWorldObject"/>: trees, bushes, plants, rocks, furniture, ruins, chests, pickups). Logic the world runs
    /// on (spawn points, zones, map labels, triggers) is never in it. Blocked templates (the shipped list and the server's
    /// <c>UnsafeProps</c>) stay out here too.</summary>
    public IReadOnlyList<PropTemplate> AreaTemplates { get; init; } = [];

    private static readonly IReadOnlySet<Guid> EmptyGuids = new HashSet<Guid>();

    /// <summary>Template ids known to be living creatures, animals or NPCs (<see cref="LivingTemplatesOf"/>), so area edits
    /// and Props tools leave them alone even on older Kiln versions where <c>Build.Props</c> still returns them.</summary>
    public IReadOnlySet<Guid> LivingTemplates { get; init; } = EmptyGuids;

    private Dictionary<Guid, PropTemplate>? objects;
    private PropTemplate[]? listed;

    /// <summary>What the Props list offers: the game's props and every other object Shaper copies and places
    /// (<see cref="AreaTemplates"/>), by name. Before 1.13.1 only the first were in it, so an object could be copied but not
    /// found.</summary>
    private PropTemplate[] Listed => listed ??= [.. choices.Concat(AreaTemplates.Where(t => t.Id != Guid.Empty && IsListed(t.Name)))
        .DistinctBy(t => t.Id).OrderBy(t => t.DisplayName, StringComparer.OrdinalIgnoreCase)];

    // What the game's makers left behind or marked as not to be placed.
    private static readonly string[] Leftovers = ["DEPRECATED", "DONOTPLACE", "DO_NOT_PLACE", "UNUSED", "DUMMYGFX", "CHEAT", "HASBUGS"];

    /// <summary>Whether an object that isn't one of the game's props is offered in the list. Not loot: a loose pickup is gone once it
    /// is taken, a loot chest is put down empty unless the server says otherwise (<see cref="PastedChestLoot"/>), a Shroud Root gives
    /// skill points, and a delivery box holds bought extras. Nor what the game's makers left behind.</summary>
    internal static bool IsListed(string name) =>
        !string.IsNullOrWhiteSpace(name) && !name.Contains("LootPickup_", StringComparison.OrdinalIgnoreCase) &&
        !Unlisted.Any(start => name.StartsWith(start, StringComparison.OrdinalIgnoreCase)) &&
        !Leftovers.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] Unlisted = ["LootChest_", "Loot_Node_Well_Core_", "DLCDelivery_", "test_"];

    /// <summary>The object kind for an area edit (<see cref="AreaTemplates"/> or the props panel's list), or null for
    /// logic, altars, living animals/NPCs and blocked templates.</summary>
    public PropTemplate? ResolveObject(Guid id) =>
        !LivingTemplates.Contains(id) && ObjectTemplate(id) is { } t && !IsAnimalPlacementTemplate(t.Name) && !Unsafe(t, exclusions()) ? t : null;

    /// <summary>Whether <paramref name="prop"/> is a living creature, placed farm animal, pet or NPC that Shaper must leave
    /// alone (even on older Kiln versions where <c>Build.Props(All)</c> returns placed <c>PLACEMENT_HELPER_*</c> animals).</summary>
    public bool IsLiving(PlacedProp prop) =>
        prop.Kind is TemplateKind.Creature or TemplateKind.Npc ||
        IsAnimalPlacementTemplate(prop.TemplateName) ||
        LivingTemplates.Contains(prop.Template);

    /// <summary>Whether <paramref name="id"/> is an object kind that a blocked list keeps out of area edits.</summary>
    public bool IsBlocked(Guid id) =>
        !LivingTemplates.Contains(id) && ObjectTemplate(id) is { } t && !IsAnimalPlacementTemplate(t.Name) && Unsafe(t, exclusions());

    private PropTemplate? ObjectTemplate(Guid id)
    {
        var map = objects;
        if (map is null)
        {
            map = new Dictionary<Guid, PropTemplate>();
            foreach (var t in choices.Concat(AreaTemplates))
                if (t.Id != Guid.Empty && !string.IsNullOrWhiteSpace(t.Name)) map.TryAdd(t.Id, t);
            objects = map;
        }
        return map.GetValueOrDefault(id);
    }

    private static bool Unsafe(PropTemplate template, IReadOnlyList<string> blocked) =>
        ShippedUnsafe.Any(prefix => template.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) ||
        template.Name.Contains("FlameAltar", StringComparison.OrdinalIgnoreCase) ||
        blocked.Any(s => Guid.TryParse(s, out var guid) ? guid == template.Id : template.Name.Equals(s.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>An invisible wall: the game's own, or one of Shaper's (<see cref="InvisiblePieces"/>).</summary>
    public static bool IsWall(string name) =>
        name.StartsWith("Collider_OpenWorld_Blocking", StringComparison.OrdinalIgnoreCase) || InvisiblePieces.IsPieceName(name);

    public static PropCatalogue FromTemplates(IEnumerable<TemplateInfo> templates, Func<IReadOnlyList<string>> unsafeTemplates,
        Func<TemplateInfo, string>? familyOf = null)
    {
        var list = templates as IReadOnlyCollection<TemplateInfo> ?? templates.ToArray();
        return new(list.Where(t => !Excluded(t, familyOf?.Invoke(t) ?? "") && (t.Kind == TemplateKind.Prop || IsWall(t.Name)))
            .Select(t => new PropTemplate(t.Id, t.Name, t.DisplayName, CategoryOf(t.Name))), unsafeTemplates)
        {
            LivingTemplates = LivingTemplatesOf(list, familyOf),
        };
    }

    /// <summary>The templates for <see cref="AreaTemplates"/>: kind Prop, invisible walls, anything an item places
    /// (<paramref name="placeable"/>) and the world's objects; never creatures, animals, people, protected system families
    /// (<see cref="NeverObjectFamilies"/>), or templates the game never saves or removes after a while (those come back or
    /// go by themselves).</summary>
    /// <param name="familyOf">s8-1218: each template's family (Kiln 32.18 <c>TemplateInfo.Family</c>, "" when unknown); drops
    /// living/system families (<see cref="NeverObjectFamilies"/>) everywhere (including <paramref name="placeable"/>) and
    /// drops <see cref="NotWorldObjectFamilies"/> from name-list matches (<see cref="IsWorldObject(string, string)"/>). Null:
    /// none known (in which case <see cref="IsAnimalPlacementTemplate"/> still excludes placed farm animals and pets).</param>
    public static IEnumerable<PropTemplate> AreaTemplatesOf(IEnumerable<TemplateInfo> templates, IReadOnlySet<Guid> placeable,
        Func<TemplateInfo, string>? familyOf = null) =>
        templates.Where(t =>
            {
                string family = familyOf?.Invoke(t) ?? "";
                if (Excluded(t, family)) return false;
                return t.Kind == TemplateKind.Prop || IsWall(t.Name) || placeable.Contains(t.Id) || IsWorldObject(t.Name, family);
            })
            .Select(t => new PropTemplate(t.Id, t.Name, t.DisplayName, CategoryOf(t.Name)));

    private static bool Excluded(TemplateInfo template, string family) =>
        IsLiving(template, family) || template.NeverSaved == true || template.Expires ||
        (!string.IsNullOrEmpty(family) && NeverObjectFamilies.Contains(family));

    /// <summary>Template ids in <paramref name="templates"/> that represent living creatures, animals or NPCs.</summary>
    public static IReadOnlySet<Guid> LivingTemplatesOf(IEnumerable<TemplateInfo> templates, Func<TemplateInfo, string>? familyOf = null) =>
        templates.Where(t => t.Id != Guid.Empty && IsLiving(t, familyOf?.Invoke(t) ?? "")).Select(t => t.Id).ToHashSet();

    /// <summary>Whether <paramref name="template"/> is a living creature, placed animal, pet or NPC.</summary>
    public static bool IsLiving(TemplateInfo template, string family = "") =>
        template.Kind is TemplateKind.Creature or TemplateKind.Npc ||
        (!string.IsNullOrEmpty(family) && LivingFamilies.Contains(family)) ||
        IsAnimalPlacementTemplate(template.Name);

    /// <summary>Whether <paramref name="name"/> is one of the game's placed farm-animal or pet templates
    /// (<c>PLACEMENT_HELPER_*</c> / <c>Z_PLACEMENT_HELPER_*</c>, all <c>Animal</c>-family in Enshrouded's KFC, including
    /// <c>PLACEMENT_HELPER__Pet_Cat_01_dark</c>) whose name escapes Kiln's <see cref="TemplateKind.Creature"/> prefix rule.
    /// Keeps animals out even when <c>TemplateInfo.Family</c> is unavailable on older Kiln builds or sigdbs.</summary>
    public static bool IsAnimalPlacementTemplate(string name) =>
        !string.IsNullOrEmpty(name) &&
        (name.StartsWith("PLACEMENT_HELPER_", StringComparison.OrdinalIgnoreCase) ||
         name.StartsWith("Z_PLACEMENT_HELPER_", StringComparison.OrdinalIgnoreCase));

    /// <summary>The game's families for living beings (<c>Animal</c>, <c>Npc</c>, <c>Npc_Townsfolk</c>).</summary>
    public static IReadOnlySet<string> LivingFamilies { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Animal", "Npc", "Npc_Townsfolk",
    };

    /// <summary>The game's families that are never editable props or area objects even when placed by an item (unlike
    /// <c>None</c> and <c>Water</c>, which legitimate craftable props such as water spouts and wells can carry).</summary>
    public static IReadOnlySet<string> NeverObjectFamilies { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Animal", "Npc", "Npc_Townsfolk", "Altar", "Teleporter", "Tombstone",
    };

    // The game's own name families for things that stand in the world (read from the server's templates, kfc dump
    // 2026-12-04): trees, bushes, plants and mushrooms (Scatter_Loot_*), rocks and ore (Loot_Node_*), loose pickups,
    // world chests, furniture and ruins (Props_*, Buildings_*, Dummy_Prop_*, dungeons_*), flower pots, stations and
    // crops (T1_ to T9_, Craftingstation_*). Not Scatter_VFX_* (weather and birds), spawn points, zones, labels or traps.
    // 1.5.1: the game's own landmark pieces, plain models with a collider and nothing else (kfc dump of 12-11, 19
    // templates): the crescent crown of every Elixir Well's entry tower (Elixir_Well_Prop), the statues and the lore
    // monolith. Their names start with no family above, so a copy skipped them without a word (player report 12-11).
    // 1.11.2: the huge waterwheels, which no item places (player report 12-24). The game's other Animated_* are moving platforms and traps.
    private static readonly string[] WorldFamilies =
    [
        "Scatter_Loot_", "Loot_", "LootChest_", "LootPickup_", "Props_", "Buildings_", "Dummy_Prop_", "dungeons_",
        "Flower_Pot_", "Craftingstation_",
        "Elixir_Well_Prop", "Ancient_Deco_", "Ancients_Deco_", "Desert_Deco_", "Underworld_Deco_", "Ancients_Lore_Monolith_",
        "Animated_Watermill_",
    ];

    /// <summary>s8-1218 (main, 12-04): the game's families (Kiln 32.18 <c>TemplateInfo.Family</c>) that are clearly not a
    /// world object. A name-list match in one stays out (the 12-04 dump: 68 None-family names, such as
    /// LootPickup_Gravity_* drops). Not Switch: harvest bushes and player-built doors are Switch-family. Water stays with
    /// Kiln.Water. The real line between a physical object and logic is a Kiln prop filter (a collider or a render
    /// model), a follow-up on Kiln's side.</summary>
    public static IReadOnlySet<string> NotWorldObjectFamilies { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "None", "Water", "Animal", "Npc", "Npc_Townsfolk", "Altar", "Teleporter", "Tombstone",
    };

    /// <summary>s8-1218: <see cref="IsWorldObject(string)"/>, less a template whose <paramref name="family"/> is in
    /// <see cref="NotWorldObjectFamilies"/>. A family never adds a template; "" (unknown) takes nothing out.</summary>
    public static bool IsWorldObject(string name, string family) =>
        IsWorldObject(name) && (string.IsNullOrEmpty(family) || !NotWorldObjectFamilies.Contains(family));

    /// <summary>Whether a template name belongs to one of the world's object families (see <see cref="AreaTemplates"/>).</summary>
    public static bool IsWorldObject(string name) =>
        WorldFamilies.Any(f => name.StartsWith(f, StringComparison.OrdinalIgnoreCase)) ||
        (name.Length > 3 && name[0] is 'T' or 't' && name[1] is >= '1' and <= '9' && name[2] == '_');

    /// <summary>A category's name in the game's language: the Props list's own categories (and "All") from the locale, any other as
    /// it is. The English name stays the category's id (the server filters by it).</summary>
    public static string CategoryWord(string category) => category switch
    {
        "All" => ShaperLocale.Get("props.categories.all"),
        "Invisible walls" => ShaperLocale.Get("props.categories.walls"),
        "Furniture" => ShaperLocale.Get("props.categories.furniture"),
        "Nature" => ShaperLocale.Get("props.categories.nature"),
        "Storage" => ShaperLocale.Get("props.categories.storage"),
        "Lights" => ShaperLocale.Get("props.categories.lights"),
        "Decorations" => ShaperLocale.Get("props.categories.decorations"),
        _ => category,
    };

    private static string CategoryOf(string name)
    {
        if (IsWall(name)) return InvisiblePieces.Category;
        if (name.Contains("Chair", StringComparison.OrdinalIgnoreCase) || name.Contains("Table", StringComparison.OrdinalIgnoreCase) || name.Contains("Bed", StringComparison.OrdinalIgnoreCase)) return "Furniture";
        if (name.Contains("Tree", StringComparison.OrdinalIgnoreCase) || name.Contains("Rock", StringComparison.OrdinalIgnoreCase) || name.Contains("Plant", StringComparison.OrdinalIgnoreCase)) return "Nature";
        if (name.Contains("Storage", StringComparison.OrdinalIgnoreCase) || name.Contains("Chest", StringComparison.OrdinalIgnoreCase)) return "Storage";
        if (name.Contains("Light", StringComparison.OrdinalIgnoreCase) || name.Contains("Torch", StringComparison.OrdinalIgnoreCase)) return "Lights";
        return "Decorations";
    }
}
