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
    /// <summary>Ground round a player who has just arrived is loaded within seconds, and then the same question has a full answer. Until
    /// then it is asked again this often: a preview that is moved about asks several times a second.</summary>
    internal const long Loading = 2_000;
    private const int Most = 4;

    private sealed record Search(WorldAabb Area, PropOverlap Found, IReadOnlyList<PlacedProp> Standing, PlacedProp[] FromOutside, long Until);

    // The newest last.
    private readonly List<Search> searches = [];
    // Where room around the box made an answer incomplete (ground there isn't loaded): until then only the box itself is searched there.
    private readonly List<(WorldAabb Area, long Until)> exact = [];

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
        exact.RemoveAll(e => at >= e.Until);
        if (!exact.Exists(e => e.Area.Contains(min) && e.Area.Contains(max)))
        {
            var wide = new WorldAabb(new(min.X - Room, min.Y - Room, min.Z - Room), new(max.X + Room, max.Y + Room, max.Z + Room));
            var around = search(wide.Min, wide.Max);
            if (!around.Complete && around.Scanned == 0) return around; // Kiln couldn't look at all, nor will it for less
            if (!ForItsGround(around)) return In(Keep(wide, around, at), box);
            if (exact.Count == Most) exact.RemoveAt(0);
            exact.Add((wide, at + Loading));
        }
        return Keep(box, search(min, max), at);
    }

    // Whether an answer is incomplete for the ground it was asked about. An object Kiln can't measure makes every answer incomplete,
    // wherever it stands, and Kiln counts those. Its reason can name both.
    private static bool ForItsGround(PropOverlap found) => !found.Complete && (found.Undecided == 0 ||
        found.Reason.Contains("not loaded", StringComparison.Ordinal) || found.Reason.Contains("residency", StringComparison.Ordinal));

    /// <summary>The server stops: the next one in this process has other objects.</summary>
    public void Reset()
    {
        searches.Clear();
        exact.Clear();
    }

    private PropOverlap Keep(WorldAabb area, PropOverlap found, long at)
    {
        if (!found.Complete && found.Scanned == 0) return found;
        var here = standing(area.Min, area.Max);
        if (searches.Count == Most) searches.RemoveAt(0);
        searches.Add(new(area, found, here, found.Matches.Select(m => m.Prop).Where(p => !area.Contains(p.Position)).ToArray(),
            at + (ForItsGround(found) ? Loading : Lasting)));
        return found;
    }

    private bool Unchanged(Search s) => s.FromOutside.All(p => get(p.Entity) == p) && standing(s.Area.Min, s.Area.Max).SequenceEqual(s.Standing);

    private static PropOverlap In(PropOverlap found, WorldAabb box) =>
        found with { Matches = found.Matches.Where(m => m.Collider is not { } body || body.Intersects(box)).ToArray() };
}
