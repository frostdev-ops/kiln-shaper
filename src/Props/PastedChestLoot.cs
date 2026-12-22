using Kiln;

namespace KilnShaper.Props;

internal interface IPastedChestHost
{
    bool WorldAvailable { get; }
    bool BuildAvailable { get; }
    bool EntityDataAvailable { get; }
    bool WorldDataReady { get; }
    bool SupportsTrackedWrites { get; }
    string? WorldId { get; }
    int Matched { get; }
    IReadOnlyList<EntityId> MarkedEntities { get; }
    bool HasCustomChestPolicy(EntityId entity);
    bool HasComponent(EntityId entity, string component);
    PlacedProp? GetProp(EntityId entity);
    bool IsPersistent(EntityId entity);
    bool IsNeverSaved(Guid template);
    bool HasMark(EntityId entity);
    bool TryGetMark(EntityId entity, out PastedChestLoot.Mark? mark);
    void SetMark(EntityId entity, PastedChestLoot.Mark mark);
    bool RemoveMark(EntityId entity);
    Task<bool> WriteSpawnedLootVersionAsync(EntityId entity, uint version);
    bool RemoveUnchangedEmptyProp(EntityId entity);
}

[ServerOnly]
internal sealed class KilnPastedChestHost : IPastedChestHost
{
    public bool WorldAvailable => World.Available;
    public bool BuildAvailable => Build.Available;
    public bool EntityDataAvailable => EntityData.Available;
    public bool WorldDataReady => Saves.WorldDataReady;
    public bool SupportsTrackedWrites => World.Available && World.SupportsTrackedWrites;
    public string? WorldId => WorldData.WorldId;
    public int Matched => EntityData.Available ? EntityData.Matched : 0;
    public IReadOnlyList<EntityId> MarkedEntities => EntityData.Available ? EntityData.Entities : [];
    public bool HasCustomChestPolicy(EntityId entity) => LootChests.Available && LootChests.Get(entity) is not null;
    public bool HasComponent(EntityId entity, string component) => World.Available && World.Has(entity, component);
    public PlacedProp? GetProp(EntityId entity) => Build.Available ? Build.Prop(entity) : null;
    public bool IsPersistent(EntityId entity) => EntityData.Available && EntityData.IsPersistent(entity);
    public bool IsNeverSaved(Guid template) => Spawn.Available && Spawn.Template(template)?.NeverSaved == true;
    public bool HasMark(EntityId entity) => EntityData.Available && EntityData.Has(entity, PastedChestLoot.Key);
    public bool TryGetMark(EntityId entity, out PastedChestLoot.Mark? mark)
    {
        if (EntityData.Available && EntityData.TryGet<PastedChestLoot.Mark>(entity, PastedChestLoot.Key, out var value))
        {
            mark = value;
            return true;
        }
        mark = null;
        return false;
    }
    public void SetMark(EntityId entity, PastedChestLoot.Mark mark)
    {
        if (EntityData.Available) EntityData.Set(entity, PastedChestLoot.Key, mark);
    }
    public bool RemoveMark(EntityId entity) => EntityData.Available && EntityData.Remove(entity, PastedChestLoot.Key);
    public async Task<bool> WriteSpawnedLootVersionAsync(EntityId entity, uint version)
    {
        if (!World.Available || !World.SupportsTrackedWrites) return false;
        var result = await World.WriteField(entity, "RandomLootContainer", "spawnedLootVersion", version);
        return result.Ok && result.Kept != false;
    }
    public bool RemoveUnchangedEmptyProp(EntityId entity) => Build.Available && Build.RemoveProp(entity,
        new BuildOptions { Journal = false, KeepFilledContainers = true, Flags = BuildFlags.InBases });
}

