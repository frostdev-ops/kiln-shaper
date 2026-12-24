using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.PlanView;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>What is drawn over the overhead picture: it lands where the camera that is really drawn puts it, tools show their own
/// ghost there, words fit, and a frame costs next to nothing.</summary>
public sealed partial class PlanViewTests
{
    private static readonly Vector2 Hd = new(1920, 1080);

    private static CameraVisualSnapshot Overhead(WorldPosition eye, WorldPosition focus, float fov = 60, float near = .1f, float far = 500) =>
        new(CameraPose.LookAt(eye, focus, Vector3.UnitY), fov, 16f / 9f, near, far, 10, 10, 1, TimeSpan.FromMilliseconds(2));

    private static WorldCanvas CanvasOf(IPlanDrawSink sink, CameraVisualSnapshot view) => new(sink, ViewLens.Of(view, PlanViewport.Full(Hd.X, Hd.Y)), 1);

    /// <summary>A tool that only says how its aim looks.</summary>
    private sealed class LookTool(AimToolState look) : IShaperTool, IAimLookTool
    {
        public string Name => "look";
        public string ClickHint => "look";
        public AimToolState AimLook => look;
        public void Primary(ShaperToolClick click) { }
    }

    private sealed class SilentSink : IPlanDrawSink
    {
        public int Calls;
        public void Line(Vector2 a, Vector2 b, Color color, float thickness = 1.5f) => Calls++;
        public void Rect(float x0, float y0, float x1, float y1, Color color, float thickness = 1.5f, float rounding = 0) => Calls++;
        public void FillRect(float x0, float y0, float x1, float y1, Color color, float rounding = 0) => Calls++;
        public void FillPolygon(ReadOnlySpan<Vector2> points, Color color) => Calls++;
        public void Circle(float x, float y, float radius, Color color, float thickness = 1.5f, int segments = 24) => Calls++;
        public void FillCircle(float x, float y, float radius, Color color, int segments = 20) => Calls++;
        public void Text(float x, float y, string text, Color color, float size, TextAlign align = TextAlign.Left, TextStyle style = TextStyle.Shadow, bool middle = false) => Calls++;
        public float MeasureTextWidth(string text, float size) => RingTextFont.Width(text, size);
    }

    private static void Near(Vector2 expected, Vector2 actual, float within = .05f) =>
        Assert.True(Vector2.Distance(expected, actual) <= within, $"expected {expected}, got {actual}");

    [Theory]
    [InlineData(ShaperFace.Up, 0, 2.1, 0)]
    [InlineData(ShaperFace.West, -2.6, .25, 0)]
    [InlineData(ShaperFace.North, 0, .25, 3.6)]
    public void The_side_the_wheel_moves_is_lit_and_an_arrow_points_the_way(ShaperFace side, double x, double y, double z)
    {
        var sink = new RecordingDrawSink();
        var world = CanvasOf(sink, Overhead(new(-14, 30, 20), new(0, 0, 0)));
        // A flat area, 4 m by 6 m and half a metre high.
        var tip = new AimDrawer().WheelSide(world, new(-2, 0, -3), new(2, .5, 3), side);
        Assert.Equal((x, y, z), (Math.Round(tip.X, 3), Math.Round(tip.Y, 3), Math.Round(tip.Z, 3)));
        Assert.Equal(TargetLook.WheelSideFill, Assert.Single(sink.Polygons).Color);
        Assert.True(world.ToScreen(tip, out var at));
        Assert.Contains(sink.Lines, l => Vector2.Distance(l.B, at) < .01f || Vector2.Distance(l.A, at) < .01f);
        Assert.Equal(9, sink.Lines.Count);
    }

