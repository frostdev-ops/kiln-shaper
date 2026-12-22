namespace KilnShaper.Core.Selections;

/// <summary>A curve's cross-section.</summary>
public enum CurveSection : byte
{
    /// <summary>A round tube of <see cref="Curve.Radius"/> around the curve.</summary>
    Round = 0,
    /// <summary>A level band <see cref="Curve.Width"/> wide and <see cref="Curve.Height"/> tall standing on the curve: a road
    /// or a wall. The height is measured straight up and the width stays level, so a road on a slope is never tilted
    /// sideways.</summary>
    Flat = 1,
}

/// <summary>One point the player placed: the cell the curve passes through, and the thickness there as a percentage of the
/// curve's own (a taper: the radius of a round curve, the width of a flat one). Between points it changes evenly.</summary>
/// <param name="Cell">The cell (the curve passes through its centre).</param>
/// <param name="Size">The thickness here in percent, <see cref="MinSize"/> to <see cref="MaxSize"/>.</param>
public readonly record struct CurvePoint(CellPos Cell, int Size = CurvePoint.FullSize)
{
    /// <summary>No taper.</summary>
    public const int FullSize = 100;
    /// <summary>The thinnest a point may be, in percent.</summary>
    public const int MinSize = 10;
    /// <summary>The thickest a point may be, in percent.</summary>
    public const int MaxSize = 400;
}

/// <summary>A point of the smooth path in cell units (cell centres are whole numbers), with the taper there (1 = the curve's
/// own thickness).</summary>
public readonly record struct CurveVertex(double X, double Y, double Z, double Size);

/// <summary>An immutable Curve selection: a smooth path through the player's points (centripetal Catmull-Rom, so it neither
/// overshoots nor loops on uneven spacing), open or closed, with a round or flat cross-section swept along it.
/// <para>The path is sampled into short straight segments. A cell belongs to the curve when its centre lies inside the
/// cross-section swept along a segment (open ends are cut flat), or in the wedge a bend opens between two segments. A grid
/// of buckets holds the segments near each part of space, so a cell is tested against only a few of them; the grid is
/// built on first use (a client that only draws the path never builds it). Thread-safe.</para></summary>
public sealed class Curve
{
    /// <summary>The most points a curve holds.</summary>
    public const int MaxPoints = 256;
    /// <summary>Radius bounds in cells.</summary>
    public const double MinRadius = 0.5, MaxRadius = 64;
    /// <summary>Width bounds in cells.</summary>
    public const double MinWidth = 1, MaxWidth = 128;
    /// <summary>Height bounds in cells.</summary>
    public const double MinHeight = 1, MaxHeight = 128;
    /// <summary>Defaults for a new curve: a 1 m tube, a 3 m wide road one cell deep.</summary>
    public const double DefaultRadius = 2, DefaultWidth = 6, DefaultHeight = 1;
    /// <summary>The most segments the path is cut into.</summary>
    public const int MaxSegments = 16_384;
    // s8-1218 (owner: no size caps): a curve may be as big and spread as far as the cell grid allows; counting it runs off the
    // server's tick.

    private const double Eps = 1e-9;
    private const int MaxBuckets = 1 << 21;

    private readonly CurvePoint[] points;
    private readonly CellPos origin;
    // Local path (relative to origin) and its taper.
    private readonly double[] px, py, pz, ps;
    private readonly double[] boundsMin = new double[3];
    private readonly IReadOnlyList<CurveVertex> path;
    private Grid? grid;
    private long count = -1;

    /// <summary>The points, in order.</summary>
    public IReadOnlyList<CurvePoint> Points => points;
    /// <summary>The path closes back to the first point (only with three points or more).</summary>
    public bool Closed { get; }
    /// <summary>The cross-section.</summary>
    public CurveSection Section { get; }
    /// <summary>A round curve's radius in cells (kept for a flat one too, so switching back keeps it).</summary>
    public double Radius { get; }
    /// <summary>A flat curve's width in cells.</summary>
    public double Width { get; }
    /// <summary>A flat curve's height in cells, measured straight up from the path.</summary>
    public double Height { get; }
    /// <summary>A box holding every cell of the curve (it may hold a few more).</summary>
    public CellBox Bounds { get; }
    /// <summary>The smooth path in world cell units: every point is on it, in order; a closed path ends where it starts.</summary>
    public IReadOnlyList<CurveVertex> Path => path;
    /// <summary>The path's length in cells.</summary>
    public double Length { get; }
    /// <summary>A quick upper estimate of the cell count (length times the widest cross-section), known before any cell is
    /// counted: callers refuse far too big curves with it.</summary>
    public double EstimatedCells { get; }
    /// <summary>An upper bound on the cell count that is never far under it, known before any cell is counted: the estimate
    /// with both ends added (a ball's worth for a round curve, a disc's for a flat one, which a short, thick curve is mostly
    /// made of), and never more than the box. Size checks use it (perf-mod review: one round point of radius 64 is about
    /// 1.1 million cells, its estimate 13 thousand).</summary>
    public double UpperCells { get; }

