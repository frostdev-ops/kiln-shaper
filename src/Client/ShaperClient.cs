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

    void Request(ShaperRequest request);

    void Cancel(uint id);
}

/// <summary>Kiln Shaper's client half: Shaper mode (the key, K1 tool input, clicks and the wheel), the aim point, the
/// selection's wireframe and size label, the HUD line, and <see cref="IShaperSession"/> for the panel and the lanes'
/// client features. It never writes the world: every action is a request. Client main thread, except
/// <see cref="OnFrame"/> (render thread, reads snapshots only).</summary>
internal sealed class ShaperClient : IShaperSession, IDisposable
{
    /// <summary>The mode key's id on Kiln's Keys page.</summary>
    public const string ModeKeyId = "kiln-shaper.mode";

    private const uint VkLeft = ShaperInput.Left, VkRight = ShaperInput.Right, VkTab = ShaperInput.Tab, VkEnter = ShaperInput.Enter,
        VkEscape = ShaperInput.Escape, VkDelete = ShaperInput.Delete, VkQ = ShaperInput.Q, VkR = ShaperInput.R, VkM = ShaperInput.M, VkC = ShaperInput.C,
        VkV = ShaperInput.V, VkX = ShaperInput.X, VkY = ShaperInput.Y, VkZ = ShaperInput.Z;

    private readonly ModContext context;
    private readonly IShaperTransport transport;
    private readonly ModConfig<ShaperClientSettings> settings;
    private readonly PreviewAssembler previews = new();
    private readonly HashSet<uint> modeRequests = [];
    private List<IShaperClientFeature> features = [];
    private IShaperPanel? panel;
    private KeyBinding? modeKey;
    private ToolInputSession? input;
    private Tools.WandController? wand;
    private HudLine? hud;
    private uint nextId;
    private uint helloSession = uint.MaxValue;
    private bool temporarySet;
    private bool pointerYielded;
    private volatile bool modeOn;
    private volatile bool wandActive, playHudShown;
    private volatile AimSnapshot? aim;
    private volatile ShaperSelectionState selection = Empty;
    private volatile ShaperGrant grant = ShaperGrant.None;
    private ShaperGrid grid = ShaperGrid.Default;
    private double airDistance;
    private readonly ShaperClickRouter clicks;
    private readonly HotkeyStager staged;
    private readonly HashSet<uint> toastResults = [];

    private static readonly ShaperSelectionState Empty = new(0, null, null, null, 0);

    public ShaperClient(ModContext context, IShaperTransport transport, ModConfig<ShaperClientSettings> settings)
    {
        this.context = context;
        this.transport = transport;
        this.settings = settings;
        airDistance = settings.Value.AirDistance;
        clicks = new ShaperClickRouter(ArmedTool, Corner, Toast);
        staged = new HotkeyStager((op, args, flags, sel, seed) => Send(op, args, flags, sel, seed));
    }

    // ---- IShaperSession ----

    public bool Connected { get; private set; }

    public ShaperGrant Grant => grant;

    public ShaperSelectionState Selection => selection;

    public bool Temporary { get; set; }

