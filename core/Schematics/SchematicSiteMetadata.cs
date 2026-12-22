using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KilnShaper.Core.Clipboard;
using KilnShaper.Core.Texts;

namespace KilnShaper.Core.Schematics;

/// <summary>Version-pinned site placement metadata for a blueprint. Kept separate from <c>.kschem</c> v1 framing
/// so old readers cannot silently ignore clearance/support masks and run a full-box erase.</summary>
public sealed record SchematicSiteMetadata
{
    /// <summary>Pinned metadata format identifier.</summary>
    public const string FormatName = "kiln.shaper.site";

    /// <summary>Pinned metadata schema version.</summary>
    public const int CurrentVersion = 1;

    /// <summary>Maximum serialized JSON metadata bytes accepted on read or write.</summary>
    public const int MaxMetadataBytes = 256 * 1024;

    /// <summary>Maximum encoded base64 mask string length accepted before decode.</summary>
    public const int MaxMaskBase64Chars = 196 * 1024;

    /// <summary>Maximum drop depth accepted in saved or shared metadata.</summary>
    public const int MaxDrop = ClipboardSite.MaxAllowedDrop;

    /// <summary>Maximum cell count supported by bounded bitset metadata.</summary>
    public const long MaxMaskCells = 1L << 24; // 16,777,216 cells (~2 MiB raw bitset)

    /// <summary>Maximum prop bounds records accepted in metadata.</summary>
    public const int MaxPropBounds = 4096;

    public string Format { get; init; } = FormatName;
    public int Version { get; init; } = CurrentVersion;
    public SchematicSize Size { get; init; }
    public string? SchematicSha256 { get; init; }
    public bool[]? Included { get; init; }
    public bool[] Clearance { get; init; } = [];
    public bool[] Supports { get; init; } = [];
    public int MaxDepth { get; init; }
    public byte SupportMaterial { get; init; }
    public bool ReplaceBuildings { get; init; }
    public IReadOnlyList<SitePropBounds>? PropBounds { get; init; }

    /// <summary>Creates a validated <see cref="ClipboardSite"/> bound to <paramref name="clipboard"/>.</summary>
    public ClipboardSite ToClipboardSite(CellClipboard clipboard)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        if (Size.X != clipboard.Bounds.SizeX || Size.Y != clipboard.Bounds.SizeY || Size.Z != clipboard.Bounds.SizeZ)
            throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_size_mismatch"), "The site metadata size does not match the blueprint.");
        return ClipboardSite.Create(clipboard, Clearance, Supports, MaxDepth, SupportMaterial, ReplaceBuildings);
    }
}

/// <summary>Bounded codec for version-pinned <see cref="SchematicSiteMetadata"/> JSON and compressed bitsets.</summary>
public static class SchematicSiteMetadataCodec
{
    /// <summary>Packs booleans LSB-first and compresses with raw DEFLATE, encoded as base64.</summary>
    public static string EncodeBitset(ReadOnlySpan<bool> bits)
    {
        if (bits.Length > SchematicSiteMetadata.MaxMaskCells)
            throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_too_large"), "The site metadata is empty or too large.");
        string text = PackBits(bits);
        if (text.Length > SchematicSiteMetadata.MaxMaskBase64Chars)
            throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_too_large"), "The site metadata is empty or too large.");
        return text;
    }

    /// <summary><see cref="EncodeBitset"/> without its limits.</summary>
    internal static string PackBits(ReadOnlySpan<bool> bits)
    {
        int byteLen = (int)((bits.Length + 7L) / 8);
        byte[] packed = new byte[byteLen];
        for (int i = 0; i < bits.Length; i++)
            if (bits[i]) packed[i >> 3] |= (byte)(1 << (i & 7));
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
            deflate.Write(packed, 0, packed.Length);
        return Convert.ToBase64String(output.GetBuffer(), 0, (int)output.Length);
    }

