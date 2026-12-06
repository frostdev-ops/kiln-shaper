using KilnShaper.Operations;
using KilnShaper.Protocol;

namespace KilnShaper.CommandLine;

/// <summary>A typed Shaper command as a request: <c>/sh &lt;action&gt; [words...]</c> or <c>//&lt;action&gt; [words...]</c>.
/// Words with <c>key=value</c> are named arguments, other words positional (<c>#0</c>, <c>#1</c>...); <c>-t</c> makes the
/// edit temporary, <c>-k</c> kept, <c>-p</c> includes protected objects (admins), <c>-r</c> gives props back as items.</summary>
public static class ShaperCommandLine
{
    /// <summary>The parsed line.</summary>
    /// <param name="Op">The action's id (lower case).</param>
    /// <param name="Args">Its arguments.</param>
    /// <param name="Flags">Its switches.</param>
    public sealed record Parsed(string Op, ShaperArgs Args, RequestFlags Flags);

    /// <summary>Parses <paramref name="words"/> (the action first, unless <paramref name="op"/> names it: the <c>//</c>
    /// form). <paramref name="temporaryByDefault"/> is the server's Kept/Temporary default. Null with
    /// <paramref name="error"/> in plain words, in <paramref name="language"/> (the typing player's; null: English), when the
    /// line is not a Shaper command.</summary>
    public static Parsed? Parse(IReadOnlyList<string> words, string? op, bool temporaryByDefault, out string error, string? language = null)
    {
        error = "";
        int start = 0;
        if (op is null)
        {
            if (words.Count == 0) return new Parsed("help", new ShaperArgs(), RequestFlags.None);
            op = words[0];
            start = 1;
        }
        op = op.Trim().TrimStart('/').ToLowerInvariant();
        if (op is "blueprint" or "bp") op = "schem";
        if (!OperationRegistry.IsValidId(op))
        {
            error = ShaperLocale.In(language, "chat.sh.not_an_action", op);
            return null;
        }
        var args = new ShaperArgs();
        bool? temporary = null;
        var flags = RequestFlags.None;
        int positional = 0;
        for (int i = start; i < words.Count; i++)
        {
            string w = words[i];
            if (w.Length == 0) continue;
            switch (w.ToLowerInvariant())
            {
                case "-t" or "--temporary" or "--temp":
                    temporary = true;
                    continue;
                case "-k" or "--kept" or "--keep":
                    temporary = false;
                    continue;
                case "-p" or "--protected":
                    flags |= RequestFlags.IncludeProtected;
                    continue;
                case "-r" or "--refund":
                    flags |= RequestFlags.Refund;
                    continue;
            }
            int eq = w.IndexOf('=');
            if (eq > 0 && IsKey(w[..eq]))
            {
                args.Set(w[..eq].ToLowerInvariant(), w[(eq + 1)..]);
                continue;
            }
            if (positional >= Protocol.ShaperProtocol.MaxArgs - 8)
            {
                error = ShaperLocale.In(language, "chat.sh.too_many_words");
                return null;
            }
            args.Set(ShaperArgs.PositionalKey(positional++), w);
        }
        if (temporary ?? temporaryByDefault) flags |= RequestFlags.Temporary;
        return new Parsed(op, args, flags);
    }

    private static bool IsKey(string k) =>
        k.Length <= 32 && k[0] is >= 'a' and <= 'z' or >= 'A' and <= 'Z' &&
        k.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '-' or '_');
}
