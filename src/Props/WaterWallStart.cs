using System.Numerics;
using Kiln;

namespace KilnShaper.Props;

/// <summary>One of Shaper's invisible walls that hold water, as the server has it.</summary>
/// <param name="Counted">The game's water goes round it already.</param>
internal sealed record WaterWall(EntityId Entity, InvisiblePiece Piece, WorldPosition At, Quaternion Turn, bool Counted);

/// <summary>What <see cref="WaterWallStart"/> asks of the running server. Tick thread only.</summary>
internal interface IWaterWallHost
{
    /// <summary>A world is there, and its water and its objects can be changed.</summary>
    bool Ready { get; }
    double CellSize { get; }
    WorldPosition Origin { get; }
    /// <summary>Everything in the world that keeps water out of its cells, the game's doors too.</summary>
    IReadOnlyList<EntityId> Parts();
    bool Exists(EntityId entity);
    /// <summary>One of <see cref="Parts"/>; <paramref name="wall"/> is null when it isn't Shaper's.</summary>
    /// <returns>False: it can't be read yet.</returns>
    bool Look(EntityId entity, out WaterWall? wall);
    /// <summary>Makes a wall nothing to the game's water for now, or what it is again, for the game to take in at its next step.</summary>
    void PassOver(WaterWall wall, bool passed);
    /// <summary>Whether the game has looked at a wall that is passed over since this was last asked.</summary>
    bool Looked(EntityId entity);
    /// <summary>Has the ground at a place loaded; changes nothing.</summary>
    Task Load(WorldPosition at);
    /// <summary>Done as soon as the game simulates the water at a place, or it won't.</summary>
    Task Wake(WorldPosition at);
}

/// <summary>Keeps the water beside slanted walls over a server start (1.14.0).
/// <para>When a wall comes into the world, the game moves the water out of the cells the wall covers. But where it doesn't simulate the
/// water at that moment, and at a start that is everywhere, it empties the whole upright box round the wall instead. For a wall along the
/// world's axes that is the same; round a slanted one it is most of the pool. So at the start such a wall is nothing to the water until
/// the game's world runs and the water round it is simulated: only then does the game take it in.</para></summary>
internal sealed class WaterWallStart(IWaterWallHost host, Func<long> clock, Action<string> log)
{
    /// <summary>How long after a world is there its walls are looked for: they come within the first seconds.</summary>
    internal const long WatchMs = 120_000;

    /// <summary>The game simulates water in squares of this many cells.</summary>
    internal const int AreaCells = 16;

    // The game's own test for a turn along the axes: a part this small is none.
    private const float None = .01f;

    private readonly HashSet<EntityId> seen = [];
    private readonly Dictionary<EntityId, WaterWall> waiting = [];
    private readonly List<Batch> batches = [];
    private long? until;
    private bool over;
    private int world;

    // Walls that came into the world together, until the game's world runs.
    private sealed class Batch(List<WaterWall> walls)
    {
        public readonly List<WaterWall> Walls = walls;
        public int Looks;
    }

    /// <summary>The walls that wait now.</summary>
    public int Waiting => waiting.Count;

    public void Tick()
    {
        if (over || !host.Ready) return;
        until ??= clock() + WatchMs;
        if (clock() > until)
        {
            over = true;
            seen.Clear();
            batches.Clear();
            foreach (var wall in waiting.Values.ToArray()) Free(wall);
            return;
        }
        List<WaterWall>? found = null;
        foreach (var part in host.Parts())
        {
            if (seen.Contains(part) || !host.Look(part, out var wall)) continue;
            seen.Add(part);
            if (wall is not { Counted: false } || !Slanted(wall.Turn)) continue;
            // in this very tick: the game takes in all there are as soon as it has loaded, a few ticks after they are in the world
            waiting[part] = wall;
            host.PassOver(wall, true);
            (found ??= []).Add(wall);
        }
        // It looks at them once when it has loaded, and after that with every step of its world. Between the two some ticks can go by in
        // which the water runs already and no wall is taken in: so not before the second look.
        for (int i = batches.Count - 1; i >= 0; i--)
        {
            var batch = batches[i];
            if (batch.Walls.Find(w => waiting.ContainsKey(w.Entity) && host.Exists(w.Entity)) is { } one && (!host.Looked(one.Entity) || ++batch.Looks < 2)) continue;
            batches.RemoveAt(i);
            _ = Settle(batch.Walls);
        }
        if (found is not null) batches.Add(new(found));
    }