    /// <summary>Decodes a bounded compressed bitset of exactly <paramref name="expectedBits"/> flags.</summary>
    public static bool[] DecodeBitset(string encoded, long expectedBits)
    {
        ArgumentNullException.ThrowIfNull(encoded);
        if (expectedBits < 0 || expectedBits > SchematicSiteMetadata.MaxMaskCells)
            throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_too_large"), "The site metadata is empty or too large.");
        if (encoded.Length == 0 || encoded.Length > SchematicSiteMetadata.MaxMaskBase64Chars)
            throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_mask_invalid"), "The site mask encoding is invalid.");
        return UnpackBits(encoded, expectedBits);
    }

    /// <summary><see cref="DecodeBitset"/> without its limits: the caller has checked them.</summary>
    internal static bool[] UnpackBits(string encoded, long expectedBits)
    {
        byte[] compressed;
        try { compressed = Convert.FromBase64String(encoded); }
        catch (FormatException ex) { throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_mask_invalid"), "The site mask encoding is invalid.", ex); }

        int expectedBytes = checked((int)((expectedBits + 7) / 8));
        byte[] packed = new byte[expectedBytes];
        try
        {
            using var source = new SingleByteStream(compressed);
            using var deflate = new DeflateStream(source, CompressionMode.Decompress);
            int readTotal = 0;
            while (readTotal < expectedBytes)
            {
                int n = deflate.Read(packed, readTotal, expectedBytes - readTotal);
                if (n == 0)
                    throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_mask_invalid"), "The site mask encoding is invalid.");
                readTotal += n;
            }
            if (deflate.ReadByte() != -1 || source.Position != source.Length)
                throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_mask_invalid"), "The site mask encoding is invalid.");
        }
        catch (InvalidDataException) { throw; }
        catch (Exception ex) when (ex is EndOfStreamException or OverflowException or ArgumentException)
        {
            throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_mask_invalid"), "The site mask encoding is invalid.", ex);
        }

        // Verify unused trailing padding bits in the final byte are zero.
        int rem = (int)(expectedBits & 7);
        if (rem != 0 && expectedBytes > 0)
        {
            byte padMask = (byte)(0xFF << rem);
            if ((packed[expectedBytes - 1] & padMask) != 0)
                throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_mask_invalid"), "The site mask encoding is invalid.");
        }

        var result = new bool[expectedBits];
        for (int i = 0; i < result.Length; i++)
            result[i] = (packed[i >> 3] & (1 << (i & 7))) != 0;
        return result;
    }

    /// <summary>Serializes <paramref name="metadata"/> to bounded UTF-8 JSON.</summary>
    public static byte[] Serialize(SchematicSiteMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ValidateStructure(metadata);
        var root = new JsonObject
        {
            ["format"] = SchematicSiteMetadata.FormatName,
            ["version"] = SchematicSiteMetadata.CurrentVersion,
            ["size"] = new JsonArray(metadata.Size.X, metadata.Size.Y, metadata.Size.Z),
            ["mode"] = "site",
            ["maxDepth"] = metadata.MaxDepth,
            ["supportMaterial"] = (int)metadata.SupportMaterial,
            ["replaceBuildings"] = metadata.ReplaceBuildings,
            ["clearance"] = EncodeBitset(metadata.Clearance),
            ["supports"] = EncodeBitset(metadata.Supports),
        };
        if (!string.IsNullOrEmpty(metadata.SchematicSha256))
            root["schematicSha256"] = metadata.SchematicSha256.ToLowerInvariant();
        if (metadata.Included is { } inc)
            root["included"] = EncodeBitset(inc);
        if (metadata.PropBounds is { Count: > 0 } propBounds)
        {
            var arr = new JsonArray();
            foreach (var b in propBounds)
                arr.Add(new JsonArray(b.MinX, b.MinY, b.MinZ, b.MaxX, b.MaxY, b.MaxZ));
            root["propBounds"] = arr;
        }
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(root);
        if (json.Length > SchematicSiteMetadata.MaxMetadataBytes)
            throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_too_large"), "The site metadata is empty or too large.");
        return json;
    }

    /// <summary>Parses and strictly validates UTF-8 JSON site metadata.</summary>
    public static SchematicSiteMetadata Parse(ReadOnlySpan<byte> utf8Json, SchematicSize? expectedSize = null,
        string? expectedSha256 = null)
    {
        if (utf8Json.Length == 0 || utf8Json.Length > SchematicSiteMetadata.MaxMetadataBytes)
            throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_too_large"), "The site metadata is empty or too large.");
        JsonObject root;
        try
        {
            root = JsonNode.Parse(utf8Json) as JsonObject
                ?? throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_invalid"), "The site metadata is invalid.");
        }
        catch (JsonException ex)
        {
            throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_invalid"), "The site metadata is invalid.", ex);
        }

        try
        {
            if ((string?)root["format"] != SchematicSiteMetadata.FormatName)
                throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_version"), "Unsupported site metadata version.");
            if (root["version"] is not JsonValue verVal || !verVal.TryGetValue(out int version) || version != SchematicSiteMetadata.CurrentVersion)
                throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_version"), "Unsupported site metadata version.");
            if (root["mode"] is not null && (string?)root["mode"] != "site")
                throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_invalid"), "The site metadata is invalid.");
            var dims = root["size"]?.AsArray()
                ?? throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_invalid"), "The site metadata is invalid.");
            if (dims.Count != 3)
                throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_invalid"), "The site metadata is invalid.");
            var size = new SchematicSize((int)dims[0]!, (int)dims[1]!, (int)dims[2]!);
            size.Validate();
            if (size.Count > SchematicSiteMetadata.MaxMaskCells)
                throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_too_large"), "The site metadata is empty or too large.");
            if (expectedSize is { } want && want != size)
                throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_size_mismatch"), "The site metadata size does not match the blueprint.");

            int maxDepth = (int)root["maxDepth"]!;
            int matInt = (int)root["supportMaterial"]!;
            if (matInt is < 0 or > 255)
                throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_invalid"), "The site metadata is invalid.");
            bool replaceBuildings = (bool)(root["replaceBuildings"] ?? false);

            string? sha = (string?)root["schematicSha256"];
            if (sha is not null && (sha.Length != 64 || sha.Any(c => !char.IsAsciiHexDigit(c))))
                throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_invalid"), "The site metadata is invalid.");
            if (expectedSha256 is not null && !string.Equals(sha, expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_checksum"), "Site metadata checksum does not match the blueprint.");

            bool[]? included = root["included"] is null ? null : DecodeBitset((string)root["included"]!, size.Count);
            bool[] clearance = DecodeBitset((string)root["clearance"]!, size.Count);
            bool[] supports = DecodeBitset((string)root["supports"]!, size.Count);

            List<SitePropBounds>? propBounds = null;
            if (root["propBounds"] is JsonArray pbArr)
            {
                if (pbArr.Count > SchematicSiteMetadata.MaxPropBounds)
                    throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_too_large"), "The site metadata is empty or too large.");
                propBounds = new List<SitePropBounds>(pbArr.Count);
                foreach (var entry in pbArr)
                {
                    var box = entry?.AsArray()
                        ?? throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_invalid"), "The site metadata is invalid.");
                    if (box.Count != 6)
                        throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_invalid"), "The site metadata is invalid.");
                    var b = new SitePropBounds((double)box[0]!, (double)box[1]!, (double)box[2]!,
                        (double)box[3]!, (double)box[4]!, (double)box[5]!);
                    if (!b.Valid)
                        throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_invalid"), "The site metadata is invalid.");
                    propBounds.Add(b);
                }
            }
            else if (root["propBounds"] is not null)
            {
                throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_invalid"), "The site metadata is invalid.");
            }

            var meta = new SchematicSiteMetadata
            {
                Format = SchematicSiteMetadata.FormatName,
                Version = version,
                Size = size,
                SchematicSha256 = sha?.ToLowerInvariant(),
                Included = included,
                Clearance = clearance,
                Supports = supports,
                MaxDepth = maxDepth,
                SupportMaterial = (byte)matInt,
                ReplaceBuildings = replaceBuildings,
                PropBounds = propBounds,
            };
            ValidateStructure(meta);
            return meta;
        }
        catch (InvalidDataException) { throw; }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException or NullReferenceException or OverflowException)
        {
            throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_invalid"), "The site metadata is invalid.", ex);
        }
    }

    private static void ValidateStructure(SchematicSiteMetadata meta)
    {
        if (meta.Format != SchematicSiteMetadata.FormatName || meta.Version != SchematicSiteMetadata.CurrentVersion)
            throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_version"), "Unsupported site metadata version.");
        meta.Size.Validate();
        long count = meta.Size.Count;
        if (count > SchematicSiteMetadata.MaxMaskCells)
            throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_too_large"), "The site metadata is empty or too large.");
        if (meta.MaxDepth < 0 || meta.MaxDepth > SchematicSiteMetadata.MaxDrop)
            throw TextErrors.InvalidData(TextRef.Of("site.errors.bad_drop", 0, SchematicSiteMetadata.MaxDrop), "Drop depth must be between {0} and {1} cells.");
        if (meta.Clearance.Length != count || meta.Supports.Length != count || (meta.Included is not null && meta.Included.Length != count))
            throw TextErrors.InvalidData(TextRef.Of("site.errors.mask_size"), "Site masks must match the blueprint dimensions.");
        bool anySupport = false;
        int sx = meta.Size.X, sy = meta.Size.Y, sz = meta.Size.Z;
        for (int z = 0, i = 0; z < sz; z++)
        for (int y = 0; y < sy; y++)
        for (int x = 0; x < sx; x++, i++)
        {
            bool inc = meta.Included?[i] ?? true;
            bool clear = meta.Clearance[i];
            bool sup = meta.Supports[i];
            if (clear && !inc)
                throw TextErrors.InvalidData(TextRef.Of("site.errors.clearance_needs_included_air", x, y, z), "Cell ({0}, {1}, {2}) must be included air to mark for clearance.");
            if (sup && (!inc || y != 0))
                throw TextErrors.InvalidData(TextRef.Of("site.errors.support_needs_floor_solid", x, y, z), "Cell ({0}, {1}, {2}) must be an included solid bottom-layer floor cell to carry a support.");
            if (clear && sup)
                throw TextErrors.InvalidData(TextRef.Of("site.errors.mask_overlap", x, y, z), "Cell ({0}, {1}, {2}) cannot be both clearance and support.");
            if (sup) anySupport = true;
        }
        if (anySupport && meta.SupportMaterial == 0)
            throw TextErrors.InvalidData(TextRef.Of("site.errors.support_needs_material"), "Choose a support material before marking supports.");
        if (meta.SchematicSha256 is { } sha && (sha.Length != 64 || sha.Any(c => !char.IsAsciiHexDigit(c))))
            throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_invalid"), "The site metadata is invalid.");
        if (meta.PropBounds is { } propBounds)
        {
            if (propBounds.Count > SchematicSiteMetadata.MaxPropBounds)
                throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_too_large"), "The site metadata is empty or too large.");
            for (int i = 0; i < propBounds.Count; i++)
                if (!propBounds[i].Valid)
                    throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_invalid"), "The site metadata is invalid.");
        }
    }

    private sealed class SingleByteStream(byte[] data) : MemoryStream(data, writable: false)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(1, count));
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(1, buffer.Length)]);
    }
}

