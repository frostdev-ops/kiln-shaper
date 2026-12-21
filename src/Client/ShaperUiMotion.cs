namespace KilnShaper.Client;

/// <summary>All Shaper motion timings and easing in one place. Times are monotonic milliseconds, never frame counts.</summary>
internal static class ShaperUiMotion
{
    public const long OpenMs = 160, HoverMs = 120, ArcMs = 180, TextMs = 140;
    /// <summary>A press going down (fast) and a click's pulse or ripple (one beat the eye can follow), in milliseconds.</summary>
    public const long PressMs = 70, PulseMs = 420, BreatheMs = 1600;
    /// <summary>A busy spinner's turn and a refusal's shake: the card's status chip and the tool strip share them.</summary>
    public const long SpinMs = 900, ShakeMs = 380;
    public static float Ease(float t) { t = Math.Clamp(t, 0, 1); return 1 - (1 - t) * (1 - t) * (1 - t); }
    /// <summary>A refusal's shake, -1..1: three quick swings that die out over <paramref name="duration"/> from
    /// <paramref name="start"/>; 0 before and after. Callers scale it by their own distance.</summary>
    public static float Shake(long now, long start, long duration = ShakeMs)
    {
        if (start <= 0 || now < start || now - start >= duration) return 0;
        float t = (float)(now - start) / Math.Max(1, duration);
        return MathF.Sin(t * 3 * MathF.Tau) * (1 - t);
    }
    /// <summary>Ease-out with a small overshoot past 1 before settling (a pop): <paramref name="overshoot"/> 0 is a plain ease.</summary>
    public static float EaseOutBack(float t, float overshoot = 1.4f)
    {
        t = Math.Clamp(t, 0, 1) - 1;
        return 1 + t * t * ((overshoot + 1) * t + overshoot);
    }
    /// <summary>Slow at both ends (a crossing or a slide between two places).</summary>
    public static float EaseInOut(float t) { t = Math.Clamp(t, 0, 1); return t < .5f ? 4 * t * t * t : 1 - MathF.Pow(-2 * t + 2, 3) / 2; }
    /// <summary>0 → 1 → 0 over <paramref name="duration"/> from <paramref name="start"/> (a flash or a pulse); 0 before and after.</summary>
    public static float Pulse(long now, long start, long duration = PulseMs)
    {
        if (start <= 0 || now < start || now - start >= duration) return 0;
        float t = (float)(now - start) / Math.Max(1, duration);
        return t < .25f ? Ease(t / .25f) : 1 - Ease((t - .25f) / .75f);
    }
    /// <summary>0 → 1 over <paramref name="duration"/> from <paramref name="start"/>, eased (a ripple's growth); 1 after, 0 before.</summary>
    public static float Since(long now, long start, long duration = PulseMs) =>
        start <= 0 || now < start ? 0 : Progress(now, start, duration);
    /// <summary>A slow 0 → 1 → 0 breath for "this is ready, press it" (period <paramref name="period"/> ms).</summary>
    public static float Breathe(long now, long period = BreatheMs) =>
        .5f - .5f * MathF.Cos((float)(now % Math.Max(1, period) / (double)Math.Max(1, period) * Math.Tau));
    public static float Progress(long now, long start, long duration) => Ease((float)((double)(now - start) / Math.Max(1, duration)));
    public static float ToastAlpha(long age, long show, long fade) => age < 0 || age > show ? 0 :
        Math.Min(Ease((float)age / TextMs), Ease((float)(show - age) / fade));
    /// <summary>1.5.1: how long a message stays up, in seconds: long enough to read (about 14 characters a second after a
    /// moment to notice it), never under <paramref name="least"/> and never over 15. A copy's answer with its notes ("2 large
    /// game pieces were left out...") gets the time it needs; a short one keeps the usual time.</summary>
    public static double ReadSeconds(string? text, double least = 4) =>
        Math.Clamp(1.5 + (text?.Length ?? 0) / 14.0, least, Math.Max(least, 15));
    public static float NearestAngle(float current, float target) => current + ((target - current) % 360 + 540) % 360 - 180;
}

/// <summary>An interruptible ease-out tween. A new target starts at the current value; repeating a target never restarts it.</summary>
internal sealed class UiTween(float initial = 0)
{
    private float from = initial;
    public float Target { get; private set; } = initial;
    private long start, duration = ShaperUiMotion.HoverMs;
    public float At(long now) => from + (Target - from) * ShaperUiMotion.Progress(now, start, duration);
    public float To(float target, long now, long milliseconds = ShaperUiMotion.HoverMs)
    {
        float value = At(now);
        if (target != Target) { from = value; Target = target; start = now; duration = milliseconds; }
        return value;
    }
    public void Snap(float value) { from = Target = value; }
}

