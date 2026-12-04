using System.Text.Json.Nodes;
using Kiln;
using Kiln.TestKit;
using Xunit;

namespace KilnShaper.Tests;

public sealed class TuningIntegrationTests
{
    [Fact]
    public void Commands_require_permission_and_the_tuning_tab_then_confirm_before_persisting()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnShaperMod>(); kiln.Step();
        Assert.True(mod.IsLoaded, mod.Error ?? kiln.DumpLogs());
        kiln.WritePermissions("""{ "players": { "7656119001": { "nodes": ["shaper.use"] } } }""");
        var player = kiln.Players.Join("Builder", 7656119001); kiln.Step();
        string command = "/sh tuning tier=server field=digRadius value=2";
        Assert.False(kiln.RunCommand(player, command + " confirm").Ok);
        var config = Assert.Single(Config.All, c => c.ModId == "kiln-shaper" && c.Kind == ConfigKind.Server);
        kiln.Run(() => Assert.True(config.TrySet("builder.tabs", new[] { "Select", "Tuning" }, out var error), error));
        kiln.WritePermissions("""{ "players": { "7656119001": { "nodes": ["shaper.use", "shaper.tuning"] } } }""");
        kiln.Step();
        var noConfirm = kiln.RunCommand(player, command);
        Assert.True(noConfirm.Ok, noConfirm.Text);
        Assert.Contains("confirm", noConfirm.Text);
        Assert.Equal(1d, config.Get("tuning.server.digRadius"));
        var applied = kiln.RunCommand(player, command + " confirm");
        Assert.True(applied.Ok, applied.Text + kiln.DumpLogs());
        Assert.Contains("saved", applied.Text);
        Assert.Equal(2d, config.Get("tuning.server.digRadius"));
        var saved = JsonNode.Parse(File.ReadAllText(config.FilePath), documentOptions: new() { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true })!;
        Assert.Equal(2, saved["tuning"]!["server"]!["digRadius"]!.GetValue<double>());
    }
}
