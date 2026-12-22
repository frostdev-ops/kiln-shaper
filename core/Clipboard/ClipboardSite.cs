using KilnShaper.Core.Ops;
using KilnShaper.Core.Texts;

namespace KilnShaper.Core.Clipboard;

/// <summary>Presets for selecting which included air cells a site placement clears.</summary>
public enum SiteClearancePreset
{
    /// <summary>Clear no air cells; leave both exterior and interior air untouched.</summary>
    None = 0,
    /// <summary>Clear only strictly enclosed interior air pockets.</summary>
    Enclosed = 1,
    /// <summary>Clear interior rooms and framed doorway openings while leaving exterior air untouched.</summary>
    InteriorAndDoors = 2,
}

/// <summary>Presets for selecting which solid bottom-layer floor cells may grow support columns.</summary>
public enum SiteSupportPreset
{
    /// <summary>Grow no support columns.</summary>
    None = 0,
    /// <summary>Grow supports under the outer perimeter of the solid bottom layer.</summary>
    FloorPerimeter = 1,
    /// <summary>Grow supports under every solid bottom-layer cell.</summary>
    FloorAll = 2,
    /// <summary>Grow supports under corner cells of the solid bottom layer.</summary>
    FloorCorners = 3,
}

/// <summary>Conservative prop bounds in metres relative to a clipboard's low corner, including orientation,
/// scale, parts and origin. Pure value type for core transforms and bounded metadata validation.</summary>
public readonly record struct SitePropBounds(double MinX, double MinY, double MinZ, double MaxX, double MaxY, double MaxZ)
{
    private const double MaxCoord = 1e6;

    /// <summary>Finite, bounded positive-volume box.</summary>
    public bool Valid =>
        double.IsFinite(MinX) && double.IsFinite(MinY) && double.IsFinite(MinZ) &&
        double.IsFinite(MaxX) && double.IsFinite(MaxY) && double.IsFinite(MaxZ) &&
        Math.Abs(MinX) <= MaxCoord && Math.Abs(MinY) <= MaxCoord && Math.Abs(MinZ) <= MaxCoord &&
        Math.Abs(MaxX) <= MaxCoord && Math.Abs(MaxY) <= MaxCoord && Math.Abs(MaxZ) <= MaxCoord &&
        MinX < MaxX && MinY < MaxY && MinZ < MaxZ;

    /// <summary>Inclusive containment check for a local metre point.</summary>
    public bool Contains(double x, double y, double z) =>
        Valid && x >= MinX && x <= MaxX && y >= MinY && y <= MaxY && z >= MinZ && z <= MaxZ;

    /// <summary>Expands this box to include a point (such as the prop's origin).</summary>
    public SitePropBounds ExpandedToInclude(double x, double y, double z) =>
        new(Math.Min(MinX, x), Math.Min(MinY, y), Math.Min(MinZ, z),
            Math.Max(MaxX, x), Math.Max(MaxY, y), Math.Max(MaxZ, z));

    /// <summary>Rotates one quarter turn about +Y, matching Kiln's SchematicSitePlan and CellClipboard.Rotate(90).</summary>
    public SitePropBounds Rotate90(double sizeXMetres)
    {
        double z0 = sizeXMetres - MaxX;
        double z1 = sizeXMetres - MinX;
        return new(MinZ, MinY, Math.Min(z0, z1), MaxZ, MaxY, Math.Max(z0, z1));
    }

    /// <summary>Reflects this AABB across the clipboard midpoint along <paramref name="axis"/>.
    /// Note: <see cref="CellClipboard.Mirror"/> drops stored prop bounds instead of calling this because game props
    /// cannot be negatively scaled and <see cref="MirrorAxis.UpDown"/> keeps props upright.</summary>
    public SitePropBounds Mirror(MirrorAxis axis, double sizeXMetres, double sizeYMetres, double sizeZMetres) => axis switch
    {
        MirrorAxis.EastWest => new(sizeXMetres - MaxX, MinY, MinZ, sizeXMetres - MinX, MaxY, MaxZ),
        MirrorAxis.NorthSouth => new(MinX, MinY, sizeZMetres - MaxZ, MaxX, MaxY, sizeZMetres - MinZ),
        _ => new(MinX, sizeYMetres - MaxY, MinZ, MaxX, sizeYMetres - MinY, MaxZ),
    };

    /// <summary>Shifts this box by a metre delta.</summary>
    public SitePropBounds Shift(double dx, double dy, double dz) =>
        new(MinX + dx, MinY + dy, MinZ + dz, MaxX + dx, MaxY + dy, MaxZ + dz);
}

