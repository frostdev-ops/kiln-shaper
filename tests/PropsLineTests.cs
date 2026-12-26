using System.Numerics;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Panel;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using Xunit;
using CoreCurve = KilnShaper.Core.Selections.Curve;
using CoreCurvePoint = KilnShaper.Core.Selections.CurvePoint;
using CoreCurveSection = KilnShaper.Core.Selections.CurveSection;
using LinePlace = KilnShaper.Core.Selections.LinePlace;
using SCellPos = KilnShaper.Core.CellPos;

namespace KilnShaper.Tests;

/// <summary>Props along a marked Curve or Outline: what the server places for a row, and what the client aims at, shows and
/// asks for.</summary>
public sealed class PropsLineTests
{
    public PropsLineTests() => CoreSelection.Register();

    private static InvisiblePiece Wall => InvisiblePieces.Of(4, 3)!;

    private static PropsFixture Fixture()
    {
        var f = new PropsFixture();
        f.Props.Catalogue = new([PropsCatalogueTests.Chair, Wall.Template], () => []);
        return f;
    }

    /// <summary>A square outline <paramref name="side"/> cells long, at cell height 4: its line runs from 0.25 m, at 2.25 m.</summary>
    private static ISelection Square(int side = 16)
    {
        var wire = new SelectionWire(SelectionShape.PolygonPrism, new CellBox(0, 4, 0, side + 1, 1, side + 1), 1, [(0, 0), (side, 0), (side, side), (0, side)]);
        return SelectionFactory.TryCreate(wire, out var why) ?? throw new InvalidOperationException(why);
    }

    // an S bend, its ends 12 m apart
    private static ISelection Bend() => CoreSelection.FromCurve(CoreCurve.Create(
        [new CoreCurvePoint(new SCellPos(0, 4, 0)), new CoreCurvePoint(new SCellPos(8, 4, 8)), new CoreCurvePoint(new SCellPos(16, 4, -8)), new CoreCurvePoint(new SCellPos(24, 4, 0))],
        CoreCurveSection.Flat, width: 2, height: 1));

    // a smooth climb: 10 m up over 8 m
    private static ISelection Steep() => CoreSelection.FromCurve(CoreCurve.Create(
        [new CoreCurvePoint(new SCellPos(0, 4, 0)), new CoreCurvePoint(new SCellPos(6, 10, 3)), new CoreCurvePoint(new SCellPos(16, 24, 0))],
        CoreCurveSection.Flat, width: 2, height: 1));

    private static ShaperArgs Row(string template) => new ShaperArgs().Set("line", true).Set("template", template);
    private static ShaperArgs Walls() => Row(Wall.Name);

    private static OperationContext Marked(PropsFixture f, ShaperArgs args, ISelection? area, RequestFlags flags = RequestFlags.None)
    {
        var context = f.Context("prop-place", args, flags);
        context.State.SetSelection(area);
        return context;
    }

    private static async Task<OperationOutcome> Run(IShaperOperation op, OperationContext context)
    {
        op.Footprint(context, out var refusal);
        return refusal ?? await op.RunAsync(context);
    }

    private static Vector3 LongSide(Quaternion turn) => Vector3.Transform(Vector3.UnitX, turn);

    // ---------------------------------------------------------------- the server

    [Fact]
    public async Task A_whole_line_of_walls_stands_along_every_side_of_an_outline_in_one_undo_step()
    {
        var f = Fixture();
        var result = await Run(new PlacePropOperation(f.Props), Marked(f, Walls(), Square()));
        Assert.True(result.Ok, result.Text);
        Assert.Equal(1, f.World.Groups);
        // 8 m sides, the corners closed: three 4 m walls a side
        Assert.Equal(12, f.Props.Placements.Count);
        Assert.All(f.Props.PlacedTemplates, id => Assert.Equal(Wall.Id, id));
        foreach (var (at, _, turn) in f.Props.Placements)
        {
            bool alongX = Math.Abs(at.Z - .25) < .001 || Math.Abs(at.Z - 8.25) < .001, alongZ = Math.Abs(at.X - .25) < .001 || Math.Abs(at.X - 8.25) < .001;
            Assert.True(alongX || alongZ, $"{at} is off the line");
            Assert.True(Math.Abs(Vector3.Dot(LongSide(turn), alongX ? Vector3.UnitX : Vector3.UnitZ)) > .999f, $"{at} isn't turned along its side");
            Assert.Equal(4, at.Y, 3); // 3 m high on the top face of the line's cells, the ground that was clicked
        }
    }

