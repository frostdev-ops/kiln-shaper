using Kiln;
using KilnShaper.Core.Ops;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Server;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>PLAY-12: a tool has one name. What the ring and the card call it, the answer, the undo entry and History call it too.
/// "Solid box" was "Masonry" in History, "Clear" was "Dig out", and the Delete key made a "Fill".</summary>
public sealed class ToolNamesTests
{
    private static readonly string[] Languages = ["en", "ko"];

    // Marking an area, Undo and Redo make no undo entry of their own.
    public static TheoryData<string> Tiles() =>
        new(ShaperJobs.Ring.SelectMany(j => j.Variants).Where(v => v.Op is not ("sel" or "undo" or "redo")).Select(v => v.Id));

    private static JobVariant Tile(string id) => ShaperJobs.Ring.SelectMany(j => j.Variants).Single(v => v.Id == id);

    private static ShaperArgs Args(PanelDraft draft)
    {
        var args = new ShaperArgs();
        foreach (var (key, value) in draft.Parameters ?? new Dictionary<string, string>()) args.Set(key, value);
        return args;
    }

    private static string Name(ClipboardFixture f, string op, ShaperArgs args, string language)
    {
        Assert.True(f.Services.Registry.TryGet(op, out var found));
        return found.NameFor(new(1, op, null, args, RequestFlags.None, 1), language);
    }

    [Theory, MemberData(nameof(Tiles))]
    public void Every_ring_tool_is_called_by_its_tiles_name_in_undo_and_history(string id)
    {
        var tile = Tile(id);
        using var panel = new ShaperPanel(new PanelSessionTests.Session());
        panel.SetMaterials([new(9, "Stone Block", "Blocks", new(77), new(1, 2, 3, 4))]);
        panel.SetMaterial(9);
        var draft = panel.DraftFor(tile);
        var f = new ClipboardFixture();
        foreach (string language in Languages)
            Assert.Equal(ShaperLocale.In(language, tile.LabelKey), Name(f, draft.Operation, Args(draft), language));
    }

    [Fact]
    public void Water_counts_its_columns_after_the_tools_name()
    {
        // Agreed exceptions: Fill with the material Water is "Water: 12 columns", Replace with it "Replace with water: …".
        foreach (string language in Languages)
        {
            Assert.StartsWith(ShaperLocale.In(language, Tile("fill.drain").LabelKey) + ":", ShaperLocale.In(language, "water.label.drain", 12));
            Assert.StartsWith(ShaperLocale.In(language, "water.label.water", "").Trim(' ', ':'), ShaperLocale.In(language, "water.label.water", 12));
        }
        Assert.Equal("Water: 12", ShaperLocale.In("en", "water.label.water", 12));
        Assert.StartsWith("Replace with water", ShaperLocale.In("en", "water.label.replace", 12));
    }

    [Theory]
    [InlineData("set", "#0", "air")]
    [InlineData("set", "#0", "0")]
    [InlineData("set", "#0", "air,air")]
    [InlineData("set", "material", "0")]     // the Delete key
    [InlineData("set", "pattern", "air:3")]
    [InlineData("smooth", "fragments", "1")] // Clear floating bits, a tool of its own on the card
    [InlineData("masonry", "#1", "roundroom")]
    [InlineData("masonry", "#1", "round")]
    [InlineData("masonry", "kind", "RoundSolid")]
    [InlineData("masonry", "kind", "nonsense")]
    [InlineData("set", "#0", "5,air")]       // some of it stays
    [InlineData("set", "#0", "")]
    [InlineData("brush", "kind", "nonsense")]
    public void The_same_work_asked_for_in_other_words_has_the_same_name(string op, string key, string value)
    {
        string expected = (op, value) switch
        {
            ("set", "5,air" or "") => "Fill",
            ("set", _) => "Clear",
            ("smooth", _) => "Clear floating bits",
            ("masonry", "nonsense") => "Masonry",
            ("masonry", _) => "Solid round",
            _ => "Shaper Brush",
        };
        string name = Name(new(), op, new ShaperArgs().Set(key, value), "en");
        if (op == "brush") Assert.DoesNotContain(name, new[] { "Raise", "Dig", "Smooth", "Level", "Paint", "Swap material" });
        else Assert.Equal(expected, name);
    }

    [Theory]
    [InlineData("Solid box", "masonry", "9")]
    [InlineData("Four walls", "masonry", "9", "walls")]
    [InlineData("Solid round", "masonry", "9", "round")]
    [InlineData("Clear", "set", "air")]
    [InlineData("Clear", "excavate")]
    [InlineData("Level area", "flatten")]
    [InlineData("Lower area", "lower", "1")]
    [InlineData("Top layer", "overlay", "9")]
    public async Task The_answer_the_undo_entry_and_undo_itself_use_that_name(string name, string op, params string[] words)
    {
        var f = new ClipboardFixture();
        f.World.DirectCells = true; // the fakes from audit-upkeep on are always so: this line goes with them
        f.World.PatchCells = f.World.ReadsInPlace = f.World.OccupancyFromVoxel = true;
        f.World.CellHistory = new Fakes.FakeCellHistory(f.World);
        for (int x = 0; x < 8; x++) for (int z = 0; z < 8; z++) for (int y = 0; y < (x < 4 ? 6 : 3); y++) f.World.Cells[new(x, y, z)] = Voxel.Of(5);
        await f.Select(0, 0, 0, 7, 7, 7);
        Assert.StartsWith(name + " would", (await f.RunFlags(op, RequestFlags.Preview, words)).Text);
        var done = await f.Run(op, words);
        Assert.True(done.Ok, done.Text);
        Assert.StartsWith(name + ":", done.Text);
        Assert.Equal(name, done.Data!.Get(HistoryLabels.NameKey));
        string undone = (await f.Run("undo")).Text;
        Assert.StartsWith($"Undid {name}", undone);
    }

    [Fact]
    public void The_panels_own_history_row_takes_the_name_from_the_answer()
    {
        foreach (var (data, expected) in new[] { (new ShaperArgs().Set(HistoryLabels.NameKey, "Solid box"), "Solid box"), (new ShaperArgs(), "Fill") }) // an older server says none
        {
            var session = new PanelSessionTests.Session();
            using var panel = new ShaperPanel(session);
            panel.SetGrid(.5, default);
            Assert.True(panel.Stage(new("set", true, 42)));
            session.Answer(session.Sent[^1].Id); panel.Tick();
            Assert.True(panel.Apply());
            session.Answer(session.Sent[^1].Id, data: data); panel.Tick();
            Assert.Equal(expected, Assert.Single(panel.History.Entries).Name);
        }
    }

    [Fact]
    public void Solid_round_was_Round_room_and_is_still_found_under_its_old_words()
    {
        foreach (string word in new[] { "round", "roundroom", "RoundSolid", "roundsolid" }) Assert.Equal(MasonryKind.RoundSolid, MasonryOperation.Kind(word));
        using var panel = new ShaperPanel(new PanelSessionTests.Session());
        Assert.True(panel.Choose("shapes", "shapes.masonry.RoundSolid")); // what a saved tool says
        Assert.Equal("Solid round", panel.CurrentVariant!.Label);
        Assert.Equal("RoundSolid", panel.DraftFor(panel.CurrentVariant).Parameters!["kind"]);
        Assert.DoesNotContain(ShaperJobs.Ring.SelectMany(j => j.Variants), v => v.Label == "Round room");
    }
}
