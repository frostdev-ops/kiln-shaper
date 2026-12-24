using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kiln;
using KilnShaper.Core.Schematics;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Share;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Wave 4 #38: Blueprints paging beyond 24, direct code lookup, tag/builder filtering, honest metadata,
/// local copy deduplication, version/edit conflicts, out-of-order responses, unavailable items, offline reopening,
/// and guest browse-only authorization.</summary>
public sealed class BlueprintGalleryTests : IDisposable
{
    private const string CodeAlphabet = "23456789ABCDEFGHJKMNPQRSTVWXYZ";
    private readonly string root = Path.Combine(
        Environment.GetEnvironmentVariable("SHAPER_TEST_TEMP") ?? AppContext.BaseDirectory,
        "bp-gallery-" + Guid.NewGuid().ToString("N"));

    public BlueprintGalleryTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    private sealed class Desktop : IShareDesktop
    {
        public List<string> Opened { get; } = [];
        public List<string> Copied { get; } = [];
        public Task OpenUrlAsync(string url) { Opened.Add(url); return Task.CompletedTask; }
        public void Copy(string text) => Copied.Add(text);
    }

    private sealed class AsyncHttp(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) => respond(request, cancel);
    }

    private static string SyntheticCode(int index)
    {
        int a = index / 30;
        int b = index % 30;
        return $"KS-AA{CodeAlphabet[a % 30]}{CodeAlphabet[b]}-2345";
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string EntryJson(
        string code,
        string name,
        string? author = "Mina",
        string? authorId = "u-mina",
        string[]? tags = null,
        int[]? size = null,
        int propCount = 2,
        string? sha256 = null,
        bool? hasTerrain = null,
        string? state = null,
        string? updated = "2026-12-15T12:00:00.000Z")
    {
        var obj = new Dictionary<string, object?>
        {
            ["type"] = "blueprint",
            ["code"] = code,
            ["name"] = name,
            ["description"] = "",
            ["tags"] = tags ?? ["house"],
            ["size"] = size ?? [12, 8, 10],
            ["cells"] = 960,
            ["propCount"] = propCount,
            ["bytes"] = 512,
            ["visibility"] = state ?? "public",
            ["downloads"] = 5,
            ["updated"] = updated,
        };
        if (author is not null)
            obj["author"] = new Dictionary<string, object?> { ["id"] = authorId ?? "", ["name"] = author, ["avatarUrl"] = null };
        if (sha256 is not null) obj["sha256"] = sha256;
        if (hasTerrain is not null) obj["hasTerrain"] = hasTerrain.Value;
        if (state is not null) obj["state"] = state;
        return JsonSerializer.Serialize(obj);
    }

    private static byte[] MakeSchematicBytes(string name, string author, bool withTerrain, int blockMaterial = 140)
    {
        var cells = withTerrain
            ? new[] { Voxel.Of(5, 255), Voxel.Of((byte)blockMaterial, 200) }
            : new[] { Voxel.Of(5, 0), Voxel.Of((byte)blockMaterial, 200) }; // material 5 fill 0 is an empty terrain hint, not terrain
        var schem = new Schematic(2, 1, 1, cells, [], default, 0.5) { Name = name, Author = author };
        using var input = new MemoryStream(schem.ToBytes());
        using var output = new MemoryStream();
        SchematicHeaders.Write(input, output, new ShaperMetadata
        {
            Author = author,
            Tags = ["house"],
            ThumbnailPng = BlueprintPicturesTests.Tavern(),
        });
        return output.ToArray();
    }

    private static async Task WaitUntilAsync(ShaperPanel panel, Func<bool> condition, int timeoutMs = 4000)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < timeoutMs)
        {
            panel.Tick();
            if (condition()) return;
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
        panel.Tick();
        Assert.True(condition(), "Timed out waiting for panel condition.");
    }

    private static async Task DriveUploadAndLoadAsync(ShaperPanel panel, SharePanelActions actions, PanelSessionTests.Session session)
    {
        int seen = 0;
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(5))
        {
            actions.Tick();
            panel.Tick();
            while (seen < session.Sent.Count)
            {
                var r = session.Sent[seen++];
                if (r.Args.GetString("action") == "drop") continue;
                session.Answer(r.Id);
            }
            if (panel.ArmedTool is not null && actions.Completion.IsCompleted) return;
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
        actions.Tick();
        panel.Tick();
    }

    [Fact]
    public async Task Paging_reaches_results_beyond_24_and_navigates_back_without_re_fetching()
    {
        var browseRequests = new ConcurrentBag<string>();
        var posts = new ConcurrentBag<string>();
        byte[] png = BlueprintPicturesTests.Tavern();
        var allEntries = Enumerable.Range(0, 32)
            .Select(i => EntryJson(SyntheticCode(i), $"Synthetic Build {i + 1:D2}", author: "BuilderA", authorId: "u-a", hasTerrain: i % 2 == 0))
            .ToArray();

        using var http = new HttpClient(new AsyncHttp((req, _) =>
        {
            if (req.Method == HttpMethod.Post) posts.Add(req.RequestUri!.ToString());
            string path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/thumbnail", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(png) });
            browseRequests.Add(req.RequestUri!.Query);
            bool page2 = req.RequestUri.Query.Contains("page=2", StringComparison.Ordinal);
            string slice = string.Join(",", page2 ? allEntries.Skip(24) : allEntries.Take(24));
            string json = $$"""{"blueprints":[{{slice}}],"page":{{(page2 ? 2 : 1)}},"more":{{(page2 ? "false" : "true")}},"tags":["house"]}""";
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, json));
        }));

        var session = new PanelSessionTests.Session();
        using var actions = new SharePanelActions(session, new(http), root, Path.Combine(root, "exports"), new Desktop());
        using var panel = new ShaperPanel(session) { BlueprintActionsOverride = actions };
        panel.SetLibraryDirectory(root);
        panel.OpenJob("blueprints");
        panel.Blueprints.Tab = BlueprintTab.Gallery;

        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 24 && panel.Blueprints.HasMoreGallery);
        Assert.Equal(4, panel.Blueprints.PageCount);
        Assert.Equal("Synthetic Build 01", panel.Blueprints.PageItems[0].Name);

        // Step across pages 1..4 (indices 0..3)
        Assert.True(panel.NextBlueprintPage()); Assert.Equal(1, panel.Blueprints.Page);
        Assert.True(panel.NextBlueprintPage()); Assert.Equal(2, panel.Blueprints.Page);
        Assert.True(panel.NextBlueprintPage()); Assert.Equal(3, panel.Blueprints.Page);
        Assert.Equal("Synthetic Build 24", panel.Blueprints.PageItems[^1].Name);

        // Step past 24 -> fetches Crucible page 2 and advances to UI page 5 (index 4)
        Assert.True(panel.NextBlueprintPage());
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 32 && panel.Blueprints.Page == 4);
        Assert.False(panel.Blueprints.HasMoreGallery);
        Assert.Equal(6, panel.Blueprints.PageCount);
        Assert.Equal("Synthetic Build 25", panel.Blueprints.PageItems[0].Name);

        // Reach final item #32 on page 6 (index 5)
        Assert.True(panel.NextBlueprintPage());
        Assert.Equal(5, panel.Blueprints.Page);
        Assert.Equal("Synthetic Build 32", panel.Blueprints.PageItems[^1].Name);
        Assert.False(panel.NextBlueprintPage());

        int requestsAfterForward = browseRequests.Count;
        // Navigate all the way back to page 1 without hitting Crucible again
        while (panel.Blueprints.Page > 0) Assert.True(panel.PreviousBlueprintPage());
        Assert.Equal(0, panel.Blueprints.Page);
        Assert.Equal("Synthetic Build 01", panel.Blueprints.PageItems[0].Name);
        Assert.Equal(requestsAfterForward, browseRequests.Count);
        Assert.Empty(posts);
        Assert.DoesNotContain(session.Sent, r => r.Op is "paste" or "set" or "schem");
    }

    [Fact]
    public async Task Direct_code_lookup_tag_filter_builder_navigation_and_honest_missing_metadata()
    {
        var seenUrls = new ConcurrentBag<string>();
        var authHeaders = new ConcurrentBag<string?>();
        byte[] png = BlueprintPicturesTests.Tavern();
        string unlistedCode = "KS-7H2K-9M3P";

        using var http = new HttpClient(new AsyncHttp((req, _) =>
        {
            seenUrls.Add(req.RequestUri!.AbsoluteUri);
            authHeaders.Add(req.Headers.Authorization?.ToString());
            string path = req.RequestUri.AbsolutePath;
            if (path.EndsWith("/thumbnail", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(png) });
            if (path.EndsWith("/" + unlistedCode, StringComparison.Ordinal))
            {
                // Unlisted link-only entry omitting hasTerrain (honest missing metadata)
                string single = "{\"blueprint\":" + EntryJson(unlistedCode, "Hidden Courtyard", author: "Lina", authorId: "u-lina",
                    tags: ["garden"], size: [14, 6, 12], propCount: 4, hasTerrain: null, state: "link") + "}";
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, single));
            }
            string q = req.RequestUri.Query;
            var list = new List<string>();
            if (q.Contains("Lina", StringComparison.OrdinalIgnoreCase))
            {
                list.Add(EntryJson("KS-AAAA-2222", "Lina Watchtower", author: "Lina", authorId: "u-lina", tags: ["tower"], hasTerrain: false));
                // Include a non-matching builder in Crucible's ?q= page to prove client-side attribution filter narrows honestly
                list.Add(EntryJson("KS-BBBB-3333", "About Lina Inn", author: "OtherBuilder", authorId: "u-other", tags: ["house"], hasTerrain: true));
            }
            else if (q.Contains("tags=castle", StringComparison.Ordinal))
            {
                list.Add(EntryJson("KS-CCCC-4444", "Stone Keep", author: "Anonymous", authorId: "", tags: ["castle"], hasTerrain: true));
                list.Add(EntryJson("KS-DDDD-5555", "Unnamed Author Fort", author: null, authorId: null, tags: ["castle"], hasTerrain: null));
            }
            else
            {
                list.Add(EntryJson("KS-EEEE-6666", "Starter Cabin", author: "Lina", authorId: "u-lina", tags: ["house"], hasTerrain: true));
            }
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, "{\"blueprints\":[" + string.Join(",", list) + "],\"page\":1,\"more\":false,\"tags\":[\"house\",\"castle\",\"tower\"]}"));
        }));

        var session = new PanelSessionTests.Session();
        using var actions = new SharePanelActions(session, new(http), root, Path.Combine(root, "exports"), new Desktop());
        using var panel = new ShaperPanel(session) { BlueprintActionsOverride = actions };
        panel.SetLibraryDirectory(root);
        panel.OpenJob("blueprints");
        panel.Blueprints.Tab = BlueprintTab.Gallery;
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Any(c => c.Name == "Starter Cabin"));

        // Direct lookup of an unlisted code (normalizes spacing/case, sends no auth)
        Assert.True(panel.LookupBlueprintCode("ks 7h2k 9m3p"));
        await WaitUntilAsync(panel, () => panel.Blueprints.Selected?.Code == unlistedCode && panel.GalleryPictureBytes(unlistedCode) is not null);
        var lookedUp = panel.Blueprints.Selected!;
        Assert.Equal("Hidden Courtyard", lookedUp.Name);
        Assert.Equal("Lina", lookedUp.Author);
        Assert.Equal("u-lina", lookedUp.AuthorId);
        Assert.Equal("14 × 6 × 12 cells", lookedUp.Size);
        Assert.Equal("4 objects", lookedUp.Props);
        Assert.Null(lookedUp.HasTerrain); // missing metadata reported honestly as null
        Assert.True(lookedUp.HasPublicAttribution);
        Assert.All(authHeaders, a => Assert.Null(a));

        // Navigate by public builder
        Assert.True(panel.FilterBlueprintsByBuilder(lookedUp));
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Any(c => c.Name == "Lina Watchtower"));
        Assert.DoesNotContain(panel.Blueprints.Items, c => c.Name == "About Lina Inn");
        Assert.False(panel.Blueprints.Items.Single(c => c.Name == "Lina Watchtower").HasTerrain);

        // Clear and filter by tag; verify Anonymous and missing-author cards report honestly and block builder navigation
        panel.ClearBlueprintFilters();
        Assert.True(panel.FilterBlueprintsByTag("castle"));
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 2);
        var anon = panel.Blueprints.Items.Single(c => c.Name == "Stone Keep");
        var missingAuthor = panel.Blueprints.Items.Single(c => c.Name == "Unnamed Author Fort");
        Assert.False(anon.HasPublicAttribution);
        Assert.False(panel.FilterBlueprintsByBuilder(anon));
        Assert.Equal("", missingAuthor.Author);
        Assert.False(missingAuthor.HasPublicAttribution);
        Assert.False(panel.FilterBlueprintsByBuilder(missingAuthor));
        Assert.Null(missingAuthor.HasTerrain);
        Assert.True(anon.HasTerrain);
        Assert.Contains(seenUrls, u => u.Contains("/api/v1/blueprints/KS-7H2K-9M3P", StringComparison.Ordinal));
        Assert.Contains(seenUrls, u => u.Contains("tags=castle", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Out_of_order_pages_and_thumbnails_keep_newer_search_authoritative()
    {
        var releaseOldPage = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseOldThumb = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        byte[] oldPng = ShaperPanel.ShapeThumbnail(ShapeChoices.All[0]);
        byte[] newPng = BlueprintPicturesTests.Tavern();
        Assert.NotEqual(oldPng, newPng);

        using var http = new HttpClient(new AsyncHttp(async (req, cancel) =>
        {
            string path = req.RequestUri!.AbsolutePath;
            string q = req.RequestUri.Query;
            if (path.EndsWith("/KS-A222-2222/thumbnail", StringComparison.Ordinal))
            {
                await releaseOldThumb.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(oldPng) };
            }
            if (path.EndsWith("/KS-B333-3333/thumbnail", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(newPng) };
            if (q.Contains("q=old", StringComparison.Ordinal))
            {
                await releaseOldPage.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                return JsonResponse(HttpStatusCode.OK, "{\"blueprints\":[" + EntryJson("KS-A222-2222", "Old Result") + "],\"page\":1,\"more\":false}");
            }
            if (q.Contains("q=new", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, "{\"blueprints\":[" + EntryJson("KS-B333-3333", "New Result") + "],\"page\":1,\"more\":false}");
            return JsonResponse(HttpStatusCode.OK, "{\"blueprints\":[],\"page\":1,\"more\":false}");
        }));

        var session = new PanelSessionTests.Session();
        using var actions = new SharePanelActions(session, new(http), root, Path.Combine(root, "exports"), new Desktop());
        using var panel = new ShaperPanel(session) { BlueprintActionsOverride = actions };
        panel.OpenJob("blueprints");
        panel.Blueprints.Tab = BlueprintTab.Gallery;

        // Start slow "old" search, then supersede immediately with fast "new" search
        panel.SetBlueprintSearch("old");
        panel.SetBlueprintSearch("new");
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Any(c => c.Name == "New Result") && panel.GalleryPictureBytes("KS-B333-3333") is not null);

        // Release stale page and stale thumbnail out of order
        releaseOldPage.TrySetResult();
        releaseOldThumb.TrySetResult();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        panel.Tick();

        var only = Assert.Single(panel.Blueprints.Items);
        Assert.Equal("New Result", only.Name);
        Assert.Equal(newPng, panel.GalleryPictureBytes("KS-B333-3333"));
        Assert.Null(panel.GalleryPictureBytes("KS-A222-2222"));

        // Case 2: Old page already arrived and its thumbnail is in-flight when a newer search supersedes it
        var oldThumbStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseInFlightThumb = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var thumbHttp = new HttpClient(new AsyncHttp(async (req, _) =>
        {
            string path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/KS-C444-2222/thumbnail", StringComparison.Ordinal))
            {
                oldThumbStarted.TrySetResult();
                await releaseInFlightThumb.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(oldPng) };
            }
            if (path.EndsWith("/KS-D555-3333/thumbnail", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(newPng) };
            if (req.RequestUri.Query.Contains("q=stale", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, "{\"blueprints\":[" + EntryJson("KS-C444-2222", "Stale Card") + "],\"page\":1,\"more\":false}");
            return JsonResponse(HttpStatusCode.OK, "{\"blueprints\":[" + EntryJson("KS-D555-3333", "Fresh Card") + "],\"page\":1,\"more\":false}");
        }));
        using var thumbActions = new SharePanelActions(session, new(thumbHttp), root, Path.Combine(root, "exports"), new Desktop());
        using var thumbPanel = new ShaperPanel(session) { BlueprintActionsOverride = thumbActions };
        thumbPanel.OpenJob("blueprints");
        thumbPanel.Blueprints.Tab = BlueprintTab.Gallery;
        thumbPanel.SetBlueprintSearch("stale");
        await oldThumbStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // Supersede while KS-C444-2222 thumbnail is still mid-flight
        thumbPanel.SetBlueprintSearch("fresh");
        await WaitUntilAsync(thumbPanel, () => thumbPanel.Blueprints.Items.Any(c => c.Code == "KS-D555-3333") && thumbPanel.GalleryPictureBytes("KS-D555-3333") is not null);
        releaseInFlightThumb.TrySetResult();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        thumbPanel.Tick();
        Assert.Equal("KS-D555-3333", Assert.Single(thumbPanel.Blueprints.Items).Code);
        Assert.Null(thumbPanel.GalleryPictureBytes("KS-C444-2222"));
        Assert.Equal(newPng, thumbPanel.GalleryPictureBytes("KS-D555-3333"));

        // Also verify SharePanelActions.Browse keeps newer search authoritative across delayed page & thumbnail
        var releaseShareOld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var shareHttp = new HttpClient(new AsyncHttp(async (req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/thumbnail", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(req.RequestUri.AbsolutePath.Contains("A222") ? oldPng : newPng) };
            if (req.RequestUri.Query.Contains("q=old", StringComparison.Ordinal))
            {
                await releaseShareOld.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                return JsonResponse(HttpStatusCode.OK, "{\"blueprints\":[" + EntryJson("KS-A222-2222", "Old Share") + "],\"page\":1,\"more\":false}");
            }
            return JsonResponse(HttpStatusCode.OK, "{\"blueprints\":[" + EntryJson("KS-B333-3333", "New Share") + "],\"page\":1,\"more\":false}");
        }));
        using var shareActions = new SharePanelActions(session, new(shareHttp), root, Path.Combine(root, "exports"), new Desktop());
        shareActions.Browse("old");
        shareActions.Browse("new");
        await shareActions.BrowseCompletion.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        releaseShareOld.TrySetResult();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal("KS-B333-3333", Assert.Single(shareActions.CurrentPage.Items).Code);
        Assert.True(shareActions.CurrentPictures.ContainsKey("KS-B333-3333"));
        Assert.False(shareActions.CurrentPictures.ContainsKey("KS-A222-2222"));
    }

    [Fact]
    public async Task Expired_removed_and_hidden_items_block_download_thumbnail_and_placement_while_keeping_local_copy()
    {
        var requestedPaths = new ConcurrentBag<string>();
        const string expiredCode = "KS-EX22-3333";
        const string removedCode = "KS-RM22-4444";
        const string hiddenCode = "KS-HD22-5555";

        // Pre-save a local copy of expiredCode to prove expiry on Crucible never deletes or hides the player's saved copy
        byte[] savedLocalBytes = MakeSchematicBytes("Saved Before Expiry", "Mina", withTerrain: false);
        string localPath = SharePersonalFiles.Save(root, expiredCode, savedLocalBytes, CancellationToken.None);
        BlueprintProvenance.Write(localPath, new BlueprintSourceRecord(
            expiredCode, BlueprintProvenance.Sha256Hex(savedLocalBytes), "Mina", "u-mina", "Saved Before Expiry",
            BlueprintProvenance.OriginCrucible, null, DateTimeOffset.UtcNow));

        using var http = new HttpClient(new AsyncHttp((req, _) =>
        {
            string path = req.RequestUri!.AbsolutePath;
            requestedPaths.Add(path);
            if (path.EndsWith("/" + expiredCode, StringComparison.Ordinal))
                return Task.FromResult(JsonResponse(HttpStatusCode.Gone, """{"error":"expired","message":"Expired."}"""));
            if (path.EndsWith("/" + removedCode, StringComparison.Ordinal))
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, "{\"blueprint\":" + EntryJson(removedCode, "Removed Keep", state: "removed") + "}"));
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, "{\"blueprints\":[" +
                EntryJson(removedCode, "Removed Keep", state: "removed") + "," +
                EntryJson(hiddenCode, "Hidden Keep", state: "hidden") + "," +
                EntryJson(expiredCode, "Expired Keep", state: "expired") +
                "],\"page\":1,\"more\":false}"));
        }));

        var session = new PanelSessionTests.Session();
        using var actions = new SharePanelActions(session, new(http), root, Path.Combine(root, "exports"), new Desktop());
        using var panel = new ShaperPanel(session) { BlueprintActionsOverride = actions };
        panel.SetLibraryDirectory(root);
        panel.OpenJob("blueprints");
        panel.Blueprints.Tab = BlueprintTab.Gallery;
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 3);

        // Unavailable items never request thumbnails, downloads, or placements
        foreach (string code in new[] { removedCode, hiddenCode, expiredCode })
        {
            panel.Blueprints.Select("code:" + code);
            Assert.True(panel.Blueprints.Selected!.IsUnavailable);
            Assert.False(panel.RunBlueprintAction(BlueprintAction.SaveToPc));
            Assert.False(panel.RunBlueprintAction(BlueprintAction.Place));
        }
        Assert.DoesNotContain(requestedPaths, p => p.EndsWith("/thumbnail", StringComparison.Ordinal));
        Assert.DoesNotContain(requestedPaths, p => p.EndsWith("/file", StringComparison.Ordinal));
        Assert.DoesNotContain(session.Sent, r => r.Op is "schem" or "paste" or "share.transfer" && r.Args.GetString("action") == "begin");

        // Direct lookup of an expired code (HTTP 410) keeps and selects the existing saved local copy
        Assert.True(panel.LookupBlueprintCode(expiredCode));
        await WaitUntilAsync(panel, () => !panel.GalleryLoading && panel.Blueprints.Selected?.Source == BlueprintSource.ThisPc);
        Assert.Equal(localPath, panel.Blueprints.Selected!.Local!.Path);
        Assert.Equal(savedLocalBytes, File.ReadAllBytes(localPath));
    }

    [Fact]
    public async Task Existing_local_copy_of_same_version_opens_preview_and_places_without_duplicate_or_redownload()
    {
        int fileDownloads = 0;
        const string code = "KS-7H2K-9M3P";
        byte[] bytes = MakeSchematicBytes("River Mill", "Mina", withTerrain: false);
        string sha = BlueprintProvenance.Sha256Hex(bytes);

        using var http = new HttpClient(new AsyncHttp((req, _) =>
        {
            string path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/file", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref fileDownloads);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
            }
            if (path.EndsWith("/thumbnail", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(BlueprintPicturesTests.Tavern()) });
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, "{\"blueprints\":[" +
                EntryJson(code, "River Mill", author: "Mina", authorId: "u-mina", sha256: sha, hasTerrain: null) +
                "],\"page\":1,\"more\":false}"));
        }));

        var session = new PanelSessionTests.Session();
        using var actions = new SharePanelActions(session, new(http), root, Path.Combine(root, "exports"), new Desktop());
        using var panel = new ShaperPanel(session) { BlueprintActionsOverride = actions };
        panel.SetLibraryDirectory(root);
        panel.OpenJob("blueprints");
        panel.Blueprints.Tab = BlueprintTab.Gallery;
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 1);

        // First SaveToPc downloads once and writes KS-7H2K-9M3P.kschem + provenance sidecar
        panel.Blueprints.Select("code:" + code);
        Assert.True(panel.RunBlueprintAction(BlueprintAction.SaveToPc));
        await WaitUntilAsync(panel, () => Directory.GetFiles(root, "*.kschem").Length == 1 && panel.Blueprints.Selected?.LocalMatch == BlueprintLocalMatchKind.SameVersion);
        Assert.Equal(1, Volatile.Read(ref fileDownloads));
        Assert.Equal(false, panel.Blueprints.Selected!.HasTerrain); // filled accurately from local same-version copy

        // Duplicate SaveToPc: zero extra download, zero duplicate file
        Assert.True(panel.RunBlueprintAction(BlueprintAction.SaveToPc));
        panel.Tick();
        Assert.Equal(1, Volatile.Read(ref fileDownloads));
        Assert.Single(Directory.GetFiles(root, "*.kschem"));

        // Place it on the same-version Crucible card: opens placement preview directly from local copy without re-downloading
        Assert.True(panel.RunBlueprintAction(BlueprintAction.Place));
        await DriveUploadAndLoadAsync(panel, actions, session);
        Assert.Equal(1, Volatile.Read(ref fileDownloads));
        Assert.Single(Directory.GetFiles(root, "*.kschem"));
        Assert.NotNull(panel.ArmedTool);
        Assert.Contains("River Mill", panel.ArmedTool!.Name);

        // Also test deduplication when Crucible metadata omits sha256 (SameCodeUnverified): compares downloaded hash and creates no duplicate
        var lib = new SchematicLibrary(root);
        lib.Rescan();
        var noHashEntry = new ShareGalleryEntry(code, "River Mill", "Mina", new(2, 1, 1), 0, ["house"], 5);
        var dedupResult = await actions.ImportFromCrucibleAsync(noHashEntry, code, lib.Entries, BlueprintImportConflictMode.Ask, cancel: TestContext.Current.CancellationToken);
        Assert.Equal(BlueprintImportOutcomeKind.AlreadySameVersion, dedupResult.Kind);
        Assert.Single(Directory.GetFiles(root, "*.kschem"));
    }

    [Fact]
    public async Task Changed_crucible_version_and_local_edits_require_explicit_choice_and_preserve_ownership()
    {
        const string code = "KS-8J3M-4N5P";
        byte[] v1 = MakeSchematicBytes("Harbor House", "Mina", withTerrain: false, blockMaterial: 140);
        byte[] v2 = MakeSchematicBytes("Harbor House v2", "Mina", withTerrain: true, blockMaterial: 145);
        byte[] localEdit = MakeSchematicBytes("My Custom Harbor", "PlayerOne", withTerrain: false, blockMaterial: 150);
        string shaV1 = BlueprintProvenance.Sha256Hex(v1);
        string shaV2 = BlueprintProvenance.Sha256Hex(v2);

        byte[] remoteBytes = v2;
        string remoteSha = shaV2;
        using var http = new HttpClient(new AsyncHttp((req, _) =>
        {
            string path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/file", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(remoteBytes) });
            if (path.EndsWith("/thumbnail", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(BlueprintPicturesTests.Tavern()) });
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, "{\"blueprints\":[" +
                EntryJson(code, "Harbor House v2", author: "Mina", authorId: "u-mina", sha256: remoteSha, hasTerrain: true) +
                "],\"page\":1,\"more\":false}"));
        }));

        // Save unedited v1 import with provenance
        string v1Path = SharePersonalFiles.Save(root, code, v1, CancellationToken.None);
        BlueprintProvenance.Write(v1Path, new BlueprintSourceRecord(
            code, shaV1, "Mina", "u-mina", "Harbor House", BlueprintProvenance.OriginCrucible, null, DateTimeOffset.UtcNow));

        var session = new PanelSessionTests.Session();
        using var actions = new SharePanelActions(session, new(http), root, Path.Combine(root, "exports"), new Desktop());
        using var panel = new ShaperPanel(session) { BlueprintActionsOverride = actions };
        panel.SetLibraryDirectory(root);
        panel.OpenJob("blueprints");
        panel.Blueprints.Tab = BlueprintTab.Gallery;
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 1 && panel.Blueprints.Items[0].LocalMatch == BlueprintLocalMatchKind.RemoteChanged); // the saved file is read in the background

        panel.Blueprints.Select("code:" + code);
        Assert.Equal(BlueprintLocalMatchKind.RemoteChanged, panel.Blueprints.Selected!.LocalMatch);

        // Asking to save opens an explicit conflict prompt and leaves v1 untouched
        Assert.True(panel.RunBlueprintAction(BlueprintAction.SaveToPc));
        Assert.True(panel.HasPendingBlueprintConflict);
        Assert.Equal(v1, File.ReadAllBytes(v1Path));
        Assert.Single(Directory.GetFiles(root, "*.kschem"));

        // Explicit KeepLocal keeps v1 untouched
        Assert.True(panel.ResolveBlueprintConflict(BlueprintImportConflictMode.KeepLocal));
        Assert.False(panel.HasPendingBlueprintConflict);
        Assert.Equal(v1, File.ReadAllBytes(v1Path));

        // Now simulate a local player edit on v1Path (bytes no longer match provenance shaV1)
        File.WriteAllBytes(v1Path, localEdit);
        File.SetLastWriteTimeUtc(v1Path, DateTime.UtcNow.AddSeconds(2));
        panel.Blueprints.Tab = BlueprintTab.Gallery;
        panel.OpenJob("blueprints");
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Any(c => c.Code == code && c.LocalMatch == BlueprintLocalMatchKind.LocallyEdited));
        panel.Blueprints.Select("code:" + code);

        // Save triggers LocallyEdited conflict; choosing SaveAsNewCopy keeps local edits untouched and saves Crucible v2 separately
        Assert.True(panel.RunBlueprintAction(BlueprintAction.SaveToPc));
        Assert.True(panel.HasPendingBlueprintConflict);
        Assert.True(panel.ResolveBlueprintConflict(BlueprintImportConflictMode.SaveAsNewCopy));
        // Wait for the separate copy's provenance too: the save writes the file first, then its provenance, so a read in
        // between saw a null code on a busy runner (1.7.0 merge run 1221-120932-323027).
        await WaitUntilAsync(panel, () =>
        {
            var files = Directory.GetFiles(root, "*.kschem");
            return files.Length == 2 && files.Any(p => !string.Equals(Path.GetFullPath(p), Path.GetFullPath(v1Path), StringComparison.Ordinal)
                && BlueprintProvenance.TryRead(p)?.SourceSha256 == shaV2);
        });
        Assert.Equal(localEdit, File.ReadAllBytes(v1Path));
        string separate = Directory.GetFiles(root, "*.kschem").Single(p => !string.Equals(Path.GetFullPath(p), Path.GetFullPath(v1Path), StringComparison.Ordinal));
        Assert.Equal(v2, File.ReadAllBytes(separate));
        var separateProv = BlueprintProvenance.TryRead(separate);
        Assert.Equal(code, separateProv?.Code);
        Assert.Equal("Mina", separateProv?.Author);
        Assert.Equal(shaV2, separateProv?.SourceSha256);
    }

    [Fact]
    public async Task Missing_images_and_malformed_responses_degrade_cleanly_without_losing_cards_or_files()
    {
        byte[] validPng = BlueprintPicturesTests.Tavern();
        using var http = new HttpClient(new AsyncHttp((req, _) =>
        {
            string path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/KS-G222-2222/thumbnail", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(validPng) });
            if (path.EndsWith("/KS-M333-3333/thumbnail", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            if (path.EndsWith("/KS-BADP-4444/thumbnail", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3, 4]) });
            if (path.EndsWith("/KS-M555-5555", StringComparison.Ordinal))
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, "{\"blueprint\":" + EntryJson("KS-ZZZZ-9999", "Wrong Code") + "}"));
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, "{\"blueprints\":[" +
                EntryJson("KS-G222-2222", "Good Image") + "," +
                EntryJson("KS-M333-3333", "Missing Image") + "," +
                EntryJson("KS-BADP-4444", "Corrupt Image") +
                "],\"page\":1,\"more\":false}"));
        }));

        var session = new PanelSessionTests.Session();
        using var actions = new SharePanelActions(session, new(http), root, Path.Combine(root, "exports"), new Desktop());
        using var panel = new ShaperPanel(session) { BlueprintActionsOverride = actions };
        panel.OpenJob("blueprints");
        panel.Blueprints.Tab = BlueprintTab.Gallery;

        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 3 && panel.GalleryPictureBytes("KS-G222-2222") is not null);
        Assert.Equal(validPng, panel.GalleryPictureBytes("KS-G222-2222"));
        Assert.Null(panel.GalleryPictureBytes("KS-M333-3333"));
        Assert.Null(panel.GalleryPictureBytes("KS-BADP-4444"));

        // Spoofed/mismatched code response is rejected cleanly without replacing cards or creating files
        Assert.True(panel.LookupBlueprintCode("KS-M555-5555"));
        await WaitUntilAsync(panel, () => !panel.GalleryLoading && panel.BlueprintStatus.Length > 0);
        Assert.Null(panel.Blueprints.LookupCard);
        Assert.Equal(3, panel.Blueprints.Items.Count);
        Assert.Empty(Directory.GetFiles(root, "*.kschem"));

        // Malformed JSON variants throw InvalidDataException cleanly in ShareGalleryClient
        string[] malformedPages =
        [
            "not json",
            "[]",
            """{"blueprints":"not-an-array"}""",
            """{"blueprints":[{"code":"KS-7H2K-9M3P","name":"X","size":[1,2],"propCount":0,"tags":[],"downloads":0}]}""",
            """{"blueprints":[{"code":"KS-7H2K-9M3P","name":"X","size":[1,1,1],"propCount":-1,"tags":[],"downloads":0}]}""",
            """{"blueprints":[{"code":"KS-7H2K-9M3P","name":"X","size":[1,1,1],"propCount":0,"tags":[],"downloads":0,"sha256":"not-hex"}]}""",
            """{"blueprints":[{"code":"KS-7H2K-9M3P","name":"X","size":[1,1,1],"propCount":0,"tags":[],"downloads":0,"hasTerrain":"yes"}]}""",
            """{"blueprints":[],"more":"yes"}""",
        ];
        foreach (string bad in malformedPages)
        {
            using var badHttp = new HttpClient(new ShareTests.FakeHttp(_ => JsonResponse(HttpStatusCode.OK, bad)));
            await Assert.ThrowsAsync<InvalidDataException>(() => new ShareGalleryClient(badHttp).BrowseAsync("", null, 0, TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task Offline_reopening_preserves_local_library_provenance_terrain_and_code_lookup()
    {
        const string code = "KS-7H2K-9M3P";
        byte[] bytes = MakeSchematicBytes("Mountain Lodge", "", withTerrain: true);
        string savedPath = SharePersonalFiles.Save(root, code, bytes, CancellationToken.None);
        BlueprintProvenance.Write(savedPath, new BlueprintSourceRecord(
            code, BlueprintProvenance.Sha256Hex(bytes), "BuilderK", "u-k", "Mountain Lodge",
            BlueprintProvenance.OriginCrucible, DateTimeOffset.Parse("2026-12-15T10:00:00Z"), DateTimeOffset.UtcNow));

        // Simulate complete offline state: disconnected session and unreachable Crucible
        var offlineSession = new PanelSessionTests.Session { Connected = false };
        using var downHttp = new HttpClient(new AsyncHttp((_, _) => throw new HttpRequestException("offline")));
        using var actions = new SharePanelActions(offlineSession, new(downHttp), root, Path.Combine(root, "exports"), new Desktop());
        using var panel = new ShaperPanel(offlineSession) { BlueprintActionsOverride = actions };
        panel.SetLibraryDirectory(root);
        panel.OpenJob("blueprints");
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Any(c => c.Source == BlueprintSource.ThisPc));

        var localCard = Assert.Single(panel.Blueprints.Items, c => c.Source == BlueprintSource.ThisPc);
        Assert.Equal("Mountain Lodge", localCard.Name);
        Assert.Equal("BuilderK", localCard.Author); // preserved from provenance sidecar even though header author was empty
        Assert.Equal(code, localCard.Code);
        Assert.True(localCard.HasTerrain);
        Assert.NotNull(localCard.ThumbnailPng);

        // Searching by compact Crucible code offline finds the local copy
        panel.SetBlueprintSearch("ks7h2k9m3p");
        await WaitUntilAsync(panel, () => !panel.GalleryLoading);
        Assert.Contains(panel.Blueprints.Items, c => c.Key == localCard.Key);

        // Direct code lookup while offline falls back cleanly to the saved local copy
        Assert.True(panel.LookupBlueprintCode(code));
        await WaitUntilAsync(panel, () => !panel.GalleryLoading && panel.Blueprints.Selected?.Key == localCard.Key);

        // Placement while offline is denied cleanly with zero server messages
        Assert.False(panel.RunBlueprintAction(BlueprintAction.Place));
        Assert.Empty(offlineSession.Sent);
    }

    [Fact]
    public async Task Guest_can_browse_and_inspect_without_placing_publishing_mutating_world_or_uploading()
    {
        var uploads = new ConcurrentBag<string>();
        const string code = "KS-7H2K-9M3P";
        byte[] localBytes = MakeSchematicBytes("Guest Local Sample", "Mina", withTerrain: false);
        SharePersonalFiles.Save(root, "guest_sample", localBytes, CancellationToken.None);

        using var http = new HttpClient(new AsyncHttp((req, _) =>
        {
            if (req.Method == HttpMethod.Post) uploads.Add(req.RequestUri!.ToString());
            if (req.RequestUri!.AbsolutePath.EndsWith("/thumbnail", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(BlueprintPicturesTests.Tavern()) });
            if (req.RequestUri.AbsolutePath.EndsWith("/" + code, StringComparison.Ordinal))
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, "{\"blueprint\":" + EntryJson(code, "Plaza Fountain", author: "Mina", hasTerrain: false) + "}"));
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, "{\"blueprints\":[" + EntryJson(code, "Plaza Fountain", author: "Mina", hasTerrain: false) + "],\"page\":1,\"more\":false}"));
        }));

        // Guest grant: Blueprints browsing tab only; no Clipboard/Paste, no Import, no Share, no Admin
        var guestGrant = new ShaperGrant(true, false, "guest", ShaperTabs.Schematics, 0, 10, 0,
            OwnBasesOnly: true, Bases: false, Props: false, Import: false, Share: false,
            TemporaryDefault: false, HistoryEntries: 0, Text: "Browse only");
        Assert.True(ShaperJobs.Allowed(ShaperJobs.ById("blueprints")!, guestGrant));

        var session = new PanelSessionTests.Session { Grant = guestGrant };
        using var actions = new SharePanelActions(session, new(http), root, Path.Combine(root, "exports"), new Desktop());
        using var panel = new ShaperPanel(session) { BlueprintActionsOverride = actions };
        panel.SetLibraryDirectory(root);
        Assert.True(panel.OpenJob("blueprints"));
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Any(c => c.Source == BlueprintSource.Gallery) && panel.Blueprints.Items.Any(c => c.Source == BlueprintSource.ThisPc));

        // Guest can look up and inspect Crucible, local and server library cards
        Assert.True(panel.LookupBlueprintCode(code));
        await WaitUntilAsync(panel, () => panel.Blueprints.Selected?.Code == code && panel.GalleryPictureBytes(code) is not null);
        panel.Blueprints.SetServer(true, [new("town_hall", "Admin", 1024, 1)]);

        foreach (var card in panel.Blueprints.Items)
        {
            Assert.False(BlueprintBrowser.CanPlace(card, guestGrant, connected: true));
            panel.Blueprints.Select(card.Key);
            Assert.False(panel.RunBlueprintAction(BlueprintAction.Place));
            if (card.Source == BlueprintSource.ThisPc)
            {
                Assert.DoesNotContain(BlueprintAction.Share, BlueprintBrowser.Actions(card, guestGrant));
                Assert.False(panel.RunBlueprintAction(BlueprintAction.Share));
            }
        }
        Assert.Empty(uploads);
        Assert.Null(panel.ArmedTool);
        Assert.DoesNotContain(session.Sent, r => r.Op is "schem" or "paste" or "set");
        Assert.DoesNotContain(session.Sent, r => r.Op == "share.transfer" && r.Args.GetString("action") == "begin");

        // Server-side authorization independently refuses guest transfer/paste with zero world mutations
        var world = new FakeWorld();
        var registry = new OperationRegistry();
        var settings = new ShaperServerSettings();
        settings.Limited.Tabs = ["schematics"];
        settings.Limited.NoSchematicImport = true;
        settings.Limited.OwnBasesOnly = true;
        settings.Groups.Add("guest=limited");
        var services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => settings, registry);
        registry.Register(new ShareTransferOperation(services));
        registry.Register(new PasteOperation(new PropsBackendFake()));
        var perms = new FakePermissions();
        var guest = new EntityId(91);
        perms.Grant(guest, ShaperNodes.Use);
        perms.Groups[guest.Value] = ["guest"];
        var pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());

        var transferBegin = await pipe.Submit(new(guest, "Guest"), new(1, "share.transfer", null, new ShaperArgs().Set("action", "begin"), RequestFlags.None));
        Assert.False(transferBegin.Ok);
        Assert.Equal(RefusalCode.NoImport, transferBegin.Code);

        var pasteAttempt = await pipe.Submit(new(guest, "Guest"), new(2, "paste", null, new ShaperArgs(), RequestFlags.None));
        Assert.False(pasteAttempt.Ok);
        world.AssertUntouched();
    }

    [Fact]
    public async Task Terrain_detection_reports_true_for_terrain_false_for_blocks_only_and_propagates_to_server_previews()
    {
        byte[] withTerrain = MakeSchematicBytes("Hilltop", "Mina", withTerrain: true);
        byte[] blocksOnly = MakeSchematicBytes("BlocksOnly", "Mina", withTerrain: false);

        ShareFiles.Validate(withTerrain, out bool hasTerrainTrue);
        ShareFiles.Validate(blocksOnly, out bool hasTerrainFalse);
        Assert.True(hasTerrainTrue);
        Assert.False(hasTerrainFalse);

        string p1 = Path.Combine(root, "with_terrain.kschem");
        string p2 = Path.Combine(root, "blocks_only.kschem");
        File.WriteAllBytes(p1, withTerrain);
        File.WriteAllBytes(p2, blocksOnly);
        Assert.Equal(true, ShareFiles.TryDetectTerrain(p1));
        Assert.Equal(false, ShareFiles.TryDetectTerrain(p2));
        Assert.Null(ShareFiles.TryDetectTerrain(Path.Combine(root, "does_not_exist.kschem")));

        // Server picture response reports hasTerrain honestly
        var f = new ClipboardFixture();
        f.Services.Schematics.Accept(ClipboardFixture.Player, "hilltop", withTerrain);
        f.Services.Schematics.Accept(ClipboardFixture.Player, "blocks", blocksOnly);
        f.Services.Registry.Register(new ShareTransferOperation(f.Services));
        var r1 = await f.Run("share.transfer", "action=pull", "phase=picture", "name=hilltop");
        var r2 = await f.Run("share.transfer", "action=pull", "phase=picture", "name=blocks");
        Assert.True(r1.Ok && r1.Data!.Has("hasTerrain") && r1.Data.GetBool("hasTerrain"));
        Assert.True(r2.Ok && r2.Data!.Has("hasTerrain") && !r2.Data.GetBool("hasTerrain"));

        // Older server picture reply omitting hasTerrain leaves HasTerrain honestly null
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        panel.OpenJob("blueprints");
        panel.Blueprints.SetServer(false, [new("legacy", "Me", 0, 0)]);
        panel.Blueprints.Select("copy:legacy");
        panel.Tick();
        var req = session.Sent.Last(r => r.Args.GetString("phase") == "picture");
        session.Answer(req.Id, data: ShareTransferPages.Encode(new(0, BlueprintPicturesTests.Tavern())).Set("sizeX", 2).Set("sizeY", 1).Set("sizeZ", 1));
        panel.Tick();
        Assert.Null(panel.Blueprints.Selected!.HasTerrain);
    }

    private static string RealCrucibleBlueprintJson(
        string code,
        string name,
        string? authorName = "Lina",
        string? authorId = "123456789012345678",
        string[]? tags = null,
        int[]? size = null,
        int propCount = 2,
        string? sha256 = null,
        string visibility = "public",
        string? state = null,
        bool? underReview = null,
        string? expiresAt = null,
        string created = "2026-12-10T10:00:00.000Z",
        string updated = "2026-12-15T12:00:00.000Z")
    {
        var obj = new Dictionary<string, object?>
        {
            ["type"] = "blueprint",
            ["code"] = code,
            ["name"] = name,
            ["description"] = "Real Crucible blueprint payload",
            ["author"] = authorName is null ? null : new Dictionary<string, object?>
            {
                ["id"] = authorId ?? "",
                ["name"] = authorName,
                ["avatarUrl"] = "https://evil.example/avatar.png",
            },
            ["tags"] = tags ?? ["house"],
            ["size"] = size ?? [12, 8, 10],
            ["cells"] = 960,
            ["propCount"] = propCount,
            ["bytes"] = 512,
            ["sha256"] = sha256 ?? new string('a', 64),
            ["visibility"] = visibility,
            ["downloads"] = 14,
            ["upvotes"] = 5,
            ["comments"] = 1,
            ["created"] = created,
            ["updated"] = updated,
            ["url"] = "https://evil.example/kiln/crucible/blueprints/" + code,
            ["thumbnail"] = "https://evil.example/thumb.png",
            ["file"] = "https://evil.example/file.kschem",
        };
        if (state is not null) obj["state"] = state;
        if (underReview is not null) obj["underReview"] = underReview.Value;
        if (expiresAt is not null) obj["expiresAt"] = expiresAt;
        return JsonSerializer.Serialize(obj);
    }

    [Fact]
    public async Task Real_crucible_payload_shapes_handle_under_review_link_visibility_page_mismatch_and_impostor_builder_id()
    {
        var requestedHosts = new ConcurrentBag<string>();
        var requestedPaths = new ConcurrentBag<string>();
        const string linkCode = "KS-7H2K-9M3P";
        const string reviewCode = "KS-RV22-3333";
        const string linaCode = "KS-KN22-4444";
        const string impostorCode = "KS-MP22-5555";
        byte[] png = BlueprintPicturesTests.Tavern();

        using var http = new HttpClient(new AsyncHttp((req, _) =>
        {
            requestedHosts.Add(req.RequestUri!.Host);
            requestedPaths.Add(req.RequestUri.AbsolutePath);
            string path = req.RequestUri.AbsolutePath;
            if (path.EndsWith("/thumbnail", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(png) });
            if (path.EndsWith("/" + linkCode, StringComparison.Ordinal))
            {
                // Real Crucible non-owner lookup omits "state" and sets visibility="link"
                string single = "{\"blueprint\":" + RealCrucibleBlueprintJson(linkCode, "Link Villa", authorName: "Lina",
                    authorId: "123456789012345678", visibility: "link", state: null) + "}";
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, single));
            }
            if (req.RequestUri.Query.Contains("Lina", StringComparison.OrdinalIgnoreCase))
            {
                string body = "{\"blueprints\":[" +
                    RealCrucibleBlueprintJson(linaCode, "Lina Tower", authorName: "Lina", authorId: "123456789012345678") + "," +
                    // Anonymous/unlinked entry with same display name "Lina" and empty id "" must NOT match verified builder ID
                    RealCrucibleBlueprintJson(impostorCode, "Impostor Shed", authorName: "Lina", authorId: "") +
                    "],\"page\":1,\"more\":false,\"tags\":[\"house\",\"tower\"]}";
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, body));
            }
            string list = "{\"blueprints\":[" +
                RealCrucibleBlueprintJson(reviewCode, "Flagged Fort", authorName: "Mina", authorId: "222222222222222222",
                    visibility: "public", state: null, underReview: true, expiresAt: "2027-12-15T00:00:00.000Z") +
                "],\"page\":1,\"more\":false,\"tags\":[\"house\"]}";
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, list));
        }));

        var session = new PanelSessionTests.Session();
        using var actions = new SharePanelActions(session, new(http), root, Path.Combine(root, "exports"), new Desktop());
        using var panel = new ShaperPanel(session) { BlueprintActionsOverride = actions };
        panel.OpenJob("blueprints");
        panel.Blueprints.Tab = BlueprintTab.Gallery;
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Any(c => c.Code == reviewCode));

        // underReview=true without explicit state must mark card unavailable and skip thumbnail/download
        var flagged = panel.Blueprints.Items.Single(c => c.Code == reviewCode);
        Assert.True(flagged.IsUnavailable);
        Assert.Equal("hidden", flagged.CrucibleState);
        Assert.DoesNotContain(requestedPaths, p => p.Contains(reviewCode + "/thumbnail", StringComparison.Ordinal));

        // Real link-only lookup without "state" surfaces "link" visibility honestly and ignores external URLs
        Assert.True(panel.LookupBlueprintCode(linkCode));
        await WaitUntilAsync(panel, () => panel.Blueprints.Selected?.Code == linkCode && panel.GalleryPictureBytes(linkCode) is not null);
        Assert.Equal("link", panel.Blueprints.Selected!.CrucibleState);
        Assert.All(requestedHosts, h => Assert.Equal("frostdev.io", h));

        // Filtering by verified builder ID excludes anonymous/empty-id impostors sharing the display name
        Assert.True(panel.FilterBlueprintsByBuilder(panel.Blueprints.Selected!));
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Any(c => c.Code == linaCode));
        Assert.Single(panel.Blueprints.Items);
        Assert.DoesNotContain(panel.Blueprints.Items, c => c.Code == impostorCode);

        // Whitespace-only author reports missing attribution honestly
        var blankAuthor = new BlueprintCard("code:KS-2222-3333", BlueprintSource.Gallery, "Blank", "   ", "1 × 1 × 1 cells", "no props", [], 0);
        Assert.Equal(ShaperLocale.Get("panel.blueprints.author_unknown", blankAuthor.Badge), BlueprintBrowser.AttributionText(blankAuthor));

        // Mismatched or malformed "page" number in browse payload is rejected
        using var badPageNum = new HttpClient(new ShareTests.FakeHttp(_ => JsonResponse(HttpStatusCode.OK, """{"blueprints":[],"page":1,"more":false}""")));
        await Assert.ThrowsAsync<InvalidDataException>(() => new ShareGalleryClient(badPageNum).BrowseAsync("", null, 24, TestContext.Current.CancellationToken));
        using var badPageType = new HttpClient(new ShareTests.FakeHttp(_ => JsonResponse(HttpStatusCode.OK, """{"blueprints":[],"page":"two","more":false}""")));
        await Assert.ThrowsAsync<InvalidDataException>(() => new ShareGalleryClient(badPageType).BrowseAsync("", null, 0, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Load_more_clears_loading_status_and_builder_filtered_pagination_does_not_falsely_report_end()
    {
        byte[] png = BlueprintPicturesTests.Tavern();
        var otherPage1 = Enumerable.Range(0, 24)
            .Select(i => EntryJson(SyntheticCode(i), $"Lina Mention {i + 1:D2}", author: "OtherBuilder", authorId: "u-other"))
            .ToArray();
        var linaPage2 = Enumerable.Range(24, 3)
            .Select(i => EntryJson(SyntheticCode(i), $"Lina Real {i - 23}", author: "Lina", authorId: "u-lina"))
            .ToArray();

        using var http = new HttpClient(new AsyncHttp((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/thumbnail", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(png) });
            bool page2 = req.RequestUri.Query.Contains("page=2", StringComparison.Ordinal);
            string json = page2
                ? "{\"blueprints\":[" + string.Join(",", linaPage2) + "],\"page\":2,\"more\":false}"
                : "{\"blueprints\":[" + string.Join(",", otherPage1) + "],\"page\":1,\"more\":true}";
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, json));
        }));

        var session = new PanelSessionTests.Session();
        using var actions = new SharePanelActions(session, new(http), root, Path.Combine(root, "exports"), new Desktop());
        using var panel = new ShaperPanel(session) { BlueprintActionsOverride = actions };
        panel.OpenJob("blueprints");
        panel.Blueprints.Tab = BlueprintTab.Gallery;
        Assert.True(panel.FilterBlueprintsByBuilder("Lina", "u-lina"));

        // Page 1 had 0 matching items for Lina, but more=true so Load more is available
        await WaitUntilAsync(panel, () => !panel.GalleryLoading && panel.Blueprints.HasMoreGallery);
        Assert.Empty(panel.Blueprints.Items);

        // NextBlueprintPage loads page 2 -> 3 matching items appear on page 0; status must clear (not stuck on loading or false end)
        Assert.True(panel.NextBlueprintPage());
        await WaitUntilAsync(panel, () => !panel.GalleryLoading && panel.Blueprints.Items.Count == 3);
        Assert.Equal("", panel.BlueprintStatus);
        Assert.Equal("Lina Real 1", panel.Blueprints.PageItems[0].Name);
    }

    [Fact]
    public async Task Guest_cannot_load_list_on_crucible_or_place_after_mid_flight_permission_demotion()
    {
        const string code = "KS-7H2K-9M3P";
        byte[] bytes = MakeSchematicBytes("Guest Guard Build", "Mina", withTerrain: false);
        string localPath = SharePersonalFiles.Save(root, "guest_guard", bytes, CancellationToken.None);
        var localEntry = new SchematicLibraryEntry(localPath, "Guest Guard Build", new(2, 1, 1), 2, 0, "Mina", ["house"], null, null, bytes.Length, DateTime.UtcNow);

        // Guest with Import=true but NO Clipboard tab (cannot paste) and NO Share permission
        var browseOnlyImport = new ShaperGrant(true, false, "guest", ShaperTabs.Schematics, 0, 10, 0,
            OwnBasesOnly: true, Bases: false, Props: false, Import: true, Share: false,
            TemporaryDefault: false, HistoryEntries: 0, Text: "Browse only");
        var desktop = new Desktop();
        var session = new PanelSessionTests.Session { Grant = browseOnlyImport };
        using var noHttp = new HttpClient(new AsyncHttp((_, _) => throw new InvalidOperationException("No HTTP calls allowed.")));
        using var actions = new SharePanelActions(session, new(noHttp), root, Path.Combine(root, "exports"), desktop);

        actions.Load(localEntry);
        await actions.Completion;
        actions.Tick();
        Assert.Empty(session.Sent);

        // Even if Share was previously opened, ListOnCrucible must refuse without Grant.Share
        session.Grant = new PanelSessionTests.Session().Grant;
        actions.Share(localEntry);
        session.Grant = browseOnlyImport;
        actions.ListOnCrucible();
        await actions.Completion;
        Assert.Empty(desktop.Opened);
        Assert.Equal("", actions.PicturePath);

        // Mid-flight demotion while downloading a Crucible blueprint for Place must NOT upload or arm Paste
        var fetchStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFetch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var fetchHttp = new HttpClient(new AsyncHttp(async (req, _) =>
        {
            string path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/file", StringComparison.Ordinal))
            {
                fetchStarted.TrySetResult();
                await releaseFetch.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            }
            if (path.EndsWith("/thumbnail", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(BlueprintPicturesTests.Tavern()) };
            return JsonResponse(HttpStatusCode.OK, "{\"blueprints\":[" + EntryJson(code, "Demotion Build") + "],\"page\":1,\"more\":false}");
        }));

        string subRoot = Path.Combine(root, "demote");
        Directory.CreateDirectory(subRoot);
        var demoteSession = new PanelSessionTests.Session();
        using var demoteActions = new SharePanelActions(demoteSession, new(fetchHttp), subRoot, Path.Combine(subRoot, "exports"), new Desktop());
        using var panel = new ShaperPanel(demoteSession) { BlueprintActionsOverride = demoteActions };
        panel.SetLibraryDirectory(subRoot);
        panel.OpenJob("blueprints");
        panel.Blueprints.Tab = BlueprintTab.Gallery;
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Any(c => c.Code == code));

        panel.Blueprints.Select("code:" + code);
        demoteSession.Sent.Clear();
        Assert.True(panel.RunBlueprintAction(BlueprintAction.Place));
        await fetchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // Demote player to browse-only guest before the file download returns
        demoteSession.Grant = browseOnlyImport with { Import = false };
        releaseFetch.TrySetResult();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        await WaitUntilAsync(panel, () => Directory.GetFiles(subRoot, "*.kschem").Length == 1 && !panel.BlueprintStatus.Equals("", StringComparison.Ordinal));
        demoteActions.Tick();
        panel.Tick();

        Assert.Null(panel.ArmedTool);
        Assert.DoesNotContain(demoteSession.Sent, r => r.Op is "share.transfer" or "schem" or "paste");
    }

    [Fact]
    public async Task Stale_lookup_updated_thumbnails_conflict_fallback_and_rapid_cancellations_stay_clean()
    {
        const string code = "KS-V222-2222";
        const string missingCode = "KS-MS22-3333";
        const string hiddenCode = "KS-HD22-4444";
        byte[] png1 = ShaperPanel.ShapeThumbnail(ShapeChoices.All[0]);
        byte[] png2 = BlueprintPicturesTests.Tavern();
        Assert.NotEqual(png1, png2);

        // Local copy for hiddenCode so 409 Conflict lookup falls back cleanly
        byte[] hiddenLocal = MakeSchematicBytes("Saved Under Review", "Mina", withTerrain: false);
        string hiddenPath = SharePersonalFiles.Save(root, hiddenCode, hiddenLocal, CancellationToken.None);
        BlueprintProvenance.Write(hiddenPath, new BlueprintSourceRecord(
            hiddenCode, BlueprintProvenance.Sha256Hex(hiddenLocal), "Mina", "u-mina", "Saved Under Review",
            BlueprintProvenance.OriginCrucible, null, DateTimeOffset.UtcNow));

        int round = 1;
        using var http = new HttpClient(new AsyncHttp((req, _) =>
        {
            string path = req.RequestUri!.AbsolutePath;
            int r = Volatile.Read(ref round);
            if (path.EndsWith("/" + code + "/thumbnail", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(r == 1 ? png1 : png2) });
            if (path.EndsWith("/" + code, StringComparison.Ordinal))
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, "{\"blueprint\":" + EntryJson(code, "Updatable Build", sha256: new string(r == 1 ? '1' : '2', 64)) + "}"));
            if (path.EndsWith("/" + missingCode, StringComparison.Ordinal))
                return Task.FromResult(JsonResponse(HttpStatusCode.NotFound, """{"error":"not-found","message":"Not found."}"""));
            if (path.EndsWith("/" + hiddenCode, StringComparison.Ordinal))
                return Task.FromResult(JsonResponse(HttpStatusCode.Conflict, """{"error":"under-review","message":"Under review."}"""));
            string entry = r switch
            {
                1 => EntryJson(code, "Updatable Build v1", sha256: new string('1', 64)),
                2 => EntryJson(code, "Updatable Build v2", sha256: new string('2', 64)),
                _ => EntryJson(code, "Updatable Build Removed", sha256: new string('2', 64), state: "removed"),
            };
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, "{\"blueprints\":[" + entry + "],\"page\":1,\"more\":false}"));
        }));

        var session = new PanelSessionTests.Session();
        using var actions = new SharePanelActions(session, new(http), root, Path.Combine(root, "exports"), new Desktop());
        using var panel = new ShaperPanel(session) { BlueprintActionsOverride = actions };
        panel.SetLibraryDirectory(root);
        panel.OpenJob("blueprints");
        panel.Blueprints.Tab = BlueprintTab.Gallery;
        await WaitUntilAsync(panel, () => panel.GalleryPictureBytes(code) is not null);
        Assert.Equal(png1, panel.GalleryPictureBytes(code));

        // Blueprint updates on Crucible (new sha256) -> refresh fetches updated thumbnail png2
        Volatile.Write(ref round, 2);
        panel.OpenJob("blueprints");
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Any(c => c.Name == "Updatable Build v2") &&
            panel.GalleryPictureBytes(code) is { } b && b.SequenceEqual(png2));

        // Blueprint later becomes removed -> stale Crucible thumbnail is evicted
        Volatile.Write(ref round, 3);
        panel.OpenJob("blueprints");
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Any(c => c.Name == "Updatable Build Removed"));
        Assert.Null(panel.GalleryPictureBytes(code));

        // Direct lookup succeeds, then a second lookup fails with 404 -> stale LookupCard is cleared
        Assert.True(panel.LookupBlueprintCode(code));
        await WaitUntilAsync(panel, () => !panel.GalleryLoading && panel.Blueprints.LookupCard?.Code == code);
        Assert.True(panel.LookupBlueprintCode(missingCode));
        await WaitUntilAsync(panel, () => !panel.GalleryLoading && panel.BlueprintStatus.Length > 0);
        Assert.Null(panel.Blueprints.LookupCard);

        // 409 Conflict (under-review) direct lookup falls back to saved local copy
        Assert.True(panel.LookupBlueprintCode(hiddenCode));
        await WaitUntilAsync(panel, () => !panel.GalleryLoading && panel.Blueprints.Selected?.Source == BlueprintSource.ThisPc);
        Assert.Equal(hiddenPath, panel.Blueprints.Selected!.Local!.Path);

        // Rapid search bursts must never throw ObjectDisposedException from CTS disposal races
        for (int i = 0; i < 12; i++)
            panel.SetBlueprintSearch("burst-" + i);
        await WaitUntilAsync(panel, () => !panel.GalleryLoading);

        // Stale results arriving during the 400 ms search debounce window must be dropped
        long nowMs = 1000;
        var slowOldStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSlowOld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var debounceHttp = new HttpClient(new AsyncHttp(async (req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/thumbnail", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(png2) };
            if (req.RequestUri.Query.Contains("q=castle", StringComparison.Ordinal))
            {
                slowOldStarted.TrySetResult();
                await releaseSlowOld.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                return JsonResponse(HttpStatusCode.OK, "{\"blueprints\":[" + EntryJson("KS-CA22-2222", "Stale Castle") + "],\"page\":1,\"more\":false}");
            }
            if (req.RequestUri.Query.Contains("q=tower", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, "{\"blueprints\":[" + EntryJson("KS-TW22-3333", "Fresh Tower") + "],\"page\":1,\"more\":false}");
            return JsonResponse(HttpStatusCode.OK, "{\"blueprints\":[],\"page\":1,\"more\":false}");
        }));
        using var debounceActions = new SharePanelActions(session, new(debounceHttp), root, Path.Combine(root, "exports"), new Desktop());
        using var debouncePanel = new ShaperPanel(session) { BlueprintActionsOverride = debounceActions, Clock = () => nowMs };
        debouncePanel.OpenJob("blueprints");
        debouncePanel.Blueprints.Tab = BlueprintTab.Gallery;
        debouncePanel.SetBlueprintSearch("castle");
        await slowOldStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // Queue debounced search "tower" while "castle" is still in flight; release "castle" BEFORE debounce fires
        Assert.True(debouncePanel.QueueBlueprintSearch("tower"));
        releaseSlowOld.TrySetResult();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        debouncePanel.Tick();
        Assert.Empty(debouncePanel.Blueprints.Items); // stale "castle" did NOT land during debounce!

        // Advance clock past 400 ms debounce -> "tower" loads cleanly
        nowMs = 1500;
        await WaitUntilAsync(debouncePanel, () => debouncePanel.Blueprints.Items.Any(c => c.Code == "KS-TW22-3333"));
        Assert.Equal("KS-TW22-3333", Assert.Single(debouncePanel.Blueprints.Items).Code);
    }

    [Fact]
    public async Task Edits_while_fetching_and_during_conflict_prompt_are_never_overwritten()
    {
        const string newCode = "KS-ED22-3333";
        const string editCode = "KS-ED22-2222";
        byte[] remoteNew = MakeSchematicBytes("Remote New", "Mina", withTerrain: false, blockMaterial: 140);
        byte[] playerCreated = MakeSchematicBytes("Player New", "PlayerOne", withTerrain: true, blockMaterial: 155);
        byte[] v1 = MakeSchematicBytes("Harbor AA", "Mina", withTerrain: false, blockMaterial: 140);
        byte[] sameLenEdit = MakeSchematicBytes("Harbor BB", "Mina", withTerrain: false, blockMaterial: 141);
        byte[] v2 = MakeSchematicBytes("Harbor CC", "Mina", withTerrain: true, blockMaterial: 145);

        // Case A: File created on disk WHILE FetchAsync is in flight
        var fetchAStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFetchA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var httpA = new HttpClient(new AsyncHttp(async (req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/file", StringComparison.Ordinal))
            {
                fetchAStarted.TrySetResult();
                await releaseFetchA.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(remoteNew) };
            }
            return JsonResponse(HttpStatusCode.NotFound, "{}");
        }));

        string dirA = Path.Combine(root, "edit-fetch-a");
        Directory.CreateDirectory(dirA);
        using var actionsA = new SharePanelActions(new PanelSessionTests.Session(), new(httpA), dirA, Path.Combine(dirA, "exports"), new Desktop());
        var taskA = actionsA.ImportFromCrucibleAsync(null, newCode, [], BlueprintImportConflictMode.Ask, cancel: TestContext.Current.CancellationToken);
        await fetchAStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        string createdPath = SharePersonalFiles.Save(dirA, newCode, playerCreated, CancellationToken.None);
        releaseFetchA.TrySetResult();
        var resA = await taskA;
        Assert.Equal(BlueprintImportOutcomeKind.ConflictPending, resA.Kind);
        Assert.Equal(BlueprintLocalMatchKind.LocallyEdited, resA.MatchKind);
        Assert.Equal(playerCreated, File.ReadAllBytes(createdPath));

        // Case B: Same-length, same-mtime edit while FetchAsync is in flight
        string dirB = Path.Combine(root, "edit-fetch-b");
        Directory.CreateDirectory(dirB);
        string v1Path = SharePersonalFiles.Save(dirB, editCode, v1, CancellationToken.None);
        BlueprintProvenance.Write(v1Path, new BlueprintSourceRecord(
            editCode, BlueprintProvenance.Sha256Hex(v1), "Mina", "u-mina", "Harbor AA", BlueprintProvenance.OriginCrucible, null, DateTimeOffset.UtcNow));
        DateTime fixedMtime = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(v1Path, fixedMtime);

        var libB = new SchematicLibrary(dirB);
        libB.Rescan();
        var fetchBStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFetchB = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var httpB = new HttpClient(new AsyncHttp(async (req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/file", StringComparison.Ordinal))
            {
                fetchBStarted.TrySetResult();
                await releaseFetchB.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(v2) };
            }
            return JsonResponse(HttpStatusCode.OK, "{\"blueprints\":[" +
                EntryJson(editCode, "Harbor CC", author: "Mina", sha256: BlueprintProvenance.Sha256Hex(v2)) + "],\"page\":1,\"more\":false}");
        }));

        using var actionsB = new SharePanelActions(new PanelSessionTests.Session(), new(httpB), dirB, Path.Combine(dirB, "exports"), new Desktop());
        // Prime LocalIndex cache with pre-fetch v1 entry
        Assert.Equal(BlueprintProvenance.Sha256Hex(v1), actionsB.LocalIndex.Inspect(libB.Entries[0])!.FileSha256);

        var taskB = actionsB.ImportFromCrucibleAsync(null, editCode, libB.Entries, BlueprintImportConflictMode.Ask, cancel: TestContext.Current.CancellationToken);
        await fetchBStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // Overwrite with same-length bytes AND identical timestamp while fetch is in flight
        Assert.Equal(v1.Length, sameLenEdit.Length);
        File.WriteAllBytes(v1Path, sameLenEdit);
        File.SetLastWriteTimeUtc(v1Path, fixedMtime);
        releaseFetchB.TrySetResult();
        var resB = await taskB;
        Assert.Equal(BlueprintImportOutcomeKind.ConflictPending, resB.Kind);
        Assert.Equal(BlueprintLocalMatchKind.LocallyEdited, resB.MatchKind);
        Assert.Equal(sameLenEdit, File.ReadAllBytes(v1Path));

        // Case C: File edited while conflict prompt is open -> ReplaceExisting must NOT destroy the new edit
        string dirC = Path.Combine(root, "edit-conflict-c");
        Directory.CreateDirectory(dirC);
        string cPath = SharePersonalFiles.Save(dirC, editCode, v1, CancellationToken.None);
        BlueprintProvenance.Write(cPath, new BlueprintSourceRecord(
            editCode, BlueprintProvenance.Sha256Hex(v1), "Mina", "u-mina", "Harbor AA", BlueprintProvenance.OriginCrucible, null, DateTimeOffset.UtcNow));
        File.SetLastWriteTimeUtc(cPath, fixedMtime);

        using var httpC = new HttpClient(new AsyncHttp((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/file", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(v2) });
            if (req.RequestUri.AbsolutePath.EndsWith("/thumbnail", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(BlueprintPicturesTests.Tavern()) });
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, "{\"blueprints\":[" +
                EntryJson(editCode, "Harbor CC", author: "Mina", sha256: BlueprintProvenance.Sha256Hex(v2)) + "],\"page\":1,\"more\":false}"));
        }));
        var sessionC = new PanelSessionTests.Session();
        using var actionsC = new SharePanelActions(sessionC, new(httpC), dirC, Path.Combine(dirC, "exports"), new Desktop());
        using var panelC = new ShaperPanel(sessionC) { BlueprintActionsOverride = actionsC };
        panelC.SetLibraryDirectory(dirC);
        panelC.OpenJob("blueprints");
        panelC.Blueprints.Tab = BlueprintTab.Gallery;
        await WaitUntilAsync(panelC, () => panelC.Blueprints.Items.Any(c => c.Code == editCode && c.LocalMatch == BlueprintLocalMatchKind.RemoteChanged));

        panelC.Blueprints.Select("code:" + editCode);
        Assert.True(panelC.RunBlueprintAction(BlueprintAction.SaveToPc));
        Assert.True(panelC.HasPendingBlueprintConflict);

        // Player edits file on disk before confirming "Update mine" (ReplaceExisting)
        File.WriteAllBytes(cPath, sameLenEdit);
        File.SetLastWriteTimeUtc(cPath, fixedMtime);

        Assert.True(panelC.ResolveBlueprintConflict(BlueprintImportConflictMode.ReplaceExisting));
        await WaitUntilAsync(panelC, () => panelC.HasPendingBlueprintConflict);
        Assert.Equal(sameLenEdit, File.ReadAllBytes(cPath));
    }

    [Fact]
    public async Task Replacements_preserve_unrelated_player_files_non_safename_copies_and_unindexed_site_files()
    {
        const string code = "KS-RP22-4444";
        const string siteCode = "KS-ST22-5555";
        byte[] v1 = MakeSchematicBytes("Harbor v1", "Mina", withTerrain: false, blockMaterial: 140);
        byte[] v2 = MakeSchematicBytes("Harbor v2", "Mina", withTerrain: true, blockMaterial: 145);
        byte[] v3 = MakeSchematicBytes("Harbor v3", "Mina", withTerrain: true, blockMaterial: 148);
        byte[] playerUnrelated = MakeSchematicBytes("My Own Castle", "PlayerOne", withTerrain: false, blockMaterial: 160);

        // Case A: Non-SafeName imported file ("My Harbor.kschem") + unrelated player file at KS-RP22-4444.kschem
        string dirA = Path.Combine(root, "replace-nonsafe");
        Directory.CreateDirectory(dirA);
        string renamedImport = Path.Combine(dirA, "My Harbor.kschem");
        File.WriteAllBytes(renamedImport, v1);
        BlueprintProvenance.Write(renamedImport, new BlueprintSourceRecord(
            code, BlueprintProvenance.Sha256Hex(v1), "Mina", "u-mina", "Harbor v1", BlueprintProvenance.OriginCrucible, null, DateTimeOffset.UtcNow));
        string unrelatedPlayerPath = Path.Combine(dirA, code + ".kschem");
        File.WriteAllBytes(unrelatedPlayerPath, playerUnrelated); // NO provenance: player's own file!

        using var httpA = new HttpClient(new AsyncHttp((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/file", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(v2) });
            return Task.FromResult(JsonResponse(HttpStatusCode.NotFound, "{}"));
        }));
        using var actionsA = new SharePanelActions(new PanelSessionTests.Session(), new(httpA), dirA, Path.Combine(dirA, "exports"), new Desktop());
        var libA = new SchematicLibrary(dirA);
        libA.Rescan();
        var remoteEntry = new ShareGalleryEntry(code, "Harbor v2", "Mina", new(2, 1, 1), 0, ["house"], 5) { Sha256 = BlueprintProvenance.Sha256Hex(v2) };
        var resA = await actionsA.ImportFromCrucibleAsync(remoteEntry, code, libA.Entries, BlueprintImportConflictMode.ReplaceExisting, cancel: TestContext.Current.CancellationToken);
        Assert.Equal(BlueprintImportOutcomeKind.UpdatedExisting, resA.Kind);
        Assert.Equal(Path.GetFullPath(renamedImport), Path.GetFullPath(resA.SavedPath!));
        Assert.Equal(v2, File.ReadAllBytes(renamedImport));
        Assert.Equal(BlueprintProvenance.Sha256Hex(v2), BlueprintProvenance.TryRead(renamedImport)?.SourceSha256);
        Assert.Equal(playerUnrelated, File.ReadAllBytes(unrelatedPlayerPath)); // Unrelated player file untouched!

        // Case B: Unindexed KLSITE v1 player file at KS-ST22-5555.kschem must NOT be silently overwritten
        string dirB = Path.Combine(root, "replace-klsite");
        Directory.CreateDirectory(dirB);
        var siteClip = new KilnShaper.Core.Clipboard.CellClipboard(2, 1, 1,
            [new KilnShaper.Core.Cell(Voxel.Of(140, 200).Raw, true), new KilnShaper.Core.Cell(Voxel.Of(140, 200).Raw, true)], []);
        var site = KilnShaper.Core.Clipboard.ClipboardSite.Create(siteClip, [false, false], [true, false], maxDepth: 4, supportMaterial: 140, replaceBuildings: false);
        byte[] klsiteBytes = SchematicSitePackage.Write(v1, site);
        string klsitePath = Path.Combine(dirB, siteCode + ".kschem");
        File.WriteAllBytes(klsitePath, klsiteBytes);

        using var httpB = new HttpClient(new AsyncHttp((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/file", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(v2) });
            return Task.FromResult(JsonResponse(HttpStatusCode.NotFound, "{}"));
        }));
        using var actionsB = new SharePanelActions(new PanelSessionTests.Session(), new(httpB), dirB, Path.Combine(dirB, "exports"), new Desktop());
        var libB = new SchematicLibrary(dirB);
        libB.Rescan();
        Assert.Equal(Path.GetFullPath(klsitePath), Path.GetFullPath(Assert.Single(libB.Entries).Path)); // listed like any blueprint
        var resB = await actionsB.ImportFromCrucibleAsync(null, siteCode, libB.Entries, BlueprintImportConflictMode.Ask, cancel: TestContext.Current.CancellationToken);
        Assert.Equal(BlueprintImportOutcomeKind.ConflictPending, resB.Kind);
        Assert.Equal(BlueprintLocalMatchKind.LocallyEdited, resB.MatchKind);
        Assert.Equal(klsiteBytes, File.ReadAllBytes(klsitePath));

        // Case C: Player has BOTH an edited copy ("A My Harbor") and a clean Crucible copy ("Z Harbor v2") -> update targets clean copy
        string dirC = Path.Combine(root, "replace-prefer-clean");
        Directory.CreateDirectory(dirC);
        byte[] editedNamedFirst = MakeSchematicBytes("A My Custom Harbor", "PlayerOne", withTerrain: false, blockMaterial: 150);
        string editedPath = SharePersonalFiles.Save(dirC, code, editedNamedFirst, CancellationToken.None);
        BlueprintProvenance.Write(editedPath, new BlueprintSourceRecord(
            code, BlueprintProvenance.Sha256Hex(v1), "Mina", "u-mina", "Harbor v1", BlueprintProvenance.OriginCrucible, null, DateTimeOffset.UtcNow));
        byte[] cleanNamedSecond = MakeSchematicBytes("Z Harbor v2", "Mina", withTerrain: true, blockMaterial: 145);
        string cleanPath = SharePersonalFiles.Save(dirC, code + "_clean", cleanNamedSecond, CancellationToken.None);
        BlueprintProvenance.Write(cleanPath, new BlueprintSourceRecord(
            code, BlueprintProvenance.Sha256Hex(cleanNamedSecond), "Mina", "u-mina", "Z Harbor v2", BlueprintProvenance.OriginCrucible, null, DateTimeOffset.UtcNow));

        var libC = new SchematicLibrary(dirC);
        libC.Rescan();
        var indexC = new BlueprintLocalIndex();
        var remoteV3 = new ShareGalleryEntry(code, "Harbor v3", "Mina", new(2, 1, 1), 0, ["house"], 5) { Sha256 = BlueprintProvenance.Sha256Hex(v3) };
        var matchC = indexC.Match(remoteV3, libC.Entries);
        Assert.Equal(BlueprintLocalMatchKind.RemoteChanged, matchC.Kind);
        Assert.Equal(Path.GetFullPath(cleanPath), Path.GetFullPath(matchC.Entry!.Path));
    }

    [Fact]
    public async Task Server_previews_and_terrain_detection_support_both_old_kschem_and_new_klsite_site_builds()
    {
        byte[] withTerrain = MakeSchematicBytes("Slope Cabin", "Mina", withTerrain: true);
        byte[] blocksOnly = MakeSchematicBytes("Deck Cabin", "Mina", withTerrain: false);

        // Wrap both in KLSITE v1 packages (new site builds from e55a498)
        var clipWithTerrain = new KilnShaper.Core.Clipboard.CellClipboard(2, 1, 1,
            [new KilnShaper.Core.Cell(Voxel.Of(5, 255).Raw, false), new KilnShaper.Core.Cell(Voxel.Of(140, 200).Raw, true)], []);
        var siteWithTerrain = KilnShaper.Core.Clipboard.ClipboardSite.Create(clipWithTerrain, [false, false], [false, true], maxDepth: 4, supportMaterial: 140, replaceBuildings: false);
        byte[] klsiteWithTerrain = SchematicSitePackage.Write(withTerrain, siteWithTerrain);

        var clipBlocksOnly = new KilnShaper.Core.Clipboard.CellClipboard(2, 1, 1,
            [new KilnShaper.Core.Cell(Voxel.Of(5, 0).Raw, false), new KilnShaper.Core.Cell(Voxel.Of(140, 200).Raw, true)], []);
        var siteBlocksOnly = KilnShaper.Core.Clipboard.ClipboardSite.Create(clipBlocksOnly, [false, false], [false, true], maxDepth: 4, supportMaterial: 140, replaceBuildings: false);
        byte[] klsiteBlocksOnly = SchematicSitePackage.Write(blocksOnly, siteBlocksOnly);

        // KLSITE with terrain ONLY in an excluded (Included=false) cell must report hasTerrain=false
        var clipExcludedTerrain = new KilnShaper.Core.Clipboard.CellClipboard(2, 1, 1,
            [new KilnShaper.Core.Cell(Voxel.Of(5, 255).Raw, false), new KilnShaper.Core.Cell(Voxel.Of(140, 200).Raw, true)], [], [false, true]);
        var siteExcludedTerrain = KilnShaper.Core.Clipboard.ClipboardSite.Create(clipExcludedTerrain, [false, false], [false, true], maxDepth: 4, supportMaterial: 140, replaceBuildings: false);
        byte[] klsiteExcludedTerrain = SchematicSitePackage.Write(withTerrain, siteExcludedTerrain, [false, true]);

        // Tampered KLSITE (corrupt last byte -> fails SHA-256)
        byte[] klsiteTampered = klsiteWithTerrain.ToArray();
        klsiteTampered[^1] ^= 0xFF;

        // Server picture previews for BOTH old .kschem v1 and new KLSITE v1 builds
        var f = new ClipboardFixture();
        f.Services.Schematics.Accept(ClipboardFixture.Player, "old_terrain", withTerrain);
        f.Services.Schematics.Accept(ClipboardFixture.Player, "site_terrain", klsiteWithTerrain);
        f.Services.Schematics.Accept(ClipboardFixture.Player, "site_blocks", klsiteBlocksOnly);
        f.Services.Schematics.Accept(ClipboardFixture.Player, "site_excluded", klsiteExcludedTerrain);
        f.Services.Schematics.Accept(ClipboardFixture.Player, "site_tampered", klsiteTampered);
        f.Services.Registry.Register(new ShareTransferOperation(f.Services));

        var rOld = await f.Run("share.transfer", "action=pull", "phase=picture", "name=old_terrain");
        Assert.True(rOld.Ok && rOld.Data!.GetBool("hasTerrain"));
        Assert.True(ShaperPanel.SafePicture(ShareTransferPages.Decode(rOld.Data).Bytes));

        var rSiteT = await f.Run("share.transfer", "action=pull", "phase=picture", "name=site_terrain");
        Assert.True(rSiteT.Ok, rSiteT.Text);
        Assert.Equal(2, rSiteT.Data!.GetInt("sizeX"));
        Assert.Equal(klsiteWithTerrain.Length, rSiteT.Data.GetInt("bytes"));
        Assert.True(rSiteT.Data.Has("hasTerrain") && rSiteT.Data.GetBool("hasTerrain"));
        Assert.True(ShaperPanel.SafePicture(ShareTransferPages.Decode(rSiteT.Data).Bytes));

        var rSiteB = await f.Run("share.transfer", "action=pull", "phase=picture", "name=site_blocks");
        Assert.True(rSiteB.Ok, rSiteB.Text);
        Assert.True(rSiteB.Data!.Has("hasTerrain") && !rSiteB.Data.GetBool("hasTerrain"));
        Assert.True(ShaperPanel.SafePicture(ShareTransferPages.Decode(rSiteB.Data).Bytes));

        var rSiteEx = await f.Run("share.transfer", "action=pull", "phase=picture", "name=site_excluded");
        Assert.True(rSiteEx.Ok, rSiteEx.Text);
        Assert.True(rSiteEx.Data!.Has("hasTerrain") && !rSiteEx.Data.GetBool("hasTerrain"));

        var rBad = await f.Run("share.transfer", "action=pull", "phase=picture", "name=site_tampered");
        Assert.False(rBad.Ok);

        // Local streaming terrain detection on disk for KLSITE v1 files
        string pSiteT = Path.Combine(root, "site_t.kschem");
        string pSiteB = Path.Combine(root, "site_b.kschem");
        string pSiteEx = Path.Combine(root, "site_ex.kschem");
        File.WriteAllBytes(pSiteT, klsiteWithTerrain);
        File.WriteAllBytes(pSiteB, klsiteBlocksOnly);
        File.WriteAllBytes(pSiteEx, klsiteExcludedTerrain);
        Assert.Equal(true, ShareFiles.TryDetectTerrain(pSiteT));
        Assert.Equal(false, ShareFiles.TryDetectTerrain(pSiteB));
        Assert.Equal(false, ShareFiles.TryDetectTerrain(pSiteEx));

        // Older server picture reply omitting BOTH hasTerrain and props reports both honestly as unknown
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        panel.OpenJob("blueprints");
        panel.Blueprints.SetServer(false, [new("old_server", "Me", 0, 0)]);
        panel.Blueprints.Select("copy:old_server");
        panel.Tick();
        var req = session.Sent.Last(r => r.Args.GetString("phase") == "picture");
        session.Answer(req.Id, data: ShareTransferPages.Encode(new(0, BlueprintPicturesTests.Tavern())).Set("sizeX", 2).Set("sizeY", 1).Set("sizeZ", 1));
        panel.Tick();
        Assert.Null(panel.Blueprints.Selected!.HasTerrain);
        Assert.Equal("", panel.Blueprints.Selected.Props);
        Assert.Equal(ShaperLocale.Get("panel.blueprints.props_unknown"), BlueprintBrowser.PropsDisplay(panel.Blueprints.Selected));
    }

    /// <summary>After one Place in a world, "Replace with the Crucible version" placed the old saved copy under the new
    /// version's name: the first Place's finished load stood in for the running import.</summary>
    [Fact]
    public async Task Placing_the_updated_Crucible_version_after_an_earlier_place_loads_the_new_file()
    {
        const string code = "KS-8J3M-4N5P";
        byte[] first = MakeSchematicBytes("Shed", "PlayerOne", withTerrain: false, blockMaterial: 150);
        byte[] v1 = MakeSchematicBytes("Harbor House", "Mina", withTerrain: false, blockMaterial: 140);
        byte[] v2 = MakeSchematicBytes("Harbor House v2", "Mina", withTerrain: true, blockMaterial: 145);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new AsyncHttp(async (req, _) =>
        {
            string path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/file", StringComparison.Ordinal))
            {
                await release.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(v2) };
            }
            if (path.EndsWith("/thumbnail", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(BlueprintPicturesTests.Tavern()) };
            return JsonResponse(HttpStatusCode.OK, "{\"blueprints\":[" +
                EntryJson(code, "Harbor House v2", sha256: BlueprintProvenance.Sha256Hex(v2)) + "],\"page\":1,\"more\":false}");
        }));
        File.WriteAllBytes(Path.Combine(root, "shed.kschem"), first);
        string saved = SharePersonalFiles.Save(root, code, v1, CancellationToken.None);
        BlueprintProvenance.Write(saved, new BlueprintSourceRecord(
            code, BlueprintProvenance.Sha256Hex(v1), "Mina", "u-mina", "Harbor House", BlueprintProvenance.OriginCrucible, null, DateTimeOffset.UtcNow));

        var session = new PanelSessionTests.Session();
        using var actions = new SharePanelActions(session, new(http), root, Path.Combine(root, "exports"), new Desktop());
        using var panel = new ShaperPanel(session) { BlueprintActionsOverride = actions };
        panel.SetLibraryDirectory(root);
        panel.OpenJob("blueprints");
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Any(c => c.Name == "Shed") &&
            panel.Blueprints.Items.Any(c => c.Code == code && c.LocalMatch == BlueprintLocalMatchKind.RemoteChanged));

        panel.Blueprints.Select(panel.Blueprints.Items.Single(c => c.Name == "Shed").Key);
        Assert.True(panel.RunBlueprintAction(BlueprintAction.Place));
        await DriveUploadAndLoadAsync(panel, actions, session);
        Assert.Contains("Shed", panel.ArmedTool!.Name);

        panel.OpenJob("blueprints"); // puts the shed away
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Any(c => c.Code == code && c.LocalMatch == BlueprintLocalMatchKind.RemoteChanged));
        panel.Blueprints.Select("code:" + code);
        Assert.True(panel.RunBlueprintAction(BlueprintAction.Place));
        Assert.True(panel.HasPendingBlueprintConflict);
        Assert.True(panel.ResolveBlueprintConflict(BlueprintImportConflictMode.ReplaceExisting));
        for (int i = 0; i < 5; i++) { actions.Tick(); panel.Tick(); } // the new version is still on its way
        Assert.DoesNotContain(session.Sent, s => s.Op == "share.transfer" && s.Args.GetString("sha256") == Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(v1)));
        release.SetResult();
        await DriveUploadAndLoadAsync(panel, actions, session);
        Assert.Contains("Harbor House v2", panel.ArmedTool!.Name);
        Assert.Equal(v2, File.ReadAllBytes(saved));
        Assert.Contains(session.Sent, s => s.Op == "share.transfer" && s.Args.GetString("sha256") == Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(v2)));
    }

    /// <summary>A read of the folder that began before an import saved its file can end after it, without that file.</summary>
    [Fact]
    public async Task An_import_that_ends_while_the_folder_is_being_read_has_it_read_once_more()
    {
        const string code = "KS-8J3M-4N5P";
        byte[] house = MakeSchematicBytes("Harbor House", "Mina", withTerrain: false);
        File.WriteAllBytes(Path.Combine(root, "shed.kschem"), MakeSchematicBytes("Shed", "PlayerOne", withTerrain: false));
        using var http = new HttpClient(new AsyncHttp((req, _) =>
        {
            string path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/file", StringComparison.Ordinal)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(house) });
            if (path.EndsWith("/thumbnail", StringComparison.Ordinal)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(BlueprintPicturesTests.Tavern()) });
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, "{\"blueprints\":[" + EntryJson(code, "Harbor House", sha256: BlueprintProvenance.Sha256Hex(house)) + "],\"page\":1,\"more\":false}"));
        }));
        var session = new PanelSessionTests.Session();
        using var actions = new SharePanelActions(session, new(http), root, Path.Combine(root, "exports"), new Desktop());
        bool hold = false; var held = new Queue<Action>();
        using var panel = new ShaperPanel(session)
        {
            BlueprintActionsOverride = actions,
            LibraryWork = work => { if (hold) { held.Enqueue(work); return Task.CompletedTask; } return Task.Run(work); },
        };
        panel.SetLibraryDirectory(root);
        panel.OpenJob("blueprints");
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 2 && !panel.LibraryReading && !panel.GalleryLoading);

        hold = true;
        panel.OpenJob("blueprints");
        Assert.True(panel.SaveCodeToPc(code));
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Any(c => c.Source == BlueprintSource.ThisPc && c.Code == code));
        Assert.Single(held).Invoke(); // the read that began before
        held.Dequeue();
        panel.Tick();
        Assert.True(panel.LibraryReading);
        Assert.Single(held).Invoke();
        panel.Tick();
        Assert.False(panel.LibraryReading);
        Assert.Contains(panel.Blueprints.Items, c => c.Source == BlueprintSource.ThisPc && c.Code == code);
    }

    /// <summary>A code was fetched and then had to be found among all the others.</summary>
    [Fact]
    public async Task A_blueprint_fetched_by_its_code_is_chosen_and_offered_to_be_placed()
    {
        const string code = "KS-8J3M-4N5P";
        byte[] house = MakeSchematicBytes("Harbor House", "Mina", withTerrain: false);
        File.WriteAllBytes(Path.Combine(root, "shed.kschem"), MakeSchematicBytes("Shed", "PlayerOne", withTerrain: false));
        using var http = new HttpClient(new AsyncHttp((req, _) => Task.FromResult(req.RequestUri!.AbsolutePath.EndsWith("/file", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(house) }
            : req.RequestUri.AbsolutePath.EndsWith("/thumbnail", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(BlueprintPicturesTests.Tavern()) }
                : JsonResponse(HttpStatusCode.OK, "{\"blueprints\":[" + EntryJson(code, "Harbor House", sha256: BlueprintProvenance.Sha256Hex(house)) + "],\"page\":1,\"more\":false}"))));
        var session = new PanelSessionTests.Session();
        using var actions = new SharePanelActions(session, new(http), root, Path.Combine(root, "exports"), new Desktop());
        using var panel = new ShaperPanel(session) { BlueprintActionsOverride = actions };
        panel.SetLibraryDirectory(root);
        panel.OpenJob("blueprints");
        panel.Blueprints.Tab = BlueprintTab.Gallery;
        panel.ToggleBlueprintRows(ShaperPanel.BlueprintRows.Code);
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 1 && !panel.LibraryReading && !panel.GalleryLoading);

        Assert.True(panel.SaveCodeToPc(code));
        await WaitUntilAsync(panel, () => panel.Blueprints.Selected?.Source == BlueprintSource.ThisPc);
        var fetched = panel.Blueprints.Selected!;
        Assert.Equal("Harbor House", fetched.Name);
        Assert.Contains(fetched, panel.Blueprints.PageItems);
        Assert.Equal(BlueprintAction.Place, BlueprintBrowser.Actions(fetched, session.Grant)[0]);
        Assert.Contains("Harbor House", panel.BlueprintStatus);
        Assert.Contains(BlueprintBrowser.Label(BlueprintAction.Place), panel.BlueprintStatus);
        Assert.Equal(ShaperPanel.BlueprintRows.None, panel.ShownBlueprintRows); // the code has done its work: more room for the pictures
    }

    /// <summary>The card opened on empty rows and an empty right half.</summary>
    [Fact]
    public async Task The_card_opens_on_the_first_blueprint_and_keeps_saving_and_codes_behind_their_buttons()
    {
        using var http = new HttpClient(new AsyncHttp((_, _) => throw new HttpRequestException("offline")));
        var session = new PanelSessionTests.Session();
        using var actions = new SharePanelActions(session, new(http), root, Path.Combine(root, "exports"), new Desktop());
        using var panel = new ShaperPanel(session) { BlueprintActionsOverride = actions };
        panel.SetLibraryDirectory(root);
        panel.OpenJob("blueprints");
        await WaitUntilAsync(panel, () => !panel.LibraryReading && !panel.GalleryLoading);
        // nothing to show yet: how to make the first one
        Assert.Equal(ShaperPanel.BlueprintRows.Save, panel.ShownBlueprintRows);

        File.WriteAllBytes(Path.Combine(root, "shed.kschem"), MakeSchematicBytes("Shed", "PlayerOne", withTerrain: false));
        panel.RefreshBlueprints();
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 1);
        Assert.Equal(ShaperPanel.BlueprintRows.None, panel.ShownBlueprintRows);
        Assert.Null(panel.Blueprints.Selected);
        panel.ShowABlueprint();
        Assert.Equal("Shed", panel.Blueprints.Selected?.Name);

        panel.ToggleBlueprintRows(ShaperPanel.BlueprintRows.Save); Assert.Equal(ShaperPanel.BlueprintRows.Save, panel.ShownBlueprintRows);
        panel.ToggleBlueprintRows(ShaperPanel.BlueprintRows.Code); Assert.Equal(ShaperPanel.BlueprintRows.Code, panel.ShownBlueprintRows);
        panel.ToggleBlueprintRows(ShaperPanel.BlueprintRows.Code); Assert.Equal(ShaperPanel.BlueprintRows.None, panel.ShownBlueprintRows);

        // one button of the row is lit: "All" stayed lit beside "Save Blueprint", and the player couldn't tell where they were
        Assert.Equal(0, panel.LitBlueprintTab);
        string list = panel.AboutNow!;
        panel.ToggleBlueprintRows(ShaperPanel.BlueprintRows.Save); Assert.Equal(-1, panel.LitBlueprintTab);
        Assert.Equal(ShaperLocale.Get("panel.save.about"), panel.AboutNow); // the line under the title says what this page does
        Assert.NotEqual(list, panel.AboutNow);
        panel.ShowBlueprintTab(BlueprintTab.Mine); // a list is what is asked for now
        Assert.Equal(1, panel.LitBlueprintTab); Assert.Equal(ShaperPanel.BlueprintRows.None, panel.ShownBlueprintRows);
        panel.ToggleBlueprintRows(ShaperPanel.BlueprintRows.Code); Assert.Equal(-1, panel.LitBlueprintTab);
        panel.ToggleBlueprintRows(ShaperPanel.BlueprintRows.Code); Assert.Equal(1, panel.LitBlueprintTab);
    }

    /// <summary>Fitting a blueprint to the ground was only on the Copy card, and a blueprint already in hand kept the
    /// choice it was picked up with.</summary>
    [Fact]
    public async Task Fit_it_to_the_ground_also_counts_for_the_blueprint_already_in_hand_whose_size_is_told()
    {
        File.WriteAllBytes(Path.Combine(root, "shed.kschem"), MakeSchematicBytes("Shed", "PlayerOne", withTerrain: false));
        using var http = new HttpClient(new AsyncHttp((_, _) => throw new HttpRequestException("offline")));
        var session = new PanelSessionTests.Session();
        using var actions = new SharePanelActions(session, new(http), root, Path.Combine(root, "exports"), new Desktop());
        using var panel = new ShaperPanel(session) { BlueprintActionsOverride = actions };
        panel.SetLibraryDirectory(root);
        panel.OpenJob("blueprints");
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 1 && !panel.GalleryLoading);
        panel.ShowABlueprint();
        string size = panel.Blueprints.Selected!.Size;
        Assert.True(panel.RunBlueprintAction(BlueprintAction.Place));
        await DriveUploadAndLoadAsync(panel, actions, session);
        Assert.Contains("Shed", panel.Message); Assert.Contains(size, panel.Message);

        var before = panel.ArmedTool;
        Assert.NotNull(before);
        panel.SetBlueprintFit(true);
        Assert.NotNull(panel.ArmedTool); Assert.NotSame(before, panel.ArmedTool);
        Assert.Contains("Shed", panel.ArmedTool!.Name);
        panel.ArmedTool.Primary(new(new(4, 4, 4), false, default, false));
        Assert.Equal("1", session.Sent.Last(s => s.Op == "paste").Args.GetString(KilnShaper.Site.SiteArgs.Site));
    }

    /// <summary>A blueprint could be saved on the PC but never removed there. Delete asks first, needs no server, and takes the note of
    /// where the blueprint came from along.</summary>
    [Fact]
    public async Task Delete_asks_first_and_then_removes_the_file_and_its_note_and_nothing_else()
    {
        string shed = Path.Combine(root, "shed.kschem"), barn = Path.Combine(root, "barn.kschem");
        File.WriteAllBytes(shed, MakeSchematicBytes("Shed", "PlayerOne", withTerrain: false));
        File.WriteAllBytes(barn, MakeSchematicBytes("Barn", "PlayerOne", withTerrain: false));
        foreach (string file in new[] { shed, barn })
            BlueprintProvenance.Write(file, new("KS-7H2K-9M3P", null, "Mina", "u-mina", "River Mill", BlueprintProvenance.OriginCrucible, null, DateTimeOffset.UtcNow));
        var session = new PanelSessionTests.Session { Connected = false };
        using var panel = new ShaperPanel(session);
        panel.SetLibraryDirectory(root);
        panel.RefreshBlueprints();
        panel.Blueprints.Tab = BlueprintTab.Mine;
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 2 && !panel.LibraryReading);
        panel.Blueprints.Select(panel.Blueprints.Items.Single(c => c.Name == "Shed").Key);

        Assert.True(panel.RunBlueprintAction(BlueprintAction.Delete));
        Assert.Equal(ShaperLocale.Get("panel.blueprints.confirm_delete", "Shed"), panel.BlueprintAsks);
        Assert.True(File.Exists(shed)); // only asked
        panel.Blueprints.Select(panel.Blueprints.Items.Single(c => c.Name == "Barn").Key);
        Assert.Null(panel.BlueprintAsks); // the question was about the other one
        panel.ConfirmBlueprintAction();

        panel.Blueprints.Select(panel.Blueprints.Items.Single(c => c.Name == "Shed").Key);
        panel.ConfirmBlueprintAction();
        Assert.Null(panel.BlueprintAsks);
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 1 && !panel.LibraryReading);
        Assert.Equal("Barn", Assert.Single(panel.Blueprints.Items).Name);
        Assert.Equal(ShaperLocale.Get("panel.blueprints.deleted", "Shed"), panel.BlueprintStatus);
        Assert.Equal(["barn.kschem", "barn.kschem.source.json"], Directory.EnumerateFiles(root).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        panel.ConfirmBlueprintAction(); // a second click on "Yes" meets no question
        Assert.True(File.Exists(barn));
    }

    private static void AnswerCopies(PanelSessionTests.Session session, params string[] names)
    {
        var ask = session.Sent.Last(s => s.Op == "share.transfer" && s.Args.GetString("phase") == "list");
        var data = new ShaperArgs().Set("count", names.Length).Set("total", names.Length);
        for (int i = 0; i < names.Length; i++) data.Set($"row.{i}.name", names[i]).Set($"row.{i}.author", "Mina");
        session.Answer(ask.Id, data: data);
    }

    /// <summary>Save Blueprint makes a file here and a copy on the server, and the list shows both. The copy stayed after Delete and had
    /// no Delete of its own (reported on 1.11).</summary>
    [Fact]
    public async Task Delete_takes_the_servers_copy_of_the_same_file_along()
    {
        string shed = Path.Combine(root, "shed.kschem");
        byte[] bytes = MakeSchematicBytes("Shed", "PlayerOne", withTerrain: false);
        File.WriteAllBytes(shed, bytes);
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        panel.SetLibraryDirectory(root);
        panel.RefreshBlueprints();
        panel.Blueprints.Tab = BlueprintTab.Mine;
        AnswerCopies(session, "shed");
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 2 && !panel.LibraryReading);
        panel.Blueprints.Select(panel.Blueprints.Items.Single(c => c.Source == BlueprintSource.ThisPc).Key);
        Assert.True(panel.RunBlueprintAction(BlueprintAction.Delete));
        Assert.DoesNotContain(session.Sent, s => s.Args.GetString("action") == ShareTransferOperation.ForgetAction); // only asked
        panel.ConfirmBlueprintAction();
        await WaitUntilAsync(panel, () => session.Sent.Any(s => s.Args.GetString("action") == ShareTransferOperation.ForgetAction) && !panel.LibraryReading);
        Assert.False(File.Exists(shed));
        var forget = session.Sent.Single(s => s.Args.GetString("action") == ShareTransferOperation.ForgetAction);
        Assert.Equal("share.transfer", forget.Op);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), forget.Args.GetString("sha256"), ignoreCase: true);
        Assert.Equal(bytes.Length, forget.Args.GetInt("length"));

        int lists = Lists();
        session.Answer(forget.Id, data: new ShaperArgs().Set("gone", 1));
        await WaitUntilAsync(panel, () => Lists() == lists + 1);
        AnswerCopies(session);
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 0);
        Assert.Equal(ShaperLocale.Get("panel.blueprints.deleted", "Shed"), panel.BlueprintStatus);

        int Lists() => session.Sent.Count(s => s.Op == "share.transfer" && s.Args.GetString("phase") == "list");
    }

    /// <summary>A server before 1.11.3 doesn't know the question: the file is gone, and nothing says it failed.</summary>
    [Fact]
    public async Task An_older_servers_refusal_after_Delete_says_nothing()
    {
        File.WriteAllBytes(Path.Combine(root, "shed.kschem"), MakeSchematicBytes("Shed", "PlayerOne", withTerrain: false));
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        panel.SetLibraryDirectory(root);
        panel.RefreshBlueprints();
        panel.Blueprints.Tab = BlueprintTab.Mine;
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 1 && !panel.LibraryReading);
        panel.ShowABlueprint();
        Assert.True(panel.RunBlueprintAction(BlueprintAction.Delete));
        panel.ConfirmBlueprintAction();
        await WaitUntilAsync(panel, () => session.Sent.Any(s => s.Args.GetString("action") == ShareTransferOperation.ForgetAction) && panel.Blueprints.Items.Count == 0);
        string message = panel.Message;
        session.Refuse(session.Sent.Single(s => s.Args.GetString("action") == ShareTransferOperation.ForgetAction).Id, RefusalCode.BadArguments, "The blueprint transfer ended. Try again.");
        panel.Tick();
        Assert.Equal(ShaperLocale.Get("panel.blueprints.deleted", "Shed"), panel.BlueprintStatus);
        Assert.Equal(message, panel.Message);
    }

    [Theory]
    [InlineData(true, "deleted_copy")]
    [InlineData(false, "not_deleted_copy")]
    public async Task A_server_copy_has_its_own_Delete_that_asks_first(bool ok, string said)
    {
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        panel.SetLibraryDirectory(root);
        panel.RefreshBlueprints();
        panel.Blueprints.Tab = BlueprintTab.Mine;
        AnswerCopies(session, "old_mill", "barn");
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 2 && !panel.LibraryReading);
        panel.Blueprints.Select("copy:old_mill");
        Assert.True(panel.RunBlueprintAction(BlueprintAction.Delete));
        Assert.Equal(ShaperLocale.Get("panel.blueprints.confirm_delete_copy", "old mill"), panel.BlueprintAsks);
        Assert.DoesNotContain(session.Sent, s => s.Args.GetString("action") == ShareTransferOperation.ForgetAction);
        panel.ConfirmBlueprintAction();
        var forget = session.Sent.Single(s => s.Args.GetString("action") == ShareTransferOperation.ForgetAction);
        Assert.Equal("old_mill", forget.Args.GetString("name"));
        if (ok) session.Answer(forget.Id, data: new ShaperArgs().Set("gone", 1)); else session.Refuse(forget.Id);
        await WaitUntilAsync(panel, () => panel.BlueprintStatus == ShaperLocale.Get("panel.blueprints." + said, "old mill"));
        session.Connected = false;
        Assert.False(panel.RunBlueprintAction(BlueprintAction.Delete)); // the server has it
    }

    [Fact]
    public async Task Delete_leaves_a_file_that_is_not_the_one_on_the_card_any_more()
    {
        string shed = Path.Combine(root, "shed.kschem");
        File.WriteAllBytes(shed, MakeSchematicBytes("Shed", "PlayerOne", withTerrain: false));
        using var panel = new ShaperPanel(new PanelSessionTests.Session());
        panel.SetLibraryDirectory(root);
        panel.RefreshBlueprints();
        panel.Blueprints.Tab = BlueprintTab.Mine;
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 1 && !panel.LibraryReading);
        panel.ShowABlueprint();
        Assert.True(panel.RunBlueprintAction(BlueprintAction.Delete));
        byte[] newer = MakeSchematicBytes("Big shed with a long name", "PlayerOne", withTerrain: true);
        File.WriteAllBytes(shed, newer);
        panel.ConfirmBlueprintAction();
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 1 && panel.Blueprints.Items[0].Name != "Shed");
        Assert.Equal(newer, File.ReadAllBytes(shed));
        Assert.Equal(ShaperLocale.Get("panel.blueprints.file_changed", "Shed"), panel.BlueprintStatus);
    }

    [Fact]
    public async Task Delete_leaves_a_file_changed_with_same_size_and_timestamp_or_across_refresh()
    {
        string shed = Path.Combine(root, "shed.kschem");
        byte[] orig = MakeSchematicBytes("Harbor AA", "Mina", withTerrain: false, blockMaterial: 140);
        byte[] sameLen = MakeSchematicBytes("Harbor BB", "Mina", withTerrain: false, blockMaterial: 141);
        Assert.Equal(orig.Length, sameLen.Length);
        DateTime fixedMtime = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);
        File.WriteAllBytes(shed, orig);
        File.SetLastWriteTimeUtc(shed, fixedMtime);

        using var panel = new ShaperPanel(new PanelSessionTests.Session());
        panel.SetLibraryDirectory(root);
        panel.RefreshBlueprints();
        panel.Blueprints.Tab = BlueprintTab.Mine;
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 1 && !panel.LibraryReading);
        panel.ShowABlueprint();
        Assert.True(panel.RunBlueprintAction(BlueprintAction.Delete));

        // Same byte length and identical UTC mtime: content hash still catches the change
        File.WriteAllBytes(shed, sameLen);
        File.SetLastWriteTimeUtc(shed, fixedMtime);
        panel.ConfirmBlueprintAction();
        await WaitUntilAsync(panel, () => panel.BlueprintStatus == ShaperLocale.Get("panel.blueprints.file_changed", "Harbor AA") && !panel.LibraryReading);
        Assert.Equal(sameLen, File.ReadAllBytes(shed));
        Assert.Equal("Harbor BB", Assert.Single(panel.Blueprints.Items).Name);

        // File replaced on disk and library refreshed before clicking "Yes, do it": the stale question is cleared and the new file stays
        Assert.True(panel.RunBlueprintAction(BlueprintAction.Delete));
        Assert.NotNull(panel.BlueprintAsks);
        byte[] replaced = MakeSchematicBytes("Castle keep", "PlayerOne", withTerrain: true);
        File.WriteAllBytes(shed, replaced);
        panel.RefreshBlueprints();
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 1 && panel.Blueprints.Items[0].Name == "Castle keep" && !panel.LibraryReading);
        Assert.Null(panel.BlueprintAsks);
        panel.ConfirmBlueprintAction();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        panel.Tick();
        Assert.Equal(replaced, File.ReadAllBytes(shed));

        // Already changed on disk before clicking Delete: refreshes instead of asking to delete the old name
        byte[] newer = MakeSchematicBytes("Stone lighthouse", "PlayerOne", withTerrain: false);
        File.WriteAllBytes(shed, newer);
        Assert.True(panel.RunBlueprintAction(BlueprintAction.Delete));
        Assert.Null(panel.BlueprintAsks);
        Assert.Equal(ShaperLocale.Get("panel.blueprints.file_changed", "Castle keep"), panel.BlueprintStatus);
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 1 && panel.Blueprints.Items[0].Name == "Stone lighthouse" && !panel.LibraryReading);
    }

    [Fact]
    public async Task Delete_blocks_concurrent_actions_and_confirmation_clears_on_other_actions_and_close()
    {
        string shed = Path.Combine(root, "shed.kschem"), barn = Path.Combine(root, "barn.kschem");
        File.WriteAllBytes(shed, MakeSchematicBytes("Shed", "PlayerOne", withTerrain: false));
        File.WriteAllBytes(barn, MakeSchematicBytes("Barn", "PlayerOne", withTerrain: false));
        bool holdNext = false;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var panel = new ShaperPanel(new PanelSessionTests.Session())
        {
            LibraryWork = work =>
            {
                if (!holdNext) return Task.Run(work);
                holdNext = false;
                return Task.Run(async () =>
                {
                    started.TrySetResult();
                    await release.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    work();
                });
            },
        };
        panel.SchematicExportRequested += _ => { };
        panel.SetLibraryDirectory(root);
        panel.RefreshBlueprints();
        panel.Blueprints.Tab = BlueprintTab.Mine;
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 2 && !panel.LibraryReading);
        panel.Blueprints.Select(panel.Blueprints.Items.Single(c => c.Name == "Shed").Key);

        // Another action or closing the panel dismisses an open Delete question
        Assert.True(panel.RunBlueprintAction(BlueprintAction.Delete));
        Assert.NotNull(panel.BlueprintAsks);
        Assert.True(panel.RunBlueprintAction(BlueprintAction.DataPack));
        Assert.Null(panel.BlueprintAsks);
        Assert.True(panel.RunBlueprintAction(BlueprintAction.Delete));
        Assert.NotNull(panel.BlueprintAsks);
        panel.Close();
        Assert.Null(panel.BlueprintAsks);

        // While a delete worker is in flight, local actions wait instead of racing it
        Assert.True(panel.RunBlueprintAction(BlueprintAction.Delete));
        holdNext = true;
        panel.ConfirmBlueprintAction();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.False(panel.RunBlueprintAction(BlueprintAction.Delete));
        Assert.Equal(ShaperLocale.Get("panel.blueprints.why.loading"), panel.BlueprintStatus);
        Assert.False(panel.RunBlueprintAction(BlueprintAction.Place));
        release.TrySetResult();
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 1 && !panel.LibraryReading);
        Assert.False(File.Exists(shed));
        Assert.True(File.Exists(barn));
    }

    [Fact]
    public async Task Server_library_remove_and_add_still_confirm_and_remove_stops_when_admin_is_lost()
    {
        var session = new PanelSessionTests.Session();
        session.Grant = session.Grant with { Admin = true };
        using var http = new HttpClient(new AsyncHttp((_, _) => Task.FromResult(JsonResponse(HttpStatusCode.NotFound, "{}"))));
        using var actions = new SharePanelActions(session, new(http), root, Path.Combine(root, "exports"), new Desktop());
        using var panel = new ShaperPanel(session) { BlueprintActionsOverride = actions };
        panel.Blueprints.SetServer(false, [new("village_well", "PlayerOne", 512, 10)]);
        panel.Blueprints.SetServer(true, [new("arch_bridge", "Admin", 1024, 20)]);

        // Add to server library confirms and sends share.library save with confirm=true
        panel.Blueprints.Tab = BlueprintTab.Mine;
        panel.Blueprints.Select("copy:village_well");
        Assert.True(panel.RunBlueprintAction(BlueprintAction.AddToServerLibrary));
        Assert.Equal(ShaperLocale.Get("panel.blueprints.confirm_add", "village well"), panel.BlueprintAsks);
        panel.ConfirmBlueprintAction();
        Assert.Null(panel.BlueprintAsks);
        await WaitUntilAsync(panel, () => { actions.Tick(); return session.Sent.Any(s => s.Op == "share.library" && s.Args.GetString("action") == "save"); });
        var addReq = session.Sent.Last(s => s.Op == "share.library");
        Assert.True(addReq.Args.GetBool("confirm"));
        Assert.Equal("village_well", addReq.Args.GetString("name"));
        session.AnswerWith(addReq.Id, "share.library", "Saved", new());
        await WaitUntilAsync(panel, () => { actions.Tick(); return actions.Completion.IsCompleted; });

        // Remove from server library: losing admin clears the open question and sends nothing
        panel.Blueprints.Tab = BlueprintTab.ThisServer;
        panel.Blueprints.Select("lib:arch_bridge");
        Assert.True(panel.RunBlueprintAction(BlueprintAction.Remove));
        Assert.Equal(ShaperLocale.Get("panel.blueprints.confirm_remove", "arch bridge"), panel.BlueprintAsks);
        session.Grant = session.Grant with { Admin = false };
        session.GrantChange();
        panel.Tick();
        Assert.Null(panel.BlueprintAsks);
        int sentBefore = session.Sent.Count;
        panel.ConfirmBlueprintAction();
        actions.Tick();
        Assert.Equal(sentBefore, session.Sent.Count);

        // Restoring admin lets Remove confirm and send share.library delete with confirm=true
        session.Grant = session.Grant with { Admin = true };
        session.GrantChange();
        panel.Tick();
        Assert.True(panel.RunBlueprintAction(BlueprintAction.Remove));
        panel.ConfirmBlueprintAction();
        Assert.Null(panel.BlueprintAsks);
        await WaitUntilAsync(panel, () => { actions.Tick(); return session.Sent.Any(s => s.Op == "share.library" && s.Args.GetString("action") == "delete"); });
        var delReq = session.Sent.Last(s => s.Op == "share.library");
        Assert.True(delReq.Args.GetBool("confirm"));
        Assert.Equal("arch_bridge", delReq.Args.GetString("name"));
        session.AnswerWith(delReq.Id, "share.library", "Removed", new());
        await WaitUntilAsync(panel, () => { actions.Tick(); return actions.Completion.IsCompleted; });
    }

    [Fact]
    public async Task Delete_reports_not_deleted_and_keeps_sidecar_when_removal_fails()
    {
        string shed = Path.Combine(root, "shed.kschem");
        File.WriteAllBytes(shed, MakeSchematicBytes("Shed", "PlayerOne", withTerrain: false));
        BlueprintProvenance.Write(shed, new("KS-7H2K-9M3P", null, "Mina", "u-mina", "River Mill", BlueprintProvenance.OriginCrucible, null, DateTimeOffset.UtcNow));
        using var panel = new ShaperPanel(new PanelSessionTests.Session { Connected = false });
        panel.SetLibraryDirectory(root);
        panel.RefreshBlueprints();
        panel.Blueprints.Tab = BlueprintTab.Mine;
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 1 && !panel.LibraryReading);
        panel.ShowABlueprint();
        Assert.True(panel.RunBlueprintAction(BlueprintAction.Delete));

        // Replacing the file with a directory makes File.Delete fail with UnauthorizedAccessException on every OS.
        File.Delete(shed);
        Directory.CreateDirectory(shed);
        panel.ConfirmBlueprintAction();
        await WaitUntilAsync(panel, () => panel.BlueprintStatus == ShaperLocale.Get("panel.blueprints.not_deleted", "Shed") && !panel.LibraryReading);
        Assert.True(Directory.Exists(shed));
        Assert.True(File.Exists(BlueprintProvenance.SidecarPath(shed)));
    }

    /// <summary>What the share bridge says goes to the footer's line once: another message there isn't written over every frame.</summary>
    [Fact]
    public void The_card_s_words_go_to_the_footer_s_line_once_and_leave_it_when_they_are_over()
    {
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        string start = panel.Message;
        panel.SayBlueprintStatus(null); Assert.Equal(start, panel.Message); // nothing to say
        Assert.False(panel.SaveCodeToPc("not a code"));
        panel.SayBlueprintStatus(null);
        Assert.Equal(ShaperLocale.Get("panel.blueprints.code_bad"), panel.Message);
        panel.OpenJob("fill"); // another card says something else
        string other = panel.Message;
        panel.SayBlueprintStatus(null);
        Assert.Equal(other, panel.Message);
    }

    /// <summary>The share bridge does one job at a time and dropped a second one without a word.</summary>
    [Fact]
    public async Task A_blueprint_action_while_the_bridge_is_busy_says_to_wait_instead_of_being_dropped()
    {
        File.WriteAllBytes(Path.Combine(root, "shed.kschem"), MakeSchematicBytes("Shed", "PlayerOne", withTerrain: false));
        File.WriteAllBytes(Path.Combine(root, "barn.kschem"), MakeSchematicBytes("Barn", "PlayerOne", withTerrain: false));
        using var http = new HttpClient(new AsyncHttp((_, _) => throw new HttpRequestException("offline")));
        var session = new PanelSessionTests.Session();
        using var actions = new SharePanelActions(session, new(http), root, Path.Combine(root, "exports"), new Desktop());
        using var panel = new ShaperPanel(session) { BlueprintActionsOverride = actions };
        panel.SetLibraryDirectory(root);
        panel.OpenJob("blueprints");
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 2 && !panel.GalleryLoading);
        var lib = new SchematicLibrary(root); lib.Rescan();
        actions.Load(lib.Entries.Single(e => e.Name == "Shed")); // waits for the server: the bridge is busy
        Assert.False(actions.Completion.IsCompleted);
        panel.Blueprints.Select(panel.Blueprints.Items.Single(c => c.Name == "Barn").Key);
        Assert.False(panel.RunBlueprintAction(BlueprintAction.Place));
        Assert.Equal(ShaperLocale.Get("share.panel.wait"), panel.BlueprintStatus);
        Assert.False(panel.SaveBlueprint("my_barn", fromSelection: false));
    }
}
