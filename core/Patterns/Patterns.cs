namespace KilnShaper.Core.Patterns;

/// <summary>A pure, coordinate-addressed cell pattern: preview and execution must use the same seed and coordinates.</summary>
public interface ICellPattern
{
    /// <summary>Returns the desired cell at an absolute cell position, independent of traversal order.</summary>
    Cell Sample(CellPos position);
}

/// <summary>A constant cell or material.</summary>
/// <param name="cell">The exact desired raw cell and occupancy.</param>
public sealed class SinglePattern(Cell cell) : ICellPattern
{
    /// <summary>A filled material (building occupancy is set explicitly).</summary>
    public SinglePattern(byte material, byte fill = 255) : this(Cell.Of(material, fill)) { }
    /// <summary>The constant cell.</summary>
    public Cell Sample(CellPos position) => cell;
}

/// <summary>A cell and a strictly positive integer weight.</summary>
/// <param name="Cell">Candidate cell value.</param>
/// <param name="Weight">Strictly positive relative weight.</param>
public readonly record struct WeightedCell(Cell Cell, int Weight);

/// <summary>Weighted sampling using a stable 64-bit coordinate hash, not mutable System.Random state.</summary>
public sealed class WeightedPattern : ICellPattern
{
    private readonly WeightedCell[] cells;
    private readonly ulong total;
    private readonly ulong seed;
    /// <summary>Copies a nonempty palette with positive weights. Seed and world coordinates fully determine the output.</summary>
    public WeightedPattern(ReadOnlySpan<WeightedCell> cells, ulong seed)
    {
        if (cells.IsEmpty) throw new ArgumentException("A pattern needs at least one cell.", nameof(cells));
        this.cells = cells.ToArray(); this.seed = seed;
        foreach (var c in cells) { if (c.Weight <= 0) throw new ArgumentOutOfRangeException(nameof(cells), "Weights must be positive."); total = checked(total + (ulong)c.Weight); }
    }
    /// <summary>Everything this pattern may give.</summary>
    public IReadOnlyList<WeightedCell> Palette => cells;
    /// <summary>Samples without allocation or mutable random state.</summary>
    public Cell Sample(CellPos position)
    {
        ulong pick = CoordinateHash(position, seed) % total;
        foreach (var c in cells) { if (pick < (ulong)c.Weight) return c.Cell; pick -= (ulong)c.Weight; }
        return cells[^1].Cell;
    }
    internal static ulong CoordinateHash(CellPos p, ulong seed)
    {
        static ulong Mix(ulong x) { unchecked { x += 0x9E3779B97F4A7C15UL; x = (x ^ x >> 30) * 0xBF58476D1CE4E5B9UL; x = (x ^ x >> 27) * 0x94D049BB133111EBUL; return x ^ x >> 31; } }
        return Mix(Mix(Mix(seed ^ (uint)p.X) ^ (uint)p.Y) ^ (uint)p.Z);
    }
}
