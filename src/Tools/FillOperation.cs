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
/// Kiln.Build job (one undo entry), leaving any cell that changed since the read. A typed command applies at once.
/// It is capped at Kiln's largest read box and the player's cells at once.</summary>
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

    private sealed record Setup(CellPos Start, int Radius, int Depth, ICellPattern Pattern, CellBox Box);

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
        try { box = FloodFill.Bounds(start.ToCore(), radius, depth).ToKiln(); }
        catch (OverflowException) { return Refuse(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.fill.past_edge"), out refusal); }
        // A group's size limit covers what the fill looks through too, as with curves and round shapes.
        long cells = SafeCells.Count(box);
        if (Selections.SelectionLimits.TooManyToScan(cells, ctx.Grant))
            return Refuse(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "ops.fill.too_wide", ctx.Grant.MaxCells), out refusal);
        // s8-1218: no size limit of Shaper's own; the fill plans its whole box at once, which one array must hold (and, on
        // a world without direct cells, one Kiln.Build job must take).
        if ((!ctx.World.DirectCells && cells > KernelOperation.ReadLimit) || cells > Array.MaxLength)
            return Refuse(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "ops.fill.too_far"), out refusal);
        return new Setup(start, radius, depth, pattern, box);
    }

    private static Setup? Refuse(RefusalCode code, string text, out OperationOutcome? refusal)
    {
        refusal = OperationOutcome.Refused(code, text);
        return null;
    }

    /// <inheritdoc/>
    /// <remarks>The box is every cell it may change (base and protection checks, the kept-area record). The cell count is
    /// not known before the read, so the player's cap is checked on the plan.</remarks>
    public override OperationFootprint Footprint(OperationContext context, out OperationOutcome? refusal) =>
        Prepare(context, out refusal) is { } s ? new OperationFootprint(s.Box, 0) : OperationFootprint.None;

    /// <inheritdoc/>
    public override async Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        if (Prepare(ctx, out var refusal) is not { } s) return refusal!;
        Voxel[] voxels;
        try { voxels = await CellIo.ReadAsync(ctx, s.Box); }
        catch (Exception e) when (e is KilnUnavailableException or NotSupportedException or TimeoutException or BuildException or ArgumentException)
        {
            return OperationOutcome.Refused(RefusalCode.Unavailable, ShaperLocale.In(ctx.Language, "ops.fill.unreadable_loaded"));
        }
        if (voxels.Length != s.Box.Count)
            return OperationOutcome.Refused(RefusalCode.Unavailable, ShaperLocale.In(ctx.Language, "ops.fill.unreadable"));
        ctx.Cancel.ThrowIfCancellationRequested();
        // Block occupancy (Kiln.Build's BlockAt) is a tick-thread read; the flood and the plan run off the tick (perf-mod).
        KilnShaper.Core.CellVolume? asked = null;
        if (KernelOperation.Asks(ctx.World) is { } asks)
        {
            await ctx.NextTick();
            ctx.Cancel.ThrowIfCancellationRequested();
            asked = KernelOperation.Volume(s.Box, voxels, asks);
        }
        long max = ctx.Grant.MaxCells > 0 ? ctx.Grant.MaxCells : long.MaxValue;
        var (flood, plan) = await ctx.OffTick("shaper.fill", cancel =>
        {
            var volume = asked ?? KernelOperation.Volume(s.Box, voxels);
            var f = FloodFill.Run(volume, s.Start.ToCore(), s.Radius, s.Depth, s.Pattern, max);
            cancel.ThrowIfCancellationRequested();
            return (f, f.StartBlocked || f.TooMany ? KernelPlan.Empty : KernelPlan.From(f.Changes, s.Box, pooled: true));
        });
        using var owned = plan;
        if (flood.StartBlocked)
            return OperationOutcome.Refused(RefusalCode.BadArguments,
                ShaperLocale.In(ctx.Language, "ops.fill.inside_solid"));
        if (flood.TooMany)
            return OperationOutcome.Refused(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "ops.fill.too_many_cells", max));
        if (plan.Count == 0)
            return OperationOutcome.Refused(RefusalCode.Nothing,
                ShaperLocale.In(ctx.Language, "ops.fill.no_hole"));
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
        var tracker = MaterialWriteTracker.For(payment!, ctx.World, plan);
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
        if (job.Succeeded && !job.NotUndoable)
            return OperationOutcome.Done(filled + " " + ShaperLocale.In(ctx.Language, "ops.fill.undo_takes_back") + refundNote, job.CellsChanged, job.JournalId, data);
        var outcome = OperationOutcome.FromJob(job, filled, ctx.Language);
        if (refundNote.Length > 0) outcome = outcome with { Text = outcome.Text + refundNote };
        return outcome.Ok ? outcome with { Data = data } : outcome;
    }
}
