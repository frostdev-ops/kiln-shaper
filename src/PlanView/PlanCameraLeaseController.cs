using Kiln;

namespace KilnShaper.PlanView;

/// <summary>Seam over <see cref="Kiln.Camera"/> so Plan View runs identically against Kiln's real local camera service,
/// <c>KilnHarness.Camera</c>, and deterministic unit-test fakes.</summary>
public interface IPlanCameraBackend
{
    /// <summary>Local camera capabilities offered by this client build.</summary>
    CameraCapability LocalCapabilities();

    /// <summary>Requests a new local visual camera lease on the client world thread.</summary>
    Task<CameraResult> SetLocal(CameraOverride request);

    /// <summary>Replaces the active local lease on the client world thread.</summary>
    Task<CameraResult> Update(CameraLease lease, CameraOverride replacement, CameraUpdateTiming timing);

    /// <summary>Ends our own local lease on the client world thread.</summary>
    Task<CameraResult> End(CameraLease lease);

    /// <summary>Reads the rendered camera snapshot for the newest drawn frame (any thread, non-blocking).</summary>
    CameraVisualResult GetVisual();

    /// <summary>Camera lease lifecycle changes (<see cref="Camera.Changed"/>).</summary>
    event Action<CameraChange>? Changed;
}

/// <summary>Production <see cref="IPlanCameraBackend"/> backed by <see cref="Kiln.Camera"/>.</summary>
[ClientOnly]
internal sealed class KilnPlanCameraBackend : IPlanCameraBackend
{
    public CameraCapability LocalCapabilities()
    {
        if (!Capabilities.Is("camera.service")) return CameraCapability.None;
        try
        {
            var caps = Camera.GetCapabilities(CameraEndpoint.Local);
            if (Capabilities.Is("camera.rendered_snapshot")) caps |= CameraCapability.RenderedSnapshot;
            return caps;
        }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException)
        {
            return CameraCapability.None;
        }
    }

    public Task<CameraResult> SetLocal(CameraOverride request)
    {
        if (!Capabilities.Is("camera.local"))
            return Task.FromResult(Refused(CameraReason.ClientCapability, "camera.local unavailable"));
        try { return Camera.SetLocal(request); }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException)
        {
            return Task.FromResult(Refused(CameraReason.ClientCapability, e.Message));
        }
    }

    public Task<CameraResult> Update(CameraLease lease, CameraOverride replacement, CameraUpdateTiming timing)
    {
        if (!Capabilities.Is("camera.service"))
            return Task.FromResult(Refused(CameraReason.ClientCapability, "camera.service unavailable"));
        try { return Camera.Update(lease, replacement, timing); }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException)
        {
            return Task.FromResult(Refused(CameraReason.ClientCapability, e.Message));
        }
    }

    public Task<CameraResult> End(CameraLease lease)
    {
        if (!Capabilities.Is("camera.service"))
            return Task.FromResult(Refused(CameraReason.ClientCapability, "camera.service unavailable"));
        try { return Camera.End(lease); }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException)
        {
            return Task.FromResult(Refused(CameraReason.ClientCapability, e.Message));
        }
    }

    public CameraVisualResult GetVisual()
    {
        if (!Capabilities.Is("camera.rendered_snapshot"))
            return new CameraVisualResult(false, "camera.rendered_snapshot unavailable", CameraReason.NoCameraFrame, null);
        try
        {
            var visual = Camera.GetVisual();
            // Busy: the picture is being noted down this very moment, which takes far less than a frame.
            for (int again = 0; again < 8 && visual.ReasonCode == CameraReason.SnapshotBusy; again++)
            {
                Thread.SpinWait(50);
                visual = Camera.GetVisual();
            }
            return visual;
        }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException)
        {
            return new CameraVisualResult(false, e.Message, CameraReason.NoCameraFrame, null);
        }
    }

    public event Action<CameraChange>? Changed
    {
        add => Camera.Changed += value;
        remove => Camera.Changed -= value;
    }

    private static CameraResult Refused(CameraReason code, string reason) =>
        new(false, reason, code, new CameraLease(0, CameraEndpoint.Local, EntityId.None, 0), 0, CameraCommitScope.None);
}

