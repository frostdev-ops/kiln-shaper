using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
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
        Assert.Equal("4 props", lookedUp.Props);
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
        await WaitUntilAsync(panel, () => panel.Blueprints.Items.Count == 1);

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
        await WaitUntilAsync(panel, () => Directory.GetFiles(root, "*.kschem").Length == 2);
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
        Assert.Empty(world.Jobs);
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
}
