using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using KilnShaper.Core.Schematics;
using KilnShaper.Core.Texts;

namespace KilnShaper.Share;

public static class SharePersonalFiles
{
    /// <summary>Saves a blueprint that must not replace another one: where <paramref name="name"/> is taken it gets the next free
    /// name (<see cref="BlueprintNames.Next"/>), also when the file there appears while this one is written.</summary>
    public static string SaveNew(string directory, string name, byte[] bytes, CancellationToken cancel)
    {
        while (true)
        {
            string free = BlueprintNames.Next(name, n => File.Exists(Path.Combine(directory, n + ".kschem")));
            try { return Save(directory, free, bytes, cancel, replace: false); }
            catch (IOException) when (File.Exists(Path.Combine(directory, free + ".kschem"))) { }
        }
    }

    public static string Save(string directory, string name, byte[] bytes, CancellationToken cancel, bool replace = true)
    {
        ShareFiles.Validate(bytes); cancel.ThrowIfCancellationRequested();
        if (!ShareServerLibrary.SafeName(name)) throw TextErrors.InvalidData(TextRef.Of("share.files.bad_saved_name"), "The saved blueprint name is invalid.");
        Directory.CreateDirectory(directory);
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) throw TextErrors.InvalidData(TextRef.Of("share.files.folder_link"), "The blueprint folder cannot be a link.");
        string path = Path.Combine(directory, name + ".kschem");
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw TextErrors.InvalidData(TextRef.Of("share.files.saved_link"), "The saved blueprint cannot be a link.");
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { ShareFiles.WriteNew(temp, bytes); cancel.ThrowIfCancellationRequested(); File.Move(temp, path, replace); return path; }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public static byte[] Thumbnail(byte[] bytes, CancellationToken cancel = default)
    {
        using var stops = Core.Ops.ComputeCancel.Open(cancel);
        bytes = ShareFiles.Ordinary(bytes);
        var header = ShareFiles.Validate(bytes, cancel: cancel);
        if (header.Shaper?.ThumbnailPng is { } embedded)
        {
            SharePng.Validate(embedded); return embedded;
        }
        byte[] prefix = ShareFiles.Prefix(bytes); using var packed = new MemoryStream(bytes, prefix.Length, bytes.Length - prefix.Length, false);
        using var deflate = new DeflateStream(packed, CompressionMode.Decompress);
        BlueprintMemory.Check(header.CellCount);
        var cells = new ushort[(int)header.CellCount]; byte[] raw = new byte[2 * Core.LongWork.Cells];
        for (int at = 0; at < cells.Length;)
        {
            Core.LongWork.Step(cancel);
            int count = Math.Min(raw.Length / 2, cells.Length - at); deflate.ReadExactly(raw, 0, count * 2);
            for (int i = 0; i < count; i++)
            {
                ushort cell = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(i * 2));
                // An unpainted block has fill 0, which the picture reads as air: as in a picture made while saving.
                cells[at++] = (byte)cell >= 128 && cell <= byte.MaxValue ? (ushort)(cell | 0xff00) : cell;
            }
        }
        using var json = JsonDocument.Parse(prefix.AsMemory(16, prefix.Length - 20));
        int passed = 0;
        var props = json.RootElement.GetProperty("props").EnumerateArray().Select(p =>
        {
            Core.LongWork.Row(ref passed, 1, cancel, Core.LongWork.SlowCells);
            var pos = p.GetProperty("pos"); return new ThumbnailProp(pos[0].GetDouble() / header.CellSize, pos[1].GetDouble() / header.CellSize, pos[2].GetDouble() / header.CellSize);
        }).ToArray();
        return SchematicThumbnails.Render(header.Size, cells, new Dictionary<byte, ThumbnailColor>(), props).Png;
    }
}
