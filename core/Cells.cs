namespace KilnShaper.Core;

/// <summary>The occupied material class; building paint is not an occupancy measure.</summary>
public enum MaterialClass
{
    /// <summary>No matter, even if the raw voxel retains a material.</summary>
    Air,
    /// <summary>Occupied terrain, materials 1–127.</summary>
    Terrain,
    /// <summary>Occupied building material, 128–255, regardless of paint.</summary>
    Block,
}

/// <summary>A compact Kiln voxel: material in the low byte, terrain fill/building paint in the high byte.
/// The adapter MUST supply BlockOccupied from Kiln's block query, not infer it from paint.</summary>
/// <param name="Raw">Kiln voxel bits: material in the low byte, fill/paint in the high byte.</param>
/// <param name="BlockOccupied">True only when the block query reports an occupied building cell; zero paint is not air.</param>
public readonly record struct Cell(ushort Raw, bool BlockOccupied = false)
{
    /// <summary>Length of one grid cell in world metres.</summary>
    public const double Metres = 0.5;
    /// <summary>Raw material id: terrain 1–127, building 128–255.</summary>
    public byte Material => (byte)Raw;
    /// <summary>Terrain fill or building paint (0–255).</summary>
    public byte Fill => (byte)(Raw >> 8);
    /// <summary>True for no matter, including stale material on an empty cell.</summary>
    public bool IsAir => Material >= 128 ? !BlockOccupied : Fill == 0;
    /// <summary>The occupied cell's class.</summary>
    public MaterialClass Class => IsAir ? MaterialClass.Air : Material >= 128 ? MaterialClass.Block : MaterialClass.Terrain;
    /// <summary>Canonical empty cell.</summary>
    public static Cell Air => default;
    /// <summary>Creates terrain or an occupied building cell, including an unpainted building.</summary>
    public static Cell Of(byte material, byte fill = 255)
    {
        if (material == 0 && fill != 0) throw new ArgumentException("An occupied cell needs a material.", nameof(material));
        return new((ushort)(material | fill << 8), material >= 128);
    }
    /// <summary>Changes only the material, keeping terrain fill or building paint. The caller must keep the material class.</summary>
    public Cell Repaint(byte material)
    {
        if (IsAir) return this;
        if (material == 0 || (material >= 128) != (Class == MaterialClass.Block))
            throw new ArgumentException("Repainting must keep the material class.", nameof(material));
        return Of(material, Fill);
    }
}

/// <summary>Integer cell coordinates, Y up.</summary>
/// <param name="X">X grid coordinate.</param>
/// <param name="Y">Vertical grid coordinate.</param>
/// <param name="Z">Z grid coordinate.</param>
public readonly record struct CellPos(int X, int Y, int Z)
{
    /// <summary>Adds offsets with overflow checking.</summary>
    public static CellPos operator +(CellPos a, CellPos b) => new(checked(a.X + b.X), checked(a.Y + b.Y), checked(a.Z + b.Z));
    /// <summary>Attempts an offset; coordinates outside the integer grid are reported as absent neighbors.</summary>
    public bool TryOffset(CellPos delta, out CellPos position)
    {
        long x = (long)X + delta.X, y = (long)Y + delta.Y, z = (long)Z + delta.Z;
        if (x < int.MinValue || x > int.MaxValue || y < int.MinValue || y > int.MaxValue || z < int.MinValue || z > int.MaxValue)
        { position = default; return false; }
        position = new((int)x, (int)y, (int)z); return true;
    }
    /// <summary>Subtracts coordinates with overflow checking.</summary>
    public static CellPos operator -(CellPos a, CellPos b) => new(checked(a.X - b.X), checked(a.Y - b.Y), checked(a.Z - b.Z));
    /// <summary>Scales an offset.</summary>
    public static CellPos operator *(CellPos a, int n) => new(checked(a.X * n), checked(a.Y * n), checked(a.Z * n));
}

