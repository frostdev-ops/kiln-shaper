using System.Text.Json.Nodes;
using Kiln;
using Kiln.TestKit;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using KilnShaper.Tuning;
using Xunit;

namespace KilnShaper.Tests;

public sealed class TuningTests
{
    [Fact]
    public void Groups_use_the_same_tier_as_the_main_policy_and_each_field_inherits_separately()
    {
        var settings = new ShaperServerSettings { Groups = ["vip=trusted", "guests=limited"] };
        settings.Tuning.Server.DigRadius = 2;
        settings.Tuning.Server.RakeRadius = 3;
        settings.Tuning.Server.MineAnyMaterial = true;
        settings.Tuning.Trusted.DigRadius = new() { Override = true, Value = 4 };
        settings.Tuning.Trusted.MineAnyMaterial = new() { Override = true, Value = false };
        var permissions = new FakePermissions();
        var player = new EntityId(7);
        permissions.Groups[player.Value] = ["vip", "guests"];
        var policy = new ShaperPolicy(permissions, () => settings);
        var values = TuningPolicy.Resolve(settings.Tuning, policy.GroupFor(player).Name, 4);
        Assert.Equal(4, values.DigRadius);
        Assert.Equal(3, values.RakeRadius);
        Assert.False(values.MineAnyMaterial);
        Assert.Equal(2, TuningPolicy.Resolve(settings.Tuning, "builder", 4).DigRadius);
        permissions.Grant(player, ShaperNodes.Admin);
        Assert.Equal("admin", policy.GroupFor(player).Name);
        Assert.Equal(2, TuningPolicy.Resolve(settings.Tuning, "admin", 4).DigRadius);
    }

    [Theory]
    [InlineData(8, 2, 2)]
    [InlineData(-3, 4, 1)]
    [InlineData(double.NaN, 4, 1)]
    [InlineData(4, double.NaN, 1)]
    [InlineData(4, 20, 4)]
    public void Radii_are_finite_and_held_to_the_servers_rules(double value, double maximum, double expected)
    {
        var settings = new TuningSettings();
        settings.Server.DigRadius = settings.Server.RakeRadius = settings.Server.OvergrowthRadius = settings.Server.DecayRadius = value;
        var result = TuningPolicy.Resolve(settings, "builder", maximum);
        Assert.Equal(expected, result.DigRadius);
        Assert.Equal(expected, result.RakeRadius);
        Assert.Equal(expected, result.OvergrowthRadius);
        Assert.Equal(expected, result.DecayRadius);
    }

    [Fact]
    public void Disabled_waivers_do_not_deny_another_mods_rules()
    {
        var rules = TuningPolicy.RulesFor(new TuningValues());
        Assert.Null(rules.MineAnyMaterial);
        Assert.Null(rules.BuildInShroud);
        rules = TuningPolicy.RulesFor(new() { MineAnyMaterial = true, BuildInShroud = true });
        Assert.True(rules.MineAnyMaterial);
        Assert.True(rules.BuildInShroud);
    }

