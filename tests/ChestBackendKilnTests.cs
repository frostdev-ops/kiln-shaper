using System.Numerics;
using Kiln;
using KilnShaper.Chests;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>KILN-5: what Shaper decides around each Kiln call on a loot chest: which chest an aim means, what a change's undo
/// step gets, what is refused, and which choices the tab offers. PERF-15: how often the game's lists are read for that.</summary>
public sealed class ChestBackendKilnTests
{
    private static readonly EntityId Chest = new(42);
    private readonly FakeKiln kiln = new();
    private readonly ShaperServerSettings settings = new();
    private readonly KilnChestBackend backend;

    public ChestBackendKilnTests()
    {
        backend = new KilnChestBackend(() => settings, kiln);
        kiln.Live[Chest] = Placed(Chest, new(10, 2, 3));
    }

    private static PlacedProp Placed(EntityId id, WorldPosition at) =>
        new(id, FakeKiln.ChestId, "Prop_Storage_Chest", at, Quaternion.Identity, Vector3.One, 0, TemplateKind.Prop, PropFlags.Placed);

    [Fact]
    public async Task Pages_and_searches_read_the_games_lists_once()
    {
        var op = new ChestCatalogOperation(backend);
        var f = new PropsFixture();
        foreach (var (kind, search) in new[] { ("looks", ""), ("items", ""), ("items", "iron"), ("loot", "") })
            Assert.True((await op.RunAsync(f.Context("chest-catalog", new ShaperArgs().Set("kind", kind).Set("search", search)))).Ok);
        Assert.Equal(1, kiln.TemplateReads);

        kiln.Items = [.. kiln.Items]; // a mod changed the items: Kiln hands out another list
        _ = backend.Catalog;
        Assert.Equal(2, kiln.TemplateReads);
        settings.UnsafeProps = ["Prop_Storage_Chest"];
        Assert.DoesNotContain(backend.Catalog.Looks, l => l.Id == FakeKiln.ChestId.ToString("D"));
        Assert.Equal(3, kiln.TemplateReads);
        backend.Reset(); // the server stopped; another one in this process may have other objects
        _ = backend.Catalog;
        Assert.Equal(4, kiln.TemplateReads);
    }

    [Fact]
    public void Choices_made_while_the_world_is_still_loading_are_not_kept()
    {
        kiln.TemplatesAvailable = false;
        Assert.Empty(backend.Catalog.Looks);
        kiln.TemplatesAvailable = true;
        Assert.NotEmpty(backend.Catalog.Looks);
    }

    [Fact]
    public void Another_mods_loot_table_shows_as_soon_as_it_is_there()
    {
        Assert.DoesNotContain(backend.Catalog.Loot, l => l.Table is not null);
        kiln.Tables.Add(("treasure:cave", "Cave"));
        Assert.Equal("treasure:cave", Assert.Single(backend.Catalog.Loot, l => l.Table is not null).Id);
    }

    [Fact]
    public void Looks_are_chests_the_game_keeps_and_presets_come_from_its_items()
    {
        var catalog = backend.Catalog;
        var look = Assert.Single(catalog.Looks);
        Assert.Equal((FakeKiln.ChestId.ToString("D"), new ItemId(7)), (look.Id, look.Icon));
        Assert.Equal(["supplies", "weapons"], catalog.Loot.Select(l => l.Id));
        Assert.DoesNotContain(catalog.Loot.SelectMany(l => l.Entries!), e => e.Item == new ItemId(9)); // a blueprint
        Assert.Equal(kiln.Items.Count, catalog.Items.Count);
    }

    [Fact]
    public void A_change_joins_the_undo_step_it_is_given()
    {
        var step = new BuildOptions { Label = "Change loot chest" };
        Assert.True(backend.Set(Chest, new() { Table = "a:b" }, step).Ok);
        Assert.True(backend.Clear(Chest, step).Ok);
        Assert.Equal([("set", step), ("clear", step)], kiln.Changes);
        kiln.Changes.Clear();
        backend.Set(Chest, new() { Table = "a:b" });
        backend.Clear(Chest);
        Assert.Equal([("set", null), ("clear", null)], kiln.Changes);
    }

    [Fact]
    public void Kilns_answer_to_a_change_is_passed_on()
    {
        kiln.Answer = LootChestStatus.Busy;
        Assert.Equal(LootChestStatus.Busy, backend.Set(Chest, new() { Table = "a:b" }, new()).Status);
        Assert.Equal(LootChestStatus.Busy, backend.Clear(Chest, new()).Status);
    }

    [Fact]
    public void Nothing_is_changed_while_loot_chests_or_locks_are_off()
    {
        kiln.LocksAvailable = false;
        Assert.Throws<KilnUnavailableException>(() => backend.Set(Chest, new() { Table = "a:b", Lock = new() { Item = new(5) } }));
        kiln.LootAvailable = false;
        Assert.False(backend.Available);
        Assert.Throws<KilnUnavailableException>(() => backend.Set(Chest, new() { Table = "a:b" }));
        Assert.Throws<KilnUnavailableException>(() => backend.Clear(Chest));
        Assert.Null(backend.Get(Chest));
        Assert.Empty(backend.All);
        kiln.BuildAvailable = false;
        Assert.Throws<KilnUnavailableException>(() => backend.Place(new("a", "A", default, "a"), default, new()));
        Assert.False(backend.Remove(Chest, new()));
        Assert.Empty(kiln.Changes);
    }

