using Kiln;
using KilnShaper.Chests;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

public sealed class ChestsPipelineTests
{
    private readonly ChestsOperationsTests.WorldFake world = new();
    private readonly FakeGuard guard = new();
    private readonly FakePermissions permissions = new();
    private readonly ShaperServerSettings settings = new();
    private readonly ChestsOperationsTests.ChestFake backend = new();
    private readonly RequestPipeline pipeline;
    private readonly EntityId player = new(7);

    public ChestsPipelineTests()
    {
        var registry = new OperationRegistry();
        registry.Register(new ChestOperation(backend));
        registry.Register(new ChestListOperation(backend));
        registry.Register(new ChestCatalogOperation(backend));
        registry.Register(new ChestGetOperation(backend));
        registry.Register(new ChestJumpOperation(backend));
        pipeline = new(new ShaperServices(world, guard, new FakeLocator(), () => settings, registry),
            new ShaperPolicy(permissions, () => settings), new FakeReplies());
    }
    private Task<OperationOutcome> Apply(WorldPosition? hit = null) => pipeline.Submit(new(player, "Builder"), new(1, "chest", null,
        new ChestDraft { Loot = "supplies" }.ToArgs().Set("action", "apply").Set("x", hit?.X ?? 1d)
            .Set("y", hit?.Y ?? 2d).Set("z", hit?.Z ?? 3d), RequestFlags.None));
    private void Allow()
    {
        permissions.Grant(player, ShaperNodes.Use, ShaperNodes.Chests, ShaperNodes.Props);
        settings.Find("builder")!.Tabs.Add("Chests");
    }

    [Fact]
    public async Task No_permission_never_calls_the_chest_writer_and_admin_defaults_allow_it()
    {
        Assert.False((await Apply()).Ok);
        Assert.Null(backend.LastSet);
        permissions.Grant(player, ShaperNodes.Admin);
        Assert.True((await Apply()).Ok);
        Assert.NotNull(backend.LastSet);
    }
    [Fact]
    public async Task Chest_node_tab_and_no_props_are_independent_gates()
    {
        permissions.Grant(player, ShaperNodes.Use, ShaperNodes.Props);
        settings.Find("builder")!.Tabs.Add("Chests");
        Assert.False((await Apply()).Ok);
        Assert.Null(backend.LastSet);
        permissions.Grant(player, ShaperNodes.Chests);
        settings.Find("builder")!.Tabs.Remove("Chests");
        Assert.Equal(RefusalCode.TabNotAllowed, (await Apply()).Code);
        settings.Find("builder")!.Tabs.Add("Chests");
        settings.Find("builder")!.NoProps = true;
        Assert.Equal(RefusalCode.NoProps, (await Apply()).Code);
        Assert.Null(backend.LastSet);
    }
    [Fact]
    public async Task Apply_checks_the_server_resolved_chest_base_not_the_claimed_hit_position()
    {
        Allow();
        permissions.Grant(player, ShaperNodes.Bases);
        settings.Find("builder")!.OwnBasesOnly = true;
        guard.Bases.Add(new("Other base", new CellBox(0, 0, 0, 20, 20, 20), false, "You cannot build here."));
        var claimedHit = new WorldPosition(99, 99, 99);
        var refused = await Apply(claimedHit);
        Assert.Equal(RefusalCode.Base, refused.Code);
        Assert.Null(backend.LastSet);
        guard.Bases.Clear();
        Assert.Equal(RefusalCode.OutsideOwnBases, (await Apply(claimedHit)).Code);
        guard.Bases.Add(new("Own base", new CellBox(-10, 0, -10, 30, 30, 30), true, ""));
        Assert.True((await Apply(claimedHit)).Ok);
    }
    [Fact]
    public async Task Apply_checks_the_whole_chest_not_only_its_origin_cell()
    {
        Allow();
        permissions.Grant(player, ShaperNodes.Bases);
        // The chest's origin is cell (2,4,6); this neighbouring base starts two cells along x, under the chest's body.
        guard.Bases.Add(new("Neighbour", new CellBox(4, 0, 0, 10, 20, 20), false, "You cannot build here."));
        Assert.Equal(RefusalCode.Base, (await Apply()).Code);
        Assert.Null(backend.LastSet);
    }