/// <summary>Immutable site-fit instructions attached to a <see cref="CellClipboard"/>: explicit interior clearance
/// mask (keeping exterior air harmless by default), bottom-layer support points, maximum support drop, support material
/// and existing-building replacement policy. Mirrors Kiln.Build's <c>SchematicSiteOptions</c> rules.</summary>
public sealed class ClipboardSite
{
    /// <summary>Bounded maximum drop in cells accepted by Shaper UI and saved site metadata.</summary>
    public const int MaxAllowedDrop = 256;

    private readonly bool[] clearance;
    private readonly bool[] supports;

    private ClipboardSite(CellBox bounds, bool[] clearance, bool[] supports, int maxDepth, byte supportMaterial,
        bool replaceBuildings, int clearanceCount, int supportCount)
    {
        Bounds = bounds;
        this.clearance = clearance;
        this.supports = supports;
        MaxDepth = maxDepth;
        SupportMaterial = supportMaterial;
        ReplaceBuildings = replaceBuildings;
        ClearanceCount = clearanceCount;
        SupportCount = supportCount;
    }

    /// <summary>Local zero-origin clipboard bounds.</summary>
    public CellBox Bounds { get; }

    /// <summary>X-fastest flags marking included air cells that must be cleared.</summary>
    public ReadOnlySpan<bool> Clearance => clearance;

    /// <summary>X-fastest flags marking solid bottom-layer cells that may grow support columns.</summary>
    public ReadOnlySpan<bool> Supports => supports;

    /// <summary>Maximum new cells per support column (0..MaxAllowedDrop).</summary>
    public int MaxDepth { get; }

    /// <summary>Raw voxel material id for new support columns (1..255 when supports are selected, 0 when unset).</summary>
    public byte SupportMaterial { get; }

    /// <summary>Allow changing existing building blocks at structure and clearance positions.</summary>
    public bool ReplaceBuildings { get; }

    /// <summary>Number of cells marked for clearance.</summary>
    public int ClearanceCount { get; }

    /// <summary>Number of floor cells marked for support columns.</summary>
    public int SupportCount { get; }

    /// <summary>True when any site clearance, support, drop, material or replace option is configured.</summary>
    public bool HasAny => ClearanceCount > 0 || SupportCount > 0 || MaxDepth > 0 || SupportMaterial != 0 || ReplaceBuildings;

    /// <summary>Whether a cell can serve as a bearing floor point for a support column (matches Kiln's Bearing rule).</summary>
    public static bool IsBearing(Cell cell) =>
        cell.Class == MaterialClass.Block || (cell.Class == MaterialClass.Terrain && cell.Fill == byte.MaxValue);

    /// <summary>Clean site profile: exterior and interior air untouched, no supports, drop 0, no building replacement.</summary>
    public static ClipboardSite Empty(CellBox bounds)
    {
        int count = checked((int)bounds.Count);
        return new(bounds, new bool[count], new bool[count], 0, 0, false, 0, 0);
    }

    /// <summary>Quick reset back to clean defaults for the same clipboard bounds.</summary>
    public ClipboardSite Reset() => Empty(Bounds);

