using Kiln;
using KilnShaper.Panel;
using KilnShaper.Tools;
using Xunit;

namespace KilnShaper.Tests;

public sealed class PanelChromeTests
{
    [Theory]
    [InlineData(.1f, .85f)]
    [InlineData(.85f, .85f)]
    [InlineData(.95f, .95f)]
    [InlineData(1f, 1f)]
    public void Translucent_reading_surfaces_have_a_floor_but_keep_higher_player_values(float background, float expected)
    {
        var options = PanelChrome.Window(488, 576, "test", new(UiLook.Translucent, null, background, 1, 1));
        Assert.Equal(expected, options.BackgroundAlpha);
        Assert.Equal(UiStyle.Game, options.Style);
        Assert.False(options.Backdrop);
    }

    [Theory]
    [InlineData(UiLook.Game, .1f)]
    [InlineData(UiLook.Kiln, .1f)]
    public void Solid_looks_stay_solid(UiLook look, float background) =>
        Assert.Equal(1f, PanelChrome.Window(488, 576, "test", new(look, null, background, 1, 1)).BackgroundAlpha);

    [Theory]
    [InlineData(SelectionStyle.Bright, true, false, true, SelectionStyle.Hidden)]
    [InlineData(SelectionStyle.Dim, true, false, true, SelectionStyle.Hidden)]
    [InlineData(SelectionStyle.Bright, false, true, true, SelectionStyle.Hidden)]
    [InlineData(SelectionStyle.Bright, false, false, false, SelectionStyle.Hidden)]
    [InlineData(SelectionStyle.Bright, false, false, true, SelectionStyle.Bright)]
    [InlineData(SelectionStyle.Dim, false, false, true, SelectionStyle.Dim)]
    [InlineData(SelectionStyle.Hidden, false, false, true, SelectionStyle.Hidden)]
    public void The_outline_never_draws_through_cards_and_returns_unchanged_after_closing(SelectionStyle style,
        bool card, bool menu, bool hud, SelectionStyle expected) => Assert.Equal(expected, PanelChrome.Outline(style, card, menu, hud));
}
