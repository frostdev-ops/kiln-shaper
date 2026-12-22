using System.Globalization;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Core.Patterns;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;
using Ids = KilnShaper.Panel.ShaperToolIds;

namespace KilnShaper.Tools;

/// <summary><c>fill &lt;material&gt; &lt;radius&gt; [depth]</c> (s1-tools item 3): fills the hole around the player's feet,
/// up to the level they stand on (<see cref="FloodFill"/>). Depth is levels below the feet, the radius by default.
/// <c>pos=x,y,z</c> starts at that cell instead of the feet. The panel uses it to pin a preview.
/// It works like the kernels: one plan from the read, a preview of K3 pages from that plan, and an apply that writes it as one
/// undo entry, leaving any cell that changed since the read. A typed command applies at once.
/// It has no size limit of its own, only what one array holds. With a player's size limit it looks through no more
/// than <see cref="Selections.SelectionLimits.SizeHeadroom"/> times that limit, from the top down.</summary>
public sealed class FillHoleOperation : ShaperOperation
{
    /// <summary>The largest radius (s8-1218: no limit of Shaper's own; the fill's box must fit one array).</summary>
    public const int MaxRadius = KernelArgs.NoMax;

    /// <summary>The largest depth (s8-1218: no limit of Shaper's own).</summary>
    public const int MaxDepth = KernelArgs.NoMax;

    /// <summary>The depth's key.</summary>
    public const string DepthKey = "depth";

    /// <inheritdoc/>
    public override string Id => "fill";

    /// <inheritdoc/>
    public override string DisplayName => "Fill hole";

    /// <inheritdoc/>
    public override ShaperTabs Tab => ShaperTabs.Shape;

    /// <inheritdoc/>
    public override OperationTraits Traits => OperationTraits.Edits | OperationTraits.Destructive;

    /// <inheritdoc/>
    public override bool SupportsPreview => true;

    /// <inheritdoc/>
    public override string Usage => "fill <material> <radius> [depth]";

    /// <inheritdoc/>
    /// <remarks><c>fill water</c> pours Kiln.Water into the same basin (s4-water).</remarks>
    public override string? HandOff(ShaperRequest request) => WaterOps.WaterIds.NamesWater(request.Args) ? WaterOps.WaterIds.Fill : null;

    // How deep the first look goes when a size limit doesn't allow the whole box.
    private const int FirstDepth = 4;

    private sealed record Setup(CellPos Start, int Radius, int Depth, ICellPattern Pattern, CellBox Box)
    {
        // The part of the box down to a depth.
        public CellBox To(int depth) => depth == Depth ? Box : FloodFill.Bounds(Start.ToCore(), Radius, depth).ToKiln();
    }

