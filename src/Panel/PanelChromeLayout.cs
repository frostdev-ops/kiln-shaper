namespace KilnShaper.Panel;

/// <summary>Window rectangles in screen pixels. Unlike the ring's art, reading surfaces must not be fitted with one
/// scale while their fonts and widgets keep another. Limit the viewport, not the font; long bodies can scroll.</summary>
internal static class PanelChromeLayout
{
    internal static (ShaperRect Card, ShaperRect Flyout) Options(float width, float height, float scale,
        float cardWidth, float cardHeight, bool flyout)
    {
        float u = Unit(scale), gap = 24, available = Math.Max(1, width - 48);
        bool shortViewport = height / u < 600;
        float top = shortViewport ? 72 : Math.Max(72, height * .14f);
        float bottom = height - (shortViewport ? 48 : Math.Max(48, height * .12f));
        float maxHeight = Math.Max(1, bottom - top);
        ShaperRect Place(float x, float w, float h) => new(x, Math.Clamp((height - h) / 2, top, Math.Max(top, bottom - h)), w, h);
        float cw = Math.Min(cardWidth * u, available), ch = Math.Min(cardHeight * u, maxHeight);
        if (!flyout) return (Place((width - cw) / 2, cw, ch), default);
        float fw = 476 * u;
        if (cw + fw + gap > available)
        {
            float fraction = (available - gap) / (cw + fw);
            cw *= fraction; fw *= fraction;
        }
        float left = (width - cw - fw - gap) / 2;
        return (Place(left + fw + gap, cw, ch), Place(left, fw, Math.Min(520 * u, maxHeight)));
    }

    /// <summary>The material picker beside a card wherever the player put it: on its left as the default layout has it, else
    /// on its right, else on the roomier side kept on screen.</summary>
    internal static ShaperRect FlyoutBeside(ShaperRect card, float width, float height, float scale)
    {
        float u = Unit(scale), gap = 24;
        float w = Math.Min(476 * u, Math.Max(1, width)), h = Math.Min(520 * u, Math.Max(1, height));
        float left = card.X - gap - w, right = card.Right + gap;
        float x = left >= 0 ? left : right + w <= width ? right : card.X >= width - card.Right ? 0 : width - w;
        float y = Math.Clamp(card.Y + (card.Height - h) / 2, 0, Math.Max(0, height - h));
        return new(Math.Clamp(x, 0, Math.Max(0, width - w)), y, w, h);
    }

    internal static ShaperRect Navigation(float width, float height, float scale)
    {
        // Reserve the largest possible ring envelope, so a game-scale change cannot put it over these buttons.
        var envelope = ShaperUiLayout.RingEnvelope(width, height, Math.Min(width / 1200, height / 1080));
        float right = envelope.X - 24, w = Math.Min(Math.Max(190, 220 * Unit(scale)), right - 24);
        float h = Math.Min(360 * Unit(scale), height * .6f);
        return new(right - w, envelope.Y + (envelope.Height - h) / 2, w, h);
    }

    internal static bool Compact(float availableHeight, float scale) => availableHeight / Unit(scale) < 480;
    internal static float CompactFooterUnits(string? message) => string.IsNullOrWhiteSpace(message) ? 40 : 72;

    private static float Unit(float scale) => float.IsFinite(scale) && scale > 0 ? scale : 1;
}
