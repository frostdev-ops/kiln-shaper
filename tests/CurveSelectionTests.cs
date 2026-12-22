using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using Xunit;
using CoreCurve = KilnShaper.Core.Selections.Curve;
using CoreCurvePoint = KilnShaper.Core.Selections.CurvePoint;
using CoreCurveSection = KilnShaper.Core.Selections.CurveSection;
using SCellPos = KilnShaper.Core.CellPos;

namespace KilnShaper.Tests;

/// <summary>s7-curve on the server: the wire, <c>//sel curve</c>, <c>//curve</c>, the limits, and region operations on a
/// curve (fill, copy and paste, Blueprint save).</summary>
public sealed class CurveSelectionTests
{
    private readonly ClipboardFixture f = new();

    public CurveSelectionTests() => CoreSelection.Register();

    private PlayerShaperState State => f.Pipe.StateOf(ClipboardFixture.Player);

    private CoreCurve Held => CurveSelections.Held(State) ?? throw new InvalidOperationException("no curve held");

    private async Task Ok(string op, params string[] words)
    {
        var r = await f.Run(op, words);
        Assert.True(r.Ok, $"{op} {string.Join(' ', words)}: {r.Text}");
    }

    // ---- the wire ----

    [Fact]
    public void A_curve_selection_round_trips_on_the_wire_and_other_shapes_encode_as_before()
    {
        var curve = CoreCurve.Create([new(new SCellPos(1, 2, 3)), new(new SCellPos(-40, 5, 9), 150), new(new SCellPos(7, 7, -30))],
            CoreCurveSection.Flat, radius: 2.5, width: 7, height: 3, closed: true);
        var wire = CoreSelection.FromCurve(curve).ToWire();
        var state = new ShaperSelectionState(9, wire, null, null, 1234);
        var w = new NetWriter(4096);
        state.Encode(w);
        var r = new NetReader(w.ToArray());
        var back = ShaperSelectionState.Decode(ref r);
        Assert.Equal(wire, back.Selection);
        Assert.Equal(SelectionShape.Curve, back.Selection!.Shape);
        Assert.Equal(3, back.Selection.Curve!.Points.Count);
        Assert.Equal((150, true, 7d), (back.Selection.Curve.Points[1].Size, back.Selection.Curve.Closed, back.Selection.Curve.Width));
        var rebuilt = SelectionFactory.TryCreate(back.Selection, out var why);
        Assert.NotNull(rebuilt);
        Assert.Equal(curve.Count, rebuilt!.CellCount);

        // A box's bytes are exactly the old layout: shape, box, radius scale, no corners.
        var box = new SelectionWire(SelectionShape.Cuboid, new CellBox(1, 2, 3, 4, 5, 6), 1, []);
        var a = new NetWriter(256); box.Encode(a);
        var b = new NetWriter(256); b.Byte(0); WireCells.Write(b, box.Bounds); b.Double(1); b.VarUInt(0);
        Assert.Equal(b.ToArray(), a.ToArray());

        // Different points never print alike (a frozen panel preview is keyed by the selection's text).
        var moved = CoreSelection.FromCurve(curve.With(points: curve.Points.Select((p, i) => i == 1 ? p with { Cell = new SCellPos(-41, 5, 9) } : p))).ToWire();
        Assert.NotEqual(wire.ToString(), (moved with { Bounds = wire.Bounds }).ToString());
    }

    [Fact]
    public void A_bad_curve_on_the_wire_is_refused()
    {
        var w = new NetWriter(256);
        w.Byte((byte)SelectionShape.Curve); WireCells.Write(w, new CellBox(0, 0, 0, 1, 1, 1)); w.Double(1); w.VarUInt(0);
        w.Byte(0).Bool(false).Double(2).Double(6).Double(1).VarUInt(0);
        var bytes = w.ToArray();
        Assert.Throws<InvalidDataException>(() => { var r = new NetReader(bytes); SelectionWire.Decode(ref r); });
        var tooThin = new SelectionWire(SelectionShape.Curve, new CellBox(0, 0, 0, 1, 1, 1), 1, [], new CurveWire(0, false, 0.01, 6, 1, [(new CellPos(0, 0, 0), 100)]));
        Assert.Null(SelectionFactory.TryCreate(tooThin, out var reason));
        Assert.Equal("The marked area is damaged. Mark it again.", reason);
        var noCurve = new SelectionWire(SelectionShape.Curve, new CellBox(0, 0, 0, 1, 1, 1), 1, []);
        Assert.Null(SelectionFactory.TryCreate(noCurve, out _));
    }

