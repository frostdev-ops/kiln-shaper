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
        if (strength == 0) return [];
        return ComputeTerrain(volume, selection, mask, (p, c) => SmoothCell(volume, pattern, strength, p, c));
    }
    /// <summary>One cell of <see cref="Smooth"/>.</summary>
    internal static Cell SmoothCell(CellVolume volume, ICellPattern pattern, double strength, CellPos p, Cell c)
    {
        if (c.Class == MaterialClass.Block || strength == 0) return c;
        int sum = c.Class == MaterialClass.Terrain ? c.Fill : 0;
        int solidFaces = 0, solidFacesInBrick = 0;
        int bx = p.X >> 3, by = p.Y >> 3, bz = p.Z >> 3;
        foreach (var d in Faces.Neighbors)
        {
            var n = volume.GetOrAir(p, d);
            if (n.Class == MaterialClass.Terrain)
            {
                sum += n.Fill;
                if (n.Fill >= 128)
                {
                    solidFaces++;
                    if (p.TryOffset(d, out var np) && (np.X >> 3) == bx && (np.Y >> 3) == by && (np.Z >> 3) == bz)
                        solidFacesInBrick++;
                }
            }
        }
        int oldFill = c.IsAir ? 0 : c.Fill;
        double target = sum / 7.0;
        if (oldFill == 0)
        {
            if (solidFaces <= 1 || strength < 0.01) return c;
            if ((int)Math.Round(target * strength, MidpointRounding.AwayFromZero) <= 0) return c;
        }
        else if (oldFill < 128 && (solidFaces <= 1 || solidFacesInBrick == 0))
        {
            target = 0;
        }
        byte fill = Approach(oldFill, target, strength);
        if (oldFill == 0 && fill < 128 && solidFacesInBrick == 0) return c;
        if (fill == 0) return c.IsAir ? c : Cell.Air;
        byte material = c.IsAir ? TerrainMaterial(pattern.Sample(p)) : c.Material;
        return Cell.Of(material, fill);
    }
    /// <summary>Levels terrain to the top of targetY: fills below it and clears above, preserving building occupancy and paint.
    /// Existing terrain keeps its material. Newly filled cells use a terrain pattern.</summary>
    public static List<CellChange> Flatten(CellVolume volume, Selection selection, CellMask mask, ICellPattern pattern, int targetY, double strength = 1)
    {
        ValidateStrength(strength); ArgumentNullException.ThrowIfNull(pattern);
        if (strength == 0) return [];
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
        // An unmasked fill may change every cell, so it reserves one output buffer; masked kernels (replace, walls,
        // overlay, masonry) on a big box usually change few cells and start small instead of reserving 20 B per cell.
        // perf-mod: kernels that change a surface (smooth, flatten) say so and start small too: a 129³ smooth reserved 43 MB
        // for 37k changes.
        var changes = new List<CellChange>((int)(mayChangeAll && ReferenceEquals(mask, CellMask.All) ? box.Count : Math.Min(box.Count, InitialChangeCapacity)));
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

/// <summary>perf-mod: one slab of a kernel run on several threads. While a slab is open on a thread, every per-cell kernel
/// (<see cref="EditOperations.Set"/>, <see cref="EditOperations.Smooth"/>, a brush stroke, ...) visits only the slab's part of
/// its box, in the usual z, y, x order; so slabs split along z, run on their own threads over one shared snapshot, give
/// outputs that concatenate (in z order) to exactly the serial output, as long as the kernel made one such pass
/// (<see cref="Calls"/> is 1). A kernel that makes no pass, or several, must be run whole instead. Dispose closes it.</summary>
public sealed class ComputeSlab : IDisposable
{
    [ThreadStatic] private static ComputeSlab? current;
    private readonly ComputeSlab? outer;
    private bool closed;

    private ComputeSlab(CellBox clip, ComputeSlab? outer)
    {
        Clip = clip;
        this.outer = outer;
    }

    /// <summary>The part of space this slab computes.</summary>
    public CellBox Clip { get; }

    /// <summary>Per-cell passes made on this thread while the slab was open.</summary>
    public int Calls { get; private set; }

    /// <summary>Opens a slab on this thread.</summary>
    public static ComputeSlab Open(CellBox clip)
    {
        var slab = new ComputeSlab(clip, current);
        current = slab;
        return slab;
    }

    /// <summary>The part of <paramref name="box"/> the open slab (if any) computes; counts the pass.</summary>
    internal static CellBox Narrow(CellBox box)
    {
        if (current is not { } slab) return box;
        slab.Calls++;
        return box.Intersect(slab.Clip);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (closed) return;
        closed = true;
        if (ReferenceEquals(current, this)) current = outer;
    }
}
