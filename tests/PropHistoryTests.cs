using System.Numerics;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>SEC-4: undo and redo never give an object's item or a loot chest's loot twice. The world here keeps history as
/// Kiln's journal does: a placed object that is gone is skipped, and a removed one always comes back, under a new id.</summary>
public sealed class PropHistoryTests
{
    private const uint TableItem = 123;
    private readonly Journal world = new();
    private PropHistory History => world.History;

    private PlacedProp Table(double x) => world.Add("Prop_Table", x, TableItem);

    private int Items => world.Items;

    // What the player reads about objects without their item when they undo or redo.
    private static string Told(Action reverse)
    {
        var note = PropHistory.Listen();
        reverse();
        return note.Text("en");
    }

    [Fact]
    public void Undoing_a_move_whose_copy_was_taken_apart_brings_the_object_back_without_its_item()
    {
        var copy = world.Move(Table(1), 2);
        world.TakeApart(copy);
        string told = Told(() => world.Undo());
        var back = Assert.Single(world.Live.Values);
        Assert.Equal(1, back.Position.X);
        Assert.Equal(0u, back.ItemId);
        Assert.Contains("1 object", told);
        Assert.Equal("", Told(() => { })); // it was that undo's
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Two_players_who_moved_equal_objects_from_one_spot_each_hear_about_their_own(bool secondFirst)
    {
        var second = new Journal.Owner();
        var mine = world.Move(Table(1), 2);
        var theirs = world.Move(Table(1), 3, second);
        world.TakeApart(mine);
        world.TakeApart(theirs);
        Assert.Contains("1 object", Told(() => world.Undo(secondFirst ? second : null)));
        Assert.Contains("1 object", Told(() => world.Undo(secondFirst ? null : second)));
        Assert.Equal(0, Items);
    }

    [Fact]
    public void Of_two_equal_objects_only_the_one_that_was_taken_apart_comes_back_without_its_item()
    {
        var second = new Journal.Owner();
        world.TakeApart(world.Move(Table(1), 2));
        world.Move(Table(1), 3, second);
        Assert.Contains("1 object", Told(() => world.Undo()));
        Assert.Equal("", Told(() => world.Undo(second)));
        Assert.Equal(1, Items);
    }

    // Both undos wait for Kiln at once, and either may be let go first; Kiln tells what came back inside each call.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Two_undos_at_the_same_moment_each_tell_their_own_player(bool secondFirst)
    {
        EntityId ada = new(3), bo = new(4);
        var second = new Journal.Owner();
        world.TakeApart(world.Move(Table(1), 2));
        world.TakeApart(world.Move(Table(1), 3, second));
        world.TakeApart(world.Move(Table(1), 4, second)); // the second one's second undo

        var cells = new FakeWorld();
        var perms = new FakePermissions();
        foreach (var who in new[] { ada, bo }) perms.Grant(who, ShaperNodes.Use, ShaperNodes.Props);
        var settings = new ShaperServerSettings();
        var registry = new OperationRegistry();
        var services = new ShaperServices(cells, new FakeGuard(), new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        var pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());
        uint id = 0;
        Journal.Owner? turn = null;
        cells.HistoryThrows = _ => { world.Undo(turn); return null; };
        Task<OperationOutcome> Undo(EntityId who, Task wait)
        {
            cells.HistoryTurn = wait;
            return pipe.Submit(new ShaperCaller(who, "p", who.Value), new ShaperRequest(++id, "undo", null, new ShaperArgs(), RequestFlags.None, 0));
        }
        TaskCompletionSource one = new(), two = new();
        Task<OperationOutcome> first = Undo(ada, one.Task), other = Undo(bo, two.Task);
        Assert.False(first.IsCompleted || other.IsCompleted);
        foreach (bool theirs in new[] { secondFirst, !secondFirst })
        {
            turn = theirs ? second : null;
            (theirs ? two : one).SetResult();
            Assert.Contains("1 object came back without its item", (await (theirs ? other : first)).Text);
        }
        // The next one tells about its own object, and one that brings nothing back about none.
        turn = second;
        Assert.Contains("1 object came back without its item", (await Undo(bo, Task.CompletedTask)).Text);
        cells.HistoryThrows = null;
        Assert.DoesNotContain("without", (await Undo(bo, Task.CompletedTask)).Text);
        Assert.DoesNotContain("without", (await Undo(ada, Task.CompletedTask)).Text);
        Assert.Equal(0, Items);
    }

    [Fact]
    public void A_redo_of_someones_move_tells_them_too()
    {
        var second = new Journal.Owner();
        world.Move(Table(1), 2, second);
        world.Undo(second);
        world.TakeApart(world.Live.Values.Single());
        Assert.Contains("without", Told(() => world.Redo(second)));
    }

    [Fact]
    public void Undoing_and_redoing_a_move_keeps_the_item()
    {
        world.Move(Table(1), 2);
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal("", Told(() => world.Undo()));
            Assert.Equal((1, TableItem), Only());
            Assert.Equal("", Told(() => world.Redo()));
            Assert.Equal((2, TableItem), Only());
        }
    }

