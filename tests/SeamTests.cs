using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Operations;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using Xunit;
using CoreFace = KilnShaper.Core.Face;

namespace KilnShaper.Tests;

public sealed class SeamTests
{
    [Fact]
    public void A_real_operation_replaces_its_stub_and_a_stub_never_replaces_a_real_one()
    {
        var reg = new OperationRegistry();
        Assert.Equal(ShaperStubs.All.Count, ShaperStubs.RegisterMissing(reg));
        Assert.True(reg.RegisterStub("teststub", "Test action", ShaperTabs.Clipboard, "teststub"));
        Assert.True(reg.IsStub("teststub"));
        reg.Register(new NamedOp("teststub"));
        Assert.False(reg.IsStub("teststub"));
        Assert.False(reg.RegisterStub("teststub", "Test action", ShaperTabs.Clipboard, "teststub"));
        Assert.Equal("teststub", reg.All.Single(o => o.Id == "teststub").Id);
        Assert.IsType<NamedOp>(reg.All.Single(o => o.Id == "teststub"));
    }

    [Theory]
    [InlineData("Set")]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("abcdefghijabcdefghijabcdefghijabcdefghijx")]
    [InlineData("panel.")]
    [InlineData("1st")]
    public void Operation_ids_are_lower_case_words(string id) => Assert.False(OperationRegistry.IsValidId(id));

    [Theory]
    [InlineData("pos1")]
    [InlineData("panel.catalog")]
    [InlineData("schem-save")]
    public void Dotted_and_dashed_ids_are_fine(string id) => Assert.True(OperationRegistry.IsValidId(id));

    [Fact]
    public void Discovery_skips_stubs_and_ignored_types()
    {
        var types = OperationRegistry.DiscoverTypes<IShaperOperation>(typeof(SeamTests).Assembly).ToList();
        Assert.Contains(typeof(NamedOp), types);
        Assert.DoesNotContain(typeof(IgnoredOp), types);
    }

    [Theory]
    [InlineData(ShaperFace.North, 0, 0, 1)]
    [InlineData(ShaperFace.South, 0, 0, -1)]
    [InlineData(ShaperFace.East, 1, 0, 0)]
    [InlineData(ShaperFace.Down, 0, -1, 0)]
    public void Faces_map_to_core_by_direction(ShaperFace face, int x, int y, int z)
    {
        var core = face.ToCore();
        var d = KilnShaper.Core.Faces.Offset(core);
        Assert.Equal((x, y, z), (d.X, d.Y, d.Z));
        Assert.Equal(face, core.ToShaper());
        Assert.Equal(face.Step(), new CellPos(d.X, d.Y, d.Z));
    }

    [Fact]
    public void Cells_round_trip_between_core_and_kiln()
    {
        var v = Voxel.Of(140, 200);
        Assert.Equal(v.Raw, v.ToCore().ToKiln().Raw);
        Assert.True(v.ToCore().BlockOccupied);
        Assert.False(Voxel.Of(3, 255).ToCore().BlockOccupied);
        var box = new CellBox(-3, 4, 5, 6, 7, 8);
        Assert.Equal(box, box.ToCore().ToKiln());
        Assert.Equal(new CellPos(1, -2, 3), new CellPos(1, -2, 3).ToCore().ToKiln());
    }

    [Fact]
    public void A_sphere_wire_builds_a_core_selection_that_round_trips()
    {
        CoreSelection.Register();
        var wire = new SelectionWire(SelectionShape.Ellipsoid, new CellBox(0, 0, 0, 5, 5, 5), 1, []);
        var sel = SelectionFactory.TryCreate(wire, out var reason);
        Assert.NotNull(sel);
        Assert.Equal("", reason);
        Assert.True(sel!.Contains(new CellPos(2, 2, 2)));
        Assert.False(sel.Contains(new CellPos(0, 0, 0)));
        Assert.True(sel.CellCount < 125);
        var moved = sel.Shift(new CellPos(10, 0, 0));
        Assert.Equal(new CellBox(10, 0, 0, 5, 5, 5), moved.Bounds);
        Assert.Equal(SelectionShape.Ellipsoid, moved.ToWire().Shape);
        var grown = sel.Expand(ShaperFace.North, 2);
        Assert.Equal(new CellBox(0, 0, 0, 5, 5, 7), grown.Bounds);
    }

    [Fact]
    public void An_outline_needs_three_corners()
    {
        CoreSelection.Register();
        var wire = new SelectionWire(SelectionShape.PolygonPrism, new CellBox(0, 0, 0, 4, 2, 4), 1, [(0, 0), (3, 0)]);
        Assert.Null(SelectionFactory.TryCreate(wire, out var reason));
        Assert.NotEqual("", reason);
    }

    [Fact]
    public void Preview_pages_are_numbered_per_request()
    {
        var pages = PreviewPages.Split(7, [new byte[] { 1 }, new byte[] { 2 }, new byte[] { 3 }], PreviewKind.Removed, 0.5, default);
        Assert.Equal([0, 1, 2], pages.Select(p => p.Page));
        Assert.All(pages, p => Assert.Equal((7u, 3, PreviewKind.Removed), (p.Id, p.Pages, p.Kind)));
    }

    [Fact]
    public void Panel_tabs_follow_the_grant()
    {
        ShaperPanelTabs.Clear();
        ShaperPanelTabs.Register(new TestTab(ShaperTabs.Props));
        ShaperPanelTabs.Register(new TestTab2(ShaperTabs.Select));
        var builder = ShaperGrant.None with { CanUse = true, Tabs = ShaperTabs.Select };
        Assert.Equal([ShaperTabs.Select], ShaperPanelTabs.For(builder).Select(t => t.Tab));
        Assert.Equal([ShaperTabs.Select, ShaperTabs.Props], ShaperPanelTabs.For(builder with { Tabs = ShaperTabs.All }).Select(t => t.Tab));
        Assert.Empty(ShaperPanelTabs.For(ShaperGrant.None with { Tabs = ShaperTabs.All }));
        ShaperPanelTabs.Clear();
    }

    [ShaperDiscoveryIgnore]
    private class TestTab(ShaperTabs tab) : IShaperPanelTab
    {
        public ShaperTabs Tab { get; } = tab;
        public string Title => Tab.ToString();
        public int Order => ShaperPanelTabs.Order(Tab);
        public void Build(ShaperPanelContext context) { }
    }

    [ShaperDiscoveryIgnore]
    private sealed class TestTab2(ShaperTabs tab) : TestTab(tab);
}

public sealed class NamedOp(string id) : IShaperOperation
{
    public NamedOp() : this("named") { }
    public string Id { get; } = id;
    public string DisplayName => Id;
    public ShaperTabs Tab => ShaperTabs.Shape;
    public OperationTraits Traits => OperationTraits.None;
    public string? PermissionNode => null;
    public string Usage => Id;
    public OperationFootprint Footprint(OperationContext context, out OperationOutcome? refusal) { refusal = null; return OperationFootprint.None; }
    public Task<OperationOutcome> RunAsync(OperationContext context) => Task.FromResult(OperationOutcome.Done(Id));
}

[ShaperDiscoveryIgnore]
public sealed class IgnoredOp : IShaperOperation
{
    public string Id => "ignored";
    public string DisplayName => Id;
    public ShaperTabs Tab => ShaperTabs.Shape;
    public OperationTraits Traits => OperationTraits.None;
    public string? PermissionNode => null;
    public string Usage => Id;
    public OperationFootprint Footprint(OperationContext context, out OperationOutcome? refusal) { refusal = null; return OperationFootprint.None; }
    public Task<OperationOutcome> RunAsync(OperationContext context) => Task.FromResult(OperationOutcome.Done(Id));
}
