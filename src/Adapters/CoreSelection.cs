using Kiln;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using CoreCurve = KilnShaper.Core.Selections.Curve;
using CoreCurvePoint = KilnShaper.Core.Selections.CurvePoint;
using CoreCurveSection = KilnShaper.Core.Selections.CurveSection;
using CoreKind = KilnShaper.Core.Selections.SelectionKind;
using CoreSel = KilnShaper.Core.Selections.Selection;
using SCellPos = KilnShaper.Core.CellPos;

namespace KilnShaper.Adapters;

/// <summary>A sphere/ellipsoid, cylinder or outline (polygon prism) selection: core's <see cref="CoreSel"/> behind
/// <see cref="ISelection"/>. <see cref="Register"/> teaches <see cref="SelectionFactory"/> to build them from the wire.
/// The in-memory selection is core's own object, so expanding and shifting stay exact; a round trip through the wire
/// rebuilds it from the bounds, the radius scale and the outline's corners (a resized outline's corners are rounded to
/// cells, a resized non-cube sphere keeps its box but loses a radius scale other than 1: core has no public way to build
/// those, see the HANDOFF's follow-ups). A curve (s7-curve) is core's curve selection; its wire form always comes from the
/// curve itself (points, thickness, loop), so every change round-trips exactly. box-cap: a sphere, cylinder or outline over
/// <see cref="SelectionLimits.MaxBoundsCells"/> is never made (built, grown or stretched), so nothing counts one.</summary>
public sealed class CoreSelection : ISelection, IGrowsAllSides
{
    private readonly SelectionWire wire;
    private long count = -1;

    /// <exception cref="SelectionTooLargeException">A sphere, cylinder or outline whose cell tests are over
    /// <see cref="SelectionLimits.MaxBoundsCells"/> (box-cap: refused before anything counts it; a curve checks its own box).</exception>
    private CoreSelection(CoreSel core, SelectionWire wire)
    {
        if (core.Kind is not (CoreKind.Cuboid or CoreKind.Curve) && core.ScanCells > SelectionLimits.MaxBoundsCells)
            throw new SelectionTooLargeException();
        Core = core;
        this.wire = wire;
    }

    /// <summary>Core's selection.</summary>
    public CoreSel Core { get; }

    /// <inheritdoc/>
    public SelectionShape Shape => wire.Shape;

    /// <inheritdoc/>
    public CellBox Bounds => Core.Bounds.ToKiln();

    /// <inheritdoc/>
    /// <remarks>Counted once (a curve, sphere, cylinder or outline visits every cell: up to seconds for an admin's largest
    /// curve), from any thread: core's selection is immutable.</remarks>
    public long CellCount
    {
        get
        {
            long known = Volatile.Read(ref count);
            if (known >= 0) return known;
            known = Core.Count;
            Volatile.Write(ref count, known);
            return known;
        }
    }

    /// <inheritdoc/>
    public bool CellCountKnown => Core.Kind == CoreKind.Cuboid || Volatile.Read(ref count) >= 0;

    /// <inheritdoc/>
    public long ScanCells => Core.ScanCells;

    /// <inheritdoc/>
    public bool Contains(CellPos cell) => Core.Contains(cell.ToCore());

    /// <inheritdoc/>
    public ISelection Expand(ShaperFace face, int cells) =>
        cells < 0 ? Contract(face, -cells) : Resized(Core.Expand(face.ToCore(), cells));

    /// <inheritdoc/>
    public ISelection Contract(ShaperFace face, int cells)
    {
        if (cells < 0) return Expand(face, -cells);
        // A curve thins itself (down to its thinnest): its box says nothing about how far it may go.
        if (Core.CurveShape is not null) return Resized(Core.Contract(face.ToCore(), cells));
        var b = Core.Bounds;
        int size = face is ShaperFace.West or ShaperFace.East ? b.SizeX : face is ShaperFace.Down or ShaperFace.Up ? b.SizeY : b.SizeZ;
        return Resized(Core.Contract(face.ToCore(), Math.Min(cells, Math.Max(0, size - 1))));
    }

    /// <inheritdoc/>
    public ISelection Shift(CellPos delta) => Core.CurveShape is { } curve ? FromCurve(curve.Shift(new SCellPos(delta.X, delta.Y, delta.Z))) :
        new CoreSelection(Core.Shift(new SCellPos(delta.X, delta.Y, delta.Z)),
            wire with
            {
                Bounds = BoxMath.Offset(wire.Bounds, delta),
                Polygon = wire.Polygon.Select(p => (checked(p.X + delta.X), checked(p.Z + delta.Z))).ToArray(),
            });

    /// <inheritdoc/>
    public SelectionWire ToWire() => wire;

    /// <inheritdoc/>
    public ISelection? GrowAllSides(int cells) => Core.CurveShape is { } curve ? FromCurve(curve.GrowAllSides(cells)) : null;

    /// <summary>A curve as a Shaper selection.</summary>
    public static ISelection FromCurve(CoreCurve curve)
    {
        ArgumentNullException.ThrowIfNull(curve);
        return new CoreSelection(CoreSel.Curve(curve), new SelectionWire(SelectionShape.Curve, curve.Bounds.ToKiln(), 1, [], WireOf(curve)));
    }

    /// <summary>A curve's wire form.</summary>
    public static CurveWire WireOf(CoreCurve curve) =>
        new((byte)curve.Section, curve.Closed, curve.Radius, curve.Width, curve.Height, curve.Points.Select(p => (p.Cell.ToKiln(), p.Size)).ToArray());

