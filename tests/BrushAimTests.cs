using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Owner bug 12-04: "brushes appear to count your cameras distance from what it is brushing, it should apply the
/// stroke and effects on what it lands on". A dab follows the camera ray to the first ground or block (server side,
/// Kiln.Queries' voxel ray, at most <see cref="BrushAim.ReachMetres"/>), never a point in the air at the camera's distance.</summary>
public sealed class BrushAimTests
{
    private static readonly EntityId Root = new(5);
    private readonly FakeWorld world = new() { ApplyEdits = true };
    private readonly FakeReplies replies = new();
    private readonly ShaperServerSettings settings = new();
    private readonly RequestPipeline pipeline;
    private uint nextId;

    public BrushAimTests()
    {
        var registry = new OperationRegistry();
        var permissions = new FakePermissions();
        var services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        pipeline = new(services, new ShaperPolicy(permissions, () => settings), replies, () => 0);
        permissions.Grant(Root, ShaperNodes.Admin);
    }

    private Task<OperationOutcome> Dab(params string[] args)
    {
        var a = new ShaperArgs();
        foreach (string word in args)
        {
            int eq = word.IndexOf('=');
            a.Set(word[..eq], word[(eq + 1)..]);
        }
        return pipeline.Submit(new ShaperCaller(Root, "tester"), new ShaperRequest(++nextId, "brush", null, a, RequestFlags.None, 72));
    }

    private static string Ray(double ox, double oy, double oz, double tx, double ty, double tz)
    {
        var d = Vector3.Normalize(new Vector3((float)(tx - ox), (float)(ty - oy), (float)(tz - oz)));
        return BrushAim.FormatRay(new WorldPosition(ox, oy, oz), d);
    }

    /// <summary>The dab's centre, from the box the kernel read (the centre ± size + 1).</summary>
    private CellPos LastCentre(int size)
    {
        var read = world.Reads[^1];
        return new CellPos(read.X + size + 1, read.Y + size + 1, read.Z + size + 1);
    }

    // Ground: every cell below world y = 0 is solid as far as the ray looks; real cells near where the tests aim.
    private void FlatGround()
    {
        world.Solid = c => c.Y < 0;
        foreach (int cz in new[] { 0, 200 })
        for (int x = -4; x <= 4; x++)
        for (int z = cz - 4; z <= cz + 4; z++)
        for (int y = -3; y <= -1; y++)
            world.Cells[new(x, y, z)] = Voxel.Of(5, 255);
    }

    [Fact]
    public async Task A_crosshair_miss_at_long_range_still_lands_on_the_surface_cell()
    {
        FlatGround();
        // About 102 m away: far past the game crosshair's 7-31 m reach.
        var r = await Dab("kind=dig", "size=1", $"ray={Ray(0.25, 20, 0.1, 0.25, 0, 100.1)}");
        Assert.True(r.Ok, r.Text);
        Assert.Equal(new CellPos(0, -1, 200), LastCentre(1)); // the ground cell the ray met, not a point in the air
        Assert.Single(world.Rays);
    }

    [Fact]
    public async Task The_centre_does_not_change_with_camera_distance()
    {
        FlatGround();
        world.ApplyEdits = false; // the second dab meets the same untouched ground
        var dir = Vector3.Normalize(new Vector3(0, -20, 100));
        var far = new WorldPosition(0.25, 20, 0.1);
        var near = new WorldPosition(far.X + dir.X * 60, far.Y + dir.Y * 60, far.Z + dir.Z * 60);
        Assert.True((await Dab("kind=dig", "size=1", "ray=" + BrushAim.FormatRay(far, dir))).Ok);
        var fromFar = LastCentre(1);
        Assert.True((await Dab("kind=dig", "size=1", "ray=" + BrushAim.FormatRay(near, dir))).Ok);
        Assert.Equal(fromFar, LastCentre(1));
    }

