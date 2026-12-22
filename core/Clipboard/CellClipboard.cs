using System.Numerics;
using KilnShaper.Core.Ops;

namespace KilnShaper.Core.Clipboard;

/// <summary>Reflection planes: east/west negates X, north/south negates Z, up/down negates Y.</summary>
public enum MirrorAxis
{
    /// <summary>Reflect X about the clipboard midpoint.</summary>
    EastWest,
    /// <summary>Reflect Z about the clipboard midpoint.</summary>
    NorthSouth,
    /// <summary>Reflect Y about the clipboard midpoint.</summary>
    UpDown,
}

/// <summary>A prop record. Position is in CELL units (multiply by 0.5 for metres); yaw/pitch/roll are radians,
/// positive yaw turns +Z toward +X. The angles compose exactly as <c>System.Numerics.Quaternion.CreateFromYawPitchRoll</c>
/// (roll about Z, then pitch about X, then yaw about +Y in world space), so the adapter converts to and from Kiln's
/// <c>PlacedProp.Rotation</c> quaternion with that call; a quarter turn adds 90 degrees of yaw, matching Kiln's
/// <c>Schematic.Rotated</c> (<c>q90 * q</c>). Mirrors assume left-right symmetric models and keep props upright:
/// an up/down mirror reflects position, pitch and roll but does not turn a prop upside down. Clipboard positions are local low-corner coordinates, operation results world cell coordinates.
/// SourceId is optional removal identity; new placements reset it to zero. The adapter must exclude altars and unsafe props.</summary>
/// <param name="Template">Template identity; safety and altar filtering belong to the adapter.</param>
/// <param name="Position">Local cell units in a clipboard, world cell units in an edit result.</param>
/// <param name="Yaw">Yaw in radians, positive from +Z toward +X.</param>
/// <param name="Pitch">Pitch in radians.</param>
/// <param name="Roll">Roll in radians.</param>
/// <param name="IsAsymmetric">Whether this template cannot visually reproduce a reflected shape.</param>
/// <param name="ItemId">Captured item metadata, not authorization to refund it; creative placement must default to no UsedItem.</param>
/// <param name="SourceId">Original entity identity for removals; placement results clear it.</param>
/// <param name="Scale">The prop's uniform size (1: as placed by default); finite and above 0. Every transform keeps it.</param>
public sealed record PropRecord(Guid Template, Vector3 Position, double Yaw = 0, double Pitch = 0, double Roll = 0,
    bool IsAsymmetric = false, uint ItemId = 0, ulong SourceId = 0, float Scale = 1);

/// <summary>Immutable clipboard with dense local cells, selection-membership bits and continuous prop transforms.
/// Membership bits prevent an irregular selection's unselected bounding-box corners from clearing a destination.</summary>
public sealed class CellClipboard
{
    private readonly Cell[] cells;
    private readonly bool[] included;
    private readonly PropRecord[] props;
    private readonly bool mirrored;
    private readonly ClipboardSite? site;
    private readonly SitePropBounds[]? propBounds;
    /// <summary>Local zero-origin bounds.</summary>
    public CellBox Bounds { get; }
    /// <summary>Read-only dense cell span in Kiln order.</summary>
    public ReadOnlySpan<Cell> Cells => cells;
    /// <summary>Which bounding-box cells were actually selected.</summary>
    public ReadOnlySpan<bool> Included => included;
    /// <summary>Read-only local props.</summary>
    public ReadOnlySpan<PropRecord> Props => props;
    /// <summary>Optional site-fit clearance and support instructions for this clipboard.</summary>
    public ClipboardSite? Site => site;
    /// <summary>Optional measured local prop boxes in metres, one per prop in source order.</summary>
    public IReadOnlyList<SitePropBounds>? PropBounds => propBounds;
    /// <summary>True if an odd number of reflections was applied and at least one prop is asymmetric.</summary>
    public bool HasMirroredAsymmetricProps => mirrored && Array.Exists(props, p => p.IsAsymmetric);
    /// <summary>Copies a dense clipboard. Omit membership to include the entire volume.</summary>
    public CellClipboard(int sizeX, int sizeY, int sizeZ, ReadOnlySpan<Cell> cells, ReadOnlySpan<PropRecord> props = default, ReadOnlySpan<bool> included = default)
    {
        Bounds = new(0, 0, 0, sizeX, sizeY, sizeZ);
        if (Bounds.Count != cells.Length || !included.IsEmpty && included.Length != cells.Length) throw new ArgumentException("Clipboard spans must match its bounds.");
        this.cells = cells.ToArray(); this.props = props.ToArray();
        this.included = included.IsEmpty ? Enumerable.Repeat(true, cells.Length).ToArray() : included.ToArray();
        foreach (var p in props) ValidateProp(p);
    }
    /// <summary>A whole-volume clipboard that takes <paramref name="cells"/> as it is, without copying it (perf-mod: a
    /// decoded blueprint). The caller hands the array over and must not change it afterwards.</summary>
    public static CellClipboard Adopt(int sizeX, int sizeY, int sizeZ, Cell[] cells, PropRecord[] props)
    {
        ArgumentNullException.ThrowIfNull(cells); ArgumentNullException.ThrowIfNull(props);
        var bounds = new CellBox(0, 0, 0, sizeX, sizeY, sizeZ);
        if (bounds.Count != cells.Length) throw new ArgumentException("Clipboard spans must match its bounds.");
        foreach (var p in props) ValidateProp(p);
        var included = new bool[cells.Length];
        Array.Fill(included, true);
        return new(bounds, cells, included, (PropRecord[])props.Clone(), false, null, null);
    }
    /// <summary>The same cells without props, sharing this clipboard's (immutable) cell arrays instead of copying them.</summary>
    public CellClipboard WithoutProps() => props.Length == 0 && propBounds is null ? this : new(Bounds, cells, included, [], false, site, null);

