using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.PlanView;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>What <see cref="BlockGrid"/> draws: on which cells, how high, how far from the eye, on which walls, and how much.</summary>
public sealed class BlockGridTests
{
    private static readonly Color Cells = Blue(TargetLook.GridAlpha), Eighth = Blue(TargetLook.GridEighthAlpha), Border = Blue(TargetLook.GridBorderAlpha),
        Middle = TargetLook.Fade(TargetLook.Gold, TargetLook.GridMiddleAlpha), Post = TargetLook.Fade(TargetLook.Gold, TargetLook.GridPostAlpha),
        Wall = Blue(TargetLook.GridWallAlpha), WallEighth = Blue(TargetLook.GridWallEighthAlpha), WallMiddle = TargetLook.Fade(TargetLook.Gold, TargetLook.GridWallMiddleAlpha);

    private static Color Blue(float alpha) => TargetLook.Fade(TargetLook.GridBlue, alpha);

    private sealed class Sink : IPlanDrawSink
    {
        public readonly List<(Vector2 A, Vector2 B, Color Color)> Lines = new(1000);
        public readonly List<(Vector2 Middle, Color Color)> Diamonds = new(1000);
        public void Line(Vector2 a, Vector2 b, Color color, float thickness = 1.5f) => Lines.Add((a, b, color));
        public void FillPolygon(ReadOnlySpan<Vector2> points, Color color) => Diamonds.Add(((points[0] + points[2]) / 2, color));
        public void Rect(float x0, float y0, float x1, float y1, Color color, float thickness = 1.5f, float rounding = 0) { }
        public void FillRect(float x0, float y0, float x1, float y1, Color color, float rounding = 0) { }
        public void Circle(float x, float y, float radius, Color color, float thickness = 1.5f, int segments = 24) { }
        public void FillCircle(float x, float y, float radius, Color color, int segments = 20) { }
        public void Text(float x, float y, string text, Color color, float size, TextAlign align = TextAlign.Left, TextStyle style = TextStyle.Shadow, bool middle = false) { }
        public float MeasureTextWidth(string text, float size) => text.Length * size * .5f;
    }

    private static WorldCanvas Canvas(IPlanDrawSink sink, WorldPosition eye, WorldPosition focus, Vector3? up = null) => new(sink, ViewLens.Of(
        new(CameraPose.LookAt(eye, focus, up ?? Vector3.UnitY), 60, 16f / 9f, .1f, 5000, 10, 10, 1, TimeSpan.FromMilliseconds(2)), PlanViewport.Full(1920, 1080)), 1);

    /// <summary>A level line as cells of its area: the side it runs along, where it is on the other one, and how far it goes.</summary>
    private readonly record struct Level(bool AlongX, double At, double From, double To);

    /// <summary>One area's grid, looked at from so far above that nothing is cut off. The eye it is drawn for is the caller's.</summary>
    private sealed class Map
    {
        private readonly ShaperGrid grid;
        private readonly CellBox box;
        private readonly Sink sink = new();
        private readonly WorldCanvas canvas;
        private readonly Vector2 corner, x, z;
        private BlockGrid.Memory memory;

        public Map(CellBox box, ShaperGrid? grid = null)
        {
            this.box = box;
            this.grid = grid ?? ShaperGrid.Default;
            (Min, Max) = this.grid.Corners(box);
            var middle = new WorldPosition((Min.X + Max.X) / 2, Min.Y, (Min.Z + Max.Z) / 2);
            double up = 1000 + 4 * Math.Max(Max.X - Min.X, Max.Z - Min.Z) + (Max.Y - Min.Y);
            canvas = Canvas(sink, middle with { Y = Min.Y + up }, middle, Vector3.UnitZ);
            double y = Min.Y + this.grid.CellSize, side = Math.Max(Max.X - Min.X, Max.Z - Min.Z);
            canvas.ToScreen(Min with { Y = y }, out corner);
            canvas.ToScreen(new(Min.X + side, y, Min.Z), out x);
            canvas.ToScreen(new(Min.X, y, Min.Z + side), out z);
            float cells = (float)(side / this.grid.CellSize);
            (x, z) = ((x - corner) / cells, (z - corner) / cells);
        }

