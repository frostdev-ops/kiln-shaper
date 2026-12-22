using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using Kiln;
using KilnShaper.Core.Schematics;
using KilnShaper.Core.Texts;
using KilnShaper.Ops;
using SCellPos = KilnShaper.Core.CellPos;

namespace KilnShaper.Share;

/// <summary>Untrusted schematic boundary. M4 reads the header; this boundary also checks exact framing, group size,
/// Kiln v1 encoding and the complete bounded cell payload before any import, export or byte hand-off. A blueprint saved
/// with site settings (a <see cref="SchematicSitePackage"/>) is checked whole: its settings, its checksum and the
/// ordinary blueprint inside.</summary>
public static class ShareFiles
{
    // s8-1218 (owner: no size caps): a blueprint file may be as large as one .NET byte array holds; the checks below are
    // only that it is well formed (framing, a size that matches its data, valid objects).
    public const int MaxFileBytes = 0x7FFFFFC7; // Array.MaxLength
    public const int MaxHeaderBytes = MaxFileBytes - 20;

    /// <summary>The bytes before the cells: what a transfer sends first. A site package's starts with its site settings.</summary>
    public static byte[] Prefix(byte[] file)
    {
        int start = SchematicSitePackage.IsPackage(file) ? InnerStart(file) : 0;
        return file[..(start + PrefixLength(file.AsSpan(start)))];
    }

    private static int PrefixLength(ReadOnlySpan<byte> file)
    {
        if (file.Length < 20 || !file[..8].SequenceEqual("KSCHEM\r\n"u8) || BinaryPrimitives.ReadUInt32LittleEndian(file[8..]) != 1)
            throw TextErrors.InvalidData(TextRef.Of("share.files.not_kiln"), "This is not a Kiln blueprint file.");
        uint json = BinaryPrimitives.ReadUInt32LittleEndian(file[12..]);
        if (json == 0 || json > MaxHeaderBytes || json + 20L > file.Length) throw TextErrors.InvalidData(TextRef.Of("errors.blueprint.header_incomplete"), "The blueprint header is too large or incomplete.");
        return (int)json + 20;
    }

    /// <summary>Where the ordinary blueprint starts in a site package (after its site settings and its own length).</summary>
    private static int InnerStart(ReadOnlySpan<byte> package)
    {
        if (package.Length < 20 || BinaryPrimitives.ReadUInt32LittleEndian(package[8..]) != SchematicSitePackage.BinaryVersion)
            throw TextErrors.InvalidData(TextRef.Of("share.files.not_kiln"), "This is not a Kiln blueprint file.");
        uint settings = BinaryPrimitives.ReadUInt32LittleEndian(package[12..]);
        if (settings == 0 || settings > SchematicSiteMetadata.MaxMetadataBytes || settings + 20L > package.Length)
            throw TextErrors.InvalidData(TextRef.Of("errors.blueprint.header_incomplete"), "The blueprint header is too large or incomplete.");
        return (int)settings + 20;
    }

    /// <summary>The ordinary blueprint of a file: the one inside a site package, else the file itself. Crucible and data
    /// packs take only this one; the site settings stay behind.</summary>
    public static byte[] Ordinary(byte[] file) => SchematicSitePackage.IsPackage(file) ? SchematicSitePackage.Read(file).SchematicBytes : file;

