using KilnShaper.Client;
using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>The Wedge review (1.7.0): nothing the Wedge brings is cut with "…" at a bigger Text size (HTR), in the card or in
/// the Solids band, and the strip's line for an aimed Wedge is not made again every frame.</summary>
public sealed class WedgeReviewTests : IDisposable
{
    public WedgeReviewTests() => ShaperTextScale.Use(null);
    public void Dispose() => ShaperTextScale.Use(null);

    private const int Shapes = 1, Solids = 0;
    private static (float, float) M(string text, float size) => RingTextFont.Measure(text, size);

    private static IDisposable? Language(string language) => language == "en-us" ? null
        : ShaperLocale.Scope(JsonLocale.FromFolder(Path.Combine(TuningTests.FindRoot(), "locales"), language));

    // The card's picture tiles (ShaperPanel.DrawVariantTiles: 74 units, 8 apart) and the Wedge's sides (DrawWedgeOptions: 52
    // units): each name sits centred under its tile in a step of PanelLayout.TilePitch and is drawn at 14 units times the
    // Text size. A card's row is about 440 units; 400 leaves room for its padding.
    private const float CardRow = 400, Gap = 8, NameUnits = 14;

    private static void NamesFitUnderTiles(string what, float side, IReadOnlyList<string> names, float textScale, List<string> cut)
    {
        float size = NameUnits * textScale;
        float widest = names.Max(n => RingTextFont.Width(n, size));
        float pitch = PanelLayout.TilePitch(side, Gap, widest, CardRow);
        Assert.True(pitch >= side + Gap, $"{what}: tiles overlap");
        foreach (var name in names)
        {
            // Fitted to the step (no "…"), and a gap left to the next name.
            if (RingTextFont.Width(name, size) > pitch - Gap)
                cut.Add($"{textScale:P0} {what}: \"{name}\" ({RingTextFont.Width(name, size):0.#} units) under a {pitch - Gap:0.#}-unit step");
        }
    }

    [Theory]
    [InlineData("en-us")]
    [InlineData("ko-kr")]
    public void No_card_tile_name_or_Wedge_side_is_cut_at_any_Text_size(string language)
    {
        using var locale = Language(language);
        var cut = new List<string>();
        string[] sides =
        [
            ShaperLocale.Get("panel.shapes.wedge_face_me"), ShaperLocale.Get("panel.shapes.wedge_north"), ShaperLocale.Get("panel.shapes.wedge_east"),
            ShaperLocale.Get("panel.shapes.wedge_south"), ShaperLocale.Get("panel.shapes.wedge_west"),
        ];
        foreach (float ts in new[] { .8f, 1f, 1.2f, 1.4f })
        {
            NamesFitUnderTiles("the Wedge's sides", 52, sides, ts, cut);
            foreach (var job in ShaperJobs.Ring.Where(j => j.Variants.Count > 0))
            {
                // A card shows one variant group's tiles, and More or Fewer after them.
                foreach (var group in job.Variants.GroupBy(v => v.Group))
                    NamesFitUnderTiles($"{job.Id} card", 74,
                        [.. group.Select(v => v.Label), ShaperLocale.Get("panel.card.more"), ShaperLocale.Get("panel.card.fewer")], ts, cut);
            }
        }
        Assert.True(cut.Count == 0, string.Join("\n", cut));
    }

    [Fact]
    public void A_tile_step_never_goes_below_the_tile_or_past_the_row()
    {
        Assert.Equal(82, PanelLayout.TilePitch(74, 8, 20, 400));          // short names: the tile decides
        Assert.Equal(108, PanelLayout.TilePitch(74, 8, 100, 400));        // a long one: the name and a gap
        Assert.Equal(308, PanelLayout.TilePitch(74, 8, 1000, 300));       // wider than the row: the row (one per line)
        Assert.Equal(82, PanelLayout.TilePitch(74, 8, 1000, 10));         // a sliver of a row: still a whole tile
    }

    [Theory]
    [InlineData("en-us")]
    [InlineData("ko-kr")]
    public void The_Solids_band_shows_every_name_whole_with_the_Wedge_at_any_Text_size(string language)
    {
        using var locale = Language(language);
        using var panel = new ShaperPanel(new PanelSessionTests.Session()) { Clock = () => 1000, EscapeToast = _ => { } };
        int count = RingBands.Count(Shapes, Solids);
        Assert.Equal(10, count); // Back and 9 tools
        var cut = new List<string>();
        foreach (int percent in new[] { 80, 100, 120, 140 })
        {
            ShaperTextScale.Use(() => percent);
            for (int i = 0; i < count; i++)
            {
                var tile = panel.RingTextNow(Shapes, Solids, i, M).Tile;
                string shown = string.Concat(tile.NameLines.Select(l => l.Text));
                if (tile.Shortened || shown.Contains(RingWords.Ellipsis))
                    cut.Add($"{percent}% tile {i}: \"{ShaperPanel.BandWords(Shapes, Solids, i).Name}\" shown as \"{string.Join(" / ", tile.NameLines.Select(l => l.Text))}\"");
            }
        }
        Assert.True(cut.Count == 0, string.Join("\n", cut));
    }

    [Fact]
    public void An_aimed_Wedge_s_strip_line_is_the_same_words_every_frame()
    {
        var session = new PanelSessionTests.Session();
        using var p = new ShaperPanel(session) { WedgeLook = () => Selections.ShaperFace.South, EscapeToast = _ => { } };
        Assert.True(p.Choose("shapes", "shapes.wedge"));
        p.Hold();
        var first = p.StripText();
        Assert.Contains("Slope", first.Settings);
        Assert.DoesNotContain("Wedge ·", first.Settings); // the tool's name is the title, not repeated in the line
        // Drawn every frame: the line is kept, not cut out of the summary again.
        Assert.Same(first.Settings, p.StripText().Settings);
        Assert.Same(first.Settings, p.StripText().Settings);
    }
}
