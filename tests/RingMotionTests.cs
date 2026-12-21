using System.Numerics;
using KilnShaper.Client;
using KilnShaper.Panel;
using Xunit;
namespace KilnShaper.Tests;

/// <summary>The tool ring's and tool strip's choreography (ui-ring): pure timing and state, never pixels. The ring's input and
/// hit tests use the final layout whatever the motion is doing.</summary>
[Collection("PanelBrushFactory")]
public sealed class RingMotionTests
{
    private static PanelMotion Opened(long at, PaletteHover? hover = null)
    {
        var motion = new PanelMotion();
        motion.Update(at - 16, false, PaletteHover.None, true);
        motion.Update(at, true, hover ?? PaletteHover.None, true);
        return motion;
    }

    [Fact]
    public void Sectors_reveal_one_after_another_clockwise_and_all_finish()
    {
        var m = Opened(1000);
        long t = 1000 + 3 * RingLook.SectorStaggerMs;
        Assert.True(m.SectorReveal(0, t) > m.SectorReveal(1, t));
        Assert.True(m.SectorReveal(1, t) > m.SectorReveal(2, t));
        Assert.Equal(0, m.SectorReveal(7, t));
        long gap = RingLook.SectorStaggerMs;
        Assert.InRange(gap, 15, 25); // the brief: 15–25 ms apart
        long done = 1000 + PanelMotion.Choreography;
        for (int s = 0; s < 8; s++) Assert.Equal(1, m.SectorReveal(s, done));
    }

    [Fact]
    public void The_ring_grows_from_point_nine_with_an_overshoot_and_settles_at_full_size()
    {
        var m = Opened(1000);
        Assert.Equal(RingLook.OpenFromScale, m.OpenScale(1000), 3);
        float peak = 0;
        for (long t = 1000; t <= 1000 + RingLook.OpenScaleMs; t += 4) peak = Math.Max(peak, m.OpenScale(t));
        Assert.True(peak > 1, "EaseOutBack overshoots before it settles");
        Assert.Equal(1, m.OpenScale(1000 + RingLook.OpenScaleMs), 3);
        Assert.Equal(1, m.Ring(5000).Scale, 3);
    }

    [Fact]
    public void The_centre_words_fade_in_last()
    {
        var m = Opened(1000);
        long early = 1000 + RingLook.CentreDelayMs - 1;
        Assert.Equal(0, m.Ring(early).CentreAlpha);
        Assert.True(m.Ring(early).Alpha > .9f, "the ring itself is already up");
        Assert.Equal(1, m.Ring(1000 + PanelMotion.Choreography).CentreAlpha, 3);
    }

    [Fact]
    public void Closing_fades_quickly_without_a_pop_and_settles_to_nothing()
    {
        var m = Opened(1000);
        m.Update(2000, true, PaletteHover.None, true);
        m.Update(2016, false, PaletteHover.None, true);
        float last = m.Ring(2016).Alpha;
        Assert.True(last > .99f);
        for (long t = 2016; t <= 2016 + RingLook.CloseMs; t += 4)
        {
            var f = m.Ring(t);
            Assert.True(f.Closing);
            Assert.True(f.Alpha <= last + 1e-5f, "never brightens on the way out");
            Assert.True(f.Scale <= 1.0001f, "never grows on the way out");
            last = f.Alpha;
        }
        Assert.Equal(0, m.Ring(2016 + RingLook.CloseMs).Alpha, 3);
        Assert.Equal(-1, m.Ring(2030).ChosenSector);
    }

    [Fact]
    public void A_pick_contracts_toward_the_chosen_tool_which_stays_lit_and_flashes()
    {
        var job = ShaperJobs.Ring[2];
        var m = Opened(1000, new(2, 1));
        // Ground's Brushes group open: Back, Raise, Dig…; Dig (the fan's second tool) is the band's third tile.
        m.Update(1300, true, new(2, 2), true, 0);
        var signals = new UiSignals();
        signals.Raise(UiSignal.ToolPicked, 1305, job.Fan[1].Id);
        m.Update(1316, false, PaletteHover.None, true);
        m.Chosen(signals, 1316);
        Assert.Equal((2, 2), (m.PickSector, m.PickTile));
        var f = m.Ring(1316 + RingLook.PickCloseMs / 2);
        Assert.Equal(2, f.ChosenSector); Assert.Equal(2, f.ChosenTile);
        Assert.True(f.Chosen >= f.Alpha, "the chosen tool outlasts the rest");
        Assert.True(f.Press > 0);
        // Sector 2 points right (0°): the drawn ring moves toward it.
        Assert.True(f.ShiftX > 0);
        Assert.True(f.Scale < 1);
        Assert.True(m.Ring(1305 + RingLook.PickFlashMs / 4).Flash > .5f);
        // A pick from an earlier opening is not this close's choice.
        var again = Opened(5000);
        again.Update(5100, false, PaletteHover.None, true);
        again.Chosen(signals, 5100);
        Assert.Equal(-1, again.PickSector);
    }

