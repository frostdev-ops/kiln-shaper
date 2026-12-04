using System.Collections;

namespace KilnShaper.Core.Selections;

/// <summary>Selection geometry.</summary>
public enum SelectionKind
{
    /// <summary>Every cell in an axis-aligned box.</summary>
    Cuboid,
    /// <summary>A cell-center ellipsoid, including spheres.</summary>
    Ellipsoid,
    /// <summary>A vertical elliptical cylinder.</summary>
    Cylinder,
    /// <summary>An X/Z polygon extruded along Y.</summary>
    PolygonPrism,
    /// <summary>A round or flat cross-section swept along a smooth curve through points (<see cref="Selections.Curve"/>).</summary>
    Curve,
}

/// <summary>Immutable cell-center selection. Rounded boundaries and polygon edges include their boundary cells.
/// Resizing a rounded shape stretches it; a sphere can become an ellipsoid.</summary>
public sealed class Selection
{
    /// <summary>The most cells counting or listing a selection may look at (<see cref="ScanCells"/>): 512 × 512 × 512, or the
    /// same room in another shape (2^27, 32 × what one change reads at once). A huge thin sphere, cylinder or outline holds few
    /// cells but its box is walked, so it would stall whoever counts it. A curve refuses a bigger box itself
    /// (<see cref="Curve.MaxBoundsCells"/>); Shaper refuses the other shapes a player makes over it. The shapes kernels use
    /// inside (a generated ball clipped to the area) are not capped: they are only tested cell by cell within what was read.</summary>
    public const long MaxBoundsCells = 1L << 27;

