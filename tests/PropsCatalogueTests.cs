using Kiln;
using KilnShaper.Props;
using Xunit;

namespace KilnShaper.Tests;

public sealed class PropsCatalogueTests
{
    internal static readonly Guid ChairId = Guid.Parse("17f66a73-78de-424c-a838-cf3b1db5ee3d");
    internal static PropTemplate Chair => new(ChairId, "Prop_Chair", "Wooden chair", "Furniture", 123);

    [Fact]
    public void Shipped_unsafe_rules_cannot_be_removed_by_admin_configuration()
    {
        var cat = new PropCatalogue([Chair, new(Guid.NewGuid(), "Prop_FlameAltar", "Flame Altar", "Other")], () => []);
        Assert.Single(cat.Search());
        Assert.Null(cat.Resolve("Prop_FlameAltar"));
    }

    [Fact]
    public void Admin_blocks_both_names_and_ids_case_insensitively_on_every_lookup()
    {
        List<string> blocked = [];
        var cat = new PropCatalogue([Chair], () => blocked);
        Assert.NotNull(cat.Resolve(ChairId.ToString()));
        blocked.Add("prop_chair");
        Assert.Empty(cat.Search());
        Assert.Null(cat.Resolve(ChairId.ToString()));
        blocked.Clear();
        blocked.Add(ChairId.ToString("B").ToUpperInvariant());
        Assert.Null(cat.Resolve("Prop_Chair"));
    }

    /// <summary>What can be copied can be picked from the list too, but for loot and what the game's makers left behind.</summary>
    [Fact]
    public void The_list_offers_every_object_that_can_be_copied_but_not_loot_or_leftovers()
    {
        static PropTemplate T(string name, string shown = "") => new(Guid.NewGuid(), name, shown.Length > 0 ? shown : name, "Other");
        var wheel = T("Animated_Watermill_03_absolutely_huge", "Animated Watermill 03 Absolutely Huge");
        var tree = T("Scatter_Loot_Grassland_Above_Tree_02_a", "Tree 02 a");
        PropTemplate[] hidden = [T("LootPickup_Material_Wood"), T("LootChest_Random_Wood_T1"), T("T1_Forge_DEPRECATED"),
            T("Base_LootPickup_RandomLoot_Generic"), T("DLCDelivery_Container_Reward"),
            T("Props_Wall_DoNotPlace"), T("test_box"), T("Buildings_Roof_unused_02"),
            T("Loot_Node_Well_Core_Object_SkillPointPlant_01_grassland"), T("Prop_Door_Huge_HASBUGS"), new(Guid.Empty, "Props_Nameless", "Nameless", "Other")];
        List<string> blocked = [];
        var cat = new PropCatalogue([Chair], () => blocked) { AreaTemplates = [tree, Chair, wheel, .. hidden] };

        Assert.Equal([wheel, tree, Chair], cat.Search()); // by the name shown, the chair once
        Assert.Equal(wheel, Assert.Single(cat.Pictures("watermill", null, "en")));
        Assert.Equal(wheel, cat.Resolve("animated_watermill_03_absolutely_huge"));
        foreach (var t in hidden) Assert.Null(cat.Resolve(t.Name));
        Assert.NotNull(cat.ResolveObject(hidden[0].Id)); // copying them works as before
        blocked.Add("Animated_Watermill_03_absolutely_huge");
        Assert.Empty(cat.Pictures("watermill", null, "en"));
    }

    [Fact]
    public void The_categories_follow_what_the_server_lets_players_place()
    {
        List<string> blocked = [];
        var cat = new PropCatalogue([Chair, new(Guid.NewGuid(), "Prop_Lamp", "Lamp", "Lights")], () => blocked);
        Assert.Equal(["Furniture", "Lights"], cat.Categories);
        blocked.Add("Prop_Lamp");
        Assert.Equal(["Furniture"], cat.Categories);
        blocked.Clear();
        Assert.Equal(["Furniture", "Lights"], cat.Categories);
        Assert.Equal(2, cat.Search().Count);
    }

    [Fact]
    public void Search_and_category_filter_work_without_template_text_entry()
    {
        var cat = new PropCatalogue([Chair, new(Guid.NewGuid(), "Prop_Rock", "Round rock", "Nature")], () => []);
        Assert.Equal(ChairId, Assert.Single(cat.Search("WOOD", "Furniture")).Id);
        Assert.Empty(cat.Search("WOOD", "Nature"));
        Assert.Contains("Furniture", cat.Categories);
    }

    [Fact]
    public void Expiring_or_never_saved_templates_and_creatures_are_not_props()
    {
        var templates = new[] {
            new TemplateInfo(ChairId, "Prop_Chair", "Chair", TemplateKind.Prop, true, true),
            new TemplateInfo(Guid.NewGuid(), "Enemy_Wolf", "Wolf", TemplateKind.Creature, true, true),
            new TemplateInfo(Guid.NewGuid(), "Prop_Effect", "Effect", TemplateKind.Prop, true, true, false, true),
            new TemplateInfo(Guid.NewGuid(), "Prop_Temp", "Temporary", TemplateKind.Prop, true, true, true),
            new TemplateInfo(Guid.NewGuid(), "Collider_OpenWorld_Blocking_Mini", "Small invisible wall", TemplateKind.Other, true, true),
        };
        var cat = PropCatalogue.FromTemplates(templates, () => []);
        Assert.Equal(2, cat.Search().Count);
        Assert.NotNull(cat.Resolve("Collider_OpenWorld_Blocking_Mini"));
    }
}
