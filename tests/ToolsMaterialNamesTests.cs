using Kiln;
using System.Linq.Expressions;
using Kiln.TestKit;
using KilnShaper.Ops;
using KilnShaper.Tools;
using Xunit;
using CoreCell = KilnShaper.Core.Cell;
using SinglePattern = KilnShaper.Core.Patterns.SinglePattern;

namespace KilnShaper.Tests;

/// <summary>s1-tools item 4: material names (lowercase display names with <c>_</c>) for parsing, Tab completion and messages,
/// and the typed <c>//</c> commands that complete them.</summary>
public sealed class ToolsMaterialNamesTests : IDisposable
{
    public void Dispose()
    {
        ShaperMaterials.Reset();
        ShaperCommandTree.SchematicNames = null;
    }

    private static MaterialEntry T(int id, string name, string display, bool derived = false) => new(id, false, name, display, derived);
    private static MaterialEntry B(int id, string name, string display) => new(id, true, name, display, false);

    private static readonly MaterialEntry[] Game =
    [
        T(1, "TerrainStone", "Stone"),
        T(2, "TerrainSandDesert", "Desert Sand"),
        T(3, "TerrainStoneAncient", "Ancient Land Stone"),
        T(4, "TerrainSnow", "Snow"),
        T(5, "TerrainDirt", "Terrain Dirt", derived: true),
        T(26, "Cell26", "Cell 26", derived: true),
        T(30, "TerrainClay", "Clay"),
        T(31, "TerrainClayRed", "Clay"),
        T(50, "Cell50", "Rubble"),
        T(51, "Cell51", "Rubble"),
        B(140, "StoneBlock", "Stone"),
        B(150, "WoodRough", "Rough Wood"),
    ];

    [Fact]
    public void Names_are_lowercase_display_names_with_underscores()
    {
        var n = MaterialNameSet.From(Game);
        Assert.Equal("stone", n.NameOf(1));
        Assert.Equal("desert_sand", n.NameOf(2));
        Assert.Equal("ancient_land_stone", n.NameOf(3));
        Assert.Equal("snow", n.NameOf(4));
        Assert.Equal("dirt", n.NameOf(5)); // a name made from "TerrainDirt": without "terrain"
        Assert.Equal("rough_wood", n.NameOf(150));
        Assert.Equal("26", n.NameOf(26)); // unnamed: its number
        Assert.Equal("air", n.NameOf(0));
    }

