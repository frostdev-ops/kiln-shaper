using System.Globalization;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Protocol;
using CoreCurve = KilnShaper.Core.Selections.Curve;
using CoreCurveSection = KilnShaper.Core.Selections.CurveSection;
using CoreFreehand = KilnShaper.Core.Selections.CurveFreehand;

namespace KilnShaper.Selections;

/// <summary>Curve mode on the client (s7-curve): while it is on, Shaper mode's clicks and the Shaper Wand's add, move and
/// remove curve points instead of setting corners (<see cref="CurveTool"/>). <c>//sel curve</c> (or the panel's Curve tile)
/// turns it on, another shape turns it off, and so does Esc in Shaper mode. A curve selection arriving from elsewhere (a
/// typed <c>//curve add</c>) turns it on too. Client main thread.</summary>
public sealed class CurveClientFeature : IShaperClientFeature
{
    private readonly IShaperSession session;
    private readonly Func<bool> modeActive;
    private readonly Action<string> info, warn;
    private readonly HashSet<uint> sent = [];
    private readonly HashSet<uint> quiet = [];
    private volatile bool on;
    private bool hadCurve;

    /// <summary>The mod's constructor (found by <see cref="ShaperFeatures.StartClient"/>).</summary>
    public CurveClientFeature(ModContext context, IShaperSession session, Func<bool> modeActive)
        : this(session, modeActive, ShaperToasts.Show, ShaperToasts.Refuse) { }

    /// <summary>Tests: their own toasts.</summary>
    internal CurveClientFeature(IShaperSession session, Func<bool> modeActive, Action<string> info, Action<string> warn)
    {
        this.session = session;
        this.modeActive = modeActive;
        this.info = info;
        this.warn = warn;
        Tool = new CurveTool(session, Sent, warn) { Again = () => Set(true) };
        hadCurve = session.Selection.Selection?.Shape == SelectionShape.Curve;
        session.SelectionChanged += SelectionChanged;
        session.GrantChanged += GrantChanged;
        session.Result += Answered;
        session.Refusal += Refused;
    }

    /// <summary>The curve tool (its swept path draws while held).</summary>
    public CurveTool Tool { get; }

    /// <summary>Curve mode is on: clicks place curve points.</summary>
    public bool On => on;

    /// <inheritdoc/>
    public IShaperTool? ArmedTool => on && Permitted && modeActive() ? Tool : null;

    private bool Permitted => session.Connected && session.Grant.CanUse && (session.Grant.Tabs & ShaperTabs.Select) != 0;

    /// <inheritdoc/>
    public IShaperTool? WandTool => on && Permitted ? Tool : null;

    /// <summary>Turns curve mode on or off (a held sweep is dropped when it goes off).</summary>
    public void Set(bool value)
    {
        if (!value) Tool.Cancel();
        on = value;
    }

    /// <inheritdoc/>
    public void Disarm() => Set(false);

    /// <inheritdoc/>
    public bool TryCommand(string op, ShaperArgs args)
    {
        // The server hands every shape change of //sel here: curve turns the mode on, any other shape turns it off.
        if (op != "sel") return false;
        string word = args.NamedOr("shape", 0)?.Trim().ToLowerInvariant() ?? "";
        session.PutOtherToolsAway(this);
        Tool.Cancel();
        Set(word is "curve" or "curves" or "path");
        return true;
    }

    private void SelectionChanged(ShaperSelectionState s)
    {
        if (s.Selection is not { } w) return; // cleared: the mode stays as it was (the next point starts a new curve)
        bool curve = w.Shape == SelectionShape.Curve;
        if (curve && !hadCurve)
        {
            session.PutOtherToolsAway(this);
            Set(true);
        }
        else if (!curve) Set(false);
        hadCurve = curve;
    }

    private void GrantChanged(ShaperGrant grant)
    {
        // A new session (or none): the server starts with boxes again, and no answer to this one will come.
        if (session.Connected) return;
        Set(false);
        hadCurve = false;
        sent.Clear();
        quiet.Clear();
    }

