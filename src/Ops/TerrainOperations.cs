using System.Globalization;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Server;
using KilnShaper.Protocol;
using Ids = KilnShaper.Panel.ShaperToolIds;
using CoreCell = KilnShaper.Core.Cell;
using CoreClass = KilnShaper.Core.MaterialClass;
using SCellPos = KilnShaper.Core.CellPos;
using SCellVolume = KilnShaper.Core.CellVolume;

namespace KilnShaper.Ops;

/// <summary>Ground for kernels that add terrain (smooth, level, raise): the request's material, else the ground the
/// selection already has most of.</summary>
public static class GroundPattern
{
    /// <summary>The request's pattern when it names one, else null (the kernel then uses <see cref="Dominant"/>).</summary>
    public static ICellPattern? Requested(OperationContext ctx, out string? error)
    {
        error = null;
        if (!ctx.Args.Has(Ids.Pattern) && !ctx.Args.Has(Ids.Material)) return null;
        return KernelArgs.Pattern(ctx, -1, out error);
    }

    /// <summary>The terrain material most of the ground's surface in the volume has: what a player sees and stands on, not the
    /// soil under a thin layer of grass. With no surface in it (deep in the ground), what most cells have; null when there is
    /// no terrain.</summary>
    public static ICellPattern? Dominant(SCellVolume volume)
    {
        Span<int> top = stackalloc int[128], all = stackalloc int[128];
        var cells = volume.Cells;
        int row = volume.Bounds.SizeX, layer = row * volume.Bounds.SizeY;
        for (int i = 0; i < cells.Length; i++)
        {
            if (i % Core.LongWork.Cells == 0) Core.LongWork.Step();
            var c = cells[i];
            if (c.Class != CoreClass.Terrain) continue;
            all[c.Material]++;
            if (i % layer + row < layer && cells[i + row].IsAir) top[c.Material]++;
        }
        int best = Most(top);
        if (best == 0) best = Most(all);
        return best == 0 ? null : new SinglePattern(CoreCell.Of((byte)best));

        static int Most(Span<int> counts)
        {
            int best = 0;
            for (int m = 1; m < 128; m++)
                if (counts[m] > counts[best]) best = m;
            return best;
        }
    }

    /// <summary>Runs <paramref name="kernel"/> with the requested pattern or the dominant ground.</summary>
    public static List<KilnShaper.Core.CellChange> With(ICellPattern? requested, SCellVolume volume,
        Func<ICellPattern, List<KilnShaper.Core.CellChange>> kernel) =>
        kernel(requested ?? Dominant(volume) ?? throw new ArgumentException("This operation requires a terrain pattern."));
}

/// <summary><c>excavate [ground|blocks|all]</c>: empties the selection. Protected objects (altars, occupied chests) refuse
/// it in the request pipeline unless an admin includes them.</summary>
public sealed class ExcavateOperation : KernelOperation
{
    /// <summary>A dig that leaves objects alone (tests).</summary>
    public ExcavateOperation() { }

    /// <summary>The server's Clear: clearing everything removes objects through Kiln.Build.</summary>
    public ExcavateOperation(ShaperServices s) : this(KilnPropWorld.For(s)) { }

    /// <summary>A dig whose "everything" removes <paramref name="objects"/>' objects.</summary>
    public ExcavateOperation(IPropWorld objects) : base(objects) { }

    /// <inheritdoc/>
    public override string Id => "excavate";

    /// <inheritdoc/>
    public override string DisplayName => "Clear";

    /// <inheritdoc/>
    public override string Usage => "excavate [ground|blocks|all] [mask=...] [props=no] [confirm]";

    /// <inheritdoc/>
    /// <remarks>protect-review: core's Excavate empties only selected cells; objects it takes are added to the scope.</remarks>
    protected override bool ChangesOnlySelectedCells => true;

    /// <inheritdoc/>
    /// <remarks>Clearing everything (no mask) empties the selection, so its objects go too (<see cref="AreaObjects"/>);
    /// ground or blocks only leave them.</remarks>
    protected override bool EmptiesArea(OperationContext ctx) =>
        FilterWord(ctx) is "all" or "everything" && KernelArgs.Mask(ctx, out _) is { } mask && ReferenceEquals(mask, CellMask.All);

