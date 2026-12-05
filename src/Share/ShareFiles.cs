using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using KilnShaper.Core.Schematics;

namespace KilnShaper.Share;

/// <summary>Untrusted schematic boundary. M4 reads the header; this boundary also checks exact framing, group size,
/// Kiln v1 encoding and the complete bounded cell payload before any import, export or byte hand-off.</summary>
public static class ShareFiles
{
    // s8-1218 (owner: no size caps): a blueprint file may be as large as one .NET byte array holds; the checks below are
    // only that it is well formed (framing, a size that matches its data, valid objects).
    public const int MaxFileBytes = 0x7FFFFFC7; // Array.MaxLength
    public const int MaxHeaderBytes = MaxFileBytes - 20;

    public static byte[] Prefix(byte[] file)
    {
        if (file.Length < 20 || !file.AsSpan(0, 8).SequenceEqual("KSCHEM\r\n"u8) || BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(8)) != 1)
            throw new InvalidDataException("This is not a Kiln blueprint file.");
        uint json = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(12));
        if (json == 0 || json > MaxHeaderBytes || json + 20L > file.Length) throw new InvalidDataException("The blueprint header is too large or incomplete.");
        return file[..((int)json + 20)];
    }

    public static SchematicHeader Header(byte[] prefix, int fileLength, long maxCells = 0)
    {
        if (fileLength is < 20 or > MaxFileBytes || Prefix(prefix).Length != prefix.Length)
            throw new InvalidDataException("The blueprint file is too large or incomplete.");
        using var raw = new MemoryStream(prefix, false);
        using var nonSeeking = new HeaderStream(raw);
        var header = SchematicHeaders.Read(nonSeeking);
        if ((long)prefix.Length + header.PackedLength != fileLength) throw new InvalidDataException("The blueprint file has missing or extra bytes.");
        if (maxCells > 0 && header.CellCount > maxCells) throw new InvalidDataException($"This blueprint has {header.CellCount:N0} cells. Your limit is {maxCells:N0} cells.");
        if (header.CellSize != .5 || header.PropCount < 0) throw new InvalidDataException("The blueprint uses an unsupported size or an invalid object count.");
        try
        {
            using var json = JsonDocument.Parse(prefix.AsMemory(16, prefix.Length - 20)); var root = json.RootElement;
            if (root.GetProperty("cellOrder").GetString() != "x,y,z" || root.GetProperty("cellEncoding").GetString() != "u16le material|fill<<8, deflate")
                throw new InvalidDataException("The blueprint uses an unsupported cell format.");
            var anchor = root.GetProperty("anchor");
            if (anchor.GetArrayLength() != 3 || anchor.EnumerateArray().Any(v => !v.TryGetInt32(out _))) throw new InvalidDataException("The blueprint anchor is invalid.");
            var props = root.GetProperty("props");
            if (props.GetArrayLength() != header.PropCount) throw new InvalidDataException("The blueprint object list is invalid.");
            foreach (var prop in props.EnumerateArray())
            {
                if (!Guid.TryParse(prop.GetProperty("template").GetString(), out _)) throw new InvalidDataException("A blueprint object is invalid.");
                Numbers(prop.GetProperty("pos"), 3, false); Numbers(prop.GetProperty("rot"), 4, true);
            }
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        { throw new InvalidDataException("The blueprint header is invalid.", e); }
        return header;
    }

    private static void Numbers(JsonElement values, int count, bool nonzero)
    {
        if (values.GetArrayLength() != count) throw new InvalidDataException("A blueprint object's position or turn is invalid.");
        double sum = 0;
        foreach (var v in values.EnumerateArray())
        {
            double n = v.GetDouble();
            if (!double.IsFinite(n) || Math.Abs(n) > 1e9) throw new InvalidDataException("A blueprint object's position or turn is invalid.");
            sum += n * n;
        }
        if (nonzero && sum == 0) throw new InvalidDataException("A blueprint object's turn is invalid.");
    }

    public static SchematicHeader Validate(byte[] file, long maxCells = 0)
    {
        var prefix = Prefix(file); var header = Header(prefix, file.Length, maxCells);
        // A one-byte source prevents DeflateStream read-ahead from hiding trailing compressed streams or junk.
        using var packed = new ExactDeflateSource(file, prefix.Length, file.Length - prefix.Length);
        using var deflate = new DeflateStream(packed, CompressionMode.Decompress);
        long remaining = header.CellCount * 2; byte[] buffer = new byte[8192];
        while (remaining > 0)
        {
            int got = deflate.Read(buffer, 0, (int)Math.Min(remaining, buffer.Length));
            if (got == 0) throw new InvalidDataException("The blueprint has fewer cells than its size says.");
            remaining -= got;
        }
        if (deflate.ReadByte() != -1 || packed.Position != packed.Length) throw new InvalidDataException("The blueprint has extra cell data.");
        return header;
    }

    public static byte[] Read(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > MaxFileBytes) throw new InvalidDataException("The blueprint file is too large to read at once.");
        var bytes = new byte[checked((int)stream.Length)]; stream.ReadExactly(bytes); Validate(bytes); return bytes;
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
    public static StructureExportResult Export(string directory, byte[] bytes, StructureExportRule rule)
    {
        ShareFiles.Validate(bytes);
        return SchematicDataPacks.Export(directory, "building", bytes, rule);
    }
}
