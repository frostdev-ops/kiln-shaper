using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Undo must take back visible smoothing, not just the last tiny dab of a held stroke.</summary>
public sealed class SmoothUndoTests
{
    private static readonly EntityId Player = new(5);
    private readonly FakeWorld world = new() { ApplyEdits = true, DirectCells = true, PatchCells = true, OccupancyFromVoxel = true };
    private readonly ShaperServerSettings settings = new();
    private readonly FakeGuard guard = new();
    private readonly RequestPipeline pipe;
    private Func<Task> nextTick = () => Task.CompletedTask;
    private uint id;

    public SmoothUndoTests()
    {
        world.CellHistory = new FakeCellHistory(world);
        var registry = new OperationRegistry();
        var services = new ShaperServices(world, guard, new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        var permissions = new FakePermissions();
        permissions.Grant(Player, ShaperNodes.Admin);
        pipe = new RequestPipeline(services, new ShaperPolicy(permissions, () => settings), new FakeReplies(), null, () => nextTick());
        CoreSelection.Register();
        for (int z = -4; z <= 4; z++)
        for (int y = -4; y <= 0; y++)
        for (int x = -4; x <= 4; x++)
            if (y < 0 || x == 0 && z == 0) world.Cells[new(x, y, z)] = Voxel.Of(5);
    }

    private Task<OperationOutcome> Run(string op, RequestFlags flags = RequestFlags.None, params string[] words)
    {
        var parsed = KilnShaper.CommandLine.ShaperCommandLine.Parse(words, op, false, out var error)!;
        Assert.NotNull(parsed);
        Assert.True(string.IsNullOrEmpty(error), error);
        return pipe.Submit(new ShaperCaller(Player, "builder"), new ShaperRequest(++id, parsed.Op, null, parsed.Args, flags | parsed.Flags, 3));
    }

    private Task<OperationOutcome> Dab(long stroke = 12) => Run("brush", RequestFlags.None, "kind=smooth", "at=0,0,0", "size=3", "strength=.4", $"stroke={stroke}");
    private Task<OperationOutcome> End(long stroke = 12) => Run("brush", RequestFlags.None, "stroke.end=1", $"stroke={stroke}");
    private Dictionary<CellPos, Voxel> Snapshot() => world.Cells.Where(c => c.Value.Raw != 0).ToDictionary();
    private string Owner => ShaperCaller.OwnerOf(Player);

    [Theory]
    [InlineData("area")]
    [InlineData("none")]
    [InlineData("smooth")]
    public async Task Smooth_moves_fill_into_a_dip_and_history_restores_both_ends(string tool)
    {
        var peak = new CellPos(0, 0, 0);
        var dip = new CellPos(1, -1, 0);
        world.Cells[dip] = Voxel.Of(5, 0);
        var before = Snapshot();
        if (tool == "area")
        {
            Assert.True((await Run("pos1", RequestFlags.None, "-3,-3,-3")).Ok);
            Assert.True((await Run("pos2", RequestFlags.None, "3,2,3")).Ok);
            Assert.True((await Run("smooth", RequestFlags.None, "strength=.5", "material=9")).Ok);
        }
        else
        {
            for (int i = 0; i < 4; i++)
            {
                var dab = await Run("brush", RequestFlags.None, "kind=smooth", "at=0,0,0", "size=3",
                    "strength=.5", "material=9", $"falloff={tool}", "stroke=12");
                Assert.True(dab.Ok, dab.Text);
            }
            Assert.True((await End()).Ok);
        }
        var after = Snapshot();
        Assert.True(after[peak].Fill < before[peak].Fill);
        Assert.True(after[dip].Fill > 0);
        Assert.Equal(9, after[dip].Material);
        Assert.Equal(before.Values.Sum(v => v.Fill), after.Values.Sum(v => v.Fill));
        Assert.Single(world.History(Owner));
        Assert.True((await Run("undo")).Ok);
        Assert.Equal(before, Snapshot());
        Assert.True((await Run("redo")).Ok);
        Assert.Equal(after, Snapshot());
    }

    [Theory]
    [InlineData("area")]
    [InlineData("none")]
    [InlineData("smooth")]
    public async Task Smooth_fills_two_cell_pit_and_steep_slope_foot_with_single_undo(string tool)
    {
        // Rebuild a padded 1:1 slope on x >= 1 and a 2-cell deep pit at (-2, -2..-1, 0) in flat ground y < 0.
        world.Cells.Clear();
        for (int z = -7; z <= 7; z++)
        for (int x = -7; x <= 7; x++)
        {
            int top = x >= 1 ? x : 0;
            if (x == -2 && z == 0) top = -2;
            for (int y = -6; y < top; y++) world.Cells[new(x, y, z)] = Voxel.Of(5);
        }
        var pitBottom = new CellPos(-2, -2, 0);
        var pitUpper = new CellPos(-2, -1, 0);
        var slopeFoot = new CellPos(0, 0, 0);
        var before = Snapshot();
        if (tool == "area")
        {
            Assert.True((await Run("pos1", RequestFlags.None, "-4,-4,-4")).Ok);
            Assert.True((await Run("pos2", RequestFlags.None, "4,4,4")).Ok);
            for (int i = 0; i < 12; i++)
                Assert.True((await Run("smooth", RequestFlags.None, "strength=.5", "material=9")).Ok);
        }
        else
        {
            for (int i = 0; i < 12; i++)
            {
                var dab = await Run("brush", RequestFlags.None, "kind=smooth", "at=-1,0,0", "size=4.5",
                    "strength=.5", "material=9", $"falloff={tool}", "stroke=12");
                Assert.True(dab.Ok, dab.Text);
            }
            Assert.True((await End()).Ok);
        }
        var after = Snapshot();
        Assert.Equal(255, after.GetValueOrDefault(pitBottom).Fill);
        Assert.True(after.GetValueOrDefault(pitUpper).Fill > 0, $"Upper pit layer stayed at {after.GetValueOrDefault(pitUpper).Fill}");
        Assert.True(after.GetValueOrDefault(slopeFoot).Fill > 0, $"1:1 slope foot stayed at {after.GetValueOrDefault(slopeFoot).Fill}");
        Assert.Equal(9, after[pitUpper].Material);
        Assert.Equal(9, after[slopeFoot].Material);
        Assert.Equal(before.Values.Sum(v => v.Fill), after.Values.Sum(v => v.Fill));
        int steps = tool == "area" ? 12 : 1;
        Assert.Equal(steps, world.History(Owner).Count);
        for (int i = 0; i < steps; i++) Assert.True((await Run("undo")).Ok);
        Assert.Equal(before, Snapshot());
        for (int i = 0; i < steps; i++) Assert.True((await Run("redo")).Ok);
        Assert.Equal(after, Snapshot());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task One_undo_restores_a_whole_smooth_stroke_and_redo_reapplies_it(bool patches)
    {
        world.PatchCells = patches;
        var before = Snapshot();
        for (int i = 0; i < 5; i++)
        {
            var dab = await Dab();
            Assert.True(dab.Ok, dab.Text);
        }
        var after = Snapshot();
        Assert.NotEqual(before, after);
        // The assertion is deliberately before the release signal: dabs must already share a transaction.
        Assert.Single(world.Groups);
        Assert.True((await End()).Ok);
        var entry = Assert.Single(world.History(Owner));
        Assert.Equal("Smooth", entry.Label);
        var undone = await Run("undo");
        Assert.True(undone.Ok, undone.Text);
        Assert.Contains("Undid Smooth", undone.Text);
        Assert.Equal(before, Snapshot());
        Assert.Empty(world.History(Owner));
        Assert.True((await Run("redo")).Ok);
        Assert.Equal(after, Snapshot());
    }

    [Fact]
    public async Task Panel_undo_preview_and_apply_reverse_a_whole_smooth_stroke()
    {
        var before = Snapshot();
        for (int i = 0; i < 3; i++) Assert.True((await Dab()).Ok);
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        Assert.True(panel.Stage(new("undo"))); // footer, History tab and History ring all use this path
        var sent = Assert.Single(session.Sent);
        var preview = await Run(sent.Op, sent.Flags);
        Assert.True(preview.Ok, preview.Text);
        Assert.Contains("Smooth", preview.Text);
        Assert.Equal(1, preview.Data!.GetInt("steps"));
        session.Answer(sent.Id, data: preview.Data);
        panel.Tick();
        Assert.True(panel.Apply());
        var apply = session.Sent[1];
        Assert.False(apply.Flags.HasFlag(RequestFlags.Preview));
        Assert.Equal(preview.Data.Get("to"), apply.Args.Get("to"));
        Assert.True((await Run(apply.Op, apply.Flags, $"to={apply.Args.Get("to")}")).Ok);
        Assert.Equal(before, Snapshot());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Area_smooth_and_set_both_make_a_reversible_entry(bool patches)
    {
        world.PatchCells = patches;
        Assert.True((await Run("pos1", RequestFlags.None, "-3,-3,-3")).Ok);
        Assert.True((await Run("pos2", RequestFlags.None, "3,2,3")).Ok);
        foreach (string op in new[] { "smooth", "set" })
        {
            var before = Snapshot();
            var edit = await Run(op, RequestFlags.None, op == "set" ? "pattern=9" : "strength=.7");
            Assert.True(edit.Ok, edit.Text);
            Assert.True(edit.JournalId > 0);
            var entry = Assert.Single(world.History(Owner));
            Assert.Equal(op == "set" ? "Fill" : "Smooth area", entry.Label);
            Assert.True((await Run("undo")).Ok);
            Assert.Equal(before, Snapshot());
        }
    }

    [Fact]
    public async Task Later_changes_win_when_a_smooth_stroke_is_undone_and_redone()
    {
        Assert.True((await Dab()).Ok);
        Assert.True((await Dab()).Ok);
        Assert.True((await End()).Ok);
        var changed = world.Written.Keys.First();
        world.Cells[changed] = Voxel.Of(9);
        Assert.True((await Run("undo")).Ok);
        Assert.Equal(Voxel.Of(9), world.Cells[changed]);
        Assert.True((await Run("redo")).Ok);
        Assert.Equal(Voxel.Of(9), world.Cells[changed]);
    }

    [Fact]
    public async Task A_new_press_starts_a_new_entry_and_an_old_release_cannot_close_it()
    {
        Assert.True((await Dab(12)).Ok);
        Assert.True((await Dab(13)).Ok);
        Assert.True((await End(12)).Ok);
        Assert.True((await Dab(13)).Ok);
        Assert.Equal(2, world.Groups.Count);
        Assert.True((await End(13)).Ok);
        Assert.Equal(2, world.History(Owner).Count);
        Assert.All(world.Groups, g => Assert.Equal(1, g.Commits));
    }

    [Fact]
    public async Task Leaving_closes_the_stroke_before_dropping_the_players_history()
    {
        Assert.True((await Dab()).Ok);
        pipe.Forget(Player);
        Assert.Equal(1, Assert.Single(world.Groups).Commits);
        Assert.Empty(world.History(Owner));
        Assert.All(world.Groups, g => Assert.True(g.Disposed));
    }

    [Fact]
    public async Task A_lost_release_closes_before_another_edit_without_merging_the_two()
    {
        var before = Snapshot();
        Assert.True((await Dab()).Ok);
        Assert.True((await Dab()).Ok);
        var smoothed = Snapshot();
        await Run("pos1", RequestFlags.None, "-1,-1,-1");
        await Run("pos2", RequestFlags.None, "1,1,1");
        Assert.True((await Run("set", RequestFlags.None, "pattern=9")).Ok);
        Assert.Equal(2, world.History(Owner).Count);
        Assert.True((await Run("undo")).Ok);
        Assert.Equal(smoothed, Snapshot());
        Assert.True((await Run("undo")).Ok);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task Crossing_a_base_edge_keeps_one_stroke_with_each_dabs_checked_flags()
    {
        var before = Snapshot();
        Assert.True((await Dab()).Ok);
        guard.Bases.Add(new TouchedBase("Base", new(-3, -3, -3, 7, 7, 7), true, ""));
        Assert.True((await Dab()).Ok);
        guard.Bases.Clear();
        Assert.True((await Dab()).Ok);
        Assert.Single(world.Groups);
        Assert.Equal(3, world.PatchSets.Count);
        Assert.All(world.PatchSets[0].Applies, a => Assert.False(a.Options.Flags.HasFlag(BuildFlags.InBases)));
        Assert.All(world.PatchSets[1].Applies, a => Assert.True(a.Options.Flags.HasFlag(BuildFlags.InBases)));
        Assert.All(world.PatchSets[2].Applies, a => Assert.False(a.Options.Flags.HasFlag(BuildFlags.InBases)));
        Assert.True((await End()).Ok);
        Assert.True((await Run("undo")).Ok);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task A_no_change_dab_does_not_discard_the_strokes_earlier_changes()
    {
        var before = Snapshot();
        Assert.True((await Dab()).Ok);
        var noChange = await Run("brush", RequestFlags.None, "kind=smooth", "at=0,0,0", "size=3", "strength=0", "stroke=12");
        Assert.False(noChange.Ok);
        Assert.True((await End()).Ok);
        Assert.Single(world.History(Owner));
        Assert.True((await Run("undo")).Ok);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task Cells_kept_during_a_patch_apply_are_not_captured_by_the_strokes_undo()
    {
        var before = Snapshot();
        var cell = new CellPos(0, 0, 0);
        world.BeforeWrite = _ => { world.Cells[cell] = Voxel.Of(9); world.BeforeWrite = null; };
        Assert.True((await Dab()).Ok);
        Assert.True((await End()).Ok);
        Assert.True((await Run("undo")).Ok);
        before[cell] = Voxel.Of(9);
        Assert.Equal(before, Snapshot());
    }

    [Theory]
    [InlineData(true, "set")]
    [InlineData(false, "set")]
    [InlineData(true, "smooth")]
    [InlineData(false, "smooth")]
    public async Task Large_area_operations_use_one_entry_and_undo_the_whole_area(bool patches, string op)
    {
        world.PatchCells = patches;
        settings.EditPartCells = 32768;
        var before = Snapshot();
        await Run("pos1", RequestFlags.None, "0,-4,0");
        await Run("pos2", RequestFlags.None, "69,3,69");
        var result = await Run(op, RequestFlags.None, op == "set" ? "pattern=9" : "strength=.7");
        Assert.True(result.Ok, result.Text);
        if (op == "set") Assert.True(result.Data!.GetInt("parts") > 1);
        else Assert.False(result.Data!.Has("parts")); // Smooth slices one immutable read; it does not stream changed parts.
        Assert.Single(world.Groups);
        Assert.Single(world.History(Owner));
        Assert.True((await Run("undo")).Ok);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task Canceling_a_dab_commits_the_stroke_at_once_and_its_partial_write_is_undoable()
    {
        for (int z = -25; z <= 25; z++)
        for (int x = -25; x <= 25; x++)
        for (int y = -3; y < 0; y++) world.Cells[new(x, y, z)] = Voxel.Of(5);
        // Put peaks in several chunks. A clean plane no longer generates writes to pause between.
        for (int z = -20; z <= 20; z += 5)
        for (int x = -20; x <= 20; x += 5) world.Cells[new(x, 0, z)] = Voxel.Of(5);
        // A single surface layer can fit in the 64-block tick allowance. Hold the next block
        // after the first actual write so the cancellation point is deterministic.
        world.NotLoaded = _ => world.PatchSets.Any(s => s.Applied.Count > 0);
        settings.EditChunksPerTick = 1;
        settings.EditMsPerTick = 50;
        var before = Snapshot();
        var paused = new TaskCompletionSource();
        var resume = new TaskCompletionSource();
        nextTick = () =>
        {
            if (!world.PatchSets.Any(s => s.Applied.Count > 0)) return Task.CompletedTask;
            paused.TrySetResult();
            return resume.Task;
        };
        var running = Run("brush", RequestFlags.None, "kind=smooth", "size=24", "strength=.4", "at=0,0,0", "stroke=12");
        await paused.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var busy = await Run("undo", RequestFlags.Preview);
        Assert.False(busy.Ok);
        Assert.Equal(RefusalCode.Busy, busy.Code);
        Assert.True(pipe.Cancel(Player, 0));
        Assert.Equal(1, Assert.Single(world.Groups).Commits);
        world.NotLoaded = null;
        resume.SetResult();
        var partial = await running;
        Assert.True(partial.Ok, partial.Text);
        Assert.StartsWith("Stopped partway", partial.Text);
        Assert.True((await Run("undo")).Ok);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task Stopping_the_server_closes_idle_brush_transactions()
    {
        Assert.True((await Dab()).Ok);
        Assert.True((await Dab()).Ok);
        pipe.Clear();
        Assert.Equal(1, Assert.Single(world.Groups).Commits);
        Assert.True(world.Groups[0].Disposed);
    }

    [Theory]
    [InlineData("undo")]
    [InlineData("redo")]
    public async Task Queued_history_keeps_new_dabs_and_history_requests_out_until_it_finishes(string op)
    {
        var before = Snapshot();
        Assert.True((await Dab()).Ok);
        Assert.True((await End()).Ok);
        if (op == "redo") Assert.True((await Run("undo")).Ok);
        var turn = new TaskCompletionSource();
        world.HistoryTurn = turn.Task;
        var running = Run(op);
        Assert.False(running.IsCompleted);
        var dab = await Dab(13);
        var history = await Run("history");
        var repeated = Run(op);
        turn.SetResult();
        var result = await running;
        var again = await repeated;
        Assert.True(result.Ok, result.Text);
        Assert.False(dab.Ok);
        Assert.Equal(RefusalCode.Busy, dab.Code);
        Assert.Equal(RefusalCode.Busy, history.Code);
        Assert.Equal(RefusalCode.Busy, again.Code);
        if (op == "undo") Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task Cancel_between_dabs_closes_and_releases_the_stroke()
    {
        var before = Snapshot();
        Assert.True((await Dab()).Ok);
        Assert.True(pipe.Cancel(Player, 0));
        Assert.Equal(1, Assert.Single(world.Groups).Commits);
        Assert.False(pipe.StateOf(Player).Extra.ContainsKey("brush.history"));
        Assert.True((await Run("undo")).Ok);
        Assert.Equal(before, Snapshot());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Release_while_a_dab_is_still_planning_closes_one_whole_stroke(bool continuation)
    {
        var before = Snapshot();
        if (continuation) Assert.True((await Dab()).Ok);
        world.OccupancyFromVoxel = false;
        var resume = new TaskCompletionSource();
        nextTick = () => resume.Task; // pause before occupancy/planning, before CellIo borrows the transaction
        var running = Dab();
        Assert.False(running.IsCompleted);
        Assert.True((await End()).Ok);
        resume.SetResult();
        var result = await running;
        Assert.True(result.Ok, result.Text);
        Assert.Single(world.Groups);
        Assert.Single(world.History(Owner));
        Assert.False(pipe.StateOf(Player).Extra.ContainsKey("brush.history"));
        Assert.True((await Run("undo")).Ok);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task Release_during_a_running_dab_drops_the_closed_transaction_from_player_state()
    {
        // Exercise the borrowing seam directly, so release lands while a dab owns the transaction.
        var state = pipe.StateOf(Player);
        var request = new ShaperRequest(1, "brush", null, new ShaperArgs().Set(BrushAim.StrokeKey, 12), RequestFlags.None, 3);
        var ctx = new OperationContext(new ShaperCaller(Player, "builder"), request, state, world, pipe.Grant(Player), null,
            _ => { }, _ => { }, CancellationToken.None)
        { Edit = new EditSettings(Owner, Player, false, false, false, "Brush: Smooth") };
        var sample = BrushStrokeHistory.Begin(ctx);
        BrushStrokeHistory.Finish(state, 12);
        sample.Commit();
        sample.Dispose();
        Assert.Equal(1, Assert.Single(world.Groups).Commits);
        Assert.True(world.Groups[0].Disposed);
        Assert.False(state.Extra.ContainsKey("brush.history"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Panel_brush_with_a_lost_dab_reply_releases_its_stroke_and_listeners(bool disposing)
    {
        var session = new PanelSessionTests.Session();
        long now = 1000;
        using var panel = new ShaperPanel(session) { Clock = () => now };
        Assert.True(panel.ArmTool(new("brush", Parameters: new Dictionary<string, string> { ["kind"] = "smooth" })));
        var tool = panel.ArmedTool!;
        tool.Primary(new(new(0, 0, 0), false, KeyMods.None, false));
        tool.Released();
        Assert.Single(session.Sent);
        Assert.Equal(2, session.ResultListeners);
        if (disposing) panel.Dispose();
        else
        {
            panel.Disarm();
            now += BrushDabGate.LostAfterMs + 1;
            panel.Tick();
        }
        Assert.Equal(2, session.Sent.Count);
        Assert.Equal("1", session.Sent[1].Args.Get(BrushAim.EndKey));
        Assert.Equal(disposing ? 0 : 1, session.ResultListeners);
        Assert.Equal(disposing ? 0 : 1, session.RefusalListeners);
        if (disposing) Assert.Equal(new uint[] { 1 }, session.Cancelled);
    }

    [Fact]
    public void A_brush_release_sends_its_stroke_end_even_if_the_last_dab_is_still_in_flight()
    {
        var session = new PanelSessionTests.Session();
        var gate = new BrushDabGate(session, () => 1000, null);
        var tool = new BrushDabTool(gate, new("brush", Parameters: new Dictionary<string, string> { ["kind"] = "smooth" }));
        tool.Primary(new(new(0, 0, 0), false, KeyMods.None, false));
        ((IShaperTool)tool).Released();
        Assert.Single(session.Sent); // the end follows the dab's answer, not its still-running server write
        session.Answer(1);
        Assert.Equal(2, session.Sent.Count);
        Assert.Equal("1", session.Sent[1].Args.Get("stroke.end"));
        Assert.Equal(session.Sent[0].Args.Get("stroke"), session.Sent[1].Args.Get("stroke"));
    }
}
