using KilnShaper.Core;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Core.Selections;
using Xunit;

namespace KilnShaper.Core.Tests.Kernels;

/// <summary>The Wedge (HTR and Wulfhram, 12-21): a right-triangle prism, full height at the rear, nothing at the low side.</summary>
public class WedgeTests
{
    private const byte Stone = 7, Planks = 200;

    private static List<CellChange> Make(Generation g, byte material = Stone, CellVolume? volume = null)
    {
        var v = volume ?? new CellVolume(g.Bounds);
        return ShapeOperations.Generate(v, Selection.Cuboid(g.Bounds), CellMask.All, new SinglePattern(KilnCell(material)), g);
    }

    private static Cell KilnCell(byte material) => material >= 128 ? Cell.Of(material, 0) : Cell.Of(material);

    /// <summary>Whole cells per column, counted from the low side (stepped, as building blocks get).</summary>
    private static int[] Steps(Generation g, Face low)
    {
        var b = g.Bounds;
        bool alongX = low is Face.West or Face.East;
        int run = alongX ? b.SizeX : b.SizeZ;
        var heights = new int[run];
        for (int i = 0; i < run; i++)
        {
            int along = low is Face.West or Face.North ? i : run - 1 - i;
            var at = alongX ? new CellPos(b.X + along, 0, b.Z) : new CellPos(b.X, 0, b.Z + along);
            for (int y = 0; y < b.SizeY; y++) if (g.Contains(at with { Y = b.Y + y })) heights[i]++;
        }
        return heights;
    }

    [Theory]
    [InlineData(Face.West)]
    [InlineData(Face.East)]
    [InlineData(Face.North)]
    [InlineData(Face.South)]
    public void Each_facing_is_low_on_that_side_and_full_at_the_rear(Face low)
    {
        var g = Generation.Wedge(new CellBox(10, 5, -3, 4, 4, 4), low);
        Assert.Equal(GenerateKind.Wedge, g.Kind);
        Assert.Equal(low, g.WedgeLow);
        Assert.Equal([1, 2, 3, 4], Steps(g, low));
        // Full width across: every cell across a column is the same.
        var b = g.Bounds;
        for (int x = 0; x < 4; x++) for (int y = 0; y < 4; y++) for (int z = 0; z < 4; z++)
        {
            var p = new CellPos(b.X + x, b.Y + y, b.Z + z);
            var across = low is Face.West or Face.East ? p with { Z = b.Z } : p with { X = b.X };
            Assert.Equal(g.Contains(across), g.Contains(p));
        }
    }