    /// <summary>The line's cells are 2 to 2.5 m high. Clicked as the ground itself, the ground is their top face, and clicked in front of it
    /// their bottom one. A dry wall stands on it, one that holds water half a metre in it, and a floor's top is level with it.</summary>
    [Theory]
    [InlineData(false, false, false, 1.0, 5.0)]
    [InlineData(false, false, true, 0.0, 3.5)]
    [InlineData(false, true, false, 0.0, 3.5)]
    [InlineData(false, true, true, 0.0, 3.0)]
    [InlineData(true, false, false, 0.0, 2.25)]
    [InlineData(true, true, false, 0.0, 2.25)]
    [InlineData(true, false, true, 0.0, 1.75)]
    public async Task A_row_stands_on_the_ground_that_was_clicked(bool floor, bool water, bool front, double lift, double height)
    {
        var f = Fixture();
        var piece = InvisiblePieces.Of(4, 3, water)!;
        f.Props.Catalogue = new([piece.Template], () => []);
        var args = Row(piece.Name).Set("lift", lift);
        if (floor) args.Set("pitch", 90);
        if (front) args.Set("front", true);
        var result = await Run(new PlacePropOperation(f.Props), Marked(f, args, Square()));
        Assert.True(result.Ok, result.Text);
        Assert.All(f.Props.Placements, p => Assert.Equal(height, p.Position.Y, 3));
        if (floor) Assert.All(f.Props.Placements, p => Assert.Equal(1, Math.Abs(Vector3.Transform(Vector3.UnitZ, p.Rotation).Y), 3));
    }

    [Fact]
    public async Task A_curve_is_followed_along_its_bend_or_straight_from_point_to_point()
    {
        var area = Bend();
        var small = InvisiblePieces.Of(1, 1)!; // short ones follow the bend closely
        async Task<List<(WorldPosition Position, uint Item, Quaternion Rotation)>> Placed(bool straight)
        {
            var f = Fixture();
            f.Props.Catalogue = new([small.Template], () => []);
            var args = Row(small.Name);
            if (straight) args.Set("straight", true);
            var result = await Run(new PlacePropOperation(f.Props), Marked(f, args, area));
            Assert.True(result.Ok, result.Text);
            Assert.Equal(1, f.World.Groups);
            return f.Props.Placements;
        }
        // the player's points in metres
        Vector2[] points = [new(.25f, .25f), new(4.25f, 4.25f), new(8.25f, -3.75f), new(12.25f, .25f)];
        float OffStraight(WorldPosition p) => Enumerable.Range(0, points.Length - 1).Min(i =>
        {
            Vector2 a = points[i], b = points[i + 1], at = new((float)p.X, (float)p.Z);
            float t = Math.Clamp(Vector2.Dot(at - a, b - a) / (b - a).LengthSquared(), 0, 1);
            return Vector2.Distance(at, a + (b - a) * t);
        });
        Assert.All(await Placed(straight: true), p => Assert.True(OffStraight(p.Position) < .02f, $"{p.Position} is off the straight line"));
        Assert.Contains(await Placed(straight: false), p => OffStraight(p.Position) > .3f);
    }

    [Theory]
    [InlineData(false, 2.5)]
    [InlineData(true, 2)]
    public async Task Other_props_stand_on_the_ground_that_was_clicked_and_never_in_each_other(bool front, double height)
    {
        var f = Fixture();
        var args = Row("Prop_Chair").Set("box", "-0.5,0,-0.5,0.5,1,0.5").Set("front", front);
        var result = await Run(new PlacePropOperation(f.Props), Marked(f, args, Square()));
        Assert.True(result.Ok, result.Text);
        var at = f.Props.Placements.Select(p => p.Position).ToArray();
        Assert.True(at.Length >= 28, $"only {at.Length}");
        Assert.All(at, p => Assert.Equal(height, p.Y, 3));
        for (int i = 0; i < at.Length; i++)
            for (int j = 0; j < i; j++)
                Assert.True(Math.Max(Math.Abs(at[i].X - at[j].X), Math.Abs(at[i].Z - at[j].Z)) > .999, $"{at[i]} stands in {at[j]}");
    }

