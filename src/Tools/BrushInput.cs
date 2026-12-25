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

    /// <summary>The tool-input options while the brush is held: the mouse buttons, Q (held for height) and Alt (held for strength; the
    /// game's Alt changes the shortcut bar, which put the brush away). The hotbar and the plain wheel stay the game's; Shift, Alt
    /// and Q with the wheel come through a key listener (<see cref="WheelSteps"/>).
    /// <paramref name="holdActions"/> also holds the game's attack and aim, whatever they are bound to (where Kiln can).</summary>
    public static ToolInputOptions Options(bool holdActions, Action<KeyPress> onKey, Action<ToolInputEnd> onEnd) =>
        Options(holdActions, onKey, onEnd, sampleKey: null);

    /// <param name="backKey">Also taken while a sample can be gone back from (Esc); null or no key: it stays the game's.</param>
    internal static ToolInputOptions Options(bool holdActions, Action<KeyPress> onKey, Action<ToolInputEnd> onEnd, KeyChord? sampleKey,
        KeyChord? backKey = null)
    {
        var chords = new List<KeyChord>
        {
            new(ShaperInput.Z, KeyMods.Ctrl),
            new(ShaperInput.Y, KeyMods.Ctrl),
        };
        if (sampleKey is { IsNone: false } sk && sk.VirtualKey < 0x100 &&
            sk.VirtualKey is not (ShaperInput.Left or ShaperInput.Right or ShaperInput.Q) && !chords.Contains(sk))
            chords.Add(sk);
        if (backKey is { } back && CanTake(back) && !chords.Contains(back)) chords.Add(back);
        return new()
        {
            DisplayName = ShaperLocale.Get("ops.held.brush_input"),
            Pointer = true,
            Wheel = false,
            Hotbar = false,
            Keys = [ShaperInput.Q, ShaperInput.Alt],
            Chords = chords,
            // Ctrl is also the game's evade key; holding only the chord's Z/Y would still evade (as in Shaper mode).
            HoldActions = holdActions ? [GameAction.PrimaryAttack, GameAction.SecondaryAttack, GameAction.Dodge] : [],
            OnKey = onKey,
            OnEnd = onEnd,
        };
    }

    /// <summary>Whether <paramref name="back"/> can be the brush's way back: a key or button of its own, not the wheel, a
    /// click, Q, undo or redo.</summary>
    internal static bool CanTake(KeyChord back) =>
        !back.IsNone && back.VirtualKey is < 0x100 and not (ShaperInput.Left or ShaperInput.Right or ShaperInput.Q)
        && back is not { Mods: KeyMods.Ctrl, VirtualKey: ShaperInput.Z or ShaperInput.Y };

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
    public static ShaperHintRow Hints(BrushPreset preset) => Hints(preset, sampleKey: null);

    internal static ShaperHintRow Hints(BrushPreset preset, KeyChord? sampleKey) => Hints(preset, sampleKey, null);

    /// <summary>The row with the mode key's hint last (level-grass, Echo D. Void: "Tab is only for the Shaper tool, not the
    /// brush?"): the typed //brush has no ring or G of its own; <paramref name="modeKey"/> turns Shaper mode on, where they are.
    /// Null or empty: no such hint (no mode key).</summary>
    internal static ShaperHintRow Hints(BrushPreset preset, KeyChord? sampleKey, string? modeKey, string? backKey = null)
    {
        var hints = new List<ShaperHint>
        {
            ShaperHint.Left(ShaperLocale.Get("ops.held.brush.shape")),
            ShaperHint.Wheel(ShaperLocale.Get("ops.held.brush.size"), "Shift") with { Spare = 1 }, // (Spare: how early a full row loses it)
            ShaperHint.Wheel(ShaperLocale.Get("ops.held.brush.strength"), "Alt") with { Spare = 4 },
            ShaperHint.Wheel(ShaperLocale.Get("ops.held.brush.height"), "Q") with { Spare = 3 },
            ShaperHint.Press("Ctrl+Z", ShaperLocale.Get("ops.held.brush.undo")) with { Spare = 6 },
            ShaperHint.Press("Ctrl+Y", ShaperLocale.Get("ops.held.brush.redo")) with { Spare = 7 },
        };
        if (sampleKey is { IsNone: false, VirtualKey: <= 0x103 } sk)
            hints.Add(ShaperHint.Press(sk.ToString(), TerrainSampleText.HintLabel()) with { Spare = 5 });
        if (!string.IsNullOrWhiteSpace(modeKey)) hints.Add(ShaperHint.Press(modeKey, ShaperLocale.Get("ops.held.brush.ring")) with { Spare = 2 });
        if (!string.IsNullOrWhiteSpace(backKey)) hints.Add(ShaperHint.Press(backKey, ShaperLocale.Get("hints.escape.short.back")));
        return new(hints, Status: preset.Status, Priority: ShaperHints.ItemPriority);
    }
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

