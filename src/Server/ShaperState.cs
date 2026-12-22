using Kiln;
using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.Server;

/// <summary>Who sent a request: a player (from the channel or a chat command), with the name the replies use.</summary>
/// <param name="Player">The player's entity.</param>
/// <param name="Name">The player's name.</param>
/// <param name="SteamId">The player's SteamID64 (0 when unknown).</param>
/// <param name="FromCommand">The request came from a chat command (its answer goes back as the command's reply).</param>
public sealed record ShaperCaller(EntityId Player, string Name, ulong SteamId = 0, bool FromCommand = false)
{
    /// <summary>Kiln.Build's history owner of this player's edits: <c>player:&lt;entity&gt;</c>, as Kiln.Build names the
    /// owner of an edit whose <c>BuildOptions.Actor</c> is the player.</summary>
    public string HistoryOwner => OwnerOf(Player);

    /// <summary>The history owner of a player entity.</summary>
    public static string OwnerOf(EntityId player) => $"player:{player.Value}";
}

/// <summary>How an edit goes into Kiln.Build: whose history, kept or temporary, and what the checks allowed.</summary>
/// <param name="Owner">Kiln.Build's history owner (<c>player:&lt;id&gt;</c>).</param>
/// <param name="Actor">The player the edit is for (Kiln.Build's <c>BuildOptions.Actor</c>).</param>
/// <param name="Temporary">A temporary edit (<c>BuildFlags.Transient</c>): gone at the next restart.</param>
/// <param name="InBases">The edit may touch bases (the checks allowed every base it touches).</param>
/// <param name="IncludeProtected">An admin ticked "include protected" for this edit.</param>
/// <param name="Label">The history label ("Fill", "Paste hut").</param>
public sealed record EditSettings(string Owner, EntityId Actor, bool Temporary, bool InBases, bool IncludeProtected,
    string Label)
{
    /// <summary>No owner: not usable for an edit (the pipeline fills it in).</summary>
    public static EditSettings Default { get; } = new("", EntityId.None, false, false, false, "");
}

/// <summary>A running job of a player: its request and how to cancel it.</summary>
/// <param name="RequestId">The request it answers.</param>
/// <param name="Op">The operation id.</param>
/// <param name="Cancel">Cancels it (Kiln.Build puts back what it wrote).</param>
public sealed record ActiveJob(uint RequestId, string Op, CancellationTokenSource Cancel)
{
    /// <summary>It only shows what would happen, so a newer request may stop it.</summary>
    internal bool Preview { get; init; }

    /// <summary>A newer request stopped this preview: the locale key of what its player reads.</summary>
    internal string? Superseded { get; set; }

    /// <summary>Kiln told which cells this job wrote (<see cref="RequestPipeline.Wrote"/>), so nobody has to guess.</summary>
    internal bool WritesKnown { get; set; }

    /// <summary>What it may change, once it runs.</summary>
    internal Operations.OperationFootprint Footprint { get; set; }

    /// <summary>The cells a shaped job reaches in its box (null: all of it).</summary>
    internal FootprintReach? Reach => reach ??= FootprintReach.For(Footprint);

    private FootprintReach? reach;

    // A release can arrive while a dab is still reading/planning, before it has borrowed an edit group.
    internal long BrushStroke { get; init; }
    internal bool BrushReleased { get; set; }
}

/// <summary>One player's Shaper state on the server, kept for the session: corners, selection, clipboard, the running
/// job and the rate buckets. Undo history lives in Kiln.Build under <see cref="ShaperCaller.HistoryOwner"/>.</summary>
public sealed class PlayerShaperState
{
    /// <summary>A fresh state.</summary>
    public PlayerShaperState(EntityId player) => Player = player;

    /// <summary>The player.</summary>
    public EntityId Player { get; }

    /// <summary>Kiln.Build's history owner.</summary>
    public string HistoryOwner => ShaperCaller.OwnerOf(Player);

    /// <summary>The protocol the player's client said hello with (0: no hello, a command-only player).</summary>
    public int Protocol { get; set; }

    /// <summary>The game language the player's client said (<see cref="ShaperLanguage"/>, a normalized tag such as
    /// <c>"ko-kr"</c>); null when it never said one (an older client, a typed command only): English. What the server
    /// sends this player is in this language (<c>ShaperLocale.In</c>).</summary>
    public string? Language { get; set; }

