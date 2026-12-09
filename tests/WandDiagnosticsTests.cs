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
        Assert.Contains("turn Shaper mode on", en.Text, StringComparison.Ordinal);
        Assert.Contains("off", en.Text, StringComparison.Ordinal);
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
        Assert.Contains("바로 켤 수", ko.Text, StringComparison.Ordinal);
        Assert.Contains("off", ko.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Command_log_formatter_reports_chat_and_double_prefix_availability()
    {
        Assert.Equal(
            "Kiln Shaper commands: 0 registered (0 // commands; chat unavailable, /sh fallback unavailable).",
            ShaperServer.FormatCommandLog(0, 0, chatAvailable: false, doubledAvailable: false));
        Assert.Equal(
            "Kiln Shaper commands: 0 registered (0 // commands; chat unavailable, /sh fallback unavailable).",
            ShaperServer.FormatCommandLog(0, 0, chatAvailable: false, doubledAvailable: false, shAvailable: false));
        Assert.Equal(
            "Kiln Shaper commands: 1 registered (0 // commands, double-prefix unavailable; /sh fallback available).",
            ShaperServer.FormatCommandLog(1, 0, chatAvailable: true, doubledAvailable: false));
        Assert.Equal(
            "Kiln Shaper commands: 0 registered (0 // commands, double-prefix unavailable; /sh fallback unavailable).",
            ShaperServer.FormatCommandLog(0, 0, chatAvailable: true, doubledAvailable: false, shAvailable: false));
        Assert.Equal(
            "Kiln Shaper commands: 1 registered (0 // commands; /sh fallback available).",
            ShaperServer.FormatCommandLog(1, 0, chatAvailable: true, doubledAvailable: true, shAvailable: true));
        Assert.Equal(
            "Kiln Shaper commands: 0 registered (0 // commands; /sh fallback unavailable).",
            ShaperServer.FormatCommandLog(0, 0, chatAvailable: true, doubledAvailable: true, shAvailable: false));
        Assert.Equal(
            "Kiln Shaper commands: 77 registered (77 // commands; /sh fallback unavailable).",
            ShaperServer.FormatCommandLog(77, 77, chatAvailable: true, doubledAvailable: true, shAvailable: false));
        Assert.Equal(
            "Kiln Shaper commands: 77 registered (77 // commands; /sh fallback unavailable).",
            ShaperServer.FormatCommandLog(77, 77, chatAvailable: true, doubledAvailable: true));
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

    [Fact]
    public void Startup_survives_when_sh_command_is_taken_and_logs_fallback_unavailable()
    {
        using var kiln = new KilnHarness();
        using var shConflict = kiln.Run(() => Commands.Register("sh", c => c.Reply("other mod"), CommandPermission.Everyone, null, "Other mod"));
        var mod = kiln.Load<KilnShaperMod>();
        kiln.Step();
        Assert.True(mod.IsLoaded, mod.Error ?? kiln.DumpLogs());

        var registered = kiln.Run(() => Commands.List(CommandSource.Console).Where(c => c.Owner == mod.Id).ToArray());
        int total = registered.Length;
        int doubled = registered.Count(c => c.Name.StartsWith('/'));
        Assert.True(doubled > 0, $"Expected // commands, found {doubled}");
        Assert.Equal(doubled, total);
        Assert.DoesNotContain(registered, c => c.Name == "sh");

        string logs = kiln.DumpLogs();
        Assert.Contains("Kiln Shaper: /sh is taken", logs, StringComparison.Ordinal);
        Assert.Contains($"Kiln Shaper commands: {total} registered ({doubled} // commands; /sh fallback unavailable).", logs, StringComparison.Ordinal);

        kiln.WritePermissions("""{ "players": { "7656119": { "name": "Ada", "nodes": ["shaper.use"] } } }""");
        var ada = kiln.Players.Join("Ada", 7656119);
        kiln.Step();
        var doubledCmd = kiln.RunCommand(ada, "//wand mode");
        Assert.True(doubledCmd.Ok, doubledCmd.Text);
        Assert.Contains("Shaper mode is on", doubledCmd.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Startup_falls_back_to_sh_when_only_shaper_alias_is_taken()
    {
        using var kiln = new KilnHarness();
        using var shaperConflict = kiln.Run(() => Commands.Register("shaper", c => c.Reply("other mod"), CommandPermission.Everyone, null, "Other mod"));
        var mod = kiln.Load<KilnShaperMod>();
        kiln.Step();
        Assert.True(mod.IsLoaded, mod.Error ?? kiln.DumpLogs());

        var registered = kiln.Run(() => Commands.List(CommandSource.Console).Where(c => c.Owner == mod.Id).ToArray());
        int total = registered.Length;
        int doubled = registered.Count(c => c.Name.StartsWith('/'));
        Assert.Equal(doubled + 1, total);
        Assert.Contains(registered, c => c.Name == "sh");

        string logs = kiln.DumpLogs();
        Assert.Contains("Kiln Shaper: /shaper is taken", logs, StringComparison.Ordinal);
        Assert.Contains($"Kiln Shaper commands: {total} registered ({doubled} // commands; /sh fallback available).", logs, StringComparison.Ordinal);

        kiln.WritePermissions("""{ "players": { "7656119": { "name": "Ada", "nodes": ["shaper.use"] } } }""");
        var ada = kiln.Players.Join("Ada", 7656119);
        kiln.Step();
        var fallback = kiln.RunCommand(ada, "/sh wand mode");
        Assert.True(fallback.Ok, fallback.Text);
        Assert.Contains("Shaper mode is on", fallback.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Startup_warns_only_once_when_typed_double_slash_command_conflicts()
    {
        using var kiln = new KilnHarness();
        using var setConflict = kiln.Run(() => Commands.Register("/set", c => c.Reply("other mod"), CommandPermission.Everyone, null, "Other mod"));
        var mod = kiln.Load<KilnShaperMod>();
        kiln.Step();
        Assert.True(mod.IsLoaded, mod.Error ?? kiln.DumpLogs());

        string logs = kiln.DumpLogs();
        int warnings = logs.Split('\n').Count(l => l.Contains("//set is taken", StringComparison.Ordinal));
        Assert.Equal(1, warnings);
    }

    [Fact]
    public void Both_sh_and_wand_conflict_omits_sh_still_works_claim()
    {
        using var kiln = new KilnHarness();
        using var shConflict = kiln.Run(() => Commands.Register("sh", c => c.Reply("other mod"), CommandPermission.Everyone, null, "Other mod"));
        using var wandConflict = kiln.Run(() => Commands.Register("/wand", c => c.Reply("other mod"), CommandPermission.Everyone, null, "Other mod"));
        var mod = kiln.Load<KilnShaperMod>();
        kiln.Step();
        Assert.True(mod.IsLoaded, mod.Error ?? kiln.DumpLogs());

        string logs = kiln.DumpLogs();
        Assert.Contains("Kiln Shaper: //wand is taken", logs, StringComparison.Ordinal);
        Assert.DoesNotContain("/sh wand still works", logs, StringComparison.Ordinal);
        Assert.Contains("/sh fallback unavailable", logs, StringComparison.Ordinal);
    }

    [Fact]
    public void Startup_logs_zero_commands_when_chat_is_unavailable()
    {
        using var kiln = new KilnHarness();
        var dummy = kiln.Load<DummyMod>(new ModManifest("dummy-chat-off"));
        kiln.Step();
        Assert.True(dummy.IsLoaded, dummy.Error ?? kiln.DumpLogs());

        kiln.As(dummy, () =>
        {
            using var server = new ShaperServer(((Mod)dummy.Instance!).Context, () => new ShaperServerSettings())
            {
                IsChatAvailable = () => false,
            };
            server.Start(null);
            Assert.False(server.RegisterDoubled("wand"));
            Assert.DoesNotContain(Commands.List(CommandSource.Console), c => c.Owner == dummy.Id);
            Assert.Null(Commands.Find("sh"));
            Assert.Null(Commands.Find("/wand"));
        });

        string logs = kiln.DumpLogs();
        Assert.Contains("Kiln Shaper commands: 0 registered (0 // commands; chat unavailable, /sh fallback unavailable).", logs, StringComparison.Ordinal);
    }

    [Fact]
    public void Startup_skips_double_slash_commands_when_double_prefix_is_unavailable()
    {
        using var kiln = new KilnHarness();
        var dummy = kiln.Load<DummyMod>(new ModManifest("dummy-prefix-off"));
        kiln.Step();
        Assert.True(dummy.IsLoaded, dummy.Error ?? kiln.DumpLogs());

        kiln.As(dummy, () =>
        {
            bool prefixAvailable = false;
            using var server = new ShaperServer(((Mod)dummy.Instance!).Context, () => new ShaperServerSettings())
            {
                IsDoubledPrefixAvailable = () => prefixAvailable,
            };
            server.Start(null);
            Assert.False(server.RegisterDoubled("wand"));
            var registered = Commands.List(CommandSource.Console).Where(c => c.Owner == dummy.Id).ToArray();
            Assert.Single(registered);
            Assert.Equal("sh", registered[0].Name);

            // Skipping due to double-prefix unavailability did not leave stale state in commandNames.
            prefixAvailable = true;
            Assert.True(server.RegisterDoubled("wand"));
            Assert.NotNull(Commands.Find("/wand"));
        });

        string logs = kiln.DumpLogs();
        Assert.Contains("Kiln Shaper commands: 1 registered (0 // commands, double-prefix unavailable; /sh fallback available).", logs, StringComparison.Ordinal);
    }

    [Fact]
    public void Failed_register_doubled_leaves_no_stale_state_and_does_not_mask_non_conflict_exceptions()
    {
        using var kiln = new KilnHarness();
        var dummy = kiln.Load<DummyMod>(new ModManifest("dummy-diagnostics"));
        kiln.Step();
        Assert.True(dummy.IsLoaded, dummy.Error ?? kiln.DumpLogs());

        using var wandConflict = kiln.Run(() => Commands.Register("/wand", c => c.Reply("other"), CommandPermission.Everyone, null, "Other"));
        using var setConflict = kiln.Run(() => Commands.Register("/set", c => c.Reply("other"), CommandPermission.Everyone, null, "Other"));

        kiln.As(dummy, () =>
        {
            using var server = new ShaperServer(((Mod)dummy.Instance!).Context, () => new ShaperServerSettings());
            server.Start(null);
            Assert.False(server.RegisterDoubled("wand"));
            Assert.False(server.RegisterDoubled("set"));

            wandConflict.Dispose();
            setConflict.Dispose();
            Assert.Null(Commands.Find("/wand"));
            Assert.Null(Commands.Find("/set"));

            // Failed registrations did not leave stale entries in commandNames: retrying once conflicts clear succeeds.
            Assert.True(server.RegisterDoubled("wand"));
            Assert.True(server.RegisterDoubled("set"));
            Assert.Equal(dummy.Id, Commands.Find("/wand")?.Owner);
            Assert.Equal(dummy.Id, Commands.Find("/set")?.Owner);
        });

        foreach (string failKey in new[] { "commands.sh_description", "commands.wand_description", "commands.description" })
        {
            kiln.As(dummy, () =>
            {
                using var badLocale = ShaperLocale.Scope(new BrokenCommandLocale(failKey));
                using var server = new ShaperServer(((Mod)dummy.Instance!).Context, () => new ShaperServerSettings());
                Assert.False(KilnShaper.Tools.ShaperCommandTree.IsCommandConflict("/wand"));
                var ex = Assert.Throws<InvalidOperationException>(() => server.Start(null));
                Assert.Equal("unexpected locale failure", ex.Message);
            });
        }
    }

    private sealed class DummyMod : Mod
    {
        public override void OnLoad() { }
    }

    private sealed class BrokenCommandLocale(string failKey) : ITextSource
    {
        private readonly JsonLocale fallback = JsonLocale.Beside(typeof(ShaperLocale).Assembly);

        public string Text(string key, object?[] args) =>
            key == failKey
                ? throw new InvalidOperationException("unexpected locale failure")
                : fallback.Text(key, args);

        public string TextIn(string language, string key, object?[] args) =>
            fallback.TextIn(language, key, args);
    }
}
