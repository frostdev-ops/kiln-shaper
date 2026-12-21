using Kiln;

namespace KilnShaper.Server;

/// <summary><see cref="IWorldGuard"/> on Kiln: bases from Kiln.Blocks (<c>Bases.All</c>, <c>Bases.MayBuild</c>, K12) or
/// Kiln.Build's base list; altars from the bases' altar entities and props; occupied chests from Kiln.Items. When a
/// base's rights cannot be read, the base counts as not buildable (fail closed).</summary>
[ServerOnly]
internal sealed class KilnWorldGuard : IWorldGuard
{
    public IReadOnlyList<TouchedBase> BasesTouching(EntityId player, CellBox box) => BasesTouching(player, box, ShaperLocale.English);

    public IReadOnlyList<TouchedBase> BasesTouching(EntityId player, CellBox box, string? language)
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
                string name = string.IsNullOrWhiteSpace(b.Name) ? ShaperLocale.In(language, "errors.bases.a_base") : b.Name!;
                if (who is null) { result.Add(new(name, area, false, ShaperLocale.In(language, "errors.bases.no_player"))); continue; }
                if (!Bases.MayBuildAvailable)
                {
                    result.Add(new(name, area, false, ShaperLocale.In(language, "errors.bases.rights_unknown")));
                    continue;
                }
                var check = Bases.MayBuild(who, b);
                result.Add(new(name, area, check.Allowed, check.Allowed ? "" : ShaperLocale.In(language, "errors.bases.cant_build_in", name)));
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
                result.Add(new(ShaperLocale.In(language, "errors.bases.a_base"), area, false, ShaperLocale.In(language, "errors.bases.rights_unknown")));
        }
        return result;
    }

    public IReadOnlyList<GuardedObject> ProtectedIn(CellBox box) => ProtectedIn(box, ShaperLocale.English);

    public IReadOnlyList<GuardedObject> ProtectedIn(CellBox box, string? language)
    {
        var result = new List<GuardedObject>();
        if (!Build.Available) return [new GuardedObject(EntityId.None, ShaperLocale.In(language, "errors.protected.unchecked"), default)];
        var altars = new HashSet<uint>(Build.Bases.Select(b => b.Altar.Value));
        IReadOnlyList<PlacedProp> props;
        try { props = Build.Props(box, PropFilter.All); }
        catch (Exception e) when (e is KilnUnavailableException or BuildException)
        {
            // Props cannot be read: count the selection as holding something protected (fail closed).
            return [new GuardedObject(EntityId.None, ShaperLocale.In(language, "errors.protected.unchecked"), Build.CornerOf(box.Min))];
        }
        if (props.Count == 0) return result;
        Func<Guid, string>? familyOf = null;
#if KILN_3218
        if (Spawn.Available)
        {
            Dictionary<Guid, string>? families = null;
            familyOf = template =>
            {
                families ??= new();
                if (!families.TryGetValue(template, out var family))
                    families[template] = family = Spawn.Template(template)?.Family ?? "";
                return family;
            };
        }
#endif
        bool colliders = Capabilities.Is("build.prop_collider_bounds");
        foreach (var p in props)
        {
            if (altars.Contains(p.Entity.Value))
            {
                result.Add(new(p.Entity, ShaperLocale.In(language, "errors.protected.flame_altar"), p.Position) { Extent = Body(p, colliders) });
                continue;
            }
            if (IsLivingProp(p, familyOf)) continue;
            if (p.TemplateName.Contains("Altar", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(new(p.Entity, ShaperLocale.In(language, "errors.protected.flame_altar"), p.Position) { Extent = Body(p, colliders) });
                continue;
            }
            if (IsOccupiedChest(p))
                result.Add(new(p.Entity, ShaperLocale.In(language, "errors.protected.chest_with_items", p.DisplayName), p.Position) { Extent = Body(p, colliders) });
        }
        return result;
    }

    // protect-scope: the object's collider box (Kiln 33.3+ build.prop_collider_bounds), so a shaped edit is checked against
    // its whole body. Null when Kiln can't measure it: the pipeline then uses a fixed reach around its position.
    private static WorldAabb? Body(PlacedProp p, bool colliders)
    {
        if (!colliders) return null;
        try { return Build.PropColliderBounds(p.Entity)?.Collider; }
        catch (Exception e) when (e is KilnUnavailableException or BuildException) { return null; }
    }

    private static bool IsOccupiedChest(PlacedProp p)
    {
        try { return Items.Read(p.Entity) is { IsPlayer: false, IsNpc: false, UsedSlots: > 0 }; }
        catch (KilnUnavailableException) { return false; }
    }

    internal static bool IsLivingProp(PlacedProp p, Func<Guid, string>? familyOf = null)
    {
        if (p.Kind is TemplateKind.Creature or TemplateKind.Npc || Props.PropCatalogue.IsAnimalPlacementTemplate(p.TemplateName))
            return true;
        string family = familyOf?.Invoke(p.Template) ?? "";
        return !string.IsNullOrEmpty(family) && Props.PropCatalogue.LivingFamilies.Contains(family);
    }

    private static CellBox BoxOf(WorldPosition min, WorldPosition max)
    {
        var a = Build.CellOf(min);
        var b = Build.CellOf(max);
        return CellBox.FromCorners(a, b);
    }
}
