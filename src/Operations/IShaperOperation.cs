using Kiln;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;

namespace KilnShaper.Operations;

/// <summary>What an operation is, for the pipeline's checks (which limits and protections apply).</summary>
[Flags]
public enum OperationTraits
{
    /// <summary>None: a state operation (selection, settings) that touches no world cell.</summary>
    None = 0,
    /// <summary>Needs a selection (the held one or the request's).</summary>
    NeedsSelection = 1 << 0,
    /// <summary>Changes the world (cells or props): base, protection and rate checks apply, and it is one undo entry.</summary>
    Edits = 1 << 1,
    /// <summary>Removes or overwrites what is there (excavate, set, cut, a Replace paste): protected objects refuse it.</summary>
    Destructive = 1 << 2,
    /// <summary>Places, moves or removes props: the group's "no props" refuses it.</summary>
    Props = 1 << 3,
    /// <summary>A brush stroke: the brush rate limit applies instead of the operations limit.</summary>
    Brush = 1 << 4,
    /// <summary>Brings in a schematic from outside the server's library: the group's "no schematic import" refuses it.</summary>
    Import = 1 << 5,
    /// <summary>Does not count against the operations-per-minute limit (selection edits, undo, redo).</summary>
    Free = 1 << 6,
    /// <summary>Allowed for a player without <c>shaper.use</c> (reading what one may do).</summary>
    Public = 1 << 7,
    /// <summary>Only reads (lists, catalogues, history, kept areas): its own per-player budget
    /// (<see cref="Server.RequestPipeline.ReadBurst"/> at once, <see cref="Server.RequestPipeline.ReadsPerMinute"/> a minute),
    /// apart from the edit budget, so opening a tab never makes the next edit "too fast".</summary>
    Read = 1 << 8,
    /// <summary>Pours or drains water. It takes nothing away, so protected objects don't count, but protected zones do.</summary>
    Water = 1 << 9,
}

/// <summary>Where an operation will change the world, for the pipeline's checks before it runs.</summary>
/// <param name="Box">The cells it may change (the bounds; may hold cells it leaves alone), or null for none, or when it only knows
/// them once it is planned: then it asks <see cref="OperationContext.PlanCheck"/> or <see cref="OperationContext.AreaCheck"/>
/// itself.</param>
/// <param name="Cells">How many cells it touches (for the size limit; the selection's count for a fill).</param>
public readonly record struct OperationFootprint(CellBox? Box, long Cells)
{
    /// <summary>The existing entities this edit may change. Null checks every protected object in the area; an exact
    /// set checks only those entities. Unknown protected objects always refuse the edit unless the admin opts in.</summary>
    public IReadOnlySet<EntityId>? ProtectedTargets { get; init; }

    /// <summary>protect-scope: the cells this edit really reaches when they are fewer than <see cref="Box"/>'s (a curve,
    /// sphere, cylinder or outline fills only part of its box). Null: every cell of the box. The pipeline then counts a base
    /// or a protected object only when these cells reach it, and "own bases only" needs every one of them covered.</summary>
    public FootprintScope? Scope { get; init; }

    /// <summary>Where the edit takes and places objects one by one, so an undo or redo can ask the zones there again. Null:
    /// none, or they are covered with the area's cells.</summary>
    public IReadOnlyList<ObjectPlace>? Objects { get; init; }

    /// <summary>The objects around the box with their bodies, when the operation has measured them already (a Site fit preview):
    /// the check for protected objects doesn't measure them again. Null: it does.</summary>
    public IReadOnlyList<Kiln.PropGeometry>? Bodies { get; init; }

    /// <summary>Whether the edit takes ground or blocks out of any of these cells of its box's top layer, for the protected
    /// objects that stand right on them. Null: it may. An operation that never does says <see cref="Server.OnTop.Never"/>, one that
    /// asks <see cref="OperationContext.OnTop"/> with its plan says <see cref="Server.OnTop.OncePlanned"/>.</summary>
    public Func<CellBox, bool>? Takes { get; init; }

    /// <summary>For an undo or redo: the protected objects that stood right on top of the area when the edit was made
    /// (<see cref="OperationContext.StoodOnTop"/>). It gives them back the ground they stood on then, so they don't stop it. One
    /// that was turned since does: it may stand on what the edit made.</summary>
    internal IReadOnlySet<StandingObject>? StoodThen { get; init; }

    /// <summary>For an edit without a <see cref="Box"/> yet: the box it looks for its cells in, which has to be in the world.</summary>
    public CellBox? Searched { get; init; }

    /// <summary>No world change.</summary>
    public static OperationFootprint None => new(null, 0);

    /// <summary>A selection's footprint.</summary>
    public static OperationFootprint Of(ISelection s) => new(s.Bounds, s.CellCount);
}

