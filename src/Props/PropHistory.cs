using Kiln;
using KilnShaper.Protocol;

namespace KilnShaper.Props;

/// <summary>What <see cref="PropHistory"/> needs from the running world.</summary>
internal interface IPropHistoryHost
{
    PlacedProp? Get(EntityId entity);
    /// <summary>The loot chest has rolled its loot (it was opened, or its roll was switched off).</summary>
    bool LootRolled(EntityId entity);
    /// <summary>Taking the object apart no longer gives an item.</summary>
    Task<bool> ClearItem(EntityId entity);
    Task<bool> SuppressLoot(EntityId entity);
    bool RemoveUnchangedEmptyProp(EntityId entity);
}

[ServerOnly]
internal sealed class KilnPropHistoryHost : IPropHistoryHost
{
    public PlacedProp? Get(EntityId entity) => Build.Available ? Build.Prop(entity) : null;
    public bool LootRolled(EntityId entity) =>
        World.Available && World.TryRead<uint>(entity, "RandomLootContainer", out var version) && version != 0;
    public async Task<bool> ClearItem(EntityId entity)
    {
        // The game's UsedItem component is the item id alone; none is 0. A tracked write, so the save keeps it.
        if (!World.Available || !World.SupportsTrackedWrites) return false;
        var result = await World.WriteAt(entity, "UsedItem", 0, 0u);
        return result.Ok && result.Kept != false;
    }
    public Task<bool> SuppressLoot(EntityId entity) => PastedChestLoot.Suppress(entity);
    public bool RemoveUnchangedEmptyProp(EntityId entity) => PastedChestLoot.RemoveUnchangedEmpty(entity);
}

/// <summary>SEC-4: keeps undo and redo from giving an object's item, or a loot chest's loot, a second time.
/// <para>Shaper moves an object by placing a fresh one and removing the old one. Kiln's undo skips a placed object that is
/// gone and still puts the removed one back, with its item. So this remembers, for every object Shaper removes, what undo
/// must know when it brings the object back: the copy it was moved to, and whether its loot was rolled. After each undo and
/// redo (Kiln says on the same tick what it put back and what it took away) an object whose counterpart was not taken
/// away comes back without its item, and a chest that was opened comes back opened.</para>
/// <para>Only objects that give an item and loot chests are remembered, for this server session, as the undo history is.
/// Copies, pastes and cuts need nothing here: they never place an object with an item.</para></summary>
[ServerOnly]
internal sealed class PropHistory(IPropHistoryHost host)
{
    /// <summary>The running server's.</summary>
    internal static PropHistory Shared { get; } = new(new KilnPropHistoryHost());

    /// <summary>Removals remembered at once; the oldest go first (far more than the undo history keeps).</summary>
    internal const int MaxRemembered = 65_536;

    public Action<string> Log { get; set; } = static _ => { };

    // What identifies an object when undo puts it back under a new id: Kiln puts it exactly where it stood.
    private readonly record struct Spot(Guid Template, WorldPosition Position, uint Item)
    {
        public static Spot Of(PlacedProp p) => new(p.Template, p.Position, GivesItem(p) ? p.ItemId : 0);
    }

    private sealed class Gone(EntityId entity)
    {
        public EntityId Entity { get; } = entity;
        public bool Rolled { get; init; }
        /// <summary>The object that stands for this one while it is gone (a move), by its id now.</summary>
        public EntityId Counterpart { get; set; } = EntityId.None;
        public Spot CounterpartSpot { get; set; }
    }

    private readonly Dictionary<Spot, List<Gone>> gone = [];
    private readonly Queue<Spot> order = new();
    private readonly Dictionary<EntityId, List<Gone>> byCounterpart = [];
    private readonly Dictionary<EntityId, Spot> putBack = [];
    private readonly HashSet<EntityId> unopened = [], opened = [];
    private int withoutItem;

    internal static bool GivesItem(PlacedProp p) => p.ItemId is not (0 or uint.MaxValue);
    private static bool IsLootChest(PlacedProp p) => PastedChestLoot.Applies(p.TemplateName, false);

    /// <summary>Whether this object's loot was rolled; ask before removing it.</summary>
    public bool Rolled(PlacedProp prop) => IsLootChest(prop) && host.LootRolled(prop.Entity);

    /// <summary>Shaper removed <paramref name="prop"/> in an edit that can be undone.</summary>
    public void Removed(PlacedProp prop, bool rolled)
    {
        Forget(prop.Entity);
        if (GivesItem(prop) || rolled) Remember(Spot.Of(prop), new Gone(prop.Entity) { Rolled = rolled });
    }

    /// <summary>The removal of <paramref name="before"/> was a move: <paramref name="copy"/> stands for it now.</summary>
    public void Moved(PlacedProp before, PlacedProp copy)
    {
        if (!GivesItem(before)) return;
        var spot = Spot.Of(before);
        if (!gone.TryGetValue(spot, out var list) || list[^1].Entity != before.Entity) Remember(spot, new Gone(before.Entity));
        Pair(gone[spot][^1], copy.Entity, Spot.Of(copy));
    }

