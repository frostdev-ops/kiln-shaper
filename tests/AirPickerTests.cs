using KilnShaper.Panel;
using Xunit;
namespace KilnShaper.Tests;

public sealed class AirPickerTests
{
    [Theory]
    [InlineData("fill.set", "set")]
    [InlineData("fill.replace", "replace")]
    public void Air_is_an_explicit_visual_target_not_an_unpicked_material(string variant, string operation)
    {
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        panel.SetMaterials([new(9, "Rubble", "Blocks", new(77), new(100, 100, 100))]);
        panel.SetFromMaterial(9);
        panel.Choose("fill", variant);
        panel.PickAir();
        Assert.True(panel.EnterLine().Ready, panel.EnterLine().Reason);
        var draft = panel.DraftFor(panel.CurrentVariant!);
        Assert.Equal(operation, draft.Operation);
        Assert.Equal("air", draft.Parameters!["material"]);
        if (operation == "replace") Assert.Equal("9", draft.Parameters["from"]);
        Assert.Contains(ShaperPanel.AirName, panel.EnterLine().Text);
        panel.SetGrid(.5, default);
        Assert.True(panel.Stage(draft));
        var preview = Assert.Single(session.Sent);
        Assert.Equal("air", preview.Args.GetString("material"));
        session.Answer(preview.Id); session.Surface(preview.Id); panel.Tick();
        Assert.True(panel.Apply());
        Assert.Equal("air", session.Sent[1].Args.GetString("material"));
        if (operation == "replace") Assert.Equal("9", session.Sent[1].Args.GetString("from"));
        panel.SetMaterial(9);
        Assert.Equal("9", panel.DraftFor(panel.CurrentVariant!).Parameters!["material"]);
    }
    [Theory]
    [InlineData("fill.set", false)]
    [InlineData("fill.replace", true)]
    public async Task Panel_air_draft_runs_the_server_kernel_and_Replace_keeps_other_materials(string variant, bool keepOther)
    {
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        panel.Choose("fill", variant); panel.SetFromMaterial(9); panel.PickAir();
        var draft = panel.DraftFor(panel.CurrentVariant!);
        var args = new KilnShaper.Protocol.ShaperArgs();
        foreach (var (key, value) in draft.Parameters!) args.Set(key, value);
        var world = new Fakes.FakeWorld { ApplyEdits = true };
        world.Cells[new(0, 0, 0)] = Kiln.Voxel.Of(9, 255);
        world.Cells[new(1, 0, 0)] = Kiln.Voxel.Of(5, 255);
        var permissions = new Fakes.FakePermissions();
        var player = new Kiln.EntityId(5);
        permissions.Grant(player, KilnShaper.Server.ShaperNodes.Admin);
        var settings = new KilnShaper.Server.ShaperServerSettings();
        var registry = new KilnShaper.Operations.OperationRegistry();
        var services = new KilnShaper.Server.ShaperServices(world, new Fakes.FakeGuard(), new Fakes.FakeLocator(), () => settings, registry);
        registry.Discover(services);
        var pipeline = new KilnShaper.Server.RequestPipeline(services, new KilnShaper.Server.ShaperPolicy(permissions, () => settings), new Fakes.FakeReplies());
        var caller = new KilnShaper.Server.ShaperCaller(player, "tester");
        var request = new KilnShaper.Protocol.ShaperRequest(1, draft.Operation, session.Selection.Selection, args, KilnShaper.Protocol.RequestFlags.Preview, 1);
        var preview = await pipeline.Submit(caller, request);
        Assert.True(preview.Ok, preview.Text); Assert.Empty(world.Written);
        var apply = await pipeline.Submit(caller, request with { Id = 2, Flags = KilnShaper.Protocol.RequestFlags.None });
        Assert.True(apply.Ok, apply.Text);
        Assert.Equal((byte)0, world.Cells[new(0, 0, 0)].Material);
        Assert.Equal((byte)(keepOther ? 5 : 0), world.Cells[new(1, 0, 0)].Material);
    }

    [Fact]
    public void Air_sits_beside_Water_can_be_found_by_either_word_and_is_never_a_Change_source()
    {
        Assert.Equal(["Water", ShaperPanel.AirName], ShaperPanel.SpecialMaterialTiles(false, "All", false, false, ""));
        Assert.Equal([ShaperPanel.AirName], ShaperPanel.SpecialMaterialTiles(false, "All", false, false, "air"));
        Assert.Equal([ShaperPanel.AirName], ShaperPanel.SpecialMaterialTiles(false, "All", false, false, "empty"));
        Assert.Empty(ShaperPanel.SpecialMaterialTiles(true, "All", true, true, ""));
        Assert.Empty(ShaperPanel.SpecialMaterialTiles(false, "All", true, true, "stone"));
        using var panel = new ShaperPanel(new PanelSessionTests.Session());
        panel.PickAir(); Assert.True(panel.AirChosen); Assert.False(panel.WaterChosen);
        panel.PickWater(); Assert.False(panel.AirChosen); Assert.True(panel.WaterChosen);
        panel.PickAir(); Assert.True(panel.AirChosen); Assert.False(panel.WaterChosen);
    }
}
