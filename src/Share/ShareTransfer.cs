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
    private bool disposed, finishing;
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
        if (!AppendHeader(offset, bytes)) return;
        CheckHeader(); AcceptHeader();
    }
    /// <summary>Takes a piece of the header; true when that was the last one: then comes <see cref="CheckHeader"/>, and
    /// <see cref="AcceptHeader"/> when it passes. Nothing can be added in between.</summary>
    internal bool AppendHeader(int offset, byte[] bytes)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (HeaderReady || offset != header.Length || bytes.Length == 0 || bytes.Length > headerLength - header.Length)
            throw TextErrors.InvalidData(TextRef.Of("share.transfer.header_order"), "Send the blueprint header in order.");
        header.Write(bytes);
        return header.Length == headerLength;
    }
    /// <summary>Checks the whole header (a long object list takes a while), and that the server could open the blueprint:
    /// better said before the rest is sent. Any thread.</summary>
    internal void CheckHeader(CancellationToken cancel = default) =>
        BlueprintMemory.Check(ShareFiles.Header(header.ToArray(), fileLength, maxCells, cancel).CellCount);
    internal void AcceptHeader()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        HeaderReady = true; file = new MemoryStream();
    }
    /// <summary>True for the first call: the finished file is copied, hashed and checked once, however often a player asks.</summary>
    internal bool TryFinish()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (finishing) return false;
        return finishing = true;
    }
    public void AddFile(int offset, byte[] bytes)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!HeaderReady || file is null) throw TextErrors.InvalidData(TextRef.Of("share.transfer.header_first"), "The blueprint header must be checked first.");
        if (offset != file.Length || bytes.Length == 0 || bytes.Length > fileLength - file.Length) throw TextErrors.InvalidData(TextRef.Of("share.transfer.order"), "Send the blueprint pages in order.");
        file.Write(bytes);
    }
    /// <summary>The whole file, checked. Any thread: once complete, nothing more can be added.</summary>
    public byte[] Finish(CancellationToken cancel = default)
    {
        var bytes = Snapshot(); ShareFiles.Validate(bytes, maxCells, cancel); return bytes;
    }
    public byte[] Snapshot()
    {
        if (file is null || file.Length != fileLength) throw TextErrors.InvalidData(TextRef.Of("share.transfer.incomplete"), "The blueprint transfer is incomplete.");
        var bytes = file.ToArray();
        if (!bytes.AsSpan(0, headerLength).SequenceEqual(header.ToArray()) || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(hash, StringComparison.OrdinalIgnoreCase))
            throw TextErrors.InvalidData(TextRef.Of("share.transfer.changed"), "The blueprint changed during its transfer. Try again.");
        return bytes;
    }
    /// <summary>Nothing more is taken. A check that still reads the bytes off the tick keeps them until it ends.</summary>
    public void Dispose() => disposed = true;
}

/// <summary>Server-owned per-world transfer budget, one transfer per player: players never wait for each other's. Disconnect, world stop, idle timeout and explicit drop erase buffers.</summary>
public sealed class ShareTransferStore(Func<long>? clock = null) : IDisposable
{
    public const long IdleMilliseconds = 60_000;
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
        if (token.Length is < 1 or > 64 || entries.ContainsKey(player)) throw TextErrors.InvalidData(TextRef.Of("share.transfer.busy"), "A blueprint transfer is already running. Wait until it's done, or stop it first.");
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
