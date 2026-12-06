using Kiln;
using KilnShaper.Client;
using KilnShaper.Ops;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using GameClient = Kiln.Client;

namespace KilnShaper.Tools;

/// <summary>The Shaper Brush's input rules: what it takes from the game while held, and what the wheel does.</summary>
public static class BrushInput
{
    /// <summary>The hint row's owner on <see cref="ShaperHints"/>.</summary>
    public const string HintOwner = "brush";

    /// <summary>The tool-input options while the brush is held: the mouse buttons and Q (held for height). The hotbar and the
    /// plain wheel stay the game's; Shift, Alt and Q with the wheel come through a key listener (<see cref="WheelSteps"/>).
    /// <paramref name="holdActions"/> also holds the game's attack and aim, whatever they are bound to (where Kiln can).</summary>
    public static ToolInputOptions Options(bool holdActions, Action<KeyPress> onKey, Action<ToolInputEnd> onEnd) => new()
    {
        DisplayName = ShaperLocale.Get("ops.held.brush_input"),
        Pointer = true,
        Wheel = false,
        Hotbar = false,
        Keys = [ShaperInput.Q],
        Chords = [new KeyChord(ShaperInput.Z, KeyMods.Ctrl), new KeyChord(ShaperInput.Y, KeyMods.Ctrl)],
        // Ctrl is also the game's evade key; holding only the chord's Z/Y would still evade (as in Shaper mode).
        HoldActions = holdActions ? [GameAction.PrimaryAttack, GameAction.SecondaryAttack, GameAction.Dodge] : [],
        OnKey = onKey,
        OnEnd = onEnd,
    };

    /// <summary>Up (+1) or down (-1) for a wheel notch the brush takes: with Q held (height), or with only Shift (size) or only
    /// Alt (strength). 0 for anything else (the game gets it).</summary>
    public static int WheelSteps(uint virtualKey, KeyMods mods, bool qDown, bool captured)
    {
        int notch = virtualKey switch { WandInput.WheelUp => 1, WandInput.WheelDown => -1, _ => 0 };
        if (captured || notch == 0) return 0;
        var held = mods & (KeyMods.Shift | KeyMods.Ctrl | KeyMods.Alt);
        return qDown || held is KeyMods.Shift or KeyMods.Alt ? notch : 0;
    }

    /// <summary>The brush's hint row: left click shapes; Shift, Alt and Q with the wheel; the tool and size as the status.</summary>
    public static ShaperHintRow Hints(BrushPreset preset) =>
        new([ShaperHint.Left(ShaperLocale.Get("ops.held.brush.shape")), ShaperHint.Wheel(ShaperLocale.Get("ops.held.brush.size"), "Shift"),
            ShaperHint.Wheel(ShaperLocale.Get("ops.held.brush.strength"), "Alt"), ShaperHint.Wheel(ShaperLocale.Get("ops.held.brush.height"), "Q"),
            ShaperHint.Press("Ctrl+Z", ShaperLocale.Get("ops.held.brush.undo")), ShaperHint.Press("Ctrl+Y", ShaperLocale.Get("ops.held.brush.redo"))],
            Status: preset.Status, Priority: ShaperHints.ItemPriority);
}

/// <summary>The Shaper items in the hand, ticked together.</summary>
internal static class ShaperHands
{
    /// <summary>Ticks the wand and the brush, the one that isn't in the hand first: it hands the mouse back before the other
    /// asks for it, so a hotbar switch takes effect on the same tick (Kiln gives the input to one tool at a time).</summary>
    public static void Tick(bool brushInHand, Action wand, Action brush)
    {
        if (brushInHand) { wand(); brush(); }
        else { brush(); wand(); }
    }
}

/// <summary>Keeps the server's copy of the brush in step with the game's (s3-brush review): a wheel change (after a pause) or
/// joining sends it quietly (<see cref="BrushPreset.Sync"/>). A refused or unanswered send goes again, a little later each
/// time, until the server has it, so a later <c>//brush</c> merges onto what the player last chose. A refusal the server
/// will always give (settings it won't take, no permission) stops it. Client tick thread.</summary>
internal sealed class BrushSync(Func<long> clock)
{
    /// <summary>The pause after a wheel change.</summary>
    public const long PauseMs = 1000;

