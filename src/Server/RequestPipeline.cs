using System.Globalization;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.Server;

/// <summary>Where the pipeline sends what is not the request's answer: job progress, preview pages, selection changes.
/// The server sends them over the channel (or straight to the hosting game's own client); tests record them.</summary>
public interface IShaperReplies
{
    /// <summary>A job's progress.</summary>
    void Progress(EntityId player, ShaperProgress progress);

    /// <summary>One preview page.</summary>
    void Preview(EntityId player, ShaperPreviewPage page);

    /// <summary>The player's selection changed.</summary>
    void Selection(EntityId player, ShaperSelectionState state);
}

/// <summary>The server's single path for every Shaper request, from the panel, Shaper mode or a command. It decides
/// whether the request may run, in this order, and answers the first "no" in plain words:
/// the operation exists → the player may use Shaper (<c>shaper.use</c>) → their group allows the operation's tab → they
/// hold its extra node → a preview is only asked of an operation that has one → props / schematic import / refunds /
/// "include protected" are theirs → there is a selection when
/// it needs one → that selection is inside the world → the world can be edited → no job of theirs is running (an edit next
/// to an edit, a copy or save next to another) → the rate limit → the operation's own footprint check, which can read a lot →
/// the area it works on is inside the world → the size limit → every base it touches is one they may build in (K12), and
/// inside them with "own bases only" → no protected zone and no protected object in the way. Then it runs the operation with the player's history owner and the
/// request's Kept/Temporary switch. Tick thread.</summary>
public sealed class RequestPipeline
{
    private readonly Dictionary<uint, PlayerShaperState> states = [];
    // Players who left while an edit, undo or redo of theirs still ran: it can still commit into the history of their entity
    // id, which the next player gets, or put itself back from it. That id's requests wait until it ended and its history was
    // dropped (Run).
    private readonly Dictionary<uint, PlayerShaperState> retiring = [];
    private int session; // grows when the server stops: what still ends then belongs to no world's kept-area list
    private readonly Dictionary<uint, AutomaticPreviewQueue> automaticPreviews = [];
    private readonly IShaperReplies replies;
    private readonly Func<long> clockMs;
    private readonly Func<Task>? nextTick;

    /// <summary>Builds the pipeline.</summary>
    /// <param name="services">The server's services (world, guard, settings, operations).</param>
    /// <param name="policy">Permissions and limit groups.</param>
    /// <param name="replies">Where progress, previews and selection changes go.</param>
    /// <param name="clockMs">Milliseconds for the rate limits (default: <see cref="Environment.TickCount64"/>).</param>
    /// <param name="nextTick">Waits a server tick (default: a yield).</param>
    public RequestPipeline(ShaperServices services, ShaperPolicy policy, IShaperReplies replies, Func<long>? clockMs = null,
        Func<Task>? nextTick = null)
    {
        Services = services;
        Policy = policy;
        this.replies = replies;
        this.clockMs = clockMs ?? (() => Environment.TickCount64);
        this.nextTick = nextTick;
    }

    /// <summary>The services.</summary>
    public ShaperServices Services { get; }

    /// <summary>The policy.</summary>
    public ShaperPolicy Policy { get; }

    /// <summary>Previews a player may ask for in a burst, and per second after it.</summary>
    public const int PreviewBurst = 6, PreviewsPerSecond = 3;

    /// <summary>Read-only requests a player may send in a burst, and per minute after it (admins: no limit).</summary>
    public const int ReadBurst = 12, ReadsPerMinute = 60;

    /// <summary>Changes refused at once that give a player their turn back, in a burst and per minute after it: an altar in the
    /// way or a mistyped material must not use up the few changes a small tier has. More than that cost a turn like any
    /// change, because the checks cost the server too, and so does one that had to read or count a lot first.</summary>
    public const int RefusalBurst = 12, RefusalsPerMinute = 60;

    /// <summary>The player's state (made on first use).</summary>
    public PlayerShaperState StateOf(EntityId player)
    {
        if (!states.TryGetValue(player.Value, out var s)) states[player.Value] = s = new PlayerShaperState(player);
        return s;
    }

    /// <summary>Keeps the game language <paramref name="player"/>'s client said (<see cref="ShaperLanguage"/>), for the
    /// texts the server sends them. True when it changed; a tag that isn't one (<see cref="ShaperLanguage.TryNormalize"/>)
    /// changes nothing.</summary>
    public bool SetLanguage(EntityId player, string? language)
    {
        if (ShaperLanguage.TryNormalize(language) is not { } tag) return false;
        var state = StateOf(player);
        if (state.Language == tag) return false;
        state.Language = tag;
        return true;
    }

    /// <summary>The player's state, if they have one.</summary>
    public bool TryGetState(EntityId player, out PlayerShaperState state) => states.TryGetValue(player.Value, out state!);

    /// <summary>What the player may do now; also sets their rate limits from it.</summary>
    public ShaperGrant Grant(EntityId player)
    {
        var s = StateOf(player);
        var grant = Policy.GrantFor(player, s.Language);
        int perMinute = grant.CanUse ? grant.OpsPerMinute : 0;
        s.Ops.Configure(perMinute <= 0 ? 0 : Math.Max(1, (int)Math.Ceiling(perMinute / 6.0)), perMinute / 60.0);
        int strokes = grant.CanUse ? grant.StrokesPerSecond : 0;
        s.Strokes.Configure(strokes, strokes);
        s.Previews.Configure(grant.Admin ? 0 : PreviewBurst, PreviewsPerSecond);
        s.Reads.Configure(grant.Admin ? 0 : ReadBurst, ReadsPerMinute / 60.0);
        s.Refusals.Configure(RefusalBurst, RefusalsPerMinute / 60.0);
        return grant;
    }

