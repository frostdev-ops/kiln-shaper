using System.Numerics;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper.Tests.Fakes;

/// <summary>A world that records what Shaper asked of it.</summary>
public sealed class FakeWorld : IShaperWorld
{
    public bool Available { get; set; } = true;
    public string WhyUnavailable { get; set; } = "";
    public Action? OnGridRead { get; set; }
    public double CellSize { get { OnGridRead?.Invoke(); return 0.5; } }
    public WorldPosition Origin { get { OnGridRead?.Invoke(); return default; } }
    /// <summary>The cells the world has; null: no edge.</summary>
    public CellBox? Extent { get; set; }
    public CellPos CellOf(WorldPosition p) => new((int)Math.Floor(p.X / 0.5), (int)Math.Floor(p.Y / 0.5), (int)Math.Floor(p.Z / 0.5));
    public WorldPosition CornerOf(CellPos c) => new(c.X * 0.5, c.Y * 0.5, c.Z * 0.5);

    public List<(CellBox Box, EditSettings Settings)> Jobs { get; } = [];
    public List<string> Undos { get; } = [];
    public List<string> Redos { get; } = [];
    public List<string> Forgotten { get; } = [];
    public List<(string Owner, int Entries, long Cells)> Depths { get; } = [];
    public List<CellBox> Released { get; } = [];
    public HistoryStep? NextUndo { get; set; } = new(1, "Fill", 10, 0, true, "");
    public TaskCompletionSource<JobOutcome>? Hold { get; set; }
    public FakeJob? LastJob { get; private set; }

    /// <summary>The world's cells (absent: air). Read by <see cref="ReadAsync"/>; written by jobs when <see cref="ApplyEdits"/>.</summary>
    public Dictionary<CellPos, Voxel> Cells { get; } = [];
    public bool ApplyEdits { get; set; }
    /// <summary>Opt-in transaction recording and compare-on-reversal for tests that check actual undo/redo.</summary>
    public FakeCellHistory? CellHistory { get; set; }
    public Dictionary<CellPos, Voxel> Written { get; } = [];
    public List<CellBox> Reads { get; } = [];
    /// <summary>Runs just before a job writes (someone else changing cells after the read).</summary>
    public Action? BeforeJob { get; set; }
    public Dictionary<CellPos, bool> Blocks { get; } = [];

    /// <summary>Kiln.Build's box check (Build.CheckBox at 7e64d38d): Load, Read, ReadAsync and WriteIfUnchanged refuse a box over
    /// 4,194,304 cells or 4,096 per axis with an ArgumentException.</summary>
    public static ArgumentException? KilnBoxRefusal(CellBox box) =>
        box.IsEmpty || box.SizeX > 4096 || box.SizeY > 4096 || box.SizeZ > 4096 || box.Count > (1 << 22)
            ? new ArgumentException($"cell box {box} is empty or too big (at most 4096 per axis, 4194304 cells)", nameof(box)) : null;

    public Task<Voxel[]> ReadAsync(CellBox box)
    {
        if (KilnBoxRefusal(box) is { } refused) return Task.FromException<Voxel[]>(refused);
        Reads.Add(box);
        var cells = new Voxel[box.Count];
        int i = 0;
        for (int z = box.Z; z < box.Z + box.SizeZ; z++)
        for (int y = box.Y; y < box.Y + box.SizeY; y++)
        for (int x = box.X; x < box.X + box.SizeX; x++)
            cells[i++] = Cells.TryGetValue(new CellPos(x, y, z), out var v) ? v : default;
        return Task.FromResult(cells);
    }

    public bool? BlockOccupied(CellPos cell)
    {
        BlockAsks++;
        return Blocks.TryGetValue(cell, out var b) ? b : null;
    }

    /// <summary>BlockOccupied calls so far.</summary>
    public int BlockAsks { get; private set; }

    /// <summary>True: a voxel alone tells a block (Kiln.Build's BlockAt adds nothing), so Shaper asks no BlockOccupied.</summary>
    public bool OccupancyFromVoxel { get; set; }

    /// <summary>What the voxel ray counts as ground; null: a cell of <see cref="Cells"/> with some fill.</summary>
    public Func<CellPos, bool>? Solid { get; set; }
    /// <summary>False: the ray can't tell (Kiln.Queries off, the area not loaded).</summary>
    public bool RaysKnown { get; set; } = true;
    public string RaysUnknownBecause { get; set; } = "not loaded";
    public List<(WorldPosition From, WorldPosition To)> Rays { get; } = [];