/// <summary>Only a new copy needs this. Never touch the original, the template, a storage box or a chest configured
/// through the Chests tool. The game uses the container's version on first open. Its disable-on-destroy flag and
/// Kiln's separate refill policies don't control that roll.</summary>
[ServerOnly]
internal sealed class PastedChestLoot
{
    internal const string Key = "pasted-empty";
    private const int MaxRestoreAttempts = 3;
    private static readonly KilnPastedChestHost DefaultHost = new();
    private readonly Action<string> log;
    private readonly IPastedChestHost host;
    private string? worldId;
    private int matched = -1;
    private int generation;
    private bool restoreWarning;
    private bool retryPending;
    private readonly HashSet<EntityId> restored = [];
    private readonly HashSet<EntityId> inFlight = [];
    private readonly Dictionary<EntityId, int> failures = [];

    public PastedChestLoot(Action<string> log) : this(log, DefaultHost) { }

    internal PastedChestLoot(Action<string> log, IPastedChestHost host)
    {
        this.log = log;
        this.host = host;
    }

    // EntityData matches a nearby prop of this template after a restart. Check the saved placement within Kiln's
    // 0.01 m exact tolerance so float/JSON drift still matches while another chest beside a removed copy cannot inherit it.
    internal sealed record Mark(Guid Template, double X, double Y, double Z)
    {
        internal const double PositionTolerance = 0.01;
        public static Mark Of(PlacedProp prop) => new(prop.Template, prop.Position.X, prop.Position.Y, prop.Position.Z);
        public bool Matches(PlacedProp prop)
        {
            if (Template != prop.Template) return false;
            double dx = X - prop.Position.X, dy = Y - prop.Position.Y, dz = Z - prop.Position.Z;
            return dx * dx + dy * dy + dz * dz <= PositionTolerance * PositionTolerance;
        }
    }

    public static bool Applies(string template, bool allow) =>
        !allow && template.StartsWith("LootChest_", StringComparison.OrdinalIgnoreCase);

    /// <summary>Takes an object away outside any undo step, unless it holds items (or that can't be read).</summary>
    internal static bool RemoveUnchangedEmpty(EntityId entity) => DefaultHost.RemoveUnchangedEmptyProp(entity);

    public static Task<bool> Suppress(EntityId entity) => SuppressAsync(DefaultHost, entity, writeMark: true);

    internal static async Task<bool> SuppressAsync(IPastedChestHost host, EntityId entity, bool writeMark = true)
    {
        bool addedMark = false;
        try
        {
            if (entity.IsNone || !host.WorldAvailable) return false;
            // Never alter a chest configured through Shaper's Chests tool.
            if (host.HasCustomChestPolicy(entity)) return true;
            // Some LootChest_ templates are fixed rewards without a random roll.
            if (!host.HasComponent(entity, "RandomLoot")) return true;
            if (!host.SupportsTrackedWrites || !host.HasComponent(entity, "RandomLootContainer")) return false;
            if (!host.EntityDataAvailable || !host.BuildAvailable || host.GetProp(entity) is not { } copy) return false;
            // The game's version is replicated but isn't a tracked save field on build 27235125.
            // Store a mark only on this entity. A template that never saves needs it only this session.
            if (writeMark)
            {
                if (host.IsPersistent(entity))
                {
                    addedMark = !host.HasMark(entity);
                    host.SetMark(entity, Mark.Of(copy));
                }
                else if (!host.IsNeverSaved(copy.Template)) return false;
            }
            bool ok = await host.WriteSpawnedLootVersionAsync(entity, 1u);
            if (!ok && addedMark) TryRemoveMark(host, entity);
            return ok;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (addedMark) TryRemoveMark(host, entity);
            return false;
        }
    }

    private static void TryRemoveMark(IPastedChestHost host, EntityId entity)
    {
        try { host.RemoveMark(entity); }
        catch (Exception e) when (e is not OutOfMemoryException) { }
    }

    public void Reset()
    {
        worldId = null;
        matched = -1;
        generation++;
        restoreWarning = false;
        retryPending = false;
        restored.Clear();
        inFlight.Clear();
        failures.Clear();
    }

