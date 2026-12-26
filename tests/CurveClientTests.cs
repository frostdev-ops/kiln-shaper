using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tools;
using KilnShaper.Panel;
using Xunit;
using CoreCurve = KilnShaper.Core.Selections.Curve;
using CoreCurveSection = KilnShaper.Core.Selections.CurveSection;
using SCellPos = KilnShaper.Core.CellPos;

namespace KilnShaper.Tests;

/// <summary>s7-curve on the client: curve mode, the curve tool (clicks, sweeps, keys and the wheel) in Shaper mode and on the
/// Shaper Wand, and what draws for a curve. Requests go through the real server pipeline.</summary>
public sealed class CurveClientTests
{
    private const uint Left = ShaperInput.Left, Right = ShaperInput.Right;

    /// <summary>The game's session, sending through the real pipeline as the fixture's player. Answers (and the selection)
    /// arrive when <see cref="Settle"/> runs, like messages on a later tick.</summary>
    private sealed class CurveSession(ClipboardFixture f) : IShaperSession
    {
        private readonly List<(uint Id, string Op, Task<OperationOutcome> Task)> waiting = [];
        private uint next;
        public List<(string Op, ShaperArgs Args)> Sent { get; } = [];
        public bool Connected => true;
        public ShaperGrant Grant { get; } = new(true, false, "builder", ShaperTabs.All, 256 * 1024, 60, 10, false, true, true, true, true, false, 64, "Ready");
        public ShaperSelectionState Selection { get; private set; } = new(0, null, null, null, 0);
        public bool Temporary { get; set; }
        public bool LineInFront { get; set; }
        public CellPos? AimAt { get; set; }
        public CellPos? Aim => AimAt;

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

        public void Show(ShaperSelectionState s)
        {
            Selection = s;
            SelectionChanged?.Invoke(s);
        }

        public void Cancel(uint id) { }
        public event Action<ShaperGrant>? GrantChanged { add { } remove { } }
        public event Action<ShaperSelectionState>? SelectionChanged;
        public event Action<ShaperProgress>? Progress { add { } remove { } }
        public event Action<ShaperResult>? Result;
        public event Action<ShaperRefusal>? Refusal;
        public event Action<ShaperPreview>? Preview { add { } remove { } }
    }

    private readonly ClipboardFixture f = new();
    private readonly CurveSession session;
    private readonly List<string> info = [], warned = [];
    private readonly CurveClientFeature feature;
    private bool mode = true;
    private long now = 1_000;

    public CurveClientTests()
    {
        CoreSelection.Register();
        session = new CurveSession(f);
        feature = new CurveClientFeature(session, () => mode, info.Add, warned.Add);
    }

    private CoreCurve Held => CurveSelections.Held(f.Pipe.StateOf(ClipboardFixture.Player)) ?? throw new InvalidOperationException("no curve held");

    private static ShaperToolClick At(int x, int y, int z, KeyMods mods = KeyMods.None) => new(new CellPos(x, y, z), false, mods, false);

    private ShaperClickRouter Router() => new(() => feature.ArmedTool, _ => throw new InvalidOperationException("no corners in curve mode"), warned.Add);

    // Presses at a cell and lets go at once.
    private void Click(ShaperClickRouter r, uint button, int x, int y, int z, KeyMods mods = KeyMods.None)
    {
        r.Press(button, At(x, y, z, mods), now, 0);
        r.Release(button);
        now += 200;
    }

    private async Task<CurveClientFeature> InCurveMode()
    {
        var r = await f.Run("sel", "curve");
        Assert.True(ClientCommand.IsForward(r.Data, out var op, out var args));
        Assert.True(feature.TryCommand(op, args));
        Assert.True(feature.On);
        return feature;
    }

