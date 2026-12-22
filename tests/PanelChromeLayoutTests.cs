using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

public sealed class PanelChromeLayoutTests
{
    public static IEnumerable<object[]> Viewports()
    {
        foreach (var (w, h) in new[] { (1280, 720), (1920, 1080), (3440, 1440) })
        foreach (float scale in new[] { .75f, 1f, 1.25f, 1.5f })
            yield return [w, h, scale];
    }

    [Theory, MemberData(nameof(Viewports))]
    public void Reading_surfaces_fit_and_never_overlap_other_surfaces(int width, int height, float scale)
    {
        foreach (int cardWidth in new[] { 488, 640, 900, 940 })
        foreach (bool flyout in new[] { false, true })
        {
            var b = PanelChromeLayout.Options(width, height, scale, cardWidth, 576, flyout);
            Inside(b.Card);
            if (flyout) { Inside(b.Flyout); Assert.False(b.Card.Overlaps(b.Flyout)); }
            // Do not size the window with the ring's fit scale while its fonts/widgets keep ui.Scale.
            if (!flyout) Assert.True(b.Card.Width >= Math.Min(cardWidth * scale, width - 48) - 1);
        }
        void Inside(ShaperRect b)
        {
            Assert.True(b.X >= 0 && b.Right <= width && b.Y >= 72 && b.Bottom <= height - 48, $"{width}x{height}@{scale}: {b}");
            Assert.True(b.Width > 200 && b.Height >= 240);
        }
    }

    [Theory, MemberData(nameof(Viewports))]
    public void A_card_opens_across_from_the_side_panel_with_the_picker_beside_it(int width, int height, float scale)
    {
        foreach (int cardWidth in new[] { 488, 640, 900, 940 })
        {
            var left = PanelChromeLayout.Options(width, height, scale, cardWidth, 576, true, SideDock.Right);
            var right = PanelChromeLayout.Options(width, height, scale, cardWidth, 576, true, SideDock.Left);
            // the other side's mirror image, moved in where there is room beside Kiln's status box
            float moved = width - right.Card.Right - left.Card.X, box = PanelChromeLayout.StatusBox * new ShaperUiLayout(width, height, scale).HudUnit;
            Assert.True(moved is > -.01f and < .01f || Math.Abs(width - right.Card.Right - box) < .01f, $"{width}x{height}@{scale}, {cardWidth}: moved {moved}");
            Assert.Equal(left.Flyout.X + moved, width - right.Flyout.Right, 2);
            Assert.True(right.Flyout.X >= PanelChromeLayout.Gap - .01f);
            Assert.Equal(left.Card.Y, left.Flyout.Y);                              // tops lined up, the picker on the inner side
            Assert.True(left.Flyout.X > left.Card.Right && right.Flyout.Right < right.Card.X);
        }
        // a tool's card on a screen with room beside the crosshair leaves the crosshair clear
        var card = PanelChromeLayout.Options(width, height, scale, 488, 576, false).Card;
        if (488 * scale + 48 <= width / 2f) Assert.True(card.Right <= width / 2f - 24, $"{width}x{height}@{scale}: {card}");
        // and keeps its top whatever its height is
        Assert.Equal(card.Y, PanelChromeLayout.Options(width, height, scale, 488, 200, false).Card.Y);
    }

    /// <summary>Side panel on the left, card on the right: Kiln's status box is there too (its last 456 HUD units from the top, 12 to
    /// 272 from the edge). The card stands beside it wherever that still leaves the crosshair clear.</summary>
    [Theory]
    [InlineData(1920, 1080, 1f, true)]
    [InlineData(2560, 1440, 1.33f, true)]
    [InlineData(3440, 1440, 1.33f, true)]
    [InlineData(3840, 2160, 2f, true)]
    [InlineData(1280, 720, .667f, true)]
    [InlineData(1920, 1080, 1.5f, false)] // the biggest interface size: beside the box it would lie over the crosshair
    public void A_card_on_the_right_stays_clear_of_the_status_box_where_the_crosshair_leaves_room(int width, int height, float scale, bool room)
    {
        var card = PanelChromeLayout.Options(width, height, scale, 488, 576, false, SideDock.Left).Card;
        float hu = new ShaperUiLayout(width, height, scale).HudUnit;
        Assert.True(card.X >= width / 2f + PanelChromeLayout.Gap - .01f, $"the crosshair: {card}");
        Assert.True(card.Y < ShaperPanel.TopRightHudBottom * hu);                    // beside each other, not one under the other
        Assert.Equal(room, card.Right <= width - 272 * hu);
        // the mirrored case has nothing to stay clear of
        Assert.Equal(Math.Min(PanelChromeLayout.SideMargin * scale, width / 2f - PanelChromeLayout.Gap - 488 * scale),
            PanelChromeLayout.Options(width, height, scale, 488, 576, false).Card.X, 1);
    }

