using System.Numerics;
using System.Reflection;
using Kiln;
using GameClient = Kiln.Client;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.Client;

/// <summary>How the client half reaches the server half: over the channel on a joined client, in process on a host.</summary>
internal interface IShaperTransport
{
    /// <summary>Whether a server can be reached now.</summary>
    bool CanSend { get; }

    void Hello(ShaperHello hello);

    /// <summary>The player's game language (<see cref="ShaperLanguage"/>). Sent before each hello and when it changes.</summary>
    void Language(string language) { }

    void Request(ShaperRequest request);

    void Cancel(uint id);
}

/// <summary>Kiln Shaper's client half: Shaper mode (the key, K1 tool input, clicks and the wheel), the aim point, the
/// selection's wireframe and size label, the HUD line, and <see cref="IShaperSession"/> for the panel and the lanes'
/// client features. It never writes the world: every action is a request. Client main thread, except
/// <see cref="OnFrame"/> (render thread, reads snapshots only).</summary>
internal sealed class ShaperClient : IShaperSession, Tools.IShaperBrushHost, IDisposable
{
    /// <summary>The mode key's id on Kiln's Keys page.</summary>
    public const string ModeKeyId = "kiln-shaper.mode";

    private const uint VkLeft = ShaperInput.Left, VkRight = ShaperInput.Right, VkMiddle = ShaperInput.Middle,
        VkTab = ShaperInput.Tab, VkEnter = ShaperInput.Enter, VkEscape = ShaperInput.Escape, VkQ = ShaperInput.Q;

    private readonly ModContext context;
    private readonly IShaperTransport transport;
    private readonly ModConfig<ShaperClientSettings> settings;
    private readonly PreviewAssembler previews = new();
    private readonly HashSet<uint> modeRequests = [];
    private List<IShaperClientFeature> features = [];
    private IShaperPanel? panel;
    internal ShaperShortcuts Shortcuts { get; } = new();
    private ModeKeys modeKeys = ShortcutMap.Default.ForMode(false, false);
    private KeyBinding? modeKey;
    private IModeInput? input;
    private Tools.WandController? wand;
    // s3-brush: the Shaper Brush in the hand (no mode needed); it keeps the server's copy of its settings in step itself.
    private Tools.BrushController? brush;
    private Tools.IWandHeldSource? hands;
    // s6-adopt review: what the last hello said about reading the hand, so a change is said again (the server polls the rest).
    private readonly Tools.HandSaid handSaid = new();
    private volatile bool brushActive;
    private volatile int brushInHand; // the card reads it from the draw thread
    private uint nextId;
    private uint helloSession = uint.MaxValue;
    private readonly LanguageSaid languageSaid = new();
    private bool temporarySet;
    private bool pointerYielded;
    private volatile bool modeOn;
    private volatile bool wandActive, playHudShown;
    // s7-curve: curve mode's feature (its swept path and the curve's drawing), and the drawing of the last curve selection.
    private CurveClientFeature? curveFeature;
    // The area shapes' feature: the chosen shape (the corners' ghost) and the outline being drawn.
    private volatile AreaShapeClientFeature? areaFeature;
    private (SelectionWire Wire, ShaperGrid Grid, CurveDisplay? Display)? curveDrawn;
    private readonly CrosshairTargetSource defaultTargetSource = new();
    private volatile AimSnapshot? aim;
    private volatile ShaperTarget? unavailableTarget;
    private volatile Type? faultedTargetSource;
    private readonly TerrainSampleController terrainSample;
    // ui-target: what has the clicks and how it looks at the aim (client tick -> render thread), and the moments the aim
    // animates from (monotonic ms): a dab sent, a click pressed or refused, an aimed tool's preview refused, a brush miss.
    private volatile KilnShaper.Preview.AimToolBox aimTool = new(default);
    private volatile bool aimSampling, aimStroke;
    private long lastDabAt, lastPressAt, lastClickRefusedAt, aimedRefusedAt, reasonAt;
    private volatile string? reasonText;
    private readonly KilnShaper.Preview.GroundRings groundRings;
    private readonly KilnShaper.Preview.AimDrawer aimDrawer;
    private KilnShaper.Preview.BlockGrid.Memory areaGrid;
    private int blockGridPick = -1, lineUpPick = -1; // a switch as just set (0, 1), until the settings file says the same; -1: what the file says
    private KilnShaper.Preview.BrushHologram? hologram;
    /// <summary>Optional target source override (plan view #35 or tests). When active, it owns targeting instead of the crosshair.</summary>
    internal IShaperTargetSource? TargetSource { get; set; }
    /// <summary>Terrain eyedropper state machine and HUD swatch slot.</summary>
    internal TerrainSampleController TerrainSample => terrainSample;
    private volatile ShaperSelectionState selection = Empty;
    private volatile ShaperGrant grant = ShaperGrant.None;
    private ShaperGrid grid = ShaperGrid.Default;
    private double airDistance, airDistanceSetting; // the wheel moves the first; the setting starts it, and again when it is changed
    private readonly ShaperClickRouter clicks;
    private readonly HotkeyStager staged;
    private readonly HashSet<uint> toastResults = [];
    // R and M (turn, mirror the clipboard) waiting for the server (id -> when sent): once the last one is answered, a paste
    // preview on screen is built again from the turned clipboard. Until then Enter must not place the old plan.
    private readonly Dictionary<uint, long> turnRequests = [];
    private bool turnedSinceRebuild;
    private string turnSaid = "";
    private long? rebuildDue;
    private long lastRebuildAt = long.MinValue;
    // An answer that never comes must not hold Enter for ever; a burst of turns is one rebuild, and rebuilds keep this far apart
    // (the server's previews are 3 a second).
    internal const long TurnWaitMs = 10_000, RebuildGapMs = 350;
    private readonly HintOnce groundHint = new(quietMs: 1500);
    // Previews (the brush hologram asks often and misses often) never raise the ground hint.
    private readonly HashSet<uint> previewRequests = [];
    private const int MaxPreviewRequests = 256;
    // What the player holds (HandState.cs): the badge, the panel's strip and the hint row show it.
    private readonly HandReader handReader;
    private volatile HandState? hand;
    /// <summary>What the player holds since the last tick in Shaper mode; null before the first. Any thread.</summary>
    internal HandState? Hand => hand;
    // panel-fix: Shaper mode's badge and hints, and Esc
    private volatile string badgeTool = ShaperLocale.Get("badge.mark_area"), modeKeyText = "T", modeLeaveText = "T";
    private KeyChord? modeKeyNamed; // the mode key those two name
    private ModIcon? modIcon;
    private bool escapeOwned, enterOwned;
    internal bool ConfirmationPending
    {
        get
        {
            try { return staged.HasPreview || panel?.HasPreview == true; }
            catch (Exception e) when (e is not OutOfMemoryException) { Warn("the panel failed", e); return staged.HasPreview; }
        }
    }
    /// <summary>The hint row's board (tests use their own).</summary>
    internal ShaperHintBoard Hints { get; init; } = ShaperHints.Board;
    /// <summary>Where Shaper's short toasts go (tests record them).</summary>
    internal Action<string?> Say { get; init; } = ShaperToasts.Show;
    /// <summary>The hint row's owner name in Shaper mode.</summary>
    public const string ModeHintOwner = "mode";
    // panel-fix review: the input's generation (an older session's end changes nothing), a mode paused by a game menu, and
    // the "mode off" toast waiting until the player can see it
    private int inputGeneration;
    private bool modeSuspended;
    private long resumeAt, modeOffToastAt = -1, playHudSeenAt;
    private const long ResumeRetryMs = 250, ModeOffToastMs = 60_000, PlayHudFreshMs = 250;
    // 1.5.1: when the wand reminder (T without the wand or the brush) last showed; one reminder stays up as long as Kiln shows a toast (4 s).
    private long? modeKeyHintAt;
    internal const long ModeKeyHintGapMs = 4_000;
    /// <summary>Begins Shaper mode's input (Kiln's tool input; null where there is none). Tests fake it.</summary>
    internal Func<ToolInputOptions, IModeInput?> BeginSession { get; init; } = ShaperInput.Begin;
    /// <summary>Whether Kiln can hold the game's evade during Shaper mode (client.game_input); tests replace it.</summary>
    internal Func<bool> EvadeHoldAvailable { get; init; } = () => GameInput.Available;
    /// <summary>Runs work on the client main thread (tests run it at once).</summary>
    internal Action<Action> Post { get; init; } = a => GameClient.Post(a);
    /// <summary>Warnings the player must see ("couldn't take the mouse"); tests record them.</summary>
    internal Action<string> Alert { get; init; } = ShaperToasts.Refuse;
    /// <summary>Milliseconds, for the retries and the waiting toast (tests drive it).</summary>
    internal Func<long> Clock { get; init; } = () => Environment.TickCount64;
    /// <summary>The game's language as the player reads it (Kiln's <c>Game.Language</c>; tests set it).</summary>
    internal Func<string> GameLanguage { get; init; } = () => Game.Language;
    /// <summary>Listens to a game controller's buttons; a press it keeps is Shaper's until its release. Tests set it.</summary>
    internal Func<Func<KeyPress, bool>, IDisposable> ListenPads { get; init; } = press => KeyInput.Listen(press, KeyListenFlags.Own | KeyListenFlags.Pad);
    /// <summary>Whether Kiln's menu or a window has the mouse. A game screen ends Kiln's tool input; these don't, so a button held
    /// from before would go on painting behind them. Tests set it.</summary>
    internal Func<bool> OverlayOpen { get; init; } = () => Ui.MenuOpen || Panel.PanelChrome.OverlayCaptured;
    /// <summary>Whether the play HUD shows now (null: drawn in the last quarter second). Tests set it.</summary>
    internal Func<bool>? HudVisible { get; init; }
    /// <summary>The panel, for the tests (Start finds the real one).</summary>
    internal IShaperPanel? TestPanel { init => panel = value; }
    /// <summary>The Shaper Brush, for the tests (Start makes the real one).</summary>
    internal Tools.BrushController? TestBrush { get => brush; set => brush = value; }
    /// <summary>The wand/brush hand source, for the tests (Start makes the real one).</summary>
    internal Tools.IWandHeldSource? TestHands { get => hands; set => hands = value; }
    /// <summary>The mode keybinding, for the tests (Start registers the real one).</summary>
    internal KeyBinding? TestModeKey { get => modeKey; set => modeKey = value; }
    /// <summary>The client features, for the tests (Start finds the real ones).</summary>
    internal List<IShaperClientFeature> TestFeatures { init => features = value; }
    /// <summary>Runs work on Kiln's tick thread (null: the mod's <c>Scheduler.Post</c>; tests: the harness's tick).</summary>
    internal Action<Action>? TickPost { get; init; }
    /// <summary>Warning lines for kiln.log (null: the mod's log; tests record them).</summary>
    internal Action<string>? WarnLine { get; init; }
    // hotfix-101: each part of the client tick runs on its own, so one that throws never takes the others (or the whole
    // handler: Kiln drops a Client.Tick handler after 5 faults in a row) down with it.
    private readonly TickGuard tickGuard;
    /// <summary>The client tick's guard, for the tests.</summary>
    internal TickGuard TestTickGuard => tickGuard;

    private static readonly ShaperSelectionState Empty = new(0, null, null, null, 0);

