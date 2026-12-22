using KilnShaper.Core;
using KilnShaper.Core.Selections;
using Xunit;

namespace KilnShaper.Core.Tests.Selections;

/// <summary>far-shapes: an area's cells are counted row by row, not one by one, so an area whose corners are kilometres apart is
/// counted in a moment. The number is the one <see cref="Selection.Contains"/> gives, for every shape and size, and a count
/// stops when it is told to.</summary>
public class SelectionCountTests
{
    // The truth: every cell of the box, asked one by one.
    private static long Asked(Selection s)
    {
        var b = s.Bounds;
        long count = 0;
        for (int z = b.Z; z < b.End.Z; z++)
        for (int y = b.Y; y < b.End.Y; y++)
        for (int x = b.X; x < b.End.X; x++)
            if (s.Contains(new CellPos(x, y, z))) count++;
        return count;
    }

    private static CellBox RandomBox(Random r, int side) =>
        new(r.Next(-900, 900), r.Next(-900, 900), r.Next(-900, 900), r.Next(1, side), r.Next(1, side), r.Next(1, side));

    [Fact]
    public void An_oval_of_any_size_holds_the_cells_it_contains()
    {
        for (int x = 1; x <= 9; x++)
        for (int y = 1; y <= 9; y++)
        for (int z = 1; z <= 9; z++)
        {
            var s = Selection.Ellipsoid(new CellBox(-4, 7, 100, x, y, z));
            Assert.True(Asked(s) == s.Count, $"{x} x {y} x {z}: {Asked(s)}, counted {s.Count}");
        }
        var random = new Random(20261222);
        for (int i = 0; i < 400; i++)
        {
            var s = Selection.Ellipsoid(RandomBox(random, 34));
            Assert.True(Asked(s) == s.Count, $"{s.Bounds}: {Asked(s)}, counted {s.Count}");
        }
    }

    [Fact]
    public void A_ball_of_any_radius_holds_the_cells_it_contains_also_moved_and_resized()
    {
        var random = new Random(77);
        for (int i = 0; i < 300; i++)
        {
            // Whole, half, and square-root radii: the last ones have cells right on the edge.
            double radius = (i % 3) switch { 0 => random.Next(0, 16), 1 => random.Next(0, 32) / 2.0, _ => Math.Sqrt(random.Next(0, 250)) };
            var ball = Selection.Sphere(new CellPos(random.Next(-50, 50), random.Next(-50, 50), random.Next(-50, 50)), radius);
            Assert.True(Asked(ball) == ball.Count, $"radius {radius}: {Asked(ball)}, counted {ball.Count}");
            var moved = ball.Shift(new CellPos(-31, 4_000, 17));
            Assert.Equal(ball.Count, moved.Count);
            var face = (Face)random.Next(0, 6);
            var stretched = ball.Expand(face, random.Next(1, 7));
            Assert.True(Asked(stretched) == stretched.Count, $"radius {radius}, {face}: {Asked(stretched)}, counted {stretched.Count}");
            var squeezed = ball.Contract(face, random.Next(1, 9));
            Assert.True(Asked(squeezed) == squeezed.Count, $"radius {radius}, {face} in: {Asked(squeezed)}, counted {squeezed.Count}");
        }
    }

    [Fact]
    public void A_column_of_any_size_holds_the_cells_it_contains()
    {
        for (int x = 1; x <= 40; x++)
        for (int z = 1; z <= 40; z++)
        {
            var s = Selection.Cylinder(new CellBox(3, -9, -20, x, 2, z));
            Assert.True(Asked(s) == s.Count, $"{x} x {z}: {Asked(s)}, counted {s.Count}");
        }
        Assert.Equal(0, Selection.Cylinder(new CellBox(0, 0, 0, 5, 0, 5)).Count);
    }

