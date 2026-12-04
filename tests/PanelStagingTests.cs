using KilnShaper.Panel;
using Kiln.TestKit;
using Xunit;
namespace KilnShaper.Tests;
[CollectionDefinition("Panel staging", DisableParallelization = true)]
public sealed class PanelStagingCollection;
[Collection("Panel staging")]
public sealed class PanelStagingTests
{
    [Fact] public async Task Off_client_thread_staging_and_list_reads_are_dispatched_by_the_client_tick()
    {
        using var kiln = new KilnHarness();
        var session = new PanelSessionTests.Session { Connected = false };
        var p = kiln.Run(() => new ShaperPanel(session));
        kiln.Run(p.Start); session.Connected = true;
        Assert.True(await Task.Run(() => ShaperPanelStaging.TryStage(new("props")), TestContext.Current.CancellationToken));
        await Task.Run(p.RefreshHistory, TestContext.Current.CancellationToken);
        Assert.Empty(session.Sent);
        kiln.Run(p.Tick);
        Assert.Equal(new[] { "props", "history" }, session.Sent.Select(x => x.Op));
        kiln.Run(p.Dispose);
    }
    [Fact] public void Persistent_hook_uses_the_same_frozen_draft_and_retires_with_its_panel()
    {
        var session = new PanelSessionTests.Session(); var p = new ShaperPanel(session);
        var args = new Dictionary<string, string> { ["kind"] = "place" };
        Assert.True(ShaperPanelStaging.TryStage(new("props", Parameters: args)));
        args["kind"] = "delete";
        Assert.Equal("place", p.State.Draft!.Parameters!["kind"]);
        Assert.Equal("place", session.Sent[0].Args.GetString("kind"));
        p.Dispose(); Assert.False(ShaperPanelStaging.TryStage(new("props")));
    }
}
