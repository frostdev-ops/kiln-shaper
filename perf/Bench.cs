using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace KilnShaper.Perf;

public sealed record Row(string Group, string Stage, double MedianMs, double MinMs, double AllocMB, double Gen0, double Gen1, double Gen2, string Note);

/// <summary>Stopwatch timing with allocation and GC counts: two warm-up runs (tiered JIT), then <c>reps</c> timed runs.</summary>
public static class Bench
{
    public static readonly List<Row> Rows = [];
    public static readonly StringBuilder Log = new();

    public static T Run<T>(string group, string stage, Func<T> f, int reps = 5, Func<T, string>? note = null)
    {
        f(); f();
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        var times = new List<double>();
        long alloc = 0; int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
        T result = default!;
        for (int i = 0; i < reps; i++)
        {
            long a0 = GC.GetTotalAllocatedBytes(true);
            var sw = Stopwatch.StartNew();
            result = f();
            times.Add(sw.Elapsed.TotalMilliseconds);
            alloc += GC.GetTotalAllocatedBytes(true) - a0;
        }
        times.Sort();
        var row = new Row(group, stage, times[times.Count / 2], times[0], alloc / (double)reps / (1 << 20),
            (GC.CollectionCount(0) - g0) / (double)reps, (GC.CollectionCount(1) - g1) / (double)reps, (GC.CollectionCount(2) - g2) / (double)reps,
            note?.Invoke(result) ?? "");
        Rows.Add(row);
        Say(string.Create(CultureInfo.InvariantCulture,
            $"{group,-22} {stage,-44} med {row.MedianMs,9:F2} ms  min {row.MinMs,9:F2}  alloc {row.AllocMB,8:F1} MB  gc {row.Gen0:F1}/{row.Gen1:F1}/{row.Gen2:F1}  {row.Note}"));
        return result;
    }

    public static void Say(string line)
    {
        Console.WriteLine(line);
        Log.AppendLine(line);
    }

    public static string Table(string group)
    {
        var sb = new StringBuilder();
        sb.AppendLine("| Stage | median ms | min ms | alloc MB | gen0/1/2 per run | note |");
        sb.AppendLine("|---|---:|---:|---:|---|---|");
        foreach (var r in Rows.Where(r => r.Group == group))
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"| {r.Stage} | {r.MedianMs:F1} | {r.MinMs:F1} | {r.AllocMB:F1} | {r.Gen0:F1}/{r.Gen1:F1}/{r.Gen2:F1} | {r.Note} |"));
        return sb.ToString();
    }
}
