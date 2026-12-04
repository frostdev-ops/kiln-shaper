using KilnShaper.Core.Masks;
using KilnShaper.Core.Patterns;
using KilnShaper.Core.Selections;

namespace KilnShaper.Core.Ops;

/// <summary>Occupied classes excavation may remove; combine with a material mask for per-material filters.</summary>
[Flags]
public enum ExcavationFilter
{
    /// <summary>Remove terrain matter.</summary>
    Terrain = 1,
    /// <summary>Remove occupied building cells, even with zero paint.</summary>
    Blocks = 2,
    /// <summary>Remove both occupied classes.</summary>
    All = Terrain | Blocks,
}

/// <summary>Masonry shapes; round variants use an elliptical cylinder footprint.</summary>
public enum MasonryKind
{
    /// <summary>A filled box.</summary>
    BoxSolid,
    /// <summary>The four side walls of a box.</summary>
    BoxWalls,
    /// <summary>A box floor.</summary>
    BoxFloor,
    /// <summary>A filled vertical cylinder.</summary>
    RoundSolid,
    /// <summary>The vertical boundary of a cylinder.</summary>
    RoundWalls,
    /// <summary>A cylinder floor.</summary>
    RoundFloor,
}

/// <summary>Pure compare-and-write kernels. All masks inspect the original snapshot. Outputs contain unique changed
/// cells only, clipped to the snapshot and selection. Authorization, world writes and undo belong to the mod adapter.</summary>
public static class EditOperations
{
    /// <summary>Writes a coordinate-addressed pattern.</summary>
    public static List<CellChange> Set(CellVolume volume, Selection selection, CellMask mask, ICellPattern pattern)
    { ArgumentNullException.ThrowIfNull(pattern); return Compute(volume, selection, mask, (p, _) => pattern.Sample(p)); }
    /// <summary>Replaces cells selected by a from-material mask.</summary>
    public static List<CellChange> Replace(CellVolume volume, Selection selection, CellMask mask, ICellPattern pattern) => Set(volume, selection, mask, pattern);
    /// <summary>Writes the selection's four horizontal boundary faces (no top or bottom).</summary>
    public static List<CellChange> Walls(CellVolume volume, Selection selection, CellMask mask, ICellPattern pattern) =>
        Set(volume, selection, mask.And(new((_, p, _) => HorizontalBoundary(selection, p))), pattern);
    /// <summary>Writes a one-cell shell including top and bottom.</summary>
    public static List<CellChange> Outline(CellVolume volume, Selection selection, CellMask mask, ICellPattern pattern) =>
        Set(volume, selection, mask.And(new((_, p, _) => Boundary(selection, p, 1))), pattern);
    /// <summary>Writes cells on the selection's lower boundary.</summary>
    public static List<CellChange> Floor(CellVolume volume, Selection selection, CellMask mask, ICellPattern pattern) =>
        Set(volume, selection, mask.And(new((_, p, _) => !selection.ContainsOffset(p, new CellPos(0, -1, 0)))), pattern);
    /// <summary>Writes cells on the selection's upper boundary.</summary>
    public static List<CellChange> Ceiling(CellVolume volume, Selection selection, CellMask mask, ICellPattern pattern) =>
        Set(volume, selection, mask.And(new((_, p, _) => !selection.ContainsOffset(p, new CellPos(0, 1, 0)))), pattern);
    /// <summary>Clears the interior, keeping an n-cell Manhattan-distance shell of the existing material.</summary>
    public static List<CellChange> Hollow(CellVolume volume, Selection selection, CellMask mask, int thickness)
    {
        if (thickness <= 0) throw new ArgumentOutOfRangeException(nameof(thickness));
        return Compute(volume, selection, mask, (p, c) => c.IsAir || Boundary(selection, p, thickness) ? c : Cell.Air);
    }
    /// <summary>Adds a layer to air target cells immediately above occupied cells. Targets stay inside the selection.</summary>
    public static List<CellChange> Overlay(CellVolume volume, Selection selection, CellMask mask, ICellPattern pattern) =>
        Set(volume, selection, mask.And(new((v, p, c) => c.IsAir && !v.GetOrAir(p, new CellPos(0, -1, 0)).IsAir)), pattern);
    /// <summary>Removes occupied cells of selected classes. Any protected target refuses the WHOLE plan by throwing;
    /// the caller can supply a predicate that exempts allowed protected cells for an explicit admin override.</summary>
    public static List<CellChange> Excavate(CellVolume volume, Selection selection, CellMask mask, ExcavationFilter filter = ExcavationFilter.All, Func<CellPos, bool>? isProtected = null)
    {
        if ((filter & ~ExcavationFilter.All) != 0) throw new ArgumentOutOfRangeException(nameof(filter));
        return Compute(volume, selection, mask, (p, c) =>
        {
            bool remove = c.Class == MaterialClass.Block ? (filter & ExcavationFilter.Blocks) != 0 : c.Class == MaterialClass.Terrain && (filter & ExcavationFilter.Terrain) != 0;
            if (!remove) return c;
            if (isProtected?.Invoke(p) == true) throw new InvalidOperationException("The selection includes a protected object.");
            return Cell.Air;
        });
    }
    /// <summary>One seven-point terrain-fill blur, including the original cell. Buildings remain unchanged and do not
    /// contribute terrain fill. Newly occupied terrain takes the pattern material. Strength is 0–1.</summary>
    public static List<CellChange> Smooth(CellVolume volume, Selection selection, CellMask mask, ICellPattern pattern, double strength = 1)
    {
        ValidateStrength(strength); ArgumentNullException.ThrowIfNull(pattern);
        return Compute(volume, selection, mask, (p, c) =>
        {
            if (c.Class == MaterialClass.Block || strength == 0) return c;
            int sum = c.Class == MaterialClass.Terrain ? c.Fill : 0;
            foreach (var d in Faces.Neighbors) { var n = volume.GetOrAir(p, d); if (n.Class == MaterialClass.Terrain) sum += n.Fill; }
            int oldFill = c.IsAir ? 0 : c.Fill;
            byte fill = (byte)Math.Clamp(Math.Round(oldFill + (sum / 7.0 - oldFill) * strength, MidpointRounding.AwayFromZero), 0, 255);
            if (fill == 0) return c.IsAir ? c : Cell.Air;
            byte material = c.IsAir ? TerrainMaterial(pattern.Sample(p)) : c.Material;
            return Cell.Of(material, fill);
        });
    }
    /// <summary>Levels terrain to the top of targetY: fills below it and clears above, preserving building occupancy and paint.
    /// Existing terrain keeps its material. Newly filled cells use a terrain pattern.</summary>
    public static List<CellChange> Flatten(CellVolume volume, Selection selection, CellMask mask, ICellPattern pattern, int targetY, double strength = 1)
    {
        ValidateStrength(strength); ArgumentNullException.ThrowIfNull(pattern);
        return Compute(volume, selection, mask, (p, c) =>
        {
            if (c.Class == MaterialClass.Block || strength == 0) return c;
            int oldFill = c.IsAir ? 0 : c.Fill, target = p.Y <= targetY ? 255 : 0;
            byte fill = Approach(oldFill, target, strength);
            if (fill == 0) return c.IsAir ? c : Cell.Air;
            return Cell.Of(c.IsAir ? TerrainMaterial(pattern.Sample(p)) : c.Material, fill);
        });
    }
    /// <summary>Raises or lowers each selected column's top terrain by an integer number of cells. Raising fills above
    /// its old top, lowering removes from the top; neither translates the entire ground nor modifies buildings.</summary>
    public static List<CellChange> RaiseLower(CellVolume volume, Selection selection, CellMask mask, ICellPattern pattern, int offset)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        var box = selection.Bounds.Intersect(volume.Bounds);
        if (box.IsEmpty || offset == 0) return [];
        int columns = checked(box.SizeX * box.SizeZ);
        var tops = new int[columns]; var found = new bool[columns];
        foreach (var p in selection.Cells(box))
        {
            if (volume[p].Class != MaterialClass.Terrain) continue;
            int i = (p.Z - box.Z) * box.SizeX + p.X - box.X;
            if (!found[i] || p.Y > tops[i]) { found[i] = true; tops[i] = p.Y; }
        }
        return Compute(volume, selection, mask, (p, c) =>
        {
            if (c.Class == MaterialClass.Block) return c;
            int i = (p.Z - box.Z) * box.SizeX + p.X - box.X;
            if (!found[i]) return c;
            int top = tops[i]; long next = (long)top + offset;
            if (offset > 0 && p.Y > top && p.Y <= next) return Cell.Of(TerrainMaterial(pattern.Sample(p)));
            return offset < 0 && p.Y > next && p.Y <= top ? Cell.Air : c;
        });
    }
    /// <summary>Repaints occupied cells of one material class while preserving fill/paint. Cross-class patterns are refused.</summary>
    public static List<CellChange> Tapestry(CellVolume volume, Selection selection, CellMask mask, ICellPattern pattern, MaterialClass materialClass)
    {
        if (materialClass is not (MaterialClass.Terrain or MaterialClass.Block)) throw new ArgumentOutOfRangeException(nameof(materialClass));
        ArgumentNullException.ThrowIfNull(pattern);
        return Compute(volume, selection, mask, (p, c) => c.Class == materialClass ? c.Repaint(pattern.Sample(p).Material) : c);
    }
    /// <summary>Builds only in air, fitting the chosen box/cylinder to the selection bounds, not its previous geometry.
    /// An optional occupied surface cell anchors the shape's low corner immediately above it;
    /// anchoring occurs before clipping and masks. Round variants replace the footprint with an elliptical cylinder.</summary>
    public static List<CellChange> Masonry(CellVolume volume, Selection selection, CellMask mask, ICellPattern pattern, MasonryKind kind, CellPos? surfaceAnchor = null)
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        if (surfaceAnchor is { } anchor)
        {
            if (!volume.Bounds.Contains(anchor) || volume[anchor].IsAir) throw new ArgumentException("The anchor must be an occupied snapshot cell.", nameof(surfaceAnchor));
            selection = selection.Shift(anchor + new CellPos(0, 1, 0) - selection.Bounds.Min);
        }
        selection = kind >= MasonryKind.RoundSolid ? Selection.Cylinder(selection.Bounds) : Selection.Cuboid(selection.Bounds);
        var targets = mask.And(CellMask.Air);
        return kind switch
        {
            MasonryKind.BoxWalls or MasonryKind.RoundWalls => Walls(volume, selection, targets, pattern),
            MasonryKind.BoxFloor or MasonryKind.RoundFloor => Floor(volume, selection, targets, pattern),
            _ => Set(volume, selection, targets, pattern)
        };
    }
    internal static List<CellChange> Compute(CellVolume volume, Selection selection, CellMask mask, Func<CellPos, Cell, Cell> transform)
    {
        ArgumentNullException.ThrowIfNull(volume); ArgumentNullException.ThrowIfNull(selection); ArgumentNullException.ThrowIfNull(mask);
        var box = selection.Bounds.Intersect(volume.Bounds);
        // An unmasked fill may change every cell, so it reserves one output buffer; masked kernels (replace, walls,
        // overlay, masonry) on a big box usually change few cells and start small instead of reserving 20 B per cell.
        var changes = new List<CellChange>((int)(ReferenceEquals(mask, CellMask.All) ? box.Count : Math.Min(box.Count, InitialChangeCapacity)));
        foreach (var p in selection.Cells(box))
        {
            var before = volume[p];
            if (!mask.Matches(volume, p, before)) continue;
            var after = transform(p, before);
            if (before != after) changes.Add(new(p, before, after));
        }
        return changes;
    }
    internal static bool HorizontalBoundary(Selection selection, CellPos p) => !selection.ContainsOffset(p, new CellPos(-1, 0, 0)) || !selection.ContainsOffset(p, new CellPos(1, 0, 0)) || !selection.ContainsOffset(p, new CellPos(0, 0, -1)) || !selection.ContainsOffset(p, new CellPos(0, 0, 1));
    internal static bool Boundary(Selection selection, CellPos p, int thickness)
    {
        if (selection.Kind == SelectionKind.Cuboid)
        {
            var b = selection.Bounds;
            return (long)p.X - b.X < thickness || (long)p.Y - b.Y < thickness || (long)p.Z - b.Z < thickness ||
                (long)b.End.X - 1 - p.X < thickness || (long)b.End.Y - 1 - p.Y < thickness || (long)b.End.Z - 1 - p.Z < thickness;
        }
        // Erosion by a Manhattan ball gives the same n-layer shell for arbitrary selection shapes.
        if (thickness >= Math.Min(selection.Bounds.SizeX, Math.Min(selection.Bounds.SizeY, selection.Bounds.SizeZ))) return true;
        for (int dz = -thickness; dz <= thickness; dz++)
        for (int dy = -(thickness - Math.Abs(dz)); dy <= thickness - Math.Abs(dz); dy++)
        {
            int dx = thickness - Math.Abs(dz) - Math.Abs(dy);
            if (!selection.ContainsOffset(p, new CellPos(dx, dy, dz)) || !selection.ContainsOffset(p, new CellPos(-dx, dy, dz))) return true;
        }
        return false;
    }
    private const int InitialChangeCapacity = 1024;
    /// <summary>Moves a fill byte toward a target by strength (0–1), at least one step when strength is above zero so
    /// repeated weak strokes always finish instead of stalling where the rounded step becomes zero.</summary>
    internal static byte Approach(int oldFill, int target, double strength)
    {
        if (strength <= 0 || oldFill == target) return (byte)oldFill;
        int next = (int)Math.Round(oldFill + (target - oldFill) * strength, MidpointRounding.AwayFromZero);
        if (next == oldFill) next += target > oldFill ? 1 : -1;
        return (byte)Math.Clamp(next, Math.Min(oldFill, target), Math.Max(oldFill, target));
    }
    internal static byte TerrainMaterial(Cell cell) => cell.Material is > 0 and < 128 ? cell.Material : throw new ArgumentException("This operation requires a terrain pattern.");
    internal static void ValidateStrength(double strength)
    { if (!double.IsFinite(strength) || strength < 0 || strength > 1) throw new ArgumentOutOfRangeException(nameof(strength)); }
}
