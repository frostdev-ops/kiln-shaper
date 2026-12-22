using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.PlanView;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>ring-text (1.6.1, asked by HadToRegister): the tool ring's text and the rest of Shaper's own text follow Kiln's
/// Text size, and at every Text size, resolution and UI Size nothing overlaps, leaves its slice or leaves the screen.</summary>
public sealed class RingTextScaleTests
{
    internal static readonly float[] TextSizes = [.8f, 1f, 1.4f];
    /// <summary>16:9 from 720p up, 21:9 and 32:9 ultrawide, 4:3 and 16:10.</summary>
    internal static readonly (int W, int H)[] Screens =
        [(1280, 720), (1920, 1080), (2560, 1440), (3440, 1440), (5120, 1440), (3840, 1080), (1024, 768), (1600, 1200), (1920, 1200), (2560, 1600)];
    /// <summary>Kiln's Size setting: 75 %, 100 % and 150 % (Settings &gt; Kiln).</summary>
    internal static readonly float[] UiSizes = [.75f, 1f, 1.5f];

    private static (float, float) M(string text, float size) => RingTextFont.Measure(text, size);

    /// <summary>Every set of words the centre can show: idle, each slice, each tool (what it does and needs) and each locked
    /// one's reasons.</summary>
    internal static IEnumerable<(string Caption, string Title, string Description, string Key, bool Locked)> CentreWords()
    {
        yield return ("KILN SHAPER", ShaperLocale.Get("panel.pick_tool"), ShaperLocale.Get("panel.ring.how", "Tab"), "", false);
        foreach (var j in ShaperJobs.Ring)
        {
            string key = j.Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string kind = j.KindLine.ToUpperInvariant();
            yield return (kind, j.RingTitle, j.Id == "area" ? ShaperLocale.Get("panel.ring.mark_area") : j.Description, key, false);
            yield return (kind, j.RingTitle, ShaperLocale.Get("panel.why.group_cant_use", j.Title.ToLowerInvariant()), "", true);
            yield return (kind, j.RingTitle, ShaperLocale.Get("panel.why.not_available"), "", true);
            if (j.RingGroups.Count == 0)
                foreach (var v in j.Fan)
                {
                    string over = ShaperPanel.AreaTileShape(v) is null ? "" : ShaperLocale.Get("panel.ring.area_shape").ToUpperInvariant();
                    yield return (over, v.Label, ShaperPanel.Does(v), key, false);
                    yield return (over, v.Label, ShaperLocale.Get("panel.why.group_cant_use", v.Label.ToLowerInvariant()), "", true);
                }
            // 1.7.0's groups: a group (pointed at, or open), its Back, and each of its tools by its full name.
            string section = j.RingTitle.ToUpperInvariant();
            if (j.RingGroups.Count > 0) yield return (section, ShaperLocale.Get("panel.ring.back"), j.Description, key, false);
            foreach (var g in j.RingGroups)
            {
                string summary = g.Summary ?? j.Description;
                yield return ("", g.Name, summary, key, false);
                yield return ("", g.Name, ShaperLocale.Get("panel.why.group_cant_use", g.Name.ToLowerInvariant()), "", true);
                foreach (var id in g.Tools)
                {
                    var v = j.Fan.First(x => x.Id == id);
                    yield return ("", v.Label, ShaperPanel.Does(v), key, false);
                    yield return ("", v.Label, ShaperLocale.Get("panel.why.group_cant_use", v.Label.ToLowerInvariant()), "", true);
                }
            }
        }
    }

    /// <summary>The line under a tool's name up to 1.7.2, for a tile that has one.</summary>
    internal static string Kind(JobVariant v) => v.Kind switch
    {
        JobKind.Brush => "Brush",
        JobKind.Area => "Whole area",
        JobKind.Aimed => "At aim",
        _ => "Action",
    };

    private static PaletteArc Slice(int s) =>
        new(PaletteGeometry.SectorDegrees(s), 360f / PaletteGeometry.Sectors, PaletteGeometry.InnerRadius, PaletteGeometry.OuterRadius);

    private static void Apart(IReadOnlyList<ShaperRect> rects, string where)
    {
        for (int a = 0; a < rects.Count; a++)
        for (int b = a + 1; b < rects.Count; b++)
            Assert.False(rects[a].Overlaps(rects[b]), $"{where}: {rects[a]} overlaps {rects[b]}");
    }

    private static bool InDisc(ShaperRect r, float radius) =>
        new[] { (r.X, r.Y), (r.Right, r.Y), (r.X, r.Bottom), (r.Right, r.Bottom) }.All(p => p.Item1 * p.Item1 + p.Item2 * p.Item2 <= radius * radius);

