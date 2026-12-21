using System.Net;
using System.Reflection;
using System.Text.Json;
using Kiln;
using KilnShaper.Panel;
using KilnShaper.Share;
using Xunit;

namespace KilnShaper.Tests;

public sealed class BlueprintReviewTests
{
    private sealed class Desktop : IShareDesktop
    {
        public Task OpenUrlAsync(string url) => Task.CompletedTask;
        public void Copy(string text) { }
    }

    [Fact]
    public async Task Every_card_on_all_four_gallery_pages_gets_a_picture_not_just_the_first_twelve()
    {
        int pictures = 0;
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entries = Enumerable.Range(0, 24).Select(i => new { code = "KS-AAAA-BBB" + "23456789ABCDEFGHJKMNPQRSTVWXYZ"[i], name = "Build " + i,
            author = new { name = "Builder" }, size = new[] { 12, 8, 20 }, propCount = 0, tags = new[] { "house" }, downloads = 0 }).ToArray();
        byte[] png = BlueprintPicturesTests.Tavern();
        using var http = new HttpClient(new ShareTests.FakeHttp(r =>
        {
            if (r.RequestUri!.AbsolutePath.EndsWith("/thumbnail"))
            {
                if (Interlocked.Increment(ref pictures) == 24) complete.TrySetResult();
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(png) };
            }
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { blueprints = entries, page = 1, more = false })) };
        }));
        var session = new PanelSessionTests.Session();
        string root = Path.GetDirectoryName(typeof(BlueprintReviewTests).Assembly.Location)!;
        using var actions = new SharePanelActions(session, new(http), root, root, new Desktop());
        using var lease = ShaperSchematicActions.Register(actions);
        using var panel = new ShaperPanel(session);
        panel.OpenJob("blueprints");
        await Task.WhenAny(complete.Task, Task.Delay(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
        Assert.Equal(24, Volatile.Read(ref pictures));
    }

    [Fact]
    public async Task Finishing_save_to_PC_refreshes_the_local_cards_without_making_the_player_press_Refresh()
    {
        string root = Path.Combine(Path.GetDirectoryName(typeof(BlueprintReviewTests).Assembly.Location)!, "bp-refresh-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using var panel = new ShaperPanel(new PanelSessionTests.Session());
            panel.SetLibraryDirectory(root); panel.Tick();
            Assert.Empty(panel.Blueprints.Items);
            File.WriteAllBytes(Path.Combine(root, "tavern.kschem"), new Schematic(1, 1, 1, [Voxel.Of(5)]) { Name = "tavern" }.ToBytes());
            typeof(ShaperPanel).GetField("refreshAfter", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(panel, Task.CompletedTask);
            // the folder is read by a worker: the card comes a few ticks later
            for (int i = 0; i < 800 && panel.Blueprints.Items.Count == 0; i++) { panel.Tick(); await Task.Delay(5, TestContext.Current.CancellationToken); }
            Assert.Contains(panel.Blueprints.Items, c => c.Name == "tavern");
        }
        finally { Directory.Delete(root, true); }
    }
}
