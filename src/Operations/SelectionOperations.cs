using Kiln;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using CoreCurve = KilnShaper.Core.Selections.Curve;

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
    public override string Usage => $"pos{Corner} [x y z in cells | x=<metres> y=<metres> z=<metres>]";

    /// <inheritdoc/>
    public override Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        var state = ctx.State;
        // An outline is drawn point by point: corner 1 adds a point where a left click would, corner 2 finishes it, as a
        // right click does (the same for clicks and typed commands; finishing needs no cell).
        if (state.Area == AreaForm.Outline && Corner == 2) return PolygonOperation.Finish(ctx);
        var cell = OperationArgs.Cell(ctx, out bool bad);
        if (bad) return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.pos.bad_cell"));
        if (cell is null)
        {
            if (!ctx.World.Available) return No(RefusalCode.Unavailable, ctx.World.WhyUnavailableIn(ctx.Language));
            if (ctx.Services?.Players is not { } players || !players.TryGetPosition(ctx.Caller.Player, out var where))
                return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.pos.no_position"));
            cell = ctx.World.CellOf(where);
        }
        if (state.Area == AreaForm.Outline) return PolygonOperation.Add(ctx, cell.Value);
        var area = state.Area;
        bool startsOver = false;
        var (p1, p2) = state.CornersAfter(Corner, cell.Value);
        if (OperationArgs.Clicked(ctx)) (p1, p2, startsOver) = state.CornersAfterClick(Corner, cell.Value, ctx.World.CellSize);
        string set = SetText(ctx.Language, area, Corner, cell.Value);
        if (p1 is not { } a || p2 is not { } b)
        {
            state.SetCorners(p1, p2, null);
            if (startsOver) set = ShaperLocale.In(ctx.Language, "ops.pos.far");
            // A box's next step is the one everyone knows; the other shapes say theirs.
            return Done(!startsOver && area == AreaForm.Box ? set : set + " " + ShaperLocale.In(ctx.Language, NextStepKey(area, Corner))); // text-keys: ops.pos.next.*
        }
        // The chosen shape between the corners, with the sel path's checks; a box when it can't be made (and why).
        CuboidSelection box;
        try { box = CuboidSelection.Between(a, b); }
        catch (OverflowException) { return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.resize.past_edge")); }
        if (area is AreaForm.Box || !AreaShapes.FromCorners(area))
        {
            state.SetCorners(a, b, box);
            return Done(set + " " + ShaperText.Selection(ctx.Language, box, ctx.World.CellSize) + ShaperText.OverLimit(ctx.Language, box, ctx.Grant));
        }
        ISelection? made = null;
        string why;
        try
        {
            var wire = AreaShapes.CornerWire(area, a, b);
            // An oval or column 2 cells across holds no cells (core's shapes pass through the outer cells' centres).
            if (AreaShapes.HoldsNoCells(wire)) why = ShaperLocale.In(ctx.Language, "ops.sel.no_cells");
            else made = SelectionFactory.TryCreate(wire, out why, out _, ctx.Language);
        }
        catch (OverflowException) { why = ShaperLocale.In(ctx.Language, "ops.resize.past_edge"); }
        if (made is not null && SelectionLimits.TooBig(made, ctx.Grant, ctx.Language) is { } tooBig) { why = tooBig; made = null; }
        if (made is not null && ctx.ChargeCount(made) is { } busy) { why = busy; made = null; }
        if (made is null)
        {
            state.SetCorners(a, b, box);
            return Done(set + " " + ShaperLocale.In(ctx.Language, "ops.pos.made_box", AreaShapes.WordIn(ctx.Language, area), why) + " " +
                ShaperText.Selection(ctx.Language, box, ctx.World.CellSize) + ShaperText.OverLimit(ctx.Language, box, ctx.Grant));
        }
        state.SetCorners(a, b, made);
        return SelOperation.Counted(ctx, made, s => OperationOutcome.Done(set + " " + ShaperText.Selection(ctx.Language, s, ctx.World.CellSize) +
            ShaperText.OverLimit(ctx.Language, s, ctx.Grant)));
    }

    // "Corner 1 set at x, y, z." / "Centre set at …" / "Edge set at …".
    private static string SetText(string? language, AreaForm area, int corner, CellPos cell) => area == AreaForm.Sphere
        ? ShaperLocale.In(language, corner == 1 ? "ops.pos.centre_set" : "ops.pos.edge_set", ShaperText.Cell(cell)) // text-keys: ops.pos.centre_set, ops.pos.edge_set
        : ShaperLocale.In(language, "ops.pos.set", corner, ShaperText.Cell(cell));

    // What the other click does, with one corner set.
    private static string NextStepKey(AreaForm area, int corner) => area == AreaForm.Sphere
        ? corner == 1 ? "ops.pos.next.edge" : "ops.pos.next.centre"
        : corner == 1 ? "ops.pos.next.corner2" : "ops.pos.next.corner1";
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
    public override string DisplayName => "Mark area";

    /// <inheritdoc/>
    public override ShaperTabs Tab => ShaperTabs.Select;

    /// <inheritdoc/>
    public override OperationTraits Traits => OperationTraits.Free;

    /// <inheritdoc/>
    public override string Usage => "sel [clear|box|sphere|ellipsoid|cylinder|outline|curve [round|flat]] [keep]";

    /// <summary>The shape words <c>sel</c> knows (Tab offers them).</summary>
    public static IReadOnlyList<string> Words { get; } = ["clear", "box", "sphere", "ellipsoid", "cylinder", "outline", "curve"];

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
                    ShaperLocale.In(ctx.Language, "ops.sel.curve", CurveSelections.Describe(curve, s.KnownCells(), ctx.World.CellSize, ctx.Language)) + ShaperText.OverLimit(ctx.Language, s, ctx.Grant)));
            }
            return Counted(ctx, given, s => OperationOutcome.Done(ShaperText.Selection(ctx.Language, s, ctx.World.CellSize) + ShaperText.OverLimit(ctx.Language, s, ctx.Grant)));
        }
        string? word = ctx.Args.NamedOr("shape", 0)?.ToLowerInvariant();
        switch (word)
        {
            case null when ctx.State.Selection is { } held:
                return Counted(ctx, held, s => OperationOutcome.Done(ShaperText.Selection(ctx.Language, s, ctx.World.CellSize) + ShaperText.PasteSpot(ctx, s)));
            case null:
                return Done(ShaperText.Selection(ctx.Language, null, ctx.World.CellSize));
            case "clear" or "none" or "off":
            {
                // An outline being drawn goes too; its points leave the player's ghost (an outline answer: curve mode's
                // client feature, which takes every sel, never sees it).
                bool drawing = OutlineDraft.Open(ctx.State) is not null;
                ctx.State.ClearSelection();
                OutlineDraft.Close(ctx.State);
                string cleared = ShaperLocale.In(ctx.Language, "ops.sel.cleared");
                return drawing ? Task.FromResult(PolygonOperation.Answer(ctx, cleared, [], false, ctx.State.Revision)) : Done(cleared);
            }
            case "curve" or "curves" or "path":
                return CurveMode(ctx);
        }
        var area = AreaShapes.Parse(word);
        if (area is not { } shape) return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.sel.pick_shape"));
        var wireShape = AreaShapes.SelectionOf(shape);
        if (!SelectionFactory.Supports(wireShape))
            return No(RefusalCode.NotReady, ShaperLocale.In(ctx.Language, "ops.sel.shape_not_ready", ShaperText.ShapeName(ctx.Language, wireShape)));
        var state = ctx.State;
        // s7-curve: shape changes go on to the player's client too (it shows the shape's ghost, arms the outline tool, leaves
        // curve mode). An outline is drawn point by point: the held area stays until the first point replaces it.
        bool keep = Keep(ctx.Args);
        if (shape == AreaForm.Outline || keep || state.Selection is null)
        {
            Choose(state, shape);
            // The held area stays: its corners become that shape's (a sphere's centre and edge, or none), as the client shows them.
            state.FitCorners();
            return Task.FromResult(ClientCommand.Forward(ctx, ShaperLocale.In(ctx.Language, "ops.sel.next." + AreaShapes.Word(shape)))); // text-keys: ops.sel.next.*
        }
        // Picking a shape with an area held turns that area into it (its bounds; a sphere is the largest that fits in them).
        var current = state.Selection;
        var b = current.Bounds;
        SelectionWire wire;
        (CellPos? Pos1, CellPos? Pos2)? corners = null;
        try
        {
            if (shape == AreaForm.Sphere)
            {
                var (centre, edge) = AreaShapes.SphereIn(b);
                wire = AreaShapes.CornerWire(shape, centre, edge);
                corners = (centre, edge);
            }
            else wire = new SelectionWire(wireShape, b, 1, []);
        }
        catch (OverflowException) { return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.resize.past_edge")); }
        if (AreaShapes.HoldsNoCells(wire)) return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.sel.no_cells"));
        // box-cap: a shape over a big box is refused before anything counts it; the held selection and shape stay.
        var made = SelectionFactory.TryCreate(wire, out var why, out bool spread, ctx.Language);
        if (made is null) return No(spread ? RefusalCode.TooLarge : RefusalCode.BadArguments, why);
        if (SelectionLimits.TooBig(made, ctx.Grant, ctx.Language) is { } tooBig) return No(RefusalCode.TooLarge, tooBig);
        if (ctx.ChargeCount(made) is { } spent) return No(RefusalCode.RateLimited, spent);
        Choose(state, shape);
        state.SetSelection(made, corners);
        return Counted(ctx, made, s => ClientCommand.Forward(ctx, ShaperLocale.In(ctx.Language, "ops.sel.converted",
            AreaShapes.WordIn(ctx.Language, shape), ShaperText.Selection(ctx.Language, s, ctx.World.CellSize)) + ShaperText.OverLimit(ctx.Language, s, ctx.Grant)));
    }

    // A newly chosen shape: an outline being drawn is finished when another shape is picked (and a new one starts at the first
    // point when the outline is picked again).
    private static void Choose(Server.PlayerShaperState state, AreaForm shape)
    {
        OutlineDraft.Close(state);
        state.Area = shape;
    }

    /// <summary><c>sel &lt;shape&gt; keep</c>: only the next areas take the shape; the held area stays as it is (Esc leaving the
    /// outline tool).</summary>
    internal static bool Keep(ShaperArgs args) =>
        args.GetBool("keep") || string.Equals(args.Positional(1), "keep", StringComparison.OrdinalIgnoreCase);

    /// <summary>perf-mod: the answer once the new selection's cells are counted off the tick (it is the player's selection
    /// at once, so a quick next action still builds on it). When they aren't counted (the player stopped it, marked another area
    /// meanwhile, or this one goes past the edge of the world), it stays marked and the answer says so; what needs the number next
    /// counts it.</summary>
    internal static async Task<OperationOutcome> Counted(OperationContext ctx, ISelection made, Func<ISelection, OperationOutcome> answer)
    {
        try { await ctx.Counted(made, whileMarked: true); }
        catch (OperationCanceledException) { }
        var said = answer(made);
        return made.CellCountKnown || !ctx.PastTheEdge(made) ? said
            : said with { Text = said.Text + " " + ShaperLocale.In(ctx.Language, "errors.past_the_edge") };
    }

    // sel curve [round|flat]: Curve mode. The held selection stays until the first point replaces it; a held curve takes the
    // section asked for.
    private static Task<OperationOutcome> CurveMode(OperationContext ctx)
    {
        if (!SelectionFactory.Supports(SelectionShape.Curve))
            return No(RefusalCode.NotReady, ShaperLocale.In(ctx.Language, "ops.sel.shape_not_ready", ShaperText.ShapeName(ctx.Language, SelectionShape.Curve)));
        var settings = CurveSettings.Of(ctx.State);
        if (ctx.Args.NamedOr("section", 1) is { } word)
        {
            if (CurveSelections.Section(word) is not { } section) return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.sel.pick_section"));
            settings = settings with { Section = section };
        }
        ctx.State.Shape = SelectionShape.Curve;
        // Another shape picked: an outline being drawn is finished, as Choose does.
        OutlineDraft.Close(ctx.State);
        settings.Keep(ctx.State);
        if (CurveSelections.Held(ctx.State) is { } held)
        {
            CoreCurve curve;
            try { curve = held.Section == settings.Section ? held : held.With(section: settings.Section); }
            catch (Exception e) when (e is ArgumentException or OverflowException)
            {
                return No(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "tools.curve.size_too_big"));
            }
            ISelection made = ReferenceEquals(curve, held) ? ctx.State.Selection! : Adapters.CoreSelection.FromCurve(curve);
            if (ctx.ChargeCount(made) is { } busy) return No(RefusalCode.RateLimited, busy);
            if (!ReferenceEquals(curve, held)) ctx.State.SetSelection(made);
            return Counted(ctx, made, s => ClientCommand.Forward(ctx,
                ShaperLocale.In(ctx.Language, "ops.sel.curve", CurveSelections.Describe(curve, s.KnownCells(), ctx.World.CellSize, ctx.Language)) + ShaperText.OverLimit(ctx.Language, s, ctx.Grant)));
        }
        return Task.FromResult(ClientCommand.Forward(ctx,
            ShaperLocale.In(ctx.Language, "ops.sel.curve_mode", CurveSelections.Thickness(settings, ctx.World.CellSize, ctx.Language))
            + (ctx.Caller.FromCommand ? " " + ShaperLocale.In(ctx.Language, "ops.sel.curve_rest_typed") : "")));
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

    /// <summary>The result's first words ("Grew the selection 5 cells up."), in <paramref name="language"/>.</summary>
    protected abstract string Said(string? language, ShaperFace? face, int cells);

    /// <summary>The corners after the change, when they follow it exactly (a shift moves them along); null: they follow the new
    /// selection (<see cref="Server.PlayerShaperState.SetSelection"/>).</summary>
    protected virtual (CellPos? Pos1, CellPos? Pos2)? CornersAfter(Server.PlayerShaperState state, ShaperFace? face, int cells) => null;

    /// <summary>Whether an outline being drawn stays open when this makes it taller or shorter (grow and shrink; a move
    /// finishes it).</summary>
    protected virtual bool KeepsOutlineOpen => true;

    /// <inheritdoc/>
    public override Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        if (ctx.State.Selection is not { } s) return No(RefusalCode.NoSelection, ShaperLocale.In(ctx.Language, "errors.select_first"));
        if (!OperationArgs.Count(ctx.Args, "cells", 0, 1, -(int.MaxValue / 2), int.MaxValue / 2, out int n))
            return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.resize.bad_cells"));
        var face = OperationArgs.Direction(ctx, 1, out bool all, out bool bad);
        if (bad) return No(RefusalCode.BadArguments, AllowsAll ? ShaperLocale.In(ctx.Language, "ops.resize.which_way_or_all") : ShaperLocale.In(ctx.Language, "ops.resize.which_way_bad"));
        if (all && !AllowsAll) return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.resize.one_way"));
        if (!all && face is null) return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.resize.which_way"));
        var drawing = KeepsOutlineOpen ? OutlineDraft.Open(ctx.State) : null;
        ISelection changed;
        try { changed = Change(s, all ? null : face, n); }
        catch (OverflowException) { return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.resize.past_edge")); }
        catch (ArgumentException) { return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.resize.past_edge")); }
        // box-cap: checked before the reply counts it.
        if (SelectionLimits.TooBig(changed, ctx.Grant, ctx.Language) is { } tooBig) return No(RefusalCode.TooLarge, tooBig);
        if (ctx.ChargeCount(changed) is { } busy) return No(RefusalCode.RateLimited, busy);
        ctx.State.SetSelection(changed, CornersAfter(ctx.State, all ? null : face, n));
        // An outline being drawn made taller or shorter (Shift + wheel) stays open at its new height; its points go back to the
        // client with the answer, so its ghost and the card keep them.
        var kept = drawing is null ? null : OutlineDraft.AfterHeight(ctx.State, drawing, all ? null : face, changed);
        return SelOperation.Counted(ctx, changed, c => OperationOutcome.Done(
            $"{Said(ctx.Language, all ? null : face, n)} {ShaperText.Selection(ctx.Language, c, ctx.World.CellSize)}{ShaperText.OverLimit(ctx.Language, c, ctx.Grant)}{ShaperText.PasteSpot(ctx, c)}",
            data: kept is null ? null : PolygonOperation.Data(kept.Points, true, kept.Revision)));
    }

    /// <summary>"Grew the selection 5 cells up." / "... 1 cell on all sides.": <paramref name="verb"/> is grew, shrank or
    /// moved (<c>ops.resize.&lt;verb&gt;[_all]_one|_other</c>).</summary>
    protected static string Resized(string? language, string verb, ShaperFace? face, int n)
    {
        int cells = Math.Abs(n);
        string key = "ops.resize." + verb + (face is null ? "_all" : "") + (cells == 1 ? "_one" : "_other");
        return ShaperLocale.In(language, key, cells, face is { } f ? ShaperText.FaceWord(language, f) : ""); // text-keys: ops.resize.*
    }
}

