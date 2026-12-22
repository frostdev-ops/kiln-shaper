using System.Numerics;
using System.Reflection;
using Kiln;
using KilnHarness = Kiln.TestKit.KilnHarness;
using KilnShaper.Client;
using KilnShaper.Ops;
using KilnShaper.Panel;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Tools;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>ui-target: what the world shows at the aim for each tool (owner 12-20: "when brushing the gold box needs to not be
/// there"), the footprint maths, the follow easing and the crosshair ring's rules.</summary>
[Collection(HeldBrushCollection.Name)]
public sealed class AimTargetingTests : IDisposable
{
    public AimTargetingTests() => HeldBrush.Reset();
    public void Dispose() => HeldBrush.Reset();

    private static readonly ShaperGrid Grid = ShaperGrid.Default;

    private static readonly AimRay Ray = new(new WorldPosition(1, 2, 3), Vector3.UnitZ, Solid: new CellPos(4, 4, 6), Outside: new CellPos(4, 5, 6));

    // Every way a target can come: the crosshair on the ground (with and without its ray), a prop, the air, plan view.
    private static IEnumerable<ShaperTarget> Targets() =>
    [
        new(new CellPos(4, 5, 6), false, Ray) { SolidCell = new CellPos(4, 4, 6) },
        new(new CellPos(4, 5, 6), false, null),
        new(new CellPos(4, 5, 6), false, Ray, ShaperTargetKind.Entity),
        new(new CellPos(4, 9, 20), true, Ray with { Solid = null, Outside = null }, ShaperTargetKind.Air),
        new(new CellPos(4, 5, 6), false, Ray, DrawsOwnMarker: false),
    ];

    // ---- 1. no aim box while a brush has the clicks ----

    [Fact]
    public void A_brush_never_shows_the_aimed_cell_box_whatever_the_target()
    {
        foreach (var target in Targets())
            foreach (bool oneCorner in new[] { false, true })
            {
                var marker = AimRules.Marker(AimToolKind.Brush, target, oneCorner, sampling: false, ownMarker: false);
                Assert.Equal(AimMarker.BrushFootprint, marker);
                Assert.False(AimRules.OutlinesAimCell(marker));
            }
    }

    [Fact]
    public void A_brush_armed_from_the_panel_has_the_clicks_as_a_brush_not_an_aim_box()
    {
        Client((client, panel) =>
        {
            var draft = new PanelDraft("brush", Parameters: new Dictionary<string, string> { ["kind"] = "dig", ["radius"] = "6", ["strength"] = "0.5" });
            panel.Tool = PanelBrushTools.Create(client, draft, null, () => 0, null);
            SetMode(client, true);
            client.PublishAim();
            var state = client.AimTool;
            Assert.Equal(AimToolKind.Brush, state.Kind);
            Assert.Equal(new BrushLook("dig", 6, .5, "none", 0, 0), state.Brush);
            foreach (var target in Targets())
                Assert.False(AimRules.OutlinesAimCell(AimRules.Marker(state.Kind, target, false, false, false)));
        });
    }

    [Fact]
    public void The_Shaper_Brush_in_hand_has_the_clicks_as_a_brush_even_while_its_hologram_is_hidden()
    {
        Client((client, _) =>
        {
            // Mid-stroke: the hologram hides (HologramShowing false) and the old rule drew the gold box again.
            HeldBrush.Set(active: true, dabbing: true, new BrushPreset("add", 3, 1, "smooth", Pattern: "9:2,12:1"), lift: 2, aim: null, stroke: 1);
            Assert.False(HeldBrush.HologramShowing);
            client.PublishAim();
            var state = client.AimTool;
            Assert.Equal(AimToolKind.Brush, state.Kind);
            Assert.Equal(new BrushLook("add", 3, 1, "smooth", 9, 2), state.Brush);
            Assert.Equal(AimMarker.BrushFootprint, AimRules.Marker(state.Kind, Targets().First(), false, false, false));
        });
    }

    [Fact]
    public void Corners_show_a_small_dot_then_a_ghost_from_the_first_corner()
    {
        var ground = Targets().First();
        Assert.Equal(AimMarker.AimDot, AimRules.Marker(AimToolKind.Corners, ground, oneCorner: false, false, false));
        Assert.Equal(AimMarker.CornerGhost, AimRules.Marker(AimToolKind.Corners, ground, oneCorner: true, false, false));
        Assert.True(AimRules.OneCorner(new ShaperSelectionState(1, null, new CellPos(0, 0, 0), null, 0), null, 0.5));
        Assert.False(AimRules.OneCorner(new ShaperSelectionState(1, null, new CellPos(0, 0, 0), new CellPos(1, 1, 1), 8), null, 0.5));
        Assert.Equal(AimMarker.AimedGhost, AimRules.Marker(AimToolKind.Aimed, ground, false, false, false));
        Assert.Equal(AimMarker.ToolDot, AimRules.Marker(AimToolKind.Props, ground, false, false, false));
        Assert.Equal(AimMarker.SampleReticle, AimRules.Marker(AimToolKind.Brush, ground, false, sampling: true, false));
        Assert.Equal(AimMarker.None, AimRules.Marker(AimToolKind.Corners, ground, false, false, ownMarker: true));
        Assert.Equal(AimMarker.None, AimRules.Marker(AimToolKind.Corners, ShaperTarget.Unavailable("over a window"), false, false, false));
        Assert.Equal(AimMarker.None, AimRules.Marker(AimToolKind.None, ground, false, false, false));
    }

    [Fact]
    public void Tools_are_classified_by_what_has_the_clicks()
    {
        var session = new PanelSessionTests.Session();
        var brush = new BrushDabTool(session, new PanelDraft("brush"));
        var curve = new CurveTool(session);
        Assert.Equal(AimToolKind.Brush, AimRules.Classify(modeOn: false, heldBrush: true, wandHeld: true, null, null));
        Assert.Equal(AimToolKind.Corners, AimRules.Classify(false, false, wandHeld: true, null, null));
        Assert.Equal(AimToolKind.Curve, AimRules.Classify(false, false, wandHeld: true, null, curve));
        Assert.Equal(AimToolKind.None, AimRules.Classify(false, false, false, brush, null));
        Assert.Equal(AimToolKind.Corners, AimRules.Classify(modeOn: true, false, false, null, null));
        Assert.Equal(AimToolKind.Brush, AimRules.Classify(true, false, false, brush, null));
        Assert.Equal(AimToolKind.Curve, AimRules.Classify(true, false, false, curve, null));
    }

    [Fact]
    public void The_panel_brush_look_follows_the_wheel()
    {
        var tool = new BrushDabTool(new PanelSessionTests.Session(), new PanelDraft("brush", Parameters: new Dictionary<string, string> { ["radius"] = "4" }));
        var before = ((IAimLookTool)tool).AimLook;
        Assert.Equal(new BrushLook("add", 4, 1, "none", 0, 0), before.Brush);
        Assert.Equal(before, ((IAimLookTool)tool).AimLook); // no wheel: the same look
        tool.TryWheel(2, KeyMods.Shift, vertical: false);
        tool.TryWheel(1, KeyMods.None, vertical: true);
        var after = ((IAimLookTool)tool).AimLook.Brush!.Value;
        Assert.Equal(6, after.Size);
        Assert.Equal(1, after.Lift);
    }

    // ---- 2. footprint maths ----

    [Fact]
    public void Brush_colours_by_action_and_paint_takes_the_material_swatch()
    {
        Assert.Equal(TargetLook.BrushAdd, new BrushLook("add", 4, 1, "none", 0, 0).Colour);
        Assert.Equal(TargetLook.BrushDig, new BrushLook("dig", 4, 1, "none", 0, 0).Colour);
        Assert.Equal(TargetLook.BrushNeutral, new BrushLook("smooth", 4, 1, "none", 0, 0).Colour);
        Assert.Equal(TargetLook.BrushNeutral, new BrushLook("flatten", 4, 1, "none", 0, 0).Colour);
        var swatch = TerrainSampleHud.SwatchFor(9);
        var paint = new BrushLook("paint", 4, 1, "none", 9, 0).Colour;
        Assert.Equal((swatch.R, swatch.G, swatch.B), (paint.R, paint.G, paint.B));
        Assert.True(new BrushLook("add", 4, 1, "none", 0, 0).Core > new BrushLook("add", 4, 1, "linear", 0, 0).Core);
        Assert.True(new BrushLook("add", 4, 1, "linear", 0, 0).Core > new BrushLook("add", 4, 1, "smooth", 0, 0).Core);
        Assert.Equal(9, BrushLook.FirstMaterial("9:2,12:1"));
        Assert.Equal(0, BrushLook.FirstMaterial("none"));
        var look = BrushLook.Of(new Dictionary<string, string> { ["kind"] = "paint", ["size"] = "5", ["edge"] = "soft", ["material"] = "12" }, 0);
        Assert.Equal(new BrushLook("paint", 5, 1, "smooth", 12, 0), look);
    }

    [Fact]
    public void The_footprint_sits_on_the_surface_over_the_landing_cell_and_rises_with_the_lift()
    {
        var target = Targets().First();
        var add = BrushFootprint.Place(target, Grid, new BrushLook("add", 4, 1, "none", 0, 0), Vector3.UnitY, null, out bool on, out var surface);
        Assert.True(on);
        Assert.Equal(Grid.CornerOf(new CellPos(4, 5, 6)).Y, surface.Y, 9); // the top face of the solid cell
        Assert.Equal(Grid.CenterOf(new CellPos(4, 5, 6)).X, add.X, 9);
        Assert.Equal(surface.Y, add.Y, 9);
        var lifted = BrushFootprint.Place(target, Grid, new BrushLook("dig", 4, 1, "none", 0, 3), Vector3.UnitY, null, out _, out _);
        Assert.Equal(surface.Y + 3 * Grid.CellSize, lifted.Y, 9);
        BrushFootprint.Place(Targets().ElementAt(3), Grid, new BrushLook("add", 4, 1, "none", 0, 0), Vector3.UnitY, null, out bool inAir, out _);
        Assert.False(inAir); // dashed: no surface in reach
        Assert.Equal(2.0, BrushFootprint.Radius(4, Grid), 9);
        Assert.Equal(Grid.CellSize / 2, BrushFootprint.Radius(0, Grid), 9);
        Assert.InRange(BrushFootprint.Segments(.1), TargetLook.MinSegments, TargetLook.MinSegments);
        Assert.InRange(BrushFootprint.Segments(1000), TargetLook.MaxSegments, TargetLook.MaxSegments);
    }

    [Fact]
    public void The_size_label_says_the_width_the_strip_says_and_the_strength()
    {
        Assert.Equal("9 across · 60%", BrushFootprint.Label(new BrushLook("add", 4, .6, "none", 0, 0)));
        Assert.Equal("5 across · 100%", BrushFootprint.Label(new BrushLook("add", 2.5, 1, "none", 0, 0)));
    }

    [Fact]
    public void Aimed_footprints_are_the_boxes_the_panel_tool_sends()
    {
        var at = new CellPos(10, 20, 30);
        var sphere = AimShape.Of("sphere", new Dictionary<string, string> { ["radius"] = "3" }, 0);
        Assert.Equal(new CellBox(7, 17, 27, 7, 7, 7), sphere.Box(at));
        var cyl = AimShape.Of("cyl", new Dictionary<string, string> { ["radius"] = "2", ["height"] = "5" }, 2);
        Assert.Equal(new CellBox(8, 22, 28, 5, 5, 5), cyl.Box(at));
        var cube = AimShape.Of("clearcube", new Dictionary<string, string> { ["size"] = "4" }, 0);
        Assert.Equal(ClearCubeOperation.CubeBox(at, 4, 4, false), cube.Box(at));
        var paste = AimShape.Of("paste", null, -1);
        Assert.Null(paste.Box(at));
        Assert.Equal(new CellPos(10, 19, 30), paste.Lifted(at));
        Assert.Null(AimShape.Of("sphere", null, 0).Box(new CellPos(int.MaxValue, 0, 0))); // past the cell range: no box
    }

    // ---- easing: time-based, no jitter ----

    [Fact]
    public void The_ghost_follows_the_aim_by_time_not_by_frames()
    {
        Assert.Equal(10, Follow.Step(0, 10, 16, tauMs: 0));
        Assert.Equal(0, Follow.Step(0, 10, 0, tauMs: 50));
        Assert.Equal(10 * (1 - Math.Exp(-1)), Follow.Step(0, 10, 50, 50), 9);
        Assert.Equal(100, Follow.Step(0, 100, 1, 50, jump: 24)); // far away: jump, don't glide across the world
        Assert.Equal(10, Follow.Step(9.9995, 10, 1, 50)); // settles exactly: no sub-millimetre shimmer

        // Two frame rates over the same 60 ms end in the same place.
        var a = new EasedBox();
        var b = new EasedBox();
        WorldPosition from = new(0, 0, 0), to = new(4, 0, 0);
        a.Update(from, from, 1000, 50); b.Update(from, from, 1000, 50);
        for (long t = 1010; t <= 1060; t += 10) a.Update(to, to, t, 50);
        var slow = b.Update(to, to, 1060, 50);
        Assert.Equal(slow.Min.X, a.Update(to, to, 1060, 50).Min.X, 9);
        Assert.InRange(slow.Min.X, 2.5, 3.0);
        for (long t = 1070; t < 1500; t += 16) a.Update(to, to, t, 50);
        Assert.True(a.Settled(to, to));
        Assert.Equal(to, new EasedBox().Update(to, to, 5, 50).Min); // the first frame lands at once
    }

    [Fact]
    public void Corners_and_new_areas_pulse_once_and_joining_a_world_never_does()
    {
        var m = new SelectionMoments();
        var wire = new SelectionWire(SelectionShape.Cuboid, new CellBox(0, 0, 0, 2, 2, 2), 1, []);
        m.Observe(new ShaperSelectionState(1, wire, new CellPos(0, 0, 0), new CellPos(1, 1, 1), 8), 100);
        Assert.Equal((0L, 0L, 0L), (m.Pos1At, m.Pos2At, m.SweepAt));
        m.Observe(new ShaperSelectionState(2, wire, new CellPos(0, 0, 0), new CellPos(1, 1, 1), 8), 200);
        Assert.Equal(0L, m.SweepAt); // same area: no sweep
        m.Observe(new ShaperSelectionState(3, null, new CellPos(5, 0, 0), null, 0), 300);
        Assert.Equal(300L, m.Pos1At);
        Assert.Equal(0L, m.Pos2At);
        var bigger = wire with { Bounds = new CellBox(0, 0, 0, 6, 1, 2) };
        m.Observe(new ShaperSelectionState(4, bigger, new CellPos(5, 0, 0), new CellPos(0, 0, 1), 12), 400);
        Assert.Equal((300L, 400L, 400L), (m.Pos1At, m.Pos2At, m.SweepAt));
    }

    // ---- crosshair ring ----

    [Fact]
    public void The_crosshair_ring_tells_a_target_from_nothing_and_answers_a_press()
    {
        Assert.Equal(CrossState.Unavailable, CrosshairLook.For(null));
        Assert.Equal(CrossState.Unavailable, CrosshairLook.For(ShaperTarget.Unavailable("over a window")));
        Assert.Equal(CrossState.Nothing, CrosshairLook.For(Targets().ElementAt(3)));
        Assert.Equal(CrossState.Valid, CrosshairLook.For(Targets().First()));
        Assert.True(CrosshairLook.Rest(CrossState.Valid).Radius < CrosshairLook.Rest(CrossState.Nothing).Radius);
        Assert.Equal(TargetLook.Gold, CrosshairLook.Rest(CrossState.Valid).Colour);
        Assert.Equal(TargetLook.Warm, CrosshairLook.Rest(CrossState.Unavailable).Colour);
        Assert.Equal(0, CrosshairLook.Press(1000, 0));
        Assert.Equal(0, CrosshairLook.Press(999, 1000));
        Assert.Equal(1, CrosshairLook.Press(1000 + ShaperUiMotion.PressMs, 1000), 3);
        Assert.Equal(0, CrosshairLook.Press(1000 + ShaperUiMotion.PulseMs, 1000), 3);
    }

    [Fact]
    public void The_crosshair_colour_arrives_exactly_at_any_frame_rate()
    {
        foreach (long frame in new long[] { 4, 7, 16, 33 })
        {
            var colour = new EasedColour(TargetLook.Muted);
            colour.Update(TargetLook.Muted, 1000, TargetLook.CrossTauMs);
            Color now = default;
            for (long t = 1000 + frame; t <= 2000; t += frame) now = colour.Update(TargetLook.Gold, t, TargetLook.CrossTauMs);
            Assert.Equal(TargetLook.Gold, now);
        }
        var first = new EasedColour(TargetLook.Ember);
        Assert.Equal(TargetLook.Warm, first.Update(TargetLook.Warm, 500, TargetLook.CrossTauMs)); // the first frame lands at once
        var half = new EasedColour(TargetLook.Muted);
        half.Update(TargetLook.Muted, 1000, TargetLook.CrossTauMs);
        var mid = half.Update(TargetLook.Gold, 1000 + (long)TargetLook.CrossTauMs, TargetLook.CrossTauMs);
        Assert.InRange(mid.R, TargetLook.Muted.R + 1, TargetLook.Gold.R - 1); // eases, doesn't jump
    }

    // ---- moments from the client ----

    [Fact]
    public void A_dab_marks_the_footprint_pulse_but_previews_set_ups_and_stroke_ends_do_not()
    {
        Client((client, _) =>
        {
            var field = typeof(ShaperClient).GetField("lastDabAt", BindingFlags.Instance | BindingFlags.NonPublic)!;
            client.Send("brush", new ShaperArgs().Set(BrushAim.RayKey, "0,0,0;0,0,1"), RequestFlags.Preview);
            client.Send("brush", new ShaperArgs().Set(BrushAim.EndKey, "1"));
            client.Send("brush", new ShaperArgs().Set(BrushPreset.SetKey, BrushPreset.Sync));
            Assert.Equal(0L, (long)field.GetValue(client)!);
            client.Send("brush", new ShaperArgs().Set(BrushAim.RayKey, "0,0,0;0,0,1"));
            Assert.True((long)field.GetValue(client)! > 0);
        });
    }

    [Fact]
    public void A_prop_the_keys_cannot_use_is_highlighted_warm()
    {
        var look = new Props.PropLook(7, "Barrel", null, new WorldPosition(1, 2, 3), Quaternion.Identity, 1, 0);
        Assert.Equal(TargetLook.Warm, Props.PropsClientRuntime.LookColour(look));
    }

    // ---- rig ----

    private sealed class Transport : IShaperTransport
    {
        public bool CanSend => true;
        public void Hello(ShaperHello hello) { }
        public void Request(ShaperRequest request) { }
        public void Cancel(uint id) { }
    }

    private sealed class Panel : IShaperPanel
    {
        public IShaperTool? Tool { get; set; }
        public bool IsOpen => false;
        public IShaperTool? ArmedTool => Tool;
        public void Start() { }
        public void SetLibraryDirectory(string path) { }
        public void Tick() { }
        public void Toggle() { }
        public void Apply() { }
        public void Drop() { }
        public void Dispose() { }
    }

    private static void SetMode(ShaperClient client, bool on) =>
        typeof(ShaperClient).GetField("modeOn", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(client, on);

    private static void Client(Action<ShaperClient, Panel> test)
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var panel = new Panel();
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "aim-targeting-" + Guid.NewGuid().ToString("N")[..8]);
            using var client = new ShaperClient(null!, new Transport(), config) { TestPanel = panel, Say = _ => { }, Post = a => a() };
            test(client, panel);
            SetMode(client, false);
        });
    }
}
