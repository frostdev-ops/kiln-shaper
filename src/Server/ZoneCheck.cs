using Kiln;
using KilnShaper.Selections;

namespace KilnShaper.Server;

/// <summary>Whether a protected zone (Kiln's <c>Gameplay.Protect</c>, which Shaper's own Zones card uses too) stops a
/// player's edit, before anything is written. Kiln checks every write again (<c>BuildFlags.RespectZones</c>), block by
/// block; this check says it in plain words first, for the whole edit, so nothing is half done.
/// <para>Without a zone near the edit it costs one look at each zone's bounds, so a held brush can ask for every dab.
/// Where one zone decides, one question to Kiln answers for all of it, however small the zone is; only where "smallest wins"
/// zones overlap it asks at points 4 m apart, as Kiln does, or farther when the area is big, and between every two of the
/// zones' edges, so a narrow strip counts too.</para>
/// <para>A shaped edit (a curve, a ball) is looked at only near the zone, and there as Kiln looks at a write: by the bounds of
/// the cells it reaches in each of Kiln's blocks.</para></summary>
internal static class ZoneCheck
{
    /// <summary>What a zone must deny to stop an edit of cells: the two Kiln itself checks for every write.</summary>
    public const GameplayActions CellEdits = GameplayActions.Build | GameplayActions.Terraform;

    private const int BlockCells = 8; // Kiln's blocks: 4 m
    private const int LookCells = 32; // the largest piece a shape is asked about at once
    private const int MostSteps = 8; // points a side, like Kiln's
    private const int MostPoints = 10_000; // with more zones in one place, only every 4 m
    private const int MostPieces = 1_000; // looked at for a gap between round zones
    private const double Seam = 0.001; // metres: a gap this narrow between two zones is rounding, to Kiln too

    /// <summary>The first zone that stops an edit of <paramref name="box"/>, or null. <paramref name="reach"/> narrows the
    /// box to the cells a shaped edit really reaches. <paramref name="corner"/> is a cell's low corner in the world;
    /// <paramref name="deniedAt"/> asks Kiln which zone stops the player at a point (it knows who is exempt, and which of
    /// several zones counts). <paramref name="touch"/>: how far an edit may reach into a zone and still only touch it, taken
    /// off every side of it before anything is asked; it must be Kiln's own (<see cref="IGuardSource.ZoneTouch"/>).</summary>
    public static ProtectionZone? Denying(IReadOnlyList<ProtectionZone> zones, CellBox box, FootprintReach? reach,
        Func<CellPos, WorldPosition> corner, Func<WorldPosition, ProtectionZone?> deniedAt, double touch = 0)
    {
        if (zones.Count == 0 || box.IsEmpty) return null;
        var all = Metres(box, corner, touch);
        var near = zones.Where(z => z.Contains(Closest(z, all))).ToArray();
        // Of several "smallest wins" zones another one may decide at another point; alone, a zone answers the same all over.
        bool several = near.Count(z => z.Overlap == ZoneOverlap.SmallestWins) > 1;
        foreach (var zone in near)
        {
            if ((zone.Deny & CellEdits) == 0) continue;
            var contested = several && zone.Overlap != ZoneOverlap.Combine ? near : null;
            if (contested is null && deniedAt(Closest(zone, all)) is null) continue; // this player may build in it
            var by = reach is null ? null : Inside(zone, box, contested, reach, corner, deniedAt, touch);
            // No shape, or one too big to look at: its box.
            if (by is null && reach is not { OutOfBudget: false }) by = DeniedIn(zone, all, contested, deniedAt, touch);
            if (by is not null) return by;
        }
        return null;
    }

    /// <summary>The first zone that stops an object from being placed at a point, or null: Kiln asks about half a metre on every side
    /// of its position. <paramref name="deniedAt"/> and <paramref name="touch"/> as for an edit of cells.</summary>
    public static ProtectionZone? DenyingObject(IReadOnlyList<ProtectionZone> zones, WorldPosition at,
        Func<WorldPosition, ProtectionZone?> deniedAt, double touch)
    {
        double r = AroundObject - touch;
        var around = new Span3(new(at.X - r, at.Y - r, at.Z - r), new(at.X + r, at.Y + r, at.Z + r));
        var near = zones.Where(z => z.Contains(Closest(z, around))).ToArray();
        foreach (var zone in near)
            if ((zone.Deny & GameplayActions.Build) != 0 && DeniedIn(zone, around, near, deniedAt, touch) is { } by) return by;
        return null;
    }

    /// <summary>How far around a new object Kiln looks for zones, in metres.</summary>
    internal const double AroundObject = 0.5;

