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

    /// <summary>What turns Shaper mode on and what leaves it, as the badge and the hint rows show it: the mode key, or the chat
    /// commands when the player took its key away ("None to leave" said nothing).</summary>
    public static (string Enter, string Leave) Keys(KeyChord key) =>
        key.IsNone ? (EnterCommand, LeaveCommand) : (key.ToString(), key.ToString());
    /// <summary>The commands that do what the mode key does.</summary>
    public const string EnterCommand = "/sh wand mode", LeaveCommand = "/sh wand off";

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
/// frostdev ember and gold, under the game's compass; Shaper's toast under it. Drawn by the client on the play HUD (the
/// game's menus hide it); the crosshair ring is <see cref="KilnShaper.Preview.AimDrawer.DrawCrosshair"/>. Layout is pure for
/// the host tests.</summary>
public static class ShaperModeHud
{
    private static readonly UiTextMotion badgeText = new(), toastText = new();
    private static readonly UiTween badgeWidth = new(), toastWidth = new();
    /// <summary>In UI units from the top: the game's compass ends about here; the badge's top and height; the toast's. Heights
    /// and text sizes are at Text size 100 %: the text grows with Kiln's Text size and the badge and toast with it
    /// (<see cref="BadgeHeightAt"/>, <see cref="ToastHeightAt"/>).</summary>
    public const float CompassBottom = 64, BadgeTop = 84, BadgeHeight = 40, TextSize = 18, KeySize = 13, ToastGap = 8, ToastHeight = 32,
        ToastSize = 15;

    /// <summary>The badge's and the toast's heights in units at Text size <paramref name="textScale"/> (taller from 100 %).</summary>
    public static float BadgeHeightAt(float textScale) => BadgeHeight * ShaperTextScale.Grow(textScale);
    /// <inheritdoc cref="BadgeHeightAt"/>
    public static float ToastHeightAt(float textScale) => ToastHeight * ShaperTextScale.Grow(textScale);
    /// <summary>Where the toast under the badge ends, in units from the top: Shaper's top HUD ends here.</summary>
    public static float ToastBottom(float textScale) => BadgeTop + BadgeHeightAt(textScale) + ToastGap + ToastHeightAt(textScale);

    internal static BadgeLayout LayBadge(float width, float u, float textWidth, float keyWidth, float leaveWidth = -1, float textScale = 1)
    {
        if (leaveWidth < 0) leaveWidth = 64 * u;
        float ts = ShaperTextScale.Of(textScale), grow = ShaperTextScale.Grow(ts);
        float pad = 12 * u, icon = 28 * u, gap = 10 * u, sep = 16 * u, cap = Math.Max(22 * grow * u, keyWidth + 12 * u);
        float total = pad + icon + gap + textWidth + sep + cap + 6 * u + leaveWidth + pad;
        if (total > width - 24 * u)
        {
            float fit = Math.Max(.001f, (width - 24 * u) / total);
            return LayBadge(width, u * fit, textWidth * fit, keyWidth * fit, leaveWidth * fit, ts);
        }
        float x = width / 2 - total / 2, top = BadgeTop * u, bottom = top + BadgeHeightAt(ts) * u, mid = (top + bottom) / 2;
        var box = new HudRect(x, top, x + total, bottom);
        x += pad;
        var iconBox = new HudRect(x, mid - icon / 2, x + icon, mid + icon / 2);
        x += icon + gap;
        var text = new HudRect(x, mid - TextSize * ts * u / 2, x + textWidth, mid + TextSize * ts * u / 2);
        x += textWidth + sep;
        var key = new HudRect(x, mid - 11 * grow * u, x + cap, mid + 11 * grow * u);
        x += cap + 6 * u;
        var leave = new HudRect(x, mid - KeySize * ts * u / 2, x + leaveWidth, mid + KeySize * ts * u / 2);
        return new(box, iconBox, text, key, leave);
    }

    internal static HudRect LayToast(float width, float u, float textWidth, float textScale = 1)
    {
        float w = textWidth + 28 * u, top = (BadgeTop + BadgeHeightAt(textScale) + ToastGap) * u;
        return new(width / 2 - w / 2, top, width / 2 + w / 2, top + ToastHeightAt(textScale) * u);
    }

    // The badge's motion (render thread only): when it was last drawn, when it entered and when it began to leave, and what
    // it last showed, so it can play its way out after the client stops drawing it.
    private static long badgeSeenAt, badgeEnterAt, badgeLeaveAt, badgeTextAt;
    private static bool badgeLeaving;
    private static string badgeLastText = "", badgeLastKey = "";
    private static UiImage? badgeLastIcon;
    private static float badgeLastWidth, badgeLastU;

