using Kiln;
using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.Ops;

/// <summary>The cells a finished plan changes, as an area for the server's own questions: does the edit reach this base, this
/// zone, this altar? Kept a column at a time, from its lowest to its highest changed cell, so a question about something as wide
/// as a base is one look a column, and an undo entry can keep it long after the plan is gone. A cell between two changed ones of
/// its column counts too, though it stays as it is. It is never marked, sent or resized.</summary>
internal sealed class ChangedCells : ISelection
{
    private readonly CellBox changed;
    // Per column of that box, from its bottom: the lowest changed cell, and the one after the highest (0: none changes).
    private readonly ushort[] from, to;

    private ChangedCells(CellBox bounds, CellBox changed, long count)
    {
        Bounds = bounds;
        this.changed = changed;
        CellCount = count;
        from = new ushort[checked(changed.SizeX * changed.SizeZ)];
        to = new ushort[from.Length];
    }

    /// <summary>What <paramref name="plan"/> changes. Looks at every cell of its box: off the tick.</summary>
    /// <param name="plan">The plan, still in use (not disposed).</param>
    /// <param name="bounds">The box the edit was allowed to work in: the checks look for things in all of it.</param>
    /// <param name="cancel">Stops it.</param>
    public static ChangedCells Of(KernelPlan plan, CellBox bounds, CancellationToken cancel = default)
    {
        var b = plan.Box;
        var cells = new ChangedCells(bounds, b, plan.Count);
        var entries = plan.Entries;
        int i = 0, passed = 0;
        for (int z = 0; z < b.SizeZ; z++)
        {
            cancel.ThrowIfCancellationRequested();
            for (int y = 0; y < b.SizeY; y++, Core.LongWork.Row(ref passed, b.SizeX, cancel))
            for (int x = 0, column = z * b.SizeX; x < b.SizeX; x++, column++, i++)
            {
                if (entries[i] == 0) continue;
                if (cells.to[column] == 0) cells.from[column] = (ushort)y;
                cells.to[column] = checked((ushort)(y + 1)); // no world is that tall
            }
        }
        return cells;
    }

    /// <summary>Not a box: whoever asks looks at its cells.</summary>
    public SelectionShape Shape => SelectionShape.PolygonPrism;

    /// <inheritdoc/>
    public CellBox Bounds { get; }

    /// <summary>How many cells change.</summary>
    public long CellCount { get; }

    /// <inheritdoc/>
    public bool Contains(CellPos cell) => changed.Contains(cell) &&
        (cell.Z - changed.Z) * changed.SizeX + cell.X - changed.X is var column && from[column] <= cell.Y - changed.Y && cell.Y - changed.Y < to[column];

    /// <summary>How many columns <see cref="Meets"/> looks at: none for an area over or under everything that changes.</summary>
    public long ColumnsIn(CellBox area) => Part(area) is { } p ? (long)(p.X1 - p.X0) * (p.Z1 - p.Z0) : 0;

    /// <summary>Whether any of the cells lies in <paramref name="area"/>.</summary>
    public bool Meets(CellBox area)
    {
        if (Part(area) is not { } p) return false;
        for (int z = p.Z0; z < p.Z1; z++)
            for (int x = p.X0, column = z * changed.SizeX + p.X0; x < p.X1; x++, column++)
                if (to[column] > p.Y0 && from[column] < p.Y1) return true;
        return false;
    }

    // What an area covers of the changed box, counted from its corner; the ends aren't in it. Null: nothing.
    private (int X0, int X1, int Y0, int Y1, int Z0, int Z1)? Part(CellBox area)
    {
        if (!BoxMath.Overlaps(area, changed)) return null;
        var (x0, x1) = Along(area.X, area.SizeX, changed.X, changed.SizeX);
        var (y0, y1) = Along(area.Y, area.SizeY, changed.Y, changed.SizeY);
        var (z0, z1) = Along(area.Z, area.SizeZ, changed.Z, changed.SizeZ);
        return (x0, x1, y0, y1, z0, z1);

        static (int, int) Along(int at, int size, int start, int length) =>
            ((int)Math.Max(0, (long)at - start), (int)Math.Min(length, (long)at + size - start));
    }

    /// <inheritdoc/>
    public ISelection Expand(ShaperFace face, int cells) => throw new NotSupportedException();

    /// <inheritdoc/>
    public ISelection Contract(ShaperFace face, int cells) => throw new NotSupportedException();

    /// <inheritdoc/>
    public ISelection Shift(CellPos delta) => throw new NotSupportedException();

    /// <inheritdoc/>
    public SelectionWire ToWire() => throw new NotSupportedException();
}
