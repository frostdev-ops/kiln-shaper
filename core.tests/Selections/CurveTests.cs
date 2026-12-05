using System.Diagnostics;
using KilnShaper.Core;
using KilnShaper.Core.Clipboard;
using KilnShaper.Core.Selections;
using Xunit;

namespace KilnShaper.Core.Tests.Selections;

/// <summary>s7-curve: the Curve selection (centripetal Catmull-Rom through the player's points, swept with a round or flat
/// cross-section) and the free-curve thinning.</summary>
public class CurveTests
{
    private static CurvePoint P(int x, int y, int z, int size = CurvePoint.FullSize) => new(new CellPos(x, y, z), size);

    private static HashSet<CellPos> CellsOf(Selection s) => s.Cells().ToHashSet();

    private static HashSet<CellPos> CellsOf(Curve c) => CellsOf(Selection.Curve(c));

    // ---- the curve passes through every point ----

    [Fact]
    public void The_curve_passes_through_every_point_and_contains_its_cells()
    {
        var points = new[] { P(0, 0, 0), P(10, 3, 4), P(18, 0, -6), P(25, 6, 2), P(31, 2, 12) };
        foreach (bool closed in new[] { false, true })
        foreach (var section in new[] { CurveSection.Round, CurveSection.Flat })
        {
            var c = Curve.Create(points, section, radius: 1, width: 3, height: 1, closed: closed);
            foreach (var p in points)
            {
                Assert.Contains(c.Path, v => v.X == p.Cell.X && v.Y == p.Cell.Y && v.Z == p.Cell.Z);
                Assert.True(c.Contains(p.Cell), $"{section} closed={closed} misses {p.Cell}");
            }
        }
    }

    [Fact]
    public void Two_points_make_a_straight_line_and_one_point_a_ball()
    {
        var line = Curve.Create([P(0, 0, 0), P(20, 0, 0)], CurveSection.Round, radius: 0.5);
        Assert.All(line.Path, v => { Assert.Equal(0, v.Y, 9); Assert.Equal(0, v.Z, 9); });
        Assert.Equal(Enumerable.Range(0, 21).Select(x => new CellPos(x, 0, 0)).ToHashSet(), CellsOf(line));

        var ball = Curve.Create([P(5, 5, 5)], CurveSection.Round, radius: 2);
        Assert.Equal(CellsOf(Selection.Sphere(new CellPos(5, 5, 5), 2)), CellsOf(ball));
    }

    [Fact]
    public void Centripetal_spline_does_not_overshoot_or_loop_on_uneven_spacing()
    {
        // Uniform Catmull-Rom loops and overshoots on a short span next to long ones; centripetal does not.
        var c = Curve.Create([P(0, 0, 0), P(40, 0, 0), P(41, 0, 1), P(41, 0, 40)], CurveSection.Round, radius: 0.5);
        Assert.All(c.Path, v =>
        {
            Assert.InRange(v.X, -0.5, 42);
            Assert.InRange(v.Z, -1, 40.5);
        });
    }

    // ---- closed loops are seamless ----