    /// <summary>The badge (render thread, play HUD). After a gap (Shaper mode just turned on) it drops in from above.</summary>
    public static void DrawBadge(RenderDraw d, float width, float u, string text, string key, UiImage? icon)
    {
        if (u <= 0 || !float.IsFinite(u)) return;
        long now = Environment.TickCount64;
        if (badgeSeenAt == 0 || now - badgeSeenAt > Panel.RingLook.BadgeGapMs) badgeEnterAt = now;
        else if (badgeLeaving) badgeEnterAt = now - (long)(Panel.RingLook.BadgeEnterMs * LeaveAlpha(now)); // back before it left
        badgeLeaving = false; badgeSeenAt = now; badgeDraws++;
        if (text != badgeLastText) { if (badgeLastText.Length > 0) badgeTextAt = now; badgeLastText = text; }
        badgeLastKey = key; badgeLastIcon = icon; badgeLastWidth = width; badgeLastU = u;
        float t = Panel.RingLook.Linear(now, badgeEnterAt, Panel.RingLook.BadgeEnterMs);
        DrawBadgeAt(d, width, u, text, key, icon, now, ShaperUiMotion.Ease(t),
            -(1 - ShaperUiMotion.EaseOutBack(t)) * Panel.RingLook.BadgeSlideUnits * u);
    }

    /// <summary>Plays the badge out after Shaper mode turns off (<paramref name="modeOn"/> false): it lifts and fades with what
    /// it last showed. Draws nothing in Shaper mode, when the badge was not on screen just before (ShowHud off, a target that
    /// draws its own marker), or while the client still draws the badge itself (a game menu's pause, which the panel also
    /// hears as "off"). Render thread, play HUD, once a frame.</summary>
    public static void DrawLeaving(RenderDraw d, bool modeOn)
    {
        long now = Environment.TickCount64;
        bool drawnSince = badgeDraws != badgeDrawsChecked, turnedOff = badgeModeWasOn && !modeOn;
        badgeDrawsChecked = badgeDraws; badgeModeWasOn = modeOn;
        if (modeOn) { badgeLeaving = false; return; }
        if (badgeLeaving && drawnSince && !turnedOff) { badgeLeaving = false; return; } // the client is still drawing it
        if (!badgeLeaving)
        {
            if (!turnedOff && drawnSince) return;
            if (badgeSeenAt == 0 || now - badgeSeenAt > Panel.RingLook.BadgeGapMs || badgeLeaveAt >= badgeSeenAt) return;
            badgeLeaving = true; badgeLeaveAt = now;
        }
        float t = Panel.RingLook.Linear(now, badgeLeaveAt, Panel.RingLook.BadgeExitMs);
        if (t >= 1 || badgeLastU <= 0) return;
        DrawBadgeAt(d, badgeLastWidth, badgeLastU, badgeLastText, badgeLastKey, badgeLastIcon, now, LeaveAlpha(now),
            -ShaperUiMotion.Ease(t) * Panel.RingLook.BadgeSlideUnits * badgeLastU);
    }
    private static long badgeDraws, badgeDrawsChecked;
    private static bool badgeModeWasOn;

    private static float LeaveAlpha(long now)
    {
        float t = Panel.RingLook.Linear(now, badgeLeaveAt, Panel.RingLook.BadgeExitMs);
        return 1 - t * t;
    }

