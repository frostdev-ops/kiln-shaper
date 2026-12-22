using KilnShaper.Core.Masks;
using KilnShaper.Core.Patterns;
using KilnShaper.Core.Selections;

namespace KilnShaper.Core.Ops;

/// <summary>Follow-ground path kernel: sweeps a curve's horizontal footprint across existing terrain, sampling the ground
/// surface elevation in each column so the resulting road or trail hugs hills, valleys and slopes rather than staying flat
/// at the markers' Y coordinates.</summary>
public static class PathOperations
{
    public const int DefaultDepth = 1;
    public const int MinDepth = 1;
    public const int MaxDepth = 16;
    public const int DefaultSearchRange = 24;
    public const int MinSearchRange = 1;
    public const int MaxSearchRange = 64;
    public const int MaxClearAbove = 32;
    private const int StepSealExtra = 2;

    /// <summary>The cell box that must be read and authorized to plan a follow-ground path along <paramref name="curve"/>.</summary>
    public static CellBox SearchBounds(Curve curve, double? widthOverride = null, int depth = DefaultDepth,
        int searchRange = DefaultSearchRange, int clearAbove = 0)
    {
        ArgumentNullException.ThrowIfNull(curve);
        Validate(depth, searchRange, clearAbove);
        var hb = curve.HorizontalBounds(widthOverride);
        long yMin = (long)hb.Y - searchRange - (depth - 1) - StepSealExtra;
        long yMax = (long)hb.End.Y - 1 + searchRange + clearAbove + 1;
        _ = checked((int)yMin);
        _ = checked((int)(yMax + 1));
        return new CellBox(hb.X, (int)yMin, hb.Z, hb.SizeX, checked((int)(yMax - yMin + 1)), hb.SizeZ);
    }

    // How far along the curve one box of ReachBoxes goes: short enough to follow a bend, long enough that a curve across the
    // whole world is a few hundred boxes.
    private const double ReachBoxCells = 16;

    /// <summary>Boxes that together hold every cell <see cref="FollowGround"/> may change with the same settings, short pieces
    /// along the curve, all inside <see cref="SearchBounds"/>. What stands inside the bounds but far from the curve is in none
    /// of them.</summary>
    public static List<CellBox> ReachBoxes(Curve curve, double? widthOverride = null, int depth = DefaultDepth,
        int searchRange = DefaultSearchRange, int clearAbove = 0)
    {
        var bounds = SearchBounds(curve, widthOverride, depth, searchRange, clearAbove);
        double width = widthOverride ?? curve.PathWidth;
        var boxes = new List<CellBox>();
        var path = curve.Path;
        for (int from = 0; from == 0 || from < path.Count - 1;)
        {
            double x0 = double.MaxValue, y0 = double.MaxValue, z0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue, z1 = double.MinValue;
            double along = 0;
            int to = from;
            for (; ; to++)
            {
                var v = path[to];
                double half = width * v.Size / 2;
                x0 = Math.Min(x0, v.X - half); x1 = Math.Max(x1, v.X + half);
                y0 = Math.Min(y0, v.Y); y1 = Math.Max(y1, v.Y);
                z0 = Math.Min(z0, v.Z - half); z1 = Math.Max(z1, v.Z + half);
                if (to == path.Count - 1) break;
                var next = path[to + 1];
                double step = Math.Sqrt((next.X - v.X) * (next.X - v.X) + (next.Z - v.Z) * (next.Z - v.Z));
                if (to > from && along + step > ReachBoxCells) break;
                along += step;
            }
            // Whole cells outward; the heights as SearchBounds has them. The next piece starts at the point this one ends on.
            var low = new CellPos((int)Math.Max(bounds.X, Math.Floor(x0)),
                (int)Math.Max(bounds.Y, Math.Floor(y0) - searchRange - (depth - 1) - StepSealExtra), (int)Math.Max(bounds.Z, Math.Floor(z0)));
            var high = new CellPos((int)Math.Min(bounds.End.X - 1, Math.Ceiling(x1)),
                (int)Math.Min(bounds.End.Y - 1, Math.Ceiling(y1) + searchRange + clearAbove + 1), (int)Math.Min(bounds.End.Z - 1, Math.Ceiling(z1)));
            boxes.Add(CellBox.FromCorners(low, high));
            if (to == from) break;
            from = to;
        }
        return boxes;
    }

