using Kiln;

namespace KilnShaper.Server;

/// <summary><see cref="IWorldGuard"/> on Kiln: bases from Kiln.Blocks (<c>Bases.All</c>, <c>Bases.MayBuild</c>, K12) or
/// Kiln.Build's base list; altars from the bases' altar entities and props; occupied chests from Kiln.Items. When a
/// base's rights cannot be read, the base counts as not buildable (fail closed).</summary>
[ServerOnly]
internal sealed class KilnWorldGuard : IWorldGuard
{
    public IReadOnlyList<TouchedBase> BasesTouching(EntityId player, CellBox box)
    {
        var result = new List<TouchedBase>();
        // No world to edit without Kiln.Build: the pipeline refuses before it asks.
        if (!Build.Available) return result;
        var who = Players.Available ? Players.Find(player) : null;
        if (Bases.Available && Capabilities.Is("stations.read"))
        {
            foreach (var b in Bases.All)
            {
                var area = BoxOf(b.Min, b.Max);
                if (!Selections.BoxMath.Overlaps(area, box)) continue;
                string name = string.IsNullOrWhiteSpace(b.Name) ? "a base" : b.Name!;
                if (who is null) { result.Add(new(name, area, false, "Only a player in the world can edit bases.")); continue; }
                if (!Bases.MayBuildAvailable)
                {
                    result.Add(new(name, area, false, "This server can't tell who may build in its bases."));
                    continue;
                }
                var check = Bases.MayBuild(who, b);
                result.Add(new(name, area, check.Allowed, check.Allowed ? "" : $"You can't build in {name}."));
            }
            return result;
        }
        // Kiln.Blocks' bases unavailable: Kiln.Build's own list (no rights: fail closed for non-admins).
        foreach (var b in Build.Bases)
        {
            if (b.Abandoned) continue;
            var min = new WorldPosition(b.Center.X - b.Half.X, b.Center.Y - b.Half.Y, b.Center.Z - b.Half.Z);
            var max = new WorldPosition(b.Center.X + b.Half.X, b.Center.Y + b.Half.Y, b.Center.Z + b.Half.Z);
            var area = BoxOf(min, max);
            if (Selections.BoxMath.Overlaps(area, box))
                result.Add(new("a base", area, false, "This server can't tell who may build in its bases."));
        }
        return result;
    }

    public IReadOnlyList<GuardedObject> ProtectedIn(CellBox box)
    {
        var result = new List<GuardedObject>();
        if (!Build.Available) return [new GuardedObject(EntityId.None, "something Shaper can't check", default)];
        var altars = new HashSet<uint>(Build.Bases.Select(b => b.Altar.Value));
        IReadOnlyList<PlacedProp> props;
        try { props = Build.Props(box, PropFilter.All); }
        catch (Exception e) when (e is KilnUnavailableException or BuildException)
        {
            // Props cannot be read: count the selection as holding something protected (fail closed).
            return [new GuardedObject(EntityId.None, "something Shaper can't check", Build.CornerOf(box.Min))];
        }
        foreach (var p in props)
        {
            if (altars.Contains(p.Entity.Value) || p.TemplateName.Contains("Altar", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(new(p.Entity, "Flame Altar", p.Position));
                continue;
            }
            if (IsOccupiedChest(p)) result.Add(new(p.Entity, $"{p.DisplayName} with items in it", p.Position));
        }
        return result;
    }

    private static bool IsOccupiedChest(PlacedProp p)
    {
        try { return Items.Read(p.Entity) is { IsPlayer: false, IsNpc: false, UsedSlots: > 0 }; }
        catch (KilnUnavailableException) { return false; }
    }

    private static CellBox BoxOf(WorldPosition min, WorldPosition max)
    {
        var a = Build.CellOf(min);
        var b = Build.CellOf(max);
        return CellBox.FromCorners(a, b);
    }
}