    /// <summary>An undo or a redo ended: <paramref name="placed"/> are the objects it put back (their new ids) and
    /// <paramref name="removed"/> the ones it took away.</summary>
    public void Reversed(BuildEditKind kind, IReadOnlyList<EntityId> placed, IReadOnlyList<EntityId> removed)
    {
        if (kind is not (BuildEditKind.Undo or BuildEditKind.Redo) || placed.Count + removed.Count == 0) return;
        var taken = removed.ToHashSet();
        var exchanged = new List<(Spot Spot, Gone Gone)>();
        foreach (var id in placed)
        {
            if (host.Get(id) is not { } prop || !(GivesItem(prop) || IsLootChest(prop))) continue;
            var spot = Spot.Of(prop);
            var was = Take(spot);
            // Where it stands for an object another edit moved, that edit's undo now looks for it under its new id.
            if (was is not null && byCounterpart.Remove(was.Entity, out var others))
                foreach (var other in others) Pair(other, id, other.CounterpartSpot);
            putBack[id] = spot;
            if (was is { Counterpart.IsNone: false })
            {
                if (taken.Remove(was.Counterpart))
                {
                    // The copy went and the original is back (or the other way round): the opposite step swaps them again.
                    putBack.Remove(was.Counterpart);
                    exchanged.Add((was.CounterpartSpot, new Gone(was.Counterpart) { Counterpart = id, CounterpartSpot = spot }));
                }
                else
                {
                    withoutItem++;
                    _ = TakeItem(prop);
                }
            }
            if (!IsLootChest(prop)) continue;
            if (was is { Rolled: true }) { opened.Add(id); _ = KeepOpened(prop); }
            else unopened.Add(id);
        }
        // Objects an earlier undo or redo put back and this one took away again: the opposite step brings them back.
        foreach (var id in taken)
            if (putBack.Remove(id, out var spot))
            {
                bool rolled = opened.Contains(id);
                if (rolled || spot.Item != 0) Remember(spot, new Gone(id) { Rolled = rolled });
                unopened.Remove(id);
                opened.Remove(id);
            }
        foreach (var (spot, g) in exchanged)
        {
            Remember(spot, g);
            Pair(g, g.Counterpart, g.CounterpartSpot);
        }
        if (putBack.Count > MaxRemembered)
            foreach (var id in putBack.Keys.Where(id => host.Get(id) is null).ToArray()) Forget(id);
    }

    /// <summary>About once a second: a chest that undo brought back unopened may be opened before a redo takes it away.</summary>
    public void Watch()
    {
        if (unopened.Count == 0) return;
        foreach (var id in unopened.ToArray())
        {
            if (host.Get(id) is null) Forget(id);
            else if (host.LootRolled(id)) { unopened.Remove(id); opened.Add(id); }
        }
    }

    /// <summary>What the undo or redo that just ended must tell the player (starts with a space), or "". Reading it clears it.</summary>
    public string TakeNote(string? language)
    {
        int n = withoutItem;
        withoutItem = 0;
        return n == 0 ? "" : " " + (n == 1 ? ShaperLocale.In(language, "props.history.no_item_one", n) : ShaperLocale.In(language, "props.history.no_item_other", n));
    }

    public void Reset()
    {
        gone.Clear(); order.Clear(); byCounterpart.Clear(); putBack.Clear(); unopened.Clear(); opened.Clear();
        withoutItem = 0;
    }

    private void Forget(EntityId id) { putBack.Remove(id); unopened.Remove(id); opened.Remove(id); }

    private void Pair(Gone g, EntityId counterpart, Spot spot)
    {
        g.Counterpart = counterpart;
        g.CounterpartSpot = spot;
        if (!byCounterpart.TryGetValue(counterpart, out var list)) byCounterpart[counterpart] = list = [];
        list.Add(g);
    }

    private void Unpair(Gone g)
    {
        if (g.Counterpart.IsNone || !byCounterpart.TryGetValue(g.Counterpart, out var list)) return;
        list.Remove(g);
        if (list.Count == 0) byCounterpart.Remove(g.Counterpart);
    }

    private void Remember(Spot spot, Gone g)
    {
        if (!gone.TryGetValue(spot, out var list)) gone[spot] = list = [];
        list.Add(g);
        order.Enqueue(spot);
        while (order.Count > MaxRemembered) Take(order.Dequeue(), newest: false);
    }

    // The newest removal at this spot (undo goes back in the opposite order), or the oldest to forget it.
    private Gone? Take(Spot spot, bool newest = true)
    {
        if (!gone.TryGetValue(spot, out var list)) return null;
        int index = newest ? list.Count - 1 : 0;
        var g = list[index];
        list.RemoveAt(index);
        if (list.Count == 0) gone.Remove(spot);
        Unpair(g);
        return g;
    }

    private async Task TakeItem(PlacedProp prop)
    {
        try
        {
            if (await host.ClearItem(prop.Entity)) return;
            // The world wouldn't change it: one object is enough, and its item was already given (or its copy still stands).
            if (host.Get(prop.Entity) == prop && host.RemoveUnchangedEmptyProp(prop.Entity))
                Log("Kiln Shaper took an object away again after an undo, because its item had already been given.");
            else Log("Kiln Shaper couldn't take the item off an object an undo brought back. Check that object.");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log($"Kiln Shaper couldn't take the item off an object an undo brought back ({e.Message}).");
        }
    }

    private async Task KeepOpened(PlacedProp chest)
    {
        try
        {
            if (!await host.SuppressLoot(chest.Entity)) Log("Kiln Shaper couldn't keep an opened loot chest opened after an undo.");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log($"Kiln Shaper couldn't keep an opened loot chest opened after an undo ({e.Message}).");
        }
    }
}
