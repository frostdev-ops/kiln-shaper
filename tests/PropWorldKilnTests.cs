using System.Numerics;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>KILN-5: what Shaper decides around each Kiln call on an object: which places are refused, which flags a write
/// gets, what a refused removal means, and when an object counts as empty.</summary>
public sealed class PropWorldKilnTests
{
    private static readonly EntityId Player = new(7), Chair = new(10);
    private readonly FakeKiln kiln = new();
    private readonly HistoryHost host = new();
    private readonly PropHistory history;
    private readonly KilnPropWorld world;

    public PropWorldKilnTests()
    {
        history = new(host);
        world = new KilnPropWorld(() => [], kiln, history);
        kiln.Live[Chair] = PropsFixture.Chair(Chair, new(1, 2, 3));
    }

    private static BuildOptions Options(bool journal = true, bool zones = true) => new()
    {
        Actor = Player, Flags = BuildFlags.InBases | (zones ? BuildFlags.RespectZones : BuildFlags.None), Journal = journal, Label = "Move props",
    };

    [Fact]
    public void Every_write_keeps_the_zones_rules_the_player_and_the_undo_step()
    {
        world.Place(PropsCatalogueTests.Chair, new(1, 2, 3), Quaternion.Identity, 5, Options(), 2f);
        world.TryRemove(Chair, Options(), keepFilled: true);
        Assert.Equal(2, kiln.Writes.Count);
        Assert.All(kiln.Writes, o =>
        {
            Assert.True(o.Flags.HasFlag(BuildFlags.RespectZones));
            Assert.True(o.Flags.HasFlag(BuildFlags.InBases));
            Assert.Equal((Player, true, "Move props"), (o.Actor, o.Journal, o.Label));
        });
        Assert.Equal((2f, false), (kiln.Writes[0].Scale, kiln.Writes[0].KeepFilledContainers));
        Assert.True(kiln.Writes[1].KeepFilledContainers);
        Assert.Equal(5u, kiln.PlacedItem);
    }

    [Fact]
    public void A_preview_moved_about_makes_Kiln_read_all_objects_once()
    {
        // 1.7.2: 0.2 to 0.5 s on the tick for every step.
        EntityId[] Near(double x) => world.OverlapsCollider(new(x, 0, 0), new(x + 4, 6, 6)).Matches.Select(m => m.Prop.Entity).ToArray();
        kiln.Live[new(11)] = PropsFixture.Chair(new(11), new(8, 2, 3));
        Assert.Equal([Chair], Near(0));
        Assert.Equal([Chair], Near(1));
        Assert.Equal([new(11)], Near(6));
        Assert.Equal([Chair], world.Overlaps(new(0, 0, 0), new(4, 6, 6)).Select(m => m.Prop.Entity)); // the note of a copy
        Assert.Equal(1, kiln.Searches);

        // Something that moved, went or came is seen at once.
        kiln.Live[new(11)] = PropsFixture.Chair(new(11), new(12, 2, 3));
        Assert.Empty(Near(6));
        kiln.Live.Remove(Chair);
        Assert.Empty(Near(0));
        kiln.Live[new(12)] = PropsFixture.Chair(new(12), new(3, 2, 3));
        Assert.Equal([new(12)], Near(0));
        Assert.Equal(4, kiln.Searches);
        world.Reset();
        Near(0);
        Assert.Equal(5, kiln.Searches);
    }

    [Fact]
    public void Ground_that_is_not_loaded_beside_a_preview_does_not_make_its_answer_uncertain()
    {
        kiln.IsLoaded = area => area.Min.X >= 0;
        Assert.True(world.OverlapsCollider(new(0, 0, 0), new(4, 6, 6)).Complete);
        Assert.True(world.OverlapsCollider(new(0, 0, 0), new(4, 6, 6)).Complete);
        Assert.Equal(1, kiln.Searches);
        Assert.False(world.OverlapsCollider(new(-1, 0, 0), new(4, 6, 6)).Complete);
        Assert.Equal(2, kiln.Searches);
        Assert.Equal([Chair], world.BodiesIn(new(-1, 0, 0), new(4, 6, 6)).Matches.Select(m => m.Prop.Entity)); // a copy takes what is there
        Assert.Equal(2, kiln.Searches);
    }

