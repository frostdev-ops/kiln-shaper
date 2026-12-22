using System.Buffers;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Share;

namespace KilnShaper.Ops;

/// <summary>perf-mod: how Shaper reads and writes cells: reads in blocks a few per tick, and writes in one transaction (one
/// undo entry), compare-and-write, at the pace the server settings pick (<see cref="ShaperServerSettings.EditMsPerTick"/>,
/// <see cref="ShaperServerSettings.EditChunksPerTick"/>). s8-1218: with prepared block writes
/// (<see cref="IShaperWorld.PatchCells"/>) the change is collected off the tick in one patch set and written a few engine
/// blocks a call, each block once (<c>Build.ApplyPatches</c>); reads go straight into the result (<c>Build.ReadInto</c>).
/// Without them, and for a write whose exact cells somebody has to know, each changed 32-cell game chunk is written once
/// (<see cref="IShaperWorld.WriteIfUnchanged"/>).</summary>
public static class CellIo
{
    /// <summary>The game's chunk edge in cells: a write never spans two chunks, and each chunk is written once.</summary>
    public const int ChunkCells = 32;

    /// <summary>The most cells one direct read asks for: its array stays below .NET's large-object size (64 KiB).</summary>
    public const int ReadBlockCells = 32_768;

    /// <summary>s8-1218: the most cells one read into the result asks for (<see cref="IShaperWorld.ReadsInPlace"/>: no array
    /// of its own, so no large-object garbage). About 0.4 ms of Kiln.Build's read (1.4 ns a cell, perf-kiln), so the edit's
    /// time a tick is checked often enough.</summary>
    public const int ReadIntoCells = 1 << 18;

    /// <summary>far-shapes: what one cell of an area read as a whole takes at the very least: Kiln's cell (2 bytes) and Shaper's own (4).
    /// What changes comes on top of it; how much that is shows when it is worked out.</summary>
    public const int ReadBytes = 6;

    /// <summary>far-shapes: the same for a copy, which is made while the area read is still there: another cell (4 bytes), and whether it
    /// belongs to the copy (1).</summary>
    public const int CopyBytes = ReadBytes + 5;

    /// <summary>The most cells Kiln.Build looks at in one call (its box check: 4,194,304 cells, at most 4,096 per axis).</summary>
    public const int KilnBoxCells = 1 << 22;

    /// <summary>s8-1218: the most cells along one axis Kiln.Build looks at in one call (its box check).</summary>
    public const int KilnAxisCells = 4096;

    /// <summary>s8-1218: a box as the boxes Kiln.Build takes in one call (at most <see cref="KilnAxisCells"/> per axis and
    /// <see cref="KilnBoxCells"/> in all), as few as that allows, in z, y, x order. Loads go in these, so an area of any size
    /// waits for its tiles part by part.</summary>
    public static IEnumerable<CellBox> KilnParts(CellBox box)
    {
        if (box.IsEmpty) yield break;
        int tx = Math.Min(box.SizeX, KilnAxisCells);
        int ty = Math.Min(box.SizeY, Math.Min(KilnAxisCells, KilnBoxCells / tx));
        int tz = Math.Min(box.SizeZ, Math.Min(KilnAxisCells, KilnBoxCells / (tx * ty)));
        for (int z = 0; z < box.SizeZ; z += tz)
        for (int y = 0; y < box.SizeY; y += ty)
        for (int x = 0; x < box.SizeX; x += tx)
            yield return new CellBox(box.X + x, box.Y + y, box.Z + z, Math.Min(tx, box.SizeX - x), Math.Min(ty, box.SizeY - y), Math.Min(tz, box.SizeZ - z));
    }

    /// <summary>s8-1218: what one engine block is first taken to cost to apply, in milliseconds (perf-kiln: 1.2 to 3 µs to
    /// commit an 8³ block): the first call of an edit applies this tick's time divided by it, and later calls use what the
    /// calls before them really took.</summary>
    public const double FirstMsPerBlock = 0.003;

    /// <summary>Reads a box (x fastest, then y, then z): waits for its tiles (in parts Kiln.Build takes: a change's read
    /// box, its selection and a one-cell border, can be over <see cref="KilnBoxCells"/>), then reads blocks of whole rows
    /// while the tick's time is left, continuing on later ticks (s8-1218: each block straight into the result, where the
    /// world can; a tile that went away meanwhile is waited for once more). Throws when the area doesn't load, and as Kiln.Build
    /// does.</summary>
    public static async Task<Voxel[]> ReadAsync(OperationContext ctx, CellBox box)
    {
        var world = ctx.World;
        foreach (var part in KilnParts(box))
            if (!await world.LoadAsync(part).WaitAsync(ctx.Cancel)) throw new TimeoutException("The area didn't load in time.");
        ctx.Cancel.ThrowIfCancellationRequested();
        var cells = BlueprintMemory.Twice(() => new Voxel[box.Count], ctx.Cancel); // the biggest single piece of all
        double budget = BudgetMs(ctx);
        var tick = Stopwatch.StartNew();
        foreach (var (part, offset) in Blocks(box, world.ReadsInPlace ? ReadIntoCells : ReadBlockCells))
        {
            if (tick.Elapsed.TotalMilliseconds >= budget)
            {
                await ctx.NextTick();
                ctx.Cancel.ThrowIfCancellationRequested();
                budget = BudgetMs(ctx);
                tick.Restart();
            }
            if (world.ReadInto(part, cells.AsSpan(checked((int)offset), checked((int)part.Count)))) continue;
            if (!await world.LoadAsync(part).WaitAsync(ctx.Cancel)) throw new TimeoutException("The area didn't load in time.");
            ctx.Cancel.ThrowIfCancellationRequested();
            tick.Restart();
            if (!world.ReadInto(part, cells.AsSpan(checked((int)offset), checked((int)part.Count))))
                throw new BuildException("Part of the area isn't loaded.");
        }
        return cells;
    }