    public ShaperClient(ModContext context, IShaperTransport transport, ModConfig<ShaperClientSettings> settings)
    {
        this.context = context;
        this.transport = transport;
        this.settings = settings;
        airDistance = airDistanceSetting = settings.Value.AirDistance;
        groundRings = new(new KilnShaper.Preview.KilnRingBackend(), warn: Warn);
        aimDrawer = new(groundRings);
        textSizeSource = () => this.settings.Value.TextSize;
        ShaperTextScale.Use(textSizeSource); // Shaper's own Text size (Settings card), read each time Shaper draws text
        clicks = new ShaperClickRouter(ArmedTool, Corner, Toast);
        replaceDrawn = new(() => Clock(), Toast);
        handReader = new HandReader(this);
        staged = new HotkeyStager((op, args, flags, sel, seed) => Send(op, args, flags, sel, seed), Cancel);
        tickGuard = new TickGuard(line => (WarnLine ?? (l => this.context.Log.Warn(l)))(line));
        areaGround = new(() => Clock(), () => Send(AreaGroundData.Op), Cancel);
        tickParts = [("hello", TickHello), ("panel", TickPanel), ("turns", SettleTurns), ("wand and brush", TickHands),
            ("pointer", TickPointer), ("held click", TickHeldClick), ("mode", TickMode), ("aim", PublishAim), ("ring", groundRings.Tick),
            ("ground line", TickAreaGround)];
        Action tickWand = () => wand?.Tick(), tickBrush = () => brush?.Tick();
        wandStep = () => tickGuard.Run("wand", tickWand);
        brushStep = () => tickGuard.Run("brush", tickBrush);
        terrainSample = new TerrainSampleController(
            this,
            CurrentTarget,
            () => modeOn && !modeSuspended,
            () => !modeOn && brush?.Active == true,
            ReadSampleContextToken,
            ApplySampledMaterial,
            () => { clicks.Stop(); brush?.StopHold(); },
            msg => Say(msg),
            clock: () => Clock(), refuse: Toast);
    }

    // ---- IShaperSession ----

    private volatile bool connected;

    public bool Connected { get => connected; private set => connected = value; }

    public ShaperGrant Grant => grant;

    public ShaperSelectionState Selection => selection;

    public bool Temporary { get; set; }

    /// <inheritdoc/>
    public bool ShowBlockGrid
    {
        get => Picked(ref blockGridPick, settings.Value.ShowBlockGrid);
        set => Volatile.Write(ref blockGridPick, value ? 1 : 0);
    }

    /// <inheritdoc/>
    public bool LineUpPieces
    {
        get => Picked(ref lineUpPick, settings.Value.LineUpPieces);
        set => Volatile.Write(ref lineUpPick, value ? 1 : 0);
    }

    /// <inheritdoc/>
    public bool LineInFront
    {
        get => lineInFront is var set and >= 0 ? set == 1 : settings.Value.SnapToFace;
        set => lineInFront = value ? 1 : 0;
    }
    private volatile int lineInFront = -1;

    private static bool Picked(ref int switched, bool saved)
    {
        int pick = Volatile.Read(ref switched);
        if (pick < 0) return saved;
        if (pick == 1 == saved) Interlocked.CompareExchange(ref switched, -1, pick); // never a newer pick
        return pick == 1;
    }

    /// <inheritdoc/>
    public bool ClipboardTurnPending => turnRequests.Count > 0 || rebuildDue is not null;

    /// <inheritdoc/>
    public CellPos? Aim => CurrentTarget() is { IsAvailable: true } t ? t.Cell : null;

    /// <inheritdoc/>
    public ShaperTarget? Target => CurrentTarget();

    /// <inheritdoc/>
    public ShaperGrid Grid => grid;

    /// <inheritdoc/>
    public CellBox? Copy => copy?.Size;
    private volatile CopySize? copy;
    private sealed record CopySize(CellBox Size);

    /// <inheritdoc/>
    public AreaView Area => areaFeature?.View ?? AreaView.Default;

    internal ShaperTarget? CurrentTarget()
    {
        if (aim is { } a)
            return a.Source ?? new ShaperTarget(a.Cell, a.InAir, a.Ray, a.InAir ? ShaperTargetKind.Air : ShaperTargetKind.Terrain);
        return unavailableTarget;
    }

    internal void SetTarget(ShaperTarget? next)
    {
        if (next is { IsAvailable: true } t)
        {
            aim = new AimSnapshot(t.Cell, t.InAir, t.Ray) { Source = t };
            unavailableTarget = null;
        }
        else
        {
            unavailableTarget = next;
            aim = null;
        }
    }

    internal IShaperTargetSource ActiveTargetSource()
    {
        if (TargetSource is { } explicitSource && IsSourceActive(explicitSource)) return explicitSource;
        foreach (var feature in features)
            if (feature is IShaperTargetSource featureSource && IsSourceActive(featureSource)) return featureSource;
        return defaultTargetSource;
    }

    private bool IsSourceActive(IShaperTargetSource source)
    {
        try { return source.Active; }
        catch (Exception e) when (e is not OutOfMemoryException) { WarnTargetSourceOnce(source, "report Active", e); return false; }
    }

    private bool SourceDrawsOwnMarker(IShaperTargetSource source)
    {
        try { return source.DrawsOwnMarker; }
        catch (Exception e) when (e is not OutOfMemoryException) { WarnTargetSourceOnce(source, "report DrawsOwnMarker", e); return false; }
    }

    private void WarnTargetSourceOnce(IShaperTargetSource source, string action, Exception e)
    {
        var type = source.GetType();
        if (faultedTargetSource == type) return;
        faultedTargetSource = type;
        Warn($"{type.Name} failed to {action}", e);
    }

    internal ShaperTarget? ReadTarget(ShaperGrid g, RenderCamera camera, bool playHudShown = true, float width = 1920, float height = 1080,
        float uiScale = 1, bool capturing = false, bool menuOpen = false, ulong frameIndex = 0)
    {
        var source = ActiveTargetSource();
        var frame = new ShaperTargetFrame(g, camera, airDistance, settings.Value.SnapToFace, playHudShown, width, height)
        {
            UiScale = uiScale,
            Capturing = capturing,
            MenuOpen = menuOpen,
            Frame = frameIndex,
        };
        bool ownMarker = SourceDrawsOwnMarker(source);
        ShaperTarget? read;
        try
        {
            read = source.Read(frame);
            if (faultedTargetSource == source.GetType()) faultedTargetSource = null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            WarnTargetSourceOnce(source, "read target", e);
            return ReferenceEquals(source, defaultTargetSource) ? null : ShaperTarget.Unavailable(drawsOwnMarker: ownMarker);
        }
        if (read is not null && ownMarker && !read.DrawsOwnMarker)
            read = read with { DrawsOwnMarker = true };
        return read;
    }

    private string? ReadSampleContextToken()
    {
        if (modeOn)
        {
            var tool = ArmedTool();
            int toolHash = tool is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(tool);
            string? panelToken = null;
            if (panel is { } p) Safe(() => panelToken = p.SampleContextToken);
            return $"mode|{toolHash}|{panelToken}";
        }
        return brush is { } b ? "held|" + b.SampleContextToken : null;
    }

    private TerrainSampleOutcome ApplySampledMaterial(TerrainSampleMatch match, bool forHeldBrush)
    {
        if (forHeldBrush)
            return brush is { Active: true } b ? b.ApplySampledMaterial(match) : TerrainSampleOutcome.Rejected(TerrainSampleText.NoPermission());
        if (panel is not { } p) return TerrainSampleOutcome.Rejected(TerrainSampleText.NoPermission());
        TerrainSampleOutcome result = TerrainSampleOutcome.Rejected(TerrainSampleText.NoPermission());
        Safe(() => result = p.ApplyTerrainSample(match));
        return result;
    }

    /// <summary>Whether Shaper mode is on.</summary>
    public bool ModeOn => modeOn;

    /// <inheritdoc/>
    public ServerCan ServerCan { get; private set; } = ServerCan.All;

    public event Action<ShaperGrant>? GrantChanged;
    public event Action<ShaperSelectionState>? SelectionChanged;
    public event Action<ShaperProgress>? Progress;
    public event Action<ShaperResult>? Result;
    public event Action<ShaperRefusal>? Refusal;
    public event Action<ShaperPreview>? Preview;

    public uint Send(string op, ShaperArgs? args = null, RequestFlags flags = RequestFlags.None, SelectionWire? selection = null,
        long seed = 0)
    {
        if (!transport.CanSend) return 0;
        uint id = ++nextId & 0x7FFF_FFFFu;
        if (id == 0) id = nextId = 1;
        if (Temporary) flags |= RequestFlags.Temporary;
        if (op == "brush" && (flags & RequestFlags.Preview) == 0 && args is not null && IsDab(args))
            Volatile.Write(ref lastDabAt, Environment.TickCount64);
        if ((flags & RequestFlags.Preview) != 0)
        {
            // A lost answer must not grow this for ever.
            if (previewRequests.Count >= MaxPreviewRequests) previewRequests.Clear();
            previewRequests.Add(id);
        }
        transport.Request(new ShaperRequest(id, op, selection, args ?? new ShaperArgs(), flags, seed));
        return id;
    }

    public void Cancel(uint id)
    {
        previewRequests.Remove(id); // that it stopped is no news
        if (transport.CanSend) transport.Cancel(id);
    }

    /// <summary>A brush request that lands somewhere (not a set-up, a sync or a stroke's end): the footprint pulses.</summary>
    private static bool IsDab(ShaperArgs args) =>
        !args.Has(Ops.BrushAim.EndKey) && !args.Has(Ops.BrushPreset.SetKey) && (args.Has(Ops.BrushAim.RayKey) || args.Has("at"));

    public void PutOtherToolsAway(IShaperClientFeature? keep = null) => Post(() =>
    {
        terrainSample.Invalidate();
        // Cancel feature strokes before ending the input hold: Released must not submit a curve just for opening a card.
        foreach (var feature in features)
            if (!ReferenceEquals(feature, keep)) Safe(feature.Deselect);
        clicks.Stop();
        if (keep is not null && panel is { } p) Safe(p.Disarm);
    });

    /// <summary>Hands <paramref name="work"/> to Kiln's tick thread with the mod's <c>Scheduler.Post</c> (hotfix-101).</summary>
    public void PostToTick(Action work) => (TickPost ?? context.Scheduler.Post)(work);

    // ---- lifecycle ----

    public void Start()
    {
        Shortcuts.Register();
        modeKey = KeyBindings.Register(ModeKeyId, "T", ToggleMode, ShaperLocale.Get("panel.mode_key"), "Kiln Shaper");
        SyncModeKey();
        try { modIcon = ModIcons.Of(context.Info.Id); }
        catch (Exception e) when (e is not OutOfMemoryException) { modIcon = null; }
        panel = MakePanel();
        if (panel is Panel.ShaperPanel shaperPanel)
        {
            shaperPanel.Say = Toast;
            // side-panel: the panel's Undo/Redo and eyedropper buttons run the same paths as Ctrl+Z, Ctrl+Y and the middle button.
            shaperPanel.SideHooks = new(
                Undo: () => Post(() => { if (modeOn && !modeSuspended) Hotkey(ShaperHotkeys.Map(ShaperInput.Z, KeyMods.Ctrl)); }),
                Redo: () => Post(() => { if (modeOn && !modeSuspended) Hotkey(ShaperHotkeys.Map(ShaperInput.Y, KeyMods.Ctrl)); }),
                Sample: () => Post(() => { if (modeOn && !modeSuspended) { terrainSample.KeyDown(forHeldBrush: false); terrainSample.KeyUp(); } }),
                Stroking: () => clicks.Holding || terrainSample.Holding);
        }
        try
        {
            panel?.SetLibraryDirectory(Path.Combine(Config.Directory, "kiln-shaper", "schematics"));
            panel?.Start();
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Warn("the panel failed to start", e); }
        features = ShaperFeatures.StartClient(context, this, () => modeOn, (t, e) => Warn($"{t.Name} failed to start", e));
        hologram = features.OfType<KilnShaper.Preview.BrushHologram>().FirstOrDefault();
        PlanView.PlanViewClientBridge.Attach(this, new ShaperClientPlanSink(this));
        curveFeature = features.OfType<CurveClientFeature>().FirstOrDefault();
        areaFeature = features.OfType<AreaShapeClientFeature>().FirstOrDefault();
        StartHands(hands ?? Tools.WandHeld.Create());
        GameClient.Tick += OnTick;
    }