    private Curve(CurvePoint[] points, bool closed, CurveSection section, double radius, double width, double height)
    {
        this.points = points;
        Section = section;
        Radius = radius;
        Width = width;
        Height = height;
        origin = points[0].Cell;
        var distinct = Distinct(points, false);
        if (closed && Distinct(points, true) is { Count: >= 3 } loop) { distinct = loop; Closed = true; }
        (px, py, pz, ps) = Sample(distinct, Closed, Step(section, radius, width, distinct));
        var verts = new CurveVertex[px.Length];
        double length = 0;
        for (int i = 0; i < px.Length; i++)
        {
            verts[i] = new(origin.X + px[i], origin.Y + py[i], origin.Z + pz[i], ps[i]);
            if (i > 0) length += Math.Sqrt(Sq(px[i] - px[i - 1]) + Sq(py[i] - py[i - 1]) + Sq(pz[i] - pz[i - 1]));
        }
        path = verts;
        Length = length;
        double maxSize = ps.Max();
        double area = section == CurveSection.Round ? Math.PI * Sq(radius * maxSize + 0.5) : (width * maxSize + 1) * (height + 1);
        EstimatedCells = (length + 1) * area;
        Bounds = MakeBounds();
        double ends = section == CurveSection.Round ? 2 * (radius * maxSize + 0.5) : width * maxSize + 1;
        UpperCells = Math.Min((length + 1 + ends) * area, Bounds.Count);
    }

    /// <summary>Makes a curve.</summary>
    /// <param name="points">One to <see cref="MaxPoints"/> points; one point is a ball (round) or a disc (flat).</param>
    /// <param name="section">The cross-section.</param>
    /// <param name="radius">The round radius in cells.</param>
    /// <param name="width">The flat width in cells.</param>
    /// <param name="height">The flat height in cells.</param>
    /// <param name="closed">Close the path into a loop (ignored with fewer than three different points).</param>
    /// <exception cref="ArgumentException">No points or too many.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A size or thickness out of range, or an unknown section.</exception>
    /// <exception cref="OverflowException">The curve reaches past the edge of the cell grid.</exception>
    public static Curve Create(IEnumerable<CurvePoint> points, CurveSection section = CurveSection.Round, double radius = DefaultRadius,
        double width = DefaultWidth, double height = DefaultHeight, bool closed = false)
    {
        ArgumentNullException.ThrowIfNull(points);
        var list = points.Take(MaxPoints + 1).ToArray();
        if (list.Length == 0) throw new ArgumentException("A curve needs at least one point.", nameof(points));
        if (list.Length > MaxPoints) throw new ArgumentException($"A curve holds at most {MaxPoints} points.", nameof(points));
        if (!Enum.IsDefined(section)) throw new ArgumentOutOfRangeException(nameof(section));
        Check(radius, MinRadius, MaxRadius, nameof(radius));
        Check(width, MinWidth, MaxWidth, nameof(width));
        Check(height, MinHeight, MaxHeight, nameof(height));
        foreach (var p in list)
            if (p.Size is < CurvePoint.MinSize or > CurvePoint.MaxSize) throw new ArgumentOutOfRangeException(nameof(points), "point size");
        return new Curve(list, closed, section, radius, width, height);
    }

    /// <summary>The same curve with some parts changed (null: kept).</summary>
    public Curve With(IEnumerable<CurvePoint>? points = null, CurveSection? section = null, double? radius = null, double? width = null,
        double? height = null, bool? closed = null) =>
        Create(points ?? this.points, section ?? Section, radius ?? Radius, width ?? Width, height ?? Height, closed ?? Closed);

    /// <summary>The curve moved by whole cells.</summary>
    public Curve Shift(CellPos delta) => With(points.Select(p => p with { Cell = p.Cell + delta }));