        public WorldPosition Min { get; }
        public WorldPosition Max { get; }

        public Map Draw(WorldPosition eye, bool walls = false)
        {
            sink.Lines.Clear();
            sink.Diamonds.Clear();
            BlockGrid.Draw(canvas, grid, box, eye, walls, snapToFace: false, ref memory);
            return this;
        }

        public int Lines => sink.Lines.Count;
        public int Count(Color color) => sink.Lines.Count(l => l.Color == color);
        public (Vector2, Vector2, Color)[] Drawn => [.. sink.Lines];

        /// <summary>The place of a pixel in cells from the area's low corner.</summary>
        private (double X, double Z) Cell(Vector2 pixel)
        {
            var d = pixel - corner;
            double det = (double)x.X * z.Y - (double)x.Y * z.X;
            return (Math.Round((d.X * z.Y - d.Y * z.X) / det, 1), Math.Round((x.X * d.Y - x.Y * d.X) / det, 1));
        }

        /// <summary>The level lines of a colour.</summary>
        public Level[] Levels(Color color) => [.. sink.Lines.Where(l => l.Color == color).Select(l =>
        {
            var (a, b) = (Cell(l.A), Cell(l.B));
            bool alongX = Math.Abs(a.X - b.X) > Math.Abs(a.Z - b.Z);
            return alongX ? new Level(true, a.Z, Math.Min(a.X, b.X), Math.Max(a.X, b.X)) : new Level(false, a.X, Math.Min(a.Z, b.Z), Math.Max(a.Z, b.Z));
        })];

        /// <summary>Where the lines of a colour are that run along one side.</summary>
        public double[] At(bool alongX, params Color[] colors) => [.. colors.SelectMany(Levels).Where(l => l.AlongX == alongX).Select(l => l.At).Order()];

        /// <summary>Where upright lines of a colour stand.</summary>
        public (double X, double Z)[] Uprights(Color color) => [.. sink.Lines.Where(l => l.Color == color).Select(l => Cell(l.A)).Select(p => (Math.Round(p.X), Math.Round(p.Z))).Order()];
    }

    private static CellBox Square(int across, int high) => new(-across / 2, 40, -across / 2, across, high, across);

    /// <summary>The camera behind a player in the area's middle, outside its corner, or 15 m over the grid at its near side.</summary>
    private static WorldPosition Eye(string where, Map map) => where switch
    {
        "middle" => new((map.Min.X + map.Max.X) / 2 - 2.5, map.Min.Y + 3.1, (map.Min.Z + map.Max.Z) / 2 - 4),
        "corner" => new(map.Min.X - 4, map.Min.Y + 3.1, map.Min.Z - 4),
        _ => new((map.Min.X + map.Max.X) / 2 - 8, map.Min.Y + 15.5, map.Min.Z - 6),
    };

    // ---- where it lies ----

    [Theory]
    [InlineData(4, false, 20.5)] // a click on the ground marks the ground's own cell: the grid lies on top of it
    [InlineData(4, true, 20)]    // it marked the cell above the ground: the grid lies under it
    [InlineData(1, false, 20.5)]
    [InlineData(1, true, 20)]
    public void The_grid_lies_on_the_surface_the_player_builds_on(int high, bool snapToFace, double level)
    {
        var sink = new Sink();
        var canvas = Canvas(sink, new(-3, 24, -4), new(1.5, 20, 1));
        BlockGrid.Memory memory = default;
        BlockGrid.Draw(canvas, ShaperGrid.Default, new CellBox(0, 40, 0, 6, high, 4), new(-3, 24, -4), walls: false, snapToFace, ref memory);

        Vector2 Pixel(double x, double y, double z) => canvas.ToScreen(new(x, y, z), out var p) ? p : throw new InvalidOperationException("not in the picture");
        Assert.Contains(sink.Lines, l => l.Color == Border && Vector2.Distance(l.A, Pixel(0, level, 0)) < .1f && Vector2.Distance(l.B, Pixel(3, level, 0)) < .1f);
        Assert.All(sink.Diamonds, d => Assert.True(Vector2.Distance(d.Middle, Pixel(1.5, level, 1)) < .1f));
        var post = Assert.Single(sink.Lines, l => l.Color == Post); // through the whole area
        Assert.True(Vector2.Distance(post.A, Pixel(1.5, 20, 1)) < .1f && Vector2.Distance(post.B, Pixel(1.5, 20 + high * .5, 1)) < .1f);
    }