    /// <summary>Blocks of a box that are each one contiguous run of its x-fastest layout and at most
    /// <see cref="ReadBlockCells"/> cells (whole planes when they fit, else bands of whole rows), with their offsets.</summary>
    public static IEnumerable<(CellBox Part, long Offset)> ReadBlocks(CellBox box) => Blocks(box, ReadBlockCells);

    // Each part is also one box Kiln.Build takes (s8-1218: at most KilnAxisCells per axis): whole planes when they fit, else
    // bands of whole rows, else (a row longer than Kiln takes) pieces of a row.
    private static IEnumerable<(CellBox Part, long Offset)> Blocks(CellBox box, int most)
    {
        long plane = (long)box.SizeX * box.SizeY;
        if (plane <= most && box.SizeX <= KilnAxisCells && box.SizeY <= KilnAxisCells)
        {
            int planes = (int)Math.Min(KilnAxisCells, Math.Max(1, most / plane));
            for (int z = 0; z < box.SizeZ; z += planes)
                yield return (new CellBox(box.X, box.Y, box.Z + z, box.SizeX, box.SizeY, Math.Min(planes, box.SizeZ - z)), z * plane);
            yield break;
        }
        if (box.SizeX <= KilnAxisCells)
        {
            int rows = Math.Min(KilnAxisCells, Math.Max(1, most / box.SizeX));
            for (int z = 0; z < box.SizeZ; z++)
            for (int y = 0; y < box.SizeY; y += rows)
                yield return (new CellBox(box.X, box.Y + y, box.Z + z, box.SizeX, Math.Min(rows, box.SizeY - y), 1), z * plane + (long)y * box.SizeX);
            yield break;
        }
        int piece = Math.Min(KilnAxisCells, Math.Max(1, most));
        for (int z = 0; z < box.SizeZ; z++)
        for (int y = 0; y < box.SizeY; y++)
        for (int x = 0; x < box.SizeX; x += piece)
            yield return (new CellBox(box.X + x, box.Y + y, box.Z + z, Math.Min(piece, box.SizeX - x), 1, 1), z * plane + (long)y * box.SizeX + x);
    }

    /// <summary>One chunk's write: the changed cells' tight box inside one game chunk, the voxels to write, the voxels read
    /// (compared), and which cells are written.</summary>
    public sealed record ChunkWrite(CellBox Box, Voxel[] After, Voxel[] Expected, bool[] Mask, int Cells);

    /// <summary>The plan's writes, one per game chunk that has changes, chunks in z, y, x order (<paramref name="moved"/>:
    /// <see cref="EditObjects.MovedBy"/>). Pure: built off the tick.</summary>
    public static List<ChunkWrite> Chunks(KernelPlan plan, CancellationToken cancel = default, CellPos moved = default) =>
        Chunks(plan, ChunkCells, 0, cancel, moved);

    /// <summary>s8-1218: <see cref="Chunks(KernelPlan, CancellationToken, CellPos)"/> over cubes of <paramref name="edge"/> cells,
    /// leaving out the first <paramref name="skip"/> (a patch set's groups already written). Pure: built off the tick.</summary>
    public static List<ChunkWrite> Chunks(KernelPlan plan, int edge, int skip, CancellationToken cancel = default, CellPos moved = default)
    {
        var result = new List<ChunkWrite>();
        int index = 0;
        ForEachChunk(plan, edge, moved, cancel, (box, after, expected, mask, n) =>
        {
            if (index++ >= skip) result.Add(new ChunkWrite(box, after.ToArray(), expected.ToArray(), mask.ToArray(), n));
        });
        return result;
    }

    /// <summary>s8-1218: one group of a patch set: the cells of one cube of the plan (<see cref="GroupEdge(int)"/>), in the order
    /// they went into the set, and the set's block count once they were in (so the blocks applied tell the groups done).</summary>
    public readonly record struct PatchGroup(CellBox Box, int Cells, int BlockEnd);

    /// <summary>s8-1218: the cube a patch set is filled by: the smallest whole number of engine blocks that holds a game chunk
    /// (32 cells for Enshrouded's 8-cell blocks), so no block is shared by two groups.</summary>
    public static int GroupEdge(int blockEdge) => blockEdge <= 0 ? ChunkCells : (ChunkCells + blockEdge - 1) / blockEdge * blockEdge;

    // A move's set is filled engine block by engine block: a call can end after any block, and the order has to hold there too.
    private static int GroupEdge(int blockEdge, CellPos moved) => moved == default || blockEdge <= 0 ? GroupEdge(blockEdge) : blockEdge;

    /// <summary>s8-1218: fills <paramref name="set"/> with the plan's changes, each compared with the cell as read, cube by cube
    /// (<see cref="GroupEdge(int)"/>) in z, y, x order, and returns the groups. A move (<paramref name="moved"/>,
    /// <see cref="EditObjects.MovedBy"/>) goes engine block by engine block instead, from the end it moves toward. Pure apart
    /// from the set: built off the tick.</summary>
    public static List<PatchGroup> Fill(KernelPlan plan, IShaperPatchSet set, CancellationToken cancel = default, CellPos moved = default)
    {
        var groups = new List<PatchGroup>();
        ForEachChunk(plan, GroupEdge(set.BlockEdge, moved), moved, cancel, (box, after, expected, mask, n) =>
        {
            set.Add(box, after, expected, mask);
            groups.Add(new PatchGroup(box, n, set.Blocks));
        });
        return groups;
    }

    private delegate void ChunkVisit(CellBox box, ReadOnlySpan<Voxel> after, ReadOnlySpan<Voxel> expected, ReadOnlySpan<bool> mask, int cells);