    /// <summary>The index of the point nearest <paramref name="cell"/> (the first of equals).</summary>
    public int Nearest(CellPos cell)
    {
        int best = 0;
        double bestD = double.MaxValue;
        for (int i = 0; i < points.Length; i++)
        {
            double d = Sq((double)points[i].Cell.X - cell.X) + Sq((double)points[i].Cell.Y - cell.Y) + Sq((double)points[i].Cell.Z - cell.Z);
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    /// <summary>A face pushed out (or pulled in) by <paramref name="cells"/>. A curve has no faces of its own, so this changes
    /// its thickness: a round curve's radius for any face; a flat curve's height for up (the top moves) and down (the bottom
    /// moves, so the path moves too), and its width for the sides (both edges move). Clamped to the allowed range.</summary>
    public Curve Resize(Face face, int cells, bool contract)
    {
        if (cells < 0) throw new ArgumentOutOfRangeException(nameof(cells));
        double d = contract ? -(double)cells : cells;
        if (Section == CurveSection.Round) return With(radius: Clamp(Radius + d, MinRadius, MaxRadius));
        return face switch
        {
            Face.Up => With(height: Clamp(Height + d, MinHeight, MaxHeight)),
            Face.Down => Lower(Clamp(Height + d, MinHeight, MaxHeight)),
            _ => With(width: Clamp(Width + 2 * d, MinWidth, MaxWidth)),
        };
    }

    /// <summary>Every side pushed out (positive) or pulled in by <paramref name="cells"/>: a round curve's radius, a flat
    /// curve's width (each edge) and height (top and bottom).</summary>
    public Curve GrowAllSides(int cells)
    {
        if (Section == CurveSection.Round) return With(radius: Clamp(Radius + cells, MinRadius, MaxRadius));
        return Lower(Clamp(Height + 2.0 * cells, MinHeight, MaxHeight), Clamp(Width + 2.0 * cells, MinWidth, MaxWidth));
    }

    // A flat curve with a new height (and width) whose bottom moved down by the height change (all of it for Down, half
    // of it, rounded toward zero, when every side grows); the path moves with the bottom.
    private Curve Lower(double height, double? width = null)
    {
        double change = height - Height;
        int down = (int)(width is null ? Math.Round(change) : Math.Truncate(change / 2));
        var moved = down == 0 ? points : points.Select(p => p with { Cell = p.Cell + new CellPos(0, -down, 0) }).ToArray();
        return Create(moved, Section, Radius, width ?? Width, height, Closed);
    }

    /// <summary>Whether the cell's centre is inside the curve.</summary>
    public bool Contains(CellPos p)
    {
        if (!Bounds.Contains(p)) return false;
        var g = GridOf();
        double x = (double)p.X - origin.X, y = (double)p.Y - origin.Y, z = (double)p.Z - origin.Z;
        int b = g.Bucket(p.X - Bounds.X, p.Y - Bounds.Y, p.Z - Bounds.Z);
        for (int i = g.Start[b], end = g.Start[b + 1]; i < end; i++)
            if (Inside(g.Items[i], x, y, z)) return true;
        return false;
    }

    /// <summary>The exact number of cells, counted row by row (cached).</summary>
    public long Count
    {
        get
        {
            long c = Interlocked.Read(ref count);
            if (c >= 0) return c;
            return CountCells(default, null);
        }
    }

    /// <summary><see cref="Count"/>, but <paramref name="cancel"/> stops it (a long, thick curve takes seconds).</summary>
    internal long CountCells(CancellationToken cancel, CountSteps? steps)
    {
        long c = Interlocked.Read(ref count);
        if (c >= 0) return c;
        c = CountRows(cancel, steps);
        Interlocked.Exchange(ref count, c);
        return c;
    }

    /// <summary>The horizontal footprint width of this curve in cells (its flat width, or twice its round radius).</summary>
    public double PathWidth => Section == CurveSection.Flat ? Width : Radius * 2;

    /// <summary>The XZ bounding box swept by this curve at <paramref name="widthOverride"/> (or <see cref="PathWidth"/>),
    /// keeping the curve's sampled Y span.</summary>
    public CellBox HorizontalBounds(double? widthOverride = null)
    {
        double w = EffectiveWidth(widthOverride);
        double x0 = double.MaxValue, y0 = double.MaxValue, z0 = double.MaxValue;
        double x1 = double.MinValue, y1 = double.MinValue, z1 = double.MinValue;
        for (int i = 0; i < px.Length; i++)
        {
            double hx = w * ps[i] / 2;
            x0 = Math.Min(x0, px[i] - hx); x1 = Math.Max(x1, px[i] + hx);
            y0 = Math.Min(y0, py[i]); y1 = Math.Max(y1, py[i]);
            z0 = Math.Min(z0, pz[i] - hx); z1 = Math.Max(z1, pz[i] + hx);
        }
        long lx0 = (long)Math.Ceiling(x0 - Eps) + origin.X, ly0 = (long)Math.Floor(y0 + Eps) + origin.Y, lz0 = (long)Math.Ceiling(z0 - Eps) + origin.Z;
        long lx1 = (long)Math.Floor(x1 + Eps) + origin.X, ly1 = (long)Math.Ceiling(y1 - Eps) + origin.Y, lz1 = (long)Math.Floor(z1 + Eps) + origin.Z;
        if (lx1 < lx0) lx1 = lx0;
        if (ly1 < ly0) ly1 = ly0;
        if (lz1 < lz0) lz1 = lz0;
        _ = checked((int)(lx1 + 1)); _ = checked((int)(ly1 + 1)); _ = checked((int)(lz1 + 1));
        return new CellBox(checked((int)lx0), checked((int)ly0), checked((int)lz0),
            checked((int)(lx1 - lx0 + 1)), checked((int)(ly1 - ly0 + 1)), checked((int)(lz1 - lz0 + 1)));
    }

    /// <summary>Tests whether column (<paramref name="x"/>, <paramref name="z"/>) lies inside the curve's horizontal
    /// ribbon (ignoring Y), outputting the curve's interpolated reference elevation <paramref name="curveY"/>.</summary>
    public bool TryHorizontalSample(int x, int z, out double curveY, double? widthOverride = null) =>
        BuildHorizontalMap(widthOverride).TrySample(x, z, out curveY);

    /// <summary>Builds a 2D XZ lookup index for fast column queries over this curve's horizontal footprint.</summary>
    internal HorizontalMap BuildHorizontalMap(double? widthOverride = null) => new(this, EffectiveWidth(widthOverride));

    private double EffectiveWidth(double? widthOverride)
    {
        if (widthOverride is not { } w) return PathWidth;
        Check(w, MinWidth, MaxWidth, nameof(widthOverride));
        return w;
    }

    private bool InsideHorizontal(int prim, double w, double x, double z, out double dist2, out double refY)
    {
        if (px.Length == 1) return JointHorizontal(0, -1, -1, w, x, z, out dist2, out refY);
        if (prim < Segments) return SegmentHorizontal(prim, w, x, z, out dist2, out refY);
        int j = JointSample(prim);
        int prev = Closed && j == 0 ? Segments - 1 : j - 1;
        return JointHorizontal(j, prev, j, w, x, z, out dist2, out refY);
    }

    private bool SegmentHorizontal(int k, double w, double x, double z, out double dist2, out double refY)
    {
        dist2 = 0; refY = 0;
        double ax = px[k], ay = py[k], az = pz[k], dx = px[k + 1] - ax, dy = py[k + 1] - ay, dz = pz[k + 1] - az;
        double h2 = dx * dx + dz * dz;
        if (h2 < 1e-12)
        {
            double hw = w * Math.Max(ps[k], ps[k + 1]) / 2;
            double d2 = Sq(x - ax) + Sq(z - az);
            if (d2 >= hw * hw - Eps) return false;
            dist2 = d2;
            refY = origin.Y + ay + dy * 0.5;
            return true;
        }
        double uh = ((x - ax) * dx + (z - az) * dz) / h2;
        if (uh < -Eps || uh > 1 + Eps) return false;
        uh = Clamp(uh, 0, 1);
        double l = Math.Sqrt(h2), sx = -dz / l, sz = dx / l;
        if (sx < -1e-12 || (Math.Abs(sx) <= 1e-12 && sz < 0)) { sx = -sx; sz = -sz; }
        double side = (x - ax) * sx + (z - az) * sz;
        double half = w * (ps[k] + (ps[k + 1] - ps[k]) * uh) / 2;
        if (side < -half - Eps || side >= half - Eps) return false;
        dist2 = side * side;
        refY = origin.Y + ay + uh * dy;
        return true;
    }

    private bool JointHorizontal(int j, int prev, int next, double w, double x, double z, out double dist2, out double refY)
    {
        dist2 = 0; refY = 0;
        double wx = x - px[j], wz = z - pz[j];
        double hw = w * ps[j] / 2;
        double d2 = wx * wx + wz * wz;
        if (d2 >= hw * hw - Eps) return false;
        if (prev >= 0)
        {
            double hux = px[prev + 1] - px[prev], huz = pz[prev + 1] - pz[prev];
            double hvx = px[next + 1] - px[next], hvz = pz[next + 1] - pz[next];
            if (hux * hux + huz * huz >= 1e-12 && hvx * hvx + hvz * hvz >= 1e-12 &&
                (wx * hux + wz * huz < -Eps || wx * hvx + wz * hvz > Eps))
                return false;
        }
        dist2 = d2;
        refY = origin.Y + py[j];
        return true;
    }

    internal sealed class HorizontalMap
    {
        private readonly Curve curve;
        private readonly double width;
        private readonly int size, nx, nz;
        private readonly int[] start, items;

        public CellBox Bounds { get; }

        public HorizontalMap(Curve curve, double width)
        {
            this.curve = curve;
            this.width = width;
            Bounds = curve.HorizontalBounds(width);
            double extent = width * curve.ps.Max();
            size = (int)Clamp(Math.Ceiling(extent), 4, 64);
            while (true)
            {
                nx = (int)(((long)Bounds.SizeX + size - 1) / size);
                nz = (int)(((long)Bounds.SizeZ + size - 1) / size);
                if ((long)nx * nz <= MaxBuckets || size >= 1 << 30) break;
                size *= 2;
            }
            int prims = curve.Primitives;
            var ranges = new (int X0, int Z0, int X1, int Z1)[prims];
            int buckets = nx * nz;
            var counts = new int[buckets + 1];
            double minLx = Bounds.X - curve.origin.X, minLz = Bounds.Z - curve.origin.Z;
            int BucketAxis(double local, double minLocal, int n) =>
                Math.Clamp((int)Math.Floor(Math.Floor(local - minLocal + Eps) / size), 0, n - 1);
            int passed = 0;
            for (int i = 0; i < prims; i++)
            {
                int a, b;
                if (curve.px.Length == 1 || i >= curve.Segments) a = b = curve.JointSample(i);
                else { a = i; b = i + 1; }
                double hx = width * Math.Max(curve.ps[a], curve.ps[b]) / 2;
                double x0 = Math.Min(curve.px[a], curve.px[b]) - hx, x1 = Math.Max(curve.px[a], curve.px[b]) + hx;
                double z0 = Math.Min(curve.pz[a], curve.pz[b]) - hx, z1 = Math.Max(curve.pz[a], curve.pz[b]) + hx;
                var r = ranges[i] = (BucketAxis(x0, minLx, nx), BucketAxis(z0, minLz, nz), BucketAxis(x1, minLx, nx), BucketAxis(z1, minLz, nz));
                Ops.ComputeCancel.Row(ref passed, 1 + (r.Z1 - r.Z0 + 1) * (r.X1 - r.X0 + 1));
                for (int bz = r.Z0; bz <= r.Z1; bz++)
                for (int bx = r.X0; bx <= r.X1; bx++)
                    counts[bz * nx + bx + 1]++;
            }
            for (int i = 0; i < buckets; i++)
            {
                if (i % LongWork.Cells == 0) Ops.ComputeCancel.Step();
                counts[i + 1] += counts[i];
            }
            items = new int[counts[buckets]];
            var fill = (int[])counts.Clone();
            for (int i = 0; i < prims; i++)
            {
                var r = ranges[i];
                Ops.ComputeCancel.Row(ref passed, 1 + (r.Z1 - r.Z0 + 1) * (r.X1 - r.X0 + 1));
                for (int bz = r.Z0; bz <= r.Z1; bz++)
                for (int bx = r.X0; bx <= r.X1; bx++)
                    items[fill[bz * nx + bx]++] = i;
            }
            start = counts;
        }

        public bool TrySample(int x, int z, out double curveY)
        {
            curveY = 0;
            int lx = x - Bounds.X, lz = z - Bounds.Z;
            if ((uint)lx >= (uint)Bounds.SizeX || (uint)lz >= (uint)Bounds.SizeZ) return false;
            int b = (lz / size) * nx + lx / size;
            int s = start[b], e = start[b + 1];
            if (s == e) return false;
            double ox = (double)x - curve.origin.X, oz = (double)z - curve.origin.Z;
            bool found = false;
            double bestD2 = double.MaxValue;
            double bestY = 0;
            for (int i = s; i < e; i++)
            {
                if (curve.InsideHorizontal(items[i], width, ox, oz, out double d2, out double ry) && (!found || d2 < bestD2))
                {
                    found = true;
                    bestD2 = d2;
                    bestY = ry;
                }
            }
            if (!found) return false;
            curveY = bestY;
            return true;
        }
    }

    /// <summary>The first x at or after <paramref name="x"/> (below <paramref name="endX"/>) whose bucket in row (y, z) has
    /// any segment: cells before it are outside. For fast walks over a long curve's mostly empty box.</summary>
    internal int NextCandidateX(int x, int y, int z, int endX)
    {
        if (!Bounds.Contains(new CellPos(Math.Max(x, Bounds.X), y, z))) return x;
        var g = GridOf();
        int lx = x - Bounds.X, ly = y - Bounds.Y, lz = z - Bounds.Z;
        if (lx < 0) return x;
        while (lx < Bounds.SizeX)
        {
            int b = g.Bucket(lx, ly, lz);
            if (g.Start[b] != g.Start[b + 1]) return Bounds.X + lx;
            lx = (lx / g.Size + 1) * g.Size;
        }
        return Math.Max(endX, Bounds.X + Bounds.SizeX);
    }

    // ---- sampling ----

    private static List<CurvePoint> Distinct(CurvePoint[] points, bool closed)
    {
        var d = new List<CurvePoint>(points.Length);
        foreach (var p in points)
        {
            if (d.Count > 0 && d[^1].Cell == p.Cell) d[^1] = p;
            else d.Add(p);
        }
        if (closed) while (d.Count > 1 && d[^1].Cell == d[0].Cell) d.RemoveAt(d.Count - 1);
        return d;
    }

    // Samples about every quarter of the thickness (between half a cell and four cells): fine enough that the straight
    // pieces follow the smooth path to well under a cell, coarse enough that a bucket holds few of them.
    private static double Step(CurveSection section, double radius, double width, List<CurvePoint> points)
    {
        double min = points.Min(p => p.Size) / 100.0;
        double thickness = section == CurveSection.Round ? 2 * radius * min : width * min;
        return Clamp(thickness / 4, 0.5, 4);
    }

    private (double[] X, double[] Y, double[] Z, double[] S) Sample(List<CurvePoint> d, bool closed, double step)
    {
        int n = d.Count;
        var local = d.Select(p => (X: (double)p.Cell.X - origin.X, Y: (double)p.Cell.Y - origin.Y, Z: (double)p.Cell.Z - origin.Z, S: p.Size / 100.0)).ToArray();
        if (n == 1) return ([local[0].X], [local[0].Y], [local[0].Z], [local[0].S]);
        int spans = closed ? n : n - 1;
        var per = new int[spans];
        long total = 0;
        for (int i = 0; i < spans; i++)
        {
            var a = local[i]; var b = local[(i + 1) % n];
            per[i] = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(Sq(b.X - a.X) + Sq(b.Y - a.Y) + Sq(b.Z - a.Z)) / step));
            total += per[i];
        }
        if (total > MaxSegments - spans)
        {
            double scale = (double)(MaxSegments - spans) / total;
            for (int i = 0; i < spans; i++) per[i] = Math.Max(1, (int)(per[i] * scale));
        }
        int count = per.Sum() + 1;
        double[] xs = new double[count], ys = new double[count], zs = new double[count], ss = new double[count];
        int k = 0;
        (double X, double Y, double Z) At(int i)
        {
            if (closed) { var c = local[((i % n) + n) % n]; return (c.X, c.Y, c.Z); }
            if (i < 0) return (2 * local[0].X - local[1].X, 2 * local[0].Y - local[1].Y, 2 * local[0].Z - local[1].Z);
            if (i >= n) return (2 * local[n - 1].X - local[n - 2].X, 2 * local[n - 1].Y - local[n - 2].Y, 2 * local[n - 1].Z - local[n - 2].Z);
            return (local[i].X, local[i].Y, local[i].Z);
        }
        for (int i = 0; i < spans; i++)
        {
            var p0 = At(i - 1); var p1 = At(i); var p2 = At(i + 1); var p3 = At(i + 2);
            double s1 = local[i].S, s2 = local[(i + 1) % n].S;
            double t0 = 0, t1 = t0 + Knot(p0, p1), t2 = t1 + Knot(p1, p2), t3 = t2 + Knot(p2, p3);
            xs[k] = p1.X; ys[k] = p1.Y; zs[k] = p1.Z; ss[k] = s1; k++;
            for (int j = 1; j < per[i]; j++)
            {
                double f = (double)j / per[i], t = t1 + (t2 - t1) * f;
                xs[k] = Catmull(p0.X, p1.X, p2.X, p3.X, t0, t1, t2, t3, t);
                ys[k] = Catmull(p0.Y, p1.Y, p2.Y, p3.Y, t0, t1, t2, t3, t);
                zs[k] = Catmull(p0.Z, p1.Z, p2.Z, p3.Z, t0, t1, t2, t3, t);
                ss[k] = s1 + (s2 - s1) * f;
                k++;
            }
        }
        var last = closed ? local[0] : local[n - 1];
        xs[k] = last.X; ys[k] = last.Y; zs[k] = last.Z; ss[k] = last.S;
        return (xs, ys, zs, ss);
    }

