using Kiln;
using KilnShaper.Ops;
using KilnShaper.Props;

namespace KilnShaper.Operations;

/// <summary>The order objects go in when an edit takes them away over several ticks. The game destroys an object within 16 ticks
/// after the object it is attached to is gone (a candle whose table was removed), so an edit that took the table first would find
/// no candle left to remember for Undo. What is attached goes first, then what carried it.</summary>
internal static class RemovalOrder
{
    // The game looks at an object every 16th tick, and finds what it is attached to at its first or second look.
    private const int TwoLooks = 32;

    /// <summary><see cref="Of"/> for objects that are about to go. The game hasn't found out yet what one placed a moment ago (a
    /// paste, an undo) is attached to. Objects that go over several ticks wait for that, all together at most two of the game's looks:
    /// in the air inside a base it never finds anything. Those that fit in one tick go in one tick instead. Tick thread, before
    /// the edit's first change; null when it is canceled.</summary>
    /// <param name="attached">As for <see cref="Of"/>, as read a moment ago; asked again where it is unknown.</param>
    public static async Task<(int[] Order, bool[] WithPrevious)?> WhenSettledAsync(OperationContext ctx, IPropWorld world,
        IReadOnlyList<PlacedProp> objects, EntityId?[] attached)
    {
        int perTick = CellIo.ObjectsPerTick(ctx);
        bool fitOneTick = objects.Count <= perTick, together = false;
        var pace = new CellIo.Pacer(ctx, 4 * perTick, throwOnCancel: false);
        for (int i = 0; i < objects.Count; i++)
        {
            if (attached[i] is not null) continue;
            await pace.Step();
            var entity = objects[i].Entity;
            while (!ctx.Cancel.IsCancellationRequested && world.Settling(entity))
            {
                together = fitOneTick;
                if (fitOneTick || pace.Waited >= TwoLooks) break;
                await pace.NextTick();
            }
            if (ctx.Cancel.IsCancellationRequested) return null;
            attached[i] = world.AttachedTo(entity);
        }
        var (order, withPrevious) = Of(objects, attached);
        if (together) withPrevious.AsSpan(1).Fill(true);
        return (order, withPrevious);
    }

    /// <summary>The order as places in <paramref name="objects"/>, and for each step whether it shares the tick of the step before
    /// it: objects attached to one another in a ring have no first one, so they go together.</summary>
    /// <param name="attached">What each object is attached to (<see cref="IPropWorld.AttachedTo"/>); null: unknown.</param>
    /// <remarks>Otherwise those that may be attached to any other first, and from the top down: most stand on what is below.</remarks>
    public static (int[] Order, bool[] WithPrevious) Of(IReadOnlyList<PlacedProp> objects, IReadOnlyList<EntityId?> attached)
    {
        int count = objects.Count;
        var places = new Dictionary<EntityId, int>(count);
        for (int i = 0; i < count; i++) places.TryAdd(objects[i].Entity, i);
        var carrier = new int[count];
        var carried = new int[count];
        for (int i = 0; i < count; i++)
        {
            carrier[i] = attached[i] is { IsNone: false } to && places.TryGetValue(to, out int on) && on != i ? on : -1;
            if (carrier[i] >= 0) carried[carrier[i]]++;
        }
        var fromTheTop = Enumerable.Range(0, count).OrderBy(i => attached[i] is not null).ThenByDescending(i => objects[i].Position.Y).ToArray();
        var rank = new int[count];
        for (int r = 0; r < count; r++) rank[fromTheTop[r]] = r;
        var free = new PriorityQueue<int, int>();
        foreach (int i in fromTheTop)
            if (carried[i] == 0) free.Enqueue(i, rank[i]);
        var order = new List<int>(count);
        var withPrevious = new bool[count];
        var gone = new bool[count];
        while (free.TryDequeue(out int i, out _))
        {
            order.Add(i);
            gone[i] = true;
            if (carrier[i] is >= 0 and var on && --carried[on] == 0) free.Enqueue(on, rank[on]);
        }
        // Only rings are left.
        foreach (int first in fromTheTop)
            for (int i = first; !gone[i]; i = carrier[i])
            {
                withPrevious[order.Count] = i != first;
                order.Add(i);
                gone[i] = true;
            }
        return ([.. order], withPrevious);
    }
}
