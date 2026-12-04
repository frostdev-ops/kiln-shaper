using System.Diagnostics;
using KilnShaper.Core;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Selections;
using Xunit;

namespace KilnShaper.Core.Tests.Selections;

/// <summary>box-cap: counting a sphere, cylinder or outline walks its box, so a huge thin one (few cells, a vast box) stalled
/// whoever counted it. Core says what counting looks at before it starts (<see cref="Selection.ScanCells"/>), shares the
/// curve's cap for it, and counts a cylinder or an outline one layer at a time. Shaper refuses a player's shape over the cap.</summary>
public class SelectionBoxCapTests
{
    private const long Cap = Selection.MaxBoundsCells;

    [Fact]
    public void The_cap_is_the_curves_and_far_above_what_one_change_works_on()
    {
        Assert.Equal(1L << 27, Cap);
        Assert.Equal(Curve.MaxBoundsCells, Cap);
        Assert.True(Cap >= 32 * (4L << 20)); // 32 × the 4,194,304 cells a kernel reads at once
    }

    [Fact]
    public void Scan_cells_say_what_counting_looks_at_before_anything_is_counted()
    {
        Assert.Equal(0, Selection.Cuboid(new CellBox(0, 0, 0, 100_000, 100_000, 100_000)).ScanCells); // a box's count is its size
        Assert.Equal(27, Selection.Ellipsoid(new CellBox(0, 0, 0, 3, 3, 3)).ScanCells);
        Assert.Equal(60, Selection.Cylinder(new CellBox(0, 0, 0, 3, 4, 5)).ScanCells);
        // A huge thin ball: two cells thick, its box holds 20 billion cells. Known at once, nothing counted.
        var watch = Stopwatch.StartNew();
        Assert.Equal(20_000_400_002L, Selection.Ellipsoid(new CellBox(0, 0, 0, 2, 100_001, 100_001)).ScanCells);
        Assert.True(watch.ElapsedMilliseconds < 50, $"{watch.ElapsedMilliseconds} ms");
        var curve = Curve.Create([new(new CellPos(0, 0, 0)), new(new CellPos(100, 0, 0))], CurveSection.Round, radius: 2);
        Assert.Equal((long)Math.Ceiling(curve.EstimatedCells), Selection.Curve(curve).ScanCells);
    }

    public static TheoryData<int, CurveSection, double, int> Curves() => new()
    {
        { 1, CurveSection.Round, 64, 100 },   // one point: a ball, far over (length + 1) × its cross-section
        { 1, CurveSection.Flat, 128, 100 },   // one point: a disc
        { 2, CurveSection.Round, 20, 100 },   // a short, thick tube
        { 2, CurveSection.Round, 2, 300 },    // a long, thin one with a fat end
        { 5, CurveSection.Flat, 9, 100 },     // a bendy ribbon
        { 6, CurveSection.Round, 6, 100 },    // a closed loop
    };

    [Theory]
    [MemberData(nameof(Curves))]
    public void A_curves_upper_bound_is_never_under_its_count_nor_over_its_box(int points, CurveSection section, double thickness, int lastSize)
    {
        // perf-mod review: size checks use it; the plain estimate leaves out the ends.
        var list = Enumerable.Range(0, points)
            .Select(i => new CurvePoint(new CellPos(i * 13, (i % 2) * 7, (i / 2) * 11), i == points - 1 ? lastSize : CurvePoint.FullSize)).ToList();
        if (points == 6) list = [.. Enumerable.Range(0, 6).Select(i => new CurvePoint(new CellPos((int)(30 * Math.Cos(i)), 0, (int)(30 * Math.Sin(i)))))];
        var curve = Curve.Create(list, section, radius: section == CurveSection.Round ? thickness : Curve.DefaultRadius,
            width: section == CurveSection.Flat ? thickness : Curve.DefaultWidth, height: section == CurveSection.Flat ? thickness : Curve.DefaultHeight,
            closed: points == 6);
        Assert.True(curve.UpperCells >= curve.Count, $"{curve.UpperCells} < {curve.Count}");
        Assert.True(curve.UpperCells <= curve.Bounds.Count);
        Assert.True(curve.UpperCells >= curve.EstimatedCells || curve.UpperCells == curve.Bounds.Count);
    }