    [Fact]
    public async Task Curve_mode_comes_and_goes_with_the_shape()
    {
        Assert.False(feature.On);
        Assert.Null(feature.ArmedTool);
        Assert.Null(feature.WandTool);
        await InCurveMode();
        Assert.Same(feature.Tool, feature.ArmedTool);
        mode = false;
        Assert.Null(feature.ArmedTool); // Shaper mode off: the wand has it instead
        Assert.Same(feature.Tool, feature.WandTool);
        mode = true;

        var box = await f.Run("sel", "box");
        Assert.True(ClientCommand.IsForward(box.Data, out var op, out var args));
        Assert.True(feature.TryCommand(op, args));
        Assert.False(feature.On);
        Assert.True(feature.TryCommand("sel", new ShaperArgs().Set("shape", "curve"))); // the panel's tile
        Assert.True(feature.On);
        Assert.False(feature.TryCommand("schem", new ShaperArgs()));

        // Esc puts the tool away; a curve arriving from a typed //curve add brings it back; a box selection turns it off.
        feature.Disarm();
        Assert.False(feature.On);
        session.Send("curve", new ShaperArgs().Set("#0", "add").Set("pos", new CellPos(1, 2, 3)));
        await session.Settle();
        Assert.True(feature.On);
        session.Show(new ShaperSelectionState(99, new SelectionWire(SelectionShape.Cuboid, new CellBox(0, 0, 0, 2, 2, 2), 1, []), null, null, 8));
        Assert.False(feature.On);
    }

    [Fact]
    public async Task Clicks_add_points_and_the_keys_change_the_curve()
    {
        await InCurveMode();
        var r = Router();
        Click(r, Left, 0, 0, 0);
        await session.Settle();
        Click(r, Left, 10, 0, 0);
        await session.Settle();
        Click(r, Left, 10, 0, 10);
        await session.Settle();
        Assert.Equal([new(0, 0, 0), new(10, 0, 0), new(10, 0, 10)], Held.Points.Select(p => p.Cell.ToKiln()).ToArray());
        Assert.Empty(info); // a click's point needs no toast: the curve shows it
        Assert.Empty(warned);

        Click(r, Right, 11, 1, 9); // moves the nearest point
        await session.Settle();
        Assert.Equal(new CellPos(11, 1, 9), Held.Points[2].Cell.ToKiln());
        Click(r, Right, 0, 0, 0, KeyMods.Shift); // closes the loop
        await session.Settle();
        Assert.True(Held.Closed);
        Click(r, Left, 0, 0, 0, KeyMods.Shift); // removes the last point
        await session.Settle();
        Assert.Equal(2, Held.Points.Count);
        Assert.NotEmpty(info);

        Assert.True(feature.Tool.TryWheel(2, KeyMods.Shift, false));
        await session.Settle();
        Assert.Equal(CoreCurve.DefaultRadius + 1, Held.Radius);
        session.AimAt = new CellPos(9, 0, 1);
        Assert.True(feature.Tool.TryWheel(-3, KeyMods.Alt, false));
        await session.Settle();
        Assert.Equal(70, Held.Points[1].Size);
        Assert.False(feature.Tool.TryWheel(1, KeyMods.None, false)); // the plain wheel stays Shaper's
        Assert.False(feature.Tool.TryWheel(1, KeyMods.Shift, true)); // Q + wheel too
        Assert.False(feature.Tool.TryWheel(1, KeyMods.Ctrl, false));
    }

    /// <summary>The game's point is a centimetre to either side of the ground: a row of props along the line has to know which.</summary>
    [Fact]
    public async Task A_point_says_whether_it_lies_in_the_ground_or_in_front_of_it()
    {
        await InCurveMode();
        ShaperToolClick On(CellPos cell, KeyMods mods = KeyMods.None) => new(cell, false, mods, false)
            { Ray = new AimRay(default, -System.Numerics.Vector3.UnitY, Solid: new(cell.X, 3, 0), Outside: new(cell.X, 4, 0)) };
        feature.Tool.Primary(On(new(0, 4, 0)));
        feature.Tool.Released();
        Assert.True(session.LineInFront);
        feature.Tool.Primary(On(new(6, 3, 0)));
        feature.Tool.Released();
        Assert.False(session.LineInFront);
        await session.Settle();
        feature.Tool.Secondary(On(new(6, 4, 0)));
        Assert.True(session.LineInFront);
        feature.Tool.Primary(At(9, 3, 0)); // it met no ground: what was known stays
        feature.Tool.Released();
        feature.Tool.Primary(On(new(6, 3, 0), KeyMods.Shift)); // takes a point back
        Assert.True(session.LineInFront);
    }

