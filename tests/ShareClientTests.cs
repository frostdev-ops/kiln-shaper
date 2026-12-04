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
    [Fact] public async Task Signed_out_share_opens_upload_page_and_shows_local_file_without_any_HTTP_call()
    {
        string root = Path.Combine(Path.GetDirectoryName(typeof(ShareTests).Assembly.Location)!, "share-client-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root); string path = Path.Combine(root, "hut.kschem"); File.WriteAllBytes(path, ShareTests.FileBytes());
            var desktop = new Desktop(); int calls = 0;
            using var http = new HttpClient(new ShareTests.FakeHttp(_ => { calls++; return new(HttpStatusCode.OK); }));
            using var actions = new SharePanelActions(new PanelSessionTests.Session(), new(http), root, Path.Combine(root, "exports"), desktop);
            var entry = new SchematicLibraryEntry(path, "Hut", new(2, 1, 1), 2, 0, "", [], null, null, 1, DateTime.UtcNow);
            actions.Share(entry); await actions.Completion;
            Assert.Equal(0, calls); Assert.Single(desktop.Opened); Assert.EndsWith("#share", desktop.Opened[0]);
            Assert.Contains("Upload it on frostdev.io", actions.Status); Assert.Contains(path, actions.Status);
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
