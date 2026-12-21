using System.Globalization;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;

namespace KilnShaper.Selections;

/// <summary><c>polygon</c>: draws an outline area point by point (Area → Outline, <c>//sel outline</c>), the way curve mode
/// places curve points. The clicks send these too; in outline mode <c>pos1</c> adds a point and <c>pos2</c> finishes.
/// <list type="bullet">
/// <item><c>polygon add [x y z]</c> adds a point (default: where you stand; <c>pos=x,y,z</c> from a click). With three points
/// the area is the outline through them, as tall as they reach; each point after that changes it. A point on the first one
/// finishes it.</item>
/// <item><c>polygon undo</c> removes the last point; <c>polygon finish</c> ends the outline (the next point starts a new one);
/// <c>polygon clear</c> drops it.</item>
/// </list>
/// A selection edit: no world change and no edit budget, paced by the brush-stroke rate like curve points. Every answer hands
/// the points to the player's client (<see cref="ClientCommand"/>), which draws them while the outline is being drawn.</summary>
public sealed class PolygonOperation : ShaperOperation
{
    /// <summary>The client's word for an outline answer (its points in <see cref="PointsKey"/>, <see cref="OpenKey"/>).</summary>
    public const string ClientOp = "polygon";

    /// <summary>Answer data: the points of the outline being drawn (<see cref="AreaShapes.FormatPoints"/>).</summary>
    public const string PointsKey = "points";

    /// <summary>Answer data: "1" while the outline is being drawn, "0" once it is finished or dropped.</summary>
    public const string OpenKey = "open";

    /// <summary>Answer data: the player's selection revision these points go with. Any later change to the area finishes the
    /// outline unless the server answers with its points again (the client drops a drawing older than its area).</summary>
    public const string RevisionKey = "rev";

    /// <inheritdoc/>
    public override string Id => "polygon";

    /// <inheritdoc/>
    public override string DisplayName => "Outline";

    /// <inheritdoc/>
    public override ShaperTabs Tab => ShaperTabs.Select;

    /// <inheritdoc/>
    /// <remarks>Free of the edit budget; every point rebuilds the outline, so it takes from the brush-stroke rate as curve points
    /// do.</remarks>
    public override OperationTraits Traits => OperationTraits.Free | OperationTraits.Brush;

    /// <inheritdoc/>
    public override string Usage => "polygon [add|undo|finish|clear] [x y z]";

    /// <summary>The words <c>polygon</c> knows (Tab offers them).</summary>
    public static IReadOnlyList<string> Actions { get; } = ["add", "undo", "finish", "clear"];

