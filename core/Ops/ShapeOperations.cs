using KilnShaper.Core.Masks;
using KilnShaper.Core.Patterns;
using KilnShaper.Core.Selections;

namespace KilnShaper.Core.Ops;

/// <summary>Supported generated shapes, Y up; an arch lies in X/Y and is extruded along Z.</summary>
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
    /// <summary>An upper elliptical band in X/Y, extruded along Z.</summary>
    Arch,
    /// <summary>A capsule around an inclusive segment.</summary>
    Line,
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
        outer = kind == GenerateKind.Cylinder ? Selection.Cylinder(bounds) : Selection.Ellipsoid(bounds);
        if (kind == GenerateKind.HollowSphere && (long)shellThickness * 2 < bounds.SizeX)
        {
            int n = shellThickness;
            inner = Selection.Ellipsoid(new(bounds.X + n, bounds.Y + n, bounds.Z + n, bounds.SizeX - 2 * n, bounds.SizeY - 2 * n, bounds.SizeZ - 2 * n));
        }
    }
    private Generation(CellPos start, CellPos end, double thickness, CellBox bounds)
    { Kind = GenerateKind.Line; Bounds = bounds; this.start = start; this.end = end; this.thickness = thickness; outer = Selection.Cuboid(bounds); ShellThickness = 1; }
    /// <summary>A capsule centered on an inclusive segment; thickness is its diameter in cells.</summary>
    public static Generation Line(CellPos start, CellPos end, double thickness)
    {
        if (!double.IsFinite(thickness) || thickness <= 0 || thickness > int.MaxValue / 2) throw new ArgumentOutOfRangeException(nameof(thickness));
        int r = (int)Math.Ceiling(thickness / 2);
        var min = new CellPos(checked(Math.Min(start.X, end.X) - r), checked(Math.Min(start.Y, end.Y) - r), checked(Math.Min(start.Z, end.Z) - r));
        var max = new CellPos(checked(Math.Max(start.X, end.X) + r), checked(Math.Max(start.Y, end.Y) + r), checked(Math.Max(start.Z, end.Z) + r));
        return new(start, end, thickness, CellBox.FromCorners(min, max));
    }
    /// <summary>Tests the cell center against this geometry.</summary>
    public bool Contains(CellPos p)
    {
        if (!Bounds.Contains(p)) return false;
        switch (Kind)
        {
            case GenerateKind.Sphere: case GenerateKind.Ellipsoid: case GenerateKind.Cylinder: return outer.Contains(p);
            case GenerateKind.HollowSphere: return outer.Contains(p) && !(inner?.Contains(p) ?? false);
            case GenerateKind.Cone: case GenerateKind.Pyramid:
            {
                double x = Selection.Unit(p.X, Bounds.X, Bounds.SizeX), z = Selection.Unit(p.Z, Bounds.Z, Bounds.SizeZ);
                double radius = Bounds.SizeY == 1 ? 1 : 1 - ((long)p.Y - Bounds.Y) / (Bounds.SizeY - 1.0);
                return Kind == GenerateKind.Cone ? x * x + z * z <= radius * radius + 1e-12 : Math.Abs(x) <= radius + 1e-12 && Math.Abs(z) <= radius + 1e-12;
            }
            case GenerateKind.Arch:
            {
                double rx = (Bounds.SizeX - 1) / 2.0, ry = Bounds.SizeY - 1.0;
                double dx = p.X - (Bounds.X + rx), dy = (long)p.Y - Bounds.Y;
                static double SquareRatio(double d, double radius) => radius <= 0 ? d == 0 ? 0 : double.PositiveInfinity : d * d / (radius * radius);
                if (SquareRatio(dx, rx) + SquareRatio(dy, ry) > 1 + 1e-12) return false;
                double ix = rx - ShellThickness, iy = ry - ShellThickness;
                return ix < 0 || iy < 0 || SquareRatio(dx, ix) + SquareRatio(dy, iy) > 1 + 1e-12;
            }
            case GenerateKind.Line:
            {
                double ax = (double)end.X - start.X, ay = (double)end.Y - start.Y, az = (double)end.Z - start.Z;
                double bx = (double)p.X - start.X, by = (double)p.Y - start.Y, bz = (double)p.Z - start.Z;
                double length2 = ax * ax + ay * ay + az * az;
                double t = length2 == 0 ? 0 : Math.Clamp((ax * bx + ay * by + az * bz) / length2, 0, 1);
                double dx = bx - ax * t, dy = by - ay * t, dz = bz - az * t;
                return dx * dx + dy * dy + dz * dz <= thickness * thickness / 4 + 1e-12;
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
        return EditOperations.Compute(volume, candidates, mask.And(new((_, p, _) => selection.Contains(p))), (p, c) => shape.Contains(p) ? pattern.Sample(p) : c);
    }
}
