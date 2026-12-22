using KilnShaper.Client;
using KilnShaper.Core.Ops;
using KilnShaper.Operations;
using KilnShaper.Panel;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Kiln;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>audit-ring: a shape placed by aiming is as big as its card says. What the click sends as its area, the ghost at the
/// aim and the cells the operation builds are the same box, for every shape (an oval taller than it is wide was cut to its
/// width, and a floor's ghost was a room high).</summary>
[Collection("PanelBrushFactory")]
public sealed class AimedShapeTests
{
    private static readonly CellPos At = new(40, 30, 50);

    public static TheoryData<string, int, int> Shapes()
    {
        var data = new TheoryData<string, int, int>();
        foreach (var v in ShaperJobs.ById("shapes")!.Variants)
            foreach (var (radius, height) in new[] { (4, 8), (4, 20), (4, 3), (3, 7), (4, 2), (1, 1) }) data.Add(v.Id, radius, height);
        return data;
    }

    [Theory, MemberData(nameof(Shapes))]
    public async Task A_shape_builds_exactly_the_box_its_click_sends_and_its_ghost_shows(string variant, int radius, int height)
    {
        var v = ShaperJobs.ById("shapes")!.Variants.Single(x => x.Id == variant);
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session) { Clock = () => 1000, EscapeToast = _ => { } };
        panel.SetMaterials([new(9, "Stone Block", "Blocks", new(77), new(1, 2, 3, 4))]);
        panel.SetGrid(.5, default);
        panel.SetMaterial(9);
        Assert.True(panel.Choose("shapes", variant));
        panel.SideNumber("size", radius);        // the fields the card's sliders set
        panel.SideNumber("level", height);
        var tool = panel.ArmedTool!;
        bool line = v.Op == "line";   // its first click says where it starts, its second where it ends
        if (line) tool.Primary(new(new(At.X - 2 * radius, At.Y - height + 1, At.Z - 3), false, KeyMods.None, false));
        // the ghost at the aim before the click
        var ghost = ((IAimLookTool)tool).AimLook.Shape!.Value.Box(At);
        tool.Primary(new(At, false, KeyMods.None, false));
        var sent = session.Sent.Last(s => s.Op == v.Op);
        var footprint = sent.Selection!.Bounds;
        Assert.Equal(footprint, ghost);

        // what the server builds in that footprint with the same numbers
        var cells = await Build(new ShaperRequest(1, sent.Op, sent.Selection, sent.Args, RequestFlags.None, sent.Seed));
        var built = Around(cells);
        if (v.Op == "wedge")
        {
            // its low edge runs out to nothing, so the last row or two may stay empty
            Assert.Equal((footprint.Y, footprint.SizeY), (built.Y, built.SizeY));
            Assert.All(cells, c => Assert.True(footprint.Contains(c)));
        }
        else Assert.Equal(footprint, built);