/// <summary>A half-open, nonnegative-size cell box. Array order is x fastest, then y, then z.</summary>
public readonly record struct CellBox
{
    /// <summary>Low x coordinate.</summary>
    public int X { get; }
    /// <summary>Low y coordinate.</summary>
    public int Y { get; }
    /// <summary>Low z coordinate.</summary>
    public int Z { get; }
    /// <summary>Width in cells.</summary>
    public int SizeX { get; }
    /// <summary>Height in cells.</summary>
    public int SizeY { get; }
    /// <summary>Depth in cells.</summary>
    public int SizeZ { get; }
    /// <summary>Creates a box; negative sizes and unrepresentable exclusive ends are refused.</summary>
    public CellBox(int x, int y, int z, int sizeX, int sizeY, int sizeZ)
    {
        if (sizeX < 0 || sizeY < 0 || sizeZ < 0 || (long)x + sizeX > int.MaxValue ||
            (long)y + sizeY > int.MaxValue || (long)z + sizeZ > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(sizeX), "Box sizes and exclusive ends must be representable.");
        X = x; Y = y; Z = z; SizeX = sizeX; SizeY = sizeY; SizeZ = sizeZ;
        _ = Count;
    }
    /// <summary>Low corner.</summary>
    public CellPos Min => new(X, Y, Z);
    /// <summary>Exclusive high corner.</summary>
    public CellPos End => new(X + SizeX, Y + SizeY, Z + SizeZ);
    /// <summary>Number of cells (checked 64-bit product).</summary>
    public long Count => checked((long)SizeX * SizeY * SizeZ);
    /// <summary>Whether any dimension is empty.</summary>
    public bool IsEmpty => SizeX == 0 || SizeY == 0 || SizeZ == 0;
    /// <summary>Tests membership.</summary>
    public bool Contains(CellPos p) => p.X >= X && p.Y >= Y && p.Z >= Z && p.X < End.X && p.Y < End.Y && p.Z < End.Z;
    /// <summary>Checked array index of local coordinates.</summary>
    public int Index(int x, int y, int z)
    {
        if ((uint)x >= SizeX || (uint)y >= SizeY || (uint)z >= SizeZ) throw new ArgumentOutOfRangeException(nameof(x));
        return checked((int)(((long)z * SizeY + y) * SizeX + x));
    }
    /// <summary>Array index of world cell coordinates.</summary>
    public int Index(CellPos p) => Index(checked(p.X - X), checked(p.Y - Y), checked(p.Z - Z));
    /// <summary>Moves this box.</summary>
    public CellBox Offset(CellPos d) => new(checked(X + d.X), checked(Y + d.Y), checked(Z + d.Z), SizeX, SizeY, SizeZ);
    /// <summary>Intersection, possibly empty.</summary>
    public CellBox Intersect(CellBox b)
    {
        int x = Math.Max(X, b.X), y = Math.Max(Y, b.Y), z = Math.Max(Z, b.Z);
        static int Extent(int start, int end) => end > start ? end - start : 0;
        return new(x, y, z, Extent(x, Math.Min(End.X, b.End.X)), Extent(y, Math.Min(End.Y, b.End.Y)), Extent(z, Math.Min(End.Z, b.End.Z)));
    }
    /// <summary>Spans both corner cells, in any order.</summary>
    public static CellBox FromCorners(CellPos a, CellPos b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z),
        checked((int)(Math.Abs((long)a.X - b.X) + 1)), checked((int)(Math.Abs((long)a.Y - b.Y) + 1)), checked((int)(Math.Abs((long)a.Z - b.Z) + 1)));
}

