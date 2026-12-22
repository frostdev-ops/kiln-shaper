using System.Globalization;
using System.Reflection;

namespace KilnShaper.Server;

/// <summary>The oldest Kiln this build of Kiln Shaper works with: KilnShaper.csproj's <c>ShaperMinKiln</c>, the one constant
/// behind the manifest's <c>kiln</c> dependency. The build writes it into the assembly's metadata
/// (<c>KilnShaper.MinKiln</c>); this reads it back, so the code and the manifest can't disagree.</summary>
public static class ShaperKilnVersion
{
    /// <summary>The metadata key the project writes.</summary>
    public const string MetadataKey = "KilnShaper.MinKiln";

    /// <summary>The full version (<c>0.2.0-dev.32.17</c>), or "" when the assembly does not say.</summary>
    public static string Minimum { get; } = typeof(ShaperKilnVersion).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == MetadataKey)?.Value?.Trim() ?? "";

    /// <summary>The name players know a version by: <c>0.2.0-dev.32.17</c> is "32.17"; a version without <c>-dev.</c> is
    /// itself.</summary>
    public static string Short(string version)
    {
        const string dev = "-dev.";
        int i = version.IndexOf(dev, StringComparison.Ordinal);
        if (i < 0) return version;
        string rest = version[(i + dev.Length)..];
        int end = rest.IndexOfAny(['-', '+']);
        return end < 0 ? rest : rest[..end];
    }

    /// <summary>Whether <paramref name="running"/> is <c>0.2.0-dev.<paramref name="wave"/>.<paramref name="patch"/></c> or
    /// newer, a finished 0.2.0 and 1.0.0 included. False for a version this can't place (a local build), so what only a newer
    /// Kiln does is never counted on by mistake.</summary>
    public static bool IsAtLeast(string? running, int wave, int patch)
    {
        string version = (running ?? "").Trim().Split('+')[0];
        int dash = version.IndexOf('-');
        if (!System.Version.TryParse(dash < 0 ? version : version[..dash], out var release)) return false;
        int newer = release.CompareTo(new Version(0, 2, 0));
        if (newer != 0) return newer > 0;
        if (dash < 0) return true;
        return version[(dash + 1)..].Split('.') is ["dev", var w, var p, ..]
            && int.TryParse(w, NumberStyles.None, CultureInfo.InvariantCulture, out int isWave)
            && int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out int isPatch)
            && (isWave, isPatch).CompareTo((wave, patch)) >= 0;
    }

    /// <summary>"Kiln 32.17 or newer" (or "a newer Kiln" when the version is unknown).</summary>
    public static string OrNewer => OrNewerIn(ShaperLocale.English);

    /// <summary><see cref="OrNewer"/> in <paramref name="language"/> (a player's).</summary>
    public static string OrNewerIn(string? language) => Minimum.Length > 0
        ? ShaperLocale.In(language, "errors.world.kiln_or_newer", Short(Minimum))
        : ShaperLocale.In(language, "errors.world.a_newer_kiln");

    /// <summary>What a water request answers when the server can't edit water. The manifest already needs a Kiln with
    /// Kiln.Water, so this means Kiln can't reach the game's water on this server's game build.</summary>
    public static string WaterNeeds => WaterNeedsIn(ShaperLocale.English);

    /// <summary><see cref="WaterNeeds"/> in <paramref name="language"/> (a player's).</summary>
    public static string WaterNeedsIn(string? language) => ShaperLocale.In(language, "water.needs_game_build");
}
