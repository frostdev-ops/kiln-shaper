using Kiln;
using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.Operations;

/// <summary>Sets a corner: the cell the request names, else the cell the player stands in.</summary>
public abstract class CornerOperation : ShaperOperation
{
    /// <summary>1 or 2.</summary>
    protected abstract int Corner { get; }

    /// <inheritdoc/>
    public override ShaperTabs Tab => ShaperTabs.Select;

    /// <inheritdoc/>
    public override OperationTraits Traits => OperationTraits.Free;

    /// <inheritdoc/>
    public override string Usage => $"pos{Corner} [x y z]";

    /// <inheritdoc/>
    public override Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        var cell = OperationArgs.Cell(ctx.Args, out bool bad);
        if (bad) return No(RefusalCode.BadArguments, "Give the corner as three whole numbers: x y z.");
        if (cell is null)
        {
            if (!ctx.World.Available) return No(RefusalCode.Unavailable, ctx.World.WhyUnavailable);
            if (ctx.Services?.Players is not { } players || !players.TryGetPosition(ctx.Caller.Player, out var where))
                return No(RefusalCode.BadArguments, "Stand in the world, or give the corner as x y z.");
            cell = ctx.World.CellOf(where);
        }
        if (Corner == 1) ctx.State.SetPos1(cell.Value);
        else ctx.State.SetPos2(cell.Value);
        var sel = ctx.State.Selection;
        string text = $"Corner {Corner} set at {ShaperText.Cell(cell.Value)}.";
        if (ctx.State.Pos1 is not null && ctx.State.Pos2 is not null)
            text += " " + ShaperText.Selection(sel, ctx.World.CellSize) + ShaperText.OverLimit(sel, ctx.Grant);
        return Done(text);
    }
}

/// <summary><c>pos1</c>: the first corner.</summary>
public sealed class Pos1Operation : CornerOperation
{
    /// <inheritdoc/>
    public override string Id => "pos1";

    /// <inheritdoc/>
    public override string DisplayName => "Corner 1";

    /// <inheritdoc/>
    protected override int Corner => 1;
}

/// <summary><c>pos2</c>: the second corner.</summary>
public sealed class Pos2Operation : CornerOperation
{
    /// <inheritdoc/>
    public override string Id => "pos2";

    /// <inheritdoc/>
    public override string DisplayName => "Corner 2";

    /// <inheritdoc/>
    protected override int Corner => 2;
}

/// <summary><c>sel</c>: shows the selection; <c>sel clear</c>; <c>sel box|sphere|cylinder|outline</c> changes its shape
/// (keeping its bounds); <c>sel curve [round|flat]</c> (s7-curve) turns on Curve mode, where clicks add points; a request
/// carrying a whole selection (the panel, a swept free curve) sets it. A shape change also goes to the player's client
/// (<see cref="ClientCommand"/>), which arms or puts away the curve's clicks.</summary>
public sealed class SelOperation : ShaperOperation
{
    /// <inheritdoc/>
    public override string Id => "sel";

    /// <inheritdoc/>
    public override string DisplayName => "Selection";

    /// <inheritdoc/>
    public override ShaperTabs Tab => ShaperTabs.Select;

    /// <inheritdoc/>
    public override OperationTraits Traits => OperationTraits.Free;

    /// <inheritdoc/>
    public override string Usage => "sel [clear|box|sphere|cylinder|outline|curve [round|flat]]";

    /// <summary>The shape words <c>sel</c> knows (Tab offers them).</summary>
    public static IReadOnlyList<string> Words { get; } = ["clear", "box", "sphere", "cylinder", "outline", "curve"];

