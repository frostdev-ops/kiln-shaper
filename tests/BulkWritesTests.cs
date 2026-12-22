using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>s8-1218 item 1: on Kiln 32.18 (<see cref="IShaperWorld.PatchCells"/>) a change goes as one patch set filled off the
/// tick and applied a few engine blocks a call inside the edit's one transaction, paced by the edit's time; reads go straight
/// into the result. Unloaded blocks are waited for once, a refused call sends the rest chunk by chunk (a cut or move goes back
/// whole), and a cancel keeps what was written as one undo entry, as on the chunk path.</summary>
public sealed class BulkWritesTests
{
    private static readonly EntityId Root = new(5);
    private const byte Dirt = 5;
    private readonly FakeWorld world = new() { ApplyEdits = true, DirectCells = true, PatchCells = true, OccupancyFromVoxel = true };
    private readonly FakePermissions perms = new();
    private readonly FakeReplies replies = new();
    private readonly OperationRegistry registry = new();
    private readonly ShaperServerSettings settings = new();
    private readonly ShaperServices services;
    private uint nextId = 1;

    public BulkWritesTests()
    {
        services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        CoreSelection.Register();
        perms.Grant(Root, ShaperNodes.Admin);
    }

    private RequestPipeline Pipe(Func<Task>? nextTick = null) =>
        new(services, new ShaperPolicy(perms, () => settings), replies, null, nextTick ?? (async () => { world.Tick++; await Task.Yield(); }));

    private Task<OperationOutcome> Submit(RequestPipeline p, string op, RequestFlags flags, params string[] words)
    {
        var parsed = KilnShaper.CommandLine.ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
        return p.Submit(new ShaperCaller(Root, "root"), new ShaperRequest(nextId++, parsed.Op, null, parsed.Args, flags | parsed.Flags, 3));
    }

    private async Task Select(RequestPipeline p, int x0, int y0, int z0, int x1, int y1, int z1)
    {
        Assert.True((await Submit(p, "pos1", RequestFlags.None, $"{x0},{y0},{z0}")).Ok);
        Assert.True((await Submit(p, "pos2", RequestFlags.None, $"{x1},{y1},{z1}")).Ok);
    }

    private void Ground(int x0, int y0, int z0, int x1, int y1, int z1)
    {
        for (int x = x0; x <= x1; x++)
        for (int y = y0; y <= y1; y++)
        for (int z = z0; z <= z1; z++)
            world.Cells[new CellPos(x, y, z)] = Voxel.Of(Dirt, 255);
    }

    [Fact]
    public async Task A_patch_world_writes_the_whole_change_as_one_set_each_block_once_in_one_transaction()
    {
        var p = Pipe();
        await Select(p, 20, -40, 20, 40, 1, 40);
        var r = await Submit(p, "set", RequestFlags.None, "pattern=9");
        Assert.True(r.Ok, r.Text);
        Assert.Empty(world.Jobs);
        Assert.Empty(world.ChunkWrites);
        var set = Assert.Single(world.PatchSets);
        var group = Assert.Single(world.Groups);
        Assert.Equal(1, group.Commits);
        Assert.Equal(77, r.JournalId);
        Assert.All(set.Applies, a => Assert.Same(group.Options, a.Options));
        // x and z 20..40 touch blocks 16..40 (4 each); y -40..1 touches -40..0 (6): every block once.
        Assert.Equal(4 * 6 * 4, set.Blocks);
        Assert.Equal(set.Blocks, set.Applied.Count);
        Assert.Equal(set.Applied.Count, set.Applied.Distinct().Count());
        Assert.Equal(21L * 42 * 21, r.CellsChanged);
        Assert.Equal(Voxel.Of(9, 255).Raw, world.Cells[new CellPos(33, -33, 33)].Raw);
    }

