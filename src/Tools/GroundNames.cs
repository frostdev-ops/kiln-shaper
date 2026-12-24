using System.Globalization;
using Kiln;

namespace KilnShaper.Tools;

/// <summary>The four grounds that no item names, by the game's own cell ids: the Shroud's deadly fog on the ground (16),
/// lava (34), toxic goo (49) and tar (51). Each has a plain name for the card, the hand's badge and the answers, and a
/// word for typed commands. The material picker never offers them (nobody should fill a world with lava by accident). Any
/// other material without an item goes by its number, as before.</summary>
public static class GroundNames
{
    private static readonly byte[] All = [16, 34, 49, 51];

    /// <summary>The four cell ids.</summary>
    public static IReadOnlyList<byte> Ids => All;

    /// <summary>The word a command types for it, or null for any other material.</summary>
    public static string? Typed(int id) => id switch { 16 => "shroud_goo", 34 => "lava", 49 => "toxic_goo", 51 => "tar", _ => null };

    /// <summary>Whether <paramref name="name"/> is no name of its own for one of the four: nothing, the number, the game's
    /// "Cell 16" (an older server sends that) or the typed word.</summary>
    public static bool NoName(byte id, string? name)
    {
        if (Typed(id) is not { } typed) return false;
        if (string.IsNullOrWhiteSpace(name) || name == typed) return true;
        string number = id.ToString(CultureInfo.InvariantCulture);
        return name == number || name.Replace(" ", "", StringComparison.Ordinal).Equals("Cell" + number, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The plain name in this player's language (one of the four).</summary>
    public static string Get(byte id) => ShaperLocale.Get(Key(id)); // text-keys: ground_names.*

    /// <summary>The plain name in <paramref name="language"/> (one of the four).</summary>
    public static string In(string? language, byte id) => ShaperLocale.In(language, Key(id)); // text-keys: ground_names.*

    /// <summary>Its colour where a material shows as one.</summary>
    public static Color Swatch(byte id) => id switch
    {
        16 => new(118, 86, 150, 255),
        34 => new(232, 108, 40, 255),
        49 => new(110, 172, 56, 255),
        _ => new(82, 70, 62, 255),
    };

    private static string Key(byte id) => id switch
    {
        16 => "ground_names.shroud_goo",
        34 => "ground_names.lava",
        49 => "ground_names.toxic_goo",
        _ => "ground_names.tar",
    };
}