    private static string FilterWord(OperationContext ctx) =>
        (ctx.Args.Get("filter") ?? AreaObjects.Word(ctx.Args.Positional(0)) ?? "all").ToLowerInvariant();

    /// <inheritdoc/>
    protected override KernelCall? Prepare(OperationContext ctx, out OperationOutcome? refusal)
    {
        refusal = null;
        string word = FilterWord(ctx);
        ExcavationFilter? filter = word switch
        {
            "all" or "everything" => ExcavationFilter.All,
            "ground" or "terrain" => ExcavationFilter.Terrain,
            "blocks" or "building" => ExcavationFilter.Blocks,
            _ => null,
        };
        string? error = null;
        var mask = filter is null ? null : KernelArgs.Mask(ctx, out error);
        if (filter is not { } f || mask is null)
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, filter is null ? ShaperLocale.In(ctx.Language, "ops.excavate.bad_filter") : error ?? OperationText.Usage(this, ctx.Language));
            return null;
        }
        return new KernelCall((v, s) => EditOperations.Excavate(v, s, mask, f)) { Slices = true, Streams = true };
    }
}

/// <summary><c>smooth [strength]</c>: balances supported surfaces within the mask (0.01–1, default 1).
/// Slabs read both endpoints from the same snapshot. New ground takes the material, else the
/// ground that is there most. Buildings stay as they are. With fragments=yes, a repair that keeps the shape: removes only
/// detached near-empty terrain and resets the material left on empty cells (the ground's below them, else none), without
/// smoothing or needing a material.</summary>
public sealed class SmoothOperation : KernelOperation
{
    /// <inheritdoc/>
    public override string Id => "smooth";

    /// <inheritdoc/>
    public override string DisplayName => "Smooth area";

    /// <inheritdoc/>
    /// <remarks><c>fragments=yes</c> is a tool of its own on the card.</remarks>
    public override string NameFor(ShaperRequest request, string? language) =>
        request.Args.GetBool("fragments") ? ShaperLocale.In(language, "panel.fragments.name") : base.NameFor(request, language);

    /// <inheritdoc/>
    public override string Usage => "smooth [strength 0.01-1] [material=...] [fragments=yes]";

    /// <inheritdoc/>
    /// <remarks>protect-review: core's Smooth and RepairGround read neighbours but write only selected cells.</remarks>
    protected override bool ChangesOnlySelectedCells => true;

    /// <inheritdoc/>
    protected override long CountShown(OperationContext ctx, long changed, long visible) => ctx.Args.GetBool("fragments") ? changed : visible;

    /// <inheritdoc/>
    protected override KernelCall? Prepare(OperationContext ctx, out OperationOutcome? refusal)
    {
        refusal = null;
        string? error = null;
        if (ctx.Args.Get("fragments") is { } word && word.ToLowerInvariant() is not
            ("1" or "true" or "on" or "yes" or "0" or "false" or "off" or "no"))
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.smooth.bad_fragments"));
            return null;
        }
        if (ctx.Args.GetBool("fragments"))
        {
            var only = KernelArgs.Mask(ctx, out error);
            if (only is not null)
                return new KernelCall((v, s) => EditOperations.RepairGround(v, s, only)) { Slices = true };
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, error ?? OperationText.Usage(this, ctx.Language));
            return null;
        }
        var mask = KernelArgs.Number(ctx, Ids.Strength, 0, 1, 0.01, 1, out double strength, out error) ? KernelArgs.Mask(ctx, out error) : null;
        var pattern = mask is null ? null : GroundPattern.Requested(ctx, out error);
        if (mask is null || error is not null)
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, error ?? OperationText.Usage(this, ctx.Language));
            return null;
        }
        return new KernelCall((v, s) => GroundPattern.With(pattern, v, p => EditOperations.Smooth(v, s, mask, p, strength))) { Slices = true };
    }
}

