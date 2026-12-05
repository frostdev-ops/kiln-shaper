using System.Text.Json.Nodes;
using KilnShaper.Core.Schematics;
using Xunit;

namespace KilnShaper.Core.Tests.Schematics;

public sealed class LibraryExportShareTests : IDisposable
{
    // Worktree-local scratch (the shared machine's /tmp can be short of inodes).
    private readonly string root = Path.Combine(SchematicTests.Fixtures, ".scratch-" + Guid.NewGuid().ToString("N"));
    public LibraryExportShareTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public void IndexRescansIncrementallySearchesAndRemovesStaleFiles()
    {
        string path = Path.Combine(root, "hut.kschem");
        using (var input = SchematicTests.Input())
        using (var output = File.Create(path))
            SchematicHeaders.Write(input, output, new ShaperMetadata { Tags = ["Cozy", "House"], Author = "Snow" });
        var index = new SchematicLibrary(root);
        var scan = index.Rescan();
        Assert.Equal(1, scan.Read); Assert.Equal(0, scan.Reused); Assert.Empty(scan.Errors);
        var entry = Assert.Single(index.Search("riverside snow", ["cozy"], maxCells: 12));
        Assert.Equal("Riverside hut", entry.Name); Assert.Equal(12, entry.CellCount); Assert.Equal(1, entry.PropCount);
        Assert.True(entry.FileLength > 0); Assert.Equal(File.GetLastWriteTimeUtc(path), entry.ModifiedUtc);
        Assert.Empty(index.Search("castle")); Assert.Empty(index.Search(tags: ["missing"]));
        Assert.Empty(index.Search(maxCells: 11));
        scan = index.Rescan(); Assert.Equal(0, scan.Read); Assert.Equal(1, scan.Reused);
        File.WriteAllBytes(path, SchematicTests.WithHeader(h => h["name"] = "New name"));
        scan = index.Rescan(); Assert.Equal(1, scan.Read); Assert.Single(index.Search("new"));
        File.Delete(path); scan = index.Rescan(); Assert.Equal(1, scan.Removed); Assert.Empty(index.Entries);
    }

    // review (s8-1218): a group's cell limit of 0 means no limit (every group's default since 1.2.0); the panel passes the
    // grant's limit straight in, so 0 hid every blueprint in the player's own list.
    [Fact]
    public void ACellLimitOfZeroMeansNoLimit()
    {
        string path = Path.Combine(root, "hut.kschem");
        using (var input = SchematicTests.Input())
        using (var output = File.Create(path))
            SchematicHeaders.Write(input, output, new ShaperMetadata { Tags = ["Cozy"], Author = "Snow" });
        var index = new SchematicLibrary(root);
        index.Rescan();
        Assert.Single(index.Search(maxCells: 0));
        Assert.Single(index.Search(maxCells: 12));
        Assert.Empty(index.Search(maxCells: 11));
    }

    [Fact]
    public void InvalidFileDoesNotHideGoodOnesAndUnchangedFailuresAreCached()
    {
        File.WriteAllBytes(Path.Combine(root, "bad.kschem"), [1]);
        File.WriteAllBytes(Path.Combine(root, "good.KSCHEM"), SchematicTests.Fixture);
        File.WriteAllText(Path.Combine(root, "ignore.txt"), "not a schematic");
        Directory.CreateDirectory(Path.Combine(root, "subdir"));
        File.WriteAllBytes(Path.Combine(root, "subdir", "nested.kschem"), SchematicTests.Fixture);
        var index = new SchematicLibrary(root);
        var scan = index.Rescan(); Assert.Equal(2, scan.Read); Assert.Single(scan.Errors); Assert.Single(index.Entries);
        scan = index.Rescan(); Assert.Equal(0, scan.Read); Assert.Equal(2, scan.Reused); Assert.Single(scan.Errors);
        File.WriteAllBytes(Path.Combine(root, "good.KSCHEM"), [1, 2]);
        index.Rescan(); Assert.Empty(index.Entries);
    }

    [Fact]
    public void MissingLibraryIsEmptyAndCanAppearLater()
    {
        string missing = Path.Combine(root, "later");
        var index = new SchematicLibrary(missing);
        Assert.Empty(index.Rescan().Errors); Assert.Empty(index.Entries);
        Directory.CreateDirectory(missing);
        File.WriteAllBytes(Path.Combine(missing, "x.kschem"), SchematicTests.Fixture);
        Assert.Equal(1, index.Rescan().Read);
    }

