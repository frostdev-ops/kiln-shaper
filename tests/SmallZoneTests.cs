using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Chests;
using KilnShaper.CommandLine;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Site;
using KilnShaper.Tests.Fakes;
using KilnShaper.WaterOps;
using Xunit;
using SiteFixture = KilnShaper.Tests.Site.SitePlacementTests.SiteFixture;

namespace KilnShaper.Tests;

/// <summary>Kiln looks for zones at points up to 4 m apart, so it misses a small one in the middle of a big edit. Shaper asks
/// first: each way it changes the world, against a one metre zone that none of those points hits.</summary>
public sealed class SmallZoneTests
{
    private static readonly EntityId Ada = new(3), Root = new(5);

    /// <summary>Kiln's zones, as the guard sees them, with Kiln's "smallest wins". Cells are half a metre.</summary>
    private sealed class Zones(params ProtectionZone[] zones) : IGuardSource
    {
        public List<ProtectionZone> List { get; } = [.. zones];
        public bool Available => true;
        public IEnumerable<(string? Name, CellBox Area, CellBox Inside, Func<BaseRight> Right)> Bases(EntityId player) => [];
        public IEnumerable<EntityId> Altars => [];
        public IReadOnlyList<PlacedProp> Props(CellBox box) => [];
        public bool FindsBodies => false;
        public IReadOnlyList<Kiln.PropGeometry> Overlapping(CellBox box) => [];
        public bool MeasuresBodies => false;
        public WorldAabb? Body(EntityId entity) => null;
        public InventoryContents? Contents(EntityId entity) => null;
        public Func<Guid, string>? FamilyOf => null;
        public WorldPosition CornerOf(CellPos c) => new(c.X * .5, c.Y * .5, c.Z * .5);
        IReadOnlyList<ProtectionZone> IGuardSource.Zones => List;
        public ProtectionZone? DeniedAt(EntityId player, WorldPosition at) => Denied(at, ZoneCheck.CellEdits);
        public ProtectionZone? ObjectDeniedAt(EntityId player, WorldPosition at, bool taking) =>
            Denied(at, taking ? GameplayActions.Build | GameplayActions.Break : GameplayActions.Build);
        public double ZoneTouch { get; set; } // 0.01: Kiln 33.26 and newer
        public ProtectionZone? PlacingDeniedAt(EntityId player, WorldPosition at) => ZoneTouch > 0
            ? ZoneCheck.DenyingObject(List, at, p => Denied(p, GameplayActions.Build), ZoneTouch) : Denied(at, GameplayActions.Build);
        private ProtectionZone? Denied(WorldPosition at, GameplayActions actions) =>
            List.Where(z => z.Contains(at)).OrderBy(z => (z.Max.X - z.Min.X) * (z.Max.Y - z.Min.Y) * (z.Max.Z - z.Min.Z)).FirstOrDefault() is { } z && (z.Deny & actions) != 0 ? z : null;
    }

    private static ProtectionZone Box(string name, WorldPosition min, WorldPosition max, GameplayActions deny = GameplayActions.Build | GameplayActions.Break) => new()
    {
        Name = name, Shape = ZoneShape.Box, Min = min, Max = max, Deny = deny, Overlap = ZoneOverlap.SmallestWins,
    };

    // 5.5 to 6.5 m each way, in the middle of 16 m: Kiln asks at 0, 4, 8, 12 and 16.
    private static readonly ProtectionZone Shrine = Box("Shrine", new(5.5, 5.5, 5.5), new(6.5, 6.5, 6.5));
    private static readonly WorldPosition Inside = new(6, 6, 6), Outside = new(10, 6, 10);

    private readonly FakeWorld world = new();
    private readonly Zones zones = new(Shrine);
    private readonly FakeLocator locator = new();
    private readonly FakePermissions perms = new();
    private readonly FakeWater water = new();
    private readonly PropsBackendFake props = new();
    private readonly ChestsOperationsTests.ChestFake chests = new();
    private readonly ShaperServices services;
    private readonly RequestPipeline pipe;
    private uint nextId = 1;

