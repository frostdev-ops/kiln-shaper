using System.Runtime.CompilerServices;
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

/// <summary>What one undo or redo has to tell the player who asked for it (<see cref="PropHistory.Listen"/>).</summary>
internal sealed class ReversalNote
{
    /// <summary>The objects it brought back without their item.</summary>
    public int WithoutItem { get; set; }

    /// <summary>A sentence that starts with a space, or "".</summary>
    public string Text(string? language) => WithoutItem == 0 ? "" : " " + (WithoutItem == 1
        ? ShaperLocale.In(language, "props.history.no_item_one", WithoutItem) : ShaperLocale.In(language, "props.history.no_item_other", WithoutItem));
}

/// <summary>SEC-4: keeps undo and redo from giving an object's item, or a loot chest's loot, a second time, and from losing it.
/// <para>Shaper moves an object by placing a fresh one and removing the old one. Kiln's undo skips a placed object that is
/// gone and still puts the removed one back, with its item. So this follows every object that gives an item as one
/// <see cref="Piece"/>, through its moves, undos and redos: whichever object holds the piece gives the item, and one that
/// comes back while another holds it (or gave it) comes back without. A chest that was opened comes back opened.</para>
/// <para>Kiln says after each undo and redo which objects it put back (new ids) and which it took away, but not which edit
/// put back which one. An object is recognised by its kind and its exact spot, the direction and the edit's name; equal
/// objects on one spot may stand in for each other, and still never give more items than there were.</para>
/// <para>For this server session only, as the undo history is.</para></summary>
[ServerOnly]
internal sealed class PropHistory(IPropHistoryHost host)
{
    /// <summary>The running server's.</summary>
    internal static PropHistory Shared { get; } = new(new KilnPropHistoryHost());

    /// <summary>Removals remembered at once; the oldest go first (far more than the undo history keeps).</summary>
    internal const int MaxRemembered = 65_536;

    public Action<string> Log { get; set; } = static _ => { };

    // One object as its players know it, whatever id it has now. It has one item to give.
    private sealed class Piece
    {
        /// <summary>The object that gives the item. None while the history has it (Shaper, an undo or a redo took the object
        /// away). An object that went any other way has given it.</summary>
        public EntityId Holder = EntityId.None;
        /// <summary>The undo or redo that took it from its holder last.</summary>
        public long FreedIn;
    }

    private readonly record struct Spot(Guid Template, WorldPosition Position)
    {
        public static Spot Of(PlacedProp p) => new(p.Template, p.Position);
        /// <summary>The game may have given a gone object's id to another one.</summary>
        public bool IsStill(Spot other) => Template == other.Template && Position.DistanceTo(other.Position) < 0.05;
    }

    // An object in the world that gives an item or is a loot chest, placed by Shaper or put back by an undo or redo.
    private sealed class Standing(Piece piece, Spot spot, uint item, bool chest)
    {
        public Piece Piece { get; set; } = piece;
        public Spot Spot { get; } = spot;
        public uint Item { get; set; } = item;
        public bool Chest { get; } = chest;
        public bool Rolled { get; set; }
    }

    // One that was taken away and can come back. ByUndo: an undo took it away, so a redo brings it back; else an undo does.
    private sealed record Removal(EntityId Entity, Piece Piece, Spot Spot, uint Item, bool Rolled, bool ByUndo, string Edit)
    {
        public LinkedListNode<Removal>? Node;
    }

    private readonly Dictionary<EntityId, Standing> standing = [];
    private readonly Dictionary<Spot, List<Removal>> gone = [];
    private readonly Dictionary<EntityId, Removal> goneById = [];
    private readonly LinkedList<Removal> oldestFirst = new();
    private readonly HashSet<EntityId> unopened = [];
    // What each running edit placed: Kiln records neither when the same edit takes it away again.
    private readonly ConditionalWeakTable<object, HashSet<EntityId>> placedBy = new();
    // Kiln's event says what an undo put back, not whose undo it was, and equal objects on one spot can't tell either. Kiln raises it
    // inside the call, however many ticks that waits, so the note goes along with the call.
    private static readonly AsyncLocal<ReversalNote?> asked = new();
    private int pruneAt = MaxRemembered;
    private long step;