    [Theory]
    [InlineData(ShaperFace.Up, 0, 1.5, 0)]       // from the middle of the area, a metre past it
    [InlineData(ShaperFace.West, -4, .5, 0)]     // on its top, half its width past it
    [InlineData(ShaperFace.South, 0, .5, -6)]
    public void The_arrow_of_the_picked_side_starts_on_the_area_and_has_the_tool_s_name_at_its_tip(ShaperFace side, double x, double y, double z)
    {
        var sink = new RecordingDrawSink();
        var world = CanvasOf(sink, Overhead(new(-14, 30, 20), new(0, 0, 0)));
        var tip = SideArrow.Draw(world, new(-2, 0, -3), new(2, .5, 3), side, "Move");
        Assert.Equal((x, y, z), (Math.Round(tip.X, 3), Math.Round(tip.Y, 3), Math.Round(tip.Z, 3)));
        Assert.True(world.ToScreen(tip, out var at));
        Assert.Equal(5, sink.Lines.Count);
        Assert.All(sink.Lines, l => Assert.True(Vector2.Distance(l.B, at) < .01f || Vector2.Distance(l.A, at) < .01f));
        Assert.DoesNotContain(sink.Lines, l => l.Color == TargetLook.Gold); // the wheel's side is gold
        Assert.Equal("Move", Assert.Single(sink.Texts).Text);
    }

    [Fact]
    public void The_canvas_projects_exactly_as_Kilns_drawn_camera()
    {
        var random = new Random(5);
        var view = Overhead(new(1003, 61, -508), new(1010, 0, -490), fov: 47);
        foreach (var port in new[] { PlanViewport.Full(1920, 1080), new PlanViewport(new(240, 0), new(1440, 1080)) })
        {
            var lens = ViewLens.Of(view, port);
            int seen = 0;
            for (int i = 0; i < 400; i++)
            {
                var p = new WorldPosition(1010 + random.NextDouble() * 160 - 80, random.NextDouble() * 160 - 60, -490 + random.NextDouble() * 160 - 80);
                var kiln = view.Project(p, port.Origin, port.Size);
                Assert.Equal(kiln.WithinDepth, lens.ToScreen(p, out var pixel));
                if (kiln.Pixel is not { } want) continue;
                seen++;
                // Kiln keeps the pixel as a float: a point far off the side is only as exact as that.
                Near(want, pixel, Math.Max(.05f, want.Length() * 1e-4f));
            }
            Assert.True(seen > 100);
        }
        Assert.False(ViewLens.Of(null, PlanViewport.Full(1920, 1080)).Valid);
        Assert.False(ViewLens.Of(view, default).Valid);
    }

    [Fact]
    public void A_line_that_runs_behind_the_camera_is_cut_not_dropped()
    {
        // Almost straight down over a long wall that starts behind the camera and ends past what it draws.
        var view = Overhead(new(0, 10, 0), new(0, 0, 2), near: .5f, far: 12);
        var lens = ViewLens.Of(view, PlanViewport.Full(1920, 1080));
        Assert.True(lens.Line(new(0, 20, 0), new(3, 0, 0), out var from, out var to));
        Assert.All(new[] { from, to }, p => Assert.True(p.X is >= -.01f and <= 1920.01f && p.Y is >= -.01f and <= 1080.01f, p.ToString()));
        // straight through the eye: a line has no place on the picture there
        Assert.True(lens.Line(new(0, 20, -2), new(0, 0, 2), out from, out to));
        Assert.All(new[] { from, to }, p => Assert.True(Vector2.Distance(p, new(960, 540)) < .1f, p.ToString()));
        // both ends far off the picture, the middle across it
        Assert.True(lens.Line(new(-900, 0, 0), new(900, 0, 0), out from, out to));
        Assert.InRange(Math.Abs(to.X - from.X), 1919, 1921);
        Assert.False(lens.Line(new(0, 20, 0), new(3, 30, 0), out _, out _));      // all of it behind
        Assert.False(lens.Line(new(-900, 0, 500), new(900, 0, 500), out _, out _)); // all of it off one side

        // a selection bigger than the picture still shows the edges that cross it
        var sink = new RecordingDrawSink();
        CanvasOf(sink, view).Box(new(-300, -40, -1), new(300, 15, 1), Color.White);
        Assert.NotEmpty(sink.Lines);
    }

