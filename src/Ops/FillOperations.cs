using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Server;
using Ids = KilnShaper.Panel.ShaperToolIds;
using CoreSel = KilnShaper.Core.Selections.Selection;
using SCellChange = KilnShaper.Core.CellChange;
using SCellVolume = KilnShaper.Core.CellVolume;

namespace KilnShaper.Ops;

/// <summary>A kernel that writes a pattern where a mask allows: set, walls, outline, floor, ceiling, overlay.</summary>
public abstract class PatternKernelOperation : KernelOperation
{
    /// <summary>A pattern kernel that leaves objects alone.</summary>
    protected PatternKernelOperation() { }

    /// <summary>A pattern kernel whose area-emptying requests remove objects too.</summary>
    protected PatternKernelOperation(IPropWorld objects) : base(objects) { }

    /// <summary>The kernel.</summary>
    protected abstract Func<SCellVolume, CoreSel, CellMask, ICellPattern, List<SCellChange>> Kernel { get; }

    /// <summary>Which positional word is the pattern in a command.</summary>
    protected virtual int PatternWord => 0;

    /// <inheritdoc/>
    /// <remarks>protect-review: core's Set under a mask (walls, outline, floor, ceiling and overlay narrow it) writes only selected cells.</remarks>
    protected override bool ChangesOnlySelectedCells => true;

    /// <inheritdoc/>
    protected override bool TakesGround(OperationContext ctx) => KernelArgs.GivesAir(KernelArgs.Pattern(ctx, PatternWord, out _));

    /// <inheritdoc/>
    protected override KernelCall? Prepare(OperationContext ctx, out OperationOutcome? refusal)
    {
        refusal = null;
        var pattern = KernelArgs.Pattern(ctx, PatternWord, out var error);
        var mask = error is null ? KernelArgs.Mask(ctx, out error) : null;
        if (pattern is null || mask is null)
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, error ?? OperationText.Usage(this, ctx.Language));
            return null;
        }
        var kernel = Kernel;
        return new KernelCall((v, s) => kernel(v, s, mask, pattern)) { Slices = true, Streams = true };
    }
}

/// <summary><c>set &lt;pattern&gt;</c>: fills the selection. <c>set air</c> over the whole selection (no mask) empties it,
/// so its objects go too (furniture, props, stations, chests, trees, bushes, rocks, pickups: <see cref="AreaObjects"/>),
/// in the same undo entry; <c>props=no</c> leaves them.</summary>
public sealed class SetOperation : PatternKernelOperation
{
    /// <summary>A fill that leaves objects alone (tests).</summary>
    public SetOperation() { }

    /// <summary>The server's fill: <c>set air</c> removes objects through Kiln.Build.</summary>
    public SetOperation(ShaperServices s) : this(KilnPropWorld.For(s)) { }

    /// <summary>A fill whose <c>set air</c> removes <paramref name="objects"/>' objects.</summary>
    public SetOperation(IPropWorld objects) : base(objects) { }

    /// <inheritdoc/>
    public override string Id => "set";

    /// <inheritdoc/>
    public override string DisplayName => "Fill";

    /// <inheritdoc/>
    public override string Usage => "set <material or mix> [mask=...] [props=no] [confirm]";

    /// <inheritdoc/>
    /// <remarks>Filling with air (the Delete key, <c>set air</c>) is Clear by another way.</remarks>
    public override string NameFor(ShaperRequest request, string? language) =>
        KernelArgs.NamesAir(request.Args, PatternWord) ? ShaperLocale.In(language, "ops.excavate.name") : base.NameFor(request, language);

    /// <inheritdoc/>
    protected override bool EmptiesArea(OperationContext ctx) =>
        KernelArgs.Pattern(ctx, PatternWord, out _) is SinglePattern p && p.Sample(default).IsAir &&
        KernelArgs.Mask(ctx, out _) is { } mask && ReferenceEquals(mask, CellMask.All);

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
    public override string DisplayName => "Top layer";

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
    /// <remarks>protect-review: core's Replace writes only selected cells.</remarks>
    protected override bool ChangesOnlySelectedCells => true;

    /// <inheritdoc/>
    public override string? HandOff(ShaperRequest request) => WaterOps.WaterReplaceOperation.NamesWater(request.Args) ? "water.replace" : null;

    /// <inheritdoc/>
    protected override bool TakesGround(OperationContext ctx) => KernelArgs.GivesAir(KernelArgs.Pattern(ctx, ctx.Args.Has(Ids.From) ? 0 : 1, out _));

    /// <inheritdoc/>
    protected override KernelCall? Prepare(OperationContext ctx, out OperationOutcome? refusal)
    {
        refusal = null;
        bool named = ctx.Args.Has(Ids.From);
        var from = KernelArgs.Materials(named ? ctx.Args.Get(Ids.From) : ctx.Args.Positional(0), out var error, ctx.Language);
        var pattern = error is null ? KernelArgs.Pattern(ctx, named ? 0 : 1, out error) : null;
        var mask = error is null ? KernelArgs.Mask(ctx, out error) : null;
        if (from is null || pattern is null || mask is null)
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, error ?? OperationText.Usage(this, ctx.Language));
            return null;
        }
        var targets = Targets(from, mask);
        return new KernelCall((v, s) => EditOperations.Replace(v, s, targets, pattern)) { Slices = true, Streams = true };
    }

    private static CellMask Targets(CellMask from, CellMask mask) => ReferenceEquals(mask, CellMask.All) ? from : from.And(mask);

    // Nothing to replace in the area: what was asked for often lies just under it (an area marked on flat ground stands on it).
    /// <inheritdoc/>
    protected override async Task<OperationOutcome> Nothing(OperationContext ctx, string note)
    {
        var nothing = await base.Nothing(ctx, note);
        bool named = ctx.Args.Has(Ids.From);
        var from = KernelArgs.Materials(named ? ctx.Args.Get(Ids.From) : ctx.Args.Positional(0), out _, ctx.Language);
        var mask = KernelArgs.Mask(ctx, out _);
        var pattern = KernelArgs.Pattern(ctx, named ? 0 : 1, out _);
        if (from is null || mask is null || pattern is null || EffectiveSelection(ctx) is not { } selection) return nothing;
        // Only cells it would change: with "stone, dirt" to dirt, dirt under an area that is all dirt is nothing to lower it for.
        var changed = Targets(from, mask).And(new((_, p, c) => pattern.Sample(p) != c));
        return await UnderArea.Explain(ctx, nothing, CoreOf(selection), changed);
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
    /// <remarks>protect-review: core's Hollow empties only selected cells.</remarks>
    protected override bool ChangesOnlySelectedCells => true;

    /// <inheritdoc/>
    protected override KernelCall? Prepare(OperationContext ctx, out OperationOutcome? refusal)
    {
        refusal = null;
        var mask = KernelArgs.Int(ctx, Ids.Thickness, 0, 1, 1, 64, out int thickness, out var error) ? KernelArgs.Mask(ctx, out error) : null;
        if (mask is null)
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, error ?? OperationText.Usage(this, ctx.Language));
            return null;
        }
        return new KernelCall((v, s) => EditOperations.Hollow(v, s, mask, thickness)) { Slices = true, Streams = true };
    }
}
