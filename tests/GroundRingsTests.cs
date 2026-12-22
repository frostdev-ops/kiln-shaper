using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Ops;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>The brush's ring laid on the ground itself where the running Kiln can (owner: "any way you can actually project the ring
/// onto the materials?"), and the tilted circle everywhere else.</summary>
public sealed class GroundRingsTests
{
    private static readonly Color White = new(255, 255, 255, 255);
    private static readonly GroundRing Ring = new(2, White, 2);

    // ---------------------------------------------------------------- what is on screen

    private sealed class Fake : IGroundRingBackend
    {
        public bool Available { get; set; } = true;
        public bool CanDraw = true, Live = true;
        public Exception? Throws;
        public readonly List<Batch> Made = [];
        public Batch Last => Made[^1];
        public IGroundRingBatch Create(ReadOnlySpan<GroundRing> rings, WorldPosition middle)
        {
            Made.Add(new Batch(this) { Rings = rings.ToArray(), At = middle });
            return Last;
        }

        public sealed class Batch(Fake owner) : IGroundRingBatch
        {
            public GroundRing[] Rings = [];
            public WorldPosition At;
            public bool Hidden, Disposed;
            public int Sets, Places;
            public bool CanDraw => owner.Throws is { } e ? throw e : owner.CanDraw;
            public bool Live => owner.Live;
            public void Set(ReadOnlySpan<GroundRing> rings) => (Rings, Sets) = (rings.ToArray(), Sets + 1);
            public void Place(WorldPosition middle, bool hidden) => (At, Hidden, Places) = (middle, hidden, Places + 1);
            public void Dispose() => Disposed = true;
        }
    }

    [Fact]
    public void A_still_ring_costs_nothing_a_moved_one_no_new_rings_and_a_frame_without_one_hides_it()
    {
        var kiln = new Fake();
        using var ground = new GroundRings(kiln, () => 0);
        for (int i = 0; i < 3; i++)
        {
            Assert.True(ground.Show(new(1, 2, 3), [Ring]));
            ground.EndFrame();
        }
        Assert.Equal((1, 0, 0), (kiln.Made.Count, kiln.Last.Sets, kiln.Last.Places));
        Assert.True(ground.Show(new(1, 2, 4), [Ring]));
        ground.EndFrame();
        Assert.Equal((0, 1, new WorldPosition(1, 2, 4), false), (kiln.Last.Sets, kiln.Last.Places, kiln.Last.At, kiln.Last.Hidden));
        ground.EndFrame(); // the brush was put away
        ground.EndFrame();
        Assert.Equal((2, true), (kiln.Last.Places, kiln.Last.Hidden));
        Assert.True(ground.Show(new(1, 2, 4), [Ring with { Radius = 3 }]));
        Assert.Equal((1, 3, false), (kiln.Last.Sets, kiln.Last.Places, kiln.Last.Hidden));
        Assert.Equal(3, Assert.Single(kiln.Last.Rings).Radius);
        ground.Dispose();
        Assert.True(kiln.Last.Disposed);
        Assert.False(ground.Show(default, [Ring]));
        Assert.Single(kiln.Made);
    }

    [Fact]
    public void Rings_go_when_frames_stop_coming_and_return_with_them()
    {
        long now = 0;
        var kiln = new Fake();
        using var ground = new GroundRings(kiln, () => now);
        Assert.True(ground.Show(default, [Ring]));
        ground.EndFrame();
        now = GroundRings.StaleMs - 1;
        ground.Tick();
        Assert.False(kiln.Last.Hidden);
        now++;
        ground.Tick(); // Kiln turned the frame handler off
        ground.Tick();
        Assert.Equal((1, true), (kiln.Last.Places, kiln.Last.Hidden));
        Assert.True(ground.Show(default, [Ring]));
        Assert.False(kiln.Last.Hidden);
    }

    [Fact]
    public void Without_scene_depth_it_says_so_and_comes_back_and_after_the_world_ended_it_is_made_again()
    {
        long now = 0;
        var kiln = new Fake { CanDraw = false };
        using var ground = new GroundRings(kiln, () => now);
        ground.Show(default, [Ring]);
        now = GroundRings.WarmUpMs;
        Assert.False(ground.Show(default, [Ring]));
        kiln.CanDraw = true;
        Assert.True(ground.Show(default, [Ring]));
        Assert.Single(kiln.Made);
        (kiln.CanDraw, kiln.Live) = (false, false); // left the world
        Assert.False(ground.Show(default, [Ring]));
        Assert.True(kiln.Last.Disposed);
        (kiln.CanDraw, kiln.Live) = (true, true);
        Assert.False(ground.Show(default, [Ring])); // not at every frame
        now += GroundRings.RetryMs;
        Assert.True(ground.Show(default, [Ring]));
        Assert.Equal(2, kiln.Made.Count);
    }

