using System.Globalization;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;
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
public abstract class KernelOperation : ShaperOperation
{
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

    /// <inheritdoc/>
    public override OperationFootprint Footprint(OperationContext context, out OperationOutcome? refusal)
    {
        refusal = null;
        if (context.Selection is not { } s) return OperationFootprint.None;
        return Prepare(context, out refusal) is null ? OperationFootprint.None : OperationFootprint.Of(s);
    }

    /// <inheritdoc/>
    public override async Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        var (plan, refusal) = await Plan(ctx);
        if (plan is null) return refusal!;
        var data = plan.Data();
        if (plan.Changes.Count == 0)
            return OperationOutcome.Refused(RefusalCode.BadArguments, $"{DisplayName} would change nothing here.");
        string counts = Counts(plan.Changes.Count, plan.Added, plan.Removed, plan.Repainted);
        if (ctx.PreviewOnly)
        {
            int budget = Math.Clamp(ctx.Services?.Settings.PreviewFaces ?? 50_000, 100, 50_000);
            var sent = ProposedSurface.Send(ctx, plan.Changes, budget);
            data.Set("faces", sent.Values.Sum());
            return OperationOutcome.Done($"{DisplayName} would change {counts}.", data: data);
        }
        var changes = plan.Changes;
        var job = await ctx.RunJob(plan.Box, (p, v) =>
            changes.TryGetValue(p, out var c) && v.Raw == c.Before.Raw ? c.After.ToKiln() : v);
        var outcome = OperationOutcome.FromJob(job, $"{DisplayName}: changed {counts}.");
        return outcome.Ok ? outcome with { Data = data } : outcome;
    }

    /// <summary>Reads and runs the kernel: the plan both the preview and the apply use.</summary>
    public async Task<(KernelPlan? Plan, OperationOutcome? Refusal)> Plan(OperationContext ctx)
    {
        if (ctx.Selection is not { } selection) return (null, OperationOutcome.Refused(RefusalCode.NoSelection, "Select an area first."));
        var call = Prepare(ctx, out var refusal);
        if (call is null) return (null, refusal ?? OperationOutcome.Refused(RefusalCode.BadArguments, Usage));
        var bounds = selection.Bounds;
        var readBox = Grow(bounds, Border);
        if (readBox.Count > ReadLimit)
            return (null, OperationOutcome.Refused(RefusalCode.TooLarge,
                string.Create(CultureInfo.InvariantCulture, $"{DisplayName} works on up to {ReadLimit:N0} cells at once. Select less.")));
        Voxel[] voxels;
        try { voxels = await ctx.World.ReadAsync(readBox); }
        catch (Exception e) when (e is KilnUnavailableException or NotSupportedException or TimeoutException or BuildException or ArgumentException)
        {
            return (null, OperationOutcome.Refused(RefusalCode.Unavailable, "That part of the world couldn't be read (is it loaded?). Nothing was changed."));
        }
        if (voxels.Length != readBox.Count)
            return (null, OperationOutcome.Refused(RefusalCode.Unavailable, "That part of the world couldn't be read. Nothing was changed."));
        // Block occupancy (Kiln.Build's BlockAt) is a tick-thread read.
        await ctx.NextTick();
        ctx.Cancel.ThrowIfCancellationRequested();
        var volume = Volume(readBox, voxels, ctx.World.BlockOccupied);
        List<SCellChange> proposed;
        try { proposed = call.Run(volume, CoreOf(selection)); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or OverflowException)
        {
            return (null, OperationOutcome.Refused(RefusalCode.BadArguments, $"{DisplayName} can't do that here: {Plain(e)}"));
        }
        return (KernelPlan.From(proposed, bounds), null);
    }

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
public sealed record KernelCall(Func<SCellVolume, CoreSel, List<SCellChange>> Run);

/// <summary>What a kernel run will change: the preview shows it, the apply writes it.</summary>
public sealed class KernelPlan
{
    /// <summary>The planned cells, inside the selection's bounds only.</summary>
    public Dictionary<CellPos, PlannedCell> Changes { get; } = [];

    /// <summary>Cells that gain matter.</summary>
    public int Added { get; private set; }

    /// <summary>Cells that lose matter.</summary>
    public int Removed { get; private set; }

    /// <summary>Cells that change material.</summary>
    public int Repainted { get; private set; }

    /// <summary>The changed cells' bounds (empty when nothing changes).</summary>
    public CellBox Box { get; private set; }

    /// <summary>The kernel's changes, clipped to <paramref name="bounds"/>; raw-identical changes are dropped (writing them does nothing).</summary>
    public static KernelPlan From(IEnumerable<SCellChange> proposed, CellBox bounds)
    {
        var plan = new KernelPlan();
        int minX = int.MaxValue, minY = int.MaxValue, minZ = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue, maxZ = int.MinValue;
        foreach (var c in proposed)
        {
            var p = c.Position.ToKiln();
            if (!bounds.Contains(p) || c.Before.Raw == c.After.Raw) continue;
            var planned = new PlannedCell(c.Before, c.After);
            if (!plan.Changes.TryAdd(p, planned)) continue;
            switch (planned.Kind)
            {
                case PreviewKind.Added: plan.Added++; break;
                case PreviewKind.Removed: plan.Removed++; break;
                default: plan.Repainted++; break;
            }
            minX = Math.Min(minX, p.X); minY = Math.Min(minY, p.Y); minZ = Math.Min(minZ, p.Z);
            maxX = Math.Max(maxX, p.X); maxY = Math.Max(maxY, p.Y); maxZ = Math.Max(maxZ, p.Z);
        }
        if (plan.Changes.Count > 0) plan.Box = new CellBox(minX, minY, minZ, maxX - minX + 1, maxY - minY + 1, maxZ - minZ + 1);
        return plan;
    }

    /// <summary>Result data: cells, added, removed, repainted and the changed box (x,y,z,sizeX,sizeY,sizeZ in cells).</summary>
    public ShaperArgs Data()
    {
        var d = new ShaperArgs().Set("cells", Changes.Count).Set("added", Added).Set("removed", Removed).Set("repainted", Repainted);
        if (Changes.Count > 0)
            d.Set("box", string.Create(CultureInfo.InvariantCulture, $"{Box.X},{Box.Y},{Box.Z},{Box.SizeX},{Box.SizeY},{Box.SizeZ}"));
        return d;
    }
}
