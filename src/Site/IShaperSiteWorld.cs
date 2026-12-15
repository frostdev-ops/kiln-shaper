using Kiln;

namespace KilnShaper.Site;

/// <summary>Result of planning a site placement on <see cref="IShaperSiteWorld"/>. Combines Kiln's immutable
/// <see cref="SchematicSitePlan"/> with any host-test server conflicts that cannot be injected into Kiln's
/// internal conflict list outside the Kiln assembly.</summary>
public sealed record ShaperSitePlan(
    SchematicSitePlan Plan,
    IReadOnlyList<SiteConflict> ExtraConflicts,
    bool ServerBound)
{
    /// <summary>True when neither Kiln's planner nor server validation found a conflict and the plan is bound.</summary>
    public bool Ok => Plan.Ok && ExtraConflicts.Count == 0 && ServerBound;

    /// <summary>All reported conflicts in priority order.</summary>
    public IReadOnlyList<SiteConflict> AllConflicts =>
        ExtraConflicts.Count == 0 ? Plan.Conflicts : [.. Plan.Conflicts, .. ExtraConflicts];

    /// <summary>First conflict reason, or null when clear.</summary>
    public string? FirstReason => AllConflicts.Count > 0 ? AllConflicts[0].DisplayName : null;
}

/// <summary>Server seam over Kiln.Build's <c>PlanSite</c> and <c>ApplySite</c> so site placement runs against
/// live Kiln on a server and against a fake world using real <see cref="SchematicSitePlan.Create"/> in host tests.</summary>
public interface IShaperSiteWorld
{
    /// <summary>Whether Kiln's site placement planner and transaction writer are available on this server.</summary>
    bool SitePlacementAvailable { get; }

    /// <summary>Preloads the bounded source and probe region as needed and computes a server-validated site plan.</summary>
    Task<ShaperSitePlan> PlanSiteAsync(Schematic schematic, CellPos target, SchematicSiteOptions options, CancellationToken cancel);

    /// <summary>Applies a previously planned, server-bound site plan as one reversible transaction.</summary>
    Task<SchematicSiteResult> ApplySiteAsync(ShaperSitePlan plan, CancellationToken cancel);
}

/// <summary>Server seam over Kiln.Build's authored collider bounds and collider overlap queries (#14).</summary>
public interface ISitePropBoundsProvider
{
    /// <summary>Measures the authored collider AABB of <paramref name="entity"/> in world metres, or null if unknown.</summary>
    WorldAabb? MeasureCollider(EntityId entity);

    /// <summary>Finds all props whose authored collider overlaps the world metre box [<paramref name="min"/>, <paramref name="max"/>].</summary>
    PropOverlap OverlapsCollider(WorldPosition min, WorldPosition max);
}
