using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

public sealed class BlueprintCardLayoutTests
{
    public static IEnumerable<object[]> Sizes()
    {
        foreach (var (w, h) in new[] { (1011, 705), (1280, 720), (1920, 1080), (3440, 1440) })
            foreach (float scale in new[] { .75f, 1f, 1.25f, 1.5f }) yield return [w, h, scale];
    }
    private static void Within(ShaperRect child, ShaperRect parent)
    {
        Assert.True(child.Width >= 0 && child.Height >= 0);
        Assert.True(child.X >= parent.X - .01f && child.Y >= parent.Y - .01f && child.Right <= parent.Right + .01f && child.Bottom <= parent.Bottom + .01f,
            $"{child} escapes {parent}");
    }
    [Theory, MemberData(nameof(Sizes))]
    public void Browser_detail_and_status_have_their_own_space_at_every_card_size_and_scale(int w, int h, float scale)
    {
        var area = new ShaperRect(24, 206, w - 48, h - 326);
        var p = new BlueprintCardLayout(area, scale);
        Within(p.Browser, area); Within(p.Detail, area); Within(p.Status, area);
        Assert.False(p.Browser.Overlaps(p.Detail));
        Assert.False(p.Browser.Overlaps(p.Status)); Assert.False(p.Detail.Overlaps(p.Status));
    }
    [Theory, MemberData(nameof(Sizes))]
    public void Every_action_stays_above_the_picture_and_inside_the_detail_pane(int w, int h, float scale)
    {
        var card = new BlueprintCardLayout(new(24, 300, w - 48, h - 420), scale);
        foreach (int actions in new[] { 2, 3 })
        {
            // Real ImGui children have padding; use their smaller content area, not the outer region's size.
            var area = new ShaperRect(card.Detail.X + 8, card.Detail.Y + 8, card.Detail.Width - 16, card.Detail.Height - 16);
            var detail = new BlueprintDetailLayout(area, scale, actions);
            Within(detail.Name, area); Within(detail.Metadata, area); Within(detail.Picture, area);
            for (int i = 0; i < actions; i++)
            {
                var button = detail.Action(i); Within(button, area);
                Assert.False(button.Overlaps(detail.Name)); Assert.False(button.Overlaps(detail.Metadata));
                Assert.True(button.Bottom <= detail.Picture.Y);
                if (i > 0) Assert.False(button.Overlaps(detail.Action(i - 1)));
            }
        }
    }
    [Theory, MemberData(nameof(Sizes))]
    public void All_six_browser_tiles_fit_with_real_gaps_and_without_a_stray_column(int w, int h, float scale)
    {
        var card = new BlueprintCardLayout(new(24, 300, w - 48, h - 420), scale);
        var area = new ShaperRect(card.Browser.X + 8, card.Browser.Y + 8, card.Browser.Width - 16, card.Browser.Height - 16);
        for (int count = 1; count <= 6; count++)
        {
            var grid = new BlueprintGridLayout(area, scale, count);
            for (int i = 0; i < count; i++)
            {
                Within(grid.Tile(i), area);
                for (int j = 0; j < i; j++) Assert.False(grid.Tile(i).Overlaps(grid.Tile(j)));
            }
        }
    }
    [Theory, MemberData(nameof(Sizes))]
    public void Real_pictures_and_glyphs_never_get_stretched_or_upscaled(int w, int h, float scale)
    {
        var area = new ShaperRect(0, 0, w * .38f, h * .25f);
        var glyph = BlueprintCardLayout.FitPicture(area, 64, 64, scale);
        Within(glyph, area); Assert.True(glyph.Width <= 64 && glyph.Height <= 64);
        var picture = BlueprintCardLayout.FitPicture(area, 256, 128, scale);
        Within(picture, area); Assert.Equal(2, picture.Width / picture.Height, 3);
    }
}
