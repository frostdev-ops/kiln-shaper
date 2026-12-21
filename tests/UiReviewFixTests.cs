using Kiln;
using KilnShaper.Ops;
using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

public sealed class UiReviewFixTests
{
    [Fact]
    public void Wedge_content_stays_separate_and_inside_even_while_unfolding_at_every_scale()
    {
        foreach (var (w, h) in new[] { (1280, 720), (1920, 1080), (3440, 1440) })
        foreach (float scale in new[] { .75f, 1f, 1.25f, 1.5f })
        for (int sector = 0; sector < 8; sector++)
        for (int i = 0; i < ShaperJobs.Ring[sector].FanCount; i++)
        foreach (float reveal in new[] { .01f, .1f, .4f, .75f, 1f })
        {
            var job = ShaperJobs.Ring[sector];
            var unit = new ShaperUiLayout(w, h, scale).Unit;
            var arc = PaletteGeometry.AnimatedTileArc(PaletteGeometry.SectorDegrees(sector), i, job.FanCount, reveal,
                PaletteGeometry.GroupOffset(sector, i, job.FanCount));
            var content = ToolArcContent.Layout(arc, job.Fan[i].Label, "Whole area", (text, size) => (text.Length * size * .65f, size * 1.25f));
            // ring-text: the name's lines (one or two, each centred), and a caption only when it kept its room.
            var parts = new[] { content.Ready, content.Icon }.Concat(content.NameLines.Select(l => l.Bounds))
                .Concat(content.CaptionLine is { } caption ? [caption.Bounds] : []).ToArray();
            for (int a = 0; a < parts.Length; a++)
            {
                var r = parts[a];
                Assert.True(r.Width > 0 && r.Height > 0);
                foreach (float x in new[] { r.X, r.Right })
                foreach (float y in new[] { r.Y, r.Bottom })
                    Assert.True(arc.Contains(x, y), $"{w}x{h}@{scale}, sector {sector}, tile {i}, reveal {reveal}: {r} leaves {arc}");
                for (int b = a + 1; b < parts.Length; b++)
                {
                    var other = parts[b];
                    Assert.False(new ShaperRect(r.X * unit, r.Y * unit, r.Width * unit, r.Height * unit).Overlaps(
                        new(other.X * unit, other.Y * unit, other.Width * unit, other.Height * unit)));
                }
            }
        }
    }

    [Fact]
    public void Releasing_Tab_in_the_group_gap_does_not_arm_Raise()
    {
        using var panel = new ShaperPanel(new PanelSessionTests.Session()) { Clock = () => 1000 };
        panel.Choose("ground", "ground.dig");
        var tool = panel.ArmedTool;
        panel.TabDown();
        panel.PalettePointer(180, 0);
        // Ground's band shows its two groups (Brushes, Area): the gap between them.
        var before = RingBands.Arc(2, -1, 0);
        var after = RingBands.Arc(2, -1, 1);
        var gap = PaletteGeometry.Point(PaletteGeometry.ToolRadius, (before.End + after.Start) / 2);
        panel.PalettePointer(gap.X, gap.Y);
        Assert.Equal(2, panel.Palette.Hover.Sector); // Keep the band while crossing the gap.
        Assert.Equal(-1, panel.Palette.Hover.Tile);
        Assert.Equal(PaletteOutcome.None, panel.Palette.Click(panel.Palette.Hover).Outcome);
        Assert.True(panel.PickerHeld);
        panel.TabUp();
        Assert.Same(tool, panel.ArmedTool);
        Assert.Equal("Dig", panel.ArmedTool!.Name);
    }

    [Fact]
    public void Closing_the_panel_settles_all_visual_channels_without_restarting_them()
    {
        var motion = new PanelMotion();
        motion.Update(0, true, new(2, 2), true);
        motion.Update(200, true, new(2, 2), true);
        Assert.Equal(1, motion.Open.At(200));
        motion.Update(200, false, PaletteHover.None, false);
        for (int i = 0; i < 100; i++) motion.Update(400 + i, false, PaletteHover.None, false);
        Assert.Equal(0, motion.Open.At(500));
        Assert.Equal(0, motion.Strip.At(500));
        Assert.Equal(0, motion.ArcReveal.At(500));
        Assert.All(motion.Slice.Concat(motion.Contents), channel => Assert.Equal(0, channel.At(500)));
    }

    [Fact]
    public void Brush_settings_are_stable_render_snapshots_across_wheel_and_editor_changes()
    {
        var brush = new BrushDabTool(new PanelSessionTests.Session(), new("brush", Parameters:
            new Dictionary<string, string> { ["kind"] = "smooth", ["radius"] = "4", ["strength"] = "1" }));
        var first = brush.Settings;
        brush.TryWheel(2, KeyMods.Shift, false);
        Assert.Equal("4", first["radius"]);
        Assert.Equal("6", brush.Settings["radius"]);
        var second = brush.Settings;
        brush.Use(new Dictionary<string, string> { ["kind"] = "dig", ["radius"] = "8", ["strength"] = "0.5" });
        Assert.Equal("smooth", second["kind"]);
        Assert.Equal("6", second["radius"]);
        Assert.Equal("Dig · size 8 · strength 50% · firm edge", brush.Summary);
    }
}
