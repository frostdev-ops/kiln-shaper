using Kiln;

namespace KilnShaper.Panel;

/// <summary>A copy or blueprint that was placed with the tool in the hand.</summary>
/// <param name="Tool">The tool that placed it, <paramref name="Lift"/> cells up: its next piece counts only what it is lifted from there.</param>
/// <param name="JournalId">Its change in the server's history; 0: the server named none, so no undo takes it away here.</param>
internal readonly record struct PlacedPiece(CellBox Box, object Tool, int Lift, long JournalId = 0);

/// <summary>The copies and blueprints placed since the player came into this world, for "Line up with the last piece". The server numbers
/// a player's changes upwards, undoes them newest first and redoes them the other way round, and its answer names the last one it
/// reached: that is all it takes to know which pieces still stand. Never saved and never sent.</summary>
internal sealed class PlacedPieces
{
    internal const int Most = 64;
    private readonly List<(PlacedPiece Piece, bool Undone)> pieces = [];

    /// <summary>The newest one that still stands. Asked every tick: no allocations.</summary>
    public PlacedPiece? Last
    {
        get
        {
            for (int i = pieces.Count - 1; i >= 0; i--)
                if (!pieces[i].Undone) return pieces[i].Piece;
            return null;
        }
    }

    public void Add(in PlacedPiece piece)
    {
        if (pieces.Count == Most) pieces.RemoveAt(0);
        pieces.Add((piece, false));
    }

    /// <summary>The server made <paramref name="op"/>. <paramref name="reached"/>: its number, or of an undo or a redo of several changes the
    /// last one's; 0 for what changed nothing.</summary>
    public void Follow(string op, long reached)
    {
        if (reached == 0) return;
        for (int i = pieces.Count - 1; i >= 0; i--)
        {
            var (piece, undone) = pieces[i];
            if (op == "undo" && piece.JournalId >= reached) pieces[i] = (piece, true);
            else if (op == "redo") pieces[i] = (piece, undone && piece.JournalId > reached);
            else if (undone) pieces.RemoveAt(i); // something newer was made since: it can't be redone any more
        }
    }

    public void Clear() => pieces.Clear();
}