/// <summary>One spot where an edit changes an object.</summary>
/// <param name="At">The object's position.</param>
/// <param name="Taken">The edit takes the object that was there (false: it places one).</param>
public readonly record struct ObjectPlace(WorldPosition At, bool Taken);

/// <summary>protect-scope: the cells an edit on a shaped selection is checked by. It changes only the selection's own, and bases go by
/// those. Zones and protected objects count from <paramref name="Border"/> cells around them on (inside the selection's bounds).
/// <paramref name="Extra"/>: the boxes of objects the edit takes, which may lie past the bounds.</summary>
/// <param name="Selection">The selection the edit acts on, or the cells its finished plan changes (<see cref="Ops.ChangedCells"/>).</param>
/// <param name="Border">Cells around the selection the edit reads.</param>
/// <param name="Extra">More boxes the edit reaches, or null.</param>
public sealed record FootprintScope(ISelection Selection, int Border, IReadOnlyList<CellBox>? Extra = null);

/// <summary>What an operation answers: a result for the client, or a refusal with a code and plain words.</summary>
/// <param name="Ok">It ran.</param>
/// <param name="Code">Why not (<see cref="RefusalCode.None"/> when <paramref name="Ok"/>).</param>
/// <param name="Text">What happened or why not, in plain words.</param>
/// <param name="CellsChanged">Cells changed.</param>
/// <param name="JournalId">Kiln.Build's journal id of its undo entry, or 0.</param>
/// <param name="Data">Values for the panel.</param>
/// <param name="Names">The items its sentences name (<see cref="OperationContext.Named"/>; the pipeline adds them).</param>
public sealed record OperationOutcome(bool Ok, RefusalCode Code, string Text, long CellsChanged = 0, long JournalId = 0,
    ShaperArgs? Data = null, IReadOnlyList<AnswerName>? Names = null)
{
    /// <summary>It ran.</summary>
    public static OperationOutcome Done(string text, long cells = 0, long journal = 0, ShaperArgs? data = null) =>
        new(true, RefusalCode.None, text, cells, journal, data);

    /// <summary>It did not run.</summary>
    public static OperationOutcome Refused(RefusalCode code, string text) => new(false, code, text);

    /// <summary>far-shapes: refused because too little memory is free, and more could be: the pipeline then names the player's own undo
    /// steps when they take up much of it.</summary>
    internal bool ForMemory { get; init; }

    /// <summary>The outcome of a job: <paramref name="done"/> when it wrote everything, else why it stopped, in
    /// <paramref name="language"/> (the asking player's, <see cref="OperationContext.Language"/>).</summary>
    public static OperationOutcome FromJob(JobOutcome job, string done, string? language)
    {
        if (job.Succeeded)
            return Done(job.NotUndoable ? done + " " + ShaperLocale.In(language, "ops.job.not_undoable") : done, job.CellsChanged, job.JournalId);
        // perf-mod: what a chunked write managed stays as one undo entry (and is kept like any edit).
        if (job.Partial && job.CellsChanged > 0)
            return Done(job.Canceled || string.IsNullOrWhiteSpace(job.Reason)
                    ? job.NotUndoable ? ShaperLocale.In(language, "ops.job.stopped_partway_no_undo", job.CellsChanged)
                        : ShaperLocale.In(language, "ops.job.stopped_partway", job.CellsChanged)
                    : job.NotUndoable ? ShaperLocale.In(language, "ops.job.stopped_partway_because_no_undo", job.Reason.TrimEnd('.'), job.CellsChanged)
                        : ShaperLocale.In(language, "ops.job.stopped_partway_because", job.Reason.TrimEnd('.'), job.CellsChanged),
                job.CellsChanged, job.JournalId);
        if (job.Partial && job.Canceled) return Refused(RefusalCode.Failed, ShaperLocale.In(language, "errors.canceled_nothing_changed"));
        if (job.Canceled)
            return Refused(RefusalCode.Failed, job.RollbackComplete ? ShaperLocale.In(language, "ops.job.canceled_put_back")
                : ShaperLocale.In(language, "ops.job.canceled_not_all_put_back"));
        return Refused(RefusalCode.WorldRefused, string.IsNullOrWhiteSpace(job.Reason) ? ShaperLocale.In(language, "ops.job.world_refused") : job.Reason);
    }
}

