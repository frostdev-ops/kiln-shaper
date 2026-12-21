namespace KilnShaper.Tests;

/// <summary>A stand-in for the game's font in host tests and offline pictures: Liberation Sans's advance widths (ASCII
/// 32–126, in em; other characters 1 em, as wide as a CJK one), a line of 1.2 em. The game measures its own font
/// (RenderDraw.MeasureText); the layouts only ever see a measure, so they fit whatever the game's font measures.</summary>
internal static class RingTextFont
{
    private static readonly float[] Advance =
    [
        0.278f, 0.278f, 0.355f, 0.556f, 0.556f, 0.889f, 0.667f, 0.191f, 0.333f, 0.333f, 0.389f, 0.584f, 0.278f, 0.333f, 0.278f, 0.278f,
        0.556f, 0.556f, 0.556f, 0.556f, 0.556f, 0.556f, 0.556f, 0.556f, 0.556f, 0.556f, 0.278f, 0.278f, 0.584f, 0.584f, 0.584f, 0.556f,
        1.015f, 0.667f, 0.667f, 0.722f, 0.722f, 0.667f, 0.611f, 0.778f, 0.722f, 0.278f, 0.5f, 0.667f, 0.556f, 0.833f, 0.722f, 0.778f,
        0.667f, 0.778f, 0.722f, 0.667f, 0.611f, 0.722f, 0.667f, 0.944f, 0.667f, 0.667f, 0.611f, 0.278f, 0.278f, 0.278f, 0.469f, 0.556f,
        0.333f, 0.556f, 0.556f, 0.5f, 0.556f, 0.556f, 0.278f, 0.556f, 0.556f, 0.222f, 0.222f, 0.5f, 0.222f, 0.833f, 0.556f, 0.556f,
        0.556f, 0.556f, 0.333f, 0.5f, 0.278f, 0.556f, 0.5f, 0.722f, 0.5f, 0.5f, 0.5f, 0.334f, 0.26f, 0.334f, 0.584f,
    ];

    /// <summary>A text's width and height at <paramref name="size"/> (same unit in and out).</summary>
    public static (float Width, float Height) Measure(string text, float size)
    {
        float em = 0;
        foreach (char c in text) em += c is >= ' ' and <= '~' ? Advance[c - ' '] : c == '…' ? 1f : char.IsLowSurrogate(c) ? 0 : 1f;
        return (em * size, text.Length == 0 ? 0 : 1.2f * size);
    }

    public static float Width(string text, float size) => Measure(text, size).Width;
}