    private void Sent(uint id, bool quietResult)
    {
        if (id == 0)
        {
            warn(ShaperLocale.Get("toasts.no_server"));
            return;
        }
        sent.Add(id);
        if (quietResult) quiet.Add(id);
    }

    private void Answered(ShaperResult r)
    {
        if (!sent.Remove(r.Id)) return;
        if ((!quiet.Remove(r.Id) || r.Data?.GetBool(AreaShapes.StartsOverKey) == true) && !string.IsNullOrWhiteSpace(r.Text)) info(r.Text);
    }

    private void Refused(ShaperRefusal r)
    {
        quiet.Remove(r.Id);
        if (sent.Remove(r.Id) && !string.IsNullOrWhiteSpace(r.Text)) warn(r.Text);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        session.SelectionChanged -= SelectionChanged;
        session.GrantChanged -= GrantChanged;
        session.Result -= Answered;
        session.Refusal -= Refused;
        Tool.Cancel();
        on = false;
    }
}

/// <summary>The curve tool (s7-curve), for Shaper mode and the Shaper Wand. Left click adds a point where you aim; held and
/// swept, it records the aimed cells and sends them thinned as one free curve when the button comes up. Shift + left click
/// removes the last point, right click moves the nearest point to the aim, Shift + right click closes or opens the loop.
/// Shift + wheel makes it thicker or thinner, Alt + wheel makes the curve bigger or smaller around the point nearest the aim.
/// It only sends <c>curve</c> requests; the server checks and keeps the curve. Client main thread.</summary>
public sealed class CurveTool : IShaperTool
{
    /// <summary>How often a held sweep reads the aim (capped by the player's strokes per second).</summary>
    public const double SweepPerSecond = 30;

    /// <summary>The most cells one sweep records (minutes of sweeping).</summary>
    public const int MaxSweepCells = 4096;

    /// <summary>A press whose aim moved this far (cells, on any axis) from where it began is a sweep, not a click.</summary>
    public const int SweepCells = 2;

    /// <summary>How much one Alt + wheel notch changes a point's size (percent).</summary>
    public const int SizeStep = 10;

    private readonly IShaperSession session;
    private readonly Action<uint, bool> sent;
    private readonly Action<string> say;
    private readonly ReplaceDrawnArea replaceDrawn;
    private readonly List<CellPos> stroke = [];
    private volatile CellPos[] pending = [];
    private bool stroking;

    /// <param name="session">Where requests go.</param>
    /// <param name="sent">Each request's id, and whether its answer needs no toast (0: it couldn't be sent).</param>
    /// <param name="say">Tells the player something.</param>
    public CurveTool(IShaperSession session, Action<uint, bool>? sent = null, Action<string>? say = null)
    {
        this.session = session;
        this.sent = sent ?? ((_, _) => { });
        this.say = say ?? (_ => { });
        replaceDrawn = new(() => Environment.TickCount64, this.say);
    }

    /// <summary>Turns curve mode on again; the points are the marked curve's, so nothing else is kept.</summary>
    internal Action? Again { get; init; }

    /// <inheritdoc/>
    public Action? ComeBack() => Again;

    /// <inheritdoc/>
    public string Name => ShaperLocale.Get("tools.area.variants.curve");

    /// <inheritdoc/>
    public string ClickHint => ShaperLocale.Get("tools.curve.click_hint");

    /// <inheritdoc/>
    public double RepeatPerSecond => SweepPerSecond;

    /// <inheritdoc/>
    /// <remarks>Before the first point there is nothing to move, to take back or to make thicker.</remarks>
    public IReadOnlyList<ShaperHint> Hints
    {
        get
        {
            bool begun = Points > 0;
            string language = HandWords.Language;
            if (hints is { } kept && kept.Begun == begun && kept.Language == language) return kept.Is;
            var row = new List<ShaperHint> { ShaperHint.Left(ShaperLocale.Get("tools.curve.hints.add_point")) };
            if (begun)
            {
                row.Add(ShaperHint.Right(ShaperLocale.Get("tools.curve.hints.move_point")));
                row.Add(ShaperHint.Left(ShaperLocale.Get("tools.curve.hints.undo_point"), "Shift"));
                row.Add(ShaperHint.Wheel(ShaperLocale.Get("tools.curve.hints.thickness"), "Shift"));
            }
            hints = (begun, language, row);
            return row;
        }
    }
    private (bool Begun, string Language, IReadOnlyList<ShaperHint> Is)? hints; // asked for every tick

