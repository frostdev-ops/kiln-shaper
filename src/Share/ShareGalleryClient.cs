using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using KilnShaper.Core.Schematics;

namespace KilnShaper.Share;

/// <summary>Client-only launcher bridge. Never put this credential on Shaper's channel or in a schematic.</summary>
public interface IShareSessionProvider
{
    ValueTask<string?> GetSessionAsync(CancellationToken cancel);
}
public sealed class UnavailableShareSessionProvider : IShareSessionProvider
{
    public ValueTask<string?> GetSessionAsync(CancellationToken cancel) => ValueTask.FromResult<string?>(null);
}
/// <summary>A sharing step that didn't work, in plain words. Status and Error are Crucible's answer, when there was one.</summary>
public sealed class ShareGalleryException(string message, HttpStatusCode? status = null, string? error = null) : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;
    public string? Error { get; } = error;
}
/// <summary>A share Crucible made. Anonymous: shared without a sign-in (link only, removable with its owner key).</summary>
public sealed record ShareReceipt(string Code, string Message, bool Anonymous = false);
public sealed record ShareGalleryEntry(string Code, string Name, string Author, SchematicSize Size, int PropCount,
    IReadOnlyList<string> Tags, long Downloads, string? State = null)
{
    /// <summary>Public Crucible author identifier when exposed by the service (null for anonymous or older responses).</summary>
    public string? AuthorId { get; init; }
    /// <summary>Lowercase 64-character SHA-256 of the blueprint file when Crucible includes it in metadata.</summary>
    public string? Sha256 { get; init; }
    /// <summary>Whether the blueprint includes terrain cells when Crucible reports it (null when unreported).</summary>
    public bool? HasTerrain { get; init; }
    /// <summary>Visibility reported by Crucible ("public", "link", "hidden", "removed"), when present.</summary>
    public string? Visibility { get; init; }
    /// <summary>Last update timestamp reported by Crucible, when present.</summary>
    public DateTimeOffset? Updated { get; init; }
    /// <summary>Creation timestamp reported by Crucible, when present.</summary>
    public DateTimeOffset? Created { get; init; }
    /// <summary>Expiry timestamp reported by Crucible on link/owner views, when present.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
    /// <summary>True when Crucible marks this entry under moderation review.</summary>
    public bool UnderReview { get; init; }
    /// <summary>File byte size reported by Crucible, when present.</summary>
    public long? Bytes { get; init; }
    /// <summary>True when Crucible exposes a public, non-anonymous builder name suitable for builder navigation.</summary>
    public bool HasPublicAttribution => !string.IsNullOrWhiteSpace(Author) &&
        !string.Equals(Author.Trim(), "Anonymous", StringComparison.OrdinalIgnoreCase);
}
public sealed record ShareGalleryPage(IReadOnlyList<ShareGalleryEntry> Items, int? NextOffset, IReadOnlyList<string> Tags)
{
    /// <summary>Zero-based item offset of this page (0, 24, 48, ...).</summary>
    public int Offset { get; init; }
    /// <summary>Total matching items when Crucible reports a count (null when unreported).</summary>
    public int? Total { get; init; }
}