    [Fact]
    public void An_object_without_a_known_body_leaves_the_answer_uncertain()
    {
        kiln.Unknown.Add(Chair);
        Assert.False(world.OverlapsCollider(new(0, 0, 0), new(4, 6, 6)).Complete);
        Assert.False(world.OverlapsCollider(new(1, 0, 0), new(5, 6, 6)).Complete);
        Assert.Equal(1, kiln.Searches);
        kiln.FindsBodies = false;
        Assert.False(world.OverlapsCollider(new(0, 0, 0), new(4, 6, 6)).Complete);
    }

    [Fact]
    public void A_protected_area_stops_a_placement_and_a_removal_before_Kiln_is_asked()
    {
        kiln.Denied = GameplayActions.Build;
        Assert.False(world.MayChange(Player, new(1, 2, 3), removal: false).Ok);
        Assert.False(world.MayChange(Player, new(1, 2, 3), removal: true).Ok);
        Assert.Equal(EntityId.None, world.Place(PropsCatalogueTests.Chair, new(1, 2, 3), Quaternion.Identity, 0, Options()));
        Assert.Equal(PropRemoval.Failed, world.TryRemove(Chair, Options(), keepFilled: false));
        Assert.False(world.Remove(Chair, Options()));
        Assert.Empty(kiln.Writes);
    }

    [Fact]
    public void An_edit_that_leaves_the_zones_out_changes_objects_in_a_protected_area()
    {
        kiln.Denied = GameplayActions.Build | GameplayActions.Break;
        Assert.False(world.Place(PropsCatalogueTests.Chair, new(1, 2, 3), Quaternion.Identity, 0, Options(zones: false)).IsNone);
        Assert.Equal(PropRemoval.Removed, world.TryRemove(Chair, Options(zones: false), keepFilled: true));
        Assert.Equal(2, kiln.Writes.Count);
        Assert.All(kiln.Writes, o => Assert.Equal((BuildFlags.InBases, Player, true), (o.Flags, o.Actor, o.Journal)));
        Assert.True(kiln.Writes[1].KeepFilledContainers); // full containers stay all the same
    }

    [Fact]
    public void Beside_a_protected_area_only_a_placement_is_stopped()
    {
        kiln.BesideZone = true;
        Assert.False(world.MayChange(Player, new(1, 2, 3), removal: false).Ok);
        Assert.True(world.MayChange(Player, new(1, 2, 3), removal: true).Ok);
    }

    /// <summary>A spot beside a zone is outside it, so the answer has to say which zone it means.</summary>
    [Fact]
    public void The_refusal_names_the_zone_and_an_admin_can_still_pass_it()
    {
        kiln.BesideZone = true;
        var no = world.MayChange(Player, new(1, 2, 3), removal: false);
        Assert.Equal("The zone \"House\" doesn't allow changing objects. Try a spot farther away from it.", no.Text);
        Assert.Contains("\"House\"", no.TextIn("ko-kr"));
        Assert.True(no.OfZone);
        kiln.Denied = GameplayActions.Break;
        Assert.Equal(no.Text, world.MayChange(Player, new(1, 2, 3), removal: true).Text);
        kiln.Zone = new() { Name = " " };
        no = world.MayChange(Player, new(1, 2, 3), removal: false);
        Assert.Equal("This area doesn't allow changing objects. Try a spot outside it.", no.Text);
        Assert.True(no.OfZone);
        Assert.False(PropActionResult.Refused("The world isn't ready.").OfZone);
    }

