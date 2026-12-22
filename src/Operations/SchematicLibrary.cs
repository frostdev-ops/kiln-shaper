namespace KilnShaper.Operations;

/// <summary>The server's schematic library (M10 builds it: storage, listing, permissions, moving schematics between the
/// player's inbox, the server and the player's PC). Shaper's <c>schem load</c> and <c>paste</c> look in the player's
/// <see cref="IServerSchematicInbox"/> first, then <see cref="TryLoad"/>. Until a lane swaps one in
/// (<c>ShaperServices.Library</c>, from its server feature), <see cref="UnavailableSchematicLibrary"/> refuses everything
/// in plain words. Any thread; an implementation locks its own files.</summary>
public interface IServerSchematicLibrary
{
    /// <summary>Whether the library works on this server.</summary>
    bool Available { get; }

    /// <summary>Why not, in plain words.</summary>
    string WhyUnavailable { get; }

    /// <summary>Why not, in <paramref name="language"/> (a player's). Defaults to <see cref="WhyUnavailable"/>.</summary>
    string WhyUnavailableIn(string? language) => WhyUnavailable;

    /// <summary>A page of the library, by name.</summary>
    SchematicPage List(int offset, int limit);

    /// <summary>Cached plain file names only, without opening headers. Completion may include damaged files.</summary>
    IReadOnlyList<string> CompletionNames => [];

    /// <summary>A schematic's bytes by name (case-insensitive). Any thread (perf-mod review: a paste reads the file off the
    /// tick), as <see cref="CompletionNames"/>.</summary>
    bool TryLoad(string name, out byte[] bytes);

    /// <summary>Saves validated bytes under a name, recording who made it.</summary>
    LibraryResult Save(string name, byte[] bytes, string authorName);

    /// <summary>Removes a schematic.</summary>
    LibraryResult Delete(string name);
}

/// <summary>One library entry.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Author">Who saved it (a player name).</param>
/// <param name="Bytes">Its size.</param>
/// <param name="Saved">When it was saved.</param>
public sealed record SchematicListing(string Name, string Author, long Bytes, DateTimeOffset Saved);

/// <summary>A page of the library.</summary>
/// <param name="Items">This page's entries.</param>
/// <param name="Total">Entries in all.</param>
public sealed record SchematicPage(IReadOnlyList<SchematicListing> Items, int Total)
{
    /// <summary>An empty page.</summary>
    public static SchematicPage Empty { get; } = new([], 0);
}

/// <summary>What a library change did.</summary>
/// <param name="Ok">It happened.</param>
/// <param name="Text">A plain sentence for the player, in English.</param>
/// <param name="Words">The same sentence as a key, for <see cref="TextIn"/>; null when <paramref name="Text"/> is all there is.</param>
public sealed record LibraryResult(bool Ok, string Text, Core.Texts.TextRef? Words = null)
{
    /// <summary>A result whose words are <paramref name="words"/> (English in <see cref="Text"/>).</summary>
    public static LibraryResult Said(bool ok, Core.Texts.TextRef words) => new(ok, ShaperLocale.ResolveIn(ShaperLocale.English, words), words);

    /// <summary>The sentence in <paramref name="language"/> (a player's).</summary>
    public string TextIn(string? language) => Words is { } words ? ShaperLocale.ResolveIn(language, words) : Text;
}

/// <summary>The library while no lane provides one: empty, and every change is refused in plain words.</summary>
public sealed class UnavailableSchematicLibrary : IServerSchematicLibrary
{
    /// <summary>The one instance.</summary>
    public static UnavailableSchematicLibrary Instance { get; } = new();

    /// <inheritdoc/>
    public bool Available => false;

    /// <inheritdoc/>
    public string WhyUnavailable => WhyUnavailableIn(ShaperLocale.English);

    /// <inheritdoc/>
    public string WhyUnavailableIn(string? language) => ShaperLocale.In(language, "errors.no_library");

    /// <inheritdoc/>
    public SchematicPage List(int offset, int limit) => SchematicPage.Empty;

    /// <inheritdoc/>
    public bool TryLoad(string name, out byte[] bytes)
    {
        bytes = [];
        return false;
    }

    /// <inheritdoc/>
    public LibraryResult Save(string name, byte[] bytes, string authorName) => LibraryResult.Said(false, Core.Texts.TextRef.Of("errors.no_library"));

    /// <inheritdoc/>
    public LibraryResult Delete(string name) => LibraryResult.Said(false, Core.Texts.TextRef.Of("errors.no_library"));
}
