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
}