    [Fact]
    public void Shipped_scaled_shapes_are_unique_and_all_fit_K11()
    {
        var definitions = ScaledShapes.Definitions;
        Assert.NotEmpty(definitions);
        Assert.Equal(definitions.Count, definitions.Select(d => d.Key).Distinct().Count());
        foreach (var d in definitions)
        {
            Assert.StartsWith("game:", d.Of);
            Assert.InRange(d.Scale, 2, 4);
            Assert.Null(ScaledShapes.WhyNot(d.SizeX, d.SizeY, d.SizeZ, d.Scale));
        }
        Assert.NotNull(ScaledShapes.WhyNot(9, 9, 9, 4));
        Assert.NotNull(ScaledShapes.WhyNot(8, 8, 8, 3));
        Assert.NotNull(ScaledShapes.WhyNot(1, 1, 1, 1));
        Assert.NotNull(ScaledShapes.WhyNot(int.MaxValue, 2, 2, 4));
        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(FindRoot(), "blocks", "shaper-scaled.json")))!;
        var shapes = root["scaledShapes"]!.AsObject();
        Assert.Equal(definitions.Count, shapes.Count);
        foreach (var d in definitions)
        {
            Assert.Equal(d.Of, shapes[d.Key]!["of"]!.GetValue<string>());
            Assert.Equal(d.Scale, shapes[d.Key]!["scale"]!.GetValue<int>());
        }
    }

    [Fact]
    public void Tuning_config_registers_in_the_real_loader_without_nullable_primitive_entries()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnShaperMod>(); kiln.Step();
        Assert.True(mod.IsLoaded, mod.Error ?? kiln.DumpLogs());
        Assert.DoesNotContain("TuningServerRuntime failed", kiln.DumpLogs());
        var config = Assert.Single(Config.All, c => c.ModId == "kiln-shaper" && c.Kind == ConfigKind.Server);
        Assert.EndsWith("kiln-shaper-server.json", config.FilePath);
        Assert.Contains(config.Entries, e => e.Path == "tuning.trusted.digRadius.override");
        kiln.Run(() => Assert.True(config.TrySet("tuning.trusted.digRadius.value", 3d, out var error), error));
    }

    [Fact]
    public void A_missing_or_malformed_tuning_section_in_the_file_falls_back_to_defaults()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnShaperMod>(); kiln.Step();
        Assert.True(mod.IsLoaded, mod.Error ?? kiln.DumpLogs());
        var config = Assert.Single(Config.All, c => c.ModId == "kiln-shaper" && c.Kind == ConfigKind.Server);
        File.WriteAllText(config.FilePath, """
            { "tuning": { "server": { "digRadius": "huge", "rakeRadius": 99 }, "admin": null, "trusted": [1, 2],
              "builder": { "digRadius": { "override": "yes", "value": -5 } } } }
            """);
        kiln.Run(() => config.Reload());
        kiln.Step();
        Assert.Equal(1d, config.Get("tuning.server.digRadius"));
        Assert.Equal(4d, config.Get("tuning.server.rakeRadius"));
        Assert.Equal(false, config.Get("tuning.admin.digRadius.override"));
        Assert.Equal(false, config.Get("tuning.trusted.digRadius.override"));
        Assert.Equal(1d, config.Get("tuning.builder.digRadius.value"));
        kiln.WritePermissions("""{ "players": { "7656119002": { "nodes": ["shaper.admin"] } } }""");
        var admin = kiln.Players.Join("Admin", 7656119002); kiln.Step(); kiln.Step();
        foreach (string tier in TuningFields.Tiers)
        {
            var read = kiln.RunCommand(admin, "/sh tuning.get tier=" + tier);
            Assert.True(read.Ok, read.Text + kiln.DumpLogs());
        }
        Assert.DoesNotContain("NullReference", LogsWithoutKilnProtectionProbe(kiln.DumpLogs()));
    }

    [Fact]
    public void The_log_filter_drops_only_Kiln_s_protection_probe_entries()
    {
        const string logs = """
                 0 ERROR [kiln] kiln service tick 'kiln.stations.guard' threw (1x): System.NullReferenceException: Object reference not set to an instance of an object.
               at Kiln.Gameplay.ProtectionDenies(GameplayActions actions)
               at Kiln.StationGuard.Tick(TickInfo& tick)
                 1 INFO  [mod:kiln-shaper] Kiln Shaper loaded.
                 2 ERROR [mod:kiln-shaper] tuning.get threw: System.NullReferenceException: Object reference not set to an instance of an object.
               at KilnShaper.Tuning.TuningFields.Read()
            """;
        var kept = LogsWithoutKilnProtectionProbe(logs);
        Assert.DoesNotContain("ProtectionDenies", kept);
        Assert.Contains("Kiln Shaper loaded.", kept);
        Assert.Contains("tuning.get threw: System.NullReferenceException", kept);
        Assert.Contains("at KilnShaper.Tuning.TuningFields.Read()", kept);
    }

    // Kiln 0.2.0-dev.32.17's own station guard throws in every KilnHarness, with or without a mod: Kiln.Gameplay's
    // ProtectionDenies takes &t->DeniesAny of a null kiln.gameplay.protect table (the kit has no fake of it), and that
    // null check throws before ProtectNative.Has can say "not there". Its two service ticks ('kiln.stations.guard',
    // 'kiln.playerstate events') log a NullReferenceException each step. That is Kiln's, not Shaper's: drop those log
    // entries (by their top frame) so the assert still catches any other NullReferenceException.
    internal static string LogsWithoutKilnProtectionProbe(string logs)
    {
        var kept = new System.Text.StringBuilder();
        var entry = new System.Text.StringBuilder();
        void Flush()
        {
            var text = entry.ToString();
            if (!text.Contains("at Kiln.Gameplay.ProtectionDenies(", StringComparison.Ordinal)) kept.Append(text);
            entry.Clear();
        }
        foreach (var line in logs.Split('\n'))
        {
            // a log entry starts "<step> <LEVEL> [source] ..."; a stack line starts "   at ..."
            if (!line.StartsWith("   at ", StringComparison.Ordinal)) Flush();
            entry.Append(line).Append('\n');
        }
        Flush();
        return kept.ToString();
    }

    internal static string FindRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "KilnShaper.csproj"))) d = d.Parent;
        return d!.FullName;
    }
}