    [Fact]
    public void A_preview_is_drawn_where_the_change_will_be_on_the_overhead_picture()
    {
        var backend = new BrushHologramTests.Backend();
        using var preview = new PreviewRenderer(backend);
        preview.Begin(3);
        BuildSurfaceFace[] faces = [new(new(4, 0, 6), BuildFaceDirection.PositiveY, 1, BuildBlockKind.Terrain), new(new(-3, 1, 2), BuildFaceDirection.PositiveX, 1, BuildBlockKind.Terrain)];
        Assert.True(preview.Add(new ShaperPreview(3, PreviewKind.Added, .5, default, faces, false, 2)));
        preview.ShowBox(new(-2, 0, -2), new(3, 2, 4), Color.Cyan);

        var view = Overhead(new(2, 30, -9), new(2, 0, 2));
        var sink = new RecordingDrawSink();
        preview.Draw(CanvasOf(sink, view), hudShown: true);
        Assert.Equal(2, sink.Polygons.Count);   // Kiln draws its batch for the character's camera: by hand here
        Assert.All(faces, f => Assert.Contains(sink.Polygons, p => p.Color == PreviewRenderer.Shade(SurfacePreview.Colour(PreviewColour.Added), f, int.MinValue)));
        Vector2 At(double x, double y, double z) => view.Project(new(x, y, z), Vector2.Zero, Hd).Pixel!.Value;
        foreach (var corner in new[] { At(2, .5, 3), At(2.5, .5, 3), At(2.5, .5, 3.5), At(2, .5, 3.5) })
            Assert.Contains(sink.Polygons[0].Points, p => Vector2.Distance(p, corner) < .1f);
        Assert.Equal(12, sink.Lines.Count(l => l.Color == Color.Cyan));

        sink = new RecordingDrawSink();
        preview.Draw(CanvasOf(sink, view), hudShown: false);
        Assert.Empty(sink.Polygons);
        Assert.Empty(sink.Lines);
    }

    [Fact]
    public void An_outline_being_drawn_joins_the_aim_only_when_the_next_point_would()
    {
        var view = Overhead(new(2, 30, -9), new(2, 0, 2));
        RecordingDrawSink Draw(CellPos aim)
        {
            var sink = new RecordingDrawSink();
            new AimDrawer().DrawWorld(CanvasOf(sink, view), new AimFrame(1000, ShaperGrid.Default, new(aim, false, null),
                new AimToolState(AimToolKind.Outline) { Points = [new(0, 0, 0), new(6, 0, 0)] }, new ShaperSelectionState(0, null, null, null, 0),
                false, false, false, 0, 0, null, 0, null));
            return sink;
        }
        Assert.Equal(3, Draw(new(4, 0, 6)).Lines.Count);     // its side, the side to the aim and the one back
        var far = Draw(new(4, 0, 3000));
        Assert.Equal(1, far.Lines.Count(l => l.Color == TargetLook.Gold));
        Assert.DoesNotContain(far.Lines, l => l.Color == TargetLook.CornerGhost);
    }

