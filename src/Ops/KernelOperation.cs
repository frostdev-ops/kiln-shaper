using System.Globalization;
using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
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
/// <item>an apply writes the same plan as one sliced Kiln.Build job: one undo entry in the player's history, with progress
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

    /// <summary>The most cells one kernel run reads (Kiln.Build's largest read box).</summary>
    public const long ReadLimit = 1L << 22;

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

    /// <summary>Reads the request's arguments; null with <paramref name="refusal"/> stops it before anything is read.</summary>
    protected abstract KernelCall? Prepare(OperationContext ctx, out OperationOutcome? refusal);

    /// <summary>Whether this request empties the whole selection (<c>//set air</c>, Clear everything), so its objects go
    /// too. Only asked of a kernel built with objects.</summary>
    protected virtual bool EmptiesArea(OperationContext ctx) => false;

    /// <summary>perf-mod: an area-emptying request reads its objects (each one's settings and contents) over ticks before
    /// its footprint (<see cref="AreaObjects.PickAsync"/>), so thousands of objects never go in one tick.</summary>
    public virtual Task? WarmUp(OperationContext ctx)
    {
        if (objects is null || ctx.Selection is null || !EmptiesArea(ctx) || Prepare(ctx, out _) is null) return null;
        return Read(ctx, objects);

        async Task Read(OperationContext c, IPropWorld world) => warmed.AddOrUpdate(c, await AreaObjects.PickAsync(c, world, AreaObjectUse.Remove));
    }

    /// <inheritdoc/>
    /// <remarks>An area-emptying request picks its objects here, once, so the pipeline checks bases and protected objects
    /// over each object's reach and the group's object limit before anything runs.</remarks>
    public override OperationFootprint Footprint(OperationContext context, out OperationOutcome? refusal)
    {
        refusal = null;
        picks.Remove(context);
        if (context.Selection is not { } s) return OperationFootprint.None;
        if (Prepare(context, out refusal) is null) return OperationFootprint.None;
        var footprint = OperationFootprint.Of(s);
        if (objects is null || !EmptiesArea(context)) return footprint;
        AreaObjectPick pick;
        try { pick = warmed.TryGetValue(context, out var read) ? read : AreaObjects.Pick(context, objects, AreaObjectUse.Remove); }
        catch (Exception e) when (e is KilnUnavailableException or BuildException or InvalidOperationException)
        {
            refusal = OperationOutcome.Refused(RefusalCode.Unavailable,
                "The objects here couldn't be read. Try again shortly, or add props=no to change only the ground and blocks.");
            return OperationFootprint.None;
        }
        if (AreaObjects.OverLimit(context, pick.Taken.Length) is { } tooMany)
        {
            refusal = tooMany;
            return OperationFootprint.None;
        }
        // A technical cap, only for a world without transactions (Kiln.Build before 32.16, the fakes). There the removals
        // must share the cell job's undo step, which means one server tick: StartJob refuses a caller's transaction
        // (Kiln.Build/Jobs.cs:266 at 7e64d38d), so the removals can only join the job's own one through job.Options, and
        // the job commits that transaction as soon as its cells are written, so they can't wait for later ticks. On a
        // world with transactions (DirectCells) perf-mod writes the cells in paced chunks on one transaction and the
        // removals go on it too, at most EditObjectsPerTick a tick (WithObjectsPaced), so there is no cap.
        if (!context.World.DirectCells && pick.Taken.Length > ClipboardStore.MaxProps)
        {
            refusal = OperationOutcome.Refused(RefusalCode.TooLarge, string.Create(CultureInfo.InvariantCulture,
                $"That's {pick.Taken.Length:N0} objects; one change takes up to {ClipboardStore.MaxProps:N0}. Select less, or add props=no."));
            return OperationFootprint.None;
        }
        picks.AddOrUpdate(context, pick);
        return pick.Taken.Length == 0 ? footprint
            : footprint with { Box = ClipboardProps.Envelope(context, s.Bounds, pick.Taken.Select(p => p.Position)) };
    }

    /// <inheritdoc/>
    public override async Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        var (plan, refusal) = await Plan(ctx);
        if (plan is null) return refusal!;
        using var owned = plan;
        var pick = picks.TryGetValue(ctx, out var picked) ? picked : AreaObjectPick.None;
        picks.Remove(ctx);
        var data = plan.Data();
        if (plan.Count == 0 && pick.Taken.Length == 0)
            return OperationOutcome.Refused(RefusalCode.BadArguments, $"{DisplayName} would change nothing here." + pick.Note);
        string counts = Counts(plan.Count, plan.Added, plan.Removed, plan.Repainted);
        if (pick.Taken.Length > 0) data.Set("props", pick.Taken.Length);
        if (ctx.PreviewOnly)
        {
            var markers = ProposedSurface.ObjectMarkers(pick.Taken.Select(p => ctx.World.CellOf(p.Position)));
            data.Set("faces", await SendPreview(ctx, plan, removedObjects: markers));
            return OperationOutcome.Done($"{DisplayName} would {What(plan.Count, counts, pick.Taken.Length)}." + pick.Note, data: data);
        }
        if (pick.Taken.Length == 0)
        {
            var done = await Apply(ctx, plan);
            var result = OperationOutcome.FromJob(done, $"{DisplayName}: changed {counts}." + pick.Note);
            return result.Ok ? result with { Data = data } : result;
        }
        return await WithObjects(ctx, plan, pick, counts, data);
    }

    /// <summary>Cells and objects as one Kiln.Build job: one undo entry, named for what it did.</summary>
    private async Task<OperationOutcome> WithObjects(OperationContext ctx, KernelPlan plan, AreaObjectPick pick, string counts, ShaperArgs data)
    {
        if (ctx.World.DirectCells) return await WithObjectsPaced(ctx, plan, pick, counts, data);
        var world = objects!;
        // The world may have moved on since the footprint: an object that is gone or changed, or a container that got items
        // (removing it would destroy them), stays out of it.
        bool confirmed = AreaObjects.Confirmed(ctx);
        var still = pick.Taken.Where(p => world.Get(p.Entity) == p && world.IdentityState(p.Entity) == PropIdentityState.None &&
            (confirmed || world.ItemsInside(p.Entity) is 0)).ToArray();
        foreach (var p in still)
            if (world.MayChange(ctx.Caller.Player, p.Position, true) is { Ok: false } denied)
                return OperationOutcome.Refused(RefusalCode.WorldRefused, denied.Text);
        string note = pick.Note + (still.Length < pick.Taken.Length
            ? $" {AreaObjects.Objects(pick.Taken.Length - still.Length)} changed in the meantime and stayed where {(pick.Taken.Length - still.Length == 1 ? "it is" : "they are")}." : "");
        if (still.Length == 0 && plan.Count == 0)
            return OperationOutcome.Refused(RefusalCode.BadArguments, $"{DisplayName} would change nothing here." + note);
        // With no cells to change, the job covers the objects' cells (it writes none of them) so they share its entry.
        var box = plan.Count > 0 ? plan.Box : CellsOf(still.Select(p => ctx.World.CellOf(p.Position)));
        // Start once, then join the removals through that job's own transaction before yielding to the tick.
        var job = ctx.World.StartJob(box, plan.Edit, ctx.Edit);
        using var cancel = ctx.Cancel.Register(job.Cancel);
        int removed = 0;
        string? failure = null;
        try
        {
            var options = job.Options;
            foreach (var p in still)
            {
                ctx.Cancel.ThrowIfCancellationRequested();
                if (!world.Remove(p.Entity, options)) { failure = "An object couldn't be removed."; break; }
                removed++;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { failure = e is OperationCanceledException ? "Canceled." : "The objects couldn't be removed."; }
        if (failure is not null) job.Cancel();
        int tick = 0;
        while (!job.Completed.IsCompleted)
        {
            if (tick++ % OperationContext.ProgressEveryTicks == 0)
                ctx.Progress(job.RollingBack ? ShaperJobState.RollingBack : ShaperJobState.Running, job.Processed, job.Total, DisplayName);
            await ctx.NextTick();
        }
        var result = await job.Completed;
        ctx.Progress(ShaperJobState.Done, job.Processed, job.Total, DisplayName);
        var outcome = OperationOutcome.FromJob(result, $"{DisplayName}: {What(plan.Count, counts, removed, done: true)}." + note);
        if (failure is not null)
            return outcome with
            {
                Ok = false, Code = RefusalCode.WorldRefused,
                Text = failure == "Canceled." && result.RollbackComplete ? "Canceled. Nothing was changed."
                    : failure + (result.RollbackComplete ? " Everything was put back." : " Some changes remain; use Undo to put them back."),
            };
        if (!outcome.Ok) return outcome;
        // Kiln named the entry when the job began; name it for what it did.
        if (result.Succeeded && !result.NotUndoable)
            ctx.Services?.HistoryLabels.Rename(result.JournalId, HistoryLabel(DisplayName, result.CellsChanged, removed));
        return outcome with { Data = data.Set("props", removed) };
    }

    /// <summary>perf-mod: cells and objects on one transaction (one undo entry, named for what it did), paced. Before the
    /// first write, each object is checked again (still as picked, no special settings, no items unless confirmed) and the
    /// area must let the player remove it, a few hundred a tick; then the removals, at most
    /// <see cref="ShaperServerSettings.EditObjectsPerTick"/> a tick (a container that got items meanwhile stays), then the
    /// cells in chunks. A removal that fails puts everything back.</summary>
    private async Task<OperationOutcome> WithObjectsPaced(OperationContext ctx, KernelPlan plan, AreaObjectPick pick, string counts, ShaperArgs data)
    {
        var world = objects!;
        bool confirmed = AreaObjects.Confirmed(ctx);
        var still = new List<PlacedProp>(pick.Taken.Length);
        var pace = new CellIo.Pacer(ctx, 4 * CellIo.ObjectsPerTick(ctx));
        foreach (var p in pick.Taken)
        {
            await pace.Step();
            if (world.Get(p.Entity) != p || world.IdentityState(p.Entity) != PropIdentityState.None || !(confirmed || world.ItemsInside(p.Entity) is 0))
                continue;
            if (world.MayChange(ctx.Caller.Player, p.Position, true) is { Ok: false } denied)
                return OperationOutcome.Refused(RefusalCode.WorldRefused, denied.Text);
            still.Add(p);
        }
        if (still.Count == 0 && plan.Count == 0)
            return OperationOutcome.Refused(RefusalCode.BadArguments, $"{DisplayName} would change nothing here." + pick.Note + Stayed(pick.Taken.Length - still.Count));
        var edit = new EditObjects(still.Select(p => (Func<BuildOptions, ObjectCall>)(options =>
            world.Get(p.Entity) != p || !(confirmed || world.ItemsInside(p.Entity) is 0) ? ObjectCall.Skip
            : world.Remove(p.Entity, options) ? ObjectCall.Ok : ObjectCall.Fail("An object couldn't be removed."))).ToArray());
        var result = await CellIo.WriteAsync(ctx, plan, DisplayName, edit);
        if (edit.Failure is { } failure)
            return OperationOutcome.Refused(RefusalCode.WorldRefused,
                failure + (edit.PutBack ? " Everything was put back." : " Some changes remain; use Undo to put them back."));
        int removed = edit.Done;
        string note = pick.Note + Stayed(pick.Taken.Length - still.Count + edit.Skipped);
        OperationOutcome outcome;
        if (result.Partial)
            outcome = result.CellsChanged + removed == 0
                ? OperationOutcome.Refused(RefusalCode.Failed, result.Canceled ? "Canceled. Nothing was changed." : $"{result.Reason}")
                : OperationOutcome.Done(string.Create(CultureInfo.InvariantCulture,
                    $"Stopped partway{(result.Canceled || string.IsNullOrWhiteSpace(result.Reason) ? "" : " (" + result.Reason.TrimEnd('.') + ")")}: {result.CellsChanged:N0} cells changed and {AreaObjects.Objects(removed)} removed. Undo takes them back."),
                    result.CellsChanged, result.JournalId);
        else outcome = OperationOutcome.FromJob(result, $"{DisplayName}: {What(plan.Count, counts, removed, done: true)}." + note);
        if (!outcome.Ok) return outcome;
        if (result.JournalId != 0 && !result.NotUndoable)
            ctx.Services?.HistoryLabels.Rename(result.JournalId, HistoryLabel(DisplayName, result.CellsChanged, removed));
        return outcome with { Data = data.Set("props", removed) };
    }

    private static string Stayed(int n) => n <= 0 ? ""
        : $" {AreaObjects.Objects(n)} changed in the meantime and stayed where {(n == 1 ? "it is" : "they are")}.";

    private static CellBox CellsOf(IEnumerable<CellPos> cells)
    {
        int minX = int.MaxValue, minY = int.MaxValue, minZ = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue, maxZ = int.MinValue;
        foreach (var p in cells)
        {
            minX = Math.Min(minX, p.X); minY = Math.Min(minY, p.Y); minZ = Math.Min(minZ, p.Z);
            maxX = Math.Max(maxX, p.X); maxY = Math.Max(maxY, p.Y); maxZ = Math.Max(maxZ, p.Z);
        }
        return new CellBox(minX, minY, minZ, maxX - minX + 1, maxY - minY + 1, maxZ - minZ + 1);
    }

    /// <summary>An undo entry's name for cells and objects: "Fill: 51,200 cells, 37 objects".</summary>
    public static string HistoryLabel(string name, long cells, int objectsRemoved) =>
        cells > 0 ? string.Create(CultureInfo.InvariantCulture, $"{name}: {cells:N0} cell{(cells == 1 ? "" : "s")}, {AreaObjects.Objects(objectsRemoved)}")
            : $"{name}: {AreaObjects.Objects(objectsRemoved)}";

    private static string What(int cells, string counts, int objectsRemoved, bool done = false)
    {
        if (objectsRemoved == 0) return (done ? "changed " : "change ") + counts;
        string remove = (done ? "removed " : "remove ") + AreaObjects.Objects(objectsRemoved);
        return cells == 0 ? remove : (done ? "changed " : "change ") + counts + " and " + remove;
    }

    /// <summary>Reads and runs the kernel: the plan both the preview and the apply use. The read and the per-cell
    /// occupancy asks (when the world needs them) are on the tick; the volume, the kernel and the plan are built off it
    /// (perf-mod, Kiln's task pool). The caller owns the plan (dispose it when done).</summary>
    public async Task<(KernelPlan? Plan, OperationOutcome? Refusal)> Plan(OperationContext ctx)
    {
        if (ctx.Selection is not { } selection) return (null, OperationOutcome.Refused(RefusalCode.NoSelection, "Select an area first."));
        var call = Prepare(ctx, out var refusal);
        if (call is null) return (null, refusal ?? OperationOutcome.Refused(RefusalCode.BadArguments, Usage));
        var bounds = selection.Bounds;
        var readBox = Grow(bounds, Border);
        // The limit is the selection's, as the answer says; its one-cell border is read too (in blocks, perf-mod). A world
        // without direct cells reads the whole box in one Kiln.Build call, which takes up to the limit (review).
        if (bounds.Count > ReadLimit || (!ctx.World.DirectCells && readBox.Count > ReadLimit))
            return (null, OperationOutcome.Refused(RefusalCode.TooLarge,
                string.Create(CultureInfo.InvariantCulture, $"{DisplayName} works on up to {ReadLimit:N0} cells at once. Select less.")));
        Voxel[] voxels;
        try { voxels = await CellIo.ReadAsync(ctx, readBox); }
        catch (Exception e) when (e is KilnUnavailableException or NotSupportedException or TimeoutException or BuildException or ArgumentException)
        {
            return (null, OperationOutcome.Refused(RefusalCode.Unavailable, "That part of the world couldn't be read (is it loaded?). Nothing was changed."));
        }
        if (voxels.Length != readBox.Count)
            return (null, OperationOutcome.Refused(RefusalCode.Unavailable, "That part of the world couldn't be read. Nothing was changed."));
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
            return (await KernelSlabs.Plan(ctx, call, core, bounds, readBox, () => asked ?? Volume(readBox, voxels)), null);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or OverflowException)
        {
            return (null, OperationOutcome.Refused(RefusalCode.BadArguments, $"{DisplayName} can't do that here: {Plain(e)}"));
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

    /// <summary>"1,234 cells (1,000 added, 234 repainted)".</summary>
    public static string Counts(int cells, int added, int removed, int repainted)
    {
        var parts = new List<string>();
        if (added > 0) parts.Add(string.Create(CultureInfo.InvariantCulture, $"{added:N0} added"));
        if (removed > 0) parts.Add(string.Create(CultureInfo.InvariantCulture, $"{removed:N0} removed"));
        if (repainted > 0) parts.Add(string.Create(CultureInfo.InvariantCulture, $"{repainted:N0} repainted"));
        return string.Create(CultureInfo.InvariantCulture, $"{cells:N0} cell{(cells == 1 ? "" : "s")}") +
               (parts.Count > 1 ? $" ({string.Join(", ", parts)})" : "");
    }

    /// <summary>The cells read as core's volume. A building material with paint is a block; with zero paint it is asked
    /// of <paramref name="occupied"/> (Kiln.Build's <c>BlockAt</c>), up to <see cref="OccupancyLookups"/>; unknown counts
    /// as a block.</summary>
    public static SCellVolume Volume(CellBox box, Voxel[] cells, Func<CellPos, bool?>? occupied = null)
    {
        var mapped = new CoreCell[cells.Length];
        int lookups = 0;
        for (int i = 0; i < cells.Length; i++)
        {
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
        return new SCellVolume(box.ToCore(), mapped);
    }

    /// <summary>The per-cell occupancy ask for <see cref="Volume"/>: null when the world's voxels already tell blocks
    /// (<see cref="IShaperWorld.OccupancyFromVoxel"/>, Kiln.Build), else its <see cref="IShaperWorld.BlockOccupied"/>.</summary>
    public static Func<CellPos, bool?>? Asks(IShaperWorld world) => world.OccupancyFromVoxel ? null : world.BlockOccupied;

    /// <summary>Core's selection for a Shaper selection.</summary>
    public static CoreSel CoreOf(ISelection s) => s is CoreSelection c ? c.Core : CoreSel.Cuboid(s.Bounds.ToCore());

    private static string Plain(Exception e) => e switch
    {
        ArgumentException a when a.Message.Contains("terrain pattern", StringComparison.Ordinal) => "pick a ground material.",
        ArgumentException a when a.Message.Contains("material class", StringComparison.Ordinal) => "pick a material of the same kind (ground or building).",
        InvalidOperationException i when i.Message.Contains("protected", StringComparison.Ordinal) => "the area has a protected object in it.",
        _ => "those settings don't work here.",
    };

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
}
