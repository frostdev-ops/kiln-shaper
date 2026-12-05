using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using Xunit;

namespace KilnShaper.Tests;

public sealed class ClientTests
{
    private sealed class Hammer(bool active) : IShaperClientFeature
    {
        public bool YieldsPointer => active;
        public void Dispose() { }
    }

    private sealed class Plain : IShaperClientFeature
    {
        public void Dispose() { }
    }

    [Fact]
    public void Shaper_mode_leaves_the_mouse_buttons_to_the_game_while_the_props_hammer_is_active()
    {
        Assert.False(ShaperInput.Yielding([new Plain(), new Hammer(false)]));
        Assert.True(ShaperInput.Yielding([new Plain(), new Hammer(true)]));
        var hammer = ShaperInput.Options(yieldPointer: true, hotbar: false, _ => { }, _ => { }, _ => { });
        Assert.False(hammer.Pointer);
        Assert.True(hammer.Wheel);
        var normal = ShaperInput.Options(yieldPointer: false, hotbar: true, _ => { }, _ => { }, _ => { });
        Assert.True(normal.Pointer);
        Assert.DoesNotContain(ShaperInput.Left, normal.Keys);
        Assert.Contains(new KeyChord(ShaperInput.Z, KeyMods.Ctrl), normal.Chords);
        Assert.Empty(normal.HoldActions);
        Assert.Equal([GameAction.Dodge], ShaperInput.Options(false, true, _ => { }, _ => { }, _ => { }, holdEvade: true).HoldActions);
    }

    private sealed class Wheeler(bool takes, bool onlyVertical = false) : IShaperClientFeature
    {
        public List<(int Steps, bool Vertical)> Offered { get; } = [];
        public bool TryWheel(int steps, bool vertical)
        {
            Offered.Add((steps, vertical));
            return takes && (!onlyVertical || vertical);
        }
        public void Dispose() { }
    }

    private sealed class Broken : IShaperClientFeature
    {
        public bool TryWheel(int steps, bool vertical) => throw new InvalidOperationException("boom");
        public void Dispose() { }
    }

    [Fact]
    public void The_wheel_goes_to_features_first_and_Q_makes_it_vertical()
    {
        var plain = new Plain();
        var props = new Wheeler(takes: true, onlyVertical: true);
        var later = new Wheeler(takes: true);
        var failures = new List<Type>();
        // Q+wheel: the props feature takes it as vertical; the feature after it never sees it.
        Assert.Equal(WheelRoute.Feature, ShaperInput.RouteWheel([plain, new Broken(), props, later], 2, q: true, (t, _) => failures.Add(t)));
        Assert.Equal([(2, true)], props.Offered);
        Assert.Empty(later.Offered);
        Assert.Equal([typeof(Broken)], failures);
        // A plain wheel is offered as horizontal; the props feature declines, the next takes it.
        Assert.Equal(WheelRoute.Feature, ShaperInput.RouteWheel([props, later], -1, q: false, null));
        Assert.Equal((-1, false), props.Offered[^1]);
        Assert.Equal([(-1, false)], later.Offered);
        // Nobody takes it: Shaper's own handling, vertical when Q is held.
        Assert.Equal(WheelRoute.Own, ShaperInput.RouteWheel([plain, new Wheeler(false)], 1, q: false, null));
        Assert.Equal(WheelRoute.OwnVertical, ShaperInput.RouteWheel([plain, new Wheeler(false)], 1, q: true, null));
        Assert.Equal(WheelRoute.OwnVertical, ShaperInput.RouteWheel([], 3, q: true, null));
    }

    private sealed class Brush(double rate, bool secondary = false) : IShaperTool
    {
        public List<ShaperToolClick> Primaries { get; } = [];
        public List<ShaperToolClick> Secondaries { get; } = [];
        public string Name => "Brush: Add";
        public string ClickHint => "add ground";
        public double RepeatPerSecond => rate;
        public void Primary(ShaperToolClick click) => Primaries.Add(click);
        public bool Secondary(ShaperToolClick click)
        {
            Secondaries.Add(click);
            return secondary;
        }
    }

    private sealed class Arming(IShaperTool? tool) : IShaperClientFeature
    {
        public IShaperTool? ArmedTool => tool;
        public void Dispose() { }
    }

    private static ShaperToolClick At(int x) => new(new CellPos(x, 0, 0), false, KeyMods.None, false);

    [Fact]
    public void Without_an_armed_tool_clicks_set_the_corners()
    {
        var corners = new List<string>();
        var router = new ShaperClickRouter(() => null, corners.Add, _ => { });
        router.Press(ShaperInput.Left, At(1), 0, 20);
        router.Press(ShaperInput.Right, At(2), 0, 20);
        Assert.Equal(["pos1", "pos2"], corners);
        Assert.False(router.Holding);
    }

