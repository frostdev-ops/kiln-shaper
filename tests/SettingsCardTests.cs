using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Props;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>ux-library: what the Settings card changes, where else it can be changed, and that it is remembered.</summary>
public sealed class SettingsCardTests
{
    /// <summary>"Always show wall outlines" was on a page of the Props card and forgotten when the game closed.</summary>
    [Fact]
    public void Wall_outlines_are_one_switch_on_both_cards_and_are_remembered()
    {
        using var kiln = new Kiln.TestKit.KilnHarness();
        kiln.Run(() =>
        {
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "kiln-shaper"); // kiln-shaper-client.json, the mod's own
            var session = new PanelSessionTests.Session();
            using (var panel = new ShaperPanel(session))
            {
                panel.TickSidePanel();
                Assert.False(panel.WallOutlinesAlways);
                panel.SetWallOutlines(true); // the Settings card
                Assert.True(PropsClientModels.For(session).Tool.AlwaysShowWalls);
                panel.TickSidePanel(); panel.Tick();
                Assert.True(config.Value.AlwaysShowWallOutlines);
                PropsClientModels.For(session).Edit(t => t with { AlwaysShowWalls = false }); // the Props card
                Assert.False(panel.WallOutlinesAlways);
                panel.TickSidePanel(); panel.Tick();
                Assert.False(config.Value.AlwaysShowWallOutlines);
                panel.SetWallOutlines(true); panel.TickSidePanel(); panel.Tick();
            }
            // the next time the game starts
            var later = new PanelSessionTests.Session();
            using var next = new ShaperPanel(later);
            Assert.False(PropsClientModels.For(later).Tool.AlwaysShowWalls);
            next.TickSidePanel();
            Assert.True(PropsClientModels.For(later).Tool.AlwaysShowWalls);
        });
    }

    [Fact]
    public void One_row_puts_the_side_panel_away_or_at_either_edge()
    {
        using var kiln = new Kiln.TestKit.KilnHarness();
        kiln.Run(() =>
        {
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "kiln-shaper");
            using var panel = new ShaperPanel(new PanelSessionTests.Session());
            panel.TickSidePanel();
            panel.ChooseSidePanel(0); panel.Tick();
            Assert.False(panel.SideChoices.On); Assert.False(config.Value.SidePanel);
            panel.ChooseSidePanel(1); panel.Tick();
            Assert.True(panel.SideChoices.On); Assert.Equal(SideDock.Left, panel.SideChoices.Dock);
            Assert.True(config.Value.SidePanel); Assert.True(config.Value.SidePanelLeft);
            panel.ChooseSidePanel(2); panel.Tick();
            Assert.Equal(SideDock.Right, panel.SideChoices.Dock); Assert.False(config.Value.SidePanelLeft);
        });
    }
}
