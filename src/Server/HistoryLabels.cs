namespace KilnShaper.Server;

/// <summary>Names Shaper gives undo entries after the fact. Kiln fixes an entry's label when its transaction begins, so an
/// edit that stops partway (a canceled water edit, or one Kiln stopped) would keep the name it was planned with; this
/// renames it for history, undo and redo. Memory only, like the history itself. Kiln change request: a label set at
/// commit (out/s4-water/KILN-ASKS.md).</summary>
public sealed class HistoryLabels
{
    /// <summary>The field of a change's answer that says what History calls it.</summary>
    public const string NameKey = "label";

    /// <summary>How many renames it keeps; the oldest go first.</summary>
    public const int Capacity = 1024;

    private readonly object gate = new();
    private readonly Dictionary<long, string> labels = [];
    private readonly Queue<long> order = new();

    /// <summary>Calls the entry <paramref name="journal"/> <paramref name="label"/> from now on.</summary>
    public void Rename(long journal, string label)
    {
        if (journal <= 0 || string.IsNullOrWhiteSpace(label)) return;
        lock (gate)
        {
            if (!labels.ContainsKey(journal))
            {
                order.Enqueue(journal);
                while (order.Count > Capacity) labels.Remove(order.Dequeue());
            }
            labels[journal] = label;
        }
    }

    /// <summary>The entry's name: Shaper's rename, or <paramref name="label"/> (Kiln's) when there is none.</summary>
    public string For(long journal, string label)
    {
        lock (gate) return labels.GetValueOrDefault(journal) ?? label;
    }
}