    /// <summary>Creates a validated site profile for <paramref name="clipboard"/>.</summary>
    public static ClipboardSite Create(CellClipboard clipboard, ReadOnlySpan<bool> clearance = default,
        ReadOnlySpan<bool> supports = default, int maxDepth = 0, byte supportMaterial = 0, bool replaceBuildings = false)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        int count = checked((int)clipboard.Bounds.Count);
        if (!clearance.IsEmpty && clearance.Length != count)
            throw TextErrors.Argument(TextRef.Of("site.errors.mask_size"), "These settings are for a build of another size.");
        if (!supports.IsEmpty && supports.Length != count)
            throw TextErrors.Argument(TextRef.Of("site.errors.mask_size"), "These settings are for a build of another size.");
        var clearCopy = clearance.IsEmpty ? new bool[count] : clearance.ToArray();
        var supportCopy = supports.IsEmpty ? new bool[count] : supports.ToArray();
        int clearCount = 0, supportCount = 0;
        for (int i = 0; i < count; i++)
        {
            if (i % LongWork.Cells == 0) ComputeCancel.Step();
            if (clearCopy[i]) clearCount++;
            if (supportCopy[i]) supportCount++;
        }
        var site = new ClipboardSite(clipboard.Bounds, clearCopy, supportCopy, maxDepth, supportMaterial, replaceBuildings,
            clearCount, supportCount);
        site.ValidateFor(clipboard);
        return site;
    }

    /// <summary>Validates this site profile against <paramref name="clipboard"/>, throwing an ArgumentException on any violation.</summary>
    public void ValidateFor(CellClipboard clipboard)
    {
        if (!TryValidateFor(clipboard, out var error))
            throw TextErrors.Argument(error!.Value, "Invalid site placement settings.");
    }

    /// <summary>Checks whether this site profile is valid for <paramref name="clipboard"/>.</summary>
    public bool TryValidateFor(CellClipboard clipboard, out TextRef? error)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        if (Bounds != clipboard.Bounds || clearance.Length != clipboard.Cells.Length || supports.Length != clipboard.Cells.Length)
        {
            error = TextRef.Of("site.errors.mask_size");
            return false;
        }
        if (MaxDepth < 0 || MaxDepth > MaxAllowedDrop)
        {
            error = TextRef.Of("site.errors.bad_drop", 0, MaxAllowedDrop);
            return false;
        }
        if (SupportCount > 0 && SupportMaterial == 0)
        {
            error = TextRef.Of("site.errors.support_needs_material");
            return false;
        }
        var b = Bounds;
        var cells = clipboard.Cells;
        var included = clipboard.Included;
        int passed = 0;
        for (int z = 0, i = 0; z < b.SizeZ; z++)
        for (int y = 0; y < b.SizeY; y++, ComputeCancel.Row(ref passed, b.SizeX))
        for (int x = 0; x < b.SizeX; x++, i++)
        {
            if (clearance[i] && (!included[i] || !cells[i].IsAir))
            {
                error = TextRef.Of("site.errors.clearance_needs_included_air", x, y, z);
                return false;
            }
            if (supports[i] && (!included[i] || y != 0 || !IsBearing(cells[i])))
            {
                error = TextRef.Of("site.errors.support_needs_floor_solid", x, y, z);
                return false;
            }
            if (clearance[i] && supports[i])
            {
                error = TextRef.Of("site.errors.mask_overlap", x, y, z);
                return false;
            }
        }
        error = null;
        return true;
    }

    /// <summary>Detects interior air (and optionally framed doorway openings) without marking exterior air.</summary>
    public static bool[] DetectInteriorClearance(CellClipboard clipboard, bool includeDoorways = true)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        var b = clipboard.Bounds;
        int sx = b.SizeX, sy = b.SizeY, sz = b.SizeZ;
        int count = checked((int)b.Count);
        var result = new bool[count];
        if (count == 0) return result;

        bool IsSolid(int x, int y, int z)
        {
            if ((uint)x >= (uint)sx || (uint)y >= (uint)sy || (uint)z >= (uint)sz) return false;
            int idx = b.Index(x, y, z);
            return clipboard.Included[idx] && !clipboard.Cells[idx].IsAir;
        }

        bool IsIncludedAir(int x, int y, int z)
        {
            if ((uint)x >= (uint)sx || (uint)y >= (uint)sy || (uint)z >= (uint)sz) return false;
            int idx = b.Index(x, y, z);
            return clipboard.Included[idx] && clipboard.Cells[idx].IsAir;
        }

        // Precompute roof cover per (x, z): highest solid y in column.
        var topSolidY = new int[sx * sz];
        Array.Fill(topSolidY, -1);
        int passed = 0;
        for (int z = 0; z < sz; z++)
        for (int x = 0; x < sx; x++, ComputeCancel.Row(ref passed, sy))
        {
            for (int y = sy - 1; y >= 0; y--)
            {
                if (IsSolid(x, y, z)) { topSolidY[z * sx + x] = y; break; }
            }
        }

        // Identify doorway openings: included air under a lintel/roof, framed by solid jambs across a 1-3 cell opening.
        var doorway = new bool[count];
        if (includeDoorways)
        {
            bool FramedAlong(int x, int y, int z, int dx, int dz)
            {
                bool neg = false, pos = false;
                int gap = 1;
                for (int step = 1; step <= 2; step++)
                {
                    int nx = x - dx * step, nz = z - dz * step;
                    if (IsSolid(nx, y, nz)) { neg = true; break; }
                    if (!IsIncludedAir(nx, y, nz)) break;
                    gap++;
                }
                if (!neg) return false;
                for (int step = 1; step <= 2; step++)
                {
                    int nx = x + dx * step, nz = z + dz * step;
                    if (IsSolid(nx, y, nz)) { pos = true; break; }
                    if (!IsIncludedAir(nx, y, nz)) break;
                    gap++;
                }
                return pos && gap <= 3;
            }

            for (int z = 0, i = 0; z < sz; z++)
            for (int y = 0; y < sy; y++, ComputeCancel.Row(ref passed, sx))
            for (int x = 0; x < sx; x++, i++)
            {
                if (!clipboard.Included[i] || !clipboard.Cells[i].IsAir) continue;
                if (topSolidY[z * sx + x] <= y) continue; // must sit under a solid lintel or roof
                if (FramedAlong(x, y, z, 1, 0) || FramedAlong(x, y, z, 0, 1))
                    doorway[i] = true;
            }
        }

        // 6-neighbor BFS from all open boundary air cells (blocked by solid matter and doorway frames).
        var exterior = new bool[count];
        var queue = new Queue<int>();
        void Seed(int x, int y, int z)
        {
            int idx = b.Index(x, y, z);
            if (exterior[idx] || doorway[idx]) return;
            if (clipboard.Included[idx] && !clipboard.Cells[idx].IsAir) return;
            exterior[idx] = true;
            queue.Enqueue(idx);
        }

        for (int z = 0; z < sz; z++)
        for (int y = 0; y < sy; y++, ComputeCancel.Row(ref passed, 2))
        {
            Seed(0, y, z);
            if (sx > 1) Seed(sx - 1, y, z);
        }
        for (int z = 0; z < sz; z++)
        for (int x = 0; x < sx; x++, ComputeCancel.Row(ref passed, 2))
        {
            if (topSolidY[z * sx + x] <= 0) Seed(x, 0, z);
            if (sy > 1) Seed(x, sy - 1, z);
        }
        for (int y = 0; y < sy; y++)
        for (int x = 0; x < sx; x++, ComputeCancel.Row(ref passed, 2))
        {
            Seed(x, y, 0);
            if (sz > 1) Seed(x, y, sz - 1);
        }

        int strideY = sx, strideZ = sx * sy;
        while (queue.Count > 0)
        {
            ComputeCancel.Row(ref passed, 6);
            int idx = queue.Dequeue();
            int z = idx / strideZ;
            int rem = idx - z * strideZ;
            int y = rem / strideY;
            int x = rem - y * strideY;

            void Visit(int nx, int ny, int nz)
            {
                if ((uint)nx >= (uint)sx || (uint)ny >= (uint)sy || (uint)nz >= (uint)sz) return;
                int n = b.Index(nx, ny, nz);
                if (exterior[n] || doorway[n]) return;
                if (clipboard.Included[n] && !clipboard.Cells[n].IsAir) return;
                exterior[n] = true;
                queue.Enqueue(n);
            }

            Visit(x - 1, y, z); Visit(x + 1, y, z);
            Visit(x, y - 1, z); Visit(x, y + 1, z);
            Visit(x, y, z - 1); Visit(x, y, z + 1);
        }

        for (int i = 0; i < count; i++)
        {
            if (i % LongWork.Cells == 0) ComputeCancel.Step();
            if (clipboard.Included[i] && clipboard.Cells[i].IsAir && (!exterior[i] || doorway[i]))
                result[i] = true;
        }
        return result;
    }

    /// <summary>Selects valid bottom-layer bearing floor support points according to <paramref name="preset"/>.</summary>
    public static bool[] SelectFloorSupports(CellClipboard clipboard, SiteSupportPreset preset)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        var b = clipboard.Bounds;
        int count = checked((int)b.Count);
        var result = new bool[count];
        if (preset == SiteSupportPreset.None || count == 0 || b.SizeY == 0) return result;

        bool FloorBearing(int x, int z)
        {
            if ((uint)x >= (uint)b.SizeX || (uint)z >= (uint)b.SizeZ) return false;
            int i = b.Index(x, 0, z);
            return clipboard.Included[i] && IsBearing(clipboard.Cells[i]);
        }

        int passed = 0;
        for (int z = 0; z < b.SizeZ; z++, ComputeCancel.Row(ref passed, b.SizeX))
        for (int x = 0; x < b.SizeX; x++)
        {
            if (!FloorBearing(x, z)) continue;
            bool take = preset switch
            {
                SiteSupportPreset.FloorAll => true,
                SiteSupportPreset.FloorPerimeter =>
                    !FloorBearing(x - 1, z) || !FloorBearing(x + 1, z) || !FloorBearing(x, z - 1) || !FloorBearing(x, z + 1),
                SiteSupportPreset.FloorCorners =>
                    (!FloorBearing(x - 1, z) || !FloorBearing(x + 1, z)) && (!FloorBearing(x, z - 1) || !FloorBearing(x, z + 1)),
                _ => false,
            };
            if (take) result[b.Index(x, 0, z)] = true;
        }
        return result;
    }

    /// <summary>Marks or unmarks one local cell for clearance.</summary>
    public ClipboardSite WithClearanceCell(CellClipboard clipboard, CellPos local, bool clear)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        if (!Bounds.Contains(local))
            throw TextErrors.Argument(TextRef.Of("site.errors.cell_outside", local.X, local.Y, local.Z), "Cell ({0}, {1}, {2}) is outside your copy.");
        var next = (bool[])clearance.Clone();
        next[Bounds.Index(local)] = clear;
        return Create(clipboard, next, supports, MaxDepth, SupportMaterial, ReplaceBuildings);
    }

    /// <summary>Marks or unmarks every included air cell in <paramref name="localBox"/> for clearance.</summary>
    public ClipboardSite WithClearanceBox(CellClipboard clipboard, CellBox localBox, bool clear)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        var clipped = Bounds.Intersect(localBox);
        if (clipped.IsEmpty)
            throw TextErrors.Argument(TextRef.Of("site.errors.box_outside"), "That box is outside your copy.");
        var next = (bool[])clearance.Clone();
        int passed = 0;
        for (int z = clipped.Z; z < clipped.End.Z; z++)
        for (int y = clipped.Y; y < clipped.End.Y; y++, ComputeCancel.Row(ref passed, clipped.SizeX))
        for (int x = clipped.X; x < clipped.End.X; x++)
        {
            int idx = Bounds.Index(x, y, z);
            if (!clear || (clipboard.Included[idx] && clipboard.Cells[idx].IsAir))
                next[idx] = clear;
        }
        return Create(clipboard, next, supports, MaxDepth, SupportMaterial, ReplaceBuildings);
    }

    /// <summary>Applies a clearance preset.</summary>
    public ClipboardSite WithClearancePreset(CellClipboard clipboard, SiteClearancePreset preset)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        bool[] next = preset switch
        {
            SiteClearancePreset.None => new bool[clearance.Length],
            SiteClearancePreset.Enclosed => DetectInteriorClearance(clipboard, includeDoorways: false),
            SiteClearancePreset.InteriorAndDoors => DetectInteriorClearance(clipboard, includeDoorways: true),
            _ => throw new ArgumentOutOfRangeException(nameof(preset)),
        };
        return Create(clipboard, next, supports, MaxDepth, SupportMaterial, ReplaceBuildings);
    }

    /// <summary>Marks or unmarks one local bottom-layer cell as a support point.</summary>
    public ClipboardSite WithSupportCell(CellClipboard clipboard, CellPos local, bool support)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        if (!Bounds.Contains(local))
            throw TextErrors.Argument(TextRef.Of("site.errors.cell_outside", local.X, local.Y, local.Z), "Cell ({0}, {1}, {2}) is outside your copy.");
        var next = (bool[])supports.Clone();
        next[Bounds.Index(local)] = support;
        return Create(clipboard, clearance, next, MaxDepth, SupportMaterial, ReplaceBuildings);
    }

    /// <summary>Marks or unmarks every valid bottom-layer bearing cell in <paramref name="localBox"/> as a support point.</summary>
    public ClipboardSite WithSupportBox(CellClipboard clipboard, CellBox localBox, bool support)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        var clipped = Bounds.Intersect(localBox);
        if (clipped.IsEmpty)
            throw TextErrors.Argument(TextRef.Of("site.errors.box_outside"), "That box is outside your copy.");
        var next = (bool[])supports.Clone();
        for (int z = clipped.Z; z < clipped.End.Z; z++)
        for (int x = clipped.X; x < clipped.End.X; x++)
        {
            if (clipped.Y > 0) continue;
            int idx = Bounds.Index(x, 0, z);
            if (!support || (clipboard.Included[idx] && IsBearing(clipboard.Cells[idx])))
                next[idx] = support;
        }
        return Create(clipboard, clearance, next, MaxDepth, SupportMaterial, ReplaceBuildings);
    }

    /// <summary>Applies a floor support preset.</summary>
    public ClipboardSite WithSupportPreset(CellClipboard clipboard, SiteSupportPreset preset)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        var next = SelectFloorSupports(clipboard, preset);
        return Create(clipboard, clearance, next, MaxDepth, SupportMaterial, ReplaceBuildings);
    }

    /// <summary>Updates drop depth, support material and/or existing-building replacement.</summary>
    public ClipboardSite WithOptions(CellClipboard clipboard, int? maxDepth = null, byte? supportMaterial = null, bool? replaceBuildings = null) =>
        Create(clipboard, clearance, supports, maxDepth ?? MaxDepth, supportMaterial ?? SupportMaterial, replaceBuildings ?? ReplaceBuildings);

    /// <summary>Counts included air cells that are NOT marked for clearance (harmless untouched air).</summary>
    public int UntouchedAirCount(CellClipboard clipboard)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        int n = 0;
        var cells = clipboard.Cells;
        var included = clipboard.Included;
        for (int i = 0; i < cells.Length; i++)
            if (included[i] && cells[i].IsAir && !clearance[i]) n++;
        return n;
    }

    /// <summary>Rotates masks one quarter turn about +Y, matching <see cref="CellClipboard.Rotate(int)"/>.</summary>
    internal ClipboardSite RotateQuarterTurn()
    {
        var nextBounds = new CellBox(0, 0, 0, Bounds.SizeZ, Bounds.SizeY, Bounds.SizeX);
        var nextClear = new bool[clearance.Length];
        var nextSupport = new bool[supports.Length];
        int passed = 0;
        for (int z = 0; z < Bounds.SizeZ; z++)
        for (int y = 0; y < Bounds.SizeY; y++, ComputeCancel.Row(ref passed, Bounds.SizeX))
        for (int x = 0; x < Bounds.SizeX; x++)
        {
            int src = Bounds.Index(x, y, z);
            int dst = nextBounds.Index(z, y, Bounds.SizeX - 1 - x);
            nextClear[dst] = clearance[src];
            nextSupport[dst] = supports[src];
        }
        return new(nextBounds, nextClear, nextSupport, MaxDepth, SupportMaterial, ReplaceBuildings, ClearanceCount, SupportCount);
    }

    /// <summary>Mirrors masks along <paramref name="axis"/>. Up/down reflection clears floor supports because y=0 moved.</summary>
    internal ClipboardSite Mirror(MirrorAxis axis)
    {
        var nextClear = new bool[clearance.Length];
        var nextSupport = new bool[supports.Length];
        int supportCount = 0;
        int passed = 0;
        for (int z = 0; z < Bounds.SizeZ; z++)
        for (int y = 0; y < Bounds.SizeY; y++, ComputeCancel.Row(ref passed, Bounds.SizeX))
        for (int x = 0; x < Bounds.SizeX; x++)
        {
            int src = Bounds.Index(x, y, z);
            int dst = Bounds.Index(
                axis == MirrorAxis.EastWest ? Bounds.SizeX - 1 - x : x,
                axis == MirrorAxis.UpDown ? Bounds.SizeY - 1 - y : y,
                axis == MirrorAxis.NorthSouth ? Bounds.SizeZ - 1 - z : z);
            nextClear[dst] = clearance[src];
            if (axis != MirrorAxis.UpDown && supports[src])
            {
                nextSupport[dst] = true;
                supportCount++;
            }
        }
        return new(Bounds, nextClear, nextSupport, MaxDepth, SupportMaterial, ReplaceBuildings, ClearanceCount, supportCount);
    }

    /// <summary>Crops masks when terrain is stripped, retaining only valid clearances and valid y=0 bearing supports.</summary>
    internal ClipboardSite Crop(CellBox newBounds, CellPos offset, ReadOnlySpan<Cell> newCells, ReadOnlySpan<bool> newIncluded)
    {
        int count = checked((int)newBounds.Count);
        var nextClear = new bool[count];
        var nextSupport = new bool[count];
        int clearCount = 0, supportCount = 0;
        int dst = 0, passed = 0;
        for (int z = 0; z < newBounds.SizeZ; z++)
        for (int y = 0; y < newBounds.SizeY; y++, ComputeCancel.Row(ref passed, newBounds.SizeX))
        for (int x = 0; x < newBounds.SizeX; x++, dst++)
        {
            int src = Bounds.Index(offset.X + x, offset.Y + y, offset.Z + z);
            if (clearance[src] && newIncluded[dst] && newCells[dst].IsAir)
            {
                nextClear[dst] = true;
                clearCount++;
            }
            if (y == 0 && offset.Y == 0 && supports[src] && newIncluded[dst] && IsBearing(newCells[dst]))
            {
                nextSupport[dst] = true;
                supportCount++;
            }
        }
        return new(newBounds, nextClear, nextSupport, MaxDepth, SupportMaterial, ReplaceBuildings, clearCount, supportCount);
    }
}
