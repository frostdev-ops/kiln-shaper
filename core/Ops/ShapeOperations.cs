using KilnShaper.Core.Masks;
using KilnShaper.Core.Patterns;
using KilnShaper.Core.Selections;

namespace KilnShaper.Core.Ops;

/// <summary>Supported generated shapes, Y up; an arch lies in X/Y and is extruded along Z unless it is turned
/// (<see cref="Generation.Arch"/>).</summary>
public enum GenerateKind
{
    /// <summary>A filled sphere with cubic bounds.</summary>
    Sphere,
    /// <summary>A sphere minus a concentric inner sphere.</summary>
    HollowSphere,
    /// <summary>A filled ellipsoid.</summary>
    Ellipsoid,
    /// <summary>A vertical elliptical cylinder.</summary>
    Cylinder,
    /// <summary>A vertical cone, full at the bottom.</summary>
    Cone,
    /// <summary>A rectangular pyramid, full at the bottom.</summary>
    Pyramid,
    /// <summary>An upper elliptical band across X (or Z), extruded along the other.</summary>
    Arch,
    /// <summary>A capsule around an inclusive segment.</summary>
    Line,
    /// <summary>A right-triangle prism: nothing at its low side, full height at the rear, full width across
    /// (<see cref="Generation.Wedge"/>).</summary>
    Wedge,
}

/// <summary>The Wedge's slope (HTR and Wulfhram, 12-21). Free (0) runs from nothing at the low side to the area's full height at
/// the rear, so the area's height sets the slope. A preset angle (1–89°) rises at that angle from the low side and runs flat
/// to the rear once it reaches the area's top; above a slope that never reaches the top, the area stays untouched.</summary>
public static class WedgeSlope
{
    /// <summary>The free slope: rear wall at the area's full height.</summary>
    public const int Free = 0;
    /// <summary>The smallest and largest preset angle in whole degrees.</summary>
    public const int MinDegrees = 1, MaxDegrees = 89;
    /// <summary>The card's chips: Free, 15°, 30°, 45°, 60°.</summary>
    public static IReadOnlyList<int> Presets { get; } = [Free, 15, 30, 45, 60];
    /// <summary>Whether <paramref name="degrees"/> is Free or a whole angle from 1 to 89.</summary>
    public static bool Valid(int degrees) => degrees == Free || degrees is >= MinDegrees and <= MaxDegrees;
    /// <summary>How many cells the slope rises per cell along its run (<paramref name="run"/> cells long,
    /// <paramref name="height"/> high).</summary>
    public static double Rise(int run, int height, int degrees)
    {
        if (!Valid(degrees)) throw new ArgumentOutOfRangeException(nameof(degrees));
        if (degrees != Free) return Math.Round(Math.Tan(degrees * Math.PI / 180), 12); // 45° is exactly 1
        if (run <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(run));
        return (double)height / run;
    }
    /// <summary>The slope's angle in degrees: the preset, or the free slope's.</summary>
    public static double Degrees(int run, int height, int degrees) =>
        degrees != Free ? Valid(degrees) ? degrees : throw new ArgumentOutOfRangeException(nameof(degrees))
        : Math.Atan(Rise(run, height, Free)) * 180 / Math.PI;
}