/// <summary>perf-mod: an operation whose <see cref="IShaperOperation.Footprint"/> needs slow, pure work first (a blueprint's
/// first decode). The pipeline waits for it before the footprint and every check after it, so the work runs off the tick
/// and the footprint, still worked out on the tick, finds it done.</summary>
public interface IShaperWarmUp
{
    /// <summary>The work, or null when there is none (the usual case: the request goes on at once, as before). Tick thread.
    /// A failure is not reported from here: the footprint, then without the work done, refuses in words as it always did.</summary>
    Task? WarmUp(OperationContext context);
}

/// <summary>One Shaper operation: <c>set</c>, <c>replace</c>, <c>copy</c>, <c>pos1</c>, <c>undo</c>... Each lane adds its
/// operations to the <see cref="OperationRegistry"/>; the server's request pipeline checks permission, limits, bases and
/// protected objects from <see cref="Traits"/>, <see cref="PermissionNode"/>, <see cref="Tab"/> and
/// <see cref="Footprint"/>, then calls <see cref="RunAsync"/> on the tick thread. An operation never checks rights
/// itself and never writes the world except through <see cref="OperationContext.World"/> (Kiln.Build with the player's
/// owner and the request's Kept/Temporary switch).</summary>
public interface IShaperOperation
{
    /// <summary>The id commands and requests use (lower case, no spaces): <c>set</c>, <c>pos1</c>.</summary>
    string Id { get; }

    /// <summary>The name players see ("Fill", "Corner 1").</summary>
    string DisplayName { get; }

    /// <summary>What <paramref name="request"/> is called in undo, History and every answer, in <paramref name="language"/>:
    /// the name on the tile that sends it ("Solid box", "Clear"). The operation's own name when it has only one.</summary>
    string NameFor(ShaperRequest request, string? language) => OperationText.Name(this, language);

    /// <summary>The panel tab it belongs to (a group's allowed tabs gate it).</summary>
    ShaperTabs Tab { get; }

    /// <summary>What it does, for the checks.</summary>
    OperationTraits Traits { get; }

    /// <summary>Request-specific rights and budget declarations; defaults to the operation's traits.</summary>
    OperationTraits TraitsFor(ShaperRequest request) => Traits;

    /// <summary>The id of another operation that answers this request instead, or null (s4-water: <c>set water</c> and
    /// <c>fill water</c> go to the water operations). The pipeline asks once, before any check, so every check, the
    /// permission node included, is the other operation's. Additive seam: defaults to null.</summary>
    string? HandOff(ShaperRequest request) => null;

    /// <summary>A permission node needed besides <c>shaper.use</c> (<c>shaper.props</c>, <c>shaper.zones</c>), or null.</summary>
    string? PermissionNode { get; }

    /// <summary>A one-line usage for <c>/sh help</c> ("set &lt;material&gt;").</summary>
    string Usage { get; }

