using Kiln;

namespace KilnShaper.Props;

/// <summary>Only a new copy needs this. Never touch the original, the template, a storage box or a chest configured
/// through the Chests tool. The game uses the container's version on first open. Its disable-on-destroy flag and
/// Kiln's separate refill policies don't control that roll.</summary>
[ServerOnly]
internal sealed class PastedChestLoot(Action<string> log)
{
    private const string Key = "pasted-empty";
    private int matched = -1;
    private bool restoreWarning;
    private readonly HashSet<EntityId> checkedIds = [];

    // EntityData matches a nearby prop of this template after a restart. Check the exact saved placement too,
    // so another chest next to a removed copy cannot inherit its empty state.
    internal sealed record Mark(Guid Template, double X, double Y, double Z)
    {
        public static Mark Of(PlacedProp prop) => new(prop.Template, prop.Position.X, prop.Position.Y, prop.Position.Z);
    }

    public static bool Applies(string template, bool allow) =>
        !allow && template.StartsWith("LootChest_", StringComparison.OrdinalIgnoreCase);

    public static async Task<bool> Suppress(EntityId entity)
    {
        try
        {
            if (entity.IsNone || !World.Available) return false;
            // Some LootChest_ templates are fixed rewards without a random roll.
            if (!World.Has(entity, "RandomLoot")) return true;
            if (!World.SupportsTrackedWrites || !World.Has(entity, "RandomLootContainer")) return false;
            if (!EntityData.Available || Build.Prop(entity) is not { } copy) return false;
            // The game's version is replicated but isn't a tracked save field on build 27235125.
            // Store a mark only on this entity. A template that never saves needs it only this session.
            if (EntityData.IsPersistent(entity))
                EntityData.Set(entity, Key, Mark.Of(copy));
            else if (Spawn.Template(copy.Template)?.NeverSaved != true) return false;
            var result = await World.WriteField(entity, "RandomLootContainer", "spawnedLootVersion", 1u);
            return result.Ok && result.Kept != false;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return false; }
    }

    public void Reset() { matched = -1; restoreWarning = false; checkedIds.Clear(); }

    public void RestoreMatches()
    {
        if (!EntityData.Available || !Saves.WorldDataReady || !World.Available || !Build.Available
            || !World.SupportsTrackedWrites) return;
        try
        {
            if (WorldData.WorldId is null || EntityData.Matched == matched) return;
            int now = EntityData.Matched;
            if (now < matched) checkedIds.Clear();
            foreach (var id in EntityData.Entities)
            {
                if (checkedIds.Contains(id) || !EntityData.TryGet<Mark>(id, Key, out var saved)) continue;
                if (Build.Prop(id) is not { } prop || !Applies(prop.TemplateName, false) || saved != Mark.Of(prop)) continue;
                checkedIds.Add(id);
                _ = Restore(id);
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

    private async Task Restore(EntityId entity)
    {
        if (!await Suppress(entity)) log("Kiln Shaper could not restore a pasted chest's empty state.");
    }

    // A redo creates new entities internally, bypassing the placement adapter. An undo restoring an original,
    // another mod's edit and chests already in the world are outside this policy.
    public void Redone(BuildEditEvent edit, bool allow)
    {
        if (allow || edit.Kind != BuildEditKind.Redo || edit.Origin != "kiln-shaper" || !Build.Available) return;
        foreach (var id in edit.PropsPlaced)
            if (Build.Prop(id) is { } copy && Applies(copy.TemplateName, false))
                _ = GuardRedo(copy);
    }

    private async Task GuardRedo(PlacedProp copy)
    {
        try
        {
            if (await Suppress(copy.Entity)) return;
            // No transaction is open after a redo. Only withdraw our own unchanged, still empty copy.
            if (Build.Prop(copy.Entity) == copy && Build.RemoveProp(copy.Entity,
                new BuildOptions { Journal = false, KeepFilledContainers = true, Flags = BuildFlags.InBases }))
                log("Kiln Shaper removed an empty redone chest because the game would not disable its loot roll.");
            else log("Kiln Shaper could not disable the loot roll on a redone chest. It may have changed. Check the copy.");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            log($"Kiln Shaper could not check a redone loot chest ({e.Message}).");
        }
    }
}