    /// <summary>Checks the bytes before the cells. A site package's settings are only measured here: their masks can be
    /// large, and this runs on the server tick for an upload. <see cref="Validate(byte[], long)"/> checks them.</summary>
    public static SchematicHeader Header(byte[] prefix, int fileLength, long maxCells = 0, CancellationToken cancel = default)
    {
        if (SchematicSitePackage.IsPackage(prefix))
        {
            int start = InnerStart(prefix);
            if (BinaryPrimitives.ReadUInt32LittleEndian(prefix.AsSpan(start - 4)) != (long)fileLength - start)
                throw TextErrors.InvalidData(TextRef.Of("share.files.bytes"), "The blueprint file has missing or extra bytes.");
            return Header(prefix[start..], fileLength - start, maxCells, cancel);
        }
        if (fileLength is < 20 or > MaxFileBytes || Prefix(prefix).Length != prefix.Length)
            throw TextErrors.InvalidData(TextRef.Of("share.files.incomplete"), "The blueprint file is too large or incomplete.");
        using var raw = new MemoryStream(prefix, false);
        using var nonSeeking = new HeaderStream(raw);
        var header = SchematicHeaders.Read(nonSeeking);
        if ((long)prefix.Length + header.PackedLength != fileLength) throw TextErrors.InvalidData(TextRef.Of("share.files.bytes"), "The blueprint file has missing or extra bytes.");
        if (maxCells > 0 && header.CellCount > maxCells) throw TextErrors.InvalidData(TextRef.Of("share.files.over_limit", header.CellCount, maxCells), "This blueprint has {0:N0} cells. Your limit is {1:N0} cells.");
        if (header.CellSize != .5 || header.PropCount < 0) throw TextErrors.InvalidData(TextRef.Of("share.files.size_or_objects"), "The blueprint uses an unsupported size or an invalid object count.");
        try
        {
            using var json = JsonDocument.Parse(prefix.AsMemory(16, prefix.Length - 20)); var root = json.RootElement;
            if (root.GetProperty("cellOrder").GetString() != "x,y,z" || root.GetProperty("cellEncoding").GetString() != "u16le material|fill<<8, deflate")
                throw TextErrors.InvalidData(TextRef.Of("share.files.cell_format"), "The blueprint uses an unsupported cell format.");
            var anchor = root.GetProperty("anchor");
            if (anchor.GetArrayLength() != 3 || anchor.EnumerateArray().Any(v => !v.TryGetInt32(out _))) throw TextErrors.InvalidData(TextRef.Of("share.files.anchor"), "The blueprint anchor is invalid.");
            var props = root.GetProperty("props");
            if (props.GetArrayLength() != header.PropCount) throw TextErrors.InvalidData(TextRef.Of("share.files.object_list"), "The blueprint object list is invalid.");
            int passed = 0;
            foreach (var prop in props.EnumerateArray())
            {
                Core.LongWork.Row(ref passed, 1, cancel, Core.LongWork.SlowCells);
                if (!Guid.TryParse(prop.GetProperty("template").GetString(), out _)) throw TextErrors.InvalidData(TextRef.Of("share.files.object"), "A blueprint object is invalid.");
                Numbers(prop.GetProperty("pos"), 3, false); Numbers(prop.GetProperty("rot"), 4, true);
            }
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        { throw TextErrors.InvalidData(TextRef.Of("share.files.header"), "The blueprint header is invalid.", e); }
        return header;
    }

    private static void Numbers(JsonElement values, int count, bool nonzero)
    {
        if (values.GetArrayLength() != count) throw TextErrors.InvalidData(TextRef.Of("share.files.object_place"), "A blueprint object's position or turn is invalid.");
        double sum = 0;
        foreach (var v in values.EnumerateArray())
        {
            double n = v.GetDouble();
            if (!double.IsFinite(n) || Math.Abs(n) > 1e9) throw TextErrors.InvalidData(TextRef.Of("share.files.object_place"), "A blueprint object's position or turn is invalid.");
            sum += n * n;
        }
        if (nonzero && sum == 0) throw TextErrors.InvalidData(TextRef.Of("share.files.object_turn"), "A blueprint object's turn is invalid.");
    }

    public static SchematicHeader Validate(byte[] file, long maxCells = 0, CancellationToken cancel = default) => Validate(file, out _, maxCells, cancel);

    /// <summary>Validates framing, header and exact DEFLATE cell payload, also reporting whether any cell holds occupied
    /// terrain (material 1-127 with non-zero fill) during the single streaming pass.</summary>
    public static SchematicHeader Validate(byte[] file, out bool hasTerrain, long maxCells = 0, CancellationToken cancel = default) =>
        SchematicSitePackage.IsPackage(file) ? ValidatePackage(file, out hasTerrain, maxCells, cancel)
            : ValidateOrdinary(file, out hasTerrain, maxCells, cancel: cancel);

    /// <summary>A site package: its size first, then its settings and checksum, then the whole blueprint inside.</summary>
    private static SchematicHeader ValidatePackage(byte[] file, out bool hasTerrain, long maxCells, CancellationToken cancel)
    {
        Header(Prefix(file), file.Length, maxCells, cancel);
        var (settings, ordinary) = SchematicSitePackage.Read(file);
        return ValidateOrdinary(ordinary, out hasTerrain, maxCells, settings.Included, cancel);
    }

    /// <summary>Checks an ordinary blueprint only: a site package is refused. Occupied terrain counts only on cells
    /// included by <paramref name="included"/> when present (the settings of the package it came in).</summary>
    internal static SchematicHeader ValidateOrdinary(byte[] file, out bool hasTerrain, long maxCells = 0, bool[]? included = null,
        CancellationToken cancel = default)
    {
        if (SchematicSitePackage.IsPackage(file)) throw TextErrors.InvalidData(TextRef.Of("share.files.not_kiln"), "This is not a Kiln blueprint file.");
        var prefix = Prefix(file); var header = Header(prefix, file.Length, maxCells, cancel);
        // A one-byte source prevents DeflateStream read-ahead from hiding trailing compressed streams or junk.
        using var packed = new ExactDeflateSource(file, prefix.Length, file.Length - prefix.Length);
        using var deflate = new DeflateStream(packed, CompressionMode.Decompress);
        long remaining = header.CellCount * 2; byte[] buffer = new byte[8192];
        bool terrain = false, haveLow = false;
        byte low = 0;
        long cellIndex = 0;
        while (remaining > 0)
        {
            Core.LongWork.Step(cancel);
            int got = deflate.Read(buffer, 0, (int)Math.Min(remaining, buffer.Length));
            if (got == 0) throw TextErrors.InvalidData(TextRef.Of("share.files.fewer_cells"), "The blueprint has fewer cells than its size says.");
            if (!terrain) terrain = ScanTerrainBytes(buffer, got, ref haveLow, ref low, included, ref cellIndex);
            remaining -= got;
        }
        if (deflate.ReadByte() != -1 || packed.Position != packed.Length) throw TextErrors.InvalidData(TextRef.Of("share.files.extra_cells"), "The blueprint has extra cell data.");
        hasTerrain = terrain;
        return header;
    }

    /// <summary>Streams a local blueprint file (standard v1 or site package v1) to detect whether any included cell holds
    /// occupied terrain (material 1-127, fill &gt; 0). Stops on the first terrain cell. Returns null if the file is absent,
    /// a link, unreadable, or larger than the scan cap.</summary>
    public static bool? TryDetectTerrain(string path, long maxCellsToScan = 4_194_304)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                return null;
            using var stream = File.OpenRead(path);
            if (stream.Length is < 20 or > MaxFileBytes) return null;
            Span<byte> magic = stackalloc byte[8];
            stream.ReadExactly(magic);
            stream.Position = 0;
            SchematicHeader header;
            bool[]? included = null;
            if (SchematicSitePackage.IsPackage(magic))
            {
                var (siteMeta, schemHeader) = SchematicSitePackage.ReadHeader(stream);
                header = schemHeader;
                included = siteMeta.Included;
            }
            else
            {
                header = SchematicHeaders.Read(stream);
            }
            if (header.CellCount <= 0 || header.CellCount > long.MaxValue / 2 || (maxCellsToScan > 0 && header.CellCount > maxCellsToScan))
                return null;
            if (stream.Length - stream.Position != header.PackedLength)
                return null;
            using var bounded = new BoundedReadStream(stream, header.PackedLength);
            using var deflate = new DeflateStream(bounded, CompressionMode.Decompress, leaveOpen: true);
            long remaining = header.CellCount * 2;
            byte[] buffer = new byte[8192];
            bool haveLow = false;
            byte low = 0;
            long cellIndex = 0;
            while (remaining > 0)
            {
                Core.LongWork.Step();
                int got = deflate.Read(buffer, 0, (int)Math.Min(remaining, buffer.Length));
                if (got == 0) return null;
                if (ScanTerrainBytes(buffer, got, ref haveLow, ref low, included, ref cellIndex)) return true;
                remaining -= got;
            }
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or OverflowException or EndOfStreamException)
        {
            return null;
        }
    }

    private static bool ScanTerrainBytes(byte[] buffer, int count, ref bool haveLow, ref byte low, bool[]? included, ref long cellIndex)
    {
        if (count <= 0) return false;
        int i = 0;
        if (haveLow)
        {
            if (IsIncluded(included, cellIndex) && low is >= 1 and < 128 && buffer[0] != 0) return true;
            cellIndex++;
            haveLow = false;
            i = 1;
        }
        for (; i + 1 < count; i += 2)
        {
            if (IsIncluded(included, cellIndex) && buffer[i] is >= 1 and < 128 && buffer[i + 1] != 0) return true;
            cellIndex++;
        }
        if (i < count) { low = buffer[i]; haveLow = true; }
        return false;
    }

    private static bool IsIncluded(bool[]? included, long cellIndex) =>
        included is null || ((ulong)cellIndex < (ulong)included.Length && included[cellIndex]);

    public static byte[] Read(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > MaxFileBytes) throw TextErrors.InvalidData(TextRef.Of("share.files.too_large"), "The blueprint file is too large to read at once.");
        var bytes = new byte[checked((int)stream.Length)]; stream.ReadExactly(bytes); Validate(bytes); return bytes;
    }

    /// <summary>Writes a new file and waits until it is on the disk, for the rename that then puts it in place: a crash or
    /// power cut leaves the old file or the new one, never an empty one.</summary>
    internal static void WriteNew(string path, ReadOnlySpan<byte> bytes)
    {
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        output.Write(bytes);
        output.Flush(flushToDisk: true);
    }

    private sealed class BoundedReadStream(Stream source, long limit) : Stream
    {
        private long left = limit;
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (left <= 0) return 0;
            int read = source.Read(buffer, offset, (int)Math.Min(count, left));
            left -= read; return read;
        }
        public override int Read(Span<byte> buffer)
        {
            if (left <= 0) return 0;
            int read = source.Read(buffer[..(int)Math.Min(buffer.Length, left)]);
            left -= read; return read;
        }
        public override void Flush() { } public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int n) => throw new NotSupportedException();
    }

    private sealed class ExactDeflateSource(byte[] bytes, int offset, int count) : MemoryStream(bytes, offset, count, false)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(1, count));
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(1, buffer.Length)]);
    }
    private sealed class HeaderStream(Stream source) : Stream
    {
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] b, int o, int n) => source.Read(b, o, n);
        public override int Read(Span<byte> b) => source.Read(b);
        public override void Flush() { } public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int n) => throw new NotSupportedException();
    }
}

