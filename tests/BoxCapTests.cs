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

/// <summary>box-cap: a sphere, cylinder or outline sent by a client (or grown by a command) used to have no box limit, and
/// counting its cells walks its whole box on the tick thread. A huge thin one, with few cells in a vast box, stalled the
/// server for minutes. Every shape now has the curve's box cap and the group size check before anything counts it.</summary>
public sealed class BoxCapTests
{
    private readonly ClipboardFixture f = new();
    private static readonly EntityId Admin = ClipboardFixture.Player, Builder = new(81);
    private uint id = 7000;

    public BoxCapTests()
    {
        CoreSelection.Register();
        f.Permissions.Grant(Builder, ShaperNodes.Use);
    }

    private Task<OperationOutcome> Send(EntityId player, string op, SelectionWire? selection, params string[] words)
    {
        var args = new ShaperArgs();
        for (int i = 0; i < words.Length; i++) args.Set(ShaperArgs.PositionalKey(i), words[i]);
        return f.Pipe.Submit(new ShaperCaller(player, "player"), new ShaperRequest(++id, op, selection, args, RequestFlags.None));
    }

    /// <summary>Runs a request off the test thread and times it, so a stall fails the test instead of hanging the run.</summary>
    private static async Task<(OperationOutcome Result, long Ms)> Timed(Func<Task<OperationOutcome>> request)
    {
        var watch = Stopwatch.StartNew();
        var run = Task.Run(request);
        if (await Task.WhenAny(run, Task.Delay(10_000)) != run) Assert.Fail($"The request was still running after {watch.ElapsedMilliseconds} ms.");
        var result = await run;
        return (result, watch.ElapsedMilliseconds);
    }

    /// <summary>The pipeline's first request pays for loading its code; time the ones after it.</summary>
    private async Task WarmUp(EntityId player)
    {
        Assert.True((await Send(player, "sel", new SelectionWire(SelectionShape.Ellipsoid, new CellBox(0, 0, 0, 3, 3, 3), 1, []))).Ok);
        f.Pipe.StateOf(player).ClearSelection();
    }

    private static SelectionWire Sphere(CellBox box) => new(SelectionShape.Ellipsoid, box, 1, []);
    private static SelectionWire Cylinder(CellBox box) => new(SelectionShape.Cylinder, box, 1, []);
    private static SelectionWire Outline(CellBox box, params (int X, int Z)[] corners) => new(SelectionShape.PolygonPrism, box, 1, corners);

    private async Task Refused_fast(EntityId player, SelectionWire wire, RefusalCode code, string words)
    {
        await WarmUp(player);
        foreach (var op in new[] { "sel", "set" })
        {
            var (r, ms) = await Timed(() => op == "set" ? Send(player, "set", wire, "9") : Send(player, "sel", wire));
            Assert.False(r.Ok, r.Text);
            Assert.Equal(code, r.Code);
            Assert.Contains(words, r.Text);
            Assert.True(ms < 50, $"{op}: {ms} ms");
            Assert.Null(f.Pipe.StateOf(player).Selection);
        }
    }

    // ---- one shared box cap, for everyone ----

    [Fact]
    public Task A_huge_thin_sphere_from_a_client_is_refused_at_once() =>
        // Two cells thick: only the centre line is in it, but its box holds 20 billion cells.
        Refused_fast(Admin, Sphere(new CellBox(0, 0, 0, 2, 100_001, 100_001)), RefusalCode.TooLarge, "spread too far");

    [Fact]
    public Task A_huge_thin_cylinder_from_a_client_is_refused_at_once() =>
        Refused_fast(Admin, Cylinder(new CellBox(0, 0, 0, 2, 50_000, 100_001)), RefusalCode.TooLarge, "spread too far");

    [Fact]
    public Task A_huge_thin_outline_from_a_client_is_refused_at_once_whatever_box_it_claims() =>
        // A thin diagonal sliver; the wire's own box says 1 × 10 × 1, the corners reach 100,000 cells away.
        Refused_fast(Admin, Outline(new CellBox(0, 0, 0, 1, 10, 1), (0, 0), (100_000, 100_000), (100_001, 100_000)), RefusalCode.TooLarge, "spread too far");

    // review: a box whose cell count doesn't fit a whole number used to fall out as "doesn't fit together" (core's checked
    // count threw), not the cap's words.
    [Fact]
    public Task A_sphere_too_big_to_count_at_all_gets_the_cap_words() =>
        Refused_fast(Admin, Sphere(new CellBox(0, 0, 0, 3_000_000, 3_000_000, 3_000_000)), RefusalCode.TooLarge, "spread too far");