    // Centripetal parameterisation: knot spacing is the square root of the distance.
    private static double Knot((double X, double Y, double Z) a, (double X, double Y, double Z) b) =>
        Math.Max(1e-6, Math.Pow(Sq(b.X - a.X) + Sq(b.Y - a.Y) + Sq(b.Z - a.Z), 0.25));

    // Barry and Goldman's pyramid form of the Catmull-Rom segment between p1 (at t1) and p2 (at t2).
    private static double Catmull(double p0, double p1, double p2, double p3, double t0, double t1, double t2, double t3, double t)
    {
        double a1 = ((t1 - t) * p0 + (t - t0) * p1) / (t1 - t0);
        double a2 = ((t2 - t) * p1 + (t - t1) * p2) / (t2 - t1);
        double a3 = ((t3 - t) * p2 + (t - t2) * p3) / (t3 - t2);
        double b1 = ((t2 - t) * a1 + (t - t0) * a2) / (t2 - t0);
        double b2 = ((t3 - t) * a2 + (t - t1) * a3) / (t3 - t1);
        return ((t2 - t) * b1 + (t - t1) * b2) / (t2 - t1);
    }

    // ---- membership ----

    // Primitive i < segments: the segment from sample i to i + 1. Primitive >= segments: a bend's wedge at sample
    // (i - segments) (closed: every sample; open: the inner ones). A single point is one wedge without neighbours (a ball or
    // a disc).
    private int Segments => px.Length - 1;

