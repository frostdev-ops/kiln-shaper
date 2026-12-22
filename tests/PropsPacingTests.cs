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

/// <summary>PERF-6: the Props tab's remove takes a few objects a tick, what is attached to another before that one; move, turn and
/// copy change all in one tick. Each is one undo step, looks at each object again right before changing it, and leaves every
/// object exactly once however it ends.</summary>
public sealed class PropsPacingTests
{
    private static readonly CuboidSelection Everything = new(new(0, 0, 0, 4096, 32, 16));
    private readonly PropsFixture f = new();
    private readonly CancellationTokenSource cancel = new();
    private int ticks;
    private Action<int>? onTick;

    private OperationContext Context(string op, ShaperArgs args)
    {
        var plain = f.Context(op, args, selection: Everything);
        return new OperationContext(plain.Caller, plain.Request, plain.State, f.World, plain.Grant, Everything, null, null, cancel.Token, null,
            async () => { ticks++; onTick?.Invoke(ticks); await Task.Yield(); }) { Edit = plain.Edit };
    }

    private PlacedProp[] Hall(int count)
    {
        var all = Enumerable.Range(1, count).Select(i => PropsFixture.Chair(new((uint)(1000 + i)), new(i, 2, 3))).ToArray();
        foreach (var chair in all) f.Props.Live[chair.Entity] = chair;
        return all;
    }

    private async Task<OperationOutcome> Run(PropEditOperation op, ShaperArgs args)
    {
        var ctx = Context(op.Id, args);
        op.Footprint(ctx, out var refusal);
        return refusal ?? await op.RunAsync(ctx);
    }

    [Theory]
    [InlineData("prop-move")]
    [InlineData("prop-rotate")]
    [InlineData("prop-duplicate")]
    [InlineData("prop-delete")]
    public async Task Two_hundred_objects_go_over_several_ticks_or_move_in_one_and_are_one_undo_step(string id)
    {
        Hall(200);
        PropEditOperation op = id switch { "prop-move" => new MovePropsOperation(f.Props), "prop-rotate" => new RotatePropsOperation(f.Props),
            "prop-duplicate" => new DuplicatePropsOperation(f.Props), _ => new DeletePropsOperation(f.Props) };
        var perTick = new Dictionary<int, int>();
        f.Props.Changing = () => perTick[ticks] = perTick.GetValueOrDefault(ticks) + 1;
        var result = await Run(op, new ShaperArgs().Set("dz", 40).Set("yaw", 15));
        Assert.True(result.Ok, result.Text);
        if (id == "prop-delete")
        {
            Assert.Equal(3, ticks); // 64, 64, 64 and 8 objects: four ticks, so three waits
            Assert.All(perTick, t => Assert.True(t.Value <= 64, $"{t.Value} calls in tick {t.Key}"));
        }
        else Assert.Equal(id == "prop-duplicate" ? 200 : 400, Assert.Single(perTick).Value); // a move places and removes
        Assert.Equal(1, f.World.Groups);
        Assert.Equal(id == "prop-delete" ? 0 : id == "prop-duplicate" ? 400 : 200, f.Props.Live.Count);
    }

    [Fact]
    public async Task An_object_that_changes_while_the_edit_runs_stays_and_is_named()
    {
        var late = Hall(300)[0]; // checked in the first tick, moved in the second
        onTick = _ => f.Props.Live[late.Entity] = late with { Position = new(late.Position.X, 9, 3) };
        var result = await Run(new MovePropsOperation(f.Props), new ShaperArgs().Set("dz", 40));
        Assert.True(result.Ok, result.Text);
        Assert.Equal(300, f.Props.Live.Count);
        Assert.Equal(9, f.Props.Live[late.Entity].Position.Y);
        Assert.Equal(299, f.Props.Placements.Count);
        Assert.Contains("1 object changed in the meantime and stayed where it is.", result.Text);
        Assert.Contains("299 props", result.Text);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(null)]
    public async Task A_chest_filled_while_the_edit_runs_is_not_copied_or_removed(int? items)
    {
        var chest = Hall(300)[0];
        onTick = _ => f.Props.ItemsIn[chest.Entity] = items;
        var result = await Run(new MovePropsOperation(f.Props), new ShaperArgs().Set("dz", 40));
        Assert.True(result.Ok, result.Text);
        Assert.True(f.Props.Live.ContainsKey(chest.Entity));
        Assert.Equal(299, f.Props.Placements.Count);
        Assert.Contains(items is null ? "can't check it for items" : "1 container with items stayed where it is", result.Text);
    }