    /// <summary>The first wait after a refusal; it doubles up to <see cref="MaxRetryMs"/>.</summary>
    public const long RetryMs = 2000, MaxRetryMs = 30_000;

    /// <summary>A send with no answer this long goes again.</summary>
    public const long LostMs = 10_000;

    private BrushPreset? pending;
    private long dueAt, sentAt, retry = RetryMs;
    private uint sentId;

    /// <summary>Something waits to reach the server.</summary>
    public bool Pending => pending is not null;

    /// <summary>The wheel changed the brush: send it after a pause.</summary>
    public void Changed(BrushPreset preset) => Queue(preset, clock() + PauseMs);

    /// <summary>Send it now (joining).</summary>
    public void Now(BrushPreset preset) => Queue(preset, clock());

    /// <summary>The server sent its own copy (a <c>//brush</c>): nothing to send.</summary>
    public void Settled()
    {
        pending = null;
        sentId = 0;
    }

    private void Queue(BrushPreset preset, long at)
    {
        pending = preset;
        dueAt = at;
        sentId = 0;
        retry = RetryMs;
    }

    /// <summary>Each tick: sends when due. <paramref name="send"/> answers the request's id (0: not sent).</summary>
    public void Tick(Func<BrushPreset, uint> send)
    {
        if (pending is not { } preset) return;
        long now = clock();
        if (sentId != 0)
        {
            if (now - sentAt < LostMs) return;
            sentId = 0; // no answer: send again
        }
        else if (now < dueAt) return;
        uint id = send(preset);
        if (id == 0) { Later(now); return; }
        sentId = id;
        sentAt = now;
    }

    /// <summary>The server answered request <paramref name="id"/>.</summary>
    public void Answered(uint id, bool ok, RefusalCode code)
    {
        if (id == 0 || id != sentId) return;
        sentId = 0;
        if (ok || code is RefusalCode.BadArguments or RefusalCode.TooLarge or RefusalCode.NoPermission or RefusalCode.TabNotAllowed
                or RefusalCode.UnknownOperation or RefusalCode.ProtocolMismatch)
        {
            pending = null;
            return;
        }
        Later(clock());
    }

    private void Later(long now)
    {
        dueAt = now + retry;
        retry = Math.Min(retry * 2, MaxRetryMs);
    }
}

/// <summary>Where a forwarded <c>//brush</c> puts its settings: the game's Shaper Brush (and its settings file).</summary>
internal interface IShaperBrushHost
{
    /// <summary>The Shaper Brush dabs with <paramref name="preset"/> from now on, and the game keeps it for the next session.</summary>
    void UseBrush(BrushPreset preset);
}

/// <summary>Runs the Shaper Brush while it is held and Shaper mode is off: takes the mouse buttons and Q, so a left click
/// dabs and holding it repeats at the group's brush rate (one dab on its way at a time); Shift, Alt and Q with the wheel
/// change size, strength and height; shows the brush's hint row and publishes <see cref="HeldBrush"/>. Putting the brush
/// away (or turning Shaper mode on) hands everything straight back to the game. Client main thread.</summary>
internal sealed class BrushController : IDisposable
{
    private readonly Func<bool> held;
    private readonly Func<bool> allowed;
    private readonly IShaperSession session;
    private readonly Func<ShaperToolClick?> aim;
    private readonly Action<string> say;
    private readonly Action<BrushPreset> save;
    private readonly BrushSync sync;
    private readonly ShaperHintBoard hints;
    private readonly Action<Action> post;
    private readonly Func<long> clock;
    private readonly HeldInput input;
    private readonly BrushDabGate gate;
    private readonly BrushDabTool tool;
    private readonly ShaperClickRouter clicks;
    private readonly HintOnce refusals = new(quietMs: 1500);
    private readonly HashSet<uint> historyRequests = [];
    private BrushPreset preset;
    private string? shownStatus;
    private bool published;
    private volatile bool qDown;

