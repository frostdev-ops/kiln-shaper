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
    // A release can arrive while a dab is still reading/planning, before it has borrowed an edit group.
    internal long BrushStroke { get; init; }
    internal bool BrushReleased { get; set; }
    // A composed edit can still hold a water lease after cancellation; its history must be forgotten after it closes.
    internal bool HistoryPending { get; set; }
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

    /// <summary>Corner 1.</summary>
    public CellPos? Pos1 { get; private set; }

    /// <summary>Corner 2.</summary>
    public CellPos? Pos2 { get; private set; }

    /// <summary>The current selection, or null.</summary>
    public ISelection? Selection { get; private set; }

    /// <summary>The shape the corners make (a cuboid until a core shape is chosen).</summary>
    public SelectionShape Shape { get; set; } = SelectionShape.Cuboid;

    /// <summary>Grows with every selection change (<see cref="ShaperSelectionState.Revision"/>).</summary>
    public uint Revision { get; private set; }

    /// <summary>The clipboard: whatever the clipboard lane keeps (core's clipboard with cells and props), or null.</summary>
    public object? Clipboard { get; set; }

    /// <summary>The running job, or null.</summary>
    public ActiveJob? Job { get; set; }

    /// <summary>perf-mod: a request still in its warm-up (<see cref="Operations.IShaperWarmUp"/>, reading before its
    /// checks), so a cancel, leaving or a stopping server reaches it too.</summary>
    public ActiveJob? WarmingUp { get; set; }

    /// <summary>One of Shaper's items is being given to the player now (s3-brush: two quick <c>//brush</c> give one brush).</summary>
    public bool GivingItem { get; set; }

    /// <summary>Whether the player's history depth was set in Kiln.Build (on their first edit).</summary>
    public bool HistoryConfigured { get; internal set; }

    /// <summary>Operations per minute.</summary>
    public TokenBucket Ops { get; } = new();

    /// <summary>Brush strokes per second.</summary>
    public TokenBucket Strokes { get; } = new();

    /// <summary>Previews per second.</summary>
    public TokenBucket Previews { get; } = new();

    /// <summary>Read-only requests (<see cref="Operations.OperationTraits.Read"/>) per minute.</summary>
    public TokenBucket Reads { get; } = new();

    /// <summary>1.5.1: answers also put in this player's chat (<c>ShaperServer.AlsoToChat</c>): a short burst, then one every
    /// few seconds, so a repeating tool or an admin with no limits can't fill the chat.</summary>
    public TokenBucket ChatEcho { get; } = new();

    /// <summary>Values other lanes keep per player for the session (brush settings, the last paste offset), by key.</summary>
    public Dictionary<string, object> Extra { get; } = new(StringComparer.Ordinal);

    /// <summary>Sets corner 1; with both corners the selection becomes the box between them.</summary>
    public void SetPos1(CellPos cell)
    {
        Pos1 = cell;
        FromCorners();
    }

    /// <summary>Sets corner 2; with both corners the selection becomes the box between them.</summary>
    public void SetPos2(CellPos cell)
    {
        Pos2 = cell;
        FromCorners();
    }

    /// <summary>Replaces the selection (an expand, a shift, a sphere from the panel). The corners follow a cuboid's.</summary>
    public void SetSelection(ISelection? selection)
    {
        Selection = selection;
        if (selection is CuboidSelection c)
        {
            Pos1 = c.Bounds.Min;
            Pos2 = new CellPos(c.Bounds.End.X - 1, c.Bounds.End.Y - 1, c.Bounds.End.Z - 1);
        }
        else if (selection is null)
        {
            Pos1 = Pos2 = null;
        }
        Revision++;
    }

    /// <summary>Drops the corners and the selection.</summary>
    public void ClearSelection() => SetSelection(null);

    /// <summary>The selection as the client sees it.</summary>
    public ShaperSelectionState Snapshot() =>
        new(Revision, Selection?.ToWire(), Pos1, Pos2, Selection?.CellCount ?? 0);

    private void FromCorners()
    {
        if (Pos1 is { } a && Pos2 is { } b) Selection = CuboidSelection.Between(a, b);
        Revision++;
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

    /// <summary>Milliseconds until one token is there (0 when one is).</summary>
    public long WaitMs(long nowMs)
    {
        if (Capacity <= 0 || double.IsNaN(tokens) || PerSecond <= 0) return 0;
        double now = Math.Min(Capacity, tokens + Math.Max(0, nowMs - lastMs) / 1000.0 * PerSecond);
        return now >= 1 ? 0 : (long)Math.Ceiling((1 - now) / PerSecond * 1000);
    }
}