        // and as big as the card's numbers say
        Assert.Equal(2 * radius + 1, footprint.SizeX);
        if (line) Assert.Equal(new CellBox(At.X - 2 * radius, At.Y - height + 1, At.Z - 3, 2 * radius + 1, height, 4), footprint);
        else if (ShapeChoices.HasHeight(v.Op, v.Value)) Assert.Equal(height, footprint.SizeY);
        else Assert.Equal(ShapeChoices.IsFloor(v.Op, v.Value) ? 1 : 2 * radius + 1, footprint.SizeY);
    }

    [Theory]
    [InlineData("north", 9, 3)]
    [InlineData("south", 9, 1)]
    [InlineData("east", 3, 9)]
    [InlineData("west", 1, 9)]
    public async Task An_arch_with_a_side_and_a_depth_fills_the_box_the_hand_sends(string facing, int sizeX, int sizeZ)
    {
        // What the hand sends for a size 4, 6 high arch: that box, and the depth it has there.
        var box = new CellBox(At.X - sizeX / 2, At.Y, At.Z - sizeZ / 2, sizeX, 6, sizeZ);
        var cells = await Build(new ShaperRequest(1, "arch", new(Selections.SelectionShape.Cuboid, box, 1, []), new ShaperArgs().Set("material", 9).Set("radius", 4)
            .Set("height", 6).Set("thickness", 1).Set(ShaperToolIds.Facing, facing).Set(ShaperToolIds.Depth, Math.Min(sizeX, sizeZ)).Set(ShaperToolIds.Open, "1"), RequestFlags.None, 1));
        Assert.Equal(box, Around(cells));
    }

    public static TheoryData<ShaperFace, int, int> Arches()
    {
        var data = new TheoryData<ShaperFace, int, int>();
        foreach (var toward in new[] { ShaperFace.North, ShaperFace.East, ShaperFace.South, ShaperFace.West })
            foreach (var (radius, thickness) in new[] { (4, 1), (4, 2), (4, 3), (1, 1) }) data.Add(toward, radius, thickness);
        return data;
    }

    [Theory, MemberData(nameof(Arches))]
    public async Task An_arch_is_built_where_its_ghost_and_its_preview_stand_whichever_way_the_player_looks(ShaperFace toward, int radius, int thickness)
    {
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session) { Clock = () => 1000, EscapeToast = _ => { }, WedgeLook = () => toward };
        panel.SetGrid(.5, default);
        Assert.True(panel.ArmTool(new("arch", false, 1, new Dictionary<string, string> { ["material"] = "9", ["radius"] = $"{radius}", ["size"] = $"{radius}",
            ["height"] = "7", ["thickness"] = $"{thickness}" }), "Arch"));
        var tool = panel.ArmedTool!;
        Assert.True(tool.TryWheel(2, KeyMods.None, vertical: true)); // lifted
        var ghost = ((IAimLookTool)tool).AimLook.Shape!.Value.Shown(At)!.Value;
        tool.Primary(new(At, false, KeyMods.None, false));
        var sent = session.Sent.Last(s => s.Op == "arch");
        Assert.Equal((ghost, ghost), (sent.Selection!.Bounds, panel.PreviewInHand.Box!.Value));
        var cells = await Build(new ShaperRequest(1, sent.Op, sent.Selection, sent.Args, RequestFlags.None, sent.Seed));
        Assert.Equal(ghost, Around(cells));
        bool alongX = toward is ShaperFace.North or ShaperFace.South;
        Assert.Equal((2 * radius + 1, thickness), alongX ? (ghost.SizeX, ghost.SizeZ) : (ghost.SizeZ, ghost.SizeX));
        Assert.Equal((At.Y + 2, 7), (ghost.Y, ghost.SizeY));
        // It opens toward the player: the way through its middle is free from front to back, with a leg on both sides.
        foreach (int across in new[] { -radius, 0, radius })
            for (int deep = 0; deep < thickness; deep++)
            {
                var foot = alongX ? new CellPos(ghost.X + radius + across, ghost.Y, ghost.Z + deep) : new CellPos(ghost.X + deep, ghost.Y, ghost.Z + radius + across);
                Assert.Equal(across != 0, cells.Contains(foot));
            }
    }

    /// <summary>The cells the real server operation builds for <paramref name="requests"/>, one after the other.</summary>
    private static async Task<List<CellPos>> Build(params ShaperRequest[] requests)
    {
        var world = new FakeWorld();
        var perms = new FakePermissions();
        var settings = new ShaperServerSettings();
        var registry = new OperationRegistry();
        var services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        var pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());
        perms.Grant(new EntityId(5), ShaperNodes.Admin);
        foreach (var request in requests)
        {
            var outcome = await pipe.Submit(new ShaperCaller(new EntityId(5), "root"), request);
            Assert.True(outcome.Ok, outcome.Text);
            Assert.DoesNotContain("cut off", outcome.Text); // an aimed shape has the area it needs
        }
        return world.Written.Where(c => c.Value.Fill != 0 || c.Value.IsBuilding).Select(c => c.Key).ToList();
    }

    private static CellBox Around(List<CellPos> cells) =>
        CellBox.FromCorners(new(cells.Min(c => c.X), cells.Min(c => c.Y), cells.Min(c => c.Z)), new(cells.Max(c => c.X), cells.Max(c => c.Y), cells.Max(c => c.Z)));

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(6)]
    public async Task An_aimed_line_is_as_big_as_its_ghost_whatever_is_marked_near_it(int thickness)
    {
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session) { Clock = () => 1000, EscapeToast = _ => { } };
        panel.SetGrid(.5, default);
        Assert.True(panel.ArmTool(new("line", false, 1, new Dictionary<string, string> { ["material"] = "9", ["radius"] = "4", ["size"] = "4",
            ["thickness"] = thickness.ToString(System.Globalization.CultureInfo.InvariantCulture) }), "Thick line"));
        panel.ArmedTool!.Primary(new(At, false, KeyMods.None, false));
        Assert.Empty(session.Sent);
        CellPos end = new(At.X + 8, At.Y + 2, At.Z + 5);
        var ghost = ((IAimLookTool)panel.ArmedTool!).AimLook.Shape!.Value.Shown(end)!.Value;
        Assert.Equal(9 + 2 * (thickness / 2), ghost.SizeX);
        panel.ArmedTool!.Primary(new(end, false, KeyMods.None, false));
        var sent = session.Sent.Last(s => s.Op == "line");
        Assert.Equal((ShaperArgs.FormatCell(At), ShaperArgs.FormatCell(end)), (sent.Args.Get("start"), sent.Args.Get("end")));
        ShaperRequest Corner(uint id, string op, CellPos at) => new(id, op, null, new ShaperArgs().Set("pos", at), RequestFlags.None, 0);
        var cells = await Build(Corner(1, "pos1", At), Corner(2, "pos2", new(At.X + 2, At.Y + 1, At.Z)),
            new(3, sent.Op, sent.Selection, sent.Args, RequestFlags.None, sent.Seed));
        Assert.Equal(ghost, Around(cells));
    }

    [Fact]
    public void A_shape_is_at_least_size_1_after_a_brush_turned_down_to_nothing()
    {
        // the brushes and the side panel go down to 0 (one cell); a shape's slider starts at 1, and its ghost too
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session) { Clock = () => 1000, EscapeToast = _ => { } };
        panel.SetMaterials([new(9, "Stone Block", "Blocks", new(77), new(1, 2, 3, 4))]);
        panel.SetGrid(.5, default);
        panel.OpenJob("ground");
        panel.SideNumber("size", 0);
        Assert.Equal("0", panel.DraftFor(ShaperJobs.ById("ground")!.Variants.First(v => v.Op == "brush")).Parameters!["radius"]);
        foreach (var v in ShaperJobs.ById("shapes")!.Variants) Assert.Equal("1", panel.DraftFor(v).Parameters!["radius"]);
        Assert.True(panel.Choose("shapes", "shapes.sphere"));
        panel.SideNumber("size", 0);
        panel.ArmedTool!.Primary(new(At, false, KeyMods.None, false));
        var sent = session.Sent.Last(s => s.Op == "sphere");
        Assert.Equal(("1", 3), (sent.Args.GetString("radius"), sent.Selection!.Bounds.SizeX));
    }

    [Fact]
    public void Only_shapes_with_a_height_of_their_own_say_one()
    {
        var shapes = ShaperJobs.ById("shapes")!.Variants;
        Assert.Equal(["shapes.sphere", "shapes.hollowsphere", "shapes.line", "shapes.masonry.BoxFloor", "shapes.masonry.RoundFloor"],
            shapes.Where(v => !ShapeChoices.HasHeight(v.Op, v.Value)).Select(v => v.Id));
        using var panel = new ShaperPanel(new PanelSessionTests.Session()) { Clock = () => 1000, EscapeToast = _ => { } };
        string height = ShaperLocale.Get("panel.strip.height", 8);
        foreach (var v in shapes)
        {
            Assert.True(panel.Choose("shapes", v.Id));
            Assert.Equal(ShapeChoices.HasHeight(v.Op, v.Value), panel.ToolSummary!.Contains(height));
        }
    }
}
