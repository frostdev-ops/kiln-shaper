using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Protocol;

namespace KilnShaper.PlanView;

/// <summary>Visual classification of the current Plan View cursor target.</summary>
public enum PlanTargetKind
{
    /// <summary>No usable world target (outside viewport, over UI, stale camera frame, or unloaded/unavailable terrain).</summary>
    Unavailable,
    /// <summary>Hit a solid terrain/building voxel cell directly (<c>SnapToFace == false</c>).</summary>
    Surface,
    /// <summary>Hit a solid surface and snapped to the adjacent empty cell in front of the entry face (<c>SnapToFace == true</c>).</summary>
    OutsideFace,
    /// <summary>Every queried segment along the ray was loaded and clear; targeting an air point at <c>AirDistance</c>.</summary>
    Air,
}

/// <summary>Why a hovered Plan View cursor target is blocked or unavailable.</summary>
public enum PlanBlockReason
{
    None,
    OutsideViewport,
    OverUi,
    NoCameraFrame,
    StaleFrame,
    TerrainUnavailable,
    TerrainUnloaded,
    QueryBusy,
    OutOfReach,
    Protected,
}

/// <summary>Immutable resolved Plan View target snapshot paired to a visual camera frame.</summary>
public sealed record PlanTargetSnapshot(
    PlanTargetKind Kind,
    PlanBlockReason Block,
    string? Reason,
    CellPos Cell,
    CellPos? SolidCell,
    CellPos? OutsideCell,
    WorldPosition? HitPoint,
    Vector3 Normal,
    CameraPickRay? PickRay,
    Vector2? CursorPixel,
    PlanViewport Viewport,
    ulong Frame,
    uint SessionGeneration)
{
    /// <summary>Whether the cursor resolved to a world target (even if advisory checks mark it out-of-reach or protected).</summary>
    public bool HasWorldTarget => Kind is PlanTargetKind.Surface or PlanTargetKind.OutsideFace or PlanTargetKind.Air;

    /// <summary>Whether the target is allowed for placement/editing according to the latest advisory server read.</summary>
    public bool IsBlocked => Block != PlanBlockReason.None;

    private ShaperTarget? asTarget;

    /// <summary>This target as a <see cref="ShaperTarget"/> for <see cref="IShaperTargetSource"/> consumers (selection
    /// corners, tools, Blueprint/Site paste, terrain eyedropper). Made once: it is read every frame.</summary>
    public ShaperTarget ToShaperTarget() => asTarget ??= MakeTarget();

    private ShaperTarget MakeTarget()
    {
        if (!HasWorldTarget || PickRay is not { } ray)
            return ShaperTarget.Unavailable(Reason, drawsOwnMarker: true);

        var dirF = Vector3.Normalize(new Vector3((float)ray.Direction.X, (float)ray.Direction.Y, (float)ray.Direction.Z));
        // Keep the ray origin along the exact cursor line within 64 m of the hit so BrushSampleOperation's 128 m raycast
        // reaches the exact same surface even when the overhead camera is zoomed 200+ m up.
        // Reach is still strictly enforced on the target cell from the player's actual character position on the server.
        var rayOrigin = ray.Origin;
        if (HitPoint is { } hit)
        {
            double dist = (hit.X - ray.Origin.X) * ray.Direction.X + (hit.Y - ray.Origin.Y) * ray.Direction.Y + (hit.Z - ray.Origin.Z) * ray.Direction.Z;
            if (dist > 96.0)
            {
                double pull = Math.Max(ray.NearMetres, dist - 64.0);
                rayOrigin = ray.At(pull);
            }
        }

        var aimRay = new AimRay(rayOrigin, dirF, SolidCell, OutsideCell);
        bool inAir = Kind == PlanTargetKind.Air;
        var kind = inAir ? ShaperTargetKind.Air : ShaperTargetKind.Terrain;
        return new ShaperTarget(Cell, inAir, aimRay, kind, DrawsOwnMarker: true, UnavailableReason: Reason)
        {
            SolidCell = SolidCell,
        };
    }

    public static PlanTargetSnapshot Unavailable(PlanBlockReason block, string? reason = null, Vector2? pixel = null,
        PlanViewport viewport = default, ulong frame = 0, uint sessionGeneration = 0) =>
        new(PlanTargetKind.Unavailable, block, reason, default, null, null, null, Vector3.UnitY, null, pixel, viewport, frame, sessionGeneration);
}