    [Fact]
    public async Task Non_admins_only_list_get_and_jump_to_chests_where_they_may_build()
    {
        Allow();
        permissions.Grant(player, ShaperNodes.Bases);
        guard.Bases.Add(new("Other base", new CellBox(0, 0, 0, 20, 20, 20), false, "You cannot build here."));
        var caller = new ShaperCaller(player, "Builder");
        var list = await pipeline.Submit(caller, new(1, "chest-list", null, ShaperArgs.Empty, RequestFlags.None));
        Assert.True(list.Ok, list.Text);
        Assert.Equal(0, list.Data!.GetInt("total"));
        Assert.Empty(ChestWire.ReadPage<ChestListRow>(list.Data));
        Assert.False((await pipeline.Submit(caller, new(2, "chest-get", null, new ShaperArgs().Set("chest", 42), RequestFlags.None))).Ok);
        var jump = await pipeline.Submit(caller, new(3, "chest-jump", null, new ShaperArgs().Set("chest", 42), RequestFlags.None));
        Assert.False(jump.Ok);
        Assert.Null(backend.Jumped);

        // Own bases only: a chest outside every base is hidden too; one inside a base they may build in is shown.
        guard.Bases.Clear();
        settings.Find("builder")!.OwnBasesOnly = true;
        Assert.Equal(0, (await pipeline.Submit(caller, new(4, "chest-list", null, ShaperArgs.Empty, RequestFlags.None))).Data!.GetInt("total"));
        guard.Bases.Add(new("Own base", new CellBox(-10, 0, -10, 30, 30, 30), true, ""));
        Assert.Equal(1, (await pipeline.Submit(caller, new(5, "chest-list", null, ShaperArgs.Empty, RequestFlags.None))).Data!.GetInt("total"));
        Assert.True((await pipeline.Submit(caller, new(6, "chest-jump", null, new ShaperArgs().Set("chest", 42), RequestFlags.None))).Ok);

        // Admins are unaffected.
        guard.Bases.Clear();
        guard.Bases.Add(new("Other base", new CellBox(0, 0, 0, 20, 20, 20), false, "You cannot build here."));
        permissions.Grant(player, ShaperNodes.Admin);
        Assert.Equal(1, (await pipeline.Submit(caller, new(7, "chest-list", null, ShaperArgs.Empty, RequestFlags.None))).Data!.GetInt("total"));
        Assert.True((await pipeline.Submit(caller, new(8, "chest-get", null, new ShaperArgs().Set("chest", 42), RequestFlags.None))).Ok);
    }

    [Theory]
    [InlineData(2, false)] // half a metre under the chest's foot: Kiln still counts that
    [InlineData(1, true)]
    public async Task A_new_chest_right_over_another_players_base_is_refused_in_the_preview_too(int top, bool goes)
    {
        Allow();
        permissions.Grant(player, ShaperNodes.Bases);
        guard.Found("Bob's base", new CellBox(-10, -10, -10, 30, top + 11, 30), mine: false);
        var args = new ChestDraft { Look = "box", Loot = "supplies" }.ToArgs().Set("action", "place").Set("x", 1d).Set("y", 2d).Set("z", 3d);
        uint id = 20;
        foreach (var flags in new[] { RequestFlags.Preview, RequestFlags.None })
        {
            var r = await pipeline.Submit(new(player, "Builder"), new(id++, "chest", null, args, flags, 123));
            Assert.Equal(goes ? RefusalCode.None : RefusalCode.Base, r.Code);
        }
        Assert.Equal(goes ? 1 : 0, backend.Placements);
        Assert.True((await Apply()).Ok); // one that stands there already takes its loot: it isn't in the base
    }

    [Fact]
    public async Task Opening_the_tab_and_searching_does_not_use_up_a_limited_players_edit_budget()
    {
        Allow();
        settings.Find("builder")!.OperationsPerMinute = 20; // an edit burst of 4, as the "limited" group has
        var caller = new ShaperCaller(player, "Builder");
        uint id = 10;
        // Opening the tab: three pickers and the chest list; then a few searches and a chest loaded for editing.
        foreach (var kind in new[] { "looks", "loot", "items", "items", "items", "items" })
            Assert.True((await pipeline.Submit(caller, new(id++, "chest-catalog", null, new ShaperArgs().Set("kind", kind), RequestFlags.None))).Ok);
        Assert.True((await pipeline.Submit(caller, new(id++, "chest-list", null, ShaperArgs.Empty, RequestFlags.None))).Ok);
        Assert.True((await pipeline.Submit(caller, new(id++, "chest-get", null, new ShaperArgs().Set("chest", 42), RequestFlags.None))).Ok);
        var applied = await Apply();
        Assert.True(applied.Ok, applied.Text);
        Assert.NotNull(backend.LastSet);
    }

