using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using KilnShaper.Core.Schematics;

namespace KilnShaper.Share;

/// <summary>Recorded origin and attribution for a blueprint saved to this PC, kept in a sibling .source.json sidecar so
/// the .kschem bytes stay untouched and verifiable against Crucible's SHA-256.</summary>
public sealed record BlueprintSourceRecord(
    string? Code,
    string? SourceSha256,
    string? Author,
    string? AuthorId,
    string? OriginalName,
    string Origin,
    DateTimeOffset? UpdatedUtc,
    DateTimeOffset ImportedUtc);

/// <summary>Relationship between a Crucible entry and this PC's saved blueprint files.</summary>
public enum BlueprintLocalMatchKind
{
    /// <summary>No saved local copy matches this Crucible code or content hash.</summary>
    None,
    /// <summary>An existing saved copy has the exact same file SHA-256 as Crucible.</summary>
    SameVersion,
    /// <summary>An unedited earlier import of this code exists, and Crucible now serves a different version.</summary>
    RemoteChanged,
    /// <summary>A local file for this code has local edits or player ownership and differs from Crucible.</summary>
    LocallyEdited,
    /// <summary>A local file matches this code, and Crucible metadata omitted a content hash to compare before fetch.</summary>
    SameCodeUnverified,
}

/// <summary>Cached local file facts (SHA-256, terrain presence and provenance sidecar) for one .kschem file.</summary>
public sealed record BlueprintLocalFileInfo(
    string Path,
    string FileSha256,
    bool? HasTerrain,
    BlueprintSourceRecord? Provenance)
{
    public bool IsLocallyEdited => Provenance?.SourceSha256 is { Length: 64 } originHash &&
        !string.Equals(originHash, FileSha256, StringComparison.OrdinalIgnoreCase);

    public string? SourceCode => Provenance?.Code;
}

/// <summary>Result of matching a Crucible entry against this PC's blueprint library.</summary>
public sealed record BlueprintLocalMatch(
    BlueprintLocalMatchKind Kind,
    SchematicLibraryEntry? Entry,
    BlueprintLocalFileInfo? FileInfo);

/// <summary>How an import from Crucible handles an existing local file with different content.</summary>
public enum BlueprintImportConflictMode
{
    /// <summary>Stop without overwriting or duplicating so the player chooses explicitly.</summary>
    Ask,
    /// <summary>Keep the existing local copy untouched.</summary>
    KeepLocal,
    /// <summary>Replace the existing local file and update its provenance record.</summary>
    ReplaceExisting,
    /// <summary>Save Crucible's bytes under a new sibling filename, leaving the existing file untouched.</summary>
    SaveAsNewCopy,
}

/// <summary>Outcome of importing or checking a Crucible blueprint against this PC's library.</summary>
public enum BlueprintImportOutcomeKind
{
    SavedNew,
    AlreadySameVersion,
    UpdatedExisting,
    SavedSeparateCopy,
    ConflictPending,
    KeptLocal,
    Unavailable,
    Failed,
}

/// <summary>Structured result of a deduplicated Crucible import attempt.</summary>
public sealed record BlueprintImportResult(
    BlueprintImportOutcomeKind Kind,
    string Code,
    string? SavedPath,
    string? FileSha256,
    BlueprintLocalMatchKind MatchKind,
    string Status,
    byte[]? PendingBytes = null,
    SchematicLibraryEntry? ExistingEntry = null)
{
    /// <summary>Full path of the existing local file that matched or conflicted (even if unindexed).</summary>
    public string? ExistingPath { get; init; }
    /// <summary>Fresh on-disk SHA-256 of the existing local file when checked.</summary>
    public string? ExistingSha256 { get; init; }
}

/// <summary>Reads and writes bounded sibling provenance sidecars (.source.json) without modifying .kschem bytes or
/// following links. A missing or damaged sidecar never prevents using its blueprint.</summary>
public static class BlueprintProvenance
{
    public const int MaxSidecarBytes = 8192;
    public const string OriginCrucible = "crucible";
    public const string OriginServerLibrary = "server_library";
    public const string OriginServerCopy = "server_copy";

