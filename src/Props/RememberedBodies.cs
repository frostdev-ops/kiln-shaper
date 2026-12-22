using Kiln;

namespace KilnShaper.Props;

/// <summary>The objects whose body meets a box, without asking Kiln each time. For every question Kiln reads the shapes of all
/// loaded objects, on the tick, and the preview of a copy that is moved about asks again for each step. So one search takes in some
/// room around the box, and later questions inside it are answered from that search, as long as the same objects still stand there
/// (their positions are quick to read). Tick thread.</summary>
/// <param name="search">Kiln's search.</param>
/// <param name="standing">The objects whose position is in a box.</param>
/// <param name="get">An object as it is now, or null when it is gone.</param>
/// <param name="now">Milliseconds.</param>
internal sealed class RememberedBodies(Func<WorldPosition, WorldPosition, PropOverlap> search,
    Func<WorldPosition, WorldPosition, IReadOnlyList<PlacedProp>> standing, Func<EntityId, PlacedProp?> get, Func<long> now)
{
    /// <summary>The room around a box a search takes in, in metres.</summary>
    internal const double Room = 8;

    private const long Lasting = 60_000;
    private const int Most = 4;

    private sealed record Search(WorldAabb Area, PropOverlap Found, IReadOnlyList<PlacedProp> Standing, PlacedProp[] FromOutside, long Until);

    // The newest last.
    private readonly List<Search> searches = [];
    // Room around the box made an answer incomplete (ground there isn't loaded): until then only the box itself is searched.
    private long exactUntil;

    public PropOverlap Meeting(WorldPosition min, WorldPosition max)
    {
        var box = new WorldAabb(min, max);
        long at = now();
        searches.RemoveAll(s => at >= s.Until);
        for (int i = searches.Count - 1; i >= 0; i--)
        {
            var s = searches[i];
            if (!s.Area.Contains(min) || !s.Area.Contains(max)) continue;
            if (Unchanged(s)) return In(s.Found, box);
            searches.RemoveAt(i);
        }
        if (at >= exactUntil)
        {
            var wide = new WorldAabb(new(min.X - Room, min.Y - Room, min.Z - Room), new(max.X + Room, max.Y + Room, max.Z + Room));
            var around = search(wide.Min, wide.Max);
            // An object Kiln can't measure makes every answer incomplete, for the box alone too.
            if (around.Complete || around.Undecided > 0) return In(Keep(wide, around, at).Found, box);
            exactUntil = at + Lasting;
        }
        var found = search(min, max);
        if (found.Complete || found.Scanned > 0) Keep(box, found, at);
        return found;
    }

    /// <summary>The server stops: the next one in this process has other objects.</summary>
    public void Reset()
    {
        searches.Clear();
        exactUntil = 0;
    }

    private Search Keep(WorldAabb area, PropOverlap found, long at)
    {
        var here = standing(area.Min, area.Max);
        var made = new Search(area, found, here, found.Matches.Select(m => m.Prop).Where(p => !area.Contains(p.Position)).ToArray(), at + Lasting);
        if (searches.Count == Most) searches.RemoveAt(0);
        searches.Add(made);
        return made;
    }

    private bool Unchanged(Search s) => s.FromOutside.All(p => get(p.Entity) == p) && standing(s.Area.Min, s.Area.Max).SequenceEqual(s.Standing);

    private static PropOverlap In(PropOverlap found, WorldAabb box) =>
        found with { Matches = found.Matches.Where(m => m.Collider is not { } body || body.Intersects(box)).ToArray() };
}
