using Kiln;

namespace KilnShaper.Operations;

/// <summary>Schematics players have sent the server for this session, by name per player. M10 (sharing) receives the
/// chunked upload, checks the size and validates the bytes with M4's reader, then calls <see cref="Accept"/>; the schem
/// load and paste operations take a schematic from here (or from the server library) by name for the same player.
/// Nothing here is saved: a player's entries go when they leave. Tick thread (thread-safe anyway).</summary>
public interface IServerSchematicInbox
{
    /// <summary>Keeps validated schematic bytes for <paramref name="player"/> under <paramref name="name"/> (replacing an
    /// entry of the same name, case-insensitive). False when the name is not allowed or the bytes alone are over the
    /// per-player budget; older entries make room otherwise.</summary>
    bool Accept(EntityId player, string name, byte[] validated);

    /// <summary>A player's schematic by name.</summary>
    bool TryGet(EntityId player, string name, out byte[] bytes);

    /// <summary>A player's schematic names, newest first.</summary>
    IReadOnlyList<string> Names(EntityId player);

    /// <summary>Drops one of a player's schematics.</summary>
    bool Remove(EntityId player, string name);

    /// <summary>Drops everything a player sent (they left).</summary>
    void Forget(EntityId player);
}

/// <summary>The default inbox: in memory, at most <see cref="MaxPerPlayer"/> schematics and <see cref="MaxBytesPerPlayer"/>
/// bytes per player, and at most the server-wide budget (<c>schematicMemoryMiB</c>) for everyone together. The oldest go
/// first: a player's own when they are over their share, anyone's when the server is full. Only an item larger than a
/// budget on its own is refused.</summary>
public sealed class MemorySchematicInbox : IServerSchematicInbox
{
    /// <summary>Default schematics kept per player.</summary>
    public const int DefaultMaxPerPlayer = 8;

    /// <summary>Default bytes kept per player (32 MiB).</summary>
    public const long DefaultMaxBytesPerPlayer = 32L << 20;

    /// <summary>Default bytes kept for all players together (256 MiB).</summary>
    public const long DefaultMaxBytesTotal = 256L << 20;

    /// <summary>The longest name.</summary>
    public const int MaxName = 64;

    private readonly object gate = new();
    private readonly Dictionary<uint, List<Entry>> players = [];
    private readonly Func<long> maxTotal;
    private long sequence, total;

    private sealed record Entry(string Name, byte[] Bytes, long Order);

    /// <summary>Builds an inbox; <paramref name="maxBytesTotal"/> is read on every upload (the server setting).</summary>
    public MemorySchematicInbox(int maxPerPlayer = DefaultMaxPerPlayer, long maxBytesPerPlayer = DefaultMaxBytesPerPlayer,
        Func<long>? maxBytesTotal = null)
    {
        MaxPerPlayer = Math.Max(1, maxPerPlayer);
        MaxBytesPerPlayer = Math.Max(1, maxBytesPerPlayer);
        maxTotal = maxBytesTotal ?? (() => DefaultMaxBytesTotal);
    }

    /// <summary>Schematics kept per player.</summary>
    public int MaxPerPlayer { get; }

    /// <summary>Bytes kept per player.</summary>
    public long MaxBytesPerPlayer { get; }

    /// <summary>Bytes kept for all players together now.</summary>
    public long MaxBytesTotal => Math.Max(1, maxTotal());

    /// <summary>Bytes held now, all players together.</summary>
    public long BytesHeld
    {
        get { lock (gate) return total; }
    }

    /// <summary>Whether <paramref name="name"/> may name a schematic: 1–64 characters, no control characters, not only spaces.</summary>
    public static bool ValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= MaxName && !name.Any(char.IsControl);

    /// <inheritdoc/>
    public bool Accept(EntityId player, string name, byte[] validated)
    {
        ArgumentNullException.ThrowIfNull(validated);
        long cap = MaxBytesTotal;
        if (player.IsNone || !ValidName(name) || validated.Length == 0 || validated.Length > MaxBytesPerPlayer || validated.Length > cap)
            return false;
        lock (gate)
        {
            if (!players.TryGetValue(player.Value, out var list)) players[player.Value] = list = [];
            RemoveWhere(list, e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            list.Insert(0, new Entry(name, validated, ++sequence));
            total += validated.Length;
            // The player's own share first, then the server's budget (anyone's oldest).
            while (list.Count > MaxPerPlayer || list.Sum(e => (long)e.Bytes.Length) > MaxBytesPerPlayer) Drop(list, list.Count - 1);
            while (total > cap)
            {
                List<Entry>? oldestList = null;
                int oldestAt = -1;
                foreach (var l in players.Values)
                    if (l.Count > 0 && (oldestList is null || l[^1].Order < oldestList[oldestAt].Order))
                    {
                        oldestList = l;
                        oldestAt = l.Count - 1;
                    }
                if (oldestList is null) break;
                Drop(oldestList, oldestAt);
            }
            foreach (var key in players.Where(kv => kv.Value.Count == 0).Select(kv => kv.Key).ToArray()) players.Remove(key);
            return true;
        }
    }

    /// <inheritdoc/>
    public bool TryGet(EntityId player, string name, out byte[] bytes)
    {
        lock (gate)
        {
            bytes = [];
            if (!players.TryGetValue(player.Value, out var list)) return false;
            foreach (var e in list)
                if (e.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    bytes = e.Bytes;
                    return true;
                }
            return false;
        }
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> Names(EntityId player)
    {
        lock (gate) return players.TryGetValue(player.Value, out var list) ? list.Select(e => e.Name).ToArray() : [];
    }

    /// <inheritdoc/>
    public bool Remove(EntityId player, string name)
    {
        lock (gate)
            return players.TryGetValue(player.Value, out var list) &&
                   RemoveWhere(list, e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) > 0;
    }

    /// <inheritdoc/>
    public void Forget(EntityId player)
    {
        lock (gate)
            if (players.Remove(player.Value, out var list))
                total -= list.Sum(e => (long)e.Bytes.Length);
    }

    private int RemoveWhere(List<Entry> list, Predicate<Entry> match)
    {
        int n = 0;
        for (int i = list.Count - 1; i >= 0; i--)
            if (match(list[i]))
            {
                Drop(list, i);
                n++;
            }
        return n;
    }

    private void Drop(List<Entry> list, int at)
    {
        total -= list[at].Bytes.Length;
        list.RemoveAt(at);
    }
}