    /// <summary>Everything the ring writes for one Text size, in ring units: each rectangle, the size its words are drawn at and
    /// the size at 100 % that makes it.</summary>
    internal static List<(ShaperRect Box, float Size, float Base, string Where)> RingText(float ts)
    {
        var all = new List<(ShaperRect, float, float, string)>();
        var slices = new List<ShaperRect>();
        for (int s = 0; s < PaletteGeometry.Sectors; s++)
        {
            var j = ShaperJobs.Ring[s];
            var label = RingTextLayout.Sector(s, j.RingTitle.ToUpperInvariant(), j.Number.ToString(System.Globalization.CultureInfo.InvariantCulture), ts, M, j.RingTwoLines);
            var mine = new List<ShaperRect> { label.Icon };
            Assert.True(ArcRoom.Holds(Slice(s), label.Icon, 0), $"slice {j.Id} icon leaves its slice at {ts}");
            foreach (var line in label.Title.Concat(label.Key is { } k ? [k] : []))
            {
                Assert.False(string.IsNullOrEmpty(line.Text));
                Assert.True(ArcRoom.Holds(Slice(s), line.Bounds, 0), $"slice {j.Id}: '{line.Text}' leaves its slice at {ts}");
                mine.Add(line.Bounds);
                all.Add((line.Bounds, line.Size, line == label.Key ? RingTextLayout.SectorKey : RingTextLayout.SectorTitleAt(ts) / ts, $"slice {j.Id}"));
            }
            Apart(mine, $"slice {j.Id} at {ts}");
            slices.AddRange(mine);
        }
        // Every band the ring shows (1.7.0: each section's tools, or its groups, and each group's Back and tools): every tile's
        // words inside its own wedge, apart from each other and the next tile's.
        foreach (var (s, g) in RingBands.All())
        {
            var j = ShaperJobs.Ring[s];
            var band = new List<ShaperRect>();
            for (int i = 0; i < RingBands.Count(s, g); i++)
            {
                var (name, caption) = ShaperPanel.BandWords(s, g, i);
                var v = new { Id = $"{j.Id}[{g}].{i} {name}" };
                var arc = RingBands.Arc(s, g, i);
                Assert.True(arc.Outer <= PaletteGeometry.ToolOuterRadius && arc.Inner >= PaletteGeometry.ToolInnerRadius, $"{v.Id} reaches past 1.6.1's band");
                var c = ToolArcContent.Layout(arc, name, caption, M, ts, picks: RingBands.Tile(s, g, i).Kind == BandTileKind.Tool);
                var parts = new List<ShaperRect> { c.Ready, c.Icon };
                foreach (var line in c.NameLines)
                {
                    Assert.True(ArcRoom.Holds(arc, line.Bounds, 0), $"{v.Id}: '{line.Text}' leaves its tile at {ts}");
                    parts.Add(line.Bounds);
                    all.Add((line.Bounds, line.Size, ToolArcContent.NameSizeAt(ts) / ts, v.Id));
                }
                if (c.CaptionLine is { } cap)
                {
                    Assert.True(ArcRoom.Holds(arc, cap.Bounds, 0), $"{v.Id}: caption leaves its tile at {ts}");
                    parts.Add(cap.Bounds);
                    all.Add((cap.Bounds, cap.Size, ToolArcContent.CaptionText, v.Id + " caption"));
                }
                Assert.True(ArcRoom.Holds(arc, c.Ready, 0) && ArcRoom.Holds(arc, c.Icon, 0), $"{v.Id}: READY or icon leaves its tile at {ts}");
                if (c.ReadyWord) all.Add((c.Ready, c.ReadySize, ToolArcContent.ReadySizeAt(ts) / ts, v.Id + " ready"));
                Apart(parts, $"{v.Id} at {ts}");
                band.AddRange(parts);
            }
            Apart(band, $"{j.Id}'s band {g} at {ts}");
        }
        Apart(slices, $"the slices at {ts}");
        foreach (var w in CentreWords())
        {
            var c = RingTextLayout.Centre(w.Caption, w.Title, w.Description, w.Key, w.Locked, ts, M);
            var lines = (c.Caption is { } cap ? new[] { cap } : []).Concat(c.Title).Concat(c.Description).Concat(c.Key is { } k ? [k] : []).ToArray();
            Assert.NotEmpty(c.Title);
            Assert.DoesNotContain(RingWords.Ellipsis, string.Join(' ', c.Title.Select(l => l.Text))); // the centre names a tool whole
            foreach (var line in lines)
                Assert.True(InDisc(line.Bounds, RingTextLayout.CentreRadius), $"centre '{line.Text}' leaves the disc at {ts}");
            var rows = (c.Caption is { } cc ? new[] { cc.Bounds } : []).Concat(c.Title.Select(l => l.Bounds)).Concat(c.Description.Select(l => l.Bounds))
                .Concat(c.KeyCap is { } box ? [box] : []).Concat(c.Lock is { } lk ? [lk] : []).ToList();
            Apart(rows, $"centre '{w.Title}' at {ts}");
            foreach (var line in lines)
                all.Add((line.Bounds, line.Size, line == c.Caption ? RingTextLayout.CentreCaption : c.Title.Contains(line) ? RingTextLayout.CentreTitleAt(ts) / ts : RingTextLayout.CentreText, "centre"));
            if (c.KeyCap is { } capBox) Assert.True(InDisc(capBox, RingTextLayout.CentreRadius), $"centre key leaves the disc at {ts}");
        }
        return all;
    }