    [Fact]
    public void An_armed_tool_gets_the_clicks_and_a_held_brush_repeats_at_the_stroke_rate()
    {
        var brush = new Brush(rate: 50);
        IShaperTool? armed = brush;
        var corners = new List<string>();
        var router = new ShaperClickRouter(() => armed, corners.Add, _ => { });
        router.Press(ShaperInput.Left, At(1), now: 1000, strokesPerSecond: 10); // the grant caps 50/s to 10/s
        Assert.Single(brush.Primaries);
        Assert.False(brush.Primaries[0].Repeat);
        Assert.Empty(corners);
        int x = 2;
        ShaperToolClick? Next() => At(x++);
        router.Tick(1050, stillDown: true, Next); // too soon
        Assert.Single(brush.Primaries);
        router.Tick(1100, stillDown: true, Next);
        router.Tick(1150, stillDown: true, Next);
        router.Tick(1200, stillDown: true, Next);
        Assert.Equal(3, brush.Primaries.Count);
        Assert.True(brush.Primaries[^1].Repeat);
        router.Release(ShaperInput.Left);
        router.Tick(1400, stillDown: true, Next);
        Assert.Equal(3, brush.Primaries.Count);

        // Held again, then the tool is put away (Esc or the Select tool): the repeats stop.
        router.Press(ShaperInput.Left, At(9), 2000, 0);
        armed = null;
        router.Tick(2100, stillDown: true, Next);
        Assert.Equal(4, brush.Primaries.Count);
        Assert.False(router.Holding);
        // The button let go without a release event: stops too.
        armed = brush;
        router.Press(ShaperInput.Left, At(9), 3000, 0);
        router.Tick(3100, stillDown: false, Next);
        Assert.False(router.Holding);
    }

    [Fact]
    public void Right_click_goes_to_the_tool_or_falls_back_to_corner_two()
    {
        var corners = new List<string>();
        var said = new List<string>();
        var stamp = new Brush(rate: 0, secondary: true);
        var router = new ShaperClickRouter(() => stamp, corners.Add, said.Add);
        router.Press(ShaperInput.Right, At(4), 0, 0);
        Assert.Single(stamp.Secondaries);
        Assert.Empty(corners);
        router.Press(ShaperInput.Left, At(4), 0, 0);
        Assert.False(router.Holding); // a one-shot tool does not repeat
        var plain = new Brush(rate: 0, secondary: false);
        new ShaperClickRouter(() => plain, corners.Add, said.Add).Press(ShaperInput.Right, At(5), 0, 0);
        Assert.Equal(["pos2"], corners);
        new ShaperClickRouter(() => plain, corners.Add, said.Add).Press(ShaperInput.Left, null, 0, 0);
        Assert.Equal(["Aim at a spot first."], said);
    }

    [Fact]
    public void The_panel_s_tool_comes_first_then_a_feature_s()
    {
        var a = new Brush(1);
        var b = new Brush(2);
        Assert.Same(b, ShaperClickRouter.Armed(null, [new Plain(), new Arming(null), new Arming(b)], null));
        Assert.Null(ShaperClickRouter.Armed(null, [new Plain()], null));
        Assert.Same(a, ShaperClickRouter.Armed(new ArmedPanel(a), [new Arming(b)], null));
        Assert.Same(b, ShaperClickRouter.Armed(new ArmedPanel(null), [new Arming(b)], null));
    }

    [Fact]
    public void Esc_peels_one_layer_at_a_time()
    {
        Assert.Equal(EscapeStep.Disarm, ShaperClickRouter.Escape(true, true, true, true));
        Assert.Equal(EscapeStep.DropPreview, ShaperClickRouter.Escape(false, true, true, true));
        Assert.Equal(EscapeStep.ClosePanel, ShaperClickRouter.Escape(false, false, true, true));
        Assert.Equal(EscapeStep.ClearSelection, ShaperClickRouter.Escape(false, false, false, true));
        Assert.Equal(EscapeStep.None, ShaperClickRouter.Escape(false, false, false, false));   // panel-fix: nothing left, Esc is the game's
        Assert.Contains(ShaperInput.Escape, ShaperInput.Options(false, false, _ => { }, _ => { }, _ => { }).Keys);
    }

