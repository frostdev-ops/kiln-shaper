using System.Numerics;
using Kiln;
using KilnShaper.Core.Clipboard;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Site;
using KilnShaper.Tests.Fakes;

namespace KilnShaper.Tests.Site;

/// <summary>Host test world implementing <see cref="IShaperWorld"/> + <see cref="IShaperSiteWorld"/> using Kiln's
/// real <see cref="SchematicSitePlan.Create"/> alongside server-equivalent collider overlap, zone, base,
/// history-retention and atomic single-undo checks (cells + placed props in one journal entry).</summary>
internal sealed class FakeSiteWorld : IShaperWorld, IShaperSiteWorld
{
    public const int DefaultCellsX = 256;
    public const int DefaultCellsY = 128;
    public const int DefaultCellsZ = 256;

    private readonly FakeWorld inner = new();
    private readonly List<SiteUndoEntry> undoStack = [];
    private readonly List<SiteUndoEntry> redoStack = [];
    private readonly Dictionary<SchematicSitePlan, (Func<SchematicSitePlan, string?>? Authorize, bool InBases)> boundOptions = [];
    private long nextJournalId = 500;
    private uint nextEntityId = 900;

    public FakeSiteWorld(SitePropsBackendFake props)
    {
        Props = props;
        Grid = new VoxelGrid(0.5, default, DefaultCellsX, DefaultCellsZ, 32, 0) { BlockEdge = 8 };
    }

    public FakeWorld Inner => inner;
    public SitePropsBackendFake Props { get; }
    public VoxelGrid Grid { get; set; }
    public int CellsY { get; set; } = DefaultCellsY;
    public bool SitePlacementAvailable { get; set; } = true;
    public bool CanRetainHistory { get; set; } = true;
    public bool IncompletePropCoverage { get; set; }
    /// <summary>What Kiln's own site check says about that, when it isn't what the preview's search says.</summary>
    public string? CoverageReason { get; set; }
    public CellBox? DeniedZone { get; set; }
    public List<CellBox> ProtectedBaseBoxes { get; } = [];
    public Action? BeforeApply { get; set; }
    /// <summary>Runs once everything is written and in the journal (a test throws here).</summary>
    public Action? AfterApply { get; set; }
    public Func<SchematicSitePlan, SchematicSiteResult?>? CustomApplyOverride { get; set; }

    public int SitePlanCalls { get; private set; }
    public int SiteApplyCalls { get; private set; }
    public List<SchematicSitePlan> Plans { get; } = [];

    // Forwarded FakeWorld state for convenience
    public Dictionary<CellPos, Voxel> Cells => inner.Cells;
    public Dictionary<CellPos, Voxel> Written => inner.Written;
    public bool Available { get => inner.Available; set => inner.Available = value; }
    public string WhyUnavailable { get => inner.WhyUnavailable; set => inner.WhyUnavailable = value; }
    public double CellSize => Grid.CellSize;
    public WorldPosition Origin => Grid.Origin;
    public CellPos CellOf(WorldPosition p) => inner.CellOf(p);
    public WorldPosition CornerOf(CellPos c) => inner.CornerOf(c);
    public IShaperEditGroup BeginGroup(EditSettings settings) => inner.BeginGroup(settings);
    public BuildOptions OptionsFor(EditSettings settings) => inner.OptionsFor(settings);
    public Task<bool> LoadAsync(CellBox box) => inner.LoadAsync(box);
    public Voxel[] Read(CellBox box) => inner.Read(box);
    public CellWrite WriteIfUnchanged(CellBox box, ReadOnlySpan<Voxel> cells, ReadOnlySpan<Voxel> expected, BuildOptions options, ReadOnlySpan<bool> mask) =>
        inner.WriteIfUnchanged(box, cells, expected, options, mask);
    public long Release(CellBox box) => inner.Release(box);
    public void ConfigureHistory(string owner, int entries, long cells) => inner.ConfigureHistory(owner, entries, cells);
    public void ForgetHistory(string owner)
    {
        inner.ForgetHistory(owner);
        undoStack.RemoveAll(e => e.Owner == owner);
        redoStack.RemoveAll(e => e.Owner == owner);
    }

