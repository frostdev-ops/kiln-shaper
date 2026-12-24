using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.PlanView;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Pure geometry, step/budget/hysteresis rules, wall visibility, corner ghosts and zero-allocation drawing of
/// <see cref="BlockGrid"/>.</summary>
public sealed class BlockGridTests
{
    private static readonly ShaperGrid Grid = ShaperGrid.Default; // 0.5 m cells at origin

    private static CameraVisualSnapshot Camera(WorldPosition eye, WorldPosition focus, Vector3? up = null) =>
        new(CameraPose.LookAt(eye, focus, up ?? Vector3.UnitY), 60, 16f / 9f, .1f, 5000, 10, 10, 1, TimeSpan.FromMilliseconds(2));

    private static WorldCanvas Canvas(IPlanDrawSink sink, WorldPosition eye, WorldPosition focus, Vector3? up = null) =>
        new(sink, ViewLens.Of(Camera(eye, focus, up), PlanViewport.Full(1920, 1080)), 1);

    private sealed class RecordingSink : IPlanDrawSink
    {
        public readonly List<(Vector2 A, Vector2 B, Color Color, float Thickness)> Lines = [];
        public readonly List<(Vector2[] Points, Color Color)> Polygons = [];
        public void Line(Vector2 a, Vector2 b, Color color, float thickness = 1.5f) => Lines.Add((a, b, color, thickness));
        public void Rect(float x0, float y0, float x1, float y1, Color color, float thickness = 1.5f, float rounding = 0) { }
        public void FillRect(float x0, float y0, float x1, float y1, Color color, float rounding = 0) { }
        public void FillPolygon(ReadOnlySpan<Vector2> points, Color color) => Polygons.Add((points.ToArray(), color));
        public void Circle(float x, float y, float radius, Color color, float thickness = 1.5f, int segments = 24) { }
        public void FillCircle(float x, float y, float radius, Color color, int segments = 20) { }
        public void Text(float x, float y, string text, Color color, float size, TextAlign align = TextAlign.Left, TextStyle style = TextStyle.Shadow, bool middle = false) { }
        public float MeasureTextWidth(string text, float size) => text.Length * size * .5f;
    }

    private sealed class SilentSink : IPlanDrawSink
    {
        public int Lines, Polygons;
        public void Line(Vector2 a, Vector2 b, Color color, float thickness = 1.5f) => Lines++;
        public void Rect(float x0, float y0, float x1, float y1, Color color, float thickness = 1.5f, float rounding = 0) { }
        public void FillRect(float x0, float y0, float x1, float y1, Color color, float rounding = 0) { }
        public void FillPolygon(ReadOnlySpan<Vector2> points, Color color) => Polygons++;
        public void Circle(float x, float y, float radius, Color color, float thickness = 1.5f, int segments = 24) { }
        public void FillCircle(float x, float y, float radius, Color color, int segments = 20) { }
        public void Text(float x, float y, string text, Color color, float size, TextAlign align = TextAlign.Left, TextStyle style = TextStyle.Shadow, bool middle = false) { }
        public float MeasureTextWidth(string text, float size) => 0;
    }

    // ---- level height ----

    [Fact]
    public void Level_height_sits_on_top_of_the_lowest_layer_or_at_min_with_SnapToFace_and_never_above_top()
    {
        var box = new CellBox(0, 40, 0, 6, 4, 6); // Y: 20.0 .. 22.0
        var (min, max) = Grid.Corners(box);
        Assert.Equal(20.5, BlockGrid.LevelY(min, max, Grid.CellSize, snapToFace: false), 6);
        Assert.Equal(20.0, BlockGrid.LevelY(min, max, Grid.CellSize, snapToFace: true), 6);
        Assert.Equal(1, BlockGrid.LevelOffset(4, snapToFace: false));
        Assert.Equal(0, BlockGrid.LevelOffset(4, snapToFace: true));

        // 1-cell-high area: still min.Y + CellSize (= max.Y) without SnapToFace, min.Y with SnapToFace
        var flat = new CellBox(0, 39, 0, 8, 1, 8); // Y: 19.5 .. 20.0
        var (fMin, fMax) = Grid.Corners(flat);
        Assert.Equal(20.0, BlockGrid.LevelY(fMin, fMax, Grid.CellSize, snapToFace: false), 6);
        Assert.Equal(19.5, BlockGrid.LevelY(fMin, fMax, Grid.CellSize, snapToFace: true), 6);

        // Degenerate box shorter than a cell: clamped to max.Y
        Assert.Equal(10.2, BlockGrid.LevelY(new(0, 10.0, 0), new(1, 10.2, 1), 0.5, snapToFace: false), 6);
    }

