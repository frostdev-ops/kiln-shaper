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
        DisplayName = ShaperLocale.Get("ops.held.wand_input"),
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

    /// <summary>s7-curve: a wheel notch for a feature's wand tool (curve points): with only Shift or only Alt held during play,
    /// +1 or -1; 0 for anything else (the game gets it).</summary>
    public static int ToolWheelSteps(uint virtualKey, KeyMods mods, bool captured)
    {
        var held = mods & (KeyMods.Shift | KeyMods.Ctrl | KeyMods.Alt);
        if (captured || held is not (KeyMods.Shift or KeyMods.Alt)) return 0;
        return virtualKey switch { WheelUp => 1, WheelDown => -1, _ => 0 };
    }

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
            return ShaperLocale.Get("ops.held.wand_hud.selected", SelectionDisplay.Label(w.Bounds));
        if (s.Pos1 is not null && s.Pos2 is null) return ShaperLocale.Get("ops.held.wand_hud.corner1_set");
        if (s.Pos2 is not null && s.Pos1 is null) return ShaperLocale.Get("ops.held.wand_hud.corner2_set");
        return ShaperLocale.Get("ops.held.wand_hud.nothing");
    }

    /// <summary>The wand's hint row (panel-fix, <see cref="KilnShaper.Client.ShaperHints"/>): Corner 1 and Corner 2 on the
    /// mouse, Shift + wheel to grow once there is an area, the mode key for Shaper mode; the status apart ("Nothing
    /// selected", "6 × 4 × 10 cells").</summary>
    public static KilnShaper.Client.ShaperHintRow Hints(ShaperSelectionState s, string modeKey,
        Selections.AreaForm area = Selections.AreaForm.Box)
    {
        // a sphere is made from its centre and a point on its edge; every other corner shape from two corners
        var hints = new List<KilnShaper.Client.ShaperHint>
        {
            KilnShaper.Client.ShaperHint.Left(area == Selections.AreaForm.Sphere ? ShaperLocale.Get("hints.centre") : ShaperLocale.Get("ops.held.corner1")),
            KilnShaper.Client.ShaperHint.Right(area == Selections.AreaForm.Sphere ? ShaperLocale.Get("hints.edge") : ShaperLocale.Get("ops.held.corner2")),
        };
        if (s.Selection is not null) hints.Add(KilnShaper.Client.ShaperHint.Wheel(ShaperLocale.Get("ops.held.grow"), "Shift"));
        hints.Add(KilnShaper.Client.ShaperHint.Press(string.IsNullOrWhiteSpace(modeKey) ? "T" : modeKey, ShaperLocale.Get("ops.held.shaper_mode")));
        string status = s.Selection is { } w ? SelectionDisplay.Label(w.Bounds)
            : s.Pos1 is not null || s.Pos2 is not null ? ShaperLocale.Get("ops.held.one_corner") : ShaperLocale.Get("ops.held.nothing_selected");
        return new(hints, status, KilnShaper.Client.ShaperHints.WandPriority);
    }
    /// <summary>s7-curve: the wand's hint row while a feature's tool has it (curve points): the tool's words, then the mode
    /// key; the status apart ("Curve · 4 points").</summary>
    public static KilnShaper.Client.ShaperHintRow ToolHints(KilnShaper.Client.IShaperTool tool, ShaperSelectionState s, string modeKey)
    {
        var hints = new List<KilnShaper.Client.ShaperHint>();
        if (tool.Hints is { Count: > 0 } own) hints.AddRange(own);
        else hints.Add(KilnShaper.Client.ShaperHint.Left(tool.Name));
        hints.Add(KilnShaper.Client.ShaperHint.Press(string.IsNullOrWhiteSpace(modeKey) ? "T" : modeKey, ShaperLocale.Get("ops.held.shaper_mode")));
        string status = s.Selection is { Shape: SelectionShape.Curve, Curve: { } c }
            ? c.Points.Count == 1 ? ShaperLocale.Get("ops.held.curve_points_one", c.Points.Count) : ShaperLocale.Get("ops.held.curve_points_other", c.Points.Count)
            : s.Selection is { } w ? SelectionDisplay.Label(w.Bounds) : ShaperLocale.Get("ops.held.tool_nothing_yet", tool.Name);
        return new(hints, status, KilnShaper.Client.ShaperHints.WandPriority);
    }
}

