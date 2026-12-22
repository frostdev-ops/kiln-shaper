using KilnShaper.Client;
using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

public sealed class UiMergeTests
{
    private static string Source(string file, [System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "..", file));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Picker_has_one_close_hint_and_a_mouse_button_for_picking(bool held)
    {
        var row = Hands.Row(new PanelSessionTests.Session().Selection, true, null, null, EscapeStep.ClosePanel, picking: true, pickerHeld: held);
        Assert.Single(row.Hints, h => h.Label == "Close tools");
        var pick = Assert.Single(row.Hints, h => h.Label == "Pick tool");
        Assert.Equal(ShaperHintInput.LeftClick, pick.Input);
        var parts = ShaperHintBoard.Lay(row, 1280, 720, 1, (t, size) => t.Length * size * .53f);
        Assert.Contains(parts, p => p.Piece == HintPiece.Mouse && p.Input == ShaperHintInput.LeftClick);
        Assert.DoesNotContain(parts, p => p.Piece == HintPiece.Key && p.Text.Length == 0);
    }

    [Fact]
    public void Outer_tools_do_not_repeat_the_job_card_number()
    {
        Assert.DoesNotContain("· card", Source("src/Panel/ShaperPanel.Ring.cs"));
        Assert.DoesNotContain("3 · card", Source("tests/UiLayoutPicturesTests.cs"));
    }

    [Fact]
    public void History_does_not_call_applied_edits_kept_areas()
    {
        // a row says how long ago the change was, and "Undone" once it was taken back
        Assert.Contains("ShaperLocale.Get(\"panel.history.undone\")", Source("src/Panel/ShaperPanel.HistoryCard.cs"));
        Assert.DoesNotContain("Kept", Source("src/Panel/ShaperPanel.HistoryCard.cs"));
        Assert.Equal("Undone", ShaperLocale.Get("panel.history.undone"));
    }

    [Fact]
    public void All_sides_explains_why_moving_the_area_is_unavailable()
    {
        Assert.Contains("ShaperLocale.Get(\"panel.area.all_sides_note\")", Source("src/Panel/ShaperPanel.AreaCard.cs"));
        Assert.Equal("Choose one side to move the area. All sides only grows or shrinks it.", ShaperLocale.Get("panel.area.all_sides_note"));
    }

    [Fact]
    public void Every_ring_variant_is_reachable_even_before_the_animation()
    {
        static (float X, float Y) On(int sector, int group, int tile) =>
            PaletteGeometry.Point(PaletteGeometry.ToolRadius, RingBands.Arc(sector, group, tile).CentreDegrees);
        var layout = new ShaperUiLayout(1920, 1080, ShaperHints.Scale(1920, 1080));
        System.Numerics.Vector2 Px((float X, float Y) p) => new(layout.CentreX + p.X * layout.Unit, layout.CentreY + p.Y * layout.Unit);
        for (int sector = 0; sector < 8; sector++)
        for (int tile = 0; tile < ShaperJobs.Ring[sector].Variants.Count; tile++)
        {
            long now = 1;
            using var panel = new ShaperPanel(new PanelSessionTests.Session()) { Clock = () => now };
            panel.TabDown();
            // Crossing the parent slice first keeps its band active even when it wraps behind other jobs.
            var slice = PaletteGeometry.Point(180, PaletteGeometry.SectorDegrees(sector));
            panel.PalettePointer(slice.X, slice.Y);
            int group = RingBands.GroupOf(sector, tile), shown = RingBands.TileOf(sector, group, tile);
            if (group < 0)
            {
                var target = On(sector, group, shown);
                panel.PalettePointer(target.X, target.Y);
                Assert.Equal(new PaletteHover(sector, shown), panel.Palette.Hover);
                panel.TabUp();
            }
            else
            {
                // A grouped section: released over its group, the group opens in the band; then a click on the tool.
                var g = On(sector, -1, group);
                panel.PalettePointer(g.X, g.Y);
                panel.TabUp();
                Assert.Equal(group, panel.Palette.BandGroup(sector));
                now += 1000;
                panel.RingPointerInput(1920, 1080, Px(slice), false); // where the cursor rests: its own section keeps the group
                panel.RingPointerInput(1920, 1080, Px(On(sector, group, shown)), false);
                Assert.Equal(new PaletteHover(sector, shown), panel.Palette.Hover);
                panel.RingPointerInput(1920, 1080, Px(On(sector, group, shown)), true);
            }
            Assert.Equal(ShaperJobs.Ring[sector].Variants[tile].Id, panel.CurrentVariant?.Id);
        }
    }

