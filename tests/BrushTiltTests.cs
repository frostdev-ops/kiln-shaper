using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Ops;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>The brush's ring lies on what the player looks at (owner, 1.8.0: "it always stays horizontal, even when brushing a slope or
/// wall"): the crosshair's own surface nearby, the server's answer past its reach and for a big brush.</summary>
public sealed class BrushTiltTests
{
    private static readonly ShaperGrid Grid = ShaperGrid.Default;
    private static readonly Vector3 Slope = Vector3.Normalize(new(-1, 2, 0));

    // A wall at x = 2 seen from the west; the solid cell is behind it.
    private static readonly CellPos Solid = new(4, 10, 6), Front = new(3, 10, 6);
    private static ShaperTarget On(Vector3? normal, WorldPosition? point, CellPos solid, CellPos front) =>
        new(solid, false, new AimRay(new(-4, 5, 3), Vector3.UnitX, solid, front)) { SolidCell = solid, SurfaceNormal = normal, SurfacePoint = point };
    private static ShaperTarget Wall => On(-Vector3.UnitX, new(2, 5.1, 3.2), Solid, Front);
    private static BrushLook Brush(double size, string kind = "add", int lift = 0) => new(kind, size, 1, "none", 0, lift);

    [Fact]
    public void The_crosshair_s_target_keeps_where_it_met_the_ground_and_which_way_that_faces()
    {
        var frame = new ShaperTargetFrame(Grid, default, 8, false, true, 1920, 1080);
        ShaperTarget Read(bool entity, Vector3? normal) =>
            new CrosshairTargetSource(() => new(true, entity, new WorldPosition(2, 5.1, 3.2), normal)).Read(frame)!;
        var wall = Read(entity: false, new(-3, 0, 0));
        Assert.Equal(-Vector3.UnitX, wall.SurfaceNormal);
        Assert.Equal(new WorldPosition(2, 5.1, 3.2), wall.SurfacePoint);
        Assert.Null(Read(false, null).SurfaceNormal);
        Assert.Null(Read(false, Vector3.Zero).SurfaceNormal);
        Assert.Null(Read(true, -Vector3.UnitX).SurfaceNormal); // a chair's side isn't the ground the brush works on
    }

    [Theory]
    [InlineData("add")]
    [InlineData("dig")]
    public void On_a_wall_the_ring_s_middle_lies_on_the_wall_beside_the_landing_cell(string kind)
    {
        var at = BrushFootprint.Place(Wall, Grid, Brush(4, kind), -Vector3.UnitX, null, out bool on, out var surface);
        Assert.True(on);
        Assert.Equal(surface, at);
        Assert.Equal((2, 5.25, 3.25), (at.X, at.Y, at.Z));
        // The lift is upward, also there.
        var lifted = BrushFootprint.Place(Wall, Grid, Brush(4, kind, lift: 3), -Vector3.UnitX, null, out _, out surface);
        Assert.Equal((2, 6.75, 3.25), (lifted.X, lifted.Y, lifted.Z));
        Assert.Equal(5.25, surface.Y);
    }

    [Fact]
    public void The_server_s_landing_moves_the_middle_along_the_wall_and_never_off_it()
    {
        WorldPosition With(WorldPosition landed, int lift = 0) => BrushFootprint.Place(Wall, Grid, Brush(4, lift: lift), -Vector3.UnitX, landed, out _, out _);
        Assert.Equal((2, 5.75, 2.75), (With(new(1.75, 5.75, 2.75)).X, With(new(1.75, 5.75, 2.75)).Y, With(new(1.75, 5.75, 2.75)).Z));
        Assert.Equal(5.75 + 1, With(new(1.75, 6.75, 2.75), lift: 2).Y);
        Assert.Equal(5.25, With(new(1.75, 9.25, 3.25)).Y); // an answer for a spot the aim has left
    }

