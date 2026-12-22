using System.Text.RegularExpressions;
using Kiln;
using KilnShaper.Chests;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>What the prop and chest tools say about players' belongings: what a restart keeps (DATA-3), what a move loses, and
/// where a set-up loot chest is cleared (PLAY-7).</summary>
public sealed class ObjectsWordsTests
{
    private const string Outside = "outside a base: the game removes";
    private readonly PropsFixture f = new();
    private readonly FakeGuard guard = new();
    private readonly ShaperServerSettings settings = new();
    private readonly ShaperServices services;

    public ObjectsWordsTests()
    {
        services = new ShaperServices(f.World, guard, new FakeLocator(), () => settings, new OperationRegistry());
        // The base covers x 0 to 10 m (0.5 m cells).
        guard.Bases.Add(new("Ada's base", new(0, 0, 0, 20, 40, 40), true, ""));
    }

    private async Task<OperationOutcome> Run(IShaperOperation op, ShaperArgs args, ISelection? selection = null, RequestFlags flags = 0)
    {
        var plain = f.Context(op.Id, args, flags, selection);
        var ctx = new OperationContext(plain.Caller, plain.Request, plain.State, f.World, plain.Grant, selection, null, null, default, services,
            async () => await Task.Yield()) { Edit = plain.Edit };
        op.Footprint(ctx, out var refusal);
        return refusal ?? await op.RunAsync(ctx);
    }

    [Theory]
    [InlineData(5, false)]
    [InlineData(50, true)]
    public async Task Placing_a_prop_outside_a_base_says_that_it_goes_at_the_next_restart(double x, bool said)
    {
        var args = PropsFixture.Position(x, 2, 3).Set("template", "Prop_Chair");
        var ready = await Run(new PlacePropOperation(f.Props), args, flags: RequestFlags.Preview);
        var placed = await Run(new PlacePropOperation(f.Props), args);
        Assert.True(placed.Ok, placed.Text);
        Assert.Equal(said, ready.Text.Contains(Outside));
        Assert.Equal(said, placed.Text.Contains(Outside));
        if (said) Assert.Contains("1 object is outside a base: the game removes it at the next restart.", placed.Text);
    }

    [Fact]
    public async Task A_move_counts_only_the_objects_that_end_up_outside()
    {
        for (uint i = 0; i < 4; i++) f.Props.Live[new(10 + i)] = PropsFixture.Chair(new(10 + i), new(1 + i * 2, 2, 3)); // 1, 3, 5, 7
        var moved = await Run(new MovePropsOperation(f.Props), new ShaperArgs().Set("dx", 4), new CuboidSelection(new(0, 0, 0, 20, 20, 20)));
        Assert.True(moved.Ok, moved.Text);
        Assert.Contains("1 object is outside a base", moved.Text); // 5, 7, 9 and 11
        var removed = await Run(new DeletePropsOperation(f.Props), new ShaperArgs(), new CuboidSelection(new(0, 0, 0, 40, 20, 20)));
        Assert.True(removed.Ok, removed.Text);
        Assert.DoesNotContain(Outside, removed.Text);
    }

    [Theory]
    [InlineData(5, false)]
    [InlineData(50, true)]
    public async Task A_loot_chest_placed_outside_a_base_says_so_too(double x, bool said)
    {
        var args = PropsFixture.Position(x, 2, 3).Set("action", "place").Set("look", "box").Set("loot", "supplies");
        var placed = await Run(new ChestOperation(new ChestsOperationsTests.ChestFake()), args);
        Assert.True(placed.Ok, placed.Text);
        Assert.StartsWith("Loot chest placed.", placed.Text);
        Assert.Equal(said, placed.Text.Contains(Outside));
    }

    [Theory]
    [InlineData("prop-move", false, true)]
    [InlineData("prop-rotate", false, true)]
    [InlineData("prop-delete", false, true)]
    [InlineData("prop-duplicate", false, false)]
    [InlineData("prop-move", true, false)]
    [InlineData("prop-delete", true, true)]
    public async Task A_world_chest_nobody_opened_is_named_before_its_loot_is_lost(string id, bool copiesRoll, bool said)
    {
        settings.AllowPastedChestLoot = copiesRoll;
        var chest = PropsFixture.Chair(new(10), new(1, 2, 3));
        f.Props.Live[chest.Entity] = chest;
        f.Props.Unopened.Add(chest.Entity);
        PropEditOperation op = id switch { "prop-move" => new MovePropsOperation(f.Props), "prop-rotate" => new RotatePropsOperation(f.Props),
            "prop-delete" => new DeletePropsOperation(f.Props), _ => new DuplicatePropsOperation(f.Props) };
        var ready = await Run(op, new ShaperArgs().Set("dx", 1).Set("yaw", 90), new CuboidSelection(new(0, 0, 0, 20, 20, 20)), RequestFlags.Preview);
        Assert.True(ready.Ok, ready.Text);
        Assert.Equal(said, ready.Text.Contains("1 chest hasn't been opened yet"));
        Assert.Empty(f.Props.Placements);
    }