    [Fact]
    public async Task A_held_sweep_becomes_a_free_curve_through_a_few_of_its_cells()
    {
        await InCurveMode();
        var r = Router();
        // A quarter circle of radius 30, read at 30 a second, with a cell of jitter on the ground.
        var arc = Enumerable.Range(0, 91).Select(d => new CellPos((int)Math.Round(30 * Math.Cos(d * Math.PI / 180)), d % 3 == 0 ? 1 : 0,
            (int)Math.Round(30 * Math.Sin(d * Math.PI / 180)))).ToList();
        r.Press(Left, new ShaperToolClick(arc[0], false, KeyMods.None, false), now, 0);
        int i = 1;
        while (i < arc.Count)
        {
            now += 34;
            var cell = arc[i];
            r.Tick(now, true, () => new ShaperToolClick(cell, false, KeyMods.None, false));
            i++;
        }
        Assert.True(feature.Tool.Sweeping);
        Assert.True(feature.Tool.Pending.Count > 30);
        Assert.Empty(session.Sent); // nothing goes until the button comes up
        r.Release(Left);
        Assert.Empty(feature.Tool.Pending);
        await session.Settle();
        var sent = Assert.Single(session.Sent);
        Assert.Equal("curve", sent.Op);
        Assert.True(CurveSelections.TryPoints(sent.Args, out var swept));
        Assert.InRange(swept!.Count, 4, 20);
        Assert.Equal(arc[0], swept[0]);
        Assert.Equal(arc[^1], swept[^1]);
        Assert.All(swept, c => Assert.Contains(c, arc));
        Assert.Equal(swept.Count, Held.Points.Count);
        // The smooth curve stays near the arc the player swept.
        foreach (var v in Held.Path)
            Assert.InRange(Math.Sqrt(v.X * v.X + v.Z * v.Z), 27.5, 32.5);
        Assert.Contains("points", Assert.Single(info));
    }

    [Fact]
    public async Task A_far_curve_point_says_that_it_starts_a_new_one_though_other_points_go_without_a_word()
    {
        await InCurveMode();
        var r = Router();
        Click(r, Left, 0, 0, 0);
        Click(r, Left, 9, 0, 0);
        await session.Settle();
        Assert.Empty(info);
        Click(r, Left, 2000, 0, 0);
        await session.Settle();
        Assert.StartsWith("New curve: the last point was too far away. Curve: 1 point", Assert.Single(info));
        Click(r, Right, 0, 0, 0);
        await session.Settle();
        Assert.Equal(2, info.Count(i => i.StartsWith("New curve", StringComparison.Ordinal)));
        Assert.Empty(warned);
        Assert.Equal(new CellPos(0, 0, 0), Assert.Single(Held.Points).Cell.ToKiln());
    }

    [Fact]
    public async Task A_curve_of_a_few_points_goes_only_at_the_second_far_click()
    {
        const string ask = "This area has 3 points. Click again to replace it with a new one.";
        await InCurveMode();
        var r = Router();
        foreach (int x in new[] { 0, 9, 18 }) Click(r, Left, x, 0, 0);
        await session.Settle();
        int sent = session.Sent.Count;

        // A new point, a moved one and a sweep: each would start a new curve there.
        Click(r, Left, 2000, 0, 0);
        Assert.Equal([ask], warned);
        now += ReplaceDrawnArea.AskMs + 1;
        Assert.Equal(sent, session.Sent.Count);
        Click(r, Left, 20, 0, 9); // near: no question, and the next far one asks again
        await session.Settle();
        Click(r, Right, 2000, 0, 0);
        Assert.Equal([ask, ask.Replace('3', '4')], warned);
        Assert.Equal((sent + 1, 4), (session.Sent.Count, Held.Points.Count));
        Click(r, Right, 2000, 0, 0);
        await session.Settle();
        Assert.Equal(new CellPos(2000, 0, 0), Assert.Single(Held.Points).Cell.ToKiln());

        foreach (int z in new[] { 9, 18 }) Click(r, Left, 2000, 0, z);
        await session.Settle();
        sent = session.Sent.Count;
        void Sweep(int from, int to)
        {
            r.Press(Left, At(from, 0, 0), now, 0);
            r.Tick(now += 40, true, () => At(to, 0, 0));
            r.Release(Left);
            now += 200;
        }
        Sweep(0, 30);
        Assert.Equal((sent, 3), (session.Sent.Count, warned.Count));
        Sweep(0, 30);
        await session.Settle();
        Assert.Equal(sent + 1, session.Sent.Count);
        Assert.All(Held.Points, p => Assert.InRange(p.Cell.X, 0, 30));
    }

