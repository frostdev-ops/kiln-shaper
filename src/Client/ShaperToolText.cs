using System.Globalization;

namespace KilnShaper.Client;

/// <summary>Player-facing names and live brush settings. Protocol kind words stay unchanged.</summary>
public static class ShaperToolText
{
    public static string BrushName(string? kind) => kind switch
    {
        "dig" => "Dig", "smooth" => "Smooth", "flatten" => "Level", "paint" => "Paint", "replace" => "Swap material", _ => "Raise",
    };
    public static string BrushSummary(IReadOnlyDictionary<string, string> settings) =>
        BrushName(settings.GetValueOrDefault("kind", "add")) + " · size " + Number(settings, "radius", Number(settings, "size", 4)).ToString("0.#", CultureInfo.InvariantCulture) +
        " · strength " + (Number(settings, "strength", 1) * 100).ToString("0", CultureInfo.InvariantCulture) + "%" +
        " · " + (settings.GetValueOrDefault("falloff") switch { "linear" => "fading edge", "smooth" => "soft edge", _ => "firm edge" });
    internal static double Number(IReadOnlyDictionary<string, string> settings, string key, double fallback) =>
        double.TryParse(settings.GetValueOrDefault(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && double.IsFinite(n) ? n : fallback;
}
