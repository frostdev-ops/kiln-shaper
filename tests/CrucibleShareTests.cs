using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using KilnShaper.Core.Schematics;
using KilnShaper.Share;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Blueprint sharing is part of Crucible (/kiln/crucible/api/v1/blueprints). Shares work by their Crucible code at once; signed-out shares are link-only with an owner key.</summary>
public sealed class CrucibleShareTests
{
    private const string Code = "KS-7H2K-9M3P";
    private sealed class Session(string? key = null) : IShareSessionProvider
    {
        public ValueTask<string?> GetSessionAsync(CancellationToken cancel) => ValueTask.FromResult(key);
    }
    private static readonly string SignedIn = new('a', 43);
    private static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    private static string Entry(string code = Code, string name = "Small hut", string? state = null, string author = "Builder") =>
        $$"""{"type":"blueprint","code":"{{code}}","name":"{{name}}","description":"","author":{"id":"","name":"{{author}}","avatarUrl":null},"tags":["house"],"size":[12,10,12],"cells":1440,"propCount":3,"bytes":800,"sha256":"{{new string('a', 64)}}","visibility":"link","downloads":7,"upvotes":2,"comments":0,"created":"2026-12-04T15:20:00.000Z","updated":"2026-12-04T15:20:00.000Z","url":"https://frostdev.io/kiln/crucible/blueprints/{{code}}","thumbnail":"https://frostdev.io/x","file":"https://frostdev.io/y"{{(state is null ? "" : $",\"state\":\"{state}\"")}}}""";
    private static readonly byte[] Png = [137, 80, 78, 71, 13, 10, 26, 10];

    [Fact] public void Addresses_are_Crucibles_blueprints()
    {
        Assert.Equal("https://frostdev.io/kiln/crucible/api/v1/blueprints", ShareGalleryClient.Api);
        Assert.Equal("https://frostdev.io/kiln/crucible/api/v1/anonymous/blueprints", ShareGalleryClient.AnonymousApi);
        Assert.Equal("https://frostdev.io/kiln/crucible/blueprints", ShareGalleryClient.BlueprintsPage);
        Assert.Equal("https://frostdev.io/kiln/crucible/blueprints#share", ShareGalleryClient.SharePage);
        Assert.Equal("https://frostdev.io/kiln/crucible/blueprints/KS-7H2K-9M3P", ShareGalleryClient.PageOf("ks7h2k9m3p"));
    }

    [Theory]
    [InlineData("ks7h2k9m3p")][InlineData(" KS-7H2K-9M3P ")][InlineData("ks 7h2k 9m3p")][InlineData("KS--7H2K-9M3P")][InlineData("KS7H2K-9M3P")]
    [InlineData("KS\t7H2K9M3P")][InlineData("ks\n7h2k 9m3p\r\n")]
    public void Crucible_codes_read_like_Crucible_reads_them(string text)
    {
        Assert.True(ShareGalleryClient.TryCode(text, out var canonical)); Assert.Equal(Code, canonical);
        Assert.Equal(Code, ShareGalleryClient.Code(text));
    }

    [Theory]
    [InlineData("../KS-7H2K-9M3P")][InlineData("Kſ7H2K9M3P")][InlineData("KS-OOOO-IIII")][InlineData("KS-7H2K-9M3")][InlineData("H7QK-3MZP")]
    [InlineData("https://frostdev.io/kiln/crucible/blueprints/KS-7H2K-9M3P")][InlineData("")][InlineData(null)]
    [InlineData("KS-0000-0000")][InlineData("KS-7H2K-1M3P")]   // Crucible's alphabet has no 0 or 1
    public void Anything_else_is_not_a_Crucible_code(string? text)
    {
        Assert.False(ShareGalleryClient.TryCode(text, out var canonical)); Assert.Equal("", canonical);
        var error = Assert.Throws<InvalidDataException>(() => ShareGalleryClient.Code(text ?? ""));
        Assert.Contains("Crucible code", error.Message);
    }

