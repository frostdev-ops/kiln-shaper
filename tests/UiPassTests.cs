using Kiln;
using KilnShaper.Client;
using KilnShaper.Ops;
using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

public sealed class UiPassTests
{
    [Fact]
    public void Every_outer_tool_segment_has_a_radial_gutter_and_real_angular_gaps()
    {
        for (int s = 0; s < 8; s++)
        {
            int count = ShaperJobs.Ring[s].FanCount;
            for (int i = 0; i < count; i++)
            {
                var arc = PaletteGeometry.TileArc(s, i, count);
                Assert.True(arc.Inner - PaletteGeometry.OuterRadius >= 24);
                if (i > 0) Assert.True(arc.Start - PaletteGeometry.TileArc(s, i - 1, count).End >= 2);
                Assert.True(arc.Inner * MathF.Sin(PaletteGeometry.ToolGapDegrees * MathF.PI / 180) >= 9);
            }
        }
    }

    [Theory]
    [InlineData("add", "Raise")]
    [InlineData("dig", "Dig")]
    [InlineData("smooth", "Smooth")]
    [InlineData("flatten", "Level")]
    [InlineData("paint", "Paint")]
    [InlineData("replace", "Swap material")]
    public void Typed_and_ring_brushes_use_the_tile_name(string kind, string expected)
    {
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        panel.Choose("ground", "ground." + kind);
        Assert.Equal(expected, panel.ArmedTool?.Name);
        var typed = new BrushDabTool(session, new("brush", Parameters: new Dictionary<string, string> { ["kind"] = kind }));
        Assert.Equal(expected, typed.Name);
        var history = new BrushSettings(Enum.Parse<KilnShaper.Core.Ops.BrushKind>(kind, true), 4, 1, "none", null, null,
            KilnShaper.Core.Masks.CellMask.All, null, null);
        Assert.Equal(expected, history.Label);
    }

    [Fact]
    public void Settings_open_without_Tab_and_preserve_the_live_tool_and_preview()
    {
        using var panel = new ShaperPanel(new PanelSessionTests.Session());
        panel.Choose("shapes", "shapes.sphere");
        var tool = panel.ArmedTool!;
        tool.TryWheel(3, KeyMods.Shift, false);
        panel.Stage(new("sphere"));
        uint id = panel.State.PreviewId;
        panel.OpenToolSettings();
        Assert.True(panel.IsOpen); Assert.False(panel.PickerOpen);
        Assert.Same(tool, panel.ArmedTool); Assert.Equal(id, panel.State.PreviewId);
        Assert.Contains("size 7", panel.ToolSummary);
        panel.OpenToolSettings(); Assert.False(panel.IsOpen);
        Assert.Same(tool, panel.ArmedTool);
        panel.TabDown(); Assert.True(panel.PickerOpen);
    }

    [Fact]
    public void Brush_wheel_settings_survive_opening_settings_and_stay_with_their_tool()
    {
        using var panel = new ShaperPanel(new PanelSessionTests.Session());
        panel.Choose("ground", "ground.smooth");
        panel.ArmedTool!.TryWheel(4, KeyMods.Shift, false);
        panel.ArmedTool.TryWheel(-10, KeyMods.Alt, false);
        Assert.Contains("Smooth · size 8 · strength 50%", panel.ToolSummary);
        panel.OpenToolSettings();
        Assert.Equal("8", panel.DraftFor(panel.CurrentVariant!).Parameters!["radius"]);
        Assert.Equal("0.5", panel.DraftFor(panel.CurrentVariant!).Parameters!["strength"]);
        panel.Close(); panel.Wheel(1, KeyMods.Ctrl);
        Assert.StartsWith("Level · size 4 · strength 100%", panel.ToolSummary); // Level has its own
        panel.Wheel(-1, KeyMods.Ctrl);
        Assert.StartsWith("Smooth · size 8 · strength 50%", panel.ToolSummary); // and Smooth's come back with it
    }