    [Fact]
    public async Task No_hit_within_reach_makes_no_dab_and_says_aim_at_the_ground()
    {
        FlatGround();
        var sky = await Dab("kind=add", "size=1", "material=9", $"ray={Ray(0, 2, 0, 0, 50, 10)}");
        Assert.False(sky.Ok);
        Assert.Equal(RefusalCode.Nothing, sky.Code);
        Assert.Equal(BrushAim.NothingHit, sky.Text);
        // Ground 150 m away is past the brush's reach.
        var far = await Dab("kind=add", "size=1", "material=9", $"ray={Ray(0, 1, 0, 0, -0.01, 150)}");
        Assert.Equal(RefusalCode.Nothing, far.Code);
        Assert.Empty(world.Reads);
        Assert.Empty(world.Jobs);
    }

    [Theory]
    [InlineData("dig", -1)]
    [InlineData("smooth", -1)]
    [InlineData("paint", -1)]
    [InlineData("replace", -1)]
    [InlineData("flatten", -1)]
    [InlineData("add", 0)] // Add builds on the cell in front of the face it hit
    public async Task Each_brush_centres_on_its_own_cell(string kind, int y)
    {
        FlatGround();
        var r = await Dab($"kind={kind}", "size=1", "material=9", "from=5", $"ray={Ray(0.25, 10, 0.25, 0.25, 0, 0.25)}");
        Assert.NotEqual(BrushAim.NothingHit, r.Text); // flat ground may give smooth and flatten nothing to change
        Assert.Equal(new CellPos(0, y, 0), LastCentre(1));
    }

    [Fact]
    public async Task Add_takes_the_cell_in_front_of_the_face_it_hit_on_a_wall()
    {
        world.Solid = c => c.X >= 10; // a wall facing -x at world x = 5
        var r = await Dab("kind=add", "size=1", "material=9", $"ray={Ray(0, 1.25, 0.25, 20, 1.25, 0.25)}");
        Assert.NotEqual(BrushAim.NothingHit, r.Text);
        Assert.Equal(new CellPos(9, 2, 0), LastCentre(1));
        await Dab("kind=dig", "size=1", $"ray={Ray(0, 1.25, 0.25, 20, 1.25, 0.25)}");
        Assert.Equal(new CellPos(10, 2, 0), LastCentre(1));
    }

    [Fact]
    public async Task Lift_moves_a_landed_dab_up_or_down()
    {
        FlatGround();
        await Dab("kind=dig", "size=1", "lift=3", $"ray={Ray(0.25, 10, 0.25, 0.25, 0, 0.25)}");
        Assert.Equal(new CellPos(0, 2, 0), LastCentre(1));
    }

    [Fact]
    public async Task Flatten_keeps_the_height_of_the_first_landing_for_the_whole_stroke()
    {
        for (int x = -4; x <= 14; x++)
        for (int z = -4; z <= 4; z++)
        for (int y = -2; y <= -1; y++)
            world.Cells[new(x, y, z)] = Voxel.Of(5, 255);
        for (int y = 0; y <= 3; y++) world.Cells[new(10, y, 0)] = Voxel.Of(5, 255); // a pillar
        string ground = Ray(0.25, 10, 0.25, 0.25, 0, 0.25), pillar = Ray(5.25, 10, 0.25, 5.25, 0, 0.25);
        // Flat ground already is level: those dabs change nothing, but they set the stroke's height.
        await Dab("kind=flatten", "size=1", "stroke=7", "ray=" + ground);
        await Dab("kind=flatten", "size=1", "stroke=8", "ray=" + pillar); // a new stroke: its own height
        Assert.Equal(255, world.Cells[new(10, 3, 0)].Fill);
        await Dab("kind=flatten", "size=1", "stroke=9", "ray=" + ground);
        Assert.True((await Dab("kind=flatten", "size=1", "stroke=9", "ray=" + pillar)).Ok); // same stroke: the first height
        Assert.Equal(0, world.Cells.GetValueOrDefault(new(10, 3, 0)).Fill);
    }

