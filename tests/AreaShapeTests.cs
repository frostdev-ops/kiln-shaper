using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Area shapes: the corners make the chosen shape (a sphere from its centre and a point on its edge), the shape stays
/// chosen, an outline is drawn point by point, the client hears the shape (typed or clicked), and the card's guide and the
/// aim ghost follow it. Requests go through the real server pipeline.</summary>
public sealed class AreaShapeTests
{
    private static readonly EntityId Builder = new(81);
    private readonly ClipboardFixture f = new();
    private uint id = 9000;

    public AreaShapeTests()
    {
        CoreSelection.Register();
        f.Permissions.Grant(Builder, ShaperNodes.Use);
    }

    private PlayerShaperState State => f.Pipe.StateOf(ClipboardFixture.Player);

    private Task<OperationOutcome> Run(string op, params string[] words) => f.Run(op, words);

    private static string Points(OperationOutcome o) =>
        ClientCommand.IsForward(o.Data, out var op, out var args) && op == PolygonOperation.ClientOp ? args.Get(PolygonOperation.PointsKey) ?? "" : "-";

    // A held sphere's centre and radius ((0, 0, 0), -1 for none).
    private static (CellPos, double) Ball(SelectionWire wire) => AreaShapes.SphereOf(wire) is { } s ? (s.Centre, s.Radius) : (default, -1);

    private static bool Open(OperationOutcome o) => o.Data?.Get(PolygonOperation.OpenKey) == "1";

    // ---- corners ----

    [Theory]
    [InlineData("box", SelectionShape.Cuboid)]
    [InlineData("ellipsoid", SelectionShape.Ellipsoid)]
    [InlineData("cylinder", SelectionShape.Cylinder)]
    public async Task Two_corners_make_the_chosen_shape_and_it_stays_chosen(string word, SelectionShape shape)
    {
        Assert.True((await Run("sel", word)).Ok);
        Assert.True((await Run("pos1", "0,0,0")).Ok);
        var second = await Run("pos2", "4,6,8");
        Assert.True(second.Ok, second.Text);
        Assert.Equal(shape, State.Selection!.Shape);
        Assert.Equal(new CellBox(0, 0, 0, 5, 7, 9), State.Selection.Bounds);
        Assert.Equal((new CellPos(0, 0, 0), new CellPos(4, 6, 8)), (State.Pos1, State.Pos2));
        // a later click still makes that shape (until another one is picked)
        Assert.True((await Run("pos2", "10,2,2")).Ok);
        Assert.Equal(shape, State.Selection!.Shape);
        Assert.Equal(new CellBox(0, 0, 0, 11, 3, 3), State.Selection.Bounds);
        Assert.True((await Run("sel", "box", "keep")).Ok);
        Assert.True((await Run("pos1", "1,1,1")).Ok);
        Assert.Equal(SelectionShape.Cuboid, State.Selection!.Shape);
    }

    [Fact]
    public async Task A_sphere_is_its_centre_then_a_point_on_its_edge()
    {
        Assert.True((await Run("sel", "sphere")).Ok);
        var centre = await Run("pos1", "10,10,10");
        Assert.Contains("Centre set at 10, 10, 10.", centre.Text);
        Assert.Contains("right click a point on the edge", centre.Text);
        Assert.True((await Run("pos2", "13,14,10")).Ok); // 5 cells away
        var held = Ball(State.Selection!.ToWire());
        Assert.Equal((new CellPos(10, 10, 10), 5d), held);
        Assert.Equal(new CellBox(5, 5, 5, 11, 11, 11), State.Selection.Bounds);
        Assert.True(State.Selection.Contains(new CellPos(13, 14, 10)));
        Assert.False(State.Selection.Contains(new CellPos(14, 14, 10)));
        Assert.Equal((new CellPos(10, 10, 10), new CellPos(13, 14, 10)), (State.Pos1, State.Pos2));
        // a new centre keeps the size: the edge moves along with it
        Assert.True((await Run("pos1", "20,10,10")).Ok);
        Assert.Equal(new CellPos(23, 14, 10), State.Pos2);
        Assert.Equal((new CellPos(20, 10, 10), 5d), Ball(State.Selection!.ToWire()));
        // a new edge point changes it
        Assert.True((await Run("pos2", "22,10,10")).Ok);
        Assert.Equal((new CellPos(20, 10, 10), 2d), Ball(State.Selection!.ToWire()));
    }

