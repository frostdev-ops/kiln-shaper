using Kiln;

namespace KilnShaper.Client;

/// <summary>Kiln's <b>Text size</b> (Settings &gt; Kiln: 80 %, 100 %, 120 % or 140 %) for the text Shaper draws itself: the tool
/// ring, the badge, the toast, the hint row, the tool strip and the panels' explicit sizes. Kiln's own menus follow the same
/// rule (Kiln 0.2.0-dev.33.7): every type size is its size times the Text size, while rows and boxes that hold text grow
/// by <see cref="Grow"/> (Kiln's <c>UiKit.TextGrow</c>: never smaller than 100 %). Kiln applies it to a style's own size,
/// to ImGui text and to its widgets, but draws an explicit <c>UiKit.Text</c> size and every <c>RenderDraw.Text</c> as given,
/// so Shaper multiplies those itself (as Kiln's Creative menu does).</summary>
public static class ShaperTextScale
{
    /// <summary>The setting's smallest and largest steps.</summary>
    public const float Min = .8f, Max = 1.4f;

    /// <summary>The player's Text size now (<c>UiGameLook.Tokens.TextScale</c>); 1 without Kiln's game look (a server, an
    /// older Kiln, the host tests). Any thread; cheap to ask every frame.</summary>
    public static float Current => UiGameLook.Available ? Of(UiGameLook.Tokens.TextScale) : 1;

    /// <summary><paramref name="textScale"/> made safe: between <see cref="Min"/> and <see cref="Max"/>, 1 when not a number.</summary>
    public static float Of(float textScale) => float.IsFinite(textScale) && textScale > 0 ? Math.Clamp(textScale, Min, Max) : 1;

    /// <summary>How much a row or box that holds text grows: 1 at 100 % and below, 1.4 at 140 % (Kiln's <c>UiKit.TextGrow</c>).</summary>
    public static float Grow(float textScale) => Math.Max(1, Of(textScale));

    /// <summary>A kit text size in units at the kit's Text size (its tokens when the frame began).</summary>
    public static float Sz(UiKit k, float units) => units * Of(k.Tokens.TextScale);
}