/// <summary>Blueprints on Crucible (Crucible's Blueprints API at <see cref="Api"/>): fixed origin, bounded, timed. The
/// caller queues it off the game thread. Public reads never use auth. URLs in Crucible's answers are ignored; every
/// route is built from a checked code. Signed in (a relay session) a share belongs to the account; signed out it is a
/// link-only share with an owner key kept in <see cref="IShareOwnerKeys"/>.</summary>
public sealed class ShareGalleryClient(HttpClient http, IShareSessionProvider? sessions = null, IShareOwnerKeys? keys = null)
{
    public const string Origin = "https://frostdev.io";
    public const string Api = Origin + "/kiln/crucible/api/v1/blueprints";
    public const string AnonymousApi = Origin + "/kiln/crucible/api/v1/anonymous/blueprints";
    /// <summary>Blueprints on Crucible's website; <see cref="SharePage"/> is where a signed-in player lists a build for everyone.</summary>
    public const string BlueprintsPage = Origin + "/kiln/crucible/blueprints";
    public const string SharePage = BlueprintsPage + "#share";
    /// <summary>Results a list page holds, and the last page Crucible serves.</summary>
    public const int PageSize = 24, LastPage = 50;
    public static readonly string[] AllowedTags = ["house", "castle", "tower", "village", "garden", "bridge", "dungeon", "decoration", "terrain", "other"];
    private readonly IShareOwnerKeys owners = keys ?? new MemoryShareOwnerKeys();
    /// <summary>How long a read may take (an upload gets <see cref="UploadTimeout"/>).</summary>
    public TimeSpan ReadTimeout { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>How long an upload of this many bytes may take: two minutes at least, else room for about 50 KB/s.</summary>
    public static TimeSpan UploadTimeout(int bytes) => TimeSpan.FromSeconds(Math.Max(120, bytes / 50_000.0));
    /// <summary>This game's signed-out shares (newest first): each can be removed with its kept key.</summary>
    public IReadOnlyList<ShareOwnerKey> SavedShares => owners.All.Where(k => k.Code is not null).Reverse().ToArray();

    /// <summary>Reads a Crucible code the way Crucible does: any case, spaces and dashes anywhere, ASCII only, so no
    /// look-alike letter stands in for one. Gives the canonical KS-XXXX-XXXX.</summary>
    public static bool TryCode(string? text, out string canonical)
    {
        canonical = "";
        if (text is null || text.Length > 40 || !System.Text.Ascii.IsValid(text)) return false;
        string compact = string.Concat(text.Where(c => !char.IsWhiteSpace(c) && c != '-'));
        // Crucible never puts 0 or 1 in a code (nor I, L, O, U, which the shared parser already refuses)
        return compact.Length == 10 && !compact.AsSpan(2).ContainsAny('0', '1') && SchematicShareCodes.TryNormalize(compact, out canonical);
    }
    public static string Code(string text) => TryCode(text, out var code) ? code : throw new InvalidDataException(ShaperLocale.Get("share.crucible.not_a_code"));
    /// <summary>A blueprint's page on Crucible.</summary>
    public static string PageOf(string code) => BlueprintsPage + "/" + Code(code);
    /// <summary>Who can open one of your shares, in plain words (null when Crucible didn't say).</summary>
    public static string? StateText(string? state) => state switch
    {
        "public" => ShaperLocale.Get("share.crucible.state.public"),
        "link" => ShaperLocale.Get("share.crucible.state.link"),
        "hidden" => ShaperLocale.Get("share.crucible.state.hidden"),
        "removed" => ShaperLocale.Get("share.crucible.state.removed"),
        "expired" => ShaperLocale.Get("share.crucible.state.expired"),
        _ => null,
    };
    /// <summary>True when Crucible marks an entry unavailable for download or thumbnail fetches.</summary>
    public static bool IsUnavailableState(string? state) => state is "hidden" or "removed" or "expired";

    public async ValueTask<bool> CanShareAsync(CancellationToken cancel) => await Session(cancel).ConfigureAwait(false) is not null;
    private async ValueTask<string?> Session(CancellationToken cancel)
    {
        string? key = await (sessions ?? new UnavailableShareSessionProvider()).GetSessionAsync(cancel).ConfigureAwait(false);
        if (key is not null && (key.Length != 43 || key.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_')))
            throw new ShareGalleryException(ShaperLocale.Get("share.crucible.sign_in_again"));
        return key;
    }
    public async Task<byte[]> FetchAsync(string code, CancellationToken cancel)
    {
        byte[] bytes = await ReadAsync(HttpMethod.Get, Api + "/" + Code(code) + "/file", null, null, ShareFiles.MaxFileBytes, cancel).ConfigureAwait(false);
        ShareFiles.ValidateOrdinary(bytes, out _); return bytes;
    }
    public async Task<byte[]> ThumbnailAsync(string code, CancellationToken cancel)
    {
        byte[] bytes = await ReadAsync(HttpMethod.Get, Api + "/" + Code(code) + "/thumbnail", null, null, 512 << 10, cancel).ConfigureAwait(false);
        SharePng.Validate(bytes); return bytes;
    }

    /// <summary>Shares a build on Crucible. Its Crucible code works at once for anyone who has it; it is not listed for
    /// everyone (that is a choice on its Crucible page, for a signed-in account).</summary>
    public async Task<ShareReceipt> ShareAsync(byte[] bytes, string name, IReadOnlyList<string> tags, byte[] thumbnail, CancellationToken cancel)
    {
        // Crucible keeps ordinary blueprints: one saved with site settings is shared without them.
        bytes = ShareFiles.Ordinary(bytes); ShareFiles.ValidateOrdinary(bytes, out _);
        if (name.Trim().Length is < 1 or > 100 || tags.Count > 8 || tags.Any(t => !AllowedTags.Contains(t))) throw new InvalidDataException(ShaperLocale.Get("share.crucible.name_and_tags"));
        if (thumbnail.Length > 512 << 10) throw new InvalidDataException(ShaperLocale.Get("share.crucible.picture_too_large"));
        var body = JsonSerializer.SerializeToUtf8Bytes(new { name = name.Trim(), description = "", tags, file = Convert.ToBase64String(bytes), thumbnail = Convert.ToBase64String(thumbnail) });
        string? session = await Session(cancel).ConfigureAwait(false);
        var time = UploadTimeout(body.Length);
        if (session is not null)
        {
            string code = ReadCode(await ReadAsync(HttpMethod.Post, Api, body, new("Bearer", session), 512 << 10, cancel, time).ConfigureAwait(false));
            return new(code, ShaperLocale.Get("share.crucible.shared_signed_in"));
        }
        string key;
        try { key = owners.Begin(name.Trim()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { throw new ShareGalleryException(ShaperLocale.Get("share.crucible.key_not_saved")); }
        string made;
        try { made = ReadCode(await ReadAsync(HttpMethod.Post, AnonymousApi, body, new("CrucibleOwner", key), 512 << 10, cancel, time).ConfigureAwait(false)); }
        catch (ShareGalleryException e) when (NoShareMade(e))
        {
            // Crucible said no before making anything: no share to keep a key for. A failed cleanup never hides its answer.
            try { owners.Forget(key); } catch (Exception f) when (f is IOException or UnauthorizedAccessException) { }
            throw;
        }
        string words = ShaperLocale.Get("share.crucible.shared_anonymous");
        try { owners.Bind(key, made); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { return new(made, words + " " + ShaperLocale.Get("share.crucible.key_lost"), Anonymous: true); }
        return new(made, words, Anonymous: true);
    }
    /// <summary>True when Crucible's answer means it made no share: a 4xx, or its own 503 "unavailable". A 502, 504 or
    /// other 5xx, a timeout or a lost connection may have come after Crucible made it, so its key stays.</summary>
    private static bool NoShareMade(ShareGalleryException e) =>
        e.Status is { } s && ((int)s is >= 400 and < 500 || s == HttpStatusCode.ServiceUnavailable && e.Error == "unavailable");

    /// <summary>Removes a share from Crucible: one this game shared without a sign-in (its owner key), or one of the
    /// signed-in account's. Its code stops working; copies people saved keep working for them. False when it was
    /// already gone (its kept key is forgotten then too).</summary>
    public async Task<bool> RemoveAsync(string code, CancellationToken cancel)
    {
        code = Code(code);
        string? key = owners.KeyFor(code);
        string? session = key is null ? await Session(cancel).ConfigureAwait(false) : null;
        if (key is null && session is null)
            throw new ShareGalleryException(ShaperLocale.Get("share.crucible.only_this_game"));
        bool removed = true;
        try
        {
            await ReadAsync(HttpMethod.Delete, key is null ? Api + "/" + code : AnonymousApi + "/" + code, null,
                key is null ? new("Bearer", session) : new("CrucibleOwner", key), 64 << 10, cancel).ConfigureAwait(false);
        }
        catch (ShareGalleryException e) when (e.Status is HttpStatusCode.NotFound or HttpStatusCode.Gone) { removed = false; }
        if (key is not null)
        {
            try { owners.Forget(key); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // listed again; removing it again forgets it
        }
        return removed;
    }

    /// <summary>Looks up one blueprint on Crucible by its canonical code (listed or link-only). Public read: no auth sent.</summary>
    public async Task<ShareGalleryEntry> LookupAsync(string code, CancellationToken cancel)
    {
        string canonical = Code(code);
        byte[] bytes = await ReadAsync(HttpMethod.Get, Api + "/" + canonical, null, null, 256 << 10, cancel).ConfigureAwait(false);
        return ParseSingle(bytes, canonical);
    }
    /// <summary>Listed blueprints, newest first, <see cref="PageSize"/> at a time (offset = a page start).</summary>
    public async Task<ShareGalleryPage> BrowseAsync(string search, string? tag, int offset, CancellationToken cancel)
    {
        if (search.Length > 200 || offset < 0 || offset % PageSize != 0 || offset / PageSize >= LastPage || tag is not null && !AllowedTags.Contains(tag))
            throw new InvalidDataException(ShaperLocale.Get("share.crucible.tag_or_search"));
        int page = offset / PageSize + 1;
        string query = "?q=" + Uri.EscapeDataString(search) + "&sort=new&page=" + page + (tag is null ? "" : "&tags=" + tag);
        return ParsePage(await ReadAsync(HttpMethod.Get, Api + query, null, null, 512 << 10, cancel).ConfigureAwait(false), PageSize, page);
    }
    /// <summary>The signed-in account's shares (newest 100, all states).</summary>
    public async Task<ShareGalleryPage> OwnAsync(CancellationToken cancel)
    {
        string key = await Session(cancel).ConfigureAwait(false) ?? throw new ShareGalleryException(ShaperLocale.Get("share.crucible.sign_in_to_see"));
        return ParsePage(await ReadAsync(HttpMethod.Get, Api + "/me", null, new("Bearer", key), 512 << 10, cancel).ConfigureAwait(false), 100, null);
    }
    private static string ReadCode(byte[] response)
    {
        try
        {
            using var json = JsonDocument.Parse(response);
            if (json.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException(ShaperLocale.Get("share.crucible.bad_response"));
            return Code(Text(json.RootElement.GetProperty("blueprint").GetProperty("code"), 20));
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
        {
            throw new InvalidDataException(ShaperLocale.Get("share.crucible.bad_response"), e);
        }
    }
    private static ShareGalleryEntry ParseSingle(byte[] bytes, string expectedCode)
    {
        try
        {
            using var json = JsonDocument.Parse(bytes);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException(ShaperLocale.Get("share.crucible.bad_response"));
            var target = root.TryGetProperty("blueprint", out var wrapped) ? wrapped : root;
            var entry = ParseEntry(target);
            if (!string.Equals(entry.Code, expectedCode, StringComparison.Ordinal))
                throw new InvalidDataException(ShaperLocale.Get("share.crucible.bad_response"));
            return entry;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
        {
            throw new InvalidDataException(ShaperLocale.Get("share.crucible.bad_response"), e);
        }
    }
    private static ShareGalleryPage ParsePage(byte[] bytes, int max, int? page)
    {
        try
        {
            using var json = JsonDocument.Parse(bytes);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException(ShaperLocale.Get("share.crucible.bad_response"));
            if (root.TryGetProperty("page", out var pageEl) && pageEl.ValueKind != JsonValueKind.Null)
            {
                if (pageEl.ValueKind != JsonValueKind.Number || !pageEl.TryGetInt32(out int respPage) || respPage < 1)
                    throw new InvalidDataException(ShaperLocale.Get("share.crucible.bad_response"));
                if (page is { } expectedPage && respPage != expectedPage)
                    throw new InvalidDataException(ShaperLocale.Get("share.crucible.bad_response"));
            }
            var items = root.GetProperty("blueprints");
            if (items.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException(ShaperLocale.Get("share.crucible.bad_response"));
            if (items.GetArrayLength() > max) throw new InvalidDataException(ShaperLocale.Get("share.crucible.too_many"));
            var rows = new List<ShareGalleryEntry>();
            foreach (var item in items.EnumerateArray()) rows.Add(ParseEntry(item));
            bool hasMore = false;
            if (root.TryGetProperty("more", out var more) && more.ValueKind != JsonValueKind.Null)
            {
                if (more.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new InvalidDataException(ShaperLocale.Get("share.crucible.bad_response"));
                hasMore = more.ValueKind == JsonValueKind.True;
            }
            int? next = page is { } p && p < LastPage && hasMore ? p * PageSize : null;
            string[] tags = [];
            if (root.TryGetProperty("tags", out var t) && t.ValueKind != JsonValueKind.Null)
            {
                if (t.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException(ShaperLocale.Get("share.crucible.bad_response"));
                tags = t.EnumerateArray().Take(10).Select(v => Text(v, 40)).Where(AllowedTags.Contains).ToArray();
            }
            int? total = null;
            if (root.TryGetProperty("total", out var totalEl) && totalEl.ValueKind != JsonValueKind.Null)
            {
                if (totalEl.ValueKind != JsonValueKind.Number || !totalEl.TryGetInt32(out int totalValue) || totalValue < 0)
                    throw new InvalidDataException(ShaperLocale.Get("share.crucible.bad_response"));
                total = totalValue;
            }
            return new(rows, next, tags) { Offset = page is { } current ? (current - 1) * PageSize : 0, Total = total };
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
        {
            throw new InvalidDataException(ShaperLocale.Get("share.crucible.bad_response"), e);
        }
    }
    private static ShareGalleryEntry ParseEntry(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException(ShaperLocale.Get("share.crucible.bad_response"));
        var size = item.GetProperty("size");
        if (size.ValueKind != JsonValueKind.Array || size.GetArrayLength() != 3)
            throw new InvalidDataException(ShaperLocale.Get("share.crucible.bad_size"));
        var dimensions = new SchematicSize(size[0].GetInt32(), size[1].GetInt32(), size[2].GetInt32());
        int props = item.GetProperty("propCount").GetInt32();
        // s8-1218: no size cap, only a well-formed size (positive axes, a count whose two-byte cells fit a long, as a file's
        // header must) and object count.
        if (dimensions.X <= 0 || dimensions.Y <= 0 || dimensions.Z <= 0 || (long)dimensions.X * dimensions.Y > long.MaxValue / 2 / dimensions.Z || props < 0)
            throw new InvalidDataException(ShaperLocale.Get("share.crucible.bad_size"));
        string authorName = "";
        string? authorId = null;
        if (item.TryGetProperty("author", out var authorEl) && authorEl.ValueKind != JsonValueKind.Null)
        {
            if (authorEl.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException(ShaperLocale.Get("share.crucible.bad_response"));
            if (authorEl.TryGetProperty("name", out var authorNameEl) && authorNameEl.ValueKind != JsonValueKind.Null)
                authorName = Text(authorNameEl, 100);
            if (authorEl.TryGetProperty("id", out var authorIdEl) && authorIdEl.ValueKind != JsonValueKind.Null)
            {
                string rawId = Text(authorIdEl, 100);
                if (rawId.Length > 0) authorId = rawId;
            }
        }
        string[] tags = [];
        if (item.TryGetProperty("tags", out var tagsEl) && tagsEl.ValueKind != JsonValueKind.Null)
        {
            if (tagsEl.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException(ShaperLocale.Get("share.crucible.bad_response"));
            tags = tagsEl.EnumerateArray().Take(8).Select(t => Text(t, 40)).ToArray();
        }
        long downloads = 0;
        if (item.TryGetProperty("downloads", out var downloadsEl) && downloadsEl.ValueKind != JsonValueKind.Null)
            downloads = Math.Max(0, downloadsEl.GetInt64());
        string? state = OptionalText(item, "state", 20);
        string? visibility = OptionalText(item, "visibility", 20);
        bool? underReview = OptionalBool(item, "underReview");
        if (state is null)
        {
            if (underReview == true) state = "hidden";
            else if (IsUnavailableState(visibility)) state = visibility;
        }
        string? sha256 = OptionalSha256(item, "sha256");
        bool? hasTerrain = OptionalBool(item, "hasTerrain") ?? OptionalBool(item, "terrain");
        if (item.TryGetProperty("cells", out var cellsEl) && cellsEl.ValueKind != JsonValueKind.Null)
        {
            if (cellsEl.ValueKind != JsonValueKind.Number || !cellsEl.TryGetInt64(out long rawCells) || rawCells < 0)
                throw new InvalidDataException(ShaperLocale.Get("share.crucible.bad_response"));
        }
        long? byteLength = null;
        if (item.TryGetProperty("bytes", out var bytesEl) && bytesEl.ValueKind != JsonValueKind.Null)
        {
            if (bytesEl.ValueKind != JsonValueKind.Number || !bytesEl.TryGetInt64(out long rawBytes) || rawBytes < 0)
                throw new InvalidDataException(ShaperLocale.Get("share.crucible.bad_response"));
            byteLength = rawBytes;
        }
        DateTimeOffset? updated = OptionalDate(item, "updated");
        DateTimeOffset? created = OptionalDate(item, "created");
        DateTimeOffset? expiresAt = OptionalDate(item, "expiresAt");
        return new(Code(Text(item.GetProperty("code"), 20)), Text(item.GetProperty("name"), 100), authorName, dimensions, props, tags, downloads, state)
        {
            AuthorId = authorId,
            Sha256 = sha256,
            HasTerrain = hasTerrain,
            Visibility = visibility,
            Updated = updated,
            Created = created,
            ExpiresAt = expiresAt,
            UnderReview = underReview == true,
            Bytes = byteLength,
        };
    }
    private static DateTimeOffset? OptionalDate(JsonElement obj, string name)
    {
        if (OptionalText(obj, name, 64) is not { Length: > 0 } text) return null;
        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
            throw new InvalidDataException(ShaperLocale.Get("share.crucible.bad_response"));
        return parsed;
    }
    private static string? OptionalText(JsonElement obj, string name, int max)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null) return null;
        return Text(el, max);
    }
    private static string? OptionalSha256(JsonElement obj, string name)
    {
        if (OptionalText(obj, name, 64) is not { Length: > 0 } raw) return null;
        if (raw.Length != 64 || raw.Any(c => !char.IsAsciiHexDigit(c)))
            throw new InvalidDataException(ShaperLocale.Get("share.crucible.bad_response"));
        return raw.ToLowerInvariant();
    }
    private static bool? OptionalBool(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null) return null;
        if (el.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException(ShaperLocale.Get("share.crucible.bad_response"));
        return el.ValueKind == JsonValueKind.True;
    }
    private static string Text(JsonElement element, int max)
    {
        if (element.ValueKind != JsonValueKind.String) throw new InvalidDataException(ShaperLocale.Get("share.crucible.bad_text"));
        string text = element.GetString() ?? "";
        if (text.Length > max || text.Any(char.IsControl)) throw new InvalidDataException(ShaperLocale.Get("share.crucible.bad_text"));
        return text;
    }
    private async Task<byte[]> ReadAsync(HttpMethod method, string url, byte[]? body, AuthenticationHeaderValue? auth, int max, CancellationToken cancel, TimeSpan? time = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel); timeout.CancelAfter(time ?? ReadTimeout);
        using var request = new HttpRequestMessage(method, url);
        if (auth is not null) request.Headers.Authorization = auth;
        if (body is not null) { request.Content = new ByteArrayContent(body); request.Content.Headers.ContentType = new("application/json"); }
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var (said, error) = await SaidAsync(response, timeout.Token).ConfigureAwait(false);
                throw new ShareGalleryException(Known(error) ?? said ?? Plain(response.StatusCode), response.StatusCode, error);
            }
            if (response.Content.Headers.ContentLength > max) throw new InvalidDataException(ShaperLocale.Get("share.crucible.too_large"));
            return await BoundedAsync(response, max, timeout.Token).ConfigureAwait(false) ?? throw new InvalidDataException(ShaperLocale.Get("share.crucible.too_large"));
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        { throw new ShareGalleryException(ShaperLocale.Get("share.crucible.too_slow")); }
        catch (HttpRequestException)
        { throw new ShareGalleryException(ShaperLocale.Get("share.crucible.unreachable")); }
    }
    private static async Task<byte[]?> BoundedAsync(HttpResponseMessage response, int max, CancellationToken cancel)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        using var output = new MemoryStream(); byte[] buffer = new byte[8192]; int got;
        while ((got = await stream.ReadAsync(buffer, cancel).ConfigureAwait(false)) > 0)
        {
            if (output.Length + got > max) return null;
            output.Write(buffer, 0, got);
        }
        return output.ToArray();
    }
    /// <summary>Crucible's own words for an error ({ error, message }) when they are short plain text, and its error id.</summary>
    private static async Task<(string? Message, string? Error)> SaidAsync(HttpResponseMessage response, CancellationToken cancel)
    {
        try
        {
            if (await BoundedAsync(response, 16 << 10, cancel).ConfigureAwait(false) is not { Length: > 0 } bytes) return (null, null);
            using var json = JsonDocument.Parse(bytes);
            if (json.RootElement.ValueKind != JsonValueKind.Object) return (null, null);
            string? error = json.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String && e.GetString() is { Length: <= 40 } id ? id : null;
            string? message = json.RootElement.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String
                && m.GetString() is { Length: > 0 and <= 300 } text && !text.Any(char.IsControl) ? text : null;
            return (message, error);
        }
        catch (Exception e) when (e is JsonException or IOException or HttpRequestException) { return (null, null); }
    }
    /// <summary>Crucible's newer refusals, in this game's words (its own text may talk about the website).</summary>
    private static string? Known(string? error) => error switch
    {
        "under-review" => ShaperLocale.Get("share.crucible.under_review"),
        "quota" => ShaperLocale.Get("share.crucible.quota"),
        "slow-down" => ShaperLocale.Get("share.crucible.slow_down"),
        "expired" => ShaperLocale.Get("share.crucible.expired"),
        _ => null,
    };
    private static string Plain(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Conflict => Known("under-review")!,
        HttpStatusCode.NotFound => ShaperLocale.Get("share.crucible.not_found"),
        HttpStatusCode.Gone => ShaperLocale.Get("share.crucible.gone"),
        HttpStatusCode.Unauthorized => ShaperLocale.Get("share.crucible.sign_in_again"),
        HttpStatusCode.Forbidden => ShaperLocale.Get("share.crucible.forbidden"),
        HttpStatusCode.RequestEntityTooLarge => ShaperLocale.Get("share.crucible.too_big"),
        HttpStatusCode.UnprocessableEntity => ShaperLocale.Get("share.crucible.unreadable"),
        HttpStatusCode.UnavailableForLegalReasons => ShaperLocale.Get("share.crucible.refused"),
        HttpStatusCode.TooManyRequests => ShaperLocale.Get("share.crucible.too_many_requests"),
        HttpStatusCode.ServiceUnavailable => ShaperLocale.Get("share.crucible.busy"),
        _ => ShaperLocale.Get("share.crucible.failed"),
    };
}