    /// <summary>Each cube of <paramref name="edge"/> cells that holds changes, in z, y, x order: the changed cells' tight box
    /// in it, the voxels to write, the voxels read and which cells change (spans over buffers reused for the next cube).
    /// <paramref name="moved"/>: where a move goes. Each axis then runs against it, so the cube a cell goes to always comes
    /// before (or is) the cube it leaves.</summary>
    private static void ForEachChunk(KernelPlan plan, int edge, CellPos moved, CancellationToken cancel, ChunkVisit visit)
    {
        if (plan.Count == 0) return;
        var b = plan.Box;
        var entries = plan.Entries;
        long sx = b.SizeX, sxy = (long)b.SizeX * b.SizeY;
        int cx0 = FloorDiv(b.X, edge), cx1 = FloorDiv(b.X + b.SizeX - 1, edge), cy0 = FloorDiv(b.Y, edge), cy1 = FloorDiv(b.Y + b.SizeY - 1, edge),
            cz0 = FloorDiv(b.Z, edge), cz1 = FloorDiv(b.Z + b.SizeZ - 1, edge);
        int most = edge * edge * edge, passed = 0;
        var after = ArrayPool<Voxel>.Shared.Rent(most);
        var expected = ArrayPool<Voxel>.Shared.Rent(most);
        var mask = ArrayPool<bool>.Shared.Rent(most);
        try
        {
            for (int kz = cz0; kz <= cz1; kz++)
            {
                cancel.ThrowIfCancellationRequested();
                int cz = moved.Z > 0 ? cz1 - (kz - cz0) : kz;
                for (int ky = cy0; ky <= cy1; ky++)
                for (int kx = cx0; kx <= cx1; kx++)
                {
                    int cy = moved.Y > 0 ? cy1 - (ky - cy0) : ky, cx = moved.X > 0 ? cx1 - (kx - cx0) : kx;
                    // The chunk's part of the plan box, plan-relative.
                    int x0 = Math.Max(cx * edge, b.X) - b.X, x1 = Math.Min((cx + 1) * edge, b.X + b.SizeX) - b.X;
                    int y0 = Math.Max(cy * edge, b.Y) - b.Y, y1 = Math.Min((cy + 1) * edge, b.Y + b.SizeY) - b.Y;
                    int z0 = Math.Max(cz * edge, b.Z) - b.Z, z1 = Math.Min((cz + 1) * edge, b.Z + b.SizeZ) - b.Z;
                    int minX = int.MaxValue, minY = int.MaxValue, minZ = int.MaxValue, maxX = -1, maxY = -1, maxZ = -1, n = 0;
                    for (int z = z0; z < z1; z++)
                    for (int y = y0; y < y1; y++)
                    {
                        Core.LongWork.Row(ref passed, x1 - x0, cancel);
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
                    int count = (int)box.Count;
                    Array.Clear(mask, 0, count);
                    int i = 0;
                    for (int z = minZ; z <= maxZ; z++)
                    for (int y = minY; y <= maxY; y++)
                    {
                        Core.LongWork.Row(ref passed, box.SizeX, cancel);
                        long row = z * sxy + y * sx;
                        for (int x = minX; x <= maxX; x++, i++)
                        {
                            ulong e = entries[(int)(row + x)];
                            if (e == 0) { after[i] = expected[i] = default; continue; }
                            mask[i] = true;
                            expected[i] = new Voxel((ushort)e);
                            after[i] = new Voxel((ushort)(e >> 16));
                        }
                    }
                    visit(box, after.AsSpan(0, count), expected.AsSpan(0, count), mask.AsSpan(0, count), n);
                }
            }
        }
        finally
        {
            ArrayPool<Voxel>.Shared.Return(after);
            ArrayPool<Voxel>.Shared.Return(expected);
            ArrayPool<bool>.Shared.Return(mask);
        }
    }

    // After a write threw: how many of the plan's cells in a box hold what the edit writes there (and which). A writer that
    // breaks off can have written part of its call without saying so. 0 when the box can't be read.
    private static int Landed(IShaperWorld world, KernelPlan plan, CellBox box, Action<bool[]>? landed = null)
    {
        Voxel[] now;
        try { now = world.Read(box); }
        catch (Exception e) when (e is BuildException or KilnUnavailableException) { return 0; }
        var mask = new bool[now.Length];
        int n = 0, i = 0;
        for (int z = box.Z - plan.Box.Z; z < box.Z - plan.Box.Z + box.SizeZ; z++)
        for (int y = box.Y - plan.Box.Y; y < box.Y - plan.Box.Y + box.SizeY; y++)
        for (int x = box.X - plan.Box.X; x < box.X - plan.Box.X + box.SizeX; x++, i++)
        {
            ulong e = plan.Entries[(int)(((long)z * plan.Box.SizeY + y) * plan.Box.SizeX + x)];
            if (e != 0 && now[i].Raw == (ushort)(e >> 16)) { mask[i] = true; n++; }
        }
        if (n > 0) landed?.Invoke(mask);
        return n;
    }

    // KILN_ERR_UNAVAILABLE, a BuildException's code.
    private const int KilnUnavailable = 3;

    private static int FloorDiv(int v, int edge) => (int)Math.Floor(v / (double)edge);

    /// <summary>The time this edit may spend of this tick: <see cref="ShaperServerSettings.EditMsPerTick"/>, less when many
    /// players edit at once (<see cref="EditShare"/>). Ask again every tick.</summary>
    public static double BudgetMs(OperationContext ctx)
    {
        double full = Math.Clamp(ctx.Services?.Settings.EditMsPerTick ?? 2.0, 0.25, 50);
        return EditShare.Of(ctx)?.Take(ctx.Caller.Player, full, Environment.TickCount64) ?? full;
    }

    /// <summary>The most object calls one edit makes per tick (<see cref="ShaperServerSettings.EditObjectsPerTick"/>).</summary>
    public static int ObjectsPerTick(OperationContext ctx) => Math.Clamp(ctx.Services?.Settings.EditObjectsPerTick ?? 64, 1, 4096);

    /// <summary>Spreads tick-thread work over ticks: <see cref="Step"/> before each item waits for the next tick once this
    /// tick has done <c>perTick</c> items or used the edit's time (<see cref="BudgetMs"/>). Never waits before the first item.</summary>
    /// <remarks><paramref name="throwOnCancel"/> false: a cancel only ends the wait (the caller checks for it itself).</remarks>
    public sealed class Pacer(OperationContext ctx, int perTick, bool throwOnCancel = true)
    {
        private double budget = BudgetMs(ctx);
        private readonly Stopwatch watch = Stopwatch.StartNew();
        private int n;

        /// <summary>Items done this tick.</summary>
        public int ThisTick => n;

        /// <summary>How many ticks it waited for.</summary>
        public int Waited { get; private set; }

        /// <summary>Call before each item (tick thread). <paramref name="withPrevious"/>: it shares the tick of the item before it.</summary>
        public async ValueTask Step(bool withPrevious = false)
        {
            if (!withPrevious && n > 0 && (n >= perTick || watch.Elapsed.TotalMilliseconds >= budget)) await NextTick();
            n++;
        }

        /// <summary>Waits for the next tick, whatever was done in this one.</summary>
        public async ValueTask NextTick()
        {
            await ctx.NextTick();
            if (throwOnCancel) ctx.Cancel.ThrowIfCancellationRequested();
            budget = BudgetMs(ctx);
            watch.Restart();
            n = 0;
            Waited++;
        }
    }

    /// <summary>Writes a plan as one undo entry in the player's history, in one transaction: first the edit's removals
    /// (<paramref name="objects"/>, at most <see cref="ObjectsPerTick"/> a tick), its placements last, so an object never stands
    /// without the blocks under it, which the game would soon destroy it for. In between the cells
    /// with a compare-and-write (a cell someone changed since the read is left alone), written while the tick's time is
    /// left, progress to the player. s8-1218: on a world with prepared block writes (<see cref="IShaperWorld.PatchCells"/>)
    /// the cells go as one patch set filled off the tick, a few engine blocks a call (at least one block a tick); blocks
    /// whose tiles went away are waited for once, and a call the world refuses sends the rest chunk by chunk (a cut or
    /// move is put back instead). Elsewhere each changed game chunk is written once (at least one per tick). Canceling (the
    /// player, leaving, the server stopping) stops it at once and keeps what it did as that one undo entry, unless
    /// <paramref name="objects"/> says to put it back (<see cref="EditObjects.PutBackOnCancel"/>,
    /// <see cref="EditObjects.AllOrNothing"/>): then it is put back right in the cancel, before a player who left has their
    /// history dropped. An object call that fails stops it and puts back everything it did (<see cref="EditObjects.PutBack"/>).
    /// An area that unloads, or a world that throws once something is written, ends it the same two ways: a cut or move goes
    /// back whole, anything else keeps what it wrote and says why it stopped. What stands is always
    /// <see cref="JobOutcome.CellsChanged"/>, so costs are settled on it. With a lent <paramref name="transaction"/> the
    /// exception is the caller's; a cancel still comes back as the outcome.
    /// A composed edit may lend <paramref name="transaction"/> (it remains open) and observe the exact successful
    /// chunk masks with <paramref name="onWritten"/>; observed writes use chunks, not aggregate patch-set totals.</summary>
    public static async Task<JobOutcome> WriteAsync(OperationContext ctx, KernelPlan plan, string? text = null, EditObjects? objects = null,
        Func<Task<KernelPlan?>>? more = null, IShaperEditGroup? transaction = null, Action<ChunkWrite>? onWritten = null)
    {
        var world = ctx.World;
        int calls = objects is null ? 0 : objects.Calls.Count + objects.After.Count;
        string label = text ?? ctx.Edit.Label;
        // s8-1218: Kiln 32.18's prepared block writes: the whole change goes into one patch set off the tick. Older worlds
        // write the plan chunk by chunk.
        // An observer needs the exact successful compare mask (replace-to-water must never pour a skipped cell).
        // Patch sets report totals only, so observed cuts use the same paced chunk path as older worlds.
        IShaperPatchSet? set = plan.Count > 0 && world.PatchCells && onWritten is null ? world.NewPatchSet() : null;
        var moved = objects?.MovedBy ?? default;
        // For the undo and redo: what this edit takes from its area's top layer, or puts there. Part by part, before each is written.
        var tops = HistoryAreas.Writing(ctx);
        KernelPlan Told(KernelPlan writes)
        {
            foreach (var top in tops) top.Add(writes);
            return writes;
        }
        List<PatchGroup> groups = set is null ? [] : await ctx.OffTick("shaper.patches", cancel => Fill(Told(plan), set, cancel, moved));
        var chunks = plan.Count > 0 && set is null ? await ctx.OffTick("shaper.chunks", cancel => Chunks(Told(plan), cancel, moved)) : [];
        long total = plan.Count + calls, done = 0, changed = 0, refused = 0;
        // Kiln keeps the blocks it writes whole for the undo, and so the box of a chunk.
        static long KeptOf(IShaperPatchSet? blocks, List<ChunkWrite> boxes) =>
            blocks is null ? boxes.Sum(c => c.Box.Count) : (long)blocks.Blocks * blocks.BlockEdge * blocks.BlockEdge * blocks.BlockEdge;
        long kept = 0;
        string stop = "";
        bool notLoaded = false, full = false;
        var group = transaction is null ? BrushStrokeHistory.Begin(ctx) : new BorrowedGroup(transaction);
        bool closed = false, objectsDone = calls == 0, unwithdrawnFailure = false;
        long journal = 0;
        Task<HistoryStep?>? putBack = null;
        ExceptionDispatchInfo? broke = null;
        bool keptForPutBack = false;
        long Close()
        {
            if (closed) return journal;
            KeepForPutBack();
            journal = group.Commit(); // a commit that throws leaves the entry open: the next Close commits it
            closed = true;
            group.Dispose();
            return journal;
        }
        bool Stopped() => closed || ctx.Cancel.IsCancellationRequested;
        // What a cancel now puts back instead of keeping: a cancel while the objects go, or any for an all-or-nothing edit.
        bool PutsBack() => objects is { PutBackOnCancel: true, Failure: null } && (objects.AllOrNothing || !objectsDone);
        // A put-back is the edit's own undo entry, and with undo off Kiln drops that at the commit (otherwise a player's newest
        // entry always stays, however big). An edit about to be put back keeps it until it is.
        void KeepForPutBack()
        {
            if (keptForPutBack || transaction is not null || ctx.Services is not { Settings: { HistoryEntries: <= 0 } settings }) return;
            if (!(objects?.Failure is not null || broke is not null && objects is { AllOrNothing: true } || ctx.Cancel.IsCancellationRequested && PutsBack())) return;
            world.ConfigureHistory(ctx.Edit.Owner, 1, settings.HistoryCells);
            keptForPutBack = true;
        }
        void EndPutBack()
        {
            if (!keptForPutBack) return;
            keptForPutBack = false;
            world.ConfigureHistory(ctx.Edit.Owner, ctx.Services!.Settings.HistoryEntries, ctx.Services.Settings.HistoryCells);
        }
        // Whether a loot chest's copy that couldn't be kept empty is taken away by itself: not when the put-back takes it with the rest.
        // With undo off, an entry closed by a cancel is only still there for an edit that goes back whole.
        bool ByItself() => !closed || journal == 0 || !keptForPutBack && ctx.Services is { Settings.HistoryEntries: <= 0 };
        Task<HistoryStep?> Undo() => journal != 0 ? world.UndoEntry(journal) : Task.FromResult<HistoryStep?>(null);
        // Part of the area went away: a cut or move goes back whole, anything else keeps what it wrote.
        void Unloaded()
        {
            notLoaded = true;
            stop = ShaperLocale.In(ctx.Language, "ops.cells.unloaded");
            if (objects is { AllOrNothing: true }) objects.Failure = ShaperLocale.In(ctx.Language, "ops.cells.unloaded_part");
        }
        // Cells the edit changed that still stand after its put-back: all of them when it couldn't run; a cell it kept
        // because someone changed it since is theirs.
        long Standing(HistoryStep? undo) => undo is null ? changed : Math.Max(0, changed - undo.CellsRestored - undo.CellsKept);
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
        double budget;
        int perTick = Math.Max(0, ctx.Services?.Settings.EditChunksPerTick ?? 0);
        var watch = new Stopwatch();
        int ticks = 0;
        try
        {
            async Task Objects(IReadOnlyList<Func<BuildOptions, ObjectCall>> some, IReadOnlyList<bool>? withPrevious)
            {
                var pace = new Pacer(ctx, ObjectsPerTick(ctx), throwOnCancel: false);
                for (int i = 0; i < some.Count && !Stopped(); i++)
                {
                    await pace.Step(withPrevious?[i] == true);
                    if (Stopped()) break;
                    if (pace.ThisTick == 1 && ticks++ % OperationContext.ProgressEveryTicks == 0) ctx.Progress(ShaperJobState.Running, done, total, label);
                    ObjectCall r = default;
                    bool failedConfirmed = false;
                    try
                    {
                        r = some[i](group.Options);
                        if (r.Confirmation is { } check)
                        {
                            bool delayed = !check.IsCompleted;
                            if (!await check)
                            {
                                failedConfirmed = true;
                                if (r.UndoUnconfirmed is { } undoUnconfirmed && ByItself())
                                {
                                    var undoOpts = closed
                                        ? new BuildOptions { Actor = group.Options.Actor, Flags = group.Options.Flags, Journal = false }
                                        : group.Options;
                                    if (!undoUnconfirmed(undoOpts, delayed)) unwithdrawnFailure = true;
                                }
                                r = ObjectCall.Fail(ShaperLocale.In(ctx.Language, "props.failed.empty_copy"));
                            }
                        }
                    }
                    catch (Exception e) when (e is not OutOfMemoryException)
                    {
                        if (!failedConfirmed && r.UndoUnconfirmed is { } undoUnconfirmed && ByItself())
                        {
                            var undoOpts = closed
                                ? new BuildOptions { Actor = group.Options.Actor, Flags = group.Options.Flags, Journal = false }
                                : group.Options;
                            if (!undoUnconfirmed(undoOpts, true)) unwithdrawnFailure = true;
                        }
                        r = ObjectCall.Fail(ShaperLocale.In(ctx.Language, "ops.cells.objects_unchanged"));
                    }
                    done++;
                    if (r.Failure is not null) { objects!.Failure = r.Failure; break; }
                    if (r.Done) objects!.Done++;
                    else objects!.Skipped++;
                }
                objectsDone = objects!.Done + objects.Skipped >= calls;
            }
            if (objects is { Calls.Count: > 0 })
            {
                await Objects(objects.Calls, objects.WithPrevious);
                // The cells start on a tick of their own.
                if (objects.Failure is null && !Stopped() && (chunks.Count > 0 || set is not null)) await ctx.NextTick();
            }
            // s8-1218: the cells of one plan, as below; a change in parts (more) runs it once per part, all on the one
            // transaction.
            async Task Cells(KernelPlan plan, IShaperPatchSet? set, List<PatchGroup> groups, List<ChunkWrite> chunks)
            {
                if (set is not null && objects?.Failure is null && !Stopped())
                {
                    // s8-1218: the set's blocks, a few per call, as many calls a tick as the edit's time allows (at least one). The
                    // calls size themselves by what the calls before them took a block. Each call joins the edit's transaction.
                    int perTickBlocks = perTick == 0 ? int.MaxValue : (int)Math.Min(int.MaxValue, (long)perTick * BlocksPerChunk(set.BlockEdge));
                    double msPerBlock = FirstMsPerBlock;
                    var progress = new ShaperPatchProgress(0, set.Blocks, 0, 0, false, false);
                    long changedBefore = changed;
                    int groupsDone = 0;
                    bool reloaded = false, fallBack = false;
                    while (!Stopped())
                    {
                        if (ticks++ % OperationContext.ProgressEveryTicks == 0) ctx.Progress(ShaperJobState.Running, done, total, label);
                        budget = BudgetMs(ctx);
                        watch.Restart();
                        int applied = 0;
                        bool stalled = false;
                        while (!Stopped())
                        {
                            double left = budget - watch.Elapsed.TotalMilliseconds;
                            if (applied > 0 && (left <= 0 || applied >= perTickBlocks)) break;
                            int most = (int)Math.Clamp(left / msPerBlock, 1, perTickBlocks - applied);
                            int before = progress.BlocksApplied;
                            double started = watch.Elapsed.TotalMilliseconds;
                            try { progress = set.Apply(most, group.Options); }
                            catch
                            {
                                // The set can't say what this call wrote: look at everything it was asked for so far (to the
                                // end at once after a cancel: the player still hears how much stands).
                                long landed = 0;
                                var look = new Pacer(ctx, int.MaxValue, throwOnCancel: false);
                                for (int g = 0; g < groups.Count && (g == 0 ? 0 : groups[g - 1].BlockEnd) < (long)before + most; g++)
                                {
                                    if (!Stopped()) await look.Step();
                                    landed += Landed(world, plan, groups[g].Box);
                                }
                                changed = changedBefore + Math.Max(progress.CellsChanged, landed);
                                throw;
                            }
                            int blocks = progress.BlocksApplied - before;
                            changed = changedBefore + progress.CellsChanged;
                            while (groupsDone < groups.Count && groups[groupsDone].BlockEnd <= progress.BlocksApplied) done += groups[groupsDone++].Cells;
                            if (blocks > 0)
                            {
                                applied += blocks;
                                reloaded = false;
                                msPerBlock = Math.Clamp((msPerBlock + (watch.Elapsed.TotalMilliseconds - started) / blocks) / 2, 0.0002, 1);
                            }
                            if (progress.Done || progress.Refused || progress.Waiting || blocks == 0) { stalled = blocks == 0; break; }
                        }
                        if (progress.Done || Stopped()) break;
                        if (progress.Refused)
                        {
                            // Nothing of that call was written, and the set can't step past it: a cut or move goes back whole;
                            // otherwise the rest goes chunk by chunk, so only the refused chunks stay as they were.
                            if (objects is { AllOrNothing: true }) { objects.Failure = ShaperLocale.In(ctx.Language, "ops.cells.refused_part"); break; }
                            fallBack = true;
                            break;
                        }
                        if (stalled && !progress.Waiting) { fallBack = true; break; }
                        if (stalled)
                        {
                            // The next block's tiles went away (the player moved off): ask for the area again, as the read did, once.
                            if (reloaded) { Unloaded(); break; }
                            reloaded = true;
                            bool loaded = true;
                            foreach (var part in KilnParts(plan.Box))
                                if (!await world.LoadAsync(part).WaitAsync(ctx.Cancel)) { loaded = false; break; }
                            if (!loaded) { Unloaded(); break; }
                            continue;
                        }
                        await ctx.NextTick();
                    }
                    if (fallBack && !Stopped())
                    {
                        chunks = await ctx.OffTick("shaper.chunks", cancel => Chunks(plan, GroupEdge(set.BlockEdge, moved), groupsDone, cancel, moved));
                        if (chunks.Count > 0 && !Stopped()) await ctx.NextTick();
                    }
                }
                int next = 0;
                while (objects?.Failure is null && next < chunks.Count && !Stopped())
                {
                    if (ticks++ % OperationContext.ProgressEveryTicks == 0) ctx.Progress(ShaperJobState.Running, done, total, label);
                    budget = BudgetMs(ctx);
                    watch.Restart();
                    int written = 0;
                    while (next < chunks.Count && !Stopped() && (written == 0 || (watch.Elapsed.TotalMilliseconds < budget && (perTick == 0 || written < perTick))))
                    {
                        var chunk = chunks[next++];
                        written++;
                        CellWrite r;
                        try { r = Write(world, chunk, group.Options, onWritten); }
                        catch
                        {
                            changed += Landed(world, plan, chunk.Box, mask => onWritten?.Invoke(chunk with { Mask = mask }));
                            throw;
                        }
                        if (r.Refusal == CellWriteRefusal.NotLoaded) { Unloaded(); break; }
                        if (r.Refusal == CellWriteRefusal.Refused)
                        {
                            refused += chunk.Cells;
                            // review: a cut or move goes whole or not at all; a refused part would leave what it moved gone.
                            if (objects is { AllOrNothing: true }) { objects.Failure = ShaperLocale.In(ctx.Language, "ops.cells.refused_part"); break; }
                        }
                        changed += r.CellsChanged;
                        done += chunk.Cells;
                    }
                    if (notLoaded || objects?.Failure is not null) break;
                    if (next < chunks.Count && !Stopped()) await ctx.NextTick();
                }
            }
            await Cells(plan, set, groups, chunks);
            kept += KeptOf(set, chunks);
            // s8-1218: a change in parts: each next part is read and planned (on and off the tick, by the caller) only when the
            // one before is written, so memory holds one part at a time; each part compares with what it read itself.
            while (more is not null && objects?.Failure is null && !notLoaded && !full && !Stopped())
            {
                var part = await more();
                if (part is null) break;
                using (part)
                {
                    if (part.Count == 0 || Stopped()) continue;
                    total += part.Count;
                    var partSet = world.PatchCells && onWritten is null ? world.NewPatchSet() : null;
                    var partGroups = partSet is null ? [] : await ctx.OffTick("shaper.patches", cancel => Fill(Told(part), partSet, cancel));
                    var partChunks = partSet is null ? await ctx.OffTick("shaper.chunks", cancel => Chunks(Told(part), cancel)) : [];
                    if (Stopped()) break;
                    // Stop while everything can still be undone: a ball of 55 million cells took all the memory there was, and then
                    // its undo had none (lab, 12-22). A lent transaction's caller puts it all back then, undo or not.
                    if (changed > 0 && !RoomToGoOn(kept, KeptOf(partSet, partChunks), transaction is not null || KernelOperation.UndoWorks(ctx)))
                    {
                        full = true;
                        stop = KernelOperation.UndoWorks(ctx) ? ShaperLocale.In(ctx.Language, "ops.cells.no_memory_undo") : ShaperLocale.In(ctx.Language, "ops.cells.no_memory_partway");
                        ctx.Services?.Log($"Kiln Shaper: {label} from {ctx.Caller.Name} stopped at {changed:N0} cells: more wouldn't fit in the memory Kiln gives its mods.");
                        break;
                    }
                    await Cells(part, partSet, partGroups, partChunks);
                    kept += KeptOf(partSet, partChunks);
                }
            }
            if (objects is { After.Count: > 0, Failure: null } && !notLoaded && !full && !Stopped())
            {
                // On a tick of their own, too.
                if (objects.Calls.Count > 0 || chunks.Count > 0 || set is not null) await ctx.NextTick();
                await Objects(objects.After, null);
            }
        }
        // A cancel while a later part is prepared off the tick: the canceled ending below, like any other cancel.
        catch (OperationCanceledException) when (ctx.Cancel.IsCancellationRequested) { }
        catch (Exception e) when (transaction is null) { broke = ExceptionDispatchInfo.Capture(e); }
        finally
        {
            Close();
        }
        bool canceled = ctx.Cancel.IsCancellationRequested;
        if (broke is { SourceException: var error })
        {
            // Kiln refuses a temporary write before it changes a cell when its journal for them takes no more ("unavailable",
            // as for a stopped world).
            bool temporaryFull = ctx.Edit.Temporary && error is BuildException { Code: KilnUnavailable } && world.Available;
            // Nothing written (the journal has no entry either: a writer's fault can leave cells it never counted): the
            // caller hears the exception itself.
            if (changed == 0 && journal == 0 && objects is not { Done: > 0 } && !temporaryFull)
            {
                EndPutBack();
                broke.Throw();
            }
            ctx.Services?.Log($"Kiln Shaper: {label} broke off while it was written ({error}).");
            if (!canceled)
            {
                bool noMemory = error is OutOfMemoryException;
                stop = temporaryFull ? ShaperLocale.In(ctx.Language, "ops.cells.temporary_full_partway")
                    : noMemory ? ShaperLocale.In(ctx.Language, "ops.cells.no_memory_partway") : ShaperLocale.In(ctx.Language, "ops.cells.broke_off_partway");
                string whole = temporaryFull ? ShaperLocale.In(ctx.Language, "ops.cells.temporary_full")
                    : noMemory ? ShaperLocale.In(ctx.Language, "ops.cells.no_memory") : ShaperLocale.In(ctx.Language, "ops.cells.broke_off");
                if (objects is { AllOrNothing: true }) objects.Failure ??= whole;
                else if (changed == 0 && objects is not { Done: > 0 }) stop = journal == 0 ? whole : whole + " " + KernelOperation.PutBackWords(ctx, false);
            }
        }
        if (canceled && (putBack is not null || PutsBack()))
        {
            HistoryStep? undo = null;
            try { undo = await (putBack ??= Undo()); }
            catch (Exception e) // out of memory too: the player hears that some of it still stands
            {
                ctx.Services?.Log($"Kiln Shaper: a canceled edit couldn't be put back ({e.Message}).");
            }
            EndPutBack();
            objects!.PutBack = !unwithdrawnFailure && (journal != 0 ? undo is { Complete: true } : changed == 0 && objects.Done == 0);
            ctx.Progress(ShaperJobState.Done, done, total, label);
            return new JobOutcome(false, true, objects.PutBack, journal, objects.PutBack ? 0 : Standing(undo), "");
        }
        if (objects?.Failure is { } failure)
        {
            // Put back what the edit did: its one entry. If Kiln can't now (another undo running, the server stopping), the
            // player hears that some changes remain.
            HistoryStep? undo = null;
            try { undo = journal != 0 ? await world.UndoEntry(journal) : null; }
            catch (Exception e)
            {
                ctx.Services?.Log($"Kiln Shaper: a refused edit couldn't be put back ({e.Message}).");
            }
            EndPutBack();
            objects.PutBack = !unwithdrawnFailure && (journal != 0 ? undo is { Complete: true } : changed == 0 && objects.Done == 0);
            ctx.Progress(ShaperJobState.Done, done, total, label);
            return new JobOutcome(false, false, objects.PutBack, journal, objects.PutBack ? 0 : Standing(undo), failure);
        }
        ctx.Progress(ShaperJobState.Done, done, total, label);
        bool complete = !canceled && !notLoaded && !full && broke is null;
        long did = changed + (objects?.Done ?? 0);
        if (!complete && did == 0)
            return new JobOutcome(false, canceled, journal == 0, journal, 0, notLoaded ? ShaperLocale.In(ctx.Language, "ops.cells.unloaded_nothing_changed") : stop) { Partial = true };
        if (complete && did == 0 && refused > 0)
            return new JobOutcome(false, false, true, journal, 0, ShaperLocale.In(ctx.Language, "ops.cells.refused"));
        // Some of it was refused and the rest is written: the player hears that, not that everything was done.
        bool refusedSome = complete && refused > 0;
        if (refusedSome)
        {
            complete = false;
            stop = ShaperLocale.In(ctx.Language, "ops.cells.refused_some");
        }
        return new JobOutcome(complete, canceled, false, journal, changed, stop, NotUndoable: !complete && !KernelOperation.UndoWorks(ctx))
            { Partial = !complete, RefusedSome = refusedSome, NoMemory = full };
    }

    /// <summary>What Kiln keeps of a cell it changed, in bytes: the cell before and after, and the upkeep of its block. An undo keeps as
    /// much again, for the redo, while it still has the first.</summary>
    internal const int UndoBytes = 5;

    // Whether an edit that wrote these cells can write the next part and still be undone. Without an undo Kiln keeps the first of the two
    // all the same until the edit is done.
    private static bool RoomToGoOn(long kept, long next, bool undo) =>
        BlueprintMemory.HasRoomForMore((undo ? kept + 2 * next : next) * UndoBytes);

    /// <summary>s8-1218: engine blocks in one 32-cell game chunk (64 for 8-cell blocks): what
    /// <see cref="ShaperServerSettings.EditChunksPerTick"/> means on the patch path.</summary>
    public static int BlocksPerChunk(int blockEdge)
    {
        int per = Math.Max(1, ChunkCells / Math.Max(1, blockEdge));
        return per * per * per;
    }

    /// <summary>One chunk: compare-and-write; if a compared cell changed since the read, read the chunk again and write only
    /// the cells that still hold what was read.</summary>
    internal static CellWrite Write(IShaperWorld world, ChunkWrite chunk, BuildOptions options, Action<ChunkWrite>? onWritten = null)
    {
        void Observe(CellWrite r, ChunkWrite actual)
        {
            if (r.Refusal == CellWriteRefusal.None && r.CellsChanged > 0) onWritten?.Invoke(actual);
        }
        var r = world.WriteIfUnchanged(chunk.Box, chunk.After, chunk.Expected, options, chunk.Mask);
        if (r.Refusal != CellWriteRefusal.Changed) { Observe(r, chunk); return r; }
        Voxel[] now;
        try { now = world.Read(chunk.Box); }
        catch (Exception e) when (e is BuildException or KilnUnavailableException) { return new CellWrite(0, CellWriteRefusal.NotLoaded, e.Message); }
        var mask = new bool[chunk.Mask.Length];
        bool any = false;
        for (int i = 0; i < mask.Length; i++)
            if (chunk.Mask[i] && now[i].Raw == chunk.Expected[i].Raw) any = mask[i] = true;
        if (!any) return new CellWrite(0);
        r = world.WriteIfUnchanged(chunk.Box, chunk.After, chunk.Expected, options, mask);
        Observe(r, chunk with { Mask = mask });
        return r.Refusal == CellWriteRefusal.Changed ? new CellWrite(0) : r;
    }

    // A composed edit owns the transaction until its water calls and any terrain restoration finish. In particular a
    // cancel of the cell pass must not commit it while Water.Run still holds its pending-water lease.
    private sealed class BorrowedGroup(IShaperEditGroup group) : IShaperEditGroup
    {
        public BuildOptions Options => group.Options;
        public PasteOptions PasteOptions(PasteOptions? from = null) => group.PasteOptions(from);
        public long Commit() => 0;
        public void Dispose() { }
    }
}

/// <summary>What one object call of an edit did: done, skipped (the object changed since it was checked and stays), or
/// failed (with the words for the player; the edit stops and is put back).</summary>
public readonly record struct ObjectCall(bool Done, string? Failure = null)
{
    /// <summary>A placement whose tracked component write must succeed before we commit the transaction.</summary>
    internal Task<bool>? Confirmation { get; init; }
    /// <summary>Withdraws an unconfirmed placement before commit (or when no undo entry exists).</summary>
    internal Func<BuildOptions, bool, bool>? UndoUnconfirmed { get; init; }
    public static ObjectCall Ok => new(true);
    public static ObjectCall Skip => new(false);
    public static ObjectCall Fail(string why) => new(false, why);
}

/// <summary>perf-mod: an edit's object calls (removals, placements), made on the transaction its cells are written on (one
/// undo entry), paced like them (<see cref="CellIo.WriteAsync"/>). Tick thread: each call gets the transaction's options.</summary>
public sealed class EditObjects(IReadOnlyList<Func<BuildOptions, ObjectCall>> calls)
{
    /// <summary>The calls before the cells, in order: what goes, while the blocks it stands on are still there.</summary>
    public IReadOnlyList<Func<BuildOptions, ObjectCall>> Calls { get; } = calls;