/// <summary>Why the Plan View camera lease ended unexpectedly.</summary>
public enum PlanCameraLossKind
{
    /// <summary>Another camera owner superseded our lease (never touch or reset the newer owner's camera).</summary>
    Superseded,
    /// <summary>Another owner already held the camera when we tried to apply.</summary>
    Busy,
    /// <summary>The client world stopped (do not touch game APIs).</summary>
    WorldStopped,
    /// <summary>Capability lost, safety rejection, expiry, frame fault, or other non-superseded end.</summary>
    Ended,
}

/// <summary>Owns Plan View's local <see cref="CameraLease"/> lifecycle: single in-flight request coalescing,
/// lease renewal before expiry, <see cref="CameraResult.MayHaveApplied"/> cleanup, safe <see cref="CameraEndReason.WorldStopped"/>
/// handling, and strict ownership hygiene so Plan View NEVER resets or ends a newer camera owner's lease.</summary>
internal sealed class PlanCameraLeaseController : IDisposable
{
    /// <summary>Lease duration requested per apply/update (30 s, well inside Kiln's 120 s max).</summary>
    public static readonly TimeSpan LeaseDuration = TimeSpan.FromSeconds(30);

    /// <summary>Periodic renewal cadence so an idle overhead view never expires unexpectedly.</summary>
    public const long RenewIntervalMs = 10_000;

    /// <summary>Short fade-in/out on initial enter and exit.</summary>
    public static readonly TimeSpan EnterBlend = TimeSpan.FromMilliseconds(150);
    public static readonly TimeSpan ExitBlend = TimeSpan.FromMilliseconds(150);

    private readonly object gate = new();
    private readonly IPlanCameraBackend backend;
    private readonly Action<Action> postToClient;
    private readonly Func<long> clock;
    private readonly Action<PlanCameraLossKind, string?> onLost;

    private CameraLease? lease;
    private bool wanted;
    // Kiln answers at a later step, and one request goes out at a time: the one whose answer counts (0: none is awaited), and
    // whether it asks for a lease or updates the one we have.
    private int flight, flights;
    private bool flightApplies;
    private bool dirty;
    private bool disposed;
    private long lastSubmittedAt = long.MinValue;
    private ulong lastSubmittedRigRevision = ulong.MaxValue;
    private bool useLens;
    private int priority;

    public PlanCameraLeaseController(
        IPlanCameraBackend backend,
        Action<Action> postToClient,
        Func<long> clock,
        Action<PlanCameraLossKind, string?> onLost,
        int priority = 0)
    {
        this.backend = backend;
        this.postToClient = postToClient;
        this.clock = clock;
        this.onLost = onLost;
        this.priority = priority;
        this.backend.Changed += OnCameraChanged;
    }

    /// <summary>Whether we currently hold a confirmed active local camera lease.</summary>
    public bool HasLease { get { lock (gate) return lease is { Value: > 0 }; } }

    /// <summary>Whether a local camera override is currently desired (acquiring or holding).</summary>
    public bool Wanted { get { lock (gate) return wanted; } }

    /// <summary>The currently held lease, if any (for diagnostics and tests).</summary>
    public CameraLease? CurrentLease { get { lock (gate) return lease; } }

    /// <summary>Checks whether this client has both <see cref="CameraCapability.LocalPose"/> and
    /// <see cref="CameraCapability.RenderedSnapshot"/> required for Plan View.</summary>
    public bool IsSupported(out bool supportsLens)
    {
        var caps = backend.LocalCapabilities();
        supportsLens = (caps & CameraCapability.LocalFov) != 0;
        return (caps & CameraCapability.LocalPose) != 0 && (caps & CameraCapability.RenderedSnapshot) != 0;
    }

