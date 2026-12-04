using System.Diagnostics;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper.Ops;

/// <summary>perf-mod: how Shaper reads and writes cells when the world lets it (<see cref="IShaperWorld.DirectCells"/>,
/// Kiln.Build): reads in blocks a few per tick, and writes each changed 32-cell game chunk once, compare-and-write, in one
/// transaction (one undo entry), at the pace the server settings pick (<see cref="ShaperServerSettings.EditMsPerTick"/>,
/// <see cref="ShaperServerSettings.EditChunksPerTick"/>). Other worlds read with <see cref="IShaperWorld.ReadAsync"/> and
/// write with one <see cref="IShaperWorld.StartJob"/>. This is the one seam a later Kiln write API would switch.</summary>
public static class CellIo
{
    /// <summary>The game's chunk edge in cells: a write never spans two chunks, and each chunk is written once.</summary>
    public const int ChunkCells = 32;

    /// <summary>The most cells one direct read asks for: its array stays below .NET's large-object size (64 KiB).</summary>
    public const int ReadBlockCells = 32_768;

    /// <summary>The most cells Kiln.Build looks at in one call (its box check: 4,194,304 cells, at most 4,096 per axis).</summary>
    public const int KilnBoxCells = 1 << 22;

    /// <summary>Reads a box (x fastest, then y, then z). Direct: waits for its tiles (in parts Kiln.Build takes: a change's read
    /// box, its selection and a one-cell border, can be over <see cref="KilnBoxCells"/>), then reads blocks of whole rows
    /// while the tick's time is left, continuing on later ticks. Throws as <see cref="IShaperWorld.ReadAsync"/> does.</summary>
    public static async Task<Voxel[]> ReadAsync(OperationContext ctx, CellBox box)
    {
        var world = ctx.World;
        if (!world.DirectCells) return await world.ReadAsync(box);
        foreach (var (part, _) in Blocks(box, KilnBoxCells))
            if (!await world.LoadAsync(part)) throw new TimeoutException("The area didn't load in time.");
        ctx.Cancel.ThrowIfCancellationRequested();
        var cells = new Voxel[box.Count];
        double budget = BudgetMs(ctx);
        var tick = Stopwatch.StartNew();
        foreach (var (part, offset) in ReadBlocks(box))
        {
            if (tick.Elapsed.TotalMilliseconds >= budget)
            {
                await ctx.NextTick();
                ctx.Cancel.ThrowIfCancellationRequested();
                tick.Restart();
            }
            var read = world.Read(part);
            if (read.LongLength != part.Count) throw new BuildException("The world read the wrong number of cells.");
            read.CopyTo(cells, offset);
        }
        return cells;
    }

    /// <summary>Blocks of a box that are each one contiguous run of its x-fastest layout and at most
    /// <see cref="ReadBlockCells"/> cells (whole planes when they fit, else bands of whole rows), with their offsets.</summary>
    public static IEnumerable<(CellBox Part, long Offset)> ReadBlocks(CellBox box) => Blocks(box, ReadBlockCells);

    private static IEnumerable<(CellBox Part, long Offset)> Blocks(CellBox box, int most)
    {
        long plane = (long)box.SizeX * box.SizeY;
        if (plane <= most)
        {
            int planes = (int)Math.Max(1, most / plane);
            for (int z = 0; z < box.SizeZ; z += planes)
                yield return (new CellBox(box.X, box.Y, box.Z + z, box.SizeX, box.SizeY, Math.Min(planes, box.SizeZ - z)), z * plane);
            yield break;
        }
        int rows = Math.Max(1, most / box.SizeX);
        for (int z = 0; z < box.SizeZ; z++)
        for (int y = 0; y < box.SizeY; y += rows)
            yield return (new CellBox(box.X, box.Y + y, box.Z + z, box.SizeX, Math.Min(rows, box.SizeY - y), 1), z * plane + (long)y * box.SizeX);
    }