    public IReadOnlyList<HistoryEntry> History(string owner) =>
        undoStack.Where(e => e.Owner == owner).Reverse()
            .Select(e => new HistoryEntry(e.Id, e.Label, e.Cells.Count + e.PlacedProps.Count, DateTimeOffset.UnixEpoch))
            .ToArray();

    public IReadOnlyList<HistoryEntry> RedoHistory(string owner) =>
        redoStack.Where(e => e.Owner == owner).Reverse()
            .Select(e => new HistoryEntry(e.Id, e.Label, e.Cells.Count + e.PlacedProps.Count, DateTimeOffset.UnixEpoch))
            .ToArray();

    public Task<HistoryStep?> Undo(string owner) => Task.FromResult(Reverse(owner, forward: false, journalId: 0));
    public Task<HistoryStep?> UndoEntry(long journalId) => Task.FromResult(Reverse("", forward: false, journalId: journalId));
    public Task<HistoryStep?> Redo(string owner) => Task.FromResult(Reverse(owner, forward: true, journalId: 0));

    public Task<ShaperSitePlan> PlanSiteAsync(Schematic schematic, CellPos target, SchematicSiteOptions options, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        SitePlanCalls++;
        Voxel? Read(CellPos p) => Cells.TryGetValue(p, out var v) ? v : Voxel.Air;
        var plan = SchematicSitePlan.Create(schematic, target, options, Grid, CellsY, Read);
        Plans.Add(plan);
        boundOptions[plan] = (options.Authorize, options.InBases);
        var extra = new List<SiteConflict>();
        if (plan.Ok)
            RunServerChecks(plan, options, extra);
        return Task.FromResult(new ShaperSitePlan(plan, extra, ServerBound: plan.Ok && extra.Count == 0));
    }

    /// <summary>Whether a preview may be planned off the tick (Kiln with direct cell reads).</summary>
    public bool OffTickPlans { get; set; } = true;
    public VoxelGrid? SiteGrid => OffTickPlans ? Grid : null;
    public CellBox? SiteReach(Schematic schematic, CellPos target, SchematicSiteOptions options) =>
        KilnBuildWorld.PreloadBox(schematic, target, options, Grid, 1L << 25);
    public int QuickLooks { get; private set; }
    public bool SiteLooksClear(SchematicSitePlan plan)
    {
        QuickLooks++;
        Plans.Add(plan);
        return !IncompletePropCoverage && CanRetainHistory && !(DeniedZone is { } zone && Selections.BoxMath.Overlaps(zone, plan.Footprint)) &&
            !ProtectedBaseBoxes.Any(b => Selections.BoxMath.Overlaps(b, plan.Footprint));
    }

    public Task<SchematicSiteResult> ApplySiteAsync(ShaperSitePlan wrapped, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        SiteApplyCalls++;
        if (!wrapped.Ok)
            return Task.FromResult(new SchematicSiteResult([], [], 0, wrapped.AllConflicts[0], []));

        BeforeApply?.Invoke();
        if (CustomApplyOverride?.Invoke(wrapped.Plan) is { } custom)
            return Task.FromResult(custom);

        var plan = wrapped.Plan;
        var extra = new List<SiteConflict>();
        boundOptions.TryGetValue(plan, out var bound);
        // Re-run server checks, mod Authorize callback, and live voxel/prop revalidation right before writing (mirrors Build.CheckSite).
        RunServerChecks(plan, new SchematicSiteOptions
        {
            Actor = plan.Actor,
            InBases = bound.InBases,
            PolicyId = "kiln-shaper.site/v1",
            Authorize = bound.Authorize,
        }, extra, checkAuthorize: true, recheckWorld: true);

        if (extra.Count > 0)
            return Task.FromResult(new SchematicSiteResult([], [], 0, extra[0], []));

        // Single atomic transaction: voxels + props under one journal id.
        var applied = new List<SiteCell>(plan.Writes.Count);
        var cellHistory = new Dictionary<CellPos, (Voxel Before, Voxel After)>();
        foreach (var w in plan.Writes)
        {
            var before = Cells.TryGetValue(w.Cell, out var cur) ? cur : Voxel.Air;
            var after = w.After!.Value;
            if (before == after) continue;
            Cells[w.Cell] = after;
            Written[w.Cell] = after;
            cellHistory[w.Cell] = (before, after);
            applied.Add(w);
        }

        var placed = new List<EntityId>(plan.Props.Count);
        var placedRecords = new List<PlacedProp>(plan.Props.Count);
        foreach (var sp in plan.Props)
        {
            var id = new EntityId(++nextEntityId);
            var template = Props.Catalogue.ResolveObject(sp.Template);
            var live = new PlacedProp(id, sp.Template, template?.Name ?? sp.Template.ToString(),
                sp.Position, sp.Rotation, Vector3.One, sp.ItemId, TemplateKind.Prop, PropFlags.None);
            Props.Live[id] = live;
            Props.Colliders[id] = sp.Bounds;
            Props.Placements.Add((template!, sp.Position, sp.Rotation, sp.ItemId, null));
            placed.Add(id);
            placedRecords.Add(live);
        }

        long journalId = 0;
        if (cellHistory.Count > 0 || placedRecords.Count > 0)
        {
            journalId = ++nextJournalId;
            string owner = plan.Actor.IsNone ? "server" : $"player:{plan.Actor.Value}";
            undoStack.Add(new SiteUndoEntry(journalId, owner, "Paste (site)", cellHistory, placedRecords));
            redoStack.RemoveAll(e => e.Owner == owner);
        }

        AfterApply?.Invoke();
        return Task.FromResult(new SchematicSiteResult(applied, placed, journalId, null, []));
    }