    [Fact]
    public void Ring_text_is_drawn_at_Kiln_Text_size_and_stays_inside_its_slices_tiles_and_centre()
    {
        foreach (float ts in TextSizes)
            foreach (var (_, size, unit, where) in RingText(ts))
                Assert.True(Math.Abs(size - unit * ts) < .01f, $"{where}: drawn at {size}, not {unit} × {ts}");
    }

    [Fact]
    public void The_ring_and_Shaper_HUD_stay_on_screen_and_apart_at_every_Text_size_resolution_and_UI_Size()
    {
        foreach (float ts in TextSizes) StayOnScreenAndApart(ts);
    }

    /// <summary>The matrix at one Text size: every screen and UI Size (also run with Shaper's own Text size,
    /// ShaperTextSizeSettingTests).</summary>
    internal static void StayOnScreenAndApart(float ts)
    {
        {
            var text = RingText(ts);
            foreach (var (w, h) in Screens)
            foreach (float size in UiSizes)
            {
                string at = $"{w}x{h}, Size {size:P0}, Text size {ts:P0}";
                var l = new ShaperUiLayout(w, h, Math.Min(w / 1920f, h / 1080f) * size, ts);
                var hud = new[] { l.Menu, l.Strip, l.Hint, l.BadgeZone };
                foreach (var r in hud) Assert.True(r.X >= 0 && r.Y >= 0 && r.Right <= w && r.Bottom <= h, $"{r} off screen at {at}");
                Apart(hud, at);
                // the ring's words in pixels: inside the ring's envelope, so on screen and clear of the HUD
                foreach (var (box, _, _, where) in text)
                {
                    var px = new ShaperRect(l.CentreX + box.X * l.Unit, l.CentreY + box.Y * l.Unit, box.Width * l.Unit, box.Height * l.Unit);
                    Assert.True(px.X >= l.Menu.X && px.Right <= l.Menu.Right && px.Y >= l.Menu.Y && px.Bottom <= l.Menu.Bottom, $"{where} leaves the ring at {at}");
                    Assert.True(px.X >= 0 && px.Y >= 0 && px.Right <= w && px.Bottom <= h, $"{where} off screen at {at}");
                }
                // the badge and its toast in the top zone, the hint row in its zone between the hotbar and the item's name
                float u = l.HudUnit;
                string badge = ShaperModeText.Badge(ShaperLocale.Get("tools.ground.variants.replace"));
                var b = ShaperModeHud.LayBadge(w, u, RingTextFont.Width(badge, ShaperModeHud.TextSize * ts * u), RingTextFont.Width("T", ShaperModeHud.KeySize * ts * u),
                    RingTextFont.Width(ShaperLocale.Get("badge.leave"), ShaperModeHud.KeySize * ts * u), ts);
                var toast = ShaperModeHud.LayToast(w, u, RingTextFont.Width(ShaperModeText.On, ShaperModeHud.ToastSize * ts * u), ts);
                foreach (var r in new[] { b.Box, toast })
                    Assert.True(r.Y0 >= l.BadgeZone.Y - .01f && r.Y1 <= l.BadgeZone.Bottom + .01f && r.X0 >= 0 && r.X1 <= w, $"badge or toast {r} leaves its zone at {at}");
                Assert.True(b.Text.Y1 - b.Text.Y0 <= b.Box.Y1 - b.Box.Y0 && b.Key.Y0 >= b.Box.Y0 && b.Key.Y1 <= b.Box.Y1, $"the badge's words outgrow it at {at}");
                Assert.True(toast.Y0 >= b.Box.Y1, $"the toast overlaps the badge at {at}");
                var row = new ShaperHintRow([ShaperHint.Left("Corner 1"), ShaperHint.Right("Corner 2"), ShaperHint.Wheel("Size", "Shift"), ShaperHint.Press("Tab", "Tools")], "6 × 4 × 10");
                foreach (var p in ShaperHintBoard.Lay(row, w, h, u, RingTextFont.Width, ts))
                {
                    Assert.True(p.Y0 >= l.Hint.Y - .01f && p.Y1 <= l.Hint.Bottom + .01f && p.X0 >= 0 && p.X1 <= w, $"hint {p.Piece} {p.Text} leaves its row at {at}");
                    Assert.True(p.Y1 <= h - ShaperHintBoard.HotbarTop * u && p.Y0 >= h - ShaperHintBoard.ItemNameBottom * u, $"hint {p.Piece} meets the game's HUD at {at}");
                }
            }
        }
    }