    public void RestoreMatches()
    {
        if (!host.EntityDataAvailable || !host.WorldDataReady || !host.WorldAvailable || !host.BuildAvailable
            || !host.SupportsTrackedWrites) return;
        try
        {
            if (host.WorldId is not { } currentWorld) return;
            if (!string.Equals(currentWorld, worldId, StringComparison.Ordinal))
            {
                worldId = currentWorld;
                matched = -1;
                generation++;
                retryPending = false;
                restored.Clear();
                inFlight.Clear();
                failures.Clear();
            }
            int now = host.Matched;
            if (now == matched && !retryPending) return;
            if (now < matched)
            {
                generation++;
                restored.Clear();
                inFlight.Clear();
                failures.Clear();
            }
            retryPending = false;
            int currentGen = generation;
            foreach (var id in host.MarkedEntities)
            {
                if (restored.Contains(id) || inFlight.Contains(id)) continue;
                if (failures.TryGetValue(id, out int attempts) && attempts >= MaxRestoreAttempts) continue;
                if (host.HasCustomChestPolicy(id)) { restored.Add(id); continue; }
                if (!host.TryGetMark(id, out var saved) || saved is null) continue;
                if (host.GetProp(id) is not { } prop || !Applies(prop.TemplateName, false) || !saved.Matches(prop)) continue;
                inFlight.Add(id);
                _ = Restore(id, currentGen);
            }
            matched = now;
            restoreWarning = false;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (restoreWarning) return;
            restoreWarning = true;
            log($"Kiln Shaper could not restore pasted chest settings ({e.Message}).");
        }
    }

    private async Task Restore(EntityId entity, int gen)
    {
        try
        {
            bool ok = await SuppressAsync(host, entity, writeMark: false);
            if (gen != generation) return;
            if (ok)
            {
                restored.Add(entity);
                failures.Remove(entity);
                return;
            }
            int attempts = failures.GetValueOrDefault(entity) + 1;
            failures[entity] = attempts;
            if (attempts == 1) log("Kiln Shaper could not restore a pasted chest's empty state.");
            if (attempts < MaxRestoreAttempts) retryPending = true;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (gen != generation) return;
            int attempts = failures.GetValueOrDefault(entity) + 1;
            failures[entity] = attempts;
            if (attempts == 1) log($"Kiln Shaper could not restore a pasted chest's empty state ({e.Message}).");
            if (attempts < MaxRestoreAttempts) retryPending = true;
        }
        finally
        {
            if (gen == generation) inFlight.Remove(entity);
        }
    }

    // A redo creates new entities internally, bypassing the placement adapter. An undo restoring an original,
    // another mod's edit and chests already in the world are outside this policy.
    public void Redone(BuildEditEvent edit, bool allow) => Redone(edit.Kind, edit.Origin, edit.PropsPlaced, allow);

    internal void Redone(BuildEditKind kind, string origin, IReadOnlyList<EntityId> propsPlaced, bool allow)
    {
        if (allow || kind != BuildEditKind.Redo || origin != "kiln-shaper" || !host.BuildAvailable) return;
        int currentGen = generation;
        foreach (var id in propsPlaced)
            if (!host.HasCustomChestPolicy(id) && host.GetProp(id) is { } copy && Applies(copy.TemplateName, false))
                _ = GuardRedo(copy, currentGen);
    }

    private async Task GuardRedo(PlacedProp copy, int gen)
    {
        try
        {
            if (await SuppressAsync(host, copy.Entity, writeMark: true))
            {
                if (gen == generation) restored.Add(copy.Entity);
                return;
            }
            // Never touch a chest configured through the Chests tool.
            if (host.HasCustomChestPolicy(copy.Entity)) return;
            // No transaction is open after a redo. Only withdraw our own unchanged, still empty copy.
            if (host.GetProp(copy.Entity) == copy && host.RemoveUnchangedEmptyProp(copy.Entity))
                log("Kiln Shaper removed an empty redone chest because the game would not disable its loot roll.");
            else log("Kiln Shaper could not disable the loot roll on a redone chest. It may have changed. Check the copy.");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            log($"Kiln Shaper could not check a redone loot chest ({e.Message}).");
        }
    }
}
