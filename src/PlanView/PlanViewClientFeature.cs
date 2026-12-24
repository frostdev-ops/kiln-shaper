using System.Numerics;
using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.PlanView;

/// <summary>Opt-in cursor-driven overhead Plan View for Kiln Shaper (<see cref="IShaperClientFeature"/> +
/// <see cref="IShaperTargetSource"/>). Uses Kiln's local visual camera (<see cref="Camera.SetLocal"/>) and same-frame
/// cursor ray (<see cref="CameraVisualSnapshot.PickRay"/>) while keeping normal crosshair mode untouched when off,
/// never moving the player avatar or game aim, and validating every world edit through server rules.</summary>
public sealed class PlanViewClientFeature : IShaperClientFeature, IShaperTargetSource
{
    public const string HintOwner = "plan-view";
    public const int HintPriority = ShaperHints.ModePriority + 5;

    private readonly IShaperSession session;
    private readonly Func<bool> modeActive;
    private readonly IPlanCameraBackend cameraBackend;
    private readonly IPlanEnvironment environment;
    private readonly Func<PlanViewSettings> readSettings;
    private readonly Action<bool> saveEdgePan;
    private readonly PlanViewBindings bindings;
    private readonly PlanCameraRig rig;
    private readonly PlanCameraLeaseController leaseController;
    private readonly PlanCursorPicker picker;
    private readonly PlanButtonGuard buttonGuard = new();
    private readonly PlanHeldNavKeys heldNav = new();
    private readonly ShaperHintBoard hints;
    private readonly Action<string> toast;
    private readonly Action<string> warn;
    private readonly Func<long> clock;
    private readonly Action<Action> postToClient;
    private readonly IPlanActionSink fallbackSink;
    private readonly TickGuard? tickGuard;
    private readonly IDisposable? renderSub;
    private readonly KeyListener? keyListener, heldKeyListener;
    private readonly bool liveMode;

    private UiWindow? inputWindow;
    private (float Width, float Height, float Scale) inputWindowViewport;
    private volatile bool planOn;
    private volatile bool suspended;
    private volatile bool pausedForPanel;
    private volatile bool disposed;

    private long lastTickMs;
    private long nextRepeatMs;
    private double repeatIntervalMs;
    private uint lastWorldSession;
    private ShaperGrid grid = ShaperGrid.Default;
    private double airDistance = 8.0;
    private bool snapToFace;
    private Vector2? lastPointer;
    private volatile bool edgeWaits;       // edge pan does nothing until the pointer moves
    private PlanViewport lastViewport;
    private float lastSurfaceWidth = 1920f;
    private float lastSurfaceHeight = 1080f;
    private float lastUiScale = 1f;
    private PlanTopBarLayout lastTopBar;
    private Func<float, float, PlanViewport>? viewportOverride;

    // What the tool in use shows at the aim: worked out on the tick, drawn on the render thread.
    private sealed record ToolShown(AimToolState State, IReadOnlyList<CellPos>? Sweep, ShaperFace? WheelSide = null);
    private static readonly ToolShown NoTool = new(default, null);
    private volatile ToolShown tool = NoTool;
    private readonly AimDrawer aimDrawer = new();
    private BlockGrid.Memory areaGrid;
    private readonly PlanPill pill = new();
    private (SelectionWire Wire, ShaperGrid Grid, CurveDisplay? Path)? curveShown;

    // The bar's and the hint row's words, put together again when something in them changed (and now and then: the language).
    private readonly record struct Words(PlanViewBindingMap Keys, int Height, bool EdgePan, float Width, float Unit, float TextScale, long Second);
    private Words barFor, hintsFor;
    private ShaperHintRow? hintRow;

    // Clicks that wait for the pick of the pixel they were made on (client thread), and what Read shows meanwhile: corners
    // take the session's target, so the clicked cell has to be that before the click is acted on.
    private readonly Queue<PlanPress> presses = [];
    private volatile PlanTargetSnapshot? clicked;
    private volatile PlanTargetSnapshot? lastRead;
    private bool wheelIsTheTools;          // client thread: a notch on its way to the armed tool
    private KeyMods heldMods;              // the modifiers of the last pointer sample
    private volatile IReadOnlyList<PlanRect>? extraBlocked;
    private volatile Blocked blocked = new(default, null, []);

    /// <summary>A click older than this without its answer counts as "nothing there".</summary>
    private const long PressLimitMs = 3000;

    // Where Shaper itself draws over the picture, and what the list was made from.
    private sealed record Blocked(PlanRect Bar, IReadOnlyList<PlanRect>? Extra, PlanRect[] Rects);

    private enum PlanHand { Primary, Secondary, Sample }

    private sealed class PlanPress(PlanHand hand, KeyMods mods, PlanPickSample sample, long at, long pressedAt)
    {
        public PlanHand Hand => hand;
        public KeyMods Mods => mods;
        public PlanPickSample Sample => sample;
        public long At => at;
        /// <summary>When the button went down; <see cref="At"/> is when the client heard of it.</summary>
        public long PressedAt => pressedAt;
        /// <summary>The button came up before the answer did.</summary>
        public bool Released { get; set; }
        /// <summary>Read showed it a whole tick ago.</summary>
        public bool Shown { get; set; }
    }

    /// <summary>Auto-discovered by <see cref="ShaperFeatures.StartClient"/>.</summary>
    public PlanViewClientFeature(ModContext context, IShaperSession session, Func<bool> modeActive)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(modeActive);

        liveMode = true;
        this.session = session;
        this.modeActive = modeActive;
        tickGuard = TickGuard.For(context);
        postToClient = a => Kiln.Client.Post(a);
        clock = () => Environment.TickCount64;
        hints = ShaperHints.Board;
        toast = ShaperToasts.Show;
        warn = ShaperToasts.Refuse;

        ModConfig<PlanViewSettings>? planConfig = null;
        try
        {
            planConfig = Config.Find("kiln-shaper-" + PlanViewSettings.ConfigName + "-client") as ModConfig<PlanViewSettings>
                ?? Config.Register<PlanViewSettings>(ConfigKind.Client, PlanViewSettings.ConfigName);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            context.Log.Debug($"Kiln Shaper Plan View: using default settings ({e.Message})");
        }
        var unsaved = new PlanViewSettings();
        readSettings = () => planConfig?.Value ?? unsaved;
        // TrySet is for Kiln's tick thread only (see ShaperClient.SaveBrush).
        saveEdgePan = on => context.Scheduler.Post(() =>
        {
            if (planConfig is null) unsaved.EdgePanEnabled = on;
            else if (!planConfig.TrySet(PlanViewSettings.EdgePanKey, on, out string? error))
                context.Log.Debug($"Kiln Shaper Plan View: the edge pan setting wasn't saved: {error}");
        });

        cameraBackend = new KilnPlanCameraBackend();
        environment = new KilnPlanEnvironment(() => ResolveSink().PanelOpen);
        bindings = new PlanViewBindings();
        if (Ui.Available) bindings.Register();

