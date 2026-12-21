using System.Diagnostics;
using KilnShaper.Core;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Core.Selections;
using Xunit;

namespace KilnShaper.Core.Tests.Kernels;

/// <summary>Edges the area tools met on real ground: the top cell of natural ground is partly filled (fill 1–254, seen from
/// 128 up), a thin line runs diagonally, a shell is thick.</summary>
public sealed class TerrainAuditTests
{
    private const byte Grass = 1, Dirt = 3, Stone = 7, Block = 143;
    private static readonly SinglePattern Fill = new(Stone);

    private static CellVolume Column(params Cell[] cells) => new(new(0, 0, 0, 1, cells.Length, 1), cells);
    private static byte[] Fills(CellVolume v) => v.Cells.ToArray().Select(c => c.Class == MaterialClass.Terrain ? c.Fill : (byte)0).ToArray();
    private static CellVolume Raised(CellVolume v, int cells, CellMask? mask = null) =>
        v.Apply(EditOperations.RaiseLower(v, Selection.Cuboid(v.Bounds), mask ?? CellMask.All, Fill, cells));

    // ---- line ----

    [Theory]
    [InlineData(2, 1, 1)]
    [InlineData(3, 2, 1)]
    [InlineData(5, 3, 4)]
    [InlineData(1, 1, 1)]
    [InlineData(7, -3, 5)]
    public void A_one_cell_line_has_no_gaps_in_any_direction(int dx, int dy, int dz)
    {
        CellPos start = new(-3, 4, 2), end = new(start.X + dx * 4, start.Y + dy * 4, start.Z + dz * 4);
        var line = Generation.Line(start, end, 1);
        var cells = Selection.Cuboid(line.Bounds).Cells().Where(line.Contains).ToHashSet();
        Assert.Contains(start, cells);
        Assert.Contains(end, cells);
        // Every step along the longest axis has a cell, and each touches the next (corners included).
        int steps = Math.Max(Math.Abs(dx), Math.Max(Math.Abs(dy), Math.Abs(dz))) * 4;
        var reached = new HashSet<CellPos> { start };
        var next = new Queue<CellPos>(reached);
        while (next.TryDequeue(out var p))
            for (int z = -1; z <= 1; z++)
            for (int y = -1; y <= 1; y++)
            for (int x = -1; x <= 1; x++)
                if (cells.Contains(new(p.X + x, p.Y + y, p.Z + z)) && reached.Add(new(p.X + x, p.Y + y, p.Z + z)))
                    next.Enqueue(new(p.X + x, p.Y + y, p.Z + z));
        Assert.Contains(end, reached);
        Assert.InRange(cells.Count, steps + 1, 2 * steps + 1);
    }

    // ---- raise, lower, cover: partly filled tops ----

    [Theory]
    [InlineData(40)]
    [InlineData(200)]
    public void Raise_moves_a_partly_filled_top_up_and_leaves_no_hollow_under_it(byte top)
    {
        var v = Column(Cell.Of(Grass), Cell.Of(Grass, top), Cell.Air, Cell.Air, Cell.Air);
        var after = Raised(v, 2);
        Assert.Equal(new byte[] { 255, 255, 255, top, 0 }, Fills(after));
        Assert.Equal(Grass, after[new(0, 1, 0)].Material); // ground that was there keeps its material
        Assert.Equal(Stone, after[new(0, 2, 0)].Material);
        Assert.Equal(Stone, after[new(0, 3, 0)].Material);
    }

    [Theory]
    [InlineData(40)]
    [InlineData(200)]
    public void Lower_moves_a_partly_filled_top_down(byte top)
    {
        var after = Raised(Column(Cell.Of(Grass), Cell.Of(Dirt), Cell.Of(Grass), Cell.Of(Grass, top), Cell.Air), -2);
        Assert.Equal(new byte[] { 255, top, 0, 0, 0 }, Fills(after));
        Assert.Equal(Dirt, after[new(0, 1, 0)].Material);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(-1)]
    [InlineData(-3)]
    public void A_smooth_slope_stays_the_same_slope_when_it_is_raised_or_lowered(int cells)
    {
        // A slope rising a third of a cell per column: height h in 1/255 cells above y = 4.
        int Height(int x) => 4 * 255 + 30 + x * 85;
        static byte At(int height, int y) => (byte)Math.Clamp(height - y * 255, 0, 255);
        var box = new CellBox(0, 0, 0, 12, 16, 1);
        var v = new CellVolume(box, Enumerable.Range(0, (int)box.Count)
            .Select(i => At(Height(i % 12), i / 12) is var f && f > 0 ? Cell.Of(Grass, f) : Cell.Air).ToArray());
        var after = Raised(v, cells);
        for (int x = 0; x < 12; x++)
        for (int y = 0; y < 16; y++)
            Assert.Equal(At(Height(x) + cells * 255, y), after[new(x, y, 0)].Fill);
    }

    [Fact]
    public void Raise_and_lower_keep_whole_ground_caves_and_blocks_as_before()
    {
        // Full tops: exactly the cells above fill, or the top cells go. The cave below isn't touched.
        var v = Column(Cell.Of(Grass), Cell.Air, Cell.Of(Grass), Cell.Of(Grass), Cell.Air, Cell.Of(Block, 0), Cell.Air);
        Assert.Equal(new byte[] { 255, 0, 255, 255, 255, 0, 0 }, Fills(Raised(v, 2)));
        Assert.Equal(new byte[] { 255, 0, 255, 0, 0, 0, 0 }, Fills(Raised(v, -1)));
        Assert.Equal(Cell.Of(Block, 0), Raised(v, 2)[new(0, 5, 0)]);
        // A part-filled sheet with air under it moves on its own.
        Assert.Equal(new byte[] { 0, 0, 255, 90, 0 }, Fills(Raised(Column(Cell.Air, Cell.Air, Cell.Of(Grass, 90), Cell.Air, Cell.Air), 1)));
        // A mask that keeps the partly filled top as it is (empty cells only) gets whole new cells above it.
        Assert.Equal(new byte[] { 255, 60, 255, 0 }, Fills(Raised(Column(Cell.Of(Grass), Cell.Of(Grass, 60), Cell.Air, Cell.Air), 1, CellMask.Air)));
    }