    [Fact]
    public async Task A_press_that_barely_moves_is_a_click_and_a_dropped_hold_still_ends()
    {
        Assert.Equal([new CellPos(5, 0, 5)], CurveTool.PointsOf([new(5, 0, 5), new(6, 0, 5), new(5, 1, 6)], 256));
        Assert.Null(CurveTool.PointsOf([], 256));
        await InCurveMode();
        var r = Router();
        r.Press(Left, At(5, 0, 5), now, 0);
        r.Tick(now += 40, true, () => At(6, 0, 5));
        r.Tick(now += 40, false, () => At(20, 0, 5)); // the button is up (its release went missing): the hold ends here
        Assert.False(r.Holding);
        await session.Settle();
        Assert.Equal([new CellPos(5, 0, 5)], Held.Points.Select(p => p.Cell.ToKiln()).ToArray());

        // Curve mode turned off mid-sweep drops the sweep.
        r.Press(Left, At(0, 0, 0), now, 0);
        r.Tick(now += 40, true, () => At(9, 0, 0));
        feature.Disarm();
        r.Stop();
        await session.Settle();
        Assert.Single(Held.Points);
        Assert.Empty(feature.Tool.Pending);
    }

    [Fact]
    public async Task Refusals_are_said_and_moving_with_no_curve_asks_for_a_point()
    {
        await InCurveMode();
        var r = Router();
        Click(r, Right, 1, 1, 1);
        Assert.Empty(session.Sent);
        Assert.Contains("Add a point first", Assert.Single(warned));
        Click(r, Left, 0, 0, 0);
        Click(r, Left, 0, 0, 0); // the same spot again: nothing changes, nothing to say
        await session.Settle();
        Assert.Single(Held.Points);
        Assert.Single(warned);
        Click(r, Right, 0, 0, 0, KeyMods.Shift); // a loop needs three points
        await session.Settle();
        Assert.Equal(2, warned.Count);
        Assert.Contains("three points", warned[^1]);
    }

    [Fact]
    public void The_router_tells_a_held_tool_once_when_the_hold_ends()
    {
        var tool = new CountingTool(rate: 10);
        var r = new ShaperClickRouter(() => tool, _ => { }, _ => { });
        r.Press(Left, At(0, 0, 0), 0, 0);
        r.Release(Left);
        r.Release(Left);
        Assert.Equal(1, tool.Released);
        r.Press(Left, At(0, 0, 0), 0, 0);
        r.Stop();
        Assert.Equal(2, tool.Released);
        r.Press(Left, At(0, 0, 0), 0, 0);
        r.Press(Left, At(0, 0, 0), 10, 0); // a second press without a release
        Assert.Equal(3, tool.Released);
        r.Tick(500, false, () => At(0, 0, 0));
        Assert.Equal(4, tool.Released);
        r.Press(Right, At(0, 0, 0), 600, 0);
        r.Release(Right);
        Assert.Equal(4, tool.Released);

        var once = new CountingTool(rate: 0);
        var r2 = new ShaperClickRouter(() => once, _ => { }, _ => { });
        r2.Press(Left, At(0, 0, 0), 0, 0);
        r2.Release(Left);
        Assert.Equal(0, once.Released); // a tool that doesn't repeat never holds
    }

    private sealed class CountingTool(double rate) : IShaperTool
    {
        public int Released;
        public string Name => "Counting";
        public string ClickHint => "count";
        public double RepeatPerSecond => rate;
        public void Primary(ShaperToolClick click) { }
        void IShaperTool.Released() => Released++;
    }

    // ---- the wand ----

    private sealed class WandSource(Func<bool> held) : IWandHeldSource
    {
        public bool Held => held();
        public void Dispose() { }
    }

