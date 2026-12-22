using Kiln;
using KilnShaper.Selections;

namespace KilnShaper.Server;

/// <summary>The areas outside bases that the world's save keeps because of edits. Kiln keeps the 16 m chunks its writes touch,
/// and at each save writes one box per group of neighbouring kept chunks outside the bases; the world list counts each box as
/// one more Flame Altar (Kiln build.md, "Kiln's boxes").
/// <para>Which chunks those are comes from Kiln (<c>Build.KeptChunks</c>, <see cref="IShaperWorld.KeptChunks"/>). Kiln doesn't
/// know who edited them, so Shaper marks the chunks its players wrote and saves the marks with the world
/// (<see cref="Data"/>): only the players whose edits keep an area may release it. When Kiln can't tell its chunks, the
/// marked ones count.</para>Tick thread.</summary>
/// <param name="kiln">Kiln's list, or null when it can't tell.</param>
/// <param name="clockMs">A clock in ms (tests).</param>
public sealed class KeptAreas(Func<IReadOnlyList<KeptChunk>?>? kiln = null, Func<long>? clockMs = null)
{
    /// <summary>Kiln's kept-chunk edge in metres.</summary>
    public const double ChunkMetres = 16;

    /// <summary>Kiln's list is read again after this long (another mod's edit or a base changes it too), or at once after a
    /// change here.</summary>
    public const long RereadMs = 2000;

    private readonly Func<long> clock = clockMs ?? (static () => Environment.TickCount64);
    private readonly Dictionary<(int X, int Y, int Z), HashSet<ulong>> chunks = []; // marked: who edited it
    private (int X, int Y, int Z)[]? kept; // Kiln's, outside bases; null: it can't tell
    private long? readMs;
    private double cellSize = 0.5;
    private IReadOnlyList<KeptArea>? areas; // worked out once per change: the panel's pages ask for the count each time

    /// <summary>Whether the areas come from Kiln's list where it has one (the server's do; tests).</summary>
    internal bool AsksKiln => kiln is not null;

    /// <summary>Cells along a chunk's edge (32 at 0.5 m cells).</summary>
    public int ChunkCells => Math.Max(1, (int)Math.Round(ChunkMetres / cellSize));

    /// <summary>Sets the grid's cell size (from the world).</summary>
    public void UseCellSize(double metres)
    {
        if (double.IsFinite(metres) && metres > 0) cellSize = metres;
    }

    /// <summary>Chunks marked with who edited them.</summary>
    public int Chunks => chunks.Count;

    /// <summary>The marks changed (a chunk or an owner) since they were last saved or loaded.</summary>
    public bool Unsaved { get; private set; }

    private void Changed()
    {
        areas = null;
        readMs = null;
        Unsaved = true;
    }

    /// <summary>Marks the chunks of a kept edit of <paramref name="box"/> by <paramref name="owner"/> (a SteamID64, 0 when
    /// unknown). Returns the chunks added.
    /// <para>With <paramref name="baseAreas"/> the box is a guess: the edit's whole area, not a write Kiln told of
    /// (<see cref="RequestPipeline.Wrote"/>). It counts only while Kiln can't list its chunks, else ground the edit never
    /// changed would become this player's. Chunks wholly inside one of the bases are left out.</para>
    /// <para>With <paramref name="reach"/> those a shaped edit doesn't reach are left out: Kiln tells of the box around a
    /// write, and what it keeps in the middle of a ring can be somebody else's.</para></summary>
    public int Record(CellBox box, ulong owner, IReadOnlyList<CellBox>? baseAreas = null, FootprintReach? reach = null)
    {
        if (box.IsEmpty || baseAreas is not null && KilnTells()) return 0;
        int added = 0;
        bool changed = false;
        foreach (var c in ChunksOf(box))
        {
            if (chunks.TryGetValue(c, out var owners) && owners.Contains(owner)) continue;
            var area = ChunkBox(c);
            if (baseAreas is not null && baseAreas.Any(b => Inside(area, b))) continue;
            if (reach is not null && !reach.ReachesOnce(area)) continue;
            if (owners is null) { chunks[c] = owners = []; added++; }
            changed |= owners.Add(owner);
        }
        if (changed) Changed();
        return added;
    }

    /// <summary>The areas: groups of neighbouring kept chunks (sharing a face, an edge or a corner), each as its bounds in
    /// cells, the chunks in it and who edited them; largest first. Chunks no Shaper edit is known for (another mod's, or from
    /// before a lost list) are areas of their own, for admins, so they never cost a player the right to theirs.</summary>
    public IReadOnlyList<KeptArea> Areas()
    {
        ReadKiln();
        return areas ??= Group();
    }

    private bool KilnTells()
    {
        ReadKiln();
        return kept is not null;
    }

    private void ReadKiln()
    {
        long now = clock();
        if (kiln is null || readMs is { } at && now - at < RereadMs) return;
        readMs = now;
        var list = kiln();
        var outside = list?.Where(c => c.SavedByBase != true).Select(c => (c.X, c.Y, c.Z)).ToArray();
        if ((kept is null) != (outside is null) || kept is not null && !kept.AsSpan().SequenceEqual(outside))
        {
            kept = outside;
            areas = null;
        }
        // A chunk Kiln doesn't keep any more loses its marks: whoever edits there next starts anew. An empty list proves
        // nothing (a world just opening).
        if (list is not { Count: > 0 }) return;
        var known = list.Select(c => (c.X, c.Y, c.Z)).ToHashSet();
        foreach (var gone in chunks.Keys.Where(c => !known.Contains(c)).ToArray())
        {
            chunks.Remove(gone);
            Unsaved = true;
        }
    }

