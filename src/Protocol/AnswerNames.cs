using System.Text;
using Kiln;

namespace KilnShaper.Protocol;

/// <summary>An item an answer names: the name as it stands in the answer's sentences, and the item.</summary>
public readonly record struct AnswerName(string Name, ItemId Item);

/// <summary>Materials in the player's own language. A dedicated server has the game's names in English only, so it writes its
/// sentences with those and sends along which item each one is (a voxel material goes by its item's name); the player's game
/// puts its own name there. The names trail <see cref="ShaperResult"/> and <see cref="ShaperRefusal"/>: an older game leaves
/// them unread and an older server sends none, and the sentence stays as the server wrote it.</summary>
public static class AnswerNames
{
    /// <summary>The most names one answer carries.</summary>
    public const int Max = 32;

    private const int MaxLetters = 160;

    /// <summary>The panel's values that are sentences or lists for the player, as the answer's text is.</summary>
    private static readonly string[] TextKeys = ["cost.summary", "cost.missing", "cost.error", Site.SiteArgs.ResultBill, Site.SiteArgs.ResultRefusal, ShaperProtocol.AnywayWhyKey];

    /// <summary>Adds a name to <paramref name="names"/>, unless it can't be told from the rest of a sentence (a number) or names
    /// nothing.</summary>
    internal static void Add(List<AnswerName> names, string name, ItemId item)
    {
        if (item.IsNone || name.Length is 0 or > MaxLetters || names.Count >= Max || !name.Any(char.IsLetter) || names.Exists(n => n.Name == name)) return;
        names.Add(new(name, item));
    }

    internal static void Encode(NetWriter w, IReadOnlyList<AnswerName>? names)
    {
        if (names is not { Count: > 0 }) return;
        int count = Math.Min(names.Count, Max);
        w.VarUInt((uint)count);
        for (int i = 0; i < count; i++) w.String(names[i].Name).VarUInt(names[i].Item.Value);
    }

    internal static IReadOnlyList<AnswerName>? Decode(ref NetReader r)
    {
        if (r.Remaining == 0) return null;
        ulong count = Math.Min(r.VarUInt(), Max);
        if (count == 0) return null; // only values follow (ShaperRefusal)
        var names = new List<AnswerName>((int)count);
        for (ulong i = 0; i < count; i++) names.Add(new(r.String(ShaperProtocol.MaxText), new((uint)r.VarUInt())));
        return names;
    }

    /// <summary><paramref name="result"/> with this player's names (<paramref name="nameOf"/>; null: none here).</summary>
    public static ShaperResult Local(ShaperResult result, Func<ItemId, string?> nameOf)
    {
        if (Own(result.Names, nameOf) is not { } own) return result;
        // hosting: the server half may still hold these values
        var data = new ShaperArgs();
        foreach (var (key, value) in result.Data.Items) data.Set(key, TextKeys.Contains(key) ? In(value, own) : value);
        return result with { Text = In(result.Text, own), Data = data };
    }

    /// <inheritdoc cref="Local(ShaperResult, Func{ItemId, string?})"/>
    public static ShaperRefusal Local(ShaperRefusal refusal, Func<ItemId, string?> nameOf) =>
        Own(refusal.Names, nameOf) is { } own ? refusal with { Text = In(refusal.Text, own) } : refusal;

    // The names, longest first ("Stone Block" before "Stone"), or none when all of them read the same here. One this game doesn't
    // know stays in the list as it is: it may hold a shorter one.
    private static List<(string Name, string Own)>? Own(IReadOnlyList<AnswerName>? names, Func<ItemId, string?> nameOf)
    {
        var own = new List<(string Name, string Own)>();
        foreach (var (name, item) in names ?? [])
            if (name.Length > 0) own.Add((name, nameOf(item) is { } here && !string.IsNullOrWhiteSpace(here) ? here : name));
        if (own.TrueForAll(n => n.Own == n.Name)) return null;
        own.Sort((a, b) => b.Name.Length.CompareTo(a.Name.Length));
        return own;
    }

    private static string In(string text, List<(string Name, string Own)> names)
    {
        var to = new StringBuilder(text.Length + 32);
        int from = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (i > 0 && InWord(text[i - 1]) && InWord(text[i])) continue;
            foreach (var (name, own) in names)
            {
                int end = i + name.Length;
                if (string.CompareOrdinal(text, i, name, 0, name.Length) != 0 || end < text.Length && InWord(text[end - 1]) && InWord(text[end])) continue;
                to.Append(text, from, i - from).Append(own);
                from = end;
                i = end - 1;
                break;
            }
        }
        return from == 0 ? text : to.Append(text, from, text.Length - from).ToString();
    }

    // The letters of the server's names (desert_sand, Desert Sand). Not every letter: Korean puts its particles right after a name.
    private static bool InWord(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';
}
