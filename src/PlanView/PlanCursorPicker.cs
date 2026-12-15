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

    /// <summary>Converts to a <see cref="ShaperTarget"/> for <see cref="IShaperTargetSource"/> consumers
    /// (selection corners, tools, Blueprint/Site paste, terrain eyedropper).</summary>
    public ShaperTarget ToShaperTarget()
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

/// <summary>Optional direct hosted ray querier seam (for unit tests exercising the exact <c>Scheduler.Post</c> +
/// <c>Queries.RaycastVoxels</c> + <c>Client.Post</c> contract directly without going through <c>plan.pick</c>).</summary>
public interface IPlanRayQuerier
{
    /// <summary>Queues a query for <paramref name="ray"/> on the supported server tick thread and invokes
    /// <paramref name="deliver"/> back on the client thread once resolved.</summary>
    void Query(
        CameraPickRay ray,
        double airDistance,
        bool snapToFace,
        Func<bool> stillCurrent,
        Action<ShaperArgs> deliver);
}

/// <summary>Pairs same-frame <see cref="CameraVisualSnapshot"/> + cursor pixel + picture viewport, dispatches
/// coalesced queries on the supported server tick thread (<c>plan.pick</c> via <see cref="IShaperSession"/> or an
/// explicit <see cref="IPlanRayQuerier"/>), and discards every stale or superseded reply without overwriting or
/// clearing a newer target.</summary>
internal sealed class PlanCursorPicker
{
    private const double PosePosTolerance = 1e-4;
    private const float PoseRotDotTolerance = 1f - 1e-5f;
    private const float PixelToleranceSq = 0.25f; // 0.5 px

    private sealed record PickSample(
        long Sequence,
        CameraVisualSnapshot Snapshot,
        CameraPickRay Ray,
        Vector2 Pixel,
        PlanViewport Viewport,
        double AirDistance,
        bool SnapToFace,
        uint ClientSession,
        uint ServerSession);

    private readonly object gate = new();
    private readonly IPlanCameraBackend camera;
    private readonly IShaperSession session;
    private readonly Func<uint> readClientSession;
    private readonly Func<uint> readServerSession;
    private readonly IPlanRayQuerier? directQuerier;

    private long latestSequence;
    private PickSample? queued;
    private PickSample? inFlight;
    private uint inFlightRequestId;
    private bool dispatching;
    private ShaperResult? deferredSyncResult;
    private ShaperRefusal? deferredSyncRefusal;
    private PickSample? lastAcceptedSample;
    private volatile PlanTargetSnapshot current = PlanTargetSnapshot.Unavailable(PlanBlockReason.NoCameraFrame);

    /// <summary>Number of stale/mismatched samples or replies discarded (for diagnostics and tests).</summary>
    public int StaleDiscards => Volatile.Read(ref staleDiscards);
    private int staleDiscards;

    /// <summary>Latest resolved target snapshot (safe to read from render and client main threads).</summary>
    public PlanTargetSnapshot Current => current;

    public PlanCursorPicker(
        IPlanCameraBackend camera,
        IShaperSession session,
        Func<uint> readClientSession,
        Func<uint> readServerSession,
        IPlanRayQuerier? directQuerier = null)
    {
        this.camera = camera;
        this.session = session;
        this.readClientSession = readClientSession;
        this.readServerSession = readServerSession;
        this.directQuerier = directQuerier;
    }

    /// <summary>Invalidates all queued and in-flight queries and clears the current target immediately.</summary>
    public void Invalidate(PlanBlockReason reason = PlanBlockReason.NoCameraFrame, string? message = null)
    {
        uint cancelId = 0;
        lock (gate)
        {
            latestSequence++;
            queued = null;
            inFlight = null;
            cancelId = inFlightRequestId;
            inFlightRequestId = 0;
            lastAcceptedSample = null;
        }
        current = PlanTargetSnapshot.Unavailable(reason, message);
        if (cancelId != 0) session.Cancel(cancelId);
    }

