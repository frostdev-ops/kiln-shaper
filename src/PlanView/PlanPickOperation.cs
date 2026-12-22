using System.Globalization;
using System.Numerics;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper.PlanView;

/// <summary>Wire keys and double-precision ray formatting for <see cref="PlanPickOperation"/>.</summary>
public static class PlanPickKeys
{
    public const string PickOp = "plan.pick";
    public const string CommandOp = "plan";

    public const string Ray = "ray";
    public const string Near = "near";
    public const string Far = "far";
    public const string AirDistance = "air";
    public const string SnapFace = "snap";

    public const string Status = "status";
    public const string StatusSurface = "surface";
    public const string StatusAir = "air";
    public const string StatusUnavailable = "unavailable";

    public const string Solid = "solid";
    public const string Outside = "outside";
    public const string AirCell = "air_cell";
    public const string Hit = "hit";
    public const string Normal = "normal";
    public const string Block = "block";
    public const string BlockOutOfReach = "out_of_reach";
    public const string BlockProtected = "protected";
    public const string BlockUnloaded = "unloaded";
    public const string BlockBusy = "busy";
    public const string BlockUnavailable = "unavailable";
    public const string Reason = "reason";

    /// <summary>Maximum length of one voxel ray segment: strictly below <c>Queries.MaxRayLength</c> (256 m) so
    /// single-precision narrowing at multi-kilometre world coordinates never rounds a segment over 256 m.</summary>
    public const double MaxSegmentMetres = 250.0;

    /// <summary>A near plane further away than this is no camera's.</summary>
    internal const double MaxNearMetres = 1000.0;

    /// <summary>Maximum total travel distance queried per overhead pick (3 segments of 250 m max).</summary>
    public const double MaxTotalTravelMetres = 750.0;

    /// <summary>Formats a double-precision world ray (<c>ox,oy,oz,dx,dy,dz</c>) preserving full cursor accuracy.</summary>
    public static string FormatRay(WorldPosition origin, WorldPosition direction) => string.Create(CultureInfo.InvariantCulture,
        $"{origin.X:R},{origin.Y:R},{origin.Z:R},{direction.X:R},{direction.Y:R},{direction.Z:R}");

    /// <summary>Parses a double-precision world ray and normalizes the direction in double precision.</summary>
    public static bool TryParseRay(string? text, out WorldPosition origin, out WorldPosition direction)
    {
        origin = default;
        direction = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Split(',');
        if (parts.Length != 6) return false;
        Span<double> v = stackalloc double[6];
        for (int i = 0; i < 6; i++)
        {
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) ||
                !double.IsFinite(v[i]) || Math.Abs(v[i]) > 1e7)
                return false;
        }
        double len2 = v[3] * v[3] + v[4] * v[4] + v[5] * v[5];
        if (!double.IsFinite(len2) || len2 < 1e-12) return false;
        double len = Math.Sqrt(len2);
        origin = new WorldPosition(v[0], v[1], v[2]);
        direction = new WorldPosition(v[3] / len, v[4] / len, v[5] / len);
        return true;
    }

    /// <summary>Formats a 3D world position with invariant precision.</summary>
    public static string FormatPoint(WorldPosition p) => string.Create(CultureInfo.InvariantCulture, $"{p.X:R},{p.Y:R},{p.Z:R}");

    /// <summary>Parses a 3D world position.</summary>
    public static bool TryParsePoint(string? text, out WorldPosition point)
    {
        point = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Split(',');
        if (parts.Length != 3) return false;
        if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) ||
            !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y) ||
            !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double z) ||
            !double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z))
            return false;
        point = new WorldPosition(x, y, z);
        return true;
    }

    /// <summary>Formats a 3D normal vector.</summary>
    public static string FormatVector(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"{v.X:0.###},{v.Y:0.###},{v.Z:0.###}");

    /// <summary>Parses a 3D normal vector.</summary>
    public static bool TryParseVector(string? text, out Vector3 vector)
    {
        vector = Vector3.UnitY;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Split(',');
        if (parts.Length != 3) return false;
        if (!float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) ||
            !float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float y) ||
            !float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float z) ||
            !float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
            return false;
        var v = new Vector3(x, y, z);
        if (v.LengthSquared() < 1e-6f) return false;
        vector = Vector3.Normalize(v);
        return true;
    }
}