    /// <summary>Returns a copy with the validated site-fit instructions attached (or cleared when null).</summary>
    public CellClipboard WithSite(ClipboardSite? site)
    {
        if (site is not null) site.ValidateFor(this);
        return new(Bounds, cells, included, props, mirrored, site, propBounds);
    }

    /// <summary>Returns a copy with validated local prop bounds attached (or cleared when null).</summary>
    public CellClipboard WithPropBounds(IReadOnlyList<SitePropBounds>? bounds)
    {
        if (bounds is null) return propBounds is null ? this : new(Bounds, cells, included, props, mirrored, site, null);
        if (bounds.Count != props.Length)
            throw new ArgumentException("Prop bounds must supply one box per prop.", nameof(bounds));
        var copy = new SitePropBounds[bounds.Count];
        for (int i = 0; i < bounds.Count; i++)
        {
            var b = bounds[i];
            var p = props[i].Position;
            if (!b.Valid || !b.Contains(p.X * Cell.Metres, p.Y * Cell.Metres, p.Z * Cell.Metres))
                throw new ArgumentException($"Invalid prop bounds for prop {i}.", nameof(bounds));
            copy[i] = b;
        }
        return new(Bounds, cells, included, props, mirrored, site, copy);
    }

    /// <summary>Returns a tightly bounded copy without its terrain, or false when no building blocks
    /// and no props remain. A former terrain cell is air that isn't part of the building any more, so pasting with air leaves
    /// the ground there alone. <paramref name="offset"/> is the local low-corner shift from this clipboard's bounds.</summary>
    public bool TryWithoutTerrain(out CellClipboard? filtered, out CellPos offset)
    {
        int minX = int.MaxValue, minY = int.MaxValue, minZ = int.MaxValue;
        int maxX = -1, maxY = -1, maxZ = -1;
        int passed = 0;
        for (int z = 0; z < Bounds.SizeZ; z++)
        for (int y = 0; y < Bounds.SizeY; y++, ComputeCancel.Row(ref passed, Bounds.SizeX))
        for (int x = 0; x < Bounds.SizeX; x++)
        {
            int i = Bounds.Index(x, y, z);
            var cell = cells[i];
            if (!included[i] || cell.IsAir || cell.Class == MaterialClass.Terrain) continue;
            if (x < minX) minX = x; if (x > maxX) maxX = x;
            if (y < minY) minY = y; if (y > maxY) maxY = y;
            if (z < minZ) minZ = z; if (z > maxZ) maxZ = z;
        }
        if (Bounds.SizeX > 0 && Bounds.SizeY > 0 && Bounds.SizeZ > 0)
            foreach (var p in props)
            {
                int ax = Math.Clamp((int)Math.Floor(p.Position.X), 0, Bounds.SizeX - 1);
                int ay = Math.Clamp((int)Math.Floor(p.Position.Y), 0, Bounds.SizeY - 1);
                int az = Math.Clamp((int)Math.Floor(p.Position.Z), 0, Bounds.SizeZ - 1);
                if (ax < minX) minX = ax; if (ax > maxX) maxX = ax;
                if (ay < minY) minY = ay; if (ay > maxY) maxY = ay;
                if (az < minZ) minZ = az; if (az > maxZ) maxZ = az;
            }
        if (maxX < minX)
        {
            filtered = null;
            offset = default;
            return false;
        }
        offset = new CellPos(minX, minY, minZ);
        int sizeX = maxX - minX + 1, sizeY = maxY - minY + 1, sizeZ = maxZ - minZ + 1;
        var outBounds = new CellBox(0, 0, 0, sizeX, sizeY, sizeZ);
        int count = (int)outBounds.Count;
        var outCells = new Cell[count];
        var outIncluded = new bool[count];
        int dst = 0;
        for (int z = 0; z < sizeZ; z++)
        for (int y = 0; y < sizeY; y++, ComputeCancel.Row(ref passed, sizeX))
        for (int x = 0; x < sizeX; x++, dst++)
        {
            int src = Bounds.Index(minX + x, minY + y, minZ + z);
            var cell = cells[src];
            outIncluded[dst] = included[src] && cell.Class != MaterialClass.Terrain;
            outCells[dst] = included[src] && cell.Class == MaterialClass.Block ? cell : Cell.Air;
        }
        var shift = new Vector3(minX, minY, minZ);
        var outProps = new PropRecord[props.Length];
        for (int i = 0; i < props.Length; i++)
            outProps[i] = props[i] with { Position = props[i].Position - shift };
        SitePropBounds[]? outPropBounds = null;
        if (propBounds is { Length: > 0 })
        {
            outPropBounds = new SitePropBounds[propBounds.Length];
            double dx = -minX * Cell.Metres, dy = -minY * Cell.Metres, dz = -minZ * Cell.Metres;
            for (int i = 0; i < propBounds.Length; i++)
            {
                var op = outProps[i].Position;
                outPropBounds[i] = propBounds[i].Shift(dx, dy, dz)
                    .ExpandedToInclude(op.X * Cell.Metres, op.Y * Cell.Metres, op.Z * Cell.Metres);
            }
        }
        var outSite = site?.Crop(outBounds, offset, outCells, outIncluded);
        filtered = new CellClipboard(outBounds, outCells, outIncluded, outProps, mirrored, outSite, outPropBounds);
        return true;
    }
    private CellClipboard(CellBox bounds, Cell[] cells, bool[] included, PropRecord[] props, bool mirrored,
        ClipboardSite? site = null, SitePropBounds[]? propBounds = null)
    { Bounds = bounds; this.cells = cells; this.included = included; this.props = props; this.mirrored = mirrored; this.site = site; this.propBounds = propBounds; }
    internal static void ValidateProp(PropRecord p)
    {
        ArgumentNullException.ThrowIfNull(p);
        if (!float.IsFinite(p.Position.X) || !float.IsFinite(p.Position.Y) || !float.IsFinite(p.Position.Z) || !double.IsFinite(p.Yaw) || !double.IsFinite(p.Pitch) || !double.IsFinite(p.Roll))
            throw new ArgumentException("Prop transforms must be finite.", nameof(p));
        if (!float.IsFinite(p.Scale) || !(p.Scale > 0))
            throw new ArgumentException("A prop's size must be a number above 0.", nameof(p));
    }
    /// <summary>Rotates around +Y in multiples of 90 degrees (including negative rotations). Cells rotate about their
    /// centers; continuous props rotate about bounding-box corners. Four quarter turns recover the original.</summary>
    public CellClipboard Rotate(int degrees)
    {
        if (degrees % 90 != 0) throw new ArgumentOutOfRangeException(nameof(degrees));
        int turns = (degrees % 360 + 360) % 360 / 90;
        var result = this;
        for (int i = 0; i < turns; i++) result = result.QuarterTurn();
        return result;
    }
    /// <summary>Reflects cells exactly. Props get reflected position and yaw (also pitch/roll where appropriate), not
    /// a negative scale: asymmetric geometry cannot be reflected and is reported to the caller.</summary>
    public CellClipboard Mirror(MirrorAxis axis)
    {
        if (!Enum.IsDefined(axis)) throw new ArgumentOutOfRangeException(nameof(axis));
        var output = new Cell[cells.Length]; var membership = new bool[cells.Length];
        int passed = 0;
        for (int z = 0; z < Bounds.SizeZ; z++)
        for (int y = 0; y < Bounds.SizeY; y++, ComputeCancel.Row(ref passed, Bounds.SizeX))
        for (int x = 0; x < Bounds.SizeX; x++)
        {
            int source = Bounds.Index(x, y, z);
            int target = Bounds.Index(axis == MirrorAxis.EastWest ? Bounds.SizeX - 1 - x : x,
                axis == MirrorAxis.UpDown ? Bounds.SizeY - 1 - y : y, axis == MirrorAxis.NorthSouth ? Bounds.SizeZ - 1 - z : z);
            output[target] = cells[source]; membership[target] = included[source];
        }
        var transformed = new PropRecord[props.Length];
        for (int i = 0; i < props.Length; i++)
        {
            var p = props[i]; var v = p.Position;
            transformed[i] = axis switch
            {
                MirrorAxis.EastWest => p with { Position = new(Bounds.SizeX - v.X, v.Y, v.Z), Yaw = Angle(-p.Yaw), Roll = Angle(-p.Roll) },
                MirrorAxis.NorthSouth => p with { Position = new(v.X, v.Y, Bounds.SizeZ - v.Z), Yaw = Angle(Math.PI - p.Yaw), Roll = Angle(-p.Roll) },
                _ => p with { Position = new(v.X, Bounds.SizeY - v.Y, v.Z), Pitch = Angle(-p.Pitch), Roll = Angle(-p.Roll) }
            };
        }
        // Mirroring reflects position/yaw without negatively scaling prop meshes (and UpDown keeps props upright),
        // so pre-mirror collider boxes are no longer valid bounds for site-fit collision checks.
        return new(Bounds, output, membership, transformed, !mirrored, site?.Mirror(axis), null);
    }
    private CellClipboard QuarterTurn()
    {
        var bounds = new CellBox(0, 0, 0, Bounds.SizeZ, Bounds.SizeY, Bounds.SizeX);
        var output = new Cell[cells.Length]; var membership = new bool[cells.Length];
        int passed = 0;
        for (int z = 0; z < Bounds.SizeZ; z++)
        for (int y = 0; y < Bounds.SizeY; y++, ComputeCancel.Row(ref passed, Bounds.SizeX))
        for (int x = 0; x < Bounds.SizeX; x++)
        {
            int source = Bounds.Index(x, y, z), target = bounds.Index(z, y, Bounds.SizeX - 1 - x);
            output[target] = cells[source]; membership[target] = included[source];
        }
        var transformed = new PropRecord[props.Length];
        for (int i = 0; i < props.Length; i++)
        {
            var p = props[i];
            transformed[i] = p with { Position = new(p.Position.Z, p.Position.Y, Bounds.SizeX - p.Position.X), Yaw = Angle(p.Yaw + Math.PI / 2) };
        }
        SitePropBounds[]? turnedBounds = null;
        if (propBounds is { Length: > 0 })
        {
            turnedBounds = new SitePropBounds[propBounds.Length];
            double sx = Bounds.SizeX * Cell.Metres;
            for (int i = 0; i < propBounds.Length; i++)
            {
                var tp = transformed[i].Position;
                turnedBounds[i] = propBounds[i].Rotate90(sx)
                    .ExpandedToInclude(tp.X * Cell.Metres, tp.Y * Cell.Metres, tp.Z * Cell.Metres);
            }
        }
        return new(bounds, output, membership, transformed, mirrored, site?.RotateQuarterTurn(), turnedBounds);
    }
    internal static double Angle(double value)
    { double result = value % (2 * Math.PI); return result > Math.PI ? result - 2 * Math.PI : result <= -Math.PI ? result + 2 * Math.PI : result; }
}