    [Fact]
    public async Task Without_the_server_ray_a_dab_uses_the_crosshair_cell_and_otherwise_makes_no_change()
    {
        FlatGround();
        world.RaysKnown = false;
        Assert.True((await Dab("kind=dig", "size=1", "at=4,-1,4", $"ray={Ray(0.25, 10, 0.25, 0.25, 0, 0.25)}")).Ok);
        Assert.Equal(new CellPos(4, -1, 4), LastCentre(1));
        int reads = world.Reads.Count;
        var none = await Dab("kind=dig", "size=1", $"ray={Ray(0.25, 10, 0.25, 0.25, 0, 0.25)}");
        Assert.False(none.Ok);
        Assert.Equal(reads, world.Reads.Count);
    }

    [Theory]
    [InlineData("1,2,3")]
    [InlineData("1,2,3,0,0,0")]
    [InlineData("1,2,NaN,0,-1,0")]
    [InlineData("1,2,3,0,-Infinity,0")]
    public async Task A_bad_ray_is_refused_before_anything_is_read(string ray)
    {
        FlatGround();
        var r = await Dab("kind=dig", "size=1", "ray=" + ray);
        Assert.Equal(RefusalCode.BadArguments, r.Code);
        Assert.Empty(world.Rays);
        Assert.Empty(world.Reads);
    }

    // ---- the client ----

    private static ShaperArgs Settings(string kind) => new ShaperArgs().Set("kind", kind).Set("radius", 2).Set("strength", .5).Set("pattern", "9");

    private static BrushDabTool Tool(PanelSessionTests.Session session, string kind) =>
        new(session, new PanelDraft("brush", Parameters: Settings(kind).Items.ToDictionary()));

    [Fact]
    public void A_dab_sends_the_camera_ray_and_the_crosshair_cell_that_fits_its_brush()
    {
        var session = new PanelSessionTests.Session();
        var ray = new AimRay(new WorldPosition(1, 2, 3), Vector3.UnitZ, Solid: new CellPos(4, -1, 6), Outside: new CellPos(4, 0, 6));
        Tool(session, "dig").Primary(new ShaperToolClick(new CellPos(4, 0, 6), false, KeyMods.None, false) { Ray = ray });
        Tool(session, "add").Primary(new ShaperToolClick(new CellPos(4, -1, 6), false, KeyMods.None, false) { Ray = ray });
        Assert.Equal("4,-1,6", session.Sent[0].Args.Get("at"));
        Assert.Equal("4,0,6", session.Sent[1].Args.Get("at"));
        Assert.True(BrushAim.TryParseRay(session.Sent[0].Args.Get(BrushAim.RayKey), out var origin, out var dir));
        Assert.Equal(new WorldPosition(1, 2, 3), origin);
        Assert.Equal(Vector3.UnitZ, dir);
    }

    [Fact]
    public void Past_the_crosshair_s_reach_a_dab_sends_only_the_ray_never_the_air_point()
    {
        var session = new PanelSessionTests.Session();
        var ray = new AimRay(new WorldPosition(1, 2, 3), Vector3.UnitZ);
        Tool(session, "dig").Primary(new ShaperToolClick(new CellPos(9, 9, 9), true, KeyMods.None, false) { Ray = ray });
        var sent = Assert.Single(session.Sent);
        Assert.NotNull(sent.Args.Get(BrushAim.RayKey));
        Assert.Null(sent.Args.Get("at"));
        Assert.Null(sent.Args.Get("center"));
    }

    [Fact]
    public void No_hit_and_no_ray_sends_no_dab()
    {
        var session = new PanelSessionTests.Session();
        Tool(session, "add").Primary(new ShaperToolClick(new CellPos(9, 9, 9), true, KeyMods.None, false));
        Assert.Empty(session.Sent);
    }

