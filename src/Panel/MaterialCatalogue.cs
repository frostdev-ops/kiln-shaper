using System.Text.Json;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper.Panel;

/// <summary>Only the server resolves raw material ids. Joined clients receive item ids and use Ui.ItemImage, backed by
/// kiln.assets' game texture reader; no network artwork service or hard-coded game ids are needed.</summary>
public static class MaterialCatalogue
{
    public const int PageSize = 32;
    private sealed record Entry(byte Material, string Name, string Category, uint Icon);
    public static string Encode(MaterialChoice c) => JsonSerializer.Serialize(new Entry(c.Material, c.Name, c.Category, c.Icon.Value));
    public static MaterialChoice? TryDecode(string json)
    {
        if (json.Length > 1024) return null;
        try
        {
            var e = JsonSerializer.Deserialize<Entry>(json);
            if (e is null || e.Material == 0 || string.IsNullOrWhiteSpace(e.Name) || e.Name.Length > 160 ||
                string.IsNullOrWhiteSpace(e.Category) || e.Category.Length > 32 || e.Icon == 0) return null;
            return new(e.Material, e.Name, e.Category, new(e.Icon), new(155, 170, 160, 180));
        }
        catch (JsonException) { return null; }
    }
    /// <summary><paramref name="c"/> with this client's own name for its item: a dedicated server knows the English names only,
    /// and a host's are in the host's language. No name here (yet): as it is.</summary>
    public static MaterialChoice Named(MaterialChoice c, Func<ItemId, string?> nameOf) =>
        nameOf(c.Icon) is { } own && !string.IsNullOrWhiteSpace(own) && own != c.Name ? c with { Name = own, ServerName = c.ServerName ?? c.Name } : c;
    public static IReadOnlyList<MaterialChoice> FromItems(IEnumerable<ItemInfo> items, Func<uint, byte> materialOf) =>
        items.Select(i => (Item: i, Material: materialOf(i.Id.Value)))
            .Where(x => x.Material != 0 && !string.IsNullOrWhiteSpace(x.Item.DisplayName))
            .Select(x => new MaterialChoice(x.Material, x.Item.DisplayName![..Math.Min(160, x.Item.DisplayName!.Length)],
                x.Material < 128 ? "Ground" : "Blocks", x.Item.Id, new(155, 170, 160, 180)))
            .DistinctBy(x => x.Material).Take(255).OrderBy(x => x.Material).ToArray();
    public static ShaperArgs Page(IReadOnlyList<MaterialChoice> materials, int offset, double cellSize, WorldPosition origin, int kept)
    {
        offset = Math.Clamp(offset, 0, 255);
        var rows = materials.Skip(offset).Take(PageSize).ToArray();
        var data = new ShaperArgs().Set("cellSize", cellSize).Set("originX", origin.X).Set("originY", origin.Y).Set("originZ", origin.Z)
            .Set("kept", Math.Max(0, kept)).Set("next", offset + rows.Length < materials.Count ? offset + rows.Length : -1);
        for (int i = 0; i < rows.Length; i++) data.Set($"m{i}", Encode(rows[i]));
        return data;
    }
}

/// <summary>Read-only, permission/rate-checked through RequestPipeline like every other operation. At most 32 material
/// records (38 argument fields) per reply, 255 in total. It never reads client world data or writes the world.</summary>
public sealed class PanelCatalogueOperation(ShaperServices services) : IShaperOperation
{
    private IReadOnlyList<MaterialChoice>? materials;
    public string Id => "panel.catalog";
    public string DisplayName => "Materials";
    public ShaperTabs Tab => ShaperTabs.Select;
    public OperationTraits Traits => OperationTraits.Read;
    public string? PermissionNode => null;
    public string Usage => "panel.catalog";
    public OperationFootprint Footprint(OperationContext context, out OperationOutcome? refusal)
    { refusal = null; return OperationFootprint.None; }
    public Task<OperationOutcome> RunAsync(OperationContext context)
    {
        // The operation object is per server lifecycle. An empty early registry is retried on the next reading.
        if (materials is not { Count: > 0 }) materials = MaterialCatalogue.FromItems(Items.All, Build.MaterialOf);
        var data = MaterialCatalogue.Page(materials, context.Args.GetInt("offset"), context.World.CellSize, context.World.Origin, services.Kept.Count);
        return Task.FromResult(OperationOutcome.Done(ShaperLocale.In(context.Language, "panel.catalog_ready"), data: data));
    }
}
