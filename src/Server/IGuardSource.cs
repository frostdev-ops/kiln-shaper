using Kiln;

namespace KilnShaper.Server;

/// <summary>What <see cref="KilnWorldGuard"/> asks Kiln. Only the questions are here (<see cref="KilnGuardSource"/>); what an
/// answer means for an edit is decided in the guard, so tests can check it without a game.</summary>
internal interface IGuardSource
{
    /// <summary>Kiln.Build works.</summary>
    bool Available { get; }

    /// <summary>Every base: its name, its cells with the row that touches it and without, and whether <paramref name="player"/> may
    /// build there (asked only for the bases an edit touches).</summary>
    IEnumerable<(string? Name, CellBox Area, CellBox Inside, Func<BaseRight> Right)> Bases(EntityId player);

    /// <summary>The bases' Flame Altars.</summary>
    IEnumerable<EntityId> Altars { get; }

    /// <summary>The objects whose position is in <paramref name="box"/> (one pass over the loaded entities).</summary>
    IReadOnlyList<PlacedProp> Props(CellBox box);

    /// <summary>Kiln finds every object whose body meets a box in one query.</summary>
    bool FindsBodies { get; }

    /// <summary>The objects whose body meets <paramref name="box"/> (reads every loaded object's shapes: once per edit, never
    /// for a brush dab).</summary>
    IReadOnlyList<PropGeometry> Overlapping(CellBox box);

    /// <summary>Kiln measures one object's body.</summary>
    bool MeasuresBodies { get; }

    /// <summary>One object's body, or null when Kiln can't tell.</summary>
    WorldAabb? Body(EntityId entity);

    /// <summary>An object's inventory, or null when it has none.</summary>
    InventoryContents? Contents(EntityId entity);

    /// <summary>A template's family in the game ("Container", "Animal"), or null when this Kiln doesn't tell.</summary>
    Func<Guid, string>? FamilyOf { get; }

    /// <summary>A cell's low corner in the world.</summary>
    WorldPosition CornerOf(CellPos cell);

    /// <summary>The protected zones in force.</summary>
    IReadOnlyList<ProtectionZone> Zones { get; }

    /// <summary>How far, in metres, an edit may reach into a zone and still only touch it. 0: touching a zone is inside
    /// it.</summary>
    double ZoneTouch => 0;

    /// <summary>The zone that stops <paramref name="player"/> from building or changing ground at a point, or null.</summary>
    ProtectionZone? DeniedAt(EntityId player, WorldPosition at);

    /// <summary>The zone that stops <paramref name="player"/> from placing an object at a point (<paramref name="taking"/>: from
    /// taking one away), or null: what <c>IPropWorld.MayChange</c> asks.</summary>
    ProtectionZone? ObjectDeniedAt(EntityId player, WorldPosition at, bool taking) => DeniedAt(player, at);

    /// <summary>The zone Kiln stops a new object at <paramref name="at"/> for, or null. Unlike <see cref="ObjectDeniedAt"/> it counts
    /// a zone just beside the point where Kiln does.</summary>
    ProtectionZone? PlacingDeniedAt(EntityId player, WorldPosition at) => ObjectDeniedAt(player, at, taking: false);
}

/// <summary>A player's right to build in a base.</summary>
internal enum BaseRight
{
    /// <summary>They may.</summary>
    Allowed,
    /// <summary>They may not.</summary>
    Denied,
    /// <summary>The player isn't in the world.</summary>
    NoPlayer,
    /// <summary>Kiln can't tell: counts as no.</summary>
    Unknown,
}

/// <summary><see cref="IGuardSource"/> on Kiln: bases from Kiln.Blocks (<c>Bases.All</c>, <c>Bases.MayBuild</c>, K12) or
/// Kiln.Build's base list, objects from Kiln.Build, inventories from Kiln.Items, zones from Kiln.Gameplay.</summary>
[ServerOnly]
internal sealed class KilnGuardSource : IGuardSource
{
    public bool Available => Build.Available;

    public IEnumerable<(string? Name, CellBox Area, CellBox Inside, Func<BaseRight> Right)> Bases(EntityId player)
    {
        var who = Players.Available ? Players.Find(player) : null;
        if (Kiln.Bases.Available && Capabilities.Is("stations.read"))
        {
            foreach (var b in Kiln.Bases.All)
                yield return (b.Name, Cells(b.Min, b.Max, touching: true), Cells(b.Min, b.Max, touching: false), () => who is null ? BaseRight.NoPlayer
                    : !Kiln.Bases.MayBuildAvailable ? BaseRight.Unknown
                    : Kiln.Bases.MayBuild(who, b).Allowed ? BaseRight.Allowed : BaseRight.Denied);
            yield break;
        }
        // Kiln.Blocks' bases unavailable: Kiln.Build's own list (no rights).
        if (!Build.Available) yield break;
        foreach (var b in Build.Bases)
            if (!b.Abandoned) yield return (null, Cells(Low(b), High(b), touching: true), AreaOf(b), static () => BaseRight.Unknown);
    }

    public IEnumerable<EntityId> Altars => Build.Available ? Build.Bases.Select(b => b.Altar) : [];

    public IReadOnlyList<PlacedProp> Props(CellBox box) => Build.Available ? Build.Props(box, PropFilter.All) : throw Off();

    public bool FindsBodies => Capabilities.Is("build.props_overlap_collider");