    public static string SidecarPath(string schematicPath) => schematicPath + ".source.json";

    public static string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public static string? TryHashFile(string path)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                return null;
            using var stream = File.OpenRead(path);
            if (stream.Length > ShareFiles.MaxFileBytes) return null;
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public static BlueprintSourceRecord? TryRead(string schematicPath)
    {
        try
        {
            if (string.IsNullOrEmpty(schematicPath)) return null;
            string sidecar = SidecarPath(schematicPath);
            if (!File.Exists(sidecar) || (File.GetAttributes(sidecar) & FileAttributes.ReparsePoint) != 0) return null;
            var info = new FileInfo(sidecar);
            if (info.Length is <= 0 or > MaxSidecarBytes) return null;
            using var json = JsonDocument.Parse(File.ReadAllBytes(sidecar));
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            string? code = ReadText(root, "code", 20);
            if (code is not null)
            {
                if (!ShareGalleryClient.TryCode(code, out var canonical)) return null;
                code = canonical;
            }
            string? sha = ReadText(root, "sourceSha256", 64);
            if (sha is not null)
            {
                if (sha.Length != 64 || sha.Any(c => !char.IsAsciiHexDigit(c))) return null;
                sha = sha.ToLowerInvariant();
            }
            string origin = ReadText(root, "origin", 32) ?? OriginCrucible;
            string? author = ReadText(root, "author", 100);
            string? authorId = ReadText(root, "authorId", 100);
            string? originalName = ReadText(root, "originalName", 100);
            DateTimeOffset? updated = ReadDate(root, "updatedUtc");
            DateTimeOffset imported = ReadDate(root, "importedUtc") ?? info.LastWriteTimeUtc;
            return new(code, sha, author, authorId, originalName, origin, updated, imported);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException or FormatException)
        {
            return null;
        }
    }

    public static void Write(string schematicPath, BlueprintSourceRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        string full = Path.GetFullPath(schematicPath);
        string? dir = Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return;
        string sidecar = SidecarPath(full);
        if (File.Exists(sidecar) && (File.GetAttributes(sidecar) & FileAttributes.ReparsePoint) != 0) return;
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            code = record.Code,
            sourceSha256 = record.SourceSha256,
            author = SanitizeText(record.Author, 100),
            authorId = SanitizeText(record.AuthorId, 100),
            originalName = SanitizeText(record.OriginalName, 100),
            origin = SanitizeText(record.Origin, 32) ?? OriginCrucible,
            updatedUtc = record.UpdatedUtc?.ToString("O", CultureInfo.InvariantCulture),
            importedUtc = record.ImportedUtc.ToString("O", CultureInfo.InvariantCulture),
        });
        string temp = sidecar + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            ShareFiles.WriteNew(temp, payload);
            File.Move(temp, sidecar, true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    /// <summary>The name a separate copy of this version of a shared blueprint gets first.</summary>
    internal static string SeparateStem(string canonicalCode, string sha256Hex) =>
        canonicalCode + "_" + (sha256Hex.Length >= 8 ? sha256Hex[..8].ToLowerInvariant() : "copy");

    /// <summary>Chooses a safe, non-colliding sibling blueprint filename for saving a changed Crucible version without
    /// overwriting an existing local copy.</summary>
    public static string NextSeparateFileName(string directory, string canonicalCode, string sha256Hex)
    {
        string stem = SeparateStem(canonicalCode, sha256Hex);
        if (!File.Exists(Path.Combine(directory, stem + ".kschem"))) return stem;
        for (int n = 2; n < 1000; n++)
        {
            string candidate = stem + "_" + n.ToString(CultureInfo.InvariantCulture);
            if (!File.Exists(Path.Combine(directory, candidate + ".kschem"))) return candidate;
        }
        return canonicalCode + "_" + Guid.NewGuid().ToString("N")[..8];
    }

    private static string? SanitizeText(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string cleaned = string.Concat(value.Where(c => !char.IsControl(c))).Trim();
        if (cleaned.Length == 0) return null;
        return cleaned.Length > max ? cleaned[..max] : cleaned;
    }

    private static string? ReadText(JsonElement root, string key, int max)
    {
        if (!root.TryGetProperty(key, out var el) || el.ValueKind != JsonValueKind.String) return null;
        string value = el.GetString() ?? "";
        return value.Length == 0 || value.Length > max || value.Any(char.IsControl) ? null : value;
    }

    private static DateTimeOffset? ReadDate(JsonElement root, string key)
    {
        if (ReadText(root, key, 64) is not { } text) return null;
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value) ? value : null;
    }
}

