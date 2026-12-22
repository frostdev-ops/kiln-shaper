using Kiln;

namespace KilnShaper.Server;

/// <summary>Counts a box's cells for a limit. Kiln's own <c>CellBox.Count</c> wraps round for a box far bigger than any world,
/// so such a box could look small.</summary>
public static class SafeCells
{
    /// <summary>The cells in <paramref name="box"/>, <see cref="long.MaxValue"/> when there are more than a long holds, 0 for
    /// an empty box.</summary>
    public static long Count(CellBox box)
    {
        if (box.SizeX <= 0 || box.SizeY <= 0 || box.SizeZ <= 0) return 0;
        long layer = (long)box.SizeX * box.SizeY;
        return layer > long.MaxValue / box.SizeZ ? long.MaxValue : layer * box.SizeZ;
    }
}