    /// <summary>Begins holding the local visual camera at <paramref name="rig"/>'s current pose. Client main thread.</summary>
    public bool Acquire(PlanCameraRig rig)
    {
        if (!IsSupported(out bool supportsLens)) return false;
        int mine;
        CameraOverride request;
        ulong rev;
        lock (gate)
        {
            if (disposed) return false;
            useLens = supportsLens;
            wanted = true;
            dirty = false;
            if (lease is { Value: > 0 } existing)
            {
                // Already own a lease: push an immediate update instead of re-applying.
                dirty = true;
                FlushLocked(rig);
                return true;
            }
            if (flight != 0)
            {
                // Asked for before we let go of the camera, not answered yet: its lease will do, moved to the new pose.
                dirty = true;
                return true;
            }
            mine = flight = ++flights;
            flightApplies = true;
            rev = rig.Revision;
            lastSubmittedRigRevision = rev;
            lastSubmittedAt = clock();
            request = rig.BuildOverride(useLens, LeaseDuration, EnterBlend, ExitBlend, priority);
        }

        Task<CameraResult> task;
        try { task = backend.SetLocal(request); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            lock (gate)
            {
                if (flight == mine) { flight = 0; wanted = false; }
            }
            onLost(PlanCameraLossKind.Ended, e.Message);
            return false;
        }
        ObserveResult(task, mine, isApply: true, rig);
        return true;
    }

    /// <summary>Pushes pose changes or periodic renewals while Plan View owns the camera. Client main thread.</summary>
    public void Sync(PlanCameraRig rig)
    {
        lock (gate)
        {
            if (disposed || !wanted) return;
            bool rigChanged = rig.Revision != lastSubmittedRigRevision;
            bool renewalDue = lease is { Value: > 0 } && clock() - lastSubmittedAt >= RenewIntervalMs;
            if (rigChanged || renewalDue) dirty = true;
            FlushLocked(rig);
        }
    }

    /// <summary>Releases our own local camera lease cleanly (if we still hold one). NEVER ends a lease owned by
    /// another mod or one that already ended/was superseded. Client main thread.</summary>
    public void Release()
    {
        CameraLease? toEnd;
        lock (gate)
        {
            wanted = false;
            dirty = false;
            toEnd = lease;
            lease = null;
            // An update of the lease that ends here: its answer means nothing any more. An apply under way still brings a lease;
            // HandleResultOnClient ends that one, or keeps it when the camera is wanted again by then.
            if (!flightApplies) flight = 0;
        }
        if (toEnd is { Value: > 0 } owned)
            EndLeaseSafely(owned);
    }

    /// <summary>Forgets our lease state without touching Kiln's camera service (for <see cref="CameraEndReason.WorldStopped"/>
    /// or teardown after ownership was already lost).</summary>
    public void ForgetWithoutCallingCamera()
    {
        lock (gate)
        {
            wanted = false;
            dirty = false;
            flight = 0;
            lease = null;
        }
    }

    private void FlushLocked(PlanCameraRig rig)
    {
        if (!wanted || !dirty || flight != 0 || lease is not { Value: > 0 } active) return;
        int mine = flight = ++flights;
        flightApplies = false;
        dirty = false;
        lastSubmittedRigRevision = rig.Revision;
        lastSubmittedAt = clock();
        var replacement = rig.BuildOverride(useLens, LeaseDuration, TimeSpan.Zero, ExitBlend, priority);

        Task<CameraResult> task;
        try { task = backend.Update(active, replacement, CameraUpdateTiming.Restart); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            flight = 0;
            wanted = false;
            lease = null;
            postToClient(() => onLost(PlanCameraLossKind.Ended, e.Message));
            return;
        }
        ObserveResult(task, mine, isApply: false, rig);
    }