    private int Primitives => px.Length == 1 ? 1 : Segments + (Closed ? Segments : Math.Max(0, Segments - 1));

    private int JointSample(int prim) => px.Length == 1 ? 0 : Closed ? prim - Segments : prim - Segments + 1;

    private bool Inside(int prim, double x, double y, double z)
    {
        if (px.Length == 1) return Joint(0, -1, -1, x, y, z);
        if (prim < Segments) return Segment(prim, x, y, z);
        int j = JointSample(prim);
        int prev = Closed && j == 0 ? Segments - 1 : j - 1;
        return Joint(j, prev, j, x, y, z);
    }

    private bool Segment(int k, double x, double y, double z)
    {
        double ax = px[k], ay = py[k], az = pz[k], dx = px[k + 1] - ax, dy = py[k + 1] - ay, dz = pz[k + 1] - az;
        if (Section == CurveSection.Round)
        {
            double len2 = dx * dx + dy * dy + dz * dz;
            if (len2 < 1e-18) return false;
            double u = ((x - ax) * dx + (y - ay) * dy + (z - az) * dz) / len2;
            if (u < -Eps || u > 1 + Eps) return false;
            u = Clamp(u, 0, 1);
            double r = Radius * (ps[k] + (ps[k + 1] - ps[k]) * u);
            return Sq(x - ax - u * dx) + Sq(y - ay - u * dy) + Sq(z - az - u * dz) <= r * r + Eps;
        }
        double h2 = dx * dx + dz * dz;
        if (h2 < 1e-12)
        {
            // A vertical piece: a flat curve going straight up is a column as wide as the curve.
            double hw = Width * Math.Max(ps[k], ps[k + 1]) / 2;
            double lo = Math.Min(ay, ay + dy) - 0.5, hi = Math.Max(ay, ay + dy) + Height - 0.5;
            return Sq(x - ax) + Sq(z - az) < hw * hw - Eps && y >= lo - Eps && y < hi - Eps;
        }
        double uh = ((x - ax) * dx + (z - az) * dz) / h2;
        if (uh < -Eps || uh > 1 + Eps) return false;
        uh = Clamp(uh, 0, 1);
        double v = y - (ay + uh * dy);
        if (v < -0.5 - Eps || v >= Height - 0.5 - Eps) return false;
        // The level side direction, always pointing the same way in the world, so an even width covers the same cells
        // whichever way the curve runs.
        double l = Math.Sqrt(h2), sx = -dz / l, sz = dx / l;
        if (sx < -1e-12 || (Math.Abs(sx) <= 1e-12 && sz < 0)) { sx = -sx; sz = -sz; }
        double side = (x - ax) * sx + (z - az) * sz;
        double half = Width * (ps[k] + (ps[k + 1] - ps[k]) * uh) / 2;
        return side >= -half - Eps && side < half - Eps;
    }

