using KilnShaper.Core.Patterns;
using CellBox = KilnShaper.Core.CellBox;
using CellChange = KilnShaper.Core.CellChange;
using CellPos = KilnShaper.Core.CellPos;
using CellVolume = KilnShaper.Core.CellVolume;

namespace KilnShaper.Tools;

/// <summary>What a fill would write.</summary>
/// <param name="Changes">Air cells and what they become; empty when <paramref name="TooMany"/> or <paramref name="StartBlocked"/>.</param>
/// <param name="TooMany">It would write more cells than allowed; it stopped and plans nothing.</param>
/// <param name="StartBlocked">The start cell is not air (the player stands inside something solid).</param>
public sealed record FloodResult(List<CellChange> Changes, bool TooMany, bool StartBlocked);

/// <summary>The hole fill behind <c>//fill</c> (s1-tools item 3). It is a bounded flood fill from the start cell, the player's
/// feet:
/// <list type="bullet">
/// <item>It moves through air only, sideways (east, west, north, south) and down, never up. A pocket above a tunnel stays
/// empty.</item>
/// <item>At the start level it only spreads. It writes below that level, so a hole fills up to the ground the player stands on.</item>
/// <item>It stays inside a disc of <c>radius</c> around the start (a cell counts when dx² + dz² ≤ r² + r) and
/// <c>depth</c> levels below it. A basin open to the side fills to the disc's edge and no further.</item>
/// <item>It stops, planning nothing, once it would write more than the cap.</item>
/// </list>
/// The same volume, start, sizes and pattern (with its seed) give the same cells, so a preview is what the apply does.</summary>
public static class FloodFill
{
    private static readonly CellPos[] Moves = [new(1, 0, 0), new(-1, 0, 0), new(0, 0, 1), new(0, 0, -1), new(0, -1, 0)];

    /// <summary>The cells a fill may look at: the disc's square, from <paramref name="depth"/> levels below the start up to
    /// the start's level.</summary>
    public static CellBox Bounds(CellPos start, int radius, int depth) =>
        new(checked(start.X - radius), checked(start.Y - depth), checked(start.Z - radius), checked(2 * radius + 1), checked(depth + 1),
            checked(2 * radius + 1));

    /// <summary>Whether a cell <paramref name="dx"/>, <paramref name="dz"/> from the start is inside the radius.</summary>
    public static bool InRadius(long dx, long dz, long radius) => dx * dx + dz * dz <= radius * radius + radius;

    /// <summary>Plans the fill. <paramref name="volume"/> should hold <see cref="Bounds"/>; cells outside it count as walls.
    /// <paramref name="cancel"/> ends it with an <see cref="OperationCanceledException"/>.</summary>
    public static FloodResult Run(CellVolume volume, CellPos start, int radius, int depth, ICellPattern pattern, long maxCells,
        CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(volume);
        ArgumentNullException.ThrowIfNull(pattern);
        var box = volume.Bounds;
        if (!box.Contains(start) || !volume[start].IsAir) return new FloodResult([], false, true);
        int bottom = start.Y - depth;
        var seen = new bool[box.Count];
        var queue = new Queue<CellPos>();
        var changes = new List<CellChange>();
        seen[box.Index(start)] = true;
        queue.Enqueue(start);
        for (int looked = 0; queue.Count > 0; looked++)
        {
            if (looked % Core.LongWork.Cells == 0) Core.LongWork.Step(cancel);
            var p = queue.Dequeue();
            if (p.Y < start.Y)
            {
                if (changes.Count >= maxCells) return new FloodResult([], true, false);
                changes.Add(new CellChange(p, volume[p], pattern.Sample(p)));
            }
            foreach (var m in Moves)
            {
                if (!p.TryOffset(m, out var q) || q.Y < bottom || !InRadius(q.X - (long)start.X, q.Z - (long)start.Z, radius) ||
                    !box.Contains(q))
                    continue;
                int i = box.Index(q);
                if (seen[i]) continue;
                seen[i] = true;
                if (volume[q].IsAir) queue.Enqueue(q);
            }
        }
        return new FloodResult(changes, false, false);
    }

    /// <summary>Whether a fill reached this height.</summary>
    internal static bool Reached(FloodResult fill, int y, CancellationToken cancel)
    {
        for (int i = 0; i < fill.Changes.Count; i++)
        {
            if (i % Core.LongWork.Cells == 0) Core.LongWork.Step(cancel);
            if (fill.Changes[i].Position.Y == y) return true;
        }
        return false;
    }

    /// <summary>Whether a pattern only ever gives air (a fill with it would do nothing).</summary>
    internal static bool IsAirOnly(ICellPattern pattern, CellPos at) => pattern is SinglePattern && pattern.Sample(at).IsAir;
}
