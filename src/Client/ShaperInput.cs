using Kiln;

namespace KilnShaper.Client;

/// <summary>What Shaper mode takes from the game through K1's tool input. The mouse buttons only while no feature needs
/// them (props' hammer, <see cref="IShaperClientFeature.YieldsPointer"/>): then clicks go to the game as usual.</summary>
public static class ShaperInput
{
    /// <summary>Virtual-key codes Shaper mode uses.</summary>
    public const uint Left = 0x01, Right = 0x02, Middle = 0x04, Tab = 0x09, Enter = 0x0D, Escape = 0x1B, Delete = 0x2E, Q = 0x51, R = 0x52, M = 0x4D,
        C = 0x43, G = 0x47, V = 0x56, X = 0x58, Y = 0x59, Z = 0x5A;

    /// <summary>The mouse's Back button (Mouse4, <c>XBUTTON1</c>), as Kiln's key listener names it.</summary>
    public const uint MouseBack = 0x05;
    /// <summary>The Alt key, both sides.</summary>
    public const uint Alt = 0x12;

    /// <summary>Whether a feature needs the mouse buttons now.</summary>
    public static bool Yielding(IEnumerable<IShaperClientFeature> features) => features.Any(f => f.YieldsPointer);

    /// <summary>Offers the wheel to the features first (Q held: <c>vertical</c>), then says who handles it: a feature
    /// that consumed it, or Shaper's own handling (vertical when Q is held). A feature that throws is reported to
    /// <paramref name="failed"/> and skipped.</summary>
    public static WheelRoute RouteWheel(IEnumerable<IShaperClientFeature> features, int steps, bool q, Action<Type, Exception>? failed)
    {
        foreach (var f in features)
        {
            try
            {
                if (f.TryWheel(steps, q)) return WheelRoute.Feature;
            }
            catch (Exception e)
            {
                failed?.Invoke(f.GetType(), e);
            }
        }
        return q ? WheelRoute.OwnVertical : WheelRoute.Own;
    }

    /// <summary>The tool-input options for Shaper mode; <paramref name="yieldPointer"/> leaves the mouse buttons to the game.
    /// <paramref name="escape"/>: Shaper takes Esc (it has a layer to peel: a tool, a preview, the panel, a selection);
    /// without one Esc goes on to the game (panel-fix).</summary>
    public static ToolInputOptions Options(bool yieldPointer, bool hotbar, Action<KeyPress> onKey, Action<ToolInputWheel> onWheel,
        Action<ToolInputEnd> onEnd, bool escape = true, bool holdEvade = false, bool confirm = false) =>
        Options(ShortcutMap.Default.ForMode(escape, confirm, yieldPointer), yieldPointer, hotbar, onKey, onWheel, onEnd, holdEvade);

    internal static ToolInputOptions Options(ModeKeys mode, bool yieldPointer, bool hotbar, Action<KeyPress> onKey,
        Action<ToolInputWheel> onWheel, Action<ToolInputEnd> onEnd, bool holdEvade) => new()
    {
        DisplayName = "Kiln Shaper",
        Pointer = !yieldPointer,
        Wheel = true,
        Hotbar = hotbar,
        Keys = mode.Keys,
        Chords = mode.Chords,
        // Kiln holds a chord's key, not its modifier: the Ctrl press of Ctrl+Z (or Ctrl+wheel) still reaches the game, whose
        // evade (or Blink) is on Ctrl. Holding the game's evade action keeps the player still in Shaper mode (HTR, 1.1.1).
        HoldActions = holdEvade ? [GameAction.Dodge] : [],
        OnKey = input => mode.Key(input, onKey, onWheel),
        OnWheel = input => mode.Wheel(input, onKey, onWheel),
        OnEnd = onEnd,
    };

    /// <summary>Begins Shaper mode's input with <paramref name="options"/>; null where Kiln has no tool input.</summary>
    internal static IModeInput? Begin(ToolInputOptions options) => ToolInput.Available ? new KilnModeInput(ToolInput.Begin(options)) : null;
}

/// <summary>Shaper mode's hold on the mouse and keys: Kiln's tool input session (<see cref="ShaperInput.Begin"/>), or the
/// tests' fake (panel-fix review).</summary>
internal interface IModeInput : IDisposable
{
    /// <summary>It began; false: <see cref="Reason"/> says why and nothing was taken.</summary>
    bool Ok { get; }

    string? Reason { get; }

    /// <summary>It began and Kiln hasn't ended it.</summary>
    bool Active { get; }

    /// <summary>A key or button it took is down now (pressed, its release not yet come).</summary>
    bool IsDown(uint code);
}

/// <summary>Kiln's tool input session as Shaper mode's <see cref="IModeInput"/>.</summary>
internal sealed class KilnModeInput(ToolInputSession session) : IModeInput
{
    public bool Ok => session.Ok;
    public string? Reason => session.Reason;
    public bool Active => session.Active;
    public bool IsDown(uint code) => session.IsDown(code);
    public void Dispose() => session.Dispose();
}

/// <summary>Shaper mode's input with a listener for the controller buttons the player put shortcuts on: Kiln's tool input takes
/// keys and the mouse only, so without it a shortcut on a controller button did nothing. Both end together.</summary>
internal sealed class PadModeInput : IModeInput
{
    private readonly IModeInput input;
    private readonly IDisposable pads;

    /// <param name="input">The session.</param>
    /// <param name="listen">Starts the controller listener.</param>
    /// <param name="press">A button; true keeps it from the game.</param>
    public PadModeInput(IModeInput input, Func<Func<KeyPress, bool>, IDisposable> listen, Func<KeyPress, bool> press)
    {
        this.input = input;
        pads = listen(k => (input.Active || !k.Down) && press(k));
    }

    public bool Ok => input.Ok;
    public string? Reason => input.Reason;
    public bool Active => input.Active;
    public bool IsDown(uint code) => input.IsDown(code);
    public void Dispose() { pads.Dispose(); input.Dispose(); }
}

/// <summary>Who handles a wheel notch in Shaper mode.</summary>
public enum WheelRoute
{
    /// <summary>A feature consumed it.</summary>
    Feature,
    /// <summary>Shaper: air distance, or push/pull the looked-at face (Shift: all faces).</summary>
    Own,
    /// <summary>Shaper with Q held: move the selection up or down.</summary>
    OwnVertical,
}