    /// <summary>Makes the Shaper Wand and the Shaper Brush with the client's own wiring (the tests pass a hand and a fake
    /// tool input, so what the two do to the rest of the client is tested too).</summary>
    internal void StartHands(Tools.IWandHeldSource held, Tools.IToolInputSource? inputs = null)
    {
        hands = held;
        wand = new Tools.WandController(held, () => Connected && grant.CanUse && !modeOn, Corner, WandGrow,
            () => wand?.Tool() is { } tool ? Tools.WandInput.ToolHints(tool, selection, modeKeyText) : Tools.WandInput.Hints(selection, modeKeyText, areaFeature?.View.Chosen ?? AreaForm.Box),
            () => settings.Value.ShowHud, m => context.Log.Debug(m), Hints, inputs,
            tool: new Tools.WandToolHooks(WandTool, ToolClick, () => grant.StrokesPerSecond, Toast, a => Post(a), () => Clock(), () => OverlayOpen()));
        brush = new Tools.BrushController(() => held.BrushNumber, () => Connected && grant.CanUse && !modeOn, this, ToolClick,
            Ops.BrushPreset.Parse(settings.Value.Brush) ?? Ops.BrushPreset.Default, Toast, SaveBrush, m => context.Log.Debug(m),
            inputs, Hints, a => Post(a), () => Clock(),
            sampleKey: () => Shortcuts.Current["sample"],
            onSampleKey: (down, repeat) => { if (down) terrainSample.KeyDown(forHeldBrush: true, repeat); else terrainSample.KeyUp(); },
            sampleBlocksPaint: () => terrainSample.BlocksPaint,
            onPaintStart: () => { if (terrainSample.Pending) terrainSample.Cancel(showToast: false); },
            onInputEnded: () => terrainSample.Invalidate(clearHold: true),
            overlayOpen: () => OverlayOpen(),
            backKey: () => (Shortcuts.Current["back"], Shortcuts.Current.Label("back", "Esc")),
            onBack: name => { terrainSample.Slot.Clear(); Say(ShaperEscape.BackTo(name)); },
            modeKey: () => modeKey is { Key.IsNone: true } ? null : modeKeyText, tell: Info,
            stored: Ops.BrushPreset.ParseNumbered(settings.Value.Brushes));
    }

    private IShaperPanel? MakePanel()
    {
        foreach (var t in OperationRegistry.DiscoverTypes<IShaperPanel>(typeof(ShaperClient).Assembly))
        {
            try
            {
                if (t.GetConstructor([typeof(IShaperSession)])?.Invoke([this]) is IShaperPanel p) return p;
            }
            catch (TargetInvocationException e) { Warn($"the panel {t.Name} failed to load", e.InnerException ?? e); }
        }
        return null;
    }

    private void OnTick(in TickInfo tick) => TickParts();

    /// <summary>One client tick (the tests drive it): each part on its own (<see cref="TickGuard"/>), so a part that throws
    /// is logged once with its stack and the rest still run. Never throws.</summary>
    internal void TickParts()
    {
        foreach (var (name, step) in tickParts) tickGuard.Run(name, step);
    }

    // Made once: this runs 60 times a second in every world, whether or not the player ever touches Shaper.
    private readonly (string Name, Action Step)[] tickParts;
    private readonly Action wandStep, brushStep;
    /// <summary>The tick's parts, for the tests.</summary>
    internal IReadOnlyList<(string Name, Action Step)> TickSteps => tickParts;

    /// <summary>ui-target, each client tick: what has the clicks and how it looks, for the render thread's aim drawing. A new
    /// box only when it changed.</summary>
    internal void PublishAim()
    {
        var state = ReadAimTool();
        if (aimTool.State != state) aimTool = new KilnShaper.Preview.AimToolBox(state);
        aimSampling = terrainSample.Holding || terrainSample.Pending;
        aimStroke = state.Kind == KilnShaper.Preview.AimToolKind.Brush && (modeOn ? clicks.Holding : Tools.HeldBrush.Dabbing);
    }

    /// <summary>The tool whose aim the world shows: the Shaper Brush in hand (mode off), the wand's corners or curve, or in
    /// Shaper mode the armed tool (corners with none). A brush armed any way is a brush.</summary>
    internal KilnShaper.Preview.AimToolState ReadAimTool()
    {
        bool mode = modeOn && !modeSuspended;
        bool heldBrush = !modeOn && (brushActive || Tools.HeldBrush.Active);
        var armed = mode ? ArmedTool() : null;
        var kind = KilnShaper.Preview.AimRules.Classify(mode, heldBrush, wandActive, armed, !mode && wandActive ? WandTool() : null);
        if (kind == KilnShaper.Preview.AimToolKind.Brush && heldBrush)
        {
            var held = Tools.HeldBrush.Snapshot();
            return KilnShaper.Preview.AimToolState.ForBrush(KilnShaper.Preview.BrushLook.Of(held.Preset, held.Lift));
        }
        var look = armed is not null ? KilnShaper.Preview.AimRules.LookOf(armed) : new KilnShaper.Preview.AimToolState(kind);
        if (look.Down is not null) return look with { OnPreview = hand is { Aim: HandAim.OnPreview } held && ReferenceEquals(held.Armed, armed) };
        // The corners' ghost takes the chosen shape; the outline's shows the points drawn so far.
        var area = areaFeature?.View;
        return look.Kind switch
        {
            KilnShaper.Preview.AimToolKind.Corners when area is not null => look with { Area = area.Chosen },
            KilnShaper.Preview.AimToolKind.Outline when area is not null => look with { Area = AreaForm.Outline, Points = area.Points },
            _ => look,
        };
    }

    /// <summary>The aim's published tool state (tests).</summary>
    internal KilnShaper.Preview.AimToolState AimTool => aimTool.State;

    private void TickHello()
    {
        // A new world (or none): forget the old session's answers; say hello again when there is a server to reach.
        uint session = GameClient.ClientWorldSession;
        if (!GameClient.InGame || session != helloSession)
        {
            if (Connected && (!GameClient.InGame || session != helloSession)) Reset();
            if (GameClient.InGame && transport.CanSend && !GameClient.LocalPlayer.IsNone)
            {
                helloSession = session;
                SayLanguage(atHello: true);
                Hello();
            }
        }
        else
        {
            // The game input started or stopped reading the hand in this world: say hello again, so the server polls the hand
            // exactly while this client doesn't read it (otherwise a client that stops reading waits for a word that never comes).
            if (handSaid.Changed(hands?.ReadsHand == true) && transport.CanSend)
                Hello();
            // The player changed the game's language: the server's answers follow (looked at once a second).
            if (transport.CanSend) SayLanguage(atHello: false);
        }
    }

    /// <summary>Tells the server the player's game language: before a hello, and when it changed since (<see cref="LanguageSaid"/>).</summary>
    internal void SayLanguage(bool atHello)
    {
        if (languageSaid.Next(Clock(), GameLanguage, atHello) is { } language) transport.Language(language);
    }

    private void TickPanel() => panel?.Tick();

    internal void TickHands()
    {
        // s1-tools: the Shaper Wand in the hand (no mode needed) takes the clicks while Shaper mode is off.
        // s3-brush: the Shaper Brush in the hand dabs with no mode. The item that left the hand lets go of the mouse first.
        // Each item on its own too: a brush that throws must not stop the wand (or the other way round).
        bool wasBrush = brushActive;
        Tools.ShaperHands.Tick(hands?.BrushHeld == true, wandStep, brushStep);
        // The open card may keep the game from sampling the hand: it stays on the brush it was opened with until another
        // one (or the wand) shows.
        if (hands is not null && (hands.BrushNumber is > 0 || hands.Held || panel?.IsOpen != true)) brushInHand = hands.BrushNumber;
        wandActive = wand?.Held == true;
        brushActive = brush?.Held == true;
        if (wasBrush && !brushActive) terrainSample.Invalidate(clearHold: true);
        if (brushActive) terrainSample.CheckContext();
        SyncModeKey();
    }

    private void TickPointer()
    {
        // A feature that needs the mouse (props' hammer) gets it: Shaper mode takes its input again without the buttons.
        bool yield = ShaperInput.Yielding(features);
        if (modeOn && input is { Active: true } && yield != pointerYielded && !HoldingOwnedKey()) BeginInput(retake: true);
    }

    internal void TickHeldClick()
    {
        // A held brush repeats at its rate (capped by the player's strokes per second), never while sampling terrain.
        if (terrainSample.BlocksPaint)
        {
            if (clicks.Holding) clicks.Stop();
            return;
        }
        if (clicks.Holding)
        {
            bool planHolding = ActiveTargetSource() is PlanView.PlanViewClientFeature { IsPrimaryWorldHeld: true };
            clicks.Tick(Clock(), modeOn && !pointerYielded && (planHolding || !OverlayOpen() && (input?.IsDown(VkLeft) == true || modeKeys.Down(VkLeft))), ToolClick);
        }
    }

    /// <summary>Shaper mode's part of the client tick (the tests drive it): the "mode off" toast once the player can see it,
    /// the input taken again after a game menu, then <see cref="ModeTick"/>.</summary>
    internal void TickMode()
    {
        Shortcuts.Refresh();
        if (modeKey is { } k && k.Key is var bound && bound != modeKeyNamed)
        {
            (modeKeyText, modeLeaveText) = ShaperModeText.Keys(bound);
            modeKeyNamed = bound;
        }
        if (modeOffToastAt >= 0 && (HudVisible?.Invoke() ?? Environment.TickCount64 - Volatile.Read(ref playHudSeenAt) < PlayHudFreshMs))
        {
            if (Clock() - modeOffToastAt <= ModeOffToastMs) Say(ShaperModeText.Off);
            modeOffToastAt = -1;
        }
        if (settings.Value.AirDistance is var air && air != airDistanceSetting) airDistance = airDistanceSetting = air;
        SyncModeKey();
        if (!modeOn) return;
        if (modeSuspended)
        {
            if (Clock() < resumeAt || !BeginInput(retake: true)) return;
            modeSuspended = false;
            if (panel is { } p) Safe(() => p.ModeChanged(true));
        }
        ModeTick();
    }