/// <summary>Incremental cache of SHA-256, terrain presence and provenance sidecars for this PC's blueprint library.</summary>
public sealed class BlueprintLocalIndex
{
    private sealed record Cached(long Length, DateTime ModifiedUtc, long SidecarLength, DateTime SidecarModifiedUtc, BlueprintLocalFileInfo Info);
    private readonly Dictionary<string, Cached> cache = new(StringComparer.Ordinal);

    public BlueprintLocalFileInfo? Inspect(SchematicLibraryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return InspectPath(entry.Path);
    }

    public BlueprintLocalFileInfo? InspectPath(string path, long? knownLength = null, DateTime? knownModifiedUtc = null) =>
        InspectPathCore(path, bypassCache: false);

    /// <summary>Re-hashes the file on disk without relying on cached length/timestamp metadata.</summary>
    public BlueprintLocalFileInfo? InspectFresh(string path) =>
        InspectPathCore(path, bypassCache: true);

    private BlueprintLocalFileInfo? InspectPathCore(string path, bool bypassCache)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                return null;
            string full = Path.GetFullPath(path);
            var fi = new FileInfo(full);
            long len = fi.Length;
            DateTime mod = fi.LastWriteTimeUtc;

            string sidecar = BlueprintProvenance.SidecarPath(full);
            long sidecarLen = -1;
            DateTime sidecarMod = default;
            if (File.Exists(sidecar) && (File.GetAttributes(sidecar) & FileAttributes.ReparsePoint) == 0)
            {
                var si = new FileInfo(sidecar);
                sidecarLen = si.Length;
                sidecarMod = si.LastWriteTimeUtc;
            }

            if (!bypassCache)
            {
                lock (cache)
                {
                    if (cache.TryGetValue(full, out var hit) && hit.Length == len && hit.ModifiedUtc == mod &&
                        hit.SidecarLength == sidecarLen && hit.SidecarModifiedUtc == sidecarMod)
                        return hit.Info;
                }
            }

            string? sha = BlueprintProvenance.TryHashFile(full);
            if (sha is null) return null;
            bool? hasTerrain = ShareFiles.TryDetectTerrain(full);
            var provenance = sidecarLen > 0 ? BlueprintProvenance.TryRead(full) : null;
            var info = new BlueprintLocalFileInfo(full, sha, hasTerrain, provenance);
            lock (cache)
            {
                if (cache.Count >= 1024) cache.Clear();
                cache[full] = new(len, mod, sidecarLen, sidecarMod, info);
            }
            return info;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public void Invalidate(string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        lock (cache) cache.Remove(Path.GetFullPath(path));
    }

    /// <summary>Matches a Crucible entry against local files by content SHA-256 first, then by recorded code or filename.</summary>
    public BlueprintLocalMatch Match(ShareGalleryEntry remote, IReadOnlyList<SchematicLibraryEntry> entries) =>
        MatchCore(remote, entries, fresh: false);

    /// <summary>Matches a Crucible entry against local files using fresh on-disk hashes (catches same-length/same-mtime edits).</summary>
    public BlueprintLocalMatch MatchFresh(ShareGalleryEntry remote, IReadOnlyList<SchematicLibraryEntry> entries) =>
        MatchCore(remote, entries, fresh: true);

