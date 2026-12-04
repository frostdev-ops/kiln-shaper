using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using KilnShaper.Tuning;
using Xunit;

namespace KilnShaper.Tests;

public sealed class TuningOperationsTests
{
    [Fact]
    public void One_rule_set_per_player_is_updated_removed_on_leave_and_ended_on_unload()
    {
        var leases = new List<Lease>();
        using var sets = new TuningRuleSets((p, r) => { var l = new Lease(); leases.Add(l); return l; });
        var value = new PlayerRules { DigRadius = 2 };
        sets.Refresh([new(1), new(2)], _ => value);
        sets.Refresh([new(1), new(2)], _ => value);
        Assert.Equal(2, leases.Count); Assert.All(leases, l => Assert.Equal(0, l.Updates));
        value = value with { DigRadius = 3 };
        sets.Refresh([new(1)], _ => value);
        Assert.Equal(1, leases[0].Updates); Assert.True(leases[1].Disposed);
        sets.Leave(new(1)); Assert.True(leases[0].Disposed);
        sets.Refresh([new(1)], _ => value); Assert.Equal(3, leases.Count);
        sets.Dispose(); Assert.All(leases, l => Assert.True(l.Disposed));
    }

    [Fact]
    public void A_disposed_rule_set_collection_cannot_reapply_rules()
    {
        int applied = 0;
        var sets = new TuningRuleSets((_, _) => { applied++; return new Lease(); });
        sets.Refresh([new(1)], _ => new());
        sets.Dispose();
        sets.Refresh([new(1)], _ => new());
        Assert.Equal(1, applied);
    }

    [Fact]
    public async Task Previews_write_nothing_and_apply_only_a_valid_single_setting()
    {
        var writes = new List<(string, object)>();
        var op = new TuningSetOperation((path, value) => { writes.Add((path, value)); return null; });
        var args = new ShaperArgs().Set("tier", "trusted").Set("field", "digRadius").Set("part", "value").Set("value", 3).Set("confirm", true);
        var ctx = Context("tuning", args, RequestFlags.Preview);
        var result = await op.RunAsync(ctx);
        Assert.True(result.Ok); Assert.Empty(writes);
        result = await op.RunAsync(Context("tuning", args));
        Assert.True(result.Ok); Assert.Equal("tuning.trusted.digRadius.value", Assert.Single(writes).Item1);
        args.Set("value", "NaN"); result = await op.RunAsync(Context("tuning", args));
        Assert.False(result.Ok); Assert.Single(writes);
        args.Set("value", 4).Set("field", "../admin"); result = await op.RunAsync(Context("tuning", args));
        Assert.False(result.Ok); Assert.Single(writes);
    }

    [Fact]
    public async Task Write_failures_are_not_reported_as_saved_and_read_results_fit_the_wire_budget()
    {
        var args = new ShaperArgs().Set("tier", "server").Set("field", "digRadius").Set("value", 2).Set("confirm", true);
        var result = await new TuningSetOperation((_, _) => "Disk full").RunAsync(Context("tuning", args));
        Assert.False(result.Ok); Assert.Contains("Disk full", result.Text);
        var read = new TuningGetOperation();
        Assert.Equal(OperationTraits.Read, read.Traits);
        foreach (string tier in new[] { "server", "admin", "trusted", "builder", "limited" })
        {
            result = await read.RunAsync(Context("tuning.get", new ShaperArgs().Set("tier", tier)));
            Assert.True(result.Ok); Assert.InRange(result.Data!.Count, 1, ShaperProtocol.MaxArgs);
            var w = new NetWriter(); new ShaperResult(1, "tuning.get", true, 0, 0, "", result.Data).Encode(w);
            var r = new NetReader(w.ToArray()); Assert.Equal(result.Data.Count, ShaperResult.Decode(ref r).Data.Count);
        }
    }

    private static OperationContext Context(string op, ShaperArgs args, RequestFlags flags = RequestFlags.None)
    {
        var world = new FakeWorld(); var registry = new OperationRegistry();
        var services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => new(), registry);
        return new(new(new(1), "A", 1, false), new(1, op, null, args, flags), new(new(1)), world,
            ShaperGrant.None, null, null, null, default, services);
    }
    private sealed class Lease : ITuningRuleSet
    {
        public bool Disposed; public int Updates;
        public void Update(PlayerRules _) => Updates++;
        public void Dispose() => Disposed = true;
    }
}