    [Fact]
    public void Without_a_line_or_a_size_nothing_is_placed_and_the_words_say_why()
    {
        var f = Fixture();
        void Refused(ShaperArgs args, ISelection? area, string key)
        {
            new PlacePropOperation(f.Props).Footprint(Marked(f, args, area), out var refusal);
            Assert.Equal(ShaperLocale.Get(key), refusal?.Text);
        }
        Refused(Walls(), null, "props.line.none");
        Refused(Walls(), new CuboidSelection(new(0, 0, 0, 8, 8, 8)), "props.line.none");
        Refused(Row("Prop_Chair"), Square(), "props.line.size"); // a prop, and no box sent
        Refused(Row("Prop_Chair").Set("box", "0,0,0,1,x,1"), Square(), "props.line.size");
        Refused(Row("Prop_Chair").Set("box", "0,0,0,900,1,1"), Square(), "props.line.size");
        // two points 0.5 m apart, and a thing 2 m wide
        var stub = CoreSelection.FromCurve(CoreCurve.Create([new CoreCurvePoint(new SCellPos(0, 4, 0)), new CoreCurvePoint(new SCellPos(1, 4, 0))],
            CoreCurveSection.Flat, width: 2, height: 1));
        Refused(Row("Prop_Chair").Set("box", "-1,0,-1,1,1,1"), stub, "props.line.short");
        Refused(Walls().Set("lift", 1000), Square(), "props.refusals.bad_position");
        Assert.Empty(f.Props.Placements);
        Assert.Equal(0, f.World.Groups);
    }

    [Theory]
    [InlineData(1200, RefusalCode.TooLarge)] // over the player's objects per edit
    [InlineData(12000, RefusalCode.BadArguments)] // over what a row is worked out for at all
    public void A_row_over_a_limit_is_refused_before_anything_is_placed(int side, RefusalCode code)
    {
        var f = Fixture();
        var small = InvisiblePieces.Of(1, 1)!;
        f.Props.Catalogue = new([small.Template], () => []);
        new PlacePropOperation(f.Props).Footprint(Marked(f, Row(small.Name), Square(side)), out var refusal);
        Assert.Equal(code, refusal?.Code);
        if (code == RefusalCode.BadArguments) Assert.Equal(ShaperLocale.Get("props.line.long"), refusal!.Text);
        Assert.Equal(0, f.World.Groups);
    }

    [Fact]
    public void Every_place_of_a_row_is_checked_like_a_single_one()
    {
        var f = Fixture();
        f.Props.ZoneAt = at => at.X > 8; // one side of the square
        new PlacePropOperation(f.Props).Footprint(Marked(f, Walls(), Square()), out var refusal);
        Assert.Equal(RefusalCode.WorldRefused, refusal?.Code);
    }

    [Fact]
    public void A_row_is_held_against_bases_and_zones_round_each_place_not_the_box_round_them_all()
    {
        var f = Fixture();
        var footprint = new PlacePropOperation(f.Props).Footprint(Marked(f, Walls(), Square(64)), out var refusal);
        Assert.Null(refusal);
        var scope = Assert.IsType<PlacedCells>(footprint.Scope!.Selection);
        Assert.True(scope.Meets(new CellBox(0, 4, 0, 4, 4, 4)));
        Assert.False(scope.Meets(new CellBox(24, 4, 24, 16, 4, 16))); // the yard inside
    }

