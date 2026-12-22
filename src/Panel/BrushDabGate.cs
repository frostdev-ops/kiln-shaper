using KilnShaper.Client;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.Panel;

/// <summary>The session a panel-armed brush sends through: one dab on its way at a time. Each dab holds the player's one
/// running-change slot for at least a server tick, so at fast repeat rates the next dab would only come back "Your last
/// change is still running" (s2 review 9a40cfe): it is skipped instead, and that Busy answer is never shown. Other
/// refusals of a dab go to <c>refused</c>. A dab that never hears back stops holding the brush after
/// <see cref="LostAfterMs"/>. Everything else passes straight through. Client main thread.</summary>
internal sealed class BrushDabGate(IShaperSession inner, Func<long> clock, Action<ShaperRefusal>? refused,
    Action<BrushDabGate>? pending = null) : IShaperSession, IDisposable
{
    /// <summary>After this long without an answer the dab counts as lost (a dropped connection, a lost reply).</summary>
    public const long LostAfterMs = 5000;
    private readonly object gate = new();
    private uint onItsWay;
    private long sentAt;
    private bool listening, disposed;
    internal bool Pending { get { lock (gate) return onItsWay != 0; } }
    private ShaperArgs? end;
    private Action? afterDab;

    /// <summary>A held-brush history chord waits for the last dab, then runs after its release was sent.</summary>
    internal void AfterDab(Action action)
    {
        lock (gate)
        {
            if (onItsWay != 0) afterDab = action;
            else action();
        }
    }

    /// <summary>Expire a lost reply even when the player stopped dabbing to use a history chord.</summary>
    internal void Tick()
    {
        lock (gate) if (onItsWay != 0 && !Waiting) Stop();
    }

    /// <summary>True while a dab has no answer yet.</summary>
    public bool Waiting { get { lock (gate) return onItsWay != 0 && clock() - sentAt < LostAfterMs; } }

    public uint Send(string op, ShaperArgs? args = null, RequestFlags flags = RequestFlags.None, SelectionWire? selection = null, long seed = 0)
    {
        lock (gate)
        {
            if (disposed) return 0;
            if (op == "brush" && args?.Get(BrushAim.EndKey) == "1")
            {
                // The release can precede the last dab's answer. Keep the listener until it can send the end in order.
                if (onItsWay != 0) { end = args; return 0; }
                return inner.Send(op, args, flags, selection, seed);
            }
            // Swap material before its "Change" material is picked: the server would turn every dab down, naming a typed
            // command's argument. Say what the card says instead, and send nothing.
            if (op == "brush" && args?.Get(ShaperToolIds.Kind) == "replace" && string.IsNullOrEmpty(args.Get(ShaperToolIds.From)))
            {
                refused?.Invoke(new(0, op, RefusalCode.BadArguments, ShaperLocale.Get("panel.enter.pick_from")));
                return 0;
            }
            if (Waiting) return 0;
            if (onItsWay != 0) Stop(); // a timed-out dab: send its queued end before starting another stroke
            uint id = inner.Send(op, args, flags, selection, seed);
            onItsWay = id; sentAt = clock();
            if (id != 0 && !listening)
            {
                inner.Result += Answered; inner.Refusal += Refused; listening = true;
                pending?.Invoke(this); // the panel keeps ticking this gate even after its tool is put away
            }
            if (id == 0) Stop();
            return id;
        }
    }

    private void Answered(ShaperResult r) { lock (gate) if (r.Id == onItsWay) Stop(); }

    private void Refused(ShaperRefusal r)
    {
        lock (gate)
        {
            if (r.Id != onItsWay || onItsWay == 0) return;
            Stop();
        }
        if (r.Code != RefusalCode.Busy) refused?.Invoke(r);
    }

    /// <summary>Nothing on its way: stop listening, so a put-away brush leaves no handler on the session.</summary>
    private void Stop()
    {
        onItsWay = 0;
        if (!listening) return;
        inner.Result -= Answered; inner.Refusal -= Refused; listening = false;
        if (end is { } released)
        {
            end = null;
            if (inner.Connected) inner.Send("brush", released);
        }
        var next = afterDab;
        afterDab = null;
        if (inner.Connected) next?.Invoke();
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            afterDab = null;
            // No client ticks remain to wait for the answer. Cancel before flushing the queued release, so an
            // unfinished dab cannot open a transaction later, after its release has already been handled.
            if (onItsWay != 0 && inner.Connected) inner.Cancel(onItsWay);
            Stop();
        }
    }

    public bool Connected => inner.Connected;
    public ShaperGrant Grant => inner.Grant;
    public ShaperSelectionState Selection => inner.Selection;
    public bool Temporary { get => inner.Temporary; set => inner.Temporary = value; }
    public void PostToTick(Action work) => inner.PostToTick(work);
    public void Cancel(uint id) => inner.Cancel(id);
    public event Action<ShaperGrant>? GrantChanged { add => inner.GrantChanged += value; remove => inner.GrantChanged -= value; }
    public event Action<ShaperSelectionState>? SelectionChanged { add => inner.SelectionChanged += value; remove => inner.SelectionChanged -= value; }
    public event Action<ShaperProgress>? Progress { add => inner.Progress += value; remove => inner.Progress -= value; }
    public event Action<ShaperResult>? Result { add => inner.Result += value; remove => inner.Result -= value; }
    public event Action<ShaperRefusal>? Refusal { add => inner.Refusal += value; remove => inner.Refusal -= value; }
    public event Action<ShaperPreview>? Preview { add => inner.Preview += value; remove => inner.Preview -= value; }
}