    [Fact]
    public async Task Read_pages_are_bounded_and_round_trip_the_common_protocol()
    {
        Allow();
        var result = await pipeline.Submit(new(player, "Builder"), new(2, "chest-list", null, ShaperArgs.Empty, RequestFlags.None));
        Assert.True(result.Ok, result.Text);
        Assert.Single(ChestWire.ReadPage<ChestListRow>(result.Data!));
        var writer = new NetWriter();
        result.Data!.Encode(writer);
        var reader = new NetReader(writer.ToArray());
        var copy = ShaperArgs.Decode(ref reader);
        Assert.Equal(42u, ChestWire.ReadPage<ChestListRow>(copy)[0].Chest);
    }
    [Theory]
    [InlineData("place")]
    [InlineData("apply")]
    [InlineData("edit")]
    [InlineData("clear")]
    public async Task Preview_is_accepted_without_any_chest_or_prop_writes_then_the_same_draft_applies(string action)
    {
        permissions.Grant(player, ShaperNodes.Admin);
        var args = new ChestDraft { Look = "box", Loot = "supplies" }.ToArgs().Set("action", action).Set("chest", 42)
            .Set("x", 1d).Set("y", 2d).Set("z", 3d);
        var request = new ShaperRequest(3, "chest", null, args, RequestFlags.Preview, 123);
        var preview = await pipeline.Submit(new(player, "Builder"), request);
        Assert.True(preview.Ok, preview.Text);
        Assert.Null(backend.LastSet);
        Assert.Equal(0, backend.Placements);
        Assert.Equal(0, backend.Clears);
        Assert.Equal(0, world.Groups);
        if (preview.Data!.GetLong("chest") != 0) args.Set("expected", preview.Data.GetLong("chest"));
        var applied = await pipeline.Submit(new(player, "Builder"), request with { Id = 4, Flags = RequestFlags.None });
        Assert.True(applied.Ok, applied.Text);
    }

    [Fact]
    public async Task Command_positional_actions_and_case_normalized_keys_use_the_same_path()
    {
        permissions.Grant(player, ShaperNodes.Admin);
        var parsed = KilnShaper.CommandLine.ShaperCommandLine.Parse(["chest", "clear", "chest=42"], null, false, out var error);
        Assert.NotNull(parsed);
        var outcome = await pipeline.Submit(new(player, "Builder"), new(1, parsed.Op, null, parsed.Args, parsed.Flags));
        Assert.True(outcome.Ok, outcome.Text);
        Assert.Equal(1, backend.Clears);
        parsed = KilnShaper.CommandLine.ShaperCommandLine.Parse(["chest", "action=edit", "chest=42", "loot=supplies", "lockItem=20", "lockAmount=3", "lockMode=1"], null, false, out error);
        Assert.NotNull(parsed);
        outcome = await pipeline.Submit(new(player, "Builder"), new(2, parsed.Op, null, parsed.Args, parsed.Flags));
        Assert.True(outcome.Ok, outcome.Text);
        Assert.Equal(new ItemId(20), backend.Policy!.Lock!.Item);
        Assert.Equal(3, backend.Policy.Lock.Amount);
        Assert.Equal(LootChestLockMode.Repeating, backend.Policy.Lock.Mode);
    }

    [Fact]
    public void Picker_pages_cannot_exceed_argument_or_text_limits()
    {
        var rows = Enumerable.Range(0, 200).Select(i => new ChestPickerRow(i.ToString(), "Item " + i, (uint)i));
        var result = ChestWire.Page(rows, new ShaperArgs().Set("page", 1), "Done");
        Assert.True(result.Ok);
        Assert.Equal(12, ChestWire.ReadPage<ChestPickerRow>(result.Data!).Count);
        Assert.True(result.Data!.Count <= ShaperProtocol.MaxArgs);
        Assert.All(result.Data.Items, pair => Assert.True(System.Text.Encoding.UTF8.GetByteCount(pair.Value) <= ShaperProtocol.MaxText));
        Assert.False(ChestWire.Page(rows, new ShaperArgs().Set("page", long.MaxValue), "Done").Ok);
    }
}
