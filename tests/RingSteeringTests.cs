using System.Numerics;
using KilnShaper.Client;
using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>audit-ring: the wheel, LB / RB or the stick steer the ring until the mouse moves, however slowly it moves (at a
/// high frame rate a slow mouse moves a pixel or two per frame). And what a controller held before the ring opened is no choice
/// in it.</summary>
public sealed class RingSteeringTests : IDisposable
{
    public RingSteeringTests() => ShaperTextScale.Use(null);
    public void Dispose() => ShaperTextScale.Use(null);

    private const int Copy = 5, Area = 6;
    private static readonly ShaperUiLayout Layout = new(1920, 1080, ShaperHints.Scale(1920, 1080), ShaperTextScale.Current);
    private static Vector2 OnSection(int sector)
    {
        var (x, y) = PaletteGeometry.Point(180, PaletteGeometry.SectorDegrees(sector));
        return new(Layout.CentreX + x * Layout.Unit, Layout.CentreY + y * Layout.Unit);
    }
    private static void Point(ShaperPanel panel, Vector2 at) => panel.RingPointerInput(1920, 1080, at, false);

    private static ShaperPanel OpenRingOn(int sector)
    {
        var panel = new ShaperPanel(new PanelSessionTests.Session()) { Clock = () => 1000, EscapeToast = _ => { } };
        panel.TabDown(); panel.TabUp();
        Point(panel, new(Layout.CentreX, Layout.CentreY));
        Point(panel, OnSection(sector));
        Assert.Equal(sector, panel.Palette.Hover.Sector);
        return panel;
    }

    [Fact] public void A_slow_mouse_takes_the_ring_back_from_the_wheel()
    {
        using var panel = OpenRingOn(Copy);
        Assert.True(panel.StepBand(1));
        Vector2 from = OnSection(Copy), to = OnSection(Area);
        float length = Vector2.Distance(from, to);
        for (float gone = 0; gone <= length; gone += 1.5f) Point(panel, Vector2.Lerp(from, to, gone / length));
        Point(panel, to);
        Assert.Equal(Area, panel.Palette.Hover.Sector);
    }

    [Fact] public void A_resting_mouse_that_jitters_leaves_the_wheels_choice_alone()
    {
        using var panel = OpenRingOn(Copy);
        Assert.True(panel.StepBand(1));
        var chosen = panel.Palette.Hover;
        for (int i = 0; i < 60; i++) Point(panel, OnSection(Copy) + new Vector2(i % 2, 0));
        Assert.Equal(chosen, panel.Palette.Hover);
    }

    /// <summary>The left stick, fully towards a section.</summary>
    private static Vector2 Stick(int sector)
    {
        var (x, y) = PaletteGeometry.Point(1, PaletteGeometry.SectorDegrees(sector));
        return new(x, -y);
    }

    [Fact] public void A_tap_that_opens_the_ring_while_walking_chooses_nothing()
    {
        using var panel = new ShaperPanel(new PanelSessionTests.Session()) { Clock = () => 1000, EscapeToast = _ => { } };
        var walking = Stick(Copy);
        panel.TabDown();                                                  // the tools shortcut on A: A is down, the stick tilted
        for (int frame = 0; frame < 5; frame++) Assert.False(panel.RingPadInput(walking + new Vector2(.02f * frame, 0), a: true, lb: false, rb: false));
        Assert.Equal(-1, panel.Palette.Hover.Sector);
        panel.TabUp();
        Assert.False(panel.RingPadInput(walking, false, false, false));
        Assert.Equal(PaletteMode.Browsing, panel.Palette.Mode);          // a tap: the ring stays open and nothing was picked
        Assert.Null(panel.ArmedTool);
        // once the stick moves it points, and A uses that
        Assert.False(panel.RingPadInput(Vector2.Zero, false, false, false));
        Assert.False(panel.RingPadInput(Stick(Area), false, false, false));
        Assert.Equal(Area, panel.Palette.Hover.Sector);
        Assert.True(panel.RingPadInput(Stick(Area), true, false, false));
        Assert.False(panel.Palette.Open);
    }

    [Fact] public void Holding_the_button_and_turning_the_stick_picks_on_release_and_a_held_shoulder_button_is_no_step()
    {
        using var panel = new ShaperPanel(new PanelSessionTests.Session()) { Clock = () => 1000, EscapeToast = _ => { } };
        panel.TabDown();                                                  // on RB, walking towards Copy
        Assert.False(panel.RingPadInput(Stick(Copy), false, false, rb: true));
        Assert.False(panel.RingPadInput(Stick(Area), false, false, rb: true));  // turned on to Area without letting the stick go
        Assert.Equal((Area, -1), (panel.Palette.Hover.Sector, panel.Palette.Hover.Tile));
        panel.TabUp();
        Assert.False(panel.Palette.Open);
        // the next opening starts over
        panel.TabDown(); panel.TabUp();                                   // puts Area's card away
        panel.TabDown();
        Assert.True(panel.Palette.Open);
        Assert.False(panel.RingPadInput(Stick(Area), true, true, false));
        Assert.Equal(-1, panel.Palette.Hover.Sector);
    }
}
