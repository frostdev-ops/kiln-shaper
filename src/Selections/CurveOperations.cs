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

    /// <summary>"curve, 5 points, open, round 2 cells thick (1 m), 1,234 cells" style words for players.</summary>
    public static string Describe(CoreCurve c, long cells, double cellSize = 0.5)
    {
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"{c.Points.Count} point{(c.Points.Count == 1 ? "" : "s")}");
        if (c.Points.Count >= 3) sb.Append(c.Closed ? ", a loop" : ", open");
        sb.Append(", ").Append(Thickness(c, cellSize));
        sb.Append(CultureInfo.InvariantCulture, $", {cells:N0} cell{(cells == 1 ? "" : "s")}");
        return sb.ToString();
    }

    /// <summary>"round, 2 cells across (1 m)" or "flat, 6 wide and 1 tall (3 × 0.5 m)".</summary>
    public static string Thickness(CoreCurve c, double cellSize = 0.5) => Thickness(CurveSettings.Of(c), cellSize);

    /// <summary>The same words for settings.</summary>
    public static string Thickness(CurveSettings s, double cellSize = 0.5) => s.Section == CoreCurveSection.Round
        ? string.Create(CultureInfo.InvariantCulture, $"round, radius {N(s.Radius)} cells ({N(s.Radius * cellSize)} m)")
        : string.Create(CultureInfo.InvariantCulture, $"flat, {N(s.Width)} wide and {N(s.Height)} tall ({N(s.Width * cellSize)} × {N(s.Height * cellSize)} m)");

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
    public static string? TooBig(ISelection? selection, ShaperGrant grant)
    {
        long max = grant.MaxCells;
        if (max <= 0 || Of(selection) is not { } curve || curve.UpperCells <= (double)max * CurveOperation.SizeHeadroom) return null;
        return string.Create(CultureInfo.InvariantCulture,
            $"That curve would be far bigger than you can change at once ({max:N0} cells). Make it thinner or shorter.");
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
/// nearest <c>pos=</c>, or the last one.</item>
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
        if (!Thickness(ctx.Args, ref settings, out string? bad)) return No(RefusalCode.BadArguments, bad!);
        bool thicknessGiven = ctx.Args.Has("radius") || ctx.Args.Has("width") || ctx.Args.Has("height");
        switch (word)
        {
            case null when !thicknessGiven && !ctx.Args.Has("size") && !ctx.Args.Has(CurveSelections.PointsKey):
                return held is null
                    ? Done($"No curve yet. Left click adds points in Shaper mode or with the wand (hold and sweep to draw one), or type //curve add. Next curve: {CurveSelections.Thickness(settings, ctx.World.CellSize)}.")
                    : SelOperation.Counted(ctx, state.Selection!, s => OperationOutcome.Done($"Curve: {CurveSelections.Describe(held, s.CellCount, ctx.World.CellSize)}."));
            case null or "add" or "point" or "section":
                break;
            case "undo" or "back" or "remove":
                return Undo(ctx, held, settings);
            case "clear" or "none" or "reset":
                if (held is null) return Done("There's no curve to clear.");
                settings.Keep(state);
                state.ClearSelection();
                state.Shape = SelectionShape.Curve;
                return Done("Curve cleared. Left click adds new points.");
            case "close" or "loop" or "open" or "toggle":
                if (held is null) return No(RefusalCode.NoSelection, "Place some points first.");
                bool close = word switch { "open" => false, "toggle" => !held.Closed, _ => true };
                if (close && held.Points.Select(p => p.Cell).Distinct().Count() < 3) return No(RefusalCode.BadArguments, "A loop needs at least three points.");
                if (close == held.Closed) return Done(close ? "The curve is already a loop." : "The curve is already open.");
                return Apply(ctx, held.With(closed: close), close ? "Closed the curve into a loop." : "Opened the loop.");
            case "move":
                return Move(ctx, held);
            case "thicker" or "thinner" or "wider" or "narrower":
            {
                if (!OperationArgs.Count(ctx.Args, "steps", 1, 1, 1, 64, out int steps)) return No(RefusalCode.BadArguments, "Give how many steps as a whole number (1 to 64).");
                if (word is "thinner" or "narrower") steps = -steps;
                settings = settings.Section == CoreCurveSection.Round
                    ? settings with { Radius = Math.Clamp(settings.Radius + 0.5 * steps, CoreCurve.MinRadius, CoreCurve.MaxRadius) }
                    : settings with { Width = Math.Clamp(settings.Width + steps, CoreCurve.MinWidth, CoreCurve.MaxWidth) };
                thicknessGiven = true;
                break;
            }
            default:
                return No(RefusalCode.BadArguments, "Say what to do: add, undo, move, close, open, round, flat, thicker, thinner or clear (or give radius=, width=, height=).");
        }

        // add (with points or a cell), or settings alone (section, thickness, taper)
        state.Shape = SelectionShape.Curve;
        if (!CurveSelections.TryPoints(ctx.Args, out var sweep)) return No(RefusalCode.BadArguments, "Those points don't read as x,y,z cells.");
        bool adding = word is "add" or "point" || sweep is not null;
        if (!adding)
        {
            if (held is null)
            {
                settings.Keep(state);
                return Done($"Next curve: {CurveSelections.Thickness(settings, ctx.World.CellSize)}. Left click adds points.");
            }
            var changed = held.With(section: settings.Section, radius: settings.Radius, width: settings.Width, height: settings.Height);
            if (ctx.Args.Has("size"))
            {
                if (!Size(ctx, changed, out changed, out string sizeText)) return No(RefusalCode.BadArguments, sizeText);
                return Apply(ctx, changed, sizeText);
            }
            return Apply(ctx, changed, $"The curve is now {CurveSelections.Thickness(changed, ctx.World.CellSize)}.");
        }

        var added = new List<CellPos>();
        if (sweep is not null) added.AddRange(sweep);
        else
        {
            var cell = CellAfter(ctx.Args, 1, out bool badCell);
            if (badCell) return No(RefusalCode.BadArguments, "Give the point as three whole numbers: x y z.");
            if (cell is null)
            {
                if (!ctx.World.Available) return No(RefusalCode.Unavailable, ctx.World.WhyUnavailable);
                if (ctx.Services?.Players is not { } players || !players.TryGetPosition(ctx.Caller.Player, out var where))
                    return No(RefusalCode.BadArguments, "Stand in the world, or give the point as x y z.");
                cell = ctx.World.CellOf(where);
            }
            added.Add(cell.Value);
        }
        if (added.Count == 0) return No(RefusalCode.BadArguments, "There are no points to add.");
        var points = held?.Points.ToList() ?? [];
        bool closes = false;
        if (sweep is null && held is { Closed: false } && points.Count >= 3 && Chebyshev(added[0], points[0].Cell.ToKiln()) <= 1)
            closes = true;
        else
        {
            foreach (var c in added)
                if (points.Count == 0 || points[^1].Cell.ToKiln() != c) points.Add(new CoreCurvePoint(c.ToCore()));
            if (held is not null && points.Count == held.Points.Count) return Done("That point is already on the curve.");
        }
        if (points.Count > CoreCurve.MaxPoints) return No(RefusalCode.TooLarge, $"A curve holds at most {CoreCurve.MaxPoints} points.");
        CoreCurve made;
        try
        {
            made = held is null
                ? CoreCurve.Create(points, settings.Section, settings.Radius, settings.Width, settings.Height)
                : held.With(points: points, section: settings.Section, radius: settings.Radius, width: settings.Width, height: settings.Height,
                    closed: closes || held.Closed);
        }
        catch (Exception e) when (e is ArgumentException or OverflowException)
        {
            return No(RefusalCode.TooLarge, "That point is too far: the curve would be too big.");
        }
        if (ctx.Args.Has("size") && !Size(ctx, made, out made, out string taper)) return No(RefusalCode.BadArguments, taper);
        string text = closes ? "Closed the curve into a loop."
            : sweep is not null ? $"Added {added.Count} point{(added.Count == 1 ? "" : "s")} along your sweep."
            : $"Point {made.Points.Count} added at {ShaperText.Cell(added[0])}.";
        return Apply(ctx, made, text);
    }

    private Task<OperationOutcome> Undo(OperationContext ctx, CoreCurve? held, CurveSettings settings)
    {
        if (held is null) return No(RefusalCode.NoSelection, "There's no curve point to remove.");
        if (held.Points.Count == 1)
        {
            settings.Keep(ctx.State);
            ctx.State.ClearSelection();
            ctx.State.Shape = SelectionShape.Curve;
            return Done("Removed the last point. No points are left.");
        }
        return Apply(ctx, held.With(points: held.Points.Take(held.Points.Count - 1)), "Removed the last point.");
    }

    private Task<OperationOutcome> Move(OperationContext ctx, CoreCurve? held)
    {
        if (held is null) return No(RefusalCode.NoSelection, "Place some points first.");
        var cell = CellAfter(ctx.Args, 1, out bool badCell);
        if (badCell) return No(RefusalCode.BadArguments, "Give where to move it as three whole numbers: x y z.");
        if (cell is null)
        {
            if (ctx.Services?.Players is not { } players || !players.TryGetPosition(ctx.Caller.Player, out var where))
                return No(RefusalCode.BadArguments, "Stand where the point should go, or give it as x y z.");
            cell = ctx.World.CellOf(where);
        }
        if (!PointIndex(ctx.Args, held, cell.Value, out int index, out string? why)) return No(RefusalCode.BadArguments, why!);
        var points = held.Points.ToArray();
        points[index] = points[index] with { Cell = cell.Value.ToCore() };
        return Apply(ctx, held.With(points: points), $"Moved point {index + 1} to {ShaperText.Cell(cell.Value)}.");
    }

    // size=150 or size=+10: the named point, the one nearest pos=, or the last.
    private static bool Size(OperationContext ctx, CoreCurve curve, out CoreCurve changed, out string text)
    {
        changed = curve;
        string raw = ctx.Args.GetString("size").Trim().TrimEnd('%');
        bool relative = raw.StartsWith('+') || raw.StartsWith('-');
        if (!int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value))
        {
            text = "Give the thickness at a point as a percentage, like size=150 or size=+10.";
            return false;
        }
        var near = ctx.Args.GetCell("pos");
        if (!PointIndex(ctx.Args, curve, near, out int index, out string? why)) { text = why!; return false; }
        var points = curve.Points.ToArray();
        int size = Math.Clamp(relative ? points[index].Size + value : value, CoreCurvePoint.MinSize, CoreCurvePoint.MaxSize);
        points[index] = points[index] with { Size = size };
        try { changed = curve.With(points: points); }
        catch (Exception e) when (e is ArgumentException or OverflowException)
        {
            text = "That would make the curve too big.";
            return false;
        }
        text = string.Create(CultureInfo.InvariantCulture, $"Point {index + 1} is now {size}% as thick as the curve.");
        return true;
    }

    // point=n (from 1), else the point nearest the cell, else the last point.
    private static bool PointIndex(ShaperArgs args, CoreCurve curve, CellPos? near, out int index, out string? why)
    {
        why = null;
        index = curve.Points.Count - 1;
        if (args.Get("point") is { } p)
        {
            if (!int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n < 1 || n > curve.Points.Count)
            {
                why = $"Pick a point from 1 to {curve.Points.Count}.";
                return false;
            }
            index = n - 1;
        }
        else if (near is { } c) index = curve.Nearest(c.ToCore());
        return true;
    }

    // radius=, width=, height= in cells.
    private static bool Thickness(ShaperArgs args, ref CurveSettings s, out string? bad)
    {
        bad = null;
        if (!Number(args, "radius", CoreCurve.MinRadius, CoreCurve.MaxRadius, s.Radius, out double r)) { bad = $"The radius goes from {CoreCurve.MinRadius:0.#} to {CoreCurve.MaxRadius:0} cells."; return false; }
        if (!Number(args, "width", CoreCurve.MinWidth, CoreCurve.MaxWidth, s.Width, out double w)) { bad = $"The width goes from {CoreCurve.MinWidth:0} to {CoreCurve.MaxWidth:0} cells."; return false; }
        if (!Number(args, "height", CoreCurve.MinHeight, CoreCurve.MaxHeight, s.Height, out double h)) { bad = $"The height goes from {CoreCurve.MinHeight:0} to {CoreCurve.MaxHeight:0} cells."; return false; }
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

    private static Task<OperationOutcome> Apply(OperationContext ctx, CoreCurve curve, string said)
    {
        var selection = CoreSelection.FromCurve(curve);
        if (CurveSelections.TooBig(selection, ctx.Grant) is { } tooBig) return No(RefusalCode.TooLarge, tooBig);
        // perf-mod: the player's selection at once (a sweep's next point builds on it), its cells counted off the tick.
        ctx.State.SetSelection(selection);
        ctx.State.Shape = SelectionShape.Curve;
        CurveSettings.Of(curve).Keep(ctx.State);
        return SelOperation.Counted(ctx, selection, s =>
            OperationOutcome.Done($"{said} Curve: {CurveSelections.Describe(curve, s.CellCount, ctx.World.CellSize)}.{ShaperText.OverLimit(s, ctx.Grant)}"));
    }

    private static int Chebyshev(CellPos a, CellPos b) =>
        (int)Math.Max(Math.Abs((long)a.X - b.X), Math.Max(Math.Abs((long)a.Y - b.Y), Math.Abs((long)a.Z - b.Z)));
}
