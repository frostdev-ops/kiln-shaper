using System.Diagnostics;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Core.Clipboard;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Core.Selections;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using CoreCell = KilnShaper.Core.Cell;
using CoreClass = KilnShaper.Core.MaterialClass;
using SCellBox = KilnShaper.Core.CellBox;
using SCellChange = KilnShaper.Core.CellChange;
using SCellPos = KilnShaper.Core.CellPos;
using SCellVolume = KilnShaper.Core.CellVolume;
using PasteMode = KilnShaper.Core.Clipboard.PasteMode;

namespace KilnShaper.Perf;

/// <summary>A plan as flat arrays over its box instead of Dictionary&lt;CellPos, PlannedCell&gt;: one ulong per cell of the box
/// (0: unchanged; else before raw | after raw &lt;&lt; 16 | before occupied &lt;&lt; 32 | after occupied &lt;&lt; 33 | 1 &lt;&lt; 40).
/// The job's callback is an index and an array read; neighbours for the preview faces are index steps.</summary>
public sealed class DensePlan
{
    public CellBox Box { get; init; }
    public ulong[] Cells { get; init; } = [];
    public int Count, Added, Removed, Repainted;
    private const ulong Mark = 1UL << 40;

    public static ulong Pack(CoreCell before, CoreCell after) =>
        before.Raw | (ulong)after.Raw << 16 | (before.BlockOccupied ? 1UL << 32 : 0) | (after.BlockOccupied ? 1UL << 33 : 0) | Mark;
    public static CoreCell Before(ulong e) => new((ushort)e, (e & 1UL << 32) != 0);
    public static CoreCell After(ulong e) => new((ushort)(e >> 16), (e & 1UL << 33) != 0);
    public static PreviewKind KindOf(ulong e) => new PlannedCell(Before(e), After(e)).Kind;

    public long IndexOf(int x, int y, int z) => ((long)(z - Box.Z) * Box.SizeY + (y - Box.Y)) * Box.SizeX + (x - Box.X);

    /// <summary>KernelPlan.From's rules (clip to bounds, drop raw-identical, first proposal wins) into arrays over the changes' box.</summary>
    public static DensePlan From(List<SCellChange> proposed, CellBox bounds)
    {
        int minX = int.MaxValue, minY = int.MaxValue, minZ = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue, maxZ = int.MinValue;
        foreach (var c in proposed)
        {
            var p = c.Position;
            if (!bounds.Contains(new CellPos(p.X, p.Y, p.Z)) || c.Before.Raw == c.After.Raw) continue;
            minX = Math.Min(minX, p.X); minY = Math.Min(minY, p.Y); minZ = Math.Min(minZ, p.Z);
            maxX = Math.Max(maxX, p.X); maxY = Math.Max(maxY, p.Y); maxZ = Math.Max(maxZ, p.Z);
        }
        if (minX == int.MaxValue) return new DensePlan();
        var plan = new DensePlan { Box = new CellBox(minX, minY, minZ, maxX - minX + 1, maxY - minY + 1, maxZ - minZ + 1) };
        var cells = new ulong[plan.Box.Count];
        plan = new DensePlan { Box = plan.Box, Cells = cells };
        foreach (var c in proposed)
        {
            var p = c.Position;
            if (!bounds.Contains(new CellPos(p.X, p.Y, p.Z)) || c.Before.Raw == c.After.Raw) continue;
            long i = plan.IndexOf(p.X, p.Y, p.Z);
            if (cells[i] != 0) continue;
            cells[i] = Pack(c.Before, c.After);
            plan.Tally(cells[i]);
        }
        return plan;
    }

    public void Tally(ulong e)
    {
        Count++;
        switch (KindOf(e)) { case PreviewKind.Added: Added++; break; case PreviewKind.Removed: Removed++; break; default: Repainted++; break; }
    }

    public Voxel Edit(CellPos p, Voxel v)
    {
        if ((uint)(p.X - Box.X) >= (uint)Box.SizeX || (uint)(p.Y - Box.Y) >= (uint)Box.SizeY || (uint)(p.Z - Box.Z) >= (uint)Box.SizeZ) return v;
        ulong e = Cells[IndexOf(p.X, p.Y, p.Z)];
        return e != 0 && v.Raw == (ushort)e ? new Voxel((ushort)(e >> 16)) : v;
    }

