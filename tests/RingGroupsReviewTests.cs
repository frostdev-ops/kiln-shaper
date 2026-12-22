using System.Text.RegularExpressions;
using KilnShaper.Client;
using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>ring-groups review (1.7.0): the centre's description reads whole everywhere and says the most specific thing it
/// knows (a group's own summary inside the group); a fast real pick right after a group opened is not taken for a double
/// click; the wheel's first step into an open group lands on a tool; the players' pictures carry no version.</summary>
public sealed class RingGroupsReviewTests : IDisposable
{
    public RingGroupsReviewTests() => ShaperTextScale.Use(null);
    public void Dispose() => ShaperTextScale.Use(null);

    private const int Fill = 0, Shapes = 1, Ground = 2;
    private static (float, float) M(string text, float size) => RingTextFont.Measure(text, size);
    private static (float X, float Y) OnSection(int sector) => PaletteGeometry.Point(180, PaletteGeometry.SectorDegrees(sector));
    private static (float X, float Y) OnTile(int sector, int group, int tile) =>
        PaletteGeometry.Point(PaletteGeometry.ToolRadius, RingBands.Arc(sector, group, tile).CentreDegrees);
    private static ShaperPanel Panel(Func<long>? clock = null) =>
        new(new PanelSessionTests.Session()) { Clock = clock ?? (() => 1000), EscapeToast = _ => { } };

    private static IDisposable? Language(string language) => language == "en-us" ? null
        : ShaperLocale.Scope(JsonLocale.FromFolder(Path.Combine(TuningTests.FindRoot(), "locales"), language));

    // Words compared without the spaces a wrap drops (Korean breaks after "·" too).
    private static string Bare(string s) => s.Replace(" ", "");

    /// <summary>Every centre the ring can show: nothing pointed at, each section's slice, and every tile of every band level
    /// (a section's tools, its groups, an open group's Back and tools), each as (where, caption, title, description) and
    /// laid out at the panel's Text size now.</summary>
    private static IEnumerable<(string Where, (string Caption, string Title, string Description) Words, CentreLayout Layout)> EveryCentre()
    {
        var all = new List<(string, (string, string, string), CentreLayout)>();
        using (var idle = Panel())
        {
            idle.TabDown(); idle.TabUp();
            all.Add(("nothing", idle.CentreNow(), idle.CentreLayoutNow(M)));
        }
        foreach (var (s, g) in RingBands.All().Concat(Enumerable.Range(0, 8).Where(s => RingBands.Count(s, -1) == 0).Select(s => (s, -1))))
        {
            using var panel = Panel();
            panel.TabDown(); panel.TabUp();
            panel.PalettePointer(OnSection(s).X, OnSection(s).Y);
            if (g < 0) all.Add(($"section {s}", panel.CentreNow(), panel.CentreLayoutNow(M)));
            if (g >= 0)
            {
                var group = OnTile(s, -1, g);
                panel.PalettePointer(group.X, group.Y);
                Assert.Equal(PaletteOutcome.OpenGroup, panel.Palette.Click(panel.Palette.Hover).Outcome);
            }
            for (int i = 0; i < RingBands.Count(s, g); i++)
            {
                var at = OnTile(s, g, i);
                panel.PalettePointer(at.X, at.Y);
                Assert.Equal(new PaletteHover(s, i), panel.Palette.Hover);
                all.Add(($"section {s} level {g} tile {i}", panel.CentreNow(), panel.CentreLayoutNow(M)));
            }
        }
        return all;
    }

    [Theory]
    [InlineData("en-us")]
    [InlineData("ko-kr")]
    public void No_centre_description_is_cut_in_any_section_group_or_tool_at_any_Text_size(string language)
    {
        using var locale = Language(language);
        var cut = new List<string>();
        foreach (int percent in new[] { 80, 100, 120, 140 })
        {
            ShaperTextScale.Use(() => percent);
            foreach (var (where, words, layout) in EveryCentre())
            {
                string shown = string.Concat(layout.Description.Select(l => l.Text));
                if (Bare(shown) != Bare(words.Description) || shown.Contains(RingWords.Ellipsis))
                    cut.Add($"{percent}% {where}: \"{words.Description}\" shown as \"{string.Join(" / ", layout.Description.Select(l => l.Text))}\"");
                // The name is never cut either, and a caption, when shown, is the whole one or its short form.
                Assert.Equal(Bare(words.Title), Bare(string.Concat(layout.Title.Select(l => l.Text))));
                if (layout.Caption is { } c) Assert.DoesNotContain(RingWords.Ellipsis, c.Text);
            }
        }
        Assert.True(cut.Count == 0, string.Join("\n", cut));
    }

    [Theory]
    [InlineData("en-us")]
    [InlineData("ko-kr")]
    public void Inside_a_group_the_name_alone_says_the_tool_at_every_Text_size(string language)
    {
        using var locale = Language(language);
        foreach (int percent in new[] { 80, 100, 120, 140 })
        {
            ShaperTextScale.Use(() => percent);
            foreach (var (where, words, layout) in EveryCentre().Where(c => c.Where.Contains("level 0") || c.Where.Contains("level 1")))
            {
                if (words.Title == ShaperLocale.Get("panel.ring.back")) continue;
                Assert.True(layout.Caption is null, $"{percent}% {where}: \"{layout.Caption?.Text}\" is the lit slice again");
                Assert.Equal(Bare(words.Title), Bare(string.Concat(layout.Title.Select(l => l.Text))));
            }
        }
    }

