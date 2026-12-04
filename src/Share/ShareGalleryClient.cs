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
public sealed class ShareGalleryException(string message) : Exception(message);
public sealed record ShareReceipt(string Code, string Message);
public sealed record ShareGalleryEntry(string Code, string Name, string Author, SchematicSize Size, int PropCount,
    IReadOnlyList<string> Tags, long Downloads, string? State = null);
public sealed record ShareGalleryPage(IReadOnlyList<ShareGalleryEntry> Items, int? NextOffset, IReadOnlyList<string> Tags);

/// <summary>Fixed-origin, bounded, timed gallery API. Caller queues it off the game thread. Public reads never use auth.
/// Endpoint URLs in remote JSON are deliberately ignored; every route is built from a validated opaque code.</summary>
public sealed class ShareGalleryClient(HttpClient http, IShareSessionProvider? sessions = null)
{
    public const string Api = "https://frostdev.io/kiln/crucible/api/v1/schematics";
    public const string UploadPage = "https://frostdev.io/kiln/crucible/schematics";
    public static readonly string[] AllowedTags = ["house", "castle", "tower", "village", "garden", "bridge", "dungeon", "decoration", "terrain", "other"];
    public static string Code(string text) => SchematicShareCodes.TryNormalize(text, out var code) ? code : throw new InvalidDataException("Use a blueprint code like KS-7H2K-9M3P.");
    public async ValueTask<bool> CanShareAsync(CancellationToken cancel) => await Session(cancel).ConfigureAwait(false) is not null;
    private async ValueTask<string?> Session(CancellationToken cancel)
    {
        string? key = await (sessions ?? new UnavailableShareSessionProvider()).GetSessionAsync(cancel).ConfigureAwait(false);
        if (key is not null && (key.Length != 43 || key.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_')))
            throw new ShareGalleryException("Sign in again in the Kiln launcher.");
        return key;
    }
    public async Task<byte[]> FetchAsync(string code, CancellationToken cancel)
    {
        byte[] bytes = await ReadAsync(HttpMethod.Get, "/" + Code(code) + "/file", null, null, ShareFiles.MaxFileBytes, cancel).ConfigureAwait(false);
        ShareFiles.Validate(bytes); return bytes;
    }
    public async Task<byte[]> ThumbnailAsync(string code, CancellationToken cancel)
    {
        byte[] bytes = await ReadAsync(HttpMethod.Get, "/" + Code(code) + "/thumbnail", null, null, 512 << 10, cancel).ConfigureAwait(false);
        SharePng.Validate(bytes); return bytes;
    }
    public async Task<ShareReceipt> ShareAsync(byte[] bytes, string name, IReadOnlyList<string> tags, byte[] thumbnail, CancellationToken cancel)
    {
        ShareFiles.Validate(bytes);
        if (name.Length is < 1 or > 100 || tags.Count > 8 || tags.Any(t => !AllowedTags.Contains(t))) throw new InvalidDataException("Choose a short name and up to eight blueprint tags.");
        if (thumbnail.Length > 512 << 10) throw new InvalidDataException("The blueprint picture is too large.");
        string key = await Session(cancel).ConfigureAwait(false) ?? throw new ShareGalleryException("Upload it on frostdev.io to get a share code.");
        var body = JsonSerializer.SerializeToUtf8Bytes(new { name, description = "", tags, schematic = Convert.ToBase64String(bytes), thumbnail = Convert.ToBase64String(thumbnail) });
        byte[] response = await ReadAsync(HttpMethod.Post, "", body, key, 512 << 10, cancel).ConfigureAwait(false);
        using var json = JsonDocument.Parse(response);
        string code = Code(json.RootElement.GetProperty("schematic").GetProperty("code").GetString() ?? "");
        return new(code, "Shared. It shows in the gallery once it is approved.");
    }
    public async Task<ShareGalleryPage> BrowseAsync(string search, string? tag, int offset, CancellationToken cancel)
    {
        if (search.Length > 100 || offset is < 0 or > 100000 || tag is not null && !AllowedTags.Contains(tag)) throw new InvalidDataException("Choose a gallery tag or a shorter search.");
        string query = "?sort=new&offset=" + offset + "&q=" + Uri.EscapeDataString(search) + (tag is null ? "" : "&tag=" + tag);
        return ParsePage(await ReadAsync(HttpMethod.Get, query, null, null, 512 << 10, cancel).ConfigureAwait(false), 24, offset);
    }
    public async Task<ShareGalleryPage> OwnAsync(CancellationToken cancel)
    {
        string key = await Session(cancel).ConfigureAwait(false) ?? throw new ShareGalleryException("Sign in in the Kiln launcher to see your uploads.");
        return ParsePage(await ReadAsync(HttpMethod.Get, "/me", null, key, 512 << 10, cancel).ConfigureAwait(false), 100, 0);
    }
    private static ShareGalleryPage ParsePage(byte[] bytes, int max, int offset)
    {
        using var json = JsonDocument.Parse(bytes); var root = json.RootElement; var items = root.GetProperty("items");
        if (items.GetArrayLength() > max) throw new InvalidDataException("The gallery sent too many blueprints.");
        var rows = new List<ShareGalleryEntry>();
        foreach (var item in items.EnumerateArray())
        {
            var size = item.GetProperty("size"); var dimensions = new SchematicSize(size[0].GetInt32(), size[1].GetInt32(), size[2].GetInt32());
            int props = item.GetProperty("propCount").GetInt32();
            if (size.GetArrayLength() != 3 || dimensions.X <= 0 || dimensions.Y <= 0 || dimensions.Z <= 0 || dimensions.X > 4194304 || dimensions.Y > 4194304 || dimensions.Z > 4194304 || (long)dimensions.X * dimensions.Y > 4194304 || dimensions.Count > 4194304 || props is < 0 or > ShareFiles.MaxProps)
                throw new InvalidDataException("The gallery sent an invalid blueprint size.");
            rows.Add(new(Code(Text(item.GetProperty("code"), 12)), Text(item.GetProperty("name"), 100), Text(item.GetProperty("author").GetProperty("name"), 100),
                dimensions, props, item.GetProperty("tags").EnumerateArray().Take(8).Select(t => Text(t, 40)).ToArray(),
                Math.Max(0, item.GetProperty("downloads").GetInt64()), item.TryGetProperty("state", out var state) ? Text(state, 20) : null));
        }
        int? next = root.TryGetProperty("nextOffset", out var n) && n.ValueKind != JsonValueKind.Null ? n.GetInt32() : null;
        if (next is not null && (next <= offset || next > 100000)) throw new InvalidDataException("The gallery page is invalid.");
        var tags = root.TryGetProperty("tags", out var t) ? t.EnumerateArray().Take(10).Select(v => Text(v, 40)).Where(AllowedTags.Contains).ToArray() : [];
        return new(rows, next, tags);
    }
    private static string Text(JsonElement element, int max)
    {
        string text = element.GetString() ?? "";
        if (text.Length > max || text.Any(char.IsControl)) throw new InvalidDataException("The gallery sent invalid text.");
        return text;
    }
    private async Task<byte[]> ReadAsync(HttpMethod method, string route, byte[]? body, string? key, int max, CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel); timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(method, Api + route);
        if (key is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        if (body is not null) { request.Content = new ByteArrayContent(body); request.Content.Headers.ContentType = new("application/json"); }
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            string message = response.StatusCode switch
            {
                HttpStatusCode.NotFound => "Blueprint not found, or not approved yet.",
                HttpStatusCode.Unauthorized => "Sign in again in the Kiln launcher.",
                HttpStatusCode.Forbidden => "This account cannot share blueprints right now.",
                HttpStatusCode.TooManyRequests => "Too many gallery requests. Wait a little before trying again.",
                _ => "The gallery could not do that right now. Try again later."
            };
            throw new ShareGalleryException(message);
        }
        if (response.Content.Headers.ContentLength > max) throw new InvalidDataException("The gallery file is too large.");
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var output = new MemoryStream(); byte[] buffer = new byte[8192]; int got;
        while ((got = await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
        {
            if (output.Length + got > max) throw new InvalidDataException("The gallery file is too large.");
            output.Write(buffer, 0, got);
        }
        return output.ToArray();
    }
}