    [Fact]
    public void An_area_that_only_forbids_breaking_stops_removals_and_not_placements()
    {
        kiln.Denied = GameplayActions.Break;
        Assert.True(world.MayChange(Player, new(1, 2, 3), removal: false).Ok);
        Assert.False(world.MayChange(Player, new(1, 2, 3), removal: true).Ok);
    }

    [Fact]
    public void Nothing_changes_while_the_protection_cant_be_read()
    {
        kiln.GameplayAvailable = false;
        Assert.Equal("Area protection isn't available right now.", world.MayChange(Player, new(1, 2, 3), true).TextIn("en"));
        Assert.Equal(PropRemoval.Failed, world.TryRemove(Chair, Options(), keepFilled: false));
        Assert.Empty(kiln.Writes);
    }

    [Theory]
    [InlineData(PropRemoveRefusal.None, PropRemoval.Removed)]
    [InlineData(PropRemoveRefusal.NotFound, PropRemoval.Failed)]
    [InlineData(PropRemoveRefusal.Canceled, PropRemoval.Failed)]
    [InlineData(PropRemoveRefusal.HoldsItems, PropRemoval.HoldsItems)]
    [InlineData(PropRemoveRefusal.ItemsUnreadable, PropRemoval.ItemsUnreadable)]
    public void Each_answer_to_a_removal_keeps_its_meaning(PropRemoveRefusal kilns, PropRemoval shapers)
    {
        kiln.Answer = kilns;
        Assert.Equal(shapers, world.TryRemove(Chair, Options(), keepFilled: true));
        Assert.Equal(shapers == PropRemoval.Removed, world.Remove(Chair, Options()));
    }

    [Fact]
    public void An_inventory_counts_as_empty_only_when_the_game_has_set_it_up()
    {
        Assert.Equal(0, world.ItemsInside(Chair)); // none at all
        kiln.Inventory = Contents(ready: true, 0);
        Assert.Equal(0, world.ItemsInside(Chair));
        kiln.Inventory = Contents(ready: true, 3);
        Assert.Equal(3, world.ItemsInside(Chair));
        kiln.Inventory = Contents(ready: false, 0);
        Assert.Null(world.ItemsInside(Chair));
        kiln.ItemsAvailable = false;
        Assert.Null(world.ItemsInside(Chair));
    }

    [Fact]
    public void Settings_tied_to_one_object_are_all_seen()
    {
        Assert.Equal(PropIdentityState.None, world.IdentityState(Chair));
        kiln.LootPolicy = kiln.AltarClass = kiln.Held = true;
        Assert.Equal(PropIdentityState.LootChest | PropIdentityState.AltarClass | PropIdentityState.NetworkHold, world.IdentityState(Chair));
    }

    [Fact]
    public void A_moved_object_is_remembered_for_its_undo()
    {
        var table = PropsFixture.Chair(new(11), new(4, 2, 3)) with { ItemId = 123 };
        kiln.Live[table.Entity] = table;
        Assert.Equal(PropRemoval.Removed, world.TryRemove(table.Entity, Options(), keepFilled: false));
        world.Moved(table, table with { Entity = new(12), Position = new(5, 2, 3) });
        host.Live[new(13)] = table with { Entity = new(13) };
        history.Reversed(BuildEditKind.Undo, "undo Move props", [new(13)], []);
        Assert.Equal([new EntityId(13)], host.Cleared);
    }