    /// <summary>The cells the held sweep has recorded so far (empty while not sweeping). Any thread.</summary>
    public IReadOnlyList<CellPos> Pending => pending;

    /// <summary>A sweep is being recorded.</summary>
    public bool Sweeping => stroking;

    /// <inheritdoc/>
    public void Primary(ShaperToolClick click)
    {
        if (click.Repeat)
        {
            if (stroking && stroke.Count < MaxSweepCells && click.Cell != stroke[^1])
            {
                stroke.Add(click.Cell);
                pending = [.. stroke];
            }
            return;
        }
        Finish();
        if ((click.Mods & (KeyMods.Shift | KeyMods.Ctrl | KeyMods.Alt)) == KeyMods.Shift)
        {
            Send(Act("undo"), quiet: false);
            return;
        }
        if (click.InFront is { } front) session.LineInFront = front;
        stroking = true;
        stroke.Clear();
        stroke.Add(click.Cell);
        pending = [click.Cell];
    }

    /// <inheritdoc/>
    public bool Secondary(ShaperToolClick click)
    {
        if ((click.Mods & (KeyMods.Shift | KeyMods.Ctrl | KeyMods.Alt)) == KeyMods.Shift) Send(Act("toggle"), quiet: false);
        else if (Points == 0) say(ShaperLocale.Get("tools.curve.add_first"));
        else if (Continues([click.Cell]) || replaceDrawn.Allows(session.Selection))
        {
            if (click.InFront is { } front) session.LineInFront = front;
            Send(Act("move").Set("pos", click.Cell), quiet: true);
        }
        return true;
    }

    /// <inheritdoc/>
    public void Released() => Finish();

