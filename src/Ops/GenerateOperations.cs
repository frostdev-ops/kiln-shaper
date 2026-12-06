using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Core.Ops;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using Ids = KilnShaper.Panel.ShaperToolIds;
using SCellBox = KilnShaper.Core.CellBox;
using SCellPos = KilnShaper.Core.CellPos;

namespace KilnShaper.Ops;

/// <summary>Generated shapes (core's <see cref="ShapeOperations.Generate"/>), filled with a pattern and kept inside the
/// selection. With <c>radius=</c> (or <c>size=</c>) the shape is that size around the selection's centre (<c>height=</c>
/// for the tall ones, which stand on the selection's floor); without it, the shape fills the selection.
/// <c>thickness=</c> is the shell of a hollow ball or an arch, and a line's width. Commands:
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
    public override string DisplayName => "Round column";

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
    protected override Generation Shape(OperationContext ctx, CellBox b, bool sized, int radius, int height, int thickness)
    {
        var a = ctx.State.Pos1 is { } p1 && b.Contains(p1) ? p1 : new CellPos(b.X, b.Y, b.Z);
        var z = ctx.State.Pos2 is { } p2 && b.Contains(p2) ? p2 : new CellPos(b.X + b.SizeX - 1, b.Y + b.SizeY - 1, b.Z + b.SizeZ - 1);
        return Generation.Line(new SCellPos(a.X, a.Y, a.Z), new SCellPos(z.X, z.Y, z.Z), Math.Max(1, thickness));
    }
}