    /// <summary>Each tick in Shaper mode (panel-fix): what the next Esc does (Shaper takes Esc only while it has a layer to
    /// peel, so a bare Esc reaches the game), the badge's tool and the hint row.</summary>
    private void ModeTick()
    {
        var next = NextEscape(out var tool);
        if (panel is { } p) Safe(() => p.EscapeAhead(next));
        // Taking or freeing Esc means a new session: only while this one is live (a game menu ended it: TickMode takes the
        // input again when the screen closes) and none of its keys is down (a held Tab's release would reach nobody and
        // the ring would stay held). A later tick tries again.
        bool confirm = ConfirmationPending;
        if (input is { Active: true } && ((next != EscapeStep.None) != escapeOwned || confirm != enterOwned ||
            modeKeys.Map != Shortcuts.Current) && !HoldingOwnedKey())
        {
            BeginInput(retake: true);
            if (!modeOn || modeSuspended) return;
        }
        var marks = areaFeature?.View.Chosen ?? AreaForm.Box;
        var held = ReadHand(tool, marks);
        if (!ReferenceEquals(held, hand))
        {
            badgeTool = ShaperModeText.Badge(held.Kind == HandKind.Nothing ? null : held.Name);
            hand = held;
            TellPanel(held);
        }
        Hints.Show(ModeHintOwner, ShaperHud.ModeRow(held, selection, Connected, next, panel?.PickerOpen == true, panel?.PickerHeld == true,
            panel?.IsOpen == true || panel is Panel.ShaperPanel { SideFocus: true } || OverlayOpen(), marks));
    }

    // Apart from the tick: its lambda costs an object, and only a change needs it.
    private void TellPanel(HandState held)
    {
        if (panel is { } p) Safe(() => p.InHand(held));
    }

    private HandState ReadHand(IShaperTool? tool, AreaForm marks)
    {
        HandTool? area = null;
        HandPreview preview = default;
        try
        {
            if (panel is { } p) (area, preview) = (p.AreaInHand, p.PreviewInHand);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Warn("the panel failed", e); }
        // Ctrl+V, Ctrl+X and Delete without a panel that could take them.
        if (preview.Phase == HandPhase.Following && staged.Operation is { } operation)
            preview = new(staged.Ready ? HandPhase.Ready : HandPhase.Building, Id: operation);
        if (tool is not null) preview = tool.Own(preview);
        var target = CurrentTarget();
        bool marked = selection.Selection is not null;
        // Over Plan View's picture the wheel zooms.
        ShaperFace? side = tool is null && marked && !PlanView.PlanViewClientFeature.WheelZooms(this) ? WheelSide() : null;
        return handReader.Read(tool, area, preview, target, airDistance, marked, side, marks, modeKeys.Map);
    }

    /// <summary>The side of the marked area the wheel moves: the one the camera looks at. An area marked flat on the ground wants
    /// height first: up, until the player looks another way. Client main thread.</summary>
    private ShaperFace WheelSide()
    {
        var play = MainDirection(PlayLook());
        if (tallerFrom == play) return ShaperFace.Up;
        tallerFrom = null;
        return PlanView.PlanViewClientFeature.Looking(this) is { } above ? MainDirection(above) : play;
    }
    private static ShaperFace MainDirection(Vector3 f) => ShaperFaces.FromDirection(f.X, f.Y, f.Z);
    /// <summary>Which way the character's own camera looks (tests: their own).</summary>
    internal Func<Vector3> PlayLook { get; set; } = static () => Render.CameraAvailable ? Render.Camera.Forward : Vector3.UnitZ;
    private ShaperFace? tallerFrom; // the way the player looked when they marked an area one cell high
    private bool cornerSent;        // the next area comes from a corner click, not from the wheel

    private volatile System.Runtime.CompilerServices.StrongBox<int>? markedRow;
    public int? MarkedRow => markedRow?.Value;

    private void NoteArea(ShaperSelectionState s)
    {
        bool corner = cornerSent;
        cornerSent = false;
        int? row = MarkedRows.After(MarkedRow, selection, s, corner);
        if (row != MarkedRow) markedRow = row is { } at ? new(at) : null;
        if (s.Selection is not { } now) tallerFrom = null;
        else if (corner || selection.Selection is not { } was || was.Polygon.Count != now.Polygon.Count)
            tallerFrom = now.Bounds.SizeY == 1 ? MainDirection(PlayLook()) : null;
    }

    /// <summary>The layer the next Esc peels in Shaper mode (<see cref="ShaperClickRouter.Escape"/>).</summary>
    private EscapeStep NextEscape(out IShaperTool? tool)
    {
        terrainSample.CheckContext();
        tool = ArmedTool();
        bool preview = staged.HasPreview, open = false, making = false;
        try
        {
            making = panel?.Stoppable is not null;
            preview |= panel?.HasPreview == true;
            open = panel?.IsOpen == true;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Warn("the panel failed", e);
        }
        bool back = false;
        try { back = panel?.CanGoBackFromSample == true; }
        catch (Exception e) when (e is not OutOfMemoryException) { Warn("the panel failed", e); }
        var s = selection;
        return ShaperClickRouter.Escape(terrainSample.Pending, making, back, tool is not null, preview, open,
            s.Selection is not null || s.Pos1 is not null || s.Pos2 is not null);
    }

    private void Hello() =>
        transport.Hello(new ShaperHello(ShaperProtocol.Version, context?.Info.Version ?? "", handSaid.Say(hands?.ReadsHand == true),
            Tools.ShaperBrushItem.Count));

    /// <summary>The channel reached the server (a joined client): say hello.</summary>
    public void OnReady()
    {
        // Another server, or its half started again: nothing it said before counts. TickHello can't tell once this has noted
        // the world, and the old selection's higher revision would keep the new server's first selections out.
        if (Connected) Reset();
        helloSession = GameClient.ClientWorldSession;
        SayLanguage(atHello: true);
        Hello();
    }

    private void Reset()
    {
        Connected = false;
        languageSaid.Reset();
        handSaid.Reset();
        terrainSample.Invalidate(clearHold: true, clearBanner: true);
        if (panel is { } resetPanel) Safe(resetPanel.ClearTerrainSample);
        EndMode();
        wandActive = false;
        brushActive = false;
        brushInHand = 0;
        grant = ShaperGrant.None;
        selection = Empty;
        tallerFrom = null;
        markedRow = null;
        areaGround.Reset();
        copy = null;
        temporarySet = false;
        previews.Clear();
        // What the last world still owed an answer, and a preview Enter would have sent to the next world.
        staged.Drop();
        modeRequests.Clear();
        toastResults.Clear();
        previewRequests.Clear();
        turnRequests.Clear();
        turnedSinceRebuild = false;
        rebuildDue = null;
        SyncModeKey();
        GrantChanged?.Invoke(grant);
        SelectionChanged?.Invoke(selection);
    }

    // ---- messages from the server ----

    /// <summary>Hands a message from the server half (in process) to its handler.</summary>
    public void Receive(object message)
    {
        switch (message)
        {
            case ShaperWelcome m: OnWelcome(m); break;
            case ShaperSelectionState m: OnSelection(m); break;
            case ShaperProgress m: OnProgress(m); break;
            case ShaperResult m: OnResult(m); break;
            case ShaperRefusal m: OnRefusal(m); break;
            case ShaperPreviewPage m: OnPreview(m); break;
        }
    }

    public void OnWelcome(ShaperWelcome w)
    {
        var previousGrant = grant;
        Connected = true;
        // Another protocol version: Shaper stays off here, and the player is told to update both sides.
        grant = ShaperProtocol.ClientGrant(w);
        ServerCan = w.Can;
        if (w.CellSize > 0) grid = new ShaperGrid(w.CellSize, w.Origin);
        var cells = grid;
        GameClient.Post(() => Tools.HeldBrush.UseGrid(cells));
        // The server keeps the brush for the session; the game's copy (the settings file) carries it across sessions.
        GameClient.Post(() => brush?.SyncNow());
        if (!temporarySet)
        {
            Temporary = grant.TemporaryDefault;
            temporarySet = true;
        }
        if (!grant.CanUse && modeOn)
        {
            SetMode(false);
            Toast(string.IsNullOrWhiteSpace(grant.Text) ? ShaperModeText.Off : grant.Text); // the right went away mid-work
        }
        bool samplePolicyChanged = !grant.CanUse || (grant.Tabs & ShaperTabs.Brush) == 0
            || previousGrant.RequireMaterials != grant.RequireMaterials
            || previousGrant.Admin != grant.Admin;
        if (samplePolicyChanged)
        {
            terrainSample.Invalidate(clearHold: true, clearBanner: true);
            if (panel is { } grantPanel) Safe(grantPanel.ClearTerrainSample);
        }
        SyncModeKey();
        GrantChanged?.Invoke(grant);
    }

    public void OnSelection(ShaperSelectionState s)
    {
        if (s.Revision < selection.Revision && selection.Revision - s.Revision < 1_000_000) return;
        // A new selection drops a staged hotkey preview (it was for the old area).
        if (s.Revision != selection.Revision) staged.Drop();
        NoteArea(s);
        selection = s;
        SelectionChanged?.Invoke(s);
    }

    public void OnProgress(ShaperProgress p) => Progress?.Invoke(p);

    /// <summary>What this player's game calls an item, for the answers' sentences (<see cref="AnswerNames"/>).</summary>
    internal Func<ItemId, string?> ItemName { get; init; } = Panel.ShaperPanel.GameItemName;

    public void OnResult(ShaperResult r)
    {
        if (areaGround.Answer(r)) return;
        // An edit (a preview counts what it would change): the ground may be another now.
        if (r.CellsChanged > 0 && !previewRequests.Contains(r.Id)) areaGround.Changed();
        // First: what follows may build the paste's preview again, at the copy's new size.
        if (r.Data.Has(ShaperProtocol.CopySizeKey))
            copy = r.Data.GetCell(ShaperProtocol.CopySizeKey) is { X: > 0, Y: > 0, Z: > 0 } cells ? new(new(0, 0, 0, cells.X, cells.Y, cells.Z)) : null;
        r = AnywayWords.Local(AnswerNames.Local(r, ItemName));
        if (terrainSample.HandleResult(r))
        {
            Result?.Invoke(r);
            return;
        }
        modeRequests.Remove(r.Id);
        previewRequests.Remove(r.Id);
        switch (r.Data.Get(WandOperation.ModeKey))
        {
            case "on": SwitchMode(true); break;
            case "off": SwitchMode(false); break;
        }
        if (toastResults.Remove(r.Id)) Info(r.Text);
        bool ourTurn = turnRequests.ContainsKey(r.Id);
        TurnAnswered(r.Id, r.Ok, r.Text);
        if (!ourTurn && r.Ok && r.Data.Get(Ops.ClipboardOperation.TurnedKey) is not null) TurnedElsewhere();
        bool wasWaiting = staged.HasPreview && !staged.Ready;
        staged.Answer(r.Id, r.Ok, r.Data);
        if (wasWaiting && staged.Ready) Info(r.Text + " " + ShaperLocale.Get("toasts.preview_ready_keys", ShaperLocale.Key("confirm"), ShaperLocale.Key("back")));
        if (r.Ok && ClientCommand.IsForward(r.Data, out var op, out var args) &&
            !ShaperFeatures.OfferCommand(features, op, args, (t, e) => Warn($"{t.Name} failed to run {op}", e)))
            Toast(ShaperLocale.Get("toasts.feature_missing"));
        Result?.Invoke(r);
    }