    [Theory]
    [InlineData(0, 1, 0)]
    [InlineData(-1, 0, 0)]
    [InlineData(0, -1, 0)]
    [InlineData(-1, 2, 0)]
    [InlineData(.3, -.2, .9)]
    public void The_ring_s_two_directions_lie_on_the_surface(float x, float y, float z)
    {
        var facing = Vector3.Normalize(new(x, y, z));
        var (u, v) = WorldCanvas.Plane(facing);
        Assert.Equal(1, u.Length(), 4);
        Assert.Equal(1, v.Length(), 4);
        Assert.Equal(0, Vector3.Dot(u, v), 4);
        Assert.Equal(0, Vector3.Dot(u, facing), 4);
        Assert.Equal(0, Vector3.Dot(v, facing), 4);
    }

    // ---- which way it lies ----

    private static HologramRing Told(Vector3? facing, WorldPosition? at = null) => new(at ?? Grid.CenterOf(Front), 2, HologramLook.Blue) { Facing = facing };

    [Fact]
    public void A_small_brush_follows_the_spot_a_big_one_the_ground_around_it()
    {
        var spot = Vector3.Normalize(new(-1, 3, .5f)); // a bump on the slope
        var on = On(spot, new(2, 5.1, 3.2), Solid, Front);
        Assert.Equal(spot, new BrushTilt().Facing(on, Grid, Brush(1), Told(Slope)));
        Assert.Equal(Slope, new BrushTilt().Facing(on, Grid, Brush(6), Told(Slope)));
        Assert.Equal(spot, new BrushTilt().Facing(on, Grid, Brush(6), null));
        Assert.Equal(spot, new BrushTilt().Facing(on, Grid, Brush(6), Told(null)));     // a server before 1.8.1
        Assert.Equal(-Vector3.UnitX, new BrushTilt().Facing(Wall, Grid, Brush(6), Told(Vector3.UnitY))); // the floor beside this wall
    }

    [Fact]
    public void The_measured_ground_is_kept_through_a_stroke_and_dropped_a_little_further_on_or_at_another_size()
    {
        var tilt = new BrushTilt();
        var spot = Vector3.Normalize(new(-1, 3, .5f));
        ShaperTarget At(int along) => On(spot, null, Solid with { Z = Solid.Z + along }, Front with { Z = Front.Z + along });
        Assert.Equal(Slope, tilt.Facing(At(0), Grid, Brush(6), Told(Slope)));
        Assert.Equal(Slope, tilt.Facing(At(0), Grid, Brush(6), null));   // the hologram hides while a stroke runs
        Assert.Equal(Slope, tilt.Facing(At(3), Grid, Brush(6), null));
        Assert.Equal(spot, tilt.Facing(At(4), Grid, Brush(6), null));
        Assert.Equal(spot, tilt.Facing(At(0), Grid, Brush(7), null));
        tilt.Reset();
        Assert.Equal(spot, tilt.Facing(At(0), Grid, Brush(6), null));
    }

    [Fact]
    public void Past_the_crosshair_s_reach_it_lies_as_the_server_says_and_flat_until_then()
    {
        var far = new ShaperTarget(new(40, 10, 6), true, new AimRay(new(-4, 5, 3), Vector3.UnitX), ShaperTargetKind.Air);
        Assert.Equal(-Vector3.UnitX, new BrushTilt().Facing(far, Grid, Brush(1), Told(-Vector3.UnitX, new(60, 5, 3))));
        Assert.Equal(Vector3.UnitY, new BrushTilt().Facing(far, Grid, Brush(1), null));
        Assert.Equal(Vector3.UnitY, new BrushTilt().Facing(far, Grid, Brush(1), Told(null)));
    }

    [Fact]
    public void It_turns_smoothly_and_lands_at_once_on_a_first_frame_or_after_a_pause()
    {
        var tilt = new BrushTilt();
        Assert.Equal(-Vector3.UnitX, tilt.Turn(-Vector3.UnitX, 1000));
        float last = 0;
        for (long now = 1016; now < 1900; now += 16)
        {
            var on = tilt.Turn(Vector3.UnitY, now);
            Assert.Equal(1, on.Length(), 4);
            Assert.True(on.Y >= last, $"{on.Y} after {last}");
            if (now < 1050) Assert.InRange(on.Y, .05, .8);
            last = on.Y;
        }
        Assert.Equal(1, last);
        Assert.Equal(-Vector3.UnitX, tilt.Turn(-Vector3.UnitX, 5000));
        tilt.Turn(Vector3.UnitY, 9000);
        Assert.Equal(-Vector3.UnitY, tilt.Turn(-Vector3.UnitY, 9016)); // floor to ceiling: no way in between
    }

