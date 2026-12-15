using System.Numerics;
using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Ops;
using KilnShaper.Protocol;

namespace KilnShaper.PlanView;

/// <summary>Result of inspecting one mouse button transition through <see cref="PlanButtonGuard"/>.</summary>
public enum PlanButtonEvent
{
    /// <summary>Nothing to dispatch (up, blocked until release, or suppressed).</summary>
    None,
    /// <summary>Fresh press over the unobstructed world viewport: start a world action.</summary>
    WorldPress,
    /// <summary>Continued hold from an accepted world press over the unobstructed world viewport.</summary>
    WorldHeld,
    /// <summary>Release of an accepted world press.</summary>
    WorldRelease,
    /// <summary>Press landed on UI chrome or outside the viewport: suppressed and blocked until release.</summary>
    SuppressedUi,
}

/// <summary>Prevents UI clicks, panel-close clicks, focus transitions and stale held buttons from ever leaking into
/// world edits. Any button held across enter, suspend, resume, focus loss, panel close or UI press stays blocked until
/// a full release (button up) is observed.</summary>
public sealed class PlanButtonGuard
{
    public const int Left = 0, Right = 1, Middle = 2;

    private readonly bool[] blockedUntilRelease = new bool[3];
    private readonly bool[] worldHeld = new bool[3];

    /// <summary>True when button <paramref name="index"/> is currently in an accepted world hold.</summary>
    public bool IsWorldHeld(int index) => index is >= 0 and < 3 && worldHeld[index];

    /// <summary>True when button <paramref name="index"/> is latched blocked until physical release.</summary>
    public bool IsBlocked(int index) => index is >= 0 and < 3 && blockedUntilRelease[index];

    /// <summary>Blocks all mouse buttons until each one is physically released (used on enter, suspend, resume,
    /// focus transition, menu/panel close and teardown).</summary>
    public void BlockAllUntilRelease()
    {
        for (int i = 0; i < 3; i++)
        {
            blockedUntilRelease[i] = true;
            worldHeld[i] = false;
        }
    }

    /// <summary>Blocks one specific button until released (e.g. after clicking a toolbar chip).</summary>
    public void BlockUntilRelease(int index)
    {
        if (index is < 0 or >= 3) return;
        blockedUntilRelease[index] = true;
        worldHeld[index] = false;
    }

    /// <summary>Processes a button sample on the frame/tick. <paramref name="blockedContext"/> is true when the cursor
    /// is over UI chrome, outside the viewport, suspended, or otherwise ineligible for world edits.</summary>
    public PlanButtonEvent Observe(int index, bool isDown, bool blockedContext)
    {
        if (index is < 0 or >= 3) return PlanButtonEvent.None;
        if (!isDown)
        {
            blockedUntilRelease[index] = false;
            if (worldHeld[index])
            {
                worldHeld[index] = false;
                return PlanButtonEvent.WorldRelease;
            }
            return PlanButtonEvent.None;
        }

        if (blockedUntilRelease[index])
            return PlanButtonEvent.None;

        if (worldHeld[index])
        {
            if (blockedContext)
            {
                // Dragged onto UI or entered a blocked state: end the world hold cleanly and block until released.
                worldHeld[index] = false;
                blockedUntilRelease[index] = true;
                return PlanButtonEvent.WorldRelease;
            }
            return PlanButtonEvent.WorldHeld;
        }

        if (blockedContext)
        {
            blockedUntilRelease[index] = true;
            return PlanButtonEvent.SuppressedUi;
        }

        worldHeld[index] = true;
        return PlanButtonEvent.WorldPress;
    }
}

/// <summary>Snapshot of client environment state governing Plan View activation, suspend and teardown.</summary>
public readonly record struct PlanEnvironmentSnapshot(
    bool InGame,
    uint ClientWorldSession,
    uint ServerWorldSession,
    bool PlayerAlive,
    WorldPosition? PlayerPosition,
    RenderCamera PlayCamera,
    ScreenKind Screen,
    bool PopupOpen,
    bool KilnMenuOpen,
    bool OpenKilnScreens,
    bool WindowFocused,
    bool TextInputActive,
    bool ShaperPanelOpen,
    IReadOnlyList<PlanRect>? ExtraBlockedRects = null)
{
    /// <summary>True when a menu, chat, popup, Kiln menu/screen, text input or focus loss requires Plan View to suspend.</summary>
    public bool ShouldSuspend =>
        Screen != ScreenKind.InGame ||
        PopupOpen ||
        KilnMenuOpen ||
        OpenKilnScreens ||
        !WindowFocused ||
        TextInputActive;

    /// <summary>True when the world or player state requires Plan View to tear down completely.</summary>
    public bool ShouldTeardown => !InGame || ClientWorldSession == 0 || !PlayerAlive;
}

