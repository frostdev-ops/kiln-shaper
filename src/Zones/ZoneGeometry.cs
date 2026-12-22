using System.Numerics;
using Kiln;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;

namespace KilnShaper.Zones;

public static class ZoneGeometry
{
    /// <summary>How far a box's or cylinder's faces lie inside its cells' outer edges, in metres. Kiln counts touching a face
    /// as inside, so on the edge itself a zone would also stop edits of the cells right beside it.</summary>
    public const double FaceGap = .01;

    /// <summary>Boxes use outer cell edges, less <see cref="FaceGap"/>; round shapes pass through the extreme selected cell
    /// centres, matching core, so their round side touches no edge.
    /// Kiln has spheres and circular cylinders, not ellipsoids or polygon zones: never silently replace those by boxes.</summary>
    /// <remarks>The foot stays on the edge: objects and players on a flat floor stand exactly there, and a zone marked from the
    /// floor up must hold them. Only the cells right below it are refused with it.
    /// <para>Zones saved with their faces on the edges keep them: moving one would take the protection off whatever sits on it,
    /// without anyone asking for it.</para>
    /// <para>A refusal's words are in <paramref name="language"/> (a player's; null: English).</para></remarks>
    public static RuleZone FromSelection(ISelection selection, IShaperWorld grid, string? language = null)
    {
        var b = selection.Bounds;
        if (b.IsEmpty) throw new ArgumentException(ShaperLocale.In(language, "zones.refusals.no_area"));
        var min = grid.CornerOf(b.Min);
        var max = new WorldPosition(min.X + b.SizeX * grid.CellSize, min.Y + b.SizeY * grid.CellSize, min.Z + b.SizeZ * grid.CellSize);
        var center = Mid(min, max);
        var z = new RuleZone
        {
            Min = new(min.X + FaceGap, min.Y, min.Z + FaceGap), Max = new(max.X - FaceGap, max.Y - FaceGap, max.Z - FaceGap), Center = center,
        };
        if (selection.Shape == SelectionShape.Cuboid) return z;
        // s7-curve: a curve isn't a cylinder, however square its box.
        if (selection.Shape is SelectionShape.PolygonPrism or SelectionShape.Curve)
            throw new ArgumentException(ShaperLocale.In(language, "zones.refusals.wrong_shape"));
        if (b.SizeX != b.SizeZ || (selection.Shape == SelectionShape.Ellipsoid && b.SizeX != b.SizeY))
            throw new ArgumentException(ShaperLocale.In(language, "zones.refusals.oval"));
        double radius = (b.SizeX - 1) * grid.CellSize / 2;
        if (selection.Shape == SelectionShape.Ellipsoid) radius *= selection.ToWire().RadiusScale;
        if (!(radius > 0) || !double.IsFinite(radius)) throw new ArgumentException(ShaperLocale.In(language, "zones.refusals.too_thin"));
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
            var start = grid.CellOf(min); var low = grid.CornerOf(start);
            if (Cells(low.X, min.X, max.X, grid.CellSize) is { } sx && Cells(low.Y, min.Y, max.Y, grid.CellSize) is { } sy && Cells(low.Z, min.Z, max.Z, grid.CellSize) is { } sz)
                return Operations.PreviewMarkers.Box(new(start.X, start.Y, start.Z, sx, sy, sz), grid, z.Name);
        }
        var a = new ShaperArgs().Set(ShaperPreviewKeys.X, c.X).Set(ShaperPreviewKeys.Y, c.Y).Set(ShaperPreviewKeys.Z, c.Z);
        if (z.Altar.IsNone && z.Shape == ZoneShape.Sphere)
            return a.Set(ShaperPreviewKeys.Marker, "sphere").Set(ShaperPreviewKeys.Radius, z.Radius);
        return a.Set(ShaperPreviewKeys.Marker, "box").Set(ShaperPreviewKeys.SizeX, max.X - min.X)
            .Set(ShaperPreviewKeys.SizeY, max.Y - min.Y).Set(ShaperPreviewKeys.SizeZ, max.Z - min.Z);
    }
    // How many whole cells a zone made from cells covers along one axis, counted from the edge below its lower face; null when
    // its faces are neither on cell edges nor FaceGap inside them.
    private static int? Cells(double edge, double min, double max, double cell)
    {
        double n = Math.Round((max - edge) / cell);
        return n >= 1 && n <= int.MaxValue && Near(min - edge) && Near(edge + n * cell - max) ? (int)n : null;
        static bool Near(double gap) => gap > -1e-6 && gap < FaceGap + 1e-6;
    }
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