    [Fact]
    public async Task Putting_an_unopened_world_chest_down_elsewhere_says_what_it_loses()
    {
        var chest = PropsFixture.Chair(new(10), new(1, 2, 3));
        f.Props.Live[chest.Entity] = chest;
        f.Props.Unopened.Add(chest.Entity);
        var ready = await Run(new MovePropsOperation(f.Props), PropsFixture.Position(2, 2, 3).Set("entity", 10).Set("held", "token"), flags: RequestFlags.Preview);
        Assert.True(ready.Ok, ready.Text);
        Assert.Contains("1 chest hasn't been opened yet", ready.Text);
    }

    // OBJ-H: an area marked for something else refused edits that never look at it.
    [Fact]
    public void A_large_marked_area_counts_only_for_the_edit_that_uses_it()
    {
        var chair = PropsFixture.Chair(new(10), new(1, 2, 3));
        f.Props.Live[chair.Entity] = chair;
        var large = new CuboidSelection(new(0, 0, 0, 512, 512, 512)); // over the fixture's 4 million cells
        OperationFootprint Check(IShaperOperation op, ShaperArgs args, out OperationOutcome? refusal)
        {
            var ctx = f.Context(op.Id, args, selection: large);
            PropSelection.Set(ctx.State, [chair]);
            return op.Footprint(ctx, out refusal);
        }
        foreach (var (op, args) in new (IShaperOperation, ShaperArgs)[]
        {
            (new PlacePropOperation(f.Props), PropsFixture.Position(5, 2, 3).Set("template", "Prop_Chair")),
            (new MovePropsOperation(f.Props), new ShaperArgs().Set("entity", 10).Set("dx", 1)),
            (new MovePropsOperation(f.Props), new ShaperArgs().Set("picked", true).Set("dx", 1)),
            (new DuplicatePropsOperation(f.Props), PropsFixture.Position(2, 2, 3).Set("entity", 10).Set("held", "token")),
        })
        {
            var footprint = Check(op, args, out var refusal);
            Assert.True(refusal is null, op.Id + ": " + refusal?.Text);
            Assert.Equal(1, footprint.Cells);
        }
        Check(new MovePropsOperation(f.Props), new ShaperArgs().Set("dx", 1), out var tooLarge);
        Assert.Equal(RefusalCode.TooLarge, tooLarge?.Code);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ko")]
    public void No_text_sends_the_player_to_a_chests_tab_or_promises_that_props_outside_a_base_stay(string language)
    {
        foreach (string key in new[] { "props.identity.loot_chest_move", "props.identity.loot_chest_remove", "props.hands.loot_chest" })
        {
            string text = ShaperLocale.In(language, key);
            Assert.DoesNotContain("Chests tab", text);
            Assert.DoesNotContain("상자 탭", text);
            Assert.Contains(ShaperLocale.In(language, "panel.pages.chests.saved"), text);
            Assert.Contains(ShaperLocale.In(language, "chests.panel.title"), text);
        }
        foreach (string key in new[] { "props.panel.kept_note", "props.panel.kept_short", "panel.settings.kept_note" })
            Assert.Matches(new Regex("outside|기지 밖", RegexOptions.IgnoreCase), ShaperLocale.In(language, key));
    }

    [Fact]
    public void A_search_is_sent_once_when_the_typing_pauses()
    {
        var pause = new SearchPause();
        Assert.False(pause.Take(1000));
        for (long now = 1000; now < 2000; now += 100) { pause.Typed(now); Assert.False(pause.Take(now + 50)); }
        Assert.True(pause.Take(2200));
        Assert.False(pause.Take(2300));
        pause.Typed(3000);
        pause.Clear();
        Assert.False(pause.Take(4000));
    }
}
