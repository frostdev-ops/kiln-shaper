using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using Ids = KilnShaper.Panel.ShaperToolIds;
using SCellBox = KilnShaper.Core.CellBox;
using SCellPos = KilnShaper.Core.CellPos;

namespace KilnShaper.Ops;

/// <summary>Generated shapes (core's <see cref="ShapeOperations.Generate"/>), filled with a pattern and kept inside the
/// selection. With <c>radius=</c> (or <c>size=</c>) the shape is that size around the selection's centre (<c>height=</c>
/// for the tall ones, which stand on the selection's floor); without it, the shape fills the selection.
/// <c>thickness=</c> is the shell of a hollow ball or an arch, and a line's width (a line between the corners of a marked box
/// may reach past the box by it). An arch also takes <see cref="ArchOptions"/>, a line its two ends. Commands:
/// <c>sphere &lt;pattern&gt; [radius]</c>, <c>cyl &lt;pattern&gt; [radius] [height]</c>.</summary>
public abstract class GenerateOperation : KernelOperation
{
    /// <summary>A shape that leaves objects alone.</summary>
    protected GenerateOperation() { }

    /// <summary>A shape that can empty cells, and then takes <paramref name="objects"/>' objects there.</summary>
    protected GenerateOperation(IPropWorld objects) : base(objects) { }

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
    protected override bool TakesGround(OperationContext ctx) => KernelArgs.GivesAir(KernelArgs.Pattern(ctx, 0, out _));

    /// <inheritdoc/>
    protected override KernelCall? Prepare(OperationContext ctx, out OperationOutcome? refusal) =>
        Read(ctx, out refusal) is not { } made ? null
            : new KernelCall((v, s) => ShapeOperations.Generate(v, s, made.Mask, made.Pattern, made.Shape)) { Slices = true, Streams = true };

    /// <summary>What a request asks for.</summary>
    /// <param name="Shape">The shape, in its place.</param>
    /// <param name="Pattern">What it is made of.</param>
    /// <param name="Mask">The cells it may change.</param>
    /// <param name="Sized">Whether it has a size of its own; without one it fills the area.</param>
    protected sealed record Made(Generation Shape, ICellPattern Pattern, CellMask Mask, bool Sized);

    /// <summary>Reads the request; null with <paramref name="refusal"/> when something in it can't be used.</summary>
    protected Made? Read(OperationContext ctx, out OperationOutcome? refusal)
    {
        refusal = null;
        if (Area(ctx) is not { } area)
        {
            refusal = OperationOutcome.Refused(RefusalCode.NoSelection, ShaperLocale.In(ctx.Language, "ops.kernel.select_first"));
            return null;
        }
        var pattern = KernelArgs.Pattern(ctx, 0, out var error);
        var mask = error is null ? KernelArgs.Mask(ctx, out error) : null;
        string radiusKey = ctx.Args.Has(Ids.Radius) ? Ids.Radius : Ids.Size;
        bool sized = ctx.Args.Has(radiusKey) || ctx.Args.Positional(SizeWord(ctx, 1)) is not null;
        int radius = 0, height = 0, thickness = 1;
        if (error is null) KernelArgs.Int(ctx, radiusKey, SizeWord(ctx, 1), 4, 0, MaxRadius, out radius, out error);
        if (error is null) KernelArgs.Int(ctx, Ids.Height, SizeWord(ctx, 2), area.SizeY, 1, int.MaxValue / 2, out height, out error);
        if (error is null) KernelArgs.Int(ctx, Ids.Thickness, -1, 1, 1, KernelArgs.NoMax, out thickness, out error);
        error ??= BadOption(ctx);
        if (pattern is null || mask is null || error is not null)
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, error ?? OperationText.Usage(this, ctx.Language));
            return null;
        }
        try { return new(Shape(ctx, area, sized, radius, height, thickness), pattern, mask, sized); }
        catch (Exception e) when (e is ArgumentException or OverflowException)
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops." + OperationText.KeyOf(Id) + ".doesnt_fit")); // text-keys: ops.*.doesnt_fit
            return null;
        }
    }

    /// <inheritdoc/>
    /// <remarks>A shape with a size of its own can be bigger than the marked area it stands in: the answer says it was cut.
    /// Looked up before the change is made: a cancel after it would lose the answer to a change that stands.</remarks>
    public override async Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        bool cut = await Cut(ctx);
        var done = await base.RunAsync(ctx);
        return done.Ok && cut ? done with { Text = done.Text + " " + ShaperLocale.In(ctx.Language, "ops.kernel.cut_at_edge") } : done;
    }

    private Task<bool> Cut(OperationContext ctx)
    {
        // A thick line runs from corner to corner of its area, so its ends always stand out of it a little.
        if (Kind == GenerateKind.Line || EffectiveSelection(ctx) is not { } area || Read(ctx, out _) is not { Shape: { } shape } made) return Task.FromResult(false);
        var box = shape.Bounds;
        if (box.Intersect(area.Bounds.ToCore()) != box) return Task.FromResult(true); // every side of the box has a cell of the shape
        // Within the bounds, only a round or drawn area can still cut it; a shape without a size of its own fills such an area.
        if (area is CuboidSelection or ShapeArea || !made.Sized) return Task.FromResult(false);
        return ctx.OffTick("shaper.shape.cut", cancel =>
        {
            int passed = 0;
            for (int y = box.Y; y < box.Y + box.SizeY; y++)
            {
                cancel.ThrowIfCancellationRequested();
                for (int z = box.Z; z < box.Z + box.SizeZ; z++, Core.LongWork.Row(ref passed, box.SizeX, cancel, Core.LongWork.SlowCells))
                for (int x = box.X; x < box.X + box.SizeX; x++)
                    if (!area.Contains(new(x, y, z)) && shape.Contains(new(x, y, z))) return true;
            }
            return false;
        });
    }

    /// <summary>The box the shape is made in: the marked area's, or null when nothing is marked.</summary>
    protected virtual CellBox? Area(OperationContext ctx) => ctx.Selection?.Bounds;

    /// <summary>Which typed word is the <paramref name="nth"/> size (1 the radius, 2 the height).</summary>
    protected virtual int SizeWord(OperationContext ctx, int nth) => nth;

    /// <summary>What is wrong with the shape's own options, in the player's language, or null.</summary>
    protected virtual string? BadOption(OperationContext ctx) => null;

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

