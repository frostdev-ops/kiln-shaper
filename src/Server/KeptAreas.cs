using Kiln;
using KilnShaper.Selections;

namespace KilnShaper.Server;

/// <summary>The areas Shaper's kept edits outside bases hold in the save. Kiln keeps the 16 m chunks its writes touch,
/// and at each save writes one box per group of neighbouring kept chunks outside the bases; the world list counts each
/// box as one more Flame Altar (Kiln build.md, "Kiln's boxes"). Kiln does not tell mods its boxes (KILN-ASKS: a kept-region
/// list), so this is Shaper's own estimate from the edits it made: chunks wholly inside a base the edit was allowed in
/// add nothing. Saved per world by the server (<see cref="Data"/>). Tick thread.</summary>
public sealed class KeptAreas
{
    /// <summary>Kiln's kept-chunk edge in metres.</summary>
    public const double ChunkMetres = 16;

    private readonly Dictionary<(int X, int Y, int Z), HashSet<ulong>> chunks = [];
    private double cellSize = 0.5;
    private IReadOnlyList<KeptArea>? areas; // worked out once per change: the panel's pages ask for the count each time

    /// <summary>Cells along a chunk's edge (32 at 0.5 m cells).</summary>
    public int ChunkCells => Math.Max(1, (int)Math.Round(ChunkMetres / cellSize));

    /// <summary>Sets the grid's cell size (from the world).</summary>
    public void UseCellSize(double metres)
    {
        if (double.IsFinite(metres) && metres > 0) cellSize = metres;
    }

    /// <summary>Kept chunks known.</summary>
    public int Chunks => chunks.Count;

    /// <summary>The list changed (a chunk or an owner) since it was last saved or loaded.</summary>
    public bool Unsaved { get; private set; }

    private void Changed()
    {
        areas = null;
        Unsaved = true;
    }

    /// <summary>Records a kept edit of <paramref name="box"/> by <paramref name="owner"/> (a SteamID64, 0 when unknown);
    /// chunks wholly inside one of <paramref name="baseAreas"/> are left out. Returns the chunks added.</summary>
    public int Record(CellBox box, ulong owner, IReadOnlyList<CellBox>? baseAreas = null)
    {
        if (box.IsEmpty) return 0;
        int added = 0;
        bool changed = false;
        foreach (var c in ChunksOf(box))
        {
            var area = ChunkBox(c);
            if (baseAreas is not null && baseAreas.Any(b => Inside(area, b))) continue;
            if (!chunks.TryGetValue(c, out var owners)) { chunks[c] = owners = []; added++; }
            changed |= owners.Add(owner);
        }
        if (changed) Changed();
        return added;
    }

    /// <summary>The areas: groups of neighbouring kept chunks (sharing a face, an edge or a corner), each as its bounds in
    /// cells, the chunks in it and who edited them; largest first.</summary>
    public IReadOnlyList<KeptArea> Areas() => areas ??= Group();

    private KeptArea[] Group()
    {
        var left = new HashSet<(int, int, int)>(chunks.Keys);
        var result = new List<KeptArea>();
        foreach (var start in chunks.Keys)
        {
            if (!left.Remove(start)) continue; // in an area already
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
                    if (left.Remove(n)) queue.Enqueue(n);
                }
            }
            var bounds = members.Select(ChunkBox).Aggregate(BoxMath.Union);
            var owners = members.SelectMany(m => chunks[m]).Distinct().OrderBy(o => o).ToArray();
            result.Add(new KeptArea(bounds, members.Count, owners));
        }
        return result.OrderByDescending(a => a.Chunks).ThenBy(a => a.Bounds.X).ThenBy(a => a.Bounds.Z).ToArray();
    }

    /// <summary>How many areas there are (the extra Flame Altars Shaper's edits add, as far as Shaper knows).</summary>
    public int Count => Areas().Count;

    /// <summary>Forgets the chunks that overlap <paramref name="box"/> (after <c>Build.Release</c>). Returns how many.</summary>
    public int Forget(CellBox box)
    {
        int n = 0;
        foreach (var c in ChunksOf(box))
            if (chunks.Remove(c)) n++;
        if (n > 0) Changed();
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

    private static bool Inside(CellBox a, CellBox b) =>
        a.X >= b.X && a.Y >= b.Y && a.Z >= b.Z && (long)a.X + a.SizeX <= (long)b.X + b.SizeX &&
        (long)a.Y + a.SizeY <= (long)b.Y + b.SizeY && (long)a.Z + a.SizeZ <= (long)b.Z + b.SizeZ;
}

/// <summary>One kept area.</summary>
/// <param name="Bounds">Its bounds in cells (whole chunks).</param>
/// <param name="Chunks">Kept chunks in it.</param>
/// <param name="Owners">SteamID64s of the players whose edits keep it (0: unknown).</param>
public sealed record KeptArea(CellBox Bounds, int Chunks, IReadOnlyList<ulong> Owners);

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