    [Fact]
    public void A_copy_that_its_own_edit_takes_away_again_isnt_remembered()
    {
        var table = PropsFixture.Chair(new(99), new(4, 2, 3)) with { ItemId = 123 };
        var edit = new BuildOptions
        {
            Actor = Player, Journal = true, Label = "Move props",
            Transaction = (BuildTransaction)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(BuildTransaction)),
        };
        kiln.Live[table.Entity] = table;
        world.Place(PropsCatalogueTests.Chair, table.Position, table.Rotation, table.ItemId, edit);
        Assert.True(world.Remove(table.Entity, edit)); // Kiln's undo step has neither
        kiln.Live[new(11)] = table with { Entity = new(11) };
        Assert.Equal(PropRemoval.Removed, world.TryRemove(new(11), Options(), keepFilled: false));
        world.Moved(table with { Entity = new(11) }, table with { Entity = new(12), Position = new(5, 2, 3) });
        host.Live[new(13)] = table with { Entity = new(13) };
        history.Reversed(BuildEditKind.Undo, "undo Move props", [new(13)], []);
        Assert.Equal([new EntityId(13)], host.Cleared);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void Only_a_removal_that_can_be_undone_is_remembered(bool journal, int remembered)
    {
        var chest = PropsFixture.Chair(new(11), new(4, 2, 3)) with { TemplateName = "LootChest_Test" };
        kiln.Live[chest.Entity] = chest;
        host.Rolled = () => true;
        Assert.Equal(PropRemoval.Removed, world.TryRemove(chest.Entity, Options(journal), keepFilled: false));
        host.Live[new(13)] = chest with { Entity = new(13) };
        history.Reversed(BuildEditKind.Undo, "undo Move props", [new(13)], []);
        Assert.Equal(remembered, host.Suppressed.Count);
    }

    [Fact]
    public void An_object_list_made_while_the_game_still_loads_isnt_kept()
    {
        kiln.Loaded = false;
        _ = world.Catalogue;
        _ = world.Catalogue;
        Assert.Equal(2, kiln.TemplateReads);
        kiln.Loaded = true;
        var whole = world.Catalogue;
        Assert.Same(whole, world.Catalogue);
        Assert.Equal(3, kiln.TemplateReads);
    }

    [Fact]
    public void A_loot_chests_roll_is_read_before_it_is_removed()
    {
        var chest = PropsFixture.Chair(new(11), new(4, 2, 3)) with { TemplateName = "LootChest_Test" };
        kiln.Live[chest.Entity] = chest;
        kiln.Rolls = true;
        Assert.True(world.LootWaiting(chest));
        Assert.False(world.LootWaiting(kiln.Live[Chair]));
        host.Rolled = () => kiln.Live.ContainsKey(chest.Entity);
        Assert.False(world.LootWaiting(chest));
        world.TryRemove(chest.Entity, Options(), keepFilled: false);
        host.Live[new(13)] = chest with { Entity = new(13) };
        history.Reversed(BuildEditKind.Undo, "undo Move props", [new(13)], []);
        Assert.Equal([new EntityId(13)], host.Suppressed);
    }

    [Fact]
    public void The_games_lists_are_read_once_until_they_change()
    {
        var first = world.Catalogue;
        Assert.Same(first, world.Catalogue);
        Assert.Equal(1, kiln.TemplateReads);
        kiln.Items = [.. kiln.Items];
        var second = world.Catalogue;
        Assert.NotSame(first, second);
        Assert.Equal(2, kiln.TemplateReads);
        world.Reset(); // the server stopped; another one in this process may have other objects
        Assert.NotSame(second, world.Catalogue);
    }

    [Fact]
    public void An_object_whose_attachment_cannot_be_read_is_unknown_and_the_log_says_so_once()
    {
        var logged = new List<string>();
        var kiln = new FakeKiln { Attached = e => e == new EntityId(1) ? new(7) : throw new InvalidCastException("not a number") };
        var world = new KilnPropWorld(() => [], kiln, log: logged.Add);
        Assert.Equal(new EntityId(7), world.AttachedTo(new(1)));
        Assert.Empty(logged);
        Assert.Null(world.AttachedTo(new(2)));
        Assert.Null(world.AttachedTo(new(3)));
        Assert.Contains("not a number", Assert.Single(logged));
        world.Reset(); // the next server in this process
        Assert.Null(world.AttachedTo(new(2)));
        Assert.Equal(2, logged.Count);
        kiln.Attached = _ => throw new KilnUnavailableException("kiln.world", "the world is closing"); // no fault of the game's build
        world.Reset();
        Assert.Null(world.AttachedTo(new(2)));
        Assert.Equal(2, logged.Count);
    }