    [Fact]
    public void A_press_starts_a_new_stroke_and_its_repeats_keep_it()
    {
        var session = new PanelSessionTests.Session();
        var tool = Tool(session, "flatten");
        var click = new ShaperToolClick(new CellPos(0, 0, 0), false, KeyMods.None, false);
        tool.Primary(click);
        tool.Primary(click with { Repeat = true });
        tool.Primary(click);
        long first = session.Sent[0].Args.GetLong(BrushAim.StrokeKey), repeat = session.Sent[1].Args.GetLong(BrushAim.StrokeKey);
        Assert.NotEqual(0, first);
        Assert.Equal(first, repeat);
        Assert.NotEqual(first, session.Sent[2].Args.GetLong(BrushAim.StrokeKey));
    }

    [Fact]
    public void Q_and_the_wheel_lift_a_landed_dab()
    {
        var session = new PanelSessionTests.Session();
        var tool = Tool(session, "dig");
        Assert.True(tool.TryWheel(2, KeyMods.None, vertical: true));
        var ray = new AimRay(new WorldPosition(1, 2, 3), Vector3.UnitZ, Solid: new CellPos(4, -1, 6), Outside: new CellPos(4, 0, 6));
        tool.Primary(new ShaperToolClick(new CellPos(4, 0, 6), false, KeyMods.None, false) { Ray = ray });
        Assert.Equal("4,1,6", session.Sent[0].Args.Get("at"));
        Assert.Equal(2, session.Sent[0].Args.GetInt(BrushAim.LiftKey));
    }

    [Fact]
    public void The_brush_ray_starts_at_the_character_so_near_and_far_cameras_cast_the_same_ray()
    {
        var f = Vector3.Normalize(new Vector3(0, -1, 2));
        var pivot = new WorldPosition(10, 5, 10);
        WorldPosition Camera(double d) => new(pivot.X - f.X * d, pivot.Y - f.Y * d, pivot.Z - f.Z * d);
        var near = ShaperAim.BrushRayOrigin(Camera(2), f, 2);
        var far = ShaperAim.BrushRayOrigin(Camera(9), f, 9);
        Assert.Equal(pivot.X, near.X, 4); Assert.Equal(pivot.Y, near.Y, 4); Assert.Equal(pivot.Z, near.Z, 4);
        Assert.Equal(near.X, far.X, 4); Assert.Equal(near.Y, far.Y, 4); Assert.Equal(near.Z, far.Z, 4);
        // A missing or silly camera distance never moves the start far from the camera.
        Assert.Equal(Camera(9), ShaperAim.BrushRayOrigin(Camera(9), f, double.NaN));
        var capped = ShaperAim.BrushRayOrigin(Camera(9), f, 1000);
        Assert.InRange(Math.Abs(capped.Z - Camera(9).Z), 0, ShaperAim.MaxCameraSkipMetres + 0.01);
    }

    [Fact]
    public void The_crosshair_s_ground_cells_are_the_cell_hit_and_the_one_in_front_of_its_face()
    {
        var g = ShaperGrid.Default;
        // The game moves its point 1 cm either way: both give the same cells.
        foreach (double y in new[] { 1.99, 2.01 })
        {
            var (solid, outside) = ShaperAim.GroundCells(g, new WorldPosition(1.2, y, 1.2), Vector3.UnitY);
            Assert.Equal(new CellPos(2, 3, 2), solid);
            Assert.Equal(new CellPos(2, 4, 2), outside);
        }
    }

    [Fact]
    public void The_aim_at_the_ground_hint_shows_once_per_stroke()
    {
        var hint = new HintOnce(quietMs: 1500);
        Assert.True(hint.Show("Aim at the ground to brush.", 0));
        Assert.False(hint.Show("Aim at the ground to brush.", 100));
        Assert.False(hint.Show("Aim at the ground to brush.", 1400)); // still the same held stroke
        Assert.True(hint.Show("Aim at the ground to brush.", 3000));  // a quiet gap: a new stroke
        Assert.True(hint.Show("Something else.", 3100));
    }
}