    [Fact]
    public async Task Settings_added_while_the_edit_runs_keep_the_object_where_it_is()
    {
        var hall = Hall(300);
        onTick = _ => f.Props.IdentityStates[hall[0].Entity] = (int)PropIdentityState.LootChest;
        var result = await Run(new MovePropsOperation(f.Props), new ShaperArgs().Set("dz", 40));
        Assert.True(result.Ok, result.Text);
        Assert.True(f.Props.Live.ContainsKey(hall[0].Entity));
        Assert.Contains("1 object changed in the meantime and stayed where it is.", result.Text);
    }

    // UXB-11: the chosen props are the moved ones after a move, and fewer after a removal.
    [Fact]
    public async Task The_players_chosen_props_follow_a_move_and_a_removal()
    {
        var chosen = Hall(3);
        var state = new PlayerShaperState(new(7));
        PropSelection.Set(state, chosen);
        async Task<OperationOutcome> Picked(PropEditOperation op, ShaperArgs args)
        {
            var plain = f.Context(op.Id, args.Set("picked", 1));
            var ctx = new OperationContext(plain.Caller, plain.Request, state, f.World, plain.Grant, null, null, null, default) { Edit = plain.Edit };
            op.Footprint(ctx, out var refusal);
            return refusal ?? await op.RunAsync(ctx);
        }
        var moved = await Picked(new MovePropsOperation(f.Props), new ShaperArgs().Set("dz", 40));
        Assert.True(moved.Ok, moved.Text);
        Assert.Equal(3, moved.Data!.GetInt(PropSelection.CountKey));
        Assert.All(PropSelection.Get(state)!, p => Assert.Equal(43, f.Props.Live[p.Entity].Position.Z));
        var turned = await Picked(new RotatePropsOperation(f.Props), new ShaperArgs().Set("yaw", 90));
        Assert.True(turned.Ok, turned.Text);
        var copied = await Picked(new DuplicatePropsOperation(f.Props), new ShaperArgs().Set("dx", 100));
        Assert.True(copied.Ok, copied.Text);
        Assert.Equal(3, copied.Data!.GetInt(PropSelection.CountKey));
        Assert.Equal(6, f.Props.Live.Count);
        var removed = await Picked(new DeletePropsOperation(f.Props), new ShaperArgs());
        Assert.True(removed.Ok, removed.Text);
        Assert.Equal(0, removed.Data!.GetInt(PropSelection.CountKey));
        Assert.Equal(3, f.Props.Live.Count);
        var again = await Picked(new DeletePropsOperation(f.Props), new ShaperArgs());
        Assert.Equal("Select the props again first.", again.Text);
    }

    [Fact]
    public async Task Canceling_a_removal_partway_keeps_the_rest_and_one_undo_step()
    {
        Hall(200);
        onTick = _ => { if (f.Props.Removed.Count >= 64) cancel.Cancel(); };
        var result = await Run(new DeletePropsOperation(f.Props), new ShaperArgs());
        Assert.False(result.Ok);
        Assert.Equal(42, result.JournalId);
        Assert.Equal(1, f.World.Groups);
        Assert.InRange(f.Props.Removed.Count, 64, 199);
        Assert.Equal(200, f.Props.Live.Count + f.Props.Removed.Count);
        Assert.Contains("Undo", result.Text);
    }

    /// <summary>A table on the floor for each candle on it, all tables listed first, as an area query can give them.</summary>
    private void Tables(int count)
    {
        for (uint i = 1; i <= count; i++) f.Props.Live[new(1000 + i)] = PropsFixture.Chair(new(1000 + i), new(i, 2, 3));
        for (uint i = 1; i <= count; i++)
        {
            f.Props.Live[new(2000 + i)] = PropsFixture.Chair(new(2000 + i), new(i, 3, 3));
            f.Props.Attached[new(2000 + i)] = new(1000 + i);
        }
    }

    [Fact]
    public async Task What_stands_on_a_removed_object_is_removed_with_it_and_remembered()
    {
        Tables(150);
        int lost = 0;
        onTick = _ => lost += f.Props.DestroyLoose();
        var result = await Run(new DeletePropsOperation(f.Props), new ShaperArgs());
        Assert.True(result.Ok, result.Text);
        Assert.Equal(5, ticks); // checked in two, removed in five: still a few a tick
        Assert.Equal(0, lost);
        Assert.Equal(300, f.Props.Removed.Count);
        Assert.DoesNotContain("in the meantime", result.Text);
    }