    private void RunServerChecks(SchematicSitePlan plan, SchematicSiteOptions options, List<SiteConflict> extra,
        bool checkAuthorize = true, bool recheckWorld = false)
    {
        if (checkAuthorize && options.Authorize?.Invoke(plan) is { } authReason)
        {
            extra.Add(new("Denied", authReason));
            return;
        }
        var area = plan.Footprint;
        if (DeniedZone is { } zone && Selections.BoxMath.Overlaps(zone, area))
        {
            extra.Add(new("Protected", $"Protected site at {area.Min}.", area.Min));
            return;
        }
        if (!options.InBases)
        {
            foreach (var b in ProtectedBaseBoxes)
            {
                if (Selections.BoxMath.Overlaps(b, area))
                {
                    extra.Add(new("Protected", $"The site touches a protected base at {b.Min}.", b.Min));
                    return;
                }
            }
        }
        if (recheckWorld)
        {
            Voxel At(CellPos p) => Cells.TryGetValue(p, out var v) ? v : Voxel.Air;
            foreach (var c in plan.Cells)
                if (c.Before is { } before && At(c.Cell) != before)
                {
                    extra.Add(new("Changed", $"Destination changed at {c.Cell}.", c.Cell));
                    return;
                }
            foreach (var c in plan.Columns)
                if (At(c.End) != c.Ground)
                {
                    extra.Add(new("Changed", $"Support changed at {c.End}.", c.End));
                    return;
                }
        }

        var min = CornerOf(area.Min);
        var max = CornerOf(area.End);
        foreach (var p in plan.Props)
        {
            min = new(Math.Min(min.X, p.Bounds.Min.X), Math.Min(min.Y, p.Bounds.Min.Y), Math.Min(min.Z, p.Bounds.Min.Z));
            max = new(Math.Max(max.X, p.Bounds.Max.X), Math.Max(max.Y, p.Bounds.Max.Y), Math.Max(max.Z, p.Bounds.Max.Z));
        }

        var overlap = Props.OverlapsCollider(min, max);
        foreach (var hit in overlap.Matches)
        {
            if (hit.Collider is not { } collider)
            {
                extra.Add(new("Coverage", $"Prop {hit.Prop.Entity} is missing collider bounds.", CellOf(hit.Prop.Position), hit.Prop.Entity));
                return;
            }
            if (FindObstruction(plan, collider) is { } cell)
            {
                extra.Add(new("Occupied", $"Prop {hit.Prop.DisplayName} reaches {cell}.", cell, hit.Prop.Entity));
                return;
            }
        }
        if (IncompletePropCoverage || !overlap.Complete)
        {
            extra.Add(new("Coverage", $"Prop coverage is incomplete. {CoverageReason ?? overlap.Reason}"));
            return;
        }
        foreach (var prop in Props.Live.Values)
        {
            if (prop.Position.X >= min.X && prop.Position.X <= max.X &&
                prop.Position.Y >= min.Y && prop.Position.Y <= max.Y &&
                prop.Position.Z >= min.Z && prop.Position.Z <= max.Z &&
                FindObstruction(plan, new WorldAabb(prop.Position, prop.Position)) is { } cell)
            {
                extra.Add(new("Occupied", $"Prop {prop.DisplayName} occupies {cell}.", cell, prop.Entity));
                return;
            }
        }

        if (!plan.Bounds.IsEmpty && !CanRetainHistory)
        {
            extra.Add(new("History", $"History cannot reserve one entry with {plan.Writes.Count} cells."));
        }
    }

