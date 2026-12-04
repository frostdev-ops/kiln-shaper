using KilnShaper.Panel;
using KilnShaper.Protocol;
using Xunit;
namespace KilnShaper.Tests;

/// <summary>panel-a (Direction A): the ring's sector maths, the hold/release gesture, the preview debounce and Esc.</summary>
public sealed class PanelPaletteTests
{
    [Theory]
    [InlineData(0, -200, 0)]      // straight up: Fill & replace
    [InlineData(141, -141, 1)]    // up-right: Shapes
    [InlineData(200, 0, 2)]       // right: Ground
    [InlineData(141, 141, 3)]     // down-right: Props
    [InlineData(0, 200, 4)]       // down: Blueprints
    [InlineData(-141, 141, 5)]    // down-left: Copy & paste
    [InlineData(-200, 0, 6)]      // left: Area
    [InlineData(-141, -141, 7)]   // up-left: History
    public void Pointer_direction_picks_the_sector_clockwise_from_the_top(float dx, float dy, int sector) =>
        Assert.Equal(sector, PaletteGeometry.SectorAt(dx, dy));

    [Fact] public void Sector_edges_sit_half_way_between_sector_centres_and_the_middle_picks_nothing()
    {
        // 22.5 degrees either side of straight up stays Fill; just past it is the neighbour.
        float r = 180;
        static (float, float) At(double degrees, float r) => ((float)(r * Math.Cos(degrees * Math.PI / 180)), (float)(r * Math.Sin(degrees * Math.PI / 180)));
        var (x1, y1) = At(-90 + 22, r); Assert.Equal(0, PaletteGeometry.SectorAt(x1, y1));
        var (x2, y2) = At(-90 + 23, r); Assert.Equal(1, PaletteGeometry.SectorAt(x2, y2));
        var (x3, y3) = At(-90 - 22, r); Assert.Equal(0, PaletteGeometry.SectorAt(x3, y3));
        var (x4, y4) = At(-90 - 23, r); Assert.Equal(7, PaletteGeometry.SectorAt(x4, y4));
        Assert.Equal(-1, PaletteGeometry.SectorAt(5, -5));
        Assert.Equal(-1, PaletteGeometry.SectorAt(0, 0));
        // A short flick inside the centre disc already points at a sector (the mouse direction picks it).
        Assert.Equal(2, PaletteGeometry.SectorAt(60, 3));
    }

    [Fact] public void Fan_tiles_sit_on_the_outer_arc_centred_on_their_sector_and_hit_test_back()
    {
        var first = PaletteGeometry.TileCentre(0, 0, 6);
        Assert.Equal(PaletteGeometry.FanRadius, MathF.Sqrt(first.X * first.X + first.Y * first.Y), 2);
        Assert.True(first.X < 0 && first.Y < 0);                         // the first variant is left of the top
        var last = PaletteGeometry.TileCentre(0, 5, 6);
        Assert.Equal(-first.X, last.X, 2); Assert.Equal(first.Y, last.Y, 2); // symmetric around straight up
        for (int i = 0; i < 6; i++)
        {
            var c = PaletteGeometry.TileCentre(2, i, 6);
            Assert.Equal(i, PaletteGeometry.TileAt(c.X, c.Y, 2, 6));
            Assert.Equal(i, PaletteGeometry.TileAt(c.X + 40, c.Y - 40, 2, 6));
        }
        // Neighbouring tiles never overlap: each centre only hits itself.
        var a = PaletteGeometry.TileCentre(4, 2, 6); var b = PaletteGeometry.TileCentre(4, 3, 6);
        Assert.True(MathF.Abs(a.X - b.X) > PaletteGeometry.TileSize || MathF.Abs(a.Y - b.Y) > PaletteGeometry.TileSize);
        Assert.Equal(-1, PaletteGeometry.TileAt(0, -150, 0, 6));
    }

    [Fact] public void Resolve_keeps_the_open_sector_while_the_pointer_is_on_its_fan_even_past_the_sector_edge()
    {
        static int Fan(int sector) => 6;
        var tile0 = PaletteGeometry.TileCentre(0, 0, 6);
        // The first tile of the top sector lies at about -134 degrees: by direction that is History (7).
        Assert.Equal(7, PaletteGeometry.SectorAt(tile0.X, tile0.Y));
        Assert.Equal(new PaletteHover(0, 0), PaletteGeometry.Resolve(tile0.X, tile0.Y, 0, Fan));
        // With nothing open yet, the direction decides.
        Assert.Equal(7, PaletteGeometry.Resolve(tile0.X, tile0.Y, -1, Fan).Sector);
        Assert.Equal(new PaletteHover(2, -1), PaletteGeometry.Resolve(150, 0, 0, Fan));
        Assert.Equal(new PaletteHover(-1, -1), PaletteGeometry.Resolve(1, 1, 3, Fan));
    }

