using Kiln;
using KilnShaper.Selections;

namespace KilnShaper.Server;

/// <summary>Whether a protected zone (Kiln's <c>Gameplay.Protect</c>, which Shaper's own Zones card uses too) stops a
/// player's edit, before anything is written. Kiln checks every write again (<c>BuildFlags.RespectZones</c>), block by
/// block; this check says it in plain words first, for the whole edit, so nothing is half done.
/// <para>Without a zone near the edit it costs one look at each zone's bounds, so a held brush can ask for every dab.
/// Where one zone decides, one question to Kiln answers for all of it; only where "smallest wins" zones overlap it asks at
/// points 4 m apart, as Kiln does, or farther when the area is big.</para>
/// <para>A shaped edit (a curve, a ball) is looked at only near the zone, and there as Kiln looks at a write: by the bounds of
/// the cells it reaches in each of Kiln's blocks.</para></summary>
internal static class ZoneCheck
{
    /// <summary>What a zone must deny to stop an edit of cells: the two Kiln itself checks for every write.</summary>
    public const GameplayActions CellEdits = GameplayActions.Build | GameplayActions.Terraform;

    private const int BlockCells = 8; // Kiln's blocks: 4 m
    private const int LookCells = 32; // the largest piece a shape is asked about at once
    private const int MostSteps = 8; // points a side, like Kiln's

    /// <summary>The first zone that stops an edit of <paramref name="box"/>, or null. <paramref name="reach"/> narrows the
    /// box to the cells a shaped edit really reaches. <paramref name="corner"/> is a cell's low corner in the world;
    /// <paramref name="deniedAt"/> asks Kiln which zone stops the player at a point (it knows who is exempt, and which of
    /// several zones counts).</summary>
    public static ProtectionZone? Denying(IReadOnlyList<ProtectionZone> zones, CellBox box, FootprintReach? reach,
        Func<CellPos, WorldPosition> corner, Func<WorldPosition, ProtectionZone?> deniedAt)
    {
        if (zones.Count == 0 || box.IsEmpty) return null;
        var all = Metres(box, corner);
        var near = zones.Where(z => z.Contains(Closest(z, all))).ToArray();
        // Of several "smallest wins" zones another one may decide at another point; alone, a zone answers the same all over.
        bool several = near.Count(z => z.Overlap == ZoneOverlap.SmallestWins) > 1;
        foreach (var zone in near)
        {
            if ((zone.Deny & CellEdits) == 0) continue;
            bool contested = several && zone.Overlap != ZoneOverlap.Combine;
            if (!contested && deniedAt(Closest(zone, all)) is null) continue; // this player may build in it
            var by = reach is null ? null : Inside(zone, box, contested, reach, corner, deniedAt);
            // No shape, or one too big to look at: its box.
            if (by is null && reach is not { OutOfBudget: false }) by = DeniedIn(zone, all, contested, deniedAt);
            if (by is not null) return by;
        }
        return null;
    }

    private static ProtectionZone? Inside(ProtectionZone zone, CellBox box, bool contested, FootprintReach reach, Func<CellPos, WorldPosition> corner,
        Func<WorldPosition, ProtectionZone?> deniedAt)
    {
        if (reach.OutOfBudget || !zone.Contains(Closest(zone, Metres(box, corner)))) return null;
        // The far parts of a big shape are never looked at: that would use up the budget on ground without a zone.
        if (box.SizeX <= LookCells && box.SizeY <= LookCells && box.SizeZ <= LookCells && !reach.Reaches(box)) return null;
        var pieces = Pieces(box);
        if (pieces.Count == 1)
            return reach.Within(box) is { } cells && !reach.OutOfBudget ? DeniedIn(zone, Metres(cells, corner), contested, deniedAt) : null;
        foreach (var piece in pieces)
            if (Inside(zone, piece, contested, reach, corner, deniedAt) is { } by) return by;
        return null;
    }

    private static ProtectionZone? DeniedIn(ProtectionZone zone, Span3 part, bool contested, Func<WorldPosition, ProtectionZone?> deniedAt)
    {
        var closest = Closest(zone, part);
        if (!zone.Contains(closest)) return null;
        var at = deniedAt(closest);
        if (at is not null || !contested) return at;
        foreach (var p in Points(Overlap(zone, part)))
            if (zone.Contains(p) && deniedAt(p) is { } by) return by;
        return null;
    }

    private readonly record struct Span3(WorldPosition Lo, WorldPosition Hi);

    private static Span3 Metres(CellBox box, Func<CellPos, WorldPosition> corner) => new(corner(box.Min), corner(box.End));

    // The part of an area inside the zone's bounds (the area meets the zone).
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

    private static IEnumerable<WorldPosition> Points(Span3 a)
    {
        int nx = Steps(a.Hi.X - a.Lo.X), ny = Steps(a.Hi.Y - a.Lo.Y), nz = Steps(a.Hi.Z - a.Lo.Z);
        for (int x = 0; x <= nx; x++)
        for (int y = 0; y <= ny; y++)
        for (int z = 0; z <= nz; z++)
            yield return new(Lerp(a.Lo.X, a.Hi.X, x, nx), Lerp(a.Lo.Y, a.Hi.Y, y, ny), Lerp(a.Lo.Z, a.Hi.Z, z, nz));

        static int Steps(double metres) => (int)Math.Clamp(Math.Ceiling(metres / 4.0), 1, MostSteps);
        static double Lerp(double lo, double hi, int i, int n) => i == n ? hi : lo + (hi - lo) * i / n;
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