    [Fact]
    public void A_pick_is_marked_until_it_is_put_away_and_no_message_repeats_the_strip()
    {
        var said = new List<string>();
        using var panel = new ShaperPanel(new PanelSessionTests.Session()) { EscapeToast = said.Add };
        panel.Choose("ground", "ground.smooth");
        Assert.True(panel.IsPicked(panel.CurrentVariant!));
        Assert.True(panel.Choose("shapes", "shapes.sphere"));
        Assert.True(panel.Choose("fill", "fill.walls"));
        Assert.Empty(said); // the strip and the badge name the tool
        panel.Choose("ground", "ground.smooth");
        panel.Disarm(); Assert.False(panel.IsPicked(panel.CurrentVariant!));
    }

    [Fact]
    public void Picker_has_one_contextual_row_not_world_edit_instructions()
    {
        var row = Hands.Row(new PanelSessionTests.Session().Selection, true, null, null, EscapeStep.ClosePanel, picking: true);
        Assert.DoesNotContain(row.Hints, h => h.Label.Contains("Corner"));
        Assert.Single(row.Hints, h => h.Key == "1–8"); Assert.Null(row.Status);
        var options = ShaperInput.Options(false, false, _ => { }, _ => { }, _ => { });
        Assert.Contains(ShaperInput.G, options.Keys);
    }

    [Fact]
    public void A_tapped_open_picker_does_not_tell_the_player_to_release_an_already_released_key()
    {
        var row = Hands.Row(new PanelSessionTests.Session().Selection, true, null, null, EscapeStep.ClosePanel, picking: true);
        Assert.DoesNotContain(row.Hints, h => h.Key == "Tab");
        Assert.Equal("Close tools", Assert.Single(row.Hints, h => h.Key == "Esc").Label);
        var heldRow = Hands.Row(new PanelSessionTests.Session().Selection, true, null, null, EscapeStep.ClosePanel, picking: true, pickerHeld: true);
        Assert.Equal("Release to pick", Assert.Single(heldRow.Hints, h => h.Key == "Tab").Label);
        using var panel = new ShaperPanel(new PanelSessionTests.Session()) { Clock = () => 1000 };
        panel.TabDown(); Assert.True(panel.PickerHeld);
        panel.TabUp(); Assert.False(panel.PickerHeld); Assert.True(panel.PickerOpen);
    }

    [Fact]
    public void Layout_fits_all_jobs_resolutions_and_scales_without_overlaps()
    {
        foreach (var (w, h) in new[] { (640, 480), (1280, 720), (1920, 1080), (3440, 1440), (1080, 1920) })
        for (float scale = .75f; scale <= 1.501f; scale += .05f)
        foreach (var job in ShaperJobs.Ring)
        {
            var l = new ShaperUiLayout(w, h, scale);
            var rects = new List<ShaperRect> { l.Menu, l.Strip, l.Hint, l.BadgeZone };
            // (a section with groups never shows every tool at once: RingGroupsTests)
            for (int i = 0; i < job.FanCount && job.RingGroups.Count == 0; i++)
            {
                var tileBounds = l.Tile(job.Number - 1, i, job.FanCount);
                Assert.True(tileBounds.X >= l.Menu.X - .01f && tileBounds.Y >= l.Menu.Y - .01f && tileBounds.Right <= l.Menu.Right + .01f && tileBounds.Bottom <= l.Menu.Bottom + .01f);
                var c = PaletteGeometry.TileCentre(job.Number - 1, i, job.FanCount);
                Assert.Equal(i, PaletteGeometry.TileAt(c.X, c.Y, job.Number - 1, job.FanCount));
            }
            foreach (var r in rects)
            {
                Assert.True(r.X >= 0 && r.Y >= 0 && r.Right <= w && r.Bottom <= h, $"Off screen at {w}x{h}, scale {scale}");
                foreach (var other in rects.Where(o => o != r)) Assert.False(r.Overlaps(other), $"Overlap at {w}x{h}, scale {scale}, job {job.Id}");
            }
            foreach (var j in ShaperJobs.Ring.Concat(ShaperJobs.Pills))
            {
                var (card, flyout) = l.Options(j.Width, ShaperPanel.HeightFor(j.Id), true);
                Assert.False(card.Overlaps(flyout));
                Assert.True(flyout.X >= 0 && card.Right <= w && card.Y >= 0 && card.Bottom <= h);
            }
        }
    }
}