    [Fact]
    public async Task The_set_is_filled_off_the_tick_and_applied_on_it()
    {
        using var tick = new TickThread();
        var tasks = new PoolTasks();
        services.Tasks = tasks;
        var p = Pipe(() => Task.CompletedTask);
        await Select(p, 0, -2, 0, 9, 1, 9);
        var r = await tick.Run(() => Submit(p, "set", RequestFlags.None, "pattern=9"));
        Assert.True(r.Ok, r.Text);
        var set = Assert.Single(world.PatchSets);
        Assert.Contains(tasks.Runs, x => x.Name == "shaper.patches" && x.Thread != tick.ThreadId);
        Assert.DoesNotContain(tasks.Runs, x => x.Name == "shaper.chunks");
        Assert.NotEmpty(set.AddThreads);
        Assert.All(set.AddThreads, t => Assert.NotEqual(tick.ThreadId, t));
        Assert.NotEmpty(set.Applies);
        Assert.All(set.Applies, a => Assert.Equal(tick.ThreadId, a.Thread));
        Assert.Equal(Voxel.Of(9, 255).Raw, world.Cells[new CellPos(4, -1, 4)].Raw);
    }

    [Fact]
    public async Task The_first_call_applies_the_ticks_time_worth_of_blocks_and_later_calls_size_themselves_by_what_they_took()
    {
        settings.EditMsPerTick = 2;
        var p = Pipe();
        await Select(p, 0, -16, 0, 127, -1, 127);
        var r = await Submit(p, "set", RequestFlags.None, "pattern=9");
        Assert.True(r.Ok, r.Text);
        var set = Assert.Single(world.PatchSets);
        // 2 ms at the first guess of 3 µs a block: about 666 blocks in the first call.
        Assert.InRange(set.Applies[0].Most, 600, (int)(2 / CellIo.FirstMsPerBlock));
        Assert.Equal(16 * 2 * 16, set.Applies.Sum(a => a.Applied));
        Assert.Equal(128L * 16 * 128, r.CellsChanged);
    }

    [Fact]
    public async Task Applies_are_paced_by_the_servers_chunks_per_tick_counted_as_blocks()
    {
        settings.EditChunksPerTick = 1;
        var p = Pipe();
        await Select(p, 20, -40, 20, 40, 1, 40);
        var r = await Submit(p, "set", RequestFlags.None, "pattern=9");
        Assert.True(r.Ok, r.Text);
        var set = Assert.Single(world.PatchSets);
        var perTick = set.Applies.GroupBy(a => a.Tick).Select(g => g.Sum(a => a.Applied)).ToArray();
        Assert.All(perTick, n => Assert.InRange(n, 1, CellIo.BlocksPerChunk(8)));
        Assert.Equal(2, perTick.Length); // 96 blocks: 64, then 32
        Assert.Equal(64, CellIo.BlocksPerChunk(8));
    }

    [Fact]
    public async Task A_cell_changed_after_the_read_is_left_alone_and_the_rest_of_its_block_is_written()
    {
        bool once = false;
        world.BeforeWrite = _ =>
        {
            if (once) return;
            once = true;
            world.Cells[new CellPos(2, -1, 2)] = Voxel.Of(20, 255);
        };
        Ground(0, -2, 0, 9, -1, 9);
        var p = Pipe();
        await Select(p, 0, -2, 0, 9, -1, 9);
        var r = await Submit(p, "set", RequestFlags.None, "pattern=9");
        Assert.True(r.Ok, r.Text);
        Assert.Equal(Voxel.Of(20, 255).Raw, world.Cells[new CellPos(2, -1, 2)].Raw);
        Assert.Equal(Voxel.Of(9, 255).Raw, world.Cells[new CellPos(3, -1, 2)].Raw);
        Assert.Equal(199, r.CellsChanged);
        Assert.Empty(world.ChunkWrites);
        Assert.Single(world.Groups);
    }

    [Fact]
    public async Task Blocks_whose_tiles_went_away_are_asked_for_again_and_the_edit_goes_on()
    {
        bool gone = false, writing = false;
        world.NotLoaded = b => gone && b.Contains(new CellPos(32, -8, 32));
        world.BeforeWrite = _ => { if (!writing) { writing = true; gone = true; } };
        world.OnLoad = _ => { if (writing) gone = false; };
        var p = Pipe();
        await Select(p, 20, -40, 20, 40, 1, 40);
        var r = await Submit(p, "set", RequestFlags.None, "pattern=9");
        Assert.True(r.Ok, r.Text);
        var set = Assert.Single(world.PatchSets);
        Assert.Contains(set.Applies, a => a.Applied == 0);
        Assert.Equal(21L * 42 * 21, r.CellsChanged);
        Assert.False(gone);
    }

