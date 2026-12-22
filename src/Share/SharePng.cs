using System.Buffers.Binary;
using System.IO.Compression;
using KilnShaper.Core.Texts;

namespace KilnShaper.Share;

/// <summary>Small bounded PNG reader for gallery pictures before the render-thread image decoder sees them.</summary>
public static class SharePng
{
    public static void Validate(byte[] png)
    {
        if (png.Length is < 45 or > 524288 || !png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) Bad();
        int at = 8, width = 0, height = 0, channels = 0; bool ended = false, hadData = false, afterData = false;
        using var compressed = new MemoryStream();
        int passed = 0;
        while (at < png.Length)
        {
            if (png.Length - at < 12) Bad();
            uint length = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(at));
            if (length > png.Length - at - 12) Bad();
            int size = (int)length; var type = png.AsSpan(at + 4, 4); var data = png.AsSpan(at + 8, size);
            uint crc = 0xffffffff;
            foreach (byte b in png.AsSpan(at + 4, size + 4))
            {
                Core.LongWork.Row(ref passed, 1);
                crc ^= b;
                for (int i = 0; i < 8; i++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
            }
            if (~crc != BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(at + 8 + size))) Bad();
            if (at == 8 && !type.SequenceEqual("IHDR"u8)) Bad();
            if (type.SequenceEqual("IHDR"u8))
            {
                if (width != 0 || size != 13) Bad();
                uint w = BinaryPrimitives.ReadUInt32BigEndian(data), h = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
                if (w is < 1 or > 1024 || h is < 1 or > 1024 || data[8] != 8 || data[9] is not (2 or 6) || data[10] != 0 || data[11] != 0 || data[12] != 0) Bad();
                width = (int)w; height = (int)h; channels = data[9] == 2 ? 3 : 4;
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                if (width == 0 || afterData) Bad();
                hadData = true; compressed.Write(data);
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                if (size != 0 || !hadData || at + 12 != png.Length) Bad();
                ended = true;
            }
            else
            {
                if (hadData) afterData = true;
                if (type.SequenceEqual("acTL"u8) || type.SequenceEqual("fcTL"u8) || type.SequenceEqual("fdAT"u8) || (type[0] & 32) == 0 && !type.SequenceEqual("PLTE"u8)) Bad();
            }
            at += size + 12;
        }
        if (!ended || width == 0) Bad();
        compressed.Position = 0;
        using var zlib = new ZLibStream(compressed, CompressionMode.Decompress);
        byte[] row = new byte[1 + width * channels];
        for (int y = 0; y < height; y++)
        {
            try { zlib.ReadExactly(row); } catch (EndOfStreamException e) { throw TextErrors.InvalidData(TextRef.Of("share.files.picture_incomplete"), "The blueprint picture is incomplete.", e); }
            if (row[0] > 4) Bad();
        }
        if (zlib.ReadByte() != -1) Bad();
    }
    private static void Bad() => throw TextErrors.InvalidData(TextRef.Of("share.files.picture_invalid"), "The blueprint picture is invalid or too large.");
}
