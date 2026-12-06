using System.Numerics;
using KilnShaper.Panel;
using Xunit;
namespace KilnShaper.Tests;

/// <summary>Avagdu (two monitors): opening the tool ring put the cursor on the right and preselected Raise, so a release
/// picked it. Nothing moves the system cursor; the ring now reads the pointer in the game picture's own pixels, ignores
/// where it rested as the ring opened, and only a pointer really over a wedge chooses.</summary>
[Collection("PanelBrushFactory")]
public sealed class TabCursorTests
{
    private static ShaperPanel Panel(PanelSessionTests.Session session, Func<long> clock)
    {
        var p = new ShaperPanel(session) { Clock = clock };
        p.SetMaterials([new MaterialChoice(9, "Stone Block", "Blocks", new(77), new(1, 2, 3, 4))]);
        return p;
    }

    /// <summary>A spot <paramref name="units"/> UI units from the ring's centre at <paramref name="degrees"/> (screen degrees,
    /// 0 = right, the Ground wedge), in pixels of a <paramref name="width"/> × <paramref name="height"/> game picture.</summary>
    private static Vector2 At(float width, float height, float units, float degrees = 0)
    {
        var layout = new ShaperUiLayout(width, height, Client.ShaperHints.Scale(width, height));
        var (x, y) = PaletteGeometry.Point(units, degrees);
        return new(layout.CentreX + x * layout.Unit, layout.CentreY + y * layout.Unit);
    }

    private const float OnGround = (PaletteGeometry.InnerRadius + PaletteGeometry.OuterRadius) / 2;

    [Theory]
    [InlineData(1920, 1080)]
    [InlineData(2560, 1440)]
    [InlineData(3440, 1440)]
    public void A_pointer_resting_on_Raise_as_the_ring_opens_is_not_a_choice_and_a_long_hold_cancels(float width, float height)
    {
        long now = 1000;
        var session = new PanelSessionTests.Session(); using var p = Panel(session, () => now);
        var rest = At(width, height, OnGround); // where the game last left the cursor: over the Ground wedge, on Raise
        p.TabDown();
        for (int frame = 0; frame < 5; frame++) p.RingPointerInput(width, height, rest + new Vector2(frame % 2, 0), false);
        Assert.Equal(PaletteHover.None, p.Palette.Hover);
        now += 700;
        p.TabUp();
        Assert.Null(p.ArmedTool);                       // nothing picked: not Raise
        Assert.Null(p.CurrentJob);
        Assert.False(p.IsOpen);
    }

    [Fact]
    public void Moving_off_the_resting_spot_steers_and_the_next_opening_ignores_its_resting_spot_again()
    {
        long now = 1000;
        var session = new PanelSessionTests.Session(); using var p = Panel(session, () => now);
        var rest = At(1920, 1080, 0);
        p.TabDown();
        p.RingPointerInput(1920, 1080, rest, false);
        p.RingPointerInput(1920, 1080, At(1920, 1080, OnGround), false);
        Assert.Equal(new PaletteHover(2, -1), p.Palette.Hover);
        now += 700;
        p.TabUp();
        Assert.Equal("Raise", p.ArmedTool?.Name);       // a real move onto the wedge still picks it
        p.TabDown();
        p.RingPointerInput(1920, 1080, At(1920, 1080, OnGround), false); // still on Raise from last time: not a choice
        Assert.Equal(PaletteHover.None, p.Palette.Hover);
    }

    [Theory]
    [InlineData(1919, 540)]   // the game recentred on the desktop (both monitors): the window's right edge
    [InlineData(1910, 530)]   // ... and moved a little from there
    [InlineData(2880, 540)]   // a desktop position past the picture (the other monitor)
    public void A_pointer_far_outside_the_ring_on_a_multi_monitor_desktop_chooses_nothing(float x, float y)
    {
        long now = 1000;
        var session = new PanelSessionTests.Session(); using var p = Panel(session, () => now);
        p.TabDown();
        p.RingPointerInput(1920, 1080, At(1920, 1080, 0), false); // the opening spot: the picture's centre
        p.RingPointerInput(1920, 1080, new(x, y), false);
        Assert.Equal(PaletteHover.None, p.Palette.Hover);
        now += 700;
        p.TabUp();
        Assert.Null(p.ArmedTool);
        Assert.Null(p.CurrentJob);
    }

