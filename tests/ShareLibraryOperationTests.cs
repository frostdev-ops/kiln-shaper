using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Share;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

public sealed class ShareLibraryOperationTests : IDisposable
{
    private readonly string root = Path.Combine(Environment.GetEnvironmentVariable("SHAPER_TEST_TEMP") ?? AppContext.BaseDirectory, "library-" + Guid.NewGuid().ToString("N"));
    private readonly EntityId player = new(3);
    private readonly FakePermissions permissions = new();
    private readonly ShaperServices services;
    private readonly RequestPipeline pipe;
    private uint id;
    public ShareLibraryOperationTests()
    {
        var settings = new ShaperServerSettings(); var registry = new OperationRegistry();
        services = new(new FakeWorld(), new FakeGuard(), new FakeLocator(), () => settings, registry) { Library = new ShareServerLibrary(root) };
        registry.Register(new ShareLibraryOperation(services)); registry.Register(new ShareTransferOperation(services)); registry.Register(new SharePullOperation(services));
        permissions.Grant(player, ShaperNodes.Use);
        pipe = new(services, new ShaperPolicy(permissions, () => settings), new FakeReplies());
    }
    private Task<OperationOutcome> Send(string op, ShaperArgs args, bool command = false, EntityId? who = null) =>
        pipe.Submit(new(who ?? player, "builder", FromCommand: command), new(++id, op, null, args, RequestFlags.None));
    private Task<OperationOutcome> Library(string action, string name = "tower", bool command = false, bool confirm = false) =>
        Send("share.library", new ShaperArgs().Set("#0", action).Set("#1", name).Set("#2", confirm ? "confirm" : ""), command);

    [Fact] public async Task Every_library_action_needs_the_server_permission_and_previews_are_refused()
    {
        services.Schematics.Accept(player, "tower", ShareTests.FileBytes());
        foreach (string action in new[] { "list", "save", "delete", "pull" })
            Assert.Equal(RefusalCode.NoPermission, (await Library(action)).Code);
        permissions.Grant(player, ShareLibraryOperation.Permission);
        Assert.True((await Library("save")).Ok);
        Assert.True(services.Library.TryLoad("tower", out _));
        var preview = await pipe.Submit(new(player, "builder"), new(++id, "share.library", null,
            new ShaperArgs().Set("action", "delete").Set("name", "tower").Set("confirm", true), RequestFlags.Preview));
        Assert.Equal(RefusalCode.NoPreview, preview.Code); Assert.True(services.Library.TryLoad("tower", out _));
    }

    [Fact] public async Task Overwrite_and_delete_prompt_with_the_exact_command_and_resolve_again_on_confirm()
    {
        permissions.Grant(player, ShareLibraryOperation.Permission);
        byte[] old = ShareTests.FileBytes(), replacement = ShareTests.FileBytes(7);
        services.Schematics.Accept(player, "tower", old);
        Assert.True((await Library("save", command: true)).Ok);
        services.Schematics.Accept(player, "tower", replacement);
        var prompt = await Library("save", command: true);
        Assert.True(prompt.Ok); Assert.Contains("/sh share.library save tower confirm", prompt.Text);
        Assert.True(services.Library.TryLoad("tower", out var unchanged)); Assert.Equal(old, unchanged);
        Assert.True((await Library("save", command: true, confirm: true)).Ok);
        Assert.True(services.Library.TryLoad("tower", out var saved)); Assert.Equal(replacement, saved);
        prompt = await Library("delete", command: true); Assert.Contains("/sh share.library delete tower confirm", prompt.Text);
        Assert.True(services.Library.TryLoad("tower", out _));
        Assert.True(services.Library.Delete("tower").Ok);
        Assert.False((await Library("delete", command: true, confirm: true)).Ok);
    }

    [Fact] public async Task Panel_mutations_need_an_explicit_confirm_flag_and_list_round_trips_all_pages()
    {
        permissions.Grant(player, ShareLibraryOperation.Permission);
        services.Schematics.Accept(player, "tower", ShareTests.FileBytes());
        Assert.True((await Library("save")).Ok);
        var result = await Library("delete"); Assert.True(result.Ok); Assert.True(services.Library.TryLoad("tower", out _));
        Assert.True((await Send("share.library", new ShaperArgs().Set("action", "delete").Set("name", "tower").Set("confirm", true))).Ok);
        for (int i = 0; i < 30; i++) Assert.True(services.Library.Save("hut_" + i.ToString("D2"), ShareTests.FileBytes(), "builder").Ok);
        var names = new List<string>(); int offset = 0;
        do
        {
            result = await Send("share.library", new ShaperArgs().Set("action", "list").Set("offset", offset));
            Assert.True(result.Ok, result.Text); var data = result.Data!; Assert.True(data.Count <= ShaperProtocol.MaxArgs);
            var writer = new NetWriter(1024); new ShaperResult(1, "share.library", true, 0, 0, result.Text, data).Encode(writer);
            var reader = new NetReader(writer.ToArray()); Assert.Equal(data.Count, ShaperResult.Decode(ref reader).Data.Count);
            names.AddRange(Enumerable.Range(0, data.GetInt("count")).Select(i => data.GetString($"row.{i}.name")));
            offset = data.GetInt("next");
        } while (offset >= 0);
        Assert.Equal(30, names.Distinct().Count());
    }

