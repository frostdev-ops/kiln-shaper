using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>1.6.1: Shaper's own Text size (Settings card: "Same as Kiln", 80 %, 100 %, 120 %, 140 %), asked for by HadToRegister
/// so the tool ring can be bigger without making all of Kiln bigger; and the tool tiles' names never shrinking below their
/// size at 100 % (his "the text gets smaller and smaller" in 1.6.0's sub-ring).</summary>
public sealed class ShaperTextSizeSettingTests : IDisposable
{
    private static (float, float) M(string text, float size) => RingTextFont.Measure(text, size);

    public ShaperTextSizeSettingTests() => ShaperTextScale.Use(null);
    public void Dispose() => ShaperTextScale.Use(null);

    [Fact]
    public void The_setting_is_Same_as_Kiln_by_default_and_then_Shaper_reads_Kiln_s_Text_size()
    {
        Assert.Equal(0, new ShaperClientSettings().TextSize);
        Assert.Equal(new[] { 0, 80, 100, 120, 140 }, ShaperTextScale.Steps);
        ShaperTextScale.Use(() => new ShaperClientSettings().TextSize);
        Assert.Equal(0, ShaperTextScale.OwnPercent);
        Assert.Equal(ShaperTextScale.KilnScale, ShaperTextScale.Current); // 1 in the host tests (no game look)
        Assert.Equal(1, ShaperTextScale.Current);
    }

    [Fact]
    public void A_Shaper_step_overrides_Kiln_s_Text_size_for_Shaper_and_Same_as_Kiln_gives_it_back()
    {
        int saved = 0;
        ShaperTextScale.Use(() => saved);
        foreach (int step in new[] { 80, 100, 120, 140 })
        {
            saved = step;
            Assert.Equal(step, ShaperTextScale.OwnPercent);
            Assert.Equal(step / 100f, ShaperTextScale.Current, 4);
            Assert.Equal(Math.Max(1, step / 100f), ShaperTextScale.Grow(ShaperTextScale.Current), 4);
        }
        saved = 0;
        Assert.Equal(ShaperTextScale.KilnScale, ShaperTextScale.Current);
        // A hand-edited file snaps to a step; nothing above 0 is "Same as Kiln".
        Assert.Equal(0, ShaperTextScale.Percent(-5));
        Assert.Equal(80, ShaperTextScale.Percent(50));
        Assert.Equal(120, ShaperTextScale.Percent(110));
        Assert.Equal(100, ShaperTextScale.Percent(104));
        Assert.Equal(140, ShaperTextScale.Percent(500));
        // The kit helpers (every card's explicit sizes and grown rows) go through the same reading.
        string seam = File.ReadAllText(Path.Combine(TuningTests.FindRoot(), "src/Client/ShaperTextScale.cs"));
        Assert.Contains("public static float Sz(UiKit k, float units) => units * Of(k);", seam);
        foreach (string file in Directory.EnumerateFiles(Path.Combine(TuningTests.FindRoot(), "src"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.EndsWith("ShaperTextScale.cs", StringComparison.Ordinal)) continue;
            string code = string.Join('\n', File.ReadLines(file).Where(l => !l.TrimStart().StartsWith("///", StringComparison.Ordinal)));
            Assert.DoesNotContain(".TextGrow", code);
            Assert.DoesNotContain("Tokens.TextScale", code);
        }
    }

    [Fact]
    public void A_pick_applies_at_once_and_gives_way_to_the_settings_file_once_it_says_the_same()
    {
        int saved = 0;
        ShaperTextScale.Use(() => saved);
        ShaperTextScale.Choose(140);
        Assert.Equal(1.4f, ShaperTextScale.Current, 4); // before Kiln's tick thread wrote the file
        saved = 140;
        Assert.Equal(140, ShaperTextScale.OwnPercent);
        saved = 100; // the file changed afterwards (by hand, or another pick): the file wins
        Assert.Equal(100, ShaperTextScale.OwnPercent);
        ShaperTextScale.Choose(0);
        Assert.Equal(0, ShaperTextScale.OwnPercent);
    }

    [Fact]
    public void The_setting_is_saved_in_the_client_settings_file()
    {
        using var kiln = new Kiln.TestKit.KilnHarness();
        kiln.Run(() =>
        {
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "text-size-test");
            Assert.True(ShaperTextScale.Save(config, 140, out var error), error);
            Assert.Equal(140, config.Value.TextSize);
            Assert.Contains(ShaperTextScale.SettingKey, File.ReadAllText(config.FilePath));
            Assert.True(ShaperTextScale.Save(config, 110, out error), error); // snapped to a step
            Assert.Equal(120, config.Value.TextSize);
            Assert.True(ShaperTextScale.Save(config, 0, out error), error);
            Assert.Equal(0, config.Value.TextSize);
            Assert.False(ShaperTextScale.Save(null, 100, out error));
            Assert.NotEmpty(error);
        });
    }

