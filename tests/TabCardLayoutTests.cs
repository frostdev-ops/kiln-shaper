using KilnShaper.Chests;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Zones;
using Xunit;

namespace KilnShaper.Tests;

public sealed class TabCardLayoutTests
{
    [Fact]
    public void Numbers_and_picture_grids_fit_the_real_card_width_at_every_requested_scale()
    {
        foreach (var (w, h) in new[] { (1280, 720), (1920, 1080), (3440, 1440) })
        for (float scale = .75f; scale <= 1.501f; scale += .05f)
        foreach (var job in ShaperJobs.Ring.Concat(ShaperJobs.Pills))
        {
            var card = PanelChromeLayout.Options(w, h, scale, job.Width, ShaperPanel.HeightFor(job.Id), false).Card;
            float available = card.Width - 40 * scale;
            var widths = TabCardControls.NumberWidths(available, scale);
            Assert.True((2 * widths.Stepper + widths.Slider + 16) * scale <= available + .01f,
                $"{job.Id}: numeric controls clip at {w}x{h}, scale {scale}");
            var grid = TabCardControls.Grid(available, scale);
            Assert.True(grid.Width <= available + .01f);
            for (int i = 0; i < 64; i++)
            {
                var tile = grid.Tile(0, 0, i);
                Assert.True(tile.X >= 0 && tile.Right <= available + .01f);
                for (int j = 0; j < i; j++) Assert.False(tile.Overlaps(grid.Tile(0, 0, j)));
            }
            if (available / scale < 400) Assert.True(TabCardControls.CompactPages(available, scale, 4));
        }
    }

    [Fact]
    public void Narrow_page_navigation_is_one_menu_not_a_tall_wall_of_chips()
    {
        Assert.True(TabCardControls.CompactPages(300, 1.5f, 4));
        Assert.True(TabCardControls.CompactPages(900, 1, 12));
        Assert.False(TabCardControls.CompactPages(600, 1, 4));
        Assert.Equal(["Display", "Saving & undo", "Kept areas"], TabCardControls.SettingsPages);
    }

    [Fact]
    public void Chest_disabled_reasons_match_staging_and_do_not_remove_any_actions()
    {
        var s = new TabUsabilityTests.Session();
        using var m = new ChestPanelModel(s, a => a());
        foreach (string action in new[] { "place", "apply", "edit", "clear" })
        {
            string? reason = m.StageReason(action, null);
            Assert.NotNull(reason); Assert.Null(m.Stage(action, null)); Assert.Equal(reason, m.Message);
        }
        m.SetDraft(new() { Loot = "none", Look = "box" });
        Assert.Null(m.StageReason("place", new(1, 2, 3)));
        Assert.NotNull(m.Stage("place", new(1, 2, 3)));
        s.Temporary = true;
        Assert.Contains("Choose Kept in Settings", m.StageReason("place", new(1, 2, 3)));
        Assert.Null(m.StageReason("apply", new(1, 2, 3))); // changing an existing chest is still supported
    }

    [Fact]
    public void Each_chest_picker_keeps_its_own_loading_or_refusal_feedback()
    {
        var s = new TabUsabilityTests.Session();
        using var m = new ChestPanelModel(s, a => a());
        m.LoadPicker("looks", 0, ""); m.LoadPicker("loot", 0, "");
        Assert.Equal("Loading…", m.LoadNote("looks"));
        s.Refuse(1, "Chest looks are unavailable.");
        s.Reply(2, "chest-catalog", true, "Ready", ChestWire.Page(Array.Empty<ChestPickerRow>(), new(), "Ready").Data);
        Assert.Equal("Chest looks are unavailable.", m.LoadNote("looks"));
        Assert.Equal("", m.LoadNote("loot"));
        m.LoadPicker("looks", 0, "new");
        Assert.Equal("Loading…", m.LoadNote("looks"));
    }

    [Fact]
    public void Zone_names_are_free_text_but_the_preview_freezes_the_name_and_rules()
    {
        var m = new ZonesViewModel();
        m.Rename("Town square");
        var draft = m.Draft();
        m.Rename("Other name");
        Assert.Equal("Town square", draft.Parameters!["name"]);
        var s = new TabUsabilityTests.Session();
        m.Refresh(s, 1000);
        Assert.True(m.Loading); Assert.False(m.HasCatalogue);
        m.Enqueue(new ShaperResult(1, "zone.list", true, 0, 0, "Ready", new ShaperArgs()));
        m.ReadReplies(s, 1001);
        Assert.False(m.Loading); Assert.True(m.HasCatalogue);
        m.Clear(); Assert.False(m.HasCatalogue);
    }
}
