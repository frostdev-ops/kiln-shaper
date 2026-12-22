using Kiln;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using KilnShaper.Tools;
using Xunit;
using KilnHarness = Kiln.TestKit.KilnHarness;

namespace KilnShaper.Tests;

/// <summary>A dedicated server knows the game's names in English only: its answers say which items their sentences name, and
/// the player's game puts its own names there (<see cref="AnswerNames"/>).</summary>
public sealed class AnswerNamesTests : IDisposable
{
    private static readonly ItemId StoneItem = new(1001), BlockItem = new(1002), SandItem = new(1003), OreItem = new(1004);
    private static readonly Dictionary<ItemId, string> Korean = new()
    {
        [StoneItem] = "돌", [BlockItem] = "돌 블록", [SandItem] = "사막 모래", [OreItem] = "구리 광석",
    };
    private static string? InKorean(ItemId item) => Korean.GetValueOrDefault(item);

    public AnswerNamesTests() => ShaperMaterials.Reset();
    public void Dispose() => ShaperMaterials.Reset();

    private static ShaperRefusal Refusal(string text, params AnswerName[] names) => new(1, "set", RefusalCode.InsufficientMaterials, text, names);

    // ---------------------------------------------------------------- the client's half

    [Fact]
    public void The_longest_name_goes_first_and_only_whole_names_are_replaced()
    {
        var names = new AnswerName[] { new("Stone", StoneItem), new("Stone Block", BlockItem), new("desert_sand", SandItem) };
        Assert.Equal("돌 블록 ×4, 돌 ×12, Stonework, Sandstone, 사막 모래.",
            AnswerNames.Local(Refusal("Stone Block ×4, Stone ×12, Stonework, Sandstone, desert_sand.", names), InKorean).Text);
        Assert.Equal("old_desert_sand desert_sand_51 (사막 모래) 돌", // another material's name around it
            AnswerNames.Local(Refusal("old_desert_sand desert_sand_51 (desert_sand) Stone", names), InKorean).Text);
        // Korean writes its particles right after a name, and a name can stand first and last
        Assert.Equal("사막 모래을(를) 돌로", AnswerNames.Local(Refusal("desert_sand을(를) Stone로", names), InKorean).Text);
    }

    [Fact]
    public void A_name_this_game_does_not_have_stays_as_the_server_wrote_it()
    {
        var refusal = Refusal("Stone and Mud", new AnswerName("Stone", StoneItem), new("Mud", new(7)));
        Assert.Equal("돌 and Mud", AnswerNames.Local(refusal, InKorean).Text);
        // one it doesn't have, or calls the same, is not cut up by a shorter one it has
        AnswerName[] both = [new("Stone", StoneItem), new("Stone, Cut", new(8)), new("Stone Block", new(9))];
        Assert.Equal("Stone, Cut ×2, 돌 ×1, Stone Block ×3", AnswerNames.Local(Refusal("Stone, Cut ×2, Stone ×1, Stone Block ×3", both),
            item => item == new ItemId(9) ? "Stone Block" : InKorean(item)).Text);
        Assert.Same(refusal, AnswerNames.Local(refusal, _ => null));         // the game's texts aren't read yet
        Assert.Same(refusal, AnswerNames.Local(refusal, _ => " "));
        var old = new ShaperRefusal(1, "set", RefusalCode.Failed, "Stone"); // an older server
        Assert.Same(old, AnswerNames.Local(old, InKorean));
    }

    [Fact]
    public void The_panel_s_values_that_are_sentences_get_the_names_too_and_the_others_stay()
    {
        var data = new ShaperArgs().Set("cost.summary", "Stone ×2").Set("cost.missing", "Stone (need 2)").Set("cost.error", "Stone!")
            .Set(KilnShaper.Site.SiteArgs.ResultBill, "Stone ×3").Set(KilnShaper.Site.SiteArgs.ResultRefusal, "No Stone").Set("file", "Stone").Set("cost.ok", true);
        var result = new ShaperResult(1, "set", true, 0, 0, "Materials: Stone ×2.", data, [new("Stone", StoneItem)]);
        var local = AnswerNames.Local(result, InKorean);
        Assert.Equal("Materials: 돌 ×2.", local.Text);
        Assert.Equal(["돌 ×2", "돌 (need 2)", "돌!", "돌 ×3", "No 돌", "Stone", "1"], local.Data.Items.Select(p => p.Value));
        Assert.Equal(data.Items.Select(p => p.Key), local.Data.Items.Select(p => p.Key));
        Assert.Equal("Stone ×2", data.Get("cost.summary")); // hosting: the server half may still hold these
    }