    [Fact]
    public void An_outline_with_more_than_four_corners_takes_a_quarter_more_room_per_four_corners()
    {
        // Every cell test of an outline looks at each of its edges.
        static CellPos[] Ring(int corners, int r) => Enumerable.Range(0, corners)
            .Select(i => new CellPos((int)Math.Round(r + r * Math.Cos(i * 2 * Math.PI / corners)), 0, (int)Math.Round(r + r * Math.Sin(i * 2 * Math.PI / corners)))).ToArray();
        Assert.Equal(200, Selection.PolygonPrism([new(0, 0, 0), new(9, 0, 0), new(9, 0, 9), new(0, 0, 9)], 0, 2).ScanCells);
        Assert.Equal(200, Selection.PolygonPrism([new(0, 0, 0), new(9, 0, 0), new(0, 0, 9)], 0, 2).ScanCells);
        var eight = Selection.PolygonPrism(Ring(8, 4), 0, 2);
        Assert.Equal(eight.Bounds.Count * 2, eight.ScanCells);
        var many = Selection.PolygonPrism(Ring(256, 300), 0, 64);
        Assert.Equal(many.Bounds.Count * 64, many.ScanCells);
        Assert.True(many.Bounds.Count <= Cap && many.ScanCells > Cap);
    }

    [Theory]
    [InlineData(4096, 1, 1024)]
    [InlineData(1, 4096, 1024)]
    [InlineData(1024, 4096, 1)]
    [InlineData(2048, 2048, 1)]
    [InlineData(128, 256, 128)]
    [InlineData(4_194_304, 1, 1)]
    public void Every_shape_one_change_can_work_on_is_far_inside_the_cap(int sx, int sy, int sz)
    {
        // A kernel reads at most 4,194,304 cells: any shape that fits that, in any proportions, has 32 × the room.
        var box = new CellBox(-100, 0, 100, sx, sy, sz);
        Assert.True(Selection.Ellipsoid(box).ScanCells * 32 <= Cap);
        Assert.True(Selection.Cylinder(box).ScanCells * 32 <= Cap);
        if (sx > 1 && sz > 1)
            Assert.True(Selection.PolygonPrism([new(box.X, 0, box.Z), new(box.X + sx - 1, 0, box.Z), new(box.X + sx - 1, 0, box.Z + sz - 1), new(box.X, 0, box.Z + sz - 1)], 0, sy).ScanCells * 32 <= Cap);
    }

    [Fact]
    public void Kernels_own_shapes_are_not_capped_they_are_only_tested_within_what_was_read()
    {
        // A generated ball of radius 1,024 clipped to a small area is fine: nothing walks its box.
        var ball = new Generation(GenerateKind.Sphere, new CellBox(-1024, -1024, -1024, 2049, 2049, 2049));
        Assert.True(ball.Contains(new CellPos(0, 0, 0)));
        Assert.True(Selection.Ellipsoid(new CellBox(0, 0, 0, 2049, 2049, 2049)).ScanCells > Cap);
    }

    [Fact]
    public void Counting_a_cylinder_or_an_outline_one_layer_at_a_time_matches_listing_its_cells()
    {
        var random = new Random(4242);
        for (int i = 0; i < 300; i++)
        {
            var box = new CellBox(random.Next(-50, 50), random.Next(-50, 50), random.Next(-50, 50), random.Next(1, 14), random.Next(1, 9), random.Next(1, 14));
            var cylinder = Selection.Cylinder(box);
            Assert.Equal(cylinder.Cells().Count(), cylinder.Count);
            var ellipsoid = Selection.Ellipsoid(box);
            Assert.Equal(ellipsoid.Cells().Count(), ellipsoid.Count);
            int n = random.Next(3, 9);
            var corners = Enumerable.Range(0, n).Select(_ => new CellPos(box.X + random.Next(0, 15), 0, box.Z + random.Next(0, 15))).ToArray();
            Selection outline;
            try { outline = Selection.PolygonPrism(corners, box.Y, box.SizeY); }
            catch (ArgumentException) { continue; } // no area
            Assert.Equal(outline.Cells().Count(), outline.Count);
            Assert.Equal(outline.Expand(Face.Up, 3).Cells().Count(), outline.Expand(Face.Up, 3).Count);
        }
        Assert.Equal(0, Selection.PolygonPrism([new(0, 0, 0), new(4, 0, 0), new(0, 0, 4)], 0, 0).Count);
    }

    [Fact]
    public void A_tall_cylinder_counts_fast()
    {
        var tower = Selection.Cylinder(new CellBox(0, 0, 0, 64, 32_768, 64));
        var watch = Stopwatch.StartNew();
        long count = tower.Count;
        watch.Stop();
        Assert.Equal(Selection.Cylinder(new CellBox(0, 0, 0, 64, 1, 64)).Count * 32_768, count);
        Assert.True(watch.ElapsedMilliseconds < 50, $"{watch.ElapsedMilliseconds} ms");
    }
}
