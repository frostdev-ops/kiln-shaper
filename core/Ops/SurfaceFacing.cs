using System.Numerics;

namespace KilnShaper.Core.Ops;

/// <summary>Which way the ground or the wall in front of a cell faces, over an area rather than at one cell: what a brush's ring
/// lies on. The surface is followed from the cell in front of it, so the other side of a thin wall, the floor behind it and a
/// ceiling count for little or nothing, however near they are.</summary>
public static class SurfaceFacing
{
    /// <summary>The farthest it looks, in cells: a bigger area costs more and says the same.</summary>
    public const double MaxReach = 12;

    // Less than this share of all the faces met points one way: a narrow tunnel, a lone block. No answer is better than a guess.
    private const double LeastShare = .15;

    /// <summary>The direction (length 1) the surface around <paramref name="front"/> faces, or null when there is none to speak of.
    /// Every step from a fuller cell to an emptier one counts by its difference, so natural ground gives its true slope and not its
    /// steps; a cell counts less the longer the way to it.</summary>
    /// <param name="volume">The cells; what lies outside it is not known and counts for nothing.</param>
    /// <param name="front">The empty cell in front of the surface.</param>
    /// <param name="reach">How far to look, in cells (1.5 to <see cref="MaxReach"/>).</param>
    public static Vector3? Of(CellVolume volume, CellPos front, double reach)
    {
        ArgumentNullException.ThrowIfNull(volume);
        if (!volume.Bounds.Contains(front) || Share(volume[front]) >= 1) return null;
        reach = double.IsFinite(reach) ? Math.Clamp(reach, 1.5, MaxReach) : MaxReach;
        int half = (int)Math.Ceiling(reach), side = 2 * half + 1, most = (int)Math.Ceiling(reach * 1.5);
        var steps = new byte[side * side * side]; // the way to a cell plus one; 0: not been there
        var queue = new Queue<(int X, int Y, int Z)>();
        steps[At(0, 0, 0)] = 1;
        queue.Enqueue((0, 0, 0));
        double x = 0, y = 0, z = 0, all = 0;
        while (queue.TryDequeue(out var c))
        {
            int way = steps[At(c.X, c.Y, c.Z)] - 1;
            double here = Share(volume[Pos(c)]), weight = 1 - way / (most + 1.0);
            foreach (var d in Faces.Neighbors)
            {
                var n = (X: c.X + d.X, Y: c.Y + d.Y, Z: c.Z + d.Z);
                if (!volume.Bounds.Contains(Pos(n))) continue;
                double there = Share(volume[Pos(n)]);
                if (there > here)
                {
                    double by = (there - here) * weight;
                    (x, y, z, all) = (x - d.X * by, y - d.Y * by, z - d.Z * by, all + by);
                }
                if (there >= 1 || way >= most || n.X * n.X + n.Y * n.Y + n.Z * n.Z > reach * reach || steps[At(n.X, n.Y, n.Z)] != 0) continue;
                steps[At(n.X, n.Y, n.Z)] = (byte)(way + 2);
                queue.Enqueue(n);
            }
        }
        double length = Math.Sqrt(x * x + y * y + z * z);
        return length > 0 && length >= all * LeastShare ? new Vector3((float)(x / length), (float)(y / length), (float)(z / length)) : null;

        int At(int dx, int dy, int dz) => ((dy + half) * side + dz + half) * side + dx + half;
        CellPos Pos((int X, int Y, int Z) p) => new(front.X + p.X, front.Y + p.Y, front.Z + p.Z);
    }

    private static double Share(Cell c) => c.Class switch { MaterialClass.Block => 1, MaterialClass.Terrain => c.Fill / 255.0, _ => 0 };
}
