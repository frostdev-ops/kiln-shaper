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
        foreach (var (given, area, inside, right) in kiln.Bases(player))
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
            }) { Inside = inside });
        }
        return result;
    }

    public string? ZoneDenying(EntityId player, CellBox box, FootprintReach? reach, string? language)
    {
        if (!kiln.Available) return null;
        return NameOf(ZoneCheck.Denying(kiln.Zones, box, reach, kiln.CornerOf, p => kiln.DeniedAt(player, p), kiln.ZoneTouch), language);
    }

    // Kiln asks the zones about the cell on each of the four sides of a column of water too, to pour it and to undo either, and
    // that cell may touch a zone no more than a block may.
    public int WaterSides => 1;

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

    // Finding or measuring bodies makes Kiln read every loaded object's record, parts and shapes on the tick (up to 0.5 s on a
    // server with 24,000 objects), so it is asked only when a Flame Altar or a full chest stands in or near the box, never for
    // everything around it, and never for a brush dab (measureBodies false): 1.7.0 and 1.7.1 did it for every dab, up to 60 a
    // second. Build.Props walks the loaded entities too, but reads only each one's position, then details for those near the box.
    private IReadOnlyList<GuardedObject> Protected(CellBox box, string? language, bool measureBodies, IReadOnlyList<PropGeometry>? known = null)
    {
        if (!kiln.Available) return [new GuardedObject(EntityId.None, ShaperLocale.In(language, "errors.protected.unchecked"), default)];
        var altars = new HashSet<uint>(kiln.Altars.Select(a => a.Value));
        // An object's body may meet the box though its position is outside it.
        bool around = measureBodies && known is null && (kiln.FindsBodies || kiln.MeasuresBodies);
        IReadOnlyList<PlacedProp> props;
        try { props = kiln.Props(around ? Around(box, NearCells) : box); }
        catch (Exception e) when (e is KilnUnavailableException or BuildException)
        {
            // Props cannot be read: count the selection as holding something protected (fail closed).
            return [new GuardedObject(EntityId.None, ShaperLocale.In(language, "errors.protected.unchecked"), kiln.CornerOf(box.Min))];
        }
        Dictionary<uint, WorldAabb?>? bodies = null;
        if (known is not null) props = WithOverlapping(props, Meeting(box, known), out bodies);
        if (props.Count == 0) return [];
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
        var area = new WorldAabb(kiln.CornerOf(box.Min), kiln.CornerOf(box.End));
        var inside = new List<(PlacedProp Prop, string Name)>();
        var beside = new List<(PlacedProp Prop, string Name)>();
        foreach (var p in props)
        {
            // Bodies the caller measured already say what meets the box.
            bool within = !around || area.Intersects(new(p.Position, p.Position));
            if (!within && !MayReach(p, area)) continue;
            if (Named(p, altars.Contains(p.Entity.Value), kiln.Contents, familyOf, language) is { } name) (within ? inside : beside).Add((p, name));
        }
        if (inside.Count + beside.Count == 0) return [];
        if (around) bodies = Measured([.. inside.Select(o => o.Prop), .. beside.Select(o => o.Prop)]);
        // A body that only touches the box's far faces isn't in it.
        var meets = new WorldAabb(area.Min, new(area.Max.X - KilnGuardSource.Hair, area.Max.Y - KilnGuardSource.Hair, area.Max.Z - KilnGuardSource.Hair));
        var result = new List<GuardedObject>(inside.Count);
        foreach (var (p, name) in inside) result.Add(new(p.Entity, name, p.Position) { Extent = bodies?.GetValueOrDefault(p.Entity.Value), Prop = p });
        foreach (var (p, name) in beside)
            if (bodies?.GetValueOrDefault(p.Entity.Value) is { } body && body.Intersects(meets)) result.Add(new(p.Entity, name, p.Position) { Extent = body, Prop = p });
        return result;
    }

    // How far from its position an altar's or a chest's body may reach at its normal size, in metres, and how far around an edit
    // they are looked for, in cells (32 m).
    private const double Reach = 12;
    private const int NearCells = 64;

    private static CellBox Around(CellBox b, int cells) =>
        new(b.X - cells, b.Y - cells, b.Z - cells, checked(b.SizeX + 2 * cells), checked(b.SizeY + 2 * cells), checked(b.SizeZ + 2 * cells));

    private static double ReachOf(PlacedProp p) => Reach * Math.Max(1, Math.Max(p.Scale.X, Math.Max(p.Scale.Y, p.Scale.Z)));

    private static bool MayReach(PlacedProp p, WorldAabb area)
    {
        double reach = ReachOf(p);
        return Off(p.Position.X, area.Min.X, area.Max.X) <= reach && Off(p.Position.Y, area.Min.Y, area.Max.Y) <= reach &&
            Off(p.Position.Z, area.Min.Z, area.Max.Z) <= reach;

        static double Off(double at, double low, double high) => Math.Max(0, Math.Max(low - at, at - high));
    }

    // Bodies by entity. One stays the same while its object stands as it stands, so it is measured once and not for every edit
    // near it; asked again after a while all the same (an altar grows with its level), sooner when Kiln couldn't tell.
    private readonly Dictionary<uint, (PlacedProp Prop, WorldAabb? Body, long Until)> remembered = [];
    private const int MostRemembered = 4096;

    /// <summary>The server stops: the next world in this process has other objects.</summary>
    public void Reset() => remembered.Clear();

    private Dictionary<uint, WorldAabb?> Measured(IReadOnlyList<PlacedProp> objects)
    {
        long now = Environment.TickCount64;
        var bodies = new Dictionary<uint, WorldAabb?>(objects.Count);
        var open = new Dictionary<uint, PlacedProp>();
        foreach (var p in objects)
        {
            if (remembered.TryGetValue(p.Entity.Value, out var m) && m.Prop == p && now < m.Until) bodies[p.Entity.Value] = m.Body;
            else open[p.Entity.Value] = p;
        }
        if (open.Count == 0) return bodies;
        if (remembered.Count + open.Count > MostRemembered) remembered.Clear();
        // Several: one search where they stand, instead of one pass over the loaded objects for each. Nearly every body is at its
        // object's position; one that isn't found there is looked for as far off as it may be.
        if (kiln.FindsBodies && (open.Count > 1 || !kiln.MeasuresBodies))
        {
            try
            {
                foreach (bool near in new[] { true, false })
                {
                    var left = open.Values.Where(p => !bodies.ContainsKey(p.Entity.Value)).ToArray();
                    if (left.Length == 0) return bodies;
                    foreach (var g in kiln.Overlapping(Standing(left, near ? 1 : left.Max(ReachOf))))
                        if (g.Collider is { } body && open.ContainsKey(g.Prop.Entity.Value)) Keep(g.Prop.Entity.Value, body);
                }
                foreach (uint id in open.Keys.Where(id => !bodies.ContainsKey(id)).ToArray()) Keep(id, null);
                return bodies;
            }
            catch (Exception e) when (e is KilnUnavailableException or BuildException or ArgumentException) { /* one by one, below */ }
        }
        foreach (var p in open.Values)
            if (!bodies.ContainsKey(p.Entity.Value)) Keep(p.Entity.Value, Body(p));
        return bodies;

        void Keep(uint id, WorldAabb? body)
        {
            bodies[id] = body;
            remembered[id] = (open[id], body, now + (body is null ? 5_000 : 600_000));
        }
    }

    // The box around where these stand, this many metres wider: a body meets it when it comes that near to its own position.
    private CellBox Standing(IReadOnlyCollection<PlacedProp> objects, double metres)
    {
        var zero = kiln.CornerOf(default);
        double size = kiln.CornerOf(new(1, 0, 0)).X - zero.X;
        CellPos Cell(double x, double y, double z) =>
            new((int)Math.Floor((x - zero.X) / size), (int)Math.Floor((y - zero.Y) / size), (int)Math.Floor((z - zero.Z) / size));
        return Around(Selections.BoxMath.Between(
            Cell(objects.Min(p => p.Position.X), objects.Min(p => p.Position.Y), objects.Min(p => p.Position.Z)),
            Cell(objects.Max(p => p.Position.X), objects.Max(p => p.Position.Y), objects.Max(p => p.Position.Z))), (int)Math.Ceiling(metres / size));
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

    // One object's collider box, so a shaped edit is checked against its whole body. Null when Kiln can't measure it: the
    // pipeline then uses a fixed reach around its position.
    private WorldAabb? Body(PlacedProp p)
    {
        if (!kiln.MeasuresBodies) return null;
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
