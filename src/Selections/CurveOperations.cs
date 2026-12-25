using System.Globalization;
using System.Text;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using CoreCurve = KilnShaper.Core.Selections.Curve;
using CoreCurvePoint = KilnShaper.Core.Selections.CurvePoint;
using CoreCurveSection = KilnShaper.Core.Selections.CurveSection;

namespace KilnShaper.Selections;

/// <summary>A player's curve thickness and cross-section (s7-curve), kept for the session so the next curve starts the way the
/// last one ended. The held curve's own settings win while there is one.</summary>
/// <param name="Section">Round or flat.</param>
/// <param name="Radius">The round radius in cells.</param>
/// <param name="Width">The flat width in cells.</param>
/// <param name="Height">The flat height in cells.</param>
public sealed record CurveSettings(CoreCurveSection Section, double Radius, double Width, double Height)
{
    /// <summary>The key in <see cref="PlayerShaperState.Extra"/>.</summary>
    public const string Key = "s7.curve";

    /// <summary>A new player's: a 1 m tube; flat is a 3 m road one cell deep.</summary>
    public static CurveSettings Default { get; } = new(CoreCurveSection.Round, CoreCurve.DefaultRadius, CoreCurve.DefaultWidth, CoreCurve.DefaultHeight);

    /// <summary>A curve's settings.</summary>
    public static CurveSettings Of(CoreCurve c) => new(c.Section, c.Radius, c.Width, c.Height);

    /// <summary>The player's: the held curve's, else the last kept, else <see cref="Default"/>.</summary>
    public static CurveSettings Of(PlayerShaperState state) =>
        CurveSelections.Held(state) is { } c ? Of(c) : state.Extra.TryGetValue(Key, out var v) && v is CurveSettings s ? s : Default;

    /// <summary>Keeps these for the player's next curve.</summary>
    public void Keep(PlayerShaperState state) => state.Extra[Key] = this;
}

/// <summary>Curve helpers for the server's operations.</summary>
public static class CurveSelections
{
    /// <summary>The player's held curve, or null when the selection is something else (or nothing).</summary>
    public static CoreCurve? Held(PlayerShaperState state) => (state.Selection as CoreSelection)?.Core.CurveShape;

    /// <summary>The curve a selection is, or null.</summary>
    public static CoreCurve? Of(ISelection? selection) => (selection as CoreSelection)?.Core.CurveShape;

    /// <summary>"curve, 5 points, open, round 2 cells thick (1 m), 1,234 cells" style words for players (<paramref name="cells"/> null:
    /// "not counted yet").</summary>
    public static string Describe(CoreCurve c, long? cells, double cellSize = 0.5, string? language = null)
    {
        var sb = new StringBuilder();
        sb.Append(c.Points.Count == 1 ? ShaperLocale.In(language, "tools.curve.describe.point") : ShaperLocale.In(language, "tools.curve.describe.points", c.Points.Count));
        if (c.Points.Count >= 3) sb.Append(c.Closed ? ShaperLocale.In(language, "tools.curve.describe.loop") : ShaperLocale.In(language, "tools.curve.describe.open"));
        sb.Append(ShaperLocale.In(language, "tools.curve.describe.part", Thickness(c, cellSize, language)));
        sb.Append(cells is null ? ShaperLocale.In(language, "tools.curve.describe.uncounted")
            : cells == 1 ? ShaperLocale.In(language, "tools.curve.describe.cell") : ShaperLocale.In(language, "tools.curve.describe.cells", cells));
        return sb.ToString();
    }

    /// <summary>"round, 2 cells across (1 m)" or "flat, 6 wide and 1 tall (3 × 0.5 m)".</summary>
    public static string Thickness(CoreCurve c, double cellSize = 0.5, string? language = null) => Thickness(CurveSettings.Of(c), cellSize, language);

    /// <summary>The same words for settings.</summary>
    public static string Thickness(CurveSettings s, double cellSize = 0.5, string? language = null) => s.Section == CoreCurveSection.Round
        ? ShaperLocale.In(language, "tools.curve.thickness.round", s.Radius, s.Radius * cellSize)
        : ShaperLocale.In(language, "tools.curve.thickness.flat", s.Width, s.Height, s.Width * cellSize, s.Height * cellSize);