    [Fact]
    public void Shaper_s_client_half_says_answers_with_the_player_s_names()
    {
        using var kiln = new KilnHarness();
        var config = kiln.Run(() => Config.Register<ShaperClientSettings>(ConfigKind.Client, "answer-names-tests"));
        using var client = kiln.Run(() => new ShaperClient(null!, new Transport(), config) { ItemName = InKorean, Say = _ => { }, WarnLine = _ => { }, Post = a => a() });
        var said = new List<string>();
        client.Result += r => { said.Add(r.Text); said.Add(r.Data.GetString("cost.summary")); };
        client.Refusal += r => said.Add(r.Text);
        client.Receive(new ShaperResult(1, "set", true, 0, 0, "Materials: Stone ×2.", new ShaperArgs().Set("cost.summary", "Stone ×2"), [new("Stone", StoneItem)]));
        client.Receive(Refusal("Not enough Stone.", new AnswerName("Stone", StoneItem)));
        Assert.Equal(["Materials: 돌 ×2.", "돌 ×2", "Not enough 돌."], said);
    }

    private sealed class Transport : IShaperTransport
    {
        public bool CanSend => true;
        public void Hello(ShaperHello hello) { }
        public void Request(ShaperRequest request) { }
        public void Cancel(uint id) { }
    }

    // ---------------------------------------------------------------- the messages

    private static byte[] Bytes<T>(T message) where T : INetMessage<T>
    {
        var w = new NetWriter();
        message.Encode(w);
        return w.ToArray();
    }

    [Fact]
    public void The_names_trail_the_two_answers_and_an_answer_without_any_is_as_before()
    {
        var data = new ShaperArgs().Set("cost.ok", true);
        AnswerName[] names = [new("Stone Block", BlockItem), new("desert_sand", SandItem)];
        byte[] result = Bytes(new ShaperResult(5, "set", true, 8, 2, "Done.", data)), refusal = Bytes(new ShaperRefusal(5, "set", RefusalCode.Failed, "No."));
        // 1.7.2's layouts
        var w = new NetWriter();
        w.VarUInt(5).String("set").Bool(true).VarInt(8).VarInt(2).String("Done.");
        data.Encode(w);
        Assert.Equal(w.ToArray(), result);
        w = new NetWriter();
        w.VarUInt(5).String("set").Byte((byte)RefusalCode.Failed).String("No.");
        Assert.Equal(w.ToArray(), refusal);

        byte[] named = Bytes(new ShaperResult(5, "set", true, 8, 2, "Done.", data, names)), refused = Bytes(new ShaperRefusal(5, "set", RefusalCode.Failed, "No.", names));
        Assert.Equal(result, named[..result.Length]);   // an older game reads this much and leaves the rest
        Assert.Equal(refusal, refused[..refusal.Length]);
        var r = new NetReader(named);
        Assert.Equal(names, ShaperResult.Decode(ref r).Names);
        Assert.Equal(0, r.Remaining);
        r = new NetReader(refused);
        Assert.Equal(names, ShaperRefusal.Decode(ref r).Names);
        Assert.Equal(0, r.Remaining);
        r = new NetReader(result);                      // an older server's answer
        Assert.Null(ShaperResult.Decode(ref r).Names);
        r = new NetReader(refusal);
        Assert.Null(ShaperRefusal.Decode(ref r).Names);
    }

    [Fact]
    public void An_answer_carries_a_bounded_number_of_names()
    {
        var many = Enumerable.Range(1, 500).Select(i => new AnswerName("Item " + i, new((uint)i))).ToArray();
        var r = new NetReader(Bytes(Refusal("Too many.", many)));
        Assert.Equal(many[..AnswerNames.Max], ShaperRefusal.Decode(ref r).Names);
        var noted = new List<AnswerName>();
        foreach (var (name, item) in many) AnswerNames.Add(noted, name, item);
        Assert.Equal(AnswerNames.Max, noted.Count);
    }

