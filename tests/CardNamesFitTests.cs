using KilnShaper.Client;
using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>audit-ring: the card's title and the name under a material slot are shown whole at every Text size, in English and
/// Korean. At 140 % "Smooth area", "Round room" (now "Solid round") and "Swap material" ended in "…" beside the long key line, and a long
/// material name was cut to the slot's width although the rest of the row was free.</summary>
public sealed class CardNamesFitTests
{
    // ShaperPanel.DrawHeader's numbers in UI units: the narrowest card's content, the tool button and its gap.
    private const float Content = 488 - 64, Tool = 48 + 14;

    [Theory]
    [InlineData("en")]
    [InlineData("ko")]
    public void Every_tool_s_name_fits_the_card_s_header(string lang)
    {
        using var words = ShaperLocale.Scope(JsonLocale.FromFolder(Path.Combine(TuningTests.FindRoot(), "locales"), lang));
        bool shortened = false;
        foreach (float ts in new[] { 1f, 1.2f, 1.4f })
        {
            float Key(string key) => RingTextFont.Width(ShaperLocale.Get(key, "G"), 14 * ts) + 16;
            float longKey = Math.Max(170, Key("panel.card.world")), room = Content - Tool;
            foreach (var job in ShaperJobs.Ring.Where(j => ShaperPanel.DrawsItself(j.Id)))
                foreach (string name in job.Variants.Select(v => v.Label).Append(job.Title))
                {
                    float title = RingTextFont.Width(name, 22 * ts);
                    bool shortKey = PanelLayout.ShortKeyLine(room, title, longKey);
                    shortened |= shortKey;
                    float left = room - (shortKey ? Key("panel.card.world_short") : longKey);
                    Assert.True(title <= left, $"{lang} {ts}: '{name}' is {title} wide, the header has {left}");
                }
        }
        Assert.True(shortened); // the long key line alone would cut some of them
    }

    [Fact]
    public void A_material_s_name_stays_under_its_slot_and_moves_over_when_it_is_wider()
    {
        // a slot 64 wide at the left edge of a row 424 wide
        Assert.Equal(12, PanelLayout.Under(32, 40, 0, 424));              // centred
        Assert.Equal(0, PanelLayout.Under(32, 150, 0, 424));              // a long name starts at the row's edge, not outside it
        Assert.Equal(0, PanelLayout.Under(32, 500, 0, 424));
        Assert.Equal(324, PanelLayout.Under(392, 100, 0, 424));           // at the right edge it moves left
        // the longest names the game has fit the row at 140 %
        foreach (string name in new[] { "Refined Fell Thicket Wood Block", "Chiseled Flintstone Half-Timbered Block" })
            Assert.True(RingTextFont.Width(name, 14 * 1.4f) <= Content, name);
    }

    [Fact]
    public void Words_wider_than_their_tile_get_smaller_until_they_fit()
    {
        Assert.Equal(13, PanelLayout.SizeInside(60, 60, 13));
        Assert.Equal(13, PanelLayout.SizeInside(0, 60, 13));
        Assert.Equal(9.75f, PanelLayout.SizeInside(80, 60, 13), 3);
        Assert.Equal(0, PanelLayout.SizeInside(80, -2, 13));
    }
}
