using KilnShaper.Core.Masks;

namespace KilnShaper.Core.Ops;

/// <summary>The cells of each column that raising, lowering and levelling may change when their box reaches past the heights the
/// player marked: the ground at those heights, followed up and down to where it ends. Whatever else the box holds stays: a cellar under
/// a yard isn't filled, the roof of a cave isn't cut. Ground that goes on past the box (a cliff) isn't cut at the box's end either: a
/// raise and a lower leave that column, a level keeps to the marked heights in it.</summary>
public sealed class NearGround
{
    private readonly CellBox box;
    // Per column, both ends in it; last < first: nothing.
    private readonly int[] first, last;

    private NearGround(CellBox box)
    {
        this.box = box;
        int columns = checked(box.SizeX * box.SizeZ);
        first = new int[columns];
        last = new int[columns];
    }

    /// <summary>Whether the column's change may take this cell.</summary>
    public bool Holds(CellPos p) => box.Contains(p) && Column(p.X, p.Z) is var i && first[i] <= p.Y && p.Y <= last[i];

    /// <summary>The same as a mask.</summary>
    public CellMask Cells => new((_, p, _) => Holds(p));

    private int Column(int x, int z) => (z - box.Z) * box.SizeX + x - box.X;

    /// <summary>For ground that moves up or down: each column's top is the ground at the marked top, or the first under it. The room
    /// over it ends at the next ground above.</summary>
    /// <param name="volume">The cells as they are, a cell more on each side of the box where they were read.</param>
    /// <param name="box">The box the change may use.</param>
    /// <param name="markedTop">The highest marked cell.</param>
    public static NearGround Moved(CellVolume volume, CellBox box, int markedTop)
    {
        var near = new NearGround(box.Intersect(volume.Bounds));
        var b = near.box;
        int end = b.Y + b.SizeY - 1, from = Math.Clamp(markedTop, b.Y, Math.Max(b.Y, end));
        near.Each((x, z) =>
        {
            int top = from;
            if (Ground(volume, x, top, z))
            {
                while (top < end && Ground(volume, x, top + 1, z)) top++;
                if (top == end && Ground(volume, x, (long)top + 1, z)) return (0, -1);
            }
            else while (!Ground(volume, x, top, z)) if (--top < b.Y) return (0, -1);
            int room = top;
            while (room < end && !Ground(volume, x, room + 1, z)) room++;
            return (b.Y, room);
        });
        return near;
    }

    /// <summary>For ground that is made level: what stands on the marked heights is cleared up to its top, and what is missing under
    /// them is filled down to the first full ground or block.</summary>
    /// <param name="volume">The cells as they are, a cell more on each side of the box where they were read.</param>
    /// <param name="box">The box the change may use.</param>
    /// <param name="markedLow">The lowest marked cell.</param>
    /// <param name="markedTop">The highest marked cell.</param>
    /// <param name="level">The height it goes to; between it and the marked heights everything changes.</param>
    public static NearGround Levelled(CellVolume volume, CellBox box, int markedLow, int markedTop, int level)
    {
        var near = new NearGround(box.Intersect(volume.Bounds));
        var b = near.box;
        int end = b.Y + b.SizeY - 1;
        int low = Math.Clamp(Math.Min(markedLow, level), b.Y, Math.Max(b.Y, end)), high = Math.Clamp(Math.Max(markedTop, level), b.Y, Math.Max(b.Y, end));
        near.Each((x, z) =>
        {
            int up = high, down = low;
            if (Ground(volume, x, up, z))
            {
                while (up < end && Ground(volume, x, up + 1, z)) up++;
                if (up == end && Ground(volume, x, (long)up + 1, z)) up = high;
            }
            while (down >= b.Y && !Full(volume, x, down, z)) down--;
            if (down < b.Y) down = Full(volume, x, down, z) ? b.Y : low;
            return (down, up);
        });
        return near;
    }

    private void Each(Func<int, int, (int First, int Last)> column)
    {
        for (int z = 0, i = 0, passed = 0; z < box.SizeZ; z++)
        {
            ComputeCancel.Check();
            for (int x = 0; x < box.SizeX; x++, i++)
            {
                ComputeCancel.Row(ref passed, box.SizeY);
                (first[i], last[i]) = column(box.X + x, box.Z + z);
            }
        }
    }

    private static Cell At(CellVolume v, int x, long y, int z) => y is < int.MinValue or > int.MaxValue ? Cell.Air : v.GetOrAir(new(x, (int)y, z));
    private static bool Ground(CellVolume v, int x, long y, int z) => At(v, x, y, z).Class == MaterialClass.Terrain;
    private static bool Full(CellVolume v, int x, long y, int z) => At(v, x, y, z) is { IsAir: false } c && (c.Class == MaterialClass.Block || c.Fill == 255);
}