    /// <summary>One chunk's write: the changed cells' tight box inside one game chunk, the voxels to write, the voxels read
    /// (compared), and which cells are written.</summary>
    public sealed record ChunkWrite(CellBox Box, Voxel[] After, Voxel[] Expected, bool[] Mask, int Cells);

    /// <summary>The plan's writes, one per game chunk that has changes, chunks in z, y, x order. Pure: built off the tick.</summary>
    public static List<ChunkWrite> Chunks(KernelPlan plan, CancellationToken cancel = default)
    {
        var result = new List<ChunkWrite>();
        if (plan.Count == 0) return result;
        var b = plan.Box;
        var entries = plan.Entries;
        long sx = b.SizeX, sxy = (long)b.SizeX * b.SizeY;
        int cx0 = FloorDiv(b.X), cx1 = FloorDiv(b.X + b.SizeX - 1), cy0 = FloorDiv(b.Y), cy1 = FloorDiv(b.Y + b.SizeY - 1),
            cz0 = FloorDiv(b.Z), cz1 = FloorDiv(b.Z + b.SizeZ - 1);
        for (int cz = cz0; cz <= cz1; cz++)
        {
            cancel.ThrowIfCancellationRequested();
            for (int cy = cy0; cy <= cy1; cy++)
            for (int cx = cx0; cx <= cx1; cx++)
            {
                // The chunk's part of the plan box, plan-relative.
                int x0 = Math.Max(cx * ChunkCells, b.X) - b.X, x1 = Math.Min((cx + 1) * ChunkCells, b.X + b.SizeX) - b.X;
                int y0 = Math.Max(cy * ChunkCells, b.Y) - b.Y, y1 = Math.Min((cy + 1) * ChunkCells, b.Y + b.SizeY) - b.Y;
                int z0 = Math.Max(cz * ChunkCells, b.Z) - b.Z, z1 = Math.Min((cz + 1) * ChunkCells, b.Z + b.SizeZ) - b.Z;
                int minX = int.MaxValue, minY = int.MaxValue, minZ = int.MaxValue, maxX = -1, maxY = -1, maxZ = -1, n = 0;
                for (int z = z0; z < z1; z++)
                for (int y = y0; y < y1; y++)
                {
                    long row = z * sxy + y * sx;
                    for (int x = x0; x < x1; x++)
                    {
                        if (entries[(int)(row + x)] == 0) continue;
                        n++;
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                        if (z < minZ) minZ = z;
                        if (z > maxZ) maxZ = z;
                    }
                }
                if (n == 0) continue;
                var box = new CellBox(b.X + minX, b.Y + minY, b.Z + minZ, maxX - minX + 1, maxY - minY + 1, maxZ - minZ + 1);
                var after = new Voxel[box.Count];
                var expected = new Voxel[box.Count];
                var mask = new bool[box.Count];
                int i = 0;
                for (int z = minZ; z <= maxZ; z++)
                for (int y = minY; y <= maxY; y++)
                {
                    long row = z * sxy + y * sx;
                    for (int x = minX; x <= maxX; x++, i++)
                    {
                        ulong e = entries[(int)(row + x)];
                        if (e == 0) continue;
                        mask[i] = true;
                        expected[i] = new Voxel((ushort)e);
                        after[i] = new Voxel((ushort)(e >> 16));
                    }
                }
                result.Add(new ChunkWrite(box, after, expected, mask, n));
            }
        }
        return result;
    }

    private static int FloorDiv(int v) => (int)Math.Floor(v / (double)ChunkCells);

    /// <summary>The time one edit may spend per tick (<see cref="ShaperServerSettings.EditMsPerTick"/>).</summary>
    public static double BudgetMs(OperationContext ctx) => Math.Clamp(ctx.Services?.Settings.EditMsPerTick ?? 2.0, 0.25, 50);

    /// <summary>The most object calls one edit makes per tick (<see cref="ShaperServerSettings.EditObjectsPerTick"/>).</summary>
    public static int ObjectsPerTick(OperationContext ctx) => Math.Clamp(ctx.Services?.Settings.EditObjectsPerTick ?? 64, 1, 4096);