/// <summary>s7-curve: what the wand hands a feature's tool (curve points) while one is out
/// (<see cref="IShaperClientFeature.WandTool"/>): the clicks (held left repeats too) and the Shift/Alt wheel go to it instead
/// of the corners.</summary>
/// <param name="Tool">The feature's wand tool now (null: corners as usual). Client main thread.</param>
/// <param name="Aim">This tick's aim with the modifier keys held; null without one.</param>
/// <param name="StrokesPerSecond">The player's strokes per second (held repeats are capped by it; 0: no cap).</param>
/// <param name="Say">Tells the player something ("Aim at a spot first.").</param>
/// <param name="Post">Runs on the client main thread (null: <c>Client.Post</c>; tests: now).</param>
/// <param name="Clock">Milliseconds.</param>
/// <param name="OverlayOpen">Whether Kiln's menu or a window has the mouse: a held sweep ends (null: never).</param>
internal sealed record WandToolHooks(Func<KilnShaper.Client.IShaperTool?> Tool, Func<KeyMods, KilnShaper.Client.ShaperToolClick?> Aim,
    Func<int> StrokesPerSecond, Action<string> Say, Action<Action>? Post = null, Func<long>? Clock = null,
    Func<bool>? OverlayOpen = null);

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
    private readonly WandToolHooks? toolHooks;
    private readonly KilnShaper.Client.ShaperClickRouter? toolClicks;
    private readonly Action<Action> post;
    private volatile bool toolOut;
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
    /// <param name="tool">s7-curve: a feature's wand tool takes the clicks while it is out (null: corners only).</param>
    public WandController(IWandHeldSource source, Func<bool> allowed, Action<string> corner, Action<int> grow,
        Func<KilnShaper.Client.ShaperHintRow> hints, Func<bool> showHud, Action<string> log, KilnShaper.Client.ShaperHintBoard? board = null,
        IToolInputSource? inputs = null, WandToolHooks? tool = null)
    {
        toolHooks = tool;
        post = tool?.Post ?? (a => GameClient.Post(a));
        if (tool is not null) toolClicks = new KilnShaper.Client.ShaperClickRouter(() => Held ? Tool() : null, _ => { }, tool.Say);
        this.source = source;
        this.allowed = allowed;
        this.corner = corner;
        this.grow = grow;
        this.hints = hints;
        this.showHud = showHud;
        this.board = board ?? KilnShaper.Client.ShaperHints.Board;
        input = new HeldInput(ShaperWandItem.Item.DisplayName, inputs ?? KilnToolInput.Instance, hold => WandInput.Options(hold, OnKey, OnEnd), OnListen, log);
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
        toolOut = Tool() is not null;
        if (toolClicks is { Holding: true } r)
            r.Tick(Now(), input.IsDown(KilnShaper.Client.ShaperInput.Left) && toolHooks!.OverlayOpen?.Invoke() != true, () => toolHooks!.Aim(KeyMods.None));
    }

    /// <summary>s7-curve: the feature's wand tool, while one is out.</summary>
    public KilnShaper.Client.IShaperTool? Tool()
    {
        try
        {
            return toolHooks?.Tool();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null;
        }
    }

    private long Now() => toolHooks?.Clock?.Invoke() ?? Environment.TickCount64;

    /// <summary>The wand's owner name on the hint board.</summary>
    public const string HintOwner = "wand";

    private void HideHints()
    {
        if (shown) board.Hide(HintOwner);
        shown = false;
    }

    private void OnKey(KeyPress k)
    {
        uint code = k.Code;
        var mods = k.Mods;
        if (!k.Down)
        {
            // s7-curve: the release ends a held sweep.
            if (toolClicks is { } r && code is KilnShaper.Client.ShaperInput.Left or KilnShaper.Client.ShaperInput.Right) post(() => r.Release(code));
            return;
        }
        if (k.Repeat || k.Captured) return;
        if (WandInput.CornerFor(code) is { } op) post(() =>
        {
            if (!Held) return;
            if (toolClicks is { } r && Tool() is not null) r.Press(code, toolHooks!.Aim(mods), Now(), toolHooks.StrokesPerSecond());
            else corner(op);
        });
    }

    private bool OnListen(KeyPress k)
    {
        if (!k.Down || !input.Active) return false;
        bool captured = k.Captured || k.TextInput;
        var mods = k.Mods;
        if (toolOut)
        {
            // s7-curve: Shift or Alt with the wheel is the wand tool's (curve thickness, a point's size).
            int notches = WandInput.ToolWheelSteps(k.VirtualKey, mods, captured);
            if (notches == 0) return false;
            post(() => { if (Held && Tool() is { } t) t.TryWheel(notches, mods, false); });
            return true;
        }
        int steps = WandInput.WheelSteps(k.VirtualKey, mods, captured);
        if (steps == 0) return false;
        post(() => { if (Held) grow(steps); });
        return true;
    }

    private void OnEnd(ToolInputEnd why) => post(() =>
    {
        input.Ended();
        toolClicks?.Stop();
    });

    /// <summary>Puts the wand's input and line away (Shaper mode takes over, or the wand left the hand).</summary>
    public void Stop()
    {
        toolClicks?.Stop();
        toolOut = false;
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