    [Fact]
    public void A_shape_too_big_to_count_at_all_is_refused_as_too_large()
    {
        Assert.Throws<SelectionTooLargeException>(() => CoreSelection.FromWire(Cylinder(new CellBox(0, 0, 0, 3_000_000, 3_000_000, 3_000_000))));
        Assert.Throws<SelectionTooLargeException>(() => CoreSelection.FromWire(Outline(new CellBox(0, 0, 0, 1, 3_000_000, 1),
            (0, 0), (2_999_999, 0), (2_999_999, 2_999_999), (0, 2_999_999))));
    }

    [Fact]
    public void A_shape_over_the_cap_is_never_made_so_nothing_counts_it()
    {
        var watch = Stopwatch.StartNew();
        Assert.Throws<SelectionTooLargeException>(() => CoreSelection.FromWire(Sphere(new CellBox(0, 0, 0, 2, 100_001, 100_001))));
        Assert.Throws<SelectionTooLargeException>(() => CoreSelection.FromWire(Cylinder(new CellBox(0, 0, 0, 513, 512, 512))));
        Assert.Throws<SelectionTooLargeException>(() => CoreSelection.FromWire(Outline(new CellBox(0, 0, 0, 1, 10, 1), (0, 0), (100_000, 100_000), (100_001, 100_000))));
        // Growing or stretching one past it is refused the same way, on every path.
        var ball = CoreSelection.FromWire(Sphere(new CellBox(0, 0, 0, 5, 5, 5)));
        Assert.Throws<SelectionTooLargeException>(() => ball.Expand(ShaperFace.Up, 100_000).Expand(ShaperFace.East, 100_000));
        Assert.Throws<SelectionTooLargeException>(() => ball.ExpandAll(300));
        Assert.Throws<SelectionTooLargeException>(() => CoreSelection.FromWire(Cylinder(new CellBox(0, 0, 0, 512, 512, 512))).Expand(ShaperFace.North, 1));
        // 256 corners take 64 × the room of their box (each cell test looks at every corner).
        var ring = Enumerable.Range(0, 256)
            .Select(i => ((int)Math.Round(300 + 300 * Math.Cos(i * Math.PI / 128)), (int)Math.Round(300 + 300 * Math.Sin(i * Math.PI / 128)))).ToArray();
        Assert.Throws<SelectionTooLargeException>(() => CoreSelection.FromWire(Outline(new CellBox(0, 0, 0, 601, 64, 601), ring)));
        watch.Stop();
        Assert.True(watch.ElapsedMilliseconds < 50, $"{watch.ElapsedMilliseconds} ms");

        // At the cap, in any proportions, a shape is made (and shifting never changes its box).
        Assert.NotNull(CoreSelection.FromWire(Sphere(new CellBox(0, 0, 0, 512, 512, 512))).Shift(new CellPos(1_000_000, -5, 7)));
        Assert.NotNull(CoreSelection.FromWire(Cylinder(new CellBox(-5792, 0, -5792, 11585, 1, 11585))));
        Assert.NotNull(CoreSelection.FromWire(Sphere(new CellBox(0, 0, 0, 1, (int)SelectionLimits.MaxBoundsCells, 1))));
        Assert.NotNull(CoreSelection.FromWire(Cylinder(new CellBox(0, 0, 0, 64, 32_768, 64))));
        Assert.NotNull(CoreSelection.FromWire(Outline(new CellBox(0, 0, 0, 601, 64, 601), (0, 0), (600, 0), (600, 600), (0, 600))));
        Assert.NotNull(CoreSelection.FromWire(Outline(new CellBox(0, 0, 0, 8192, 1, 16_384), (0, 0), (8191, 0), (8191, 16_383), (0, 16_383))));
    }

    [Fact]
    public async Task A_generated_ball_far_bigger_than_the_cap_still_works_inside_a_small_area()
    {
        // Kernels' own shapes are only tested cell by cell within what was read: the cap is for selections, not for them.
        await f.Select(0, 0, 0, 9, 9, 9);
        var r = await f.Run("sphere", "9", "300");
        Assert.True(r.Ok, r.Text);
    }

    [Fact]
    public async Task The_box_cap_refusal_names_the_shape_in_plain_words()
    {
        var r = await Send(Builder, "sel", Cylinder(new CellBox(0, 0, 0, 2, 50_000, 100_001)));
        Assert.Equal("That cylinder is spread too far to select. A sphere, cylinder or outline can reach up to 512 × 512 × 512 cells, or the same room in another shape. Make it smaller.", r.Text);
    }

    // ---- the group size check (4 × the selection limit), as curves have it ----