    [Fact]
    public void A_closed_loop_is_seamless()
    {
        var square = new[] { P(10, 0, 0), P(0, 0, 10), P(-10, 0, 0), P(0, 0, -10) };
        var loop = Curve.Create(square, CurveSection.Round, radius: 1.5, closed: true);
        Assert.True(loop.Closed);
        Assert.Equal(loop.Path[0], loop.Path[^1]);
        var cells = CellsOf(loop);
        // Starting at another point draws the same loop: no seam where it starts and ends.
        for (int k = 1; k < square.Length; k++)
            Assert.Equal(cells, CellsOf(Curve.Create(square.Skip(k).Concat(square.Take(k)), CurveSection.Round, radius: 1.5, closed: true)));
        // Four-fold symmetric points give a four-fold symmetric loop, the seam included.
        Assert.All(cells, p => Assert.Contains(new CellPos(-p.Z, p.Y, p.X), cells));
        // The open curve through the same points is smaller (it has no fourth side).
        Assert.True(CellsOf(Curve.Create(square, CurveSection.Round, radius: 1.5)).Count < cells.Count);
        // The tangent turns as little at the seam as anywhere else.
        double Turn(int i)
        {
            var path = loop.Path; int n = path.Count - 1;
            var a = path[(i - 1 + n) % n]; var b = path[i % n]; var c = path[(i + 1) % n];
            double ux = b.X - a.X, uz = b.Z - a.Z, vx = c.X - b.X, vz = c.Z - b.Z;
            return Math.Acos(Math.Clamp((ux * vx + uz * vz) / Math.Sqrt((ux * ux + uz * uz) * (vx * vx + vz * vz)), -1, 1));
        }
        double max = Enumerable.Range(1, loop.Path.Count - 3).Max(Turn);
        Assert.True(Turn(0) <= max + 1e-6, $"seam turn {Turn(0)} > {max}");
    }

    [Fact]
    public void Closing_needs_three_points()
    {
        Assert.False(Curve.Create([P(0, 0, 0), P(5, 0, 0)], closed: true).Closed);
        Assert.True(Curve.Create([P(0, 0, 0), P(5, 0, 0), P(5, 0, 5)], closed: true).Closed);
    }

    // ---- flat roads stay level ----

    [Fact]
    public void A_flat_road_on_level_points_stays_in_one_layer()
    {
        var road = Curve.Create([P(0, 7, 0), P(12, 7, 9), P(20, 7, -4), P(34, 7, 6)], CurveSection.Flat, width: 5, height: 1);
        var cells = CellsOf(road);
        Assert.NotEmpty(cells);
        Assert.All(cells, p => Assert.Equal(7, p.Y));
        // Taller: every column of the road is the same height, standing on the points.
        var wall = Curve.Create([P(0, 7, 0), P(12, 7, 9), P(20, 7, -4)], CurveSection.Flat, width: 2, height: 4);
        foreach (var column in CellsOf(wall).GroupBy(p => (p.X, p.Z)))
            Assert.Equal(new[] { 7, 8, 9, 10 }, column.Select(p => p.Y).Order().ToArray());
    }

    [Fact]
    public void A_flat_road_on_a_slope_keeps_its_width_level()
    {
        // A straight ramp along x: across the road (z) every cell of one x is at the same height: no banking.
        var ramp = Curve.Create([P(0, 0, 0), P(40, 10, 0)], CurveSection.Flat, width: 5, height: 1);
        var cells = CellsOf(ramp);
        Assert.Equal(new[] { -2, -1, 0, 1, 2 }, cells.Select(p => p.Z).Distinct().Order().ToArray());
        foreach (var slice in cells.GroupBy(p => p.X))
        {
            var heights = slice.GroupBy(p => p.Z).Select(g => string.Join(",", g.Select(p => p.Y).Order())).Distinct().ToArray();
            Assert.Single(heights);
        }
        // A curved ramp: the two edges of the road at the same distance along it are at the same height.
        var bend = Curve.Create([P(0, 0, 0), P(20, 5, 0), P(20, 10, 20)], CurveSection.Flat, width: 3, height: 1);
        Assert.All(bend.Path, v => Assert.InRange(v.Y, -0.01, 10.01));
        Assert.All(CellsOf(bend), p => Assert.InRange(p.Y, 0, 10));
    }

