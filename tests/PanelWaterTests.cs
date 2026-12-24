using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Server;
using Xunit;
namespace KilnShaper.Tests;

/// <summary>s4-water: Water in the material picker (Fill only, never mixed) and the Drain variant, on the host (no overlay).</summary>
[Collection("PanelBrushFactory")]
public sealed class PanelWaterTests
{
    private static ShaperPanel Panel(PanelSessionTests.Session session, out Func<long> later)
    {
        long now = 1000;
        var p = new ShaperPanel(session) { Clock = () => now };
        p.SetMaterials([new MaterialChoice(9, "Stone Block", "Blocks", new(77), new(1, 2, 3, 4))]);
        p.SetGrid(.5, default);
        later = () => now += 300;
        return p;
    }

    private static ShaperArgs MarkerBox(string token) => new ShaperArgs().Set("preview", "box").Set("x", 1.0).Set("y", 1.0).Set("z", 1.0)
        .Set("sizeX", 1.0).Set("sizeY", 1.0).Set("sizeZ", 1.0).Set("preview.token", token);

    [Fact] public void Drain_is_a_fill_and_replace_variant_for_the_marked_area_with_no_material()
    {
        var fill = ShaperJobs.Ring[0];
        var drain = Assert.Single(fill.Variants, v => v.Id == "fill.drain");
        Assert.Equal("drain", drain.Op);
        Assert.Equal("Drain", drain.Label);
        Assert.Equal(JobKind.Area, drain.Kind);
        Assert.False(drain.NeedsMaterial);
        Assert.True(PanelArt.HasGlyph(drain.Icon));
        Assert.Contains(drain, fill.Fan);                                                          // directly on the band
        Assert.Equal("tapestry", fill.Variants[^1].Op);                                            // Ctrl+wheel order kept
    }

    [Fact] public void Drain_previews_the_marked_area_and_Enter_sends_the_previews_token()
    {
        var session = new PanelSessionTests.Session(); using var p = Panel(session, out var later);
        Assert.True(p.Choose("fill", "fill.drain")); later(); p.Tick();
        var preview = Assert.Single(session.Sent);
        Assert.Equal("drain", preview.Op);
        Assert.True(preview.Flags.HasFlag(RequestFlags.Preview));
        Assert.False(preview.Args.Has("radius"));       // a radius would drain a circle around the player, not the area
        Assert.False(preview.Args.Has("size"));
        Assert.False(preview.Args.Has("mask"));
        Assert.False(preview.Args.Has("pattern"));
        Assert.Equal(new PanelEnterLine("Drain water from 8 cells", "", true), p.EnterLine());
        session.Answer(preview.Id, true, MarkerBox("t-drain")); p.Tick();
        Assert.NotNull(p.Marker);
        Assert.True(p.Apply());
        Assert.Equal("drain", session.Sent[^1].Op);
        Assert.Equal("t-drain", session.Sent[^1].Args.Get("preview.token"));
    }

    [Fact] public void Water_in_the_slot_fills_the_area_with_material_water()
    {
        var session = new PanelSessionTests.Session(); using var p = Panel(session, out var later);
        p.Choose("fill", "fill.set"); later(); p.Tick();
        Assert.Equal("9", session.Sent[^1].Args.Get("material"));
        p.PickWater(); later(); p.Tick();
        Assert.True(p.WaterChosen);
        Assert.Equal(new PanelEnterLine("Fill 8 cells · Water", "", true), p.EnterLine());
        var preview = session.Sent[^1];
        Assert.Equal("set", preview.Op);
        Assert.Equal("water", preview.Args.Get("material"));
        Assert.False(preview.Args.Has("pattern"));
        Assert.False(preview.Args.Has("mask"));
        Assert.Equal(ShaperPanel.WaterColour, p.PatternColour);
        session.Answer(preview.Id, true, MarkerBox("t-water")); p.Tick();
        Assert.True(p.Apply());
        Assert.Equal("water", session.Sent[^1].Args.Get("material"));
        Assert.Equal("t-water", session.Sent[^1].Args.Get("preview.token"));
    }

