using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;
using CoreCurve = KilnShaper.Core.Selections.Curve;
using CoreCurveSection = KilnShaper.Core.Selections.CurveSection;
using SCellPos = KilnShaper.Core.CellPos;

namespace KilnShaper.Tests;

/// <summary>perf-mod: big edits plan off the tick, on dense arrays, and write in chunks the mod paces; previews never
/// mutate, undo keeps one entry per operation, and a new aim, leaving or unloading cancels cleanly.</summary>
public sealed class PerfModTests
{
    private static readonly EntityId Root = new(5);
    private const byte Dirt = 5, Brick = 200;
    private readonly FakeWorld world = new();
    private readonly FakePermissions perms = new();
    private readonly FakeReplies replies = new();
    private readonly OperationRegistry registry = new();
    private readonly ShaperServerSettings settings = new();
    private readonly ShaperServices services;
    private readonly RequestPipeline pipe;
    private uint nextId = 1;

    public PerfModTests()
    {
        services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        CoreSelection.Register();
        pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), replies);
        perms.Grant(Root, ShaperNodes.Admin);
        for (int x = -2; x <= 12; x++)
        for (int z = -2; z <= 12; z++)
        for (int y = -4; y < 0; y++)
            world.Cells[new CellPos(x, y, z)] = Voxel.Of(Dirt, 255);
        // Unpainted building material: Kiln.Build's BlockAt calls every one of these a block.
        for (int x = 0; x < 10; x++) world.Cells[new CellPos(x, 0, 4)] = Voxel.Of(Brick, 0);
    }

    private Task<OperationOutcome> Run(string op, RequestFlags flags, long seed, params string[] words)
    {
        var p = KilnShaper.CommandLine.ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
        return pipe.Submit(new ShaperCaller(Root, "root"), new ShaperRequest(nextId++, p.Op, null, p.Args, flags | p.Flags, seed));
    }

    private async Task Select(int x0, int y0, int z0, int x1, int y1, int z1)
    {
        Assert.True((await Run("pos1", RequestFlags.None, 0, $"{x0},{y0},{z0}")).Ok);
        Assert.True((await Run("pos2", RequestFlags.None, 0, $"{x1},{y1},{z1}")).Ok);
    }

    [Fact]
    public async Task A_world_whose_voxels_tell_blocks_is_asked_no_block_lookups_and_unpainted_material_stays_a_block()
    {
        world.OccupancyFromVoxel = true;
        await Select(0, -1, 0, 9, 1, 9);
        var r = await Run("excavate", RequestFlags.None, 0, "ground");
        Assert.True(r.Ok, r.Text);
        Assert.Equal(0, world.BlockAsks);
        // Ground went; the unpainted bricks are blocks, which "excavate ground" leaves.
        Assert.Equal(Voxel.Of(Brick, 0).Raw, world.Cells[new CellPos(3, 0, 4)].Raw);
        Assert.True(world.Cells[new CellPos(3, -1, 3)].Raw == 0 || world.Cells[new CellPos(3, -1, 3)].Fill == 0);
    }

    [Fact]
    public async Task A_world_that_needs_block_lookups_still_gets_them()
    {
        world.OccupancyFromVoxel = false;
        await Select(0, -1, 0, 9, 1, 9);
        var r = await Run("excavate", RequestFlags.Preview, 0, "ground");
        Assert.True(r.Ok, r.Text);
        Assert.Equal(10, world.BlockAsks);
    }

    /// <summary>A gate that says when the work has come to it, then holds it.</summary>
    private static Task Held(SemaphoreSlim begun, Task hold)
    {
        begun.Release();
        return hold;
    }

    private Task<OperationOutcome> OnTick(TickThread tick, string op, RequestFlags flags, params string[] words) =>
        tick.Run(() => Run(op, flags, 7, words));

    [Fact]
    public async Task A_kernel_plans_and_builds_its_preview_off_the_tick_and_sends_pages_on_it()
    {
        using var tick = new TickThread();
        var tasks = new PoolTasks();
        services.Tasks = tasks;
        await Select(0, -2, 0, 9, 1, 9);
        var r = await OnTick(tick, "set", RequestFlags.Preview, "pattern=9");
        Assert.True(r.Ok, r.Text);
        Assert.Contains(tasks.Runs, x => x.Name == "shaper.plan" && x.Thread != tick.ThreadId);
        Assert.Contains(tasks.Runs, x => x.Name == "shaper.preview" && x.Thread != tick.ThreadId);
        Assert.NotEmpty(replies.PreviewThreads);
        Assert.All(replies.PreviewThreads, t => Assert.Equal(tick.ThreadId, t));
        world.AssertUntouched();
    }

    [Fact]
    public async Task A_kernel_apply_plans_off_the_tick_and_starts_its_write_on_the_tick()
    {
        using var tick = new TickThread();
        var tasks = new PoolTasks();
        services.Tasks = tasks;
        await Select(0, -2, 0, 9, 1, 9);
        var r = await OnTick(tick, "set", RequestFlags.None, "pattern=9");
        Assert.True(r.Ok, r.Text);
        Assert.Contains(tasks.Runs, x => x.Name == "shaper.plan" && x.Thread != tick.ThreadId);
        Assert.Equal([tick.ThreadId], world.PatchSets.SelectMany(s => s.Applies).Select(a => a.Thread).Distinct());
        Assert.Equal(Voxel.Of(9, 255).Raw, world.Cells[new CellPos(4, -1, 4)].Raw);
    }

    [Fact]
    public async Task A_paste_plans_off_the_tick()
    {
        using var tick = new TickThread();
        var tasks = new PoolTasks();
        services.Tasks = tasks;
        await Select(0, -2, 0, 3, -1, 3);
        Assert.True((await Run("copy", RequestFlags.None, 0)).Ok);
        var r = await OnTick(tick, "paste", RequestFlags.Preview, "at=0,2,0");
        Assert.True(r.Ok, r.Text);
        Assert.Contains(tasks.Runs, x => x.Name == "shaper.clipboard" && x.Thread != tick.ThreadId);
        Assert.Contains(tasks.Runs, x => x.Name == "shaper.preview");
        Assert.All(replies.PreviewThreads, t => Assert.Equal(tick.ThreadId, t));
        Assert.Contains(replies.Previews, p => p.Page.Kind == PreviewKind.Added);
    }

    [Fact]
    public async Task A_blueprints_first_decode_runs_off_the_tick_before_its_footprint_and_later_requests_reuse_it()
    {
        using var tick = new TickThread();
        var tasks = new PoolTasks();
        services.Tasks = tasks;
        DecodeCache.Clear();
        Assert.True(services.Schematics.Accept(Root, "warm_house",
            new Schematic(2, 1, 1, [Voxel.Of(9), Voxel.Of(5)], anchor: new CellPos(0, 0, 0)).ToBytes()));
        var r = await OnTick(tick, "schem", RequestFlags.Preview, "paste", "warm_house", "at=0,2,0");
        Assert.True(r.Ok, r.Text);
        Assert.Single(tasks.Runs, x => x.Name == "shaper.decode");
        Assert.All(tasks.Runs.Where(x => x.Name == "shaper.decode"), x => Assert.NotEqual(tick.ThreadId, x.Thread));
        var again = await OnTick(tick, "schem", RequestFlags.None, "paste", "warm_house", "at=0,2,0");
        Assert.True(again.Ok, again.Text);
        Assert.Single(tasks.Runs, x => x.Name == "shaper.decode");
        Assert.Equal(Voxel.Of(9).Raw, world.Cells[new CellPos(0, 2, 0)].Raw);
    }

    [Fact]
    public async Task A_blueprint_that_cant_be_read_is_still_refused_in_words_when_its_decode_runs_off_the_tick()
    {
        using var tick = new TickThread();
        services.Tasks = new PoolTasks();
        DecodeCache.Clear();
        // A different block size: the file is fine, the server refuses it.
        var odd = new Schematic(2, 1, 1, [Voxel.Of(9), Voxel.Of(5)], anchor: new CellPos(0, 0, 0), cellSize: world.CellSize * 2).ToBytes();
        Assert.True(services.Schematics.Accept(Root, "odd_house", odd));
        var r = await OnTick(tick, "schem", RequestFlags.Preview, "paste", "odd_house", "at=0,2,0");
        Assert.False(r.Ok);
        Assert.Contains("block size", r.Text);
    }

    [Fact]
    public void The_dense_plan_keeps_the_dictionary_plans_rules()
    {
        var bounds = new CellBox(0, 0, 0, 4, 4, 4);
        var stone = KilnShaper.Core.Cell.Of(9);
        var air = KilnShaper.Core.Cell.Air;
        var brick = KilnShaper.Core.Cell.Of(200, 0);
        List<KilnShaper.Core.CellChange> changes =
        [
            new(new(1, 1, 1), air, stone),
            new(new(1, 1, 1), air, brick),         // the first proposal wins
            new(new(9, 9, 9), air, stone),         // outside the bounds
            new(new(2, 2, 2), stone, stone),       // raw-identical: dropped
            new(new(3, 0, 2), brick, air),
            new(new(0, 3, 0), stone, KilnShaper.Core.Cell.Of(5)),
        ];
        using var plan = KernelPlan.From(changes, bounds, pooled: true);
        Assert.Equal(3, plan.Count);
        Assert.Equal((1, 1, 1), (plan.Added, plan.Removed, plan.Repainted));
        Assert.Equal(new CellBox(0, 0, 0, 4, 4, 3), plan.Box);
        Assert.True(plan.TryGet(new(1, 1, 1), out var c) && c.After == stone);
        Assert.False(plan.TryGet(new(2, 2, 2), out _));
        // Compare and write: a cell changed since the read is left alone.
        Assert.Equal(stone.Raw, plan.Edit(new(1, 1, 1), default).Raw);
        Assert.Equal(Voxel.Of(7, 255).Raw, plan.Edit(new(1, 1, 1), Voxel.Of(7, 255)).Raw);
        Assert.Equal(Voxel.Of(7, 255).Raw, plan.Edit(new(40, 1, 1), Voxel.Of(7, 255)).Raw);
        Assert.Equal(new[] { new CellPos(0, 3, 0), new CellPos(3, 0, 2), new CellPos(1, 1, 1) }.OrderBy(p => p.Z).ThenBy(p => p.Y).ThenBy(p => p.X),
            plan.Changes().Select(x => x.Position));
    }

    [Theory]
    [InlineData(100)]
    [InlineData(777)]
    [InlineData(50_000)]
    public void Faces_from_the_dense_plan_are_the_dictionary_plans_faces_in_the_same_order(int budget)
    {
        var rng = new Random(budget);
        var changes = new List<KilnShaper.Core.CellChange>();
        KilnShaper.Core.Cell Pick() => rng.Next(4) switch
        {
            0 => KilnShaper.Core.Cell.Air,
            1 => KilnShaper.Core.Cell.Of((byte)rng.Next(1, 30), (byte)rng.Next(1, 256)),
            2 => KilnShaper.Core.Cell.Of((byte)rng.Next(128, 256), (byte)rng.Next(0, 256)),
            _ => new KilnShaper.Core.Cell((ushort)(rng.Next(128, 256) | rng.Next(0, 4) << 8), false),
        };
        for (int i = 0; i < 6000; i++)
            changes.Add(new(new(rng.Next(-5, 25), rng.Next(0, 12), rng.Next(3, 30)), Pick(), Pick()));
        var bounds = new CellBox(-10, -10, -10, 60, 60, 60);
        using var plan = KernelPlan.From(changes, bounds);
        var dictionary = plan.Changes().ToDictionary(x => x.Position, x => x.Cell);
        var expected = ProposedSurface.Thin(ProposedSurface.Faces(dictionary), budget);
        var actual = ProposedSurface.Thinned(plan, budget, TestContext.Current.CancellationToken);
        Assert.Equal(expected.Keys.OrderBy(k => k), actual.Keys.OrderBy(k => k));
        foreach (var (kind, (faces, total)) in expected)
        {
            Assert.Equal(total, actual[kind].Total);
            Assert.Equal(faces, actual[kind].Faces);
        }
    }

    // ---- chunked writes and reads (direct cells) ----

    private static (int, int, int) ChunkOf(CellPos p) =>
        ((int)Math.Floor(p.X / 32.0), (int)Math.Floor(p.Y / 32.0), (int)Math.Floor(p.Z / 32.0));

    private RequestPipeline PipeWith(Func<Task> nextTick) =>
        new(services, new ShaperPolicy(perms, () => settings), replies, null, nextTick);

    private static async Task SelectOn(RequestPipeline p, int x0, int y0, int z0, int x1, int y1, int z1)
    {
        Assert.True((await Submit(p, 80, "pos1", RequestFlags.None, $"{x0},{y0},{z0}")).Ok);
        Assert.True((await Submit(p, 81, "pos2", RequestFlags.None, $"{x1},{y1},{z1}")).Ok);
    }

    private static Task<OperationOutcome> Submit(RequestPipeline p, uint id, string op, RequestFlags flags, params string[] words)
    {
        var parsed = KilnShaper.CommandLine.ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
        return p.Submit(new ShaperCaller(Root, "root"), new ShaperRequest(id, parsed.Op, null, parsed.Args, flags | parsed.Flags, 3));
    }

    [Fact]
    public async Task A_chunk_write_goes_to_each_changed_game_chunk_once_in_one_transaction()
    {
        world.PatchCells = false; // the chunk writes (a world without prepared block writes, and writes whose exact cells are told)
        await Select(20, -40, 20, 40, 1, 40);
        var r = await Run("set", RequestFlags.None, 0, "pattern=9");
        Assert.True(r.Ok, r.Text);
        var group = Assert.Single(world.Groups);
        Assert.Equal(1, group.Commits);
        Assert.Equal(77, r.JournalId);
        Assert.Equal(12, world.ChunkWrites.Count); // x and z: chunks 0 and 1; y: -2, -1 and 0
        foreach (var w in world.ChunkWrites)
        {
            Assert.Equal(ChunkOf(w.Box.Min), ChunkOf(new CellPos(w.Box.X + w.Box.SizeX - 1, w.Box.Y + w.Box.SizeY - 1, w.Box.Z + w.Box.SizeZ - 1)));
            Assert.Equal(CellWriteRefusal.None, w.Refusal);
        }
        Assert.Equal(world.ChunkWrites.Count, world.ChunkWrites.Select(w => ChunkOf(w.Box.Min)).Distinct().Count());
        Assert.Equal(21L * 42 * 21, world.ChunkWrites.Sum(w => w.Changed));
        Assert.Equal(21L * 42 * 21, r.CellsChanged);
        Assert.Equal(Voxel.Of(9, 255).Raw, world.Cells[new CellPos(33, -33, 33)].Raw);
    }

    [Fact]
    public async Task Chunk_writes_are_paced_by_the_servers_chunks_per_tick()
    {
        world.PatchCells = false;
        settings.EditChunksPerTick = 1;
        var p = PipeWith(async () => { world.Tick++; await Task.Yield(); });
        await SelectOn(p, 20, -40, 20, 40, 1, 40);
        var r = await Submit(p, 90, "set", RequestFlags.None, "pattern=9");
        Assert.True(r.Ok, r.Text);
        Assert.Equal(12, world.ChunkWrites.Count);
        Assert.Equal(12, world.ChunkWrites.Select(w => w.Tick).Distinct().Count());
    }

    [Fact]
    public async Task A_cell_changed_after_the_read_is_left_alone_and_the_rest_of_its_chunk_is_written()
    {
        world.PatchCells = false;
        bool once = false;
        world.BeforeWrite = _ =>
        {
            if (once) return;
            once = true;
            world.Cells[new CellPos(2, -1, 2)] = Voxel.Of(20, 255);
        };
        await Select(0, -2, 0, 9, -1, 9);
        var r = await Run("set", RequestFlags.None, 0, "pattern=9");
        Assert.True(r.Ok, r.Text);
        Assert.Equal(Voxel.Of(20, 255).Raw, world.Cells[new CellPos(2, -1, 2)].Raw);
        Assert.Equal(Voxel.Of(9, 255).Raw, world.Cells[new CellPos(3, -1, 2)].Raw);
        Assert.Equal(199, r.CellsChanged);
        Assert.Contains(world.ChunkWrites, w => w.Refusal == CellWriteRefusal.Changed);
        Assert.Single(world.Groups);
    }

    [Fact]
    public async Task Canceling_a_chunked_write_stops_it_at_once_and_keeps_what_it_wrote_as_one_undo_entry()
    {
        world.PatchCells = false;
        settings.EditChunksPerTick = 1;
        var ticked = new SemaphoreSlim(0);
        var go = new SemaphoreSlim(0);
        bool counting = false;
        var p = PipeWith(async () => { if (!counting) { await Task.Yield(); return; } world.Tick++; ticked.Release(); await go.WaitAsync(); });
        await SelectOn(p, 20, -40, 20, 40, 1, 40);
        counting = true;
        var running = Submit(p, 91, "set", RequestFlags.None, "pattern=9");
        Assert.True(await ticked.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Single(world.ChunkWrites);
        Assert.True(p.Cancel(Root, 0));
        var group = Assert.Single(world.Groups);
        Assert.Equal(1, group.Commits); // closed by the cancel itself, before any later tick
        go.Release(100);
        var r = await running;
        Assert.True(r.Ok, r.Text);
        Assert.StartsWith("Stopped partway", r.Text);
        Assert.Single(world.ChunkWrites);
        Assert.Equal(world.ChunkWrites[0].Changed, r.CellsChanged);
        Assert.Equal(1, group.Commits);
        Assert.True(group.Disposed);
    }

    [Fact]
    public async Task A_big_box_is_read_in_blocks_and_gives_the_same_plan_whatever_their_size()
    {
        await Select(0, -3, 0, 299, 0, 299);
        world.ReadsInPlace = false;
        var small = await Run("set", RequestFlags.Preview, 0, "pattern=9");
        Assert.True(small.Ok, small.Text);
        int blocks = world.Reads.Count;
        Assert.True(blocks > 1);
        Assert.All(world.Reads, b => Assert.True(b.Count <= CellIo.ReadBlockCells)); // below the large object size
        Assert.Equal(302L * 6 * 302, world.Reads.Sum(b => b.Count));
        var pages = replies.Previews.Select(p => Convert.ToHexString(p.Page.Data)).ToArray();
        Assert.NotEmpty(pages);
        replies.Previews.Clear();
        world.Reads.Clear();

        world.ReadsInPlace = true;
        var big = await Run("set", RequestFlags.Preview, 0, "pattern=9");
        Assert.True(big.Ok, big.Text);
        Assert.True(world.Reads.Count < blocks); // bigger blocks: no array for each
        Assert.Equal(302L * 6 * 302, world.Reads.Sum(b => b.Count));
        Assert.Equal(small.Text, big.Text);
        Assert.Equal(pages, replies.Previews.Select(p => Convert.ToHexString(p.Page.Data)).ToArray());
    }

    [Fact]
    public async Task A_selection_of_exactly_the_read_limit_is_not_refused()
    {
        world.OccupancyFromVoxel = true;
        await Select(0, 10, 0, 255, 73, 255);
        var r = await Run("set", RequestFlags.Preview, 0, "pattern=9");
        Assert.True(r.Ok, r.Text);
        Assert.Contains("4,194,304", r.Text);
        // review: its read box (a one-cell border) is over what Kiln.Build waits for in one call, so it loads in parts.
        Assert.True(world.Loads.Count > 1);
        Assert.All(world.Loads, b => Assert.Null(FakeWorld.KilnBoxRefusal(b)));
        Assert.Equal(258L * 66 * 258, world.Loads.Sum(b => b.Count));
    }

    [Fact]
    public async Task A_change_whose_read_box_one_array_cant_hold_is_refused_in_plain_words_before_anything_is_read()
    {
        // Smooth looks at its neighbours, so it works on the whole box at once (a fill this big goes in parts).
        await Select(0, 10, 0, 1999, 609, 1999);
        var r = await Run("smooth", RequestFlags.Preview, 0, "strength=1");
        Assert.Equal(RefusalCode.TooLarge, r.Code);
        Assert.Equal("Smooth area can't work on an area this big in one piece. Mark a smaller one, or do it in parts.", r.Text);
        Assert.Empty(world.Loads);
        Assert.Empty(world.Reads);
    }

    // ---- review: cancels ----

    [Fact]
    public async Task Canceling_a_move_while_its_cells_go_puts_it_all_back()
    {
        // A move half written would leave the area half moved: a cancel puts back what it wrote, as cut does.
        world.PatchCells = false;
        settings.EditChunksPerTick = 1;
        var ticked = new SemaphoreSlim(0);
        var go = new SemaphoreSlim(0);
        bool counting = false;
        var p = PipeWith(async () => { if (!counting) { await Task.Yield(); return; } world.Tick++; ticked.Release(); await go.WaitAsync(); });
        for (int x = 20; x <= 40; x++)
        for (int y = -40; y < 0; y++)
        for (int z = 20; z <= 40; z++)
            world.Cells[new CellPos(x, y, z)] = Voxel.Of(Dirt, 255);
        await SelectOn(p, 20, -40, 20, 40, -1, 40);
        counting = true;
        var running = Submit(p, 93, "move", RequestFlags.None, "40", "east");
        await UntilWritten(ticked, go);
        Assert.True(p.Cancel(Root, 0));
        Assert.Equal([77L], world.UndoneEntries);
        go.Release(100);
        var r = await running;
        Assert.False(r.Ok);
        Assert.Equal("Stopped. Everything it changed is back as it was.", r.Text);
        Assert.Equal([77L], world.UndoneEntries);
        Assert.Equal(1, Assert.Single(world.Groups).Commits);
    }

    [Fact]
    public async Task A_move_the_world_refuses_in_part_goes_back_whole()
    {
        // A zone refuses part of where it lands: kept half done, what it moved would be gone there (until Undo).
        world.PatchCells = false;
        for (int x = 20; x <= 40; x++)
        for (int y = -40; y < 0; y++)
        for (int z = 20; z <= 40; z++)
            world.Cells[new CellPos(x, y, z)] = Voxel.Of(Dirt, 255);
        world.RefuseIn = new CellBox(70, -40, 20, 4, 40, 21);
        await Select(20, -40, 20, 40, -1, 40);
        var r = await Run("move", RequestFlags.None, 0, "40", "east");
        Assert.False(r.Ok);
        Assert.Equal(RefusalCode.WorldRefused, r.Code);
        Assert.Equal("The world refused part of the change here (a protected area). Everything was put back.", r.Text);
        Assert.Equal([77L], world.UndoneEntries);
        // A plain set still does what it may and keeps it.
        var set = await Run("set", RequestFlags.None, 0, "pattern=9");
        Assert.True(set.Ok, set.Text);
        Assert.Equal([77L], world.UndoneEntries);
    }

    /// <summary>Lets the held ticks go one at a time until the edit has written its first chunk (a slow read may take a tick).</summary>
    private async Task UntilWritten(SemaphoreSlim ticked, SemaphoreSlim go)
    {
        while (true)
        {
            Assert.True(await ticked.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            if (world.ChunkWrites.Count > 0) return;
            go.Release();
        }
    }

    [Fact]
    public async Task A_cancel_whose_entry_cant_close_at_once_never_throws_and_the_entry_closes_on_the_next_tick()
    {
        world.PatchCells = false;
        settings.EditChunksPerTick = 1;
        world.FailCommits = 1;
        var ticked = new SemaphoreSlim(0);
        var go = new SemaphoreSlim(0);
        bool counting = false;
        var p = PipeWith(async () => { if (!counting) { await Task.Yield(); return; } world.Tick++; ticked.Release(); await go.WaitAsync(); });
        await SelectOn(p, 20, -40, 20, 40, 1, 40);
        counting = true;
        var running = Submit(p, 94, "set", RequestFlags.None, "pattern=9");
        await UntilWritten(ticked, go);
        Assert.True(p.Cancel(Root, 0));
        var group = Assert.Single(world.Groups);
        Assert.Equal(0, group.Commits);
        go.Release(100);
        var r = await running;
        Assert.True(r.Ok, r.Text);
        Assert.StartsWith("Stopped partway", r.Text);
        Assert.Single(world.ChunkWrites);
        Assert.Equal(1, group.Commits);
    }

    // ---- review: a library blueprint's file is read off the tick ----

    [Fact]
    public async Task A_library_blueprints_file_is_read_off_the_tick_once_per_request()
    {
        using var tick = new TickThread();
        var tasks = new PoolTasks();
        services.Tasks = tasks;
        DecodeCache.Clear();
        var library = new ThreadLibrary(new Schematic(2, 1, 1, [Voxel.Of(9), Voxel.Of(5)], anchor: new CellPos(0, 0, 0)).ToBytes());
        services.Library = library;
        var r = await OnTick(tick, "schem", RequestFlags.Preview, "paste", "tower", "at=0,2,0");
        Assert.True(r.Ok, r.Text);
        Assert.Single(library.Threads);
        Assert.All(library.Threads, t => Assert.NotEqual(tick.ThreadId, t));
        var missing = await OnTick(tick, "schem", RequestFlags.Preview, "paste", "no_such_thing", "at=0,2,0");
        Assert.False(missing.Ok);
        Assert.Contains("Couldn't find a blueprint called no_such_thing", missing.Text);
        Assert.All(library.Threads, t => Assert.NotEqual(tick.ThreadId, t));
    }

    private sealed class ThreadLibrary(byte[] tower) : IServerSchematicLibrary
    {
        public System.Collections.Concurrent.ConcurrentQueue<int> Threads { get; } = new();
        public bool Available => true;
        public string WhyUnavailable => "";
        public IReadOnlyList<string> CompletionNames => ["tower"];
        public SchematicPage List(int offset, int limit) => new([new("tower", "", tower.Length, DateTimeOffset.UnixEpoch)], 1);
        public bool TryLoad(string name, out byte[] bytes)
        {
            Threads.Enqueue(Environment.CurrentManagedThreadId);
            bytes = name == "tower" ? tower : [];
            return name == "tower";
        }
        public LibraryResult Save(string name, byte[] bytes, string authorName) => new(false, "Not used.");
        public LibraryResult Delete(string name) => new(false, "Not used.");
    }

    // perf-mod: counting a big curve's, sphere's, cylinder's or outline's cells runs off the tick.

    private Task<OperationOutcome> RunWith(SelectionWire selection, string op, RequestFlags flags, params string[] words)
    {
        var p = KilnShaper.CommandLine.ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
        return pipe.Submit(new ShaperCaller(Root, "root"), new ShaperRequest(nextId++, p.Op, selection, p.Args, flags | p.Flags, 7));
    }

    [Fact]
    public async Task A_new_sphere_selection_is_counted_off_the_tick_and_the_client_hears_its_count()
    {
        using var tick = new TickThread();
        var tasks = new PoolTasks();
        services.Tasks = tasks;
        await Select(0, 0, 0, 40, 40, 40);
        var r = await OnTick(tick, "sel", RequestFlags.None, "sphere");
        Assert.True(r.Ok, r.Text);
        Assert.Contains(tasks.Runs, x => x.Name == "shaper.count" && x.Thread != tick.ThreadId);
        var s = pipe.StateOf(Root).Selection!;
        Assert.Equal(SelectionShape.Ellipsoid, s.Shape);
        Assert.InRange(s.CellCount, 30_000, 41L * 41 * 41 - 1);
        Assert.Equal(s.CellCount, replies.Selections[^1].State.Cells);
        Assert.Contains(s.CellCount.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), r.Text);
    }

    [Fact]
    public async Task Curve_edits_count_off_the_tick_and_a_quick_next_point_still_builds_on_the_last()
    {
        using var tick = new TickThread();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool holding = false;
        using var begun = new SemaphoreSlim(0);
        var tasks = new PoolTasks { Gate = (name, _) => name == "shaper.count" && Volatile.Read(ref holding) ? Held(begun, hold.Task) : Task.CompletedTask };
        services.Tasks = tasks;
        // Thick (radius 30), every count goes to a task; the later ones wait.
        Assert.True((await OnTick(tick, "curve", RequestFlags.None, "add", "pos=0,0,0", "radius=30")).Ok);
        Volatile.Write(ref holding, true);
        var first = OnTick(tick, "curve", RequestFlags.None, "add", "pos=30,0,0");
        await begun.WaitAsync(TestContext.Current.CancellationToken); // one that hasn't begun would never run: its area is replaced
        Task<OperationOutcome>[] adds = [first, OnTick(tick, "curve", RequestFlags.None, "add", "pos=30,0,30")];
        // Every add is the player's selection at once; their counts wait.
        await tick.Run(() => Task.FromResult(0));
        Assert.All(adds, a => Assert.False(a.IsCompleted));
        hold.SetResult();
        foreach (var a in adds) Assert.True((await a).Ok, (await a).Text);
        var curve = CurveSelections.Held(pipe.StateOf(Root))!;
        Assert.Equal([new SCellPos(0, 0, 0), new SCellPos(30, 0, 0), new SCellPos(30, 0, 30)], curve.Points.Select(p => p.Cell));
        Assert.Equal(3, tasks.Runs.Count(x => x.Name == "shaper.count"));
        Assert.All(tasks.Runs, x => Assert.NotEqual(tick.ThreadId, x.Thread));
        var held = pipe.StateOf(Root).Selection!;
        Assert.Equal(held.ToWire(), replies.Selections[^1].State.Selection);
        Assert.Equal(held.CellCount, replies.Selections[^1].State.Cells);
    }

    [Fact]
    public async Task A_curve_sent_with_an_edit_is_counted_off_the_tick_before_its_checks()
    {
        using var tick = new TickThread();
        var tasks = new PoolTasks();
        services.Tasks = tasks;
        var curve = CoreCurve.Create([new(new SCellPos(0, -2, 0)), new(new SCellPos(60, -2, 0))], CoreCurveSection.Round, radius: 20);
        var r = await tick.Run(() => RunWith(CoreSelection.FromCurve(curve).ToWire(), "set", RequestFlags.Preview, "pattern=9"));
        Assert.True(r.Ok, r.Text);
        var runs = tasks.Runs.ToArray();
        Assert.Equal("shaper.count", runs[0].Name);
        Assert.NotEqual(tick.ThreadId, runs[0].Thread);
        Assert.Contains(runs, x => x.Name == "shaper.plan");
        world.AssertUntouched();
    }

    [Fact]
    public async Task Quick_selections_from_the_client_end_on_the_last_one_while_their_counts_run_off_the_tick()
    {
        using var tick = new TickThread();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var begun = new SemaphoreSlim(0);
        var tasks = new PoolTasks { Gate = (name, _) => name == "shaper.count" ? Held(begun, hold.Task) : Task.CompletedTask };
        services.Tasks = tasks;
        static SelectionWire Curve(int x) =>
            CoreSelection.FromCurve(CoreCurve.Create([new(new SCellPos(0, 0, 0)), new(new SCellPos(x, 0, 0))], radius: 30)).ToWire();
        var first = tick.Run(() => RunWith(Curve(40), "sel", RequestFlags.None));
        await begun.WaitAsync(TestContext.Current.CancellationToken); // one that hasn't begun would never run: its area is replaced
        var second = tick.Run(() => RunWith(Curve(50), "sel", RequestFlags.None));
        await tick.Run(() => Task.FromResult(0));
        Assert.False(first.IsCompleted);
        Assert.False(second.IsCompleted);
        Assert.Equal(Curve(50), pipe.StateOf(Root).Selection!.ToWire());
        hold.SetResult();
        Assert.True((await first).Ok);
        Assert.True((await second).Ok);
        Assert.Equal(Curve(50), pipe.StateOf(Root).Selection!.ToWire());
        Assert.Equal(Curve(50), replies.Selections[^1].State.Selection);
        Assert.All(tasks.Runs, x => Assert.NotEqual(tick.ThreadId, x.Thread));
    }

    // perf-mod item 3: a big kernel runs as two z slabs on two Kiln tasks.

    [Fact]
    public async Task A_big_kernel_plans_as_two_slabs_on_two_Kiln_tasks_and_changes_exactly_what_one_task_would()
    {
        var tasks = new PoolTasks();
        services.Tasks = tasks;
        await Select(0, -2, 0, 9, 1, 9);
        Assert.True((await Run("set", RequestFlags.Preview, 0, "pattern=9")).Ok);
        Assert.Single(tasks.Runs, x => x.Name == "shaper.plan");

        var serial = new PerfModTests();
        serial.services.Tasks = new PoolTasks { Parallelism = 1 };
        tasks.Runs.Clear();
        int pages = replies.Previews.Count;
        foreach (var f in new[] { this, serial }) await f.Select(0, -4, 0, 63, 59, 63);
        var preview = await Run("set", RequestFlags.Preview, 0, "pattern=9:2,10:1");
        var previewSerial = await serial.Run("set", RequestFlags.Preview, 0, "pattern=9:2,10:1");
        Assert.True(preview.Ok, preview.Text);
        Assert.Equal(2, tasks.Runs.Count(x => x.Name == "shaper.plan"));
        Assert.Equal(previewSerial.Text, preview.Text);
        Assert.Equal(serial.replies.Previews.Count, replies.Previews.Count - pages);
        world.AssertUntouched();

        var r = await Run("set", RequestFlags.None, 0, "pattern=9:2,10:1");
        var rs = await serial.Run("set", RequestFlags.None, 0, "pattern=9:2,10:1");
        Assert.True(r.Ok, r.Text);
        Assert.Equal(rs.Text, r.Text);
        Assert.Equal(serial.world.Cells.Count, world.Cells.Count);
        int differ = serial.world.Cells.Count(kv => !world.Cells.TryGetValue(kv.Key, out var v) || v.Raw != kv.Value.Raw);
        Assert.Equal(0, differ);
        Assert.Contains(world.Cells.Values, v => v.Raw == Voxel.Of(10, 255).Raw);
    }

    // perf-mod item 8: a newer automatic preview stops the running one.

    [Fact]
    public async Task A_newer_automatic_preview_stops_the_running_one_which_answers_as_replaced()
    {
        var ct = TestContext.Current.CancellationToken;
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var planning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int plans = 0;
        services.Tasks = new PoolTasks
        {
            Gate = async (name, cancel) =>
            {
                if (name != "shaper.plan" || Interlocked.Increment(ref plans) > 1) return;
                planning.TrySetResult();
                try { await hold.Task.WaitAsync(cancel); }
                catch (OperationCanceledException) { stopped.TrySetResult(); throw; }
            },
        };
        await Select(0, -2, 0, 9, 1, 9);
        var first = Run("set", RequestFlags.Preview, 0, "pattern=9", "preview.auto=1");
        await planning.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        var second = Run("set", RequestFlags.Preview, 0, "pattern=10", "preview.auto=1");
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        var r1 = await first.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Equal(RefusalCode.Busy, r1.Code);
        Assert.Contains("newer preview", r1.Text);
        var r2 = await second.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.True(r2.Ok, r2.Text);
        Assert.False(hold.Task.IsCompleted);
        world.AssertUntouched();
        Assert.Equal(2, plans);
    }

    [Fact]
    public async Task Leaving_stops_a_running_automatic_preview()
    {
        var ct = TestContext.Current.CancellationToken;
        var planning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        services.Tasks = new PoolTasks
        {
            Gate = async (name, cancel) =>
            {
                if (name != "shaper.plan") return;
                planning.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancel);
            },
        };
        await Select(0, -2, 0, 9, 1, 9);
        var first = Run("set", RequestFlags.Preview, 0, "pattern=9", "preview.auto=1");
        await planning.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        pipe.Forget(Root);
        var r = await first.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.False(r.Ok);
        world.AssertUntouched();
    }

    // perf-mod (box-cap review): a small shape counts at once on the tick; a new shape takes from the read budget before it
    // is counted, a box and corner clicks never do, and a request carrying the held shape counts nothing again.

    private static readonly EntityId Builder = new(81);

    private static SelectionWire Ball(int x, int size = 50) => new(SelectionShape.Ellipsoid, new CellBox(x, 0, 0, size, size, size), 1, []);

    private Func<string, SelectionWire?, RequestFlags, string[], Task<OperationOutcome>> BuilderOnFrozenClock()
    {
        perms.Grant(Builder, ShaperNodes.Use);
        var frozen = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), replies, () => 5_000);
        builderPipe = frozen;
        uint id = 9000;
        return (op, selection, flags, words) =>
        {
            var args = new ShaperArgs();
            for (int i = 0; i < words.Length; i++) args.Set(ShaperArgs.PositionalKey(i), words[i]);
            return frozen.Submit(new ShaperCaller(Builder, "builder"), new ShaperRequest(++id, op, selection, args, flags));
        };
    }

    private RequestPipeline? builderPipe;

    [Fact]
    public async Task A_small_shape_is_counted_at_once_without_a_task()
    {
        var tasks = new PoolTasks();
        services.Tasks = tasks;
        await Select(0, 0, 0, 19, 19, 19);
        var r = Run("sel", RequestFlags.None, 0, "sphere");
        Assert.True(r.IsCompletedSuccessfully);
        Assert.True((await r).Ok);
        Assert.DoesNotContain(tasks.Runs, x => x.Name == "shaper.count");
        Assert.True(pipe.StateOf(Root).Selection!.CellCountKnown);

        // One thick curve point is a ball: its estimate is small (one cross-section), its box is not; it goes to a task.
        var ball = await Run("curve", RequestFlags.None, 0, "add", "pos=0,0,0", "radius=40");
        Assert.True(ball.Ok, ball.Text);
        Assert.Contains(tasks.Runs, x => x.Name == "shaper.count");
    }

    [Fact]
    public async Task New_shapes_take_from_the_read_budget_before_counting_and_a_spent_budget_is_refused_in_plain_words()
    {
        var tasks = new PoolTasks();
        services.Tasks = tasks;
        var send = BuilderOnFrozenClock();
        for (int i = 0; i < RequestPipeline.ReadBurst; i++)
        {
            var ok = await send("sel", Ball(i * 60), RequestFlags.None, []);
            Assert.True(ok.Ok, ok.Text);
        }
        int counts = tasks.Runs.Count(x => x.Name == "shaper.count");
        Assert.Equal(RequestPipeline.ReadBurst, counts);

        var refused = await send("sel", Ball(9_000), RequestFlags.None, []);
        Assert.Equal(RefusalCode.RateLimited, refused.Code);
        Assert.Contains("Too many new shapes too fast. Try again in", refused.Text);
        Assert.Equal(Ball((RequestPipeline.ReadBurst - 1) * 60), builderPipe!.StateOf(Builder).Selection!.ToWire());

        // Corner clicks and box edits never take from it.
        Assert.True((await send("pos1", null, RequestFlags.None, ["0,0,0"])).Ok);
        Assert.True((await send("pos2", null, RequestFlags.None, ["20,20,20"])).Ok);
        Assert.True((await send("sel", null, RequestFlags.None, ["box"])).Ok);
        var grown = await send("expand", null, RequestFlags.None, ["2", "up"]);
        Assert.True(grown.Ok, grown.Text);

        // A new sphere from the box, or an edit carrying a new shape, is refused before anything counts it.
        var sphere = await send("sel", null, RequestFlags.None, ["sphere"]);
        Assert.Equal(RefusalCode.RateLimited, sphere.Code);
        Assert.Equal(SelectionShape.Cuboid, builderPipe.StateOf(Builder).Selection!.Shape);
        var edit = await send("set", Ball(5_000), RequestFlags.None, ["9"]);
        Assert.Equal(RefusalCode.RateLimited, edit.Code);
        Assert.Equal(counts, tasks.Runs.Count(x => x.Name == "shaper.count"));
        world.AssertUntouched();
    }

    [Fact]
    public async Task Requests_carrying_the_held_shape_count_nothing_again_and_take_nothing_from_the_budget()
    {
        var tasks = new PoolTasks();
        services.Tasks = tasks;
        var send = BuilderOnFrozenClock();
        Assert.True((await send("sel", Ball(0), RequestFlags.None, [])).Ok);
        var held = builderPipe!.StateOf(Builder).Selection!;
        for (int i = 0; i < RequestPipeline.ReadBurst * 2; i++)
        {
            var again = await send("sel", Ball(0), RequestFlags.None, []);
            Assert.True(again.Ok, again.Text);
        }
        var preview = await send("set", Ball(0), RequestFlags.Preview, ["9"]);
        Assert.NotEqual(RefusalCode.RateLimited, preview.Code);
        Assert.Single(tasks.Runs, x => x.Name == "shaper.count");
        Assert.Same(held, builderPipe.StateOf(Builder).Selection);
    }
}