    /// <summary>Checks and runs one request. Never throws: a failure is a refusal with <see cref="RefusalCode.Failed"/>.</summary>
    public Task<OperationOutcome> Submit(ShaperCaller caller, ShaperRequest request)
    {
        try
        {
            bool automatic = request.Flags.HasFlag(RequestFlags.Preview) && request.Args.GetBool("preview.auto");
            // This is transport scheduling metadata, not part of a plan or its frozen fingerprint.
            if (request.Args.Has("preview.auto"))
            {
                var clean = new ShaperArgs();
                foreach (var (key, value) in request.Args.Items)
                    if (key != "preview.auto") clean.Set(key, value);
                request = request with { Args = clean };
            }
            if (!automatic)
            {
                if (request.Flags.HasFlag(RequestFlags.Preview) && automaticPreviews.TryGetValue(caller.Player.Value, out var older)) older.Supersede();
                return SubmitCore(caller, request);
            }
            if (!automaticPreviews.TryGetValue(caller.Player.Value, out var queue))
                automaticPreviews[caller.Player.Value] = queue = new(nextTick ?? YieldTick, () => LanguageOf(caller.Player));
            return queue.Submit(superseded => SubmitCore(caller, request, automatic: true, superseded), request.Id);
        }
        catch (Exception e)
        {
            Services.Log($"Shaper request '{request.Op}' from {caller.Name} failed: {e}");
            return Task.FromResult(OperationOutcome.Refused(RefusalCode.Failed, ShaperLocale.In(LanguageOf(caller.Player), "errors.something_went_wrong")));
        }
    }

    private static async Task YieldTick() => await Task.Yield();

