using KilnShaper.Client;
using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>ring-groups (1.7.0, HadToRegister's design): the busy sections (Fill &amp; replace, Shapes, Ground) show groups in
/// the outer band; opening one shows its tools in the same band, behind a Back tile, so the ring never reaches farther out.
/// Ground's groups name their kind, so their tools drop it; the main ring's AREA slice reads MARK AREA.</summary>
public sealed class RingGroupsTests : IDisposable
{
    public RingGroupsTests() => ShaperTextScale.Use(null);
    public void Dispose() => ShaperTextScale.Use(null);

    private const int Fill = 0, Shapes = 1, Ground = 2, Copy = 5, Area = 6;
    private static (float, float) M(string text, float size) => RingTextFont.Measure(text, size);
    private static (float X, float Y) OnSection(int sector) => PaletteGeometry.Point(180, PaletteGeometry.SectorDegrees(sector));
    private static (float X, float Y) OnTile(int sector, int group, int tile) =>
        PaletteGeometry.Point(PaletteGeometry.ToolRadius, RingBands.Arc(sector, group, tile).CentreDegrees);
    private static string[] Ids(int sector, int group) =>
        RingBands.Tools(sector, group).Select(i => ShaperJobs.Ring[sector].Fan[i].Id).ToArray();

    private static ShaperPanel Panel(Func<long>? clock = null, List<string>? toasts = null) =>
        new(new PanelSessionTests.Session()) { Clock = clock ?? (() => 1000), EscapeToast = toasts is null ? _ => { } : toasts.Add };

    // ---- the splits, as built ----

    [Fact]
    public void The_groups_are_HadToRegisters_splits_and_each_tool_is_in_exactly_one()
    {
        Assert.Equal(["Fill & clear", "Walls & floors"], ShaperJobs.Ring[Fill].RingGroups.Select(g => g.Name));
        Assert.Equal(["fill.set", "fill.replace", "fill.excavate", "fill.clearcube", "fill.objects", "fill.drain", "fill.overlay", "fill.tapestry"], Ids(Fill, 0));
        Assert.Equal(["fill.walls", "fill.floor", "fill.ceiling", "fill.outline", "fill.hollow", "fill.path"], Ids(Fill, 1));

        Assert.Equal(["Solids", "Rooms"], ShaperJobs.Ring[Shapes].RingGroups.Select(g => g.Name));
        // Solids: every solid shape (ShapeChoices without a masonry kind, so a new shape joins it by itself), 9 in 1.7.0 with the Wedge.
        Assert.Equal(ShapeChoices.All.Count(c => c.Masonry is null), Ids(Shapes, 0).Length);
        Assert.True(Ids(Shapes, 0).Length >= 8);
        Assert.Equal(6, Ids(Shapes, 1).Length);
        Assert.All(Ids(Shapes, 0), id => Assert.DoesNotContain("masonry", id));
        Assert.All(Ids(Shapes, 1), id => Assert.StartsWith("shapes.masonry.", id));

        Assert.Equal(["Brushes", "Area"], ShaperJobs.Ring[Ground].RingGroups.Select(g => g.Name));
        Assert.All(RingBands.Tools(Ground, 0), i => Assert.Equal(JobKind.Brush, ShaperJobs.Ring[Ground].Fan[i].Kind));
        Assert.All(RingBands.Tools(Ground, 1), i => Assert.Equal(JobKind.Area, ShaperJobs.Ring[Ground].Fan[i].Kind));
        Assert.Equal(6, Ids(Ground, 0).Length);
        Assert.Equal(4, Ids(Ground, 1).Length);

        foreach (int s in new[] { Fill, Shapes, Ground })
        {
            var all = Enumerable.Range(0, ShaperJobs.Ring[s].RingGroups.Count).SelectMany(g => RingBands.Tools(s, g)).Order().ToArray();
            Assert.Equal(Enumerable.Range(0, ShaperJobs.Ring[s].FanCount), all);
        }
        // Sections with few tools stay as they are.
        foreach (var id in new[] { "copy", "area", "history", "props", "blueprints" })
            Assert.Empty(ShaperJobs.ById(id)!.RingGroups);
        Assert.Equal(new[] { 2, 2, 2, 0, 0, 5, 6, 2 }, Enumerable.Range(0, 8).Select(s => RingBands.Count(s, -1)));
    }

    [Fact]
    public void Every_band_stays_on_1_6_1s_radii_with_fewer_tiles_than_before_and_none_overlapping()
    {
        foreach (var (s, g) in RingBands.All())
        {
            int count = RingBands.Count(s, g);
            Assert.True(count <= Math.Max(1, ShaperJobs.Ring[s].FanCount), $"section {s} level {g}: {count} tiles");
            for (int i = 0; i < count; i++)
            {
                var arc = RingBands.Arc(s, g, i);
                Assert.Equal(PaletteGeometry.ToolInnerRadius, arc.Inner);
                Assert.Equal(PaletteGeometry.ToolOuterRadius, arc.Outer);
                var (x, y) = OnTile(s, g, i);
                Assert.Equal(i, RingBands.TileAt(x, y, s, g));
                if (i > 0) Assert.True(arc.Start - RingBands.Arc(s, g, i - 1).End >= PaletteGeometry.ToolGapDegrees - .01f);
            }
            float span = RingBands.Arc(s, g, count - 1).End - RingBands.Arc(s, g, 0).Start;
            Assert.True(span < 360 - PaletteGeometry.ToolGapDegrees, $"section {s} level {g} wraps around ({span}°)");
        }
        // The busiest band now is a group's (in 1.7.0 Solids: Back and 9 tools), shorter than 1.6.1's Shapes band of 14.
        Assert.Equal(RingBands.All().Max(b => RingBands.Count(b.Sector, b.Group)), RingBands.MaxTiles);
        Assert.True(RingBands.MaxTiles < 14, $"{RingBands.MaxTiles} tiles");
        // The ring's room on screen is 1.6.1's: the same outer radius decides the ring's fit.
        var l = new ShaperUiLayout(1920, 1080, 1, 1.4f);
        Assert.Equal(PaletteGeometry.ToolOuterRadius * l.Unit * 2, l.Menu.Width, 1);
    }

    // ---- the mouse ----

    [Fact]
    public void Mouse_hold_Tab_release_over_a_group_opens_it_in_the_same_band_and_a_click_picks_a_tool()
    {
        using var panel = Panel();
        panel.TabDown();
        panel.PalettePointer(OnSection(Ground).X, OnSection(Ground).Y);
        Assert.Equal(new PaletteHover(Ground, -1), panel.Palette.Hover);
        var area = OnTile(Ground, -1, 1);
        panel.PalettePointer(area.X, area.Y);
        Assert.Equal(1, panel.Palette.Hover.Tile);
        panel.TabUp();
        // The ring stays open for clicks, the band now shows Area's tools behind Back.
        Assert.True(panel.PickerOpen);
        Assert.False(panel.PickerHeld);
        Assert.Equal(1, panel.Palette.BandGroup(Ground));
        Assert.Equal(5, RingBands.Count(Ground, 1));
        Assert.Equal(BandTileKind.Back, RingBands.Tile(Ground, 1, 0).Kind);
        var raise = OnTile(Ground, 1, 3);
        panel.PalettePointer(raise.X, raise.Y);
        Assert.Equal(3, panel.Palette.Hover.Tile);
        var r = panel.Palette.Click(panel.Palette.Hover);
        Assert.Equal(PaletteOutcome.Pick, r.Outcome);
        Assert.Equal("ground.area.raise", ShaperJobs.Ring[Ground].Fan[r.Tile].Id);
    }

    [Fact]
    public void Mouse_click_opens_a_group_Back_goes_back_and_the_ring_never_reaches_farther_out()
    {
        long now = 1000;
        using var panel = Panel(() => now);
        panel.TabDown(); panel.TabUp(); // a tap: the ring stays open for clicks
        Assert.True(panel.PickerOpen);
        var (sx, sy) = OnSection(Shapes);
        panel.PalettePointer(sx, sy);
        var solids = OnTile(Shapes, -1, 0);
        panel.PalettePointer(solids.X, solids.Y);
        Assert.Equal(PaletteOutcome.OpenGroup, panel.Palette.Click(panel.Palette.Hover).Outcome);
        Assert.Equal(0, panel.Palette.BandGroup(Shapes));
        // Back is the band's first tile; clicking it shows the groups again, still open for clicks.
        var back = OnTile(Shapes, 0, 0);
        panel.PalettePointer(back.X, back.Y);
        Assert.Equal(new PaletteHover(Shapes, 0), panel.Palette.Hover);
        Assert.Equal(PaletteOutcome.GroupBack, panel.Palette.Click(panel.Palette.Hover).Outcome);
        Assert.Equal(-1, panel.Palette.BandGroup(Shapes));
        Assert.True(panel.PickerOpen);
        // Pointing back at the group's own section keeps it open (a stick always points there); another section closes it.
        panel.PalettePointer(solids.X, solids.Y);
        panel.Palette.Click(panel.Palette.Hover);
        panel.PalettePointer(sx, sy);
        Assert.Equal(0, panel.Palette.BandGroup(Shapes));
        panel.PalettePointer(OnSection(Copy).X, OnSection(Copy).Y);
        Assert.Equal(-1, panel.Palette.BandGroup(Shapes));
    }

    [Fact]
    public void Mouse_the_second_click_of_a_double_click_on_a_group_picks_nothing()
    {
        long now = 1000;
        using var panel = Panel(() => now);
        panel.TabDown(); panel.TabUp();
        // The ring's pointer in pixels at 1920×1080 (the ring unit there: ShaperUiLayout).
        var l = new ShaperUiLayout(1920, 1080, ShaperHints.Scale(1920, 1080), ShaperTextScale.Current);
        System.Numerics.Vector2 Px((float X, float Y) p) => new(l.CentreX + p.X * l.Unit, l.CentreY + p.Y * l.Unit);
        panel.RingPointerInput(1920, 1080, Px((0, 0)), false);
        panel.RingPointerInput(1920, 1080, Px(OnSection(Ground)), false);
        panel.RingPointerInput(1920, 1080, Px(OnTile(Ground, -1, 0)), false);
        panel.RingPointerInput(1920, 1080, Px(OnTile(Ground, -1, 0)), true);   // opens Brushes
        Assert.Equal(0, panel.Palette.BandGroup(Ground));
        now += 120;
        panel.RingPointerInput(1920, 1080, Px(OnTile(Ground, -1, 0)), false);
        panel.RingPointerInput(1920, 1080, Px(OnTile(Ground, -1, 0)), true);   // the double click's second press
        Assert.True(panel.PickerOpen);
        Assert.Null(panel.ArmedTool);
        now += RingLook.GroupClickGuardMs;
        panel.RingPointerInput(1920, 1080, Px(OnTile(Ground, 0, 2)), false);
        panel.RingPointerInput(1920, 1080, Px(OnTile(Ground, 0, 2)), true);   // a real click: Dig
        Assert.False(panel.PickerOpen);
        Assert.Equal("Dig", panel.ArmedTool?.Name);
    }

    [Fact]
    public void Releasing_over_a_grouped_section_still_picks_its_first_tool_and_a_gap_between_groups_picks_nothing()
    {
        using (var panel = Panel())
        {
            panel.TabDown(); panel.PalettePointer(OnSection(Ground).X, OnSection(Ground).Y); panel.TabUp();
            Assert.Equal("Raise", panel.ArmedTool?.Name);
        }
        using (var panel = Panel())
        {
            panel.Choose("ground", "ground.dig");
            var tool = panel.ArmedTool;
            panel.TabDown();
            panel.PalettePointer(OnSection(Ground).X, OnSection(Ground).Y);
            var gap = PaletteGeometry.Point(PaletteGeometry.ToolRadius, (RingBands.Arc(Ground, -1, 0).End + RingBands.Arc(Ground, -1, 1).Start) / 2);
            panel.PalettePointer(gap.X, gap.Y);
            Assert.Equal(new PaletteHover(Ground, -1) { ToolGap = true }, panel.Palette.Hover);
            panel.TabUp();
            Assert.Same(tool, panel.ArmedTool);
        }
    }

    // ---- the wheel, the keys and the controller ----

    [Fact]
    public void Wheel_or_shoulder_buttons_step_along_the_band_and_a_click_A_or_Tab_release_uses_the_tile()
    {
        using var panel = Panel();
        panel.TabDown();
        panel.PalettePointer(OnSection(Fill).X, OnSection(Fill).Y);
        // Wheel down (RB): the first tile, then the next; up (LB) back, around the end.
        Assert.True(panel.StepBand(1));
        Assert.Equal(new PaletteHover(Fill, 0), panel.Palette.Hover);
        Assert.True(panel.StepBand(1));
        Assert.Equal(1, panel.Palette.Hover.Tile);
        Assert.True(panel.StepBand(1));
        Assert.Equal(0, panel.Palette.Hover.Tile);
        Assert.True(panel.StepBand(-1));
        Assert.Equal(1, panel.Palette.Hover.Tile);
        // Tab's release over the stepped tile opens Walls & floors.
        panel.TabUp();
        Assert.Equal(1, panel.Palette.BandGroup(Fill));
        Assert.True(panel.PickerOpen);
        // In the group: the first step lands on its first tool, Back is one step back; A (a click on the highlight) picks Floor.
        Assert.True(panel.StepBand(1));
        Assert.Equal("fill.walls", ShaperJobs.Ring[Fill].Fan[RingBands.Tile(Fill, 1, panel.Palette.Hover.Tile).Index].Id);
        Assert.True(panel.StepBand(-1));
        Assert.Equal(BandTileKind.Back, RingBands.Tile(Fill, 1, panel.Palette.Hover.Tile).Kind);
        Assert.True(panel.StepBand(2));
        var r = panel.Palette.Click(panel.Palette.Hover);
        Assert.Equal(PaletteOutcome.Pick, r.Outcome);
        Assert.Equal("fill.floor", ShaperJobs.Ring[Fill].Fan[r.Tile].Id);
        // Nothing pointed at: the wheel does nothing.
        using var idle = Panel();
        idle.TabDown();
        Assert.False(idle.StepBand(1));
    }

    [Fact]
    public void Esc_or_pad_B_goes_back_to_the_groups_first_then_closes_the_ring()
    {
        var toasts = new List<string>();
        using var panel = Panel(toasts: toasts);
        panel.Choose("shapes", "shapes.sphere");
        panel.TabDown(); panel.TabUp();
        panel.PalettePointer(OnSection(Shapes).X, OnSection(Shapes).Y);
        var rooms = OnTile(Shapes, -1, 1);
        panel.PalettePointer(rooms.X, rooms.Y);
        panel.Palette.Click(panel.Palette.Hover);
        Assert.Equal(1, panel.Palette.BandGroup(Shapes));
        Assert.Equal("Esc · Back to groups", panel.EscapeLabel());
        panel.Back();
        Assert.Equal(-1, panel.Palette.BandGroup(Shapes));
        Assert.True(panel.PickerOpen);
        Assert.Equal("Back to the groups", toasts[^1]);
        Assert.Equal("Esc · Close tools", panel.EscapeLabel());
        panel.Back();
        Assert.False(panel.PickerOpen);
        Assert.Equal(PanelBack.CloseGroup, PanelEscape.Step(false, true, false, true, true, group: true));
        Assert.Equal(PanelBack.ClosePalette, PanelEscape.Step(false, true, false, true, true));
    }

    [Fact]
    public void Number_keys_still_open_the_sections_cards_also_with_a_group_open()
    {
        using var panel = Panel();
        panel.TabDown(); panel.TabUp();
        panel.PalettePointer(OnSection(Ground).X, OnSection(Ground).Y);
        var brushes = OnTile(Ground, -1, 0);
        panel.PalettePointer(brushes.X, brushes.Y);
        panel.Palette.Click(panel.Palette.Hover);
        Assert.Equal(0, panel.Palette.BandGroup(Ground));
        Assert.True(panel.JumpTo(2));
        Assert.False(panel.PickerOpen);
        Assert.Equal("shapes", panel.CurrentJob?.Id);
        Assert.Equal(-1, panel.Palette.BandGroup(Ground)); // the next opening starts at the groups again
        Assert.True(panel.JumpTo(7));
        Assert.Equal("area", panel.CurrentJob?.Id);
    }

    // ---- the words ----

    [Fact]
    public void Ground_tools_drop_their_kind_inside_a_group_and_the_centre_names_it()
    {
        Assert.Equal(["Raise", "Dig", "Smooth", "Level", "Paint", "Swap material"], Enumerable.Range(1, 6).Select(i => ShaperPanel.BandLabel(Ground, 0, i)));
        Assert.Equal(["Smooth", "Level", "Raise", "Lower"], Enumerable.Range(1, 4).Select(i => ShaperPanel.BandLabel(Ground, 1, i)));
        for (int g = 0; g < 2; g++)
            for (int i = 1; i < RingBands.Count(Ground, g); i++)
            {
                Assert.Equal("", ShaperPanel.BandWords(Ground, g, i).Caption); // no "Brush" / "Whole area" line under it
                var tile = ToolArcContent.Layout(RingBands.Arc(Ground, g, i), ShaperPanel.BandLabel(Ground, g, i), "", M, 1.4f);
                Assert.Null(tile.CaptionLine);
            }
        // Other groups keep their tools' kind line ("At aim").
        Assert.Equal(ShaperLocale.Get("panel.ring.kind_aimed"), ShaperPanel.BandWords(Shapes, 0, 1).Caption);
        Assert.Equal("Back", ShaperPanel.BandWords(Shapes, 0, 0).Name);
        Assert.Equal(("Solids", "9 tools"), ShaperPanel.BandWords(Shapes, -1, 0));

        using var panel = Panel();
        panel.TabDown(); panel.TabUp();
        panel.PalettePointer(OnSection(Ground).X, OnSection(Ground).Y);
        var area = OnTile(Ground, -1, 1);
        panel.PalettePointer(area.X, area.Y);
        Assert.Equal(("GROUND", "Area"), (panel.CentreNow().Caption, panel.CentreNow().Title));
        panel.Palette.Click(panel.Palette.Hover);
        var raise = OnTile(Ground, 1, 3);
        panel.PalettePointer(raise.X, raise.Y);
        Assert.Equal(("GROUND · AREA", "Raise"), (panel.CentreNow().Caption, panel.CentreNow().Title));
        var back = OnTile(Ground, 1, 0);
        panel.PalettePointer(back.X, back.Y);
        panel.Palette.Click(panel.Palette.Hover);
        var brushes = OnTile(Ground, -1, 0);
        panel.PalettePointer(brushes.X, brushes.Y);
        panel.Palette.Click(panel.Palette.Hover);
        var dig = OnTile(Ground, 0, 2);
        panel.PalettePointer(dig.X, dig.Y);
        Assert.Equal(("GROUND · BRUSHES", "Dig"), (panel.CentreNow().Caption, panel.CentreNow().Title));
        // As laid out in the disc, at every Text size: the caption names the kind, whole ("GROUND · BRUSHES", or "BRUSHES"
        // where the disc has no room for both), and the name is whole.
        foreach (int percent in new[] { 80, 100, 120, 140 })
        {
            ShaperTextScale.Use(() => percent);
            var c = panel.CentreLayoutNow(M);
            Assert.Contains(c.Caption?.Text, new[] { "GROUND · BRUSHES", "BRUSHES" });
            Assert.Equal("Dig", string.Join(' ', c.Title.Select(l => l.Text)));
        }
    }

    [Fact]
    public void Outside_the_ring_tools_keep_their_full_names()
    {
        var toasts = new List<string>();
        using var panel = Panel(toasts: toasts);
        panel.TabDown(); panel.TabUp();
        panel.PalettePointer(OnSection(Ground).X, OnSection(Ground).Y);
        var area = OnTile(Ground, -1, 1);
        panel.PalettePointer(area.X, area.Y);
        panel.Palette.Click(panel.Palette.Hover);
        var raise = OnTile(Ground, 1, 3);
        panel.PalettePointer(raise.X, raise.Y);
        var r = panel.Palette.Click(panel.Palette.Hover);
        Assert.Equal(PaletteOutcome.Pick, r.Outcome);
        // What the ring's pick does with it (Handle → Choose): the toast and the card name the tool in full.
        panel.Choose("ground", ShaperJobs.Ring[Ground].Fan[r.Tile].Id);
        Assert.Contains("Raise area", toasts[^1]);
        Assert.Equal("Raise area", panel.CurrentVariant?.Label);
    }

    [Theory]
    [InlineData("en-us")]
    [InlineData("ko-kr")]
    public void Fill_groups_say_their_tools_are_separate_whole_area_or_part_and_the_words_fit_at_140_percent(string language)
    {
        using var locale = language == "en-us" ? null : ShaperLocale.Scope(JsonLocale.FromFolder(Path.Combine(TuningTests.FindRoot(), "locales"), language));
        var fill = ShaperJobs.Ring[Fill];
        if (language == "en-us")
        {
            Assert.Equal("Separate tools: whole area", fill.RingGroups[0].Summary);
            Assert.Equal("Separate tools: only part", fill.RingGroups[1].Summary);
        }
        foreach (var g in fill.RingGroups)
        {
            Assert.False(string.IsNullOrWhiteSpace(g.Summary));
            Assert.NotEqual(g.SummaryKey, g.Summary); // translated, not the key
            foreach (float ts in new[] { 1f, 1.4f })
            {
                // Over the group, and over each of its tools: the summary whole (never cut) under the caption and name.
                // (Where the disc has no room for all of it, the key's cap and then the section's caption give way first.)
                var over = RingTextLayout.Centre(fill.RingTitle.ToUpperInvariant(), g.Name, g.Summary!, "1", false, ts, M);
                Assert.Equal(g.Name.Replace(" ", ""), string.Concat(over.Title.Select(l => l.Text)).Replace(" ", ""));
                Assert.Equal(g.Summary, string.Join(' ', over.Description.Select(l => l.Text)));
                string caption = ShaperLocale.Get("panel.ring.in_group", fill.RingTitle, g.Name).ToUpperInvariant();
                foreach (var id in g.Tools)
                {
                    var v = fill.Fan.First(x => x.Id == id);
                    // The caption names section and group, or the group alone where the disc has no room for both.
                    var c = RingTextLayout.Centre(caption, v.Label, g.Summary!, "1", false, ts, M, g.Name.ToUpperInvariant());
                    // A name of two lines ("Remove objects" at 140 %) takes the caption's room too.
                    if (ts == 1 || c.Title.Count == 1 || c.Caption is not null) Assert.Contains(c.Caption?.Text, new[] { caption, g.Name.ToUpperInvariant() });
                    Assert.Equal(v.Label.Replace(" ", ""), string.Concat(c.Title.Select(l => l.Text)).Replace(" ", ""));
                    Assert.Equal(g.Summary, string.Join(' ', c.Description.Select(l => l.Text)));
                }
            }
        }
        // And the ring's own centre shows it, over the group tile and over a tool inside the group.
        using var panel = Panel();
        panel.TabDown(); panel.TabUp();
        panel.PalettePointer(OnSection(Fill).X, OnSection(Fill).Y);
        var walls = OnTile(Fill, -1, 1);
        panel.PalettePointer(walls.X, walls.Y);
        Assert.Equal(fill.RingGroups[1].Summary, panel.CentreNow().Description);
        Assert.Equal(fill.RingGroups[1].Summary, WholeAt140(panel));
        panel.Palette.Click(panel.Palette.Hover);
        var floor = OnTile(Fill, 1, 2);
        panel.PalettePointer(floor.X, floor.Y);
        Assert.Equal(fill.RingGroups[1].Summary, panel.CentreNow().Description);
        Assert.Equal(fill.RingGroups[1].Summary, WholeAt140(panel));

        static string WholeAt140(ShaperPanel panel)
        {
            ShaperTextScale.Use(() => 140);
            try { return string.Join(' ', panel.CentreLayoutNow(M).Description.Select(l => l.Text)); }
            finally { ShaperTextScale.Use(null); }
        }
    }

    [Fact]
    public void Mark_area_names_the_ring_slice_in_every_shipped_locale_and_the_card_keeps_Area()
    {
        var area = ShaperJobs.Ring[Area];
        Assert.Equal("Mark area", area.RingTitle);
        Assert.Equal("Area", area.Title);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(TuningTests.FindRoot(), "locales"), "*.json"))
        {
            var texts = JsonLocale.Parse(File.ReadAllText(file));
            Assert.True(texts.TryGetValue("tools.area.ring_name", out var name) && name.Length > 0, $"{Path.GetFileName(file)} has no MARK AREA");
            Assert.NotEqual(texts["tools.area.name"], name);
        }
        using (ShaperLocale.Scope(JsonLocale.FromFolder(Path.Combine(TuningTests.FindRoot(), "locales"), "ko-kr")))
            Assert.Equal("영역 표시", area.RingTitle);
        // On the slice: its own words, upper case; on two lines like COPY & PASTE where one line doesn't fit.
        foreach (float ts in RingTextScaleTests.TextSizes)
        {
            var label = RingTextLayout.Sector(Area, area.RingTitle.ToUpperInvariant(), "7", ts, M, area.RingTwoLines);
            Assert.False(label.Shortened);
            Assert.Equal("MARK AREA", string.Join(' ', label.Title.Select(l => l.Text)));
            var copy = RingTextLayout.Sector(Copy, ShaperJobs.Ring[Copy].RingTitle.ToUpperInvariant(), "6", ts, M);
            Assert.Equal(["MARK", "AREA"], label.Title.Select(l => l.Text));
            Assert.True(copy.Title.Count <= 2);
        }
        using var panel = Panel();
        var (slice, _) = panel.RingTextNow(Area, -1, 0, M);
        Assert.Equal("MARK AREA", string.Join(' ', slice.Title.Select(l => l.Text)));
    }

    [Fact]
    public void Round_column_is_now_Cylinder()
    {
        Assert.Equal("Cylinder", ShaperJobs.Ring[Shapes].Fan.Single(v => v.Id == "shapes.cyl").Label);
        Assert.Equal("Cylinder", ShaperJobs.Ring[Area].Fan.Single(v => v.Id == "area.cylinder").Label);
        Assert.Equal("Cylinder", ShaperLocale.Get("ops.cyl.name"));
        Assert.Equal("That cylinder doesn't fit these sizes.", ShaperLocale.Get("ops.cyl.doesnt_fit"));
        Assert.Equal("Cylinder", new KilnShaper.Ops.CylinderOperation().DisplayName);
        var en = File.ReadAllText(Path.Combine(TuningTests.FindRoot(), "locales", "en.json"));
        Assert.DoesNotContain("Round column", en);
    }

    // ---- no per-frame work ----

    [Fact]
    public void Each_levels_tiles_are_laid_out_once_and_switching_levels_measures_nothing_new()
    {
        int calls = 0;
        (float, float) Counting(string text, float size) { calls++; return M(text, size); }
        ShaperTextScale.Use(() => 140);
        try
        {
            using var panel = Panel();
            foreach (var (s, g) in RingBands.All())
                for (int i = 0; i < RingBands.Count(s, g); i++) panel.RingTextNow(s, g, i, Counting);
            Assert.True(calls > 0);
            calls = 0;
            // Groups → a group → Back → another group, again and again: every tile's words are kept per level.
            for (int round = 0; round < 3; round++)
                foreach (var (s, g) in RingBands.All())
                    for (int i = 0; i < RingBands.Count(s, g); i++) panel.RingTextNow(s, g, i, Counting);
            Assert.Equal(0, calls);
        }
        finally { ShaperTextScale.Use(null); }
    }
}
