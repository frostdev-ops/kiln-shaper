using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Core.Ops;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using Ids = KilnShaper.Panel.ShaperToolIds;
using SCellBox = KilnShaper.Core.CellBox;
using SCellPos = KilnShaper.Core.CellPos;

namespace KilnShaper.Ops;

/// <summary>Generated shapes (core's <see cref="ShapeOperations.Generate"/>), filled with a pattern and kept inside the
/// selection. With <c>radius=</c> (or <c>size=</c>) the shape is that size around the selection's centre (<c>height=</c>
/// for the tall ones, which stand on the selection's floor); without it, the shape fills the selection.
/// <c>thickness=</c> is the shell of a hollow ball or an arch, and a line's width (a line between the corners of a marked box
/// may reach past the box by it). Commands:
/// <c>sphere &lt;pattern&gt; [radius]</c>, <c>cyl &lt;pattern&gt; [radius] [height]</c>.</summary>
public abstract class GenerateOperation : KernelOperation
{
    /// <summary>The largest radius (s8-1218: no limit of Shaper's own; the shape is only tested within the selection).</summary>
    public const int MaxRadius = KernelArgs.NoMax;

    /// <summary>The shape.</summary>
    protected abstract GenerateKind Kind { get; }

    /// <inheritdoc/>
    protected override int Border => 0;

    /// <inheritdoc/>
    /// <remarks>protect-review: core's Generate keeps the shape (a wedge's partial fills too) to selected cells.</remarks>
    protected override bool ChangesOnlySelectedCells => true;

    /// <inheritdoc/>
    protected override KernelCall? Prepare(OperationContext ctx, out OperationOutcome? refusal)
    {
        refusal = null;
        if (ctx.Selection is not { } sel)
        {
            refusal = OperationOutcome.Refused(RefusalCode.NoSelection, ShaperLocale.In(ctx.Language, "ops.kernel.select_first"));
            return null;
        }
        var pattern = KernelArgs.Pattern(ctx, 0, out var error);
        var mask = error is null ? KernelArgs.Mask(ctx, out error) : null;
        string radiusKey = ctx.Args.Has(Ids.Radius) ? Ids.Radius : Ids.Size;
        bool sized = ctx.Args.Has(radiusKey) || ctx.Args.Positional(1) is not null;
        int radius = 0, height = 0, thickness = 1;
        if (error is null) KernelArgs.Int(ctx, radiusKey, 1, 4, 0, MaxRadius, out radius, out error);
        if (error is null) KernelArgs.Int(ctx, Ids.Height, 2, sel.Bounds.SizeY, 1, int.MaxValue / 2, out height, out error);
        if (error is null) KernelArgs.Int(ctx, Ids.Thickness, -1, 1, 1, KernelArgs.NoMax, out thickness, out error);
        if (pattern is null || mask is null || error is not null)
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, error ?? OperationText.Usage(this, ctx.Language));
            return null;
        }
        Generation shape;
        try { shape = Shape(ctx, sel.Bounds, sized, radius, height, thickness); }
        catch (Exception e) when (e is ArgumentException or OverflowException)
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops." + OperationText.KeyOf(Id) + ".doesnt_fit")); // text-keys: ops.*.doesnt_fit
            return null;
        }
        return new KernelCall((v, s) => ShapeOperations.Generate(v, s, mask, pattern, shape)) { Slices = true, Streams = true };
    }

    /// <summary>The shape's geometry for the selection's bounds.</summary>
    protected virtual Generation Shape(OperationContext ctx, CellBox b, bool sized, int radius, int height, int thickness)
    {
        int shell = Math.Max(1, thickness);
        int cx = b.X + (b.SizeX - 1) / 2, cy = b.Y + (b.SizeY - 1) / 2, cz = b.Z + (b.SizeZ - 1) / 2;
        int d = checked(2 * radius + 1);
        SCellBox box;
        switch (Kind)
        {
            case GenerateKind.Sphere or GenerateKind.HollowSphere:
                if (!sized) d = Math.Min(b.SizeX, Math.Min(b.SizeY, b.SizeZ));
                box = Centered(cx, cy, cz, d, d, d);
                break;
            case GenerateKind.Ellipsoid:
                box = sized ? Centered(cx, cy, cz, d, height, d) : b.ToCore();
                break;
            case GenerateKind.Arch:
                // In X/Y, standing on the floor, as deep as the selection along Z.
                box = sized ? new SCellBox(checked(cx - radius), b.Y, b.Z, d, height, b.SizeZ) : b.ToCore();
                break;
            default: // cylinder, cone, pyramid: on the selection's floor
                box = sized ? new SCellBox(checked(cx - radius), b.Y, checked(cz - radius), d, height, d) : b.ToCore();
                break;
        }
        return new Generation(Kind, box, shell);
    }

    private static SCellBox Centered(int cx, int cy, int cz, int sx, int sy, int sz) =>
        new(checked(cx - (sx - 1) / 2), checked(cy - (sy - 1) / 2), checked(cz - (sz - 1) / 2), sx, sy, sz);
}