    // ---- middle lines (even, odd, 1 and 2 cells) ----

    [Theory]
    [InlineData(1, 0, 1)]
    [InlineData(2, 1, 1)]
    [InlineData(3, 1, 2)]
    [InlineData(4, 2, 2)]
    [InlineData(5, 2, 3)]
    [InlineData(10, 5, 5)]
    [InlineData(11, 5, 6)]
    public void Middle_offsets_give_one_line_for_even_sizes_and_both_sides_of_the_middle_cell_for_odd(int size, int low, int high)
    {
        Assert.Equal((low, high), BlockGrid.Middle(size));
    }

    [Theory]
    [InlineData(1, 1, 4)] // 2 X gold + 2 Z gold = 4 gold lines forming the single block's square
    [InlineData(2, 2, 2)] // 1 X gold + 1 Z gold
    [InlineData(3, 3, 4)] // 2 X gold + 2 Z gold
    [InlineData(4, 4, 2)]
    [InlineData(2, 3, 3)] // 1 X gold + 2 Z gold
    [InlineData(1, 4, 3)] // 2 X gold + 1 Z gold
    public void Drawn_middle_lines_and_centre_post_match_even_and_odd_rules(int sx, int sz, int expectedGoldMiddleLines)
    {
        var box = new CellBox(0, 0, 0, sx, 3, sz);
        var (min, max) = Grid.Corners(box);
        var focus = new WorldPosition((min.X + max.X) / 2, (min.Y + max.Y) / 2, (min.Z + max.Z) / 2);
        var eye = new WorldPosition(focus.X - 6, focus.Y + 8, focus.Z - 6);
        var sink = new RecordingSink();
        var canvas = Canvas(sink, eye, focus);

        int step = BlockGrid.Draw(canvas, Grid, box, eye, walls: false, snapToFace: false);

        Assert.Equal(1, step);
        Assert.Equal(BlockGrid.LineCount(box, 1, WallSides.None, snapToFace: false), sink.Lines.Count);
        Assert.Equal(expectedGoldMiddleLines, sink.Lines.Count(l => l.Color == TargetLook.Fade(TargetLook.Gold, TargetLook.GridMiddleAlpha)));
        Assert.Equal(1, sink.Lines.Count(l => l.Color == TargetLook.Fade(TargetLook.Gold, TargetLook.GridPostAlpha)));
        // Diamond marker at exact geometric middle on the level grid (rim + fill)
        Assert.Contains(sink.Polygons, p => p.Color == TargetLook.Gold);
        Assert.True(canvas.ToScreen(new((min.X + max.X) / 2, BlockGrid.LevelY(min, max, Grid.CellSize, false), (min.Z + max.Z) / 2), out var midPx));
        var diamond = sink.Polygons.First(p => p.Color == TargetLook.Gold).Points;
        var avg = new Vector2(diamond.Average(p => p.X), diamond.Average(p => p.Y));
        Assert.True(Vector2.Distance(midPx, avg) < 0.1f, $"diamond at {avg}, expected {midPx}");
    }

    // ---- symmetry & every 8th cell ----