    [Fact]
    public void A_number_or_a_material_without_an_item_is_no_name_to_replace()
    {
        var names = new List<AnswerName>();
        AnswerNames.Add(names, "26", StoneItem); // an unnamed material goes by its number, and the sentence has other numbers
        AnswerNames.Add(names, "", StoneItem);
        AnswerNames.Add(names, "Stone", default);
        AnswerNames.Add(names, new string('x', 200), StoneItem);
        Assert.Empty(names);
        AnswerNames.Add(names, "Stone", StoneItem);
        AnswerNames.Add(names, "Stone", BlockItem);
        Assert.Equal([new("Stone", StoneItem)], names);
    }

    // ---------------------------------------------------------------- the server's half

    private static readonly EntityId Ada = new(3);
    private const byte Stone = 128, Sand = 9, Ore = 40;

    private sealed class Bank : IMaterialBank
    {
        public long Have { get; set; }
        public bool? Unlocked { get; set; } = true;
        public bool Available => true;
        public double CostMultiplier(EntityId player) => 1;
        public IReadOnlyDictionary<byte, bool?> CheckUnlocks(EntityId player, IReadOnlyCollection<byte> materials) => materials.ToDictionary(m => m, _ => Unlocked);
        public bool TryResolveItem(byte material, string? language, out ItemId item, out string name)
        {
            (item, name) = material switch { Stone => (BlockItem, "Stone Block"), Sand => (SandItem, "Desert Sand"), _ => (default(ItemId), "") };
            return !item.IsNone;
        }
        public ItemId NamedAfter(byte material) => material == Ore ? OreItem : TryResolveItem(material, null, out var item, out _) ? item : default;
        public MaterialStockCheck CheckStock(EntityId player, CellBox box, bool admin, IReadOnlyList<MaterialRequirement> requirements)
        {
            var missing = requirements.Where(r => r.Required > Have).Select(r => new MaterialShortage(r.Material, r.Item, r.Name, r.Required, Have)).ToArray();
            return new(missing.Length == 0, missing);
        }
        public Task<MaterialChargeOutcome> ChargeAsync(EntityId player, CellBox box, bool admin, IReadOnlyList<MaterialRequirement> requirements, string? language) =>
            Task.FromResult(MaterialChargeOutcome.Charged(new(requirements, null)));
    }

    private sealed class Rig
    {
        public readonly FakeWorld World = new() { OccupancyFromVoxel = true };
        public readonly Bank Bank = new();
        private readonly RequestPipeline pipe;
        private uint id;

        public Rig(bool survival = true)
        {
            var settings = new ShaperServerSettings { RequireMaterials = survival };
            var permissions = new FakePermissions();
            permissions.Grant(Ada, ShaperNodes.Use, ShaperNodes.WaterFill);
            var registry = new OperationRegistry();
            var locator = new FakeLocator();
            locator.Positions[Ada.Value] = new WorldPosition(0, 0, 0);
            var services = new ShaperServices(World, new FakeGuard(), locator, () => settings, registry) { Materials = Bank, Water = new FakeWater() };
            registry.Discover(services);
            pipe = new RequestPipeline(services, new ShaperPolicy(permissions, () => settings), new FakeReplies());
            pipe.SetLanguage(Ada, "ko-kr");
        }

        /// <summary>As the panel asks, and what the player then reads.</summary>
        public async Task<(OperationOutcome Said, string Text, ShaperArgs Data)> Ask(string op, RequestFlags flags, params string[] words)
        {
            var parsed = KilnShaper.CommandLine.ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
            var said = await pipe.Submit(new(Ada, "p"), new(++id, parsed.Op, null, parsed.Args, parsed.Flags | flags));
            var local = AnswerNames.Local(new ShaperResult(id, op, said.Ok, 0, 0, said.Text, said.Data ?? new(), said.Names), InKorean);
            return (said, local.Text, local.Data);
        }

        public async Task Select()
        {
            Assert.True((await Ask("pos1", 0, "0,0,0")).Said.Ok);
            Assert.True((await Ask("pos2", 0, "1,1,1")).Said.Ok);
        }
    }