    /// <param name="held">The brush is in the hand.</param>
    /// <param name="allowed">Connected, allowed to use Shaper, and Shaper mode off.</param>
    /// <param name="session">Where dabs go.</param>
    /// <param name="aim">This tick's aim, with its view ray; null without one.</param>
    /// <param name="preset">The settings to start with (the settings file's, else the default).</param>
    /// <param name="say">Tells the player something (a refused dab), in plain words.</param>
    /// <param name="save">Keeps the settings in the game's settings file (when a wheel change goes to the server).</param>
    /// <param name="log">A debug line.</param>
    /// <param name="inputs">Kiln's tool input (tests: a fake).</param>
    /// <param name="hints">The hint board (tests: their own).</param>
    /// <param name="post">Runs on the client main thread (tests: now).</param>
    /// <param name="clock">Milliseconds.</param>
    public BrushController(Func<bool> held, Func<bool> allowed, IShaperSession session, Func<ShaperToolClick?> aim, BrushPreset preset,
        Action<string> say, Action<BrushPreset> save, Action<string> log, IToolInputSource? inputs = null, ShaperHintBoard? hints = null,
        Action<Action>? post = null, Func<long>? clock = null)
    {
        this.held = held;
        this.allowed = allowed;
        this.session = session;
        this.aim = aim;
        this.preset = preset;
        this.say = say;
        this.save = save;
        this.hints = hints ?? ShaperHints.Board;
        this.post = post ?? (a => GameClient.Post(a));
        this.clock = clock ?? (() => Environment.TickCount64);
        sync = new BrushSync(this.clock);
        session.Result += SyncAnswered;
        session.Refusal += SyncRefused;
        gate = new BrushDabGate(session, this.clock, Refused);
        tool = new BrushDabTool(gate, new PanelDraft("brush", Parameters: Settings(preset)), ShaperLocale.Get("ops.items.shaper_brush.name"));
        clicks = new ShaperClickRouter(() => Active ? tool : null, _ => { }, say);
        input = new HeldInput(ShaperBrushItem.Item.DisplayName, inputs ?? KilnToolInput.Instance, hold => BrushInput.Options(hold, OnKey, OnEnd), OnListen, log,
            this.clock);
    }

    /// <summary>The brush is in the hand and may be used (the aim follows the crosshair).</summary>
    public bool Held { get; private set; }

    /// <summary>Held, and its input is taken: clicks dab.</summary>
    public bool Active => Held && input.Active;

    /// <summary>What it does now, wheel changes included.</summary>
    public BrushPreset Preset => preset;