    // The wedge a bend opens at sample j between the segment ending there (prev) and the one starting there (next); without
    // neighbours (a single point, or a vertical neighbour on a flat curve) the whole ball or disc.
    private bool Joint(int j, int prev, int next, double x, double y, double z)
    {
        double wx = x - px[j], wy = y - py[j], wz = z - pz[j];
        if (Section == CurveSection.Round)
        {
            double r = Radius * ps[j];
            if (wx * wx + wy * wy + wz * wz > r * r + Eps) return false;
            if (prev < 0) return true;
            double ux = px[prev + 1] - px[prev], uy = py[prev + 1] - py[prev], uz = pz[prev + 1] - pz[prev];
            double vx = px[next + 1] - px[next], vy = py[next + 1] - py[next], vz = pz[next + 1] - pz[next];
            return wx * ux + wy * uy + wz * uz >= -Eps && wx * vx + wy * vy + wz * vz <= Eps;
        }
        if (wy < -0.5 - Eps || wy >= Height - 0.5 - Eps) return false;
        double hw = Width * ps[j] / 2;
        if (wx * wx + wz * wz >= hw * hw - Eps) return false;
        if (prev < 0) return true;
        double hux = px[prev + 1] - px[prev], huz = pz[prev + 1] - pz[prev], hvx = px[next + 1] - px[next], hvz = pz[next + 1] - pz[next];
        if (hux * hux + huz * huz < 1e-12 || hvx * hvx + hvz * hvz < 1e-12) return true;
        return wx * hux + wz * huz >= -Eps && wx * hvx + wz * hvz <= Eps;
    }

