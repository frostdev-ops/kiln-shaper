using Kiln;

namespace KilnShaper.Client;

/// <summary>A validated terrain or building material returned by <c>brush.sample</c>.</summary>
public sealed record TerrainSampleMatch(byte Material, string Name, string Category, ItemId Icon, CellPos Cell);

/// <summary>Visible HUD/panel summary of a sampled material: its localized name, swatch colour, optional item icon,
/// and whether an active material mix was preserved instead of overwritten.</summary>
public sealed record SampledMaterialNotice(byte Material, string Name, Color Swatch, ItemId Icon, bool MixPreserved,
    string? SwitchedFrom = null, string? BackKey = null)
{
    /// <summary>What took it, when that isn't Paint: the tool in hand ("Raise"), or the slot of a tool with two ("Change", "Into").</summary>
    public string? For { get; init; }

    /// <summary>The toast when it isn't Paint's.</summary>
    public string? Says { get; init; }

    /// <summary>Compact HUD text shown next to the swatch.</summary>
    public string BannerText => MixPreserved ? TerrainSampleText.MixKeptBanner(Name) 
        : For is { } taker ? TerrainSampleText.BannerFor(taker, Name) : TerrainSampleText.Banner(Name);

    /// <summary>Longer toast/panel confirmation text. level-grass: when the sample switched the tool to Paint
    /// (<see cref="SwitchedFrom"/>, the tool before it), it says so and how to go back ("Now on Paint with Clay. Esc: back to
    /// Raise."); without a back key bound, only the first half.</summary>
    public string FeedbackText => MixPreserved ? TerrainSampleText.MixKept(Name)
        : SwitchedFrom is { } from ? TerrainSampleText.Switched(Name, BackKey, from)
        : Says ?? TerrainSampleText.Sampled(Name);
}

/// <summary>Outcome of applying a sampled material to the panel or held brush.</summary>
public readonly record struct TerrainSampleOutcome(bool Applied, bool MixPreserved, SampledMaterialNotice? Notice, string? Error = null)
{
    public static TerrainSampleOutcome Ok(SampledMaterialNotice notice) => new(true, false, notice);
    public static TerrainSampleOutcome PreservedMix(SampledMaterialNotice notice) => new(false, true, notice);
    public static TerrainSampleOutcome Rejected(string error) => new(false, false, null, error);
}

/// <summary>Thread-safe HUD banner slot for the most recent sampled material swatch and localized name.</summary>
public sealed class TerrainSampleSlot
{
    public const long ShowMs = 2600, FadeMs = ShaperUiMotion.TextMs;
    private readonly object gate = new();
    private SampledMaterialNotice? current;
    private long at, show = ShowMs;

    public void Show(SampledMaterialNotice notice, long now)
    {
        ArgumentNullException.ThrowIfNull(notice);
        long duration = Math.Max(ShowMs, ShaperToastSlot.ShowMsFor(notice.BannerText));
        lock (gate) (current, at, show) = (notice, now, duration);
    }

    public void Clear()
    {
        lock (gate) current = null;
    }

    public (SampledMaterialNotice Notice, float Alpha)? At(long now)
    {
        lock (gate)
        {
            if (current is null) return null;
            long age = now - at;
            if (age < 0 || age > show) return null;
            return (current, ShaperUiMotion.ToastAlpha(age, show, FadeMs));
        }
    }
}

internal readonly record struct SampleBannerLayout(HudRect Box, HudRect Swatch, HudRect Text);

/// <summary>Pure layout, deterministic swatch derivation, and play-HUD rendering for sampled terrain materials.</summary>
public static class TerrainSampleHud
{
    public const float BannerHeight = 34, SwatchSize = 20, TextSize = 15, BannerGap = 8;

    private static readonly Color GenericCatalogSwatch = new(155, 170, 160, 180);
    private static readonly Color Slate = new(24, 26, 38, 230), Gold = new(214, 172, 92, 255),
        Amber = new(236, 168, 60, 255), Ink = new(255, 248, 232, 255), Frame = new(240, 232, 214, 240);

    // Distinct, readable swatch tones for terrain (1..127) and building blocks (128..255) when the catalogue has only
    // the generic placeholder tint.
    private static readonly Color[] TerrainSwatches =
    [
        new(124, 152, 86, 255), new(148, 122, 88, 255), new(142, 144, 146, 255), new(196, 174, 118, 255),
        new(112, 92, 74, 255), new(166, 122, 86, 255), new(118, 134, 112, 255), new(180, 162, 138, 255),
        new(104, 116, 132, 255), new(156, 104, 78, 255), new(134, 148, 104, 255), new(206, 214, 222, 255),
        new(92, 82, 96, 255), new(168, 142, 96, 255), new(126, 108, 94, 255), new(148, 158, 142, 255),
    ];

    private static readonly Color[] BlockSwatches =
    [
        new(164, 158, 148, 255), new(158, 118, 82, 255), new(184, 174, 154, 255), new(128, 132, 138, 255),
        new(174, 114, 88, 255), new(136, 104, 76, 255), new(196, 186, 166, 255), new(114, 120, 128, 255),
        new(152, 140, 122, 255), new(176, 146, 106, 255), new(132, 142, 134, 255), new(162, 126, 112, 255),
    ];