public static class ShareExports
{
    public static byte[] FilterSchematic(byte[] bytes, bool includeTerrain, bool includeProps)
    {
        bytes = ShareFiles.Ordinary(bytes);
        var header = ShareFiles.Validate(bytes);
        if (includeTerrain && includeProps) return bytes;
        BlueprintMemory.Check(header.CellCount);
        using var stream = new MemoryStream(bytes, writable: false);
        var schematic = Schematic.Read(stream);
        var props = includeProps ? SchemOperation.ReadProps(schematic, header.Shaper?.PropScales) : [];
        var propNames = includeProps ? schematic.Props.Select(p => p.Name ?? "").ToArray() : [];
        var clipboard = SchemOperation.ToClipboard(schematic, props,
            included: header.Shaper?.Included is { } shape ? SchematicShape.Decode(shape, schematic.Cells.Length) : null);
        SCellPos delta = default;
        if (!includeTerrain)
        {
            if (!clipboard.TryWithoutTerrain(out var filtered, out delta))
                throw TextErrors.InvalidData(TextRef.Of("ops.schem.nothing_without_terrain"), "Nothing to save: without the ground, no building blocks or objects are left.");
            clipboard = filtered!;
        }
        SCellPos offset;
        try
        {
            offset = new SCellPos(
                checked(-schematic.Anchor.X + delta.X),
                checked(-schematic.Anchor.Y + delta.Y),
                checked(-schematic.Anchor.Z + delta.Z));
        }
        catch (OverflowException ex)
        {
            throw TextErrors.InvalidData(TextRef.Of("share.files.anchor"), "The blueprint anchor is invalid.", ex);
        }
        string author = !string.IsNullOrEmpty(schematic.Author) ? schematic.Author : header.Shaper?.Author ?? "";
        return SchemOperation.BuildSchematicBytes(clipboard, schematic.Name ?? "", author,
            schematic.CellSize, offset, schematic.Description, header.Shaper?.Tags, header.Shaper?.Created,
            propNames, preserveItemIds: true);
    }

    public static StructureExportResult Export(string directory, byte[] bytes, StructureExportRule rule)
    {
        bytes = ShareFiles.Ordinary(bytes);
        ShareFiles.Validate(bytes);
        return SchematicDataPacks.Export(directory, "building", bytes, rule);
    }

    public static StructureExportResult Export(string directory, byte[] bytes, StructureExportRule rule, bool includeTerrain, bool includeProps) =>
        Export(directory, FilterSchematic(bytes, includeTerrain, includeProps), rule);
}
