using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using Ids = KilnShaper.Panel.ShaperToolIds;
using CoreSel = KilnShaper.Core.Selections.Selection;
using SCellChange = KilnShaper.Core.CellChange;
using SCellVolume = KilnShaper.Core.CellVolume;

namespace KilnShaper.Ops;

/// <summary>A kernel that writes a pattern where a mask allows: set, walls, outline, floor, ceiling, overlay.</summary>
public abstract class PatternKernelOperation : KernelOperation
{
    /// <summary>The kernel.</summary>
    protected abstract Func<SCellVolume, CoreSel, CellMask, ICellPattern, List<SCellChange>> Kernel { get; }

    /// <summary>Which positional word is the pattern in a command.</summary>
    protected virtual int PatternWord => 0;

    /// <inheritdoc/>
    protected override KernelCall? Prepare(OperationContext ctx, out OperationOutcome? refusal)
    {
        refusal = null;
        var pattern = KernelArgs.Pattern(ctx, PatternWord, out var error);
        var mask = error is null ? KernelArgs.Mask(ctx, out error) : null;
        if (pattern is null || mask is null)
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, error ?? Usage);
            return null;
        }
        var kernel = Kernel;
        return new KernelCall((v, s) => kernel(v, s, mask, pattern));
    }
}

/// <summary><c>set &lt;pattern&gt;</c>: fills the selection.</summary>
public sealed class SetOperation : PatternKernelOperation
{
    /// <inheritdoc/>
    public override string Id => "set";

    /// <inheritdoc/>
    public override string DisplayName => "Fill";

    /// <inheritdoc/>
    public override string Usage => "set <material or mix> [mask=...]";

    /// <inheritdoc/>
    /// <remarks><c>set water</c> is Kiln.Water's, not a voxel pattern (s4-water).</remarks>
    public override string? HandOff(ShaperRequest request) => WaterOps.WaterIds.NamesWater(request.Args) ? WaterOps.WaterIds.Set : null;

    /// <inheritdoc/>
    protected override Func<SCellVolume, CoreSel, CellMask, ICellPattern, List<SCellChange>> Kernel => EditOperations.Set;
}

/// <summary><c>walls &lt;pattern&gt;</c>: the four sides of the selection.</summary>
public sealed class WallsOperation : PatternKernelOperation
{
    /// <inheritdoc/>
    public override string Id => "walls";

    /// <inheritdoc/>
    public override string DisplayName => "Walls";

    /// <inheritdoc/>
    public override string Usage => "walls <material or mix>";

    /// <inheritdoc/>
    protected override Func<SCellVolume, CoreSel, CellMask, ICellPattern, List<SCellChange>> Kernel => EditOperations.Walls;
}

/// <summary><c>outline &lt;pattern&gt;</c>: a one-cell shell, top and bottom included.</summary>
public sealed class OutlineOperation : PatternKernelOperation
{
    /// <inheritdoc/>
    public override string Id => "outline";

    /// <inheritdoc/>
    public override string DisplayName => "Outline";

    /// <inheritdoc/>
    public override string Usage => "outline <material or mix>";

    /// <inheritdoc/>
    protected override Func<SCellVolume, CoreSel, CellMask, ICellPattern, List<SCellChange>> Kernel => EditOperations.Outline;
}

/// <summary><c>floor &lt;pattern&gt;</c>: the selection's bottom layer.</summary>
public sealed class FloorOperation : PatternKernelOperation
{
    /// <inheritdoc/>
    public override string Id => "floor";

    /// <inheritdoc/>
    public override string DisplayName => "Floor";

    /// <inheritdoc/>
    public override string Usage => "floor <material or mix>";

    /// <inheritdoc/>
    protected override Func<SCellVolume, CoreSel, CellMask, ICellPattern, List<SCellChange>> Kernel => EditOperations.Floor;
}

/// <summary><c>ceiling &lt;pattern&gt;</c>: the selection's top layer.</summary>
public sealed class CeilingOperation : PatternKernelOperation
{
    /// <inheritdoc/>
    public override string Id => "ceiling";

    /// <inheritdoc/>
    public override string DisplayName => "Ceiling";

    /// <inheritdoc/>
    public override string Usage => "ceiling <material or mix>";

    /// <inheritdoc/>
    protected override Func<SCellVolume, CoreSel, CellMask, ICellPattern, List<SCellChange>> Kernel => EditOperations.Ceiling;
}

/// <summary><c>overlay &lt;pattern&gt;</c>: a layer on top of the ground and blocks in the selection.</summary>
public sealed class OverlayOperation : PatternKernelOperation
{
    /// <inheritdoc/>
    public override string Id => "overlay";

    /// <inheritdoc/>
    public override string DisplayName => "Cover the top";

    /// <inheritdoc/>
    public override string Usage => "overlay <material or mix>";

    /// <inheritdoc/>
    protected override Func<SCellVolume, CoreSel, CellMask, ICellPattern, List<SCellChange>> Kernel => EditOperations.Overlay;
}

/// <summary><c>replace &lt;from&gt; &lt;pattern&gt;</c> (panel: <c>from=</c> and <c>material=</c>/<c>pattern=</c>):
/// changes cells of one material (or several, comma-separated; <c>air</c> for empty cells) to the pattern.</summary>
public sealed class ReplaceOperation : KernelOperation
{
    /// <inheritdoc/>
    public override string Id => "replace";

    /// <inheritdoc/>
    public override string DisplayName => "Replace";

    /// <inheritdoc/>
    public override string Usage => "replace <from material> <material or mix>";

    /// <inheritdoc/>
    protected override KernelCall? Prepare(OperationContext ctx, out OperationOutcome? refusal)
    {
        refusal = null;
        bool named = ctx.Args.Has(Ids.From);
        var from = KernelArgs.Materials(named ? ctx.Args.Get(Ids.From) : ctx.Args.Positional(0), out var error);
        var pattern = error is null ? KernelArgs.Pattern(ctx, named ? 0 : 1, out error) : null;
        var mask = error is null ? KernelArgs.Mask(ctx, out error) : null;
        if (from is null || pattern is null || mask is null)
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, error ?? Usage);
            return null;
        }
        var targets = ReferenceEquals(mask, CellMask.All) ? from : from.And(mask);
        return new KernelCall((v, s) => EditOperations.Replace(v, s, targets, pattern));
    }
}

/// <summary><c>hollow [thickness]</c>: empties the inside of what is in the selection, keeping a shell.</summary>
public sealed class HollowOperation : KernelOperation
{
    /// <inheritdoc/>
    public override string Id => "hollow";

    /// <inheritdoc/>
    public override string DisplayName => "Hollow out";

    /// <inheritdoc/>
    public override string Usage => "hollow [wall thickness in cells]";

    /// <inheritdoc/>
    protected override KernelCall? Prepare(OperationContext ctx, out OperationOutcome? refusal)
    {
        refusal = null;
        var mask = KernelArgs.Int(ctx, Ids.Thickness, 0, 1, 1, 64, out int thickness, out var error) ? KernelArgs.Mask(ctx, out error) : null;
        if (mask is null)
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, error ?? Usage);
            return null;
        }
        return new KernelCall((v, s) => EditOperations.Hollow(v, s, mask, thickness));
    }
}