    /// <summary>A section word ("round", "tube", "flat", "road", "wall").</summary>
    public static CoreCurveSection? Section(string? word) => word?.Trim().ToLowerInvariant() switch
    {
        "round" or "tube" or "pipe" => CoreCurveSection.Round,
        "flat" or "road" or "wall" or "path" => CoreCurveSection.Flat,
        _ => null,
    };

    /// <summary>A section in plain words.</summary>
    public static string Name(CoreCurveSection s) => s == CoreCurveSection.Round ? "round" : "flat";

    /// <summary>The points a request carries in <c>points</c> (and <c>points.1</c>, <c>points.2</c>, … for long sweeps):
    /// <c>x,y,z;x,y,z;…</c>. Null when there are none; false when one is not a cell.</summary>
    public static bool TryPoints(ShaperArgs args, out List<CellPos>? points)
    {
        points = null;
        if (args.Get(PointsKey) is not { } first) return true;
        points = [];
        for (int part = 0; ; part++)
        {
            string? text = part == 0 ? first : args.Get($"{PointsKey}.{part.ToString(CultureInfo.InvariantCulture)}");
            if (text is null) break;
            foreach (var item in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!ShaperArgs.TryParseCell(item, out var c)) return false;
                points.Add(c);
                if (points.Count > CoreCurve.MaxPoints) return false;
            }
        }
        return true;
    }

    /// <summary>The argument key of a sweep's points.</summary>
    public const string PointsKey = "points";

    /// <summary>Puts points in <paramref name="args"/> as <see cref="TryPoints"/> reads them (each part below the text limit).</summary>
    public static ShaperArgs SetPoints(ShaperArgs args, IEnumerable<CellPos> points)
    {
        var part = new StringBuilder();
        int index = 0;
        void Flush()
        {
            args.Set(index == 0 ? PointsKey : $"{PointsKey}.{index.ToString(CultureInfo.InvariantCulture)}", part.ToString());
            part.Clear();
            index++;
        }
        foreach (var p in points)
        {
            string item = ShaperArgs.FormatCell(p);
            if (part.Length > 0 && part.Length + item.Length + 1 > 3000) Flush();
            if (part.Length > 0) part.Append(';');
            part.Append(item);
        }
        if (part.Length > 0 || index == 0) Flush();
        return args;
    }

    /// <summary>Why <paramref name="selection"/> is a curve far too big for <paramref name="grant"/> to hold (its upper bound,
    /// ends included, over <see cref="CurveOperation.SizeHeadroom"/> times the group's selection limit), or null. Known before
    /// any cell is counted.</summary>
    public static string? TooBig(ISelection? selection, ShaperGrant grant, string? language = null)
    {
        long max = grant.MaxCells;
        if (max <= 0 || Of(selection) is not { } curve || curve.UpperCells <= (double)max * CurveOperation.SizeHeadroom) return null;
        return ShaperLocale.In(language, "tools.curve.too_big", max);
    }

    internal static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
}

/// <summary><c>curve</c>: builds the player's Curve selection point by point (s7-curve). The wand's clicks send these too.
/// <list type="bullet">
/// <item><c>curve add [x y z]</c> adds a point (default: where you stand; <c>pos=x,y,z</c> from a click; a sweep's
/// <c>points=…</c> adds many). A point on the first one closes the loop.</item>
/// <item><c>curve undo</c> removes the last point; <c>curve move [x y z]</c> moves the nearest point there (<c>point=n</c>:
/// that one).</item>
/// <item><c>curve close</c> / <c>open</c> / <c>toggle</c>; <c>curve round</c> / <c>flat</c>.</item>
/// <item><c>radius=</c>, <c>width=</c>, <c>height=</c> (cells) with any of them or alone; <c>curve thicker [n]</c> /
/// <c>thinner [n]</c>.</item>
/// <item><c>size=150</c> (percent; <c>+10</c>/<c>-10</c> to change it) tapers the point you name with <c>point=n</c>, the one
/// nearest <c>pos=</c>, <c>at=</c> or <c>x= y= z=</c>, or the last one.</item>
/// <item><c>curve clear</c> removes every point.</item>
/// </list>
/// A selection edit like <c>pos1</c>: no world change and no edit budget, but paced by the brush-stroke rate. Curves far bigger than the player may change at once are
/// refused before their cells are counted.</summary>
public sealed class CurveOperation : ShaperOperation
{
    /// <inheritdoc/>
    public override string Id => "curve";

