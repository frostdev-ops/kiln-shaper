using System.Reflection;
using Kiln;
using Kiln.TestKit;
using KilnShaper.CommandLine;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using KilnShaper.Zones;
using Xunit;
using FakeWorld = KilnShaper.Tests.Fakes.FakeWorld;

namespace KilnShaper.Tests;

public sealed class ZonesFixesTests
{
    [Theory] [InlineData(RuleZoneStatus.RuleUnavailable)] [InlineData(RuleZoneStatus.NoAltar)]
    [InlineData(RuleZoneStatus.NotFound)] [InlineData(RuleZoneStatus.TooMany)]
    public void Adapter_maps_zone_statuses_without_exposing_engine_reasons(RuleZoneStatus status)
    {
        var r = (RuleZoneResult)Activator.CreateInstance(typeof(RuleZoneResult), BindingFlags.Instance | BindingFlags.NonPublic,
            null, ["hub", status, "rules.no_glider: engine details"], null)!;
        var result = KilnZonesWorld.WriteZone(() => r, KilnShaper.Core.Texts.TextRef.Of("zones.write.saved"));
        Assert.False(result.Ok); Assert.DoesNotContain("rules.", result.Text); Assert.DoesNotContain("engine", result.Text);
    }
    [Theory] [InlineData(AltarClassStatus.PartUnavailable)] [InlineData(AltarClassStatus.NotAnAltar)] [InlineData(AltarClassStatus.NotFound)]
    public void Adapter_maps_altar_statuses_without_exposing_engine_reasons(AltarClassStatus status)
    {
        var r = (AltarClassResult)Activator.CreateInstance(typeof(AltarClassResult), BindingFlags.Instance | BindingFlags.NonPublic,
            null, [new EntityId(44), status, "rules.altar_classes.hidden: engine details"], null)!;
        var result = KilnZonesWorld.WriteAltar(() => r, KilnShaper.Core.Texts.TextRef.Of("zones.write.altar_saved"));
        Assert.False(result.Ok); Assert.DoesNotContain("rules.", result.Text); Assert.DoesNotContain("engine", result.Text);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Catalog_adapter_does_not_expose_raw_rule_installation_reasons(bool active)
    {
        var info = Snapshot<RuleZoneInfo>(("Owner", "kiln-shaper"), ("Active", active),
            ("Zone", new RuleZone { Rules = ZoneRules.NoGlider }), ("Reason", "rules.no_glider: pending install"));
        var entry = KilnZonesWorld.Map(info);
        Assert.DoesNotContain("rules.", entry.Reason); Assert.DoesNotContain("install", entry.Reason);
        Assert.NotEmpty(entry.Reason);
    }
    [Fact] public void Adapter_does_not_expose_Kiln_argument_exception_messages()
    {
        var result = KilnZonesWorld.WriteZone(() => throw new ArgumentException("RuleZone.Min invalid (Parameter 'zone')"), KilnShaper.Core.Texts.TextRef.Of("zones.write.saved"));
        Assert.False(result.Ok); Assert.DoesNotContain("RuleZone", result.Text); Assert.DoesNotContain("Parameter", result.Text);
    }
    [Theory] [InlineData("hidden")] [InlineData("uncounted")]
    public async Task Unavailable_altar_switch_is_refused_before_preview_or_write(string field)
    {
        var zones = new ZoneFake { HiddenAvailable = false, UncountedAvailable = false, Aimed = new(44) };
        zones.Bases.Add(new(new(44), new(10, 20, 30), new(4), false));
        var c = Context("altar", new ShaperArgs().Set(field, true), new(new(3)), true);
        var result = await new ArchitectAltarOperation(zones).RunAsync(c);
        Assert.False(result.Ok); Assert.Equal(RefusalCode.Unavailable, result.Code); Assert.DoesNotContain("rules.", result.Text);
        Assert.Empty(zones.AltarSets);
    }
    [Theory] [InlineData("refusal")] [InlineData("entered")] [InlineData("teleport")]
    public void Notices_ignore_other_mods_and_still_report_Shaper_zones(string kind)
    {
        using var kiln = new KilnHarness(); var mod = kiln.Load<KilnShaperMod>(); kiln.Step(); Assert.True(mod.IsLoaded, mod.Error);
        var player = kiln.Players.Join("builder", 7656119); kiln.Step();
        int before = kiln.Chat.Sent.Count;
        void Send(string owner)
        {
            var zone = Snapshot<RuleZoneInfo>(("Owner", owner), ("DisplayName", "hub"));
            KilnEvent e = kind switch
            {
                "refusal" => Snapshot<RuleZoneRefusedEvent>(("Player", player.Entity), ("Zone", zone), ("Rule", ZoneRules.NoBuilding)),
                "entered" => Snapshot<PlayerRuleZoneChangedEvent>(("Player", player.Entity), ("To", zone), ("Rules", ZoneRules.NoGlider)),
                _ => Snapshot<AltarTeleportRefusedEvent>(("Player", player.Entity), ("Altar", Snapshot<AltarClassInfo>(("Owner", owner)))),
            };
            kiln.Run(() => Events.Post(e));
        }
        Send("other-mod"); Assert.Equal(before, kiln.Chat.Sent.Count);
        Send("kiln-shaper"); Assert.Equal(before + 1, kiln.Chat.Sent.Count);
    }
    [Fact] public void Nameless_respawn_notice_and_single_altar_room_are_grammatical()
    {
        Assert.Equal("Your respawn was moved away from here.", ZonesText.Refusal(ZoneRules.NoRespawn, "\n\r", true));
        Assert.Equal("1 more altar can be left out of the count.", ZonesText.Room(1));
    }
    [Fact] public async Task Confirm_is_a_reserved_word_not_a_zone_key()
    {
        var zones = new ZoneFake(); zones.Entries.Add(ZoneGeometry.Entry("confirm", "kiln-shaper", new() { Max = new(2, 2, 2) }, 1, true, 0, ""));
        var parsed = ShaperCommandLine.Parse(["zone", "remove", "confirm"], null, false, out var error)!; Assert.Empty(error);
        var c = Context("zone", parsed.Args, new(new(3)), command: true);
        var result = await new ZoneOperation(zones).RunAsync(c);
        Assert.False(result.Ok); Assert.Contains("confirm", result.Text); Assert.Empty(zones.Removes);
        var named = Context("zone", new ShaperArgs().Set("action", "remove").Set("key", "confirm"), new(new(3)), command: true);
        result = await new ZoneOperation(zones).RunAsync(named); Assert.False(result.Ok); Assert.Empty(zones.Removes);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Live_status_and_altar_growth_do_not_invalidate_policy_previews(bool altar)
    {
        var zones = new ZoneFake();
        var zone = new RuleZone { Min = new(1, 2, 3), Max = new(4, 5, 6), Altar = altar ? new(44) : EntityId.None, Rules = ZoneRules.NoBuilding };
        zones.Entries.Add(ZoneGeometry.Entry("hub", "kiln-shaper", zone, 1, false, 0, "waiting"));
        zones.Bases.Add(new(new(44), new(2.5, 3.5, 4.5), new(1.5f), false));
        var op = new ZoneOperation(zones); var state = new PlayerShaperState(new(3));
        var args = new ShaperArgs().Set("action", "edit").Set("key", "hub").Set("noGlider", true);
        var r = await op.RunAsync(Context("zone", args, state, true)); Assert.True(r.Ok, r.Text);
        var old = zones.Entries[0]; zones.Entries[0] = old with { Active = true, Enforced = ZoneRules.NoBuilding, Reason = "", Min = new(-5, -5, -5), Max = new(8, 8, 8), Volume = 2197 };
        if (altar) zones.Bases[0] = zones.Bases[0] with { Half = new(5) };
        args.Set("preview.token", r.Data!.GetString("preview.token"));
        r = await op.RunAsync(Context("zone", args, state)); Assert.True(r.Ok, r.Text); Assert.Single(zones.Sets);
    }
    [Fact] public async Task Altar_growth_does_not_invalidate_altar_switch_previews()
    {
        var zones = new ZoneFake { Aimed = new(44) }; zones.Bases.Add(new(new(44), new(1, 2, 3), new(2), false));
        var state = new PlayerShaperState(new(3)); var args = new ShaperArgs().Set("hidden", true); var op = new ArchitectAltarOperation(zones);
        var r = await op.RunAsync(Context("altar", args, state, true)); Assert.True(r.Ok, r.Text);
        zones.Bases[0] = zones.Bases[0] with { Half = new(5) }; args.Set("preview.token", r.Data!.GetString("preview.token"));
        r = await op.RunAsync(Context("altar", args, state)); Assert.True(r.Ok, r.Text); Assert.Single(zones.AltarSets);
    }
    [Fact] public async Task Zone_jump_accepts_a_positional_key()
    {
        var zones = new ZoneFake(); zones.Entries.Add(ZoneGeometry.Entry("hub", "kiln-shaper", new() { Min = new(1, 2, 3), Max = new(5, 6, 7) }, 1, true, 0, ""));
        var args = ShaperCommandLine.Parse(["zone.jump", "hub"], null, false, out _ )!.Args;
        var r = await new ZoneJumpOperation(zones).RunAsync(Context("zone.jump", args, new(new(3))));
        Assert.True(r.Ok, r.Text); Assert.Equal(new WorldPosition(3, 4, 5), Assert.Single(zones.Jumps));
    }
    [Theory] [InlineData("NaN,1,2")] [InlineData("Infinity,1,2")] [InlineData("1000000000,1,2")] [InlineData("1,-1000000000,2")]
    public void Fallback_rejects_invalid_or_out_of_range_coordinates(string point) =>
        Assert.Throws<ArgumentException>(() => ZoneArguments.Fallback(new ShaperArgs().Set("fallback", point), null));
    [Fact] public void Fallback_keeps_finite_coordinates_inside_existing_limits() =>
        Assert.Equal(new WorldPosition(999999999, -999999999, .5), ZoneArguments.Fallback(new ShaperArgs().Set("fallback", "999999999,-999999999,0.5"), null));

    private static OperationContext Context(string op, ShaperArgs args, PlayerShaperState state, bool preview = false, bool command = false) =>
        new(new(new(3), "builder", FromCommand: command), new(1, op, null, args, preview ? RequestFlags.Preview : 0), state,
            new FakeWorld(), ShaperGrant.None, null, null, null, default);
    private static T Snapshot<T>(params (string Name, object Value)[] fields)
    {
        var value = (T)Activator.CreateInstance(typeof(T), true)!;
        foreach (var (name, item) in fields) typeof(T).GetProperty(name)!.SetValue(value, item);
        return value;
    }
}
