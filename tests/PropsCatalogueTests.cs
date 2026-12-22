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