    [Fact]
    public void The_ring_stays_drawn_until_a_picks_close_ends_and_no_longer_after()
    {
        var job = ShaperJobs.Ring[2];
        var m = Opened(1000, new(2, 1));
        m.Update(1300, true, new(2, 1), true);
        var signals = new UiSignals();
        signals.Raise(UiSignal.ToolPicked, 1305, job.Fan[1].Id);
        m.Update(1316, false, PaletteHover.None, true);
        m.Chosen(signals, 1316);
        // Late in the close the chosen tool is still on screen (its own fade ends with the close, not with Open's tween).
        long late = 1316 + RingLook.PickCloseMs * 9 / 10 + 5;
        Assert.True(m.Ring(late).Chosen > .1f);
        Assert.True(m.Visible(late), "the ring is still drawn while the chosen tool shows");
        Assert.False(m.Visible(1316 + RingLook.PickCloseMs));
        // A plain close is drawn for its own (shorter) length.
        var plain = Opened(5000);
        plain.Update(5100, false, PaletteHover.None, true);
        Assert.True(plain.Visible(5100 + RingLook.CloseMs - 1));
        Assert.False(plain.Visible(5100 + RingLook.CloseMs));
        Assert.False(new PanelMotion().Visible(10));
    }

    [Fact]
    public void A_sector_click_without_a_variant_id_contracts_toward_the_last_hovered_sector()
    {
        var m = Opened(1000, new(5, -1));
        m.Update(1200, true, new(5, -1), true);
        var signals = new UiSignals();
        signals.Raise(UiSignal.ToolArmed, 1210, "Some tool");
        m.Update(1216, false, PaletteHover.None, true);
        m.Chosen(signals, 1216);
        Assert.Equal(5, m.PickSector);
        Assert.Equal(-1, m.PickTile);
    }

    [Fact]
    public void Hover_pops_past_its_size_then_settles_and_unhover_never_undershoots()
    {
        var pop = new PopTween();
        pop.To(1, 0, RingLook.PopMs);
        float peak = 0;
        for (long t = 0; t <= RingLook.PopMs; t += 2) peak = Math.Max(peak, pop.At(t));
        Assert.True(peak > 1);
        Assert.Equal(1, pop.At(RingLook.PopMs), 3);
        pop.To(0, 1000, RingLook.PopMs);
        for (long t = 1000; t <= 1000 + RingLook.PopMs; t += 2) Assert.InRange(pop.At(t), 0, 1);
        // Interrupting continues from what is on screen.
        pop.To(1, 2000, RingLook.PopMs);
        float mid = pop.At(2050);
        pop.To(0, 2050, RingLook.PopMs);
        Assert.Equal(mid, pop.At(2050), 4);
    }

    [Fact]
    public void The_band_tools_unfold_one_after_another_and_restart_for_a_new_job()
    {
        var m = Opened(1000, new(2, -1));
        long t = m.FanShownAt + RingLook.TileStaggerMs * 2;
        Assert.True(m.TileReveal(0, t) > m.TileReveal(1, t));
        Assert.True(m.TileReveal(1, t) > m.TileReveal(2, t));
        Assert.Equal(1, m.TileReveal(PanelMotion.MaxTiles - 1, m.FanShownAt + RingLook.TileStaggerMs * PanelMotion.MaxTiles + RingLook.TileRevealMs));
        m.Update(1500, true, new(2, -1), true);
        long shown = m.FanShownAt;
        int other = Enumerable.Range(0, 8).First(s => s != 2 && ShaperJobs.Ring[s].FanCount > 0);
        m.Update(1520, true, new(other, -1), true);
        Assert.Equal(1520, m.FanShownAt);
        Assert.NotEqual(shown, m.FanShownAt);
        Assert.Equal(other, m.FanSector);
    }

    [Fact]
    public void Reopening_while_the_ring_fades_out_keeps_it_on_screen_instead_of_restarting()
    {
        var m = Opened(1000);
        m.Update(1400, true, PaletteHover.None, true);
        m.Update(1416, false, PaletteHover.None, true);
        m.Update(1450, true, PaletteHover.None, true);
        for (int s = 0; s < 8; s++) Assert.Equal(1, m.SectorReveal(s, 1450));
        Assert.Equal(1, m.OpenScale(1450), 3);
    }

