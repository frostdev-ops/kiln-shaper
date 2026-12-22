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

    /// <inheritdoc/>
    public ISelection Expand(ShaperFace face, int cells) => throw new NotSupportedException();

    /// <inheritdoc/>
    public ISelection Contract(ShaperFace face, int cells) => throw new NotSupportedException();

    /// <inheritdoc/>
    public ISelection Shift(CellPos delta) => throw new NotSupportedException();

    /// <inheritdoc/>
    public SelectionWire ToWire() => throw new NotSupportedException();
}