    public IReadOnlyList<PropGeometry> Overlapping(CellBox box)
    {
        if (!Build.Available) throw Off();
        var far = Build.CornerOf(box.End);
        return Build.PropsOverlapping(Build.CornerOf(box.Min), new(far.X - Hair, far.Y - Hair, far.Z - Hair), PropExtent.Collider, PropFilter.All).Matches;
    }

    /// <summary>The far corner sits this far inside the box, in metres, so a body that only touches the box's outer face doesn't
    /// count.</summary>
    internal const double Hair = 1e-3;

    public bool MeasuresBodies => Capabilities.Is("build.prop_collider_bounds");

    public WorldAabb? Body(EntityId entity) => Build.Available ? Build.PropColliderBounds(entity)?.Collider : null;

    public InventoryContents? Contents(EntityId entity) => Items.Available ? Items.Read(entity) : throw new KilnUnavailableException("kiln.items", "Kiln can't read inventories on this server right now.");

    public Func<Guid, string>? FamilyOf
    {
        get
        {
            if (Spawn.Available) return static template => Spawn.Template(template)?.Family ?? "";
            return null;
        }
    }

    public WorldPosition CornerOf(CellPos cell) => Build.Available ? Build.CornerOf(cell) : throw Off();

    // Without kiln.gameplay nobody can register a zone, so none is in force (KilnBuildWorld.Flags goes by the same rule).
    public IReadOnlyList<ProtectionZone> Zones => InForce();

    private static IReadOnlyList<ProtectionZone> InForce() => Gameplay.Available ? Gameplay.Zones.Select(z => z.Zone).ToArray() : [];

    // Kiln 33.26 takes a centimetre off each side of an edit before it asks for zones. An older Kiln refuses the write that
    // touches one, and then Shaper has to say so first.
    public double ZoneTouch => Touch;

    internal static double Touch => (touchIsOutside ??= ShaperKilnVersion.IsAtLeast(Game.KilnVersion, 33, 26)) ? 0.01 : 0;

    private static bool? touchIsOutside;

    public ProtectionZone? DeniedAt(EntityId player, WorldPosition at) => DeniedAt(player, at, ZoneCheck.CellEdits);

    public ProtectionZone? ObjectDeniedAt(EntityId player, WorldPosition at, bool taking) =>
        DeniedAt(player, at, taking ? GameplayActions.Build | GameplayActions.Break : GameplayActions.Build);

    public ProtectionZone? PlacingDeniedAt(EntityId player, WorldPosition at) => PlacingDenied(player, at, ZoneTouch);

    /// <summary>What stops a new object: any zone within half a metre, as Kiln asks. An older Kiln (<paramref name="touch"/> 0) is
    /// asked about the point alone, as before. One sphere first: most objects have no zone near them.</summary>
    internal static ProtectionZone? PlacingDenied(EntityId player, WorldPosition at, double touch)
    {
        if (touch <= 0) return DeniedAt(player, at, GameplayActions.Build);
        if (!Gameplay.Available || !Gameplay.IsDeniedInSphere(player, at, ZoneCheck.AroundObject * Math.Sqrt(3), GameplayActions.Build, out _)) return null;
        return ZoneCheck.DenyingObject(InForce(), at, p => DeniedAt(player, p, GameplayActions.Build), touch);
    }

    internal static ProtectionZone? DeniedAt(EntityId player, WorldPosition at, GameplayActions actions)
    {
        if (!Gameplay.Available || !Gameplay.IsDenied(player, at, actions, out uint id)) return null;
        return Gameplay.Zones.FirstOrDefault(z => z.Id == id)?.Zone ?? new ProtectionZone(); // a zone Kiln names no owner for
    }

    /// <summary>The cells in a base.</summary>
    internal static CellBox AreaOf(PlayerBase b) => Cells(Low(b), High(b), touching: false);

    private static WorldPosition Low(PlayerBase b) => new(b.Center.X - b.Half.X, b.Center.Y - b.Half.Y, b.Center.Z - b.Half.Z);
    private static WorldPosition High(PlayerBase b) => new(b.Center.X + b.Half.X, b.Center.Y + b.Half.Y, b.Center.Z + b.Half.Z);

    private static CellBox Cells(WorldPosition min, WorldPosition max, bool touching) =>
        Build.Available && Build.Grid is { } grid ? CellsOf(min, max, grid.Origin, grid.CellSize, touching) : throw Off();

    /// <summary>The cells a base reaches into, or (<paramref name="touching"/>) also those that only share a face with it: Kiln takes a
    /// write there for one in the base. Its box comes in floats and can be a <see cref="Hair"/> off Kiln's.</summary>
    internal static CellBox CellsOf(WorldPosition min, WorldPosition max, WorldPosition origin, double size, bool touching)
    {
        var (x0, x1) = Axis(min.X - origin.X, max.X - origin.X);
        var (y0, y1) = Axis(min.Y - origin.Y, max.Y - origin.Y);
        var (z0, z1) = Axis(min.Z - origin.Z, max.Z - origin.Z);
        return new(x0, y0, z0, x1 - x0 + 1, y1 - y0 + 1, z1 - z0 + 1);

        (int, int) Axis(double low, double high)
        {
            int first = (int)Math.Floor(low / size), last = (int)Math.Ceiling(high / size) - 1;
            return touching ? ((int)Math.Ceiling((low - Hair) / size) - 1, (int)Math.Floor((high + Hair) / size)) : (first, Math.Max(first, last));
        }
    }

    private static KilnUnavailableException Off() => new("kiln.build", "Kiln can't read the world on this server right now.");
}