    public void OnRefusal(ShaperRefusal r)
    {
        if (areaGround.Refused(r)) return;
        r = Ops.UnderArea.Local(AnywayWords.Local(AnswerNames.Local(r, ItemName)), modeOn, panel?.IsOpen == true);
        if (terrainSample.HandleRefusal(r))
        {
            Refusal?.Invoke(r);
            return;
        }
        // Refusals of what Shaper mode itself asked (clicks, keys) show as a toast; the panel shows its own.
        toastResults.Remove(r.Id);
        TurnAnswered(r.Id, false, r.Text);
        bool preview = previewRequests.Remove(r.Id);
        bool wasStaged = staged.HasPreview;
        staged.Answer(r.Id, false);
        // ui-target: a brush that found no ground labels its dashed footprint; an aimed tool's refused preview flashes its ghost.
        long now = Environment.TickCount64;
        if (r.Op == "brush" && r.Code == RefusalCode.Nothing)
        {
            reasonText = modeOn ? null : r.Text; // in Shaper mode the strip says it
            Volatile.Write(ref reasonAt, now);
        }
        else if (r.Op != "brush" && preview) Volatile.Write(ref aimedRefusedAt, now);
        if (modeRequests.Remove(r.Id) || (wasStaged && !staged.HasPreview)) Toast(ShaperToasts.Words(r));
        // A brush whose view ray met nothing in reach: once per stroke, not once per repeat.
        else if (!preview && r.Op == "brush" && r.Code == RefusalCode.Nothing && groundHint.Show(r.Text, Environment.TickCount64)) Toast(r.Text);
        Refusal?.Invoke(r);
    }

    public void OnPreview(ShaperPreviewPage page)
    {
        var done = previews.Add(page, out var error);
        if (error is not null) context.Log.Debug($"Kiln Shaper: {error}");
        if (done is not null) Preview?.Invoke(done);
    }

    // ---- Shaper mode ----

    /// <summary>Whether the mode hotkey (T) may turn Shaper mode on and take the key from the game: always while Shaper mode
    /// is already on (so T always leaves the mode); otherwise only while connected, permitted and holding the Shaper Wand or the
    /// Shaper Brush (so T never switches the mode or gets stolen during normal gameplay or while holding another item).</summary>
    internal bool ModeKeyAllowed() => modeOn || (Connected && grant.CanUse && (hands?.Held == true || hands?.BrushHeld == true));

    /// <summary>Keeps the mode key's <see cref="KeyBinding.Consume"/> in sync with <see cref="ModeKeyAllowed"/>: Kiln's input
    /// dispatcher lets T pass straight through to the game whenever neither the wand nor the brush is held and Shaper mode is off. The
    /// binding itself stays enabled (1.5.1), so a press without them still reaches <see cref="ToggleMode"/> and can say why nothing
    /// happened (<see cref="HintWand"/>); a disabled binding never fires.</summary>
    internal void SyncModeKey()
    {
        if (modeKey is { } key) key.Consume = ModeKeyAllowed();
    }

    /// <summary>The mode key was pressed: with the wand or the brush in hand (or in Shaper mode) it switches the mode; without
    /// them it only reminds the player of the wand (<see cref="HintWand"/>) and the game keeps the key.</summary>
    internal void ToggleMode()
    {
        if (!modeOn && !ModeKeyAllowed())
        {
            SyncModeKey(); // Kiln reads Consume as this returns: a wand or brush put away since the last tick must not keep this T
            HintWand();
            return;
        }
        SwitchMode(!modeOn);
        // Kiln reads Consume after this handler returns: this very press is Shaper's (the one that leaves the mode must not
        // reach the game as a T); the next client tick syncs it again.
        if (modeKey is { } key) key.Consume = true;
    }

    /// <summary>The mode key's wand reminder: a short toast, at most once per <see cref="ModeKeyHintGapMs"/> (a key held down
    /// repeats without pressing again, so one press is one toast at most). Only where the words are true: on a Shaper server
    /// whose grant lets the player use Shaper. Anywhere else (not on a Shaper server, no permission) T stays silent and goes to
    /// the game, as in 1.5.0.</summary>
    internal void HintWand()
    {
        if (!Connected || !grant.CanUse) return;
        long now = Clock();
        if (modeKeyHintAt is { } at && now - at < ModeKeyHintGapMs) return;
        modeKeyHintAt = now;
        Toast(ShaperLocale.Get("toasts.mode_key_needs_wand"));
    }

    /// <summary>The player turns Shaper mode on or off (T, /sh mode): a short toast says what clicks do now.</summary>
    internal void SwitchMode(bool on)
    {
        bool was = modeOn;
        SetMode(on);
        if (modeOn != was) Say(modeOn ? ShaperModeText.On : ShaperModeText.Off);
    }

    /// <summary>Turns Shaper mode on or off.</summary>
    public void SetMode(bool on)
    {
        if (on == modeOn) return;
        if (!on)
        {
            ModeLost();
            return;
        }
        if (!Connected)
        {
            Toast(ShaperLocale.Get("toasts.not_on_server"));
            return;
        }
        if (!grant.CanUse)
        {
            Toast(grant.Text);
            return;
        }
        modeOn = true;
        modeOffToastAt = -1;
        SyncModeKey();
        wand?.Stop();
        brush?.Stop();
        terrainSample.Invalidate(clearHold: true);
        if (!BeginInput(retake: false)) return; // ModeLost told the panel
        // panel-fix: the old boxed line at the bottom is now the small hint row with the status apart (ShaperHints,
        // owner "mode"), and the badge at the top centre says the mode is on
        ModeTick();
        if (panel is { } p) Safe(() => p.ModeChanged(true));
    }

    /// <summary>Takes the mouse and keys for Shaper mode. A first take that fails turns the mode off with the reason; a
    /// re-take (Esc's ownership, a feature yielding the pointer, after a game menu) that fails pauses the mode quietly and
    /// tries again soon (Kiln may have ended the old session for a game screen). False when it failed.</summary>
    private bool BeginInput(bool retake)
    {
        int generation = ++inputGeneration; // the old session's end, posted later, is not this one's
        input?.Dispose();
        input = null;
        pointerYielded = ShaperInput.Yielding(features);
        escapeOwned = NextEscape(out _) != EscapeStep.None;
        enterOwned = ConfirmationPending;
        Shortcuts.Refresh();
        modeKeys = Shortcuts.Current.ForMode(escapeOwned, enterOwned, pointerYielded, LeavesMode);
        bool holdEvade = EvadeHoldAvailable();
        var session = BeginSession(ShaperInput.Options(modeKeys, pointerYielded, ToolInput.HotbarAvailable, OnKey, OnWheel,
            why => Post(() => InputEnded(generation, why)), holdEvade));
        if (session is { Ok: false } && holdEvade)
        {
            // Kiln can't hold the game's evade now: take the keys without it, as before 1.1.1. The next take asks again (the
            // refusal may have been a menu that closed just now).
            session.Dispose();
            session = BeginSession(ShaperInput.Options(modeKeys, pointerYielded, ToolInput.HotbarAvailable, OnKey, OnWheel,
                why => Post(() => InputEnded(generation, why)), holdEvade: false));
        }
        if (session is null)
        {
            Toast(ShaperLocale.Get("toasts.kiln_too_old"));
            return true;
        }
        if (!session.Ok)
        {
            if (retake) Suspend();
            else
            {
                Toast(ShaperLocale.Get("toasts.mouse_taken", session.Reason));
                ModeLost();
            }
            return false;
        }
        var keys = modeKeys;
        input = keys.HasPads ? new PadModeInput(session, ListenPads, k => keys.Pad(k, OnKey, OnWheel)) : session;
        return true;
    }

    /// <summary>Kiln ended Shaper mode's input (posted to the main thread). A game menu pauses the mode, which takes the input
    /// again when the screen closes: only T or /sh mode leave it. Death or a new world end it. The client's own ending
    /// (Closed), or an older session's, changes nothing.</summary>
    private void InputEnded(int generation, ToolInputEnd why)
    {
        if (generation != inputGeneration || why == ToolInputEnd.Closed || !modeOn || modeSuspended || input is { Active: true }) return;
        if (why == ToolInputEnd.GameMenu) Suspend();
        else EndMode();
    }

    /// <summary>Shaper mode waits without input (a game screen is open): no clicks, no aim, no hint row, the ring and card
    /// put away; <see cref="TickMode"/> takes the input again soon.</summary>
    private void Suspend()
    {
        inputGeneration++;
        input?.Dispose();
        input = null;
        terrainSample.Invalidate(clearHold: true);
        clicks.Stop();
        SetTarget(null);
        resumeAt = Clock() + ResumeRetryMs;
        if (modeSuspended) return;
        modeSuspended = true;
        Hints.Hide(ModeHintOwner);
        if (panel is { } p) Safe(() => p.ModeChanged(false));
    }

    /// <summary>Shaper mode is off: clicks stopped, the input given back, no aim, no hint row; the panel is told once.</summary>
    private void ModeLost()
    {
        bool was = modeOn;
        modeOn = false;
        modeSuspended = false;
        inputGeneration++;
        terrainSample.Invalidate(clearHold: true, clearBanner: true);
        clicks.Stop();
        input?.Dispose();
        input = null;
        SetTarget(null);
        Hints.Hide(ModeHintOwner);
        SyncModeKey();
        if (was && panel is { } p) Safe(() => p.ModeChanged(false));
    }

    /// <summary>Death or a new world ends Shaper mode; "Shaper mode off" shows once the player can see it.</summary>
    private void EndMode()
    {
        if (!modeOn) return;
        ModeLost();
        modeOffToastAt = Clock();
    }

    /// <summary>Any thread: whether <paramref name="pressed"/> is the mode key, put on one of Shaper's own keys (G, say). Shaper
    /// mode's input gets that press before the mode key's binding does, so the mode is left from here: it can always be left.</summary>
    private bool LeavesMode(KeyChord pressed)
    {
        if (modeKey is not { } key || pressed.IsNone || pressed != key.Key && pressed != key.PadKey) return false;
        Post(() => { if (modeOn) SwitchMode(false); });
        return true;
    }

    /// <summary>One of the session's keys is down: its release must reach this session.</summary>
    private bool HoldingOwnedKey() => panel?.TabHeld == true || terrainSample.Holding || input is { } i &&
        (modeKeys.Holding || i.IsDown(VkTab) || i.IsDown(VkLeft) || i.IsDown(VkRight) || i.IsDown(VkMiddle) || i.IsDown(VkEnter) || i.IsDown(VkEscape));

    private void OnKey(KeyPress k)
    {
        if (!k.Down)
        {
            if (k.Code is VkLeft or VkRight) Post(() => clicks.Release(k.Code));
            else if (k.Code == VkMiddle) Post(() => terrainSample.KeyUp());
            // The hold-Tab ring picks on the release (the press was owned, so its release comes here).
            // Ended is a synthetic ownership end, not the physical release (Lost precedes an unflagged repeat of the same
            // press). Focus and World mean the release goes elsewhere: drop the press, or the latch would stay held.
            else if (k.Code == VkTab && k.Ended == KeyOwnEnd.None) Post(() => { if (panel is { } p) Safe(p.TabUp); });
            else if (k.Code == VkTab && k.Ended != KeyOwnEnd.Lost) Post(() => { if (panel is { } p) Safe(p.TabLost); });
            return;
        }
        if (k.Repeat || k.Captured) return;
        long pressedAt = Clock();
        Post(() => Key(k, pressedAt));
    }

