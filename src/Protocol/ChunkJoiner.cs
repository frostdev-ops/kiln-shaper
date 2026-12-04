namespace KilnShaper.Protocol;

/// <summary>Joins <see cref="ShaperChunk"/> parts into payloads (a schematic upload, a clipboard), per payload id, with a
/// size cap. Parts must arrive in order; a part out of order or over the cap drops the payload.</summary>
public sealed class ChunkJoiner(int maxBytes = ChunkJoiner.DefaultMaxBytes)
{
    /// <summary>The default cap: 8 MiB.</summary>
    public const int DefaultMaxBytes = 8 << 20;

    private readonly Dictionary<uint, (byte[] Buffer, int Next, int Written)> pending = [];

    /// <summary>Payloads being received.</summary>
    public int Pending => pending.Count;

    /// <summary>Adds a part; returns the whole payload when this part completes it, else null. <paramref name="error"/>
    /// says why a payload was dropped.</summary>
    public byte[]? Add(ShaperChunk c, out string? error)
    {
        error = null;
        if (c.Count <= 0 || c.Index < 0 || c.Index >= c.Count || c.TotalBytes < 0 || c.TotalBytes > maxBytes)
        {
            pending.Remove(c.Id);
            error = $"payload {c.Id}: part {c.Index} of {c.Count}, {c.TotalBytes} bytes";
            return null;
        }
        if (c.Index == 0) pending[c.Id] = (new byte[c.TotalBytes], 0, 0);
        if (!pending.TryGetValue(c.Id, out var p) || p.Next != c.Index || p.Buffer.Length != c.TotalBytes ||
            p.Written + c.Data.Length > c.TotalBytes)
        {
            pending.Remove(c.Id);
            error = $"payload {c.Id}: part {c.Index} out of order or too long";
            return null;
        }
        c.Data.CopyTo(p.Buffer, p.Written);
        p = (p.Buffer, p.Next + 1, p.Written + c.Data.Length);
        if (p.Next < c.Count)
        {
            pending[c.Id] = p;
            return null;
        }
        pending.Remove(c.Id);
        if (p.Written != c.TotalBytes)
        {
            error = $"payload {c.Id}: {p.Written} of {c.TotalBytes} bytes";
            return null;
        }
        return p.Buffer;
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