    /// <summary>How many numbered Shaper Brushes the player's client knows (its hello; 1 without one): no higher number is
    /// given or picked.</summary>
    public int Brushes { get; set; } = 1;

    /// <summary>Corner 1.</summary>
    public CellPos? Pos1 { get; private set; }

    /// <summary>Corner 2.</summary>
    public CellPos? Pos2 { get; private set; }

    /// <summary>The current selection, or null.</summary>
    public ISelection? Selection { get; private set; }

    /// <summary>The shape the player chose for new areas (box until another is picked): the corners make it
    /// (<see cref="AreaShapes.CornerWire"/>), or the outline or curve points do. It stays until another shape is picked.</summary>
    public AreaForm Area { get; set; } = AreaForm.Box;

    /// <summary>The wire shape of <see cref="Area"/>; setting it picks that shape (an ellipsoid is
    /// <see cref="AreaForm.Ellipsoid"/>: a sphere is picked by <see cref="Area"/>).</summary>
    public SelectionShape Shape
    {
        get => AreaShapes.SelectionOf(Area);
        set => Area = AreaShapes.Of(value);
    }

    /// <summary>Grows with every selection change (<see cref="ShaperSelectionState.Revision"/>).</summary>
    public uint Revision { get; private set; }

    /// <summary>The counts of the player's areas.</summary>
    internal AreaCounts Counts { get; } = new();

    /// <summary>Whether the client has to be sent the marked area (<see cref="Snapshot"/>): a request changed it (<see cref="Untold"/>), or
    /// it was sent without its number of cells and that is known now. Not while a request waits for the count: the last one that did
    /// sends it.</summary>
    internal bool OwesSelection => Selection is { CellCountKnown: false } area ? Untold && !Counts.Wants(area)
        : Untold || saidUncounted == Revision && Selection is not null;

    /// <summary>A request changed the marked area, and the client hasn't been sent it since.</summary>
    internal bool Untold { get; set; }

    private uint? saidUncounted;

    private void Changed()
    {
        Revision++;
        Counts.Replaced();
    }

    /// <summary>The clipboard: whatever the clipboard lane keeps (core's clipboard with cells and props), or null.</summary>
    public object? Clipboard { get; set; }

    /// <summary>The copy's size as the player's client last heard it (<see cref="ShaperProtocol.CopySizeKey"/>); null: not at all.</summary>
    internal string? CopySizeSaid { get; set; }

    /// <summary>The running job, or null.</summary>
    public ActiveJob? Job { get; set; }

    /// <summary>perf-mod: an edit still in its warm-up (<see cref="Operations.IShaperWarmUp"/>, reading before its checks), so
    /// a cancel, leaving or a stopping server reaches it too. It holds the edit slot, as <see cref="Job"/> does.</summary>
    public ActiveJob? WarmingUp { get; set; }

    /// <summary>The one request that may read a whole area next to an edit: a copy, a Blueprint save or a preview (automatic
    /// previews have their own queue). A newer request replaces a preview; a copy or save is waited for.</summary>
    internal ActiveJob? AreaRead { get; set; }

    /// <summary>The player's SteamID64 as their last request gave it (0: unknown).</summary>
    internal ulong SteamId { get; set; }

    /// <summary>Requests that run without holding the edit slot (a copy, a Blueprint save, a preview), oldest first, so a
    /// cancel, leaving or a stopping server reaches them too.</summary>
    internal List<ActiveJob> Reading { get; } = [];

    /// <summary>One of Shaper's items is being given to the player now (s3-brush: two quick <c>//brush</c> give one brush).</summary>
    public bool GivingItem { get; set; }

    /// <summary>Whether the player's history depth was set in Kiln.Build (on their first edit).</summary>
    public bool HistoryConfigured => HistoryDepth is not null;

    /// <summary>What the player was last told about their rights and limits.</summary>
    internal ShaperWelcome? Welcomed { get; set; }

    /// <summary>The history depth set in Kiln.Build for the player, or null before their first edit.</summary>
    internal (int Entries, long Cells)? HistoryDepth { get; set; }

    /// <summary>Operations per minute.</summary>
    public TokenBucket Ops { get; } = new();

    /// <summary>Brush strokes per second.</summary>
    public TokenBucket Strokes { get; } = new();