    private CellPos? FindObstruction(SchematicSitePlan plan, WorldAabb bounds)
    {
        foreach (var c in plan.Cells)
            if (c.Before.HasValue && bounds.Intersects(new WorldAabb(CornerOf(c.Cell), CornerOf(c.Cell + new CellPos(1, 1, 1)))))
                return c.Cell;
        foreach (var p in plan.Props)
            if (bounds.Intersects(p.Bounds))
                return CellOf(p.Position);
        return null;
    }

    private HistoryStep? Reverse(string owner, bool forward, long journalId)
    {
        var from = forward ? redoStack : undoStack;
        var to = forward ? undoStack : redoStack;
        var entry = from.LastOrDefault(e => journalId != 0 ? e.Id == journalId : e.Owner == owner);
        if (entry is null) return null;
        from.Remove(entry);

        var inverseCells = new Dictionary<CellPos, (Voxel Before, Voxel After)>();
        long restored = 0, kept = 0;
        foreach (var (p, (before, after)) in entry.Cells)
        {
            var now = Cells.TryGetValue(p, out var cur) ? cur : Voxel.Air;
            if (now == after)
            {
                Cells[p] = before;
                inverseCells[p] = (after, before);
                restored++;
            }
            else if (now != before) kept++;
        }

        if (!forward)
        {
            foreach (var placed in entry.PlacedProps)
            {
                Props.Live.Remove(placed.Entity);
                Props.Colliders.Remove(placed.Entity);
                restored++;
            }
        }
        else
        {
            foreach (var placed in entry.PlacedProps)
            {
                Props.Live[placed.Entity] = placed;
                restored++;
            }
        }

        to.Add(entry with { Cells = inverseCells });
        return new HistoryStep(entry.Id, entry.Label, restored, kept, kept == 0, "");
    }

    private sealed record SiteUndoEntry(long Id, string Owner, string Label,
        Dictionary<CellPos, (Voxel Before, Voxel After)> Cells, List<PlacedProp> PlacedProps);
}

/// <summary>Fake <see cref="IPropWorld"/> + <see cref="ISitePropBoundsProvider"/> supporting collider bounds,
/// filled chests and configurable loot suppression.</summary>
internal sealed class SitePropsBackendFake : IPropWorld, ISitePropBoundsProvider
{
    public static readonly Guid ChairGuid = Guid.Parse("11111111-2222-3333-4444-555555555551");
    public static readonly Guid ChestGuid = Guid.Parse("11111111-2222-3333-4444-555555555552");
    public static readonly Guid LootChestGuid = Guid.Parse("11111111-2222-3333-4444-555555555553");

    public PropCatalogue Catalogue { get; } = new(
    [
        new PropTemplate(ChairGuid, "Prop_Chair", "Wooden Chair", "Furniture", 101),
        new PropTemplate(ChestGuid, "Prop_StorageChest", "Storage Chest", "Storage", 102),
        new PropTemplate(LootChestGuid, "LootChest_Gold", "Golden Loot Chest", "Chests", 103),
    ], () => []);

    public Dictionary<EntityId, PlacedProp> Live { get; } = [];
    public Dictionary<EntityId, WorldAabb> Colliders { get; } = [];
    public Dictionary<EntityId, int> ItemCounts { get; } = [];
    public List<(PropTemplate Template, WorldPosition Position, Quaternion Rotation, uint Item, float? Scale)> Placements { get; } = [];
    public List<EntityId> SuppressedLoot { get; } = [];
    public List<EntityId> SuppressLootCalls { get; } = [];
    public bool LootChestsAvailable { get; set; } = true;
    public bool SuppressLootResult { get; set; } = true;
    public bool DenyChanges { get; set; }
    private uint nextId = 300;

    public PlacedProp? Get(EntityId entity) => Live.TryGetValue(entity, out var p) ? p : null;