    // A primitive's box in local units.
    private (double X0, double Y0, double Z0, double X1, double Y1, double Z1) Box(int prim)
    {
        int a, b;
        if (px.Length == 1 || prim >= Segments) a = b = JointSample(prim);
        else { a = prim; b = prim + 1; }
        double s = Math.Max(ps[a], ps[b]);
        double hx, y0, y1;
        if (Section == CurveSection.Round) { hx = Radius * s; y0 = Math.Min(py[a], py[b]) - hx; y1 = Math.Max(py[a], py[b]) + hx; }
        else { hx = Width * s / 2; y0 = Math.Min(py[a], py[b]) - 0.5; y1 = Math.Max(py[a], py[b]) + Height - 0.5; }
        return (Math.Min(px[a], px[b]) - hx, y0, Math.Min(pz[a], pz[b]) - hx, Math.Max(px[a], px[b]) + hx, y1, Math.Max(pz[a], pz[b]) + hx);
    }

    private CellBox MakeBounds()
    {
        double x0 = double.MaxValue, y0 = double.MaxValue, z0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue, z1 = double.MinValue;
        for (int i = 0; i < Primitives; i++)
        {
            var b = Box(i);
            x0 = Math.Min(x0, b.X0); y0 = Math.Min(y0, b.Y0); z0 = Math.Min(z0, b.Z0);
            x1 = Math.Max(x1, b.X1); y1 = Math.Max(y1, b.Y1); z1 = Math.Max(z1, b.Z1);
        }
        long lx0 = (long)Math.Ceiling(x0 - Eps) + origin.X, ly0 = (long)Math.Ceiling(y0 - Eps) + origin.Y, lz0 = (long)Math.Ceiling(z0 - Eps) + origin.Z;
        long lx1 = (long)Math.Floor(x1 + Eps) + origin.X, ly1 = (long)Math.Floor(y1 + Eps) + origin.Y, lz1 = (long)Math.Floor(z1 + Eps) + origin.Z;
        // The exclusive end must fit too (CellBox's own check would say ArgumentOutOfRange).
        _ = checked((int)(lx1 + 1)); _ = checked((int)(ly1 + 1)); _ = checked((int)(lz1 + 1));
        boundsMin[0] = lx0 - origin.X; boundsMin[1] = ly0 - origin.Y; boundsMin[2] = lz0 - origin.Z;
        return new CellBox(checked((int)lx0), checked((int)ly0), checked((int)lz0), checked((int)(lx1 - lx0 + 1)), checked((int)(ly1 - ly0 + 1)),
            checked((int)(lz1 - lz0 + 1)));
    }

    private Grid GridOf() => LazyInitializer.EnsureInitialized(ref grid, BuildGrid);

    private Grid BuildGrid()
    {
        double maxS = ps.Max();
        double extent = Section == CurveSection.Round ? 2 * Radius * maxS : Math.Max(Width * maxS, Height);
        int size = (int)Clamp(Math.Ceiling(extent), 4, 64);
        int nx, ny, nz;
        while (true)
        {
            // s8-1218: in longs, since a curve may now span the whole cell grid.
            nx = (int)(((long)Bounds.SizeX + size - 1) / size); ny = (int)(((long)Bounds.SizeY + size - 1) / size); nz = (int)(((long)Bounds.SizeZ + size - 1) / size);
            if ((long)nx * ny * nz <= MaxBuckets || size >= 1 << 30) break;
            size *= 2;
        }
        var g = new Grid(size, nx, ny, nz);
        int prims = Primitives;
        var ranges = new (int X0, int Y0, int Z0, int X1, int Y1, int Z1)[prims];
        var counts = new int[g.Buckets + 1];
        for (int i = 0; i < prims; i++)
        {
            LongWork.Step(); // a thick one lies in hundreds of buckets
            var b = Box(i);
            var r = ranges[i] = (Cell(b.X0, 0, nx, size), Cell(b.Y0, 1, ny, size), Cell(b.Z0, 2, nz, size),
                Cell(b.X1, 0, nx, size), Cell(b.Y1, 1, ny, size), Cell(b.Z1, 2, nz, size));
            for (int bz = r.Z0; bz <= r.Z1; bz++)
            for (int by = r.Y0; by <= r.Y1; by++)
            for (int bx = r.X0; bx <= r.X1; bx++)
                counts[(bz * ny + by) * nx + bx + 1]++;
        }
        for (int i = 0; i < g.Buckets; i++)
        {
            if (i % LongWork.Cells == 0) LongWork.Step();
            counts[i + 1] += counts[i];
        }
        var items = new int[counts[g.Buckets]];
        var fill = (int[])counts.Clone();
        for (int i = 0; i < prims; i++)
        {
            LongWork.Step();
            var r = ranges[i];
            for (int bz = r.Z0; bz <= r.Z1; bz++)
            for (int by = r.Y0; by <= r.Y1; by++)
            for (int bx = r.X0; bx <= r.X1; bx++)
                items[fill[(bz * ny + by) * nx + bx]++] = i;
        }
        g.Start = counts;
        g.Items = items;
        return g;
    }

    // The bucket holding a local coordinate on one axis, clamped to the grid.
    private int Cell(double local, int axis, int n, int size) =>
        Math.Clamp((int)Math.Floor((Math.Floor(local - boundsMin[axis] + Eps)) / size), 0, n - 1);

