using System.Text;
using Kiln;
using Kiln.TestKit;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using FakeWorld = KilnShaper.Tests.Fakes.FakeWorld;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>L5 diagnostics: startup command-registration INFO log (total and // counts + /sh fallback) and //wand help
/// text mentioning /sh wand as an alternate/fallback.</summary>
public sealed class WandDiagnosticsTests
{
    [Fact]
    public void Startup_logs_registered_command_and_double_slash_counts_in_kiln_log()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnShaperMod>();
        kiln.Step();
        Assert.True(mod.IsLoaded, mod.Error ?? kiln.DumpLogs());

        var registered = kiln.Run(() => Commands.List(CommandSource.Console).Where(c => c.Owner == mod.Id).ToArray());
        int total = registered.Length;
        int doubled = registered.Count(c => c.Name.StartsWith('/'));
        Assert.True(total > 1, $"Expected sh + // commands, found {total}");
        Assert.True(doubled > 0, $"Expected // commands, found {doubled}");
        Assert.Equal(doubled + 1, total);

        string logs = kiln.DumpLogs();
        string? line = logs.Split('\n').FirstOrDefault(l => l.Contains("Kiln Shaper commands:", StringComparison.Ordinal));
        Assert.True(line is not null, "Expected startup INFO log 'Kiln Shaper commands: ...' in logs:\n" + logs);
        Assert.Contains("INFO", line, StringComparison.Ordinal);
        Assert.Contains($"[mod:{mod.Id}]", line, StringComparison.Ordinal);
        Assert.Contains($"{total} registered", line, StringComparison.Ordinal);
        Assert.Contains($"{doubled} // commands", line, StringComparison.Ordinal);
        Assert.Contains("/sh fallback available", line, StringComparison.Ordinal);
    }

    [Fact]
    public void Double_slash_wand_command_description_explains_wand_and_mentions_sh_wand_fallback()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnShaperMod>();
        kiln.Step();
        Assert.True(mod.IsLoaded, mod.Error ?? kiln.DumpLogs());

        var wand = kiln.Run(() => Commands.Find("/wand"));
        Assert.NotNull(wand);
        Assert.Equal("[mode|off]", wand!.Usage);
        Assert.Contains("Shaper Wand", wand.Description, StringComparison.Ordinal);
        Assert.Contains("/sh wand [mode|off]", wand.Description, StringComparison.Ordinal);
        Assert.True(
            wand.Description.Contains("alternate", StringComparison.OrdinalIgnoreCase) ||
            wand.Description.Contains("fallback", StringComparison.OrdinalIgnoreCase),
            $"Expected alternate/fallback mention in //wand description: '{wand.Description}'");

        kiln.WritePermissions("""{ "players": { "7656119": { "name": "Ada", "nodes": ["shaper.use"] } } }""");
        var ada = kiln.Players.Join("Ada", 7656119);
        kiln.Step();
        var help = kiln.RunCommand(ada, "/sh help wand");
        Assert.True(help.Ok, help.Text);
        Assert.Contains("/sh wand [mode|off]", help.Text, StringComparison.Ordinal);
        Assert.Contains("//wand", help.Text, StringComparison.Ordinal);
        Assert.Contains("Shaper Wand", help.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Help_wand_mentions_double_slash_and_sh_wand_in_english_and_korean_and_fits_in_chat()
    {
        var registry = new OperationRegistry();
        var world = new FakeWorld();
        var services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => new ShaperServerSettings(), registry);
        registry.Discover(services);
        var help = new HelpOperation(services);
        var player = new EntityId(5);
        var grant = new ShaperGrant(true, true, "builder", ShaperTabs.All, 4_000_000, 0, 0, false, true, true, true, true, false, 64, "Ready");

        async Task<OperationOutcome> Ask(string language)
        {
            var state = new PlayerShaperState(player) { Language = language };
            var args = new ShaperArgs().Set("#0", "wand").Set("page", 1);
            var ctx = new OperationContext(new(player, "tester"), new(1, "help", null, args, RequestFlags.None, 0),
                state, world, grant, null, null, null, default, services);
            return await help.RunAsync(ctx);
        }

        var en = await Ask("en");
        Assert.True(en.Ok, en.Text);
        Assert.InRange(Encoding.UTF8.GetByteCount(en.Text), 1, 900);
        Assert.Contains("/sh wand [mode|off]", en.Text, StringComparison.Ordinal);
        Assert.Contains("//wand", en.Text, StringComparison.Ordinal);
        Assert.Contains("Shaper Wand", en.Text, StringComparison.Ordinal);
        Assert.True(
            en.Text.Contains("alternate", StringComparison.OrdinalIgnoreCase) ||
            en.Text.Contains("fallback", StringComparison.OrdinalIgnoreCase),
            $"Expected alternate/fallback mention in /sh help wand: '{en.Text}'");

        var ko = await Ask("ko-kr");
        Assert.True(ko.Ok, ko.Text);
        Assert.InRange(Encoding.UTF8.GetByteCount(ko.Text), 1, 900);
        Assert.Contains("/sh wand [mode|off]", ko.Text, StringComparison.Ordinal);
        Assert.Contains("//wand", ko.Text, StringComparison.Ordinal);
        Assert.Contains("셰이퍼 지팡이", ko.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Command_log_formatter_reports_chat_and_double_prefix_availability()
    {
        Assert.Equal(
            "Kiln Shaper commands: 0 registered (0 // commands; chat unavailable, /sh fallback unavailable).",
            ShaperServer.FormatCommandLog(0, 0, chatAvailable: false, doubledAvailable: false));
        Assert.Equal(
            "Kiln Shaper commands: 1 registered (0 // commands, double-prefix unavailable; /sh fallback available).",
            ShaperServer.FormatCommandLog(1, 0, chatAvailable: true, doubledAvailable: false));
        Assert.Equal(
            "Kiln Shaper commands: 78 registered (77 // commands; /sh fallback available).",
            ShaperServer.FormatCommandLog(78, 77, chatAvailable: true, doubledAvailable: true));
    }

    [Fact]
    public void Startup_command_count_excludes_conflicting_double_slash_commands_and_keeps_sh_fallback()
    {
        using var kiln = new KilnHarness();
        using var conflict = kiln.Run(() => Commands.Register("/wand", c => c.Reply("other mod"), CommandPermission.Everyone, null, "Other mod"));
        var mod = kiln.Load<KilnShaperMod>();
        kiln.Step();
        Assert.True(mod.IsLoaded, mod.Error ?? kiln.DumpLogs());

        var registered = kiln.Run(() => Commands.List(CommandSource.Console).Where(c => c.Owner == mod.Id).ToArray());
        int total = registered.Length;
        int doubled = registered.Count(c => c.Name.StartsWith('/'));
        Assert.DoesNotContain(registered, c => c.Name == "/wand");

        string logs = kiln.DumpLogs();
        Assert.Contains("Kiln Shaper: //wand is taken", logs, StringComparison.Ordinal);
        Assert.Contains($"Kiln Shaper commands: {total} registered ({doubled} // commands; /sh fallback available).", logs, StringComparison.Ordinal);

        kiln.WritePermissions("""{ "players": { "7656119": { "name": "Ada", "nodes": ["shaper.use"] } } }""");
        var ada = kiln.Players.Join("Ada", 7656119);
        kiln.Step();
        var fallback = kiln.RunCommand(ada, "/sh wand mode");
        Assert.True(fallback.Ok, fallback.Text);
        Assert.Contains("Shaper mode is on", fallback.Text, StringComparison.Ordinal);
    }
}
