using System.Diagnostics;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>What the pipeline refuses before it costs the server anything, what a player may have running at once, and how much
/// a refusal tells.</summary>
public sealed class PipelineGateTests
{
    private static readonly EntityId Ada = new(3), Root = new(5);
    private static readonly CellBox Map = new(0, 0, 0, 20480, 8192, 20480);
    private const OperationTraits Fill = OperationTraits.Edits | OperationTraits.NeedsSelection | OperationTraits.Destructive;
    private const OperationTraits Copy = OperationTraits.Read | OperationTraits.NeedsSelection;

    private readonly FakeWorld world = new() { ApplyEdits = true, DirectCells = true, OccupancyFromVoxel = true, Extent = Map };
    private readonly FakeGuard guard = new();
    private readonly FakeLocator players = new();
    private readonly FakePermissions perms = new();
    private readonly OperationRegistry registry = new();
    private readonly ShaperServerSettings settings = new();
    private readonly RequestPipeline pipe;
    private long now = 1_000_000;
    private uint nextId = 1;

    public PipelineGateTests()
    {
        var services = new ShaperServices(world, guard, players, () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        CoreSelection.Register();
        pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies(), () => now,
            async () => { world.Tick++; await Task.Yield(); });
        perms.Grant(Ada, ShaperNodes.Use);
        perms.Grant(Root, ShaperNodes.Admin);
    }

    private Task<OperationOutcome> Send(EntityId who, string op, RequestFlags flags = RequestFlags.None, uint id = 0, params string[] words)
    {
        var parsed = KilnShaper.CommandLine.ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
        return pipe.Submit(new ShaperCaller(who, "p"), new ShaperRequest(id == 0 ? 1000 + nextId++ : id, parsed.Op, null, parsed.Args, flags | parsed.Flags, 3));
    }

    private void Select(EntityId who, CellBox box) => pipe.StateOf(who).SetSelection(new CuboidSelection(box));

    private TestOp Add(string id, OperationTraits traits, Func<OperationContext, Task<OperationOutcome>>? body = null)
    {
        var op = new TestOp(id, traits) { Body = body };
        registry.Register(op);
        return op;
    }

    // ---- areas that aren't there ----

    [Fact]
    public void Cells_are_counted_without_wrapping_round()
    {
        var wraps = new CellBox(0, 0, 0, 1 << 22, 1 << 21, 1 << 21);
        Assert.Equal(0, wraps.Count);
        Assert.Equal(long.MaxValue, SafeCells.Count(wraps));
        Assert.Equal(long.MaxValue, SafeCells.Count(new CellBox(0, 0, 0, int.MaxValue, int.MaxValue, int.MaxValue)));
        Assert.Equal(24, SafeCells.Count(new CellBox(-5, 7, 9, 2, 3, 4)));
        Assert.Equal(0, SafeCells.Count(new CellBox(0, 0, 0, -2, -3, 4)));
        Assert.Equal(Map.Count, SafeCells.Count(Map));
    }

    [Theory]
    [InlineData(0, 0, 0, 20480, 8192, 20480, false)] // the whole map
    [InlineData(20479, 0, 0, 1, 1, 1, false)]
    [InlineData(20479, 0, 0, 2, 1, 1, true)]
    [InlineData(-1, 0, 0, 1, 1, 1, true)]
    [InlineData(0, 0, 20480, 1, 1, 1, true)]
    [InlineData(5, -100, 5, 4, 300, 4, false)] // stretched down past the bottom: the cells that are there still change
    [InlineData(5, -100, 5, 4, 100, 4, true)]
    [InlineData(5, 8192, 5, 4, 1, 4, true)]
    [InlineData(5, -100, 5, 4, 8193, 4, true)] // taller than the world
    [InlineData(int.MaxValue, 0, 0, int.MaxValue, 1, 1, true)]
    public void The_world_has_an_edge(int x, int y, int z, int sx, int sy, int sz, bool past) =>
        Assert.Equal(past, SafeCells.PastTheEdge(new CellBox(x, y, z, sx, sy, sz), Map));

