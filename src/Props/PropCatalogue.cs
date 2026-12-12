using Kiln;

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

    public IReadOnlyList<string> Categories => Search().Select(t => t.Category).Distinct().Order(StringComparer.OrdinalIgnoreCase).ToArray();

    public IReadOnlyList<PropTemplate> Search(string search = "", string? category = null)
    {
        var blocked = exclusions();
        return choices.Where(t => !Unsafe(t, blocked) && (string.IsNullOrEmpty(category) || category == t.Category) &&
            (t.DisplayName.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase) || t.Name.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase)))
            .ToArray();
    }

    public PropTemplate? Resolve(string value)
    {
        var blocked = exclusions();
        bool guid = Guid.TryParse(value, out var id);
        return choices.FirstOrDefault(t => (guid ? t.Id == id : t.Name.Equals(value, StringComparison.OrdinalIgnoreCase)) && !Unsafe(t, blocked));
    }

    /// <summary>Every kind of object an area edit takes along: copy, cut, paste, repeat, move, Blueprint save and load,
    /// <c>//set air</c> and Clear. That is the props panel's list plus anything a player can place with an item (furniture,
    /// stations, chests, lights, crops) and the world's own objects (<see cref="IsWorldObject"/>: trees, bushes, plants,
    /// rocks, furniture, ruins, chests, pickups). Logic the world runs on (spawn points, zones, map labels, triggers) is
    /// never in it. Blocked templates (the shipped list and the server's <c>UnsafeProps</c>) stay out here too.</summary>
    public IReadOnlyList<PropTemplate> AreaTemplates { get; init; } = [];

    private Dictionary<Guid, PropTemplate>? objects;

    /// <summary>The object kind for an area edit (<see cref="AreaTemplates"/> or the props panel's list), or null for
    /// logic, altars and blocked templates.</summary>
    public PropTemplate? ResolveObject(Guid id) => ObjectTemplate(id) is { } t && !Unsafe(t, exclusions()) ? t : null;

    /// <summary>Whether <paramref name="id"/> is an object kind that a blocked list keeps out of area edits.</summary>
    public bool IsBlocked(Guid id) => ObjectTemplate(id) is { } t && Unsafe(t, exclusions());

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

    public static bool IsWall(string name) => name.StartsWith("Collider_OpenWorld_Blocking", StringComparison.OrdinalIgnoreCase);

    public static PropCatalogue FromTemplates(IEnumerable<TemplateInfo> templates, Func<IReadOnlyList<string>> unsafeTemplates) => new(
        templates.Where(t => (t.Kind == TemplateKind.Prop || IsWall(t.Name)) && t.NeverSaved != true && !t.Expires)
            .Select(t => new PropTemplate(t.Id, t.Name, t.DisplayName, CategoryOf(t.Name))), unsafeTemplates);

    /// <summary>The templates for <see cref="AreaTemplates"/>: kind Prop, invisible walls, anything an item places
    /// (<paramref name="placeable"/>) and the world's objects; never creatures, people, or templates the game never saves
    /// or removes after a while (those come back or go by themselves).</summary>
    /// <param name="familyOf">s8-1218: each template's family (Kiln 32.18 <c>TemplateInfo.Family</c>, "" when unknown); it
    /// only takes a name-list match out (<see cref="IsWorldObject(string, string)"/>). Null: none known.</param>
    public static IEnumerable<PropTemplate> AreaTemplatesOf(IEnumerable<TemplateInfo> templates, IReadOnlySet<Guid> placeable,
        Func<TemplateInfo, string>? familyOf = null) =>
        templates.Where(t => t.Kind is not (TemplateKind.Creature or TemplateKind.Npc) && t.NeverSaved != true && !t.Expires &&
                (t.Kind == TemplateKind.Prop || IsWall(t.Name) || placeable.Contains(t.Id) || IsWorldObject(t.Name, familyOf?.Invoke(t) ?? "")))
            .Select(t => new PropTemplate(t.Id, t.Name, t.DisplayName, CategoryOf(t.Name)));

    // The game's own name families for things that stand in the world (read from the server's templates, kfc dump
    // 2026-12-04): trees, bushes, plants and mushrooms (Scatter_Loot_*), rocks and ore (Loot_Node_*), loose pickups,
    // world chests, furniture and ruins (Props_*, Buildings_*, Dummy_Prop_*, dungeons_*), flower pots, stations and
    // crops (T1_ to T9_, Craftingstation_*). Not Scatter_VFX_* (weather and birds), spawn points, zones, labels or traps.
    // 1.5.1: the game's own landmark pieces, plain models with a collider and nothing else (kfc dump of 12-11, 19
    // templates): the crescent crown of every Elixir Well's entry tower (Elixir_Well_Prop), the statues and the lore
    // monolith. Their names start with no family above, so a copy skipped them without a word (player report 12-11).
    private static readonly string[] WorldFamilies =
    [
        "Scatter_Loot_", "Loot_", "LootChest_", "LootPickup_", "Props_", "Buildings_", "Dummy_Prop_", "dungeons_",
        "Flower_Pot_", "Craftingstation_",
        "Elixir_Well_Prop", "Ancient_Deco_", "Ancients_Deco_", "Desert_Deco_", "Underworld_Deco_", "Ancients_Lore_Monolith_",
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
        if (IsWall(name)) return "Invisible walls";
        if (name.Contains("Chair", StringComparison.OrdinalIgnoreCase) || name.Contains("Table", StringComparison.OrdinalIgnoreCase) || name.Contains("Bed", StringComparison.OrdinalIgnoreCase)) return "Furniture";
        if (name.Contains("Tree", StringComparison.OrdinalIgnoreCase) || name.Contains("Rock", StringComparison.OrdinalIgnoreCase) || name.Contains("Plant", StringComparison.OrdinalIgnoreCase)) return "Nature";
        if (name.Contains("Storage", StringComparison.OrdinalIgnoreCase) || name.Contains("Chest", StringComparison.OrdinalIgnoreCase)) return "Storage";
        if (name.Contains("Light", StringComparison.OrdinalIgnoreCase) || name.Contains("Torch", StringComparison.OrdinalIgnoreCase)) return "Lights";
        return "Decorations";
    }
}
