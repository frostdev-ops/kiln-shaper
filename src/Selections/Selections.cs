using Kiln;
using KilnShaper.Protocol;

namespace KilnShaper.Selections;

/// <summary>A selection's geometry (the same four kinds as core's <c>SelectionKind</c>).</summary>
public enum SelectionShape : byte
{
    /// <summary>A box between two corners.</summary>
    Cuboid = 0,
    /// <summary>A sphere or ellipsoid filling its bounds.</summary>
    Ellipsoid = 1,
    /// <summary>A vertical (elliptical) cylinder filling its bounds.</summary>
    Cylinder = 2,
    /// <summary>An outline in x/z extruded between two heights.</summary>
    PolygonPrism = 3,
}

/// <summary>The six faces of a selection, in Kiln's world axes (x east, y up, z north).</summary>
public enum ShaperFace : byte
{
    /// <summary>-x.</summary>
    West = 0,
    /// <summary>+x.</summary>
    East = 1,
    /// <summary>-y.</summary>
    Down = 2,
    /// <summary>+y.</summary>
    Up = 3,
    /// <summary>+z.</summary>
    North = 4,
    /// <summary>-z.</summary>
    South = 5,
}

/// <summary>Face helpers.</summary>
public static class ShaperFaces
{
    /// <summary>The face's outward unit step in cells.</summary>
    public static CellPos Step(this ShaperFace face) => face switch
    {
        ShaperFace.West => new(-1, 0, 0),
        ShaperFace.East => new(1, 0, 0),
        ShaperFace.Down => new(0, -1, 0),
        ShaperFace.Up => new(0, 1, 0),
        ShaperFace.North => new(0, 0, 1),
        ShaperFace.South => new(0, 0, -1),
        _ => throw new ArgumentOutOfRangeException(nameof(face)),
    };

    /// <summary>The opposite face.</summary>
    public static ShaperFace Opposite(this ShaperFace face) => (ShaperFace)((int)face ^ 1);

    /// <summary>Parses a face or direction word as typed in a command: west/east/down/up/north/south, w/e/d/u/n/s, the
    /// axes -x/+x/-y/+y/+z/-z, and "me"/"look"/"forward" resolved by the caller (false here).</summary>
    public static bool TryParse(string text, out ShaperFace face)
    {
        face = text.Trim().ToLowerInvariant() switch
        {
            "west" or "w" or "-x" => ShaperFace.West,
            "east" or "e" or "+x" or "x" => ShaperFace.East,
            "down" or "d" or "-y" => ShaperFace.Down,
            "up" or "u" or "+y" or "y" => ShaperFace.Up,
            "north" or "n" or "+z" or "z" => ShaperFace.North,
            "south" or "s" or "-z" => ShaperFace.South,
            _ => (ShaperFace)255,
        };
        return (byte)face <= 5;
    }

    /// <summary>The face a view direction points at most (for "the face you look at"): the axis with the largest
    /// component of <paramref name="forward"/>, in Kiln's world axes.</summary>
    public static ShaperFace FromDirection(double x, double y, double z)
    {
        double ax = Math.Abs(x), ay = Math.Abs(y), az = Math.Abs(z);
        if (ay >= ax && ay >= az) return y >= 0 ? ShaperFace.Up : ShaperFace.Down;
        if (ax >= az) return x >= 0 ? ShaperFace.East : ShaperFace.West;
        return z >= 0 ? ShaperFace.North : ShaperFace.South;
    }
}

/// <summary>A selection on the server's cell grid: the seam every operation reads. Core's selections (sphere, cylinder,
/// polygon prism) plug in through <see cref="SelectionFactory.Register"/>; the cuboid is built in.</summary>
public interface ISelection
{
    /// <summary>The geometry.</summary>
    SelectionShape Shape { get; }

    /// <summary>The bounding box (Kiln.Build cells), possibly with unselected cells in it.</summary>
    CellBox Bounds { get; }

    /// <summary>The exact number of selected cells.</summary>
    long CellCount { get; }

    /// <summary>Whether the cell belongs to the selection.</summary>
    bool Contains(CellPos cell);

