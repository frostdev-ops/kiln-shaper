namespace KilnShaper.Core.Schematics;

/// <summary>A library item. Thumbnail references are opaque; the index never opens paths or URLs from a header.</summary>
public sealed record SchematicLibraryEntry(string Path, string Name, SchematicSize Size, long CellCount, int PropCount,
    string Author, IReadOnlyList<string> Tags, string? ThumbnailReference, byte[]? ThumbnailPng, long FileLength, DateTime ModifiedUtc);
public sealed record SchematicIndexError(string Path, string Message);
public sealed record SchematicRescan(int Read, int Reused, int Removed, IReadOnlyList<SchematicIndexError> Errors);

/// <summary>A flat local folder of schematics, cached by full path, length and UTC mtime. Rescans are serialized; Search reads the last snapshot.
/// Unchanged files (including failures) never have their headers reopened. Same-length/same-mtime edits require force=true.</summary>
public sealed class SchematicLibrary
{
    private sealed record Cached(long Length, DateTime Modified, SchematicLibraryEntry? Entry, SchematicIndexError? Error);
    private readonly Dictionary<string, Cached> cache = new(StringComparer.Ordinal);
    public string DirectoryPath { get; }
    public IReadOnlyList<SchematicLibraryEntry> Entries { get; private set; } = [];

    public SchematicLibrary(string directory) => DirectoryPath = System.IO.Path.GetFullPath(directory);

    /// <summary>Scans only the top-level folder. Symbolic links are skipped. A bad file removes its old item, not other items.</summary>
    public SchematicRescan Rescan(bool force = false)
    {
        // Overlapping rescans (e.g. a file watcher and a UI refresh) serialize; Entries is swapped as one snapshot.
        lock (cache) return RescanLocked(force);
    }

    private SchematicRescan RescanLocked(bool force)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var errors = new List<SchematicIndexError>();
        int read = 0, reused = 0;
        try
        {
            if (Directory.Exists(DirectoryPath))
                foreach (var path in Directory.EnumerateFiles(DirectoryPath).Order(StringComparer.Ordinal))
                {
                    LongWork.Step();
                    if (!System.IO.Path.GetExtension(path).Equals(".kschem", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        var info = new FileInfo(path);
                        if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        seen.Add(path);
                        if (!force && cache.TryGetValue(path, out var old) && old.Length == info.Length && old.Modified == info.LastWriteTimeUtc)
                        {
                            reused++;
                            if (old.Error is not null) errors.Add(old.Error);
                            continue;
                        }
                        read++;
                        try
                        {
                            using var input = File.OpenRead(path);
                            var header = SchematicSitePackage.ReadBlueprintHeader(input);
                            var metadata = header.Shaper;
                            var name = string.IsNullOrWhiteSpace(header.Name) ? System.IO.Path.GetFileNameWithoutExtension(path) : header.Name;
                            var entry = new SchematicLibraryEntry(path, name, header.Size, header.CellCount, header.PropCount,
                                metadata?.Author ?? header.Author, metadata?.Tags ?? [], metadata?.ThumbnailReference, metadata?.ThumbnailPng,
                                info.Length, info.LastWriteTimeUtc);
                            cache[path] = new(info.Length, info.LastWriteTimeUtc, entry, null);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                        {
                            var error = new SchematicIndexError(path, ex.Message);
                            cache[path] = new(info.Length, info.LastWriteTimeUtc, null, error); errors.Add(error);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        cache.Remove(path);
                        errors.Add(new(path, ex.Message));
                    }
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Preserve cached files on a transient enumeration failure rather than pretending the library was deleted.
            errors.Add(new(DirectoryPath, ex.Message));
            return new(read, reused, 0, errors.AsReadOnly());
        }
        int removed = 0;
        foreach (var path in cache.Keys.Where(p => !seen.Contains(p)).ToArray()) { cache.Remove(path); removed++; }
        Entries = Array.AsReadOnly(cache.Values.Where(c => c.Entry is not null).Select(c => c.Entry!)
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Path, StringComparer.Ordinal).ToArray());
        return new(read, reused, removed, errors.AsReadOnly());
    }

    /// <summary>Case-insensitive AND search over name, author and tags; tag filters all must match. Counts come from Kiln fields,
    /// never untrusted Shaper summary counts. Returns the most recent scan's snapshot. <paramref name="maxCells"/>: null, 0 or
    /// less means no limit (a group's cell limit of 0, the default since 1.2.0).</summary>
    public IReadOnlyList<SchematicLibraryEntry> Search(string? text = null, IReadOnlyList<string>? tags = null, long? maxCells = null)
    {
        string[] terms = (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return Entries.Where(entry => (maxCells is not > 0 || entry.CellCount <= maxCells)
            && (tags is null || tags.All(t => entry.Tags.Contains(t, StringComparer.OrdinalIgnoreCase)))
            && terms.All(term => entry.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
                || entry.Author.Contains(term, StringComparison.OrdinalIgnoreCase)
                || entry.Tags.Any(t => t.Contains(term, StringComparison.OrdinalIgnoreCase)))).ToArray();
    }
}