    [Theory]
    [InlineData(3)] // Props has a card, but no outer tool wedges.
    [InlineData(4)] // Blueprints likewise.
    public void Leaving_a_card_only_wedge_does_not_pick_it_from_the_edge_of_the_picture(int sector)
    {
        long now = 1000;
        var session = new PanelSessionTests.Session(); using var p = Panel(session, () => now);
        p.TabDown();
        p.RingPointerInput(1920, 1080, At(1920, 1080, 0), false);
        p.RingPointerInput(1920, 1080, At(1920, 1080, OnGround, PaletteGeometry.SectorDegrees(sector)), false);
        Assert.Equal(sector, p.Palette.Hover.Sector);
        p.RingPointerInput(1920, 1080, new(1919, 540), false);
        now += 700;
        p.TabUp();
        Assert.Null(p.CurrentJob);
        Assert.Null(p.ArmedTool);
        Assert.False(p.IsOpen);
    }

    [Fact]
    public void Releasing_Tab_over_the_tool_strip_does_not_pick_the_previous_wedge()
    {
        long now = 1000;
        var session = new PanelSessionTests.Session(); using var p = Panel(session, () => now);
        p.TabDown();
        p.RingPointerInput(1920, 1080, At(1920, 1080, 0), false);
        p.RingPointerInput(1920, 1080, At(1920, 1080, OnGround), false);
        Assert.Equal(2, p.Palette.Hover.Sector);
        var strip = new ShaperUiLayout(1920, 1080, Client.ShaperHints.Scale(1920, 1080)).Strip;
        p.RingPointerInput(1920, 1080, new(strip.X + strip.Width / 2, strip.Y + strip.Height / 2), false);
        now += 700;
        p.TabUp();
        Assert.Null(p.ArmedTool);
        Assert.Null(p.CurrentJob);
        Assert.False(p.IsOpen);
    }

    [Fact]
    public void The_ring_is_centred_on_the_game_picture_not_on_the_desktop()
    {
        long now = 1000;
        var session = new PanelSessionTests.Session(); using var p = Panel(session, () => now);
        p.TabDown();
        p.RingPointerInput(1920, 1080, new(900, 500), false);
        p.RingPointerInput(1920, 1080, new(960, 513), false); // the picture's centre: the dead zone
        Assert.Equal(PaletteHover.None, p.Palette.Hover);
        p.RingPointerInput(1920, 1080, new(1920 / 2f + OnGround * .86f, 513), false);
        Assert.Equal(2, p.Palette.Hover.Sector);
    }

    [Fact]
    public void A_hold_released_in_the_centre_disc_cancels_like_Kilns_wheel()
    {
        long now = 1000;
        var session = new PanelSessionTests.Session(); using var p = Panel(session, () => now);
        p.TabDown();
        p.RingPointerInput(1920, 1080, At(1920, 1080, 0), false);
        p.RingPointerInput(1920, 1080, At(1920, 1080, 60), false); // past the old 30-unit dead zone, still inside the disc
        Assert.Equal(PaletteHover.None, p.Palette.Hover);
        now += 700;
        p.TabUp();
        Assert.Null(p.ArmedTool);
        Assert.Null(p.CurrentJob);
        Assert.Equal(PaletteHover.None, PaletteGeometry.Resolve(PaletteGeometry.InnerRadius - 1, 0, -1, _ => 6));
        Assert.Equal(new PaletteHover(2, -1), PaletteGeometry.Resolve(PaletteGeometry.InnerRadius + 1, 0, -1, _ => 6));
    }

    [Fact]
    public void A_click_is_a_real_use_of_the_pointer_even_where_it_rested()
    {
        long now = 1000;
        var session = new PanelSessionTests.Session(); using var p = Panel(session, () => now);
        p.TabDown(); p.TabUp(); // a tap: the ring stays open for clicks
        Assert.Equal(PaletteMode.Browsing, p.Palette.Mode);
        p.RingPointerInput(1920, 1080, At(1920, 1080, OnGround), true);
        Assert.Equal("ground", p.CurrentJob?.Id); // the click on the wedge opened its card
    }

    [Fact]
    public void Ring_pointer_gate_waits_for_a_move_or_a_click_per_opening()
    {
        var gate = new RingPointer();
        Assert.Null(gate.Follow(1, new(100, 100)));
        Assert.Null(gate.Follow(1, new(102, 101)));
        Assert.Equal(new Vector2(110, 100), gate.Follow(1, new(110, 100)));
        Assert.Equal(new Vector2(110, 100), gate.Follow(1, new(110, 100))); // once moved, it follows
        Assert.Null(gate.Follow(2, new(110, 100)));                         // a new opening starts over
        Assert.Equal(new Vector2(110, 100), gate.Follow(2, new(110, 100), pressed: true));
        Assert.Null(gate.Follow(3, null));
        Assert.Null(gate.Follow(3, new(float.NaN, 0)));
    }
}