/// <summary>Keeps the server's copy of each numbered brush in step with the game's (s3-brush review): a wheel change (after a
/// pause) or joining sends it quietly (<see cref="BrushPreset.Sync"/>). What waits is kept by number, and one send is on its
/// way at a time. A refused or unanswered send goes again, a little later each time, until the server has it, so a later
/// <c>//brush</c> merges onto what the player last chose. A refusal the server will always give (settings it won't take, no
/// permission) stops it. Client tick thread.</summary>
internal sealed class BrushSync(Func<long> clock)
{
    /// <summary>The pause after a wheel change.</summary>
    public const long PauseMs = 1000;

    /// <summary>The first wait after a refusal; it doubles up to <see cref="MaxRetryMs"/>.</summary>
    public const long RetryMs = 2000, MaxRetryMs = 30_000;

    /// <summary>A send with no answer this long goes again.</summary>
    public const long LostMs = 10_000;

    private sealed class Waits
    {
        public required BrushPreset Preset;
        public long DueAt, Retry = RetryMs;
        public bool Kept; // in the settings file
    }

    private readonly SortedDictionary<int, Waits> pending = [];
    private int sentNumber;
    private long sentAt;
    private uint sentId;

    /// <summary>Something waits to reach the server.</summary>
    public bool Pending => pending.Count > 0;

    /// <summary>The wheel changed brush <paramref name="number"/>: send it after a pause.</summary>
    public void Changed(int number, BrushPreset preset) => Queue(number, preset, clock() + PauseMs);

    /// <summary>Send it now (joining).</summary>
    public void Now(int number, BrushPreset preset) => Queue(number, preset, clock());

    /// <summary>The server sent its own copy (a <c>//brush</c>): nothing to send.</summary>
    public void Settled(int number)
    {
        pending.Remove(number);
        if (sentNumber == number) sentId = 0;
    }

    private void Queue(int number, BrushPreset preset, long at)
    {
        pending[number] = new Waits { Preset = preset, DueAt = at };
        if (sentNumber == number) sentId = 0; // the send on its way is out of date: its answer counts for nothing
    }

    /// <summary>Each tick: keeps what is due in the settings file (<paramref name="keep"/>, once per change, whatever the
    /// server does), then sends the next. <paramref name="send"/> answers the request's id (0: not sent, so later; null: this
    /// server takes none of it, so forget it).</summary>
    public void Tick(Action<int, BrushPreset> keep, Func<int, BrushPreset, uint?> send)
    {
        if (pending.Count == 0) return;
        long now = clock();
        foreach (var (n, w) in pending)
            if (!w.Kept && w.DueAt <= now)
            {
                w.Kept = true;
                keep(n, w.Preset);
            }
        if (sentId != 0)
        {
            if (now - sentAt < LostMs) return;
            sentId = 0; // no answer: send again, after the others that wait
            if (pending.TryGetValue(sentNumber, out var lost)) lost.DueAt = now;
        }
        int number = 0;
        foreach (var (n, w) in pending)
            if (w.DueAt <= now && (number == 0 || w.DueAt < pending[number].DueAt)) number = n;
        if (number == 0) return;
        var waits = pending[number];
        uint? id = send(number, waits.Preset);
        if (id is null) { pending.Remove(number); return; }
        if (id == 0) { Later(waits, now); return; }
        sentNumber = number;
        sentId = id.Value;
        sentAt = now;
    }

    /// <summary>The server answered request <paramref name="id"/>.</summary>
    public void Answered(uint id, bool ok, RefusalCode code)
    {
        if (id == 0 || id != sentId) return;
        sentId = 0;
        if (!pending.TryGetValue(sentNumber, out var waits)) return;
        if (ok || code is RefusalCode.BadArguments or RefusalCode.TooLarge or RefusalCode.NoPermission or RefusalCode.TabNotAllowed
                or RefusalCode.UnknownOperation or RefusalCode.ProtocolMismatch)
        {
            pending.Remove(sentNumber);
            return;
        }
        Later(waits, clock());
    }