    private async Task Settle(List<WaterWall> walls)
    {
        int mine = world;
        try
        {
            var areas = walls.ConvertAll(Areas);
            var places = new Dictionary<(int X, int Z), WorldPosition>();
            foreach (var (area, at) in areas.SelectMany(a => a)) places.TryAdd(area, at);
            // The ground first, everywhere: until a wall is taken in, the water that is simulated runs through it, so that must not
            // last longer than it takes.
            await Task.WhenAll(places.Values.Select(host.Load).ToArray());
            if (mine != world) return;
            var awake = places.ToDictionary(p => p.Key, p => host.Wake(p.Value));
            await Task.WhenAll(walls.Select(async (wall, i) =>
            {
                await Task.WhenAll(areas[i].Select(a => awake[a.Area]).ToArray());
                if (mine == world) Free(wall);
            }).ToArray());
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (mine == world) log($"Kiln Shaper: some water beside slanted invisible walls may be gone after this start ({e.Message}).");
        }
        finally
        {
            if (mine == world)
                foreach (var wall in walls) Free(wall);
        }
    }

    private void Free(WaterWall wall)
    {
        if (waiting.Remove(wall.Entity)) host.PassOver(wall, false);
    }

    /// <summary>The squares of water a wall's upright box reaches into, each with a place in both.</summary>
    internal List<((int X, int Z) Area, WorldPosition At)> Areas(WaterWall wall)
    {
        var half = PiecePlacing.Extent(wall.Turn, wall.Piece.Half);
        double cell = host.CellSize;
        var from = host.Origin;
        (int Low, int High, int Mid) Cells(double at, double reach, double start) =>
            ((int)Math.Floor((at - reach - start) / cell), (int)Math.Ceiling((at + reach - start) / cell) - 1, (int)Math.Floor((at - start) / cell));
        var x = Cells(wall.At.X, half.X, from.X);
        var z = Cells(wall.At.Z, half.Z, from.Z);
        var areas = new List<((int, int), WorldPosition)>();
        for (int ax = Math.Max(0, x.Low) / AreaCells; ax <= x.High / AreaCells; ax++)
            for (int az = Math.Max(0, z.Low) / AreaCells; az <= z.High / AreaCells; az++)
                areas.Add(((ax, az), new(In(x, ax, from.X), wall.At.Y, In(z, az, from.Z))));
        return areas;

        // the middle of the cell in the square that is nearest the wall's middle
        double In((int Low, int High, int Mid) cells, int area, double start) =>
            start + (Math.Clamp(cells.Mid, Math.Max(cells.Low, area * AreaCells), Math.Min(cells.High, area * AreaCells + AreaCells - 1)) + .5) * cell;
    }

    /// <summary>Whether the game goes by a wall's own shape, not by the upright box round it.</summary>
    internal static bool Slanted(Quaternion turn)
    {
        var m = Matrix4x4.CreateFromQuaternion(turn);
        return !(Along(m.M11, m.M12, m.M13) && Along(m.M21, m.M22, m.M23) && Along(m.M31, m.M32, m.M33));

        static bool Along(float a, float b, float c) => (Math.Abs(a) > None ? 1 : 0) + (Math.Abs(b) > None ? 1 : 0) + (Math.Abs(c) > None ? 1 : 0) == 1;
    }

    /// <summary>The server stops: the next world starts anew.</summary>
    public void Reset()
    {
        world++;
        (until, over) = (null, false);
        seen.Clear();
        waiting.Clear();
        batches.Clear();
    }

