using System.Collections;
using Kiln;
using KilnShaper.Ops;

namespace KilnShaper.Operations;

/// <summary>What an edit did to the top layer of its area, column by column, for its undo and redo: an undo takes away what the edit put
/// there, a redo what the edit took. Something protected may stand on it by then. Until the edit says what it writes, and for an area too
/// wide to remember, it may be anywhere.</summary>
internal sealed class TopLayer(CellBox area)
{
    private const long MostColumns = 1L << 24; // two megabytes for each direction
    private BitArray? added, taken;
    private bool told; // what it did is known

    /// <summary>Of several edits: nothing when none of them did anything there, else it may be anywhere, whatever is told later.</summary>
    public static TopLayer Around(CellBox area, bool quiet) => new(area) { Begun = true, told = quiet };

    /// <summary>Whether the edit got as far as writing.</summary>
    public bool Begun { get; private set; }

    /// <summary>Whether neither an undo nor a redo takes anything out of it.</summary>
    public bool Quiet => told && added is null && taken is null;

    /// <summary>The edit is about to write, and tells everything it writes (<see cref="Add(KernelPlan)"/>).</summary>
    public void Begin()
    {
        if (Begun) return;
        Begun = told = true;
    }

    /// <summary>One part of what the edit writes. Any thread, one part at a time.</summary>
    public void Add(KernelPlan plan)
    {
        int y = area.End.Y - 1;
        if (!told || y < plan.Box.Y || y >= plan.Box.End.Y) return;
        int passed = 0;
        for (int z = Math.Max(area.Z, plan.Box.Z); z < Math.Min(area.End.Z, plan.Box.End.Z); z++, Core.LongWork.Row(ref passed, plan.Box.SizeX))
        for (int x = Math.Max(area.X, plan.Box.X); x < Math.Min(area.End.X, plan.Box.End.X); x++)
            Add(new(x, y, z), plan.AmountsAt(new(x, y, z)));
    }

    /// <summary>One cell the edit writes, and how much it holds before and after (null: nobody knows). The undo goes the other way.</summary>
    public void Add(CellPos cell, (int Before, int After)? amounts)
    {
        if (!told || cell.Y != area.End.Y - 1 || !area.Contains(cell)) return;
        bool adds = amounts is not { } a || Server.OnTop.Sinks(a.After, a.Before), takes = amounts is not { } b || Server.OnTop.Sinks(b.Before, b.After);
        if (!adds && !takes) return;
        if ((long)area.SizeX * area.SizeZ > MostColumns)
        {
            (told, added, taken) = (false, null, null);
            return;
        }
        if (adds) (added ??= new(area.SizeX * area.SizeZ))[Column(cell.X, cell.Z)] = true;
        if (takes) (taken ??= new(area.SizeX * area.SizeZ))[Column(cell.X, cell.Z)] = true;
    }

    /// <summary>Whether an undo (or a <paramref name="redo"/>) takes something out of any of these cells of the layer.</summary>
    public bool Loses(CellBox cells, bool redo)
    {
        if (!told) return true;
        if ((redo ? taken : added) is not { } columns) return false;
        for (int z = cells.Z; z < cells.End.Z; z++)
        for (int x = cells.X; x < cells.End.X; x++)
            if (columns[Column(x, z)]) return true;
        return false;
    }

    private int Column(int x, int z) => (z - area.Z) * area.SizeX + x - area.X;
}
