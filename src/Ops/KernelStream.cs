using Kiln;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Selections;
using KilnShaper.Operations;
using KilnShaper.Server;
using CoreBox = KilnShaper.Core.CellBox;
using CoreSel = KilnShaper.Core.Selections.Selection;
using SCellVolume = KilnShaper.Core.CellVolume;

namespace KilnShaper.Ops;

/// <summary>s8-1218 (owner, 12-04: no size limit): a very big kernel run in parts. The selection is cut into columns of whole
/// height (tiles in x and z); each part reads its tile and the kernel's border around it, plans it off the tick (the kernel
/// visits only the tile: <see cref="ComputeSlab"/>) and is handed to <see cref="CellIo.WriteAsync"/>, which writes it on the
/// edit's one transaction before asking for the next. Memory holds one part (about
/// <see cref="ShaperServerSettings.EditPartCells"/> cells read), not the whole area, and every part compares with what it read
/// itself. Only for kernels that allow it (<see cref="KernelCall.Streams"/>) on a world with direct cells.</summary>
internal sealed class KernelStream
{
    private readonly OperationContext ctx;
    private readonly KernelCall call;
    private readonly CoreSel core;
    private readonly int border;
    private readonly IEnumerator<CellBox> tiles;

    /// <param name="onlyTheMiddle">far-shapes: only the part in the middle, where a round area has cells too: it tells whether the
    /// change works there at all.</param>
    public KernelStream(OperationContext ctx, KernelCall call, CoreSel core, CellBox bounds, int border, bool onlyTheMiddle = false)
    {
        this.ctx = ctx;
        this.call = call;
        this.core = core;
        this.border = Math.Max(0, border);
        var (boxes, total) = Tiles(bounds, this.border, PartCells(ctx));
        if (onlyTheMiddle)
            boxes = boxes.Take(1).Select(b => b with { X = bounds.X + (bounds.SizeX - b.SizeX) / 2, Z = bounds.Z + (bounds.SizeZ - b.SizeZ) / 2 });
        else boxes = boxes.Where(b => Holds(core, b));
        tiles = boxes.GetEnumerator();
        Total = total;
    }

    /// <summary>far-shapes: the biggest area (its box, in cells) a preview counts part by part, some twenty seconds at most.</summary>
    public const long MostPreviewed = 1L << 28;

    /// <summary>The cells one part reads at most (<see cref="ShaperServerSettings.EditPartCells"/>).</summary>
    public static int PartCells(OperationContext ctx) =>
        Math.Clamp(ctx.Services?.Settings.EditPartCells ?? ShaperServerSettings.DefaultEditPartCells, 32_768, 1 << 26);

    /// <summary>Whether this run goes in parts: a kernel that allows it, a mask that looks only at each cell (review: not
    /// <see cref="KernelArgs.MaskReadsNeighbours(OperationContext)"/>), and a selection bigger than one part.</summary>
    public static bool Wanted(OperationContext ctx, KernelCall call, CellBox bounds) =>
        call.Streams && !KernelArgs.MaskReadsNeighbours(ctx) && SafeCells.Count(bounds) > PartCells(ctx);

    /// <summary>Cells that change, in the parts planned so far.</summary>
    public long Count { get; private set; }

    /// <summary>Cells that gain matter, in the parts planned so far.</summary>
    public long Added { get; private set; }

    /// <summary>Cells that lose matter, in the parts planned so far.</summary>
    public long Removed { get; private set; }

    /// <summary>Cells that change material, in the parts planned so far.</summary>
    public long Repainted { get; private set; }

    /// <summary>Parts read and planned so far.</summary>
    public int Parts { get; private set; }

    /// <summary>All the parts its box makes, with those a round area leaves out (<see cref="Holds"/>).</summary>
    public int Total { get; }

    /// <summary>The most cells one part read (its tile and border).</summary>
    public long LargestRead { get; private set; }

    /// <summary>Why it stopped before the last part (a part that couldn't be read), else null.</summary>
    public string? Stopped { get; private set; }

    /// <summary>What the kernel threw for a part (settings that don't work there), else null.</summary>
    public Exception? Error { get; private set; }

    /// <summary>The kernel doesn't make one per-cell pass after all, so it can't go in parts (known at the first part).</summary>
    public bool NotInParts { get; private set; }

    /// <summary>far-shapes: whether <paramref name="area"/> has a cell in <paramref name="tile"/> (of whole height). A ball or a round
    /// column leaves the corners of its box empty, a good fifth of it: they needn't be loaded and read. It is widest in its middle, so
    /// the tile's column nearest to that has cells when any has. Other shapes: always true, as it isn't that easy to tell.</summary>
    internal static bool Holds(CoreSel area, CellBox tile)
    {
        if (area.Kind is not (SelectionKind.Ellipsoid or SelectionKind.Cylinder)) return true;
        var b = area.Bounds;
        return area.Column(Math.Clamp(b.X + (b.SizeX - 1) / 2, tile.X, tile.X + tile.SizeX - 1),
            Math.Clamp(b.Z + (b.SizeZ - 1) / 2, tile.Z, tile.Z + tile.SizeZ - 1)) is not null;
    }