/// <summary>What an arch takes besides its size. None of them given: across X (east to west), as deep as the area, and what is
/// inside it stays.
/// <list type="bullet">
/// <item><c>facing=</c> is the side its front is on, in the Wedge's words (<see cref="WedgeOptions.TryFacing"/>): <c>north</c> and
/// <c>south</c> stand across X, <c>east</c> and <c>west</c> across Z. <c>me</c>: across the player's view.</item>
/// <item><c>depth=</c> is how many cells it goes in from front to back, in the middle of the area; none: as deep as the area.</item>
/// <item><c>open=1</c> (or <c>yes</c>) empties the space under it: ground, blocks and, by Clear's rules
/// (<see cref="AreaObjects"/>), the objects there; none or <c>0</c> leaves it.</item>
/// </list></summary>
public static class ArchOptions
{
    /// <summary>The request keys.</summary>
    public const string Facing = WedgeOptions.Facing, Depth = "depth", Open = "open";

    /// <summary>Reads <c>open=</c>: none is off. False for a word that is neither yes nor no.</summary>
    public static bool TryOpen(ShaperArgs args, out bool open)
    {
        open = args.GetBool(Open);
        return open || !args.GetBool(Open, fallback: true) || !args.Has(Open);
    }
}

/// <summary><c>arch &lt;pattern&gt; [radius] [height] thickness=...</c>: an arch across X, as deep as the selection, unless
/// <see cref="ArchOptions"/> say otherwise.</summary>
public sealed class ArchOperation : GenerateOperation
{
    /// <summary>An arch that leaves objects alone (tests).</summary>
    public ArchOperation() { }

    /// <summary>The server's arch: opening it removes the objects under it through Kiln.Build.</summary>
    public ArchOperation(ShaperServices s) : this(KilnPropWorld.For(s)) { }

    /// <summary>An arch whose opening takes <paramref name="objects"/>' objects.</summary>
    public ArchOperation(IPropWorld objects) : base(objects) { }

    /// <inheritdoc/>
    public override string Id => "arch";

    /// <inheritdoc/>
    public override string DisplayName => "Arch";

    /// <inheritdoc/>
    public override string Usage => "arch <material or mix> [radius] [height] [thickness=<cells>] [facing=north|east|south|west|me] [depth=<cells>] [open=yes] [props=no] [confirm]";

    /// <inheritdoc/>
    protected override GenerateKind Kind => GenerateKind.Arch;

    /// <inheritdoc/>
    /// <remarks>Only what stands under an arch that opens (<see cref="ObjectArea"/>), and like Clear only without a mask.</remarks>
    protected override bool EmptiesArea(OperationContext ctx) =>
        ArchOptions.TryOpen(ctx.Args, out bool open) && open && KernelArgs.Mask(ctx, out _) is { } mask && ReferenceEquals(mask, CellMask.All);

