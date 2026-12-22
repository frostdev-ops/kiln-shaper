using Kiln;
using KilnShaper.Core.Clipboard;
using KilnShaper.Site;

namespace KilnShaper.Server;

/// <summary>Live server <see cref="IShaperSiteWorld"/> implementation backed by Kiln.Build's <c>Load</c>,
/// <c>PlanSite</c> and <c>ApplySite</c> (Kiln 0.2.0-dev.33.7+).</summary>
internal sealed partial class KilnBuildWorld : IShaperSiteWorld
{
    public bool SitePlacementAvailable => Available && Build.Available && Build.Grid is not null;

    public async Task<ShaperSitePlan> PlanSiteAsync(Schematic schematic, CellPos target, SchematicSiteOptions options, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(schematic);
        ArgumentNullException.ThrowIfNull(options);
        if (!SitePlacementAvailable || Build.Grid is not { } grid)
            throw Off();

        // Build.PlanSite does not wait for unloaded tiles; preload the bounded source + support probe band first.
        if (PreloadBox(schematic, target, options, grid) is { IsEmpty: false } preload)
        {
            try { await LoadAsync(preload); }
            catch (ArgumentException)
            {
                // Out-of-bounds or oversized preload falls through to Build.PlanSite's exact conflict report.
            }
            cancel.ThrowIfCancellationRequested();
        }

        var plan = Build.PlanSite(schematic, target, options);
        return new ShaperSitePlan(plan, [], ServerBound: plan.Ok);
    }

    public VoxelGrid? SiteGrid => Build.Available && SitePlacementAvailable && Build.TransactionsAvailable ? Build.Grid : null;

    /// <summary>The most cells one preview reads for its plan (64 MB while it is made); a bigger site is planned by
    /// Kiln.Build on the tick, as before.</summary>
    private const long MaxReach = 1L << 25;

    public CellBox? SiteReach(Schematic schematic, CellPos target, SchematicSiteOptions options) =>
        Build.Available && Build.Grid is { } grid ? PreloadBox(schematic, target, options, grid, MaxReach) : null;

    public bool SiteLooksClear(SchematicSitePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        try
        {
            var min = CornerOf(plan.Footprint.Min);
            var max = CornerOf(plan.Footprint.End);
            foreach (var p in plan.Props)
            {
                min = new(Math.Min(min.X, p.Bounds.Min.X), Math.Min(min.Y, p.Bounds.Min.Y), Math.Min(min.Z, p.Bounds.Min.Z));
                max = new(Math.Max(max.X, p.Bounds.Max.X), Math.Max(max.Y, p.Bounds.Max.Y), Math.Max(max.Z, p.Bounds.Max.Z));
            }
            if (Build.CheckPlacementZones(min, max, min, max) != PlacementZones.None) return false;
            // One sphere round everything: when it touches a protected place, Kiln.Build finds out whether the site does.
            var actor = plan.Actor.IsNone ? Gameplay.Unowned : plan.Actor;
            var center = new WorldAabb(min, max).Center;
            double radius = center.DistanceTo(max);
            return !Gameplay.IsDeniedInSphere(actor, center, radius, GameplayActions.Build, out _) &&
                !Gameplay.IsDeniedInSphere(actor, center, radius, GameplayActions.Terraform, out _);
        }
        catch (Exception e) when (e is KilnUnavailableException or BuildException or ArgumentException) { return false; }
    }

    public Task<SchematicSiteResult> ApplySiteAsync(ShaperSitePlan plan, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(plan);
        cancel.ThrowIfCancellationRequested();
        if (!SitePlacementAvailable)
            throw Off();
        if (!plan.Ok)
            return Task.FromResult(new SchematicSiteResult([], [], 0, plan.AllConflicts[0], []));
        return Task.FromResult(Build.ApplySite(plan.Plan));
    }

