using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

public sealed class GhostVoxelBrushTests
{
    private const byte Stone = 2;

    [Fact]
    public async Task Brush_scale_25_soft_smooth_on_stone_leaves_no_unattached_sub_isosurface_ghosts()
    {
        var world = new FakeWorld { ApplyEdits = true, DirectCells = true, PatchCells = true };
        for (int z = -28; z <= 28; z++)
        for (int x = -28; x <= 28; x++)
        {
            int h = x < -4 ? 0 : (x < 6 ? (x + 4) * 2 : 20);
            if (z > 8) h = Math.Min(h, 8);
            for (int y = -22; y <= h; y++)
                world.Cells[new CellPos(x, y, z)] = y < h ? Voxel.Of(Stone, 255) : Voxel.Of(Stone, 0);
        }

        var registry = new OperationRegistry();
        var settings = new ShaperServerSettings();
        var services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        var perms = new FakePermissions();
        var root = new EntityId(5);
        perms.Grant(root, ShaperNodes.Admin);
        var pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());

        for (int dab = 1; dab <= 3; dab++)
        {
            var req = new ShaperRequest((uint)dab, "brush", null,
                new ShaperArgs().Set("kind", "smooth").Set("center", "0,6,0").Set("size", "25")
                    .Set("strength", "1").Set("falloff", "smooth").Set("material", Stone.ToString()).Set("stroke", "1"),
                RequestFlags.None);
            var outcome = await pipe.Submit(new ShaperCaller(root, "root"), req);
            Assert.True(outcome.Ok, outcome.Text);
        }

        bool TouchesVisible(CellPos p)
        {
            for (int dz = -1; dz <= 1; dz++)
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dy == 0 && dz == 0) continue;
                var q = new CellPos(p.X + dx, p.Y + dy, p.Z + dz);
                if (world.Cells.TryGetValue(q, out var n) && !n.IsBuilding && n.Fill >= 128) return true;
            }
            return false;
        }

        var visBricks = new HashSet<(int, int, int)>();
        var subBricks = new HashSet<(int, int, int)>();
        int unattached = 0;

        foreach (var (p, v) in world.Cells)
        {
            if (v.IsBuilding || v.Fill == 0) continue;
            var bk = (p.X >> 3, p.Y >> 3, p.Z >> 3);
            if (v.Fill >= 128) visBricks.Add(bk);
            else
            {
                subBricks.Add(bk);
                if (Math.Abs(p.X) < 27 && Math.Abs(p.Y) < 21 && Math.Abs(p.Z) < 27 && !TouchesVisible(p))
                    unattached++;
            }
        }

        Assert.Equal(0, unattached);
        Assert.All(subBricks, b => Assert.Contains(b, visBricks));
    }

    [Fact]
    public async Task Brick_boundary_cliff_smooth_and_repair_leave_zero_ghost_only_bricks()
    {
        var world = new FakeWorld { ApplyEdits = true, DirectCells = true, PatchCells = true };
        // Cliff wall stops right at x = 7 (brick face x % 8 == 7), floor stops at y = 7 (y % 8 == 7).
        for (int z = -8; z <= 23; z++)
        for (int x = -8; x <= 23; x++)
        {
            int h = x <= 7 ? 16 : 8;
            for (int y = -8; y < h; y++)
                world.Cells[new CellPos(x, y, z)] = Voxel.Of(Stone, 255);
        }
        // Pre-existing 1.4.1 sub-isosurface haze sitting at y = 8 (brick y_brick = 1) over x >= 8.
        for (int z = 8; z <= 15; z++)
        for (int x = 8; x <= 15; x++)
            world.Cells[new CellPos(x, 8, z)] = Voxel.Of(Stone, 36);
        // Keep all three dabs active after the haze is gone, without putting visible matter in
        // the ghost-only brick. The clean cliff cannot bleed into the empty brick any longer.
        world.Cells[new(5, 16, 8)] = Voxel.Of(Stone);

        var registry = new OperationRegistry();
        var settings = new ShaperServerSettings();
        var services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        var perms = new FakePermissions();
        var root = new EntityId(5);
        perms.Grant(root, ShaperNodes.Admin);
        var pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());

        for (int dab = 1; dab <= 3; dab++)
        {
            var req = new ShaperRequest((uint)dab, "brush", null,
                new ShaperArgs().Set("kind", "smooth").Set("center", "8,8,8").Set("size", "10")
                    .Set("strength", "1").Set("falloff", "smooth").Set("material", Stone.ToString()).Set("stroke", "1"),
                RequestFlags.None);
            var outcome = await pipe.Submit(new ShaperCaller(root, "root"), req);
            Assert.True(outcome.Ok, outcome.Text);
        }

        Assert.Equal(0, world.Cells.GetValueOrDefault(new(8, 8, 8)).Fill);
        Assert.Equal(255, world.Cells[new(8, 7, 8)].Fill);
        Assert.True(world.Cells[new(5, 16, 8)].Fill < 255);
        Assert.True((await pipe.Submit(new ShaperCaller(root, "root"),
            new ShaperRequest(10, "pos1", null, new ShaperArgs().Set("pos", "0,0,0"), RequestFlags.None))).Ok);
        Assert.True((await pipe.Submit(new ShaperCaller(root, "root"),
            new ShaperRequest(11, "pos2", null, new ShaperArgs().Set("pos", "15,15,15"), RequestFlags.None))).Ok);
        var repair = await pipe.Submit(new ShaperCaller(root, "root"),
            new ShaperRequest(12, "smooth", null, new ShaperArgs().Set("fragments", "yes"), RequestFlags.None));
        Assert.True(repair.Ok || repair.Code == RefusalCode.BadArguments, repair.Text);

        var visBricks = new HashSet<(int, int, int)>();
        var subBricks = new HashSet<(int, int, int)>();
        foreach (var (p, v) in world.Cells)
        {
            if (v.IsBuilding || v.Fill == 0) continue;
            var bk = (p.X >> 3, p.Y >> 3, p.Z >> 3);
            if (v.Fill >= 128) visBricks.Add(bk);
            else subBricks.Add(bk);
        }

        Assert.All(subBricks, b => Assert.Contains(b, visBricks));
    }
}