    /// <summary>Columns of whole height, in z then x order, each read box (the tile and the border around it) within
    /// <paramref name="most"/> cells and within what one Kiln.Build call takes across (so its reads stay whole rows). Handed
    /// out one at a time, so the first part of a very big edit starts at once; <c>Total</c> is how many there are.</summary>
    internal static (IEnumerable<CellBox> Boxes, int Total) Tiles(CellBox bounds, int border, int most)
    {
        long height = (long)bounds.SizeY + 2L * border;
        long columns = Math.Max(1, most / Math.Max(1, height));
        int widest = Math.Max(1, CellIo.KilnAxisCells - 2 * border);
        int tx = (int)Math.Clamp((long)Math.Sqrt(columns) - 2L * border, 1, Math.Min(widest, bounds.SizeX));
        int tz = (int)Math.Clamp(columns / (tx + 2L * border) - 2L * border, 1, Math.Min(widest, bounds.SizeZ));
        long across = (bounds.SizeX + (long)tx - 1) / tx, along = (bounds.SizeZ + (long)tz - 1) / tz;
        return (Boxes(), (int)Math.Min(int.MaxValue, across * along));

        IEnumerable<CellBox> Boxes()
        {
            for (long z = 0; z < bounds.SizeZ; z += tz)
            for (long x = 0; x < bounds.SizeX; x += tx)
                yield return new CellBox((int)(bounds.X + x), bounds.Y, (int)(bounds.Z + z), (int)Math.Min(tx, bounds.SizeX - x), bounds.SizeY,
                    (int)Math.Min(tz, bounds.SizeZ - z));
        }
    }

    /// <summary>The next part's plan (the caller owns it), or null when every part is done, the edit was canceled, or a part
    /// couldn't be read (<see cref="Stopped"/>). Reads on the tick, plans off it.</summary>
    public async Task<KernelPlan?> Next()
    {
        while (!ctx.Cancel.IsCancellationRequested && tiles.MoveNext())
        {
            var tile = tiles.Current;
            var read = new CellBox(checked(tile.X - border), checked(tile.Y - border), checked(tile.Z - border), checked(tile.SizeX + 2 * border),
                checked(tile.SizeY + 2 * border), checked(tile.SizeZ + 2 * border));
            LargestRead = Math.Max(LargestRead, read.Count);
            Voxel[] voxels;
            try { voxels = await CellIo.ReadAsync(ctx, read); }
            catch (OperationCanceledException) { return null; }
            catch (Exception e) when (e is KilnUnavailableException or NotSupportedException or TimeoutException or BuildException or ArgumentException)
            {
                Stopped = ShaperLocale.In(ctx.Language, "ops.kernel.stream.unreadable");
                return null;
            }
            SCellVolume? asked = null;
            if (KernelOperation.Asks(ctx.World) is { } asks)
            {
                await ctx.NextTick();
                if (ctx.Cancel.IsCancellationRequested) return null;
                asked = KernelOperation.Volume(read, voxels, asks);
            }
            var clip = new CoreBox(tile.X, tile.Y, tile.Z, tile.SizeX, tile.SizeY, tile.SizeZ);
            KernelPlan? plan;
            try
            {
                plan = await ctx.OffTick("shaper.plan", cancel =>
                {
                    var volume = asked ?? KernelOperation.Volume(read, voxels, cancel: cancel);
                    cancel.ThrowIfCancellationRequested();
                    List<KilnShaper.Core.CellChange> proposed;
                    int passes;
                    using var stops = ComputeCancel.Open(cancel);
                    using (var slab = ComputeSlab.Open(clip))
                    {
                        proposed = call.Run(volume, core);
                        passes = slab.Calls;
                    }
                    cancel.ThrowIfCancellationRequested();
                    return passes == 1 ? KernelPlan.From(proposed, tile, pooled: true, cancel) : null;
                });
            }
            catch (OperationCanceledException) { return null; }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or OverflowException)
            {
                Error = e;
                Stopped = ShaperLocale.In(ctx.Language, "ops.kernel.stream.settings");
                return null;
            }
            if (plan is null)
            {
                NotInParts = true;
                Stopped = ShaperLocale.In(ctx.Language, "ops.kernel.stream.not_in_parts");
                return null;
            }
            Parts++;
            Count += plan.Count;
            Added += plan.Added;
            Removed += plan.Removed;
            Repainted += plan.Repainted;
            if (plan.Count > 0) return plan;
            plan.Dispose();
        }
        return null;
    }
}