    private Setup? Prepare(OperationContext ctx, out OperationOutcome? refusal)
    {
        refusal = null;
        var pattern = KernelArgs.Pattern(ctx, 0, out var error);
        if (pattern is null) return Refuse(RefusalCode.BadArguments, error ?? ShaperLocale.In(ctx.Language, "ops.fill.pick_material"), out refusal);
        if (ctx.Args.NamedOr(Ids.Radius, 1) is null)
            return Refuse(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.fill.say_radius"), out refusal);
        if (!KernelArgs.Int(ctx, Ids.Radius, 1, 1, 1, MaxRadius, out int radius, out error) ||
            !KernelArgs.Int(ctx, DepthKey, 2, radius, 1, MaxDepth, out int depth, out error))
            return Refuse(RefusalCode.BadArguments, error!, out refusal);
        CellPos start;
        if (ctx.Args.Get("pos") is { } pinned)
        {
            if (!ShaperArgs.TryParseCell(pinned, out start)) return Refuse(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.fill.pos_not_a_cell"), out refusal);
        }
        else if (ctx.Services?.Players is { } players && players.TryGetPosition(ctx.Caller.Player, out var feet))
            // a quarter cell up: standing exactly on the ground is the air cell above it
            start = ctx.World.CellOf(new WorldPosition(feet.X, feet.Y + ctx.World.CellSize / 4, feet.Z));
        else return Refuse(RefusalCode.Unavailable, ShaperLocale.In(ctx.Language, "ops.fill.where_are_you"), out refusal);
        if (FloodFill.IsAirOnly(pattern, start.ToCore()))
            return Refuse(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.fill.not_air"), out refusal);
        CellBox box;
        try
        {
            depth = start.Y - WaterOps.WaterSpans.Bottom(start.Y, depth); // the world's cells begin at 0
            box = FloodFill.Bounds(start.ToCore(), radius, depth).ToKiln();
        }
        catch (OverflowException) { return Refuse(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.fill.past_edge"), out refusal); }
        long cells = SafeCells.Count(box);
        // s8-1218: no size limit of Shaper's own; the fill plans its whole box at once, which one array must hold.
        if (cells > Array.MaxLength)
            return Refuse(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "ops.fill.too_far"), out refusal);
        var setup = new Setup(start, radius, depth, pattern, box);
        return FirstLook(ctx, setup) > 0 ? setup : Refuse(RefusalCode.TooLarge, TooWide(ctx), out refusal);
    }

    private static string TooWide(OperationContext ctx) => ShaperLocale.In(ctx.Language, "ops.fill.too_wide", ctx.Grant.MaxCells);

    // A group's size limit covers what the fill looks through too, as with curves and round shapes. A box within that is read
    // at once; a bigger one from the top down, each time twice as deep, until the hole ends. 0: not even the top fits.
    private static int FirstLook(OperationContext ctx, Setup s) =>
        !Selections.SelectionLimits.TooManyToScan(s.Box.Count, ctx.Grant) ? s.Depth : NextLook(ctx, s, 0, 0);

    // The depth of the look after one down to depth, with read cells looked at so far; 0 when the limit allows no deeper one.
    private static int NextLook(OperationContext ctx, Setup s, int depth, long read)
    {
        long level = (long)s.Box.SizeX * s.Box.SizeZ;
        long fits = (ctx.Grant.MaxCells * Selections.SelectionLimits.SizeHeadroom - read) / level - 1;
        long next = Math.Min(Math.Min(s.Depth, depth == 0 ? FirstDepth : 2L * depth), fits);
        return next > depth ? (int)next : 0;
    }

    private static Setup? Refuse(RefusalCode code, string text, out OperationOutcome? refusal)
    {
        refusal = OperationOutcome.Refused(code, text);
        return null;
    }

    /// <inheritdoc/>
    /// <remarks>The box is only where it looks: bases, zones and protected objects are checked by the cells it fills
    /// (<see cref="OperationContext.PlanCheck"/>). The cell count is not known before the read either, so the player's cap is checked
    /// on the plan.</remarks>
    public override OperationFootprint Footprint(OperationContext context, out OperationOutcome? refusal) =>
        Prepare(context, out refusal) is not { } s ? OperationFootprint.None
            : context.PlanCheck is null ? new OperationFootprint(s.Box, 0) { Takes = OnTop.Never } : new OperationFootprint(null, 0) { Searched = s.Box };

    /// <inheritdoc/>
    public override async Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        if (Prepare(ctx, out var refusal) is not { } s) return refusal!;
        long read = 0;
        for (int depth = FirstLook(ctx, s); ;)
        {
            var look = await LookAsync(ctx, s, s.To(depth), depth);
            if (!look.Deeper)
            {
                using var plan = look.Plan;
                return look.Refusal ?? await Checked(ctx, s, plan!) ?? await FinishAsync(ctx, plan!);
            }
            read += look.Read;
            depth = NextLook(ctx, s, depth, read);
            if (depth == 0) return OperationOutcome.Refused(RefusalCode.TooLarge, TooWide(ctx));
        }
    }

    // The checks its footprint left out, on the cells it fills. It only fills empty ones, so nothing loses the ground it stands on.
    private static async Task<OperationOutcome?> Checked(OperationContext ctx, Setup s, KernelPlan plan)
    {
        if (ctx.PlanCheck is not { } check) return null;
        var cells = await ctx.OffTick("shaper.reach", cancel => ChangedCells.Of(plan, s.Box, cancel));
        var b = plan.Box;
        return check(new OperationFootprint(s.Box, cells.CellCount) { Scope = new FootprintScope(cells, 1), Takes = OnTop.Never },
            new CellBox(b.X - 1, b.Y - 1, b.Z - 1, b.SizeX + 2, b.SizeY + 2, b.SizeZ + 2));
    }

    // What one look found: the plan or a refusal, or that the hole goes on below what was read.
    private readonly record struct Look(KernelPlan? Plan, OperationOutcome? Refusal, bool Deeper = false, long Read = 0);

    private static async Task<Look> LookAsync(OperationContext ctx, Setup s, CellBox box, int depth)
    {
        Voxel[] voxels;
        try { voxels = await CellIo.ReadAsync(ctx, box); }
        catch (Exception e) when (e is KilnUnavailableException or NotSupportedException or TimeoutException or BuildException or ArgumentException)
        {
            return new(null, OperationOutcome.Refused(RefusalCode.Unavailable, ShaperLocale.In(ctx.Language, "ops.fill.unreadable_loaded")));
        }
        if (voxels.Length != box.Count)
            return new(null, OperationOutcome.Refused(RefusalCode.Unavailable, ShaperLocale.In(ctx.Language, "ops.fill.unreadable")));
        ctx.Cancel.ThrowIfCancellationRequested();
        // Block occupancy (Kiln.Build's BlockAt) is a tick-thread read; the flood and the plan run off the tick (perf-mod).
        KilnShaper.Core.CellVolume? asked = null;
        if (KernelOperation.Asks(ctx.World) is { } asks)
        {
            await ctx.NextTick();
            ctx.Cancel.ThrowIfCancellationRequested();
            asked = KernelOperation.Volume(box, voxels, asks);
        }
        long max = ctx.Grant.MaxCells > 0 ? ctx.Grant.MaxCells : long.MaxValue;
        var (flood, plan, deeper) = await ctx.OffTick("shaper.fill", cancel =>
        {
            var volume = asked ?? KernelOperation.Volume(box, voxels, cancel: cancel);
            var f = FloodFill.Run(volume, s.Start.ToCore(), s.Radius, depth, s.Pattern, max, cancel);
            cancel.ThrowIfCancellationRequested();
            // The hole goes on below when the fill reached the lowest level it was shown and was asked to go further.
            bool more = depth < s.Depth && FloodFill.Reached(f, s.Start.Y - depth, cancel);
            return (f, f.StartBlocked || f.TooMany || more ? KernelPlan.Empty : KernelPlan.From(f.Changes, box, pooled: true, cancel), more);
        });
        if (deeper) return new(null, null, true, box.Count);
        if (flood.StartBlocked)
            return new(plan, OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.fill.inside_solid")));
        if (flood.TooMany)
            return new(plan, OperationOutcome.Refused(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "ops.fill.too_many_cells", max)));
        return new(plan, plan.Count > 0 ? null
            : OperationOutcome.Refused(RefusalCode.Nothing, ShaperLocale.In(ctx.Language, "ops.fill.no_hole")));
    }

    // Shows the plan, or pays for it and writes it.
    private static async Task<OperationOutcome> FinishAsync(OperationContext ctx, KernelPlan plan)
    {
        var data = plan.Data();
        if (ctx.PreviewOnly)
        {
            string costNote = MaterialCostGate.IsActive(ctx)
                ? MaterialCostGate.PreviewNote(ctx, MaterialCostGate.Evaluate(ctx, plan.MaterialCounts(), plan.Box), data)
                : "";
            data.Set("faces", await KernelOperation.SendPreview(ctx, plan));
            return OperationOutcome.Done((plan.Count == 1 ? ShaperLocale.In(ctx.Language, "ops.fill.would_one", plan.Count)
                : ShaperLocale.In(ctx.Language, "ops.fill.would_other", plan.Count)) + costNote, data: data);
        }
        // Counting visits every planned cell on the tick: only when something is charged for them.
        var (payment, costRefusal) = MaterialCostGate.IsActive(ctx)
            ? await MaterialCostGate.ChargeAsync(ctx, plan.MaterialCounts(), plan.Box) : (MaterialPayment.Free, null);
        if (costRefusal is not null) return costRefusal;
        var tracker = MaterialWriteTracker.For(payment!, plan);
        JobOutcome job;
        try { job = await KernelOperation.Apply(ctx, plan, tracker?.Handler); }
        catch
        {
            await payment!.RefundAsync();
            throw;
        }
        string refundNote = await MaterialCostGate.RefundUnusedAsync(ctx, payment!, job.RollbackComplete, job.CellsChanged, tracker?.Written);
        string filled = job.CellsChanged == 1 ? ShaperLocale.In(ctx.Language, "ops.fill.filled_one", job.CellsChanged)
            : ShaperLocale.In(ctx.Language, "ops.fill.filled_other", job.CellsChanged);
        if (job.Succeeded && !job.NotUndoable && KernelOperation.UndoWorks(ctx))
            return OperationOutcome.Done(filled + " " + ShaperLocale.In(ctx.Language, "ops.fill.undo_takes_back") + refundNote, job.CellsChanged, job.JournalId, data);
        var outcome = OperationOutcome.FromJob(job, filled, ctx.Language);
        if (refundNote.Length > 0) outcome = outcome with { Text = outcome.Text + refundNote };
        return outcome.Ok ? outcome with { Data = data } : outcome;
    }
}