    [Fact]
    public void Every_band_variant_is_found_by_its_id()
    {
        for (int s = 0; s < 8; s++)
            for (int i = 0; i < ShaperJobs.Ring[s].FanCount; i++)
            {
                var (sector, tile) = PanelMotion.Locate(ShaperJobs.Ring[s].Fan[i].Id);
                // Ids are unique across the ring, so they map back to themselves.
                Assert.Equal((s, i), (sector, tile));
            }
        Assert.Equal((-1, -1), PanelMotion.Locate("no.such.tool"));
    }

    [Fact]
    public void Group_offsets_are_unchanged_by_caching()
    {
        for (int s = 0; s < 8; s++)
        {
            var variants = ShaperJobs.Ring[s].Variants;
            int split = variants.TakeWhile(v => v.Group == variants.FirstOrDefault()?.Group).Count();
            for (int i = 0; i < variants.Count; i++)
            {
                float expected = split > 0 && split < variants.Count ? (i < split ? -2 : 2) : 0;
                Assert.Equal(expected, PaletteGeometry.GroupOffset(s, i, variants.Count));
            }
        }
    }

    [Fact]
    public void The_strip_light_follows_the_preview_and_flashes_results()
    {
        Assert.Equal(StripStatus.Idle, StripLight.Status(PreviewPhase.Empty, false));
        Assert.Equal(StripStatus.Building, StripLight.Status(PreviewPhase.Loading, false));
        Assert.Equal(StripStatus.Ready, StripLight.Status(PreviewPhase.Ready, false));
        Assert.Equal(StripStatus.Applying, StripLight.Status(PreviewPhase.Applying, false));
        Assert.Equal(StripStatus.Applying, StripLight.Status(PreviewPhase.Empty, true));
        var signals = new UiSignals();
        Assert.Null(StripLight.Result(signals, 1000));
        signals.Raise(UiSignal.Applied, 1000);
        Assert.Equal(UiSignal.Applied, StripLight.Result(signals, 1100)!.Value.Signal);
        signals.Raise(UiSignal.Refused, 1200, "No room");
        Assert.Equal(UiSignal.Refused, StripLight.Result(signals, 1300)!.Value.Signal);
        Assert.Null(StripLight.Result(signals, 1200 + RingLook.ResultFlashMs));
        signals.Raise(UiSignal.ToolArmed, 4000);
        // Like the card's status chip: a preview that Enter can't place yet is not "ready", and a newer preview ends a flash.
        Assert.Equal(StripStatus.Idle, StripLight.Status(PreviewPhase.Ready, false, readyUsable: false));
        signals.Raise(UiSignal.Applied, 5000);
        Assert.NotNull(StripLight.Result(signals, 5100));
        signals.Raise(UiSignal.PreviewBuilding, 5150);
        Assert.Null(StripLight.Result(signals, 5200));
        Assert.Equal(4000, StripLight.SweepAt(signals, 3000));
        Assert.Equal(4500, StripLight.SweepAt(signals, 4500));
    }

    [Fact]
    public void A_mouse_flick_on_the_first_frame_of_the_opening_picks_from_the_final_layout()
    {
        long now = 1000;
        using var p = new ShaperPanel(new PanelSessionTests.Session()) { Clock = () => now };
        var layout = new ShaperUiLayout(1920, 1080, ShaperHints.Scale(1920, 1080));
        // Ground's band shows its groups; the flick lands on the second, Area.
        var tile = PaletteGeometry.Point(PaletteGeometry.ToolRadius, RingBands.Arc(2, -1, 1).CentreDegrees);
        Vector2 Px(float x, float y) => new(layout.CentreX + x * layout.Unit, layout.CentreY + y * layout.Unit);
        p.TabDown();
        p.RingPointerInput(1920, 1080, Px(0, 0), false);       // where the cursor rested: not a choice
        p.RingPointerInput(1920, 1080, Px(180, 0), false);     // onto Ground
        p.RingPointerInput(1920, 1080, Px(tile.X, tile.Y), false); // straight onto its second group
        Assert.Equal(new PaletteHover(2, 1), p.Palette.Hover);
        now += 20;
        p.TabUp();
        Assert.True(p.PickerOpen);
        Assert.Equal(1, p.Palette.BandGroup(2));
        // Then its third tile (Back, Smooth, Level…) from the group's final layout too, on the band's first frame.
        now += 400;
        var level = PaletteGeometry.Point(PaletteGeometry.ToolRadius, RingBands.Arc(2, 1, 2).CentreDegrees);
        p.RingPointerInput(1920, 1080, Px(level.X, level.Y), false);
        Assert.Equal(new PaletteHover(2, 2), p.Palette.Hover);
        p.RingPointerInput(1920, 1080, Px(level.X, level.Y), true);
        Assert.Equal("ground.area.flatten", p.CurrentVariant?.Id);
        Assert.Equal(UiSignal.ToolPicked, p.Signals.Latest(UiSignal.ToolPicked));
    }
}
