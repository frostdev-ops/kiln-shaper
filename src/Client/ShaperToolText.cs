using System.Globalization;

namespace KilnShaper.Client;

/// <summary>Player-facing names and live brush settings. Protocol kind words stay unchanged.</summary>
public static class ShaperToolText
{
    public static string BrushName(string? kind) => kind switch
    {
        "dig" => ShaperLocale.Get("tools.ground.variants.dig"), "smooth" => ShaperLocale.Get("tools.ground.variants.smooth"),
        "flatten" => ShaperLocale.Get("tools.ground.variants.flatten"), "paint" => ShaperLocale.Get("tools.ground.variants.paint"),
        "replace" => ShaperLocale.Get("tools.ground.variants.replace"), _ => ShaperLocale.Get("tools.ground.variants.add"),
    };
    public static string BrushSummary(IReadOnlyDictionary<string, string> settings) =>
        ShaperLocale.Get("tools.ground.brush_summary", BrushName(settings.GetValueOrDefault("kind", "add")),
            Number(settings, "radius", Number(settings, "size", 4)), Number(settings, "strength", 1) * 100,
            settings.GetValueOrDefault("falloff") switch
            {
                "linear" => ShaperLocale.Get("tools.ground.brush_edge.linear"), "smooth" => ShaperLocale.Get("tools.ground.brush_edge.smooth"),
                _ => ShaperLocale.Get("tools.ground.brush_edge.none"),
            });
    internal static double Number(IReadOnlyDictionary<string, string> settings, string key, double fallback) =>
        double.TryParse(settings.GetValueOrDefault(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && double.IsFinite(n) ? n : fallback;
}