/// <summary><c>expand</c>: grows the selection.</summary>
public sealed class ExpandOperation : ResizeOperation
{
    /// <inheritdoc/>
    public override string Id => "expand";

    /// <inheritdoc/>
    public override string DisplayName => "Grow the marked area";

    /// <inheritdoc/>
    public override string Usage => "expand <cells> [up|down|north|south|east|west|all]";

    /// <inheritdoc/>
    protected override ISelection Change(ISelection s, ShaperFace? face, int cells) =>
        face is { } f ? s.Resize(f, cells) : s.ExpandAll(cells);

    /// <inheritdoc/>
    protected override string Said(string? language, ShaperFace? face, int cells) =>
        Resized(language, cells >= 0 ? "grew" : "shrank", face, cells);
}

/// <summary><c>contract</c>: shrinks the selection (never past one cell).</summary>
public sealed class ContractOperation : ResizeOperation
{
    /// <inheritdoc/>
    public override string Id => "contract";

    /// <inheritdoc/>
    public override string DisplayName => "Shrink the marked area";

    /// <inheritdoc/>
    public override string Usage => "contract <cells> [up|down|north|south|east|west|all]";

    /// <inheritdoc/>
    protected override ISelection Change(ISelection s, ShaperFace? face, int cells) =>
        face is { } f ? s.Resize(f, -cells) : s.ExpandAll(-cells);

