using System.Globalization;
using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper.Ops;

/// <summary>Protocol argument and result keys for <see cref="BrushSampleOperation"/>.</summary>
public static class BrushSampleKeys
{
    public const string OperationId = "brush.sample";
    public const string HitEntity = "hit_entity";
    public const string Material = "material";
    public const string Name = "name";
    public const string Category = "category";
    public const string Icon = "icon";
    public const string Cell = "cell";
}

/// <summary>Resolved voxel material metadata for <see cref="BrushSampleOperation"/>.</summary>
/// <param name="Valid">False when the game's voxel material catalogue is loaded and explicitly rejects this id.</param>
/// <param name="Name">Localized display name when known.</param>
/// <param name="Icon">Item icon id for UI swatch display (<see cref="ItemId.None"/> when unknown).</param>
public readonly record struct SampleMaterialInfo(bool Valid, string? Name, ItemId Icon);

/// <summary>Read-only terrain eyedropper operation: traces the caller's view/cursor ray to the solid side of a terrain
/// or building hit, checks unloaded tiles, reach, material validity and survival unlocks, and returns the sampled
/// material's id, localized display name and item icon without modifying the world, inventory or undo history.</summary>
public sealed class BrushSampleOperation : ShaperOperation
{
    private readonly Func<byte, string?, SampleMaterialInfo?>? resolveMaterial;

    public BrushSampleOperation() : this(null) { }

    internal BrushSampleOperation(Func<byte, string?, SampleMaterialInfo?>? resolveMaterial)
    {
        this.resolveMaterial = resolveMaterial;
    }

    /// <inheritdoc/>
    public override string Id => BrushSampleKeys.OperationId;

    /// <inheritdoc/>
    public override string DisplayName => "Sample terrain";

    /// <inheritdoc/>
    public override ShaperTabs Tab => ShaperTabs.Brush;

    /// <inheritdoc/>
    public override OperationTraits Traits => OperationTraits.Read;

    /// <inheritdoc/>
    public override bool SupportsPreview => false;

    /// <inheritdoc/>
    public override string Usage => "brush.sample [ray=x,y,z,dx,dy,dz | at=x,y,z]";

    /// <inheritdoc/>
    public override async Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        ctx.Cancel.ThrowIfCancellationRequested();
        if (ctx.Args.GetBool(BrushSampleKeys.HitEntity))
            return OperationOutcome.Refused(RefusalCode.Nothing, TerrainSampleText.NotTerrainIn(ctx.Language));
        if (!ctx.World.Available)
            return OperationOutcome.Refused(RefusalCode.Unavailable, ctx.World.WhyUnavailableIn(ctx.Language));

        var resolved = await ResolveSolidCellAsync(ctx);
        if (resolved.Refusal is not null) return resolved.Refusal;
        var cell = resolved.Cell!.Value;
        byte material = resolved.Material;

        if (!WithinCellReach(ctx, cell, out var reachRefusal)) return reachRefusal!;
        if (material == 0)
            return OperationOutcome.Refused(RefusalCode.Nothing, TerrainSampleText.NoHitIn(ctx.Language));

        var (info, fromFallback) = await LookupMaterialAsync(ctx, material);
        if (!info.Valid)
            return OperationOutcome.Refused(RefusalCode.BadArguments, TerrainSampleText.InvalidMaterialIn(ctx.Language, material));

        string displayName = !string.IsNullOrWhiteSpace(info.Name) ? info.Name! : KernelArgs.MaterialName(material);
        ItemId icon = info.Icon;
        ctx.Named(displayName, icon);

