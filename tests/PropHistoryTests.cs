using System.Numerics;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Selections;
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

    /// <summary>The items the world still gives when everything in it is taken apart.</summary>
    private int Items => world.Live.Values.Count(PropHistory.GivesItem);

    [Fact]
    public void Undoing_a_move_whose_copy_was_taken_apart_brings_the_object_back_without_its_item()
    {
        var copy = world.Move(Table(1), 2);
        world.TakeApart(copy);
        world.Undo();
        var back = Assert.Single(world.Live.Values);
        Assert.Equal(1, back.Position.X);
        Assert.Equal(0u, back.ItemId);
        Assert.Contains("without", History.TakeNote("en"));
        Assert.Equal("", History.TakeNote("en"));
    }

    [Fact]
    public void Undoing_and_redoing_a_move_keeps_the_item()
    {
        world.Move(Table(1), 2);
        for (int i = 0; i < 3; i++)
        {
            world.Undo();
            Assert.Equal((1, TableItem), Only());
            world.Redo();
            Assert.Equal((2, TableItem), Only());
        }
        Assert.Equal("", History.TakeNote("en"));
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
        History.Reversed(BuildEditKind.Transaction, [new(900)], []);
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

    /// <summary>One player's history over a few objects, with Kiln's rules for props (Journal.cs, JournalReversal).</summary>
    private sealed class Journal : IPropHistoryHost
    {
        private sealed record Entry(List<PlacedProp> Placed, List<PlacedProp> Removed);
        public readonly Dictionary<EntityId, PlacedProp> Live = [];
        public readonly HashSet<EntityId> Rolled = [];
        public readonly List<EntityId> Suppressed = [];
        public readonly List<string> Logged = [];
        public bool RefuseClear;
        public int Cleared;
        public PropHistory History { get; }
        private readonly Stack<Entry> undo = new(), redo = new();
        private readonly Dictionary<EntityId, EntityId> alias = [];
        private uint next = 1;

        public Journal() => History = new(this) { Log = Logged.Add };

        public PlacedProp Add(string name, double x, uint item)
        {
            var p = new PlacedProp(new(next++), name == "Prop_Table" ? PropsCatalogueTests.ChairId : Guid.Parse("11111111-2222-3333-4444-555555555555"),
                name, new(x, 2, 3), Quaternion.Identity, Vector3.One, item, TemplateKind.Prop, PropFlags.Placed);
            return Live[p.Entity] = p;
        }

        public PlacedProp Move(PlacedProp p, double x)
        {
            var copy = Add(p.TemplateName, x, p.ItemId);
            Take(p);
            History.Moved(p, copy);
            undo.Push(new([copy], [p]));
            redo.Clear();
            return copy;
        }

        public void Remove(PlacedProp p) { Take(p); undo.Push(new([], [p])); redo.Clear(); }

        /// <summary>By hand: no history, and the player has the item.</summary>
        public void TakeApart(PlacedProp p) => Live.Remove(p.Entity);

        private void Take(PlacedProp p) { bool rolled = History.Rolled(p); Live.Remove(p.Entity); History.Removed(p, rolled); }

        public void Undo() => Reverse(undo, redo, BuildEditKind.Undo);
        public void Redo() => Reverse(redo, undo, BuildEditKind.Redo);

        private void Reverse(Stack<Entry> from, Stack<Entry> to, BuildEditKind kind)
        {
            var e = from.Pop();
            var inverse = new Entry([], []);
            foreach (var p in e.Placed)
            {
                var id = p.Entity;
                while (!Live.ContainsKey(id) && alias.TryGetValue(id, out var later)) id = later;
                if (!Live.TryGetValue(id, out var now) || now with { Entity = p.Entity } != p) continue; // gone, or changed since
                Live.Remove(id);
                inverse.Removed.Add(now);
            }
            foreach (var p in e.Removed)
            {
                var again = p with { Entity = new(next++) };
                Live[again.Entity] = again;
                alias[p.Entity] = again.Entity;
                inverse.Placed.Add(again);
            }
            to.Push(inverse);
            History.Reversed(kind, inverse.Placed.Select(p => p.Entity).ToArray(), inverse.Removed.Select(p => p.Entity).ToArray());
        }

        public PlacedProp? Get(EntityId entity) => Live.GetValueOrDefault(entity);
        public bool LootRolled(EntityId entity) => Rolled.Contains(entity);
        public Task<bool> ClearItem(EntityId entity)
        {
            if (RefuseClear) return Task.FromResult(false);
            Cleared++;
            Live[entity] = Live[entity] with { ItemId = 0 };
            return Task.FromResult(true);
        }
        public Task<bool> SuppressLoot(EntityId entity) { Suppressed.Add(entity); return Task.FromResult(true); }
        public bool RemoveUnchangedEmptyProp(EntityId entity) => Live.Remove(entity);
    }
}