    [Fact]
    public void Bigger_Text_size_draws_bigger_ring_text_on_every_screen_even_though_the_ring_gives_the_HUD_room()
    {
        foreach (var (w, h) in Screens)
        foreach (float size in UiSizes)
        {
            float Unit(float ts) => new ShaperUiLayout(w, h, Math.Min(w / 1920f, h / 1080f) * size, ts).Unit;
            float Pixels(float ts) => RingTextLayout.SectorTitleAt(ts) * Unit(ts);
            Assert.True(Pixels(.8f) < Pixels(1) && Pixels(1) < Pixels(1.2f) && Pixels(1.2f) < Pixels(1.4f), $"{w}x{h} at Size {size}");
            // The names all but fill their slices at 100 % now, so they grow less past it than the 15 units of 1.7.2 did: still
            // bigger than those at every Text size.
            foreach (float ts in TextSizes) Assert.True(Pixels(ts) > 1.1f * 15 * ts * Unit(ts), $"{w}x{h} at Size {size}, Text size {ts:P0}");
        }
    }

    /// <summary>The names on the ring are read from the sofa: bigger than 1.7.2's 15 and 14 units, and none is cut for it.</summary>
    [Theory]
    [InlineData("en-us")]
    [InlineData("ko-kr")]
    public void Every_slice_and_tool_name_is_big_and_whole_at_every_Text_size(string language)
    {
        using var locale = ShaperLocale.Scope(JsonLocale.FromFolder(Path.Combine(TuningTests.FindRoot(), "locales"), language));
        Assert.True(RingTextLayout.SectorTitle >= 20 && ToolArcContent.NameText >= 20);
        // in pixels, drawn on the player's screen: 14 or more (12 at 1.7.2)
        Assert.True(ToolArcContent.NameText * new ShaperUiLayout(1920, 1080, 1).Unit >= 14);
        foreach (float ts in TextSizes.Append(1.2f))
        {
            for (int s = 0; s < PaletteGeometry.Sectors; s++)
                Assert.False(RingTextLayout.Sector(s, ShaperJobs.Ring[s].RingTitle.ToUpperInvariant(), "1", ts, M, ShaperJobs.Ring[s].RingTwoLines).Shortened);
            foreach (var (s, g) in RingBands.All())
                for (int i = 0; i < RingBands.Count(s, g); i++)
                {
                    bool tool = RingBands.Tile(s, g, i).Kind == BandTileKind.Tool;
                    var (name, caption) = ShaperPanel.BandWords(s, g, i);
                    if (tool) Assert.Equal("", caption); // no "Whole area" line under it
                    Assert.False(ToolArcContent.Layout(RingBands.Arc(s, g, i), name, caption, M, ts, picks: tool).Shortened, $"{language} {name} is cut at {ts}");
                }
        }
        // A bigger Text size still means bigger letters on the screen, though the ring makes room for the words around it.
        float Pixels(float ts) => ToolArcContent.NameSizeAt(ts) * new ShaperUiLayout(1920, 1080, 1, ts).Unit;
        Assert.True(Pixels(.8f) < Pixels(1) && Pixels(1) < Pixels(1.2f) && Pixels(1.2f) < Pixels(1.4f), $"{Pixels(.8f)} {Pixels(1)} {Pixels(1.2f)} {Pixels(1.4f)}");
    }