/// <summary><c>flatten [height]</c>: levels the ground to a height: <c>y=</c> (a cell height), else <c>height=</c> cells
/// above the selection's bottom (default: half way up).</summary>
public sealed class FlattenOperation : KernelOperation
{
    /// <inheritdoc/>
    public override string Id => "flatten";

    /// <inheritdoc/>
    public override string DisplayName => "Level area";

    /// <inheritdoc/>
    public override string Usage => "flatten [height in cells above the bottom] [y=<cell height>] [strength=0.01-1]";

    /// <inheritdoc/>
    /// <remarks>protect-review: core's Flatten writes only selected cells.</remarks>
    protected override bool ChangesOnlySelectedCells => true;

    /// <inheritdoc/>
    protected override bool ChecksPlan(OperationContext ctx) => MarkedHeights.Given(ctx);

    /// <inheritdoc/>
    protected override KernelCall? Prepare(OperationContext ctx, out OperationOutcome? refusal)
    {
        refusal = null;
        if (ctx.Selection is not { } sel)
        {
            refusal = OperationOutcome.Refused(RefusalCode.NoSelection, ShaperLocale.In(ctx.Language, "ops.kernel.select_first"));
            return null;
        }
        var b = sel.Bounds;
        int target;
        string? error = null;
        if (ctx.Args.Has("y"))
        {
            if (!KernelArgs.Int(ctx, "y", -1, 0, int.MinValue / 2, int.MaxValue / 2, out target, out error)) target = 0;
        }
        else if (KernelArgs.Int(ctx, Ids.Height, 0, (b.SizeY + 1) / 2, 1, int.MaxValue / 2, out int height, out error))
            target = b.Y + Math.Min(height, b.SizeY) - 1;
        else target = 0;
        double strength = 1;
        var mask = error is null && KernelArgs.Number(ctx, Ids.Strength, -1, 1, 0.01, 1, out strength, out error)
            ? KernelArgs.Mask(ctx, out error) : null;
        var pattern = mask is null ? null : GroundPattern.Requested(ctx, out error);
        if (mask is null || error is not null || !MarkedHeights.Read(ctx, out var marked))
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, error ?? OperationText.Usage(this, ctx.Language));
            return null;
        }
        return new KernelCall((v, sl) => GroundPattern.With(pattern, v, p => EditOperations.Flatten(v, sl, mask, p, target, strength,
            marked is { } m ? NearGround.Levelled(v, sl.Bounds, m.Low, m.High, target) : null))) { Slices = true };
    }
}

/// <summary><c>raise [cells]</c> / <c>lower [cells]</c>: moves the ground's top in each column up or down.</summary>
public abstract class RaiseLowerOperation : KernelOperation
{
    /// <summary>+1 raises, -1 lowers.</summary>
    protected abstract int Sign { get; }

    /// <inheritdoc/>
    /// <remarks>protect-review: core's RaiseLower moves each column's top only within selected cells.</remarks>
    protected override bool ChangesOnlySelectedCells => true;

    /// <inheritdoc/>
    protected override bool TakesGround(OperationContext ctx) => Sign < 0;

    /// <inheritdoc/>
    protected override bool ChecksPlan(OperationContext ctx) => MarkedHeights.Given(ctx);

    /// <inheritdoc/>
    protected override KernelCall? Prepare(OperationContext ctx, out OperationOutcome? refusal)
    {
        refusal = null;
        string? error = null;
        var mask = KernelArgs.Int(ctx, Ids.Cells, 0, 1, 1, 256, out int cells, out error) ? KernelArgs.Mask(ctx, out error) : null;
        var pattern = mask is null || Sign < 0 ? null : GroundPattern.Requested(ctx, out error);
        if (mask is null || error is not null || !MarkedHeights.Read(ctx, out var marked))
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, error ?? OperationText.Usage(this, ctx.Language));
            return null;
        }
        int offset = Sign * cells;
        NearGround? Near(SCellVolume v, KilnShaper.Core.Selections.Selection s) => marked is { } m ? NearGround.Moved(v, s.Bounds, m.High) : null;
        // Lowering never adds ground, so it needs no material.
        if (Sign < 0) return new KernelCall((v, s) => EditOperations.RaiseLower(v, s, mask, new SinglePattern(CoreCell.Air), offset, Near(v, s))) { Slices = true };
        return new KernelCall((v, s) => GroundPattern.With(pattern, v, p => EditOperations.RaiseLower(v, s, mask, p, offset, Near(v, s)))) { Slices = true };
    }
}

