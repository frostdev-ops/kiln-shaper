using Kiln;
using KilnShaper.Core.Ops;

namespace KilnShaper.Panel;

/// <summary>A raw Build material and the game's item whose icon represents it. Names come from the asset catalogue.</summary>
public sealed record MaterialChoice(byte Material, string Name, string Category, ItemId Icon, Color Swatch);
public sealed class MaterialPicker
{
    public MaterialPicker(IEnumerable<MaterialChoice> choices)
    {
        Choices = choices.Where(c => c.Material != 0 && !string.IsNullOrWhiteSpace(c.Name))
            .DistinctBy(c => c.Material).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        Categories = new[] { "All" }.Concat(Choices.Select(c => c.Category).Distinct().Order(StringComparer.CurrentCultureIgnoreCase)).ToArray();
    }
    public IReadOnlyList<MaterialChoice> Choices { get; }
    public IReadOnlyList<string> Categories { get; }
    public IReadOnlyList<MaterialChoice> Find(string category, string search)
    {
        var term = search.Trim();
        return Choices.Where(c => (category == "All" || c.Category == category) &&
            (term.Length == 0 || c.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase))).ToArray();
    }
}
public static class PanelNumbers
{
    public static int Step(int value, int delta, int min, int max) => (int)Math.Clamp((long)value + delta, min, max);
}

/// <summary>Labels are deliberately independent of enum/debug names; the value remains M2's operation parameter.</summary>
public sealed record ShapeChoice(string Id, string Name, GenerateKind? Shape = null, MasonryKind? Masonry = null);
public static class ShapeChoices
{
    public static IReadOnlyList<ShapeChoice> All { get; } =
    [
        new("sphere", "Ball", GenerateKind.Sphere), new("hollowsphere", "Hollow ball", GenerateKind.HollowSphere),
        new("ellipsoid", "Oval", GenerateKind.Ellipsoid), new("cyl", "Round column", GenerateKind.Cylinder),
        new("cone", "Cone", GenerateKind.Cone), new("pyramid", "Pyramid", GenerateKind.Pyramid),
        new("arch", "Arch", GenerateKind.Arch), new("line", "Thick line", GenerateKind.Line),
        new("masonry", "Solid box", Masonry: MasonryKind.BoxSolid),
        new("masonry", "Four walls", Masonry: MasonryKind.BoxWalls),
        new("masonry", "Box floor", Masonry: MasonryKind.BoxFloor),
        new("masonry", "Round room", Masonry: MasonryKind.RoundSolid),
        new("masonry", "Round walls", Masonry: MasonryKind.RoundWalls),
        new("masonry", "Round floor", Masonry: MasonryKind.RoundFloor)
    ];
}
