using Kiln;
using KilnShaper.Core.Ops;

namespace KilnShaper.Panel;

/// <summary>A raw Build material and the game's item whose icon represents it. Names come from the asset catalogue.</summary>
public sealed record MaterialChoice(byte Material, string Name, string Category, ItemId Icon, Color Swatch)
{
    /// <summary>The server's name for it, when this client shows its own (<see cref="MaterialCatalogue.Named"/>): the search
    /// still finds it. Null: <see cref="Name"/> is the server's.</summary>
    public string? ServerName { get; init; }
    /// <summary>Shown only where the hand or a card already holds it, never offered to pick (<see cref="Tools.GroundNames"/>).</summary>
    public bool Unlisted { get; init; }
}
public sealed class MaterialPicker
{
    public MaterialPicker(IEnumerable<MaterialChoice> choices)
    {
        Choices = choices.Where(c => c.Material != 0 && !string.IsNullOrWhiteSpace(c.Name))
            .DistinctBy(c => c.Material).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        foreach (var c in Choices) byMaterial[c.Material] = c;
        // the grounds no item names: not in the list, but the card and the badge can say which one they hold
        foreach (byte id in Tools.GroundNames.Ids)
            byMaterial[id] ??= new(id, Tools.GroundNames.Get(id), "Ground", default, Tools.GroundNames.Swatch(id)) { Unlisted = true };
        Categories = new[] { "All" }.Concat(Choices.Select(c => c.Category).Distinct().Order(StringComparer.CurrentCultureIgnoreCase)).ToArray();
    }
    public IReadOnlyList<MaterialChoice> Choices { get; }
    public IReadOnlyList<string> Categories { get; }
    private readonly MaterialChoice?[] byMaterial = new MaterialChoice?[256];
    /// <summary>The choice for <paramref name="material"/>, or null (the draw code asks several times a frame).</summary>
    public MaterialChoice? Of(byte material) => byMaterial[material];
    /// <summary>Whether <paramref name="term"/> (trimmed; empty: every one) is in one of its names.</summary>
    public static bool Matches(MaterialChoice c, string term) => term.Length == 0 || c.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
        c.ServerName?.Contains(term, StringComparison.CurrentCultureIgnoreCase) == true;
    public IReadOnlyList<MaterialChoice> Find(string category, string search)
    {
        var term = search.Trim();
        return Choices.Where(c => (category == "All" || c.Category == category) && Matches(c, term)).ToArray();
    }
}
public static class PanelNumbers
{
    public static int Step(int value, int delta, int min, int max) => (int)Math.Clamp((long)value + delta, min, max);
}

/// <summary>Labels are deliberately independent of enum/debug names; the value remains M2's operation parameter.</summary>
public sealed record ShapeChoice(string Id, string NameKey, GenerateKind? Shape = null, MasonryKind? Masonry = null)
{
    /// <summary>The shape's name in the game's language.</summary>
    public string Name => ShaperLocale.Get(NameKey); // text-keys: tools.shapes.variants.*
}
public static class ShapeChoices
{
    public static IReadOnlyList<ShapeChoice> All { get; } =
    [
        new("sphere", "tools.shapes.variants.sphere", GenerateKind.Sphere), new("hollowsphere", "tools.shapes.variants.hollowsphere", GenerateKind.HollowSphere),
        new("ellipsoid", "tools.shapes.variants.ellipsoid", GenerateKind.Ellipsoid), new("cyl", "tools.shapes.variants.cyl", GenerateKind.Cylinder),
        new("cone", "tools.shapes.variants.cone", GenerateKind.Cone), new("pyramid", "tools.shapes.variants.pyramid", GenerateKind.Pyramid),
        new("wedge", "tools.shapes.variants.wedge", GenerateKind.Wedge),
        new("arch", "tools.shapes.variants.arch", GenerateKind.Arch), new("line", "tools.shapes.variants.line", GenerateKind.Line),
        new("masonry", "tools.shapes.variants.box_solid", Masonry: MasonryKind.BoxSolid),
        new("masonry", "tools.shapes.variants.box_walls", Masonry: MasonryKind.BoxWalls),
        new("masonry", "tools.shapes.variants.box_floor", Masonry: MasonryKind.BoxFloor),
        new("masonry", "tools.shapes.variants.round_solid", Masonry: MasonryKind.RoundSolid),
        new("masonry", "tools.shapes.variants.round_walls", Masonry: MasonryKind.RoundWalls),
        new("masonry", "tools.shapes.variants.round_floor", Masonry: MasonryKind.RoundFloor)
    ];

    /// <summary>A floor (<paramref name="kind"/>: a masonry shape's kind): one row, whatever the height says.</summary>
    public static bool IsFloor(string operation, string? kind) =>
        operation == "masonry" && kind is nameof(MasonryKind.BoxFloor) or nameof(MasonryKind.RoundFloor);

    /// <summary>Whether an aimed shape has a height of its own: not the balls (as high as they are wide), a line or a floor.</summary>
    public static bool HasHeight(string operation, string? kind) =>
        operation is "cyl" or "cone" or "pyramid" or "wedge" or "arch" or "ellipsoid" or "masonry" && !IsFloor(operation, kind);
}