    // ---- from the server's answer to the screen ----

    [Theory]
    [InlineData("-1,0,0", -1, 0, 0)]
    [InlineData("0,0,2", 0, 0, 1)]
    [InlineData(null, 0, 0, 0)]
    [InlineData("0,0,0", 0, 0, 0)]
    [InlineData("a wall", 0, 0, 0)]
    public void The_hologram_s_ring_reads_the_direction_or_does_without(string? text, float x, float y, float z)
    {
        var data = new ShaperArgs().Set(BrushAim.LandedKey, Front).Set(BrushAim.RadiusKey, 4);
        if (text is not null) data.Set(BrushAim.FacingKey, text);
        var want = new Vector3(x, y, z);
        Assert.Equal(want == Vector3.Zero ? null : want, HologramRing.Read(data, "add", Grid)!.Value.Facing);
    }

    private sealed class Pixels : PlanView.IPlanDrawSink
    {
        public readonly List<(Vector2 A, Vector2 B, Color Color)> Lines = [];
        public void Line(Vector2 a, Vector2 b, Color color, float thickness = 1.5f) => Lines.Add((a, b, color));
        public void Rect(float x0, float y0, float x1, float y1, Color color, float thickness = 1.5f, float rounding = 0) { }
        public void FillRect(float x0, float y0, float x1, float y1, Color color, float rounding = 0) { }
        public void FillPolygon(ReadOnlySpan<Vector2> points, Color color) { }
        public void Circle(float x, float y, float radius, Color color, float thickness = 1.5f, int segments = 24) { }
        public void FillCircle(float x, float y, float radius, Color color, int segments = 20) { }
        public void Text(float x, float y, string text, Color color, float size, TextAlign align = TextAlign.Left, TextStyle style = TextStyle.Shadow, bool middle = false) { }
        public float MeasureTextWidth(string text, float size) => 0;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // past the crosshair's reach: the server's landing and direction
    public void The_drawn_ring_stands_on_the_wall(bool far)
    {
        var sink = new Pixels();
        var view = new CameraVisualSnapshot(CameraPose.LookAt(new(-8, 7, -1), new(2, 5.25, 3.25), Vector3.UnitY), 60, 16f / 9f, .1f, 500, 10, 10, 1, TimeSpan.FromMilliseconds(2));
        var world = new WorldCanvas(sink, ViewLens.Of(view, PlanView.PlanViewport.Full(1920, 1080)), 1);
        var target = far ? new ShaperTarget(new(40, 10, 6), true, new AimRay(new(-4, 5, 3), Vector3.UnitX), ShaperTargetKind.Air) : Wall;
        var brush = Brush(4);
        new AimDrawer().DrawWorld(world, new AimFrame(1000, Grid, target, AimToolState.ForBrush(brush), new ShaperSelectionState(0, null, null, null, 0),
            false, false, false, 0, 0, null, 0, far ? Told(-Vector3.UnitX) : null));
        var ring = sink.Lines.Where(l => l.Color == TargetLook.Fade(brush.Colour, TargetLook.BrushRest)).ToArray();
        Assert.True(ring.Length >= TargetLook.MinSegments, $"{ring.Length} ring lines");
        double x = far ? Grid.CenterOf(Front).X : 2;
        for (int i = 0; i < 12; i++)
        {
            var (sin, cos) = Math.SinCos(i * Math.Tau / 12);
            Assert.True(world.ToScreen(new(x, 5.25 + sin * 2, 3.25 + cos * 2), out var want));
            Assert.True(ring.Min(l => Vector2.Distance(l.A, want)) < 20, $"the ring misses {want}");
        }
    }
}
