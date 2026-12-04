using System.Reflection;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Core.Clipboard;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Core.Schematics;
using KilnShaper.Ops;
using CoreCell = KilnShaper.Core.Cell;
using SCellChange = KilnShaper.Core.CellChange;
using SCellVolume = KilnShaper.Core.CellVolume;
using CoreClipboardOps = KilnShaper.Core.Clipboard.ClipboardOperations;

namespace KilnShaper.Perf;

/// <summary>Each stage of a big brush dab and a big Blueprint paste, called directly, timed alone.</summary>
public static class Stages
{
    public sealed record BrushCase(string Name, BrushKind Kind, double Radius, string Falloff = "none", double Strength = 1);

    public static readonly MethodInfo SoftStroke = typeof(BrushOperation).GetMethod("Stroke", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new MissingMethodException("BrushOperation.Stroke");

    public static List<SCellChange> RunStroke(SCellVolume volume, ICellPattern pattern, BrushStroke stroke, string falloff) =>
        (List<SCellChange>)SoftStroke.Invoke(null, [volume, CellMask.All, pattern, stroke, falloff])!;

    public static CellPos Ground(int x, int z) => new(x, (int)Math.Floor(Scenes.Height(x, z)), z);

    public static void Brush(DenseWorld world, BrushCase c, CellPos center)
    {
        string g = c.Name;
        int extent = (int)Math.Ceiling(c.Radius);
        var box = new CellBox(center.X - extent, center.Y - extent, center.Z - extent, extent * 2 + 1, extent * 2 + 1, extent * 2 + 1);
        var readBox = new CellBox(box.X - 1, box.Y - 1, box.Z - 1, box.SizeX + 2, box.SizeY + 2, box.SizeZ + 2);
        Bench.Say($"--- {g}: centre {center}, footprint {box.Count:N0} cells, read box {readBox.Count:N0} cells");
        var voxels = Bench.Run(g, "read box copy (sim of Build.ReadAsync)", () => world.Copy(readBox));
        long lookups0 = world.BlockLookups;
        var volume = Bench.Run(g, "Volume() (no BlockAt: Kiln's voxel tells)", () => KernelOperation.Volume(readBox, voxels, KernelOperation.Asks(world)),
            note: _ => $"BlockAt calls/run {(world.BlockLookups - lookups0) / 7:N0}");
        ICellPattern pattern = c.Kind == BrushKind.Dig ? new SinglePattern(CoreCell.Air)
            : Bench.Run(g, "GroundPattern.Dominant()", () => GroundPattern.Dominant(volume)!);
        var stroke = new BrushStroke(c.Kind, center.ToCore(), c.Radius, c.Strength, null, center.Y, 12345);
        if (c.Falloff != "none")
        {
            var old = Bench.Run(g, $"OLD kernel (falloff {c.Falloff}): kernel again per cell", () => LegacySoft.Stroke(volume, CellMask.All, pattern, stroke, c.Falloff),
                reps: 3, note: r => $"{r.Count:N0} changes");
            var now = RunStroke(volume, pattern, stroke, c.Falloff);
            Bench.Say($"   check soft edge one pass vs old: {(old.SequenceEqual(now) ? "IDENTICAL" : "DIFFERENT")}");
        }
        var proposed = Bench.Run(g, $"{(c.Falloff == "none" ? "" : "NEW ")}kernel (falloff {c.Falloff})", () => RunStroke(volume, pattern, stroke, c.Falloff),
            reps: c.Falloff == "none" ? 5 : 3, note: r => $"{r.Count:N0} changes");
        // perf-mod item 3: kernel + plan on one task, against KernelSlabs' two z slabs on two tasks (the later one joins).
        Bench.Run(g, "kernel + plan: one task", () =>
        {
            using var p = KernelPlan.From(RunStroke(volume, pattern, stroke, c.Falloff), box, pooled: true);
            return p.Count;
        }, reps: 5, note: n => $"{n:N0} changes");
        Bench.Run(g, "kernel + plan: 2 z slabs on 2 tasks", () =>
        {
            int mid = box.Z + box.SizeZ / 2;
            var clips = new[]
            {
                new KilnShaper.Core.CellBox(readBox.X, readBox.Y, readBox.Z, readBox.SizeX, readBox.SizeY, mid - readBox.Z),
                new KilnShaper.Core.CellBox(readBox.X, readBox.Y, mid, readBox.SizeX, readBox.SizeY, readBox.Z + readBox.SizeZ - mid),
            };
            var parts = new List<KilnShaper.Core.CellChange>[2];
            int left = 2;
            var tasks = Enumerable.Range(0, 2).Select(i => Task.Run(() =>
            {
                using (KilnShaper.Core.Ops.ComputeSlab.Open(clips[i])) parts[i] = RunStroke(volume, pattern, stroke, c.Falloff);
                return Interlocked.Decrement(ref left) == 0 ? KernelPlan.From(parts, box, pooled: true) : null;
            })).ToArray();
            Task.WaitAll(tasks);
            using var p = tasks[0].Result ?? tasks[1].Result!;
            return p.Count;
        }, reps: 5, note: n => $"{n:N0} changes");
        var legacy = Bench.Run(g, "OLD plan: Dictionary", () => LegacyPlan.From(proposed, box), note: p => $"plan box {p.Box.Count:N0} cells");
        Bench.Run(g, "NEW plan: dense, pooled", () => { using var p = KernelPlan.From(proposed, box, pooled: true); return p.Count; },
            note: n => $"{n:N0} changes");
        var plan = KernelPlan.From(proposed, box, pooled: true);
        Bench.Run(g, "OLD preview faces: list all + Thin(50k)", () => legacy.Thinned(50_000), note: f => $"{f.Values.Sum(l => l.Total):N0} faces, {f.Values.Sum(l => l.Faces.Count):N0} kept");
        var thin = Bench.Run(g, "NEW preview faces: count + pick (off tick)", () => ProposedSurface.Thinned(plan, 50_000));
        Bench.Run(g, "preview pages (off tick)", () => ProposedSurface.Build(thin, 1, 0.5, default).Pages.Count, note: n => $"{n} pages");
        Bench.Run(g, "OLD job callback: dictionary", () => Callback(world, legacy.Box, legacy.Edit),
            note: n => $"{legacy.Box.Count:N0} cells");
        Bench.Run(g, "NEW job callback: dense index", () => Callback(world, plan.Box, plan.Edit));
        plan.Dispose();
    }

    /// <summary>The job's per-cell callback over a box (reads only; the sim world is not written).</summary>
    public static long Callback(DenseWorld world, CellBox box, Func<CellPos, Voxel, Voxel> edit)
    {
        long changed = 0;
        for (int z = box.Z; z < box.Z + box.SizeZ; z++)
        for (int y = box.Y; y < box.Y + box.SizeY; y++)
        for (int x = box.X; x < box.X + box.SizeX; x++)
        {
            var p = new CellPos(x, y, z);
            var v = world.Get(p);
            if (edit(p, v).Raw != v.Raw) changed++;
        }
        return changed;
    }

    public static byte[] BlueprintBytes(int sx, int sy, int sz, out Voxel[] cells)
    {
        cells = Scenes.Blueprint(sx, sy, sz);
        return new Schematic(sx, sy, sz, cells, [], null, 0.5).ToBytes();
    }

    /// <summary>SchemOperation.Load's decode, step for step (header, Schematic.Read, Kiln voxels to core cells, CellClipboard).</summary>
    public static CellClipboard Decode(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        var header = SchematicHeaders.Read(stream);
        stream.Position = 0;
        var schematic = Schematic.Read(stream);
        var cells = schematic.Cells.ToArray().Select(v => v.IsBuilding ? new CoreCell(v.Raw, true) : new CoreCell(v.Raw)).ToArray();
        _ = header;
        return new CellClipboard(schematic.SizeX, schematic.SizeY, schematic.SizeZ, cells, []);
    }

    public static CellClipboard DecodeNew(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        var schematic = Schematic.Read(stream);
        var src = schematic.Cells;
        var cells = new CoreCell[src.Length];
        for (int i = 0; i < cells.Length; i++) cells[i] = new CoreCell(src[i].Raw, src[i].IsBuilding);
        return CellClipboard.Adopt(schematic.SizeX, schematic.SizeY, schematic.SizeZ, cells, []);
    }

    public static void Paste(DenseWorld world, int sx, int sy, int sz, CellPos at)
    {
        string g = $"paste {sx}x{sy}x{sz}";
        var bytes = BlueprintBytes(sx, sy, sz, out _);
        Bench.Say($"--- {g}: {(long)sx * sy * sz:N0} cells, .kschem {bytes.Length / 1048576.0:F1} MB, at {at}");
        var clipboard = Bench.Run(g, "OLD decode: LINQ map + copying CellClipboard", () => Decode(bytes), reps: 3);
        Bench.Run(g, "NEW decode: one pass, adopted array", () => DecodeNew(bytes), reps: 3);
        Bench.Run(g, "  of which Schematic.Read()", () => { using var s = new MemoryStream(bytes, false); return Schematic.Read(s); }, reps: 3);
        Bench.Run(g, "rotate 90 (CellClipboard.Rotate)", () => clipboard.Rotate(90), reps: 3);
        var box = new CellBox(at.X, at.Y, at.Z, sx, sy, sz);
        var raw = Bench.Run(g, "read box copy (sim of Build.ReadAsync)", () => world.Copy(box), reps: 3);
        long lookups0 = world.BlockLookups;
        var volume = Bench.Run(g, "Volume() (no BlockAt)", () => KernelOperation.Volume(box, raw, KernelOperation.Asks(world)), reps: 3,
            note: _ => $"BlockAt calls/run {(world.BlockLookups - lookups0) / 5:N0}");
        var edit = Bench.Run(g, "core Paste() plan", () => CoreClipboardOps.Paste(volume, clipboard, at.ToCore(), KilnShaper.Core.Clipboard.PasteMode.Replace, false), reps: 3,
            note: e => $"{e.Cells.Count:N0} changes");
        var legacy = Bench.Run(g, "OLD plan: Dictionary", () => LegacyPlan.From(edit.Cells, box), reps: 3);
        var plan = Bench.Run(g, "NEW plan: dense", () => KernelPlan.From(edit.Cells, box), reps: 3, note: p => $"box {p.Box.Count:N0}");
        Bench.Run(g, "OLD preview faces: list all + Thin(50k)", () => legacy.Thinned(50_000), reps: 3,
            note: f => $"{f.Values.Sum(l => l.Total):N0} faces");
        var thin = Bench.Run(g, "NEW preview faces: count + pick", () => ProposedSurface.Thinned(plan, 50_000), reps: 3);
        Bench.Run(g, "preview pages", () => ProposedSurface.Build(thin, 1, 0.5, default).Pages.Count, reps: 3);
        Bench.Run(g, "OLD job callback over read box", () => Callback(world, box, legacy.Edit), reps: 3,
            note: _ => $"{box.Count:N0} cells = {Math.Ceiling(box.Count / 8192.0):N0} ticks at 8192/tick");
        Bench.Run(g, "NEW job callback over changed box", () => Callback(world, plan.Box, plan.Edit), reps: 3, note: _ => $"{plan.Box.Count:N0} cells");
    }
}
