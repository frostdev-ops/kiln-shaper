using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using KilnShaper.Core.Schematics;
using Xunit;

namespace KilnShaper.Core.Tests.Schematics;

public sealed class SchematicTests
{
    internal static string Fixtures => Path.Combine(Path.GetDirectoryName(SourceFile())!, "Fixtures");
    private static string SourceFile([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
    internal static byte[] Fixture => File.ReadAllBytes(Path.Combine(Fixtures, "kiln-save.kschem"));
    internal static MemoryStream Input() => new(Fixture);
    internal static JsonObject Json(byte[] bytes) => JsonNode.Parse(bytes.AsSpan(16, (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12))))!.AsObject();

    [Theory]
    [InlineData("kiln-save.kschem")]
    [InlineData("kiln-bytes.kschem")]
    [InlineData("kiln-write.kschem")]
    public void KilnWrittenFilesRoundTripWithOwnFieldsAndPackedBytesIntact(string file)
    {
        var bytes = File.ReadAllBytes(Path.Combine(Fixtures, file));
        using var input = new MemoryStream(bytes);
        var original = SchematicHeaders.Read(input);
        Assert.Equal("Riverside hut", original.Name);
        Assert.Equal(new SchematicSize(3, 2, 2), original.Size);
        Assert.Equal(12, original.CellCount);
        Assert.Equal(1, original.PropCount);
        Assert.Null(original.Shaper);
        var metadata = new ShaperMetadata
        {
            Tags = ["house", "雪"], Author = "Builder", Created = DateTimeOffset.Parse("2026-12-03T23:00:00Z"),
            CellCount = 12, PropCount = 1, ThumbnailReference = "thumb.png", ThumbnailPng = [137, 80, 78, 71, 13, 10, 26, 10]
        };
        using var output = new MemoryStream();
        input.Position = 0;
        SchematicHeaders.Write(input, output, metadata);
        var rewritten = output.ToArray();
        var before = Json(bytes);
        var after = Json(rewritten);
        after.Remove("shaper");
        Assert.True(JsonNode.DeepEquals(before, after));
        Assert.Equal(bytes.AsSpan(16 + (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12))).ToArray(),
            rewritten.AsSpan(16 + (int)BinaryPrimitives.ReadUInt32LittleEndian(rewritten.AsSpan(12))).ToArray());
        output.Position = 0;
        var read = SchematicHeaders.Read(output).Shaper!;
        Assert.Equal(metadata.Tags, read.Tags);
        Assert.Equal(metadata.ThumbnailPng, read.ThumbnailPng);
        Assert.Equal(metadata.ThumbnailReference, read.ThumbnailReference);
        Assert.Equal(metadata.Created, read.Created);
        Assert.Equal(metadata.CellCount, read.CellCount);
        Assert.Equal(metadata.PropCount, read.PropCount);
        Assert.Equal(metadata.Author, read.Author);
    }

    [Fact]
    public void UpdatingMetadataRetainsOtherExtensions()
    {
        using var first = new MemoryStream(WithHeader(h => { h["extension"] = new JsonObject { ["data"] = 42 }; h["shaper"] = new JsonObject { ["future"] = true }; }));
        using var output = new MemoryStream();
        SchematicHeaders.Write(first, output, new ShaperMetadata { Tags = ["castle"] });
        var header = Json(output.ToArray());
        Assert.Equal(42, (int)header["extension"]!["data"]!);
        Assert.True((bool)header["shaper"]!["future"]!);
    }

    [Theory]
    [InlineData(0)] [InlineData(7)] [InlineData(12)] [InlineData(16)] [InlineData(30)]
    public void RejectsTruncatedInput(int length)
    {
        using var input = new MemoryStream(Fixture[..length]);
        Assert.Throws<InvalidDataException>(() => SchematicHeaders.Read(input));
    }

