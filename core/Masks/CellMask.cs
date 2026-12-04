namespace KilnShaper.Core.Masks;

/// <summary>Named shortcuts resolved from adapter-supplied material lists, never guessed ore ids.</summary>
public enum MaterialCategory
{
    /// <summary>Adapter-supplied terrain ids.</summary>
    Terrain,
    /// <summary>Adapter-supplied building ids.</summary>
    Blocks,
    /// <summary>Adapter-supplied ore ids.</summary>
    Ores,
}

/// <summary>Immutable category membership data supplied by the mod.</summary>
public sealed class MaterialCatalog
{
    private readonly bool[][] sets = [new bool[256], new bool[256], new bool[256]];
    /// <summary>Copies terrain, building and ore material ids.</summary>
    public MaterialCatalog(ReadOnlySpan<byte> terrain, ReadOnlySpan<byte> blocks, ReadOnlySpan<byte> ores)
    { foreach (byte m in terrain) sets[0][m] = true; foreach (byte m in blocks) sets[1][m] = true; foreach (byte m in ores) sets[2][m] = true; }
    /// <summary>Tests supplied category membership.</summary>
    public bool Contains(MaterialCategory category, byte material) => (uint)category < 3 ? sets[(int)category][material] : throw new ArgumentOutOfRangeException(nameof(category));
}

/// <summary>An immutable predicate over original snapshot cells, composable without per-cell allocation.</summary>
public sealed class CellMask
{
    private readonly Func<CellVolume, CellPos, Cell, bool> match;
    /// <summary>A caller-defined pure mask.</summary>
    public CellMask(Func<CellVolume, CellPos, Cell, bool> match) => this.match = match ?? throw new ArgumentNullException(nameof(match));
    /// <summary>Every cell.</summary>
    public static CellMask All { get; } = new((_, _, _) => true);
    /// <summary>Empty cells, including stale raw material.</summary>
    public static CellMask Air { get; } = new((_, _, c) => c.IsAir);
    /// <summary>Occupied cells, including unpainted buildings and partial terrain.</summary>
    public static CellMask Solid { get; } = new((_, _, c) => !c.IsAir);
    /// <summary>Occupied cells with a face next to air. Snapshot-edge neighbors are air; load a halo if needed.</summary>
    public static CellMask Surface { get; } = new((v, p, c) =>
    {
        if (c.IsAir) return false;
        foreach (var d in Faces.Neighbors) if (v.GetOrAir(p, d).IsAir) return true;
        return false;
    });
    /// <summary>Raw material membership (compose with Solid to exclude stale material on air).</summary>
    public static CellMask Materials(ReadOnlySpan<byte> materials)
    {
        var set = new bool[256]; foreach (byte m in materials) set[m] = true;
        return new((_, _, c) => set[c.Material]);
    }
    /// <summary>Occupied cells in an adapter-supplied category.</summary>
    public static CellMask Category(MaterialCategory category, MaterialCatalog catalog)
    { ArgumentNullException.ThrowIfNull(catalog); _ = catalog.Contains(category, 0); return new((_, _, c) => !c.IsAir && catalog.Contains(category, c.Material)); }
    /// <summary>Evaluates against the original snapshot, never partially written output.</summary>
    public bool Matches(CellVolume volume, CellPos position, Cell cell) => match(volume, position, cell);
    /// <summary>Intersection of masks.</summary>
    public CellMask And(CellMask other) { ArgumentNullException.ThrowIfNull(other); return new((v, p, c) => Matches(v, p, c) && other.Matches(v, p, c)); }
    /// <summary>Union of masks.</summary>
    public CellMask Or(CellMask other) { ArgumentNullException.ThrowIfNull(other); return new((v, p, c) => Matches(v, p, c) || other.Matches(v, p, c)); }
    /// <summary>Complement of a mask.</summary>
    public CellMask Not() => new((v, p, c) => !Matches(v, p, c));
}