    /// <summary>Objects side by side that were placed a moment ago, each hanging on the one before it, eight in a row.</summary>
    private void Fresh(int count)
    {
        var row = Hall(count);
        for (int i = 0; i < count; i++)
        {
            f.Props.Fresh.Add(row[i].Entity);
            if (i % 8 > 0) f.Props.Attached[row[i].Entity] = row[i - 1].Entity;
        }
    }

    [Fact]
    public async Task Removing_objects_placed_a_moment_ago_waits_until_the_game_knows_what_they_hang_on()
    {
        Fresh(300);
        int lost = 0;
        onTick = t => lost += f.Props.Look(t);
        var result = await Run(new DeletePropsOperation(f.Props), new ShaperArgs());
        Assert.True(result.Ok, result.Text);
        Assert.Equal(0, lost);
        Assert.Equal(300, f.Props.Removed.Count);
        Assert.InRange(ticks, 16, 16 + 8);
    }

    [Fact]
    public async Task Objects_that_never_settle_hold_a_removal_up_for_two_looks_only()
    {
        Fresh(300);
        var result = await Run(new DeletePropsOperation(f.Props), new ShaperArgs());
        Assert.True(result.Ok, result.Text);
        Assert.Equal(300, f.Props.Removed.Count);
        Assert.InRange(ticks, 32, 32 + 8);
    }

    [Fact]
    public async Task Objects_placed_a_moment_ago_that_fit_in_one_tick_go_at_once()
    {
        Fresh(64);
        var at = new List<int>();
        f.Props.Changing = () => at.Add(ticks);
        var result = await Run(new DeletePropsOperation(f.Props), new ShaperArgs());
        Assert.True(result.Ok, result.Text);
        Assert.Equal(64, at.Count);
        Assert.Single(at.Distinct());
        Assert.InRange(ticks, 0, 4); // no wait for the game: only the checks may take a tick
    }

    [Theory]
    [InlineData(1)] // while they are checked
    [InlineData(10)] // while it waits for the game to see them
    public async Task Canceling_before_the_first_object_goes_changes_nothing_and_says_so(int tick)
    {
        Fresh(300);
        onTick = t => { if (t == tick) cancel.Cancel(); };
        var result = await Run(new DeletePropsOperation(f.Props), new ShaperArgs());
        Assert.False(result.Ok);
        Assert.Equal("Stopped. Nothing was changed.", result.Text);
        Assert.Equal(tick, ticks);
        Assert.Empty(f.Props.Removed);
        Assert.Equal(0, f.World.Groups);
    }

    [Fact]
    public async Task A_move_of_tables_and_what_is_on_them_loses_nothing()
    {
        Tables(150);
        onTick = _ => f.Props.DestroyLoose();
        var result = await Run(new MovePropsOperation(f.Props), new ShaperArgs().Set("dz", 40));
        Assert.True(result.Ok, result.Text);
        Assert.Equal(0, f.Props.DestroyLoose());
        Assert.Equal(300, f.Props.Live.Values.Count(p => p.Position.Z == 43));
    }