    [Fact]
    public void An_aim_between_two_chests_means_neither()
    {
        kiln.Live[new(43)] = Placed(new(43), new(11, 2, 3));
        Assert.Equal(Chest, backend.ResolveAim(new(10.1, 2, 3))!.Chest);
        Assert.Null(backend.ResolveAim(new(10.45, 2, 3)));
        Assert.Null(backend.ResolveAim(new(20, 2, 3)));
    }

    [Fact]
    public void Only_an_object_with_an_inventory_of_its_own_is_a_chest()
    {
        kiln.Inventories[Chest] = null;
        Assert.Null(backend.Find(Chest));
        Assert.Null(backend.ResolveAim(new(10, 2, 3)));
        kiln.Inventories.Clear();
        kiln.Family = "Animal";
        Assert.Null(backend.Find(Chest));
        Assert.Null(backend.Find(EntityId.None));
    }

    [Fact]
    public void A_placed_chest_gives_nothing_back_when_taken_apart()
    {
        backend.Place(backend.Catalog.Looks[0], new(1, 2, 3), new());
        Assert.Equal(uint.MaxValue, kiln.PlacedItem);
    }

    [Fact]
    public void Every_chest_operation_of_a_server_shares_one_list_of_choices()
    {
        var services = new ShaperServices(new FakeWorld(), new FakeGuard(), new FakeLocator(), () => settings, new OperationRegistry());
        var property = typeof(ChestOperationBase).GetProperty("Backend", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        Assert.Same(property.GetValue(new ChestOperation(services)), property.GetValue(new ChestCatalogOperation(services)));
    }

    private sealed class FakeKiln : IChestKiln
    {
        public static readonly Guid ChestId = Guid.Parse("6a1f7a3e-2d6b-4c55-9d8e-0b5a1c2d3e4f");
        public readonly Dictionary<EntityId, PlacedProp> Live = [];
        public readonly Dictionary<EntityId, InventoryContents?> Inventories = [];
        public readonly List<(string What, BuildOptions? History)> Changes = [];
        public readonly List<(string, string)> Tables = [];
        public LootChestStatus Answer = LootChestStatus.Ok;
        public string Family = "Container";
        public int TemplateReads;
        public uint PlacedItem;
        public bool LootAvailable { get; set; } = true;
        public bool LocksAvailable { get; set; } = true;
        public bool BuildAvailable { get; set; } = true;
        public bool ItemsAvailable => true;
        public bool TemplatesAvailable { get; set; } = true;
        public IReadOnlyList<ItemInfo> Items { get; set; } =
        [
            Item(7, "Storage_Chest", ItemCategory.BuildTools, false), Item(8, "Iron_Bar", ItemCategory.Materials, false),
            Item(9, "Iron_Plan", ItemCategory.Materials, false, flags: 8), Item(10, "Iron_Sword", ItemCategory.Weapons, true),
        ];
        private static ItemInfo Item(uint id, string name, ItemCategory category, bool gear, uint flags = 0) =>
            new(new(id), name, name.Replace('_', ' '), 1, category, default, gear, 0, 0, 0, flags, Guid.Empty);
        public IReadOnlyList<TemplateInfo> Templates
        {
            get
            {
                TemplateReads++;
                return
                [
                    new(ChestId, "Prop_Storage_Chest", "Chest", TemplateKind.Prop, true, true),
                    new(Guid.NewGuid(), "Prop_Chair", "Chair", TemplateKind.Prop, true, true),
                    new(Guid.NewGuid(), "Prop_Storage_NotLoaded", "Chest", TemplateKind.Prop, true, false),
                    new(Guid.NewGuid(), "Prop_Storage_Gone", "Chest", TemplateKind.Prop, true, true, NeverSaved: true),
                    new(Guid.NewGuid(), "Prop_Storage_Short", "Chest", TemplateKind.Prop, true, true, Expires: true),
                ];
            }
        }
        public Guid? TemplateOf(ItemId item) => item.Value == 7 ? ChestId : null;
        public IEnumerable<(string Id, string DisplayName)> LootTables => Tables;
        public PlacedProp? Prop(EntityId entity) => Live.GetValueOrDefault(entity);
        public IReadOnlyList<PlacedProp> PropsBetween(WorldPosition min, WorldPosition max) => Live.Values.ToArray();
        public InventoryContents? Contents(EntityId entity) => Inventories.TryGetValue(entity, out var own) ? own : new(entity, true, 0, 1, 1, [], []);
        public string FamilyOf(Guid template) => Family;
        public ChestLoot? Loot(EntityId chest) => new(chest, new() { Table = "a:b" }, true, false, 0);
        public IReadOnlyList<ChestLoot> AllLoot => Live.Keys.Select(id => Loot(id)!).ToArray();
        private LootChestStatus Did(string what, BuildOptions? history) { Changes.Add((what, history)); return Answer; }
        public LootChestStatus Set(EntityId chest, LootChestPolicy policy) => Did("set", null);
        public LootChestStatus Set(EntityId chest, LootChestPolicy policy, BuildOptions history) => Did("set", history);
        public LootChestStatus Clear(EntityId chest) => Did("clear", null);
        public LootChestStatus Clear(EntityId chest, BuildOptions history) => Did("clear", history);
        public EntityId Place(string template, WorldPosition at, uint usedItem, BuildOptions options) { PlacedItem = usedItem; return new(99); }
        public bool Remove(EntityId chest, BuildOptions options) => Live.Remove(chest);
    }
}
