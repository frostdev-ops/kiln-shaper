using System.Numerics;
using Kiln;
using KilnShaper.Core.Clipboard;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Regression tests for placed farm animals and pets (<c>PLACEMENT_HELPER_*</c>): Kiln's <c>Build.Props(All)</c>
/// on older Kiln versions returns them with <c>TemplateKind.Other</c> and <c>PropFlags.Placed</c>, and their items report
/// them via <c>Build.TemplateOf</c>. Shaper must exclude them from area edits (<c>//set air</c>, Clear, cut, move, copy,
/// clearcube) and Props tools both when <c>TemplateInfo.Family</c> is known and when it is empty/unknown, while keeping
/// legitimate item-placed props working.</summary>
public sealed class PlacedAnimalsTests
{
    private static readonly Guid GoatId = Guid.Parse("39128716-8fed-4286-938f-bd2c557e4f4d");
    private static readonly Guid CatDarkId = Guid.Parse("9b6a3a65-f16a-4afc-8172-981f12fc064e");
    private static readonly Guid DogBrightId = Guid.Parse("c0a63232-1bbc-4951-aa0d-2bbb62b1625b");
    private static readonly Guid PigletId = Guid.Parse("01dd7e25-a317-494c-9d7b-0a90194b241c");
    private static readonly Guid YakDeprecatedId = Guid.Parse("b047f8b4-7970-4e49-bf8f-636bf13eb0d5");
    private static readonly Guid DogBedId = Guid.Parse("70000000-0000-4000-8000-000000000001");
    private static readonly Guid PigletBedId = Guid.Parse("70000000-0000-4000-8000-000000000003");
    private static readonly Guid PlayerBedId = Guid.Parse("70000000-0000-4000-8000-000000000004");
    private static readonly Guid WaterSpoutId = Guid.Parse("7f5fa716-fc26-451d-bf11-e90076a8981f");
    private static readonly Guid WaterWellId = Guid.Parse("cbd70472-d670-4337-bb5a-0ee18e120dd6");
    private static readonly Guid ForgeId = Guid.Parse("1c79823a-344e-48ff-9335-36fdcbf42596");
    private static readonly Guid WorkbenchId = Guid.Parse("70000000-0000-4000-8000-000000000005");
    private static readonly Guid SignId = Guid.Parse("0faa19b6-4b26-4d28-976d-6be4de75e373");
    private static readonly Guid CustomPetId = Guid.Parse("70000000-0000-4000-8000-000000000002");
    private static readonly Guid BabyGoatId = Guid.Parse("70000000-0000-4000-8000-000000000006");
    private static readonly Guid WorkshopNpcId = Guid.Parse("70000000-0000-4000-8000-000000000007");

    private static TemplateInfo T(Guid id, string name, TemplateKind kind = TemplateKind.Other, string display = "") =>
        new(id, name, display, kind, true, true, false, false);

    public static TheoryData<string> RealAnimalPlacementHelpers => new()
    {
        "PLACEMENT_HELPER_T1_Animal_Farm_Goat",
        "PLACEMENT_HELPER_T2_Animal_Farm_Bunny",
        "PLACEMENT_HELPER_T2_Animal_Farm_Catdeer",
        "PLACEMENT_HELPER_T3_Animal_Farm_Turkey",
        "PLACEMENT_HELPER_T4_Animal_Farm_Bird_Desert_AG2",
        "PLACEMENT_HELPER_T4_Animal_Farm_Sanddigger",
        "PLACEMENT_HELPER_T5_Animal_Farm_Goat_Coldheights_Variation_Mountaingoat",
        "PLACEMENT_HELPER_T5_Animal_Farm_Yak",
        "PLACEMENT_HELPER_T6_Animal_Farm_Capybara",
        "PLACEMENT_HELPER__Pet_Cat_01_dark",
        "PLACEMENT_HELPER_Animal_Pet_Cat_02_striped",
        "PLACEMENT_HELPER_Animal_Pet_Cat_03_bright",
        "PLACEMENT_HELPER_Animal_Pet_Dog_01_bright",
        "PLACEMENT_HELPER_Animal_Pet_Dog_02_dotted",
        "PLACEMENT_HELPER_Animal_Pet_Dog_03_dark",
        "PLACEMENT_HELPER_Animal_Pet_Dog_04_black",
        "PLACEMENT_HELPER_Animal_Pet_Dog_05_white",
        "PLACEMENT_HELPER_Animal_Pet_Piglet01_CozyWinterDLC",
        "Z_PLACEMENT_HELPER_Animal_Farm_Yak_NOTFINISHED_DONOTUSE",
    };

    [Theory]
    [MemberData(nameof(RealAnimalPlacementHelpers))]
    public void Placed_by_item_farm_animals_and_pets_stay_out_with_and_without_family(string name)
    {
        var id = Guid.NewGuid();
        var t = T(id, name, TemplateKind.Other);
        var placeable = new HashSet<Guid> { id };

        Assert.Empty(PropCatalogue.AreaTemplatesOf([t], placeable, _ => "Animal"));
        Assert.Empty(PropCatalogue.AreaTemplatesOf([t], placeable, _ => ""));
        Assert.Empty(PropCatalogue.AreaTemplatesOf([t], placeable));
    }