    [Fact]
    public void An_outline_holds_the_cells_it_contains_its_edges_too()
    {
        var random = new Random(4711);
        int made = 0;
        for (int i = 0; i < 900; i++)
        {
            // Few corners and many, dented and crossing themselves, level and upright sides, corners used twice.
            int n = random.Next(3, i % 5 == 0 ? 40 : 9), side = random.Next(2, i % 7 == 0 ? 60 : 16);
            var corners = Enumerable.Range(0, n).Select(_ => new CellPos(random.Next(0, side) - 200, 0, random.Next(0, side) + 90)).ToArray();
            Selection s;
            try { s = Selection.PolygonPrism(corners, -3, random.Next(1, 4)); }
            catch (ArgumentException) { continue; }
            made++;
            Assert.True(Asked(s) == s.Count, $"{string.Join(' ', corners)}: {Asked(s)}, counted {s.Count}");
            var wider = s.Expand((Face)random.Next(0, 6), random.Next(1, 9));
            Assert.True(Asked(wider) == wider.Count, $"{string.Join(' ', corners)} wider: {Asked(wider)}, counted {wider.Count}");
            var narrower = s.Contract((Face)random.Next(0, 6), random.Next(1, 9));
            Assert.True(Asked(narrower) == narrower.Count, $"{string.Join(' ', corners)} narrower: {Asked(narrower)}, counted {narrower.Count}");
        }
        Assert.True(made > 800, $"{made} outlines");
    }

    [Fact]
    public void A_curve_holds_the_cells_it_contains()
    {
        var random = new Random(99);
        for (int i = 0; i < 90; i++)
        {
            int n = random.Next(1, 7), spread = random.Next(2, 40);
            var points = Enumerable.Range(0, n).Select(_ => new CurvePoint(
                new CellPos(random.Next(-spread, spread), random.Next(-spread, spread) / (i % 3 + 1), random.Next(-spread, spread)),
                i % 2 == 0 ? CurvePoint.FullSize : random.Next(CurvePoint.MinSize, CurvePoint.MaxSize / 2)));
            // Straight along each side too: a piece that doesn't move sideways at all.
            if (i % 9 == 0) points = [new(new CellPos(0, 0, 0)), new(new CellPos(i % 27 == 0 ? 30 : 0, i % 27 == 9 ? 30 : 0, i % 27 == 18 ? 30 : 0))];
            var section = i % 4 < 2 ? CurveSection.Round : CurveSection.Flat;
            var s = Selection.Curve(Curve.Create(points, section, radius: random.Next(1, 14) / 2.0, width: random.Next(1, 14), height: random.Next(1, 6),
                closed: i % 5 == 0));
            Assert.True(Asked(s) == s.Count, $"curve {i} ({section}, {n} points): {Asked(s)}, counted {s.Count}");
        }
    }