    [Fact]
    public async Task A_shape_far_bigger_than_the_group_may_change_is_refused_before_it_is_counted()
    {
        f.Settings.Builder.MaxSelectionCells = 2000;
        Assert.Equal(RefusalCode.TooLarge, (await Send(Builder, "sel", Sphere(new CellBox(0, 0, 0, 30, 30, 30)))).Code);
        Assert.Equal(RefusalCode.TooLarge, (await Send(Builder, "sel", Cylinder(new CellBox(0, 0, 0, 20, 30, 20)))).Code);
        Assert.Equal(RefusalCode.TooLarge, (await Send(Builder, "sel", Outline(new CellBox(0, 0, 0, 100, 1, 100), (0, 0), (99, 0), (99, 99), (0, 99)))).Code);
        var r = await Send(Builder, "set", Sphere(new CellBox(0, 0, 0, 30, 30, 30)), "9");
        Assert.Equal(RefusalCode.TooLarge, r.Code);
        Assert.Equal("That sphere spans far more than you can change at once (2,000 cells). Make it smaller.", r.Text);
        Assert.Null(f.Pipe.StateOf(Builder).Selection);

        // Up to 4 × the limit is held (with the usual "more than you can change" note), as a curve is.
        var held = await Send(Builder, "sel", Sphere(new CellBox(0, 0, 0, 20, 20, 20)));
        Assert.True(held.Ok, held.Text);
        Assert.True((await Send(Builder, "sel", Outline(new CellBox(0, 0, 0, 40, 5, 40), (0, 0), (39, 0), (39, 39), (0, 39)))).Ok);
    }

    [Fact]
    public async Task An_outline_with_many_corners_has_less_room_because_each_cell_test_looks_at_every_corner()
    {
        // 256 corners on a ring in a 201 × 1 × 201 box: 40,401 box cells, 64 × that in corner tests (2.6 M > 4 × 256 K).
        var ring = Enumerable.Range(0, 256)
            .Select(i => ((int)Math.Round(100 + 100 * Math.Cos(i * Math.PI / 128)), (int)Math.Round(100 + 100 * Math.Sin(i * Math.PI / 128)))).ToArray();
        await WarmUp(Builder);
        var (r, ms) = await Timed(() => Send(Builder, "sel", Outline(new CellBox(0, 0, 0, 201, 1, 201), ring)));
        Assert.Equal(RefusalCode.TooLarge, r.Code);
        Assert.True(ms < 50, $"{ms} ms");
        // The same box as a square outline is fine.
        Assert.True((await Send(Builder, "sel", Outline(new CellBox(0, 0, 0, 201, 1, 201), (0, 0), (200, 0), (200, 200), (0, 200)))).Ok);
    }

    // ---- commands that make shapes ----

    [Fact]
    public async Task Turning_a_huge_box_into_a_sphere_is_refused_at_once_and_the_box_stays()
    {
        await WarmUp(Admin);
        Assert.True((await Send(Admin, "pos1", null, "0,0,0")).Ok);
        Assert.True((await Send(Admin, "pos2", null, "100000,1,100000")).Ok);
        var box = f.Pipe.StateOf(Admin).Selection;
        foreach (var shape in new[] { "sphere", "cylinder", "outline" })
        {
            var (r, ms) = await Timed(() => Send(Admin, "sel", null, shape));
            Assert.Equal(RefusalCode.TooLarge, r.Code);
            Assert.Contains("spread too far", r.Text);
            Assert.True(ms < 50, $"{shape}: {ms} ms");
            Assert.Same(box, f.Pipe.StateOf(Admin).Selection);
        }
        // Within the cap but far over 4 × the builder's limit: refused the same way.
        f.Settings.Builder.MaxSelectionCells = 2000;
        Assert.True((await Send(Builder, "pos1", null, "0,0,0")).Ok);
        Assert.True((await Send(Builder, "pos2", null, "99,99,99")).Ok);
        Assert.Equal(RefusalCode.TooLarge, (await Send(Builder, "sel", null, "sphere")).Code);
        Assert.IsType<CuboidSelection>(f.Pipe.StateOf(Builder).Selection);
    }

