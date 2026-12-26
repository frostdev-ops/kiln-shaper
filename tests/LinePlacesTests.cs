using System.Numerics;
using KilnShaper.Core.Selections;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>A row of things along a line: walls leave no gap (they may hold water), other things don't overlap.</summary>
public sealed class LinePlacesTests
{
    private const double Thick = 0.5;

    private static LinePoint P(double x, double z, double y = 0) => new(x, y, z);

    private static LinePlace[] Walls(LinePoint[] line, bool closed, bool bent, double width) =>
        LinePlaces.Along(line, closed, bent, width, Thick, true, 100_000)!;

    private static LinePlace[] Things(LinePoint[] line, bool closed, bool bent, double width, double depth) =>
        LinePlaces.Along(line, closed, bent, width, depth, false, 100_000)!;

    [Fact]
    public void Walls_on_a_straight_part_start_at_its_beginning_end_at_its_end_and_spread_evenly()
    {
        var places = Walls([P(0, 0), P(10, 0)], false, false, 4);
        Assert.Equal([2, 5, 8], places.Select(p => Math.Round(p.X, 6)));
        Assert.Equal(0, places[0].From.X, 6);
        Assert.Equal(10, places[^1].To.X, 6);
        Assert.All(places, p => Assert.Equal((0, 0), (Math.Round(p.Z, 6), Math.Round(p.Yaw, 6))));
    }

    [Fact]
    public void Walls_that_fit_exactly_touch_and_a_line_shorter_than_one_gets_one_from_its_start()
    {
        Assert.Equal([2, 6, 10], Walls([P(0, 0), P(12, 0)], false, false, 4).Select(p => Math.Round(p.X, 6)));
        // points in a row are one straight part, not a corner each
        Assert.Equal([2, 6, 10], Walls([P(0, 0), P(3, 0), P(7, 0), P(12, 0)], false, false, 4).Select(p => Math.Round(p.X, 6)));
        var one = Assert.Single(Walls([P(1, 0), P(2, 0)], false, false, 4));
        Assert.Equal(3, one.X, 6);
    }

    [Fact]
    public void At_a_corner_both_sides_reach_the_outer_edge_of_the_other()
    {
        var places = Walls([P(0, 0), P(8, 0), P(8, 8)], false, false, 4);
        // the outer corner of the two, a quarter metre past the point, is inside both
        Assert.Equal(2, places.Count(p => Covers(p, 8.2499, -.2499, 4)));
        Assert.Equal(0, places[0].From.X, 6);
        Assert.Equal(8, places[^1].To.Z, 6);
        Assert.Equal(-90, places[^1].Yaw, 6);
    }

