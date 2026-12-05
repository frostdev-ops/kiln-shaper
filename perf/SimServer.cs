using System.Diagnostics;
using Kiln;
using KilnShaper.Server;

namespace KilnShaper.Perf;

/// <summary>A single-threaded stand-in for the server tick: continuations posted to it run on the next <see cref="RunTick"/>,
/// <see cref="NextTick"/> completes at the start of the next tick, and running jobs get one shared budget of cells per tick
/// (Kiln.Build's BuildJobSettings.CellsPerTick, default 8192). Every tick is timed: the mod part (continuations: Shaper's
/// planning) and the job part (the job's per-cell callback, plus the sim's array write).</summary>
public sealed class TickLoop : SynchronizationContext
{
    private readonly Queue<(SendOrPostCallback Callback, object? State)> posted = new();
    private List<TaskCompletionSource> waiters = [];
    private List<Action> atNextTick = [];
    public List<BenchJob> Jobs { get; } = [];
    public int CellsPerTick { get; set; } = 8192;
    public List<TickSample> Samples { get; } = [];
    public long Tick { get; private set; }

    /// <summary>Kiln's own time inside this tick (the sim's direct reads and writes, with the modelled write cost): counted
    /// apart from the mod's.</summary>
    public double KilnMsThisTick { get; set; }

    public Task NextTick()
    {
        var t = new TaskCompletionSource();
        waiters.Add(t);
        return t.Task;
    }

    public void AtNextTick(Action a) => atNextTick.Add(a);

    public override void Post(SendOrPostCallback d, object? state)
    {
        lock (posted) posted.Enqueue((d, state));
    }

    public override void Send(SendOrPostCallback d, object? state) => d(state);

    private void Drain()
    {
        while (true)
        {
            (SendOrPostCallback Callback, object? State) item;
            lock (posted)
            {
                if (posted.Count == 0) return;
                item = posted.Dequeue();
            }
            item.Callback(item.State);
        }
    }

    public void RunTick(Action? work = null)
    {
        Tick++;
        KilnMsThisTick = 0;
        int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
        long alloc0 = GC.GetAllocatedBytesForCurrentThread();
        var pause0 = GC.GetTotalPauseDuration();
        var sw = Stopwatch.StartNew();
        var due = atNextTick; atNextTick = [];
        var kiln = Stopwatch.StartNew();
        foreach (var a in due) a(); // the sim's Build.ReadAsync copies: Kiln's cost, not the mod's
        double simKiln = kiln.Elapsed.TotalMilliseconds;
        var w = waiters; waiters = [];
        foreach (var t in w) t.SetResult();
        work?.Invoke();
        Drain();
        double mod = sw.Elapsed.TotalMilliseconds;
        int budget = CellsPerTick;
        long jobCells = 0;
        foreach (var job in Jobs.ToArray())
        {
            if (budget <= 0) break;
            int n = job.Slice(budget);
            budget -= n; jobCells += n;
            if (job.Done) Jobs.Remove(job);
        }
        double jobMs = sw.Elapsed.TotalMilliseconds - mod;
        Drain();
        double total = sw.Elapsed.TotalMilliseconds;
        Samples.Add(new TickSample(Tick, total, mod + (total - mod - jobMs) - simKiln - KilnMsThisTick, jobMs, jobCells,
            GC.CollectionCount(0) - g0, GC.CollectionCount(1) - g1, GC.CollectionCount(2) - g2,
            GC.GetAllocatedBytesForCurrentThread() - alloc0, (GC.GetTotalPauseDuration() - pause0).TotalMilliseconds)
            { KilnMs = simKiln + KilnMsThisTick });
    }

    /// <summary>Ticks until <paramref name="task"/> completes (and the jobs are done), at most <paramref name="maxTicks"/>.</summary>
    /// <summary>When above zero, each tick is padded to this many milliseconds (a 60 Hz server: 16.7), so tick counts are
    /// server ticks and work off the tick has the time between ticks it would have on a server.</summary>
    public double PeriodMs { get; set; }

    public T RunUntil<T>(Task<T> task, int maxTicks = 200_000)
    {
        for (int i = 0; i < maxTicks && !(task.IsCompleted && Jobs.Count == 0); i++)
        {
            var sw = Stopwatch.StartNew();
            RunTick();
            if (PeriodMs > 0)
            {
                double left = PeriodMs - sw.Elapsed.TotalMilliseconds;
                if (left > 1) Thread.Sleep(TimeSpan.FromMilliseconds(left - 0.5));
                while (sw.Elapsed.TotalMilliseconds < PeriodMs) Thread.SpinWait(50);
            }
        }
        if (!task.IsCompleted) throw new TimeoutException("the task did not finish");
        return task.GetAwaiter().GetResult();
    }
}

