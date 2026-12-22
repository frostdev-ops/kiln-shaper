namespace KilnShaper.Client;

/// <summary>Localized player-facing strings for the terrain eyedropper. Every lookup passes a literal key to
/// <see cref="ShaperLocale"/> so the locale guard scans every key; the English fallback only activates if a shared
/// locale file has not yet merged the new keys.</summary>
internal static class TerrainSampleText
{
    public const string ShortcutFallback = "Sample terrain material into Paint";

    public static string HintLabel() =>
        Text(ShaperLocale.Get("hints.sample"), "hints.sample", "Sample");

    public static string EscapeDone() =>
        Text(ShaperLocale.Get("toasts.escape.sample_canceled"), "toasts.escape.sample_canceled", "Sample canceled");

    public static string EscapeNext() =>
        Text(ShaperLocale.Get("hints.escape.cancel_sample"), "hints.escape.cancel_sample", "Cancel sample");

    public static string EscapeShort() =>
        Text(ShaperLocale.Get("hints.escape.short.cancel_sample"), "hints.escape.short.cancel_sample", "Cancel");

    public static string NoHit() =>
        Text(ShaperLocale.Get("sample.no_hit"), "sample.no_hit", "Aim at terrain or a building block to sample its material.");

    public static string NoHitIn(string? language) =>
        Text(ShaperLocale.In(language, "sample.no_hit"), "sample.no_hit", "Aim at terrain or a building block to sample its material.");

    public static string NotTerrain() =>
        Text(ShaperLocale.Get("sample.not_terrain"), "sample.not_terrain", "That's an object, not terrain. Previous selection kept.");

    public static string NotTerrainIn(string? language) =>
        Text(ShaperLocale.In(language, "sample.not_terrain"), "sample.not_terrain", "That's an object, not terrain. Previous selection kept.");

    public static string UnloadedIn(string? language) =>
        Text(ShaperLocale.In(language, "sample.unloaded"), "sample.unloaded", "That area isn't loaded yet. Move closer and try again.");

    public static string InvalidMaterial(byte material) =>
        Text(ShaperLocale.Get("sample.invalid_material", material), "sample.invalid_material",
            "That terrain material (#{0}) can't be painted. Previous selection kept.", material);

    public static string InvalidMaterialIn(string? language, byte material) =>
        Text(ShaperLocale.In(language, "sample.invalid_material", material), "sample.invalid_material",
            "That terrain material (#{0}) can't be painted. Previous selection kept.", material);

    public static string NoPermission() =>
        Text(ShaperLocale.Get("sample.no_permission"), "sample.no_permission", "Your group can't use brushes to sample terrain here.");

    public static string Sampled(string name) =>
        Text(ShaperLocale.Get("sample.sampled", name), "sample.sampled", "Sampled {0} for Paint.", name);

    public static string SampledIn(string? language, string name) =>
        Text(ShaperLocale.In(language, "sample.sampled", name), "sample.sampled", "Sampled {0} for Paint.", name);

    /// <summary>The tool in hand took the material (<paramref name="tool"/>: "Raise", "Ball").</summary>
    public static string SampledFor(string name, string tool) =>
        Text(ShaperLocale.Get("sample.sampled_for", name, tool), "sample.sampled_for", "Sampled {0} for {1}.", name, tool);

    /// <summary>Replace and Swap material: what is changed. The next sample is what it changes into.</summary>
    public static string Change(string name, string key) =>
        Text(ShaperLocale.Get("sample.change", name, key), "sample.change", "Change: {0}. {1} again for Into.", name, key);

    /// <summary>Replace and Swap material: both are picked.</summary>
    public static string Into(string from, string name) =>
        Text(ShaperLocale.Get("sample.into", from, name), "sample.into", "Changes {0} into {1}.", from, name);

    public static string BannerFor(string tool, string name) =>
        Text(ShaperLocale.Get("sample.banner_for", tool, name), "sample.banner_for", "{0} · {1}", tool, name);

    public static string PanelHintTool(string key) =>
        Text(ShaperLocale.Get("sample.panel_hint_tool", key), "sample.panel_hint_tool", "{0}: take the material you aim at.", key);

    /// <summary>level-grass: a sample switched the tool to Paint. <paramref name="backKey"/> is the back key's cap ("Esc"; null
    /// or empty: unbound), <paramref name="from"/> the tool before the sample.</summary>
    public static string Switched(string name, string? backKey, string from) => string.IsNullOrWhiteSpace(backKey)
        ? Text(ShaperLocale.Get("sample.switched_no_key", name), "sample.switched_no_key", "Now on Paint with {0}.", name)
        : Text(ShaperLocale.Get("sample.switched", name, backKey, from), "sample.switched", "Now on Paint with {0}. {1}: back to {2}.", name, backKey, from);

    public static string Banner(string name) =>
        Text(ShaperLocale.Get("sample.banner", name), "sample.banner", "Paint · {0}", name);

    public static string MixKept(string name) =>
        Text(ShaperLocale.Get("sample.mix_kept", name), "sample.mix_kept",
            "Sampled {0} — active mix kept. Clear the mix to paint with it.", name);

    public static string MixKeptBanner(string name) =>
        Text(ShaperLocale.Get("sample.mix_kept_banner", name), "sample.mix_kept_banner", "{0} · mix kept", name);

    public static string ReplaceMix(string name) =>
        Text(ShaperLocale.Get("sample.replace_mix", name), "sample.replace_mix", "Replace mix with {0}", name);

    public static string PanelHint(string key) =>
        Text(ShaperLocale.Get("sample.panel_hint", key), "sample.panel_hint", "{0}: sample terrain material into Paint.", key);

    private static string Text(string localized, string key, string fallback, params object?[] args) =>
        localized == key ? (args.Length == 0 ? fallback : JsonLocale.Fill(fallback, args)) : localized;
}