    // Row by row: a piece is only asked about the cells between its two ends (RowSpan), and only those no other piece has. Along a
    // thick curve each bucket holds a hundred pieces, and a cell lies between the ends of one or two.
    private long CountRows(CancellationToken cancel, CountSteps? steps)
    {
        var g = GridOf();
        long total = 0;
        var taken = new bool[Math.Min(g.Size, Bounds.SizeX)];
        for (int bz = 0; bz < g.NZ; bz++)
        for (int by = 0; by < g.NY; by++)
        for (int bx = 0; bx < g.NX; bx++)
        {
            int b = (bz * g.NY + by) * g.NX + bx;
            if (b % LongWork.Cells == 0) LongWork.Step(cancel); // most of a long curve's box is empty
            var pieces = g.Items.AsSpan(g.Start[b], g.Start[b + 1] - g.Start[b]);
            if (pieces.IsEmpty) continue;
            int x0 = bx * g.Size, y0 = by * g.Size, z0 = bz * g.Size;
            int y1 = Math.Min(y0 + g.Size, Bounds.SizeY), z1 = Math.Min(z0 + g.Size, Bounds.SizeZ);
            var row = taken.AsSpan(0, Math.Min(g.Size, Bounds.SizeX - x0));
            for (int z = z0; z < z1; z++)
            {
                long tests = 0;
                for (int y = y0; y < y1; y++)
                {
                    double lx = boundsMin[0] + x0, ly = boundsMin[1] + y, lz = boundsMin[2] + z;
                    int found = 0;
                    row.Clear();
                    foreach (int piece in pieces)
                    {
                        var (from, to) = RowSpan(piece, lx, lx + row.Length - 1, ly, lz);
                        for (int x = (int)(from - lx), end = (int)(to - lx); x <= end; x++)
                        {
                            if (row[x]) continue;
                            tests++;
                            if (!Inside(piece, lx + x, ly, lz)) continue;
                            row[x] = true;
                            found++;
                        }
                        if (found == row.Length) break;
                    }
                    total += found;
                    LongWork.Step(cancel);
                }
                steps?.Add(y1 - y0, tests);
            }
        }
        return total;
    }

    // The cells of a row from x0 to x1 a piece can reach: those between the two planes at its ends (a bend: the planes of the pieces
    // it joins), and a cell more on either side. Never too few; Inside decides. Empty: to < from.
    private (double From, double To) RowSpan(int prim, double x0, double x1, double y, double z)
    {
        if (px.Length == 1) return (x0, x1);
        bool flat = Section == CurveSection.Flat;
        if (prim < Segments)
        {
            double dx = px[prim + 1] - px[prim], dy = flat ? 0 : py[prim + 1] - py[prim], dz = pz[prim + 1] - pz[prim];
            double length2 = dx * dx + dy * dy + dz * dz;
            // A flat curve's upright piece has no planes (Segment).
            return flat && length2 < 1e-12 ? (x0, x1) : Between(prim, dx, dy, dz, 0, length2, (x0, x1));
        }
        int j = JointSample(prim), prev = Closed && j == 0 ? Segments - 1 : j - 1;
        double ux = px[prev + 1] - px[prev], uy = flat ? 0 : py[prev + 1] - py[prev], uz = pz[prev + 1] - pz[prev];
        double vx = px[j + 1] - px[j], vy = flat ? 0 : py[j + 1] - py[j], vz = pz[j + 1] - pz[j];
        if (flat && (ux * ux + uz * uz < 1e-12 || vx * vx + vz * vz < 1e-12)) return (x0, x1);
        return Between(j, vx, vy, vz, double.NegativeInfinity, 0, Between(j, ux, uy, uz, 0, double.PositiveInfinity, (x0, x1)));

        // Where min <= (point - sample) . (dx, dy, dz) <= max along the row.
        (double From, double To) Between(int sample, double dx, double dy, double dz, double min, double max, (double From, double To) span)
        {
            double at = px[sample], rest = (y - py[sample]) * dy + (z - pz[sample]) * dz, give = Eps * (1 + dx * dx + dy * dy + dz * dz);
            (min, max) = (min - give, max + give); // what Segment and Joint allow
            if (Math.Abs(dx) < 1e-6)
            {
                // The row runs along the planes: all of it is between them, or none.
                double room = 1e-6 * (1 + Math.Max(Math.Abs(x0 - at), Math.Abs(x1 - at)));
                return rest < min - room || rest > max + room ? (x0, x0 - 1) : span;
            }
            double a = at + (min - rest) / dx, b = at + (max - rest) / dx;
            if (a > b) (a, b) = (b, a);
            return (Math.Max(span.From, Math.Floor(a) - 1), Math.Min(span.To, Math.Ceiling(b) + 1));
        }
    }

    private sealed class Grid(int size, int nx, int ny, int nz)
    {
        public readonly int Size = size, NX = nx, NY = ny, NZ = nz;
        public int Buckets => NX * NY * NZ;
        public int[] Start = [];
        public int[] Items = [];
        public int Bucket(int lx, int ly, int lz) => (lz / Size * NY + ly / Size) * NX + lx / Size;
    }

    private static void Check(double value, double min, double max, string name)
    {
        if (!double.IsFinite(value) || value < min || value > max) throw new ArgumentOutOfRangeException(name, value, $"{name} must be {min} to {max} cells.");
    }

    private static double Clamp(double v, double min, double max) => Math.Min(max, Math.Max(min, v));

    private static double Sq(double v) => v * v;
}
