using System.Numerics;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>s3-brush review: a brush reaches only so far from the player (the group's brush reach; admins: no limit), and its
/// view ray starts at the player's camera.</summary>
public sealed class BrushReachTests
{
    private const string TooFar = "That's too far away to brush.";
    private static readonly EntityId Ada = new(3), Root = new(5);
    private readonly FakeWorld world = new() { Solid = c => c.Y < 0 };
    private readonly FakeLocator locator = new();
    private readonly ShaperServerSettings settings = new();
    private readonly RequestPipeline pipe;
    private uint next;

    public BrushReachTests()
    {
        var registry = new OperationRegistry();
        var services = new ShaperServices(world, new FakeGuard(), locator, () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        var perms = new FakePermissions();
        perms.Grant(Ada, ShaperNodes.Use);
        perms.Grant(Root, ShaperNodes.Admin);
        pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies(), () => 0);
        locator.Positions[Ada.Value] = new WorldPosition(0, 0, 0);
        locator.Positions[Root.Value] = new WorldPosition(0, 0, 0);
    }

    private async Task<string> Dab(EntityId who, params (string Key, string Value)[] args)
    {
        var a = new ShaperArgs().Set("kind", "dig").Set("radius", 2);
        foreach (var (k, v) in args) a.Set(k, v);
        return (await pipe.Submit(new ShaperCaller(who, "p"), new ShaperRequest(++next, "brush", null, a, RequestFlags.Preview, 7))).Text;
    }

    private static (string, string) Ray(double x, double y, double z, Vector3 dir) =>
        (BrushAim.RayKey, BrushAim.FormatRay(new WorldPosition(x, y, z), Vector3.Normalize(dir)));

    [Fact]
    public async Task Builders_reach_128_m_and_their_size_from_where_they_stand()
    {
        Assert.Equal(128, settings.Builder.BrushReachMetres);
        Assert.Equal(0, settings.Admin.BrushReachMetres);
        Assert.NotEqual(TooFar, await Dab(Ada, ("at", "200,0,0")));   // 100 m east
        Assert.Equal(TooFar, await Dab(Ada, ("at", "400,0,0")));      // 200 m east
        Assert.NotEqual(TooFar, await Dab(Ada, ("at", "257,0,0")));   // 128.5 m: within 128 m and a 1 m brush
        Assert.Equal(TooFar, await Dab(Ada, ("at", "262,0,0")));      // 131 m
        Assert.Equal(TooFar, await Dab(Ada, ("at", "0,300,0")));      // straight up counts too
    }

    [Fact]
    public async Task The_view_ray_starts_at_the_player_and_lands_within_reach()
    {
        Assert.NotEqual(TooFar, await Dab(Ada, Ray(0, 2, 0, new Vector3(1, -0.1f, 0))));
        Assert.Equal(TooFar, await Dab(Ada, Ray(20, 2, 0, new Vector3(0, -1, 0))));      // a ray from 20 m away
        Assert.NotEqual(TooFar, await Dab(Ada, Ray(6, 2, 0, new Vector3(0, -1, 0))));    // the camera a few metres back
        settings.Builder.BrushReachMetres = 50;
        // A ray that starts at the player but lands 100 m away (grazing the ground).
        Assert.Equal(TooFar, await Dab(Ada, Ray(0, 1, 0, new Vector3(100, -1, 0))));
        Assert.NotEqual(TooFar, await Dab(Ada, Ray(0, 1, 0, new Vector3(40, -1, 0))));
        Assert.Equal(TooFar, await Dab(Ada, Ray(0, 1, 0, new Vector3(1, -1, 0)), ("lift", "200"))); // lifted 100 m up
    }

    [Fact]
    public async Task Admins_and_the_group_setting_decide_and_an_unknown_position_is_not_measured()
    {
        Assert.NotEqual(TooFar, await Dab(Root, ("at", "400,0,0")));
        settings.Builder.BrushReachMetres = 300;
        Assert.NotEqual(TooFar, await Dab(Ada, ("at", "400,0,0")));
        settings.Builder.BrushReachMetres = 128;
        locator.Positions.Remove(Ada.Value); // nowhere to measure from: the other checks still apply
        Assert.NotEqual(TooFar, await Dab(Ada, ("at", "400,0,0")));
    }
}
