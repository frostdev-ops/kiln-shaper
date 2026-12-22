using System.Numerics;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Selections;

namespace KilnShaper.Core.Clipboard;

/// <summary>Replace overwrites targets; Merge fills only empty targets, including paint-zero building protection.</summary>
public enum PasteMode
{
    /// <summary>Overwrite selected targets, optionally including source air.</summary>
    Replace,
    /// <summary>Write only to empty targets; building paint does not imply emptiness.</summary>
    Merge,
}

/// <summary>One pure cell/prop plan. PropsToRemove retain source identities; PropsToPlace have no identity.
/// The adapter must authorize all targets and commit the plan through one Kiln transaction.</summary>
/// <param name="Cells">Unique before/after proposals against the original snapshot.</param>
/// <param name="PropsToPlace">New props in world cell units; SourceId is zero.</param>
/// <param name="PropsToRemove">Original props in world cell units with removal identities.</param>
/// <param name="HasMirroredAsymmetricProps">Warn that reflected props cannot reproduce asymmetric geometry exactly.</param>
public sealed record ClipboardEdit(IReadOnlyList<CellChange> Cells, IReadOnlyList<PropRecord> PropsToPlace, IReadOnlyList<PropRecord> PropsToRemove, bool HasMirroredAsymmetricProps = false);

/// <summary>A captured clipboard plus its proposed source removals.</summary>
/// <param name="Clipboard">Immutable captured source.</param>
/// <param name="Edit">Proposed source removals.</param>
public sealed record CutPlan(CellClipboard Clipboard, ClipboardEdit Edit);