    [Fact]
    public async Task What_an_edit_costs_and_what_is_missing_reads_in_the_player_s_language()
    {
        var rig = new Rig();
        await rig.Select();
        var shortOf = await rig.Ask("set", RequestFlags.Preview, $"{Stone}");
        Assert.Contains("Stone Block", shortOf.Said.Text); // the server's own words: what an older game shows
        Assert.Contains("돌 블록", shortOf.Text);
        Assert.DoesNotContain("Stone", shortOf.Text);
        Assert.StartsWith("돌 블록 ×8", shortOf.Data.GetString("cost.summary"));
        Assert.StartsWith("돌 블록 (", shortOf.Data.GetString("cost.missing"));
        var refused = await rig.Ask("set", 0, $"{Stone}");
        Assert.Equal(RefusalCode.InsufficientMaterials, refused.Said.Code);
        Assert.Contains("돌 블록", refused.Text);
        rig.Bank.Have = 100;
        var enough = await rig.Ask("set", RequestFlags.Preview, $"{Sand}");
        Assert.Contains("사막 모래 ×8", enough.Text);
    }

    [Fact]
    public async Task A_locked_material_and_one_without_a_block_are_named_too()
    {
        ShaperMaterials.Use(MaterialNameSet.From([new(Ore, false, "TerrainCopperOre", "Copper Ore", false)]));
        ShaperMaterials.Wire();
        var rig = new Rig();
        await rig.Select();
        var noBlock = await rig.Ask("set", 0, $"{Ore}");
        Assert.Contains("copper_ore", noBlock.Said.Text);
        Assert.Contains("구리 광석", noBlock.Text);
        Assert.Contains("#40", noBlock.Text);
        rig.Bank.Unlocked = false;
        Assert.Contains("돌 블록", (await rig.Ask("set", 0, $"{Stone}")).Text);
        rig.Bank.Unlocked = null;
        Assert.Contains("돌 블록", (await rig.Ask("set", RequestFlags.Preview, $"{Stone}")).Data.GetString("cost.error"));
    }

    [Fact]
    public async Task Changing_a_material_into_water_names_it_and_the_typed_command_keeps_the_typed_name()
    {
        ShaperMaterials.Use(MaterialNameSet.From([new(Sand, false, "TerrainSandDesert", "Desert Sand", false)]));
        ShaperMaterials.Wire();
        var rig = new Rig(survival: false);
        await rig.Select();
        rig.World.Cells[new(0, 0, 0)] = Voxel.Of(Sand, 255);
        var preview = await rig.Ask("replace", RequestFlags.Preview, $"{Sand}", "water");
        Assert.True(preview.Said.Ok, preview.Said.Text);
        Assert.Contains("desert_sand", preview.Said.Text); // chat gets this: the word commands take
        Assert.Contains("사막 모래", preview.Text);
        Assert.DoesNotContain("desert_sand", preview.Text);
    }

    [Theory]
    [InlineData("brush", "kind=add", "size=2", "material=128", "at=4,4,4")]
    [InlineData("line", "128", "thickness=3")]
    public async Task An_edit_that_works_on_an_area_of_its_own_names_its_materials_too(string op, params string[] words)
    {
        var rig = new Rig();
        await rig.Select();
        for (int x = 0; x < 2; x++) for (int z = 0; z < 2; z++) rig.World.Cells[new(x, 0, z)] = Voxel.Of(Sand, 255);
        var refused = await rig.Ask(op, 0, words);
        Assert.Equal((RefusalCode.InsufficientMaterials, true), (refused.Said.Code, refused.Said.Text.Contains("Stone Block")));
        Assert.Contains("돌 블록", refused.Text);
        Assert.DoesNotContain("Stone", refused.Text);
    }

    [Fact]
    public async Task The_brush_s_settings_name_its_materials()
    {
        ShaperMaterials.Use(MaterialNameSet.From([new(Sand, false, "TerrainSandDesert", "Desert Sand", false)]));
        ShaperMaterials.Wire();
        var brush = await new Rig(survival: false).Ask("brush", 0, "paint", "size=4", $"pattern={Sand}", "brush.set=1");
        Assert.True(brush.Said.Ok, brush.Said.Text);
        Assert.Contains("desert_sand", brush.Said.Text);
        Assert.Contains("사막 모래", brush.Text);
    }
}