    /// <summary>Pushes one face out by <paramref name="cells"/>.</summary>
    ISelection Expand(ShaperFace face, int cells);

    /// <summary>Pulls one face in by <paramref name="cells"/>, never below one cell.</summary>
    ISelection Contract(ShaperFace face, int cells);

    /// <summary>Moves the selection by an offset in cells.</summary>
    ISelection Shift(CellPos delta);

    /// <summary>The selection on the wire.</summary>
    SelectionWire ToWire();
}

/// <summary>Selection helpers that work for every shape.</summary>
public static class SelectionExtensions
{
    /// <summary>Moves the selection toward a face.</summary>
    public static ISelection Shift(this ISelection s, ShaperFace face, int cells)
    {
        var step = face.Step();
        return s.Shift(new CellPos(checked(step.X * cells), checked(step.Y * cells), checked(step.Z * cells)));
    }

    /// <summary>Grows (positive) or shrinks (negative) every face.</summary>
    public static ISelection ExpandAll(this ISelection s, int cells)
    {
        for (int f = 0; f < 6; f++)
            s = cells >= 0 ? s.Expand((ShaperFace)f, cells) : s.Contract((ShaperFace)f, -cells);
        return s;
    }

    /// <summary>Grows a face (positive) or pulls it in (negative).</summary>
    public static ISelection Resize(this ISelection s, ShaperFace face, int cells) =>
        cells >= 0 ? s.Expand(face, cells) : s.Contract(face, -cells);

    /// <summary>Size in metres of a box, for the HUD and the size label.</summary>
    public static (double X, double Y, double Z) Metres(this CellBox box, double cellSize = 0.5) =>
        (box.SizeX * cellSize, box.SizeY * cellSize, box.SizeZ * cellSize);
}

/// <summary>A box selection. Expand, contract and shift change its bounds; a contracted face stops at one cell.</summary>
public sealed record CuboidSelection(CellBox Bounds) : ISelection
{
    /// <inheritdoc />
    public SelectionShape Shape => SelectionShape.Cuboid;

    /// <inheritdoc />
    public long CellCount => Bounds.Count;

    /// <summary>The box between two corner cells (both included).</summary>
    public static CuboidSelection Between(CellPos a, CellPos b) => new(CellBox.FromCorners(a, b));

    /// <inheritdoc />
    public bool Contains(CellPos cell) => Bounds.Contains(cell);

    /// <inheritdoc />
    public ISelection Expand(ShaperFace face, int cells) => new CuboidSelection(BoxMath.Resize(Bounds, face, cells));

    /// <inheritdoc />
    public ISelection Contract(ShaperFace face, int cells) => new CuboidSelection(BoxMath.Resize(Bounds, face, -cells));

    /// <inheritdoc />
    public ISelection Shift(CellPos delta) => new CuboidSelection(BoxMath.Offset(Bounds, delta));

    /// <inheritdoc />
    public SelectionWire ToWire() => new(SelectionShape.Cuboid, Bounds, 1, []);
}

/// <summary>Box arithmetic shared by every selection kind (checked: an overflow throws instead of wrapping).</summary>
public static class BoxMath
{
    /// <summary>Moves one face by <paramref name="cells"/> (positive outward, negative inward). Inward stops at one cell.</summary>
    public static CellBox Resize(CellBox b, ShaperFace face, int cells)
    {
        int x = b.X, y = b.Y, z = b.Z, sx = b.SizeX, sy = b.SizeY, sz = b.SizeZ;
        switch (face)
        {
            case ShaperFace.West: { int d = Clamp(sx, cells); sx = checked(sx + d); x = checked(x - d); break; }
            case ShaperFace.East: { int d = Clamp(sx, cells); sx = checked(sx + d); break; }
            case ShaperFace.Down: { int d = Clamp(sy, cells); sy = checked(sy + d); y = checked(y - d); break; }
            case ShaperFace.Up: { int d = Clamp(sy, cells); sy = checked(sy + d); break; }
            case ShaperFace.South: { int d = Clamp(sz, cells); sz = checked(sz + d); z = checked(z - d); break; }
            case ShaperFace.North: { int d = Clamp(sz, cells); sz = checked(sz + d); break; }
            default: throw new ArgumentOutOfRangeException(nameof(face));
        }
        return new CellBox(x, y, z, sx, sy, sz);
    }