    /// <summary>An exact walk through the 0.5 m cells: the point where the segment enters the first solid cell.</summary>
    public ShaperRayAnswer CastRay(WorldPosition from, WorldPosition to)
    {
        Rays.Add((from, to));
        if (!RaysKnown) return ShaperRayAnswer.Unknown(RaysUnknownBecause);
        bool IsSolid(CellPos c) => Solid?.Invoke(c) ?? (Cells.TryGetValue(c, out var v) && v.Fill > 0);
        double[] o = [from.X, from.Y, from.Z], d = [to.X - from.X, to.Y - from.Y, to.Z - from.Z];
        double length = Math.Sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]);
        for (int i = 0; i < 3; i++) d[i] /= length;
        var cell = CellOf(from);
        int[] c = [cell.X, cell.Y, cell.Z], step = new int[3];
        double[] next = new double[3], delta = new double[3];
        for (int i = 0; i < 3; i++)
        {
            step[i] = Math.Sign(d[i]);
            delta[i] = step[i] == 0 ? double.PositiveInfinity : 0.5 / Math.Abs(d[i]);
            double edge = (c[i] + (step[i] > 0 ? 1 : 0)) * 0.5;
            next[i] = step[i] == 0 ? double.PositiveInfinity : (edge - o[i]) / d[i];
        }
        if (IsSolid(cell)) return ShaperRayAnswer.At(from);
        while (true)
        {
            int axis = next[0] <= next[1] && next[0] <= next[2] ? 0 : next[1] <= next[2] ? 1 : 2;
            double t = next[axis];
            if (t > length) return ShaperRayAnswer.Clear;
            c[axis] += step[axis];
            next[axis] += delta[axis];
            if (IsSolid(new CellPos(c[0], c[1], c[2])))
                return ShaperRayAnswer.At(new WorldPosition(o[0] + d[0] * t, o[1] + d[1] * t, o[2] + d[2] * t));
        }
    }

    /// <summary>The thread each job started on (perf-mod: always the tick).</summary>
    public List<int> JobThreads { get; } = [];

    public IShaperJob StartJob(CellBox box, Func<CellPos, Voxel, Voxel> edit, EditSettings settings)
    {
        Jobs.Add((box, settings));
        JobThreads.Add(Environment.CurrentManagedThreadId);
        if (ApplyEdits)
        {
            BeforeJob?.Invoke();
            for (int z = box.Z; z < box.Z + box.SizeZ; z++)
            for (int y = box.Y; y < box.Y + box.SizeY; y++)
            for (int x = box.X; x < box.X + box.SizeX; x++)
            {
                var p = new CellPos(x, y, z);
                var before = Cells.TryGetValue(p, out var v) ? v : default;
                var after = edit(p, before);
                if (after.Raw == before.Raw) continue;
                Cells[p] = after;
                Written[p] = after;
            }
        }
        LastJob = new FakeJob(box.Count, Hold?.Task ?? Task.FromResult(new JobOutcome(true, false, false, 42, box.Count, "")))
        { Options = OptionsFor(settings) };
        return LastJob;
    }

    // ---- perf-mod: direct cells (Kiln.Build's Load, Read, WriteIfUnchanged in one transaction) ----

    /// <summary>True: Shaper reads in blocks and writes chunk by chunk through a group, as on Kiln.Build.</summary>
    public bool DirectCells { get; set; }
    public bool LoadResult { get; set; } = true;
    public List<CellBox> DirectReads { get; } = [];
    public List<(CellBox Box, int Cells, long Changed, CellWriteRefusal Refusal, long Tick)> ChunkWrites { get; } = [];
    public List<FakeGroup> Groups { get; } = [];
    /// <summary>Runs before each chunk write (someone else changing cells meanwhile).</summary>
    public Action<CellBox>? BeforeWrite { get; set; }
    /// <summary>Refuses writes into this box as the world would (a zone).</summary>
    public CellBox? RefuseIn { get; set; }
    /// <summary>The tick the writes land in (a test's nextTick advances it).</summary>
    public long Tick { get; set; }

    /// <summary>Every box a load waited for.</summary>
    public List<CellBox> Loads { get; } = [];

    public Task<bool> LoadAsync(CellBox box)
    {
        if (KilnBoxRefusal(box) is { } refused) return Task.FromException<bool>(refused);
        Loads.Add(box);
        OnLoad?.Invoke(box);
        return Task.FromResult(LoadResult);
    }

    public Voxel[] Read(CellBox box)
    {
        if (KilnBoxRefusal(box) is { } refused) throw refused;
        DirectReads.Add(box);
        var cells = new Voxel[box.Count];
        int i = 0;
        for (int z = box.Z; z < box.Z + box.SizeZ; z++)
        for (int y = box.Y; y < box.Y + box.SizeY; y++)
        for (int x = box.X; x < box.X + box.SizeX; x++)
            cells[i++] = Cells.TryGetValue(new CellPos(x, y, z), out var v) ? v : default;
        return cells;
    }

    public CellWrite WriteIfUnchanged(CellBox box, ReadOnlySpan<Voxel> cells, ReadOnlySpan<Voxel> expected, BuildOptions options,
        ReadOnlySpan<bool> mask)
    {
        if (KilnBoxRefusal(box) is { } refused) throw refused;
        BeforeWrite?.Invoke(box);
        int n = 0;
        for (int i = 0; i < mask.Length; i++) if (mask[i]) n++;
        if (RefuseIn is { } zone && Selections.BoxMath.Overlaps(zone, box))
        {
            ChunkWrites.Add((box, n, 0, CellWriteRefusal.Refused, Tick));
            return new CellWrite(0, CellWriteRefusal.Refused, "Zone");
        }
        var at = new List<(CellPos P, Voxel V)>();
        int k = 0;
        for (int z = box.Z; z < box.Z + box.SizeZ; z++)
        for (int y = box.Y; y < box.Y + box.SizeY; y++)
        for (int x = box.X; x < box.X + box.SizeX; x++, k++)
        {
            if (!mask[k]) continue;
            var p = new CellPos(x, y, z);
            var now = Cells.TryGetValue(p, out var v) ? v : default;
            if (now.Raw != expected[k].Raw)
            {
                ChunkWrites.Add((box, n, 0, CellWriteRefusal.Changed, Tick));
                return new CellWrite(0, CellWriteRefusal.Changed, "Changed");
            }
            if (now.Raw != cells[k].Raw) at.Add((p, cells[k]));
        }
        foreach (var (p, v) in at)
        {
            CellHistory?.Write(options, p, Cells.GetValueOrDefault(p), v);
            Cells[p] = v; Written[p] = v;
        }
        ChunkWrites.Add((box, n, at.Count, CellWriteRefusal.None, Tick));
        return new CellWrite(at.Count);
    }

    // ---- s8-1218: prepared block writes (Kiln 32.18's BuildPatchSet, Build.ApplyPatches, Build.ReadInto) ----

    /// <summary>True: Shaper writes a change as one patch set (needs <see cref="DirectCells"/> too).</summary>
    public bool PatchCells { get; set; }
    /// <summary>True: reads go straight into Shaper's buffer (bigger read parts).</summary>
    public bool ReadsInPlace { get; set; }
    /// <summary>Every patch set Shaper made, in order.</summary>
    public List<FakePatchSet> PatchSets { get; } = [];
    /// <summary>A block (by its box) whose tiles aren't loaded: an apply stops at it (Waiting).</summary>
    public Func<CellBox, bool>? NotLoaded { get; set; }
    /// <summary>Runs on each load (tiles coming back, say).</summary>
    public Action<CellBox>? OnLoad { get; set; }
    /// <summary>Every ReadInto, with the thread it ran on.</summary>
    public List<CellBox> ReadIntos { get; } = [];
    /// <summary>A box ReadInto answers false for (a tile went away); a load clears it.</summary>
    public CellBox? ReadIntoMisses { get; set; }
    /// <summary>ReadInto calls that answered false.</summary>
    public int ReadIntoMissCount { get; private set; }

    public IShaperPatchSet NewPatchSet()
    {
        var set = new FakePatchSet(this, 8);
        PatchSets.Add(set);
        return set;
    }

    public bool ReadInto(CellBox box, Span<Voxel> cells)
    {
        ReadIntos.Add(box);
        if (ReadIntoMisses is { } miss && Selections.BoxMath.Overlaps(miss, box)) { ReadIntoMissCount++; return false; }
        var read = Read(box);
        read.CopyTo(cells);
        return true;
    }

    public IShaperEditGroup BeginGroup(EditSettings settings)
    {
        if (!DirectCells) throw new NotSupportedException();
        var options = OptionsFor(settings);
        var g = new FakeGroup(options, CellHistory?.Begin(options, settings))
        {
            FailCommits = FailCommits,
            OptionsFactory = call =>
            {
                var result = OptionsFor(call);
                CellHistory?.Alias(options, result);
                return result;
            },
        };
        Groups.Add(g);
        return g;
    }

    public BuildOptions OptionsFor(EditSettings settings) => new() { Actor = settings.Actor, Label = settings.Label, Flags = KilnBuildWorld.Flags(settings) };
    /// <summary>Waits for another player's reversal, as Kiln's global history queue does before selecting an entry.</summary>
    public Task? HistoryTurn { get; set; }
    /// <summary>What the n-th undo or redo (from 1, counted together) throws instead of finishing, as Kiln.Build's do when a
    /// tile doesn't load: the entry stays in the history. Null: it runs.</summary>
    public Func<int, Exception?>? HistoryThrows { get; set; }
    public async Task<HistoryStep?> Undo(string owner)
    {
        Undos.Add(owner);
        if (HistoryTurn is { } turn) await turn;
        if (HistoryThrows?.Invoke(Undos.Count + Redos.Count) is { } stop) throw stop;
        return CellHistory is { } h ? h.Reverse(owner) : NextUndo;
    }
    /// <summary>Entries put back by id (an edit that failed partway).</summary>
    public List<long> UndoneEntries { get; } = [];
    public bool UndoEntryCompletes { get; set; } = true;
    /// <summary>Commits each new group refuses before one works (a commit off the tick, say).</summary>
    public int FailCommits { get; set; }
    public async Task<HistoryStep?> UndoEntry(long journalId)
    {
        UndoneEntries.Add(journalId);
        if (HistoryTurn is { } turn) await turn; // Kiln's one queue for every undo
        // As Kiln.Build: an entry the owner's history no longer holds (ForgetHistory drops them all) isn't found.
        if (Forgotten.Count > 0) return null;
        if (CellHistory is { } history) return history.Reverse("", journalId: journalId);
        return new HistoryStep(journalId, "", 0, 0, UndoEntryCompletes, UndoEntryCompletes ? "" : "Some cells changed.");
    }
    public async Task<HistoryStep?> Redo(string owner)
    {
        Redos.Add(owner);
        if (HistoryTurn is { } turn) await turn;
        if (HistoryThrows?.Invoke(Undos.Count + Redos.Count) is { } stop) throw stop;
        return CellHistory is { } h ? h.Reverse(owner, forward: true) : NextUndo;
    }
    public List<HistoryEntry> HistoryList { get; } = [];
    public IReadOnlyList<HistoryEntry> History(string owner) => CellHistory?.History(owner) ?? (HistoryList.Count > 0 ? HistoryList : [new(1, "Fill", 10, DateTimeOffset.UnixEpoch)]);
    public List<HistoryEntry> RedoList { get; } = [];
    public IReadOnlyList<HistoryEntry> RedoHistory(string owner) => CellHistory?.History(owner, forward: true) ?? RedoList;
    public void ConfigureHistory(string owner, int entries, long cells)
    {
        Depths.Add((owner, entries, cells));
        CellHistory?.Configure(owner, entries, cells);
    }
    public void ForgetHistory(string owner) { Forgotten.Add(owner); CellHistory?.Forget(owner); }
    public long Release(CellBox box) { Released.Add(box); return 1; }
    /// <summary>Kiln's kept chunks; null: this Kiln can't tell.</summary>
    public List<KeptChunk>? Kept { get; set; }
    public IReadOnlyList<KeptChunk>? KeptChunks() => Kept;
}