    [Fact]
    public async Task A_previewed_row_is_made_as_shown_and_refused_once_the_line_is_another_one()
    {
        var f = Fixture();
        var op = new PlacePropOperation(f.Props);
        var area = Square();
        var context = Marked(f, Walls(), area, RequestFlags.Preview);
        var preview = await Run(op, context);
        Assert.True(preview.Ok, preview.Text);
        Assert.Equal(12, preview.Data!.GetInt("count"));
        Assert.Equal("point", preview.Data.GetString("preview"));
        Assert.StartsWith("12 × ", preview.Data.GetString("name"));
        Assert.Empty(f.Props.Placements);

        OperationContext Apply() => new(context.Caller, context.Request with
        {
            Flags = RequestFlags.None, Args = Walls().Set("preview.token", preview.Data.GetString("preview.token")),
        }, context.State, f.World, context.Grant, null, null, null, default) { Edit = context.Edit };

        context.State.SetSelection(Square(32));
        op.Footprint(Apply(), out var refusal);
        Assert.Equal(ShaperLocale.Get("props.refusals.preview_expired"), refusal?.Text);

        context.State.SetSelection(area);
        var made = await Run(op, Apply());
        Assert.True(made.Ok, made.Text);
        Assert.Equal(12, f.Props.Placements.Count);
        Assert.Equal(1, f.World.Groups);
    }

    [Fact]
    public async Task A_long_row_goes_down_over_several_ticks_and_is_one_undo_step()
    {
        var f = Fixture();
        var small = InvisiblePieces.Of(1, 1)!;
        f.Props.Catalogue = new([small.Template], () => []);
        int ticks = 0;
        var perTick = new Dictionary<int, int>();
        f.Props.Changing = () => perTick[ticks] = perTick.GetValueOrDefault(ticks) + 1;
        var plain = Marked(f, Row(small.Name), Square(120)); // 60 m sides
        var context = new OperationContext(plain.Caller, plain.Request, plain.State, f.World, plain.Grant, null, null, null, default, null,
            async () => { ticks++; await Task.Yield(); }) { Edit = plain.Edit };
        var result = await Run(new PlacePropOperation(f.Props), context);
        Assert.True(result.Ok, result.Text);
        Assert.Equal(244, f.Props.Placements.Count);
        Assert.Equal(3, ticks);
        Assert.All(perTick, t => Assert.True(t.Value <= 64, $"{t.Value} in tick {t.Key}"));
        Assert.Equal(1, f.World.Groups);
    }

    private static OperationContext Ticking(OperationContext plain, IShaperWorld world, Action tick, CancellationToken cancel = default) =>
        new(plain.Caller, plain.Request, plain.State, world, plain.Grant, null, null, null, cancel, null, async () => { tick(); await Task.Yield(); }) { Edit = plain.Edit };

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // something kept a part of it: it says so, and Undo has the rest
    public async Task A_row_that_fails_halfway_is_put_back(bool completes)
    {
        var f = Fixture();
        f.World.UndoEntryCompletes = completes;
        int placed = 0;
        f.Props.Changing = () => f.Props.RefusePlace = ++placed == 3;
        var result = await Run(new PlacePropOperation(f.Props), Marked(f, Walls(), Square()));
        Assert.False(result.Ok);
        Assert.Equal(3, f.Props.Placements.Count);
        Assert.Equal([42], f.World.UndoneEntries);
        Assert.Equal(ShaperLocale.Get("props.failed.place") + " " + ShaperLocale.Get(completes ? "ops.kernel.put_back" : "ops.kernel.changes_remain"), result.Text);
        Assert.Equal(completes ? 0 : 42, result.JournalId);
    }

    [Fact]
    public async Task A_row_that_is_stopped_halfway_is_put_back_by_the_stop_itself()
    {
        var f = Fixture();
        var small = InvisiblePieces.Of(1, 1)!;
        f.Props.Catalogue = new([small.Template], () => []);
        using var stop = new CancellationTokenSource();
        int ticks = 0;
        var context = Ticking(Marked(f, Row(small.Name), Square(120)), f.World, () =>
        {
            if (++ticks != 2) return;
            Assert.NotEmpty(f.Props.Placements);
            stop.Cancel();
            Assert.Equal([42], f.World.UndoneEntries); // not a tick later: a player who left has no history by then
        }, stop.Token);
        var result = await Run(new PlacePropOperation(f.Props), context);
        Assert.False(result.Ok);
        Assert.Equal(128, f.Props.Placements.Count); // two ticks' worth, none after the stop
        Assert.Equal([42], f.World.UndoneEntries);
        Assert.Equal(ShaperLocale.Get("ops.kernel.canceled") + " " + ShaperLocale.Get("ops.kernel.put_back"), result.Text);
    }