    [Fact]
    public void Sharp_bends_leave_no_holes()
    {
        // Outer corners of a bend are filled (the wedge between two segments), so no cell is boxed in by road on four sides.
        foreach (var points in new[] { new[] { P(0, 0, 0), P(20, 0, 0), P(20, 0, 20) }, new[] { P(0, 0, 0), P(15, 0, 2), P(0, 0, 4), P(15, 0, 9) } })
        foreach (int width in new[] { 1, 2, 5, 8 })
        {
            var road = CellsOf(Curve.Create(points, CurveSection.Flat, width: width, height: 1));
            int x0 = road.Min(p => p.X), x1 = road.Max(p => p.X), z0 = road.Min(p => p.Z), z1 = road.Max(p => p.Z);
            for (int x = x0; x <= x1; x++)
            for (int z = z0; z <= z1; z++)
            {
                var c = new CellPos(x, 0, z);
                bool boxedIn = road.Contains(c with { X = x - 1 }) && road.Contains(c with { X = x + 1 }) &&
                               road.Contains(c with { Z = z - 1 }) && road.Contains(c with { Z = z + 1 });
                Assert.False(boxedIn && !road.Contains(c), $"hole at {c}, width {width}");
            }
        }
    }

    [Fact]
    public void Flat_road_cell_counts_are_exact_on_the_axes()
    {
        Assert.Equal(20 * 4 * 2, Curve.Create([P(0, 0, 0), P(19, 0, 0)], CurveSection.Flat, width: 4, height: 2).Count);
        Assert.Equal(20 * 5 * 1, Curve.Create([P(3, 1, 0), P(3, 1, 19)], CurveSection.Flat, width: 5, height: 1).Count);
        Assert.Equal(20 * 1 * 3, Curve.Create([P(0, 0, 0), P(0, 0, -19)], CurveSection.Flat, width: 1, height: 3).Count);
    }

    // ---- round tubes ----

    [Fact]
    public void A_straight_tube_is_a_cylinder()
    {
        var tube = Curve.Create([P(0, 0, 0), P(0, 9, 0)], CurveSection.Round, radius: 2);
        Assert.Equal(CellsOf(Selection.Cylinder(new CellBox(-2, 0, -2, 5, 10, 5))), CellsOf(tube));
        // Along x, and on a diagonal: about pi r^2 per cell of length.
        var along = Curve.Create([P(0, 0, 0), P(39, 0, 0)], CurveSection.Round, radius: 3);
        Assert.InRange(along.Count, 40 * Math.PI * 9 * 0.9, 40 * Math.PI * 9 * 1.1);
        var diagonal = Curve.Create([P(0, 0, 0), P(30, 30, 30)], CurveSection.Round, radius: 3);
        double length = Math.Sqrt(3) * 30;
        Assert.InRange(diagonal.Count, length * Math.PI * 9 * 0.85, length * Math.PI * 9 * 1.15);
    }

    [Fact]
    public void Count_matches_the_cells_and_contains()
    {
        var c = Curve.Create([P(0, 0, 0), P(8, 4, 3), P(14, 0, 11), P(3, 2, 15)], CurveSection.Round, radius: 2.5, closed: true);
        var s = Selection.Curve(c);
        Assert.Equal(SelectionKind.Curve, s.Kind);
        Assert.Same(c, s.CurveShape);
        Assert.Equal(c.Bounds, s.Bounds);
        var listed = s.Cells().ToArray();
        Assert.Equal(listed.Length, s.Count);
        Assert.Equal(listed.Length, listed.Distinct().Count());
        long scanned = 0;
        for (int z = c.Bounds.Z - 1; z <= c.Bounds.End.Z; z++)
        for (int y = c.Bounds.Y - 1; y <= c.Bounds.End.Y; y++)
        for (int x = c.Bounds.X - 1; x <= c.Bounds.End.X; x++)
            if (s.Contains(new CellPos(x, y, z))) scanned++;
        Assert.Equal(listed.Length, scanned);
        var clip = new CellBox(c.Bounds.X, c.Bounds.Y, c.Bounds.Z, 6, 6, 6);
        Assert.Equal(listed.Where(clip.Contains).ToArray(), s.Cells(clip).ToArray());
    }

