using Kiln;

namespace KilnShaper.Client;

/// <summary>Shaper mode's words (panel-fix): the badge, the key that leaves, and the toasts when T turns it on or off.</summary>
public static class ShaperModeText
{
    public static string On => ShaperLocale.Get("toasts.mode_on");
    public static string Off => ShaperLocale.Get("toasts.mode_off");

    /// <summary>"Shaper mode · Fill &amp; replace": the tool in use, else Select.</summary>
    public static string Badge(string? tool) =>
        ShaperLocale.Get("badge.mode", string.IsNullOrWhiteSpace(tool) ? ShaperLocale.Get("badge.select") : tool.Trim());

    /// <summary>"T to leave", with the mode key as the player bound it.</summary>
    public static string Leave(string key) => (string.IsNullOrWhiteSpace(key) ? "T" : key) + " " + ShaperLocale.Get("badge.leave");
}

/// <summary>Shaper's one toast (panel-fix): short, drawn under the mode badge, and a newer one replaces the older one (Kiln's
/// toasts stack). Shown <see cref="ShowMs"/>, or longer for a long message (1.5.1: <see cref="ShowMsFor"/>), fading out
/// over the last <see cref="FadeMs"/>. Any thread.</summary>
public sealed class ShaperToastSlot
{
    public const long ShowMs = 1800, FadeMs = ShaperUiMotion.TextMs;
    private readonly object gate = new();
    private string? text;
    private long at, show = ShowMs;

    /// <summary>1.5.1: how long <paramref name="message"/> stays: <see cref="ShowMs"/>, or the time to read it (about 14
    /// characters a second) when that is longer, at most 15 s.</summary>
    public static long ShowMsFor(string message) => Math.Clamp(message.Length * 1000L / 14, ShowMs, 15_000);

    /// <summary>Shows <paramref name="message"/> from <paramref name="now"/> (ms), replacing the one showing. Blank: nothing.</summary>
    public void Show(string? message, long now)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        message = message.Trim();
        lock (gate) (text, at, show) = (message, now, ShowMsFor(message));
    }

    /// <summary>The toast showing at <paramref name="now"/> and its opacity (1, then fading to 0); null when none.</summary>
    public (string Text, float Alpha)? At(long now)
    {
        lock (gate)
        {
            if (text is null) return null;
            long age = now - at;
            if (age < 0 || age > show) return null;
            return (text, ShaperUiMotion.ToastAlpha(age, show, FadeMs));
        }
    }
}

/// <summary>Shaper's toast slot the client draws; the panel and the client say what Esc and T did here.</summary>
public static class ShaperToasts
{
    public static ShaperToastSlot Slot { get; } = new();

    /// <summary>Shows <paramref name="message"/> now (blank: nothing). Any thread.</summary>
    public static void Show(string? message) => Slot.Show(message, Environment.TickCount64);
}

internal readonly record struct HudRect(float X0, float Y0, float X1, float Y1);

internal readonly record struct BadgeLayout(HudRect Box, HudRect Icon, HudRect Text, HudRect Key, HudRect Leave);

/// <summary>Shaper mode's badge at the top centre (panel-fix): the mod's icon, "Shaper mode · tool" and "T to leave", with the
/// frostdev ember and gold, under the game's compass; Shaper's toast under it; a faint ember ring on the crosshair. Drawn by
/// the client on the play HUD (the game's menus hide it). Layout is pure for the host tests.</summary>
public static class ShaperModeHud
{
    private static readonly UiTextMotion badgeText = new(), toastText = new();
    private static readonly UiTween badgeWidth = new(), toastWidth = new();
    /// <summary>In UI units from the top: the game's compass ends about here; the badge's top and height; the toast's.</summary>
    public const float CompassBottom = 64, BadgeTop = 84, BadgeHeight = 40, TextSize = 18, KeySize = 13, ToastGap = 8, ToastHeight = 32,
        ToastSize = 15;

    internal static BadgeLayout LayBadge(float width, float u, float textWidth, float keyWidth, float leaveWidth = -1)
    {
        if (leaveWidth < 0) leaveWidth = 64 * u;
        float pad = 12 * u, icon = 28 * u, gap = 10 * u, sep = 16 * u, cap = Math.Max(22 * u, keyWidth + 12 * u);
        float total = pad + icon + gap + textWidth + sep + cap + 6 * u + leaveWidth + pad;
        if (total > width - 24 * u)
        {
            float fit = Math.Max(.001f, (width - 24 * u) / total);
            return LayBadge(width, u * fit, textWidth * fit, keyWidth * fit, leaveWidth * fit);
        }
        float x = width / 2 - total / 2, top = BadgeTop * u, bottom = top + BadgeHeight * u, mid = (top + bottom) / 2;
        var box = new HudRect(x, top, x + total, bottom);
        x += pad;
        var iconBox = new HudRect(x, mid - icon / 2, x + icon, mid + icon / 2);
        x += icon + gap;
        var text = new HudRect(x, mid - TextSize * u / 2, x + textWidth, mid + TextSize * u / 2);
        x += textWidth + sep;
        var key = new HudRect(x, mid - 11 * u, x + cap, mid + 11 * u);
        x += cap + 6 * u;
        var leave = new HudRect(x, mid - KeySize * u / 2, x + leaveWidth, mid + KeySize * u / 2);
        return new(box, iconBox, text, key, leave);
    }

