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
    IReadOnlyList<string> Tags, long Downloads, string? State = null);
public sealed record ShareGalleryPage(IReadOnlyList<ShareGalleryEntry> Items, int? NextOffset, IReadOnlyList<string> Tags);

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
    public static string Code(string text) => TryCode(text, out var code) ? code : throw new InvalidDataException("That isn't a Crucible code. Crucible codes look like KS-7H2K-9M3P.");
    /// <summary>A blueprint's page on Crucible.</summary>
    public static string PageOf(string code) => BlueprintsPage + "/" + Code(code);
    /// <summary>Who can open one of your shares, in plain words (null when Crucible didn't say).</summary>
    public static string? StateText(string? state) => state switch
    {
        "public" => "Listed on Crucible",
        "link" => "Only people with the code",
        "hidden" => "Hidden while the Kiln team looks at reports",
        "removed" => "Taken down by the Kiln team",
        _ => null,
    };

    public async ValueTask<bool> CanShareAsync(CancellationToken cancel) => await Session(cancel).ConfigureAwait(false) is not null;
    private async ValueTask<string?> Session(CancellationToken cancel)
    {
        string? key = await (sessions ?? new UnavailableShareSessionProvider()).GetSessionAsync(cancel).ConfigureAwait(false);
        if (key is not null && (key.Length != 43 || key.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_')))
            throw new ShareGalleryException("Sign in again in the Kiln Launcher.");
        return key;
    }
    public async Task<byte[]> FetchAsync(string code, CancellationToken cancel)
    {
        byte[] bytes = await ReadAsync(HttpMethod.Get, Api + "/" + Code(code) + "/file", null, null, ShareFiles.MaxFileBytes, cancel).ConfigureAwait(false);
        ShareFiles.Validate(bytes); return bytes;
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
        ShareFiles.Validate(bytes);
        if (name.Trim().Length is < 1 or > 100 || tags.Count > 8 || tags.Any(t => !AllowedTags.Contains(t))) throw new InvalidDataException("Choose a short name and up to eight blueprint tags.");
        if (thumbnail.Length > 512 << 10) throw new InvalidDataException("The blueprint picture is too large.");
        var body = JsonSerializer.SerializeToUtf8Bytes(new { name = name.Trim(), description = "", tags, file = Convert.ToBase64String(bytes), thumbnail = Convert.ToBase64String(thumbnail) });
        string? session = await Session(cancel).ConfigureAwait(false);
        var time = UploadTimeout(body.Length);
        if (session is not null)
        {
            string code = ReadCode(await ReadAsync(HttpMethod.Post, Api, body, new("Bearer", session), 512 << 10, cancel, time).ConfigureAwait(false));
            return new(code, "Shared on Crucible. Anyone with this Crucible code can open it. To show it to everyone, open its Crucible page and choose List it for everyone.");
        }
        string key;
        try { key = owners.Begin(name.Trim()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { throw new ShareGalleryException("The remove key couldn't be saved, so nothing was shared. Check that Kiln's settings folder can be written."); }
        string made;
        try { made = ReadCode(await ReadAsync(HttpMethod.Post, AnonymousApi, body, new("CrucibleOwner", key), 512 << 10, cancel, time).ConfigureAwait(false)); }
        catch (ShareGalleryException e) when (NoShareMade(e))
        {
            // Crucible said no before making anything: no share to keep a key for. A failed cleanup never hides its answer.
            try { owners.Forget(key); } catch (Exception f) when (f is IOException or UnauthorizedAccessException) { }
            throw;
        }
        const string Words = "Shared on Crucible. Anyone with this Crucible code can open it. It isn't listed for everyone: to list it, sign in on Crucible's Blueprints page and share the file there.";
        try { owners.Bind(key, made); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { return new(made, Words + " The remove key couldn't be saved, so it can't be removed from this game.", Anonymous: true); }
        return new(made, Words, Anonymous: true);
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
            throw new ShareGalleryException("Only the game that shared it can remove it here. If you shared it while signed in, remove it on its Crucible page.");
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

    /// <summary>Listed blueprints, newest first, <see cref="PageSize"/> at a time (offset = a page start).</summary>
    public async Task<ShareGalleryPage> BrowseAsync(string search, string? tag, int offset, CancellationToken cancel)
    {
        if (search.Length > 200 || offset < 0 || offset % PageSize != 0 || offset / PageSize >= LastPage || tag is not null && !AllowedTags.Contains(tag))
            throw new InvalidDataException("Choose a blueprint tag or a shorter search.");
        int page = offset / PageSize + 1;
        string query = "?q=" + Uri.EscapeDataString(search) + "&sort=new&page=" + page + (tag is null ? "" : "&tags=" + tag);
        return ParsePage(await ReadAsync(HttpMethod.Get, Api + query, null, null, 512 << 10, cancel).ConfigureAwait(false), PageSize, page);
    }
    /// <summary>The signed-in account's shares (newest 100, all states).</summary>
    public async Task<ShareGalleryPage> OwnAsync(CancellationToken cancel)
    {
        string key = await Session(cancel).ConfigureAwait(false) ?? throw new ShareGalleryException("Sign in in the Kiln Launcher to see what you shared.");
        return ParsePage(await ReadAsync(HttpMethod.Get, Api + "/me", null, new("Bearer", key), 512 << 10, cancel).ConfigureAwait(false), 100, null);
    }
    private static string ReadCode(byte[] response)
    {
        using var json = JsonDocument.Parse(response);
        return Code(Text(json.RootElement.GetProperty("blueprint").GetProperty("code"), 20));
    }
    private static ShareGalleryPage ParsePage(byte[] bytes, int max, int? page)
    {
        using var json = JsonDocument.Parse(bytes); var root = json.RootElement; var items = root.GetProperty("blueprints");
        if (items.GetArrayLength() > max) throw new InvalidDataException("Crucible sent too many blueprints.");
        var rows = new List<ShareGalleryEntry>();
        foreach (var item in items.EnumerateArray())
        {
            var size = item.GetProperty("size");
            if (size.GetArrayLength() != 3) throw new InvalidDataException("Crucible sent an invalid blueprint size.");
            var dimensions = new SchematicSize(size[0].GetInt32(), size[1].GetInt32(), size[2].GetInt32());
            int props = item.GetProperty("propCount").GetInt32();
            // s8-1218: no size cap, only a well-formed size (positive axes, a count whose two-byte cells fit a long, as a file's
            // header must) and object count.
            if (dimensions.X <= 0 || dimensions.Y <= 0 || dimensions.Z <= 0 || (long)dimensions.X * dimensions.Y > long.MaxValue / 2 / dimensions.Z || props < 0)
                throw new InvalidDataException("Crucible sent an invalid blueprint size.");
            rows.Add(new(Code(Text(item.GetProperty("code"), 20)), Text(item.GetProperty("name"), 100), Text(item.GetProperty("author").GetProperty("name"), 100),
                dimensions, props, item.GetProperty("tags").EnumerateArray().Take(8).Select(t => Text(t, 40)).ToArray(),
                Math.Max(0, item.GetProperty("downloads").GetInt64()), item.TryGetProperty("state", out var state) ? Text(state, 20) : null));
        }
        int? next = page is { } p && p < LastPage && root.TryGetProperty("more", out var more) && more.ValueKind == JsonValueKind.True ? p * PageSize : null;
        var tags = root.TryGetProperty("tags", out var t) ? t.EnumerateArray().Take(10).Select(v => Text(v, 40)).Where(AllowedTags.Contains).ToArray() : [];
        return new(rows, next, tags);
    }
    private static string Text(JsonElement element, int max)
    {
        string text = element.GetString() ?? "";
        if (text.Length > max || text.Any(char.IsControl)) throw new InvalidDataException("Crucible sent invalid text.");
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
            if (response.Content.Headers.ContentLength > max) throw new InvalidDataException("The blueprint from Crucible is too large.");
            return await BoundedAsync(response, max, timeout.Token).ConfigureAwait(false) ?? throw new InvalidDataException("The blueprint from Crucible is too large.");
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        { throw new ShareGalleryException("Crucible took too long to answer. Check your connection and try again."); }
        catch (HttpRequestException)
        { throw new ShareGalleryException("Crucible can't be reached. Check your connection and try again."); }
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
        "under-review" => "It can't be listed for everyone while the Kiln team looks at reports about it.",
        "quota" => "Your Crucible space is full (20 GB). Remove builds you no longer share to make room.",
        "slow-down" => "Crucible is busy taking other builds. Try again in a minute.",
        _ => null,
    };
    private static string Plain(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Conflict => Known("under-review")!,
        HttpStatusCode.NotFound => "No blueprint has this Crucible code. Check the code; a blueprint can also be hidden while the Kiln team looks at reports.",
        HttpStatusCode.Gone => "This blueprint was removed from Crucible.",
        HttpStatusCode.Unauthorized => "Sign in again in the Kiln Launcher.",
        HttpStatusCode.Forbidden => "This account can't share on Crucible right now.",
        HttpStatusCode.RequestEntityTooLarge => "This blueprint is too big to share on Crucible (8 MB at most).",
        HttpStatusCode.UnprocessableEntity => "Crucible could not read this blueprint.",
        HttpStatusCode.UnavailableForLegalReasons => "Crucible doesn't take this blueprint.",
        HttpStatusCode.TooManyRequests => "Too many requests to Crucible. Wait a little, then try again.",
        HttpStatusCode.ServiceUnavailable => "Crucible is busy or down. Try again in a few minutes.",
        _ => "Crucible could not do that right now. Try again later.",
    };
}