/// <summary><c>sphere &lt;pattern&gt; [radius]</c>.</summary>
public sealed class SphereOperation : GenerateOperation
{
    /// <inheritdoc/>
    public override string Id => "sphere";

    /// <inheritdoc/>
    public override string DisplayName => "Ball";

    /// <inheritdoc/>
    public override string Usage => "sphere <material or mix> [radius]";

    /// <inheritdoc/>
    protected override GenerateKind Kind => GenerateKind.Sphere;
}

/// <summary><c>hollowsphere &lt;pattern&gt; [radius] thickness=...</c>.</summary>
public sealed class HollowSphereOperation : GenerateOperation
{
    /// <inheritdoc/>
    public override string Id => "hollowsphere";

    /// <inheritdoc/>
    public override string DisplayName => "Hollow ball";

    /// <inheritdoc/>
    public override string Usage => "hollowsphere <material or mix> [radius] [thickness=<cells>]";

    /// <inheritdoc/>
    protected override GenerateKind Kind => GenerateKind.HollowSphere;
}

/// <summary><c>ellipsoid &lt;pattern&gt; [radius] [height]</c>.</summary>
public sealed class EllipsoidOperation : GenerateOperation
{
    /// <inheritdoc/>
    public override string Id => "ellipsoid";

    /// <inheritdoc/>
    public override string DisplayName => "Oval";

    /// <inheritdoc/>
    public override string Usage => "ellipsoid <material or mix> [radius] [height]";

    /// <inheritdoc/>
    protected override GenerateKind Kind => GenerateKind.Ellipsoid;
}

/// <summary><c>cyl &lt;pattern&gt; [radius] [height]</c>.</summary>
public sealed class CylinderOperation : GenerateOperation
{
    /// <inheritdoc/>
    public override string Id => "cyl";

    /// <inheritdoc/>
    public override string DisplayName => "Cylinder";

    /// <inheritdoc/>
    public override string Usage => "cyl <material or mix> [radius] [height]";

    /// <inheritdoc/>
    protected override GenerateKind Kind => GenerateKind.Cylinder;
}

/// <summary><c>cone &lt;pattern&gt; [radius] [height]</c>.</summary>
public sealed class ConeOperation : GenerateOperation
{
    /// <inheritdoc/>
    public override string Id => "cone";

    /// <inheritdoc/>
    public override string DisplayName => "Cone";

    /// <inheritdoc/>
    public override string Usage => "cone <material or mix> [radius] [height]";

    /// <inheritdoc/>
    protected override GenerateKind Kind => GenerateKind.Cone;
}

/// <summary><c>pyramid &lt;pattern&gt; [radius] [height]</c>.</summary>
public sealed class PyramidOperation : GenerateOperation
{
    /// <inheritdoc/>
    public override string Id => "pyramid";

    /// <inheritdoc/>
    public override string DisplayName => "Pyramid";

    /// <inheritdoc/>
    public override string Usage => "pyramid <material or mix> [radius] [height]";

    /// <inheritdoc/>
    protected override GenerateKind Kind => GenerateKind.Pyramid;
}

/// <summary><c>arch &lt;pattern&gt; [radius] [height] thickness=...</c>: an arch across X, as deep as the selection.</summary>
public sealed class ArchOperation : GenerateOperation
{
    /// <inheritdoc/>
    public override string Id => "arch";

    /// <inheritdoc/>
    public override string DisplayName => "Arch";

    /// <inheritdoc/>
    public override string Usage => "arch <material or mix> [radius] [height] [thickness=<cells>]";

    /// <inheritdoc/>
    protected override GenerateKind Kind => GenerateKind.Arch;
}

/// <summary><c>line &lt;pattern&gt; [thickness]</c>: a thick line from corner 1 to corner 2 (else across the selection).</summary>
public sealed class LineOperation : GenerateOperation
{
    /// <inheritdoc/>
    public override string Id => "line";

    /// <inheritdoc/>
    public override string DisplayName => "Thick line";

    /// <inheritdoc/>
    public override string Usage => "line <material or mix> [thickness=<cells>]";

    /// <inheritdoc/>
    protected override GenerateKind Kind => GenerateKind.Line;

    /// <inheritdoc/>
    /// <remarks>A marked box only says where the line runs: its corners. The line is as thick as asked all along it, so the
    /// area this change reads, checks, previews and writes is the box around the whole line (a level line between two corners
    /// in one row would otherwise be one cell thick, whatever its thickness). Any other marked shape still cuts the line.</remarks>
    protected override ISelection? EffectiveSelection(OperationContext ctx)
    {
        if (ctx.Selection is not CuboidSelection area || !KernelArgs.Int(ctx, Ids.Thickness, -1, 1, 1, KernelArgs.NoMax, out int thickness, out _)) return ctx.Selection;
        try { return thickness < 2 ? area : new CuboidSelection(Around(Ends(ctx, area.Bounds), thickness)); }
        catch (OverflowException) { return ctx.Selection; } // Shape refuses it
    }