    private Task<OperationOutcome> SubmitCore(ShaperCaller caller, ShaperRequest request, bool automatic = false,
        CancellationToken superseded = default)
    {
        var player = caller.Player;
        if (retiring.TryGetValue(player.Value, out var leaving))
        {
            string said = TryGetState(player, out var joined) ? joined.Language ?? ShaperLocale.English : leaving.Language ?? ShaperLocale.English;
            return No(RefusalCode.Busy, ShaperLocale.In(said, "errors.edit_still_finishing"));
        }
        var state = StateOf(player);
        if (caller.SteamId != 0) state.SteamId = caller.SteamId;
        string language = state.Language ?? ShaperLocale.English;
        // A client that said hello with another protocol version can't read what the answer may carry (a curve, since 2):
        // nothing runs for it, and it hears what to do. 0 is a player whose client never said hello (a typed command).
        if (state.Protocol != 0 && state.Protocol != ShaperProtocol.Version)
            return No(RefusalCode.ProtocolMismatch, ShaperProtocol.MismatchIn(language));
        if (!Services.Registry.TryGet(request.Op, out var op))
            return No(RefusalCode.UnknownOperation, ShaperLocale.In(language, "errors.unknown_action", request.Op));
        // One hop: an operation may name another that answers this request (set water -> water.set).
        if (op.HandOff(request) is { } other && !other.Equals(op.Id, StringComparison.OrdinalIgnoreCase) &&
            Services.Registry.TryGet(other, out var next))
            op = next;
        var traits = op.TraitsFor(request);
        var grant = Grant(player);
        if (!grant.CanUse && (traits & OperationTraits.Public) == 0) return No(RefusalCode.NoPermission, grant.Text);
        if (op.Tab != ShaperTabs.None && (grant.Tabs & op.Tab) == 0 && (traits & OperationTraits.Public) == 0)
            return No(RefusalCode.TabNotAllowed, ShaperLocale.In(language, "errors.tab_not_allowed", op.NameFor(request, language)));
        if (op.PermissionNode is { } node && !grant.Admin && !Policy.Permissions.Has(player, node))
            return No(RefusalCode.NoPermission, ShaperLocale.In(language, "errors.no_permission", op.NameFor(request, language)));
        var flags = request.Flags;
        if ((flags & RequestFlags.Preview) != 0 && !op.SupportsPreview)
            return No(RefusalCode.NoPreview, ShaperLocale.In(language, "errors.no_preview", op.NameFor(request, language)));
        if ((traits & OperationTraits.Props) != 0 && !grant.Props)
            return No(RefusalCode.NoProps, ShaperLocale.In(language, "errors.no_props"));
        if ((traits & OperationTraits.Import) != 0 && !grant.Import)
            return No(RefusalCode.NoImport, ShaperLocale.In(language, "errors.no_import"));
        if ((flags & RequestFlags.Refund) != 0 && !grant.Admin && !Policy.Permissions.Has(player, ShaperNodes.PropsRefund))
            return No(RefusalCode.NoPermission, ShaperLocale.In(language, "errors.no_refund"));
        if ((flags & RequestFlags.IncludeProtected) != 0 && !grant.Admin)
            return No(RefusalCode.NoPermission, ShaperLocale.In(language, "errors.include_protected_admins_only"));

        ISelection? selection = state.Selection;
        if (request.Selection is { } wire)
        {
            // perf-mod: the held selection when the request carries that one (the panel sends it with every preview), so it is
            // counted once.
            if (state.Selection is { } held && wire.Equals(held.ToWire())) selection = held;
            else
            {
                selection = SelectionFactory.TryCreate(wire, out var why, out bool spread, language);
                if (selection is null) return No(spread ? RefusalCode.TooLarge : RefusalCode.BadArguments, why);
            }
            // s7-curve review, box-cap: a whole shape from the client gets the box cap (in TryCreate) and the same size check
            // as //curve, before anything counts its cells.
            if (SelectionLimits.TooBig(selection, grant, language) is { } tooBig) return No(RefusalCode.TooLarge, tooBig);
        }
        if ((traits & OperationTraits.NeedsSelection) != 0 && selection is null)
            return No(RefusalCode.NoSelection, caller.FromCommand ? ShaperLocale.In(language, "errors.no_selection_typed") : ShaperLocale.In(language, "errors.no_selection"));

        bool edits = (traits & OperationTraits.Edits) != 0, preview = (flags & RequestFlags.Preview) != 0;
        // Kiln's undo/redo can wait in its global queue before selecting an entry, then run over several ticks.
        // Keep this player's edit slot for that whole wait, not just for ordinary edits.
        bool changes = !preview && (edits || op.Id is "undo" or "redo");
        // An area that isn't there costs nothing: refused before anything counts, lists or reads its cells. A selection edit
        // (free) may still work on one, to make it smaller.
        if ((traits & (OperationTraits.NeedsSelection | OperationTraits.Free)) == OperationTraits.NeedsSelection && PastTheEdge(selection!.Bounds, language) is { } edge)
            return No(RefusalCode.BadArguments, edge);
        if (edits && !Services.World.Available)
            return No(RefusalCode.Unavailable, Services.World.WhyUnavailableIn(language));
        if ((changes || op.Id is "undo" or "redo" or "history") && (state.Job ?? state.WarmingUp) is not null)
            return No(RefusalCode.Busy, caller.FromCommand ? ShaperLocale.In(language, "errors.still_running_typed") : ShaperLocale.In(language, "errors.still_running"));
        // One read of a whole area at a time: a copy, a Blueprint save or a preview somebody asked for (an undo's only reads the
        // history).
        const OperationTraits WholeArea = OperationTraits.Read | OperationTraits.NeedsSelection;
        bool reads = !automatic && (preview && op.Id is not ("undo" or "redo") || (traits & WholeArea) == WholeArea);
        if (reads && state.AreaRead is { Preview: false })
            return No(RefusalCode.Busy, ShaperLocale.In(language, "errors.still_copying"));

        // perf-mod: an automatic preview also stops when a newer one replaces it.
        var cts = superseded.CanBeCanceled ? CancellationTokenSource.CreateLinkedTokenSource(superseded) : new CancellationTokenSource();
        var stood = new HashSet<StandingObject>();
        var ctx = new OperationContext(caller, request, state, Services.World, grant, selection,
            p => replies.Progress(player, p), p => replies.Preview(player, p), cts.Token, Services, nextTick)
        {
            NodeCheck = node => grant.Admin || Policy.Permissions.Has(player, node),
            AreaCheck = (area, kind, with) => CheckArea(caller, grant, area, kind, with, language, [], stood),
            StoodOnTop = stood,
            // perf-mod (box-cap review): a new shape to count takes from the read budget first; brush-rated requests (curve
            // points) are paced by the stroke rate already.
            CountCharge = (traits & OperationTraits.Brush) != 0 ? null : _ => ChargeCount(state),
            // Before the footprint, which already asks it (the object tools: do zones count?). Whether it works in a base is only
            // known after the checks.
            Edit = new EditSettings(caller.HistoryOwner, player, (flags & RequestFlags.Temporary) != 0, InBases: false,
                grant.Admin && (flags & RequestFlags.IncludeProtected) != 0, op.NameFor(request, language)),
        };
        // perf-mod: slow, pure work the footprint needs (counting a curve's cells, a blueprint's first decode) runs off the
        // tick first. Selection edits (free) charge and count their own selection after making it, so quick ones stay in order.
        bool counts = (traits & OperationTraits.Free) == 0 && ((traits & OperationTraits.NeedsSelection) != 0 || request.Selection is not null);
        if (counts && selection is not null && ctx.ChargeCount(selection) is { } busy)
        {
            cts.Dispose();
            return No(RefusalCode.RateLimited, busy);
        }
        // Before the warm-up and the footprint, which can read a lot. A change refused without all that gets its turn back
        // (Refusals).
        if (!(automatic && preview) && !TakeRate(state, traits, preview, out var rate))
        {
            cts.Dispose();
            return No(RefusalCode.RateLimited, rate);
        }

        var job = new ActiveJob(request.Id, op.Id, cts) { Preview = preview, BrushStroke = changes ? BrushStrokeHistory.StrokeOf(request) : 0 };
        if (reads)
        {
            if (state.AreaRead is { } older)
            {
                older.Superseded = preview ? "errors.preview.replaced" : "errors.preview.stopped";
                CancelQuietly(older);
            }
            state.AreaRead = job;
        }
        bool prepared = false; // it read or counted something that took a while, or it ran
        return Go();

        async Task<OperationOutcome> Go()
        {
            if (!changes) state.Reading.Add(job);
            OperationOutcome outcome;
            try
            {
                var pending = WarmUp(op, ctx, counts);
                prepared = pending is { IsCompleted: false };
                outcome = prepared && !await WarmedUp(pending!, player, state, job, changes)
                    ? OperationOutcome.Refused(RefusalCode.Failed, ShaperLocale.In(language, "errors.canceled_nothing_changed"))
                    : counts && (traits & OperationTraits.NeedsSelection) != 0 && ctx.NotCounted(selection!) is { } stopped ? stopped
                    : await Checked();
            }
            catch (OutOfMemoryException) { outcome = NoMemory(op, ctx); }
            // Submit's own catch may be long gone here: a check that throws must still answer the player.
            catch (Exception e)
            {
                Services.Log($"Shaper request '{request.Op}' from {caller.Name} failed: {e}");
                outcome = OperationOutcome.Refused(RefusalCode.Failed, ShaperLocale.In(language, "errors.something_went_wrong"));
            }
            finally
            {
                state.Reading.Remove(job);
                if (ReferenceEquals(state.AreaRead, job)) state.AreaRead = null;
                cts.Dispose();
            }
            if (state.OwesSelection) replies.Selection(player, state.Snapshot());
            if (outcome.ForMemory && FullHistory(ctx))
                outcome = outcome with { Text = outcome.Text + " " + ShaperLocale.In(language, "errors.no_memory_history") };
            if (ctx.Names.Count > 0) outcome = outcome with { Names = ctx.Names };
            if (!prepared && !outcome.Ok && BucketFor(state, traits, preview) == state.Ops && state.Refusals.TryTake(clockMs())) state.Ops.GiveBack();
            return job.Superseded is { } why && !outcome.Ok ? OperationOutcome.Refused(RefusalCode.Busy, ShaperLocale.In(language, why)) : outcome; // text-keys: errors.preview.replaced, errors.preview.stopped
        }

        Task<OperationOutcome> Checked()
        {
            var baseAreas = new List<CellBox>();
            bool waited = prepared;
            // Before the footprint: an operation leaves these checks to its plan only when there is somebody to ask then.
            ctx.PlanCheck = (planned, changed) =>
            {
                if (CheckArea(caller, grant, planned, traits, flags, language, baseAreas, stood) is { } no) return TurnBack(no);
                // Not every base in the box: without this Kiln itself refuses a write that touches one. It looks at the box around
                // what it writes, so a base only that box meets has to count.
                ctx.Edit = ctx.Edit with { InBases = baseAreas.Any(b => BoxMath.Overlaps(b, changed)) };
                job.Footprint = planned;
                if (edits && !preview) HistoryAreas.Note(ctx, planned, traits);
                return null;
            };
            // It cost no more than a preview, and those have a budget of their own: the turn comes back, as from the checks before the run.
            OperationOutcome TurnBack(OperationOutcome no)
            {
                prepared = waited;
                return no;
            }
            var footprint = op.Footprint(ctx, out var refusal);
            if (refusal is not null) return Task.FromResult(refusal);
            if ((footprint.Box ?? footprint.Searched) is { } area)
            {
                if (PastTheEdge(area, language) is { } outside) return No(RefusalCode.BadArguments, outside);
                if (!Services.World.Available) return No(RefusalCode.Unavailable, Services.World.WhyUnavailableIn(language));
            }
            // An operation counts its box in a plain long; one too big for that is over every limit.
            long cells = footprint.Box is { } all && SafeCells.Count(all) == long.MaxValue ? long.MaxValue : footprint.Cells;
            if (grant.MaxCells > 0 && cells > grant.MaxCells)
                return No(RefusalCode.TooLarge, ShaperLocale.In(language, "errors.too_many_cells", cells, grant.MaxCells));

            var onTop = new List<(GuardedObject Object, CellBox Under)>();
            if ((edits || preview) && CheckArea(caller, grant, footprint, traits, flags, language, baseAreas, stood, onTop) is { } inTheWay)
                return Task.FromResult(inTheWay);
            if (onTop.Count > 0) ctx.OnTop = new OnTop(onTop, losing => TurnBack(ObjectsInTheWay(Services, player, grant, caller.FromCommand, language, losing, traits)));
            ctx.Edit = ctx.Edit with { InBases = baseAreas.Count > 0 };
            if (edits || op.Id is "undo" or "redo") EnsureHistory(state);
            BrushStrokeHistory.Before(state, request, op.Id, traits);
            // Undo and redo check the area of the edit they reverse; Kiln's history doesn't tell it.
            if (edits && !preview) HistoryAreas.Open(state, Services.World, request, footprint with { StoodThen = stood }, traits, ctx.Edit.IncludeProtected);
            prepared = true;
            return Run(op, ctx, state, job, changes, footprint, baseAreas, caller);
        }
    }

