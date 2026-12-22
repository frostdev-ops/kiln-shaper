using KilnShaper.Core;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Core.Selections;
using Xunit;

namespace KilnShaper.Core.Tests.Kernels;

/// <summary>Red-first tests for follow-ground path generation along Curve selections (ewabsgm, 12-07).</summary>
public sealed class PathOperationsTests
{
    private const byte Grass = 1, Dirt = 3, Road = 7, StoneBlock = 128;

    private static CellVolume MakeTerrain(CellBox box, Func<int, int, int> heightAt, byte material = Grass, byte topFill = 255)
    {
        var cells = new Cell[(int)box.Count];
        for (int z = box.Z; z < box.End.Z; z++)
        for (int x = box.X; x < box.End.X; x++)
        {
            int top = heightAt(x, z);
            for (int y = box.Y; y < box.End.Y; y++)
            {
                if (y < top) cells[box.Index(new CellPos(x, y, z))] = Cell.Of(material, 255);
                else if (y == top) cells[box.Index(new CellPos(x, y, z))] = Cell.Of(material, topFill);
            }
        }
        return new CellVolume(box, cells);
    }

    [Fact]
    public void FollowGround_hugs_a_hill_crest_and_valley_between_level_markers()
    {
        // Markers sit at y=5 at x=0 and x=10; terrain rises over a hill to y=11 at x=5 and dips in a valley to y=2 at x=8.
        var curve = Curve.Create([new CurvePoint(new(0, 5, 0)), new CurvePoint(new(10, 5, 0))], CurveSection.Flat, width: 3, height: 1);
        int HillHeight(int x, int z) => x switch
        {
            <= 2 => 5,
            3 => 7,
            4 => 9,
            5 => 11,
            6 => 8,
            7 => 4,
            8 => 2,
            9 => 4,
            _ => 5,
        };
        var box = new CellBox(-4, 0, -4, 19, 16, 9);
        var volume = MakeTerrain(box, HillHeight);
        var changes = PathOperations.FollowGround(volume, curve, CellMask.All, new SinglePattern(Cell.Of(Road)), depth: 1, searchRange: 12);

        var applied = volume.Apply(changes);
        for (int x = 0; x <= 10; x++)
        {
            int y = HillHeight(x, 0);
            Assert.Equal(Road, applied[new CellPos(x, y, 0)].Material);
            Assert.True(applied[new CellPos(x, y + 1, 0)].IsAir);
        }
        // Outside the 3-cell width (z = -3 and z = 3), ground stays Grass.
        Assert.Equal(Grass, applied[new CellPos(5, HillHeight(5, 3), 3)].Material);
    }

    [Fact]
    public void FollowGround_hugs_side_slope_independently_across_path_width()
    {
        // Path runs along X at z=0 with width=5 (z in -2..2); ground slopes sideways: height = 6 + z.
        var curve = Curve.Create([new CurvePoint(new(0, 6, 0)), new CurvePoint(new(6, 6, 0))], CurveSection.Flat, width: 5, height: 1);
        var box = new CellBox(-4, 0, -5, 15, 14, 11);
        var volume = MakeTerrain(box, (_, z) => 6 + z);

        var changes = PathOperations.FollowGround(volume, curve, CellMask.All, new SinglePattern(Cell.Of(Road)), depth: 1, searchRange: 8);
        var applied = volume.Apply(changes);
        for (int z = -2; z <= 2; z++)
            Assert.Equal(Road, applied[new CellPos(3, 6 + z, z)].Material);
    }

    [Fact]
    public void FollowGround_preserves_smooth_terrain_fill_for_terrain_paths_and_uses_solid_for_blocks()
    {
        var curve = Curve.Create([new CurvePoint(new(0, 4, 0)), new CurvePoint(new(4, 4, 0))], CurveSection.Flat, width: 1, height: 1);
        var box = new CellBox(-2, 0, -2, 9, 10, 5);
        var volume = MakeTerrain(box, (_, _) => 4, Grass, topFill: 170);

        var terrainPath = PathOperations.FollowGround(volume, curve, CellMask.All, new SinglePattern(Cell.Of(Road)), depth: 1, searchRange: 6);
        var appliedTerrain = volume.Apply(terrainPath);
        Assert.Equal(Road, appliedTerrain[new CellPos(2, 4, 0)].Material);
        Assert.Equal(170, appliedTerrain[new CellPos(2, 4, 0)].Fill);

        var blockPath = PathOperations.FollowGround(volume, curve, CellMask.All, new SinglePattern(Cell.Of(StoneBlock)), depth: 1, searchRange: 6);
        var appliedBlock = volume.Apply(blockPath);
        Assert.Equal(StoneBlock, appliedBlock[new CellPos(2, 4, 0)].Material);
        Assert.True(appliedBlock[new CellPos(2, 4, 0)].BlockOccupied);
    }