    [Fact]
    public void The_sphere_radius_rule_is_the_distance_between_the_cells_and_the_edge_cell_is_inside()
    {
        Assert.Equal(0, AreaShapes.Radius(new CellPos(3, 3, 3), new CellPos(3, 3, 3)));
        Assert.Equal(5, AreaShapes.Radius(new CellPos(0, 0, 0), new CellPos(3, 4, 0)));
        Assert.Equal(Math.Sqrt(3), AreaShapes.Radius(new CellPos(0, 0, 0), new CellPos(1, 1, 1)), 9);
        foreach (var edge in new[] { new CellPos(3, 4, 0), new CellPos(1, 1, 1), new CellPos(7, 0, 0), new CellPos(2, 9, 5) })
        {
            var centre = new CellPos(0, 0, 0);
            var sphere = SelectionFactory.TryCreate(AreaShapes.SphereWire(centre, AreaShapes.Radius(centre, edge)), out var why)!;
            Assert.True(sphere is not null, why);
            Assert.True(sphere.Contains(edge), $"{edge}");
            Assert.True(sphere.Contains(centre));
        }
        // one cell when both clicks are on it
        var dot = SelectionFactory.TryCreate(AreaShapes.SphereWire(new CellPos(4, 4, 4), 0), out _)!;
        Assert.Equal(1, dot.CellCount);
    }

    [Fact]
    public async Task A_shape_over_the_limit_from_corners_is_a_box_for_now_and_says_why()
    {
        f.Settings.Builder.MaxSelectionCells = 2000;
        Assert.True((await Send(Builder, "sel", "ellipsoid")).Ok);
        Assert.True((await Send(Builder, "pos1", "0,0,0")).Ok);
        var r = await Send(Builder, "pos2", "99,99,99");
        Assert.True(r.Ok, r.Text);
        Assert.Contains("The area is a box for now, not an oval.", r.Text);
        var state = f.Pipe.StateOf(Builder);
        Assert.IsType<CuboidSelection>(state.Selection);
        Assert.Equal(AreaForm.Ellipsoid, state.Area);
    }

    private Task<OperationOutcome> Send(EntityId player, string op, params string[] words)
    {
        var args = new ShaperArgs();
        for (int i = 0; i < words.Length; i++) args.Set(ShaperArgs.PositionalKey(i), words[i]);
        return f.Pipe.Submit(new ShaperCaller(player, "player"), new ShaperRequest(++id, op, null, args, RequestFlags.None));
    }

    [Fact]
    public async Task Picking_a_shape_with_an_area_held_turns_it_into_that_shape_and_says_so()
    {
        await f.Select(0, 0, 0, 8, 8, 8);
        var r = await Run("sel", "sphere");
        Assert.True(r.Ok, r.Text);
        Assert.StartsWith("The area is now a ball.", r.Text);
        Assert.Equal((new CellPos(4, 4, 4), 4d), Ball(State.Selection!.ToWire()));
        Assert.Equal((new CellPos(4, 4, 4), new CellPos(8, 4, 4)), (State.Pos1, State.Pos2));
        // keep: the shape is picked for the next corners and the held area stays
        Assert.True((await Run("sel", "cylinder", "keep")).Ok);
        Assert.Equal(AreaForm.Cylinder, State.Area);
        Assert.Equal(SelectionShape.Ellipsoid, State.Selection!.Shape);
    }

    [Fact]
    public async Task With_the_sphere_picked_and_another_area_kept_the_next_click_starts_a_new_sphere()
    {
        // A box held, the sphere picked for the next areas: its corners aren't a centre and an edge, so the next left click is
        // the new centre (not a sphere as big as the box's diagonal).
        await f.Select(0, 0, 0, 8, 8, 8);
        Assert.True((await Run("sel", "sphere", "keep")).Ok);
        Assert.IsType<CuboidSelection>(State.Selection);
        Assert.Equal(((CellPos?)null, (CellPos?)null), (State.Pos1, State.Pos2));
        var centre = await Run("pos1", "20,0,0");
        Assert.Contains("Now right click a point on the edge.", centre.Text);
        Assert.Null(State.Selection);
        Assert.True((await Run("pos2", "23,4,0")).Ok);
        Assert.Equal((new CellPos(20, 0, 0), 5d), Ball(State.Selection!.ToWire()));
        // grown on one side it is an oval, not a sphere: the next click starts a new sphere again
        Assert.True((await Run("expand", "2", "up")).Ok);
        Assert.Equal(((CellPos?)null, (CellPos?)null), (State.Pos1, State.Pos2));
        Assert.True((await Run("pos1", "40,0,0")).Ok);
        Assert.Equal(((CellPos?)new CellPos(40, 0, 0), (CellPos?)null), (State.Pos1, State.Pos2));
        // grown on all sides it is still a sphere around the same centre: a new centre keeps its size
        Assert.True((await Run("pos2", "42,0,0")).Ok);
        Assert.True((await Run("expand", "1", "all")).Ok);
        Assert.Equal((new CellPos(40, 0, 0), 3d), Ball(State.Selection!.ToWire()));
        Assert.Equal((new CellPos(40, 0, 0), new CellPos(43, 0, 0)), (State.Pos1, State.Pos2));
        Assert.True((await Run("pos1", "50,0,0")).Ok);
        Assert.Equal((new CellPos(50, 0, 0), 3d), Ball(State.Selection!.ToWire()));
    }