    /// <summary>Previews per second.</summary>
    public TokenBucket Previews { get; } = new();

    /// <summary>Read-only requests (<see cref="Operations.OperationTraits.Read"/>) per minute.</summary>
    public TokenBucket Reads { get; } = new();

    /// <summary>Refused changes that cost none of the player's changes a minute (<see cref="Ops"/>).</summary>
    internal TokenBucket Refusals { get; } = new();

    /// <summary>1.5.1: answers also put in this player's chat (<c>ShaperServer.AlsoToChat</c>): a short burst, then one every
    /// few seconds, so a repeating tool or an admin with no limits can't fill the chat.</summary>
    public TokenBucket ChatEcho { get; } = new();

    /// <summary>Values other lanes keep per player for the session (brush settings, the last paste offset), by key.</summary>
    public Dictionary<string, object> Extra { get; } = new(StringComparer.Ordinal);

    /// <summary>Sets corner 1; with both corners the selection becomes the chosen shape between them (<see cref="Area"/>,
    /// <see cref="AreaShapes.CornerWire"/>; a box when that shape can't be made). No limits: the <c>pos1</c> operation checks
    /// them first.</summary>
    public void SetPos1(CellPos cell)
    {
        var (a, b) = CornersAfter(1, cell);
        SetCorners(a, b, Made(a, b));
    }

    /// <summary>Sets corner 2; with both corners the selection becomes the chosen shape between them.</summary>
    public void SetPos2(CellPos cell)
    {
        var (a, b) = CornersAfter(2, cell);
        SetCorners(a, b, Made(a, b));
    }

    /// <summary>The corners after setting <paramref name="corner"/> (1 or 2) to <paramref name="cell"/>: a sphere's new centre
    /// takes its edge along, so the sphere keeps its radius (<see cref="AreaShapes.EdgeAfterNewCentre"/>).</summary>
    public (CellPos? Pos1, CellPos? Pos2) CornersAfter(int corner, CellPos cell) =>
        corner == 1
            ? (cell, Area == AreaForm.Sphere && Selection is not null ? AreaShapes.EdgeAfterNewCentre(Pos1, Pos2, cell) : Pos2)
            : (Pos1, cell);

    /// <summary><see cref="CornersAfter"/> for a click in the world. One too far from the other corner to make an area with it
    /// (<see cref="AreaShapes.TooFar"/>) starts a new area (<c>New</c>): only the clicked corner is kept. A sphere moved by its centre
    /// goes any distance, because its edge comes along.</summary>
    public (CellPos? Pos1, CellPos? Pos2, bool New) CornersAfterClick(int corner, CellPos cell, double cellSize)
    {
        var (a, b) = CornersAfter(corner, cell);
        bool moved = corner == 1 && Area == AreaForm.Sphere && Selection is not null;
        if (moved || a is not { } one || b is not { } two || !AreaShapes.TooFar(one, two, cellSize)) return (a, b, false);
        return corner == 1 ? (cell, null, true) : (null, cell, true);
    }

    /// <summary>Sets both corners and the selection they made (null: one corner only, no selection).</summary>
    public void SetCorners(CellPos? pos1, CellPos? pos2, ISelection? made)
    {
        Pos1 = pos1;
        Pos2 = pos2;
        Selection = made;
        Changed();
    }

    // The chosen shape between two corners, else the box (no corners: nothing).
    private ISelection? Made(CellPos? a, CellPos? b)
    {
        if (a is not { } p || b is not { } q) return null;
        try
        {
            if (AreaShapes.FromCorners(Area) && Area != AreaForm.Box && AreaShapes.CornerWire(Area, p, q) is var wire &&
                !AreaShapes.HoldsNoCells(wire) && SelectionFactory.TryCreate(wire, out _) is { } shaped)
                return shaped;
        }
        catch (OverflowException) { }
        return CuboidSelection.Between(p, q);
    }

    /// <summary>Replaces the selection (an expand, a shift, a sphere from the panel). The corners follow it
    /// (<see cref="CornersOf"/>); <paramref name="corners"/> sets them exactly instead (a shift moves them along).</summary>
    public void SetSelection(ISelection? selection, (CellPos? Pos1, CellPos? Pos2)? corners = null)
    {
        Selection = selection;
        (Pos1, Pos2) = corners ?? CornersOf(selection);
        Changed();
    }