    private BlueprintLocalMatch MatchCore(ShareGalleryEntry remote, IReadOnlyList<SchematicLibraryEntry> entries, bool fresh)
    {
        ArgumentNullException.ThrowIfNull(remote);
        var inspected = new List<(SchematicLibraryEntry Entry, BlueprintLocalFileInfo Info)>(entries.Count);
        foreach (var entry in entries)
        {
            if ((fresh ? InspectFresh(entry.Path) : Inspect(entry)) is { } info) inspected.Add((entry, info));
        }

        if (remote.Sha256 is { Length: 64 } remoteHash)
        {
            var sameCodeAndHash = inspected.FirstOrDefault(x =>
                string.Equals(x.Info.FileSha256, remoteHash, StringComparison.OrdinalIgnoreCase) &&
                MatchesCode(x.Entry, x.Info, remote.Code));
            if (sameCodeAndHash.Entry is not null)
                return new(BlueprintLocalMatchKind.SameVersion, sameCodeAndHash.Entry, sameCodeAndHash.Info);

            var anySameHash = inspected.FirstOrDefault(x =>
                string.Equals(x.Info.FileSha256, remoteHash, StringComparison.OrdinalIgnoreCase));
            if (anySameHash.Entry is not null)
                return new(BlueprintLocalMatchKind.SameVersion, anySameHash.Entry, anySameHash.Info);
        }

        var byCode = FindBestCodeMatch(remote.Code, inspected);
        if (byCode.Entry is null) return new(BlueprintLocalMatchKind.None, null, null);

        var infoMatch = byCode.Info!;
        bool unverifiedOrigin = infoMatch.Provenance?.SourceSha256 is not { Length: 64 };
        if (remote.Sha256 is { Length: 64 })
        {
            bool editedOrOwned = infoMatch.IsLocallyEdited || unverifiedOrigin;
            return new(editedOrOwned ? BlueprintLocalMatchKind.LocallyEdited : BlueprintLocalMatchKind.RemoteChanged, byCode.Entry, infoMatch);
        }
        if (infoMatch.IsLocallyEdited)
            return new(BlueprintLocalMatchKind.LocallyEdited, byCode.Entry, infoMatch);
        if (infoMatch.Provenance?.UpdatedUtc is { } localUpdated && remote.Updated is { } remoteUpdated && localUpdated != remoteUpdated)
            return new(unverifiedOrigin ? BlueprintLocalMatchKind.LocallyEdited : BlueprintLocalMatchKind.RemoteChanged, byCode.Entry, infoMatch);
        return new(BlueprintLocalMatchKind.SameCodeUnverified, byCode.Entry, infoMatch);
    }

    /// <summary>Finds an existing local copy by its downloaded byte SHA-256, or by its Crucible code / filename.</summary>
    public (SchematicLibraryEntry? SameHashEntry, BlueprintLocalFileInfo? SameHashInfo, SchematicLibraryEntry? CodeEntry, BlueprintLocalFileInfo? CodeInfo)
        MatchDownloaded(string canonicalCode, string downloadedSha256, IReadOnlyList<SchematicLibraryEntry> entries) =>
        MatchDownloadedCore(canonicalCode, downloadedSha256, entries, fresh: false, preferredPath: null);

    /// <summary>Finds an existing local copy using fresh on-disk hashes so edits made while fetching are never missed.</summary>
    public (SchematicLibraryEntry? SameHashEntry, BlueprintLocalFileInfo? SameHashInfo, SchematicLibraryEntry? CodeEntry, BlueprintLocalFileInfo? CodeInfo)
        MatchDownloadedFresh(string canonicalCode, string downloadedSha256, IReadOnlyList<SchematicLibraryEntry> entries, string? preferredPath = null) =>
        MatchDownloadedCore(canonicalCode, downloadedSha256, entries, fresh: true, preferredPath: preferredPath);