    [Fact]
    public void An_aimed_tool_draws_its_own_outline_at_the_aim_and_none_there_while_a_click_would_make_the_preview()
    {
        var view = Overhead(new(2, 30, -9), new(2, 0, 2));
        RecordingDrawSink Draw(AimToolState tool)
        {
            var sink = new RecordingDrawSink();
            new AimDrawer().DrawWorld(CanvasOf(sink, view), new AimFrame(1000, ShaperGrid.Default, new(new(4, 0, 6), false, null), tool,
                new ShaperSelectionState(0, null, null, null, 0), false, false, false, 0, 0, null, 0, null));
            return sink;
        }
        AimToolState Of(string op, params (string Key, string Value)[] with) =>
            AimToolState.ForShape(AimShape.Of(op, with.Append(("radius", "3")).ToDictionary(p => p.Item1, p => p.Item2), 0));
        const int brackets = 24, box = 12;
        Assert.Equal(brackets + box, Draw(Of("masonry", ("kind", "BoxSolid"))).Lines.Count);
        Assert.Equal(brackets + 2 * box, Draw(Of("masonry", ("kind", "BoxWalls"))).Lines.Count);
        Assert.Equal(brackets + 8, Draw(Of("pyramid")).Lines.Count);
        Assert.True(Draw(Of("sphere")).Lines.Count >= brackets + 3 * TargetLook.MinSegments);
        Assert.True(Draw(Of("arch", ("thickness", "1"))).Lines.Count > brackets + 4 * 8);
        Assert.Equal(box, Draw(Of("line")).Lines.Count);                                    // only its start so far
        var ball = Of("sphere");
        int one = Draw(ball).Lines.Count;
        var down = ball with { Down = (ball.Shape!.Value, new(-6, 0, 2)) };
        Assert.Equal(one, Draw(down).Lines.Count);                                          // elsewhere: the ghost beside the preview
        Assert.Equal(2 * one, Draw(down with { Building = true }).Lines.Count);             // and one where the preview will be
        Assert.Equal(one, Draw(down with { Building = true, OnPreview = true }).Lines.Count);
        Assert.Empty(Draw(down with { OnPreview = true }).Lines);
    }

    [Theory]
    [InlineData(PreviewMarkerKind.Box)]
    [InlineData(PreviewMarkerKind.Sphere)]
    [InlineData(PreviewMarkerKind.Prop)]
    [InlineData(PreviewMarkerKind.Point)]
    public void A_preview_marker_follows_the_overhead_camera(PreviewMarkerKind kind)
    {
        var view = Overhead(new(2, 30, -9), new(2, 0, 2));
        var at = new WorldPosition(4, 1, 3);
        var marker = new PreviewMarker(kind, at, new(2, 2, 2), 1.5, default, "Wall lamp");
        var sink = new RecordingDrawSink();
        marker.Draw(CanvasOf(sink, view), null);
        var centre = view.Project(at, Vector2.Zero, Hd).Pixel!.Value;
        var points = sink.Lines.SelectMany(l => new[] { l.A, l.B }).Concat(sink.Polygons.SelectMany(p => p.Points)).ToArray();
        Assert.NotEmpty(points);
        Near(centre, points.Aggregate(Vector2.Zero, (a, b) => a + b) / points.Length, 6);
        var label = Assert.Single(sink.Texts);
        Assert.Equal("Wall lamp", label.Text);
        Near(centre - new Vector2(0, 14), label.Pos, .1f);
    }