/// <summary>An immutable dense snapshot. Missing neighbors are treated as air by kernels; callers must load a halo
/// for accurate surface/smoothing/overlay results. Kernels clip target selections to Bounds, never mutate this snapshot.</summary>
public sealed class CellVolume
{
    private readonly Cell[] cells;
    /// <summary>Snapshot bounds.</summary>
    public CellBox Bounds { get; }
    /// <summary>Read-only cells, x fastest, then y, then z.</summary>
    public ReadOnlySpan<Cell> Cells => cells;
    /// <summary>Copies a cell span so subsequent caller writes cannot change the snapshot.</summary>
    public CellVolume(CellBox bounds, ReadOnlySpan<Cell> cells)
    {
        if (bounds.Count > int.MaxValue || bounds.Count != cells.Length) throw new ArgumentException("Cell count does not match bounds.", nameof(cells));
        Bounds = bounds; this.cells = cells.ToArray();
    }
    private CellVolume(Cell[] cells, CellBox bounds) { Bounds = bounds; this.cells = cells; }
    /// <summary>A snapshot over <paramref name="cells"/> itself, not a copy: for an array just filled for it, which nobody
    /// writes to again (a big area is hundreds of megabytes).</summary>
    public static CellVolume Over(CellBox bounds, Cell[] cells)
    {
        ArgumentNullException.ThrowIfNull(cells);
        if (bounds.Count > int.MaxValue || bounds.Count != cells.Length) throw new ArgumentException("Cell count does not match bounds.", nameof(cells));
        return new CellVolume(cells, bounds);
    }
    /// <summary>Creates an all-air snapshot.</summary>
    public CellVolume(CellBox bounds)
    {
        if (bounds.Count > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(bounds));
        Bounds = bounds; cells = new Cell[(int)bounds.Count];
    }
    /// <summary>Reads a cell within the snapshot.</summary>
    public Cell this[CellPos p] => cells[Bounds.Index(p)];
    /// <summary>Reads a cell or returns canonical air beyond the snapshot.</summary>
    public Cell GetOrAir(CellPos p) => Bounds.Contains(p) ? this[p] : Cell.Air;
    /// <summary>Reads an offset neighbor, treating unrepresentable coordinates as air.</summary>
    public Cell GetOrAir(CellPos position, CellPos offset) => position.TryOffset(offset, out var neighbor) ? GetOrAir(neighbor) : Cell.Air;
    /// <summary>Produces a new snapshot after checking every expected old value. Duplicate positions are refused.</summary>
    public CellVolume Apply(IReadOnlyList<CellChange> changes)
    {
        var result = cells.ToArray();
        var seen = new HashSet<CellPos>();
        foreach (var c in changes)
        {
            if (!seen.Add(c.Position) || this[c.Position] != c.Before) throw new InvalidOperationException("Changes must be unique and match the snapshot.");
            result[Bounds.Index(c.Position)] = c.After;
        }
        return new(Bounds, result);
    }
}

/// <summary>A compare-and-write proposal; this is not a world write or an authorization decision.</summary>
/// <param name="Position">Absolute target cell.</param>
/// <param name="Before">Expected snapshot value, including building occupancy.</param>
/// <param name="After">Proposed replacement, including building occupancy.</param>
public readonly record struct CellChange(CellPos Position, Cell Before, Cell After);

/// <summary>The six axis-aligned faces.</summary>
public enum Face
{
    /// <summary>Negative X.</summary>
    West,
    /// <summary>Positive X.</summary>
    East,
    /// <summary>Negative Y.</summary>
    Down,
    /// <summary>Positive Y.</summary>
    Up,
    /// <summary>Negative Z.</summary>
    North,
    /// <summary>Positive Z.</summary>
    South,
}

/// <summary>Face directions in cells.</summary>
public static class Faces
{
    private static readonly CellPos[] offsets = [new(-1, 0, 0), new(1, 0, 0), new(0, -1, 0), new(0, 1, 0), new(0, 0, -1), new(0, 0, 1)];
    /// <summary>Six face-neighbor offsets.</summary>
    public static ReadOnlySpan<CellPos> Neighbors => offsets;
    /// <summary>The outward unit offset.</summary>
    public static CellPos Offset(this Face face) => (uint)face < offsets.Length ? offsets[(int)face] : throw new ArgumentOutOfRangeException(nameof(face));
}
