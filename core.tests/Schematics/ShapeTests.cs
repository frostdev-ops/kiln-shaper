using KilnShaper.Core.Clipboard;
using KilnShaper.Core.Schematics;
using Xunit;

namespace KilnShaper.Core.Tests.Schematics;

public sealed class ShapeTests
{
    [Fact]
    public void A_shape_survives_its_text_and_a_whole_box_has_none()
    {
        var random = new Random(3);
        foreach (int count in (int[])[1, 7, 8, 9, 5000])
        {
            var bits = new bool[count];
            for (int i = 1; i < count; i++) bits[i] = random.Next(3) > 0;
            string text = SchematicShape.Encode(bits, out bool lost)!;
            Assert.False(lost);
            Assert.Equal(bits, SchematicShape.Decode(text, count));
            Assert.Throws<InvalidDataException>(() => SchematicShape.Decode(text, count + 8));
        }
        Assert.Null(SchematicShape.Encode([true, true], out bool gone));
        Assert.False(gone);
        Assert.Throws<InvalidDataException>(() => SchematicShape.Decode("", 8));
        Assert.Throws<InvalidDataException>(() => SchematicShape.Decode("%", 8));
        Assert.Throws<InvalidDataException>(() => SchematicShape.Decode(new string('A', SchematicShape.MaxChars + 4), 8));
    }

    [Fact]
    public void A_shape_too_intricate_for_a_header_is_reported()
    {
        var random = new Random(3);
        var bits = new bool[SchematicShape.MaxChars * 8];
        for (int i = 0; i < bits.Length; i++) bits[i] = random.Next(2) == 0;
        Assert.Null(SchematicShape.Encode(bits, out bool lost));
        Assert.True(lost);
    }

    [Fact]
    public void A_header_keeps_the_shape_and_refuses_an_overlong_one()
    {
        using var input = SchematicTests.Input();
        using var output = new MemoryStream();
        SchematicHeaders.Write(input, output, new ShaperMetadata { Included = "AQID" });
        output.Position = 0;
        Assert.Equal("AQID", SchematicHeaders.Read(output).Shaper!.Included);
        Assert.Throws<ArgumentException>(() => SchematicHeaders.Write(SchematicTests.Input(), new MemoryStream(),
            new ShaperMetadata { Included = new string('A', SchematicShape.MaxChars + 1) }));
    }

    [Fact]
    public void Former_terrain_is_no_part_of_a_building_without_its_terrain()
    {
        var clip = new CellClipboard(3, 1, 1, [Cell.Of(140, 255), Cell.Of(1, 255), Cell.Of(140, 255)]);
        Assert.True(clip.TryWithoutTerrain(out var filtered, out _));
        Assert.Equal([true, false, true], filtered!.Included.ToArray());
        clip = new CellClipboard(3, 1, 1, [Cell.Of(140, 255), Cell.Air, Cell.Of(140, 255)]);
        Assert.True(clip.TryWithoutTerrain(out filtered, out _));
        Assert.Equal([true, true, true], filtered!.Included.ToArray());
    }

    [Fact]
    public void A_picture_takes_any_number_of_objects()
    {
        var props = Enumerable.Range(0, SchematicThumbnails.MaxMarkers * 2 + 1).Select(i => new ThumbnailProp(i % 8, 1, i % 7)).ToArray();
        var made = SchematicThumbnails.Render(new(8, 1, 8), new ushort[64], new Dictionary<byte, ThumbnailColor>(), props);
        Assert.NotEmpty(made.Png);
    }
}
