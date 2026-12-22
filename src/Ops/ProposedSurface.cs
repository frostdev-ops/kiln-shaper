using System.Buffers.Binary;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using CoreCell = KilnShaper.Core.Cell;
using CoreClass = KilnShaper.Core.MaterialClass;

namespace KilnShaper.Ops;

/// <summary>One planned cell change: the voxel the server read and the one it will write.</summary>
/// <param name="Before">The cell as read (with its building occupancy).</param>
/// <param name="After">The cell to write.</param>
public readonly record struct PlannedCell(CoreCell Before, CoreCell After)
{
    /// <summary>Empty-to-empty material changes are writes, not visible changes.</summary>
    public bool Visible => !Before.IsAir || !After.IsAir;

    /// <summary>Added (air to matter), removed (matter to air) or repainted (matter to other matter).</summary>
    public PreviewKind Kind => Before.IsAir && !After.IsAir ? PreviewKind.Added
        : !Before.IsAir && After.IsAir ? PreviewKind.Removed
        : PreviewKind.Repainted;
}

/// <summary>The faces a planned change shows, as K3 surface pages (Kiln's KFS1 page format, decoded on the client by
/// <c>BuildSurfacePage.Decode</c>), one surface per colour. K3's <c>Build.Surface</c> reads only cells that exist, so a
/// proposal is encoded here from the same plan the apply writes (see KILN-ASKS: a public <c>BuildSurface</c> factory
/// would replace this encoder).
/// <para>Which faces: the outside of each colour's volume (a side of a changed cell whose neighbour is not changed the
/// same way), so every change shows, even one buried in the ground (the fallback renderer draws those through).
/// Beyond the face budget the faces are thinned evenly, deterministically, per colour in proportion to its share.</para></summary>
public static class ProposedSurface
{
    /// <summary>KFS1 page header bytes.</summary>
    public const int HeaderBytes = 48;

    /// <summary>KFS1 bytes per face.</summary>
    public const int FaceBytes = 6;

    private const int Magic = 0x3153464b;

    private static readonly CellPos[] Offsets =
        [new(-1, 0, 0), new(1, 0, 0), new(0, -1, 0), new(0, 1, 0), new(0, 0, -1), new(0, 0, 1)];

    /// <summary>The faces of each colour, before thinning.</summary>
    public static Dictionary<PreviewKind, List<BuildSurfaceFace>> Faces(IReadOnlyDictionary<CellPos, PlannedCell> plan)
    {
        var result = new Dictionary<PreviewKind, List<BuildSurfaceFace>>();
        // Stable order (z, y, x), so thinning and pages are the same on every run.
        foreach (var (p, c) in plan.OrderBy(x => x.Key.Z).ThenBy(x => x.Key.Y).ThenBy(x => x.Key.X))
        {
            if (!c.Visible) continue;
            var kind = c.Kind;
            var shown = kind == PreviewKind.Removed ? c.Before : c.After;
            for (int d = 0; d < 6; d++)
            {
                var n = new CellPos(p.X + Offsets[d].X, p.Y + Offsets[d].Y, p.Z + Offsets[d].Z);
                if (plan.TryGetValue(n, out var nc) && nc.Visible && nc.Kind == kind) continue;
                if (!result.TryGetValue(kind, out var list)) result[kind] = list = [];
                list.Add(new BuildSurfaceFace(p, (BuildFaceDirection)d, shown.Material, KindOf(shown)));
            }
        }
        return result;
    }

    /// <summary>Thins each colour to its share of <paramref name="budget"/> faces (even, deterministic sampling).</summary>
    public static Dictionary<PreviewKind, (List<BuildSurfaceFace> Faces, int Total)> Thin(
        Dictionary<PreviewKind, List<BuildSurfaceFace>> faces, int budget)
    {
        long total = faces.Values.Sum(f => (long)f.Count);
        var result = new Dictionary<PreviewKind, (List<BuildSurfaceFace>, int)>();
        foreach (var (kind, list) in faces)
        {
            int keep = total <= budget ? list.Count : (int)Math.Max(1, list.Count * (long)budget / total);
            if (keep >= list.Count)
            {
                result[kind] = (list, list.Count);
                continue;
            }
            var kept = new List<BuildSurfaceFace>(keep);
            for (int i = 0; i < keep; i++) kept.Add(list[(int)((long)i * list.Count / keep)]);
            result[kind] = (kept, list.Count);
        }
        return result;
    }