public sealed record TickSample(long Tick, double TotalMs, double ModMs, double JobMs, long JobCells, int Gc0, int Gc1, int Gc2,
    long Allocated, double GcPauseMs)
{
    /// <summary>Kiln's time in this tick: the sim's reads and direct writes (the writes with perf-kiln's measured cost).</summary>
    public double KilnMs { get; init; }
}

/// <summary>A sliced edit like Kiln.Build's StartJob: x fastest over the box, a shared per-tick cell budget, the callback on
/// the tick thread. No journal, no native write, no remesh: those are Kiln's and the game's (lane perf-kiln).</summary>
public sealed class BenchJob(DenseWorld world, Kiln.CellBox box, Func<CellPos, Voxel, Voxel> edit, BuildOptions options) : IShaperJob
{
    private long cursor;
    private readonly TaskCompletionSource<JobOutcome> done = new();
    public long Total => box.Count;
    public long Processed => cursor;
    public long Changed { get; private set; }
    public bool RollingBack => false;
    public bool Done => cursor >= box.Count;
    public double CallbackMs { get; private set; }
    public BuildOptions Options { get; } = options;
    public void Cancel() { }
    public Task<JobOutcome> Completed => done.Task;

    public int Slice(int budget)
    {
        long end = Math.Min(box.Count, cursor + budget);
        int n = (int)(end - cursor);
        var sw = Stopwatch.StartNew();
        long sx = box.SizeX, sxy = (long)box.SizeX * box.SizeY;
        for (long i = cursor; i < end; i++)
        {
            var p = new CellPos(box.X + (int)(i % sx), box.Y + (int)(i / sx % box.SizeY), box.Z + (int)(i / sxy));
            var before = world.Get(p);
            var after = edit(p, before);
            if (after.Raw != before.Raw) { world.Set(p, after); Changed++; }
        }
        CallbackMs += sw.Elapsed.TotalMilliseconds;
        cursor = end;
        if (Done) done.TrySetResult(new JobOutcome(true, false, true, 1, Changed, ""));
        return n;
    }
}

/// <summary>A dense voxel world in memory with building occupancy bits, counting what Shaper asks of it.</summary>
public sealed class DenseWorld : IShaperWorld
{
    public readonly int SX, SY, SZ;
    private readonly ushort[] raw;
    private readonly bool[] occupied;
    private readonly TickLoop loop;
    public DenseWorld(TickLoop loop, int sx, int sy, int sz) { this.loop = loop; SX = sx; SY = sy; SZ = sz; raw = new ushort[(long)sx * sy * sz]; occupied = new bool[raw.Length]; }

    public long BlockLookups;
    public long ReadCells;
    public double ReadMs;
    public List<BenchJob> Started { get; } = [];

    private long Index(int x, int y, int z) => ((long)z * SY + y) * SX + x;
    private bool In(int x, int y, int z) => (uint)x < SX && (uint)y < SY && (uint)z < SZ;
    public Voxel Get(CellPos p) => In(p.X, p.Y, p.Z) ? new Voxel(raw[Index(p.X, p.Y, p.Z)]) : default;
    public void Set(CellPos p, Voxel v) { if (In(p.X, p.Y, p.Z)) raw[Index(p.X, p.Y, p.Z)] = v.Raw; }
    public void SetRaw(int x, int y, int z, ushort v, bool block = false) { long i = Index(x, y, z); raw[i] = v; occupied[i] = block; }
    public ushort RawAt(int x, int y, int z) => raw[Index(x, y, z)];
    public void Clear() { Array.Clear(raw); Array.Clear(occupied); }

    public bool Available => true;
    public string WhyUnavailable => "";
    public double CellSize => 0.5;
    public WorldPosition Origin => default;
    public CellPos CellOf(WorldPosition p) => new((int)Math.Floor(p.X / 0.5), (int)Math.Floor(p.Y / 0.5), (int)Math.Floor(p.Z / 0.5));
    public WorldPosition CornerOf(CellPos c) => new(c.X * 0.5, c.Y * 0.5, c.Z * 0.5);

    public Voxel[] Copy(Kiln.CellBox box)
    {
        var cells = new Voxel[box.Count];
        int i = 0;
        for (int z = box.Z; z < box.Z + box.SizeZ; z++)
        for (int y = box.Y; y < box.Y + box.SizeY; y++)
        {
            if ((uint)y >= SY || (uint)z >= SZ) { i += box.SizeX; continue; }
            for (int x = box.X; x < box.X + box.SizeX; x++)
                cells[i++] = (uint)x < SX ? new Voxel(raw[Index(x, y, z)]) : default;
        }
        return cells;
    }