    /// <inheritdoc/>
    public override string DisplayName => "Curve";

    /// <inheritdoc/>
    public override ShaperTabs Tab => ShaperTabs.Select;

    /// <inheritdoc/>
    /// <remarks>Free of the edit budget, but every edit rebuilds and counts the curve, so it takes from the brush-stroke rate
    /// (the same rate that paces a sweep): a client can't ask for curve rebuilds without end.</remarks>
    public override OperationTraits Traits => OperationTraits.Free | OperationTraits.Brush;

    /// <inheritdoc/>
    public override string Usage => "curve [add|undo|move|close|open|round|flat|thicker|thinner|clear] [x y z] [radius=] [width=] [height=] [size=] [point=]";

    /// <summary>The words <c>curve</c> knows first (Tab offers them).</summary>
    public static IReadOnlyList<string> Actions { get; } = ["add", "undo", "move", "close", "open", "round", "flat", "thicker", "thinner", "clear"];

    /// <summary>How many times a group's selection limit a curve may estimate before it is refused outright.</summary>
    public const int SizeHeadroom = 4;

    /// <inheritdoc/>
    public override Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        var state = ctx.State;
        var held = CurveSelections.Held(state);
        var settings = CurveSettings.Of(state);
        string? word = ctx.Args.NamedOr("action", 0)?.Trim().ToLowerInvariant();
        if (CurveSelections.Section(word) is { } sectionWord)
        {
            settings = settings with { Section = sectionWord };
            word = "section";
        }
        if (!Thickness(ctx.Args, ref settings, ctx.Language, out string? bad)) return No(RefusalCode.BadArguments, bad!);
        bool thicknessGiven = ctx.Args.Has("radius") || ctx.Args.Has("width") || ctx.Args.Has("height");
        // a place alone is a point to add, as for polygon; with size= it names the point to size
        if (word is null && !ctx.Args.Has("size") && OperationArgs.NamesPlace(ctx.Args)) word = "add";
        switch (word)
        {
            case null when !thicknessGiven && !ctx.Args.Has("size") && !ctx.Args.Has(CurveSelections.PointsKey):
                return held is null
                    ? Done(ShaperLocale.In(ctx.Language, "tools.curve.none_yet", CurveSelections.Thickness(settings, ctx.World.CellSize, ctx.Language)))
                    : SelOperation.Counted(ctx, state.Selection!, s => OperationOutcome.Done(ShaperLocale.In(ctx.Language, "tools.curve.status", CurveSelections.Describe(held, s.KnownCells(), ctx.World.CellSize, ctx.Language))));
            case null or "add" or "point" or "section":
                break;
            case "undo" or "back" or "remove":
                return Undo(ctx, held, settings);
            case "clear" or "none" or "reset":
                if (held is null) return Done(ShaperLocale.In(ctx.Language, "tools.curve.nothing_to_clear"));
                settings.Keep(state);
                state.ClearSelection();
                state.Shape = SelectionShape.Curve;
                return Done(ShaperLocale.In(ctx.Language, "tools.curve.cleared"));
            case "close" or "loop" or "open" or "toggle":
                if (held is null) return No(RefusalCode.NoSelection, ShaperLocale.In(ctx.Language, "tools.curve.no_curve"));
                bool close = word switch { "open" => false, "toggle" => !held.Closed, _ => true };
                if (close && held.Points.Select(p => p.Cell).Distinct().Count() < 3) return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "tools.curve.loop_needs_three"));
                if (close == held.Closed) return Done(close ? ShaperLocale.In(ctx.Language, "tools.curve.already_loop") : ShaperLocale.In(ctx.Language, "tools.curve.already_open"));
                return Apply(ctx, held.With(closed: close), close ? ShaperLocale.In(ctx.Language, "tools.curve.closed") : ShaperLocale.In(ctx.Language, "tools.curve.opened"));
            case "move":
                return Move(ctx, held);
            case "thicker" or "thinner" or "wider" or "narrower":
            {
                if (!OperationArgs.Count(ctx.Args, "steps", 1, 1, 1, 64, out int steps)) return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "tools.curve.bad_steps"));
                if (word is "thinner" or "narrower") steps = -steps;
                settings = settings.Section == CoreCurveSection.Round
                    ? settings with { Radius = Math.Clamp(settings.Radius + 0.5 * steps, CoreCurve.MinRadius, CoreCurve.MaxRadius) }
                    : settings with { Width = Math.Clamp(settings.Width + steps, CoreCurve.MinWidth, CoreCurve.MaxWidth) };
                thicknessGiven = true;
                break;
            }
            default:
                return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "tools.curve.bad_action"));
        }

        // add (with points or a cell), or settings alone (section, thickness, taper)
        state.Shape = SelectionShape.Curve;
        if (!CurveSelections.TryPoints(ctx.Args, out var sweep)) return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "tools.curve.bad_points"));
        bool adding = word is "add" or "point" || sweep is not null;
        if (!adding)
        {
            if (held is null)
            {
                settings.Keep(state);
                return Done(ShaperLocale.In(ctx.Language, "tools.curve.next_curve", CurveSelections.Thickness(settings, ctx.World.CellSize, ctx.Language)));
            }
            CoreCurve changed;
            try { changed = held.With(section: settings.Section, radius: settings.Radius, width: settings.Width, height: settings.Height); }
            catch (Exception e) when (e is ArgumentException or OverflowException)
            {
                return No(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "tools.curve.size_too_big"));
            }
            if (ctx.Args.Has("size"))
            {
                if (!Size(ctx, changed, out changed, out string sizeText)) return No(RefusalCode.BadArguments, sizeText);
                return Apply(ctx, changed, sizeText);
            }
            return Apply(ctx, changed, ShaperLocale.In(ctx.Language, "tools.curve.now", CurveSelections.Thickness(changed, ctx.World.CellSize, ctx.Language)));
        }

        var added = new List<CellPos>();
        if (sweep is not null) added.AddRange(sweep);
        else
        {
            var cell = OperationArgs.Cell(ctx, out bool badCell, 1);
            if (badCell) return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "tools.curve.bad_point"));
            if (cell is null)
            {
                if (!ctx.World.Available) return No(RefusalCode.Unavailable, ctx.World.WhyUnavailableIn(ctx.Language));
                if (ctx.Services?.Players is not { } players || !players.TryGetPosition(ctx.Caller.Player, out var where))
                    return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "tools.curve.no_position"));
                cell = ctx.World.CellOf(where);
            }
            added.Add(cell.Value);
        }
        if (added.Count == 0) return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "tools.curve.no_points"));
        var points = held?.Points.ToList() ?? [];
        bool closes = false, startsOver = false, clicked = OperationArgs.Clicked(ctx);
        if (sweep is null && held is { Closed: false } && points.Count >= 3 && Chebyshev(added[0], points[0].Cell.ToKiln()) <= 1)
            closes = true;
        else
        {
            foreach (var c in added)
            {
                if (clicked && TooFar(c, points, ctx.World.CellSize))
                {
                    points.Clear();
                    startsOver = true;
                }
                if (points.Count == 0 || points[^1].Cell.ToKiln() != c) points.Add(new CoreCurvePoint(c.ToCore()));
            }
            if (!startsOver && held is not null && points.Count == held.Points.Count) return Done(ShaperLocale.In(ctx.Language, "tools.curve.already_there"));
        }
        if (points.Count > CoreCurve.MaxPoints) return No(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "tools.curve.max_points", CoreCurve.MaxPoints));
        CoreCurve made;
        try
        {
            made = held is null
                ? CoreCurve.Create(points, settings.Section, settings.Radius, settings.Width, settings.Height)
                : held.With(points: points, section: settings.Section, radius: settings.Radius, width: settings.Width, height: settings.Height,
                    closed: closes || held.Closed && !startsOver);
        }
        catch (Exception e) when (e is ArgumentException or OverflowException)
        {
            return No(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "tools.curve.point_too_far"));
        }
        if (ctx.Args.Has("size") && !Size(ctx, made, out made, out string taper)) return No(RefusalCode.BadArguments, taper);
        string text = startsOver ? ShaperLocale.In(ctx.Language, "tools.curve.far")
            : closes ? ShaperLocale.In(ctx.Language, "tools.curve.closed")
            : sweep is not null ? added.Count == 1 ? ShaperLocale.In(ctx.Language, "tools.curve.swept_one") : ShaperLocale.In(ctx.Language, "tools.curve.swept", added.Count)
            : ShaperLocale.In(ctx.Language, "tools.curve.added", made.Points.Count, ShaperText.Cell(added[0]));
        return Apply(ctx, made, text, startsOver);
    }

    // Too far from every point: the click starts a new curve.
    private static bool TooFar(CellPos cell, IReadOnlyList<CoreCurvePoint> points, double cellSize) =>
        points.Count > 0 && points.All(p => AreaShapes.TooFar(cell, p.Cell.ToKiln(), cellSize));

    private Task<OperationOutcome> Undo(OperationContext ctx, CoreCurve? held, CurveSettings settings)
    {
        if (held is null) return No(RefusalCode.NoSelection, ShaperLocale.In(ctx.Language, "tools.curve.nothing_to_undo"));
        if (held.Points.Count == 1)
        {
            settings.Keep(ctx.State);
            ctx.State.ClearSelection();
            ctx.State.Shape = SelectionShape.Curve;
            return Done(ShaperLocale.In(ctx.Language, "tools.curve.removed_all"));
        }
        return Apply(ctx, held.With(points: held.Points.Take(held.Points.Count - 1)), ShaperLocale.In(ctx.Language, "tools.curve.removed"));
    }

    private Task<OperationOutcome> Move(OperationContext ctx, CoreCurve? held)
    {
        if (held is null) return No(RefusalCode.NoSelection, ShaperLocale.In(ctx.Language, "tools.curve.no_curve"));
        var cell = OperationArgs.Cell(ctx, out bool badCell, 1);
        if (badCell) return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "tools.curve.bad_move"));
        if (cell is null)
        {
            if (!ctx.World.Available) return No(RefusalCode.Unavailable, ctx.World.WhyUnavailableIn(ctx.Language));
            if (ctx.Services?.Players is not { } players || !players.TryGetPosition(ctx.Caller.Player, out var where))
                return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "tools.curve.no_move_position"));
            cell = ctx.World.CellOf(where);
        }
        if (OperationArgs.Clicked(ctx) && TooFar(cell.Value, held.Points, ctx.World.CellSize))
            return Apply(ctx, held.With(points: [new CoreCurvePoint(cell.Value.ToCore())], closed: false), ShaperLocale.In(ctx.Language, "tools.curve.far"), startsOver: true);
        if (!PointIndex(ctx.Args, held, cell.Value, ctx.Language, out int index, out string? why)) return No(RefusalCode.BadArguments, why!);
        var points = held.Points.ToArray();
        points[index] = points[index] with { Cell = cell.Value.ToCore() };
        CoreCurve moved;
        try { moved = held.With(points: points); }
        catch (Exception e) when (e is ArgumentException or OverflowException)
        {
            return No(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "tools.curve.point_too_far"));
        }
        return Apply(ctx, moved, ShaperLocale.In(ctx.Language, "tools.curve.moved", index + 1, ShaperText.Cell(cell.Value)));
    }

    // size=150 or size=+10: the named point, the one nearest the place given, or the last.
    private static bool Size(OperationContext ctx, CoreCurve curve, out CoreCurve changed, out string text)
    {
        changed = curve;
        string raw = ctx.Args.GetString("size").Trim().TrimEnd('%');
        bool relative = raw.StartsWith('+') || raw.StartsWith('-');
        if (!int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value))
        {
            text = ShaperLocale.In(ctx.Language, "tools.curve.bad_size");
            return false;
        }
        CellPos? near = null;
        if (OperationArgs.NamesPlace(ctx.Args))
        {
            near = OperationArgs.Cell(ctx, out bool badCell);
            if (badCell) { text = ShaperLocale.In(ctx.Language, "tools.curve.bad_point"); return false; }
        }
        if (!PointIndex(ctx.Args, curve, near, ctx.Language, out int index, out string? why)) { text = why!; return false; }
        var points = curve.Points.ToArray();
        int size = (int)Math.Clamp(relative ? (long)points[index].Size + value : value, CoreCurvePoint.MinSize, CoreCurvePoint.MaxSize);
        points[index] = points[index] with { Size = size };
        try { changed = curve.With(points: points); }
        catch (Exception e) when (e is ArgumentException or OverflowException)
        {
            text = ShaperLocale.In(ctx.Language, "tools.curve.size_too_big");
            return false;
        }
        text = ShaperLocale.In(ctx.Language, "tools.curve.sized", index + 1, size);
        return true;
    }

    // point=n (from 1), else the point nearest the cell, else the last point.
    private static bool PointIndex(ShaperArgs args, CoreCurve curve, CellPos? near, string? language, out int index, out string? why)
    {
        why = null;
        index = curve.Points.Count - 1;
        if (args.Get("point") is { } p)
        {
            if (!int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n < 1 || n > curve.Points.Count)
            {
                why = ShaperLocale.In(language, "tools.curve.bad_point_number", curve.Points.Count);
                return false;
            }
            index = n - 1;
        }
        else if (near is { } c) index = curve.Nearest(c.ToCore());
        return true;
    }

    // radius=, width=, height= in cells.
    private static bool Thickness(ShaperArgs args, ref CurveSettings s, string? language, out string? bad)
    {
        bad = null;
        if (!Number(args, "radius", CoreCurve.MinRadius, CoreCurve.MaxRadius, s.Radius, out double r)) { bad = ShaperLocale.In(language, "tools.curve.bad_radius", CoreCurve.MinRadius, CoreCurve.MaxRadius); return false; }
        if (!Number(args, "width", CoreCurve.MinWidth, CoreCurve.MaxWidth, s.Width, out double w)) { bad = ShaperLocale.In(language, "tools.curve.bad_width", CoreCurve.MinWidth, CoreCurve.MaxWidth); return false; }
        if (!Number(args, "height", CoreCurve.MinHeight, CoreCurve.MaxHeight, s.Height, out double h)) { bad = ShaperLocale.In(language, "tools.curve.bad_height", CoreCurve.MinHeight, CoreCurve.MaxHeight); return false; }
        // Radii go in half cells; widths and heights in whole cells.
        s = s with { Radius = Math.Round(r * 2) / 2, Width = Math.Round(w), Height = Math.Round(h) };
        return true;
    }

    private static bool Number(ShaperArgs args, string key, double min, double max, double fallback, out double value)
    {
        value = fallback;
        if (args.Get(key) is not { } text) return true;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value) && value >= min && value <= max;
    }

    private static Task<OperationOutcome> Apply(OperationContext ctx, CoreCurve curve, string said, bool startsOver = false)
    {
        var selection = CoreSelection.FromCurve(curve);
        if (CurveSelections.TooBig(selection, ctx.Grant, ctx.Language) is { } tooBig) return No(RefusalCode.TooLarge, tooBig);
        // perf-mod: the player's selection at once (a sweep's next point builds on it), its cells counted off the tick.
        ctx.State.SetSelection(selection);
        ctx.State.Shape = SelectionShape.Curve;
        CurveSettings.Of(curve).Keep(ctx.State);
        return SelOperation.Counted(ctx, selection, s =>
            OperationOutcome.Done(ShaperLocale.In(ctx.Language, "tools.curve.said_status", said, CurveSelections.Describe(curve, s.KnownCells(), ctx.World.CellSize, ctx.Language)) + ShaperText.OverLimit(ctx.Language, s, ctx.Grant),
                data: startsOver ? new ShaperArgs().Set(AreaShapes.StartsOverKey, true) : null));
    }

    private static int Chebyshev(CellPos a, CellPos b) =>
        (int)Math.Max(Math.Abs((long)a.X - b.X), Math.Max(Math.Abs((long)a.Y - b.Y), Math.Abs((long)a.Z - b.Z)));
}
