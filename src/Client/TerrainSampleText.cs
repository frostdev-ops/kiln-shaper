namespace KilnShaper.Client;

/// <summary>What a player reads when they take a material from the world. Every lookup passes a literal key to
/// <see cref="ShaperLocale"/>, so the guard tests see it.</summary>
internal static class TerrainSampleText
{
    public static string HintLabel() => ShaperLocale.Get("hints.sample");

    public static string EscapeDone() => ShaperLocale.Get("toasts.escape.sample_canceled");

    public static string EscapeNext() => ShaperLocale.Get("hints.escape.cancel_sample");

    public static string EscapeShort() => ShaperLocale.Get("hints.escape.short.cancel_sample");

    public static string NoHit() => ShaperLocale.Get("sample.no_hit");

    public static string NoHitIn(string? language) => ShaperLocale.In(language, "sample.no_hit");

    public static string NotTerrain() => ShaperLocale.Get("sample.not_terrain");

    public static string NotTerrainIn(string? language) => ShaperLocale.In(language, "sample.not_terrain");

    public static string UnloadedIn(string? language) => ShaperLocale.In(language, "sample.unloaded");

    public static string InvalidMaterial(byte material) => ShaperLocale.Get("sample.invalid_material", material);

    public static string InvalidMaterialIn(string? language, byte material) => ShaperLocale.In(language, "sample.invalid_material", material);

    public static string NoPermission() => ShaperLocale.Get("sample.no_permission");

    public static string Sampled(string name) => ShaperLocale.Get("sample.sampled", name);

    public static string SampledIn(string? language, string name) => ShaperLocale.In(language, "sample.sampled", name);

    /// <summary>The tool in hand took the material (<paramref name="tool"/>: "Raise", "Ball").</summary>
    public static string SampledFor(string name, string tool) => ShaperLocale.Get("sample.sampled_for", name, tool);

    /// <summary>Replace and Swap material: what is changed. The next sample is what it changes into.</summary>
    public static string Change(string name, string key) => ShaperLocale.Get("sample.change", name, key);

    /// <summary>Replace and Swap material: both are picked.</summary>
    public static string Into(string from, string name) => ShaperLocale.Get("sample.into", from, name);

    public static string BannerFor(string tool, string name) => ShaperLocale.Get("sample.banner_for", tool, name);

    /// <summary>level-grass: a sample switched the tool to Paint. <paramref name="backKey"/> is the back key's cap ("Esc"; null
    /// or empty: unbound), <paramref name="from"/> the tool before the sample.</summary>
    public static string Switched(string name, string? backKey, string from) => string.IsNullOrWhiteSpace(backKey)
        ? ShaperLocale.Get("sample.switched_no_key", name)
        : ShaperLocale.Get("sample.switched", name, backKey, from);

    public static string Banner(string name) => ShaperLocale.Get("sample.banner", name);

    public static string MixKept(string name) => ShaperLocale.Get("sample.mix_kept", name);

    public static string MixKeptBanner(string name) => ShaperLocale.Get("sample.mix_kept_banner", name);

    public static string ReplaceMix(string name) => ShaperLocale.Get("sample.replace_mix", name);
}