    private void Key(KeyPress k, long pressedAt)
    {
        if (!modeOn || modeSuspended) return;
        switch (k.Code)
        {
            case VkMiddle:
                terrainSample.KeyDown(forHeldBrush: false, k.Repeat);
                break;
            case VkLeft or VkRight:
                if (k.Code == VkLeft && terrainSample.BlocksPaint) break;
                Volatile.Write(ref lastPressAt, Environment.TickCount64);
                if (terrainSample.Pending) terrainSample.Cancel(showToast: false);
                var click = ToolClick(k.Mods);
                if (click is null && ArmedTool() is not null &&
                    CurrentTarget() is { IsAvailable: false, UnavailableReason.Length: > 0 } unavailable)
                {
                    if (k.Code == VkLeft) clicks.Release(VkLeft);
                    Volatile.Write(ref lastClickRefusedAt, Environment.TickCount64);
                    Toast(unavailable.UnavailableReason);
                    break;
                }
                long now = Clock();
                clicks.Press(k.Code, click is { } c ? c with { AgoMs = now - pressedAt } : null, now, grant.StrokesPerSecond);
                break;
            case VkEscape: Escape(); break;
            case VkTab:
                terrainSample.Invalidate();
                if (panel is { } tabPanel) Safe(tabPanel.TabDown);
                break;
            case ShaperInput.G:
                terrainSample.Invalidate();
                if (panel is { } settingsPanel) Safe(settingsPanel.OpenToolSettings);
                break;
            case VkEnter:
                if (staged.HasPreview) ApplyStaged();
                else if (panel is { IsOpen: false }) Safe(panel.Apply);
                break;
            default: Hotkey(ShaperHotkeys.Map(k.Code, k.Mods)); break;
        }
    }

    private void OnWheel(ToolInputWheel w)
    {
        if (w.Horizontal || w.Delta == 0) return;
        bool q = modeKeys.Down(VkQ);
        Post(() => Wheel(w, q));
    }

    private void Wheel(ToolInputWheel w, bool q)
    {
        if (!modeOn || modeSuspended) return;
        bool shift = (w.Mods & KeyMods.Shift) != 0, ctrl = (w.Mods & KeyMods.Ctrl) != 0;
        if (ctrl)
        {
            // Ctrl+wheel: the next or previous tool of the same kind belongs to the panel.
            if (panel is { } p) Safe(() => p.Wheel(w.Delta, w.Mods));
            return;
        }
        var route = ShaperInput.RouteWheel(features, w.Delta, q, (t, e) => Warn($"{t.Name} failed on the wheel", e));
        if (route == WheelRoute.Feature) return;
        if (ArmedTool() is { } tool)
        {
            try
            {
                if (tool.TryWheel(w.Delta, w.Mods, q)) return;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Warn($"{tool.GetType().Name} failed on the wheel", e);
            }
            // The wheel is for what is in the hand, never for the area behind it. An Outline or a Curve is itself the area:
            // Q + wheel lifts it and Shift + wheel sizes it.
            // Alt + wheel (a brush's strength, a prop's turn) does nothing with what has no use for it.
            if (route != WheelRoute.OwnVertical && (w.Mods & KeyMods.Alt) != 0) return;
            if (route != WheelRoute.OwnVertical && !shift)
            {
                WheelInAir(w.Delta, tool);
                return;
            }
            if (tool is not (OutlineTool or CurveTool)) return;
        }
        if (route == WheelRoute.OwnVertical)
        {
            // Q+wheel: lift or lower the selection.
            if (selection.Selection is not null)
                Mode("shift", new ShaperArgs().Set("cells", Math.Abs(w.Delta)).Set("face", w.Delta > 0 ? "up" : "down"));
            return;
        }
        if (shift)
        {
            if (selection.Selection is not null)
                Mode("expand", new ShaperArgs().Set("cells", w.Delta).Set("face", "all"));
            return;
        }
        // A corner is still to come: how far away the aim point in the air is.
        if (selection.Selection is null)
        {
            airDistance = ShaperAim.Wheel(airDistance, w.Delta);
            return;
        }
        // Once an area is marked the wheel is for that, wherever the crosshair is.
        Mode("expand", new ShaperArgs().Set("cells", w.Delta).Set("face", ShaperText.Face(WheelSide())));
    }

    /// <summary>The wheel in the air: the aim point goes nearer or farther, and the armed tool's own preview with it while the crosshair
    /// is on that.</summary>
    private void WheelInAir(int steps, IShaperTool? tool)
    {
        if (CurrentTarget() is not { IsAvailable: true, InAir: true } a) return;
        double was = airDistance;
        airDistance = ShaperAim.Wheel(airDistance, steps);
        if (tool is null || airDistance == was || a.Ray is not { } ray || hand is not { Aim: HandAim.OnPreview, Preview.OfHand: true }) return;
        var g = grid;
        CellPos At(double metres) => g.CellOf(ShaperAim.AirPoint(ray.Origin, ray.Direction, metres));
        try { tool.Push(At(was), At(airDistance)); }
        catch (Exception e) when (e is not OutOfMemoryException) { Warn($"{tool.GetType().Name} failed on the wheel", e); }
    }

    /// <summary>A hotkey: world changes are staged as a preview (Enter applies), the rest go at once.</summary>
    private void Hotkey(Hotkey key)
    {
        // R and M act on what is in the hand. Only with the copy there, or nothing, do they turn the copy.
        if (key.Op is "rotate" or "flip" && ArmedTool() is { } armed && !HoldsCopy(armed))
        {
            TurnInHand(armed, turn: key.Op == "rotate");
            return;
        }
        switch (key.Kind)
        {
            case HotkeyKind.Immediate:
                uint id = Send(key.Op, key.Args());
                if (id == 0)
                {
                    Toast(ShaperLocale.Get("toasts.no_server"));
                    return;
                }
                modeRequests.Add(id);
                if (key.ToastResult) toastResults.Add(id);
                if (key.Op is "rotate" or "flip") turnRequests[id] = Clock();
                break;
            case HotkeyKind.Stage:
                if (key.Op == "paste" && PickUpCopy()) break;
                if (selection.Selection is null && key.Op != "paste")
                {
                    Toast(ShaperLocale.Get("toasts.select_first"));
                    return;
                }
                long seed = Random.Shared.NextInt64();
                if (!ShaperHotkeys.Stage(key, selection.Selection, Temporary, seed, Panel.ShaperPanelStaging.TryStage, staged, out bool viaPanel))
                    Toast(ShaperLocale.Get("toasts.no_server"));
                else if (!viaPanel) Info(ShaperLocale.Get("toasts.getting_preview", ShaperLocale.Key("confirm"), ShaperLocale.Key("back")));
                break;
        }
    }

    /// <summary>Ctrl+V: your copy goes to the crosshair, like a picked Paste. It used to be previewed where it was copied,
    /// often out of sight.</summary>
    private bool PickUpCopy()
    {
        bool taken = false;
        if (panel is { } p) Safe(() => taken = p.PickUpCopy());
        if (taken) staged.Drop();
        return taken;
    }

    private bool HoldsCopy(IShaperTool armed)
    {
        try { return armed.InHand is { Kind: HandKind.Paste or HandKind.Blueprint }; }
        catch (Exception e) when (e is not OutOfMemoryException) { Warn($"{armed.GetType().Name} failed to say what it is", e); return false; }
    }

    private void TurnInHand(IShaperTool armed, bool turn)
    {
        try
        {
            var turning = turn ? armed as IShaperTurnTool : null;
            if (turning?.Turn(1) == true) return;
            Toast(turn ? turning?.WhyNot ?? ShaperLocale.Get("toasts.cant_turn", armed.Name) : ShaperLocale.Get("toasts.cant_mirror", armed.Name));
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Warn($"{armed.GetType().Name} failed to turn", e); }
    }

    /// <summary>The server answered a turn or mirror (R, M): once the last one in flight is answered, the clipboard is what it
    /// will stay, and a paste preview on screen is built again from it. Several quick presses are one rebuild, and the answers
    /// can come in any order; refused turns change nothing, so the preview stays as it was.</summary>
    private void TurnAnswered(uint id, bool ok, string text)
    {
        if (!turnRequests.Remove(id)) return;
        if (ok)
        {
            turnedSinceRebuild = true;
            turnSaid = text;
        }
        SettleTurns();
    }

    /// <summary>1.5.1: the clipboard turned or mirrored without R or M: <c>//rotate</c> or <c>//flip</c> typed in chat (the server
    /// sends the command's answer here too) or the panel's chips. A paste preview on screen is built again just as after R
    /// (Enter waits for it); the answer itself is already in chat or the panel, so nothing more is said when none shows.</summary>
    private void TurnedElsewhere()
    {
        turnedSinceRebuild = true;
        turnSaid = "";
        SettleTurns();
    }

    /// <summary>Every tick and after each answer: drops turns whose answer never came, then rebuilds (at once, or when the gap
    /// since the last rebuild has passed) once no turn is in flight.</summary>
    internal void SettleTurns()
    {
        if (turnRequests.Count > 0 || rebuildDue is not null || turnedSinceRebuild) SettleWaitingTurns();
    }

    // Apart from the check above: the lambda below costs an object as soon as its method starts, 60 times a second.
    private void SettleWaitingTurns()
    {
        long now = Clock();
        foreach (var id in turnRequests.Where(t => now - t.Value > TurnWaitMs).Select(t => t.Key).ToList()) turnRequests.Remove(id);
        if (turnRequests.Count > 0) return;
        if (rebuildDue is null && turnedSinceRebuild) rebuildDue = Math.Max(now, lastRebuildAt + RebuildGapMs);
        if (rebuildDue is not { } due || now < due) return;
        rebuildDue = null;
        turnedSinceRebuild = false;
        lastRebuildAt = now;
        ClipboardTurned(turnSaid);
    }

    /// <summary>R or M turned or mirrored the clipboard: a paste preview on screen (a blueprint placed from Blueprints, Paste,
    /// Ctrl+V) still shows the old clipboard and Enter would place it unturned, so it is previewed again from the turned one.
    /// With no paste preview showing, the server's answer says the turn happened (the next click previews it turned).</summary>
    private void ClipboardTurned(string said)
    {
        bool wasStaged = staged.IsPaste;
        if (staged.Restage())
        {
            Info(ShaperLocale.Get("toasts.getting_preview", ShaperLocale.Key("confirm"), ShaperLocale.Key("back")));
            return;
        }
        if (wasStaged)
        {
            // The new preview couldn't be asked for, and nothing stays staged.
            Toast(ShaperLocale.Get("toasts.no_server"));
            return;
        }
        bool rebuilt = false;
        if (panel is { } p) Safe(() => rebuilt = p.ClipboardTurned());
        if (!rebuilt && !string.IsNullOrWhiteSpace(said)) Info(said);
    }

    private void ApplyStaged()
    {
        // A turn is on its way: the staged paste still holds the old clipboard's plan, so Enter waits for the new preview.
        if (staged.IsPaste && ClipboardTurnPending)
        {
            Info(ShaperLocale.Get("toasts.preview_not_ready"));
            return;
        }
        uint id = staged.Apply();
        if (id == 0) Info(ShaperLocale.Get("toasts.preview_not_ready"));
        else modeRequests.Add(id);
    }

    private IShaperTool? ArmedTool() =>
        ShaperClickRouter.Armed(panel, features, (t, e) => Warn($"{t.Name} failed to say its tool", e));

    // s7-curve: the first feature's tool for the wand (curve points), else none (the wand sets corners).
    private IShaperTool? WandTool()
    {
        foreach (var f in features)
        {
            try
            {
                if (f.WandTool is { } t) return t;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Warn($"{f.GetType().Name} failed to say its wand tool", e);
            }
        }
        return null;
    }

    private ShaperToolClick? ToolClick() => ToolClick(KeyMods.None);

    private ShaperToolClick? ToolClick(KeyMods mods)
    {
        var click = CurrentTarget()?.ToToolClick(mods);
        if (click is { } c && ArmedTool() is { } armed && ActiveTargetSource() is PlanView.PlanViewClientFeature)
            return PlanView.SessionFallbackPlanActionSink.AdjustForBrush(armed, c, isBrushOverheadSafe: true);
        return click;
    }