    // ---- //sel curve and //curve ----

    [Fact]
    public async Task Sel_curve_turns_on_curve_mode_and_points_build_the_curve()
    {
        var mode = await f.Run("sel", "curve");
        Assert.True(mode.Ok, mode.Text);
        Assert.Equal("sel", mode.Data!.GetString(ClientCommand.Key));
        Assert.Equal("curve", mode.Data.Positional(0));
        Assert.Equal(SelectionShape.Curve, State.Shape);
        Assert.Contains("left click", mode.Text);

        await Ok("curve", "add", "pos=0,0,0");
        Assert.Equal(SelectionShape.Curve, State.Selection!.Shape);
        await Ok("curve", "add", "10", "0", "0");
        var third = await f.Run("curve", "add", "pos=10,0,10");
        Assert.Contains("Point 3 added", third.Text);
        Assert.Equal([new(0, 0, 0), new(10, 0, 0), new(10, 0, 10)], Held.Points.Select(p => p.Cell.ToKiln()).ToArray());
        Assert.Equal(Held.Count, State.Selection.CellCount);
        Assert.True(State.Snapshot().Selection!.Curve is { Points.Count: 3 });

        Assert.Contains("already", (await f.Run("curve", "add", "pos=10,0,10")).Text);
        await Ok("curve", "undo");
        Assert.Equal(2, Held.Points.Count);
        Assert.Equal(RefusalCode.BadArguments, (await f.Run("curve", "close")).Code);
        await Ok("curve", "add", "pos=10,0,10");
        await Ok("curve", "close");
        Assert.True(Held.Closed);
        await Ok("curve", "open");
        Assert.False(Held.Closed);
        await Ok("curve", "toggle");
        Assert.True(Held.Closed);

        await Ok("curve", "clear");
        Assert.Null(State.Selection);
        Assert.Equal(SelectionShape.Curve, State.Shape);
        Assert.Contains("No curve yet", (await f.Run("curve")).Text);
    }

    [Fact]
    public async Task A_point_on_the_first_one_closes_the_loop()
    {
        foreach (var p in new[] { "0,0,0", "12,0,0", "12,0,12", "0,0,12" }) await Ok("curve", "add", "pos=" + p);
        var r = await f.Run("curve", "add", "pos=1,0,0");
        Assert.Contains("loop", r.Text);
        Assert.True(Held.Closed);
        Assert.Equal(4, Held.Points.Count);
    }

