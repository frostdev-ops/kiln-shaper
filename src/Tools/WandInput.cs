using System.Globalization;
using Kiln;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using GameClient = Kiln.Client;

namespace KilnShaper.Tools;

/// <summary>The Shaper Wand's input rules: what it takes from the game while held, and what the buttons and the wheel do.</summary>
public static class WandInput
{
    /// <summary>The wheel's notch codes (<see cref="KeyPress.VirtualKey"/>): up, down.</summary>
    public const uint WheelUp = 0x100, WheelDown = 0x101;

    /// <summary>The tool-input options while the wand is held: the left and right mouse buttons only. The hotbar keeps working
    /// (the player puts the wand away as usual), and so does the plain wheel; Shift+wheel comes through a key listener
    /// (<see cref="WheelSteps"/>). <paramref name="holdActions"/> also holds the game's attack and aim, whatever they are
    /// bound to (where Kiln can).</summary>
    public static ToolInputOptions Options(bool holdActions, Action<KeyPress> onKey, Action<ToolInputEnd> onEnd) => new()
    {
        DisplayName = "Kiln Shaper wand",
        Pointer = true,
        Wheel = false,
        Hotbar = false,
        Keys = [],
        HoldActions = holdActions ? [GameAction.PrimaryAttack, GameAction.SecondaryAttack] : [],
        OnKey = onKey,
        OnEnd = onEnd,
    };

    /// <summary>Grow (+1) or shrink (-1) for a wheel notch with only Shift held during play; 0 for anything else (the game
    /// gets it).</summary>
    public static int WheelSteps(uint virtualKey, KeyMods mods, bool captured) =>
        captured || (mods & (KeyMods.Shift | KeyMods.Ctrl | KeyMods.Alt)) != KeyMods.Shift ? 0
        : virtualKey switch { WheelUp => 1, WheelDown => -1, _ => 0 };

    /// <summary>The corner a mouse button sets: left <c>pos1</c>, right <c>pos2</c>.</summary>
    public static string? CornerFor(uint button) => button switch
    {
        KilnShaper.Client.ShaperInput.Left => "pos1",
        KilnShaper.Client.ShaperInput.Right => "pos2",
        _ => null,
    };

    /// <summary>"Shaper Wand · 12 × 4 × 9 cells · Left/right click: move a corner · Shift+wheel: grow or shrink".</summary>
    public static string HudLine(ShaperSelectionState s)
    {
        if (s.Selection is { } w)
            return $"Shaper Wand · {SelectionDisplay.Label(w.Bounds)} · Left/right click: move a corner · Shift+wheel: grow or shrink";
        if (s.Pos1 is not null && s.Pos2 is null) return "Shaper Wand · one corner set · Right click: corner 2";
        if (s.Pos2 is not null && s.Pos1 is null) return "Shaper Wand · one corner set · Left click: corner 1";
        return "Shaper Wand · nothing selected · Left click: corner 1 · Right click: corner 2";
    }
}

/// <summary>Runs the wand while it is held and Shaper mode is off: takes the mouse buttons (K1 tool input), listens for
/// Shift+wheel, shows the wand's line. Started again after a game menu closes; stopped when the wand leaves the hand or
/// Shaper mode turns on. Client main thread.</summary>
internal sealed class WandController : IDisposable
{
    private const long RetryMs = 500;

    private readonly IWandHeldSource source;
    private readonly Func<bool> allowed;
    private readonly Action<string> corner;
    private readonly Action<int> grow;
    private readonly Func<string> hudText;
    private readonly Func<bool> showHud;
    private readonly Action<string> log;
    private ToolInputSession? session;
    private KeyListener? wheel;
    private HudLine? hud;
    private long retryAt;
    private string? lastReason;
    private bool holdActions = true;

    /// <param name="source">Whether the wand is in the hand.</param>
    /// <param name="allowed">Connected, allowed to use Shaper, and Shaper mode off.</param>
    /// <param name="corner">Sets a corner at the aim point (<c>pos1</c>, <c>pos2</c>).</param>
    /// <param name="grow">Grows (positive) or shrinks the selection on every face.</param>
    /// <param name="hudText">The wand's line.</param>
    /// <param name="showHud">The player shows Shaper's line.</param>
    /// <param name="log">A debug line.</param>
    public WandController(IWandHeldSource source, Func<bool> allowed, Action<string> corner, Action<int> grow, Func<string> hudText,
        Func<bool> showHud, Action<string> log)
    {
        this.source = source;
        this.allowed = allowed;
        this.corner = corner;
        this.grow = grow;
        this.hudText = hudText;
        this.showHud = showHud;
        this.log = log;
    }

    /// <summary>The wand is in the hand and may be used: the selection draws bright and the aim point follows the crosshair.</summary>
    public bool Held { get; private set; }

    /// <summary>Each client tick: starts or stops the wand.</summary>
    public void Tick()
    {
        Held = source.Held && allowed();
        if (!Held)
        {
            Stop();
            return;
        }
        bool visible = showHud();
        if (!visible) { hud?.Dispose(); hud = null; }
        if (hud is null && visible)
        {
            hud = Hud.Show("kiln-shaper.wand", hudText, HudAnchor.BottomCenter);
            hud.PlayHudOnly = true;
        }
        if (session is { Active: true } || Environment.TickCount64 < retryAt) return;
        Begin();
    }

    private void Begin()
    {
        session?.Dispose();
        session = null;
        if (!ToolInput.Available)
        {
            retryAt = long.MaxValue; // never on this build: the outline and the commands still work
            log("Kiln Shaper: the Shaper Wand needs Kiln's tool input for clicks; it isn't available here.");
            return;
        }
        var s = ToolInput.Begin(WandInput.Options(holdActions, OnKey, OnEnd));
        if (!s.Ok && holdActions)
        {
            holdActions = false; // Kiln can't hold the game's actions here: the mouse buttons alone
            s = ToolInput.Begin(WandInput.Options(false, OnKey, OnEnd));
        }
        if (!s.Ok)
        {
            retryAt = Environment.TickCount64 + RetryMs; // a game screen, another tool: try again soon
            if (s.Reason != lastReason) log($"Kiln Shaper: the Shaper Wand is waiting for the mouse: {s.Reason}");
            lastReason = s.Reason;
            return;
        }
        session = s;
        lastReason = null;
        wheel ??= KeyInput.Listen(OnListen, KeyListenFlags.Mouse);
    }

    private void OnKey(KeyPress k)
    {
        if (!k.Down || k.Repeat || k.Captured) return;
        if (WandInput.CornerFor(k.Code) is { } op) GameClient.Post(() => { if (Held) corner(op); });
    }

    private bool OnListen(KeyPress k)
    {
        if (!k.Down || session is not { Active: true }) return false;
        int steps = WandInput.WheelSteps(k.VirtualKey, k.Mods, k.Captured || k.TextInput);
        if (steps == 0) return false;
        GameClient.Post(() => { if (Held) grow(steps); });
        return true;
    }

    private void OnEnd(ToolInputEnd why) => GameClient.Post(() =>
    {
        if (session is { Active: false }) session = null;
    });

    /// <summary>Puts the wand's input and line away (Shaper mode takes over, or the wand left the hand).</summary>
    public void Stop()
    {
        session?.Dispose();
        session = null;
        wheel?.Dispose();
        wheel = null;
        hud?.Dispose();
        hud = null;
        retryAt = 0;
    }

    public void Dispose()
    {
        Stop();
        Held = false;
        source.Dispose();
    }
}