    [Fact]
    public void The_turn_lays_the_width_along_the_line()
    {
        foreach (var (x, z) in new[] { (1.0, 0.0), (0.0, 1.0), (-1.0, 0.0), (0.6, -0.8), (-0.8, -0.6) })
        {
            var place = Walls([P(0, 0), P(4 * x, 4 * z)], false, false, 4)[0];
            var along = Vector3.Transform(Vector3.UnitX, Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)(place.Yaw * Math.PI / 180)));
            Assert.InRange(Vector3.Distance(along, new((float)x, 0, (float)z)), 0, 1e-5f);
        }
    }

    [Fact]
    public void A_wall_stands_at_the_lowest_height_under_it_and_a_thing_knows_the_height_at_its_middle()
    {
        var places = Walls([P(0, 0, 1), P(8, 0, 5)], false, false, 4);
        Assert.Equal([1, 3], places.Select(p => Math.Round(p.Low, 6)));
        Assert.Equal([2, 4], places.Select(p => Math.Round(p.Mid, 6)));
        Assert.Equal([3, 5], places.Select(p => Math.Round(p.High, 6)));
        // a dip between the ends of one counts too
        var dip = Assert.Single(Walls([P(0, 0, 3), P(2, 0, 1), P(4, 0, 3)], false, false, 4));
        Assert.Equal((1, 1), (dip.Low, dip.Mid));
    }

    public static TheoryData<string, double> Loops()
    {
        var data = new TheoryData<string, double>();
        foreach (var name in new[] { "square", "triangle", "star", "slanted", "bent circle", "bent blob", "bent small" })
            foreach (var width in new[] { .5, 1, 2, 4, 6.0 })
                data.Add(name, width);
        return data;
    }

    private static (LinePoint[] Line, bool Bent) Loop(string name) => name switch
    {
        "square" => ([P(0, 0), P(10, 0), P(10, 10), P(0, 10)], false),
        "triangle" => ([P(0, 0), P(13, 1), P(3, 9)], false),
        "star" => ([.. Enumerable.Range(0, 10).Select(i => Round(i * Math.PI / 5, i % 2 == 0 ? 9 : 4))], false),
        "slanted" => ([P(0, 0), P(7.3, 2.9), P(5.1, 8.4), P(1.2, 7.7), P(-2.6, 3.1)], false),
        "bent circle" => ([.. Enumerable.Range(0, 72).Select(i => Round(i * Math.PI / 36, 8))], true),
        "bent blob" => ([.. Enumerable.Range(0, 120).Select(i => Round(i * Math.PI / 60, 8 + 2.5 * Math.Sin(3 * i * Math.PI / 60)))], true),
        _ => ([.. Enumerable.Range(0, 36).Select(i => Round(i * Math.PI / 18, 2.2))], true),
    };

    private static LinePoint Round(double angle, double radius) => P(radius * Math.Cos(angle), radius * Math.Sin(angle));

    [Theory]
    [MemberData(nameof(Loops))]
    public void No_water_gets_out_of_walls_round_a_closed_line(string name, double width)
    {
        var (line, bent) = Loop(name);
        var places = Walls(line, true, bent, width);
        var solid = Raster.Of(places, width);
        // from the middle of the shape there is no way out
        Assert.False(solid.Reaches((-19, -19), name is "slanted" ? (2.5, 4) : name is "triangle" ? (5, 3) : name is "square" ? (5, 5) : (0, 0)));
    }

    [Theory]
    [InlineData(.5)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    public void No_water_gets_through_walls_along_an_open_line(double width)
    {
        LinePoint[] corners = [P(-12, 0), P(-4, 0), P(-1, 6), P(2, -5), P(3, -4.6), P(5, 0), P(12, 0)];
        LinePoint[] wave = [.. Enumerable.Range(0, 241).Select(i => P(-12 + i * .1, 3 * Math.Sin((-12 + i * .1) * Math.PI / 6)))];
        foreach (var (line, bent) in new[] { (corners, false), (wave, true), (corners, true) })
        {
            var places = Walls(line, false, bent, width);
            var solid = Raster.Of(places, width);
            // the line carried on to the edges from both ends, so that only the walls keep the two sides apart
            solid.Fill(-20, line[0].Z, line[0].X, line[0].Z);
            solid.Fill(line[^1].X, line[^1].Z, 20, line[^1].Z);
            Assert.False(solid.Reaches((0, -19), (0, 19)), $"{width} m, bent {bent}, {line.Length} points");
        }
    }

    [Fact]
    public void On_a_bend_each_wall_is_a_chord_with_its_ends_on_the_line()
    {
        LinePoint[] quarter = [.. Enumerable.Range(0, 91).Select(i => Round(i * Math.PI / 180, 10))];
        var places = Walls(quarter, false, true, 4);
        Assert.True(places.Length is >= 4 and <= 6, places.Length.ToString());
        Assert.Equal((10, 0), (Math.Round(places[0].From.X, 2), Math.Round(places[0].From.Z, 2)));
        Assert.Equal((0, 10), (Math.Round(places[^1].To.X, 2), Math.Round(places[^1].To.Z, 2)));
        foreach (var p in places)
        {
            Assert.InRange(Math.Sqrt(p.From.X * p.From.X + p.From.Z * p.From.Z), 9.98, 10.01);
            Assert.InRange(Math.Sqrt(p.To.X * p.To.X + p.To.Z * p.To.Z), 9.98, 10.01);
        }
    }

    [Fact]
    public void Other_things_never_overlap_and_the_room_left_over_is_spread_evenly()
    {
        var row = Things([P(0, 0), P(10, 0)], false, false, 3, 1);
        Assert.Equal([1.5, 5, 8.5], row.Select(p => Math.Round(p.X, 6)));
        foreach (var name in new[] { "square", "slanted", "bent circle", "bent blob", "bent small" })
            foreach (var (width, depth) in new[] { (1.0, .6), (2.0, 2.0), (.5, 1.5) })
            {
                var (line, bent) = Loop(name);
                var places = Things(line, true, bent, width, depth);
                Assert.True(places.Length > 2, $"{name} {width}x{depth}: {places.Length}");
                for (int i = 0; i < places.Length; i++)
                    for (int k = i + 1; k < places.Length; k++)
                        Assert.False(Overlap(places[i], places[k], width, depth), $"{name} {width}x{depth}: {i} and {k} of {places.Length}");
            }
    }

    [Theory]
    [InlineData(20)]
    [InlineData(40)]
    [InlineData(100)]
    public void At_a_sharp_corner_other_things_keep_clear_of_the_other_side(double degrees)
    {
        double angle = degrees * Math.PI / 180;
        var places = Things([P(30, 0), P(0, 0), P(30 * Math.Cos(angle), 30 * Math.Sin(angle))], false, false, 1.5, 1);
        Assert.True(places.Length > 25, places.Length.ToString());
        for (int i = 0; i < places.Length; i++)
            for (int k = i + 1; k < places.Length; k++)
                Assert.False(Overlap(places[i], places[k], 1.5, 1), $"{i} and {k} of {places.Length}");
    }

    [Fact]
    public void Wide_floors_dont_run_far_past_a_sharp_corner()
    {
        var floors = LinePlaces.Along([P(30, 0), P(0, 0), P(30, 3)], false, false, 4, 16, true, 1000)!;
        Assert.InRange(floors.Min(p => Math.Min(p.From.X, p.To.X)), -8.01, -7);
    }

    [Fact]
    public void Walls_that_meet_at_a_sharp_corner_between_two_bends_leave_no_gap_there()
    {
        // two arcs that end in one point, at an angle of 15 to 60 degrees
        for (double open = 15; open <= 60; open += 5)
            for (double radius = 5; radius <= 9; radius += 1)
            {
                LinePoint Arc(double turn, double side) => P(radius * Math.Sin(turn) * Math.Cos(open * Math.PI / 360) - side * radius * (1 - Math.Cos(turn)) * Math.Sin(open * Math.PI / 360),
                    side * radius * Math.Sin(turn) * Math.Sin(open * Math.PI / 360) + radius * (1 - Math.Cos(turn)) * Math.Cos(open * Math.PI / 360));
                LinePoint[] line = [.. Enumerable.Range(0, 40).Select(i => Arc((40 - i) * .03, 1)), P(0, 0), .. Enumerable.Range(1, 40).Select(i => Arc(i * .03, -1))];
                var places = Walls(line, false, true, 4);
                for (int i = 0; i + 1 < places.Length; i++)
                    Assert.True(Overlap(places[i], places[i + 1], 4 + 1e-3, Thick + 1e-3), $"{open} degrees, radius {radius}: a gap after {i} of {places.Length}");
            }
    }

    [Fact]
    public void A_straight_part_at_least_half_as_long_as_the_thing_is_wide_gets_one()
    {
        var places = Things([P(0, 0), P(8, 0), P(8, 1.1), P(16, 1.1)], false, false, 2, .5);
        Assert.Single(places, p => Math.Abs(p.X - 8) < 1e-6);
        Assert.Empty(Things([P(0, 0), P(.9, 0)], false, false, 2, .5));
        Assert.Single(Things([P(0, 0), P(1, 0)], false, false, 2, .5));
    }

    [Fact]
    public void Too_many_are_refused_and_a_line_with_no_length_holds_none()
    {
        LinePoint[] line = [P(0, 0), P(100, 0)];
        Assert.Null(LinePlaces.Along(line, false, false, 1, Thick, true, 99));
        Assert.Equal(100, LinePlaces.Along(line, false, false, 1, Thick, true, 100)!.Length);
        Assert.Null(LinePlaces.Along(line, false, false, 1, Thick, false, 99));
        Assert.Null(LinePlaces.Along(line, false, false, .001, Thick, true, 500));
        foreach (var (x, z) in new[] { (60.0, 0.0), (0.0, 60.0) })
            Assert.Null(LinePlaces.Along([P(0, 0), P(x, z), P(60, 60)], true, true, 1, Thick, true, 20));
        Assert.Empty(LinePlaces.Along([P(1, 1)], false, false, 1, Thick, true, 10)!);
        Assert.Empty(LinePlaces.Along([P(1, 1), P(1, 1, 5)], false, false, 1, Thick, true, 10)!);
        Assert.Empty(LinePlaces.Along([P(0, 0), P(double.NaN, 1)], false, false, 1, Thick, true, 10)!);
        Assert.Empty(LinePlaces.Along(line, false, false, 0, Thick, true, 10)!);
    }

    // ---- what the tests measure with ----

    private static (double Dx, double Dz) Way(LinePlace p) => (Math.Cos(p.Yaw * Math.PI / 180), -Math.Sin(p.Yaw * Math.PI / 180));

    private static bool Covers(LinePlace p, double x, double z, double width)
    {
        var (dx, dz) = Way(p);
        double ox = x - p.X, oz = z - p.Z;
        return Math.Abs(ox * dx + oz * dz) <= width / 2 + 1e-9 && Math.Abs(oz * dx - ox * dz) <= Thick / 2 + 1e-9;
    }

    private static bool Overlap(LinePlace a, LinePlace b, double width, double depth)
    {
        var (ax, az) = Way(a);
        var (bx, bz) = Way(b);
        foreach (var (x, z) in new[] { (ax, az), (-az, ax), (bx, bz), (-bz, bx) })
        {
            double Shadow(double dx, double dz) => width / 2 * Math.Abs(dx * x + dz * z) + depth / 2 * Math.Abs(dx * z - dz * x);
            if (Math.Abs((b.X - a.X) * x + (b.Z - a.Z) * z) >= Shadow(ax, az) + Shadow(bx, bz) - 1e-4) return false;
        }
        return true;
    }

    /// <summary>The floor from above, 40 x 40 m in 2 cm squares, and where water can get from a point: through any gap, a
    /// corner's touch included.</summary>
    private sealed class Raster
    {
        private const double Step = .02, Half = 20;
        private const int Side = 2000;
        private readonly bool[] solid = new bool[Side * Side];

        public static Raster Of(LinePlace[] walls, double width)
        {
            var raster = new Raster();
            foreach (var wall in walls)
            {
                double reach = width / 2 + Thick;
                for (int i = Index(wall.X - reach); i <= Index(wall.X + reach); i++)
                    for (int k = Index(wall.Z - reach); k <= Index(wall.Z + reach); k++)
                        if (Covers(wall, Point(i), Point(k), width)) raster.solid[i * Side + k] = true;
            }
            return raster;
        }

        private static int Index(double at) => Math.Clamp((int)((at + Half) / Step), 0, Side - 1);
        private static double Point(int i) => -Half + (i + .5) * Step;

        /// <summary>A fence along one of the axes.</summary>
        public void Fill(double x, double z, double toX, double toZ)
        {
            for (int i = Index(Math.Min(x, toX) - .1); i <= Index(Math.Max(x, toX) + .1); i++)
                for (int k = Index(Math.Min(z, toZ) - .1); k <= Index(Math.Max(z, toZ) + .1); k++)
                    solid[i * Side + k] = true;
        }

        /// <summary>Whether water gets from the one point to the other.</summary>
        public bool Reaches((double X, double Z) from, (double X, double Z) to)
        {
            int start = Index(from.X) * Side + Index(from.Z), end = Index(to.X) * Side + Index(to.Z);
            Assert.False(solid[start] || solid[end], "the test's own points are inside a wall");
            var seen = new bool[solid.Length];
            var next = new Stack<int>();
            seen[start] = true;
            next.Push(start);
            while (next.TryPop(out int at))
            {
                if (at == end) return true;
                int x = at / Side, z = at % Side;
                for (int i = Math.Max(0, x - 1); i <= Math.Min(Side - 1, x + 1); i++)
                    for (int k = Math.Max(0, z - 1); k <= Math.Min(Side - 1, z + 1); k++)
                    {
                        int to2 = i * Side + k;
                        if (seen[to2] || solid[to2]) continue;
                        seen[to2] = true;
                        next.Push(to2);
                    }
            }
            return false;
        }
    }
}
