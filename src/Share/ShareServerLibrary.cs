using System.Text.Json;
using System.Text.RegularExpressions;
using KilnShaper.Core.Texts;
using KilnShaper.Operations;

namespace KilnShaper.Share;

/// <summary>Flat, safe-name server library. Save/load fully validate before bytes cross the library boundary.</summary>
public sealed class ShareServerLibrary(string directory) : IServerSchematicLibrary
{
    private readonly object gate = new();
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
        lock (gate)
        {
            bytes = [];
            try { string path = FilePath(name); NoLink(path); bytes = ShareFiles.Read(path); return true; }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) { return false; }
        }
    }
    /// <summary>Listing cache: rebuilt after a save or delete, when the folder changes, or after a minute (hand-edited files).</summary>
    private SchematicListing[]? cached;
    private DateTime cachedFolderTime;
    private long cachedAt;
    internal int HeaderReads { get; private set; }
    internal void Refresh() { lock (gate) { cached = null; nameCache = null; } }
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
        lock (gate)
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
            if (!Directory.Exists(root) || (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) { cached = null; return []; }
            DateTime folderTime = Directory.GetLastWriteTimeUtc(root); long now = Environment.TickCount64;
            if (cached is not null && folderTime == cachedFolderTime && now - cachedAt < 60_000) return cached;
            var rows = new List<SchematicListing>();
            foreach (string path in Directory.EnumerateFiles(root, "*.kschem").Order(StringComparer.Ordinal))
            {
                // Loads resolve lowercase names only, so a hand-copied "Hall.kschem" would list but never load.
                string name = Path.GetFileNameWithoutExtension(path); if (!SafeName(name) || name != name.ToLowerInvariant()) continue;
                try
                {
                    NoLink(path); var info = new FileInfo(path); if (info.Length > ShareFiles.MaxFileBytes) continue;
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
                    rows.Add(new(name, author.Length > 100 ? author[..100] : author, info.Length, saved));
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { }
            }
            cached = [.. rows]; cachedFolderTime = folderTime; cachedAt = now; return cached;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { cached = null; return []; }
    }
    public LibraryResult Save(string name, byte[] bytes, string authorName)
    {
        lock (gate)
        {
            string? temp = null, metaTemp = null;
            try
            {
                string path = FilePath(name); ShareFiles.Validate(bytes); NoLink(path); NoLink(path + ".json");
                if (authorName.Length > 100 || authorName.Any(char.IsControl)) throw TextErrors.InvalidData(TextRef.Of("share.library.bad_builder"), "The builder name is invalid.");
                Directory.CreateDirectory(root); temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp"; metaTemp = temp + ".json";
                File.WriteAllBytes(temp, bytes);
                File.WriteAllBytes(metaTemp, JsonSerializer.SerializeToUtf8Bytes(new { author = authorName, saved = DateTimeOffset.UtcNow }));
                cached = null; nameCache = null; File.Move(temp, path, true); File.Move(metaTemp, path + ".json", true);
                return LibraryResult.Said(true, TextRef.Of("share.library.saved"));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) { return Failed(e, TextRef.Of("share.library.save_failed")); }
            finally { if (temp is not null && File.Exists(temp)) File.Delete(temp); if (metaTemp is not null && File.Exists(metaTemp)) File.Delete(metaTemp); }
        }
    }
    public LibraryResult Delete(string name)
    {
        lock (gate)
        {
            try
            {
                string path = FilePath(name); NoLink(path); NoLink(path + ".json");
                if (!File.Exists(path)) return LibraryResult.Said(false, TextRef.Of("share.not_in_library"));
                cached = null; nameCache = null; File.Delete(path); File.Delete(path + ".json"); return LibraryResult.Said(true, TextRef.Of("share.library.removed"));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) { return Failed(e, TextRef.Of("share.library.remove_failed")); }
        }
    }
    /// <summary>A refused change: a bad file's own words (in the player's language when it has a key), else
    /// <paramref name="otherwise"/>.</summary>
    private static LibraryResult Failed(Exception e, TextRef otherwise) =>
        e is InvalidDataException ? TextErrors.TextOf(e) is { } words ? LibraryResult.Said(false, words) : new(false, e.Message)
            : LibraryResult.Said(false, otherwise);
}
