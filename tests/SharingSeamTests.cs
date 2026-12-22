using Kiln;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

public sealed class SharingSeamTests
{
    private static readonly EntityId Ada = new(3), Bo = new(4);

    [Fact]
    public void The_inbox_keeps_schematics_per_player_within_its_caps()
    {
        var inbox = new MemorySchematicInbox(maxPerPlayer: 2, maxBytesPerPlayer: 10);
        Assert.True(inbox.Accept(Ada, "Tower", [1, 2, 3]));
        Assert.True(inbox.Accept(Ada, "Bridge", [4, 5, 6]));
        Assert.True(inbox.Accept(Bo, "Tower", [9]));
        Assert.True(inbox.TryGet(Ada, "tower", out var t));
        Assert.Equal([1, 2, 3], t);
        Assert.True(inbox.TryGet(Bo, "Tower", out var b));
        Assert.Equal([9], b);
        // A third pushes out the oldest; the same name replaces.
        Assert.True(inbox.Accept(Ada, "Hall", [7]));
        Assert.Equal(["Hall", "Bridge"], inbox.Names(Ada));
        Assert.True(inbox.Accept(Ada, "BRIDGE", [8, 8]));
        Assert.Equal(["BRIDGE", "Hall"], inbox.Names(Ada));
        // Over the byte budget: older ones go. 32.23 port: one alone over the player's share is kept on its own (no size
        // cap on one Blueprint); only the server's budget refuses.
        Assert.True(inbox.Accept(Ada, "Huge", new byte[11]));
        Assert.Equal(["Huge"], inbox.Names(Ada));
        Assert.True(inbox.Accept(Ada, "Big", new byte[9]));
        Assert.Equal(["Big"], inbox.Names(Ada));
        Assert.False(inbox.Accept(Ada, "", [1]));
        Assert.False(inbox.Accept(Ada, "bad\nname", [1]));
        Assert.False(inbox.Accept(EntityId.None, "x", [1]));
        Assert.True(inbox.Remove(Ada, "big"));
        Assert.Empty(inbox.Names(Ada));
        inbox.Forget(Bo);
        Assert.False(inbox.TryGet(Bo, "Tower", out _));
    }

    // Loading Blueprints from the PC doesn't push out what "schem save" keeps here.
    [Fact]
    public void Blueprints_loaded_from_the_pc_make_room_before_copies_that_are_only_on_the_server()
    {
        var inbox = new MemorySchematicInbox(maxPerPlayer: 3);
        Assert.True(inbox.Accept(Ada, "Tower", [1]));
        Assert.True(inbox.Accept(Ada, "personal-1", [1]));
        Assert.True(inbox.Accept(Ada, "personal-2", [1]));
        Assert.True(inbox.Accept(Ada, "personal-3", [1]));
        Assert.Equal(["personal-3", "personal-2", "Tower"], inbox.Names(Ada));
        Assert.True(inbox.Accept(Ada, "Hall", [1]));
        Assert.True(inbox.Accept(Ada, "Bridge", [1]));
        Assert.Equal(["Bridge", "Hall", "Tower"], inbox.Names(Ada));
        Assert.True(inbox.Accept(Ada, "personal-4", [1])); // the new one stays: the oldest goes
        Assert.Equal(["personal-4", "Bridge", "Hall"], inbox.Names(Ada));
    }

    [Fact]
    public void The_inbox_has_a_server_wide_budget_and_drops_only_the_uploaders_oldest()
    {
        long budget = 10;
        var inbox = new MemorySchematicInbox(maxPerPlayer: 8, maxBytesPerPlayer: 8, maxBytesTotal: () => budget);
        Assert.True(inbox.Accept(Ada, "a1", new byte[4]));
        Assert.True(inbox.Accept(Bo, "b1", new byte[4]));
        Assert.Equal(8, inbox.BytesHeld);
        // Full: only Bo's own older entry goes, even though Ada's is older.
        Assert.True(inbox.Accept(Bo, "b2", new byte[4]));
        Assert.Equal(["a1"], inbox.Names(Ada));
        Assert.Equal(["b2"], inbox.Names(Bo));
        Assert.Equal(8, inbox.BytesHeld);
        // One alone over the budget is refused; the setting is read on every upload.
        budget = 6;
        Assert.False(inbox.Accept(Ada, "big", new byte[7]));
        Assert.True(inbox.Accept(Ada, "a2", new byte[2]));
        Assert.Equal(["a2"], inbox.Names(Ada));
        Assert.Equal(["b2"], inbox.Names(Bo));
        Assert.Equal(6, inbox.BytesHeld);
        inbox.Forget(Bo);
        Assert.Equal(2, inbox.BytesHeld);
    }

