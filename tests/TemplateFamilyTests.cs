using Kiln;
using KilnShaper.Props;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>s8-1218 item 4 (main, 12-04: option c): Kiln 32.18's <c>TemplateInfo.Family</c> drops clearly non-world-object
/// families (None, Water, Animal, Npc, Npc_Townsfolk, Altar, Teleporter, Tombstone) from the 1.1.0 name list, and drops
/// living/system families (<see cref="PropCatalogue.NeverObjectFamilies"/>: Animal, Npc, Npc_Townsfolk, Altar, Teleporter,
/// Tombstone) even when a template is placed by an item (so placed farm animals and pets stay out). Family never adds a
/// template; "" (unknown) drops nothing from the name list. Kind-Prop templates, invisible walls and legitimate item-placed
/// props with None or Water families stay taken (player-built doors are Switch-family Prop_*; wells and water spouts are
/// Water-family).</summary>
public sealed class TemplateFamilyTests
{
    private static Guid Id(int n) => new($"00000000-0000-4000-8000-{n:D12}");

    private static TemplateInfo T(int n, string name, TemplateKind kind = TemplateKind.Other, bool? neverSaved = false) =>
        new(Id(n), name, "", kind, true, true, neverSaved, false);

    public static TheoryData<string, string, TemplateKind, bool> Outcomes => new()
    {
        // on the name list, a world-object family: taken
        { "Scatter_Loot_Grassland_Above_Tree_02_a", "Prop", TemplateKind.Other, true },
        { "T1_Forge_Factory", "Factory", TemplateKind.Other, true },
        { "LootChest_Random_Wood_T1", "Container", TemplateKind.Other, true },
        { "Scatter_Loot_Greenhillzone_Tomato_01_d", "Plant", TemplateKind.Other, true },
        { "LootPickup_Material_Wood_Bush_T1", "LootPickup", TemplateKind.Pickup, true },
        { "Scatter_Loot_harvest_base_donotplace", "Switch", TemplateKind.Other, true },      // Switch isn't dropped
        // on the name list, a family that isn't a world object: dropped (68 in the 12-04 dump, all None)
        { "LootPickup_Gravity_AmmoniakGland", "None", TemplateKind.Pickup, false },
        { "Craftingstation_Campfire_Cooking_Resting", "None", TemplateKind.Other, false },
        { "Props_Water_Fountain_Source_01", "Water", TemplateKind.Other, false },            // water stays (Kiln.Water's)
        { "Loot_Animal_Carcass_Wolf", "Animal", TemplateKind.Other, false },
        { "Props_Townsfolk_Bench_Npc", "Npc_Townsfolk", TemplateKind.Other, false },
        { "Props_Altar_Flame_Small", "Altar", TemplateKind.Other, false },
        { "Buildings_Teleporter_Tower", "Teleporter", TemplateKind.Other, false },
        { "Props_Tombstone_Player", "Tombstone", TemplateKind.Other, false },
        // Family never adds
        { "Base_Sign_Writable_Wall", "Sign", TemplateKind.Other, false },
        { "LoreText_coldHeights_Ministory_22", "Prop", TemplateKind.Other, false },
        { "Water_Source_Lake_01", "Water", TemplateKind.Other, false },
        // kind Prop: taken unless its family is in NeverObjectFamilies
        { "Prop_Door_Wood_01", "Switch", TemplateKind.Prop, true },
        { "Prop_Logic_Puzzle_Lever_01", "Switch", TemplateKind.Prop, true },
        { "Prop_NPC_Water_Well_a", "Water", TemplateKind.Prop, true },
        { "Prop_Chair", "None", TemplateKind.Prop, true },
        { "Prop_Custom_Pet", "Animal", TemplateKind.Prop, false },
        { "Prop_Custom_Crafter", "Npc", TemplateKind.Prop, false },
        { "Prop_Custom_Villager", "Npc_Townsfolk", TemplateKind.Prop, false },
        { "Prop_Custom_Altar", "Altar", TemplateKind.Prop, false },
        { "Prop_Custom_Teleporter", "Teleporter", TemplateKind.Prop, false },
        { "Prop_Custom_Tombstone", "Tombstone", TemplateKind.Prop, false },
        // an invisible wall: as in 1.1.0
        { "Collider_OpenWorld_Blocking_Box", "None", TemplateKind.Other, true },
        // no family known: the name list alone
        { "Craftingstation_Alchemist", "", TemplateKind.Other, true },
        { "Zone_Fog", "", TemplateKind.Other, false },
        // never creatures or people
        { "Enemy_Wildlife_Bunny_SM", "Animal", TemplateKind.Creature, false },
        { "Townsfolk_Blacksmith", "Npc_Townsfolk", TemplateKind.Npc, false },
    };

    [Theory]
    [MemberData(nameof(Outcomes))]
    public void Family_decides_where_Kiln_knows_it_and_the_name_list_where_it_doesnt(string name, string family, TemplateKind kind, bool taken)
    {
        var t = T(1, name, kind);
        var set = PropCatalogue.AreaTemplatesOf([t], new HashSet<Guid>(), _ => family);
        Assert.Equal(taken, set.Any());
    }

    [Fact]
    public void A_template_the_game_never_saves_stays_out_whatever_its_family()
    {
        var set = PropCatalogue.AreaTemplatesOf([T(1, "Scatter_Loot_Tree", neverSaved: true)], new HashSet<Guid>(), _ => "Prop");
        Assert.Empty(set);
    }

    [Fact]
    public void Without_families_the_rule_is_1_1_0s()
    {
        var templates = new[] { T(1, "LootPickup_Gravity_AmmoniakGland", TemplateKind.Pickup), T(2, "Base_Sign_Writable_Wall"), T(3, "Water_Source_Lake_01") };
        var set = PropCatalogue.AreaTemplatesOf(templates, new HashSet<Guid>()).Select(t => t.Name);
        Assert.Equal(["LootPickup_Gravity_AmmoniakGland"], set);
    }

    [Fact]
    public void A_template_an_item_places_is_taken_for_none_and_water_families_but_not_never_object_families()
    {
        Assert.Single(PropCatalogue.AreaTemplatesOf([T(1, "Some_Item_Placed_Thing")], new HashSet<Guid> { Id(1) }, _ => "None"));
        Assert.Single(PropCatalogue.AreaTemplatesOf([T(2, "WaterDispenser_1024_PLAYER")], new HashSet<Guid> { Id(2) }, _ => "Water"));
        Assert.Empty(PropCatalogue.AreaTemplatesOf([T(3, "PLACEMENT_HELPER_T1_Animal_Farm_Goat")], new HashSet<Guid> { Id(3) }, _ => "Animal"));
    }

    [Fact]
    public void The_dropped_families_are_these_and_not_switch()
    {
        Assert.Equal(["Altar", "Animal", "None", "Npc", "Npc_Townsfolk", "Teleporter", "Tombstone", "Water"],
            PropCatalogue.NotWorldObjectFamilies.Order(StringComparer.Ordinal));
        Assert.Equal(["Altar", "Animal", "Npc", "Npc_Townsfolk", "Teleporter", "Tombstone"],
            PropCatalogue.NeverObjectFamilies.Order(StringComparer.Ordinal));
        Assert.DoesNotContain("Switch", PropCatalogue.NotWorldObjectFamilies);
        Assert.True(PropCatalogue.IsWorldObject("Scatter_Loot_Tree", ""));
        Assert.False(PropCatalogue.IsWorldObject("Scatter_Loot_Tree", "none")); // Kiln's names, any case
    }
}