    /// <inheritdoc/>
    public override Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        string? word = ctx.Args.NamedOr("action", 0)?.Trim().ToLowerInvariant();
        switch (word)
        {
            case null when !ctx.Args.Has("pos"):
                return Task.FromResult(Status(ctx));
            case null or "add" or "point":
            {
                var cell = CellAfter(ctx.Args, word is null ? 0 : 1, out bool bad);
                if (bad) return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.polygon.bad_point"));
                if (cell is null)
                {
                    if (!ctx.World.Available) return No(RefusalCode.Unavailable, ctx.World.WhyUnavailableIn(ctx.Language));
                    if (ctx.Services?.Players is not { } players || !players.TryGetPosition(ctx.Caller.Player, out var where))
                        return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.polygon.no_position"));
                    cell = ctx.World.CellOf(where);
                }
                return Add(ctx, cell.Value);
            }
            case "undo" or "back" or "remove":
                return Undo(ctx);
            case "finish" or "done" or "close":
                return Finish(ctx);
            case "clear" or "none" or "reset":
                return Clear(ctx);
            default:
                // polygon x y z (or x,y,z): a point.
                return CellAfter(ctx.Args, 0, out bool notCell) is { } at && !notCell
                    ? Add(ctx, at) : No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.polygon.bad_action"));
        }
    }

    /// <summary>Adds a point to the outline being drawn (a new outline when none is). A point on the first of three or more
    /// finishes it.</summary>
    public static Task<OperationOutcome> Add(OperationContext ctx, CellPos cell)
    {
        var state = ctx.State;
        var draft = OutlineDraft.Open(state);
        var points = draft?.Points.ToList() ?? [];
        if (points.Count >= AreaShapes.MinOutlinePoints && points[0] == cell) return Finish(ctx);
        if (draft is not null && points.Count > 0 && points[^1] == cell)
            return Task.FromResult(Answer(ctx, ShaperLocale.In(ctx.Language, "ops.polygon.already_there"), points, true, draft.Revision));
        if (points.Count >= AreaShapes.MaxOutlinePoints)
            return No(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "ops.polygon.max_points", AreaShapes.MaxOutlinePoints));
        points.Add(cell);
        return Apply(ctx, points, draft, ShaperLocale.In(ctx.Language, "ops.polygon.added", points.Count, ShaperText.Cell(cell)));
    }

    /// <summary>Removes the last point of the outline being drawn.</summary>
    public static Task<OperationOutcome> Undo(OperationContext ctx)
    {
        if (OutlineDraft.Open(ctx.State) is not { Points.Count: > 0 } draft)
            return No(RefusalCode.NoSelection, ShaperLocale.In(ctx.Language, "ops.polygon.nothing_to_undo"));
        var points = draft.Points.Take(draft.Points.Count - 1).ToList();
        return Apply(ctx, points, draft, points.Count == 0 ? ShaperLocale.In(ctx.Language, "ops.polygon.removed_all") : ShaperLocale.In(ctx.Language, "ops.polygon.removed"));
    }

    /// <summary>Finishes the outline being drawn: it stays the area, and the next point starts a new one. Fewer than three
    /// points (or points in a line) can't be an area: refused, and the points stay.</summary>
    public static Task<OperationOutcome> Finish(OperationContext ctx)
    {
        var state = ctx.State;
        if (OutlineDraft.Open(state) is not { } draft)
            return state.Selection is { Shape: SelectionShape.PolygonPrism }
                ? Task.FromResult(Answer(ctx, ShaperLocale.In(ctx.Language, "ops.polygon.already_finished"), [], false, state.Revision))
                : No(RefusalCode.NoSelection, ShaperLocale.In(ctx.Language, "ops.polygon.no_points"));
        int missing = AreaShapes.MinOutlinePoints - draft.Points.Count;
        if (missing > 0)
            return No(RefusalCode.BadArguments, missing == 1 ? ShaperLocale.In(ctx.Language, "ops.polygon.finish_needs_one")
                : ShaperLocale.In(ctx.Language, "ops.polygon.finish_needs_other", missing));
        if (state.Selection is not { Shape: SelectionShape.PolygonPrism } made)
            return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.polygon.in_line"));
        OutlineDraft.Close(state);
        uint revision = state.Revision;
        return SelOperation.Counted(ctx, made, s => Answer(ctx, ShaperLocale.In(ctx.Language, "ops.polygon.finished",
            ShaperText.Selection(ctx.Language, s, ctx.World.CellSize)), [], false, revision));
    }

    /// <summary>Drops the outline being drawn (and the area it made).</summary>
    public static Task<OperationOutcome> Clear(OperationContext ctx)
    {
        var state = ctx.State;
        if (OutlineDraft.Open(state) is null)
            return Task.FromResult(Answer(ctx, ShaperLocale.In(ctx.Language, "ops.polygon.nothing_to_clear"), [], false, state.Revision));
        OutlineDraft.Close(state);
        state.ClearSelection();
        state.Area = AreaForm.Outline;
        return Task.FromResult(Answer(ctx, ShaperLocale.In(ctx.Language, "ops.polygon.cleared"), [], false, state.Revision));
    }

    // The outline through the points becomes the area: none with one or two points (the held area goes at the first point), the
    // outline from three, at the height the drawing was given (OutlineDraft.AfterHeight). A shape far over the player's limit is
    // refused and nothing changes.
    private static Task<OperationOutcome> Apply(OperationContext ctx, List<CellPos> points, OutlineDraft? draft, string said)
    {
        var state = ctx.State;
        ISelection? made = null;
        string? notYet = null;
        if (points.Count < AreaShapes.MinOutlinePoints)
            notYet = points.Count == 0 ? null : AreaShapes.MinOutlinePoints - points.Count == 1
                ? ShaperLocale.In(ctx.Language, "ops.polygon.more_one") : ShaperLocale.In(ctx.Language, "ops.polygon.more_other", AreaShapes.MinOutlinePoints - points.Count);
        else
        {
            SelectionWire? wire;
            try { wire = AreaShapes.OutlineWire(points, draft?.Below ?? 0, draft?.Above ?? 0); }
            catch (OverflowException) { return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.resize.past_edge")); }
            made = wire is null ? null : SelectionFactory.TryCreate(wire, out _, out _, ctx.Language);
            // Points in a line enclose nothing: they stay, and the next point off the line makes the area.
            if (made is null) notYet = ShaperLocale.In(ctx.Language, "ops.polygon.in_line");
            else
            {
                if (SelectionLimits.TooBig(made, ctx.Grant, ctx.Language) is { } tooBig) return No(RefusalCode.TooLarge, tooBig);
                if (ctx.ChargeCount(made) is { } busy) return No(RefusalCode.RateLimited, busy);
            }
        }
        state.Area = AreaForm.Outline;
        state.SetSelection(made);
        uint revision = state.Revision;
        if (points.Count == 0) OutlineDraft.Close(state);
        else state.Extra[OutlineDraft.Key] = new OutlineDraft(points.ToArray(), revision, draft?.Below ?? 0, draft?.Above ?? 0);
        bool open = points.Count > 0;
        if (made is null) return Task.FromResult(Answer(ctx, notYet is null ? said : said + " " + notYet, points, open, revision));
        return SelOperation.Counted(ctx, made, s => Answer(ctx, said + " " + ShaperText.Selection(ctx.Language, s, ctx.World.CellSize) + " " +
            ShaperLocale.In(ctx.Language, "ops.polygon.finish_how") + ShaperText.OverLimit(ctx.Language, s, ctx.Grant), points, open, revision));
    }

    private static OperationOutcome Status(OperationContext ctx)
    {
        var draft = OutlineDraft.Open(ctx.State);
        var points = draft?.Points ?? [];
        string text = points.Count == 0 ? ShaperLocale.In(ctx.Language, "ops.polygon.status_none")
            : ShaperLocale.In(ctx.Language, "ops.polygon.status", points.Count);
        return Answer(ctx, text, points, points.Count > 0, ctx.State.Revision);
    }

    /// <summary>An answer that also hands the outline's points to the player's client (<see cref="ClientCommand"/>), with the
    /// selection <paramref name="revision"/> they go with.</summary>
    internal static OperationOutcome Answer(OperationContext ctx, string text, IReadOnlyList<CellPos> points, bool open, uint revision) =>
        OperationOutcome.Done(text, data: Data(points, open, revision));

    /// <summary>The answer data that hands an outline's points to the player's client.</summary>
    internal static ShaperArgs Data(IReadOnlyList<CellPos> points, bool open, uint revision) => new ShaperArgs()
        .Set(ClientCommand.Key, ClientOp)
        .Set(PointsKey, AreaShapes.FormatPoints(points))
        .Set(OpenKey, open ? "1" : "0")
        .Set(RevisionKey, revision.ToString(CultureInfo.InvariantCulture));

    // A cell from pos=, or the positional words from index on (three whole numbers or one x,y,z word).
    private static CellPos? CellAfter(ShaperArgs args, int start, out bool bad)
    {
        bad = false;
        if (args.Get("pos") is { } pos)
        {
            if (ShaperArgs.TryParseCell(pos, out var c)) return c;
            bad = true;
            return null;
        }
        int n = args.PositionalCount - start;
        if (n <= 0) return null;
        if (n == 1 && ShaperArgs.TryParseCell(args.Positional(start)!, out var one)) return one;
        if (n == 3 && int.TryParse(args.Positional(start), NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) &&
            int.TryParse(args.Positional(start + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) &&
            int.TryParse(args.Positional(start + 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out int z))
            return new CellPos(x, y, z);
        bad = true;
        return null;
    }
}