    /// <summary>Called on the render thread during a frame. Reads <see cref="IPlanCameraBackend.GetVisual"/> on BOTH
    /// sides of cursor/viewport sampling and discards immediately if the camera frame or world session changed.
    /// Never throws inside the render callback.</summary>
    public PlanTargetSnapshot SampleFrame(
        bool canPick,
        Vector2? cursorPixel,
        PlanViewport viewport,
        double airDistance,
        bool snapToFace,
        IReadOnlyList<PlanRect>? uiExclusions = null,
        PlanBlockReason inactiveBlock = PlanBlockReason.NoCameraFrame)
    {
        if (!canPick)
        {
            Invalidate(inactiveBlock);
            return current;
        }

        var beforeRes = camera.GetVisual();
        if (!beforeRes.Ok || beforeRes.Snapshot is not { } before)
        {
            var reason = beforeRes.ReasonCode == CameraReason.SnapshotStale ? PlanBlockReason.StaleFrame : PlanBlockReason.NoCameraFrame;
            Invalidate(reason);
            return current;
        }

        if (cursorPixel is not { } pixel || !viewport.CanPick(pixel))
        {
            Invalidate(PlanBlockReason.OutsideViewport, PlanViewText.ReasonOutsideViewport());
            return current;
        }

        if (uiExclusions is not null)
        {
            for (int i = 0; i < uiExclusions.Count; i++)
            {
                if (uiExclusions[i].Contains(pixel))
                {
                    Invalidate(PlanBlockReason.OverUi);
                    return current;
                }
            }
        }

        CameraPickRay? ray;
        try { ray = before.PickRay(pixel, viewport.Origin, viewport.Size); }
        catch (ArgumentException)
        {
            Invalidate(PlanBlockReason.NoCameraFrame);
            return current;
        }

        if (ray is null)
        {
            // Never clamp clicks in letterbox/pillarbox bars or on right/bottom exclusive edges.
            Invalidate(PlanBlockReason.OutsideViewport, PlanViewText.ReasonOutsideViewport());
            return current;
        }

        var afterRes = camera.GetVisual();
        if (!afterRes.Ok || afterRes.Snapshot is not { } after ||
            after.Frame != before.Frame || after.SessionGeneration != before.SessionGeneration)
        {
            Interlocked.Increment(ref staleDiscards);
            Invalidate(PlanBlockReason.StaleFrame);
            return current;
        }

        uint clientSess = readClientSession();
        uint serverSess = readServerSession();
        if (clientSess != 0 && before.SessionGeneration != 0 && clientSess != before.SessionGeneration)
        {
            Interlocked.Increment(ref staleDiscards);
            Invalidate(PlanBlockReason.StaleFrame);
            return current;
        }

        lock (gate)
        {
            if (lastAcceptedSample is { } prev && SameQueryInputs(prev, before, pixel, viewport, airDistance, snapToFace, clientSess, serverSess))
            {
                // Camera pose, lens, cursor, viewport and world sessions are unchanged: keep current target steady.
                return current;
            }
            if (inFlight is { } active && SameQueryInputs(active, before, pixel, viewport, airDistance, snapToFace, clientSess, serverSess))
            {
                return current;
            }
            if (queued is { } pending && SameQueryInputs(pending, before, pixel, viewport, airDistance, snapToFace, clientSess, serverSess))
            {
                return current;
            }

            long seq = ++latestSequence;
            queued = new PickSample(seq, before, ray, pixel, viewport, airDistance, snapToFace, clientSess, serverSess);
            // Clear stale target immediately once camera/cursor/viewport changed so a click cannot hit an old cell.
            current = PlanTargetSnapshot.Unavailable(PlanBlockReason.None, null, pixel, viewport, before.Frame, before.SessionGeneration);
        }

        return current;
    }

