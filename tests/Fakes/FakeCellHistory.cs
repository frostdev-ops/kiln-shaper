using Kiln;
using KilnShaper.Server;

namespace KilnShaper.Tests.Fakes;

/// <summary>Opt-in cell history for the recording world: first-before/final-after per transaction, compare on reversal.</summary>
public sealed class FakeCellHistory(FakeWorld world)
{
    private sealed record Entry(long Id, string Owner, string Label, Dictionary<CellPos, (Voxel Before, Voxel After)> Cells,
        Dictionary<CellPos, (double Before, double After)> Water);
    public Dictionary<CellPos, double> Water { get; } = [];
    private readonly Dictionary<BuildOptions, Entry> open = [];
    private readonly List<Entry> undo = [], redo = [];
    private long nextId;

    public Func<long> Begin(BuildOptions options, EditSettings settings)
    {
        var entry = new Entry(++nextId, settings.Owner, settings.Label, [], []);
        open.Add(options, entry);
        return () =>
        {
            foreach (var alias in open.Where(p => ReferenceEquals(p.Value, entry)).Select(p => p.Key).ToArray()) open.Remove(alias);
            if (!entry.Cells.Values.Any(c => c.Before != c.After) && !entry.Water.Values.Any(c => c.Before != c.After)) return 0;
            redo.RemoveAll(e => e.Owner == entry.Owner);
            // As Kiln: no steps kept, or a change bigger than the owner's whole history: nothing to undo it with.
            if (depths.TryGetValue(entry.Owner, out var depth) && (depth.Entries == 0 || entry.Cells.Count > depth.Cells)) return 0;
            undo.Add(entry);
            Trim(entry.Owner);
            return entry.Id;
        };
    }

    private readonly Dictionary<string, (int Entries, long Cells)> depths = [];

    public void Configure(string owner, int entries, long cells)
    {
        depths[owner] = (entries, cells);
        Trim(owner);
    }

    private void Trim(string owner)
    {
        if (!depths.TryGetValue(owner, out var depth)) return;
        while (undo.Count(e => e.Owner == owner) is var n && (n > depth.Entries || n > 1 && undo.Where(e => e.Owner == owner).Sum(e => (long)e.Cells.Count) > depth.Cells))
            undo.Remove(undo.First(e => e.Owner == owner));
        if (depth.Entries == 0) redo.RemoveAll(e => e.Owner == owner);
    }

    public void Alias(BuildOptions group, BuildOptions call)
    {
        if (open.TryGetValue(group, out var entry)) open[call] = entry;
    }

    public void Write(BuildOptions options, CellPos p, Voxel before, Voxel after)
    {
        if (!open.TryGetValue(options, out var entry)) return;
        entry.Cells[p] = (entry.Cells.TryGetValue(p, out var old) ? old.Before : before, after);
    }

    public void Pour(BuildOptions options, CellPos p, double amount)
    {
        if (!open.TryGetValue(options, out var entry)) throw new InvalidOperationException("The water must join an open terrain entry.");
        double before = Water.GetValueOrDefault(p), after = before + amount;
        Water[p] = after;
        entry.Water[p] = (entry.Water.TryGetValue(p, out var old) ? old.Before : before, after);
    }

    public IReadOnlyList<HistoryEntry> History(string owner, bool forward = false) =>
        (forward ? redo : undo).Where(e => e.Owner == owner).Reverse()
            .Select(e => new HistoryEntry(e.Id, e.Label, e.Cells.Count, DateTimeOffset.UnixEpoch)).ToArray();

    public HistoryStep? Reverse(string owner, bool forward = false, long journalId = 0)
    {
        var from = forward ? redo : undo;
        var to = forward ? undo : redo;
        var entry = from.LastOrDefault(e => journalId != 0 ? e.Id == journalId : e.Owner == owner);
        if (entry is null) return null;
        from.Remove(entry);
        var inverse = new Dictionary<CellPos, (Voxel Before, Voxel After)>();
        long restored = 0, kept = 0;
        foreach (var (p, (before, after)) in entry.Cells)
        {
            if (before == after) continue;
            var now = world.Cells.GetValueOrDefault(p);
            if (now == after)
            {
                world.Cells[p] = before;
                inverse.Add(p, (after, before));
                restored++;
            }
            else if (now != before) kept++;
        }
        var waterInverse = new Dictionary<CellPos, (double Before, double After)>();
        double waterRestored = 0;
        foreach (var (p, (before, after)) in entry.Water)
        {
            if (Water.GetValueOrDefault(p) != after) continue;
            Water[p] = before;
            waterRestored += Math.Abs(after - before);
            waterInverse[p] = (after, before);
        }
        if (inverse.Count > 0 || waterInverse.Count > 0) to.Add(entry with { Cells = inverse, Water = waterInverse });
        return new HistoryStep(entry.Id, entry.Label, restored, kept, kept == 0, "") { WaterRestored = waterRestored };
    }

    public void Forget(string owner)
    {
        undo.RemoveAll(e => e.Owner == owner);
        redo.RemoveAll(e => e.Owner == owner);
    }
}