    /// <inheritdoc/>
    protected override Generation Shape(OperationContext ctx, CellBox b, bool sized, int radius, int height, int thickness)
    {
        var (a, z) = Ends(ctx, b);
        if (ctx.Selection is CuboidSelection) _ = Around((a, z), thickness);
        return Generation.Line(new SCellPos(a.X, a.Y, a.Z), new SCellPos(z.X, z.Y, z.Z), Math.Max(1, thickness));
    }

    // The corners as they were marked, so the line runs the way the player clicked; the box's own when they moved since, and for a
    // line placed by aiming (at=), whose box has nothing to do with corners marked near it.
    private static (CellPos A, CellPos Z) Ends(OperationContext ctx, CellBox b)
    {
        bool aimed = ctx.Args.Has("at");
        return (!aimed && ctx.State.Pos1 is { } p1 && b.Contains(p1) ? p1 : b.Min,
            !aimed && ctx.State.Pos2 is { } p2 && b.Contains(p2) ? p2 : new CellPos(b.X + b.SizeX - 1, b.Y + b.SizeY - 1, b.Z + b.SizeZ - 1));
    }

    // The box around every cell of the line; an OverflowException when it is too big to count.
    private static CellBox Around((CellPos A, CellPos Z) ends, int thickness)
    {
        var line = CellBox.FromCorners(ends.A, ends.Z);
        int r = thickness / 2, d = checked(2 * r);
        var box = checked(new CellBox(line.X - r, line.Y - r, line.Z - r, line.SizeX + d, line.SizeY + d, line.SizeZ + d));
        _ = checked((long)box.SizeX * box.SizeY * box.SizeZ);
        return box;
    }
}

/// <summary><c>wedge &lt;pattern&gt; [radius] [height] [facing=north|east|south|west] [angle=free|15|30|45|60]</c>: a ramp, low
/// at <c>facing=</c> and full height at the rear (<see cref="Generation.Wedge"/>). With no facing (or <c>me</c>) the low side
/// faces the player: the panel sends the side it resolved from the camera; a typed command uses the player's aim, then where
/// they stand. Sized (<c>radius=</c>) it stands on the area's floor like a column; otherwise it fills the area, and moving the
/// area down (Q + wheel) before placing sinks it into the ground.</summary>
public sealed class WedgeOperation : GenerateOperation
{
    /// <summary>The low side when nothing better is known (no facing, no aim, no position).</summary>
    public const ShaperFace FallbackFacing = ShaperFace.South;

    /// <inheritdoc/>
    public override string Id => "wedge";

    /// <inheritdoc/>
    public override string DisplayName => "Wedge";

    /// <inheritdoc/>
    public override string Usage => "wedge <material or mix> [radius] [height] [facing=north|east|south|west] [angle=free|15|30|45|60]";

    /// <inheritdoc/>
    protected override GenerateKind Kind => GenerateKind.Wedge;

    /// <inheritdoc/>
    protected override KernelCall? Prepare(OperationContext ctx, out OperationOutcome? refusal)
    {
        var facing = ctx.Args.Get(WedgeOptions.Facing);
        if (!WedgeOptions.TryFacing(facing, out _))
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.wedge.bad_facing", facing!.Trim()));
            return null;
        }
        var angle = ctx.Args.Get(WedgeOptions.Angle);
        if (!WedgeOptions.TryAngle(angle, out _))
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.wedge.bad_angle", angle!.Trim()));
            return null;
        }
        return base.Prepare(ctx, out refusal);
    }

    /// <inheritdoc/>
    protected override Generation Shape(OperationContext ctx, CellBox b, bool sized, int radius, int height, int thickness)
    {
        WedgeOptions.TryFacing(ctx.Args.Get(WedgeOptions.Facing), out var low);
        WedgeOptions.TryAngle(ctx.Args.Get(WedgeOptions.Angle), out int degrees);
        int cx = b.X + (b.SizeX - 1) / 2, cz = b.Z + (b.SizeZ - 1) / 2, d = checked(2 * radius + 1);
        var box = sized ? new SCellBox(checked(cx - radius), b.Y, checked(cz - radius), d, height, d) : b.ToCore();
        return Generation.Wedge(box, (low ?? DefaultFacing(ctx, box)).ToCore(), degrees);
    }

    /// <summary>The low side toward the player: from their aim (opposite where they look), else from where they stand, else
    /// <see cref="FallbackFacing"/>.</summary>
    internal static ShaperFace DefaultFacing(OperationContext ctx, SCellBox box)
    {
        if (ctx.Services?.Players is { } players)
        {
            if (players.TryGetAim(ctx.Caller.Player, out _, out var look) && WedgeOptions.FromLook(look.X, look.Z) is { } seen) return seen;
            try
            {
                if (players.TryGetPosition(ctx.Caller.Player, out var at))
                {
                    var cell = ctx.World.CellOf(at);
                    if (WedgeOptions.Toward(cell.X - (box.X + (box.SizeX - 1) / 2.0), cell.Z - (box.Z + (box.SizeZ - 1) / 2.0)) is { } toward) return toward;
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException) { } // the world is off (KilnUnavailableException): fall back
        }
        return FallbackFacing;
    }
}