/// <summary>Immutable generation geometry, in cell-center coordinates. Sphere bounds must be cubic. Cone/pyramid
/// include their full bottom footprint and taper to the top cell center. Even-size tips fall between cell centers.</summary>
public sealed class Generation
{
    /// <summary>Shape kind.</summary>
    public GenerateKind Kind { get; }
    /// <summary>Candidate bounds.</summary>
    public CellBox Bounds { get; }
    /// <summary>Shell thickness in cells for hollow spheres and arches.</summary>
    public int ShellThickness { get; }
    /// <summary>A wedge's low side: <see cref="Face.West"/>, <see cref="Face.East"/>, <see cref="Face.North"/> (-z) or
    /// <see cref="Face.South"/> (+z). Unused by other shapes.</summary>
    public Face WedgeLow { get; }
    /// <summary>A wedge's preset angle in whole degrees, or <see cref="WedgeSlope.Free"/>.</summary>
    public int WedgeDegrees { get; }
    /// <summary>A wedge's rise per cell along its run.</summary>
    public double WedgeRise { get; }
    /// <summary>An arch you walk through along X: it stands across Z. Off: across X, walked through along Z.</summary>
    public bool ArchAlongX { get; }
    /// <summary>An arch that also empties the space under its band (<see cref="Empties"/>).</summary>
    public bool Opens { get; }
    private readonly CellPos start, end;
    private readonly double thickness;
    private readonly Selection outer;
    private readonly Selection? inner;
    /// <summary>Creates a bounded shape, except lines (use Line).</summary>
    public Generation(GenerateKind kind, CellBox bounds, int shellThickness = 1)
    {
        if (!Enum.IsDefined(kind) || kind == GenerateKind.Line) throw new ArgumentOutOfRangeException(nameof(kind));
        if (bounds.IsEmpty) throw new ArgumentException("Shape bounds must not be empty.", nameof(bounds));
        if (shellThickness <= 0) throw new ArgumentOutOfRangeException(nameof(shellThickness));
        if (kind is GenerateKind.Sphere or GenerateKind.HollowSphere && (bounds.SizeX != bounds.SizeY || bounds.SizeX != bounds.SizeZ))
            throw new ArgumentException("Sphere bounds must be cubic.", nameof(bounds));
        Kind = kind; Bounds = bounds; ShellThickness = shellThickness;
        if (kind == GenerateKind.Wedge) { WedgeLow = Face.North; WedgeRise = WedgeSlope.Rise(bounds.SizeZ, bounds.SizeY, WedgeSlope.Free); }
        outer = kind == GenerateKind.Cylinder ? Selection.Cylinder(bounds) : Selection.Ellipsoid(bounds);
        if (kind == GenerateKind.HollowSphere && (long)shellThickness * 2 < bounds.SizeX)
        {
            int n = shellThickness;
            inner = Selection.Ellipsoid(new(bounds.X + n, bounds.Y + n, bounds.Z + n, bounds.SizeX - 2 * n, bounds.SizeY - 2 * n, bounds.SizeZ - 2 * n));
        }
    }
    private Generation(CellPos start, CellPos end, double thickness, CellBox bounds)
    { Kind = GenerateKind.Line; Bounds = bounds; this.start = start; this.end = end; this.thickness = thickness; outer = Selection.Cuboid(bounds); ShellThickness = 1; }
    private Generation(CellBox bounds, int band, bool alongX, bool opens) : this(GenerateKind.Arch, bounds, band)
    { ArchAlongX = alongX; Opens = opens; }
    /// <summary>An arch filling <paramref name="bounds"/>, its front on the <paramref name="facing"/> side (north and south stand
    /// across X, east and west across Z). <paramref name="opens"/>: it empties the space under its band too.</summary>
    public static Generation Arch(CellBox bounds, Face facing, int band = 1, bool opens = false)
    {
        if (facing is not (Face.West or Face.East or Face.North or Face.South)) throw new ArgumentOutOfRangeException(nameof(facing));
        return new(bounds, band, facing is Face.West or Face.East, opens);
    }
    private Generation(CellBox bounds, Face low, int degrees) : this(GenerateKind.Wedge, bounds)
    {
        WedgeLow = low; WedgeDegrees = degrees;
        WedgeRise = WedgeSlope.Rise(WedgeRun, bounds.SizeY, degrees);
    }
    /// <summary>A wedge filling <paramref name="bounds"/>: nothing at the <paramref name="low"/> side, rising along the run to the
    /// rear, full width across. <paramref name="degrees"/>: <see cref="WedgeSlope.Free"/> (the rear wall is the full height) or
    /// a preset angle 1–89 (flat to the rear once it reaches the top). Column <c>i</c> (0 at the low side) stands
    /// <see cref="WedgeTop"/> cells high: the slope's height at the column's rear edge, so the rear column is the rear wall.</summary>
    public static Generation Wedge(CellBox bounds, Face low, int degrees = WedgeSlope.Free)
    {
        if (low is not (Face.West or Face.East or Face.North or Face.South)) throw new ArgumentOutOfRangeException(nameof(low));
        if (!WedgeSlope.Valid(degrees)) throw new ArgumentOutOfRangeException(nameof(degrees));
        if (bounds.IsEmpty) throw new ArgumentException("Shape bounds must not be empty.", nameof(bounds));
        return new(bounds, low, degrees);
    }
    /// <summary>A wedge's length along its slope, in cells.</summary>
    public int WedgeRun => WedgeLow is Face.West or Face.East ? Bounds.SizeX : Bounds.SizeZ;
    /// <summary>A wedge column's top in cells above the floor; <paramref name="column"/> counts from the low side (0).</summary>
    public double WedgeTop(int column) =>
        WedgeDegrees == WedgeSlope.Free ? (double)Bounds.SizeY * (column + 1) / WedgeRun : Math.Min(Bounds.SizeY, WedgeRise * (column + 1));
    /// <summary>How much of a wedge's cell lies under its slope, 0–1 (0 outside the bounds or for other shapes).</summary>
    public double Coverage(CellPos p)
    {
        if (Kind != GenerateKind.Wedge || !Bounds.Contains(p)) return 0;
        int column = WedgeLow switch
        {
            Face.West => p.X - Bounds.X,
            Face.East => Bounds.X + Bounds.SizeX - 1 - p.X,
            Face.North => p.Z - Bounds.Z,
            _ => Bounds.Z + Bounds.SizeZ - 1 - p.Z,
        };
        return Math.Clamp(WedgeTop(column) - ((long)p.Y - Bounds.Y), 0, 1);
    }
    /// <summary>A wedge's terrain fill for the cell (0–255): its share under the slope, so the top cell of every column carries
    /// the rest of the slope and terrain reads as an even ramp, not stairs.</summary>
    public byte TerrainFill(CellPos p) => (byte)Math.Clamp(Math.Round(Coverage(p) * 255), 0, 255);
    /// <summary>Whether <paramref name="p"/> lies in an even-height ellipsoid's two middle rows, inside its widest outline. No cell
    /// centre lies on the centre line then, so by the centres alone no row was as wide as the box, and one two cells high was a
    /// single column.</summary>
    private bool InMiddleRows(CellPos p)
    {
        long row = (long)p.Y - Bounds.Y;
        if (Bounds.SizeY % 2 != 0 || row != Bounds.SizeY / 2 && row != Bounds.SizeY / 2 - 1) return false;
        double x = Selection.Unit(p.X, Bounds.X, Bounds.SizeX), z = Selection.Unit(p.Z, Bounds.Z, Bounds.SizeZ);
        return x * x + z * z <= 1 + 1e-12;
    }
    /// <summary>A capsule centered on an inclusive segment; thickness is its diameter in cells.</summary>
    public static Generation Line(CellPos start, CellPos end, double thickness)
    {
        if (!double.IsFinite(thickness) || thickness <= 0 || thickness > int.MaxValue / 2) throw new ArgumentOutOfRangeException(nameof(thickness));
        int r = (int)Math.Ceiling(thickness / 2);
        var min = new CellPos(checked(Math.Min(start.X, end.X) - r), checked(Math.Min(start.Y, end.Y) - r), checked(Math.Min(start.Z, end.Z) - r));
        var max = new CellPos(checked(Math.Max(start.X, end.X) + r), checked(Math.Max(start.Y, end.Y) + r), checked(Math.Max(start.Z, end.Z) + r));
        return new(start, end, thickness, CellBox.FromCorners(min, max));
    }
    /// <summary>Whether <paramref name="p"/> is the one cell the segment passes nearest to at its step along the segment's
    /// longest axis. Between cell centres a thin line comes within half a cell of none of them (a slope of 2, 1, 1 does at
    /// every other step), so these cells belong to every line and it never has gaps.</summary>
    private bool OnLine(CellPos p)
    {
        long ax = (long)end.X - start.X, ay = (long)end.Y - start.Y, az = (long)end.Z - start.Z;
        long steps = Math.Max(Math.Abs(ax), Math.Max(Math.Abs(ay), Math.Abs(az)));
        if (steps == 0) return p == start;
        long along = Math.Abs(ax) == steps ? ((long)p.X - start.X) * Math.Sign(ax)
            : Math.Abs(ay) == steps ? ((long)p.Y - start.Y) * Math.Sign(ay) : ((long)p.Z - start.Z) * Math.Sign(az);
        if (along < 0 || along > steps) return false;
        double t = (double)along / steps;
        static long Near(int from, long by, double t) => from + (long)Math.Round(by * t, MidpointRounding.AwayFromZero);
        return p.X == Near(start.X, ax, t) && p.Y == Near(start.Y, ay, t) && p.Z == Near(start.Z, az, t);
    }
    /// <summary>Where a cell of an arch's box lies: within its outer outline, and under its band.</summary>
    private (bool Within, bool Under) InArch(CellPos p)
    {
        double rx = ((ArchAlongX ? Bounds.SizeZ : Bounds.SizeX) - 1) / 2.0, ry = Bounds.SizeY - 1.0;
        double dx = Math.Abs(ArchAlongX ? p.Z - (Bounds.Z + rx) : p.X - (Bounds.X + rx)), dy = (long)p.Y - Bounds.Y;
        // An even width has no middle column: its two middle ones share the top. By cell centres none would reach it.
        if (rx != Math.Floor(rx)) { rx -= .5; dx -= .5; }
        static double SquareRatio(double d, double radius) => radius <= 0 ? d == 0 ? 0 : double.PositiveInfinity : d * d / (radius * radius);
        if (SquareRatio(dx, rx) + SquareRatio(dy, ry) > 1 + 1e-12) return (false, false);
        double ix = rx - ShellThickness, iy = ry - ShellThickness;
        return (true, ix >= 0 && iy >= 0 && SquareRatio(dx, ix) + SquareRatio(dy, iy) <= 1 + 1e-12);
    }
    /// <summary>Whether this shape empties the cell: the space under the band of an arch that <see cref="Opens"/>.</summary>
    public bool Empties(CellPos p) => Opens && Bounds.Contains(p) && InArch(p).Under;
    /// <summary>Tests the cell center against this geometry.</summary>
    public bool Contains(CellPos p)
    {
        if (!Bounds.Contains(p)) return false;
        switch (Kind)
        {
            case GenerateKind.Sphere: case GenerateKind.Cylinder: return outer.Contains(p);
            case GenerateKind.Ellipsoid: return outer.Contains(p) || InMiddleRows(p);
            case GenerateKind.HollowSphere: return outer.Contains(p) && !(inner?.Contains(p) ?? false);
            case GenerateKind.Cone: case GenerateKind.Pyramid:
            {
                double x = Selection.Unit(p.X, Bounds.X, Bounds.SizeX), z = Selection.Unit(p.Z, Bounds.Z, Bounds.SizeZ);
                double radius = Bounds.SizeY == 1 ? 1 : 1 - ((long)p.Y - Bounds.Y) / (Bounds.SizeY - 1.0);
                return Kind == GenerateKind.Cone ? x * x + z * z <= radius * radius + 1e-12 : Math.Abs(x) <= radius + 1e-12 && Math.Abs(z) <= radius + 1e-12;
            }
            case GenerateKind.Arch: return InArch(p) is { Within: true, Under: false };
            case GenerateKind.Wedge:
                // Whole cells (building blocks, the preview): half or more of the cell under the slope.
                return Coverage(p) >= 0.5 - 1e-9;
            case GenerateKind.Line:
            {
                double ax = (double)end.X - start.X, ay = (double)end.Y - start.Y, az = (double)end.Z - start.Z;
                double bx = (double)p.X - start.X, by = (double)p.Y - start.Y, bz = (double)p.Z - start.Z;
                double length2 = ax * ax + ay * ay + az * az;
                double t = length2 == 0 ? 0 : Math.Clamp((ax * bx + ay * by + az * bz) / length2, 0, 1);
                double dx = bx - ax * t, dy = by - ay * t, dz = bz - az * t;
                return dx * dx + dy * dy + dz * dz <= thickness * thickness / 4 + 1e-12 || OnLine(p);
            }
            default: return false;
        }
    }
}

