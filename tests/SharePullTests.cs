using System.Security.Cryptography;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Share;
using KilnShaper.Tests.Fakes;
using Xunit;
namespace KilnShaper.Tests;
public sealed class SharePullTests
{
    [Fact] public void Pull_pages_are_caller_scoped_ordered_bounded_and_dropped_after_disconnect()
    {
        long now = 0; using var pulls = new SharePullStore(() => now);
        byte[] bytes = ShareTests.FileBytes(100000, RandomNumberGenerator.GetBytes(200000));
        pulls.Begin(1, "token", bytes); Assert.Throws<InvalidDataException>(() => pulls.Page(2, "token", 0));
        using var copy = new MemoryStream();
        while (copy.Length < bytes.Length)
        {
            var page = pulls.Page(1, "token", (int)copy.Length); Assert.True(page.Count <= 64);
            var decoded = ShareTransferPages.Decode(page); copy.Write(decoded.Bytes);
        }
        Assert.Equal(bytes, copy.ToArray()); Assert.Throws<InvalidDataException>(() => pulls.Page(1, "token", 0));
        pulls.Drop(1); Assert.Throws<InvalidDataException>(() => pulls.Page(1, "token", 0));
        pulls.Begin(1, "new", bytes); now = ShareTransferStore.IdleMilliseconds + 1; pulls.Sweep();
        Assert.Throws<InvalidDataException>(() => pulls.Page(1, "new", 0));
    }
    [Fact] public void Pull_can_resume_or_repeat_the_last_page_without_replacing_its_snapshot()
    {
        long now = 0; using var pulls = new SharePullStore(() => now);
        byte[] bytes = ShareTests.FileBytes(100000, RandomNumberGenerator.GetBytes(200000)); byte[] expected = bytes.ToArray();
        pulls.Begin(1, "one", bytes); var first = pulls.Page(1, "one", 0);
        Assert.Equal(ShareTransferPages.Decode(first).Bytes, ShareTransferPages.Decode(pulls.Page(1, "one", 0)).Bytes);
        bytes[0] = 0; pulls.Begin(1, "one", bytes);
        Assert.Throws<InvalidDataException>(() => pulls.Begin(1, "other", expected));
        int next = first.GetInt("next"); var page = pulls.Page(1, "one", next);
        Assert.Equal(expected[next..(next + ShareTransferPages.Decode(page).Bytes.Length)], ShareTransferPages.Decode(page).Bytes);
        pulls.Drop(1); pulls.Begin(1, "new", expected);
        now = ShareTransferStore.IdleMilliseconds + 1;
        Assert.False(pulls.Contains(1, "new"));
    }
    [Fact] public void Pull_byte_budget_is_each_players_own_and_a_rate_refusal_preserves_resume()
    {
        // Only player 1 needs > BytesPerSecond (4 MiB) to hit the rate refusal and resume on the next second;
        // the others use a minimal 20-byte buffer so peak test memory stays ~8 MiB.
        long now = 0; using var pulls = new SharePullStore(() => now);
        byte[] rateBytes = new byte[ShareTransferStore.BytesPerSecond + ShareTransferPages.PageBytes];
        byte[] slotBytes = new byte[20];
        pulls.Begin(1, "token", rateBytes);
        for (uint player = 2; player <= 16; player++) pulls.Begin(player, "token", slotBytes);
        Assert.Throws<InvalidDataException>(() => pulls.Begin(2, "other", slotBytes));
        int offset = 0;
        while (offset + ShareTransferPages.PageBytes <= ShareTransferStore.BytesPerSecond) offset = pulls.Page(1, "token", offset).GetInt("next");
        Assert.Throws<InvalidDataException>(() => pulls.Page(1, "token", offset)); Assert.True(pulls.Contains(1, "token"));
        now = 1000; Assert.Equal(offset, ShareTransferPages.Decode(pulls.Page(1, "token", offset)).Offset);
        Assert.Equal(20, ShareTransferPages.Decode(pulls.Page(2, "token", 0)).Bytes.Length);
    }
    [Fact] public async Task Pull_pages_wait_until_validation_has_returned_to_the_tick()
    {
        var services = new ShaperServices(new FakeWorld(), new FakeGuard(), new FakeLocator(), () => new(), new());
        var player = new EntityId(3); services.Schematics.Accept(player, "tower", ShareTests.FileBytes());
        var state = new PlayerShaperState(player); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        services.Tasks = new PoolTasks { Gate = (_, _) => { entered.TrySetResult(); return resume.Task; } };
        OperationContext Context(ShaperArgs args) => new(new(player, "builder"), new(1, "share.transfer", null, args, RequestFlags.None), state, services.World,
            ShaperGrant.None, null, null, null, TestContext.Current.CancellationToken, services);
        var op = new ShareTransferOperation(services);
        var starting = op.RunAsync(Context(new ShaperArgs().Set("action", "pull").Set("phase", "begin").Set("name", "tower").Set("token", "pending")));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        try
        {
            var part = await op.RunAsync(Context(new ShaperArgs().Set("action", "pull").Set("phase", "part").Set("token", "pending").Set("offset", 0)));
            Assert.False(part.Ok); Assert.Contains("checking", part.Text, StringComparison.OrdinalIgnoreCase);
        }
        finally { resume.TrySetResult(); await starting; ShareServerState.Pulls(services).Dispose(); }
    }
    [Fact] public async Task Server_library_operations_need_the_server_node_and_list_fits_the_result_budget()
    {
        string root = Path.Combine(Path.GetDirectoryName(typeof(ShareTests).Assembly.Location)!, "share-server-" + Guid.NewGuid().ToString("N"));
        try
        {
            var settings = new ShaperServerSettings(); var registry = new OperationRegistry(); var perms = new FakePermissions();
            var services = new ShaperServices(new FakeWorld(), new FakeGuard(), new FakeLocator(), () => settings, registry) { Library = new ShareServerLibrary(root) };
            registry.Register(new ShareLibraryOperation(services)); var player = new EntityId(3); perms.Grant(player, ShaperNodes.Use);
            var pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());
            Task<OperationOutcome> Send(ShaperArgs a) => pipe.Submit(new(player, "Builder"), new(1, "share.library", null, a, RequestFlags.None));
            Assert.Equal(RefusalCode.NoPermission, (await Send(new ShaperArgs().Set("action", "list"))).Code);
            perms.Grant(player, ShareLibraryOperation.Permission);
            for (int i = 0; i < 30; i++) Assert.True(services.Library.Save("hut-" + i, ShareTests.FileBytes(), "Builder").Ok);
            var list = await Send(new ShaperArgs().Set("action", "list")); Assert.True(list.Ok); Assert.True(list.Data!.Count <= 64); Assert.Equal(12, list.Data.GetInt("count")); Assert.Equal(12, list.Data.GetInt("next"));
            services.Schematics.Accept(player, "Bridge", ShareTests.FileBytes());
            Assert.True((await Send(new ShaperArgs().Set("action", "save").Set("name", "Bridge"))).Ok);
            Assert.True(services.Library.TryLoad("Bridge", out _));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