    [Fact]
    public async Task The_wand_places_and_sweeps_curve_points_in_curve_mode_and_sets_corners_otherwise()
    {
        mode = false;
        var inputs = new BrushControllerTests.FakeInputs();
        var corners = new List<string>();
        var grows = new List<int>();
        var aim = new CellPos(3, 0, 3);
        using var wand = new WandController(new WandSource(() => true), () => true, corners.Add, grows.Add,
            () => WandInput.Hints(session.Selection, "T"), () => false, _ => { }, new ShaperHintBoard(), inputs,
            new WandToolHooks(() => feature.WandTool, m => new ShaperToolClick(aim, false, m, false), () => 0, warned.Add, a => a(), () => now));
        wand.Tick();
        inputs.Key(Left, true);
        inputs.Key(Left, false);
        Assert.Equal(["pos1"], corners); // no curve mode: corners
        Assert.True(inputs.Wheel(WandInput.WheelUp, KeyMods.Shift));
        Assert.False(inputs.Wheel(WandInput.WheelUp, KeyMods.Alt));
        Assert.Equal([1], grows);
        Assert.Empty(inputs.Begun[^1].Keys); // corners need no Alt: the game's shortcut bar keeps it

        await InCurveMode();
        wand.Tick();
        Assert.Same(feature.Tool, wand.Tool());
        Assert.Equal([ShaperInput.Alt], inputs.Begun[^1].Keys); // a point's size: the game's Alt would put the wand away
        Assert.True(inputs.Session!.Active);
        int taken = inputs.Begun.Count;
        wand.Tick();
        Assert.Equal(taken, inputs.Begun.Count); // taken anew once, not every tick
        inputs.Key(Left, true);
        inputs.Key(Left, false);
        await session.Settle();
        Assert.Equal([new CellPos(3, 0, 3)], Held.Points.Select(p => p.Cell.ToKiln()).ToArray());
        Assert.Equal(["pos1"], corners);

        // A held sweep with the wand.
        inputs.Key(Left, true);
        inputs.Session!.Down.Add(Left);
        for (int x = 4; x <= 30; x++)
        {
            aim = new CellPos(x, 0, x / 3);
            now += 34;
            wand.Tick();
        }
        Assert.True(feature.Tool.Pending.Count > 10);
        inputs.Session.Down.Remove(Left);
        inputs.Key(Left, false);
        await session.Settle();
        Assert.True(Held.Points.Count >= 3);
        Assert.Equal(new CellPos(30, 0, 10), Held.Points[^1].Cell.ToKiln());

        // Shift and Alt with the wheel are the curve's; the plain wheel stays the game's.
        Assert.True(inputs.Wheel(WandInput.WheelUp, KeyMods.Shift));
        await session.Settle();
        Assert.Equal(CoreCurve.DefaultRadius + 0.5, Held.Radius);
        Assert.Equal([1], grows);
        Assert.True(inputs.Wheel(WandInput.WheelDown, KeyMods.Alt));
        Assert.False(inputs.Wheel(WandInput.WheelUp));
        inputs.Key(Right, true);
        inputs.Key(Right, false);
        await session.Settle();
        Assert.Equal(["pos1"], corners);

        var row = WandInput.ToolHints(feature.Tool, session.Selection, "T");
        Assert.Contains(row.Hints, h => h.Label == "Remove point" && h.Key == "Shift");
        Assert.StartsWith("Curve · ", row.Status);
    }

    [Theory]
    [InlineData(WandInput.WheelUp, KeyMods.Shift, false, 1)]
    [InlineData(WandInput.WheelDown, KeyMods.Alt, false, -1)]
    [InlineData(WandInput.WheelUp, KeyMods.None, false, 0)]
    [InlineData(WandInput.WheelUp, KeyMods.Shift | KeyMods.Alt, false, 0)]
    [InlineData(WandInput.WheelUp, KeyMods.Ctrl, false, 0)]
    [InlineData(WandInput.WheelUp, KeyMods.Shift, true, 0)]
    [InlineData(0x41u, KeyMods.Shift, false, 0)]
    public void The_wand_tool_wheel_rules(uint key, KeyMods mods, bool captured, int steps) =>
        Assert.Equal(steps, WandInput.ToolWheelSteps(key, mods, captured));

    [Fact]
    public async Task The_mode_row_shows_the_curve_tool_words_with_shift_caps()
    {
        ShaperHintRow Row() => Hands.Row(new ShaperSelectionState(0, null, null, null, 0), true, null, feature.Tool, EscapeStep.Disarm);
        Assert.Equal(["Add point", "Tools", "Put away"], Row().Hints.Select(h => h.Label).ToArray()); // nothing to move, undo or thicken yet
        session.Send("curve", new ShaperArgs().Set("#0", "add").Set("pos", new CellPos(1, 2, 3)));
        await session.Settle();
        var row = Row();
        Assert.Equal(["Add point", "Move point", "Remove point", "Thickness", "Tools", "Put away"], row.Hints.Select(h => h.Label).ToArray());
        var parts = ShaperHintBoard.Lay(new ShaperHintRow([ShaperHint.Left("Remove point", "Shift")]), 1920, 1080, 1, (t, s) => t.Length * s / 2);
        Assert.Contains(parts, p => p.Piece == HintPiece.Key && p.Text == "SHIFT");
        Assert.Contains(parts, p => p.Piece == HintPiece.Mouse && p.Input == ShaperHintInput.LeftClick);
        var plain = ShaperHintBoard.Lay(new ShaperHintRow([ShaperHint.Left("Corner 1")]), 1920, 1080, 1, (t, s) => t.Length * s / 2);
        Assert.DoesNotContain(plain, p => p.Piece == HintPiece.Key);
    }