    /// <summary>Whether Shaper mode is on.</summary>
    public bool ModeOn => modeOn;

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
        transport.Request(new ShaperRequest(id, op, selection, args ?? new ShaperArgs(), flags, seed));
        return id;
    }

    public void Cancel(uint id) => transport.Cancel(id);

    // ---- lifecycle ----

    public void Start()
    {
        modeKey = KeyBindings.Register(ModeKeyId, "T", ToggleMode, "Shaper mode: select and shape the world", "Kiln Shaper");
        panel = MakePanel();
        try
        {
            panel?.SetLibraryDirectory(Path.Combine(Config.Directory, "kiln-shaper", "schematics"));
            panel?.Start();
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Warn("the panel failed to start", e); }
        features = ShaperFeatures.StartClient(context, this, () => modeOn, (t, e) => Warn($"{t.Name} failed to start", e));
        wand = new Tools.WandController(Tools.WandHeld.Create(), () => Connected && grant.CanUse && !modeOn, Corner, WandGrow,
            () => Tools.WandInput.HudLine(selection), () => settings.Value.ShowHud, m => context.Log.Debug(m));
        GameClient.Tick += OnTick;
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

    private void OnTick(in TickInfo tick)
    {
        // A new world (or none): forget the old session's answers; say hello again when there is a server to reach.
        uint session = GameClient.ClientWorldSession;
        if (!GameClient.InGame || session != helloSession)
        {
            if (Connected && (!GameClient.InGame || session != helloSession)) Reset();
            if (GameClient.InGame && transport.CanSend && !GameClient.LocalPlayer.IsNone)
            {
                helloSession = session;
                transport.Hello(new ShaperHello(ShaperProtocol.Version, context.Info.Version));
            }
        }
        try { panel?.Tick(); }
        catch (Exception e) when (e is not OutOfMemoryException) { Warn("the panel failed", e); }
        // s1-tools: the Shaper Wand in the hand (no mode needed) takes the clicks while Shaper mode is off.
        wand?.Tick();
        wandActive = wand?.Held == true;
        // A feature that needs the mouse (props' hammer) gets it: Shaper mode takes its input again without the buttons.
        bool yield = ShaperInput.Yielding(features);
        if (modeOn && input is not null && yield != pointerYielded) BeginInput();
        // A held brush repeats at its rate (capped by the player's strokes per second).
        if (clicks.Holding)
            clicks.Tick(Environment.TickCount64, modeOn && !pointerYielded && input?.IsDown(VkLeft) == true, ToolClick);
    }

    /// <summary>The channel reached the server (a joined client): say hello.</summary>
    public void OnReady()
    {
        helloSession = GameClient.ClientWorldSession;
        transport.Hello(new ShaperHello(ShaperProtocol.Version, context.Info.Version));
    }

    private void Reset()
    {
        Connected = false;
        SetMode(false);
        wandActive = false;
        grant = ShaperGrant.None;
        selection = Empty;
        temporarySet = false;
        previews.Clear();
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
        Connected = true;
        grant = w.Grant;
        if (w.CellSize > 0) grid = new ShaperGrid(w.CellSize, w.Origin);
        if (!temporarySet)
        {
            Temporary = w.Grant.TemporaryDefault;
            temporarySet = true;
        }
        if (!w.Grant.CanUse) SetMode(false);
        GrantChanged?.Invoke(w.Grant);
    }

    public void OnSelection(ShaperSelectionState s)
    {
        if (s.Revision < selection.Revision && selection.Revision - s.Revision < 1_000_000) return;
        // A new selection drops a staged hotkey preview (it was for the old area).
        if (s.Revision != selection.Revision) staged.Drop();
        selection = s;
        SelectionChanged?.Invoke(s);
    }

    public void OnProgress(ShaperProgress p) => Progress?.Invoke(p);

    public void OnResult(ShaperResult r)
    {
        modeRequests.Remove(r.Id);
        switch (r.Data.Get(WandOperation.ModeKey))
        {
            case "on": SetMode(true); break;
            case "off": SetMode(false); break;
        }
        if (toastResults.Remove(r.Id)) Info(r.Text);
        bool wasWaiting = staged.HasPreview && !staged.Ready;
        staged.Answer(r.Id, r.Ok, r.Data);
        if (wasWaiting && staged.Ready) Info(r.Text + " Enter makes the change; Esc drops it.");
        if (r.Ok && ClientCommand.IsForward(r.Data, out var op, out var args) &&
            !ShaperFeatures.OfferCommand(features, op, args, (t, e) => Warn($"{t.Name} failed to run {op}", e)))
            Toast("Your game can't do that here: the part of Kiln Shaper that does it is missing.");
        Result?.Invoke(r);
    }

    public void OnRefusal(ShaperRefusal r)
    {
        // Refusals of what Shaper mode itself asked (clicks, keys) show as a toast; the panel shows its own.
        toastResults.Remove(r.Id);
        bool wasStaged = staged.HasPreview;
        staged.Answer(r.Id, false);
        if (modeRequests.Remove(r.Id) || (wasStaged && !staged.HasPreview)) Toast(r.Text);
        Refusal?.Invoke(r);
    }

    public void OnPreview(ShaperPreviewPage page)
    {
        var done = previews.Add(page, out var error);
        if (error is not null) context.Log.Debug($"Kiln Shaper: {error}");
        if (done is not null) Preview?.Invoke(done);
    }

    // ---- Shaper mode ----

    private void ToggleMode() => SetMode(!modeOn);

    /// <summary>Turns Shaper mode on or off.</summary>
    public void SetMode(bool on)
    {
        if (on == modeOn) return;
        if (on)
        {
            if (!Connected)
            {
                Toast("Kiln Shaper isn't on this server, or it hasn't answered yet.");
                return;
            }
            if (!grant.CanUse)
            {
                Toast(grant.Text);
                return;
            }
            modeOn = true;
            wand?.Stop();
            BeginInput();
            if (settings.Value.ShowHud)
            {
                hud = Hud.Show("kiln-shaper.hud", HudText, HudAnchor.BottomCenter);
                hud.PlayHudOnly = true;
            }
        }
        else
        {
            modeOn = false;
            clicks.Stop();
            input?.Dispose();
            input = null;
            hud?.Dispose();
            hud = null;
            aim = null;
        }
        if (panel is { } p) Safe(() => p.ModeChanged(modeOn));
    }

    private void BeginInput()
    {
        input?.Dispose();
        input = null;
        if (!ToolInput.Available)
        {
            Toast("Shaper mode needs a newer Kiln for clicks; /sh commands still work.");
            return;
        }
        pointerYielded = ShaperInput.Yielding(features);
        var session = ToolInput.Begin(ShaperInput.Options(pointerYielded, ToolInput.HotbarAvailable, OnKey, OnWheel,
            _ => GameClient.Post(() => { if (input is { Active: false }) SetMode(false); })));
        if (!session.Ok)
        {
            Toast($"Shaper mode couldn't take the mouse: {session.Reason}");
            modeOn = false;
            hud?.Dispose();
            hud = null;
            return;
        }
        input = session;
    }

    private void OnKey(KeyPress k)
    {
        if (!k.Down)
        {
            if (k.Code is VkLeft or VkRight) GameClient.Post(() => clicks.Release(k.Code));
            // The hold-Tab ring picks on the release (the press was owned, so its release comes here).
            else if (k.Code == VkTab) GameClient.Post(() => { if (panel is { } p) Safe(p.TabUp); });
            return;
        }
        if (k.Repeat || k.Captured) return;
        GameClient.Post(() => Key(k));
    }

    private void Key(KeyPress k)
    {
        if (!modeOn) return;
        switch (k.Code)
        {
            case VkLeft or VkRight: clicks.Press(k.Code, ToolClick(k.Mods), Environment.TickCount64, grant.StrokesPerSecond); break;
            case VkEscape: Escape(); break;
            case VkTab: if (panel is { IsOpen: false }) Safe(panel.TabDown); break;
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
        GameClient.Post(() => Wheel(w));
    }

    private void Wheel(ToolInputWheel w)
    {
        if (!modeOn) return;
        bool shift = (w.Mods & KeyMods.Shift) != 0, ctrl = (w.Mods & KeyMods.Ctrl) != 0;
        bool q = input?.IsDown(VkQ) == true;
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
        }
        if (route == WheelRoute.OwnVertical)
        {
            // Q+wheel: lift or lower the selection.
            if (selection.Selection is not null)
                Mode("shift", new ShaperArgs().Set("cells", Math.Abs(w.Delta)).Set("face", w.Delta > 0 ? "up" : "down"));
            return;
        }
        var a = aim;
        if (shift)
        {
            if (selection.Selection is not null)
                Mode("expand", new ShaperArgs().Set("cells", w.Delta).Set("face", "all"));
            return;
        }
        if (a is { InAir: true } || selection.Selection is null)
        {
            airDistance = ShaperAim.Wheel(airDistance, w.Delta);
            return;
        }
        // With a selection: push or pull the face the camera looks at.
        var f = Render.CameraAvailable ? Render.Camera.Forward : Vector3.UnitZ;
        var face = ShaperFaces.FromDirection(f.X, f.Y, f.Z);
        Mode("expand", new ShaperArgs().Set("cells", w.Delta).Set("face", ShaperText.Face(face)));
    }

    /// <summary>A hotkey: world changes are staged as a preview (Enter applies), the rest go at once.</summary>
    private void Hotkey(Hotkey key)
    {
        switch (key.Kind)
        {
            case HotkeyKind.Immediate:
                uint id = Send(key.Op, key.Args());
                if (id == 0)
                {
                    Toast("The server can't be reached.");
                    return;
                }
                modeRequests.Add(id);
                if (key.ToastResult) toastResults.Add(id);
                break;
            case HotkeyKind.Stage:
                if (selection.Selection is null && key.Op != "paste")
                {
                    Toast("Select an area first.");
                    return;
                }
                long seed = Random.Shared.NextInt64();
                if (!ShaperHotkeys.Stage(key, selection.Selection, Temporary, seed, Panel.ShaperPanelStaging.TryStage, staged, out bool viaPanel))
                    Toast("The server can't be reached.");
                else if (!viaPanel) Info("Getting a preview... Enter makes the change, Esc drops it.");
                break;
        }
    }

    private void ApplyStaged()
    {
        uint id = staged.Apply();
        if (id == 0) Info("The preview isn't ready yet.");
        else modeRequests.Add(id);
    }

    private IShaperTool? ArmedTool() =>
        ShaperClickRouter.Armed(panel, features, (t, e) => Warn($"{t.Name} failed to say its tool", e));

    private ShaperToolClick? ToolClick() => ToolClick(KeyMods.None);

    private ShaperToolClick? ToolClick(KeyMods mods) => aim is { } a ? new ShaperToolClick(a.Cell, a.InAir, mods, false) : null;

    /// <summary>Esc: one layer per press (tool, preview, window, selection, mode).</summary>
    private void Escape()
    {
        var tool = ArmedTool();
        bool preview = staged.HasPreview, open = false;
        try
        {
            preview |= panel?.HasPreview == true;
            open = panel?.IsOpen == true;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Warn("the panel failed", e);
        }
        var s = selection;
        switch (ShaperClickRouter.Escape(tool is not null, preview, open, s.Selection is not null || s.Pos1 is not null || s.Pos2 is not null))
        {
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
            default: SetMode(false); break;
        }
    }

    /// <summary>Shift+wheel with the wand: grow or shrink the selection on every face.</summary>
    private void WandGrow(int cells)
    {
        if (selection.Selection is null) Toast("Select an area first: left click and right click set the corners.");
        else Mode("expand", new ShaperArgs().Set("cells", cells).Set("face", "all"));
    }

    private void Corner(string op)
    {
        if (aim is not { } a)
        {
            Toast("Aim at a spot first.");
            return;
        }
        Mode(op, new ShaperArgs().Set("pos", a.Cell));
    }

    private void Mode(string op, ShaperArgs? args = null)
    {
        uint id = Send(op, args);
        if (id != 0) modeRequests.Add(id);
        else Toast("The server can't be reached.");
    }

    // ---- drawing (render thread) ----

    /// <summary>Each frame: works out the aim point, draws the selection and the aim cell.</summary>
    public void OnFrame(RenderFrameEvent e)
    {
        playHudShown = e.PlayHudShown;
        if (!e.World.Ready) return;
        bool wand = wandActive, active = modeOn || wand;
        // s1-tools: the outline stays (dimmer) after leaving the mode, while the player's setting says so.
        var style = Tools.SelectionDisplay.For(modeOn, wand, settings.Value.KeepSelectionShown, e.PlayHudShown);
        if (!active) aim = null;
        if (style == Tools.SelectionStyle.Hidden) return;
        var g = grid;
        if (active) aim = ReadAim(g, e.Camera);
        var s = selection;
        bool bright = style == Tools.SelectionStyle.Bright;
        if (s.Selection is { } w)
        {
            var (min, max) = g.Corners(w.Bounds);
            var color = w.Shape == SelectionShape.Cuboid ? SelectionColor : ShapeBoundsColor;
            e.World.Box(min, max, Tools.SelectionDisplay.Tint(color, style), bright ? 2 : 1.5f);
            var top = new WorldPosition((min.X + max.X) / 2, max.Y, (min.Z + max.Z) / 2);
            if (bright) e.World.Label(top, Tools.SelectionDisplay.Label(w.Bounds), LabelColor);
        }
        if (s.Pos1 is { } p1) e.World.Marker(g.CenterOf(p1), Tools.SelectionDisplay.Tint(Corner1Color, style), bright ? 10 : 7, MarkerShape.Diamond);
        if (s.Pos2 is { } p2) e.World.Marker(g.CenterOf(p2), Tools.SelectionDisplay.Tint(Corner2Color, style), bright ? 10 : 7, MarkerShape.Square);
        if (aim is { } a) e.World.Box(g.CornerOf(a.Cell), g.CornerOf(new CellPos(a.Cell.X + 1, a.Cell.Y + 1, a.Cell.Z + 1)), AimColor, 1.5f);
    }

    private AimSnapshot? ReadAim(ShaperGrid g, RenderCamera camera)
    {
        if (Crosshair.Available && Crosshair.TryGet(out var hit) && hit.IsHit && hit.Position is { } p)
            return new AimSnapshot(ShaperAim.HitCell(g, p, hit.Normal, settings.Value.SnapToFace), false);
        if (!camera.Valid) return null;
        return new AimSnapshot(g.CellOf(ShaperAim.AirPoint(camera.Position, camera.Forward, airDistance)), true);
    }

    private string HudText()
    {
        string? tool = null;
        try
        {
            if (ArmedTool() is { } t) tool = $"{t.Name}: {t.ClickHint}";
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            tool = null;
        }
        return ShaperHud.Line(selection, Temporary, Connected, grant.CanUse, grid, aim is { InAir: true } ? airDistance : null, tool);
    }

    private static readonly Color SelectionColor = new(120, 200, 255, 230), ShapeBoundsColor = new(120, 200, 255, 120),
        LabelColor = Color.White, Corner1Color = new(110, 220, 120), Corner2Color = new(90, 160, 255), AimColor = new(255, 230, 120, 200);

    private sealed record AimSnapshot(CellPos Cell, bool InAir);

    // ---- helpers ----

    private void Toast(string text)
    {
        if (!string.IsNullOrWhiteSpace(text)) Hud.Toast(text, ToastKind.Warning);
    }

    private static void Info(string text)
    {
        if (!string.IsNullOrWhiteSpace(text)) Hud.Toast(text, ToastKind.Info);
    }

    private void Safe(Action a)
    {
        try { a(); }
        catch (Exception e) when (e is not OutOfMemoryException) { Warn("the panel failed", e); }
    }

    private void Warn(string what, Exception e) => context.Log.Warn($"Kiln Shaper: {what}: {e.Message}");

    public void Dispose()
    {
        GameClient.Tick -= OnTick;
        SetMode(false);
        wand?.Dispose();
        wand = null;
        wandActive = false;
        ShaperFeatures.Stop(features, (t, e) => Warn($"{t.Name} failed to stop", e));
        try { panel?.Dispose(); }
        catch (Exception e) when (e is not OutOfMemoryException) { Warn("the panel failed to close", e); }
        panel = null;
        modeKey?.Dispose();
        modeKey = null;
    }
}