    [Fact]
    public void Taper_makes_the_tube_thicker_at_its_point()
    {
        var even = Curve.Create([P(0, 0, 0), P(20, 0, 0), P(40, 0, 0)], CurveSection.Round, radius: 2);
        var fat = Curve.Create([P(0, 0, 0), P(20, 0, 0, size: 200), P(40, 0, 0)], CurveSection.Round, radius: 2);
        Assert.True(fat.Count > even.Count);
        Assert.True(fat.Contains(new CellPos(20, 4, 0)));
        Assert.False(even.Contains(new CellPos(20, 4, 0)));
        Assert.False(fat.Contains(new CellPos(0, 4, 0)));
        // A flat road's taper changes its width only.
        var road = Curve.Create([P(0, 0, 0), P(20, 0, 0, size: 300)], CurveSection.Flat, width: 2, height: 1);
        Assert.All(CellsOf(road), p => Assert.Equal(0, p.Y));
        Assert.True(road.Contains(new CellPos(20, 0, 2)));
        Assert.False(road.Contains(new CellPos(0, 0, 2)));
    }

    // ---- editing ----

    [Fact]
    public void Shift_moves_every_cell()
    {
        var c = Curve.Create([P(0, 0, 0), P(8, 2, 5), P(-3, 1, 9)], CurveSection.Flat, width: 3, height: 2);
        var moved = Selection.Curve(c).Shift(new CellPos(5, -2, 7));
        Assert.Equal(CellsOf(c).Select(p => new CellPos(p.X + 5, p.Y - 2, p.Z + 7)).ToHashSet(), CellsOf(moved));
        Assert.Equal(new CellPos(5, -2, 7), moved.CurveShape!.Points[0].Cell);
    }

    [Fact]
    public void Growing_a_curve_changes_its_thickness()
    {
        var tube = Curve.Create([P(0, 0, 0), P(10, 0, 0)], CurveSection.Round, radius: 2);
        Assert.Equal(3, Selection.Curve(tube).Expand(Face.Up, 1).CurveShape!.Radius);
        Assert.Equal(1, Selection.Curve(tube).Contract(Face.East, 1).CurveShape!.Radius);
        Assert.Equal(Curve.MinRadius, Selection.Curve(tube).Contract(Face.East, 50).CurveShape!.Radius);
        Assert.Equal(4, tube.GrowAllSides(2).Radius);

        var road = Curve.Create([P(0, 5, 0), P(10, 5, 0)], CurveSection.Flat, width: 4, height: 1);
        var taller = Selection.Curve(road).Expand(Face.Up, 2).CurveShape!;
        Assert.Equal((4d, 3d, 5), (taller.Width, taller.Height, taller.Points[0].Cell.Y));
        var deeper = Selection.Curve(road).Expand(Face.Down, 2).CurveShape!;
        Assert.Equal((4d, 3d, 3), (deeper.Width, deeper.Height, deeper.Points[0].Cell.Y));
        var wider = Selection.Curve(road).Expand(Face.West, 1).CurveShape!;
        Assert.Equal((6d, 1d), (wider.Width, wider.Height));
        var all = road.GrowAllSides(1);
        Assert.Equal((6d, 3d, 4), (all.Width, all.Height, all.Points[0].Cell.Y));
        var thin = Selection.Curve(road).Contract(Face.Down, 5).CurveShape!;
        Assert.Equal((1d, 5), (thin.Height, thin.Points[0].Cell.Y));
    }

    [Fact]
    public void The_nearest_point_is_found()
    {
        var c = Curve.Create([P(0, 0, 0), P(10, 0, 0), P(20, 0, 0)]);
        Assert.Equal(1, c.Nearest(new CellPos(11, 2, 0)));
        Assert.Equal(2, c.Nearest(new CellPos(40, 0, 0)));
    }

    // ---- limits ----

