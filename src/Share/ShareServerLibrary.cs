using System.Text.Json;
using System.Text.RegularExpressions;
using KilnShaper.Core.Texts;
using KilnShaper.Operations;

namespace KilnShaper.Share;

/// <summary>Flat, safe-name server library. Save/load fully validate before bytes cross the library boundary.</summary>
public sealed class ShareServerLibrary(string directory) : IServerSchematicLibrary
{
    /// <summary>Guards the names for completion. The server's tick takes it, so nothing opens a file under it.</summary>
    private readonly object gate = new();
    /// <summary>Guards the listing, which reads every file's header when it is old. Off the tick only, as <see cref="files"/>.</summary>
    private readonly object listing = new();
    /// <summary>Guards the files themselves: one isn't replaced while it is read.</summary>
    private readonly object files = new();
    private readonly string root = Path.GetFullPath(directory);
    public bool Available => true;
    public string WhyUnavailable => "";
    public static bool SafeName(string name)
    {
        if (!Regex.IsMatch(name, "^[A-Za-z0-9_-]{1,64}\\z", RegexOptions.CultureInvariant)) return false;
        return !Regex.IsMatch(name, "^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
    /// <summary>The library name for a building name: lowercase, spaces as underscores ("My House" is my_house).</summary>
    public static string PlainName(string name) => Regex.Replace(name.Trim(), "\\s+", "_").ToLowerInvariant();
    private string FilePath(string name)
    {
        if (!SafeName(name)) throw TextErrors.InvalidData(TextRef.Of("share.library.bad_name"), "Use a blueprint name with letters, numbers, dashes or underscores, not a path.");
        if (Directory.Exists(root) && (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) throw TextErrors.InvalidData(TextRef.Of("share.library.folder_link"), "The server blueprint folder cannot be a link.");
        return Path.Combine(root, name.ToLowerInvariant() + ".kschem");
    }
    private static void NoLink(string path)
    {
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw TextErrors.InvalidData(TextRef.Of("share.library.file_link"), "A saved blueprint cannot be a link.");
    }
    internal bool Contains(string name)
    {
        lock (gate)
        {
            try { return File.Exists(FilePath(name)); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) { return false; }
        }
    }
    public bool TryLoad(string name, out byte[] bytes)
    {
        lock (files)
        {
            bytes = [];
            try { string path = FilePath(name); NoLink(path); bytes = ShareFiles.Read(path); return true; }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) { return false; }
        }
    }
    /// <summary>Listing cache: rebuilt after a save or delete, when the folder changes, or after a minute (hand-edited files).</summary>
    private SchematicListing[]? cached;
    private int changed;
    private DateTime cachedFolderTime;
    private long cachedAt;
    internal int HeaderReads { get; private set; }
    internal void Refresh() { Interlocked.Exchange(ref changed, 1); lock (gate) nameCache = null; }
    private string[]? nameCache;
    private DateTime nameFolderTime;
    private long namesAt;
    /// <summary>Cheap completion: directory entries only, cached independently of the header listing.</summary>
    public IReadOnlyList<string> CompletionNames
    {
        get
        {
            lock (gate)
            {
                try
                {
                    if (!Directory.Exists(root) || (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) return [];
                    var time = Directory.GetLastWriteTimeUtc(root); long now = Environment.TickCount64;
                    if (nameCache is not null && time == nameFolderTime && now - namesAt < 60_000) return nameCache;
                    nameCache = Directory.EnumerateFiles(root, "*.kschem").Select(Path.GetFileNameWithoutExtension)
                        .OfType<string>().Where(n => SafeName(n) && n == PlainName(n)).Order(StringComparer.Ordinal).Take(4096).ToArray();
                    nameFolderTime = time; namesAt = now; return nameCache;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
            }
        }
    }
    public SchematicPage List(int offset, int limit)
    {
        lock (listing)
        {
            offset = Math.Max(0, offset); limit = Math.Clamp(limit, 1, 12);
            var rows = Rows();
            return new(rows.Skip(offset).Take(limit).ToArray(), rows.Length);
        }
    }
    private SchematicListing[] Rows()
    {
        try
        {
            if (Interlocked.Exchange(ref changed, 0) == 1) cached = null;
            if (!Directory.Exists(root) || (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) { cached = null; return []; }
            DateTime folderTime = Directory.GetLastWriteTimeUtc(root); long now = Environment.TickCount64;
            if (cached is not null && folderTime == cachedFolderTime && now - cachedAt < 60_000) return cached;
            var rows = new List<SchematicListing>();
            foreach (string path in Directory.EnumerateFiles(root, "*.kschem").Order(StringComparer.Ordinal))
            {
                Core.LongWork.Step(); // no token: everyone gets this list
                // Loads resolve lowercase names only, so a hand-copied "Hall.kschem" would list but never load.
                string name = Path.GetFileNameWithoutExtension(path); if (!SafeName(name) || name != name.ToLowerInvariant()) continue;
                try
                {
                    // One file at a time: a save or delete waits for that one, not for the whole folder. Windows refuses to
                    // replace a file that is open.
                    lock (files) { if (Row(name, path) is { } row) rows.Add(row); }
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { }
            }
            cached = [.. rows]; cachedFolderTime = folderTime; cachedAt = now; return cached;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { cached = null; return []; }
    }
    private SchematicListing? Row(string name, string path)
    {
        NoLink(path); var info = new FileInfo(path); if (info.Length > ShareFiles.MaxFileBytes) return null;
        HeaderReads++; Core.Schematics.SchematicHeader header;
        using (var input = File.OpenRead(path)) header = Core.Schematics.SchematicSitePackage.ReadBlueprintHeader(input);
        string author = header.Shaper?.Author ?? header.Author; DateTimeOffset saved = info.LastWriteTimeUtc;
        try
        {
            string metadata = path + ".json";
            if (File.Exists(metadata) && (File.GetAttributes(metadata) & FileAttributes.ReparsePoint) == 0 && new FileInfo(metadata).Length <= 4096)
            {
                using var json = JsonDocument.Parse(File.ReadAllBytes(metadata));
                string note = json.RootElement.GetProperty("author").GetString() ?? author;
                saved = json.RootElement.GetProperty("saved").GetDateTimeOffset(); author = note;
            }
        }
        // Damaged notes only lose the saved-by line; the building itself stays listed.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { }
        return new(name, author.Length > 100 ? author[..100] : author, info.Length, saved);
    }
    public LibraryResult Save(string name, byte[] bytes, string authorName) => Save(name, bytes, authorName, maxCells: 0, replace: true)!;

    /// <summary>Checks the file (once, <paramref name="maxCells"/> too: 0 means any size) and writes it. Null when one of that
    /// name is there already and <paramref name="replace"/> is false. Off the tick: it takes a while for a big one.</summary>
    internal LibraryResult? Save(string name, byte[] bytes, string authorName, long maxCells, bool replace)
    {
        string? temp = null, metaTemp = null;
        try
        {
            string path = FilePath(name); ShareFiles.Validate(bytes, maxCells); NoLink(path); NoLink(path + ".json");
            if (authorName.Length > 100 || authorName.Any(char.IsControl)) throw TextErrors.InvalidData(TextRef.Of("share.library.bad_builder"), "The builder name is invalid.");
            Directory.CreateDirectory(root); temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp"; metaTemp = temp + ".json";
            ShareFiles.WriteNew(temp, bytes);
            ShareFiles.WriteNew(metaTemp, JsonSerializer.SerializeToUtf8Bytes(new { author = authorName, saved = DateTimeOffset.UtcNow }));
            lock (files)
            {
                if (!replace && File.Exists(path)) return null;
                NoLink(path); NoLink(path + ".json");
                File.Move(temp, path, true); File.Move(metaTemp, path + ".json", true);
            }
            Refresh();
            return LibraryResult.Said(true, TextRef.Of("share.library.saved"));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) { return Failed(e, TextRef.Of("share.library.save_failed")); }
        finally { if (temp is not null && File.Exists(temp)) File.Delete(temp); if (metaTemp is not null && File.Exists(metaTemp)) File.Delete(metaTemp); }
    }
    public LibraryResult Delete(string name)
    {
        try
        {
            lock (files)
            {
                string path = FilePath(name); NoLink(path); NoLink(path + ".json");
                if (!File.Exists(path)) return LibraryResult.Said(false, TextRef.Of("share.not_in_library"));
                File.Delete(path); File.Delete(path + ".json");
            }
            Refresh();
            return LibraryResult.Said(true, TextRef.Of("share.library.removed"));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) { return Failed(e, TextRef.Of("share.library.remove_failed")); }
    }
    /// <summary>A refused change: a bad file's own words (in the player's language when it has a key), else
    /// <paramref name="otherwise"/>.</summary>
    internal static LibraryResult Failed(Exception e, TextRef otherwise) =>
        e is InvalidDataException ? TextErrors.TextOf(e) is { } words ? LibraryResult.Said(false, words) : new(false, e.Message)
            : LibraryResult.Said(false, otherwise);
}
