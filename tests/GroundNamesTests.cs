using Kiln;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using KilnShaper.Tools;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>The grounds no item names (Shroud goo, lava, toxic goo, tar): a word to type and a plain name in the answers.</summary>
public sealed class GroundNamesTests : IDisposable
{
    public void Dispose() => ShaperMaterials.Reset();

    private static MaterialEntry Cell(int id) => new(id, false, $"Cell{id}", $"Cell {id}", true);

    [Fact]
    public void The_four_unnamed_grounds_have_a_word_to_type_and_other_cells_stay_numbers()
    {
        var names = MaterialNameSet.From([new(1, false, "TerrainStone", "Stone", false), Cell(16), Cell(26), Cell(34), Cell(49), Cell(51)]);
        Assert.Equal("shroud_goo", names.NameOf(16));
        Assert.Equal("lava", names.NameOf(34));
        Assert.Equal("toxic_goo", names.NameOf(49));
        Assert.Equal("tar", names.NameOf(51));
        Assert.Equal("26", names.NameOf(26));
        Assert.Equal((byte)34, names.Lookup("Lava"));
        Assert.Contains("toxic_goo", names.Completions);
        Assert.True(names.Given(16));
        Assert.False(names.Given(1));
        Assert.False(names.Given(26));
    }

    [Fact]
    public void A_ground_the_game_names_keeps_its_name_and_a_name_in_use_is_never_taken()
    {
        var names = MaterialNameSet.From([new(16, false, "TerrainShroud", "Deadly Fog", false), Cell(34), new(140, true, "LavaBlock", "Lava", false)]);
        Assert.Equal("deadly_fog", names.NameOf(16));
        Assert.False(names.Given(16));
        Assert.Equal((byte)140, names.Lookup("lava"));
        Assert.Equal("lava_34", names.NameOf(34));
        Assert.Equal((byte)34, names.Lookup("lava_34"));
    }

    [Theory]
    [InlineData(16, null, true)]
    [InlineData(16, "Cell 16", true)]
    [InlineData(16, "Cell16", true)]
    [InlineData(16, "16", true)]
    [InlineData(16, "shroud_goo", true)]
    [InlineData(16, "Deadly Fog", false)]
    [InlineData(51, "Tar", false)]
    [InlineData(26, "Cell 26", false)]
    public void Only_the_four_without_a_name_take_the_plain_one(byte id, string? name, bool plain) => Assert.Equal(plain, GroundNames.NoName(id, name));

    [Theory]
    [InlineData(null, "There is Lava right under the area")]
    [InlineData("ko", "용암")]
    public void A_typed_replace_takes_the_word_and_the_answer_says_the_plain_name(string? language, string said)
    {
        ShaperMaterials.Use(MaterialNameSet.From([Cell(34), new(5, false, "TerrainDirt", "Dirt", false)]));
        KilnShaper.Adapters.CoreSelection.Register();
        var ada = new EntityId(3);
        var world = new FakeWorld();
        for (int x = 0; x < 4; x++)
        for (int z = 0; z < 4; z++)
            world.Cells[new CellPos(x, -1, z)] = new Voxel((ushort)(34 | 255 << 8));
        var settings = new ShaperServerSettings();
        var registry = new OperationRegistry();
        var services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        var permissions = new FakePermissions();
        permissions.Grant(ada, ShaperNodes.Use);
        var pipe = new RequestPipeline(services, new ShaperPolicy(permissions, () => settings), new FakeReplies());
        if (language is not null) pipe.SetLanguage(ada, language);
        uint id = 0;
        OperationOutcome Run(string op, params (string, string)[] args)
        {
            var a = new ShaperArgs();
            foreach (var (key, value) in args) a.Set(key, value);
            return pipe.Submit(new ShaperCaller(ada, "p", 0, true), new ShaperRequest(++id, op, null, a, RequestFlags.None)).GetAwaiter().GetResult();
        }
        Assert.True(Run("pos1", ("pos", "0,0,0")).Ok);
        Assert.True(Run("pos2", ("pos", "3,3,3")).Ok);
        var outcome = Run("replace", ("from", "lava"), ("material", "dirt"));
        Assert.False(outcome.Ok);
        Assert.Contains(said, outcome.Text);
        world.AssertUntouched();
    }
}