    private static void Later(Waits waits, long now)
    {
        waits.DueAt = now + waits.Retry;
        waits.Retry = Math.Min(waits.Retry * 2, MaxRetryMs);
    }
}

/// <summary>Where a forwarded <c>//brush</c> puts its settings: the game's Shaper Brushes (and its settings file).</summary>
internal interface IShaperBrushHost
{
    /// <summary>Shaper Brush <paramref name="number"/> dabs with <paramref name="preset"/> from now on, and the game keeps it for
    /// the next session.</summary>
    void UseBrush(int number, BrushPreset preset);
}

/// <summary>Runs the Shaper Brush while one is held and Shaper mode is off: takes the mouse buttons and Q, so a left click
/// dabs and holding it repeats at the group's brush rate (one dab on its way at a time); Shift, Alt and Q with the wheel
/// change size, strength and height; shows the brush's hint row and publishes <see cref="HeldBrush"/>. Each numbered brush
/// has its own setup; the one in the hand is the one that dabs and changes. Putting the brush away (or turning Shaper mode
/// on) hands everything straight back to the game. Client main thread.</summary>
internal sealed class BrushController : IDisposable
{
    private readonly Func<int> held;
    private readonly Func<bool> allowed;
    private readonly IShaperSession session;
    private readonly Func<ShaperToolClick?> aim;
    private readonly Action<string> say, tell;
    private readonly Action<int, BrushPreset> save;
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
    private readonly Func<KeyChord>? sampleKey;
    private readonly Func<string?>? modeKey; // level-grass: the Shaper mode key, for the ring hint
    private readonly Func<bool>? overlayOpen; // Kiln's menu or a window has the mouse: a held stroke ends
    private readonly Func<(KeyChord Key, string Label)>? backKey; // what goes back from a sample, and its name
    private readonly Action<string>? onBack;
    private readonly Action<bool, bool>? onSampleKey;
    private readonly Func<bool>? sampleBlocksPaint;
    private readonly Action? onPaintStart;
    private readonly Action? onInputEnded;
    private BrushPreset preset; // of brush `number`
    private int number = 1; // the brush the tool, hints and HeldBrush are about: the last one in the hand
    private readonly BrushPreset?[] presets = new BrushPreset?[ShaperBrushItem.Count]; // by number - 1; null: never set up
    private readonly int[] lifts = new int[ShaperBrushItem.Count]; // Q+wheel height, by number - 1
    private string changeName = "";
    private bool changeSampled; // Replace: the last sample filled what it changes, the next one what it becomes
    private BrushPreset? beforeSample; // what a sample switched to Paint; the back key returns to it until the next dab
    private KeyChord backTaken = KeyChord.None; // the back key while this input has it; else it is the game's
    private long activeSampleKeyBits;
    private int sampleContextVersion;
    private string? shownStatus;
    private bool published;
    private readonly Func<int, BrushPreset, uint?> sendSync; // made once: Tick runs 60 times a second, the brush in the hand or not
    private bool running; // in the hand and ticking: only then is the end of its input news for the sample
    private volatile bool qDown, sampleKeyDown;

    private KeyChord ActiveSampleKey
    {
        get
        {
            long bits = Volatile.Read(ref activeSampleKeyBits);
            return new KeyChord((uint)bits, (KeyMods)(int)(bits >> 32));
        }
        set => Volatile.Write(ref activeSampleKeyBits, ((long)(int)value.Mods << 32) | value.VirtualKey);
    }