    /// <summary>Dispatches the newest queued cursor pick on the client main thread. Coalesces rapid cursor/camera
    /// changes so at most one pick runs at a time.</summary>
    public void DispatchPending()
    {
        PickSample? toSend;
        uint cancelOld = 0;
        lock (gate)
        {
            if (queued is null) return;
            toSend = queued;
            queued = null;
            if (inFlightRequestId != 0)
            {
                cancelOld = inFlightRequestId;
                inFlightRequestId = 0;
            }
            inFlight = toSend;
        }

        if (cancelOld != 0) session.Cancel(cancelOld);

        if (directQuerier is not null)
        {
            long seq = toSend.Sequence;
            directQuerier.Query(
                toSend.Ray,
                toSend.AirDistance,
                toSend.SnapToFace,
                () => IsSampleStillCurrent(toSend),
                data => CommitReply(seq, toSend, data));
            return;
        }

        if (!session.Connected || !session.Grant.CanUse)
        {
            lock (gate) { if (ReferenceEquals(inFlight, toSend)) inFlight = null; }
            return;
        }

        var args = new ShaperArgs()
            .Set(PlanPickKeys.Ray, PlanPickKeys.FormatRay(toSend.Ray.Origin, toSend.Ray.Direction))
            .Set(PlanPickKeys.Near, toSend.Ray.NearMetres)
            .Set(PlanPickKeys.Far, toSend.Ray.FarMetres)
            .Set(PlanPickKeys.AirDistance, toSend.AirDistance)
            .Set(PlanPickKeys.SnapFace, toSend.SnapToFace ? 1 : 0);

        lock (gate)
        {
            dispatching = true;
            deferredSyncResult = null;
            deferredSyncRefusal = null;
        }
        uint id = session.Send(PlanPickKeys.PickOp, args);
        ShaperResult? syncRes;
        ShaperRefusal? syncRef;
        lock (gate)
        {
            dispatching = false;
            syncRes = deferredSyncResult;
            syncRef = deferredSyncRefusal;
            deferredSyncResult = null;
            deferredSyncRefusal = null;
            if (ReferenceEquals(inFlight, toSend))
            {
                if (id == 0) inFlight = null;
                else inFlightRequestId = id;
            }
            else if (id != 0)
            {
                session.Cancel(id);
            }
        }
        if (syncRes is not null) HandleResult(syncRes);
        if (syncRef is not null) HandleRefusal(syncRef);
    }

    /// <summary>Consumes a server result from <see cref="IShaperSession.Result"/> if it matches our pick request.</summary>
    public bool HandleResult(ShaperResult result)
    {
        if (result.Op != PlanPickKeys.PickOp) return false;

        PickSample? matched = null;
        lock (gate)
        {
            if (dispatching && inFlightRequestId == 0 && inFlight is not null)
            {
                deferredSyncResult = result;
                return true;
            }
            if (inFlightRequestId != 0 && result.Id == inFlightRequestId && inFlight is not null)
            {
                matched = inFlight;
                inFlight = null;
                inFlightRequestId = 0;
            }
        }

        if (matched is null)
        {
            Interlocked.Increment(ref staleDiscards);
            return true;
        }

        if (!result.Ok)
        {
            CommitUnavailable(matched.Sequence, matched, PlanBlockReason.TerrainUnavailable, result.Text);
            return true;
        }

        CommitReply(matched.Sequence, matched, result.Data);
        return true;
    }

    /// <summary>Consumes a server refusal from <see cref="IShaperSession.Refusal"/> if it matches our pick request.</summary>
    public bool HandleRefusal(ShaperRefusal refusal)
    {
        if (refusal.Op != PlanPickKeys.PickOp) return false;

        PickSample? matched = null;
        lock (gate)
        {
            if (dispatching && inFlightRequestId == 0 && inFlight is not null)
            {
                deferredSyncRefusal = refusal;
                return true;
            }
            if (inFlightRequestId != 0 && refusal.Id == inFlightRequestId && inFlight is not null)
            {
                matched = inFlight;
                inFlight = null;
                inFlightRequestId = 0;
            }
        }

        if (matched is null)
        {
            Interlocked.Increment(ref staleDiscards);
            return true;
        }

        CommitUnavailable(matched.Sequence, matched, PlanBlockReason.TerrainUnavailable, refusal.Text);
        return true;
    }