    [Theory]
    [InlineData(StructureTrigger.Once)] [InlineData(StructureTrigger.Command)] [InlineData(StructureTrigger.Event)]
    public void ExportWritesK13LayoutWithOriginalSchematic(StructureTrigger trigger)
    {
        string target = Path.Combine(root, trigger.ToString());
        var rule = new StructureExportRule { Trigger = trigger, At = new(3024, 902.6, 1552), Event = trigger == StructureTrigger.Event ? "first-flame" : null, RotationDegrees = 90, Mode = StructurePasteMode.Merge, Flags = StructureBuildFlags.InBases | StructureBuildFlags.RespectZones };
        var result = SchematicDataPacks.Export(target, "watchtower", SchematicTests.Fixture, rule);
        Assert.Equal(SchematicTests.Fixture, File.ReadAllBytes(result.SchematicPath));
        var pack = JsonNode.Parse(File.ReadAllText(result.ContentPath))!.AsObject();
        Assert.Equal(1, (int)pack["format"]!);
        Assert.Equal("structures/watchtower.kschem", Path.GetRelativePath(target, result.SchematicPath).Replace('\\', '/'));
        Assert.Equal("content/structures.json", Path.GetRelativePath(target, result.ContentPath).Replace('\\', '/'));
        var exported = pack["structures"]!["watchtower"]!;
        Assert.Equal(trigger.ToString().ToLowerInvariant(), (string)exported["place"]!);
        Assert.Equal(90, (int)exported["rotation"]!);
        Assert.Equal("merge", (string)exported["mode"]!);
        // Interpreter for the actual K13 schema subset, not a hand-written duplicate of its rules.
        K13Schema.AssertValid(pack);
    }

    [Fact]
    public void ExportChecksK13SemanticConstraintsBeforeWritingAnything()
    {
        StructureExportRule[] invalid = [
            new(), new() { Trigger = StructureTrigger.Once, At = new(0,0,0), Repeat = true },
            new() { Trigger = StructureTrigger.Event }, new() { Trigger = StructureTrigger.Command, RotationDegrees = 45 },
            new() { Trigger = StructureTrigger.Command, Flags = StructureBuildFlags.Transient },
            new() { Trigger = StructureTrigger.Command, Repeat = true, Flags = StructureBuildFlags.Transient | StructureBuildFlags.GameSave },
            new() { Trigger = StructureTrigger.Command, At = new(double.NaN, 0, 0) },
            new() { Trigger = (StructureTrigger)99 }, new() { Trigger = StructureTrigger.Command, Mode = (StructurePasteMode)99 },
            new() { Trigger = StructureTrigger.Command, Flags = (StructureBuildFlags)128 }
        ];
        foreach (var rule in invalid)
        {
            var target = Path.Combine(root, "invalid");
            Assert.Throws<ArgumentException>(() => SchematicDataPacks.Export(target, "hut", SchematicTests.Fixture, rule));
            Assert.False(Directory.Exists(target));
        }
    }

    [Theory]
    [InlineData("../escape")] [InlineData(".hidden")] [InlineData("comment")] [InlineData("a/b")] [InlineData("a\\b")] [InlineData("")]
    public void ExportRejectsUnsafeOrReservedNames(string name) =>
        Assert.Throws<ArgumentException>(() => SchematicDataPacks.Export(Path.Combine(root, "pack"), name, SchematicTests.Fixture, new() { Trigger = StructureTrigger.Command }));

    [Fact]
    public void ExportNeverOverwritesAnExistingFolder()
    {
        File.WriteAllText(Path.Combine(root, "keep"), "untouched");
        Assert.Throws<IOException>(() => SchematicDataPacks.Export(root, "hut", SchematicTests.Fixture, new() { Trigger = StructureTrigger.Command }));
        Assert.Equal("untouched", File.ReadAllText(Path.Combine(root, "keep")));
    }

    [Fact]
    public void ExportRejectsTrailingNewlineInStructureName()
    {
        Assert.Throws<ArgumentException>(() => SchematicDataPacks.Export(Path.Combine(root, "bad-name"), "hut\n", SchematicTests.Fixture, new() { Trigger = StructureTrigger.Command }));
    }

    [Fact]
    public void ExportRejectsInvalidDeflateAndWrongCellCount()
    {
        byte[] bad = SchematicTests.Fixture;
        bad[^1] ^= 0xff;
        Assert.Throws<InvalidDataException>(() => SchematicDataPacks.Export(Path.Combine(root, "bad-cells"), "hut", bad, new() { Trigger = StructureTrigger.Command }));
        byte[] shortCells = SchematicTests.WithHeader(h => h["size"] = new JsonArray(4, 2, 2));
        Assert.Throws<InvalidDataException>(() => SchematicDataPacks.Export(Path.Combine(root, "short-cells"), "hut", shortCells, new() { Trigger = StructureTrigger.Command }));
    }

