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

/// <summary>What a count did so far, for the tests: speed is rows and tests, not a clock.</summary>
internal sealed class CountSteps
{
    public long Rows, Tests;
    /// <summary>Called after every layer, before the count looks whether it should stop.</summary>
    public Action? Each;
    public void Add(long rows, long tests)
    {
        Rows += rows;
        Tests += tests;
        Each?.Invoke();
    }
}

/// <summary>Immutable cell-center selection. Rounded boundaries and polygon edges include their boundary cells.
/// Resizing a rounded shape stretches it; a sphere can become an ellipsoid.</summary>
public sealed class Selection
{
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
        if (Kind == SelectionKind.Ellipsoid) return InRound(x, y * y, z * z, radiusScale * radiusScale + Slack);
        if (Kind == SelectionKind.Cylinder) return InRound(x, 0, z * z, 1 + Slack);
        return InOutline((x + 1) / 2, (z + 1) / 2);
    }
    private bool InOutline(double px, double pz)
    {
        bool inside = false;
        for (int i = 0, j = polygon!.Length - 1; i < polygon.Length; j = i++)
        {
            var a = polygon[j]; var b = polygon[i];
            double cross = (px - a.X) * (b.Z - a.Z) - (pz - a.Z) * (b.X - a.X);
            if (Math.Abs(cross) <= Slack && px >= Math.Min(a.X, b.X) - Slack && px <= Math.Max(a.X, b.X) + Slack && pz >= Math.Min(a.Z, b.Z) - Slack && pz <= Math.Max(a.Z, b.Z) + Slack) return true;
            if ((a.Z > pz) != (b.Z > pz) && px < (b.X - a.X) * (pz - a.Z) / (b.Z - a.Z) + a.X) inside = !inside;
        }
        return inside;
    }
    // A long curve's box is mostly empty: walks skip the parts of a row no curve segment comes near.
    internal int NextCandidateX(int x, int y, int z, int endX) => Kind == SelectionKind.Curve ? CurveShape!.NextCandidateX(x, y, z, endX) : x;
    internal bool ContainsOffset(CellPos p, CellPos offset) => p.TryOffset(offset, out var neighbor) && Contains(neighbor);
    internal static double Unit(int p, int min, int size) => size <= 1 ? 0 : 2 * ((long)p - min) / (size - 1.0) - 1;
    /// <summary>Exact count (<see cref="CountCells(CancellationToken)"/>).</summary>
    public long Count => Kind == SelectionKind.Curve ? CurveShape!.Count : CountCells();
    /// <summary>The number of cells <see cref="Contains"/> says yes to, without asking about each: a box is its size; a rounded shape
    /// or an outline holds whole stretches of a row, so only the ends of each row are asked about (a column and an outline have the
    /// same rows in every layer). The largest shape a world can hold takes a few seconds.</summary>
    /// <param name="cancel">Looked at after every layer, so a count of any size stops at once.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancel"/> fired.</exception>
    public long CountCells(CancellationToken cancel = default) => CountCells(cancel, null);
    internal long CountCells(CancellationToken cancel, CountSteps? steps)
    {
        cancel.ThrowIfCancellationRequested();
        if (Bounds.IsEmpty) return 0;
        return Kind switch
        {
            SelectionKind.Cuboid => Bounds.Count,
            SelectionKind.Curve => CurveShape!.CountCells(cancel, steps),
            SelectionKind.PolygonPrism => CountOutline(cancel, steps) * Bounds.SizeY,
            SelectionKind.Cylinder => CountRound(1, 1 + Slack, cancel, steps) * Bounds.SizeY,
            _ => CountRound(Bounds.SizeY, radiusScale * radiusScale + Slack, cancel, steps),
        };
    }

    // How far over the edge still belongs to a shape.
    private const double Slack = 1e-12;

    // The one rule for a rounded shape: Contains and the count both ask it, in the same order, so they can't round differently. A
    // column has no height in it (yy 0).
    private static bool InRound(double x, double yy, double zz, double limit) => x * x + yy + zz <= limit;

    // A row (one y, one z) of a rounded shape is one stretch around the middle: along it x * x only falls and then only grows. A
    // square root says where it ends; the rule itself settles the last cell on either side.
    private long CountRound(int layers, double limit, CancellationToken cancel, CountSteps? steps)
    {
        int sx = Bounds.SizeX, middle = (sx - 1) / 2;
        double cells = (sx - 1) / 2.0;
        long total = 0;
        for (int iz = 0; iz < Bounds.SizeZ; iz++)
        {
            double z = Unit(iz, 0, Bounds.SizeZ), zz = z * z;
            long tests = 0;
            for (int iy = 0; iy < layers; iy++)
            {
                if ((iy & 4095) == 4095) LongWork.Step(cancel);
                double y = Kind == SelectionKind.Cylinder ? 0 : Unit(iy, 0, Bounds.SizeY), yy = y * y;
                if (!InRound(0, yy, zz, limit)) continue;
                int high = (int)Math.Clamp((1 + Math.Sqrt(Math.Max(0, limit - yy - zz))) * cells, sx / 2, sx - 1);
                if (Ask(high)) while (high < sx - 1 && Ask(high + 1)) high++;
                else
                {
                    do high--; while (high >= middle && !Ask(high));
                    if (high < middle) continue; // between two cells: the row holds none
                }
                int low = Math.Min(sx - 1 - high, high);
                if (Ask(low)) while (low > 0 && Ask(low - 1)) low--;
                else do low++; while (!Ask(low));
                total += high - low + 1;

                bool Ask(int ix) { tests++; return InRound(Unit(ix, 0, sx), yy, zz, limit); }
            }
            steps?.Add(layers, tests);
            LongWork.Step(cancel);
        }
        return total;
    }

    /// <summary>The cells <see cref="Contains"/> says yes to at (<paramref name="x"/>, <paramref name="z"/>): in every shape but a curve
    /// they are one stretch, so only its ends are asked about.</summary>
    /// <returns>Its lowest and highest cell, or null when the shape has none there.</returns>
    /// <exception cref="InvalidOperationException">A curve: it can cross a column more than once.</exception>
    public (int Low, int High)? Column(int x, int z) => Column(x, z, null);
    internal (int Low, int High)? Column(int x, int z, CountSteps? steps)
    {
        if (Kind == SelectionKind.Curve) throw new InvalidOperationException("A curve can cross a column more than once.");
        if (Bounds.IsEmpty) return null;
        int bottom = Bounds.Y, top = Bounds.Y + (Bounds.SizeY - 1), middle = bottom + (Bounds.SizeY - 1) / 2;
        long tests = 0;
        (int Low, int High)? column = null;
        if (Has(middle)) column = Kind == SelectionKind.Ellipsoid ? (Last(middle, bottom), Last(middle, top)) : (bottom, top);
        // Of an even height, two layers are the middle.
        else if (Kind == SelectionKind.Ellipsoid && middle < top && Has(middle + 1)) column = (middle + 1, Last(middle + 1, top));
        steps?.Add(1, tests);
        return column;

        bool Has(int y) { tests++; return Contains(new(x, y, z)); }
        // From a cell it has towards an end of the box: the last one it has.
        int Last(int from, int end)
        {
            if (Has(end)) return end;
            while (Math.Abs(end - from) > 1)
            {
                int half = from + (end - from) / 2;
                if (Has(half)) from = half; else end = half;
            }
            return from;
        }
    }

    // A row of an outline only changes where a side crosses it: the cells beside each crossing are asked one by one, and one cell
    // speaks for every stretch between them.
    private long CountOutline(CancellationToken cancel, CountSteps? steps)
    {
        var corners = polygon!;
        var near = new (int From, int To)[corners.Length * 2];
        int sx = Bounds.SizeX;
        long total = 0;
        for (int iz = 0; iz < Bounds.SizeZ; iz++)
        {
            double pz = (Unit(iz, 0, Bounds.SizeZ) + 1) / 2;
            int marks = 0;
            for (int i = 0, j = corners.Length - 1; i < corners.Length; j = i++)
            {
                var (a, b) = (corners[j], corners[i]);
                if (pz < Math.Min(a.Z, b.Z) - Slack || pz > Math.Max(a.Z, b.Z) + Slack) continue;
                double from = Math.Min(a.X, b.X), to = Math.Max(a.X, b.X), rise = b.Z - a.Z;
                if (rise != 0)
                {
                    // Where the side crosses the row, and how far beside it a cell still counts as on it.
                    double at = (b.X - a.X) * (pz - a.Z) / rise + a.X, wide = Slack / Math.Abs(rise);
                    (from, to) = (Math.Clamp(at - wide, from, to), Math.Clamp(at + wide, from, to));
                }
                Mark(from);
                Mark(to);
            }
            Array.Sort(near, 0, marks);
            int next = 0;
            long tests = 0;
            for (int m = 0; m < marks; m++)
            {
                var (from, to) = near[m];
                if (from > next)
                {
                    if (Ask(next)) total += from - next;
                    next = from;
                }
                for (; next <= to; next++)
                    if (Ask(next)) total++;
            }
            if (next < sx && Ask(next)) total += sx - next;
            steps?.Add(1, tests);
            LongWork.Step(cancel);

            // The cells on either side of a spot, and one more each way for what its working out rounded.
            void Mark(double at)
            {
                double cell = at * (sx - 1.0);
                near[marks++] = ((int)Math.Clamp(Math.Floor(cell) - 1, 0, sx - 1), (int)Math.Clamp(Math.Floor(cell) + 2, 0, sx - 1));
            }
            bool Ask(int ix) { tests++; return InOutline((Unit(ix, 0, sx) + 1) / 2, pz); }
        }
        return total;
    }

    /// <summary>The cell tests listing this selection's cells takes, known before anything is counted: none for a box (its count
    /// is its size), its box for a sphere or a cylinder, its box times a quarter of its corners (rounded up) for an outline
    /// (each test looks at every edge), and about its estimated cells for a curve, which skips the empty parts of its box.
    /// far-shapes: it is what going through the cells one by one costs, as an edit does, not what counting them costs
    /// (<see cref="CountCells(CancellationToken)"/> goes by rows). A group with a size limit is held to it, so it stays what it was.</summary>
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