    /// <summary>Esc: one layer per press (pending sample, running change, preview, tool, window, selection), each said in a short toast.
    /// With nothing left Shaper doesn't hold Esc back (ModeTick), so the game gets it and Shaper shows nothing; T leaves the mode.</summary>
    private void Escape()
    {
        var step = NextEscape(out _);
        if (step == EscapeStep.BackToTool)
        {
            // level-grass: back to the tool from before a sample ("Back to Raise").
            clicks.Stop();
            string? name = null;
            if (panel is { } back) Safe(() => name = back.BackFromSample());
            terrainSample.Slot.Clear(); // its "Paint · Clay" banner no longer says what is in hand
            Say(ShaperEscape.BackTo(name));
            return;
        }
        if (step == EscapeStep.StopChange)
        {
            string? id = null;
            if (panel is { } making) Safe(() => { id = making.Stoppable; making.StopChange(); });
            Say(ShaperEscape.Stopping(id));
            return;
        }
        // Nothing left: Shaper lets Esc go to the game on the next tick; a press before that still says something.
        Say(ShaperEscape.Done(step) ?? ShaperEscape.Nothing);
        switch (step)
        {
            case EscapeStep.CancelSample:
                terrainSample.Cancel(showToast: false);
                break;
            case EscapeStep.Disarm:
                clicks.Stop();
                if (panel?.ArmedTool is not null) Safe(panel.Disarm);
                else
                    foreach (var f in features)
                        if (f.ArmedTool is not null) Safe(f.Disarm);
                break;
            case EscapeStep.DropPreview:
                if (!staged.Drop()) Safe(panel!.Drop);
                break;
            case EscapeStep.ClosePanel: Safe(panel!.Toggle); break;
            case EscapeStep.ClearSelection: Mode("sel", new ShaperArgs().Set(ShaperArgs.PositionalKey(0), "clear")); break;
        }
    }

    /// <summary>Shift+wheel with the wand: grow or shrink the selection on every face.</summary>
    private void WandGrow(int cells)
    {
        if (selection.Selection is null) Toast(ShaperLocale.Get("toasts.select_first_corners"));
        else Mode("expand", new ShaperArgs().Set("cells", cells).Set("face", "all"));
    }

    private void Corner(string op)
    {
        var current = CurrentTarget();
        if (current is not { IsAvailable: true } a)
        {
            Toast(string.IsNullOrWhiteSpace(current?.UnavailableReason) ? ShaperLocale.Get("toasts.aim_first") : current!.UnavailableReason);
            return;
        }
        if (!replaceDrawn.Allows(selection)) return;
        cornerSent = true;
        Mode(op, new ShaperArgs().Set("pos", a.Cell));
    }
    private readonly ReplaceDrawnArea replaceDrawn;

    private void Mode(string op, ShaperArgs? args = null)
    {
        uint id = Send(op, args);
        if (id != 0) modeRequests.Add(id);
        else Toast(ShaperLocale.Get("toasts.no_server"));
    }

    // ---- the ground line ----

    private readonly AreaGroundWatch areaGround;

    internal void TickAreaGround() =>
        areaGround.Tick(selection.Selection, Connected && grant.CanUse && (ServerCan & ServerCan.AreaGround) != 0);

    /// <inheritdoc/>
    public AreaGroundData? GroundOfArea()
    {
        areaGround.Showing();
        return areaGround.Current is { } known && known.About(selection.Selection) ? known.Data : null;
    }

    // ---- drawing (render thread) ----

    /// <summary>Each frame: works out the aim point, draws the selection (with its corner pulses and new-area sweep) and what
    /// the tool in use shows at the aim (<see cref="KilnShaper.Preview.AimDrawer"/>): never a box on the aimed cell while a brush has the
    /// clicks, however it was armed.</summary>
    public void OnFrame(RenderFrameEvent e)
    {
        try { DrawFrame(e); }
        finally { groundRings.EndFrame(); } // also when nothing was drawn: Kiln would keep the last rings on screen
    }

    private void DrawFrame(RenderFrameEvent e)
    {
        playHudShown = e.PlayHudShown;
        if (e.PlayHudShown) Volatile.Write(ref playHudSeenAt, Environment.TickCount64);
        // Shaper's hint row (wand, mode, items): the play HUD only, and only while the player shows Shaper's line.
        if (e.PlayHudShown) DrawHud(e);
        if (!e.World.Ready)
        {
            SetTarget(null); // nothing is aimed at while the world can't be drawn: a click must not land on the last spot
            return;
        }
        bool wand = wandActive, active = modeOn || wand || brushActive;
        var g = grid;
        var s = selection;
        var eye = e.Camera.Position;
        bool showGrid = ShowBlockGrid;
        CellBox? gridOf = showGrid && s.Selection is { Shape: not SelectionShape.Curve } marked ? marked.Bounds : null;
        // The area, its corners and points and the next corner's ghost show in Shaper mode, and out of it only with the Shaper
        // Wand in hand; so do the tools' own targeting (brush, aimed and paste ghosts). The card, a game menu or no play HUD hide both.
        // The block grid also stays outside the mode, near the area and without its walls.
        var shown = Tools.SelectionDisplay.Frame(modeOn, wand, brushActive, panel?.IsOpen == true, panel?.CoversArea == true,
            e.MenuOpen, OverlayOpen(), e.PlayHudShown, gridOf is not null, gridOf is { } near && KilnShaper.Preview.BlockGrid.Near(eye, g, near));
        var style = shown.Area;
        SetTarget(active ? ReadTarget(g, e.Camera, e.PlayHudShown, e.Width, e.Height, e.Scale, e.Capturing, e.MenuOpen, e.Frame) : null);
        bool ownMarker = SourceDrawsOwnMarker(ActiveTargetSource()) || CurrentTarget()?.DrawsOwnMarker == true;
        long now = Environment.TickCount64;
        aimDrawer.Moments.Observe(s, now);
        if (ownMarker) return;
        if (shown.Grid && gridOf is { } box)
            KilnShaper.Preview.BlockGrid.Draw(e.World, g, box, eye, walls: style != Tools.SelectionStyle.Hidden, settings.Value.SnapToFace, ref areaGrid);
        if (style != Tools.SelectionStyle.Hidden) DrawSelection(e, g, s, style, now);
        if (!shown.Targeting) return;
        var tool = aimTool.State;
        aimDrawer.DrawWorld(e.World, new KilnShaper.Preview.AimFrame(now, g, CurrentTarget(), tool, s, aimSampling, ownMarker, aimStroke,
            Volatile.Read(ref lastDabAt), Volatile.Read(ref aimedRefusedAt), reasonText, Volatile.Read(ref reasonAt),
            tool.Kind == KilnShaper.Preview.AimToolKind.Brush ? hologram?.Ring : null, ShowArea: style != Tools.SelectionStyle.Hidden,
            ShowBlockGrid: showGrid, SnapToFace: settings.Value.SnapToFace, Eye: eye));
    }

    private void DrawSelection(RenderFrameEvent e, ShaperGrid g, ShaperSelectionState s, Tools.SelectionStyle style, long now)
    {
        bool bright = style == Tools.SelectionStyle.Bright;
        if (s.Selection is { Shape: SelectionShape.Curve } cw) DrawCurve(e, g, cw, s.Cells, style);
        else if (s.Selection is { } w)
        {
            var (min, max) = g.Corners(w.Bounds);
            var color = w.Shape == SelectionShape.Cuboid ? SelectionColor : ShapeBoundsColor;
            e.World.Box(min, max, Tools.SelectionDisplay.Tint(color, style), (bright ? 2 : 1.5f) + 1.5f * aimDrawer.SweepGlow(now));
            // A sphere, cylinder or outline shows its own shape inside the box of the cells it spans.
            if (w.Shape != SelectionShape.Cuboid)
                KilnShaper.Preview.AimDrawer.DrawShape(e.World, g, w, Tools.SelectionDisplay.Tint(SelectionColor, style), bright ? 2 : 1.5f);
            var top = new WorldPosition((min.X + max.X) / 2, max.Y, (min.Z + max.Z) / 2);
            if (bright && modeOn && panel?.IsOpen != true && hand?.WheelSide is { } side) // with the card open the wheel is the card's
            {
                var tip = aimDrawer.WheelSide(KilnShaper.Preview.WorldCanvas.Of(e), min, max, side);
                if (side == ShaperFace.Up) top = tip;
            }
            if (bright) e.World.Label(top, aimDrawer.AreaLabel(w.Bounds), LabelColor);
            // where the ground crosses its sides: over the box's edges, so it reads where it lies on one of them
            areaGround.Showing();
            if (areaGround.Current is { } known && known.About(w)) KilnShaper.Preview.GroundLine.Draw(e.World, g, w.Bounds, known.Line);
        }
        if (curveFeature?.Tool.Pending is { Count: > 1 } sweep) DrawSweep(e, g, sweep, now);
        var moments = aimDrawer.Moments;
        if (s.Pos1 is { } p1)
            e.World.Marker(g.CenterOf(p1), Tools.SelectionDisplay.Tint(Corner1Color, style), (bright ? 10 : 7) + aimDrawer.CornerPop(moments.Pos1At, now), MarkerShape.Diamond);
        if (s.Pos2 is { } p2)
            e.World.Marker(g.CenterOf(p2), Tools.SelectionDisplay.Tint(Corner2Color, style), (bright ? 10 : 7) + aimDrawer.CornerPop(moments.Pos2At, now), MarkerShape.Square);
        if (bright) aimDrawer.DrawMoments(e.World, g, s, now);
    }

    // s7-curve: a curve selection draws its path, its points (the first one green) and four rails along its edges; the drawing
    // is worked out once per selection.
    private void DrawCurve(RenderFrameEvent e, ShaperGrid g, SelectionWire w, long cells, Tools.SelectionStyle style)
    {
        var drawn = curveDrawn;
        if (drawn is not { } d || !ReferenceEquals(d.Wire, w) || d.Grid != g)
        {
            d = (w, g, CurveDisplay.Of(w, cells, g));
            curveDrawn = d;
        }
        bool bright = style == Tools.SelectionStyle.Bright;
        if (d.Display is not { } c)
        {
            var (min, max) = g.Corners(w.Bounds);
            e.World.Box(min, max, Tools.SelectionDisplay.Tint(ShapeBoundsColor, style), 1.5f);
            return;
        }
        var line = Tools.SelectionDisplay.Tint(SelectionColor, style);
        for (int i = 1; i < c.Line.Count; i++) e.World.Line(c.Line[i - 1], c.Line[i], line, bright ? 2.5f : 2);
        var rail = Tools.SelectionDisplay.Tint(ShapeBoundsColor, style);
        foreach (var r in c.Rails)
            for (int i = 1; i < r.Count; i++) e.World.Line(r[i - 1], r[i], rail, 1.5f);
        for (int i = 0; i < c.Points.Count; i++)
            e.World.Marker(c.Points[i], Tools.SelectionDisplay.Tint(i == 0 ? Corner1Color : CurvePointColor, style), bright ? 9 : 6,
                i == 0 ? MarkerShape.Diamond : MarkerShape.Circle);
        if (bright) e.World.Label(c.Top, c.Label, LabelColor);
    }

