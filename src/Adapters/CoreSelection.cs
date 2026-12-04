using Kiln;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using CoreKind = KilnShaper.Core.Selections.SelectionKind;
using CoreSel = KilnShaper.Core.Selections.Selection;
using SCellPos = KilnShaper.Core.CellPos;

namespace KilnShaper.Adapters;

/// <summary>A sphere/ellipsoid, cylinder or outline (polygon prism) selection: core's <see cref="CoreSel"/> behind
/// <see cref="ISelection"/>. <see cref="Register"/> teaches <see cref="SelectionFactory"/> to build them from the wire.
/// The in-memory selection is core's own object, so expanding and shifting stay exact; a round trip through the wire
/// rebuilds it from the bounds, the radius scale and the outline's corners (a resized outline's corners are rounded to
/// cells, a resized non-cube sphere keeps its box but loses a radius scale other than 1: core has no public way to build
/// those, see the HANDOFF's follow-ups).</summary>
public sealed class CoreSelection : ISelection
{
    private readonly SelectionWire wire;
    private long count = -1;

    private CoreSelection(CoreSel core, SelectionWire wire)
    {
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
    public long CellCount => count >= 0 ? count : count = Core.Count;

    /// <inheritdoc/>
    public bool Contains(CellPos cell) => Core.Contains(cell.ToCore());

    /// <inheritdoc/>
    public ISelection Expand(ShaperFace face, int cells) =>
        cells < 0 ? Contract(face, -cells) : Resized(Core.Expand(face.ToCore(), cells));

    /// <inheritdoc/>
    public ISelection Contract(ShaperFace face, int cells)
    {
        if (cells < 0) return Expand(face, -cells);
        var b = Core.Bounds;
        int size = face is ShaperFace.West or ShaperFace.East ? b.SizeX : face is ShaperFace.Down or ShaperFace.Up ? b.SizeY : b.SizeZ;
        return Resized(Core.Contract(face.ToCore(), Math.Min(cells, Math.Max(0, size - 1))));
    }

    /// <inheritdoc/>
    public ISelection Shift(CellPos delta) =>
        new CoreSelection(Core.Shift(new SCellPos(delta.X, delta.Y, delta.Z)),
            wire with
            {
                Bounds = BoxMath.Offset(wire.Bounds, delta),
                Polygon = wire.Polygon.Select(p => (checked(p.X + delta.X), checked(p.Z + delta.Z))).ToArray(),
            });

    /// <inheritdoc/>
    public SelectionWire ToWire() => wire;

    /// <summary>A core selection as a Shaper selection (its wire form is worked out from it and <paramref name="polygon"/>,
    /// the outline's corners in cells).</summary>
    public static ISelection From(CoreSel core, double radiusScale = 1, IReadOnlyList<(int X, int Z)>? polygon = null)
    {
        var shape = core.Kind switch
        {
            CoreKind.Cuboid => SelectionShape.Cuboid,
            CoreKind.Ellipsoid => SelectionShape.Ellipsoid,
            CoreKind.Cylinder => SelectionShape.Cylinder,
            _ => SelectionShape.PolygonPrism,
        };
        if (shape == SelectionShape.Cuboid) return new CuboidSelection(core.Bounds.ToKiln());
        return new CoreSelection(core, new SelectionWire(shape, core.Bounds.ToKiln(), radiusScale, polygon ?? []));
    }

    /// <summary>Builds the selection a wire describes.</summary>
    /// <exception cref="ArgumentException">The wire does not describe a valid selection (an outline needs three corners
    /// enclosing an area).</exception>
    public static ISelection FromWire(SelectionWire w)
    {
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
            default:
                throw new ArgumentException($"selection shape {w.Shape}");
        }
        return new CoreSelection(core, w with { Bounds = core.Bounds.ToKiln() });
    }

    /// <summary>Registers sphere/ellipsoid, cylinder and outline with <see cref="SelectionFactory"/>.</summary>
    public static void Register()
    {
        SelectionFactory.Register(SelectionShape.Ellipsoid, FromWire);
        SelectionFactory.Register(SelectionShape.Cylinder, FromWire);
        SelectionFactory.Register(SelectionShape.PolygonPrism, FromWire);
    }

    private CoreSelection Resized(CoreSel resized)
    {
        var nb = resized.Bounds.ToKiln();
        var ob = wire.Bounds;
        var poly = wire.Polygon.Select(p => (Scale(p.X, ob.X, ob.SizeX, nb.X, nb.SizeX), Scale(p.Z, ob.Z, ob.SizeZ, nb.Z, nb.SizeZ))).ToArray();
        return new CoreSelection(resized, wire with { Bounds = nb, Polygon = poly });
    }

    private static int Scale(int v, int oldMin, int oldSize, int newMin, int newSize) =>
        oldSize <= 1 ? newMin : newMin + (int)Math.Round((v - (long)oldMin) * (newSize - 1.0) / (oldSize - 1.0));
}
