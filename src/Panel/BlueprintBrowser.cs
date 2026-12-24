using KilnShaper.Core.Schematics;
using KilnShaper.Protocol;
using KilnShaper.Share;

namespace KilnShaper.Panel;

public enum BlueprintSource { ThisPc, ServerCopy, ServerLibrary, Gallery }
public enum BlueprintTab { All, Mine, ThisServer, Gallery }
public enum BlueprintAction { Place, Share, DataPack, SaveToPc, AddToServerLibrary, Remove, CopyCode, Delete }

/// <summary>A row of the server library (share.library list) or of your server copies (share.transfer pull list).</summary>
public sealed record BlueprintServerRow(string Name, string Author, long Bytes, long SavedMs);

/// <summary>One card of the Blueprints view, whatever its source.</summary>
public sealed record BlueprintCard(string Key, BlueprintSource Source, string Name, string Author, string Size, string Props,
    IReadOnlyList<string> Tags, long Newest)
{
    public SchematicLibraryEntry? Local { get; init; }
    public string? Code { get; init; }
    public string? ServerName { get; init; }
    public byte[]? ThumbnailPng { get; init; }
    public string PictureKey { get; init; } = "";
    public string? AuthorId { get; init; }
    public bool? HasTerrain { get; init; }
    public string? CrucibleState { get; init; }
    public string? Sha256 { get; init; }
    public DateTimeOffset? UpdatedUtc { get; init; }
    public BlueprintLocalMatchKind LocalMatch { get; init; }
    public string? LocalMatchPath { get; init; }
    public bool IsLocallyEdited { get; init; }
    public bool HasPublicAttribution => !string.IsNullOrWhiteSpace(Author) &&
        !string.Equals(Author.Trim(), "Anonymous", StringComparison.OrdinalIgnoreCase);
    public bool IsUnavailable => ShareGalleryClient.IsUnavailableState(CrucibleState);
    public string TerrainText => BlueprintBrowser.TerrainText(HasTerrain);
    public string Badge => Source switch
    {
        BlueprintSource.ThisPc => ShaperLocale.Get("panel.blueprints.source.pc"),
        BlueprintSource.ServerCopy => ShaperLocale.Get("panel.blueprints.source.server_copy"),
        BlueprintSource.ServerLibrary => ShaperLocale.Get("panel.blueprints.source.server_library"),
        _ => ShaperLocale.Get("panel.blueprints.source.crucible"),
    };
}

/// <summary>Blueprints (the old "Schematics" tab and the gallery's four-way picker): one list with All · Mine · This server ·
/// Gallery tabs and one search. Mine is this PC's library plus your copies kept on the server; This server is the
/// server library (M10b); Gallery is the online gallery (M9), which answers the search itself. Client data only.</summary>
public sealed class BlueprintBrowser
{
    public const int PageSize = 6, MaxSearch = 100;
    private IReadOnlyList<BlueprintCard> local = [], copies = [], library = [], gallery = [];
    private IReadOnlyList<SchematicLibraryEntry> localEntries = [];
    // what each local file holds, in the same order, and every hash and code among them: most Crucible entries match none
    private BlueprintLocalFileInfo?[] localFiles = [];
    private readonly HashSet<string> localHashes = new(StringComparer.OrdinalIgnoreCase), localCodes = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<ShareGalleryEntry> galleryEntries = [];
    private ShareGalleryEntry? lookupEntry;
    private BlueprintCard? lookupCard;
    private int page;
    private string? selected;
    private readonly Dictionary<string, (SchematicSize Size, int? Props, byte[]? Png, string Key, bool? HasTerrain)> previews = [];
    private readonly Queue<string> previewOrder = new();
    internal const int PreviewsMax = 192;

    // The list under the tabs, its page and the tabs' counts, kept until something changes: a frame of the card asks for them a
    // dozen times.
    private IReadOnlyList<BlueprintCard>? items, pageItems;
    private int pageItemsOf = -1;
    private readonly int[] counts = [-1, -1, -1, -1];
    private void Changed() { items = pageItems = null; pageItemsOf = -1; Array.Fill(counts, -1); }

    /// <summary>How often a local file was looked at on disk for the list (tests: once per file and refresh, not once per
    /// Crucible entry).</summary>
    internal int FileChecks { get; private set; }

