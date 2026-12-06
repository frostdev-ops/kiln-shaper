namespace KilnShaper.Core.Texts;

/// <summary>A player-visible text as core hands it to the mod: a key of the mod's <c>locales/en.json</c> and its placeholder
/// values. core/ has no Kiln and no locale files, so it never makes the words itself: the mod turns a <see cref="TextRef"/>
/// into the player's language at the edge (<c>KilnShaper.ShaperLocale.Resolve(TextRef)</c> / <c>ResolveIn(language, TextRef)</c>).
/// Write it as <c>TextRef.Of("errors.example", value)</c> with the key as a literal: the guard tests read the keys from
/// that call.</summary>
/// <param name="Key">The dotted key (<c>"errors.no_selection"</c>).</param>
/// <param name="Args">Values for <c>{0}</c>, <c>{1}</c>; or one object or dictionary for <c>{name}</c>.</param>
public readonly record struct TextRef(string Key, object?[] Args)
{
    /// <summary>A text by key, with its placeholder values.</summary>
    public static TextRef Of(string key, params object?[] args)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        return new(key, args ?? []);
    }

    /// <summary>The key, for logs and tests (never shown to a player as is).</summary>
    public override string ToString() => Key;
}