    [Fact]
    public async Task Growing_a_sphere_past_the_cap_is_refused_at_once_and_the_sphere_stays()
    {
        await WarmUp(Admin);
        Assert.True((await Send(Admin, "sel", Sphere(new CellBox(0, 0, 0, 5, 5, 5)))).Ok);
        var held = f.Pipe.StateOf(Admin).Selection;
        foreach (var words in new[] { new[] { "100000", "all" }, new[] { "300", "all" }, new[] { "100000", "up" } })
        {
            var (r, ms) = await Timed(() => Send(Admin, "expand", null, words));
            if (words[1] == "up")
            {
                // One long line up is inside the cap (5 × 100,005 × 5); a second direction is not.
                Assert.True(r.Ok, r.Text);
                (r, ms) = await Timed(() => Send(Admin, "expand", null, "100000", "east"));
            }
            Assert.Equal(RefusalCode.TooLarge, r.Code);
            Assert.Contains("spread too far", r.Text);
            Assert.True(ms < 50, $"{string.Join(' ', words)}: {ms} ms");
        }
        Assert.Equal(SelectionShape.Ellipsoid, f.Pipe.StateOf(Admin).Selection!.Shape);
        Assert.NotSame(held, f.Pipe.StateOf(Admin).Selection); // the long line up stayed

        f.Settings.Builder.MaxSelectionCells = 2000;
        Assert.True((await Send(Builder, "sel", Sphere(new CellBox(0, 0, 0, 11, 11, 11)))).Ok);
        var small = f.Pipe.StateOf(Builder).Selection;
        var grown = await Send(Builder, "expand", null, "20", "all");
        Assert.Equal(RefusalCode.TooLarge, grown.Code);
        Assert.Same(small, f.Pipe.StateOf(Builder).Selection);
    }

    // ---- nothing usable is lost ----

    [Fact]
    public async Task The_largest_shapes_a_builder_may_hold_still_work()
    {
        // Default builder: 262,144 cells, so boxes up to 1,048,576.
        Assert.True((await Send(Builder, "sel", Sphere(new CellBox(0, 0, 0, 100, 100, 100)))).Ok);
        Assert.True((await Send(Builder, "sel", Cylinder(new CellBox(0, 0, 0, 64, 256, 64)))).Ok);
        Assert.True((await Send(Builder, "sel", Outline(new CellBox(0, 0, 0, 1000, 1, 1000), (0, 0), (999, 0), (999, 999), (0, 999)))).Ok);
        var set = await Send(Builder, "set", Sphere(new CellBox(0, 0, 0, 40, 40, 40)), "9");
        Assert.True(set.Ok, set.Text);
    }

    [Theory]
    [InlineData(4096, 1, 1024)]
    [InlineData(1, 4096, 1024)]
    [InlineData(2048, 2048, 1)]
    [InlineData(128, 256, 128)]
    [InlineData(4_194_304, 1, 1)]
    public void Every_shape_one_change_can_work_on_passes_both_checks_for_an_admin(int sx, int sy, int sz)
    {
        // A change reads at most 4,194,304 cells; an admin's default limit is that too. Both checks are made before counting.
        var grant = f.Pipe.Grant(Admin);
        var box = new CellBox(-7, 3, 11, sx, sy, sz);
        foreach (var wire in new[] { Sphere(box), Cylinder(box), Outline(box, (box.X, box.Z), (box.X + sx - 1, box.Z), (box.X + sx - 1, box.Z + sz - 1), (box.X, box.Z + sz - 1)) })
        {
            if (wire.Shape == SelectionShape.PolygonPrism && (sx == 1 || sz == 1)) continue; // an outline needs an area
            var made = SelectionFactory.TryCreate(wire, out var why);
            Assert.True(made is not null, why);
            Assert.Null(SelectionLimits.TooBig(made, grant));
        }
    }

    // ---- water: a selection's columns are listed only once its size is known to fit ----

    [Fact]
    public async Task Water_on_a_selection_far_over_the_limit_is_refused_before_its_columns_are_listed()
    {
        var registry = new OperationRegistry();
        var water = new FakeWater();
        var settings = new ShaperServerSettings();
        var services = new ShaperServices(new FakeWorld(), new FakeGuard(), new FakeLocator(), () => settings, registry) { Water = water };
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        var perms = new FakePermissions().Grant(Admin, ShaperNodes.Admin);
        var pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());
        uint n = 1;
        Task<OperationOutcome> Run(string op, params string[] words)
        {
            var args = new ShaperArgs();
            for (int i = 0; i < words.Length; i++) args.Set(ShaperArgs.PositionalKey(i), words[i]);
            return pipe.Submit(new ShaperCaller(Admin, "p", 0, true), new ShaperRequest(n++, op, null, args, RequestFlags.None, 7));
        }
        Assert.True((await Run("pos1", "0,0,0")).Ok);
        Assert.True((await Run("pos2", "1,0,1")).Ok);
        Assert.True((await Run("set", "water")).Ok);
        // One cell wide and tall, ten million long: 2.5 × the admin limit.
        Assert.True((await Run("pos2", "0,0,9999999")).Ok);
        foreach (var op in new[] { "set", "drain" })
        {
            var (r, ms) = await Timed(() => op == "set" ? Run("set", "water") : Run("drain"));
            Assert.Equal(RefusalCode.TooLarge, r.Code);
            Assert.Contains("You can change up to 4,194,304 at once", r.Text);
            Assert.True(ms < 50, $"{op}: {ms} ms");
        }
        Assert.Single(water.Begins);
    }
}