    [Fact]
    public void Full_bands_have_fixed_wedges_gaps_and_no_wraparound_overlap()
    {
        for (int sector = 0; sector < 8; sector++)
        {
            var job = ShaperJobs.Ring[sector];
            if (job.RingGroups.Count > 0) continue; // its band shows groups, never every tool at once (RingGroupsTests)
            for (int i = 0; i < job.FanCount; i++)
            {
                var arc = PaletteGeometry.TileArc(sector, i, job.FanCount);
                Assert.Equal(PaletteGeometry.ToolDegrees, arc.SweepDegrees);
                var point = PaletteGeometry.TileCentre(sector, i, job.FanCount);
                Assert.Equal(i, PaletteGeometry.TileAt(point.X, point.Y, sector, job.FanCount));
                for (int j = 0; j < job.FanCount; j++)
                    if (i != j) Assert.False(PaletteGeometry.TileArc(sector, j, job.FanCount).Contains(point.X, point.Y));
                if (i > 0)
                {
                    var previous = PaletteGeometry.TileArc(sector, i - 1, job.FanCount);
                    Assert.True(arc.Start - previous.End >= PaletteGeometry.ToolGapDegrees - .001f);
                    if (job.Fan[i].Group != job.Fan[i - 1].Group)
                        Assert.True(arc.Start - previous.End >= PaletteGeometry.ToolGapDegrees + 4 - .001f);
                }
            }
            if (job.FanCount > 0)
            {
                var first = PaletteGeometry.TileArc(sector, 0, job.FanCount);
                var last = PaletteGeometry.TileArc(sector, job.FanCount - 1, job.FanCount);
                Assert.True(last.End - first.Start <= 360 - PaletteGeometry.ToolGapDegrees);
                Assert.Equal(PaletteGeometry.SectorDegrees(sector), (first.Start + last.End) / 2, 3);
            }
        }
    }

    [Fact]
    public void Compact_chrome_leaves_room_for_page_choice_primary_action_and_reason_at_720p()
    {
        const float scale = 1.5f;
        foreach (var job in ShaperJobs.Ring.Concat(ShaperJobs.Pills))
        {
            var card = PanelChromeLayout.Options(1280, 720, scale, job.Width, ShaperPanel.HeightFor(job.Id), false).Card;
            float content = card.Height - 40 * scale; // conservative native window padding
            Assert.True(PanelChromeLayout.Compact(content, scale));
            float remaining = content - (36 + 34 + 8) * scale; // compact header and World tools menu
            // footer-review: the real footer (CardFooterLayout) with a two-line message, at 100 % and 140 % Text size
            foreach (float ts in new[] { 1f, 1.4f })
            {
                var foot = CardFooterLayout.Build(CardFooterTests.Input(card.Width / scale - 40, scale, ts, "Make path would change nothing here."), new CardFooterTests.Font());
                Assert.True(foot.Lines <= 2);
                var rooms = PanelLayout.BodyAndFooter(remaining, foot.Height, 8 * scale, scale, PanelLayout.CompactBodyFloorUnits);
                Assert.True(foot.FitsIn(rooms.Footer), $"{job.Id} {ts}: the footer gets {rooms.Footer / scale} of {foot.Height / scale} units");
                // the old 150 came from a 72-unit footer guess that was ~50 units short (the footer scrolled); the real footer fits,
                // and the body keeps its floor and room for the page choice, the primary action and the reason
                Assert.True(rooms.Body >= PanelLayout.CompactBodyFloorUnits * scale - .01f, $"{job.Id} {ts}: only {rooms.Body / scale} UI units remain");
                Assert.True(TabCardControls.CompactPages(card.Width - 40 * scale, scale, 4, rooms.Body));
            }
        }
    }

    [Fact]
    public void Tuning_and_area_keep_their_edit_controls_above_long_explanations()
    {
        // ux-library: whose setting, which one and how much, then the button that saves it, then the words about it
        string tuning = Source("src/Tuning/TuningPanel.cs");
        int[] order = [.. new[] { "\"tuning.tier\"", "\"tuning.field\"", "\"tuning.value\"", "\"tuning.preview_value\"", "\"tuning.keys\"" }.Select(part => tuning.IndexOf(part, StringComparison.Ordinal))];
        Assert.DoesNotContain(-1, order);
        Assert.Equal(order.Order(), order);
        Assert.Contains("ShaperLocale.Get(\"panel.area.pages.resize\")", Source("src/Panel/ShaperPanel.AreaCard.cs"));
        Assert.Equal("Resize or move", ShaperLocale.Get("panel.area.pages.resize"));
    }

    [Fact]
    public void Small_card_does_not_spend_its_body_on_full_size_navigation_and_footer()
    {
        // 720p at scale 1.5 leaves only 355 UI units before window padding. The shared chrome must use its compact
        // branch, with a one-line navigation menu and a tool menu, so the tab's page and primary action are visible.
        Assert.Contains("CompactCard", Source("src/Panel/ShaperPanel.Drawing.cs"));
        Assert.Contains("CompactCard", Source("src/Panel/ShaperPanel.Chrome.cs"));
        Assert.Contains("DrawToolMenu", Source("src/Panel/ShaperPanel.Drawing.cs"));
    }
}