    [Fact]
    public async Task A_row_of_loot_chests_goes_down_over_several_ticks_too()
    {
        var f = Fixture();
        var chest = PropsCatalogueTests.Chair with { Name = "LootChest_Test" };
        f.Props.Catalogue = new([chest], () => []);
        int ticks = 0;
        var perTick = new Dictionary<int, int>();
        f.Props.Changing = () => perTick[ticks] = perTick.GetValueOrDefault(ticks) + 1;
        var context = Ticking(Marked(f, Row(chest.Name).Set("box", "-0.5,0,-0.5,0.5,1,0.5"), Square(120)), f.World, () => ticks++);
        var result = await Run(new PlacePropOperation(f.Props), context);
        Assert.True(result.Ok, result.Text);
        Assert.InRange(f.Props.Placements.Count, 200, 244);
        Assert.Equal(f.Props.Placements.Count, f.Props.GuardedChests.Count);
        Assert.All(perTick, t => Assert.True(t.Value <= 64, $"{t.Value} in tick {t.Key}"));
        Assert.Equal(1, f.World.Groups);
    }

    [Fact]
    public async Task The_places_worked_out_before_the_checks_are_those_of_the_line_marked_then()
    {
        var f = Fixture();
        var op = new PlacePropOperation(f.Props);
        var context = Marked(f, Walls(), Square());
        await op.WarmUp(context)!;
        context.State.SetSelection(Square(32)); // the player marked something else while they were worked out
        var result = await Run(op, context);
        Assert.True(result.Ok, result.Text);
        Assert.Equal(20, f.Props.Placements.Count);
        Assert.Contains(f.Props.Placements, p => p.Position.X > 16);
    }

    /// <summary>Real sizes, any turn, on lines a player might click: from one piece to the next there is no way through, and on a steep line
    /// more walls stand on the first so that none ends below the line.</summary>
    [Fact]
    public void Walls_and_floors_leave_no_gap_whatever_their_size_and_turn()
    {
        var random = new Random(11);
        int stacked = 0, tried = 0;
        for (int run = 0; run < 1500; run++)
        {
            int spread = 6 + random.Next(3) * 20, climb = 1 + random.Next(3) * 8;
            var cells = Enumerable.Range(0, random.Next(2, 8)).Select(_ => new CoreCurvePoint(new SCellPos(random.Next(-spread, spread), random.Next(climb), random.Next(-spread, spread)))).ToArray();
            if (cells.Distinct().Count() < 2) continue;
            var area = CoreSelection.FromCurve(CoreCurve.Create(cells, CoreCurveSection.Flat, width: 2, height: 1, closed: random.Next(2) == 0));
            bool floor = random.Next(4) == 0, straight = random.Next(2) == 0;
            int one = InvisiblePieces.Sides[random.Next(8)], other = InvisiblePieces.Sides[random.Next(8)], quarter = other > one ? 1 : 0;
            double yaw = random.Next(24) * 15;
            var line = LineAlong.Of(area.ToWire(), .5, default, straight)!;
            var thing = LineAlong.Piece(InvisiblePieces.Of(one, other)!, yaw, false, floor, quarter, .5);
            if (LineAlong.Places(line, thing) is not { Length: > 0 } places) continue;
            tried++;
            string what = $"{(floor ? "floor" : "wall")} {one} x {other}, turned {yaw}, {(straight ? "straight" : "bent")}{(line.Closed ? ", closed" : "")}: {string.Join(" ", cells.Select(c => c.Cell))}";
            double tall = 2 * thing.HalfHeight;
            // those that stand on each other are one
            var stacks = new List<(LinePlace Foot, double Top)>();
            foreach (var p in places)
            {
                if (!floor && stacks.Count > 0 && stacks[^1].Foot is var foot && (foot.X, foot.Z, foot.Yaw) == (p.X, p.Z, p.Yaw) && Math.Abs(p.Low - stacks[^1].Top) < 1e-6)
                    (stacks[^1], stacked) = ((foot, p.Low + tall), stacked + 1);
                else stacks.Add((p, p.Low + tall));
            }
            if (!floor) Assert.All(stacks, s => Assert.True(s.Top >= s.Foot.High + .2499, $"ends below the line: {what}"));
            for (int i = 0; i + (line.Closed && stacks.Count > 1 ? 0 : 1) < stacks.Count; i++)
            {
                var (a, b) = (stacks[i], stacks[(i + 1) % stacks.Count]);
                Assert.True(Room(a.Foot, b.Foot, thing, quarter, one, floor ? other : InvisiblePieces.Thickness) <= .001, $"a gap after {i} of {stacks.Count}: {what}");
                if (!floor) Assert.True(a.Top > b.Foot.Low && b.Top > a.Foot.Low, $"one begins above the next after {i} of {stacks.Count}: {what}");
            }
        }
        Assert.True(tried > 1000 && stacked > 100, $"{tried} lines, {stacked} stacked");
    }