    private KeptArea[] Group()
    {
        IReadOnlyCollection<(int X, int Y, int Z)> all = kept is not null ? kept : chunks.Keys;
        var left = new HashSet<(int X, int Y, int Z)>(all);
        var result = new List<KeptArea>();
        foreach (var start in all)
        {
            if (!left.Remove(start)) continue; // in an area already
            bool marked = chunks.ContainsKey(start);
            var queue = new Queue<(int X, int Y, int Z)>([start]);
            var members = new List<(int X, int Y, int Z)>();
            while (queue.Count > 0)
            {
                var c = queue.Dequeue();
                members.Add(c);
                for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    var n = (c.X + dx, c.Y + dy, c.Z + dz);
                    if (left.Contains(n) && chunks.ContainsKey(n) == marked) { left.Remove(n); queue.Enqueue(n); }
                }
            }
            members.Sort();
            var parts = members.Select(ChunkBox).ToArray();
            ulong[] owners = marked ? members.SelectMany(m => chunks[m]).Distinct().OrderBy(o => o).ToArray() : [0];
            result.Add(new KeptArea(parts.Aggregate(BoxMath.Union), members.Count, owners) { Parts = parts });
        }
        return result.OrderByDescending(a => a.Chunks).ThenBy(a => a.Bounds.X).ThenBy(a => a.Bounds.Z).ToArray();
    }

    /// <summary>How many areas there are (the extra Flame Altars in the world list).</summary>
    public int Count => Areas().Count;

    /// <summary>Forgets the chunks that overlap <paramref name="box"/> (after <c>Build.Release</c>). Returns how many.</summary>
    public int Forget(CellBox box)
    {
        int n = 0;
        foreach (var c in ChunksOf(box))
            if (chunks.Remove(c)) n++;
        if (n > 0) Changed();
        readMs = null; // Kiln's list changed too, whoever's chunks they were
        return n;
    }

    /// <summary>Forgets everything (a new world).</summary>
    public void Clear() => Load(null);

    /// <summary>The list as saved data.</summary>
    public KeptAreasData Data() => new()
    {
        Chunks = chunks.Select(kv => new KeptChunkData { X = kv.Key.X, Y = kv.Key.Y, Z = kv.Key.Z, Owners = kv.Value.OrderBy(o => o).ToList() })
            .OrderBy(c => c.X).ThenBy(c => c.Y).ThenBy(c => c.Z).ToList(),
    };

    /// <summary>The list was saved as it is now.</summary>
    public void Saved() => Unsaved = false;

    /// <summary>Replaces the list with saved data.</summary>
    public void Load(KeptAreasData? data)
    {
        chunks.Clear();
        areas = null;
        kept = null;
        readMs = null;
        Unsaved = false;
        if (data?.Chunks is null) return;
        foreach (var c in data.Chunks) chunks[(c.X, c.Y, c.Z)] = [.. c.Owners ?? []];
    }

    private IEnumerable<(int X, int Y, int Z)> ChunksOf(CellBox box)
    {
        if (box.IsEmpty) yield break;
        int n = ChunkCells;
        int x0 = Floor(box.X, n), y0 = Floor(box.Y, n), z0 = Floor(box.Z, n);
        int x1 = Floor(box.End.X - 1, n), y1 = Floor(box.End.Y - 1, n), z1 = Floor(box.End.Z - 1, n);
        for (int x = x0; x <= x1; x++)
        for (int y = y0; y <= y1; y++)
        for (int z = z0; z <= z1; z++)
            yield return (x, y, z);
    }

    private CellBox ChunkBox((int X, int Y, int Z) c)
    {
        int n = ChunkCells;
        return new CellBox(c.X * n, c.Y * n, c.Z * n, n, n, n);
    }

    private static int Floor(int v, int n) => (int)Math.Floor(v / (double)n);

    internal static bool Inside(CellBox a, CellBox b) =>
        a.X >= b.X && a.Y >= b.Y && a.Z >= b.Z && (long)a.X + a.SizeX <= (long)b.X + b.SizeX &&
        (long)a.Y + a.SizeY <= (long)b.Y + b.SizeY && (long)a.Z + a.SizeZ <= (long)b.Z + b.SizeZ;
}

/// <summary>One kept area.</summary>
/// <param name="Bounds">Its bounds in cells (whole chunks).</param>
/// <param name="Chunks">Kept chunks in it.</param>
/// <param name="Owners">SteamID64s of the players whose edits keep it (0: unknown).</param>
public sealed record KeptArea(CellBox Bounds, int Chunks, IReadOnlyList<ulong> Owners)
{
    /// <summary>The kept chunks in it, one box each (<see cref="Bounds"/> can hold ground between them that isn't kept).</summary>
    public IReadOnlyList<CellBox> Parts { get; init; } = [];
}

/// <summary>Saved form of <see cref="KeptAreas"/> (WorldData).</summary>
public sealed class KeptAreasData
{
    /// <summary>The kept chunks.</summary>
    public List<KeptChunkData> Chunks { get; set; } = [];
}

/// <summary>One saved kept chunk.</summary>
public sealed class KeptChunkData
{
    /// <summary>Chunk x.</summary>
    public int X { get; set; }

    /// <summary>Chunk y.</summary>
    public int Y { get; set; }

    /// <summary>Chunk z.</summary>
    public int Z { get; set; }

    /// <summary>Who edited it.</summary>
    public List<ulong> Owners { get; set; } = [];
}
