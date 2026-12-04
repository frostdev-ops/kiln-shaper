using Kiln;
using Kiln.TestKit;
using KilnShaper.Client;
using KilnShaper.Tools;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>s1-tools item 1: the selection stays visible (dimmer) after leaving Shaper mode, behind a client setting.</summary>
public sealed class ToolsSelectionDisplayTests
{
    [Theory]
    [InlineData(true, false, false, true, SelectionStyle.Bright)]
    [InlineData(true, false, true, false, SelectionStyle.Bright)]   // the mode itself draws whatever the HUD says
    [InlineData(false, true, false, true, SelectionStyle.Bright)]   // the wand in hand draws it fully, setting or not
    [InlineData(false, false, true, true, SelectionStyle.Dim)]      // after the mode: dimmer
    [InlineData(false, false, false, true, SelectionStyle.Hidden)]  // the setting is off
    [InlineData(false, false, true, false, SelectionStyle.Hidden)]  // a game menu or no play HUD: nothing
    public void The_outline_style_follows_the_mode_the_wand_and_the_setting(bool mode, bool wand, bool keep, bool hud, SelectionStyle expected) =>
        Assert.Equal(expected, SelectionDisplay.For(mode, wand, keep, hud));

    [Fact]
    public void Dim_colours_are_fainter_and_hidden_ones_are_not_drawn()
    {
        var c = new Color(120, 200, 255, 230);
        Assert.Equal(c, SelectionDisplay.Tint(c, SelectionStyle.Bright));
        var dim = SelectionDisplay.Tint(c, SelectionStyle.Dim);
        Assert.True(dim.A < c.A / 2 + 20 && dim.A > 0, $"alpha {dim.A}");
        Assert.True(dim.R <= c.R && dim.G <= c.G && dim.B <= c.B);
        Assert.Equal(0, SelectionDisplay.Tint(c, SelectionStyle.Hidden).A);
    }

    [Fact]
    public void The_size_label_is_plain_words()
    {
        Assert.Equal("12 × 4 × 9 cells", SelectionDisplay.Label(new CellBox(0, 0, 0, 12, 4, 9)));
        Assert.Equal("1 × 1 × 1 cell", SelectionDisplay.Label(new CellBox(5, 5, 5, 1, 1, 1)));
    }

    [Fact]
    public void Keeping_the_selection_shown_is_on_by_default_and_saved_in_the_client_file()
    {
        Assert.True(new ShaperClientSettings().KeepSelectionShown);
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "keep-selection-test");
            Assert.True(config.Value.KeepSelectionShown);
            Assert.True(SelectionDisplay.Save(config, false, out var error), error);
            Assert.False(config.Value.KeepSelectionShown);
            Assert.Contains("keepSelectionShown", File.ReadAllText(config.FilePath));
            Assert.True(SelectionDisplay.Save(config, true, out error), error);
            Assert.True(config.Value.KeepSelectionShown);
            Assert.False(SelectionDisplay.Save(null, true, out error));
            Assert.NotEmpty(error);
        });
    }
}