    /// <summary>"That is past the edge of the world" for an area the world doesn't have, else null. Not a size limit: a whole map
    /// is fine.</summary>
    private string? PastTheEdge(CellBox box, string language) =>
        Services.World.Extent is { } world && SafeCells.PastTheEdge(box, world) ? ShaperLocale.In(language, "errors.past_the_edge") : null;

    /// <summary>The checks on where an edit works: other players' bases, "own bases only", and the protected zones and objects
    /// (Flame Altars, chests with items) a <see cref="OperationTraits.Destructive"/> edit would reach. The refusal, or null when
    /// <paramref name="caller"/> may change <paramref name="footprint"/>; the bases it touches are added to
    /// <paramref name="baseAreas"/>. Every edit and preview with an area goes through it before it runs, and an operation that learns
    /// its area later asks it through <see cref="OperationContext.AreaCheck"/> or <see cref="OperationContext.PlanCheck"/>. Tick
    /// thread. <paramref name="stood"/> gets the protected objects right on top of the area.</summary>
    private OperationOutcome? CheckArea(ShaperCaller caller, ShaperGrant grant, OperationFootprint footprint, OperationTraits traits,
        RequestFlags flags, string language, List<CellBox> baseAreas, HashSet<StandingObject> stood,
        List<(GuardedObject Object, CellBox Under)>? onTop = null)
    {
        if (footprint.Box is not { IsEmpty: false } box) return null;
        var player = caller.Player;
        // Kiln looks at the columns beside water too, when it is poured and when a pour or a drain is undone.
        int sides = (traits & OperationTraits.Water) != 0 ? Services.Guard.WaterSides : 0;
        var touched = Services.Guard.BasesTouching(player, FootprintReach.Beside(box, sides), language);
        // protect-scope: a curve, sphere, cylinder or outline is checked by the cells it really reaches, not its
        // whole box (an altar or base inside the rectangle around a long curve no longer refuses it).
        var reach = FootprintReach.For(footprint);
        var wide = sides == 0 ? reach : FootprintReach.For(footprint, sides: sides);
        // Only a refusal needs it, and a held brush asks for every dab.
        (WorldPosition Player, double Metres)? sight = null;
        bool looked = false;
        TouchedBase? closed = null;
        // Kiln takes a change in the row that touches a base for one in it. A copy changes nothing: only what is in the base counts.
        bool reads = (traits & OperationTraits.Read) != 0;
        foreach (var t in touched)
        {
            baseAreas.Add(t.Area);
            if (grant.Admin || (grant.Bases && t.MayBuild) || (wide is not null ? !wide.Reaches(reads ? t.Inside : t.Area, written: true) : reads && !t.Holds(box))) continue;
            if (closed is null || (Sight() is { } here && Distance(t.Area, here.Player) < Distance(closed.Area, here.Player))) closed = t;
        }
        if (closed is not null)
            return OperationOutcome.Refused(RefusalCode.Base,
                Sight() is { } near && !(Distance(closed.Area, near.Player) <= near.Metres) ? ShaperLocale.In(language, "errors.protected.far")
                : !grant.Bases ? ShaperLocale.In(language, "errors.bases.reaches_into", closed.Name)
                : string.IsNullOrWhiteSpace(closed.Reason) ? ShaperLocale.In(language, "errors.bases.cant_build_in", closed.Name)
                : closed.Reason);
        if (!grant.Admin && grant.OwnBasesOnly && !(reach?.Covered(OwnAreas(touched)) ?? Covered(box, OwnAreas(touched))))
            return OperationOutcome.Refused(RefusalCode.OutsideOwnBases, ShaperLocale.In(language, "errors.bases.keep_inside"));
        bool includeProtected = grant.Admin && (flags & RequestFlags.IncludeProtected) != 0;
        // Kiln checks each write against the zones too, before 33.26 only at points up to 4 m apart, so it can miss a small one. Asked
        // first, an edit that only partly reaches into a zone also changes nothing and costs nothing. Objects are checked one by
        // one where they stand (IPropWorld.MayChange, HistoryAreas).
        if ((traits & (OperationTraits.Destructive | OperationTraits.Water)) != 0 && (traits & OperationTraits.Props) == 0 && !includeProtected &&
            ZoneIn(box) is { } zone)
            return Sight() is not { } s ? InTheWay(zone) : InSight(box, s) is { IsEmpty: false } part && ZoneIn(part) is { } seen ? InTheWay(seen) : TooFar();
        if ((traits & OperationTraits.Destructive) != 0 && !includeProtected)
        {
            // brush-stutter: a held brush asks for every dab, so its check stays the light one (no bodies measured).
            bool dab = (traits & OperationTraits.Brush) != 0;
            // An edit of cells is asked what it takes from under the objects on top of its area; the object tools change no ground.
            bool cells = (traits & OperationTraits.Props) == 0;
            var searched = cells ? OnTop.WithTop(box) : box;
            var found = dab ? Services.Guard.ProtectedAt(searched, language) : Services.Guard.ProtectedIn(searched, language, footprint.Bodies);
            var prot = found.Where(p => p.Entity.IsNone || InItsWay(p)).ToArray();
            if (prot.Length > 0) return ObjectsInTheWay(Services, player, grant, caller.FromCommand, language, prot, traits);

            bool InItsWay(GuardedObject p)
            {
                if (footprint.ProtectedTargets is { } targets && !targets.Contains(p.Entity)) return false;
                if (!cells || OnTop.Below(p, box, Services.World) is not { } under) return reach is null || reach.Reaches(p, Services.World);
                if (under.IsEmpty) return false;
                stood.Add(p.Standing);
                if (footprint.Takes == OnTop.Never || footprint.StoodThen?.Contains(p.Standing) == true) return false;
                if (footprint.Takes != OnTop.OncePlanned || onTop is null) return footprint.Takes?.Invoke(under) != false;
                onTop.Add((p, under));
                return false;
            }
        }
        return null;

        (WorldPosition Player, double Metres)? Sight()
        {
            if (looked) return sight;
            looked = true;
            return sight = SightOf(Services, player, grant);
        }

        string? ZoneIn(CellBox area) =>
            Services.Guard.ZoneDenying(player, FootprintReach.Beside(area, sides), reach is null ? null : FootprintReach.For(footprint, sides: sides), language);

        OperationOutcome TooFar() => OperationOutcome.Refused(RefusalCode.Protected, ShaperLocale.In(language, "errors.protected.far"));

        OperationOutcome InTheWay(string what) => RequestPipeline.InTheWay(grant, caller.FromCommand, language, what, traits);
    }