    [Fact]
    public void The_HUD_names_the_armed_tool_and_its_click()
    {
        var empty = new ShaperSelectionState(0, null, null, null, 0);
        Assert.Contains("Left click: corner 1", ShaperHud.Line(empty, false, true, true, ShaperGrid.Default, null));
        var line = ShaperHud.Line(empty, false, true, true, ShaperGrid.Default, null, "Brush: Add: add ground");
        Assert.Contains("Brush: Add: add ground · Esc: put it away", line);
        Assert.DoesNotContain("corner", line);
    }

    [Fact]
    public void Delete_cut_and_paste_stage_a_preview_while_undo_redo_and_copy_go_at_once()
    {
        var delete = ShaperHotkeys.Map(ShaperInput.Delete, KeyMods.None);
        Assert.Equal((HotkeyKind.Stage, "set", "0"), (delete.Kind, delete.Op, delete.Parameters["material"]));
        Assert.Equal((HotkeyKind.Stage, "cut"), (ShaperHotkeys.Map(ShaperInput.X, KeyMods.Ctrl).Kind, ShaperHotkeys.Map(ShaperInput.X, KeyMods.Ctrl).Op));
        Assert.Equal(HotkeyKind.Stage, ShaperHotkeys.Map(ShaperInput.V, KeyMods.Ctrl).Kind);
        var undo = ShaperHotkeys.Map(ShaperInput.Z, KeyMods.Ctrl);
        Assert.Equal((HotkeyKind.Immediate, "undo", true), (undo.Kind, undo.Op, undo.ToastResult));
        var redo = ShaperHotkeys.Map(ShaperInput.Y, KeyMods.Ctrl);
        Assert.Equal((HotkeyKind.Immediate, "redo", true), (redo.Kind, redo.Op, redo.ToastResult));
        var copy = ShaperHotkeys.Map(ShaperInput.C, KeyMods.Ctrl);
        Assert.Equal((HotkeyKind.Immediate, "copy"), (copy.Kind, copy.Op));
        Assert.Equal(HotkeyKind.None, ShaperHotkeys.Map(ShaperInput.Z, KeyMods.None).Kind); // Z alone stays the game's
    }

    private static readonly SelectionWire Box = new(SelectionShape.Cuboid, new CellBox(0, 0, 0, 2, 2, 2), 1, []);

    [Fact]
    public void A_staged_hotkey_goes_to_the_panel_first()
    {
        var sent = new List<(string Op, RequestFlags Flags)>();
        var stager = new HotkeyStager((op, _, flags, _, _) => { sent.Add((op, flags)); return 1; });
        Panel.PanelDraft? staged = null;
        var key = ShaperHotkeys.Map(ShaperInput.Delete, KeyMods.None);
        Assert.True(ShaperHotkeys.Stage(key, Box, temporary: true, seed: 9, d => { staged = d; return true; }, stager, out bool viaPanel));
        Assert.True(viaPanel);
        Assert.Equal(("set", true, 9UL, "0"), (staged!.Operation, staged.Temporary, staged.Seed, staged.Parameters!["material"]));
        Assert.Empty(sent); // nothing went to the server directly
        Assert.False(ShaperHotkeys.Stage(key, null, false, 9, _ => true, stager, out _)); // nothing selected
    }

    [Fact]
    public void Without_a_panel_a_staged_hotkey_previews_then_Enter_applies_the_same_request()
    {
        var sent = new List<(string Op, ShaperArgs Args, RequestFlags Flags, SelectionWire? Sel, long Seed)>();
        uint id = 0;
        var stager = new HotkeyStager((op, args, flags, sel, seed) => { sent.Add((op, args, flags, sel, seed)); return ++id; });
        var key = ShaperHotkeys.Map(ShaperInput.Delete, KeyMods.None);
        Assert.True(ShaperHotkeys.Stage(key, Box, false, 42, _ => false, stager, out bool viaPanel));
        Assert.False(viaPanel);
        Assert.Equal(("set", RequestFlags.Preview, Box, 42L), (sent[0].Op, sent[0].Flags, sent[0].Sel, sent[0].Seed));
        Assert.Equal("0", sent[0].Args.Get("material"));
        Assert.Equal(0u, stager.Apply()); // Enter before the preview came back does nothing
        stager.Answer(99, true);           // someone else's answer
        Assert.False(stager.Ready);
        stager.Answer(1, true);
        Assert.True(stager.Ready);
        Assert.Equal(2u, stager.Apply());
        Assert.Equal(("set", RequestFlags.None, Box, 42L), (sent[1].Op, sent[1].Flags, sent[1].Sel, sent[1].Seed));
        Assert.False(stager.HasPreview);
        // A refused preview is dropped; Esc drops a waiting one.
        stager.Stage("cut", new ShaperArgs(), Box, 1);
        stager.Answer(3, false);
        Assert.False(stager.HasPreview);
        stager.Stage("cut", new ShaperArgs(), Box, 1);
        Assert.True(stager.Drop());
        Assert.Equal(0u, stager.Apply());
    }