/// <summary>s8-1218: Kiln 32.18's BuildPatchSet as the fake world applies it: cells binned into blocks of
/// <see cref="BlockEdge"/>, blocks applied in the order the set first touched them, compare-and-write per cell (a cell
/// changed since is kept), a refused call writes nothing (<see cref="FakeWorld.RefuseIn"/>), and a call stops at a block
/// whose tiles aren't loaded (<see cref="FakeWorld.NotLoaded"/>).</summary>
public sealed class FakePatchSet(FakeWorld world, int edge) : IShaperPatchSet
{
    private readonly object gate = new();
    private readonly Dictionary<CellPos, int> index = [];
    private readonly List<(CellPos Origin, Dictionary<CellPos, (Voxel After, Voxel Expected)> Cells)> blocks = [];
    private int next;
    private long changed, kept, cells;
    private bool sealedSet;

    public int BlockEdge { get; } = edge;
    public int Blocks { get { lock (gate) return blocks.Count; } }
    public long Cells { get { lock (gate) return cells; } }
    /// <summary>Threads the cells were added on.</summary>
    public List<int> AddThreads { get; } = [];
    /// <summary>Every apply: the most blocks asked for, the blocks it applied, the options' transaction actor, the tick.</summary>
    public List<(int Most, int Applied, BuildOptions Options, long Tick, int Thread)> Applies { get; } = [];
    /// <summary>The order the blocks went in, by origin.</summary>
    public List<CellPos> Applied { get; } = [];

