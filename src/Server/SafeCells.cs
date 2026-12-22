using Kiln;

namespace KilnShaper.Server;

/// <summary>Counts and compares boxes a client sent, whose sizes can be anything: nothing here wraps round.</summary>
public static class SafeCells
{
    /// <summary>The cells in <paramref name="box"/>: 0 when it is empty, <see cref="long.MaxValue"/> when they are more than a
    /// long holds (<see cref="CellBox.Count"/> wraps round then, and can come out as 0).</summary>
    public static long Count(CellBox box)
    {
        if (box.IsEmpty) return 0;
        var cells = (Int128)box.SizeX * box.SizeY * box.SizeZ;
        return cells > long.MaxValue ? long.MaxValue : (long)cells;
    }

    /// <summary>Whether <paramref name="box"/> reaches past the edge of <paramref name="world"/>: over a side of the map, or taller
    /// than the world, or wholly above or below it. One that only sticks out at the top or bottom doesn't: an area stretched
    /// far down "to the bottom" still changes the cells that are there.</summary>
    public static bool PastTheEdge(CellBox box, CellBox world)
    {
        if (box.IsEmpty) return false;
        return box.X < world.X || box.Z < world.Z ||
            (long)box.X + box.SizeX > (long)world.X + world.SizeX || (long)box.Z + box.SizeZ > (long)world.Z + world.SizeZ ||
            box.SizeY > world.SizeY || (long)box.Y + box.SizeY <= world.Y || box.Y >= (long)world.Y + world.SizeY;
    }
}
