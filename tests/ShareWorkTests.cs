using System.Security.Cryptography;
using Kiln;
using KilnShaper.Core.Schematics;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Share;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>What sharing costs the server: files are checked once and off its tick (SEC-10, PERF-12), players don't wait for
/// each other's transfers (SEC-13), and a file that needs more memory than there is isn't opened (SEC-11).</summary>
public sealed class ShareWorkTests : IDisposable
{
    private readonly string root = Path.Combine(Environment.GetEnvironmentVariable("SHAPER_TEST_TEMP") ?? AppContext.BaseDirectory, "share-work-" + Guid.NewGuid().ToString("N"));
    private readonly ClipboardFixture f = new();
    private readonly TickThread tick = new();
    private uint id = 500;

    public void Dispose()
    {
        tick.Dispose();
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    private Task<OperationOutcome> Send(string op, ShaperArgs args) => Send(ClipboardFixture.Player, op, args);
    private Task<OperationOutcome> Send(EntityId player, string op, ShaperArgs args) =>
        tick.Run(() => f.Pipe.Submit(new(player, "Builder"), new(++id, op, null, args, RequestFlags.None)));

    private static ShaperArgs Step(string action) => new ShaperArgs().Set("action", action).Set("token", "t");
    private static ShaperArgs Begin(byte[] file, int? length = null) => Step("begin").Set("length", length ?? file.Length)
        .Set("header", ShareFiles.Prefix(file).Length).Set("sha256", Convert.ToHexString(SHA256.HashData(file)));
    private static ShaperArgs Page(string kind, byte[] bytes) => ShareTransferPages.Encode(new(0, bytes)).Set("action", kind).Set("token", "t");

    [Fact]
    public async Task An_upload_finished_twice_is_checked_once_and_off_the_tick()
    {
        var file = ShareTests.FileBytes();
        var tasks = new PoolTasks();
        f.Services.Tasks = tasks;
        Assert.True((await Send("share.transfer", Begin(file))).Ok);
        Assert.True((await Send("share.transfer", Page("header", ShareFiles.Prefix(file)))).Ok);
        Assert.True((await Send("share.transfer", Page("file", file))).Ok);
        Assert.Single(tasks.Runs); // the header
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tasks.Gate = (_, _) => hold.Task;
        var first = Send("share.transfer", Step("finish").Set("name", "Hut"));
        var second = await Send("share.transfer", Step("finish").Set("name", "Hut"));
        Assert.Equal(RefusalCode.Busy, second.Code);
        hold.SetResult();
        var done = await first;
        Assert.True(done.Ok, done.Text);
        Assert.Equal(2, tasks.Runs.Count);
        Assert.All(tasks.Runs, r => { Assert.Equal("shaper.share.check", r.Name); Assert.NotEqual(tick.ThreadId, r.Thread); });
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "Hut", out var kept));
        Assert.Equal(file, kept);
    }

    [Fact]
    public async Task Every_player_can_send_and_fetch_at_the_same_time()
    {
        var file = ShareTests.FileBytes();
        for (uint p = 20; p < 36; p++)
        {
            var player = new EntityId(p);
            f.Permissions.Grant(player, ShaperNodes.Admin);
            var began = await Send(player, "share.transfer", Begin(file));
            Assert.True(began.Ok, began.Text);
            Assert.True(f.Services.Schematics.Accept(player, "hut", file));
            var pull = await Send(player, "share.transfer", new ShaperArgs().Set("action", "pull").Set("phase", "begin").Set("name", "hut").Set("token", "p"));
            Assert.True(pull.Ok, pull.Text);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(file)), pull.Data!.GetString("sha256"));
        }
    }

    [Fact]
    public async Task A_file_the_server_has_no_room_for_is_refused_before_it_is_sent()
    {
        f.Services.Schematics = new MemorySchematicInbox(maxBytesTotal: () => 1000);
        var began = await Send("share.transfer", Begin(ShareTests.FileBytes(), length: 1001));
        Assert.False(began.Ok);
        Assert.Contains("cannot keep", began.Text);
        Assert.True((await Send("share.transfer", Begin(ShareTests.FileBytes()))).Ok);
    }

    [Fact]
    public async Task The_server_library_reads_and_writes_files_off_the_tick_and_checks_a_file_once()
    {
        var library = new ShareServerLibrary(root);
        f.Services.Library = library;
        var tasks = new PoolTasks();
        f.Services.Tasks = tasks;
        Assert.True(f.Services.Schematics.Accept(ClipboardFixture.Player, "hut", ShareTests.FileBytes()));
        var save = new ShaperArgs().Set("action", "save").Set("name", "hut");
        Assert.True((await Send("share.library", save)).Ok);
        Assert.Single(tasks.Runs);
        Assert.Equal(1, (await Send("share.library", new ShaperArgs().Set("action", "list"))).Data!.GetInt("count"));
        Assert.Contains("hut", (await Send("schem", new ShaperArgs().Set("action", "list"))).Text);
        Assert.True((await Send("share.library", new ShaperArgs().Set("action", "delete").Set("name", "hut").Set("confirm", true))).Ok);
        Assert.Equal(4, tasks.Runs.Count);
        Assert.All(tasks.Runs, r => { Assert.Equal("shaper.library", r.Name); Assert.NotEqual(tick.ThreadId, r.Thread); });
        Assert.Empty(Directory.GetFiles(root));
    }

    [Fact]
    public async Task A_blueprint_saved_by_someone_else_meanwhile_is_not_replaced_without_asking()
    {
        var library = new ShareServerLibrary(root);
        f.Services.Library = library;
        var tasks = new PoolTasks();
        f.Services.Tasks = tasks;
        Assert.True(f.Services.Schematics.Accept(ClipboardFixture.Player, "hut", ShareTests.FileBytes()));
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tasks.Gate = (_, _) => hold.Task;
        var save = new ShaperArgs().Set("action", "save").Set("name", "hut");
        var saving = Send("share.library", save);
        var theirs = ShareTests.FileBytes(3);
        Assert.True(library.Save("hut", theirs, "Someone").Ok);
        hold.SetResult();
        var asked = await saving;
        Assert.True(asked.Data!.GetBool("confirm"), asked.Text);
        Assert.True(library.TryLoad("hut", out var kept));
        Assert.Equal(theirs, kept);
        Assert.True((await Send("share.library", save.Set("confirm", true))).Ok);
        Assert.True(library.TryLoad("hut", out kept));
        Assert.Equal(ShareTests.FileBytes(), kept);
    }
}
