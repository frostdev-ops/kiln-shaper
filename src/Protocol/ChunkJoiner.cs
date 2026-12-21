namespace KilnShaper.Protocol;

/// <summary>Joins <see cref="ShaperChunk"/> parts into payloads (a schematic upload, a clipboard), per payload id, with a
/// size cap. Parts must arrive in order; a part out of order or over the cap drops the payload. A payload costs the bytes
/// that arrived, not the size its first part claims, and only the newest <see cref="MaxPending"/> are kept, so a client
/// can't fill the receiver's memory with payloads it never finishes.</summary>
public sealed class ChunkJoiner(int maxBytes = ChunkJoiner.DefaultMaxBytes)
{
    /// <summary>The default cap: 8 MiB.</summary>
    public const int DefaultMaxBytes = 8 << 20;

    /// <summary>The most payloads received at the same time; starting one more drops the oldest.</summary>
    public const int MaxPending = 2;

    private sealed record Payload(uint Id, int TotalBytes, MemoryStream Bytes)
    {
        public int Next { get; set; }
    }

    // Oldest first.
    private readonly List<Payload> pending = [];

    /// <summary>Payloads being received.</summary>
    public int Pending => pending.Count;

    /// <summary>The memory the payloads being received hold, in bytes.</summary>
    public long Buffered => pending.Sum(p => (long)p.Bytes.Capacity);

    /// <summary>Adds a part; returns the whole payload when this part completes it, else null. <paramref name="error"/>
    /// says why a payload was dropped.</summary>
    public byte[]? Add(ShaperChunk c, out string? error)
    {
        error = null;
        int at = pending.FindIndex(p => p.Id == c.Id);
        if (c.Count <= 0 || c.Index < 0 || c.Index >= c.Count || c.TotalBytes < 0 || c.TotalBytes > maxBytes)
        {
            if (at >= 0) pending.RemoveAt(at);
            error = $"payload {c.Id}: part {c.Index} of {c.Count}, {c.TotalBytes} bytes";
            return null;
        }
        if (c.Index == 0)
        {
            if (at >= 0) pending.RemoveAt(at);
            if (pending.Count >= MaxPending) pending.RemoveAt(0);
            at = pending.Count;
            pending.Add(new Payload(c.Id, c.TotalBytes, new MemoryStream()));
        }
        if (at < 0 || pending[at] is not { } p || p.Next != c.Index || p.TotalBytes != c.TotalBytes ||
            p.Bytes.Length + c.Data.Length > c.TotalBytes)
        {
            if (at >= 0) pending.RemoveAt(at);
            error = $"payload {c.Id}: part {c.Index} out of order or too long";
            return null;
        }
        p.Bytes.Write(c.Data);
        p.Next++;
        if (p.Next < c.Count) return null;
        pending.RemoveAt(at);
        if (p.Bytes.Length != c.TotalBytes)
        {
            error = $"payload {c.Id}: {p.Bytes.Length} of {c.TotalBytes} bytes";
            return null;
        }
        return p.Bytes.ToArray();
    }

    /// <summary>Splits a payload into parts of at most <see cref="ShaperProtocol.ChunkBytes"/>.</summary>
    public static IReadOnlyList<ShaperChunk> Split(uint id, ReadOnlySpan<byte> payload, int partBytes = ShaperProtocol.ChunkBytes)
    {
        int count = Math.Max(1, (payload.Length + partBytes - 1) / partBytes);
        var parts = new ShaperChunk[count];
        for (int i = 0; i < count; i++)
        {
            int start = i * partBytes;
            parts[i] = new ShaperChunk(id, i, count, payload.Length, payload.Slice(start, Math.Min(partBytes, payload.Length - start)).ToArray());
        }
        return parts;
    }

    /// <summary>Drops everything.</summary>
    public void Clear() => pending.Clear();
}