/// <summary>One cursor pixel on one drawn camera picture: the ray a pick follows. <see cref="Answer"/> is null until the server
/// answered it.</summary>
internal sealed class PlanPickSample(
    CameraVisualSnapshot snapshot,
    CameraPickRay ray,
    Vector2 pixel,
    PlanViewport viewport,
    double airDistance,
    bool snapToFace,
    uint clientSession,
    uint serverSession)
{
    private const double PosePosTolerance = 1e-4;
    private const float PoseRotDotTolerance = 1f - 1e-5f;
    private const float PixelToleranceSq = 0.25f; // 0.5 px

    private volatile PlanTargetSnapshot? answer;

    public CameraVisualSnapshot Snapshot => snapshot;
    public CameraPickRay Ray => ray;
    public Vector2 Pixel => pixel;
    public PlanViewport Viewport => viewport;
    public double AirDistance => airDistance;
    public bool SnapToFace => snapToFace;
    public uint ClientSession => clientSession;
    public uint ServerSession => serverSession;

    /// <summary>A click waits for this one: it is asked before anything the pointer did since, and never dropped for it.</summary>
    public bool Pinned { get; set; }

    /// <summary>What lies under the pixel; null while nobody answered.</summary>
    public PlanTargetSnapshot? Answer { get => answer; set => answer = value; }

    /// <summary>Whether a pick for these inputs asks the same thing.</summary>
    public bool Asks(CameraVisualSnapshot view, Vector2 at, PlanViewport port, double air, bool snap, uint client, uint server) =>
        clientSession == client &&
        serverSession == server &&
        snapToFace == snap &&
        Math.Abs(airDistance - air) < 1e-4 &&
        viewport == port &&
        Vector2.DistanceSquared(pixel, at) <= PixelToleranceSq &&
        SameView(snapshot, view);

    internal static bool SameView(CameraVisualSnapshot a, CameraVisualSnapshot b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.SessionGeneration != b.SessionGeneration) return false;
        if (MathF.Abs(a.FieldOfViewDegrees - b.FieldOfViewDegrees) > 1e-4f ||
            MathF.Abs(a.AspectRatio - b.AspectRatio) > 1e-4f ||
            MathF.Abs(a.NearPlane - b.NearPlane) > 1e-4f ||
            MathF.Abs(a.FarPlane - b.FarPlane) > 1e-4f)
            return false;
        var pa = a.Pose.Position;
        var pb = b.Pose.Position;
        if (Math.Abs(pa.X - pb.X) > PosePosTolerance ||
            Math.Abs(pa.Y - pb.Y) > PosePosTolerance ||
            Math.Abs(pa.Z - pb.Z) > PosePosTolerance)
            return false;
        var qa = Quaternion.Normalize(a.Pose.Rotation);
        var qb = Quaternion.Normalize(b.Pose.Rotation);
        return MathF.Abs(Quaternion.Dot(qa, qb)) >= PoseRotDotTolerance;
    }
}