    private (SchematicLibraryEntry? SameHashEntry, BlueprintLocalFileInfo? SameHashInfo, SchematicLibraryEntry? CodeEntry, BlueprintLocalFileInfo? CodeInfo)
        MatchDownloadedCore(string canonicalCode, string downloadedSha256, IReadOnlyList<SchematicLibraryEntry> entries, bool fresh, string? preferredPath)
    {
        var inspected = new List<(SchematicLibraryEntry Entry, BlueprintLocalFileInfo Info)>(entries.Count);
        foreach (var entry in entries)
        {
            if ((fresh ? InspectFresh(entry.Path) : Inspect(entry)) is { } info) inspected.Add((entry, info));
        }

        var sameHash = inspected.FirstOrDefault(x =>
            string.Equals(x.Info.FileSha256, downloadedSha256, StringComparison.OrdinalIgnoreCase) &&
            MatchesCode(x.Entry, x.Info, canonicalCode));
        if (sameHash.Entry is null)
            sameHash = inspected.FirstOrDefault(x => string.Equals(x.Info.FileSha256, downloadedSha256, StringComparison.OrdinalIgnoreCase));

        (SchematicLibraryEntry? Entry, BlueprintLocalFileInfo? Info) byCode = default;
        if (!string.IsNullOrEmpty(preferredPath))
        {
            string wantFull = Path.GetFullPath(preferredPath);
            byCode = inspected.FirstOrDefault(x => string.Equals(Path.GetFullPath(x.Entry.Path), wantFull, StringComparison.Ordinal));
        }
        if (byCode.Entry is null)
            byCode = FindBestCodeMatch(canonicalCode, inspected);
        return (sameHash.Entry, sameHash.Info, byCode.Entry, byCode.Info);
    }

    /// <summary>Finds a local copy for offline reopening by Crucible code (recorded provenance first, then filename).</summary>
    public (SchematicLibraryEntry? Entry, BlueprintLocalFileInfo? Info) FindLocalByCode(string canonicalCode, IReadOnlyList<SchematicLibraryEntry> entries)
    {
        var inspected = new List<(SchematicLibraryEntry Entry, BlueprintLocalFileInfo Info)>(entries.Count);
        foreach (var entry in entries)
        {
            if (Inspect(entry) is { } info) inspected.Add((entry, info));
        }
        var best = FindBestCodeMatch(canonicalCode, inspected);
        if (best.Entry is not null) return best;
        // Synthetic or not-yet-hashed fallback by filename only
        var fallback = entries.FirstOrDefault(e => string.Equals(Path.GetFileNameWithoutExtension(e.Path), canonicalCode, StringComparison.OrdinalIgnoreCase));
        return (fallback, null);
    }

    private static bool MatchesCode(SchematicLibraryEntry entry, BlueprintLocalFileInfo info, string canonicalCode) =>
        string.Equals(info.Provenance?.Code, canonicalCode, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Path.GetFileNameWithoutExtension(entry.Path), canonicalCode, StringComparison.OrdinalIgnoreCase);

    private static (SchematicLibraryEntry? Entry, BlueprintLocalFileInfo? Info) FindBestCodeMatch(
        string canonicalCode, List<(SchematicLibraryEntry Entry, BlueprintLocalFileInfo Info)> inspected)
    {
        // Prefer an unedited provenance-tracked Crucible copy so updates leave any locally edited fork untouched.
        var cleanTracked = inspected.FirstOrDefault(x =>
            string.Equals(x.Info.Provenance?.Code, canonicalCode, StringComparison.OrdinalIgnoreCase) &&
            x.Info.Provenance?.SourceSha256 is { Length: 64 } &&
            !x.Info.IsLocallyEdited);
        if (cleanTracked.Entry is not null) return cleanTracked;
        var byProvenance = inspected.FirstOrDefault(x =>
            string.Equals(x.Info.Provenance?.Code, canonicalCode, StringComparison.OrdinalIgnoreCase));
        if (byProvenance.Entry is not null) return byProvenance;
        var byFile = inspected.FirstOrDefault(x =>
            string.Equals(Path.GetFileNameWithoutExtension(x.Entry.Path), canonicalCode, StringComparison.OrdinalIgnoreCase));
        return byFile;
    }
}
