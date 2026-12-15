using Kiln;
using KilnShaper.Core.Texts;

namespace KilnShaper;

// ---- Kiln Shaper's texts (locales) ----
// Every text a player reads comes from locales/<language>.json (Kiln's mod texts: Mod.Text / TextIn, docs/kiln/modding/
// lifecycle.md "Mod texts (locales)"), through this one helper, with the key written as a literal:
//   ShaperLocale.Get("hints.corner1")                       the game's language (client UI: the panel, the hints, the badge)
//   ShaperLocale.In(ctx.Language, "errors.no_selection")    one player's language (the server: replies, refusals, toasts;
//                                                           OperationContext.Language, PlayerShaperState.Language)
//   TextRef.Of("errors.example", n)                         core/ (no Kiln there): a key and its values, made words at the
//                                                           edge with ShaperLocale.Resolve(text) / ResolveIn(language, text)
// (KilnShaper.Operations.ShaperText is the older English word helper, Size/Cell/Face: the extraction moves it onto keys.)
// core/ stays free of Kiln by returning keys plus args (KilnShaper.Core.Texts.TextRef), not by taking a delegate: core's
// results stay plain values the core tests compare, and the language is picked where the player is known (the server
// half knows whose request it answers; core never does).
// The server half answers each player in their own language: a dedicated server's Game.Language is always en-us, so the
// client says its Game.Language (ShaperLanguage, on join and when it changes) and the server keeps it per player
// (PlayerShaperState.Language; null = never said = English).
// Where the words come from: KilnShaperMod.OnLoad installs Mod.Text / Mod.TextIn. Before that (and in the host tests) a
// JsonLocale reads the locales/ folder beside KilnShaper.dll; a test can scope its own (in-memory) locale with Scope.
// Keys, placeholders and how to add a text: locales/README.md. The guard tests (tests/LocaleGuardTests.cs) read the keys
// from these calls, so a key must be a literal; a key made at run time needs a "// text-keys: <glob>" comment on its line.

/// <summary>Where <see cref="ShaperLocale"/> gets its words: Kiln's mod texts in the game, a <see cref="JsonLocale"/> in the
/// tests. Any thread.</summary>
internal interface ITextSource
{
    /// <summary>The text of <paramref name="key"/> in the game's language, placeholders filled (Mod.Text).</summary>
    string Text(string key, object?[] args);

    /// <summary>The text of <paramref name="key"/> in <paramref name="language"/> (Mod.TextIn).</summary>
    string TextIn(string language, string key, object?[] args);
}

/// <summary>Kiln's mod texts: the mod's own <c>Text</c> and <c>TextIn</c> (they are protected on <see cref="Mod"/>, so the
/// mod hands them over).</summary>
internal sealed class KilnTextSource(Func<string, object?[], string> text, Func<string, string, object?[], string> textIn) : ITextSource
{
    public string Text(string key, object?[] args) => text(key, args);

    public string TextIn(string language, string key, object?[] args) => textIn(language, key, args);
}

/// <summary>Kiln Shaper's texts: every player-visible string by key (see the comment block above). Any thread.</summary>
internal static class ShaperLocale
{
    /// <summary>The language of a player whose client never said one (an older client, the console): English.</summary>
    public const string English = ModLocale.Fallback;

    /// <summary>Current key name inserted into a client caption. Help on a server cannot know a player's bindings.</summary>
    public static string Key(string action)
    {
        var keys = Client.ShaperShortcuts.Display;
        return action switch
        {
            "cards" => keys.CardKeys,
            "back" => keys.Label(action, "Esc"),
            "size_pair" => keys.Pair("grow", "shrink", ShaperLocale.Get("wheel_keys.size")),
            "strength_pair" => keys.Pair("stronger", "weaker", ShaperLocale.Get("wheel_keys.strength")),
            "direction_pair" => keys.Pair("up", "down", ShaperLocale.Get("wheel_keys.direction")),
            _ => keys.Label(action),
        };
    }

    private static ITextSource? installed;
    private static readonly AsyncLocal<ITextSource?> scoped = new();
    private static readonly Lazy<JsonLocale> beside = new(() => JsonLocale.Beside(typeof(ShaperLocale).Assembly));

    private static ITextSource Source => scoped.Value ?? Volatile.Read(ref installed) ?? beside.Value;

    /// <summary>The text of <paramref name="key"/> in the game's language (client UI), placeholders filled from
    /// <paramref name="args"/>: <c>{0}</c>, <c>{1}</c>, or one object/dictionary for <c>{name}</c>. A key no file has comes
    /// back as the key.</summary>
    public static string Get(string key, params object?[] args) => Source.Text(key, args ?? []);

    /// <summary>The text of <paramref name="key"/> in <paramref name="language"/> (a player's, as their client said it; null
    /// or empty: English). The server half uses this for everything it sends a player.</summary>
    public static string In(string? language, string key, params object?[] args) =>
        Source.TextIn(string.IsNullOrWhiteSpace(language) ? English : language, key, args ?? []);

    /// <summary>A text core made (<see cref="TextRef"/>), in the game's language.</summary>
    public static string Resolve(TextRef text) => Source.Text(text.Key, text.Args ?? []);

    /// <summary>A text core made (<see cref="TextRef"/>), in <paramref name="language"/>.</summary>
    public static string ResolveIn(string? language, TextRef text) => In(language, text.Key, text.Args ?? []);

    /// <summary>Makes <paramref name="source"/> the texts of this mod (OnLoad). Disposing it puts back what was there, unless
    /// another install came since.</summary>
    public static IDisposable Install(ITextSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var before = Interlocked.Exchange(ref installed, source);
        return new Undo(() => Interlocked.CompareExchange(ref installed, before, source));
    }

    /// <summary>Tests: <paramref name="source"/> answers on this async flow only (other tests running at the same time keep
    /// theirs) until disposed.</summary>
    public static IDisposable Scope(ITextSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var before = scoped.Value;
        scoped.Value = source;
        return new Undo(() => scoped.Value = before);
    }

    private sealed class Undo(Action undo) : IDisposable
    {
        private Action? undo = undo;

        public void Dispose() => Interlocked.Exchange(ref undo, null)?.Invoke();
    }
}