    public SmallZoneTests()
    {
        var settings = new ShaperServerSettings();
        settings.Find("builder")!.Tabs.Add("Chests");
        var registry = new OperationRegistry();
        services = new ShaperServices(world, new KilnWorldGuard(zones), locator, () => settings, registry) { Water = water };
        registry.Discover(services);
        registry.Register(new PlacePropOperation(props));
        registry.Register(new MovePropsOperation(props));
        registry.Register(new RotatePropsOperation(props));
        registry.Register(new DuplicatePropsOperation(props));
        registry.Register(new DeletePropsOperation(props));
        registry.Register(new ChestOperation(chests));
        ShaperStubs.RegisterMissing(registry);
        CoreSelection.Register();
        pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());
        perms.Grant(Ada, ShaperNodes.Use, ShaperNodes.Props, ShaperNodes.Chests, ShaperNodes.WaterFill, ShaperNodes.WaterDrain);
        perms.Grant(Root, ShaperNodes.Admin);
        foreach (var who in new[] { Ada, Root }) locator.Positions[who.Value] = new(8.25, 8, 8.25);
        props.ZoneAt = p => zones.List.Any(z => z.Contains(p));
        world.HistoryList.Add(new(1, "Before", 1, default));
    }

    private Task<OperationOutcome> Send(EntityId who, string op, RequestFlags flags, ShaperArgs args) =>
        pipe.Submit(new ShaperCaller(who, "p", who.Value), new ShaperRequest(nextId++, op, null, args, flags, 0));

    private Task<OperationOutcome> Typed(EntityId who, RequestFlags flags, params string[] words)
    {
        var p = ShaperCommandLine.Parse(words, null, false, out var error) ?? throw new InvalidOperationException(error);
        return pipe.Submit(new ShaperCaller(who, "p", who.Value, true), new ShaperRequest(nextId++, p.Op, null, p.Args, p.Flags | flags, 3));
    }

    private void Select(EntityId who, ISelection? s = null) => pipe.StateOf(who).SetSelection(s ?? new CuboidSelection(new CellBox(0, 0, 0, 32, 32, 32)));

    private static void Stopped(OperationOutcome r) =>
        Assert.Equal((RefusalCode.Protected, "The zone \"Shrine\" is protected, so nothing was changed. Keep away from it, or ask an admin."), (r.Code, r.Text));

    // The edit is in the history now, as Kiln would have it.
    private void Recorded(string label) => world.HistoryList.Insert(0, new(world.HistoryList.Count + 1, label, 0, default));

    [Theory]
    [InlineData("set", "9")]
    [InlineData("set", "air")]
    [InlineData("cut")]
    [InlineData("move", "4", "east")]
    [InlineData("stack", "1", "east")]
    [InlineData("paste", "at=0,0,0")]
    [InlineData("brush", "kind=add", "size=12", "material=9", "at=12,12,12")]
    public async Task Cells_and_the_objects_with_them(params string[] words)
    {
        world.Cells[new(0, 0, 0)] = Voxel.Of(5);
        Select(Ada);
        Assert.True((await Typed(Ada, RequestFlags.None, "copy")).Ok);
        Stopped(await Typed(Ada, RequestFlags.Preview, words));
        Stopped(await Typed(Ada, RequestFlags.None, words));
        Assert.Empty(world.Written);
        Assert.Empty(props.Removed);
        zones.List.Clear();
        Assert.NotEqual(RefusalCode.Protected, (await Typed(Ada, RequestFlags.None, words)).Code);
    }

    [Theory]
    [InlineData("set", "water")]
    [InlineData("drain")]
    [InlineData("drain", "12")]
    public async Task Water(params string[] words)
    {
        water.Wet = _ => true;
        Select(Ada);
        Stopped(await Typed(Ada, RequestFlags.Preview, words));
        Stopped(await Typed(Ada, RequestFlags.None, words));
        Assert.Empty(water.Calls);
        Select(Root);
        Assert.Contains("add -p", (await Typed(Root, RequestFlags.None, words)).Text);
        Assert.Empty(water.Calls);
        Assert.True((await Typed(Root, RequestFlags.IncludeProtected, words)).Ok);
        Assert.False(water.Begins[^1].RespectZones);
    }

    [Fact]
    public async Task Water_poured_or_drained_there_goes_back_only_while_the_player_may_change_it()
    {
        water.Wet = _ => true;
        zones.List.Clear();
        foreach (string[] words in new[] { new[] { "set", "water" }, ["drain", "12"] })
        {
            Select(Ada);
            Assert.True((await Typed(Ada, RequestFlags.None, words)).Ok);
            Recorded("Water");
            zones.List.Add(Shrine);
            Assert.StartsWith("The zone \"Shrine\" is protected", (await Typed(Ada, RequestFlags.None, "undo")).Text);
            Assert.Empty(world.Undos);
            zones.List.Clear();
        }
        Assert.True((await Typed(Ada, RequestFlags.None, "undo")).Ok);
    }

    // Raise, Lower and Level that follow the marked ground: the zone counts where that ground changes, not deep under it.
    [Theory]
    [InlineData("raise")]
    [InlineData("lower")]
    [InlineData("flatten")]
    public async Task Ground_that_follows_what_was_marked(string op)
    {
        void Ground(int top)
        {
            for (int x = 0; x < 32; x++)
            for (int z = 0; z < 32; z++)
            for (int y = 0; y < 32; y++)
                if (y < top || op == "flatten" && y == top) world.Cells[new(x, y, z)] = Voxel.Of(5, 255);
                else world.Cells.Remove(new(x, y, z));
        }
        ShaperArgs At(int top) => new ShaperArgs().Set("cells", 1).Set("y", top - 1).Set("marked", $"{top},{top}");
        Select(Ada);
        Ground(24);
        var done = await Send(Ada, op, RequestFlags.Preview, At(24));
        Assert.True(done.Ok, done.Text);
        done = await Send(Ada, op, RequestFlags.None, At(24));
        Assert.True(done.Ok, done.Text);
        Assert.NotEmpty(world.Written);

        world.Written.Clear();
        Ground(12);
        Stopped(await Send(Ada, op, RequestFlags.Preview, At(12)));
        Stopped(await Send(Ada, op, RequestFlags.None, At(12)));
        Assert.Empty(world.Written);
    }

    // The box around a round area or a hole holds more than the water does.
    [Fact]
    public async Task Water_beside_a_zone_and_its_undo_are_not_held_up()
    {
        water.Wet = _ => true;
        zones.List[0] = Box("Shrine", new(1.1, 5.5, 1.1), new(1.9, 6.5, 1.9)); // a corner of the box round the drain
        var drained = await Typed(Ada, RequestFlags.None, "drain", "12");
        Assert.True(drained.Ok, drained.Text);
        Recorded("Drain");
        Assert.True((await Typed(Ada, RequestFlags.None, "undo")).Ok);

        // A pit of 2 x 2 x 3 cells two cells east of the player.
        for (int x = 0; x < 32; x++)
        for (int z = 0; z < 32; z++)
        for (int y = 8; y < 16; y++)
            if (!(x is 18 or 19 && z is 16 or 17 && y >= 13)) world.Cells[new(x, y, z)] = Voxel.Of(5, 255);
        zones.List[0] = Box("Shrine", new(3.6, 6.6, 3.6), new(4.4, 7.4, 4.4)); // in the solid ground, in a corner of the box
        water.Calls.Clear();
        var filled = await Typed(Ada, RequestFlags.None, "fill", "water", "6");
        Assert.True(filled.Ok, filled.Text);
        Assert.NotEmpty(water.Calls);
        Recorded("Water");
        Assert.True((await Typed(Ada, RequestFlags.None, "undo")).Ok);

        water.Calls.Clear();
        zones.List[0] = Box("Shrine", new(9.1, 6.9, 8.1), new(9.4, 7.1, 8.4)); // in the pit
        Stopped(await Typed(Ada, RequestFlags.None, "fill", "water", "6"));
        Assert.Empty(water.Calls);
    }

    // Kiln asks about the columns round each one it pours into, and round each one whose water an undo puts back or takes. Right beside
    // a zone it would stop with a part of the water poured.
    [Theory]
    [InlineData("set", "water")]
    [InlineData("drain")]
    [InlineData("replace", "5", "water")]
    public async Task Water_keeps_one_cell_away_from_a_zone_that_blocks_may_touch(params string[] words)
    {
        water.Wet = _ => true;
        if (words[0] == "replace") for (int x = 0; x < 32; x++) for (int z = 0; z < 32; z++) for (int y = 0; y < 32; y++) world.Cells[new(x, y, z)] = Voxel.Of(5, 255);
        zones.ZoneTouch = 0.01;
        foreach (var beside in new CellBox[] { new(13, 11, 11, 3, 2, 2), new(8, 11, 11, 3, 2, 2), new(11, 11, 13, 2, 2, 3), new(11, 11, 8, 2, 2, 3) })
        {
            Select(Ada, new CuboidSelection(beside)); // the zone is the cells 11 and 12
            Stopped(await Typed(Ada, RequestFlags.Preview, words));
            Stopped(await Typed(Ada, RequestFlags.None, words));
        }
        Assert.Empty(water.Calls);
        Assert.Empty(world.Written);
        foreach (var free in new CellBox[] { new(14, 11, 11, 3, 2, 2), new(11, 11, 14, 2, 2, 3), new(11, 13, 11, 2, 2, 2) }) // the last one stands on it
        {
            Select(Ada, new CuboidSelection(free));
            var done = await Typed(Ada, RequestFlags.None, words);
            Assert.True(done.Ok, done.Text);
        }
        // Blocks go right beside it.
        Select(Ada, new CuboidSelection(new CellBox(13, 11, 11, 3, 2, 2)));
        var built = await Typed(Ada, RequestFlags.None, "set", "9");
        Assert.True(built.Ok, built.Text);
    }

    // There the cell beside the water may not touch the zone either, so Kiln would stop at the row 14 too, with a part poured.
    [Fact]
    public async Task On_an_older_kiln_water_keeps_one_more_row_away()
    {
        foreach (int x in new[] { 13, 14 })
        {
            Select(Ada, new CuboidSelection(new CellBox(x, 11, 11, 3, 2, 2)));
            Stopped(await Typed(Ada, RequestFlags.None, "set", "water"));
        }
        Assert.Empty(water.Calls);
        Select(Ada, new CuboidSelection(new CellBox(15, 11, 11, 3, 2, 2)));
        Assert.True((await Typed(Ada, RequestFlags.None, "set", "water")).Ok);
    }

    [Fact]
    public async Task Water_right_beside_a_zone_set_up_since_does_not_go_back_in_part()
    {
        zones.List.Clear();
        zones.ZoneTouch = 0.01;
        Select(Ada, new CuboidSelection(new CellBox(13, 11, 11, 3, 2, 2)));
        Assert.True((await Typed(Ada, RequestFlags.None, "set", "water")).Ok);
        Recorded("Water");
        zones.List.Add(Shrine);
        Assert.StartsWith("The zone \"Shrine\" is protected", (await Typed(Ada, RequestFlags.None, "undo")).Text);
        Assert.Empty(world.Undos);
    }

    private static ShaperArgs ObjectArgs(string op, WorldPosition from) => op switch
    {
        "prop-place" => PropsFixture.Position(Inside.X, Inside.Y, Inside.Z).Set("template", "Prop_Chair"),
        "prop-delete" => new ShaperArgs().Set("entity", 10),
        "prop-rotate" => new ShaperArgs().Set("entity", 10).Set("yaw", 90),
        _ => new ShaperArgs().Set("entity", 10).Set("dx", Inside.X - from.X).Set("dy", Inside.Y - from.Y).Set("dz", Inside.Z - from.Z),
    };

    [Theory]
    [InlineData("prop-place", false)]
    [InlineData("prop-move", false)] // into the zone
    [InlineData("prop-move", true)] // around in it
    [InlineData("prop-duplicate", false)]
    [InlineData("prop-rotate", true)]
    [InlineData("prop-delete", true)]
    public async Task Object_tools_and_an_admin_who_includes_protected_objects(string op, bool inside)
    {
        var from = inside ? Inside : Outside;
        props.Live[new(10)] = PropsFixture.Chair(new(10), from);
        var args = ObjectArgs(op, from);
        foreach (var who in new[] { Ada, Root })
        foreach (var flags in new[] { RequestFlags.Preview, RequestFlags.None })
        {
            var r = await Send(who, op, flags, args);
            Assert.False(r.Ok);
            Assert.Contains("allow changing objects", r.Text);
        }
        Assert.Empty(props.Placements);
        Assert.Empty(props.Removed);

        var preview = await Send(Root, op, RequestFlags.IncludeProtected | RequestFlags.Preview, args);
        Assert.True(preview.Ok, preview.Text);
        var done = await Send(Root, op, RequestFlags.IncludeProtected, args.Set("preview.token", preview.Data!.GetString("preview.token")));
        Assert.True(done.Ok, done.Text);
        Assert.Equal((op == "prop-delete" ? 0 : 1, op is "prop-place" or "prop-duplicate" ? 0 : 1), (props.Placements.Count, props.Removed.Count));
        Assert.False(world.Groups[^1].Options.Flags.HasFlag(BuildFlags.RespectZones));
    }

    [Fact]
    public async Task A_preview_an_admin_made_is_worth_nothing_once_they_are_no_admin()
    {
        props.Live[new(10)] = PropsFixture.Chair(new(10), Inside);
        var args = ObjectArgs("prop-delete", Inside);
        var preview = await Send(Root, "prop-delete", RequestFlags.IncludeProtected | RequestFlags.Preview, args);
        Assert.True(preview.Ok, preview.Text);
        args.Set("preview.token", preview.Data!.GetString("preview.token"));
        perms.Nodes[Root.Value].Clear();
        perms.Grant(Root, ShaperNodes.Use, ShaperNodes.Props);
        Assert.Equal(RefusalCode.NoPermission, (await Send(Root, "prop-delete", RequestFlags.IncludeProtected, args)).Code);
        Assert.False((await Send(Root, "prop-delete", RequestFlags.None, args)).Ok);
        Assert.Empty(props.Removed);
    }

    [Theory]
    [InlineData("prop-place", false)]
    [InlineData("prop-move", false)]
    [InlineData("prop-delete", true)]
    public async Task An_object_edit_in_a_zone_goes_back_only_for_an_admin(string op, bool inside)
    {
        var from = inside ? Inside : Outside;
        props.Live[new(10)] = PropsFixture.Chair(new(10), from);
        Assert.True((await Send(Root, op, RequestFlags.IncludeProtected, ObjectArgs(op, from))).Ok);
        Recorded("Objects");
        world.RedoList.Add(world.HistoryList[0]); // as if undone: the same step
        perms.Nodes[Root.Value].Clear();
        perms.Grant(Root, ShaperNodes.Use, ShaperNodes.Props);
        foreach (string step in new[] { "undo", "redo" })
        foreach (var flags in new[] { RequestFlags.Preview, RequestFlags.None })
        {
            var r = await Send(Root, step, flags, new ShaperArgs());
            Assert.Equal(RefusalCode.Protected, r.Code);
            Assert.StartsWith("The zone \"Shrine\" is protected", r.Text);
        }
        Assert.Empty(world.Undos);
        Assert.Empty(world.Redos);
        perms.Grant(Root, ShaperNodes.Admin);
        Assert.True((await Send(Root, "undo", RequestFlags.None, new ShaperArgs())).Ok);
    }

    // "Visitors only" lets a player place things and take nothing: what they placed themselves they can still take back.
    [Fact]
    public async Task Undoing_a_placement_takes_nobody_elses_object()
    {
        zones.List[0] = Box("Shrine", Shrine.Min, Shrine.Max, GameplayActions.Break);
        props.ZoneAt = null;
        Assert.True((await Send(Ada, "prop-place", RequestFlags.None, ObjectArgs("prop-place", Outside))).Ok);
        Recorded("Place prop");
        Assert.True((await Send(Ada, "undo", RequestFlags.None, new ShaperArgs())).Ok);
    }

    // The box around a move also holds what the object passed on its way.
    [Fact]
    public async Task Moving_an_object_past_a_zone_and_back_is_not_held_up()
    {
        props.Live[new(10)] = PropsFixture.Chair(new(10), new(2, 6, 2));
        Assert.True((await Send(Ada, "prop-move", RequestFlags.None, new ShaperArgs().Set("entity", 10).Set("dx", 8d).Set("dz", 8d))).Ok);
        Recorded("Move props");
        Assert.True((await Send(Ada, "undo", RequestFlags.None, new ShaperArgs())).Ok);
    }

    [Fact]
    public async Task A_new_loot_chest()
    {
        var args = new ChestDraft { Look = "box", Loot = "supplies" }.ToArgs().Set("action", "place").Set("x", Inside.X).Set("y", Inside.Y).Set("z", Inside.Z);
        zones.List[0] = Box("Shrine", new(5.9, 5.9, 5.9), new(6.1, 6.1, 6.1)); // Kiln asks half a metre around the chest
        Stopped(await Send(Ada, "chest", RequestFlags.Preview, args));
        Stopped(await Send(Ada, "chest", RequestFlags.None, args));
        Assert.Equal("The zone \"Shrine\" is protected. Change the zone's rules first (World tools > Zones), or aim outside it.", // no switch on that card
            (await Send(Root, "chest", RequestFlags.None, args)).Text);
        Assert.Equal(0, chests.Placements);
        Assert.True((await Send(Root, "chest", RequestFlags.IncludeProtected, args)).Ok);
        Recorded("Loot chest");
        perms.Nodes[Root.Value].Clear();
        perms.Grant(Root, ShaperNodes.Use, ShaperNodes.Props);
        Assert.Equal(RefusalCode.Protected, (await Send(Root, "undo", RequestFlags.None, new ShaperArgs())).Code);
    }

    // Kiln 33.26 lets blocks touch a zone, but asks about half a metre round a new object.
    [Fact]
    public async Task A_new_loot_chest_beside_a_zone()
    {
        ShaperArgs At(double x) => new ChestDraft { Look = "box", Loot = "supplies" }.ToArgs().Set("action", "place").Set("x", x).Set("y", 6.0).Set("z", 6.0);
        zones.ZoneTouch = 0.01; // the zone ends at 6.5 m
        Stopped(await Send(Ada, "chest", RequestFlags.Preview, At(6.9)));
        Stopped(await Send(Ada, "chest", RequestFlags.None, At(6.9)));
        Assert.Equal(0, chests.Placements);
        Assert.True((await Send(Ada, "chest", RequestFlags.None, At(7.0))).Ok);
        zones.ZoneTouch = 0; // an older Kiln: the point alone
        Assert.True((await Send(Ada, "chest", RequestFlags.None, At(6.9))).Ok);
    }

    // Released ground goes back at the next restart, the protected part with it.
    [Fact]
    public async Task Ground_released_from_the_save()
    {
        services.Kept.Record(new CellBox(0, 0, 0, 4, 4, 4), Ada.Value); // Kiln keeps whole chunks of 16 m
        services.Kept.Record(new CellBox(320, 0, 0, 4, 4, 4), Ada.Value);
        Assert.True((await Typed(Ada, RequestFlags.None, "kept")).Ok);
        Stopped(await Typed(Ada, RequestFlags.Preview, "release", "1"));
        Stopped(await Typed(Ada, RequestFlags.None, "release", "1"));
        Assert.True((await Typed(Root, RequestFlags.None, "kept")).Ok);
        Assert.Contains("add -p", (await Send(Root, "release", RequestFlags.Preview, new ShaperArgs().Set("area", 1))).Text); // no switch on that card
        Select(Root, new CuboidSelection(new CellBox(0, 0, 0, 2, 2, 2))); // the zone is outside, in the same chunk
        Assert.Equal(RefusalCode.Protected, (await Typed(Root, RequestFlags.None, "release", "selection")).Code);
        Assert.Empty(world.Released);

        Assert.True((await Typed(Ada, RequestFlags.None, "release", "2")).Ok);
        Assert.True((await Typed(Root, RequestFlags.None, "release", "selection", "-p")).Ok);
        Assert.Empty(services.Kept.Areas());
    }

    [Fact]
    public async Task A_building_fitted_to_its_site()
    {
        // A zone inside one cell of the cottage, which stands at 25 to 27.5 m.
        var small = new Zones(Box("Shrine", new(26.1, 15.6, 26.1), new(26.4, 15.9, 26.4)));
        var f = new SiteFixture(guard: _ => new KilnWorldGuard(small));
        await f.CopyCottageWithYardApron();
        for (int z = 50; z < 55; z++)
        for (int x = 50; x < 55; x++)
            f.World.Cells[new CellPos(x, 29, z)] = Voxel.Of(3);
        string[] words = ["site=yes", "site.clear=auto", "site.support=none", "at=50,30,50"];
        var preview = await f.RunFlags("paste", RequestFlags.Preview, words);
        Assert.StartsWith("The zone \"Shrine\" is protected", preview.Data!.GetString(SiteArgs.ResultRefusal));
        Assert.False((await f.Run("paste", words)).Ok);
        Assert.Empty(f.World.Written);
        small.List.Clear();
        var applied = await f.Run("paste", words);
        Assert.True(applied.Ok, applied.Text);
    }

    // A street one metre wide between two plots where everybody may build.
    [Fact]
    public void A_narrow_strip_between_two_plots()
    {
        var town = Box("Town", new(0, 0, 0), new(64, 16, 64));
        var guard = new KilnWorldGuard(new Zones(town, Box("West", new(4, 0, 4), new(33, 16, 60), GameplayActions.None),
            Box("East", new(34, 0, 4), new(60, 16, 60), GameplayActions.None)));
        Assert.Equal("The zone \"Town\"", guard.ZoneDenying(Ada, new CellBox(20, 2, 20, 80, 8, 60), null, "en"));
        Assert.Null(guard.ZoneDenying(Ada, new CellBox(20, 2, 20, 40, 8, 60), null, "en"));
        Assert.Null(guard.ZoneDenying(Ada, new CellBox(70, 2, 20, 40, 8, 60), null, "en"));
    }
}