    [Theory]
    [InlineData("magic")] [InlineData("version")] [InlineData("headerLength")] [InlineData("payloadLength")] [InlineData("truncatedPayload")]
    public void RejectsBadFraming(string defect)
    {
        var bytes = Fixture;
        switch (defect)
        {
            case "magic": bytes[0] = 0; break;
            case "version": bytes[8] = 99; break;
            case "headerLength": BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), uint.MaxValue); break;
            case "payloadLength": BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16 + (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12))), uint.MaxValue); break;
            case "truncatedPayload": bytes = bytes[..^1]; break;
        }
        using var input = new MemoryStream(bytes);
        Assert.Throws<InvalidDataException>(() => SchematicHeaders.Read(input));
    }

    [Theory]
    [InlineData("size")] [InlineData("format")] [InlineData("shaper")]
    public void RejectsMalformedHeader(string field)
    {
        using var input = new MemoryStream(WithHeader(h => h[field] = "bad"));
        Assert.Throws<InvalidDataException>(() => SchematicHeaders.Read(input));
    }

    [Fact]
    public void ReadsOnlyHeaderNotCompressedVolume()
    {
        using var stream = Input();
        var header = SchematicHeaders.Read(stream);
        Assert.Equal(20 + (int)BinaryPrimitives.ReadUInt32LittleEndian(Fixture.AsSpan(12)), stream.Position);
        Assert.True(header.PackedLength > 0);
    }

    internal static byte[] WithHeader(Action<JsonObject> change)
    {
        var bytes = Fixture;
        var header = Json(bytes);
        change(header);
        var json = System.Text.Encoding.UTF8.GetBytes(header.ToJsonString());
        using var output = new MemoryStream();
        output.Write(bytes.AsSpan(0, 12));
        using var writer = new BinaryWriter(output, System.Text.Encoding.UTF8, true);
        writer.Write(json.Length);
        writer.Write(json);
        writer.Write(bytes.AsSpan(16 + (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12))));
        return output.ToArray();
    }
}

public sealed class ThumbnailTests
{
    private static readonly Dictionary<byte, ThumbnailColor> Palette = new() { [1] = new(140, 100, 60), [2] = new(30, 160, 90) };

    [Theory]
    [InlineData(128, "f87309388910de50f760477b1b7041207f41131bf46df879cee2675014b658c7")]
    [InlineData(256, "5502b344439878f835eab14011dc6adb63b1834dab2e68b0937bf14746dec7b7")]
    public void GoldenPngIsDeterministicAndDecodes(int size, string hash)
    {
        ushort[] cells = [0xff01, 0xff01, 0, 0xff02, 0, 0xff02, 0xff01, 0];
        var result = SchematicThumbnails.Render(new(2, 2, 2), cells, Palette, [new(.5, 2, .5)], size);
        var again = SchematicThumbnails.Render(new(2, 2, 2), cells, Palette, [new(.5, 2, .5)], size);
        Assert.Equal(result.Png, again.Png);
        Assert.Equal(hash, Convert.ToHexString(SHA256.HashData(result.Png)).ToLowerInvariant());
        var rgba = Decode(result.Png, size);
        Assert.Contains(Enumerable.Range(0, size * size), i => rgba[i * 4 + 3] == 255);
        Assert.Equal(0, rgba[3]);
    }

    [Fact]
    public void FourMillionCellsHaveBoundedRasterWorkAndThinFeaturesSurvive()
    {
        var cells = new ushort[1 << 22];
        cells[^1] = 0xff01;
        var result = SchematicThumbnails.Render(new(256, 128, 128), cells, Palette);
        Assert.True(result.SampledCells <= 48 * 48 * 48);
        Assert.True(result.DownsampleStep > 1);
        var rgba = Decode(result.Png, 128);
        Assert.Contains(Enumerable.Range(0, 128 * 128), i => rgba[i * 4 + 3] == 255);
    }

    [Fact]
    public void Embedded256ThumbnailFitsGalleryHeaderBudget()
    {
        var png = SchematicThumbnails.Render(new(1, 1, 1), [0xff01], Palette, size: 256).Png;
        using var input = SchematicTests.Input();
        using var output = new MemoryStream();
        SchematicHeaders.Write(input, output, new() { ThumbnailPng = png });
        Assert.True(BinaryPrimitives.ReadUInt32LittleEndian(output.ToArray().AsSpan(12)) <= 256 << 10);
    }

    [Fact]
    public void EmptyVolumeAndPropOnlyAreValid()
    {
        var empty = SchematicThumbnails.Render(new(1, 1, 1), [0], Palette);
        Assert.All(Decode(empty.Png, 128), b => Assert.Equal(0, b));
        var prop = SchematicThumbnails.Render(new(1, 1, 1), [0], Palette, [new(0, 0, 0)]);
        Assert.NotEqual(empty.Png, prop.Png);
    }

    [Fact]
    public void AirIsFillZeroEvenWhenMaterialIsNonzeroAndUnknownMaterialsAreVisible()
    {
        var air = SchematicThumbnails.Render(new(1, 1, 1), [1], Palette);
        Assert.All(Decode(air.Png, 128), b => Assert.Equal(0, b));
        var unknown = SchematicThumbnails.Render(new(1, 1, 1), [0xffee], Palette);
        Assert.Contains((byte)255, Decode(unknown.Png, 128));
    }