    [Fact]
    public async Task Blocks_that_stay_unloaded_stop_the_edit_partway_and_keep_what_it_wrote()
    {
        bool reading = true;
        world.NotLoaded = b => !reading && b.Contains(new CellPos(32, -8, 32));
        var p = Pipe();
        await Select(p, 20, -40, 20, 40, 1, 40);
        world.BeforeWrite = _ => reading = false;
        var r = await Submit(p, "set", RequestFlags.None, "pattern=9");
        Assert.True(r.Ok, r.Text);
        Assert.StartsWith("Stopped partway", r.Text);
        Assert.Contains("unloaded", r.Text);
        Assert.InRange(r.CellsChanged, 1, 21L * 42 * 21 - 1);
        Assert.Equal(1, Assert.Single(world.Groups).Commits);
    }

    [Fact]
    public async Task A_call_the_world_refuses_sends_the_rest_chunk_by_chunk_so_only_the_refused_chunk_stays()
    {
        world.RefuseIn = new CellBox(36, -4, 36, 2, 2, 2); // inside chunk (1, -1, 1)
        var p = Pipe();
        await Select(p, 20, -40, 20, 40, 1, 40);
        var r = await Submit(p, "set", RequestFlags.None, "pattern=9");
        Assert.True(r.Ok, r.Text);
        var set = Assert.Single(world.PatchSets);
        Assert.Contains(set.Applies, a => a.Applied == 0);
        var refused = Assert.Single(world.ChunkWrites, w => w.Refusal == CellWriteRefusal.Refused);
        Assert.True(refused.Box.Contains(new CellPos(36, -4, 36)));
        Assert.StartsWith("Stopped partway (part of it is in a protected area)", r.Text);
        // Only that chunk's part of the change (x and z 32..40, y -32..-1) stays as it was.
        Assert.Equal(21L * 42 * 21 - 9L * 32 * 9, r.CellsChanged);
        Assert.False(world.Cells.TryGetValue(new CellPos(36, -4, 36), out var kept) && kept.Raw == Voxel.Of(9, 255).Raw);
        Assert.Equal(Voxel.Of(9, 255).Raw, world.Cells[new CellPos(20, -40, 20)].Raw);
        Assert.Equal(1, Assert.Single(world.Groups).Commits);
    }

    [Fact]
    public async Task A_move_the_world_refuses_in_part_still_goes_back_whole()
    {
        Ground(20, -40, 20, 40, -1, 40);
        world.RefuseIn = new CellBox(70, -40, 20, 4, 40, 21);
        var p = Pipe();
        await Select(p, 20, -40, 20, 40, -1, 40);
        var r = await Submit(p, "move", RequestFlags.None, "40", "east");
        Assert.False(r.Ok);
        Assert.Equal(RefusalCode.WorldRefused, r.Code);
        Assert.Equal("The world refused part of the change here (a protected area). Everything was put back.", r.Text);
        Assert.Equal([77L], world.UndoneEntries);
        Assert.Empty(world.ChunkWrites);
    }