    private readonly (double X, double Z)[]? polygon;
    private readonly double radiusScale;
    /// <summary>Geometry kind.</summary>
    public SelectionKind Kind { get; }
    /// <summary>Bounding box, possibly containing unselected cells.</summary>
    public CellBox Bounds { get; }
    /// <summary>A <see cref="SelectionKind.Curve"/> selection's curve; null for the other kinds.</summary>
    public Curve? CurveShape { get; }
    private Selection(SelectionKind kind, CellBox bounds, (double X, double Z)[]? polygon = null, double radiusScale = 1, Curve? curve = null)
    { Kind = kind; Bounds = bounds; this.polygon = polygon; this.radiusScale = radiusScale; CurveShape = curve; }
    /// <summary>The cells of a curve (s7-curve).</summary>
    public static Selection Curve(Curve curve)
    {
        ArgumentNullException.ThrowIfNull(curve);
        return new(SelectionKind.Curve, curve.Bounds, curve: curve);
    }
    /// <summary>All cells of a box.</summary>
    public static Selection Cuboid(CellBox box) => new(SelectionKind.Cuboid, box);
    /// <summary>A sphere, measured between cell centers; radius is in cells, not metres.</summary>
    public static Selection Sphere(CellPos center, double radius)
    {
        if (!double.IsFinite(radius) || radius < 0 || radius > int.MaxValue / 2 - 1) throw new ArgumentOutOfRangeException(nameof(radius));
        int extent = (int)Math.Ceiling(radius);
        return new(SelectionKind.Ellipsoid, new(checked(center.X - extent), checked(center.Y - extent), checked(center.Z - extent), extent * 2 + 1, extent * 2 + 1, extent * 2 + 1), radiusScale: extent == 0 ? 1 : radius / extent);
    }
    /// <summary>An ellipsoid touching the extreme cell centers of its bounds. A singleton axis has zero radius.</summary>
    public static Selection Ellipsoid(CellBox box) => new(SelectionKind.Ellipsoid, box);
    /// <summary>A vertical elliptical cylinder including its top and bottom.</summary>
    public static Selection Cylinder(CellBox box) => new(SelectionKind.Cylinder, box);
    /// <summary>A concave or convex polygon in X/Z, extruded for height cells from minY. Vertex Y is ignored.</summary>
    public static Selection PolygonPrism(ReadOnlySpan<CellPos> vertices, int minY, int height)
    {
        if (vertices.Length < 3) throw new ArgumentException("A polygon needs at least three vertices.", nameof(vertices));
        int minX = int.MaxValue, minZ = int.MaxValue, maxX = int.MinValue, maxZ = int.MinValue;
        Int128 area = 0;
        for (int i = 0; i < vertices.Length; i++)
        {
            var p = vertices[i]; var q = vertices[(i + 1) % vertices.Length];
            minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X); minZ = Math.Min(minZ, p.Z); maxZ = Math.Max(maxZ, p.Z);
            area += (Int128)p.X * q.Z - (Int128)q.X * p.Z;
        }
        if (area == 0) throw new ArgumentException("The polygon must have an area.", nameof(vertices));
        var box = new CellBox(minX, minY, minZ, checked(maxX - minX + 1), height, checked(maxZ - minZ + 1));
        var poly = new (double, double)[vertices.Length];
        for (int i = 0; i < poly.Length; i++) poly[i] = ((double)((long)vertices[i].X - minX) / (maxX - (double)minX), (double)((long)vertices[i].Z - minZ) / (maxZ - (double)minZ));
        return new(SelectionKind.PolygonPrism, box, poly);
    }
    /// <summary>Whether the cell center belongs to this selection.</summary>
    public bool Contains(CellPos p)
    {
        if (!Bounds.Contains(p)) return false;
        if (Kind == SelectionKind.Cuboid) return true;
        if (Kind == SelectionKind.Curve) return CurveShape!.Contains(p);
        double x = Unit(p.X, Bounds.X, Bounds.SizeX), y = Unit(p.Y, Bounds.Y, Bounds.SizeY), z = Unit(p.Z, Bounds.Z, Bounds.SizeZ);
        if (Kind == SelectionKind.Ellipsoid) return x * x + y * y + z * z <= radiusScale * radiusScale + 1e-12;
        if (Kind == SelectionKind.Cylinder) return x * x + z * z <= 1 + 1e-12;
        double px = (x + 1) / 2, pz = (z + 1) / 2;
        bool inside = false;
        for (int i = 0, j = polygon!.Length - 1; i < polygon.Length; j = i++)
        {
            var a = polygon[j]; var b = polygon[i];
            double cross = (px - a.X) * (b.Z - a.Z) - (pz - a.Z) * (b.X - a.X);
            if (Math.Abs(cross) <= 1e-12 && px >= Math.Min(a.X, b.X) - 1e-12 && px <= Math.Max(a.X, b.X) + 1e-12 && pz >= Math.Min(a.Z, b.Z) - 1e-12 && pz <= Math.Max(a.Z, b.Z) + 1e-12) return true;
            if ((a.Z > pz) != (b.Z > pz) && px < (b.X - a.X) * (pz - a.Z) / (b.Z - a.Z) + a.X) inside = !inside;
        }
        return inside;
    }
    // A long curve's box is mostly empty: walks skip the parts of a row no curve segment comes near.
    internal int NextCandidateX(int x, int y, int z, int endX) => Kind == SelectionKind.Curve ? CurveShape!.NextCandidateX(x, y, z, endX) : x;
    internal bool ContainsOffset(CellPos p, CellPos offset) => p.TryOffset(offset, out var neighbor) && Contains(neighbor);
    internal static double Unit(int p, int min, int size) => size <= 1 ? 0 : 2 * ((long)p - min) / (size - 1.0) - 1;
    /// <summary>Exact count; non-box shapes scan their bounds without per-cell allocations (a cylinder or an outline only its
    /// bottom layer: every layer is the same).</summary>
    public long Count
    {
        get
        {
            if (Kind == SelectionKind.Cuboid) return Bounds.Count;
            if (Kind == SelectionKind.Curve) return CurveShape!.Count;
            long count = 0;
            if (Kind is SelectionKind.Cylinder or SelectionKind.PolygonPrism)
            {
                foreach (var _ in Cells(new CellBox(Bounds.X, Bounds.Y, Bounds.Z, Bounds.SizeX, Math.Min(1, Bounds.SizeY), Bounds.SizeZ))) count++;
                return count * Bounds.SizeY;
            }
            foreach (var _ in Cells()) count++;
            return count;
        }
    }
    /// <summary>The cell tests listing this selection's cells takes, known before anything is counted: none for a box (its count
    /// is its size), its box for a sphere or a cylinder, its box times a quarter of its corners (rounded up) for an outline
    /// (each test looks at every edge), and about its estimated cells for a curve, which skips the empty parts of its box.
    /// Compare it with <see cref="MaxBoundsCells"/> before counting a shape someone else made.</summary>
    public long ScanCells => Kind switch
    {
        SelectionKind.Cuboid => 0,
        SelectionKind.Curve => (long)Math.Min(Math.Ceiling(CurveShape!.EstimatedCells), long.MaxValue),
        SelectionKind.PolygonPrism => Bounds.Count > long.MaxValue / ((polygon!.Length + 3) / 4) ? long.MaxValue : Bounds.Count * ((polygon.Length + 3) / 4),
        _ => Bounds.Count,
    };
    /// <summary>Allocation-free enumeration, x fastest, then y, then z.</summary>
    public CellEnumerable Cells() => new(this, Bounds);
    /// <summary>Allocation-free enumeration clipped to a snapshot.</summary>
    public CellEnumerable Cells(CellBox clip) => new(this, Bounds.Intersect(clip));
    /// <summary>Moves a selection by a cell offset.</summary>
    public Selection Shift(CellPos delta) => Kind == SelectionKind.Curve ? Curve(CurveShape!.Shift(delta)) : new(Kind, Bounds.Offset(delta), polygon, radiusScale);
    /// <summary>Moves in a face direction; negative distances move the opposite way.</summary>
    public Selection Shift(Face face, int cells) => Shift(face.Offset() * cells);
    /// <summary>Extends a single face outward.</summary>
    public Selection Expand(Face face, int cells) => Resize(face, cells, false);
    /// <summary>Pulls a face inward, clamping at an empty selection.</summary>
    public Selection Contract(Face face, int cells) => Resize(face, cells, true);
    private Selection Resize(Face face, int cells, bool contract)
    {
        if (cells < 0) throw new ArgumentOutOfRangeException(nameof(cells));
        // A curve has no faces: pushing one changes its thickness (Curve.Resize).
        if (Kind == SelectionKind.Curve) return Curve(CurveShape!.Resize(face, cells, contract));
        var dir = face.Offset(); int x = Bounds.X, y = Bounds.Y, z = Bounds.Z, sx = Bounds.SizeX, sy = Bounds.SizeY, sz = Bounds.SizeZ;
        int size = dir.X != 0 ? sx : dir.Y != 0 ? sy : sz;
        int delta = contract ? -Math.Min(cells, size) : cells;
        if (dir.X != 0) { sx = checked(sx + delta); if (dir.X < 0) x = checked(x - delta); }
        if (dir.Y != 0) { sy = checked(sy + delta); if (dir.Y < 0) y = checked(y - delta); }
        if (dir.Z != 0) { sz = checked(sz + delta); if (dir.Z < 0) z = checked(z - delta); }
        return new(Kind, new(x, y, z, sx, sy, sz), polygon, radiusScale);
    }
}