    private static Dictionary<string, string> Settings(BrushPreset p) =>
        p.Write(new ShaperArgs()).Items.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);

    /// <summary>Sends the game's copy to the server (joining).</summary>
    public void SyncNow() => sync.Now(preset);

    private uint SendSync(BrushPreset p)
    {
        save(p);
        return session.Send("brush", p.Write(new ShaperArgs()).Set(BrushPreset.SetKey, BrushPreset.Sync));
    }

    private void SyncAnswered(ShaperResult r)
    {
        sync.Answered(r.Id, r.Ok, RefusalCode.None);
        if (historyRequests.Remove(r.Id)) say(r.Text);
    }

    private void SyncRefused(ShaperRefusal r)
    {
        sync.Answered(r.Id, false, r.Code);
        if (historyRequests.Remove(r.Id)) say(r.Text);
    }

    /// <summary>Dabs with <paramref name="next"/> from now on (a <c>//brush</c>, the panel, the settings file).</summary>
    public void Use(BrushPreset next)
    {
        preset = next;
        sync.Settled(); // the server's own copy
        tool.Use(Settings(next));
        if (Held) ShowHints();
        Publish();
    }

    /// <summary>Each client tick: starts, runs or stops the brush.</summary>
    public void Tick()
    {
        Held = held() && allowed();
        gate.Tick();
        sync.Tick(SendSync);
        if (!Held)
        {
            Stop();
            return;
        }
        input.Ensure();
        ShowHints();
        if (clicks.Holding) clicks.Tick(clock(), input.IsDown(ShaperInput.Left), aim);
        Publish();
    }

    private void ShowHints()
    {
        if (shownStatus == preset.Status) return;
        hints.Show(BrushInput.HintOwner, BrushInput.Hints(preset));
        shownStatus = preset.Status;
    }

    private void Publish()
    {
        bool active = Active;
        HeldBrush.Set(active, active && (clicks.Holding || gate.Waiting), preset, tool.Settings, tool.Lift, active ? aim() : null, tool.Stroke);
        published = true;
    }

    // Tool input (its own thread): the left button dabs on the main thread; Q only counts as held.
    private void OnKey(KeyPress k)
    {
        if (k.Code == ShaperInput.Q) { qDown = k.Down; return; }
        if (k.Down && !k.Repeat && !k.Captured && !k.TextInput &&
            ShaperHotkeys.Map(k.Code, k.Mods) is { Kind: HotkeyKind.Immediate, Op: "undo" or "redo" } key)
        {
            post(() => History(key.Op));
            return;
        }
        if (k.Code != ShaperInput.Left) return;
        if (!k.Down) { post(() => clicks.Release(ShaperInput.Left)); return; }
        if (k.Repeat || k.Captured) return;
        post(Press);
    }

    private void History(string op)
    {
        if (!Active) return;
        clicks.Stop(); // ends the stroke and prevents another repeat from immediately smoothing over the undo
        Publish();
        gate.AfterDab(() =>
        {
            if (!Active || !session.Connected) return;
            uint id = session.Send(op);
            if (id != 0) historyRequests.Add(id);
            else say(ShaperLocale.Get("ops.held.server_unreachable"));
        });
    }

    private void Press()
    {
        if (!Active) return;
        clicks.Press(ShaperInput.Left, aim(), clock(), session.Grant.StrokesPerSecond);
        Publish();
    }

    // The key listener (its own thread): Shift, Alt or Q with the wheel is the brush's; anything else is the game's.
    private bool OnListen(KeyPress k)
    {
        if (!k.Down || !input.Active) return false;
        bool q = qDown;
        int steps = BrushInput.WheelSteps(k.VirtualKey, k.Mods, q, k.Captured || k.TextInput);
        if (steps == 0) return false;
        var mods = k.Mods;
        post(() => Wheel(steps, mods, q));
        return true;
    }

    private void Wheel(int steps, KeyMods mods, bool q)
    {
        if (!Active || !tool.TryWheel(steps, mods, q)) return;
        if (BrushPreset.Read(tool.Settings) is { } next && next != preset)
        {
            preset = next;
            sync.Changed(next);
        }
        ShowHints();
        Publish();
    }

    private void OnEnd(ToolInputEnd why) => post(() =>
    {
        input.Ended();
        clicks.Stop();
        qDown = false;
    });

    // A refused dab: the ground hint is the game's own (once per stroke); Busy never comes here; the rest once in a while.
    private void Refused(ShaperRefusal r)
    {
        if (r.Code == RefusalCode.Nothing) return;
        if (refusals.Show(r.Text, clock())) say(r.Text);
    }

    /// <summary>Hands the buttons, Q and the wheel back to the game and takes the hint row away (the brush left the hand,
    /// Shaper mode turned on).</summary>
    public void Stop()
    {
        input.Stop();
        clicks.Stop();
        qDown = false;
        if (shownStatus is not null) hints.Hide(BrushInput.HintOwner);
        shownStatus = null;
        if (published) HeldBrush.Set(false, false, preset, tool.Settings, tool.Lift, null, tool.Stroke);
        published = false;
    }

    public void Dispose()
    {
        Stop();
        gate.Dispose();
        historyRequests.Clear();
        Held = false;
        session.Result -= SyncAnswered;
        session.Refusal -= SyncRefused;
    }
}