    /// <summary>Whether it can answer a preview (<see cref="RequestFlags.Preview"/>). The pipeline refuses a preview of
    /// an operation without it and never runs it. An operation that says yes must, when
    /// <see cref="OperationContext.PreviewOnly"/> is set, change nothing: no world cell, no prop, no journal entry, no
    /// item or chest, no kept area; it only reads and sends preview pages or data.</summary>
    bool SupportsPreview => false;

    /// <summary>Where it will change the world, decided before it runs; a refusal (bad arguments, nothing selected)
    /// stops the request here.</summary>
    OperationFootprint Footprint(OperationContext context, out OperationOutcome? refusal);

    /// <summary>Runs it (tick thread). Long edits take many ticks and report progress through the context.</summary>
    Task<OperationOutcome> RunAsync(OperationContext context);
}

/// <summary>Everything an operation gets: who asked, what, the player's server state and the world.</summary>
public sealed class OperationContext
{
    /// <summary>Builds a context (the pipeline does this).</summary>
    public OperationContext(ShaperCaller caller, ShaperRequest request, PlayerShaperState state, IShaperWorld world,
        ShaperGrant grant, ISelection? selection, Action<ShaperProgress>? progress, Action<ShaperPreviewPage>? preview,
        CancellationToken cancel, ShaperServices? services = null, Func<Task>? nextTick = null)
    {
        Caller = caller;
        Request = request;
        State = state;
        World = world;
        Grant = grant;
        Selection = selection;
        this.progress = progress;
        this.preview = preview;
        Cancel = cancel;
        Services = services;
        this.nextTick = nextTick ?? (static async () => await Task.Yield());
    }

    private readonly Action<ShaperProgress>? progress;
    private readonly Action<ShaperPreviewPage>? preview;
    private readonly Func<Task> nextTick;

    /// <summary>The server's services (settings, guard, locator, kept areas), or null in a bare test.</summary>
    public ShaperServices? Services { get; }

    /// <summary>Who asked.</summary>
    public ShaperCaller Caller { get; }

    /// <summary>The request (its id, arguments, flags, seed).</summary>
    public ShaperRequest Request { get; }

    /// <summary>The request's arguments.</summary>
    public ShaperArgs Args => Request.Args;

    /// <summary>The player's server state (corners, selection, clipboard, history owner).</summary>
    public PlayerShaperState State { get; }

    /// <summary>The language the asking player reads (their client's game language; English when it never said one): what
    /// an operation's answer is written in, <c>ShaperLocale.In(context.Language, "key", ...)</c>.</summary>
    public string Language => State.Language ?? ShaperLocale.English;

    /// <summary>The items the answer names so far (<see cref="Named"/>). A context made for a part of the same request shares
    /// its list.</summary>
    public List<AnswerName> Names { get; init; } = [];

    /// <summary>Notes that the answer calls <paramref name="item"/> <paramref name="name"/>, so that the panel can say it in the
    /// player's language (<see cref="AnswerNames"/>). Returns the name, for the sentence.</summary>
    public string Named(string name, ItemId item)
    {
        AnswerNames.Add(Names, name, item);
        return name;
    }

    /// <summary>A material's name for the answer: the one commands take (<see cref="Ops.KernelArgs.MaterialName"/>), noted as
    /// <see cref="Named"/> does. A ground Shaper named itself (lava) reads in the player's language, and as no item.</summary>
    public string MaterialName(byte material) =>
        Tools.ShaperMaterials.Current.Given(material) ? Tools.GroundNames.In(Language, material)
        : Named(Ops.KernelArgs.MaterialName(material), Services?.Materials.NamedAfter(material) ?? default);

    /// <summary>The world, through Kiln.Build (or a fake in tests).</summary>
    public IShaperWorld World { get; }

    /// <summary>What the player may do.</summary>
    public ShaperGrant Grant { get; }

    /// <summary>The selection this request uses (the request's own, else the held one), or null.</summary>
    public ISelection? Selection { get; }

    /// <summary>Canceled when the player cancels, leaves, or the server stops.</summary>
    public CancellationToken Cancel { get; }

