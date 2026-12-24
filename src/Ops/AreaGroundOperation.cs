using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Core.Masks;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using CoreSel = KilnShaper.Core.Selections.Selection;
using CoreKind = KilnShaper.Core.Selections.SelectionKind;

namespace KilnShaper.Ops;

/// <summary>"area.ground": where the ground crosses the sides of the player's marked area, for the line the client draws round it,
/// and whether the area holds any ground or block at all (<see cref="AreaGroundData"/>). It only reads, and the same little for
/// an area of any size: at most four times 64 columns, and the area itself only while it is small enough to read.</summary>
public sealed class AreaGroundOperation : IShaperOperation
{
    /// <summary>The biggest area that is read through to say it is empty, in the cells of its box.</summary>
    public const long MostInside = 1 << 22;

    // Cells a tick.
    private const int CellsPerTick = 1 << 17;

    public string Id => AreaGroundData.Op;
    public string DisplayName => "Ground line";
    public ShaperTabs Tab => ShaperTabs.None;
    public OperationTraits Traits => OperationTraits.Read;
    public string? PermissionNode => null;
    public string Usage => "area.ground";

    public OperationFootprint Footprint(OperationContext context, out OperationOutcome? refusal)
    {
        refusal = null;
        return OperationFootprint.None;
    }

    public async Task<OperationOutcome> RunAsync(OperationContext context)
    {
        if (context.Selection is not { } selection)
            return OperationOutcome.Refused(RefusalCode.NoSelection, ShaperLocale.In(context.Language, "errors.no_selection"));
        if (!context.World.Available)
            return OperationOutcome.Refused(RefusalCode.Unavailable, context.World.WhyUnavailableIn(context.Language));
        var area = KernelOperation.CoreOf(selection);
        var box = selection.Bounds;
        var reader = new Reader(context);
        // A curve has no box to draw the line round, and a very tall area no line that would help.
        bool boxed = area.Kind != CoreKind.Curve && box.SizeY <= AreaGroundData.MostHeight;
        var sides = boxed ? await Sides(reader, box) : null;
        // A side of a plain box with ground above its bottom says it already: nothing more has to be read.
        bool? inside = !boxed ? null
            : area.Kind == CoreKind.Cuboid && sides!.Any(s => s.Any(height => height > 0)) ? true
            : await Inside(reader, area, box);
        int? under = inside == false ? (await UnderArea.Find(context, area, CellMask.Solid))?.Depth : null;
        return OperationOutcome.Done("", data: new AreaGroundData(box, sides, inside, under).Write());
    }

    private static async Task<int[][]> Sides(Reader reader, CellBox box)
    {
        var cells = new Voxel[box.SizeY + 1]; // the area's column and the cell under it
        var solid = new bool[cells.Length];
        var sides = new int[4][];
        for (int side = 0; side < 4; side++)
        {
            var heights = sides[side] = new int[AreaGroundData.Points(AreaGroundData.Length(box, side))];
            for (int i = 0; i < heights.Length; i++)
            {
                var (x, z) = AreaGroundData.Column(box, side, i);
                var column = new CellBox(x, box.Y - 1, z, 1, cells.Length, 1);
                heights[i] = AreaGroundData.None;
                if (await reader.Read(column, cells) is not { } volume) continue;
                for (int y = 0; y < solid.Length; y++) solid[y] = !volume.GetOrAir(new Core.CellPos(x, column.Y + y, z), default).IsAir;
                heights[i] = AreaGroundData.Height(solid);
            }
        }
        return sides;
    }

    // Whether any cell of the area is ground or a block; null: it is too big to read, or a part of it can't be read.
    private static async Task<bool?> Inside(Reader reader, CoreSel area, CellBox box)
    {
        if (box.Count > MostInside) return null;
        int width = Math.Min(box.SizeX, Math.Min(CellIo.KilnAxisCells, Math.Max(1, CellIo.ReadBlockCells / box.SizeY)));
        int depth = Math.Min(box.SizeZ, Math.Min(CellIo.KilnAxisCells, Math.Max(1, CellIo.ReadBlockCells / (width * box.SizeY))));
        var cells = new Voxel[width * box.SizeY * depth];
        bool all = true;
        for (int z = 0; z < box.SizeZ; z += depth)
        for (int x = 0; x < box.SizeX; x += width)
        {
            var part = new CellBox(box.X + x, box.Y, box.Z + z, Math.Min(width, box.SizeX - x), box.SizeY, Math.Min(depth, box.SizeZ - z));
            if (cells.Length != part.Count) cells = new Voxel[part.Count];
            if (await reader.Read(part, cells) is not { } volume)
            {
                all = false;
                continue;
            }
            for (int cz = part.Z; cz < part.Z + part.SizeZ; cz++)
            for (int cy = part.Y; cy < part.Y + part.SizeY; cy++)
            for (int cx = part.X; cx < part.X + part.SizeX; cx++)
            {
                var at = new Core.CellPos(cx, cy, cz);
                if (!volume.GetOrAir(at, default).IsAir && (area.Kind == CoreKind.Cuboid || area.Contains(at))) return true;
            }
        }
        return all ? false : null;
    }

    // Reads boxes for one request, a bounded number of cells a tick.
    private sealed class Reader(OperationContext ctx)
    {
        private long read;

        public async Task<Core.CellVolume?> Read(CellBox box, Voxel[] cells)
        {
            if ((read += box.Count) > CellsPerTick)
            {
                read = box.Count;
                await ctx.NextTick();
            }
            ctx.Cancel.ThrowIfCancellationRequested();
            if (ctx.World.Extent is { } world && Server.SafeCells.PastTheEdge(box, world)) return null;
            try
            {
                if (!await ctx.World.LoadAsync(box).WaitAsync(ctx.Cancel) || !ctx.World.ReadInto(box, cells)) return null;
                return KernelOperation.Volume(box, cells, KernelOperation.Asks(ctx.World), ctx.Cancel);
            }
            // A line in the picture: a part of the world that can't be read is left out of it.
            catch (Exception e) when (e is KilnUnavailableException or NotSupportedException or TimeoutException or BuildException or ArgumentException)
            {
                return null;
            }
        }
    }
}