    // contested: the zones near the edit when another one may decide at another point, else null.
    private static ProtectionZone? Inside(ProtectionZone zone, CellBox box, ProtectionZone[]? contested, FootprintReach reach, Func<CellPos, WorldPosition> corner,
        Func<WorldPosition, ProtectionZone?> deniedAt, double touch)
    {
        if (reach.OutOfBudget || !zone.Contains(Closest(zone, Metres(box, corner, 0)))) return null;
        // The far parts of a big shape are never looked at: that would use up the budget on ground without a zone.
        if (box.SizeX <= LookCells && box.SizeY <= LookCells && box.SizeZ <= LookCells && !reach.Reaches(box)) return null;
        var pieces = Pieces(box);
        if (pieces.Count == 1)
            return reach.Within(box) is { } cells && !reach.OutOfBudget ? DeniedIn(zone, Metres(cells, corner, touch), contested, deniedAt, touch) : null;
        foreach (var piece in pieces)
            if (Inside(zone, piece, contested, reach, corner, deniedAt, touch) is { } by) return by;
        return null;
    }

    private static ProtectionZone? DeniedIn(ProtectionZone zone, Span3 part, ProtectionZone[]? contested, Func<WorldPosition, ProtectionZone?> deniedAt, double touch)
    {
        var closest = Closest(zone, part);
        if (!zone.Contains(closest)) return null;
        var at = deniedAt(closest);
        if (at is not null || contested is null) return at;
        var both = Overlap(zone, part);
        var ranked = contested.Where(z => z.Overlap == ZoneOverlap.SmallestWins).ToArray();
        foreach (var p in Points(both, ranked.Select(z => Overlap(z, both)).ToArray(), touch > 0 ? Seam : 0))
            if (zone.Contains(p) && deniedAt(p) is { } by) return by;
        // The Kiln that lets an edit touch a zone also finds every gap between round ones; an older one asks at points only.
        return touch > 0 && ranked.Any(z => !ReferenceEquals(z, zone) && z.Shape != ZoneShape.Box) ? InGap(zone, both, ranked, deniedAt) : null;
    }

    // Whether `zone` decides somewhere between the smaller zones that lift it: the area is halved until each piece is in one of
    // them, or no bigger than a cell.
    private static ProtectionZone? InGap(ProtectionZone zone, Span3 area, ProtectionZone[] ranked, Func<WorldPosition, ProtectionZone?> deniedAt)
    {
        double volume = Volume(zone);
        var others = ranked.Where(z => !ReferenceEquals(z, zone) && Volume(z) <= volume).ToArray();
        var smaller = others.Where(z => Volume(z) < volume).ToArray();
        var pieces = new Queue<Span3>([area]);
        for (int left = MostPieces; left > 0 && pieces.TryDequeue(out var piece); left--)
        {
            if (!zone.Contains(Closest(zone, piece))) continue;
            WorldPosition lo = piece.Lo, hi = piece.Hi, middle = new((lo.X + hi.X) / 2, (lo.Y + hi.Y) / 2, (lo.Z + hi.Z) / 2);
            WorldPosition[] corners = [lo, new(hi.X, lo.Y, lo.Z), new(lo.X, hi.Y, lo.Z), new(hi.X, hi.Y, lo.Z),
                new(lo.X, lo.Y, hi.Z), new(hi.X, lo.Y, hi.Z), new(lo.X, hi.Y, hi.Z), hi];
            if (smaller.Any(z => corners.All(z.Contains))) continue; // zones have no dents: all of the piece is in it
            foreach (var p in corners.Append(middle))
            {
                if (!zone.Contains(p)) continue;
                if (deniedAt(p) is { } by) return by;
                if (!others.Any(z => z.Contains(p))) return null; // `zone` itself decided: this player may build in it
            }
            double wide = hi.X - lo.X, tall = hi.Y - lo.Y, deep = hi.Z - lo.Z;
            if (Math.Max(wide, Math.Max(tall, deep)) <= 0.5) continue;
            var (first, second) = wide >= tall && wide >= deep ? (hi with { X = middle.X }, lo with { X = middle.X })
                : tall >= deep ? (hi with { Y = middle.Y }, lo with { Y = middle.Y }) : (hi with { Z = middle.Z }, lo with { Z = middle.Z });
            pieces.Enqueue(new(lo, first));
            pieces.Enqueue(new(second, hi));
        }
        return null;
    }

    private static double Volume(ProtectionZone z) => z.Shape switch
    {
        ZoneShape.Sphere => 4d / 3 * Math.PI * z.Radius * z.Radius * z.Radius,
        ZoneShape.Cylinder => Math.PI * z.Radius * z.Radius * (z.Max.Y - z.Min.Y),
        _ => (z.Max.X - z.Min.X) * (z.Max.Y - z.Min.Y) * (z.Max.Z - z.Min.Z),
    };

    private readonly record struct Span3(WorldPosition Lo, WorldPosition Hi);

    // A point on a zone's face counts as in the zone, so only an edit made smaller by `touch` can lie right beside one.
    private static Span3 Metres(CellBox box, Func<CellPos, WorldPosition> corner, double touch)
    {
        WorldPosition lo = corner(box.Min), hi = corner(box.End);
        return new(new(lo.X + touch, lo.Y + touch, lo.Z + touch), new(hi.X - touch, hi.Y - touch, hi.Z - touch));
    }

