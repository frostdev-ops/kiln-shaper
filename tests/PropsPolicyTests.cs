using Kiln;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

public sealed class PropsPolicyTests
{
    [Fact]
    public async Task Refund_requires_its_node_and_server_ignores_a_forged_item_id()
    {
        var (fixture, permissions, _, pipeline, _) = Setup();
        var request = Place(RequestFlags.Refund);
        Assert.Equal(RefusalCode.NoPermission, (await pipeline.Submit(new(new(7), "Builder"), request)).Code);
        Assert.Empty(fixture.Props.Placements);
        permissions.Grant(new(7), ShaperNodes.PropsRefund);
        Assert.True((await pipeline.Submit(new(new(7), "Builder"), request)).Ok);
        Assert.Equal(123u, fixture.Props.Placements.Single().Item);
    }

    [Fact]
    public async Task Props_permission_and_no_props_group_limit_are_checked_before_planning()
    {
        var (fixture, permissions, settings, pipeline, _) = Setup(false);
        Assert.Equal(RefusalCode.NoPermission, (await pipeline.Submit(new(new(7), "Builder"), Place())).Code);
        permissions.Grant(new(7), ShaperNodes.Props);
        settings.Builder.NoProps = true;
        Assert.Equal(RefusalCode.NoProps, (await pipeline.Submit(new(new(7), "Builder"), Place())).Code);
        Assert.Equal(0, fixture.World.Groups);
    }

    [Fact]
    public async Task Own_bases_only_cannot_place_outside_or_in_another_players_base()
    {
        var (fixture, permissions, settings, pipeline, guard) = Setup();
        permissions.Grant(new(7), ShaperNodes.Bases);
        settings.Builder.OwnBasesOnly = true;
        Assert.Equal(RefusalCode.OutsideOwnBases, (await pipeline.Submit(new(new(7), "Builder"), Place())).Code);
        guard.Bases.Add(new("Other base", new(0, 0, 0, 20, 20, 20), false, "Not your base."));
        Assert.Equal(RefusalCode.Base, (await pipeline.Submit(new(new(7), "Builder"), Place())).Code);
        guard.Bases.Clear();
        guard.Bases.Add(new("Shared base", new(0, 0, 0, 20, 20, 20), true, ""));
        Assert.True((await pipeline.Submit(new(new(7), "Builder"), Place())).Ok);
        Assert.Equal(1, fixture.World.Groups);
    }

    [Fact]
    public async Task Temporary_is_refused_explicitly_and_preview_still_does_not_write()
    {
        var (fixture, _, _, pipeline, _) = Setup();
        var result = await pipeline.Submit(new(new(7), "Builder"), Place(RequestFlags.Temporary));
        Assert.Equal(RefusalCode.BadArguments, result.Code);
        Assert.Contains("Choose Kept in Settings", result.Text);
        Assert.True((await pipeline.Submit(new(new(7), "Builder"), Place(RequestFlags.Preview))).Ok);
        Assert.Equal(0, fixture.World.Groups);
    }

    private static ShaperRequest Place(RequestFlags flags = RequestFlags.None) => new(5, "prop-place", null,
        PropsFixture.Position(1, 2, 3).Set("template", "Prop_Chair").Set("item", 999), flags);

    private static (PropsFixture, FakePermissions, ShaperServerSettings, RequestPipeline, FakeGuard) Setup(bool props = true)
    {
        var fixture = new PropsFixture();
        var permissions = new FakePermissions().Grant(new(7), ShaperNodes.Use);
        if (props) permissions.Grant(new(7), ShaperNodes.Props);
        var settings = new ShaperServerSettings();
        var registry = new OperationRegistry();
        registry.Register(new PlacePropOperation(fixture.Props));
        var guard = new FakeGuard();
        var services = new ShaperServices(fixture.World, guard, new FakeLocator(), () => settings, registry);
        return (fixture, permissions, settings, new RequestPipeline(services, new ShaperPolicy(permissions, () => settings), new FakeReplies()), guard);
    }
}
