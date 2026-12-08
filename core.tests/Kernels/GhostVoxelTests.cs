using KilnShaper.Core;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Core.Selections;
using Xunit;

namespace KilnShaper.Core.Tests.Kernels;

/// <summary>Regressions for Nexus 484 (#181370382): 25-scale smooth edge on stone must not leave sub-isosurface
/// (fill 1..127) halos, floating fragments, or empty-air skins that cause distant LOD ghost voxels and shadow artifacts.</summary>
public class GhostVoxelTests
{
    private const byte Stone = 2;

    private static CellVolume StoneCliff(CellBox box)
    {
        var cells = new Cell[box.Count];
        for (int z = box.Z; z < box.End.Z; z++)
        for (int x = box.X; x < box.End.X; x++)
        {
            int h = x < -4 ? 0 : (x < 6 ? (x + 4) * 2 : 20);
            if (z > 8) h = Math.Min(h, 8);
            for (int y = box.Y; y < box.End.Y; y++)
            {
                if (y < h) cells[box.Index(new(x, y, z))] = Cell.Of(Stone, 255);
                else if (y == h) cells[box.Index(new(x, y, z))] = new Cell(Stone);
            }
        }
        return new(box, cells);
    }

    private static Func<CellPos, double> SoftWeights(CellPos center, double radius, double strength) => p =>
    {
        double dx = (double)p.X - center.X, dy = (double)p.Y - center.Y, dz = (double)p.Z - center.Z;
        double t = Math.Clamp(1 - Math.Sqrt(dx * dx + dy * dy + dz * dz) / radius, 0, 1);
        double w = t * t * (3 - 2 * t);
        return w <= 0 ? 0 : strength * w;
    };

    private static bool TouchesVisibleSurface(CellVolume vol, CellPos p)
    {
        var b = vol.Bounds;
        if (p.X == b.X || p.X == b.End.X - 1 || p.Y == b.Y || p.Y == b.End.Y - 1 || p.Z == b.Z || p.Z == b.End.Z - 1)
            return true;
        for (int dz = -1; dz <= 1; dz++)
        for (int dy = -1; dy <= 1; dy++)
        for (int dx = -1; dx <= 1; dx++)
        {
            if (dx == 0 && dy == 0 && dz == 0) continue;
            if (p.TryOffset(new(dx, dy, dz), out var q) && b.Contains(q))
            {
                var n = vol[q];
                if ((n.Class == MaterialClass.Terrain && n.Fill >= 128) || (n.Class == MaterialClass.Block && !n.IsAir))
                    return true;
            }
        }
        return false;
    }

    [Fact]
    public void Scale_25_soft_smooth_does_not_inflate_air_or_create_ghost_only_bricks_on_stone_cliff()
    {
        var box = new CellBox(-32, -32, -32, 65, 65, 65);
        var initial = StoneCliff(box);
        var vol = initial;
        var center = new CellPos(0, 6, 0);
        var stroke = new BrushStroke(BrushKind.Smooth, center, 25, 1.0);
        var pattern = new SinglePattern(Stone);
        var weights = SoftWeights(center, 25, 1.0);

        for (int dab = 0; dab < 5; dab++)
            vol = vol.Apply(BrushOperations.Stroke(vol, CellMask.All, pattern, stroke, weights));

        var visBricks = new HashSet<(int, int, int)>();
        var changedSubBricks = new HashSet<(int, int, int)>();
        int weakFill1FromAir = 0, unattachedSubIso = 0;

        for (int z = box.Z; z < box.End.Z; z++)
        for (int y = box.Y; y < box.End.Y; y++)
        for (int x = box.X; x < box.End.X; x++)
        {
            var p = new CellPos(x, y, z);
            var c = vol[p];
            var brick = (x >> 3, y >> 3, z >> 3);
            if (c.Fill >= 128) visBricks.Add(brick);
            if (c != initial[p] && c.Class == MaterialClass.Terrain && c.Fill is >= 1 and <= 127)
            {
                changedSubBricks.Add(brick);
                if (initial[p].Fill == 0 && c.Fill == 1 && weights(p) < 0.01) weakFill1FromAir++;
                if (!TouchesVisibleSurface(vol, p)) unattachedSubIso++;
            }
        }

        Assert.Equal(0, weakFill1FromAir);
        Assert.Equal(0, unattachedSubIso);
        Assert.All(changedSubBricks, b => Assert.Contains(b, visBricks));
    }

