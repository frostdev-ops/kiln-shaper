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

    [Fact]
    public void Brick_boundary_one_hop_skirts_do_not_leave_ghost_only_bricks_in_clear_repair_or_brushes()
    {
        var box = new CellBox(-8, -8, -8, 24, 24, 24);
        var cells = new Cell[box.Count];
        // Solid wall stops right on brick face x = 7 (x % 8 == 7).
        for (int z = -4; z < 12; z++)
        for (int y = -4; y < 8; y++)
        for (int x = -4; x <= 7; x++)
            cells[box.Index(new(x, y, z))] = Cell.Of(Stone, 255);
        // Sub-isosurface skirt sits at x = 8 (x % 8 == 0) in otherwise-empty brick (1, 0, 0).
        var acrossFace = new CellPos(8, 3, 3);
        cells[box.Index(acrossFace)] = Cell.Of(Stone, 60);
        // Sub-isosurface sheet sitting at y = 8 (y % 8 == 0) above y = 7 (y % 8 == 7) in brick (0, 1, 0).
        for (int z = 0; z < 8; z++)
        for (int x = 0; x < 8; x++)
            cells[box.Index(new(x, 8, z))] = Cell.Of(Stone, 36);

        var vol = new CellVolume(box, cells);
        var sel = Selection.Cuboid(new(-6, -6, -6, 20, 20, 20));

        var cleared = vol.Apply(EditOperations.ClearFragments(vol, sel, CellMask.All));
        Assert.Equal(0, cleared[acrossFace].Fill);
        Assert.Equal(0, cleared[new(3, 8, 3)].Fill);

        var repaired = vol.Apply(EditOperations.RepairGround(vol, sel, CellMask.All));
        Assert.Equal(Cell.Air, repaired[acrossFace]);
        Assert.Equal(Cell.Air, repaired[new(3, 8, 3)]);

        // Soft Dig leaving 1..127 at x = 8 (in empty brick (1, 0, 0)) must also not leave a ghost-only brick.
        var wallVol = new CellVolume(box, (Cell[])cells.Clone());
        var dugCells = wallVol.Cells.ToArray();
        dugCells[box.Index(acrossFace)] = Cell.Of(Stone, 255);
        var beforeDig = new CellVolume(box, dugCells);
        var digStroke = new BrushStroke(BrushKind.Dig, acrossFace, 1, 0.7);
        var afterDig = beforeDig.Apply(BrushOperations.Stroke(beforeDig, CellMask.All, new SinglePattern(Cell.Air), digStroke));
        Assert.Equal(0, afterDig[acrossFace].Fill);
    }

    [Fact]
    public void Brick_boundary_concave_corner_smooth_does_not_create_ghost_only_bricks_while_interior_corners_smooth()
    {
        var box = new CellBox(-8, -8, -8, 32, 32, 32);
        var cells = new Cell[box.Count];
        // Step 1: cliff face x <= 7, y <= 15 and floor y <= 7 => concave corner (8, 8, z) sits in empty brick (1, 1, 0).
        // Step 2: cliff face x <= 11, y <= 15 and floor y <= 11 => concave corner (12, 12, z) sits inside brick (1, 1, 0) with visible terrain.
        for (int z = -4; z < 16; z++)
        for (int x = -4; x < 20; x++)
        {
            int h = x <= 7 ? 16 : 8;
            for (int y = -4; y < h; y++)
                cells[box.Index(new(x, y, z))] = Cell.Of(Stone, 255);
        }
        // Build an interior concave step inside brick (2, 1, 0) at x = 18..19, y = 10..11 so brick (2, 1, 0) has >= 128 terrain.
        for (int z = 0; z < 8; z++)
        for (int y = 8; y < 13; y++)
        for (int x = 18; x < 20; x++)
            cells[box.Index(new(x, y, z))] = Cell.Of(Stone, 255);

        var vol = new CellVolume(box, cells);
        var center = new CellPos(12, 8, 4);
        var stroke = new BrushStroke(BrushKind.Smooth, center, 10, 1.0);
        var weights = SoftWeights(center, 10, 1.0);
        for (int dab = 0; dab < 5; dab++)
            vol = vol.Apply(BrushOperations.Stroke(vol, CellMask.All, new SinglePattern(Stone), stroke, weights));

        var visBricks = new HashSet<(int, int, int)>();
        var subBricks = new HashSet<(int, int, int)>();
        for (int z = box.Z; z < box.End.Z; z++)
        for (int y = box.Y; y < box.End.Y; y++)
        for (int x = box.X; x < box.End.X; x++)
        {
            var c = vol[new(x, y, z)];
            var bk = (x >> 3, y >> 3, z >> 3);
            if (c.Fill >= 128) visBricks.Add(bk);
            else if (c.Class == MaterialClass.Terrain && c.Fill is >= 1 and <= 127) subBricks.Add(bk);
        }

        Assert.All(subBricks, b => Assert.Contains(b, visBricks));
        // Interior concave corner (17, 8, 4) inside visible brick (2, 1, 0) still fills smoothly.
        Assert.True(vol[new(17, 8, 4)].Fill > 0);
    }

    [Fact]
    public void Sub_isosurface_nubs_and_sheets_on_flat_faces_decay_cleanly_to_zero_under_smooth()
    {
        var box = new CellBox(0, 0, 0, 16, 16, 16);
        var cells = new Cell[box.Count];
        for (int z = 0; z < 16; z++)
        for (int y = 0; y < 7; y++)
        for (int x = 0; x < 16; x++)
            cells[box.Index(new(x, y, z))] = Cell.Of(Stone, 255);

        // Pre-existing 1.4.1 sub-isosurface sheet at y = 7 (fill 50) + single nubs at y = 7 (fill 1, 36, 80) in brick (0,0,0).
        for (int z = 2; z < 7; z++)
        for (int x = 2; x < 7; x++)
            cells[box.Index(new(x, 7, z))] = Cell.Of(Stone, 50);
        cells[box.Index(new(10, 7, 10))] = Cell.Of(Stone, 1);
        cells[box.Index(new(12, 7, 10))] = Cell.Of(Stone, 36);
        cells[box.Index(new(14, 7, 10))] = Cell.Of(Stone, 80);

        var vol = new CellVolume(box, cells);
        var sel = Selection.Cuboid(new(1, 6, 1, 14, 3, 14));
        for (int dab = 0; dab < 3; dab++)
            vol = vol.Apply(EditOperations.Smooth(vol, sel, CellMask.All, new SinglePattern(Stone), 1.0));

        for (int z = 2; z < 7; z++)
        for (int x = 2; x < 7; x++)
            Assert.Equal(0, vol[new(x, 7, z)].Fill);
        Assert.Equal(0, vol[new(10, 7, 10)].Fill);
        Assert.Equal(0, vol[new(12, 7, 10)].Fill);
        Assert.Equal(0, vol[new(14, 7, 10)].Fill);
    }

    [Fact]
    public void Smooth_air_does_not_inflate_from_sub_isosurface_haze_or_sub_percent_pit_edges()
    {
        var box = new CellBox(-4, -4, -4, 16, 16, 16);
        var cells = new Cell[box.Count];
        // Pure sub-isosurface 4-neighbor ring (solidFaces == 0) around (4, 4, 4).
        cells[box.Index(new(3, 4, 4))] = Cell.Of(Stone, 120);
        cells[box.Index(new(5, 4, 4))] = Cell.Of(Stone, 120);
        cells[box.Index(new(4, 3, 4))] = Cell.Of(Stone, 120);
        cells[box.Index(new(4, 4, 3))] = Cell.Of(Stone, 120);

        // Flat solid floor y = 0 with two sub-isosurface side neighbors (solidFaces == 1) around (8, 1, 4).
        for (int z = 0; z < 11; z++)
        for (int x = 6; x < 11; x++)
            cells[box.Index(new(x, 0, z))] = Cell.Of(Stone, 255);
        cells[box.Index(new(7, 1, 4))] = Cell.Of(Stone, 110);
        cells[box.Index(new(9, 1, 4))] = Cell.Of(Stone, 110);

        // 4-face solid pit around (4, 8, 4) tested at w = 0.005 (< 0.01).
        cells[box.Index(new(3, 8, 4))] = Cell.Of(Stone, 255);
        cells[box.Index(new(5, 8, 4))] = Cell.Of(Stone, 255);
        cells[box.Index(new(4, 7, 4))] = Cell.Of(Stone, 255);
        cells[box.Index(new(4, 8, 3))] = Cell.Of(Stone, 255);

        var vol = new CellVolume(box, cells);
        Assert.Equal(0, EditOperations.SmoothCell(vol, new SinglePattern(Stone), 1.0, new(4, 4, 4), Cell.Air).Fill);
        Assert.Equal(0, EditOperations.SmoothCell(vol, new SinglePattern(Stone), 1.0, new(8, 1, 4), Cell.Air).Fill);
        Assert.Equal(0, EditOperations.SmoothCell(vol, new SinglePattern(Stone), 0.005, new(4, 8, 4), Cell.Air).Fill);
        Assert.Equal(0, EditOperations.FlattenCell(new SinglePattern(Stone), 6, 0.001, new(4, 4, 4), Cell.Air).Fill);
    }

    [Fact]
    public void Building_block_supports_only_one_hop_sub_isosurface_transitions_not_multi_hop_haze()
    {
        var box = new CellBox(-4, -4, -4, 16, 16, 16);
        var cells = new Cell[box.Count];
        // Building block at (4, 4, 4) inside brick (0, 0, 0).
        cells[box.Index(new(4, 4, 4))] = Cell.Of(143, 0);
        var oneHop = new CellPos(5, 4, 4);
        var twoHop = new CellPos(6, 4, 4);
        cells[box.Index(oneHop)] = Cell.Of(Stone, 50);
        cells[box.Index(twoHop)] = Cell.Of(Stone, 50);

        var vol = new CellVolume(box, cells);
        var cleared = vol.Apply(EditOperations.ClearFragments(vol, Selection.Cuboid(box), CellMask.All));
        Assert.Equal(50, cleared[oneHop].Fill);
        Assert.Equal(0, cleared[twoHop].Fill);
    }

    [Fact]
    public void Scale_25_soft_flatten_on_flat_ground_does_not_leave_sub_percent_air_or_brick_boundary_ghosts()
    {
        var box = new CellBox(-32, -8, -32, 65, 32, 65);
        var cells = new Cell[box.Count];
        // Flat ground stops at y = 7 (y % 8 == 7), leaving y >= 8 air in brick y_brick = 1..2.
        for (int z = box.Z; z < box.End.Z; z++)
        for (int y = box.Y; y < 8; y++)
        for (int x = box.X; x < box.End.X; x++)
            cells[box.Index(new(x, y, z))] = Cell.Of(Stone, 255);

        var vol = new CellVolume(box, cells);
        var center = new CellPos(0, 8, 0);
        var stroke = new BrushStroke(BrushKind.Flatten, center, 25, 1.0, FlattenY: 12);
        var weights = SoftWeights(center, 25, 1.0);
        var after = vol.Apply(BrushOperations.Stroke(vol, CellMask.All, new SinglePattern(Stone), stroke, weights));

        var visBricks = new HashSet<(int, int, int)>();
        var subBricks = new HashSet<(int, int, int)>();
        int weakFill1 = 0, unattached = 0;

        for (int z = box.Z; z < box.End.Z; z++)
        for (int y = box.Y; y < box.End.Y; y++)
        for (int x = box.X; x < box.End.X; x++)
        {
            var p = new CellPos(x, y, z);
            var c = after[p];
            var bk = (x >> 3, y >> 3, z >> 3);
            if (c.Fill >= 128) visBricks.Add(bk);
            else if (c.Class == MaterialClass.Terrain && c.Fill is >= 1 and <= 127)
            {
                subBricks.Add(bk);
                if (weights(p) < 0.01) weakFill1++;
                if (!TouchesVisibleSurface(after, p)) unattached++;
            }
        }

        Assert.Equal(0, weakFill1);
        Assert.Equal(0, unattached);
        Assert.All(subBricks, b => Assert.Contains(b, visBricks));
    }

    [Fact]
    public void Large_128_cube_smooth_and_repair_finish_quickly_and_iteratively()
    {
        var box = new CellBox(0, 0, 0, 128, 128, 128);
        var cells = new Cell[box.Count];
        for (int z = 0; z < 128; z++)
        for (int x = 0; x < 128; x++)
        {
            int h = 40 + (x >> 2);
            for (int y = 0; y < h; y++)
                cells[box.Index(x, y, z)] = Cell.Of(Stone, 255);
            // Multi-layer sub-isosurface haze cloud across the entire 128x128 surface.
            cells[box.Index(x, h, z)] = Cell.Of(Stone, 80);
            cells[box.Index(x, h + 1, z)] = Cell.Of(Stone, 40);
            cells[box.Index(x, h + 2, z)] = Cell.Of(Stone, 15);
        }
        var vol = new CellVolume(box, cells);
        var inner = Selection.Cuboid(new(1, 1, 1, 126, 126, 126));

        var timer = System.Diagnostics.Stopwatch.StartNew();
        var repaired = EditOperations.RepairGround(vol, inner, CellMask.All);
        var smoothed = EditOperations.Smooth(vol, inner, CellMask.All, new SinglePattern(Stone), 1.0);
        timer.Stop();

        Assert.NotEmpty(repaired);
        Assert.NotEmpty(smoothed);
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(10), $"128^3 RepairGround + Smooth took {timer.Elapsed.TotalSeconds:F2}s");
    }
}