    [Fact]
    public void A_blueprint_over_the_players_share_replaces_only_their_older_entries()
    {
        var inbox = new MemorySchematicInbox(maxBytesPerPlayer: 8, maxBytesTotal: () => 20);
        Assert.True(inbox.Accept(Ada, "a1", new byte[4]));
        Assert.True(inbox.Accept(Bo, "b1", new byte[4]));
        Assert.True(inbox.Accept(Bo, "b2", new byte[4]));
        Assert.True(inbox.Accept(Bo, "huge", new byte[12]));
        Assert.Equal(new[] { "a1" }, inbox.Names(Ada));
        Assert.Equal(new[] { "huge" }, inbox.Names(Bo));
        Assert.Equal(16, inbox.BytesHeld);
        Assert.True(inbox.Accept(Bo, "HUGE", new byte[10]));
        Assert.Equal(14, inbox.BytesHeld);
        inbox.Forget(Bo);
        Assert.Equal(4, inbox.BytesHeld);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(9)]
    public void Uploads_make_room_only_in_the_uploaders_inbox_and_refusals_are_atomic(int size)
    {
        var inbox = new MemorySchematicInbox(maxBytesPerPlayer: 8, maxBytesTotal: () => 12);
        Assert.True(inbox.Accept(Ada, "a1", new byte[4]));
        Assert.True(inbox.Accept(Bo, "b1", new byte[4]));
        Assert.True(inbox.Accept(Bo, "b2", new byte[4]));
        Assert.Equal(new[] { "a1" }, inbox.Names(Ada));
        Assert.Equal(new[] { "b2", "b1" }, inbox.Names(Bo));
        Assert.Equal(12, inbox.BytesHeld);
        // Replacing Bo's own entries can free eight bytes, never Ada's four.
        Assert.Equal(size <= 8, inbox.Accept(Bo, "B1", new byte[size]));
        Assert.Equal(new[] { "a1" }, inbox.Names(Ada));
        Assert.Equal(size <= 8 ? new[] { "B1", "b2" } : new[] { "b2", "b1" }, inbox.Names(Bo));
        Assert.Equal(12, inbox.BytesHeld);
        inbox.Forget(Bo);
        Assert.Equal(4, inbox.BytesHeld);
        Assert.True(inbox.Remove(Ada, "a1"));
        Assert.Equal(0, inbox.BytesHeld);
    }

    [Fact]
    public void Services_carry_a_default_inbox()
    {
        var services = new ShaperServices(new FakeWorld(), new FakeGuard(), new FakeLocator(), () => new ShaperServerSettings(), new OperationRegistry());
        var inbox = Assert.IsType<MemorySchematicInbox>(services.Schematics);
        Assert.Equal(256L << 20, inbox.MaxBytesTotal);
        // No library until M10 swaps one in: it refuses in plain words.
        var library = services.Library;
        Assert.False(library.Available);
        Assert.Equal("This server has no blueprint library.", library.WhyUnavailable);
        Assert.Empty(library.List(0, 10).Items);
        Assert.False(library.TryLoad("Tower", out var none));
        Assert.Empty(none);
        var save = library.Save("Tower", [1], "Ada");
        Assert.False(save.Ok);
        Assert.Equal(library.WhyUnavailable, save.Text);
        Assert.False(library.Delete("Tower").Ok);
    }

    private sealed class Fetcher(string wants) : IShaperClientFeature
    {
        public List<(string Op, ShaperArgs Args)> Ran { get; } = [];
        public bool TryCommand(string op, ShaperArgs args)
        {
            if (args.Positional(1) != wants) return false;
            Ran.Add((op, args));
            return true;
        }
        public void Dispose() { }
    }

    private sealed class Plain : IShaperClientFeature
    {
        public void Dispose() { }
    }

    private sealed class ForwardOp : ShaperOperation
    {
        public override string Id => "schemcode";
        public override string DisplayName => "Share code";
        public override ShaperTabs Tab => ShaperTabs.Schematics;
        public override OperationTraits Traits => OperationTraits.Free;
        public override string Usage => "";
        public override Task<OperationOutcome> RunAsync(OperationContext ctx) => Task.FromResult(ClientCommand.Forward(ctx, "Fetching it..."));
    }

    [Fact]
    public async Task A_client_run_command_goes_back_to_the_player_s_client_and_its_features()
    {
        var world = new FakeWorld();
        var registry = new OperationRegistry();
        var services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => new ShaperServerSettings(), registry);
        registry.Register(new ForwardOp());
        var perms = new FakePermissions();
        perms.Grant(Ada, ShaperNodes.Use);
        var pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => new ShaperServerSettings()), new FakeReplies());
        var args = new ShaperArgs().Set(ShaperArgs.PositionalKey(0), "load").Set(ShaperArgs.PositionalKey(1), "KS-ABCD");
        var outcome = await pipe.Submit(new ShaperCaller(Ada, "ada"), new ShaperRequest(1, "schemcode", null, args, RequestFlags.None));
        Assert.True(outcome.Ok, outcome.Text);
        Assert.True(ShaperServer.ToClient(outcome));
        Assert.True(ClientCommand.IsForward(outcome.Data, out var op, out var back));
        Assert.Equal("schemcode", op);
        Assert.Equal("KS-ABCD", back.Positional(1));
        Assert.False(back.Has(ClientCommand.Key));

        var fetcher = new Fetcher("KS-ABCD");
        Assert.True(ShaperFeatures.OfferCommand([new Plain(), fetcher], op, back, null));
        Assert.Single(fetcher.Ran);
        Assert.False(ShaperFeatures.OfferCommand([new Plain(), new Fetcher("other")], op, back, null));
        Assert.False(ShaperServer.ToClient(OperationOutcome.Done("plain")));
    }
}
