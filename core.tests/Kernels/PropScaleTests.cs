using System.Numerics;
using KilnShaper.Core.Clipboard;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Schematics;
using KilnShaper.Core.Selections;
using KilnShaper.Core.Tests.Schematics;
using Xunit;

namespace KilnShaper.Core.Tests.Kernels;

/// <summary>s6-adopt item 4: a prop keeps its size through every clipboard transform and in a Blueprint's header
/// (Kiln 32.17 places props at a size; Kiln's own Blueprint format has no size, so Shaper's header block keeps it).</summary>
public class PropScaleTests
{
    private static readonly Guid Template = Guid.Parse("00000000-0000-0000-0000-000000000007");

    private static CellClipboard Sample(float scale) =>
        new(2, 1, 3, Enumerable.Range(1, 6).Select(i => Cell.Of((byte)i)).ToArray(), [new(Template, new(.25f, .5f, 1.5f), .3, Scale: scale)]);

    [Fact]
    public void A_prop_is_unscaled_unless_it_says_so()
    {
        Assert.Equal(1f, new PropRecord(Template, default).Scale);
    }

    [Fact]
    public void Turns_mirrors_pastes_and_repeats_keep_a_prop_s_size()
    {
        var c = Sample(2.5f);
        Assert.Equal(2.5f, c.Rotate(90).Props[0].Scale);
        foreach (var axis in Enum.GetValues<MirrorAxis>()) Assert.Equal(2.5f, c.Mirror(axis).Props[0].Scale);
        var volume = new CellVolume(new(0, 0, 0, 8, 8, 8), new Cell[512]);
        var paste = ClipboardOperations.Paste(volume, c, new(1, 1, 1), PasteMode.Merge, false);
        Assert.Equal(2.5f, Assert.Single(paste.PropsToPlace).Scale);
        var source = new CellVolume(new(0, 0, 0, 8, 8, 8), new Cell[512]);
        var stack = ClipboardOperations.Stack(source, Selection.Cuboid(new(0, 0, 0, 2, 2, 2)), new CellPos(2, 0, 0), 2,
            [new PropRecord(Template, new(.5f, .5f, .5f), Scale: .5f)], false);
        Assert.All(stack.PropsToPlace, p => Assert.Equal(.5f, p.Scale));
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-1f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void A_size_that_isn_t_a_positive_number_is_refused(float scale) =>
        Assert.Throws<ArgumentException>(() => Sample(scale));

    [Fact]
    public void A_Blueprint_header_keeps_each_scaled_prop_s_size_by_its_place_in_the_list()
    {
        using var input = SchematicTests.Input();
        using var output = new MemoryStream();
        SchematicHeaders.Write(input, output, new ShaperMetadata { PropScales = new Dictionary<int, float> { [0] = 2f } });
        output.Position = 0;
        var read = SchematicHeaders.Read(output).Shaper!;
        Assert.Equal(new KeyValuePair<int, float>(0, 2f), Assert.Single(read.PropScales!));
        // no sizes: the key is left out, as an unscaled Blueprint was before
        using var plain = new MemoryStream();
        SchematicHeaders.Write(SchematicTests.Input(), plain, new ShaperMetadata());
        plain.Position = 0;
        Assert.Null(SchematicHeaders.Read(plain).Shaper!.PropScales);
    }

    [Theory]
    [InlineData("""{ "-1": 2 }""")]
    [InlineData("""{ "x": 2 }""")]
    [InlineData("""{ "0": 0 }""")]
    [InlineData("""{ "0": -2 }""")]
    [InlineData("""[ 2 ]""")]
    public void A_file_with_a_bad_size_is_refused_as_unreadable(string scales)
    {
        var bytes = SchematicTests.WithHeader(h => h["shaper"] = new System.Text.Json.Nodes.JsonObject
        {
            ["propScales"] = System.Text.Json.Nodes.JsonNode.Parse(scales),
        });
        Assert.Throws<InvalidDataException>(() => SchematicHeaders.Read(new MemoryStream(bytes)));
    }

    [Fact]
    public void A_size_for_a_prop_the_file_doesn_t_have_is_refused()
    {
        var header = SchematicHeaders.Read(SchematicTests.Input());
        int props = header.PropCount;
        var bytes = SchematicTests.WithHeader(h => h["shaper"] = new System.Text.Json.Nodes.JsonObject
        {
            ["propScales"] = new System.Text.Json.Nodes.JsonObject { [props.ToString()] = 2 },
        });
        Assert.Throws<InvalidDataException>(() => SchematicHeaders.Read(new MemoryStream(bytes)));
        Assert.Throws<ArgumentException>(() => SchematicHeaders.Write(SchematicTests.Input(), new MemoryStream(),
            new ShaperMetadata { PropScales = new Dictionary<int, float> { [props] = 2f } }));
    }
}
