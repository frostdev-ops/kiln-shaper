using Kiln;
using KilnShaper.CommandLine;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>PERF-7, PERF-9, PERF-10: what several players' edits take of the server together.</summary>
public sealed class EditShareTests
{
    private readonly FakeWorld world = new() { ApplyEdits = true, DirectCells = true, PatchCells = true, OccupancyFromVoxel = true };
    private readonly FakePermissions perms = new();
    private readonly ShaperServerSettings settings = new();
    private readonly ShaperServices services;
    private readonly RequestPipeline pipe;
    private uint nextId = 1;

    public EditShareTests()
    {
        var registry = new OperationRegistry();
        services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        for (uint p = 1; p <= 8; p++) perms.Grant(new(p), ShaperNodes.Admin);
        pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies(), null, async () => { world.Tick++; await Task.Yield(); });
    }

    private Task<OperationOutcome> Run(uint player, string op, RequestFlags flags, params string[] words)
    {
        var p = ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
        return pipe.Submit(new ShaperCaller(new(player), "p" + player), new ShaperRequest(Interlocked.Increment(ref nextId), p.Op, null, p.Args, flags | p.Flags, 1));
    }

    private async Task Select(uint player, CellBox box)
    {
        Assert.True((await Run(player, "pos1", RequestFlags.None, $"{box.X},{box.Y},{box.Z}")).Ok);
        Assert.True((await Run(player, "pos2", RequestFlags.None, $"{box.X + box.SizeX - 1},{box.Y + box.SizeY - 1},{box.Z + box.SizeZ - 1}")).Ok);
    }

    // ---- PERF-9: one time budget for all of them ----

    [Fact]
    public void Up_to_four_players_each_have_the_full_time_and_more_share_it_evenly()
    {
        var share = new EditShare();
        for (uint p = 1; p <= 4; p++) Assert.Equal(2, share.Take(new(p), 2, 0));
        for (uint p = 5; p <= 8; p++) share.Take(new(p), 2, 10);
        var all = Enumerable.Range(1, 8).Select(p => share.Take(new((uint)p), 2, 20)).ToArray();
        Assert.All(all, ms => Assert.Equal(1, ms));
        Assert.Equal(8, all.Sum());
        // Asking again is not another player.
        Assert.Equal(1, share.Take(new(1), 2, 20));
        // Four stopped: after a second the rest have the full time again.
        for (uint p = 1; p <= 4; p++) share.Take(new(p), 2, 900);
        Assert.Equal(1, share.Take(new(1), 2, 1000));
        Assert.Equal(2, share.Take(new(1), 2, 1100));
    }

    [Fact]
    public async Task Eight_edits_at_once_share_the_time_and_all_finish()
    {
        using var tick = new TickThread();
        settings.EditMsPerTick = 2;
        // 1,024 engine blocks each, more than a full share's first call.
        for (uint p = 1; p <= 8; p++) await Select(p, new CellBox(0, 64 * (int)p, 0, 128, 32, 128));
        var results = await tick.Run(() => Task.WhenAll(Enumerable.Range(1, 8).Select(p => Run((uint)p, "set", RequestFlags.None, "pattern=9"))));
        Assert.All(results, r => Assert.True(r.Ok, r.Text));
        Assert.Equal(8L * 128 * 32 * 128, world.Cells.Count(c => c.Value.Material == 9));
        // The last to start finds seven others: its first call asks for half the blocks one player alone gets.
        Assert.Equal(8, world.PatchSets.Count);
        Assert.InRange(world.PatchSets.Min(s => s.Applies[0].Most), 1, (int)(1 / CellIo.FirstMsPerBlock));
    }

    // ---- PERF-10: one player's preview leaves the other worker to someone else ----

    [Fact]
    public async Task A_big_preview_takes_one_worker_while_another_players_change_is_worked_out()
    {
        using var tick = new TickThread();
        int plans = 0;
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = new PoolTasks();
        services.Tasks = tasks;
        await Select(1, new CellBox(0, 0, 0, 8, 8, 8));
        await Select(2, new CellBox(0, 0, 0, 64, 64, 64));

        // Alone: two halves on two workers.
        Assert.True((await tick.Run(() => Run(2, "set", RequestFlags.Preview, "pattern=9"))).Ok);
        Assert.Equal(2, tasks.Runs.Count(r => r.Name == "shaper.plan"));

        tasks.Gate = async (name, _) =>
        {
            if (name != "shaper.plan" || Interlocked.Increment(ref plans) != 1) return;
            started.SetResult();
            await held.Task;
        };
        var first = tick.Run(() => Run(1, "set", RequestFlags.Preview, "pattern=9"));
        await started.Task;
        Assert.True((await tick.Run(() => Run(2, "set", RequestFlags.Preview, "pattern=9"))).Ok);
        Assert.Equal(2, plans); // player 1's one, and one for player 2
        held.SetResult();
        Assert.True((await first).Ok);
    }

    // ---- PERF-7: materials are only counted when someone pays for them ----

    [Fact]
    public async Task An_edit_nobody_pays_for_counts_no_materials()
    {
        using var tick = new TickThread();
        var tasks = new PoolTasks();
        services.Tasks = tasks;
        await Select(1, new CellBox(0, 0, 0, 8, 8, 8));
        Assert.True((await tick.Run(() => Run(1, "set", RequestFlags.None, "pattern=9"))).Ok);
        Assert.DoesNotContain(tasks.Runs, r => r.Name == "shaper.materials");
        settings.RequireMaterials = true;
        await tick.Run(() => Run(1, "set", RequestFlags.None, "pattern=10"));
        Assert.Contains(tasks.Runs, r => r.Name == "shaper.materials" && r.Thread != tick.ThreadId);
    }
}
