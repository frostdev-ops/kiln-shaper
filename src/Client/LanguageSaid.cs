namespace KilnShaper.Client;

/// <summary>The game language the client last told the server (<see cref="Protocol.ShaperLanguage"/>): said with every
/// hello, then again when the player changes the game's language, which is looked at no more than once per
/// <see cref="PollMs"/> (Kiln reads <c>Game.Language</c> when asked). Client main thread.</summary>
internal sealed class LanguageSaid
{
    /// <summary>How often the game's language is looked at between hellos.</summary>
    public const long PollMs = 1000;

    private string? said;
    private long checkedAt;

    /// <summary>The language told last (null: none this session).</summary>
    public string? Said => said;

    /// <summary>The language to send now, or null. <paramref name="atHello"/>: a hello is going out, so the language goes
    /// first whatever was said before (the server may be a new one). Otherwise only after a hello this session, at most once
    /// per <see cref="PollMs"/>, and only when it changed. A <paramref name="read"/> that throws sends nothing.</summary>
    public string? Next(long now, Func<string> read, bool atHello)
    {
        if (!atHello && (said is null || now - checkedAt < PollMs)) return null;
        checkedAt = now;
        string? language;
        try { language = read(); }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
        if (string.IsNullOrWhiteSpace(language) || (!atHello && language == said)) return null;
        return said = language;
    }

    /// <summary>A new world (or none): the next hello says the language again.</summary>
    public void Reset() => said = null;
}