    [Fact]
    public void At_1080p_a_tool_card_may_use_about_750_units_between_the_badge_and_the_key_hints()
    {
        var (top, bottom) = PanelChromeLayout.FreeHeight(1920, 1080, 1, 488);
        Assert.InRange(bottom - top, 740, 770);
        foreach (float text in new[] { 1f, 1.4f })
            Assert.True(bottom <= new ShaperUiLayout(1920, 1080, 1, text).Hint.Y);
        Assert.True(PanelChromeLayout.FreeHeight(1920, 1080, 1, 900).Top >= new ShaperUiLayout(1920, 1080, 1, 1.4f).BadgeZone.Bottom);
    }

    [Theory]
    [InlineData(260, 150, 1.5f)]
    [InlineData(120, 200, 1.5f)]
    [InlineData(500, 100, .75f)]
    public void A_wrapped_footer_cannot_push_the_body_or_actions_off_screen(float available, float requested, float scale)
    {
        float gap = 8 * scale;
        var b = PanelLayout.BodyAndFooter(available, requested, gap, scale);
        Assert.True(b.Body > 0 && b.Footer > 0);
        Assert.True(b.Body + b.Footer + gap <= available + .01f);
    }

    [Theory, MemberData(nameof(Viewports))]
    public void Navigation_is_in_its_own_card_left_of_the_ring_not_under_it(int width, int height, float scale)
    {
        var ring = new ShaperUiLayout(width, height, Math.Min(width / 1920f, height / 1080f));
        var nav = PanelChromeLayout.Navigation(width, height, scale);
        Assert.True(nav.Right <= ring.Ring.X - 12, $"navigation {nav}, ring {ring.Ring}");
        Assert.True(nav.X >= 0 && nav.Y >= 120 * height / 1080f && nav.Bottom <= height - 160 * height / 1080f);
        Assert.True(nav.Height >= 240 && nav.Width >= 190);
    }

    [Theory, MemberData(nameof(Viewports))]
    public void The_world_tools_box_is_as_tall_as_its_entries_and_stays_in_the_room_kept_for_it(int width, int height, float scale)
    {
        // Kiln draws the buttons at the game look's scale: less than the display's on a small screen, more on a big one
        foreach (float unit in new[] { height / 1080f, scale, Math.Max(scale, height / 1080f) })
        foreach (float text in new[] { 1f, 1.4f })
        {
            var room = PanelChromeLayout.Navigation(width, height, Math.Max(scale, unit));
            float row = CardRowRules.RowHeight(text) * unit, gap = CardRowRules.RowGapUnits * unit, last = 0;
            for (int entries = 1; entries <= ShaperJobs.Pills.Count; entries++)
            {
                var (box, buttons) = PanelChromeLayout.WorldTools(width, height, scale, unit, text, entries);
                Assert.InRange(buttons.Height, entries * (row + gap), entries * (row + gap) + 2.01f); // no scrolling
                float under = box.Bottom - (buttons.Y + entries * row + (entries - 1) * gap), over = buttons.Y - box.Y;
                Assert.InRange(under, PanelChromeLayout.WorldToolsPad * unit - .1f, PanelChromeLayout.WorldToolsPad * unit + 2.1f); // no empty space
                Assert.True(over >= PanelChromeLayout.WorldToolsPad * unit && box.Height > last && box.X == room.X && box.Width == room.Width);
                Assert.True(box.Y >= room.Y && box.Bottom <= room.Bottom);
                last = box.Height;
            }
        }
    }
}
