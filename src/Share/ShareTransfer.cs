using System.Security.Cryptography;
using KilnShaper.Core.Texts;
using KilnShaper.Protocol;

namespace KilnShaper.Share;

public sealed record ShareTransferPage(int Offset, byte[] Bytes);

/// <summary>One request is at most 48 KiB raw, in sixteen 4096-character base64 fields, plus control fields.</summary>
public static class ShareTransferPages
{
    public const int FieldBytes = 3072;
    public const int PageBytes = 16 * FieldBytes;
    public static IEnumerable<ShareTransferPage> Split(byte[] bytes)
    {
        for (int at = 0; at < bytes.Length; at += PageBytes) yield return new(at, bytes[at..Math.Min(bytes.Length, at + PageBytes)]);
    }
    public static ShaperArgs Encode(ShareTransferPage page)
    {
        if (page.Bytes.Length is < 1 or > PageBytes) throw TextErrors.InvalidData(TextRef.Of("share.transfer.page_size"), "The blueprint page is too large or empty.");
        var args = new ShaperArgs().Set("offset", page.Offset); int field = 0;
        for (int at = 0; at < page.Bytes.Length; at += FieldBytes)
            args.Set("data." + field++, Convert.ToBase64String(page.Bytes, at, Math.Min(FieldBytes, page.Bytes.Length - at)));
        return args.Set("count", field);
    }
    public static ShareTransferPage Decode(ShaperArgs args)
    {
        int count = args.GetInt("count"), offset = args.GetInt("offset", -1);
        if (count is < 1 or > 16 || offset < 0) throw TextErrors.InvalidData(TextRef.Of("share.transfer.page_invalid"), "The blueprint page is invalid.");
        using var output = new MemoryStream();
        try
        {
            for (int i = 0; i < count; i++)
            {
                var text = args.Get("data." + i) ?? throw TextErrors.InvalidData(TextRef.Of("share.transfer.page_missing"), "A blueprint page is missing.");
                if (text.Length is < 1 or > 4096) throw TextErrors.InvalidData(TextRef.Of("share.transfer.page_large"), "A blueprint page is too large.");
                output.Write(Convert.FromBase64String(text));
            }
        }
        catch (FormatException e) { throw TextErrors.InvalidData(TextRef.Of("share.transfer.a_page_invalid"), "A blueprint page is invalid.", e); }
        if (output.Length is < 1 or > PageBytes) throw TextErrors.InvalidData(TextRef.Of("share.transfer.a_page_size"), "A blueprint page is too large or empty.");
        return new(offset, output.ToArray());
    }
}

