using System.Numerics;
using Kiln;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;

namespace KilnShaper.Zones;

public static class ZoneGeometry
{
    /// <summary>Boxes use outer cell edges; round shapes pass through the extreme selected cell centres, matching core.
    /// Kiln has spheres and circular cylinders, not ellipsoids or polygon zones: never silently replace those by boxes.</summary>
    public static RuleZone FromSelection(ISelection selection, IShaperWorld grid)
    {
        var b = selection.Bounds;
        if (b.IsEmpty) throw new ArgumentException("Select an area first.");
        var min = grid.CornerOf(b.Min);
        var max = new WorldPosition(min.X + b.SizeX * grid.CellSize, min.Y + b.SizeY * grid.CellSize, min.Z + b.SizeZ * grid.CellSize);
        var center = Mid(min, max);
        var z = new RuleZone { Min = min, Max = max, Center = center };
        if (selection.Shape == SelectionShape.Cuboid) return z;
        // s7-curve: a curve isn't a round column, however square its box.
        if (selection.Shape is SelectionShape.PolygonPrism or SelectionShape.Curve)
            throw new ArgumentException("Zones need a box, a ball or a round column. Change the selection first.");
        if (b.SizeX != b.SizeZ || (selection.Shape == SelectionShape.Ellipsoid && b.SizeX != b.SizeY))
            throw new ArgumentException("This selection is oval. Zones need a round ball or column; make its round sides the same size.");
        double radius = (b.SizeX - 1) * grid.CellSize / 2;
        if (selection.Shape == SelectionShape.Ellipsoid) radius *= selection.ToWire().RadiusScale;
        if (!(radius > 0) || !double.IsFinite(radius)) throw new ArgumentException("Make the round selection at least two cells wide.");
        return z with { Shape = selection.Shape == SelectionShape.Ellipsoid ? ZoneShape.Sphere : ZoneShape.Cylinder, Radius = radius };
    }
    public static RuleZone FromAltar(PlayerBase b) => new()
    {
        Altar = b.Altar, Center = b.Center,
        Min = new(b.Center.X - b.Half.X, b.Center.Y - b.Half.Y, b.Center.Z - b.Half.Z),
        Max = new(b.Center.X + b.Half.X, b.Center.Y + b.Half.Y, b.Center.Z + b.Half.Z),
    };
    public static ZoneEntry Entry(string key, string owner, RuleZone zone, long order, bool active, ZoneRules enforced, string reason)
    {
        var (min, max) = Bounds(zone);
        double volume = zone.Shape switch
        {
            ZoneShape.Sphere when zone.Altar.IsNone => 4d / 3 * Math.PI * zone.Radius * zone.Radius * zone.Radius,
            ZoneShape.Cylinder when zone.Altar.IsNone => Math.PI * zone.Radius * zone.Radius * (max.Y - min.Y),
            _ => (max.X - min.X) * (max.Y - min.Y) * (max.Z - min.Z),
        };
        return new(key, owner, zone, order, active, enforced, reason, min, max, volume);
    }
    public static (WorldPosition Min, WorldPosition Max) Bounds(RuleZone z) => z.Altar.IsNone ? z.Shape switch
    {
        ZoneShape.Sphere => (new(z.Center.X - z.Radius, z.Center.Y - z.Radius, z.Center.Z - z.Radius), new(z.Center.X + z.Radius, z.Center.Y + z.Radius, z.Center.Z + z.Radius)),
        ZoneShape.Cylinder => (new(z.Center.X - z.Radius, z.Min.Y, z.Center.Z - z.Radius), new(z.Center.X + z.Radius, z.Max.Y, z.Center.Z + z.Radius)),
        _ => (z.Min, z.Max),
    } : (z.Min, z.Max);
    public static WorldPosition Mid(WorldPosition min, WorldPosition max) => new((min.X + max.X) / 2, (min.Y + max.Y) / 2, (min.Z + max.Z) / 2);
    public static bool Contains(ZoneEntry e, WorldPosition p)
    {
        if (!e.Active || p.X < e.Min.X || p.X > e.Max.X || p.Y < e.Min.Y || p.Y > e.Max.Y || p.Z < e.Min.Z || p.Z > e.Max.Z) return false;
        var z = e.Zone;
        if (!z.Altar.IsNone || z.Shape == ZoneShape.Box) return true;
        double dx = p.X - z.Center.X, dy = p.Y - z.Center.Y, dz = p.Z - z.Center.Z;
        return dx * dx + dz * dz + (z.Shape == ZoneShape.Sphere ? dy * dy : 0) <= z.Radius * z.Radius;
    }
    /// <summary>Display only; enforcement remains Kiln's SmallestWins mechanism, never a second Shaper rule engine.</summary>
    public static ZoneEntry? Winner(IEnumerable<ZoneEntry> zones, WorldPosition p) =>
        zones.Where(z => Contains(z, p)).OrderBy(z => z.Volume).ThenByDescending(z => z.Order).FirstOrDefault();
    public static ShaperArgs Marker(RuleZone z, IShaperWorld? grid = null)
    {
        var (min, max) = Bounds(z); var c = Mid(min, max);
        if (z.Shape == ZoneShape.Box && grid is not null && grid.CellSize > 0)
        {
            var start = grid.CellOf(min);
            double sx = (max.X - min.X) / grid.CellSize, sy = (max.Y - min.Y) / grid.CellSize, sz = (max.Z - min.Z) / grid.CellSize;
            if (grid.CornerOf(start) == min && Whole(sx) && Whole(sy) && Whole(sz))
                return Operations.PreviewMarkers.Box(new(start.X, start.Y, start.Z, (int)sx, (int)sy, (int)sz), grid, z.Name);
        }
        var a = new ShaperArgs().Set(ShaperPreviewKeys.X, c.X).Set(ShaperPreviewKeys.Y, c.Y).Set(ShaperPreviewKeys.Z, c.Z);
        if (z.Altar.IsNone && z.Shape == ZoneShape.Sphere)
            return a.Set(ShaperPreviewKeys.Marker, "sphere").Set(ShaperPreviewKeys.Radius, z.Radius);
        return a.Set(ShaperPreviewKeys.Marker, "box").Set(ShaperPreviewKeys.SizeX, max.X - min.X)
            .Set(ShaperPreviewKeys.SizeY, max.Y - min.Y).Set(ShaperPreviewKeys.SizeZ, max.Z - min.Z);
    }
    private static bool Whole(double n) => double.IsFinite(n) && n >= 1 && n <= int.MaxValue && n == Math.Truncate(n);
    /// <summary>Conservative cells for pipeline size and K12 base checks. No voxel read or write.</summary>
    public static CellBox Footprint(WorldPosition min, WorldPosition max, IShaperWorld grid)
    {
        var a = grid.CellOf(min); var b = grid.CellOf(max);
        // Including the far boundary cell is conservative for permission checks at a shared zone edge.
        return CellBox.FromCorners(a, b);
    }
    public static PlayerBase? AimedAltar(IEnumerable<PlayerBase> bases, WorldPosition origin, Vector3 direction)
    {
        double len = direction.Length();
        if (!double.IsFinite(len) || len < .5 || !double.IsFinite(origin.X) || !double.IsFinite(origin.Y) || !double.IsFinite(origin.Z)) return null;
        var d = direction / (float)len;
        return bases.Where(b => !b.Abandoned).Select(b =>
        {
            double dx = b.Center.X - origin.X, dy = b.Center.Y - origin.Y, dz = b.Center.Z - origin.Z;
            double t = dx * d.X + dy * d.Y + dz * d.Z;
            double off = Math.Max(0, dx * dx + dy * dy + dz * dz - t * t);
            return (Base: b, T: t, Off: off);
        }).Where(b => b.T >= 0 && b.T <= 64 && b.Off <= 4).OrderBy(b => b.T).Select(b => b.Base).FirstOrDefault();
    }
}