    // ---- drawing ----

    private static SelectionWire Wire(CoreCurve c) => CoreSelection.FromCurve(c).ToWire();

    [Fact]
    public void A_curve_draws_its_path_points_and_level_rails()
    {
        var g = new ShaperGrid(0.5, new WorldPosition(100, 0, -50));
        var road = CoreCurve.Create([new(new SCellPos(0, 4, 0)), new(new SCellPos(20, 4, 0))], CoreCurveSection.Flat, width: 6, height: 2);
        var d = CurveDisplay.Of(Wire(road), road.Count, g)!;
        Assert.Equal(g.CenterOf(new CellPos(0, 4, 0)), d.Line[0]);
        Assert.Equal(g.CenterOf(new CellPos(20, 4, 0)), d.Line[^1]);
        Assert.Equal([g.CenterOf(new CellPos(0, 4, 0)), g.CenterOf(new CellPos(20, 4, 0))], d.Points);
        Assert.Equal(4, d.Rails.Count);
        // The floor rails sit on the bottom face of the road's cells, the roof rails two cells up; both sides are level.
        Assert.All(d.Rails[0].Concat(d.Rails[1]), p => Assert.Equal(2.0, p.Y, 6));
        Assert.All(d.Rails[2].Concat(d.Rails[3]), p => Assert.Equal(3.0, p.Y, 6));
        Assert.All(d.Rails[0], p => Assert.Equal(-50 + (3 + 0.5) * 0.5, p.Z, 6));
        Assert.All(d.Rails[1], p => Assert.Equal(-50 + (-3 + 0.5) * 0.5, p.Z, 6));
        Assert.Equal("Curve · 2 points · 252 cells", d.Label);
        Assert.Equal(21 * 6 * 2, road.Count);

        var loop = CoreCurve.Create([new(new SCellPos(0, 0, 0)), new(new SCellPos(20, 0, 0)), new(new SCellPos(20, 0, 20)), new(new SCellPos(0, 0, 20))],
            closed: true);
        var l = CurveDisplay.Of(Wire(loop), loop.Count, g)!;
        Assert.Equal(l.Line[0], l.Line[^1]);
        Assert.Contains("loop", l.Label);
        foreach (var rail in l.Rails)
            for (int i = 0; i < rail.Count; i++)
            {
                // Each rail stays the radius away from the path.
                var (p, c) = (rail[i], l.Line[i]);
                double dist = Math.Sqrt(Math.Pow(p.X - c.X, 2) + Math.Pow(p.Y - c.Y, 2) + Math.Pow(p.Z - c.Z, 2));
                Assert.Equal(CoreCurve.DefaultRadius * 0.5, dist, 3);
            }
    }

    [Fact]
    public void A_long_curve_draws_with_a_bounded_number_of_segments_and_other_shapes_draw_none()
    {
        var points = Enumerable.Range(0, 200).Select(i => new Core.Selections.CurvePoint(new SCellPos(i * 20, (i % 5) * 4, (i % 2) * 30))).ToList();
        var big = CoreCurve.Create(points, radius: 0.5);
        Assert.True(big.Path.Count > CurveDisplay.MaxSegments);
        var d = CurveDisplay.Of(Wire(big), 0, ShaperGrid.Default)!;
        Assert.InRange(d.Line.Count, 2, CurveDisplay.MaxSegments + 1);
        Assert.All(d.Rails, r => Assert.Equal(d.Line.Count, r.Count));
        Assert.Equal(200, d.Points.Count);
        Assert.Null(CurveDisplay.Of(new SelectionWire(SelectionShape.Cuboid, new CellBox(0, 0, 0, 1, 1, 1), 1, []), 1, ShaperGrid.Default));
        Assert.Equal("Curve · 1 point · 1 cells", CurveDisplay.LabelOf(1, false, 1));
        Assert.Equal("Curve · 3 points · loop", CurveDisplay.LabelOf(3, true, 0)); // not counted
    }