    [Fact]
    public void Limits_are_checked()
    {
        Assert.Throws<ArgumentException>(() => Curve.Create([]));
        Assert.Throws<ArgumentException>(() => Curve.Create(Enumerable.Range(0, Curve.MaxPoints + 1).Select(i => P(i * 2, 0, 0))));
        Assert.Equal(Curve.MaxPoints, Curve.Create(Enumerable.Range(0, Curve.MaxPoints).Select(i => P(i * 2, 0, i % 3))).Points.Count);
        Assert.Throws<ArgumentOutOfRangeException>(() => Curve.Create([P(0, 0, 0)], radius: 0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Curve.Create([P(0, 0, 0)], radius: double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => Curve.Create([P(0, 0, 0)], CurveSection.Flat, width: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Curve.Create([P(0, 0, 0)], CurveSection.Flat, height: Curve.MaxHeight + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Curve.Create([P(0, 0, 0, size: 5)]));
        Assert.Throws<ArgumentOutOfRangeException>(() => Curve.Create([P(0, 0, 0)], (CurveSection)9));
        // s8-1218 (owner: no size limit): far too big for the old cap, made without counting.
        Assert.True(Curve.Create([P(0, 0, 0), P(20_000, 0, 0)], CurveSection.Round, radius: 60).EstimatedCells > 1L << 24);
        Assert.Throws<OverflowException>(() => Curve.Create([P(int.MaxValue - 1, 0, 0), P(int.MaxValue - 2, 0, 0)], CurveSection.Round, radius: 4));
    }

    [Fact]
    public void A_long_curve_counts_and_lists_fast()
    {
        // A wide spiral ramp a few hundred metres long: its box is far bigger than its cells.
        var spiral = Enumerable.Range(0, 64).Select(i => P((int)(Math.Cos(i * 0.4) * (60 + i * 3)), i * 2, (int)(Math.Sin(i * 0.4) * (60 + i * 3)))).ToArray();
        var road = Curve.Create(spiral, CurveSection.Flat, width: 8, height: 2);
        var watch = Stopwatch.StartNew();
        long count = road.Count;
        long listed = Selection.Curve(road).Cells().LongCount();
        watch.Stop();
        Assert.Equal(count, listed);
        Assert.True(count < road.Bounds.Count / 20, $"{count} of {road.Bounds.Count}");
        Assert.True(watch.ElapsedMilliseconds < 5000, $"{watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void A_thin_curve_spread_across_a_huge_box_is_made_without_counting()
    {
        // s7-curve review refused these (counting walks buckets of tens of thousands of cells a side); s8-1218 (owner: no size
        // limit) makes them, and Shaper counts off the server's tick.
        var watch = Stopwatch.StartNew();
        Assert.True(Curve.Create([P(0, 0, 0), P(200_000, 200_000, 200_000)], CurveSection.Round, radius: 0.5).Bounds.Count > 1L << 27);
        Assert.True(Curve.Create([P(0, 0, 0), P(int.MaxValue / 2, 0, int.MaxValue / 2)], CurveSection.Flat, width: 2, height: 1).Bounds.SizeX > 1 << 29);
        Assert.True(watch.ElapsedMilliseconds < 1000, $"{watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void A_curve_in_the_old_largest_box_counts_fast()
    {
        // The largest box allowed before s8-1218 (2^27 cells), as a thin diagonal: counting stays quick.
        int side = (int)Math.Floor(Math.Cbrt(1L << 27)) - 40; // the bend bulges a little past the points
        var c = Curve.Create([P(0, 0, 0), P(side, side / 2, side), P(0, side, side)], CurveSection.Round, radius: 0.5);
        Assert.True(c.Bounds.Count <= 1L << 27);
        var watch = Stopwatch.StartNew();
        long count = c.Count;
        watch.Stop();
        Assert.True(count > 0);
        Assert.True(watch.ElapsedMilliseconds < 5000, $"{watch.ElapsedMilliseconds} ms");
        // A long level road along one axis, as long as the box limit lets it be.
        var road = Curve.Create([P(0, 0, 0), P(60_000, 0, 0)], CurveSection.Flat, width: 2, height: 1);
        watch.Restart();
        Assert.True(road.Count > 0);
        Assert.True(watch.ElapsedMilliseconds < 5000, $"{watch.ElapsedMilliseconds} ms");
    }

    // ---- copy and paste a curve's cells ----

    [Fact]
    public void Copy_and_paste_of_a_curve_region_moves_only_its_cells()
    {
        var curve = Curve.Create([P(1, 1, 1), P(9, 3, 4), P(14, 1, 12)], CurveSection.Round, radius: 1.5);
        var selection = Selection.Curve(curve);
        var world = new CellBox(-2, -2, -2, 50, 12, 20);
        var volume = new CellVolume(world, Enumerable.Repeat(Cell.Of(3), (int)world.Count).ToArray());
        var clip = ClipboardOperations.Copy(volume, selection);
        Assert.Equal(curve.Count, clip.Included.ToArray().Count(x => x));
        var target = new CellVolume(world);
        var edit = ClipboardOperations.Paste(target, clip, new CellPos(curve.Bounds.X + 20, curve.Bounds.Y, curve.Bounds.Z));
        Assert.Equal(curve.Count, edit.Cells.Count);
        var expected = CellsOf(curve).Select(p => new CellPos(p.X + 20, p.Y, p.Z)).ToHashSet();
        Assert.Equal(expected, edit.Cells.Select(c => c.Position).ToHashSet());
        var cut = ClipboardOperations.Cut(volume, selection);
        Assert.Equal(CellsOf(curve), cut.Edit.Cells.Select(c => c.Position).ToHashSet());
    }

    // ---- free curve thinning ----

    [Fact]
    public void Free_curve_thinning_drops_jitter_on_a_straight_sweep()
    {
        var path = Enumerable.Range(0, 120).Select(i => new CellPos(i, i % 3 == 0 ? 1 : 0, i % 5 == 0 ? 1 : 0)).ToList();
        path.Insert(10, path[10]); // the aim stood still for a tick
        var thin = CurveFreehand.Thin(path);
        Assert.Equal(new[] { path[0], path[^1] }, thin.ToArray());
    }

    [Fact]
    public void Free_curve_thinning_keeps_the_shape_of_an_arc()
    {
        var path = Enumerable.Range(0, 200).Select(i => i * Math.PI / 199)
            .Select(a => new CellPos((int)Math.Round(Math.Cos(a) * 30), 4, (int)Math.Round(Math.Sin(a) * 30))).ToList();
        var thin = CurveFreehand.Thin(path);
        Assert.InRange(thin.Count, 5, 40);
        Assert.Equal(path[0], thin[0]);
        Assert.Equal(path[^1], thin[^1]);
        Assert.All(thin, p => Assert.Contains(p, path));
        // The smooth curve through the kept points stays on the arc.
        var curve = Curve.Create(thin.Select(p => new CurvePoint(p)), CurveSection.Round, radius: 1);
        Assert.All(curve.Path, v => Assert.InRange(Math.Sqrt(v.X * v.X + v.Z * v.Z), 28.5, 31.5));
    }

    [Fact]
    public void Free_curve_thinning_respects_the_point_limit()
    {
        var zigzag = Enumerable.Range(0, 2000).Select(i => new CellPos(i, (i / 4) % 2 == 0 ? 0 : 6, 0)).ToList();
        var thin = CurveFreehand.Thin(zigzag, maxPoints: 32);
        Assert.InRange(thin.Count, 2, 32);
        Assert.Equal(zigzag[0], thin[0]);
        Assert.Equal(zigzag[^1], thin[^1]);
        Assert.Empty(CurveFreehand.Thin([]));
        Assert.Equal(new[] { new CellPos(1, 2, 3) }, CurveFreehand.Thin([new(1, 2, 3), new(1, 2, 3)]).ToArray());
        Assert.Throws<ArgumentOutOfRangeException>(() => CurveFreehand.Thin(zigzag, maxPoints: 1));
    }
}
