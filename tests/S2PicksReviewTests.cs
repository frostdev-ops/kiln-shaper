using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Review follow-ups for lane s2-picks.</summary>
public sealed class S2PicksReviewTests
{
    private sealed class Probe(OperationTraits traits) : ShaperOperation
    {
        public override string Id => "review-probe";
        public override string DisplayName => "Probe";
        public override string Usage => Id;
        public override ShaperTabs Tab => ShaperTabs.Shape;
        public override bool SupportsPreview => true;
        public override OperationTraits Traits => traits;
        public int Ran;
        public override Task<OperationOutcome> RunAsync(OperationContext ctx)
        {
            Ran++;
            return Task.FromResult(OperationOutcome.Done("Done."));
        }
    }

    private static (RequestPipeline Pipe, Probe Probe) Pipeline(OperationTraits traits, Func<Task> nextTick)
    {
        var probe = new Probe(traits);
        var settings = new ShaperServerSettings(); var permissions = new FakePermissions().Grant(new(3), ShaperNodes.Use);
        var registry = new OperationRegistry(); registry.Register(probe);
        var services = new ShaperServices(new FakeWorld(), new FakeGuard(), new FakeLocator(), () => settings, registry);
        return (new RequestPipeline(services, new(permissions, () => settings), new FakeReplies(), () => 0, nextTick), probe);
    }

    [Fact]
    public async Task A_crafted_blueprint_offset_far_from_the_player_is_ignored_on_a_bare_paste()
    {
        var f = new ClipboardFixture();
        // Anchor (0, 100000, 0) means "the building starts 100000 cells below the player": far out of reach.
        f.Services.Schematics.Accept(ClipboardFixture.Player, "far_house",
            new Schematic(1, 1, 1, [Voxel.Of(9)], anchor: new CellPos(0, 100000, 0)).ToBytes());
        f.Locator.Positions[ClipboardFixture.Player.Value] = new(10, 0, 0); // cell 20
        Assert.True((await f.Run("schem", "load", "far_house")).Ok);
        var paste = await f.Run("paste");
        Assert.True(paste.Ok, paste.Text);
        Assert.Equal(Voxel.Of(9), f.World.Cells.GetValueOrDefault(new(20, 0, 0)));
        var direct = await f.Run("schem", "paste", "far_house");
        Assert.True(direct.Ok, direct.Text);
        Assert.DoesNotContain(f.World.Cells.Keys, c => c.Y < -1000);
    }

    [Fact]
    public async Task A_blueprint_offset_near_the_player_is_kept()
    {
        var f = new ClipboardFixture();
        f.Services.Schematics.Accept(ClipboardFixture.Player, "near_house",
            new Schematic(4, 1, 1, [Voxel.Of(9), Voxel.Of(9), Voxel.Of(9), Voxel.Of(9)], anchor: new CellPos(3, 0, -50)).ToBytes());
        f.Locator.Positions[ClipboardFixture.Player.Value] = new(10, 0, 0); // cell 20
        Assert.True((await f.Run("schem", "load", "near_house")).Ok);
        Assert.True((await f.Run("paste")).Ok);
        Assert.Equal(Voxel.Of(9), f.World.Cells.GetValueOrDefault(new(17, 0, 50)));
    }

    [Fact]
    public async Task A_player_leaving_drops_their_waiting_automatic_preview()
    {
        var tick = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (pipe, probe) = Pipeline(OperationTraits.Free, () => tick.Task);
        var waiting = pipe.Submit(new(new(3), "Builder"),
            new(1, probe.Id, null, new ShaperArgs().Set("preview.auto", 1), RequestFlags.Preview));
        pipe.Forget(new(3));
        var outcome = await waiting.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.False(outcome.Ok);
        tick.SetResult();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(0, probe.Ran);
    }

    [Fact]
    public async Task An_apply_carrying_the_automatic_marker_still_uses_the_edit_budget()
    {
        var (pipe, probe) = Pipeline(OperationTraits.None, () => Task.CompletedTask);
        int limited = 0;
        for (uint i = 1; i <= 30; i++)
        {
            var outcome = await pipe.Submit(new(new(3), "Builder"), new(i, probe.Id, null, new ShaperArgs().Set("preview.auto", 1), RequestFlags.None));
            if (outcome.Code == RefusalCode.RateLimited) limited++;
        }
        Assert.True(limited > 0);
        Assert.True(probe.Ran < 30);
    }

    [Fact]
    public void A_welcome_from_an_older_server_without_the_refund_tail_reads_as_no_refund()
    {
        var grant = ShaperGrant.None with { PropsRefund = true };
        var writer = new NetWriter();
        writer.VarInt(ShaperProtocol.Version);
        grant.Encode(writer);
        writer.Double(.5).Position(default);
        var reader = new NetReader(writer.ToArray());
        var welcome = ShaperWelcome.Decode(ref reader);
        Assert.False(welcome.Grant.PropsRefund);
        Assert.Equal(.5, welcome.CellSize);
    }
}