    [Fact]
    public void An_old_settings_file_is_Same_as_Kiln_and_a_hand_edited_value_snaps_to_a_step()
    {
        var range = typeof(ShaperClientSettings).GetProperty(nameof(ShaperClientSettings.TextSize))!
            .GetCustomAttributes(typeof(RangeAttribute), false).Cast<RangeAttribute>().Single();
        // Kiln's own settings form moves in the setting's steps (20 to 60 read as 80%).
        Assert.Equal(0.0, range.Min);
        Assert.Equal(140.0, range.Max);
        Assert.Equal(20.0, range.Step);
        using var kiln = new Kiln.TestKit.KilnHarness();
        kiln.Run(() =>
        {
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "text-size-file");
            Assert.True(ShaperTextScale.Save(config, 120, out var error), error);
            string written = File.ReadAllText(config.FilePath);
            var entry = new System.Text.RegularExpressions.Regex("\"textSize\"\\s*:\\s*120");
            Assert.Matches(entry, written);
            // A file from before 1.6.1 has no textSize: the default, "Same as Kiln".
            string before = string.Join('\n', written.Split('\n').Where(l => !l.Contains("\"textSize\"", StringComparison.Ordinal)));
            var hud = new System.Text.RegularExpressions.Regex("\"showHud\"\\s*:\\s*true");
            Assert.Matches(hud, before);
            before = hud.Replace(before, "\"showHud\": false");
            string oldPath = config.FilePath.Replace("text-size-file", "text-size-old", StringComparison.Ordinal);
            File.WriteAllText(oldPath, before);
            var old = Config.Register<ShaperClientSettings>(ConfigKind.Client, "text-size-old");
            Assert.False(old.Value.ShowHud); // the old file was read
            Assert.Equal(0, old.Value.TextSize);
            ShaperTextScale.Use(() => old.Value.TextSize);
            Assert.Equal(0, ShaperTextScale.OwnPercent);
            Assert.Equal(ShaperTextScale.KilnScale, ShaperTextScale.Current);
            // Hand-edited while the game runs: Kiln reads the file again and Shaper follows, snapped to a step.
            File.WriteAllText(config.FilePath, entry.Replace(written, "\"textSize\": 110"));
            config.Reload();
            Assert.Equal(110, config.Value.TextSize);
            ShaperTextScale.Use(() => config.Value.TextSize);
            Assert.Equal(120, ShaperTextScale.OwnPercent);
            Assert.Equal(1.2f, ShaperTextScale.Current, 4);
        });
    }

    [Fact]
    public void The_Settings_card_pick_applies_now_and_is_saved_on_the_tick()
    {
        using var kiln = new Kiln.TestKit.KilnHarness();
        kiln.Run(() =>
        {
            // Named like the mod's own (kiln-shaper-client.json), which the panel looks up.
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "kiln-shaper");
            ShaperTextScale.Use(() => config.Value.TextSize);
            using var panel = new ShaperPanel(new PanelSessionTests.Session());
            panel.SetTextSize(140);
            Assert.Equal(1.4f, ShaperTextScale.Current, 4);
            panel.Tick();
            Assert.Equal(140, config.Value.TextSize);
            panel.SetTextSize(0);
            panel.Tick();
            Assert.Equal(0, config.Value.TextSize);
            Assert.Equal(ShaperTextScale.KilnScale, ShaperTextScale.Current);
        });
        // The picker: a chip per step on the Settings card's first page, labelled from en.json.
        string tab = File.ReadAllText(Path.Combine(TuningTests.FindRoot(), "src/Panel/ShaperPanel.Tools.Settings.cs"));
        Assert.Contains("DrawTextSize(ui, k, text, column);", tab);
        Assert.Equal("Same as Kiln", ShaperLocale.Get("panel.settings.text_same"));
        Assert.Equal("140%", ShaperLocale.Get("panel.settings.text_step", 140));
    }

    [Fact]
    public void Changing_the_setting_with_the_ring_open_lays_the_ring_out_again_and_a_steady_ring_measures_nothing()
    {
        int saved = 0, calls = 0;
        (float, float) Counting(string text, float size) { calls++; return M(text, size); }
        ShaperTextScale.Use(() => saved);
        using var panel = new ShaperPanel(new PanelSessionTests.Session());
        // Shapes → Solids, its fourth tool (Cylinder).
        var at100 = panel.RingTextNow(1, 0, 4, Counting);
        Assert.Equal(ToolArcContent.NameText, at100.Tile.NameSize, 3);
        Assert.Equal(RingTextLayout.SectorTitle, at100.Label.Title[0].Size, 3);
        calls = 0;
        panel.RingTextNow(1, 0, 4, Counting);
        Assert.Equal(0, calls); // the same Text size: the cached words, nothing measured
        saved = 140;
        var at140 = panel.RingTextNow(1, 0, 4, Counting);
        Assert.True(calls > 0);
        Assert.Equal(ToolArcContent.NameSizeAt(1.4f), at140.Tile.NameSize, 3);
        Assert.Equal(RingTextLayout.SectorTitleAt(1.4f), at140.Label.Title[0].Size, 3);
        saved = 0;
        Assert.Equal(ToolArcContent.NameText, panel.RingTextNow(1, 0, 4, Counting).Tile.NameSize, 3);
    }

    [Fact]
    public void The_ring_and_HUD_stay_inside_and_apart_with_Shaper_at_140_while_Kiln_is_at_100()
    {
        Assert.Equal(1, ShaperTextScale.KilnScale);
        ShaperTextScale.Use(() => 140);
        float ts = ShaperTextScale.Current;
        Assert.Equal(1.4f, ts, 4);
        RingTextScaleTests.StayOnScreenAndApart(ts);
        foreach (var (box, size, unit, where) in RingTextScaleTests.RingText(ts))
            Assert.True(Math.Abs(size - unit * ts) < .01f, $"{where}: drawn at {size}, not {unit} × {ts}");
    }

    /// <summary>HadToRegister, 12-21: in 1.6.0's sub-ring "the text gets smaller and smaller" (a long name shrank to fit its
    /// tile). Now a settled tile's name is never drawn below its size: at 100 % (Kiln's, or Shaper's own) every tile's name in
    /// every band (1.7.0: each section's tools, groups, and each group's Back and tools) is NameText units, in English and
    /// Korean, and whole; a long name takes two lines or READY's row instead.</summary>
    [Theory]
    [InlineData("en-us")]
    [InlineData("ko-kr")]
    public void At_100_percent_no_tool_name_in_any_section_is_drawn_smaller_than_its_size(string language)
    {
        using var locale = language == "en-us" ? null : ShaperLocale.Scope(JsonLocale.FromFolder(Path.Combine(TuningTests.FindRoot(), "locales"), language));
        int tiles = 0;
        foreach (Func<int>? setting in new Func<int>?[] { null, () => 100 })
        {
            ShaperTextScale.Use(setting);
            Assert.Equal(1, ShaperTextScale.Current);
            // The ring's own path (Text size read as DrawRing reads it, its tile cache, its kind captions), not a copy of it.
            using var panel = new ShaperPanel(new PanelSessionTests.Session());
            foreach (var (s, g) in RingBands.All())
            {
                var j = ShaperJobs.Ring[s];
                for (int i = 0; i < RingBands.Count(s, g); i++)
                {
                    string name = ShaperPanel.BandLabel(s, g, i);
                    var tile = panel.RingTextNow(s, g, i, M).Tile;
                    Assert.Equal(ToolArcContent.NameText, tile.NameSize, 3);
                    Assert.NotEmpty(tile.NameLines);
                    Assert.All(tile.NameLines, l => Assert.Equal(ToolArcContent.NameText, l.Size, 3));
                    Assert.False(tile.Shortened, $"{language} {j.Id}: {name} is cut at 100 %");
                    // Whole: the drawn lines put back together are the tile's full name.
                    Assert.Equal(name.Replace(" ", "", StringComparison.Ordinal),
                        string.Concat(tile.NameLines.Select(l => l.Text)).Replace(" ", "", StringComparison.Ordinal));
                    tiles++;
                }
            }
        }
        Assert.True(tiles >= 2 * 50, $"only {tiles} tiles checked");
    }
}
