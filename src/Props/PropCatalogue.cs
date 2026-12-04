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

    private static bool Unsafe(PropTemplate template, IReadOnlyList<string> blocked) =>
        ShippedUnsafe.Any(prefix => template.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) ||
        template.Name.Contains("FlameAltar", StringComparison.OrdinalIgnoreCase) ||
        blocked.Any(s => Guid.TryParse(s, out var guid) ? guid == template.Id : template.Name.Equals(s.Trim(), StringComparison.OrdinalIgnoreCase));

    public static bool IsWall(string name) => name.StartsWith("Collider_OpenWorld_Blocking", StringComparison.OrdinalIgnoreCase);

    public static PropCatalogue FromTemplates(IEnumerable<TemplateInfo> templates, Func<IReadOnlyList<string>> unsafeTemplates) => new(
        templates.Where(t => (t.Kind == TemplateKind.Prop || IsWall(t.Name)) && t.NeverSaved != true && !t.Expires)
            .Select(t => new PropTemplate(t.Id, t.Name, t.DisplayName, CategoryOf(t.Name))), unsafeTemplates);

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