    [Fact]
    public void A_taller_area_makes_a_steeper_free_slope()
    {
        // Free: the rear wall is the area's full height, so the height sets the slope (HTR's "rear wall").
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8], Steps(Generation.Wedge(new(0, 0, 0, 8, 8, 1), Face.West), Face.West));
        Assert.Equal([1, 1, 2, 2, 3, 3, 4, 4], Steps(Generation.Wedge(new(0, 0, 0, 8, 4, 1), Face.West), Face.West));
        Assert.Equal([2, 4, 6, 8], Steps(Generation.Wedge(new(0, 0, 0, 4, 8, 1), Face.West), Face.West));
        Assert.Equal(1, Generation.Wedge(new(0, 0, 0, 8, 8, 1), Face.West).WedgeRise, 9);
        Assert.Equal(0.5, Generation.Wedge(new(0, 0, 0, 8, 4, 1), Face.West).WedgeRise, 9);
    }

    [Fact]
    public void An_angle_preset_rises_at_that_angle_then_runs_flat_to_the_rear()
    {
        // 45°: one cell per cell; the area is 4 high, so from the 4th column it is a plateau.
        var plateau = Generation.Wedge(new(0, 0, 0, 8, 4, 1), Face.West, 45);
        Assert.Equal([1, 2, 3, 4, 4, 4, 4, 4], Steps(plateau, Face.West));
        Assert.Equal(45, plateau.WedgeDegrees);
        // 15° across 8 cells reaches about 2.1 cells: the space above stays untouched.
        var low = Generation.Wedge(new(0, 0, 0, 8, 6, 1), Face.West, 15);
        Assert.Equal([0, 1, 1, 1, 1, 2, 2, 2], Steps(low, Face.West));
        var changes = Make(low);
        Assert.DoesNotContain(changes, c => c.Position.Y >= 3);
        // 60°: about 1.73 a cell.
        Assert.Equal([2, 3, 5, 6, 6, 6], Steps(Generation.Wedge(new(0, 0, 0, 6, 6, 1), Face.West, 60), Face.West));
        Assert.Equal(Math.Tan(Math.PI / 6), Generation.Wedge(new(0, 0, 0, 6, 6, 1), Face.West, 30).WedgeRise, 9);
    }

    [Fact]
    public void Terrain_gets_a_smooth_partial_top_and_buildings_whole_unpainted_cells()
    {
        // A 1-high wedge 4 long: tops at 0.25, 0.5, 0.75 and 1 of a cell.
        var g = Generation.Wedge(new(0, 0, 0, 4, 1, 1), Face.West);
        var terrain = Make(g).ToDictionary(c => c.Position.X, c => c.After);
        Assert.Equal([64, 128, 191, 255], Enumerable.Range(0, 4).Select(x => (int)terrain[x].Fill));
        Assert.All(terrain.Values, c => { Assert.Equal(Stone, c.Material); Assert.Equal(MaterialClass.Terrain, c.Class); });

        // Building blocks use the fill byte as paint: whole cells only (half or more of the cell under the slope), paint 0.
        var blocks = Make(g, Planks);
        OperationTests.Exact(blocks, new CellPos(1, 0, 0), new CellPos(2, 0, 0), new CellPos(3, 0, 0));
        Assert.All(blocks, c => { Assert.Equal(Cell.Of(Planks, 0), c.After); Assert.True(c.After.BlockOccupied); });
    }

    [Fact]
    public void A_terrain_slope_reads_as_a_ramp_in_every_column()
    {
        // 2 high, 8 long: each column's top cell holds the rest of the slope, so the surface rises evenly (no stairs).
        var g = Generation.Wedge(new(0, 0, 0, 8, 2, 1), Face.West);
        var cells = Make(g).ToDictionary(c => c.Position, c => c.After);
        double Surface(int x) => Enumerable.Range(0, 2).Sum(y => cells.TryGetValue(new(x, y, 0), out var c) ? c.Fill / 255.0 : 0);
        for (int x = 0; x < 8; x++) Assert.Equal(0.25 * (x + 1), Surface(x), 2);
    }

    [Fact]
    public void The_partial_top_never_takes_ground_or_blocks_away()
    {
        var g = Generation.Wedge(new(0, 0, 0, 4, 1, 1), Face.West);
        var full = new CellVolume(g.Bounds, [Cell.Of(1), Cell.Of(1, 200), Cell.Of(Planks, 3), Cell.Air]);
        var after = Make(g, Stone, full).ToDictionary(c => c.Position.X, c => c.After);
        // x=0: full ground (fill 255 > 64) keeps its fill and takes the wedge's material.
        Assert.Equal(Cell.Of(Stone, 255), after[0]);
        // x=1: 200 > 128 keeps 200.
        Assert.Equal(Cell.Of(Stone, 200), after[1]);
        // x=2: a building block is never cut by a partial terrain top.
        Assert.False(after.ContainsKey(2));
        // x=3: the rear column is full.
        Assert.Equal(Cell.Of(Stone), after[3]);
    }

    [Fact]
    public void One_cell_long_or_one_cell_wide_still_works()
    {
        // Run of 1 (N×1 along the slope): the rear wall alone, a full column.
        var wall = Generation.Wedge(new(0, 0, 0, 1, 3, 5), Face.West);
        Assert.Equal(15, Make(wall).Count);
        Assert.All(Make(wall), c => Assert.Equal(Cell.Of(Stone), c.After));
        // 1 wide across: a one-cell-wide ramp.
        var ramp = Generation.Wedge(new(0, 0, 0, 1, 3, 3), Face.North);
        Assert.Equal([1, 2, 3], Steps(ramp, Face.North));
        // 1 high: the gentlest wedge.
        Assert.Equal([0, 1, 1, 1], Steps(Generation.Wedge(new(0, 0, 0, 4, 1, 1), Face.West), Face.West));
        // A preset on a run of 1 is just its first step.
        Assert.Equal([1], Steps(Generation.Wedge(new(0, 0, 0, 1, 5, 1), Face.West, 45), Face.West));
    }

    [Fact]
    public void Bad_wedge_options_are_refused()
    {
        var b = new CellBox(0, 0, 0, 3, 3, 3);
        Assert.Throws<ArgumentOutOfRangeException>(() => Generation.Wedge(b, Face.Up));
        Assert.Throws<ArgumentOutOfRangeException>(() => Generation.Wedge(b, Face.Down));
        Assert.Throws<ArgumentOutOfRangeException>(() => Generation.Wedge(b, Face.West, 90));
        Assert.Throws<ArgumentOutOfRangeException>(() => Generation.Wedge(b, Face.West, -1));
        Assert.Throws<ArgumentException>(() => Generation.Wedge(new(0, 0, 0, 0, 3, 3), Face.West));
        // The plain constructor makes a free wedge low on core's North (-z).
        var plain = new Generation(GenerateKind.Wedge, b);
        Assert.Equal(Face.North, plain.WedgeLow);
        Assert.Equal(0, plain.WedgeDegrees);
    }

    [Fact]
    public void Readout_numbers_follow_the_slope()
    {
        // Free: rise = height / run; the angle is its arctangent.
        Assert.Equal(0.5, WedgeSlope.Rise(8, 4, WedgeSlope.Free), 9);
        Assert.Equal(26.565, WedgeSlope.Degrees(8, 4, WedgeSlope.Free), 3);
        Assert.Equal(45, WedgeSlope.Degrees(8, 8, WedgeSlope.Free), 9);
        // A preset is its own angle, whatever the area.
        Assert.Equal(30, WedgeSlope.Degrees(8, 4, 30), 9);
        Assert.Equal(0.577, WedgeSlope.Rise(8, 4, 30), 3);
        Assert.Equal([0, 15, 30, 45, 60], WedgeSlope.Presets);
        Assert.True(WedgeSlope.Valid(1) && WedgeSlope.Valid(89) && WedgeSlope.Valid(0));
        Assert.False(WedgeSlope.Valid(90) || WedgeSlope.Valid(-5));
    }

    [Fact]
    public void Existing_shapes_are_unchanged_by_the_wedge()
    {
        // GenerateKind's numbers stay (the wedge is added last).
        Assert.Equal(7, (int)GenerateKind.Line);
        Assert.Equal(8, (int)GenerateKind.Wedge);
    }
}
