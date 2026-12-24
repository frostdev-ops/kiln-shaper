using Kiln;

namespace KilnShaper.Panel;

/// <summary>One copy or blueprint placed with the tool in hand: its box, its server history entry (0 if the server gave none),
/// and the tool instance and lift that placed it (so the next piece from the same tool doesn't count that lift twice).</summary>
internal readonly record struct PlacedPiece(CellBox Box, long JournalId, int ToolId, int ToolLift);

/// <summary>The copies and blueprints placed this session with the tool in hand, kept so "Line up with the last piece" can
/// step back when an edit is undone and step forward again on redo. Session-only: never written to disk or sent to the server.</summary>
internal sealed class PlacedPieces
{
    internal const int MaxEntries = 64;

    private struct Entry(PlacedPiece piece)
    {
        public PlacedPiece Piece = piece;
        public bool Undone;
        // Set by a direct 1-step undo/redo reply before the full history refresh arrives, then cleared by Sync.
        public bool StepOverride;
    }

    private readonly List<Entry> entries = [];

    public int Count => entries.Count;

    public void Clear() => entries.Clear();

    /// <summary>Remembers a piece that just succeeded on the server, snapshotting any undone state already known from
    /// <paramref name="history"/> before the new change drops the server's redo stack.</summary>
    public void Record(PlacedPiece piece, IReadOnlyList<PanelHistoryEntry> history)
    {
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            if (!e.StepOverride && TryFind(history, e.Piece.JournalId, out bool undone))
            {
                e.Undone = undone;
                entries[i] = e;
            }
        }
        if (entries.Count >= MaxEntries) entries.RemoveAt(0);
        entries.Add(new Entry(piece));
    }

    /// <summary>Applies an immediate 1-step undo or redo answer so the last piece updates on the same tick.</summary>
    public void MarkStep(long journalId, bool undone)
    {
        if (journalId == 0) return;
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            if (entries[i].Piece.JournalId != journalId) continue;
            var e = entries[i];
            e.Undone = undone;
            e.StepOverride = true;
            entries[i] = e;
            return;
        }
    }

    /// <summary>Updates undone flags from a completed server history list. Pieces no longer in the list keep their last known
    /// state (standing if never seen undone; undone if cleared from the redo stack by a later change).</summary>
    public void Sync(IReadOnlyList<PanelHistoryEntry> history)
    {
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            if (TryFind(history, e.Piece.JournalId, out bool undone)) e.Undone = undone;
            e.StepOverride = false;
            entries[i] = e;
        }
    }

    /// <summary>The newest piece that is still standing, or null. No allocations (called while aiming).</summary>
    public PlacedPiece? Current(IReadOnlyList<PanelHistoryEntry> history)
    {
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            var e = entries[i];
            bool undone = e.StepOverride ? e.Undone
                : TryFind(history, e.Piece.JournalId, out bool historyUndone) ? historyUndone
                : e.Undone;
            if (!undone) return e.Piece;
        }
        return null;
    }

    private static bool TryFind(IReadOnlyList<PanelHistoryEntry> history, long journalId, out bool undone)
    {
        if (journalId != 0)
        {
            for (int i = 0; i < history.Count; i++)
            {
                if (history[i].Id == journalId) { undone = history[i].Undone; return true; }
            }
        }
        undone = false;
        return false;
    }
}
