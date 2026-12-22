using KilnShaper.Core.Ops;
using KilnShaper.Operations;
using CellBox = Kiln.CellBox;
using CoreBox = KilnShaper.Core.CellBox;
using CoreSel = KilnShaper.Core.Selections.Selection;
using SCellChange = KilnShaper.Core.CellChange;
using SCellVolume = KilnShaper.Core.CellVolume;

namespace KilnShaper.Ops;

/// <summary>perf-mod: plans a kernel off the tick, a big one (<see cref="KernelCall.Slices"/>, at least
/// <see cref="MinCells"/> cells) as two z slabs on two Kiln tasks over one shared snapshot. The snapshot is built by
/// whichever slab starts first (the other never waits on a queued task); the slab that ends last joins both into the plan,
/// so the tick only gets the finished plan. The plan is the same as the whole kernel's, change for change. A canceled kernel
/// stops within a layer (<see cref="ComputeCancel"/>), so a replaced preview gives its worker back at once; and a preview
/// takes one task while another player's change is being worked out.</summary>
internal static class KernelSlabs
{
    /// <summary>Below this many selected cells, one task (a split costs more than it saves).</summary>
    public const long MinCells = 64L * 64 * 64;

    public static async Task<KernelPlan> Plan(OperationContext ctx, KernelCall call, CoreSel core, CellBox bounds, CellBox readBox,
        Func<CancellationToken, SCellVolume> volumeOf)
    {
        var share = EditShare.Of(ctx);
        using var planning = share?.Plan(ctx.Caller.Player);
        int slabs = call.Slices && bounds.Count >= MinCells && bounds.SizeZ >= 2 ? Math.Min(ctx.Parallelism, 2) : 1;
        if (ctx.PreviewOnly && share?.OthersPlan(ctx.Caller.Player) == true) slabs = 1;
        if (slabs < 2)
            return await ctx.OffTick("shaper.plan", cancel =>
            {
                var volume = volumeOf(cancel);
                cancel.ThrowIfCancellationRequested();
                using var stops = ComputeCancel.Open(cancel);
                var (proposed, _) = Run(call, volume, core, volume.Bounds);
                cancel.ThrowIfCancellationRequested();
                return KernelPlan.From(proposed, bounds, pooled: true, cancel);
            });
        var run = new Shared(call, core, bounds, () => volumeOf(ctx.Cancel), slabs);
        // Split the selection's depth in two; the slabs reach to the read box's edges, so together they cover all of it.
        int mid = bounds.Z + bounds.SizeZ / 2;
        var clips = new[]
        {
            new CoreBox(readBox.X, readBox.Y, readBox.Z, readBox.SizeX, readBox.SizeY, mid - readBox.Z),
            new CoreBox(readBox.X, readBox.Y, mid, readBox.SizeX, readBox.SizeY, readBox.Z + readBox.SizeZ - mid),
        };
        var tasks = new Task<KernelPlan?>[slabs];
        for (int i = 0; i < slabs; i++)
        {
            int slab = i;
            tasks[i] = ctx.OffTick("shaper.plan", cancel => run.Slab(slab, clips[slab], cancel));
        }
        try { await Task.WhenAll(tasks); }
        catch
        {
            foreach (var t in tasks)
                if (t.IsCompletedSuccessfully) t.Result?.Dispose();
            throw;
        }
        return tasks[0].Result ?? tasks[1].Result ?? throw new InvalidOperationException("No slab joined the plan.");
    }

    /// <summary>The kernel's proposals for the cells of <paramref name="clip"/>, in runs (<see cref="ComputeSlab.RunCells"/>), and how
    /// many per-cell passes it made: only after exactly one are they the clip's own (<see cref="ComputeSlab"/>).</summary>
    public static (IReadOnlyList<List<SCellChange>> Proposed, int Passes) Run(KernelCall call, SCellVolume volume, CoreSel core, CoreBox clip)
    {
        using (var slab = ComputeSlab.Open(clip, inRuns: true))
        {
            var returned = call.Run(volume, core);
            if (slab.Joined(returned) is { } all) return (all, slab.Calls);
        }
        using (var slab = ComputeSlab.Open(clip)) return ([call.Run(volume, core)], slab.Calls);
    }

    private sealed class Shared(KernelCall call, CoreSel core, CellBox bounds, Func<SCellVolume> volumeOf, int slabs)
    {
        private readonly Lazy<SCellVolume> volume = new(volumeOf, LazyThreadSafetyMode.ExecutionAndPublication);
        private readonly IReadOnlyList<List<SCellChange>>[] parts = new IReadOnlyList<List<SCellChange>>[slabs];
        private readonly int[] passes = new int[slabs];
        private int left = slabs;

        public KernelPlan? Slab(int i, CoreBox clip, CancellationToken cancel)
        {
            var v = volume.Value;
            cancel.ThrowIfCancellationRequested();
            using var stops = ComputeCancel.Open(cancel);
            (parts[i], passes[i]) = Run(call, v, core, clip);
            cancel.ThrowIfCancellationRequested();
            if (Interlocked.Decrement(ref left) != 0) return null;
            // The last slab joins. A kernel that made no per-cell pass ran whole in each slab: one slab's output is it. One
            // that made several can't be joined in order: it runs whole here.
            if (Array.TrueForAll(passes, n => n == 1)) return KernelPlan.From([.. parts.SelectMany(p => p)], bounds, pooled: true, cancel);
            var whole = Array.TrueForAll(passes, n => n == 0) ? parts[0] : Run(call, v, core, v.Bounds).Proposed;
            cancel.ThrowIfCancellationRequested();
            return KernelPlan.From(whole, bounds, pooled: true, cancel);
        }
    }
}