        // Survival mode: disallow sampling locked, unplaceable or unknown-unlock materials, while staying strictly
        // read-only (never checking or deducting item stock).
        if (MaterialCostGate.IsActive(ctx))
        {
            var bank = ctx.Services!.Materials;
            if (!bank.Available)
                return OperationOutcome.Refused(RefusalCode.InsufficientMaterials, ShaperLocale.In(ctx.Language, "errors.materials.unavailable"));
            if (!bank.TryResolveItem(material, ctx.Language, out var placingItem, out var itemName) || placingItem.IsNone)
            {
                return OperationOutcome.Refused(RefusalCode.InsufficientMaterials,
                    ShaperLocale.In(ctx.Language, "errors.materials.unplaceable", displayName, material));
            }
            if (!string.IsNullOrWhiteSpace(itemName) && (fromFallback || string.IsNullOrWhiteSpace(info.Name) || info.Name == material.ToString(CultureInfo.InvariantCulture)))
                displayName = ctx.Named(itemName, placingItem);
            if (icon.IsNone) icon = placingItem;

            var unlocks = bank.CheckUnlocks(ctx.Caller.Player, [material]);
            if (!unlocks.TryGetValue(material, out bool? unlocked) || unlocked != true)
            {
                return OperationOutcome.Refused(RefusalCode.InsufficientMaterials, unlocked == false
                    ? ShaperLocale.In(ctx.Language, "errors.materials.locked", displayName, material)
                    : ShaperLocale.In(ctx.Language, "errors.materials.unknown_unlock", displayName, material));
            }
        }

        string category = material < 128 ? "Ground" : "Blocks";
        var data = new ShaperArgs()
            .Set(BrushSampleKeys.Material, material)
            .Set(BrushSampleKeys.Name, displayName)
            .Set(BrushSampleKeys.Category, category)
            .Set(BrushSampleKeys.Cell, cell);
        if (!icon.IsNone) data.Set(BrushSampleKeys.Icon, icon.Value);