    private static void DrawBadgeAt(RenderDraw d, float width, float u, string text, string key, UiImage? icon, long now, float alpha, float dy)
    {
        if (alpha <= .001f) return;
        string leave = ShaperLocale.Get("badge.leave");
        float ts = ShaperTextScale.Current, textSize = TextSize * ts, keySize = KeySize * ts;
        var layers = badgeText.Sample(text, now);
        // Store widths in UI units, so a resolution or UI-scale change does not distort an in-flight text transition.
        badgeWidth.To(d.MeasureText(text, textSize * u).Width / u, now, ShaperUiMotion.TextMs);
        var b = LayBadge(width, u, badgeWidth.At(now) * u, d.MeasureText(key, keySize * u).Width,
            d.MeasureText(leave, keySize * u).Width, ts);
        u = (b.Icon.Y1 - b.Icon.Y0) / 28;
        // A tool change brightens the ember line and the edge for a beat.
        float changed = ShaperUiMotion.Pulse(now, badgeTextAt, ShaperUiMotion.PulseMs);
        d.FillRect(b.Box.X0, b.Box.Y0 + dy, b.Box.X1, b.Box.Y1 + dy, Fade(Slate, alpha), 4 * u);
        d.Rect(b.Box.X0, b.Box.Y0 + dy, b.Box.X1, b.Box.Y1 + dy, Fade(Gold, alpha), (1.5f + changed) * u, 4 * u);
        float glow = 1 + 2 * changed;
        d.FillRect(b.Box.X0 + 6 * u, b.Box.Y1 + dy - (2 + glow) * u, b.Box.X1 - 6 * u, b.Box.Y1 + dy - 1 * u, Fade(Ember, alpha), u);
        if (icon is not null) d.Image(icon, b.Icon.X0, b.Icon.Y0 + dy, b.Icon.X1, b.Icon.Y1 + dy, Fade(White, alpha));
        else d.FillCircle((b.Icon.X0 + b.Icon.X1) / 2, (b.Icon.Y0 + b.Icon.Y1) / 2 + dy, 7 * u, Fade(Ember, alpha));
        foreach (var layer in layers)
        {
            // The new tool's name slides in from the right; the old one slides out to the left.
            float slide = (layer.Text == text ? 1 - layer.Alpha : -(1 - layer.Alpha)) * Panel.RingLook.BadgeTextSlideUnits * u;
            d.Text(b.Text.X0 + slide, (b.Text.Y0 + b.Text.Y1) / 2 + dy, FitText(d, layer.Text, textSize * u, b.Text.X1 - b.Text.X0),
                Fade(Ink, alpha * layer.Alpha), textSize * u, TextAlign.Left, TextStyle.Shadow, middle: true);
        }
        d.FillRect(b.Key.X0, b.Key.Y0 + dy, b.Key.X1, b.Key.Y1 + dy, Fade(Cream, alpha), 3 * u);
        d.Text((b.Key.X0 + b.Key.X1) / 2, (b.Key.Y0 + b.Key.Y1) / 2 + dy, key, Fade(DarkInk, alpha), keySize * u, TextAlign.Center, TextStyle.Plain, middle: true);
        d.Text(b.Leave.X0, (b.Leave.Y0 + b.Leave.Y1) / 2 + dy, leave, Fade(Sub, alpha), keySize * u, TextAlign.Left, TextStyle.Shadow, middle: true);
    }

    /// <summary>The toast under the badge (render thread, play HUD).</summary>
    public static void DrawToast(RenderDraw d, float width, float u, string text, float alpha)
    {
        if (u <= 0 || !float.IsFinite(u) || alpha < 0) return;
        long now = Environment.TickCount64;
        var layers = toastText.Sample(text, now);
        float envelope = layers.Count > 1 ? 1 : alpha; // a replacement crossfades; it must not blank the previous message
        float ts = ShaperTextScale.Current, size = ToastSize * ts;
        toastWidth.To(d.MeasureText(text, size * u).Width / u, now, ShaperUiMotion.TextMs);
        var r = LayToast(width, u, toastWidth.At(now) * u, ts);
        float lift = (1 - envelope) * 4 * u;
        d.FillRect(r.X0, r.Y0 - lift, r.X1, r.Y1 - lift, Fade(Slate, envelope), 3 * u);
        d.FillRect(r.X0, r.Y0 - lift, r.X0 + 3 * u, r.Y1 - lift, Fade(Ember, envelope));
        foreach (var layer in layers)
            d.Text((r.X0 + r.X1) / 2 + 1.5f * u, (r.Y0 + r.Y1) / 2 - lift,
                FitText(d, layer.Text, size * u, r.X1 - r.X0 - 28 * u), Fade(Ink, envelope * layer.Alpha), size * u, TextAlign.Center, TextStyle.Shadow, middle: true);
    }

    private static string FitText(RenderDraw draw, string text, float size, float width) =>
        Panel.RingWords.Shorten(text, size, width, draw, static (d, t, s) => d.MeasureText(t, s).Width);

    private static Color Fade(Color c, float alpha) => new(c.R, c.G, c.B, (byte)Math.Clamp(c.A * alpha, 0, 255));

    private static readonly Color Slate = new(24, 26, 38, 225), Gold = new(214, 172, 92, 255), Ember = new(236, 120, 44, 255),
        Ink = new(255, 248, 232, 255), Sub = new(214, 206, 190, 255), Cream = new(236, 228, 206, 240), DarkInk = new(30, 30, 38, 255),
        White = new(255, 255, 255, 255);
}