        rig = new PlanCameraRig(readSettings());
        leaseController = new PlanCameraLeaseController(cameraBackend, postToClient, clock, OnCameraLost);
        picker = new PlanCursorPicker(
            cameraBackend,
            session,
            () => Kiln.Client.ClientWorldSession,
            () => Kiln.Client.IsHosting ? Kiln.Client.ServerWorldSession : 0,
            clock);
        fallbackSink = new SessionFallbackPlanActionSink(session, toast: warn);

        session.Result += OnSessionResult;
        session.Refusal += OnSessionRefusal;
        session.GrantChanged += OnGrantChanged;

        Kiln.Client.Tick += OnClientTick;
        renderSub = Events.On<RenderFrameEvent>(OnRenderFrame);
        if (Ui.Available)
        {
            keyListener = Listening(KeyInput.Listen(OnKeyInput, KeyListenFlags.Mouse));
            heldKeyListener = Listening(KeyInput.Listen(OnHeldKey, KeyListenFlags.Mouse | KeyListenFlags.Own));
        }
        Register();
        WorldCanvas.Follow(this);
    }

    private static KeyListener? Listening(KeyListener listener)
    {
        if (listener.Ok) return listener;
        listener.Dispose();
        return null;
    }

    // ui-feel: the card's way in (Settings → Display): the running Plan View of a session.
    private static readonly ConditionalWeakTable<IShaperSession, PlanViewClientFeature> Running = new();
    internal void Register() { lock (Running) Running.AddOrUpdate(session, this); }
    internal static PlanViewClientFeature? For(IShaperSession session) { lock (Running) return Running.TryGetValue(session, out var f) && !f.disposed ? f : null; }

    /// <summary>Deterministic offline constructor for unit and integration tests.</summary>
    internal PlanViewClientFeature(
        IShaperSession session,
        Func<bool> modeActive,
        IPlanCameraBackend cameraBackend,
        IPlanEnvironment environment,
        Func<PlanViewSettings>? readSettings = null,
        PlanViewBindings? bindings = null,
        IPlanActionSink? actionSink = null,
        ShaperHintBoard? hints = null,
        Action<string>? toast = null,
        Action<string>? warn = null,
        Func<long>? clock = null,
        Action<Action>? postToClient = null,
        Action<bool>? saveEdgePan = null,
        Func<float, float, PlanViewport>? viewportOverride = null)
    {
        liveMode = false;
        this.session = session;
        this.modeActive = modeActive;
        this.cameraBackend = cameraBackend;
        this.environment = environment;
        this.readSettings = readSettings ?? (() => new PlanViewSettings());
        this.saveEdgePan = saveEdgePan ?? (_ => { });
        this.bindings = bindings ?? new PlanViewBindings();
        this.hints = hints ?? new ShaperHintBoard();
        this.toast = toast ?? (_ => { });
        this.warn = warn ?? (_ => { });
        this.clock = clock ?? (() => Environment.TickCount64);
        this.postToClient = postToClient ?? (a => a());
        this.viewportOverride = viewportOverride;

        rig = new PlanCameraRig(this.readSettings());
        leaseController = new PlanCameraLeaseController(cameraBackend, this.postToClient, this.clock, OnCameraLost);
        picker = new PlanCursorPicker(
            cameraBackend,
            session,
            () => environment.Read().ClientWorldSession,
            () => environment.Read().ServerWorldSession,
            this.clock);
        fallbackSink = actionSink ?? new SessionFallbackPlanActionSink(session, toast: this.warn);

        session.Result += OnSessionResult;
        session.Refusal += OnSessionRefusal;
        session.GrantChanged += OnGrantChanged;
    }

    // ---- public / internal state ----

    /// <summary>Whether Plan View is toggled on (even if temporarily suspended by a menu, chat or focus loss).</summary>
    public bool Enabled => planOn;

    /// <summary>Whether Plan View is temporarily suspended (menu, chat, popup, Kiln menu, text input or focus loss).</summary>
    public bool Suspended => suspended;

    /// <summary>Whether Plan View world interaction is paused because Shaper's own panel/ring is open.</summary>
    public bool PausedForPanel => pausedForPanel;

    /// <summary>Whether Plan View currently holds an active local camera lease.</summary>
    public bool HasCameraLease => leaseController.HasLease;
    internal CameraLease? CameraLease => leaseController.CurrentLease;

    /// <summary>Underlying overhead camera rig.</summary>
    public PlanCameraRig Rig => rig;

    /// <summary>The newest answer about the cursor (it trails a moving pointer by a round trip).</summary>
    public PlanTargetSnapshot CurrentPlanTarget => picker.Current;

    /// <summary>Count of stale samples/replies discarded (for tests and diagnostics).</summary>
    public int StaleFrameDiscards => picker.StaleDiscards;

    /// <summary>Whether edge pan is on (the bar's button switches it and the settings file keeps it).</summary>
    public bool EdgePanEnabled { get; private set; }

    /// <summary>Optional test/runtime viewport override (e.g. shifted or letterboxed viewport).</summary>
    internal Func<float, float, PlanViewport>? ViewportOverride
    {
        get => viewportOverride;
        set => viewportOverride = value;
    }

    /// <summary>The picture on screen is the overhead one (or about to be, or just was: <see cref="Canvas"/> takes the camera
    /// that is really drawn either way).</summary>
    internal bool ShowsPicture => planOn && !suspended && !disposed;

    /// <summary>Which way the player looks at the world while <paramref name="session"/>'s Plan View shows its picture, null
    /// otherwise: Kiln's <c>Render.Camera</c> stays the character's own view. Any thread.</summary>
    internal static Vector3? Looking(IShaperSession session)
    {
        if (For(session) is not { ShowsPicture: true } plan || plan.cameraBackend.GetVisual() is not { Ok: true, Snapshot: { } view }) return null;
        return Vector3.Transform(Vector3.UnitZ, Quaternion.Normalize(view.Pose.Rotation));
    }

    /// <summary>While <paramref name="session"/>'s Plan View shows its picture the plain wheel zooms, unless the player gave zooming to
    /// other keys.</summary>
    internal static bool WheelZooms(IShaperSession session) => For(session) is { ShowsPicture: true } plan && plan.bindings.Current.UsesWheelZoom;

    /// <summary>True while <paramref name="session"/>'s Plan View shows its picture: its pointer aims then, not the character's
    /// crosshair. <paramref name="at"/> is the point under it (a click's own point while that click is acted on), the way the
    /// surface there faces and whether it is a point in the air; null when there is none. Any thread.</summary>
    internal static bool TryPointed(IShaperSession session, out (WorldPosition Point, Vector3 Normal, bool InAir)? at)
    {
        at = null;
        if (For(session) is not { ShowsPicture: true } plan) return false;
        var target = plan.clicked ?? plan.picker.Current;
        if (!plan.pausedForPanel && target is { HasWorldTarget: true, HitPoint: { } point }) at = (point, target.Normal, target.Kind == PlanTargetKind.Air);
        return true;
    }

    internal PlanTopBarLayout LastTopBar => lastTopBar;
    internal PlanButtonGuard ButtonGuard => buttonGuard;
    internal PlanViewBindings Bindings => bindings;
    internal bool IsPrimaryWorldHeld => planOn && !suspended && !pausedForPanel && buttonGuard.IsWorldHeld(PlanButtonGuard.Left);

    // ---- IShaperTargetSource ----

    /// <inheritdoc/>
    public bool Active => planOn;

    /// <inheritdoc/>
    public bool DrawsOwnMarker => planOn;

    /// <inheritdoc/>
    public ShaperTarget? Read(in ShaperTargetFrame frame)
    {
        grid = frame.Grid;
        airDistance = frame.AirDistance;
        snapToFace = frame.SnapToFace;
        lastSurfaceWidth = frame.ViewportWidth;
        lastSurfaceHeight = frame.ViewportHeight;
        if (float.IsFinite(frame.UiScale) && frame.UiScale > 0) lastUiScale = frame.UiScale;

        if (!planOn) return null;
        if (suspended || pausedForPanel || !frame.PlayHudShown || frame.MenuOpen)
        {
            lastRead = null;
            return NothingAimed;
        }

        var viewport = ResolveViewport(frame.ViewportWidth, frame.ViewportHeight);
        lastViewport = viewport;
        picker.SampleFrame(lastPointer, viewport, airDistance, snapToFace, overUi: lastPointer is { } p && AnyContains(BlockedRects(), p));
        var read = clicked ?? picker.Current;
        lastRead = read;
        return read.ToShaperTarget();
    }

    private static readonly ShaperTarget NothingAimed = ShaperTarget.Unavailable(drawsOwnMarker: true);

    // ---- IShaperClientFeature ----

    /// <inheritdoc/>
    public bool TryWheel(int steps, bool vertical)
    {
        if (!planOn || suspended || pausedForPanel || vertical || steps == 0) return false;
        // A notch this feature just gave to the armed tool, or one with Shift or Alt, is the tool's: the client asks its
        // features first and doesn't say which keys are down.
        int zoom = wheelIsTheTools ? 0 : bindings.Current.MatchWheelZoom(steps, horizontal: false, heldMods);
        if (zoom != 0) Zoom(zoom);
        return zoom != 0;
    }

    private void Zoom(int steps)
    {
        if (rig.Zoom(steps)) leaseController.Sync(rig);
    }

    /// <inheritdoc/>
    public bool TryCommand(string op, ShaperArgs args)
    {
        if (disposed || op != PlanPickKeys.CommandOp) return false;
        string action = (args.Positional(0) ?? args.Get("action") ?? "toggle").Trim().ToLowerInvariant();
        switch (action)
        {
            case "on": Enter(); return true;
            case "off": Exit(); return true;
            case "toggle": Toggle(); return true;
            case "center":
            case "reset":
                if (!planOn) Enter();
                else Recenter();
                return true;
            default:
                return false;
        }
    }

    // ---- enter / exit / suspend / recenter ----

    /// <summary>Toggles Plan View on or off. Client main thread.</summary>
    public bool Toggle() => planOn ? Exit() : Enter();

    /// <summary>Enters opt-in Plan View if Shaper mode, connection, permissions and local visual camera capabilities are ready.</summary>
    public bool Enter()
    {
        if (disposed) return false;
        if (planOn) return true;

        if (!modeActive())
        {
            warn(PlanViewText.ToastNeedsShaperMode());
            return false;
        }
        if (!session.Connected || !session.Grant.CanUse)
        {
            warn(session.Connected ? session.Grant.Text : ShaperLocale.Get("toasts.not_on_server"));
            return false;
        }

        var env = environment.Read();
        if (env.ShouldTeardown) return false;

        if (!leaseController.IsSupported(out _))
        {
            warn(PlanViewText.ToastCameraUnavailable());
            return false;
        }

        var cfg = readSettings().Normalized();
        EdgePanEnabled = cfg.EdgePanEnabled;
        rig.ApplySettings(cfg);
        rig.FocusOnSelectionOrPlayer(session.Selection, grid, env.PlayerPosition, env.PlayCamera, adoptHeading: true);

        // Block any currently-held mouse buttons so entering Plan View never triggers an accidental world click.
        buttonGuard.BlockAllUntilRelease();
        heldNav.Clear();
        // Asked for from the chat or a menu (/sh plan on): it starts when that closes.
        suspended = env.ShouldSuspend;
        pausedForPanel = env.ShaperPanelOpen;
        lastWorldSession = env.ClientWorldSession;
        lastTickMs = clock();

        aimDrawer.Moments.Forget(); // corners set before are no news
        planOn = true;
        if (!suspended && !leaseController.Acquire(rig))
        {
            planOn = false;
            warn(PlanViewText.ToastCameraUnavailable());
            return false;
        }

        SyncInputWindow();
        UpdateHints();
        string exitKey = bindings.Current.Label(PlanViewAction.Toggle);
        toast(PlanViewText.ToastEntered(string.IsNullOrWhiteSpace(exitKey) ? "F6" : exitKey));
        return true;
    }

    /// <summary>Exits Plan View cleanly, releasing the camera lease and input capture and returning to normal crosshair mode.</summary>
    public bool Exit(bool quiet = false, bool releaseCamera = true)
    {
        if (!planOn) return false;
        planOn = false;
        suspended = false;
        pausedForPanel = false;
        DropHands();
        ResolveSink().SampleKeyUp();
        picker.Invalidate(PlanBlockReason.NoCameraFrame);
        CloseInputWindow();
        hints.Hide(HintOwner);

        if (releaseCamera) leaseController.Release();
        else leaseController.ForgetWithoutCallingCamera();

        if (!quiet) toast(PlanViewText.ToastExited());
        return true;
    }

    /// <summary>Returns the overhead camera focus to the current selection (or player when nothing is selected).</summary>
    public void Recenter()
    {
        if (!planOn) return;
        var env = environment.Read();
        rig.FocusOnSelectionOrPlayer(session.Selection, grid, env.PlayerPosition, env.PlayCamera, adoptHeading: false);
        picker.Invalidate(PlanBlockReason.None); // a jump: what lay under the pointer may be far away now
        if (!suspended) leaseController.Sync(rig);
        toast(PlanViewText.ToastCentered());
    }

    /// <summary>Switches edge panning on or off; the settings file keeps the choice.</summary>
    public void ToggleEdgePan()
    {
        EdgePanEnabled = !EdgePanEnabled;
        saveEdgePan(EdgePanEnabled);
    }

    // ---- client tick (main thread) ----

    private void OnClientTick(in TickInfo _)
    {
        if (tickGuard is not null) tickGuard.Run("plan-view", Tick);
        else Tick();
    }

    /// <summary>Per-tick driver (public/internal so tests drive it deterministically without a live client loop).</summary>
    internal void Tick()
    {
        if (disposed) return;
        bindings.Refresh();

        long now = clock();
        double dt = lastTickMs == 0 ? 1.0 / 60.0 : Math.Clamp((now - lastTickMs) / 1000.0, 0.0, 0.25);
        lastTickMs = now;

        if (!planOn)
        {
            CloseInputWindow();
            return;
        }

        var env = environment.Read();
        extraBlocked = env.ExtraBlockedRects;

        // Hard teardown conditions: mode exited, disconnected, world changed, player died, or permissions revoked.
        if (!modeActive() || !session.Connected || !session.Grant.CanUse || env.ShouldTeardown ||
            (lastWorldSession != 0 && env.ClientWorldSession != lastWorldSession))
        {
            Exit(quiet: true, releaseCamera: env.ClientWorldSession == lastWorldSession && !env.ShouldTeardown);
            return;
        }

        // Suspend on game menus, chat, popups, Kiln menu/screens or text input.
        if (env.ShouldSuspend)
        {
            SuspendNow();
            return;
        }

        if (suspended)
        {
            // Resume from suspend: re-acquire our own camera lease (if another owner took it, Acquire -> Busy exits cleanly).
            suspended = false;
            buttonGuard.BlockAllUntilRelease();
            heldNav.Clear();
            if (!leaseController.Acquire(rig))
            {
                Exit(quiet: true, releaseCamera: false);
                return;
            }
        }

        // Pause world interaction while Shaper's own panel card / tool ring is open (keep camera steady).
        bool wasPaused = pausedForPanel;
        pausedForPanel = env.ShaperPanelOpen;
        if (pausedForPanel)
        {
            if (!wasPaused)
            {
                DropHands();
                picker.Invalidate(PlanBlockReason.OverUi);
                hints.Hide(HintOwner);
            }
            CloseInputWindow();
            leaseController.Sync(rig);
            return;
        }
        if (wasPaused)
        {
            // Returning from Shaper panel: block held buttons until released so panel-close clicks never leak into edits!
            buttonGuard.BlockAllUntilRelease();
            heldNav.Clear();
        }

        var cfg = readSettings().Normalized();
        cfg.EdgePanEnabled = EdgePanEnabled;
        rig.ApplySettings(cfg);

        // Apply keyboard pan/turn and optional edge pan.
        var (keyFwd, keyRight, keyTurn) = heldNav.Axes();
        if (Math.Abs(keyFwd) > 1e-6 || Math.Abs(keyRight) > 1e-6)
            rig.Pan(keyFwd, keyRight, dt, edgePan: false);
        else if (EdgePanEnabled && !edgeWaits)
        {
            var (edgeFwd, edgeRight) = PlanEdgePan.Sample(
                enabled: true,
                pointer: lastPointer,
                viewport: lastViewport,
                uiScale: lastUiScale,
                marginPixelsAtScaleOne: cfg.EdgePanMarginPixels,
                blockedRects: BlockedRects());
            if (Math.Abs(edgeFwd) > 1e-6 || Math.Abs(edgeRight) > 1e-6)
                rig.Pan(edgeFwd, edgeRight, dt, edgePan: true);
        }

        if (Math.Abs(keyTurn) > 1e-6)
            rig.Turn(keyTurn, dt);

        leaseController.Sync(rig);
        SyncInputWindow();
        picker.DispatchPending(IsPrimaryWorldHeld);
        ActOnPresses(now);
        TickHeldBrushRepeat(now);
        UpdateHints();
        ShowTool();
    }

    private void ShowTool()
    {
        var hand = ResolveSink();
        var armed = hand.ArmedTool;
        var look = armed is null ? new AimToolState(AimToolKind.Corners) : AimRules.LookOf(armed);
        if (look.Kind is AimToolKind.Corners or AimToolKind.Outline && session.Area is var area)
            look = look with { Area = area.Chosen, Points = area.Points };
        if (look.Down is not null) look = look with { OnPreview = hand.OnPreview };
        var sweep = (armed as CurveTool)?.Pending;
        var side = hand.WheelSide;
        if (tool is var last && (last.State != look || !ReferenceEquals(last.Sweep, sweep) || last.WheelSide != side)) tool = new ToolShown(look, sweep, side);
    }

    private void SuspendNow()
    {
        if (!planOn || suspended) return;
        suspended = true;
        DropHands();
        ResolveSink().SampleKeyUp();
        picker.Invalidate(PlanBlockReason.NoCameraFrame);
        CloseInputWindow();
        hints.Hide(HintOwner);
        // Release the camera while a menu or the chat is open, so that menus aren't trapped behind an override and another
        // owner can cleanly claim it while we are away.
        leaseController.Release();
    }

    // Everything held or waiting ends here: keys, buttons, a running stroke and clicks still waiting for their pick.
    private void DropHands()
    {
        heldNav.Clear();
        buttonGuard.BlockAllUntilRelease();
        presses.Clear();
        clicked = null;
        picker.DropPins();
        ResolveSink().PrimaryRelease();
    }

    private void OnCameraLost(PlanCameraLossKind kind, string? reason)
    {
        if (disposed || !planOn) return;
        // NEVER call Camera.End or Camera.SetLocal when superseded or world stopped — newer owner keeps full control!
        Exit(quiet: true, releaseCamera: false);
        switch (kind)
        {
            case PlanCameraLossKind.Superseded:
                toast(PlanViewText.ToastCameraSuperseded());
                break;
            case PlanCameraLossKind.Busy:
                warn(PlanViewText.ToastCameraBusy());
                break;
            case PlanCameraLossKind.WorldStopped:
                break;
            default:
                warn(PlanViewText.ToastCameraLost());
                break;
        }
    }

    // ---- render & pointer input ----

    private void OnRenderFrame(RenderFrameEvent frame)
    {
        if (ShowsPicture)
            Render(new RenderDrawPlanSink(frame.PlayHud), WorldCanvas.Of(frame), frame.Width, frame.Height, frame.Scale, frame.PlayHudShown);
    }

    /// <summary>World drawing over the picture that is on screen now.</summary>
    internal WorldCanvas Canvas(IPlanDrawSink sink, float surfaceWidth, float surfaceHeight, float uiScale)
    {
        var visual = cameraBackend.GetVisual();
        return new WorldCanvas(sink, ViewLens.Of(visual.Ok ? visual.Snapshot : null, ResolveViewport(surfaceWidth, surfaceHeight)), uiScale);
    }

    /// <summary>Testable render entrypoint drawing selection wireframes, distinct cursor target markers and top HUD bar.</summary>
    internal void RenderFrame(IPlanDrawSink sink, float surfaceWidth, float surfaceHeight, float uiScale, bool playHudShown)
    {
        if (ShowsPicture) Render(sink, Canvas(sink, surfaceWidth, surfaceHeight, uiScale), surfaceWidth, surfaceHeight, uiScale, playHudShown);
    }

    private void Render(IPlanDrawSink sink, WorldCanvas world, float surfaceWidth, float surfaceHeight, float uiScale, bool playHudShown)
    {
        if (!playHudShown) return;
        lastSurfaceWidth = surfaceWidth;
        lastSurfaceHeight = surfaceHeight;
        lastUiScale = float.IsFinite(uiScale) && uiScale > 0 ? uiScale : 1f;

        var viewport = ResolveViewport(surfaceWidth, surfaceHeight);
        lastViewport = viewport;

        float u = ShaperHints.Scale(surfaceWidth, surfaceHeight);
        bool showHud = readSettings().ShowHud;
        if (!showHud) lastTopBar = default;
        else LayBar(sink, surfaceWidth, u);

        var target = picker.Current;
        if (world.Ready)
        {
            DrawArea(world, sink, session.Selection, u);
            if (!pausedForPanel) DrawAim(world, sink, target, u);
        }
        if (!pausedForPanel)
            PlanViewRenderer.DrawPointer(sink, viewport, target, lastPointer, airDistance, pill, u, ShaperTextScale.Current,
                onlyWhyNot: tool.State is { Kind: AimToolKind.Brush } or { OnPreview: true });

        if (showHud) PlanViewRenderer.DrawTopBar(sink, lastTopBar, lastPointer, EdgePanEnabled);
    }

    // The marked area with its size, the pulse where a corner was just set and the side the wheel moves, as in the normal view.
    private void DrawArea(WorldCanvas world, IPlanDrawSink sink, ShaperSelectionState selection, float u)
    {
        long now = clock();
        var moments = aimDrawer.Moments;
        moments.Observe(selection, now);
        var path = CurvePath(selection);
        if (session.ShowBlockGrid && selection.Selection is { Shape: not SelectionShape.Curve } marked && world.Eye(out var eye))
            BlockGrid.Draw(world, grid, marked.Bounds, eye, walls: false, snapToFace, ref areaGrid);
        PlanViewRenderer.DrawSelection(world, sink, grid, selection, path, u, aimDrawer.CornerPop(moments.Pos1At, now), aimDrawer.CornerPop(moments.Pos2At, now));
        if (pausedForPanel) return;
        if (path is not null) world.Label(path.Top, path.Label);
        else if (selection.Selection is { } area)
        {
            var (min, max) = grid.Corners(area.Bounds);
            var top = new WorldPosition((min.X + max.X) / 2, max.Y, (min.Z + max.Z) / 2);
            if (tool.WheelSide is { } side && aimDrawer.WheelSide(world, min, max, side) is var tip && side == ShaperFace.Up) top = tip;
            world.Label(top, aimDrawer.AreaLabel(area.Bounds));
        }
        aimDrawer.DrawMoments(world, grid, selection, now);
    }

    // The tool's own ghost (the brush's ring, an aimed shape, the next corner's area), as the normal view draws it, and the
    // aimed cell.
    private void DrawAim(WorldCanvas world, IPlanDrawSink sink, PlanTargetSnapshot target, float u)
    {
        var shown = tool;
        var selection = session.Selection;
        var aimed = target.IsBlocked ? null : target.ToShaperTarget();
        var marker = AimRules.Marker(shown.State.Kind, aimed, AimRules.OneCorner(selection, aimed?.Cell, grid.CellSize), sampling: false, ownMarker: false);
        bool ghost = marker is AimMarker.BrushFootprint or AimMarker.AimedGhost or AimMarker.CornerGhost or AimMarker.OutlineGhost;
        world.Eye(out var eye);
        aimDrawer.DrawWorld(world, new AimFrame(clock(), grid, aimed, shown.State, selection, Sampling: false, OwnMarker: !ghost,
            Stroke: IsPrimaryWorldHeld, DabAt: 0, RefusedAt: 0, Reason: null, ReasonAt: 0, Hologram: null,
            ShowBlockGrid: session.ShowBlockGrid, SnapToFace: snapToFace, Eye: eye));
        if (marker != AimMarker.BrushFootprint && !shown.State.OnPreview) PlanViewRenderer.DrawTargetCell(world, sink, grid, target, u);
        if (shown.Sweep is { Count: > 1 } sweep) PlanViewRenderer.DrawSweep(world, grid, sweep, u);
    }

    private CurveDisplay? CurvePath(ShaperSelectionState selection)
    {
        if (selection.Selection is not { Shape: SelectionShape.Curve } wire) return null;
        if (curveShown is not { } made || !ReferenceEquals(made.Wire, wire) || made.Grid != grid)
            curveShown = made = (wire, grid, CurveDisplay.Of(wire, selection.Cells, grid));
        return made.Path;
    }

    private Words WordsNow(float width, float unit, float textScale) =>
        new(bindings.Current, (int)Math.Round(rig.Distance), EdgePanEnabled, width, unit, textScale, clock() / 1000);

    private void LayBar(IPlanDrawSink sink, float width, float u)
    {
        var now = WordsNow(width, u, ShaperTextScale.Current);
        if (now == barFor && lastTopBar.Bar.IsValid) return;
        barFor = now;
        lastTopBar = PlanViewRenderer.LayTopBar(width, u, now.Keys.Label(PlanViewAction.Toggle), now.Keys.Label(PlanViewAction.Focus),
            now.EdgePan, now.Height, sink.MeasureTextWidth, now.TextScale);
    }

    /// <summary>Processes a pointer & mouse button sample (called from Plan View's transparent interactive overlay
    /// window in live gameplay, or directly by tests).</summary>
    internal void ProcessPointer(Vector2? pointer, bool leftDown, bool rightDown, bool middleDown, KeyMods mods,
        float surfaceWidth, float surfaceHeight, float uiScale)
    {
        // When the window loses the focus Kiln has no pointer for one frame, and after it the one from before, wherever the
        // hand is now (on another screen: the way there leads over the edge).
        if (pointer is null) edgeWaits = true;
        else if (lastPointer is { } before && before != pointer) edgeWaits = false;
        lastPointer = pointer;
        heldMods = mods;
        lastSurfaceWidth = surfaceWidth;
        lastSurfaceHeight = surfaceHeight;
        lastUiScale = float.IsFinite(uiScale) && uiScale > 0 ? uiScale : 1f;

        if (!planOn || suspended || pausedForPanel)
        {
            buttonGuard.BlockAllUntilRelease();
            return;
        }

        var viewport = ResolveViewport(surfaceWidth, surfaceHeight);
        lastViewport = viewport;

        if (pointer is { } pt && lastTopBar.Bar.IsValid && lastTopBar.Bar.Contains(pt) &&
            leftDown && !buttonGuard.IsBlocked(PlanButtonGuard.Left) && !buttonGuard.IsWorldHeld(PlanButtonGuard.Left))
        {
            buttonGuard.BlockUntilRelease(PlanButtonGuard.Left);
            if (lastTopBar.ExitButton.Contains(pt))
            {
                postToClient(() => Exit());
                return;
            }
            if (lastTopBar.CenterButton.Contains(pt))
            {
                postToClient(Recenter);
                return;
            }
            if (lastTopBar.EdgePanButton.Contains(pt))
            {
                postToClient(ToggleEdgePan);
                return;
            }
            return;
        }

        bool overBlocked = pointer is not { } p || !viewport.Rect.Contains(p) || AnyContains(BlockedRects(), p);

        var leftEv = buttonGuard.Observe(PlanButtonGuard.Left, leftDown, overBlocked);
        var rightEv = buttonGuard.Observe(PlanButtonGuard.Right, rightDown, overBlocked);
        var midEv = buttonGuard.Observe(PlanButtonGuard.Middle, middleDown, overBlocked);

        if (leftEv == PlanButtonEvent.WorldPress)
            Press(PlanHand.Primary, mods, pointer);
        else if (leftEv == PlanButtonEvent.WorldRelease)
            postToClient(() => Release(PlanHand.Primary));

        if (rightEv == PlanButtonEvent.WorldPress)
            Press(PlanHand.Secondary, mods, pointer);

        // Handle default MouseMiddle sample when bound to MouseMiddle (if rebound to a keyboard key, OnKey handles it).
        var sampleKey = ShaperShortcuts.Display["sample"];
        if (sampleKey.VirtualKey == ShaperInput.Middle)
        {
            if (midEv == PlanButtonEvent.WorldPress)
                Press(PlanHand.Sample, mods, pointer);
            else if (midEv == PlanButtonEvent.WorldRelease)
                postToClient(() => Release(PlanHand.Sample));
        }
    }

    // A press lands where it was made: it takes the pick of its own pixel along (any thread) and waits for the answer, while
    // the pointer may already be somewhere else.
    private void Press(PlanHand hand, KeyMods mods, Vector2? pointer)
    {
        var sample = pointer is { } at && !AnyContains(BlockedRects(), at)
            ? picker.Pin(at, ResolveViewport(lastSurfaceWidth, lastSurfaceHeight), airDistance, snapToFace)
            : null;
        long pressedAt = clock();
        postToClient(() =>
        {
            if (!planOn || suspended || pausedForPanel) return;
            if (sample is null) Act(hand, mods, null, pressedAt);
            // The pointer rested here and the client already aims at it: no wait.
            else if (presses.Count == 0 && sample.Answer is { } known && Same(lastRead, known) && ClientAimsAt(known)) ActAt(hand, mods, known, pressedAt);
            else presses.Enqueue(new PlanPress(hand, mods, sample, clock(), pressedAt));
        });
    }

    private void Release(PlanHand hand)
    {
        PlanPress? waiting = null;
        foreach (var press in presses)
            if (press.Hand == hand && !press.Released) waiting = press;
        if (waiting is not null) waiting.Released = true;
        else LetGo(hand);
    }

    private void LetGo(PlanHand hand)
    {
        if (hand == PlanHand.Primary) ResolveSink().PrimaryRelease();
        else if (hand == PlanHand.Sample) ResolveSink().SampleKeyUp();
    }

    // Client tick: a waiting click whose answer came is shown by the next Read, and acted on once the client aims at it.
    private void ActOnPresses(long now)
    {
        while (presses.TryPeek(out var press))
        {
            if (now - press.At > PressLimitMs)
                press.Sample.Answer ??= PlanTargetSnapshot.Unavailable(PlanBlockReason.TerrainUnavailable, PlanViewText.ReasonUnavailable());
            if (press.Sample.Answer is not { } answer) return;
            if (!ReferenceEquals(clicked, answer))
            {
                clicked = answer;
                return;
            }
            if (!ReferenceEquals(lastRead, answer)) return;
            if (!press.Shown && !ClientAimsAt(answer))
            {
                press.Shown = true;
                return;
            }
            presses.Dequeue();
            ActAt(press.Hand, press.Mods, answer, press.PressedAt, press.Released);
        }
    }

    // Whoever asks where the pointer is while the click is acted on hears the click's own place.
    private void ActAt(PlanHand hand, KeyMods mods, PlanTargetSnapshot at, long pressedAt, bool released = false)
    {
        clicked = at;
        try
        {
            Act(hand, mods, at, pressedAt);
            if (released) LetGo(hand);
        }
        finally { clicked = null; }
    }

    private bool ClientAimsAt(PlanTargetSnapshot answer) =>
        session.Target is { } aim && aim.IsAvailable == answer.HasWorldTarget &&
        (aim.IsAvailable ? aim.Cell == answer.Cell : aim.UnavailableReason == answer.Reason);

    private static bool Same(PlanTargetSnapshot? a, PlanTargetSnapshot b) =>
        ReferenceEquals(a, b) || a is not null && a.Kind == b.Kind && a.Block == b.Block && a.Cell == b.Cell;

    private void Act(PlanHand hand, KeyMods mods, PlanTargetSnapshot? at, long pressedAt)
    {
        ShaperToolClick? click = at is { HasWorldTarget: true } && at.ToShaperTarget().ToToolClick(mods) is { } c ? c with { AgoMs = clock() - pressedAt } : null;
        switch (hand)
        {
            case PlanHand.Primary: ActPrimary(click, mods); break;
            case PlanHand.Secondary: ResolveSink().SecondaryPress(click, mods); break;
            case PlanHand.Sample: ResolveSink().SampleKeyDown(repeat: false); break;
        }
    }

    private void ActPrimary(ShaperToolClick? click, KeyMods mods)
    {
        var sink = ResolveSink();
        sink.PrimaryPress(click, mods, isBrushOverheadSafe: true);
        if (sink.ArmedTool is { RepeatPerSecond: > 0 } tool)
        {
            double rate = tool.RepeatPerSecond;
            if (session.Grant.StrokesPerSecond > 0) rate = Math.Min(rate, session.Grant.StrokesPerSecond);
            if (rate > 0 && double.IsFinite(rate))
            {
                repeatIntervalMs = 1000.0 / Math.Min(rate, 60);
                nextRepeatMs = clock() + (long)Math.Ceiling(repeatIntervalMs);
            }
        }
    }

    private void TickHeldBrushRepeat(long now)
    {
        if (!buttonGuard.IsWorldHeld(PlanButtonGuard.Left)) return;
        var sink = ResolveSink();
        if (sink.DrivesOwnHeldRepeat) return;
        if (sink.ArmedTool is not { RepeatPerSecond: > 0 } || repeatIntervalMs <= 0) return;
        if (now < nextRepeatMs) return;
        nextRepeatMs = Math.Max(nextRepeatMs + (long)Math.Ceiling(repeatIntervalMs), now + 1);
        if (picker.Current is { HasWorldTarget: true } at && at.ToShaperTarget().ToToolClick() is { } click)
            sink.PrimaryRepeat(click with { Repeat = true });
    }

    // ---- keyboard & wheel input ----

    /// <summary>The keys that work for as long as they are held (pan, turn, height, a sample key). Plan View owns such a press
    /// until it ends: only an owner hears that it ended because the window lost the focus (alt-tab), where the release goes to
    /// another window. Every other press is for <see cref="OnKeyInput"/>.</summary>
    internal bool OnHeldKey(KeyPress k)
    {
        if (k.Owned)
        {
            OnKeyInput(k);
            return false;
        }
        if (!k.Down || k.Repeat || k.TextInput || !planOn || suspended || pausedForPanel) return false;
        var shaper = ShaperShortcuts.Display;
        bool held = !k.Chord.IsNone && (k.Chord == shaper["height"] || k.Chord == shaper["sample"] || bindings.Current.MatchHold(k.Chord) is not null);
        return held && OnKeyInput(k);
    }

    /// <summary>Handles keyboard, side-mouse and wheel input from <see cref="KeyInput.Listen"/> (or tests).
    /// Returns true when the input was consumed by Plan View.</summary>
    internal bool OnKeyInput(KeyPress k)
    {
        if (disposed) return false;

        if (k.Ended == KeyOwnEnd.Focus)
        {
            // Alt-tab with a key down: its release goes to another window. Kiln tells nobody when the focus comes back, so
            // Plan View only lets go of what is held and goes on.
            heldNav.Clear();
            buttonGuard.BlockAllUntilRelease();
            postToClient(() =>
            {
                Release(PlanHand.Primary);
                Release(PlanHand.Sample);
            });
            return false;
        }

        if (!k.Down)
        {
            bool releasedNav = heldNav.OnKeyUp(k.Code);
            var shaperKeys = ShaperShortcuts.Display;
            if (k.Code == shaperKeys["height"].VirtualKey) heldNav.SetHeightHeld(false);
            if (planOn && !suspended && !pausedForPanel && k.Code == shaperKeys["sample"].VirtualKey && shaperKeys["sample"].VirtualKey != ShaperInput.Middle)
                postToClient(() => Release(PlanHand.Sample));
            return releasedNav && planOn && !suspended && !pausedForPanel;
        }

        if (k.TextInput) return false;

        // Wheel notches arrive here as VirtualKey 0x100..0x103 (never have key-up).
        if (k.VirtualKey is >= 0x100 and <= 0x103)
        {
            if (!planOn || suspended || pausedForPanel) return false;
            bool horiz = k.VirtualKey is 0x102 or 0x103;
            int delta = k.VirtualKey is 0x100 or 0x103 ? 1 : -1;
            return HandleWheelInput(delta, horiz, k.Mods);
        }

        var planKeys = bindings.Current;
        var matchedPlan = planKeys.Match(k.Chord);

        // Toggle key enters Plan View when Shaper mode is on and unobstructed, or exits Plan View when active.
        if (matchedPlan == PlanViewAction.Toggle)
        {
            if (k.Repeat) return planOn;
            if (planOn)
            {
                postToClient(() => Exit());
                return true;
            }
            if (!k.Captured && modeActive())
            {
                var env = environment.Read();
                if (!env.ShouldSuspend && !env.ShouldTeardown && !env.ShaperPanelOpen)
                {
                    postToClient(() => Enter());
                    return true;
                }
            }
            return false;
        }

        if (!planOn || suspended || pausedForPanel) return false;

        var shaper = ShaperShortcuts.Display;

        // Height key (default Q, respects #20 rebind) tracked for Q+wheel vertical lift.
        if (!shaper["height"].IsNone && k.Chord == shaper["height"])
        {
            heldNav.SetHeightHeld(true);
            return true;
        }

        // Camera navigation holds (Pan & Turn).
        if (planKeys.MatchHold(k.Chord) is { } holdAction)
        {
            heldNav.OnKeyDown(k.Code, holdAction);
            return true;
        }

        if (k.Repeat) return false;

        // Return to selection (Home by default).
        if (matchedPlan == PlanViewAction.Focus)
        {
            postToClient(Recenter);
            return true;
        }

        // Keyboard-rebound zoom keys (if user rebound ZoomIn / ZoomOut off wheel).
        if (matchedPlan is PlanViewAction.ZoomIn or PlanViewAction.ZoomOut)
        {
            int dir = matchedPlan == PlanViewAction.ZoomIn ? 1 : -1;
            postToClient(() => Zoom(dir));
            return true;
        }

        // Respect #20 Shaper bindings inside Plan View.
        return HandleShaperShortcutInPlanView(k, shaper);
    }

    private bool HandleWheelInput(int delta, bool horizontal, KeyMods mods)
    {
        var planKeys = bindings.Current;
        bool heightHeld = heldNav.HeightKeyHeld;
        var shaper = ShaperShortcuts.Display;

        // Strip modifier belonging to a rebound height key before matching tool wheel.
        var cleanMods = heightHeld ? mods & ~shaper["height"].Mods : mods;

        // Q+wheel or Shift/Alt/Ctrl+wheel go to Shaper's tools/selection (unless explicitly bound to Plan View zoom).
        int zoomSteps = heightHeld ? 0 : planKeys.MatchWheelZoom(delta, horizontal, mods);
        if (zoomSteps != 0)
        {
            postToClient(() => Zoom(zoomSteps));
            return true;
        }

        if (!horizontal)
        {
            postToClient(() =>
            {
                wheelIsTheTools = true;
                try { ResolveSink().HandleToolWheel(delta, cleanMods, heightHeld); }
                finally { wheelIsTheTools = false; }
            });
            return true;
        }
        return false;
    }

    private bool HandleShaperShortcutInPlanView(KeyPress k, ShortcutMap shaper)
    {
        var sink = ResolveSink();

        // Shaper mode key (default T): leaves Shaper mode and releases Plan View completely.
        if (KeyChord.TryParse(sink.ModeKeyLabel, out var modeChord) && !modeChord.IsNone && k.Chord == modeChord)
        {
            postToClient(() =>
            {
                Exit(quiet: true);
                sink.ExitShaperMode();
            });
            return true;
        }

        // Terrain sample shortcut (respects #20 rebind when moved to a keyboard/side-mouse key).
        if (!shaper["sample"].IsNone && k.Chord == shaper["sample"])
        {
            Press(PlanHand.Sample, KeyMods.None, lastPointer);
            return true;
        }

        // Keyboard-rebound primary / secondary / shift-click shortcuts (#20).
        if (!shaper["primary"].IsNone && k.Chord == shaper["primary"])
        {
            Press(PlanHand.Primary, KeyMods.None, lastPointer);
            return true;
        }
        if (!shaper["secondary"].IsNone && k.Chord == shaper["secondary"])
        {
            Press(PlanHand.Secondary, KeyMods.None, lastPointer);
            return true;
        }
        if (!shaper["shift_primary"].IsNone && k.Chord == shaper["shift_primary"])
        {
            Press(PlanHand.Primary, KeyMods.Shift, lastPointer);
            return true;
        }
        if (!shaper["shift_secondary"].IsNone && k.Chord == shaper["shift_secondary"])
        {
            Press(PlanHand.Secondary, KeyMods.Shift, lastPointer);
            return true;
        }

        // Escape ("back"): peel pending sample/tool/preview/panel first; with nothing else open, exit Plan View
        // cleanly (preserving the builder's selection).
        if (!shaper["back"].IsNone && k.Chord == shaper["back"])
        {
            postToClient(() =>
            {
                if (sink.HasPendingEscapeLayer && sink.HandleShortcut("back", k.Mods))
                    return;
                Exit();
            });
            return true;
        }

        // Remaining #20 tool/panel/clipboard shortcuts (panel owns card1..card8 while open).
        string[] routed = ["tools", "settings", "confirm", "clear", "rotate", "mirror", "undo", "redo", "copy", "cut", "paste"];
        foreach (string id in routed)
        {
            var bound = shaper[id];
            if (!bound.IsNone && k.Chord == bound)
            {
                string capturedId = id;
                postToClient(() => sink.HandleShortcut(capturedId, k.Mods));
                return true;
            }
        }
        return false;
    }

    // ---- live transparent capture window (frees the cursor & blocks game mouse-look / avatar motion) ----

    private void SyncInputWindow()
    {
        if (!liveMode || !Ui.Available) return;
        bool wantOpen = planOn && !suspended && !pausedForPanel && !disposed;
        if (wantOpen && inputWindow is null)
        {
            inputWindow = Ui.Window("Shaper plan view", DrawInputSurface, new UiWindowOptions
            {
                Interactive = true,
                Backdrop = false,
                TitleBar = false,
                ClassicLook = true,
                BackgroundAlpha = 0,
                StartOpen = false,
                Width = 1920,
                Height = 1080,
            });
        }
        if (inputWindow is not null && inputWindow.Open != wantOpen)
            inputWindow.Open = wantOpen;
    }

    private void CloseInputWindow()
    {
        if (inputWindow is { Open: true })
            inputWindow.Open = false;
    }

    private void DrawInputSurface(UiDraw ui)
    {
        if (disposed || !planOn || suspended || pausedForPanel) return;
        var vp = (ui.Width, ui.Height, ui.Scale);
        if (inputWindowViewport != vp && inputWindow is not null)
        {
            inputWindowViewport = vp;
            float invScale = MathF.Max(0.01f, ui.Scale);
            inputWindow.Resize(ui.Width / invScale, ui.Height / invScale);
            inputWindow.MoveTo(0.5f, 0.5f);
        }
        if (ui.MenuOpen)
        {
            postToClient(SuspendNow);
            return;
        }
        ProcessPointer(
            ui.Pointer,
            ui.ButtonHeld(UiMouseButton.Left),
            ui.ButtonHeld(UiMouseButton.Right),
            ui.ButtonHeld(UiMouseButton.Middle),
            ui.HeldMods,
            ui.Width,
            ui.Height,
            ui.Scale);
    }

    // ---- session handlers & helpers ----

    private void OnSessionResult(ShaperResult r)
    {
        if (!picker.HandleResult(r) && r.CellsChanged > 0) picker.GroundChanged();
    }
    private void OnSessionRefusal(ShaperRefusal r) => picker.HandleRefusal(r);

    private void OnGrantChanged(ShaperGrant grant)
    {
        if (planOn && (!session.Connected || !grant.CanUse))
            postToClient(() => Exit(quiet: true));
    }

    private IPlanActionSink ResolveSink() => PlanViewClientBridge.Resolve(session) ?? fallbackSink;

    private PlanViewport ResolveViewport(float surfaceWidth, float surfaceHeight) =>
        viewportOverride is not null ? viewportOverride(surfaceWidth, surfaceHeight) : PlanViewport.Full(surfaceWidth, surfaceHeight);

    // Shaper's own drawing on top of the picture: no world clicks, picks or edge pan there. Made anew only when it changed.
    private IReadOnlyList<PlanRect> BlockedRects()
    {
        var bar = lastTopBar.Bar;
        var extra = extraBlocked;
        var made = blocked;
        if (made.Bar == bar && ReferenceEquals(made.Extra, extra)) return made.Rects;
        PlanRect[] rects = [bar, .. extra ?? []];
        blocked = made = new Blocked(bar, extra, [.. rects.Where(r => r.IsValid)]);
        return made.Rects;
    }

    private static bool AnyContains(IReadOnlyList<PlanRect> rects, Vector2 point)
    {
        for (int i = 0; i < rects.Count; i++)
            if (rects[i].Contains(point)) return true;
        return false;
    }

    private void UpdateHints()
    {
        if (!planOn || suspended || pausedForPanel)
        {
            hints.Hide(HintOwner);
            return;
        }
        var words = WordsNow(0, 0, 0);
        if (hintRow is null || words != hintsFor)
        {
            hintsFor = words;
            hintRow = MakeHints(words);
        }
        hints.Show(HintOwner, hintRow);
    }

    private static ShaperHintRow MakeHints(in Words words)
    {
        var keys = words.Keys;
        var row = new List<ShaperHint>();
        string pan = keys.PanLabel();
        if (pan.Length > 0) row.Add(ShaperHint.Press(pan, PlanViewText.HintPan()));
        string turn = keys.TurnLabel();
        if (turn.Length > 0) row.Add(ShaperHint.Press(turn, PlanViewText.HintTurn()));
        if (keys.UsesWheelZoom) row.Add(ShaperHint.Wheel(PlanViewText.HintZoom()));
        string focus = keys.Label(PlanViewAction.Focus);
        if (focus.Length > 0) row.Add(ShaperHint.Press(focus, PlanViewText.HintCenter()));
        string exit = keys.Label(PlanViewAction.Toggle);
        if (exit.Length > 0) row.Add(ShaperHint.Press(exit, PlanViewText.HintExit()));
        return new ShaperHintRow(row, $"{PlanViewText.BadgeTitle()} · {PlanViewText.BadgeHeight(words.Height)}", HintPriority);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        WorldCanvas.Forget(this);
        lock (Running) if (Running.TryGetValue(session, out var f) && ReferenceEquals(f, this)) Running.Remove(session);
        planOn = false;
        suspended = false;
        pausedForPanel = false;
        heldNav.Clear();
        buttonGuard.BlockAllUntilRelease();
        hints.Hide(HintOwner);

        session.Result -= OnSessionResult;
        session.Refusal -= OnSessionRefusal;
        session.GrantChanged -= OnGrantChanged;
        if (liveMode) Kiln.Client.Tick -= OnClientTick;
        renderSub?.Dispose();
        keyListener?.Dispose();
        heldKeyListener?.Dispose();
        inputWindow?.Dispose();
        inputWindow = null;
        leaseController.Dispose();
        bindings.Dispose();
    }
}
