using KilnShaper.Client;
using KilnShaper.Panel;
using Xunit;
namespace KilnShaper.Tests;

public sealed class OuterArcMotionTests
{
    [Fact]
    public void Submenu_tools_follow_a_concentric_band_not_boxes_or_a_column()
    {
        for (int sector = 0; sector < 8; sector++) for (int i = 0; i < 6; i++)
        {
            var p = PaletteGeometry.TileCentre(sector, i, 6);
            Assert.Equal(327, MathF.Sqrt(p.X * p.X + p.Y * p.Y), 2);
            Assert.Equal(i, PaletteGeometry.TileAt(p.X, p.Y, sector, 6));
        }
    }

    [Fact]
    public void Ring_envelope_contains_every_open_arc_at_every_supported_scale()
    {
        foreach (var (w, h) in new[] { (1280, 720), (1920, 1080), (3440, 1440), (640, 480) })
        for (float scale = .75f; scale <= 1.501f; scale += .05f)
        {
            var envelope = ShaperUiLayout.RingEnvelope(w, h, scale);
            var layout = new ShaperUiLayout(w, h, scale);
            Assert.True(envelope.X >= 0 && envelope.Y >= 0 && envelope.X + envelope.Width <= w && envelope.Y + envelope.Height <= h);
            for (int s = 0; s < 8; s++) for (int i = 0; i < ShaperJobs.Ring[s].FanCount; i++)
            {
                var tile = layout.Tile(s, i, ShaperJobs.Ring[s].FanCount);
                Assert.True(tile.X >= envelope.X - .01f && tile.Y >= envelope.Y - .01f && tile.Right <= envelope.X + envelope.Width + .01f && tile.Bottom <= envelope.Y + envelope.Height + .01f);
            }
        }
    }

    [Fact]
    public void Motion_is_time_based_interruptible_and_repeating_a_target_does_not_restart_it()
    {
        var tween = new UiTween(); tween.To(1, 1000, ShaperUiMotion.ArcMs);
        Assert.Equal(0, tween.At(1000));
        float current = tween.At(1060);
        Assert.InRange(current, 0.6f, 0.8f);
        Assert.Equal(current, tween.To(0, 1060, ShaperUiMotion.ArcMs));
        Assert.Equal(current, tween.At(1060));
        Assert.InRange(tween.At(1100), 0, current);
        tween.To(0, 1150, ShaperUiMotion.ArcMs); Assert.Equal(0, tween.At(1240));
        foreach (int fps in new[] { 30, 60, 144, 240 })
        {
            var motion = new PanelMotion();
            for (double t = 0; t < 180; t += 1000d / fps) motion.Update((long)t, true, new(2, 2), true);
            motion.Update(180, true, new(2, 2), true);
            Assert.Equal(1, motion.Open.At(180)); Assert.Equal(1, motion.ArcReveal.At(180));
            Assert.Equal(0, motion.ArcAngle.At(180));
        }
    }

    [Fact]
    public void Text_changes_crossfade_from_the_visible_values_even_when_interrupted()
    {
        var text = new UiTextMotion(); text.Sample("Raise", 0);
        Assert.Equal(1, Assert.Single(text.Sample("Raise", 140)).Alpha);
        Assert.Equal("Raise", Assert.Single(text.Sample("Smooth", 140)).Text);
        var before = text.Sample("Smooth", 200).ToDictionary(x => x.Text, x => x.Alpha);
        var interrupted = text.Sample("Dig", 200).ToDictionary(x => x.Text, x => x.Alpha);
        Assert.Equal(before, interrupted);
        Assert.Equal("Dig", Assert.Single(text.Sample("Dig", 340)).Text);
    }

    [Fact]
    public void A_fast_flick_picks_the_final_arc_even_before_the_open_animation_draws()
    {
        using var panel = new ShaperPanel(new PanelSessionTests.Session()) { Clock = () => 1 };
        var p = PaletteGeometry.TileCentre(2, 2, ShaperJobs.Ring[2].FanCount);
        panel.TabDown(); panel.PalettePointer(180, 0); panel.PalettePointer(p.X, p.Y); panel.TabUp();
        Assert.Equal("Smooth", panel.ArmedTool?.Name); Assert.False(panel.IsOpen);
    }

    [Fact]
    public void Confirmation_fades_in_instead_of_popping_on_the_first_frame()
    {
        var toast = new ShaperToastSlot(); toast.Show("Smooth brush ready", 1000);
        Assert.Equal(0, toast.At(1000)!.Value.Alpha);
    }
}