    [Fact]
    public void FollowGround_prefers_surface_closest_to_curve_markers_under_overhangs_or_caves()
    {
        // Floor at y=3, ceiling/roof at y=10; markers placed at y=3 inside the cave -> path stays on y=3 floor!
        var curve = Curve.Create([new CurvePoint(new(0, 3, 0)), new CurvePoint(new(6, 3, 0))], CurveSection.Flat, width: 3, height: 1);
        var box = new CellBox(-3, 0, -3, 13, 15, 7);
        var cells = new Cell[(int)box.Count];
        for (int z = box.Z; z < box.End.Z; z++)
        for (int x = box.X; x < box.End.X; x++)
        {
            for (int y = 0; y <= 3; y++) cells[box.Index(new CellPos(x, y, z))] = Cell.Of(Dirt, 255);
            for (int y = 9; y <= 10; y++) cells[box.Index(new CellPos(x, y, z))] = Cell.Of(Grass, 255);
        }
        var volume = new CellVolume(box, cells);

        var changes = PathOperations.FollowGround(volume, curve, CellMask.All, new SinglePattern(Cell.Of(Road)), depth: 1, searchRange: 10);
        var applied = volume.Apply(changes);
        Assert.Equal(Road, applied[new CellPos(3, 3, 0)].Material);
        Assert.Equal(Grass, applied[new CellPos(3, 10, 0)].Material); // roof untouched!
    }

    [Fact]
    public void FollowGround_respects_depth_step_sealing_clearAbove_and_width_override()
    {
        var curve = Curve.Create([new CurvePoint(new(0, 4, 0)), new CurvePoint(new(6, 6, 0))], CurveSection.Flat, width: 3, height: 1);
        var box = new CellBox(-5, 0, -5, 17, 15, 11);
        var cells = new Cell[(int)box.Count];
        for (int z = box.Z; z < box.End.Z; z++)
        for (int x = box.X; x < box.End.X; x++)
        {
            int h = x < 3 ? 4 : 6; // 2-cell step at x=3
            for (int y = 0; y <= h; y++) cells[box.Index(new CellPos(x, y, z))] = Cell.Of(Grass, 255);
            // Put an overhanging foliage/rock bump 2 cells above the surface at x=2, y=6
            if (x == 2 && z == 0) cells[box.Index(new CellPos(2, 6, 0))] = Cell.Of(Dirt, 255);
        }
        var volume = new CellVolume(box, cells);

        var changes = PathOperations.FollowGround(volume, curve, CellMask.All, new SinglePattern(Cell.Of(Road)),
            widthOverride: 5, depth: 2, searchRange: 8, clearAbove: 3);
        var applied = volume.Apply(changes);

        // Width override 5 covers z=-2..2
        Assert.Equal(Road, applied[new CellPos(1, 4, 2)].Material);
        Assert.Equal(Road, applied[new CellPos(1, 4, -2)].Material);
        // Depth 2 paints y=4 and y=3
        Assert.Equal(Road, applied[new CellPos(1, 3, 0)].Material);
        // Step at x=3 (y=6 next to x=2 y=4) seals y=6 and y=5 cleanly
        Assert.Equal(Road, applied[new CellPos(3, 6, 0)].Material);
        Assert.Equal(Road, applied[new CellPos(3, 5, 0)].Material);
        // ClearAbove 3 clears the bump at (2, 6, 0) above surface (2, 4, 0)
        Assert.True(applied[new CellPos(2, 6, 0)].IsAir);
    }

    [Fact]
    public void ClearAbove_keeps_what_the_mask_leaves_out()
    {
        // A stone arch over the path and a boulder on it: mask=ground paints and clears ground only, so the arch stays.
        var curve = Curve.Create([new CurvePoint(new(0, 4, 0)), new CurvePoint(new(6, 4, 0))], CurveSection.Flat, width: 1, height: 1);
        var box = new CellBox(-2, 0, -2, 11, 12, 5);
        var cells = MakeTerrain(box, (_, _) => 4).Cells.ToArray();
        cells[box.Index(new CellPos(2, 6, 0))] = Cell.Of(StoneBlock, 0);
        cells[box.Index(new CellPos(4, 6, 0))] = Cell.Of(Dirt, 255);
        var volume = new CellVolume(box, cells);
        var ground = new CellMask((_, _, c) => c.Class == MaterialClass.Terrain);

        var applied = volume.Apply(PathOperations.FollowGround(volume, curve, ground, new SinglePattern(Cell.Of(Road)), clearAbove: 4));
        Assert.Equal(Cell.Of(StoneBlock, 0), applied[new CellPos(2, 6, 0)]);
        Assert.True(applied[new CellPos(4, 6, 0)].IsAir);
        Assert.Equal(Road, applied[new CellPos(2, 4, 0)].Material);
        // Without a mask everything in the way goes, as before.
        applied = volume.Apply(PathOperations.FollowGround(volume, curve, CellMask.All, new SinglePattern(Cell.Of(Road)), clearAbove: 4));
        Assert.True(applied[new CellPos(2, 6, 0)].IsAir);
    }

