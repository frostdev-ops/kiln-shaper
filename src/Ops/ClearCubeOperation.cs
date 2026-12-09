using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using CoreCell = KilnShaper.Core.Cell;

namespace KilnShaper.Ops;

/// <summary><c>//clearcube [size 2-64] [height=2-64] [anchor=bottom|center] [at=x,y,z] [props=no] [confirm]</c>
/// (Nova1021, 12-07): a simpler, bounded point-and-clear cube tool that requires no pos1/pos2 selection. Defaults to an
/// 8 m (16-cell) cube rising upward from the aimed or standing cell, with full 3D preview, single-step undo, base and
/// Flame Altar protection, and zero material cost in survival mode.</summary>
public sealed class ClearCubeOperation : KernelOperation
{
    public const int MinSize = 2;
    public const int MaxSize = 64;
    public const int DefaultSize = 16;

    /// <summary>Leaves objects alone (tests).</summary>
    public ClearCubeOperation() { }

    /// <summary>Server clear cube: removes loose objects in the cube unless <c>props=no</c>.</summary>
    public ClearCubeOperation(ShaperServices s) : this(new KilnPropWorld(() => s.Settings.UnsafeProps)) { }

    /// <summary>Clear cube backed by <paramref name="objects"/>.</summary>
    public ClearCubeOperation(IPropWorld objects) : base(objects) { }

    /// <inheritdoc/>
    public override string Id => "clearcube";

    /// <inheritdoc/>
    public override string DisplayName => "Clear cube";

    /// <inheritdoc/>
    public override OperationTraits Traits => OperationTraits.Edits | OperationTraits.Destructive;

    /// <inheritdoc/>
    public override string Usage => "clearcube [size 2-64] [height=2-64] [anchor=bottom|center] [at=x,y,z] [props=no] [confirm]";

    /// <inheritdoc/>
    protected override bool EmptiesArea(OperationContext ctx) => true;

    /// <summary>Computes the cube box around <paramref name="anchorCell"/>: centered on X/Z, and either starting at
    /// <paramref name="anchorCell"/>.Y upward (<paramref name="centered"/> false) or centered vertically as well.</summary>
    public static CellBox CubeBox(CellPos anchorCell, int size, int height, bool centered)
    {
        int minX = checked(anchorCell.X - size / 2);
        int minZ = checked(anchorCell.Z - size / 2);
        int minY = centered ? checked(anchorCell.Y - height / 2) : anchorCell.Y;
        _ = checked(minX + size);
        _ = checked(minY + height);
        _ = checked(minZ + size);
        return new CellBox(minX, minY, minZ, size, height, size);
    }

    private sealed record Target(CellBox Box, OperationOutcome? Refusal);

    private readonly ConditionalWeakTable<OperationContext, Target> targets = new();

    private bool TryTarget(OperationContext ctx, out CellBox box, out OperationOutcome? refusal)
    {
        var cached = targets.GetValue(ctx, ResolveTarget);
        box = cached.Box;
        refusal = cached.Refusal;
        return refusal is null;
    }

    private static Target ResolveTarget(OperationContext ctx)
    {
        if (!KernelArgs.Int(ctx, "size", 0, DefaultSize, MinSize, MaxSize, out int size, out var error) ||
            !KernelArgs.Int(ctx, "height", -1, size, MinSize, MaxSize, out int height, out error))
            return new Target(default, OperationOutcome.Refused(RefusalCode.BadArguments, error!));
        string anchorWord = (ctx.Args.Get("anchor") ?? "bottom").Trim().ToLowerInvariant();
        bool centered;
        if (anchorWord == "bottom") centered = false;
        else if (anchorWord is "center" or "centre") centered = true;
        else
            return new Target(default, OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.clearcube.bad_anchor")));

        CellPos anchorCell;
        string? atWord = ctx.Args.Get("at") ?? ctx.Args.Get("center");
        if (atWord is not null)
        {
            if (!ShaperArgs.TryParseCell(atWord, out anchorCell))
                return new Target(default, OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.clearcube.bad_at")));
        }
        else if (ctx.Services?.Players is { } players && players.TryGetPosition(ctx.Caller.Player, out var feet))
        {
            anchorCell = ctx.World.CellOf(new WorldPosition(feet.X, feet.Y + ctx.World.CellSize / 4, feet.Z));
        }
        else
            return new Target(default, OperationOutcome.Refused(RefusalCode.Unavailable, ShaperLocale.In(ctx.Language, "ops.clearcube.where_are_you")));

        try { return new Target(CubeBox(anchorCell, size, height, centered), null); }
        catch (OverflowException)
        {
            return new Target(default, OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.clearcube.outside_world")));
        }
    }

    /// <inheritdoc/>
    protected override ISelection? EffectiveSelection(OperationContext ctx) =>
        TryTarget(ctx, out var box, out _) ? new CuboidSelection(box) : null;

    /// <inheritdoc/>
    protected override KernelCall? Prepare(OperationContext ctx, out OperationOutcome? refusal)
    {
        if (!TryTarget(ctx, out _, out refusal)) return null;
        return new KernelCall((v, s) => EditOperations.Set(v, s, CellMask.All, new SinglePattern(CoreCell.Air)))
        {
            Slices = true,
            Streams = true,
        };
    }
}