    [Fact]
    public async Task Copies_of_loot_chests_wait_together_before_anything_else_changes()
    {
        f.Props.Catalogue = new([PropsCatalogueTests.Chair with { Name = "LootChest_Test" }], () => []);
        for (uint i = 1; i <= 3; i++) f.Props.Live[new(i)] = PropsFixture.Chair(new(i), new(i, 2, 3)) with { TemplateName = "LootChest_Test" };
        var guard = new TaskCompletionSource<bool>();
        f.Props.PendingGuard = guard.Task;
        var running = Run(new MovePropsOperation(f.Props), new ShaperArgs().Set("dz", 40));
        Assert.Equal(3, f.Props.Placements.Count);
        Assert.Empty(f.Props.Removed);
        guard.SetResult(true);
        var result = await running;
        Assert.True(result.Ok, result.Text);
        Assert.Equal(3, f.Props.Live.Values.Count(p => p.Position.Z == 43));
        Assert.Equal(3, f.Props.Live.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Loot_chest_copies_go_again_when_they_cannot_be_kept_empty_or_the_player_cancels(bool cancels)
    {
        f.Props.Catalogue = new([PropsCatalogueTests.Chair with { Name = "LootChest_Test" }], () => []);
        for (uint i = 1; i <= 3; i++) f.Props.Live[new(i)] = PropsFixture.Chair(new(i), new(i, 2, 3)) with { TemplateName = "LootChest_Test" };
        var guard = new TaskCompletionSource<bool>();
        f.Props.PendingGuard = guard.Task;
        var running = Run(new MovePropsOperation(f.Props), new ShaperArgs().Set("dz", 40));
        if (cancels) cancel.Cancel();
        guard.SetResult(cancels);
        var result = await running;
        Assert.False(result.Ok);
        Assert.Equal(new uint[] { 1, 2, 3 }, f.Props.Live.Keys.Select(e => e.Value).Order());
        Assert.DoesNotContain("Undo", result.Text);
    }

    [Fact]
    public async Task Loot_chest_copies_go_again_when_keeping_them_empty_breaks_off()
    {
        f.Props.Catalogue = new([PropsCatalogueTests.Chair with { Name = "LootChest_Test" }], () => []);
        for (uint i = 1; i <= 3; i++) f.Props.Live[new(i)] = PropsFixture.Chair(new(i), new(i, 2, 3)) with { TemplateName = "LootChest_Test" };
        f.Props.PendingGuard = Task.FromException<bool>(new InvalidOperationException("gone"));
        var result = await Run(new MovePropsOperation(f.Props), new ShaperArgs().Set("dz", 40));
        Assert.False(result.Ok);
        Assert.Equal(new uint[] { 1, 2, 3 }, f.Props.Live.Keys.Select(e => e.Value).Order());
    }

    [Fact]
    public async Task Canceling_before_the_first_change_changes_nothing()
    {
        Hall(2000);
        onTick = _ => cancel.Cancel();
        var op = new MovePropsOperation(f.Props);
        var result = await Run(op, new ShaperArgs().Set("dz", 40));
        Assert.False(result.Ok);
        Assert.Equal("Stopped. Nothing was changed.", result.Text);
        Assert.Empty(f.Props.Placements);
        Assert.Empty(f.Props.Removed);
        Assert.Equal(0, f.World.Groups);
    }

    [Fact]
    public async Task A_removal_that_throws_takes_the_new_copy_away_again()
    {
        var hall = Hall(3);
        f.Props.ThrowRemoving = hall[1].Entity;
        var result = await Run(new MovePropsOperation(f.Props), new ShaperArgs().Set("dz", 40));
        Assert.False(result.Ok);
        Assert.Equal(3, f.Props.Live.Count);
        Assert.Equal(new[] { 1d, 2d, 3d }, f.Props.Live.Values.Select(p => p.Position.X).Order());
        Assert.Contains("A prop couldn't be removed.", result.Text);
        Assert.Contains("Undo", result.Text);
        Assert.Equal(42, result.JournalId);
    }

    [Fact]
    public async Task A_placement_that_throws_leaves_the_original()
    {
        var hall = Hall(1);
        f.Props.ThrowPlacing = true;
        var result = await Run(new MovePropsOperation(f.Props), new ShaperArgs().Set("dz", 40));
        Assert.False(result.Ok);
        Assert.Equal(hall[0], Assert.Single(f.Props.Live.Values));
        Assert.Contains("A prop couldn't be placed.", result.Text);
    }

    [Fact]
    public async Task An_original_that_changes_while_its_copy_is_checked_stays_and_the_copy_goes()
    {
        f.Props.Catalogue = new([PropsCatalogueTests.Chair with { Name = "LootChest_Test" }], () => []);
        var chest = PropsFixture.Chair(new(10), new(1, 2, 3)) with { TemplateName = "LootChest_Test" };
        f.Props.Live[chest.Entity] = chest;
        var guard = new TaskCompletionSource<bool>();
        f.Props.PendingGuard = guard.Task;
        var running = Run(new MovePropsOperation(f.Props), new ShaperArgs().Set("dz", 40));
        Assert.Equal(2, f.Props.Live.Count);
        var moved = chest with { Position = new(1, 5, 3) };
        f.Props.Live[chest.Entity] = moved;
        guard.SetResult(true);
        var result = await running;
        Assert.Equal(moved, Assert.Single(f.Props.Live.Values));
        Assert.Contains("1 object changed in the meantime and stayed where it is.", result.Text);
    }
}