    /// <summary>The refusal for protected objects: it names the nearest of those the player can see. <paramref name="typed"/>: as in
    /// <see cref="InTheWay(ShaperGrant, bool, string, string, OperationTraits)"/>.</summary>
    internal static OperationOutcome ObjectsInTheWay(ShaperServices services, EntityId player, ShaperGrant grant, bool typed, string language, GuardedObject[] objects,
        OperationTraits traits = OperationTraits.None)
    {
        if (SightOf(services, player, grant) is { } near)
            objects = objects.Where(p => p.Entity.IsNone || Distance(p.Position, near.Player) <= near.Metres).ToArray();
        if (objects.Length == 0) return OperationOutcome.Refused(RefusalCode.Protected, ShaperLocale.In(language, "errors.protected.far"));
        string named = Located(services, Nearest(services, objects, player), player, language);
        return InTheWay(grant, typed, language,
            objects.Length > 1 ? ShaperLocale.In(language, "errors.protected.and_more", named, objects.Length - 1) : named, traits);
    }

    /// <summary>The refusal for something protected, by its name. protect-scope: an admin reads how to change it anyway, a typed
    /// command (<paramref name="typed"/>) about -p, the panel about its switch: it goes off after a change, but stays on with a brush
    /// (<paramref name="traits"/>).</summary>
    internal static OperationOutcome InTheWay(ShaperGrant grant, bool typed, string language, string what, OperationTraits traits = OperationTraits.None) =>
        OperationOutcome.Refused(RefusalCode.Protected, ShaperLocale.In(language, !grant.Admin ? "errors.protected.in_the_way" // text-keys: errors.protected.in_the_way*
            : typed ? "errors.protected.in_the_way_admin_typed"
            : (traits & OperationTraits.Brush) != 0 ? "errors.protected.in_the_way_admin_brush"
            : "errors.protected.in_the_way_admin", what));

    /// <summary>How far from the player a refusal still names what is in the way, when the tier's brush has no reach of its own.</summary>
    public const double NamedWithinMetres = 128;

    /// <summary>Where the player stands and how far a refusal may tell them what is there: their brush's reach. Farther away it
    /// only says that something protected is in the area, so nobody finds bases, altars and full chests by asking about a huge
    /// box. Null: names everything (an admin; a player who can't be found).</summary>
    private static (WorldPosition Player, double Metres)? SightOf(ShaperServices services, EntityId player, ShaperGrant grant)
    {
        if (grant.Admin || !services.Players.TryGetPosition(player, out var at)) return null;
        return (at, services.Settings.Find(grant.Group) is { BrushReachMetres: > 0 and var reach } ? reach : NamedWithinMetres);
    }

    /// <summary>Whether an operation's own refusal may tell this player what stands at <paramref name="at"/>: the same limit
    /// (<see cref="NamedWithinMetres"/>) as the pipeline's words.</summary>
    internal static bool MayName(OperationContext ctx, WorldPosition at) =>
        ctx.Services is not { } services || SightOf(services, ctx.Caller.Player, ctx.Grant) is not { } sight || Distance(at, sight.Player) <= sight.Metres;