    [Theory]
    [InlineData(0, 1, 1, 128)] [InlineData(1, 1, 1, 64)] [InlineData(int.MaxValue, int.MaxValue, int.MaxValue, 128)]
    public void InvalidDimensionsOrOutputSizesFail(int x, int y, int z, int size) =>
        Assert.ThrowsAny<ArgumentException>(() => SchematicThumbnails.Render(new(x, y, z), [0], Palette, size: size));

    internal static byte[] Decode(byte[] png, int size)
    {
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, png[..8]);
        using var packed = new MemoryStream();
        var types = new List<string>();
        for (int at = 8; at < png.Length;)
        {
            int count = (int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(at));
            string type = System.Text.Encoding.ASCII.GetString(png, at + 4, 4);
            types.Add(type);
            Assert.Equal(Crc(png.AsSpan(at + 4, count + 4)), BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(at + 8 + count)));
            if (type == "IHDR")
            {
                Assert.Equal(size, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at + 8)));
                Assert.Equal(size, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at + 12)));
                Assert.Equal(8, png[at + 16]); Assert.Equal(6, png[at + 17]);
            }
            if (type == "IDAT") packed.Write(png.AsSpan(at + 8, count));
            at += count + 12;
        }
        Assert.Equal(new[] { "IHDR", "IDAT", "IEND" }, types);
        packed.Position = 0;
        using var z = new ZLibStream(packed, CompressionMode.Decompress);
        using var raw = new MemoryStream(); z.CopyTo(raw);
        Assert.Equal(size * (size * 4 + 1), raw.Length);
        var scan = raw.ToArray(); var rgba = new byte[size * size * 4];
        for (int y = 0; y < size; y++) { Assert.Equal(0, scan[y * (size * 4 + 1)]); scan.AsSpan(y * (size * 4 + 1) + 1, size * 4).CopyTo(rgba.AsSpan(y * size * 4)); }
        return rgba;
    }
    private static uint Crc(ReadOnlySpan<byte> bytes)
    {
        uint crc = uint.MaxValue;
        foreach (var b in bytes) { crc ^= b; for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0); }
        return ~crc;
    }
}

public sealed class SchematicEdgeTests
{
    [Fact]
    public void MaximumDimensionsCannotOverflowIntoAValidVolume()
    {
        using var input = new MemoryStream(SchematicTests.WithHeader(h => h["size"] = new JsonArray(4194304, 4194304, 4194304)));
        Assert.Throws<InvalidDataException>(() => SchematicHeaders.Read(input));
    }

    [Fact]
    public void WriterRejectsTruncatedNonSeekablePayload()
    {
        using var input = new NonSeekableStream(SchematicTests.Fixture[..^1]);
        using var output = new MemoryStream();
        Assert.Throws<InvalidDataException>(() => SchematicHeaders.Write(input, output, new()));
    }

    [Fact]
    public void NonSeekableHeaderAndPartialReadsWork()
    {
        using var input = new NonSeekableStream(SchematicTests.Fixture);
        using var output = new MemoryStream();
        SchematicHeaders.Write(input, output, new ShaperMetadata { Tags = ["Tiny"] });
        output.Position = 0;
        Assert.Equal("Tiny", Assert.Single(SchematicHeaders.Read(output).Shaper!.Tags));
        Assert.True(output.CanRead);
    }

    [Fact]
    public void MissingOptionalFieldsUseKilnDefaults()
    {
        using var input = new MemoryStream(SchematicTests.WithHeader(h => { h.Remove("props"); h.Remove("cellSize"); h.Remove("name"); h.Remove("author"); }));
        var header = SchematicHeaders.Read(input);
        Assert.Equal(.5, header.CellSize); Assert.Equal(0, header.PropCount); Assert.Equal("", header.Name); Assert.Equal("", header.Author);
    }

    [Theory]
    [InlineData("bad base64")] [InlineData("")]
    public void BadMetadataDoesNotEscapeAsAnUnrelatedException(string defect)
    {
        using var input = new MemoryStream(SchematicTests.WithHeader(h => h["shaper"] = defect == ""
            ? new JsonObject { ["tags"] = new JsonArray("") }
            : new JsonObject { ["thumbnailPng"] = defect }));
        Assert.Throws<InvalidDataException>(() => SchematicHeaders.Read(input));
    }

    [Fact]
    public void InvalidJsonIsReportedAsInvalidSchematic()
    {
        byte[] file = SchematicTests.Fixture;
        file[16] = (byte)'!';
        using var input = new MemoryStream(file);
        Assert.Throws<InvalidDataException>(() => SchematicHeaders.Read(input));
    }

    private sealed class NonSeekableStream(byte[] data) : Stream
    {
        private readonly MemoryStream inner = new(data);
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, Math.Min(3, count));
        public override int Read(Span<byte> buffer) => inner.Read(buffer[..Math.Min(buffer.Length, 3)]);
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }
}