    private static RecordingDrawSink DrawPlan(PlanTestRig rig, Vector2 pointer, bool snap = false)
    {
        rig.StepPick(pointer, snapToFace: snap);
        rig.StepPick(pointer, snapToFace: snap);
        var sink = new RecordingDrawSink();
        rig.Feature.RenderFrame(sink, 1920, 1080, 1, playHudShown: true);
        return sink;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_brush_shows_its_ring_at_its_size_and_never_a_box_on_the_aimed_cell(bool snap)
    {
        using var rig = LaggyRig();
        rig.Session.DeferReplies = false;
        var brush = new BrushLook("add", 6, 1, "none", 0, 0);
        rig.ArmedTool = new LookTool(AimToolState.ForBrush(brush));
        var cell = new CellPos(6, 0, 4);
        var sink = DrawPlan(rig, PixelOf(rig, cell), snap);

        Assert.DoesNotContain(sink.Lines, l => l.Color == PlanViewRenderer.SurfaceColor || l.Color == PlanViewRenderer.OutsideFaceColor);
        Assert.DoesNotContain(sink.Polygons, p => p.Color == PlanViewRenderer.SurfaceFill);
        // six cells of half a metre around the cell, on its top
        var ring = sink.Lines.Where(l => l.Color == TargetLook.Fade(brush.Colour, TargetLook.BrushRest)).ToArray();
        Assert.True(ring.Length >= TargetLook.MinSegments, $"{ring.Length} ring lines");
        var visual = rig.Camera.Visual.Snapshot!;
        for (int i = 0; i < 8; i++)
        {
            var (sin, cos) = Math.SinCos(i * Math.Tau / 8);
            var want = visual.Project(new(cell.X * .5 + .25 + cos * 3, .5, cell.Z * .5 + .25 + sin * 3), Vector2.Zero, Hd).Pixel!.Value;
            Assert.True(ring.Min(l => Vector2.Distance(l.A, want)) < 35, $"the ring misses {want}");
        }

        // With nothing in hand the aimed cell has its box again.
        rig.ArmedTool = null;
        Assert.Contains(DrawPlan(rig, PixelOf(rig, cell), snap).Lines, l => l.Color == (snap ? PlanViewRenderer.OutsideFaceColor : PlanViewRenderer.SurfaceColor));
    }

    [Fact]
    public void An_aimed_shape_shows_its_ghost_and_leaves_its_size_to_the_strip()
    {
        using var rig = LaggyRig();
        rig.Session.DeferReplies = false;
        rig.ArmedTool = new LookTool(AimToolState.ForShape(new AimShape(AimShapeKind.Column, Radius: 3, Height: 5)));
        var sink = DrawPlan(rig, PixelOf(rig, new(6, 0, 4)));
        Assert.DoesNotContain(sink.Texts, t => t.Text == Tools.SelectionDisplay.Label(new CellBox(3, 0, 1, 7, 5, 7)));
        Assert.Contains(sink.Lines, l => l.Color == PlanViewRenderer.SurfaceColor);
    }

    [Theory]
    [InlineData(AreaForm.Box)]
    [InlineData(AreaForm.Sphere)]
    public void The_next_corner_shows_the_area_it_would_make(AreaForm shape)
    {
        using var rig = LaggyRig();
        rig.Session.DeferReplies = false;
        rig.Session.Area = new AreaView(shape, [], false);
        rig.Session.Send("pos1", new ShaperArgs().Set("pos", new CellPos(0, 0, 0)));
        Assert.NotNull(rig.Session.Selection.Pos1);
        int ghost = DrawPlan(rig, PixelOf(rig, new(6, 0, 4))).Lines.Count(l => l.Color == TargetLook.CornerGhost);
        if (shape == AreaForm.Box) Assert.Equal(12, ghost);
        else Assert.True(ghost >= TargetLook.MinSegments, $"{ghost} lines for a sphere");
    }

    [Fact]
    public void The_way_the_player_looks_is_the_overhead_cameras_while_its_picture_shows()
    {
        using var rig = LaggyRig();
        rig.Feature.Register();
        var look = PlanViewClientFeature.Looking(rig.Session)!.Value;   // from (0, 22, -10) down to (0, .5, 0)
        Assert.True(Vector3.Distance(Vector3.Normalize(new(0, -21.5f, 10)), look) < 1e-3f, look.ToString());
        rig.Feature.Exit();
        Assert.Null(PlanViewClientFeature.Looking(rig.Session));
    }

    [Fact]
    public void Other_tools_can_ask_what_the_pointer_is_on()
    {
        using var rig = LaggyRig();
        rig.Session.DeferReplies = false;
        rig.Feature.Register();
        var cell = new CellPos(6, 0, 4);
        rig.StepPick(PixelOf(rig, cell));
        rig.StepPick(PixelOf(rig, cell));
        Assert.True(PlanViewClientFeature.TryPointed(rig.Session, out var at));
        Assert.Equal(cell, Grid.CellOf(at!.Value.Point with { Y = at.Value.Point.Y - .01 }));
        Assert.True(at.Value.Normal.Y > .9f);
        Assert.False(at.Value.InAir);
        rig.Feature.Exit();
        Assert.False(PlanViewClientFeature.TryPointed(rig.Session, out at)); // the character's crosshair aims again
        Assert.Null(at);
    }

    [Fact]
    public void A_round_selection_shows_its_own_shape_in_Plan_View_too()
    {
        using var rig = LaggyRig();
        rig.Session.DeferReplies = false;
        var grid = Grid;
        var view = rig.Camera.Visual.Snapshot!;
        int Lines(SelectionWire wire)
        {
            var sink = new RecordingDrawSink();
            PlanViewRenderer.DrawSelection(CanvasOf(sink, view), sink, grid, new ShaperSelectionState(1, wire, null, null, 10), null, 1);
            return sink.Lines.Count;
        }
        var box = new CellBox(-4, 0, -4, 9, 9, 9);
        var cuboid = new SelectionWire(SelectionShape.Cuboid, box, 1, []);
        Assert.Equal(12, Lines(cuboid));
        Assert.True(Lines(cuboid with { Shape = SelectionShape.Ellipsoid }) > 12 + 3 * TargetLook.MinSegments - 1);
        Assert.True(Lines(cuboid with { Shape = SelectionShape.Cylinder }) > 12 + 2 * TargetLook.MinSegments - 1);
    }

    [Fact]
    public void A_frame_of_Plan_View_makes_next_to_no_garbage()
    {
        using var rig = LaggyRig();
        rig.Session.DeferReplies = false;
        rig.ArmedTool = new LookTool(AimToolState.ForBrush(new BrushLook("add", 6, 1, "smooth", 0, 0)));
        rig.Session.Send("pos1", new ShaperArgs().Set("pos", new CellPos(0, 0, 0)));
        rig.Session.Send("pos2", new ShaperArgs().Set("pos", new CellPos(4, 3, 4)));
        var at = PixelOf(rig, new(6, 0, 4));
        rig.StepPick(at);
        rig.StepPick(at);
        var sink = new SilentSink();
        for (int i = 0; i < 60; i++) rig.Feature.RenderFrame(sink, 1920, 1080, 1, true);
        Assert.True(sink.Calls > 60 * 40);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) rig.Feature.RenderFrame(sink, 1920, 1080, 1, true);
        long each = (GC.GetAllocatedBytesForCurrentThread() - before) / 100;
        Assert.True(each <= 800, $"{each} bytes a frame"); // the canvas and the camera's answer, nothing per line drawn
    }