public static class ZonesText
{
    public const string Overlap = "Smallest zone wins. If two are the same size, the newest wins.";
    public const string NoUndo = "Zone changes can't be undone. Edit or remove the zone instead. Altar changes can't be undone either; change the switches back.";
    public static string Room(int? remaining, string? reason = null) => remaining is not { } n ? "Room left: unknown" :
        n == 0 && !string.IsNullOrWhiteSpace(reason) ? reason : n == 1 ? "1 more altar can be left out of the count." : $"{n} more altars can be left out of the count.";
    public static string Rules(ZoneRules rules) => rules == ZoneRules.None ? "No restrictions" : string.Join(" · ", new[]
    {
        (ZoneRules.NoBuilding, "No building"), (ZoneRules.NoTerraforming, "No ground changes"), (ZoneRules.NoGlider, "No gliding"),
        (ZoneRules.NoRespawn, "No respawning"), (ZoneRules.VisitorsOnly, "Visit without taking"),
    }.Where(x => (rules & x.Item1) != 0).Select(x => x.Item2));
    public static string Refusal(ZoneRules rule, string name, bool moved)
    {
        // Names are untrusted player data; keep notices short and single-line.
        name = new string(name.Where(c => !char.IsControl(c)).Take(60).ToArray());
        string where = string.IsNullOrWhiteSpace(name) ? "here" : "in " + name;
        if ((rule & ZoneRules.NoBuilding) != 0) return $"You can't build or dismantle {where}.";
        if ((rule & ZoneRules.NoTerraforming) != 0) return $"You can't change the ground {where}.";
        if ((rule & ZoneRules.NoGlider) != 0) return $"Gliding is not allowed {where}.";
        if ((rule & ZoneRules.NoRespawn) != 0) return moved ? string.IsNullOrWhiteSpace(name) ? $"Your respawn was moved away from {where}." : $"Your respawn was moved outside {name}." : "Your respawn couldn't be moved: no safe fallback is set.";
        return $"You can visit {where}, but can't take things.";
    }
    public static Color Colour(ZoneRules r) => (r & ZoneRules.NoBuilding) != 0 ? new(245, 95, 90) :
        (r & ZoneRules.NoTerraforming) != 0 ? new(240, 170, 70) : (r & ZoneRules.NoRespawn) != 0 ? new(195, 125, 235) :
        (r & ZoneRules.NoGlider) != 0 ? new(100, 185, 245) : (r & ZoneRules.VisitorsOnly) != 0 ? new(245, 220, 90) : new(100, 225, 155);
}