    /// <inheritdoc/>
    public override Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        if (ctx.Request.Selection is not null && ctx.Selection is { } given)
        {
            // perf-mod: the player's selection at once (in the order asked), its cells counted off the tick. A new shape takes
            // from the read budget first (box-cap review).
            if (ctx.ChargeCount(given) is { } busy) return No(RefusalCode.RateLimited, busy);
            ctx.State.SetSelection(given);
            if (CurveSelections.Of(given) is { } curve)
            {
                ctx.State.Shape = SelectionShape.Curve;
                CurveSettings.Of(curve).Keep(ctx.State);
                return Counted(ctx, given, s => OperationOutcome.Done(
                    $"Curve: {CurveSelections.Describe(curve, s.CellCount, ctx.World.CellSize)}.{ShaperText.OverLimit(s, ctx.Grant)}"));
            }
            return Counted(ctx, given, s => OperationOutcome.Done(ShaperText.Selection(s, ctx.World.CellSize) + ShaperText.OverLimit(s, ctx.Grant)));
        }
        string? word = ctx.Args.NamedOr("shape", 0)?.ToLowerInvariant();
        switch (word)
        {
            case null when ctx.State.Selection is { } held:
                return Counted(ctx, held, s => OperationOutcome.Done(ShaperText.Selection(s, ctx.World.CellSize)));
            case null:
                return Done(ShaperText.Selection(null, ctx.World.CellSize));
            case "clear" or "none" or "off":
                ctx.State.ClearSelection();
                return Done("Selection cleared.");
            case "curve" or "curves" or "path":
                return CurveMode(ctx);
        }
        SelectionShape? shape = word switch
        {
            "box" or "cuboid" or "cube" => SelectionShape.Cuboid,
            "sphere" or "ellipsoid" or "ball" => SelectionShape.Ellipsoid,
            "cyl" or "cylinder" => SelectionShape.Cylinder,
            "outline" or "poly" or "polygon" => SelectionShape.PolygonPrism,
            _ => null,
        };
        if (shape is null) return No(RefusalCode.BadArguments, "Pick a shape: box, sphere, cylinder, outline or curve. Or say clear.");
        if (!SelectionFactory.Supports(shape.Value))
            return No(RefusalCode.NotReady, $"{SelectionFactory.Describe(shape.Value)} selections aren't ready yet.");
        // s7-curve: shape changes go on to the player's client too, which leaves curve mode for any other shape.
        if (ctx.State.Selection is not { } current)
        {
            ctx.State.Shape = shape.Value;
            return Task.FromResult(ClientCommand.Forward(ctx, $"New selections will be a {SelectionFactory.Describe(shape.Value).ToLowerInvariant()}. Set two corners."));
        }
        var b = current.Bounds;
        IReadOnlyList<(int X, int Z)> outline = shape == SelectionShape.PolygonPrism
            ? [(b.X, b.Z), (b.X + b.SizeX - 1, b.Z), (b.X + b.SizeX - 1, b.Z + b.SizeZ - 1), (b.X, b.Z + b.SizeZ - 1)]
            : [];
        // box-cap: a shape over a big box is refused before anything counts it; the held selection and shape stay.
        var made = SelectionFactory.TryCreate(new SelectionWire(shape.Value, b, 1, outline), out var why, out bool spread);
        if (made is null) return No(spread ? RefusalCode.TooLarge : RefusalCode.BadArguments, why);
        if (SelectionLimits.TooBig(made, ctx.Grant) is { } tooBig) return No(RefusalCode.TooLarge, tooBig);
        if (ctx.ChargeCount(made) is { } spent) return No(RefusalCode.RateLimited, spent);
        ctx.State.Shape = shape.Value;
        ctx.State.SetSelection(made);
        return Counted(ctx, made, s => ClientCommand.Forward(ctx, ShaperText.Selection(s, ctx.World.CellSize)));
    }

    /// <summary>perf-mod: the answer once the new selection's cells are counted off the tick (it is the player's selection
    /// at once, so a quick next action still builds on it).</summary>
    internal static async Task<OperationOutcome> Counted(OperationContext ctx, ISelection made, Func<ISelection, OperationOutcome> answer) =>
        answer(await ctx.Counted(made));

    // sel curve [round|flat]: Curve mode. The held selection stays until the first point replaces it; a held curve takes the
    // section asked for.
    private static Task<OperationOutcome> CurveMode(OperationContext ctx)
    {
        if (!SelectionFactory.Supports(SelectionShape.Curve)) return No(RefusalCode.NotReady, "Curve selections aren't ready yet.");
        var settings = CurveSettings.Of(ctx.State);
        if (ctx.Args.NamedOr("section", 1) is { } word)
        {
            if (CurveSelections.Section(word) is not { } section) return No(RefusalCode.BadArguments, "Pick round (a tube) or flat (a road or wall).");
            settings = settings with { Section = section };
        }
        ctx.State.Shape = SelectionShape.Curve;
        settings.Keep(ctx.State);
        if (CurveSelections.Held(ctx.State) is { } held)
        {
            var curve = held.Section == settings.Section ? held : held.With(section: settings.Section);
            ISelection made = ReferenceEquals(curve, held) ? ctx.State.Selection! : Adapters.CoreSelection.FromCurve(curve);
            if (ctx.ChargeCount(made) is { } busy) return No(RefusalCode.RateLimited, busy);
            if (!ReferenceEquals(curve, held)) ctx.State.SetSelection(made);
            return Counted(ctx, made, s => ClientCommand.Forward(ctx,
                $"Curve: {CurveSelections.Describe(curve, s.CellCount, ctx.World.CellSize)}.{ShaperText.OverLimit(s, ctx.Grant)}"));
        }
        return Task.FromResult(ClientCommand.Forward(ctx,
            $"Curve mode ({CurveSelections.Thickness(settings, ctx.World.CellSize)}): left click adds a point where you aim, or hold and sweep to draw. Right click moves the nearest point. //curve has the rest."));
    }
}

/// <summary>Grows, shrinks or moves the selection by whole cells in one direction (the one named, else the one the player
/// looks at) or on all sides.</summary>
public abstract class ResizeOperation : ShaperOperation
{
    /// <inheritdoc/>
    public override ShaperTabs Tab => ShaperTabs.Select;

    /// <inheritdoc/>
    public override OperationTraits Traits => OperationTraits.Free | OperationTraits.NeedsSelection;