    [Fact] public void Hold_tab_move_to_a_sector_and_release_picks_its_first_variant()
    {
        var g = new PaletteGesture();
        Assert.Equal(PaletteOutcome.Opened, g.TabDown(1000).Outcome);
        Assert.Equal(PaletteMode.Held, g.Mode);
        Assert.Equal(PaletteOutcome.None, g.TabDown(1050).Outcome);       // key repeat while held
        g.Move(new(2, -1));
        var r = g.TabUp(1100);                                            // a quick flick counts too
        Assert.Equal(new PaletteResult(PaletteOutcome.Pick, 2, 0), r);
        Assert.Equal(PaletteMode.Closed, g.Mode);
        Assert.Equal(PaletteOutcome.None, g.TabUp(1200).Outcome);
    }

    [Fact] public void Releasing_on_a_fan_tile_picks_that_variant()
    {
        var g = new PaletteGesture(); g.TabDown(0); g.Move(new(0, 3));
        Assert.Equal(new PaletteResult(PaletteOutcome.Pick, 0, 3), g.TabUp(900));
    }

    [Fact] public void A_tap_keeps_the_palette_open_for_clicks_and_a_long_hold_released_in_the_middle_cancels()
    {
        var g = new PaletteGesture(); g.TabDown(0);
        Assert.Equal(PaletteOutcome.Stay, g.TabUp(PaletteGesture.TapMs - 1).Outcome);
        Assert.Equal(PaletteMode.Browsing, g.Mode);
        Assert.Equal(PaletteOutcome.None, g.TabUp(5000).Outcome);          // a late release changes nothing
        Assert.Equal(new PaletteResult(PaletteOutcome.OpenCard, 4, -1), g.Click(new(4, -1)));
        Assert.Equal(PaletteMode.Closed, g.Mode);

        g.TabDown(0); g.TabUp(10); Assert.Equal(new PaletteResult(PaletteOutcome.Pick, 1, 2), g.Click(new(1, 2)));
        g.TabDown(0); g.TabUp(10); Assert.Equal(PaletteOutcome.None, g.Click(new(-1, -1)).Outcome);
        Assert.Equal(PaletteOutcome.Close, g.TabDown(20).Outcome);          // Tab again: back to the world
        Assert.Equal(PaletteMode.Closed, g.Mode);

        g.TabDown(0); g.Move(new(3, -1)); g.Move(new(-1, -1));
        Assert.Equal(PaletteOutcome.Cancel, g.TabUp(PaletteGesture.TapMs + 1).Outcome);
        Assert.Equal(PaletteMode.Closed, g.Mode);
    }

    [Fact] public void Escape_closes_the_palette_one_level_and_browsing_can_open_from_the_card()
    {
        var g = new PaletteGesture();
        Assert.Equal(PaletteOutcome.None, g.Escape().Outcome);
        g.TabDown(0); Assert.Equal(PaletteOutcome.Cancel, g.Escape().Outcome); Assert.Equal(PaletteMode.Closed, g.Mode);
        g.Browse(); Assert.Equal(PaletteMode.Browsing, g.Mode);
        Assert.Equal(PaletteOutcome.None, g.TabUp(10).Outcome);
        Assert.Equal(PaletteOutcome.Cancel, g.Escape().Outcome);
    }

    [Fact] public void Debounce_waits_for_a_quiet_moment_after_the_last_change_and_fires_once()
    {
        var d = new PreviewDebounce();
        Assert.False(d.Due(0));
        d.Changed(0); d.Changed(100); d.Changed(200);
        Assert.False(d.Due(200 + PreviewDebounce.DelayMs - 1));
        Assert.True(d.Due(200 + PreviewDebounce.DelayMs));
        d.Done(); Assert.False(d.Due(10_000));
        d.Changed(20_000); d.Cancel(); Assert.False(d.Due(30_000));
    }

    [Theory]
    [InlineData(true, true, true, true, true, PanelBack.CloseFlyout)]
    [InlineData(false, true, true, true, true, PanelBack.ClosePalette)]
    [InlineData(false, false, true, true, true, PanelBack.CloseMore)]
    [InlineData(false, false, false, true, true, PanelBack.Disarm)]
    [InlineData(false, false, false, false, true, PanelBack.DropPreview)]
    [InlineData(false, false, false, false, false, PanelBack.ClosePanel)]
    public void Esc_steps_back_one_level_at_a_time(bool flyout, bool palette, bool more, bool armed, bool preview, PanelBack step) =>
        Assert.Equal(step, PanelEscape.Step(flyout, palette, more, armed, preview));
}

/// <summary>Every function of the old eleven tabs stays reachable from the ring, its fans and cards, or the pills.</summary>
public sealed class PanelReachabilityTests
{
    private static readonly ShaperGrant Admin = new(true, true, "admin", ShaperTabs.All, 4_000_000, 100, 10, false, true, true, true, true, false, 64, "Ready");
    private static readonly ShaperGrant Builder = Admin with { Admin = false, Tabs = ShaperTabs.Builder };