/// <summary>Pattern-filled geometry generation, clipped to an independently supplied target selection and snapshot.</summary>
public static class ShapeOperations
{
    /// <summary>Generates a shape; existing targets are overwritten only where the supplied mask permits.</summary>
    public static List<CellChange> Generate(CellVolume volume, Selection selection, CellMask mask, ICellPattern pattern, Generation shape)
    {
        ArgumentNullException.ThrowIfNull(shape); ArgumentNullException.ThrowIfNull(pattern);
        var candidates = Selection.Cuboid(shape.Bounds.Intersect(selection.Bounds));
        var inside = mask.And(new((_, p, _) => selection.Contains(p)));
        if (shape.Kind == GenerateKind.Wedge) return EditOperations.Compute(volume, candidates, inside, (p, c) => WedgeCell(shape, pattern, p, c));
        return EditOperations.Compute(volume, candidates, inside, (p, c) => shape.Contains(p) ? pattern.Sample(p) : shape.Empties(p) ? Cell.Air : c);
    }

    /// <summary>One cell of a wedge. Cells wholly under the slope take the pattern. A terrain material fills the slope's top cell
    /// partly (<see cref="Generation.TerrainFill"/>) for a smooth ramp, and never takes matter away there: existing ground keeps
    /// the larger fill, and a building block is left as it is. Building materials (whose fill byte is paint) and air get whole
    /// cells, as <see cref="Generation.Contains"/> says, with the pattern's own paint (0).</summary>
    internal static Cell WedgeCell(Generation shape, ICellPattern pattern, CellPos p, Cell c)
    {
        byte fill = shape.TerrainFill(p);
        if (fill == 0) return c;
        var s = pattern.Sample(p);
        if (fill == 255) return s;
        if (s.Class != MaterialClass.Terrain) return shape.Contains(p) ? s : c;
        if (c.Class == MaterialClass.Block) return c;
        int old = c.Class == MaterialClass.Terrain ? c.Fill : 0;
        return Cell.Of(s.Material, (byte)Math.Max(old, fill));
    }
}