/// <summary>Chat/console command <c>/sh plan [on|off|toggle|center|reset]</c>. Forwards to the caller's client
/// <see cref="PlanViewClientFeature"/> via <see cref="ClientCommand"/> without changing server world state.</summary>
public sealed class PlanViewCommandOperation : ShaperOperation
{
    public override string Id => PlanPickKeys.CommandOp;
    public override string DisplayName => "Plan View";
    public override ShaperTabs Tab => ShaperTabs.Select;
    public override OperationTraits Traits => OperationTraits.Free;
    public override bool SupportsPreview => false;
    public override string Usage => "plan [on|off|toggle|center|reset]";

    public override Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        string action = (ctx.Args.Positional(0) ?? ctx.Args.Get("action") ?? "toggle").Trim().ToLowerInvariant();
        if (action is not ("on" or "off" or "toggle" or "center" or "reset"))
            return No(RefusalCode.BadArguments, PlanViewText.OpPlanBadActionIn(ctx.Language));
        return Task.FromResult(ClientCommand.Forward(ctx, PlanViewText.OpPlanForwardedIn(ctx.Language, action)));
    }
}

/// <summary>Read-only server tick-thread cursor raycast and advisory validation for Plan View.
/// Never modifies the world, never loads unloaded chunks, never grants reach, and never moves the player.
/// Every actual edit still validates its full footprint through <see cref="RequestPipeline"/>.</summary>
public sealed class PlanPickOperation : ShaperOperation
{
    public override string Id => PlanPickKeys.PickOp;
    public override string DisplayName => "Plan View cursor pick";
    public override ShaperTabs Tab => ShaperTabs.Select;
    public override OperationTraits Traits => OperationTraits.Free;
    public override bool SupportsPreview => false;
    public override string Usage => "plan.pick ray=x,y,z,dx,dy,dz near=0.1 far=500 [air=8] [snap=0|1]";

    public override Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        ctx.Cancel.ThrowIfCancellationRequested();
        if (!ctx.World.Available)
        {
            return Task.FromResult(UnavailableAnswer(PlanPickKeys.BlockUnavailable,
                ctx.World.WhyUnavailableIn(ctx.Language)));
        }

        if (!PlanPickKeys.TryParseRay(ctx.Args.Get(PlanPickKeys.Ray), out var origin, out var direction))
            return No(RefusalCode.BadArguments, PlanViewText.OpPickBadRayIn(ctx.Language));

        double near = ctx.Args.TryGetDouble(PlanPickKeys.Near, out double parsedNear) && parsedNear is >= 0 and <= PlanPickKeys.MaxNearMetres
            ? parsedNear : 0.05;
        double far = ctx.Args.TryGetDouble(PlanPickKeys.Far, out double parsedFar) && double.IsFinite(parsedFar) && parsedFar > near
            ? parsedFar : near + PlanPickKeys.MaxTotalTravelMetres;
        double airDist = ctx.Args.TryGetDouble(PlanPickKeys.AirDistance, out double parsedAir) && double.IsFinite(parsedAir)
            ? Math.Clamp(parsedAir, Client.ShaperAim.MinAirMetres, Client.ShaperAim.MaxAirMetres)
            : 8.0;
        bool snapFace = ctx.Args.GetBool(PlanPickKeys.SnapFace);

        double maxEnd = Math.Min(far, near + PlanPickKeys.MaxTotalTravelMetres);
        double cursor = near;
        bool firstSegment = true;

