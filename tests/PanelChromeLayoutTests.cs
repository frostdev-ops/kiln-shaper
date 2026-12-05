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
}