    /// <summary>Kiln's read loads tiles then reads on a later tick: completes at the next tick (the copy is timed apart).</summary>
    public Task<Voxel[]> ReadAsync(Kiln.CellBox box)
    {
        var tcs = new TaskCompletionSource<Voxel[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        loop.AtNextTick(() =>
        {
            var sw = Stopwatch.StartNew();
            var cells = Copy(box);
            ReadMs += sw.Elapsed.TotalMilliseconds; ReadCells += box.Count;
            tcs.SetResult(cells);
        });
        return tcs.Task;
    }

    /// <summary>Like Kiln.Build (perf-kiln): BlockAt derives the kind from the material, so a voxel tells a block.</summary>
    public bool OccupancyFromVoxel { get; set; } = true;

    public bool? BlockOccupied(CellPos cell)
    {
        BlockLookups++;
        return In(cell.X, cell.Y, cell.Z) ? occupied[Index(cell.X, cell.Y, cell.Z)] : null;
    }

    public ShaperRayAnswer CastRay(WorldPosition from, WorldPosition to) => ShaperRayAnswer.Unknown("bench");

    public IShaperJob StartJob(Kiln.CellBox box, Func<CellPos, Voxel, Voxel> edit, EditSettings settings)
    {
        var job = new BenchJob(this, box, edit, OptionsFor(settings));
        Started.Add(job); loop.Jobs.Add(job);
        return job;
    }

    // ---- direct cells: Kiln.Build's Load, Read and WriteIfUnchanged in one transaction (perf-mod's chunk path) ----

    /// <summary>On (default) like Kiln.Build: Shaper reads blocks and writes chunks. Off: the old StartJob path.</summary>
    public bool DirectCells { get; set; } = true;

    /// <summary>Spin for perf-kiln's measured cost of each write (20 µs a call plus 2 µs per 8³ block touched), so the
    /// mod's per-tick pacing sees what it would on a server.</summary>
    public bool ModelWriteCost { get; set; } = true;

    public long DirectReads, ChunkWrites, ChunkCells, Groups, Commits;
    public double WriteMs;

    /// <summary>Kiln loads tiles across ticks: ready at the next tick.</summary>
    public Task<bool> LoadAsync(Kiln.CellBox box)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        loop.AtNextTick(() => tcs.SetResult(true));
        return tcs.Task;
    }

    public Voxel[] Read(Kiln.CellBox box)
    {
        var sw = Stopwatch.StartNew();
        var cells = Copy(box);
        double ms = sw.Elapsed.TotalMilliseconds;
        ReadMs += ms; ReadCells += box.Count; DirectReads++;
        loop.KilnMsThisTick += ms;
        return cells;
    }

    public CellWrite WriteIfUnchanged(Kiln.CellBox box, ReadOnlySpan<Voxel> cells, ReadOnlySpan<Voxel> expected, BuildOptions options,
        ReadOnlySpan<bool> mask)
    {
        var sw = Stopwatch.StartNew();
        ChunkWrites++;
        long changed = 0;
        int k = 0;
        bool conflict = false;
        for (int z = box.Z; z < box.Z + box.SizeZ && !conflict; z++)
        for (int y = box.Y; y < box.Y + box.SizeY && !conflict; y++)
        for (int x = box.X; x < box.X + box.SizeX; x++, k++)
            if (mask[k] && In(x, y, z) && raw[Index(x, y, z)] != expected[k].Raw) { conflict = true; break; }
        if (!conflict)
        {
            k = 0;
            for (int z = box.Z; z < box.Z + box.SizeZ; z++)
            for (int y = box.Y; y < box.Y + box.SizeY; y++)
            for (int x = box.X; x < box.X + box.SizeX; x++, k++)
            {
                if (!mask[k] || !In(x, y, z)) continue;
                long i = Index(x, y, z);
                if (raw[i] != cells[k].Raw) { raw[i] = cells[k].Raw; changed++; }
            }
            ChunkCells += changed;
        }
        if (ModelWriteCost)
        {
            long blocks = (long)((box.X + box.SizeX - 1 >> 3) - (box.X >> 3) + 1) * ((box.Y + box.SizeY - 1 >> 3) - (box.Y >> 3) + 1) *
                          ((box.Z + box.SizeZ - 1 >> 3) - (box.Z >> 3) + 1);
            double cost = 0.020 + 0.002 * blocks;
            while (sw.Elapsed.TotalMilliseconds < cost) Thread.SpinWait(20);
        }
        double ms = sw.Elapsed.TotalMilliseconds;
        WriteMs += ms;
        loop.KilnMsThisTick += ms;
        return conflict ? new CellWrite(0, CellWriteRefusal.Changed) : new CellWrite(changed);
    }

