using System.Globalization;
using System.Runtime.InteropServices;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Protocol;
using CoreCell = KilnShaper.Core.Cell;
using SCellChange = KilnShaper.Core.CellChange;

namespace KilnShaper.Ops;

/// <summary>What a kernel run will change: the preview shows it, the apply writes it. perf-mod: flat arrays over the changes'
/// box instead of a dictionary of cells. One 64-bit entry per cell of <see cref="Box"/>: 0 when the cell stays, else the
/// voxel as read and the voxel to write, each with its building occupancy. The preview steps through neighbours and the
/// apply finds a cell by index; nothing is allocated per cell. Built once (off the tick), then only read: safe to read from
/// any thread.</summary>
public sealed class KernelPlan : IDisposable
{
    private const ulong Mark = 1UL << 40, BeforeBlock = 1UL << 32, AfterBlock = 1UL << 33, Visible = 1UL << 34;
    private ulong[] cells;
    private readonly bool pooled;

    private KernelPlan(CellBox box, ulong[] cells, bool pooled)
    {
        Box = box;
        this.cells = cells;
        this.pooled = pooled;
    }

    /// <summary>A plan that changes nothing.</summary>
    public static KernelPlan Empty => new(default, [], false);

    /// <summary>The changed cells' bounds (empty when nothing changes).</summary>
    public CellBox Box { get; }

    /// <summary>Cells that change.</summary>
    public int Count { get; private set; }

    /// <summary>Cells that gain matter.</summary>
    public int Added { get; private set; }

    /// <summary>Cells that lose matter.</summary>
    public int Removed { get; private set; }

    /// <summary>Occupied cells that change material.</summary>
    public int Repainted { get; private set; }

    /// <summary>Visible changes, excluding material-only writes on cells empty before and after.</summary>
    public int VisibleCount => Added + Removed + Repainted;

    /// <summary>The kernel's changes, clipped to <paramref name="bounds"/>; raw-identical changes are dropped (writing them
    /// does nothing) and the first proposal for a cell wins. <paramref name="pooled"/>: the arrays come from a small shared
    /// pool and go back on <see cref="Dispose"/> (only for a plan nobody keeps after its operation).</summary>
    public static KernelPlan From(IReadOnlyList<SCellChange> proposed, CellBox bounds, bool pooled = false, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(proposed);
        return From([proposed as List<SCellChange> ?? [.. proposed]], bounds, pooled, cancel);
    }