    internal static HudRect LayToast(float width, float u, float textWidth)
    {
        float w = textWidth + 28 * u, top = (BadgeTop + BadgeHeight + ToastGap) * u;
        return new(width / 2 - w / 2, top, width / 2 + w / 2, top + ToastHeight * u);
    }

    /// <summary>The badge (render thread, play HUD).</summary>
    public static void DrawBadge(RenderDraw d, float width, float u, string text, string key, UiImage? icon)
    {
        if (u <= 0 || !float.IsFinite(u)) return;
        string leave = ShaperLocale.Get("badge.leave");
        long now = Environment.TickCount64;
        var layers = badgeText.Sample(text, now);
        // Store widths in UI units, so a resolution or UI-scale change does not distort an in-flight text transition.
        badgeWidth.To(d.MeasureText(text, TextSize * u).Width / u, now, ShaperUiMotion.TextMs);
        var b = LayBadge(width, u, badgeWidth.At(now) * u, d.MeasureText(key, KeySize * u).Width,
            d.MeasureText(leave, KeySize * u).Width);
        u = (b.Icon.Y1 - b.Icon.Y0) / 28;
        d.FillRect(b.Box.X0, b.Box.Y0, b.Box.X1, b.Box.Y1, Slate, 4 * u);
        d.Rect(b.Box.X0, b.Box.Y0, b.Box.X1, b.Box.Y1, Gold, 1.5f * u, 4 * u);
        d.FillRect(b.Box.X0 + 6 * u, b.Box.Y1 - 3 * u, b.Box.X1 - 6 * u, b.Box.Y1 - 1 * u, Ember, u);
        if (icon is not null) d.Image(icon, b.Icon.X0, b.Icon.Y0, b.Icon.X1, b.Icon.Y1);
        else d.FillCircle((b.Icon.X0 + b.Icon.X1) / 2, (b.Icon.Y0 + b.Icon.Y1) / 2, 7 * u, Ember);
        foreach (var layer in layers)
            d.Text(b.Text.X0, (b.Text.Y0 + b.Text.Y1) / 2, FitText(d, layer.Text, TextSize * u, b.Text.X1 - b.Text.X0), Fade(Ink, layer.Alpha), TextSize * u, TextAlign.Left, TextStyle.Shadow, middle: true);
        d.FillRect(b.Key.X0, b.Key.Y0, b.Key.X1, b.Key.Y1, Cream, 3 * u);
        d.Text((b.Key.X0 + b.Key.X1) / 2, (b.Key.Y0 + b.Key.Y1) / 2, key, DarkInk, KeySize * u, TextAlign.Center, TextStyle.Plain, middle: true);
        d.Text(b.Leave.X0, (b.Leave.Y0 + b.Leave.Y1) / 2, leave, Sub, KeySize * u, TextAlign.Left, TextStyle.Shadow, middle: true);
    }

    /// <summary>The toast under the badge (render thread, play HUD).</summary>
    public static void DrawToast(RenderDraw d, float width, float u, string text, float alpha)
    {
        if (u <= 0 || !float.IsFinite(u) || alpha < 0) return;
        long now = Environment.TickCount64;
        var layers = toastText.Sample(text, now);
        float envelope = layers.Count > 1 ? 1 : alpha; // a replacement crossfades; it must not blank the previous message
        toastWidth.To(d.MeasureText(text, ToastSize * u).Width / u, now, ShaperUiMotion.TextMs);
        var r = LayToast(width, u, toastWidth.At(now) * u);
        float lift = (1 - envelope) * 4 * u;
        d.FillRect(r.X0, r.Y0 - lift, r.X1, r.Y1 - lift, Fade(Slate, envelope), 3 * u);
        d.FillRect(r.X0, r.Y0 - lift, r.X0 + 3 * u, r.Y1 - lift, Fade(Ember, envelope));
        foreach (var layer in layers)
            d.Text((r.X0 + r.X1) / 2 + 1.5f * u, (r.Y0 + r.Y1) / 2 - lift,
                FitText(d, layer.Text, ToastSize * u, r.X1 - r.X0 - 28 * u), Fade(Ink, envelope * layer.Alpha), ToastSize * u, TextAlign.Center, TextStyle.Shadow, middle: true);
    }

    /// <summary>A faint ember ring around the screen's centre, where the game's crosshair is: Shaper mode at a glance.</summary>
    public static void DrawCrosshair(RenderDraw d, float width, float height, float u)
    {
        if (u <= 0 || !float.IsFinite(u)) return;
        d.Circle(width / 2, height / 2, 11 * u, CrossTint, 1.5f * u, 32);
    }

    private static string FitText(RenderDraw draw, string text, float size, float width)
    {
        while (text.Length > 0 && draw.MeasureText(text, size).Width > width) text = text[..^1];
        return text;
    }

    private static Color Fade(Color c, float alpha) => new(c.R, c.G, c.B, (byte)Math.Clamp(c.A * alpha, 0, 255));

    private static readonly Color Slate = new(24, 26, 38, 225), Gold = new(214, 172, 92, 255), Ember = new(236, 120, 44, 255),
        Ink = new(255, 248, 232, 255), Sub = new(214, 206, 190, 255), Cream = new(236, 228, 206, 240), DarkInk = new(30, 30, 38, 255),
        CrossTint = new(236, 132, 52, 150);
}
