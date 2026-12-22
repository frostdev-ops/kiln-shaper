using System.Numerics;
using Kiln;
using KilnShaper.Props;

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

    /// <summary>The same conflicts in the player's words, once made.</summary>
    public IReadOnlyList<SiteConflict>? Said { get; init; }

    /// <summary>All reported conflicts in priority order.</summary>
    public IReadOnlyList<SiteConflict> AllConflicts =>
        Said ?? (ExtraConflicts.Count == 0 ? Plan.Conflicts : [.. Plan.Conflicts, .. ExtraConflicts]);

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

    /// <summary>The world's cell grid for a plan made off the server's tick from a copy of the cells
    /// (<see cref="SchematicSitePlan.Create"/>), or null when every plan needs <see cref="PlanSiteAsync"/>.</summary>
    VoxelGrid? SiteGrid => null;

    /// <summary>The cells a plan at <paramref name="target"/> can look at (the building, the ground its supports probe, its
    /// objects), or null when that isn't known or lies outside the world.</summary>
    CellBox? SiteReach(Schematic schematic, CellPos target, SchematicSiteOptions options) => null;

    /// <summary>A quick look (tick thread) at what <see cref="PlanSiteAsync"/> refuses besides the plan's own cells and
    /// objects in the way: no-build zones and protected places. False when anything might refuse it; only
    /// <see cref="PlanSiteAsync"/> says what.</summary>
    bool SiteLooksClear(SchematicSitePlan plan) => false;

    /// <summary>Applies a previously planned, server-bound site plan as one reversible transaction.</summary>
    Task<SchematicSiteResult> ApplySiteAsync(ShaperSitePlan plan, CancellationToken cancel);
}

/// <summary>Server seam over Kiln.Build's authored collider bounds and collider overlap queries (#14).</summary>
public interface ISitePropBoundsProvider
{
    /// <summary>Measures the authored collider AABB of <paramref name="entity"/> in world metres, or null if unknown.</summary>
    WorldAabb? MeasureCollider(EntityId entity);

    /// <summary>The room an object of this template takes, unturned and round its own origin, in metres, from the server's own
    /// game data; null when the game has none. For a building from a file, whose own numbers aren't trusted.</summary>
    (Vector3 Min, Vector3 Max)? MeasureTemplate(PropTemplate template) => null;

    /// <summary>Finds all props whose authored collider overlaps the world metre box [<paramref name="min"/>, <paramref name="max"/>].</summary>
    PropOverlap OverlapsCollider(WorldPosition min, WorldPosition max);

    /// <summary>The same for what an area holds now: an answer from before ground there was loaded is good enough while the same objects
    /// stand there.</summary>
    PropOverlap BodiesIn(WorldPosition min, WorldPosition max) => OverlapsCollider(min, max);
}
