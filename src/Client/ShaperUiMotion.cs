namespace KilnShaper.Client;

/// <summary>All Shaper motion timings and easing in one place. Times are monotonic milliseconds, never frame counts.</summary>
internal static class ShaperUiMotion
{
    public const long OpenMs = 160, HoverMs = 120, ArcMs = 180, TextMs = 140;
    public static float Ease(float t) { t = Math.Clamp(t, 0, 1); return 1 - (1 - t) * (1 - t) * (1 - t); }
    public static float Progress(long now, long start, long duration) => Ease((float)((double)(now - start) / Math.Max(1, duration)));
    public static float ToastAlpha(long age, long show, long fade) => age < 0 || age > show ? 0 :
        Math.Min(Ease((float)age / TextMs), Ease((float)(show - age) / fade));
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

internal readonly record struct UiTextLayer(string Text, float Alpha);

/// <summary>Retargetable text crossfade. Rapid picks and slider changes fade from the values already visible, not a blank frame.</summary>
internal sealed class UiTextMotion
{
    private readonly Dictionary<string, UiTween> layers = [];
    private string? target;
    public IReadOnlyList<UiTextLayer> Sample(string text, long now)
    {
        if (text != target)
        {
            foreach (var layer in layers.Values) layer.To(0, now, ShaperUiMotion.TextMs);
            if (!layers.TryGetValue(text, out var next)) layers[text] = next = new();
            next.To(1, now, ShaperUiMotion.TextMs); target = text;
        }
        var result = new List<UiTextLayer>();
        foreach (var (value, tween) in layers.ToArray())
        {
            float alpha = tween.At(now);
            if (alpha > .001f) result.Add(new(value, alpha));
            else if (tween.Target == 0) layers.Remove(value);
        }
        return result;
    }
}
