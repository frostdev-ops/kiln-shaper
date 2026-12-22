using Kiln;

namespace KilnShaper.Props;

/// <summary>The objects whose body meets a box, without asking Kiln each time. For every question Kiln reads the shapes of all
/// loaded objects, on the tick and however small the box is (0.2 to 0.3 s on a server with 25,000 objects), and the preview of a copy
/// that is moved about asks again for each step. So one search takes in some room around the box, and later questions inside it are
/// answered from that search, as long as the same objects stand there (their positions are quick to read). A question costs one search
/// at most. Tick thread.</summary>
/// <param name="search">Kiln's search.</param>
/// <param name="standing">The objects whose position is in a box.</param>
/// <param name="get">An object as it is now, or null when it is gone.</param>
/// <param name="now">Milliseconds.</param>
internal sealed class RememberedBodies(Func<WorldPosition, WorldPosition, PropOverlap> search,
    Func<WorldPosition, WorldPosition, IReadOnlyList<PlacedProp>> standing, Func<EntityId, PlacedProp?> get, Func<long> now)
{
    /// <summary>The room around a box a search takes in, in metres.</summary>
    internal const double Room = 8;

    /// <summary>The game loads its ground in columns this wide, in metres. Kiln's answer is incomplete when one that the box touches isn't
    /// loaded, so the room around a box never reaches into a column the box itself doesn't touch.</summary>
    internal const double Column = 128;

    /// <summary>The top of the game's world, in metres. Kiln's answer is incomplete for a box that reaches it.</summary>
    internal const double Top = 2560;

    private const long Lasting = 60_000;
    /// <summary>Ground round a player who has just arrived is loaded within seconds, and then the same question has a full answer. Until
    /// then it is asked again this often: a preview that is moved about asks several times a second.</summary>
    internal const long Loading = 2_000;
    /// <summary>An object that is just being loaded can't be measured either, or its parts can't be followed, for a moment. What Kiln
    /// still can't tell after this long it never can.</summary>
    internal const long Appearing = 10_000;
    private const int Most = 4;
    // Kiln's words, which the preview goes by.
    private const string NotLoaded = "not loaded";

    /// <param name="Area">What was searched.</param>
    /// <param name="Watched">Where an object that comes, goes or moves makes the answer too old: the room on every side of the box,
    /// also where the search stopped at a column's border. A body reaches over that border.</param>
    /// <param name="Found">Kiln's answer.</param>
    /// <param name="Standing">The objects whose position is in <paramref name="Watched"/>.</param>
    /// <param name="FromOutside">Those that were found and stand farther off.</param>
    /// <param name="At">When.</param>
    private sealed record Search(WorldAabb Area, WorldAabb Watched, PropOverlap Found, IReadOnlyList<PlacedProp> Standing, PlacedProp[] FromOutside, long At)
    {
        /// <summary>Some ground it was asked about wasn't loaded.</summary>
        public bool Unloaded { get; } = ForItsGround(Found);

        /// <summary>Something else stood there when it was last looked at. An undo can put that right.</summary>
        public bool Changed { get; set; }
    }

    // The newest last.
    private readonly List<Search> searches = [];
    // Since when every answer left more open than ground that isn't loaded, and the last one that did.
    private (long Since, long Last)? unsure;

    /// <param name="min">The box's low corner.</param>
    /// <param name="max">Its high corner.</param>
    /// <param name="ground">Whether it matters that all the ground there is loaded: a place for a copy has to be known to be free. What an
    /// area holds is a matter of the objects that are there now.</param>
    public PropOverlap Meeting(WorldPosition min, WorldPosition max, bool ground = true)
    {
        var box = new WorldAabb(min, max);
        long at = now();
        searches.RemoveAll(s => at - s.At >= Lasting);
        // Those that fitted the last time first: each look reads the objects that stand there.
        foreach (var s in searches.AsEnumerable().Reverse().OrderBy(s => s.Changed).ToArray())
        {
            if (!s.Area.Contains(min) || !s.Area.Contains(max)) continue;
            // An object that couldn't be measured while it was being loaded can be soon, and nothing else tells.
            if (s.Unloaded && (at - s.At >= Loading ? ground || s.Found.Undecided > 0 : ground && Columns(s.Area) != Columns(box))) continue;
            s.Changed = !Unchanged(s);
            if (!s.Changed) return In(s.Found, box);
        }
        var area = WithRoom(box);
        var found = search(area.Min, area.Max);
        if (!found.Complete && found.Scanned == 0) return found; // Kiln couldn't look at all
        // After a while without a question it may be another object, one that is being loaded now.
        bool place = NamesGround(found);
        unsure = found.Complete || place && found.Undecided == 0 ? null
            : unsure is { } known && at - known.Last < 2 * Lasting ? known with { Last = at } : (at, at);
        if (!place && at - unsure?.Since < Appearing) found = found with { Reason = found.Reason + "; it may be " + NotLoaded + " yet" };
        // Answers that are too old now, or don't know an object that reaches in from far off: it came since.
        searches.RemoveAll(s => s.Area == area && !s.Changed || found.Matches.Any(m => m.Collider is { } body && body.Intersects(s.Area) &&
            !s.Watched.Contains(m.Prop.Position) && !s.FromOutside.Contains(m.Prop)));
        if (searches.Count == Most) searches.Remove(searches.Find(s => s.Changed || s.Unloaded) ?? searches[0]);
        var watched = new WorldAabb(new(min.X - Room, min.Y - Room, min.Z - Room), new(max.X + Room, max.Y + Room, max.Z + Room));
        searches.Add(new(area, watched, found, standing(watched.Min, watched.Max),
            [.. found.Matches.Select(m => m.Prop).Where(p => !watched.Contains(p.Position))], at));
        return In(found, box);
    }

    // Whether an answer is incomplete for the ground it was asked about. An object Kiln can't measure makes every answer incomplete,
    // wherever it stands, and Kiln counts those. Its reason can name both.
    private static bool ForItsGround(PropOverlap found) => !found.Complete && (found.Undecided == 0 || NamesGround(found));

    // Ground that isn't loaded, or whose residency Kiln can't check: that is outside the world, and waiting doesn't help.
    private static bool NamesGround(PropOverlap found) =>
        found.Reason.Contains(NotLoaded, StringComparison.Ordinal) || found.Reason.Contains("residency", StringComparison.Ordinal);

    /// <summary>The server stops: the next one in this process has other objects.</summary>
    public void Reset()
    {
        searches.Clear();
        unsure = null;
    }

    private static (double X0, double Z0, double X1, double Z1) Columns(WorldAabb box) =>
        (Math.Floor(box.Min.X / Column), Math.Floor(box.Min.Z / Column), Math.Floor(box.Max.X / Column), Math.Floor(box.Max.Z / Column));

    private static WorldAabb WithRoom(WorldAabb box)
    {
        const double Hair = 0.001; // a box that ends on a border touches what is behind it
        var (x0, z0, x1, z1) = Columns(box);
        double Low(double at, double border) => Math.Max(at - Room, border);
        double High(double at, double border) => Math.Max(at, Math.Min(at + Room, border - Hair));
        return new(new(Low(box.Min.X, x0 * Column), box.Min.Y < 0 ? box.Min.Y - Room : Low(box.Min.Y, 0), Low(box.Min.Z, z0 * Column)),
            new(High(box.Max.X, (x1 + 1) * Column), High(box.Max.Y, Top), High(box.Max.Z, (z1 + 1) * Column)));
    }

    private bool Unchanged(Search s) => s.FromOutside.All(p => get(p.Entity) == p) && standing(s.Watched.Min, s.Watched.Max).SequenceEqual(s.Standing);

    private static PropOverlap In(PropOverlap found, WorldAabb box) =>
        found with { Matches = found.Matches.Where(m => m.Collider is not { } body || body.Intersects(box)).ToArray() };
}
