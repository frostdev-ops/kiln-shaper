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

    /// <summary>The wand's hint row (panel-fix, <see cref="KilnShaper.Client.ShaperHints"/>): Corner 1 and Corner 2 on the
    /// mouse, Shift + wheel to grow once there is an area, the mode key for Shaper mode; the status apart ("Nothing
    /// selected", "6 × 4 × 10 cells").</summary>
    public static KilnShaper.Client.ShaperHintRow Hints(ShaperSelectionState s, string modeKey)
    {
        var hints = new List<KilnShaper.Client.ShaperHint> { KilnShaper.Client.ShaperHint.Left("Corner 1"), KilnShaper.Client.ShaperHint.Right("Corner 2") };
        if (s.Selection is not null) hints.Add(KilnShaper.Client.ShaperHint.Wheel("Grow", "Shift"));
        hints.Add(KilnShaper.Client.ShaperHint.Press(string.IsNullOrWhiteSpace(modeKey) ? "T" : modeKey, "Shaper mode"));
        string status = s.Selection is { } w ? SelectionDisplay.Label(w.Bounds)
            : s.Pos1 is not null || s.Pos2 is not null ? "One corner set" : "Nothing selected";
        return new(hints, status, KilnShaper.Client.ShaperHints.WandPriority);
    }
}

/// <summary>Runs the wand while it is held and Shaper mode is off: takes the mouse buttons (K1 tool input), listens for
/// Shift+wheel, shows the wand's hint row (<see cref="KilnShaper.Client.ShaperHints"/>, owner "wand"). Started again after a game menu closes; stopped when the wand leaves the hand or
/// Shaper mode turns on. Client main thread.</summary>
internal sealed class WandController : IDisposable
{
    private readonly IWandHeldSource source;
    private readonly Func<bool> allowed;
    private readonly Action<string> corner;
    private readonly Action<int> grow;
    private readonly Func<KilnShaper.Client.ShaperHintRow> hints;
    private readonly Func<bool> showHud;
    private readonly KilnShaper.Client.ShaperHintBoard board;
    private readonly HeldInput input;
    private bool shown;

    /// <param name="source">Whether the wand is in the hand.</param>
    /// <param name="allowed">Connected, allowed to use Shaper, and Shaper mode off.</param>
    /// <param name="corner">Sets a corner at the aim point (<c>pos1</c>, <c>pos2</c>).</param>
    /// <param name="grow">Grows (positive) or shrinks the selection on every face.</param>
    /// <param name="hints">The wand's hint row (<see cref="WandInput.Hints"/>).</param>
    /// <param name="showHud">The player shows Shaper's line.</param>
    /// <param name="log">A debug line.</param>
    /// <param name="board">Where the row shows (null: <see cref="KilnShaper.Client.ShaperHints.Board"/>).</param>
    /// <param name="inputs">Kiln's tool input (tests: a fake).</param>
    public WandController(IWandHeldSource source, Func<bool> allowed, Action<string> corner, Action<int> grow,
        Func<KilnShaper.Client.ShaperHintRow> hints, Func<bool> showHud, Action<string> log, KilnShaper.Client.ShaperHintBoard? board = null,
        IToolInputSource? inputs = null)
    {
        this.source = source;
        this.allowed = allowed;
        this.corner = corner;
        this.grow = grow;
        this.hints = hints;
        this.showHud = showHud;
        this.board = board ?? KilnShaper.Client.ShaperHints.Board;
        input = new HeldInput("Shaper Wand", inputs ?? KilnToolInput.Instance, hold => WandInput.Options(hold, OnKey, OnEnd), OnListen, log);
    }

    /// <summary>The wand's row is on the hint board.</summary>
    public bool HintsShown => shown;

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
        if (showHud()) { board.Show(HintOwner, hints()); shown = true; }
        else HideHints();
        input.Ensure();
    }

    /// <summary>The wand's owner name on the hint board.</summary>
    public const string HintOwner = "wand";

    private void HideHints()
    {
        if (shown) board.Hide(HintOwner);
        shown = false;
    }

    private void OnKey(KeyPress k)
    {
        if (!k.Down || k.Repeat || k.Captured) return;
        if (WandInput.CornerFor(k.Code) is { } op) GameClient.Post(() => { if (Held) corner(op); });
    }

    private bool OnListen(KeyPress k)
    {
        if (!k.Down || !input.Active) return false;
        int steps = WandInput.WheelSteps(k.VirtualKey, k.Mods, k.Captured || k.TextInput);
        if (steps == 0) return false;
        GameClient.Post(() => { if (Held) grow(steps); });
        return true;
    }

    private void OnEnd(ToolInputEnd why) => GameClient.Post(input.Ended);

    /// <summary>Puts the wand's input and line away (Shaper mode takes over, or the wand left the hand).</summary>
    public void Stop()
    {
        input.Stop();
        HideHints();
    }

    public void Dispose()
    {
        Stop();
        Held = false;
        source.Dispose();
    }
}