    /// <summary>Over a tool the middle says its full name and in one line what it does and needs: both whole, the line in two at
    /// the most at 140 %. Over a group, what the group is for (a Korean one may take three at 140 %).</summary>
    [Theory]
    [InlineData("en-us")]
    [InlineData("ko-kr")]
    public void The_middle_says_what_each_group_is_for_and_each_tool_does_in_two_lines(string language)
    {
        using var locale = ShaperLocale.Scope(JsonLocale.FromFolder(Path.Combine(TuningTests.FindRoot(), "locales"), language));
        var said = new Dictionary<string, string>();
        void Whole(string what, string caption, string title, string says, int most = 2)
        {
            foreach (float ts in TextSizes.Append(1.2f))
            {
                var c = RingTextLayout.Centre(caption, title, says, "1", false, ts, M);
                Assert.True(c.Description.Count >= 1 && c.Description.Count <= (ts > 1.2f ? most : 2), $"{language} {what} at {ts}: {c.Description.Count} lines");
                Assert.Equal(says.Replace(" ", ""), string.Concat(c.Description.Select(l => l.Text)).Replace(" ", ""));
                Assert.Equal(title.Replace(" ", ""), string.Concat(c.Title.Select(l => l.Text)).Replace(" ", ""));
                Assert.Equal(caption, c.Caption?.Text ?? "");
            }
        }
        foreach (var j in ShaperJobs.Ring)
        {
            foreach (var g in j.RingGroups)
            {
                string purpose = g.Summary ?? j.Description;
                Assert.True(said.TryAdd(purpose, g.Id), $"{g.Id} says the same as {said[purpose]}");
                Whole(g.Id, "", g.Name, purpose, language == "ko-kr" ? 3 : 2);
            }
            foreach (var v in j.Fan)
            {
                string does = ShaperPanel.Does(v);
                Assert.DoesNotContain("panel.ring.does", does);
                Assert.True(said.TryAdd(does, v.Id), $"{v.Id} says the same as {said[does]}");
                Whole(v.Id, ShaperPanel.AreaTileShape(v) is null ? "" : ShaperLocale.Get("panel.ring.area_shape").ToUpperInvariant(), v.Label, does);
            }
        }
    }

    [Fact]
    public void A_name_is_cut_only_when_it_must_be_and_the_centre_names_that_tool_whole()
    {
        for (int s = 0; s < PaletteGeometry.Sectors; s++)
        {
            var j = ShaperJobs.Ring[s];
            Assert.False(RingTextLayout.Sector(s, j.RingTitle.ToUpperInvariant(), "1", 1, M, j.RingTwoLines).Shortened, $"{j.Id} is cut at 100 %");
            foreach (float ts in TextSizes)
            {
                var label = RingTextLayout.Sector(s, j.RingTitle.ToUpperInvariant(), "1", ts, M, j.RingTwoLines);
                if (!label.Shortened) Assert.Equal(j.RingTitle.ToUpperInvariant(), string.Join(' ', label.Title.Select(l => l.Text)));
                foreach (var (bs, g) in RingBands.All().Where(b => b.Sector == s))
                for (int i = 0; i < RingBands.Count(bs, g); i++)
                {
                    var (name, caption) = ShaperPanel.BandWords(bs, g, i);
                    var c = ToolArcContent.Layout(RingBands.Arc(bs, g, i), name, caption, M, ts);
                    string shown = string.Join(' ', c.NameLines.Select(l => l.Text));
                    Assert.Equal(c.Shortened, shown != name);
                    if (!c.Shortened) continue;
                    Assert.EndsWith(RingWords.Ellipsis, shown);
                    Assert.All(c.NameLines.SkipLast(1), l => Assert.False(l.Text.EndsWith(RingWords.Ellipsis, StringComparison.Ordinal), $"{name}: only the last line is cut"));
                    Assert.Null(c.CaptionLine); // the caption gave its room first
                    var centre = RingTextLayout.Centre(caption.ToUpperInvariant(), name, j.Description, "1", false, ts, M);
                    Assert.Equal(name, string.Join(' ', centre.Title.Select(l => l.Text)));
                }
            }
        }
    }

    [Fact]
    public void The_centre_never_cuts_its_caption_or_name_it_drops_the_description_first()
    {
        foreach (float ts in TextSizes)
            foreach (var w in CentreWords())
            {
                var c = RingTextLayout.Centre(w.Caption, w.Title, w.Description, w.Key, w.Locked, ts, M);
                Assert.Equal(w.Title, string.Join(' ', c.Title.Select(l => l.Text)));
                if (c.Caption is { } caption) Assert.Equal(w.Caption, caption.Text);
                else Assert.True(c.Shortened || w.Caption.Length == 0); // MARK AREA has none
            }
        // 1.6.0's "Swap material" at 140 %: the name takes two lines and the caption is never cut ("BRU…"); since 1.7.0 the
        // description reads whole first, so where the disc has no room for all three the caption gives way (key cap first).
        var swap = RingTextLayout.Centre("BRUSH", "Swap material", ShaperJobs.Ring[2].Description, "3", false, 1.4f, M);
        Assert.True(swap.Caption is null || swap.Caption.Value.Text == "BRUSH");
        Assert.Equal(ShaperJobs.Ring[2].Description.Replace(" ", ""), string.Concat(swap.Description.Select(l => l.Text)).Replace(" ", ""));
    }