        while (cursor < maxEnd - 1e-4)
        {
            ctx.Cancel.ThrowIfCancellationRequested();
            double next = Math.Min(maxEnd, cursor + PlanPickKeys.MaxSegmentMetres);
            var segStart = At(origin, direction, cursor);
            var segEnd = At(origin, direction, next);

            var answer = ctx.World.CastRay(segStart, segEnd);
            if (!answer.Known)
            {
                var (code, text) = ClassifyUnavailable(answer.Reason, ctx.Language);
                return Task.FromResult(UnavailableAnswer(code, text));
            }

            if (answer.Hit is { } hit)
            {
                double distFromOrigin = ProjectAlongRay(origin, direction, hit);
                double distFromSegStart = Distance(segStart, hit);
                // Exclude distance-zero hits on the near plane (camera eye inside solid terrain/wall).
                if (firstSegment && distFromSegStart <= 1e-4)
                    return Task.FromResult(UnavailableAnswer(PlanPickKeys.BlockUnavailable, PlanViewText.ReasonUnavailableIn(ctx.Language)));

                if (distFromOrigin > near && distFromOrigin <= far)
                {
                    var dirF = Vector3.Normalize(new Vector3((float)direction.X, (float)direction.Y, (float)direction.Z));
                    var (solid, outside) = BrushAim.Landing(ctx.World, origin, dirF, hit);
                    var normal = new Vector3(outside.X - solid.X, outside.Y - solid.Y, outside.Z - solid.Z);
                    if (normal.LengthSquared() < 0.5f) normal = Vector3.UnitY;
                    var candidate = snapFace ? outside : solid;

                    var (block, reason) = CheckAdvisoryAccess(ctx, candidate, solid);
                    var data = new ShaperArgs()
                        .Set(PlanPickKeys.Status, PlanPickKeys.StatusSurface)
                        .Set(PlanPickKeys.Solid, solid)
                        .Set(PlanPickKeys.Outside, outside)
                        .Set(PlanPickKeys.Hit, PlanPickKeys.FormatPoint(hit))
                        .Set(PlanPickKeys.Normal, PlanPickKeys.FormatVector(normal));
                    if (block.Length > 0)
                        data.Set(PlanPickKeys.Block, block).Set(PlanPickKeys.Reason, reason);
                    return Task.FromResult(OperationOutcome.Done("ok", data: data));
                }
            }

            cursor = next;
            firstSegment = false;
        }