        return OperationOutcome.Done(TerrainSampleText.SampledIn(ctx.Language, displayName), data: data);
    }

    private readonly record struct ResolvedCell(CellPos? Cell, byte Material, OperationOutcome? Refusal);

    private static async Task<ResolvedCell> ResolveSolidCellAsync(OperationContext ctx)
    {
        string? atText = ctx.Args.Get("at") ?? ctx.Args.Get("center");
        if (ctx.Args.Get(BrushAim.RayKey) is { } rayText)
        {
            if (!BrushAim.TryParseRay(rayText, out var origin, out var direction))
                return new(null, 0, OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.brush.bad_ray")));
            if (!WithinRayOriginBound(ctx, origin, out var originRefusal))
                return new(null, 0, originRefusal);

            double reach = BrushAim.ReachMetres;
            var end = new WorldPosition(origin.X + direction.X * reach, origin.Y + direction.Y * reach, origin.Z + direction.Z * reach);
            var answer = ctx.World.CastRay(origin, end);
            if (answer.Known && answer.Hit is null)
                return new(null, 0, OperationOutcome.Refused(RefusalCode.Nothing, TerrainSampleText.NoHitIn(ctx.Language)));

            if (answer.Hit is { } hit)
                return await ProbeSolidSideAsync(ctx, origin, direction, hit);

            // Never mask unloaded terrain or transient ray failures by falling back to a client cell hint.
            if (IsUnloadedReason(answer.Reason))
                return new(null, 0, OperationOutcome.Refused(RefusalCode.Unavailable, TerrainSampleText.UnloadedIn(ctx.Language)));

            if (atText is null || !IsRayUnsupportedReason(answer.Reason))
                return new(null, 0, OperationOutcome.Refused(RefusalCode.Unavailable, ShaperLocale.In(ctx.Language, "ops.brush.aim_unknown")));
        }

        if (atText is null)
            return new(null, 0, OperationOutcome.Refused(RefusalCode.Nothing, TerrainSampleText.NoHitIn(ctx.Language)));
        if (!ShaperArgs.TryParseCell(atText, out var cell))
            return new(null, 0, OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.brush.bad_at")));
        if (!WithinCellReach(ctx, cell, out var cellReachRefusal))
            return new(null, 0, cellReachRefusal);

        var read = await TryReadCellAsync(ctx, cell);
        if (read.Unloaded)
            return new(null, 0, OperationOutcome.Refused(RefusalCode.Unavailable, TerrainSampleText.UnloadedIn(ctx.Language)));
        if (!IsOccupied(ctx.World, cell, read.Voxel))
            return new(null, 0, OperationOutcome.Refused(RefusalCode.Nothing, TerrainSampleText.NoHitIn(ctx.Language)));
        return new(cell, read.Voxel.Material, null);
    }

    private static async Task<ResolvedCell> ProbeSolidSideAsync(OperationContext ctx, WorldPosition origin, Vector3 direction, WorldPosition hit)
    {
        var (solid, _) = BrushAim.Landing(ctx.World, origin, direction, hit);
        // Check reach BEFORE any non-loading read so an out-of-reach sample never triggers engine tile-load requests
        // (Build.ReadInto asks for missing tiles) and truthfully reports too-far.
        if (!WithinCellReach(ctx, solid, out var reachRefusal))
            return new(null, 0, reachRefusal);

        var first = await TryReadCellAsync(ctx, solid);
        if (first.Unloaded)
            return new(null, 0, OperationOutcome.Refused(RefusalCode.Unavailable, TerrainSampleText.UnloadedIn(ctx.Language)));
        if (IsOccupied(ctx.World, solid, first.Voxel))
            return new(solid, first.Voxel.Material, null);

        OperationOutcome? outOfReach = null;

        // If hit + 0.01*cellSize barely clipped out of a grazed thin solid corner into air, check the exact hit cell.
        var hitCell = ctx.World.CellOf(hit);
        if (hitCell != solid)
        {
            ctx.Cancel.ThrowIfCancellationRequested();
            if (!WithinCellReach(ctx, hitCell, out var hitReach))
                outOfReach ??= hitReach;
            else
            {
                var atHit = await TryReadCellAsync(ctx, hitCell);
                if (atHit.Unloaded)
                    return new(null, 0, OperationOutcome.Refused(RefusalCode.Unavailable, TerrainSampleText.UnloadedIn(ctx.Language)));
                if (IsOccupied(ctx.World, hitCell, atHit.Voxel))
                    return new(hitCell, atHit.Voxel.Material, null);
            }
        }

        // Glancing/isosurface slope edge: the entry point + 0.01*cellSize landed on the empty air side.
        // Traverse the exact 3D voxel DDA cells along the ray within Chebyshev distance 1 of solid (the marching-cubes
        // dual neighborhood) so 2D/3D diagonal slopes always exit the empty cell without jumping across air gaps or
        // piercing solid boundaries.
        double size = ctx.World.CellSize;
        var start = new WorldPosition(
            hit.X + direction.X * (size * 0.01),
            hit.Y + direction.Y * (size * 0.01),
            hit.Z + direction.Z * (size * 0.01));
        var corner = ctx.World.CornerOf(solid);

        InitDdaAxis(start.X, corner.X, size, direction.X, out int stepX, out double tMaxX, out double tDeltaX);
        InitDdaAxis(start.Y, corner.Y, size, direction.Y, out int stepY, out double tMaxY, out double tDeltaY);
        InitDdaAxis(start.Z, corner.Z, size, direction.Z, out int stepZ, out double tMaxZ, out double tDeltaZ);

        int cx = solid.X, cy = solid.Y, cz = solid.Z;
        for (int i = 0; i < 3; i++)
        {
            ctx.Cancel.ThrowIfCancellationRequested();
            if (tMaxX <= tMaxY && tMaxX <= tMaxZ)
            {
                if (double.IsPositiveInfinity(tMaxX) || (stepX > 0 && cx == int.MaxValue) || (stepX < 0 && cx == int.MinValue)) break;
                cx += stepX;
                tMaxX += tDeltaX;
            }
            else if (tMaxY <= tMaxZ)
            {
                if (double.IsPositiveInfinity(tMaxY) || (stepY > 0 && cy == int.MaxValue) || (stepY < 0 && cy == int.MinValue)) break;
                cy += stepY;
                tMaxY += tDeltaY;
            }
            else
            {
                if (double.IsPositiveInfinity(tMaxZ) || (stepZ > 0 && cz == int.MaxValue) || (stepZ < 0 && cz == int.MinValue)) break;
                cz += stepZ;
                tMaxZ += tDeltaZ;
            }

            if (Math.Abs((long)cx - solid.X) > 1 || Math.Abs((long)cy - solid.Y) > 1 || Math.Abs((long)cz - solid.Z) > 1)
                break;

            var candidate = new CellPos(cx, cy, cz);
            if (candidate == hitCell) continue;
            if (!WithinCellReach(ctx, candidate, out var candReach))
            {
                outOfReach ??= candReach;
                continue;
            }
            var probe = await TryReadCellAsync(ctx, candidate);
            if (probe.Unloaded)
                return new(null, 0, OperationOutcome.Refused(RefusalCode.Unavailable, TerrainSampleText.UnloadedIn(ctx.Language)));
            if (IsOccupied(ctx.World, candidate, probe.Voxel))
                return new(candidate, probe.Voxel.Material, null);
        }

        if (outOfReach is not null)
            return new(null, 0, outOfReach);

        return new(null, 0, OperationOutcome.Refused(RefusalCode.Nothing, TerrainSampleText.NoHitIn(ctx.Language)));
    }

    private static void InitDdaAxis(double start, double low, double size, double dir, out int step, out double tMax, out double tDelta)
    {
        if (dir > 1e-9)
        {
            step = 1;
            tMax = Math.Max(0.0, (low + size - start) / dir);
            tDelta = size / dir;
        }
        else if (dir < -1e-9)
        {
            step = -1;
            tMax = Math.Max(0.0, (low - start) / dir);
            tDelta = -size / dir;
        }
        else
        {
            step = 0;
            tMax = double.PositiveInfinity;
            tDelta = double.PositiveInfinity;
        }
    }

    private readonly record struct CellRead(Voxel Voxel, bool Unloaded);

    // Strictly read-only and non-loading on DirectCells: never calls LoadAsync so sampling never triggers chunk loads or stalls.
    private static async Task<CellRead> TryReadCellAsync(OperationContext ctx, CellPos cell)
    {
        ctx.Cancel.ThrowIfCancellationRequested();
        var box = new CellBox(cell.X, cell.Y, cell.Z, 1, 1, 1);
        try
        {
            if (ctx.World.DirectCells)
            {
                var buffer = new Voxel[1];
                return ctx.World.ReadInto(box, buffer) ? new(buffer[0], false) : new(default, true);
            }
            var cells = await ctx.World.ReadAsync(box);
            ctx.Cancel.ThrowIfCancellationRequested();
            return cells.Length == 1 ? new(cells[0], false) : new(default, true);
        }
        catch (Exception e) when (e is BuildException or KilnUnavailableException or TimeoutException)
        {
            return new(default, true);
        }
    }

    internal static bool IsOccupied(IShaperWorld world, CellPos cell, Voxel voxel)
    {
        if (voxel.Material == 0) return false;
        if (voxel.IsBuilding)
        {
            if (voxel.Fill != 0) return true;
            if (world.OccupancyFromVoxel) return true;
            return world.BlockOccupied(cell) ?? true;
        }
        return voxel.Fill > 0;
    }

    internal static bool IsUnloadedReason(string? reason)
    {
        string compact = CompactReason(reason);
        if (compact.Length == 0) return false;
        return compact.Contains("notloaded", StringComparison.Ordinal)
            || compact.Contains("unloaded", StringComparison.Ordinal)
            || compact.Contains("outofgrid", StringComparison.Ordinal)
            || compact.Contains("worldnotready", StringComparison.Ordinal)
            || compact.Contains("notready", StringComparison.Ordinal)
            || compact.Contains("loading", StringComparison.Ordinal);
    }

    internal static bool IsRayUnsupportedReason(string? reason)
    {
        string compact = CompactReason(reason);
        if (compact.Length == 0) return false;
        return compact.Contains("voxelrayisoff", StringComparison.Ordinal)
            || compact.Contains("cantcastrays", StringComparison.Ordinal)
            || compact.Contains("cannotcastrays", StringComparison.Ordinal)
            || compact.Contains("raycastunavailable", StringComparison.Ordinal)
            || compact.Contains("unsupported", StringComparison.Ordinal);
    }

    private static string CompactReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) return "";
        Span<char> buffer = reason.Length <= 128 ? stackalloc char[reason.Length] : new char[reason.Length];
        int n = 0;
        foreach (char c in reason)
            if (char.IsLetterOrDigit(c)) buffer[n++] = char.ToLowerInvariant(c);
        return new string(buffer[..n]);
    }

    // Allows overhead plan-view cameras positioned anywhere within triangle-inequality reach of an editable cell while
    // keeping ray origins bounded and enforcing exact BrushReachMetres on the sampled cell itself.
    private static bool WithinRayOriginBound(OperationContext ctx, WorldPosition origin, out OperationOutcome? refusal)
    {
        refusal = null;
        var player = ctx.Caller.Player;
        if (player.IsNone || ctx.Services is not { } services) return true;
        double reach = services.Settings.Find(ctx.Grant.Group)?.BrushReachMetres ?? 0;
        if (reach <= 0 || !services.Players.TryGetPosition(player, out var me)) return true;
        double limit = reach + BrushAim.ReachMetres;
        double dx = origin.X - me.X, dy = origin.Y - me.Y, dz = origin.Z - me.Z;
        if (dx * dx + dy * dy + dz * dz <= limit * limit) return true;
        refusal = OperationOutcome.Refused(RefusalCode.BadArguments, BrushOperation.TooFarIn(ctx.Language));
        return false;
    }

    private static bool WithinCellReach(OperationContext ctx, CellPos cell, out OperationOutcome? refusal)
    {
        refusal = null;
        var player = ctx.Caller.Player;
        if (player.IsNone || ctx.Services is not { } services) return true;
        double reach = services.Settings.Find(ctx.Grant.Group)?.BrushReachMetres ?? 0;
        if (reach <= 0 || !services.Players.TryGetPosition(player, out var me)) return true;
        var corner = ctx.World.CornerOf(cell);
        double half = ctx.World.CellSize / 2;
        double dx = corner.X + half - me.X, dy = corner.Y + half - me.Y, dz = corner.Z + half - me.Z;
        if (dx * dx + dy * dy + dz * dz <= reach * reach) return true;
        refusal = OperationOutcome.Refused(RefusalCode.BadArguments, BrushOperation.TooFarIn(ctx.Language));
        return false;
    }

    private async Task<(SampleMaterialInfo Info, bool FromFallback)> LookupMaterialAsync(OperationContext ctx, byte material)
    {
        if (resolveMaterial is not null)
            return (resolveMaterial(material, ctx.Language) ?? new SampleMaterialInfo(false, null, default), false);

        string lang = string.IsNullOrWhiteSpace(ctx.Language) ? ShaperLocale.English : ctx.Language;
        try
        {
            if (Content.Available)
            {
                var catalog = Content.TryGetVoxelMaterials(lang)
                    ?? await Content.LoadVoxelMaterialsAsync(lang, ctx.Cancel);
                if (catalog is { Available: true })
                {
                    var vm = catalog.Get(material);
                    if (vm is null) return (new SampleMaterialInfo(false, null, default), false);
                    ItemId icon = vm.PlacingItems.Count > 0 && !vm.PlacingItems[0].IsNone
                        ? vm.PlacingItems[0]
                        : (vm.LootItem is { IsNone: false } loot ? loot : default);
                    return (new SampleMaterialInfo(true, vm.DisplayName, icon), false);
                }
            }
        }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException) { }

        if (ctx.Services?.Materials is { } bank && bank.TryResolveItem(material, ctx.Language, out var item, out var name))
            return (new SampleMaterialInfo(true, name, item), false);

        return (new SampleMaterialInfo(true, KernelArgs.MaterialName(material), default), true);
    }
}
