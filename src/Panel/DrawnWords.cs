namespace KilnShaper.Panel;

/// <summary>Words as the cards draw them. Kiln may end a line after a straight quote mark, also after the one that opens a name,
/// so a line could end with it and the name start the next: curved marks stay with their word. What was made is kept, because the
/// cards draw their lines every frame.</summary>
internal static class DrawnWords
{
    // One card draws on the render thread; the picture tests draw several on their own threads.
    [ThreadStatic] private static Dictionary<string, string>? made;

    public static string Of(string words)
    {
        if (!words.Contains('"')) return words;
        made ??= new(StringComparer.Ordinal);
        if (made.TryGetValue(words, out string? kept)) return kept;
        if (made.Count >= 128) made.Clear();
        return made[words] = Curved(words);
    }

    private static string Curved(string words) => string.Create(words.Length, words, static (to, from) =>
    {
        for (int i = 0; i < from.Length; i++)
            to[i] = from[i] != '"' ? from[i] : i == 0 || char.IsWhiteSpace(from[i - 1]) || from[i - 1] is '(' or '[' ? '“' : '”';
    });
}