    /// <summary>The curve a wire describes.</summary>
    /// <exception cref="ArgumentException">Not a valid curve (no points, too many, a thickness out of range, far too big).</exception>
    /// <exception cref="OverflowException">It reaches past the edge of the world.</exception>
    public static CoreCurve CurveOf(CurveWire w)
    {
        ArgumentNullException.ThrowIfNull(w);
        return CoreCurve.Create(w.Points.Select(p => new CoreCurvePoint(p.Cell.ToCore(), p.Size)), (CoreCurveSection)w.Section, w.Radius, w.Width,
            w.Height, w.Closed);
    }

    /// <summary>A core selection as a Shaper selection (its wire form is worked out from it and <paramref name="polygon"/>,
    /// the outline's corners in cells).</summary>
    public static ISelection From(CoreSel core, double radiusScale = 1, IReadOnlyList<(int X, int Z)>? polygon = null)
    {
        var shape = core.Kind switch
        {
            CoreKind.Cuboid => SelectionShape.Cuboid,
            CoreKind.Ellipsoid => SelectionShape.Ellipsoid,
            CoreKind.Cylinder => SelectionShape.Cylinder,
            CoreKind.Curve => SelectionShape.Curve,
            _ => SelectionShape.PolygonPrism,
        };
        if (shape == SelectionShape.Cuboid) return new CuboidSelection(core.Bounds.ToKiln());
        if (shape == SelectionShape.Curve) return FromCurve(core.CurveShape!);
        return new CoreSelection(core, new SelectionWire(shape, core.Bounds.ToKiln(), radiusScale, polygon ?? []));
    }

    /// <summary>Builds the selection a wire describes.</summary>
    /// <exception cref="ArgumentException">The wire does not describe a valid selection (an outline needs three corners
    /// enclosing an area).</exception>
    public static ISelection FromWire(SelectionWire w)
    {
        // review: a box whose cell count doesn't fit a long can't become a core box at all (its checked count throws); it is
        // spread too far, so say that (the constructor's exact check covers the rest).
        if (w.Shape is SelectionShape.Ellipsoid or SelectionShape.Cylinder && Cells(w.Bounds.SizeX, w.Bounds.SizeY, w.Bounds.SizeZ) > SelectionLimits.MaxBoundsCells)
            throw new SelectionTooLargeException();
        if (w.Shape == SelectionShape.PolygonPrism && w.Polygon.Count > 0 &&
            Cells((long)w.Polygon.Max(p => p.X) - w.Polygon.Min(p => p.X) + 1, w.Bounds.SizeY, (long)w.Polygon.Max(p => p.Z) - w.Polygon.Min(p => p.Z) + 1)
                > SelectionLimits.MaxBoundsCells)
            throw new SelectionTooLargeException();
        var box = w.Bounds.ToCore();
        CoreSel core;
        switch (w.Shape)
        {
            case SelectionShape.Cuboid:
                return new CuboidSelection(w.Bounds);
            case SelectionShape.Ellipsoid:
                if (Math.Abs(w.RadiusScale - 1) > 1e-9 && box.SizeX == box.SizeY && box.SizeY == box.SizeZ && box.SizeX % 2 == 1)
                {
                    int extent = box.SizeX / 2;
                    double side = 2 * Math.Ceiling(w.RadiusScale * extent) + 1;
                    if (double.IsFinite(side) && side * side * side > SelectionLimits.MaxBoundsCells) throw new SelectionTooLargeException();
                    core = CoreSel.Sphere(new SCellPos(box.X + extent, box.Y + extent, box.Z + extent), w.RadiusScale * extent);
                }
                else core = CoreSel.Ellipsoid(box);
                break;
            case SelectionShape.Cylinder:
                core = CoreSel.Cylinder(box);
                break;
            case SelectionShape.PolygonPrism:
                if (w.Polygon.Count < 3) throw new ArgumentException("An outline needs at least three corners.");
                var corners = w.Polygon.Select(p => new SCellPos(p.X, w.Bounds.Y, p.Z)).ToArray();
                core = CoreSel.PolygonPrism(corners, w.Bounds.Y, w.Bounds.SizeY);
                break;
            case SelectionShape.Curve:
                return FromCurve(CurveOf(w.Curve ?? throw new ArgumentException("A curve selection needs its points.")));
            default:
                throw new ArgumentException($"selection shape {w.Shape}");
        }
        return new CoreSelection(core, w with { Bounds = core.Bounds.ToKiln() });
    }

    /// <summary>Registers sphere/ellipsoid, cylinder, outline and curve with <see cref="SelectionFactory"/>.</summary>
    public static void Register()
    {
        SelectionFactory.Register(SelectionShape.Ellipsoid, FromWire);
        SelectionFactory.Register(SelectionShape.Cylinder, FromWire);
        SelectionFactory.Register(SelectionShape.PolygonPrism, FromWire);
        SelectionFactory.Register(SelectionShape.Curve, FromWire);
    }

    private static Int128 Cells(long x, long y, long z) => (Int128)Math.Max(0, x) * Math.Max(0, y) * Math.Max(0, z);

    private ISelection Resized(CoreSel resized)
    {
        if (resized.CurveShape is { } curve) return FromCurve(curve);
        var nb = resized.Bounds.ToKiln();
        var ob = wire.Bounds;
        var poly = wire.Polygon.Select(p => (Scale(p.X, ob.X, ob.SizeX, nb.X, nb.SizeX), Scale(p.Z, ob.Z, ob.SizeZ, nb.Z, nb.SizeZ))).ToArray();
        return new CoreSelection(resized, wire with { Bounds = nb, Polygon = poly });
    }

    private static int Scale(int v, int oldMin, int oldSize, int newMin, int newSize) =>
        oldSize <= 1 ? newMin : newMin + (int)Math.Round((v - (long)oldMin) * (newSize - 1.0) / (oldSize - 1.0));
}
