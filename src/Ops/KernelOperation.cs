using System.Globalization;
using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Share;
using CoreCell = KilnShaper.Core.Cell;
using CoreSel = KilnShaper.Core.Selections.Selection;
using SCellChange = KilnShaper.Core.CellChange;
using SCellVolume = KilnShaper.Core.CellVolume;

namespace KilnShaper.Ops;

/// <summary>An operation that runs one of core's kernels (M2) on the selection:
/// <list type="number">
/// <item>read the cells (plus a one-cell border for kernels that look at neighbours) and resolve unpainted blocks;</item>
/// <item>let the kernel propose changes, keeping only those inside the selection's bounds (what the pipeline checked);</item>
/// <item>a preview sends those changes as K3 surface pages (<see cref="ProposedSurface"/>: green added, red removed, blue
/// repainted) and answers the counts, writing nothing;</item>
/// <item>an apply writes the same plan over the ticks it needs, in one transaction: one undo entry in the player's history, with progress
/// and cancel. A cell someone changed since the read is left alone (compare and write).</item>
/// </list>
/// The same arguments and seed give the same plan, so the preview is what the apply does.</summary>
public abstract class KernelOperation : ShaperOperation, IShaperWarmUp
{
    private readonly IPropWorld? objects;
    private readonly ConditionalWeakTable<OperationContext, AreaObjectPick> picks = new();
    private readonly ConditionalWeakTable<OperationContext, AreaObjectPick> warmed = new();

    /// <summary>A kernel that leaves objects alone.</summary>
    protected KernelOperation() { }

    /// <summary>A kernel whose area-emptying requests (<see cref="EmptiesArea"/>) remove the area's objects too, by the
    /// one area rule (<see cref="AreaObjects"/>), in the same undo entry as the cells.</summary>
    protected KernelOperation(IPropWorld objects) => this.objects = objects;

    /// <summary>Building-material cells with zero paint whose occupancy is asked of Kiln.Build per run; beyond this they
    /// count as blocks (so nothing overwrites a player's unpainted block by mistake).</summary>
    public const int OccupancyLookups = 65_536;

    /// <inheritdoc/>
    public override OperationTraits Traits => OperationTraits.Edits | OperationTraits.NeedsSelection | OperationTraits.Destructive;

    /// <inheritdoc/>
    public override bool SupportsPreview => true;

    /// <inheritdoc/>
    public override ShaperTabs Tab => ShaperTabs.Shape;

    /// <summary>Cells of border the kernel reads around the selection (surface masks, smoothing, overlay).</summary>
    protected virtual int Border => 1;

    /// <summary>protect-review: true when this kernel changes only cells the selection holds (core's per-cell passes over
    /// <c>selection.Cells</c>: fill, walls, replace, smooth, the shape generators...). Only then does its footprint carry a
    /// <see cref="FootprintScope"/>, so bases, Flame Altars and full chests are checked by the selection's cells instead of its
    /// whole box. Off by default, so a new kernel keeps the box check until someone has made sure: masonry builds its own box
    /// or cylinder in the bounds, and a path follows the ground, whatever the selection's shape.</summary>
    protected virtual bool ChangesOnlySelectedCells => false;

    /// <summary>Reads the request's arguments; null with <paramref name="refusal"/> stops it before anything is read.</summary>
    protected abstract KernelCall? Prepare(OperationContext ctx, out OperationOutcome? refusal);

    /// <summary>Ordinary edits report visible changes; a repair can report its invisible fixes too.</summary>
    protected virtual long CountShown(OperationContext ctx, long changed, long visible) => visible;

    /// <summary>Whether this request empties the whole selection (<c>//set air</c>, Clear everything), so its objects go
    /// too. Only asked of a kernel built with objects.</summary>
    protected virtual bool EmptiesArea(OperationContext ctx) => false;

    /// <summary>The cells whose objects an emptying request takes: the whole selection, unless the kernel empties only part of
    /// it (an arch's opening).</summary>
    protected virtual ISelection ObjectArea(OperationContext ctx, ISelection selection) => selection;

    /// <summary>The selection this operation acts on; <see cref="OperationContext.Selection"/> by default. Aimed
    /// operations without a player selection can compute their own.</summary>
    protected virtual ISelection? EffectiveSelection(OperationContext ctx) => ctx.Selection;

    /// <summary>The box the kernel reads and may edit; the selection's bounds by default. Operations that project
    /// vertically from a selection (such as <see cref="PathOperation"/>) widen it so pipeline checks and reads cover
    /// every cell they can touch.</summary>
    protected virtual CellBox PlanBounds(OperationContext ctx, ISelection selection) => selection.Bounds;

    /// <summary>Whether this request changes far fewer cells than its area holds, and only its plan tells which (Raise, Lower and
    /// Level that follow the marked ground, and Path). Bases, zones and protected objects are then checked by the planned cells
    /// (<see cref="OperationContext.PlanCheck"/>) instead of the area's: a cellar under a garden doesn't stop the garden. Not for a
    /// kernel that takes objects: those are checked with its area.</summary>
    protected virtual bool ChecksPlan(OperationContext ctx) => false;

    /// <summary>Whether this request can leave a cell with less in it than before: ground or a block goes, or the ground sinks. What
    /// stands right on top of the area then keeps the ground under it (<see cref="OperationContext.OnTop"/>). True unless someone has
    /// made sure that it only paints or adds.</summary>
    protected virtual bool TakesGround(OperationContext ctx) => true;

    // With nobody to ask about the plan its area is checked, as any other kernel's.
    private bool ByPlan(OperationContext ctx) => objects is null && ctx.PlanCheck is not null && ChecksPlan(ctx);

    /// <summary>Cell count reported to policy checks; the selection's cell count by default.</summary>
    protected virtual long FootprintCells(OperationContext ctx, ISelection selection, CellBox bounds) =>
        bounds == selection.Bounds ? selection.CellCount : SafeCells.Count(bounds);