    private void ObserveResult(Task<CameraResult> task, int mine, bool isApply, PlanCameraRig rig)
    {
        if (task.IsCompletedSuccessfully)
        {
            var result = task.Result;
            postToClient(() => HandleResultOnClient(result, mine, isApply, rig));
            return;
        }
        _ = task.ContinueWith(t =>
        {
            if (t.IsCanceled)
            {
                lock (gate) { if (flight == mine) flight = 0; }
                return;
            }
            if (t.IsFaulted)
            {
                string? msg = t.Exception?.GetBaseException().Message;
                bool notify = false;
                lock (gate)
                {
                    if (flight == mine)
                    {
                        flight = 0;
                        notify = wanted;
                        wanted = false;
                        lease = null;
                    }
                }
                if (notify) postToClient(() => onLost(PlanCameraLossKind.Ended, msg));
                return;
            }

            var result = t.Result;
            postToClient(() => HandleResultOnClient(result, mine, isApply, rig));
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void HandleResultOnClient(CameraResult result, int mine, bool isApply, PlanCameraRig rig)
    {
        CameraLease? orphanToEnd = null;
        PlanCameraLossKind? loss = null;
        string? lossReason = null;

        lock (gate)
        {
            bool awaited = flight == mine;
            if (awaited) flight = 0;
            if (disposed || !awaited || !wanted)
            {
                // Released or superseded while request was in flight.
                // End the lease ONLY if it is a freshly applied lease of ours that succeeded or MayHaveApplied
                // (never touch another owner's lease, and never end a refused Busy/Superseded call).
                if (isApply && (result.Ok || result.MayHaveApplied) && result.Lease.Value != 0 &&
                    result.Lease.Endpoint == CameraEndpoint.Local)
                {
                    orphanToEnd = result.Lease;
                }
            }
            else
            {
                if (result.Ok)
                {
                    lease = result.Lease;
                    if (dirty) FlushLocked(rig);
                }
                else
                {
                    // If a local apply wasn't confirmed but MayHaveApplied, release our own ambiguous lease cleanly.
                    if (isApply && result.MayHaveApplied && result.Lease.Value != 0 &&
                        result.Lease.Endpoint == CameraEndpoint.Local)
                    {
                        orphanToEnd = result.Lease;
                    }

                    if (isApply)
                    {
                        wanted = false;
                        lease = null;
                        loss = result.ReasonCode switch
                        {
                            CameraReason.Busy or CameraReason.ResourceBusy => PlanCameraLossKind.Busy,
                            CameraReason.StaleWorld => PlanCameraLossKind.WorldStopped,
                            _ => PlanCameraLossKind.Ended,
                        };
                        lossReason = result.Reason;
                    }
                    else
                    {
                        // An Update refusal can leave the lease alive (e.g. RateLimit / Bounds) or mean the lease already ended.
                        if (result.ReasonCode is CameraReason.UnknownLease or CameraReason.ForeignOwner or CameraReason.StaleWorld
                            or CameraReason.Cancelled or CameraReason.FrameFault or CameraReason.ClientCapability)
                        {
                            wanted = false;
                            lease = null;
                            loss = result.ReasonCode == CameraReason.StaleWorld ? PlanCameraLossKind.WorldStopped : PlanCameraLossKind.Ended;
                            lossReason = result.Reason;
                        }
                        else if (result.MayHaveApplied && result.Lease.Value != 0)
                        {
                            wanted = false;
                            orphanToEnd = result.Lease;
                            lease = null;
                            loss = PlanCameraLossKind.Ended;
                            lossReason = result.Reason;
                        }
                    }
                }
            }
        }

        if (orphanToEnd is { Value: > 0 } orphan)
            EndLeaseSafely(orphan);
        if (loss is { } kind)
            onLost(kind, lossReason);
    }

    private void OnCameraChanged(CameraChange change)
    {
        if (change.Lease.Endpoint != CameraEndpoint.Local || change.Kind != CameraChangeKind.Ended) return;

        bool ours = false;
        lock (gate)
        {
            if (lease is { Value: var id } && id != 0 && id == change.Lease.Value)
            {
                ours = true;
                lease = null;
                wanted = false;
                dirty = false;
                flight = 0;
            }
        }
        if (!ours) return;

        // WorldStopped may arrive on the destroying thread: never touch game APIs synchronously here!
        var kind = change.EndReason switch
        {
            CameraEndReason.Superseded => PlanCameraLossKind.Superseded,
            CameraEndReason.WorldStopped => PlanCameraLossKind.WorldStopped,
            CameraEndReason.Released or CameraEndReason.CancelledBeforeApply => (PlanCameraLossKind?)null,
            _ => PlanCameraLossKind.Ended,
        };
        if (kind is { } loss)
            postToClient(() => onLost(loss, change.Reason));
    }

    private void EndLeaseSafely(CameraLease owned)
    {
        try
        {
            var endTask = backend.End(owned);
            // Observe faults silently so unobserved task exceptions never surface on teardown.
            _ = endTask.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Teardown must never unwind into game or caller loops.
        }
    }

    public void Dispose()
    {
        CameraLease? toEnd;
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            wanted = false;
            dirty = false;
            toEnd = lease;
            lease = null;
        }
        backend.Changed -= OnCameraChanged;
        if (toEnd is { Value: > 0 } owned)
            EndLeaseSafely(owned);
    }
}
