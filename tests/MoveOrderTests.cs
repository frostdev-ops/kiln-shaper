using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Ops;
using Xunit;
using CoreCell = KilnShaper.Core.Cell;
using SCellChange = KilnShaper.Core.CellChange;

namespace KilnShaper.Tests;

/// <summary>A move is written from the end it moves toward: wherever it is cut off for good (the server stops), every block
/// of it stands at its old place, its new place or both, never nowhere.</summary>
public sealed class MoveOrderTests
{
    private const int SizeX = 21, SizeY = 13, SizeZ = 18;

    public static TheoryData<int, int, int> Moves => new()
    {
        { 80, 0, 0 }, { -80, 0, 0 }, { 0, 0, 40 }, { 0, 0, -40 }, { 0, 30, 0 }, { 0, -30, 0 }, // clear of itself
        { 3, 0, 0 }, { -3, 0, 0 }, { 0, 5, 0 }, { 0, -5, 0 }, { 0, 0, 9 }, { 0, 0, -9 },       // over itself
        { 4, -9, 13 }, { -17, 2, -1 }, { 1, 1, -1 },
    };

    // Every cell its own voxel, so a missing one shows.
    private static Voxel House(int x, int y, int z)
    {
        int n = (z * SizeY + y) * SizeX + x;
        return Voxel.Of((byte)(1 + n % 100), (byte)(128 + n / 100));
    }

    private static Dictionary<CellPos, Voxel> World()
    {
        var world = new Dictionary<CellPos, Voxel>();
        for (int z = 0; z < SizeZ; z++)
        for (int y = 0; y < SizeY; y++)
        for (int x = 0; x < SizeX; x++) world[new CellPos(x - 7, y - 3, z + 5)] = House(x, y, z);
        return world;
    }

    private static KernelPlan Plan(Dictionary<CellPos, Voxel> world, CellPos by)
    {
        var after = world.Keys.ToDictionary(p => p, _ => default(Voxel));
        foreach (var (p, v) in world) after[new CellPos(p.X + by.X, p.Y + by.Y, p.Z + by.Z)] = v;
        var changes = after.Select(a => new SCellChange(a.Key.ToCore(), world.GetValueOrDefault(a.Key).ToCore(false), a.Value.ToCore(false))).ToList();
        return KernelPlan.From(changes, new CellBox(-200, -200, -200, 400, 400, 400));
    }

    [Theory]
    [MemberData(nameof(Moves))]
    public void Every_block_of_a_moved_build_stands_somewhere_after_each_engine_block(int dx, int dy, int dz) => Holds(new CellPos(dx, dy, dz), 8);

    [Theory]
    [MemberData(nameof(Moves))]
    public void Every_block_of_a_moved_build_stands_somewhere_after_each_chunk(int dx, int dy, int dz) => Holds(new CellPos(dx, dy, dz), CellIo.ChunkCells);

    private static void Holds(CellPos by, int edge)
    {
        var world = World();
        var all = world.Values.Select(v => v.Raw).ToHashSet();
        Assert.Equal(SizeX * SizeY * SizeZ, all.Count);
        var writes = CellIo.Chunks(Plan(world, by), edge, 0, moved: by);
        Assert.True(writes.Count > 1);
        foreach (var w in writes)
        {
            int i = 0;
            for (int z = w.Box.Z; z < w.Box.Z + w.Box.SizeZ; z++)
            for (int y = w.Box.Y; y < w.Box.Y + w.Box.SizeY; y++)
            for (int x = w.Box.X; x < w.Box.X + w.Box.SizeX; x++, i++)
                if (w.Mask[i]) world[new CellPos(x, y, z)] = w.After[i];
            var standing = world.Values.Select(v => v.Raw).ToHashSet();
            Assert.True(all.IsSubsetOf(standing), $"{all.Except(standing).Count()} blocks are nowhere after the write at {w.Box}");
        }
        Assert.Equal(all.Count, world.Values.Count(v => v.Raw != 0)); // moved whole
        foreach (var (p, v) in World()) Assert.Equal(v.Raw, world[new CellPos(p.X + by.X, p.Y + by.Y, p.Z + by.Z)].Raw);
    }

    [Fact]
    public void A_moves_patch_set_is_filled_one_engine_block_at_a_time()
    {
        var by = new CellPos(80, 0, 0);
        using var plan = Plan(World(), by);
        var set = new Fakes.FakePatchSet(new Fakes.FakeWorld(), 8);
        var groups = CellIo.Fill(plan, set, moved: by);
        Assert.Equal(Enumerable.Range(1, groups.Count), groups.Select(g => g.BlockEnd));
        Assert.Equal(set.Blocks, groups.Count);
    }
}