    /// <summary>perf-mod: the plan of several outputs taken one after the other (a kernel's z slabs, in order): the same as
    /// <see cref="From(IReadOnlyList{SCellChange}, CellBox, bool, CancellationToken)"/> of them joined, without joining them.</summary>
    internal static KernelPlan From(IReadOnlyList<List<SCellChange>> parts, CellBox bounds, bool pooled = false, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(parts);
        int minX = int.MaxValue, minY = int.MaxValue, minZ = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue, maxZ = int.MinValue;
        foreach (var part in parts)
        for (int at = 0; at < part.Count; at += Core.LongWork.Cells)
            foreach (ref readonly var c in Some(part, at, cancel))
            {
                var p = c.Position;
                if (!bounds.Contains(new CellPos(p.X, p.Y, p.Z)) || c.Before.Raw == c.After.Raw) continue;
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.Z < minZ) minZ = p.Z;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
                if (p.Z > maxZ) maxZ = p.Z;
            }
        if (minX == int.MaxValue) return Empty;
        var box = new CellBox(minX, minY, minZ, maxX - minX + 1, maxY - minY + 1, maxZ - minZ + 1);
        var plan = new KernelPlan(box, pooled ? DenseBuffers.Rent(box.Count) : new ulong[box.Count], pooled);
        var cells = plan.cells;
        long sx = box.SizeX, sxy = (long)box.SizeX * box.SizeY;
        try
        {
            foreach (var part in parts)
            for (int at = 0; at < part.Count; at += Core.LongWork.Cells)
                foreach (ref readonly var c in Some(part, at, cancel))
                {
                    var p = c.Position;
                    if (!bounds.Contains(new CellPos(p.X, p.Y, p.Z)) || c.Before.Raw == c.After.Raw) continue;
                    long i = (p.Z - minZ) * sxy + (p.Y - minY) * sx + (p.X - minX);
                    if (cells[i] != 0) continue;
                    cells[i] = Pack(c.Before, c.After);
                    plan.Tally(cells[i]);
                }
        }
        catch
        {
            plan.Dispose(); // stopped: the next plan can have its array
            throw;
        }
        return plan;
    }

    // The next few thousand changes from there, after a step.
    private static Span<SCellChange> Some(List<SCellChange> part, int at, CancellationToken cancel)
    {
        Core.LongWork.Step(cancel);
        return CollectionsMarshal.AsSpan(part).Slice(at, Math.Min(Core.LongWork.Cells, part.Count - at));
    }

    /// <summary>A plan over <paramref name="box"/> filled by <paramref name="fill"/> (perf-mod's dense paste): it writes
    /// <see cref="Pack"/>ed entries by index (x fastest), and returns nothing; the counts are taken here.</summary>
    internal static KernelPlan Dense(CellBox box, Action<ulong[]> fill, bool pooled = false)
    {
        if (box.IsEmpty) return Empty;
        var plan = new KernelPlan(box, pooled ? DenseBuffers.Rent(box.Count) : new ulong[box.Count], pooled);
        try
        {
            fill(plan.cells);
            long n = box.Count;
            for (long i = 0; i < n; i++)
            {
                if (i % Core.LongWork.Cells == 0) Core.LongWork.Step();
                if (plan.cells[i] != 0) plan.Tally(plan.cells[i]);
            }
        }
        catch
        {
            plan.Dispose();
            throw;
        }
        return plan;
    }

    /// <summary>One entry: the voxel as read and the voxel to write, with their occupancy, and the change's colour
    /// (<see cref="PlannedCell.Kind"/>, worked out once here so the preview's neighbour checks only read bits).</summary>
    internal static ulong Pack(CoreCell before, CoreCell after) =>
        before.Raw | (ulong)after.Raw << 16 | (before.BlockOccupied ? BeforeBlock : 0) | (after.BlockOccupied ? AfterBlock : 0) | Mark |
        (ulong)new PlannedCell(before, after).Kind << KindShift | (new PlannedCell(before, after).Visible ? Visible : 0);

    private const int KindShift = 41;

    internal static CoreCell BeforeOf(ulong e) => new((ushort)e, (e & BeforeBlock) != 0);

    internal static CoreCell AfterOf(ulong e) => new((ushort)(e >> 16), (e & AfterBlock) != 0);

    internal static PreviewKind KindOf(ulong e) => (PreviewKind)((e >> KindShift) & 3);

    internal static bool VisibleOf(ulong e) => (e & Visible) != 0;

    /// <summary>The raw entries, one per cell of <see cref="Box"/> (x fastest, then y, then z).</summary>
    internal ReadOnlySpan<ulong> Entries => cells.AsSpan(0, (int)Math.Min(cells.LongLength, Box.Count));

    private void Tally(ulong e)
    {
        Count++;
        if (!VisibleOf(e)) return;
        switch (KindOf(e))
        {
            case PreviewKind.Added: Added++; break;
            case PreviewKind.Removed: Removed++; break;
            default: Repainted++; break;
        }
    }

    private long IndexOf(CellPos p)
    {
        var b = Box;
        if ((uint)(p.X - b.X) >= (uint)b.SizeX || (uint)(p.Y - b.Y) >= (uint)b.SizeY || (uint)(p.Z - b.Z) >= (uint)b.SizeZ) return -1;
        return ((long)(p.Z - b.Z) * b.SizeY + (p.Y - b.Y)) * b.SizeX + (p.X - b.X);
    }

    /// <summary>The planned change of a cell, if it changes.</summary>
    public bool TryGet(CellPos p, out PlannedCell cell)
    {
        long i = IndexOf(p);
        ulong e = i < 0 ? 0 : cells[i];
        cell = e == 0 ? default : new PlannedCell(BeforeOf(e), AfterOf(e));
        return e != 0;
    }

    /// <summary>Whether any of the cells in <paramref name="area"/> loses ground or a block, or so much of it that the ground sinks
    /// (<see cref="Server.OnTop.Sinks"/>). For a small area: it looks at every cell.</summary>
    public bool Lowers(CellBox area)
    {
        if (!Selections.BoxMath.Overlaps(area, Box)) return false;
        for (int z = area.Z; z < area.End.Z; z++)
        for (int y = area.Y; y < area.End.Y; y++)
        for (int x = area.X; x < area.End.X; x++)
            if (AmountsAt(new(x, y, z)) is var (before, after) && Server.OnTop.Sinks(before, after)) return true;
        return false;
    }

    /// <summary>How much a cell holds before and after the plan (the same when it doesn't change): a block fills it, ground as much as its
    /// fill says.</summary>
    internal (int Before, int After) AmountsAt(CellPos p)
    {
        return IndexOf(p) is >= 0 and var i && cells[i] is not 0 and var e ? (Amount(BeforeOf(e)), Amount(AfterOf(e))) : default;

        static int Amount(CoreCell c) => c.IsAir ? 0 : c.BlockOccupied ? byte.MaxValue : c.Fill;
    }

    /// <summary>The apply's rule for one cell: the planned voxel when the world still holds what was read (compare and
    /// write), else the world's own.</summary>
    public Voxel Edit(CellPos p, Voxel v)
    {
        long i = IndexOf(p);
        if (i < 0) return v;
        ulong e = cells[i];
        return e != 0 && v.Raw == (ushort)e ? new Voxel((ushort)(e >> 16)) : v;
    }

    /// <summary>Every change, in z, y, x order.</summary>
    public IEnumerable<(CellPos Position, PlannedCell Cell)> Changes()
    {
        var b = Box;
        long i = 0;
        int passed = 0;
        for (int z = 0; z < b.SizeZ; z++)
        for (int y = 0; y < b.SizeY; y++, Core.LongWork.Row(ref passed, b.SizeX))
        for (int x = 0; x < b.SizeX; x++, i++)
        {
            ulong e = cells[i];
            if (e != 0) yield return (new CellPos(b.X + x, b.Y + y, b.Z + z), new PlannedCell(BeforeOf(e), AfterOf(e)));
        }
    }

    /// <summary>Result data: cells, added, removed, repainted and the changed box (x,y,z,sizeX,sizeY,sizeZ in cells).</summary>
    public ShaperArgs Data()
    {
        var d = new ShaperArgs().Set("cells", Count).Set("added", Added).Set("removed", Removed).Set("repainted", Repainted);
        if (Count > 0)
            d.Set("box", string.Create(CultureInfo.InvariantCulture, $"{Box.X},{Box.Y},{Box.Z},{Box.SizeX},{Box.SizeY},{Box.SizeZ}"));
        return d;
    }

    /// <summary>Counts cells that need a placed material per voxel material id (1..255): cells that become occupied with
    /// a non-air material, or occupied cells repainted to a different material. Clearing to air and same-material density
    /// adjustments count as 0. With <paramref name="netDelta"/> (for <c>//move</c>), cells removed of a material offset
    /// cells placed of the same material.</summary>
    public Dictionary<byte, long> MaterialCounts(bool netDelta = false, CancellationToken cancel = default)
    {
        var counts = new Dictionary<byte, long>();
        AddMaterialCounts(counts, netDelta, cancel);
        return counts;
    }

    /// <summary>Adds this plan's per-material cell counts into <paramref name="totals"/>.</summary>
    public void AddMaterialCounts(Dictionary<byte, long> totals, bool netDelta = false, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(totals);
        var span = Entries;
        if (!netDelta)
        {
            for (int i = 0; i < span.Length; i++)
            {
                if (i % Core.LongWork.Cells == 0) Core.LongWork.Step(cancel);
                ulong e = span[i];
                if (e == 0) continue;
                var before = BeforeOf(e);
                var after = AfterOf(e);
                if (!after.IsAir && after.Material != 0 && (before.IsAir || before.Material != after.Material))
                    totals[after.Material] = totals.GetValueOrDefault(after.Material) + 1;
            }
            return;
        }
        var delta = new Dictionary<byte, long>();
        for (int i = 0; i < span.Length; i++)
        {
            if (i % Core.LongWork.Cells == 0) Core.LongWork.Step(cancel);
            ulong e = span[i];
            if (e == 0) continue;
            var before = BeforeOf(e);
            var after = AfterOf(e);
            bool placed = !after.IsAir && after.Material != 0 && (before.IsAir || before.Material != after.Material);
            bool removed = !before.IsAir && before.Material != 0 && (after.IsAir || after.Material != before.Material);
            if (placed) delta[after.Material] = delta.GetValueOrDefault(after.Material) + 1;
            if (removed) delta[before.Material] = delta.GetValueOrDefault(before.Material) - 1;
        }
        foreach (var (material, net) in delta)
            if (net > 0) totals[material] = totals.GetValueOrDefault(material) + net;
    }

    /// <summary>Gives a pooled plan's arrays back. The plan reads as empty afterwards.</summary>
    public void Dispose()
    {
        var a = cells;
        cells = [];
        Count = Added = Removed = Repainted = 0;
        if (pooled && a.Length > 0) DenseBuffers.Return(a);
    }
}