/// <summary>A struct enumerable; using it as IEnumerable boxes only the enumerator, not individual cells.</summary>
public readonly struct CellEnumerable(Selection selection, CellBox bounds) : IEnumerable<CellPos>
{
    /// <summary>Starts an allocation-free traversal.</summary>
    public Enumerator GetEnumerator() => new(selection, bounds);
    IEnumerator<CellPos> IEnumerable<CellPos>.GetEnumerator() => GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    /// <summary>Visits selected cell centers in Kiln array order.</summary>
    public struct Enumerator : IEnumerator<CellPos>
    {
        private readonly Selection selection;
        private readonly CellBox bounds;
        private int x, y, z;
        private bool started, finished;
        internal Enumerator(Selection selection, CellBox bounds) { this.selection = selection; this.bounds = bounds; x = bounds.X; y = bounds.Y; z = bounds.Z; }
        /// <summary>Current cell.</summary>
        public CellPos Current { get; private set; }
        object IEnumerator.Current => Current;
        /// <summary>Advances to the next cell without allocations.</summary>
        public bool MoveNext()
        {
            if (finished || bounds.IsEmpty) return false;
            while (true)
            {
                if (!started) started = true;
                else if (++x >= bounds.End.X) { x = bounds.X; if (++y >= bounds.End.Y) { y = bounds.Y; z++; } }
                if (z >= bounds.End.Z) { finished = true; return false; }
                if (selection.Kind == SelectionKind.Curve)
                {
                    int next = selection.NextCandidateX(x, y, z, bounds.End.X);
                    if (next >= bounds.End.X) { x = bounds.End.X - 1; continue; }
                    x = next;
                }
                var p = new CellPos(x, y, z);
                if (selection.Contains(p)) { Current = p; return true; }
            }
        }
        /// <summary>Rewinding is not supported.</summary>
        public void Reset() => throw new NotSupportedException();
        /// <summary>No resources are held.</summary>
        public void Dispose() { }
    }
}