    [Fact]
    public void Redoing_a_move_whose_original_was_taken_apart_after_the_undo_gives_no_second_item()
    {
        world.Move(Table(1), 2);
        world.Undo();
        world.TakeApart(world.Live.Values.Single());
        world.Redo();
        Assert.Equal((2, 0u), Only());
    }

    [Fact]
    public void Two_moves_in_a_row_undone_after_the_last_copy_was_taken_apart_leave_no_item()
    {
        var second = world.Move(world.Move(Table(1), 2), 3);
        world.TakeApart(second);
        world.Undo();
        world.Undo();
        Assert.Equal(0, Items);
    }

    [Fact]
    public void Two_moves_in_a_row_undone_and_redone_keep_exactly_one_item()
    {
        world.Move(world.Move(Table(1), 2), 1);
        world.Undo(); Assert.Equal((2, TableItem), Only());
        world.Undo(); Assert.Equal((1, TableItem), Only());
        world.Redo(); Assert.Equal((2, TableItem), Only());
        world.Redo(); Assert.Equal((1, TableItem), Only());
    }

    [Fact]
    public void A_copy_removed_and_brought_back_still_counts_for_the_move_before_it()
    {
        var copy = world.Move(Table(1), 2);
        world.Remove(copy);
        world.Undo();
        Assert.Equal((2, TableItem), Only());
        world.Undo();
        Assert.Equal((1, TableItem), Only());
    }

    [Fact]
    public void A_copy_removed_brought_back_and_then_taken_apart_leaves_no_item()
    {
        var copy = world.Move(Table(1), 2);
        world.Remove(copy);
        world.Undo();
        world.TakeApart(world.Live.Values.Single());
        world.Undo();
        Assert.Equal(0, Items);
    }

    [Fact]
    public void Removing_the_object_between_two_undone_moves_keeps_the_item()
    {
        world.Move(world.Move(Table(1), 2), 3);
        world.Undo();
        world.Remove(world.Live.Values.Single());
        world.Undo(); Assert.Equal((2, TableItem), Only());
        world.Undo(); Assert.Equal((1, TableItem), Only());
        Assert.Equal(0, world.Cleared);
    }

    [Fact]
    public void A_copy_someone_changed_stays_and_only_one_of_the_two_gives_the_item()
    {
        var copy = world.Move(Table(1), 2);
        world.Live[copy.Entity] = copy with { Position = new(9, 2, 3) }; // Kiln leaves a changed object alone
        world.Undo();
        Assert.Equal(2, world.Live.Count);
        Assert.Equal(1, Items);
        Assert.Equal(TableItem, world.Live[copy.Entity].ItemId);
    }

    [Fact]
    public void A_removal_undone_gives_the_item_back_even_where_a_moved_object_once_stood()
    {
        world.Move(Table(1), 2);
        var another = Table(1); // someone builds another table on the free spot
        world.Remove(another);
        world.Undo();
        Assert.Equal(2, Items);
        world.Undo();
        Assert.Equal(2, Items);
    }

    [Fact]
    public void Removing_undoing_and_redoing_without_a_move_never_touches_the_item()
    {
        world.Remove(Table(1));
        for (int i = 0; i < 3; i++)
        {
            world.Undo(); Assert.Equal((1, TableItem), Only());
            world.Redo(); Assert.Empty(world.Live);
        }
        Assert.Equal(0, world.Cleared);
    }

    [Fact]
    public void When_the_world_refuses_the_change_the_second_object_goes_instead()
    {
        world.RefuseClear = true;
        world.TakeApart(world.Move(Table(1), 2));
        world.Undo();
        Assert.Empty(world.Live);
        Assert.Single(world.Logged);
    }

