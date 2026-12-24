using System.Globalization;
using System.Net;
using Kiln;
using KilnShaper.Core.Schematics;
using KilnShaper.Protocol;
using KilnShaper.Share;

namespace KilnShaper.Panel;

/// <summary>Blueprints (the old Schematics tab): one 900-wide card with All · Mine · This server · Gallery and one search
/// (owner pick 12-04). Mine is this PC's library plus your copies on the server; This server is the server library (M10b,
/// share.library list); Gallery is the online gallery (M9) through the share bridge's one client. Place it loads the
/// blueprint into your clipboard on the server, then arms Paste.</summary>
public sealed partial class ShaperPanel
{
    private const int GalleryPicturesMax = 64;
    // a server library has no size limit of its own: this only ends a list whose server never stops counting
    private const int ServerRowsMax = 9_600;
    // The server answers twelve reads in a row, then one a second (RequestPipeline.ReadBurst), and the tools read too. The
    // lists keep to a part of that, over all their pages and refreshes: eight in a row, then one every two seconds. The player
    // always has four in a row left, and half of what comes back.
    private const int ListReadsAtOnce = 8, ListPageRows = 12;
    private const long ListReadMs = 2_000;
    private const long GallerySearchPauseMs = 400;
    private readonly BlueprintBrowser blueprints = new();
    private readonly BlueprintTexts blueprintTexts = new();
    private readonly BlueprintLocalIndex localBlueprintIndex = new();
    private readonly CancellationTokenSource blueprintLife = new();
    private readonly List<BlueprintServerRow> libraryRows = [], copyRows = [];
    private readonly Dictionary<string, byte[]> galleryPng = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string VersionKey, string PicHash)> galleryPngMeta = new(StringComparer.Ordinal);
    private readonly Queue<string> galleryPngOrder = new();
    private readonly SortedDictionary<int, IReadOnlyList<ShareGalleryEntry>> galleryPages = [];
    private readonly Dictionary<int, int?> galleryPageNext = [];
    private readonly HashSet<int> galleryOffsetsInFlight = [];
    private readonly List<CancellationTokenSource> activeGalleryCts = [], activeLookupCts = [], activeImportCts = [];
    private uint libraryListId, copyListId, blueprintLoadId;
    private long libraryListAt, copyListAt; // when to ask for that list's next page; 0: no page waits
    private long listReadsFullAt; // when the lists' share of the reads is whole again
    private int libraryListOffset, copyListOffset, galleryGeneration, lookupGeneration, importGeneration;
    private int? galleryNextOffset, pendingAdvanceToPage;
    private string blueprintSearch = "", shareCodeText = "", blueprintStatus = "";
    private ShareGalleryEntry? lookupEntry;
    private long gallerySearchAt = -1;
    private bool galleryLoading, lookupLoading, galleryTools;
    private sealed record BlueprintConfirmation(BlueprintAction Action, string Key, SchematicLibraryEntry? File = null, string? Sha256 = null);
    private BlueprintConfirmation? blueprintConfirm;
    private int deletingBlueprints;
    private readonly Dictionary<uint, string?> copyDeletes = []; // asked of the server: the copy's name, or null when it only follows a delete on this PC
    private sealed record BlueprintVersionConflict(
        BlueprintCard Card,
        ShareGalleryEntry? Remote,
        SchematicLibraryEntry? Local,
        string LocalPath,
        string? LocalSha256,
        BlueprintLocalMatchKind Kind,
        bool ForPlace,
        byte[]? PendingBytes,
        string? RemoteSha256);
    private BlueprintVersionConflict? blueprintConflict;
    private enum PlaceStep { None, Importing, Loading }
    private PlaceStep placeStep;
    private string? placeCode, placeName, placeSize, placedName;
    private CellPos? placeMark; // the corner the Place under way goes on ("Put it on the marked corner")
    private int placeLoadsBefore, pendingImportGeneration;
    private Task? placeTask, refreshAfter;
    private Task<(BlueprintImportResult Result, Dictionary<string, BlueprintLocalFileInfo?>? Files)>? pendingImportTask;
    private BlueprintCard? pendingImportCard;
    private ShareGalleryEntry? pendingImportRemote;
    private bool pendingImportForPlace, pendingImportByCode;
    private long blueprintLoadAt;
    private const long BlueprintLoadWaitMs = 30_000; // as the share bridge waits for its answers
    // this PC's library: read, hashed and unpacked by a worker, never by the tick or a frame
    private Dictionary<string, BlueprintLocalFileInfo?>? libraryFiles;
    private bool libraryReading, libraryReadAgain, libraryForceRead;

    /// <summary>Runs the library's file work off the game's threads (tests hold it back).</summary>
    internal Func<Action, Task> LibraryWork { get; init; } = work => Task.Run(work);
    /// <summary>This PC's blueprints are being read: an empty list is not the answer yet.</summary>
    internal bool LibraryReading { get { lock (gate) return libraryReading; } }

    public BlueprintBrowser Blueprints => blueprints;
    internal ISchematicPanelActions? BlueprintActionsOverride { get; set; }
    private ISchematicPanelActions? ActiveSchematicActions => BlueprintActionsOverride ?? ShaperSchematicActions.Current;
    public bool GalleryLoading => galleryLoading || lookupLoading;
    public bool HasPendingBlueprintConflict => blueprintConflict is not null;
    public string BlueprintStatus => blueprintStatus;
    public byte[]? GalleryPictureBytes(string code) => galleryPng.TryGetValue(code, out var png) ? png : null;

    internal void RefreshBlueprints()
    {
        if (started && Environment.CurrentManagedThreadId != clientThread) { incoming.Enqueue(RefreshBlueprints); return; }
        blueprintConfirm = null;
        RefreshOwnBlueprints();
        RefreshGallery();
    }

    /// <summary>This PC's blueprints and the server's lists, without asking Crucible (all the side panel shows).</summary>
    private void RefreshOwnBlueprints()
    {
        ReadLibrary();
        RefreshServerBlueprints();
    }

    /// <summary>Reads this PC's blueprint folder again and shows what is in it. A new or changed file is hashed and unpacked
    /// whole (50 ms for 66 files on a fast PC), so a worker does that and the tick only takes the result. One read at a time,
    /// and one more after it when something asked meanwhile.</summary>
    private void ReadLibrary(bool force = false)
    {
        if (library is not { } lib) { RefreshLocal(); return; }
        if (libraryReading) { libraryReadAgain = true; libraryForceRead |= force; return; }
        libraryReading = true;
        var stop = blueprintLife.Token;
        _ = LibraryWork(() =>
        {
            Dictionary<string, BlueprintLocalFileInfo?>? files = null;
            try { files = ReadLibraryFiles(lib, localBlueprintIndex, stop, force); }
            catch (Exception e) when (e is OperationCanceledException or IOException or UnauthorizedAccessException) { }
            finally
            {
                incoming.Enqueue(() =>
                {
                    libraryReading = false;
                    bool again = libraryReadAgain, forceAgain = libraryForceRead;
                    libraryReadAgain = libraryForceRead = false;
                    // the folder changed since this read began: what it found only counts while there is nothing else to show
                    if (!again || libraryFiles is null) { if (files is not null) libraryFiles = files; RefreshLocal(); }
                    if (again) ReadLibrary(forceAgain);
                });
            }
        });
    }

    /// <summary>The folder's files with their hash, terrain and origin. A worker's job: it reads the disk.</summary>
    private static Dictionary<string, BlueprintLocalFileInfo?> ReadLibraryFiles(SchematicLibrary lib, BlueprintLocalIndex index, CancellationToken stop, bool force = false)
    {
        lib.Rescan(force);
        var files = new Dictionary<string, BlueprintLocalFileInfo?>(StringComparer.Ordinal);
        foreach (var entry in lib.Entries)
        {
            stop.ThrowIfCancellationRequested();
            files[entry.Path] = index.Inspect(entry);
        }
        return files;
    }

    private void RefreshLocal()
    {
        blueprints.SetLocal(library?.Search(maxCells: session.Grant.MaxCells) ?? [], localBlueprintIndex, libraryFiles);
        blueprintNames++;
        sideBlueprintsAt = SideNever;
        if (blueprintConfirm is { Action: BlueprintAction.Delete, File: { } confirmed } ask)
        {
            var now = blueprints.Mine.FirstOrDefault(c => c.Key == ask.Key);
            if (now?.Local is not { } cur || cur.FileLength != confirmed.FileLength || cur.ModifiedUtc != confirmed.ModifiedUtc ||
                ask.Sha256 is { Length: 64 } sha && !string.Equals(now.Sha256, sha, StringComparison.OrdinalIgnoreCase))
                blueprintConfirm = null;
        }
    }

    private void RefreshServerBlueprints()
    {
        if (!session.Connected) return;
        ResetBlueprintPictures();
        libraryRows.Clear(); copyRows.Clear(); libraryListOffset = copyListOffset = 0;
        libraryListId = copyListId = 0; // an answer still on its way is a page of the list before this one
        AskServerList(false); AskServerList(true);
    }

    /// <summary>Asks for the next page of the server library or of this player's copies, as soon as the lists' share of the
    /// reads allows it.</summary>
    private void AskServerList(bool serverLibrary)
    {
        long now = Clock(), full = Math.Max(listReadsFullAt, now), due = full - (ListReadsAtOnce - 1) * ListReadMs;
        if (due > now) { if (serverLibrary) libraryListAt = due; else copyListAt = due; return; }
        listReadsFullAt = full + ListReadMs;
        if (serverLibrary)
        {
            libraryListAt = 0;
            libraryListId = session.Send("share.library", new ShaperArgs().Set("action", "list").Set("offset", libraryListOffset));
        }
        else
        {
            copyListAt = 0;
            copyListId = session.Send("share.transfer", new ShaperArgs().Set("action", "pull").Set("phase", "list").Set("offset", copyListOffset));
        }
    }

    /// <summary>The pages that waited for the server's read limit.</summary>
    private void TickServerLists()
    {
        if (copyListAt != 0 && Clock() >= copyListAt) AskServerList(false);
        if (libraryListAt != 0 && Clock() >= libraryListAt) AskServerList(true);
    }

    private static void CancelActive(List<CancellationTokenSource> list)
    {
        if (list.Count == 0) return;
        var copy = list.ToArray();
        list.Clear();
        foreach (var cts in copy)
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    private void CancelPendingGalleryAndLookup()
    {
        CancelActive(activeGalleryCts);
        CancelActive(activeLookupCts);
        Interlocked.Increment(ref galleryGeneration);
        Interlocked.Increment(ref lookupGeneration);
    }

    private static string GalleryEntryVersionKey(ShareGalleryEntry entry) =>
        entry.Sha256 ?? entry.Updated?.ToString("O", CultureInfo.InvariantCulture) ?? "";

    /// <summary>Starts a fresh Crucible search (offset 0, with active tag/builder filter) off the client thread;
    /// the newest search generation wins across both metadata pages and thumbnails.</summary>
    private void RefreshGallery()
    {
        gallerySearchAt = -1;
        galleryPages.Clear();
        galleryPageNext.Clear();
        galleryOffsetsInFlight.Clear();
        galleryNextOffset = null;
        pendingAdvanceToPage = null;
        CancelActive(activeGalleryCts);
        CancelActive(activeLookupCts);
        Interlocked.Increment(ref lookupGeneration);
        lookupLoading = false;
        lookupEntry = null;
        blueprints.SetLookup(null);

        int generation = Interlocked.Increment(ref galleryGeneration);
        if ((ActiveSchematicActions as SharePanelActions)?.GalleryClient is null)
        {
            galleryLoading = false;
            blueprints.SetGallery([], false, localBlueprintIndex);
            if (ShareGalleryClient.TryCode(blueprints.Search, out var offlineCode))
                TrySelectLocalByCode(offlineCode, offlineNotice: true);
            return;
        }

        blueprints.SetGallery([], false, localBlueprintIndex);
        string query = blueprints.EffectiveGalleryQuery;
        string? tag = blueprints.TagFilter;

        // Typing a valid Crucible code directly into search also runs a direct code lookup (works for unlisted codes).
        if (blueprints.BuilderFilter is null && tag is null && ShareGalleryClient.TryCode(blueprints.Search, out var searchCode))
            LookupBlueprintCode(searchCode);

        FetchGalleryPage(0, generation, query, tag);
    }

    /// <summary>Fetches one 24-item Crucible page at <paramref name="offset"/> for <paramref name="generation"/>.</summary>
    private void FetchGalleryPage(int offset, int generation, string query, string? tag)
    {
        if (offset < 0 || offset % ShareGalleryClient.PageSize != 0 || offset / ShareGalleryClient.PageSize >= ShareGalleryClient.LastPage) return;
        if ((ActiveSchematicActions as SharePanelActions)?.GalleryClient is not { } client) return;
        if (!galleryOffsetsInFlight.Add(offset)) return;

        var requestCts = CancellationTokenSource.CreateLinkedTokenSource(blueprintLife.Token);
        activeGalleryCts.Add(requestCts);
        var cancel = requestCts.Token;
        var haveVersions = galleryPngMeta.ToDictionary(kv => kv.Key, kv => kv.Value.VersionKey, StringComparer.Ordinal);
        galleryLoading = true;
        _ = Task.Run(async () =>
        {
            try
            {
                ShareGalleryPage page;
                try { page = await client.BrowseAsync(query, tag, offset, cancel).ConfigureAwait(false); }
                catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or HttpRequestException or ShareGalleryException or InvalidDataException or IOException or System.Text.Json.JsonException)
                {
                    incoming.Enqueue(() =>
                    {
                        if (disposed || generation != Volatile.Read(ref galleryGeneration)) return;
                        galleryOffsetsInFlight.Remove(offset);
                        galleryLoading = galleryOffsetsInFlight.Count > 0;
                        pendingAdvanceToPage = null;
                        if (e is not (OperationCanceledException or ObjectDisposedException))
                        {
                            // Preserve an already-resolved local offline fallback or successful direct lookup status.
                            if (blueprints.Selected?.Source == BlueprintSource.ThisPc && blueprintStatus.Length > 0) return;
                            if (lookupEntry is not null && blueprintStatus.Length == 0) return;
                            blueprintStatus = e is ShareGalleryException or InvalidDataException
                                ? SharePanelActions.Words(e)
                                : ShaperLocale.Get("panel.blueprints.crucible_unreachable");
                        }
                    });
                    return;
                }

                var items = page.Items.Take(ShareGalleryClient.PageSize).ToArray();
                incoming.Enqueue(() =>
                {
                    if (disposed || generation != Volatile.Read(ref galleryGeneration)) return;
                    int itemsBefore = blueprints.Items.Count;
                    galleryOffsetsInFlight.Remove(offset);
                    galleryPages[offset] = items;
                    galleryPageNext[offset] = page.NextOffset;
                    foreach (var entry in items)
                        if (ShareGalleryClient.IsUnavailableState(entry.State))
                            RemoveGalleryPicture(entry.Code);
                    RebuildGalleryFromPages();
                    bool itemsAdded = blueprints.Items.Count > itemsBefore;
                    if (pendingAdvanceToPage is { } target)
                    {
                        pendingAdvanceToPage = null;
                        if (blueprints.PageCount > target) { blueprints.Page = target; blueprintStatus = ""; }
                        else if (itemsAdded) blueprintStatus = "";
                        else if (galleryNextOffset is null) blueprintStatus = ShaperLocale.Get("panel.blueprints.end_of_crucible");
                        else blueprintStatus = "";
                    }
                    else if (blueprintStatus == ShaperLocale.Get("panel.blueprints.loading_more"))
                    {
                        blueprintStatus = "";
                    }
                    galleryLoading = galleryOffsetsInFlight.Count > 0;
                });

                foreach (var entry in items.Where(e => !ShareGalleryClient.IsUnavailableState(e.State)))
                {
                    string versionKey = GalleryEntryVersionKey(entry);
                    if (haveVersions.TryGetValue(entry.Code, out var cachedVersion) && cachedVersion == versionKey) continue;
                    if (cancel.IsCancellationRequested || Volatile.Read(ref galleryGeneration) != generation) return;
                    try
                    {
                        byte[] png = await client.ThumbnailAsync(entry.Code, cancel).ConfigureAwait(false);
                        if (SafePicture(png))
                        {
                            incoming.Enqueue(() =>
                            {
                                if (disposed || generation != Volatile.Read(ref galleryGeneration)) return;
                                if (blueprints.FindGalleryEntry(entry.Code) is null) return;
                                StoreGalleryPicture(entry.Code, png, versionKey);
                            });
                        }
                    }
                    catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or HttpRequestException or ShareGalleryException or InvalidDataException or IOException) { }
                }
            }
            finally
            {
                lock (gate) activeGalleryCts.Remove(requestCts);
                requestCts.Dispose();
            }
        }, CancellationToken.None);
    }

    private void RebuildGalleryFromPages()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var combined = new List<ShareGalleryEntry>();
        foreach (var (_, list) in galleryPages)
        {
            foreach (var entry in list)
            {
                if (seen.Add(entry.Code)) combined.Add(entry);
            }
        }
        int? frontier = null;
        int cursor = 0;
        while (galleryPages.ContainsKey(cursor))
        {
            frontier = galleryPageNext.TryGetValue(cursor, out var next) ? next : null;
            if (frontier is null) break;
            if (galleryPages.ContainsKey(frontier.Value)) { cursor = frontier.Value; continue; }
            break;
        }
        galleryNextOffset = frontier;
        blueprints.SetGallery(combined, hasMore: galleryNextOffset is not null, localBlueprintIndex);
    }

    private void StoreGalleryPicture(string code, byte[] png, string versionKey)
    {
        if (!galleryPng.ContainsKey(code))
        {
            if (galleryPng.Count >= GalleryPicturesMax)
            {
                var visible = blueprints.PageItems.Select(c => c.Code).OfType<string>().ToHashSet(StringComparer.Ordinal);
                if (blueprints.Selected?.Code is { } selCode) visible.Add(selCode);
                int attempts = galleryPngOrder.Count;
                while (galleryPng.Count >= GalleryPicturesMax && attempts-- > 0 && galleryPngOrder.Count > 0)
                {
                    string oldest = galleryPngOrder.Dequeue();
                    if (visible.Contains(oldest)) galleryPngOrder.Enqueue(oldest);
                    else { galleryPng.Remove(oldest); galleryPngMeta.Remove(oldest); }
                }
                if (galleryPng.Count >= GalleryPicturesMax && galleryPngOrder.Count > 0)
                {
                    string evicted = galleryPngOrder.Dequeue();
                    galleryPng.Remove(evicted);
                    galleryPngMeta.Remove(evicted);
                }
            }
            galleryPngOrder.Enqueue(code);
        }
        galleryPng[code] = png;
        galleryPngMeta[code] = (versionKey, BlueprintProvenance.Sha256Hex(png));
    }

    private void RemoveGalleryPicture(string code)
    {
        if (!galleryPng.Remove(code)) return;
        galleryPngMeta.Remove(code);
        // out of the queue too: kept, the code would stand in it twice after its next picture and push that one out early
        for (int left = galleryPngOrder.Count; left > 0; left--)
            if (galleryPngOrder.Dequeue() is { } kept && kept != code) galleryPngOrder.Enqueue(kept);
    }

    private bool CanLoadMoreGallery() =>
        blueprints.Tab is BlueprintTab.Gallery or BlueprintTab.All &&
        galleryNextOffset is not null &&
        (ActiveSchematicActions as SharePanelActions)?.GalleryClient is not null;

    /// <summary>Moves back one Blueprints page without re-fetching Crucible.</summary>
    public bool PreviousBlueprintPage()
    {
        lock (gate)
        {
            if (blueprints.Page <= 0) return false;
            blueprints.Page--;
            blueprintConfirm = null;
            blueprintConflict = null;
            return true;
        }
    }

    /// <summary>Moves forward one Blueprints page; at the end of loaded Crucible pages, loads the next 24 results.</summary>
    public bool NextBlueprintPage()
    {
        lock (gate)
        {
            if (blueprints.Page < blueprints.PageCount - 1)
            {
                blueprints.Page++;
                blueprintConfirm = null;
                blueprintConflict = null;
                return true;
            }
            if (!CanLoadMoreGallery()) return false;
            pendingAdvanceToPage = blueprints.Page + 1;
            return LoadMoreGallery();
        }
    }

    /// <summary>Requests the next 24-item Crucible page for the active search generation.</summary>
    public bool LoadMoreGallery()
    {
        lock (gate)
        {
            if (!CanLoadMoreGallery()) return false;
            int nextOffset = galleryNextOffset!.Value;
            if (galleryOffsetsInFlight.Contains(nextOffset)) return false;
            blueprintStatus = ShaperLocale.Get("panel.blueprints.loading_more");
            FetchGalleryPage(nextOffset, Volatile.Read(ref galleryGeneration), blueprints.EffectiveGalleryQuery, blueprints.TagFilter);
            return true;
        }
    }

    /// <summary>Queues a debounced search change (as the panel search box does), immediately cancelling any stale
    /// in-flight Crucible pages, lookups and thumbnails so they cannot land during the debounce pause.</summary>
    internal bool QueueBlueprintSearch(string text)
    {
        lock (gate)
        {
            blueprintSearch = text ?? "";
            if (!blueprints.SetSearch(blueprintSearch)) return false;
            CancelPendingGalleryAndLookup();
            galleryPages.Clear();
            galleryPageNext.Clear();
            galleryOffsetsInFlight.Clear();
            galleryNextOffset = pendingAdvanceToPage = null;
            lookupEntry = null;
            blueprints.SetLookup(null);
            blueprints.SetGallery([], false, localBlueprintIndex);
            galleryLoading = lookupLoading = false;
            gallerySearchAt = Clock();
            blueprintConfirm = null;
            blueprintConflict = null;
            return true;
        }
    }

    /// <summary>Updates the Blueprints search text and triggers an immediate Crucible refresh.</summary>
    public void SetBlueprintSearch(string text)
    {
        lock (gate)
        {
            blueprintSearch = text ?? "";
            if (blueprints.SetSearch(blueprintSearch))
            {
                blueprintConfirm = null;
                blueprintConflict = null;
                RefreshGallery();
            }
        }
    }

    /// <summary>Applies or clears a Crucible tag filter and refreshes results.</summary>
    public bool FilterBlueprintsByTag(string? tag)
    {
        lock (gate)
        {
            if (!blueprints.SetTagFilter(tag)) return false;
            blueprintConfirm = null;
            blueprintConflict = null;
            RefreshGallery();
            return true;
        }
    }

    /// <summary>Navigates to blueprints by the selected card's public builder. Returns false when attribution is anonymous or missing.</summary>
    public bool FilterBlueprintsByBuilder(BlueprintCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return card.HasPublicAttribution && FilterBlueprintsByBuilder(card.Author, card.AuthorId);
    }

    /// <summary>Filters Blueprints by a public builder name (and optional Crucible author id) and refreshes results.</summary>
    public bool FilterBlueprintsByBuilder(string? builder, string? builderId = null)
    {
        lock (gate)
        {
            if (!blueprints.SetBuilderFilter(builder, builderId)) return false;
            blueprintConfirm = null;
            blueprintConflict = null;
            RefreshGallery();
            return true;
        }
    }

    /// <summary>Clears search, tag filter, builder filter and direct code lookup.</summary>
    public void ClearBlueprintFilters()
    {
        lock (gate)
        {
            blueprintSearch = "";
            blueprintConfirm = null;
            blueprintConflict = null;
            lookupEntry = null;
            blueprints.ClearFilters();
            RefreshGallery();
        }
    }

    /// <summary>Looks up a Crucible code directly for inspection/preview without downloading or placing it.
    /// Falls back to a matching local copy when Crucible is unreachable or offline.</summary>
    public bool LookupBlueprintCode(string text)
    {
        lock (gate)
        {
            if (!ShareGalleryClient.TryCode(text, out var canonical))
            {
                blueprintStatus = ShaperLocale.Get("panel.blueprints.code_bad");
                return false;
            }
            shareCodeText = canonical;
            blueprintConfirm = null;
            blueprintConflict = null;
            CancelActive(activeLookupCts);
            lookupEntry = null;
            blueprints.SetLookup(null);
            int generation = Interlocked.Increment(ref lookupGeneration);

            if ((ActiveSchematicActions as SharePanelActions)?.GalleryClient is not { } client)
            {
                lookupLoading = false;
                if (TrySelectLocalByCode(canonical, offlineNotice: true)) return true;
                blueprintStatus = ShaperLocale.Get("panel.blueprints.crucible_unreachable");
                return false;
            }

            var requestCts = CancellationTokenSource.CreateLinkedTokenSource(blueprintLife.Token);
            activeLookupCts.Add(requestCts);
            var cancel = requestCts.Token;
            lookupLoading = true;
            blueprintStatus = ShaperLocale.Get("panel.blueprints.code_lookup_loading", canonical);
            string? cachedVersion = galleryPngMeta.TryGetValue(canonical, out var cachedMeta) ? cachedMeta.VersionKey : null;

            _ = Task.Run(async () =>
            {
                try
                {
                    ShareGalleryEntry entry;
                    try { entry = await client.LookupAsync(canonical, cancel).ConfigureAwait(false); }
                    catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or HttpRequestException or ShareGalleryException or InvalidDataException or IOException or System.Text.Json.JsonException)
                    {
                        incoming.Enqueue(() =>
                        {
                            if (disposed || generation != Volatile.Read(ref lookupGeneration)) return;
                            lookupLoading = false;
                            if (e is OperationCanceledException or ObjectDisposedException) return;
                            bool unavailableOnCrucible = e is ShareGalleryException sge &&
                                (sge.Status is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.Conflict or HttpStatusCode.UnavailableForLegalReasons
                                 || sge.Error is "expired" or "under-review");
                            bool unreachable = e is HttpRequestException or IOException || e is ShareGalleryException { Status: null };
                            if (unavailableOnCrucible) RemoveGalleryPicture(canonical);
                            if (unavailableOnCrucible && TrySelectLocalByCode(canonical, offlineNotice: false))
                            {
                                blueprintStatus = ShaperLocale.Get("panel.blueprints.code_gone_local_kept", canonical);
                                return;
                            }
                            if (unreachable && TrySelectLocalByCode(canonical, offlineNotice: true)) return;
                            blueprintStatus = e is ShareGalleryException or InvalidDataException
                                ? SharePanelActions.Words(e)
                                : ShaperLocale.Get("panel.blueprints.crucible_unreachable");
                        });
                        return;
                    }

                    string versionKey = GalleryEntryVersionKey(entry);
                    incoming.Enqueue(() =>
                    {
                        if (disposed || generation != Volatile.Read(ref lookupGeneration)) return;
                        lookupLoading = false;
                        lookupEntry = entry;
                        if (ShareGalleryClient.IsUnavailableState(entry.State)) RemoveGalleryPicture(entry.Code);
                        blueprints.SetLookup(entry, localBlueprintIndex);
                        if (blueprints.Tab is not (BlueprintTab.All or BlueprintTab.Gallery))
                            blueprints.Tab = BlueprintTab.Gallery;
                        blueprints.Select("code:" + entry.Code);
                        if (ShareGalleryClient.IsUnavailableState(entry.State))
                        {
                            string stateWords = ShareGalleryClient.StateText(entry.State) ?? ShaperLocale.Get("panel.blueprints.why.unavailable_crucible");
                            blueprintStatus = blueprints.Selected?.LocalMatchPath is not null
                                ? ShaperLocale.Get("panel.blueprints.code_gone_local_kept", entry.Code)
                                : stateWords;
                        }
                        else
                        {
                            blueprintStatus = "";
                        }
                    });

                    if (ShareGalleryClient.IsUnavailableState(entry.State) || (cachedVersion is not null && cachedVersion == versionKey)) return;
                    if (cancel.IsCancellationRequested || Volatile.Read(ref lookupGeneration) != generation) return;
                    try
                    {
                        byte[] png = await client.ThumbnailAsync(entry.Code, cancel).ConfigureAwait(false);
                        if (SafePicture(png))
                        {
                            incoming.Enqueue(() =>
                            {
                                if (disposed || generation != Volatile.Read(ref lookupGeneration)) return;
                                if (blueprints.FindGalleryEntry(entry.Code) is null) return;
                                StoreGalleryPicture(entry.Code, png, versionKey);
                            });
                        }
                    }
                    catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or HttpRequestException or ShareGalleryException or InvalidDataException or IOException) { }
                }
                finally
                {
                    lock (gate) activeLookupCts.Remove(requestCts);
                    requestCts.Dispose();
                }
            }, CancellationToken.None);
            return true;
        }
    }

    private bool TrySelectLocalByCode(string canonicalCode, bool offlineNotice)
    {
        if (libraryFiles is null) { library?.Rescan(); RefreshLocal(); } // asked before the first read finished
        var (entry, _) = localBlueprintIndex.FindLocalByCode(canonicalCode, blueprints.LocalFilesFor(canonicalCode, null));
        if (entry is null) return false;
        if (blueprints.Tab is BlueprintTab.ThisServer or BlueprintTab.Gallery)
            blueprints.Tab = BlueprintTab.Mine;
        blueprints.Select("pc:" + entry.Path);
        if (offlineNotice) blueprintStatus = ShaperLocale.Get("panel.blueprints.code_found_local_offline", canonicalCode);
        return true;
    }

    /// <summary>Saves a Crucible code to this PC's library with deduplication and explicit version-conflict handling.</summary>
    public bool SaveCodeToPc(string text, BlueprintImportConflictMode conflictMode = BlueprintImportConflictMode.Ask)
    {
        lock (gate)
        {
            if (pendingImportTask is { IsCompleted: false })
            {
                blueprintStatus = ShaperLocale.Get("panel.blueprints.why.loading");
                return false;
            }
            if (!ShareGalleryClient.TryCode(text, out var canonical))
            {
                blueprintStatus = ShaperLocale.Get("panel.blueprints.code_bad");
                return false;
            }
            var actions = ActiveSchematicActions;
            if (actions?.Available != true)
            {
                blueprintStatus = ShaperLocale.Get("panel.blueprints.code_not_ready");
                return false;
            }
            if (actions is SharePanelActions share)
            {
                var remote = blueprints.FindGalleryEntry(canonical);
                var card = blueprints.Selected?.Code == canonical
                    ? blueprints.Selected
                    : new BlueprintCard("code:" + canonical, BlueprintSource.Gallery, remote?.Name ?? canonical, remote?.Author ?? "",
                        remote is not null ? BlueprintBrowser.SizeText(remote.Size) : ShaperLocale.Get("panel.blueprints.size_unknown"),
                        "", remote?.Tags ?? [], 0) { Code = canonical, CrucibleState = remote?.State, Sha256 = remote?.Sha256 };
                StartCrucibleImport(share, card, remote, canonical, forPlace: false, conflictMode, prefetchedBytes: null);
                pendingImportByCode = true;
                return true;
            }
            actions.ImportCode(canonical);
            return true;
        }
    }

    /// <summary>Runs the requested action on the currently selected blueprint card (for UI and tests).</summary>
    public bool RunBlueprintAction(BlueprintAction action)
    {
        lock (gate)
        {
            if (blueprints.Selected is not { } card) return false;
            var actions = ActiveSchematicActions;
            if (BlueprintActionUnavailable(action, card, actions) is { } why)
            {
                blueprintStatus = why;
                return false;
            }
            RunBlueprintAction(action, card, actions);
            return true;
        }
    }

    /// <summary>Resolves a pending version/local-edit conflict explicitly without overwriting unexpectedly.</summary>
    public bool ResolveBlueprintConflict(BlueprintImportConflictMode choice)
    {
        lock (gate)
        {
            if (blueprintConflict is not { } conflict) return false;
            var actions = ActiveSchematicActions;
            if (BridgeBusy(actions)) { blueprintStatus = ShaperLocale.Get("share.panel.wait"); return false; } // the choice stays open
            blueprintConflict = null;
            if (choice == BlueprintImportConflictMode.KeepLocal)
            {
                string localDisplayName = conflict.Local?.Name ?? Path.GetFileNameWithoutExtension(conflict.LocalPath);
                if (conflict.ForPlace)
                {
                    bool canPlaceLocal = session.Connected && session.Grant.CanUse &&
                        (session.Grant.Tabs & ShaperTabs.Clipboard) != 0 && session.Grant.Import;
                    if (!canPlaceLocal || actions is null || conflict.Local is null)
                    {
                        blueprintStatus = !canPlaceLocal
                            ? (!session.Connected ? ShaperLocale.Get("panel.blueprints.why.offline")
                                : !session.Grant.CanUse || (session.Grant.Tabs & ShaperTabs.Clipboard) == 0 ? ShaperLocale.Get("panel.blueprints.why.no_place")
                                : ShaperLocale.Get("panel.blueprints.why.no_import"))
                            : ShaperLocale.Get("panel.blueprints.why.not_ready");
                        return false;
                    }
                    placeName = conflict.Local.Name; placeSize = BlueprintBrowser.SizeText(conflict.Local.Size);
                    placeLoadsBefore = (actions as SharePanelActions)?.LoadsDone ?? 0;
                    actions.Load(conflict.Local);
                    placeTask = (actions as SharePanelActions)?.Completion ?? Task.CompletedTask;
                    placeStep = PlaceStep.Loading;
                    blueprintStatus = ShaperLocale.Get("panel.blueprints.reused_local_preview", conflict.Local.Name);
                    return true;
                }
                if (conflict.Local is not null)
                {
                    if (blueprints.Tab is BlueprintTab.ThisServer or BlueprintTab.Gallery) blueprints.Tab = BlueprintTab.Mine;
                    blueprints.Select("pc:" + conflict.Local.Path);
                }
                blueprintStatus = ShaperLocale.Get("panel.blueprints.reused_local_preview", localDisplayName);
                return true;
            }
            if (actions is not SharePanelActions share || conflict.Card.Code is not { } code) return false;
            if (conflict.ForPlace && !BlueprintBrowser.CanPlace(conflict.Card, session.Grant, session.Connected))
            {
                blueprintStatus = BlueprintActionUnavailable(BlueprintAction.Place, conflict.Card, actions) ?? ShaperLocale.Get("panel.blueprints.why.no_place");
                return false;
            }
            StartCrucibleImport(share, conflict.Card, conflict.Remote, code, conflict.ForPlace, choice, conflict.PendingBytes,
                expectedReplacePath: choice == BlueprintImportConflictMode.ReplaceExisting ? conflict.LocalPath : null,
                expectedReplaceSha256: choice == BlueprintImportConflictMode.ReplaceExisting ? conflict.LocalSha256 : null);
            return true;
        }
    }

    /// <summary>Cancels a pending version-conflict prompt without changing files or clipboard.</summary>
    public void CancelBlueprintConflict()
    {
        lock (gate) { blueprintConflict = null; placeMark = null; }
    }

    private void StartCrucibleImport(SharePanelActions share, BlueprintCard card, ShareGalleryEntry? remote, string canonicalCode,
        bool forPlace, BlueprintImportConflictMode conflictMode, byte[]? prefetchedBytes,
        string? expectedReplacePath = null, string? expectedReplaceSha256 = null)
    {
        // The import reads the whole folder again itself, on its worker, before it writes or answers "already saved".
        var lib = library;
        var localEntries = (lib?.Entries ?? []).ToArray();
        CancelActive(activeImportCts);
        int gen = Interlocked.Increment(ref importGeneration);
        var requestCts = CancellationTokenSource.CreateLinkedTokenSource(blueprintLife.Token);
        activeImportCts.Add(requestCts);
        var token = requestCts.Token;

        pendingImportGeneration = gen;
        pendingImportCard = card;
        pendingImportRemote = remote;
        pendingImportForPlace = forPlace; pendingImportByCode = false;
        placeCode = canonicalCode;
        placeName = card.Name; placeSize = card.Size;
        // no earlier Place's finished load may stand in for this one: its old local copy would be placed instead
        if (forPlace) { placeStep = PlaceStep.Importing; placeTask = null; }
        pendingImportTask = Task.Run<(BlueprintImportResult Result, Dictionary<string, BlueprintLocalFileInfo?>? Files)>(async () =>
        {
            try
            {
                var result = await share.ImportFromCrucibleAsync(remote, canonicalCode, localEntries, conflictMode, prefetchedBytes,
                    token, expectedReplacePath, expectedReplaceSha256).ConfigureAwait(false);
                if (result.SavedPath is null || lib is null) return (result, null);
                localBlueprintIndex.Invalidate(result.SavedPath);
                return (result, ReadLibraryFiles(lib, localBlueprintIndex, CancellationToken.None));
            }
            finally
            {
                lock (gate) activeImportCts.Remove(requestCts);
                requestCts.Dispose();
            }
        }, CancellationToken.None);
    }

    /// <summary>Every client tick: the gallery search after a pause, deduplicated Crucible imports, and the Place it steps.</summary>
    private void TickBlueprints()
    {
        TickServerLists();
        TickBlueprintPictures();
        if (gallerySearchAt >= 0 && Clock() - gallerySearchAt >= GallerySearchPauseMs) RefreshGallery();
        if (refreshAfter is { IsCompleted: true })
        { refreshAfter = null; RefreshOwnBlueprints(); }
        if (blueprintLoadId != 0 && Clock() - blueprintLoadAt > BlueprintLoadWaitMs)
        { blueprintLoadId = 0; PlaceFailed(ShaperLocale.Get("share.panel.server_slow")); }

        // An import to place waits for the bridge's other job (a share, an export): it takes one at a time.
        if (pendingImportTask is { IsCompleted: true } finishedImport && !(pendingImportForPlace && BridgeBusy(ActiveSchematicActions)))
        {
            pendingImportTask = null;
            int finishedGen = pendingImportGeneration;
            var card = pendingImportCard;
            var remote = pendingImportRemote;
            bool forPlace = pendingImportForPlace;
            pendingImportCard = null;
            pendingImportRemote = null;
            pendingImportForPlace = false;
            if (finishedGen != Volatile.Read(ref importGeneration)) return;

            BlueprintImportResult result;
            try
            {
                (result, var files) = finishedImport.GetAwaiter().GetResult();
                if (files is not null) { libraryFiles = files; libraryReadAgain |= libraryReading; RefreshLocal(); }
            }
            catch (Exception e)
            {
                string failed = e is ShareGalleryException or InvalidDataException
                    ? SharePanelActions.Words(e)
                    : ShaperLocale.Get("panel.blueprints.not_saved");
                if (forPlace) PlaceFailed(failed); else blueprintStatus = failed;
                return;
            }

            if (result.Kind == BlueprintImportOutcomeKind.ConflictPending && card is not null &&
                (result.ExistingEntry is not null || result.ExistingPath is not null))
            {
                string existingPath = result.ExistingPath ?? result.ExistingEntry!.Path;
                blueprintConflict = new(card, remote, result.ExistingEntry, existingPath, result.ExistingSha256,
                    result.MatchKind, forPlace, result.PendingBytes, result.FileSha256);
                string asks = result.MatchKind == BlueprintLocalMatchKind.LocallyEdited
                    ? ShaperLocale.Get("panel.blueprints.conflict_local_edited", card.Name)
                    : ShaperLocale.Get("panel.blueprints.conflict_remote_changed", card.Name);
                if (forPlace) PlaceFailed(asks); else blueprintStatus = asks;
                return;
            }

            if (!forPlace)
            {
                blueprintStatus = result.Kind switch
                {
                    BlueprintImportOutcomeKind.AlreadySameVersion when card is not null => ShaperLocale.Get("panel.blueprints.already_saved_local", card.Name),
                    BlueprintImportOutcomeKind.SavedSeparateCopy when card is not null && result.SavedPath is not null =>
                        ShaperLocale.Get("panel.blueprints.saved_new_copy", card.Name, Path.GetFileNameWithoutExtension(result.SavedPath)),
                    BlueprintImportOutcomeKind.UpdatedExisting when card is not null => ShaperLocale.Get("panel.blueprints.updated_saved_copy", card.Name),
                    _ => result.Status,
                };
                if (pendingImportByCode && result.SavedPath is { } onThisPc) OfferToPlace(onThisPc, card?.Name);
                return;
            }

            var actionsForPlace = ActiveSchematicActions;
            if (result.Kind is BlueprintImportOutcomeKind.SavedNew or BlueprintImportOutcomeKind.AlreadySameVersion or BlueprintImportOutcomeKind.UpdatedExisting or BlueprintImportOutcomeKind.SavedSeparateCopy
                && result.SavedPath is not null && actionsForPlace is not null)
            {
                if (CannotPlaceLocal() is { } denied) { PlaceFailed(denied); return; }
                var saved = library?.Entries.FirstOrDefault(e => string.Equals(Path.GetFullPath(e.Path), Path.GetFullPath(result.SavedPath), StringComparison.Ordinal))
                    ?? result.ExistingEntry;
                if (saved is null) { PlaceFailed(ShaperLocale.Get("panel.blueprints.not_saved")); return; }
                if (result.Kind == BlueprintImportOutcomeKind.AlreadySameVersion && card is not null)
                    blueprintStatus = ShaperLocale.Get("panel.blueprints.reused_local_preview", card.Name);
                placeLoadsBefore = (actionsForPlace as SharePanelActions)?.LoadsDone ?? 0;
                actionsForPlace.Load(saved);
                placeTask = (actionsForPlace as SharePanelActions)?.Completion ?? Task.CompletedTask;
                placeStep = PlaceStep.Loading;
                return;
            }

            PlaceFailed(result.Status);
            return;
        }

        if (placeStep == PlaceStep.None || placeTask is not { IsCompleted: true }) return;
        var actions = ActiveSchematicActions;
        if (placeStep == PlaceStep.Importing)
        {
            // (a bridge other than the share bridge: it saves the code's file itself)
            library?.Rescan(true);
            RefreshLocal();
            if (CannotPlaceLocal() is { } denied) { PlaceFailed(denied); return; }
            var saved = library?.Entries.FirstOrDefault(e => string.Equals(Path.GetFileNameWithoutExtension(e.Path), placeCode, StringComparison.OrdinalIgnoreCase));
            if (saved is null || actions is null) { PlaceFailed(actions?.Status ?? ShaperLocale.Get("panel.blueprints.not_saved")); return; }
            placeLoadsBefore = (actions as SharePanelActions)?.LoadsDone ?? 0;
            actions.Load(saved);
            placeTask = (actions as SharePanelActions)?.Completion ?? Task.CompletedTask;
            placeStep = PlaceStep.Loading;
            return;
        }
        placeStep = PlaceStep.None; placeTask = null;
        if (!session.Connected || !session.Grant.CanUse || (session.Grant.Tabs & ShaperTabs.Clipboard) == 0)
            PlaceFailed(!session.Connected ? ShaperLocale.Get("panel.blueprints.why.offline") : ShaperLocale.Get("panel.blueprints.why.no_place"));
        else if (LoadedForPlace(actions, placeLoadsBefore)) ArmPlace(placeName ?? ShaperLocale.Get("panel.blueprints.unnamed"));
        else PlaceFailed(actions?.Status ?? "");
    }

    /// <summary>A blueprint fetched by its code is the chosen one, with Place it as its first button, and the line
    /// says so: it was fetched to be placed.</summary>
    private void OfferToPlace(string path, string? name)
    {
        if (blueprints.Tab is BlueprintTab.ThisServer or BlueprintTab.Gallery) blueprints.Tab = BlueprintTab.Mine;
        blueprints.SetLookup(null);
        blueprints.Select("pc:" + (library?.Entries.FirstOrDefault(e => string.Equals(Path.GetFullPath(e.Path), Path.GetFullPath(path), StringComparison.Ordinal))?.Path ?? path));
        if (blueprintRows == BlueprintRows.Code) blueprintRows = BlueprintRows.None;
        if (blueprints.Selected is not { } saved || CannotPlaceLocal() is not null) return;
        blueprintStatus = ShaperLocale.Get("panel.blueprints.fetched", saved.Name.Length > 0 ? saved.Name : name ?? "", BlueprintBrowser.Label(BlueprintAction.Place));
    }

    /// <summary>Why a blueprint of this PC can't be placed now (the player's rights may have changed while it was fetched), or null.</summary>
    private string? CannotPlaceLocal() =>
        !session.Connected ? ShaperLocale.Get("panel.blueprints.why.offline")
        : !session.Grant.CanUse || (session.Grant.Tabs & ShaperTabs.Clipboard) == 0 ? ShaperLocale.Get("panel.blueprints.why.no_place")
        : !session.Grant.Import ? ShaperLocale.Get("panel.blueprints.why.no_import") : null;

    /// <summary>The share bridge does one job at a time and turns a second one away: ask before giving it one.</summary>
    private static bool BridgeBusy(ISchematicPanelActions? actions) => actions is SharePanelActions { Completion.IsCompleted: false };

    /// <summary>A Place that ended without a blueprint in hand, and why: on the Blueprints card, or as a toast when that card
    /// isn't open to show it (a tile on the side panel, the card closed while it loaded).</summary>
    private void PlaceFailed(string why)
    {
        placeStep = PlaceStep.None; placeTask = null;
        blueprintStatus = why;
        if (why.Length > 0 && !(State.Open && !Palette.Open && job?.Id == "blueprints")) Say?.Invoke(why);
    }

    /// <summary>True when the share bridge's load finished and the blueprint is in your clipboard on the server.</summary>
    internal static bool LoadedForPlace(ISchematicPanelActions? actions, int loadsBefore) =>
        actions is not SharePanelActions share || share.LoadsDone > loadsBefore;

    /// <summary>The blueprint is in your clipboard on the server: arm Paste so it follows the crosshair.</summary>
    private void ArmPlace(string name) => HoldPlace(name, close: true);
    private void HoldPlace(string name, bool close)
    {
        var paste = ShaperJobs.ById("copy")!.Variants.First(v => v.Op == "paste");
        // It replaces the tool in hand like a pick does. From the side panel that is often a ground brush: were Ground still
        // the chosen job, the panel would show its brush as picked, and its next slider step would arm it over the blueprint.
        session.PutOtherToolsAway();
        debounce.Cancel();
        if (job?.Id != "blueprints") { job = ShaperJobs.ById("blueprints"); moreOpen = false; }
        // its own card's switch, not the one another tool's More options left on: this card doesn't show that one
        var draft = MakeDraft(paste) with { IncludeProtected = blueprintProtected && OffersProtected(paste) };
        if (!Arm(draft, ShaperLocale.Get("panel.blueprints.place_tool", name), 0, close)) { placeMark = null; PlaceFailed(Message); return; }
        placedName = name;
        armedTab = paste.Tab; // put away if the player's group loses it
        // what is in hand now: its name and how big it is
        string held = placeSize is { } size && size != ShaperLocale.Get("panel.blueprints.size_unknown") ? ShaperLocale.Get("panel.blueprints.place_named", name, size) : name;
        Message = ShaperLocale.Get("panel.blueprints.place_how", held, ShaperLocale.Key("confirm"));
        if (close && placeMark is { } mark && armedTool is PanelTool tool)
        {
            placeMark = null;
            tool.PutOnCorner(mark, ShaperLocale.Get("panel.blueprints.on_mark", name, Operations.ShaperText.Cell(mark), ShaperLocale.Key("confirm")));
        }
    }

    private bool ReadBlueprintResult(ShaperResult r)
    {
        if (ReadBlueprintPicture(r) || ReadCopyDeleted(r.Id, r.Ok, r.Data.GetInt("gone"))) return true;
        if (r.Id == blueprintLoadId && blueprintLoadId != 0)
        {
            blueprintLoadId = 0;
            if (r.Ok) ArmPlace(placeName ?? ShaperLocale.Get("panel.blueprints.unnamed")); else PlaceFailed(r.Text);
            return true;
        }
        bool fromLibrary = r.Id == libraryListId && libraryListId != 0, fromCopies = r.Id == copyListId && copyListId != 0;
        if (!fromLibrary && !fromCopies) return false;
        if (fromLibrary) libraryListId = 0; else copyListId = 0;
        if (!r.Ok) return true;
        var rows = fromLibrary ? libraryRows : copyRows;
        int count = Math.Clamp(r.Data.GetInt("count"), 0, ListPageRows);
        for (int i = 0; i < count && rows.Count < ServerRowsMax; i++)
        {
            string name = r.Data.GetString($"row.{i}.name");
            if (name.Length == 0 || rows.Any(x => x.Name == name)) continue;
            rows.Add(new(name, r.Data.GetString($"row.{i}.author"), r.Data.GetLong($"row.{i}.bytes"), r.Data.GetLong($"row.{i}.saved")));
        }
        int next = (fromLibrary ? libraryListOffset : copyListOffset) + count, total = r.Data.GetInt("total");
        bool more = count > 0 && next < total && rows.Count < ServerRowsMax;
        // read again from its start, a long list keeps what it shows until the new one is as long
        if (!more || !fromLibrary || rows.Count >= blueprints.ServerLibraryCount) { blueprints.SetServer(fromLibrary, rows); blueprintNames++; }
        if (!more) return true;
        if (fromLibrary) libraryListOffset = next; else copyListOffset = next;
        AskServerList(fromLibrary);
        return true;
    }

    /// <summary>A refused list (the server library may be closed to this group) leaves that source empty, silently. One the
    /// server's read limit stopped is asked for again.</summary>
    private bool ReadBlueprintRefusal(ShaperRefusal r)
    {
        if (ReadBlueprintPictureRefusal(r) || ReadCopyDeleted(r.Id, false, 0)) return true;
        if (r.Id == blueprintLoadId && blueprintLoadId != 0) { blueprintLoadId = 0; PlaceFailed(r.Text); return true; }
        long again = r.Code == RefusalCode.RateLimited ? Clock() + ListReadMs : 0;
        if (r.Id == libraryListId && libraryListId != 0) { libraryListId = 0; libraryListAt = again; return true; }
        if (r.Id == copyListId && copyListId != 0) { copyListId = 0; copyListAt = again; return true; }
        return false;
    }

    private void ResetBlueprints()
    {
        ResetBlueprintPictures();
        libraryListId = copyListId = blueprintLoadId = 0;
        libraryListAt = copyListAt = 0;
        libraryRows.Clear(); copyRows.Clear(); galleryPng.Clear(); galleryPngMeta.Clear(); galleryPngOrder.Clear();
        galleryPages.Clear(); galleryPageNext.Clear(); galleryOffsetsInFlight.Clear();
        galleryNextOffset = pendingAdvanceToPage = null;
        CancelActive(activeGalleryCts);
        CancelActive(activeLookupCts);
        CancelActive(activeImportCts);
        blueprints.SetServer(true, []); blueprints.SetServer(false, []);
        lookupEntry = null;
        blueprints.SetGallery([], false, localBlueprintIndex); blueprints.SetLookup(null);
        Interlocked.Increment(ref galleryGeneration); Interlocked.Increment(ref lookupGeneration); Interlocked.Increment(ref importGeneration);
        galleryLoading = lookupLoading = false; gallerySearchAt = -1;
        placeStep = PlaceStep.None; placeTask = refreshAfter = null;
        pendingImportTask = null; pendingImportCard = null; pendingImportRemote = null; pendingImportForPlace = false;
        blueprintConfirm = null; blueprintConflict = null; blueprintJustSaved = null; placeMark = null;
        copyDeletes.Clear();
        blueprintStatus = ""; // it was about the world that is gone
    }

    // ---- the card ----

    /// <summary>The rows that stay behind their button: saving a Blueprint, and getting one by its Crucible code.</summary>
    internal enum BlueprintRows { None, Save, Code }

    private BlueprintRows? blueprintRows;

    /// <summary>Which of them the card shows. A card without any blueprint opens on how to make the first one.</summary>
    internal BlueprintRows ShownBlueprintRows => blueprintRows
        ?? (blueprints.Items.Count == 0 && !libraryReading && !galleryLoading && !BlueprintsFiltered && ActiveSchematicActions is { CanSave: true } ? BlueprintRows.Save : BlueprintRows.None);

    /// <summary>Its button: opens the rows and closes the other ones, or closes them again.</summary>
    internal void ToggleBlueprintRows(BlueprintRows rows)
    {
        blueprintRows = ShownBlueprintRows == rows ? BlueprintRows.None : rows;
        galleryTools = false;
        ForgetSaveAsk();
    }

    /// <summary>Save Blueprint has the Blueprints card.</summary>
    private bool SavePageShown => job?.Id == "blueprints" && ShownBlueprintRows == BlueprintRows.Save && ActiveSchematicActions is { CanSave: true };

    private bool BlueprintsFiltered => blueprints.Search.Length > 0 || blueprints.TagFilter is not null || blueprints.BuilderFilter is not null || blueprints.LookupCard is not null;

    /// <summary>The right half always shows a blueprint: the one picked, or the page's first.</summary>
    internal void ShowABlueprint()
    {
        if (blueprints.Selected is null && blueprints.PageItems is [var first, ..]) blueprints.Select(first.Key);
    }

    private static readonly BlueprintTab[] BlueprintTabs = [BlueprintTab.All, BlueprintTab.Mine, BlueprintTab.ThisServer, BlueprintTab.Gallery];
    private readonly string[] blueprintTabWords = new string[4];
    private (int Words, int All, int Mine, int Server, int Crucible) blueprintTabsFor = (-1, 0, 0, 0, 0);
    private (int Words, int Page, int Pages, bool More, string Text) blueprintPageWords = (-1, 0, 0, false, "");
    private (int Words, string[] Labels, float Width, float Scale, float Text)? blueprintTagWords;

    /// <summary>The tabs with their counts, made again when one changes.</summary>
    private string[] BlueprintTabWords()
    {
        var now = (footerWords, blueprints.Count(BlueprintTab.All), blueprints.Count(BlueprintTab.Mine), blueprints.Count(BlueprintTab.ThisServer), blueprints.Count(BlueprintTab.Gallery));
        if (now == blueprintTabsFor) return blueprintTabWords;
        blueprintTabsFor = now;
        blueprintTabWords[0] = ShaperLocale.Get("panel.blueprints.tab_count", ShaperLocale.Get("panel.blueprints.tabs.all"), now.Item2);
        blueprintTabWords[1] = ShaperLocale.Get("panel.blueprints.tab_count", ShaperLocale.Get("panel.blueprints.tabs.mine"), now.Item3);
        blueprintTabWords[2] = ShaperLocale.Get("panel.blueprints.tab_count", ShaperLocale.Get("panel.blueprints.tabs.server"), now.Item4);
        blueprintTabWords[3] = ShaperLocale.Get("panel.blueprints.tab_count", ShaperLocale.Get("panel.blueprints.tabs.crucible"), now.Item5);
        return blueprintTabWords;
    }

    /// <summary>"Page 1 of 2", or nothing where one page holds them all.</summary>
    private string BlueprintPageWords()
    {
        var (page, pages, more) = (blueprints.Page + 1, blueprints.PageCount, CanLoadMoreGallery());
        if (pages <= 1 && !more) return "";
        if (blueprintPageWords is var kept && (kept.Words, kept.Page, kept.Pages, kept.More) == (footerWords, page, pages, more)) return kept.Text;
        string text = more ? ShaperLocale.Get("panel.blueprints.page_more", page, pages) : ShaperLocale.Get("panel.blueprints.page", page, pages);
        blueprintPageWords = (footerWords, page, pages, more, text);
        return text;
    }

    /// <summary>Crucible's tags and how wide their drop-down must be to show each whole.</summary>
    private (string[] Labels, float Width) BlueprintTagWords(UiKit k)
    {
        float text = Client.ShaperTextScale.Of(k);
        if (blueprintTagWords is not { } kept || (kept.Words, kept.Scale, kept.Text) != (footerWords, k.Scale, text))
        {
            string[] labels = [ShaperLocale.Get("panel.blueprints.filter_all_tags"), .. ShareGalleryClient.AllowedTags.Select(BlueprintBrowser.TagText)];
            float widest = labels.Max(l => k.Measure(l, GameTextStyle.UiControl, CardRowRules.LabelUnits * text).Width) / k.Scale;
            blueprintTagWords = kept = (footerWords, labels, MathF.Ceiling(widest) + 26 + CardRowRules.FieldHeight(text), k.Scale, text);
        }
        return (kept.Labels, kept.Width);
    }

    private string blueprintSaid = "", blueprintSaidOwn = "", blueprintSaidBridge = "";

    /// <summary>What the card has to say (its own status and the share bridge's) goes to the footer's line, once when it changes;
    /// when there is nothing more to say, its words leave the line again.</summary>
    internal void SayBlueprintStatus(ISchematicPanelActions? actions)
    {
        // a taken name is this card's question, with the button that answers it: the bridge's words would outlive it
        string bridge = actions is SharePanelActions { Untouched: true } or SharePanelActions { TakenName: not null } ? "" : actions?.Status ?? "";
        if (ReferenceEquals(blueprintSaidOwn, blueprintStatus) && blueprintSaidBridge == bridge) return;
        (blueprintSaidOwn, blueprintSaidBridge) = (blueprintStatus, bridge);
        // the bridge's words while it works, then what came of it
        string say = BridgeBusy(actions) && bridge.Length > 0 ? bridge : blueprintStatus.Length > 0 ? blueprintStatus : bridge;
        if (say == blueprintSaid) return;
        if (say.Length > 0 || Message == blueprintSaid) Message = say;
        blueprintSaid = say;
    }

    private void DrawBlueprints(UiDraw ui, UiKit k)
    {
        var actions = ActiveSchematicActions;
        blueprintTexts.Begin(k);
        SayBlueprintStatus(actions);
        ShowABlueprint();
        bool sharing = blueprints.Tab == BlueprintTab.Gallery && actions?.Available == true && session.Grant.Share, save = SavePageShown;
        using (CardRows.Begin(ui, k))
        {
            DrawBlueprintRows(ui, k, actions, sharing);
            if (save) { DrawSaveRows(ui, k, actions!, pageFoot); return; }
        }

        var c = ui.Cursor;
        float grow = Client.ShaperTextScale.Grow(k);
        var area = new ShaperRect(c.ScreenX, c.ScreenY, c.AvailWidth,
            BlueprintCardLayout.HeightFor(c.AvailHeight - k.U(BlueprintCardLayout.RegionEnd), c.AvailWidth, k.Scale, grow));
        var layout = new BlueprintCardLayout(area, k.Scale);
        if (sharing && galleryTools)
        {
            // The legacy sharing view has its own selection and actions. Give it the whole width, not a second browser
            // squeezed beside an unrelated selection in the detail pane.
            PanelLayout.Region(ui, k, "##blueprints.sharing", c.AvailWidth, area.Height,
                () => actions!.DrawGallery(new PanelTabContainer(ui, k, k.ContentArea, Stage, Drop)));
            return;
        }
        if (blueprints.PageItems.Count == 0)
        {
            CardRows.Note(ui, k, NoBlueprints());
            // none at all: the card is as tall as its words. While a search or a list is on its way it keeps the pictures' room.
            if (!libraryReading && !galleryLoading && !lookupLoading && !BlueprintsFiltered) return;
        }
        else
        {
            DrawBlueprintGrid(ui, k, layout.Browser);
            if (blueprints.Selected is { } card) DrawBlueprintDetail(ui, k, card, layout.Detail, actions);
        }
        PanelLayout.Block(ui, k, area.X, area.Y, area.Right, area.Bottom);
    }

    /// <summary>The one lit button of the card's first row: a list, or the page that was opened in its place (then no list is).</summary>
    internal int LitBlueprintTab => ShownBlueprintRows == BlueprintRows.None && !(blueprints.Tab == BlueprintTab.Gallery && galleryTools) ? Array.IndexOf(BlueprintTabs, blueprints.Tab) : -1;

    /// <summary>A click on one of the lists: it shows, and what was open in its place goes.</summary>
    internal void ShowBlueprintTab(BlueprintTab tab)
    {
        if (blueprints.Tab != tab) blueprints.Page = 0;
        blueprints.Tab = tab;
        blueprintConfirm = null; blueprintConflict = null;
        blueprintRows = BlueprintRows.None; galleryTools = false; ForgetSaveAsk();
    }

    /// <summary>The rows above the pictures: the four lists and the pages beside them, one of them lit; then search, tags and pages of
    /// the list, and what the code's button opened. Saving has the card to itself.</summary>
    private void DrawBlueprintRows(UiDraw ui, UiKit k, ISchematicPanelActions? actions, bool sharing)
    {
        int tab = LitBlueprintTab;
        if (CardRows.Pages(ui, k, "blueprints.tabs", BlueprintTabWords(), ref tab)) ShowBlueprintTab(BlueprintTabs[tab]);
        var rows = ShownBlueprintRows;
        if (actions is { CanSave: true } && CardRows.Button(ui, k, ChipLabel(ShaperLocale.Get("panel.blueprints.pages.save"), "blueprint.save.open"), selected: rows == BlueprintRows.Save, beside: true))
            ToggleBlueprintRows(BlueprintRows.Save);
        if (CardRows.Button(ui, k, ChipLabel(ShaperLocale.Get("panel.blueprints.code"), "blueprints.code.open"), selected: rows == BlueprintRows.Code, beside: true))
            ToggleBlueprintRows(BlueprintRows.Code);
        bool shares = galleryTools && rows == BlueprintRows.None;
        if (sharing && CardRows.Button(ui, k, ChipLabel(ShaperLocale.Get("panel.blueprints.shares"), "blueprints.uploads"), selected: shares, beside: true))
        { galleryTools = !shares; blueprintRows = BlueprintRows.None; }
        if (SavePageShown) return;

        DrawBlueprintSearch(ui, k);
        if (rows == BlueprintRows.Code) DrawBlueprintCode(ui, k, actions);
        if (!BlueprintOffersProtected) return;
        bool on = BlueprintIncludesProtected;
        if (CardRows.Switch(ui, k, ChipLabel(ShaperLocale.Get("panel.options.include_protected"), "blueprints.protected"), ref on)) SetBlueprintProtected(on);
        if (ui.LastItem.Hovered) Hint(ShaperLocale.Get("panel.options.include_protected_once"));
    }

    /// <summary>The widest the search box gets, in units, unless its hint needs more: "More by …" of the chosen blueprint then has
    /// room in the same row.</summary>
    private const float SearchMost = 320;

    /// <summary>Search, tags, the builder and the pages in one row: the search box takes what the others leave.</summary>
    private void DrawBlueprintSearch(UiDraw ui, UiKit k)
    {
        var (tags, tagWidth) = BlueprintTagWords(k);
        bool previous = blueprints.Page > 0, nextLocal = blueprints.Page < blueprints.PageCount - 1, more = !nextLocal && CanLoadMoreGallery();
        string page = BlueprintPageWords(), refresh = ChipLabel(ShaperLocale.Get("panel.refresh"), "blueprints.refresh"),
            back = ChipLabel(ShaperLocale.Get("panel.blueprints.previous"), "blueprints.previous"),
            on = more ? ChipLabel(ShaperLocale.Get("panel.blueprints.load_more"), "blueprints.load_more") : ChipLabel(ShaperLocale.Get("panel.blueprints.next"), "blueprints.next");
        const float gap = CardRowRules.GapUnits;
        float others = tagWidth + gap + CardRows.ButtonUnits(k, refresh) + gap;
        if (page.Length > 0) others += CardRows.WordUnits(k, page) + gap;
        if (previous) others += CardRows.ButtonUnits(k, back) + gap;
        if (nextLocal || more) others += CardRows.ButtonUnits(k, on) + gap;
        float room = CardRows.Room(ui, k), least = 200 * Client.ShaperTextScale.Grow(k), left = room - others - 2 >= least ? room - others - 2 : room;
        // Kiln's search field has 41 units before its words and 14 after them; its hint is in larger letters than the text
        var hint = blueprintTexts.FieldFor(ShaperLocale.Get("panel.blueprints.search"), k.U(56), k.U(left));
        float search = Math.Min(left, Math.Max(SearchMost, MathF.Ceiling(hint.Width / k.Scale)));
        if (ui.SearchField("##blueprints.search", ref blueprintSearch, hint.Text, new() { Width = search })) QueueBlueprintSearch(blueprintSearch);
        int tag = blueprints.TagFilter is null ? 0 : Array.IndexOf(ShareGalleryClient.AllowedTags, blueprints.TagFilter) + 1;
        PanelLayout.Beside(ui, k, tagWidth);
        if (ui.Dropdown("##blueprints.tag", ref tag, tags, new() { Width = tagWidth }))
            FilterBlueprintsByTag(tag <= 0 ? null : ShareGalleryClient.AllowedTags[Math.Clamp(tag - 1, 0, ShareGalleryClient.AllowedTags.Length - 1)]);
        if (previous && CardRows.Button(ui, k, back, beside: true)) PreviousBlueprintPage();
        if (page.Length > 0) CardRows.Words(ui, k, page);
        if ((nextLocal || more) && CardRows.Button(ui, k, on, disabled: more && galleryLoading, beside: true)) NextBlueprintPage();
        if (CardRows.Button(ui, k, refresh, beside: true)) RefreshBlueprints();

        if (blueprints.BuilderFilter is { } builder)
        {
            if (CardRows.Button(ui, k, ChipLabel(ShaperLocale.Get("panel.blueprints.filter_builder", builder), "blueprints.builder.active"), selected: true))
                FilterBlueprintsByBuilder((string?)null);
            if (CardRows.Button(ui, k, ChipLabel(ShaperLocale.Get("panel.blueprints.filter_clear"), "blueprints.filters.clear"), beside: true)) ClearBlueprintFilters();
        }
        else if (BlueprintsFiltered && CardRows.Button(ui, k, ChipLabel(ShaperLocale.Get("panel.blueprints.filter_clear"), "blueprints.filters.clear"), beside: true))
            ClearBlueprintFilters();
        if (blueprints.BuilderFilter is null && blueprints.Selected is { HasPublicAttribution: true, Source: BlueprintSource.Gallery or BlueprintSource.ServerLibrary } of
            && CardRows.Button(ui, k, ChipLabel(ShaperLocale.Get("panel.blueprints.more_by", of.Author.Trim()), "blueprints.more_by"), beside: true))
            FilterBlueprintsByBuilder(of);
    }

    /// <summary>A Crucible code: look at its blueprint, or get it right away.</summary>
    private void DrawBlueprintCode(UiDraw ui, UiKit k, ISchematicPanelActions? actions)
    {
        // no label: its lit button and its hint say what goes in
        var code = blueprintTexts.FieldFor(ShaperLocale.Get("panel.blueprints.code_hint"), k.U(26), ui.Cursor.AvailWidth);
        ui.TextBox("##blueprints.code", ref shareCodeText, code.Text, 32, new() { Width = code.Width / k.Scale });
        bool valid = ShareGalleryClient.TryCode(shareCodeText, out var canonical), ready = actions?.Available == true;
        if (CardRows.Button(ui, k, ChipLabel(ShaperLocale.Get("panel.blueprints.code_lookup"), "blueprints.code.lookup"), disabled: !valid, beside: true))
            LookupBlueprintCode(canonical!);
        if (CardRows.Button(ui, k, ChipLabel(ShaperLocale.Get("panel.blueprints.code_add"), "blueprints.code.add"), disabled: !valid || !ready, beside: true))
            SaveCodeToPc(canonical!);
        if (!valid && shareCodeText.Length > 0)
            CardRows.Note(ui, k, ready ? ShaperLocale.Get("panel.blueprints.code_bad") : ShaperLocale.Get("panel.blueprints.code_not_ready"));
    }

    private string NoBlueprints() => blueprints.Tab is BlueprintTab.All or BlueprintTab.Mine && libraryReading ? ShaperLocale.Get("panel.blueprints.reading")
        : blueprints.Tab is BlueprintTab.All or BlueprintTab.Gallery && (galleryLoading || lookupLoading) ? ShaperLocale.Get("panel.blueprints.looking")
        : BlueprintsFiltered ? ShaperLocale.Get("panel.blueprints.no_match")
        : blueprints.Tab == BlueprintTab.ThisServer ? ShaperLocale.Get("panel.blueprints.server_empty")
        : blueprints.Tab == BlueprintTab.Gallery ? ShaperLocale.Get("panel.blueprints.crucible_empty")
        : ShaperLocale.Get("panel.blueprints.empty");

    /// <summary>"Fit it to the ground" beside Place it: for the next blueprint placed, and for the one already in hand.</summary>
    internal void SetBlueprintFit(bool fit)
    {
        lock (gate)
        {
            if (siteFit == fit) return;
            SetSiteFit(fit);
            // the blueprint in hand was armed with the other choice
            if (job?.Id == "blueprints" && armedTool is PanelTool && placedName is { } name) HoldPlace(name, close: false);
        }
    }

    private void DrawBlueprintGrid(UiDraw ui, UiKit k, ShaperRect area)
    {
        var items = blueprints.PageItems;
        var grid = new BlueprintGridLayout(area, k.Scale, items.Count);
        string? selected = blueprints.Selected?.Key;
        long now = Clock();
        for (int i = 0; i < items.Count; i++)
        {
            var card = items[i]; var b = grid.Tile(i);
            var tile = FeelDraw.Tile(k, "##blueprint." + card.Key, b.X, b.Y, b.Right, b.Bottom, card.Key == selected, now: now);
            bool cream = tile.Cream, clicked = tile.Clicked;
            // laid out for the tile at rest and moved with it: a hover or a press never wraps a name again
            float lift = (tile.Y0 + tile.Y1) / 2 - (b.Y + b.Bottom) / 2;
            var words = BlueprintTileLayout.Of(b, k.Scale, Client.ShaperTextScale.Of(k), card.Name, card.Badge.ToUpperInvariant(), card.Author.Trim(), card.Size, blueprintTexts.Fit);
            DrawBlueprintPicture(ui, k, card, words.Picture with { Y = words.Picture.Y + lift }, placeholderNote: false);
            var ink = cream ? UiToken.FocusInk : UiToken.Ink;
            BlueprintTexts.Draw(k, words.Name, words.X, words.NameTop + lift, GameTextStyle.UiControl, ink);
            BlueprintTexts.Draw(k, words.Source, words.X, words.SourceTop + lift, GameTextStyle.UiCaption, cream ? UiToken.FocusSub : UiToken.Sub);
            BlueprintTexts.Draw(k, words.Size, words.X, words.SizeTop + lift, GameTextStyle.UiSecondary, ink);
            FeelDraw.TileFront(k, tile);
            if (words.Name.Cut && (tile.Item.Hovered || tile.Item.Focused)) k.Tip(b.X, b.Bottom + k.U(2), card.Name, ui.Width);
            if (clicked) { blueprints.Select(card.Key); blueprintConfirm = null; blueprintConflict = null; }
        }
    }

    private void DrawBlueprintDetail(UiDraw ui, UiKit k, BlueprintCard card, ShaperRect area, ISchematicPanelActions? actions)
    {
        var list = BlueprintBrowser.Actions(card, session.Grant);
        string line1 = string.Join(" · ", new[]
        {
            BlueprintBrowser.AttributionText(card),
            ShareGalleryClient.StateText(card.CrucibleState),
            BlueprintBrowser.LocalStatusText(card),
        }.Where(x => !string.IsNullOrWhiteSpace(x)));
        string line2 = string.Join(" · ", new[] { card.Size, card.TerrainText, BlueprintBrowser.PropsDisplay(card) }.Concat(card.Tags.Take(ShareGalleryClient.AllowedTags.Length).Select(BlueprintBrowser.TagText)).Where(x => x.Length > 0));
        bool hasConflict = blueprintConflict is { } conflict && conflict.Card.Key == card.Key;
        bool asks = !hasConflict && blueprintConfirm is { } open && open.Key == card.Key; // the question has the room of the switches, the lines and the picture
        bool ground = !hasConflict && !asks && (BlueprintActionUnavailable(BlueprintAction.Place, card, actions) is null || placeStep != PlaceStep.None);
        bool placeable = list[0] == BlueprintAction.Place;
        var words = new BlueprintDetailText(area, k.Scale, Client.ShaperTextScale.Of(k), list.Count,
            card.Name, line1, line2, blueprintTexts.Fit, ground, placeable);
        var layout = words.Layout;
        BlueprintTexts.Draw(k, words.Name, layout.Name.X, layout.Name.Y, GameTextStyle.UiSubsection, step: layout.NameStep);
        for (int i = 0; i < list.Count; i++)
        {
            var action = list[i]; var b = layout.Action(i);
            string? why = BlueprintActionUnavailable(action, card, actions);
            var tile = FeelDraw.Tile(k, "##blueprint.action." + action + card.Key, b.X, b.Y, b.Right, b.Bottom, false, why is not null, Clock());
            var item = tile.Item;
            bool cream = tile.Cream, clicked = tile.Clicked;
            // the first action is the one to take: a gold bar on its left, not the selected look
            if (i == 0 && why is null) ui.DrawRect(UiLayer.Window, tile.X0, tile.Y0, tile.X0 + k.U(FeelLook.BarUnits), tile.Y1, FeelLook.Gold);
            string plain = BlueprintBrowser.Label(action);
            var label = words.Action(i, plain, why is null ? plain : ShaperLocale.Get("panel.blueprints.unavailable", plain));
            float labelHeight = label.Lines.Count * k.LineHeight(GameTextStyle.UiControl, label.Size);
            var ink = cream ? UiToken.FocusInk : why is not null ? UiToken.Muted : action is BlueprintAction.Remove or BlueprintAction.Delete ? UiToken.Bad : UiToken.Ink;
            BlueprintTexts.Draw(k, label, tile.X0 + 10 * layout.Unit, tile.Y0 + (tile.Height - labelHeight) / 2, GameTextStyle.UiControl, ink);
            FeelDraw.TileFront(k, tile);
            if (item.Hovered || item.Focused) k.Tip(b.X, b.Bottom + k.U(2), why ?? plain, layout.Area.Right);
            if (item.Hovered) Hint(why ?? plain);
            if (clicked && why is null) RunBlueprintAction(action, card, actions);
        }
        if (placeable) DrawOnMark(ui, k, layout, card, actions);
        if (ground)
        {
            using var look = CardRows.Begin(ui, k);
            PanelLayout.MoveTo(k, layout.Fit.X, layout.Fit.Y);
            bool fit = siteFit;
            if (CardRows.Switch(ui, k, ChipLabel(ShaperLocale.Get("panel.blueprints.fit_ground"), "blueprint.fit"), ref fit)) SetBlueprintFit(fit);
            if (ui.LastItem.Hovered) Hint(ShaperLocale.Get("panel.blueprints.fit_ground_hint"));
            PanelLayout.MoveTo(k, layout.LineUp.X, layout.LineUp.Y);
            bool lineUp = session.LineUpPieces;
            if (CardRows.Switch(ui, k, ChipLabel(ShaperLocale.Get("panel.copy.line_up"), "blueprint.line_up"), ref lineUp)) SetLineUpPieces(lineUp);
            if (ui.LastItem.Hovered) Hint(ShaperLocale.Get("panel.copy.line_up_hint"));
        }
        if (!asks && words.From is { } from) BlueprintTexts.Draw(k, from, layout.Metadata.X, layout.Metadata.Y, GameTextStyle.UiSecondary, UiToken.Sub, layout.MetadataStep);
        if (!asks && words.Holds is { } holds) BlueprintTexts.Draw(k, holds, layout.Metadata.X, words.HoldsTop, GameTextStyle.UiSecondary, step: layout.MetadataStep);
        if (hasConflict)
        {
            var pendingConflict = blueprintConflict!;
            PanelLayout.For(ui, k).MoveTo(layout.Picture.X, layout.Picture.Y);
            PanelLayout.PlainRegion(ui, "##blueprint.conflict", layout.Picture.Width, Math.Max(1, layout.Picture.Height), () =>
            {
                using var look = CardRows.Begin(ui, k);
                CardRows.Note(ui, k, pendingConflict.Kind == BlueprintLocalMatchKind.LocallyEdited
                    ? ShaperLocale.Get("panel.blueprints.conflict_local_edited", card.Name)
                    : ShaperLocale.Get("panel.blueprints.conflict_remote_changed", card.Name));
                if (CardRows.Button(ui, k, ChipLabel(ShaperLocale.Get("panel.blueprints.conflict_use_local"), "blueprint.conflict.local")))
                    ResolveBlueprintConflict(BlueprintImportConflictMode.KeepLocal);
                if (CardRows.Button(ui, k, ChipLabel(ShaperLocale.Get("panel.blueprints.conflict_save_new"), "blueprint.conflict.new"), beside: true))
                    ResolveBlueprintConflict(BlueprintImportConflictMode.SaveAsNewCopy);
                string replaceLabel = pendingConflict.Kind == BlueprintLocalMatchKind.LocallyEdited
                    ? ShaperLocale.Get("panel.blueprints.conflict_replace")
                    : ShaperLocale.Get("panel.blueprints.conflict_update");
                if (CardRows.Button(ui, k, ChipLabel(replaceLabel, "blueprint.conflict.replace"), beside: true))
                    ResolveBlueprintConflict(BlueprintImportConflictMode.ReplaceExisting);
                if (CardRows.Button(ui, k, ChipLabel(ShaperLocale.Get("panel.blueprints.conflict_cancel"), "blueprint.conflict.cancel"), beside: true))
                    CancelBlueprintConflict();
            });
        }
        else if (blueprintConfirm is { } ask && ask.Key == card.Key)
        {
            // It never moves or covers the action toolbar; with small screens and large letters it needs all of this to show whole.
            float top = layout.Metadata.Y;
            PanelLayout.For(ui, k).MoveTo(layout.Picture.X, top);
            PanelLayout.PlainRegion(ui, "##blueprint.confirmation", layout.Picture.Width, Math.Max(1, layout.Picture.Bottom - top), () =>
            {
                using var look = CardRows.Begin(ui, k);
                CardRows.Note(ui, k, BlueprintQuestion(ask.Action, card));
                if (CardRows.Button(ui, k, ChipLabel(ShaperLocale.Get("panel.blueprints.yes"), "blueprint.confirm"))) ConfirmBlueprintAction();
                if (CardRows.Button(ui, k, ChipLabel(ShaperLocale.Get("panel.blueprints.no"), "blueprint.keep"), beside: true)) blueprintConfirm = null;
            });
        }
        else DrawBlueprintPicture(ui, k, card, layout.Picture, placeholderNote: true);
    }

    private string? BlueprintActionUnavailable(BlueprintAction action, BlueprintCard card, ISchematicPanelActions? actions) => action switch
    {
        BlueprintAction.Place when placeStep != PlaceStep.None || blueprintLoadId != 0 || pendingImportTask is not null || deletingBlueprints > 0 => ShaperLocale.Get("panel.blueprints.why.loading"),
        BlueprintAction.Place when card.IsUnavailable => ShaperLocale.Get("panel.blueprints.why.unavailable_crucible"),
        BlueprintAction.Place when !session.Connected => ShaperLocale.Get("panel.blueprints.why.offline"),
        BlueprintAction.Place when !session.Grant.CanUse || (session.Grant.Tabs & ShaperTabs.Clipboard) == 0 => ShaperLocale.Get("panel.blueprints.why.no_place"),
        BlueprintAction.Place when card.Source is BlueprintSource.ThisPc or BlueprintSource.Gallery && !session.Grant.Import => ShaperLocale.Get("panel.blueprints.why.no_import"),
        BlueprintAction.Place when card.Source is BlueprintSource.ServerCopy or BlueprintSource.ServerLibrary => null,
        BlueprintAction.Share when !session.Grant.Share => ShaperLocale.Get("panel.blueprints.why.no_share"),
        BlueprintAction.Share or BlueprintAction.DataPack when deletingBlueprints > 0 => ShaperLocale.Get("panel.blueprints.why.loading"),
        BlueprintAction.SaveToPc when pendingImportTask is not null => ShaperLocale.Get("panel.blueprints.why.loading"),
        BlueprintAction.SaveToPc when card.Source == BlueprintSource.Gallery && card.IsUnavailable => ShaperLocale.Get("panel.blueprints.why.unavailable_crucible"),
        BlueprintAction.SaveToPc when card.Source is BlueprintSource.ServerCopy or BlueprintSource.ServerLibrary && !session.Connected => ShaperLocale.Get("panel.blueprints.why.offline"),
        BlueprintAction.CopyCode when card.Code is not null => null,
        BlueprintAction.CopyCode => ShaperLocale.Get("panel.blueprints.why.no_code"),
        BlueprintAction.Delete when placeStep != PlaceStep.None || pendingImportTask is not null || deletingBlueprints > 0 => ShaperLocale.Get("panel.blueprints.why.loading"),
        // the share bridge would drop it with nothing to show for it (a gallery save has its own path); its file isn't deleted under it
        _ when !(action == BlueprintAction.SaveToPc && card.Code is not null) && BridgeBusy(actions) => ShaperLocale.Get("share.panel.wait"),
        BlueprintAction.DataPack when SchematicExportRequested is not null => null,
        BlueprintAction.Delete when card.Source == BlueprintSource.ServerCopy && !session.Connected => ShaperLocale.Get("panel.blueprints.why.offline"),
        BlueprintAction.Delete => null, // one on this PC needs no server
        BlueprintAction.Remove when !session.Grant.Admin => ShaperLocale.Get("errors.no_permission", BlueprintBrowser.Label(action)),
        BlueprintAction.AddToServerLibrary or BlueprintAction.Remove when !session.Connected => ShaperLocale.Get("panel.blueprints.why.offline"),
        BlueprintAction.AddToServerLibrary or BlueprintAction.Remove when actions is not SharePanelActions => ShaperLocale.Get("panel.blueprints.why.library_not_ready"),
        _ => actions?.Available == true ? null : ShaperLocale.Get("panel.blueprints.why.not_ready"),
    };

    private void DrawBlueprintPicture(UiDraw ui, UiKit k, BlueprintCard card, ShaperRect area, bool placeholderNote)
    {
        if (Math.Min(area.Width, area.Height) < k.U(12)) return; // it would only be a speck
        if (BlueprintPicture(card) is { } image)
        {
            var b = BlueprintCardLayout.FitPicture(area, image.Width, image.Height, k.Scale);
            PanelLayout.For(ui, k).MoveTo(b.X, b.Y); ui.Image(image, b.Width, b.Height);
        }
        else
        {
            float side = Math.Min(32, Math.Min(area.Width, area.Height));
            var b = new ShaperRect(area.X + (area.Width - side) / 2, area.Y, side, side);
            if (GlyphImage("blueprints", 255, 251, 236) is { } glyph)
            { b = BlueprintCardLayout.FitPicture(b, glyph.Width, glyph.Height, k.Scale); PanelLayout.For(ui, k).MoveTo(b.X, b.Y); ui.Image(glyph, b.Width, b.Height); }
            if (placeholderNote && area.Height >= side + k.U(40))
                k.Paragraph(area.X, b.Bottom + k.U(6), area.Width, ShaperLocale.Get("panel.blueprints.no_picture"), GameTextStyle.UiSecondary, Sz(k, 12), UiToken.Sub,
                    maxLines: Math.Max(2, k.LinesIn(area.Bottom - b.Bottom - k.U(6), GameTextStyle.UiSecondary, Sz(k, 12))));
        }
    }

    private void RunBlueprintAction(BlueprintAction action, BlueprintCard card, ISchematicPanelActions? actions, CellPos? mark = null)
    {
        if (BlueprintActionUnavailable(action, card, actions) is { } why) { blueprintStatus = why; return; }
        blueprintStatus = "";
        blueprintConfirm = null;
        blueprintConflict = null;
        // the file goes out as it is now: never under the name and picture of the one it replaced
        if (action is BlueprintAction.Place or BlueprintAction.Share or BlueprintAction.DataPack or BlueprintAction.Delete && card.Local is { } file && ChangedSinceRead(file))
        {
            ReadLibrary();
            string changed = ShaperLocale.Get("panel.blueprints.file_changed", card.Name);
            if (action == BlueprintAction.Place) PlaceFailed(changed); else blueprintStatus = changed;
            return;
        }
        var share = actions as SharePanelActions;
        switch (action)
        {
            case BlueprintAction.Place:
                placeName = card.Name; placeSize = card.Size; placeMark = mark;
                placeLoadsBefore = share?.LoadsDone ?? 0;
                if (card.Source == BlueprintSource.ThisPc && card.Local is { } local && actions is not null)
                { actions.Load(local); placeTask = share?.Completion ?? Task.CompletedTask; placeStep = PlaceStep.Loading; }
                else if (card.Source == BlueprintSource.Gallery && card.Code is { } code && actions is not null)
                {
                    if (share is not null)
                    {
                        var remote = blueprints.FindGalleryEntry(code);
                        var match = LocalMatchOf(remote);
                        if (match.Kind == BlueprintLocalMatchKind.SameVersion && match.Entry is { } existingLocal)
                        {
                            // Existing local copy of the exact same version: load directly without re-downloading or duplicating.
                            blueprintStatus = ShaperLocale.Get("panel.blueprints.reused_local_preview", card.Name);
                            actions.Load(existingLocal);
                            placeTask = share.Completion;
                            placeStep = PlaceStep.Loading;
                        }
                        else if (match.Kind is BlueprintLocalMatchKind.RemoteChanged or BlueprintLocalMatchKind.LocallyEdited && match.Entry is { } changedLocal)
                        {
                            blueprintConflict = new(card, remote, changedLocal, changedLocal.Path, match.FileInfo?.FileSha256,
                                match.Kind, ForPlace: true, PendingBytes: null, RemoteSha256: card.Sha256);
                            blueprintStatus = match.Kind == BlueprintLocalMatchKind.LocallyEdited
                                ? ShaperLocale.Get("panel.blueprints.conflict_local_edited", card.Name)
                                : ShaperLocale.Get("panel.blueprints.conflict_remote_changed", card.Name);
                        }
                        else
                        {
                            StartCrucibleImport(share, card, remote, code, forPlace: true, BlueprintImportConflictMode.Ask, prefetchedBytes: null);
                        }
                    }
                    else
                    {
                        actions.ImportCode(code); placeCode = code; placeTask = Task.CompletedTask; placeStep = PlaceStep.Importing;
                    }
                }
                else if (card.ServerName is { } name)
                {
                    blueprintLoadAt = Clock();
                    blueprintLoadId = session.Send("schem", new ShaperArgs().Set("action", "load").Set("name", name).Set("#0", "load").Set("#1", name));
                    if (blueprintLoadId == 0) PlaceFailed(ShaperLocale.Get("panel.messages.no_server"));
                }
                break;
            case BlueprintAction.Share when card.Local is { } mine: actions?.Share(mine); break;
            case BlueprintAction.DataPack when card.Local is { } packed:
                if (actions?.Available == true) actions.Export(packed); else SchematicExportRequested?.Invoke(packed);
                break;
            case BlueprintAction.SaveToPc:
                if (card.Code is { } galleryCode)
                {
                    if (share is not null)
                    {
                        var remote = blueprints.FindGalleryEntry(galleryCode);
                        var match = LocalMatchOf(remote);
                        if (match.Kind == BlueprintLocalMatchKind.SameVersion && match.Entry is not null)
                        {
                            blueprintStatus = ShaperLocale.Get("panel.blueprints.already_saved_local", card.Name);
                        }
                        else if (match.Kind is BlueprintLocalMatchKind.RemoteChanged or BlueprintLocalMatchKind.LocallyEdited && match.Entry is { } changedLocal)
                        {
                            blueprintConflict = new(card, remote, changedLocal, changedLocal.Path, match.FileInfo?.FileSha256,
                                match.Kind, ForPlace: false, PendingBytes: null, RemoteSha256: card.Sha256);
                            blueprintStatus = match.Kind == BlueprintLocalMatchKind.LocallyEdited
                                ? ShaperLocale.Get("panel.blueprints.conflict_local_edited", card.Name)
                                : ShaperLocale.Get("panel.blueprints.conflict_remote_changed", card.Name);
                        }
                        else
                        {
                            StartCrucibleImport(share, card, remote, galleryCode, forPlace: false, BlueprintImportConflictMode.Ask, prefetchedBytes: null);
                        }
                    }
                    else
                    {
                        actions?.ImportCode(galleryCode);
                    }
                }
                else if (card.ServerName is { } serverName) { share?.Pull(serverName, card.Source == BlueprintSource.ServerLibrary); refreshAfter = share?.Completion; }
                break;
            case BlueprintAction.AddToServerLibrary or BlueprintAction.Remove or BlueprintAction.Delete when card.ServerName is not null:
                blueprintConfirm = new(action, card.Key);
                break;
            case BlueprintAction.Delete when card.Local is not null:
                blueprintConfirm = new(action, card.Key, card.Local, card.Sha256);
                break;
            case BlueprintAction.CopyCode when card.Code is { } copied:
                _ = Kiln.Client.CopyToClipboard(copied);
                blueprintStatus = ShaperLocale.Get("panel.blueprints.copied", copied);
                break;
        }
    }

    /// <summary>The question on the card (what is taken away has no undo), or null.</summary>
    internal string? BlueprintAsks { get { lock (gate) return blueprintConfirm is { } ask && blueprints.Selected is { } card && card.Key == ask.Key ? BlueprintQuestion(ask.Action, card) : null; } }

    private static string BlueprintQuestion(BlueprintAction action, BlueprintCard card) => action switch
    {
        BlueprintAction.Delete when card.Source == BlueprintSource.ServerCopy => ShaperLocale.Get("panel.blueprints.confirm_delete_copy", card.Name),
        BlueprintAction.Delete => ShaperLocale.Get("panel.blueprints.confirm_delete", card.Name),
        BlueprintAction.Remove => ShaperLocale.Get("panel.blueprints.confirm_remove", card.Name),
        _ => ShaperLocale.Get("panel.blueprints.confirm_add", card.Name),
    };

    /// <summary>"Yes, do it" under the question on the card. What can't be done now keeps the question.</summary>
    internal void ConfirmBlueprintAction()
    {
        lock (gate)
        {
            if (blueprintConfirm is not { } ask || blueprints.Selected is not { } card || card.Key != ask.Key) return;
            if (ask.Action == BlueprintAction.Remove && !session.Grant.Admin) { blueprintConfirm = null; return; }
            var actions = ActiveSchematicActions;
            if (BlueprintActionUnavailable(ask.Action, card, actions) is { } why) { blueprintStatus = why; return; }
            blueprintConfirm = null;
            if (ask.Action == BlueprintAction.Delete)
            {
                if (ask.File is { } file) DeleteOwnBlueprint(file, card.Name, ask.Sha256);
                else if (card is { Source: BlueprintSource.ServerCopy, ServerName: { } copy })
                    DeleteServerCopies(new ShaperArgs().Set("name", copy), card.Name);
                return;
            }
            (actions as SharePanelActions)?.ChangeServerLibrary(ask.Action == BlueprintAction.Remove ? "delete" : "save", card.ServerName!, confirm: true);
            refreshAfter = (actions as SharePanelActions)?.Completion;
        }
    }

    /// <summary>Asks the server to drop copies of this player's: one by name, or those of a file just deleted on this PC.
    /// <paramref name="name"/>: the copy the player deletes, for the answer; null says nothing.</summary>
    private void DeleteServerCopies(ShaperArgs which, string? name)
    {
        uint id = session.Connected ? session.Send("share.transfer", which.Set("action", Share.ShareTransferOperation.ForgetAction)) : 0;
        if (id != 0) copyDeletes[id] = name;
        else if (name is not null) blueprintStatus = ShaperLocale.Get("panel.blueprints.not_deleted_copy", name);
    }

    private bool ReadCopyDeleted(uint id, bool ok, int gone)
    {
        if (id == 0 || !copyDeletes.Remove(id, out string? name)) return false;
        if (name is not null) blueprintStatus = ok ? ShaperLocale.Get("panel.blueprints.deleted_copy", name) : ShaperLocale.Get("panel.blueprints.not_deleted_copy", name);
        if (ok && (gone > 0 || name is not null))
        {
            copyRows.Clear(); copyListOffset = 0; copyListId = 0; // an answer still on its way lists it
            AskServerList(false);
        }
        return true;
    }

    /// <summary>Deletes a blueprint's file on this PC and the note of where it came from; then the folder is read again. A worker's
    /// job. A file that isn't the one on the card any more stays. The copy the server made of it when it was saved or placed goes
    /// too: it would stay in the list as if nothing was deleted. What is in the hand stays.</summary>
    private void DeleteOwnBlueprint(SchematicLibraryEntry file, string name, string? expectedSha256)
    {
        deletingBlueprints++;
        _ = LibraryWork(() =>
        {
            string said = ShaperLocale.Get("panel.blueprints.not_deleted", name);
            bool forceRead = false;
            string? gone = null; // the deleted file's hash
            try
            {
                bool exists = PathExists(file.Path);
                bool metaChanged = exists && ChangedSinceRead(file);
                bool hashChanged = exists && !metaChanged && HashChanged(file.Path, expectedSha256);
                if (metaChanged || hashChanged)
                {
                    if (hashChanged) { localBlueprintIndex.Invalidate(file.Path); forceRead = true; }
                    said = ShaperLocale.Get("panel.blueprints.file_changed", name);
                }
                else
                {
                    string? hash = expectedSha256 is { Length: 64 } ? expectedSha256 : exists ? BlueprintProvenance.TryHashFile(file.Path) : null;
                    File.Delete(file.Path);
                    gone = hash;
                    localBlueprintIndex.Invalidate(file.Path);
                    // left behind, it would tell where the next blueprint of this name came from; the blueprint itself is gone all the same
                    try
                    {
                        string sidecar = BlueprintProvenance.SidecarPath(file.Path);
                        if (File.Exists(sidecar) && (File.GetAttributes(sidecar) & FileAttributes.ReparsePoint) == 0)
                            File.Delete(sidecar);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                    said = ShaperLocale.Get("panel.blueprints.deleted", name);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { said = ShaperLocale.Get("panel.blueprints.not_deleted", name); }
            finally
            {
                bool force = forceRead;
                incoming.Enqueue(() =>
                {
                    deletingBlueprints = Math.Max(0, deletingBlueprints - 1);
                    blueprintStatus = said;
                    ReadLibrary(force);
                    if (gone is null) return;
                    if (blueprintJustSaved == Path.GetFileNameWithoutExtension(file.Path)) blueprintJustSaved = null; // its name is free again
                    DeleteServerCopies(new ShaperArgs().Set("sha256", gone).Set("length", file.FileLength), null);
                });
            }
        });
    }

    private static bool PathExists(string path) => File.Exists(path) || new FileInfo(path).LinkTarget is not null;

    private static bool HashChanged(string path, string? expectedSha256) =>
        expectedSha256 is { Length: 64 } && BlueprintProvenance.TryHashFile(path) is { } actual &&
        !string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase);

    /// <summary>A file of this PC that was replaced, edited or deleted since the library was read. No file is opened.</summary>
    private static bool ChangedSinceRead(SchematicLibraryEntry entry)
    {
        var file = new FileInfo(entry.Path);
        if (file.LinkTarget is not null) return true;
        return file.Exists ? (file.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length != entry.FileLength || file.LastWriteTimeUtc != entry.ModifiedUtc
            : Path.GetDirectoryName(entry.Path) is { Length: > 0 } folder && Directory.Exists(folder);
    }

    /// <summary>This PC's copy of a Crucible blueprint, from what the last read of the library found. No file is hashed here (a
    /// click, on the render thread) unless it changed since; the import reads them all again before it writes anything.</summary>
    private BlueprintLocalMatch LocalMatchOf(ShareGalleryEntry? remote) => remote is null
        ? new(BlueprintLocalMatchKind.None, null, null)
        : localBlueprintIndex.Match(remote, blueprints.LocalFilesFor(remote.Code, remote.Sha256));

    private UiImage? BlueprintPicture(BlueprintCard card) => card switch
    {
        { Local: { } e } => Picture("pc:" + e.Path + e.ModifiedUtc.Ticks, e.ThumbnailPng),
        { Code: { } code, IsUnavailable: false } when galleryPng.TryGetValue(code, out var png)
            => Picture("code:" + code + ":" + (galleryPngMeta.TryGetValue(code, out var meta) ? meta.PicHash : ""), png),
        { Source: BlueprintSource.Gallery, IsUnavailable: false, LocalMatch: BlueprintLocalMatchKind.SameVersion, LocalMatchPath: { } matchPath }
            when library?.Entries.FirstOrDefault(e => string.Equals(e.Path, matchPath, StringComparison.Ordinal)) is { ThumbnailPng: { } localPng } matched
            => Picture("pc:" + matched.Path + matched.ModifiedUtc.Ticks, localPng),
        { ThumbnailPng: { } png } => Picture("server:" + card.Key + ":" + card.PictureKey, png),
        _ => null,
    };
}