    [Fact]
    public void A_tile_still_unfolding_keeps_the_settled_tile_words_and_shrinks_them_to_its_room()
    {
        var j = ShaperJobs.Ring[2];
        var settled = PaletteGeometry.TileArc(2, 9, j.FanCount);
        var full = ToolArcContent.Layout(settled, j.Fan[9].Label, "Whole area", M, 1.4f);
        foreach (float reveal in new[] { .05f, .3f, .7f })
        {
            var arc = PaletteGeometry.AnimatedTileArc(PaletteGeometry.SectorDegrees(2), 9, j.FanCount, reveal, PaletteGeometry.GroupOffset(2, 9, j.FanCount));
            var c = ToolArcContent.Layout(arc, j.Fan[9].Label, "Whole area", M, 1.4f, settled);
            Assert.Equal(full.NameLines.Select(l => l.Text), c.NameLines.Select(l => l.Text));
            Assert.True(c.NameSize <= full.NameSize);
            foreach (var r in new[] { c.Ready, c.Icon }.Concat(c.NameLines.Select(l => l.Bounds))) Assert.True(ArcRoom.Holds(arc, r, 0));
        }
    }

    [Fact]
    public void Korean_ring_text_fits_at_every_Text_size_with_no_slice_name_cut_and_every_word_at_its_size()
    {
        // The shipped ko.json (the game in Korean): wide letters, and names joined with "·" rather than spaces
        // ("채우기·바꾸기"), which take two lines at the dot rather than being cut.
        using var korean = ShaperLocale.Scope(JsonLocale.FromFolder(Path.Combine(TuningTests.FindRoot(), "locales"), "ko-kr"));
        Assert.Equal("채우기·바꾸기", ShaperJobs.Ring[0].Title);
        foreach (float ts in TextSizes.Append(1.2f))
        {
            foreach (var (_, size, unit, where) in RingText(ts))
                Assert.True(Math.Abs(size - unit * ts) < .01f, $"ko {where}: drawn at {size}, not {unit} × {ts}");
            for (int s = 0; s < PaletteGeometry.Sectors; s++)
            {
                var j = ShaperJobs.Ring[s];
                var label = RingTextLayout.Sector(s, j.RingTitle.ToUpperInvariant(), "1", ts, M, j.RingTwoLines);
                Assert.False(label.Shortened, $"ko {j.RingTitle} is cut at {ts}");
                Assert.Equal(j.RingTitle.ToUpperInvariant().Replace(" ", ""), string.Concat(label.Title.Select(l => l.Text)).Replace(" ", ""));
            }
        }
    }

    [Fact]
    public void Placing_a_tiles_words_measures_nothing_so_the_ring_places_its_tiles_every_frame_from_words_chosen_once()
    {
        int calls = 0;
        (float, float) Counting(string text, float size) { calls++; return M(text, size); }
        var j = ShaperJobs.Ring[1]; // Shapes, the busiest band
        for (int i = 0; i < j.FanCount; i++)
        {
            var settled = PaletteGeometry.TileArc(1, i, j.FanCount);
            var words = ToolArcContent.Words(settled, j.Fan[i].Label, Kind(j.Fan[i]), Counting, 1.4f);
            int chosen = calls;
            var at = ToolArcContent.Layout(settled, words);
            Assert.Equal(ToolArcContent.Layout(settled, j.Fan[i].Label, Kind(j.Fan[i]), M, 1.4f).NameLines, at.NameLines);
            for (int frame = 1; frame <= 12; frame++)
            {
                var arc = PaletteGeometry.AnimatedTileArc(PaletteGeometry.SectorDegrees(1), i, j.FanCount, frame / 12f, PaletteGeometry.GroupOffset(1, i, j.FanCount));
                var c = ToolArcContent.Layout(arc with { Inner = arc.Inner + 6, Outer = arc.Outer + 6 }, words);
                foreach (var r in new[] { c.Ready, c.Icon }.Concat(c.NameLines.Select(l => l.Bounds)))
                    Assert.True(ArcRoom.Holds(arc with { Inner = arc.Inner + 6, Outer = arc.Outer + 6 }, r, 0), $"{j.Fan[i].Label} leaves its unfolding tile");
            }
            Assert.Equal(chosen, calls);
        }
    }