    /// <param name="held">The number of the brush in the hand (0: none).</param>
    /// <param name="allowed">Connected, allowed to use Shaper, and Shaper mode off.</param>
    /// <param name="session">Where dabs go.</param>
    /// <param name="aim">This tick's aim, with its view ray; null without one.</param>
    /// <param name="preset">Number 1's settings to start with (the settings file's, else the default).</param>
    /// <param name="say">Tells the player why something was turned down (a dab), in plain words.</param>
    /// <param name="tell">Tells the player what became of an undo or a redo (null: <paramref name="say"/>).</param>
    /// <param name="save">Keeps a brush's settings in the game's settings file (when a change goes to the server).</param>
    /// <param name="log">A debug line.</param>
    /// <param name="inputs">Kiln's tool input (tests: a fake).</param>
    /// <param name="hints">The hint board (tests: their own).</param>
    /// <param name="post">Runs on the client main thread (tests: now).</param>
    /// <param name="clock">Milliseconds.</param>
    /// <param name="stored">The settings of the numbers above 1 that the settings file has.</param>
    public BrushController(Func<int> held, Func<bool> allowed, IShaperSession session, Func<ShaperToolClick?> aim, BrushPreset preset,
        Action<string> say, Action<int, BrushPreset> save, Action<string> log, IToolInputSource? inputs = null, ShaperHintBoard? hints = null,
        Action<Action>? post = null, Func<long>? clock = null, Func<KeyChord>? sampleKey = null,
        Action<bool, bool>? onSampleKey = null, Func<bool>? sampleBlocksPaint = null, Action? onPaintStart = null,
        Action? onInputEnded = null, Func<string?>? modeKey = null, Func<bool>? overlayOpen = null,
        Func<(KeyChord Key, string Label)>? backKey = null, Action<string>? onBack = null, Action<string>? tell = null,
        IReadOnlyDictionary<int, BrushPreset>? stored = null)
    {
        presets[0] = preset;
        foreach (var (n, p) in stored ?? new Dictionary<int, BrushPreset>())
            if (n is > 1 and <= ShaperBrushItem.Count) presets[n - 1] = p;
        this.backKey = backKey;
        this.onBack = onBack;
        this.modeKey = modeKey;
        this.overlayOpen = overlayOpen;
        this.held = held;
        this.allowed = allowed;
        this.session = session;
        this.aim = aim;
        this.preset = preset;
        this.say = say;
        this.tell = tell ?? say;
        this.save = save;
        this.hints = hints ?? ShaperHints.Board;
        this.post = post ?? (a => GameClient.Post(a));
        this.clock = clock ?? (() => Environment.TickCount64);
        this.sampleKey = sampleKey;
        this.onSampleKey = onSampleKey;
        this.sampleBlocksPaint = sampleBlocksPaint;
        this.onPaintStart = onPaintStart;
        this.onInputEnded = onInputEnded;
        ActiveSampleKey = sampleKey?.Invoke() ?? KeyChord.None;
        sync = new BrushSync(this.clock);
        sendSync = SendSync;
        session.Result += SyncAnswered;
        session.Refusal += SyncRefused;
        gate = new BrushDabGate(session, this.clock, Refused);
        tool = new BrushDabTool(gate, new PanelDraft("brush", Parameters: Settings(preset)), ShaperLocale.Get("ops.items.shaper_brush.name"));
        clicks = new ShaperClickRouter(() => Active ? tool : null, _ => { }, say);
        input = new HeldInput(ShaperBrushItem.Item.DisplayName, inputs ?? KilnToolInput.Instance,
            hold => BrushInput.Options(hold, OnKey, OnEnd, this.sampleKey is null ? null : ActiveSampleKey, backTaken), OnListen, log, this.clock);
    }

    /// <summary>The brush is in the hand and may be used (the aim follows the crosshair).</summary>
    public bool Held { get; private set; }

    /// <summary>Held, and its input is taken: clicks dab.</summary>
    public bool Active => Held && input.Active;

    /// <summary>What it does now, wheel changes included.</summary>
    public BrushPreset Preset => preset;

    /// <summary>Which brush that is.</summary>
    public int Number => number;

    /// <summary>What brush <paramref name="n"/> does.</summary>
    public BrushPreset PresetOf(int n) => presets[n - 1] ?? BrushPreset.Default;

    internal string SampleContextToken => $"{sampleContextVersion}|{preset.Kind}|{preset.Pattern}|{preset.From}";

    /// <summary>Stops an active held paint repeat without giving up the held brush.</summary>
    internal void StopHold()
    {
        clicks.Stop();
        Publish();
    }