    [Fact]
    public async Task Canceling_a_patch_write_stops_it_at_once_and_keeps_what_it_wrote_as_one_undo_entry()
    {
        settings.EditChunksPerTick = 1;
        var ticked = new SemaphoreSlim(0);
        var go = new SemaphoreSlim(0);
        bool counting = false;
        var p = Pipe(async () => { if (!counting) { await Task.Yield(); return; } world.Tick++; ticked.Release(); await go.WaitAsync(); });
        await Select(p, 20, -40, 20, 40, 1, 40);
        counting = true;
        var running = Submit(p, "set", RequestFlags.None, "pattern=9");
        while (true)
        {
            Assert.True(await ticked.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            if (world.PatchSets.Count > 0 && world.PatchSets[0].Applies.Count > 0) break;
            go.Release();
        }
        Assert.True(p.Cancel(Root, 0));
        var group = Assert.Single(world.Groups);
        Assert.Equal(1, group.Commits);
        go.Release(100);
        var r = await running;
        Assert.True(r.Ok, r.Text);
        Assert.StartsWith("Stopped partway", r.Text);
        var set = Assert.Single(world.PatchSets);
        Assert.Equal(64, set.Applies.Sum(a => a.Applied));
        Assert.Equal(1, group.Commits);
        Assert.True(group.Disposed);
    }

    [Fact]
    public async Task Reads_go_straight_into_the_result_in_bigger_parts_with_the_same_plan()
    {
        var p = Pipe();
        await Select(p, 0, -3, 0, 299, 0, 299);
        world.PatchCells = false;
        var chunkPath = await Submit(p, "set", RequestFlags.Preview, "pattern=9");
        int before = world.ReadIntos.Count;
        world.ReadsInPlace = true;
        var inPlace = await Submit(p, "set", RequestFlags.Preview, "pattern=9");
        Assert.True(inPlace.Ok, inPlace.Text);
        Assert.Equal(chunkPath.Text, inPlace.Text);
        var parts = world.ReadIntos.Skip(before).ToList();
        Assert.Contains(parts, b => b.Count > CellIo.ReadBlockCells);
        Assert.All(parts, b => Assert.True(b.Count <= CellIo.ReadIntoCells));
        Assert.Equal(302L * 6 * 302, parts.Sum(b => b.Count));
    }

    [Fact]
    public async Task A_tile_that_went_away_before_a_read_is_waited_for_once_more()
    {
        var p = Pipe();
        await Select(p, 0, -2, 0, 9, 1, 9);
        int loads = world.Loads.Count;
        world.ReadIntoMisses = new CellBox(0, -3, 0, 4, 4, 4);
        world.OnLoad = _ => { if (world.ReadIntoMissCount > 0) world.ReadIntoMisses = null; };
        var r = await Submit(p, "set", RequestFlags.None, "pattern=9");
        Assert.True(r.Ok, r.Text);
        Assert.Equal(1, world.ReadIntoMissCount);
        Assert.True(world.Loads.Count >= loads + 2); // the read's load, then the one for the part that went away
        Assert.Equal(Voxel.Of(9, 255).Raw, world.Cells[new CellPos(4, -1, 4)].Raw);
    }

    [Fact]
    public void A_set_is_filled_cube_by_cube_in_the_chunk_paths_order_and_its_groups_tell_the_blocks_done()
    {
        var plan = KernelPlan.Dense(new CellBox(-5, 0, 0, 70, 9, 40), cells =>
        {
            for (int i = 0; i < cells.Length; i += 3) cells[i] = KernelPlan.Pack(new(0, false), new(9, false));
        });
        var set = new FakePatchSet(world, 8);
        var cancel = TestContext.Current.CancellationToken;
        var groups = CellIo.Fill(plan, set, cancel);
        var chunks = CellIo.Chunks(plan, cancel);
        Assert.Equal(chunks.Select(c => (c.Box, c.Cells)), groups.Select(g => (g.Box, g.Cells)));
        Assert.Equal(plan.Count, set.Cells);
        Assert.Equal(set.Blocks, groups[^1].BlockEnd);
        Assert.True(groups.Zip(groups.Skip(1)).All(g => g.First.BlockEnd < g.Second.BlockEnd));
        // The rest after the first two groups, as the chunk path would write it.
        Assert.Equal(chunks.Skip(2).Select(c => c.Box), CellIo.Chunks(plan, CellIo.GroupEdge(8), 2, cancel).Select(c => c.Box));
        Assert.Equal(32, CellIo.GroupEdge(8));
        Assert.Equal(36, CellIo.GroupEdge(12));
        Assert.Equal(32, CellIo.GroupEdge(32));
    }
}