    private static readonly (int X, int Y, int Z)[] Offsets = [(-1, 0, 0), (1, 0, 0), (0, -1, 0), (0, 1, 0), (0, 0, -1), (0, 0, 1)];

    /// <summary>ProposedSurface.Faces from the arrays, z-slabs in parallel (<paramref name="parallel"/>), concatenated in z,y,x order:
    /// the same faces in the same order.</summary>
    public Dictionary<PreviewKind, List<BuildSurfaceFace>> Faces(bool parallel)
    {
        var result = new Dictionary<PreviewKind, List<BuildSurfaceFace>>();
        if (Count == 0) return result;
        int slabs = parallel ? Math.Min(Box.SizeZ, Environment.ProcessorCount * 2) : 1;
        var parts = new Dictionary<PreviewKind, List<BuildSurfaceFace>>[slabs];
        void Slab(int s)
        {
            int z0 = Box.Z + (int)((long)Box.SizeZ * s / slabs), z1 = Box.Z + (int)((long)Box.SizeZ * (s + 1) / slabs);
            var part = parts[s] = [];
            for (int z = z0; z < z1; z++)
            for (int y = Box.Y; y < Box.Y + Box.SizeY; y++)
            {
                long row = IndexOf(Box.X, y, z);
                for (int x = Box.X; x < Box.X + Box.SizeX; x++)
                {
                    ulong e = Cells[row + (x - Box.X)];
                    if (e == 0) continue;
                    var kind = KindOf(e);
                    var shown = kind == PreviewKind.Removed ? Before(e) : After(e);
                    for (int d = 0; d < 6; d++)
                    {
                        int nx = x + Offsets[d].X, ny = y + Offsets[d].Y, nz = z + Offsets[d].Z;
                        if ((uint)(nx - Box.X) < (uint)Box.SizeX && (uint)(ny - Box.Y) < (uint)Box.SizeY && (uint)(nz - Box.Z) < (uint)Box.SizeZ)
                        {
                            ulong n = Cells[IndexOf(nx, ny, nz)];
                            if (n != 0 && KindOf(n) == kind) continue;
                        }
                        if (!part.TryGetValue(kind, out var list)) part[kind] = list = [];
                        list.Add(new BuildSurfaceFace(new CellPos(x, y, z), (BuildFaceDirection)d, shown.Material, ProposedSurface.KindOf(shown)));
                    }
                }
            }
        }
        if (parallel) Parallel.For(0, slabs, Slab); else Slab(0);
        foreach (var part in parts)
            foreach (var (kind, list) in part)
            {
                if (!result.TryGetValue(kind, out var all)) result[kind] = all = [];
                all.AddRange(list);
            }
        return result;
    }
}

public static class Proto
{
    /// <summary>The brush kernel split into z-slabs, one per worker (ComputeSlab), joined in slab order.</summary>
    public static List<SCellChange> ParallelStroke(SCellVolume volume, CellMask mask, ICellPattern pattern, BrushStroke stroke, int slabs)
    {
        var sel = Selection.Sphere(stroke.Center, stroke.Radius);
        var box = sel.Bounds.Intersect(volume.Bounds);
        var parts = new List<SCellChange>[slabs];
        Parallel.For(0, slabs, s =>
        {
            int z0 = box.Z + (int)((long)box.SizeZ * s / slabs), z1 = box.Z + (int)((long)box.SizeZ * (s + 1) / slabs);
            using var slab = ComputeSlab.Open(new SCellBox(box.X, box.Y, z0, box.SizeX, box.SizeY, z1 - z0));
            parts[s] = BrushOperations.Stroke(volume, mask, pattern, stroke);
        });
        var all = new List<SCellChange>(parts.Sum(p => p.Count));
        foreach (var p in parts) all.AddRange(p);
        return all;
    }