    [Fact]
    public void Plan_View_draws_the_block_grid_without_walls_and_skips_it_for_a_curve()
    {
        using var rig = LaggyRig();
        rig.Session.DeferReplies = false;
        rig.Session.Send("pos1", new ShaperArgs().Set("pos", new CellPos(-3, 0, -2)));
        rig.Session.Send("pos2", new ShaperArgs().Set("pos", new CellPos(3, 3, 2))); // 7 x 4 x 5 box
        var pointer = PixelOf(rig, new(6, 0, 4));

        var withoutGrid = DrawPlan(rig, pointer);
        rig.Session.ShowBlockGrid = true;
        var withGrid = DrawPlan(rig, pointer);

        var box = rig.Session.Selection.Selection!.Bounds;
        int expectedGridLines = BlockGrid.LineCount(box, 1, WallSides.None, snapToFace: false);
        Assert.Equal(withoutGrid.Lines.Count + expectedGridLines, withGrid.Lines.Count);
        // Gold middle lines + post (2 X middle + 2 Z middle + 1 post = 5 gold lines) and centre diamond (2 polygons: rim + fill)
        var goldMiddle = TargetLook.Fade(TargetLook.Gold, TargetLook.GridMiddleAlpha);
        Assert.Equal(4, withGrid.Lines.Count(l => l.Color == goldMiddle));
        Assert.Equal(1, withGrid.Lines.Count(l => l.Color == TargetLook.Fade(TargetLook.Gold, TargetLook.GridPostAlpha)));
        Assert.Contains(withGrid.Polygons, p => p.Color == TargetLook.Gold);
        // No wall lines in Plan View
        Assert.DoesNotContain(withGrid.Lines, l => l.Color == TargetLook.Fade(TargetLook.GridBlue, TargetLook.GridWallAlpha));
        Assert.DoesNotContain(withGrid.Lines, l => l.Color == TargetLook.Fade(TargetLook.Gold, TargetLook.GridWallMiddleAlpha));

        // Curve selection gets no block grid even with the switch on
        var curveWire = new SelectionWire(SelectionShape.Curve, new CellBox(0, 0, 0, 6, 3, 6), 1, [],
            new CurveWire(0, false, 2, 1, 1, [(new(0, 0, 0), 0), (new(5, 0, 5), 0)]));
        var curveSel = new ShaperSelectionState(2, curveWire, null, null, 20);
        var curveDisplay = CurveDisplay.Of(curveWire, 20, Grid);
        var view = rig.Camera.Visual.Snapshot!;
        var curveOff = new RecordingDrawSink();
        var curveOn = new RecordingDrawSink();
        PlanViewRenderer.DrawSelection(CanvasOf(curveOff, view), curveOff, Grid, curveSel, curveDisplay, 1, showBlockGrid: false);
        PlanViewRenderer.DrawSelection(CanvasOf(curveOn, view), curveOn, Grid, curveSel, curveDisplay, 1, showBlockGrid: true);
        Assert.Equal(curveOff.Lines.Count, curveOn.Lines.Count);
        Assert.Equal(curveOff.Polygons.Count, curveOn.Polygons.Count);
    }