    [Theory]
    [InlineData("set", RequestFlags.None, "pattern=9")]
    [InlineData("set", RequestFlags.Preview, "pattern=9")]
    [InlineData("walls", RequestFlags.None, "pattern=9")]
    [InlineData("smooth", RequestFlags.None)]
    [InlineData("copy", RequestFlags.None)]
    [InlineData("cut", RequestFlags.None)]
    public async Task An_area_past_the_edge_is_refused_at_once_and_nothing_is_read(string op, RequestFlags flags, params string[] words)
    {
        Select(Root, new CellBox(0, 100, 0, 1 << 30, 1, 1 << 30));
        var clock = Stopwatch.StartNew();
        var r = await Send(Root, op, flags, 0, words);
        Assert.Equal((false, "That area goes past the edge of the world. Make it smaller or move it back."), (r.Ok, r.Text));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), clock.Elapsed.ToString());
        Assert.Empty(world.Loads);
        Assert.Empty(world.Reads);
        Assert.Empty(world.DirectReads);
        Assert.Empty(world.ReadIntos);
    }

    [Fact]
    public async Task A_footprint_past_the_edge_is_refused_too_and_a_selection_can_still_be_made_smaller()
    {
        var op = Add("wide", Fill);
        op.FootprintOf = s => new OperationFootprint(new CellBox(-4, 0, 0, 8, 1, 1), 8);
        Select(Root, new CellBox(0, 0, 0, 2, 2, 2));
        Assert.Contains("edge of the world", (await Send(Root, "wide")).Text);
        Assert.Equal(0, op.Runs);
        Select(Root, new CellBox(20470, 0, 0, 20, 2, 2));
        Assert.True((await Send(Root, "contract", RequestFlags.None, 0, "10", "west")).Ok);
        Assert.Equal(10, pipe.StateOf(Root).Selection!.Bounds.SizeX);
    }

    [Fact]
    public async Task A_box_too_big_to_count_is_over_every_limit()
    {
        world.Extent = null; // a world that can't tell its edge
        settings.Builder.MaxSelectionCells = 1000;
        var op = Add("testfill", Fill);
        Select(Ada, new CellBox(0, 0, 0, 1 << 22, 1 << 21, 1 << 21));
        Assert.Equal(RefusalCode.TooLarge, (await Send(Ada, "testfill")).Code);
        Assert.Equal(0, op.Runs);
    }

    // ---- the rate limit ----

    [Fact]
    public async Task Refused_requests_count_against_the_rate_limit()
    {
        settings.Builder.MaxSelectionCells = 10;
        var op = Add("testfill", Fill);
        int footprints = 0;
        op.FootprintOf = s => { footprints++; return OperationFootprint.Of(s); };
        Select(Ada, new CellBox(0, 0, 0, 4, 4, 4));
        var codes = new List<RefusalCode>();
        for (int i = 0; i < 300; i++) codes.Add((await Send(Ada, "testfill")).Code);
        // The burst of 60 a minute, and the refusals that give a turn back.
        const int looked = 10 + RequestPipeline.RefusalBurst;
        Assert.Equal(looked, codes.Count(c => c == RefusalCode.TooLarge));
        Assert.Equal(300 - looked, codes.Count(c => c == RefusalCode.RateLimited));
        Assert.Equal(looked, footprints);
        now += 1000;
        Assert.Equal(RefusalCode.TooLarge, (await Send(Ada, "testfill")).Code);
    }

    [Fact]
    public async Task Harmless_refusals_leave_a_small_tier_its_changes()
    {
        settings.Groups = ["guests=limited"];
        perms.Groups[Ada.Value] = ["guests"];
        guard.Bases.Add(new TouchedBase("Ada's base", new CellBox(0, 0, 0, 100, 100, 100), true, ""));
        perms.Grant(Ada, ShaperNodes.Bases);
        var op = Add("testfill", Fill);
        // An altar in the way, again and again, then a click beside the base: 20 changes a minute are 4 at once.
        Protect("Flame Altar", new CellPos(2, 2, 2));
        Select(Ada, new CellBox(0, 0, 0, 4, 4, 4));
        for (int i = 0; i < 6; i++) Assert.Equal(RefusalCode.Protected, (await Send(Ada, "testfill")).Code);
        Select(Ada, new CellBox(98, 0, 0, 4, 4, 4));
        for (int i = 0; i < 6; i++) Assert.Equal(RefusalCode.OutsideOwnBases, (await Send(Ada, "testfill")).Code);
        Select(Ada, new CellBox(10, 0, 0, 4, 4, 4));
        for (int i = 0; i < 4; i++) Assert.True((await Send(Ada, "testfill")).Ok);
        Assert.Equal(4, op.Runs);
        // What ran costs its turn, also when it was refused while it ran.
        Assert.Equal(RefusalCode.RateLimited, (await Send(Ada, "testfill")).Code);
        now += 3000;
        op.Body = _ => Task.FromResult(OperationOutcome.Refused(RefusalCode.Failed, "no"));
        Assert.Equal(RefusalCode.Failed, (await Send(Ada, "testfill")).Code);
        Assert.Equal(RefusalCode.RateLimited, (await Send(Ada, "testfill")).Code);
    }

    [Fact]
    public async Task A_refusal_after_a_long_preparation_costs_a_turn()
    {
        var op = new SlowStart("slowstart", Fill) { Sized = true };
        registry.Register(op);
        settings.Builder.MaxSelectionCells = 10;
        Select(Ada, new CellBox(0, 0, 0, 4, 4, 4));
        for (int i = 0; i < 10; i++)
        {
            var refused = Send(Ada, "slowstart");
            op.Warming[^1].SetResult();
            Assert.Equal(RefusalCode.TooLarge, (await refused).Code);
        }
        var eleventh = Send(Ada, "slowstart");
        Assert.True(eleventh.IsCompleted); // refused at once, before it prepares anything
        Assert.Equal(RefusalCode.RateLimited, (await eleventh).Code);
        Assert.Equal(10, op.Warming.Count);
    }

    [Fact]
    public async Task A_dab_with_nothing_in_the_way_does_not_look_for_the_player()
    {
        // 1.7.2: a held brush asks for every dab.
        Add("dab", Fill | OperationTraits.Brush);
        Select(Ada, new CellBox(0, 0, 0, 4, 4, 4));
        Assert.True((await Send(Ada, "dab")).Ok);
        Assert.Equal(0, players.Asked);
        guard.Zones.Add(("The zone \"Spawn\"", new CellBox(0, 0, 0, 4, 4, 4)));
        Assert.Equal(RefusalCode.Protected, (await Send(Ada, "dab")).Code);
        Assert.Equal(1, players.Asked);
    }

    private sealed class SlowStart(string id, OperationTraits traits) : ShaperOperation, IShaperWarmUp
    {
        public List<TaskCompletionSource> Warming { get; } = [];
        public int Runs { get; private set; }
        /// <summary>Tells the pipeline its area, so a size limit counts for it.</summary>
        public bool Sized { get; init; }
        public override string Id => id;
        public override string DisplayName => "Slow start";
        public override ShaperTabs Tab => ShaperTabs.Shape;
        public override OperationTraits Traits => traits;
        public override bool SupportsPreview => true;
        public override string Usage => Id;
        public override OperationFootprint Footprint(OperationContext context, out OperationOutcome? refusal)
        {
            refusal = null;
            return Sized && context.Selection is { } s ? OperationFootprint.Of(s) : base.Footprint(context, out refusal);
        }
        public Task? WarmUp(OperationContext context) { Warming.Add(new()); return Warming[^1].Task; }
        public override Task<OperationOutcome> RunAsync(OperationContext context) { Runs++; return Task.FromResult(OperationOutcome.Done("ran")); }
    }

    [Fact]
    public async Task An_edit_that_is_getting_ready_already_holds_the_edit_slot()
    {
        var op = new SlowStart("slowstart", Fill);
        registry.Register(op);
        Select(Ada, new CellBox(0, 0, 0, 2, 2, 2));
        var first = Send(Ada, "slowstart");
        var second = await Send(Ada, "slowstart");
        Assert.Equal((RefusalCode.Busy, "Your last change is still running. Wait for it, or type /sh cancel."), (second.Code, second.Text));
        Assert.Single(op.Warming);
        op.Warming[0].SetResult();
        Assert.True((await first).Ok);
        var third = Send(Ada, "slowstart");
        op.Warming[1].SetResult();
        Assert.True((await third).Ok);
        Assert.Equal(2, op.Runs);
    }

    // ---- one read of a whole area at a time ----

    [Fact]
    public async Task A_second_copy_waits_for_the_first()
    {
        var gate = new TaskCompletionSource<OperationOutcome>();
        var op = Add("bigcopy", Copy, _ => gate.Task);
        Select(Ada, new CellBox(0, 0, 0, 2, 2, 2));
        var first = Send(Ada, "bigcopy");
        var waiting = Send(Ada, "bigcopy");
        Assert.True(waiting.IsCompleted); // one that ran would wait for the gate for ever
        var second = await waiting;
        Assert.Equal((RefusalCode.Busy, "Your last change is still running. Wait for it, or type /sh cancel."), (second.Code, second.Text));
        Assert.Equal(1, op.Runs);
        // Another player's, an edit and a list are not held up.
        Select(Root, new CellBox(0, 0, 0, 2, 2, 2));
        _ = Send(Root, "bigcopy");
        Assert.Equal(2, op.Runs);
        Add("testfill", Fill);
        Add("list", OperationTraits.Read);
        Assert.True((await Send(Ada, "testfill")).Ok);
        Assert.True((await Send(Ada, "list")).Ok);
        Assert.True((await Send(Ada, "undo", RequestFlags.Preview)).Ok);
        gate.SetResult(OperationOutcome.Done("copied"));
        Assert.True((await first).Ok);
        Assert.True((await Send(Ada, "bigcopy")).Ok);
    }

    [Fact]
    public async Task A_copy_that_is_getting_ready_holds_the_read_slot_and_a_cancel_frees_it()
    {
        var op = new SlowStart("slowcopy", Copy);
        registry.Register(op);
        Select(Ada, new CellBox(0, 0, 0, 2, 2, 2));
        var first = Send(Ada, "slowcopy", id: 7);
        Assert.Equal(RefusalCode.Busy, (await Send(Ada, "slowcopy")).Code);
        Assert.True(pipe.Cancel(Ada, 7));
        op.Warming[0].SetResult();
        Assert.Contains("Nothing was changed", (await first).Text);
        Assert.Equal(0, op.Runs);
        var next = Send(Ada, "slowcopy");
        op.Warming[1].SetResult();
        Assert.True((await next).Ok);
    }

    private sealed class SlowPreview : ShaperOperation
    {
        public List<(TaskCompletionSource<OperationOutcome> Gate, CancellationToken Cancel)> Runs { get; } = [];
        public int Open;
        public override string Id => "slowpreview";
        public override string DisplayName => "Slow preview";
        public override ShaperTabs Tab => ShaperTabs.Shape;
        public override OperationTraits Traits => Fill;
        public override bool SupportsPreview => true;
        public override string Usage => Id;
        public override async Task<OperationOutcome> RunAsync(OperationContext context)
        {
            var gate = new TaskCompletionSource<OperationOutcome>();
            Runs.Add((gate, context.Cancel));
            Open++;
            try
            {
                using var stop = context.Cancel.Register(() => gate.TrySetCanceled());
                return await gate.Task;
            }
            finally { Open--; }
        }
    }

    [Fact]
    public async Task A_new_preview_replaces_the_running_one()
    {
        var op = new SlowPreview();
        registry.Register(op);
        Select(Ada, new CellBox(0, 0, 0, 2, 2, 2));
        var first = Send(Ada, "slowpreview", RequestFlags.Preview);
        var second = Send(Ada, "slowpreview", RequestFlags.Preview);
        var replaced = await first;
        Assert.Equal((RefusalCode.Busy, "A newer preview replaced this one."), (replaced.Code, replaced.Text));
        Assert.Equal((2, 1), (op.Runs.Count, op.Open));
        // A copy is what the player asked for now: it stops the preview.
        Add("bigcopy", Copy);
        Assert.True((await Send(Ada, "bigcopy")).Ok);
        Assert.Equal((RefusalCode.Busy, "Preview stopped."), ((await second).Code, (await second).Text));
        Assert.Equal(0, op.Open);
        var third = Send(Ada, "slowpreview", RequestFlags.Preview);
        op.Runs[^1].Gate.SetResult(OperationOutcome.Done("shown"));
        Assert.Equal("shown", (await third).Text);
    }

    // ---- what a refusal tells ----

    private void Protect(string name, CellPos at) =>
        guard.Protected.Add((new CellBox(at.X, at.Y, at.Z, 1, 1, 1), new GuardedObject(new EntityId((uint)(900 + guard.Protected.Count)), name, world.CornerOf(at))));

    [Theory]
    [InlineData(ShaperNodes.Use)]
    [InlineData(ShaperNodes.Bases)]
    public async Task A_base_far_from_the_player_is_not_named(string node)
    {
        perms.Grant(Ada, node);
        Add("testfill", Fill);
        players.Positions[Ada.Value] = new WorldPosition(5, 50, 5);
        Select(Ada, new CellBox(0, 0, 0, 5000, 200, 5000));
        guard.Bases.Add(new TouchedBase("Bo's base", new CellBox(4000, 0, 4000, 100, 100, 100), false, "Bo's base is closed."));
        var far = await Send(Ada, "testfill");
        Assert.Equal((RefusalCode.Base, "Something protected is in that area."), (far.Code, far.Text));
        // 20 m away: as before, also with a farther one listed first.
        guard.Bases.Add(new TouchedBase("Cy's base", new CellBox(50, 0, 10, 100, 200, 100), false, ""));
        Assert.Contains("Cy's base", (await Send(Ada, "testfill")).Text);
    }

    [Fact]
    public async Task Protected_objects_far_from_the_player_are_neither_named_nor_counted()
    {
        var op = Add("testfill", Fill);
        players.Positions[Ada.Value] = new WorldPosition(5, 5, 5);
        players.Positions[Root.Value] = new WorldPosition(5, 5, 5);
        var area = new CellBox(0, 0, 0, 5000, 200, 5000);
        Select(Ada, area);
        Select(Root, area);
        Protect("Flame Altar", new CellPos(4000, 10, 4000));
        Protect("Full chest", new CellPos(4000, 10, 4010));
        Assert.Equal((RefusalCode.Protected, "Something protected is in that area."), ((await Send(Ada, "testfill")).Code, (await Send(Ada, "testfill")).Text));
        string admin = (await Send(Root, "testfill")).Text;
        Assert.Contains("Flame Altar", admin);
        Assert.Contains("1 more", admin);
        Protect("Near chest", new CellPos(30, 10, 10));
        string near = (await Send(Ada, "testfill")).Text;
        Assert.Contains("Near chest", near);
        Assert.DoesNotContain("more", near);
        // The tier's own reach counts; one without a limit gets the usual 128 m.
        settings.Builder.BrushReachMetres = 5;
        Assert.Equal("Something protected is in that area.", (await Send(Ada, "testfill")).Text);
        settings.Builder.BrushReachMetres = 0;
        Assert.Contains("Near chest", (await Send(Ada, "testfill")).Text);
        Assert.Equal(0, op.Runs);
    }

    [Fact]
    public async Task A_zone_far_from_the_player_is_not_named()
    {
        Add("testfill", Fill);
        players.Positions[Ada.Value] = new WorldPosition(5, 5, 5);
        Select(Ada, new CellBox(0, 0, 0, 5000, 200, 5000));
        guard.Zones.Add(("The zone \"Vault\"", new CellBox(4000, 0, 4000, 50, 50, 50)));
        var far = await Send(Ada, "testfill");
        Assert.Equal((RefusalCode.Protected, "Something protected is in that area."), (far.Code, far.Text));
        guard.Zones.Add(("The zone \"Spawn\"", new CellBox(40, 0, 0, 50, 50, 50)));
        Assert.Equal("The zone \"Spawn\" is protected: move the selection.", (await Send(Ada, "testfill")).Text);
    }

    // ---- tiers ----

    [Theory]
    [InlineData("guests=limted", "limited")]
    [InlineData("guests=", "limited")]
    [InlineData("guests", "limited")]
    [InlineData("guests limited", "limited")]
    [InlineData("guests: trusted", "limited")]
    [InlineData("Guests = Trusted", "trusted")]
    [InlineData("guestsoft=limted", "builder")]
    [InlineData("=limited", "builder")]
    [InlineData("", "builder")]
    public void A_group_line_that_cannot_be_read_gives_the_smallest_tier(string line, string tier)
    {
        settings.Groups = [line];
        perms.Groups[Ada.Value] = ["guests"];
        Assert.Equal(tier, pipe.Policy.GroupFor(Ada).Name);
        string[] unreadable = line.Length > 0 && line != "Guests = Trusted" ? [line] : [];
        Assert.Equal(unreadable, settings.UnreadableGroups());
    }
}
