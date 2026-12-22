using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.PlanView;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>ux-hand: over Plan View's picture a preview has depth, an area says its size, and the pointer is quiet where the tool itself shows
/// what a click does.</summary>
public sealed partial class PlanViewTests
{
    private static readonly WorldPosition HighUp = new(2, 30, -9);

    private static BuildSurfaceFace Side(int x, int y, int z, BuildFaceDirection way) => new(new(x, y, z), way, 1, BuildBlockKind.Terrain);
    private static Color Added(in BuildSurfaceFace face, int row) => PreviewRenderer.Shade(SurfacePreview.Colour(PreviewColour.Added), face, row);
    private static List<(Vector2[] Points, Color Color)> Fills(PreviewRenderer preview, WorldPosition eye)
    {
        var sink = new RecordingDrawSink();
        preview.Draw(CanvasOf(sink, Overhead(eye, new(eye.X, eye.Y - 30, eye.Z + 11))), hudShown: true);
        return sink.Polygons;
    }
    private static PreviewRenderer Shown(params BuildSurfaceFace[] faces)
    {
        var preview = new PreviewRenderer(new BrushHologramTests.Backend());
        preview.Begin(3);
        Assert.True(preview.Add(new ShaperPreview(3, PreviewKind.Added, .5, default, faces, false, faces.Length)));
        return preview;
    }

    [Fact]
    public void Hand_the_near_faces_of_a_preview_cover_the_far_ones_and_its_sides_are_darker_than_its_tops()
    {
        // A tower's top, its south side low down and a floor beside it, in the wrong order. The camera is south of them, high up.
        BuildSurfaceFace top = Side(4, 9, 6, BuildFaceDirection.PositiveY), south = Side(4, 2, 6, BuildFaceDirection.NegativeZ), east = Side(-6, 1, 2, BuildFaceDirection.PositiveX),
            floor = Side(4, 0, 30, BuildFaceDirection.PositiveY), north = Side(4, 2, 6, BuildFaceDirection.PositiveZ), under = Side(4, 2, 6, BuildFaceDirection.NegativeY);
        using var preview = Shown(top, north, south, under, floor, east);
        var drawn = Fills(preview, HighUp).Select(p => p.Color).ToArray();
        Assert.Equal(4, drawn.Length); // not the two that look away from the camera
        Assert.Equal((Added(floor, 0), Added(top, 0)), (drawn[0], drawn[^1]));
        Assert.Contains(Added(south, 0), drawn);
        Assert.Contains(Added(east, 0), drawn);
        Assert.True(Added(top, 0).G > Added(east, 0).G && Added(east, 0).G > Added(south, 0).G && Added(south, 0).G > Added(under, 0).G);
    }

    [Fact]
    public void Hand_what_lies_below_the_aimed_or_marked_height_is_faint()
    {
        BuildSurfaceFace at = Side(4, 6, 6, BuildFaceDirection.PositiveY), below = Side(8, 5, 6, BuildFaceDirection.PositiveY);
        using var preview = Shown(at, below);
        Assert.Single(Fills(preview, HighUp).Select(p => p.Color).Distinct()); // no height known: both alike
        preview.GroundRow = 6;
        var alphas = Fills(preview, HighUp).Select(p => (int)p.Color.A).Order().ToArray();
        Assert.True(alphas[0] * 2 < alphas[1], $"{alphas[0]} and {alphas[1]}");
        Assert.Equal(6, preview.GroundRow);
        preview.GroundRow = null;
        Assert.Single(Fills(preview, HighUp).Select(p => p.Color).Distinct());
    }

    [Fact]
    public void Hand_the_faces_are_put_in_order_once_per_preview_and_clear_move_of_the_camera()
    {
        using var preview = Shown(Side(4, 6, 6, BuildFaceDirection.PositiveY), Side(8, 5, 6, BuildFaceDirection.PositiveY));
        for (int i = 0; i < 50; i++) Fills(preview, HighUp with { X = HighUp.X + i * .01 });
        Assert.Equal(1, preview.Orderings);
        Fills(preview, HighUp with { X = HighUp.X + 8 });
        Assert.Equal(2, preview.Orderings);
        Assert.True(preview.Add(new ShaperPreview(3, PreviewKind.Removed, .5, default, [Side(1, 1, 1, BuildFaceDirection.PositiveY)], false, 1)));
        Assert.Equal(3, Fills(preview, HighUp with { X = HighUp.X + 8 }).Count);
        Assert.Equal(3, preview.Orderings);
        // Never more than the budget, over the whole preview.
        preview.FallbackBudget = 2;
        Assert.Equal(2, Fills(preview, HighUp).Count);
    }