    [Theory]
    [InlineData(Stone)]
    [InlineData(Block)]
    public void Cover_rests_on_the_ground_you_see_with_no_hollow_under_it(byte material)
    {
        var layer = Cell.Of(material, material == Block ? (byte)0 : (byte)255);
        List<CellPos> Covered(params Cell[] cells)
        {
            var v = Column(cells);
            var changes = EditOperations.Overlay(v, Selection.Cuboid(v.Bounds), CellMask.All, new SinglePattern(layer));
            Assert.All(changes, c => Assert.Equal(layer, c.After));
            return changes.Select(c => c.Position).ToList();
        }
        // Seen ground (fill 128 up): the layer goes on top of it.
        Assert.Equal([new(0, 2, 0)], Covered(Cell.Of(Grass), Cell.Of(Grass, 200), Cell.Air, Cell.Air));
        // A top too thin to see: the layer takes its cell instead of floating half a metre up.
        Assert.Equal([new(0, 1, 0)], Covered(Cell.Of(Grass), Cell.Of(Grass, 40), Cell.Air, Cell.Air));
        Assert.Equal([new(0, 1, 0)], Covered(Cell.Of(Block, 0), Cell.Of(Grass, 40), Cell.Air, Cell.Air));
        // A thin remnant with nothing under it isn't ground to cover.
        Assert.Empty(Covered(Cell.Air, Cell.Of(Grass, 40), Cell.Air, Cell.Air));
    }

    // ---- hollow: thick shells ----

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    public void A_thick_shell_keeps_exactly_the_cells_near_the_outside_in_any_shape_and_in_slabs(int thickness)
    {
        Selection[] shapes =
        [
            Selection.PolygonPrism([new(0, 0, 0), new(16, 0, 0), new(16, 0, 16), new(9, 0, 5), new(0, 0, 16)], 0, 13),
            Selection.Curve(Curve.Create([new CurvePoint(new(0, 0, 0)), new CurvePoint(new(9, 3, 4)), new CurvePoint(new(16, 0, 0))], CurveSection.Round, radius: 6)),
            Selection.Cylinder(new(-4, 2, 3, 15, 13, 18)),
        ];
        foreach (var s in shapes)
        {
            var b = s.Bounds;
            var v = new CellVolume(b, Enumerable.Repeat(Cell.Of(Grass), (int)b.Count).ToArray());
            var whole = EditOperations.Hollow(v, s, CellMask.All, thickness);
            var cleared = whole.Select(c => c.Position).ToHashSet();
            foreach (var p in s.Cells())
            {
                bool shell = false;
                for (int z = -thickness; z <= thickness && !shell; z++)
                for (int y = -thickness; y <= thickness && !shell; y++)
                for (int x = -thickness; x <= thickness && !shell; x++)
                    shell = Math.Abs(x) + Math.Abs(y) + Math.Abs(z) <= thickness && !s.Contains(new(p.X + x, p.Y + y, p.Z + z));
                Assert.True(shell != cleared.Contains(p), $"{s.Kind} t={thickness} at {p}: shell={shell}");
            }
            // Slabs give the same plan as the whole.
            var parts = new List<CellChange>();
            foreach (var (z0, z1) in new[] { (b.Z, b.Z + b.SizeZ / 3), (b.Z + b.SizeZ / 3, b.End.Z) })
            {
                using var slab = ComputeSlab.Open(new(b.X, b.Y, z0, b.SizeX, b.SizeY, z1 - z0));
                parts.AddRange(EditOperations.Hollow(v, s, CellMask.All, thickness));
                Assert.Equal(1, slab.Calls);
            }
            Assert.Equal(whole, parts);
        }
    }

    [Theory]
    [InlineData("sphere")]
    [InlineData("cylinder")]
    [InlineData("polygon")]
    [InlineData("curve")]
    public void A_thick_shell_of_a_big_round_area_is_planned_in_seconds(string shape)
    {
        var selection = shape switch
        {
            "sphere" => Selection.Sphere(new(0, 0, 0), 40),
            "cylinder" => Selection.Cylinder(new(0, 0, 0, 81, 81, 81)),
            "polygon" => Selection.PolygonPrism([new(0, 0, 0), new(80, 0, 0), new(80, 0, 80), new(40, 0, 60), new(0, 0, 80)], 0, 80),
            _ => Selection.Curve(Curve.Create([new CurvePoint(new(0, 0, 0)), new CurvePoint(new(60, 0, 30))], CurveSection.Round, radius: 28)),
        };
        var v = new CellVolume(selection.Bounds, Enumerable.Repeat(Cell.Of(Grass), (int)selection.Bounds.Count).ToArray());
        var clock = Stopwatch.StartNew();
        var cleared = EditOperations.Hollow(v, selection, CellMask.All, 20);
        clock.Stop();
        Assert.NotEmpty(cleared);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"{shape}: {clock.Elapsed.TotalSeconds:0.0} s for {cleared.Count:N0} cells");
    }
}