    internal static bool GivesItem(PlacedProp p) => p.ItemId is not (0 or uint.MaxValue);
    private static uint ItemOf(PlacedProp p) => GivesItem(p) ? p.ItemId : 0;
    private static bool IsLootChest(PlacedProp p) => PastedChestLoot.Applies(p.TemplateName, false);

    /// <summary>Whether this object's loot was rolled; ask before removing it.</summary>
    public bool Rolled(PlacedProp prop) => IsLootChest(prop) && host.LootRolled(prop.Entity);

    /// <summary>Shaper placed <paramref name="id"/> in an edit that can be undone. <paramref name="prop"/> is the object as it
    /// stands now, or null for one that gives no item and holds no loot.</summary>
    public void Placed(EntityId id, PlacedProp? prop, BuildOptions options)
    {
        Forget(id);
        if (prop is null || !(GivesItem(prop) || IsLootChest(prop))) return;
        Stand(prop, new Piece { Holder = id });
        if (options.Transaction is { } edit) placedBy.GetOrCreateValue(edit).Add(id);
    }

    /// <summary>Shaper removed <paramref name="prop"/> in an edit that can be undone.</summary>
    public void Removed(PlacedProp prop, bool rolled, BuildOptions options)
    {
        var spot = Spot.Of(prop);
        var piece = standing.TryGetValue(prop.Entity, out var was) && was.Spot.IsStill(spot) ? was.Piece : new Piece { Holder = prop.Entity };
        Forget(prop.Entity);
        if (options.Transaction is { } edit && placedBy.TryGetValue(edit, out var own) && own.Remove(prop.Entity)) return;
        if (piece.Holder == prop.Entity) piece.Holder = EntityId.None;
        if (GivesItem(prop) || IsLootChest(prop))
            Remember(new Removal(prop.Entity, piece, spot, ItemOf(prop), rolled, false, options.Label ?? ""));
    }

    /// <summary>The removal of <paramref name="before"/> was a move: <paramref name="copy"/> stands for it now.</summary>
    public void Moved(PlacedProp before, PlacedProp copy)
    {
        if (!GivesItem(copy) || !goneById.TryGetValue(before.Entity, out var removal) || removal.Item == 0) return;
        if (standing.TryGetValue(copy.Entity, out var stands)) stands.Piece = removal.Piece;
        else Stand(copy, removal.Piece);
        if (removal.Piece.Holder.IsNone) removal.Piece.Holder = copy.Entity;
        else _ = TakeItem(copy); // its item was given already, and the world hadn't taken it off the original yet
    }

    /// <summary>An undo or a redo ended: <paramref name="placed"/> are the objects it put back (their new ids),
    /// <paramref name="removed"/> the ones it took away and <paramref name="label"/> Kiln's name for it.</summary>
    public void Reversed(BuildEditKind kind, string? label, IReadOnlyList<EntityId> placed, IReadOnlyList<EntityId> removed)
    {
        if (kind is not (BuildEditKind.Undo or BuildEditKind.Redo) || placed.Count + removed.Count == 0) return;
        bool undo = kind == BuildEditKind.Undo;
        string prefix = undo ? "undo " : "redo ";
        string edit = label is not null && label.StartsWith(prefix, StringComparison.Ordinal) ? label[prefix.Length..] : label ?? "";
        step++;
        var taken = new List<Removal>();
        foreach (var id in removed)
        {
            if (!standing.TryGetValue(id, out var was)) continue;
            Forget(id);
            if (was.Piece.Holder == id) { was.Piece.Holder = EntityId.None; was.Piece.FreedIn = step; }
            if (was.Item != 0 || was.Chest) taken.Add(new Removal(id, was.Piece, was.Spot, was.Item, was.Rolled, undo, edit));
        }
        var waiting = new List<(PlacedProp Prop, bool Known)>();
        foreach (var id in placed)
        {
            Forget(id);
            if (host.Get(id) is not { } prop) continue;
            bool gives = GivesItem(prop), chest = IsLootChest(prop);
            if (!gives && !chest) continue;
            var was = Take(prop, byUndo: !undo, edit);
            var stands = Stand(prop, was?.Piece ?? new Piece());
            if (gives)
            {
                if (was is not null && stands.Piece.Holder.IsNone) stands.Piece.Holder = id;
                else waiting.Add((prop, was is not null));
            }
            if (!chest) continue;
            if (was is { Rolled: true }) { stands.Rolled = true; _ = KeepOpened(prop); }
            else unopened.Add(id);
        }
        if (waiting.Count > 0)
        {
            // Another object of the same kind that this step took away hands its item over, when nothing else claimed it.
            var left = taken.Where(t => t.Item != 0 && t.Piece.Holder.IsNone).ToList();
            foreach (var (prop, known) in waiting)
            {
                var stands = standing[prop.Entity];
                int from = left.FindIndex(t => t.Spot.Template == prop.Template && t.Item == prop.ItemId);
                if (from >= 0)
                {
                    stands.Piece = left[from].Piece;
                    left.RemoveAt(from);
                }
                if (from >= 0 || !known) stands.Piece.Holder = prop.Entity;
                else
                {
                    if (asked.Value is { } note) note.WithoutItem++;
                    _ = TakeItem(prop);
                }
            }
        }
        foreach (var t in taken) Remember(t);
        if (standing.Count <= pruneAt) return;
        foreach (var id in standing.Keys.Where(id => host.Get(id) is null).ToArray()) Forget(id);
        pruneAt = Math.Max(MaxRemembered, standing.Count * 2);
    }

