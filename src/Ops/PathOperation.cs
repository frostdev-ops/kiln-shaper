using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using CoreCurve = KilnShaper.Core.Selections.Curve;
using CoreSel = KilnShaper.Core.Selections.Selection;

namespace KilnShaper.Ops;

/// <summary><c>//path &lt;material or mix&gt; [width=1-128] [depth=1-16] [clear=0-32] [search=1-64] [mask=...]</c>
/// (ewabsgm, 12-07): builds a ground-hugging path along the player's Curve markers, sampling the terrain surface height in
/// every column instead of staying flat at the marker Y coordinates. Preview, undo, base/protection guards and survival
/// material costs are inherited from <see cref="KernelOperation"/>.</summary>
public sealed class PathOperation : KernelOperation
{
    public override string Id => "path";
    public override string DisplayName => "Make path";
    public override string Usage => "path <material or mix> [width=1-128] [depth=1-16] [clear=0-32] [search=1-64] [mask=...]";

    private sealed record Parsed(CoreCurve Curve, ICellPattern Pattern, Core.Masks.CellMask Mask,
        double? WidthOverride, int Depth, int ClearAbove, int SearchRange);

    private Parsed? ReadArgs(OperationContext ctx, out OperationOutcome? refusal)
    {
        refusal = null;
        var curve = CurveSelections.Of(ctx.Selection);
        if (curve is null)
        {
            refusal = OperationOutcome.Refused(RefusalCode.NoSelection, ctx.Caller.FromCommand
                ? ShaperLocale.In(ctx.Language, "ops.path.need_curve_typed") : ShaperLocale.In(ctx.Language, "ops.path.need_curve"));
            return null;
        }
        var pattern = KernelArgs.Pattern(ctx, 0, out var error);
        if (pattern is null)
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, error ?? OperationText.Usage(this, ctx.Language));
            return null;
        }
        if (pattern is SinglePattern && pattern.Sample(default).IsAir)
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.path.not_air"));
            return null;
        }
        double? widthOverride = null;
        if (ctx.Args.Has("width"))
        {
            if (!KernelArgs.Number(ctx, "width", -1, curve.PathWidth, CoreCurve.MinWidth, CoreCurve.MaxWidth, out double w, out error))
            {
                refusal = OperationOutcome.Refused(RefusalCode.BadArguments, error!);
                return null;
            }
            widthOverride = w;
        }
        if (!KernelArgs.Int(ctx, "depth", -1, PathOperations.DefaultDepth, PathOperations.MinDepth, PathOperations.MaxDepth, out int depth, out error) ||
            !KernelArgs.Int(ctx, "clear", -1, 0, 0, PathOperations.MaxClearAbove, out int clearAbove, out error) ||
            !KernelArgs.Int(ctx, "search", -1, PathOperations.DefaultSearchRange, PathOperations.MinSearchRange, PathOperations.MaxSearchRange, out int searchRange, out error))
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, error!);
            return null;
        }
        var mask = KernelArgs.Mask(ctx, out error);
        if (mask is null)
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, error!);
            return null;
        }
        return new Parsed(curve, pattern, mask, widthOverride, depth, clearAbove, searchRange);
    }

    protected override CellBox PlanBounds(OperationContext ctx, ISelection selection)
    {
        if (ReadArgs(ctx, out _) is not { } p) return selection.Bounds;
        var box = PathOperations.SearchBounds(p.Curve, p.WidthOverride, p.Depth, p.SearchRange, p.ClearAbove);
        return new CellBox(box.X, box.Y, box.Z, box.SizeX, box.SizeY, box.SizeZ);
    }

    /// <remarks>The ground along the curve, piece by piece: an altar or a base inside a long bend's box, but nowhere near the
    /// path, doesn't stop it.</remarks>
    protected override FootprintScope? WiderScope(OperationContext ctx, ISelection selection, CellBox bounds) =>
        ReadArgs(ctx, out _) is not { } p ? null
            // The pieces say it all; the curve itself may hang over the ground or be wider than this path, so the scope's own
            // selection is only the first marker.
            : new FootprintScope(CoreSelection.From(CoreSel.Sphere(p.Curve.Points[0].Cell, 0)), Border,
                PathOperations.ReachBoxes(p.Curve, p.WidthOverride, p.Depth, p.SearchRange, p.ClearAbove).Select(b => b.ToKiln()).ToArray());

    protected override long FootprintCells(OperationContext ctx, ISelection selection, CellBox bounds)
    {
        if (ReadArgs(ctx, out _) is not { } p) return SafeCells.Count(bounds);
        double w = p.WidthOverride ?? p.Curve.PathWidth;
        double est = (p.Curve.Length + 1 + w) * (w + 1) * (p.Depth + p.ClearAbove);
        return Math.Min(SafeCells.Count(bounds), Math.Max(1L, (long)Math.Ceiling(est)));
    }

    protected override KernelCall? Prepare(OperationContext ctx, out OperationOutcome? refusal)
    {
        if (ReadArgs(ctx, out refusal) is not { } p) return null;
        if (ReadsTooMuch(ctx, p))
        {
            refusal = OperationOutcome.Refused(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "ops.path.too_far"));
            return null;
        }
        return new KernelCall((v, _) => PathOperations.FollowGround(v, p.Curve, p.Mask, p.Pattern,
            p.WidthOverride, p.Depth, p.SearchRange, p.ClearAbove));
    }

    // A path reads the whole box around its curve, however thin it is. A group with a size limit gets one part's worth, or
    // SizeHeadroom times its limit where that is more, the rule curves and round shapes follow; without a limit all of it.
    private static bool ReadsTooMuch(OperationContext ctx, Parsed p)
    {
        if (ctx.Grant.MaxCells <= 0) return false;
        try
        {
            var box = PathOperations.SearchBounds(p.Curve, p.WidthOverride, p.Depth, p.SearchRange, p.ClearAbove).ToKiln();
            return SafeCells.Count(box) > Math.Max(KernelStream.PartCells(ctx), (double)ctx.Grant.MaxCells * SelectionLimits.SizeHeadroom);
        }
        catch (OverflowException) { return false; } // the footprint refuses it in its own words
    }
}
