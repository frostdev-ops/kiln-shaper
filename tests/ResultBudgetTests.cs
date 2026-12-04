using Kiln;
using KilnShaper.CommandLine;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Every result must fit <see cref="ShaperProtocol.MaxArgs"/> or the client can't decode it.</summary>
public sealed class ResultBudgetTests
{
    private static readonly EntityId Root = new(5);
    private const ulong RootSteam = 99;
    private readonly FakeWorld world = new();
    private readonly FakePermissions perms = new();
    private readonly OperationRegistry registry = new();
    private readonly ShaperServerSettings settings = new();
    private readonly RequestPipeline pipe;
    private readonly ShaperServices services;

    public ResultBudgetTests()
    {
        services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());
        perms.Grant(Root, ShaperNodes.Admin);
        for (int i = 0; i < 40; i++) world.HistoryList.Add(new(1000 + i, $"Edit number {i} with a long label", 123_456 + i, DateTimeOffset.UnixEpoch.AddDays(i)));
        for (int i = 0; i < 10; i++) world.RedoList.Add(new(2000 + i, "Redo", 7, DateTimeOffset.UnixEpoch));
        for (int i = 0; i < 30; i++) services.Kept.Record(new CellBox(i * 1000, 0, 0, 4, 4, 4), RootSteam);
    }

    private OperationOutcome Run(string op, params string[] words)
    {
        var p = ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
        return pipe.Submit(new ShaperCaller(Root, "root", RootSteam, true), new ShaperRequest(7, p.Op, null, p.Args, p.Flags)).GetAwaiter().GetResult();
    }

    private static ShaperResult RoundTrip(string op, OperationOutcome o)
    {
        var sent = new ShaperResult(7, op, o.Ok, o.CellsChanged, o.JournalId, o.Text, o.Data ?? ShaperArgs.Empty);
        var w = new NetWriter(1024);
        sent.Encode(w);
        var r = new NetReader(w.ToArray());
        return ShaperResult.Decode(ref r);
    }

    [Fact]
    public void Every_built_in_operation_s_largest_result_fits_the_argument_budget()
    {
        Assert.True(Run("pos1", "0", "0", "0").Ok);
        Assert.True(Run("pos2", "9", "9", "9").Ok);
        int checkedOps = 0;
        foreach (var op in registry.All)
        {
            if (registry.IsStub(op.Id) || op.Id is "undo" or "redo" or "release" or "wand") continue;
            var o = Run(op.Id);
            Assert.True((o.Data?.Count ?? 0) <= ShaperProtocol.MaxArgs, $"{op.Id}: {o.Data?.Count} fields");
            var back = RoundTrip(op.Id, o);
            Assert.Equal(o.Data?.Count ?? 0, back.Data.Count);
            checkedOps++;
        }
        Assert.True(checkedOps >= 10);
    }

    [Fact]
    public void History_pages_through_both_lists_inside_the_budget()
    {
        var ids = new List<long>();
        int offset = 0, pages = 0;
        while (offset >= 0)
        {
            var o = Run("history", $"offset={offset}");
            Assert.True(o.Ok, o.Text);
            var d = RoundTrip("history", o).Data;
            Assert.True(d.Count <= ShaperProtocol.MaxArgs, $"{d.Count} fields");
            Assert.Equal(40, d.GetInt("undo.total"));
            Assert.Equal(10, d.GetInt("redo.total"));
            for (int i = 0; i < d.GetInt("undo"); i++) ids.Add(d.GetLong($"undo.{i}.id"));
            for (int i = 0; i < d.GetInt("redo"); i++) ids.Add(d.GetLong($"redo.{i}.id"));
            Assert.Equal(d.GetInt("next") >= 0 ? 1 : 0, d.GetInt("more"));
            offset = d.GetInt("next");
            pages++;
        }
        Assert.Equal(5, pages);
        Assert.Equal(Enumerable.Range(1000, 40).Select(i => (long)i).Concat(Enumerable.Range(2000, 10).Select(i => (long)i)), ids);
        var small = Run("history", "limit=3").Data!;
        Assert.Equal(3, small.GetInt("undo"));
        Assert.Equal(3, small.GetInt("next"));
    }

    [Fact]
    public void Kept_areas_page_inside_the_budget()
    {
        var seen = new List<int>();
        int offset = 0;
        while (offset >= 0)
        {
            var o = Run("kept", $"offset={offset}");
            var d = RoundTrip("kept", o).Data;
            Assert.True(d.Count <= ShaperProtocol.MaxArgs, $"{d.Count} fields");
            Assert.Equal(30, d.GetInt("total"));
            Assert.Equal(30, d.GetInt("visible"));
            for (int i = 0; i < d.GetInt("count"); i++) seen.Add(d.GetInt($"area.{i}.index"));
            offset = d.GetInt("next");
        }
        Assert.Equal(Enumerable.Range(1, 30), seen);
    }

    [Fact]
    public void A_result_over_the_budget_is_sent_without_its_data()
    {
        registry.Register(new HugeOp());
        var o = Run("huge");
        Assert.True(o.Ok);
        Assert.Null(o.Data);
        Assert.Equal("done", o.Text);
    }

    private sealed class HugeOp : ShaperOperation
    {
        public override string Id => "huge";
        public override string DisplayName => "Huge";
        public override ShaperTabs Tab => ShaperTabs.Settings;
        public override OperationTraits Traits => OperationTraits.Free;
        public override string Usage => "huge";
        public override Task<OperationOutcome> RunAsync(OperationContext context)
        {
            var d = new ShaperArgs();
            for (int i = 0; i < ShaperProtocol.MaxArgs + 1; i++) d.Set($"k{i}", i);
            return Done("done", d);
        }
    }
}
