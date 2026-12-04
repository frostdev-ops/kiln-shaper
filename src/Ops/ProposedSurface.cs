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
            var kind = c.Kind;
            var shown = kind == PreviewKind.Removed ? c.Before : c.After;
            for (int d = 0; d < 6; d++)
            {
                var n = new CellPos(p.X + Offsets[d].X, p.Y + Offsets[d].Y, p.Z + Offsets[d].Z);
                if (plan.TryGetValue(n, out var nc) && nc.Kind == kind) continue;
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
    public static Dictionary<PreviewKind, int> Send(OperationContext ctx, IReadOnlyDictionary<CellPos, PlannedCell> plan, int budget)
    {
        var sent = new Dictionary<PreviewKind, int>();
        foreach (var (kind, (faces, total)) in Thin(Faces(plan), budget).OrderBy(x => x.Key))
        {
            if (faces.Count == 0) continue;
            foreach (var page in PreviewPages.Split(ctx.Request.Id, Pages(faces, total), kind, ctx.World.CellSize, ctx.World.Origin))
                ctx.Preview(page);
            sent[kind] = faces.Count;
        }
        return sent;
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
