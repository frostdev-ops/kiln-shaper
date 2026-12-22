using Kiln;
using Kiln.TestKit;
using KilnShaper.Client;
using KilnShaper.Preview;
using KilnShaper.Tools;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>The area shows in Shaper mode, and out of it only while the Shaper Wand is in hand (owner 2026-12-21): its outline,
/// corners, points and the next corner's ghost. The tools' own targeting keeps its rules.</summary>
public sealed class ToolsSelectionDisplayTests
{
    [Theory]
    // mode, wand, brush, card open, menu, play HUD → the area's style, the tools' targeting
    [InlineData(true, false, false, false, false, true, SelectionStyle.Bright, true)]   // Shaper mode without the wand: the area shows
    [InlineData(false, false, false, false, false, true, SelectionStyle.Hidden, false)] // out of the mode: nothing, no dim outline
    [InlineData(false, true, false, false, false, true, SelectionStyle.Bright, true)]   // the wand in hand
    [InlineData(true, true, false, false, false, true, SelectionStyle.Bright, true)]    // the wand in Shaper mode
    [InlineData(true, false, false, true, false, true, SelectionStyle.Hidden, false)]   // the card open hides it in the mode
    [InlineData(true, true, false, true, false, true, SelectionStyle.Hidden, false)]    // and with the wand
    [InlineData(true, false, false, false, true, true, SelectionStyle.Hidden, false)]   // a game menu in the mode
    [InlineData(false, true, false, false, true, true, SelectionStyle.Hidden, false)]   // a game menu
    [InlineData(true, false, false, false, false, false, SelectionStyle.Hidden, false)] // no play HUD in the mode
    [InlineData(false, true, false, false, false, false, SelectionStyle.Hidden, false)] // no play HUD
    [InlineData(false, false, true, false, false, true, SelectionStyle.Hidden, true)]   // a Shaper Brush in hand: its footprint only
    [InlineData(true, false, true, true, false, true, SelectionStyle.Hidden, false)]    // a brush in the mode with the card open
    public void The_area_shows_in_the_mode_and_with_the_wand_in_hand(bool mode, bool wand, bool brush, bool card, bool menu, bool hud,
        SelectionStyle area, bool targeting) =>
        Assert.Equal(new SelectionFrame(area, targeting), SelectionDisplay.Frame(mode, wand, brush, card, card, menu, menu, hud));

    /// <summary>The open card has the mouse itself: that is no menu in front of the area.</summary>
    [Fact]
    public void A_card_about_the_area_leaves_it_to_see_and_nothing_is_aimed_at()
    {
        static SelectionFrame Frame(bool covers, bool menu = false, bool mode = true, bool open = true) =>
            SelectionDisplay.Frame(mode, false, false, open, covers, menu, captured: true, playHudShown: true);
        Assert.Equal(new(SelectionStyle.Bright, false), Frame(covers: false));
        Assert.Equal(new(SelectionStyle.Hidden, false), Frame(covers: true));
        Assert.Equal(new(SelectionStyle.Hidden, false), Frame(covers: false, menu: true));
        Assert.Equal(new(SelectionStyle.Hidden, false), Frame(covers: false, mode: false));
        Assert.Equal(new(SelectionStyle.Hidden, false), Frame(covers: false, open: false)); // another window has the mouse
    }

    [Fact]
    public void With_the_area_hidden_the_corner_and_outline_markers_go_and_the_tools_stay()
    {
        var target = new ShaperTarget(new CellPos(4, 5, 6), false, null);
        Assert.Equal(AimMarker.None, AimRules.Marker(AimToolKind.Corners, target, false, false, false, showArea: false));
        Assert.Equal(AimMarker.None, AimRules.Marker(AimToolKind.Corners, target, true, false, false, showArea: false));
        Assert.Equal(AimMarker.None, AimRules.Marker(AimToolKind.Outline, target, false, false, false, showArea: false));
        Assert.Equal(AimMarker.None, AimRules.Marker(AimToolKind.Curve, target, false, false, false, showArea: false));
        Assert.Equal(AimMarker.ToolDot, AimRules.Marker(AimToolKind.Curve, target, false, false, false, showArea: true));
        Assert.Equal(AimMarker.AimDot, AimRules.Marker(AimToolKind.Corners, target, false, false, false, showArea: true));
        Assert.Equal(AimMarker.CornerGhost, AimRules.Marker(AimToolKind.Corners, target, true, false, false, showArea: true));
        Assert.Equal(AimMarker.OutlineGhost, AimRules.Marker(AimToolKind.Outline, target, false, false, false, showArea: true));
        Assert.Equal(AimMarker.BrushFootprint, AimRules.Marker(AimToolKind.Brush, target, false, false, false, showArea: false));
        Assert.Equal(AimMarker.AimedGhost, AimRules.Marker(AimToolKind.Aimed, target, false, false, false, showArea: false));
        Assert.Equal(AimMarker.ToolDot, AimRules.Marker(AimToolKind.Props, target, false, false, false, showArea: false));
    }

    [Fact]
    public void Hidden_colours_are_not_drawn()
    {
        var c = new Color(120, 200, 255, 230);
        Assert.Equal(c, SelectionDisplay.Tint(c, SelectionStyle.Bright));
        Assert.Equal(0, SelectionDisplay.Tint(c, SelectionStyle.Hidden).A);
    }

    [Fact]
    public void The_size_label_is_plain_words()
    {
        Assert.Equal("12 × 4 × 9 cells", SelectionDisplay.Label(new CellBox(0, 0, 0, 12, 4, 9)));
        Assert.Equal("1 × 1 × 1 cell", SelectionDisplay.Label(new CellBox(5, 5, 5, 1, 1, 1)));
    }

    [Fact]
    public void A_client_file_with_the_old_keep_selection_shown_key_still_loads()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "keep-selection-test");
            File.WriteAllText(config.FilePath, "{\n  \"keepSelectionShown\": false,\n  \"showHud\": false,\n  \"airDistance\": 12\n}\n");
            config.Reload();
            Assert.False(config.Value.ShowHud);
            Assert.Equal(12, config.Value.AirDistance);
        });
    }
}
