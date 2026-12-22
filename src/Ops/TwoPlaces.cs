using Kiln;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;

namespace KilnShaper.Ops;

/// <summary>What a move of an area reaches: the box it empties and the box it fills, not the ground between them. The pipeline checks a
/// move by these (<see cref="Operations.OperationFootprint.Scope"/>), so a base or a Flame Altar that lies between the two doesn't stop
/// it.</summary>
internal sealed class TwoPlaces : ISelection
{
    private TwoPlaces(CellBox from, CellBox to, CellBox bounds)
    {
        From = from;
        To = to;
        Bounds = bounds;
    }

    /// <summary>The box the move empties.</summary>
    public CellBox From { get; }

    /// <summary>The box it fills.</summary>
    public CellBox To { get; }

    /// <summary>The two boxes, or null when the box around them holds nothing else worth looking at: they overlap or touch.</summary>
    public static TwoPlaces? Of(CellBox from, CellBox to)
    {
        var bounds = BoxMath.Union(from, to);
        return SafeCells.Count(from) + SafeCells.Count(to) < SafeCells.Count(bounds) ? new(from, to, bounds) : null;
    }

    /// <summary>Not a box: whoever asks looks at its cells.</summary>
    public SelectionShape Shape => SelectionShape.PolygonPrism;

    /// <inheritdoc/>
    public CellBox Bounds { get; }

    /// <summary>The cells of both.</summary>
    public long CellCount => SafeCells.Count(From) + SafeCells.Count(To);

    /// <inheritdoc/>
    public bool Contains(CellPos cell) => From.Contains(cell) || To.Contains(cell);

    /// <summary>Whether any of the cells lies in <paramref name="area"/>.</summary>
    public bool Meets(CellBox area) => BoxMath.Overlaps(area, From) || BoxMath.Overlaps(area, To);

    /// <inheritdoc/>
    public ISelection Expand(ShaperFace face, int cells) => throw new NotSupportedException();

    /// <inheritdoc/>
    public ISelection Contract(ShaperFace face, int cells) => throw new NotSupportedException();

    /// <inheritdoc/>
    public ISelection Shift(CellPos delta) => throw new NotSupportedException();

    /// <inheritdoc/>
    public SelectionWire ToWire() => throw new NotSupportedException();
}
