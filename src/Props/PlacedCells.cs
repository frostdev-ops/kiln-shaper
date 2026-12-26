using Kiln;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;

namespace KilnShaper.Props;

/// <summary>What a row of objects along a line reaches: the cells round each place, not the ground inside a loop or beside a slanting
/// line. The pipeline checks the row by these (<see cref="Operations.OperationFootprint.Scope"/>), so a base that only the box around the
/// whole row meets doesn't stop it.</summary>
internal sealed class PlacedCells(IReadOnlyList<CellBox> places, CellBox bounds) : ISelection
{
    /// <summary>Not a box: whoever asks looks at its cells.</summary>
    public SelectionShape Shape => SelectionShape.PolygonPrism;

    /// <inheritdoc/>
    public CellBox Bounds { get; } = bounds;

    /// <summary>How many there are: what one look at a cell or a box costs.</summary>
    public int Places => places.Count;

    /// <summary>The cells of all of them, one two share counted twice.</summary>
    public long CellCount => places.Sum(SafeCells.Count);

    /// <inheritdoc/>
    public bool Contains(CellPos cell)
    {
        foreach (var box in places)
            if (box.Contains(cell)) return true;
        return false;
    }

    /// <summary>Whether any of the cells lies in <paramref name="area"/>.</summary>
    public bool Meets(CellBox area)
    {
        foreach (var box in places)
            if (BoxMath.Overlaps(area, box)) return true;
        return false;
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
