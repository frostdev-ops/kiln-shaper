using Kiln;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.Client;

/// <summary>What the client knows about the ground round the marked area: the server's answer and the line it makes.</summary>
public sealed record GroundKnown(SelectionShape Shape, AreaGroundData Data, GroundPiece[] Line)
{
    /// <summary>Whether it is about this area.</summary>
    public bool About(SelectionWire? area) => area is not null && area.Shape == Shape && area.Bounds == Data.Box;
}

/// <summary>The client's side of the ground line. It asks the server about the marked area once the area has stopped changing for
/// a moment, and again after a change was made; only while something shows the answer, and never more often than every
/// <see cref="Pace"/>, so the reads a player's card needs are never used up by it. An answer for an older area is dropped, and a
/// server that refuses it leaves the area without a line. All on the client's tick thread, but <see cref="Showing"/> and
/// <see cref="Current"/>.</summary>
public sealed class AreaGroundWatch(Func<long> clock, Func<uint> ask, Action<uint> cancel)
{
    /// <summary>Milliseconds: how long the area has to stay as it is, the least between two questions, how long after something
    /// last showed the answer it still counts as shown, how long an answer is waited for, and the wait after "too fast".</summary>
    public const long Settle = 300, Pace = 1500, Shown = 500, GiveUp = 10_000, Backoff = 5_000;

    private const long Never = long.MinValue / 2;

    private SelectionWire? area;
    private GroundKnown? known;
    private long changedAt, askedAt = Never, shownAt = Never, notBefore = Never;
    private uint pending;
    private bool stale;

    /// <summary>The last answer, or null (any thread). It may be a frame behind the marked area: see <see cref="GroundKnown.About"/>.</summary>
    public GroundKnown? Current => Volatile.Read(ref known);

    /// <summary>Something that shows the answer is on screen (any thread).</summary>
    public void Showing() => Volatile.Write(ref shownAt, clock());

    /// <summary>One client tick with the marked area (null: none) and whether this server can be asked at all.</summary>
    public void Tick(SelectionWire? marked, bool canAsk)
    {
        if (marked is null || marked.Shape == SelectionShape.Curve || !canAsk)
        {
            Reset();
            return;
        }
        long now = clock();
        if (!marked.Equals(area))
        {
            Reset();
            (area, changedAt, stale) = (marked, now, true);
        }
        if (pending != 0 && now - askedAt > GiveUp) (pending, stale) = (0, true);
        if (!stale || pending != 0 || now - changedAt < Settle || now - askedAt < Pace || now < notBefore ||
            now - Volatile.Read(ref shownAt) > Shown) return;
        pending = ask();
        if (pending != 0) (askedAt, stale) = (now, false);
    }

    /// <summary>A change was made in the world: what is known may not hold any more. It stays shown until the new answer is here.</summary>
    public void Changed() => (changedAt, stale) = (clock(), area is not null);

    /// <summary>Forgets the area and what was known about it.</summary>
    public void Reset()
    {
        if (pending != 0) cancel(pending);
        (pending, area, stale) = (0, null, false);
        Volatile.Write(ref known, null);
    }

    /// <summary>Takes the server's answer to a question of this watch; false for any other result.</summary>
    public bool Answer(ShaperResult result)
    {
        if (result.Op != AreaGroundData.Op) return false;
        if (result.Id != pending || area is null) return true;
        pending = 0;
        if (AreaGroundData.TryRead(result.Data, out var data) && data.Box == area.Bounds)
            Volatile.Write(ref known, new(area.Shape, data, GroundLine.Pieces(data)));
        else stale = true; // about another area than the one marked here: asked again
        return true;
    }

    /// <summary>Takes the server's refusal of a question of this watch; false for any other refusal.</summary>
    public bool Refused(ShaperRefusal refusal)
    {
        if (refusal.Op != AreaGroundData.Op) return false;
        if (refusal.Id != pending) return true;
        pending = 0;
        // Too fast or busy: later. Anything else (a server that doesn't know the question): no line for this area.
        if (refusal.Code is RefusalCode.RateLimited or RefusalCode.Busy) (stale, notBefore) = (true, clock() + Backoff);
        else Volatile.Write(ref known, null); // asked after a change: the line from before it may be wrong by now
        return true;
    }
}