/// <summary>The zones' words: the client's in the game's language (<see cref="ShaperLocale.Get"/>), the server's in a player's
/// (the <c>In</c> methods and <c>language</c> parameters).</summary>
public static class ZonesText
{
    /// <summary>Which zone's rules apply where zones overlap, in the game's language.</summary>
    public static string Overlap => ShaperLocale.Get("zones.overlap");

    /// <summary><see cref="Overlap"/> in <paramref name="language"/>.</summary>
    public static string OverlapIn(string? language) => ShaperLocale.In(language, "zones.overlap");

    /// <summary>That zone changes have no undo, in the game's language.</summary>
    public static string NoUndo => ShaperLocale.Get("zones.no_undo");

    /// <summary>How many more altars can be left out of the base count, in the game's language.</summary>
    public static string Room(int? remaining, string? reason = null) => remaining is not { } n ? ShaperLocale.Get("zones.room.unknown") :
        n == 0 && !string.IsNullOrWhiteSpace(reason) ? reason : n == 1 ? ShaperLocale.Get("zones.room.one", n) : ShaperLocale.Get("zones.room.other", n);

    /// <summary><see cref="Room"/> in <paramref name="language"/>.</summary>
    public static string RoomIn(string? language, int? remaining, string? reason = null) => remaining is not { } n ? ShaperLocale.In(language, "zones.room.unknown") :
        n == 0 && !string.IsNullOrWhiteSpace(reason) ? reason : n == 1 ? ShaperLocale.In(language, "zones.room.one", n) : ShaperLocale.In(language, "zones.room.other", n);

    /// <summary>A zone's rules in a few words ("No building · No gliding"), in the game's language.</summary>
    public static string Rules(ZoneRules rules) => RulesWith(rules, key => ShaperLocale.Get(key)); // text-keys: zones.rules.*

    /// <summary><see cref="Rules"/> in <paramref name="language"/>.</summary>
    public static string RulesIn(string? language, ZoneRules rules) => RulesWith(rules, key => ShaperLocale.In(language, key)); // text-keys: zones.rules.*

    private static string RulesWith(ZoneRules rules, Func<string, string> text) => rules == ZoneRules.None ? text("zones.rules.none") : string.Join(" · ", new[]
    {
        (ZoneRules.NoBuilding, "zones.rules.no_building"), (ZoneRules.NoTerraforming, "zones.rules.no_terraforming"), (ZoneRules.NoGlider, "zones.rules.no_glider"),
        (ZoneRules.NoRespawn, "zones.rules.no_respawn"), (ZoneRules.VisitorsOnly, "zones.rules.visitors_only"),
    }.Where(x => (rules & x.Item1) != 0).Select(x => text(x.Item2)));

    /// <summary>The notice a player gets when a zone's <paramref name="rule"/> stops them, in <paramref name="language"/> (theirs;
    /// null: English).</summary>
    public static string Refusal(ZoneRules rule, string name, bool moved, string? language = null)
    {
        // Names are untrusted player data; keep notices short and single-line.
        name = new string(name.Where(c => !char.IsControl(c)).Take(60).ToArray());
        bool here = string.IsNullOrWhiteSpace(name);
        if ((rule & ZoneRules.NoBuilding) != 0) return here ? ShaperLocale.In(language, "zones.notices.no_building_here") : ShaperLocale.In(language, "zones.notices.no_building_in", name);
        if ((rule & ZoneRules.NoTerraforming) != 0) return here ? ShaperLocale.In(language, "zones.notices.no_terraforming_here") : ShaperLocale.In(language, "zones.notices.no_terraforming_in", name);
        if ((rule & ZoneRules.NoGlider) != 0) return here ? ShaperLocale.In(language, "zones.notices.no_glider_here") : ShaperLocale.In(language, "zones.notices.no_glider_in", name);
        if ((rule & ZoneRules.NoRespawn) != 0) return !moved ? ShaperLocale.In(language, "zones.notices.respawn_stuck")
            : here ? ShaperLocale.In(language, "zones.notices.respawn_moved_here") : ShaperLocale.In(language, "zones.notices.respawn_moved_out", name);
        return here ? ShaperLocale.In(language, "zones.notices.visitors_here") : ShaperLocale.In(language, "zones.notices.visitors_in", name);
    }
    public static Color Colour(ZoneRules r) => (r & ZoneRules.NoBuilding) != 0 ? new(245, 95, 90) :
        (r & ZoneRules.NoTerraforming) != 0 ? new(240, 170, 70) : (r & ZoneRules.NoRespawn) != 0 ? new(195, 125, 235) :
        (r & ZoneRules.NoGlider) != 0 ? new(100, 185, 245) : (r & ZoneRules.VisitorsOnly) != 0 ? new(245, 220, 90) : new(100, 225, 155);
}