    [Fact]
    public void Text_size_is_read_as_Kiln_rule_steps_and_rows_never_shrink()
    {
        Assert.Equal(1f, ShaperTextScale.Of(float.NaN));
        Assert.Equal(1f, ShaperTextScale.Of(0));
        Assert.Equal(.8f, ShaperTextScale.Of(.5f));
        Assert.Equal(1.4f, ShaperTextScale.Of(3));
        Assert.Equal(1.2f, ShaperTextScale.Of(1.2f));
        Assert.Equal(1f, ShaperTextScale.Grow(.8f));
        Assert.Equal(1.4f, ShaperTextScale.Grow(1.4f));
        Assert.Equal(1f, ShaperTextScale.Current); // the host tests have no game look
    }

    [Fact]
    public void Wedge_room_checks_the_edges_the_rims_and_the_hole()
    {
        var up = Slice(0); // straight up, 45°
        Assert.True(ArcRoom.Holds(up, new(-10, -190, 20, 20), 6));
        Assert.False(ArcRoom.Holds(up, new(-10, -100, 20, 20), 6), "inside the centre's hole");
        Assert.False(ArcRoom.Holds(up, new(-10, -260, 20, 20), 6), "past the outer rim");
        Assert.False(ArcRoom.Holds(up, new(60, -150, 20, 20), 6), "past the slice's right edge");
        Assert.False(ArcRoom.Holds(up, new(-10, -246, 20, 2), 6), "inside the rim's clearance");
    }

    [Fact]
    public void Words_wrap_and_cut_by_measured_width()
    {
        Assert.Equal(new[] { "FILL &", "REPLACE" }, RingWords.TwoLines("FILL & REPLACE", 15, M));
        Assert.Null(RingWords.TwoLines("BLUEPRINTS", 15, M));
        Assert.Equal("Swap material", RingWords.Shorten("Swap material", 14, 200, M));
        // UXB-28: a box as wide as its own words, after a round trip through the screen's scale, is a hair narrower than they are.
        float own = RingTextFont.Width("Swap material", 14);
        Assert.Equal("Swap material", RingWords.Shorten("Swap material", 14, own - .01f, M));
        Assert.Equal(["Swap material"], RingWords.Wrap("Swap material", 14, [own - .01f], M, out bool fits));
        Assert.True(fits);
        Assert.EndsWith("…", RingWords.Shorten("Swap material", 14, own - 2, M));
        string cut = RingWords.Shorten("Swap material", 14, 50, M);
        Assert.EndsWith("…", cut);
        Assert.True(RingTextFont.Width(cut, 14) <= 50);
        Assert.Equal("…", RingWords.Shorten("Swap", 14, 1, M));
        var lines = RingWords.Wrap("Move towards a tool, then let go of Tab.", 15, [120, 120], M, out bool complete);
        Assert.Equal(2, lines.Count);
        Assert.False(complete);
        Assert.EndsWith("…", lines[1]);
        Assert.True(lines.All(l => RingTextFont.Width(l, 15) <= 120));
        float first = RingTextFont.Width("Move towards a tool,", 15) + 1;
        Assert.Equal(["Move towards a tool,", "then let go of Tab."], RingWords.Wrap("Move towards a tool, then let go of Tab.", 15, [first, first], M, out complete));
        Assert.True(complete);
        // A middle dot joins words in Korean: a line may break after it, and it stays on the first line.
        Assert.Equal(new[] { "채우기·", "바꾸기" }, RingWords.TwoLines("채우기·바꾸기", 15, M));
        Assert.Null(RingWords.TwoLines("·바꾸기·", 15, M));
        float dot = RingTextFont.Width("채우기·", 15) + 1;
        Assert.Equal(["채우기·", "바꾸기"], RingWords.Wrap("채우기·바꾸기", 15, [dot, dot], M, out complete));
        Assert.True(complete);
        Assert.Equal(["채우기·바꾸기 끝"], RingWords.Wrap("채우기·바꾸기 끝", 15, [500], M, out complete));
    }