    /// <summary>About once a second: a chest that undo brought back unopened may be opened before a redo takes it away.</summary>
    public void Watch()
    {
        if (unopened.Count == 0) return;
        foreach (var id in unopened.ToArray())
        {
            if (host.Get(id) is null) Forget(id);
            else if (host.LootRolled(id)) { unopened.Remove(id); standing[id].Rolled = true; }
        }
    }

    /// <summary>A new note for the undos and redos the caller runs from here on. Nobody else's reach it.</summary>
    public static ReversalNote Listen() => asked.Value = new();

    public void Reset()
    {
        standing.Clear(); gone.Clear(); goneById.Clear(); oldestFirst.Clear(); unopened.Clear(); placedBy.Clear();
        pruneAt = MaxRemembered;
    }

    private void Forget(EntityId id) { standing.Remove(id); unopened.Remove(id); }

    private Standing Stand(PlacedProp prop, Piece piece) =>
        standing[prop.Entity] = new Standing(piece, Spot.Of(prop), ItemOf(prop), IsLootChest(prop));

    private void Remember(Removal r)
    {
        if (!gone.TryGetValue(r.Spot, out var list)) gone[r.Spot] = list = [];
        list.Add(r);
        goneById[r.Entity] = r;
        r.Node = oldestFirst.AddLast(r);
        while (oldestFirst.Count > MaxRemembered) Drop(oldestFirst.First!.Value);
    }

    private void Drop(Removal r)
    {
        if (gone.TryGetValue(r.Spot, out var list) && list.Remove(r) && list.Count == 0) gone.Remove(r.Spot);
        if (goneById.TryGetValue(r.Entity, out var latest) && ReferenceEquals(latest, r)) goneById.Remove(r.Entity);
        if (r.Node is { } node) { oldestFirst.Remove(node); r.Node = null; }
    }

    // The removal this step reversed: usually the only one there. Among equal objects on one spot, the one whose piece this
    // step took from its holder, then one of an edit with this name, then the newest. A wrong pick between equal objects
    // never makes an item: each piece has one.
    private Removal? Take(PlacedProp prop, bool byUndo, string edit)
    {
        if (!gone.TryGetValue(Spot.Of(prop), out var list)) return null;
        Removal? best = null;
        int bestRank = -1;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            var r = list[i];
            if (r.ByUndo != byUndo || r.Item != ItemOf(prop)) continue;
            int rank = (r.Piece.Holder.IsNone && r.Piece.FreedIn == step ? 2 : 0) + (r.Edit == edit ? 1 : 0);
            if (rank > bestRank) (best, bestRank) = (r, rank);
        }
        if (best is not null) Drop(best);
        return best;
    }

    private async Task TakeItem(PlacedProp prop)
    {
        try
        {
            if (await host.ClearItem(prop.Entity))
            {
                if (standing.TryGetValue(prop.Entity, out var stands)) stands.Item = 0;
                return;
            }
            if (host.Get(prop.Entity) is not { } now) return; // the next undo or redo took it away meanwhile
            // The world wouldn't change it: one object is enough, and its item was already given (or its copy still stands).
            if (now == prop && host.RemoveUnchangedEmptyProp(prop.Entity))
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