    [Fact]
    public async Task Thickness_section_move_and_taper_commands()
    {
        await Ok("sel", "curve", "flat");
        await Ok("curve", "add", "pos=0,4,0");
        await Ok("curve", "add", "pos=20,4,0");
        Assert.Equal((CoreCurveSection.Flat, CoreCurve.DefaultWidth, CoreCurve.DefaultHeight), (Held.Section, Held.Width, Held.Height));
        await Ok("curve", "width=8", "height=2");
        Assert.Equal((8d, 2d), (Held.Width, Held.Height));
        Assert.Equal(20 * 0 + 21 * 8 * 2, (int)State.Selection!.CellCount);
        await Ok("curve", "thicker", "2");
        Assert.Equal(10, Held.Width);
        await Ok("curve", "round", "radius=3");
        Assert.Equal((CoreCurveSection.Round, 3d), (Held.Section, Held.Radius));
        await Ok("curve", "thinner");
        Assert.Equal(2.5, Held.Radius);
        var bad = await f.Run("curve", "radius=999");
        Assert.Equal(RefusalCode.BadArguments, bad.Code);
        Assert.Equal("The radius goes from 0.5 to 64 cells.", bad.Text);
        await Ok("sel", "curve", "flat");
        Assert.Equal(CoreCurveSection.Flat, Held.Section);

        await Ok("curve", "move", "pos=19,4,3");
        Assert.Equal(new CellPos(19, 4, 3), Held.Points[1].Cell.ToKiln());
        await Ok("curve", "move", "point=1", "1", "4", "0");
        Assert.Equal(new CellPos(1, 4, 0), Held.Points[0].Cell.ToKiln());
        await Ok("curve", "size=200", "point=2");
        Assert.Equal(200, Held.Points[1].Size);
        await Ok("curve", "size=+50", "pos=2,4,0");
        Assert.Equal(150, Held.Points[0].Size);
        await Ok("curve", "size=-500");
        Assert.Equal(CoreCurvePoint.MinSize, Held.Points[1].Size);
        Assert.Equal(RefusalCode.BadArguments, (await f.Run("curve", "size=200", "point=9")).Code);

        // The next curve starts with the last one's settings.
        await Ok("curve", "clear");
        await Ok("curve", "add", "pos=50,0,50");
        Assert.Equal((CoreCurveSection.Flat, 10d, 2d), (Held.Section, Held.Width, Held.Height));
    }

    [Fact]
    public async Task Growing_and_moving_a_curve_selection()
    {
        await Ok("curve", "add", "pos=0,0,0");
        await Ok("curve", "add", "pos=10,0,0");
        await Ok("expand", "1", "all");
        Assert.Equal(CoreCurve.DefaultRadius + 1, Held.Radius);
        await Ok("contract", "1", "up");
        Assert.Equal(CoreCurve.DefaultRadius, Held.Radius);
        await Ok("shift", "5", "up");
        Assert.Equal(new CellPos(0, 5, 0), Held.Points[0].Cell.ToKiln());
        await Ok("sel", "box");
        Assert.Equal(SelectionShape.Cuboid, State.Selection!.Shape);
        Assert.Equal(SelectionShape.Cuboid, State.Shape);
    }

    [Fact]
    public async Task A_swept_free_curve_arrives_as_one_request()
    {
        var sweep = Enumerable.Range(0, 200).Select(i => new CellPos(-100_000 + i * 3, 10_000 + i % 2, 100_000 - i)).ToList();
        var args = CurveSelections.SetPoints(new ShaperArgs(), sweep);
        Assert.True(args.Has("points.1"));
        Assert.All(args.Items, kv => Assert.True(kv.Value.Length <= ShaperProtocol.MaxText));
        Assert.True(CurveSelections.TryPoints(args, out var read));
        Assert.Equal(sweep, read);
        var r = await f.Pipe.Submit(new ShaperCaller(ClipboardFixture.Player, "builder"), new ShaperRequest(1, "curve", null, args, RequestFlags.None));
        Assert.True(r.Ok, r.Text);
        Assert.Equal(200, Held.Points.Count);
        Assert.Contains("200 points", r.Text);
    }

    // ---- limits ----

    [Fact]
    public async Task Curve_limits_are_kept()
    {
        for (int i = 0; i < CoreCurve.MaxPoints; i++)
        {
            var r = await f.Run("curve", "add", $"pos={i * 2},0,{i % 2}");
            Assert.True(r.Ok, r.Text);
        }
        Assert.Equal(RefusalCode.TooLarge, (await f.Run("curve", "add", "pos=9999,0,0")).Code);

        // A limited builder: a curve far over the limit is refused before it is counted; one over the limit is kept but
        // warned about, and changing it is refused.
        var builder = new EntityId(77);
        f.Permissions.Grant(builder, ShaperNodes.Use);
        f.Settings.Builder.MaxSelectionCells = 2000;
        Task<OperationOutcome> As(params string[] words) => f.RunAs(builder, words[0], words[1..]);
        Assert.True((await As("curve", "add", "pos=0,0,0")).Ok);
        Assert.Equal(RefusalCode.TooLarge, (await As("curve", "add", "pos=400,0,0", "radius=20")).Code);
        var warned = await As("curve", "add", "pos=60,0,0", "radius=4");
        Assert.True(warned.Ok, warned.Text);
        Assert.Contains("more than you can change at once", warned.Text);
        Assert.Equal(RefusalCode.TooLarge, (await As("set", "9")).Code);
    }

