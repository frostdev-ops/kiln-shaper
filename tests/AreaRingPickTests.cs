using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Owner 2026-12-21: an area shape picked on the tool ring is used in the world at once (the card is not opened), and
/// the Area card's "… where I aim" buttons put the corner on the aimed cell, not where the player stands.</summary>
public sealed class AreaRingPickTests
{
    private static (int Sector, int Tile, int Count) AreaTile(string value)
    {
        int sector = ShaperJobs.Ring.ToList().FindIndex(j => j.Id == "area");
        var fan = ShaperJobs.Ring[sector].Fan;
        return (sector, fan.ToList().FindIndex(v => v.Value == value), fan.Count);
    }

    private static void PickOnRing(ShaperPanel panel, string value)
    {
        var (sector, tile, count) = AreaTile(value);
        Assert.True(tile >= 0, value);
        var job = PaletteGeometry.Point((PaletteGeometry.InnerRadius + PaletteGeometry.OuterRadius) / 2, PaletteGeometry.SectorDegrees(sector));
        var p = PaletteGeometry.TileCentre(sector, tile, count);
        panel.TabDown(); panel.PalettePointer(job.X, job.Y); panel.PalettePointer(p.X, p.Y); panel.TabUp();
    }

    [Theory]
    [InlineData("cuboid")]
    [InlineData("sphere")]
    [InlineData("ellipsoid")]
    [InlineData("cylinder")]
    [InlineData("polygon")]
    [InlineData("curve")]
    public void An_area_shape_picked_on_the_ring_closes_the_panel_and_says_the_clicks(string value)
    {
        var session = new PanelSessionTests.Session();
        var said = new List<string>();
        using var panel = new ShaperPanel(session) { Clock = () => 1, EscapeToast = said.Add };
        PickOnRing(panel, value);
        Assert.False(panel.IsOpen);
        panel.Tick();
        var sent = Assert.Single(session.Sent, s => s.Op == "sel");
        Assert.Equal(value, sent.Args.GetString("shape"));
        var label = ShaperJobs.Ring[AreaTile(value).Sector].Fan[AreaTile(value).Tile].Label;
        Assert.Contains(said, t => t.StartsWith(label, StringComparison.Ordinal) && t.Contains(Selections.AreaGuide.Left, StringComparison.Ordinal));
    }

    [Fact]
    public void A_mouse_click_on_an_area_tile_closes_the_ring_and_Tab_opens_it_again()
    {
        long now = 1000;
        var session = new PanelSessionTests.Session();
        var said = new List<string>();
        using var panel = new ShaperPanel(session) { Clock = () => now, EscapeToast = said.Add };
        var (sector, tile, count) = AreaTile("sphere");
        var layout = new ShaperUiLayout(1920, 1080, ShaperHints.Scale(1920, 1080));
        Vector2 Px(float x, float y) => new(layout.CentreX + x * layout.Unit, layout.CentreY + y * layout.Unit);
        var job = PaletteGeometry.Point((PaletteGeometry.InnerRadius + PaletteGeometry.OuterRadius) / 2, PaletteGeometry.SectorDegrees(sector));
        var at = PaletteGeometry.TileCentre(sector, tile, count);
        panel.TabDown(); panel.TabUp(); // a tap: the ring stays open for the mouse
        Assert.True(panel.PickerOpen);
        now += 400;
        panel.RingPointerInput(1920, 1080, Px(0, 0), false);
        panel.RingPointerInput(1920, 1080, Px(job.X, job.Y), false);
        panel.RingPointerInput(1920, 1080, Px(at.X, at.Y), false);
        panel.RingPointerInput(1920, 1080, Px(at.X, at.Y), true);
        Assert.False(panel.IsOpen);
        Assert.False(panel.PickerOpen);
        Assert.False(panel.TabHeld);
        Assert.Equal("area", panel.CurrentJob?.Id);
        Assert.Null(panel.ArmedTool); // Shaper mode's own clicks set the corners
        panel.Tick();
        Assert.Equal("sphere", Assert.Single(session.Sent, s => s.Op == "sel").Args.GetString("shape"));
        Assert.Single(said, t => t.Contains(Selections.AreaGuide.Short(Selections.AreaForm.Sphere), StringComparison.Ordinal));
        panel.TabDown();
        Assert.True(panel.IsOpen);
        Assert.Equal(PaletteMode.Held, panel.Palette.Mode);
    }