    // The part of an area inside the zone's bounds (upside down when they don't meet).
    private static Span3 Overlap(ProtectionZone z, Span3 a)
    {
        var (lo, hi) = z.Shape switch
        {
            ZoneShape.Sphere => (new WorldPosition(z.Center.X - z.Radius, z.Center.Y - z.Radius, z.Center.Z - z.Radius),
                new WorldPosition(z.Center.X + z.Radius, z.Center.Y + z.Radius, z.Center.Z + z.Radius)),
            ZoneShape.Cylinder => (new WorldPosition(z.Center.X - z.Radius, z.Min.Y, z.Center.Z - z.Radius),
                new WorldPosition(z.Center.X + z.Radius, z.Max.Y, z.Center.Z + z.Radius)),
            _ => (z.Min, z.Max),
        };
        return new(new(Math.Max(lo.X, a.Lo.X), Math.Max(lo.Y, a.Lo.Y), Math.Max(lo.Z, a.Lo.Z)),
            new(Math.Min(hi.X, a.Hi.X), Math.Min(hi.Y, a.Hi.Y), Math.Min(hi.Z, a.Hi.Z)));
    }

    // The area's point nearest the zone's middle: in the zone whenever any of the area is.
    private static WorldPosition Closest(ProtectionZone z, Span3 a)
    {
        var middle = z.Shape switch
        {
            ZoneShape.Sphere => z.Center,
            ZoneShape.Cylinder => new WorldPosition(z.Center.X, (z.Min.Y + z.Max.Y) / 2, z.Center.Z),
            _ => new WorldPosition((z.Min.X + z.Max.X) / 2, (z.Min.Y + z.Max.Y) / 2, (z.Min.Z + z.Max.Z) / 2),
        };
        return new(Math.Clamp(middle.X, a.Lo.X, a.Hi.X), Math.Clamp(middle.Y, a.Lo.Y, a.Hi.Y), Math.Clamp(middle.Z, a.Lo.Z, a.Hi.Z));
    }

    // Every 4 m, and in the middle between every two edges of the zones there: which zone decides only changes at an edge.
    private static IEnumerable<WorldPosition> Points(Span3 a, Span3[] zones, double seam)
    {
        List<double> xs = Steps(a.Lo.X, a.Hi.X), ys = Steps(a.Lo.Y, a.Hi.Y), zs = Steps(a.Lo.Z, a.Hi.Z);
        List<double> mx = Between(a.Lo.X, a.Hi.X, zones.SelectMany(z => new[] { z.Lo.X, z.Hi.X })),
            my = Between(a.Lo.Y, a.Hi.Y, zones.SelectMany(z => new[] { z.Lo.Y, z.Hi.Y })),
            mz = Between(a.Lo.Z, a.Hi.Z, zones.SelectMany(z => new[] { z.Lo.Z, z.Hi.Z }));
        if ((long)(xs.Count + mx.Count) * (ys.Count + my.Count) * (zs.Count + mz.Count) <= MostPoints)
        {
            xs.AddRange(mx);
            ys.AddRange(my);
            zs.AddRange(mz);
        }
        foreach (double x in xs)
        foreach (double y in ys)
        foreach (double z in zs)
            yield return new(x, y, z);

        static List<double> Steps(double lo, double hi)
        {
            int n = (int)Math.Clamp(Math.Ceiling((hi - lo) / 4.0), 1, MostSteps);
            return Enumerable.Range(0, n + 1).Select(i => i == n ? hi : lo + (hi - lo) * i / n).ToList();
        }

        List<double> Between(double lo, double hi, IEnumerable<double> edges)
        {
            var cuts = edges.Where(e => e > lo && e < hi).Append(lo).Append(hi).Distinct().Order().ToArray();
            return cuts.Zip(cuts.Skip(1)).Where(c => c.Second - c.First > seam).Select(c => (c.First + c.Second) / 2).ToList();
        }
    }

    // Two halves a side, cut where Kiln's blocks meet; a box inside one block stays whole.
    private static List<CellBox> Pieces(CellBox b)
    {
        var pieces = new List<CellBox>(8);
        foreach (var (x, sx) in Cut(b.X, b.SizeX))
        foreach (var (y, sy) in Cut(b.Y, b.SizeY))
        foreach (var (z, sz) in Cut(b.Z, b.SizeZ))
            pieces.Add(new CellBox(x, y, z, sx, sy, sz));
        return pieces;

        static (int At, int Size)[] Cut(int at, int size)
        {
            int left = BlockCells - (at & (BlockCells - 1)); // up to the first place where two blocks meet
            if (size <= left) return [(at, size)];
            int half = left + Math.Max(0, size / 2 - left) / BlockCells * BlockCells;
            return [(at, half), (at + half, size - half)];
        }
    }
}