/// <summary>Two phases: bounded header first; no file bytes or full-file allocation until its real size passes policy.</summary>
public sealed class ShareTransfer : IDisposable
{
    private readonly int fileLength, headerLength;
    private readonly string hash;
    private readonly long maxCells;
    private readonly MemoryStream header = new();
    private MemoryStream? file;
    private bool disposed;
    public int HeaderOffset => checked((int)header.Length);
    public int FileOffset => checked((int)(file?.Length ?? 0));
    public bool HeaderReady { get; private set; }
    public ShareTransfer(int fileLength, int headerLength, string hash, long maxCells)
    {
        if (fileLength is < 20 or > ShareFiles.MaxFileBytes || headerLength is < 20 or > ShareFiles.MaxHeaderBytes + 20 || headerLength > fileLength ||
            hash.Length != 64 || hash.Any(c => !char.IsAsciiHexDigit(c))) throw TextErrors.InvalidData(TextRef.Of("share.transfer.checksum"), "The blueprint transfer size or checksum is invalid.");
        this.fileLength = fileLength; this.headerLength = headerLength; this.hash = hash; this.maxCells = maxCells;
    }
    public void AddHeader(int offset, byte[] bytes)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (HeaderReady || offset != header.Length || bytes.Length == 0 || bytes.Length > headerLength - header.Length)
            throw TextErrors.InvalidData(TextRef.Of("share.transfer.header_order"), "Send the blueprint header in order.");
        header.Write(bytes);
        if (header.Length == headerLength)
        {
            ShareFiles.Header(header.ToArray(), fileLength, maxCells);
            HeaderReady = true; file = new MemoryStream();
        }
    }
    public void AddFile(int offset, byte[] bytes)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!HeaderReady || file is null) throw TextErrors.InvalidData(TextRef.Of("share.transfer.header_first"), "The blueprint header must be checked first.");
        if (offset != file.Length || bytes.Length == 0 || bytes.Length > fileLength - file.Length) throw TextErrors.InvalidData(TextRef.Of("share.transfer.order"), "Send the blueprint pages in order.");
        file.Write(bytes);
    }
    public byte[] Finish()
    {
        var bytes = Snapshot(); ShareFiles.Validate(bytes, maxCells); return bytes;
    }
    public byte[] Snapshot()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (file is null || file.Length != fileLength) throw TextErrors.InvalidData(TextRef.Of("share.transfer.incomplete"), "The blueprint transfer is incomplete.");
        var bytes = file.ToArray();
        if (!bytes.AsSpan(0, headerLength).SequenceEqual(header.ToArray()) || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(hash, StringComparison.OrdinalIgnoreCase))
            throw TextErrors.InvalidData(TextRef.Of("share.transfer.changed"), "The blueprint changed during its transfer. Try again.");
        return bytes;
    }
    public void Dispose() { disposed = true; header.Dispose(); file?.Dispose(); }
}

/// <summary>Server-owned per-world transfer budget. Disconnect, world stop, idle timeout and explicit drop erase buffers.</summary>
public sealed class ShareTransferStore(Func<long>? clock = null) : IDisposable
{
    public const long IdleMilliseconds = 60_000;
    public const int MaxActive = 4;
    public const int BytesPerSecond = 4 << 20;
    private sealed record Entry(string Token, ShareTransfer Transfer)
    {
        public long Touched { get; set; }
        public long Window { get; set; }
        public int Bytes { get; set; }
    }
    private readonly Dictionary<uint, Entry> entries = [];
    private long Now => clock?.Invoke() ?? Environment.TickCount64;
    public void Sweep()
    {
        foreach (var player in entries.Where(p => Now - p.Value.Touched > IdleMilliseconds).Select(p => p.Key).ToArray()) Drop(player);
    }
    public ShareTransfer Begin(uint player, string token, int length, int headerLength, string hash, long maxCells)
    {
        Sweep();
        if (token.Length is < 1 or > 64 || entries.ContainsKey(player) || entries.Count >= MaxActive) throw TextErrors.InvalidData(TextRef.Of("share.transfer.busy"), "A blueprint transfer is already running. Wait or cancel it first.");
        var transfer = new ShareTransfer(length, headerLength, hash, maxCells);
        entries.Add(player, new(token, transfer) { Touched = Now }); return transfer;
    }
    public ShareTransfer Get(uint player, string token)
    {
        Sweep();
        if (!entries.TryGetValue(player, out var entry) || entry.Token != token) throw TextErrors.InvalidData(TextRef.Of("share.transfer.ended"), "The blueprint transfer ended. Try again.");
        entry.Touched = Now; return entry.Transfer;
    }
    public void Charge(uint player, string token, int bytes)
    {
        Get(player, token); var entry = entries[player]; long window = Now / 1000;
        if (entry.Window != window) { entry.Window = window; entry.Bytes = 0; }
        if (bytes < 0 || bytes > BytesPerSecond - entry.Bytes) throw TextErrors.InvalidData(TextRef.Of("share.transfer.too_fast"), "Blueprint transfer is going too quickly. Wait a moment and try again.");
        entry.Bytes += bytes;
    }
    public void Drop(uint player) { if (entries.Remove(player, out var entry)) entry.Transfer.Dispose(); }
    public void Dispose() { foreach (var player in entries.Keys.ToArray()) Drop(player); }
}
