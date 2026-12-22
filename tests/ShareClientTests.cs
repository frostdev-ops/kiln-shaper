using System.Net;
using KilnShaper.Core.Schematics;
using KilnShaper.Protocol;
using KilnShaper.Share;
using Xunit;
namespace KilnShaper.Tests;
public sealed class ShareClientTests
{
    private sealed class Desktop : IShareDesktop
    {
        public List<string> Opened { get; } = [];
        public Task OpenUrlAsync(string url) { Opened.Add(url); return Task.CompletedTask; }
        public void Copy(string text) { }
    }
    [Fact] public async Task Share_asks_first_then_shares_link_only_on_Crucible_without_a_sign_in()
    {
        string root = Path.Combine(Path.GetDirectoryName(typeof(ShareTests).Assembly.Location)!, "share-client-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root); string path = Path.Combine(root, "hut.kschem"); File.WriteAllBytes(path, ShareTests.FileBytes());
            var desktop = new Desktop(); var calls = new List<string>();
            using var http = new HttpClient(new ShareTests.FakeHttp(r =>
            {
                calls.Add(r.Method + " " + r.RequestUri + " " + r.Headers.Authorization?.Scheme);
                return r.Method == HttpMethod.Delete ? new(HttpStatusCode.OK) { Content = new StringContent("{\"deleted\":true}") }
                    : new(HttpStatusCode.Created) { Content = new StringContent("{\"blueprint\":{\"code\":\"KS-7H2K-9M3P\",\"visibility\":\"link\"}}") };
            }));
            var keys = new MemoryShareOwnerKeys();
            using var actions = new SharePanelActions(new PanelSessionTests.Session(), new(http, null, keys), root, Path.Combine(root, "exports"), desktop);
            var entry = new SchematicLibraryEntry(path, "Hut", new(2, 1, 1), 2, 0, "", [], null, null, 1, DateTime.UtcNow);
            actions.Share(entry); await actions.Completion;
            Assert.Empty(calls); Assert.Empty(desktop.Opened);              // nothing leaves the PC before the player agrees
            Assert.Contains("Share on Crucible", actions.Status);
            actions.ConfirmShare(); await actions.Completion;
            Assert.Equal(["POST https://frostdev.io/kiln/crucible/api/v1/anonymous/blueprints CrucibleOwner"], calls);
            Assert.Contains("KS-7H2K-9M3P", actions.Status); Assert.Contains("isn't listed", actions.Status);
            Assert.Equal("KS-7H2K-9M3P", actions.SharedCode);
            actions.RemoveShared(); await actions.Completion;
            Assert.Equal("DELETE https://frostdev.io/kiln/crucible/api/v1/anonymous/blueprints/KS-7H2K-9M3P CrucibleOwner", calls[^1]);
            Assert.Contains("Removed from Crucible", actions.Status); Assert.Null(actions.SharedCode);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    [Fact] public async Task Listing_for_everyone_opens_the_Crucible_page_with_the_file_and_a_picture_ready()
    {
        string root = Path.Combine(Path.GetDirectoryName(typeof(ShareTests).Assembly.Location)!, "share-client-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root); string path = Path.Combine(root, "hut.kschem"); File.WriteAllBytes(path, ShareTests.FileBytes());
            var desktop = new Desktop(); int calls = 0;
            using var http = new HttpClient(new ShareTests.FakeHttp(_ => { calls++; return new(HttpStatusCode.OK); }));
            using var actions = new SharePanelActions(new PanelSessionTests.Session(), new(http), root, Path.Combine(root, "exports"), desktop);
            actions.Share(new SchematicLibraryEntry(path, "Hut", new(2, 1, 1), 2, 0, "", [], null, null, 1, DateTime.UtcNow)); await actions.Completion;
            actions.ListOnCrucible(); await actions.Completion;
            Assert.Equal(0, calls); Assert.Equal([ShareGalleryClient.SharePage], desktop.Opened);
            Assert.Contains(path, actions.Status);
            Assert.True(File.Exists(actions.PicturePath)); Assert.Equal("preview.png", Path.GetFileName(actions.PicturePath));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    [Fact] public async Task Shared_by_you_keeps_this_games_shares_with_remove_and_a_gone_one_clears_the_receipt()
    {
        string root = Path.Combine(Path.GetDirectoryName(typeof(ShareTests).Assembly.Location)!, "share-client-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root); string path = Path.Combine(root, "hut.kschem"); File.WriteAllBytes(path, ShareTests.FileBytes());
            using var http = new HttpClient(new ShareTests.FakeHttp(r => r.Method == HttpMethod.Delete ? new(HttpStatusCode.Gone)
                : new(HttpStatusCode.Created) { Content = new StringContent("{\"blueprint\":{\"code\":\"KS-7H2K-9M3P\",\"visibility\":\"link\"}}") }));
            using var actions = new SharePanelActions(new PanelSessionTests.Session(), new(http, null, new MemoryShareOwnerKeys()), root, Path.Combine(root, "exports"), new Desktop());
            actions.Share(new SchematicLibraryEntry(path, "Hut", new(2, 1, 1), 2, 0, "", [], null, null, 1, DateTime.UtcNow));
            actions.ConfirmShare(); await actions.Completion;
            var saved = Assert.Single(actions.SavedShares); Assert.Equal(("KS-7H2K-9M3P", "Hut"), (saved.Code, saved.Name));
            actions.RemoveCode("KS-7H2K-9M3P"); await actions.Completion;
            Assert.Empty(actions.SavedShares); Assert.Null(actions.SharedCode);
            Assert.Contains("already gone", actions.Status);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    [Fact] public async Task Code_fetch_writes_only_validated_bytes_into_the_personal_library()
    {
        string root = Path.Combine(Path.GetDirectoryName(typeof(ShareTests).Assembly.Location)!, "share-client-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var http = new HttpClient(new ShareTests.FakeHttp(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(ShareTests.FileBytes()) }));
            using var actions = new SharePanelActions(new PanelSessionTests.Session(), new(http), root, Path.Combine(root, "exports"), new Desktop());
            Assert.True(actions.TryCommand("schem", new ShaperArgs().Set("#0", "load").Set("#1", "ks7h2k9m3p")));
            await actions.Completion; Assert.Equal(ShareTests.FileBytes(), File.ReadAllBytes(Path.Combine(root, "KS-7H2K-9M3P.kschem")));
            actions.ImportCode("KS-7H2K-9M3P"); await actions.Completion; Assert.Contains("replac", actions.Status, StringComparison.OrdinalIgnoreCase);
            Assert.False(actions.TryCommand("set", new ShaperArgs()));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    [Fact] public async Task Code_fetch_keeps_a_copy_the_player_changed_and_replaces_only_an_untouched_one()
    {
        string root = Path.Combine(Path.GetDirectoryName(typeof(ShareTests).Assembly.Location)!, "share-client-" + Guid.NewGuid().ToString("N"));
        try
        {
            byte[] shared = ShareTests.FileBytes(), mine = ShareTests.FileBytes(5), newer = ShareTests.FileBytes(3);
            using var http = new HttpClient(new ShareTests.FakeHttp(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(shared) }));
            using var actions = new SharePanelActions(new PanelSessionTests.Session(), new(http), root, Path.Combine(root, "exports"), new Desktop());
            string file = Path.Combine(root, "KS-7H2K-9M3P.kschem");
            actions.ImportCode("KS-7H2K-9M3P"); await actions.Completion;
            // Untouched since the download: a newer version takes its place.
            shared = newer; actions.ImportCode("KS-7H2K-9M3P"); await actions.Completion;
            Assert.Equal(newer, File.ReadAllBytes(file)); Assert.Contains("replac", actions.Status, StringComparison.OrdinalIgnoreCase);
            // Changed by the player: kept, and the download goes next to it, once.
            File.WriteAllBytes(file, mine);
            for (int i = 0; i < 2; i++) { actions.ImportCode("KS-7H2K-9M3P"); await actions.Completion; }
            Assert.Equal(mine, File.ReadAllBytes(file));
            var copy = Assert.Single(Directory.GetFiles(root, "*.kschem"), p => p != file);
            Assert.Equal(newer, File.ReadAllBytes(copy)); Assert.Contains("already", actions.Status);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    [Fact] public async Task Malformed_download_never_creates_a_personal_file()
    {
        string root = Path.Combine(Path.GetDirectoryName(typeof(ShareTests).Assembly.Location)!, "share-client-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var http = new HttpClient(new ShareTests.FakeHttp(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) }));
            using var actions = new SharePanelActions(new PanelSessionTests.Session(), new(http), root, Path.Combine(root, "exports"), new Desktop());
            actions.ImportCode("KS-7H2K-9M3P"); await actions.Completion;
            Assert.False(Directory.Exists(root)); Assert.Contains("not a Kiln blueprint", actions.Status);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