    /// <summary>One brush sample's per-cell rule at <paramref name="strength"/> (BrushOperations/EditOperations, inlined): what
    /// BrushOperation's soft edge gets by running the WHOLE kernel on a radius-0 sphere for every candidate cell.</summary>
    public static CoreCell Sample(SCellVolume volume, ICellPattern pattern, BrushStroke stroke, double strength, SCellPos p, CoreCell c)
    {
        if (strength == 0) return c;
        bool Covered() => strength == 1 || (WeightedPattern.CoordinateHash(p, stroke.Seed) >> 11) * (1.0 / (1UL << 53)) < strength;
        switch (stroke.Kind)
        {
            case BrushKind.Dig:
                if (c.IsAir) return c;
                if (c.Class == CoreClass.Block) return Covered() ? CoreCell.Air : c;
                byte remaining = EditOperations.Approach(c.Fill, 0, strength);
                return remaining == 0 ? CoreCell.Air : CoreCell.Of(c.Material, remaining);
            case BrushKind.Add:
            {
                if (c.Class == CoreClass.Block) return c;
                var target = pattern.Sample(p);
                if (target.IsAir) return c;
                if (target.Class == CoreClass.Block) return c.IsAir && Covered() ? target : c;
                int oldFill = c.IsAir ? 0 : c.Fill;
                byte fill = EditOperations.Approach(oldFill, Math.Max(oldFill, (int)target.Fill), strength);
                return fill == 0 ? c : CoreCell.Of(c.IsAir ? target.Material : c.Material, fill);
            }
            case BrushKind.Paint:
            case BrushKind.Replace:
            {
                if (c.IsAir || !Covered() || stroke.Kind == BrushKind.Replace && c.Material != stroke.ReplaceMaterial) return c;
                byte material = pattern.Sample(p).Material;
                return material != 0 && (material >= 128) == (c.Class == CoreClass.Block) ? c.Repaint(material) : c;
            }
            case BrushKind.Smooth:
            {
                if (c.Class == CoreClass.Block) return c;
                int sum = c.Class == CoreClass.Terrain ? c.Fill : 0;
                foreach (var d in KilnShaper.Core.Faces.Neighbors) { var n = volume.GetOrAir(p, d); if (n.Class == CoreClass.Terrain) sum += n.Fill; }
                int oldFill = c.IsAir ? 0 : c.Fill;
                byte fill = (byte)Math.Clamp(Math.Round(oldFill + (sum / 7.0 - oldFill) * strength, MidpointRounding.AwayFromZero), 0, 255);
                if (fill == 0) return c.IsAir ? c : CoreCell.Air;
                byte material = c.IsAir ? EditOperations.TerrainMaterial(pattern.Sample(p)) : c.Material;
                return CoreCell.Of(material, fill);
            }
            case BrushKind.Flatten:
            {
                if (c.Class == CoreClass.Block) return c;
                int oldFill = c.IsAir ? 0 : c.Fill, target = p.Y <= (stroke.FlattenY ?? stroke.Center.Y) ? 255 : 0;
                byte fill = EditOperations.Approach(oldFill, target, strength);
                if (fill == 0) return c.IsAir ? c : CoreCell.Air;
                return CoreCell.Of(c.IsAir ? EditOperations.TerrainMaterial(pattern.Sample(p)) : c.Material, fill);
            }
            default: return c;
        }
    }

