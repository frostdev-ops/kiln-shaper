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

    /// <summary>A file whose header claims far more cells than it holds: 27 million, 206 MB to open.</summary>
    private static byte[] Claims(int side = 300)
    {
        var small = ShareTests.FileBytes();
        string json = $$"""{"format":"kiln.schematic","version":1,"name":"Big","size":[{{side}},{{side}},{{side}}],"cellSize":0.5,"anchor":[0,0,0],"cellOrder":"x,y,z","cellEncoding":"u16le material|fill<<8, deflate","props":[]}""";
        int packed = ShareFiles.Prefix(small).Length - 4;
        return [.. "KSCHEM\r\n"u8, .. BitConverter.GetBytes(1), .. BitConverter.GetBytes(json.Length), .. System.Text.Encoding.UTF8.GetBytes(json), .. small[packed..]];
    }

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

    /// <summary>Deleting a blueprint on the PC takes the copies the server made of that file, whatever they are called, and
    /// leaves another build of the same name.</summary>
    [Fact]
    public async Task A_deleted_blueprints_copies_go_by_what_is_in_them()
    {
        var file = ShareTests.FileBytes();
        var other = file.ToArray(); other[^1] ^= 1; // as long, and not the same
        var (inbox, me, friend) = (f.Services.Schematics, ClipboardFixture.Player, new EntityId(77));
        Assert.True(inbox.Accept(me, "slice 1", file) && inbox.Accept(me, "personal-0123456789abcdef", file.ToArray()));
        Assert.True(inbox.Accept(me, "slice 2", other) && inbox.Accept(me, "small", [1]) && inbox.Accept(friend, "slice 1", file));
        ShaperArgs Forget() => new ShaperArgs().Set("action", ShareTransferOperation.ForgetAction);
        var done = await Send("share.transfer", Forget().Set("sha256", Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant()).Set("length", file.Length));
        Assert.True(done.Ok, done.Text);
        Assert.Equal(2, done.Data!.GetInt("gone"));
        Assert.Equal(["small", "slice 2"], inbox.Names(me));
        Assert.Equal(["slice 1"], inbox.Names(friend));

        Assert.Equal(1, (await Send("share.transfer", Forget().Set("name", "slice 2"))).Data!.GetInt("gone"));
        var none = await Send("share.transfer", Forget().Set("name", "slice 2"));
        Assert.True(none.Ok, none.Text);
        Assert.Equal(0, none.Data!.GetInt("gone"));
        Assert.Equal(["small"], inbox.Names(me));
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
    public async Task A_blueprint_needing_more_memory_than_there_is_is_refused_before_a_cell_is_read()
    {
        var file = Claims();
        Assert.True(f.Services.Schematics.Accept(ClipboardFixture.Player, "big", file));
        BlueprintMemory.Allowed.Value = 100L << 20;
        try
        {
            foreach (string action in new[] { "load", "paste" })
            {
                var refused = await f.Run("schem", action, "big");
                Assert.Equal(RefusalCode.TooLarge, refused.Code);
                Assert.Contains("enough free memory", refused.Text);
                Assert.Contains("27,000,000", refused.Text);
                Assert.DoesNotContain("undo", refused.Text);
            }
            // The player's own undo steps take up much of it: they hear that too.
            f.World.HistoryList.Add(new HistoryEntry(77, "Drain", 1_000_000, DateTimeOffset.UnixEpoch));
            await f.Run("undo");
            Assert.EndsWith(" MB. Your undo steps take up memory too. Leave and join again to free it; you can't undo those changes after that.",
                (await f.Run("schem", "load", "big")).Text);
            Assert.Contains("enough free memory", Assert.Throws<InvalidDataException>(() => new ShareTransfer(file.Length, ShareFiles.Prefix(file).Length, new string('0', 64), 0).AddHeader(0, ShareFiles.Prefix(file))).Message);
            // A small one never depends on what the machine reports.
            BlueprintMemory.Allowed.Value = 0;
            Assert.True(f.Services.Schematics.Accept(ClipboardFixture.Player, "hut", ShareTests.FileBytes()));
            var hut = await f.Run("schem", "load", "hut");
            Assert.True(hut.Ok, hut.Text);
        }
        finally { BlueprintMemory.Allowed.Value = null; }
        // With the memory there, its cells are read, and there aren't as many as it says.
        BlueprintMemory.Allowed.Value = long.MaxValue;
        try { Assert.Equal(RefusalCode.BadArguments, (await f.Run("schem", "load", "big")).Code); }
        finally { BlueprintMemory.Allowed.Value = null; }
    }

    [Fact]
    public void The_memory_check_refuses_only_what_can_not_fit()
    {
        const long MB = 1 << 20, share = 512 * MB; // what Kiln gives its mods, whatever the machine has
        int collected = 0;
        long used = 60 * MB;
        bool Fits(long cells) => BlueprintMemory.Fits(cells * 8, share, () => used, () => { collected++; used = 60 * MB; });
        Assert.True(Fits(10_000_000)); Assert.True(Fits(27_000_000)); Assert.True(Fits(50_000_000));
        Assert.Equal(0, collected);
        used = 480 * MB; // mostly what an earlier paste left behind
        Assert.True(Fits(27_000_000));
        Assert.Equal(1, collected);
        Assert.False(Fits(60_000_000)); // no room beside what is in use
        Assert.Equal(2, collected);
        Assert.False(Fits(2_000_000_000)); // never any room: nothing to collect for
        Assert.Equal(2, collected);
    }

    [Fact]
    public void An_ordinary_blueprint_never_depends_on_how_busy_the_machine_is()
    {
        GC.Collect(); // .NET reports the machine's load from its first collection on
        foreach (long cells in new[] { 1L, 4_194_304, 8_000_000, 20_000_000 }) Assert.Null(BlueprintMemory.WhyNot(cells));
    }

    [Fact]
    public async Task Loading_a_blueprint_keeps_to_the_cells_a_player_may_use()
    {
        var player = new EntityId(40);
        f.Settings.Builder.MaxSelectionCells = 1_000_000;
        f.Permissions.Grant(player, ShaperNodes.Use);
        Assert.True(f.Services.Schematics.Accept(player, "big", Claims()));
        var refused = await f.RunAs(player, "schem", "load", "big");
        Assert.Equal(RefusalCode.TooLarge, refused.Code);
        Assert.Contains("1,000,000", refused.Text);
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

    [Fact]
    public void A_picture_of_unpainted_blocks_is_not_empty()
    {
        byte[] Picture(byte material, byte fill) => SharePersonalFiles.Thumbnail(ShareTests.FileBytes(2, [material, fill, material, fill]));
        Assert.Equal(Picture(140, 255), Picture(140, 0));
        Assert.NotEqual(Picture(0, 0), Picture(140, 0));
        Assert.Equal(Picture(0, 0), Picture(5, 0)); // ground without fill is air
    }
}