    [Fact] public async Task Public_reads_use_the_canonical_code_and_no_credentials()
    {
        var seen = new List<string>();
        using var http = new HttpClient(new ShareTests.FakeHttp(r =>
        {
            Assert.Null(r.Headers.Authorization); seen.Add(r.Method + " " + r.RequestUri);
            return r.RequestUri!.AbsolutePath.EndsWith("/file") ? new(HttpStatusCode.OK) { Content = new ByteArrayContent(ShareTests.FileBytes()) } : new(HttpStatusCode.OK) { Content = new ByteArrayContent(Png) };
        }));
        var client = new ShareGalleryClient(http, new Session(SignedIn));
        await client.FetchAsync("ks 7h2k 9m3p", TestContext.Current.CancellationToken);
        try { await client.ThumbnailAsync(Code, TestContext.Current.CancellationToken); } catch (InvalidDataException) { } // an 8-byte PNG is not a whole picture
        Assert.Equal(["GET https://frostdev.io/kiln/crucible/api/v1/blueprints/KS-7H2K-9M3P/file", "GET https://frostdev.io/kiln/crucible/api/v1/blueprints/KS-7H2K-9M3P/thumbnail"], seen);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "No blueprint has this Crucible code")]
    [InlineData(HttpStatusCode.Gone, "removed from Crucible")]
    [InlineData(HttpStatusCode.Unauthorized, "Sign in again")]
    [InlineData(HttpStatusCode.TooManyRequests, "Wait a little")]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, "too big")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "Crucible is busy")]
    public async Task Errors_without_a_message_say_what_happened_in_plain_words(HttpStatusCode status, string words)
    {
        using var http = new HttpClient(new ShareTests.FakeHttp(_ => new(status) { Content = new StringContent("<html>nginx</html>") }));
        var error = await Assert.ThrowsAsync<ShareGalleryException>(() => new ShareGalleryClient(http).FetchAsync(Code, TestContext.Current.CancellationToken));
        Assert.Contains(words, error.Message);
        Assert.DoesNotContain("approved", error.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "under-review", "Kiln team")]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, "quota", "20 GB")]
    [InlineData(HttpStatusCode.TooManyRequests, "slow-down", "a minute")]
    public async Task Crucibles_newer_refusals_have_their_own_plain_words(HttpStatusCode status, string error, string words)
    {
        foreach (var body in new[] { $$"""{"error":"{{error}}","message":"Server words."}""", $$"""{"error":"{{error}}"}""" })
        {
            using var http = new HttpClient(new ShareTests.FakeHttp(_ => Json(status, body)));
            var refused = await Assert.ThrowsAsync<ShareGalleryException>(() => new ShareGalleryClient(http).ShareAsync(ShareTests.FileBytes(), "Hut", [], Png, TestContext.Current.CancellationToken));
            Assert.Contains(words, refused.Message); Assert.DoesNotContain("Server words", refused.Message);
        }
        using var bare = new HttpClient(new ShareTests.FakeHttp(_ => new(HttpStatusCode.Conflict) { Content = new StringContent("<html>nginx</html>") }));
        Assert.Contains("Kiln team", (await Assert.ThrowsAsync<ShareGalleryException>(() => new ShareGalleryClient(bare).FetchAsync(Code, TestContext.Current.CancellationToken))).Message);
    }

    [Fact] public async Task Crucibles_own_words_are_shown_when_they_are_plain_text()
    {
        using (var http = new HttpClient(new ShareTests.FakeHttp(_ => Json((HttpStatusCode)422, """{"error":"bad-blueprint","message":"The blueprint's cells don't match its size.","problems":["x"]}"""))))
            Assert.Equal("The blueprint's cells don't match its size.", (await Assert.ThrowsAsync<ShareGalleryException>(() => new ShareGalleryClient(http).FetchAsync(Code, TestContext.Current.CancellationToken))).Message);
        foreach (var bad in new[] { """{"error":"x","message":"bad\u0007bell"}""", $$"""{"error":"x","message":"{{new string('m', 400)}}"}""", """{"error":"x","message":7}""" })
        {
            using var http = new HttpClient(new ShareTests.FakeHttp(_ => Json((HttpStatusCode)422, bad)));
            Assert.Equal("Crucible could not read this blueprint.", (await Assert.ThrowsAsync<ShareGalleryException>(() => new ShareGalleryClient(http).FetchAsync(Code, TestContext.Current.CancellationToken))).Message);
        }
    }

    [Fact] public async Task Signed_in_share_posts_the_file_to_the_account_and_works_by_code_at_once()
    {
        JsonElement body = default;
        using var http = new HttpClient(new ShareTests.FakeHttp(r =>
        {
            Assert.Equal(HttpMethod.Post, r.Method);
            Assert.Equal(ShareGalleryClient.Api, r.RequestUri!.ToString());
            Assert.Equal("Bearer", r.Headers.Authorization?.Scheme); Assert.Equal(SignedIn, r.Headers.Authorization?.Parameter);
            body = JsonDocument.Parse(r.Content!.ReadAsStringAsync().Result).RootElement.Clone();
            return Json(HttpStatusCode.Created, "{\"blueprint\":" + Entry(state: "link") + "}");
        }));
        var keys = new MemoryShareOwnerKeys();
        var receipt = await new ShareGalleryClient(http, new Session(SignedIn), keys).ShareAsync(ShareTests.FileBytes(), "Hut", ["house"], Png, TestContext.Current.CancellationToken);
        Assert.Equal(Code, receipt.Code); Assert.False(receipt.Anonymous);
        Assert.Equal(["description", "file", "name", "tags", "thumbnail"], body.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(ShareTests.FileBytes(), Convert.FromBase64String(body.GetProperty("file").GetString()!));
        Assert.Contains("Anyone with this Crucible code", receipt.Message);
        Assert.Contains("List it for everyone", receipt.Message);
        Assert.DoesNotContain("approved", receipt.Message);
        Assert.Empty(keys.All);
    }

    [Fact] public async Task Signed_out_share_is_link_only_with_an_owner_key_saved_before_the_upload()
    {
        var keys = new MemoryShareOwnerKeys(); string? sent = null;
        using var http = new HttpClient(new ShareTests.FakeHttp(r =>
        {
            Assert.Equal(ShareGalleryClient.AnonymousApi, r.RequestUri!.ToString());
            Assert.Equal("CrucibleOwner", r.Headers.Authorization?.Scheme);
            sent = r.Headers.Authorization?.Parameter;
            Assert.Matches("^[0-9a-f]{64}$", sent!);
            Assert.Contains(keys.All, k => k.Key == sent && k.Code is null);   // kept before Crucible has the share
            var body = JsonDocument.Parse(r.Content!.ReadAsStringAsync().Result).RootElement;
            Assert.False(body.TryGetProperty("visibility", out _));
            return Json(HttpStatusCode.Created, "{\"blueprint\":" + Entry(author: "Anonymous") + "}");
        }));
        var receipt = await new ShareGalleryClient(http, new Session(), keys).ShareAsync(ShareTests.FileBytes(), "Hut", [], Png, TestContext.Current.CancellationToken);
        Assert.True(receipt.Anonymous); Assert.Equal(Code, receipt.Code);
        Assert.Equal(sent, keys.KeyFor(Code));
        Assert.Contains("Anyone with this Crucible code", receipt.Message);
        Assert.Contains("isn't listed", receipt.Message);
    }

    [Fact] public async Task A_refused_signed_out_share_forgets_its_key_and_a_second_share_gets_a_new_one()
    {
        var keys = new MemoryShareOwnerKeys(); var used = new List<string>();
        using var http = new HttpClient(new ShareTests.FakeHttp(r =>
        {
            used.Add(r.Headers.Authorization!.Parameter!);
            return used.Count == 1 ? Json((HttpStatusCode)422, """{"error":"bad-blueprint","message":"That file isn't a blueprint."}""") : Json(HttpStatusCode.Created, "{\"blueprint\":" + Entry() + "}");
        }));
        var client = new ShareGalleryClient(http, null, keys);
        await Assert.ThrowsAsync<ShareGalleryException>(() => client.ShareAsync(ShareTests.FileBytes(), "Hut", [], Png, TestContext.Current.CancellationToken));
        Assert.Empty(keys.All);
        await client.ShareAsync(ShareTests.FileBytes(), "Hut", [], Png, TestContext.Current.CancellationToken);
        Assert.NotEqual(used[0], used[1]); Assert.Single(keys.All);
    }

    [Fact] public async Task Remove_uses_the_owner_key_of_a_signed_out_share_then_forgets_it()
    {
        var keys = new MemoryShareOwnerKeys(); string key = keys.Begin(); keys.Bind(key, Code);
        HttpRequestMessage? seen = null;
        using var http = new HttpClient(new ShareTests.FakeHttp(r => { seen = r; return Json(HttpStatusCode.OK, """{"deleted":true}"""); }));
        await new ShareGalleryClient(http, new Session(), keys).RemoveAsync("ks7h2k9m3p", TestContext.Current.CancellationToken);
        Assert.Equal(HttpMethod.Delete, seen!.Method);
        Assert.Equal(ShareGalleryClient.AnonymousApi + "/" + Code, seen.RequestUri!.ToString());
        Assert.Equal($"CrucibleOwner {key}", seen.Headers.Authorization!.ToString());
        Assert.Null(keys.KeyFor(Code));
    }

    [Fact] public async Task Remove_without_a_key_or_a_session_says_who_can_remove_it()
    {
        using var http = new HttpClient(new ShareTests.FakeHttp(_ => throw new InvalidOperationException("No HTTP calls are allowed.")));
        var error = await Assert.ThrowsAsync<ShareGalleryException>(() => new ShareGalleryClient(http, new Session(), new MemoryShareOwnerKeys()).RemoveAsync(Code, TestContext.Current.CancellationToken));
        Assert.Contains("Crucible page", error.Message);
    }

    [Fact] public async Task Browse_asks_for_pages_of_24_and_reads_the_list_answer()
    {
        string? asked = null;
        using var http = new HttpClient(new ShareTests.FakeHttp(r =>
        {
            asked = r.RequestUri!.AbsoluteUri; Assert.Null(r.Headers.Authorization);
            return Json(HttpStatusCode.OK, "{\"blueprints\":[" + Entry() + "," + Entry("KS-AAAA-BBBB", "Lookout", author: "Anonymous") + "],\"page\":2,\"more\":true,\"tags\":[\"house\",\"castle\",\"bogus\"]}");
        }));
        var client = new ShareGalleryClient(http, new Session(SignedIn));
        var page = await client.BrowseAsync("small hut", "house", 24, TestContext.Current.CancellationToken);
        Assert.Equal(ShareGalleryClient.Api + "?q=small%20hut&sort=new&page=2&tags=house", asked);
        Assert.Equal(48, page.NextOffset);
        Assert.Equal(["house", "castle"], page.Tags);
        var first = page.Items[0];
        Assert.Equal((Code, "Small hut", "Builder", new SchematicSize(12, 10, 12), 3, 7L), (first.Code, first.Name, first.Author, first.Size, first.PropCount, first.Downloads));
        Assert.Equal("Anonymous", page.Items[1].Author);
        await Assert.ThrowsAsync<InvalidDataException>(() => client.BrowseAsync("", null, 10, TestContext.Current.CancellationToken));      // not a page start
        await Assert.ThrowsAsync<InvalidDataException>(() => client.BrowseAsync("", null, 24 * 50, TestContext.Current.CancellationToken)); // past page 50
    }

    [Fact] public async Task The_last_page_has_no_next_page()
    {
        using var http = new HttpClient(new ShareTests.FakeHttp(_ => Json(HttpStatusCode.OK, "{\"blueprints\":[],\"page\":50,\"more\":true,\"tags\":[]}")));
        Assert.Null((await new ShareGalleryClient(http).BrowseAsync("", null, 24 * 49, TestContext.Current.CancellationToken)).NextOffset);
    }

    [Fact] public async Task Your_shares_come_from_the_account_with_who_can_open_each()
    {
        using var http = new HttpClient(new ShareTests.FakeHttp(r =>
        {
            Assert.Equal(ShareGalleryClient.Api + "/me", r.RequestUri!.ToString()); Assert.Equal(SignedIn, r.Headers.Authorization?.Parameter);
            return Json(HttpStatusCode.OK, "{\"blueprints\":[" + Entry(state: "link") + "," + Entry("KS-AAAA-BBBB", state: "hidden") + "]}");
        }));
        var page = await new ShareGalleryClient(http, new Session(SignedIn)).OwnAsync(TestContext.Current.CancellationToken);
        Assert.Null(page.NextOffset);
        Assert.Equal(["Only people with the code", "Hidden while the Kiln team looks at reports"], page.Items.Select(i => ShareGalleryClient.StateText(i.State)));
        Assert.Equal("Listed on Crucible", ShareGalleryClient.StateText("public"));
        Assert.Equal("Taken down by the Kiln team", ShareGalleryClient.StateText("removed"));
    }

    [Fact] public void The_file_key_store_keeps_keys_across_restarts_and_never_follows_links()
    {
        string root = Path.Combine(Environment.GetEnvironmentVariable("SHAPER_TEST_TEMP") ?? AppContext.BaseDirectory, "keys-" + Guid.NewGuid().ToString("N"));
        try
        {
            string path = Path.Combine(root, "crucible-keys.json");
            var store = new FileShareOwnerKeys(path); string key = store.Begin(); store.Bind(key, Code);
            string other = store.Begin();
            var again = new FileShareOwnerKeys(path);
            Assert.Equal(key, again.KeyFor(Code)); Assert.Contains(again.All, k => k.Key == other && k.Code is null);
            again.Forget(key); Assert.Null(new FileShareOwnerKeys(path).KeyFor(Code));
            File.WriteAllText(path, "not json"); Assert.Empty(new FileShareOwnerKeys(path).All);   // a broken file is not fatal
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact] public void An_unreadable_key_file_is_never_overwritten()
    {
        // Each key is the only way to take a signed-out share back, so a file Shaper can't read right now must survive the next share.
        string root = Path.Combine(Path.GetDirectoryName(typeof(ShareTests).Assembly.Location)!, "owner-keys-" + Guid.NewGuid().ToString("N"));
        try
        {
            string path = Path.Combine(root, "crucible-keys.json");
            var first = new FileShareOwnerKeys(path); string kept = first.Begin("Hut"); first.Bind(kept, Code);
            byte[] before = File.ReadAllBytes(path);
            FileShareOwnerKeys store;
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))   // a backup or virus scan holds it
            {
                store = new FileShareOwnerKeys(path); Assert.Empty(store.All);
                Assert.ThrowsAny<IOException>(() => store.Begin("Tower"));
            }
            Assert.Equal(before, File.ReadAllBytes(path));
            string second = store.Begin("Tower");   // readable again: the earlier key is still there
            Assert.Equal([kept, second], new FileShareOwnerKeys(path).All.Select(k => k.Key));

            File.WriteAllText(path, "[{\"Key\":\"" + kept + "\",");   // cut off by a crash
            new FileShareOwnerKeys(path).Begin("Barn");
            string aside = Assert.Single(Directory.GetFiles(root), f => f != path);
            Assert.Contains(kept, File.ReadAllText(aside));
            Assert.Equal("Barn", Assert.Single(new FileShareOwnerKeys(path).All).Name);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact] public void Two_games_on_one_PC_keep_each_others_keys()
    {
        string root = Path.Combine(Path.GetDirectoryName(typeof(ShareTests).Assembly.Location)!, "owner-keys-" + Guid.NewGuid().ToString("N"));
        try
        {
            string path = Path.Combine(root, "crucible-keys.json");
            var one = new FileShareOwnerKeys(path); var two = new FileShareOwnerKeys(path);
            string a = one.Begin("Hut"), b = two.Begin("Tower"); one.Bind(a, Code);
            Assert.Equal([a, b], new FileShareOwnerKeys(path).All.Select(k => k.Key));
            two.Forget(a); Assert.Equal([b], new FileShareOwnerKeys(path).All.Select(k => k.Key));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact] public void A_full_key_list_with_long_names_is_read_back()
    {
        string root = Path.Combine(Path.GetDirectoryName(typeof(ShareTests).Assembly.Location)!, "owner-keys-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root); string path = Path.Combine(root, "crucible-keys.json"), name = new('성', 100);
            var all = Enumerable.Range(0, MemoryShareOwnerKeys.Max).Select(i => new ShareOwnerKey(i.ToString("x64"), Code, DateTimeOffset.UtcNow, name)).ToArray();
            File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(all));
            Assert.Equal(MemoryShareOwnerKeys.Max, new FileShareOwnerKeys(path).All.Count);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private sealed class FailingKeys(bool begin = false, bool bind = false, bool forget = false) : MemoryShareOwnerKeys
    {
        public int Saves;
        protected override void Save(IReadOnlyList<ShareOwnerKey> list)
        {
            Saves++;
            var last = All;
            if (begin && list.Count > last.Count) throw new IOException("disk full");
            if (bind && list.Count == last.Count && list.Any(k => k.Code is not null)) throw new IOException("disk full");
            if (forget && list.Count < last.Count) throw new IOException("disk full");
        }
    }
    private static string Temp() => Path.Combine(Environment.GetEnvironmentVariable("SHAPER_TEST_TEMP") ?? AppContext.BaseDirectory, "keys-" + Guid.NewGuid().ToString("N"));

    [Fact] public async Task Saved_shares_are_read_back_after_a_restart_and_can_be_removed()
    {
        string root = Temp();
        try
        {
            string path = Path.Combine(root, "crucible-keys.json"); var sent = new List<string>();
            using var http = new HttpClient(new ShareTests.FakeHttp(r =>
            {
                sent.Add(r.Method + " " + r.RequestUri + " " + r.Headers.Authorization);
                return r.Method == HttpMethod.Post ? Json(HttpStatusCode.Created, "{\"blueprint\":" + Entry() + "}") : Json(HttpStatusCode.OK, """{"deleted":true}""");
            }));
            await new ShareGalleryClient(http, null, new FileShareOwnerKeys(path)).ShareAsync(ShareTests.FileBytes(), "Hut", [], Png, TestContext.Current.CancellationToken);
            var later = new ShareGalleryClient(http, null, new FileShareOwnerKeys(path));   // the game started again
            var saved = Assert.Single(later.SavedShares);
            Assert.Equal((Code, "Hut"), (saved.Code, saved.Name));
            Assert.True(await later.RemoveAsync(Code, TestContext.Current.CancellationToken));
            Assert.StartsWith("DELETE " + ShareGalleryClient.AnonymousApi + "/" + Code + " CrucibleOwner ", sent[^1]);
            Assert.Empty(later.SavedShares); Assert.Empty(new FileShareOwnerKeys(path).All);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact] public void Keys_that_never_got_a_code_go_after_seven_days()
    {
        var now = DateTimeOffset.Parse("2026-12-04T15:00:00Z");
        var keys = new MemoryShareOwnerKeys(() => now);
        string lost = keys.Begin("Lost"), kept = keys.Begin("Kept"); keys.Bind(kept, Code);
        now = now.AddDays(6); keys.Begin(); Assert.Contains(keys.All, k => k.Key == lost);
        now = now.AddDays(2); string fresh = keys.Begin();
        Assert.DoesNotContain(keys.All, k => k.Key == lost);
        Assert.Contains(keys.All, k => k.Key == kept); Assert.Contains(keys.All, k => k.Key == fresh);
    }

    [Fact] public void Uploads_get_time_in_step_with_their_size()
    {
        Assert.Equal(TimeSpan.FromSeconds(120), ShareGalleryClient.UploadTimeout(10_000));
        Assert.True(ShareGalleryClient.UploadTimeout(11_400_000) >= TimeSpan.FromSeconds(11_400_000 * 8 / 1_000_000.0), "a full-size share fits at 1 Mbit/s");
        Assert.True(ShareClientRuntime.HttpTimeout >= ShareGalleryClient.UploadTimeout(13 << 20), "the HttpClient never cuts an upload short");
    }

    [Fact] public async Task A_slow_Crucible_and_an_unreachable_one_are_said_in_plain_words()
    {
        using (var slow = new HttpClient(new SlowHttp()))
        {
            var client = new ShareGalleryClient(slow) { ReadTimeout = TimeSpan.FromMilliseconds(100) };
            Assert.Contains("took too long", (await Assert.ThrowsAsync<ShareGalleryException>(() => client.FetchAsync(Code, TestContext.Current.CancellationToken))).Message);
        }
        using var down = new HttpClient(new ShareTests.FakeHttp(_ => throw new HttpRequestException("connection refused")));
        Assert.Contains("can't be reached", (await Assert.ThrowsAsync<ShareGalleryException>(() => new ShareGalleryClient(down).FetchAsync(Code, TestContext.Current.CancellationToken))).Message);
    }
    private sealed class SlowHttp : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        { await Task.Delay(Timeout.Infinite, cancel); return new(HttpStatusCode.OK); }
    }

    [Fact] public async Task A_key_that_cannot_be_saved_after_Crucible_made_the_share_still_gives_the_receipt()
    {
        int posts = 0;
        using var http = new HttpClient(new ShareTests.FakeHttp(_ => { posts++; return Json(HttpStatusCode.Created, "{\"blueprint\":" + Entry() + "}"); }));
        var receipt = await new ShareGalleryClient(http, null, new FailingKeys(bind: true)).ShareAsync(ShareTests.FileBytes(), "Hut", [], Png, TestContext.Current.CancellationToken);
        Assert.Equal(1, posts); Assert.Equal(Code, receipt.Code);
        Assert.Contains("remove key couldn't be saved", receipt.Message);
    }

    [Fact] public async Task A_key_that_cannot_be_saved_before_the_upload_shares_nothing()
    {
        int posts = 0;
        using var http = new HttpClient(new ShareTests.FakeHttp(_ => { posts++; return Json(HttpStatusCode.Created, "{}"); }));
        var error = await Assert.ThrowsAsync<ShareGalleryException>(() => new ShareGalleryClient(http, null, new FailingKeys(begin: true)).ShareAsync(ShareTests.FileBytes(), "Hut", [], Png, TestContext.Current.CancellationToken));
        Assert.Equal(0, posts); Assert.Contains("nothing was shared", error.Message);
    }

    [Theory]
    [InlineData(400, "{\"error\":\"bad-request\",\"message\":\"No.\"}", false)]
    [InlineData(422, "{\"error\":\"bad-blueprint\",\"message\":\"No.\"}", false)]
    [InlineData(429, "", false)]
    [InlineData(503, "{\"error\":\"unavailable\",\"message\":\"Storage is down.\"}", false)]
    [InlineData(503, "<html>nginx</html>", true)]
    [InlineData(500, "", true)]
    [InlineData(502, "", true)]
    [InlineData(504, "", true)]
    public async Task The_key_is_kept_whenever_Crucible_may_have_made_the_share(int status, string body, bool kept)
    {
        var keys = new MemoryShareOwnerKeys();
        using var http = new HttpClient(new ShareTests.FakeHttp(_ => new((HttpStatusCode)status) { Content = new StringContent(body) }));
        await Assert.ThrowsAsync<ShareGalleryException>(() => new ShareGalleryClient(http, null, keys).ShareAsync(ShareTests.FileBytes(), "Hut", [], Png, TestContext.Current.CancellationToken));
        Assert.Equal(kept ? 1 : 0, keys.All.Count);
    }

    [Fact] public async Task A_key_that_cannot_be_forgotten_never_hides_Crucibles_answer()
    {
        using var http = new HttpClient(new ShareTests.FakeHttp(_ => Json((HttpStatusCode)422, """{"error":"bad-blueprint","message":"That file isn't a blueprint."}""")));
        var error = await Assert.ThrowsAsync<ShareGalleryException>(() => new ShareGalleryClient(http, null, new FailingKeys(forget: true)).ShareAsync(ShareTests.FileBytes(), "Hut", [], Png, TestContext.Current.CancellationToken));
        Assert.Equal("That file isn't a blueprint.", error.Message);
    }

    [Theory][InlineData(404)][InlineData(410)]
    public async Task Removing_a_share_that_is_already_gone_forgets_its_key(int status)
    {
        var keys = new MemoryShareOwnerKeys(); keys.Bind(keys.Begin("Hut"), Code);
        using var http = new HttpClient(new ShareTests.FakeHttp(_ => new((HttpStatusCode)status)));
        Assert.False(await new ShareGalleryClient(http, null, keys).RemoveAsync(Code, TestContext.Current.CancellationToken));
        Assert.Empty(keys.All);
    }

    [Fact] public void The_key_file_is_for_the_player_only()
    {
        if (OperatingSystem.IsWindows()) return; // the profile folder's own rights cover it there
        string root = Temp();
        try
        {
            string path = Path.Combine(root, "crucible-keys.json");
            new FileShareOwnerKeys(path).Begin();
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static string RepoFile(string relative, [CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", relative));

    [Fact] public void Players_read_Crucible_and_blueprints_in_the_sharing_text()
    {
        foreach (var file in Directory.GetFiles(RepoFile("src/Share"), "*.cs"))
        {
            // string literals with a space are words someone reads; ids, folders and ops have none
            foreach (Match m in Regex.Matches(File.ReadAllText(file), "\\$?\"((?:[^\"\\\\\\n]|\\\\.)*)\""))
            {
                string text = m.Value.StartsWith('$') ? Regex.Replace(m.Groups[1].Value, "\\{[^{}]*(\\}|$)", "{}") : m.Groups[1].Value; // code in {holes} is not text (a hole may hold quotes)
                if (!text.Contains(' ')) continue;
                Assert.DoesNotMatch(new Regex("gallery|schematic|share code|frostdev\\.io to get|approved", RegexOptions.IgnoreCase), text);
            }
        }
        // the sharing words themselves are in en.json (share.*): the same rule there
        var english = JsonLocale.Parse(File.ReadAllText(RepoFile("locales/en.json")));
        foreach (var text in english.Where(p => p.Key.StartsWith("share.", StringComparison.Ordinal)).Select(p => p.Value))
            Assert.DoesNotMatch(new Regex("gallery|schematic|share code|frostdev\\.io to get|approved", RegexOptions.IgnoreCase), text);
        Assert.Equal("Share on Crucible", english["share.tools.share"]);
        Assert.Contains("Crucible code", english["share.tools.code"]);
        Assert.Contains("share.tools.share", File.ReadAllText(RepoFile("src/Share/SharePanelActions.Drawing.cs")));
        Assert.Contains("Crucible codes", File.ReadAllText(RepoFile("src/Server/ShaperPolicy.cs")));
    }
}