    [Theory]
    [InlineData("Custom_Placed_Animal", "Animal")]
    [InlineData("Custom_Placed_Crafter", "Npc")]
    [InlineData("Custom_Placed_Villager", "Npc_Townsfolk")]
    [InlineData("Home_Base_FlameAltar", "Altar")]
    [InlineData("Custom_Placed_Teleporter", "Teleporter")]
    [InlineData("Custom_Placed_Tombstone", "Tombstone")]
    public void Placed_by_item_living_and_system_families_stay_out_of_area_templates(string name, string family)
    {
        var id = Guid.NewGuid();
        var t = T(id, name, TemplateKind.Other);
        var placeable = new HashSet<Guid> { id };

        Assert.Empty(PropCatalogue.AreaTemplatesOf([t], placeable, _ => family));
    }

    [Theory]
    [InlineData("Animal_Baby_T1_Goat", TemplateKind.Creature, "Animal")]
    [InlineData("Animal_Baby_T5_Yak", TemplateKind.Creature, "Animal")]
    [InlineData("Animal_Baby_T6_Capybara", TemplateKind.Creature, "Animal")]
    [InlineData("Animal_wildlife_Fish_T1_common_01_tame", TemplateKind.Creature, "Animal")]
    [InlineData("NPC_Workshop_Blacksmith01", TemplateKind.Npc, "Npc")]
    [InlineData("NPC_Workshop_Alchemist01", TemplateKind.Npc, "Npc")]
    [InlineData("Townsfolk_Female_villager_01_HannahReed", TemplateKind.Npc, "Npc_Townsfolk")]
    public void Placed_by_item_babies_tame_fish_and_workshop_npcs_stay_out_with_and_without_family(string name, TemplateKind kind, string family)
    {
        var id = Guid.NewGuid();
        var t = T(id, name, kind);
        var placeable = new HashSet<Guid> { id };

        Assert.Empty(PropCatalogue.AreaTemplatesOf([t], placeable, _ => family));
        Assert.Empty(PropCatalogue.AreaTemplatesOf([t], placeable, _ => ""));
        Assert.Empty(PropCatalogue.AreaTemplatesOf([t], placeable));
    }

    [Theory]
    // Animal and player beds
    [InlineData("Prop_Animal_Dog_Bed", TemplateKind.Prop, "Prop")]
    [InlineData("Prop_Animal_Cat_Bed", TemplateKind.Prop, "Prop")]
    [InlineData("Prop_Animal_Farming_Bed", TemplateKind.Prop, "Prop")]
    [InlineData("Prop_Animal_Farming_Bed_YAK", TemplateKind.Prop, "Prop")]
    [InlineData("Prop_Animal_Piglet_Bed", TemplateKind.Prop, "Prop")]
    [InlineData("Prop_Furniture_Comfort3_T1_Bed", TemplateKind.Prop, "Prop")]
    [InlineData("Prop_Farm_Bed_01a", TemplateKind.Prop, "Prop")]
    [InlineData("Prop_Furniture_Decorative_Pillow_Animal_01", TemplateKind.Prop, "Prop")]
    // Water wells, barrels, spouts, drains, and watermills
    [InlineData("Prop_NPC_Water_Well_a_PLAYERCRAFTABLE_DONOTUSE_IN_LD", TemplateKind.Prop, "Water")]
    [InlineData("Prop_NPC_Water_Well_b_PLAYERCRAFTABLE_DONOTUSE_IN_LD", TemplateKind.Prop, "Water")]
    [InlineData("Prop_Furniture_Barrel02A_Wood", TemplateKind.Prop, "Water")]
    [InlineData("Prop_Destructible_Furniture_Barrel02_A_Wood_Water", TemplateKind.Prop, "Water")]
    [InlineData("WaterDispenser_1024_PLAYER", TemplateKind.Other, "Water")]
    [InlineData("WaterDispenser_1024_ancient_PLAYER", TemplateKind.Other, "Water")]
    [InlineData("WaterDispenser_1024_nature_PLAYER", TemplateKind.Other, "Water")]
    [InlineData("WaterDrain_ground_4096_PLAYER", TemplateKind.Other, "Switch")]
    [InlineData("WaterDrain_wall_2048_PLAYER", TemplateKind.Other, "Switch")]
    [InlineData("Animated_Watermill_01_small", TemplateKind.Other, "Prop")]
    // Workshops and crafting stations
    [InlineData("T1_Forge_Factory", TemplateKind.Other, "Factory")]
    [InlineData("T3_Alchemy_Station_Factory", TemplateKind.Other, "Factory")]
    [InlineData("T5_BlastFurnace_Factory", TemplateKind.Other, "Factory")]
    [InlineData("Craftingstation_Workbench", TemplateKind.Other, "Prop")]
    [InlineData("Craftingstation_Carpenter_Workbench", TemplateKind.Other, "Prop")]
    [InlineData("Craftingstation_Farmer_Kitchen", TemplateKind.Other, "Prop")]
    // Signs and generic None-family item-placed props
    [InlineData("Base_Sign_Writable_Wall", TemplateKind.Other, "Sign")]
    [InlineData("Some_Item_Placed_Thing", TemplateKind.Other, "None")]
    public void Legitimate_item_placed_props_stay_included_with_and_without_family(string name, TemplateKind kind, string family)
    {
        var id = Guid.NewGuid();
        var t = T(id, name, kind);
        var placeable = new HashSet<Guid> { id };

        Assert.Single(PropCatalogue.AreaTemplatesOf([t], placeable, _ => family));
        Assert.Single(PropCatalogue.AreaTemplatesOf([t], placeable, _ => ""));
        Assert.Single(PropCatalogue.AreaTemplatesOf([t], placeable));
    }