    /// <summary>KFS1 pages of at most <paramref name="maxPageBytes"/> bytes for one colour's faces.</summary>
    public static List<byte[]> Pages(IReadOnlyList<BuildSurfaceFace> faces, int total, int maxPageBytes = ShaperProtocol.PreviewPageBytes)
    {
        if (faces.Count == 0) throw new ArgumentException("no faces", nameof(faces));
        int minX = int.MaxValue, minY = int.MaxValue, minZ = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue, maxZ = int.MinValue;
        foreach (var f in faces)
        {
            minX = Math.Min(minX, f.Cell.X); minY = Math.Min(minY, f.Cell.Y); minZ = Math.Min(minZ, f.Cell.Z);
            maxX = Math.Max(maxX, f.Cell.X); maxY = Math.Max(maxY, f.Cell.Y); maxZ = Math.Max(maxZ, f.Cell.Z);
        }
        var box = new CellBox(minX, minY, minZ, maxX - minX + 1, maxY - minY + 1, maxZ - minZ + 1);
        int perPage = (maxPageBytes - HeaderBytes) / FaceBytes;
        var pages = new List<byte[]>();
        for (int offset = 0; offset < faces.Count; offset += perPage)
        {
            int count = Math.Min(perPage, faces.Count - offset);
            var bytes = new byte[HeaderBytes + count * FaceBytes];
            int[] header = [Magic, box.X, box.Y, box.Z, box.SizeX, box.SizeY, box.SizeZ, total, faces.Count, offset, count, 0];
            for (int i = 0; i < header.Length; i++) BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * 4), header[i]);
            for (int i = 0; i < count; i++)
            {
                var f = faces[offset + i];
                var span = bytes.AsSpan(HeaderBytes + i * FaceBytes);
                int index = (f.Cell.X - box.X) + box.SizeX * ((f.Cell.Y - box.Y) + box.SizeY * (f.Cell.Z - box.Z));
                BinaryPrimitives.WriteInt32LittleEndian(span, index);
                span[4] = (byte)((int)f.Direction | ((int)f.Kind << 3));
                span[5] = f.Material;
            }
            pages.Add(bytes);
        }
        return pages;
    }

    /// <summary>Sends a plan's faces as preview pages (one surface per colour) and returns the faces sent per colour.</summary>
    public static Dictionary<PreviewKind, int> Send(OperationContext ctx, IReadOnlyDictionary<CellPos, PlannedCell> plan, int budget) =>
        Send(ctx, plan, budget, null);

    /// <summary>A small red post (three cells tall) on each object an edit removes, from the cell its position is in, so
    /// the preview shows which objects go. Objects have no cells of their own to outline.</summary>
    public static List<BuildSurfaceFace> ObjectMarkers(IEnumerable<CellPos> anchors)
    {
        var result = new List<BuildSurfaceFace>();
        var seen = new HashSet<(CellPos, int)>();
        foreach (var a in anchors.OrderBy(c => c.Z).ThenBy(c => c.Y).ThenBy(c => c.X))
            for (int up = 0; up < MarkerHeight; up++)
            {
                var cell = new CellPos(a.X, a.Y + up, a.Z);
                for (int d = 0; d < 6; d++)
                {
                    if ((d == 2 && up > 0) || (d == 3 && up < MarkerHeight - 1) || !seen.Add((cell, d))) continue;
                    result.Add(new BuildSurfaceFace(cell, (BuildFaceDirection)d, MarkerMaterial, BuildBlockKind.Building));
                }
            }
        return result;
    }

    private const int MarkerHeight = 3;
    private const byte MarkerMaterial = 128;

    /// <summary><see cref="Send(OperationContext, IReadOnlyDictionary{CellPos, PlannedCell}, int)"/> with the
    /// <see cref="ObjectMarkers"/> of removed objects among the red faces.</summary>
    public static Dictionary<PreviewKind, int> Send(OperationContext ctx, IReadOnlyDictionary<CellPos, PlannedCell> plan, int budget,
        IReadOnlyList<BuildSurfaceFace>? removedObjects)
    {
        var sent = new Dictionary<PreviewKind, int>();
        var all = Faces(plan);
        AddRemoved(all, removedObjects);
        foreach (var (kind, (faces, total)) in Thin(all, budget).OrderBy(x => x.Key))
        {
            if (faces.Count == 0) continue;
            foreach (var page in PreviewPages.Split(ctx.Request.Id, Pages(faces, total), kind, ctx.World.CellSize, ctx.World.Origin))
                ctx.Preview(page);
            sent[kind] = faces.Count;
        }
        return sent;
    }

    // ---- perf-mod: faces straight from a dense plan, counted first, so only the kept faces are ever made ----

    private static readonly (int X, int Y, int Z)[] Steps = [(-1, 0, 0), (1, 0, 0), (0, -1, 0), (0, 1, 0), (0, 0, -1), (0, 0, 1)];

    /// <summary>Faces of each colour in planes <paramref name="z0"/>..<paramref name="z1"/> (exclusive, plan-box relative),
    /// added into <paramref name="counts"/> (indexed by <see cref="PreviewKind"/>).</summary>
    internal static void CountFaces(KernelPlan plan, int z0, int z1, Span<long> counts, CancellationToken cancel = default) =>
        WalkFaces(plan, z0, z1, null, counts, cancel);

    /// <summary>The kept faces of planes <paramref name="z0"/>..<paramref name="z1"/>: for each colour, the faces whose
    /// position in the whole plan's (z, y, x, direction) order is one <see cref="Thin"/> keeps, given the faces of that
    /// colour before these planes (<paramref name="before"/>), the colour's total and how many it keeps.</summary>
    internal static List<BuildSurfaceFace>[] EmitFaces(KernelPlan plan, int z0, int z1, long[] before, long[] totals, long[] keep,
        CancellationToken cancel = default)
    {
        var picker = new Picker(before, totals, keep);
        WalkFaces(plan, z0, z1, picker, default, cancel);
        return picker.Kept;
    }

    private sealed class Picker
    {
        public readonly List<BuildSurfaceFace>[] Kept = new List<BuildSurfaceFace>[4];
        private readonly long[] index = new long[4], next = new long[4], i = new long[4], totals, keep;

        public Picker(long[] before, long[] totals, long[] keep)
        {
            this.totals = totals;
            this.keep = keep;
            for (int k = 0; k < 4; k++)
            {
                Kept[k] = [];
                index[k] = before[k];
                if (keep[k] <= 0 || totals[k] <= 0) { next[k] = long.MaxValue; continue; }
                // The first kept index at or after before[k]: floor(i * N / K) >= s exactly when i >= ceil(s * K / N).
                i[k] = (long)(((Int128)before[k] * keep[k] + totals[k] - 1) / totals[k]);
                next[k] = i[k] < keep[k] ? (long)((Int128)i[k] * totals[k] / keep[k]) : long.MaxValue;
            }
        }

        public void Face(int k, in BuildSurfaceFace face)
        {
            if (index[k]++ != next[k]) return;
            Kept[k].Add(face);
            i[k]++;
            next[k] = i[k] < keep[k] ? (long)((Int128)i[k] * totals[k] / keep[k]) : long.MaxValue;
        }
    }

    private static void WalkFaces(KernelPlan plan, int z0, int z1, Picker? picker, Span<long> counts, CancellationToken cancel)
    {
        var b = plan.Box;
        var cells = plan.Entries;
        long sx = b.SizeX, sxy = (long)b.SizeX * b.SizeY;
        int passed = 0;
        for (int z = z0; z < z1; z++)
        {
            cancel.ThrowIfCancellationRequested();
            for (int y = 0; y < b.SizeY; y++, Core.LongWork.Row(ref passed, b.SizeX, cancel))
            {
                long row = z * sxy + y * sx;
                for (int x = 0; x < b.SizeX; x++)
                {
                    ulong e = cells[(int)(row + x)];
                    if (!KernelPlan.VisibleOf(e)) continue;
                    var kind = KernelPlan.KindOf(e);
                    var shown = kind == PreviewKind.Removed ? KernelPlan.BeforeOf(e) : KernelPlan.AfterOf(e);
                    for (int d = 0; d < 6; d++)
                    {
                        int nx = x + Steps[d].X, ny = y + Steps[d].Y, nz = z + Steps[d].Z;
                        if ((uint)nx < (uint)b.SizeX && (uint)ny < (uint)b.SizeY && (uint)nz < (uint)b.SizeZ)
                        {
                            ulong n = cells[(int)(nz * sxy + ny * sx + nx)];
                            if (KernelPlan.VisibleOf(n) && KernelPlan.KindOf(n) == kind) continue;
                        }
                        if (picker is null) counts[(int)kind]++;
                        else picker.Face((int)kind, new BuildSurfaceFace(new CellPos(b.X + x, b.Y + y, b.Z + z), (BuildFaceDirection)d,
                            shown.Material, KindOf(shown)));
                    }
                }
            }
        }
    }

    /// <summary>How many faces of each colour <see cref="Thin"/> keeps for these totals.</summary>
    internal static long[] Keep(ReadOnlySpan<long> totals, int budget)
    {
        long total = 0;
        foreach (long n in totals) total += n;
        var keep = new long[4];
        for (int k = 0; k < 4; k++)
            keep[k] = totals[k] == 0 ? 0 : total <= budget ? totals[k] : Math.Min(totals[k], Math.Max(1, totals[k] * budget / total));
        return keep;
    }

    /// <summary>The thinned faces of a dense plan, the same faces in the same order <see cref="Thin"/> of
    /// <see cref="Faces(IReadOnlyDictionary{CellPos, PlannedCell})"/> gives, without ever listing every face. Pure: runs off
    /// the tick.</summary>
    /// <remarks><paramref name="removedObjects"/>: object markers (<see cref="ObjectMarkers"/>) after the plan's red faces, as
    /// <see cref="AddRemoved"/> puts them, thinned with them.</remarks>
    public static Dictionary<PreviewKind, (List<BuildSurfaceFace> Faces, int Total)> Thinned(KernelPlan plan, int budget,
        CancellationToken cancel = default, IReadOnlyList<BuildSurfaceFace>? removedObjects = null)
    {
        var result = new Dictionary<PreviewKind, (List<BuildSurfaceFace>, int)>();
        int markers = removedObjects?.Count ?? 0;
        if (plan.Count == 0 && markers == 0) return result;
        var totals = new long[4];
        if (plan.Count > 0) CountFaces(plan, 0, plan.Box.SizeZ, totals, cancel);
        totals[(int)PreviewKind.Removed] += markers;
        var keep = Keep(totals, budget);
        var picker = new Picker(new long[4], totals, keep);
        if (plan.Count > 0) WalkFaces(plan, 0, plan.Box.SizeZ, picker, default, cancel);
        for (int i = 0; i < markers; i++) picker.Face((int)PreviewKind.Removed, removedObjects![i]);
        var kept = picker.Kept;
        for (int k = 0; k < 4; k++)
            if (totals[k] > 0) result[(PreviewKind)k] = (kept[k], (int)totals[k]);
        return result;
    }

    /// <summary>A plan's preview as pages ready to send, one surface per colour in colour order, and the faces kept per
    /// colour. <paramref name="touched"/>: a paste shows repainted cells as <see cref="PreviewKind.Touched"/>. Pure: runs off
    /// the tick (capture the grid's cell size and origin on the tick).</summary>
    public static PreviewBatch Build(Dictionary<PreviewKind, (List<BuildSurfaceFace> Faces, int Total)> thinned, uint requestId,
        double cellSize, WorldPosition origin, bool touched = false)
    {
        var pages = new List<ShaperPreviewPage>();
        var sent = new Dictionary<PreviewKind, int>();
        foreach (var (k, (faces, total)) in thinned.OrderBy(x => x.Key))
        {
            if (faces.Count == 0) continue;
            var kind = touched && k == PreviewKind.Repainted ? PreviewKind.Touched : k;
            pages.AddRange(PreviewPages.Split(requestId, Pages(faces, total), kind, cellSize, origin));
            sent[kind] = faces.Count;
        }
        return new PreviewBatch(pages, sent);
    }

    /// <summary>Sends a built preview (tick thread) and returns the faces sent.</summary>
    public static int Send(OperationContext ctx, PreviewBatch batch)
    {
        foreach (var page in batch.Pages) ctx.Preview(page);
        return batch.Faces;
    }

    /// <summary>Puts object markers among a plan's red (removed) faces.</summary>
    public static void AddRemoved(Dictionary<PreviewKind, List<BuildSurfaceFace>> faces, IReadOnlyList<BuildSurfaceFace>? removedObjects)
    {
        if (removedObjects is not { Count: > 0 }) return;
        if (!faces.TryGetValue(PreviewKind.Removed, out var list)) faces[PreviewKind.Removed] = list = [];
        list.AddRange(removedObjects);
    }

    /// <summary>The K3 class code for a cell (building ids 128–255, terrain 1–127, else air).</summary>
    public static BuildBlockKind KindOf(CoreCell c) =>
        // KFS1 ties the class to the material range (building = 128-255), so an id decides it when the cell is air.
        c.Class switch
        {
            CoreClass.Block => BuildBlockKind.Building,
            CoreClass.Terrain => BuildBlockKind.Terrain,
            _ => c.Material >= 128 ? BuildBlockKind.Building : BuildBlockKind.Air,
        };
}

/// <summary>A preview ready to send (perf-mod: built off the tick): its pages, and the faces kept per colour.</summary>
/// <param name="Pages">The pages, colour by colour.</param>
/// <param name="Sent">Faces kept per colour.</param>
public sealed record PreviewBatch(IReadOnlyList<ShaperPreviewPage> Pages, IReadOnlyDictionary<PreviewKind, int> Sent)
{
    /// <summary>Faces kept in all.</summary>
    public int Faces => Sent.Values.Sum();
}