/// <summary>Reads environment state (screen, focus, world sessions, player position/alive). Replaced by a fake in tests.</summary>
public interface IPlanEnvironment
{
    PlanEnvironmentSnapshot Read();
}

/// <summary>Production <see cref="IPlanEnvironment"/> reading Kiln's client, UI and player services.</summary>
[ClientOnly]
internal sealed class KilnPlanEnvironment : IPlanEnvironment
{
    private readonly Func<bool> readFocus;
    private readonly Func<bool> readPanelOpen;

    public KilnPlanEnvironment(Func<bool> readFocus, Func<bool> readPanelOpen)
    {
        this.readFocus = readFocus;
        this.readPanelOpen = readPanelOpen;
    }

    public PlanEnvironmentSnapshot Read()
    {
        bool inGame = Kiln.Client.InGame;
        uint clientSess = Kiln.Client.ClientWorldSession;
        uint serverSess = Kiln.Client.IsHosting ? Kiln.Client.ServerWorldSession : 0;
        var local = Kiln.Client.LocalPlayer;

        bool alive = true;
        WorldPosition? playerPos = null;
        if (inGame && !local.IsNone)
        {
            if (PlayerStates.Available && PlayerStates.Check(local, PlayerStateId.Dead) == true)
                alive = false;
            if (Render.CameraAvailable && Render.Camera is { Valid: true } rc)
                playerPos = rc.Pivot;
        }

        var screen = Ui.Available ? Ui.Screens.Current : GameScreen.None;
        bool kilnMenu = Ui.Available && Ui.MenuOpen;
        bool openScreens = Ui.Available && Ui.OpenScreens.Count > 0;
        bool textActive = UiWidgets.Available && UiWidgets.Input.TextActive;

        return new PlanEnvironmentSnapshot(
            InGame: inGame,
            ClientWorldSession: clientSess,
            ServerWorldSession: serverSess,
            PlayerAlive: alive,
            PlayerPosition: playerPos,
            PlayCamera: Render.CameraAvailable ? Render.Camera : default,
            Screen: screen.Kind == ScreenKind.None && inGame ? ScreenKind.InGame : screen.Kind,
            PopupOpen: screen.PopupOpen,
            KilnMenuOpen: kilnMenu,
            OpenKilnScreens: openScreens,
            WindowFocused: readFocus(),
            TextInputActive: textActive,
            ShaperPanelOpen: readPanelOpen());
    }
}

/// <summary>Seam connecting Plan View's captured overlay input to Shaper's click router, tools, terrain sample,
/// shortcuts and panel. <see cref="SessionFallbackPlanActionSink"/> handles standalone sessions; <c>ShaperClient</c>
/// attaches directly via <see cref="PlanViewClientBridge"/> when integrated.</summary>
public interface IPlanActionSink
{
    bool PanelOpen { get; }
    bool HasPendingEscapeLayer { get; }
    bool DrivesOwnHeldRepeat => false;
    IShaperTool? ArmedTool { get; }
    string ModeKeyLabel { get; }

    void PrimaryPress(ShaperToolClick? click, KeyMods mods, bool isBrushOverheadSafe);
    void PrimaryRepeat(ShaperToolClick? click);
    void PrimaryRelease();
    void SecondaryPress(ShaperToolClick? click, KeyMods mods);
    void SampleKeyDown(bool repeat);
    void SampleKeyUp();
    bool HandleShortcut(string actionId, KeyMods mods);
    bool HandleToolWheel(int delta, KeyMods mods, bool heightHeld);
    void ExitShaperMode();
}

/// <summary>Lightweight static bridge so <c>ShaperClient</c> can bind its full <see cref="IPlanActionSink"/> into the
/// auto-discovered <see cref="PlanViewClientFeature"/> without tight coupling across peer-owned client files.</summary>
public static class PlanViewClientBridge
{
    private static readonly object Gate = new();
    private static readonly ConditionalWeakTable<IShaperSession, IPlanActionSink> Sinks = new();

    public static void Attach(IShaperSession session, IPlanActionSink sink)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(sink);
        lock (Gate) Sinks.AddOrUpdate(session, sink);
    }

    public static void Detach(IShaperSession session)
    {
        lock (Gate) Sinks.Remove(session);
    }

    public static IPlanActionSink? Resolve(IShaperSession session)
    {
        lock (Gate) return Sinks.TryGetValue(session, out var sink) ? sink : null;
    }
}