    /// <summary>Applies a validated sampled terrain material into the held Shaper Brush, preserving active material mixes rather than
    /// overwriting them silently. Raise, Paint and Replace take it (Replace what it changes first, then what it becomes); Dig, Smooth
    /// and Level have no material, so they become Paint.</summary>
    internal TerrainSampleOutcome ApplySampledMaterial(TerrainSampleMatch sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        if (sample.Material == 0)
            return TerrainSampleOutcome.Rejected(TerrainSampleText.InvalidMaterial(0));
        string before = preset.Kind;
        bool takes = ShaperPanel.TakesMaterial(before), change = before == "replace" && !changeSampled;
        if (!change && ShaperPanel.IsMixPattern(preset.Pattern))
        {
            var preserved = new SampledMaterialNotice(sample.Material, sample.Name,
                TerrainSampleHud.SwatchFor(sample.Material), sample.Icon, MixPreserved: true);
            return TerrainSampleOutcome.PreservedMix(preserved);
        }
        if (!takes) beforeSample = preset; // a second sample before the first dab still goes back to the first tool
        string id = sample.Material.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var next = change ? preset with { From = id }
            : before is "add" or "replace" ? preset with { Pattern = id }
            : preset with { Kind = "paint", Pattern = id, From = null, Y = null };
        changeSampled = change;
        Keep(next);
        tool.Use(Settings(next));
        sync.Changed(number, next);
        if (Held) ShowHints();
        Publish();
        // sample-review: the same cue as in Shaper mode when the sample switched the tool ("Now on Paint with Clay. Esc: back
        // to Level."). Esc is only taken from the game while there is something to go back to (Tick).
        var from = before is "add" or "replace" ? null : beforeSample;
        var notice = new SampledMaterialNotice(sample.Material, sample.Name,
            TerrainSampleHud.SwatchFor(sample.Material), sample.Icon, MixPreserved: false,
            SwitchedFrom: from is { } first ? ShaperToolText.BrushName(first.Kind) : null, BackKey: from is null ? null : BackKey()?.Label);
        if (change)
        {
            changeName = sample.Name;
            notice = notice with { For = ShaperLocale.Get("panel.material.change"), Says = TerrainSampleText.Change(sample.Name, ShaperLocale.Key("sample")) };
        }
        else if (before == "replace")
            notice = notice with { For = ShaperLocale.Get("panel.material.into"), Says = TerrainSampleText.Into(changeName, sample.Name) };
        else if (before == "add")
            notice = notice with { For = ShaperToolText.BrushName(before), Says = TerrainSampleText.SampledFor(sample.Name, ShaperToolText.BrushName(before)) };
        return TerrainSampleOutcome.Ok(notice);
    }

    /// <summary>The key that goes back from a sample; null when it is unbound, can't be taken here (the wheel) or is the
    /// eyedropper's own.</summary>
    private (KeyChord Key, string Label)? BackKey() =>
        backKey?.Invoke() is { } b && BrushInput.CanTake(b.Key) && b.Key != ActiveSampleKey ? b : null;

    /// <summary>The back key: the tool, its materials and height from before the sample; the size and strength stay as they are now.</summary>
    private void GoBack(KeyChord pressed)
    {
        Follow();
        if (!Active || beforeSample is not { } was || pressed != backTaken) return;
        beforeSample = null;
        onPaintStart?.Invoke(); // a sample still on its way must not switch to Paint again
        clicks.Stop();
        Keep(preset with { Kind = was.Kind, Pattern = was.Pattern, From = was.From, Y = was.Y });
        tool.Use(Settings(preset));
        sync.Changed(number, preset);
        ShowHints();
        Publish();
        onBack?.Invoke(ShaperToolText.BrushName(was.Kind));
    }