    /// <summary>The soft edge in one pass, no per-cell allocation, z-slabs in parallel: the same changes in the same order.</summary>
    public static List<SCellChange> SoftDirect(SCellVolume volume, CellMask mask, ICellPattern pattern, BrushStroke stroke, string falloff, int slabs)
    {
        var sel = Selection.Sphere(stroke.Center, stroke.Radius);
        var box = sel.Bounds.Intersect(volume.Bounds);
        var parts = new List<SCellChange>[slabs];
        void Slab(int s)
        {
            int z0 = box.Z + (int)((long)box.SizeZ * s / slabs), z1 = box.Z + (int)((long)box.SizeZ * (s + 1) / slabs);
            var list = parts[s] = new List<SCellChange>(1024);
            foreach (var p in sel.Cells(new SCellBox(box.X, box.Y, z0, box.SizeX, box.SizeY, z1 - z0)))
            {
                var c = volume[p];
                if (!mask.Matches(volume, p, c) || Sample(volume, pattern, stroke, 1, p, c) == c) continue;
                double dx = (double)p.X - stroke.Center.X, dy = (double)p.Y - stroke.Center.Y, dz = (double)p.Z - stroke.Center.Z;
                double t = Math.Clamp(1 - Math.Sqrt(dx * dx + dy * dy + dz * dz) / stroke.Radius, 0, 1);
                double weight = falloff == "smooth" ? t * t * (3 - 2 * t) : t;
                if (weight <= 0) continue;
                var after = Sample(volume, pattern, stroke, stroke.Strength * weight, p, c);
                if (after != c) list.Add(new(p, c, after));
            }
        }
        if (slabs > 1) Parallel.For(0, slabs, Slab); else Slab(0);
        var all = new List<SCellChange>(parts.Sum(p => p.Count));
        foreach (var p in parts) all.AddRange(p);
        return all;
    }

    /// <summary>KernelOperation.Volume with the BlockAt asks split out: the mapping runs on workers; only the asks (the first
    /// OccupancyLookups building cells with zero paint, in index order, as now) stay on the tick.</summary>
    public static SCellVolume ParallelVolume(CellBox box, Voxel[] cells, Func<CellPos, bool?> occupied, out int asks)
    {
        var mapped = new CoreCell[cells.Length];
        int chunks = Environment.ProcessorCount * 2;
        var unknown = new List<int>[chunks];
        Parallel.For(0, chunks, k =>
        {
            int from = (int)((long)cells.Length * k / chunks), to = (int)((long)cells.Length * (k + 1) / chunks);
            var u = unknown[k] = [];
            for (int i = from; i < to; i++)
            {
                var v = cells[i];
                if (v.IsBuilding && v.Fill == 0) { u.Add(i); mapped[i] = v.ToCore(true); }
                else mapped[i] = v.ToCore(v.IsBuilding);
            }
        });
        asks = 0;
        // The tick-thread part: Build.BlockAt per unknown cell, capped as now.
        foreach (var u in unknown)
            foreach (int i in u)
            {
                if (asks >= KernelOperation.OccupancyLookups) break;
                asks++;
                var p = new CellPos(box.X + i % box.SizeX, box.Y + i / box.SizeX % box.SizeY, box.Z + i / (box.SizeX * box.SizeY));
                mapped[i] = cells[i].ToCore(occupied(p) ?? true);
            }
        return new SCellVolume(box.ToCore(), mapped);
    }

    /// <summary>core ClipboardOperations.Paste (Replace/Merge, air or not, no mask) written straight into a DensePlan over the
    /// paste box, z-slabs in parallel.</summary>
    public static DensePlan DensePaste(SCellVolume volume, CellClipboard clipboard, CellPos origin, PasteMode mode, bool includeAir)
    {
        var b = clipboard.Bounds;
        var box = new CellBox(origin.X, origin.Y, origin.Z, b.SizeX, b.SizeY, b.SizeZ);
        var cells = new ulong[box.Count];
        var plan = new DensePlan { Box = box, Cells = cells };
        int slabs = Math.Min(b.SizeZ, Environment.ProcessorCount * 2);
        var tallies = new (int Count, int Added, int Removed, int Repainted)[slabs];
        var src = clipboard.Cells.ToArray(); var inc = clipboard.Included.ToArray(); // spans can't cross into lambdas
        Parallel.For(0, slabs, s =>
        {
            int z0 = (int)((long)b.SizeZ * s / slabs), z1 = (int)((long)b.SizeZ * (s + 1) / slabs);
            var t = new DensePlan { Box = box, Cells = cells };
            for (int z = z0; z < z1; z++)
            for (int y = 0; y < b.SizeY; y++)
            for (int x = 0; x < b.SizeX; x++)
            {
                int i = (z * b.SizeY + y) * b.SizeX + x; var cell = src[i];
                if (!inc[i] || !includeAir && cell.IsAir) continue;
                var p = new SCellPos(origin.X + x, origin.Y + y, origin.Z + z);
                var before = volume[p];
                if (mode == PasteMode.Merge && !before.IsAir) continue;
                if (before != cell && before.Raw != cell.Raw) { cells[i] = DensePlan.Pack(before, cell); t.Tally(cells[i]); }
            }
            tallies[s] = (t.Count, t.Added, t.Removed, t.Repainted);
        });
        foreach (var t in tallies) { plan.Count += t.Count; plan.Added += t.Added; plan.Removed += t.Removed; plan.Repainted += t.Repainted; }
        return plan;
    }

