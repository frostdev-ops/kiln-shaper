using System.Globalization;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Protocol;

namespace KilnShaper.Selections;

/// <summary>What the client knows of the player's area shape: the shape the server says new areas take, and the outline being
/// drawn (its points, in order). One immutable snapshot, swapped whole: the render thread's ghost and the panel read it.</summary>
/// <param name="Chosen">The shape new areas take (the server's <c>PlayerShaperState.Area</c>).</param>
/// <param name="Points">The outline being drawn, its points in order (empty: none).</param>
/// <param name="Drawing">An outline is being drawn (its next point adds to it).</param>
/// <param name="Revision">The selection revision the outline's points go with (0: not known).</param>
public sealed record AreaView(AreaForm Chosen, CellPos[] Points, bool Drawing, uint Revision = 0)
{
    /// <summary>Box corners, nothing drawn: a new session's.</summary>
    public static AreaView Default { get; } = new(AreaForm.Box, [], false);
}

/// <summary>The client half of the area shapes: it hears which shape the player picked (every <c>//sel &lt;shape&gt;</c> answer
/// comes to the client, typed or from the panel) and the outline points the server keeps, for the ghost and the panel's
/// guide; and while Outline is the shape, its tool (<see cref="OutlineTool"/>) takes Shaper mode's clicks and the Shaper Wand's,
/// as curve mode's does. Client main thread; <see cref="View"/> from any thread.</summary>
public sealed class AreaShapeClientFeature : IShaperClientFeature
{
    private readonly IShaperSession session;
    private readonly Func<bool> modeActive;
    private readonly Action<string> info, warn;
    private readonly HashSet<uint> sent = [];
    private readonly HashSet<uint> quiet = [];
    private volatile AreaView view = AreaView.Default;

    /// <summary>The mod's constructor (found by <see cref="ShaperFeatures.StartClient"/>).</summary>
    public AreaShapeClientFeature(ModContext context, IShaperSession session, Func<bool> modeActive)
        : this(session, modeActive, ShaperToasts.Show, ShaperToasts.Refuse) { }

    /// <summary>Tests: their own toasts.</summary>
    internal AreaShapeClientFeature(IShaperSession session, Func<bool> modeActive, Action<string> info, Action<string> warn)
    {
        this.session = session;
        this.modeActive = modeActive;
        this.info = info;
        this.warn = warn;
        Tool = new OutlineTool(session, () => view, Sent, warn);
        session.Result += Answered;
        session.Refusal += Refused;
        session.GrantChanged += GrantChanged;
        session.SelectionChanged += SelectionChanged;
    }

    /// <summary>The outline tool (Outline's clicks).</summary>
    public OutlineTool Tool { get; }

    /// <summary>The shape and the outline being drawn now. Any thread.</summary>
    public AreaView View => view;

    private bool Outline => view.Chosen == AreaForm.Outline;

    private bool Permitted => session.Connected && session.Grant.CanUse && (session.Grant.Tabs & ShaperTabs.Select) != 0;

    /// <inheritdoc/>
    public IShaperTool? ArmedTool => Outline && Permitted && modeActive() ? Tool : null;

    /// <inheritdoc/>
    public IShaperTool? WandTool => Outline && Permitted ? Tool : null;

    /// <inheritdoc/>
    /// <remarks>Esc puts the outline tool away: the next areas are boxes again, and the outline already made stays
    /// (<c>sel box keep</c>).</remarks>
    public void Disarm()
    {
        if (!Outline) return;
        view = AreaView.Default;
        Sent(session.Send("sel", new ShaperArgs().Set("shape", AreaShapes.Word(AreaForm.Box)).Set("keep", true)), true);
    }

    /// <inheritdoc/>
    /// <remarks>Another tool picked from the panel (Fill, say) works on the area: the chosen shape stays, so the clicks still
    /// add outline points.</remarks>
    public void Deselect() { }

    /// <inheritdoc/>
    /// <remarks>Outline answers are this feature's (it takes them, like every answer, as they arrive: <see cref="Answered"/>). A
    /// shape change (<c>sel</c>) is left to curve mode's feature, which answers every <c>sel</c>.</remarks>
    public bool TryCommand(string op, ShaperArgs args) => op == PolygonOperation.ClientOp;