    [Fact]
    public void Ctrl_wheel_through_the_area_shapes_says_each_one_s_clicks()
    {
        var session = new PanelSessionTests.Session();
        var said = new List<string>();
        using var panel = new ShaperPanel(session) { Clock = () => 1, EscapeToast = said.Add };
        PickOnRing(panel, "cuboid");
        said.Clear();
        Assert.True(panel.Wheel(1, KeyMods.Ctrl));
        Assert.False(panel.IsOpen);
        var next = panel.CurrentVariant!;
        Assert.Equal("sphere", next.Value);
        Assert.Equal(ShaperLocale.Get("toasts.area_shape_ready", next.Label, Selections.AreaGuide.Short(Selections.AreaForm.Sphere)), Assert.Single(said));
        panel.Tick();
        Assert.Equal("sphere", session.Sent.Last(s => s.Op == "sel").Args.GetString("shape"));
    }

    [Fact]
    public void A_tile_in_the_Area_card_keeps_the_card_open()
    {
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session) { Clock = () => 1, EscapeToast = _ => { } };
        Assert.True(panel.OpenJob("area"));
        Assert.True(panel.Choose("area", ShaperJobs.ById("area")!.Variants.First(v => v.Value == "sphere").Id));
        Assert.True(panel.IsOpen);
    }

    [Theory]
    [InlineData("pos1")]
    [InlineData("pos2")]
    public void Where_I_aim_sends_the_aimed_cell(string op)
    {
        var session = new PanelSessionTests.Session { Aim = new CellPos(12, -3, 40) };
        using var panel = new ShaperPanel(session) { Clock = () => 1 };
        panel.AtAim(op);
        panel.Tick();
        var sent = Assert.Single(session.Sent, s => s.Op == op);
        Assert.Equal(new ShaperArgs().Set("pos", new CellPos(12, -3, 40)).GetString("pos"), sent.Args.GetString("pos"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Where_I_aim_asks_before_it_replaces_what_was_drawn(bool drawing)
    {
        CellPos[] points = [new(0, 6, 0), new(9, 6, 0), new(9, 6, 9)];
        var session = new PanelSessionTests.Session
        {
            Aim = new CellPos(2000, 6, 0),
            Area = new(Selections.AreaForm.Outline, drawing ? points : [], drawing, 3),
            Selection = new(3, new(Selections.SelectionShape.PolygonPrism, new(0, 6, 0, 10, 1, 10), 1, [(0, 0), (9, 0), (9, 9)]), null, null, 55),
        };
        using var panel = new ShaperPanel(session) { Clock = () => 1 };
        int Sent() { panel.Tick(); return session.Sent.Count(s => s.Op == "pos1"); }
        panel.AtAim("pos1");
        Assert.Equal(0, Sent());
        Assert.Equal("This area has 3 points. Click again to replace it with a new one.", panel.Message);
        Assert.NotEqual(0, panel.Signals.At(UiSignal.Refused));
        panel.AtAim("pos1");
        Assert.Equal(1, Sent());
        if (!drawing) return;
        session.Aim = new CellPos(20, 6, 0); // one more point
        panel.AtAim("pos1");
        Assert.Equal(2, Sent());
    }

    [Fact]
    public void Where_I_aim_with_nothing_aimed_at_sends_nothing_and_says_so()
    {
        var session = new PanelSessionTests.Session { Aim = null };
        using var panel = new ShaperPanel(session) { Clock = () => 1 };
        panel.AtAim("pos1");
        panel.Tick();
        Assert.DoesNotContain(session.Sent, s => s.Op == "pos1");
        Assert.Equal(ShaperLocale.Get("toasts.aim_first"), panel.Message);
        Assert.NotEqual(0, panel.Signals.At(UiSignal.Refused));
    }

    [Fact]
    public void Where_I_aim_with_an_unavailable_aim_says_its_reason_as_a_click_does()
    {
        var session = new PanelSessionTests.Session { Aim = null, Target = ShaperTarget.Unavailable("Too far away.") };
        using var panel = new ShaperPanel(session) { Clock = () => 1 };
        panel.AtAim("pos2");
        panel.Tick();
        Assert.DoesNotContain(session.Sent, s => s.Op == "pos2");
        Assert.Equal("Too far away.", panel.Message);
    }
}