    /// <inheritdoc/>
    public bool TryWheel(int steps, KeyMods mods, bool vertical)
    {
        if (vertical || steps == 0) return false;
        switch (mods & (KeyMods.Shift | KeyMods.Ctrl | KeyMods.Alt))
        {
            case KeyMods.Shift:
                if (Points == 0) return false;
                Send(Act(steps > 0 ? "thicker" : "thinner").Set(ShaperArgs.PositionalKey(1), Math.Abs(steps)), quiet: false);
                return true;
            case KeyMods.Alt:
                if (Points == 0) return false;
                var args = new ShaperArgs().Set("size", (steps > 0 ? "+" : "-") + (Math.Abs(steps) * SizeStep).ToString(CultureInfo.InvariantCulture));
                if (session.Aim is { } aim) args.Set("pos", aim);
                Send(args, quiet: false);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Drops a held sweep without sending it (curve mode off).</summary>
    public void Cancel()
    {
        stroking = false;
        stroke.Clear();
        pending = [];
    }

    /// <summary>What a finished press sends: one point for a click, the thinned path for a sweep. Null: nothing.
    /// <paramref name="room"/> is how many points the curve can still take.</summary>
    public static IReadOnlyList<CellPos>? PointsOf(IReadOnlyList<CellPos> pressed, int room)
    {
        if (pressed.Count == 0) return null;
        var first = pressed[0];
        bool swept = pressed.Any(c => Math.Max(Math.Abs(c.X - first.X), Math.Max(Math.Abs(c.Y - first.Y), Math.Abs(c.Z - first.Z))) >= SweepCells);
        if (!swept) return [first];
        var core = pressed.Select(c => new Core.CellPos(c.X, c.Y, c.Z)).ToList();
        return [.. CoreFreehand.Thin(core, maxPoints: Math.Max(2, room)).Select(c => new CellPos(c.X, c.Y, c.Z))];
    }

    private void Finish()
    {
        if (!stroking) return;
        stroking = false;
        var pressed = stroke.ToArray();
        stroke.Clear();
        pending = [];
        if (PointsOf(pressed, CoreCurve.MaxPoints - Points) is not { } points) return;
        if (!Continues(points) && !replaceDrawn.Allows(session.Selection)) return;
        if (points.Count == 1) Send(Act("add").Set("pos", points[0]), quiet: true);
        else Send(CurveSelections.SetPoints(Act("add"), points), quiet: false);
    }

    // Whether these points go on with the held curve. One too far from all before it starts a new one, as the server says too
    // (CurveOperation), and the held curve goes.
    private bool Continues(IReadOnlyList<CellPos> added)
    {
        if (Points == 0) return true;
        var all = session.Selection.Selection!.Curve!.Points.Select(p => p.Cell).ToList();
        foreach (var cell in added)
        {
            if (AreaShapes.TooFar(cell, all, session.Grid.CellSize)) return false;
            all.Add(cell);
        }
        return true;
    }

    // The points of the curve held now (0: none, or the selection isn't a curve).
    private int Points => session.Selection.Selection is { Shape: SelectionShape.Curve, Curve: { } c } ? c.Points.Count : 0;

    private static ShaperArgs Act(string action) => new ShaperArgs().Set(ShaperArgs.PositionalKey(0), action);

    private void Send(ShaperArgs args, bool quiet) => sent(session.Send("curve", args), quiet);
}

/// <summary>What the client draws for a curve selection (s7-curve), worked out once per selection: the path as a line, the
/// points as markers, and four rails along the region's edges (a flat curve: its two sides at the bottom and the top; a round
/// one: left, right, over and under). World positions; pure, so the tests check it.</summary>
public sealed class CurveDisplay
{
    /// <summary>The most line segments the path and each rail draw with.</summary>
    public const int MaxSegments = 512;

    private CurveDisplay(IReadOnlyList<WorldPosition> line, IReadOnlyList<IReadOnlyList<WorldPosition>> rails, IReadOnlyList<WorldPosition> points,
        string label, WorldPosition top)
    {
        Line = line;
        Rails = rails;
        Points = points;
        Label = label;
        Top = top;
    }

    /// <summary>The path through the points (a closed curve ends where it starts).</summary>
    public IReadOnlyList<WorldPosition> Line { get; }

    /// <summary>The region's edges along the path.</summary>
    public IReadOnlyList<IReadOnlyList<WorldPosition>> Rails { get; }

    /// <summary>The points' centres, in order (the first is the loop's start).</summary>
    public IReadOnlyList<WorldPosition> Points { get; }

    /// <summary>"Curve · 4 points · 1,234 cells".</summary>
    public string Label { get; }

    /// <summary>Where the label goes: over the middle of the curve's box.</summary>
    public WorldPosition Top { get; }

    /// <summary>The label's words.</summary>
    public static string LabelOf(int points, bool closed, long cells) =>
        // 0: the server didn't count them.
        ShaperLocale.Get(cells == 0 ? "tools.curve.label_uncounted" : "tools.curve.label", // text-keys: tools.curve.label, tools.curve.label_uncounted
            points == 1 ? ShaperLocale.Get("tools.curve.describe.point") : ShaperLocale.Get("tools.curve.describe.points", points),
            closed ? ShaperLocale.Get("tools.curve.label_loop") : "", cells);

    /// <summary>The drawing for <paramref name="wire"/> on <paramref name="grid"/>; null when it isn't a curve or doesn't
    /// fit together.</summary>
    public static CurveDisplay? Of(SelectionWire wire, long cells, ShaperGrid grid)
    {
        if (wire.Shape != SelectionShape.Curve || wire.Curve is null) return null;
        CoreCurve curve;
        try
        {
            curve = Adapters.CoreSelection.CurveOf(wire.Curve);
        }
        catch (Exception e) when (e is ArgumentException or OverflowException)
        {
            return null;
        }
        var path = curve.Path;
        int stride = Math.Max(1, (path.Count + MaxSegments - 1) / MaxSegments);
        var picked = new List<int>();
        for (int i = 0; i < path.Count; i += stride) picked.Add(i);
        if (picked[^1] != path.Count - 1) picked.Add(path.Count - 1);
        double cs = grid.CellSize;
        WorldPosition At(double x, double y, double z) =>
            new(grid.Origin.X + (x + 0.5) * cs, grid.Origin.Y + (y + 0.5) * cs, grid.Origin.Z + (z + 0.5) * cs);
        var line = picked.Select(i => At(path[i].X, path[i].Y, path[i].Z)).ToArray();
        var rails = new List<WorldPosition>[] { new(picked.Count), new(picked.Count), new(picked.Count), new(picked.Count) };
        foreach (int i in picked)
        {
            var v = path[i];
            var (tx, ty, tz) = Tangent(path, i, curve.Closed);
            // The level side: across the path, flat (straight up and down paths take the x axis).
            double sx = -tz, sz = tx, sl = Math.Sqrt(sx * sx + sz * sz);
            if (sl < 1e-9) { sx = 1; sz = 0; } else { sx /= sl; sz /= sl; }
            if (curve.Section == CoreCurveSection.Flat)
            {
                // The band's floor is the bottom face of the path's cells; its roof is the height above that.
                double half = curve.Width * v.Size / 2, bottom = v.Y - 0.5, top = bottom + curve.Height;
                rails[0].Add(At(v.X + sx * half, bottom, v.Z + sz * half));
                rails[1].Add(At(v.X - sx * half, bottom, v.Z - sz * half));
                rails[2].Add(At(v.X + sx * half, top, v.Z + sz * half));
                rails[3].Add(At(v.X - sx * half, top, v.Z - sz * half));
            }
            else
            {
                double r = curve.Radius * v.Size;
                // Over and under: square to the path and to the level side.
                double ux = sz * ty, uy = sx * tz - sz * tx, uz = -sx * ty, ul = Math.Sqrt(ux * ux + uy * uy + uz * uz);
                if (ul < 1e-9) { ux = 0; uy = 1; uz = 0; } else { ux /= ul; uy /= ul; uz /= ul; }
                if (uy < 0) { ux = -ux; uy = -uy; uz = -uz; }
                rails[0].Add(At(v.X + sx * r, v.Y, v.Z + sz * r));
                rails[1].Add(At(v.X - sx * r, v.Y, v.Z - sz * r));
                rails[2].Add(At(v.X + ux * r, v.Y + uy * r, v.Z + uz * r));
                rails[3].Add(At(v.X - ux * r, v.Y - uy * r, v.Z - uz * r));
            }
        }
        var points = curve.Points.Select(p => grid.CenterOf(new CellPos(p.Cell.X, p.Cell.Y, p.Cell.Z))).ToArray();
        var b = curve.Bounds;
        var topAt = new WorldPosition(grid.Origin.X + (b.X + b.SizeX / 2.0) * cs, grid.Origin.Y + (b.Y + b.SizeY) * cs,
            grid.Origin.Z + (b.Z + b.SizeZ / 2.0) * cs);
        return new CurveDisplay(line, rails, points, LabelOf(curve.Points.Count, curve.Closed, cells), topAt);
    }

    private static (double X, double Y, double Z) Tangent(IReadOnlyList<Core.Selections.CurveVertex> path, int i, bool closed)
    {
        int n = path.Count;
        if (n < 2) return (1, 0, 0);
        int a = i - 1, c = i + 1;
        if (closed)
        {
            // The last vertex repeats the first: wrap past it.
            if (a < 0) a = n - 2;
            if (c > n - 1) c = 1;
        }
        a = Math.Max(a, 0);
        c = Math.Min(c, n - 1);
        double x = path[c].X - path[a].X, y = path[c].Y - path[a].Y, z = path[c].Z - path[a].Z, l = Math.Sqrt(x * x + y * y + z * z);
        return l < 1e-9 ? (1, 0, 0) : (x / l, y / l, z / l);
    }
}