    // Outward: as asked. Inward: at most size - 1, so a face never passes the opposite one.
    private static int Clamp(int size, int delta) => delta >= 0 ? delta : -(int)Math.Min(-(long)delta, Math.Max(0, size - 1));

    /// <summary>Moves a box.</summary>
    public static CellBox Offset(CellBox b, CellPos d) =>
        new(checked(b.X + d.X), checked(b.Y + d.Y), checked(b.Z + d.Z), b.SizeX, b.SizeY, b.SizeZ);

    /// <summary>Whether two boxes share a cell.</summary>
    public static bool Overlaps(CellBox a, CellBox b) =>
        !a.IsEmpty && !b.IsEmpty &&
        a.X < (long)b.X + b.SizeX && b.X < (long)a.X + a.SizeX &&
        a.Y < (long)b.Y + b.SizeY && b.Y < (long)a.Y + a.SizeY &&
        a.Z < (long)b.Z + b.SizeZ && b.Z < (long)a.Z + a.SizeZ;

    /// <summary>The smallest box holding both.</summary>
    public static CellBox Union(CellBox a, CellBox b)
    {
        if (a.IsEmpty) return b;
        if (b.IsEmpty) return a;
        int x0 = Math.Min(a.X, b.X), y0 = Math.Min(a.Y, b.Y), z0 = Math.Min(a.Z, b.Z);
        long x1 = Math.Max((long)a.X + a.SizeX, (long)b.X + b.SizeX), y1 = Math.Max((long)a.Y + a.SizeY, (long)b.Y + b.SizeY),
            z1 = Math.Max((long)a.Z + a.SizeZ, (long)b.Z + b.SizeZ);
        return new CellBox(x0, y0, z0, checked((int)(x1 - x0)), checked((int)(y1 - y0)), checked((int)(z1 - z0)));
    }
}

/// <summary>Turns wire selections into <see cref="ISelection"/>s. The cuboid is built in; the other shapes come from
/// core's selections through an adapter that calls <see cref="Register"/> at load.</summary>
public static class SelectionFactory
{
    private static readonly Func<SelectionWire, ISelection>?[] builders = new Func<SelectionWire, ISelection>?[4];

    static SelectionFactory() => builders[(int)SelectionShape.Cuboid] = w => new CuboidSelection(w.Bounds);

    /// <summary>Installs the builder of a shape (core's adapter does this for sphere, cylinder and polygon).</summary>
    public static void Register(SelectionShape shape, Func<SelectionWire, ISelection> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        if ((int)shape >= builders.Length) throw new ArgumentOutOfRangeException(nameof(shape));
        builders[(int)shape] = build;
    }

    /// <summary>Whether a shape can be built here.</summary>
    public static bool Supports(SelectionShape shape) => (int)shape < builders.Length && builders[(int)shape] is not null;

    /// <summary>Builds the selection, or null with a plain reason when the shape is not available or the wire is bad.</summary>
    public static ISelection? TryCreate(SelectionWire wire, out string reason)
    {
        reason = "";
        if (wire.Bounds.IsEmpty) { reason = "That selection is empty."; return null; }
        if (!Supports(wire.Shape)) { reason = $"{Describe(wire.Shape)} selections aren't ready yet."; return null; }
        try { return builders[(int)wire.Shape]!(wire); }
        catch (Exception e) when (e is ArgumentException or OverflowException or InvalidDataException)
        {
            reason = "That selection doesn't fit together.";
            return null;
        }
    }

    /// <summary>A shape in plain words.</summary>
    public static string Describe(SelectionShape shape) => shape switch
    {
        SelectionShape.Cuboid => "Box",
        SelectionShape.Ellipsoid => "Sphere",
        SelectionShape.Cylinder => "Cylinder",
        SelectionShape.PolygonPrism => "Outline",
        _ => "Unknown",
    };
}
