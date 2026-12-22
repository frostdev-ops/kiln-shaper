using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

public sealed class PipelineTests
{
    private static readonly EntityId Ada = new(3), Bo = new(4), Root = new(5);
    private readonly FakeWorld world = new();
    private readonly FakeGuard guard = new();
    private readonly FakePermissions perms = new();
    private readonly FakeReplies replies = new();
    private readonly OperationRegistry registry = new();
    private readonly ShaperServerSettings settings = new();
    private long now = 1_000_000;
    private readonly RequestPipeline pipe;

    public PipelineTests()
    {
        var services = new ShaperServices(world, guard, new FakeLocator(), () => settings, registry);
        pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), replies, () => now);
        perms.Grant(Ada, ShaperNodes.Use);
        perms.Grant(Root, ShaperNodes.Admin);
    }

    private static ShaperCaller Caller(EntityId p, ulong steam = 0) => new(p, $"p{p.Value}", steam);

    private static ShaperRequest Req(string op, RequestFlags flags = RequestFlags.None, SelectionWire? sel = null, uint id = 1) =>
        new(id, op, sel, new ShaperArgs(), flags);

    private OperationOutcome Run(EntityId who, ShaperRequest r) => pipe.Submit(Caller(who), r).GetAwaiter().GetResult();

    private TestOp Add(string id, OperationTraits traits, ShaperTabs tab = ShaperTabs.Shape, string? node = null)
    {
        var op = new TestOp(id, traits, tab, node);
        registry.Register(op);
        return op;
    }

    private void Select(EntityId who, int x, int y, int z, int sx, int sy, int sz) =>
        pipe.StateOf(who).SetSelection(new CuboidSelection(new CellBox(x, y, z, sx, sy, sz)));

    private const OperationTraits Fill = OperationTraits.Edits | OperationTraits.NeedsSelection | OperationTraits.Destructive;

    [Fact]
    public void An_unknown_operation_is_refused_in_words()
    {
        var r = Run(Ada, Req("nope"));
        Assert.Equal(RefusalCode.UnknownOperation, r.Code);
        Assert.Contains("nope", r.Text);
    }

    [Fact]
    public void A_stub_says_it_is_not_ready()
    {
        registry.RegisterStub("teststub", "Test action", ShaperTabs.Clipboard, "teststub");
        var r = Run(Ada, Req("teststub"));
        Assert.Equal(RefusalCode.NotReady, r.Code);
        Assert.Contains("isn't ready", r.Text);
    }

    [Fact]
    public void A_player_without_shaper_use_is_refused_before_anything_runs()
    {
        var op = Add("go", OperationTraits.Free);
        var r = Run(Bo, Req("go"));
        Assert.Equal(RefusalCode.NoPermission, r.Code);
        Assert.Equal(0, op.Runs);
    }

    [Fact]
    public void A_tab_the_group_does_not_have_is_refused()
    {
        Add("chest-op", OperationTraits.Free, ShaperTabs.Chests);
        Assert.Equal(RefusalCode.TabNotAllowed, Run(Ada, Req("chest-op")).Code);
        Assert.True(Run(Root, Req("chest-op")).Ok);
    }

    [Fact]
    public void The_operations_own_node_is_needed_unless_admin()
    {
        Add("zones-op", OperationTraits.Free, ShaperTabs.Select, ShaperNodes.Zones);
        Assert.Equal(RefusalCode.NoPermission, Run(Ada, Req("zones-op")).Code);
        perms.Grant(Ada, ShaperNodes.Zones);
        Assert.True(Run(Ada, Req("zones-op")).Ok);
    }

    [Fact]
    public void Props_need_the_node_and_a_group_without_no_props()
    {
        Add("place", OperationTraits.Props | OperationTraits.Free, ShaperTabs.Props);
        Assert.Equal(RefusalCode.NoProps, Run(Ada, Req("place")).Code);
        perms.Grant(Ada, ShaperNodes.Props);
        Assert.True(Run(Ada, Req("place")).Ok);
        settings.Find("builder")!.NoProps = true;
        Assert.Equal(RefusalCode.NoProps, Run(Ada, Req("place")).Code);
    }

    [Fact]
    public void Only_admins_may_include_protected_objects()
    {
        Add("dig", Fill);
        Select(Ada, 0, 0, 0, 2, 2, 2);
        Assert.Equal(RefusalCode.NoPermission, Run(Ada, Req("dig", RequestFlags.IncludeProtected)).Code);
    }

    [Fact]
    public void An_edit_needs_a_selection()
    {
        Add("fill", Fill);
        var r = Run(Ada, Req("fill"));
        Assert.Equal(RefusalCode.NoSelection, r.Code);
        Assert.Contains("click one corner", r.Text);
    }

    [Fact]
    public void A_bad_selection_in_the_request_is_refused()
    {
        Add("fill", Fill);
        var wire = new SelectionWire(SelectionShape.Cuboid, new CellBox(0, 0, 0, 0, 1, 1), 1, []);
        Assert.Equal(RefusalCode.BadArguments, Run(Ada, Req("fill", sel: wire)).Code);
    }

    [Fact]
    public void A_selection_over_the_group_limit_is_too_large()
    {
        Add("fill", Fill);
        settings.Find("builder")!.MaxSelectionCells = 100;
        Select(Ada, 0, 0, 0, 10, 10, 2);
        var r = Run(Ada, Req("fill"));
        Assert.Equal(RefusalCode.TooLarge, r.Code);
        Assert.Contains("200", r.Text);
        Assert.Contains("100", r.Text);
    }

    [Fact]
    public void Without_a_world_an_edit_says_why()
    {
        Add("fill", Fill);
        Select(Ada, 0, 0, 0, 2, 2, 2);
        world.Available = false;
        world.WhyUnavailable = "The world isn't running yet.";
        var r = Run(Ada, Req("fill"));
        Assert.Equal((RefusalCode.Unavailable, "The world isn't running yet."), (r.Code, r.Text));
    }

    [Fact]
    public async Task A_second_edit_waits_for_the_first_and_cancel_stops_it()
    {
        var op = Add("fill", Fill);
        var gate = new TaskCompletionSource<OperationOutcome>();
        CancellationToken seen = default;
        op.Body = ctx => { seen = ctx.Cancel; return gate.Task; };
        Select(Ada, 0, 0, 0, 2, 2, 2);
        var first = pipe.Submit(Caller(Ada), Req("fill", id: 7));
        Assert.False(first.IsCompleted);
        Assert.Equal(RefusalCode.Busy, Run(Ada, Req("fill", id: 8)).Code);
        Assert.False(pipe.Cancel(Ada, 8));
        Assert.True(pipe.Cancel(Ada, 7));
        Assert.True(seen.IsCancellationRequested);
        gate.SetResult(OperationOutcome.Done("done"));
        Assert.True((await first).Ok);
        Assert.Null(pipe.StateOf(Ada).Job);
        Assert.True(Run(Ada, Req("fill", id: 9)).Ok);
    }

    [Fact]
    public void Operations_per_minute_are_limited_but_free_ones_are_not()
    {
        Add("fill", Fill);
        Add("look", OperationTraits.Free, ShaperTabs.Select);
        settings.Find("builder")!.OperationsPerMinute = 6; // a burst of 1, then one every 10 s
        Select(Ada, 0, 0, 0, 2, 2, 2);
        Assert.True(Run(Ada, Req("fill")).Ok);
        var r = Run(Ada, Req("fill"));
        Assert.Equal(RefusalCode.RateLimited, r.Code);
        Assert.Contains("10 seconds", r.Text);
        Assert.True(Run(Ada, Req("look")).Ok);
        now += 10_000;
        Assert.True(Run(Ada, Req("fill")).Ok);
    }

    [Fact]
    public void Reads_have_their_own_budget_apart_from_edits()
    {
        Add("fill", Fill);
        Add("list", OperationTraits.Read, ShaperTabs.Select);
        settings.Find("builder")!.OperationsPerMinute = 6; // edits: a burst of 1
        Select(Ada, 0, 0, 0, 2, 2, 2);
        // Opening a tab sends several reads: they never use up the edit budget.
        for (int i = 0; i < RequestPipeline.ReadBurst; i++) Assert.True(Run(Ada, Req("list")).Ok, $"read {i}");
        Assert.True(Run(Ada, Req("fill")).Ok);
        // Reads have a limit of their own: one a second after the burst.
        var r = Run(Ada, Req("list"));
        Assert.Equal(RefusalCode.RateLimited, r.Code);
        now += 1_000;
        Assert.True(Run(Ada, Req("list")).Ok);
        // Admins: none.
        Select(Root, 0, 0, 0, 2, 2, 2);
        for (int i = 0; i < 100; i++) Assert.True(Run(Root, Req("list")).Ok);
    }

    [Fact]
    public void Admins_have_no_rate_limit()
    {
        Add("fill", Fill);
        Select(Root, 0, 0, 0, 2, 2, 2);
        for (int i = 0; i < 200; i++) Assert.True(Run(Root, Req("fill")).Ok);
    }

    [Fact]
    public void Brush_strokes_use_their_own_limit()
    {
        Add("stroke", OperationTraits.Edits | OperationTraits.Brush | OperationTraits.NeedsSelection, ShaperTabs.Brush);
        settings.Find("builder")!.BrushStrokesPerSecond = 2;
        Select(Ada, 0, 0, 0, 1, 1, 1);
        Assert.True(Run(Ada, Req("stroke")).Ok);
        Assert.True(Run(Ada, Req("stroke")).Ok);
        Assert.Equal(RefusalCode.RateLimited, Run(Ada, Req("stroke")).Code);
    }

    [Fact]
    public void A_base_needs_shaper_bases_and_build_rights()
    {
        var op = Add("fill", Fill);
        guard.Bases.Add(new TouchedBase("Ada's base", new CellBox(0, 0, 0, 10, 10, 10), true, ""));
        Select(Ada, 5, 5, 5, 2, 2, 2);
        var r = Run(Ada, Req("fill"));
        Assert.Equal(RefusalCode.Base, r.Code);
        Assert.Contains("Ada's base", r.Text);

        perms.Grant(Ada, ShaperNodes.Bases);
        Assert.True(Run(Ada, Req("fill")).Ok);
        Assert.True(op.Last!.Edit.InBases);

        guard.Bases[0] = guard.Bases[0] with { MayBuild = false, Reason = "You can't build in Ada's base." };
        Assert.Equal((RefusalCode.Base, "You can't build in Ada's base."), (Run(Ada, Req("fill")).Code, Run(Ada, Req("fill")).Text));
    }

    [Fact]
    public void Admins_edit_any_base()
    {
        var op = Add("fill", Fill);
        guard.Bases.Add(new TouchedBase("Someone's base", new CellBox(0, 0, 0, 10, 10, 10), false, "no"));
        Select(Root, 5, 5, 5, 2, 2, 2);
        Assert.True(Run(Root, Req("fill")).Ok);
        Assert.True(op.Last!.Edit.InBases);
    }

    [Fact]
    public void Own_bases_only_keeps_edits_inside_bases_the_player_may_build_in()
    {
        Add("fill", Fill);
        perms.Grant(Ada, ShaperNodes.Bases);
        settings.Find("builder")!.OwnBasesOnly = true;
        guard.Bases.Add(new TouchedBase("A", new CellBox(0, 0, 0, 10, 10, 10), true, ""));
        guard.Bases.Add(new TouchedBase("B", new CellBox(10, 0, 0, 10, 10, 10), true, ""));
        Select(Ada, 8, 0, 0, 4, 2, 2); // across both bases: covered
        Assert.True(Run(Ada, Req("fill")).Ok);
        Select(Ada, 18, 0, 0, 4, 2, 2); // sticks out of B
        Assert.Equal(RefusalCode.OutsideOwnBases, Run(Ada, Req("fill")).Code);
        Select(Ada, 50, 0, 0, 2, 2, 2); // no base at all
        Assert.Equal(RefusalCode.OutsideOwnBases, Run(Ada, Req("fill")).Code);
    }

    [Fact]
    public void The_row_that_touches_a_base_needs_its_right_but_is_not_in_it()
    {
        var op = Add("fill", Fill);
        perms.Grant(Ada, ShaperNodes.Bases);
        guard.Bases.Add(new TouchedBase("Bob's base", new CellBox(0, 0, 0, 12, 12, 12), true, "") { Inside = new CellBox(1, 1, 1, 10, 10, 10) });
        Select(Ada, 0, 5, 5, 1, 1, 1);
        Assert.True(Run(Ada, Req("fill")).Ok);
        Assert.True(op.Last!.Edit.InBases); // or Kiln refuses it, beside one's own base too

        settings.Find("builder")!.OwnBasesOnly = true;
        Assert.Equal(RefusalCode.OutsideOwnBases, Run(Ada, Req("fill")).Code);
        settings.Find("builder")!.OwnBasesOnly = false;

        guard.Bases[0] = guard.Bases[0] with { MayBuild = false, Reason = "You can't build in Bob's base." };
        Assert.Equal((RefusalCode.Base, "You can't build in Bob's base."), (Run(Ada, Req("fill")).Code, Run(Ada, Req("fill")).Text));
    }

    [Fact]
    public void Water_asks_for_the_right_of_one_base_not_of_its_neighbours()
    {
        CellBox ada = new(1, 0, 0, 10, 10, 10), bob = new(11, 0, 0, 10, 10, 10); // side by side: each touches the other's first row
        guard.Bases.Add(new TouchedBase("Ada's base", new CellBox(0, 0, 0, 12, 10, 10), true, "") { Inside = ada });
        guard.Bases.Add(new TouchedBase("Bob's base", new CellBox(10, 0, 0, 12, 10, 10), false, "no") { Inside = bob });
        Assert.True(TouchedBase.MayBuildIn(guard, Ada, ada));
        Assert.False(TouchedBase.MayBuildIn(guard, Ada, bob));
        Assert.False(TouchedBase.MayBuildIn(guard, Ada, new CellBox(40, 0, 0, 5, 5, 5))); // not known
        Assert.False(TouchedBase.MayBuildIn(guard, Ada, default));
    }

    [Fact]
    public void Water_gets_no_yes_for_a_base_inside_another_or_unknown_to_the_guard()
    {
        CellBox ada = new(0, 0, 0, 20, 20, 20);
        guard.Found("Ada's base", ada, mine: true);
        Assert.True(TouchedBase.MayBuildIn(guard, Ada, ada));
        Assert.True(TouchedBase.MayBuildIn(guard, Ada, new CellBox(2, 2, 2, 9, 9, 9))); // one altar of several
        Assert.True(TouchedBase.MayBuildIn(guard, Ada, new CellBox(19, 19, 19, 1, 1, 1)));
        Assert.False(TouchedBase.MayBuildIn(guard, Ada, new CellBox(8, 0, 0, 20, 20, 20))); // a base the guard doesn't know, half in Ada's
        Assert.False(TouchedBase.MayBuildIn(guard, Ada, new CellBox(20, 0, 0, 1, 1, 1)));

        CellBox small = new(8, 8, 8, 4, 4, 4), over = new(8, 0, 0, 20, 20, 20);
        guard.Found("Bob's hut", small, mine: false); // in the middle of Ada's
        Assert.False(TouchedBase.MayBuildIn(guard, Ada, small));
        Assert.False(TouchedBase.MayBuildIn(guard, Ada, ada));
        guard.Bases.RemoveAt(1);
        guard.Found("Bob's base", over, mine: false); // half over Ada's
        Assert.False(TouchedBase.MayBuildIn(guard, Ada, over));
        Assert.False(TouchedBase.MayBuildIn(guard, Ada, ada));
    }

    [Theory]
    [InlineData(-1, 4, 4)]
    [InlineData(10, 4, 4)]
    [InlineData(4, -1, 4)]
    [InlineData(4, 10, 4)]
    [InlineData(4, 4, -1)]
    [InlineData(4, 4, 10)]
    [InlineData(10, 10, 10)] // only a corner touches
    public void The_row_beside_a_base_says_the_same_in_the_preview_and_on_Enter_on_every_side(int x, int y, int z)
    {
        CellBox home = new(0, 0, 0, 10, 10, 10);
        var op = new TestOp("fill", Fill) { Previews = true };
        registry.Register(op);
        void Both(EntityId who, RefusalCode code, string? text = null)
        {
            foreach (var flags in new[] { RequestFlags.Preview, RequestFlags.None })
            {
                var r = Run(who, Req("fill", flags));
                Assert.Equal(code, r.Code);
                if (text is not null) Assert.Contains(text, r.Text);
                if (r.Ok) Assert.Equal(guard.Bases.Count > 0, op.Last!.Edit.InBases);
            }
        }
        Select(Ada, x, y, z, 1, 1, 1);
        Select(Root, x, y, z, 1, 1, 1);
        guard.Found("Bob's base", home, mine: false);
        Both(Ada, RefusalCode.Base, "Bob's base");
        Both(Root, RefusalCode.None);
        perms.Grant(Ada, ShaperNodes.Bases);
        Both(Ada, RefusalCode.Base, "You can't build in Bob's base.");
        guard.Bases.Clear();
        guard.Found("Ada's base", home, mine: true);
        Both(Ada, RefusalCode.None);
        perms.Nodes[Ada.Value].Remove(ShaperNodes.Bases);
        Both(Ada, RefusalCode.Base, "Ada's base");

        // One cell farther out nothing touches it.
        guard.Bases.Clear();
        static int Out(int c) => c < 0 ? c - 1 : c >= 10 ? c + 1 : c;
        Select(Ada, Out(x), Out(y), Out(z), 1, 1, 1);
        guard.Found("Bob's base", home, mine: false);
        var free = Run(Ada, Req("fill"));
        Assert.True(free.Ok, free.Text);
        Assert.False(op.Last!.Edit.InBases);
    }

    [Theory]
    [InlineData(0, 0, 0, 4, 4, 4, true)]
    [InlineData(0, 0, 0, 5, 4, 4, false)]
    [InlineData(1, 1, 1, 2, 2, 2, true)]
    public void Box_cover_math(int x, int y, int z, int sx, int sy, int sz, bool covered)
    {
        var areas = new[] { new CellBox(0, 0, 0, 2, 4, 4), new CellBox(2, 0, 0, 2, 4, 2), new CellBox(2, 0, 2, 2, 4, 2) };
        Assert.Equal(covered, RequestPipeline.Covered(new CellBox(x, y, z, sx, sy, sz), areas));
    }

    [Fact]
    public void Protected_objects_refuse_destructive_edits_unless_an_admin_includes_them()
    {
        var op = Add("dig", Fill);
        var keep = Add("paint", OperationTraits.Edits | OperationTraits.NeedsSelection);
        guard.Protected.Add((new CellBox(1, 1, 1, 1, 1, 1), new GuardedObject(new EntityId(99), "Flame Altar", default)));
        Select(Ada, 0, 0, 0, 4, 4, 4);
        var r = Run(Ada, Req("dig"));
        Assert.Equal(RefusalCode.Protected, r.Code);
        Assert.Contains("Flame Altar", r.Text);
        Assert.True(Run(Ada, Req("paint")).Ok);

        Select(Root, 0, 0, 0, 4, 4, 4);
        Assert.Equal(RefusalCode.Protected, Run(Root, Req("dig")).Code);
        Assert.True(Run(Root, Req("dig", RequestFlags.IncludeProtected)).Ok);
        Assert.True(op.Last!.Edit.IncludeProtected);
    }

    [Fact]
    public void Edits_carry_the_players_history_owner_and_the_kept_or_temporary_switch()
    {
        var op = Add("fill", Fill);
        Select(Ada, 0, 0, 0, 2, 2, 2);
        Assert.True(Run(Ada, Req("fill", RequestFlags.Temporary)).Ok);
        var e = op.Last!.Edit;
        Assert.Equal(("player:3", Ada, true, false, "Test fill"), (e.Owner, e.Actor, e.Temporary, e.InBases, e.Label));
        Assert.True(Run(Ada, Req("fill")).Ok);
        Assert.False(op.Last!.Edit.Temporary);
        Assert.Equal([("player:3", settings.HistoryEntries, settings.HistoryCells)], world.Depths);
    }

    [Fact]
    public void A_failing_operation_is_a_refusal_and_frees_the_player()
    {
        var op = Add("fill", Fill);
        op.Body = _ => throw new InvalidOperationException("boom");
        Select(Ada, 0, 0, 0, 2, 2, 2);
        var r = Run(Ada, Req("fill"));
        Assert.Equal(RefusalCode.Failed, r.Code);
        Assert.DoesNotContain("boom", r.Text);
        Assert.Null(pipe.StateOf(Ada).Job);
    }

    [Fact]
    public void A_selection_change_is_sent_to_the_player()
    {
        var op = Add("grow", OperationTraits.Free, ShaperTabs.Select);
        op.Body = ctx => { ctx.State.SetPos1(new CellPos(1, 2, 3)); return Task.FromResult(OperationOutcome.Done("ok")); };
        Assert.True(Run(Ada, Req("grow")).Ok);
        var (who, state) = Assert.Single(replies.Selections);
        Assert.Equal(Ada, who);
        Assert.Equal(new CellPos(1, 2, 3), state.Pos1);
    }

    [Fact]
    public async Task Kept_edits_outside_bases_count_as_kept_areas_and_temporary_ones_do_not()
    {
        Add("fill", Fill);
        Select(Ada, 0, 0, 0, 2, 2, 2);
        Assert.True((await pipe.Submit(Caller(Ada, 7656), Req("fill", RequestFlags.Temporary))).Ok);
        Assert.Equal(0, pipe.Services.Kept.Count);
        Assert.True((await pipe.Submit(Caller(Ada, 7656), Req("fill"))).Ok);
        var area = Assert.Single(pipe.Services.Kept.Areas());
        Assert.Equal([7656UL], area.Owners);
    }

    [Fact]
    public void A_player_who_leaves_loses_their_history_and_job()
    {
        var op = Add("fill", Fill);
        var gate = new TaskCompletionSource<OperationOutcome>();
        CancellationToken seen = default;
        op.Body = ctx => { seen = ctx.Cancel; return gate.Task; };
        Select(Ada, 0, 0, 0, 2, 2, 2);
        _ = pipe.Submit(Caller(Ada), Req("fill"));
        pipe.Forget(Ada);
        Assert.True(seen.IsCancellationRequested);
        Assert.False(pipe.TryGetState(Ada, out _));
        // The history goes when the job has ended: until then a canceled move may still need it to put the build back.
        gate.SetResult(OperationOutcome.Done("late"));
        Assert.Equal(["player:3"], world.Forgotten);
    }

    [Fact]
    public void A_preview_of_an_operation_without_one_is_refused_and_never_runs()
    {
        var op = Add("fill", Fill);
        Select(Ada, 0, 0, 0, 2, 2, 2);
        var r = Run(Ada, Req("fill", RequestFlags.Preview));
        Assert.Equal(RefusalCode.NoPreview, r.Code);
        Assert.Equal(0, op.Runs);
        world.AssertUntouched();
        Assert.Equal(0, pipe.Services.Kept.Count);
    }

    [Fact]
    public void A_group_named_like_a_permission_group_gives_its_limits()
    {
        settings.Groups.Add("kids=limited");
        settings.Groups.Add("vip=trusted");
        settings.Trusted.MaxSelectionCells = 5;
        settings.Trusted.Tabs = ["Select", "Shape"];
        perms.Groups[Ada.Value] = ["default", "vip"];
        var g = pipe.Grant(Ada);
        Assert.Equal(("trusted", 5L), (g.Group, g.MaxCells));
        Assert.Equal(ShaperTabs.Select | ShaperTabs.Shape, g.Tabs);
        Assert.Equal("admin", pipe.Grant(Root).Group);
        Assert.False(pipe.Grant(Bo).CanUse);
    }
}