    /// <summary>Returns a visible swatch colour for <paramref name="material"/>, keeping a real catalogue swatch when one
    /// is supplied and falling back to a deterministic per-material swatch otherwise.</summary>
    public static Color SwatchFor(byte material, Color? catalogSwatch = null)
    {
        if (catalogSwatch is { } c && c.A > 0 && c != GenericCatalogSwatch)
            return new Color(c.R, c.G, c.B, 255);
        if (material == 0) return new Color(110, 116, 128, 255);
        if (material >= 128) return BlockSwatches[(material - 128) % BlockSwatches.Length];
        return TerrainSwatches[(material - 1) % TerrainSwatches.Length];
    }

    /// <param name="toastBottom">How far down the toast above it reaches, in units (a long one has more lines); 0: one line.</param>
    internal static SampleBannerLayout LayBanner(float width, float u, float textWidth, bool toastShowing, float textScale = 1, float toastBottom = 0)
    {
        float ts = ShaperTextScale.Of(textScale);
        float pad = 12 * u, swatch = SwatchSize * u, gap = 8 * u;
        float total = pad + swatch + gap + textWidth + pad;
        float maxW = Math.Min(width, Math.Max(64 * u, width - 24 * u));
        if (total > maxW)
        {
            textWidth = Math.Max(0, maxW - (pad + swatch + gap + pad));
            total = maxW;
        }
        float topUnits = BannerGap + (toastShowing ? Math.Max(toastBottom, ShaperModeHud.ToastBottom(ts)) : ShaperModeHud.BadgeTop + ShaperModeHud.BadgeHeightAt(ts));
        float x = width / 2 - total / 2, top = topUnits * u, bottom = top + BannerHeight * ShaperTextScale.Grow(ts) * u, mid = (top + bottom) / 2;
        var box = new HudRect(x, top, x + total, bottom);
        var swatchRect = new HudRect(x + pad, mid - swatch / 2, x + pad + swatch, mid + swatch / 2);
        var textRect = new HudRect(swatchRect.X1 + gap, mid - TextSize * ts * u / 2, Math.Max(swatchRect.X1 + gap, box.X1 - pad), mid + TextSize * ts * u / 2);
        return new(box, swatchRect, textRect);
    }

    /// <summary>Draws the sampled material's swatch (colour tile plus item icon when available) and localized name on the
    /// play HUD (render thread).</summary>
    public static void DrawSampleBanner(RenderDraw d, float width, float u, SampledMaterialNotice notice, float alpha,
        UiImage? icon, bool toastShowing)
    {
        if (width <= 0 || !float.IsFinite(width) || u <= 0 || !float.IsFinite(u) || alpha <= 0 || !float.IsFinite(alpha)) return;
        string text = notice.BannerText;
        float ts = ShaperTextScale.Current, size = TextSize * ts;
        float textW = d.MeasureText(text, size * u).Width;
        var lay = LayBanner(width, u, textW, toastShowing, ts, toastShowing ? ShaperModeHud.ToastShownBottom(ts) : 0);
        float lift = (1 - alpha) * 4 * u;
        var border = notice.MixPreserved ? Amber : Gold;
        d.FillRect(lay.Box.X0, lay.Box.Y0 - lift, lay.Box.X1, lay.Box.Y1 - lift, Fade(Slate, alpha), 4 * u);
        d.Rect(lay.Box.X0, lay.Box.Y0 - lift, lay.Box.X1, lay.Box.Y1 - lift, Fade(border, alpha), 1.5f * u, 4 * u);
        // Colour swatch always renders so sampling shows a visible swatch even without a loaded item icon texture.
        d.FillRect(lay.Swatch.X0, lay.Swatch.Y0 - lift, lay.Swatch.X1, lay.Swatch.Y1 - lift, Fade(notice.Swatch, alpha), 3 * u);
        if (icon is not null)
            d.Image(icon, lay.Swatch.X0 + u, lay.Swatch.Y0 - lift + u, lay.Swatch.X1 - u, lay.Swatch.Y1 - lift - u, Fade(Color.White, alpha));
        d.Rect(lay.Swatch.X0, lay.Swatch.Y0 - lift, lay.Swatch.X1, lay.Swatch.Y1 - lift, Fade(Frame, alpha), u, 3 * u);
        d.Text(lay.Text.X0, (lay.Text.Y0 + lay.Text.Y1) / 2 - lift,
            FitText(d, text, size * u, lay.Text.X1 - lay.Text.X0), Fade(Ink, alpha), size * u,
            TextAlign.Left, TextStyle.Shadow, middle: true);
    }

    private static string FitText(RenderDraw draw, string text, float size, float width) =>
        Panel.RingWords.Shorten(text, size, width, draw, static (d, t, s) => d.MeasureText(t, s).Width);

    private static Color Fade(Color c, float alpha) => new(c.R, c.G, c.B, (byte)Math.Clamp(c.A * alpha, 0, 255));
}