    private static (ClipboardFixture F, PropsBackendFake Props) PenWithAnimalsAndProps(bool withFamilies)
    {
        var templates = new[]
        {
            T(PropsCatalogueTests.ChairId, "Prop_Chair", TemplateKind.Prop, "Wooden chair"),
            T(DogBedId, "Prop_Animal_Dog_Bed", TemplateKind.Prop, "Dog Pillow"),
            T(PigletBedId, "Prop_Animal_Piglet_Bed", TemplateKind.Prop, "Piglet Bed"),
            T(PlayerBedId, "Prop_Furniture_Comfort3_T1_Bed", TemplateKind.Prop, "Wooden Bed"),
            T(WaterWellId, "Prop_NPC_Water_Well_a_PLAYERCRAFTABLE_DONOTUSE_IN_LD", TemplateKind.Prop, "Water Well"),
            T(WaterSpoutId, "WaterDispenser_1024_PLAYER", TemplateKind.Other, "Metal Water Spout"),
            T(ForgeId, "T1_Forge_Factory", TemplateKind.Other, "Forge"),
            T(WorkbenchId, "Craftingstation_Workbench", TemplateKind.Other, "Workbench"),
            T(SignId, "Base_Sign_Writable_Wall", TemplateKind.Other, "Wall Sign"),
            T(GoatId, "PLACEMENT_HELPER_T1_Animal_Farm_Goat", TemplateKind.Other, "Common Goat"),
            T(CatDarkId, "PLACEMENT_HELPER__Pet_Cat_01_dark", TemplateKind.Other, "Captain Whiskers"),
            T(DogBrightId, "PLACEMENT_HELPER_Animal_Pet_Dog_01_bright", TemplateKind.Other, "Ruffles"),
            T(PigletId, "PLACEMENT_HELPER_Animal_Pet_Piglet01_CozyWinterDLC", TemplateKind.Other, "Piglet"),
            T(YakDeprecatedId, "Z_PLACEMENT_HELPER_Animal_Farm_Yak_NOTFINISHED_DONOTUSE", TemplateKind.Other, "Yak"),
            T(CustomPetId, "Custom_Base_Companion_Fox", TemplateKind.Other, "Fox"),
            T(BabyGoatId, "Animal_Baby_T1_Goat", TemplateKind.Creature, "Baby Goat"),
            T(WorkshopNpcId, "NPC_Workshop_Blacksmith01", TemplateKind.Npc, "Blacksmith"),
        };
        var families = new Dictionary<Guid, string>
        {
            [PropsCatalogueTests.ChairId] = "Prop",
            [DogBedId] = "Prop",
            [PigletBedId] = "Prop",
            [PlayerBedId] = "Prop",
            [WaterWellId] = "Water",
            [WaterSpoutId] = "Water",
            [ForgeId] = "Factory",
            [WorkbenchId] = "Prop",
            [SignId] = "Sign",
            [GoatId] = "Animal",
            [CatDarkId] = "Animal",
            [DogBrightId] = "Animal",
            [PigletId] = "Animal",
            [YakDeprecatedId] = "Animal",
            [CustomPetId] = "Animal",
            [BabyGoatId] = "Animal",
            [WorkshopNpcId] = "Npc",
        };
        var placeable = templates.Select(t => t.Id).ToHashSet();
        Func<TemplateInfo, string>? familyOf = withFamilies ? t => families[t.Id] : null;
        var source = PropCatalogue.FromTemplates(templates, () => [], familyOf);
        var areaTemplates = PropCatalogue.AreaTemplatesOf(templates, placeable, familyOf).ToArray();
        var props = new PropsBackendFake
        {
            Catalogue = new PropCatalogue(source.Search(), () => [])
            {
                AreaTemplates = areaTemplates,
                LivingTemplates = source.LivingTemplates,
            },
        };

        var f = new ClipboardFixture();
        foreach (var op in new IShaperOperation[]
        {
            new SetOperation(props), new ExcavateOperation(props), new ClearCubeOperation(props),
            new CopyOperation(props), new CutOperation(props), new PasteOperation(props),
            new StackOperation(props), new MoveOperation(props), new SchemOperation(props),
        })
            f.Services.Registry.Register(op);

        // Legitimate water, workshop, and bed props in selection (cells 0..3 x 0..1 x 0..1)
        props.Live[new(11)] = PropsFixture.Chair(new(11), new(.25, .25, .25));
        props.Live[new(12)] = new(new(12), DogBedId, "Prop_Animal_Dog_Bed", new(.75, .25, .25), Quaternion.Identity, Vector3.One, 885937007u, TemplateKind.Prop, PropFlags.Placed | PropFlags.Saved);
        props.Live[new(13)] = new(new(13), WaterSpoutId, "WaterDispenser_1024_PLAYER", new(1.25, .25, .25), Quaternion.Identity, Vector3.One, 1001u, TemplateKind.Other, PropFlags.Placed | PropFlags.Saved);
        props.Live[new(14)] = new(new(14), ForgeId, "T1_Forge_Factory", new(1.75, .25, .25), Quaternion.Identity, Vector3.One, 1002u, TemplateKind.Other, PropFlags.Placed | PropFlags.Saved);
        props.Live[new(15)] = new(new(15), WaterWellId, "Prop_NPC_Water_Well_a_PLAYERCRAFTABLE_DONOTUSE_IN_LD", new(.75, .25, .75), Quaternion.Identity, Vector3.One, 1005u, TemplateKind.Prop, PropFlags.Placed | PropFlags.Saved);
        props.Live[new(16)] = new(new(16), WorkbenchId, "Craftingstation_Workbench", new(1.25, .25, .75), Quaternion.Identity, Vector3.One, 1006u, TemplateKind.Other, PropFlags.Placed | PropFlags.Saved);
        props.Live[new(17)] = new(new(17), PlayerBedId, "Prop_Furniture_Comfort3_T1_Bed", new(1.75, .25, .75), Quaternion.Identity, Vector3.One, 1007u, TemplateKind.Prop, PropFlags.Placed | PropFlags.Saved);

        // Placed farm animals and pets returned by Build.Props(All) on older Kiln versions
        props.Live[new(51)] = new(new(51), GoatId, "PLACEMENT_HELPER_T1_Animal_Farm_Goat", new(.25, .75, .25), Quaternion.Identity, Vector3.One, 3759274245u, TemplateKind.Other, PropFlags.Placed | PropFlags.Saved);
        props.Live[new(52)] = new(new(52), CatDarkId, "PLACEMENT_HELPER__Pet_Cat_01_dark", new(.75, .75, .25), Quaternion.Identity, Vector3.One, 1175895449u, TemplateKind.Other, PropFlags.Placed | PropFlags.Saved);
        props.Live[new(53)] = new(new(53), DogBrightId, "PLACEMENT_HELPER_Animal_Pet_Dog_01_bright", new(1.25, .75, .25), Quaternion.Identity, Vector3.One, 2810680206u, TemplateKind.Other, PropFlags.Placed | PropFlags.Saved);
        props.Live[new(54)] = new(new(54), PigletId, "PLACEMENT_HELPER_Animal_Pet_Piglet01_CozyWinterDLC", new(1.75, .75, .25), Quaternion.Identity, Vector3.One, 1003u, TemplateKind.Other, PropFlags.Placed | PropFlags.Saved);
        props.Live[new(56)] = new(new(56), BabyGoatId, "Animal_Baby_T1_Goat", new(.75, .75, .75), Quaternion.Identity, Vector3.One, 1008u, TemplateKind.Creature, PropFlags.Placed | PropFlags.Saved);
        props.Live[new(57)] = new(new(57), WorkshopNpcId, "NPC_Workshop_Blacksmith01", new(1.25, .75, .75), Quaternion.Identity, Vector3.One, 1009u, TemplateKind.Npc, PropFlags.Placed | PropFlags.Saved);
        if (withFamilies)
            props.Live[new(55)] = new(new(55), CustomPetId, "Custom_Base_Companion_Fox", new(.25, .25, .75), Quaternion.Identity, Vector3.One, 1004u, TemplateKind.Other, PropFlags.Placed | PropFlags.Saved);

        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        return (f, props);
    }