    // ---- the panel, Tab and help ----

    [Fact]
    public void The_area_card_has_a_Curve_tile_with_its_own_picture()
    {
        var area = ShaperJobs.ById("area")!;
        var curve = Assert.Single(area.Variants, v => v.Id == "area.curve");
        Assert.Equal(("sel", "curve", "sel.curve", JobKind.Action), (curve.Op, curve.Value, curve.Icon, curve.Kind));
        Assert.True(KilnShaper.Panel.PanelArt.HasGlyph("sel.curve"));
        Assert.True(area.Group("area").Count <= CardTileLayout.Whole); // the card shows every area tile, no More tile
    }

    [Fact]
    public void The_curve_sliders_follow_the_curve_and_send_a_few_times_a_second_while_dragged()
    {
        var sliders = new CurveSliders();
        sliders.Adopt(new CurveLook(false, 3.5, 6, 1), 0);
        Assert.Equal(3.5, sliders.Radius);
        Assert.Null(sliders.Due(0));
        sliders.Change("radius", 4, 1_000);
        sliders.Change("radius", 4, 1_010); // the same value again: nothing new
        Assert.Equal("4", sliders.Due(1_010)!.Get("radius"));
        sliders.Change("radius", 4.5, 1_050);
        Assert.Null(sliders.Due(1_100)); // too soon after the last send
        sliders.Adopt(new CurveLook(false, 4, 6, 1), 1_100); // the server's answer to the first send doesn't pull the slider back
        Assert.Equal(4.5, sliders.Radius);
        Assert.Null(sliders.Due(1_200)); // still under CurveSliders.IntervalMs
        Assert.Equal("4.5", sliders.Due(1_010 + CurveSliders.IntervalMs)!.Get("radius"));
        sliders.Adopt(new CurveLook(true, 4.5, 9, 2), 5_000);
        Assert.Equal((9d, 2d), (sliders.Width, sliders.Height));
        sliders.Change("width", 10, 5_000);
        sliders.Change("height", 3, 5_001);
        var both = sliders.Due(5_400)!;
        Assert.Equal(("10", "3"), (both.Get("width"), both.Get("height")));

        Assert.Equal(new CurveLook(true, CoreCurve.DefaultRadius, CoreCurve.DefaultWidth, CoreCurve.DefaultHeight), CurveLook.Of(null, "flat"));
        var wire = new CurveWire(1, true, 2, 8, 3, [(new CellPos(0, 0, 0), 100), (new CellPos(5, 0, 0), 100), (new CellPos(5, 0, 5), 100)]);
        Assert.Equal(new CurveLook(true, 2, 8, 3), CurveLook.Of(wire, "round"));
        Assert.Equal("3 points · a loop · 1,500 cells", CurveLook.Status(wire, 1500));
        Assert.Equal("3 points · a loop", CurveLook.Status(wire, 0)); // not counted
    }

    [Fact]
    public async Task Tab_offers_the_curve_words_and_help_explains_curves()
    {
        Assert.Equal(["clear", "cylinder", "curve"], CommandSuggestions.SelShapes("c"));
        Assert.Equal(["flat"], CommandSuggestions.SelOptions("F"));
        Assert.Equal(["keep"], CommandSuggestions.SelOptions("k"));
        Assert.Equal(["thicker", "thinner"], CommandSuggestions.CurveWords("th"));
        Assert.Contains("radius=", CommandSuggestions.CurveWords("r"));
        Assert.Contains("round", CommandSuggestions.CurveWords("r"));
        Assert.Contains("toggle", CommandSuggestions.CurveWords(""));

        var help = await f.Run("help", "curve");
        Assert.True(help.Ok, help.Text);
        string all = help.Text;
        for (int page = 2; page <= help.Data!.GetInt("pages", 1); page++) all += (await f.Run("help", "curve", $"{page}")).Text;
        Assert.Contains("/sh curve [add|undo", all);
        Assert.Contains("hold the button and sweep", all);
        Assert.DoesNotContain("spline", all, StringComparison.OrdinalIgnoreCase);
        var select = await f.Run("help", "select");
        Assert.Contains("/sh curve", select.Text);
    }
}
