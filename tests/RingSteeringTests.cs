using System.Numerics;
using KilnShaper.Client;
using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>audit-ring: the wheel, LB / RB or the stick steer the ring until the mouse moves, however slowly it moves (at a
/// high frame rate a slow mouse moves a pixel or two per frame).</summary>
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
}