    [Fact] public void Water_in_the_Into_slot_previews_Replace_with_the_from_material()
    {
        var session = new PanelSessionTests.Session(); using var p = Panel(session, out var later);
        p.Choose("fill", "fill.replace"); p.SetFromMaterial(9);
        p.PickWater(); later(); p.Tick();
        Assert.True(p.EnterLine().Ready);
        var preview = session.Sent[^1];
        Assert.Equal("replace", preview.Op);
        Assert.Equal("water", preview.Args.Get("material"));
        Assert.Equal("9", preview.Args.Get("from"));
        Assert.True(preview.Flags.HasFlag(RequestFlags.Preview));
        session.Answer(preview.Id, true, new ShaperArgs().Set("faces", 6)); session.Surface(preview.Id, 6); p.Tick();
        Assert.True(p.Apply());
        Assert.Equal("water", session.Sent[^1].Args.Get("material"));
    }

    [Fact] public void Water_ends_when_a_tool_is_taken_that_cannot_use_it_and_the_last_material_is_back()
    {
        var session = new PanelSessionTests.Session(); using var p = Panel(session, out var later);
        p.SetMaterial(9);
        p.Choose("fill", "fill.set"); p.PickWater();
        p.Choose("fill", "fill.replace");
        Assert.True(p.WaterChosen);                                // Replace takes water too
        p.Choose("fill", "fill.walls"); later(); p.Tick();
        Assert.False(p.WaterChosen);
        Assert.Equal("9", session.Sent.Last(s => s.Op == "walls").Args.Get("material")); // the row shows it, and the walls are made of it
        p.Choose("fill", "fill.set"); p.PickWater();
        p.Choose("fill", "fill.drain");                            // Drain uses no material: water stays
        Assert.True(p.WaterChosen);
        Assert.True(p.Choose("shapes", "shapes.sphere"));
        Assert.NotNull(p.ArmedTool);
        var sphere = ShaperJobs.Ring[1].Variants.First(v => v.Op == "sphere");
        Assert.Equal("9", p.DraftFor(sphere).Parameters!["material"]);
    }

    [Theory]
    [InlineData("fill", "fill.set", true)]
    [InlineData("fill", "fill.replace", true)]
    [InlineData("fill", "fill.walls", false)]
    [InlineData("ground", "ground.replace", false)]
    [InlineData("ground", "ground.paint", false)]
    public void The_picker_offers_Water_only_where_the_open_tool_can_use_it(string job, string variant, bool offered)
    {
        var session = new PanelSessionTests.Session(); using var p = Panel(session, out _);
        Assert.True(p.Choose(job, variant));
        p.OpenMaterialPicker();
        p.ShowPickerTab(99); // the last tab: Water, where there is one
        Assert.Equal(offered, p.PickerPageNow().Water);
        p.ShowPickerTab(1); p.SearchMaterials("water");
        Assert.Equal(offered, p.PickerPageNow().Water);
    }

    [Fact] public void Picking_water_puts_away_an_armed_shape()
    {
        var session = new PanelSessionTests.Session(); using var p = Panel(session, out _);
        Assert.True(p.Choose("shapes", "shapes.sphere"));
        Assert.NotNull(p.ArmedTool);
        p.PickWater();
        Assert.Null(p.ArmedTool);
        Assert.Equal(ShaperPanel.WaterOnlyFill, p.Message);
    }

    [Fact] public void A_server_without_water_greys_the_tile_and_Drain_with_its_own_words()
    {
        var session = new PanelSessionTests.Session(); using var p = Panel(session, out var later);
        p.RefreshWaterStatus();
        var ask = Assert.Single(session.Sent);
        Assert.Equal("water.status", ask.Op);
        Assert.Null(p.WaterAvailable);
        session.Answer(ask.Id, true, new ShaperArgs().Set("available", false).Set("text", ShaperKilnVersion.WaterNeeds)); p.Tick();
        Assert.False(p.WaterAvailable);
        p.Choose("fill", "fill.drain"); later(); p.Tick();
        Assert.Equal(new PanelEnterLine("", ShaperKilnVersion.WaterNeeds, false), p.EnterLine());
        Assert.DoesNotContain(session.Sent, s => s.Op == "drain");
        p.Choose("fill", "fill.set");
        p.PickWater();
        Assert.False(p.WaterChosen);
        Assert.Equal(ShaperKilnVersion.WaterNeeds, p.Message);
    }

    [Fact] public void A_server_with_water_leaves_everything_on()
    {
        var session = new PanelSessionTests.Session(); using var p = Panel(session, out var later);
        p.RefreshWaterStatus();
        session.Answer(session.Sent[0].Id, true, new ShaperArgs().Set("available", true).Set("text", "Water editing works on this server.")); p.Tick();
        Assert.True(p.WaterAvailable);
        p.Choose("fill", "fill.drain"); later(); p.Tick();
        Assert.True(p.EnterLine().Ready);
        Assert.Equal("drain", session.Sent[^1].Op);
    }