    /// <summary>Whether "all" works (grow and shrink; not move).</summary>
    protected virtual bool AllowsAll => true;

    /// <summary>The changed selection.</summary>
    protected abstract ISelection Change(ISelection s, ShaperFace? face, int cells);

    /// <summary>The result's first words ("Grew the selection 5 cells up.").</summary>
    protected abstract string Said(ShaperFace? face, int cells);

    /// <inheritdoc/>
    public override Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        if (ctx.State.Selection is not { } s) return No(RefusalCode.NoSelection, "Select an area first.");
        if (!OperationArgs.Count(ctx.Args, "cells", 0, 1, -100_000, 100_000, out int n))
            return No(RefusalCode.BadArguments, "Give how many cells as a whole number.");
        var face = OperationArgs.Direction(ctx, 1, out bool all, out bool bad);
        if (bad) return No(RefusalCode.BadArguments, "Say which way: up, down, north, south, east, west" + (AllowsAll ? " or all." : "."));
        if (all && !AllowsAll) return No(RefusalCode.BadArguments, "Say one way: up, down, north, south, east or west.");
        if (!all && face is null) return No(RefusalCode.BadArguments, "Say which way: up, down, north, south, east or west.");
        ISelection changed;
        try { changed = Change(s, all ? null : face, n); }
        catch (SelectionTooLargeException) { return No(RefusalCode.TooLarge, SelectionLimits.TooSpread(s.Shape)); }
        catch (OverflowException) { return No(RefusalCode.BadArguments, "That goes past the edge of the world."); }
        catch (ArgumentException) { return No(RefusalCode.BadArguments, "That goes past the edge of the world."); }
        // box-cap: checked before the reply counts it.
        if (SelectionLimits.TooBig(changed, ctx.Grant) is { } tooBig) return No(RefusalCode.TooLarge, tooBig);
        if (ctx.ChargeCount(changed) is { } busy) return No(RefusalCode.RateLimited, busy);
        ctx.State.SetSelection(changed);
        return SelOperation.Counted(ctx, changed, c =>
            OperationOutcome.Done($"{Said(all ? null : face, n)} {ShaperText.Selection(c, ctx.World.CellSize)}{ShaperText.OverLimit(c, ctx.Grant)}"));
    }

    /// <summary>"5 cells up" / "1 cell on all sides".</summary>
    protected static string Cells(ShaperFace? face, int n) =>
        $"{Math.Abs(n)} cell{(Math.Abs(n) == 1 ? "" : "s")} {(face is { } f ? ShaperText.Face(f) : "on all sides")}";
}

/// <summary><c>expand</c>: grows the selection.</summary>
public sealed class ExpandOperation : ResizeOperation
{
    /// <inheritdoc/>
    public override string Id => "expand";

    /// <inheritdoc/>
    public override string DisplayName => "Grow selection";

    /// <inheritdoc/>
    public override string Usage => "expand <cells> [up|down|north|south|east|west|all]";

    /// <inheritdoc/>
    protected override ISelection Change(ISelection s, ShaperFace? face, int cells) =>
        face is { } f ? s.Resize(f, cells) : s.ExpandAll(cells);

    /// <inheritdoc/>
    protected override string Said(ShaperFace? face, int cells) =>
        (cells >= 0 ? "Grew the selection " : "Shrank the selection ") + Cells(face, cells) + ".";
}

/// <summary><c>contract</c>: shrinks the selection (never past one cell).</summary>
public sealed class ContractOperation : ResizeOperation
{
    /// <inheritdoc/>
    public override string Id => "contract";

    /// <inheritdoc/>
    public override string DisplayName => "Shrink selection";

    /// <inheritdoc/>
    public override string Usage => "contract <cells> [up|down|north|south|east|west|all]";

    /// <inheritdoc/>
    protected override ISelection Change(ISelection s, ShaperFace? face, int cells) =>
        face is { } f ? s.Resize(f, -cells) : s.ExpandAll(-cells);

    /// <inheritdoc/>
    protected override string Said(ShaperFace? face, int cells) =>
        (cells >= 0 ? "Shrank the selection " : "Grew the selection ") + Cells(face, cells) + ".";
}

/// <summary><c>shift</c>: moves the selection (not what is in it).</summary>
public sealed class ShiftOperation : ResizeOperation
{
    /// <inheritdoc/>
    public override string Id => "shift";

    /// <inheritdoc/>
    public override string DisplayName => "Move selection";

    /// <inheritdoc/>
    public override string Usage => "shift <cells> [up|down|north|south|east|west]";

    /// <inheritdoc/>
    protected override bool AllowsAll => false;

    /// <inheritdoc/>
    protected override ISelection Change(ISelection s, ShaperFace? face, int cells) => s.Shift(face!.Value, cells);

    /// <inheritdoc/>
    protected override string Said(ShaperFace? face, int cells) =>
        $"Moved the selection {Cells(cells < 0 && face is { } f ? f.Opposite() : face, cells)}.";
}