    private static Dictionary<string, string> Settings(BrushPreset p) =>
        p.Write(new ShaperArgs()).Items.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);

    /// <summary>Sends the game's copies to the server (joining): number 1, and each other one that has been set up.</summary>
    public void SyncNow()
    {
        for (int n = 1; n <= ShaperBrushItem.Count; n++)
            if (n == 1 || presets[n - 1] is not null) sync.Now(n, PresetOf(n));
    }

    // A server without numbered brushes keeps only number 1: the others stay in the game's settings file.
    private uint? SendSync(int n, BrushPreset p)
    {
        var args = p.Write(new ShaperArgs()).Set(BrushPreset.SetKey, BrushPreset.Sync);
        if (n > 1)
        {
            if ((session.ServerCan & ServerCan.NumberedBrushes) == 0) return null;
            args.Set(BrushPreset.NumberKey, n);
        }
        return session.Send("brush", args);
    }

    private void Keep(BrushPreset next) => presets[number - 1] = preset = next;

    // The hand holds another brush than the one the tool is set up for: it gets its own setup first, so nothing goes out with
    // another brush's. A running stroke ends, and a sample's way back is forgotten with it.
    private void Switch(int next)
    {
        clicks.Stop();
        lifts[number - 1] = tool.Lift;
        number = next;
        preset = PresetOf(next);
        tool.Lift = lifts[next - 1];
        tool.Use(Settings(preset));
        beforeSample = null;
        changeSampled = false;
        sampleContextVersion++;
        shownStatus = null;
        if (Held) ShowHints();
        Publish();
    }

    // Input comes between ticks: the hand may have changed since the last one.
    private void Follow()
    {
        if (Held && held() is var now && now > 0 && now != number) Switch(now);
    }

    private void SyncAnswered(ShaperResult r)
    {
        sync.Answered(r.Id, r.Ok, RefusalCode.None);
        if (historyRequests.Remove(r.Id)) (r.Ok ? tell : say)(r.Text);
    }

    private void SyncRefused(ShaperRefusal r)
    {
        sync.Answered(r.Id, false, r.Code);
        if (historyRequests.Remove(r.Id)) say(ShaperToasts.Words(r));
    }

    /// <summary>Brush <paramref name="n"/> dabs with <paramref name="next"/> from now on (a <c>//brush</c>, the panel). Another
    /// brush than the one in the hand is only kept.</summary>
    public void Use(BrushPreset next, int n = 1)
    {
        presets[n - 1] = next;
        sync.Settled(n); // the server's own copy
        if (n != number) return;
        preset = next;
        beforeSample = null;
        changeSampled = false;
        sampleContextVersion++;
        tool.Use(Settings(next));
        if (Held) ShowHints();
        Publish();
    }

    /// <summary>Each client tick: starts, runs or stops the brush.</summary>
    public void Tick()
    {
        int inHand = allowed() ? held() : 0;
        Held = inHand > 0;
        gate.Tick();
        if (Held && inHand != number) Switch(inHand);
        sync.Tick(save, sendSync);
        if (!Held)
        {
            Stop();
            return;
        }
        running = true;
        if (sampleKey is not null && !sampleKeyDown && !qDown && !clicks.Holding && !input.IsDown(ShaperInput.Left))
        {
            var nextSample = sampleKey();
            if (nextSample != ActiveSampleKey)
            {
                ActiveSampleKey = nextSample;
                TakeAnew();
            }
        }
        // The back key is the brush's only while there is something to go back to, and until its own release.
        var back = beforeSample is null ? KeyChord.None : BackKey()?.Key ?? KeyChord.None;
        if (back != backTaken && !sampleKeyDown && !qDown && !clicks.Holding && !input.IsDown(ShaperInput.Left) &&
            (backTaken.IsNone || !input.IsDown(backTaken.VirtualKey)))
        {
            backTaken = back;
            TakeAnew();
        }
        input.Ensure();
        ShowHints();
        if (clicks.Holding)
        {
            if (sampleBlocksPaint?.Invoke() == true) clicks.Stop();
            else clicks.Tick(clock(), input.IsDown(ShaperInput.Left) && overlayOpen?.Invoke() != true, aim);
        }
        Publish();
    }

    private void ShowHints()
    {
        var currentSample = ActiveSampleKey;
        string? mode = modeKey?.Invoke();
        string key = (sampleKey is null ? preset.Status : preset.Status + "|" + currentSample) + "|" + mode;
        string? back = beforeSample is null ? null : BackKey()?.Label;
        if (back is not null) key += "|" + back;
        if (shownStatus == key) return;
        hints.Show(BrushInput.HintOwner, BrushInput.Hints(preset, sampleKey is null ? null : currentSample, mode, back));
        shownStatus = key;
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
        if (sampleKey is not null)
        {
            var sample = ActiveSampleKey;
            if (!k.Down && sampleKeyDown && !sample.IsNone && k.Code == sample.VirtualKey)
            {
                sampleKeyDown = false;
                post(() => onSampleKey?.Invoke(false, false));
                return;
            }
            if (k.Down && !k.Captured && !k.TextInput && !sample.IsNone && sample.VirtualKey < 0x100 && k.Chord == sample)
            {
                if (k.Repeat) { post(() => { if (Active) onSampleKey?.Invoke(true, true); }); return; }
                sampleKeyDown = true;
                post(() => { if (Active) onSampleKey?.Invoke(true, false); });
                return;
            }
        }
        if (k.Code == ShaperInput.Q) { qDown = k.Down; return; }
        if (k.Down && !k.Repeat && !k.Captured && !k.TextInput &&
            ShaperHotkeys.Map(k.Code, k.Mods) is { Kind: HotkeyKind.Immediate, Op: "undo" or "redo" } key)
        {
            post(() => History(key.Op));
            return;
        }
        if (k.Code != ShaperInput.Left)
        {
            var chord = k.Chord;
            if (k.Down && !k.Repeat && !k.Captured && !k.TextInput) post(() => GoBack(chord));
            return;
        }
        if (!k.Down) { post(() => clicks.Release(ShaperInput.Left)); return; }
        if (k.Repeat || k.Captured) return;
        post(Press);
    }

    private void History(string op)
    {
        if (!Active) return;
        onPaintStart?.Invoke();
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
        Follow();
        if (!Active || sampleBlocksPaint?.Invoke() == true) return;
        onPaintStart?.Invoke();
        var click = aim();
        if (click is not null) { beforeSample = null; changeSampled = false; } // it is used: the back key is the game's again
        clicks.Press(ShaperInput.Left, click, clock(), session.Grant.StrokesPerSecond);
        Publish();
    }

    // The key listener (its own thread): Shift, Alt or Q with the wheel is the brush's; anything else is the game's.
    private bool OnListen(KeyPress k)
    {
        if (!k.Down || !input.Active) return false;
        var sample = ActiveSampleKey;
        if (sampleKey is not null && !k.Captured && !k.TextInput && !sample.IsNone &&
            sample.VirtualKey is >= 0x100 and <= 0x103 && k.Chord == sample)
        {
            post(() =>
            {
                if (!Active) return;
                onSampleKey?.Invoke(true, false);
                onSampleKey?.Invoke(false, false);
            });
            return true;
        }
        bool q = qDown;
        int steps = BrushInput.WheelSteps(k.VirtualKey, k.Mods, q, k.Captured || k.TextInput);
        if (steps == 0) return false;
        var mods = k.Mods;
        post(() => Wheel(steps, mods, q));
        return true;
    }

    private void Wheel(int steps, KeyMods mods, bool q)
    {
        Follow();
        if (!Active || !tool.TryWheel(steps, mods, q)) return;
        if (BrushPreset.Read(tool.Settings) is { } next && next != preset)
        {
            Keep(next);
            sync.Changed(number, next);
        }
        ShowHints();
        Publish();
    }

    // Closed is the brush's own doing (Stop, TakeAnew), which has let go already: this comes a moment later and would take
    // away what the player has pressed since.
    private void OnEnd(ToolInputEnd why)
    {
        if (why == ToolInputEnd.Closed) return;
        post(() =>
        {
            input.Ended();
            LetGo();
            if (running) onInputEnded?.Invoke();
        });
    }

    // Other keys for the input: the next Ensure takes it with them. The caller saw nothing held; a key that went down in
    // between has its release go nowhere, so it doesn't count.
    private void TakeAnew()
    {
        if (!input.Active) return;
        input.Stop();
        LetGo();
    }

    // The input is gone: no click, Q or sample key counts as held any more. The sample is only told while this brush ran:
    // the client asks a brush that isn't in the hand to stop every tick, and Shaper mode's own sample must survive that.
    private void LetGo()
    {
        clicks.Stop();
        qDown = false;
        bool wasSampleDown = sampleKeyDown;
        sampleKeyDown = false;
        if (running && wasSampleDown) onSampleKey?.Invoke(false, false);
    }

    // A refused dab: the ground hint is the game's own (once per stroke); Busy never comes here; the rest once in a while,
    // by its reason: how far a protected object is changes with every dab while the player walks.
    private void Refused(ShaperRefusal r)
    {
        if (r.Code == RefusalCode.Nothing) return;
        if (refusals.Show(r.Code.ToString(), clock())) say(r.Text);
    }

    /// <summary>Hands the buttons, Q and the wheel back to the game and takes the hint row away (the brush left the hand,
    /// Shaper mode turned on).</summary>
    public void Stop()
    {
        input.Stop();
        LetGo();
        if (running) onInputEnded?.Invoke();
        running = false;
        beforeSample = null;
        changeSampled = false;
        backTaken = KeyChord.None;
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