    /// <summary>Whether this request only previews.</summary>
    public bool PreviewOnly => (Request.Flags & RequestFlags.Preview) != 0;

    /// <summary>The player's permission check behind <see cref="Has"/>. The pipeline sets it (admins have every node).</summary>
    public Func<string, bool>? NodeCheck { get; init; }

    /// <summary>Whether the player has a permission node, for answers that depend on it (help, water.status). Without
    /// <see cref="NodeCheck"/> (a context built by hand) only an admin grant has nodes.</summary>
    public bool Has(string node) => NodeCheck?.Invoke(node) ?? Grant.Admin;

    /// <summary>The pipeline's own checks on where an edit works (bases, own bases only, protected objects), for an operation
    /// that learns its area only while it runs: the refusal in the player's language, or null when they may change it. The
    /// traits say what kind of edit it is, the flags carry "include protected". Null in a context built by hand. Tick
    /// thread.</summary>
    public Func<OperationFootprint, OperationTraits, RequestFlags, OperationOutcome?>? AreaCheck { get; init; }

    /// <summary><see cref="AreaCheck"/> for this edit itself, once it is planned (its footprint had no box): the refusal, or null.
    /// From then on the edit goes by the planned cells: whether it works in a base, the area its undo is checked with, the chunks
    /// it keeps. The operation gives its whole box with the planned cells as its <see cref="OperationFootprint.Scope"/> (things are
    /// looked for in the box, and count when the cells reach them), and the box around the cells it changes with a border of at
    /// least one. It asks before it answers a preview and before anything is paid or written. Null in a context built by hand:
    /// then the footprint must have its box. Tick thread.</summary>
    public Func<OperationFootprint, CellBox, OperationOutcome?>? PlanCheck { get; internal set; }

    /// <summary>The protected objects that stand right on top of the edit's area, when it said
    /// <see cref="Server.OnTop.OncePlanned"/>; null when there are none. The operation shows it everything it is about to change,
    /// before it answers a preview and before anything is paid or written.</summary>
    internal OnTop? OnTop { get; set; }

    /// <summary>The protected objects the pipeline found right on top of the edit's area, whether the edit takes anything from under them
    /// or not, for its undo (<see cref="OperationFootprint.StoodThen"/>).</summary>
    internal HashSet<StandingObject> StoodOnTop { get; init; } = [];

    /// <summary>The edit settings for Kiln.Build: the player's history owner, Kept or Temporary, bases and protection as
    /// the pipeline allowed them.</summary>
    public EditSettings Edit { get; internal set; } = EditSettings.Default;

    /// <summary>Reports a job's progress to the player.</summary>
    public void Progress(ShaperJobState state, long done, long total, string text) =>
        progress?.Invoke(new ShaperProgress(Request.Id, state, done, total, text));

    /// <summary>Sends one preview page to the player.</summary>
    public void Preview(ShaperPreviewPage page) => preview?.Invoke(page);

    /// <summary>Sends a surface (K3, <c>Build.Surface</c>) to the player as preview pages of one colour.</summary>
    public int Preview(BuildSurface surface, PreviewKind kind)
    {
        int n = 0;
        foreach (var page in PreviewPages.Split(Request.Id, surface.Pages(ShaperProtocol.PreviewPageBytes), kind, World.CellSize, World.Origin))
        {
            Preview(page);
            n++;
        }
        return n;
    }

    /// <summary>Waits for the next server tick.</summary>
    public Task NextTick() => nextTick();

    /// <summary>Runs pure work off the tick (perf-mod: Kiln's task pool through <see cref="ShaperServices.Tasks"/>, inline
    /// without one) and continues on the tick with its result. The work gets the request's cancellation and may only touch
    /// what it was handed: no Kiln tick-only API, no player state.</summary>
    public Task<T> OffTick<T>(string name, Func<CancellationToken, T> work) =>
        (Services?.Tasks ?? InlineShaperTasks.Instance).Run(name, work, Cancel);

