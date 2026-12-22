using KilnShaper.Panel;
using KilnShaper.Selections;
using KilnShaper.Tuning;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>The panel's names made from keys at run time (a job's tools.&lt;id&gt;.name, a tile's tools.&lt;job&gt;.variants.&lt;id&gt;,
/// a shape's units.shape.&lt;id&gt;, a group's tuning.tiers.&lt;tier&gt;): the guard tests only check their globs, so every one
/// is read here and must be a text of en.json, not the key coming back.</summary>
public sealed class PanelLocaleTests
{
    private static Dictionary<string, string> English =>
        JsonLocale.Parse(File.ReadAllText(Path.Combine(TuningTests.FindRoot(), "locales", "en.json")));

    private static void Named(string text, string what) =>
        Assert.True(text.Length > 0 && !English.ContainsKey(text) && !text.StartsWith("tools.", StringComparison.Ordinal) &&
            !text.StartsWith("units.", StringComparison.Ordinal) && !text.StartsWith("tuning.", StringComparison.Ordinal), $"{what}: \"{text}\" is a key, not a text");

    [Fact]
    public void Every_job_tile_and_shape_has_its_words_in_en_json()
    {
        foreach (var job in ShaperJobs.Ring.Concat(ShaperJobs.Pills))
        {
            Named(job.Title, job.Id + " title");
            Named(job.Caption, job.Id + " caption");
            Named(job.Description, job.Id + " summary");
            if (job.KindLine.Length > 0) Named(job.KindLine, job.Id + " kind line");
            foreach (var v in job.Variants) Named(v.Label, v.Id);
        }
        foreach (var shape in ShapeChoices.All) Named(shape.Name, shape.NameKey);
        foreach (var shape in Enum.GetValues<SelectionShape>())
        {
            Named(SelectionFactory.ShapeName(shape), shape + " name");
            Named(SelectionFactory.ShapeWordIn(null, shape), shape + " word");
        }
        foreach (var slot in new EmptyPanelSlot[] { new PropsPanelSlot(), new ChestsPanelSlot(), new ZonesPanelSlot(), new TuningPanelSlot() })
            Named(slot.Title, slot.GetType().Name);
    }

    [Fact]
    public void English_names_are_the_ones_players_knew()
    {
        Assert.Equal("Fill & replace", ShaperJobs.ById("fill")!.Title);
        Assert.Equal("Yours · This server · Crucible", ShaperJobs.ById("blueprints")!.Caption);
        Assert.Equal("World admin", ShaperJobs.ById("zones")!.Caption);
        Assert.Equal("Swap material", ShaperJobs.ById("ground")!.Variants.First(v => v.Id == "ground.replace").Label);
        Assert.Equal("Level area", ShaperJobs.ById("ground")!.Variants.First(v => v.Id == "ground.area.flatten").Label);
        Assert.Equal("Round floor", ShapeChoices.All[^1].Name);
        Assert.Equal("Box", SelectionFactory.ShapeNameIn(ShaperLocale.English, SelectionShape.Cuboid));
        Assert.Equal("Edit", new JobVariant("x", "", "x", JobKind.Area, "more") { Text = "Edit" }.Label);
    }

    [Fact]
    public void Every_tuning_group_has_a_name_and_a_word()
    {
        foreach (var tier in TuningFields.Tiers)
        {
            Assert.True(English.ContainsKey("tuning.tiers." + tier), tier);
            Assert.True(English.ContainsKey("tuning.tier_words." + tier), tier);
        }
        Assert.Equal("admin", TuningPanelTab.TierWord("admin"));
    }
}