    // The part of a box within the player's sight (a cube around them).
    private CellBox InSight(CellBox box, (WorldPosition Player, double Metres) sight)
    {
        var (at, r) = sight;
        var low = Services.World.CellOf(new WorldPosition(at.X - r, at.Y - r, at.Z - r));
        var high = Services.World.CellOf(new WorldPosition(at.X + r, at.Y + r, at.Z + r));
        long x = Math.Max(box.X, low.X), y = Math.Max(box.Y, low.Y), z = Math.Max(box.Z, low.Z);
        static long Size(long first, int start, int size, int last) => Math.Max(0, Math.Min((long)start + size, (long)last + 1) - first);
        return new CellBox((int)x, (int)y, (int)z, (int)Size(x, box.X, box.SizeX, high.X), (int)Size(y, box.Y, box.SizeY, high.Y), (int)Size(z, box.Z, box.SizeZ, high.Z));
    }

    // From a point to the nearest point of a box (0 inside it).
    private double Distance(CellBox box, WorldPosition at)
    {
        var low = Services.World.CornerOf(box.Min);
        double cell = Services.World.CellSize;
        static double Off(double p, double start, double size) => Math.Max(0, Math.Max(start - p, p - start - size));
        return Distance(at, new WorldPosition(at.X + Off(at.X, low.X, box.SizeX * cell), at.Y + Off(at.Y, low.Y, box.SizeY * cell), at.Z + Off(at.Z, low.Z, box.SizeZ * cell)));
    }

    /// <summary>perf-mod: the work before a request's checks: its selection's cells counted when it uses the selection and
    /// they aren't known yet (for a preview only while the player has it marked), then the operation's own
    /// <see cref="IShaperWarmUp"/>. Null or completed: nothing to wait for.</summary>
    private static Task? WarmUp(IShaperOperation op, OperationContext ctx, bool usesSelection)
    {
        var counting = usesSelection && ctx.Selection is { } selection ? ctx.Counted(selection, whileMarked: ctx.PreviewOnly) : null;
        if (counting is null || counting.IsCompletedSuccessfully) return (op as IShaperWarmUp)?.WarmUp(ctx);
        return CountThen(counting);

        async Task CountThen(Task counted)
        {
            await counted;
            if ((op as IShaperWarmUp)?.WarmUp(ctx) is { } more) await more;
        }
    }

    /// <summary>perf-mod (box-cap review): one from the player's read budget for counting a new shape; null when taken, else
    /// the refusal. Off for admins, as reads are.</summary>
    private string? ChargeCount(PlayerShaperState state)
    {
        long now = clockMs();
        if (state.Reads.TryTake(now)) return null;
        double seconds = Math.Max(1, Math.Ceiling(state.Reads.WaitMs(now) / 1000.0));
        return seconds == 1 ? ShaperLocale.In(state.Language, "errors.too_many_shapes_one", seconds)
            : ShaperLocale.In(state.Language, "errors.too_many_shapes_other", seconds);
    }

    /// <summary>Waits for an operation's warm-up (<see cref="IShaperWarmUp"/>; the await comes back on the tick), an edit in the
    /// player's edit slot. A failed warm-up is left to the footprint to refuse. False: a cancel, the player leaving or the
    /// server stopping meanwhile ended the request; nothing was changed.</summary>
    private async Task<bool> WarmedUp(Task pending, EntityId player, PlayerShaperState state, ActiveJob job, bool changes)
    {
        if (changes) state.WarmingUp = job;
        try { await pending; }
        catch (Exception e) when (e is not OutOfMemoryException) { }
        finally { if (ReferenceEquals(state.WarmingUp, job)) state.WarmingUp = null; }
        return !job.Cancel.IsCancellationRequested && states.TryGetValue(player.Value, out var now) && ReferenceEquals(now, state);
    }