    // The room between two pieces, seen from above, along the axis where it is widest; below zero they are in each other.
    private static double Room(in LinePlace a, in LinePlace b, RowThing thing, int quarter, double width, double depth)
    {
        // a piece's own X is its long side: with a quarter turn the width is the short one, its Y
        Vector2 Side(in LinePlace p)
        {
            var side = Vector3.Transform(quarter == 0 ? Vector3.UnitX : Vector3.UnitY, LineAlong.Stand(p, thing, .5, 0).Turn);
            return Vector2.Normalize(new(side.X, side.Z));
        }
        Vector2 u = Side(a), v = Side(b), between = new((float)(b.X - a.X), (float)(b.Z - a.Z));
        double most = double.NegativeInfinity;
        foreach (var axis in new[] { u, new(-u.Y, u.X), v, new(-v.Y, v.X) })
        {
            double Shadow(Vector2 side) => width / 2 * Math.Abs(Vector2.Dot(side, axis)) + depth / 2 * Math.Abs(side.X * axis.Y - side.Y * axis.X);
            most = Math.Max(most, Math.Abs(Vector2.Dot(between, axis)) - Shadow(u) - Shadow(v));
        }
        return most;
    }

    // ---------------------------------------------------------------- the client

    private static (PropsClientTests.Session Session, PropsClientModel Model) Client(ISelection? area)
    {
        var session = new PropsClientTests.Session { Selection = new(1, area?.ToWire(), null, null, 1) };
        var model = new PropsClientModel(session, action => action());
        model.Bounds = name => name == "Prop_Chair" ? new PropModelBox(new(-.5f, 0, -.5f), new(.5f, 1, .5f), 1) : null;
        return (session, model);
    }

    /// <summary>What the tool asks for on the line is what the server's row does: one place at a time lands where the whole row puts
    /// one, and the row's request places what the client draws.</summary>
    [Theory]
    [InlineData("wall", 0, false, false)]
    [InlineData("wall", 30, true, false)]
    [InlineData("wall", 0, true, true)]
    [InlineData("tall wall", 90, false, true)]
    [InlineData("floor", 0, false, false)]
    [InlineData("floor", 45, true, false)]
    [InlineData("chair", 0, false, false)]
    [InlineData("chair", 45, true, true)]
    public async Task The_client_draws_one_places_and_asks_for_exactly_what_the_server_places(string what, double yaw, bool front, bool steep)
    {
        var area = steep ? Steep() : Bend();
        var (session, model) = Client(area);
        session.LineInFront = front;
        using var lease = model;
        if (what == "chair") model.Tool = new(Template: PropsCatalogueTests.Chair, Snap: PropSnap.Line, WholeLine: true, Yaw: yaw, Height: .5);
        else
        {
            model.ChoosePiece(what == "floor" ? InvisiblePieces.FloorTile : InvisiblePieces.WallTile);
            // the taller one is turned a quarter first
            model.Edit(t => t with { Snap = PropSnap.Line, WholeLine = true, Yaw = yaw, Height = .5, Wall = what == "wall" ? new(4, 3) : new(2, 6), Floor = new(4, 3),
                HoldsWater = front });
        }
        var tool = model.Tool;
        var row = model.Row(tool, null);
        Assert.Equal(RowProblem.None, row.Problem);
        Assert.Same(row, model.Row(tool, null)); // asked for every frame: worked out once

        var f = Fixture();
        f.Props.Catalogue = new([PropsCatalogueTests.Chair, tool.Actual!], () => []);
        var args = new ShaperArgs();
        foreach (var (key, value) in model.RowAsk(tool)!.Args) args.Set(key, value);
        var result = await Run(new PlacePropOperation(f.Props), Marked(f, args, area));
        Assert.True(result.Ok, result.Text);
        Assert.Equal(row.Places.Length, f.Props.Placements.Count);

        for (int i = 0; i < row.Places.Length; i++)
        {
            var (turned, at) = model.StandAt(row, i, tool, null)!.Value;
            var server = f.Props.Placements[i];
            AssertNear(server.Position, at);
            // the single request the client would send for this place turns it the same way
            var one = Fixture();
            one.Props.Catalogue = f.Props.Catalogue;
            var single = PropsFixture.Position(at.X, at.Y, at.Z).Set("template", tool.Actual!.Id.ToString("D"))
                .Set("yaw", turned.Yaw).Set("pitch", turned.Pitch).Set("roll", turned.Roll).Set("free", turned.FreeRotation);
            if (turned.Quarter != 0) single.Set("quarter", true);
            var placed = await Run(new PlacePropOperation(one.Props), one.Context("prop-place", single));
            Assert.True(placed.Ok, placed.Text);
            Same(server.Rotation, one.Props.Placements.Single().Rotation);
        }
    }

