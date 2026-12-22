using System.Numerics;
using System.Reflection;
using Kiln;
using KilnHarness = Kiln.TestKit.KilnHarness;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using KilnShaper.Tools;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>s3-brush seam for the hologram lane (s5-holo): <see cref="HeldBrush"/>, its <see cref="HeldBrush.DabArgs"/>, and
/// brush previews that land like dabs and say where.</summary>
[Collection(HeldBrushCollection.Name)]
public sealed class HeldBrushTests : IDisposable
{
    public HeldBrushTests() => HeldBrush.Reset();
    public void Dispose() => HeldBrush.Reset();

    private static readonly AimRay Ray = new(new WorldPosition(1, 2, 3), Vector3.UnitZ, Solid: new CellPos(4, -1, 6), Outside: new CellPos(4, 0, 6));
    private static ShaperToolClick Click => new(new CellPos(4, 0, 6), false, KeyMods.None, false) { Ray = Ray };

    [Fact]
    public void Dab_args_are_exactly_what_a_dab_there_would_send()
    {
        var preset = new BrushPreset("dig", 6, 0.5, "smooth", Mask: "surface");
        HeldBrush.Set(active: true, dabbing: false, preset, lift: 2, aim: Click, stroke: 41);
        var args = HeldBrush.DabArgs(Click)!;
        var session = new PanelSessionTests.Session();
        var tool = new BrushDabTool(session, new Panel.PanelDraft("brush", Parameters: preset.Write(new()).Items.ToDictionary()));
        tool.TryWheel(2, KeyMods.None, vertical: true);
        tool.Primary(Click);
        var sent = session.Sent[0].Args;
        foreach (var key in new[] { "kind", "radius", "size", "strength", "falloff", "mask", "at", "center", BrushAim.RayKey, BrushAim.LiftKey })
            Assert.Equal(sent.Get(key), args.Get(key));
        Assert.Equal("4,1,6", args.Get("at"));
        Assert.Equal(42, args.GetLong(BrushAim.StrokeKey)); // a new press is the next stroke
        Assert.Equal(41, HeldBrush.DabArgs(Click with { Repeat = true })!.GetLong(BrushAim.StrokeKey));
        Assert.Null(HeldBrush.DabArgs(new ShaperToolClick(default, true, KeyMods.None, false))); // in the air, no ray: no dab
        HeldBrush.Reset();
        Assert.Null(HeldBrush.DabArgs(Click)); // no brush in hand: no dab
    }

    [Fact]
    public void The_hologram_flag_is_cleared_with_the_brush_and_the_grid_converts_landings()
    {
        HeldBrush.HologramShowing = true;
        HeldBrush.Reset();
        Assert.False(HeldBrush.HologramShowing);
        int v = HeldBrush.Version;
        HeldBrush.UseGrid(new ShaperGrid(0.5, new WorldPosition(10, 0, 0)));
        Assert.NotEqual(v, HeldBrush.Version);
        Assert.Equal(new WorldPosition(10.25, -0.25, 0.25), HeldBrush.Grid.CenterOf(new CellPos(0, -1, 0)));
        HeldBrush.UseGrid(ShaperGrid.Default);
    }

    [Fact]
    public void Version_bumps_on_active_settings_and_lift_but_not_on_aim_or_dabbing()
    {
        int v0 = HeldBrush.Version;
        HeldBrush.Set(true, false, BrushPreset.Default, 0, Click, 1);
        int v1 = HeldBrush.Version;
        Assert.NotEqual(v0, v1);
        HeldBrush.Set(true, true, BrushPreset.Default, 0, Click with { Cell = new(9, 9, 9) }, 1);
        Assert.Equal(v1, HeldBrush.Version);
        Assert.True(HeldBrush.Dabbing);
        Assert.Equal(new CellPos(9, 9, 9), HeldBrush.Aim!.Value.Cell);
        HeldBrush.Set(true, false, BrushPreset.Default with { Size = 5 }, 0, Click, 1);
        Assert.NotEqual(v1, HeldBrush.Version);
        int v2 = HeldBrush.Version;
        HeldBrush.Set(true, false, BrushPreset.Default with { Size = 5 }, 3, Click, 1);
        Assert.NotEqual(v2, HeldBrush.Version);
        int v3 = HeldBrush.Version;
        HeldBrush.Reset();
        Assert.False(HeldBrush.Active);
        Assert.Null(HeldBrush.Aim);
        Assert.NotEqual(v3, HeldBrush.Version);
    }