    private static int Down(int v, int e) => (int)Math.Floor(v / (double)e) * e;

    public void Add(CellBox box, ReadOnlySpan<Voxel> after, ReadOnlySpan<Voxel> expected, ReadOnlySpan<bool> mask)
    {
        if (after.Length != box.Count || expected.Length != box.Count || mask.Length != box.Count)
            throw new ArgumentException("one value per cell of the box");
        lock (gate)
        {
            if (sealedSet) throw new InvalidOperationException("the set is being applied");
            AddThreads.Add(Environment.CurrentManagedThreadId);
            int i = 0;
            for (int z = box.Z; z < box.Z + box.SizeZ; z++)
            for (int y = box.Y; y < box.Y + box.SizeY; y++)
            for (int x = box.X; x < box.X + box.SizeX; x++, i++)
            {
                if (!mask[i] || after[i].Raw == expected[i].Raw) continue;
                var origin = new CellPos(Down(x, BlockEdge), Down(y, BlockEdge), Down(z, BlockEdge));
                if (!index.TryGetValue(origin, out int at)) { at = blocks.Count; blocks.Add((origin, [])); index.Add(origin, at); }
                if (blocks[at].Cells.TryAdd(new CellPos(x, y, z), (after[i], expected[i]))) cells++;
                else blocks[at].Cells[new CellPos(x, y, z)] = (after[i], expected[i]);
            }
        }
    }

