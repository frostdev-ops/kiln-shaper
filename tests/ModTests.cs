using Kiln.TestKit;
using Xunit;

namespace KilnShaper.Tests;

public sealed class ModTests
{
    [Fact]
    public void The_mod_loads_and_steps()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnShaperMod>();
        kiln.Step();
        Assert.True(mod.IsLoaded, mod.Error ?? kiln.DumpLogs());
        Assert.True(kiln.HasLog("Kiln Shaper loaded", mod.Id), kiln.DumpLogs());
    }
}

public sealed class CommandSmokeTests
{
    [Fact]
    public void Sh_and_double_slash_commands_run_through_the_pipeline_in_kilns_real_loader()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnShaperMod>();
        kiln.Step();
        Assert.True(mod.IsLoaded, mod.Error ?? kiln.DumpLogs());
        kiln.WritePermissions("""{ "players": { "7656119": { "name": "Ada", "nodes": ["shaper.use"] } } }""");
        var ada = kiln.Players.Join("Ada", 7656119);
        var bo = kiln.Players.Join("Bo", 7656120);
        kiln.Step();

        var refused = kiln.RunCommand(bo, "/sh pos1 1 2 3");
        Assert.False(refused.Ok);
        Assert.Contains("can't use Kiln Shaper", refused.Text);

        var help = kiln.RunCommand(ada, "/sh help");
        Assert.True(help.Ok, help.Text + kiln.DumpLogs());
        Assert.Contains("/sh help select", help.Text);
        var selectHelp = kiln.RunCommand(ada, "/sh help select");
        Assert.True(selectHelp.Ok, selectHelp.Text);
        Assert.Contains("/sh pos1", selectHelp.Text);

        var pos1 = kiln.RunCommand(ada, "/sh pos1 1 2 3");
        Assert.True(pos1.Ok, pos1.Text);
        Assert.Contains("Corner 1 set at 1, 2, 3", pos1.Text);

        var pos2 = kiln.RunCommand(ada, "//pos2 4 2 0");
        Assert.True(pos2.Found, pos2.Text);
        Assert.Contains("4 × 1 × 4 cells", pos2.Text);

        // copy is a real operation now; the host has no Kiln Build, so it refuses with the plain "not available" answer.
        var copy = kiln.RunCommand(ada, "/sh copy");
        Assert.False(copy.Ok);
        Assert.Contains("World editing isn't available on this server right now", copy.Text);

        var console = kiln.RunCommand("sh pos1 1 2 3");
        Assert.False(console.Ok);
        Assert.Contains("Only a player", console.Text);
    }
}
