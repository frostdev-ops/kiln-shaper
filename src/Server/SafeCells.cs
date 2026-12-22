using Kiln;

namespace KilnShaper.Server;

/// <summary>Counts cells for limit checks. Kiln's <c>CellBox.Count</c> multiplies without a check, so the count of a box no
/// world could hold comes out small, zero or negative.</summary>
public static class SafeCells
{
    /// <summary>How many cells <paramref name="box"/> has; <see cref="long.MaxValue"/> when that doesn't fit a long, 0 for an
    /// empty box.</summary>
    public static long Count(CellBox box)
    {
        if (box.IsEmpty) return 0;
        long cells = (long)box.SizeX * box.SizeY; // two ints always fit
        return cells > long.MaxValue / box.SizeZ ? long.MaxValue : cells * box.SizeZ;
    }
}
