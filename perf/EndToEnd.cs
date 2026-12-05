using System.Diagnostics;
using System.Globalization;
using Kiln;
using KilnShaper.CommandLine;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper.Perf;

/// <summary>Whole requests through the real RequestPipeline on the simulated tick: what each tick costs while one big edit runs.</summary>
public sealed class EndToEnd
{
    public static readonly EntityId Player = new(1);
    public TickLoop Loop { get; }
    public DenseWorld World { get; }
    public RequestPipeline Pipeline { get; }
    public ShaperServices Services { get; }
    public CountingReplies Replies { get; } = new();
    private readonly ShaperServerSettings settings = new();
    private uint id;

    public BenchTasks? Tasks { get; }

    public EndToEnd(TickLoop loop, DenseWorld world, bool offTick = true)
    {
        Loop = loop; World = world;
        var registry = new OperationRegistry();
        Services = new ShaperServices(world, new OpenGuard(), new Locator(new WorldPosition(50, 50, 50)), () => settings, registry);
        if (offTick) Services.Tasks = Tasks = new BenchTasks();
        registry.Discover(Services);
        ShaperStubs.RegisterMissing(registry);
        Pipeline = new RequestPipeline(Services, new ShaperPolicy(new AdminPermissions(), () => settings), Replies, null, loop.NextTick);
    }

    public OperationOutcome Run(string label, string op, RequestFlags flags, params string[] words)
    {
        var parsed = ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
        var request = new ShaperRequest(++id, parsed.Op, null, parsed.Args, flags | parsed.Flags, 99);
        int first = Loop.Samples.Count;
        long lookups0 = World.BlockLookups; double read0 = World.ReadMs; long writes0 = World.ChunkWrites, dreads0 = World.DirectReads;
        long applies0 = World.PatchApplies, blocks0 = World.PatchBlocks;
        double write0 = World.WriteMs; int pages0 = Replies.Pages; long bytes0 = Replies.PageBytes;
        int jobs0 = World.Started.Count;
        var g0 = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
        var pause0 = GC.GetTotalPauseDuration();
        long total0 = GC.GetTotalAllocatedBytes(true);
        double work0 = Tasks?.WorkMs ?? 0;
        var wall = Stopwatch.StartNew();
        Task<OperationOutcome>? task = null;
        Loop.RunTick(() => task = Pipeline.Submit(new ShaperCaller(Player, "bench"), request));
        var outcome = Loop.RunUntil(task!);
        double wallMs = wall.Elapsed.TotalMilliseconds;
        var ticks = Loop.Samples.Skip(first).ToList();
        // The sim's read copy happens inside a tick (Kiln's read would too, but it's Kiln's cost): take it out of "mod".
        double readMs = World.ReadMs - read0;
        var mod = ticks.Select(t => t.ModMs).OrderByDescending(x => x).ToList();
        var job = ticks.Where(t => t.JobCells > 0).ToList();
        long chunkWrites = World.ChunkWrites - writes0;
        var writeTicks = ticks.Where(t => t.KilnMs > 0.05).ToList();
        double worstTotal = ticks.Max(t => t.ModMs + t.KilnMs + t.JobMs);
        double callback = World.Started.Skip(jobs0).Sum(j => j.CallbackMs);
        string line = string.Create(CultureInfo.InvariantCulture,
            $"{label,-44} {(outcome.Ok ? "ok" : "REFUSED " + outcome.Text)} | ticks {ticks.Count} (job ticks {job.Count}) | " +
            $"worst tick mod {mod[0]:F1} ms (sim read copy {readMs:F1} ms, own tick), 2nd {(mod.Count > 1 ? mod[1] : 0):F1}, 3rd {(mod.Count > 2 ? mod[2] : 0):F1} | " +
            $"mod sum {mod.Sum():F0} ms | job callback {callback:F0} ms total, max/tick {(job.Count > 0 ? job.Max(t => t.JobMs) : 0):F2} ms | " +
            $"direct: {World.DirectReads - dreads0} reads, {chunkWrites} chunk writes, {World.PatchApplies - applies0} patch applies ({World.PatchBlocks - blocks0} blocks) ({World.WriteMs - write0:F1} ms Kiln-modelled), ticks with Kiln work {writeTicks.Count}, worst Kiln/tick {(ticks.Count > 0 ? ticks.Max(t => t.KilnMs) : 0):F1} ms, worst whole tick {worstTotal:F1} ms | " +
            $"BlockAt {World.BlockLookups - lookups0:N0} | preview pages {Replies.Pages - pages0} ({(Replies.PageBytes - bytes0) / 1024.0:F0} KiB) | " +
            $"GC {GC.CollectionCount(0) - g0.Item1}/{GC.CollectionCount(1) - g0.Item2}/{GC.CollectionCount(2) - g0.Item3} pause {(GC.GetTotalPauseDuration() - pause0).TotalMilliseconds:F1} ms | " +
            $"alloc on tick {ticks.Sum(t => t.Allocated) / 1048576.0:F0} MB, all threads {(GC.GetTotalAllocatedBytes(true) - total0) / 1048576.0:F0} MB | " +
            $"off-tick work {(Tasks?.WorkMs ?? 0) - work0:F0} ms | wall {wallMs:F0} ms | {outcome.Text}");
        Bench.Say(line);
        Results.Add(new E2ERow(label, outcome.Ok, ticks.Count, job.Count, mod[0], readMs, mod.Count > 1 ? mod[1] : 0, mod.Sum(), callback,
            job.Count > 0 ? job.Max(t => t.JobMs) : 0, World.BlockLookups - lookups0, Replies.Pages - pages0,
            GC.CollectionCount(2) - g0.Item3, (GC.GetTotalPauseDuration() - pause0).TotalMilliseconds, ticks.Sum(t => t.Allocated) / 1048576.0));
        return outcome;
    }

    public static readonly List<E2ERow> Results = [];
}

public sealed record E2ERow(string Label, bool Ok, int Ticks, int JobTicks, double WorstModMs, double SimReadMs, double SecondModMs, double ModSumMs,
    double CallbackMs, double CallbackMaxTickMs, long BlockAt, int Pages, int Gen2, double GcPauseMs, double AllocMB);