    private CellBox BoxOf(CellPos o) => new(o.X, o.Y, o.Z, BlockEdge, BlockEdge, BlockEdge);

    public ShaperPatchProgress Apply(int maxBlocks, BuildOptions options)
    {
        if (maxBlocks < 1) throw new ArgumentOutOfRangeException(nameof(maxBlocks));
        lock (gate)
        {
            sealedSet = true;
            int take = Math.Min(maxBlocks, blocks.Count - next);
            // A refusal is checked on every block of the call before anything commits: nothing of it is written.
            for (int k = next; k < next + take; k++)
                if (world.RefuseIn is { } zone && blocks[k].Cells.Keys.Any(c => zone.Contains(c)))
                {
                    Applies.Add((maxBlocks, 0, options, world.Tick, Environment.CurrentManagedThreadId));
                    return Progress(false, true, "Zone");
                }
            int done = 0;
            bool waiting = false;
            for (int k = next; k < next + take; k++)
            {
                var (origin, block) = blocks[k];
                if (world.NotLoaded?.Invoke(BoxOf(origin)) == true) { waiting = true; break; }
                world.BeforeWrite?.Invoke(BoxOf(origin));
                foreach (var (p, (after, expected)) in block)
                {
                    var now = world.Cells.TryGetValue(p, out var v) ? v : default;
                    if (now.Raw != expected.Raw) { if (now.Raw != after.Raw) kept++; continue; }
                    world.CellHistory?.Write(options, p, now, after);
                    world.Cells[p] = after;
                    world.Written[p] = after;
                    changed++;
                }
                Applied.Add(origin);
                done++;
            }
            next += done;
            Applies.Add((maxBlocks, done, options, world.Tick, Environment.CurrentManagedThreadId));
            return Progress(waiting, false, waiting ? "waiting for voxel tiles" : "");
        }
    }

    private ShaperPatchProgress Progress(bool waiting, bool refused, string reason) =>
        new(next, blocks.Count - next, changed, kept, waiting, refused, reason);
}

