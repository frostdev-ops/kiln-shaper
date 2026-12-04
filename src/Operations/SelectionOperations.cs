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
/// (keeping its bounds); a request carrying a whole selection (the panel) sets it.</summary>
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
    public override string Usage => "sel [clear|box|sphere|cylinder|outline]";

    /// <inheritdoc/>
    public override Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        if (ctx.Request.Selection is not null && ctx.Selection is { } given)
        {
            ctx.State.SetSelection(given);
            return Done(ShaperText.Selection(given, ctx.World.CellSize) + ShaperText.OverLimit(given, ctx.Grant));
        }
        string? word = ctx.Args.NamedOr("shape", 0)?.ToLowerInvariant();
        switch (word)
        {
            case null:
                return Done(ShaperText.Selection(ctx.State.Selection, ctx.World.CellSize));
            case "clear" or "none" or "off":
                ctx.State.ClearSelection();
                return Done("Selection cleared.");
        }
        SelectionShape? shape = word switch
        {
            "box" or "cuboid" or "cube" => SelectionShape.Cuboid,
            "sphere" or "ellipsoid" or "ball" => SelectionShape.Ellipsoid,
            "cyl" or "cylinder" => SelectionShape.Cylinder,
            "outline" or "poly" or "polygon" => SelectionShape.PolygonPrism,
            _ => null,
        };
        if (shape is null) return No(RefusalCode.BadArguments, "Pick a shape: box, sphere, cylinder or outline. Or say clear.");
        if (!SelectionFactory.Supports(shape.Value))
            return No(RefusalCode.NotReady, $"{SelectionFactory.Describe(shape.Value)} selections aren't ready yet.");
        ctx.State.Shape = shape.Value;
        if (ctx.State.Selection is not { } current)
            return Done($"New selections will be a {SelectionFactory.Describe(shape.Value).ToLowerInvariant()}. Set two corners.");
        var b = current.Bounds;
        IReadOnlyList<(int X, int Z)> outline = shape == SelectionShape.PolygonPrism
            ? [(b.X, b.Z), (b.X + b.SizeX - 1, b.Z), (b.X + b.SizeX - 1, b.Z + b.SizeZ - 1), (b.X, b.Z + b.SizeZ - 1)]
            : [];
        var made = SelectionFactory.TryCreate(new SelectionWire(shape.Value, b, 1, outline), out var why);
        if (made is null) return No(RefusalCode.BadArguments, why);
        ctx.State.SetSelection(made);
        return Done(ShaperText.Selection(made, ctx.World.CellSize));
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
        catch (OverflowException) { return No(RefusalCode.BadArguments, "That goes past the edge of the world."); }
        catch (ArgumentException) { return No(RefusalCode.BadArguments, "That goes past the edge of the world."); }
        ctx.State.SetSelection(changed);
        return Done($"{Said(all ? null : face, n)} {ShaperText.Selection(changed, ctx.World.CellSize)}{ShaperText.OverLimit(changed, ctx.Grant)}");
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