    private static OperationContext WithSelection(OperationContext ctx, ISelection sel) => ReferenceEquals(sel, ctx.Selection) ? ctx
        : new OperationContext(ctx.Caller, ctx.Request, ctx.State, ctx.World, ctx.Grant, sel,
            p => ctx.Progress(p.State, p.Done, p.Total, p.Text), ctx.Preview, ctx.Cancel, ctx.Services, ctx.NextTick) { Edit = ctx.Edit, Names = ctx.Names };

    /// <summary>perf-mod: an area-emptying request reads its objects (each one's settings and contents) over ticks before
    /// its footprint (<see cref="AreaObjects.PickAsync"/>), so thousands of objects never go in one tick.</summary>
    public virtual Task? WarmUp(OperationContext ctx)
    {
        if (objects is null || EffectiveSelection(ctx) is not { } sel || !EmptiesArea(ctx) || Prepare(ctx, out _) is null) return null;
        return Read(WithSelection(ctx, ObjectArea(ctx, sel)), objects);

        async Task Read(OperationContext c, IPropWorld world) => warmed.AddOrUpdate(ctx, await AreaObjects.PickAsync(c, world, AreaObjectUse.Remove));
    }

    /// <inheritdoc/>
    /// <remarks>An area-emptying request picks its objects here, once, so the pipeline checks bases and protected objects
    /// over each object's reach and the group's object limit before anything runs.</remarks>
    public override OperationFootprint Footprint(OperationContext context, out OperationOutcome? refusal)
    {
        refusal = null;
        picks.Remove(context);
        if (Prepare(context, out refusal) is null) return OperationFootprint.None;
        if (EffectiveSelection(context) is not { } s) return OperationFootprint.None;
        CellBox bounds;
        try { bounds = PlanBounds(context, s); }
        catch (OverflowException)
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(context.Language, "ops.kernel.cant", NameIn(context), ShaperLocale.In(context.Language, "ops.kernel.why.settings")));
            return OperationFootprint.None;
        }
        // protect-scope: a kernel that changes only the selection's own cells (ChangesOnlySelectedCells) is checked for
        // bases and protected objects by those cells and its border, not the whole box. Any other kernel (masonry fills the
        // box) keeps the box check.
        var footprint = (bounds == s.Bounds
            ? OperationFootprint.Of(s) with { Scope = ChangesOnlySelectedCells ? new FootprintScope(s, Border) : null }
            : new OperationFootprint(bounds, FootprintCells(context, s, bounds))) with { Takes = TakesGround(context) ? OnTop.OncePlanned : OnTop.Never };
        if (ByPlan(context)) return new OperationFootprint(null, footprint.Cells) { Searched = bounds };
        if (objects is null || !EmptiesArea(context)) return footprint;
        var scoped = WithSelection(context, ObjectArea(context, s));
        AreaObjectPick pick;
        try { pick = warmed.TryGetValue(context, out var read) ? read : AreaObjects.Pick(scoped, objects, AreaObjectUse.Remove); }
        catch (Exception e) when (e is KilnUnavailableException or BuildException or InvalidOperationException)
        {
            refusal = OperationOutcome.Refused(RefusalCode.Unavailable, ShaperLocale.In(context.Language, "ops.objects.unreadable") + AreaObjects.LeaveOutLine(context));
            return OperationFootprint.None;
        }
        if (AreaObjects.OverLimit(context, pick.Taken.Length) is { } tooMany)
        {
            refusal = tooMany;
            return OperationFootprint.None;
        }
        picks.AddOrUpdate(context, pick);
        return pick.Taken.Length == 0 ? footprint
            : footprint with
            {
                Box = ClipboardProps.Envelope(context, bounds, pick.Taken.Select(p => p.Position)),
                // The objects it takes are reached too, wherever they stand.
                Scope = footprint.Scope is { } scope
                    ? scope with { Extra = [.. scope.Extra ?? [], .. pick.Taken.Select(p => ClipboardProps.Envelope(context, CellBox.FromCorners(context.World.CellOf(p.Position), context.World.CellOf(p.Position)), [p.Position]))] }
                    : null,
            };
    }

    /// <summary>The refusal for a change that found nothing to change, with <paramref name="note"/> after its words.</summary>
    protected virtual async Task<OperationOutcome> Nothing(OperationContext ctx, string note)
    {
        await Task.CompletedTask;
        return OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.kernel.nothing_to_change", NameIn(ctx)) + note);
    }

    /// <summary>The name a player reads for this change (replies, progress, its undo entry).</summary>
    protected string NameIn(OperationContext ctx) => NameFor(ctx.Request, ctx.Language);

    /// <inheritdoc/>
    public override async Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        // s8-1218: a very big run of a kernel that allows it goes in parts (bounded memory); null: it can't after all. Not one that
        // is checked by its plan: the first part would be written before the last is known.
        if (!ByPlan(ctx) && EffectiveSelection(ctx) is { } big && Prepare(ctx, out _) is { } call && KernelStream.Wanted(ctx, call, PlanBounds(ctx, big)) &&
            PlanBounds(ctx, big) == big.Bounds && await RunInParts(ctx, call, big) is { } inParts)
            return inParts;
        var (plan, refusal) = await Plan(ctx);
        if (plan is null) return refusal!;
        using var owned = plan;
        if (ctx.Grant.MaxCells > 0 && plan.Count > ctx.Grant.MaxCells)
            return OperationOutcome.Refused(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "errors.too_many_cells", plan.Count, ctx.Grant.MaxCells));
        var pick = picks.TryGetValue(ctx, out var picked) ? picked : AreaObjectPick.None;
        picks.Remove(ctx);
        long shown = CountShown(ctx, plan.Count, plan.VisibleCount);
        var data = plan.Data().Set("cells", shown);
        string name = NameIn(ctx);
        if (plan.Count == 0 && pick.Taken.Length == 0)
            return AreaObjects.WithKept(ctx, await Nothing(ctx, pick.Note), pick.KeptItems);
        if ((ByPlan(ctx) ? await CheckPlanned(ctx, plan) : ctx.OnTop?.Refusal(plan)) is { } inTheWay) return inTheWay;
        string counts = Counts(ctx.Language, shown, plan.Added, plan.Removed, plan.Repainted);
        if (pick.Taken.Length > 0) data.Set("props", pick.Taken.Length);
        if (ctx.PreviewOnly)
        {
            string costNote = MaterialCostGate.IsActive(ctx)
                ? MaterialCostGate.PreviewNote(ctx, MaterialCostGate.Evaluate(ctx, plan.MaterialCounts(), plan.Box), data)
                : "";
            var markers = ProposedSurface.ObjectMarkers(pick.Taken.Select(p => ctx.World.CellOf(p.Position)));
            data.Set("faces", await SendPreview(ctx, plan, removedObjects: markers));
            if (pick.KeptItems > 0) data.Set(AreaObjects.KeptItemsKey, pick.KeptItems);
            return OperationOutcome.Done(ShaperLocale.In(ctx.Language, "ops.kernel.would", name, What(ctx.Language, shown, counts, pick.Taken.Length)) + pick.Note + costNote, data: data);
        }
        // Counting the materials of a big change takes milliseconds: only when they cost something, and then off the tick.
        var payment = MaterialPayment.Free;
        if (MaterialCostGate.IsActive(ctx))
        {
            var materials = await ctx.OffTick("shaper.materials", cancel => plan.MaterialCounts(cancel: cancel));
            var (charged, costRefusal) = await MaterialCostGate.ChargeAsync(ctx, materials, plan.Box);
            if (costRefusal is not null) return costRefusal;
            payment = charged!;
        }
        if (pick.Taken.Length == 0)
        {
            var tracker = MaterialWriteTracker.For(payment, plan);
            JobOutcome done;
            try { done = await Apply(ctx, plan, tracker?.Handler); }
            catch
            {
                await payment.RefundAsync();
                throw;
            }
            string refundNote = await MaterialCostGate.RefundUnusedAsync(ctx, payment, done.RollbackComplete, done.CellsChanged, tracker?.Written);
            var result = OperationOutcome.FromJob(done, ShaperLocale.In(ctx.Language, "ops.kernel.did", name, What(ctx.Language, plan.Count, counts, 0, done: true)) + pick.Note, ctx.Language);
            if (refundNote.Length > 0) result = result with { Text = result.Text + refundNote };
            return result.Ok ? result with { Data = data } : result;
        }
        return await WithObjectsPaced(ctx, plan, pick, counts, data, payment: payment);
    }

    /// <summary>The checks a kernel with <see cref="ChecksPlan"/> left out of its footprint, on the very plan that is shown or
    /// written: a cell that isn't in it is never written (<see cref="KernelPlan.Edit"/>).</summary>
    private async Task<OperationOutcome?> CheckPlanned(OperationContext ctx, KernelPlan plan)
    {
        // The whole box, not the plan's: an altar just under the ground is found by where it stands, and then counts by its body.
        var bounds = PlanBounds(ctx, EffectiveSelection(ctx)!);
        var cells = await ctx.OffTick("shaper.reach", cancel => ChangedCells.Of(plan, bounds, cancel));
        return ctx.PlanCheck!(new OperationFootprint(bounds, cells.CellCount)
        {
            Scope = new FootprintScope(cells, Border),
            Takes = TakesGround(ctx) ? plan.Lowers : OnTop.Never,
        }, Grow(plan.Box, Math.Max(1, Border)));
    }

    // What a run in parts takes from under the objects on top of its area, known before its first part is written: their own columns are
    // planned first, a small part of it each. Ground that can't be read counts as taken.
    private async Task<OperationOutcome?> CheckOnTop(OperationContext ctx, OnTop onTop, KernelCall call, ISelection selection)
    {
        var bounds = selection.Bounds;
        var columns = new List<CellBox>();
        foreach (var under in onTop.Under.OrderBy(u => u.Z).ThenBy(u => u.X))
        {
            var column = under with { Y = bounds.Y, SizeY = bounds.SizeY };
            if (columns.Count > 0 && BoxMath.Union(columns[^1], column) is var both && SafeCells.Count(both) <= KernelStream.PartCells(ctx)) columns[^1] = both;
            else columns.Add(column);
        }
        foreach (var column in columns)
        {
            var stream = new KernelStream(ctx, call, CoreOf(selection), column, Border);
            for (var part = await stream.Next(); part is not null; part = await stream.Next())
                using (part) onTop.Note(part);
            ctx.Cancel.ThrowIfCancellationRequested();
            if (stream.Stopped is null) continue;
            onTop.NoteUnknown();
            break;
        }
        return onTop.Refusal();
    }

    /// <summary>s8-1218: the run in parts (<see cref="KernelStream"/>): a preview counts every part (one at a time) and shows no
    /// cells (too many to draw); an apply writes part after part on one transaction, objects first. Null when the kernel turns
    /// out not to go in parts (nothing is written then: it is known at the first part).</summary>
    private async Task<OperationOutcome?> RunInParts(OperationContext ctx, KernelCall call, ISelection selection)
    {
        bool rough = Rough(ctx, selection);
        var stream = new KernelStream(ctx, call, CoreOf(selection), selection.Bounds, Border, onlyTheMiddle: rough);
        var first = await stream.Next();
        if (stream.NotInParts) return null;
        string name = NameIn(ctx);
        if (stream.Error is { } error)
            return OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.kernel.cant", name, Plain(error, ctx.Language)));
        if (first is null && stream.Stopped is not null)
            return OperationOutcome.Refused(RefusalCode.Unavailable, ShaperLocale.In(ctx.Language, "ops.cells.unreadable_loaded"));
        ctx.Cancel.ThrowIfCancellationRequested();
        var pick = picks.TryGetValue(ctx, out var picked) ? picked : AreaObjectPick.None;
        picks.Remove(ctx);
        using var owned = first ?? KernelPlan.Empty;
        if (ctx.OnTop is { } onTop && await CheckOnTop(ctx, onTop, call, selection) is { } inTheWay) return inTheWay;
        if (rough) return AtMost(ctx, selection.CellCount, stream.Total, pick);
        bool survival = MaterialCostGate.IsActive(ctx);
        Dictionary<byte, long>? materialCounts = survival ? new Dictionary<byte, long>() : null;
        if (materialCounts is not null) owned.AddMaterialCounts(materialCounts);
        if (ctx.PreviewOnly)
        {
            for (var part = await stream.Next(); part is not null; part = await stream.Next())
            {
                if (materialCounts is not null) part.AddMaterialCounts(materialCounts);
                part.Dispose();
            }
            ctx.Cancel.ThrowIfCancellationRequested();
            if (stream.Error is { } later)
                return OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.kernel.cant", name, Plain(later, ctx.Language)));
            if (stream.Stopped is not null)
                return OperationOutcome.Refused(RefusalCode.Unavailable, ShaperLocale.In(ctx.Language, "ops.cells.part_unreadable"));
        }
        if (stream.Count == 0 && pick.Taken.Length == 0 && (ctx.PreviewOnly || first is null))
            return AreaObjects.WithKept(ctx, await Nothing(ctx, pick.Note), pick.KeptItems);
        var data = PartsData(ctx, stream);
        if (pick.Taken.Length > 0) data.Set("props", pick.Taken.Length);
        if (ctx.PreviewOnly)
        {
            string costNote = materialCounts is not null
                ? MaterialCostGate.PreviewNote(ctx, MaterialCostGate.Evaluate(ctx, materialCounts, selection.Bounds), data)
                : "";
            data.Set("faces", 0);
            string preview = ShaperLocale.In(ctx.Language, "ops.kernel.would_in_parts", name,
                What(ctx.Language, CountShown(ctx, stream), Counts(ctx.Language, CountShown(ctx, stream), stream.Added, stream.Removed, stream.Repainted), pick.Taken.Length), stream.Total);
            if (pick.KeptItems > 0) data.Set(AreaObjects.KeptItemsKey, pick.KeptItems);
            return OperationOutcome.Done(preview + pick.Note + costNote, data: data);
        }
        var payment = MaterialPayment.Free;
        KernelPlan writeFirst = owned;
        KernelPlan? secondOwned = null;
        var writeStream = stream;
        Dictionary<byte, long>? remainingBudget = null;
        bool budgetExceeded = false;
        if (materialCounts is not null)
        {
            bool multiPart = stream.Total > 1;
            if (multiPart)
            {
                for (var part = await stream.Next(); part is not null; part = await stream.Next())
                {
                    using (part) part.AddMaterialCounts(materialCounts);
                }
                ctx.Cancel.ThrowIfCancellationRequested();
                if (stream.Error is { } later)
                    return OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.kernel.cant", name, Plain(later, ctx.Language)));
                if (stream.Stopped is not null)
                    return OperationOutcome.Refused(RefusalCode.Unavailable, ShaperLocale.In(ctx.Language, "ops.cells.part_unreadable"));
                if (stream.Count == 0 && pick.Taken.Length == 0) return await Nothing(ctx, pick.Note);
            }
            var (charged, costRefusal) = await MaterialCostGate.ChargeAsync(ctx, materialCounts, selection.Bounds);
            if (costRefusal is not null) return costRefusal;
            payment = charged!;
            if (payment.Paid) remainingBudget = new Dictionary<byte, long>(materialCounts);
            if (multiPart)
            {
                writeStream = new KernelStream(ctx, call, CoreOf(selection), selection.Bounds, Border);
                try { secondOwned = await writeStream.Next(); }
                catch
                {
                    await payment.RefundAsync();
                    throw;
                }
                if (writeStream.Error is { } writeErr)
                {
                    string refundNote = await MaterialCostGate.RefundUnusedAsync(ctx, payment, rolledBack: true, 0);
                    return OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.kernel.cant", name, Plain(writeErr, ctx.Language)) + refundNote);
                }
                if (secondOwned is null && writeStream.Stopped is not null)
                {
                    string refundNote = await MaterialCostGate.RefundUnusedAsync(ctx, payment, rolledBack: true, 0);
                    return OperationOutcome.Refused(RefusalCode.Unavailable, ShaperLocale.In(ctx.Language, "ops.cells.unreadable_loaded") + refundNote);
                }
                if (secondOwned is null && pick.Taken.Length == 0)
                {
                    string refundNote = await MaterialCostGate.RefundUnusedAsync(ctx, payment, rolledBack: true, 0);
                    var nothing = await Nothing(ctx, pick.Note);
                    return nothing with { Text = nothing.Text + refundNote };
                }
                if (secondOwned is not null && remainingBudget is not null && !TryConsumeMaterialBudget(secondOwned, remainingBudget))
                {
                    secondOwned.Dispose();
                    secondOwned = null;
                    string refundNote = await MaterialCostGate.RefundUnusedAsync(ctx, payment, rolledBack: true, 0);
                    return OperationOutcome.Refused(RefusalCode.InsufficientMaterials,
                        ShaperLocale.In(ctx.Language, "ops.kernel.cant", name, ShaperLocale.In(ctx.Language, "errors.materials.world_changed")) + refundNote);
                }
                writeFirst = secondOwned ?? KernelPlan.Empty;
            }
            else if (remainingBudget is not null && !TryConsumeMaterialBudget(writeFirst, remainingBudget))
            {
                string refundNote = await MaterialCostGate.RefundUnusedAsync(ctx, payment, rolledBack: true, 0);
                return OperationOutcome.Refused(RefusalCode.InsufficientMaterials,
                    ShaperLocale.In(ctx.Language, "ops.kernel.cant", name, ShaperLocale.In(ctx.Language, "errors.materials.world_changed")) + refundNote);
            }
        }
        using var disposeSecond = secondOwned;
        var partTracker = MaterialWriteTracker.For(payment, writeFirst);
        Task<KernelPlan?> NextPaidPart() => ReadPaidPartAsync(writeStream, remainingBudget, partTracker, () => budgetExceeded = true);
        if (pick.Taken.Length > 0) return await WithObjectsPaced(ctx, writeFirst, pick, "", data, writeStream, payment, NextPaidPart, partTracker, () => budgetExceeded);
        JobOutcome done;
        try { done = Stopped(await CellIo.WriteAsync(ctx, writeFirst, more: NextPaidPart, onWritten: partTracker?.Handler), writeStream); }
        catch
        {
            await payment.RefundAsync();
            throw;
        }
        if (budgetExceeded && done.Succeeded)
            done = done with { Succeeded = false, Partial = true, Reason = ShaperLocale.In(ctx.Language, "errors.materials.world_changed") };
        string partRefundNote = await MaterialCostGate.RefundUnusedAsync(ctx, payment, done.RollbackComplete, done.CellsChanged, partTracker?.Written);
        var result = OperationOutcome.FromJob(done, ShaperLocale.In(ctx.Language, "ops.kernel.did", name,
            What(ctx.Language, CountShown(ctx, writeStream), Counts(ctx.Language, CountShown(ctx, writeStream), writeStream.Added, writeStream.Removed, writeStream.Repainted), 0, done: true)) + pick.Note, ctx.Language);
        if (partRefundNote.Length > 0) result = result with { Text = result.Text + partRefundNote };
        return result.Ok ? result with { Data = PartsData(ctx, writeStream) } : result;
    }

    /// <summary>far-shapes: whether a preview only says how many cells can change at the most: counting them in an area this big would
    /// take minutes, or hours. Enter makes the change all the same, part by part. What has to be paid for is always counted.</summary>
    protected static bool Rough(OperationContext ctx, ISelection selection) =>
        ctx.PreviewOnly && !MaterialCostGate.IsActive(ctx) && SafeCells.Count(selection.Bounds) > KernelStream.MostPreviewed;

    private OperationOutcome AtMost(OperationContext ctx, long cells, int parts, AreaObjectPick pick)
    {
        // Without "cells" and "props": the panel would say them as what changes.
        var data = new ShaperArgs().Set("parts", parts).Set("faces", 0);
        if (pick.KeptItems > 0) data.Set(AreaObjects.KeptItemsKey, pick.KeptItems);
        return OperationOutcome.Done(ShaperLocale.In(ctx.Language, "ops.kernel.would_in_parts", NameIn(ctx),
            What(ctx.Language, cells, ShaperLocale.In(ctx.Language, "ops.kernel.counts.up_to", cells), pick.Taken.Length), parts) + pick.Note, data: data);
    }

    private static bool TryConsumeMaterialBudget(KernelPlan part, Dictionary<byte, long> remaining)
    {
        var counts = part.MaterialCounts();
        foreach (var (mat, need) in counts)
            if (need > remaining.GetValueOrDefault(mat)) return false;
        foreach (var (mat, need) in counts)
            remaining[mat] = remaining.GetValueOrDefault(mat) - need;
        return true;
    }

    private static async Task<KernelPlan?> ReadPaidPartAsync(KernelStream stream, Dictionary<byte, long>? remainingBudget,
        MaterialWriteTracker? tracker, Action onBudgetExceeded)
    {
        var next = await stream.Next();
        if (next is null) return null;
        if (remainingBudget is not null && !TryConsumeMaterialBudget(next, remainingBudget))
        {
            next.Dispose();
            onBudgetExceeded();
            return null;
        }
        if (tracker is not null) tracker.CurrentPlan = next;
        return next;
    }

    /// <summary>s8-1218: a run in parts that stopped before its last part (one couldn't be read) is partial: what was written
    /// stays as one undo step, and the reply says it stopped partway.</summary>
    private static JobOutcome Stopped(JobOutcome done, KernelStream stream) =>
        stream.Stopped is { } why && done.Succeeded ? done with { Succeeded = false, Reason = why, Partial = true } : done;

    private long CountShown(OperationContext ctx, KernelStream stream) =>
        CountShown(ctx, stream.Count, stream.Added + stream.Removed + stream.Repainted);

    private ShaperArgs PartsData(OperationContext ctx, KernelStream stream) => new ShaperArgs().Set("cells", CountShown(ctx, stream)).Set("added", stream.Added)
        .Set("removed", stream.Removed).Set("repainted", stream.Repainted).Set("parts", stream.Total);

    /// <summary>perf-mod: cells and objects on one transaction (one undo entry, named for what it did), paced. Before the
    /// first write, each object is checked again (still as picked, no special settings, no items unless confirmed) and the
    /// area must let the player remove it (unless an admin includes protected objects), a few hundred a tick; then the
    /// removals, at most <see cref="ShaperServerSettings.EditObjectsPerTick"/> a tick (a container that got items meanwhile
    /// stays), then the cells in chunks. A removal that fails puts everything back.</summary>
    private async Task<OperationOutcome> WithObjectsPaced(OperationContext ctx, KernelPlan plan, AreaObjectPick pick, string counts, ShaperArgs data,
        KernelStream? stream = null, MaterialPayment? payment = null, Func<Task<KernelPlan?>>? nextPart = null,
        MaterialWriteTracker? tracker = null, Func<bool>? budgetExceeded = null)
    {
        payment ??= MaterialPayment.Free;
        var world = objects!;
        bool confirmed = AreaObjects.Confirmed(ctx);
        var still = new List<PlacedProp>(pick.Taken.Length);
        var attached = new List<EntityId?>(pick.Taken.Length);
        (int[] Order, bool[] WithPrevious)? settled;
        var pace = new CellIo.Pacer(ctx, 4 * CellIo.ObjectsPerTick(ctx), throwOnCancel: false);
        try
        {
            foreach (var p in pick.Taken)
            {
                await pace.Step();
                if (ctx.Cancel.IsCancellationRequested) break;
                if (world.Get(p.Entity) != p || world.IdentityState(p.Entity) != PropIdentityState.None || !(confirmed || world.ItemsInside(p.Entity) is 0))
                    continue;
                if (!ctx.Edit.IncludeProtected && world.MayChange(ctx.Caller.Player, p.Position, true) is { Ok: false } denied)
                {
                    string deniedRefund = await MaterialCostGate.RefundIfUnchangedAsync(ctx, payment, false, 0, rolledBack: true);
                    return OperationOutcome.Refused(RefusalCode.WorldRefused, denied.TextFor(ctx) + deniedRefund);
                }
                still.Add(p);
                attached.Add(world.AttachedTo(p.Entity));
            }
            settled = ctx.Cancel.IsCancellationRequested ? null : await RemovalOrder.WhenSettledAsync(ctx, world, still, [.. attached]);
        }
        catch
        {
            await payment.RefundAsync();
            throw;
        }
        if (settled is not { } removals)
        {
            string canceledRefund = await MaterialCostGate.RefundIfUnchangedAsync(ctx, payment, false, 0, rolledBack: true);
            return OperationOutcome.Refused(RefusalCode.Failed, ShaperLocale.In(ctx.Language, "errors.canceled_nothing_changed") + canceledRefund);
        }
        string name = NameIn(ctx);
        if (still.Count == 0 && plan.Count == 0 && stream is null)
        {
            string emptyRefund = await MaterialCostGate.RefundIfUnchangedAsync(ctx, payment, false, 0, rolledBack: true);
            return OperationOutcome.Refused(RefusalCode.BadArguments,
                ShaperLocale.In(ctx.Language, "ops.kernel.nothing_to_change", name) + pick.Note + Stayed(ctx.Language, pick.Taken.Length - still.Count) + emptyRefund);
        }
        int holds = 0, unreadable = 0;
        var edit = new EditObjects(removals.Order.Select(i => still[i]).Select(p => (Func<BuildOptions, ObjectCall>)(options =>
        {
            if (world.Get(p.Entity) != p || !(confirmed || world.ItemsInside(p.Entity) is 0)) return ObjectCall.Skip;
            // s8-1218: without confirm, Kiln 32.18 checks for items right at the removal and keeps a filled object.
            switch (world.TryRemove(p.Entity, options, keepFilled: !confirmed))
            {
                case PropRemoval.Removed: return ObjectCall.Ok;
                case PropRemoval.HoldsItems: holds++; return ObjectCall.Skip;
                case PropRemoval.ItemsUnreadable: unreadable++; return ObjectCall.Skip;
                default: return ObjectCall.Fail(ShaperLocale.In(ctx.Language, "ops.objects.remove_failed"));
            }
        })).ToArray()) { WithPrevious = removals.WithPrevious };
        tracker ??= MaterialWriteTracker.For(payment, plan);
        JobOutcome result;
        try { result = await CellIo.WriteAsync(ctx, plan, name, edit, nextPart ?? (stream is null ? null : stream.Next), onWritten: tracker?.Handler); }
        catch
        {
            await payment.RefundAsync();
            throw;
        }
        if (edit.Failure is { } failure)
        {
            string failRefund = await MaterialCostGate.RefundUnusedAsync(ctx, payment, edit.PutBack, result.CellsChanged, tracker?.Written);
            return OperationOutcome.Refused(RefusalCode.WorldRefused, failure + " " + PutBackWords(ctx, edit.PutBack) + failRefund);
        }
        long cells = CountShown(ctx, plan.Count, plan.VisibleCount);
        if (stream is not null)
        {
            result = Stopped(result, stream);
            counts = Counts(ctx.Language, CountShown(ctx, stream), stream.Added, stream.Removed, stream.Repainted);
            cells = CountShown(ctx, stream);
            data = PartsData(ctx, stream); // every part's counts, not the first part's
        }
        if (budgetExceeded?.Invoke() == true && result.Succeeded)
            result = result with { Succeeded = false, Partial = true, Reason = ShaperLocale.In(ctx.Language, "errors.materials.world_changed") };
        string refundNote = await MaterialCostGate.RefundUnusedAsync(ctx, payment, result.RollbackComplete, result.CellsChanged, tracker?.Written);
        int removed = edit.Done;
        string note = pick.Note + Stayed(ctx.Language, pick.Taken.Length - still.Count + edit.Skipped - holds - unreadable) + AreaObjects.ItemsNote(ctx, holds, unreadable);
        OperationOutcome outcome;
        if (result.Partial)
            outcome = result.CellsChanged + removed == 0
                ? OperationOutcome.Refused(RefusalCode.Failed, result.Canceled ? ShaperLocale.In(ctx.Language, "errors.canceled_nothing_changed") : $"{result.Reason}")
                : OperationOutcome.Done(StoppedPartway(ctx.Language, result, AreaObjects.Objects(ctx.Language, removed)), result.CellsChanged, result.JournalId);
        else outcome = OperationOutcome.FromJob(result, ShaperLocale.In(ctx.Language, "ops.kernel.did", name, What(ctx.Language, cells, counts, removed, done: true)) + note, ctx.Language);
        if (refundNote.Length > 0) outcome = outcome with { Text = outcome.Text + refundNote };
        if (!outcome.Ok) return outcome;
        if (result.JournalId != 0 && !result.NotUndoable)
            ctx.Services?.HistoryLabels.Rename(result.JournalId, HistoryLabel(ctx.Language, name, result.CellsChanged, removed));
        return outcome with { Data = data.Set("props", removed) };
    }

    /// <summary>What follows a failure that ended an edit: everything is back, or some of it still stands (with Undo as the way
    /// back only where Undo works: not with undo turned off, nor while materials are paid for).</summary>
    public static string PutBackWords(OperationContext ctx, bool putBack) =>
        putBack ? ShaperLocale.In(ctx.Language, "ops.kernel.put_back")
        : UndoWorks(ctx) ? ShaperLocale.In(ctx.Language, "ops.kernel.changes_remain") : ShaperLocale.In(ctx.Language, "ops.kernel.changes_remain_no_undo");

    /// <summary>Whether this player can undo here: the server keeps undo steps, and materials aren't being paid for (undo is
    /// refused then).</summary>
    public static bool UndoWorks(OperationContext ctx) => ctx.Grant.HistoryEntries > 0 && !MaterialCostGate.IsActive(ctx);

    /// <summary>"Stopped partway (why): 1,234 cells changed and 3 objects removed. Undo takes them back." for a partial
    /// edit with objects; <paramref name="objects"/> is <see cref="AreaObjects.Objects"/> in the same language.</summary>
    public static string StoppedPartway(string? language, JobOutcome result, string objects) =>
        result.Canceled || string.IsNullOrWhiteSpace(result.Reason)
            ? result.NotUndoable ? ShaperLocale.In(language, "ops.kernel.stopped_partway_no_undo", result.CellsChanged, objects)
                : ShaperLocale.In(language, "ops.kernel.stopped_partway", result.CellsChanged, objects)
            : result.NotUndoable ? ShaperLocale.In(language, "ops.kernel.stopped_partway_because_no_undo", result.Reason.TrimEnd('.'), result.CellsChanged, objects)
                : ShaperLocale.In(language, "ops.kernel.stopped_partway_because", result.Reason.TrimEnd('.'), result.CellsChanged, objects);

    private static string Stayed(string? language, int n) => n <= 0 ? ""
        : " " + (n == 1 ? ShaperLocale.In(language, "ops.objects.stayed_one", AreaObjects.Objects(language, n))
            : ShaperLocale.In(language, "ops.objects.stayed_other", AreaObjects.Objects(language, n)));

    /// <summary>An undo entry's name for cells and objects, in <paramref name="language"/> (the player's): "Fill: 51,200
    /// cells, 37 objects".</summary>
    public static string HistoryLabel(string? language, string name, long cells, int objectsRemoved) =>
        cells == 1 ? ShaperLocale.In(language, "ops.kernel.label_one", name, cells, AreaObjects.Objects(language, objectsRemoved))
        : cells > 0 ? ShaperLocale.In(language, "ops.kernel.label_other", name, cells, AreaObjects.Objects(language, objectsRemoved))
        : ShaperLocale.In(language, "ops.kernel.label_objects", name, AreaObjects.Objects(language, objectsRemoved));

    // What a change does or did: "change 12 cells", "remove 3 objects", "changed 12 cells and removed 3 objects".
    private static string What(string? language, long cells, string counts, int objectsRemoved, bool done = false)
    {
        if (objectsRemoved == 0)
            return done ? ShaperLocale.In(language, "ops.kernel.what.changed", counts) : ShaperLocale.In(language, "ops.kernel.what.change", counts);
        string objects = AreaObjects.Objects(language, objectsRemoved);
        if (cells == 0)
            return done ? ShaperLocale.In(language, "ops.kernel.what.removed", objects) : ShaperLocale.In(language, "ops.kernel.what.remove", objects);
        return done ? ShaperLocale.In(language, "ops.kernel.what.changed_and_removed", counts, objects)
            : ShaperLocale.In(language, "ops.kernel.what.change_and_remove", counts, objects);
    }

    /// <summary>Reads and runs the kernel: the plan both the preview and the apply use. The read and the per-cell
    /// occupancy asks (when the world needs them) are on the tick; the volume, the kernel and the plan are built off it
    /// (perf-mod, Kiln's task pool). The caller owns the plan (dispose it when done).</summary>
    public async Task<(KernelPlan? Plan, OperationOutcome? Refusal)> Plan(OperationContext ctx)
    {
        var call = Prepare(ctx, out var refusal);
        if (call is null) return (null, refusal ?? OperationOutcome.Refused(RefusalCode.BadArguments, OperationText.Usage(this, ctx.Language)));
        if (EffectiveSelection(ctx) is not { } selection) return (null, OperationOutcome.Refused(RefusalCode.NoSelection, ShaperLocale.In(ctx.Language, "ops.kernel.select_first")));
        CellBox bounds, readBox;
        try
        {
            bounds = PlanBounds(ctx, selection);
            readBox = Grow(bounds, Border);
        }
        catch (OverflowException)
        {
            return (null, OperationOutcome.Refused(RefusalCode.BadArguments,
                ShaperLocale.In(ctx.Language, "ops.kernel.cant", NameIn(ctx), ShaperLocale.In(ctx.Language, "ops.kernel.why.settings"))));
        }
        // s8-1218: no size limit of Shaper's own (a server owner's group limit is checked before this); one array holds up to
        // Array.MaxLength, and the area has to fit in memory.
        if (SafeCells.Count(readBox) is var cells && (cells > Array.MaxLength || !BlueprintMemory.HasRoom(cells * CellIo.ReadBytes)))
            return (null, OperationOutcome.Refused(RefusalCode.TooLarge, TooBigInOnePiece(NameIn(ctx), ctx.Language))
                with { ForMemory = cells <= Array.MaxLength && BlueprintMemory.CouldFit(cells * CellIo.ReadBytes) });
        Voxel[] voxels;
        try { voxels = await CellIo.ReadAsync(ctx, readBox); }
        catch (Exception e) when (e is KilnUnavailableException or NotSupportedException or TimeoutException or BuildException or ArgumentException)
        {
            return (null, OperationOutcome.Refused(RefusalCode.Unavailable, ShaperLocale.In(ctx.Language, "ops.cells.unreadable_loaded")));
        }
        if (voxels.Length != readBox.Count)
            return (null, OperationOutcome.Refused(RefusalCode.Unavailable, ShaperLocale.In(ctx.Language, "ops.cells.unreadable")));
        ctx.Cancel.ThrowIfCancellationRequested();
        // Block occupancy (Kiln.Build's BlockAt) is a tick-thread read, and only a world that needs it is asked.
        SCellVolume? asked = null;
        if (Asks(ctx.World) is { } asks)
        {
            await ctx.NextTick();
            ctx.Cancel.ThrowIfCancellationRequested();
            asked = Volume(readBox, voxels, asks);
        }
        var core = CoreOf(selection);
        try
        {
            // As a whole: its slabs share what they work on.
            return (await BlueprintMemory.TwiceAsync(() => KernelSlabs.Plan(ctx, call, core, bounds, readBox,
                stop => asked ?? Volume(readBox, voxels, cancel: stop)), ctx.Cancel), null);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or OverflowException)
        {
            return (null, OperationOutcome.Refused(RefusalCode.BadArguments,
                ShaperLocale.In(ctx.Language, "ops.kernel.cant", NameIn(ctx), Plain(e, ctx.Language))));
        }
    }

    /// <summary>Sends a plan's preview: faces counted, thinned to the server's face budget and paged off the tick, the
    /// pages sent on it. Returns the faces sent.</summary>
    public static async Task<int> SendPreview(OperationContext ctx, KernelPlan plan, bool touched = false,
        IReadOnlyList<BuildSurfaceFace>? removedObjects = null)
    {
        int budget = Math.Clamp(ctx.Services?.Settings.PreviewFaces ?? 50_000, 100, 50_000);
        double cellSize = ctx.World.CellSize;
        var origin = ctx.World.Origin;
        uint id = ctx.Request.Id;
        var batch = await ctx.OffTick("shaper.preview", cancel =>
            ProposedSurface.Build(ProposedSurface.Thinned(plan, budget, cancel, removedObjects), id, cellSize, origin, touched));
        return ProposedSurface.Send(ctx, batch);
    }

    /// <summary>Writes a plan as one undo entry in the player's history: a cell someone changed since the read is left
    /// alone (compare and write).</summary>
    public static Task<JobOutcome> Apply(OperationContext ctx, KernelPlan plan) => CellIo.WriteAsync(ctx, plan);

    internal static Task<JobOutcome> Apply(OperationContext ctx, KernelPlan plan, Action<CellIo.ChunkWrite>? onWritten) =>
        CellIo.WriteAsync(ctx, plan, onWritten: onWritten);

    /// <summary>"1,234 cells (1,000 added, 234 repainted)", in <paramref name="language"/> (the player's).</summary>
    public static string Counts(string? language, long cells, long added, long removed, long repainted)
    {
        var parts = new List<string>();
        if (added > 0) parts.Add(ShaperLocale.In(language, "ops.kernel.counts.added", added));
        if (removed > 0) parts.Add(ShaperLocale.In(language, "ops.kernel.counts.removed", removed));
        if (repainted > 0) parts.Add(ShaperLocale.In(language, "ops.kernel.counts.repainted", repainted));
        string total = cells == 1 ? ShaperLocale.In(language, "ops.kernel.counts.cells_one", cells) : ShaperLocale.In(language, "ops.kernel.counts.cells_other", cells);
        return parts.Count > 1 ? ShaperLocale.In(language, "ops.kernel.counts.with_parts", total, string.Join(", ", parts)) : total;
    }

    /// <summary>The cells read as core's volume. A building material with paint is a block; with zero paint it is asked
    /// of <paramref name="occupied"/> (Kiln.Build's <c>BlockAt</c>), up to <see cref="OccupancyLookups"/>; unknown counts
    /// as a block.</summary>
    public static SCellVolume Volume(CellBox box, Voxel[] cells, Func<CellPos, bool?>? occupied = null, CancellationToken cancel = default)
    {
        var mapped = new CoreCell[cells.Length];
        int lookups = 0;
        for (int i = 0; i < cells.Length; i++)
        {
            if (i % Core.LongWork.Cells == 0) Core.LongWork.Step(cancel);
            var v = cells[i];
            bool block = false;
            if (v.IsBuilding)
            {
                if (v.Fill != 0) block = true;
                else
                {
                    var p = new CellPos(box.X + i % box.SizeX, box.Y + i / box.SizeX % box.SizeY, box.Z + i / (box.SizeX * box.SizeY));
                    block = (lookups++ < OccupancyLookups ? occupied?.Invoke(p) : null) ?? true;
                }
            }
            mapped[i] = v.ToCore(block);
        }
        return SCellVolume.Over(box.ToCore(), mapped);
    }

    /// <summary>The per-cell occupancy ask for <see cref="Volume"/>: null when the world's voxels already tell blocks
    /// (<see cref="IShaperWorld.OccupancyFromVoxel"/>, Kiln.Build), else its <see cref="IShaperWorld.BlockOccupied"/>.</summary>
    public static Func<CellPos, bool?>? Asks(IShaperWorld world) => world.OccupancyFromVoxel ? null : world.BlockOccupied;

    /// <summary>Core's selection for a Shaper selection.</summary>
    public static CoreSel CoreOf(ISelection s) => s is CoreSelection c ? c.Core : CoreSel.Cuboid(s.Bounds.ToCore());

    // Core's exception messages (developer English) are matched, never shown: the player reads these words instead.
    private static string Plain(Exception e, string? language) => e switch
    {
        ArgumentException a when a.Message.Contains("terrain pattern", StringComparison.Ordinal) => ShaperLocale.In(language, "ops.kernel.why.ground_material"),
        ArgumentException a when a.Message.Contains("material class", StringComparison.Ordinal) => ShaperLocale.In(language, "ops.kernel.why.same_kind"),
        InvalidOperationException i when i.Message.Contains("protected", StringComparison.Ordinal) => ShaperLocale.In(language, "ops.kernel.why.protected"),
        _ => ShaperLocale.In(language, "ops.kernel.why.settings"),
    };

    /// <summary>s8-1218: the words for a change bigger than this world, or one array, can take in one piece, in
    /// <paramref name="language"/> (the player's).</summary>
    public static string TooBigInOnePiece(string name, string? language) => ShaperLocale.In(language, "ops.kernel.too_big_in_one_piece", name);

    private static CellBox Grow(CellBox b, int n) =>
        n <= 0 ? b : new CellBox(checked(b.X - n), checked(b.Y - n), checked(b.Z - n), checked(b.SizeX + 2 * n), checked(b.SizeY + 2 * n),
            checked(b.SizeZ + 2 * n));
}

/// <summary>One prepared kernel run.</summary>
/// <param name="Run">Runs the kernel on the volume and the selection.</param>
public sealed record KernelCall(Func<SCellVolume, CoreSel, List<SCellChange>> Run)
{
    /// <summary>perf-mod: the kernel is one per-cell pass of core's (a fill, a brush stroke, smooth, ...), with nothing added
    /// around it, so a big one may run as z slabs on two Kiln tasks (<see cref="KernelSlabs"/>; core's
    /// <see cref="KilnShaper.Core.Ops.ComputeSlab"/>). A slab that sees another number of passes is run whole instead.</summary>
    public bool Slices { get; init; }

    /// <summary>s8-1218: besides <see cref="Slices"/>, each cell's result depends only on the cell itself (and the cells
    /// above and below it, which stay in the same part: parts are columns of whole height) and the selection, never on the
    /// whole area read (no "most common ground"), so a very big run may go in parts, each read, planned and written on its own
    /// (<see cref="KernelStream"/>): set, walls, replace, hollow, excavate, repaint and the shape generators. review: a mask
    /// that looks at the neighbours around a cell (<c>surface</c>) keeps the run whole.</summary>
    public bool Streams { get; init; }
}
