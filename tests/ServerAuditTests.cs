using Kiln;
using Kiln.TestKit;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;
using FakeWorld = KilnShaper.Tests.Fakes.FakeWorld;

namespace KilnShaper.Tests;

/// <summary>What a joined client's uploads may cost the server: nothing without the right to import, and never more than
/// the bytes that really arrived.</summary>
public sealed class UploadTests
{
    private sealed class HostMod : Mod
    {
        public override void OnLoad() { }
    }

    private static void With(string node, Action<ShaperServer, EntityId, KilnHarness> test)
    {
        using var kiln = new KilnHarness();
        var host = kiln.Load<HostMod>(new ModManifest("upload-host"));
        kiln.Step();
        Assert.True(host.IsLoaded, host.Error ?? kiln.DumpLogs());
        kiln.WritePermissions("{ \"players\": { \"7656119\": { \"name\": \"Ada\", \"nodes\": [\"" + node + "\"] } } }");
        var ada = kiln.Players.Join("Ada", 7656119);
        kiln.Step();
        kiln.As(host, () =>
        {
            using var server = new ShaperServer(((Mod)host.Instance!).Context, () => new ShaperServerSettings()) { IsChatAvailable = () => false };
            server.Start(null);
            test(server, ada.Entity, kiln);
        });
    }

    private static IEnumerable<string> Payloads(ShaperServer server, EntityId player) =>
        server.Pipeline.TryGetState(player, out var s) ? s.Extra.Keys.Where(k => k.StartsWith("payload.", StringComparison.Ordinal)) : [];

    [Fact]
    public void A_first_part_only_costs_the_bytes_it_carries()
    {
        var joiner = new ChunkJoiner();
        Assert.Null(joiner.Add(new ShaperChunk(1, 0, 200, ChunkJoiner.DefaultMaxBytes, [1, 2, 3]), out var error));
        Assert.Null(error);
        Assert.InRange(joiner.Buffered, 1, 4096);
    }

    [Fact]
    public void Starting_many_payloads_keeps_only_the_newest_few()
    {
        var joiner = new ChunkJoiner();
        for (uint id = 1; id <= 500; id++) joiner.Add(new ShaperChunk(id, 0, 2, 100, new byte[50]), out _);
        Assert.InRange(joiner.Pending, 1, 4);
        var whole = joiner.Add(new ShaperChunk(500, 1, 2, 100, new byte[50]), out var error);
        Assert.Null(error);
        Assert.Equal(100, whole!.Length);
        Assert.Null(joiner.Add(new ShaperChunk(1, 1, 2, 100, new byte[50]), out error));
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("shaper.none")]
    [InlineData("shaper.use")]
    public void A_player_who_may_not_import_uploads_nothing(string node) => With(node, (server, ada, kiln) =>
    {
        server.Upload(ada, new ShaperChunk(1, 0, 2, 4000, new byte[2000]));
        Assert.Equal(0, server.UploadBytes(ada));
        server.Upload(ada, new ShaperChunk(2, 0, 1, 3, [1, 2, 3]));
        Assert.Empty(Payloads(server, ada));
    });

    [Fact]
    public void Finished_uploads_nobody_asks_for_do_not_pile_up() => With("shaper.admin", (server, ada, kiln) =>
    {
        for (uint id = 1; id <= 50; id++) server.Upload(ada, new ShaperChunk(id, 0, 1, 3, [1, 2, 3]));
        Assert.Equal([ShaperServer.PayloadKey(50)], Payloads(server, ada));
    });

    [Fact]
    public void Broken_uploads_fill_the_log_with_one_line_per_player() => With("shaper.admin", (server, ada, kiln) =>
    {
        for (uint id = 1; id <= 50; id++) server.Upload(ada, new ShaperChunk(id, 5, 2, 3, [1]));
        Assert.Single(kiln.DumpLogs().Split('\n'), l => l.Contains("upload from player", StringComparison.Ordinal));
    });

    [Fact]
    public void An_answer_after_the_player_left_does_not_bring_their_state_back() => With("shaper.admin", (server, ada, kiln) =>
    {
        var gate = new TaskCompletionSource<OperationOutcome>();
        server.Registry.Register(new TestOp("audit-wait", OperationTraits.Free) { Body = c => gate.Task });
        server.LocalRequest(ada, new ShaperRequest(1, "audit-wait", null, new ShaperArgs(), RequestFlags.None, 0, 7));
        server.PlayerLeft(ada);
        gate.SetResult(OperationOutcome.Done("late"));
        Assert.False(server.Pipeline.TryGetState(ada, out _));
    });

}