    [Fact]
    public void An_opened_loot_chest_comes_back_opened()
    {
        var chest = world.Add("LootChest_Test", 1, 0);
        world.Rolled.Add(chest.Entity);
        world.Remove(chest);
        world.Undo();
        Assert.Equal([world.Live.Values.Single().Entity], world.Suppressed);
    }

    [Fact]
    public void An_unopened_loot_chest_keeps_its_loot_after_undo_until_someone_opens_it()
    {
        world.Remove(world.Add("LootChest_Test", 1, 0));
        world.Undo();
        Assert.Empty(world.Suppressed);
        world.Rolled.Add(world.Live.Values.Single().Entity); // opened and emptied
        History.Watch();
        world.Redo();
        world.Undo();
        Assert.Equal([world.Live.Values.Single().Entity], world.Suppressed);
    }

    [Fact]
    public void Other_edits_and_a_new_world_leave_nothing_behind()
    {
        world.TakeApart(world.Move(Table(1), 2));
        History.Reversed(BuildEditKind.Transaction, "Move", [new(900)], []);
        History.Reset();
        world.Undo();
        Assert.Equal(1, Items); // a new world has no history from the old one; nothing is matched by mistake
    }

    [Fact]
    public async Task Moving_and_turning_tell_the_history_which_copy_belongs_to_which_object()
    {
        foreach (string id in new[] { "prop-move", "prop-rotate" })
        {
            var f = new PropsFixture();
            var table = PropsFixture.Chair(new(10), new(1, 2, 3)) with { ItemId = TableItem };
            f.Props.Live[table.Entity] = table;
            PropEditOperation op = id == "prop-move" ? new MovePropsOperation(f.Props) : new RotatePropsOperation(f.Props);
            var ctx = f.Context(id, new ShaperArgs().Set("dx", 1).Set("yaw", 15), selection: new CuboidSelection(new(0, 0, 0, 8, 8, 8)));
            op.Footprint(ctx, out var refusal);
            Assert.Null(refusal);
            Assert.True((await op.RunAsync(ctx)).Ok);
            var (before, copy) = Assert.Single(f.Props.Moves);
            Assert.Equal(table, before);
            Assert.Equal(f.Props.Live.Values.Single(), copy);
        }
    }

    [Fact]
    public async Task A_put_down_tells_the_history_too_and_a_copy_does_not()
    {
        var f = new PropsFixture();
        var table = PropsFixture.Chair(new(10), new(1, 2, 3)) with { ItemId = TableItem };
        f.Props.Live[table.Entity] = table;
        foreach (PropEditOperation op in new PropEditOperation[] { new DuplicatePropsOperation(f.Props), new MovePropsOperation(f.Props) })
        {
            var ctx = f.Context(op.Id, PropsFixture.Position(5, 2, 3).Set("entity", 10).Set("held", "t1"));
            op.Footprint(ctx, out var refusal);
            Assert.True((refusal ?? await op.RunAsync(ctx)).Ok, refusal?.Text);
            Assert.Equal(op.Id == "prop-move" ? 1 : 0, f.Props.Moves.Count);
        }
    }

    private (double X, uint Item) Only() => (world.Live.Values.Single().Position.X, world.Live.Values.Single().ItemId);

    // Two moves in a row, then the object is taken apart: Kiln takes a brought back object away again by its place alone,
    // whatever item it has, so the item must stay with whoever took it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void However_far_a_moved_object_is_undone_its_item_is_there_once(bool worldIsSlow)
    {
        for (int undos = 0; undos <= 3; undos++)
        {
            var w = new Journal { SlowWrites = worldIsSlow };
            var last = w.Move(w.Move(w.Move(w.Add("Prop_Table", 1, TableItem), 2), 3), 4);
            for (int i = 0; i < undos; i++) w.Undo();
            w.Settle();
            Assert.Equal(1, w.Items);
            w.TakeApart(w.Live.Values.Single());
            for (int i = undos; i < 3; i++) w.Undo();
            w.Settle();
            Assert.Equal(0, w.Items);
            for (int i = 0; i < 3; i++) w.Redo();
            w.Settle();
            Assert.Equal(0, w.Items);
            for (int i = 0; i < 3; i++) w.Undo();
            w.Settle();
            Assert.Equal(0, w.Items);
        }
    }

