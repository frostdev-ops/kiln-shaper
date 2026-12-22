using Kiln;
using KilnShaper.Chests;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;
using static KilnShaper.Tests.ChestsOperationsTests;

namespace KilnShaper.Tests;

/// <summary>s6-adopt item 3: loot-chest settings go into the player's undo history (Kiln 32.17's
/// <c>LootChests.SetPolicy/ClearPolicy</c> with the request's transaction options), under names that say what changed.</summary>
public sealed class ChestUndoTests
{
    [Theory]
    [InlineData("apply", "Change loot chest")]
    [InlineData("edit", "Change loot chest")]
    public async Task A_settings_change_is_one_undo_step_named_for_what_it_did(string action, string label)
    {
        var backend = new ChestFake();
        var args = new ChestDraft { Loot = "supplies" }.ToArgs().Set("action", action).Set("chest", 42).Set("x", 1d).Set("y", 2d).Set("z", 3d);
        var context = Context(args);
        var op = new ChestOperation(backend);
        op.Footprint(context, out var refusal);
        Assert.Null(refusal);
        var result = await op.RunAsync(context);
        Assert.True(result.Ok, result.Text);
        var world = (WorldFake)context.World;
        Assert.Equal([label], world.Labels);
        Assert.Same(world.Opened.Single().Options, Assert.Single(backend.SetHistory));
        Assert.Equal(123, result.JournalId);
        Assert.Contains("Undo", result.Text);
    }

    [Fact]
    public async Task Clearing_is_one_undo_step_too()
    {
        var backend = new ChestFake();
        var context = Context(new ShaperArgs().Set("action", "clear").Set("chest", 42));
        var result = await new ChestOperation(backend).RunAsync(context);
        Assert.True(result.Ok, result.Text);
        var world = (WorldFake)context.World;
        Assert.Equal(["Remove loot settings"], world.Labels);
        Assert.Same(world.Opened.Single().Options, Assert.Single(backend.ClearHistory));
        Assert.Equal(123, result.JournalId);
    }

    [Fact]
    public async Task A_placed_chest_and_its_settings_are_one_undo_step_so_redo_brings_both_back()
    {
        var backend = new ChestFake();
        var args = new ChestDraft { Look = "box", Loot = "supplies" }.ToArgs().Set("action", "place").Set("x", 1d).Set("y", 2d).Set("z", 3d);
        var context = Context(args);
        var result = await new ChestOperation(backend).RunAsync(context);
        Assert.True(result.Ok, result.Text);
        var world = (WorldFake)context.World;
        Assert.Equal(["Place loot chest"], world.Labels);
        Assert.Same(world.Opened.Single().Options, Assert.Single(backend.SetHistory));
    }

    [Fact]
    public async Task A_preview_records_nothing()
    {
        var backend = new ChestFake();
        var args = new ChestDraft { Loot = "supplies" }.ToArgs().Set("action", "edit").Set("chest", 42);
        Assert.True((await new ChestOperation(backend).RunAsync(Context(args, RequestFlags.Preview))).Ok);
        Assert.Empty(backend.SetHistory);
    }

    [Fact]
    public async Task Undoing_a_change_with_no_cells_says_what_it_undid_and_why_not_all_of_it()
    {
        var world = new FakeWorld();
        var perms = new FakePermissions();
        var settings = new ShaperServerSettings();
        var registry = new OperationRegistry();
        var services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        var root = new EntityId(5);
        perms.Grant(root, ShaperNodes.Admin);
        var pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());
        uint id = 1;
        Task<OperationOutcome> Undo()
        {
            // the history list as Kiln has it: a chest step holds no cells, a fill its cells
            world.HistoryList.Clear();
            world.HistoryList.Add(new(world.NextUndo!.JournalId, world.NextUndo.Label, world.NextUndo.Label == "Fill" ? 10 : 0, DateTimeOffset.UnixEpoch));
            return Submit();
        }
        Task<OperationOutcome> Submit() => pipe.Submit(new ShaperCaller(root, "root"), new ShaperRequest(id++, "undo", null, new ShaperArgs(), RequestFlags.None, 1));

        world.NextUndo = new HistoryStep(9, "Change loot chest", 0, 0, true, "");
        Assert.Equal("Undid Change loot chest.", (await Undo()).Text);
        world.NextUndo = new HistoryStep(10, "Change loot chest", 0, 0, false, "a loot chest's policy changed since and was left alone");
        Assert.Equal("Undid Change loot chest. The chest's loot settings changed since, so they were left alone.", (await Undo()).Text);
        world.NextUndo = new HistoryStep(11, "Remove loot settings", 0, 0, false, "a loot chest is gone, so its policy was not put back");
        Assert.Equal("Undid Remove loot settings. The chest is gone, so its loot settings weren't put back.", (await Undo()).Text);
        world.NextUndo = new HistoryStep(12, "Fill", 10, 0, true, "");
        Assert.Equal("Undid Fill: 10 cells back as they were.", (await Undo()).Text); // cells as before
    }

    [Fact]
    public void The_chests_card_no_longer_says_settings_changes_can_t_be_undone()
    {
        string source = File.ReadAllText(Path.Combine(TuningTests.FindRoot(), "src", "Chests", "ChestPanel.cs"));
        Assert.DoesNotContain("not in undo history", source);
    }
}
