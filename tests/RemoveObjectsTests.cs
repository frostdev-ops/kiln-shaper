using Kiln;
using KilnShaper.Operations;
using KilnShaper.Panel;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Server;
using Xunit;
using static KilnShaper.Tests.PropsClearTests;

namespace KilnShaper.Tests;

/// <summary>ux-shapes: Fill &amp; clear's Remove objects takes the objects of the marked area and leaves ground and blocks. It is the
/// Props tab's area removal, without opening that tab.</summary>
public sealed class RemoveObjectsTests
{
    private readonly PropsBackendFake props = Backend();
    private readonly ClipboardFixture f = new();

    public RemoveObjectsTests()
    {
        f.World.DirectCells = true; // the fakes from audit-upkeep on are always so: this line goes with them
        f.Services.Registry.Register(new DeletePropsOperation(props));
    }

    private static JobVariant Tile => ShaperJobs.ById("fill")!.Variants.Single(v => v.Id == "fill.objects");

    // A 4 x 2 x 2 area with ground, a tree, a forge and a chest in it, an altar, and a rock outside it.
    private async Task Area()
    {
        await f.Select(0, 0, 0, 3, 1, 1);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        props.Live[new(32)] = Object(32, Tree, new(.75, .25, .25));
        props.Live[new(33)] = Object(33, Station, new(1.25, .25, .25), flags: PropFlags.Placed);
        props.Live[new(35)] = Object(35, WorldChest, new(.25, .75, .25));
        props.Live[new(37)] = Object(37, Rock, new(3.25, .75, .25));
        props.Live[new(41)] = PropsFixture.Chair(new(41), new(.75, .25, .75)) with { Flags = PropFlags.Altar };
    }

    [Fact]
    public async Task It_takes_the_areas_objects_and_leaves_the_ground()
    {
        await Area();
        var preview = await f.RunFlags(Tile.Op, RequestFlags.Preview);
        Assert.True(preview.Ok, preview.Text);
        Assert.StartsWith("Remove objects would remove 3 objects.", preview.Text);
        Assert.Equal("3 objects", preview.Data!.Get("name"));
        Assert.Empty(props.Removed);

        var done = await f.Run(Tile.Op, "preview.token=" + preview.Data.Get("preview.token"));
        Assert.True(done.Ok, done.Text);
        Assert.StartsWith("Remove objects: removed 3 objects.", done.Text);
        Assert.Contains("1 Flame Altar or protected object was left in place.", done.Text);
        Assert.Equal([new(32), new(33), new(35)], props.Removed.OrderBy(e => e.Value));
        Assert.Equal(Voxel.Of(5), f.World.Cells[new(0, 0, 0)]);
        Assert.Empty(f.World.Written);
        Assert.Equal("Remove objects", props.LastOptions!.Label);
        Assert.Equal("Remove objects", done.Data!.Get(HistoryLabels.NameKey));
        Assert.DoesNotContain("prop", preview.Text + done.Text.Replace("prop-delete", ""));
    }

    [Fact]
    public async Task A_full_chest_stays_unless_confirmed()
    {
        await Area();
        props.ItemsIn[new(35)] = 3;
        var done = await f.Run(Tile.Op);
        Assert.True(done.Ok, done.Text);
        Assert.StartsWith("Remove objects: removed 2 objects.", done.Text);
        Assert.Contains("1 container with items stayed where it is", done.Text);
        Assert.Contains("/sh prop-delete confirm", done.Text);
        Assert.True(props.Live.ContainsKey(new(35)));
        Assert.True((await f.Run(Tile.Op, "confirm")).Ok);
        Assert.False(props.Live.ContainsKey(new(35)));
    }

    [Fact]
    public async Task An_area_without_objects_says_so()
    {
        await f.Select(20, 0, 0, 23, 1, 1);
        var refused = await f.Run(Tile.Op);
        Assert.False(refused.Ok);
        Assert.Equal("There are no objects to remove in the marked area.", refused.Text);
    }

    [Fact]
    public void The_tile_is_for_players_who_may_change_props()
    {
        var grant = new PanelSessionTests.Session().Grant;
        Assert.True(ShaperJobs.Allowed(Tile, grant));
        Assert.False(ShaperJobs.Allowed(Tile, grant with { Props = false }));
        Assert.False(ShaperJobs.Allowed(Tile, grant with { Tabs = ShaperTabs.All & ~ShaperTabs.Props }));
        Assert.True(ShaperJobs.Allowed(ShaperJobs.ById("fill")!.Variants[0], grant with { Props = false })); // the others stay
        Assert.True(PanelArt.HasGlyph(Tile.Icon));
    }

    [Fact]
    public void The_card_previews_the_marked_area_and_Enter_sends_that_preview_with_nothing_of_the_cards_other_options()
    {
        var session = new PanelSessionTests.Session();
        long now = 1000;
        using var panel = new ShaperPanel(session) { Clock = () => now };
        panel.SetMaterials([new(9, "Stone Block", "Blocks", new(77), new(1, 2, 3, 4))]);
        panel.SetGrid(.5, default);
        Assert.True(panel.Choose("fill", Tile.Id));
        Assert.Equal(new PanelEnterLine("Remove objects 8 cells", "", true), panel.EnterLine()); // no material asked for
        now += 300; panel.Tick();
        var preview = Assert.Single(session.Sent);
        Assert.Equal("prop-delete", preview.Op);
        Assert.True(preview.Flags.HasFlag(RequestFlags.Preview));
        Assert.All(preview.Args.Items, a => Assert.StartsWith("preview.", a.Key));
        session.Answer(preview.Id, true, new ShaperArgs().Set("preview", "box").Set("x", 1.0).Set("y", 1.0).Set("z", 1.0)
            .Set("sizeX", 1.0).Set("sizeY", 1.0).Set("sizeZ", 1.0).Set("name", "3 objects").Set("preview.token", "t-objects"));
        panel.Tick();
        Assert.True(panel.Apply());
        Assert.Equal("prop-delete", session.Sent[^1].Op);
        Assert.False(session.Sent[^1].Flags.HasFlag(RequestFlags.Preview));
        Assert.Equal("t-objects", session.Sent[^1].Args.Get("preview.token"));
    }
}
