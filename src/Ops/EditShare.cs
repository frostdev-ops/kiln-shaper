using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Server;

namespace KilnShaper.Ops;

/// <summary>How the players who edit at the same moment share the server: the time their edits take of a tick, and Kiln's two
/// worker slots. One per <see cref="ShaperServices"/>.</summary>
internal sealed class EditShare
{
    /// <summary>All running edits together take at most this many times one edit's time a tick
    /// (<see cref="ShaperServerSettings.EditMsPerTick"/>): up to this many players each have the full time, more divide it
    /// evenly. An edit always does at least its next piece (one engine block, or one chunk where every cell is counted), so
    /// it moves on every tick however many there are.</summary>
    public const int FullShares = 4;

    // A player counts as editing this long after an edit of theirs last asked for time: between two steps (planning off the
    // tick, the next dab of a brush) the others' share stays the same.
    private const long EditingMs = 1000;

    private static readonly ConditionalWeakTable<ShaperServices, EditShare> Shares = new();
    private readonly Dictionary<EntityId, long> editing = [];
    private readonly Dictionary<EntityId, int> planning = [];

    /// <summary>The server's share, or null in a bare test.</summary>
    public static EditShare? Of(OperationContext ctx) => ctx.Services is { } services ? Shares.GetOrCreateValue(services) : null;

    /// <summary>The milliseconds <paramref name="player"/>'s edit may take of this tick, out of the <paramref name="full"/> an
    /// edit has when it is alone. <paramref name="now"/> in milliseconds.</summary>
    public double Take(EntityId player, double full, long now)
    {
        lock (editing)
        {
            editing[player] = now;
            if (editing.Count > FullShares)
                foreach (var (other, last) in editing)
                    if (now - last > EditingMs) editing.Remove(other);
            return editing.Count <= FullShares ? full : full * FullShares / editing.Count;
        }
    }

    /// <summary>Marks <paramref name="player"/>'s change as being worked out until disposed.</summary>
    public IDisposable Plan(EntityId player)
    {
        lock (planning) planning[player] = planning.GetValueOrDefault(player) + 1;
        return new Planning(this, player);
    }

    /// <summary>Whether another player's change is being worked out, or waits for a worker.</summary>
    public bool OthersPlan(EntityId player)
    {
        lock (planning) return planning.Count > (planning.ContainsKey(player) ? 1 : 0);
    }

    private sealed class Planning(EditShare share, EntityId player) : IDisposable
    {
        private bool done;
        public void Dispose()
        {
            lock (share.planning)
            {
                if (done) return;
                done = true;
                if (--share.planning[player] == 0) share.planning.Remove(player);
            }
        }
    }
}