    public void ClearPreviews() { previews.Clear(); previewOrder.Clear(); Changed(); }
    public void SetPreview(string key, SchematicSize size, int props, byte[]? png) => SetPreview(key, size, (int?)props, png, null);
    public string? SetPreview(string key, SchematicSize size, int props, byte[]? png, bool? hasTerrain) => SetPreview(key, size, (int?)props, png, hasTerrain);
    /// <summary>What the server told about one of its blueprints. The oldest makes room for it: answers that one's key, so its
    /// picture can be asked for again when it is shown.</summary>
    public string? SetPreview(string key, SchematicSize size, int? props, byte[]? png, bool? hasTerrain)
    {
        if (size.X <= 0 || size.Y <= 0 || size.Z <= 0 || (long)size.X * size.Y > long.MaxValue / 2 / size.Z)
            throw new ArgumentException("Invalid blueprint dimensions.");
        string? dropped = null;
        if (!previews.ContainsKey(key))
        {
            if (previews.Count >= PreviewsMax) previews.Remove(dropped = previewOrder.Dequeue());
            previewOrder.Enqueue(key);
        }
        previews[key] = (size, props, png, png is null ? "" : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(png)), hasTerrain);
        Changed();
        return dropped;
    }
    private BlueprintCard WithPreview(BlueprintCard card) => previews.TryGetValue(card.Key, out var p)
        ? card with { Size = SizeText(p.Size), Props = p.Props is { } count ? PropsText(count) : card.Props, ThumbnailPng = p.Png, PictureKey = p.Key, HasTerrain = p.HasTerrain ?? card.HasTerrain }
        : card;
    private BlueprintTab tab;
    public BlueprintTab Tab { get => tab; set { if (tab != value) { tab = value; Changed(); } } }
    public string Search { get; private set; } = "";
    public string? TagFilter { get; private set; }
    public string? BuilderFilter { get; private set; }
    public string? BuilderIdFilter { get; private set; }
    public bool HasMoreGallery { get; private set; }
    public BlueprintCard? LookupCard => lookupCard;
    public ShareGalleryEntry? LookupEntry => lookupEntry;

    /// <summary>True when the term changed (trimmed, at most <see cref="MaxSearch"/> characters).</summary>
    public bool SetSearch(string text)
    {
        var term = (text ?? "").Trim();
        if (term.Length > MaxSearch) term = term[..MaxSearch];
        if (term == Search) return false;
        Search = term; page = 0;
        lookupEntry = null; lookupCard = null;
        Changed();
        return true;
    }

    /// <summary>Filters by one allowed Crucible tag (null clears the tag filter). True when changed.</summary>
    public bool SetTagFilter(string? tag)
    {
        string? normalized = string.IsNullOrWhiteSpace(tag) ? null : tag.Trim().ToLowerInvariant();
        if (normalized is not null && !ShareGalleryClient.AllowedTags.Contains(normalized)) return false;
        if (string.Equals(normalized, TagFilter, StringComparison.Ordinal)) return false;
        TagFilter = normalized; page = 0;
        lookupEntry = null; lookupCard = null;
        Changed();
        return true;
    }

    /// <summary>Filters by a public builder name (and optional Crucible author id). Anonymous or empty clears it.</summary>
    public bool SetBuilderFilter(string? builder, string? builderId = null)
    {
        string? normalized = string.IsNullOrWhiteSpace(builder) ? null : builder.Trim();
        if (normalized is not null && string.Equals(normalized, "Anonymous", StringComparison.OrdinalIgnoreCase))
            normalized = null;
        if (normalized is not null && normalized.Length > MaxSearch) normalized = normalized[..MaxSearch];
        string? normalizedId = normalized is null || string.IsNullOrWhiteSpace(builderId) ? null : builderId.Trim();
        if (normalizedId is not null && normalizedId.Length > MaxSearch) normalizedId = normalizedId[..MaxSearch];
        if (string.Equals(normalized, BuilderFilter, StringComparison.Ordinal) &&
            string.Equals(normalizedId, BuilderIdFilter, StringComparison.Ordinal)) return false;
        BuilderFilter = normalized;
        BuilderIdFilter = normalizedId;
        lookupEntry = null; lookupCard = null;
        page = 0;
        Changed();
        return true;
    }

    /// <summary>Clears search text, tag filter, builder filter and pinned direct lookup.</summary>
    public bool ClearFilters()
    {
        bool changed = Search.Length > 0 || TagFilter is not null || BuilderFilter is not null || BuilderIdFilter is not null || lookupCard is not null;
        Search = "";
        TagFilter = null;
        BuilderFilter = null;
        BuilderIdFilter = null;
        lookupEntry = null;
        lookupCard = null;
        page = 0;
        Changed();
        return changed;
    }

    /// <summary>Search text sent to Crucible's ?q= parameter, combining free-text search and active builder navigation.</summary>
    public string EffectiveGalleryQuery
    {
        get
        {
            if (BuilderFilter is null) return Search;
            if (Search.Length == 0) return BuilderFilter;
            if (Search.Contains(BuilderFilter, StringComparison.OrdinalIgnoreCase)) return Search;
            string combined = Search + " " + BuilderFilter;
            return combined.Length > MaxSearch ? combined[..MaxSearch] : combined;
        }
    }

    public void SetLocal(IEnumerable<SchematicLibraryEntry> entries) => SetLocal(entries, null);

    public void SetLocal(IEnumerable<SchematicLibraryEntry> entries, BlueprintLocalIndex? index) => SetLocal(entries, index, null);

    /// <summary><paramref name="files"/>: what a worker already read of the files (by path). A file it doesn't have is read here.</summary>
    internal void SetLocal(IEnumerable<SchematicLibraryEntry> entries, BlueprintLocalIndex? index,
        IReadOnlyDictionary<string, BlueprintLocalFileInfo?>? files)
    {
        localEntries = entries.ToArray();
        localFiles = new BlueprintLocalFileInfo?[localEntries.Count];
        localHashes.Clear(); localCodes.Clear();
        for (int i = 0; i < localFiles.Length; i++)
        {
            var e = localEntries[i];
            if (files is not null && files.TryGetValue(e.Path, out var known)) localFiles[i] = known;
            else if (index is not null) { localFiles[i] = index.Inspect(e); FileChecks++; }
            if (localFiles[i] is not { } file) continue;
            localHashes.Add(file.FileSha256);
            localCodes.Add(Path.GetFileNameWithoutExtension(e.Path));
            if (file.Provenance?.Code is { Length: > 0 } from) localCodes.Add(from);
        }
        local = localEntries.Select((e, i) =>
        {
            var info = localFiles[i];
            string author = !string.IsNullOrWhiteSpace(e.Author) ? e.Author : info?.Provenance?.Author ?? "";
            string? code = info?.SourceCode;
            if (code is null && ShareGalleryClient.TryCode(Path.GetFileNameWithoutExtension(e.Path), out var fileCode))
                code = fileCode;
            return new BlueprintCard("pc:" + e.Path, BlueprintSource.ThisPc,
                Shown(e.Name) is { Length: > 0 } name ? name : Shown(Path.GetFileNameWithoutExtension(e.Path)), Shown(author),
                SizeText(e.Size), PropsText(e.PropCount), e.Tags, e.ModifiedUtc.Ticks)
            {
                Local = e,
                ThumbnailPng = e.ThumbnailPng,
                Code = code,
                AuthorId = info?.Provenance?.AuthorId,
                HasTerrain = info?.HasTerrain,
                Sha256 = info?.FileSha256,
                UpdatedUtc = info?.Provenance?.UpdatedUtc,
                IsLocallyEdited = info?.IsLocallyEdited ?? false,
            };
        }).OrderByDescending(c => c.Newest).ToArray();
        if (index is not null) RefreshGalleryMatches(index);
        Changed();
    }

    /// <summary>The local files that can be a copy of the Crucible blueprint <paramref name="code"/>: those with its hash or its
    /// code, in the library's order. The index decides which one is; it need not look at any other file.</summary>
    internal IReadOnlyList<SchematicLibraryEntry> LocalFilesFor(string code, string? sha256)
    {
        if (!localCodes.Contains(code) && (sha256 is null || !localHashes.Contains(sha256))) return [];
        var found = new List<SchematicLibraryEntry>();
        for (int i = 0; i < localFiles.Length; i++)
            if (localFiles[i] is { } file && (string.Equals(file.FileSha256, sha256, StringComparison.OrdinalIgnoreCase)
                || string.Equals(file.Provenance?.Code, code, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetFileNameWithoutExtension(localEntries[i].Path), code, StringComparison.OrdinalIgnoreCase)))
                found.Add(localEntries[i]);
        return found;
    }

    public void SetServer(bool serverLibrary, IEnumerable<BlueprintServerRow> rows)
    {
        var source = serverLibrary ? BlueprintSource.ServerLibrary : BlueprintSource.ServerCopy;
        var cards = rows.Select(r => new BlueprintCard((serverLibrary ? "lib:" : "copy:") + r.Name, source, Shown(r.Name.Replace('_', ' ')), Shown(r.Author),
            ShaperLocale.Get("panel.blueprints.size_unknown"), "", [], r.SavedMs) { ServerName = r.Name }).OrderByDescending(c => c.Newest).ToArray();
        if (serverLibrary) library = cards; else copies = cards;
        Changed();
    }

    /// <summary>The most letters shown of a name or a builder that came with a file or from a server.</summary>
    internal const int ShownMax = 160;

    /// <summary>A name or builder as the panels show it. A file's header sets no limit and allows line breaks, and every letter of
    /// a name is measured to lay it out: a damaged or malicious file could freeze the panel or push it past the screen.</summary>
    internal static string Shown(string text)
    {
        bool cut = text.Length > ShownMax;
        if (!cut && !text.Any(char.IsControl)) return text;
        string kept = cut ? text[..(char.IsHighSurrogate(text[ShownMax - 2]) ? ShownMax - 2 : ShownMax - 1)] : text;
        kept = string.Concat(kept.Select(c => char.IsControl(c) ? ' ' : c)).Trim();
        return cut ? kept + "…" : kept;
    }

    public void SetGallery(IEnumerable<ShareGalleryEntry> entries) => SetGallery(entries, false, null);

    public void SetGallery(IEnumerable<ShareGalleryEntry> entries, bool hasMore, BlueprintLocalIndex? index = null)
    {
        galleryEntries = entries.ToArray();
        HasMoreGallery = hasMore;
        gallery = galleryEntries.Select(e => BuildGalleryCard(e, index)).ToArray();
        if (lookupEntry is not null && index is not null) lookupCard = BuildGalleryCard(lookupEntry, index);
        Changed();
    }

    /// <summary>Pins or clears a direct Crucible code lookup result so unlisted or paged entries inspect immediately.</summary>
    public void SetLookup(ShareGalleryEntry? entry, BlueprintLocalIndex? index = null)
    {
        lookupEntry = entry;
        lookupCard = entry is null ? null : BuildGalleryCard(entry, index);
        Changed();
    }

    public ShareGalleryEntry? FindGalleryEntry(string code)
    {
        if (lookupEntry is not null && string.Equals(lookupEntry.Code, code, StringComparison.OrdinalIgnoreCase))
            return lookupEntry;
        return galleryEntries.FirstOrDefault(e => string.Equals(e.Code, code, StringComparison.OrdinalIgnoreCase));
    }

    private void RefreshGalleryMatches(BlueprintLocalIndex index)
    {
        if (galleryEntries.Count > 0) gallery = galleryEntries.Select(e => BuildGalleryCard(e, index)).ToArray();
        if (lookupEntry is not null) lookupCard = BuildGalleryCard(lookupEntry, index);
    }

    private BlueprintCard BuildGalleryCard(ShareGalleryEntry entry, BlueprintLocalIndex? index)
    {
        var copies = index is null ? [] : LocalFilesFor(entry.Code, entry.Sha256);
        FileChecks += copies.Count;
        var match = copies.Count > 0 ? index!.Match(entry, copies) : new BlueprintLocalMatch(BlueprintLocalMatchKind.None, null, null);
        bool? hasTerrain = entry.HasTerrain ?? (match.Kind == BlueprintLocalMatchKind.SameVersion ? match.FileInfo?.HasTerrain : null);
        string? crucibleState = entry.State
            ?? (string.Equals(entry.Visibility, "link", StringComparison.Ordinal) || ShareGalleryClient.IsUnavailableState(entry.Visibility)
                ? entry.Visibility : null);
        return new BlueprintCard("code:" + entry.Code, BlueprintSource.Gallery,
            entry.Name, entry.Author, SizeText(entry.Size), PropsText(entry.PropCount), entry.Tags, 0)
        {
            Code = entry.Code,
            AuthorId = entry.AuthorId,
            HasTerrain = hasTerrain,
            CrucibleState = crucibleState,
            Sha256 = entry.Sha256,
            UpdatedUtc = entry.Updated,
            LocalMatch = match.Kind,
            LocalMatchPath = match.Entry?.Path,
            IsLocallyEdited = match.Kind == BlueprintLocalMatchKind.LocallyEdited,
        };
    }

    public static string SizeText(SchematicSize size) => ShaperLocale.Get("panel.blueprints.size", size.X, size.Y, size.Z);
    public static string TerrainText(bool? hasTerrain) => hasTerrain switch
    {
        true => ShaperLocale.Get("panel.blueprints.terrain_yes"),
        false => ShaperLocale.Get("panel.blueprints.terrain_no"),
        null => ShaperLocale.Get("panel.blueprints.terrain_unknown"),
    };
    public static string AttributionText(BlueprintCard card) => !string.IsNullOrWhiteSpace(card.Author)
        ? ShaperLocale.Get("panel.blueprints.by", card.Badge, card.Author.Trim())
        : ShaperLocale.Get("panel.blueprints.author_unknown", card.Badge);
    public static string PropsDisplay(BlueprintCard card) => card.Props.Length > 0
        ? card.Props
        : ShaperLocale.Get("panel.blueprints.props_unknown");
    public static string? LocalStatusText(BlueprintCard card) => card.Source switch
    {
        BlueprintSource.Gallery => card.LocalMatch switch
        {
            BlueprintLocalMatchKind.SameVersion or BlueprintLocalMatchKind.SameCodeUnverified => ShaperLocale.Get("panel.blueprints.local_same_version"),
            BlueprintLocalMatchKind.RemoteChanged => ShaperLocale.Get("panel.blueprints.local_remote_changed"),
            BlueprintLocalMatchKind.LocallyEdited => ShaperLocale.Get("panel.blueprints.local_edited"),
            _ => null,
        },
        BlueprintSource.ThisPc when card.IsLocallyEdited => ShaperLocale.Get("panel.blueprints.local_edited"),
        BlueprintSource.ThisPc when card.Code is { Length: > 0 } code => ShaperLocale.Get("panel.blueprints.local_from_code", code),
        _ => null,
    };
    /// <summary>A Crucible tag in the player's language; a tag of a player's own file that Crucible doesn't have stays as it is.</summary>
    public static string TagText(string tag) => ShareGalleryClient.AllowedTags.Contains(tag)
        ? ShaperLocale.Get("panel.blueprints.tag_names." + tag) : Shown(tag); // text-keys: panel.blueprints.tag_names.*
    private static string PropsText(int props) => props switch { <= 0 => ShaperLocale.Get("panel.blueprints.props_none"), 1 => ShaperLocale.Get("panel.blueprints.props_one"), _ => ShaperLocale.Get("panel.blueprints.props", props) };

    private bool Matches(BlueprintCard c)
    {
        if (lookupCard is not null && c.Key == lookupCard.Key) return true;
        if (TagFilter is not null && !c.Tags.Contains(TagFilter, StringComparer.OrdinalIgnoreCase)) return false;
        if (BuilderFilter is not null)
        {
            bool builderMatch = BuilderIdFilter is not null
                ? (c.Source == BlueprintSource.Gallery
                    ? string.Equals(c.AuthorId, BuilderIdFilter, StringComparison.Ordinal)
                    : (!string.IsNullOrEmpty(c.AuthorId)
                        ? string.Equals(c.AuthorId, BuilderIdFilter, StringComparison.Ordinal)
                        : string.Equals(c.Author.Trim(), BuilderFilter, StringComparison.OrdinalIgnoreCase)))
                : string.Equals(c.Author.Trim(), BuilderFilter, StringComparison.OrdinalIgnoreCase);
            if (!builderMatch) return false;
        }
        if (Search.Length == 0 || c.Source == BlueprintSource.Gallery) return true;
        if (c.Name.Contains(Search, StringComparison.CurrentCultureIgnoreCase) ||
            c.Author.Contains(Search, StringComparison.CurrentCultureIgnoreCase) ||
            c.Tags.Any(t => t.Contains(Search, StringComparison.CurrentCultureIgnoreCase)))
            return true;
        if (c.Code is { Length: > 0 } code)
        {
            if (code.Contains(Search, StringComparison.OrdinalIgnoreCase)) return true;
            if (ShareGalleryClient.TryCode(Search, out var canonical) && string.Equals(code, canonical, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private IEnumerable<BlueprintCard> GalleryWithLookup()
    {
        if (lookupCard is null) return gallery;
        return new[] { lookupCard }.Concat(gallery.Where(c => c.Key != lookupCard.Key));
    }

    private IEnumerable<BlueprintCard> Of(BlueprintTab tab) => tab switch
    {
        BlueprintTab.Mine => local.Concat(copies),
        BlueprintTab.ThisServer => library,
        BlueprintTab.Gallery => GalleryWithLookup(),
        _ => local.Concat(copies).Concat(library).Concat(GalleryWithLookup()),
    };

    public IReadOnlyList<BlueprintCard> Items => items ??= Of(Tab).Where(Matches).Select(WithPreview).ToArray();
    public int Count(BlueprintTab tab) => counts[(int)tab] >= 0 ? counts[(int)tab] : counts[(int)tab] = Of(tab).Count(Matches);
    /// <summary>Everything the server library is known to hold, whatever the search and filters.</summary>
    internal int ServerLibraryCount => library.Count;
    /// <summary>side-panel: the player's own blueprints (this PC and their server copies), whatever the card's tab and search.</summary>
    public IReadOnlyList<BlueprintCard> Mine => Of(BlueprintTab.Mine).Select(WithPreview).ToArray();
    public int PageCount => Math.Max(1, (Items.Count + PageSize - 1) / PageSize);
    public int Page { get => Math.Clamp(page, 0, PageCount - 1); set => page = Math.Clamp(value, 0, PageCount - 1); }
    public IReadOnlyList<BlueprintCard> PageItems
    {
        get
        {
            int shown = Page;
            if (pageItems is null || pageItemsOf != shown) { pageItems = Items.Skip(shown * PageSize).Take(PageSize).ToArray(); pageItemsOf = shown; }
            return pageItems;
        }
    }
    public BlueprintCard? Selected => selected is null ? null : Items.FirstOrDefault(c => c.Key == selected);
    public void Select(string? key) => selected = key;

    /// <summary>True when the server grant allows placing this blueprint (connected, CanUse, Clipboard tab for paste,
    /// Import for local PC/Crucible blueprints, and not unavailable on Crucible).</summary>
    public static bool CanPlace(BlueprintCard card, ShaperGrant grant, bool connected) =>
        connected && grant.CanUse && (grant.Tabs & ShaperTabs.Clipboard) != 0 &&
        !card.IsUnavailable &&
        (card.Source is not (BlueprintSource.ThisPc or BlueprintSource.Gallery) || grant.Import);

    /// <summary>The detail pane's buttons: Place it first, then what the source allows (UX.md §8).</summary>
    public static IReadOnlyList<BlueprintAction> Actions(BlueprintCard card, ShaperGrant grant) => card.Source switch
    {
        BlueprintSource.ThisPc => grant.Share
            ? [BlueprintAction.Place, BlueprintAction.Share, BlueprintAction.DataPack, BlueprintAction.Delete]
            : [BlueprintAction.Place, BlueprintAction.DataPack, BlueprintAction.Delete],
        BlueprintSource.ServerCopy => [BlueprintAction.Place, BlueprintAction.SaveToPc, BlueprintAction.AddToServerLibrary, BlueprintAction.Delete],
        BlueprintSource.ServerLibrary => grant.Admin ? [BlueprintAction.Place, BlueprintAction.SaveToPc, BlueprintAction.Remove] : [BlueprintAction.Place, BlueprintAction.SaveToPc],
        _ => [BlueprintAction.Place, BlueprintAction.SaveToPc, BlueprintAction.CopyCode],
    };

    public static string Label(BlueprintAction action) => action switch
    {
        BlueprintAction.Place => ShaperLocale.Get("panel.blueprints.actions.place"),
        BlueprintAction.Share => ShaperLocale.Get("panel.blueprints.actions.share"),
        BlueprintAction.DataPack => ShaperLocale.Get("panel.blueprints.actions.data_pack"),
        BlueprintAction.SaveToPc => ShaperLocale.Get("panel.blueprints.actions.save_to_pc"),
        BlueprintAction.AddToServerLibrary => ShaperLocale.Get("panel.blueprints.actions.add_to_library"),
        BlueprintAction.Remove => ShaperLocale.Get("panel.blueprints.actions.remove"),
        BlueprintAction.Delete => ShaperLocale.Get("panel.blueprints.actions.delete"),
        _ => ShaperLocale.Get("panel.blueprints.actions.copy_code"),
    };
}