    [Fact]
    public void Only_ovals_and_columns_with_a_side_of_two_and_another_even_side_hold_no_cells()
    {
        // The rule against core's own count, for every size up to 6 a side.
        for (int x = 1; x <= 6; x++)
            for (int y = 1; y <= 6; y++)
                for (int z = 1; z <= 6; z++)
                    foreach (var shape in new[] { SelectionShape.Ellipsoid, SelectionShape.Cylinder })
                    {
                        var wire = new SelectionWire(shape, new CellBox(0, 0, 0, x, y, z), 1, []);
                        long cells = SelectionFactory.TryCreate(wire, out _)!.CellCount;
                        Assert.True(AreaShapes.HoldsNoCells(wire) == (cells == 0), $"{shape} {x}×{y}×{z}: {cells} cells");
                    }
        Assert.False(AreaShapes.HoldsNoCells(AreaShapes.SphereWire(new CellPos(0, 0, 0), 2.5)));
        Assert.False(AreaShapes.HoldsNoCells(AreaShapes.SphereWire(new CellPos(0, 0, 0), 0)));
    }

    [Fact]
    public async Task An_oval_or_column_that_would_hold_no_cells_is_a_box_for_now()
    {
        Assert.True((await Run("sel", "cylinder")).Ok);
        Assert.True((await Run("pos1", "0,0,0")).Ok);
        var r = await Run("pos2", "1,5,1");
        Assert.True(r.Ok, r.Text);
        Assert.Contains("That area is too small for its shape. Make it at least 3 cells across. The area is a box for now, not a cylinder.", r.Text);
        Assert.IsType<CuboidSelection>(State.Selection);
        Assert.True((await Run("pos2", "2,5,2")).Ok);
        Assert.Equal(SelectionShape.Cylinder, State.Selection!.Shape);
        // a held box that thin isn't turned into one either: the box stays
        await f.Select(0, 0, 0, 1, 1, 1);
        var convert = await Run("sel", "ellipsoid");
        Assert.Equal(RefusalCode.BadArguments, convert.Code);
        Assert.IsType<CuboidSelection>(State.Selection);
    }

    // ---- the outline ----

    [Fact]
    public async Task An_outline_is_drawn_point_by_point_undone_and_finished()
    {
        await f.Select(0, 0, 0, 3, 3, 3);
        Assert.True((await Run("sel", "outline")).Ok);
        Assert.Equal(SelectionShape.Cuboid, State.Selection!.Shape); // held until the first point
        var first = await Run("pos1", "0,0,0");
        Assert.True(first.Ok, first.Text);
        Assert.Null(State.Selection);
        Assert.Equal("0,0,0", Points(first));
        Assert.True(Open(first));
        Assert.Contains("Add 2 more points.", first.Text);
        Assert.Equal("0,0,0;8,0,0", Points(await Run("pos1", "8,0,0")));
        Assert.Equal("0,0,0", Points(await Run("polygon", "undo")));
        Assert.Equal("0,0,0;8,0,0", Points(await Run("polygon", "add", "8", "0", "0")));
        var early = await Run("polygon", "finish");
        Assert.Equal(RefusalCode.BadArguments, early.Code);
        Assert.Equal("An outline needs one more point.", early.Text);
        var third = await Run("pos1", "8,3,8");
        Assert.True(third.Ok, third.Text);
        Assert.Equal(SelectionShape.PolygonPrism, State.Selection!.Shape);
        Assert.Equal(new CellBox(0, 0, 0, 9, 4, 9), State.Selection.Bounds); // as tall as the points reach
        Assert.True(State.Selection.Contains(new CellPos(7, 2, 1)));
        Assert.False(State.Selection.Contains(new CellPos(1, 2, 7)));
        var done = await Run("pos2");
        Assert.True(done.Ok, done.Text);
        Assert.StartsWith("Outline finished.", done.Text);
        Assert.False(Open(done));
        Assert.Equal(SelectionShape.PolygonPrism, State.Selection!.Shape);
        // the next point starts a new outline
        Assert.Equal("5,5,5", Points(await Run("pos1", "5,5,5")));
        Assert.Null(State.Selection);
    }

