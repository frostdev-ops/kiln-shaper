using System.Text.Json.Nodes;
using KilnShaper.Core.Schematics;
using Xunit;

namespace KilnShaper.Core.Tests.Schematics;

/// <summary>Regressions from the Opus review pass (review+fix of lane m4-schem).</summary>
public sealed class ReviewTests : IDisposable
{
    private readonly string root = Path.Combine(SchematicTests.Fixtures, ".scratch-" + Guid.NewGuid().ToString("N"));
    public ReviewTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    // Non-ASCII letters that case-fold onto ASCII ('ſ' -> 'S', Kelvin sign -> 'k') are aliases the contract forbids.
    [Theory]
    [InlineData("KS-7H2K-9M3ſ")] [InlineData("Kſ-7H2K-9M3P")] [InlineData("KS-7H2K-9M3P")] [InlineData("KS7H2K9M3P")]
    public void ShareCodesRejectNonAsciiCaseFoldAliases(string code)
    {
        Assert.False(SchematicShareCodes.TryDecode(code, out _));
        Assert.False(SchematicShareCodes.TryNormalize(code, out _));
    }

    // Kiln's Schematic.Read parses every prop object and the anchor; a header it cannot read must not pass as a schematic,
    // or the export writes a data pack whose structure Kiln refuses ("not a schematic").
    public static TheoryData<string> KilnUnreadable => new()
    {
        "template", "pos", "rot", "item", "anchor", "description",
    };

    [Theory]
    [MemberData(nameof(KilnUnreadable))]
    public void HeadersKilnCannotReadAreRejectedAndNotExported(string defect)
    {
        byte[] bad = SchematicTests.WithHeader(h =>
        {
            var prop = h["props"]![0]!.AsObject();
            switch (defect)
            {
                case "template": prop["template"] = "not-a-guid"; break;
                case "pos": prop["pos"] = new JsonArray(1, 2); break;
                case "rot": prop["rot"] = new JsonArray("a", 0, 0, 1); break;
                case "item": prop["item"] = -1; break;
                case "anchor": h["anchor"] = new JsonArray(1, 0); break;
                case "description": h["description"] = 5; break;
            }
        });
        using var input = new MemoryStream(bad);
        Assert.Throws<InvalidDataException>(() => SchematicHeaders.Read(input));
        Assert.Throws<InvalidDataException>(() => SchematicDataPacks.Export(Path.Combine(root, "pack-" + defect), "hut", bad,
            new() { Trigger = StructureTrigger.Command }));
        Assert.False(Directory.Exists(Path.Combine(root, "pack-" + defect)));
    }

    [Fact]
    public void PropCountMatchesKilnWhichSkipsNonObjectEntries()
    {
        byte[] bytes = SchematicTests.WithHeader(h => h["props"]!.AsArray().Add(7));
        using var input = new MemoryStream(bytes);
        Assert.Equal(1, SchematicHeaders.Read(input).PropCount);
    }

    // An embedded thumbnail is held in memory by every library entry; a hostile file must not pin tens of MiB each.
    [Fact]
    public void OversizedOrNonPngEmbeddedThumbnailsAreRefused()
    {
        var big = new byte[SchematicHeaders.MaxThumbnailBytes + 1];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(big, 0);
        Assert.Throws<ArgumentException>(() => SchematicHeaders.Write(SchematicTests.Input(), new MemoryStream(), new() { ThumbnailPng = big }));
        Assert.Throws<ArgumentException>(() => SchematicHeaders.Write(SchematicTests.Input(), new MemoryStream(), new() { ThumbnailPng = [1, 2, 3] }));
        byte[] hostile = SchematicTests.WithHeader(h => h["shaper"] = new JsonObject
        {
            ["tags"] = new JsonArray(), ["thumbnailPng"] = Convert.ToBase64String(big),
        });
        using var input = new MemoryStream(hostile);
        Assert.Throws<InvalidDataException>(() => SchematicHeaders.Read(input));
    }

    [Fact]
    public void ConcurrentRescansDoNotCorruptTheIndex()
    {
        for (int i = 0; i < 24; i++) File.WriteAllBytes(Path.Combine(root, $"hut{i}.kschem"), SchematicTests.Fixture);
        var index = new SchematicLibrary(root);
        Parallel.For(0, 64, new ParallelOptions { MaxDegreeOfParallelism = 8 }, _ => index.Rescan(force: true));
        Assert.Equal(24, index.Entries.Count);
        Assert.Equal(24, index.Rescan().Reused);
    }
}
