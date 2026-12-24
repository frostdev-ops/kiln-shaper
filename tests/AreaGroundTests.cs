using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.PlanView;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>The line where the ground meets a marked area: the rule for it, what the server reads and how little, and when the
/// client asks.</summary>
public sealed class AreaGroundTests
{
    private const int None = AreaGroundData.None;
    private static readonly EntityId Ada = new(3), Bob = new(4);
    private readonly FakeWorld world = new();
    private readonly OperationRegistry registry = new();
    private readonly RequestPipeline pipe;

    public AreaGroundTests()
    {
        KilnShaper.Adapters.CoreSelection.Register();
        var settings = new ShaperServerSettings();
        var services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        var perms = new FakePermissions();
        pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());
        perms.Grant(Ada, ShaperNodes.Use);
    }

    // ---- the rule ----

    [Theory]
    [InlineData("......", None)] // hangs above everything
    [InlineData("#.....", 0)]    // ground right under it: it stands on it
    [InlineData("##....", 1)]
    [InlineData("#...#.", 4)]    // a roof over a hollow: the topmost surface
    [InlineData("######", 5)]    // buried: up to its top cell
    [InlineData(".....#", 5)]
    public void A_columns_height_is_its_topmost_ground_from_the_cell_under_the_area(string column, int height) =>
        Assert.Equal(height, AreaGroundData.Height(column.Select(c => c == '#').ToArray()));

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(64, 64, 1)]
    [InlineData(65, 33, 2)]
    [InlineData(128, 64, 2)]
    [InlineData(1000, 63, 16)]
    [InlineData(100_000, 64, 1563)]
    public void A_long_side_is_cut_into_at_most_64_runs(int length, int points, int step)
    {
        Assert.Equal(step, AreaGroundData.Step(length));
        Assert.Equal(points, AreaGroundData.Points(length));
        var box = new CellBox(10, 0, 20, length, 4, 3);
        for (int i = 0; i < points; i++)
        {
            var (x, z) = AreaGroundData.Column(box, 0, i);
            Assert.InRange(x - box.X, i * step, Math.Min(length, (i + 1) * step) - 1); // a column of its own run
            Assert.Equal(box.Z, z);
        }
        Assert.Equal(box.Z + 2, AreaGroundData.Column(box, 2, 0).Z);
    }

    [Fact]
    public void Flat_ground_is_one_line_round_each_side()
    {
        var pieces = Line(new(0, 0, 0, 6, 8, 4), [Same(6, 0), Same(4, 0), Same(6, 0), Same(4, 0)]);
        Assert.Equal(4, pieces.Length);
        Assert.All(pieces, p => Assert.True(p.From.Y == 0 && p.To.Y == 0));
        Assert.Contains(new GroundPiece(new(0, 0, 0), new(6, 0, 0)), pieces);
        Assert.Contains(new GroundPiece(new(6, 0, 0), new(6, 0, 4)), pieces);
        Assert.Contains(new GroundPiece(new(0, 0, 4), new(6, 0, 4)), pieces);
        Assert.Contains(new GroundPiece(new(0, 0, 0), new(0, 0, 4)), pieces);
    }

    [Fact]
    public void Stairs_step_up_and_meet_at_the_corners()
    {
        // up along x at the low z, level up there at the high z
        var pieces = Line(new(0, 0, 0, 4, 8, 2), [[1, 2, 3, 4], [4, 4], [1, 2, 3, 4], [1, 1]]);
        Assert.Contains(new GroundPiece(new(0, 1, 0), new(1, 1, 0)), pieces);
        Assert.Contains(new GroundPiece(new(1, 1, 0), new(1, 2, 0)), pieces); // the riser
        Assert.Contains(new GroundPiece(new(3, 4, 0), new(4, 4, 0)), pieces);
        Assert.Contains(new GroundPiece(new(4, 4, 0), new(4, 4, 2)), pieces);
        Assert.Contains(new GroundPiece(new(0, 1, 0), new(0, 1, 2)), pieces);
        Assert.DoesNotContain(pieces, p => p.From.X == 4 && p.To.X == 4 && p.From.Y != p.To.Y); // the corner meets at one height
    }

    [Fact]
    public void A_hole_leaves_a_gap_and_a_step_at_a_corner_is_joined()
    {
        var pieces = Line(new(0, 0, 0, 3, 4, 1), [[2, None, 2], [3], [2, None, 2], [2]]);
        Assert.DoesNotContain(pieces, p => p.From.Z == 0 && p.To.Z == 0 && p.From.X <= 1 && p.To.X >= 2 && p.From.Y == p.To.Y);
        Assert.DoesNotContain(pieces, p => p.From.Y == None || p.To.Y == None);
        // side x = 3 stands at 3, its neighbours at 2: a riser at each of its two corners
        Assert.Contains(new GroundPiece(new(3, 2, 0), new(3, 3, 0)), pieces);
        Assert.Contains(new GroundPiece(new(3, 3, 1), new(3, 2, 1)), pieces);
    }

    [Fact]
    public void A_hanging_area_has_no_line_and_a_buried_one_has_it_along_its_top()
    {
        var box = new CellBox(0, 0, 0, 5, 3, 5);
        Assert.Empty(Line(box, [Same(5, None), Same(5, None), Same(5, None), Same(5, None)]));
        var buried = Line(box, [Same(5, 3), Same(5, 3), Same(5, 3), Same(5, 3)]);
        Assert.Equal(4, buried.Length);
        Assert.All(buried, p => Assert.True(p.From.Y == 3 && p.To.Y == 3));
    }

    [Fact]
    public void A_long_sides_line_ends_at_the_box()
    {
        var box = new CellBox(0, 0, 0, 1000, 4, 1);
        var pieces = Line(box, [Same(63, 1), Same(1, 1), Same(63, 1), Same(1, 1)]);
        Assert.Contains(new GroundPiece(new(0, 1, 0), new(1000, 1, 0)), pieces);
        Assert.All(pieces, p => Assert.InRange(p.To.X, 0, 1000));
    }

    [Fact]
    public void The_answer_reads_back_and_a_wrong_one_is_refused()
    {
        var sent = new AreaGroundData(new(-5, 1, 2, 70, 3, 2), [Same(35, 1), [2, None], Same(35, 0), [3, 3]], false, 2);
        Assert.True(AreaGroundData.TryRead(sent.Write(), out var got));
        Assert.Equal(sent.Box, got.Box);
        for (int i = 0; i < 4; i++) Assert.Equal(sent.Sides![i], got.Sides![i]);
        Assert.False(got.Inside);
        Assert.Equal(2, got.Under);
        Assert.False(AreaGroundData.TryRead(sent.Write().Set("ground.side1", "1,2,3"), out _)); // not as many as the box has
        Assert.False(AreaGroundData.TryRead(sent.Write().Set("ground.side1", "1,4"), out _));   // higher than the box
        Assert.False(AreaGroundData.TryRead(new ShaperArgs(), out _));
    }

    private static int[] Same(int count, int height) => Enumerable.Repeat(height, count).ToArray();

    private static GroundPiece[] Line(CellBox box, int[][] sides) => GroundLine.Pieces(new(box, sides, null, null));

    // ---- the server ----

    private OperationOutcome Run(EntityId who, string op, params (string, object)[] args)
    {
        var a = new ShaperArgs();
        foreach (var (k, v) in args) a.Set(k, v.ToString()!);
        return pipe.Submit(new ShaperCaller(who, "p", 0, false), new ShaperRequest(1, op, null, a, RequestFlags.None)).GetAwaiter().GetResult();
    }

    private void Mark(CellPos a, CellPos b)
    {
        Assert.True(Run(Ada, "pos1", ("pos", $"{a.X},{a.Y},{a.Z}")).Ok);
        Assert.True(Run(Ada, "pos2", ("pos", $"{b.X},{b.Y},{b.Z}")).Ok);
    }

    private AreaGroundData Ask()
    {
        var r = Run(Ada, AreaGroundData.Op);
        Assert.True(r.Ok, r.Text);
        world.AssertUntouched();
        Assert.True(AreaGroundData.TryRead(r.Data!, out var ground));
        return ground;
    }

    private void Fill(int x0, int x1, int y0, int y1, int z0, int z1, ushort cell = 16 | 255 << 8)
    {
        for (int x = x0; x <= x1; x++)
        for (int y = y0; y <= y1; y++)
        for (int z = z0; z <= z1; z++)
            world.Cells[new CellPos(x, y, z)] = new Voxel(cell);
    }

    [Theory]
    [InlineData(-1, 0, 1)]    // on flat ground: the line along its bottom, and it stands on it
    [InlineData(-3, None, 3)] // over it: no line, but the ground is near
    [InlineData(-9, None, null)]
    public void An_empty_area_says_how_far_under_it_the_ground_is(int top, int height, int? under)
    {
        Fill(0, 7, top - 2, top, 0, 7);
        Mark(new(0, 0, 0), new(7, 5, 7));
        var g = Ask();
        Assert.All(g.Sides!, side => Assert.All(side, h => Assert.Equal(height, h)));
        Assert.False(g.Inside);
        Assert.Equal(under, g.Under);
    }

    [Fact]
    public void Ground_in_the_area_gives_its_surface_on_every_side()
    {
        for (int x = 0; x < 8; x++) Fill(x, x, -2, x / 2, 0, 7); // stairs up along x
        Mark(new(0, 0, 0), new(7, 5, 7));
        var g = Ask();
        Assert.Equal([1, 1, 2, 2, 3, 3, 4, 4], g.Sides![0]);
        Assert.Equal(Same(8, 4), g.Sides[1]);
        Assert.Equal(g.Sides[0], g.Sides[2]);
        Assert.Equal(Same(8, 1), g.Sides[3]);
        Assert.True(g.Inside);
        Assert.Null(g.Under);
    }

    [Fact]
    public void Blocks_count_like_ground()
    {
        Fill(0, 0, 2, 2, 0, 0, 200 | 255 << 8); // one block on the corner
        Mark(new(0, 0, 0), new(3, 3, 3));
        var g = Ask();
        Assert.Equal([3, None, None, None], g.Sides![0]);
        Assert.True(g.Inside);
    }

    [Fact]
    public void An_area_on_a_roof_stands_on_the_blocks_not_on_the_ground_far_below()
    {
        Fill(0, 3, -1, -1, 0, 3, 200 | 255 << 8);
        Fill(0, 3, -22, -20, 0, 3);
        Mark(new(0, 0, 0), new(3, 3, 3));
        var g = Ask();
        Assert.False(g.Inside);
        Assert.Equal(1, g.Under); // the card's word for it names both
    }

    [Fact]
    public void A_mound_that_reaches_no_side_still_counts_as_inside()
    {
        Fill(3, 4, 0, 1, 3, 4);
        Fill(0, 7, -1, -1, 0, 7);
        Mark(new(0, 0, 0), new(7, 3, 7));
        var g = Ask();
        Assert.All(g.Sides!, side => Assert.Equal(Same(8, 0), side));
        Assert.True(g.Inside);
    }

    [Fact]
    public void A_ball_counts_only_its_own_cells_as_inside()
    {
        Assert.True(Run(Ada, "sel", ("#0", "sphere")).Ok);
        Mark(new(8, 8, 8), new(16, 8, 8));
        Fill(0, 0, 0, 0, 0, 0); // far from it
        var box = Ask().Box;
        Fill(box.X, box.X, box.Y, box.Y, box.Z, box.Z); // a corner of its box, outside the ball
        var g = Ask();
        Assert.False(g.Inside);
        Assert.Equal(1, g.Sides![0][0]); // the line goes along the box
    }

    [Fact]
    public void A_huge_area_is_read_in_a_few_columns_and_not_through()
    {
        Mark(new(0, 0, 0), new(699, 9, 699)); // 4.9 million cells
        world.Reads.Clear();
        var g = Ask();
        Assert.Null(g.Inside);
        Assert.All(g.Sides!, side => Assert.InRange(side.Length, 1, AreaGroundData.MostPoints));
        Assert.InRange(world.Reads.Count, 1, 4 * AreaGroundData.MostPoints);
        Assert.InRange(world.Reads.Sum(b => b.Count), 1, 4 * AreaGroundData.MostPoints * 11);
    }

    [Fact]
    public void A_big_empty_area_is_read_through_in_parts_Kiln_takes()
    {
        Mark(new(0, 0, 0), new(599, 15, 399)); // 3.8 million cells
        var g = Ask();
        Assert.False(g.Inside);
        Assert.All(world.Reads, b => Assert.InRange(b.Count, 1, KilnShaper.Ops.CellIo.ReadBlockCells));
    }

    [Fact]
    public void A_very_tall_area_and_a_curve_get_no_line()
    {
        Mark(new(0, 0, 0), new(1, 600, 1));
        var g = Ask();
        Assert.Null(g.Sides);
        Assert.Null(g.Inside);
        Assert.Empty(GroundLine.Pieces(g));
    }

    [Fact]
    public void It_takes_Shapers_right_and_an_area()
    {
        var none = Run(Ada, AreaGroundData.Op);
        Assert.Equal(RefusalCode.NoSelection, none.Code);
        Assert.Equal(RefusalCode.NoPermission, Run(Bob, AreaGroundData.Op).Code);
        Assert.Empty(world.Reads);
    }

    [Fact]
    public void Canceling_whatever_runs_leaves_the_lines_read_alone()
    {
        Mark(new(0, 0, 0), new(3, 3, 3));
        var turn = new TaskCompletionSource();
        world.LoadTurn = turn.Task;
        var asking = pipe.Submit(new ShaperCaller(Ada, "p", 0, false), new ShaperRequest(7, AreaGroundData.Op, null, new ShaperArgs(), RequestFlags.None));
        Assert.False(asking.IsCompleted);
        Assert.False(pipe.Cancel(Ada, 0));
        turn.SetResult();
        Assert.True(asking.GetAwaiter().GetResult().Ok);
    }

    // ---- the client ----

    private long now = 10_000;
    private readonly List<uint> asked = [], canceled = [];

    private AreaGroundWatch Watch() => new(() => now, () => { asked.Add((uint)asked.Count + 1); return (uint)asked.Count; }, canceled.Add);

    private static SelectionWire Area(int y = 0) => new(SelectionShape.Cuboid, new CellBox(0, y, 0, 4, 4, 4), 1, []);

    private static ShaperResult Answered(uint id, SelectionWire area) =>
        new(id, AreaGroundData.Op, true, 0, 0, "", new AreaGroundData(area.Bounds, [Same(4, 0), Same(4, 0), Same(4, 0), Same(4, 0)], false, 1).Write());

    // Ticks while the area is shown, this long.
    private void Pass(AreaGroundWatch watch, SelectionWire? area, long ms, bool shown = true, bool can = true)
    {
        for (long end = now + ms; now < end; )
        {
            now += 50;
            if (shown) watch.Showing();
            watch.Tick(area, can);
        }
    }

    [Fact]
    public void It_asks_once_the_area_has_stood_still_for_a_moment()
    {
        var watch = Watch();
        Pass(watch, Area(), AreaGroundWatch.Settle - 50);
        Assert.Empty(asked);
        Pass(watch, Area(), 100);
        Assert.Single(asked);
        Pass(watch, Area(), 5_000); // no answer yet: not asked again
        Assert.Single(asked);
        Assert.True(watch.Answer(Answered(1, Area())));
        Assert.True(watch.Current!.About(Area()));
        Assert.Equal(4, watch.Current.Line.Length);
        Pass(watch, Area(), 5_000);
        Assert.Single(asked); // known: nothing more to ask
    }

    [Fact]
    public void An_answer_for_an_older_area_is_dropped()
    {
        var watch = Watch();
        Pass(watch, Area(), 500);
        Pass(watch, Area(1), 100);
        Assert.Equal([1u], canceled);
        Assert.True(watch.Answer(Answered(1, Area()))); // ours, so nobody else has to look at it
        Assert.Null(watch.Current);
        Pass(watch, Area(1), AreaGroundWatch.Pace);
        Assert.Equal(2, asked.Count);
    }

    [Fact]
    public void After_a_change_it_asks_again_and_keeps_the_old_line_meanwhile()
    {
        var watch = Watch();
        Pass(watch, Area(), 500);
        watch.Answer(Answered(1, Area()));
        watch.Changed();
        Pass(watch, Area(), 100);
        Assert.Single(asked); // still settling
        Assert.NotNull(watch.Current);
        Pass(watch, Area(), AreaGroundWatch.Pace);
        Assert.Equal(2, asked.Count);
    }

    [Fact]
    public void A_line_from_before_a_change_goes_when_the_server_cant_say_how_it_is_now()
    {
        var watch = Watch();
        Pass(watch, Area(), 500);
        watch.Answer(Answered(1, Area()));
        watch.Changed();
        Pass(watch, Area(), AreaGroundWatch.Pace + 500);
        Assert.NotNull(watch.Current);
        watch.Refused(new ShaperRefusal(2, AreaGroundData.Op, RefusalCode.Failed, "Something went wrong."));
        Assert.Null(watch.Current);
    }

    [Fact]
    public void It_is_never_asked_often()
    {
        var watch = Watch();
        for (int i = 0; i < 40; i++) // the area moves a cell every half second
        {
            Pass(watch, Area(i), 500);
            if (asked.Count > 0) watch.Answer(Answered(asked[^1], Area(i)));
        }
        Assert.InRange(asked.Count, 1, (int)(20_000 / AreaGroundWatch.Pace) + 1);
    }

    [Fact]
    public void Nothing_is_asked_while_nothing_would_be_drawn_or_without_the_right_server()
    {
        var watch = Watch();
        Pass(watch, Area(), 3_000, shown: false);
        Pass(watch, Area(), 3_000, can: false);
        Pass(watch, null, 3_000);
        Pass(watch, Area() with { Shape = SelectionShape.Curve }, 3_000);
        Assert.Empty(asked);
    }

    [Fact]
    public void Too_fast_is_tried_later_and_another_refusal_is_the_end()
    {
        var watch = Watch();
        Pass(watch, Area(), 500);
        Assert.True(watch.Refused(new ShaperRefusal(1, AreaGroundData.Op, RefusalCode.RateLimited, "Too fast.")));
        Pass(watch, Area(), AreaGroundWatch.Backoff - 500);
        Assert.Single(asked);
        Pass(watch, Area(), 1_000);
        Assert.Equal(2, asked.Count);
        watch.Refused(new ShaperRefusal(2, AreaGroundData.Op, RefusalCode.UnknownOperation, "Unknown."));
        Pass(watch, Area(), 60_000);
        Assert.Equal(2, asked.Count);
        Assert.Null(watch.Current);
        Assert.False(watch.Refused(new ShaperRefusal(9, "replace", RefusalCode.Nothing, "no")));
    }

    // ---- the whole client ----

    private static List<ShaperRequest> Questions(ModeToolPickingTests.Rig rig) =>
        rig.Transport.Sent.Where(r => r.Op == AreaGroundData.Op).ToList();

    private static void Tick(ModeToolPickingTests.Rig rig, int times = 20)
    {
        for (int i = 0; i < times; i++)
        {
            rig.ClientNow += 100;
            rig.Client.GroundOfArea(); // a card that shows it is up
            rig.Client.TickAreaGround();
        }
    }

    // The client's settings are the game's: it is built and driven on the tick thread.
    private static void InClient(Action<ModeToolPickingTests.Rig> test) => ModeToolPickingTests.Run(rig =>
    {
        rig.ClientNow = 50_000;
        test(rig);
    });

    [Fact]
    public void The_client_asks_keeps_the_answer_and_says_nothing_of_a_refusal() => InClient(rig =>
    {
        rig.Client.OnSelection(new(5, Area(), null, null, 64));
        Tick(rig);
        var question = Assert.Single(Questions(rig));
        Assert.Null(question.Selection); // about the area the server holds
        rig.Client.OnResult(Answered(question.Id, Area()));
        Assert.Equal(1, rig.Client.GroundOfArea()!.Under);
        rig.Client.OnResult(new ShaperResult(900, "set", true, 64, 1, "Filled.", ShaperArgs.Empty));
        Tick(rig);
        var again = Questions(rig)[^1];
        Assert.NotEqual(question.Id, again.Id);
        int said = rig.Said.Count;
        rig.Client.OnRefusal(new ShaperRefusal(again.Id, AreaGroundData.Op, RefusalCode.Failed, "Something went wrong."));
        Assert.Equal(said, rig.Said.Count);
        // an answer about another area says nothing of this one
        rig.Client.OnSelection(new(6, Area(3), null, null, 64));
        Assert.Null(rig.Client.GroundOfArea());
    });

    [Fact]
    public void An_older_server_is_never_asked() => InClient(rig =>
    {
        rig.Client.OnWelcome(new(ShaperProtocol.Version,
            new(true, true, "admin", ShaperTabs.All, 4_000_000, 0, 10, false, true, true, true, true, false, 64, "Ready"), .5)
            { Can = ServerCan.All & ~ServerCan.AreaGround });
        rig.Client.OnSelection(new(5, Area(), null, null, 64));
        Tick(rig);
        Assert.Empty(Questions(rig));
    });

    // ---- cost ----

    private sealed class Sink : IPlanDrawSink
    {
        public int Lines;
        public void Line(Vector2 a, Vector2 b, Color color, float thickness = 1.5f) => Lines++;
        public void FillPolygon(ReadOnlySpan<Vector2> points, Color color) { }
        public void Rect(float x0, float y0, float x1, float y1, Color color, float thickness = 1.5f, float rounding = 0) { }
        public void FillRect(float x0, float y0, float x1, float y1, Color color, float rounding = 0) { }
        public void Circle(float x, float y, float radius, Color color, float thickness = 1.5f, int segments = 24) { }
        public void FillCircle(float x, float y, float radius, Color color, int segments = 20) { }
        public void Text(float x, float y, string text, Color color, float size, TextAlign align = TextAlign.Left, TextStyle style = TextStyle.Shadow, bool middle = false) { }
        public float MeasureTextWidth(string text, float size) => text.Length * size * .5f;
    }

    [Fact]
    public void Drawing_the_line_makes_no_garbage()
    {
        var box = new CellBox(0, 0, 0, 128, 8, 128);
        var sides = new int[4][];
        for (int s = 0; s < 4; s++) sides[s] = Enumerable.Range(0, 64).Select(i => i % 5).ToArray();
        var pieces = Line(box, sides);
        Assert.InRange(pieces.Length, 100, 4 * 64 * 2 + 4);
        var sink = new Sink();
        var canvas = new WorldCanvas(sink, ViewLens.Of(new(CameraPose.LookAt(new(-10, 20, -10), new(30, 0, 30), Vector3.UnitY), 60, 16f / 9f, .1f, 5000,
            10, 10, 1, TimeSpan.FromMilliseconds(2)), PlanViewport.Full(1920, 1080)), 1);
        void Frames(int n)
        {
            for (int i = 0; i < n; i++) GroundLine.Draw(canvas, ShaperGrid.Default, box, pieces);
        }
        Frames(40);
        Assert.True(sink.Lines > 1000);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Frames(100);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
