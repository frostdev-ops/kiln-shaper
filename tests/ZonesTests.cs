using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Operations;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using KilnShaper.Zones;
using Xunit;

namespace KilnShaper.Tests;

public sealed class ZonesTests
{
    private readonly FakeWorld world = new();
    private readonly ZoneFake zones = new();
    private readonly PlayerShaperState state = new(new(3));
    private static readonly ShaperGrant Admin = new(true, true, "admin", ShaperTabs.All, 4_000_000, 100, 10,
        false, true, true, true, true, false, 64, "Ready");

    private OperationContext Context(string op, ShaperArgs? args = null, bool preview = false, ISelection? selection = null) =>
        new(new(new(3), "Player"), new(1, op, null, args ?? new(), preview ? RequestFlags.Preview : 0), state,
            world, Admin, selection, null, null, CancellationToken.None);
    private static ShaperArgs SetArgs() => new ShaperArgs().Set("action", "set").Set("key", "hub").Set("noBuilding", true);
    private static ISelection Box() => new CuboidSelection(new(-4, 2, 8, 6, 4, 10));
    private static ZoneEntry Entry(string key, RuleZone zone, long order = 1, bool active = true) =>
        ZoneGeometry.Entry(key, "kiln-shaper", zone, order, active, zone.Rules, "");

    [Fact] public void Box_ends_a_centimetre_inside_its_cells_and_on_the_edge_only_at_its_foot()
    {
        var z = ZoneGeometry.FromSelection(Box(), world);
        Assert.Equal(ZoneShape.Box, z.Shape);
        Assert.Equal(new WorldPosition(-1.99, 1, 4.01), z.Min);
        Assert.Equal(new WorldPosition(.99, 2.99, 8.99), z.Max);
        Assert.Equal(new WorldPosition(-.5, 2, 6.5), z.Center);
    }

    private static readonly Dictionary<string, CellBox> Beside = new()
    {
        ["west"] = new(-5, 2, 8, 1, 4, 10), ["east"] = new(2, 2, 8, 1, 4, 10), ["north"] = new(-4, 2, 7, 6, 4, 1),
        ["south"] = new(-4, 2, 18, 6, 4, 1), ["above"] = new(-4, 6, 8, 6, 1, 10), ["below"] = new(-4, 1, 8, 6, 1, 10),
    };
    private static ProtectionZone Protect(RuleZone z) => new() { Name = "hub", Shape = z.Shape, Center = z.Center, Radius = z.Radius, Min = z.Min, Max = z.Max };
    private bool Stopped(RuleZone z, CellBox cells) => ZoneCheck.Denying([Protect(z)], cells, null, world.CornerOf, p => Protect(z).Contains(p) ? Protect(z) : null) is not null;