    [Fact]
    public void The_badge_toast_hint_row_and_strip_grow_with_Text_size_and_the_ring_makes_room()
    {
        float u = 1;
        var b10 = ShaperModeHud.LayBadge(1920, u, 200, 10, 60);
        var b14 = ShaperModeHud.LayBadge(1920, u, 280, 14, 84, 1.4f);
        Assert.Equal(ShaperModeHud.BadgeHeight, b10.Box.Y1 - b10.Box.Y0, 3);
        Assert.Equal(ShaperModeHud.BadgeHeight * 1.4f, b14.Box.Y1 - b14.Box.Y0, 3);
        Assert.Equal(ShaperModeHud.TextSize * 1.4f, b14.Text.Y1 - b14.Text.Y0, 3);
        Assert.Equal(ShaperModeHud.BadgeHeight, ShaperModeHud.LayBadge(1920, u, 200, 10, 60, .8f).Box.Y1 - ShaperModeHud.LayBadge(1920, u, 200, 10, 60, .8f).Box.Y0, 3);
        var t14 = ShaperModeHud.LayToast(1920, u, 200, 1.4f);
        Assert.Equal(ShaperModeHud.ToastHeight * 1.4f, t14.Y1 - t14.Y0, 3);
        Assert.True(t14.Y0 >= b14.Box.Y1);
        var label = ShaperHintBoard.Lay(new([ShaperHint.Left("Corner 1")]), 1920, 1080, 1, RingTextFont.Width, 1.4f).Single(p => p.Piece == HintPiece.Label);
        Assert.Equal(ShaperHintBoard.LabelSize * 1.4f, label.Size, 3);
        var l10 = new ShaperUiLayout(1920, 1080, 1);
        var l14 = new ShaperUiLayout(1920, 1080, 1, 1.4f);
        Assert.Equal(ShaperUiLayout.StripHeight * 1.4f, l14.Strip.Height, 3);
        Assert.Equal(l10.Strip.Bottom, l14.Strip.Bottom, 3);           // the strip grows upward, over the hint row
        Assert.True(l14.Hint.Height > l10.Hint.Height && l14.BadgeZone.Height > l10.BadgeZone.Height);
        Assert.True(l14.Unit < l10.Unit, "the ring makes room for the taller HUD");
        Assert.Equal(1.4f, l14.TextScale);
        // 1.6.0's layout at 100 %: unchanged
        Assert.Equal(188, l10.Menu.Y, 1);
        Assert.Equal(1080 - 242, l10.Menu.Bottom, 1);
    }

    [Fact]
    public void Plan_View_bar_sample_banner_tiles_and_Blueprint_rows_grow_with_Text_size()
    {
        var bar10 = PlanViewRenderer.LayTopBar(1920, 1, "F6", "Home", true, 40, RingTextFont.Width);
        var bar14 = PlanViewRenderer.LayTopBar(1920, 1, "F6", "Home", true, 40, RingTextFont.Width, 1.4f);
        Assert.Equal(1.4f, bar14.TextScale);
        Assert.Equal(bar10.Bar.Height * 1.4f, bar14.Bar.Height, 2);
        Assert.True(bar14.Bar.Width > bar10.Bar.Width);
        Assert.True(bar14.Bar.Bottom <= ShaperModeHud.BadgeTop, "Plan View's bar stays above where Shaper's badge goes");
        var banner = TerrainSampleHud.LayBanner(1920, 1, 200, toastShowing: true, textScale: 1.4f);
        Assert.True(banner.Box.Y0 >= ShaperModeHud.ToastBottom(1.4f), "the sample banner goes under the grown toast");
        Assert.Equal(TerrainSampleHud.TextSize * 1.4f, banner.Text.Y1 - banner.Text.Y0, 3);
        Assert.Equal(TabCardControls.Grid(600, 1).RowHeight + 18 * .4f, TabCardControls.Grid(600, 1, grow: 1.4f).RowHeight, 3);
        Assert.Equal(TabCardControls.Grid(600, 1).RowHeight, TabCardControls.Grid(600, 1, grow: 1).RowHeight, 3);
        var area = new ShaperRect(0, 0, 400, 700);
        var d10 = new BlueprintDetailLayout(area, 1, 3);
        var d14 = new BlueprintDetailLayout(area, 1, 3, 1.4f);
        Assert.Equal(d10.Name.Height * 1.4f, d14.Name.Height, 3);
        Assert.Equal(d10.Action(0).Height * 1.4f, d14.Action(0).Height, 3);
        Assert.True(d14.Picture.Height < d10.Picture.Height, "the picture gives the rows their room");
        Assert.True(new BlueprintCardLayout(new(0, 0, 800, 700), 1, 1.4f).Status.Height > new BlueprintCardLayout(new(0, 0, 800, 700), 1).Status.Height);
    }
}