    private static readonly EntityId[] LegitimateProps = [new(11), new(12), new(13), new(14), new(15), new(16), new(17)];
    private static readonly Guid[] LegitimateTemplates = [PropsCatalogueTests.ChairId, DogBedId, WaterSpoutId, ForgeId, WaterWellId, WorkbenchId, PlayerBedId];
    private static readonly EntityId[] AnimalEntities = [new(51), new(52), new(53), new(54), new(55), new(56), new(57)];

    [Theory]
    [InlineData(true, "set", "air")]
    [InlineData(false, "set", "air")]
    [InlineData(true, "excavate", "all")]
    [InlineData(false, "excavate", "all")]
    [InlineData(true, "cut")]
    [InlineData(false, "cut")]
    [InlineData(true, "move", "8", "east")]
    [InlineData(false, "move", "8", "east")]
    public async Task Area_edits_preserve_placed_farm_animals_and_pets_while_taking_legitimate_props(bool withFamilies, string op, params string[] args)
    {
        var (f, props) = PenWithAnimalsAndProps(withFamilies);
        await f.Select(0, 0, 0, 3, 1, 1);

        var result = await f.Run(op, args);
        Assert.True(result.Ok, result.Text);

        Assert.Equal(LegitimateProps, props.Removed.OrderBy(e => e.Value));
        foreach (var animal in AnimalEntities)
        {
            Assert.DoesNotContain(animal, props.Removed);
            if (withFamilies || animal != new EntityId(55))
                Assert.True(props.Live.ContainsKey(animal), $"Animal {animal} should remain live after {op}");
        }
        Assert.DoesNotContain(GoatId, props.PlacedTemplates);
        Assert.DoesNotContain(CatDarkId, props.PlacedTemplates);
        Assert.DoesNotContain(DogBrightId, props.PlacedTemplates);
        Assert.DoesNotContain(PigletId, props.PlacedTemplates);
        Assert.DoesNotContain(CustomPetId, props.PlacedTemplates);
        Assert.DoesNotContain(BabyGoatId, props.PlacedTemplates);
        Assert.DoesNotContain(WorkshopNpcId, props.PlacedTemplates);
        Assert.DoesNotContain("Flame Altar", result.Text);
        Assert.DoesNotContain("protected object", result.Text);

        if (op == "move")
        {
            Assert.Equal(LegitimateTemplates.Order(), props.PlacedTemplates.Order());
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Copy_and_clearcube_preserve_placed_farm_animals_and_pets(bool withFamilies)
    {
        var (f, props) = PenWithAnimalsAndProps(withFamilies);
        await f.Select(0, 0, 0, 3, 1, 1);

        var copy = await f.Run("copy");
        Assert.True(copy.Ok, copy.Text);
        Assert.Contains($"{LegitimateProps.Length} objects", copy.Text);
        Assert.DoesNotContain("Flame Altar", copy.Text);

        var paste = await f.Run("paste", "at=8,0,0");
        Assert.True(paste.Ok, paste.Text);
        Assert.Equal(LegitimateTemplates.Order(), props.PlacedTemplates.Order());

        var clear = await f.Run("clearcube", "4", "at=2,0,0");
        Assert.True(clear.Ok, clear.Text);
        Assert.Equal(LegitimateProps, props.Removed.OrderBy(e => e.Value));
        Assert.DoesNotContain("Flame Altar", clear.Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Confirm_still_never_removes_placed_farm_animals_with_inventory_items(bool withFamilies)
    {
        var (f, props) = PenWithAnimalsAndProps(withFamilies);
        await f.Select(0, 0, 0, 3, 1, 1);
        props.ItemsIn[new(51)] = 2; // goat carrying milk/wool in its produce slots

        var result = await f.Run("set", "air", "confirm");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(LegitimateProps, props.Removed.OrderBy(e => e.Value));
        Assert.True(props.Live.ContainsKey(new(51)));
    }

    [Theory]
    [InlineData("prop-delete")]
    [InlineData("prop-move")]
    [InlineData("prop-rotate")]
    [InlineData("prop-duplicate")]
    public async Task Props_tab_tools_and_select_preserve_placed_farm_animals_and_pets(string id)
    {
        var templates = new[]
        {
            T(PropsCatalogueTests.ChairId, "Prop_Chair", TemplateKind.Prop, "Wooden chair"),
            T(DogBedId, "Prop_Animal_Dog_Bed", TemplateKind.Prop, "Dog Pillow"),
            T(GoatId, "PLACEMENT_HELPER_T1_Animal_Farm_Goat", TemplateKind.Other, "Common Goat"),
            T(CatDarkId, "PLACEMENT_HELPER__Pet_Cat_01_dark", TemplateKind.Other, "Captain Whiskers"),
        };
        var placeable = templates.Select(t => t.Id).ToHashSet();
        var f = new PropsFixture();
        f.Props.Catalogue = new PropCatalogue(PropCatalogue.FromTemplates(templates, () => []).Search(), () => [])
        {
            AreaTemplates = PropCatalogue.AreaTemplatesOf(templates, placeable).ToArray(),
            LivingTemplates = PropCatalogue.LivingTemplatesOf(templates).ToHashSet(),
        };
        f.Props.Live[new(11)] = PropsFixture.Chair(new(11), new(1, 2, 3));
        f.Props.Live[new(12)] = new(new(12), DogBedId, "Prop_Animal_Dog_Bed", new(1.5, 2, 3), Quaternion.Identity, Vector3.One, 885937007u, TemplateKind.Prop, PropFlags.Placed | PropFlags.Saved);
        f.Props.Live[new(51)] = new(new(51), GoatId, "PLACEMENT_HELPER_T1_Animal_Farm_Goat", new(2, 2, 3), Quaternion.Identity, Vector3.One, 3759274245u, TemplateKind.Other, PropFlags.Placed | PropFlags.Saved);
        f.Props.Live[new(52)] = new(new(52), CatDarkId, "PLACEMENT_HELPER__Pet_Cat_01_dark", new(2.5, 2, 3), Quaternion.Identity, Vector3.One, 1175895449u, TemplateKind.Other, PropFlags.Placed | PropFlags.Saved);

        var selection = new CuboidSelection(new(0, 0, 0, 8, 8, 8));
        var selectCtx = f.Context("props-select", new ShaperArgs(), selection: selection);
        var selected = await new SelectPropsOperation(f.Props).RunAsync(selectCtx);
        Assert.Contains("Selected 2 prop(s).", selected.Text);

        PropEditOperation op = id switch
        {
            "prop-move" => new MovePropsOperation(f.Props),
            "prop-rotate" => new RotatePropsOperation(f.Props),
            "prop-duplicate" => new DuplicatePropsOperation(f.Props),
            _ => new DeletePropsOperation(f.Props),
        };
        var ctx = f.Context(id, new ShaperArgs().Set("dx", 1).Set("yaw", 90), selection: selection);
        op.Footprint(ctx, out var refusal);
        Assert.Null(refusal);
        var result = await op.RunAsync(ctx);
        Assert.True(result.Ok, result.Text);
        Assert.Contains(id == "prop-delete" ? "removed 2 objects." : ": 2 prop(s).", result.Text);
        Assert.DoesNotContain("Flame Altar", result.Text);
        Assert.DoesNotContain(new EntityId(51), f.Props.Removed);
        Assert.DoesNotContain(new EntityId(52), f.Props.Removed);
        Assert.DoesNotContain(GoatId, f.Props.PlacedTemplates);
        Assert.DoesNotContain(CatDarkId, f.Props.PlacedTemplates);

        // Placing a farm animal template by GUID through prop-place is also refused.
        new PlacePropOperation(f.Props).Footprint(
            f.Context("prop-place", PropsFixture.Position(1, 2, 3).Set("template", GoatId.ToString())), out var placeRefusal);
        Assert.NotNull(placeRefusal);
    }

    [Fact]
    public void Hands_look_and_world_guard_ignore_placed_animals_even_when_they_hold_produce()
    {
        var f = new PropsFixture();
        var goat = new PlacedProp(new(51), GoatId, "PLACEMENT_HELPER_T1_Animal_Farm_Goat", new(5, 2, 3), Quaternion.Identity, Vector3.One, 3759274245u, TemplateKind.Other, PropFlags.Placed | PropFlags.Saved);
        var chair = PropsFixture.Chair(new(11), new(5.4, 2, 3));
        f.Props.Live[goat.Entity] = goat;
        f.Props.Live[chair.Entity] = chair;

        var look = PropHands.Look(f.Context("props-walls", new ShaperArgs()), f.Props, new(5.05, 2, 3));
        Assert.NotNull(look);
        Assert.Equal(chair.Entity.Value, look.Entity);

        Assert.True(KilnWorldGuard.IsLivingProp(goat));
        Assert.False(KilnWorldGuard.IsLivingProp(chair));
        var babyGoat = new PlacedProp(new(56), BabyGoatId, "Animal_Baby_T1_Goat", new(5, 2, 3), Quaternion.Identity, Vector3.One, 1008u, TemplateKind.Creature, PropFlags.Placed);
        var blacksmith = new PlacedProp(new(57), WorkshopNpcId, "NPC_Workshop_Blacksmith01", new(5, 2, 3), Quaternion.Identity, Vector3.One, 1009u, TemplateKind.Npc, PropFlags.Placed);
        var spout = new PlacedProp(new(13), WaterSpoutId, "WaterDispenser_1024_PLAYER", new(5, 2, 3), Quaternion.Identity, Vector3.One, 1001u, TemplateKind.Other, PropFlags.Placed);
        var well = new PlacedProp(new(15), WaterWellId, "Prop_NPC_Water_Well_a_PLAYERCRAFTABLE_DONOTUSE_IN_LD", new(5, 2, 3), Quaternion.Identity, Vector3.One, 1005u, TemplateKind.Prop, PropFlags.Placed);
        var forge = new PlacedProp(new(14), ForgeId, "T1_Forge_Factory", new(5, 2, 3), Quaternion.Identity, Vector3.One, 1002u, TemplateKind.Other, PropFlags.Placed);
        var workbench = new PlacedProp(new(16), WorkbenchId, "Craftingstation_Workbench", new(5, 2, 3), Quaternion.Identity, Vector3.One, 1006u, TemplateKind.Other, PropFlags.Placed);
        var dogBed = new PlacedProp(new(12), DogBedId, "Prop_Animal_Dog_Bed", new(5, 2, 3), Quaternion.Identity, Vector3.One, 885937007u, TemplateKind.Prop, PropFlags.Placed);
        var playerBed = new PlacedProp(new(17), PlayerBedId, "Prop_Furniture_Comfort3_T1_Bed", new(5, 2, 3), Quaternion.Identity, Vector3.One, 1007u, TemplateKind.Prop, PropFlags.Placed);

        Assert.True(KilnWorldGuard.IsLivingProp(babyGoat));
        Assert.True(KilnWorldGuard.IsLivingProp(blacksmith));
        Assert.False(KilnWorldGuard.IsLivingProp(spout, _ => "Water"));
        Assert.False(KilnWorldGuard.IsLivingProp(well, _ => "Water"));
        Assert.False(KilnWorldGuard.IsLivingProp(forge, _ => "Factory"));
        Assert.False(KilnWorldGuard.IsLivingProp(workbench, _ => "Prop"));
        Assert.False(KilnWorldGuard.IsLivingProp(dogBed, _ => "Prop"));
        Assert.False(KilnWorldGuard.IsLivingProp(playerBed, _ => "Prop"));

        var customPet = new PlacedProp(new(55), CustomPetId, "Custom_Base_Companion_Fox", new(5, 2, 3), Quaternion.Identity, Vector3.One, 1004u, TemplateKind.Other, PropFlags.Placed);
        Assert.True(KilnWorldGuard.IsLivingProp(customPet, id => id == CustomPetId ? "Animal" : ""));
        Assert.True(KilnWorldGuard.IsLivingProp(customPet, id => id == CustomPetId ? "Npc" : ""));
        Assert.True(KilnWorldGuard.IsLivingProp(customPet, id => id == CustomPetId ? "Npc_Townsfolk" : ""));
        Assert.False(KilnWorldGuard.IsLivingProp(customPet, _ => "Prop"));
    }

    [Fact]
    public void Direct_classify_without_living_set_still_skips_placement_helper_animals_silently()
    {
        var f = new PropsFixture();
        var goat = new PlacedProp(new(51), GoatId, "PLACEMENT_HELPER_T1_Animal_Farm_Goat", new(1, 2, 3), Quaternion.Identity, Vector3.One, 3759274245u, TemplateKind.Other, PropFlags.Placed | PropFlags.Saved);
        var cat = new PlacedProp(new(52), CatDarkId, "PLACEMENT_HELPER__Pet_Cat_01_dark", new(1.5, 2, 3), Quaternion.Identity, Vector3.One, 1175895449u, TemplateKind.Other, PropFlags.Placed | PropFlags.Saved);
        var chair = PropsFixture.Chair(new(11), new(2, 2, 3));

        var pick = AreaObjects.Classify(f.Context("set", new ShaperArgs()), f.Props, AreaObjectUse.Remove, [goat, cat, chair]);
        Assert.Equal([chair.Entity], pick.Taken.Select(p => p.Entity));
        Assert.Equal("", pick.Note);
    }

    [Fact]
    public void FromTemplates_excludes_never_object_families_and_populates_living_templates()
    {
        var propAnimalId = Guid.NewGuid();
        var propTeleporterId = Guid.NewGuid();
        var propAltarId = Guid.NewGuid();
        var propTombstoneId = Guid.NewGuid();
        var wallId = Guid.NewGuid();
        var templates = new[]
        {
            T(DogBedId, "Prop_Animal_Dog_Bed", TemplateKind.Prop, "Dog Pillow"),
            T(WaterWellId, "Prop_NPC_Water_Well_a_PLAYERCRAFTABLE_DONOTUSE_IN_LD", TemplateKind.Prop, "Water Well"),
            T(wallId, "Collider_OpenWorld_Blocking_Mini", TemplateKind.Other, "Small Wall"),
            T(GoatId, "PLACEMENT_HELPER_T1_Animal_Farm_Goat", TemplateKind.Other, "Common Goat"),
            T(propAnimalId, "Prop_Mod_Companion_Wolf", TemplateKind.Prop, "Companion Wolf"),
            T(propTeleporterId, "Prop_Mod_FastTravel_Pad", TemplateKind.Prop, "Fast Travel Pad"),
            T(propAltarId, "Prop_Mod_Base_Shrine", TemplateKind.Prop, "Base Shrine"),
            T(propTombstoneId, "Prop_Mod_Tombstone", TemplateKind.Prop, "Tombstone"),
        };
        var families = new Dictionary<Guid, string>
        {
            [DogBedId] = "Prop",
            [WaterWellId] = "Water",
            [wallId] = "Prop",
            [GoatId] = "Animal",
            [propAnimalId] = "Animal",
            [propTeleporterId] = "Teleporter",
            [propAltarId] = "Altar",
            [propTombstoneId] = "Tombstone",
        };

        var cat = PropCatalogue.FromTemplates(templates, () => [], t => families[t.Id]);

        Assert.NotNull(cat.Resolve(DogBedId.ToString()));
        Assert.NotNull(cat.Resolve(WaterWellId.ToString()));
        Assert.NotNull(cat.Resolve(wallId.ToString()));
        Assert.Null(cat.Resolve(GoatId.ToString()));
        Assert.Null(cat.Resolve(propAnimalId.ToString()));
        Assert.Null(cat.Resolve(propTeleporterId.ToString()));
        Assert.Null(cat.Resolve(propAltarId.ToString()));
        Assert.Null(cat.Resolve(propTombstoneId.ToString()));
        Assert.Null(cat.ResolveObject(propTeleporterId));
        Assert.Null(cat.ResolveObject(propAltarId));
        Assert.Null(cat.ResolveObject(propTombstoneId));
        Assert.Contains(GoatId, cat.LivingTemplates);
        Assert.Contains(propAnimalId, cat.LivingTemplates);
        Assert.DoesNotContain(DogBedId, cat.LivingTemplates);
        Assert.DoesNotContain(WaterWellId, cat.LivingTemplates);
    }

    [Fact]
    public void Hands_refusals_and_direct_entity_ops_refuse_placed_animals_even_without_living_set()
    {
        var f = new PropsFixture();
        // Deliberately seed a catalogue where a template id matches an editable prop, while the live entity is marked living
        // (via TemplateKind.Creature or PLACEMENT_HELPER_*), verifying PropHands.Kind respects IsLiving directly.
        var goat = new PlacedProp(new(51), GoatId, "PLACEMENT_HELPER_T1_Animal_Farm_Goat", new(1, 2, 3), Quaternion.Identity, Vector3.One, 3759274245u, TemplateKind.Other, PropFlags.Placed | PropFlags.Saved);
        var babyAsChairId = new PlacedProp(new(56), PropsCatalogueTests.ChairId, "Animal_Baby_T1_Goat", new(1.5, 2, 3), Quaternion.Identity, Vector3.One, 1008u, TemplateKind.Creature, PropFlags.Placed | PropFlags.Saved);
        f.Props.Live[goat.Entity] = goat;
        f.Props.Live[babyAsChairId.Entity] = babyAsChairId;

        var ctx = f.Context("prop-move", new ShaperArgs());
        Assert.NotNull(PropHands.MoveRefusal(ctx, f.Props, goat, new(2, 2, 3), out _));
        Assert.NotNull(PropHands.CopyRefusal(ctx, f.Props, goat, out _));
        Assert.NotNull(PropHands.PlaceRefusal(ctx, f.Props, goat));
        Assert.NotNull(PropHands.MoveRefusal(ctx, f.Props, babyAsChairId, new(2, 2, 3), out _));
        Assert.NotNull(PropHands.CopyRefusal(ctx, f.Props, babyAsChairId, out _));
        Assert.NotNull(PropHands.PlaceRefusal(ctx, f.Props, babyAsChairId));

        // Direct entity= and held= commands targeting a placed farm animal must refuse cleanly.
        new DeletePropsOperation(f.Props).Footprint(f.Context("prop-delete", new ShaperArgs().Set("entity", 51L)), out var deleteRefusal);
        Assert.NotNull(deleteRefusal);
        new MovePropsOperation(f.Props).Footprint(
            f.Context("prop-move", PropsFixture.Position(2, 2, 3).Set("entity", 51L).Set("held", "tok")), out var heldMoveRefusal);
        Assert.NotNull(heldMoveRefusal);
        new DuplicatePropsOperation(f.Props).Footprint(
            f.Context("prop-duplicate", PropsFixture.Position(2, 2, 3).Set("entity", 51L).Set("held", "tok")), out var heldCopyRefusal);
        Assert.NotNull(heldCopyRefusal);
    }

    [Fact]
    public void Admin_unsafe_list_never_turns_placed_animals_into_blocked_guarded_objects()
    {
        var templates = new[]
        {
            T(PropsCatalogueTests.ChairId, "Prop_Chair", TemplateKind.Prop, "Wooden chair"),
            T(GoatId, "PLACEMENT_HELPER_T1_Animal_Farm_Goat", TemplateKind.Other, "Common Goat"),
        };
        var f = new PropsFixture();
        f.Props.Catalogue = new PropCatalogue(PropCatalogue.FromTemplates(templates, () => []).Search(), () => ["PLACEMENT_HELPER_T1_Animal_Farm_Goat", GoatId.ToString()])
        {
            AreaTemplates = PropCatalogue.AreaTemplatesOf(templates, new HashSet<Guid> { GoatId }).ToArray(),
            LivingTemplates = PropCatalogue.LivingTemplatesOf(templates),
        };
        var goat = new PlacedProp(new(51), GoatId, "PLACEMENT_HELPER_T1_Animal_Farm_Goat", new(1, 2, 3), Quaternion.Identity, Vector3.One, 3759274245u, TemplateKind.Other, PropFlags.Placed | PropFlags.Saved);
        var chair = PropsFixture.Chair(new(11), new(2, 2, 3));

        Assert.False(f.Props.Catalogue.IsBlocked(GoatId));
        var pick = AreaObjects.Classify(f.Context("set", new ShaperArgs()), f.Props, AreaObjectUse.Remove, [goat, chair]);
        Assert.Equal([chair.Entity], pick.Taken.Select(p => p.Entity));
        Assert.Equal("", pick.Note);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Pasting_legacy_clipboard_with_saved_animal_guid_is_refused(bool withFamilies)
    {
        var (f, props) = PenWithAnimalsAndProps(withFamilies);
        var legacy = new CellClipboard(1, 1, 1, [KilnShaper.Core.Cell.Of(5)],
            [new PropRecord(GoatId, new Vector3(.5f, .5f, .5f))]);
        var store = new ClipboardStore(1024 * 1024);
        Assert.True(store.TrySet(legacy));
        var playerState = f.Pipe.StateOf(ClipboardFixture.Player);
        playerState.Clipboard = store;

        var paste = await f.Run("paste", "at=8,0,0");
        Assert.False(paste.Ok, paste.Text);
        Assert.Empty(props.PlacedTemplates);
    }
}
