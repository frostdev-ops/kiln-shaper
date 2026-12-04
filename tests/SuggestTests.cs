using Kiln;
using KilnShaper.Server;
using KilnShaper.Tools;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>s6-adopt item 1: Tab completion through Kiln's <c>Arg.Suggest</c> (Kiln 32.17). Kiln asks at each keystroke, keeps
/// the order and does not filter, so these lists filter by the typed prefix themselves, best first, at most 200.</summary>
public sealed class SuggestTests : IDisposable
{
    private static readonly EntityId Ada = new(3), Bob = new(4);

    public void Dispose()
    {
        ShaperMaterials.Reset();
        ShaperCommandTree.SchematicNames = null;
    }

    private static MaterialEntry T(int id, string name, string display) => new(id, false, name, display, false);

    private static CommandSuggestions Suggestions(Func<EntityId, bool>? canWater = null)
    {
        var settings = new ShaperServerSettings();
        var services = new ShaperServices(new Fakes.FakeWorld(), new Fakes.FakeGuard(), new Fakes.FakeLocator(), () => settings,
            new Operations.OperationRegistry());
        return new CommandSuggestions(services, canWater ?? (_ => false));
    }

    [Fact]
    public void Names_are_filtered_by_the_typed_prefix_in_any_case_in_order_and_at_most_200()
    {
        string[] names = ["Sand", "stone", .. Enumerable.Range(0, 500).Select(i => $"stone_{i:000}")];
        var got = CommandSuggestions.Filter(names, "ST");
        Assert.Equal(CommandSuggestions.Max, got.Count);
        Assert.Equal("stone", got[0]);
        Assert.Equal("stone_000", got[1]);
        Assert.DoesNotContain("Sand", got);
        Assert.Equal(["Sand"], CommandSuggestions.Filter(names, "sa"));
        Assert.Equal(CommandSuggestions.Max, CommandSuggestions.Filter(names, "").Count);
        // a name Kiln can't offer as one word is left out, and a name offered twice once
        Assert.Equal(["ok", "OK2"], CommandSuggestions.Filter(["ok", "two words", "quo\"te", "back\\slash", "", "OK", "OK2"], "o"));
    }

    [Fact]
    public void Materials_come_from_the_names_now_so_a_late_or_modded_material_shows_at_once()
    {
        var s = Suggestions();
        ShaperMaterials.Use(MaterialNameSet.From([T(1, "TerrainStone", "Stone"), T(2, "TerrainDirt", "Dirt")]));
        Assert.Equal(["stone"], s.Materials("set", "st", Ada));
        Assert.Empty(s.Materials("set", "mar", Ada));
        // a data pack's material, read after the server started: no command is registered again
        ShaperMaterials.Use(MaterialNameSet.From([T(1, "TerrainStone", "Stone"), T(2, "TerrainDirt", "Dirt"), T(90, "ModMarble", "Marble")]));
        Assert.Equal(["marble"], s.Materials("set", "mar", Ada));
        Assert.Contains("air", s.Materials("replace", "a", Ada));
    }

    [Fact]
    public void A_mix_completes_its_last_name_and_a_weight_gets_none()
    {
        var s = Suggestions();
        ShaperMaterials.Use(MaterialNameSet.From([T(1, "TerrainStone", "Stone"), T(2, "TerrainDirt", "Dirt")]));
        Assert.Equal(["stone:3,dirt"], s.Materials("set", "stone:3,d", Ada));
        Assert.Empty(s.Materials("set", "stone:", Ada));
        Assert.Empty(s.Materials("set", "stone:3,dirt:", Ada));
    }

    [Fact]
    public void Water_is_offered_first_after_set_and_fill_and_only_to_players_with_the_fill_node()
    {
        var s = Suggestions(p => p == Ada);
        ShaperMaterials.Use(MaterialNameSet.From([T(1, "TerrainStone", "Stone"), T(3, "TerrainWood", "Wood")]));
        Assert.Equal(["water", "wood"], s.Materials("set", "w", Ada));
        Assert.Equal("water", s.Materials("fill", "", Ada)[0]);
        Assert.Equal(["wood"], s.Materials("set", "w", Bob));
        Assert.Equal(["wood"], s.Materials("replace", "w", Ada));
        Assert.Equal(["wood"], s.Materials("sphere", "w", Ada));
        Assert.Equal(["wood"], s.Materials("set", "w", Ada, firstWord: false));
    }

    [Fact]
    public void Blueprint_names_are_the_typing_player_s_own_and_the_server_s()
    {
        var s = Suggestions();
        ShaperCommandTree.SchematicNames = (_, p) => p == Ada ? ["ada_house", "castle"] : ["castle"];
        Assert.Equal(["ada_house"], s.Blueprints("a", Ada));
        Assert.Empty(s.Blueprints("a", Bob));
        Assert.Equal(["castle"], s.Blueprints("C", Bob));
        // a provider that fails offers nothing, and the command still runs
        ShaperCommandTree.SchematicNames = (_, _) => throw new InvalidOperationException("library offline");
        Assert.Empty(s.Blueprints("", Ada));
    }

    [Fact]
    public void The_brush_offers_its_tools_then_materials_and_edges()
    {
        var s = Suggestions();
        ShaperMaterials.Use(MaterialNameSet.From([T(1, "TerrainStone", "Stone"), T(2, "TerrainEarth", "Earth")]));
        Assert.Equal(["smooth"], CommandSuggestions.BrushTools("sm"));
        Assert.Equal(Ops.BrushPreset.Kinds, CommandSuggestions.BrushTools(""));
        Assert.Equal(["edge=fading", "edge=firm"], CommandSuggestions.Edges("edge=f").Order().ToArray());
        Assert.Equal(["earth", "edge=firm", "edge=fading", "edge=soft"], s.BrushMaterials("e", Ada));
        Assert.Equal(["stone"], s.BrushMaterials("s", Ada));
    }
}