    [Fact]
    public void Hand_a_marked_area_says_its_size_and_a_new_corner_pulses()
    {
        using var rig = LaggyRig();
        rig.Session.DeferReplies = false;
        var at = PixelOf(rig, new(9, 0, 6));
        DrawPlan(rig, at);
        rig.Session.Send("pos1", new ShaperArgs().Set("pos", new CellPos(0, 0, 0)));
        rig.Session.Send("pos2", new ShaperArgs().Set("pos", new CellPos(4, 2, 6)));
        DrawPlan(rig, at); // the frame that sees it
        rig.Now += TargetLook.CornerPulseMs / 4;
        var fresh = DrawPlan(rig, at);
        Assert.Contains(fresh.Texts, t => t.Text == Tools.SelectionDisplay.Label(new CellBox(0, 0, 0, 5, 3, 7)));
        float Corner(RecordingDrawSink sink) => sink.Rects.Where(r => r.Filled && r.Color == PlanViewRenderer.Corner2Color).Max(r => r.Rect.Width);
        rig.Now += 5_000;
        var later = DrawPlan(rig, at);
        Assert.True(Corner(fresh) > Corner(later), $"{Corner(fresh)} and {Corner(later)}");
        Assert.True(fresh.Lines.Count > later.Lines.Count, "the ripple and the sweep are over");
        Assert.Contains(later.Texts, t => t.Text == Tools.SelectionDisplay.Label(new CellBox(0, 0, 0, 5, 3, 7)));

        // Corners set before Plan View opened are no news.
        rig.Session.Send("pos2", new ShaperArgs().Set("pos", new CellPos(5, 2, 6)));
        rig.Feature.Exit();
        Assert.True(rig.Feature.Enter());
        Assert.Equal(Corner(later), Corner(DrawPlan(rig, at)), .1f);
    }

    [Fact]
    public void Hand_the_side_the_wheel_moves_is_lit_where_the_wheel_works_on_the_area()
    {
        using var rig = LaggyRig();
        rig.Session.DeferReplies = false;
        var hand = new HandSink { Session = rig.Session };
        PlanViewClientBridge.Attach(rig.Session, hand);
        rig.Session.Send("pos1", new ShaperArgs().Set("pos", new CellPos(0, 0, 0)));
        rig.Session.Send("pos2", new ShaperArgs().Set("pos", new CellPos(4, 0, 4)));
        var at = PixelOf(rig, new(9, 0, 6));
        Assert.DoesNotContain(DrawPlan(rig, at).Polygons, p => p.Color == TargetLook.WheelSideFill);
        hand.WheelSide = ShaperFace.Up;
        Assert.Contains(DrawPlan(rig, at).Polygons, p => p.Color == TargetLook.WheelSideFill);
    }

    [Fact]
    public void Hand_the_pointer_says_surface_only_where_the_tool_shows_nothing_itself()
    {
        using var rig = LaggyRig();
        rig.Session.DeferReplies = false;
        var hand = new HandSink { Session = rig.Session };
        PlanViewClientBridge.Attach(rig.Session, hand);
        var at = PixelOf(rig, new(6, 0, 4));
        string surface = PlanViewText.CursorSurface();
        bool Says(RecordingDrawSink sink) => sink.Texts.Any(t => t.Text.Contains(surface, StringComparison.Ordinal));
        bool Boxed(RecordingDrawSink sink) => sink.Lines.Any(l => l.Color == PlanViewRenderer.SurfaceColor);
        var none = DrawPlan(rig, at);
        Assert.Equal((true, true), (Says(none), Boxed(none)));

        hand.ArmedTool = new LookTool(AimToolState.ForBrush(new BrushLook("add", 6, 1, "smooth", 0, 0)));
        Assert.False(Says(DrawPlan(rig, at)));

        // A preview is set down: beside it the ghost and the words, on it neither, because a click there makes it.
        var ball = AimToolState.ForShape(new AimShape(AimShapeKind.Column, Radius: 3, Height: 5));
        hand.ArmedTool = new LookTool(ball with { Down = (ball.Shape!.Value, new(-6, 0, 2)) });
        var beside = DrawPlan(rig, at);
        Assert.Equal((true, true), (Says(beside), Boxed(beside)));
        hand.OnPreview = true;
        var on = DrawPlan(rig, at);
        Assert.Equal((false, false), (Says(on), Boxed(on)));

        // Why nothing can be done there is always said.
        var blocked = PlanTargetSnapshot.Unavailable(PlanBlockReason.Protected, "Someone's base");
        foreach (var target in new[] { blocked, blocked with { Kind = PlanTargetKind.Surface } })
        {
            var sink = new RecordingDrawSink();
            PlanViewRenderer.DrawPointer(sink, PlanViewport.Full(1920, 1080), target, at, 8, new PlanPill(), 1, 1, onlyWhyNot: true);
            Assert.NotEmpty(sink.Texts);
        }
    }
}