    /// <summary>Shaper goes while the server runs: no wall is left waiting.</summary>
    public void Release()
    {
        var left = waiting.Values.ToArray();
        Reset();
        foreach (var wall in left) host.PassOver(wall, false);
    }
}

/// <summary>The running server's.</summary>
[ServerOnly]
internal sealed class KilnWaterWallHost : IWaterWallHost
{
    private const string Part = "BlockWater";
    // The least the game's water knows.
    private static readonly double drop = 1.0 / Water.UnitsPerCell;
    private static readonly WaterOptions quiet = new()
    {
        Flags = BuildFlags.InBases | BuildFlags.Transient,
        Journal = false,
        Label = "Invisible walls that hold water",
        LoadTimeout = TimeSpan.FromSeconds(6),
        ColumnsPerStep = 64,
    };

    public bool Ready => World.Available && Build.Available && Water.Available && Grid is not null && Places is not null;
    public double CellSize => Grid!.CellSize;
    public WorldPosition Origin => Grid!.Origin;
    public IReadOnlyList<EntityId> Parts() => World.Find(Part);
    public bool Exists(EntityId entity) => World.Has(entity, Part);

    private static VoxelGrid? Grid => Capabilities.Is("kiln.build") ? Build.Grid : null;

    [RequiresCapability("kiln.build")]
    public bool Look(EntityId entity, out WaterWall? wall)
    {
        wall = null;
        if (Build.Prop(entity) is not { } prop) return false;
        if (InvisiblePieces.Find(prop.Template) is not { Water: true } piece) return true;
        if (Counted(entity) is not { } counted) return false;
        wall = new(entity, piece, prop.Position, prop.Rotation, counted);
        return true;
    }

    private bool? Counted(EntityId entity) =>
        Places is { } at && World.ReadBytes(entity, Part) is { } part && part.Length > at.Counted ? part[at.Counted] != 0 : null;

    // The game takes in every wall that isn't marked as taken in, and marks it. One whose box in the water is empty gets the mark and
    // nothing else. The box comes from the object's template at every start, and the mark is the running server's alone: neither is for the
    // save or the players. Kiln's tracked writes would land behind the game's own work, and at a start that comes too late.
    public void PassOver(WaterWall wall, bool passed)
    {
        if (Places is not { } at) return;
        World.WriteRaw(wall.Entity, Part, at.Size, passed ? default : wall.Piece.Cells);
        World.WriteRaw(wall.Entity, Part, at.Counted, (byte)0);
    }

    public bool Looked(EntityId entity)
    {
        if (Counted(entity) != true) return false;
        World.WriteRaw(entity, Part, Places!.Value.Counted, (byte)0);
        return true;
    }

    // Where the two are in this build of the game.
    private (int Counted, int Size)? Places => places ??= Found();
    private (int Counted, int Size)? places;

    private static (int, int)? Found()
    {
        if (!GameTypes.Available || GameTypes.Find(Part) is not { } type) return null;
        int counted = -1, size = -1;
        foreach (var part in type.Fields)
        {
            if (part.Name == "isRegisteredOnServer") counted = part.Offset;
            else if (part.Name == "customColliderSize") size = part.Offset;
        }
        return counted < 0 || size < 0 ? null : (counted, size);
    }

    [RequiresCapability("build.water")]
    public Task Load(WorldPosition at) => Water.Pour(at, drop, .25, quiet with { Flags = quiet.Flags | BuildFlags.DryRun });

    // A place whose water isn't simulated takes none: the game notes that somebody wants it, and Kiln tries again until it does.
    [RequiresCapability("build.water")]
    public async Task Wake(WorldPosition at)
    {
        var poured = await Water.Pour(at, drop, .25, quiet);
        if (poured.CellsAdded > 0) _ = await Water.Draw(at, poured.CellsAdded, .25, quiet);
    }
}