    [Theory]
    [InlineData(1, new double[] { 0, 1 })] // the only block
    [InlineData(2, new double[] { 1 })]
    [InlineData(3, new double[] { 1, 2 })]
    [InlineData(4, new double[] { 2 })]
    [InlineData(10, new double[] { 5 })]
    [InlineData(11, new double[] { 5, 6 })]
    [InlineData(161, new double[] { 80, 81 })]
    public void The_middle_is_one_line_for_an_even_side_and_a_block_for_an_odd_one(int across, double[] gold)
    {
        var map = new Map(new CellBox(-7, 40, 3, across, 3, 4));
        map.Draw(Eye("corner", map));
        Assert.Equal(gold, map.At(false, Middle));
        Assert.Equal([2.0], map.At(true, Middle));
        Assert.All(map.Levels(Middle), l => Assert.Equal((0, l.AlongX ? across : 4), (l.From, l.To)));
    }

    public static TheoryData<CellBox, double, WorldPosition> Places => new()
    {
        { new(3, 40, 5, 11, 3, 6), .5, default },
        { new(-37, -9, -12, 11, 3, 6), .5, default },
        { new(-4, -2, -3, 7, 4, 5), 1, new(.3, -.7, 12.4) },
        { new(-20, 0, 9, 21, 7, 17), .25, new(-1000.1, 5, 2000.2) },
        { new(-1, 0, -1, 1, 1, 2), .5, default },
    };

    /// <summary>One line on every edge between two cells, all the way across: also below zero, with other cells and another origin.</summary>
    [Theory, MemberData(nameof(Places))]
    public void Every_square_of_a_small_area_is_a_cell(CellBox box, double cell, WorldPosition origin)
    {
        var map = new Map(box, new ShaperGrid(cell, origin));
        map.Draw(Eye("middle", map));
        Assert.Equal(Enumerable.Range(0, box.SizeZ + 1).Select(n => (double)n), map.At(true, Cells, Eighth, Border, Middle));
        Assert.Equal(Enumerable.Range(0, box.SizeX + 1).Select(n => (double)n), map.At(false, Cells, Eighth, Border, Middle));
        Assert.All(map.Levels(Cells), l => Assert.Equal((0, l.AlongX ? box.SizeX : box.SizeZ), (l.From, l.To)));
    }

    [Theory]
    [InlineData(20, new double[] { 2, 18 })]
    [InlineData(21, new double[] { 2, 19 })]
    [InlineData(40, new double[] { 4, 12, 28, 36 })]
    [InlineData(41, new double[] { 4, 12, 29, 37 })]
    public void Every_eighth_line_counts_from_the_middle_on_both_sides(int across, double[] stronger)
    {
        var map = new Map(Square(across, 4));
        map.Draw(Eye("middle", map));
        Assert.Equal(stronger, map.At(true, Eighth));
        Assert.Equal(stronger, map.At(false, Eighth));
    }

    // ---- a big area ----