    private static void AssertNear(WorldPosition expected, WorldPosition actual) =>
        Assert.True(Math.Abs(expected.X - actual.X) < .001 && Math.Abs(expected.Y - actual.Y) < .001 && Math.Abs(expected.Z - actual.Z) < .001,
            $"{actual} isn't {expected}");

    private static void Same(Quaternion expected, Quaternion actual)
    {
        foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
            Assert.True(Vector3.Distance(Vector3.Transform(axis, expected), Vector3.Transform(axis, actual)) < .002f, $"{expected} isn't {actual}");
    }

    /// <summary>A held object comes with a turn of its own, which the server keeps under the angles it is sent: along the line those
    /// angles have to undo it, or it lands askew.</summary>
    [Theory]
    [InlineData("wall")]
    [InlineData("floor")]
    [InlineData("chair")]
    public async Task A_held_object_put_down_on_the_line_is_turned_along_it_whatever_way_it_stood(string what)
    {
        var template = what == "chair" ? PropsCatalogueTests.Chair : InvisiblePieces.Of(4, 3)!.Template;
        var own = Quaternion.CreateFromYawPitchRoll(2.1f, what == "floor" ? MathF.PI / 2 : 0, 0);
        var (session, model) = Client(Bend());
        using var lease = model;
        model.SendWalls(new(5, 2, 3), 5);
        session.Answer(1, "props-walls", new ShaperArgs().Set(PropLook.Key, new PropLook(10, "It", template, new(5, 2, 3), own, 1, 0).Encode()));
        Assert.Null(model.PickUp(copy: false));
        model.Edit(t => t with { Snap = PropSnap.Line });
        var (tool, held) = (model.Tool, model.Held!);
        var row = model.Row(tool, held);
        Assert.Equal(RowProblem.None, row.Problem);

        for (int i = 0; i < row.Places.Length; i++)
        {
            var f = Fixture();
            f.Props.Catalogue = new([PropsCatalogueTests.Chair, template], () => []);
            f.Props.Live[new(10)] = new(new(10), template.Id, template.Name, new(5, 2, 3), own, Vector3.One, 0, TemplateKind.Prop, PropFlags.Placed);
            var (turned, at) = model.StandAt(row, i, tool, held)!.Value;
            var args = new ShaperArgs();
            foreach (var (key, value) in model.HeldDraft(at, false, false, turned)!.Parameters!) args.Set(key, value);
            var result = await Run(new MovePropsOperation(f.Props), f.Context("prop-move", args));
            Assert.True(result.Ok, result.Text);
            var put = Assert.Single(f.Props.Placements);
            AssertNear(at, put.Position);
            Same(LineAlong.Stand(row.Places[i], row.Thing, .5, 0).Turn, put.Rotation);
        }
    }

