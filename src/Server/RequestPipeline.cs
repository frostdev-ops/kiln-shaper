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
/// it needs one → the operation's own footprint check → the world can be edited → the size limit → no job of theirs is
/// running → the rate limit → every base it touches is one they may build in (K12), and inside them with "own bases
/// only" → no protected object in the way. Then it runs the operation with the player's history owner and the
/// request's Kept/Temporary switch. Tick thread.</summary>
public sealed class RequestPipeline
{
    private readonly Dictionary<uint, PlayerShaperState> states = [];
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

    /// <summary>The player's state (made on first use).</summary>
    public PlayerShaperState StateOf(EntityId player)
    {
        if (!states.TryGetValue(player.Value, out var s)) states[player.Value] = s = new PlayerShaperState(player);
        return s;
    }

    /// <summary>The player's state, if they have one.</summary>
    public bool TryGetState(EntityId player, out PlayerShaperState state) => states.TryGetValue(player.Value, out state!);

    /// <summary>What the player may do now; also sets their rate limits from it.</summary>
    public ShaperGrant Grant(EntityId player)
    {
        var grant = Policy.GrantFor(player);
        var s = StateOf(player);
        int perMinute = grant.CanUse ? grant.OpsPerMinute : 0;
        s.Ops.Configure(perMinute <= 0 ? 0 : Math.Max(1, (int)Math.Ceiling(perMinute / 6.0)), perMinute / 60.0);
        int strokes = grant.CanUse ? grant.StrokesPerSecond : 0;
        s.Strokes.Configure(strokes, strokes);
        s.Previews.Configure(grant.Admin ? 0 : PreviewBurst, PreviewsPerSecond);
        s.Reads.Configure(grant.Admin ? 0 : ReadBurst, ReadsPerMinute / 60.0);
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
            if (!automatic) return SubmitCore(caller, request);
            if (!automaticPreviews.TryGetValue(caller.Player.Value, out var queue))
                automaticPreviews[caller.Player.Value] = queue = new(nextTick ?? YieldTick);
            return queue.Submit(() => SubmitCore(caller, request, automatic: true));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Services.Log($"Shaper request '{request.Op}' from {caller.Name} failed: {e}");
            return Task.FromResult(OperationOutcome.Refused(RefusalCode.Failed, "Something went wrong. The server's log has the details."));
        }
    }

    private static async Task YieldTick() => await Task.Yield();

    private Task<OperationOutcome> SubmitCore(ShaperCaller caller, ShaperRequest request, bool automatic = false)
    {
        var player = caller.Player;
        var state = StateOf(player);
        if (!Services.Registry.TryGet(request.Op, out var op))
            return No(RefusalCode.UnknownOperation, $"There's no Shaper action called \"{request.Op}\". Try /sh help.");
        // One hop: an operation may name another that answers this request (set water -> water.set).
        if (op.HandOff(request) is { } other && !other.Equals(op.Id, StringComparison.OrdinalIgnoreCase) &&
            Services.Registry.TryGet(other, out var next))
            op = next;
        var traits = op.TraitsFor(request);
        var grant = Grant(player);
        if (!grant.CanUse && (traits & OperationTraits.Public) == 0) return No(RefusalCode.NoPermission, grant.Text);
        if (op.Tab != ShaperTabs.None && (grant.Tabs & op.Tab) == 0 && (traits & OperationTraits.Public) == 0)
            return No(RefusalCode.TabNotAllowed, $"Your group can't use {op.DisplayName} (the {TabName(op.Tab)} tab).");
        if (op.PermissionNode is { } node && !grant.Admin && !Policy.Permissions.Has(player, node))
            return No(RefusalCode.NoPermission, $"You don't have permission to use {op.DisplayName}.");
        var flags = request.Flags;
        if ((flags & RequestFlags.Preview) != 0 && !op.SupportsPreview)
            return No(RefusalCode.NoPreview, $"{op.DisplayName} has no preview. Nothing was changed.");
        if ((traits & OperationTraits.Props) != 0 && !grant.Props)
            return No(RefusalCode.NoProps, "Your group can't place, move or remove props.");
        if ((traits & OperationTraits.Import) != 0 && !grant.Import)
            return No(RefusalCode.NoImport, "Your group can't bring blueprints into the server.");
        if ((flags & RequestFlags.Refund) != 0 && !grant.Admin && !Policy.Permissions.Has(player, ShaperNodes.PropsRefund))
            return No(RefusalCode.NoPermission, "You can't get props back as items.");
        if ((flags & RequestFlags.IncludeProtected) != 0 && !grant.Admin)
            return No(RefusalCode.NoPermission, "Only admins can include protected things like Flame Altars.");

        ISelection? selection = state.Selection;
        if (request.Selection is { } wire)
        {
            selection = SelectionFactory.TryCreate(wire, out var why);
            if (selection is null) return No(RefusalCode.BadArguments, why);
        }
        if ((traits & OperationTraits.NeedsSelection) != 0 && selection is null)
            return No(RefusalCode.NoSelection, "Select an area first: set two corners (left and right click in Shaper mode, or /sh pos1 and /sh pos2).");

        var cts = new CancellationTokenSource();
        var ctx = new OperationContext(caller, request, state, Services.World, grant, selection,
            p => replies.Progress(player, p), p => replies.Preview(player, p), cts.Token, Services, nextTick)
        {
            NodeCheck = node => grant.Admin || Policy.Permissions.Has(player, node),
        };
        var footprint = op.Footprint(ctx, out var refusal);
        if (refusal is not null) { cts.Dispose(); return Task.FromResult(refusal); }

        bool edits = (traits & OperationTraits.Edits) != 0;
        bool preview = (flags & RequestFlags.Preview) != 0;
        if ((edits || footprint.Box is not null) && !Services.World.Available)
        {
            cts.Dispose();
            return No(RefusalCode.Unavailable, Services.World.WhyUnavailable);
        }
        if (grant.MaxCells > 0 && footprint.Cells > grant.MaxCells)
        {
            cts.Dispose();
            return No(RefusalCode.TooLarge, $"That's {Num(footprint.Cells)} cells. You can change up to {Num(grant.MaxCells)} at once.");
        }
        if (edits && !preview && state.Job is not null)
        {
            cts.Dispose();
            return No(RefusalCode.Busy, "Your last change is still running. Wait for it, or cancel it.");
        }
        if (!(automatic && preview) && !TakeRate(state, traits, preview, out var rate))
        {
            cts.Dispose();
            return No(RefusalCode.RateLimited, rate);
        }

        bool inBases = false;
        var baseAreas = new List<CellBox>();
        if (footprint.Box is { IsEmpty: false } box && (edits || preview))
        {
            var touched = Services.Guard.BasesTouching(player, box);
            foreach (var t in touched)
            {
                baseAreas.Add(t.Area);
                if (grant.Admin) continue;
                if (!grant.Bases)
                {
                    cts.Dispose();
                    return No(RefusalCode.Base, $"That reaches into {t.Name}. You can't use Kiln Shaper inside bases.");
                }
                if (!t.MayBuild)
                {
                    cts.Dispose();
                    return No(RefusalCode.Base, string.IsNullOrWhiteSpace(t.Reason) ? $"You can't build in {t.Name}." : t.Reason);
                }
            }
            if (!grant.Admin && grant.OwnBasesOnly && !Covered(box, touched.Where(t => t.MayBuild).Select(t => t.Area).ToList()))
            {
                cts.Dispose();
                return No(RefusalCode.OutsideOwnBases, "Keep the change inside a base you may build in.");
            }
            inBases = touched.Count > 0;
            bool includeProtected = grant.Admin && (flags & RequestFlags.IncludeProtected) != 0;
            if ((traits & OperationTraits.Destructive) != 0 && !includeProtected)
            {
                var prot = Services.Guard.ProtectedIn(box).Where(p => p.Entity.IsNone ||
                    footprint.ProtectedTargets is null || footprint.ProtectedTargets.Contains(p.Entity)).ToArray();
                if (prot.Length > 0)
                {
                    cts.Dispose();
                    string what = prot[0].Name + (prot.Length > 1 ? $" and {prot.Length - 1} more" : "");
                    return No(RefusalCode.Protected, grant.Admin
                        ? $"{what} is in the way. Kiln Shaper leaves it alone; tick \"include protected\" to change it anyway."
                        : $"{what} is in the way. Kiln Shaper leaves it alone; move the selection.");
                }
            }
        }

        bool temporary = (flags & RequestFlags.Temporary) != 0;
        ctx.Edit = new EditSettings(caller.HistoryOwner, player, temporary, inBases,
            grant.Admin && (flags & RequestFlags.IncludeProtected) != 0, op.DisplayName);
        if (edits || op.Id is "undo" or "redo") EnsureHistory(state);
        return Run(op, ctx, state, cts, edits && !preview, footprint, baseAreas, caller);
    }

    private async Task<OperationOutcome> Run(IShaperOperation op, OperationContext ctx, PlayerShaperState state,
        CancellationTokenSource cts, bool holdsJob, OperationFootprint footprint, List<CellBox> baseAreas, ShaperCaller caller)
    {
        uint revision = state.Revision;
        var job = holdsJob ? new ActiveJob(ctx.Request.Id, op.Id, cts) : null;
        if (job is not null) state.Job = job;
        OperationOutcome outcome;
        try { outcome = await op.RunAsync(ctx); }
        catch (OperationCanceledException) { outcome = OperationOutcome.Refused(RefusalCode.Failed, "Canceled."); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Services.Log($"Shaper {op.Id} from {caller.Name} failed: {e}");
            outcome = OperationOutcome.Refused(RefusalCode.Failed, $"{op.DisplayName} failed. The server's log has the details.");
        }
        finally
        {
            if (job is not null && ReferenceEquals(state.Job, job)) state.Job = null;
            cts.Dispose();
        }
        if (outcome.Data is { Count: > ShaperProtocol.MaxArgs } tooMany)
        {
            // The client can't decode more; the outcome itself still stands (an edit may already be done).
            Services.Log($"Shaper {op.Id}: {tooMany.Count} result fields (at most {ShaperProtocol.MaxArgs}); sent without them.");
            outcome = outcome with { Data = null };
        }
        if (outcome.Ok && holdsJob && !ctx.Edit.Temporary && outcome.CellsChanged > 0 && footprint.Box is { } box)
            Services.Kept.Record(box, caller.SteamId, baseAreas);
        if (state.Revision != revision) replies.Selection(caller.Player, state.Snapshot());
        return outcome;
    }

    /// <summary>Cancels the player's running request <paramref name="id"/> (0: whatever runs).</summary>
    public bool Cancel(EntityId player, uint id)
    {
        if (!states.TryGetValue(player.Value, out var s) || s.Job is not { } job || (id != 0 && job.RequestId != id)) return false;
        try { job.Cancel.Cancel(); }
        catch (ObjectDisposedException) { return false; }
        return true;
    }

    /// <summary>A player left: cancel their job, drop their history (their entity id goes to the next player) and state.</summary>
    public void Forget(EntityId player)
    {
        if (automaticPreviews.Remove(player.Value, out var previews)) previews.Dispose();
        if (!states.Remove(player.Value, out var s)) return;
        if (s.Job is { } job)
        {
            try { job.Cancel.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        if (s.HistoryConfigured && Services.World.Available) Services.World.ForgetHistory(s.HistoryOwner);
    }

    /// <summary>The server stops: cancel every job, drop every state.</summary>
    public void Clear()
    {
        foreach (var s in states.Values)
            if (s.Job is { } job)
            {
                try { job.Cancel.Cancel(); }
                catch (ObjectDisposedException) { }
            }
        states.Clear();
        foreach (var previews in automaticPreviews.Values) previews.Dispose();
        automaticPreviews.Clear();
    }

    private void EnsureHistory(PlayerShaperState state)
    {
        if (state.HistoryConfigured || !Services.World.Available) return;
        var s = Services.Settings;
        Services.World.ConfigureHistory(state.HistoryOwner, s.HistoryEntries, s.HistoryCells);
        state.HistoryConfigured = true;
    }

    private bool TakeRate(PlayerShaperState state, OperationTraits traits, bool preview, out string why)
    {
        why = "";
        long now = clockMs();
        TokenBucket? bucket = preview ? state.Previews
            : (traits & OperationTraits.Brush) != 0 ? state.Strokes
            : (traits & OperationTraits.Read) != 0 ? state.Reads
            : (traits & OperationTraits.Free) != 0 ? null
            : state.Ops;
        if (bucket is null || bucket.TryTake(now)) return true;
        double seconds = Math.Max(1, Math.Ceiling(bucket.WaitMs(now) / 1000.0));
        why = $"Too fast. Try again in {seconds.ToString(CultureInfo.InvariantCulture)} second{(seconds == 1 ? "" : "s")}.";
        return false;
    }

    /// <summary>Whether <paramref name="areas"/> together cover every cell of <paramref name="box"/>.</summary>
    public static bool Covered(CellBox box, IReadOnlyList<CellBox> areas)
    {
        var left = new List<CellBox> { box };
        foreach (var a in areas)
        {
            var next = new List<CellBox>();
            foreach (var piece in left) next.AddRange(Subtract(piece, a));
            left = next;
            if (left.Count == 0) return true;
        }
        return left.Count == 0;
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

    private static string Num(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>A tab's name for players.</summary>
    public static string TabName(ShaperTabs tab) => tab switch
    {
        ShaperTabs.Select => "Select",
        ShaperTabs.Shape => "Shape",
        ShaperTabs.Brush => "Brush",
        ShaperTabs.Clipboard => "Clipboard",
        ShaperTabs.Schematics => "Blueprints",
        ShaperTabs.Props => "Props",
        ShaperTabs.Chests => "Chests",
        ShaperTabs.Zones => "Zones",
        ShaperTabs.Tuning => "Tuning",
        ShaperTabs.History => "History",
        ShaperTabs.Settings => "Settings",
        _ => tab.ToString(),
    };
}