    /// <summary>Squares too flat to tell apart melt into a sheet: single cells only near the eye, every 8th line farther, the
    /// border and the middle all the way.</summary>
    [Theory]
    [InlineData(81, "middle")]
    [InlineData(81, "corner")]
    [InlineData(81, "above")]
    [InlineData(161, "middle")]
    [InlineData(161, "corner")]
    [InlineData(161, "above")]
    [InlineData(1024, "middle")]
    public void Far_away_a_big_area_shows_fewer_lines(int across, string where)
    {
        var map = new Map(Square(across, 20));
        var eye = Eye(where, map);
        map.Draw(eye, walls: true);
        double up = eye.Y - map.Min.Y - .5, atX = (eye.X - map.Min.X) * 2, atZ = (eye.Z - map.Min.Z) * 2; // in cells
        foreach (var (color, square) in new[] { (Cells, .5), (Eighth, 4.0) })
        {
            var lines = map.Levels(color).Where(l => (l.At <= across / 2 ? across / 2 - l.At : l.At - (across + 1) / 2) % 64 != 0).ToArray(); // every 64th goes on farther
            Assert.NotEmpty(lines);
            double far = lines.Max(l => Math.Max(Math.Abs(l.At - (l.AlongX ? atZ : atX)), Math.Max(Math.Abs(l.From - (l.AlongX ? atX : atZ)), Math.Abs(l.To - (l.AlongX ? atX : atZ))))) / 2;
            Assert.True(up * square / (far * far) * 935 >= 2, $"squares of {square} m go on for {far} m: too flat to tell apart"); // 935 pixels a metre, a metre away
        }
        if (across == 161 && where == "middle") Assert.All(map.Levels(Eighth), l => Assert.Equal((0, across), (l.From, l.To))); // the border is within reach
        // Single blocks round the player's feet, or from the border nearest to them.
        double feetX = Math.Clamp(Math.Floor(atX), 0, across - 1), feetZ = Math.Clamp(Math.Floor(atZ), 0, across - 1);
        for (int n = 0; n < 16; n++)
        {
            Assert.Contains(feetX + n, map.At(false, Cells, Eighth, Border, Middle));
            Assert.Contains(feetZ + n, map.At(true, Cells, Eighth, Border, Middle));
        }
        Assert.All(map.Levels(Border).Concat(map.Levels(Middle)), l => Assert.Equal((0, across), (l.From, l.To)));
        Assert.Equal([0, across], map.At(true, Border));
        Assert.Equal([0, across], map.At(false, Border));
    }

    /// <summary>From high up single cells would be a sheet too, wherever one looks: they fade out as a whole.</summary>
    [Fact]
    public void Single_cells_fade_out_with_height()
    {
        var map = new Map(Square(81, 10));
        WorldPosition Up(double metres) => new(0, map.Min.Y + .5 + metres, 0);
        Assert.NotEmpty(map.Draw(Up(55)).Levels(Cells));
        map.Draw(Up(75));
        Assert.Empty(map.Levels(Cells)); // weaker
        Assert.True(map.Lines > 100);
        map.Draw(Up(95));
        Assert.Equal(16, map.Count(Eighth)); // 4 on each side of the middle, both ways, and nothing between them
        Assert.Equal(16 + 4 + 4 + 1, map.Lines);
    }