    [Fact]
    public void No_circle_flashes_while_Kiln_makes_up_its_mind_and_none_is_held_back_where_it_never_draws()
    {
        long now = 0;
        var kiln = new Fake { CanDraw = false };
        using var ground = new GroundRings(kiln, () => now);
        Assert.True(ground.Show(default, [Ring])); // Kiln's first frame is still to come
        kiln.CanDraw = true;
        now = 500;
        Assert.True(ground.Show(default, [Ring]));
        ground.EndFrame();
        ground.EndFrame(); // the brush is put away and taken out again
        kiln.CanDraw = false;
        now = 1000;
        Assert.True(ground.Show(default, [Ring]));
        now += GroundRings.WarmUpMs - 1;
        Assert.True(ground.Show(default, [Ring]));
        now++;
        Assert.False(ground.Show(default, [Ring])); // the upscaler was turned off meanwhile
        ground.EndFrame();
        ground.EndFrame();
        now = 2000;
        Assert.False(ground.Show(default, [Ring])); // known by now: the circle at once
    }

    [Fact]
    public void Where_Kiln_can_t_or_fails_the_caller_draws_and_hears_of_it_once()
    {
        var none = new Fake { Available = false };
        using (var ground = new GroundRings(none, () => 0)) Assert.False(ground.Show(default, [Ring]));
        Assert.Empty(none.Made);
        var warned = new List<string>();
        var kiln = new Fake { Throws = new ObjectDisposedException("batch") };
        using var failing = new GroundRings(kiln, () => 0, (what, _) => warned.Add(what));
        for (int i = 0; i < 3; i++)
        {
            Assert.False(failing.Show(default, [Ring]));
            failing.EndFrame();
        }
        Assert.True(kiln.Last.Disposed);
        Assert.Single(warned);
    }

    // ---------------------------------------------------------------- the brush

    private sealed class Lines : PlanView.IPlanDrawSink
    {
        public int Count;
        public void Line(Vector2 a, Vector2 b, Color color, float thickness = 1.5f) => Count++;
        public void Rect(float x0, float y0, float x1, float y1, Color color, float thickness = 1.5f, float rounding = 0) { }
        public void FillRect(float x0, float y0, float x1, float y1, Color color, float rounding = 0) { }
        public void FillPolygon(ReadOnlySpan<Vector2> points, Color color) { }
        public void Circle(float x, float y, float radius, Color color, float thickness = 1.5f, int segments = 24) { }
        public void FillCircle(float x, float y, float radius, Color color, int segments = 20) { }
        public void Text(float x, float y, string text, Color color, float size, TextAlign align = TextAlign.Left, TextStyle style = TextStyle.Shadow, bool middle = false) { }
        public float MeasureTextWidth(string text, float size) => 0;
    }

    // Draws one frame of a brush on a wall at x = 2, a dab just sent.
    private static int Drawn(GroundRings? ground, int lift = 0, bool air = false)
    {
        CellPos solid = new(4, 10, 6), front = new(3, 10, 6);
        var target = air ? new ShaperTarget(new(40, 10, 6), true, new AimRay(new(-4, 5, 3), Vector3.UnitX), ShaperTargetKind.Air)
            : new ShaperTarget(solid, false, new AimRay(new(-4, 5, 3), Vector3.UnitX, solid, front)) { SolidCell = solid, SurfaceNormal = -Vector3.UnitX, SurfacePoint = new(2, 5.1, 3.2) };
        var view = new CameraVisualSnapshot(CameraPose.LookAt(new(-8, 7, -1), new(2, 5.25, 3.25), Vector3.UnitY), 60, 16f / 9f, .1f, 500, 10, 10, 1, TimeSpan.FromMilliseconds(2));
        var sink = new Lines();
        var brush = new BrushLook("dig", 4, .5, "smooth", 0, lift);
        new AimDrawer(ground).DrawWorld(new WorldCanvas(sink, ViewLens.Of(view, PlanView.PlanViewport.Full(1920, 1080)), 1),
            new AimFrame(1000, ShaperGrid.Default, target, AimToolState.ForBrush(brush), new ShaperSelectionState(0, null, null, null, 0), false, false, false, 900, 0, null, 0, null));
        return sink.Count;
    }