/// <summary>The heights a card's Raise, Lower and Level were marked at (<see cref="Ids.Marked"/>). A typed command has none and works on
/// its whole area.</summary>
internal static class MarkedHeights
{
    /// <summary>The request says which ground it means. The heights come from the player's game: they pick the cells that change, and
    /// what is checked is those cells, never the heights.</summary>
    public static bool Given(OperationContext ctx) => ctx.Args.Has(Ids.Marked);

    /// <summary>False: the argument is there and isn't two heights.</summary>
    public static bool Read(OperationContext ctx, out (int Low, int High)? marked)
    {
        marked = null;
        if (ctx.Args.Get(Ids.Marked) is not { } text) return true;
        var parts = text.Split(',');
        if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int low) ||
            !int.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int high) || high < low) return false;
        marked = (low, high);
        return true;
    }
}

/// <summary><c>raise [cells]</c>.</summary>
public sealed class RaiseOperation : RaiseLowerOperation
{
    /// <inheritdoc/>
    public override string Id => "raise";

    /// <inheritdoc/>
    public override string DisplayName => "Raise area";

    /// <inheritdoc/>
    public override string Usage => "raise [cells] [material=...]";

    /// <inheritdoc/>
    protected override int Sign => 1;
}

/// <summary><c>lower [cells]</c>.</summary>
public sealed class LowerOperation : RaiseLowerOperation
{
    /// <inheritdoc/>
    public override string Id => "lower";

    /// <inheritdoc/>
    public override string DisplayName => "Lower area";

    /// <inheritdoc/>
    public override string Usage => "lower [cells]";

    /// <inheritdoc/>
    protected override int Sign => -1;
}

/// <summary><c>tapestry &lt;pattern&gt;</c>: recolours ground or blocks (the pattern's kind) without changing their shape;
/// <c>from=</c> limits it to one material.</summary>
public sealed class TapestryOperation : KernelOperation
{
    /// <inheritdoc/>
    public override string Id => "tapestry";

    /// <inheritdoc/>
    public override string DisplayName => "Recolour";

    /// <inheritdoc/>
    public override string Usage => "tapestry <material or mix> [from=<material>]";

    /// <inheritdoc/>
    /// <remarks>protect-review: core's Tapestry repaints only selected cells.</remarks>
    protected override bool ChangesOnlySelectedCells => true;

    /// <inheritdoc/>
    protected override bool TakesGround(OperationContext ctx) => false;

    /// <inheritdoc/>
    protected override KernelCall? Prepare(OperationContext ctx, out OperationOutcome? refusal)
    {
        refusal = null;
        var pattern = KernelArgs.Pattern(ctx, 0, out var error);
        var mask = error is null ? KernelArgs.Mask(ctx, out error) : null;
        string? from = ctx.Args.Get(Ids.From);
        if (mask is not null && from is not null && from != "0")
        {
            var only = KernelArgs.Materials(from, out error, ctx.Language);
            mask = only is null ? null : ReferenceEquals(mask, CellMask.All) ? only : mask.And(only);
        }
        if (pattern is null || mask is null)
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, error ?? OperationText.Usage(this, ctx.Language));
            return null;
        }
        // A mix is judged by all it may give, not by what this seed happens to give first.
        CoreCell[] palette = pattern is WeightedPattern mix ? mix.Palette.Select(c => c.Cell).ToArray() : [pattern.Sample(default)];
        if (palette.Any(c => c.IsAir))
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.tapestry.not_air"));
            return null;
        }
        var cls = palette[0].Class;
        if (palette.Any(c => c.Class != cls))
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.kernel.cant", NameIn(ctx), ShaperLocale.In(ctx.Language, "ops.kernel.why.same_kind")));
            return null;
        }
        return new KernelCall((v, s) => EditOperations.Tapestry(v, s, mask, pattern, cls)) { Slices = true, Streams = true };
    }
}