    [Fact]
    public void Flat_terrain_smooth_does_not_create_a_sub_isosurface_crust_in_adjacent_air_bricks()
    {
        var box = new CellBox(0, 0, 0, 16, 16, 16);
        var cells = new Cell[box.Count];
        for (int z = 0; z < 16; z++)
        for (int y = 0; y < 8; y++)
        for (int x = 0; x < 16; x++)
            cells[box.Index(new CellPos(x, y, z))] = Cell.Of(Stone, 255);
        for (int z = 0; z < 16; z++)
        for (int x = 0; x < 16; x++)
            cells[box.Index(x, 8, z)] = new Cell(Stone);

        var vol = new CellVolume(box, cells);
        var center = new CellPos(8, 8, 8);
        var stroke = new BrushStroke(BrushKind.Smooth, center, 6, 1.0);
        var changes = BrushOperations.Stroke(vol, CellMask.All, new SinglePattern(Stone), stroke, SoftWeights(center, 6, 1.0));
        var after = vol.Apply(changes);

        for (int z = 2; z < 14; z++)
        for (int x = 2; x < 14; x++)
            Assert.Equal(0, after[new(x, 8, z)].Fill);
    }

    [Fact]
    public void ClearFragments_and_RepairGround_remove_sub_isosurface_ghosts_while_keeping_surface_skirts()
    {
        var box = new CellBox(-4, -4, -4, 12, 12, 12);
        var cells = new Cell[box.Count];
        for (int z = box.Z; z < box.End.Z; z++)
        for (int x = box.X; x < box.End.X; x++)
        for (int y = box.Y; y <= 0; y++)
            cells[box.Index(new CellPos(x, y, z))] = Cell.Of(Stone, 255);

        // Legitimate single-cell surface transition directly touching solid ground stays.
        var skirt = new CellPos(0, 1, 0);
        cells[box.Index(skirt)] = Cell.Of(Stone, 40);

        // Multi-cell sub-isosurface cloud protruding out above skirt must be cleared.
        var cloudTip = new CellPos(0, 2, 0);
        cells[box.Index(cloudTip)] = Cell.Of(Stone, 75);
        var cloudOuter = new CellPos(0, 3, 0);
        cells[box.Index(cloudOuter)] = Cell.Of(Stone, 20);

        // Detached sub-isosurface ghosts above fill 40 (e.g., 41..127) must be cleared too.
        var detached60 = new CellPos(3, 4, 3);
        cells[box.Index(detached60)] = Cell.Of(Stone, 60);
        var detached120 = new CellPos(4, 4, 4);
        cells[box.Index(detached120)] = Cell.Of(Stone, 120);

        var vol = new CellVolume(box, cells);
        var inner = Selection.Cuboid(new(-3, -3, -3, 10, 10, 10));

        var cleared = vol.Apply(EditOperations.ClearFragments(vol, inner, CellMask.All));
        Assert.Equal(40, cleared[skirt].Fill);
        Assert.Equal(0, cleared[cloudTip].Fill);
        Assert.Equal(0, cleared[cloudOuter].Fill);
        Assert.Equal(0, cleared[detached60].Fill);
        Assert.Equal(0, cleared[detached120].Fill);

        var repaired = vol.Apply(EditOperations.RepairGround(vol, inner, CellMask.All));
        Assert.Equal(40, repaired[skirt].Fill);
        Assert.Equal(0, repaired[cloudTip].Fill);
        Assert.Equal(0, repaired[cloudOuter].Fill);
        Assert.Equal(0, repaired[detached60].Fill);
        Assert.Equal(0, repaired[detached120].Fill);
        Assert.Equal(Cell.Air, repaired[cloudTip]);
        Assert.Equal(Cell.Air, repaired[cloudOuter]);
        Assert.Equal(Cell.Air, repaired[detached60]);
        Assert.Equal(Cell.Air, repaired[detached120]);
    }
}
