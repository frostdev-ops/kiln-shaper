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

    private sealed class Slow : ShaperOperation
    {
        public override string Id => "slow-probe";
        public override string DisplayName => "Preview";
        public override string Usage => Id;
        public override ShaperTabs Tab => ShaperTabs.Shape;
        public override bool SupportsPreview => true;
        public override OperationTraits Traits => OperationTraits.Free;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async Task<OperationOutcome> RunAsync(OperationContext ctx)
        {
            if (ctx.Args.GetInt("value") != 1) return OperationOutcome.Done("Ready.");
            Started.SetResult();
            await Task.Delay(Timeout.Infinite, ctx.Cancel);
            return OperationOutcome.Done("Never.");
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task A_preview_the_player_asks_for_stops_an_older_automatic_one_that_waits_or_runs(bool runs)
    {
        var probe = new Slow();
        var settings = new ShaperServerSettings(); var permissions = new FakePermissions().Grant(new(3), ShaperNodes.Use);
        var registry = new OperationRegistry(); registry.Register(probe);
        var tick = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pipe = new RequestPipeline(new(new FakeWorld(), new FakeGuard(), new FakeLocator(), () => settings, registry), new(permissions, () => settings), new FakeReplies(), () => 0, () => tick.Task);
        var older = pipe.Submit(new(new(3), "Builder"), new(1, probe.Id, null, new ShaperArgs().Set("preview.auto", 1).Set("value", 1), RequestFlags.Preview));
        var patience = TimeSpan.FromSeconds(5);
        if (runs)
        {
            tick.SetResult();
            await probe.Started.Task.WaitAsync(patience, TestContext.Current.CancellationToken);
        }
        Assert.True((await pipe.Submit(new(new(3), "Builder"), new(2, probe.Id, null, new ShaperArgs().Set("value", 2), RequestFlags.Preview))).Ok);
        var answer = await older.WaitAsync(patience, TestContext.Current.CancellationToken);
        Assert.Equal((false, RefusalCode.Busy), (answer.Ok, answer.Code));
        Assert.Equal(runs, probe.Started.Task.IsCompleted);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task A_dropped_automatic_preview_stops_or_never_starts(bool runs)
    {
        var probe = new Slow();
        var settings = new ShaperServerSettings(); var permissions = new FakePermissions().Grant(new(3), ShaperNodes.Use);
        var registry = new OperationRegistry(); registry.Register(probe);
        var tick = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pipe = new RequestPipeline(new(new FakeWorld(), new FakeGuard(), new FakeLocator(), () => settings, registry), new(permissions, () => settings), new FakeReplies(), () => 0, () => tick.Task);
        Task<OperationOutcome> Automatic(uint id, int value) =>
            pipe.Submit(new(new(3), "Builder"), new(id, probe.Id, null, new ShaperArgs().Set("preview.auto", 1).Set("value", value), RequestFlags.Preview));
        var dropped = Automatic(1, 1);
        var patience = TimeSpan.FromSeconds(5);
        if (runs)
        {
            tick.SetResult();
            await probe.Started.Task.WaitAsync(patience, TestContext.Current.CancellationToken);
        }
        Assert.False(pipe.Cancel(new(3), 9)); // another request's
        Assert.True(pipe.Cancel(new(3), 1));
        Assert.False((await dropped.WaitAsync(patience, TestContext.Current.CancellationToken)).Ok);
        tick.TrySetResult();
        var next = await Automatic(2, 2).WaitAsync(patience, TestContext.Current.CancellationToken);
        Assert.True(next.Ok, next.Text);
        Assert.Equal(runs, probe.Started.Task.IsCompleted);
    }

    private sealed class Hungry : ShaperOperation
    {
        public override string Id => "hungry-probe";
        public override string DisplayName => "Preview";
        public override string Usage => Id;
        public override ShaperTabs Tab => ShaperTabs.Shape;
        public override bool SupportsPreview => true;
        public override OperationTraits Traits => OperationTraits.Free;
        public override Task<OperationOutcome> RunAsync(OperationContext ctx) =>
            ctx.Args.GetInt("value") == 1 ? throw new OutOfMemoryException() : Task.FromResult(OperationOutcome.Done("Ready."));
    }

    [Fact]
    public async Task Automatic_previews_go_on_after_one_ran_out_of_memory()
    {
        var probe = new Hungry();
        var settings = new ShaperServerSettings(); var permissions = new FakePermissions().Grant(new(3), ShaperNodes.Use);
        var registry = new OperationRegistry(); registry.Register(probe);
        var pipe = new RequestPipeline(new(new FakeWorld(), new FakeGuard(), new FakeLocator(), () => settings, registry), new(permissions, () => settings), new FakeReplies(), () => 0, () => Task.CompletedTask);
        foreach (int value in new[] { 1, 2 })
        {
            var answer = await pipe.Submit(new(new(3), "Builder"), new((uint)value, probe.Id, null, new ShaperArgs().Set("preview.auto", 1).Set("value", value), RequestFlags.Preview))
                .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Equal(value == 2, answer.Ok);
            if (value == 1) Assert.Equal((RefusalCode.TooLarge, true), (answer.Code, answer.Text.Contains("more memory than is free", StringComparison.Ordinal)));
        }
        // The queue itself: whatever ends its work, it takes the next.
        var queue = new AutomaticPreviewQueue(() => Task.CompletedTask);
        Assert.False((await queue.Submit(_ => throw new OutOfMemoryException()).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken)).Ok);
        Assert.True((await queue.Submit(_ => Task.FromResult(OperationOutcome.Done("Ready."))).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken)).Ok);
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