    private sealed class ArmedPanel(IShaperTool? tool) : IShaperPanel
    {
        public bool IsOpen => false;
        public IShaperTool? ArmedTool => tool;
        public void Start() { }
        public void SetLibraryDirectory(string path) { }
        public void Tick() { }
        public void Toggle() { }
        public void Apply() { }
        public void Drop() { }
        public void Dispose() { }
    }

    [Fact]
    public void The_grid_maps_metres_to_cells_and_back()
    {
        var g = new ShaperGrid(0.5, new WorldPosition(1, 0, -2));
        Assert.Equal(new CellPos(-2, 3, 4), g.CellOf(new WorldPosition(0.1, 1.6, 0.2)));
        Assert.Equal(new WorldPosition(0, 1.5, 0), g.CornerOf(new CellPos(-2, 3, 4)));
        Assert.Equal(new WorldPosition(0.25, 1.75, 0.25), g.CenterOf(new CellPos(-2, 3, 4)));
        var (min, max) = g.Corners(new CellBox(0, 0, 0, 2, 2, 2));
        Assert.Equal((new WorldPosition(1, 0, -2), new WorldPosition(2, 1, -1)), (min, max));
    }

    [Fact]
    public void The_air_point_is_on_the_camera_ray_within_2_to_64_metres()
    {
        var p = ShaperAim.AirPoint(new WorldPosition(0, 10, 0), new Vector3(0, 0, 2), 8);
        Assert.Equal(new WorldPosition(0, 10, 8), p);
        Assert.Equal(new WorldPosition(0, 10, 64), ShaperAim.AirPoint(new WorldPosition(0, 10, 0), Vector3.UnitZ, 500));
        Assert.Equal(new WorldPosition(0, 10, 2), ShaperAim.AirPoint(new WorldPosition(0, 10, 0), Vector3.UnitZ, 0));
        Assert.Equal(9, ShaperAim.Wheel(8, 1));
        Assert.Equal(20, ShaperAim.Wheel(16, 2));
        Assert.Equal(2, ShaperAim.Wheel(3, -5));
    }

    [Fact]
    public void A_hit_picks_the_cell_or_the_one_in_front_of_its_face()
    {
        var g = ShaperGrid.Default;
        var hit = new WorldPosition(1.0, 2.49, 1.0); // just inside the top of cell y=4
        Assert.Equal(new CellPos(2, 4, 2), ShaperAim.HitCell(g, hit, Vector3.UnitY, faceSide: false));
        Assert.Equal(new CellPos(2, 5, 2), ShaperAim.HitCell(g, hit, Vector3.UnitY, faceSide: true));
    }

    [Fact]
    public void The_hud_line_says_what_is_selected_and_what_the_next_click_does()
    {
        var g = ShaperGrid.Default;
        var none = new ShaperSelectionState(0, null, null, null, 0);
        Assert.Contains("nothing selected · Left click: corner 1", ShaperHud.Line(none, false, true, true, g, null));
        var wire = new SelectionWire(SelectionShape.Cuboid, new CellBox(0, 0, 0, 4, 2, 6), 1, []);
        var both = new ShaperSelectionState(3, wire, new CellPos(0, 0, 0), new CellPos(3, 1, 5), 48);
        var line = ShaperHud.Line(both, true, true, true, g, 12);
        Assert.Contains("Box 4 × 2 × 6 cells (2 × 1 × 3 m) · 48 cells", line);
        Assert.Contains("aim 12 m", line);
        Assert.EndsWith("Temporary", line);
        Assert.Contains("waiting for the server", ShaperHud.Line(both, false, false, true, g, null));
    }

    [Fact]
    public void Payload_parts_join_in_order_and_bad_parts_drop_the_payload()
    {
        var data = Enumerable.Range(0, 150).Select(i => (byte)i).ToArray();
        var parts = ChunkJoiner.Split(4, data, 64);
        Assert.Equal(3, parts.Count);
        var j = new ChunkJoiner();
        Assert.Null(j.Add(parts[0], out _));
        Assert.Null(j.Add(parts[1], out _));
        Assert.Equal(data, j.Add(parts[2], out var err));
        Assert.Null(err);
        Assert.Null(j.Add(parts[0], out _));
        Assert.Null(j.Add(parts[2], out err)); // skipped part 1
        Assert.NotNull(err);
        Assert.Equal(0, j.Pending);
        Assert.Null(new ChunkJoiner(100).Add(parts[0], out err));
        Assert.NotNull(err);
    }
}
