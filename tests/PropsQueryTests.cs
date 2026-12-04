using System.Numerics;
using Kiln;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using Xunit;

namespace KilnShaper.Tests;

public sealed class PropsQueryTests
{
    [Fact]
    public async Task Picker_pages_are_bounded_and_wire_rows_round_trip()
    {
        var f = new PropsFixture();
        var op = new ListPropsOperation(f.Props);
        var ctx = f.Context("props-list", new ShaperArgs());
        op.Footprint(ctx, out var refusal);
        Assert.Null(refusal);
        var result = await op.RunAsync(ctx);
        Assert.True(result.Ok);
        Assert.Equal("props-list", result.Data!.GetString("kind"));
        var row = PropChoiceWire.Decode(result.Data.GetString("p0"));
        Assert.Equal(PropsCatalogueTests.Chair, row);
        Assert.True(result.Data.Count <= ShaperProtocol.MaxArgs);
        Assert.Null(PropChoiceWire.Decode("{}"));
        Assert.Null(PropChoiceWire.Decode("not-json"));
    }

    [Fact]
    public async Task Selection_keeps_exact_entities_and_excludes_props_outside_the_shape()
    {
        var f = new PropsFixture();
        f.Props.Live[new(10)] = PropsFixture.Chair(new(10), new(1, 2, 3));
        f.Props.Live[new(11)] = PropsFixture.Chair(new(11), new(20, 2, 3));
        var ctx = f.Context("props-select", new ShaperArgs(), selection: new CuboidSelection(new(0, 0, 0, 8, 8, 8)));
        var op = new SelectPropsOperation(f.Props);
        op.Footprint(ctx, out var refusal);
        Assert.Null(refusal);
        Assert.True((await op.RunAsync(ctx)).Ok);
        var selected = Assert.IsType<PlacedProp[]>(ctx.State.Extra["props.selection"]);
        Assert.Equal(new EntityId(10), Assert.Single(selected).Entity);
    }

    [Fact]
    public void Wall_outline_wire_preserves_transform_and_rejects_invalid_data()
    {
        var wall = new PropWallOutline(new EntityId(10), new(1, 2, 3), Quaternion.Identity, new(2, 3, 4));
        Assert.Equal(wall, PropWallOutline.Decode(wall.Encode()));
        Assert.Null(PropWallOutline.Decode("{}"));
        Assert.Null(PropWallOutline.Decode("[]"));
    }
}