    [Fact]
    public void Colliding_names_get_a_short_distinguishing_word()
    {
        var n = MaterialNameSet.From(Game);
        Assert.Equal("stone_block", n.NameOf(140));        // ground and building: the building one says so
        Assert.Equal("clay", n.NameOf(30));                // two of a kind with names of their own: those
        Assert.Equal("clay_red", n.NameOf(31));
        Assert.Equal("rubble", n.NameOf(50));              // no names of their own: the first keeps it, the rest add their number
        Assert.Equal("rubble_51", n.NameOf(51));
        Assert.Equal(n.Completions.Count, n.Completions.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Every_earlier_form_still_parses_and_unnamed_cells_stay_out_of_completions()
    {
        var n = MaterialNameSet.From(Game);
        Assert.Equal((byte)2, n.Lookup("desert_sand"));
        Assert.Equal((byte)2, n.Lookup("DESERT_SAND"));
        Assert.Equal((byte)2, n.Lookup("Desert Sand"));       // the display name
        Assert.Equal((byte)2, n.Lookup("TerrainSandDesert")); // the full name
        Assert.Equal((byte)2, n.Lookup("SandDesert"));        // the short name, without "Terrain"
        Assert.Equal((byte)1, n.Lookup("stone"));
        Assert.Equal((byte)140, n.Lookup("StoneBlock"));
        Assert.Equal((byte)140, n.Lookup("stone_block"));
        Assert.Null(n.Lookup("cell26"));
        Assert.Null(n.Lookup("nothing"));
        Assert.DoesNotContain(n.Completions, c => c.StartsWith("cell", StringComparison.Ordinal) || c == "26");
        Assert.Contains("air", n.Completions);
        Assert.DoesNotContain("water", n.Completions); // //set and //fill offer it themselves, with the node (s4-water)
        Assert.Equal(n.Completions.OrderBy(c => c, StringComparer.Ordinal), n.Completions);
    }

    [Fact]
    public void Commands_parse_names_numbers_and_weighted_mixes()
    {
        ShaperMaterials.Use(MaterialNameSet.From(Game));
        Assert.True(KernelArgs.TryMaterial("desert_sand", out byte m));
        Assert.Equal(2, m);
        Assert.True(KernelArgs.TryMaterial("26", out m));
        Assert.Equal(26, m);
        Assert.True(KernelArgs.TryMaterial("air", out m));
        Assert.Equal(0, m);
        Assert.False(KernelArgs.TryMaterial("nothing", out _));
        Assert.Equal("desert_sand", KernelArgs.MaterialName(2));
    }

    [Fact]
    public async Task Set_takes_names_and_weighted_mixes_of_names()
    {
        ShaperMaterials.Use(MaterialNameSet.From(Game));
        var world = new Fakes.FakeWorld();
        var perms = new Fakes.FakePermissions();
        var settings = new Server.ShaperServerSettings();
        var registry = new Operations.OperationRegistry();
        var services = new Server.ShaperServices(world, new Fakes.FakeGuard(), new Fakes.FakeLocator(), () => settings, registry);
        registry.Discover(services);
        Operations.ShaperStubs.RegisterMissing(registry);
        var pipe = new Server.RequestPipeline(services, new Server.ShaperPolicy(perms, () => settings), new Fakes.FakeReplies());
        var root = new EntityId(5);
        perms.Grant(root, Server.ShaperNodes.Admin);
        uint id = 1;
        Task<Operations.OperationOutcome> Run(string op, params string[] words)
        {
            var p = CommandLine.ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
            return pipe.Submit(new Server.ShaperCaller(root, "root"), new Protocol.ShaperRequest(id++, p.Op, null, p.Args, p.Flags, 11));
        }
        Assert.True((await Run("pos1", "0,0,0")).Ok);
        Assert.True((await Run("pos2", "3,0,3")).Ok);
        var r = await Run("set", "desert_sand");
        Assert.True(r.Ok, r.Text);
        Assert.Equal(16, world.Written.Count);
        Assert.All(world.Written.Values, v => Assert.Equal(2, v.Material));
        r = await Run("set", "stone:3,Desert_Sand:1");
        Assert.True(r.Ok, r.Text);
        Assert.All(world.Written.Values, v => Assert.Contains(v.Material, new byte[] { 1, 2 }));
        Assert.Contains(world.Written.Values, v => v.Material == 1);
    }

    [Fact]
    public void Material_words_are_read_from_the_usage()
    {
        Assert.Equal(1, ShaperCommandTree.MaterialWords("set <material or mix> [mask=...]"));
        Assert.Equal(2, ShaperCommandTree.MaterialWords("replace <from material> <material or mix>"));
        Assert.Equal(1, ShaperCommandTree.MaterialWords("fill <material> <radius> [depth]"));
        Assert.Equal(0, ShaperCommandTree.MaterialWords("hollow [wall thickness in cells]"));
        Assert.Equal(0, ShaperCommandTree.MaterialWords("pos1 [x y z]"));
        // a picker's numeric id by key, not a typed name
        Assert.Equal(0, ShaperCommandTree.MaterialWords("props-hammer [material]"));
    }

    // ---- in Kiln's real command system ----

    // The harness loads a copy of the mod in its own load context: its statics are not this assembly's, so the tests reach
    // them through the copy's types.

    private static (KilnHarness Kiln, FakePlayer Ada, ModHandle Mod) Loaded()
    {
        var kiln = new KilnHarness();
        kiln.VoxelMaterials.Add(1, "TerrainStone").Add(2, "TerrainDirt").Add(3, "TerrainSandDesert").Add(26, "Cell26").Add(140, "WoodRough");
        var mod = kiln.Load<KilnShaperMod>();
        kiln.Step();
        Assert.True(mod.IsLoaded, mod.Error ?? kiln.DumpLogs());
        kiln.WritePermissions("""{ "players": { "7656119": { "name": "Ada", "nodes": ["shaper.use"] } } }""");
        var ada = kiln.Players.Join("Ada", 7656119);
        for (int i = 0; i < 200 && !Complete(kiln, ada, "//set st").Contains("stone"); i++) kiln.Step();
        return (kiln, ada, mod);
    }

    private static IReadOnlyList<string> Complete(KilnHarness kiln, FakePlayer who, string line) =>
        kiln.Run(() => Commands.Complete(CommandSource.ForPlayer(who.Entity, who.Name), line, 50).Suggestions);

    [Fact]
    public void Brush_tab_completes_tools_then_materials_and_edges_and_typed_lines_still_run()
    {
        var (kiln, ada, _) = Loaded();
        using var __ = kiln;
        Assert.Contains("smooth", Complete(kiln, ada, "//brush sm"));
        Assert.Contains("flatten", Complete(kiln, ada, "//brush "));
        Assert.Contains("stone", Complete(kiln, ada, "//brush paint 6 0.5 st"));
        Assert.Contains("edge=soft", Complete(kiln, ada, "//brush smooth 6 50% edge=s"));
        Assert.Contains("edge=fading", Complete(kiln, ada, "//brush paint 6 0.5 stone edge=f"));
        Assert.DoesNotContain(Complete(kiln, ada, "//brush smooth 6 0.5 "), s => s.StartsWith("falloff", StringComparison.OrdinalIgnoreCase));
        foreach (var line in new[] { "//brush", "//brush smooth", "//brush smooth 6 50% edge=soft", "//brush paint 6 0.5 stone edge=fading" })
            Assert.True(kiln.RunCommand(ada, line).Found, line);
    }

    [Fact]
    public void Area_edits_offer_props_no_and_confirm_and_no_placeholders()
    {
        Assert.Equal(["props=no", "confirm", "noprops"], ShaperCommandTree.OptionWords("move <cells> [direction] [props=no] [confirm]"));
        Assert.Equal(["ground", "blocks", "all", "props=no", "confirm", "noprops"],
            ShaperCommandTree.OptionWords("excavate [ground|blocks|all] [mask=...] [props=no] [confirm]"));
        Assert.Equal(["merge=yes", "air=yes", "props=no", "noprops"],
            ShaperCommandTree.OptionWords("paste [merge=yes] [air=yes] [props=no] [at=<x,y,z in cells> | x=<metres> y=<metres> z=<metres>] [dx=0 dy=0 dz=0]"));
        Assert.Empty(ShaperCommandTree.OptionWords("hollow [wall thickness in cells]"));
        Assert.Empty(ShaperCommandTree.OptionWords("flip [east-west|north-south|up-down]"));
    }

    [Fact]
    public void Tab_offers_the_object_words_to_set_air_clear_and_the_clipboard_and_typed_lines_still_run()
    {
        var (kiln, ada, _) = Loaded();
        using var __ = kiln;
        Assert.Contains("props=no", Complete(kiln, ada, "//set air "));
        Assert.Contains("confirm", Complete(kiln, ada, "//set air c"));
        Assert.Contains("all", Complete(kiln, ada, "//excavate "));
        Assert.Contains("confirm", Complete(kiln, ada, "//excavate all props=no c"));
        Assert.Contains("confirm", Complete(kiln, ada, "//cut "));
        Assert.Contains("props=no", Complete(kiln, ada, "//copy p"));
        Assert.Contains("confirm", Complete(kiln, ada, "//move 2 east c"));
        foreach (var line in new[] { "//set air props=no", "//set air confirm", "//excavate", "//excavate all confirm", "//cut confirm", "//copy noprops", "//move 2 east confirm" })
        {
            var r = kiln.RunCommand(ada, line);
            Assert.True(r.Found, line);
            Assert.Contains("Mark an area first", r.Text);
        }
    }

    [Fact]
    public void Tab_completes_materials_after_the_catalogue_loads()
    {
        var (kiln, ada, _) = Loaded();
        using var __ = kiln;
        Assert.Contains("stone", Complete(kiln, ada, "//set st"));
        Assert.Contains("sand_desert", Complete(kiln, ada, "//set sa"));
        Assert.DoesNotContain(Complete(kiln, ada, "//set "), s => s.StartsWith("cell", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("dirt", Complete(kiln, ada, "//replace stone d"));
        Assert.Contains("stone", Complete(kiln, ada, "//replace st"));
        Assert.Contains("stone", Complete(kiln, ada, "//fill s"));
        Assert.Contains("air", Complete(kiln, ada, "//set a"));

        // typed lines still reach Kiln Shaper as before: a name, a number, a mix
        foreach (var line in new[] { "//set stone", "//set 12", "//set stone:3,dirt:1", "//set" })
        {
            var r = kiln.RunCommand(ada, line);
            Assert.True(r.Found, line);
            Assert.Contains("Mark an area first", r.Text);
        }
    }

    [Fact]
    public void Tab_completes_schematic_names_from_the_provider_hook()
    {
        var (kiln, ada, mod) = Loaded();
        using var _ = kiln;
        Assert.DoesNotContain("castle", Complete(kiln, ada, "//schem load c"));
        // the provider, set on the mod's own copy (as integration sets it): it answers for the server library (EntityId.None)
        var tree = mod.Instance.GetType().Assembly.GetType(typeof(ShaperCommandTree).FullName!)!;
        var hook = tree.GetProperty(nameof(ShaperCommandTree.SchematicNames))!;
        var services = Expression.Parameter(hook.PropertyType.GetGenericArguments()[0]);
        var player = Expression.Parameter(typeof(EntityId));
        // s6-adopt: the provider is asked for the player who is typing (Arg.Suggest's source), so each player sees their own
        var names = Expression.Condition(Expression.Equal(player, Expression.Constant(ada.Entity)),
            Expression.Constant(new[] { "castle", "bridge" }, typeof(IEnumerable<string>)),
            Expression.Constant(new[] { "barn" }, typeof(IEnumerable<string>)));
        hook.SetValue(null, Expression.Lambda(hook.PropertyType, names, services, player).Compile());
        try
        {
            var bob = kiln.Players.Join("Bob", 7656120);
            foreach (string command in new[] { "schem", "blueprint", "bp" })
            {
                Assert.Contains("castle", Complete(kiln, ada, $"//{command} load c"));
                Assert.Contains("bridge", Complete(kiln, ada, $"//{command} paste b"));
                Assert.Contains("castle", Complete(kiln, ada, $"//{command} pull "));
                Assert.DoesNotContain("castle", Complete(kiln, ada, $"//{command} save c"));
                Assert.DoesNotContain("castle", Complete(kiln, bob, $"//{command} load c"));
                Assert.Contains("barn", Complete(kiln, bob, $"//{command} load b"));
                Assert.True(kiln.RunCommand(ada, $"//{command} list").Found);
                Assert.True(kiln.RunCommand(ada, $"//{command} load castle").Found);
            }
        }
        finally { hook.SetValue(null, null); }
    }

    [Fact]
    public void Water_is_reserved_but_never_a_voxel_material_or_a_material_completion()
    {
        var n = MaterialNameSet.From(Game);
        Assert.DoesNotContain("water", n.Completions);
        Assert.Null(n.Lookup("water"));
    }

    [Fact]
    public void Tab_offers_water_for_set_fill_and_the_replace_target_only_with_the_water_node()
    {
        var (kiln, ada, _) = Loaded();
        using var __ = kiln;
        Assert.DoesNotContain("water", Complete(kiln, ada, "//set w"));
        Assert.DoesNotContain("water", Complete(kiln, ada, "//fill w"));
        Assert.DoesNotContain("water", Complete(kiln, ada, "//replace stone w"));
        // without the node a typed line still reaches Kiln Shaper, which says why
        var r = kiln.RunCommand(ada, "//set water");
        Assert.True(r.Found);
        Assert.Contains("permission", r.Text);

        kiln.WritePermissions("""{ "players": { "7656119": { "name": "Ada", "nodes": ["shaper.use", "shaper.water.fill"] } } }""");
        for (int i = 0; i < 200 && !Complete(kiln, ada, "//set w").Contains("water"); i++) kiln.Step();
        Assert.Contains("water", Complete(kiln, ada, "//set w"));
        Assert.Contains("water", Complete(kiln, ada, "//fill w"));
        Assert.DoesNotContain("water", Complete(kiln, ada, "//replace w"));
        Assert.Contains("water", Complete(kiln, ada, "//replace stone w"));
        Assert.DoesNotContain("water", Complete(kiln, ada, "//sphere w"));
        foreach (var line in new[] { "//set water", "//set water -t", "//fill water 4" })
        {
            var typed = kiln.RunCommand(ada, line);
            Assert.True(typed.Found, line);
            Assert.DoesNotContain("permission", typed.Text);
        }
    }

    [Fact]
    public void Names_stay_unique_when_a_numbered_name_meets_another_material_s_name()
    {
        // review: 70 clashes with 50 on rubble and takes rubble_70, which 10 has; its next try, rubble_70_70, is 5's
        MaterialEntry[] game =
        [
            T(5, "Cell5", "Rubble 70 70"), T(10, "Cell10", "Rubble 70"),
            T(50, "Cell50", "Rubble"), T(70, "Cell70", "Rubble"),
        ];
        int[] ids = [5, 10, 50, 70];
        var n = MaterialNameSet.From(game);
        var names = ids.Select(id => n.NameOf((byte)id)).ToArray();
        Assert.Equal(names.Length, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (var id in ids) Assert.Equal((byte)id, n.Lookup(n.NameOf((byte)id)));
        var again = MaterialNameSet.From(game.Reverse());
        Assert.Equal(names, ids.Select(id => again.NameOf((byte)id)).ToArray());
    }

    [Fact]
    public void An_unknown_name_is_refused_with_the_closest_name()
    {
        ShaperMaterials.Use(MaterialNameSet.From(Game));
        Assert.Null(KernelArgs.Materials("desert_snd", out var error));
        Assert.Equal("\"desert_snd\" isn't a material Kiln Shaper knows. Did you mean desert_sand?", error);
        Assert.Contains("Did you mean stone_block?", KernelArgs.UnknownMaterial("stone_blok"));
        Assert.Contains("Did you mean desert_sand?", KernelArgs.UnknownMaterial("Desert"));
        Assert.Equal("\"zzzzzzzz\" isn't a material Kiln Shaper knows. Press Tab after the command to see the names.",
            KernelArgs.UnknownMaterial("zzzzzzzz"));
    }

    [Fact]
    public void Building_materials_have_names_and_parse()
    {
        ShaperMaterials.Use(MaterialNameSet.From(Game));
        Assert.True(KernelArgs.TryMaterial("stone_block", out byte m));
        Assert.Equal(140, m);
        Assert.True(KernelArgs.TryMaterial("rough_wood", out m));
        Assert.Equal(150, m);
    }
}