    [Fact]
    public void An_object_the_game_has_not_attached_yet_is_unknown_not_attached_to_nothing()
    {
        var kiln = new FakeKiln { Fresh = { new(1) } };
        var world = new KilnPropWorld(() => [], kiln);
        Assert.True(world.Settling(new(1)));
        Assert.Null(world.AttachedTo(new(1)));
        kiln.Fresh.Clear();
        Assert.False(world.Settling(new(1)));
        Assert.Equal(EntityId.None, world.AttachedTo(new(1)));
    }

    [Fact]
    public void Every_operation_of_a_server_shares_one_object_list()
    {
        var services = new ShaperServices(new FakeWorld(), new FakeGuard(), new FakeLocator(), () => new ShaperServerSettings(), new OperationRegistry());
        var property = typeof(PropEditOperation).GetProperty("Props", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        Assert.Same(KilnPropWorld.For(services), property.GetValue(new MovePropsOperation(services)));
        Assert.Same(KilnPropWorld.For(services), property.GetValue(new DeletePropsOperation(services)));
    }

    private static InventoryContents Contents(bool ready, int used) => new(Chair, ready, 0, 8, 8, [],
        Enumerable.Range(0, used).Select(_ => new InventorySlot(default, new ItemId(5), 1, EntityId.None, 0, null, default, 0, false, false, false, 0)).ToArray());

    private sealed class HistoryHost : IPropHistoryHost
    {
        public readonly Dictionary<EntityId, PlacedProp> Live = [];
        public readonly List<EntityId> Cleared = [], Suppressed = [];
        public Func<bool> Rolled = () => false;
        public PlacedProp? Get(EntityId entity) => Live.GetValueOrDefault(entity);
        public bool LootRolled(EntityId entity) => Rolled();
        public Task<bool> ClearItem(EntityId entity) { Cleared.Add(entity); return Task.FromResult(true); }
        public Task<bool> SuppressLoot(EntityId entity) { Suppressed.Add(entity); return Task.FromResult(true); }
        public bool RemoveUnchangedEmptyProp(EntityId entity) => false;
    }

    [Fact]
    public void The_list_of_objects_is_there_before_the_first_player_needs_it()
    {
        var items = kiln.Items;
        kiln.Items = [];
        Assert.False(world.Prepare());
        Assert.Equal(0, kiln.TemplateReads); // the game hasn't loaded its items yet
        kiln.Items = items;
        kiln.Loaded = false;
        Assert.True(world.Prepare());
        Assert.True(world.Prepare());
        Assert.Equal(2, kiln.TemplateReads); // nor all of its objects
        kiln.Loaded = true;
        Assert.True(world.Prepare());
        for (int i = 0; i < 3; i++) Assert.False(world.Prepare());
        Assert.NotNull(world.Catalogue.ResolveObject(PropsCatalogueTests.ChairId));
        Assert.Equal(3, kiln.TemplateReads);
        world.Reset();
        Assert.True(world.Prepare());
        Assert.Equal(4, kiln.TemplateReads);
    }

    [Fact]
    public void A_list_that_can_not_be_made_does_not_fault_the_tick()
    {
        // Kiln stops calling a mod whose tick handler throws again and again.
        kiln.TemplatesFail = new BuildException("the voxel world is not running yet");
        Assert.True(world.Prepare());
        Assert.Throws<BuildException>(() => world.Catalogue);
        kiln.TemplatesFail = null;
        Assert.True(world.Prepare());
        Assert.False(world.Prepare());
    }

    [Fact]
    public void A_kind_s_shapes_are_read_once_and_only_when_the_game_s_data_is_there()
    {
        kiln.DataReady = false;
        Assert.Null(world.BodyOf(PropsCatalogueTests.ChairId));
        Assert.Equal(0, kiln.ShapeReads);
        kiln.DataReady = true;
        Assert.NotNull(world.BodyOf(PropsCatalogueTests.ChairId));
        Assert.NotNull(world.BodyOf(PropsCatalogueTests.ChairId));
        Assert.Null(world.BodyOf(new("00000000-0000-4000-8000-000000000099"))); // no shapes: Kiln throws
        Assert.Null(world.BodyOf(new("00000000-0000-4000-8000-000000000099")));
        Assert.Equal(2, kiln.ShapeReads);
        world.Reset();
        Assert.NotNull(world.BodyOf(PropsCatalogueTests.ChairId));
        Assert.Equal(3, kiln.ShapeReads);
    }

    /// <summary>A size the game had no room for would be refused when it is placed: it isn't offered, the others are, and the log says it
    /// once.</summary>
    [Fact]
    public void A_piece_the_game_didn_t_take_is_not_offered_and_told_once()
    {
        InvisiblePiece full = InvisiblePieces.Of(32, 32)!, fine = InvisiblePieces.Of(4, 3)!;
        var told = new List<string>();
        var offering = new KilnPropWorld(() => [], kiln, history, told.Add);
        try
        {
            Assert.Null(offering.Catalogue.ResolveObject(fine.Id)); // not defined: as without them
            InvisiblePieces.DefineOverride = _ => { };
            InvisiblePieces.Define(_ => { });
            kiln.Definitions = [new(GameDataSection.Templates, full.Id, 0, full.Name, "", "error", "KilnShaper", null, false, "the table is full", [], "{}")];
            offering.Reset();
            told.Clear();
            for (int i = 0; i < 2; i++)
            {
                Assert.NotNull(offering.Catalogue.ResolveObject(fine.Id));
                Assert.Null(offering.Catalogue.ResolveObject(full.Id));
            }
            string line = Assert.Single(told, l => l.Contains("invisible", StringComparison.Ordinal));
            Assert.Contains("1 of the 110", line);
            Assert.Contains("the table is full", line);
        }
        finally { InvisiblePieces.Forget(); }
    }

    private sealed class FakeKiln : IPropKiln
    {
        public IReadOnlyList<GameDataDefinition> Definitions { get; set; } = [];
        public bool DataReady { get; set; } = true;
        public int ShapeReads;
        public System.Text.Json.Nodes.JsonNode? Shapes(Guid template)
        {
            ShapeReads++;
            if (template != PropsCatalogueTests.ChairId) throw new KeyNotFoundException("no component ColliderResourceComponent");
            return System.Text.Json.Nodes.JsonNode.Parse("""
                {"path":"ColliderResourceComponent","value":{"colliders":[{"dataArray":[{"$type":"SphereColliderData","flags":{"isA":["Solid"]},
                "offset":{"x":0,"y":0,"z":0},"orientation":{"x":0,"y":0,"z":0,"w":1},"shape":0.5}]}]}}
                """);
        }
        public readonly Dictionary<EntityId, PlacedProp> Live = [];
        public readonly List<BuildOptions> Writes = [];
        public uint PlacedItem;
        public PropRemoveRefusal Answer = PropRemoveRefusal.None;
        public GameplayActions Denied;
        public InventoryContents? Inventory;
        public bool LootPolicy, AltarClass, Held, Rolls;
        public int TemplateReads;
        public Exception? TemplatesFail;
        public bool Loaded = true;
        public bool BuildAvailable => true;
        public PlacedProp? Prop(EntityId entity) => Live.GetValueOrDefault(entity);
        public IReadOnlyList<PlacedProp> Props(CellBox box) => Live.Values.ToArray();
        public IReadOnlyList<PlacedProp> Props(WorldPosition min, WorldPosition max) =>
            Live.Values.Where(p => new WorldAabb(min, max).Contains(p.Position)).ToArray();
        public bool FindsModels => false;
        public IReadOnlyList<Kiln.PropGeometry> Overlapping(WorldPosition min, WorldPosition max) => throw new BuildException("no models here");
        public bool FindsBodies { get; set; } = true;
        public int Searches;
        public Func<WorldAabb, bool> IsLoaded = _ => true;
        public HashSet<EntityId> Unknown { get; } = [];
        /// <summary>Every object is a metre wide and stands on its position.</summary>
        public PropOverlap Bodies(WorldPosition min, WorldPosition max)
        {
            Searches++;
            var box = new WorldAabb(min, max);
            var hits = Live.Values.Where(p => !Unknown.Contains(p.Entity)).Select(p => new Kiln.PropGeometry(p, null, null, "")
            {
                Collider = new WorldAabb(new(p.Position.X - .5, p.Position.Y, p.Position.Z - .5), new(p.Position.X + .5, p.Position.Y + 1, p.Position.Z + .5)),
            }).Where(g => g.Collider!.Intersects(box)).ToArray();
            string why = Unknown.Count > 0 ? "some props' collider extents are unknown" : IsLoaded(box) ? "" : "a streaming cell of the box is not loaded";
            return new(hits, Complete: why.Length == 0, why) { Scanned = Live.Count, Undecided = Unknown.Count };
        }
        public bool ScaleAvailable => true;
        public EntityId Place(Guid template, WorldPosition position, Quaternion rotation, uint usedItem, BuildOptions options)
        {
            Writes.Add(options);
            PlacedItem = usedItem;
            return new(99);
        }
        public PropRemoveRefusal Remove(EntityId entity, BuildOptions options)
        {
            Writes.Add(options);
            if (Answer == PropRemoveRefusal.None && Live.Count > 1) Live.Remove(entity);
            return Answer;
        }
        public Func<EntityId, EntityId> Attached = _ => EntityId.None;
        public EntityId AttachedTo(EntityId entity) => Attached(entity);
        public HashSet<EntityId> Fresh { get; } = [];
        public bool Settling(EntityId entity) => Fresh.Contains(entity);
        public bool ItemsAvailable { get; set; } = true;
        public InventoryContents? Contents(EntityId entity) => Inventory;
        public bool LootChestsAvailable => true;
        public bool HasLootPolicy(EntityId entity) => LootPolicy;
        public bool HasAltarClass(EntityId entity) => AltarClass;
        public bool HoldsAvailable => true;
        public bool IsHeld(EntityId entity) => Held;
        public bool GameplayAvailable { get; set; } = true;
        public ProtectionZone? Zone = new() { Name = "House" };
        ProtectionZone? IPropKiln.Denied(EntityId player, WorldPosition position, GameplayActions actions) => (actions & Denied) != 0 ? Zone : null;
        public bool BesideZone;
        public ProtectionZone? PlacingDenied(EntityId player, WorldPosition position) => BesideZone || (GameplayActions.Build & Denied) != 0 ? Zone : null;
        public bool RollsLoot(EntityId entity) => Rolls;
        public bool TemplatesAvailable => true;
        public IReadOnlyList<TemplateInfo> Templates
        {
            get { TemplateReads++; if (TemplatesFail is { } e) throw e; return [new TemplateInfo(PropsCatalogueTests.ChairId, "Prop_Chair", "Chair", TemplateKind.Prop, true, Loaded)]; }
        }
        public IReadOnlyList<ItemInfo> Items { get; set; } = [new ItemInfo(new(5), "Chair", "Chair", 1, default, default, false, 0, 0, 0, 0, Guid.Empty)];
        public Guid? TemplateOf(uint item) => PropsCatalogueTests.ChairId;
    }
}