    [Fact] public void The_ring_has_eight_jobs_clockwise_numbered_one_to_eight_and_blueprints_replaces_buildings()
    {
        Assert.Equal(8, ShaperJobs.Ring.Count);
        Assert.Equal(["fill", "shapes", "ground", "props", "blueprints", "copy", "area", "history"], ShaperJobs.Ring.Select(j => j.Id));
        Assert.Equal(Enumerable.Range(1, 8), ShaperJobs.Ring.Select(j => j.Number));
        Assert.Equal("Blueprints", ShaperJobs.Ring[4].Title);
        Assert.DoesNotContain(ShaperJobs.Ring.Concat(ShaperJobs.Pills), j => j.Title.Contains("Building", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(["chests", "zones", "tuning", "settings"], ShaperJobs.Pills.Select(j => j.Id));
        Assert.Same(ShaperJobs.Ring[2], ShaperJobs.ByNumber(3));
        Assert.Null(ShaperJobs.ByNumber(9));
    }

    [Fact] public void Every_tab_the_server_can_grant_is_reachable_from_the_ring_or_a_pill()
    {
        foreach (ShaperTabs tab in Enum.GetValues<ShaperTabs>())
        {
            if (tab is ShaperTabs.None or ShaperTabs.Builder or ShaperTabs.All) continue;
            Assert.Contains(ShaperJobs.Ring.Concat(ShaperJobs.Pills), j => j.Tab == tab ||
                j.Variants.Any(v => v.Tab == tab));
        }
    }

    [Fact] public void Every_old_fill_shape_brush_clipboard_selection_and_history_action_is_a_variant()
    {
        var ops = ShaperJobs.Ring.SelectMany(j => j.Variants).ToArray();
        foreach (var op in ShaperToolIds.ShapeTools) Assert.Contains(ops, v => v.Op == op);
        foreach (var shape in ShapeChoices.All) Assert.Contains(ops, v => v.Op == shape.Id && v.Label == shape.Name);
        foreach (var brush in new[] { "add", "dig", "smooth", "paint", "flatten", "replace" })
            Assert.Contains(ops, v => v.Op == "brush" && v.Value == brush);
        foreach (var clip in new[] { "copy", "cut", "paste", "stack", "move" }) Assert.Contains(ops, v => v.Op == clip);
        foreach (var shape in new[] { "cuboid", "sphere", "ellipsoid", "cylinder", "polygon" })
            Assert.Contains(ops, v => v.Op == "sel" && v.Value == shape);
        foreach (var history in new[] { "undo", "redo" }) Assert.Contains(ops, v => v.Op == history);
        Assert.All(ShaperJobs.Ring.SelectMany(j => j.Variants).GroupBy(v => v.Id), g => Assert.Single(g));
    }

    [Fact] public void Fans_show_at_most_five_main_variants_plus_More_when_there_are_more()
    {
        var fill = ShaperJobs.Ring[0];
        Assert.Equal(["Fill", "Replace", "Walls", "Floor", "Clear"], fill.Fan.Select(v => v.Label));
        Assert.True(fill.HasMore); Assert.Equal(6, fill.FanCount);
        Assert.All(ShaperJobs.Ring, j => Assert.True(j.Fan.Count <= ShaperJobs.MainVariants));
        Assert.Equal(0, ShaperJobs.Ring[3].FanCount);   // props opens its card
        Assert.Equal(0, ShaperJobs.Ring[4].FanCount);   // blueprints opens its browse view
        Assert.All(ShaperJobs.Ring[2].Fan, v => Assert.Equal(JobKind.Brush, v.Kind));
    }

    [Fact] public void Admin_areas_show_only_to_players_whose_group_allows_them()
    {
        Assert.Equal(["chests", "zones", "tuning", "settings"], ShaperJobs.VisiblePills(Admin).Select(j => j.Id));
        Assert.Equal(["settings"], ShaperJobs.VisiblePills(Builder).Select(j => j.Id));
        Assert.All(ShaperJobs.Ring, j => Assert.True(ShaperJobs.Allowed(j, Builder)));
        Assert.Empty(ShaperJobs.VisiblePills(ShaperGrant.None));
        Assert.False(ShaperJobs.Allowed(ShaperJobs.Ring[0], ShaperGrant.None));
        var noBrush = Builder with { Tabs = ShaperTabs.Builder & ~ShaperTabs.Brush };
        Assert.False(ShaperJobs.Allowed(ShaperJobs.Ring[2].Variants[0], noBrush));
        Assert.True(ShaperJobs.Allowed(ShaperJobs.Ring[2], noBrush));   // whole-area ground still works
        Assert.False(string.IsNullOrWhiteSpace(ShaperJobs.Why(ShaperJobs.Ring[0], ShaperGrant.None with { Text = "Ask an admin." })));
    }

    [Fact] public void Every_draft_the_panel_builds_fits_the_protocol_argument_limit()
    {
        var session = new PanelSessionTests.Session(); using var p = new ShaperPanel(session);
        foreach (var v in ShaperJobs.Ring.SelectMany(j => j.Variants))
            Assert.True(p.DraftFor(v).Parameters!.Count + 6 <= ShaperProtocol.MaxArgs, v.Id);
    }
}
