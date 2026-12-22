using Kiln;

namespace KilnShaper.Server;

/// <summary><see cref="IWorldGuard"/> on Kiln (<see cref="KilnGuardSource"/>): other players' bases, Flame Altars, chests that
/// hold something, protected zones. What can't be read counts as protected, or as not buildable (fail closed).</summary>
[ServerOnly]
internal sealed class KilnWorldGuard(IGuardSource? source = null) : IWorldGuard
{
    private readonly IGuardSource kiln = source ?? new KilnGuardSource();

    public IReadOnlyList<TouchedBase> BasesTouching(EntityId player, CellBox box) => BasesTouching(player, box, ShaperLocale.English);

    public IReadOnlyList<TouchedBase> BasesTouching(EntityId player, CellBox box, string? language)
    {
        var result = new List<TouchedBase>();
        // No world to edit without Kiln.Build: the pipeline refuses before it asks.
        if (!kiln.Available) return result;
        foreach (var (given, area, right) in kiln.Bases(player))
        {
            if (!Selections.BoxMath.Overlaps(area, box)) continue;
            string name = string.IsNullOrWhiteSpace(given) ? ShaperLocale.In(language, "errors.bases.a_base") : given;
            var may = right();
            result.Add(new(name, area, may == BaseRight.Allowed, may switch
            {
                BaseRight.Allowed => "",
                BaseRight.Denied => ShaperLocale.In(language, "errors.bases.cant_build_in", name),
                BaseRight.NoPlayer => ShaperLocale.In(language, "errors.bases.no_player"),
                _ => ShaperLocale.In(language, "errors.bases.rights_unknown"),
            }));
        }
        return result;
    }

    public string? ZoneDenying(EntityId player, CellBox box, FootprintReach? reach, string? language)
    {
        if (!kiln.Available) return null;
        return NameOf(ZoneCheck.Denying(kiln.Zones, box, reach, kiln.CornerOf, p => kiln.DeniedAt(player, p), kiln.ZoneTouch), language);
    }

    // Kiln asks the zones about the cell on each of the four sides of a column of water too, to pour it and to undo either. Right
    // beside a zone that cell is in it; where touching a zone is refused anyway, this stays as it was.
    public int WaterSides => kiln.ZoneTouch > 0 ? 1 : 0;

    public string? ZoneDenyingPlacing(EntityId player, WorldPosition at, string? language) =>
        kiln.Available ? NameOf(kiln.PlacingDeniedAt(player, at), language) : null;

    public string? ZoneDenyingObject(EntityId player, WorldPosition at, bool taking, string? language) =>
        kiln.Available ? NameOf(kiln.ObjectDeniedAt(player, at, taking), language) : null;

    private static string? NameOf(ProtectionZone? zone, string? language) => zone is null ? null
        : string.IsNullOrWhiteSpace(zone.Name) ? ShaperLocale.In(language, "errors.protected.zone_unnamed")
        : ShaperLocale.In(language, "errors.protected.zone", zone.Name);

    public IReadOnlyList<GuardedObject> ProtectedIn(CellBox box) => ProtectedIn(box, ShaperLocale.English);

    public IReadOnlyList<GuardedObject> ProtectedIn(CellBox box, string? language) => Protected(box, language, measureBodies: true);

    public IReadOnlyList<GuardedObject> ProtectedIn(CellBox box, string? language, IReadOnlyList<PropGeometry>? bodies) =>
        Protected(box, language, measureBodies: true, bodies);

    public IReadOnlyList<GuardedObject> ProtectedAt(CellBox box, string? language) => Protected(box, language, measureBodies: false);