/// <summary><c>masonry &lt;pattern&gt; [kind]</c>: builds a box or round room shape in the empty cells of the selection:
/// <c>BoxSolid</c>, <c>BoxWalls</c>, <c>BoxFloor</c>, <c>RoundSolid</c>, <c>RoundWalls</c>, <c>RoundFloor</c>.
/// <c>anchor=x,y,z</c> builds it, the size of the selection, with its lowest corner on top of that filled cell instead.</summary>
public sealed class MasonryOperation : KernelOperation
{
    /// <inheritdoc/>
    public override string Id => "masonry";

    /// <inheritdoc/>
    public override string DisplayName => "Masonry";

    /// <inheritdoc/>
    public override string Usage => "masonry <material or mix> [solid|walls|floor|round|roundwalls|roundfloor] [anchor=x,y,z]";

    /// <inheritdoc/>
    /// <remarks>Each kind has a tile of its own ("Solid box", "Round walls").</remarks>
    public override string NameFor(ShaperRequest request, string? language) =>
        Kind(KindWord(request.Args)) is { } kind && Panel.ShapeChoices.All.FirstOrDefault(s => s.Masonry == kind) is { } shape
            ? ShaperLocale.In(language, shape.NameKey) // text-keys: tools.shapes.variants.*
            : base.NameFor(request, language);

    private static string KindWord(ShaperArgs args) => args.Get(Ids.Kind) ?? args.Positional(1) ?? nameof(MasonryKind.BoxSolid);

    /// <inheritdoc/>
    /// <remarks>It builds in empty cells.</remarks>
    protected override bool TakesGround(OperationContext ctx) => false;

    /// <inheritdoc/>
    protected override KernelCall? Prepare(OperationContext ctx, out OperationOutcome? refusal)
    {
        refusal = null;
        var pattern = KernelArgs.Pattern(ctx, 0, out var error);
        var mask = error is null ? KernelArgs.Mask(ctx, out error) : null;
        string word = KindWord(ctx.Args);
        MasonryKind? kind = Kind(word);
        SCellPos? anchor = null;
        if (ctx.Args.Get("anchor") is { } a)
        {
            if (ShaperArgs.TryParseCell(a, out var c)) anchor = new SCellPos(c.X, c.Y, c.Z);
            else error ??= ShaperLocale.In(ctx.Language, "ops.masonry.bad_anchor");
        }
        if (pattern is null || mask is null || kind is not { } k || error is not null)
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, error ?? (kind is null ? ShaperLocale.In(ctx.Language, "ops.masonry.bad_kind", word) : OperationText.Usage(this, ctx.Language)));
            return null;
        }
        return new KernelCall((v, s) => EditOperations.Masonry(v, s, mask, pattern, k, anchor)) { Slices = true };
    }

    /// <remarks>On an anchor it stands beside the selection: read, checked and written there.</remarks>
    protected override Kiln.CellBox PlanBounds(OperationContext ctx, Selections.ISelection selection)
    {
        var b = selection.Bounds;
        return ctx.Args.Get("anchor") is { } a && ShaperArgs.TryParseCell(a, out var c)
            ? new Kiln.CellBox(c.X, checked(c.Y + 1), c.Z, b.SizeX, b.SizeY, b.SizeZ) : b;
    }

    /// <summary>A masonry shape by its name (M2's enum name, any case) or a short word.</summary>
    public static MasonryKind? Kind(string word) => word.ToLowerInvariant() switch
    {
        "solid" or "box" => MasonryKind.BoxSolid,
        "walls" => MasonryKind.BoxWalls,
        "floor" => MasonryKind.BoxFloor,
        "round" or "roundroom" => MasonryKind.RoundSolid,
        _ => Enum.TryParse<MasonryKind>(word, true, out var k) && Enum.IsDefined(k) ? k : null,
    };
}