    [Theory]
    [InlineData(5, 1)]
    [InlineData(6, 1)]
    [InlineData(10, 2)]
    [InlineData(11, 2)]
    [InlineData(18, 2)]
    [InlineData(19, 2)]
    [InlineData(20, 1)]
    [InlineData(21, 1)]
    [InlineData(24, 4)]
    [InlineData(25, 4)]
    public void Level_grid_is_symmetrical_around_the_middle_for_any_size_and_step(int size, int wantStep)
    {
        var box = new CellBox(0, 0, 0, size, 2, size);
        var (min, max) = Grid.Corners(box);
        // Pick an eye distance strictly above the box so DistanceToBox == d and the whole box fits in view.
        double d = wantStep == 1 ? 25 : wantStep * 45;
        var focus = new WorldPosition((min.X + max.X) / 2, 0.5, (min.Z + max.Z) / 2);
        var eye = new WorldPosition(focus.X, max.Y + d, focus.Z);
        var sink = new RecordingSink();
        var canvas = Canvas(sink, eye, focus, Vector3.UnitZ);

        int step = BlockGrid.Draw(canvas, Grid, box, eye, walls: false, snapToFace: false);
        Assert.Equal(wantStep, step);

        // Verify symmetry along X and Z: every line's midpoint reflected across the box centre matches another drawn line of the same colour.
        var levelLines = sink.Lines.Where(l => l.Color != TargetLook.Fade(TargetLook.Gold, TargetLook.GridPostAlpha)).ToArray();
        Assert.True(canvas.ToScreen(focus, out var cPx));
        foreach (var line in levelLines)
        {
            var mid = (line.A + line.B) * 0.5f;
            var mirrored = new Vector2(2 * cPx.X - mid.X, 2 * cPx.Y - mid.Y);
            Assert.Contains(levelLines, other =>
                other.Color == line.Color && Vector2.Distance((other.A + other.B) * 0.5f, mirrored) < 1.5f);
        }
    }

    [Theory]
    [InlineData(20, 1, 4)] // even: dist 8 on both sides along X (2 lines) and Z (2 lines) = 4 major lines
    [InlineData(21, 1, 4)] // odd: dist 8 outward from middle lane edges -> 2 on X + 2 on Z = 4 major lines
    [InlineData(20, 2, 4)] // step 2 still lands on dist 8
    [InlineData(20, 4, 4)] // step 4 still lands on dist 8
    [InlineData(20, 8, 0)] // step 8+: NO stronger lines
    [InlineData(40, 8, 0)] // step 8+: NO stronger lines even when dist 16 exists
    public void Every_eighth_cell_from_middle_is_stronger_and_disabled_at_step_8_or_more(int size, int wantStep, int expectedMajor)
    {
        var box = new CellBox(0, 0, 0, size, 1, size);
        var (min, max) = Grid.Corners(box);
        double d = wantStep == 1 ? 25 : wantStep * 45;
        var focus = new WorldPosition((min.X + max.X) / 2, 0.5, (min.Z + max.Z) / 2);
        var eye = new WorldPosition(focus.X, max.Y + d, focus.Z);
        var sink = new RecordingSink();
        int step = BlockGrid.Draw(Canvas(sink, eye, focus, Vector3.UnitZ), Grid, box, eye, walls: false, snapToFace: false);

        Assert.Equal(wantStep, step);
        Assert.Equal(expectedMajor, sink.Lines.Count(l => l.Color == TargetLook.Fade(TargetLook.GridBlue, TargetLook.GridMajorAlpha)));
    }

    // ---- step limits, huge area, far area, 400-line cap, hysteresis ----

