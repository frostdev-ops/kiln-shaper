using System.Security.Cryptography;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Share;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

public sealed class ShareOperationTests
{
    [Fact] public async Task Transfer_is_import_gated_not_edit_rate_limited_and_previews_cannot_mutate_it()
    {
        var world = new FakeWorld(); var registry = new OperationRegistry(); var settings = new ShaperServerSettings();
        var services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => settings, registry);
        var permissions = new FakePermissions(); var player = new EntityId(3);
        permissions.Grant(player, ShaperNodes.Use);
        registry.Register(new ShareTransferOperation(services));
        var pipe = new RequestPipeline(services, new ShaperPolicy(permissions, () => settings), new FakeReplies());
        var bytes = ShareTests.FileBytes(); var prefix = ShareFiles.Prefix(bytes);
        var args = new ShaperArgs().Set("action", "begin").Set("token", "test").Set("length", bytes.Length).Set("header", prefix.Length).Set("sha256", Convert.ToHexString(SHA256.HashData(bytes)));
        async Task<OperationOutcome> Send(ShaperArgs a, RequestFlags flags = RequestFlags.None) => await pipe.Submit(new(player, "builder"), new(1, "share.transfer", null, a, flags));
        Assert.Equal(RefusalCode.NoImport, (await Send(args)).Code);
        permissions.Grant(player, ShaperNodes.SchematicsImport);
        Assert.Equal(RefusalCode.NoPreview, (await Send(args, RequestFlags.Preview)).Code);
        Assert.True((await Send(args)).Ok);
        var head = ShareTransferPages.Encode(new(0, prefix)).Set("action", "header").Set("token", "test");
        Assert.True((await Send(head)).Ok);
        var body = ShareTransferPages.Encode(new(0, bytes)).Set("action", "file").Set("token", "test");
        Assert.True((await Send(body)).Ok);
        var complete = await Send(new ShaperArgs().Set("action", "finish").Set("token", "test").Set("name", "Hut"));
        Assert.True(complete.Ok, complete.Text);
        Assert.True(services.Schematics.TryGet(player, "Hut", out var accepted)); Assert.Equal(bytes, accepted);
        Assert.False(services.Schematics.TryGet(new EntityId(4), "Hut", out _));
        Assert.True((await Send(args)).Ok); Assert.True((await Send(head)).Ok); Assert.True((await Send(body)).Ok);
        complete = await Send(new ShaperArgs().Set("action", "finish").Set("token", "test").Set("name", "Hut"));
        Assert.True(complete.Ok, complete.Text); Assert.Contains("replac", complete.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(OperationTraits.Free | OperationTraits.Import, new ShareTransferOperation(services).Traits);
    }

    [Fact] public void Transfers_have_a_separate_byte_rate_budget()
    {
        using var store = new ShareTransferStore(() => 1000);
        var bytes = ShareTests.FileBytes(); var prefix = ShareFiles.Prefix(bytes);
        store.Begin(1, "x", bytes.Length, prefix.Length, new string('0', 64), 0);
        store.Charge(1, "x", ShareTransferStore.BytesPerSecond);
        Assert.Throws<InvalidDataException>(() => store.Charge(1, "x", 1));
    }
}
