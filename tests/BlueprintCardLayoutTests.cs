using Kiln;
using KilnShaper.Client;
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
    public void The_pictures_and_the_chosen_blueprint_share_the_whole_width_at_every_card_size_and_scale(int w, int h, float scale)
    {
        var area = new ShaperRect(24, 206, w - 48, h - 326);
        var p = new BlueprintCardLayout(area, scale);
        Within(p.Browser, area); Within(p.Detail, area);
        Assert.False(p.Browser.Overlaps(p.Detail));
        // no half stays empty, and no height goes to anything else: what the card says is in the footer
        Assert.Equal(area.Right, p.Detail.Right, 2);
        Assert.Equal(area.Width, p.Browser.Width + p.Detail.Width, 18 * scale + .1f);
        Assert.Equal(area.Height, p.Browser.Height); Assert.Equal(area.Height, p.Detail.Height);
    }
    [Theory, MemberData(nameof(Sizes))]
    public void Every_action_stays_above_the_picture_and_inside_the_detail_pane(int w, int h, float scale)
    {
        var card = Card(w, h - 420, scale);
        foreach (int actions in new[] { 2, 3, 4 })
        {
            var area = card.Detail;
            var detail = new BlueprintDetailLayout(area, scale, actions, fit: true);
            Within(detail.Fit, area); Assert.True(detail.Fit.Height > 0); Assert.False(detail.Fit.Overlaps(detail.Metadata));
            Within(detail.LineUp, area); Assert.True(detail.LineUp.Height > 0);
            Assert.False(detail.Fit.Overlaps(detail.LineUp)); Assert.False(detail.LineUp.Overlaps(detail.Metadata));
            Assert.Equal((31 * detail.Unit, 31 * detail.Unit), (detail.Fit.Height, detail.LineUp.Height)); // Kiln's compact switch, at every Text size
            Within(detail.Name, area); Within(detail.Metadata, area); Within(detail.Picture, area);
            for (int i = 0; i < actions; i++)
            {
                var button = detail.Action(i); Within(button, area);
                Assert.False(button.Overlaps(detail.Name)); Assert.False(button.Overlaps(detail.Metadata));
                Assert.False(button.Overlaps(detail.Fit)); Assert.False(button.Overlaps(detail.LineUp));
                Assert.True(button.Bottom <= detail.Picture.Y);
                if (i > 0) Assert.False(button.Overlaps(detail.Action(i - 1)));
            }
            // "Put it on the marked corner" stands beside "Place it": inside its place, over nothing
            var split = new BlueprintDetailLayout(area, scale, actions, fit: true, mark: true);
            Within(split.OnMark, area); Assert.True(split.OnMark.Height > 0);
            Assert.False(split.OnMark.Overlaps(split.Action(0))); Assert.False(split.OnMark.Overlaps(split.Action(1)));
            Assert.True(split.OnMark.Bottom <= split.Picture.Y);
        }
    }
    [Theory, MemberData(nameof(Sizes))]
    public void All_six_browser_tiles_fit_with_real_gaps_and_without_a_stray_column(int w, int h, float scale)
    {
        var card = Card(w, h - 420, scale);
        var area = card.Browser;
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

    /// <summary>The room in the Blueprints card's body: the card and its body have Kiln's frame and padding, and the body its scroll bar.</summary>
    private static float BodyWidth(float screen, float u) => Math.Min(900 * u, screen - 48 * u) - 52 * u - 16 * u;
    private static BlueprintCardLayout Card(int screen, float left, float u, float ts = 1) =>
        new(new(24, 300, BodyWidth(screen, u), BlueprintCardLayout.HeightFor(left, BodyWidth(screen, u), u, ts)), u);

    [Theory, MemberData(nameof(Sizes))]
    public void The_lists_get_the_height_their_words_and_pictures_need_when_the_rows_above_fill_the_card(int w, int h, float scale)
    {
        _ = h; // the card's body scrolls: no screen is too short
        foreach (float ts in new[] { 1f, 1.4f })
        foreach (float left in new[] { -90f, 1f, 47f, 121f })
        {
            var layout = Card(w, left, scale, ts);
            var tile = new BlueprintGridLayout(layout.Browser, scale, BlueprintBrowser.PageSize).Tile(0);
            Assert.True(tile.Height >= (BlueprintTileLayout.WordUnits(ts) + 48) * scale - .1f, $"text {ts}, {left} left: a tile is {tile.Height} high");
            foreach (int actions in new[] { 3, 4 })
            {
                var detail = new BlueprintDetailLayout(layout.Detail, scale, actions, ts, fit: true);
                Assert.Equal(scale, detail.Unit, 3);
                Assert.True(detail.Picture.Height >= 40 * scale, $"{actions} actions, text {ts}, {left} left: the picture is {detail.Picture.Height} high");
            }
        }
        // Even at intermediate heights where the browser fits without scrolling, 4 actions must not shrink the detail pane.
        foreach (float ts in new[] { 1f, 1.4f })
        foreach (float left in new[] { 200f * scale, 240f * scale, 260f * scale, 300f * scale })
        {
            var detail = new BlueprintDetailLayout(Card(w, left, scale, ts).Detail, scale, 4, ts, fit: true);
            Assert.Equal(scale, detail.Unit, 3);
        }
    }

    /// <summary>1280 x 720 at Text size 140 %, a blueprint that was stopped: the switch for protected objects is above the lists and the
    /// footer has two lines. That leaves about 260 units, and both switches fit them.</summary>
    [Fact]
    public void The_smallest_card_with_the_largest_letters_does_not_scroll()
    {
        const float u = 2 / 3f;
        Assert.Equal(260 * u, BlueprintCardLayout.HeightFor(260 * u, BodyWidth(1280, u), u, 1.4f));
    }

    [Fact]
    public void The_lists_take_exactly_what_is_left_where_their_words_fit_it()
    {
        float Height(float left) => BlueprintCardLayout.HeightFor(left, 740, 1, 1);
        Assert.Equal(520, Height(520));
        float scrolls = Height(1), fits = scrolls;
        while (Height(fits - 1) == fits - 1) fits--;
        Assert.InRange(fits, 200, scrolls - 1);           // words alone need less than words with pictures
        Assert.Equal(scrolls, Height(fits - 2));
    }

    /// <summary>The card's own words are whole in both languages at 100 % and 140 %, on the smallest and the biggest screens:
    /// what a tile says, the name, the buttons (also greyed out) and what is known about a blueprint.</summary>
    [Fact]
    public void No_word_of_Shaper_s_own_is_cut_on_a_tile_or_in_the_detail_pane()
    {
        foreach (string lang in new[] { "en-us", "ko-kr" })
        {
            using var locale = ShaperLocale.Scope(JsonLocale.FromFolder(Path.Combine(TuningTests.FindRoot(), "locales"), lang));
            foreach (var (w, h, u) in new[] { (1280f, 720f, 1f), (1280f, 720f, 1.5f), (1920f, 1080f, 1f), (2560f, 1440f, 1.333f), (3840f, 2160f, 2f) })
            foreach (float ts in new[] { 1f, 1.4f })
            {
                BlueprintFitter fit = (t, _, size, smallest, width, height, most) => BlueprintText.Fit(t, size, smallest, width, height, most, u, (x, s) => RingTextFont.Measure(x, s * u));
                string where = $"{lang} {w}x{h} @{u} text {ts}";
                var layout = Card((int)w, -90 * u, u, ts); // the rows above the lists fill the card's body by themselves
                var browser = layout.Browser; var detail = layout.Detail;
                foreach (var source in Enum.GetValues<BlueprintSource>())
                {
                    var blueprint = new BlueprintCard("k", source, "Old mill", "", ShaperLocale.Get("panel.blueprints.size", 128, 64, 128), "", [], 0);
                    string badge = blueprint.Badge.ToUpperInvariant();
                    var tile = BlueprintTileLayout.Of(new BlueprintGridLayout(browser, u, 6).Tile(0), u, ts, blueprint.Name, badge, "", blueprint.Size, fit);
                    Whole(tile.Name, blueprint.Name, where); Whole(tile.Source, badge, where); Whole(tile.Size, blueprint.Size, where);
                    Assert.True(tile.Picture.Height >= 0 && tile.NameTop >= tile.Picture.Bottom, where);

                    string from = BlueprintBrowser.AttributionText(blueprint) + " · " + ShaperLocale.Get("panel.blueprints.local_remote_changed");
                    string holds = string.Join(" · ", blueprint.Size, ShaperLocale.Get("panel.blueprints.terrain_unknown"), ShaperLocale.Get("panel.blueprints.props_unknown"),
                        BlueprintBrowser.TagText("decoration"), BlueprintBrowser.TagText("village"));
                    var actions = Enum.GetValues<BlueprintAction>();
                    foreach (int count in new[] { 2, 3, 5 })
                    {
                        var text = new BlueprintDetailText(detail, u, ts, count, blueprint.Name, from, holds, fit, ground: count == 3);
                        Whole(text.Name, blueprint.Name, where);
                        // "Place it" is narrower where "Put it on the marked corner" stands beside it, and still says its words whole
                        var split = new BlueprintDetailText(detail, u, ts, count, blueprint.Name, from, holds, fit, ground: count == 3, mark: true);
                        string place = BlueprintBrowser.Label(BlueprintAction.Place);
                        Assert.False(split.Action(0, place, place).Cut, $"{where}: {place} beside the small button");
                        var held = split.Action(0, place, ShaperLocale.Get("panel.blueprints.unavailable", place));
                        Assert.False(held.Cut, $"{where}: {place} beside the small button (greyed out)");
                        for (int i = 0; i < count; i++)
                            foreach (var action in actions)
                            {
                                string plain = BlueprintBrowser.Label(action);
                                Assert.False(text.Action(i, plain, plain).Cut, $"{where}: {plain}");
                                var greyed = text.Action(i, plain, ShaperLocale.Get("panel.blueprints.unavailable", plain));
                                Assert.False(greyed.Cut, $"{where}: {plain} (greyed out)");
                                Assert.True(greyed.Lines.Count * greyed.Size * BlueprintText.LineEm * u <= text.Layout.Action(i).Height, where);
                            }
                        // where the picture can spare the room, what is known about the blueprint is whole too, and never over the picture
                        if (text.Layout.Picture.Height < 48 * text.Layout.Grow * text.Layout.Unit + text.Layout.MetadataStep) continue;
                        Whole(text.From!, from, where); Whole(text.Holds!, holds, where);
                        Assert.True(text.HoldsTop + text.Holds!.Lines.Count * text.Layout.MetadataStep <= text.Layout.Picture.Y + .5f, where);
                    }
                }
            }
        }
    }

    [Fact]
    public void A_long_name_takes_more_lines_then_smaller_letters_and_only_then_is_cut()
    {
        BlueprintText Fit(string t, float width, float height, int most) => BlueprintText.Fit(t, 15, 12, width, height, most, 1, RingTextFont.Measure);
        var one = Fit("Old mill", 200, 18, 1);
        Assert.Equal(["Old mill"], one.Lines); Assert.Equal(15, one.Size); Assert.False(one.Cut);
        var two = Fit("The old mill by the long river", 120, 36, 3);
        Assert.Equal(2, two.Lines.Count); Assert.Equal(15, two.Size);
        Assert.Equal("The old mill by the long river", string.Join(" ", two.Lines));
        var smaller = Fit("Old mill by the sea", 118, 18, 1);
        Assert.False(smaller.Cut); Assert.InRange(smaller.Size, 12, 14.99f);
        var cut = Fit(string.Concat(Enumerable.Repeat("windmill", 40)), 120, 36, 2);
        Assert.True(cut.Cut); Assert.Equal(2, cut.Lines.Count); Assert.EndsWith("…", cut.Lines[1]);
        Assert.All(cut.Lines, l => Assert.True(RingTextFont.Width(l, cut.Size) <= 120));
    }

    /// <summary>The card's texts are kept by their box: the box of a tile's words is the same wherever the card is scrolled to.</summary>
    [Fact]
    public void Scrolling_the_card_does_not_ask_for_its_words_in_a_new_box()
    {
        foreach (float u in new[] { 1, 2 / 3f, 1.1f, 1.5f })
        {
            var kept = new HashSet<(string, float, float, float)>(); var raw = new HashSet<(string, float, float, float)>();
            for (int y = -400; y < 400; y += 7)
                BlueprintTileLayout.Of(new(31, y + 12.3f * u, 164 * u, 121.7f * u), u, 1.2f, "The old watermill", "On this PC", "Mina", "12 × 8 × 20 cells", (t, style, size, small, width, height, most) =>
                {
                    kept.Add((t, size, BlueprintTexts.Steady(width), BlueprintTexts.Steady(height))); raw.Add((t, size, width, height));
                    return BlueprintText.Fit(t, size, small, width, height, most, u, RingTextFont.Measure);
                });
            Assert.True(raw.Count > kept.Count, $"{u}: the boxes never differed");
            Assert.Equal(kept.Select(b => (b.Item1, b.Item2)).Distinct().Count(), kept.Count); // one box a text
        }
    }

    private static void Whole(BlueprintText shown, string text, string where)
    {
        Assert.False(shown.Cut, $"{where}: \"{text}\" is cut: {string.Join(" | ", shown.Lines)}");
        Assert.Equal(text.Replace(" ", ""), string.Concat(shown.Lines).Replace(" ", ""));
    }
}
