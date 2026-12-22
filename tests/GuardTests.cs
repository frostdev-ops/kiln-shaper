using System.Numerics;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>KILN-5: what Shaper makes of Kiln's answers. Each protection here was once broken on purpose without a test
/// noticing.</summary>
public sealed class GuardTests
{
    private static readonly EntityId Ada = new(3);
    private static readonly CellBox Box = new(0, 0, 0, 20, 20, 20); // 10 m a side

    /// <summary>Kiln, as the guard sees it. Cells are half a metre, the world starts at 0.</summary>
    private sealed class Source : IGuardSource
    {
        public bool Available { get; set; } = true;
        public List<(string? Name, CellBox Area, Func<BaseRight> Right)> AllBases { get; } = [];
        public List<EntityId> AltarList { get; } = [];
        public List<PlacedProp> Objects { get; } = [];
        public Func<EntityId, InventoryContents?> Read { get; set; } = _ => null;
        public List<ProtectionZone> ZoneList { get; } = [];
        public HashSet<string> Exempt { get; } = [];
        public int BodyReads { get; private set; }
        public int ZoneQuestions { get; private set; }

        public IEnumerable<(string? Name, CellBox Area, Func<BaseRight> Right)> Bases(EntityId player) => AllBases;
        public IEnumerable<EntityId> Altars => AltarList;
        public IReadOnlyList<PlacedProp> Props(CellBox box) => Broken ? throw new BuildException("broken") : Objects;
        public bool Broken { get; set; }
        public bool FindsBodies { get; set; } = true;
        public List<PropGeometry> Bodies { get; } = [];
        public IReadOnlyList<PropGeometry> Overlapping(CellBox box) { BodyReads++; return Bodies; }
        public bool MeasuresBodies => true;
        public WorldAabb? Body(EntityId entity) { BodyReads++; return null; }
        public InventoryContents? Contents(EntityId entity) => Read(entity);
        public Func<Guid, string>? FamilyOf { get; set; }
        public WorldPosition CornerOf(CellPos c) => new(c.X * 0.5, c.Y * 0.5, c.Z * 0.5);
        public IReadOnlyList<ProtectionZone> Zones => ZoneList;

        // Kiln's rule: every Combine zone counts; of the others that hold the point, the smallest.
        public ProtectionZone? DeniedAt(EntityId player, WorldPosition at)
        {
            ZoneQuestions++;
            var here = ZoneList.Where(z => z.Contains(at)).ToArray();
            var smallest = here.Where(z => z.Overlap == ZoneOverlap.SmallestWins).OrderBy(z => z.Radius).Take(1);
            return here.Where(z => z.Overlap == ZoneOverlap.Combine).Concat(smallest)
                .FirstOrDefault(z => (z.Deny & ZoneCheck.CellEdits) != 0 && !Exempt.Contains(z.Name));
        }
    }

    private readonly Source kiln = new();
    private KilnWorldGuard Guard => new(kiln);

    private static PlacedProp Prop(uint id, string template) =>
        new(new(id), Guid.Empty, template, new(2, 2, 2), Quaternion.Identity, Vector3.One, 0u, TemplateKind.Prop, PropFlags.Placed);

    private static InventoryContents Holding(uint id, int count) => new(new(id), true, 0, 1, 1, [], count == 0 ? [] :
        [new InventorySlot(new SlotId(1), new ItemId(7), count, new EntityId(9), 0, null, InventoryCategory.Generic, 0, false, false, false, 0)]);

    private string? Zone(CellBox? box = null, FootprintReach? reach = null) => Guard.ZoneDenying(Ada, box ?? Box, reach, "en");

    private static ProtectionZone Ball(string name, double x, double radius, GameplayActions deny = GameplayActions.Build,
        ZoneOverlap overlap = ZoneOverlap.SmallestWins) =>
        new() { Name = name, Center = new(x, 5, 5), Radius = radius, Deny = deny, Overlap = overlap };