/// <summary>What just happened in the panel, for the card, the ring and the tool strip to animate from the same moments.</summary>
internal enum UiSignal
{
    /// <summary>A preview finished building and Enter (or Make change) will place it.</summary>
    PreviewReady,
    /// <summary>A preview started building.</summary>
    PreviewBuilding,
    /// <summary>An edit was placed (the server said yes).</summary>
    Applied,
    /// <summary>The server turned a preview or an edit down, or it failed.</summary>
    Refused,
    /// <summary>The player chose a tool or a variant (ring, card or a number key).</summary>
    ToolPicked,
    /// <summary>A tool was armed for the world (the card handed the world back).</summary>
    ToolArmed,
    /// <summary>A material was picked.</summary>
    MaterialPicked,
}

/// <summary>When each <see cref="UiSignal"/> last fired (monotonic ms) and with what text. Written on the client tick under the
/// panel's lock, read by the card's draw and the render frame under the same lock.</summary>
internal sealed class UiSignals
{
    private readonly long[] at = new long[Enum.GetValues<UiSignal>().Length];
    private readonly string?[] text = new string?[Enum.GetValues<UiSignal>().Length];
    public void Raise(UiSignal signal, long now, string? note = null) { at[(int)signal] = Math.Max(1, now); text[(int)signal] = note; }
    /// <summary>When <paramref name="signal"/> last fired, 0 when never.</summary>
    public long At(UiSignal signal) => at[(int)signal];
    public string? Text(UiSignal signal) => text[(int)signal];
    /// <summary>The signal's pulse right now (<see cref="ShaperUiMotion.Pulse"/>).</summary>
    public float Pulse(UiSignal signal, long now, long duration = ShaperUiMotion.PulseMs) => ShaperUiMotion.Pulse(now, At(signal), duration);
    /// <summary>The newest of <paramref name="signals"/>, or null when none fired.</summary>
    public UiSignal? Latest(params ReadOnlySpan<UiSignal> signals)
    {
        UiSignal? best = null; long when = 0;
        foreach (var s in signals) if (At(s) > when) { when = At(s); best = s; }
        return best;
    }
}

internal readonly record struct UiTextLayer(string Text, float Alpha);

/// <summary>Retargetable text crossfade. Rapid picks and slider changes fade from the values already visible, not a blank frame.</summary>
internal sealed class UiTextMotion
{
    private readonly Dictionary<string, UiTween> layers = [];
    private readonly List<UiTextLayer> shown = [];
    private readonly List<string> gone = [];
    private string? target;
    /// <summary>The layers showing at <paramref name="now"/>. Called every frame, so it allocates nothing once warm: the list
    /// is this motion's own and is refilled by the next call (read it before sampling again).</summary>
    public List<UiTextLayer> Sample(string text, long now)
    {
        if (text != target)
        {
            foreach (var layer in layers.Values) layer.To(0, now, ShaperUiMotion.TextMs);
            if (!layers.TryGetValue(text, out var next)) layers[text] = next = new();
            next.To(1, now, ShaperUiMotion.TextMs); target = text;
        }
        shown.Clear();
        foreach (var (value, tween) in layers)
        {
            float alpha = tween.At(now);
            if (alpha > .001f) shown.Add(new(value, alpha));
            else if (tween.Target == 0) gone.Add(value);
        }
        foreach (var value in gone) layers.Remove(value);
        gone.Clear();
        return shown;
    }
    /// <summary>Only <paramref name="text"/>, fully there: what showed before doesn't fade out of it.</summary>
    public void Snap(string text) { layers.Clear(); layers[text] = new(1); target = text; }
}

/// <summary>The words in a box that comes and goes (the mode badge, the toast): while it is on screen a change crossfades and the
/// box follows the words' width. When it comes back after a gap it has its new words and width at once; it used to flash the
/// words of the last time and cut the new ones with "…" while it grew.</summary>
internal sealed class UiTextBox
{
    private readonly UiTextMotion words = new();
    private readonly UiTween width = new();
    private long? seenAt;

    /// <summary>This frame's layers (<see cref="UiTextMotion.Sample"/>) of <paramref name="text"/>, <paramref name="wide"/> units
    /// wide, and the width the box has now.</summary>
    public List<UiTextLayer> Sample(string text, float wide, long now, out float shown)
    {
        if (seenAt is not { } seen || now - seen > Panel.RingLook.BadgeGapMs) { words.Snap(text); width.Snap(wide); }
        seenAt = now;
        width.To(wide, now, ShaperUiMotion.TextMs);
        shown = width.At(now);
        return words.Sample(text, now);
    }
}