/// <summary>Default standalone <see cref="IPlanActionSink"/> backed directly by <see cref="IShaperSession"/> (and
/// optional armed tool / panel callbacks) so Plan View's world editing, corners, brushes, sampling, Blueprint/Site
/// placement and hotkeys work out of the box even before shared <c>ShaperClient</c> wiring is attached.</summary>
internal sealed class SessionFallbackPlanActionSink : IPlanActionSink
{
    private readonly IShaperSession session;
    private readonly Func<IShaperTool?> readArmedTool;
    private readonly Func<bool> readPanelOpen;
    private readonly Action<string>? toast;
    private readonly Action? onSampleDown;
    private readonly Action? onSampleUp;
    private readonly Action? onExitMode;
    private readonly Func<string, KeyMods, bool>? onExtraShortcut;
    private readonly Func<int, KeyMods, bool, bool>? onExtraWheel;
    private bool holdingTool;

    public SessionFallbackPlanActionSink(
        IShaperSession session,
        Func<IShaperTool?>? readArmedTool = null,
        Func<bool>? readPanelOpen = null,
        Action<string>? toast = null,
        Action? onSampleDown = null,
        Action? onSampleUp = null,
        Action? onExitMode = null,
        Func<string, KeyMods, bool>? onExtraShortcut = null,
        Func<int, KeyMods, bool, bool>? onExtraWheel = null)
    {
        this.session = session;
        this.readArmedTool = readArmedTool ?? (() => null);
        this.readPanelOpen = readPanelOpen ?? (() => false);
        this.toast = toast;
        this.onSampleDown = onSampleDown;
        this.onSampleUp = onSampleUp;
        this.onExitMode = onExitMode;
        this.onExtraShortcut = onExtraShortcut;
        this.onExtraWheel = onExtraWheel;
    }

    public bool PanelOpen => readPanelOpen();
    public bool HasPendingEscapeLayer => readArmedTool() is not null || readPanelOpen();
    public IShaperTool? ArmedTool => readArmedTool();
    public string ModeKeyLabel => "T";

    public void PrimaryPress(ShaperToolClick? click, KeyMods mods, bool isBrushOverheadSafe)
    {
        holdingTool = false;
        if (click is not { } c)
        {
            toast?.Invoke(ShaperLocale.Get("toasts.aim_first"));
            return;
        }
        var tool = readArmedTool();
        if (tool is null)
        {
            session.Send("pos1", new ShaperArgs().Set("pos", c.Cell));
            return;
        }
        var adjusted = AdjustForBrush(tool, c, isBrushOverheadSafe);
        tool.Primary(adjusted);
        if (tool.RepeatPerSecond > 0) holdingTool = true;
    }

    public void PrimaryRepeat(ShaperToolClick? click)
    {
        if (!holdingTool || click is not { } c || readArmedTool() is not { } tool) return;
        tool.Primary(AdjustForBrush(tool, c, isBrushOverheadSafe: true) with { Repeat = true });
    }

    public void PrimaryRelease()
    {
        if (!holdingTool) return;
        holdingTool = false;
        readArmedTool()?.Released();
    }

    public void SecondaryPress(ShaperToolClick? click, KeyMods mods)
    {
        if (click is not { } c)
        {
            toast?.Invoke(ShaperLocale.Get("toasts.aim_first"));
            return;
        }
        var tool = readArmedTool();
        if (tool is not null && tool.Secondary(c)) return;
        session.Send("pos2", new ShaperArgs().Set("pos", c.Cell));
    }

    public void SampleKeyDown(bool repeat)
    {
        if (repeat) return;
        PrimaryRelease();
        if (onSampleDown is not null)
        {
            onSampleDown();
            return;
        }
        var current = session.Target;
        if (current is not { IsAvailable: true } t)
        {
            toast?.Invoke(current?.UnavailableReason ?? TerrainSampleText.NoHit());
            return;
        }
        var args = new ShaperArgs();
        if (t.Ray is { } ray)
        {
            args.Set(BrushAim.RayKey, BrushAim.FormatRay(ray.Origin, ray.Direction));
            if (ray.Solid is { } solid) args.Set("at", solid);
        }
        else if (!t.InAir)
        {
            args.Set("at", t.Cell);
        }
        else
        {
            toast?.Invoke(TerrainSampleText.NoHit());
            return;
        }
        session.Send(BrushSampleKeys.OperationId, args);
    }