    [Fact] public async Task Typed_library_pull_forwards_to_the_client_after_the_pipeline_checks_its_node()
    {
        Assert.Equal(RefusalCode.NoPermission, (await Library("pull", command: true)).Code);
        permissions.Grant(player, ShareLibraryOperation.Permission);
        var result = await Library("pull", command: true);
        Assert.True(result.Ok, result.Text); Assert.True(ClientCommand.IsForward(result.Data, out var op, out var args));
        Assert.Equal("share.library", op); Assert.Equal("pull", args.Positional(0)); Assert.Equal("tower", args.Positional(1));
    }
    [Fact] public async Task A_building_named_confirm_still_needs_a_separate_confirmation_word()
    {
        permissions.Grant(player, ShareLibraryOperation.Permission);
        Assert.True(services.Library.Save("confirm", ShareTests.FileBytes(), "builder").Ok);
        var prompt = await Library("delete", "confirm", command: true);
        Assert.True(prompt.Ok); Assert.True(services.Library.TryLoad("confirm", out _));
        Assert.Contains("/sh share.library delete confirm confirm", prompt.Text);
        Assert.True((await Library("delete", "confirm", command: true, confirm: true)).Ok);
        Assert.False(services.Library.TryLoad("confirm", out _));
    }
    [Fact] public void Every_listing_route_declares_the_read_budget()
    {
        var args = new ShaperArgs().Set("action", "pull").Set("phase", "list"); var request = new ShaperRequest(1, "share.library", null, args, RequestFlags.None);
        Assert.Equal(OperationTraits.Read, new ShareLibraryOperation(services).TraitsFor(request));
        Assert.Equal(OperationTraits.Read, new ShareTransferOperation(services).TraitsFor(request));
        Assert.Equal(OperationTraits.Read, new SharePullOperation(services).TraitsFor(request));
    }
    [Fact] public async Task A_failed_pull_validation_releases_its_slot_and_cannot_be_resumed()
    {
        services.Schematics.Accept(player, "broken", new byte[30]);
        var result = await Send("share.transfer", new ShaperArgs().Set("action", "pull").Set("phase", "begin").Set("token", "broken").Set("name", "broken"));
        Assert.False(result.Ok); Assert.False(ShareServerState.Pulls(services).Contains(player.Value, "broken"));
    }
    [Fact] public async Task Pulls_do_not_need_import_permission_and_library_start_still_needs_its_node()
    {
        byte[] bytes = ShareTests.FileBytes(); services.Schematics.Accept(player, "tower", bytes);
        var begin = new ShaperArgs().Set("action", "pull").Set("phase", "begin").Set("name", "tower").Set("token", "inbox");
        var started = await Send("share.transfer", begin); Assert.True(started.Ok, started.Text);
        Assert.Equal(bytes.Length, started.Data!.GetInt("length"));
        Assert.True((await Send("share.transfer", new ShaperArgs().Set("action", "pull").Set("phase", "drop").Set("token", "inbox"))).Ok);
        Assert.True(services.Library.Save("tower", bytes, "builder").Ok);
        begin = new ShaperArgs().Set("action", "pull").Set("phase", "begin").Set("name", "tower").Set("token", "library");
        Assert.Equal(RefusalCode.NoPermission, (await Send("share.library", begin)).Code);
        permissions.Grant(player, ShareLibraryOperation.Permission);
        started = await Send("share.library", begin); Assert.True(started.Ok, started.Text);
        Assert.True(services.Library.Delete("tower").Ok);
        var part = await Send("share.transfer", new ShaperArgs().Set("action", "pull").Set("phase", "part").Set("token", "library").Set("offset", 0));
        Assert.True(part.Ok, part.Text); Assert.Equal(bytes, ShareTransferPages.Decode(part.Data!).Bytes);
        Assert.False((await Send("share.transfer", new ShaperArgs().Set("action", "pull").Set("phase", "part").Set("token", "library").Set("offset", 0), who: new EntityId(4))).Ok);
    }
    [Fact] public async Task A_server_copy_with_spaces_saves_under_its_plain_lowercase_name()
    {
        permissions.Grant(player, ShareLibraryOperation.Permission);
        services.Schematics.Accept(player, "My House", ShareTests.FileBytes());
        var typed = await Library("save", "my_house", command: true);
        Assert.True(typed.Ok, typed.Text); Assert.True(services.Library.TryLoad("my_house", out _));
        Assert.True(services.Library.Delete("my_house").Ok);
        var panel = await Send("share.library", new ShaperArgs().Set("action", "save").Set("name", "My House"));
        Assert.True(panel.Ok, panel.Text); Assert.True(services.Library.TryLoad("my_house", out _));
    }
    [Fact] public async Task Pulling_a_damaged_library_file_says_it_is_damaged()
    {
        permissions.Grant(player, ShareLibraryOperation.Permission);
        Directory.CreateDirectory(root); File.WriteAllBytes(Path.Combine(root, "tower.kschem"), new byte[40]);
        var result = await Send("share.library", new ShaperArgs().Set("action", "pull").Set("phase", "begin").Set("name", "tower").Set("token", "t"));
        Assert.False(result.Ok); Assert.Contains("damaged", result.Text);
        result = await Send("share.library", new ShaperArgs().Set("action", "pull").Set("phase", "begin").Set("name", "gone").Set("token", "t"));
        Assert.False(result.Ok); Assert.Contains("not in the server library", result.Text);
    }
    public void Dispose() { pipe.Clear(); if (Directory.Exists(root)) Directory.Delete(root, true); }
}