    /// <inheritdoc/>
    protected override string Said(string? language, ShaperFace? face, int cells) =>
        Resized(language, cells >= 0 ? "shrank" : "grew", face, cells);
}

/// <summary><c>shift</c>: moves the selection (not what is in it).</summary>
public sealed class ShiftOperation : ResizeOperation
{
    /// <inheritdoc/>
    public override string Id => "shift";

    /// <inheritdoc/>
    public override string DisplayName => "Move the marked area";

    /// <inheritdoc/>
    public override string Usage => "shift <cells> [up|down|north|south|east|west]";

    /// <inheritdoc/>
    protected override bool AllowsAll => false;

    /// <inheritdoc/>
    protected override ISelection Change(ISelection s, ShaperFace? face, int cells) => s.Shift(face!.Value, cells);

    /// <inheritdoc/>
    protected override bool KeepsOutlineOpen => false;

    /// <inheritdoc/>
    /// <remarks>A moved sphere keeps its centre and edge corners, so the next corner click builds on the same sphere. An
    /// outline has no corners.</remarks>
    protected override (CellPos? Pos1, CellPos? Pos2)? CornersAfter(Server.PlayerShaperState state, ShaperFace? face, int cells)
    {
        if (face is not { } f || state.Selection?.Shape is SelectionShape.PolygonPrism or SelectionShape.Curve) return null;
        var step = f.Step();
        CellPos? Moved(CellPos? p) => p is { } c ? new CellPos(checked(c.X + step.X * cells), checked(c.Y + step.Y * cells), checked(c.Z + step.Z * cells)) : null;
        try { return (Moved(state.Pos1), Moved(state.Pos2)); }
        catch (OverflowException) { return null; }
    }

    /// <inheritdoc/>
    protected override string Said(string? language, ShaperFace? face, int cells) =>
        Resized(language, "moved", cells < 0 && face is { } f ? f.Opposite() : face, cells);
}