    // measureBodies false (brush-stutter): Kiln's collider query and PropColliderBounds each read every loaded entity's
    // record, parts and collision shapes, on the tick. That is meant for once per edit; 1.7.0 and 1.7.1 also did it for every
    // brush dab (up to 60 a second), the likely cause of Wulfhram's report (12-21: pulled back while moving with the Level
    // brush; not measured in a game). Build.Props below is not free either: it walks the loaded entities once, but reads only
    // each one's position, then details for those near the box.
    private IReadOnlyList<GuardedObject> Protected(CellBox box, string? language, bool measureBodies, IReadOnlyList<PropGeometry>? known = null)
    {
        var result = new List<GuardedObject>();
        if (!kiln.Available) return [new GuardedObject(EntityId.None, ShaperLocale.In(language, "errors.protected.unchecked"), default)];
        var altars = new HashSet<uint>(kiln.Altars.Select(a => a.Value));
        IReadOnlyList<PlacedProp> props;
        try { props = kiln.Props(box); }
        catch (Exception e) when (e is KilnUnavailableException or BuildException)
        {
            // Props cannot be read: count the selection as holding something protected (fail closed).
            return [new GuardedObject(EntityId.None, ShaperLocale.In(language, "errors.protected.unchecked"), kiln.CornerOf(box.Min))];
        }
        // protect-review: one collider query for the whole box (one scan of the loaded entities, not one per object). It adds
        // the props whose body meets the box though their centre is outside it, and gives each one's body for the pipeline's
        // reach test. Without it, each protected prop is measured on its own (below), or gets the fixed reach.
        Dictionary<uint, WorldAabb?>? bodies = null;
        if (known is not null) props = WithOverlapping(props, Meeting(box, known), out bodies);
        else if (measureBodies && kiln.FindsBodies)
        {
            try { props = WithOverlapping(props, kiln.Overlapping(box), out bodies); }
            catch (Exception e) when (e is KilnUnavailableException or BuildException or ArgumentException) { bodies = null; }
        }
        if (props.Count == 0) return result;
        Func<Guid, string>? familyOf = null;
        if (kiln.FamilyOf is { } family)
        {
            Dictionary<Guid, string> families = [];
            familyOf = template =>
            {
                if (!families.TryGetValue(template, out var known)) families[template] = known = family(template);
                return known;
            };
        }
        bool measure = measureBodies && bodies is null && kiln.MeasuresBodies;
        foreach (var p in props)
            if (Named(p, altars.Contains(p.Entity.Value), kiln.Contents, familyOf, language) is { } name)
                result.Add(new(p.Entity, name, p.Position) { Extent = Body(p, bodies, measure) });
        return result;
    }

    // Of bodies measured for a larger box, those that meet this one (a body that only touches its far faces doesn't, as in
    // KilnGuardSource.Overlapping). One whose size isn't known counts.
    private PropGeometry[] Meeting(CellBox box, IReadOnlyList<PropGeometry> bodies)
    {
        WorldPosition low = kiln.CornerOf(box.Min), far = kiln.CornerOf(box.End);
        var area = new WorldAabb(low, new(far.X - KilnGuardSource.Hair, far.Y - KilnGuardSource.Hair, far.Z - KilnGuardSource.Hair));
        return bodies.Where(b => b.Collider is not { } body || body.Intersects(area)).ToArray();
    }

    /// <summary>What a protected object is called in a refusal, or null when an edit may take it: Flame Altars and anything
    /// that holds items are protected, animals and villagers aren't objects. A container whose items can't be read counts as
    /// protected.</summary>
    internal static string? Named(PlacedProp p, bool baseAltar, Func<EntityId, InventoryContents?> read, Func<Guid, string>? familyOf,
        string? language)
    {
        if (baseAltar) return ShaperLocale.In(language, "errors.protected.flame_altar");
        if (IsLivingProp(p, familyOf)) return null;
        if (p.TemplateName.Contains("Altar", StringComparison.OrdinalIgnoreCase)) return ShaperLocale.In(language, "errors.protected.flame_altar");
        try
        {
            return read(p.Entity) is { IsPlayer: false, IsNpc: false, UsedSlots: > 0 }
                ? ShaperLocale.In(language, "errors.protected.chest_with_items", p.DisplayName) : null;
        }
        catch (Exception e) when (e is KilnUnavailableException or NotSupportedException) // Kiln.Items is off, or can't read this world
        {
            return MayHoldItems(p, familyOf) ? ShaperLocale.In(language, "errors.protected.unchecked") : null;
        }
    }

    // The game's families for objects with an inventory; by name where the family isn't known.
    private static bool MayHoldItems(PlacedProp p, Func<Guid, string>? familyOf) => familyOf?.Invoke(p.Template) is { Length: > 0 } family
        ? family is "Container" or "Factory"
        : p.TemplateName.Contains("Chest", StringComparison.OrdinalIgnoreCase) || p.TemplateName.Contains("Storage", StringComparison.OrdinalIgnoreCase);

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

    // protect-scope: the object's collider box, so a shaped edit is checked against its whole body: from the box's collider
    // query, else measured on its own (Kiln 33.3+ build.prop_collider_bounds; each measurement scans the loaded entities).
    // Null when Kiln can't measure it: the pipeline then uses a fixed reach around its position.
    private WorldAabb? Body(PlacedProp p, Dictionary<uint, WorldAabb?>? bodies, bool measure)
    {
        if (bodies is not null) return bodies.GetValueOrDefault(p.Entity.Value);
        if (!measure) return null;
        try { return kiln.Body(p.Entity); }
        catch (Exception e) when (e is KilnUnavailableException or BuildException) { return null; }
    }

    internal static bool IsLivingProp(PlacedProp p, Func<Guid, string>? familyOf = null)
    {
        if (p.Kind is TemplateKind.Creature or TemplateKind.Npc || Props.PropCatalogue.IsAnimalPlacementTemplate(p.TemplateName))
            return true;
        string family = familyOf?.Invoke(p.Template) ?? "";
        return !string.IsNullOrEmpty(family) && Props.PropCatalogue.LivingFamilies.Contains(family);
    }
}
