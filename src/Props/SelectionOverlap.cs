using Kiln;
using KilnShaper.Selections;
using KilnShaper.Server;

namespace KilnShaper.Props;

/// <summary>Intersects Kiln's world-space bounds with the actual cells of a selection. Used only for copy hints.</summary>
internal static class SelectionOverlap
{
    private const int ScanLimit = 200_000;

    public static bool ReachesInto(WorldAabb box, ISelection selection, IShaperWorld world)
    {
        var bounds = selection.Bounds;
        var min = world.CornerOf(bounds.Min);
        var max = world.CornerOf(bounds.End);
        // Clip in metres before converting large boxes to integer grid coordinates. Merely touching a
        // neighbouring cell's face does not put any of the model inside the selection.
        var low = new WorldPosition(Math.Max(box.Min.X, min.X), Math.Max(box.Min.Y, min.Y), Math.Max(box.Min.Z, min.Z));
        var high = new WorldPosition(Math.Min(box.Max.X, max.X), Math.Min(box.Max.Y, max.Y), Math.Min(box.Max.Z, max.Z));
        if (!(low.X < high.X && low.Y < high.Y && low.Z < high.Z)) return false;
        if (selection.Shape == SelectionShape.Cuboid) return true;

        var lo = world.CellOf(low);
        var hi = world.CellOf(high);
        var corner = world.CornerOf(hi);
        var end = bounds.End;
        int xEnd = End(hi.X, corner.X, high.X, end.X);
        int yEnd = End(hi.Y, corner.Y, high.Y, end.Y);
        int zEnd = End(hi.Z, corner.Z, high.Z, end.Z);
        int scanned = 0;
        for (int z = Math.Max(bounds.Z, lo.Z); z < zEnd; z++)
            for (int y = Math.Max(bounds.Y, lo.Y); y < yEnd; y++)
                for (int x = Math.Max(bounds.X, lo.X); x < xEnd; x++)
                    if (selection.Contains(new CellPos(x, y, z)) || ++scanned >= ScanLimit) return true;
        return false;

        static int End(int cell, double start, double high, int end) =>
            cell >= end ? end : start < high ? cell + 1 : cell;
    }
}