    /// <summary>Another shape was picked and the held area stays (<c>sel &lt;shape&gt; keep</c>, an outline picked): the corners
    /// become the held area's corners for that shape (<see cref="CornersOf"/>), so the next click builds on what the player
    /// sees. No change, no new revision.</summary>
    public void FitCorners()
    {
        if (Selection is null) return;
        var corners = CornersOf(Selection);
        if (corners == (Pos1, Pos2)) return;
        (Pos1, Pos2) = corners;
        Revision++;
    }

    // The corners of a held selection for the chosen shape: a box's and a fitted shape's are its bounds' corners; while a sphere
    // is chosen, a sphere's are its centre and a cell on its edge, and any other area has none (the next click starts a new
    // sphere, as the guide says); an outline has none (its points are its own); a curve's stay as they were.
    private (CellPos? Pos1, CellPos? Pos2) CornersOf(ISelection? selection)
    {
        if (selection is null || selection.Shape == SelectionShape.PolygonPrism) return (null, null);
        if (selection.Shape == SelectionShape.Curve) return (Pos1, Pos2);
        if (Area == AreaForm.Sphere)
            return AreaShapes.SphereOf(selection.ToWire()) is { } sphere
                ? (sphere.Centre, new CellPos(sphere.Centre.X + (int)Math.Floor(sphere.Radius), sphere.Centre.Y, sphere.Centre.Z))
                : (null, null);
        var b = selection.Bounds;
        return (b.Min, new CellPos(b.End.X - 1, b.End.Y - 1, b.End.Z - 1));
    }

    /// <summary>Drops the corners and the selection.</summary>
    public void ClearSelection() => SetSelection(null);

    /// <summary>The selection for the client: 0 cells while they aren't counted (nothing is counted here, on the tick).</summary>
    public ShaperSelectionState Snapshot()
    {
        bool uncounted = Selection is { CellCountKnown: false };
        saidUncounted = uncounted ? Revision : null;
        Untold = false;
        return new(Revision, Selection?.ToWire(), Pos1, Pos2, uncounted ? 0 : Selection?.CellCount ?? 0);
    }

}

/// <summary>A token bucket: <see cref="Capacity"/> tokens, refilled at <see cref="PerSecond"/>. Zero capacity means no
/// limit. Time comes from the caller, so tests need no clock.</summary>
public sealed class TokenBucket
{
    private double tokens = double.NaN;
    private long lastMs;

    /// <summary>The most tokens (the burst); 0 turns the limit off.</summary>
    public double Capacity { get; private set; }

    /// <summary>Tokens added per second.</summary>
    public double PerSecond { get; private set; }

    /// <summary>Sets the limit (keeps the current tokens, at most the new capacity).</summary>
    public void Configure(double capacity, double perSecond)
    {
        Capacity = Math.Max(0, capacity);
        PerSecond = Math.Max(0, perSecond);
        if (!double.IsNaN(tokens)) tokens = Math.Min(tokens, Capacity);
    }

    /// <summary>Takes one token at <paramref name="nowMs"/>; false (and nothing taken) when empty.</summary>
    public bool TryTake(long nowMs)
    {
        if (Capacity <= 0) return true;
        if (double.IsNaN(tokens)) { tokens = Capacity; lastMs = nowMs; }
        long elapsed = Math.Max(0, nowMs - lastMs);
        lastMs = nowMs;
        tokens = Math.Min(Capacity, tokens + elapsed / 1000.0 * PerSecond);
        if (tokens < 1) return false;
        tokens -= 1;
        return true;
    }

    /// <summary>Puts one taken token back.</summary>
    public void GiveBack()
    {
        if (!double.IsNaN(tokens)) tokens = Math.Min(Capacity, tokens + 1);
    }

    /// <summary>Milliseconds until one token is there (0 when one is).</summary>
    public long WaitMs(long nowMs)
    {
        if (Capacity <= 0 || double.IsNaN(tokens) || PerSecond <= 0) return 0;
        double now = Math.Min(Capacity, tokens + Math.Max(0, nowMs - lastMs) / 1000.0 * PerSecond);
        return now >= 1 ? 0 : (long)Math.Ceiling((1 - now) / PerSecond * 1000);
    }
}
