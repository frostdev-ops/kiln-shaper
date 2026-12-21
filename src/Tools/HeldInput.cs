using Kiln;

namespace KilnShaper.Tools;

/// <summary>Where a held Shaper item gets its input: Kiln's tool input and key listener (<see cref="KilnToolInput"/>), or a
/// test's fake.</summary>
internal interface IToolInputSource
{
    /// <summary>Kiln's tool input works on this build.</summary>
    bool Available { get; }

    /// <summary>Takes input from the game (<see cref="ToolInput.Begin"/>).</summary>
    IHeldInputSession Begin(ToolInputOptions options);

    /// <summary>Listens to keys and the mouse (wheel notches) before the game; true from the listener keeps it from the game.</summary>
    IDisposable Listen(Func<KeyPress, bool> listener);
}

/// <summary>One tool-input session (<see cref="ToolInputSession"/>).</summary>
internal interface IHeldInputSession : IDisposable
{
    /// <summary>It began.</summary>
    bool Ok { get; }

    /// <summary>Why it didn't.</summary>
    string? Reason { get; }

    /// <summary>It still holds the input (Esc, a game screen or another tool ends it).</summary>
    bool Active { get; }

    /// <summary>Whether a taken key or button is down.</summary>
    bool IsDown(uint key);
}

/// <summary>Kiln's own tool input.</summary>
internal sealed class KilnToolInput : IToolInputSource
{
    /// <summary>The one instance.</summary>
    public static KilnToolInput Instance { get; } = new();

    public bool Available => ToolInput.Available;

    public IHeldInputSession Begin(ToolInputOptions options) => new Session(ToolInput.Begin(options));

    public IDisposable Listen(Func<KeyPress, bool> listener) => KeyInput.Listen(k => listener(k), KeyListenFlags.Mouse);

    private sealed class Session(ToolInputSession s) : IHeldInputSession
    {
        public bool Ok => s.Ok;
        public string? Reason => s.Reason;
        public bool Active => s.Active;
        public bool IsDown(uint key) => s.IsDown(key);
        public void Dispose() => s.Dispose();
    }
}

/// <summary>The input a held Shaper item (the wand, the brush) takes from the game while it is in the hand and Shaper mode
/// is off: a tool-input session, taken again soon after a game menu or Esc ends it, and a wheel listener. Holding the game's
/// attack and aim is tried first, then the mouse buttons alone where Kiln can't. Client main thread.</summary>
/// <param name="item">The item's name for the log ("Shaper Wand").</param>
/// <param name="source">Kiln's tool input, or a test's.</param>
/// <param name="options">The options, given whether to hold the game's actions.</param>
/// <param name="wheel">The wheel listener (true keeps the notch from the game).</param>
/// <param name="log">A debug line.</param>
/// <param name="clock">Milliseconds.</param>
internal sealed class HeldInput(string item, IToolInputSource source, Func<bool, ToolInputOptions> options, Func<KeyPress, bool> wheel,
    Action<string> log, Func<long>? clock = null) : IDisposable
{
    /// <summary>How soon to try again when the game keeps the input (a game screen, another tool).</summary>
    public const long RetryMs = 500;

    private readonly Func<long> clock = clock ?? (() => Environment.TickCount64);
    private IHeldInputSession? session;
    private IDisposable? listener;
    private long retryAt;
    private string? lastReason;
    private bool holdActions = true;

    /// <summary>The input is taken now.</summary>
    public bool Active => session is { Active: true };

    /// <summary>Whether a taken key or button is down.</summary>
    public bool IsDown(uint key) => session is { Active: true } s && s.IsDown(key);

    /// <summary>Takes the input when it isn't taken and a try is due.</summary>
    public void Ensure()
    {
        if (session is { Active: true } || clock() < retryAt) return;
        session?.Dispose();
        session = null;
        if (!source.Available)
        {
            retryAt = long.MaxValue; // never on this build: the commands still work
            log($"Kiln Shaper: the {item} needs Kiln's tool input for clicks; it isn't available here.");
            return;
        }
        var s = source.Begin(options(holdActions));
        if (!s.Ok && holdActions)
        {
            s = source.Begin(options(false));
            // Taken without the hold: it was the hold Kiln refused, so don't ask for it again. Refused both ways (a menu is up,
            // another tool has the mouse) says nothing about the hold.
            if (s.Ok) holdActions = false;
        }
        if (!s.Ok)
        {
            retryAt = clock() + RetryMs;
            if (s.Reason != lastReason) log($"Kiln Shaper: the {item} is waiting for the mouse: {s.Reason}");
            lastReason = s.Reason;
            return;
        }
        session = s;
        lastReason = null;
        listener ??= source.Listen(wheel);
    }

    /// <summary>The session ended on the game's side (Esc, a game screen): forget it, so the next <see cref="Ensure"/> asks again.</summary>
    public void Ended()
    {
        if (session is { Active: false }) session = null;
    }

    /// <summary>Hands everything back to the game now.</summary>
    public void Stop()
    {
        session?.Dispose();
        session = null;
        listener?.Dispose();
        listener = null;
        retryAt = 0;
    }

    public void Dispose() => Stop();
}