public sealed class FakeGroup(BuildOptions options, Func<long>? commit = null) : IShaperEditGroup
{
    public BuildOptions Options { get; } = options;
    public Func<EditSettings, BuildOptions>? OptionsFactory { get; init; }
    public BuildOptions OptionsFor(EditSettings settings) => OptionsFactory?.Invoke(settings) ?? Options;
    public int Commits { get; private set; }
    public bool Disposed { get; private set; }
    public PasteOptions PasteOptions(PasteOptions? from = null) => from ?? new PasteOptions();
    public int FailCommits { get; set; }
    public long Commit()
    {
        if (FailCommits > 0) { FailCommits--; throw new InvalidOperationException("BuildTransaction.Commit is tick-thread only"); }
        Commits++;
        return commit?.Invoke() ?? 77;
    }
    public void Dispose() => Disposed = true;
}

public sealed class FakeJob(long total, Task<JobOutcome> done) : IShaperJob
{
    public long Total { get; } = total;
    public BuildOptions Options { get; init; } = new();
    public long Processed => Completed.IsCompleted ? Total : 0;
    public bool RollingBack { get; private set; }
    public bool Canceled { get; private set; }
    public void Cancel() { Canceled = true; RollingBack = true; }
    public Task<JobOutcome> Completed { get; } = done;
}

public sealed class FakeGuard : IWorldGuard
{
    /// <summary>How often the bases around an area were looked up.</summary>
    public int BaseCalls { get; set; }
    private List<TouchedBase> LookedUp() { BaseCalls++; return Bases; }

    public List<TouchedBase> Bases { get; } = [];
    public List<(CellBox Box, GuardedObject Object)> Protected { get; } = [];
    public int ProtectedCalls { get; private set; }
    /// <summary>brush-stutter: how many of <see cref="ProtectedCalls"/> were the light check (no bodies measured).</summary>
    public int LightCalls { get; private set; }

    public IReadOnlyList<GuardedObject> ProtectedAt(CellBox box, string? language)
    {
        LightCalls++;
        return ProtectedIn(box);
    }

    /// <summary>Protected zones: what a player reads as their name, and where.</summary>
    public List<(string Name, CellBox Area)> Zones { get; } = [];
    public string? ZoneDenying(EntityId player, CellBox box, FootprintReach? reach, string? language) =>
        Zones.Where(z => Selections.BoxMath.Overlaps(z.Area, box) && reach?.Reaches(z.Area) != false).Select(z => z.Name).FirstOrDefault();

    public IReadOnlyList<TouchedBase> BasesTouching(EntityId player, CellBox box) =>
        LookedUp().Where(b => Selections.BoxMath.Overlaps(b.Area, box)).ToArray();

    public IReadOnlyList<GuardedObject> ProtectedIn(CellBox box)
    {
        ProtectedCalls++;
        return Protected.Where(p => box.Contains(p.Box.Min)).Select(p => p.Object).ToArray();
    }
}

public sealed class FakePermissions : IPermissionSource
{
    public Dictionary<uint, HashSet<string>> Nodes { get; } = [];
    public Dictionary<uint, List<string>> Groups { get; } = [];

    public FakePermissions Grant(EntityId player, params string[] nodes)
    {
        if (!Nodes.TryGetValue(player.Value, out var set)) Nodes[player.Value] = set = [];
        foreach (var n in nodes) set.Add(n);
        return this;
    }

    public bool Has(EntityId player, string node) => Nodes.TryGetValue(player.Value, out var set) && set.Contains(node);
    public IReadOnlyList<string> GroupsOf(EntityId player) => Groups.TryGetValue(player.Value, out var g) ? g : [];
}

public sealed class FakeReplies : IShaperReplies
{
    public List<(EntityId Player, ShaperProgress Progress)> Progresses { get; } = [];
    public List<(EntityId Player, ShaperPreviewPage Page)> Previews { get; } = [];
    public List<(EntityId Player, ShaperSelectionState State)> Selections { get; } = [];
    public void Progress(EntityId player, ShaperProgress progress) => Progresses.Add((player, progress));
    public List<int> PreviewThreads { get; } = [];
    /// <summary>Tests: runs when a preview page goes out, after the plan was made and before it is saved (what another request
    /// could do in between).</summary>
    public Action? DuringPreview { get; set; }
    public void Preview(EntityId player, ShaperPreviewPage page) { Previews.Add((player, page)); PreviewThreads.Add(Environment.CurrentManagedThreadId); DuringPreview?.Invoke(); }
    public void Selection(EntityId player, ShaperSelectionState state) => Selections.Add((player, state));
}