    // s7-curve: the path a held sweep has recorded so far.
    private static void DrawSweep(RenderFrameEvent e, ShaperGrid g, IReadOnlyList<CellPos> sweep, long now)
    {
        int stride = Math.Max(1, sweep.Count / CurveDisplay.MaxSegments);
        var last = g.CenterOf(sweep[0]);
        for (int i = stride; ; i += stride)
        {
            int j = Math.Min(i, sweep.Count - 1);
            var next = g.CenterOf(sweep[j]);
            e.World.Line(last, next, AimColor, 2);
            last = next;
            if (j == sweep.Count - 1) break;
        }
        // ui-target: the sweep's head breathes, so the player sees where the path is being drawn now.
        e.World.Marker(last, AimColor, 6 + 2 * ShaperUiMotion.Breathe(now, 600), MarkerShape.Circle);
    }

    /// <summary>The aim dot would lie on the open ring's middle, where the ring says what a pick does.</summary>
    internal bool AimDotShown => panel?.PickerOpen != true;

    /// <summary>The play HUD (render thread): the hint row and, in Shaper mode, the badge at the top centre and the ember ring
    /// on the crosshair (unless the active target source draws its own marker), all only with ShowHud on; Shaper's toast always
    /// and the sampled terrain swatch banner whenever a material was sampled.</summary>
    private void DrawHud(RenderFrameEvent e)
    {
        float u = ShaperHints.Scale(e.Width, e.Height);
        bool show = settings.Value.ShowHud;
        if (show) Hints.Draw(e.PlayHud, e.Width, e.Height, u);
        if (show && modeOn)
        {
            if (!SourceDrawsOwnMarker(ActiveTargetSource()) && CurrentTarget()?.DrawsOwnMarker != true)
            {
                ShaperModeHud.DrawBadge(e.PlayHud, e.Width, u, badgeTool, modeLeaveText, modIcon is { } icon ? ModIcons.Image(icon) : null);
                if (AimDotShown) aimDrawer.DrawCrosshair(e.PlayHud, e.Width, e.Height, u, CurrentTarget(), Environment.TickCount64,
                    Volatile.Read(ref lastPressAt), Volatile.Read(ref lastClickRefusedAt));
            }
        }
        var toast = ShaperToasts.Slot.At(Environment.TickCount64, covered: ShaperModeHud.UnderRing(panel?.PickerOpen == true));
        if (toast is { } t) ShaperModeHud.DrawToast(e.PlayHud, e.Width, u, t.Text, t.Alpha, t.Refusal);
        // In Shaper mode the strip shows the material and the toast says how to go back.
        if (!modeOn && brushActive && terrainSample.Slot.At(Clock()) is { } sampled)
        {
            UiImage? swatchIcon = !sampled.Notice.Icon.IsNone && Ui.Available ? Ui.ItemImage(sampled.Notice.Icon) : null;
            TerrainSampleHud.DrawSampleBanner(e.PlayHud, e.Width, u, sampled.Notice, sampled.Alpha, swatchIcon, toastShowing: toast is not null);
        }
    }

    private static readonly Color SelectionColor = new(120, 200, 255, 230), ShapeBoundsColor = new(120, 200, 255, 120),
        LabelColor = Color.White, Corner1Color = new(110, 220, 120), Corner2Color = new(90, 160, 255), AimColor = new(255, 230, 120, 200),
        CurvePointColor = new(200, 230, 255);

    private sealed record AimSnapshot(CellPos Cell, bool InAir, AimRay? Ray)
    {
        internal ShaperTarget? Source { get; init; }
    }

    // ---- the Shaper Brush (s3-brush) ----

    /// <summary>A forwarded <c>//brush</c> (or the card's button): Shaper Brush <paramref name="number"/> dabs with it now, and
    /// the settings file keeps it.</summary>
    public void UseBrush(int number, Ops.BrushPreset preset) => GameClient.Post(() =>
    {
        // HeldBrush is written on the client's tick thread only (s5-holo reads it there).
        brush?.Use(preset, number);
        SaveBrush(number, preset);
    });

    int IShaperSession.BrushInHand => brushInHand;

    /// <summary>Keeps brush <paramref name="number"/>'s <paramref name="preset"/> in the client settings file. Called on the
    /// game's main thread (the client tick's brush sync, Client.Post work), but <c>ConfigFile.TrySet</c> is tick-thread only:
    /// the write goes to Kiln's tick thread (hotfix-101: at world load it threw five ticks in a row and Kiln dropped the
    /// whole client tick).</summary>
    internal void SaveBrush(int number, Ops.BrushPreset preset)
    {
        PostToTick(() =>
        {
            string key = number == 1 ? BrushSettingKey : BrushesSettingKey;
            string old = number == 1 ? settings.Value.Brush : settings.Value.Brushes;
            string text = number == 1 ? preset.Text : Ops.BrushPreset.WithNumber(old, number, preset);
            if (old == text) return;
            if (!settings.TrySet(key, text, out string? error)) context?.Log.Debug($"Kiln Shaper: the brush settings weren't saved: {error}");
        });
    }

    /// <summary>The settings file's key for <see cref="ShaperClientSettings.Brush"/>.</summary>
    internal const string BrushSettingKey = "brush";

    /// <summary>The settings file's key for <see cref="ShaperClientSettings.Brushes"/>.</summary>
    internal const string BrushesSettingKey = "brushes";

    // ---- helpers ----

    private void Toast(string text)
    {
        if (!string.IsNullOrWhiteSpace(text)) Alert(text);
    }

    private void Info(string text) => Say(text);

    private void Safe(Action a)
    {
        try { a(); }
        catch (Exception e) when (e is not OutOfMemoryException) { Warn("the panel failed", e); }
    }

    private void Warn(string what, Exception e)
    {
        string line = $"Kiln Shaper: {what}: {e.Message}";
        if (WarnLine is { } warn) warn(line);
        else context?.Log.Warn(line);
    }

    private readonly Func<int> textSizeSource;

    public void Dispose()
    {
        GameClient.Tick -= OnTick;
        ShaperTextScale.Forget(textSizeSource);
        SetMode(false);
        Hints.Clear();
        wand?.Dispose();
        wand = null;
        curveFeature = null;
        areaFeature = null;
        curveDrawn = null;
        wandActive = false;
        brush?.Dispose();
        brush = null;
        hands = null;
        brushActive = false;
        Tools.HeldBrush.Reset();
        PlanView.PlanViewClientBridge.Detach(this);
        // A new list first: the render thread may still be going through this one, and Stop empties it.
        var stopping = features;
        features = [];
        ShaperFeatures.Stop(stopping, (t, e) => Warn($"{t.Name} failed to stop", e));
        try { panel?.Dispose(); }
        catch (Exception e) when (e is not OutOfMemoryException) { Warn("the panel failed to close", e); }
        panel = null;
        groundRings.Dispose();
        Shortcuts.Dispose();
        modeKey?.Dispose();
        modeKey = null;
    }

    private sealed class ShaperClientPlanSink(ShaperClient client) : PlanView.IPlanActionSink
    {
        // side-panel: the side panel in use (its key) holds the pointer as a card does, so Plan View waits for it too
        public bool PanelOpen => client.panel?.IsOpen == true || client.panel?.PickerOpen == true || client.panel is Panel.ShaperPanel { SideFocus: true };

        public bool HasPendingEscapeLayer =>
            client.NextEscape(out _) is EscapeStep.CancelSample or EscapeStep.StopChange or EscapeStep.BackToTool or EscapeStep.Disarm or EscapeStep.DropPreview or EscapeStep.ClosePanel;

        public bool DrivesOwnHeldRepeat => true;

        public bool OnPreview => client.hand is { Aim: HandAim.OnPreview };

        public ShaperFace? WheelSide => client.hand?.WheelSide;

        public IShaperTool? ArmedTool => client.ArmedTool();

        public string ModeKeyLabel => client.modeKeyText;

        public void PrimaryPress(ShaperToolClick? click, KeyMods mods, bool isBrushOverheadSafe)
        {
            if (!client.modeOn || client.modeSuspended || client.terrainSample.BlocksPaint) return;
            if (client.terrainSample.Pending) client.terrainSample.Cancel(showToast: false);
            var armed = client.ArmedTool();
            if (click is null && armed is not null &&
                client.CurrentTarget() is { IsAvailable: false, UnavailableReason.Length: > 0 } unavailable)
            {
                client.clicks.Release(VkLeft);
                client.Toast(unavailable.UnavailableReason);
                return;
            }
            var effective = click is { } c && armed is not null
                ? PlanView.SessionFallbackPlanActionSink.AdjustForBrush(armed, c, isBrushOverheadSafe)
                : click;
            client.clicks.Press(VkLeft, effective, client.Clock(), client.grant.StrokesPerSecond);
        }

        public void PrimaryRepeat(ShaperToolClick? click) { }

        public void PrimaryRelease() => client.clicks.Release(VkLeft);

        public void SecondaryPress(ShaperToolClick? click, KeyMods mods)
        {
            if (!client.modeOn || client.modeSuspended) return;
            if (client.terrainSample.Pending) client.terrainSample.Cancel(showToast: false);
            if (click is null && client.ArmedTool() is not null &&
                client.CurrentTarget() is { IsAvailable: false, UnavailableReason.Length: > 0 } unavailable)
            {
                client.Toast(unavailable.UnavailableReason);
                return;
            }
            client.clicks.Press(VkRight, click, client.Clock(), client.grant.StrokesPerSecond);
        }

        public void SampleKeyDown(bool repeat) =>
            client.terrainSample.KeyDown(forHeldBrush: !client.modeOn && client.brush?.Active == true, repeat);

        public void SampleKeyUp() => client.terrainSample.KeyUp();

        public bool HandleShortcut(string actionId, KeyMods mods)
        {
            if (!client.modeOn || client.modeSuspended) return false;
            switch (actionId)
            {
                case "back": client.Escape(); return true;
                case "tools":
                    client.terrainSample.Invalidate();
                    if (client.panel is { } tabPanel) client.Safe(tabPanel.TabDown);
                    return true;
                case "settings":
                    client.terrainSample.Invalidate();
                    if (client.panel is { } settingsPanel) client.Safe(settingsPanel.OpenToolSettings);
                    return true;
                case "confirm":
                    if (client.staged.HasPreview) client.ApplyStaged();
                    else if (client.panel is { IsOpen: false }) client.Safe(client.panel.Apply);
                    return true;
                case "clear": client.Hotkey(ShaperHotkeys.Map(ShaperInput.Delete, mods)); return true;
                case "rotate": client.Hotkey(ShaperHotkeys.Map(ShaperInput.R, mods)); return true;
                case "mirror": client.Hotkey(ShaperHotkeys.Map(ShaperInput.M, mods)); return true;
                case "undo": client.Hotkey(ShaperHotkeys.Map(ShaperInput.Z, KeyMods.Ctrl)); return true;
                case "redo": client.Hotkey(ShaperHotkeys.Map(ShaperInput.Y, KeyMods.Ctrl)); return true;
                case "copy": client.Hotkey(ShaperHotkeys.Map(ShaperInput.C, KeyMods.Ctrl)); return true;
                case "cut": client.Hotkey(ShaperHotkeys.Map(ShaperInput.X, KeyMods.Ctrl)); return true;
                case "paste": client.Hotkey(ShaperHotkeys.Map(ShaperInput.V, KeyMods.Ctrl)); return true;
                default: return false;
            }
        }

        public bool HandleToolWheel(int delta, KeyMods mods, bool heightHeld)
        {
            if (!client.modeOn || client.modeSuspended) return false;
            client.Wheel(new ToolInputWheel(delta, Horizontal: false, mods), heightHeld);
            return true;
        }

        public void ExitShaperMode() => client.SwitchMode(false);
    }
}