/// <summary>Snapshot-only clipboard planning. Any selected destination outside the snapshot is refused, never silently
/// clipped; load source and destination before move/cut to avoid losing out-of-bounds cells. Props are caller-filtered.</summary>
public static class ClipboardOperations
{
    /// <summary>Copies a region and props whose anchor cell belongs to the selection. Props become relative to the box's low corner.</summary>
    public static CellClipboard Copy(CellVolume volume, Selection selection, ReadOnlySpan<PropRecord> props = default)
    {
        ArgumentNullException.ThrowIfNull(volume); ArgumentNullException.ThrowIfNull(selection);
        var b = selection.Bounds;
        if (b.Count > int.MaxValue || b.Intersect(volume.Bounds) != b) throw new ArgumentException("The snapshot must contain the full source bounds.", nameof(selection));
        var cells = new Cell[(int)b.Count]; var included = new bool[cells.Length];
        foreach (var part in LongWork.Parts(b, ComputeCancel.Token))
        foreach (var p in selection.Cells(part)) { int i = b.Index(p); cells[i] = volume[p]; included[i] = true; }
        var captured = new List<PropRecord>();
        foreach (var p in props)
        {
            CellClipboard.ValidateProp(p);
            if (selection.Contains(AnchorCell(p.Position))) captured.Add(p with { Position = p.Position - Vector(b.Min) });
        }
        return new(b.SizeX, b.SizeY, b.SizeZ, cells, captured.ToArray(), included);
    }
    /// <summary>Captures a selection and proposes its removal without mutating the volume.</summary>
    public static CutPlan Cut(CellVolume volume, Selection selection, ReadOnlySpan<PropRecord> props = default)
    {
        var clipboard = Copy(volume, selection, props);
        var changes = new List<CellChange>();
        foreach (var part in LongWork.Parts(selection.Bounds, ComputeCancel.Token))
        foreach (var p in selection.Cells(part)) if (!volume[p].IsAir) changes.Add(new(p, volume[p], Cell.Air));
        return new(clipboard, new(changes, Array.Empty<PropRecord>(), SourceProps(clipboard, selection.Bounds.Min)));
    }
    /// <summary>Proposes a clipboard paste at a world cell low corner. Props are optional; collision/protection policy is the adapter's.</summary>
    public static ClipboardEdit Paste(CellVolume volume, CellClipboard clipboard, CellPos origin, PasteMode mode = PasteMode.Replace, bool includeAir = false, bool includeProps = true, CellMask? mask = null)
    {
        ArgumentNullException.ThrowIfNull(volume); ArgumentNullException.ThrowIfNull(clipboard);
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        var changes = new List<CellChange>();
        var b = clipboard.Bounds;
        int passed = 0;
        for (int z = 0; z < b.SizeZ; z++)
        for (int y = 0; y < b.SizeY; y++, ComputeCancel.Row(ref passed, b.SizeX))
        for (int x = 0; x < b.SizeX; x++)
        {
            int i = b.Index(x, y, z); var cell = clipboard.Cells[i];
            if (!clipboard.Included[i] || !includeAir && cell.IsAir) continue;
            var p = origin + new CellPos(x, y, z);
            RequireDestination(volume, p);
            var before = volume[p];
            if (mode == PasteMode.Merge && !before.IsAir || mask != null && !mask.Matches(volume, p, before)) continue;
            if (before != cell) changes.Add(new(p, before, cell));
        }
        var placements = includeProps ? Placements(volume, clipboard, origin) : Array.Empty<PropRecord>();
        return new(changes, placements, Array.Empty<PropRecord>(), includeProps && clipboard.HasMirroredAsymmetricProps);
    }
    /// <summary>Repeats the selection count times beyond the original, separated by an explicit cell offset.</summary>
    public static ClipboardEdit Stack(CellVolume volume, Selection selection, CellPos step, int count, ReadOnlySpan<PropRecord> props = default, bool includeAir = false)
    {
        if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
        if (count == 0) return new(Array.Empty<CellChange>(), Array.Empty<PropRecord>(), Array.Empty<PropRecord>());
        var clipboard = Copy(volume, selection, props);
        var desired = Desired(volume, clipboard, includeAir, count); var placements = new List<PropRecord>();
        for (int i = 0; i < count; i++)
        {
            var origin = selection.Bounds.Min + step * (i + 1);
            Overlay(volume, clipboard, origin, includeAir, desired);
            placements.AddRange(Placements(volume, clipboard, origin));
        }
        return new(Changes(volume, desired), placements, Array.Empty<PropRecord>());
    }
    /// <summary>Repeats by whole bounding-box dimensions along a face.</summary>
    public static ClipboardEdit Stack(CellVolume volume, Selection selection, Face face, int count, ReadOnlySpan<PropRecord> props = default, bool includeAir = false)
    {
        var d = face.Offset(); var b = selection.Bounds;
        return Stack(volume, selection, new CellPos(d.X * b.SizeX, d.Y * b.SizeY, d.Z * b.SizeZ), count, props, includeAir);
    }
    /// <summary>Cut plus paste from the SAME snapshot, with overlapping regions resolved to their final values, one proposal per cell.</summary>
    public static ClipboardEdit Move(CellVolume volume, Selection selection, CellPos offset, ReadOnlySpan<PropRecord> props = default, bool includeAir = true)
    {
        if (offset == default) return new(Array.Empty<CellChange>(), Array.Empty<PropRecord>(), Array.Empty<PropRecord>());
        var clipboard = Copy(volume, selection, props);
        var desired = Desired(volume, clipboard, includeAir, 2);
        foreach (var part in LongWork.Parts(selection.Bounds, ComputeCancel.Token))
        foreach (var p in selection.Cells(part)) if (!volume[p].IsAir) desired[p] = Cell.Air;
        var origin = selection.Bounds.Min + offset;
        Overlay(volume, clipboard, origin, includeAir, desired);
        return new(Changes(volume, desired), Placements(volume, clipboard, origin), SourceProps(clipboard, selection.Bounds.Min));
    }
    private static void Overlay(CellVolume volume, CellClipboard clipboard, CellPos origin, bool includeAir, Dictionary<CellPos, Cell> desired)
    {
        var b = clipboard.Bounds;
        int passed = 0;
        for (int z = 0; z < b.SizeZ; z++)
        for (int y = 0; y < b.SizeY; y++, ComputeCancel.Row(ref passed, b.SizeX))
        for (int x = 0; x < b.SizeX; x++)
        {
            int i = b.Index(x, y, z); var cell = clipboard.Cells[i];
            if (!clipboard.Included[i] || !includeAir && cell.IsAir) continue;
            var p = origin + new CellPos(x, y, z); RequireDestination(volume, p); desired[p] = cell;
        }
    }
    // Room for every cell the copies can write: a table that grows while it fills moves all it holds in one long go, each time.
    private static Dictionary<CellPos, Cell> Desired(CellVolume volume, CellClipboard clipboard, bool includeAir, int copies)
    {
        long cells = 0;
        for (int i = 0; i < clipboard.Cells.Length; i++)
        {
            if (i % LongWork.Cells == 0) ComputeCancel.Step();
            if (clipboard.Included[i] && (includeAir || !clipboard.Cells[i].IsAir)) cells++;
        }
        return new((int)Math.Min(cells * copies, volume.Bounds.Count));
    }
    private static List<CellChange> Changes(CellVolume volume, Dictionary<CellPos, Cell> desired)
    {
        var changes = new List<CellChange>(desired.Count);
        int passed = 0;
        foreach (var (p, cell) in desired)
        {
            ComputeCancel.Row(ref passed, 1);
            var before = volume[p];
            if (before != cell) changes.Add(new(p, before, cell));
        }
        LongWork.Sort(changes, (a, b) => volume.Bounds.Index(a.Position).CompareTo(volume.Bounds.Index(b.Position)), ComputeCancel.Token);
        return changes;
    }
    private static PropRecord[] Placements(CellVolume volume, CellClipboard clipboard, CellPos origin)
    {
        var result = new PropRecord[clipboard.Props.Length];
        for (int i = 0; i < result.Length; i++)
        {
            var p = clipboard.Props[i] with { Position = clipboard.Props[i].Position + Vector(origin), SourceId = 0 };
            RequireDestination(volume, AnchorCell(p.Position)); result[i] = p;
        }
        return result;
    }
    private static PropRecord[] SourceProps(CellClipboard clipboard, CellPos origin)
    {
        var result = new PropRecord[clipboard.Props.Length];
        for (int i = 0; i < result.Length; i++) result[i] = clipboard.Props[i] with { Position = clipboard.Props[i].Position + Vector(origin) };
        return result;
    }
    private static Vector3 Vector(CellPos p) => new(p.X, p.Y, p.Z);
    private static CellPos AnchorCell(Vector3 p) => new(checked((int)Math.Floor(p.X)), checked((int)Math.Floor(p.Y)), checked((int)Math.Floor(p.Z)));
    private static void RequireDestination(CellVolume volume, CellPos p)
    { if (!volume.Bounds.Contains(p)) throw new ArgumentException("The snapshot must contain every destination cell and prop anchor."); }

}
