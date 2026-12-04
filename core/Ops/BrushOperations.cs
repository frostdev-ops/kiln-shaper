using KilnShaper.Core.Masks;
using KilnShaper.Core.Patterns;
using KilnShaper.Core.Selections;

namespace KilnShaper.Core.Ops;

/// <summary>Single-sample brush modes. Grouping a held stroke and rate limiting belong to the server adapter.</summary>
public enum BrushKind
{
    /// <summary>Adds terrain fill or fills air with a building cell.</summary>
    Add,
    /// <summary>Reduces terrain fill or removes a building cell.</summary>
    Dig,
    /// <summary>Blurs terrain fill from the original neighborhood.</summary>
    Smooth,
    /// <summary>Repaints occupied cells without changing their fill or paint; cells of the other material class
    /// (terrain vs building) than the pattern's sample are skipped.</summary>
    Paint,
    /// <summary>Levels terrain to a selected height.</summary>
    Flatten,
    /// <summary>Repaints occupied cells of one source material.</summary>
    Replace,
}

/// <summary>A brush sample in cell units. Radius includes cell centers within the sphere. Strength is 0–1. Discrete
/// material/building changes use deterministic coordinate coverage; terrain fill is interpolated continuously.</summary>
/// <param name="Kind">Brush action.</param>
/// <param name="Center">Absolute center cell.</param>
/// <param name="Radius">Radius in cells, zero for one cell.</param>
/// <param name="Strength">Fill interpolation or discrete coverage fraction, from zero to one.</param>
/// <param name="ReplaceMaterial">Required from-material id for Replace.</param>
/// <param name="FlattenY">Top occupied terrain cell after Flatten; defaults to Center.Y.</param>
/// <param name="Seed">Stable seed for discrete building/material coverage.</param>
public sealed record BrushStroke(BrushKind Kind, CellPos Center, double Radius, double Strength = 1, byte? ReplaceMaterial = null, int? FlattenY = null, ulong Seed = 0);

/// <summary>Pure brush sample kernels. A stroke can be planned repeatedly on newer immutable snapshots.</summary>
public static class BrushOperations
{
    /// <summary>Computes one sphere-shaped brush sample without writing the snapshot.</summary>
    public static List<CellChange> Stroke(CellVolume volume, CellMask mask, ICellPattern pattern, BrushStroke stroke)
    {
        ArgumentNullException.ThrowIfNull(stroke); ArgumentNullException.ThrowIfNull(pattern);
        if (!Enum.IsDefined(stroke.Kind)) throw new ArgumentOutOfRangeException(nameof(stroke));
        EditOperations.ValidateStrength(stroke.Strength);
        var selection = Selection.Sphere(stroke.Center, stroke.Radius);
        if (stroke.Kind == BrushKind.Replace && stroke.ReplaceMaterial is null) throw new ArgumentException("Replace needs a source material.", nameof(stroke));
        if (stroke.Strength == 0) return [];
        if (stroke.Kind == BrushKind.Smooth) return EditOperations.Smooth(volume, selection, mask, pattern, stroke.Strength);
        if (stroke.Kind == BrushKind.Flatten) return EditOperations.Flatten(volume, selection, mask, pattern, stroke.FlattenY ?? stroke.Center.Y, stroke.Strength);
        bool Covered(CellPos p) => stroke.Strength == 1 || (WeightedPattern.CoordinateHash(p, stroke.Seed) >> 11) * (1.0 / (1UL << 53)) < stroke.Strength;
        return EditOperations.Compute(volume, selection, mask, (p, c) =>
        {
            switch (stroke.Kind)
            {
                case BrushKind.Dig:
                    if (c.IsAir) return c;
                    if (c.Class == MaterialClass.Block) return Covered(p) ? Cell.Air : c;
                    byte remaining = EditOperations.Approach(c.Fill, 0, stroke.Strength);
                    return remaining == 0 ? Cell.Air : Cell.Of(c.Material, remaining);
                case BrushKind.Add:
                {
                    if (c.Class == MaterialClass.Block) return c;
                    var target = pattern.Sample(p);
                    if (target.IsAir) return c;
                    if (target.Class == MaterialClass.Block) return c.IsAir && Covered(p) ? target : c;
                    int oldFill = c.IsAir ? 0 : c.Fill;
                    byte fill = EditOperations.Approach(oldFill, Math.Max(oldFill, (int)target.Fill), stroke.Strength);
                    return fill == 0 ? c : Cell.Of(c.IsAir ? target.Material : c.Material, fill);
                }
                case BrushKind.Paint:
                case BrushKind.Replace:
                {
                    if (c.IsAir || !Covered(p) || stroke.Kind == BrushKind.Replace && c.Material != stroke.ReplaceMaterial) return c;
                    // A brush sweeps over mixed ground and buildings: cells of the other class are skipped, not refused.
                    byte material = pattern.Sample(p).Material;
                    return material != 0 && (material >= 128) == (c.Class == MaterialClass.Block) ? c.Repaint(material) : c;
                }
                default: return c;
            }
        });
    }
}