    /// <inheritdoc/>
    protected override bool TakesGround(OperationContext ctx) => base.TakesGround(ctx) || ArchOptions.TryOpen(ctx.Args, out bool open) && open;

    /// <inheritdoc/>
    protected override ISelection ObjectArea(OperationContext ctx, ISelection selection)
    {
        if (Read(ctx, out _) is not { Shape: { } arch }) return selection;
        var box = arch.Bounds.Intersect(selection.Bounds.ToCore()).ToKiln();
        return new ShapeArea(box, c => arch.Empties(c.ToCore()) && selection.Contains(c), SafeCells.Count(box));
    }

    /// <inheritdoc/>
    /// <remarks>An arch that opens also takes the words about objects (confirm, noprops), wherever they stand.</remarks>
    protected override int SizeWord(OperationContext ctx, int nth)
    {
        if (!ArchOptions.TryOpen(ctx.Args, out bool open) || !open) return nth;
        int at = 1;
        for (int sizes = 0; ctx.Args.Positional(at) is { } word; at++)
            if (AreaObjects.Word(word) is not null && ++sizes == nth) break;
        return at;
    }

    /// <inheritdoc/>
    protected override string? BadOption(OperationContext ctx)
    {
        if (!WedgeOptions.TryFacing(ctx.Args.Get(ArchOptions.Facing), out _))
            return ShaperLocale.In(ctx.Language, "ops.arch.bad_facing", ctx.Args.Get(ArchOptions.Facing)!.Trim());
        if (!ArchOptions.TryOpen(ctx.Args, out _)) return ShaperLocale.In(ctx.Language, "ops.arch.bad_open");
        return KernelArgs.Int(ctx, ArchOptions.Depth, -1, 1, 1, KernelArgs.NoMax, out _, out var error) ? null : error;
    }

    /// <inheritdoc/>
    protected override Generation Shape(OperationContext ctx, CellBox b, bool sized, int radius, int height, int thickness)
    {
        var front = Front(ctx, b);
        bool alongX = front is ShaperFace.East or ShaperFace.West;
        var (acrossFrom, across) = alongX ? (b.Z, b.SizeZ) : (b.X, b.SizeX);
        var (from, deep) = alongX ? (b.X, b.SizeX) : (b.Z, b.SizeZ);
        if (sized)
        {
            acrossFrom = checked(acrossFrom + (across - 1) / 2 - radius);
            across = checked(2 * radius + 1);
        }
        if (ctx.Args.Has(ArchOptions.Depth))
        {
            KernelArgs.Int(ctx, ArchOptions.Depth, -1, 1, 1, KernelArgs.NoMax, out int depth, out _);
            from = checked(from + (deep - 1) / 2 - (depth - 1) / 2);
            deep = depth;
        }
        int high = sized ? height : b.SizeY;
        var box = alongX ? new SCellBox(from, b.Y, acrossFrom, deep, high, across) : new SCellBox(acrossFrom, b.Y, from, across, high, deep);
        return Generation.Arch(box, front.ToCore(), Math.Max(1, thickness), ArchOptions.TryOpen(ctx.Args, out bool open) && open);
    }

    // Worked out once a request: a player who turns round while it runs doesn't turn an arch that was checked already.
    private readonly ConditionalWeakTable<ShaperRequest, StrongBox<ShaperFace>> fronts = new();

    private ShaperFace Front(OperationContext ctx, CellBox b)
    {
        if (!ctx.Args.Has(ArchOptions.Facing)) return ShaperFace.South;
        return WedgeOptions.TryFacing(ctx.Args.Get(ArchOptions.Facing), out var side) && side is { } named ? named
            : fronts.GetValue(ctx.Request, _ => new(WedgeOperation.DefaultFacing(ctx, b.ToCore()))).Value;
    }
}

/// <summary><c>line &lt;pattern&gt; [thickness] [start=x,y,z end=x,y,z]</c>: a thick line from <c>start=</c> to <c>end=</c>, wherever
/// they are; without them from corner 1 to corner 2 of the marked area (else across it).</summary>
public sealed class LineOperation : GenerateOperation
{
    /// <inheritdoc/>
    public override string Id => "line";

    /// <inheritdoc/>
    public override string DisplayName => "Thick line";

    /// <inheritdoc/>
    public override string Usage => "line <material or mix> [thickness=<cells>] [start=x,y,z end=x,y,z]";

    /// <inheritdoc/>
    /// <remarks>A line that says where it runs needs no marked area.</remarks>
    public override OperationTraits TraitsFor(ShaperRequest request) =>
        request.Args.Has(Ids.Start) || request.Args.Has(Ids.End) ? Traits & ~OperationTraits.NeedsSelection : Traits;