    [Fact]
    public void SearchBounds_expands_vertically_by_searchRange_depth_and_clearAbove()
    {
        var curve = Curve.Create([new CurvePoint(new(0, 10, 0)), new CurvePoint(new(10, 14, 0))], CurveSection.Flat, width: 4, height: 1);
        var bounds = PathOperations.SearchBounds(curve, widthOverride: 6, depth: 2, searchRange: 12, clearAbove: 4);
        Assert.True(bounds.Y <= 10 - 12 - 1);
        Assert.True(bounds.End.Y >= 14 + 12 + 4 + 1);
        Assert.True(bounds.Z <= -3);
        Assert.True(bounds.End.Z >= 3);
    }

    [Fact]
    public void FollowGround_handles_closed_loop_and_point_taper_on_sloped_ground()
    {
        // Closed square loop with sloped ground height = 4 + x/2
        var loop = Curve.Create(
        [
            new CurvePoint(new(0, 4, 0), 100),
            new CurvePoint(new(8, 8, 0), 200),
            new CurvePoint(new(8, 8, 8), 100),
            new CurvePoint(new(0, 4, 8), 100),
        ], CurveSection.Flat, width: 3, height: 1, closed: true);
        var box = new CellBox(-6, 0, -6, 22, 16, 22);
        var volume = MakeTerrain(box, (x, _) => 4 + Math.Clamp(x / 2, 0, 6));

        var changes = PathOperations.FollowGround(volume, loop, CellMask.All, new SinglePattern(Cell.Of(Road)), depth: 1, searchRange: 10);
        var applied = volume.Apply(changes);

        // Every corner marker's ground surface is painted, and the 200%-tapered corner at (8, *, 0) is wider (reaches z=-2).
        Assert.Equal(Road, applied[new CellPos(0, 4, 0)].Material);
        Assert.Equal(Road, applied[new CellPos(8, 8, 0)].Material);
        Assert.Equal(Road, applied[new CellPos(8, 8, -2)].Material);
        Assert.Equal(Road, applied[new CellPos(8, 8, 8)].Material);
        Assert.Equal(Road, applied[new CellPos(0, 4, 8)].Material);
    }

    [Theory]
    [InlineData(1, CurveSection.Flat, 1, 1, 4, 0, false)]
    [InlineData(2, CurveSection.Flat, 9, 3, 6, 5, false)]
    [InlineData(3, CurveSection.Round, 6, 2, 8, 2, true)]
    [InlineData(4, CurveSection.Round, 14, 16, 3, 0, false)]
    public void Everything_a_path_changes_lies_in_its_reach_boxes(int seed, CurveSection section, double width, int depth, int search, int clear, bool closed)
    {
        var random = new Random(seed);
        var points = Enumerable.Range(0, 6).Select(i => new CurvePoint(new CellPos(i * 14 + random.Next(-6, 7), random.Next(-3, 4), random.Next(0, 60)), random.Next(60, 180)));
        var curve = Curve.Create(points, section, 4, 7, 2, closed);
        var bounds = PathOperations.SearchBounds(curve, width, depth, search, clear);
        // Rough ground, with something standing on it to clear.
        var cells = new Cell[bounds.Count];
        int i = 0;
        for (int z = bounds.Z; z < bounds.End.Z; z++)
        for (int y = bounds.Y; y < bounds.End.Y; y++)
        for (int x = bounds.X; x < bounds.End.X; x++, i++)
        {
            int ground = (int)Math.Round(3 * Math.Sin(x * .4) + 3 * Math.Cos(z * .3));
            cells[i] = y <= ground ? Cell.Of(3, 255) : y == ground + 3 ? Cell.Of(200, 0) : Cell.Air;
        }
        var changes = PathOperations.FollowGround(new CellVolume(bounds, cells), curve, CellMask.All, new SinglePattern(Cell.Of(7)), width, depth, search, clear);
        var reach = PathOperations.ReachBoxes(curve, width, depth, search, clear);
        Assert.NotEmpty(changes);
        Assert.All(changes, c => Assert.Contains(reach, b => b.Contains(c.Position)));
        Assert.All(reach, b => Assert.Equal(b, b.Intersect(bounds)));
    }

    [Fact]
    public void A_curve_across_the_world_is_a_few_hundred_reach_boxes()
    {
        var curve = Curve.Create([new(new CellPos(0, 0, 0)), new(new CellPos(9000, 0, 100)), new(new CellPos(9000, 0, 9000))]);
        Assert.InRange(PathOperations.ReachBoxes(curve).Count, 2, 3000);
        Assert.Single(PathOperations.ReachBoxes(Curve.Create([new(new CellPos(5, 6, 7))])));
    }
}