    /// <summary>Plans a follow-ground path along <paramref name="curve"/> in <paramref name="volume"/>.
    /// <list type="bullet">
    /// <item>For each column (x, z) inside the curve's horizontal ribbon, searches vertically within
    /// <paramref name="searchRange"/> of the curve's interpolated height for an occupied cell with air directly above it,
    /// picking the surface closest to the curve markers (so caves and overhangs keep the floor you marked).</item>
    /// <item>Paints <paramref name="depth"/> cells down from the surface (plus up to 2 extra cells when sealing steep
    /// vertical steps between neighboring path columns).</item>
    /// <item>Preserves smooth terrain fill when repainting terrain with a terrain material; places full blocks for building
    /// materials or air gaps.</item>
    /// <item>Optionally clears up to <paramref name="clearAbove"/> cells of obstacles above the surface, as far as the mask
    /// allows (ground only: a building over the path stays).</item>
    /// </list></summary>
    public static List<CellChange> FollowGround(CellVolume volume, Curve curve, CellMask mask, ICellPattern pattern,
        double? widthOverride = null, int depth = DefaultDepth, int searchRange = DefaultSearchRange, int clearAbove = 0)
    {
        ArgumentNullException.ThrowIfNull(volume);
        ArgumentNullException.ThrowIfNull(curve);
        ArgumentNullException.ThrowIfNull(mask);
        ArgumentNullException.ThrowIfNull(pattern);
        Validate(depth, searchRange, clearAbove);

        var map = curve.BuildHorizontalMap(widthOverride);
        var clipped = map.Bounds.Intersect(new CellBox(volume.Bounds.X, map.Bounds.Y, volume.Bounds.Z, volume.Bounds.SizeX, map.Bounds.SizeY, volume.Bounds.SizeZ));
        if (clipped.IsEmpty) return [];

        int sx = clipped.SizeX, sz = clipped.SizeZ;
        var ground = new int[(long)sx * sz];
        Array.Fill(ground, int.MinValue);

        int volMinY = volume.Bounds.Y;
        // Restrict surface check to y + 1 < volume.Bounds.End.Y so buried ceiling cells at the top of the read box are never mistaken for ground.
        int volMaxSurfaceY = volume.Bounds.End.Y - 2;
        if (volMaxSurfaceY < volMinY) return [];

        for (int lz = 0; lz < sz; lz++)
        {
            ComputeCancel.Check();
            int z = clipped.Z + lz;
            int row = lz * sx;
            for (int lx = 0; lx < sx; lx++)
            {
                int x = clipped.X + lx;
                if (!map.TrySample(x, z, out double curveY)) continue;
                int refY = (int)Math.Round(curveY);
                int yLo = Math.Max(volMinY, refY - searchRange);
                int yHi = Math.Min(volMaxSurfaceY, refY + searchRange);
                int bestY = int.MinValue;
                double bestDist = double.MaxValue;
                bool bestIsTerrain = false;
                for (int y = yLo; y <= yHi; y++)
                {
                    var cell = volume[new CellPos(x, y, z)];
                    if (cell.IsAir) continue;
                    var above = volume[new CellPos(x, y + 1, z)];
                    if (!above.IsAir) continue;
                    double dist = Math.Abs(y - curveY);
                    bool isTerrain = cell.Class == MaterialClass.Terrain;
                    if (bestY == int.MinValue || dist < bestDist - 1e-9 ||
                        (Math.Abs(dist - bestDist) <= 1e-9 && ((isTerrain && !bestIsTerrain) || (isTerrain == bestIsTerrain && y > bestY))))
                    {
                        bestY = y;
                        bestDist = dist;
                        bestIsTerrain = isTerrain;
                    }
                }
                if (bestY != int.MinValue) ground[row + lx] = bestY;
            }
        }

        var changes = new List<CellChange>();
        int volMaxY = volume.Bounds.End.Y - 1;
        for (int lz = 0; lz < sz; lz++)
        {
            ComputeCancel.Check();
            int z = clipped.Z + lz;
            int row = lz * sx;
            for (int lx = 0; lx < sx; lx++)
            {
                int gy = ground[row + lx];
                if (gy == int.MinValue) continue;
                int x = clipped.X + lx;

                int minNeighbor = gy;
                if (lx > 0 && ground[row + lx - 1] != int.MinValue) minNeighbor = Math.Min(minNeighbor, ground[row + lx - 1]);
                if (lx + 1 < sx && ground[row + lx + 1] != int.MinValue) minNeighbor = Math.Min(minNeighbor, ground[row + lx + 1]);
                if (lz > 0 && ground[row - sx + lx] != int.MinValue) minNeighbor = Math.Min(minNeighbor, ground[row - sx + lx]);
                if (lz + 1 < sz && ground[row + sx + lx] != int.MinValue) minNeighbor = Math.Min(minNeighbor, ground[row + sx + lx]);

                int bottomY = gy - depth + 1;
                if (minNeighbor < gy)
                {
                    int sealedBottom = Math.Max(gy - depth + 1 - StepSealExtra, minNeighbor + 1);
                    bottomY = Math.Min(bottomY, sealedBottom);
                }
                bottomY = Math.Max(volMinY, bottomY);

                for (int y = gy; y >= bottomY; y--)
                {
                    var pos = new CellPos(x, y, z);
                    var before = volume[pos];
                    if (!mask.Matches(volume, pos, before)) continue;
                    var sampled = pattern.Sample(pos);
                    var after = !before.IsAir && before.Class == MaterialClass.Terrain && sampled.Class == MaterialClass.Terrain
                        ? before.Repaint(sampled.Material)
                        : sampled;
                    if (after != before) changes.Add(new CellChange(pos, before, after));
                }

                if (clearAbove > 0)
                {
                    int topClear = Math.Min(volMaxY, gy + clearAbove);
                    for (int y = gy + 1; y <= topClear; y++)
                    {
                        var pos = new CellPos(x, y, z);
                        var before = volume[pos];
                        if (!before.IsAir && mask.Matches(volume, pos, before)) changes.Add(new CellChange(pos, before, Cell.Air));
                    }
                }
            }
        }
        return changes;
    }

    private static void Validate(int depth, int searchRange, int clearAbove)
    {
        if (depth is < MinDepth or > MaxDepth)
            throw new ArgumentOutOfRangeException(nameof(depth), depth, $"Depth must be {MinDepth} to {MaxDepth} cells.");
        if (searchRange is < MinSearchRange or > MaxSearchRange)
            throw new ArgumentOutOfRangeException(nameof(searchRange), searchRange, $"Search range must be {MinSearchRange} to {MaxSearchRange} cells.");
        if (clearAbove is < 0 or > MaxClearAbove)
            throw new ArgumentOutOfRangeException(nameof(clearAbove), clearAbove, $"Clear height must be 0 to {MaxClearAbove} cells.");
    }
}