    public void SampleKeyUp() => onSampleUp?.Invoke();

    public bool HandleShortcut(string actionId, KeyMods mods)
    {
        if (onExtraShortcut is not null && onExtraShortcut(actionId, mods)) return true;
        return actionId switch
        {
            "clear" => session.Send("sel", new ShaperArgs().Set(ShaperArgs.PositionalKey(0), "clear")) != 0,
            "rotate" => session.Send("rotate", new ShaperArgs().Set("degrees", (mods & KeyMods.Shift) != 0 ? -90 : 90)) != 0,
            "mirror" => session.Send("flip") != 0,
            "undo" => session.Send("undo") != 0,
            "redo" => session.Send("redo") != 0,
            "copy" => session.Send("copy") != 0,
            "cut" => session.Send("cut") != 0,
            "paste" => session.Send("paste", flags: RequestFlags.Preview) != 0,
            _ => false,
        };
    }

    public bool HandleToolWheel(int delta, KeyMods mods, bool heightHeld)
    {
        if (onExtraWheel is not null && onExtraWheel(delta, mods, heightHeld)) return true;
        if (readArmedTool() is { } tool && tool.TryWheel(delta, mods, heightHeld)) return true;
        if (heightHeld && session.Selection.Selection is not null)
        {
            session.Send("shift", new ShaperArgs().Set("cells", Math.Abs(delta)).Set("face", delta > 0 ? "up" : "down"));
            return true;
        }
        if ((mods & KeyMods.Shift) != 0 && session.Selection.Selection is not null)
        {
            session.Send("expand", new ShaperArgs().Set("cells", delta).Set("face", "all"));
            return true;
        }
        return false;
    }

    public void ExitShaperMode() => onExitMode?.Invoke();

    /// <summary>For <see cref="BrushDabTool"/> under an overhead camera: resolves Add -> Outside and Dig/Paint/etc -> Solid
    /// while stripping the overhead ray origin so <see cref="BrushOperation"/> validates <c>at=</c> strictly against
    /// <c>BrushReachMetres</c> from the player's actual character position rather than failing its 8 m crosshair-camera check.</summary>
    internal static ShaperToolClick AdjustForBrush(IShaperTool tool, ShaperToolClick click, bool isBrushOverheadSafe)
    {
        if (!isBrushOverheadSafe || tool is not BrushDabTool brush || click.InAir || click.Ray is not { } aim)
            return click;
        bool add = brush.Settings.GetValueOrDefault("kind", "add") == "add";
        var landing = add ? (aim.Outside ?? click.Cell) : (aim.Solid ?? click.Cell);
        return click with { Cell = landing, Ray = null };
    }
}

/// <summary>Tracks held Plan View navigation keys cleanly across rebinds, modifier releases, focus loss and suspends.</summary>
internal sealed class PlanHeldNavKeys
{
    private readonly object gate = new();
    private readonly Dictionary<uint, PlanViewAction> heldByVk = [];
    private bool heightKeyHeld;

    public bool HeightKeyHeld { get { lock (gate) return heightKeyHeld; } }

    public void SetHeightHeld(bool down)
    {
        lock (gate) heightKeyHeld = down;
    }

    public bool OnKeyDown(uint vk, PlanViewAction action)
    {
        if (action is < PlanViewAction.PanForward or > PlanViewAction.TurnRight) return false;
        lock (gate)
        {
            heldByVk[vk] = action;
            return true;
        }
    }

    public bool OnKeyUp(uint vk)
    {
        lock (gate) return heldByVk.Remove(vk);
    }

    public void Clear()
    {
        lock (gate)
        {
            heldByVk.Clear();
            heightKeyHeld = false;
        }
    }

    public (double Forward, double Right, double Turn) Axes()
    {
        lock (gate)
        {
            double fwd = 0, right = 0, turn = 0;
            foreach (var action in heldByVk.Values)
            {
                switch (action)
                {
                    case PlanViewAction.PanForward: fwd += 1; break;
                    case PlanViewAction.PanBack: fwd -= 1; break;
                    case PlanViewAction.PanRight: right += 1; break;
                    case PlanViewAction.PanLeft: right -= 1; break;
                    case PlanViewAction.TurnLeft: turn -= 1; break;
                    case PlanViewAction.TurnRight: turn += 1; break;
                }
            }
            return (Math.Clamp(fwd, -1, 1), Math.Clamp(right, -1, 1), Math.Clamp(turn, -1, 1));
        }
    }
}