    [Fact]
    public void A_group_says_its_own_summary_and_each_of_its_tools_what_that_tool_does()
    {
        foreach (int s in new[] { Fill, Shapes, Ground })
        {
            var job = ShaperJobs.Ring[s];
            for (int g = 0; g < job.RingGroups.Count; g++)
            {
                var group = job.RingGroups[g];
                Assert.False(string.IsNullOrWhiteSpace(group.Summary), $"{job.Id}.{group.Id} has no summary");
                Assert.NotEqual(job.Description, group.Summary);
                using var panel = Panel();
                panel.TabDown(); panel.TabUp();
                panel.PalettePointer(OnSection(s).X, OnSection(s).Y);
                var at = OnTile(s, -1, g);
                panel.PalettePointer(at.X, at.Y);
                Assert.Equal(group.Summary, panel.CentreNow().Description);
                panel.Palette.Click(panel.Palette.Hover);
                for (int i = 1; i < RingBands.Count(s, g); i++)
                {
                    var tool = OnTile(s, g, i);
                    panel.PalettePointer(tool.X, tool.Y);
                    Assert.Equal(ShaperPanel.Does(job.Fan[RingBands.Tile(s, g, i).Index]), panel.CentreNow().Description);
                }
            }
        }
        using (var panel = Panel())
        {
            panel.TabDown(); panel.TabUp();
            panel.PalettePointer(OnSection(6).X, OnSection(6).Y); // MARK AREA: its clicks, not the card's sentence
            Assert.Equal(("", "Mark area", "Choose the shape your two clicks mark."), panel.CentreNow());
            var box = OnTile(6, -1, 0);
            panel.PalettePointer(box.X, box.Y);
            Assert.Equal("AREA SHAPE", panel.CentreNow().Caption); // was ACTION
        }
        Assert.Equal("Takes the height where you press.", ShaperPanel.Does(ShaperJobs.Ring[Ground].Fan.First(v => v.Id == "ground.flatten")));
        // The owner's example: Ground → Area → Raise no longer says "Raise, dig, smooth or paint the ground."
        Assert.Equal("Change the whole marked area.", ShaperJobs.Ring[Ground].RingGroups[1].Summary);
        Assert.Equal("Shape or paint where you aim.", ShaperJobs.Ring[Ground].RingGroups[0].Summary);
    }

    [Fact]
    public void A_fast_real_pick_after_a_group_opened_is_not_taken_for_a_double_click()
    {
        long now = 1000;
        using var panel = Panel(() => now);
        panel.TabDown(); panel.TabUp();
        var l = new ShaperUiLayout(1920, 1080, ShaperHints.Scale(1920, 1080), ShaperTextScale.Current);
        System.Numerics.Vector2 Px((float X, float Y) p) => new(l.CentreX + p.X * l.Unit, l.CentreY + p.Y * l.Unit);
        panel.RingPointerInput(1920, 1080, Px((0, 0)), false);
        panel.RingPointerInput(1920, 1080, Px(OnSection(Ground)), false);
        panel.RingPointerInput(1920, 1080, Px(OnTile(Ground, -1, 0)), false);
        panel.RingPointerInput(1920, 1080, Px(OnTile(Ground, -1, 0)), true);   // opens Brushes
        Assert.Equal(0, panel.Palette.BandGroup(Ground));
        // 150 ms later, the pointer moved on to Swap material and clicked it: a real pick, not a double click's second press.
        now += 150;
        Assert.True(System.Numerics.Vector2.Distance(Px(OnTile(Ground, -1, 0)), Px(OnTile(Ground, 0, 6))) > 20);
        panel.RingPointerInput(1920, 1080, Px(OnTile(Ground, 0, 6)), false);
        panel.RingPointerInput(1920, 1080, Px(OnTile(Ground, 0, 6)), true);
        Assert.False(panel.PickerOpen);
        Assert.Equal("Swap material", panel.ArmedTool?.Name);
    }

    [Fact]
    public void The_wheels_first_step_into_an_open_group_lands_on_its_first_tool_and_Back_is_one_step_back()
    {
        using var panel = Panel();
        panel.TabDown(); panel.TabUp();
        panel.PalettePointer(OnSection(Ground).X, OnSection(Ground).Y);
        var area = OnTile(Ground, -1, 1);
        panel.PalettePointer(area.X, area.Y);
        panel.Palette.Click(panel.Palette.Hover);
        panel.PalettePointer(OnSection(Ground).X, OnSection(Ground).Y);
        Assert.Equal(new PaletteHover(Ground, -1), panel.Palette.Hover);
        Assert.True(panel.StepBand(1));
        Assert.Equal(new BandTile(BandTileKind.Tool, RingBands.Tools(Ground, 1)[0]), RingBands.Tile(Ground, 1, panel.Palette.Hover.Tile));
        Assert.True(panel.StepBand(-1));
        Assert.Equal(BandTileKind.Back, RingBands.Tile(Ground, 1, panel.Palette.Hover.Tile).Kind);
        // From nothing, back: the last tool. A band without Back (the groups, an ungrouped job's tools) starts at its first tile.
        panel.PalettePointer(OnSection(Ground).X, OnSection(Ground).Y);
        Assert.True(panel.StepBand(-1));
        Assert.Equal(RingBands.Count(Ground, 1) - 1, panel.Palette.Hover.Tile);
        Assert.Equal(0, RingBands.Step(Ground, -1, -1, 1));
        Assert.Equal(0, RingBands.Step(5, -1, -1, 1));
    }

    [Fact]
    public void The_players_pictures_carry_no_version_number()
    {
        string label = RingTextPicturesTests.GroupsPictureLabel("Ground → Area open, Raise pointed at", 1.4f, 1920, 1080);
        Assert.DoesNotMatch(new Regex(@"\d+\.\d+\.\d+"), label);
        Assert.Contains("Text size 140", label);
    }
}