    /// <summary>Spreads tick-thread work over ticks: <see cref="Step"/> before each item waits for the next tick once this
    /// tick has done <c>perTick</c> items or used the edit's time (<see cref="BudgetMs"/>). Never waits before the first item.</summary>
    /// <remarks><paramref name="throwOnCancel"/> false: a cancel only ends the wait (the caller checks for it itself).</remarks>
    public sealed class Pacer(OperationContext ctx, int perTick, bool throwOnCancel = true)
    {
        private readonly double budget = BudgetMs(ctx);
        private readonly Stopwatch watch = Stopwatch.StartNew();
        private int n;

        /// <summary>Items done this tick.</summary>
        public int ThisTick => n;

        /// <summary>Call before each item (tick thread).</summary>
        public async ValueTask Step()
        {
            if (n > 0 && (n >= perTick || watch.Elapsed.TotalMilliseconds >= budget))
            {
                await ctx.NextTick();
                if (throwOnCancel) ctx.Cancel.ThrowIfCancellationRequested();
                watch.Restart();
                n = 0;
            }
            n++;
        }
    }

    /// <summary>Writes a plan as one undo entry in the player's history. Direct: one transaction; first the edit's object
    /// calls (<paramref name="objects"/>: removals, placements, at most <see cref="ObjectsPerTick"/> a tick), then each
    /// changed game chunk written once with a compare-and-write (a cell someone changed since the read is left alone),
    /// chunks written while the tick's time is left (at least one per tick), progress to the player. Canceling (the
    /// player, leaving, the server stopping) stops it at once and keeps what it did as that one undo entry, unless
    /// <paramref name="objects"/> says to put it back (<see cref="EditObjects.PutBackOnCancel"/>,
    /// <see cref="EditObjects.AllOrNothing"/>): then it is put back right in the cancel, before a player who left has their
    /// history dropped. An object call that fails stops it and puts back everything it did (<see cref="EditObjects.PutBack"/>).
    /// Otherwise one sliced Kiln.Build job (no object calls: a world without transactions can't pace them).</summary>
    public static async Task<JobOutcome> WriteAsync(OperationContext ctx, KernelPlan plan, string? text = null, EditObjects? objects = null)
    {
        var world = ctx.World;
        int calls = objects?.Calls.Count ?? 0;
        if (!world.DirectCells)
        {
            if (calls > 0) throw new NotSupportedException("Object calls need a world with transactions.");
            return await ctx.RunJob(plan.Box, plan.Edit, text);
        }
        string label = text ?? ctx.Edit.Label;
        var chunks = plan.Count > 0 ? await ctx.OffTick("shaper.chunks", cancel => Chunks(plan, cancel)) : [];
        long total = plan.Count + calls, done = 0, changed = 0, refused = 0;
        string stop = "";
        bool notLoaded = false;
        var group = world.BeginGroup(ctx.Edit);
        bool closed = false, objectsDone = calls == 0;
        long journal = 0;
        Task<HistoryStep?>? putBack = null;
        long Close()
        {
            if (closed) return journal;
            journal = group.Commit(); // a commit that throws leaves the entry open: the next Close commits it
            closed = true;
            group.Dispose();
            return journal;
        }
        bool Stopped() => closed || ctx.Cancel.IsCancellationRequested;
        // What a cancel now puts back instead of keeping: a cancel while the objects go, or any for an all-or-nothing edit.
        bool PutsBack() => objects is { PutBackOnCancel: true, Failure: null } && (objects.AllOrNothing || !objectsDone);
        Task<HistoryStep?> Undo() => journal != 0 ? world.UndoEntry(journal) : Task.FromResult<HistoryStep?>(null);
        // Cancels come from the tick (the player's cancel, leaving, the server stopping): close the entry right then, so
        // what was done is one honest undo step even if no later tick comes, and put it back right then when it goes back
        // (leaving drops the player's history just after). Nothing here may throw into whoever canceled: an entry that
        // can't close now closes when the edit next runs.
        using var onCancel = ctx.Cancel.Register(() =>
        {
            try
            {
                Close();
                if (putBack is null && PutsBack()) putBack = Undo();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                ctx.Services?.Log($"Kiln Shaper: a canceled edit's undo entry couldn't close at once ({e.Message}); it closes on its next step.");
            }
        });
        double budget = BudgetMs(ctx);
        int perTick = Math.Max(0, ctx.Services?.Settings.EditChunksPerTick ?? 0);
        var watch = new Stopwatch();
        int ticks = 0;
        try
        {
            // Objects first, as on the job path (where they joined the job's transaction before any cell was written).
            if (calls > 0)
            {
                var pace = new Pacer(ctx, ObjectsPerTick(ctx), throwOnCancel: false);
                for (int i = 0; i < calls && !Stopped(); i++)
                {
                    await pace.Step();
                    if (Stopped()) break;
                    if (pace.ThisTick == 1 && ticks++ % OperationContext.ProgressEveryTicks == 0) ctx.Progress(ShaperJobState.Running, done, total, label);
                    ObjectCall r;
                    try { r = objects!.Calls[i](group.Options); }
                    catch (Exception e) when (e is not OutOfMemoryException) { r = ObjectCall.Fail("The objects couldn't be changed."); }
                    done++;
                    if (r.Failure is not null) { objects!.Failure = r.Failure; break; }
                    if (r.Done) objects!.Done++;
                    else objects!.Skipped++;
                }
                objectsDone = objects!.Done + objects.Skipped >= calls;
                // The cells start on a tick of their own.
                if (objects.Failure is null && !Stopped() && chunks.Count > 0) await ctx.NextTick();
            }
            int next = 0;
            while (objects?.Failure is null && next < chunks.Count && !Stopped())
            {
                if (ticks++ % OperationContext.ProgressEveryTicks == 0) ctx.Progress(ShaperJobState.Running, done, total, label);
                watch.Restart();
                int written = 0;
                while (next < chunks.Count && !Stopped() && (written == 0 || (watch.Elapsed.TotalMilliseconds < budget && (perTick == 0 || written < perTick))))
                {
                    var chunk = chunks[next++];
                    written++;
                    var r = Write(world, chunk, group.Options);
                    if (r.Refusal == CellWriteRefusal.NotLoaded) { notLoaded = true; stop = "part of the area unloaded"; break; }
                    if (r.Refusal == CellWriteRefusal.Refused)
                    {
                        refused += chunk.Cells;
                        // review: a cut or move goes whole or not at all; a refused part would leave what it moved gone.
                        if (objects is { AllOrNothing: true }) { objects.Failure = "The world refused part of the change here (a protected area)."; break; }
                    }
                    changed += r.CellsChanged;
                    done += chunk.Cells;
                }
                if (notLoaded || objects?.Failure is not null) break;
                if (next < chunks.Count && !Stopped()) await ctx.NextTick();
            }
        }
        finally
        {
            Close();
        }
        bool canceled = ctx.Cancel.IsCancellationRequested;
        if (canceled && (putBack is not null || PutsBack()))
        {
            HistoryStep? undo = null;
            try { undo = await (putBack ??= Undo()); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                ctx.Services?.Log($"Kiln Shaper: a canceled edit couldn't be put back ({e.Message}).");
            }
            objects!.PutBack = journal == 0 || undo is { Complete: true };
            ctx.Progress(ShaperJobState.Done, done, total, label);
            return new JobOutcome(false, true, objects.PutBack, journal, 0, "");
        }
        if (objects?.Failure is { } failure)
        {
            // Put back what the edit did: its one entry. If Kiln can't now (another undo running, the server stopping), the
            // player hears that some changes remain.
            HistoryStep? undo = null;
            try { undo = journal != 0 ? await world.UndoEntry(journal) : null; }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                ctx.Services?.Log($"Kiln Shaper: a refused edit couldn't be put back ({e.Message}).");
            }
            objects.PutBack = journal == 0 || undo is { Complete: true };
            ctx.Progress(ShaperJobState.Done, done, total, label);
            return new JobOutcome(false, false, objects.PutBack, journal, 0, failure);
        }
        ctx.Progress(ShaperJobState.Done, done, total, label);
        bool complete = !canceled && !notLoaded;
        long did = changed + (objects?.Done ?? 0);
        if (!complete && did == 0)
            return new JobOutcome(false, canceled, true, journal, 0, notLoaded ? "Part of the area unloaded. Nothing was changed." : "") { Partial = true };
        if (complete && did == 0 && refused > 0)
            return new JobOutcome(false, false, true, journal, 0, "The world refused the change here (a protected area).");
        return new JobOutcome(complete, canceled, false, journal, changed, stop) { Partial = !complete };
    }

    /// <summary>One chunk: compare-and-write; if a compared cell changed since the read, read the chunk again and write only
    /// the cells that still hold what was read.</summary>
    private static CellWrite Write(IShaperWorld world, ChunkWrite chunk, BuildOptions options)
    {
        var r = world.WriteIfUnchanged(chunk.Box, chunk.After, chunk.Expected, options, chunk.Mask);
        if (r.Refusal != CellWriteRefusal.Changed) return r;
        Voxel[] now;
        try { now = world.Read(chunk.Box); }
        catch (Exception e) when (e is BuildException or KilnUnavailableException) { return new CellWrite(0, CellWriteRefusal.NotLoaded, e.Message); }
        var mask = new bool[chunk.Mask.Length];
        bool any = false;
        for (int i = 0; i < mask.Length; i++)
            if (chunk.Mask[i] && now[i].Raw == chunk.Expected[i].Raw) any = mask[i] = true;
        if (!any) return new CellWrite(0);
        r = world.WriteIfUnchanged(chunk.Box, chunk.After, chunk.Expected, options, mask);
        return r.Refusal == CellWriteRefusal.Changed ? new CellWrite(0) : r;
    }
}