    private static void Same<T>(string what, IReadOnlyList<T> a, IReadOnlyList<T> b)
    {
        bool same = a.Count == b.Count && a.SequenceEqual(b);
        Bench.Say($"   check {what}: {(same ? "IDENTICAL" : $"DIFFERENT ({a.Count:N0} vs {b.Count:N0})")}");
    }

    private static void SameFaces(string what, Dictionary<PreviewKind, List<BuildSurfaceFace>> a, Dictionary<PreviewKind, List<BuildSurfaceFace>> b)
    {
        bool same = a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var l) && l.SequenceEqual(kv.Value));
        Bench.Say($"   check {what}: {(same ? "IDENTICAL" : "DIFFERENT")}");
    }

    public static void Run(DenseWorld world, TickLoop loop, Stages.BrushCase dig, Stages.BrushCase soft, Stages.BrushCase smooth, CellPos spot)
    {
        Scenes.Build(world);
        int slabs = Environment.ProcessorCount * 2;
        Bench.Say($"=== prototypes ({Environment.ProcessorCount} cores, {slabs} slabs)");
        foreach (var c in new[] { dig, smooth, soft })
        {
            string g = "proto " + c.Name;
            int extent = (int)Math.Ceiling(c.Radius);
            var box = new CellBox(spot.X - extent, spot.Y - extent, spot.Z - extent, extent * 2 + 1, extent * 2 + 1, extent * 2 + 1);
            var readBox = new CellBox(box.X - 1, box.Y - 1, box.Z - 1, box.SizeX + 2, box.SizeY + 2, box.SizeZ + 2);
            var voxels = world.Copy(readBox);
            var volume = KernelOperation.Volume(readBox, voxels, world.BlockOccupied);
            Bench.Run(g, "Volume() parallel, BlockAt kept serial", () => ParallelVolume(readBox, voxels, world.BlockOccupied, out _));
            ICellPattern pattern = c.Kind == BrushKind.Dig ? new SinglePattern(CoreCell.Air) : GroundPattern.Dominant(volume)!;
            var stroke = new BrushStroke(c.Kind, spot.ToCore(), c.Radius, c.Strength, null, spot.Y, 12345);
            var serial = Stages.RunStroke(volume, pattern, stroke, c.Falloff);
            List<SCellChange> fast;
            if (c.Falloff == "none")
            {
                fast = Bench.Run(g, $"kernel Parallel.For {slabs} z-slabs", () => ParallelStroke(volume, CellMask.All, pattern, stroke, slabs));
            }
            else
            {
                Bench.Run(g, "soft edge one pass, 1 thread", () => SoftDirect(volume, CellMask.All, pattern, stroke, c.Falloff, 1));
                fast = Bench.Run(g, $"soft edge one pass, {slabs} z-slabs", () => SoftDirect(volume, CellMask.All, pattern, stroke, c.Falloff, slabs));
            }
            Same("kernel output vs current", fast, serial);
            var dense = Bench.Run(g, "DensePlan.From() (arrays)", () => DensePlan.From(fast, box), note: p => $"{p.Cells.Length * 8 / 1048576.0:F1} MB array");
            var plan = LegacyPlan.From(serial, box);
            Bench.Say($"   check plan: count {dense.Count:N0} vs {plan.Changes.Count:N0}, box {dense.Box} vs {plan.Box}");
            var facesOld = ProposedSurface.Faces(plan.Changes);
            Bench.Run(g, "faces from DensePlan, 1 thread", () => dense.Faces(false));
            var facesNew = Bench.Run(g, $"faces from DensePlan, {slabs} z-slabs", () => dense.Faces(true));
            SameFaces("faces vs current", facesNew, facesOld);
            Bench.Run(g, "job callback over plan box (DensePlan)", () => Stages.Callback(world, dense.Box, dense.Edit));
        }

        // The big paste.
        string pg = "proto paste 4.19M";
        var bytes = Stages.BlueprintBytes(160, 100, 262, out _);
        var clipboard = Stages.Decode(bytes);
        var at = new CellPos(180, 80, 90);
        var pbox = new CellBox(at.X, at.Y, at.Z, 160, 100, 262);
        var raw = world.Copy(pbox);
        var pvol = Bench.Run(pg, "Volume() parallel, BlockAt kept serial", () => ParallelVolume(pbox, raw, world.BlockOccupied, out _), reps: 3,
            note: _ => "65,536 asks still serial");
        var pdense = Bench.Run(pg, $"paste plan straight into DensePlan, {slabs} z-slabs", () => DensePaste(pvol, clipboard, at, PasteMode.Replace, false), reps: 3,
            note: p => $"{p.Count:N0} changes, {p.Cells.Length * 8 / 1048576.0:F0} MB array");
        var coreEdit = CoreClipboardOps(pvol, clipboard, at);
        var pplan = LegacyPlan.From(coreEdit.Cells, pbox);
        Bench.Say($"   check paste plan: count {pdense.Count:N0} vs {pplan.Changes.Count:N0}");
        var pfacesNew = Bench.Run(pg, $"faces from DensePlan, {slabs} z-slabs", () => pdense.Faces(true), reps: 3, note: f => $"{f.Values.Sum(l => l.Count):N0} faces");
        Bench.Run(pg, "faces from DensePlan, 1 thread", () => pdense.Faces(false), reps: 3);
        var pfacesOld = ProposedSurface.Faces(pplan.Changes);
        // The dense plan's box is the paste box, the dictionary plan's box the changes' box; faces don't depend on it.
        SameFaces("paste faces vs current", pfacesNew, pfacesOld);
        Bench.Run(pg, "job callback over read box (DensePlan)", () => Stages.Callback(world, pbox, pdense.Edit), reps: 3);
        Bench.Run(pg, "rotate 90, parallel z", () => ParallelRotate(clipboard), reps: 3);
        Bench.Run(pg, "decode, direct map (no LINQ, one copy)", () => DirectDecode(bytes), reps: 3);
    }

    private static ClipboardEdit CoreClipboardOps(SCellVolume v, CellClipboard c, CellPos at) =>
        KilnShaper.Core.Clipboard.ClipboardOperations.Paste(v, c, at.ToCore(), PasteMode.Replace, false);

    /// <summary>CellClipboard.QuarterTurn's cell loop on workers (cells only; props are few).</summary>
    public static (CoreCell[] Cells, bool[] Included) ParallelRotate(CellClipboard c)
    {
        var b = c.Bounds; var src = c.Cells.ToArray(); var inc = c.Included.ToArray();
        var outCells = new CoreCell[src.Length]; var outInc = new bool[src.Length];
        var nb = new SCellBox(0, 0, 0, b.SizeZ, b.SizeY, b.SizeX);
        Parallel.For(0, b.SizeZ, z =>
        {
            for (int y = 0; y < b.SizeY; y++)
            for (int x = 0; x < b.SizeX; x++)
            {
                int s = (z * b.SizeY + y) * b.SizeX + x;
                int t = ((b.SizeX - 1 - x) * nb.SizeY + y) * nb.SizeX + z;
                outCells[t] = src[s]; outInc[t] = inc[s];
            }
        });
        return (outCells, outInc);
    }

    public static CellClipboard DirectDecode(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        var schematic = Schematic.Read(stream);
        var src = schematic.Cells;
        var cells = new CoreCell[src.Length];
        for (int i = 0; i < cells.Length; i++) { var v = src[i]; cells[i] = new CoreCell(v.Raw, v.IsBuilding); }
        return new CellClipboard(schematic.SizeX, schematic.SizeY, schematic.SizeZ, cells, []);
    }
}