    // ---- s8-1218: Kiln 32.18's prepared block writes (BuildPatchSet, Build.ApplyPatches) and Build.ReadInto ----

    /// <summary>On (default) like Kiln 32.18: a change goes as one patch set. Off (<c>--chunkpath</c>): 32.17's chunk writes.</summary>
    public bool PatchCells { get; set; } = true;

    /// <summary>Kiln 32.18's ReadInto: straight into the caller's buffer.</summary>
    public bool ReadsInPlace => PatchCells;

    /// <summary>perf-kiln FINDINGS §7: one native call per apply (modelled as 20 µs: the gate's note, regions_keep once, the
    /// edit's events) and this many microseconds per changed engine block (StoreCommit 1.2-3 µs per 8³ block, read and
    /// read-back). <c>--patchcost=</c> sets it; 2 is the chunk path's per-block figure.</summary>
    public double PatchMicrosPerBlock { get; set; } = 2;

    public long PatchApplies, PatchBlocks, PatchSets;

    public IShaperPatchSet NewPatchSet() { PatchSets++; return new BenchPatchSet(this, 8); }

    public bool ReadInto(Kiln.CellBox box, Span<Voxel> cells)
    {
        var sw = Stopwatch.StartNew();
        int i = 0;
        for (int z = box.Z; z < box.Z + box.SizeZ; z++)
        for (int y = box.Y; y < box.Y + box.SizeY; y++)
        {
            if ((uint)y >= SY || (uint)z >= SZ) { cells.Slice(i, box.SizeX).Clear(); i += box.SizeX; continue; }
            for (int x = box.X; x < box.X + box.SizeX; x++)
                cells[i++] = (uint)x < SX ? new Voxel(raw[Index(x, y, z)]) : default;
        }
        double ms = sw.Elapsed.TotalMilliseconds;
        ReadMs += ms; ReadCells += box.Count; DirectReads++;
        loop.KilnMsThisTick += ms;
        return true;
    }

    /// <summary>A patch set laid out as Kiln's: per 8³ block the values to write, a mode per cell and the expected values,
    /// filled under a lock (any thread), applied in the order the blocks were first touched.</summary>
    private sealed class BenchPatchSet(DenseWorld world, int edge) : IShaperPatchSet
    {
        private sealed class Block(Kiln.CellPos origin, int cells)
        {
            public readonly Kiln.CellPos Origin = origin;
            public readonly ushort[] After = new ushort[cells], Expected = new ushort[cells];
            public readonly byte[] Modes = new byte[cells];
        }

        private readonly object gate = new();
        private readonly Dictionary<Kiln.CellPos, Block> index = [];
        private readonly List<Block> blocks = [];
        private int next;
        private long cells, changed, kept;

        public int BlockEdge => edge;
        public int Blocks { get { lock (gate) return blocks.Count; } }
        public long Cells { get { lock (gate) return cells; } }

        public void Add(Kiln.CellBox box, ReadOnlySpan<Voxel> after, ReadOnlySpan<Voxel> expected, ReadOnlySpan<bool> mask)
        {
            lock (gate)
            {
                Block? last = null;
                int i = 0;
                for (int z = box.Z; z < box.Z + box.SizeZ; z++)
                for (int y = box.Y; y < box.Y + box.SizeY; y++)
                for (int x = box.X; x < box.X + box.SizeX; x++, i++)
                {
                    if (!mask[i] || after[i].Raw == expected[i].Raw) continue;
                    var origin = new Kiln.CellPos(x & ~(edge - 1), y & ~(edge - 1), z & ~(edge - 1));
                    if (last is null || last.Origin != origin)
                    {
                        if (!index.TryGetValue(origin, out last)) { last = new Block(origin, edge * edge * edge); index.Add(origin, last); blocks.Add(last); }
                    }
                    int k = ((z - origin.Z) * edge + (y - origin.Y)) * edge + (x - origin.X);
                    if (last.Modes[k] == 0) cells++;
                    last.After[k] = after[i].Raw; last.Expected[k] = expected[i].Raw; last.Modes[k] = 2;
                }
            }
        }