    public IReadOnlyList<PlacedProp> Query(CellBox box)
    {
        var min = new WorldPosition(box.X * 0.5, box.Y * 0.5, box.Z * 0.5);
        var max = new WorldPosition((box.X + box.SizeX) * 0.5, (box.Y + box.SizeY) * 0.5, (box.Z + box.SizeZ) * 0.5);
        return Live.Values.Where(p =>
            p.Position.X >= min.X && p.Position.X <= max.X &&
            p.Position.Y >= min.Y && p.Position.Y <= max.Y &&
            p.Position.Z >= min.Z && p.Position.Z <= max.Z).ToArray();
    }

    public PropActionResult MayChange(EntityId player, WorldPosition position, bool removal) =>
        DenyChanges ? PropActionResult.Refused(KilnShaper.Core.Texts.TextRef.Of("props.refusals.area_protected")) : PropActionResult.Done();

    public PropIdentityState IdentityState(EntityId entity) => PropIdentityState.None;

    public EntityId Place(PropTemplate template, WorldPosition position, Quaternion rotation, uint usedItem, BuildOptions options, float? scale = null)
    {
        if (DenyChanges) return EntityId.None;
        var id = new EntityId(++nextId);
        Live[id] = new PlacedProp(id, template.Id, template.Name, position, rotation,
            scale is { } s ? new Vector3(s) : Vector3.One, usedItem, TemplateKind.Prop, PropFlags.None);
        Placements.Add((template, position, rotation, usedItem, scale));
        return id;
    }

    public bool Remove(EntityId entity, BuildOptions options) => Live.Remove(entity);

    public int? ItemsInside(EntityId entity) => ItemCounts.GetValueOrDefault(entity, 0);

    public Task<bool> SuppressRandomLoot(EntityId entity)
    {
        SuppressLootCalls.Add(entity);
        if (SuppressLootResult) SuppressedLoot.Add(entity);
        return Task.FromResult(SuppressLootResult);
    }

    /// <summary>brush-stutter-review: how often one object was measured on its own, and how often a whole box was asked (each
    /// reads every loaded entity in Kiln).</summary>
    public int MeasureCalls { get; private set; }
    public int OverlapCalls { get; private set; }

    public WorldAabb? MeasureCollider(EntityId entity)
    {
        MeasureCalls++;
        return Colliders.TryGetValue(entity, out var b) ? b : null;
    }

    /// <summary>The room each kind of object takes by the server's game data (null: the game has none for it).</summary>
    public Dictionary<Guid, (Vector3 Min, Vector3 Max)> Rooms { get; } = [];
    public int TemplateCalls { get; private set; }
    public (Vector3 Min, Vector3 Max)? MeasureTemplate(PropTemplate template)
    {
        TemplateCalls++;
        return Rooms.TryGetValue(template.Id, out var room) ? room : null;
    }

    public PropOverlap OverlapsCollider(WorldPosition min, WorldPosition max)
    {
        OverlapCalls++;
        var query = new WorldAabb(
            new(Math.Min(min.X, max.X), Math.Min(min.Y, max.Y), Math.Min(min.Z, max.Z)),
            new(Math.Max(min.X, max.X), Math.Max(min.Y, max.Y), Math.Max(min.Z, max.Z)));
        var hits = new List<Kiln.PropGeometry>();
        foreach (var prop in Live.Values)
        {
            if (Colliders.TryGetValue(prop.Entity, out var collider))
            {
                if (collider.Intersects(query))
                    hits.Add(new Kiln.PropGeometry(prop, null, null, "") { Collider = collider });
            }
            else if (query.Contains(prop.Position))
            {
                hits.Add(new Kiln.PropGeometry(prop, null, null, "no collider"));
            }
        }
        return new PropOverlap(hits, Complete: Unfinished is null, Unfinished ?? "") { Scanned = Math.Max(1, Live.Count) };
    }

    /// <summary>Why Kiln's search couldn't look at everything, or null.</summary>
    public string? Unfinished { get; set; }

    public static PlacedProp MakeProp(EntityId id, Guid template, string name, WorldPosition pos, Quaternion? rot = null) =>
        new(id, template, name, pos, rot ?? Quaternion.Identity, Vector3.One, 0, TemplateKind.Prop, PropFlags.None);
}