    [Fact]
    public void Undone_twice_then_taken_apart_then_redone_twice_gives_no_second_item()
    {
        world.Move(world.Move(Table(1), 2), 3);
        world.Undo();
        world.Undo();
        world.TakeApart(world.Live.Values.Single());
        world.Redo();
        Assert.Equal(0, Items);
        world.Redo();
        Assert.Equal(0, Items);
    }

    [Fact]
    public void An_object_moved_to_where_an_equal_one_was_removed_costs_neither_its_item()
    {
        world.Remove(Table(2));
        world.Move(Table(1), 2);
        world.Undo();
        Assert.Equal((1, TableItem), Only());
        world.Undo();
        Assert.Equal(2, Items);
        world.Redo();
        world.Redo();
        Assert.Equal((2, TableItem), Only());
        Assert.Equal(0, world.Cleared);
    }

    [Fact]
    public void Two_players_with_equal_objects_on_one_spot_each_get_their_own_back()
    {
        var second = new Journal.Owner();
        world.Move(Table(1), 2);
        world.Move(Table(1), 5, second);
        world.Undo();
        Assert.Equal(2, Items);
        world.Undo(second);
        Assert.Equal(2, Items);
        world.Redo();
        world.Redo(second);
        Assert.Equal(2, Items);
        Assert.Equal([2.0, 5.0], world.Live.Values.Select(p => p.Position.X).Order());
        Assert.Equal(0, world.Cleared);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Only_the_player_whose_moved_object_was_taken_apart_goes_without(bool secondUndoesFirst)
    {
        var second = new Journal.Owner();
        world.TakeApart(world.Move(Table(1), 2));
        world.Move(Table(1), 5, second);
        world.Undo(secondUndoesFirst ? second : null);
        Assert.Equal(1, Items);
        world.Undo(secondUndoesFirst ? null : second);
        Assert.Equal(1, Items);
        Assert.Equal(1, world.Cleared);
    }

    [Fact]
    public void A_moved_object_removed_since_isnt_mixed_up_with_another_players_equal_one()
    {
        var second = new Journal.Owner();
        world.Move(Table(1), 2);
        world.Remove(world.Move(Table(1), 5, second), second);
        world.Undo();
        Assert.Equal(1, Items);
        world.Undo(second);
        Assert.Equal(2, Items);
        world.Undo(second);
        Assert.Equal(2, Items);
        Assert.Equal(0, world.Cleared);
    }

    [Fact]
    public void A_removal_by_one_player_doesnt_pay_for_a_move_by_another()
    {
        var second = new Journal.Owner();
        world.TakeApart(world.Move(Table(1), 2, second));
        world.Remove(Table(1));
        world.Undo(second); // its object was taken apart: this one comes back without an item
        Assert.Equal((1, 0u), Only());
        world.Undo();
        Assert.Equal(1, Items);
    }

    [Fact]
    public void A_stack_of_equal_objects_loses_only_the_item_that_was_taken()
    {
        var copies = world.MoveAll([Table(1), Table(1), Table(1)], 1);
        world.TakeApart(copies[1]);
        world.Undo();
        Assert.Equal(3, world.Live.Count);
        Assert.Equal(2, Items);
        world.Redo();
        Assert.Equal(2, Items);
    }

    [Fact]
    public void A_row_moved_to_its_neighbours_places_keeps_every_item()
    {
        world.MoveAll([Table(1), Table(2), Table(3)], 1);
        for (int i = 0; i < 2; i++)
        {
            world.Undo();
            Assert.Equal([1.0, 2.0, 3.0], world.Live.Values.Select(p => p.Position.X).Order());
            Assert.Equal(3, Items);
            world.Redo();
            Assert.Equal([2.0, 3.0, 4.0], world.Live.Values.Select(p => p.Position.X).Order());
            Assert.Equal(3, Items);
        }
        Assert.Equal(0, world.Cleared);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_moved_object_another_player_removed_gives_its_item_once_whoever_undoes_first(bool removerFirst)
    {
        var second = new Journal.Owner();
        world.Remove(world.Move(Table(1), 2), second);
        world.Undo(removerFirst ? second : null);
        Assert.Equal(1, Items);
        world.Undo(removerFirst ? null : second);
        Assert.Equal(1, Items);
    }

    [Fact]
    public void A_copy_that_its_own_edit_took_away_again_leaves_nothing_behind()
    {
        world.Move(Table(1), 2);
        world.PlaceAndWithdraw(1);
        world.TakeApart(world.Live.Values.Single());
        world.Undo();
        Assert.Equal((1, 0u), Only());
    }

    [Fact]
    public void An_unopened_loot_chest_isnt_taken_for_an_opened_one_that_stood_there()
    {
        var opened = world.Add("LootChest_Test", 1, 0);
        world.Rolled.Add(opened.Entity);
        world.Remove(opened);
        world.Remove(world.Add("LootChest_Test", 1, 0));
        world.Undo();
        Assert.Empty(world.Suppressed);
        world.Undo();
        Assert.Single(world.Suppressed);
    }

    [Fact]
    public void An_opened_chest_moved_away_comes_back_opened_after_another_stood_on_its_spot()
    {
        var opened = world.Add("LootChest_Test", 2, 0);
        world.Rolled.Add(opened.Entity);
        world.Move(opened, 5);
        world.Move(world.Add("LootChest_Test", 1, 0), 2);
        world.Undo();
        Assert.Empty(world.Suppressed);
        world.Undo();
        Assert.Equal(2, world.Live[Assert.Single(world.Suppressed)].Position.X);
    }

    [Fact]
    public void Removals_that_were_undone_never_push_out_one_that_still_counts()
    {
        world.TakeApart(world.Move(Table(1), 2));
        var chair = Table(3);
        for (int i = 0; i < PropHistory.MaxRemembered; i++)
        {
            world.Remove(chair, new Journal.Owner());
            History.Reversed(BuildEditKind.Undo, "undo Remove", [world.PutBack(chair).Entity], []);
            chair = world.Live.Values.Single(p => p.Position.X == 3);
        }
        world.Undo();
        Assert.Equal(1, Items); // the chair's; the moved table's was taken
    }

    /// <summary>Kiln refuses a write its manifest doesn't list, and undo would then take the whole object away.</summary>
    [Fact]
    public void The_built_mod_may_take_an_item_off_an_object()
    {
        var built = Directory.GetFiles(Path.Combine(TuningTests.FindRoot(), "bin"), "kiln.mod.json", SearchOption.AllDirectories);
        Assert.NotEmpty(built);
        Assert.All(built, file =>
        {
            using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
            Assert.Contains("UsedItem", manifest.RootElement.GetProperty("writes").EnumerateArray().Select(w => w.GetString()));
        });
    }

    /// <summary>The histories of a few players over one world, with Kiln's rules for props (Journal.cs, JournalStates.cs):
    /// an object an entry placed goes only while it is as it was placed, but one that an undo or redo put back since goes by
    /// its kind and place alone, whatever its item.</summary>
    private sealed class Journal : IPropHistoryHost
    {
        private sealed record Entry(string Label, List<PlacedProp> Placed, List<PlacedProp> Removed);
        public sealed class Owner
        {
            internal readonly Stack<object> Undo = new(), Redo = new();
            public EntityId Player { get; init; } = Journal.Player;
        }
        /// <summary>Whose edits these are when a test names nobody.</summary>
        public static readonly EntityId Player = new(9001);
        public readonly Dictionary<EntityId, PlacedProp> Live = [];
        public readonly HashSet<EntityId> Rolled = [];
        public readonly List<EntityId> Suppressed = [];
        public readonly List<string> Logged = [];
        /// <summary>A write lands a tick later (<see cref="Settle"/>), as in the game.</summary>
        public bool SlowWrites;
        public bool RefuseClear;
        public int Cleared;
        public PropHistory History { get; }
        private readonly Owner first = new();
        private readonly Dictionary<EntityId, EntityId> alias = [];
        private readonly List<(EntityId Entity, TaskCompletionSource<bool> Done)> writes = [];
        private uint next = 1;

        public Journal() => History = new(this) { Log = Logged.Add };

        /// <summary>The items the world still gives when everything in it is taken apart.</summary>
        public int Items => Live.Values.Count(PropHistory.GivesItem);

        private static BuildOptions Options(string label, Owner? by) => new()
        {
            Label = label,
            Actor = by?.Player ?? Player,
            Transaction = (BuildTransaction)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(BuildTransaction)),
        };

        public PlacedProp Add(string name, double x, uint item)
        {
            var p = new PlacedProp(new(next++), name == "Prop_Table" ? PropsCatalogueTests.ChairId : Guid.Parse("11111111-2222-3333-4444-555555555555"),
                name, new(x, 2, 3), Quaternion.Identity, Vector3.One, item, TemplateKind.Prop, PropFlags.Placed);
            return Live[p.Entity] = p;
        }

        public PlacedProp Move(PlacedProp p, double x, Owner? by = null) => MoveAll([p], x - p.Position.X, by)[0];

        public List<PlacedProp> MoveAll(List<PlacedProp> props, double dx, Owner? by = null)
        {
            var edit = Options("Move", by);
            var copies = new List<PlacedProp>();
            foreach (var p in props)
            {
                var copy = Add(p.TemplateName, p.Position.X + dx, p.ItemId);
                History.Placed(copy.Entity, copy, edit);
                Take(p, edit);
                History.Moved(p, copy);
                copies.Add(copy);
            }
            Did(by, new("Move", copies, props));
            return copies;
        }

        public void Remove(PlacedProp p, Owner? by = null)
        {
            Take(p, Options("Remove", by));
            Did(by, new("Remove", [], [p]));
        }

        /// <summary>A move whose original couldn't go: its copy went again, and Kiln records neither.</summary>
        public void PlaceAndWithdraw(double x)
        {
            var edit = Options("Move", null);
            var copy = Add("Prop_Table", x, TableItem);
            History.Placed(copy.Entity, copy, edit);
            Take(copy, edit);
        }

        /// <summary>By hand: no history, and the player has the item.</summary>
        public void TakeApart(PlacedProp p) => Live.Remove(p.Entity);

        private void Did(Owner? by, Entry e) { by ??= first; by.Undo.Push(e); by.Redo.Clear(); }
        private void Take(PlacedProp p, BuildOptions edit) { bool rolled = History.Rolled(p); Live.Remove(p.Entity); History.Removed(p, rolled, edit); }

        public void Undo(Owner? by = null) => Reverse((by ?? first).Undo, (by ?? first).Redo, BuildEditKind.Undo);
        public void Redo(Owner? by = null) => Reverse((by ?? first).Redo, (by ?? first).Undo, BuildEditKind.Redo);

        public PlacedProp PutBack(PlacedProp p)
        {
            var again = p with { Entity = new(next++) };
            alias[p.Entity] = again.Entity;
            return Live[again.Entity] = again;
        }

        private PlacedProp? PlacedNow(PlacedProp p)
        {
            if (Live.TryGetValue(p.Entity, out var own)) return own == p ? own : null; // changed since
            var id = p.Entity;
            while (!Live.ContainsKey(id) && alias.TryGetValue(id, out var later)) id = later;
            return Live.TryGetValue(id, out var now) && now.Template == p.Template && now.Position == p.Position ? now : null;
        }

        private void Reverse(Stack<object> from, Stack<object> to, BuildEditKind kind)
        {
            var e = (Entry)from.Pop();
            var inverse = new Entry(e.Label, [], []);
            foreach (var p in e.Placed)
            {
                if (PlacedNow(p) is not { } now) continue;
                Live.Remove(now.Entity);
                inverse.Removed.Add(now);
            }
            foreach (var p in e.Removed) inverse.Placed.Add(PutBack(p));
            to.Push(inverse);
            History.Reversed(kind, (kind == BuildEditKind.Undo ? "undo " : "redo ") + e.Label,
                inverse.Placed.Select(p => p.Entity).ToArray(), inverse.Removed.Select(p => p.Entity).ToArray());
        }

        public PlacedProp? Get(EntityId entity) => Live.GetValueOrDefault(entity);
        public bool LootRolled(EntityId entity) => Rolled.Contains(entity);
        public Task<bool> ClearItem(EntityId entity)
        {
            if (!SlowWrites) return Task.FromResult(Clear(entity));
            var done = new TaskCompletionSource<bool>();
            writes.Add((entity, done));
            return done.Task;
        }
        private bool Clear(EntityId entity)
        {
            if (RefuseClear || !Live.TryGetValue(entity, out var p)) return false;
            Cleared++;
            Live[entity] = p with { ItemId = 0 };
            return true;
        }
        public void Settle()
        {
            foreach (var (entity, done) in writes.ToArray()) done.SetResult(Clear(entity));
            writes.Clear();
        }
        public Task<bool> SuppressLoot(EntityId entity) { Suppressed.Add(entity); return Task.FromResult(true); }
        public bool RemoveUnchangedEmptyProp(EntityId entity) => Live.Remove(entity);
    }
}
