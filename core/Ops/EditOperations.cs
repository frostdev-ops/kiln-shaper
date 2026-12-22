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
        ArgumentNullException.ThrowIfNull(volume); ArgumentNullException.ThrowIfNull(selection);
        // A thick shell of anything but a box: the distances are worked out once instead of asking every cell for the whole
        // ball around it (24 cells thick on a 97-cell sphere took over a minute).
        if (selection.Kind != SelectionKind.Cuboid && thickness is > 1 and < byte.MaxValue)
        {
            var b = selection.Bounds;
            if (thickness >= Math.Min(b.SizeX, Math.Min(b.SizeY, b.SizeZ))) return Compute(volume, selection, mask, (_, c) => c);
            var shell = new ShellDistance(selection, ComputeSlab.Clipped(b.Intersect(volume.Bounds)), thickness);
            return Compute(volume, selection, mask, (p, c) => c.IsAir || shell.Within(p) ? c : Cell.Air);
        }
        return Compute(volume, selection, mask, (p, c) => c.IsAir || Boundary(selection, p, thickness) ? c : Cell.Air);
    }
    /// <summary>Adds a layer right on top of what can be seen: blocks and terrain of fill 128 or more. The cell above takes it
    /// when it is empty or holds only a thinner top (fill 1–127, which natural ground often ends in): a layer above that
    /// would float half a metre over the ground. Where the area or the mask leaves that thinner top out (mask=air), the layer
    /// goes on it. A mask that leaves out the empty cells above (mask=ground) leaves the thinner tops too: a cover that only
    /// took those would be patches. Targets stay inside the selection.</summary>
    public static List<CellChange> Overlay(CellVolume volume, Selection selection, CellMask mask, ICellPattern pattern)
    {
        ArgumentNullException.ThrowIfNull(mask);
        CellPos up = new(0, 1, 0), down = new(0, -1, 0);
        bool Matches(CellPos p, CellPos offset) => p.TryOffset(offset, out var q) && mask.Matches(volume, q, volume.GetOrAir(q));
        return Set(volume, selection, mask.And(new((v, p, c) =>
        {
            if (v.GetOrAir(p, down) is not { IsAir: false } below) return false;
            if (!c.IsAir && !(TerrainFragments.NearEmpty(c) && Matches(p, up))) return false;
            return !TerrainFragments.NearEmpty(below) || !(selection.ContainsOffset(p, down) && Matches(p, down));
        })), pattern);
    }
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
    /// <summary>One balanced smoothing pass across the selected ground. Existing terrain keeps its material.
    /// New terrain takes the pattern, and buildings neither give nor receive fill. Strength is 0–1.</summary>
    public static List<CellChange> Smooth(CellVolume volume, Selection selection, CellMask mask, ICellPattern pattern, double strength = 1)
    {
        ValidateStrength(strength); ArgumentNullException.ThrowIfNull(pattern);
        if (strength == 0) return [];
        Func<CellPos, Cell, double> weight = (p, c) => selection.Contains(p) && mask.Matches(volume, p, c) ? strength : 0;
        return ComputeTerrain(volume, selection, mask, (p, c) => SmoothCell(volume, pattern, strength, p, c, weight));
    }

    /// <summary>One sample of <see cref="Smooth"/>. The other endpoint of a transfer must also be editable.</summary>
    internal static Cell SmoothCell(CellVolume volume, ICellPattern pattern, double strength, CellPos p, Cell c,
        Func<CellPos, Cell, double>? weight = null)
    {
        if (c.Class == MaterialClass.Block || strength == 0) return c;
        int old = c.IsAir ? 0 : c.Fill;
        int fill = SurfaceFlow.Fill(volume, p, old, strength, weight);
        if (fill == old) return c;
        if (fill == 0) return Cell.Air;
        return Cell.Of(c.IsAir ? TerrainMaterial(pattern.Sample(p)) : c.Material, (byte)fill);
    }
    /// <summary>Levels terrain to the top of targetY: fills below it and clears above, preserving building occupancy and paint.
    /// Existing terrain keeps its material. Newly filled cells use a terrain pattern. <paramref name="near"/>: only the ground
    /// joined to what was marked.</summary>
    public static List<CellChange> Flatten(CellVolume volume, Selection selection, CellMask mask, ICellPattern pattern, int targetY, double strength = 1,
        NearGround? near = null)
    {
        ValidateStrength(strength); ArgumentNullException.ThrowIfNull(pattern);
        if (strength == 0) return [];
        if (near is not null) mask = mask.And(near.Cells);
        return ComputeTerrain(volume, selection, mask, (p, c) => FlattenCell(pattern, targetY, strength, p, c));
    }
    /// <summary>One cell of <see cref="Flatten"/>.</summary>
    internal static Cell FlattenCell(ICellPattern pattern, int targetY, double strength, CellPos p, Cell c)
    {
        if (c.Class == MaterialClass.Block || strength == 0) return c;
        int oldFill = c.IsAir ? 0 : c.Fill, target = p.Y <= targetY ? 255 : 0;
        if (oldFill == 0 && (target == 0 || strength < 0.01)) return c;
        byte fill = Approach(oldFill, target, strength);
        if (fill == 0) return c.IsAir ? c : Cell.Air;
        return Cell.Of(c.IsAir ? TerrainMaterial(pattern.Sample(p)) : c.Material, fill);
    }
    /// <summary>Raises or lowers each selected column's top terrain by an integer number of cells. Raising fills above
    /// its old top, lowering removes from the top; neither translates the entire ground nor modifies buildings. A partly
    /// filled top (natural ground nearly always ends in one) moves with it, so a smooth slope stays the same slope instead
    /// of turning into steps, and raised ground has no thin layer left inside it. Where nothing may go on top (the area ends
    /// there, or the mask leaves out empty cells), a raise leaves the column as it is. <paramref name="near"/>: the top is the ground
    /// that was marked, not the highest there is.</summary>
    public static List<CellChange> RaiseLower(CellVolume volume, Selection selection, CellMask mask, ICellPattern pattern, int offset,
        NearGround? near = null)
    {
        ArgumentNullException.ThrowIfNull(pattern); ArgumentNullException.ThrowIfNull(mask);
        if (near is not null) mask = mask.And(near.Cells);
        var box = selection.Bounds.Intersect(volume.Bounds);
        if (box.IsEmpty || offset == 0) return [];
        int columns = checked(box.SizeX * box.SizeZ);
        var tops = new int[columns]; var found = new bool[columns];
        foreach (var part in LongWork.Parts(box, ComputeCancel.Token, LongWork.SlowCells))
        foreach (var p in selection.Cells(part))
        {
            if (volume[p].Class != MaterialClass.Terrain || near is not null && !near.Holds(p)) continue;
            int i = (p.Z - box.Z) * box.SizeX + p.X - box.X;
            if (!found[i] || p.Y > tops[i]) { found[i] = true; tops[i] = p.Y; }
        }
        // The lowest cell of each column's partly filled top; top + 1 when the top is whole, or can't move.
        var partial = new int[columns];
        for (int i = 0; i < columns; i++)
        {
            if (i % LongWork.SlowCells == 0) ComputeCancel.Step();
            if (!found[i]) continue;
            int x = box.X + i % box.SizeX, z = box.Z + i / box.SizeX, y = tops[i];
            for (; y >= box.Y; y--)
            {
                var p = new CellPos(x, y, z);
                if (volume[p] is not { Class: MaterialClass.Terrain, Fill: < 255 } c || !selection.Contains(p) || !mask.Matches(volume, p, c)) break;
            }
            bool moves = y == tops[i] || offset < 0 || new CellPos(x, tops[i], z).TryOffset(new(0, 1, 0), out var above) &&
                box.Contains(above) && selection.Contains(above) && mask.Matches(volume, above, volume[above]);
            partial[i] = moves ? y + 1 : tops[i] + 1;
        }
        return Compute(volume, selection, mask, (p, c) =>
        {
            if (c.Class == MaterialClass.Block) return c;
            int i = (p.Z - box.Z) * box.SizeX + p.X - box.X;
            if (!found[i]) return c;
            int top = tops[i], old = c.IsAir ? 0 : c.Fill;
            long from = (long)p.Y - offset; // where this cell's new fill comes from
            if (offset > 0)
            {
                if (p.Y < partial[i] || from > top) return c;
                int fill = from < partial[i] ? 255 : Math.Max(old, volume[new(p.X, (int)from, p.Z)].Fill);
                return fill == old ? c : Cell.Of(c.IsAir ? TerrainMaterial(pattern.Sample(p)) : c.Material, (byte)fill);
            }
            if (p.Y > top || from < partial[i]) return c;
            if (from > top) return Cell.Air;
            int left = Math.Min(old, volume[new(p.X, (int)from, p.Z)].Fill);
            return left == old ? c : left == 0 ? Cell.Air : Cell.Of(c.Material, (byte)left);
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
    /// <summary>Removes sub-isosurface terrain fragments (fill 1–127) that do not touch visible terrain (fill 128+),
    /// buildings, or the read boundary. Connected terrain, buildings, material-only air and components whose support extends
    /// beyond the read snapshot are unchanged. Does not smooth the surface.</summary>
    public static List<CellChange> ClearFragments(CellVolume volume, Selection selection, CellMask mask) =>
        ComputeTerrain(volume, selection, mask, (_, c) => c, emptyCells: false);

    /// <summary>The shape-preserving ground repair (Smooth area, fragments=yes): <see cref="ClearFragments"/>, plus the
    /// material left on empty terrain cells (fill 0) reset the way the game leaves it: an empty cell right above ground
    /// carries that ground's material; an empty cell with a material that touches nothing (no matter in its 26 neighbours,
    /// all of them read) becomes plain air. Other empty cells, buildings, connected terrain and components whose support
    /// extends beyond the read snapshot are unchanged. No fill changes except the removed fragments. Neighbours are judged
    /// after the fragments go, so an empty cell never takes a removed fragment's material.</summary>
    public static List<CellChange> RepairGround(CellVolume volume, Selection selection, CellMask mask)
    {
        ArgumentNullException.ThrowIfNull(volume); ArgumentNullException.ThrowIfNull(selection); ArgumentNullException.ThrowIfNull(mask);
        var fragments = new TerrainFragments(volume.Bounds, p => volume[p]);
        // The repaired neighbour, null beyond the snapshot (unknown).
        Cell? Repaired(CellPos p, CellPos offset)
        {
            if (!p.TryOffset(offset, out var q) || !volume.Bounds.Contains(q)) return null;
            var c = volume[q];
            return TerrainFragments.NearEmpty(c) && selection.Contains(q) && mask.Matches(volume, q, c) && fragments.Detached(q) ? Cell.Air : c;
        }
        return Compute(volume, selection, mask, (p, c) =>
        {
            if (TerrainFragments.NearEmpty(c)) return fragments.Detached(p) ? Cell.Air : c;
            return c.Fill == 0 && c.Material < 128 ? EmptyCellMaterial(p, c, Repaired) : c;
        }, mayChangeAll: false);
    }

    /// <summary>One empty terrain cell (fill 0, material 0–127) of <see cref="RepairGround"/>: the material of the
    /// terrain right below it, plain air when it touches nothing, else unchanged. Never adds fill.</summary>
    internal static Cell EmptyCellMaterial(CellPos p, Cell c, Func<CellPos, CellPos, Cell?> repaired)
    {
        if (repaired(p, Face.Down.Offset()) is { Class: MaterialClass.Terrain } below) return new Cell(below.Material);
        if (c.Material == 0) return c;
        foreach (var offset in AllNeighbours)
            if (repaired(p, offset) is not { IsAir: true }) return c;
        return Cell.Air;
    }

    private static readonly CellPos[] AllNeighbours =
        (from z in Enumerable.Range(-1, 3)
         from y in Enumerable.Range(-1, 3)
         from x in Enumerable.Range(-1, 3)
         where x != 0 || y != 0 || z != 0
         select new CellPos(x, y, z)).ToArray();

    /// <summary>Density edits remove detached fill 1–127 components and multi-layer sub-isosurface fringes from their
    /// proposed result. Neighbours see the whole selection's proposed values, even when Compute visits only one slab. Masks
    /// and zero-strength soft edges stay put.
    /// With <paramref name="emptyCells"/>, a cell the edit empties keeps its material at fill 0, as the game and Kiln leave
    /// it, and an empty cell the edit empties or whose cell below it changes gets <see cref="EmptyCellMaterial"/> of the
    /// result (right above ground: the ground's material; touching nothing: plain air), so <see cref="RepairGround"/>
    /// finds nothing to change there afterwards.</summary>
    internal static List<CellChange> ComputeTerrain(CellVolume volume, Selection selection, CellMask mask,
        Func<CellPos, Cell, Cell> transform, Func<CellPos, bool>? active = null, bool emptyCells = true)
    {
        ArgumentNullException.ThrowIfNull(volume);
        bool Target(CellPos p, Cell c) => selection.Contains(p) && mask.Matches(volume, p, c) && (active?.Invoke(p) ?? true);
        Cell Proposed(CellPos p)
        {
            var c = volume[p];
            return Target(p, c) ? transform(p, c) : c;
        }
        var fragments = new TerrainFragments(volume.Bounds, Proposed);
        // The result at a neighbour (fill and class only matter there), null beyond the snapshot (unknown).
        Cell? Result(CellPos p, CellPos offset)
        {
            if (!p.TryOffset(offset, out var q) || !volume.Bounds.Contains(q)) return null;
            var c = volume[q];
            if (!Target(q, c)) return c;
            var after = transform(q, c);
            return TerrainFragments.NearEmpty(after) && fragments.Detached(q) ? Cell.Air : after;
        }
        var down = Face.Down.Offset();
        return Compute(volume, selection, mask, (p, c) =>
        {
            if (!(active?.Invoke(p) ?? true)) return c;
            var after = transform(p, c);
            if (TerrainFragments.NearEmpty(after) && fragments.Detached(p)) after = Cell.Air;
            if (!emptyCells || after.Fill != 0 || after.Material >= 128) return after;
            if (after == c && (Result(p, down) is not { } below || below == volume[p + down])) return after;
            return EmptyCellMaterial(p, c.Class == MaterialClass.Terrain ? new Cell(c.Material) : after, Result);
        }, mayChangeAll: false);
    }

    internal static List<CellChange> Compute(CellVolume volume, Selection selection, CellMask mask, Func<CellPos, Cell, Cell> transform,
        bool mayChangeAll = true)
    {
        ArgumentNullException.ThrowIfNull(volume); ArgumentNullException.ThrowIfNull(selection); ArgumentNullException.ThrowIfNull(mask);
        var box = selection.Bounds.Intersect(volume.Bounds);
        // perf-mod: inside a slab (ComputeSlab), only the slab's part of the box.
        box = ComputeSlab.Narrow(box);
        // An unmasked fill may change every cell, so it reserves a whole run of changes; masked kernels (replace, walls,
        // overlay, masonry) on a big box usually change few cells and start small instead of reserving 20 B per cell.
        // perf-mod: kernels that change a surface (smooth, flatten) say so and start small too: a 129³ smooth reserved 43 MB
        // for 37k changes.
        // In runs, never one buffer for a whole big box: a server whose free memory is in pieces can't give 60 MB at once.
        var runs = ComputeSlab.Runs;
        int capacity = (int)Math.Min(box.Count, !mayChangeAll || !ReferenceEquals(mask, CellMask.All) ? InitialChangeCapacity
            : runs is null ? box.Count : ComputeSlab.RunCells);
        var changes = new List<CellChange>(capacity);
        int layer = int.MinValue;
        foreach (var part in LongWork.Parts(box, ComputeCancel.Token, LongWork.SlowCells))
        foreach (var p in selection.Cells(part))
        {
            if (p.Z != layer) { layer = p.Z; ComputeCancel.Check(); }
            var before = volume[p];
            if (!mask.Matches(volume, p, before)) continue;
            var after = transform(p, before);
            if (before == after) continue;
            if (runs is not null && changes.Count == ComputeSlab.RunCells)
            {
                runs.Add(changes);
                changes = new List<CellChange>(capacity);
            }
            changes.Add(new(p, before, after));
        }
        ComputeSlab.Ended(changes);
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
    internal static byte Approach(int oldFill, double target, double strength)
    {
        int roundedTarget = (int)Math.Round(target, MidpointRounding.AwayFromZero);
        if (strength <= 0 || oldFill == roundedTarget) return (byte)oldFill;
        int next = (int)Math.Round(oldFill + (target - oldFill) * strength, MidpointRounding.AwayFromZero);
        if (next == oldFill) next += roundedTarget > oldFill ? 1 : -1;
        return (byte)Math.Clamp(next, Math.Min(oldFill, roundedTarget), Math.Max(oldFill, roundedTarget));
    }
    internal static byte TerrainMaterial(Cell cell) => cell.Material is > 0 and < 128 ? cell.Material : throw new ArgumentException("This operation requires a terrain pattern.");
    internal static void ValidateStrength(double strength)
    { if (!double.IsFinite(strength) || strength < 0 || strength > 1) throw new ArgumentOutOfRangeException(nameof(strength)); }
}

/// <summary>How far each cell of a box is from the nearest cell outside a selection, in steps through cell faces (Manhattan
/// distance), up to a thickness: which cells an n-cell shell keeps. One look at each cell and two sweeps along each axis,
/// however thick the shell is.</summary>
internal sealed class ShellDistance
{
    private readonly CellBox box;
    private readonly byte[] steps;
    private readonly int thickness;
    private int swept;

    /// <summary>Works out the distances for the cells of <paramref name="cells"/> (inside the selection's bounds).</summary>
    public ShellDistance(Selection selection, CellBox cells, int thickness)
    {
        if (thickness is <= 0 or >= byte.MaxValue) throw new ArgumentOutOfRangeException(nameof(thickness));
        this.thickness = thickness;
        // Cells outside the bounds are outside the selection, so one layer around them is as good as all of space.
        box = cells.IsEmpty ? cells : Grown(cells, thickness).Intersect(Grown(selection.Bounds, 1));
        steps = box.IsEmpty ? [] : new byte[checked((int)box.Count)];
        int i = 0;
        foreach (var part in LongWork.Parts(box, ComputeCancel.Token, LongWork.SlowCells))
            for (int z = part.Z; z < part.End.Z; z++)
            for (int y = part.Y; y < part.End.Y; y++)
            for (int x = part.X; x < part.End.X; x++, i++)
                steps[i] = selection.Contains(new(x, y, z)) ? (byte)(thickness + 1) : (byte)0;
        for (int row = 0; row < steps.Length; row += box.SizeX) Sweep(row, 1, box.SizeX);
        for (int z = 0; z < box.SizeZ; z++)
        for (int x = 0; x < box.SizeX; x++) Sweep(z * box.SizeX * box.SizeY + x, box.SizeX, box.SizeY);
        for (int i0 = 0, layer = box.SizeX * box.SizeY; i0 < layer && steps.Length > 0; i0++) Sweep(i0, layer, box.SizeZ);
    }

    /// <summary>Whether a selected cell of the box lies in the shell.</summary>
    public bool Within(CellPos p) => steps[box.Index(p)] <= thickness;

    private void Sweep(int first, int stride, int count)
    {
        ComputeCancel.Row(ref swept, count);
        for (int k = 1, i = first + stride; k < count; k++, i += stride)
            if (steps[i] > steps[i - stride] + 1) steps[i] = (byte)(steps[i - stride] + 1);
        for (int k = count - 2, i = first + stride * k; k >= 0; k--, i -= stride)
            if (steps[i] > steps[i + stride] + 1) steps[i] = (byte)(steps[i + stride] + 1);
    }

    private static CellBox Grown(CellBox b, int by) => checked(new(b.X - by, b.Y - by, b.Z - by, b.SizeX + 2 * by, b.SizeY + 2 * by, b.SizeZ + 2 * by));
}

/// <summary>Lets a kernel be stopped while it runs: while one is open on a thread, every whole-area pass on it looks at the
/// token at least once per layer and ends with <see cref="OperationCanceledException"/>. A kernel nobody cancels gives the same
/// result with or without one. Dispose closes it.</summary>
public sealed class ComputeCancel : IDisposable
{
    [ThreadStatic] private static ComputeCancel? current;
    private readonly ComputeCancel? outer;
    private readonly CancellationToken token;

    private ComputeCancel(CancellationToken token, ComputeCancel? outer)
    {
        this.token = token;
        this.outer = outer;
    }

    /// <summary>Opens one on this thread.</summary>
    public static ComputeCancel Open(CancellationToken token) => current = new ComputeCancel(token, current);

    /// <summary>The open one's token; one that never fires when none is open.</summary>
    internal static CancellationToken Token => current?.token ?? default;

    /// <summary>Ends the kernel when its token is canceled.</summary>
    internal static void Check() => current?.token.ThrowIfCancellationRequested();

    /// <summary>A <see cref="LongWork.Step"/> with <see cref="Token"/>.</summary>
    internal static void Step() => LongWork.Step(Token);

    /// <summary>A <see cref="LongWork.Row"/> with <see cref="Token"/>.</summary>
    internal static void Row(ref int passed, int cells) => LongWork.Row(ref passed, cells, Token);

    /// <inheritdoc/>
    public void Dispose()
    {
        if (ReferenceEquals(current, this)) current = outer;
    }
}

/// <summary>perf-mod: one slab of a kernel run on several threads. While a slab is open on a thread, every per-cell kernel
/// (<see cref="EditOperations.Set"/>, <see cref="EditOperations.Smooth"/>, a brush stroke, ...) visits only the slab's part of
/// its box, in the usual z, y, x order; so slabs split along z, run on their own threads over one shared snapshot, give
/// outputs that concatenate (in z order) to exactly the serial output, as long as the kernel made one such pass
/// (<see cref="Calls"/> is 1). A kernel that makes no pass, or several, must be run whole instead. Dispose closes it.
/// <para>With <c>inRuns</c>, a pass hands over its changes in runs of <see cref="RunCells"/> and returns only the last one:
/// <see cref="Joined"/> gives them all, in order.</para></summary>
public sealed class ComputeSlab : IDisposable
{
    /// <summary>The changes in one run: 5 MB, which a server finds even when its free memory is in pieces.</summary>
    public const int RunCells = 1 << 18;

    [ThreadStatic] private static ComputeSlab? current;
    private readonly ComputeSlab? outer;
    private readonly List<List<CellChange>>? runs;
    private List<CellChange>? last;
    private bool closed;

    private ComputeSlab(CellBox clip, bool inRuns, ComputeSlab? outer)
    {
        Clip = clip;
        runs = inRuns ? [] : null;
        this.outer = outer;
    }

    /// <summary>The part of space this slab computes.</summary>
    public CellBox Clip { get; }

    /// <summary>Per-cell passes made on this thread while the slab was open.</summary>
    public int Calls { get; private set; }

    /// <summary>Opens a slab on this thread.</summary>
    public static ComputeSlab Open(CellBox clip, bool inRuns = false)
    {
        var slab = new ComputeSlab(clip, inRuns, current);
        current = slab;
        return slab;
    }

    /// <summary>Everything a kernel run in this slab proposed, in order, given what it returned. Null when that can't be told
    /// (it made several passes, or something of its own out of a pass that came in runs): run it again without runs.</summary>
    public IReadOnlyList<List<CellChange>>? Joined(List<CellChange> returned) =>
        runs is not { Count: > 0 } ? [returned] : Calls == 1 && ReferenceEquals(returned, last) ? [.. runs, returned] : null;

    /// <summary>Where a pass on this thread puts its full runs; null: it returns everything in one list.</summary>
    internal static List<List<CellChange>>? Runs => current?.runs;

    /// <summary>A pass is over and returns <paramref name="changes"/>.</summary>
    internal static void Ended(List<CellChange> changes)
    {
        if (current is { runs: not null } slab) slab.last = changes;
    }

    /// <summary>The part of <paramref name="box"/> the open slab (if any) computes; counts the pass.</summary>
    internal static CellBox Narrow(CellBox box)
    {
        if (current is not { } slab) return box;
        slab.Calls++;
        return box.Intersect(slab.Clip);
    }

    /// <summary><see cref="Narrow"/> without counting a pass: for what a kernel prepares before its one pass.</summary>
    internal static CellBox Clipped(CellBox box) => current is { } slab ? box.Intersect(slab.Clip) : box;

    /// <inheritdoc/>
    public void Dispose()
    {
        if (closed) return;
        closed = true;
        if (ReferenceEquals(current, this)) current = outer;
    }
}