    /// <summary><see cref="OffTick"/> for work that takes much memory and only makes something new: it is done once more when the memory
    /// runs out (<see cref="Share.BlueprintMemory.Twice"/>).</summary>
    internal Task<T> OffTickTwice<T>(string name, Func<CancellationToken, T> work) => OffTick(name, cancel => Share.BlueprintMemory.Twice(() => work(cancel), cancel));

    /// <summary>perf-mod: how many <see cref="OffTick"/> calls may run at once (Kiln runs two tasks per mod; 1 inline).</summary>
    public int Parallelism => Services?.Tasks is { OffTick: true } tasks ? Math.Max(1, tasks.Parallelism) : 1;

    /// <summary>perf-mod: an area of up to this many cell tests (<see cref="ISelection.ScanCells"/>) and cells in its box is counted on
    /// the tick at once, in microseconds; a bigger one goes to a Kiln task.</summary>
    public const long InlineScanCells = 1 << 16;

    /// <summary>perf-mod: counts a selection's cells when they aren't known yet: a small one here at once, a big one off the tick
    /// (<see cref="Server.AreaCounts"/>: one at a time per player). Its <see cref="ISelection.CellCount"/> answers at once afterwards.
    /// Returns it. An area past the edge of the world stays uncounted: nothing can be done with it, and it can be any size.</summary>
    /// <param name="selection">The area.</param>
    /// <param name="whileMarked">Only wanted as long as it is the area the player has marked.</param>
    /// <exception cref="OperationCanceledException">The request was stopped, or the area replaced, before it was counted.</exception>
    public Task<ISelection> Counted(ISelection selection, bool whileMarked = false)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (selection.CellCountKnown) return Task.FromResult(selection);
        if (IsSmall(selection))
        {
            _ = selection.CellCount;
            return Task.FromResult(selection);
        }
        return PastTheEdge(selection) ? Task.FromResult(selection) : OffTickCount();

        async Task<ISelection> OffTickCount()
        {
            await State.Counts.Count(selection, Services?.Tasks ?? InlineShaperTasks.Instance,
                whileMarked && ReferenceEquals(selection, State.Selection), Cancel);
            return selection;
        }
    }

    /// <summary>The refusal for work that needs to know how many cells <paramref name="selection"/> has when <see cref="Counted"/> left it
    /// uncounted: it goes past the edge of the world, or its count was stopped. Null: they are known.</summary>
    public OperationOutcome? NotCounted(ISelection selection) =>
        selection.CellCountKnown || IsSmall(selection) ? null
        : PastTheEdge(selection) ? OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(Language, "errors.past_the_edge"))
        : OperationOutcome.Refused(RefusalCode.Failed, ShaperLocale.In(Language, "errors.canceled_nothing_changed"));

    // The box bounds it too: a curve's ScanCells is its estimate, (length + 1) × its cross-section, which a short, thick one (one
    // point: a ball) is far over.
    private static bool IsSmall(ISelection s) => s.ScanCells <= InlineScanCells && s.Bounds.Count <= InlineScanCells;

    /// <summary>Whether an area goes past the edge of the world.</summary>
    internal bool PastTheEdge(ISelection s) => World.Extent is { } world && SafeCells.PastTheEdge(s.Bounds, world);

    /// <summary>perf-mod (box-cap review): set by the request pipeline; takes from the player's budget for a shape about to
    /// be counted, and gives the refusal when it is spent.</summary>
    public Func<ISelection, string?>? CountCharge { get; init; }

    /// <summary>perf-mod (box-cap review): before a new curve, sphere, cylinder or outline is counted (a box or a shape
    /// counted once never is), one from the player's read budget; null when taken (or nothing charges), else why not.</summary>
    public string? ChargeCount(ISelection selection) => selection.CellCountKnown ? null : CountCharge?.Invoke(selection);

    /// <summary>Ticks between an edit's progress messages (about 3 a second at 30 ticks a second).</summary>
    public const int ProgressEveryTicks = 10;
}