/// <summary>What one object call of an edit did: done, skipped (the object changed since it was checked and stays), or
/// failed (with the words for the player; the edit stops and is put back).</summary>
public readonly record struct ObjectCall(bool Done, string? Failure = null)
{
    public static ObjectCall Ok => new(true);
    public static ObjectCall Skip => new(false);
    public static ObjectCall Fail(string why) => new(false, why);
}

/// <summary>perf-mod: an edit's object calls (removals, placements), made on the transaction its cells are written on (one
/// undo entry), paced like them (<see cref="CellIo.WriteAsync"/>). Tick thread: each call gets the transaction's options.</summary>
public sealed class EditObjects(IReadOnlyList<Func<BuildOptions, ObjectCall>> calls)
{
    /// <summary>The calls, in order.</summary>
    public IReadOnlyList<Func<BuildOptions, ObjectCall>> Calls { get; } = calls;

    /// <summary>Calls that did their change.</summary>
    public int Done { get; internal set; }

    /// <summary>Calls that left their object (it changed since it was checked).</summary>
    public int Skipped { get; internal set; }

    /// <summary>The failed call's words, or null.</summary>
    public string? Failure { get; internal set; }

    /// <summary>After a failure (or a cancel with <see cref="PutBackOnCancel"/>): everything the edit did is back.</summary>
    public bool PutBack { get; internal set; }

    /// <summary>A cancel before every call is made puts back what the edit did (a move half done would leave copies),
    /// instead of keeping it.</summary>
    public bool PutBackOnCancel { get; init; }

    /// <summary>With <see cref="PutBackOnCancel"/>: a cancel while the cells go puts everything back too (perf-mod review: a
    /// cut or move half written leaves the area half moved), as a cancelled Kiln.Build job did. A chunk the world refuses
    /// stops it and puts everything back, as a failed object call does.</summary>
    public bool AllOrNothing { get; init; }
}