    [Fact]
    public void Flame_altars_are_protected_by_their_base_and_by_their_name()
    {
        kiln.Objects.Add(Prop(1, "Crown_Of_Flames"));
        Assert.Empty(Guard.ProtectedIn(Box, "en"));
        kiln.AltarList.Add(new(1));
        kiln.Objects.Add(Prop(2, "Prop_FlameAltar"));
        foreach (var found in new[] { Guard.ProtectedIn(Box, "en"), Guard.ProtectedAt(Box, "en") })
            Assert.Equal([(1u, "Flame Altar"), (2u, "Flame Altar")], found.Select(g => (g.Entity.Value, g.Name)));
    }

    [Fact]
    public void Chests_are_protected_while_they_hold_something()
    {
        kiln.Objects.Add(Prop(1, "Prop_Chest_Wood"));
        kiln.Objects.Add(Prop(2, "Prop_Chair"));
        kiln.Read = e => e.Value == 1 ? Holding(1, 5) : null;
        Assert.Equal(1u, Assert.Single(Guard.ProtectedIn(Box, "en")).Entity.Value);
        Assert.Contains("with items in it", Assert.Single(Guard.ProtectedAt(Box, "en")).Name);
        kiln.Read = e => e.Value == 1 ? Holding(1, 0) : null;
        Assert.Empty(Guard.ProtectedIn(Box, "en"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Container")]
    public void A_container_whose_items_cannot_be_read_is_protected_and_a_chair_is_not(string? family)
    {
        // KILN-12
        var chest = family is null ? Prop(1, "Prop_Chest_Wood") : Prop(1, "Prop_Barrel") with { Template = Guid.NewGuid() };
        kiln.Objects.Add(chest);
        kiln.Objects.Add(Prop(2, "Prop_Chair"));
        if (family is not null) kiln.FamilyOf = t => t == chest.Template ? family : "Prop";
        foreach (Exception e in new Exception[] { new KilnUnavailableException("kiln.items", "off"), new NotSupportedException() })
        {
            kiln.Read = _ => throw e;
            var found = Assert.Single(Guard.ProtectedIn(Box, "en"));
            Assert.Equal((1u, "something Shaper can't check"), (found.Entity.Value, found.Name));
        }
    }

    [Fact]
    public void Objects_that_cannot_be_read_count_as_protected()
    {
        kiln.Broken = true;
        Assert.True(Assert.Single(Guard.ProtectedIn(Box, "en")).Entity.IsNone);
        kiln.Available = false;
        Assert.True(Assert.Single(Guard.ProtectedAt(Box, "en")).Entity.IsNone);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_brush_dab_never_measures_bodies(bool findsBodies)
    {
        // 1.7.2: measuring reads every loaded object's shapes, up to 60 times a second.
        kiln.FindsBodies = findsBodies;
        kiln.Objects.Add(Prop(1, "Prop_FlameAltar"));
        Assert.Single(Guard.ProtectedAt(Box, "en"));
        Assert.Equal(0, kiln.BodyReads);
        Assert.Single(Guard.ProtectedIn(Box, "en"));
        Assert.Equal(1, kiln.BodyReads);
    }

    [Fact]
    public void Bodies_a_caller_already_measured_are_not_measured_again()
    {
        // GUARD-SITE: a site preview knows them. Box is 0 to 10 m; the bodies were measured for a larger box.
        static PropGeometry Reaching(uint id, double x0, double x1) =>
            new(Prop(id, "Prop_FlameAltar") with { Position = new(x1 + 5, 2, 2) }, null, null, "") { Collider = new WorldAabb(new(x0, 1, 1), new(x1, 3, 3)) };
        PropGeometry inside = Reaching(1, 9, 12), touching = Reaching(2, 10, 12), beside = Reaching(3, 11, 14);
        var unmeasured = new PropGeometry(Prop(4, "Prop_FlameAltar") with { Position = new(30, 2, 2) }, null, null, "no shape");
        var found = Guard.ProtectedIn(Box, "en", [inside, touching, beside, unmeasured]);
        Assert.Equal(0, kiln.BodyReads);
        Assert.Equal([1u, 4u], found.Select(g => g.Entity.Value));
        Assert.Equal(inside.Collider, found[0].Extent);
        // the same answer as Kiln's own question for this box
        kiln.Bodies.AddRange([inside, unmeasured]);
        Assert.Equal(found, Guard.ProtectedIn(Box, "en"));
        Assert.Equal(1, kiln.BodyReads);
        // not known: it asks
        Assert.Equal(found, Guard.ProtectedIn(Box, "en", null));
        Assert.Equal(2, kiln.BodyReads);
    }

    [Theory]
    [InlineData(nameof(BaseRight.Allowed), true)]
    [InlineData(nameof(BaseRight.Denied), false)]
    [InlineData(nameof(BaseRight.NoPlayer), false)]
    [InlineData(nameof(BaseRight.Unknown), false)]
    public void Only_a_clear_yes_lets_a_player_build_in_a_base(string right, bool may)
    {
        kiln.AllBases.Add(("Bo's base", new CellBox(10, 0, 0, 40, 40, 40), () => Enum.Parse<BaseRight>(right)));
        kiln.AllBases.Add(("Far", new CellBox(20, 0, 0, 40, 40, 40), () => throw new InvalidOperationException("not asked")));
        var touched = Assert.Single(Guard.BasesTouching(Ada, Box, "en"));
        Assert.Equal(("Bo's base", may, may), (touched.Name, touched.MayBuild, touched.Reason.Length == 0));
    }

    [Fact]
    public void A_zone_stops_an_edit_that_reaches_into_it_and_is_named()
    {
        Assert.Null(Zone());
        kiln.ZoneList.Add(Ball("Spawn", 14, 5)); // its edge is 1 m inside the box
        Assert.Equal("The zone \"Spawn\"", Zone());
        Assert.Equal("This area", With(kiln.ZoneList[0] with { Name = "" }));
        // Out of reach, or a zone that only stops looting: nothing to say.
        Assert.Null(With(Ball("Far", 16, 5)));
        Assert.Null(With(Ball("Loot", 5, 5, GameplayActions.Loot)));
        Assert.NotNull(With(Ball("Ground", 5, 5, GameplayActions.Terraform)));

        string? With(ProtectionZone z) { kiln.ZoneList[0] = z; return Zone(); }
    }

    [Theory]
    [InlineData(ZoneShape.Box)]
    [InlineData(ZoneShape.Cylinder)]
    public void Boxes_and_cylinders_count_by_their_own_shape(ZoneShape shape)
    {
        ProtectionZone At(double x) => new()
        {
            Name = "z", Shape = shape, Center = new(x, 0, 5), Radius = 3, Min = new(x - 3, 2, 2), Max = new(x + 3, 8, 8),
        };
        kiln.ZoneList.Add(At(12));
        Assert.NotNull(Zone());
        kiln.ZoneList[0] = At(14);
        Assert.Null(Zone());
        kiln.ZoneList[0] = At(5) with { Min = new(2, 11, 2), Max = new(8, 14, 8) }; // above the box
        Assert.Null(Zone());
    }

    [Fact]
    public void A_zone_lets_its_own_people_build_with_one_question()
    {
        kiln.ZoneList.Add(Ball("Spawn", 5, 100));
        kiln.Exempt.Add("Spawn");
        Assert.Null(Zone(new CellBox(-60, -60, -60, 128, 128, 128)));
        Assert.Equal(1, kiln.ZoneQuestions);
    }

    [Fact]
    public void Without_a_zone_near_a_dab_asks_nothing()
    {
        for (int i = 0; i < 50; i++) kiln.ZoneList.Add(Ball("z" + i, 1000 + i * 50, 20));
        Assert.Null(Zone());
        Assert.Equal(0, kiln.ZoneQuestions);
    }

    [Fact]
    public void A_small_zone_that_allows_building_counts_inside_a_big_one_that_does_not()
    {
        kiln.ZoneList.Add(Ball("Town", 5, 60));
        kiln.ZoneList.Add(Ball("Plot", 5, 12, GameplayActions.None)); // holds the whole box: its corners are 8.7 m out
        Assert.Null(Zone());
        // One metre past the plot, and it is Town's ground.
        Assert.Equal("The zone \"Town\"", Zone(new CellBox(0, 0, 0, 40, 20, 20)));
    }

    [Fact]
    public void A_curve_past_a_zone_is_free_and_one_through_it_is_not()
    {
        // An L: along x at z 0, then along z at x 100 (cells). Its box is mostly empty.
        var cells = new HashSet<CellPos>();
        for (int i = 0; i <= 100; i++) { cells.Add(new(i, 10, 0)); cells.Add(new(100, 10, i)); }
        var shape = new Cells(new CellBox(0, 10, 0, 101, 1, 101), cells);
        FootprintReach Reach() => FootprintReach.For(new OperationFootprint(shape.Bounds, cells.Count) { Scope = new FootprintScope(shape, 1) })!;
        kiln.ZoneList.Add(new() { Name = "Corner", Center = new(10, 5, 40), Radius = 8, Deny = GameplayActions.Build });
        Assert.NotNull(Zone(shape.Bounds)); // the box does reach it
        Assert.Null(Zone(shape.Bounds, Reach()));
        kiln.ZoneList[0] = kiln.ZoneList[0] with { Center = new(25, 5, 4) };
        Assert.Equal("The zone \"Corner\"", Zone(shape.Bounds, Reach()));
        kiln.Exempt.Add("Corner");
        Assert.Null(Zone(shape.Bounds, Reach()));
    }

    private FootprintReach ReachOf(ISelection shape) =>
        FootprintReach.For(new OperationFootprint(shape.Bounds, 1) { Scope = new FootprintScope(shape, 1) })!;

    [Fact]
    public void A_big_curve_round_a_zone_is_free()
    {
        // 200 m a side and 30 m up: more cells in its box than one check may look at.
        var cells = new HashSet<CellPos> { new(0, 59, 0) };
        for (int i = 0; i < 400; i++) { cells.Add(new(i, 0, 0)); cells.Add(new(399, 0, i)); }
        var shape = new Cells(new CellBox(0, 0, 0, 400, 60, 400), cells);
        Assert.True(shape.Bounds.Count > FootprintReach.DefaultBudget);
        ProtectionZone At(double x, double z) => new() { Name = "House", Center = new(x, 5, z), Radius = 8, Deny = GameplayActions.Build };
        kiln.ZoneList.Add(At(60, 140));
        Assert.Null(Zone(shape.Bounds, ReachOf(shape)));
        kiln.ZoneList[0] = At(195, 140);
        Assert.Equal("The zone \"House\"", Zone(shape.Bounds, ReachOf(shape)));
    }

    [Fact]
    public void A_brush_beside_a_zone_is_free_and_one_that_touches_it_is_not()
    {
        // A ball of 20 cells (10 m); the zone is a box at the corner of the ball's box.
        var ball = Ball(new CellBox(0, 0, 0, 20, 20, 20));
        ProtectionZone From(double at) => new()
        {
            Name = "House", Shape = ZoneShape.Box, Min = new(at, at, at), Max = new(20, 20, 20), Deny = GameplayActions.Terraform,
        };
        kiln.ZoneList.Add(From(9));
        Assert.NotNull(Zone(ball.Bounds)); // the box does reach it
        Assert.Null(Zone(ball.Bounds, ReachOf(ball)));
        kiln.ZoneList[0] = From(7);
        Assert.NotNull(Zone(ball.Bounds, ReachOf(ball)));
    }

    [Fact]
    public void Cells_on_both_sides_of_a_zone_count_as_kiln_counts_them()
    {
        // Kiln looks at the box around the changed cells of each of its blocks (8 cells a side), so this check must too, or
        // Kiln would refuse a part of an edit that has begun.
        var pair = new Cells(new CellBox(8, 8, 8, 8, 8, 8), [new(8, 8, 8), new(15, 15, 15)]);
        kiln.ZoneList.Add(new() { Name = "Post", Center = new(6, 6, 6), Radius = 0.4, Deny = GameplayActions.Build });
        Assert.NotNull(Zone(pair.Bounds, ReachOf(pair)));
        // The same two cells in two of Kiln's blocks.
        var apart = new Cells(new CellBox(4, 4, 4, 8, 8, 8), [new(4, 4, 4), new(11, 11, 11)]);
        kiln.ZoneList[0] = kiln.ZoneList[0] with { Center = new(4, 4, 4) };
        Assert.Null(Zone(apart.Bounds, ReachOf(apart)));
    }

    [Fact]
    public void A_shape_too_big_to_look_at_is_checked_by_its_box()
    {
        // It fills its box as far as anyone can tell, so the zone in it stops it, with few questions.
        var cells = new HashSet<CellPos> { new(0, 0, 0), new(799, 199, 799) };
        var shape = new Cells(new CellBox(0, 0, 0, 800, 200, 800), cells);
        kiln.ZoneList.Add(Ball("Town", 200, 190));
        Assert.Equal("The zone \"Town\"", Zone(shape.Bounds, ReachOf(shape)));
        Assert.InRange(kiln.ZoneQuestions, 1, 3);
        // Also where a smaller zone allows building in one part of it.
        kiln.ZoneList.Add(Ball("Plot", 200, 60, GameplayActions.None));
        int before = kiln.ZoneQuestions;
        Assert.Equal("The zone \"Town\"", Zone(shape.Bounds, ReachOf(shape)));
        Assert.InRange(kiln.ZoneQuestions - before, 1, 1000);
    }

    private static ISelection Ball(CellBox box) =>
        CoreSelection.FromWire(new SelectionWire(SelectionShape.Ellipsoid, box, 1, []));

    private sealed class Cells(CellBox bounds, HashSet<CellPos> cells) : ISelection
    {
        public SelectionShape Shape => SelectionShape.Curve;
        public CellBox Bounds => bounds;
        public long CellCount => cells.Count;
        public bool Contains(CellPos p) => cells.Contains(p);
        public ISelection Expand(ShaperFace face, int cells) => throw new NotSupportedException();
        public ISelection Contract(ShaperFace face, int cells) => throw new NotSupportedException();
        public ISelection Shift(CellPos delta) => throw new NotSupportedException();
        public SelectionWire ToWire() => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void Every_edit_asks_kiln_to_check_zones_except_an_admins_with_protected_objects_included(bool includeProtected, bool noZones, bool checks)
    {
        var edit = new EditSettings("player:3", Ada, Temporary: true, InBases: true, includeProtected, "Fill");
        var flags = KilnBuildWorld.Flags(edit, zones: !noZones);
        Assert.Equal(checks, flags.HasFlag(BuildFlags.RespectZones));
        Assert.True(flags.HasFlag(BuildFlags.Transient | BuildFlags.InBases));
    }

    [Theory]
    [InlineData(BuildRefusal.None, CellWriteRefusal.None)]
    [InlineData(BuildRefusal.Changed, CellWriteRefusal.Changed)]
    [InlineData(BuildRefusal.NotLoaded, CellWriteRefusal.NotLoaded)]
    [InlineData(BuildRefusal.Zone, CellWriteRefusal.Refused)]
    [InlineData(BuildRefusal.Base, CellWriteRefusal.Refused)]
    public void A_write_kiln_refused_is_never_taken_for_done(BuildRefusal kilns, CellWriteRefusal shapers)
    {
        var w = KilnBuildWorld.Written(new BuildResult(0, 0, false, false, Box, 0, kilns));
        Assert.Equal((shapers, shapers == CellWriteRefusal.None), (w.Refusal, w.Reason.Length == 0));
    }

    [Fact]
    public void Releasing_an_area_reaches_kiln()
    {
        var asked = new List<CellBox>();
        Assert.Equal(4, new KilnBuildWorld(b => { asked.Add(b); return 4; }).Release(Box));
        Assert.Equal([Box], asked);
    }
}