public sealed class FakeLocator : IPlayerLocator
{
    public Dictionary<uint, WorldPosition> Positions { get; } = [];
    public Dictionary<uint, Vector3> Aims { get; } = [];

    /// <summary>How often a player was looked for.</summary>
    public int Asked { get; private set; }

    public bool TryGetPosition(EntityId player, out WorldPosition position)
    {
        Asked++;
        return Positions.TryGetValue(player.Value, out position);
    }

    public bool TryGetAim(EntityId player, out WorldPosition origin, out Vector3 direction)
    {
        origin = Positions.GetValueOrDefault(player.Value);
        return Aims.TryGetValue(player.Value, out direction);
    }
}

/// <summary>An operation whose traits and behaviour a test sets.</summary>
[ShaperDiscoveryIgnore]
public sealed class TestOp(string id, OperationTraits traits, ShaperTabs tab = ShaperTabs.Shape, string? node = null) : IShaperOperation
{
    public string Id { get; } = id;
    public string DisplayName => "Test " + Id;
    public ShaperTabs Tab { get; } = tab;
    public OperationTraits Traits { get; } = traits;
    public string? PermissionNode { get; } = node;
    public string Usage => Id;
    public int Runs { get; private set; }
    public OperationContext? Last { get; private set; }
    public Func<OperationContext, Task<OperationOutcome>>? Body { get; set; }
    /// <summary>protect-scope: the footprint a test sets (the selection's box by default).</summary>
    public Func<KilnShaper.Selections.ISelection, OperationFootprint>? FootprintOf { get; set; }

    public OperationFootprint Footprint(OperationContext context, out OperationOutcome? refusal)
    {
        refusal = null;
        return context.Selection is { } s ? FootprintOf?.Invoke(s) ?? OperationFootprint.Of(s) : OperationFootprint.None;
    }

    public Task<OperationOutcome> RunAsync(OperationContext context)
    {
        Runs++;
        Last = context;
        return Body?.Invoke(context) ?? Task.FromResult(OperationOutcome.Done("ok", context.Selection?.CellCount ?? 0));
    }
}

/// <summary>perf-mod: a stand-in for the server tick, one thread that runs what is posted to it in order (what Kiln's
/// scheduler context does). Code awaited from it comes back to it.</summary>
public sealed class TickThread : SynchronizationContext, IDisposable
{
    private readonly System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback Callback, object? State)> queue = new();
    private readonly Thread thread;

    public TickThread()
    {
        thread = new Thread(() =>
        {
            SetSynchronizationContext(this);
            foreach (var (callback, state) in queue.GetConsumingEnumerable()) callback(state);
        }) { IsBackground = true, Name = "fake tick" };
        thread.Start();
    }

    public int ThreadId => thread.ManagedThreadId;

    public bool OnTick => Environment.CurrentManagedThreadId == ThreadId;

    public override void Post(SendOrPostCallback d, object? state) => queue.Add((d, state));

    public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException("the tick never blocks");

    public override SynchronizationContext CreateCopy() => this;

    /// <summary>Starts <paramref name="f"/> on the tick and completes with its result.</summary>
    public Task<T> Run<T>(Func<Task<T>> f)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(async _ =>
        {
            try { done.SetResult(await f()); }
            catch (Exception e) { done.SetException(e); }
        }, null);
        return done.Task;
    }

    public void Dispose() => queue.CompleteAdding();
}

/// <summary>perf-mod: <see cref="IShaperTasks"/> on the .NET thread pool, recording each run's name and thread.</summary>
public sealed class PoolTasks : IShaperTasks
{
    public bool OffTick => true;
    public int Parallelism { get; set; } = 2;
    public System.Collections.Concurrent.ConcurrentQueue<(string Name, int Thread)> Runs { get; } = new();
    /// <summary>Runs before each work item (a test holds the work here).</summary>
    public Func<string, CancellationToken, Task>? Gate { get; set; }

    public Task<T> Run<T>(string name, Func<CancellationToken, T> work, CancellationToken cancel) => Task.Run(async () =>
    {
        if (Gate is { } gate) await gate(name, cancel).ConfigureAwait(false);
        Runs.Enqueue((name, Environment.CurrentManagedThreadId));
        return work(cancel);
    }, cancel);
}
