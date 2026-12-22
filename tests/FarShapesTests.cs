using System.Globalization;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>far-shapes: an area whose corners lie hundreds of metres apart never holds up the server or its player. The count of its
/// cells stops when nobody wants it any more, and a click far from the rest of an area starts a new one.</summary>
public sealed class FarShapesTests
{
    private static readonly EntityId Root = new(5), Other = new(9);
    private readonly FakeWorld world = new();
    private readonly FakeLocator locator = new();
    private readonly FakeReplies replies = new();
    private readonly ShaperServerSettings settings = new();
    private readonly ShaperServices services;
    private readonly RequestPipeline pipe;
    private uint nextId = 1;

    public FarShapesTests()
    {
        var registry = new OperationRegistry();
        services = new ShaperServices(world, new FakeGuard(), locator, () => settings, registry) { Water = new FakeWater() };
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        CoreSelection.Register();
        var perms = new FakePermissions().Grant(Root, ShaperNodes.Admin).Grant(Other, ShaperNodes.Admin);
        pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), replies);
    }

    private PlayerShaperState State => pipe.StateOf(Root);

    private Task<OperationOutcome> Submit(EntityId player, bool typed, string op, SelectionWire? selection, RequestFlags flags, params string[] words)
    {
        var p = KilnShaper.CommandLine.ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
        return pipe.Submit(new ShaperCaller(player, "builder", FromCommand: typed), new ShaperRequest(nextId++, p.Op, selection, p.Args, flags | p.Flags, 7));
    }

    private Task<OperationOutcome> Click(string op, CellPos at) => Submit(Root, false, op, null, RequestFlags.None, $"pos={at.X},{at.Y},{at.Z}");
    private Task<OperationOutcome> Card(string op, params string[] words) => Submit(Root, false, op, null, RequestFlags.None, words);
    private Task<OperationOutcome> Typed(string op, params string[] words) => Submit(Root, true, op, null, RequestFlags.None, words);

    // ---- counts that stop ----

    // Counts wait here, off the tick, until they are let go or told to stop.
    private sealed class HeldCounts
    {
        private readonly TaskCompletionSource open = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly SemaphoreSlim began = new(0);
        private int running, stopped, most;
        public PoolTasks Tasks { get; }
        public int Stopped => Volatile.Read(ref stopped);
        /// <summary>The most counts that ever ran at the same time.</summary>
        public int Most => Volatile.Read(ref most);
        public int Finished => Tasks.Runs.Count(r => r.Name == "shaper.count");

        public HeldCounts() => Tasks = new PoolTasks { Gate = Wait };

        private async Task Wait(string name, CancellationToken cancel)
        {
            if (name != "shaper.count") return;
            most = Math.Max(most, Interlocked.Increment(ref running));
            began.Release();
            try { await open.Task.WaitAsync(cancel); }
            catch (OperationCanceledException) { Interlocked.Increment(ref stopped); throw; }
            finally { Interlocked.Decrement(ref running); }
        }

        /// <summary>Until another count has begun.</summary>
        public async Task Begun() => Assert.True(await began.WaitAsync(Patience), "no count began");
        public void LetGo() => open.TrySetResult();
    }

    // Long enough for a busy runner; only a request that hangs waits for it.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    private static SelectionWire Ball(int x, int size = 101) => new(SelectionShape.Ellipsoid, new CellBox(x, 0, 0, size, size, size), 1, []);

    private static string Number(long cells) => cells.ToString("N0", CultureInfo.InvariantCulture);

    private async Task<HeldCounts> Hold(TickThread tick)
    {
        var held = new HeldCounts();
        await tick.Run(() => { services.Tasks = held.Tasks; return Task.FromResult(0); });
        return held;
    }

    // A request that was stopped ends before the thread that counted for it says so: here it has, and the next count can begin.
    private static async Task Settled(TickThread tick, AreaCounts counts)
    {
        var next = SelectionFactory.TryCreate(Ball(9000, 5), out _)!;
        await tick.Run(async () => { await counts.Count(next, new InlineShaperTasks(), false, CancellationToken.None); return 0; }).WaitAsync(Patience);
        Assert.True(next.CellCountKnown);
    }

    [Fact]
    public async Task Another_area_stops_the_count_of_the_last_one()
    {
        using var tick = new TickThread();
        var held = await Hold(tick);
        var first = tick.Run(() => Submit(Root, false, "sel", Ball(0), RequestFlags.None));
        await held.Begun();
        var second = tick.Run(() => Submit(Root, false, "sel", Ball(500), RequestFlags.None));

        var a = await first.WaitAsync(Patience); // it doesn't wait for the count that was let go of
        Assert.True(a.Ok, a.Text);
        Assert.Contains("not counted yet", a.Text);
        Assert.Equal(1, held.Stopped);
        Assert.False(second.IsCompleted);
        await held.Begun();
        held.LetGo();

        var b = await second.WaitAsync(Patience);
        Assert.True(b.Ok, b.Text);
        long cells = State.Selection!.CellCount;
        Assert.Contains(Number(cells), b.Text);
        Assert.Equal(Ball(500), State.Selection.ToWire());
        Assert.Equal((Ball(500), cells), (replies.Selections[^1].State.Selection, replies.Selections[^1].State.Cells));
        Assert.Equal(1, held.Finished);
        Assert.Equal(1, held.Most);
    }

    [Fact]
    public async Task A_box_or_no_area_stops_the_count_too()
    {
        using var tick = new TickThread();
        var held = await Hold(tick);
        foreach (var (op, words) in new[] { ("sel", "clear"), ("pos1", "1,2,3") })
        {
            var ball = tick.Run(() => Submit(Root, false, "sel", Ball(0), RequestFlags.None));
            await held.Begun();
            Assert.True((await tick.Run(() => Typed("sel", "box", "keep"))).Ok);
            Assert.False(ball.IsCompleted); // the area is the same
            Assert.True((await tick.Run(() => Typed(op, words))).Ok);
            Assert.True((await ball.WaitAsync(Patience)).Ok);
        }
        Assert.Equal((2, 0), (held.Stopped, held.Finished));
    }

    [Fact]
    public async Task Stop_leaves_the_area_marked_and_what_uses_it_next_counts_it()
    {
        using var tick = new TickThread();
        var held = await Hold(tick);
        var marking = tick.Run(() => Submit(Root, false, "sel", Ball(0), RequestFlags.None));
        await held.Begun();
        Assert.True(await tick.Run(() => Task.FromResult(pipe.Cancel(Root, 0))));

        var marked = await marking.WaitAsync(Patience);
        Assert.True(marked.Ok, marked.Text);
        Assert.Contains("not counted yet", marked.Text);
        Assert.Equal(Ball(0), State.Selection!.ToWire());
        Assert.False(State.Selection.CellCountKnown);
        Assert.Equal((Ball(0), 0L), (replies.Selections[^1].State.Selection, replies.Selections[^1].State.Cells));
        Assert.False(await tick.Run(() => Task.FromResult(pipe.Cancel(Root, 0)))); // nothing is left to stop

        // Its client hears the number as soon as somebody needed it.
        var preview = tick.Run(() => Submit(Root, false, "set", null, RequestFlags.Preview, "9"));
        await held.Begun();
        held.LetGo();
        Assert.True((await preview.WaitAsync(Patience)).Ok, (await preview).Text);
        Assert.True(State.Selection.CellCountKnown);
        Assert.Equal((State.Revision, State.Selection.CellCount), (replies.Selections[^1].State.Revision, replies.Selections[^1].State.Cells));
        Assert.Equal(1, held.Finished);
    }

    [Fact]
    public async Task Requests_for_the_same_area_share_its_count_and_stop_with_it()
    {
        using var tick = new TickThread();
        var held = await Hold(tick);
        var marking = tick.Run(() => Submit(Root, false, "sel", Ball(0), RequestFlags.None));
        await held.Begun();
        var preview = tick.Run(() => Submit(Root, false, "set", null, RequestFlags.Preview, "9"));
        var edit = tick.Run(() => Submit(Root, false, "set", null, RequestFlags.None, "9"));
        await tick.Run(() => Task.FromResult(0));
        Assert.True(await tick.Run(() => Task.FromResult(pipe.Cancel(Root, 0))));
        Assert.True((await marking.WaitAsync(Patience)).Ok);
        foreach (var r in new[] { await preview.WaitAsync(Patience), await edit.WaitAsync(Patience) })
            Assert.Equal((false, "Stopped. Nothing was changed."), (r.Ok, r.Text));
        world.AssertUntouched();
        await Settled(tick, State.Counts);
        Assert.Equal((1, 1, 0), (held.Most, held.Stopped, held.Finished));
    }

    [Theory]
    [InlineData(RequestFlags.Preview)]
    [InlineData(RequestFlags.None)]
    public async Task The_player_hears_of_an_area_whose_count_an_edit_waits_for_too(RequestFlags flags)
    {
        using var tick = new TickThread();
        var held = await Hold(tick);
        var marking = tick.Run(() => Submit(Root, false, "sel", Ball(0, 45), RequestFlags.None));
        await held.Begun();
        var use = tick.Run(() => Submit(Root, false, "set", null, flags, "9"));
        await tick.Run(() => Task.FromResult(0));
        held.LetGo();
        foreach (var t in new[] { marking, use }) Assert.True((await t.WaitAsync(Patience)).Ok, (await t).Text);
        var said = Assert.Single(replies.Selections).State;
        Assert.Equal((State.Revision, Ball(0, 45), State.Selection!.CellCount), (said.Revision, said.Selection, said.Cells));
        Assert.Equal(1, held.Finished);
    }

    [Fact]
    public async Task An_area_whose_marking_was_stopped_is_told_by_what_goes_on_counting_it()
    {
        using var tick = new TickThread();
        var held = await Hold(tick);
        uint id = nextId;
        var marking = tick.Run(() => Submit(Root, false, "sel", Ball(0, 45), RequestFlags.None));
        await held.Begun();
        var preview = tick.Run(() => Submit(Root, false, "set", null, RequestFlags.Preview, "9"));
        await tick.Run(() => Task.FromResult(0));
        Assert.True(await tick.Run(() => Task.FromResult(pipe.Cancel(Root, id))));
        await marking.WaitAsync(Patience);
        Assert.False(preview.IsCompleted);
        held.LetGo();
        Assert.True((await preview.WaitAsync(Patience)).Ok, (await preview).Text);
        var said = replies.Selections[^1].State;
        Assert.Equal((State.Revision, Ball(0, 45), State.Selection!.CellCount), (said.Revision, said.Selection, said.Cells));
        Assert.Equal((0, 1), (held.Stopped, held.Finished));
    }

    [Fact]
    public async Task Another_shape_picked_while_an_area_is_counted_leaves_the_player_with_the_newest_state()
    {
        using var tick = new TickThread();
        var held = await Hold(tick);
        var marking = tick.Run(() => Submit(Root, false, "sel", Ball(0, 45), RequestFlags.None));
        await held.Begun();
        Assert.True((await tick.Run(() => Card("sel", "box", "keep"))).Ok);
        held.LetGo();
        Assert.True((await marking.WaitAsync(Patience)).Ok);
        var said = replies.Selections[^1].State;
        Assert.Equal((State.Revision, State.Pos1, State.Pos2, State.Selection!.CellCount), (said.Revision, said.Pos1, said.Pos2, said.Cells));
    }

    [Fact]
    public async Task An_edit_that_waits_for_its_area_goes_on_when_another_is_marked()
    {
        using var tick = new TickThread();
        var held = await Hold(tick);
        var marking = tick.Run(() => Submit(Root, false, "sel", Ball(0, 45), RequestFlags.None));
        await held.Begun();
        var edit = tick.Run(() => Submit(Root, false, "set", null, RequestFlags.None, "9"));
        var next = tick.Run(() => Submit(Root, false, "sel", Ball(500), RequestFlags.None));
        await tick.Run(() => Task.FromResult(0));
        Assert.Equal(0, held.Stopped);
        held.LetGo();
        foreach (var t in new[] { marking, edit, next }) Assert.True((await t.WaitAsync(Patience)).Ok, (await t).Text);
        Assert.Equal(new CellBox(500, 0, 0, 101, 101, 101), State.Selection!.Bounds);
        Assert.NotEmpty(world.Written);
        Assert.All(world.Written.Keys, c => Assert.InRange(c.X, 0, 44));
        Assert.Equal((1, 2), (held.Most, held.Finished));
    }

    [Theory]
    [InlineData("leave")]
    [InlineData("server")]
    public async Task Nothing_is_counted_for_a_player_who_left_or_a_server_that_stops(string how)
    {
        using var tick = new TickThread();
        var held = await Hold(tick);
        var marking = tick.Run(() => Submit(Root, false, "sel", Ball(0), RequestFlags.None));
        await held.Begun();
        var counts = State.Counts;
        await tick.Run(() => { if (how == "leave") pipe.Forget(Root); else pipe.Clear(); return Task.FromResult(0); });
        await marking.WaitAsync(Patience);
        await Settled(tick, counts);
        Assert.Equal((1, 0), (held.Stopped, held.Finished));
    }

    [Fact]
    public async Task Another_player_s_change_goes_through_while_an_area_is_counted()
    {
        using var tick = new TickThread();
        var held = await Hold(tick);
        var marking = tick.Run(() => Submit(Root, false, "sel", Ball(0), RequestFlags.None));
        await held.Begun();
        Assert.True((await tick.Run(() => Submit(Other, true, "pos1", null, RequestFlags.None, "0,0,0"))).Ok);
        Assert.True((await tick.Run(() => Submit(Other, true, "pos2", null, RequestFlags.None, "3,3,3"))).Ok);
        var change = await tick.Run(() => Submit(Other, true, "set", null, RequestFlags.None, "9")).WaitAsync(Patience);
        Assert.True(change.Ok, change.Text);
        Assert.Equal(64, world.Written.Count);
        Assert.False(marking.IsCompleted);
        held.LetGo();
        Assert.True((await marking.WaitAsync(Patience)).Ok);
    }

    [Theory]
    [InlineData("drain")]
    [InlineData("props-select")]
    public async Task A_tool_that_also_works_without_an_area_counts_a_marked_one_off_the_tick(string op)
    {
        settings.Admin.MaxSelectionCells = 500_000_000;
        using var tick = new TickThread();
        var held = await Hold(tick);
        var marking = tick.Run(() => Submit(Root, false, "sel", Ball(0), RequestFlags.None));
        await held.Begun();
        await tick.Run(() => Task.FromResult(pipe.Cancel(Root, 0)));
        await marking.WaitAsync(Patience);
        var use = tick.Run(() => Card(op));
        await held.Begun();
        Assert.False(use.IsCompleted);
        await tick.Run(() => Task.FromResult(pipe.Cancel(Root, 0)));
        Assert.Equal("Stopped. Nothing was changed.", (await use.WaitAsync(Patience)).Text);
        Assert.False(State.Selection!.CellCountKnown);
        await Settled(tick, State.Counts);
    }

    [Fact]
    public async Task An_area_past_the_edge_of_the_world_is_marked_but_never_counted()
    {
        using var tick = new TickThread();
        var held = await Hold(tick);
        world.Extent = new CellBox(0, 0, 0, 20_480, 8192, 20_480);
        var wide = new SelectionWire(SelectionShape.Ellipsoid, new CellBox(-100, 0, 0, 30_000, 8000, 20_000), 1, []);
        var marked = await tick.Run(() => Submit(Root, false, "sel", wide, RequestFlags.None)).WaitAsync(Patience);
        Assert.True(marked.Ok, marked.Text);
        Assert.EndsWith("not counted yet. That area goes past the edge of the world. Make it smaller or move it back.", marked.Text);
        Assert.Equal(0, replies.Selections[^1].State.Cells);
        var edit = await tick.Run(() => Card("set", "9")).WaitAsync(Patience);
        Assert.Equal("That area goes past the edge of the world. Make it smaller or move it back.", edit.Text);
        var drain = await tick.Run(() => Card("drain")).WaitAsync(Patience);
        Assert.Equal(edit.Text, drain.Text);
        Assert.Equal(0, held.Finished);
    }

    [Fact]
    public void Telling_the_client_about_an_area_counts_nothing()
    {
        State.SetSelection(SelectionFactory.TryCreate(Ball(0, 3000), out _));
        var said = State.Snapshot();
        Assert.Equal((Ball(0, 3000), 0L), (said.Selection, said.Cells));
        Assert.False(State.Selection!.CellCountKnown);
    }

    // ---- clicks far away ----

    private static readonly CellPos Start = new(3000, 200, 3000);
    // 512 m: the farthest a click still goes on with an area. One cell more starts a new one.
    private const int Far = 1024;

    private const string NewArea = "New area: the other corner was too far away. ";

    public static TheoryData<string, int, int> Corners()
    {
        var all = new TheoryData<string, int, int>();
        foreach (string shape in new[] { "box", "sphere", "ellipsoid", "cylinder" })
        foreach (int first in new[] { 1, 2 })
        foreach (int side in new[] { -1, 1 }) all.Add(shape, first, side);
        return all;
    }

    private static string Next(string shape, int corner) => (shape, corner) switch
    {
        ("sphere", 1) => "Now right click a point on the edge.",
        ("sphere", _) => "Now left click the centre.",
        (_, 1) => "Now right click the opposite corner.",
        _ => "Now left click the opposite corner.",
    };

    [Theory]
    [MemberData(nameof(Corners))]
    public async Task A_click_too_far_from_the_other_corner_starts_a_new_area(string shape, int first, int side)
    {
        int second = 3 - first;
        Assert.True((await Card("sel", shape)).Ok);
        Assert.True((await Click("pos" + first, Start)).Ok);
        var far = new CellPos(Start.X, Start.Y + 3, Start.Z + side * Far); // 3 up: a little farther than the limit
        var r = await Click("pos" + second, far);
        Assert.True(r.Ok, r.Text);
        Assert.Equal(NewArea + Next(shape, second), r.Text);
        Assert.Null(State.Selection);
        Assert.Equal(second == 1 ? (far, (CellPos?)null) : (null, far), (State.Pos1, State.Pos2));
        Assert.Equal((null, 0L), (replies.Selections[^1].State.Selection, replies.Selections[^1].State.Cells));

        // The next click makes the area there.
        var near = await Click("pos" + first, new CellPos(far.X + 4, far.Y, far.Z));
        Assert.True(near.Ok, near.Text);
        Assert.InRange(State.Selection!.Bounds.SizeX, 5, 9);
    }

    [Theory]
    [MemberData(nameof(Corners))]
    public async Task A_click_at_the_farthest_still_makes_the_area(string shape, int first, int side)
    {
        Assert.True((await Card("sel", shape)).Ok);
        Assert.True((await Click("pos" + first, Start)).Ok);
        var r = await Click("pos" + (3 - first), new CellPos(Start.X + side * Far, Start.Y, Start.Z));
        Assert.True(r.Ok, r.Text);
        Assert.DoesNotContain("New area", r.Text);
        Assert.NotNull(State.Selection);
        Assert.InRange(State.Selection.Bounds.SizeX, Far + 1, 2 * Far + 1);
    }

    [Theory]
    [InlineData("box", 1)]
    [InlineData("box", 2)]
    [InlineData("sphere", 2)]
    [InlineData("ellipsoid", 1)]
    [InlineData("ellipsoid", 2)]
    [InlineData("cylinder", 1)]
    [InlineData("cylinder", 2)]
    public async Task A_far_click_leaves_a_finished_area_and_starts_a_new_one(string shape, int corner)
    {
        Assert.True((await Card("sel", shape)).Ok);
        Assert.True((await Click("pos1", Start)).Ok);
        Assert.True((await Click("pos2", new CellPos(Start.X + 6, Start.Y + 6, Start.Z + 6))).Ok);
        var far = new CellPos(Start.X + 1000, Start.Y, Start.Z + 1000);
        var r = await Click("pos" + corner, far);
        Assert.Equal(NewArea + Next(shape, corner), r.Text);
        Assert.Null(State.Selection);
        Assert.Equal(corner == 1 ? (far, (CellPos?)null) : (null, far), (State.Pos1, State.Pos2));
    }

    [Fact]
    public async Task A_finished_ball_moves_any_distance_by_its_centre_and_keeps_its_size()
    {
        Assert.True((await Card("sel", "sphere")).Ok);
        Assert.True((await Click("pos1", Start)).Ok);
        Assert.True((await Click("pos2", new CellPos(Start.X + 5, Start.Y, Start.Z))).Ok);
        long cells = State.Selection!.CellCount;
        var far = new CellPos(Start.X + 9000, Start.Y, Start.Z);
        var r = await Click("pos1", far);
        Assert.StartsWith($"Centre set at {far.X}, {far.Y}, {far.Z}. Marked: ball", r.Text);
        Assert.Equal((far, new CellPos(far.X + 5, far.Y, far.Z)), (State.Pos1, State.Pos2));
        Assert.Equal((cells, new CellBox(far.X - 5, far.Y - 5, far.Z - 5, 11, 11, 11)), (State.Selection!.CellCount, State.Selection.Bounds));
        // Also one wider than a click could make: typed, or grown.
        Assert.True((await Typed("pos2", $"{far.X + 1500}", $"{far.Y}", $"{far.Z}")).Ok);
        Assert.StartsWith("Centre set at", (await Click("pos1", Start)).Text);
        Assert.Equal(3001, State.Selection!.Bounds.SizeX);
    }

    [Theory]
    [InlineData("box")]
    [InlineData("sphere")]
    [InlineData("ellipsoid")]
    [InlineData("cylinder")]
    public async Task What_is_typed_or_stood_on_goes_any_distance(string shape)
    {
        Assert.True((await Card("sel", shape)).Ok);
        Assert.True((await Typed("pos1", "0", "0", "0")).Ok);
        Assert.True((await Typed("pos2", "2000,0,0")).Ok);
        Assert.Equal(shape == "sphere" ? 4001 : 2001, State.Selection!.Bounds.SizeX);
        // Written the way a click sends it.
        Assert.True((await Typed("pos2", "pos=1900,0,0")).Ok);
        Assert.Equal(shape == "sphere" ? 3801 : 1901, State.Selection!.Bounds.SizeX);
        // Where the player stands, from the card and typed.
        locator.Positions[Root.Value] = new WorldPosition(1000, 0, 0);
        foreach (var here in new[] { await Card("pos2"), await Typed("pos2") })
        {
            Assert.DoesNotContain("New area", here.Text);
            Assert.Equal(shape == "sphere" ? 4001 : 2001, State.Selection!.Bounds.SizeX);
        }
        // Growing and a whole area from the panel.
        Assert.True((await Card("expand", "cells=3000", "face=all")).Ok);
        Assert.InRange(State.Selection!.Bounds.SizeX, 8001, 10_001);
        Assert.True((await Submit(Root, false, "sel", new SelectionWire(SelectionShape.Cuboid, new CellBox(0, 0, 0, 5000, 2, 2), 1, []), RequestFlags.None)).Ok);
        Assert.Equal(5000, State.Selection!.Bounds.SizeX);
    }

    private static CellPos[] Drawn(OperationOutcome o) =>
        AreaShapes.TryParsePoints(o.Data?.Get(PolygonOperation.PointsKey), out var points) ? points : [];

    [Theory]
    [InlineData("polygon")]
    [InlineData("pos1")]
    public async Task A_far_click_starts_a_new_outline(string op)
    {
        Task<OperationOutcome> Add(CellPos at) => op == "pos1" ? Click(op, at)
            : Submit(Root, false, op, null, RequestFlags.None, "add", $"pos={at.X},{at.Y},{at.Z}");
        Assert.True((await Card("sel", "outline")).Ok);
        foreach (var p in new[] { Start, new(Start.X + 10, Start.Y, Start.Z), new(Start.X + 10, Start.Y, Start.Z + 10) }) Assert.True((await Add(p)).Ok);
        Assert.True((await Card("expand", "cells=4", "face=up")).Ok);

        // As far as it may be from the nearest point, though farther from the others.
        var edge = new CellPos(Start.X + 10 + Far, Start.Y, Start.Z);
        var added = await Add(edge);
        Assert.StartsWith("Point 4 added at", added.Text);
        var beyond = new CellPos(edge.X + Far + 1, Start.Y, Start.Z);
        var r = await Add(beyond);
        Assert.True(r.Ok, r.Text);
        Assert.Equal("New outline: the last point was too far away. Add 2 more points.", r.Text);
        Assert.Equal([beyond], Drawn(r));
        Assert.Null(State.Selection);

        // The new one is an outline like any other, one cell high again.
        Assert.True((await Add(new CellPos(beyond.X + 8, beyond.Y, beyond.Z))).Ok);
        Assert.True((await Add(new CellPos(beyond.X, beyond.Y, beyond.Z + 8))).Ok);
        Assert.Equal(new CellBox(beyond.X, beyond.Y, beyond.Z, 9, 1, 9), State.Selection!.Bounds);

        // Typed, a point goes anywhere.
        Assert.StartsWith("Point 4 added at", (await Typed("polygon", "add", "0", "200", "0")).Text);
    }

    [Fact]
    public async Task A_far_click_starts_a_new_curve()
    {
        Task<OperationOutcome> Do(string what, CellPos at) => Submit(Root, false, "curve", null, RequestFlags.None, what, $"pos={at.X},{at.Y},{at.Z}");
        CellPos[] Points() => [.. CurveSelections.Held(State)!.Points.Select(p => new CellPos(p.Cell.X, p.Cell.Y, p.Cell.Z))];
        const string New = "New curve: the last point was too far away. Curve: 1 point, round, radius 3 cells (1.5 m), ";
        Assert.True((await Card("sel", "curve")).Ok);
        Assert.True((await Card("curve", "radius=3")).Ok);
        foreach (int x in new[] { 0, 20, 20 + Far }) Assert.StartsWith("Point ", (await Do("add", new CellPos(Start.X + x, Start.Y, Start.Z))).Text);
        Assert.Equal(3, Points().Length);

        var far = new CellPos(Start.X + 20 + 2 * Far + 1, Start.Y, Start.Z);
        var r = await Do("add", far);
        Assert.StartsWith(New, r.Text);
        Assert.Equal([far], Points());

        // Moving a point: the nearest one jumps no farther either.
        Assert.StartsWith("Moved point 1", (await Do("move", new CellPos(far.X - Far, far.Y, far.Z))).Text);
        Assert.StartsWith(New, (await Do("move", new CellPos(far.X + 1, far.Y, far.Z))).Text);
        Assert.StartsWith("Moved point 1", (await Do("move", far)).Text);
        Assert.Equal([far], Points());

        // A sweep that jumps goes on from where it jumped to, and a loop is open again.
        foreach (var at in new[] { new CellPos(far.X + 30, far.Y, far.Z), new CellPos(far.X + 30, far.Y, far.Z + 30) }) Assert.True((await Do("add", at)).Ok);
        Assert.True((await Card("curve", "close")).Ok);
        var sweep = await Submit(Root, false, "curve", null, RequestFlags.None, "add", $"points={far.X},{far.Y},{far.Z + 40};0,200,0;5,200,0;9,200,4");
        Assert.StartsWith("New curve: the last point was too far away. Curve: 3 points, open, round, radius 3 cells", sweep.Text);
        Assert.Equal([new(0, 200, 0), new(5, 200, 0), new(9, 200, 4)], Points());

        // Typed, a point goes anywhere.
        Assert.StartsWith("Point 4 added at", (await Typed("curve", "add", "3000", "200", "0")).Text);
        Assert.StartsWith("Moved point 4", (await Typed("curve", "move", "6000", "200", "0", "point=4")).Text);
    }
}
