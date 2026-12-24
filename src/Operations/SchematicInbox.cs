using Kiln;

namespace KilnShaper.Operations;

/// <summary>Schematics players have sent the server for this session, by name per player. M10 (sharing) receives the
/// chunked upload, checks the size and validates the bytes with M4's reader, then calls <see cref="Accept"/>; the schem
/// load and paste operations take a schematic from here (or from the server library) by name for the same player.
/// Nothing here is saved: a player's entries go when they leave, delete them or the world closes. Tick thread (thread-safe anyway).</summary>
public interface IServerSchematicInbox
{
    /// <summary>Keeps validated schematic bytes for <paramref name="player"/> under <paramref name="name"/> (replacing an
    /// entry of the same name, case-insensitive). False when the name is not allowed or the bytes alone are over the
    /// server's available budget; only the uploader's older entries make room otherwise.</summary>
    bool Accept(EntityId player, string name, byte[] validated);

    /// <summary>A player's schematic by name.</summary>
    bool TryGet(EntityId player, string name, out byte[] bytes);

    /// <summary>A player's schematic names, newest first.</summary>
    IReadOnlyList<string> Names(EntityId player);

    /// <summary>Drops one of a player's schematics.</summary>
    bool Remove(EntityId player, string name);

    /// <summary>Drops everything a player sent (they left).</summary>
    void Forget(EntityId player);

    /// <summary>Drops everything of every player (the world is closing).</summary>
    void Clear();
}

/// <summary>The default inbox: in memory, at most <see cref="MaxPerPlayer"/> schematics and <see cref="MaxBytesPerPlayer"/>
/// bytes per player, except that one larger schematic is kept on its own. Blueprints loaded from the player's PC make room
/// before copies that are only here. The server-wide budget
/// (<c>schematicMemoryMiB</c>) is shared: an upload drops only that player's oldest entries, never another player's.
/// An item that cannot fit even after dropping the uploader's older entries is refused without changing the inbox.</summary>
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

    /// <summary>How the panel's names for Blueprints it loads from the player's PC begin.</summary>
    internal const string PersonalPrefix = "personal-";

    private readonly object gate = new();
    private readonly Dictionary<uint, List<Entry>> players = [];
    private readonly Func<long> maxTotal;
    private long total;

    private sealed record Entry(string Name, byte[] Bytes);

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
        // 32.23 port: a Blueprint over the player's share is kept (their older ones go); only one over the whole server's
        // budget is refused, so the share is no size cap on one Blueprint.
        if (player.IsNone || !ValidName(name) || validated.Length == 0 || validated.Length > cap)
            return false;
        lock (gate)
        {
            players.TryGetValue(player.Value, out var list);
            long own = list?.Sum(e => (long)e.Bytes.Length) ?? 0;
            // Check before replacing anything: a refusal must preserve this player's old entry too.
            if (total - own + validated.Length > cap) return false;
            if (list is null) players[player.Value] = list = [];
            RemoveWhere(list, e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            list.Insert(0, new Entry(name, validated));
            total += validated.Length;
            // Only this player's oldest entries can make room, including for a blueprint over their usual share.
            while (list.Count > MaxPerPlayer || (list.Count > 1 &&
                (list.Sum(e => (long)e.Bytes.Length) > MaxBytesPerPlayer || total > cap)))
            {
                // Personal Blueprints the panel loaded go first: they are on the player's PC. The new entry stays in any case.
                int sent = list.FindLastIndex(e => e.Name.StartsWith(PersonalPrefix, StringComparison.OrdinalIgnoreCase));
                Drop(list, sent > 0 ? sent : list.Count - 1);
            }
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

    /// <inheritdoc/>
    public void Clear()
    {
        lock (gate) { players.Clear(); total = 0; }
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