    [Fact]
    public void A_curve_far_from_the_middle_of_the_map_holds_the_cells_it_contains()
    {
        var random = new Random(512);
        for (int i = 0; i < 200; i++)
        {
            int Far() => (random.Next(2) == 0 ? -1 : 1) * random.Next(19_000, 21_000);
            var at = new CellPos(Far(), random.Next(-3000, 8000), Far());
            // Points on top of each other and on the same line too, so pieces touch and cross.
            var points = Enumerable.Range(0, random.Next(1, 7)).Select(_ => new CurvePoint(
                new CellPos(at.X + random.Next(-12, 13), at.Y + random.Next(-3, 4), at.Z + random.Next(-2, 3) * 6), random.Next(CurvePoint.MinSize, CurvePoint.FullSize + 60)));
            var s = Selection.Curve(Curve.Create(points, i % 2 == 0 ? CurveSection.Round : CurveSection.Flat, radius: random.Next(1, 12) / 2.0,
                width: random.Next(1, 12), height: random.Next(1, 5), closed: i % 3 == 0));
            Assert.True(Asked(s) == s.CountCells(), $"{i}, {s.Bounds}: {Asked(s)}, counted {s.CountCells()}");
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(37)]
    [InlineData(300)]
    [InlineData(711)]
    public void A_big_ball_holds_as_many_cells_as_whole_numbers_say(int radius)
    {
        // Too many cells to ask one by one: whole numbers know which lie within the radius without any rounding.
        long expected = 0, r2 = (long)radius * radius;
        for (long z = -radius; z <= radius; z++)
        for (long y = -radius; y <= radius; y++)
        {
            long left = r2 - z * z - y * y;
            if (left < 0) continue;
            long x = (long)Math.Sqrt(left);
            while (x * x > left) x--;
            while ((x + 1) * (x + 1) <= left) x++;
            expected += 2 * x + 1;
        }
        Assert.Equal(expected, Selection.Sphere(new CellPos(5, 5, 5), radius).Count);
    }

    [Fact]
    public void A_shape_across_a_kilometre_and_a_half_looks_at_its_rows_not_at_its_cells()
    {
        const int side = 3001; // 1.5 km
        var ball = new CountSteps();
        long cells = Selection.Sphere(new CellPos(0, 0, 0), side / 2).CountCells(default, ball);
        Assert.True(cells > 14_000_000_000, $"{cells}");
        Assert.True(ball.Rows <= (long)side * side, $"{ball.Rows} rows");
        Assert.True(ball.Tests <= 6L * side * side, $"{ball.Tests} cells tested");

        var column = new CountSteps();
        Assert.True(Selection.Cylinder(new CellBox(0, 0, 0, side, 400, side)).CountCells(default, column) > 2_800_000_000);
        Assert.True(column.Rows <= side && column.Tests <= 6L * side, $"{column.Rows} rows, {column.Tests} cells tested");

        var corners = Enumerable.Range(0, 64).Select(i => new CellPos((int)(1500 * Math.Cos(i * Math.Tau / 64)), 0, (int)(1500 * Math.Sin(i * Math.Tau / 64)))).ToArray();
        var outline = new CountSteps();
        Assert.True(Selection.PolygonPrism(corners, 0, 400).CountCells(default, outline) > 2_700_000_000);
        Assert.True(outline.Rows <= side && outline.Tests <= 24L * side, $"{outline.Rows} rows, {outline.Tests} cells tested");
    }

    [Fact]
    public void The_biggest_shapes_a_world_can_hold_take_a_few_tests_a_row()
    {
        // The whole map, a few layers of it: 168 million rows with all its height, and each costs what these do.
        var steps = new CountSteps();
        var map = Selection.Ellipsoid(new CellBox(-10_240, 0, -10_240, 20_480, 16, 20_480));
        Assert.True(map.CountCells(default, steps) > 3_000_000_000);
        Assert.True(steps.Rows <= 16L * 20_480 && steps.Tests <= 6 * steps.Rows, $"{steps.Rows} rows, {steps.Tests} cells tested");

        // An outline across the map that goes to and fro 31 times: every row crosses all its sides.
        var zigzag = Enumerable.Range(0, 63).Select(i => new CellPos(i * 320, 0, i % 2 == 0 ? 0 : 2_047)).Append(new CellPos(20_479, 0, 0)).ToArray();
        var outline = new CountSteps();
        Assert.True(Selection.PolygonPrism(zigzag, 0, 8192).CountCells(default, outline) > 0);
        Assert.True(outline.Rows <= 2_048 && outline.Tests <= 2_048L * 64 * 10, $"{outline.Tests} cells tested");
    }

    [Theory]
    [InlineData(20_480, 1, 40)]
    [InlineData(20_479, 3, 8)]
    [InlineData(41, 2, 20_480)]
    public void A_shape_as_long_as_the_map_holds_the_cells_it_contains(int x, int y, int z)
    {
        var box = new CellBox(-10_240, 900, -10_240, x, y, z);
        foreach (var s in new[]
        {
            Selection.Ellipsoid(box), Selection.Cylinder(box),
            Selection.PolygonPrism([new(0, 0, 0), new(x - 1, 0, z / 3), new(x / 2, 0, z - 1), new(x / 3, 0, z / 2), new(3, 0, z - 1)], 0, y),
        })
            Assert.True(Asked(s) == s.Count, $"{s.Kind}: {Asked(s)}, counted {s.Count}");
    }

    [Fact]
    public void A_thick_curve_tests_its_cells_against_the_pieces_beside_them_only()
    {
        var curve = Curve.Create([new(new CellPos(0, 0, 0)), new(new CellPos(150, 40, 90)), new(new CellPos(400, 0, 0))], CurveSection.Round, radius: 24);
        var steps = new CountSteps();
        long cells = Selection.Curve(curve).CountCells(default, steps);
        // Each of its cells used to be tried against the pieces within reach until one had it. Now 12.4 tests for each cell it has,
        // the cells beside it in the same rows included.
        Assert.True(steps.Tests < 16 * cells, $"{cells} cells, {steps.Tests} tests");
    }

    public static TheoryData<string> Shapes() => ["ball", "oval", "column", "outline", "curve"];

    [Theory]
    [MemberData(nameof(Shapes))]
    public void A_count_told_to_stop_stops_within_a_layer(string shape)
    {
        var s = shape switch
        {
            "ball" => Selection.Sphere(new CellPos(0, 0, 0), 400),
            "oval" => Selection.Ellipsoid(new CellBox(0, 0, 0, 900, 600, 800)),
            "column" => Selection.Cylinder(new CellBox(0, 0, 0, 5000, 3, 5000)),
            "outline" => Selection.PolygonPrism([new(0, 0, 0), new(5000, 0, 100), new(4000, 0, 5000), new(100, 0, 4000)], 0, 3),
            _ => Selection.Curve(Curve.Create([new(new CellPos(0, 0, 0)), new(new CellPos(600, 30, 500))], CurveSection.Round, radius: 20)),
        };
        using var stop = new CancellationTokenSource();
        var steps = new CountSteps();
        steps.Each = () => { if (steps.Rows >= 100) stop.Cancel(); };
        Assert.Throws<OperationCanceledException>(() => s.CountCells(stop.Token, steps));
        long layer = shape switch { "ball" => 801, "oval" => 600, "curve" => 64, _ => 1 };
        Assert.InRange(steps.Rows, 100, 100 + layer);
        // Stopping it doesn't spoil the next one.
        Assert.True(s.Count > 0);
        Assert.Throws<OperationCanceledException>(() => Selection.Sphere(new CellPos(0, 0, 0), 5).CountCells(new CancellationToken(true)));
    }

    [Fact]
    public void A_column_of_a_shape_goes_from_its_lowest_cell_to_its_highest()
    {
        var random = new Random(5);
        for (int i = 0; i < 400; i++)
        {
            var box = RandomBox(random, 22);
            var s = (i % 4) switch
            {
                0 => Selection.Ellipsoid(box),
                1 => Selection.Sphere(new CellPos(box.X, box.Y, box.Z), random.Next(0, 24) / 2.0).Expand((Face)random.Next(0, 6), random.Next(1, 5)),
                2 => Selection.Cylinder(box),
                _ => Selection.PolygonPrism([new(0, 0, 0), new(random.Next(3, 20), 0, 3), new(random.Next(-9, 3), 0, random.Next(4, 20))], box.Y, box.SizeY),
            };
            var b = s.Bounds;
            for (int z = b.Z - 1; z <= b.End.Z; z++)
            for (int x = b.X - 1; x <= b.End.X; x++)
            {
                int[] has = [.. Enumerable.Range(b.Y, b.SizeY).Where(y => s.Contains(new CellPos(x, y, z)))];
                (int, int)? expected = has.Length == 0 ? null : (has[0], has[^1]);
                Assert.True(s.Column(x, z) == expected, $"{s.Kind} {b} at {x}, {z}: {s.Column(x, z)}");
                Assert.True(has.Length == 0 || has.Length == has[^1] - has[0] + 1);
            }
        }
        Assert.Throws<InvalidOperationException>(() => Selection.Curve(Curve.Create([new(new CellPos(0, 0, 0))], CurveSection.Round, radius: 2)).Column(0, 0));
    }

    [Fact]
    public void A_column_as_high_as_the_world_takes_a_few_tests()
    {
        var s = Selection.Ellipsoid(new CellBox(0, 0, 0, 3001, 8192, 3001));
        var steps = new CountSteps();
        for (int x = 0; x < 3001; x += 10) s.Column(x, 700, steps);
        Assert.True(steps.Rows == 301 && steps.Tests <= 301 * 30, $"{steps.Tests} cells tested");
    }

    [Fact]
    public void A_box_is_its_size_and_a_shape_with_no_cells_counts_none()
    {
        Assert.Equal(20_480L * 8192 * 20_480, Selection.Cuboid(new CellBox(0, 0, 0, 20_480, 8192, 20_480)).CountCells());
        Assert.Equal(0, Selection.Ellipsoid(new CellBox(0, 0, 0, 2, 2, 2)).Count);
        Assert.Equal(0, Selection.Cylinder(new CellBox(0, 0, 0, 2, 9, 2)).Count);
    }
}