    /// <summary>A layer's edge goes along with the player, but not to and fro with one step.</summary>
    [Fact]
    public void Lines_do_not_flicker_when_the_player_steps_to_and_fro()
    {
        for (double x = -10; x < 10; x += .37)
        {
            var map = new Map(Square(161, 20));
            WorldPosition here = new(x, map.Min.Y + 3.1, 1.3 * x), there = new(x + .6, map.Min.Y + 3.1, 1.3 * x - .6);
            map.Draw(here);
            var seen = map.Draw(there).Drawn;
            Assert.Equal(seen, map.Draw(here).Drawn);
            Assert.Equal(seen, map.Draw(there).Drawn);
        }
        var walk = new Map(Square(161, 20));
        var start = walk.Draw(new(-20, walk.Min.Y + 3.1, 0)).Drawn;
        Assert.NotEqual(start, walk.Draw(new(-10, walk.Min.Y + 3.1, 0)).Drawn);
    }

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(1, 5000, 2)]
    [InlineData(5000, 1, 3)]
    [InlineData(16, 10, 16)]
    [InlineData(35, 60, 35)]
    [InlineData(81, 30, 81)]
    [InlineData(109, 60, 109)]
    [InlineData(161, 20, 161)]
    [InlineData(1024, 1024, 1024)]
    [InlineData(10_001, 500, 10_000)]
    public void It_is_never_more_than_400_lines(int x, int y, int z)
    {
        var map = new Map(new CellBox(-x / 2, 40, -z / 2, x, y, z));
        foreach (double up in new[] { .6, 3.1, 8, 15.5, 40, 57, 80, 150, 250 }) // inside the area every wall draws
        foreach (double at in new[] { -.6, -.3, 0, .2, .5 })
        {
            map.Draw(new((map.Max.X - map.Min.X) * at, map.Min.Y + up, (map.Max.Z - map.Min.Z) * at * .9), walls: true);
            Assert.InRange(map.Lines, 7, 400);
        }
        for (double at = -.7; at < .7; at += .001) // and while the player walks through it
            Assert.InRange(map.Draw(new((map.Max.X - map.Min.X) * at, map.Min.Y + 30, (map.Max.Z - map.Min.Z) * at), walls: true).Lines, 7, 400);
    }

    // ---- the walls ----

    [Theory]
    [InlineData(-5, -5, "N E")] // north is +z, east +x
    [InlineData(15, 15, "S W")]
    [InlineData(15, -5, "N W")]
    [InlineData(-5, 5, "N E S")]
    [InlineData(5, 5, "N E S W")] // inside
    public void Only_the_walls_behind_the_area_draw(double eyeX, double eyeZ, string walls)
    {
        var map = new Map(new CellBox(0, 0, 0, 20, 6, 20));
        map.Draw(new(eyeX, 2, eyeZ), walls: true);
        var middles = walls.Split(' ').Select(w => w switch { "N" => (10.0, 20.0), "E" => (20.0, 10.0), "S" => (10.0, 0.0), _ => (0.0, 10.0) }).Order();
        Assert.Equal(middles, map.Uprights(WallMiddle));
        Assert.Equal(0, map.Draw(new(eyeX, 2, eyeZ)).Count(WallMiddle));
    }

    [Fact]
    public void A_wall_has_the_squares_of_the_level_grid_and_a_big_one_only_every_eighth_line()
    {
        var small = new Map(new CellBox(0, 0, 0, 5, 4, 1)); // an odd side and one of a single block
        small.Draw(new(1, 1, -5), walls: true);             // only the north wall and the two beside it
        Assert.Equal([(1, 1), (4, 1)], small.Uprights(Wall).Where(p => p.X is 1 or 4)); // between the edges and the middle block
        Assert.Equal(2 + 3 * 2, small.Count(Wall));         // and two level lines on each: the first is the grid itself, the last the edge
        Assert.Equal(2 + 2 * 2, small.Count(WallMiddle));

        var big = new Map(Square(81, 30));
        big.Draw(Eye("corner", big), walls: true);
        Assert.Equal(0, big.Count(Wall));
        Assert.Equal(2 * (8 + 3), big.Count(WallEighth));
    }

    [Fact]
    public void Out_of_the_mode_it_stays_within_64_m_of_the_area()
    {
        var box = new CellBox(0, 0, 0, 40, 20, 40); // 20 × 10 × 20 m
        Assert.True(BlockGrid.Near(new(10, 5, 10), ShaperGrid.Default, box));
        Assert.True(BlockGrid.Near(new(84, 5, 10), ShaperGrid.Default, box));
        Assert.False(BlockGrid.Near(new(84.1, 5, 10), ShaperGrid.Default, box));
        Assert.False(BlockGrid.Near(new(60, 60, 60), ShaperGrid.Default, box));
    }

    // ---- the next corner's ghost ----

    private static readonly WorldPosition GhostEye = new(-6, 12, -6);

    private static Sink Ghost(AimDrawer drawer, AimToolState tool, CellPos aim, bool grid = true, long now = 1000)
    {
        var sink = new Sink();
        bool corner = tool.Kind == AimToolKind.Corners;
        drawer.DrawWorld(Canvas(sink, GhostEye, new(2, 1, 2)), new AimFrame(now, ShaperGrid.Default, new ShaperTarget(aim, false, null), tool,
            new ShaperSelectionState(1, null, corner ? new CellPos(0, 0, 0) : null, null, 0), false, false, false, 0, 0, null, 0, null,
            ShowBlockGrid: grid, Eye: GhostEye));
        return sink;
    }

    [Theory]
    [InlineData(AreaForm.Box, true)]
    [InlineData(AreaForm.Ellipsoid, true)]
    [InlineData(AreaForm.Cylinder, true)]
    [InlineData(AreaForm.Sphere, false)] // its first corner is its middle
    public void The_ghost_of_an_area_between_two_corners_has_the_grid(AreaForm form, bool has)
    {
        var tool = new AimToolState(AimToolKind.Corners, Area: form);
        var with = Ghost(new(), tool, new(5, 2, 5));
        Assert.Equal(has, with.Lines.Any(l => l.Color == Middle));
        if (!has) Assert.Equal(Ghost(new(), tool, new(5, 2, 5), grid: false).Lines, with.Lines);
        Assert.DoesNotContain(Ghost(new(), tool, new(5, 2, 5), grid: false).Lines, l => l.Color == Middle);
    }

    [Fact]
    public void An_outline_or_a_curve_being_drawn_has_no_grid()
    {
        foreach (var tool in new[] { new AimToolState(AimToolKind.Outline, Area: AreaForm.Outline, Points: [new(0, 0, 0), new(4, 0, 0)]), new(AimToolKind.Curve, Area: AreaForm.Curve) })
            Assert.DoesNotContain(Ghost(new(), tool, new(4, 0, 4)).Lines, l => l.Color == Middle);
    }

    /// <summary>The ghost's box glides after the aim; the grid shows the cells a click takes now.</summary>
    [Fact]
    public void The_ghosts_grid_is_on_the_aimed_cells_at_once()
    {
        var drawer = new AimDrawer();
        var tool = new AimToolState(AimToolKind.Corners, Area: AreaForm.Box);
        Ghost(drawer, tool, new(2, 1, 2));
        var jumped = Ghost(drawer, tool, new(8, 1, 8), now: 1010);
        Assert.Equal(4, jumped.Lines.Count(l => l.Color == Middle)); // 9 × 9 blocks
        Canvas(new Sink(), GhostEye, new(2, 1, 2)).ToScreen(new(2.25, .5, 2.25), out var middle);
        Assert.Contains(jumped.Diamonds, d => d.Color == TargetLook.Gold && Vector2.Distance(d.Middle, middle) < .1f);
    }

    /// <summary>The area's grid and the ghost's never show together: while only one corner is set, there is no area.</summary>
    [Fact]
    public void While_the_next_corner_is_aimed_there_is_no_area_with_a_grid_of_its_own()
    {
        foreach (var form in new[] { AreaForm.Box, AreaForm.Ellipsoid, AreaForm.Cylinder, AreaForm.Sphere })
        {
            var state = new PlayerShaperState(new EntityId(1)) { Area = form };
            Action[] clicks = [() => state.SetPos2(new(4, 2, 4)), () => state.SetPos1(new(0, 0, 0)), () => state.SetPos1(new(1, 0, 1)), () => state.SetPos2(new(9, 3, 9)),
                () => state.SetCorners(new(50, 0, 50), null, null), () => state.Area = AreaForm.Cylinder, () => state.SetPos2(new(60, 3, 60)), state.FitCorners, state.ClearSelection];
            int ghosts = 0, areas = 0;
            foreach (var click in clicks)
            {
                click();
                var now = state.Snapshot();
                bool ghost = AimRules.OneCorner(now, null, .5);
                Assert.False(ghost && now.Selection is not null);
                ghosts += ghost ? 1 : 0;
                areas += now.Selection is null ? 0 : 1;
            }
            Assert.True(ghosts > 0 && areas > 0);
        }
    }

    // ---- cost ----

    [Fact]
    public void Drawing_it_makes_no_garbage()
    {
        var sink = new Sink();
        var box = Square(161, 20);
        var eye = new WorldPosition(-3, 23, -4);
        var canvas = Canvas(sink, eye, new(0, 20.5, 1));
        BlockGrid.Memory memory = default;
        void Walk(int frames)
        {
            for (int i = 0; i < frames; i++)
            {
                sink.Lines.Clear();
                sink.Diamonds.Clear();
                BlockGrid.Draw(canvas, ShaperGrid.Default, box, eye with { X = i * .3 }, walls: true, snapToFace: false, ref memory);
            }
        }
        Walk(40);
        Assert.True(sink.Lines.Count > 50);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Walk(100);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
