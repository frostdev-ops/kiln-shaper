using System.Globalization;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Core.Patterns;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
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
        if (pattern is null) return Refuse(RefusalCode.BadArguments, error ?? "Pick a material.", out refusal);
        if (ctx.Args.NamedOr(Ids.Radius, 1) is null)
            return Refuse(RefusalCode.BadArguments, "Say how far to fill: //fill <material> <radius> [depth].", out refusal);
        if (!KernelArgs.Int(ctx, Ids.Radius, 1, 1, 1, MaxRadius, out int radius, out error) ||
            !KernelArgs.Int(ctx, DepthKey, 2, radius, 1, MaxDepth, out int depth, out error))
            return Refuse(RefusalCode.BadArguments, error!, out refusal);
        CellPos start;
        if (ctx.Args.Get("pos") is { } pinned)
        {
            if (!ShaperArgs.TryParseCell(pinned, out start)) return Refuse(RefusalCode.BadArguments, "pos= must be a cell: x,y,z.", out refusal);
        }
        else if (ctx.Services?.Players is { } players && players.TryGetPosition(ctx.Caller.Player, out var feet))
            // a quarter cell up: standing exactly on the ground is the air cell above it
            start = ctx.World.CellOf(new WorldPosition(feet.X, feet.Y + ctx.World.CellSize / 4, feet.Z));
        else return Refuse(RefusalCode.Unavailable, "Kiln Shaper can't tell where you are right now. Try again in a moment.", out refusal);
        if (FloodFill.IsAirOnly(pattern, start.ToCore()))
            return Refuse(RefusalCode.BadArguments, "Fill with a material, not air.", out refusal);
        CellBox box;
        try { box = FloodFill.Bounds(start.ToCore(), radius, depth).ToKiln(); }
        catch (OverflowException) { return Refuse(RefusalCode.BadArguments, "That's past the edge of the world.", out refusal); }
        // s8-1218: no size limit of Shaper's own; the fill plans its whole box at once, which one array must hold (and, on
        // a world without direct cells, one Kiln.Build job must take).
        if ((!ctx.World.DirectCells && box.Count > KernelOperation.ReadLimit) || box.Count > Array.MaxLength)
            return Refuse(RefusalCode.TooLarge, "That fill reaches too far to look at in one piece. Use a smaller radius or depth.", out refusal);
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
            return OperationOutcome.Refused(RefusalCode.Unavailable, "That part of the world couldn't be read (is it loaded?). Nothing was changed.");
        }
        if (voxels.Length != s.Box.Count)
            return OperationOutcome.Refused(RefusalCode.Unavailable, "That part of the world couldn't be read. Nothing was changed.");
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
                "You're standing inside something solid. Stand in the open at the edge of the hole, at the height you want it filled to.");
        if (flood.TooMany)
            return OperationOutcome.Refused(RefusalCode.TooLarge, string.Create(CultureInfo.InvariantCulture,
                $"That would fill more than {max:N0} cells. You can change up to {max:N0} cells at once: use a smaller radius or depth."));
        if (plan.Count == 0)
            return OperationOutcome.Refused(RefusalCode.Nothing,
                "There's no hole below you to fill here. Stand at the edge of the hole, at the height you want it filled to.");
        var data = plan.Data();
        if (ctx.PreviewOnly)
        {
            data.Set("faces", await KernelOperation.SendPreview(ctx, plan));
            return OperationOutcome.Done(string.Create(CultureInfo.InvariantCulture,
                $"Fill hole would fill {plan.Count:N0} cell{(plan.Count == 1 ? "" : "s")}."), data: data);
        }
        var job = await KernelOperation.Apply(ctx, plan);
        string filled = string.Create(CultureInfo.InvariantCulture, $"Filled {job.CellsChanged:N0} cell{(job.CellsChanged == 1 ? "" : "s")}.");
        if (job.Succeeded && !job.NotUndoable)
            return OperationOutcome.Done(filled + " //undo takes it back.", job.CellsChanged, job.JournalId, data);
        var outcome = OperationOutcome.FromJob(job, filled);
        return outcome.Ok ? outcome with { Data = data } : outcome;
    }
}