    [Fact]
    public void A_brush_on_the_ground_hands_over_its_ring_core_and_ripple_and_draws_no_circle_of_its_own()
    {
        var kiln = new Fake();
        using var ground = new GroundRings(kiln, () => 0);
        Assert.Equal(0, Drawn(ground));
        var rings = kiln.Last.Rings;
        Assert.Equal(3, rings.Length);
        Assert.Equal(new WorldPosition(2, 5.25, 3.25), kiln.Last.At); // on the wall
        Assert.Equal(2, rings[0].Radius);                             // 4 cells of half a metre
        Assert.Equal(TargetLook.BrushDig.WithAlpha(0), rings[0].Colour.WithAlpha(0));
        Assert.Equal(2 * TargetLook.CoreSoft, rings[1].Radius, 6);
        Assert.InRange(rings[2].Radius, 2 * TargetLook.DabPulseFrom, 2 * TargetLook.DabPulseTo);
    }

    [Fact]
    public void Everywhere_else_the_circles_are_as_before()
    {
        int circles = Drawn(null);
        Assert.True(circles >= 3 * TargetLook.MinSegments, $"{circles} lines");
        long now = 0;
        var kiln = new Fake { CanDraw = false };
        using var ground = new GroundRings(kiln, () => now);
        Drawn(ground);
        now = GroundRings.WarmUpMs;
        Assert.Equal(circles, Drawn(ground));                               // no scene depth
        kiln.CanDraw = true;
        Assert.Equal(Drawn(null, lift: 3), Drawn(ground, lift: 3));         // floating over the ground
        Assert.Equal(Drawn(null, air: true), Drawn(ground, air: true));     // no ground in reach
        ground.EndFrame();
        Assert.True(kiln.Last.Hidden || kiln.Last.Places == 0);
    }

    // ---------------------------------------------------------------- finding Kiln's own

    private readonly record struct ARing(Vector3 Center, float Radius, Color Color, float Width = 2f, float Fill = 0f);
    private sealed record AnOptions { public WorldPosition Origin { get; init; } public bool Hidden { get; init; } public int Priority { get; init; } }
    private sealed class ABatch(ARing[] rings, AnOptions? options, string? name) : IDisposable
    {
        public ARing[] Rings = rings;
        public AnOptions? Options = options;
        public string? Name = name;
        public bool Disposed;
        public bool CanDraw => Options is { Hidden: false };
        public WorldFaceBatchState State => Disposed ? WorldFaceBatchState.Ended : WorldFaceBatchState.Live;
        public WorldFaceBatchReason SetRings(ReadOnlySpan<ARing> rings) { Rings = rings.ToArray(); return WorldFaceBatchReason.None; }
        public WorldFaceBatchReason SetOptions(AnOptions options) { Options = options; return WorldFaceBatchReason.None; }
        public void Dispose() => Disposed = true;
    }
    private static class ARender
    {
        public static ABatch? Last;
        public static bool RingsAvailable => true;
        public static ABatch CreateRings(ReadOnlySpan<ARing> rings, AnOptions? options = null, string? displayName = null) => Last = new(rings.ToArray(), options, displayName);
    }
    private static class NoCreate { public static bool RingsAvailable => true; }
    private static class OtherArguments { public static bool RingsAvailable => true; public static ABatch? CreateRings(ARing[] rings, AnOptions? options, string? displayName) => null; }
    private static class OtherBatch { public static bool RingsAvailable => true; public static IDisposable? CreateRings(ReadOnlySpan<ARing> rings, AnOptions? options, string? displayName) => null; }

    [Fact]
    public void Kiln_s_rings_are_found_by_name_and_only_when_everything_fits()
    {
        var found = KilnRingBackend.Find(typeof(ARender))!;
        Assert.True(found.Available);
        var batch = found.Create([Ring, new(.5, White, 1)], new(1, 2, 3));
        var made = ARender.Last!;
        Assert.Equal([new ARing(default, 2, White, 2, 0), new ARing(default, .5f, White, 1, 0)], made.Rings);
        Assert.Equal(new AnOptions { Origin = new(1, 2, 3), Priority = KilnRingBackend.Priority }, made.Options);
        Assert.False(string.IsNullOrEmpty(made.Name));
        Assert.True(batch.CanDraw && batch.Live);
        batch.Set([Ring with { Radius = 7 }]);
        batch.Place(new(4, 5, 6), hidden: true);
        Assert.Equal(7, Assert.Single(made.Rings).Radius);
        Assert.Equal(new AnOptions { Origin = new(4, 5, 6), Hidden = true, Priority = KilnRingBackend.Priority }, made.Options);
        Assert.False(batch.CanDraw);
        batch.Dispose();
        Assert.False(batch.Live);
        foreach (var type in new[] { typeof(NoCreate), typeof(OtherArguments), typeof(OtherBatch), typeof(object) }) Assert.Null(KilnRingBackend.Find(type));
        // The Kiln these tests build against: there from 33.27 on.
        Assert.Equal(typeof(Render).GetMethod("CreateRings") is not null, KilnRingBackend.Find(typeof(Render)) is not null);
    }
}