    [Fact]
    public void SchemaValidatorRejectsMissingPositionAndUnknownChoice()
    {
        var noPoint = JsonNode.Parse("{\"format\":1,\"structures\":{\"hut\":{\"place\":\"once\"}}}")!;
        Assert.False(K13Schema.Matches(K13Schema.Root, noPoint));
        var badChoice = JsonNode.Parse("{\"format\":1,\"structures\":{\"hut\":{\"place\":\"arbitrary\"}}}")!;
        Assert.False(K13Schema.Matches(K13Schema.Root, badChoice));
    }

    [Fact]
    public void ForcedRescanSeesSameLengthSameTimeEdits()
    {
        string path = Path.Combine(root, "hut.kschem");
        File.WriteAllBytes(path, SchematicTests.WithHeader(h => h["name"] = "One"));
        var mtime = File.GetLastWriteTimeUtc(path);
        var index = new SchematicLibrary(root); index.Rescan();
        File.WriteAllBytes(path, SchematicTests.WithHeader(h => h["name"] = "Two"));
        File.SetLastWriteTimeUtc(path, mtime);
        Assert.Equal(1, index.Rescan().Reused); Assert.Single(index.Search("one"));
        Assert.Equal(1, index.Rescan(force: true).Read); Assert.Single(index.Search("two"));
    }

    [Fact]
    public void AtomicMetadataUpdatePreservesSourceOnFailureAndRemovesScratch()
    {
        string path = Path.Combine(root, "hut.kschem");
        File.WriteAllBytes(path, SchematicTests.Fixture);
        Assert.Throws<ArgumentException>(() => SchematicHeaders.UpdateFile(path, new() { CellCount = -1 }));
        Assert.Equal(SchematicTests.Fixture, File.ReadAllBytes(path));
        Assert.Single(Directory.EnumerateFiles(root));
        SchematicHeaders.UpdateFile(path, new() { Tags = ["Home"] });
        using var input = File.OpenRead(path);
        Assert.Equal("Home", Assert.Single(SchematicHeaders.Read(input).Shaper!.Tags));
        Assert.Single(Directory.EnumerateFiles(root));
    }

    [Theory]
    [InlineData(0UL)] [InlineData(1UL)] [InlineData(0xffffffffffUL)] [InlineData(123456789UL)]
    public void ShareCodesRoundTrip(ulong id)
    {
        var code = SchematicShareCodes.Encode(id);
        Assert.StartsWith("KS-", code); Assert.Equal(12, code.Length);
        Assert.True(SchematicShareCodes.TryDecode(code, out var decoded)); Assert.Equal(id, decoded);
        Assert.True(SchematicShareCodes.TryDecode(code.ToLowerInvariant(), out decoded)); Assert.Equal(id, decoded);
        Assert.True(SchematicShareCodes.TryDecode(code.Replace("-", ""), out decoded)); Assert.Equal(id, decoded);
    }

    [Theory]
    [InlineData("")] [InlineData("SH-00000000000")] [InlineData("KS-!!!!-!!!!")] [InlineData("OTHER-0123456789A")]
    [InlineData("https://frostdev.io/shaper/KS-7H2K-9M3P")]
    [InlineData("KS-7H2I-9M3P")] [InlineData("KS-7H2L-9M3P")] [InlineData("KS-7H2O-9M3P")] [InlineData("KS-7H2U-9M3P")]
    [InlineData(" KS-7H2K-9M3P ")] [InlineData("KS7H2K-9M3P")] [InlineData("KS-7H2K9M3P")]
    public void InvalidShareCodesFail(string code) => Assert.False(SchematicShareCodes.TryDecode(code, out _));

    [Fact]
    public void ShareCodesMatchGalleryExampleAndNormalizeCompactInput()
    {
        Assert.True(SchematicShareCodes.TryDecode("KS-7H2K-9M3P", out var id));
        Assert.Equal("KS-7H2K-9M3P", SchematicShareCodes.Encode(id));
        Assert.True(SchematicShareCodes.TryNormalize("ks7h2k9m3p", out var code));
        Assert.Equal("KS-7H2K-9M3P", code);
        Assert.False(SchematicShareCodes.TryNormalize("invalid", out _));
    }

    [Fact]
    public void ShareCodeRejectsIdsWiderThan40Bits() => Assert.Throws<ArgumentOutOfRangeException>(() => SchematicShareCodes.Encode(1UL << 40));
}