        // Every queried segment was loaded and clear -> explicit Air target.
        double airT = Math.Min(near + airDist, maxEnd);
        var airPoint = At(origin, direction, airT);
        var airCell = ctx.World.CellOf(airPoint);
        var (airBlock, airReason) = CheckAdvisoryAccess(ctx, airCell, airCell);
        var airData = new ShaperArgs()
            .Set(PlanPickKeys.Status, PlanPickKeys.StatusAir)
            .Set(PlanPickKeys.AirCell, airCell)
            .Set(PlanPickKeys.Hit, PlanPickKeys.FormatPoint(airPoint));
        if (airBlock.Length > 0)
            airData.Set(PlanPickKeys.Block, airBlock).Set(PlanPickKeys.Reason, airReason);
        return Task.FromResult(OperationOutcome.Done("ok", data: airData));
    }

    private static (string Block, string Reason) CheckAdvisoryAccess(OperationContext ctx, CellPos targetCell, CellPos surfaceCell)
    {
        var player = ctx.Caller.Player;
        if (!player.IsNone && ctx.Services is { } services)
        {
            double reach = services.Settings.Find(ctx.Grant.Group)?.BrushReachMetres ?? 0;
            if (reach > 0 && services.Players.TryGetPosition(player, out var me))
            {
                if (!IsCellWithinReach(ctx.World, targetCell, me, reach) && !IsCellWithinReach(ctx.World, surfaceCell, me, reach))
                    return (PlanPickKeys.BlockOutOfReach, PlanViewText.ReasonOutOfReachIn(ctx.Language, reach));
            }

            var box = new CellBox(targetCell.X, targetCell.Y, targetCell.Z, 1, 1, 1);
            // The edit's own refusal names nothing farther away than this; neither does the pointer.
            (string, string) Blocked(string reason) => (PlanPickKeys.BlockProtected,
                RequestPipeline.MayName(ctx, ctx.World.CornerOf(targetCell)) ? reason : ShaperLocale.In(ctx.Language, "errors.protected.far"));
            if (!ctx.Grant.Admin)
            {
                var touched = services.Guard.BasesTouching(player, box, ctx.Language);
                foreach (var t in touched)
                {
                    if (!ctx.Grant.Bases) return Blocked(ShaperLocale.In(ctx.Language, "errors.bases.reaches_into", t.Name));
                    if (!t.MayBuild)
                        return Blocked(string.IsNullOrWhiteSpace(t.Reason)
                            ? ShaperLocale.In(ctx.Language, "errors.bases.cant_build_in", t.Name)
                            : t.Reason);
                }
                if (ctx.Grant.OwnBasesOnly && !RequestPipeline.Covered(box, touched.Where(t => t.MayBuild).Select(t => t.Area).ToList()))
                    return (PlanPickKeys.BlockProtected, ShaperLocale.In(ctx.Language, "errors.bases.keep_inside"));
            }

            bool includeProtected = ctx.Grant.Admin && (ctx.Request.Flags & RequestFlags.IncludeProtected) != 0;
            if (!includeProtected)
            {
                if (services.Guard.ZoneDenying(player, box, null, ctx.Language) is { } zone)
                    return Blocked(PlanViewText.ReasonProtectedIn(ctx.Language, zone));
                var prot = services.Guard.ProtectedAt(box, ctx.Language); // brush-stutter: asked every time the pointer or camera moves
                if (prot.Count > 0)
                    return Blocked(PlanViewText.ReasonProtectedIn(ctx.Language, prot[0].Name));
            }
        }
        return ("", "");
    }

    private static bool IsCellWithinReach(IShaperWorld world, CellPos cell, WorldPosition playerPos, double reach)
    {
        var corner = world.CornerOf(cell);
        double half = world.CellSize * 0.5;
        double dx = corner.X + half - playerPos.X;
        double dy = corner.Y + half - playerPos.Y;
        double dz = corner.Z + half - playerPos.Z;
        return dx * dx + dy * dy + dz * dz <= reach * reach;
    }

    private static (string Code, string Reason) ClassifyUnavailable(string? raw, string? language)
    {
        if (!string.IsNullOrWhiteSpace(raw) && raw.Contains("budget", StringComparison.OrdinalIgnoreCase))
            return (PlanPickKeys.BlockBusy, PlanViewText.ReasonQueryBusyIn(language));
        if (BrushSampleOperation.IsUnloadedReason(raw))
            return (PlanPickKeys.BlockUnloaded, PlanViewText.ReasonUnloadedIn(language));
        return (PlanPickKeys.BlockUnavailable, PlanViewText.ReasonUnavailableIn(language));
    }

    private static OperationOutcome UnavailableAnswer(string blockCode, string reason) =>
        OperationOutcome.Done("unavailable", data: new ShaperArgs()
            .Set(PlanPickKeys.Status, PlanPickKeys.StatusUnavailable)
            .Set(PlanPickKeys.Block, blockCode)
            .Set(PlanPickKeys.Reason, reason));

    private static WorldPosition At(WorldPosition o, WorldPosition d, double t) =>
        new(o.X + d.X * t, o.Y + d.Y * t, o.Z + d.Z * t);

    private static double ProjectAlongRay(WorldPosition o, WorldPosition d, WorldPosition p) =>
        (p.X - o.X) * d.X + (p.Y - o.Y) * d.Y + (p.Z - o.Z) * d.Z;

    private static double Distance(WorldPosition a, WorldPosition b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, dz = b.Z - a.Z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }
}