    /// <summary>Takes a shape change or an outline answer the server handed this client.</summary>
    internal void Apply(string op, ShaperArgs args)
    {
        if (op == "sel")
        {
            if (AreaShapes.Parse(args.NamedOr("shape", 0)) is { } shape) view = new AreaView(shape, [], false);
        }
        else if (op == PolygonOperation.ClientOp && AreaShapes.TryParsePoints(args.Get(PolygonOperation.PointsKey), out var points))
        {
            uint revision = uint.TryParse(args.Get(PolygonOperation.RevisionKey), NumberStyles.None, CultureInfo.InvariantCulture, out uint r) ? r : 0;
            // An answer that arrives after a later one (counting a big outline takes a moment) changes nothing.
            if (view is { Chosen: AreaForm.Outline, Revision: not 0 and var seen } && Later(seen, revision)) return;
            view = new AreaView(AreaForm.Outline, points, args.Get(PolygonOperation.OpenKey) == "1" && points.Length > 0, revision);
        }
    }

    // Whether revision a comes after b (0: not known; they wrap, as the selection's do).
    private static bool Later(uint a, uint b) => b != 0 && unchecked(a - b) is > 0 and < 1_000_000u;

    // The area changed after the outline's last answer and nothing this feature sent is still on its way: something else (a typed
    // //shift, the card's Move, a paste) finished the outline on the server, so its points leave the ghost and the card.
    private void DropStaleDrawing()
    {
        var v = view;
        if (v.Drawing && sent.Count == 0 && Later(session.Selection.Revision, v.Revision)) view = v with { Points = [], Drawing = false };
    }

    private void Answered(ShaperResult r)
    {
        bool mine = sent.Remove(r.Id);
        bool loud = mine && (!quiet.Remove(r.Id) || r.Data?.GetBool(AreaShapes.StartsOverKey) == true);
        // Every answer the server hands the client (typed commands too) says the shape: the panel's tiles and //sel alike.
        if (r.Ok && r.Data?.Get(ClientCommand.Key) is { Length: > 0 } && ClientCommand.IsForward(r.Data, out var op, out var args)) Apply(op, args);
        DropStaleDrawing();
        if (loud && !string.IsNullOrWhiteSpace(r.Text)) info(r.Text);
    }

    private void Refused(ShaperRefusal r)
    {
        quiet.Remove(r.Id);
        if (sent.Remove(r.Id) && !string.IsNullOrWhiteSpace(r.Text)) warn(r.Text);
        DropStaleDrawing();
    }

    private void GrantChanged(ShaperGrant grant)
    {
        // A new session (or none): the server starts with boxes again, and no answer to this one will come.
        if (session.Connected) return;
        view = AreaView.Default;
        sent.Clear();
        quiet.Clear();
    }

    private void SelectionChanged(ShaperSelectionState s)
    {
        // A curve made some other way (a typed //curve add) is curve mode.
        if (s.Selection?.Shape == SelectionShape.Curve && view.Chosen != AreaForm.Curve) view = new AreaView(AreaForm.Curve, [], false);
        else DropStaleDrawing();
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

    /// <inheritdoc/>
    public void Dispose()
    {
        session.Result -= Answered;
        session.Refusal -= Refused;
        session.GrantChanged -= GrantChanged;
        session.SelectionChanged -= SelectionChanged;
        view = AreaView.Default;
    }
}

/// <summary>The outline tool, for Shaper mode and the Shaper Wand while Outline is the area shape: left click adds a point where
/// you aim, Shift + left click removes the last one, right click finishes the outline (three points or more), Shift + wheel
/// makes a finished outline taller or shorter. It only sends <c>polygon</c> (and <c>expand</c>) requests; the server keeps the
/// points. Client main thread.</summary>
public sealed class OutlineTool : IShaperTool
{
    private readonly IShaperSession session;
    private readonly Func<AreaView> view;
    private readonly Action<uint, bool> sent;
    private readonly Action<string> say;
    private readonly ReplaceDrawnArea replaceDrawn;

    /// <param name="session">Where requests go.</param>
    /// <param name="view">The outline being drawn.</param>
    /// <param name="sent">Each request's id, and whether its answer needs no toast (0: it couldn't be sent).</param>
    /// <param name="say">Tells the player something.</param>
    public OutlineTool(IShaperSession session, Func<AreaView> view, Action<uint, bool>? sent = null, Action<string>? say = null)
    {
        this.session = session;
        this.view = view;
        this.sent = sent ?? ((_, _) => { });
        this.say = say ?? (_ => { });
        replaceDrawn = new(() => Environment.TickCount64, this.say);
    }

    /// <inheritdoc/>
    /// <remarks>Another tool never puts it away, it only has the clicks first.</remarks>
    public Action? ComeBack() => static () => { };