    [Fact]
    public void A_snapshot_is_one_moment_and_answers_like_the_members()
    {
        HeldBrush.Set(true, false, new BrushPreset("smooth", 6, 0.5, "smooth"), 1, Click, 7);
        var then = HeldBrush.Snapshot();
        HeldBrush.Set(true, true, BrushPreset.Default, 0, null, 8);
        Assert.True(then.Active);
        Assert.False(then.Dabbing);
        Assert.Equal("smooth", then.Preset.Kind);
        Assert.Equal(1, then.Lift);
        Assert.Equal(Click, then.Aim);
        Assert.NotEqual(then.Version, HeldBrush.Version);
        Assert.Equal(8, then.DabArgs(Click)!.GetLong(BrushAim.StrokeKey));
        Assert.Equal("smooth", then.DabArgs(Click)!.Get("kind"));
        Assert.Equal("add", HeldBrush.DabArgs(Click)!.Get("kind"));
        Assert.Equal(HeldBrush.Snapshot().Version, HeldBrush.Version);
    }

    // ---- server: previews land like dabs ----

    private static (RequestPipeline Pipe, FakeWorld World, FakeReplies Replies) Server()
    {
        var world = new FakeWorld { Solid = c => c.Y < 0 };
        for (int x = -4; x <= 4; x++)
        for (int z = -4; z <= 4; z++)
        for (int y = -3; y <= -1; y++)
            world.Cells[new(x, y, z)] = Voxel.Of(5, 255);
        var registry = new OperationRegistry();
        var settings = new ShaperServerSettings();
        var services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        var perms = new FakePermissions();
        perms.Grant(new EntityId(5), ShaperNodes.Admin);
        var replies = new FakeReplies();
        return (new RequestPipeline(services, new ShaperPolicy(perms, () => settings), replies, () => 0), world, replies);
    }

    private static ShaperArgs Aimed(string kind, long stroke)
    {
        var dir = Vector3.Normalize(new Vector3(0, -1, 0));
        return new BrushPreset(kind, 1, 1, "none").Write(new ShaperArgs())
            .Set(BrushAim.RayKey, BrushAim.FormatRay(new WorldPosition(0.25, 10, 0.25), dir)).Set(BrushAim.StrokeKey, stroke);
    }

    [Fact]
    public async Task A_brush_preview_follows_the_ray_changes_nothing_and_says_where_it_landed()
    {
        var (pipe, world, replies) = Server();
        var r = await pipe.Submit(new ShaperCaller(new EntityId(5), "p"), new ShaperRequest(1, "brush", null, Aimed("dig", 3), RequestFlags.Preview, 7));
        Assert.True(r.Ok, r.Text);
        Assert.Equal("0,-1,0", r.Data!.Get(BrushAim.LandedKey));
        Assert.Equal(1, r.Data.GetDouble("radius"));
        Assert.Equal("0,1,0", r.Data.Get(BrushAim.FacingKey));
        world.AssertUntouched();
        Assert.NotEmpty(replies.Previews);
        Assert.Equal(255, world.Cells[new(0, -1, 0)].Fill);
        var dab = await pipe.Submit(new ShaperCaller(new EntityId(5), "p"), new ShaperRequest(2, "brush", null, Aimed("dig", 4), RequestFlags.None, 7));
        Assert.True(dab.Ok, dab.Text);
        Assert.Equal("0,-1,0", dab.Data!.Get(BrushAim.LandedKey));
        Assert.Null(dab.Data.Get(BrushAim.FacingKey)); // only a preview's ring asks for it
    }