    /// <summary>far-shapes: the answer when the memory Kiln gives its mods ran out: how much an edit takes for what it changes is only
    /// known once it is worked out. That is done before anything is written, and a write that breaks off says so itself.</summary>
    private OperationOutcome NoMemory(IShaperOperation op, OperationContext ctx)
    {
        Services.Log($"Shaper {op.Id} from {ctx.Caller.Name} ran out of memory.");
        return OperationOutcome.Refused(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "errors.no_memory", op.NameFor(ctx.Request, ctx.Language)))
            with { ForMemory = true };
    }

    // Three drains of a 200 m lake keep about 170 MB (lab, 12-22), a third of what Kiln gives all mods, until the player leaves.
    private static bool FullHistory(OperationContext ctx)
    {
        try
        {
            return ctx.State.HistoryConfigured && ctx.World.Available &&
                ctx.World.History(ctx.State.HistoryOwner).Concat(ctx.World.RedoHistory(ctx.State.HistoryOwner)).Sum(e => e.Cells) >= FullHistoryCells;
        }
        catch (Exception) { return false; } // out of memory again, or the world stopped: the refusal itself still gets out
    }

    /// <summary>From how many cells on a player's own undo steps are named when the memory runs out: 5 to 50 MB of it.</summary>
    internal const long FullHistoryCells = 1_000_000;

    private async Task<OperationOutcome> Run(IShaperOperation op, OperationContext ctx, PlayerShaperState state,
        ActiveJob job, bool holdsJob, OperationFootprint footprint, List<CellBox> baseAreas, ShaperCaller caller)
    {
        uint revision = state.Revision;
        int startedIn = session;
        job.Footprint = footprint;
        if (holdsJob) state.Job = job;
        OperationOutcome outcome;
        try { outcome = await op.RunAsync(ctx); }
        catch (OperationCanceledException) { FinishBrushQuietly(state); outcome = OperationOutcome.Refused(RefusalCode.Failed, ShaperLocale.In(ctx.Language, "errors.canceled")); }
        catch (OutOfMemoryException)
        {
            FinishBrushQuietly(state);
            outcome = NoMemory(op, ctx);
        }
        catch (Exception e)
        {
            FinishBrushQuietly(state);
            Services.Log($"Shaper {op.Id} from {caller.Name} failed: {e}");
            outcome = OperationOutcome.Refused(RefusalCode.Failed, ShaperLocale.In(ctx.Language, "errors.action_failed", op.NameFor(ctx.Request, ctx.Language)));
        }
        finally
        {
            if (ReferenceEquals(state.Job, job)) state.Job = null;
            if (job.BrushReleased) FinishBrushQuietly(state);
            job.Cancel.Dispose();
            if (state.Job is null && retiring.TryGetValue(caller.Player.Value, out var old) && ReferenceEquals(old, state))
            {
                // Its player left before this edit ended (a put-back waiting its turn, a water lease, an undo under way). Now
                // it is over: drop their history, before the actor id can edit again (or a later player could undo it as theirs).
                if (state.HistoryConfigured && Services.World.Available) Services.World.ForgetHistory(state.HistoryOwner);
                retiring.Remove(caller.Player.Value);
            }
        }
        // The panel's own list shows a new change at once, under the name History gives it.
        if (outcome.JournalId != 0 && (op.Traits & OperationTraits.Brush) == 0 && outcome.Data is not { Count: >= ShaperProtocol.MaxArgs })
            outcome = outcome with { Data = (outcome.Data ?? new ShaperArgs()).Set(HistoryLabels.NameKey, op.NameFor(ctx.Request, ctx.Language)) };
        if (outcome.Data is { Count: > ShaperProtocol.MaxArgs } tooMany)
        {
            // The client can't decode more; the outcome itself still stands (an edit may already be done).
            Services.Log($"Shaper {op.Id}: {tooMany.Count} result fields (at most {ShaperProtocol.MaxArgs}); sent without them.");
            outcome = outcome with { Data = null };
        }
        // Also when it failed partway: what it wrote is kept all the same.
        if (holdsJob && !job.WritesKnown && startedIn == session && !ctx.Edit.Temporary && outcome.CellsChanged > 0 && job.Footprint.Box is { } box)
            Services.Kept.Record(box, caller.SteamId, baseAreas, job.Reach);
        if (state.Revision != revision) state.Untold = true; // sent when the request ends, or the last one that waits for its count
        return outcome;
    }

    /// <summary>Kiln wrote <paramref name="box"/> for an edit of <paramref name="player"/>'s and keeps it in the save: the
    /// chunks there are theirs too (<see cref="KeptAreas"/>). Tick thread.</summary>
    public void Wrote(EntityId player, CellBox box)
    {
        // One who left and still has an edit running comes first: whoever has their entity id now can't edit before it ends.
        if (!retiring.TryGetValue(player.Value, out var state) && !states.TryGetValue(player.Value, out state)) return;
        if (state.Job is { } job) job.WritesKnown = true;
        Services.Kept.Record(box, state.SteamId, reach: state.Job?.Reach);
    }

    /// <summary>Cancels the player's running request <paramref name="id"/> (0: whatever runs: the count of their area, and their edit,
    /// else a request getting ready, else the newest copy, save or preview).</summary>
    public bool Cancel(EntityId player, uint id)
    {
        if (id != 0 && automaticPreviews.TryGetValue(player.Value, out var previews) && previews.Withdraw(id)) return true;
        if (!states.TryGetValue(player.Value, out var s)) return false;
        bool counting = id == 0 && s.Counts.Stop();
        var job = s.Job is { } running && (id == 0 || running.RequestId == id) ? running
            : s.WarmingUp is { } warming && (id == 0 || warming.RequestId == id) ? warming
            // The ground line's read is nothing the player started: only its own id stops it.
            : s.Reading.LastOrDefault(r => id == 0 ? r.Op != AreaGroundData.Op : r.RequestId == id);
        if (job is null)
        {
            if (id != 0 || !BrushStrokeHistory.IsOpen(s)) return counting;
            FinishBrushQuietly(s);
            return true;
        }
        try { job.Cancel.Cancel(); }
        catch (ObjectDisposedException) { return false; }
        catch (AggregateException e) { Services.Log($"Shaper: canceling a request: {e.InnerException?.Message ?? e.Message}"); }
        return true;
    }

    // review: a cancel's callbacks run in the canceling call; one that throws must not stop the others' cancels.
    private void CancelQuietly(ActiveJob? job)
    {
        if (job is null) return;
        try { job.Cancel.Cancel(); }
        catch (ObjectDisposedException) { }
        catch (AggregateException e) { Services.Log($"Shaper: canceling a request: {e.InnerException?.Message ?? e.Message}"); }
    }

    private void CancelAll(PlayerShaperState s)
    {
        CancelQuietly(s.Job);
        CancelQuietly(s.WarmingUp);
        foreach (var reading in s.Reading.ToArray()) CancelQuietly(reading);
        s.Counts.Stop();
        FinishBrushQuietly(s);
    }

    /// <summary>A player left: cancel their job, drop their history (their entity id goes to the next player) and state.</summary>
    public void Forget(EntityId player)
    {
        if (automaticPreviews.Remove(player.Value, out var previews)) previews.Dispose();
        if (!states.Remove(player.Value, out var s)) return;
        CancelAll(s);
        // Still running after the cancel: a cut or move may be waiting for its turn to put the build back, which needs its
        // history entry. Run drops the history when it ends.
        if (s.Job is not null) retiring[player.Value] = s;
        else if (s.HistoryConfigured && Services.World.Available) Services.World.ForgetHistory(s.HistoryOwner);
    }

    /// <summary>The server stops: cancel every job, drop every state.</summary>
    public void Clear()
    {
        session++;
        foreach (var s in states.Values.ToArray()) CancelAll(s);
        states.Clear();
        retiring.Clear(); // Kiln drops every history with the world; the next world's players wait for nothing
        foreach (var previews in automaticPreviews.Values) previews.Dispose();
        automaticPreviews.Clear();
    }

    private void FinishBrushQuietly(PlayerShaperState state)
    {
        try { BrushStrokeHistory.Finish(state); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Services.Log($"Shaper: closing a brush stroke: {e.Message}");
        }
    }

    private void EnsureHistory(PlayerShaperState state)
    {
        if (!Services.World.Available) return;
        // Again when the server's settings changed: a changed depth counts for players who are already online.
        var depth = (Services.Settings.HistoryEntries, Services.Settings.HistoryCells);
        if (state.HistoryDepth == depth) return;
        Services.World.ConfigureHistory(state.HistoryOwner, depth.HistoryEntries, depth.HistoryCells);
        state.HistoryDepth = depth;
    }

    private bool TakeRate(PlayerShaperState state, OperationTraits traits, bool preview, out string why)
    {
        why = "";
        long now = clockMs();
        var bucket = BucketFor(state, traits, preview);
        if (bucket is null || bucket.TryTake(now)) return true;
        double seconds = Math.Max(1, Math.Ceiling(bucket.WaitMs(now) / 1000.0));
        why = seconds == 1 ? ShaperLocale.In(state.Language, "errors.too_fast_one", seconds) : ShaperLocale.In(state.Language, "errors.too_fast_other", seconds);
        return false;
    }

    // What a request is paced by; null: nothing.
    private static TokenBucket? BucketFor(PlayerShaperState state, OperationTraits traits, bool preview) => preview ? state.Previews
        : (traits & OperationTraits.Brush) != 0 ? state.Strokes
        : (traits & OperationTraits.Read) != 0 ? state.Reads
        : (traits & OperationTraits.Free) != 0 ? null
        : state.Ops;

    /// <summary>Whether <paramref name="areas"/> together cover every cell of <paramref name="box"/>.</summary>
    public static bool Covered(CellBox box, IReadOnlyList<CellBox> areas) => Uncovered(box, areas).Count == 0;

    /// <summary>The parts of <paramref name="box"/> that <paramref name="areas"/> leave uncovered, as boxes that share no
    /// cell (none when covered).</summary>
    public static IReadOnlyList<CellBox> Uncovered(CellBox box, IReadOnlyList<CellBox> areas)
    {
        var left = new List<CellBox> { box };
        foreach (var a in areas)
        {
            var next = new List<CellBox>();
            foreach (var piece in left) next.AddRange(Subtract(piece, a));
            left = next;
            if (left.Count == 0) break;
        }
        return left;
    }

    private static IEnumerable<CellBox> Subtract(CellBox b, CellBox a)
    {
        if (!BoxMath.Overlaps(b, a)) { yield return b; yield break; }
        long bx1 = (long)b.X + b.SizeX, by1 = (long)b.Y + b.SizeY, bz1 = (long)b.Z + b.SizeZ;
        long ax1 = (long)a.X + a.SizeX, ay1 = (long)a.Y + a.SizeY, az1 = (long)a.Z + a.SizeZ;
        int x0 = b.X, x1 = (int)bx1;
        // Slabs along x outside a, then along y, then z.
        if (a.X > b.X) { yield return new CellBox(b.X, b.Y, b.Z, a.X - b.X, b.SizeY, b.SizeZ); x0 = a.X; }
        if (ax1 < bx1) { yield return new CellBox((int)ax1, b.Y, b.Z, (int)(bx1 - ax1), b.SizeY, b.SizeZ); x1 = (int)ax1; }
        int y0 = b.Y, y1 = (int)by1;
        if (a.Y > b.Y) { yield return new CellBox(x0, b.Y, b.Z, x1 - x0, a.Y - b.Y, b.SizeZ); y0 = a.Y; }
        if (ay1 < by1) { yield return new CellBox(x0, (int)ay1, b.Z, x1 - x0, (int)(by1 - ay1), b.SizeZ); y1 = (int)ay1; }
        if (a.Z > b.Z) yield return new CellBox(x0, y0, b.Z, x1 - x0, y1 - y0, a.Z - b.Z);
        if (az1 < bz1) yield return new CellBox(x0, y0, (int)az1, x1 - x0, y1 - y0, (int)(bz1 - az1));
    }

    private static Task<OperationOutcome> No(RefusalCode code, string text) => Task.FromResult(OperationOutcome.Refused(code, text));

    private static List<CellBox> OwnAreas(IReadOnlyList<TouchedBase> touched) => touched.Where(t => t.MayBuild).Select(t => t.Inside).ToList();

    /// <summary>protect-scope: the protected object nearest the player (the first one when the player can't be found).</summary>
    private static GuardedObject Nearest(ShaperServices services, GuardedObject[] found, EntityId player)
    {
        if (found.Length == 1 || !services.Players.TryGetPosition(player, out var at)) return found[0];
        return found.MinBy(o => o.Entity.IsNone ? double.MaxValue : Distance(o.Position, at))!;
    }

    /// <summary>protect-scope: "Flame Altar (about 12 m north-east)": where the object is from the player, in
    /// <paramref name="language"/>. Just its name when the player can't be found or the object can't be placed.
    /// protect-review: the distance is the real one (an altar 30 m under the player is not "right next to you"), and an
    /// object more below or above than to one side says so instead of a compass word.</summary>
    private static string Located(ShaperServices services, GuardedObject o, EntityId player, string? language)
    {
        if (o.Entity.IsNone || !services.Players.TryGetPosition(player, out var at)) return o.Name;
        double metres = Distance(o.Position, at);
        if (!double.IsFinite(metres)) return o.Name;
        if (metres < 2) return ShaperLocale.In(language, "errors.protected.here", o.Name);
        return ShaperLocale.In(language, "errors.protected.where", o.Name, Math.Round(metres),
            ShaperLocale.In(language, "errors.protected.dir." + Direction(o.Position.X - at.X, o.Position.Y - at.Y, o.Position.Z - at.Z))); // text-keys: errors.protected.dir.*
    }

    private static double Distance(WorldPosition a, WorldPosition b) =>
        Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z));

    /// <summary>protect-review: "below" or "above" when the offset is more up or down than to the side, else
    /// <see cref="Compass"/>.</summary>
    internal static string Direction(double east, double up, double north) =>
        Math.Abs(up) > Math.Sqrt(east * east + north * north) ? up < 0 ? "below" : "above" : Compass(east, north);

    /// <summary>One of eight compass words for a flat offset: north is +z and east +x, as Shaper's faces
    /// (<see cref="ShaperFace.North"/>, <see cref="ShaperFace.East"/>).</summary>
    internal static string Compass(double east, double north)
    {
        double degrees = Math.Atan2(east, north) * 180 / Math.PI;
        int sector = (int)Math.Round((degrees + 360) % 360 / 45) % 8;
        return sector switch
        {
            0 => "north", 1 => "north_east", 2 => "east", 3 => "south_east",
            4 => "south", 5 => "south_west", 6 => "west", _ => "north_west",
        };
    }

    /// <summary>The language a player reads (their client's; English when it never said one).</summary>
    private string LanguageOf(EntityId player) => TryGetState(player, out var s) ? s.Language ?? ShaperLocale.English : ShaperLocale.English;
}
