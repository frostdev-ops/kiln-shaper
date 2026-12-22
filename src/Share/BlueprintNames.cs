using System.Globalization;
using System.Text.RegularExpressions;

namespace KilnShaper.Share;

/// <summary>ux-library: the names a saved Blueprint gets. A save under a name that is taken goes to the next free one
/// ("my_build", "my_build_2", "my_build_3") unless the player asked to replace the one there.</summary>
internal static class BlueprintNames
{
    private const int MaxName = 64;

    /// <summary>The first name from <paramref name="wanted"/> on that <paramref name="taken"/> doesn't know:
    /// <paramref name="wanted"/> itself, else its next number.</summary>
    public static string Next(string wanted, Func<string, bool> taken)
    {
        if (!taken(wanted)) return wanted;
        var numbered = Regex.Match(wanted, "^(?<name>.+?)_(?<n>[0-9]{1,6})\\z", RegexOptions.CultureInvariant);
        string name = numbered.Success ? numbered.Groups["name"].Value : wanted;
        int first = numbered.Success ? int.Parse(numbered.Groups["n"].Value, CultureInfo.InvariantCulture) + 1 : 2;
        for (int n = Math.Max(2, first); ; n++)
        {
            string end = "_" + n.ToString(CultureInfo.InvariantCulture);
            string next = (name.Length + end.Length > MaxName ? name[..(MaxName - end.Length)] : name) + end;
            if (!taken(next)) return next;
        }
    }
}
