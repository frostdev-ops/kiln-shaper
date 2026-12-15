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
        var selection = Check(pattern, stroke);
        if (stroke.Strength == 0) return [];
        if (stroke.Kind == BrushKind.Smooth) return EditOperations.Smooth(volume, selection, mask, pattern, stroke.Strength);
        if (stroke.Kind == BrushKind.Flatten) return EditOperations.Flatten(volume, selection, mask, pattern, stroke.FlattenY ?? stroke.Center.Y, stroke.Strength);
        return stroke.Kind == BrushKind.Dig
            ? EditOperations.ComputeTerrain(volume, selection, mask, (p, c) => Sample(volume, pattern, stroke, stroke.Strength, p, c))
            : EditOperations.Compute(volume, selection, mask, (p, c) => Sample(volume, pattern, stroke, stroke.Strength, p, c));
    }

    /// <summary>A brush sample whose strength changes from cell to cell (a soft edge): <paramref name="strengthAt"/> gives each
    /// cell's strength, 0–1 (0 leaves the cell). Each raw sample uses the original snapshot (Smooth never blurs a blurred
    /// neighbour; Flatten keeps the stroke's height). Smooth, Level and Dig then check the whole proposed dab for detached
    /// near-empty components. Raise keeps its low-fill cells so weak dabs can build terrain up gradually.</summary>
    public static List<CellChange> Stroke(CellVolume volume, CellMask mask, ICellPattern pattern, BrushStroke stroke, Func<CellPos, double> strengthAt)
    {
        ArgumentNullException.ThrowIfNull(strengthAt);
        var selection = Check(pattern, stroke);
        if (stroke.Strength == 0) return [];
        Func<CellPos, Cell, double> weight = (p, c) => selection.Contains(p) && mask.Matches(volume, p, c) ? strengthAt(p) : 0;
        Cell Transform(CellPos p, Cell c)
        {
            // A Smooth transfer uses the weaker endpoint, so its net change can differ even when full-strength flows cancel.
            if (stroke.Kind != BrushKind.Smooth && Sample(volume, pattern, stroke, 1, p, c) == c) return c;
            double strength = strengthAt(p);
            if (!(strength > 0)) return c;
            EditOperations.ValidateStrength(strength);
            return Sample(volume, pattern, stroke, strength, p, c, weight);
        }
        return stroke.Kind is BrushKind.Add or BrushKind.Paint or BrushKind.Replace
            ? EditOperations.Compute(volume, selection, mask, Transform)
            : EditOperations.ComputeTerrain(volume, selection, mask, Transform, p => strengthAt(p) > 0);
    }

    private static Selection Check(ICellPattern pattern, BrushStroke stroke)
    {
        ArgumentNullException.ThrowIfNull(stroke); ArgumentNullException.ThrowIfNull(pattern);
        if (!Enum.IsDefined(stroke.Kind)) throw new ArgumentOutOfRangeException(nameof(stroke));
        EditOperations.ValidateStrength(stroke.Strength);
        var selection = Selection.Sphere(stroke.Center, stroke.Radius);
        if (stroke.Kind == BrushKind.Replace && stroke.ReplaceMaterial is null) throw new ArgumentException("Replace needs a source material.", nameof(stroke));
        return selection;
    }

    /// <summary>One cell of a brush sample at <paramref name="strength"/>: the rule every brush kind applies to a cell.</summary>
    internal static Cell Sample(CellVolume volume, ICellPattern pattern, BrushStroke stroke, double strength, CellPos p, Cell c,
        Func<CellPos, Cell, double>? weight = null)
    {
        bool Covered() => strength == 1 || (WeightedPattern.CoordinateHash(p, stroke.Seed) >> 11) * (1.0 / (1UL << 53)) < strength;
        switch (stroke.Kind)
        {
            case BrushKind.Dig:
                if (c.IsAir) return c;
                if (c.Class == MaterialClass.Block) return Covered() ? Cell.Air : c;
                byte remaining = EditOperations.Approach(c.Fill, 0, strength);
                return remaining == 0 ? Cell.Air : Cell.Of(c.Material, remaining);
            case BrushKind.Add:
            {
                if (c.Class == MaterialClass.Block) return c;
                var target = pattern.Sample(p);
                if (target.IsAir) return c;
                if (target.Class == MaterialClass.Block) return c.IsAir && Covered() ? target : c;
                int oldFill = c.IsAir ? 0 : c.Fill;
                byte fill = EditOperations.Approach(oldFill, Math.Max(oldFill, (int)target.Fill), strength);
                return fill == 0 ? c : Cell.Of(c.IsAir ? target.Material : c.Material, fill);
            }
            case BrushKind.Paint:
            case BrushKind.Replace:
            {
                if (c.IsAir || !Covered() || stroke.Kind == BrushKind.Replace && c.Material != stroke.ReplaceMaterial) return c;
                // A brush sweeps over mixed ground and buildings: cells of the other class are skipped, not refused.
                byte material = pattern.Sample(p).Material;
                return material != 0 && (material >= 128) == (c.Class == MaterialClass.Block) ? c.Repaint(material) : c;
            }
            case BrushKind.Smooth: return EditOperations.SmoothCell(volume, pattern, strength, p, c, weight);
            case BrushKind.Flatten: return EditOperations.FlattenCell(pattern, stroke.FlattenY ?? stroke.Center.Y, strength, p, c);
            default: return c;
        }
    }
}