    internal static CellBox? PreloadBox(Schematic schematic, CellPos target, SchematicSiteOptions options, VoxelGrid grid,
        long maxCells = 1L << 22)
    {
        if (options.Rotation is < 0 or > 3 || !double.IsFinite(grid.CellSize) || grid.CellSize <= 0 || grid.CellsX <= 0 || grid.CellsZ <= 0)
            return null;
        var a = options.Rotation switch
        {
            1 => new CellPos(schematic.Anchor.Z, schematic.Anchor.Y, schematic.SizeX - 1 - schematic.Anchor.X),
            2 => new CellPos(schematic.SizeX - 1 - schematic.Anchor.X, schematic.Anchor.Y, schematic.SizeZ - 1 - schematic.Anchor.Z),
            3 => new CellPos(schematic.SizeZ - 1 - schematic.Anchor.Z, schematic.Anchor.Y, schematic.Anchor.X),
            _ => schematic.Anchor,
        };
        long sx = options.Rotation % 2 == 0 ? schematic.SizeX : schematic.SizeZ;
        long sz = options.Rotation % 2 == 0 ? schematic.SizeZ : schematic.SizeX;
        long x0 = (long)target.X + options.Offset.X - a.X;
        long y0 = (long)target.Y + options.Offset.Y - a.Y;
        long z0 = (long)target.Z + options.Offset.Z - a.Z;
        // Bail early when the schematic itself lies outside the grid; Build.PlanSite will report Outside directly.
        if (x0 < 0 || y0 < 0 || z0 < 0 || x0 + sx > grid.CellsX || z0 + sz > grid.CellsZ)
            return null;

        bool hasSupports = options.Supports is not null && Array.IndexOf(options.Supports, true) >= 0;
        long probe = hasSupports ? Math.Clamp((long)options.MaxDepth + 1, 0, ClipboardSite.MaxAllowedDrop + 1) : 0;

        long minX = x0;
        long minY = Math.Max(0, y0 - probe);
        long minZ = z0;
        long maxX = x0 + sx;
        long maxY = y0 + schematic.SizeY;
        long maxZ = z0 + sz;

        if (options.Props && options.PropBounds is { Count: > 0 } propBounds && propBounds.Count == schematic.Props.Count)
        {
            double size = grid.CellSize;
            var corner = new WorldPosition(grid.Origin.X + x0 * size, grid.Origin.Y + y0 * size, grid.Origin.Z + z0 * size);
            WorldPosition Turn(WorldPosition p)
            {
                var turned = options.Rotation switch
                {
                    1 => new WorldPosition(p.Z, p.Y, schematic.SizeX * size - p.X),
                    2 => new WorldPosition(schematic.SizeX * size - p.X, p.Y, schematic.SizeZ * size - p.Z),
                    3 => new WorldPosition(schematic.SizeZ * size - p.Z, p.Y, p.X),
                    _ => p,
                };
                return new WorldPosition(corner.X + turned.X, corner.Y + turned.Y, corner.Z + turned.Z);
            }

            try
            {
                for (int i = 0; i < propBounds.Count; i++)
                {
                    var src = propBounds[i];
                    if (!double.IsFinite(src.Min.X) || !double.IsFinite(src.Min.Y) || !double.IsFinite(src.Min.Z) ||
                        !double.IsFinite(src.Max.X) || !double.IsFinite(src.Max.Y) || !double.IsFinite(src.Max.Z) ||
                        src.Min.X >= src.Max.X || src.Min.Y >= src.Max.Y || src.Min.Z >= src.Max.Z) continue;
                    var pA = Turn(src.Min);
                    var pB = Turn(src.Max);
                    double loX = Math.Min(pA.X, pB.X), loY = Math.Min(pA.Y, pB.Y), loZ = Math.Min(pA.Z, pB.Z);
                    double hiX = Math.Max(pA.X, pB.X), hiY = Math.Max(pA.Y, pB.Y), hiZ = Math.Max(pA.Z, pB.Z);
                    long cLoX = checked((long)Math.Floor((loX - grid.Origin.X) / size));
                    long cLoY = checked((long)Math.Floor((loY - grid.Origin.Y) / size));
                    long cLoZ = checked((long)Math.Floor((loZ - grid.Origin.Z) / size));
                    long cHiX = checked((long)Math.Ceiling((hiX - grid.Origin.X) / size));
                    long cHiY = checked((long)Math.Ceiling((hiY - grid.Origin.Y) / size));
                    long cHiZ = checked((long)Math.Ceiling((hiZ - grid.Origin.Z) / size));
                    minX = Math.Max(0, Math.Min(minX, cLoX));
                    minY = Math.Max(0, Math.Min(minY, cLoY));
                    minZ = Math.Max(0, Math.Min(minZ, cLoZ));
                    maxX = Math.Min(grid.CellsX, Math.Max(maxX, cHiX));
                    maxY = Math.Max(maxY, cHiY);
                    maxZ = Math.Min(grid.CellsZ, Math.Max(maxZ, cHiZ));
                }
            }
            catch (OverflowException)
            {
                return null;
            }
        }

        long dx = maxX - minX, dy = maxY - minY, dz = maxZ - minZ;
        if (dx <= 0 || dy <= 0 || dz <= 0 || dx > 4096 || dy > 4096 || dz > 4096 || dx * dy * dz > maxCells)
            return null;
        return new CellBox((int)minX, (int)minY, (int)minZ, (int)dx, (int)dy, (int)dz);
    }
}
