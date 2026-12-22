using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Core.Ops;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Panel;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>The Wedge (HTR and Wulfhram, 12-21): <c>//wedge</c>, its facing and angle, the default facing toward the player,
/// the card's options, R while aimed, the aimed ghost and the slope readout.</summary>
public sealed class WedgeTests
{
    private static readonly EntityId Root = new(5);
    private const byte Stone = 9, Brick = 200;
    private readonly FakeWorld world = new() { ApplyEdits = true };
    private readonly FakePermissions perms = new();
    private readonly FakeReplies replies = new();
    private readonly FakeLocator locator = new();
    private readonly OperationRegistry registry = new();
    private readonly ShaperServerSettings settings = new();
    private readonly RequestPipeline pipe;
    private uint nextId = 1;

    public WedgeTests()
    {
        var services = new ShaperServices(world, new FakeGuard(), locator, () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), replies);
        perms.Grant(Root, ShaperNodes.Admin);
    }

    private async Task Select(int x0, int y0, int z0, int x1, int y1, int z1)
    {
        Assert.True((await Run("pos1", RequestFlags.None, $"{x0},{y0},{z0}")).Ok);
        Assert.True((await Run("pos2", RequestFlags.None, $"{x1},{y1},{z1}")).Ok);
    }

    private Task<OperationOutcome> Run(string op, RequestFlags flags, params string[] words)
    {
        var p = KilnShaper.CommandLine.ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
        return pipe.Submit(new ShaperCaller(Root, "root"), new ShaperRequest(nextId++, p.Op, null, p.Args, flags | p.Flags, 1));
    }

    /// <summary>Applies a wedge and returns each column's filled height (whole cells counted with fill), from the low side.</summary>
    private async Task<Dictionary<CellPos, Voxel>> Apply(params string[] words)
    {
        world.Written.Clear();
        var r = await Run("wedge", RequestFlags.None, words);
        Assert.True(r.Ok, r.Text);
        return new(world.Written);
    }

    private static int Column(Dictionary<CellPos, Voxel> cells, int x, int z) => cells.Count(kv => kv.Key.X == x && kv.Key.Z == z && (kv.Value.IsBuilding || kv.Value.Fill != 0));

    // ---- the command ----

    [Fact]
    public async Task Facing_names_the_low_side_in_world_axes()
    {
        // 4 along x, 4 high, 1 deep. facing=west: low at -x, so the columns grow toward +x.
        await Select(0, 0, 0, 3, 3, 0);
        var west = await Apply($"{Brick}", "facing=west");
        Assert.Equal([1, 2, 3, 4], Enumerable.Range(0, 4).Select(x => Column(west, x, 0)));
        await Select(0, 0, 5, 3, 3, 5);
        var east = await Apply($"{Brick}", "facing=e");
        Assert.Equal([4, 3, 2, 1], Enumerable.Range(0, 4).Select(x => Column(east, x, 5)));
        // North is +z (Kiln's and Shaper's north): low at +z.
        await Select(10, 0, 0, 10, 3, 3);
        var north = await Apply($"{Brick}", "facing=north");
        Assert.Equal([4, 3, 2, 1], Enumerable.Range(0, 4).Select(z => Column(north, 10, z)));
        await Select(20, 0, 0, 20, 3, 3);
        var south = await Apply($"{Brick}", "facing=s");
        Assert.Equal([1, 2, 3, 4], Enumerable.Range(0, 4).Select(z => Column(south, 20, z)));
    }

    [Fact]
    public async Task Angle_presets_and_the_plateau_work_from_the_command()
    {
        await Select(0, 0, 0, 7, 3, 0);
        var plateau = await Apply($"{Brick}", "facing=west", "angle=45");
        Assert.Equal([1, 2, 3, 4, 4, 4, 4, 4], Enumerable.Range(0, 8).Select(x => Column(plateau, x, 0)));
        await Select(0, 0, 5, 7, 3, 5);
        var free = await Apply($"{Brick}", "facing=west", "angle=free");
        Assert.Equal([1, 1, 2, 2, 3, 3, 4, 4], Enumerable.Range(0, 8).Select(x => Column(free, x, 5)));
        await Select(0, 0, 10, 7, 3, 10);
        var typed = await Apply($"{Brick}", "facing=west", "angle=20°");
        Assert.Equal([0, 1, 1, 1, 2, 2, 3, 3], Enumerable.Range(0, 8).Select(x => Column(typed, x, 10)));
    }

    [Theory]
    [InlineData("facing=up", "\"up\"")]
    [InlineData("facing=sideways", "\"sideways\"")]
    [InlineData("angle=90", "\"90\"")]
    [InlineData("angle=steep", "\"steep\"")]
    [InlineData("angle=0", "\"0\"")]
    public async Task Bad_facing_or_angle_is_refused_with_its_word(string word, string quoted)
    {
        await Select(0, 0, 0, 3, 3, 3);
        var r = await Run("wedge", RequestFlags.Preview, $"{Stone}", word);
        Assert.False(r.Ok);
        Assert.Equal(RefusalCode.BadArguments, r.Code);
        Assert.Contains(quoted, r.Text);
        Assert.DoesNotContain("ops.wedge", r.Text); // a real sentence, not a missing key
    }

    [Fact]
    public async Task Terrain_slopes_are_smooth_and_buildings_whole_and_unpainted()
    {
        await Select(0, 0, 0, 3, 0, 0);
        var ground = await Apply($"{Stone}", "facing=west");
        Assert.Equal([64, 128, 191, 255], Enumerable.Range(0, 4).Select(x => (int)ground[new(x, 0, 0)].Fill));
        await Select(0, 0, 5, 3, 0, 5);
        var blocks = await Apply($"{Brick}", "facing=west");
        Assert.Equal(3, blocks.Count);
        Assert.All(blocks.Values, v => { Assert.Equal(Brick, v.Material); Assert.Equal(0, v.Fill); });
    }

    [Fact]
    public async Task With_no_facing_the_low_side_faces_where_the_player_looks_from()
    {
        await Select(0, 0, 0, 3, 3, 0);
        // Looking east (+x): the player stands to the west, so the low side is west.
        locator.Aims[Root.Value] = new Vector3(1, -.3f, .2f);
        var cells = await Apply($"{Brick}");
        Assert.Equal([1, 2, 3, 4], Enumerable.Range(0, 4).Select(x => Column(cells, x, 0)));
        // "me" is the same as none.
        await Select(0, 0, 5, 3, 3, 5);
        locator.Aims[Root.Value] = new Vector3(-1, 0, 0);
        var me = await Apply($"{Brick}", "facing=me");
        Assert.Equal([4, 3, 2, 1], Enumerable.Range(0, 4).Select(x => Column(me, x, 5)));
    }

    [Fact]
    public async Task Without_an_aim_the_low_side_faces_where_the_player_stands()
    {
        await Select(0, 0, 0, 0, 3, 3);
        // Standing far to the north (+z) of the area: low at +z.
        locator.Positions[Root.Value] = new WorldPosition(0.25, 0, 20);
        var cells = await Apply($"{Brick}");
        Assert.Equal([4, 3, 2, 1], Enumerable.Range(0, 4).Select(z => Column(cells, 0, z)));
    }

    [Fact]
    public async Task A_sized_wedge_stands_on_the_floor_like_a_column()
    {
        await Select(0, 0, 0, 20, 20, 20);
        var r = await Run("wedge", RequestFlags.Preview, $"{Brick}", "radius=2", "height=5", "facing=west");
        Assert.True(r.Ok, r.Text);
        var cells = await Apply($"{Brick}", "radius=2", "height=5", "facing=west");
        Assert.Equal(0, cells.Keys.Min(p => p.Y));
        Assert.Equal(4, cells.Keys.Max(p => p.Y));
        Assert.Equal(8, cells.Keys.Min(p => p.X));
        Assert.Equal(12, cells.Keys.Max(p => p.X));
        Assert.Equal(5, Column(cells, 12, 10));
    }

    [Fact]
    public void Every_wedge_text_is_in_every_language()
    {
        foreach (var language in new[] { ShaperLocale.English, "ko" })
            foreach (var key in new[] { "ops.wedge.name", "ops.wedge.usage", "ops.wedge.doesnt_fit", "ops.wedge.bad_facing", "ops.wedge.bad_angle",
                "tools.shapes.variants.wedge", "panel.strip.slope", "panel.shapes.wedge_face_me", "panel.shapes.wedge_sink_note" })
                Assert.NotEqual(key, ShaperLocale.In(language, key));
        Assert.Equal(new WedgeOperation().Usage, ShaperLocale.In(ShaperLocale.English, "ops.wedge.usage"));
        Assert.Contains("wedge", ShaperLocale.In(ShaperLocale.English, "ops.wedge.doesnt_fit"));
    }

    // ---- options, pure ----

    [Theory]
    [InlineData("north", ShaperFace.North)]
    [InlineData("N", ShaperFace.North)]
    [InlineData("east", ShaperFace.East)]
    [InlineData("e", ShaperFace.East)]
    [InlineData(" south ", ShaperFace.South)]
    [InlineData("w", ShaperFace.West)]
    public void Facing_words_and_letters_parse(string word, ShaperFace expected)
    {
        Assert.True(WedgeOptions.TryFacing(word, out var low));
        Assert.Equal(expected, low);
    }

    [Fact]
    public void Facing_me_or_none_is_the_default_and_up_down_are_not_sides()
    {
        Assert.True(WedgeOptions.TryFacing(null, out var none) && none is null);
        Assert.True(WedgeOptions.TryFacing("me", out var me) && me is null);
        Assert.True(WedgeOptions.TryFacing("look", out var look) && look is null);
        Assert.False(WedgeOptions.TryFacing("up", out _));
        Assert.False(WedgeOptions.TryFacing("+x", out _));
        Assert.True(WedgeOptions.TryAngle("free", out int f) && f == 0);
        Assert.True(WedgeOptions.TryAngle(null, out int n) && n == 0);
        Assert.True(WedgeOptions.TryAngle("1", out int one) && one == 1);
        Assert.True(WedgeOptions.TryAngle("89°", out int most) && most == 89);
        Assert.False(WedgeOptions.TryAngle("89.5", out _));
        Assert.False(WedgeOptions.TryAngle("-15", out _));
    }

    [Theory]
    // The camera's yaw as a forward vector (x east, z north). The low side is behind the look, toward the player.
    [InlineData(0, ShaperFace.South)]      // looking north
    [InlineData(90, ShaperFace.West)]      // looking east
    [InlineData(180, ShaperFace.North)]    // looking south
    [InlineData(270, ShaperFace.East)]     // looking west
    [InlineData(30, ShaperFace.South)]     // snapped to the nearest of four
    [InlineData(60, ShaperFace.West)]
    [InlineData(-100, ShaperFace.East)]
    public void The_default_facing_follows_the_camera_yaw(double yawFromNorth, ShaperFace low)
    {
        double a = yawFromNorth * Math.PI / 180;
        Assert.Equal(low, WedgeOptions.FromLook(Math.Sin(a), Math.Cos(a)));
    }

    [Fact]
    public void Straight_down_has_no_facing_and_turning_goes_round_four_sides()
    {
        Assert.Null(WedgeOptions.FromLook(0, 0));
        Assert.Equal(ShaperFace.East, WedgeOptions.Turn(ShaperFace.North, 1));
        Assert.Equal(ShaperFace.North, WedgeOptions.Turn(ShaperFace.West, 1));
        Assert.Equal(ShaperFace.West, WedgeOptions.Turn(ShaperFace.North, -1));
        Assert.Equal(ShaperFace.South, WedgeOptions.Turn(ShaperFace.North, 6));
        Assert.Equal(7, WedgeOptions.Run(ShaperFace.East, 7, 3));
        Assert.Equal(3, WedgeOptions.Run(ShaperFace.North, 7, 3));
    }

    [Fact]
    public void The_readout_says_the_angle_and_the_rise_per_block()
    {
        Assert.Equal((27, "0.5"), WedgeReadout.Numbers(8, 4, 0));
        Assert.Equal((45, "1"), WedgeReadout.Numbers(8, 8, 0));
        Assert.Equal((30, "0.58"), WedgeReadout.Numbers(8, 4, 30));
        Assert.Equal((60, "1.73"), WedgeReadout.Numbers(3, 9, 60));
        Assert.Equal((32, "0.62"), WedgeReadout.Numbers(13, 8, 0));
        Assert.Equal("Slope 27° · rises 0.5 per block", WedgeReadout.Text(8, 4, 0));
        Assert.Equal("", WedgeReadout.Text(0, 4, 0));
        // Made once for the same numbers (the strip and card ask every frame).
        var readout = new WedgeReadout();
        var first = readout.For(8, 4, 0);
        Assert.Same(first, readout.For(8, 4, 0));
        Assert.NotSame(first, readout.For(8, 5, 0));
    }

    [Fact]
    public void The_ghost_shows_the_slope_and_its_plateau()
    {
        Assert.Equal((1d, 1d), WedgeGhost.Profile(8, 4, 0));
        var (runAt, topAt) = WedgeGhost.Profile(8, 4, 45);
        Assert.Equal(.5, runAt, 9); Assert.Equal(1, topAt, 9);
        (runAt, topAt) = WedgeGhost.Profile(8, 8, 15);
        Assert.Equal(1, runAt, 9); Assert.Equal(Math.Tan(Math.PI / 12), topAt, 6);
        var shape = AimShape.Of("wedge", new Dictionary<string, string> { ["radius"] = "2", ["height"] = "5", ["facing"] = "east", ["angle"] = "30" }, 0);
        Assert.Equal(AimShapeKind.Column, shape.Kind);
        Assert.Equal(ShaperFace.East, shape.WedgeLow);
        Assert.Equal(30, shape.WedgeDegrees);
        Assert.Equal(new CellBox(8, 0, 8, 5, 5, 5), shape.Box(new CellPos(10, 0, 10)));
        // Face me: the camera's side.
        Assert.Equal(ShaperFace.South, AimShape.Of("wedge", new Dictionary<string, string> { ["facing"] = "me" }, 0, ShaperFace.South).WedgeLow);
        Assert.Null(AimShape.Of("pyramid", null, 0, ShaperFace.South).WedgeLow);
    }

    // ---- the panel ----

    [Fact]
    public void The_Wedge_tile_comes_right_after_the_Pyramid()
    {
        var ids = ShapeChoices.All.Select(s => s.Id).ToList();
        Assert.Equal(ids.IndexOf("pyramid") + 1, ids.IndexOf("wedge"));
        Assert.Equal(GenerateKind.Wedge, ShapeChoices.All.Single(s => s.Id == "wedge").Shape);
        Assert.Equal("Wedge", ShapeChoices.All.Single(s => s.Id == "wedge").Name);
        var tile = ShaperJobs.ById("shapes")!.Variants.Single(v => v.Op == "wedge");
        Assert.Equal("shapes.wedge", tile.Id);
        Assert.True(tile.NeedsMaterial);
        Assert.Contains("wedge", ShaperToolIds.ShapeTools);
        Assert.True(PanelArt.HasGlyph("wedge.me") && PanelArt.HasGlyph("wedge.north") && PanelArt.HasGlyph("wedge.west"));
        Assert.True(ShaperPanel.SafePicture(ShaperPanel.ShapeThumbnail(ShapeChoices.All.Single(s => s.Id == "wedge"))));
    }

    private static ShaperPanel Panel(PanelSessionTests.Session session, ShaperFace? look) =>
        new(session) { WedgeLook = () => look, EscapeToast = _ => { } };

    [Fact]
    public void An_area_wedge_sends_the_side_the_camera_faces_and_the_slope()
    {
        var session = new PanelSessionTests.Session();
        using var p = Panel(session, ShaperFace.West);
        Assert.True(p.Choose("shapes", "shapes.wedge"));
        p.FitMarkedArea(true);
        var draft = p.DraftFor(ShaperJobs.ById("shapes")!.Variants.Single(v => v.Op == "wedge"));
        Assert.Equal("west", draft.Parameters![ShaperToolIds.Facing]);
        Assert.Equal("free", draft.Parameters[ShaperToolIds.Angle]);
        Assert.False(draft.Parameters.ContainsKey(ShaperToolIds.Radius));
        p.SetWedge("n", 45);
        draft = p.DraftFor(ShaperJobs.ById("shapes")!.Variants.Single(v => v.Op == "wedge"));
        Assert.Equal("north", draft.Parameters![ShaperToolIds.Facing]);
        Assert.Equal("45", draft.Parameters[ShaperToolIds.Angle]);
        Assert.Equal(("north", 45), p.WedgeChoice);
        // Bad values from outside are ignored (the pickers can't make them).
        p.SetWedge("up", 45); p.SetWedge("n", 90);
        Assert.Equal(("north", 45), p.WedgeChoice);
    }

    [Fact]
    public void An_aimed_wedge_faces_the_camera_at_the_click_and_R_turns_it()
    {
        var session = new PanelSessionTests.Session();
        var look = ShaperFace.South;
        using var p = new ShaperPanel(session) { WedgeLook = () => look, EscapeToast = _ => { } };
        Assert.True(p.Choose("shapes", "shapes.wedge"));
        var tool = Assert.IsAssignableFrom<IShaperTool>(p.ArmedTool);
        Assert.Contains("Slope", tool.Summary);
        Assert.Same(tool.Summary, tool.Summary); // made once per setting, not per frame
        // The ghost faces where the camera is now.
        Assert.Equal(ShaperFace.South, Assert.IsAssignableFrom<IAimLookTool>(tool).AimLook.Shape!.Value.WedgeLow);
        look = ShaperFace.East;
        Assert.Equal(ShaperFace.East, Assert.IsAssignableFrom<IAimLookTool>(tool).AimLook.Shape!.Value.WedgeLow);
        // The click sends the side resolved then, so the preview and Enter agree.
        tool.Primary(new(new(10, 0, 10), false, KeyMods.None, false));
        var sent = Assert.Single(session.Sent);
        Assert.Equal("wedge", sent.Op);
        Assert.Equal("east", sent.Args.GetString(ShaperToolIds.Facing));
        Assert.Equal(new CellBox(6, 0, 6, 9, 8, 9), sent.Selection!.Bounds);
        // R: a quarter turn on from east is south, and the preview is asked again at the same spot.
        var turn = Assert.IsAssignableFrom<IShaperTurnTool>(tool);
        Assert.True(turn.Turn(1));
        Assert.Equal("south", session.Sent[^1].Args.GetString(ShaperToolIds.Facing));
        Assert.Equal("10,0,10", session.Sent[^1].Args.GetString("at"));
        Assert.Equal("south", p.WedgeChoice.Facing);
    }

    [Fact]
    public void R_still_turns_the_clipboard_for_every_other_tool()
    {
        var session = new PanelSessionTests.Session();
        using var p = Panel(session, ShaperFace.South);
        Assert.True(p.Choose("shapes", "shapes.pyramid"));
        Assert.False(Assert.IsAssignableFrom<IShaperTurnTool>(p.ArmedTool).Turn(1));
        Assert.Empty(session.Sent);
    }

    [Fact]
    public void Q_wheel_sinks_an_aimed_wedge_before_it_is_placed()
    {
        var session = new PanelSessionTests.Session();
        using var p = Panel(session, ShaperFace.North);
        Assert.True(p.Choose("shapes", "shapes.wedge"));
        var tool = p.ArmedTool!;
        Assert.True(tool.TryWheel(-3, KeyMods.None, true));
        tool.Primary(new(new(10, 0, 10), false, KeyMods.None, false));
        Assert.Equal(-3, Assert.Single(session.Sent).Selection!.Bounds.Y);
        Assert.Equal("north", session.Sent[0].Args.GetString(ShaperToolIds.Facing));
    }

    [Fact]
    public void The_strip_shows_an_area_wedge_s_slope_while_it_is_sized()
    {
        var session = new PanelSessionTests.Session
        {
            Selection = new(1, new(SelectionShape.Cuboid, new(0, 0, 0, 8, 4, 3), 1, []), new(0, 0, 0), new(7, 3, 2), 96),
        };
        using var p = Panel(session, ShaperFace.West);
        Assert.True(p.Choose("shapes", "shapes.wedge"));
        p.FitMarkedArea(true);
        Assert.True(p.Choose("shapes", "shapes.wedge"));
        p.Hold();
        var (_, settings) = p.StripText();
        Assert.Equal("8 × 4 × 3 cells · Slope 27° · rises 0.5 per block", settings);
        Assert.Same(settings, p.StripText().Settings);
        p.SetWedge("north", 0); // along z the run is 3: atan(4/3)
        Assert.Equal("8 × 4 × 3 cells · Slope 53° · rises 1.33 per block", p.StripText().Settings);
    }
}