    /// <summary>For each of <see cref="Calls"/> whether it shares the tick of the one before it (null: none has to).</summary>
    public IReadOnlyList<bool>? WithPrevious { get; init; }

    /// <summary>The calls after the cells, in order: what comes, once the blocks it stands on are there.</summary>
    public IReadOnlyList<Func<BuildOptions, ObjectCall>> After { get; init; } = [];

    /// <summary>Calls that did their change.</summary>
    public int Done { get; internal set; }

    /// <summary>Calls that left their object (it changed since it was checked).</summary>
    public int Skipped { get; internal set; }

    /// <summary>The failed call's words, or null.</summary>
    public string? Failure { get; internal set; }

    /// <summary>After a failure (or a cancel with <see cref="PutBackOnCancel"/>): everything the edit did is back.</summary>
    public bool PutBack { get; internal set; }

    /// <summary>A cancel before every call is made puts back what the edit did (a move half done would leave objects gone),
    /// instead of keeping it.</summary>
    public bool PutBackOnCancel { get; init; }

    /// <summary>With <see cref="PutBackOnCancel"/>: a cancel while the cells go puts everything back too (perf-mod review: a
    /// cut or move half written leaves the area half moved). A chunk the world refuses
    /// stops it and puts everything back, as a failed object call does; so do an area that unloads and a world that throws.</summary>
    public bool AllOrNothing { get; init; }

    /// <summary>How far a move carries its cells (default: not a move). The cells are then written from the end it moves
    /// toward, so every copy stands before its original goes: a move cut off for good (the server stops, which also ends any
    /// put-back) leaves blocks twice at worst, never nowhere.</summary>
    public CellPos MovedBy { get; init; }
}