    // ---- region operations on a curve ----

    [Fact]
    public async Task Set_fills_exactly_the_curve_cells_and_walls_follow_its_edges()
    {
        await Ok("sel", "curve", "flat");
        await Ok("curve", "add", "pos=0,0,0", "width=5", "height=1");
        await Ok("curve", "add", "pos=12,0,6");
        await Ok("curve", "add", "pos=20,0,-2");
        var cells = Selection().ToHashSet();
        await Ok("set", "9");
        Assert.Equal(cells, f.World.Written.Keys.ToHashSet());
        Assert.All(f.World.Written.Values, v => Assert.Equal(9, v.Material));
        Assert.All(cells, c => Assert.Equal(0, c.Y));

        f.World.Written.Clear();
        await Ok("walls", "5");
        var walls = f.World.Written.Keys.ToHashSet();
        Assert.NotEmpty(walls);
        Assert.True(walls.IsProperSubsetOf(cells));
    }

    [Fact]
    public async Task Copy_and_paste_of_a_curve_region()
    {
        await Ok("curve", "add", "pos=0,0,0", "radius=1.5");
        await Ok("curve", "add", "pos=8,3,4");
        await Ok("curve", "add", "pos=14,0,10");
        var cells = Selection();
        foreach (var c in cells) f.World.Cells[c] = Voxel.Of(5);
        // Cells next to the curve but outside it stay behind.
        f.World.Cells[new CellPos(0, 5, 0)] = Voxel.Of(7);
        await Ok("copy");
        await Ok("paste", "at=40,0,0");
        var b = State.Selection!.Bounds;
        var expected = cells.Select(c => new CellPos(c.X - b.X + 40, c.Y - b.Y, c.Z - b.Z)).ToHashSet();
        Assert.Equal(expected, f.World.Written.Keys.ToHashSet());
        Assert.All(expected, c => Assert.Equal(5, f.World.Cells[c].Material));

        f.World.Written.Clear();
        await Ok("cut");
        Assert.Equal(cells.ToHashSet(), f.World.Written.Keys.ToHashSet());
        Assert.Equal(7, f.World.Cells[new CellPos(0, 5, 0)].Material);
    }

    [Fact]
    public async Task A_curve_region_saves_as_a_blueprint()
    {
        await Ok("curve", "add", "pos=0,0,0", "radius=1");
        await Ok("curve", "add", "pos=6,0,3");
        foreach (var c in Selection()) f.World.Cells[c] = Voxel.Of(9);
        var saved = await f.Run("schem", "save", "curvy_bit");
        Assert.True(saved.Ok, saved.Text);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "curvy bit", out var bytes));
        Assert.NotEmpty(bytes);
    }

    [Fact]
    public void A_curve_is_not_taken_for_a_round_zone()
    {
        // Its box is square, like a cylinder's; zones still need a box, a ball or a cylinder.
        var curve = CoreCurve.Create([new(new SCellPos(0, 0, 0)), new(new SCellPos(10, 0, 10))], radius: 2);
        var e = Assert.Throws<ArgumentException>(() => KilnShaper.Zones.ZoneGeometry.FromSelection(CoreSelection.FromCurve(curve), f.World));
        Assert.StartsWith("A zone has to be a box", e.Message);
    }

    private List<CellPos> Selection() => [.. Enumerate(State.Selection!)];

    private static IEnumerable<CellPos> Enumerate(ISelection s)
    {
        var b = s.Bounds;
        for (int z = b.Z; z < b.Z + b.SizeZ; z++)
        for (int y = b.Y; y < b.Y + b.SizeY; y++)
        for (int x = b.X; x < b.X + b.SizeX; x++)
            if (s.Contains(new CellPos(x, y, z))) yield return new CellPos(x, y, z);
    }
}