    private void CommitReply(long seq, PickSample sample, ShaperArgs data)
    {
        if (!IsSampleStillCurrent(sample))
        {
            Interlocked.Increment(ref staleDiscards);
            return;
        }

        string status = data.GetString(PlanPickKeys.Status);
        var (block, reason) = ParseBlock(data);

        PlanTargetSnapshot resolved;
        if (status == PlanPickKeys.StatusSurface &&
            data.GetCell(PlanPickKeys.Solid) is { } solid &&
            data.GetCell(PlanPickKeys.Outside) is { } outside &&
            PlanPickKeys.TryParsePoint(data.Get(PlanPickKeys.Hit), out var hitPoint))
        {
            // Verify hit lies strictly within this frame's near..far depth interval.
            CameraProjection proj;
            try { proj = sample.Snapshot.Project(hitPoint, sample.Viewport.Origin, sample.Viewport.Size); }
            catch (ArgumentException)
            {
                Interlocked.Increment(ref staleDiscards);
                return;
            }
            if (!proj.WithinDepth)
            {
                resolved = PlanTargetSnapshot.Unavailable(PlanBlockReason.TerrainUnavailable,
                    PlanViewText.ReasonUnavailable(), sample.Pixel, sample.Viewport, sample.Snapshot.Frame, sample.Snapshot.SessionGeneration);
            }
            else
            {
                var normal = PlanPickKeys.TryParseVector(data.Get(PlanPickKeys.Normal), out var parsedNormal) ? parsedNormal : Vector3.UnitY;
                var kind = sample.SnapToFace ? PlanTargetKind.OutsideFace : PlanTargetKind.Surface;
                var cell = sample.SnapToFace ? outside : solid;
                resolved = new PlanTargetSnapshot(
                    kind, block, reason, cell, solid, outside, hitPoint, normal,
                    sample.Ray, sample.Pixel, sample.Viewport, sample.Snapshot.Frame, sample.Snapshot.SessionGeneration);
            }
        }
        else if (status == PlanPickKeys.StatusAir && data.GetCell(PlanPickKeys.AirCell) is { } airCell)
        {
            WorldPosition? airPoint = PlanPickKeys.TryParsePoint(data.Get(PlanPickKeys.Hit), out var p) ? p : null;
            resolved = new PlanTargetSnapshot(
                PlanTargetKind.Air, block, reason, airCell, null, null, airPoint, Vector3.UnitY,
                sample.Ray, sample.Pixel, sample.Viewport, sample.Snapshot.Frame, sample.Snapshot.SessionGeneration);
        }
        else
        {
            resolved = PlanTargetSnapshot.Unavailable(
                block == PlanBlockReason.None ? PlanBlockReason.TerrainUnavailable : block,
                string.IsNullOrWhiteSpace(reason) ? PlanViewText.ReasonUnavailable() : reason,
                sample.Pixel, sample.Viewport, sample.Snapshot.Frame, sample.Snapshot.SessionGeneration);
        }

        lock (gate)
        {
            if (seq != latestSequence)
            {
                Interlocked.Increment(ref staleDiscards);
                return;
            }
            if (ReferenceEquals(inFlight, sample)) inFlight = null;
            lastAcceptedSample = sample;
            current = resolved;
        }
    }

    private void CommitUnavailable(long seq, PickSample sample, PlanBlockReason block, string? reason)
    {
        if (!IsSampleStillCurrent(sample))
        {
            Interlocked.Increment(ref staleDiscards);
            return;
        }
        lock (gate)
        {
            if (seq != latestSequence)
            {
                Interlocked.Increment(ref staleDiscards);
                return;
            }
            if (ReferenceEquals(inFlight, sample)) inFlight = null;
            lastAcceptedSample = sample;
            current = PlanTargetSnapshot.Unavailable(block, reason, sample.Pixel, sample.Viewport,
                sample.Snapshot.Frame, sample.Snapshot.SessionGeneration);
        }
    }

    private bool IsSampleStillCurrent(PickSample sample)
    {
        lock (gate)
        {
            if (sample.Sequence != latestSequence) return false;
        }

        uint curClient = readClientSession();
        if (sample.ClientSession != 0 && curClient != sample.ClientSession) return false;
        uint curServer = readServerSession();
        if (sample.ServerSession != 0 && curServer != sample.ServerSession) return false;

        var visual = camera.GetVisual();
        if (!visual.Ok || visual.Snapshot is not { } now) return false;
        if (now.SessionGeneration != sample.Snapshot.SessionGeneration) return false;
        if (now.Frame < sample.Snapshot.Frame) return false;

        return SameVisualCamera(sample.Snapshot, now);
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

    private static bool SameQueryInputs(
        PickSample a,
        CameraVisualSnapshot snap,
        Vector2 pixel,
        PlanViewport viewport,
        double airDistance,
        bool snapToFace,
        uint clientSess,
        uint serverSess) =>
        a.ClientSession == clientSess &&
        a.ServerSession == serverSess &&
        a.SnapToFace == snapToFace &&
        Math.Abs(a.AirDistance - airDistance) < 1e-4 &&
        a.Viewport == viewport &&
        Vector2.DistanceSquared(a.Pixel, pixel) <= PixelToleranceSq &&
        SameVisualCamera(a.Snapshot, snap);

    internal static bool SameVisualCamera(CameraVisualSnapshot a, CameraVisualSnapshot b)
    {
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
        float dot = MathF.Abs(qa.X * qb.X + qa.Y * qb.Y + qa.Z * qb.Z + qa.W * qb.W);
        return dot >= PoseRotDotTolerance;
    }
}
