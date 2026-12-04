using Kiln;
using Kiln.TestKit;
using KilnShaper.Operations;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;
namespace KilnShaper.Tests;
public sealed class PanelCatalogueTests
{
    [Fact] public void Fake_asset_items_map_to_distinct_material_icons_without_invented_ids()
    {
        ItemInfo Item(uint id, string name) => new(new(id), "DebugOnly", name, 1, default, default, false, 1, 1, 0, 0, Guid.Empty);
        var rows = MaterialCatalogue.FromItems([Item(5, "Ground"), Item(6, "Building stone"), Item(7, "Duplicate"), Item(8, "Not a material")],
            id => id switch { 5 => 1, 6 or 7 => 128, _ => 0 });
        Assert.Equal(2, rows.Count); Assert.Equal((uint)5, rows[0].Icon.Value); Assert.Equal("Blocks", rows[1].Category);
        Assert.Equal(rows[1].Material, MaterialCatalogue.TryDecode(MaterialCatalogue.Encode(rows[1]))!.Material);
    }
    [Fact] public void Every_catalog_page_fits_the_protocol_and_the_last_page_terminates()
    {
        var rows = Enumerable.Range(1, 255).Select(i => new MaterialChoice((byte)i, "Material " + i, "Ground", new((uint)i), Color.White)).ToArray();
        int seen = 0;
        for (int offset = 0; offset >= 0;)
        {
            var page = MaterialCatalogue.Page(rows, offset, .5, new(100, 200, 300), 2);
            Assert.True(page.Count <= ShaperProtocol.MaxArgs);
            seen += page.Items.Count(x => x.Key.StartsWith("m", StringComparison.Ordinal));
            int next = page.GetInt("next"); Assert.True(next < 0 || next > offset); offset = next;
        }
        Assert.Equal(255, seen); Assert.Null(MaterialCatalogue.TryDecode("not JSON"));
    }
    [Fact] public async Task Catalog_is_read_only_permission_checked_and_rate_limited()
    {
        using var kiln = new KilnHarness();
        var world = new KilnShaper.Tests.Fakes.FakeWorld(); var registry = new OperationRegistry(); var settings = new ShaperServerSettings(); settings.Builder.OperationsPerMinute = 1;
        var permissions = new FakePermissions(); var player = new EntityId(7);
        var services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => settings, registry);
        registry.Register(new PanelCatalogueOperation(services));
        var pipe = new RequestPipeline(services, new ShaperPolicy(permissions, () => settings), new FakeReplies(), () => 1000);
        ShaperRequest Req(uint id) => new(id, "panel.catalog", null, ShaperArgs.Empty, RequestFlags.None);
        Assert.Equal(RefusalCode.NoPermission, (await pipe.Submit(new(player, "Player", 7), Req(1))).Code);
        permissions.Grant(player, ShaperNodes.Use);
        var first = await pipe.Submit(new(player, "Player", 7), Req(2)); Assert.True(first.Ok, first.Text);
        Assert.Empty(world.Jobs); Assert.Empty(world.Released); Assert.Empty(world.Undos);
        Assert.False(registry.All.Single().Traits.HasFlag(OperationTraits.Free));
        registry.Register(new TestOp("edit", OperationTraits.None, ShaperTabs.Select));
        Assert.True((await pipe.Submit(new(player, "Player", 7), new(100, "edit", null, ShaperArgs.Empty, RequestFlags.None))).Ok);
        Assert.Equal(RefusalCode.RateLimited, (await pipe.Submit(new(player, "Player", 7), new(101, "edit", null, ShaperArgs.Empty, RequestFlags.None))).Code);
        for (uint i = 1; i < RequestPipeline.ReadBurst; i++)
            Assert.True((await pipe.Submit(new(player, "Player", 7), Req(i + 2))).Ok);
        Assert.Equal(RefusalCode.RateLimited, (await pipe.Submit(new(player, "Player", 7), Req(99))).Code);
    }
    [Fact] public void Every_shape_tile_is_a_bounded_M4_png()
    {
        foreach (var shape in ShapeChoices.All)
        { var png = ShaperPanel.ShapeThumbnail(shape); Assert.True(ShaperPanel.SafePicture(png), shape.Name); }
        Assert.False(ShaperPanel.SafePicture([1, 2, 3]));
    }
}
