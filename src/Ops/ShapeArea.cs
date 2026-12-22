using Kiln;
using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.Ops;

/// <summary>The cells of a generated shape as an area, for the server's own questions: which bases and protected objects a
/// thick line comes near, which objects stand in an arch's opening. It is never marked, sent or resized.</summary>
/// <param name="bounds">The box around the cells.</param>
/// <param name="holds">Whether a cell inside <paramref name="bounds"/> is one of them.</param>
/// <param name="cells">About how many there are.</param>
internal sealed class ShapeArea(CellBox bounds, Func<CellPos, bool> holds, long cells) : ISelection
{
    /// <summary>Not a box: whoever asks looks at its cells.</summary>
    public SelectionShape Shape => SelectionShape.Curve;

    /// <inheritdoc/>
    public CellBox Bounds => bounds;

    /// <summary>About how many cells there are.</summary>
    public long CellCount => cells;

    /// <inheritdoc/>
    public bool Contains(CellPos cell) => bounds.Contains(cell) && holds(cell);

    /// <summary>Counts them. Looks at every cell of the box: off the tick.</summary>
    public long Count(CancellationToken cancel)
    {
        long n = 0;
        int passed = 0;
        for (int y = bounds.Y; y < bounds.Y + bounds.SizeY; y++)
        {
            cancel.ThrowIfCancellationRequested();
            for (int z = bounds.Z; z < bounds.Z + bounds.SizeZ; z++, Core.LongWork.Row(ref passed, bounds.SizeX, cancel, Core.LongWork.SlowCells))
            for (int x = bounds.X; x < bounds.X + bounds.SizeX; x++)
                if (holds(new(x, y, z))) n++;
        }
        return n;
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