    /// <inheritdoc/>
    protected override GenerateKind Kind => GenerateKind.Line;

    /// <inheritdoc/>
    /// <remarks>A marked box only says where the line runs: its corners. The line is as thick as asked all along it, so the
    /// area this change reads, checks, previews and writes is the box around the whole line (a level line between two corners
    /// in one row would otherwise be one cell thick, whatever its thickness). Any other marked shape still cuts the line.
    /// <para>Between two given ends only the line's own cells are checked for bases and protected objects: the box around a long
    /// slanting line is mostly ground it never comes near.</para></remarks>
    protected override ISelection? EffectiveSelection(OperationContext ctx)
    {
        if (Given(ctx) is { } ends)
        {
            if (!KernelArgs.Int(ctx, Ids.Thickness, -1, 1, 1, KernelArgs.NoMax, out int thick, out _)) return null;
            try { return Along(ends, thick, ctx.Grant); }
            catch (OverflowException) { return null; } // Shape refuses it
        }
        if (ctx.Selection is not CuboidSelection area || !KernelArgs.Int(ctx, Ids.Thickness, -1, 1, 1, KernelArgs.NoMax, out int thickness, out _)) return ctx.Selection;
        try { return thickness < 2 ? area : new CuboidSelection(Around(Ends(ctx, area.Bounds), thickness)); }
        catch (OverflowException) { return ctx.Selection; } // Shape refuses it
    }

    /// <inheritdoc/>
    /// <remarks>A line that goes in parts is never planned whole, so its cells are counted for the group's limit before the
    /// first part is written; any other is counted when it is planned.</remarks>
    public override async Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        if (ctx.Grant.MaxCells > 0 && Given(ctx) is not null && EffectiveSelection(ctx) is ShapeArea line && SafeCells.Count(line.Bounds) > KernelStream.PartCells(ctx))
        {
            long cells = await ctx.OffTick("shaper.line.count", line.Count);
            if (cells > ctx.Grant.MaxCells)
                return OperationOutcome.Refused(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "errors.too_many_cells", cells, ctx.Grant.MaxCells));
        }
        return await base.RunAsync(ctx);
    }

    /// <inheritdoc/>
    protected override CellBox? Area(OperationContext ctx) => Given(ctx) is { } ends ? new CellBox(ends.A.X, ends.A.Y, ends.A.Z, 1, 1, 1) : base.Area(ctx);

    /// <inheritdoc/>
    protected override string? BadOption(OperationContext ctx) =>
        (ctx.Args.Has(Ids.Start) || ctx.Args.Has(Ids.End)) && Given(ctx) is null ? ShaperLocale.In(ctx.Language, "ops.line.bad_ends") : null;

    /// <inheritdoc/>
    protected override Generation Shape(OperationContext ctx, CellBox b, bool sized, int radius, int height, int thickness)
    {
        var given = Given(ctx);
        var ends = given ?? Ends(ctx, b);
        if (given is not null || ctx.Selection is CuboidSelection) _ = Around(ends, thickness);
        return Between(ends, thickness);
    }

    private static Generation Between((CellPos A, CellPos Z) ends, int thickness) =>
        Generation.Line(new SCellPos(ends.A.X, ends.A.Y, ends.A.Z), new SCellPos(ends.Z.X, ends.Z.Y, ends.Z.Z), Math.Max(1, thickness));

    // start= and end=, when both are there and are cells.
    private static (CellPos A, CellPos Z)? Given(OperationContext ctx) =>
        ctx.Args.GetCell(Ids.Start) is { } a && ctx.Args.GetCell(Ids.End) is { } z ? (a, z) : null;

    // The line's own cells. How many is about its length times its cross-section; RunAsync counts them.
    // Planning looks through the whole box, so in a group with a size limit a far too big one counts in full.
    private static ShapeArea Along((CellPos A, CellPos Z) ends, int thickness, ShaperGrant grant)
    {
        var box = Around(ends, thickness);
        double x = (double)ends.Z.X - ends.A.X, y = (double)ends.Z.Y - ends.A.Y, z = (double)ends.Z.Z - ends.A.Z;
        double cells = (Math.Sqrt(x * x + y * y + z * z) + 1) * Math.Max(1, Math.PI / 4 * thickness * thickness);
        var line = Between(ends, thickness);
        long all = SafeCells.Count(box);
        return new(box, p => line.Contains(new(p.X, p.Y, p.Z)), SelectionLimits.TooManyToScan(all, grant) ? all : (long)Math.Min(cells, all));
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
        var line = BoxMath.Between(ends.A, ends.Z);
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
