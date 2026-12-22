using KilnShaper.Client;
using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>ux-cards: a tool card's tiles. Five in a row across the card, up to six tools without a More tile, the tool in use
/// always among them, and every name whole at every Text size in both languages.</summary>
public sealed class CardTileLayoutTests
{
    private const float Width = CardFooterTests.NarrowCardUnits - 2 * CardFooterLayout.PadUnits;

    /// <summary>Every group of tools a card shows as tiles.</summary>
    private static IEnumerable<(ShaperJob Job, IReadOnlyList<JobVariant> Tools)> Groups() =>
        from j in ShaperJobs.Ring.Concat(ShaperJobs.Pills)
        where j.Id is "fill" or "shapes" or "ground" or "copy" or "area"
        from g in j.Variants.Select(v => v.Group).Distinct()
        select (j, (IReadOnlyList<JobVariant>)j.Group(g));

    private static CardTileLayout Lay(ShaperJob j, IReadOnlyList<JobVariant> tools, JobVariant? current = null, bool expanded = false, float ts = 1, float scale = 1, string more = "More", string fewer = "Fewer") =>
        CardTileLayout.Build(j.Id, tools, current, expanded, Width * scale, scale, ts, more, fewer, (text, size) => RingTextFont.Measure(text, size * scale));

    [Fact]
    public void Up_to_six_tools_all_show_and_more_show_four_and_a_More_tile()
    {
        bool folded = false, whole = false;
        foreach (var (j, tools) in Groups())
        {
            var l = Lay(j, tools, tools[0]);
            Assert.Single(l.Tiles.Select(t => t.Y).Distinct());                              // one row
            if (tools.Count <= CardTileLayout.Whole)
            {
                whole = true;
                Assert.Equal(tools, l.Tiles.Select(t => t.Tool!));
                continue;
            }
            folded = true;
            Assert.Equal([.. tools.Take(4), null], l.Tiles.Select(t => t.Tool));
            Assert.Equal("More", l.Tiles[^1].First);
            var all = Lay(j, tools, tools[0], expanded: true);
            Assert.Equal([.. tools, null], all.Tiles.Select(t => t.Tool));
            Assert.Equal("Fewer", all.Tiles[^1].First);
            Assert.True(all.Height > l.Height);
        }
        Assert.True(folded && whole);
    }

    [Fact]
    public void The_tool_in_use_always_shows_and_the_tiles_never_change_their_ids()
    {
        foreach (var (j, tools) in Groups())
            foreach (var v in tools)
            {
                var l = Lay(j, tools, v);
                Assert.Contains(l.Tiles, t => t.Tool == v);
                Assert.Equal(l.Tiles.Length, l.Tiles.Select(t => t.Id).Distinct().Count());
                Assert.All(l.Tiles, t => Assert.Equal("##tile." + (t.Tool?.Id ?? j.Id + ".more"), t.Id));
                // the first three stay where they are
                Assert.Equal(tools.Take(3), l.Tiles.Take(3).Select(t => t.Tool!));
            }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ko")]
    public void Every_name_is_whole_on_one_or_two_lines_at_every_Text_size(string lang)
    {
        foreach (float scale in new[] { 2 / 3f, 1f, 1.5f })
            foreach (float ts in new[] { .8f, 1f, 1.2f, 1.4f })
                foreach (var (j, tools) in Groups())
                    foreach (bool expanded in new[] { false, true })
                    {
                        // the same tools under the language's own names
                        var named = tools.Select(v => v with { Text = v.Text ?? ShaperLocale.In(lang, v.LabelKey) }).ToList();
                        var l = Lay(j, named, named[0], expanded, ts, scale, ShaperLocale.In(lang, "panel.card.more"), ShaperLocale.In(lang, "panel.card.fewer"));
                        string what = $"{lang} {ts} {j.Id} {tools[0].Group}: {l.InRow} in a row at {l.NameSize}";
                        Assert.True(l.NameSize >= Math.Min(CardTileLayout.NameUnits, CardTileLayout.NameUnits * ts) - .01f, what);
                        Assert.True(l.InRow >= 4, what);                     // never so wide that the row falls apart
                        float step = l.TileWidth + CardTileLayout.Gap * scale;
                        foreach (var t in l.Tiles)
                        {
                            string name = t.Tool?.Text ?? ShaperLocale.In(lang, expanded ? "panel.card.fewer" : "panel.card.more");
                            Assert.Equal(name, t.Second is null ? t.First : t.First + " " + t.Second);
                            foreach (string line in new[] { t.First, t.Second ?? "" })
                                Assert.True(RingTextFont.Width(line, l.NameSize * scale) <= step, $"{what}: '{line}' runs into its neighbour");
                            Assert.InRange(t.X, 0, Width * scale - l.TileWidth + .1f);
                            Assert.True(t.Y + (CardTileLayout.TileHeight + CardTileLayout.NameGap) * scale + l.NameLine * (t.Second is null ? 1 : 2) <= l.Height + .1f, what);
                        }
                    }
    }

    [Fact]
    public void Tiles_fill_the_card_s_width()
    {
        var fill = ShaperJobs.ById("fill")!;
        var l = Lay(fill, fill.Group(""), fill.Variants[0]);
        Assert.Equal(CardTileLayout.Columns, l.InRow);
        Assert.Equal(Width, l.Tiles.Max(t => t.X) + l.TileWidth, 1);
    }

    [Fact]
    public void The_World_tools_row_stands_only_on_their_own_cards_and_Settings()
    {
        // it took 48 units of every tool's card; the menu beside the ring has the same five
        Assert.Equal(["chests", "zones", "tuning", "settings"], ShaperJobs.Ring.Concat(ShaperJobs.Pills).Where(ShaperPanel.ShowsWorldTools).Select(j => j.Id));
    }
}
