using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using SCellChange = KilnShaper.Core.CellChange;

namespace KilnShaper.Perf;

/// <summary>Shaper's plan before perf-mod (full 0aeebdc): a Dictionary of planned cells. Kept here only so the harness can
/// time the old and new paths side by side on the same input.</summary>
public sealed class LegacyPlan
{
    public Dictionary<CellPos, PlannedCell> Changes { get; } = [];
    public CellBox Box { get; private set; }

    public static LegacyPlan From(IEnumerable<SCellChange> proposed, CellBox bounds)
    {
        var plan = new LegacyPlan();
        int minX = int.MaxValue, minY = int.MaxValue, minZ = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue, maxZ = int.MinValue;
        foreach (var c in proposed)
        {
            var p = c.Position.ToKiln();
            if (!bounds.Contains(p) || c.Before.Raw == c.After.Raw) continue;
            if (!plan.Changes.TryAdd(p, new PlannedCell(c.Before, c.After))) continue;
            minX = Math.Min(minX, p.X); minY = Math.Min(minY, p.Y); minZ = Math.Min(minZ, p.Z);
            maxX = Math.Max(maxX, p.X); maxY = Math.Max(maxY, p.Y); maxZ = Math.Max(maxZ, p.Z);
        }
        if (plan.Changes.Count > 0) plan.Box = new CellBox(minX, minY, minZ, maxX - minX + 1, maxY - minY + 1, maxZ - minZ + 1);
        return plan;
    }

    public Voxel Edit(CellPos p, Voxel v) => Changes.TryGetValue(p, out var c) && v.Raw == c.Before.Raw ? c.After.ToKiln() : v;

    /// <summary>The old preview: every face listed (OrderBy + six lookups per cell), then thinned.</summary>
    public Dictionary<PreviewKind, (List<BuildSurfaceFace> Faces, int Total)> Thinned(int budget) =>
        ProposedSurface.Thin(ProposedSurface.Faces(Changes), budget);
}

/// <summary>BrushOperation's soft edge before perf-mod: the whole kernel at full strength, then the whole kernel again on a
/// radius-0 sphere for every cell it proposed.</summary>
public static class LegacySoft
{
    public static List<SCellChange> Stroke(KilnShaper.Core.CellVolume volume, KilnShaper.Core.Masks.CellMask mask,
        KilnShaper.Core.Patterns.ICellPattern pattern, KilnShaper.Core.Ops.BrushStroke stroke, string falloff)
    {
        if (falloff == "none" || stroke.Radius == 0) return KilnShaper.Core.Ops.BrushOperations.Stroke(volume, mask, pattern, stroke);
        var candidates = KilnShaper.Core.Ops.BrushOperations.Stroke(volume, mask, pattern, stroke with { Strength = 1 });
        var changes = new List<SCellChange>(candidates.Count);
        foreach (var c in candidates)
        {
            double dx = (double)c.Position.X - stroke.Center.X, dy = (double)c.Position.Y - stroke.Center.Y, dz = (double)c.Position.Z - stroke.Center.Z;
            double t = Math.Clamp(1 - Math.Sqrt(dx * dx + dy * dy + dz * dz) / stroke.Radius, 0, 1);
            double weight = falloff == "smooth" ? t * t * (3 - 2 * t) : t;
            if (weight <= 0) continue;
            changes.AddRange(KilnShaper.Core.Ops.BrushOperations.Stroke(volume, mask, pattern, stroke with
            { Center = c.Position, Radius = 0, Strength = stroke.Strength * weight }));
        }
        return changes;
    }
}