    [Theory] [InlineData("west")] [InlineData("east")] [InlineData("north")] [InlineData("south")] [InlineData("above")]
    public void The_cells_right_beside_a_new_zone_can_be_changed_and_none_of_its_own(string side)
    {
        var z = ZoneGeometry.FromSelection(Box(), world);
        Assert.False(Stopped(z, Beside[side]));
        var b = Box().Bounds;
        foreach (int x in new[] { b.X, b.End.X - 1 }) foreach (int y in new[] { b.Y, b.End.Y - 1 }) foreach (int q in new[] { b.Z, b.End.Z - 1 })
            Assert.True(Stopped(z, new(x, y, q, 1, 1, 1)), $"cell {x},{y},{q}");
    }
    [Theory] [InlineData(SelectionShape.Cuboid)] [InlineData(SelectionShape.Cylinder)]
    public void What_stands_on_a_zones_lowest_cells_is_protected_and_only_the_cells_below_stay_refused(SelectionShape shape)
    {
        // An object on a flat floor stands exactly on a cell's edge: a zone marked from there up must hold it.
        var s = CoreSelection.FromWire(new(shape, new(0, 2, 0, 5, 8, 5), 1, []));
        var z = ZoneGeometry.FromSelection(s, world);
        Assert.True(Protect(z).Contains(new(1.25, 1, 1.25)));
        Assert.True(Stopped(z, new(2, 1, 2, 1, 1, 1)));
        Assert.False(Stopped(z, new(2, 10, 2, 1, 1, 1))); // right above
    }
    [Fact] public void A_saved_zones_marker_shows_the_same_cells_as_a_new_ones()
    {
        var made = ZoneGeometry.FromSelection(Box(), world) with { Name = "Hub" };
        var saved = made with { Min = new(-2, 1, 4), Max = new(1, 3, 9) }; // from before the centimetre
        var cells = PreviewMarkers.Box(Box().Bounds, world, "Hub").Items.ToArray();
        Assert.Equal(cells, ZoneGeometry.Marker(made, world).Items.ToArray());
        Assert.Equal(cells, ZoneGeometry.Marker(saved, world).Items.ToArray());
        // Another mod's zone, off the grid: its own size.
        Assert.Equal(2.8, ZoneGeometry.Marker(saved with { Max = new(.8, 3, 9) }, world).GetDouble("sizeX"), 6);
    }
    [Fact] public void Round_shapes_use_cell_centres_not_a_bounding_box_disguised_as_a_sphere()
    {
        var sphere = CoreSelection.FromWire(new(SelectionShape.Ellipsoid, new(-2, -2, -2, 5, 5, 5), .75, []));
        var z = ZoneGeometry.FromSelection(sphere, world);
        Assert.Equal(ZoneShape.Sphere, z.Shape);
        Assert.Equal(new WorldPosition(.25, .25, .25), z.Center);
        Assert.Equal(.75, z.Radius);
        var cylinder = CoreSelection.FromWire(new(SelectionShape.Cylinder, new(0, 2, 0, 5, 8, 5), 1, []));
        z = ZoneGeometry.FromSelection(cylinder, world);
        Assert.Equal(ZoneShape.Cylinder, z.Shape); Assert.Equal(1, z.Radius);
        Assert.Equal(1, z.Min.Y); Assert.Equal(4.99, z.Max.Y);
    }
    [Fact] public void Unsupported_ellipsoids_and_elliptic_columns_are_refused_without_mutation()
    {
        foreach (var shape in new[] { SelectionShape.Ellipsoid, SelectionShape.Cylinder })
        {
            var s = CoreSelection.FromWire(new(shape, new(0, 0, 0, 5, 7, 9), 1, []));
            Assert.Throws<ArgumentException>(() => ZoneGeometry.FromSelection(s, world));
        }
    }
    [Fact] public async Task Create_preview_is_a_box_marker_and_changes_no_policy_cells_history_items_or_kept_areas()
    {
        var op = new ZoneOperation(zones); var c = Context("zone", SetArgs(), true, Box());
        Assert.True(op.SupportsPreview);
        var result = await op.RunAsync(c);
        Assert.True(result.Ok, result.Text); Assert.Equal("box", result.Data!.Get("preview"));
        Assert.Equal(3, result.Data.GetDouble("sizeX")); Assert.Equal(2, result.Data.GetDouble("sizeY"));
        Assert.Equal(5, result.Data.GetDouble("sizeZ")); Assert.Equal(-.5, result.Data.GetDouble("x"));
        Assert.NotEmpty(result.Data.GetString("preview.token")); AssertNoMutation();
    }
    [Theory] [InlineData(SelectionShape.Ellipsoid, "sphere")] [InlineData(SelectionShape.Cylinder, "box")]
    public async Task Round_zone_preview_uses_the_agreed_marker_contract(SelectionShape shape, string marker)
    {
        var s = CoreSelection.FromWire(new(shape, new(0, 0, 0, 5, 5, 5), 1, []));
        var r = await new ZoneOperation(zones).RunAsync(Context("zone", SetArgs(), true, s));
        Assert.True(r.Ok, r.Text); Assert.Equal(marker, r.Data!.Get("preview")); AssertNoMutation();
    }
    [Fact] public async Task Apply_carries_switches_exempt_groups_fallback_and_persistence_to_Kiln()
    {
        var a = SetArgs().Set("noTerraforming", true).Set("noGlider", true).Set("noRespawn", true)
            .Set("visitorsOnly", true).Set("groups", "admin;builders").Set("fallback", "10,20,30");
        var r = await new ZoneOperation(zones).RunAsync(Context("zone", a, selection: Box()));
        Assert.True(r.Ok, r.Text); var z = Assert.Single(zones.Sets).Zone;
        Assert.Equal((ZoneRules)31, z.Rules); Assert.Equal(new[] { "admin", "builders" }, z.Exempt.Groups);
        Assert.Equal(new WorldPosition(10, 20, 30), z.RespawnFallback); Assert.True(z.Persistent);
        world.AssertUntouched(); Assert.Equal(0, r.JournalId);
    }
    [Fact] public async Task Invalid_rules_groups_fallbacks_and_keys_are_not_silently_ignored()
    {
        foreach (var a in new[] { SetArgs().Set("noGlider", "maybe"), SetArgs().Set("groups", "unknown"),
            SetArgs().Set("fallback", "NaN,1,2"), SetArgs().Set("key", ""), SetArgs().Set("action", "oops") })
        {
            var r = await new ZoneOperation(zones).RunAsync(Context("zone", a, selection: Box()));
            Assert.False(r.Ok); Assert.Equal(RefusalCode.BadArguments, r.Code);
        }
        AssertNoMutation();
    }
    [Fact] public async Task Missing_selection_and_Kiln_refusals_have_plain_answers()
    {
        var op = new ZoneOperation(zones);
        Assert.False((await op.RunAsync(Context("zone", SetArgs()))).Ok);
        zones.NextWrite = new(false, "Building rules are unavailable here.");
        var r = await op.RunAsync(Context("zone", SetArgs(), selection: Box()));
        Assert.False(r.Ok); Assert.Equal(RefusalCode.WorldRefused, r.Code); Assert.Contains("unavailable", r.Text);
    }
    [Fact] public async Task Editing_keeps_existing_geometry_and_other_policy_fields_without_a_new_selection()
    {
        var original = ZoneGeometry.FromSelection(Box(), world) with { Rules = ZoneRules.NoBuilding, Name = "Hub",
            Exempt = new() { Groups = ["builders"] }, RespawnFallback = new(4, 5, 6) };
        zones.Entries.Add(Entry("hub", original));
        var r = await new ZoneOperation(zones).RunAsync(Context("zone", new ShaperArgs().Set("action", "edit")
            .Set("key", "hub").Set("noGlider", true)));
        Assert.True(r.Ok, r.Text); var edited = Assert.Single(zones.Sets).Zone;
        Assert.Equal(original.Min, edited.Min); Assert.Equal(original.Exempt, edited.Exempt);
        Assert.Equal(original.RespawnFallback, edited.RespawnFallback);
        Assert.Equal(ZoneRules.NoBuilding | ZoneRules.NoGlider, edited.Rules);
    }
    [Fact] public async Task Removal_preview_reads_old_area_but_never_removes_it()
    {
        zones.Entries.Add(Entry("hub", ZoneGeometry.FromSelection(Box(), world)));
        var op = new ZoneOperation(zones); var a = new ShaperArgs().Set("action", "remove").Set("key", "hub");
        var r = await op.RunAsync(Context("zone", a, true)); Assert.True(r.Ok, r.Text); AssertNoMutation();
        r = await op.RunAsync(Context("zone", a.Set("preview.token", r.Data!.GetString("preview.token"))));
        Assert.True(r.Ok, r.Text); Assert.Equal("hub", Assert.Single(zones.Removes));
    }
    [Fact] public async Task A_changed_zone_is_not_removed_using_an_old_preview()
    {
        zones.Entries.Add(Entry("hub", ZoneGeometry.FromSelection(Box(), world)));
        var op = new ZoneOperation(zones); var a = new ShaperArgs().Set("action", "remove").Set("key", "hub");
        var r = await op.RunAsync(Context("zone", a, true));
        zones.Entries[0] = zones.Entries[0] with { Zone = zones.Entries[0].Zone with { Rules = ZoneRules.NoGlider } };
        r = await op.RunAsync(Context("zone", a.Set("preview.token", r.Data!.GetString("preview.token"))));
        Assert.False(r.Ok); Assert.Contains("preview", r.Text, StringComparison.OrdinalIgnoreCase); AssertNoMutation();
    }
    [Fact] public async Task Altar_bound_zone_follows_the_authoritative_base_and_does_not_retarget_after_preview()
    {
        zones.Bases.Add(new(new(44), new(10, 20, 30), new(4, 5, 6), false)); zones.Aimed = new(44);
        var op = new ZoneOperation(zones); var a = SetArgs().Set("source", "altar");
        var r = await op.RunAsync(Context("zone", a, true)); Assert.True(r.Ok, r.Text); AssertNoMutation();
        zones.Bases.Add(new(new(45), new(40, 50, 60), new(4, 5, 6), false)); zones.Aimed = new(45);
        r = await op.RunAsync(Context("zone", a.Set("preview.token", r.Data!.GetString("preview.token"))));
        Assert.False(r.Ok); AssertNoMutation();
        a = SetArgs().Set("source", "altar");
        r = await op.RunAsync(Context("zone", a)); Assert.True(r.Ok, r.Text);
        Assert.Equal(new EntityId(45), Assert.Single(zones.Sets).Zone.Altar);
    }
    [Fact] public async Task Architect_altar_preview_is_read_only_and_actual_refusal_is_not_reported_as_success()
    {
        zones.Aimed = new(44); zones.Bases.Add(new(new(44), new(10, 20, 30), new(4, 5, 6), false));
        var op = new ArchitectAltarOperation(zones); var a = new ShaperArgs().Set("uncounted", true).Set("hidden", true).Set("noTeleport", true);
        var r = await op.RunAsync(Context("altar", a, true)); Assert.True(r.Ok, r.Text); AssertNoMutation();
        Assert.Equal("unknown", r.Data!.Get("room"));
        zones.NextWrite = new(false, "No room is left for another uncounted altar.");
        r = await op.RunAsync(Context("altar", a)); Assert.False(r.Ok); Assert.Contains("No room", r.Text);
        Assert.Empty(zones.AltarSets);
        zones.NextWrite = new(true, ""); r = await op.RunAsync(Context("altar", a)); Assert.True(r.Ok, r.Text);
        var cls = Assert.Single(zones.AltarSets).Class; Assert.True(cls.Uncounted); Assert.True(cls.Hidden); Assert.True(cls.NoTeleport);
    }
    [Fact] public async Task Altar_preview_and_apply_are_bound_to_same_altar_and_live_room_is_read_from_source()
    {
        zones.Aimed = new(44); zones.Bases.Add(new(new(44), new(1, 2, 3), new(4), false)); zones.Room = 2;
        var op = new ArchitectAltarOperation(zones); var a = new ShaperArgs().Set("uncounted", true);
        var r = await op.RunAsync(Context("altar", a, true)); Assert.Equal("2", r.Data!.Get("room"));
        zones.Aimed = default;
        r = await op.RunAsync(Context("altar", a.Set("preview.token", r.Data.GetString("preview.token"))));
        Assert.False(r.Ok); AssertNoMutation();
    }
    [Fact] public async Task Clearing_altar_class_also_previews_without_mutation()
    {
        zones.Aimed = new(44); zones.Bases.Add(new(new(44), new(1, 2, 3), new(4), false));
        var op = new ArchitectAltarOperation(zones); var a = new ShaperArgs().Set("action", "remove");
        var r = await op.RunAsync(Context("altar", a, true)); Assert.True(r.Ok, r.Text); AssertNoMutation();
        r = await op.RunAsync(Context("altar", a)); Assert.True(r.Ok, r.Text); Assert.Single(zones.AltarRemoves);
    }
    [Fact] public async Task Jump_has_no_preview_and_apply_uses_the_server_zone_centre()
    {
        zones.Entries.Add(Entry("hub", ZoneGeometry.FromSelection(Box(), world)));
        var op = new ZoneJumpOperation(zones); var a = new ShaperArgs().Set("key", "hub");
        Assert.False(op.SupportsPreview);
        var r = await op.RunAsync(Context("zone.jump", a, true)); Assert.False(r.Ok); AssertNoMutation();
        r = await op.RunAsync(Context("zone.jump", a)); Assert.True(r.Ok, r.Text);
        Assert.Equal(0, new WorldPosition(-.5, 1.995, 6.5).DistanceTo(Assert.Single(zones.Jumps)), 6);
    }
    [Fact] public async Task Removing_a_zone_without_its_preview_confirmation_is_refused()
    {
        zones.Entries.Add(Entry("hub", ZoneGeometry.FromSelection(Box(), world)));
        var r = await new ZoneOperation(zones).RunAsync(Context("zone", new ShaperArgs().Set("action", "remove").Set("key", "hub")));
        Assert.False(r.Ok); Assert.Contains("preview", r.Text, StringComparison.OrdinalIgnoreCase); AssertNoMutation();
    }
    [Fact] public void Overlap_display_uses_smallest_then_newest_and_inactive_zones_do_not_win()
    {
        var z = new RuleZone { Min = new(-10, -10, -10), Max = new(10, 10, 10), Rules = ZoneRules.NoBuilding };
        var big = Entry("big", z, 1); var small = Entry("small", z with { Min = new(-1, -1, -1), Max = new(1, 1, 1), Rules = ZoneRules.None }, 2);
        var newest = small with { Key = "new", Order = 3 };
        Assert.Equal("new", ZoneGeometry.Winner([big, small, newest], default)!.Key);
        Assert.Equal("small", ZoneGeometry.Winner([big, small, newest with { Active = false }], default)!.Key);
        Assert.Equal("big", ZoneGeometry.Winner([big, small], new(9, 0, 0))!.Key);
        Assert.Contains("Smallest", ZonesText.Overlap);
    }
    [Theory] [InlineData(ZoneRules.NoBuilding, "build")] [InlineData(ZoneRules.NoTerraforming, "ground")]
    [InlineData(ZoneRules.NoGlider, "Gliding")] [InlineData(ZoneRules.VisitorsOnly, "take")]
    public void Refusal_notices_are_short_plain_words_and_do_not_leak_rule_enum_names(ZoneRules rule, string word)
    {
        string text = ZonesText.Refusal(rule, "Town", false); Assert.Contains(word, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(rule.ToString(), text); Assert.True(text.Length < 180);
    }
    [Fact] public void Respawn_notice_distinguishes_a_move_from_an_unavailable_fallback()
    {
        Assert.Contains("moved", ZonesText.Refusal(ZoneRules.NoRespawn, "Hub", true));
        Assert.Contains("couldn't", ZonesText.Refusal(ZoneRules.NoRespawn, "Hub", false));
    }
    [Fact] public void Catalog_round_trip_preserves_shapes_groups_status_and_is_page_bounded()
    {
        for (int i = 0; i < 31; i++) zones.Entries.Add(Entry("zone-" + i, ZoneGeometry.FromSelection(Box(), world), i));
        var page = ZonesCatalog.Build(zones, 0); var decoded = ZonesCatalog.Read(page);
        Assert.Equal(ZonesCatalog.PageSize, decoded.Zones.Count); Assert.True(decoded.More);
        Assert.Equal("zone-0", decoded.Zones[0].Key); Assert.Equal(ZoneRules.None, decoded.Zones[0].Zone.Rules);
        Assert.True(page.Count <= ShaperProtocol.MaxArgs); Assert.All(page.Items, p => Assert.True(System.Text.Encoding.UTF8.GetByteCount(p.Value) <= ShaperProtocol.MaxText));
    }
    [Fact] public async Task All_policy_changes_are_checked_by_the_pipeline_not_by_client_permission_claims()
    {
        var reg = new OperationRegistry(); reg.Register(new ZoneOperation(zones)); reg.Register(new ArchitectAltarOperation(zones));
        var perms = new FakePermissions(); var player = new EntityId(3); perms.Grant(player, ShaperNodes.Use);
        var settings = new ShaperServerSettings(); var guard = new FakeGuard();
        var services = new ShaperServices(world, guard, new FakeLocator(), () => settings, reg);
        var pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());
        var r = await pipe.Submit(new(player, "Player"), new(1, "zone", Box().ToWire(), SetArgs(), RequestFlags.None));
        Assert.False(r.Ok); AssertNoMutation();
        perms.Grant(player, ShaperNodes.Admin); r = await pipe.Submit(new(player, "Player"), new(2, "zone", Box().ToWire(), SetArgs(), RequestFlags.Preview));
        Assert.True(r.Ok, r.Text); AssertNoMutation();
    }
    [Fact] public void Lane_types_are_discoverable_and_room_unknown_is_not_a_guessed_number()
    {
        Assert.Equal(ShaperTabs.Zones, new ZonesPanelTab().Tab);
        Assert.Equal("Room left: unknown", ZonesText.Room(null)); Assert.Contains("2 more altars", ZonesText.Room(2));
        foreach (IShaperOperation op in new IShaperOperation[] { new ZoneOperation(zones), new ArchitectAltarOperation(zones) })
        { Assert.True(op.SupportsPreview); Assert.Equal(ShaperNodes.Zones, op.PermissionNode); Assert.Equal(ShaperTabs.Zones, op.Tab); Assert.True(op.Traits.HasFlag(OperationTraits.Edits)); }
    }
    private void AssertNoMutation()
    {
        Assert.Empty(zones.Sets); Assert.Empty(zones.Removes); Assert.Empty(zones.AltarSets); Assert.Empty(zones.AltarRemoves);
        Assert.Empty(zones.Jumps); world.AssertUntouched(); Assert.Empty(world.Undos); Assert.Empty(world.Redos); Assert.Empty(world.Released);
        Assert.Empty(world.HistoryList);
    }
}