/// <summary>Version-pinned binary container (<c>KLSITE\r\n</c> v1) wrapping site placement metadata alongside an
/// intact <c>.kschem</c> v1 schematic bound by SHA-256. Old Kiln and Shaper v1 readers reject <c>KLSITE\r\n</c>
/// immediately instead of silently ignoring the site masks and performing a full-box erase.</summary>
public static class SchematicSitePackage
{
    /// <summary>Container magic prefix (8 bytes, distinct from <c>KSCHEM\r\n</c>).</summary>
    public static ReadOnlySpan<byte> Magic => "KLSITE\r\n"u8;

    /// <summary>Pinned binary container version.</summary>
    public const uint BinaryVersion = 1;

    /// <summary>True when <paramref name="bytes"/> starts with the <c>KLSITE\r\n</c> container prefix.</summary>
    public static bool IsPackage(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 8 && bytes[..8].SequenceEqual(Magic);

    /// <summary>Wraps a valid <c>.kschem</c> v1 byte array with version-pinned site metadata bound by SHA-256.</summary>
    public static byte[] Write(byte[] kschemV1Bytes, ClipboardSite site, ReadOnlySpan<bool> included = default,
        IReadOnlyList<SitePropBounds>? propBounds = null)
    {
        ArgumentNullException.ThrowIfNull(kschemV1Bytes);
        ArgumentNullException.ThrowIfNull(site);
        SchematicHeader header;
        using (var check = new MemoryStream(kschemV1Bytes, writable: false))
            header = SchematicHeaders.Read(check);
        if (header.Size.X != site.Bounds.SizeX || header.Size.Y != site.Bounds.SizeY || header.Size.Z != site.Bounds.SizeZ)
            throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_size_mismatch"), "The site metadata size does not match the blueprint.");
        bool[]? incCopy = null;
        if (!included.IsEmpty)
        {
            bool anyFalse = false;
            for (int i = 0; i < included.Length; i++)
                if (!included[i]) { anyFalse = true; break; }
            if (anyFalse) incCopy = included.ToArray();
        }
        var meta = new SchematicSiteMetadata
        {
            Size = header.Size,
            SchematicSha256 = Convert.ToHexStringLower(SHA256.HashData(kschemV1Bytes)),
            Included = incCopy,
            Clearance = site.Clearance.ToArray(),
            Supports = site.Supports.ToArray(),
            MaxDepth = site.MaxDepth,
            SupportMaterial = site.SupportMaterial,
            ReplaceBuildings = site.ReplaceBuildings,
            PropBounds = propBounds is { Count: > 0 } ? propBounds.ToArray() : null,
        };
        byte[] metaJson = SchematicSiteMetadataCodec.Serialize(meta);
        using var output = new MemoryStream(checked(20 + metaJson.Length + kschemV1Bytes.Length));
        output.Write(Magic);
        WriteUInt(output, BinaryVersion);
        WriteUInt(output, (uint)metaJson.Length);
        output.Write(metaJson);
        WriteUInt(output, (uint)kschemV1Bytes.Length);
        output.Write(kschemV1Bytes);
        return output.ToArray();
    }

    /// <summary>Reads and validates a <c>KLSITE\r\n</c> v1 package, verifying framing, metadata bounds, SHA-256
    /// binding and embedded <c>.kschem</c> header compatibility.</summary>
    public static (SchematicSiteMetadata Metadata, byte[] SchematicBytes) Read(ReadOnlySpan<byte> packageBytes)
    {
        if (packageBytes.Length < 20 || !IsPackage(packageBytes))
            throw TextErrors.InvalidData(TextRef.Of("site.errors.package_not_supported"), "This is not a supported site blueprint package.");
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(packageBytes[8..12]);
        if (version != BinaryVersion)
            throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_version"), "Unsupported site metadata version.");
        uint metaLen = BinaryPrimitives.ReadUInt32LittleEndian(packageBytes[12..16]);
        if (metaLen == 0 || metaLen > SchematicSiteMetadata.MaxMetadataBytes || 20L + metaLen > packageBytes.Length)
            throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_too_large"), "The site metadata is empty or too large.");
        int schemLenOffset = 16 + (int)metaLen;
        uint schemLen = BinaryPrimitives.ReadUInt32LittleEndian(packageBytes[schemLenOffset..(schemLenOffset + 4)]);
        long expectedTotal = schemLenOffset + 4L + schemLen;
        if (schemLen < 20 || expectedTotal != packageBytes.Length)
            throw TextErrors.InvalidData(TextRef.Of("site.errors.package_framing"), "The site blueprint package is incomplete or has extra bytes.");

        byte[] schemBytes = packageBytes[(schemLenOffset + 4)..].ToArray();
        SchematicHeader schemHeader;
        using (var schemStream = new MemoryStream(schemBytes, writable: false))
            schemHeader = SchematicHeaders.Read(schemStream);

        string actualSha = Convert.ToHexStringLower(SHA256.HashData(schemBytes));
        var meta = SchematicSiteMetadataCodec.Parse(packageBytes[16..schemLenOffset], schemHeader.Size, actualSha);
        if (meta.PropBounds is { Count: > 0 } && meta.PropBounds.Count != schemHeader.PropCount)
            throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_invalid"), "The site metadata is invalid.");
        return (meta, schemBytes);
    }

    /// <summary>Reads only the metadata and embedded schematic header without decompressing cell data.</summary>
    public static (SchematicSiteMetadata Metadata, SchematicHeader SchematicHeader) ReadHeader(Stream input)
    {
        ArgumentNullException.ThrowIfNull(input);
        Span<byte> prefix = stackalloc byte[16];
        try
        {
            input.ReadExactly(prefix);
            if (!prefix[..8].SequenceEqual(Magic))
                throw TextErrors.InvalidData(TextRef.Of("site.errors.package_not_supported"), "This is not a supported site blueprint package.");
            if (BinaryPrimitives.ReadUInt32LittleEndian(prefix[8..12]) != BinaryVersion)
                throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_version"), "Unsupported site metadata version.");
            uint metaLen = BinaryPrimitives.ReadUInt32LittleEndian(prefix[12..16]);
            if (metaLen == 0 || metaLen > SchematicSiteMetadata.MaxMetadataBytes || (input.CanSeek && metaLen + 4L > input.Length - input.Position))
                throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_too_large"), "The site metadata is empty or too large.");
            byte[] metaJson = new byte[(int)metaLen];
            input.ReadExactly(metaJson);
            Span<byte> schemLenBytes = stackalloc byte[4];
            input.ReadExactly(schemLenBytes);
            uint schemLen = BinaryPrimitives.ReadUInt32LittleEndian(schemLenBytes);
            if (schemLen < 20 || (input.CanSeek && schemLen != input.Length - input.Position))
                throw TextErrors.InvalidData(TextRef.Of("site.errors.package_framing"), "The site blueprint package is incomplete or has extra bytes.");
            var schemHeader = SchematicHeaders.Read(input);
            var meta = SchematicSiteMetadataCodec.Parse(metaJson, schemHeader.Size);
            if (string.IsNullOrEmpty(meta.SchematicSha256))
                throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_checksum"), "Site metadata checksum does not match the blueprint.");
            if (meta.PropBounds is { Count: > 0 } && meta.PropBounds.Count != schemHeader.PropCount)
                throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_invalid"), "The site metadata is invalid.");
            return (meta, schemHeader);
        }
        catch (InvalidDataException) { throw; }
        catch (Exception ex) when (ex is EndOfStreamException or OverflowException or ArgumentException)
        {
            throw TextErrors.InvalidData(TextRef.Of("site.errors.package_framing"), "The site blueprint package is incomplete or has extra bytes.", ex);
        }
    }

    /// <summary>The header of a blueprint file of either kind: an ordinary <c>.kschem</c>, or the one inside a site
    /// package. For listings: the site settings are skipped, not checked (<see cref="Read"/> checks them). Leaves the
    /// stream, which must be seekable, at the first packed cell byte.</summary>
    public static SchematicHeader ReadBlueprintHeader(Stream input)
    {
        ArgumentNullException.ThrowIfNull(input);
        long start = input.Position;
        Span<byte> prefix = stackalloc byte[16];
        int got = input.ReadAtLeast(prefix, prefix.Length, throwOnEndOfStream: false);
        if (got < prefix.Length || !IsPackage(prefix)) { input.Position = start; return SchematicHeaders.Read(input); }
        if (BinaryPrimitives.ReadUInt32LittleEndian(prefix[8..12]) != BinaryVersion)
            throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_version"), "Unsupported site metadata version.");
        uint metaLen = BinaryPrimitives.ReadUInt32LittleEndian(prefix[12..16]);
        if (metaLen == 0 || metaLen > SchematicSiteMetadata.MaxMetadataBytes || metaLen + 4L > input.Length - input.Position)
            throw TextErrors.InvalidData(TextRef.Of("site.errors.metadata_too_large"), "The site metadata is empty or too large.");
        input.Position += metaLen;
        input.ReadExactly(prefix[..4]);
        if (BinaryPrimitives.ReadUInt32LittleEndian(prefix[..4]) != input.Length - input.Position)
            throw TextErrors.InvalidData(TextRef.Of("site.errors.package_framing"), "The site blueprint package is incomplete or has extra bytes.");
        return SchematicHeaders.Read(input);
    }

    private static void WriteUInt(Stream output, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        output.Write(bytes);
    }
}
