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

    public IReadOnlyList<GuardedObject> ProtectedIn(CellBox box, string? language) => Protected(box, language, measureBodies: true);

    public IReadOnlyList<GuardedObject> ProtectedAt(CellBox box, string? language) => Protected(box, language, measureBodies: false);

    // measureBodies false (brush-stutter): Kiln's collider query and PropColliderBounds each read every loaded entity's
    // record, parts and collision shapes, on the tick. That is meant for once per edit; 1.7.0 and 1.7.1 also did it for every
    // brush dab (up to 60 a second), the likely cause of Wulfhram's report (12-21: pulled back while moving with the Level
    // brush; not measured in a game). Build.Props below is not free either: it walks the loaded entities once, but reads only
    // each one's position, then details for those near the box.
    private static IReadOnlyList<GuardedObject> Protected(CellBox box, string? language, bool measureBodies)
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
        // protect-review: one collider query for the whole box (one scan of the loaded entities, not one per object). It adds
        // the props whose body meets the box though their centre is outside it, and gives each one's body for the pipeline's
        // reach test. Without it, each protected prop is measured on its own (below), or gets the fixed reach.
        Dictionary<uint, WorldAabb?>? bodies = null;
        if (measureBodies && Capabilities.Is("build.props_overlap_collider"))
        {
            try
            {
                var overlap = Build.PropsOverlapping(Build.CornerOf(box.Min), FarCorner(box), PropExtent.Collider, PropFilter.All);
                props = WithOverlapping(props, overlap.Matches, out bodies);
            }
            catch (Exception e) when (e is KilnUnavailableException or BuildException or ArgumentException) { bodies = null; }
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
        bool measure = measureBodies && bodies is null && Capabilities.Is("build.prop_collider_bounds");
        foreach (var p in props)
        {
            if (altars.Contains(p.Entity.Value))
            {
                result.Add(new(p.Entity, ShaperLocale.In(language, "errors.protected.flame_altar"), p.Position) { Extent = Body(p, bodies, measure) });
                continue;
            }
            if (IsLivingProp(p, familyOf)) continue;
            if (p.TemplateName.Contains("Altar", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(new(p.Entity, ShaperLocale.In(language, "errors.protected.flame_altar"), p.Position) { Extent = Body(p, bodies, measure) });
                continue;
            }
            if (IsOccupiedChest(p))
                result.Add(new(p.Entity, ShaperLocale.In(language, "errors.protected.chest_with_items", p.DisplayName), p.Position) { Extent = Body(p, bodies, measure) });
        }
        return result;
    }

    /// <summary>protect-review: the props found by position in a box plus those whose body meets it
    /// (<paramref name="overlapping"/>, Kiln's collider query), each once, and every overlapping prop's body by entity
    /// (null: Kiln couldn't measure it).</summary>
    internal static IReadOnlyList<PlacedProp> WithOverlapping(IReadOnlyList<PlacedProp> byPosition, IReadOnlyList<PropGeometry> overlapping,
        out Dictionary<uint, WorldAabb?> bodies)
    {
        bodies = new Dictionary<uint, WorldAabb?>(overlapping.Count);
        if (overlapping.Count == 0) return byPosition;
        var seen = new HashSet<uint>(byPosition.Count);
        foreach (var p in byPosition) seen.Add(p.Entity.Value);
        List<PlacedProp>? more = null;
        foreach (var g in overlapping)
        {
            uint id = g.Prop.Entity.Value;
            bodies[id] = g.Collider;
            if (seen.Add(id)) (more ??= []).Add(g.Prop);
        }
        return more is null ? byPosition : [.. byPosition, .. more];
    }

    // The box's far corner, a hair inside it, so a body that only touches the box's outer face doesn't count.
    private static WorldPosition FarCorner(CellBox box)
    {
        var far = Build.CornerOf(new CellPos(box.X + box.SizeX, box.Y + box.SizeY, box.Z + box.SizeZ));
        return new WorldPosition(far.X - 1e-3, far.Y - 1e-3, far.Z - 1e-3);
    }

    // protect-scope: the object's collider box, so a shaped edit is checked against its whole body: from the box's collider
    // query, else measured on its own (Kiln 33.3+ build.prop_collider_bounds; each measurement scans the loaded entities).
    // Null when Kiln can't measure it: the pipeline then uses a fixed reach around its position.
    private static WorldAabb? Body(PlacedProp p, Dictionary<uint, WorldAabb?>? bodies, bool measure)
    {
        if (bodies is not null) return bodies.GetValueOrDefault(p.Entity.Value);
        if (!measure) return null;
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
