using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Core.Schematics;
using KilnShaper.Operations;
using KilnShaper.Panel;
using KilnShaper.Protocol;

namespace KilnShaper.Share;

public interface IShareDesktop
{
    Task OpenUrlAsync(string url);
    void Copy(string text);
}
internal sealed class ShareDesktop : IShareDesktop
{
    public async Task OpenUrlAsync(string url) => _ = await Kiln.Client.OpenUrl(url);
    public void Copy(string text) => _ = Kiln.Client.CopyToClipboard(text);
}

/// <summary>Render-thread actions only schedule work. IO/HTTP runs on workers; Tick is the only caller of the session.
/// Snapshots cross back into rendering, and no PanelTabContainer or UiDraw is retained.</summary>
public sealed partial class SharePanelActions : ISchematicPanelActions, IDisposable
{
    private readonly object gate = new();
    private readonly IShaperSession session;
    private readonly ShareGalleryClient gallery;
    private readonly string personalDirectory, exportDirectory;
    private readonly IShareDesktop desktop;
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? working, browseCts;
    private readonly ConcurrentQueue<Action> tickQueue = new();
    private readonly ConcurrentQueue<object> answers = new();
    private readonly Dictionary<uint, TaskCompletionSource<ShaperArgs>> pending = [];
    private readonly Dictionary<string, (byte[] Bytes, UiImage? Image)> images = [];
    private Dictionary<string, byte[]> pictures = [];
    private ShareGalleryPage page = new([], null, []);
    private string status = ShaperLocale.Get("share.panel.start");
    private bool disposed, wasConnected;
    private int browseGeneration;
    private Task completion = Task.CompletedTask, browseTask = Task.CompletedTask;
    public Task Completion { get { lock (gate) return completion; } }
    /// <summary>The most recent Crucible browse/thumbnail task (superseded automatically by newer searches).</summary>
    public Task BrowseCompletion { get { lock (gate) return browseTask; } }
    public bool Available => !Volatile.Read(ref disposed);
    /// <summary>The gallery client, for the panel's Blueprints view (one HttpClient for the whole mod).</summary>
    internal ShareGalleryClient GalleryClient => gallery;
    /// <summary>Cached local file SHA-256, terrain and provenance index for this PC's personal library.</summary>
    internal BlueprintLocalIndex LocalIndex { get; } = new();
    internal string PersonalDirectory => personalDirectory;
    public ShareGalleryPage CurrentPage { get { lock (gate) return page; } }
    public IReadOnlyDictionary<string, byte[]> CurrentPictures { get { lock (gate) return new Dictionary<string, byte[]>(pictures, StringComparer.Ordinal); } }
    private int loadsDone;
    /// <summary>How many loads finished with the blueprint in the player's clipboard on the server (the panel's Place it
    /// arms Paste when this moves past the count it saw when it asked).</summary>
    internal int LoadsDone => Volatile.Read(ref loadsDone);
    public string Status { get { lock (gate) return status; } }
    private bool Busy { get { lock (gate) return !completion.IsCompleted; } }
    public SharePanelActions(IShaperSession session, ShareGalleryClient gallery, string personalDirectory, string exportDirectory, IShareDesktop desktop)
    {
        this.session = session; this.gallery = gallery; this.personalDirectory = Path.GetFullPath(personalDirectory);
        this.exportDirectory = Path.GetFullPath(exportDirectory); this.desktop = desktop; wasConnected = session.Connected;
        session.Result += Result; session.Refusal += Refusal;
    }
    /// <summary>The server's read limit turned a request away: asking again in a moment helps.</summary>
    private const string TooManyRequests = "rate-limited";
    private void Result(ShaperResult result) => answers.Enqueue(result);
    private void Refusal(ShaperRefusal refusal) => answers.Enqueue(refusal);
    private void Say(string text) { lock (gate) if (!disposed) (status, said) = (text, true); }
    private bool said;
    /// <summary>Nothing was asked of it yet: its status is only how to begin.</summary>
    internal bool Untouched { get { lock (gate) return !said; } }
    /// <summary>An exception's words for this player: a blueprint file's text in the game's language, else its message.</summary>
    internal static string Words(Exception e) => Core.Texts.TextErrors.TextOf(e) is { } text ? ShaperLocale.Resolve(text) : e.Message;
    private void Run(Func<CancellationToken, Task> action, string? canceled = null)
    {
        lock (gate)
        {
            if (disposed) return;
            if (!completion.IsCompleted) { (status, said) = (ShaperLocale.Get("share.panel.wait"), true); return; }
            working?.Dispose(); working = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); var token = working.Token;
            completion = Task.Run(async () =>
            {
                try { await action(token).ConfigureAwait(false); }
                catch (OperationCanceledException) { Say(canceled ?? ShaperLocale.Get("share.panel.canceled")); }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ShareGalleryException or HttpRequestException or JsonException or ArgumentException or InvalidOperationException or KeyNotFoundException or FormatException)
                {
                    Say(e is InvalidDataException or ShareGalleryException ? Words(e) : ShaperLocale.Get("share.panel.failed"));
                }
            }, CancellationToken.None);
        }
    }
    public void Tick()
    {
        if (disposed) return;
        if (wasConnected && !session.Connected)
        {
            working?.Cancel(); foreach (var request in pending.Values) request.TrySetCanceled(); pending.Clear();
            while (tickQueue.TryDequeue(out _)) { }
        }
        wasConnected = session.Connected;
        while (tickQueue.TryDequeue(out var action)) action();
        while (answers.TryDequeue(out var answer))
        {
            if (answer is ShaperResult r && pending.Remove(r.Id, out var request))
            {
                if (r.Ok) request.TrySetResult(r.Data); else request.TrySetException(new ShareGalleryException(r.Text));
            }
            else if (answer is ShaperRefusal f && pending.Remove(f.Id, out var refused)) refused.TrySetException(new ShareGalleryException(f.Text, error: f.Code == RefusalCode.RateLimited ? TooManyRequests : null));
        }
        EnsureToolsScreen();
    }
    private async Task<ShaperArgs> SendAsync(string op, ShaperArgs args, CancellationToken cancel, SelectionWire? selection = null)
    {
        var source = new TaskCompletionSource<ShaperArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        uint id = 0;
        tickQueue.Enqueue(() =>
        {
            if (cancel.IsCancellationRequested || !session.Connected || disposed) { source.TrySetCanceled(); return; }
            id = session.Send(op, args, selection: selection);
            if (id == 0) source.TrySetException(new ShareGalleryException(ShaperLocale.Get("share.panel.server_not_ready")));
            else pending.Add(id, source);
        });
        try { return await source.Task.WaitAsync(TimeSpan.FromSeconds(30), cancel).ConfigureAwait(false); }
        catch (TimeoutException) { throw new ShareGalleryException(ShaperLocale.Get("share.panel.server_slow")); }
        finally { tickQueue.Enqueue(() => { if (id != 0) pending.Remove(id); }); }
    }
    public void Load(SchematicLibraryEntry entry)
    {
        if (!session.Grant.CanUse || (session.Grant.Tabs & ShaperTabs.Clipboard) == 0) { Say(ShaperLocale.Get("panel.blueprints.why.no_place")); return; }
        if (!session.Grant.Import) { Say(ShaperLocale.Get("panel.blueprints.why.no_import")); return; }
        long max = session.Grant.MaxCells;
        Run(async cancel =>
        {
            Say(ShaperLocale.Get("share.panel.checking")); byte[] bytes = ReadPersonal(entry); ShareFiles.Validate(bytes, max);
            string name = MemorySchematicInbox.PersonalPrefix + Convert.ToHexString(SHA256.HashData(bytes))[..16].ToLowerInvariant();
            await UploadAsync(name, bytes, cancel).ConfigureAwait(false);
            await SendAsync("schem", new ShaperArgs().Set("action", "load").Set("name", name).Set("#0", "load").Set("#1", name), cancel).ConfigureAwait(false);
            Interlocked.Increment(ref loadsDone);
            Say(ShaperLocale.Get("share.panel.ready"));
        });
    }
    private byte[] ReadPersonal(SchematicLibraryEntry entry)
    {
        string path = Path.GetFullPath(entry.Path);
        if (!string.Equals(Path.GetDirectoryName(path), personalDirectory, StringComparison.Ordinal) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException(ShaperLocale.Get("share.panel.not_personal"));
        return ShareFiles.Read(path);
    }
    private async Task UploadAsync(string name, byte[] bytes, CancellationToken cancel)
    {
        string token = Guid.NewGuid().ToString("N"); var prefix = ShareFiles.Prefix(bytes); bool began = false;
        try
        {
            await SendAsync("share.transfer", new ShaperArgs().Set("action", "begin").Set("token", token).Set("length", bytes.Length).Set("header", prefix.Length).Set("sha256", Convert.ToHexString(SHA256.HashData(bytes))), cancel).ConfigureAwait(false);
            began = true;
            foreach (var (kind, data) in new[] { ("header", prefix), ("file", bytes) })
                foreach (var part in ShareTransferPages.Split(data))
                {
                    Say(ShaperLocale.Get("share.panel.sending", part.Offset, data.Length));
                    await SendAsync("share.transfer", ShareTransferPages.Encode(part).Set("action", kind).Set("token", token), cancel).ConfigureAwait(false);
                }
            await SendAsync("share.transfer", new ShaperArgs().Set("action", "finish").Set("name", name).Set("token", token), cancel).ConfigureAwait(false);
            began = false;
        }
        finally
        {
            if (began) tickQueue.Enqueue(() => { if (session.Connected && !disposed) session.Send("share.transfer", new ShaperArgs().Set("action", "drop").Set("token", token)); });
        }
    }
    public void ImportCode(string canonicalCode)
    {
        string code;
        try { code = ShareGalleryClient.Code(canonicalCode); } catch (InvalidDataException e) { Say(Words(e)); return; }
        Run(async cancel =>
        {
            Say(ShaperLocale.Get("share.panel.fetching")); byte[] bytes = await gallery.FetchAsync(code, cancel).ConfigureAwait(false);
            string path = Path.Combine(personalDirectory, code + ".kschem"), sha = BlueprintProvenance.Sha256Hex(bytes);
            bool replaced = File.Exists(path);
            // Only a copy that is still as it was downloaded is replaced: the player's own changes stay, next to a new copy.
            if (replaced && BlueprintProvenance.TryHashFile(path) is var onDisk && onDisk != sha &&
                (onDisk is null || BlueprintProvenance.TryRead(path)?.SourceSha256 != onDisk))
            {
                if (BlueprintProvenance.TryHashFile(Path.Combine(personalDirectory, BlueprintProvenance.SeparateStem(code, sha) + ".kschem")) == sha)
                { Say(ShaperLocale.Get("share.panel.already_saved", code)); return; }
                var (copyPath, stem) = SaveSeparateCopy(code, sha, bytes, cancel);
                WriteCrucibleProvenance(copyPath, code, sha, null, bytes);
                LocalIndex.Invalidate(copyPath);
                Say(ShaperLocale.Get("share.panel.code_saved_new", code, stem));
                return;
            }
            string savedPath = SharePersonalFiles.Save(personalDirectory, code, bytes, cancel);
            WriteCrucibleProvenance(savedPath, code, sha, null, bytes);
            LocalIndex.Invalidate(savedPath);
            Say(replaced ? ShaperLocale.Get("share.panel.code_saved_replaced", code) : ShaperLocale.Get("share.panel.code_saved", code));
        });
    }

    /// <summary>Downloads or checks a Crucible blueprint against this PC's library without duplicating an existing copy of
    /// the same version and without silently overwriting changed versions, local edits or unrelated player files.</summary>
    public async Task<BlueprintImportResult> ImportFromCrucibleAsync(
        ShareGalleryEntry? entry,
        string codeOrText,
        IReadOnlyList<SchematicLibraryEntry> localEntries,
        BlueprintImportConflictMode conflictMode,
        byte[]? prefetchedBytes = null,
        CancellationToken cancel = default,
        string? expectedReplacePath = null,
        string? expectedReplaceSha256 = null)
    {
        if (Volatile.Read(ref disposed))
            return new(BlueprintImportOutcomeKind.Failed, "", null, null, BlueprintLocalMatchKind.None, ShaperLocale.Get("share.panel.canceled"));
        if (!ShareGalleryClient.TryCode(entry?.Code ?? codeOrText, out var canonical))
            return new(BlueprintImportOutcomeKind.Failed, "", null, null, BlueprintLocalMatchKind.None, ShaperLocale.Get("share.crucible.not_a_code"));
        if (entry is not null && ShareGalleryClient.IsUnavailableState(entry.State))
        {
            string reason = ShareGalleryClient.StateText(entry.State) ?? ShaperLocale.Get("panel.blueprints.why.unavailable_crucible");
            Say(reason);
            return new(BlueprintImportOutcomeKind.Unavailable, canonical, null, null, BlueprintLocalMatchKind.None, reason);
        }

        if (entry is not null)
        {
            var preEntries = RescanPersonalEntries(localEntries);
            if (preEntries.Count > 0)
            {
                var preMatch = LocalIndex.MatchFresh(entry, preEntries);
                if (preMatch.Kind == BlueprintLocalMatchKind.SameVersion && preMatch.Entry is not null)
                {
                    string sameWords = ShaperLocale.Get("share.panel.already_saved", canonical);
                    Say(sameWords);
                    return new(BlueprintImportOutcomeKind.AlreadySameVersion, canonical, preMatch.Entry.Path, preMatch.FileInfo?.FileSha256,
                        BlueprintLocalMatchKind.SameVersion, sameWords, ExistingEntry: preMatch.Entry)
                    { ExistingPath = preMatch.Entry.Path, ExistingSha256 = preMatch.FileInfo?.FileSha256 };
                }
                if (conflictMode == BlueprintImportConflictMode.KeepLocal && preMatch.Entry is not null)
                {
                    string keptWords = ShaperLocale.Get("panel.blueprints.reused_local_preview", preMatch.Entry.Name);
                    Say(keptWords);
                    return new(BlueprintImportOutcomeKind.KeptLocal, canonical, preMatch.Entry.Path, preMatch.FileInfo?.FileSha256,
                        preMatch.Kind, keptWords, ExistingEntry: preMatch.Entry)
                    { ExistingPath = preMatch.Entry.Path, ExistingSha256 = preMatch.FileInfo?.FileSha256 };
                }
            }
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancel);
        var token = linked.Token;
        byte[] bytes;
        try
        {
            if (prefetchedBytes is not null)
            {
                ShareFiles.ValidateOrdinary(prefetchedBytes, out _);
                bytes = prefetchedBytes;
            }
            else
            {
                Say(ShaperLocale.Get("share.panel.fetching"));
                bytes = await gallery.FetchAsync(canonical, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            string canceledWords = ShaperLocale.Get("share.panel.canceled");
            Say(canceledWords);
            return new(BlueprintImportOutcomeKind.Failed, canonical, null, null, BlueprintLocalMatchKind.None, canceledWords);
        }
        catch (Exception e) when (e is InvalidDataException or ShareGalleryException or HttpRequestException or IOException)
        {
            string failedWords = e is InvalidDataException or ShareGalleryException ? Words(e) : ShaperLocale.Get("share.crucible.unreachable");
            Say(failedWords);
            return new(BlueprintImportOutcomeKind.Failed, canonical, null, null, BlueprintLocalMatchKind.None, failedWords);
        }

        string sha = BlueprintProvenance.Sha256Hex(bytes);
        // Always rescan and hash fresh from disk AFTER FetchAsync so edits or newly created player files while fetching are never clobbered.
        var freshEntries = RescanPersonalEntries(localEntries);
        var (sameHashEntry, sameHashInfo, codeEntry, codeInfo) = LocalIndex.MatchDownloadedFresh(canonical, sha, freshEntries, expectedReplacePath);
        if (sameHashEntry is not null)
        {
            string sameWords = ShaperLocale.Get("share.panel.already_saved", canonical);
            Say(sameWords);
            return new(BlueprintImportOutcomeKind.AlreadySameVersion, canonical, sameHashEntry.Path, sha,
                BlueprintLocalMatchKind.SameVersion, sameWords, ExistingEntry: sameHashEntry)
            { ExistingPath = sameHashEntry.Path, ExistingSha256 = sameHashInfo?.FileSha256 ?? sha };
        }

        string defaultPath = Path.Combine(personalDirectory, canonical + ".kschem");
        string? existingPath = codeEntry?.Path;
        string? existingSha = codeInfo?.FileSha256;
        if (existingPath is null)
        {
            string? unindexedCandidate = !string.IsNullOrEmpty(expectedReplacePath) && File.Exists(expectedReplacePath)
                ? expectedReplacePath
                : File.Exists(defaultPath) ? defaultPath : null;
            if (unindexedCandidate is not null)
            {
                if ((File.GetAttributes(unindexedCandidate) & FileAttributes.ReparsePoint) != 0)
                {
                    string linkErr = ShaperLocale.Get("share.files.saved_link");
                    Say(linkErr);
                    return new(BlueprintImportOutcomeKind.Failed, canonical, null, sha, BlueprintLocalMatchKind.None, linkErr);
                }
                string? diskSha = BlueprintProvenance.TryHashFile(unindexedCandidate);
                if (diskSha is not null && string.Equals(diskSha, sha, StringComparison.OrdinalIgnoreCase))
                {
                    string sameWords = ShaperLocale.Get("share.panel.already_saved", canonical);
                    Say(sameWords);
                    return new(BlueprintImportOutcomeKind.AlreadySameVersion, canonical, unindexedCandidate, sha,
                        BlueprintLocalMatchKind.SameVersion, sameWords)
                    { ExistingPath = unindexedCandidate, ExistingSha256 = diskSha };
                }
                existingPath = Path.GetFullPath(unindexedCandidate);
                existingSha = diskSha;
            }
        }

        if (existingPath is not null)
        {
            var matchKind = codeEntry is null || codeInfo?.IsLocallyEdited == true || codeInfo?.Provenance?.SourceSha256 is not { Length: 64 }
                ? BlueprintLocalMatchKind.LocallyEdited
                : BlueprintLocalMatchKind.RemoteChanged;
            if (conflictMode == BlueprintImportConflictMode.KeepLocal)
            {
                string keptName = codeEntry?.Name ?? Path.GetFileNameWithoutExtension(existingPath);
                string keptWords = ShaperLocale.Get("panel.blueprints.reused_local_preview", keptName);
                Say(keptWords);
                return new(BlueprintImportOutcomeKind.KeptLocal, canonical, existingPath, existingSha, matchKind, keptWords, ExistingEntry: codeEntry)
                { ExistingPath = existingPath, ExistingSha256 = existingSha };
            }
            if (conflictMode == BlueprintImportConflictMode.Ask)
            {
                string conflictWords = ShaperLocale.Get("share.panel.version_conflict", canonical);
                Say(conflictWords);
                return new(BlueprintImportOutcomeKind.ConflictPending, canonical, null, sha, matchKind, conflictWords, PendingBytes: bytes, ExistingEntry: codeEntry)
                { ExistingPath = existingPath, ExistingSha256 = existingSha };
            }
            if (conflictMode == BlueprintImportConflictMode.SaveAsNewCopy)
            {
                try
                {
                    var (savedPath, separateName) = SaveSeparateCopy(canonical, sha, bytes, token);
                    WriteCrucibleProvenance(savedPath, canonical, sha, entry, bytes);
                    LocalIndex.Invalidate(savedPath);
                    string newWords = ShaperLocale.Get("share.panel.code_saved_new", canonical, separateName);
                    Say(newWords);
                    return new(BlueprintImportOutcomeKind.SavedSeparateCopy, canonical, savedPath, sha, matchKind, newWords, ExistingEntry: codeEntry)
                    { ExistingPath = existingPath, ExistingSha256 = existingSha };
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    string err = e is InvalidDataException ? Words(e) : ShaperLocale.Get("share.panel.failed");
                    Say(err);
                    return new(BlueprintImportOutcomeKind.Failed, canonical, null, sha, matchKind, err, ExistingEntry: codeEntry)
                    { ExistingPath = existingPath, ExistingSha256 = existingSha };
                }
            }
            // ReplaceExisting: refuse to overwrite if the local file changed since the conflict prompt was shown.
            if (expectedReplaceSha256 is { Length: 64 } expectedSha &&
                !string.Equals(existingSha, expectedSha, StringComparison.OrdinalIgnoreCase))
            {
                string conflictWords = ShaperLocale.Get("share.panel.version_conflict", canonical);
                Say(conflictWords);
                return new(BlueprintImportOutcomeKind.ConflictPending, canonical, null, sha, BlueprintLocalMatchKind.LocallyEdited,
                    conflictWords, PendingBytes: bytes, ExistingEntry: codeEntry)
                { ExistingPath = existingPath, ExistingSha256 = existingSha };
            }
            try
            {
                // Replace the exact validated file directly inside personalDirectory (never fall back to canonical and clobber another player file).
                string savedPath = SaveToValidatedPersonalPath(existingPath, bytes, overwrite: true, token);
                WriteCrucibleProvenance(savedPath, canonical, sha, entry, bytes);
                LocalIndex.Invalidate(savedPath);
                string updatedWords = ShaperLocale.Get("share.panel.code_saved_replaced", canonical);
                Say(updatedWords);
                return new(BlueprintImportOutcomeKind.UpdatedExisting, canonical, savedPath, sha, matchKind, updatedWords, ExistingEntry: codeEntry)
                { ExistingPath = existingPath, ExistingSha256 = sha };
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                string err = e is InvalidDataException ? Words(e) : ShaperLocale.Get("share.panel.failed");
                Say(err);
                return new(BlueprintImportOutcomeKind.Failed, canonical, null, sha, matchKind, err, ExistingEntry: codeEntry)
                { ExistingPath = existingPath, ExistingSha256 = existingSha };
            }
        }

        try
        {
            string savedPath = SaveToValidatedPersonalPath(defaultPath, bytes, overwrite: false, token);
            WriteCrucibleProvenance(savedPath, canonical, sha, entry, bytes);
            LocalIndex.Invalidate(savedPath);
            string savedWords = ShaperLocale.Get("share.panel.code_saved", canonical);
            Say(savedWords);
            return new(BlueprintImportOutcomeKind.SavedNew, canonical, savedPath, sha, BlueprintLocalMatchKind.None, savedWords);
        }
        catch (IOException) when (File.Exists(defaultPath))
        {
            string? diskSha = BlueprintProvenance.TryHashFile(defaultPath);
            if (diskSha is not null && string.Equals(diskSha, sha, StringComparison.OrdinalIgnoreCase))
            {
                string sameWords = ShaperLocale.Get("share.panel.already_saved", canonical);
                Say(sameWords);
                return new(BlueprintImportOutcomeKind.AlreadySameVersion, canonical, defaultPath, sha,
                    BlueprintLocalMatchKind.SameVersion, sameWords)
                { ExistingPath = defaultPath, ExistingSha256 = diskSha };
            }
            string conflictWords = ShaperLocale.Get("share.panel.version_conflict", canonical);
            Say(conflictWords);
            return new(BlueprintImportOutcomeKind.ConflictPending, canonical, null, sha, BlueprintLocalMatchKind.LocallyEdited,
                conflictWords, PendingBytes: bytes)
            { ExistingPath = defaultPath, ExistingSha256 = diskSha };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            string err = e is InvalidDataException ? Words(e) : ShaperLocale.Get("share.panel.failed");
            Say(err);
            return new(BlueprintImportOutcomeKind.Failed, canonical, null, sha, BlueprintLocalMatchKind.None, err);
        }
    }

    private IReadOnlyList<SchematicLibraryEntry> RescanPersonalEntries(IReadOnlyList<SchematicLibraryEntry> callerEntries)
    {
        var freshLib = new SchematicLibrary(personalDirectory);
        freshLib.Rescan(force: true);
        if (callerEntries.Count == 0) return freshLib.Entries;
        var seen = new HashSet<string>(freshLib.Entries.Select(e => Path.GetFullPath(e.Path)), StringComparer.Ordinal);
        var combined = new List<SchematicLibraryEntry>(freshLib.Entries);
        foreach (var item in callerEntries)
        {
            string full = Path.GetFullPath(item.Path);
            if (!seen.Contains(full) && File.Exists(full) && seen.Add(full))
                combined.Add(item);
        }
        return combined;
    }

    private (string SavedPath, string Stem) SaveSeparateCopy(string canonical, string sha, byte[] bytes, CancellationToken cancel)
    {
        for (int attempt = 0; attempt < 8; attempt++)
        {
            string separateName = BlueprintProvenance.NextSeparateFileName(personalDirectory, canonical, sha);
            string target = Path.Combine(personalDirectory, separateName + ".kschem");
            try
            {
                string savedPath = SaveToValidatedPersonalPath(target, bytes, overwrite: false, cancel);
                return (savedPath, separateName);
            }
            catch (IOException) when (File.Exists(target) && attempt < 7) { }
        }
        string unique = canonical + "_" + Guid.NewGuid().ToString("N")[..8];
        return (SaveToValidatedPersonalPath(Path.Combine(personalDirectory, unique + ".kschem"), bytes, overwrite: false, cancel), unique);
    }

    private string SaveToValidatedPersonalPath(string targetPath, byte[] bytes, bool overwrite, CancellationToken cancel)
    {
        ShareFiles.Validate(bytes);
        cancel.ThrowIfCancellationRequested();
        string full = Path.GetFullPath(targetPath);
        if (!string.Equals(Path.GetDirectoryName(full), personalDirectory, StringComparison.Ordinal) ||
            !string.Equals(Path.GetExtension(full), ".kschem", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(ShaperLocale.Get("share.files.bad_saved_name"));
        Directory.CreateDirectory(personalDirectory);
        if ((File.GetAttributes(personalDirectory) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException(ShaperLocale.Get("share.files.folder_link"));
        if (File.Exists(full) && (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException(ShaperLocale.Get("share.files.saved_link"));
        string temp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            ShareFiles.WriteNew(temp, bytes);
            cancel.ThrowIfCancellationRequested();
            File.Move(temp, full, overwrite);
            return full;
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static void WriteCrucibleProvenance(string savedPath, string canonicalCode, string sha256Hex, ShareGalleryEntry? entry, byte[] bytes)
    {
        try
        {
            string? author = !string.IsNullOrWhiteSpace(entry?.Author) ? entry!.Author : null;
            string? originalName = !string.IsNullOrWhiteSpace(entry?.Name) ? entry!.Name : null;
            if (author is null || originalName is null)
            {
                using var ms = new MemoryStream(bytes, writable: false);
                var header = SchematicHeaders.Read(ms);
                author ??= !string.IsNullOrWhiteSpace(header.Shaper?.Author) ? header.Shaper!.Author
                    : !string.IsNullOrWhiteSpace(header.Author) ? header.Author : null;
                originalName ??= !string.IsNullOrWhiteSpace(header.Name) ? header.Name : null;
            }
            BlueprintProvenance.Write(savedPath, new BlueprintSourceRecord(
                canonicalCode, sha256Hex, author, entry?.AuthorId, originalName,
                BlueprintProvenance.OriginCrucible, entry?.Updated, DateTimeOffset.UtcNow));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException) { }
    }
    public bool TryCommand(string op, ShaperArgs args)
    {
        string action = args.NamedOr("action", 0) ?? "", name = args.NamedOr("name", 1) ?? "";
        if (action == "pull" && op is "share.library" or "schem")
        {
            if (string.IsNullOrWhiteSpace(name)) { Say(ShaperLocale.Get("share.panel.pick_pull")); return true; }
            Pull(name, op == "share.library" || args.GetBool("library")); return true;
        }
        if (op != "schem" || action != "load") return false;
        if (!ShareGalleryClient.TryCode(name, out var canonical)) return false;
        ImportCode(canonical); return true;
    }
    /// <summary>Share on Crucible, step one: the card that says what is shared and who can open it. Nothing leaves the
    /// PC until the player presses Share on Crucible (<see cref="ConfirmShare"/>).</summary>
    public void Share(SchematicLibraryEntry entry)
    {
        if (!session.Grant.Share) { Say(ShaperLocale.Get("share.panel.no_share")); return; }
        lock (gate) { if (disposed) return; shareEntry = entry; uploadPath = entry.Path; thumbnailPath = ""; toolsWanted = true; toolMode = "share"; }
        Say(ShaperLocale.Get("share.panel.press_share", entry.Name));
    }
    /// <summary>Shares the chosen build on Crucible. Its Crucible code works at once for anyone who has it. Without a
    /// sign-in the share is link only and this game keeps its owner key, so <see cref="RemoveShared"/> can take it back.</summary>
    public void ConfirmShare()
    {
        SchematicLibraryEntry? entry; lock (gate) entry = shareEntry;
        if (entry is null) { Say(ShaperLocale.Get("share.panel.pick_share")); return; }
        if (!session.Grant.Share) { Say(ShaperLocale.Get("share.panel.no_share")); return; }
        Run(async cancel =>
        {
            Say(ShaperLocale.Get("share.panel.sharing"));
            byte[] bytes = ReadPersonal(entry);
            var tags = entry.Tags.Where(ShareGalleryClient.AllowedTags.Contains).Distinct().Take(8).ToArray();
            var receipt = await gallery.ShareAsync(bytes, entry.Name, tags, SharePersonalFiles.Thumbnail(bytes), cancel).ConfigureAwait(false);
            lock (gate) { sharedCode = receipt.Code; toolsWanted = true; toolMode = "receipt"; }
            Say(receipt.Code + " · " + receipt.Message + SiteNote(bytes));
        }, ShaperLocale.Get("share.panel.share_stopped"));
    }
    /// <summary>What a share of a blueprint with site settings leaves out, else nothing.</summary>
    private static string SiteNote(byte[] bytes) => SchematicSitePackage.IsPackage(bytes) ? " " + ShaperLocale.Get("share.panel.site_left_out") : "";
    /// <summary>To list the build for everyone: a signed-in player shares its file on Crucible's Blueprints page. This
    /// opens that page and saves a picture next to the file for the form (the page reads the picture saved in the
    /// build when it has one).</summary>
    public void ListOnCrucible()
    {
        SchematicLibraryEntry? entry; lock (gate) entry = shareEntry;
        if (entry is null) { Say(ShaperLocale.Get("share.panel.pick_share")); return; }
        if (!session.Grant.Share) { Say(ShaperLocale.Get("share.panel.no_share")); return; }
        Run(async cancel =>
        {
            byte[] bytes = ReadPersonal(entry);
            string folder = Path.Combine(exportDirectory, "share-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
            string picture = Path.Combine(folder, "preview.png"); File.WriteAllBytes(picture, SharePersonalFiles.Thumbnail(bytes));
            // Crucible's form takes ordinary blueprints: one saved with site settings gets an ordinary copy to pick there.
            string file = entry.Path;
            if (SchematicSitePackage.IsPackage(bytes)) { file = Path.Combine(folder, Path.GetFileName(entry.Path)); File.WriteAllBytes(file, ShareFiles.Ordinary(bytes)); }
            lock (gate) { uploadPath = file; thumbnailPath = picture; }
            Say(ShaperLocale.Get("share.panel.list_how", file, picture) + SiteNote(bytes));
            await desktop.OpenUrlAsync(ShareGalleryClient.SharePage).WaitAsync(cancel).ConfigureAwait(false);
        });
    }
    /// <summary>Takes the last share back off Crucible (its code stops working).</summary>
    public void RemoveShared()
    {
        string code; lock (gate) code = sharedCode;
        if (code.Length == 0) { Say(ShaperLocale.Get("share.panel.nothing_to_remove")); return; }
        RemoveCode(code);
    }
    /// <summary>Takes a share back off Crucible: one in <see cref="SavedShares"/>, or the signed-in account's. One that
    /// is already gone is dropped from the list too.</summary>
    public void RemoveCode(string code)
    {
        Run(async cancel =>
        {
            Say(ShaperLocale.Get("share.panel.removing"));
            bool removed = await gallery.RemoveAsync(code, cancel).ConfigureAwait(false);
            lock (gate) { if (sharedCode == code) { sharedCode = ""; if (toolMode == "receipt") toolMode = ""; } }
            Say(removed ? ShaperLocale.Get("share.panel.removed", code) : ShaperLocale.Get("share.panel.already_gone", code));
        }, ShaperLocale.Get("share.panel.remove_stopped"));
    }
    /// <summary>This game's signed-out shares, newest first, each removable with <see cref="RemoveCode"/>.</summary>
    public IReadOnlyList<ShareOwnerKey> SavedShares => gallery.SavedShares;
    /// <summary>The Crucible code of the last share, until it is removed.</summary>
    public string? SharedCode { get { lock (gate) return sharedCode.Length == 0 ? null : sharedCode; } }
    /// <summary>The picture saved for Crucible's share form (empty until <see cref="ListOnCrucible"/>).</summary>
    public string PicturePath { get { lock (gate) return thumbnailPath; } }
    public void Export(SchematicLibraryEntry entry)
    {
        lock (gate) { if (disposed) return; exportEntry = entry; toolsWanted = true; toolMode = "export"; }
    }
    public void Browse(string search, string? tag = null, int offset = 0, bool own = false)
    {
        int generation;
        CancellationTokenSource? previous;
        CancellationTokenSource cts;
        CancellationToken token;
        lock (gate)
        {
            if (disposed) return;
            generation = ++browseGeneration;
            previous = browseCts;
            cts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            browseCts = cts;
            token = cts.Token;
            browseTask = Task.Run(async () =>
            {
                try
                {
                    SayIfCurrent(generation, own ? ShaperLocale.Get("share.panel.finding_own") : ShaperLocale.Get("panel.blueprints.looking"));
                    bool account = !own || await gallery.CanShareAsync(token).ConfigureAwait(false);
                    var found = !account ? new ShareGalleryPage([], null, []) : own ? await gallery.OwnAsync(token).ConfigureAwait(false)
                        : await gallery.BrowseAsync(search, tag, offset, token).ConfigureAwait(false);
                    lock (gate)
                    {
                        if (disposed || generation != browseGeneration) return;
                        page = found;
                        pictures = [];
                        if (!own) galleryOffset = found.Offset;
                    }
                    SayIfCurrent(generation, !account ? (gallery.SavedShares.Count == 0 ? ShaperLocale.Get("share.panel.none_from_game") : ShaperLocale.Get("share.panel.from_game"))
                        : found.Items.Count == 0 ? (own ? ShaperLocale.Get("share.panel.none_from_account") : ShaperLocale.Get("share.panel.none_found"))
                        : ShaperLocale.Get("share.panel.pick_found"));
                    using var slots = new SemaphoreSlim(4);
                    // Unavailable shares (hidden, removed, expired) have no public picture or file.
                    await Task.WhenAll(found.Items.Where(entry => !ShareGalleryClient.IsUnavailableState(entry.State)).Select(async entry =>
                    {
                        await slots.WaitAsync(token).ConfigureAwait(false);
                        try
                        {
                            if (token.IsCancellationRequested || Volatile.Read(ref browseGeneration) != generation) return;
                            var picture = await gallery.ThumbnailAsync(entry.Code, token).ConfigureAwait(false);
                            lock (gate)
                                if (!disposed && generation == browseGeneration && ReferenceEquals(page, found))
                                    pictures[entry.Code] = picture;
                        }
                        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or ShareGalleryException or HttpRequestException or InvalidDataException) { }
                        finally { slots.Release(); }
                    })).ConfigureAwait(false);
                }
                catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { }
                catch (Exception e) when (e is IOException or InvalidDataException or ShareGalleryException or HttpRequestException or JsonException)
                {
                    SayIfCurrent(generation, e is InvalidDataException or ShareGalleryException ? Words(e) : ShaperLocale.Get("share.panel.failed"));
                }
                finally
                {
                    lock (gate) { if (ReferenceEquals(browseCts, cts)) browseCts = null; }
                    cts.Dispose();
                }
            }, CancellationToken.None);
        }
        try { previous?.Cancel(); } catch (ObjectDisposedException) { }
    }
    private void SayIfCurrent(int generation, string text)
    {
        lock (gate) if (!disposed && generation == browseGeneration) status = text;
    }
    public void Dispose()
    {
        CancellationTokenSource? cancelBrowse;
        lock (gate)
        {
            if (disposed) return; disposed = true; browseGeneration++; lifetime.Cancel(); working?.Cancel();
            cancelBrowse = browseCts; browseCts = null;
            session.Result -= Result; session.Refusal -= Refusal;
            foreach (var request in pending.Values) request.TrySetCanceled(); pending.Clear();
            while (tickQueue.TryDequeue(out _)) { }
            foreach (var image in images.Values) image.Image?.Dispose(); images.Clear();
            toolsScreen?.Dispose(); toolsScreen = null;
        }
        try { cancelBrowse?.Cancel(); } catch (ObjectDisposedException) { }
    }
}
