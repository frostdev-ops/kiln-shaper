using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using KilnShaper.Core;
using KilnShaper.Core.Clipboard;
using KilnShaper.Core.Schematics;
using Xunit;

namespace KilnShaper.Core.Tests.Schematics;

public sealed class SchematicSiteMetadataTests
{
    private static byte[] FixtureBytes => File.ReadAllBytes(Path.Combine(SchematicTests.Fixtures, "kiln-save.kschem"));

    private static CellClipboard FixtureClipboard()
    {
        // Fixture is 3x2x2 (12 cells). Construct matching cells for metadata validation.
        var cells = new Cell[12];
        var wood = Cell.Of(143, 0);
        cells[0] = wood; // (0,0,0) solid bottom
        cells[1] = wood; // (1,0,0) solid bottom
        cells[2] = wood; // (2,0,0) solid bottom
        cells[4] = Cell.Air; // (1,1,0) doorway air
        return new CellClipboard(3, 2, 2, cells);
    }

    [Fact]
    public void Site_package_round_trips_metadata_and_is_refused_by_old_v1_readers()
    {
        var kschem = FixtureBytes;
        var clip = FixtureClipboard();
        var site = ClipboardSite.Empty(clip.Bounds)
            .WithClearanceCell(clip, new CellPos(1, 1, 0), true)
            .WithOptions(clip, maxDepth: 6, supportMaterial: 155, replaceBuildings: true)
            .WithSupportCell(clip, new CellPos(0, 0, 0), true)
            .WithSupportCell(clip, new CellPos(2, 0, 0), true);

        byte[] pkg = SchematicSitePackage.Write(kschem, site, clip.Included);
        Assert.True(SchematicSitePackage.IsPackage(pkg));

        // Old v1 readers MUST reject the site package rather than silently doing a full-box erase!
        using (var oldStream = new MemoryStream(pkg, writable: false))
            Assert.Throws<InvalidDataException>(() => SchematicHeaders.Read(oldStream));

        // New reader recovers exact v1 schematic bytes and exact site metadata
        var (meta, inner) = SchematicSitePackage.Read(pkg);
        Assert.Equal(SchematicSiteMetadata.FormatName, meta.Format);
        Assert.Equal(SchematicSiteMetadata.CurrentVersion, meta.Version);
        Assert.Equal(new SchematicSize(3, 2, 2), meta.Size);
        Assert.Equal(6, meta.MaxDepth);
        Assert.Equal((byte)155, meta.SupportMaterial);
        Assert.True(meta.ReplaceBuildings);
        Assert.Equal(kschem, inner);
        Assert.True(meta.Clearance[clip.Bounds.Index(1, 1, 0)]);
        Assert.False(meta.Clearance[clip.Bounds.Index(0, 1, 0)]);
        Assert.True(meta.Supports[clip.Bounds.Index(0, 0, 0)]);
        Assert.True(meta.Supports[clip.Bounds.Index(2, 0, 0)]);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(kschem)), meta.SchematicSha256);

        // Header-only read works without decompressing the schematic payload
        using var headerStream = new MemoryStream(pkg, writable: false);
        var (hdrMeta, hdrSchem) = SchematicSitePackage.ReadHeader(headerStream);
        Assert.Equal(meta.MaxDepth, hdrMeta.MaxDepth);
        Assert.Equal("Riverside hut", hdrSchem.Name);
    }

    [Theory]
    [InlineData("version")]
    [InlineData("format")]
    [InlineData("drop_negative")]
    [InlineData("drop_huge")]
    [InlineData("support_no_material")]
    [InlineData("support_above_floor")]
    [InlineData("overlap_clear_support")]
    [InlineData("tampered_schematic")]
    [InlineData("trailing_bytes")]
    public void Metadata_and_package_reject_unpinned_versions_tampering_and_invalid_masks(string defect)
    {
        var kschem = FixtureBytes;
        var clip = FixtureClipboard();
        var site = ClipboardSite.Empty(clip.Bounds)
            .WithClearanceCell(clip, new CellPos(1, 1, 0), true)
            .WithOptions(clip, maxDepth: 4, supportMaterial: 155)
            .WithSupportCell(clip, new CellPos(0, 0, 0), true);
        byte[] pkg = SchematicSitePackage.Write(kschem, site, clip.Included);

        switch (defect)
        {
            case "tampered_schematic":
                pkg[^1] ^= 0xFF;
                Assert.Throws<InvalidDataException>(() => SchematicSitePackage.Read(pkg));
                return;
            case "trailing_bytes":
                var extra = pkg.Concat(new byte[] { 0 }).ToArray();
                Assert.Throws<InvalidDataException>(() => SchematicSitePackage.Read(extra));
                return;
        }

        // Mutate the JSON metadata block
        int metaLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(pkg.AsSpan(12));
        var json = JsonNode.Parse(pkg.AsSpan(16, metaLen))!.AsObject();
        switch (defect)
        {
            case "version": json["version"] = 2; break;
            case "format": json["format"] = "other.format"; break;
            case "drop_negative": json["maxDepth"] = -1; break;
            case "drop_huge": json["maxDepth"] = SchematicSiteMetadata.MaxDrop + 1; break;
            case "support_no_material": json["supportMaterial"] = 0; break;
            case "support_above_floor":
            {
                var bad = new bool[12];
                bad[clip.Bounds.Index(0, 1, 0)] = true;
                json["supports"] = SchematicSiteMetadataCodec.EncodeBitset(bad);
                break;
            }
            case "overlap_clear_support":
            {
                var bad = new bool[12];
                bad[0] = true;
                json["clearance"] = SchematicSiteMetadataCodec.EncodeBitset(bad);
                json["supports"] = SchematicSiteMetadataCodec.EncodeBitset(bad);
                break;
            }
        }
        byte[] mutatedJson = Encoding.UTF8.GetBytes(json.ToJsonString());
        Assert.Throws<InvalidDataException>(() => SchematicSiteMetadataCodec.Parse(mutatedJson));
    }

    [Fact]
    public void Oversized_metadata_and_malformed_bitsets_are_rejected_within_bounds()
    {
        var oversized = new byte[SchematicSiteMetadata.MaxMetadataBytes + 1];
        Array.Fill(oversized, (byte)' ');
        Assert.Throws<InvalidDataException>(() => SchematicSiteMetadataCodec.Parse(oversized));

        var badMask = new JsonObject
        {
            ["format"] = SchematicSiteMetadata.FormatName,
            ["version"] = SchematicSiteMetadata.CurrentVersion,
            ["size"] = new JsonArray(3, 2, 2),
            ["clearance"] = "not-valid-base64!!!",
            ["supports"] = SchematicSiteMetadataCodec.EncodeBitset(new bool[12]),
            ["maxDepth"] = 0,
            ["supportMaterial"] = 0,
            ["replaceBuildings"] = false,
        };
        Assert.Throws<InvalidDataException>(() => SchematicSiteMetadataCodec.Parse(Encoding.UTF8.GetBytes(badMask.ToJsonString())));
    }

    [Fact]
    public void Serialize_validates_prop_bounds_and_checksum_and_ReadHeader_matches_Read_checks()
    {
        var baseMeta = new SchematicSiteMetadata
        {
            Size = new SchematicSize(3, 2, 2),
            Clearance = new bool[12],
            Supports = new bool[12],
        };

        // Serialize must reject invalid PropBounds and malformed SchematicSha256 instead of emitting invalid JSON.
        Assert.Throws<InvalidDataException>(() => SchematicSiteMetadataCodec.Serialize(baseMeta with
        {
            PropBounds = [new SitePropBounds(1, 0, 0, 0.5, 1, 1)], // inverted MinX > MaxX
        }));
        Assert.Throws<InvalidDataException>(() => SchematicSiteMetadataCodec.Serialize(baseMeta with
        {
            PropBounds = [new SitePropBounds(double.NaN, 0, 0, 1, 1, 1)],
        }));
        Assert.Throws<InvalidDataException>(() => SchematicSiteMetadataCodec.Serialize(baseMeta with
        {
            SchematicSha256 = "not-a-sha256",
        }));

        // Build a valid package, then verify ReadHeader enforces binary version error key and PropBounds count parity.
        var kschem = FixtureBytes;
        var clip = FixtureClipboard();
        var site = ClipboardSite.Empty(clip.Bounds);
        byte[] pkg = SchematicSitePackage.Write(kschem, site, clip.Included);

        byte[] badVer = (byte[])pkg.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(badVer.AsSpan(8), 2);
        using (var s = new MemoryStream(badVer, writable: false))
        {
            var ex = Assert.Throws<InvalidDataException>(() => SchematicSitePackage.ReadHeader(s));
            Assert.Equal("site.errors.metadata_version", KilnShaper.Core.Texts.TextErrors.TextOf(ex)?.Key);
        }

        // Package whose JSON has PropBounds count != schemHeader.PropCount (fixture has 1 prop; inject 2 bounds) must be rejected by ReadHeader just like Read.
        int metaLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(pkg.AsSpan(12));
        var json = JsonNode.Parse(pkg.AsSpan(16, metaLen))!.AsObject();
        json["propBounds"] = new JsonArray(
            new JsonArray(0.0, 0.0, 0.0, 0.5, 0.5, 0.5),
            new JsonArray(0.5, 0.0, 0.0, 1.0, 0.5, 0.5));
        byte[] tamperedMeta = Encoding.UTF8.GetBytes(json.ToJsonString());
        using var rebuilt = new MemoryStream();
        rebuilt.Write(SchematicSitePackage.Magic);
        byte[] u4 = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(u4, SchematicSitePackage.BinaryVersion); rebuilt.Write(u4);
        BinaryPrimitives.WriteUInt32LittleEndian(u4, (uint)tamperedMeta.Length); rebuilt.Write(u4);
        rebuilt.Write(tamperedMeta);
        BinaryPrimitives.WriteUInt32LittleEndian(u4, (uint)kschem.Length); rebuilt.Write(u4);
        rebuilt.Write(kschem);
        rebuilt.Position = 0;
        Assert.Throws<InvalidDataException>(() => SchematicSitePackage.ReadHeader(rebuilt));
    }
}