    [Theory]
    [InlineData("add")]
    [InlineData("dig")]
    [InlineData("smooth")]
    public async Task A_brush_preview_on_a_wall_says_it_faces_sideways(string kind)
    {
        var (pipe, world, _) = Server();
        world.Cells.Clear();
        world.Solid = c => c.X >= 4 && Math.Abs(c.Y) < 12 && Math.Abs(c.Z) < 12;
        for (int x = 4; x <= 14; x++)
        for (int y = -11; y <= 11; y++)
        for (int z = -11; z <= 11; z++)
            world.Cells[new(x, y, z)] = Voxel.Of(5, (byte)(kind == "smooth" && x == 4 && (y + z & 1) == 0 ? 200 : 255));
        var args = new BrushPreset(kind, 5, 1, "none", Pattern: "5").Write(new ShaperArgs())
            .Set(BrushAim.RayKey, BrushAim.FormatRay(new WorldPosition(-1, .25, .25), Vector3.UnitX)).Set(BrushAim.StrokeKey, 3);
        var r = await pipe.Submit(new ShaperCaller(new EntityId(5), "p"), new ShaperRequest(1, "brush", null, args, RequestFlags.Preview, 7));
        Assert.True(r.Ok, r.Text);
        Assert.True(PlanView.PlanPickKeys.TryParseVector(r.Data!.Get(BrushAim.FacingKey), out var facing), r.Data.Get(BrushAim.FacingKey));
        Assert.InRange(Vector3.Dot(facing, -Vector3.UnitX), .99f, 1.001f);
    }

    [Fact]
    public async Task A_preview_never_sets_a_stroke_s_flatten_height()
    {
        var (pipe, world, _) = Server();
        for (int y = 0; y <= 3; y++) world.Cells[new(2, y, 0)] = Voxel.Of(5, 255); // a pillar the ray meets first
        world.Solid = null;
        var pillar = new BrushPreset("flatten", 1, 1, "none").Write(new ShaperArgs())
            .Set(BrushAim.RayKey, BrushAim.FormatRay(new WorldPosition(1.25, 10, 0.25), -Vector3.UnitY)).Set(BrushAim.StrokeKey, 5);
        // A preview over the pillar, then the stroke's first real dab on flat ground, then its second over the pillar.
        await pipe.Submit(new ShaperCaller(new EntityId(5), "p"), new ShaperRequest(1, "brush", null, pillar, RequestFlags.Preview, 7));
        await pipe.Submit(new ShaperCaller(new EntityId(5), "p"), new ShaperRequest(2, "brush", null, Aimed("flatten", 5), RequestFlags.None, 7));
        await pipe.Submit(new ShaperCaller(new EntityId(5), "p"), new ShaperRequest(3, "brush", null, pillar, RequestFlags.None, 7));
        Assert.Equal(0, world.Cells.GetValueOrDefault(new(2, 3, 0)).Fill); // levelled to the first dab's height, not the preview's
    }

    // ---- client: hologram misses never toast ----

    private sealed class Transport : IShaperTransport
    {
        public bool CanSend => true;
        public List<ShaperRequest> Requests { get; } = [];
        public void Hello(ShaperHello hello) { }
        public void Request(ShaperRequest request) => Requests.Add(request);
        public void Cancel(uint id) { }
    }

    [Fact]
    public void A_preview_that_misses_the_ground_never_raises_the_aim_hint_but_a_dab_does()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "held-brush-hint-test");
            using var client = new ShaperClient(null!, new Transport(), config);
            var hint = (HintOnce)typeof(ShaperClient).GetField("groundHint", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(client)!;
            uint preview = client.Send("brush", new ShaperArgs(), RequestFlags.Preview);
            client.OnRefusal(new ShaperRefusal(preview, "brush", RefusalCode.Nothing, BrushAim.NothingHit));
            Assert.True(hint.Show(BrushAim.NothingHit, Environment.TickCount64)); // still unshown: the preview's miss didn't use it
            var fresh = new HintOnce(1500);
            typeof(ShaperClient).GetField("groundHint", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(client, fresh);
            uint dab = client.Send("brush", new ShaperArgs());
            client.OnRefusal(new ShaperRefusal(dab, "brush", RefusalCode.Nothing, BrushAim.NothingHit));
            Assert.False(fresh.Show(BrushAim.NothingHit, Environment.TickCount64)); // the dab's miss showed it just now
        });
    }
}