    [Fact]
    public void The_hand_takes_the_place_nearest_to_the_aim()
    {
        var (_, model) = Client(Square());
        using var lease = model;
        model.ChoosePiece(InvisiblePieces.WallTile);
        model.Edit(t => t with { Snap = PropSnap.Line, Wall = new(4, 3) });
        var near = model.OnLine(model.Tool, null, new WorldPosition(4, 6, -3))!.Value.At; // beside the middle of the first side
        Assert.Equal((.25, 4), (near.Z, near.Y));
        Assert.InRange(near.X, 3, 5.5);
        var far = model.OnLine(model.Tool, null, new WorldPosition(20, 0, 7))!.Value.At; // beyond the second side
        Assert.Equal(8.25, far.X);
        Assert.InRange(far.Z, 5, 8.5);
    }

    [Fact]
    public void A_click_on_the_line_stages_a_put_down_at_its_place_and_a_whole_row_asks_the_server_for_the_row()
    {
        var (session, model) = Client(Square());
        using var lease = model;
        model.ChoosePiece(InvisiblePieces.WallTile);
        model.Edit(t => t with { Snap = PropSnap.Line, Wall = new(4, 3) });
        var drafts = new List<PanelDraft>();
        var tool = new PropsPlacementTool(model, session, d => { drafts.Add(d); return true; });
        model.Target(new WorldPosition(4, 2, -1), Vector3.UnitY, new PieceAim(new(4, 2, -1), Vector3.UnitY));

        tool.Primary(new(new(8, 4, 0), false, KeyMods.None, false));
        var one = Assert.Single(drafts).Parameters!;
        Assert.False(one.ContainsKey("line"));
        Assert.Equal("0.25", one["z"]);

        model.Edit(t => t with { WholeLine = true });
        tool.Primary(new(new(8, 4, 0), false, KeyMods.None, false));
        var row = drafts[^1].Parameters!;
        Assert.Equal("1", row["line"]);
        Assert.False(row.ContainsKey("x"));
    }

    /// <summary>A row lies where the line is, not where the player aims: no word says that it follows the crosshair or that a click moves
    /// it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_words_say_what_a_row_does(bool piece)
    {
        var (session, model) = Client(Square());
        using var lease = model;
        var tool = new PropsPlacementTool(model, session, _ => true);
        if (piece) model.ChoosePiece(InvisiblePieces.WallTile);
        else model.Tool = new(Template: PropsCatalogueTests.Chair);
        Assert.Null(tool.InHand!.Value.State); // it follows the crosshair
        model.Edit(t => t with { Snap = PropSnap.Line });
        Assert.Equal(ShaperLocale.Get("panel.strip.state.on_line"), tool.InHand!.Value.State);
        model.Edit(t => t with { WholeLine = true });
        Assert.Equal(ShaperLocale.Get("panel.strip.state.row"), tool.InHand!.Value.State);
        Assert.Equal(ShaperHint.Left(ShaperLocale.Get("props.panel.preview_line")), tool.Hints![0]);
        Assert.Equal(ShaperHint.Left(ShaperLocale.Get("props.hints.place_it")), PropsPlacementTool.Hint(model, aim: HandAim.OnPreview)![0]);
        // the area went away under it
        session.Selection = new(2, null, null, null, 0);
        Assert.Equal(ShaperLocale.Get("panel.strip.state.no_line"), tool.InHand!.Value.State);
    }

    [Fact]
    public void With_no_line_marked_a_click_makes_nothing()
    {
        var (session, model) = Client(new CuboidSelection(new(0, 0, 0, 8, 8, 8)));
        using var lease = model;
        model.ChoosePiece(InvisiblePieces.WallTile);
        model.Edit(t => t with { Snap = PropSnap.Line });
        var drafts = new List<PanelDraft>();
        var tool = new PropsPlacementTool(model, session, d => { drafts.Add(d); return true; });
        model.Target(new WorldPosition(4, 2, -1), Vector3.UnitY, new PieceAim(new(4, 2, -1), Vector3.UnitY));
        tool.Primary(new(new(8, 4, 0), false, KeyMods.None, false));
        Assert.Empty(drafts);
        Assert.Equal(ShaperLocale.Get("props.line.none"), model.Snapshot.Status);
        Assert.Null(model.RowAsk(model.Tool));
    }
}