/// <summary>Turns the cursor over the overhead picture into a world target. The server casts the ray (<c>plan.pick</c>), so an
/// answer takes a round trip: one pick is under way at a time, and when it returns the newest pointer position goes next.
/// <list type="bullet">
/// <item><see cref="Current"/> is the newest answer. It trails a moving pointer by a round trip; the marker and held strokes
/// follow it.</item>
/// <item>A click must land where it was made, so it <see cref="Pin"/>s its own pixel and waits for that answer.</item>
/// <item>A resting pointer asks again now and then: the ground under it can change or finish loading.</item>
/// </list></summary>
internal sealed class PlanCursorPicker(
    IPlanCameraBackend camera,
    IShaperSession session,
    Func<uint> readClientSession,
    Func<uint> readServerSession,
    Func<long> clock)
{
    /// <summary>A pick without an answer for this long is lost: the next one may go.</summary>
    internal const long AnswerTimeoutMs = 3000;
    /// <summary>How often a resting pointer asks again; sooner while a stroke is held or there was no usable answer.</summary>
    internal const long RefreshMs = 1000, RefreshSoonMs = 250;

    private readonly object gate = new();
    private readonly Queue<PlanPickSample> pins = [];
    private PlanPickSample? wanted;    // where the pointer is now; null while it is over nothing to pick
    private PlanPickSample? queued;    // wanted, not asked yet
    private PlanPickSample? inFlight;  // asked, not answered
    private PlanPickSample? answered;  // the one Current answers
    private uint inFlightId;
    private long askedAt, answeredAt;
    private bool dispatching;
    private Action? repliedInSend;     // a session that answers inside Send (tests): handled once the id is known
    private volatile PlanTargetSnapshot current = PlanTargetSnapshot.Unavailable(PlanBlockReason.NoCameraFrame);

    /// <summary>Number of samples or replies discarded because the camera frame, the world or the pointer's place was gone
    /// (diagnostics and tests).</summary>
    public int StaleDiscards => Volatile.Read(ref staleDiscards);
    private int staleDiscards;

    /// <summary>The newest answer (any thread).</summary>
    public PlanTargetSnapshot Current => current;

    /// <summary>The pointer is over nothing to pick: forgets where it was and clears the target at once. Clicks that wait keep
    /// waiting (<see cref="DropPins"/>).</summary>
    public void Invalidate(PlanBlockReason reason = PlanBlockReason.NoCameraFrame, string? message = null)
    {
        lock (gate)
        {
            wanted = queued = answered = null;
            if (inFlight is { Pinned: false })
            {
                inFlight = null;
                inFlightId = 0;
            }
            var now = current;
            // Every frame while a panel is open or the pointer is over the bar: nothing new to say.
            if (now.Kind == PlanTargetKind.Unavailable && now.Block == reason && now.Reason == message) return;
            current = PlanTargetSnapshot.Unavailable(reason, message);
        }
    }

    /// <summary>Forgets every click that still waits (Plan View closed or paused).</summary>
    public void DropPins()
    {
        lock (gate)
        {
            pins.Clear();
            if (inFlight is { Pinned: true })
            {
                inFlight = null;
                inFlightId = 0;
            }
        }
    }

    /// <summary>The ground changed (an edit of ours went through): a resting pointer asks again at the next tick.</summary>
    public void GroundChanged()
    {
        lock (gate) answeredAt = long.MinValue / 2;
    }

    /// <summary>Once a frame, render thread: notes where the pointer is on the picture drawn last. Never throws.</summary>
    public void SampleFrame(Vector2? cursorPixel, PlanViewport viewport, double airDistance, bool snapToFace, bool overUi)
    {
        if (cursorPixel is not { } pixel || !viewport.CanPick(pixel))
        {
            Invalidate(PlanBlockReason.OutsideViewport, PlanViewText.ReasonOutsideViewport());
            return;
        }
        if (overUi)
        {
            Invalidate(PlanBlockReason.OverUi);
            return;
        }
        if (View(out var block) is not { } view)
        {
            // A picture that changed under the read is gone by the next frame: a target we have stays.
            if (block != PlanBlockReason.StaleFrame || !current.HasWorldTarget) Invalidate(block);
            return;
        }

        uint client = readClientSession(), server = readServerSession();
        lock (gate)
        {
            if (wanted is { } same && same.Asks(view, pixel, viewport, airDistance, snapToFace, client, server)) return;
            // back where the last answer, or the pick under way, already is
            foreach (var known in (ReadOnlySpan<PlanPickSample?>)[answered, inFlight])
            {
                if (known is null || !known.Asks(view, pixel, viewport, airDistance, snapToFace, client, server)) continue;
                wanted = known;
                queued = null;
                return;
            }
        }

        // Never clamp a pixel in a letterbox bar or on the exclusive right and bottom edges.
        if (Sample(view, pixel, viewport, airDistance, snapToFace, client, server) is not { } next)
        {
            Invalidate(PlanBlockReason.OutsideViewport, PlanViewText.ReasonOutsideViewport());
            return;
        }
        lock (gate) wanted = queued = next;
    }

    /// <summary>A click at <paramref name="pixel"/>, now: the sample whose <see cref="PlanPickSample.Answer"/> says what was
    /// clicked, at once when the pointer rested there. Null when there is nothing to pick.</summary>
    public PlanPickSample? Pin(Vector2 pixel, PlanViewport viewport, double airDistance, bool snapToFace)
    {
        if (!viewport.CanPick(pixel)) return null;
        // A click comes once: a picture that changed under the read is read again.
        var view = View(out var block);
        for (int again = 0; again < 3 && view is null && block == PlanBlockReason.StaleFrame; again++) view = View(out block);
        if (view is null) return null;
        uint client = readClientSession(), server = readServerSession();
        lock (gate)
        {
            if (answered is { Answer: not null } known && known.Asks(view, pixel, viewport, airDistance, snapToFace, client, server))
                return known;
            if (inFlight is { } asked && asked.Asks(view, pixel, viewport, airDistance, snapToFace, client, server))
            {
                asked.Pinned = true;
                return asked;
            }
        }
        if (Sample(view, pixel, viewport, airDistance, snapToFace, client, server) is not { } mine) return null;
        mine.Pinned = true;
        lock (gate) pins.Enqueue(mine);
        return mine;
    }

    // The drawn camera's picture, or why there is none. Read twice: a frame that ends in between belongs to neither.
    private CameraVisualSnapshot? View(out PlanBlockReason block)
    {
        block = PlanBlockReason.NoCameraFrame;
        var before = camera.GetVisual();
        if (!before.Ok || before.Snapshot is not { } view)
        {
            if (before.ReasonCode is CameraReason.SnapshotStale or CameraReason.SnapshotBusy) block = PlanBlockReason.StaleFrame;
            return null;
        }
        var after = camera.GetVisual();
        uint world = readClientSession();
        if (after is { Ok: true, Snapshot: { } now } && now.Frame == view.Frame && now.SessionGeneration == view.SessionGeneration &&
            (world == 0 || view.SessionGeneration == 0 || world == view.SessionGeneration))
            return view;
        Interlocked.Increment(ref staleDiscards);
        block = PlanBlockReason.StaleFrame;
        return null;
    }

    private static PlanPickSample? Sample(CameraVisualSnapshot view, Vector2 pixel, PlanViewport viewport, double air, bool snap,
        uint client, uint server)
    {
        try
        {
            return view.PickRay(pixel, viewport.Origin, viewport.Size) is { } ray
                ? new PlanPickSample(view, ray, pixel, viewport, air, snap, client, server)
                : null;
        }
        catch (ArgumentException) { return null; }
    }

    /// <summary>Each client tick: asks for the next pick when none is under way. A click goes first, then the newest pointer
    /// position, then the same place again (<paramref name="strokeHeld"/>: sooner, the stroke changes the ground).</summary>
    public void DispatchPending(bool strokeHeld = false)
    {
        if (!session.Connected || !session.Grant.CanUse) return;
        long now = clock();
        PlanPickSample send;
        lock (gate)
        {
            if (inFlight is { } lost)
            {
                if (now - askedAt < AnswerTimeoutMs) return;
                GiveUp(lost);
            }
            if (pins.TryDequeue(out var pin)) send = pin;
            else if (queued is { } newest)
            {
                send = newest;
                queued = null;
            }
            else if (answered is { } rest && ReferenceEquals(rest, wanted) &&
                     now - answeredAt >= (strokeHeld || !current.HasWorldTarget ? RefreshSoonMs : RefreshMs))
                send = rest;
            else return;
            inFlight = send;
            inFlightId = 0;
            askedAt = now;
            dispatching = true;
            repliedInSend = null;
        }

        var args = new ShaperArgs()
            .Set(PlanPickKeys.Ray, PlanPickKeys.FormatRay(send.Ray.Origin, send.Ray.Direction))
            .Set(PlanPickKeys.Near, send.Ray.NearMetres)
            .Set(PlanPickKeys.Far, send.Ray.FarMetres)
            .Set(PlanPickKeys.AirDistance, send.AirDistance)
            .Set(PlanPickKeys.SnapFace, send.SnapToFace ? 1 : 0);
        uint id = session.Send(PlanPickKeys.PickOp, args);

        Action? replied;
        lock (gate)
        {
            dispatching = false;
            replied = repliedInSend;
            repliedInSend = null;
            if (!ReferenceEquals(inFlight, send)) return; // dropped meanwhile
            if (id == 0) GiveUp(send);
            else inFlightId = id;
        }
        replied?.Invoke();
    }

    // Under the gate: no answer will come. A click hears that; a pointer still there is asked for again.
    private void GiveUp(PlanPickSample sample)
    {
        inFlight = null;
        inFlightId = 0;
        if (sample.Pinned && sample.Answer is null) sample.Answer = None(sample, PlanBlockReason.TerrainUnavailable, PlanViewText.ReasonUnavailable());
        if (ReferenceEquals(sample, wanted)) queued ??= sample;
        if (ReferenceEquals(answered, wanted)) return;
        // The pointer left that place long ago: a held brush must not go on there.
        answered = null;
        current = None(sample, PlanBlockReason.TerrainUnavailable, PlanViewText.ReasonUnavailable());
    }

    /// <summary>Consumes a server result from <see cref="IShaperSession.Result"/> if it answers a pick.</summary>
    public bool HandleResult(ShaperResult result)
    {
        if (result.Op != PlanPickKeys.PickOp) return false;
        if (Take(result.Id, () => HandleResult(result)) is { } sample)
            Commit(sample, result.Ok ? Resolve(sample, result.Data) : None(sample, PlanBlockReason.TerrainUnavailable, result.Text));
        return true;
    }

    /// <summary>Consumes a server refusal from <see cref="IShaperSession.Refusal"/> if it answers a pick.</summary>
    public bool HandleRefusal(ShaperRefusal refusal)
    {
        if (refusal.Op != PlanPickKeys.PickOp) return false;
        if (Take(refusal.Id, () => HandleRefusal(refusal)) is { } sample)
            Commit(sample, None(sample, PlanBlockReason.TerrainUnavailable, refusal.Text));
        return true;
    }

    private PlanPickSample? Take(uint id, Action again)
    {
        lock (gate)
        {
            if (dispatching && inFlight is not null)
            {
                repliedInSend = again;
                return null;
            }
            if (inFlight is { } sample && inFlightId != 0 && id == inFlightId)
            {
                inFlight = null;
                inFlightId = 0;
                return sample;
            }
        }
        Interlocked.Increment(ref staleDiscards);
        return null;
    }

    private void Commit(PlanPickSample sample, PlanTargetSnapshot found)
    {
        if (sample.ClientSession != readClientSession() || sample.ServerSession != readServerSession())
        {
            // another world: the place means nothing any more
            Interlocked.Increment(ref staleDiscards);
            sample.Answer = None(sample, PlanBlockReason.StaleFrame, null);
            return;
        }
        lock (gate)
        {
            // The server had no time to look again: what it said about this very place still stands.
            if (found.Block == PlanBlockReason.QueryBusy && ReferenceEquals(sample, answered) && current.HasWorldTarget)
            {
                answeredAt = clock();
                return;
            }
            sample.Answer = found;
            bool pointerHasIts = ReferenceEquals(wanted, answered) && !ReferenceEquals(wanted, sample);
            if (wanted is null || pointerHasIts)
            {
                Interlocked.Increment(ref staleDiscards);
                return;
            }
            answered = sample;
            answeredAt = clock();
            current = found;
        }
    }

    private static PlanTargetSnapshot None(PlanPickSample sample, PlanBlockReason block, string? reason) =>
        PlanTargetSnapshot.Unavailable(block, reason, sample.Pixel, sample.Viewport, sample.Snapshot.Frame, sample.Snapshot.SessionGeneration);

    private static PlanTargetSnapshot Resolve(PlanPickSample sample, ShaperArgs data)
    {
        string status = data.GetString(PlanPickKeys.Status);
        var (block, reason) = ParseBlock(data);
        if (status == PlanPickKeys.StatusSurface &&
            data.GetCell(PlanPickKeys.Solid) is { } solid &&
            data.GetCell(PlanPickKeys.Outside) is { } outside &&
            PlanPickKeys.TryParsePoint(data.Get(PlanPickKeys.Hit), out var hitPoint))
        {
            // The hit must lie strictly within this frame's near..far depth interval.
            if (!WithinDepth(sample, hitPoint)) return None(sample, PlanBlockReason.TerrainUnavailable, PlanViewText.ReasonUnavailable());
            var normal = PlanPickKeys.TryParseVector(data.Get(PlanPickKeys.Normal), out var parsedNormal) ? parsedNormal : Vector3.UnitY;
            return new PlanTargetSnapshot(
                sample.SnapToFace ? PlanTargetKind.OutsideFace : PlanTargetKind.Surface, block, reason,
                sample.SnapToFace ? outside : solid, solid, outside, hitPoint, normal,
                sample.Ray, sample.Pixel, sample.Viewport, sample.Snapshot.Frame, sample.Snapshot.SessionGeneration);
        }
        if (status == PlanPickKeys.StatusAir && data.GetCell(PlanPickKeys.AirCell) is { } airCell)
        {
            WorldPosition? airPoint = PlanPickKeys.TryParsePoint(data.Get(PlanPickKeys.Hit), out var p) ? p : null;
            return new PlanTargetSnapshot(
                PlanTargetKind.Air, block, reason, airCell, null, null, airPoint, Vector3.UnitY,
                sample.Ray, sample.Pixel, sample.Viewport, sample.Snapshot.Frame, sample.Snapshot.SessionGeneration);
        }
        return None(sample, block == PlanBlockReason.None ? PlanBlockReason.TerrainUnavailable : block,
            string.IsNullOrWhiteSpace(reason) ? PlanViewText.ReasonUnavailable() : reason);
    }

    private static bool WithinDepth(PlanPickSample sample, WorldPosition hit)
    {
        try { return sample.Snapshot.Project(hit, sample.Viewport.Origin, sample.Viewport.Size).WithinDepth; }
        catch (ArgumentException) { return false; }
    }

    private static (PlanBlockReason Block, string? Reason) ParseBlock(ShaperArgs data)
    {
        string rawBlock = data.GetString(PlanPickKeys.Block);
        string? reason = data.Get(PlanPickKeys.Reason);
        if (string.IsNullOrWhiteSpace(reason)) reason = null;
        return rawBlock switch
        {
            PlanPickKeys.BlockOutOfReach => (PlanBlockReason.OutOfReach, reason ?? PlanViewText.ReasonOutOfReach(128)),
            PlanPickKeys.BlockProtected => (PlanBlockReason.Protected, reason ?? PlanViewText.ReasonUnavailable()),
            PlanPickKeys.BlockUnloaded => (PlanBlockReason.TerrainUnloaded, reason ?? PlanViewText.ReasonUnloaded()),
            PlanPickKeys.BlockBusy => (PlanBlockReason.QueryBusy, reason ?? PlanViewText.ReasonQueryBusy()),
            PlanPickKeys.BlockUnavailable => (PlanBlockReason.TerrainUnavailable, reason ?? PlanViewText.ReasonUnavailable()),
            _ => (PlanBlockReason.None, reason),
        };
    }
}