    /// <inheritdoc/>
    public string Name => ShaperLocale.Get("tools.area.variants.polygon");

    /// <inheritdoc/>
    public string Summary => Said().Summary;

    /// <inheritdoc/>
    /// <remarks>The player's own buttons, as the Area card's guide says them.</remarks>
    public string ClickHint => Said().Click;

    /// <inheritdoc/>
    /// <remarks>What works at this point only: nothing to take back before the first corner, and no height before the third
    /// (two corners are no area yet).</remarks>
    public IReadOnlyList<ShaperHint> Hints => Said().Hints;

    // Asked for every tick: made again only for another point, another key or another language.
    private sealed record Words(int Points, ShortcutMap Keys, string Language, string Summary, string Click, IReadOnlyList<ShaperHint> Hints);
    private volatile Words? said;
    private Words Said()
    {
        int n = view().Points.Length;
        var keys = ShaperShortcuts.Display;
        string language = HandWords.Language;
        if (said is { } same && same.Points == n && ReferenceEquals(same.Keys, keys) && same.Language == language) return same;
        var hints = new List<ShaperHint> { ShaperHint.Left(ShaperLocale.Get("tools.outline.hints.add_point")) };
        if (n >= 3) hints.Add(ShaperHint.Right(ShaperLocale.Get("tools.outline.hints.finish")));
        if (n >= 1) hints.Add(ShaperHint.Left(ShaperLocale.Get("tools.outline.hints.undo_point"), "Shift"));
        if (n >= 3) hints.Add(ShaperHint.Wheel(ShaperLocale.Get("tools.outline.hints.height"), "Shift"));
        string summary = n == 0 ? Name : ShaperLocale.Get(n == 1 ? "tools.outline.summary_one" : "tools.outline.summary_other", Name, n); // text-keys: tools.outline.summary_*
        return said = new(n, keys, language, summary, AreaGuide.Strip(AreaForm.Outline), hints);
    }

    /// <inheritdoc/>
    public void Primary(ShaperToolClick click)
    {
        if (click.Repeat) return;
        if ((click.Mods & (KeyMods.Shift | KeyMods.Ctrl | KeyMods.Alt)) == KeyMods.Shift)
        {
            if (view().Points.Length == 0) say(ShaperLocale.Get("tools.outline.none_to_remove"));
            else Send(Act("undo"), quiet: false);
            return;
        }
        // With no outline being drawn this point starts a new one, and what is marked goes. So does the one being drawn when this
        // point is too far away from it.
        var v = view();
        if (v.Drawing ? AreaShapes.TooFar(click.Cell, v.Points, session.Grid.CellSize) && !replaceDrawn.Allows(v.Revision, v.Points.Length)
            : !replaceDrawn.Allows(session.Selection)) return;
        if (click.InFront is { } front) session.LineInFront = front;
        Send(Act("add").Set("pos", click.Cell), quiet: true);
    }

    /// <inheritdoc/>
    public bool Secondary(ShaperToolClick click)
    {
        var v = view();
        if (!v.Drawing)
        {
            // Nothing being drawn: say how to start (a finished outline stays; the server says so).
            if (session.Selection.Selection?.Shape == SelectionShape.PolygonPrism) Send(Act("finish"), quiet: false);
            else say(ShaperLocale.Get("tools.outline.start_first", AreaGuide.Left));
            return true;
        }
        int missing = AreaShapes.MinOutlinePoints - v.Points.Length;
        if (missing > 0) say(missing == 1 ? ShaperLocale.Get("tools.outline.one_more") : ShaperLocale.Get("tools.outline.more", missing));
        else Send(Act("finish"), quiet: false);
        return true;
    }

    /// <inheritdoc/>
    public bool TryWheel(int steps, KeyMods mods, bool vertical)
    {
        if (vertical || steps == 0 || (mods & (KeyMods.Shift | KeyMods.Ctrl | KeyMods.Alt)) != KeyMods.Shift) return false;
        if (session.Selection.Selection?.Shape != SelectionShape.PolygonPrism) return false;
        // The outline's height: its top grows or shrinks (the area card's Grow and Shrink up do the same).
        Send(new ShaperArgs().Set("cells", Math.Abs(steps)).Set("face", "up"), quiet: false, op: steps > 0 ? "expand" : "contract");
        return true;
    }

    private static ShaperArgs Act(string action) => new ShaperArgs().Set(ShaperArgs.PositionalKey(0), action);

    private void Send(ShaperArgs args, bool quiet, string op = "polygon") => sent(session.Send(op, args), quiet);
}