        public ShaperPatchProgress Apply(int maxBlocks, BuildOptions options)
        {
            var sw = Stopwatch.StartNew();
            int take;
            lock (gate)
            {
                take = Math.Min(maxBlocks, blocks.Count - next);
                for (int b = next; b < next + take; b++)
                {
                    var block = blocks[b];
                    int k = 0;
                    for (int z = block.Origin.Z; z < block.Origin.Z + edge; z++)
                    for (int y = block.Origin.Y; y < block.Origin.Y + edge; y++)
                    {
                        if ((uint)y >= world.SY || (uint)z >= world.SZ) { k += edge; continue; }
                        long row = world.Index(0, y, z);
                        for (int x = block.Origin.X; x < block.Origin.X + edge; x++, k++)
                        {
                            if (block.Modes[k] == 0 || (uint)x >= world.SX) continue;
                            long at = row + x;
                            ushort now = world.raw[at];
                            if (now != block.Expected[k]) { if (now != block.After[k]) kept++; continue; }
                            if (now != block.After[k]) { world.raw[at] = block.After[k]; changed++; }
                        }
                    }
                }
                next += take;
            }
            if (world.ModelWriteCost)
            {
                double cost = 0.020 + world.PatchMicrosPerBlock / 1000 * take;
                while (sw.Elapsed.TotalMilliseconds < cost) Thread.SpinWait(20);
            }
            double ms = sw.Elapsed.TotalMilliseconds;
            world.WriteMs += ms;
            world.loop.KilnMsThisTick += ms;
            world.PatchApplies++; world.PatchBlocks += take;
            lock (gate) return new(next, blocks.Count - next, changed, kept, false, false);
        }
    }

    private sealed class BenchGroup(DenseWorld world, BuildOptions options) : IShaperEditGroup
    {
        public BuildOptions Options { get; } = options;
        public PasteOptions PasteOptions(PasteOptions? from = null) => from ?? new PasteOptions();
        public long Commit() { world.Commits++; return 1; }
        public void Dispose() { }
    }

    public IShaperEditGroup BeginGroup(EditSettings settings)
    {
        if (!DirectCells) throw new NotSupportedException();
        Groups++;
        return new BenchGroup(this, OptionsFor(settings));
    }
    public BuildOptions OptionsFor(EditSettings settings) => new() { Actor = settings.Actor, Label = settings.Label };
    public Task<HistoryStep?> Undo(string owner) => Task.FromResult<HistoryStep?>(null);
    public Task<HistoryStep?> Redo(string owner) => Task.FromResult<HistoryStep?>(null);
    public IReadOnlyList<HistoryEntry> History(string owner) => [];
    public IReadOnlyList<HistoryEntry> RedoHistory(string owner) => [];
    public void ConfigureHistory(string owner, int entries, long cells) { }
    public void ForgetHistory(string owner) { }
    public long Release(Kiln.CellBox box) => 0;
}

public sealed class OpenGuard : IWorldGuard
{
    public IReadOnlyList<TouchedBase> BasesTouching(EntityId player, Kiln.CellBox box) => [];
    public IReadOnlyList<GuardedObject> ProtectedIn(Kiln.CellBox box) => [];
}

public sealed class AdminPermissions : IPermissionSource
{
    public bool Has(EntityId player, string node) => true;
    public IReadOnlyList<string> GroupsOf(EntityId player) => [];
}

public sealed class Locator(WorldPosition at) : IPlayerLocator
{
    public bool TryGetPosition(EntityId player, out WorldPosition position) { position = at; return true; }
    public bool TryGetAim(EntityId player, out WorldPosition origin, out System.Numerics.Vector3 direction)
    { origin = at; direction = new(1, 0, 0); return true; }
}

public sealed class CountingReplies : IShaperReplies
{
    public int Progresses, Pages; public long PageBytes;
    public void Progress(EntityId player, Protocol.ShaperProgress progress) => Progresses++;
    public void Preview(EntityId player, Protocol.ShaperPreviewPage page) { Pages++; PageBytes += page.Data.Length; }
    public void Selection(EntityId player, Protocol.ShaperSelectionState state) { }
}

/// <summary><see cref="IShaperTasks"/> for the bench: the work on the .NET thread pool (what Kiln's two workers per mod do),
/// the await back on the simulated tick. <see cref="Parallelism"/> 2 like Kiln's per-mod limit.</summary>
public sealed class BenchTasks : IShaperTasks
{
    public bool OffTick => true;
    public int Parallelism { get; set; } = 2;
    public int Runs;
    public double WorkMs;
    public Task<T> Run<T>(string name, Func<CancellationToken, T> work, CancellationToken cancel) => Task.Run(() =>
    {
        Interlocked.Increment(ref Runs);
        var sw = Stopwatch.StartNew();
        try { return work(cancel); }
        finally { lock (this) WorkMs += sw.Elapsed.TotalMilliseconds; }
    }, cancel);
}