internal sealed class ZoneFake : IZonesWorld, IAltarRoomSource
{
    public bool Available => true;
    public bool AltarsAvailable => true;
    public bool HiddenAvailable { get; set; } = true;
    public bool UncountedAvailable { get; set; } = true;
    public ZoneRules AvailableRules => (ZoneRules)31;
    public List<ZoneEntry> Entries { get; } = [];
    public IReadOnlyList<ZoneEntry> All => Entries;
    public IReadOnlyList<string> Groups => ["admin", "builders"];
    public List<PlayerBase> Bases { get; } = [];
    public EntityId Aimed { get; set; }
    public int? Room { get; set; }
    public string? RoomReason { get; set; }
    public ZoneWriteResult NextWrite { get; set; } = new(true, "");
    public List<(string Key, RuleZone Zone)> Sets { get; } = [];
    public List<string> Removes { get; } = [];
    public List<(EntityId Altar, AltarClass Class)> AltarSets { get; } = [];
    public List<EntityId> AltarRemoves { get; } = [];
    public List<WorldPosition> Jumps { get; } = [];
    // Kiln's own check of a key.
    public ZoneEntry? Get(string key) => key.Length is 0 or > 100 ? throw new ArgumentException("a rule zone's key is 1 to 100 characters", nameof(key))
        : Entries.FirstOrDefault(z => z.Key == key);
    public PlayerBase? AimedAltar(EntityId player) => Bases.FirstOrDefault(b => b.Altar == Aimed);
    public PlayerBase? Base(EntityId altar) => Bases.FirstOrDefault(b => b.Altar == altar);
    public AltarClass? ClassOf(EntityId altar) => null;
    public int? RemainingRoom => Room;
    public ZoneWriteResult Set(string key, RuleZone zone) { if (NextWrite.Ok) Sets.Add((key, zone)); return NextWrite; }
    public ZoneWriteResult Remove(string key) { if (NextWrite.Ok) Removes.Add(key); return NextWrite; }
    public ZoneWriteResult SetAltar(EntityId altar, AltarClass value) { if (NextWrite.Ok) AltarSets.Add((altar, value)); return NextWrite; }
    public ZoneWriteResult RemoveAltar(EntityId altar) { if (NextWrite.Ok) AltarRemoves.Add(altar); return NextWrite; }
    public Task<ZoneWriteResult> Jump(EntityId player, WorldPosition position) { if (NextWrite.Ok) Jumps.Add(position); return Task.FromResult(NextWrite); }
}