    [Fact]
    public void Step_grows_for_distance_and_uses_hysteresis_so_it_does_not_flicker()
    {
        var box = new CellBox(0, 0, 0, 8, 4, 8);
        Assert.Equal(1, BlockGrid.Step(box, 0.5, 0, walls: true, snapToFace: false));
        Assert.Equal(1, BlockGrid.Step(box, 0.5, 60, walls: true, snapToFace: false));
        Assert.Equal(2, BlockGrid.Step(box, 0.5, 61, walls: true, snapToFace: false));
        Assert.Equal(2, BlockGrid.Step(box, 0.5, 120, walls: true, snapToFace: false));
        Assert.Equal(4, BlockGrid.Step(box, 0.5, 121, walls: true, snapToFace: false));
        Assert.Equal(8, BlockGrid.Step(box, 0.5, 250, walls: true, snapToFace: false));

        // Hysteresis around the 60 m boundary (15 % margin -> stays at step 2 until <= 51 m)
        var mem = new BlockGrid.StepMemory();
        Assert.Equal(1, mem.Next(box, 0.5, 58, walls: true, snapToFace: false));
        Assert.Equal(2, mem.Next(box, 0.5, 61, walls: true, snapToFace: false));
        Assert.Equal(2, mem.Next(box, 0.5, 59, walls: true, snapToFace: false));
        Assert.Equal(2, mem.Next(box, 0.5, 52, walls: true, snapToFace: false));
        Assert.Equal(1, mem.Next(box, 0.5, 50, walls: true, snapToFace: false));
    }

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(2, 2, 2)]
    [InlineData(16, 10, 16)]
    [InlineData(64, 20, 64)]
    [InlineData(120, 40, 120)]
    [InlineData(500, 100, 500)]
    [InlineData(10_000, 500, 10_000)]
    [InlineData(1_000_000, 1_000_000, 1_000_000)]
    [InlineData(1, 5000, 1)]
    [InlineData(5000, 1, 2)]
    public void Total_lines_never_exceed_400_for_any_size_inside_or_outside(int sx, int sy, int sz)
    {
        var box = new CellBox(0, 0, 0, sx, sy, sz);
        foreach (bool walls in new[] { false, true })
        foreach (bool snap in new[] { false, true })
        {
            int step = BlockGrid.Step(box, 0.5, 0, walls, snap);
            Assert.True(step >= 1 && (step & (step - 1)) == 0, $"step {step} must be power of two");
            int countAll = BlockGrid.LineCount(box, step, walls ? WallSides.All : WallSides.None, snap);
            Assert.True(countAll <= TargetLook.GridMaxLines, $"{sx}x{sy}x{sz} walls={walls} snap={snap} step={step}: {countAll} > {TargetLook.GridMaxLines}");

            // Step/2 would exceed the cap whenever step > 1 at distance 0
            if (step > 1)
                Assert.True(BlockGrid.LineCount(box, step >> 1, walls ? WallSides.All : WallSides.None, snap) > TargetLook.GridMaxLines);
        }

        // Also verify actual Draw emits at most 400 lines with the eye inside (all 4 walls visible)
        var (min, max) = Grid.Corners(box);
        var inside = new WorldPosition((min.X + max.X) / 2, (min.Y + max.Y) / 2, (min.Z + max.Z) / 2);
        var sink = new SilentSink();
        BlockGrid.Draw(Canvas(sink, inside, new(inside.X + 5, inside.Y, inside.Z + 5)), Grid, box, inside, walls: true, snapToFace: false);
        Assert.True(sink.Lines <= TargetLook.GridMaxLines, $"drawn {sink.Lines} lines for {sx}x{sy}x{sz}");
    }

    // ---- wall visibility & distance ----

    [Fact]
    public void Far_walls_depend_on_eye_position_including_all_four_when_eye_is_inside()
    {
        var min = new WorldPosition(0, 0, 0);
        var max = new WorldPosition(10, 5, 10);

        Assert.Equal(WallSides.East | WallSides.South, BlockGrid.VisibleWalls(new(-5, 2, -5), min, max));
        Assert.Equal(WallSides.West | WallSides.North, BlockGrid.VisibleWalls(new(15, 2, 15), min, max));
        Assert.Equal(WallSides.West | WallSides.South, BlockGrid.VisibleWalls(new(15, 2, -5), min, max));
        Assert.Equal(WallSides.East | WallSides.North, BlockGrid.VisibleWalls(new(-5, 2, 15), min, max));
        Assert.Equal(WallSides.East | WallSides.North | WallSides.South, BlockGrid.VisibleWalls(new(-5, 2, 5), min, max));
        Assert.Equal(WallSides.All, BlockGrid.VisibleWalls(new(5, 2, 5), min, max)); // eye inside!
        Assert.Equal(WallSides.East | WallSides.South, BlockGrid.VisibleWalls(new(0, 2, 0), min, max)); // on min corner: only far sides
    }

    [Fact]
    public void Drawn_walls_only_appear_when_enabled_and_include_faint_gold_middle_lines()
    {
        var box = new CellBox(0, 0, 0, 6, 4, 6);
        var (min, max) = Grid.Corners(box);
        var focus = new WorldPosition((min.X + max.X) / 2, (min.Y + max.Y) / 2, (min.Z + max.Z) / 2);
        var eye = new WorldPosition(-5, 3, -5); // East + South visible (2 far walls)

        var withoutWalls = new RecordingSink();
        BlockGrid.Draw(Canvas(withoutWalls, eye, focus), Grid, box, eye, walls: false, snapToFace: false);
        var withWalls = new RecordingSink();
        BlockGrid.Draw(Canvas(withWalls, eye, focus), Grid, box, eye, walls: true, snapToFace: false);

        var wallBlue = TargetLook.Fade(TargetLook.GridBlue, TargetLook.GridWallAlpha);
        var wallGold = TargetLook.Fade(TargetLook.Gold, TargetLook.GridWallMiddleAlpha);
        Assert.DoesNotContain(withoutWalls.Lines, l => l.Color == wallBlue || l.Color == wallGold);
        Assert.Contains(withWalls.Lines, l => l.Color == wallBlue);
        // 2 visible walls, even width 6 -> 1 upright faint-gold middle line on each wall = 2
        Assert.Equal(2, withWalls.Lines.Count(l => l.Color == wallGold));
        Assert.Equal(BlockGrid.LineCount(box, 1, WallSides.East | WallSides.South, snapToFace: false), withWalls.Lines.Count);
    }

    [Fact]
    public void Out_of_mode_range_uses_distance_to_nearest_point_of_the_box()
    {
        var min = new WorldPosition(0, 0, 0);
        var max = new WorldPosition(20, 10, 20);
        Assert.True(BlockGrid.InOutOfModeRange(new(10, 5, 10), min, max));   // inside
        Assert.True(BlockGrid.InOutOfModeRange(new(84, 5, 10), min, max));   // 64 m from east wall
        Assert.False(BlockGrid.InOutOfModeRange(new(84.1, 5, 10), min, max)); // 64.1 m from east wall
        Assert.False(BlockGrid.InOutOfModeRange(new(double.NaN, 0, 0), min, max));
    }

    // ---- corner ghost (real cells, not Ball / Outline / Curve) ----

    [Theory]
    [InlineData(AreaForm.Box, true)]
    [InlineData(AreaForm.Ellipsoid, true)]
    [InlineData(AreaForm.Cylinder, true)]
    [InlineData(AreaForm.Sphere, false)]
    public void Corner_ghost_draws_grid_only_for_box_oval_and_cylinder_on_real_cells(AreaForm form, bool expectsGrid)
    {
        var eye = new WorldPosition(-6, 10, -6);
        var focus = new WorldPosition(2, 1, 2);
        var selection = new ShaperSelectionState(1, null, new CellPos(0, 0, 0), null, 0);
        var target = new ShaperTarget(new CellPos(5, 2, 5), false, null);
        var tool = new AimToolState(AimToolKind.Corners, Area: form);

        var off = new RecordingSink();
        new AimDrawer().DrawWorld(Canvas(off, eye, focus), new AimFrame(1000, Grid, target, tool, selection,
            false, false, false, 0, 0, null, 0, null, ShowArea: true, ShowBlockGrid: false, SnapToFace: false, Eye: eye));

        var on = new RecordingSink();
        new AimDrawer().DrawWorld(Canvas(on, eye, focus), new AimFrame(1000, Grid, target, tool, selection,
            false, false, false, 0, 0, null, 0, null, ShowArea: true, ShowBlockGrid: true, SnapToFace: false, Eye: eye));

        var gridGold = TargetLook.Fade(TargetLook.Gold, TargetLook.GridMiddleAlpha);
        if (expectsGrid)
        {
            Assert.True(on.Lines.Count > off.Lines.Count);
            Assert.Contains(on.Lines, l => l.Color == gridGold);
        }
        else
        {
            Assert.Equal(off.Lines.Count, on.Lines.Count);
            Assert.DoesNotContain(on.Lines, l => l.Color == gridGold);
        }
    }

    [Fact]
    public void Corner_ghost_draws_the_grid_on_the_real_cells_not_the_eased_box()
    {
        var eye = new WorldPosition(-6, 12, -6);
        var focus = new WorldPosition(3, 1, 3);
        var selection = new ShaperSelectionState(1, null, new CellPos(0, 0, 0), null, 0);
        var tool = new AimToolState(AimToolKind.Corners, Area: AreaForm.Box);
        var drawer = new AimDrawer();

        // Frame 1 at (2, 1, 2), then frame 2 (10 ms later) jumps aim to (8, 1, 8): the ghost box eases slowly,
        // while the block grid must immediately match the real 9 x 2 x 9 box!
        var warmup = new RecordingSink();
        drawer.DrawWorld(Canvas(warmup, eye, focus), new AimFrame(1000, Grid, new ShaperTarget(new CellPos(2, 1, 2), false, null), tool, selection,
            false, false, false, 0, 0, null, 0, null, ShowArea: true, ShowBlockGrid: true, SnapToFace: false, Eye: eye));

        var jumped = new RecordingSink();
        drawer.DrawWorld(Canvas(jumped, eye, focus), new AimFrame(1010, Grid, new ShaperTarget(new CellPos(8, 1, 8), false, null), tool, selection,
            false, false, false, 0, 0, null, 0, null, ShowArea: true, ShowBlockGrid: true, SnapToFace: false, Eye: eye));

        var gridGold = TargetLook.Fade(TargetLook.Gold, TargetLook.GridMiddleAlpha);
        // Real box 0..8 is 9 x 2 x 9 (odd -> 4 gold middle lines)
        Assert.Equal(4, jumped.Lines.Count(l => l.Color == gridGold));
        var realBox = CellBox.FromCorners(new CellPos(0, 0, 0), new CellPos(8, 1, 8));
        var (min, max) = Grid.Corners(realBox);
        var canvas = Canvas(new SilentSink(), eye, focus);
        Assert.True(canvas.ToScreen(new((min.X + max.X) / 2, BlockGrid.LevelY(min, max, Grid.CellSize, false), (min.Z + max.Z) / 2), out var expectedDiamond));
        var diamond = jumped.Polygons.First(p => p.Color == TargetLook.Gold).Points;
        var avg = new Vector2(diamond.Average(p => p.X), diamond.Average(p => p.Y));
        Assert.True(Vector2.Distance(expectedDiamond, avg) < 0.1f, $"diamond at {avg}, expected real centre {expectedDiamond}");
    }

    [Fact]
    public void Outline_ghost_and_curve_tool_do_not_draw_the_block_grid()
    {
        var eye = new WorldPosition(-6, 12, -6);
        var focus = new WorldPosition(2, 1, 2);
        var emptySel = new ShaperSelectionState(0, null, null, null, 0);
        var target = new ShaperTarget(new CellPos(4, 0, 4), false, null);
        var gridGold = TargetLook.Fade(TargetLook.Gold, TargetLook.GridMiddleAlpha);

        var outline = new RecordingSink();
        new AimDrawer().DrawWorld(Canvas(outline, eye, focus), new AimFrame(1000, Grid, target,
            new AimToolState(AimToolKind.Outline, Area: AreaForm.Outline, Points: [new(0, 0, 0), new(4, 0, 0)]), emptySel,
            false, false, false, 0, 0, null, 0, null, ShowArea: true, ShowBlockGrid: true, SnapToFace: false, Eye: eye));
        Assert.DoesNotContain(outline.Lines, l => l.Color == gridGold);

        var curve = new RecordingSink();
        new AimDrawer().DrawWorld(Canvas(curve, eye, focus), new AimFrame(1000, Grid, target,
            new AimToolState(AimToolKind.Curve, Area: AreaForm.Curve), emptySel,
            false, false, false, 0, 0, null, 0, null, ShowArea: true, ShowBlockGrid: true, SnapToFace: false, Eye: eye));
        Assert.DoesNotContain(curve.Lines, l => l.Color == gridGold);
    }

    // ---- zero allocations ----

    [Fact]
    public void Drawing_the_block_grid_allocates_zero_bytes()
    {
        var box = new CellBox(-8, 0, -8, 17, 8, 17);
        var eye = new WorldPosition(-12, 8, -12);
        var focus = new WorldPosition(0, 2, 0);
        var sink = new SilentSink();
        var canvas = Canvas(sink, eye, focus);
        var mem = new BlockGrid.StepMemory();

        for (int i = 0; i < 20; i++) BlockGrid.Draw(canvas, Grid, box, eye, walls: true, snapToFace: false, ref mem);
        Assert.True(sink.Lines > 0);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) BlockGrid.Draw(canvas, Grid, box, eye, walls: true, snapToFace: false, ref mem);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
    }
}