    [Fact]
    public void A_frame_of_Plan_View_with_the_block_grid_makes_next_to_no_garbage()
    {
        using var rig = LaggyRig();
        rig.Session.DeferReplies = false;
        rig.Session.ShowBlockGrid = true;
        rig.Session.Send("pos1", new ShaperArgs().Set("pos", new CellPos(-8, 0, -8)));
        rig.Session.Send("pos2", new ShaperArgs().Set("pos", new CellPos(8, 5, 8)));
        var at = PixelOf(rig, new(6, 0, 4));
        rig.StepPick(at);
        rig.StepPick(at);
        var sink = new SilentSink();
        for (int i = 0; i < 60; i++) rig.Feature.RenderFrame(sink, 1920, 1080, 1, true);
        Assert.True(sink.Calls > 60 * 50);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) rig.Feature.RenderFrame(sink, 1920, 1080, 1, true);
        long each = (GC.GetAllocatedBytesForCurrentThread() - before) / 100;
        Assert.True(each <= 800, $"{each} bytes a frame");
    }

    // ---- words ----

    private sealed class Spoken(string language) : ITextSource
    {
        private static readonly JsonLocale Shipped = JsonLocale.Beside(typeof(ShaperLocale).Assembly);
        public string Text(string key, object?[] args) => Shipped.TextIn(language, key, args);
        public string TextIn(string other, string key, object?[] args) => Shipped.TextIn(other, key, args);
    }

    public static TheoryData<string, int, int, float> Screens()
    {
        var all = new TheoryData<string, int, int, float>();
        foreach (string language in new[] { "en", "ko" })
            foreach (var (w, h) in new[] { (1280, 720), (1920, 1080), (2560, 1080), (3840, 2160) })
                foreach (float text in new[] { .8f, 1, 1.4f }) all.Add(language, w, h, text);
        return all;
    }

    [Theory]
    [MemberData(nameof(Screens))]
    public void The_bar_and_the_pill_fit_the_picture_with_every_word(string language, int w, int h, float text)
    {
        using var _ = ShaperLocale.Scope(new Spoken(language));
        float u = ShaperHints.Scale(w, h);
        var bar = PlanViewRenderer.LayTopBar(w, u, "Ctrl+Shift+F12", "Ctrl+Shift+Home", false, 240, RingTextFont.Width, text);
        Assert.True(bar.Bar.X >= 0 && bar.Bar.Right <= w && bar.Bar.Y >= 0 && bar.Bar.Bottom <= h * .2f, bar.Bar.ToString());
        float small = 13.5f * bar.TextScale * bar.Unit;
        Assert.True(small >= 13.5f * text * u * .99f, "the bar's words keep their size");
        float x = bar.HeightX + RingTextFont.Width(bar.Height, small);
        foreach (var (button, words) in new[] { (bar.CenterButton, bar.Center), (bar.EdgePanButton, bar.EdgePan), (bar.ExitButton, bar.Exit) })
        {
            Assert.True(button.X > x, "no two parts touch");
            Assert.True(RingTextFont.Width(words, small) <= button.Width - 2 * u, words);
            x = button.Right;
        }

        // the server's longest reasons, at the picture's corners and in the middle
        string[] reasons =
        [
            PlanViewText.ReasonOutOfReach(128), PlanViewText.ReasonQueryBusy(),
            PlanViewText.ReasonProtected(language == "ko" ? "아주 긴 이름을 가진 우리 마을의 가장 큰 불꽃 제단 근처 보호 구역" : "The very long name of the biggest Flame Altar of our whole town and everything around it"),
            PlanViewText.ReasonProtected(new string('W', 100)),
        ];
        foreach (string reason in reasons)
            foreach (var at in new Vector2[] { new(1, 1), new(w - 2, 1), new(1, h - 2), new(w - 2, h - 2), new(w / 2f, h / 2f) })
            {
                var sink = new MeasuredSink();
                var target = PlanTargetSnapshot.Unavailable(PlanBlockReason.Protected, reason);
                PlanViewRenderer.DrawPointer(sink, PlanViewport.Full(w, h), target, at, 8, new PlanPill(), u, text);
                Assert.Equal(reason.Replace(" ", ""), string.Concat(sink.Words.Select(l => l.Text)).Replace(" ", ""));
                Assert.All(sink.Words, l => Assert.True(l.X >= 0 && l.X + l.Width <= w && l.Y - l.Size / 2 >= 0 && l.Y + l.Size / 2 <= h, $"{l} on {w} x {h}"));
                Assert.All(sink.Words, l => Assert.True(l.Width <= PlanPill.MaxLine * ShaperTextScale.Grow(text) * u + 1, $"{l} is too long a line"));
                var back = sink.Backing;
                Assert.All(sink.Words, l => Assert.True(l.X >= back.X && l.X + l.Width <= back.Right && l.Y - l.Size * .6f >= back.Y && l.Y + l.Size * .6f <= back.Bottom, $"{l} in {back}"));
                Assert.All(sink.Words.Zip(sink.Words.Skip(1)), p => Assert.True(p.Second.Y - p.First.Y >= p.First.Size * 1.2f));
            }
    }

    private sealed class MeasuredSink : IPlanDrawSink
    {
        public readonly List<(string Text, float X, float Y, float Width, float Size)> Words = [];
        public PlanRect Backing;
        public void Line(Vector2 a, Vector2 b, Color color, float thickness = 1.5f) { }
        public void Rect(float x0, float y0, float x1, float y1, Color color, float thickness = 1.5f, float rounding = 0) { }
        public void FillRect(float x0, float y0, float x1, float y1, Color color, float rounding = 0) { if (!Backing.IsValid) Backing = new(x0, y0, x1 - x0, y1 - y0); }
        public void FillPolygon(ReadOnlySpan<Vector2> points, Color color) { }
        public void Circle(float x, float y, float radius, Color color, float thickness = 1.5f, int segments = 24) { }
        public void FillCircle(float x, float y, float radius, Color color, int segments = 20) { }
        public void Text(float x, float y, string text, Color color, float size, TextAlign align = TextAlign.Left, TextStyle style = TextStyle.Shadow, bool middle = false) =>
            Words.Add((text, x, y, MeasureTextWidth(text, size), size));
        public float MeasureTextWidth(string text, float size) => RingTextFont.Width(text, size);
    }
}
