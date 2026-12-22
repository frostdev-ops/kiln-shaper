using Kiln;
using KilnShaper.CommandLine;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

public sealed class AutomaticPreviewTests
{
    private sealed class Probe : ShaperOperation
    {
        public override string Id => "auto-probe";
        public override string DisplayName => "Preview";
        public override string Usage => Id;
        public override ShaperTabs Tab => ShaperTabs.Shape;
        public override bool SupportsPreview => true;
        public override OperationTraits Traits => OperationTraits.Free;
        public List<int> Ran { get; } = [];
        public override Task<OperationOutcome> RunAsync(OperationContext ctx)
        {
            Ran.Add(ctx.Args.GetInt("value"));
            Assert.False(ctx.Args.Has("preview.auto"));
            return Task.FromResult(OperationOutcome.Done("Ready."));
        }
    }

    [Fact]
    public async Task Automatic_previews_keep_only_the_newest_and_do_not_drain_the_manual_budget()
    {
        var probe = new Probe();
        var settings = new ShaperServerSettings(); var permissions = new FakePermissions().Grant(new(3), ShaperNodes.Use);
        var registry = new OperationRegistry(); registry.Register(probe);
        var services = new ShaperServices(new FakeWorld(), new FakeGuard(), new FakeLocator(), () => settings, registry);
        var tick = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pipe = new RequestPipeline(services, new(permissions, () => settings), new FakeReplies(), () => 0,
            () => tick.Task);
        var tasks = Enumerable.Range(1, 20).Select(i => pipe.Submit(new(new(3), "Builder"),
            new((uint)i, probe.Id, null, new ShaperArgs().Set("preview.auto", 1).Set("value", i), RequestFlags.Preview))).ToArray();
        Assert.Empty(probe.Ran);
        tick.SetResult();
        var outcomes = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(outcomes[^1].Ok, outcomes[^1].Text);
        Assert.Equal(new[] { 20 }, probe.Ran);
        for (int i = 0; i < RequestPipeline.PreviewBurst; i++)
            Assert.True((await pipe.Submit(new(new(3), "Builder"), new(100u + (uint)i, probe.Id, null,
                new ShaperArgs().Set("value", 99), RequestFlags.Preview))).Ok);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Auto_marker_does_not_change_a_frozen_paste_fingerprint(bool applyCarriesMarker)
    {
        var f = new ClipboardFixture();
        await f.Select(0, 0, 0, 0, 0, 0);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(9);
        Assert.True((await f.Run("copy")).Ok);
        var preview = await f.RunFlags("paste", RequestFlags.Preview, "at=8,0,0", "preview.auto=1");
        Assert.True(preview.Ok, preview.Text);
        var words = new List<string> { "at=8,0,0", "preview.token=" + preview.Data!.Get("preview.token") };
        if (applyCarriesMarker) words.Add("preview.auto=1");
        var apply = await f.Run("paste", words.ToArray());
        Assert.True(apply.Ok, apply.Text);
        Assert.Single(f.World.Entries);
        Assert.Equal(Voxel.Of(9), f.World.Cells[new(8, 0, 0)]);
    }
}