    [Fact]
    public async Task Too_few_points_or_points_in_a_line_make_no_outline()
    {
        Assert.True((await Run("sel", "outline")).Ok);
        Assert.Equal(RefusalCode.NoSelection, (await Run("polygon", "finish")).Code);
        Assert.Equal(RefusalCode.NoSelection, (await Run("polygon", "undo")).Code);
        await Run("pos1", "0,0,0");
        await Run("pos1", "1,0,0");
        var line = await Run("pos1", "2,0,0");
        Assert.True(line.Ok, line.Text);
        Assert.Contains("The points are in a line.", line.Text);
        Assert.Null(State.Selection);
        Assert.Equal(RefusalCode.BadArguments, (await Run("polygon", "finish")).Code);
        Assert.Equal("That point is already there.", (await Run("pos1", "2,0,0")).Text);
        // a point on the first one finishes it
        await Run("pos1", "2,0,4");
        var closed = await Run("pos1", "0,0,0");
        Assert.StartsWith("Outline finished.", closed.Text);
        Assert.False(Open(closed));
        Assert.Equal(SelectionShape.PolygonPrism, State.Selection!.Shape);
    }

    [Fact]
    public async Task An_outline_made_taller_or_shorter_while_drawn_stays_open_and_a_move_finishes_it()
    {
        Assert.True((await Run("sel", "outline")).Ok);
        await Run("pos1", "0,0,0");
        await Run("pos1", "8,0,0");
        await Run("pos1", "8,0,8");
        Assert.Equal(1, State.Selection!.Bounds.SizeY);
        var taller = await Run("expand", "2", "up");
        Assert.True(taller.Ok, taller.Text);
        Assert.Equal(3, State.Selection!.Bounds.SizeY);
        // the points go back to the client with the answer, still being drawn
        Assert.Equal("0,0,0;8,0,0;8,0,8", Points(taller));
        Assert.True(Open(taller));
        Assert.Equal(State.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture), taller.Data!.Get(PolygonOperation.RevisionKey));
        // the next point keeps the height
        var fourth = await Run("pos1", "0,0,8");
        Assert.Equal("0,0,0;8,0,0;8,0,8;0,0,8", Points(fourth));
        Assert.Equal(new CellBox(0, 0, 0, 9, 3, 9), State.Selection!.Bounds);
        Assert.True((await Run("contract", "1", "up")).Ok);
        Assert.True((await Run("expand", "1", "down")).Ok);
        Assert.Equal("0,0,0;8,0,0;8,0,8", Points(await Run("polygon", "undo")));
        Assert.Equal(new CellBox(0, -1, 0, 9, 3, 9), State.Selection!.Bounds);
        // a move finishes it: the next point starts a new outline
        var moved = await Run("shift", "1", "east");
        Assert.True(moved.Ok, moved.Text);
        Assert.Equal("-", Points(moved));
        Assert.Null(OutlineDraft.Open(State));
        Assert.Equal("5,5,5", Points(await Run("pos1", "5,5,5")));
    }

    [Fact]
    public async Task Clearing_or_picking_another_shape_ends_the_outline_being_drawn()
    {
        Assert.True((await Run("sel", "outline")).Ok);
        await Run("pos1", "0,0,0");
        var cleared = await Run("sel", "clear");
        Assert.Equal("", Points(cleared));
        Assert.False(Open(cleared));
        Assert.Null(OutlineDraft.Open(State));
        await Run("pos1", "0,0,0");
        Assert.True((await Run("sel", "box", "keep")).Ok);
        Assert.Null(OutlineDraft.Open(State));
        Assert.Equal(AreaForm.Box, State.Area);
        // curve mode too
        Assert.True((await Run("sel", "outline")).Ok);
        await Run("pos1", "0,0,0");
        Assert.NotNull(OutlineDraft.Open(State));
        Assert.True((await Run("sel", "curve")).Ok);
        Assert.Null(OutlineDraft.Open(State));
        Assert.Equal(AreaForm.Curve, State.Area);
    }

    // ---- the client ----

    /// <summary>The game's session through the real pipeline; answers arrive on <see cref="Settle"/>.</summary>
    private sealed class AreaSession(ClipboardFixture f) : IShaperSession
    {
        private readonly List<(uint Id, string Op, Task<OperationOutcome> Task)> waiting = [];
        private uint next;
        public List<(string Op, ShaperArgs Args)> Sent { get; } = [];
        public bool Connected => true;
        public ShaperGrant Grant { get; } = new(true, false, "builder", ShaperTabs.All, 256 * 1024, 60, 10, false, true, true, true, true, false, 64, "Ready");
        public ShaperSelectionState Selection { get; private set; } = new(0, null, null, null, 0);
        public bool Temporary { get; set; }
        public CellPos? Aim => null;
        public bool LineInFront { get; set; }

        public uint Send(string op, ShaperArgs? args = null, RequestFlags flags = RequestFlags.None, SelectionWire? selection = null, long seed = 0)
        {
            uint id = ++next;
            args ??= new ShaperArgs();
            Sent.Add((op, args));
            waiting.Add((id, op, f.Pipe.Submit(new ShaperCaller(ClipboardFixture.Player, "builder"), new ShaperRequest(id, op, selection, args, flags, seed))));
            return id;
        }

        public async Task Settle()
        {
            while (waiting.Count > 0)
            {
                var (id, op, task) = waiting[0];
                waiting.RemoveAt(0);
                var o = await task;
                var snap = f.Pipe.StateOf(ClipboardFixture.Player).Snapshot();
                if (snap.Revision != Selection.Revision)
                {
                    Selection = snap;
                    SelectionChanged?.Invoke(snap);
                }
                if (o.Ok) Result?.Invoke(new ShaperResult(id, op, true, o.CellsChanged, o.JournalId, o.Text, o.Data ?? new ShaperArgs()));
                else Refusal?.Invoke(new ShaperRefusal(id, op, o.Code, o.Text));
            }
        }

        public void Hear(uint id, string op, OperationOutcome o) => Result?.Invoke(new ShaperResult(id, op, true, 0, 0, o.Text, o.Data ?? new ShaperArgs()));

        public void Cancel(uint id) { }
        public event Action<ShaperGrant>? GrantChanged { add { } remove { } }
        public event Action<ShaperSelectionState>? SelectionChanged;
        public event Action<ShaperProgress>? Progress { add { } remove { } }
        public event Action<ShaperResult>? Result;
        public event Action<ShaperRefusal>? Refusal;
        public event Action<ShaperPreview>? Preview { add { } remove { } }
    }

    private static ShaperToolClick At(int x, int y, int z, KeyMods mods = KeyMods.None) => new(new CellPos(x, y, z), false, mods, false);

    [Fact]
    public async Task A_typed_sel_reaches_the_client_and_corner_clicks_keep_the_shape()
    {
        var session = new AreaSession(f);
        using var feature = new AreaShapeClientFeature(session, () => true, _ => { }, _ => { });
        // typed in chat: the answer carries the shape to the client (ShaperServer forwards it)
        var typed = await f.Run("sel", "sphere");
        Assert.True(ClientCommand.IsForward(typed.Data, out var op, out _));
        Assert.Equal("sel", op);
        session.Hear(500, "sel", typed);
        Assert.Equal(AreaForm.Sphere, feature.View.Chosen);
        session.Send("pos1", new ShaperArgs().Set("pos", "1,1,1"));
        session.Send("pos2", new ShaperArgs().Set("pos", "1,4,1"));
        await session.Settle();
        Assert.Equal(AreaForm.Sphere, feature.View.Chosen);
        Assert.Equal((new CellPos(1, 1, 1), 3d), Ball(session.Selection.Selection!));
        // the panel's tile (sel shape=...) says it the same way
        session.Send("sel", new ShaperArgs().Set("shape", "cylinder").Set("keep", true));
        await session.Settle();
        Assert.Equal(AreaForm.Cylinder, feature.View.Chosen);
        Assert.Null(feature.ArmedTool);
    }

    [Fact]
    public async Task The_outline_tool_adds_undoes_and_finishes_points_and_Esc_puts_it_away()
    {
        var session = new AreaSession(f);
        var warned = new List<string>();
        using var feature = new AreaShapeClientFeature(session, () => true, _ => { }, warned.Add);
        session.Send("sel", new ShaperArgs().Set("shape", "polygon"));
        await session.Settle();
        Assert.Equal(AreaForm.Outline, feature.View.Chosen);
        var tool = Assert.IsType<OutlineTool>(feature.ArmedTool);
        Assert.Same(tool, feature.WandTool);
        Assert.True(tool.Secondary(At(0, 0, 0)));
        Assert.Equal("Left click to place the first point.", Assert.Single(warned));
        tool.Primary(At(0, 0, 0));
        tool.Primary(At(6, 0, 0));
        await session.Settle();
        Assert.Equal([new CellPos(0, 0, 0), new CellPos(6, 0, 0)], feature.View.Points);
        Assert.True(feature.View.Drawing);
        tool.Secondary(At(0, 0, 0));
        Assert.Equal("One more point makes an outline.", warned[^1]);
        tool.Primary(At(9, 9, 9, KeyMods.Shift)); // removes the last point
        await session.Settle();
        Assert.Equal([new CellPos(0, 0, 0)], feature.View.Points);
        tool.Primary(At(6, 0, 0));
        Assert.False(session.LineInFront); // no ground met: nothing is known of it
        tool.Primary(At(6, 2, 6) with { Ray = new AimRay(default, -System.Numerics.Vector3.UnitY, Solid: new(6, 1, 6), Outside: new(6, 2, 6)) });
        Assert.True(session.LineInFront);
        await session.Settle();
        Assert.Equal(SelectionShape.PolygonPrism, session.Selection.Selection!.Shape);
        tool.Secondary(At(0, 0, 0));
        await session.Settle();
        Assert.False(feature.View.Drawing);
        Assert.Empty(feature.View.Points);
        Assert.Equal(AreaForm.Outline, feature.View.Chosen);
        // the wheel makes the finished outline taller
        Assert.True(tool.TryWheel(2, KeyMods.Shift, false));
        await session.Settle();
        Assert.Equal(5, session.Selection.Selection!.Bounds.SizeY);
        Assert.True(tool.TryWheel(-1, KeyMods.Shift, false));
        await session.Settle();
        Assert.Equal(4, session.Selection.Selection!.Bounds.SizeY);
        // Esc: back to box corners, the outline stays
        feature.Disarm();
        await session.Settle();
        Assert.Equal(AreaForm.Box, feature.View.Chosen);
        Assert.Null(feature.ArmedTool);
        Assert.Equal(SelectionShape.PolygonPrism, session.Selection.Selection!.Shape);
        Assert.Equal(AreaForm.Box, State.Area);
    }

    [Fact]
    public async Task Clearing_the_area_takes_the_outline_points_off_the_client()
    {
        var session = new AreaSession(f);
        using var feature = new AreaShapeClientFeature(session, () => true, _ => { }, _ => { });
        session.Send("sel", new ShaperArgs().Set("shape", "outline"));
        session.Send("pos1", new ShaperArgs().Set("pos", "0,0,0"));
        await session.Settle();
        Assert.True(feature.View.Drawing);
        session.Send("sel", new ShaperArgs().Set(ShaperArgs.PositionalKey(0), "clear"));
        await session.Settle();
        Assert.False(feature.View.Drawing);
        Assert.Empty(feature.View.Points);
    }

    [Fact]
    public async Task The_client_drops_an_outline_another_change_finished_and_keeps_one_made_taller()
    {
        var session = new AreaSession(f);
        using var feature = new AreaShapeClientFeature(session, () => true, _ => { }, _ => { });
        session.Send("sel", new ShaperArgs().Set("shape", "outline"));
        foreach (var p in new[] { "0,0,0", "8,0,0", "8,0,8" }) session.Send("polygon", new ShaperArgs().Set("pos", p));
        await session.Settle();
        Assert.True(feature.View.Drawing);
        Assert.Equal(3, feature.View.Points.Length);
        // made taller (the card's Grow up, a typed //expand): still drawing, the points stay
        session.Send("expand", new ShaperArgs().Set("cells", 2).Set("face", "up"));
        await session.Settle();
        Assert.True(feature.View.Drawing);
        Assert.Equal(3, feature.View.Points.Length);
        Assert.Equal(session.Selection.Revision, feature.View.Revision);
        // moved: the server finished it, so the ghost and the card let the points go
        session.Send("shift", new ShaperArgs().Set("cells", 1).Set("face", "east"));
        await session.Settle();
        Assert.False(feature.View.Drawing);
        Assert.Empty(feature.View.Points);
        Assert.Equal(AreaForm.Outline, feature.View.Chosen);
        // an answer that arrives after a later one changes nothing
        CellPos[] two = [new(0, 0, 0), new(4, 0, 0)], three = [new(0, 0, 0), new(4, 0, 0), new(4, 0, 4)];
        session.Hear(900, "polygon", OperationOutcome.Done("", data: PolygonOperation.Data(three, true, session.Selection.Revision + 2)));
        session.Hear(901, "polygon", OperationOutcome.Done("", data: PolygonOperation.Data(two, true, session.Selection.Revision + 1)));
        Assert.Equal(three, feature.View.Points);
    }

    // ---- the card's guide ----

    private static GuideStep[] Numbered(IReadOnlyList<GuideStep> steps) => [.. steps.Where(s => s.Number > 0)];

    private static ShaperSelectionState Sel(CellPos? pos1, CellPos? pos2, SelectionWire? wire = null) => new(1, wire, pos1, pos2, 0);

    [Fact]
    public void The_guide_shows_the_next_step_for_each_shape()
    {
        var none = Sel(null, null);
        Assert.Equal("The area shows in Shaper mode, and outside it while you hold the Shaper Wand.", AreaGuide.Steps(AreaForm.Box, none, AreaView.Default, .5)[0].Text);
        var box = Numbered(AreaGuide.Steps(AreaForm.Box, none, AreaView.Default, .5));
        Assert.Equal([GuideState.Now, GuideState.Later], box.Select(s => s.State));
        Assert.Equal("Left click one corner.", box[0].Text);
        var cylinder = AreaGuide.Steps(AreaForm.Cylinder, Sel(new(0, 0, 0), null), AreaView.Default, .5);
        var one = Numbered(cylinder);
        Assert.Equal([GuideState.Done, GuideState.Now], one.Select(s => s.State));
        Assert.Equal("Right click the opposite corner.", one[1].Text);
        Assert.Equal(0, cylinder[^1].Number); // the cylinder's note
        var wire = AreaShapes.SphereWire(new CellPos(0, 0, 0), 5);
        var sphere = Numbered(AreaGuide.Steps(AreaForm.Sphere, Sel(new(0, 0, 0), new(5, 0, 0), wire), AreaView.Default, .5));
        Assert.Equal([GuideState.Done, GuideState.Done], sphere.Take(2).Select(s => s.State));
        Assert.Equal("Edge set: radius 2.5 m.", sphere[1].Text);
        var drawing = Numbered(AreaGuide.Steps(AreaForm.Outline, none, new AreaView(AreaForm.Outline, [new(0, 0, 0), new(1, 0, 0)], true), .5));
        Assert.Equal("Left click the next corner (2 points so far).", drawing[0].Text);
        Assert.Equal([GuideState.Now, GuideState.Later], drawing.Take(2).Select(s => s.State));
        var finished = Numbered(AreaGuide.Steps(AreaForm.Outline, Sel(null, null, new SelectionWire(SelectionShape.PolygonPrism, new CellBox(0, 0, 0, 3, 1, 3), 1, [(0, 0), (2, 0), (2, 2)])),
            new AreaView(AreaForm.Outline, [], false), .5));
        Assert.Equal([GuideState.Done, GuideState.Done], finished.Take(2).Select(s => s.State));
        Assert.Empty(AreaGuide.Steps(AreaForm.Curve, none, AreaView.Default, .5));
        Assert.Equal("Left click: the centre. Right click: the edge.", AreaGuide.Short(AreaForm.Sphere));
        Assert.Equal(("Centre", "Edge"), AreaGuide.Corners(AreaForm.Sphere));
        Assert.Equal(AreaForm.Outline, AreaGuide.OfTile("polygon"));
        Assert.Equal(AreaForm.Box, AreaGuide.OfTile("cuboid"));
        Assert.Equal(AreaForm.Sphere, AreaGuide.ShapeOf(wire));
    }

    [Fact]
    public void The_hint_rows_name_a_sphere_s_clicks()
    {
        var row = Hands.Row(Sel(null, null), true, null, null, EscapeStep.None, area: AreaForm.Sphere);
        Assert.Equal(["Centre", "Edge"], row.Hints.Take(2).Select(h => h.Label));
        var wand = Tools.WandInput.Hints(Sel(null, null), "T", AreaForm.Sphere);
        Assert.Equal(["Centre", "Edge"], wand.Hints.Take(2).Select(h => h.Label));
        // both can be set again once the ball is marked; what it is and its size are the strip's
        var held = Hands.Row(Sel(null, null, AreaShapes.SphereWire(new CellPos(0, 0, 0), 2)), true, null, null, EscapeStep.None, area: AreaForm.Sphere);
        Assert.Contains(held.Hints, h => h.Input == ShaperHintInput.BothClicks && h.Label == "Centre and edge");
        Assert.Null(held.Status);
    }

    // ---- the ghost ----

    // 512 m is the farthest a click goes on with an area (FarShapesTests has the server's side of it).
    [Fact]
    public void The_ghost_joins_a_corner_only_as_far_as_the_server_does()
    {
        var corner = new CellPos(100, 10, 100);
        foreach (var held in new[] { Sel(corner, null), Sel(null, corner) })
        {
            Assert.True(AimRules.OneCorner(held, new CellPos(100, 10, 100 + 1024), 0.5));
            Assert.False(AimRules.OneCorner(held, new CellPos(100, 10, 100 + 1025), 0.5));
            Assert.False(AimRules.OneCorner(held, new CellPos(100 - 1024, 11, 100), 0.5));
            Assert.True(AimRules.OneCorner(held, new CellPos(100 - 1024, 11, 100), 0.25)); // it is metres, not cells
            Assert.True(AimRules.OneCorner(held, null, 0.5));
        }
        Assert.False(AimRules.OneCorner(Sel(corner, corner), corner, 0.5));
        Assert.False(AimRules.OneCorner(Sel(null, null), corner, 0.5));
        var target = new ShaperTarget(new CellPos(3000, 10, 100), false, null);
        Assert.Equal(AimMarker.AimDot, AimRules.Marker(AimToolKind.Corners, target, AimRules.OneCorner(Sel(corner, null), target.Cell, 0.5), false, false));
    }

    [Fact]
    public async Task A_far_outline_point_says_that_it_starts_a_new_one_though_other_points_go_without_a_word()
    {
        var session = new AreaSession(f);
        List<string> info = [], warned = [];
        using var feature = new AreaShapeClientFeature(session, () => true, info.Add, warned.Add);
        session.Send("sel", new ShaperArgs().Set("shape", "polygon"));
        await session.Settle();
        info.Clear();
        feature.Tool.Primary(At(0, 0, 0));
        feature.Tool.Primary(At(6, 0, 0));
        await session.Settle();
        Assert.Empty(info);
        feature.Tool.Primary(At(2000, 0, 0));
        await session.Settle();
        Assert.Equal("New outline: the last point was too far away. Add 2 more points.", Assert.Single(info));
        Assert.Empty(warned);
        Assert.Equal([new CellPos(2000, 0, 0)], feature.View.Points);
        Assert.True(feature.View.Drawing);
    }

    [Fact]
    public void The_ghost_takes_the_chosen_shape()
    {
        var aim = new CellPos(3, 4, 0);
        Assert.Null(AreaGhost.Of(AreaForm.Sphere, null, null, aim));
        var sphere = AreaGhost.Of(AreaForm.Sphere, new CellPos(0, 0, 0), null, aim)!.Value;
        Assert.Equal((GhostShape.Sphere, new CellPos(0, 0, 0), 5d), (sphere.Shape, sphere.Centre, sphere.Radius));
        Assert.Equal(new CellBox(-5, -5, -5, 11, 11, 11), sphere.Box);
        // only the edge set: the sphere is around the aim
        var around = AreaGhost.Of(AreaForm.Sphere, null, new CellPos(0, 0, 0), aim)!.Value;
        Assert.Equal(aim, around.Centre);
        Assert.Equal(GhostShape.Cylinder, AreaGhost.Of(AreaForm.Cylinder, new CellPos(0, 0, 0), null, aim)!.Value.Shape);
        Assert.Equal(GhostShape.Ellipsoid, AreaGhost.Of(AreaForm.Ellipsoid, null, new CellPos(0, 0, 0), aim)!.Value.Shape);
        var box = AreaGhost.Of(AreaForm.Box, new CellPos(0, 0, 0), null, aim)!.Value;
        Assert.Equal((GhostShape.Box, new CellBox(0, 0, 0, 4, 5, 1)), (box.Shape, box.Box));
        Assert.Equal(new CellBox(0, 0, 0, 7, 5, 3), AreaGhost.OutlineBounds([new(0, 0, 0), new(6, 0, 2)], aim));
        Assert.False(AreaGhost.OutlineCloses(1));
        Assert.True(AreaGhost.OutlineCloses(2));
        var tool = new OutlineTool(new AreaSession(f), () => AreaView.Default);
        Assert.Equal(AimToolKind.Outline, AimRules.KindOf(tool));
    }
}