/// <summary>A few big flat arrays kept for reuse (perf-mod), so back-to-back previews and dabs don't each allocate a large
/// object the garbage collector must sweep. At most two arrays of up to 64 MB each are kept. Any thread.</summary>
internal static class DenseBuffers
{
    private const int Keep = 2;
    private const long MaxKeptLength = 1L << 23;
    private static readonly object Gate = new();
    private static readonly List<ulong[]> Free = [];

    /// <summary>An array of at least <paramref name="count"/> zeroes.</summary>
    public static ulong[] Rent(long count)
    {
        if (count > Array.MaxLength) throw new ArgumentOutOfRangeException(nameof(count), "That plan is too large.");
        ulong[]? found = null;
        lock (Gate)
        {
            int best = -1;
            for (int i = 0; i < Free.Count; i++)
                if (Free[i].LongLength >= count && Free[i].LongLength <= count * 2 + 4096 && (best < 0 || Free[i].Length < Free[best].Length)) best = i;
            if (best >= 0) { found = Free[best]; Free.RemoveAt(best); }
        }
        if (found is null) return new ulong[count];
        Array.Clear(found, 0, (int)count);
        return found;
    }

    /// <summary>Lets go of the arrays kept: the memory ran out.</summary>
    public static void Drop()
    {
        lock (Gate) Free.Clear();
    }

    /// <summary>Takes an array back (dropped when too big, or when two are kept already).</summary>
    public static void Return(ulong[] array)
    {
        if (array.LongLength > MaxKeptLength || array.Length == 0) return;
        lock (Gate)
        {
            if (Free.Count >= Keep) Free.RemoveAt(0);
            Free.Add(array);
        }
    }
}