    [Fact] public void A_refused_status_question_leaves_water_unknown_and_usable()
    {
        var session = new PanelSessionTests.Session(); using var p = Panel(session, out var later);
        p.RefreshWaterStatus();
        session.Refuse(session.Sent[0].Id, RefusalCode.RateLimited, "Slow down."); p.Tick();
        Assert.Null(p.WaterAvailable);
        p.Choose("fill", "fill.set"); p.PickWater(); later(); p.Tick();
        Assert.True(p.WaterChosen);
        Assert.Equal("water", session.Sent[^1].Args.Get("material"));
    }

    private static ShaperArgs Status(bool fill, bool drain) => new ShaperArgs().Set("available", true).Set("fill", fill).Set("drain", drain)
        .Set("text", "Water editing works on this server.");

    [Fact] public void Without_the_water_nodes_the_tile_and_Drain_say_so()
    {
        var session = new PanelSessionTests.Session(); using var p = Panel(session, out var later);
        p.RefreshWaterStatus();
        session.Answer(session.Sent[0].Id, true, Status(fill: false, drain: false)); p.Tick();
        Assert.Equal("Your group can't use water on this server.", ShaperPanel.NoWaterPermission);
        Assert.Equal(ShaperPanel.NoWaterPermission, p.WaterTileDenied);
        Assert.Equal(ShaperPanel.NoWaterPermission, p.DrainDenied);
        p.Choose("fill", "fill.drain"); later(); p.Tick();
        Assert.Equal(new PanelEnterLine("", ShaperPanel.NoWaterPermission, false), p.EnterLine());
        Assert.DoesNotContain(session.Sent, s => s.Op == "drain");
        p.Choose("fill", "fill.set");
        p.PickWater();
        Assert.False(p.WaterChosen);
        Assert.Equal(ShaperPanel.NoWaterPermission, p.Message);
    }

    [Fact] public void Fill_rights_alone_keep_the_tile_and_grey_Drain()
    {
        var session = new PanelSessionTests.Session(); using var p = Panel(session, out var later);
        p.RefreshWaterStatus();
        session.Answer(session.Sent[0].Id, true, Status(fill: true, drain: false)); p.Tick();
        Assert.Null(p.WaterTileDenied);
        Assert.Equal(ShaperPanel.NoWaterPermission, p.DrainDenied);
        p.Choose("fill", "fill.set"); p.PickWater(); later(); p.Tick();
        Assert.True(p.WaterChosen);
        Assert.Equal("water", session.Sent[^1].Args.Get("material"));
    }

    [Fact] public void A_grant_change_asks_again_and_new_water_rights_show()
    {
        var session = new PanelSessionTests.Session(); using var p = Panel(session, out var later);
        p.RefreshWaterStatus();
        session.Answer(session.Sent[0].Id, true, Status(fill: false, drain: false)); p.Tick();
        Assert.Equal(ShaperPanel.NoWaterPermission, p.DrainDenied);
        session.GrantChange(); p.Tick();                    // an admin granted shaper.water.drain
        var ask = session.Sent[^1];
        Assert.Equal("water.status", ask.Op);
        session.Answer(ask.Id, true, Status(fill: false, drain: true)); p.Tick();
        Assert.Null(p.DrainDenied);
        p.Choose("fill", "fill.drain"); later(); p.Tick();
        Assert.True(p.EnterLine().Ready);
    }

    [Fact] public void A_server_without_water_greys_Drain_whatever_the_rights()
    {
        var session = new PanelSessionTests.Session(); using var p = Panel(session, out _);
        Assert.Null(p.DrainDenied);                          // unknown: the server still checks
        p.RefreshWaterStatus();
        session.Answer(session.Sent[0].Id, true, new ShaperArgs().Set("available", false).Set("fill", true).Set("drain", true)
            .Set("text", ShaperKilnVersion.WaterNeeds)); p.Tick();
        Assert.Equal(ShaperKilnVersion.WaterNeeds, p.DrainDenied);
        Assert.Equal(ShaperKilnVersion.WaterNeeds, p.WaterTileDenied);
    }

    [Fact] public void Water_and_drain_have_their_own_pictures()
    {
        Assert.True(PanelArt.HasGlyph("water"));
        Assert.True(PanelArt.HasGlyph("op.drain"));
        Assert.NotEqual(PanelArt.Glyph("more", 255, 255, 255), PanelArt.Glyph("water", 255, 255, 255));
    }
}
