using System.Numerics;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>props-clear: <c>//set air</c>, Clear, cut, copy, paste, repeat, move and Blueprints take the same objects:
/// furniture, props, stations, chests, trees, bushes, rocks and pickups. <c>props=no</c> leaves them all out.</summary>
public sealed class PropsClearTests
{
    internal static readonly PropTemplate Tree = new(Guid.Parse("5ca77e20-0000-4000-8000-000000000001"), "Scatter_Loot_Grassland_Above_Tree_02_a", "Tree", "Nature");
    internal static readonly PropTemplate Station = new(Guid.Parse("5ca77e20-0000-4000-8000-000000000002"), "T1_Forge_Factory", "Forge", "Decorations");
    internal static readonly PropTemplate Furniture = new(Guid.Parse("5ca77e20-0000-4000-8000-000000000003"), "Props_Furniture_Comfort3_Table_Medium_Cairn", "Table", "Furniture");
    internal static readonly PropTemplate WorldChest = new(Guid.Parse("5ca77e20-0000-4000-8000-000000000004"), "LootChest_Random_Wood_T1", "Chest", "Storage");
    internal static readonly PropTemplate Pickup = new(Guid.Parse("5ca77e20-0000-4000-8000-000000000005"), "LootPickup_Material_Wood_Bush_T1", "Wood", "Decorations");
    internal static readonly PropTemplate Rock = new(Guid.Parse("5ca77e20-0000-4000-8000-000000000006"), "Loot_Node_Material_Stone_Mines_c", "Stone", "Nature");
    internal static readonly PropTemplate Quest = new(Guid.Parse("5ca77e20-0000-4000-8000-000000000007"), "Prop_Quest_Lever", "Lever", "Decorations");
    internal static readonly Guid SpawnPoint = Guid.Parse("5ca77e20-0000-4000-8000-000000000008");

    /// <summary>Every kind an area edit takes, as the fake's catalogue.</summary>
    internal static readonly PropTemplate[] Kinds = [PropsCatalogueTests.Chair, Tree, Station, Furniture, WorldChest, Pickup, Rock];

    internal static PropsBackendFake Backend() => new()
    {
        Catalogue = new PropCatalogue([PropsCatalogueTests.Chair], () => []) { AreaTemplates = [Tree, Station, Furniture, WorldChest, Pickup, Rock, Quest] },
    };

    internal static PlacedProp Object(uint id, PropTemplate t, WorldPosition at, Quaternion? turn = null, float size = 1, PropFlags flags = PropFlags.None) =>
        new(new(id), t.Id, t.Name, at, turn ?? Quaternion.Identity, new Vector3(size), 0, TemplateKind.Other, flags);

    private static ClipboardFixture WithObjects(PropsBackendFake props)
    {
        var f = new ClipboardFixture();
        foreach (var op in new IShaperOperation[] { new SetOperation(props), new ExcavateOperation(props), new CopyOperation(props), new CutOperation(props),
            new PasteOperation(props), new StackOperation(props), new MoveOperation(props), new SchemOperation(props) })
            f.Services.Registry.Register(op);
        return f;
    }

    /// <summary>One of each kind in cells 0..3 along x (a 4×2×2 selection), plus logic and an altar the edits never take.</summary>
    private static async Task<(ClipboardFixture F, PropsBackendFake Props)> Area()
    {
        var props = Backend();
        var f = WithObjects(props);
        await f.Select(0, 0, 0, 3, 1, 1);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(.25, .25, .25));
        props.Live[new(32)] = Object(32, Tree, new(.75, .25, .25), Quaternion.CreateFromYawPitchRoll(1.1f, 0, 0), size: .83f);
        props.Live[new(33)] = Object(33, Station, new(1.25, .25, .25), Quaternion.CreateFromYawPitchRoll(-.6f, 0, 0), flags: PropFlags.Placed);
        props.Live[new(34)] = Object(34, Furniture, new(1.75, .25, .25));
        props.Live[new(35)] = Object(35, WorldChest, new(.25, .75, .25));
        props.Live[new(36)] = Object(36, Pickup, new(.75, .75, .25));
        props.Live[new(37)] = Object(37, Rock, new(1.25, .75, .25), size: 1.07f);
        props.Live[new(40)] = new(new(40), SpawnPoint, "Spawnpoint_Wolf", new(.25, .25, .75), Quaternion.Identity, Vector3.One, 0, TemplateKind.Other, PropFlags.None);
        props.Live[new(41)] = PropsFixture.Chair(new(41), new(.75, .25, .75)) with { Flags = PropFlags.Altar };
        props.Live[new(42)] = Object(42, Quest, new(1.25, .25, .75));
        return (f, props);
    }

    private static readonly EntityId[] Every = [new(31), new(32), new(33), new(34), new(35), new(36), new(37)];

    [Fact]
    public async Task Set_air_removes_every_kind_of_object_in_one_undo_entry_named_for_what_it_did()
    {
        var (f, props) = await Area();
        var result = await f.Run("set", "air");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(Every.OrderBy(e => e.Value), props.Removed.OrderBy(e => e.Value));
        Assert.Single(f.World.Entries);
        Assert.Same(f.World.Entries[0].Options, props.LastOptions);
        Assert.Equal(ClipboardFixture.Player, props.LastOptions!.Actor);
        Assert.Contains("removed 7 objects", result.Text);
        Assert.Contains("2 Flame Altars or protected objects were left in place", result.Text);
        Assert.DoesNotContain("usual size", result.Text); // s8-1218: Kiln 32.18's undo keeps each one's size
        Assert.Equal(default(Voxel), f.World.Cells[new(0, 0, 0)]);
        Assert.Equal("Clear: 1 cell, 7 objects", f.Services.HistoryLabels.For(result.JournalId, "Clear"));
        Assert.Equal(7, result.Data!.GetInt("props"));
    }

    [Theory]
    [InlineData("0")]          // the Delete key sends material 0
    [InlineData("material=0")]
    [InlineData("pattern=air")]
    public async Task Every_way_of_asking_for_air_takes_the_objects(string word)
    {
        var (f, props) = await Area();
        var result = await f.Run("set", word);
        Assert.True(result.Ok, result.Text);
        Assert.Equal(7, props.Removed.Count);
    }

    [Fact]
    public async Task Logic_altars_and_blocked_objects_are_never_removed()
    {
        var (f, props) = await Area();
        var result = await f.Run("set", "air");
        Assert.True(result.Ok, result.Text);
        Assert.DoesNotContain(new EntityId(40), props.Removed);
        Assert.DoesNotContain(new EntityId(41), props.Removed);
        Assert.DoesNotContain(new EntityId(42), props.Removed);
        Assert.Contains("2 Flame Altars or protected objects were left in place", result.Text);
        Assert.DoesNotContain("Spawnpoint", result.Text);
    }

    [Theory]
    [InlineData("props=no")]
    [InlineData("noprops")]
    public async Task Props_no_leaves_every_object_to_set_air_and_clear(string word)
    {
        var (f, props) = await Area();
        Assert.True((await f.Run("set", "air", word)).Ok);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        Assert.True((await f.Run("excavate", word)).Ok);
        Assert.Empty(props.Removed);
        Assert.Equal(2, f.World.Entries.Count);
    }

    [Theory]
    [InlineData("set", "5")]
    [InlineData("set", "air", "mask=solid")]
    [InlineData("excavate", "ground")]
    [InlineData("excavate", "blocks")]
    [InlineData("excavate", "all", "mask=solid")]
    public async Task Filling_with_matter_or_clearing_only_some_cells_leaves_objects(params string[] words)
    {
        var (f, props) = await Area();
        f.World.Cells[new(1, 0, 0)] = Voxel.Of(9);
        await f.Run(words[0], words[1..]);
        Assert.Empty(props.Removed);
    }

    [Theory]
    [InlineData("excavate")]
    [InlineData("excavate", "all")]
    [InlineData("excavate", "everything")]
    public async Task Clearing_everything_removes_the_objects_too(params string[] words)
    {
        var (f, props) = await Area();
        var result = await f.Run(words[0], words[1..]);
        Assert.True(result.Ok, result.Text);
        Assert.Equal(7, props.Removed.Count);
        Assert.Single(f.World.Entries);
    }

    [Fact]
    public async Task An_area_with_only_objects_is_emptied_without_cells_to_change()
    {
        var props = Backend();
        var f = WithObjects(props);
        await f.Select(0, 0, 0, 1, 1, 1);
        props.Live[new(32)] = Object(32, Tree, new(.25, .25, .25));
        var result = await f.Run("set", "air");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(new EntityId(32), Assert.Single(props.Removed));
        Assert.Single(f.World.Entries);
        Assert.Contains("removed 1 object", result.Text);
        Assert.Empty(f.World.Written);
        Assert.Equal(0, result.CellsChanged);
        Assert.Equal("Clear: 1 object", f.Services.HistoryLabels.For(result.JournalId, "Clear"));
    }

    [Fact]
    public async Task A_container_with_items_stays_unless_confirmed_and_then_the_reply_says_the_items_are_gone()
    {
        var (f, props) = await Area();
        props.ItemsIn[new(35)] = 3;
        var result = await f.Run("set", "air");
        Assert.True(result.Ok, result.Text);
        Assert.DoesNotContain(new EntityId(35), props.Removed);
        Assert.Contains("1 container with items stayed where it is: removing it destroys its items.", result.Text);
        Assert.Contains("To remove it anyway: /sh set air confirm", result.Text);
        Assert.Equal(6, props.Removed.Count);

        props.Live[new(35)] = Object(35, WorldChest, new(.25, .75, .25));
        props.Removed.Clear();
        result = await f.Run("set", "air", "confirm");
        Assert.True(result.Ok, result.Text);
        Assert.Contains(new EntityId(35), props.Removed);
        Assert.Contains("Removing 1 container takes the items in it too; Undo brings the items back.", result.Text);
    }

    [Fact]
    public async Task Where_undo_is_off_nobody_is_told_that_it_brings_a_chests_items_back()
    {
        var (f, props) = await Area();
        f.Settings.HistoryEntries = 0;
        props.ItemsIn[new(35)] = 3;
        var result = await f.Run("set", "air", "confirm");
        Assert.True(result.Ok, result.Text);
        Assert.Contains("Removing 1 container takes the items in it too, and Undo is off here: they don't come back.", result.Text);
        Assert.DoesNotContain("Undo brings", result.Text);
    }

    [Fact]
    public async Task An_occupied_chest_needs_include_protected_first_and_then_still_needs_confirm()
    {
        var (f, props) = await Area();
        props.ItemsIn[new(35)] = 2;
        f.Guard.Protected.Add((new(0, 1, 0, 1, 1, 1), new(new(35), "Chest with items in it", new(.25, .75, .25))));
        var refused = await f.Run("set", "air");
        Assert.Equal(RefusalCode.Protected, refused.Code);
        Assert.Empty(props.Removed);
        var kept = await f.RunFlags("set", RequestFlags.IncludeProtected, "air");
        Assert.True(kept.Ok, kept.Text);
        Assert.DoesNotContain(new EntityId(35), props.Removed);
        Assert.Contains("/sh set air -p confirm", kept.Text);
        var gone = await f.RunFlags("set", RequestFlags.IncludeProtected, "air", "confirm");
        Assert.True(gone.Ok, gone.Text);
        Assert.Contains(new EntityId(35), props.Removed);
    }

    [Fact]
    public async Task Objects_whose_contents_cannot_be_read_stay_unless_confirmed()
    {
        var (f, props) = await Area();
        props.ItemsIn[new(33)] = null;
        var result = await f.Run("excavate");
        Assert.True(result.Ok, result.Text);
        Assert.DoesNotContain(new EntityId(33), props.Removed);
        Assert.Contains("can't check it for items right now", result.Text);
        Assert.Contains("/sh excavate confirm", result.Text);
        Assert.True((await f.Run("excavate", "confirm")).Ok);
        Assert.Contains(new EntityId(33), props.Removed);
    }

    [Fact]
    public async Task Objects_with_special_settings_stay_where_they_are_with_a_note()
    {
        var (f, props) = await Area();
        props.IdentityStates[new(34)] = (int)PropIdentityState.LootChest;
        var result = await f.Run("set", "air");
        Assert.True(result.Ok, result.Text);
        Assert.DoesNotContain(new EntityId(34), props.Removed);
        Assert.Contains("1 object with special settings stayed where it is", result.Text);
        var cut = await f.Run("cut");
        Assert.True(cut.Ok, cut.Text);
        Assert.Contains("special settings", cut.Text);
        Assert.True(props.Live.ContainsKey(new(34)));
    }

    [Fact]
    public async Task The_group_object_limit_covers_area_edits_and_zero_means_no_limit()
    {
        var (f, props) = await Area();
        f.Settings.Admin.MaxPropsPerEdit = 6;
        foreach (var op in new[] { "set", "excavate", "cut" })
        {
            var refused = await f.Run(op, op == "set" ? new[] { "air" } : Array.Empty<string>());
            Assert.Equal(RefusalCode.TooLarge, refused.Code);
            Assert.Equal("That's 7 objects. You can change up to 6 at once. Mark a smaller area. Add props=no to do it without objects.", refused.Text);
        }
        Assert.Empty(props.Removed);
        f.World.AssertUntouched();
        Assert.True((await f.Run("copy")).Ok); // copying changes no object
        Assert.Equal(RefusalCode.TooLarge, (await f.Run("paste", "at=8,0,0")).Code);
        Assert.True((await f.Run("set", "air", "props=no")).Ok);
        f.Settings.Admin.MaxPropsPerEdit = 0;
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        var result = await f.Run("set", "air");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(7, props.Removed.Count);
    }

    [Fact]
    public async Task One_change_takes_more_objects_than_a_copy_used_to_hold()
    {
        // s8-1218 (owner: no size limit): the 16,384-object cap on one change is gone.
        var props = Backend();
        var f = WithObjects(props);
        await f.Select(0, 0, 0, 1, 1, 1);
        const int count = 16_384 + 1;
        for (uint i = 1; i <= count; i++) props.Live[new(i)] = Object(i, Tree, new(.25, .25, .25));
        var result = await f.Run("set", "air");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(count, props.Removed.Count);
    }

    [Fact]
    public void No_group_has_an_object_limit_by_default()
    {
        // s8-1218: was 2,000 for every group but admin.
        var settings = new ShaperServerSettings();
        Assert.Equal(0, settings.Admin.MaxPropsPerEdit);
        Assert.Equal(0, settings.Trusted.MaxPropsPerEdit);
        Assert.Equal(0, settings.Builder.MaxPropsPerEdit);
        Assert.Equal(0, settings.Limited.MaxPropsPerEdit);
    }

    [Fact]
    public async Task A_preview_changes_nothing_and_shows_the_objects_that_go_in_red()
    {
        var (f, props) = await Area();
        var preview = await f.RunFlags("set", RequestFlags.Preview, "air");
        Assert.True(preview.Ok, preview.Text);
        Assert.Contains("would change", preview.Text);
        Assert.Contains("remove 7 objects", preview.Text);
        Assert.Empty(props.Removed);
        f.World.AssertUntouched();
        Assert.Equal(Voxel.Of(5), f.World.Cells[new(0, 0, 0)]);
        var red = f.Replies.Previews.Where(p => p.Page.Kind == PreviewKind.Removed).ToArray();
        Assert.NotEmpty(red);
        // The one removed cell's 6 faces, and a red post on each object.
        Assert.True(preview.Data!.GetInt("faces") > 6 + 14, preview.Data.GetInt("faces").ToString());
    }

    [Fact]
    public void Object_markers_are_three_cell_posts_with_no_duplicate_faces()
    {
        var faces = ProposedSurface.ObjectMarkers([new(1, 2, 3), new(1, 2, 3)]);
        Assert.Equal(14, faces.Count);
        Assert.All(faces, f => Assert.InRange(f.Cell.Y, 2, 4));
    }

    [Fact]
    public async Task A_cut_preview_shows_the_objects_that_go_in_red()
    {
        var props = Backend();
        var f = WithObjects(props);
        await f.Select(0, 0, 0, 1, 1, 1);
        props.Live[new(32)] = Object(32, Tree, new(.25, .25, .25));
        var preview = await f.RunFlags("cut", RequestFlags.Preview);
        Assert.True(preview.Ok, preview.Text);
        Assert.Contains(f.Replies.Previews, p => p.Page.Kind == PreviewKind.Removed);
        Assert.Empty(props.Removed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pasted_loot_only_marks_the_new_world_chest_by_default_even_if_the_client_requests_loot(bool patches)
    {
        var (f, props) = await Area();
        f.World.PatchCells = patches;
        Assert.True((await f.Run("copy")).Ok);
        Assert.Empty(props.GuardedChests);
        var result = await f.Run("paste", "at=8,0,0", "loot=yes");
        Assert.True(result.Ok, result.Text);
        var id = Assert.Single(props.GuardedChests);
        Assert.NotEqual(new EntityId(35), id);
        Assert.Equal(WorldChest.Id, props.Live[id].Template);
        Assert.Equal(7, props.Placements.Count);
        Assert.Empty(props.Removed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pasted_loot_a_failed_guard_refuses_the_paste(bool patches)
    {
        var (f, props) = await Area();
        f.World.PatchCells = patches;
        props.FailGuard = true;
        Assert.True((await f.Run("copy")).Ok);
        var result = await f.Run("paste", "at=8,0,0");
        Assert.False(result.Ok);
        Assert.Single(props.GuardedChests);
        Assert.DoesNotContain(new EntityId(35), props.Removed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pasted_loot_is_opt_in_on_the_server_and_applies_to_blueprints_and_repeat(bool patches)
    {
        var (f, props) = await Area();
        f.World.PatchCells = patches;
        Assert.False(f.Settings.AllowPastedChestLoot);
        Assert.True((await f.Run("schem", "save", "chest")).Ok);
        Assert.True((await f.Run("schem", "load", "chest")).Ok);
        Assert.True((await f.Run("paste", "at=0,0,40")).Ok);
        Assert.Single(props.GuardedChests);
        props.GuardedChests.Clear();
        f.Settings.AllowPastedChestLoot = true;
        Assert.True((await f.Run("paste", "at=0,0,80")).Ok);
        Assert.Empty(props.GuardedChests);
        f.Settings.AllowPastedChestLoot = false;
        var repeated = await f.Run("stack", "2", "east");
        Assert.True(repeated.Ok, repeated.Text);
        Assert.Equal(2, props.GuardedChests.Distinct().Count());
        Assert.All(props.GuardedChests, id => Assert.Equal(WorldChest.Id, props.Live[id].Template));
    }

    [Fact]
    public void Pasted_loot_matches_only_the_original_placement_on_reload()
    {
        var original = Object(5, WorldChest, new(3, 2, 3));
        var saved = PastedChestLoot.Mark.Of(original);
        Assert.Equal(saved, PastedChestLoot.Mark.Of(original with { Entity = new(9) }));
        Assert.NotEqual(saved, PastedChestLoot.Mark.Of(original with { Position = new(3.25, 2, 3) }));
        Assert.NotEqual(saved, PastedChestLoot.Mark.Of(original with { Template = Furniture.Id }));
        Assert.True(PastedChestLoot.Applies("lootchest_Random", false));
        Assert.False(PastedChestLoot.Applies("Prop_StorageChest", false));
        Assert.False(PastedChestLoot.Applies("LootChest_Random", true));
    }

    [Fact]
    public async Task Pasted_loot_a_failed_copy_does_not_remove_the_original()
    {
        var f = TabArea();
        f.Props.Live[new(35)] = Object(35, WorldChest, new(3, 2, 3));
        f.Props.FailGuard = true;
        var result = await RunTool(f, "prop-duplicate", new ShaperArgs().Set("entity", 35).Set("dx", 1));
        Assert.False(result.Ok);
        Assert.Equal(new EntityId(100), Assert.Single(f.Props.Removed));
        Assert.True(f.Props.Live.ContainsKey(new(35)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Pasted_loot_keeps_a_filled_or_changed_copy_when_a_late_write_is_refused(bool filled)
    {
        var f = TabArea();
        f.Props.Live[new(35)] = Object(35, WorldChest, new(3, 2, 3));
        var gate = new TaskCompletionSource<bool>();
        f.Props.PendingGuard = gate.Task;
        var task = RunTool(f, "prop-duplicate", new ShaperArgs().Set("entity", 35).Set("dx", 1));
        Assert.False(task.IsCompleted);
        var copy = Assert.Single(f.Props.GuardedChests);
        if (filled) f.Props.FilledAtRemoval[copy] = PropRemoval.HoldsItems;
        else f.Props.Live[copy] = f.Props.Live[copy] with { Position = new(1, 2, 3) };
        gate.SetResult(false);
        Assert.False((await task).Ok);
        Assert.Empty(f.Props.Removed);
        if (filled) Assert.True(Assert.Single(f.Props.TryRemovals).KeepFilled);
        else Assert.Empty(f.Props.TryRemovals);
    }

    [Theory]
    [InlineData("prop-move")]
    [InlineData("prop-rotate")]
    public async Task Pasted_loot_guards_non_in_place_prop_move_and_rotate_and_protects_original_on_failure(string id)
    {
        var f = TabArea();
        var services = new ClipboardFixture().Services;
        Task<OperationOutcome> RunWithSettings(ShaperArgs a)
        {
            var op = Tool(id, f.Props);
            var baseCtx = f.Context(id, a, RequestFlags.None, null);
            var ctx = new OperationContext(baseCtx.Caller, baseCtx.Request, baseCtx.State, f.World, baseCtx.Grant,
                null, null, null, default, services: services) { Edit = baseCtx.Edit };
            op.Footprint(ctx, out var refusal);
            return refusal is not null ? Task.FromResult(refusal) : op.RunAsync(ctx);
        }

        f.Props.Live[new(35)] = Object(35, WorldChest, new(3, 2, 3));
        var args = id == "prop-move"
            ? new ShaperArgs().Set("entity", 35).Set("dx", 1)
            : new ShaperArgs().Set("entity", 35).Set("yaw", 15);
        var ok = await RunWithSettings(args);
        Assert.True(ok.Ok, ok.Text);
        var copy = Assert.Single(f.Props.GuardedChests);
        Assert.NotEqual(new EntityId(35), copy);
        Assert.Equal(WorldChest.Id, f.Props.Live[copy].Template);

        // Opt-in server setting leaves moved/rotated chests unguarded.
        f.Props.GuardedChests.Clear();
        services.Settings.AllowPastedChestLoot = true;
        var optIn = await RunWithSettings(new ShaperArgs().Set("entity", copy.Value).Set("dx", 1).Set("yaw", 15));
        Assert.True(optIn.Ok, optIn.Text);
        Assert.Empty(f.Props.GuardedChests);

        // Guard failure withdraws the new copy and keeps the original untouched.
        services.Settings.AllowPastedChestLoot = false;
        var kept = f.Props.Live.Keys.Single(k => f.Props.Live[k].Template == WorldChest.Id);
        f.Props.FailGuard = true;
        var failed = await RunWithSettings(new ShaperArgs().Set("entity", kept.Value).Set("dx", 1).Set("yaw", 15));
        Assert.False(failed.Ok);
        Assert.True(f.Props.Live.ContainsKey(kept));
        Assert.DoesNotContain(kept, f.Props.Removed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pasted_loot_guards_clipboard_move_by_default(bool patches)
    {
        var (f, props) = await Area();
        f.World.PatchCells = patches;
        var moved = await f.Run("move", "8", "east");
        Assert.True(moved.Ok, moved.Text);
        var id = Assert.Single(props.GuardedChests);
        Assert.NotEqual(new EntityId(35), id);
        Assert.Equal(WorldChest.Id, props.Live[id].Template);
    }

    [Fact]
    public async Task Pasted_loot_undoes_the_edit_s_own_entry_when_an_async_guard_fails()
    {
        var (f, props) = await Area();
        Assert.True((await f.Run("copy")).Ok);
        var started = new TaskCompletionSource<EntityId>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Services.Registry.Register(new PasteOperation(new AsyncGuardPropWorld(props, started, gate.Task)));
        var task = f.Run("paste", "at=8,0,0");
        var copy = await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.False(task.IsCompleted);
        Assert.Equal(WorldChest.Id, props.Live[copy].Template);
        gate.SetResult(false);
        var result = await task;
        Assert.False(result.Ok);
        Assert.Equal([77L], f.World.UndoneEntries);
        Assert.Contains("Everything was put back.", result.Text);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public async Task Pasted_loot_direct_paste_without_journal_withdraws_failed_chest_and_reports_put_back_honestly(
        bool hasPriorProp, bool filledBeforeFail, bool expectPutBack)
    {
        var props = Backend();
        var f = WithObjects(props);
        f.World.CellHistory = new Fakes.FakeCellHistory(f.World);
        await f.Select(0, 0, 0, 1, 1, 1);
        if (hasPriorProp) props.Live[new(31)] = PropsFixture.Chair(new(31), new(.25, .25, .25));
        props.Live[new(35)] = Object(35, WorldChest, new(.75, .25, .25));
        Assert.True((await f.Run("copy")).Ok);

        var started = new TaskCompletionSource<EntityId>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Services.Registry.Register(new PasteOperation(new AsyncGuardPropWorld(props, started, gate.Task)));
        var task = f.Run("paste", "at=8,0,0");
        var copy = await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.False(task.IsCompleted);
        if (filledBeforeFail) props.FilledAtRemoval[copy] = PropRemoval.HoldsItems;
        gate.SetResult(false);

        var result = await task;
        Assert.False(result.Ok);
        Assert.Equal(filledBeforeFail, props.Live.ContainsKey(copy));
        Assert.Contains(expectPutBack ? "Everything was put back." : "Some changes remain", result.Text);
    }

    private sealed class AsyncGuardPropWorld(PropsBackendFake inner, TaskCompletionSource<EntityId> started, Task<bool> result) : IPropWorld
    {
        public PropCatalogue Catalogue => inner.Catalogue;
        public bool ScaleAvailable => inner.ScaleAvailable;
        public PlacedProp? Get(EntityId entity) => inner.Get(entity);
        public IReadOnlyList<PlacedProp> Query(CellBox box) => inner.Query(box);
        public PropActionResult MayChange(EntityId player, WorldPosition position, bool removal) => inner.MayChange(player, position, removal);
        public PropIdentityState IdentityState(EntityId entity) => inner.IdentityState(entity);
        public EntityId Place(PropTemplate template, WorldPosition position, Quaternion rotation, uint usedItem, BuildOptions options, float? scale = null) =>
            inner.Place(template, position, rotation, usedItem, options, scale);
        public bool Remove(EntityId entity, BuildOptions options) => inner.Remove(entity, options);
        public PropRemoval TryRemove(EntityId entity, BuildOptions options, bool keepFilled) => inner.TryRemove(entity, options, keepFilled);
        public int? ItemsInside(EntityId entity) => inner.ItemsInside(entity);
        public Task<bool> SuppressRandomLoot(EntityId entity)
        {
            inner.GuardedChests.Add(entity);
            started.TrySetResult(entity);
            return result;
        }
    }

    [Fact]
    public async Task Pasted_loot_host_skips_custom_chests_cleans_failed_marks_tolerates_drift_switches_worlds_and_retries()
    {
        var host = new FakePastedChestHost();
        var logs = new List<string>();
        var loot = new PastedChestLoot(logs.Add, host);

        // 1. Custom chest configured through the Chests tool is never marked, written, or removed on redo failure.
        var custom = Object(10, WorldChest, new(1, 2, 3));
        host.Props[custom.Entity] = custom;
        host.CustomChests.Add(custom.Entity);
        host.WriteResults.Enqueue(false);
        Assert.True(await PastedChestLoot.SuppressAsync(host, custom.Entity));
        Assert.Empty(host.Marks);
        Assert.Empty(host.Writes);
        loot.Redone(BuildEditKind.Redo, "kiln-shaper", [custom.Entity], allow: false);
        Assert.Empty(host.Writes);
        Assert.Empty(host.Removed);

        // 2. Failed suppress removes the mark it just created so no stale mark stays behind.
        var failed = Object(11, WorldChest, new(4, 2, 3));
        host.Props[failed.Entity] = failed;
        host.WriteResults.Enqueue(false);
        Assert.False(await PastedChestLoot.SuppressAsync(host, failed.Entity));
        Assert.False(host.Marks.ContainsKey(failed.Entity));

        // 3. Mark.Matches tolerates sub-centimetre float drift while rejecting a nearby neighbour.
        var mark = PastedChestLoot.Mark.Of(failed);
        Assert.True(mark.Matches(failed with { Position = new(4.005, 2, 3) }));
        Assert.False(mark.Matches(failed with { Position = new(4.25, 2, 3) }));
        Assert.False(mark.Matches(failed with { Template = Furniture.Id }));

        // 4. RestoreMatches retries a transient failure once, tolerates drift, then stops double-writing.
        var savedA = Object(20, WorldChest, new(10.004, 2, 3));
        host.WorldId = "world-a";
        host.Matched = 1;
        host.Props[savedA.Entity] = savedA;
        host.Marks[savedA.Entity] = new PastedChestLoot.Mark(WorldChest.Id, 10, 2, 3);
        host.WriteResults.Clear();
        host.WriteResults.Enqueue(false);
        host.WriteResults.Enqueue(true);
        loot.RestoreMatches();
        Assert.Single(host.Writes, savedA.Entity);
        Assert.Single(logs);
        loot.RestoreMatches();
        Assert.Equal(2, host.Writes.Count(e => e == savedA.Entity));
        loot.RestoreMatches(); // already restored; must not write a third time
        Assert.Equal(2, host.Writes.Count(e => e == savedA.Entity));

        // 5. Switching to another world with the exact same Matched count still restores the new world's chests.
        var savedB = Object(21, WorldChest, new(20, 2, 3));
        host.WorldId = "world-b";
        host.Matched = 1;
        host.Props.Clear();
        host.Marks.Clear();
        host.Props[savedB.Entity] = savedB;
        host.Marks[savedB.Entity] = PastedChestLoot.Mark.Of(savedB);
        host.WriteResults.Enqueue(true);
        loot.RestoreMatches();
        Assert.Single(host.Writes, savedB.Entity);
    }

    private sealed class FakePastedChestHost : IPastedChestHost
    {
        public bool WorldAvailable { get; set; } = true;
        public bool BuildAvailable { get; set; } = true;
        public bool EntityDataAvailable { get; set; } = true;
        public bool WorldDataReady { get; set; } = true;
        public bool SupportsTrackedWrites { get; set; } = true;
        public string? WorldId { get; set; } = "world-1";
        public int Matched { get; set; }
        public Dictionary<EntityId, PlacedProp> Props { get; } = [];
        public Dictionary<EntityId, PastedChestLoot.Mark> Marks { get; } = [];
        public HashSet<EntityId> CustomChests { get; } = [];
        public Queue<bool> WriteResults { get; } = new();
        public List<EntityId> Writes { get; } = [];
        public List<EntityId> Removed { get; } = [];
        public IReadOnlyList<EntityId> MarkedEntities => Marks.Keys.ToList();
        public bool HasCustomChestPolicy(EntityId entity) => CustomChests.Contains(entity);
        public bool HasComponent(EntityId entity, string component) => Props.ContainsKey(entity);
        public PlacedProp? GetProp(EntityId entity) => Props.GetValueOrDefault(entity);
        public bool IsPersistent(EntityId entity) => true;
        public bool IsNeverSaved(Guid template) => false;
        public bool HasMark(EntityId entity) => Marks.ContainsKey(entity);
        public bool TryGetMark(EntityId entity, out PastedChestLoot.Mark? mark) => Marks.TryGetValue(entity, out mark);
        public void SetMark(EntityId entity, PastedChestLoot.Mark mark) => Marks[entity] = mark;
        public bool RemoveMark(EntityId entity) => Marks.Remove(entity);
        public Task<bool> WriteSpawnedLootVersionAsync(EntityId entity, uint version)
        {
            Writes.Add(entity);
            return Task.FromResult(WriteResults.Count > 0 ? WriteResults.Dequeue() : true);
        }
        public bool RemoveUnchangedEmptyProp(EntityId entity) { Removed.Add(entity); return Props.Remove(entity); }
    }

    [Fact]
    public async Task Copy_then_paste_round_trips_every_object_kind_with_its_position_turn_and_size()
    {
        var (f, props) = await Area();
        var copy = await f.Run("copy");
        Assert.True(copy.Ok, copy.Text);
        Assert.Contains("7 objects", copy.Text);
        var result = await f.Run("paste", "at=8,0,0");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(7, props.Placements.Count);
        Assert.Equal(Kinds.Select(k => k.Id).Order(), props.PlacedTemplates.Order());
        foreach (var id in Every)
        {
            var source = props.Live[id];
            int i = props.PlacedTemplates.IndexOf(source.Template);
            var placed = props.Placements[i];
            Assert.Equal(new WorldPosition(source.Position.X + 4, source.Position.Y, source.Position.Z), placed.Position);
            Assert.True(Math.Abs(Quaternion.Dot(source.Rotation, placed.Rotation)) > .99999f, source.TemplateName);
            Assert.Equal(PropScales.ToPlace(source.Scale.X), props.Scales[i]);
        }
        Assert.Empty(props.Removed);
    }

    [Fact]
    public async Task Trees_keep_their_own_natural_size_through_copy_and_paste()
    {
        var props = Backend();
        var f = WithObjects(props);
        await f.Select(0, 0, 0, 1, 1, 1);
        props.Live[new(32)] = Object(32, Tree, new(.25, .25, .25), size: .71f);
        props.Live[new(33)] = Object(33, Tree, new(.75, .25, .25), size: 1.07f);
        props.Live[new(34)] = Object(34, Tree, new(.25, .75, .25), size: .9437f);
        Assert.True((await f.Run("copy")).Ok);
        var result = await f.Run("paste", "at=8,0,0");
        Assert.True(result.Ok, result.Text);
        Assert.Equal([.71f, .9437f, 1.07f], props.Scales.Select(s => s!.Value).Order());
        Assert.All(props.Live.Values.Where(p => p.Entity.Value >= 100), p => Assert.Equal(Tree.Id, p.Template));
    }

    [Fact]
    public async Task Cut_and_move_take_trees_furniture_and_stations_and_paste_puts_them_back()
    {
        var (f, props) = await Area();
        var cut = await f.Run("cut");
        Assert.True(cut.Ok, cut.Text);
        Assert.Equal(Every.OrderBy(e => e.Value), props.Removed.OrderBy(e => e.Value));
        Assert.Single(f.World.Entries);
        Assert.DoesNotContain("usual size", cut.Text); // s8-1218: Kiln 32.18's undo keeps each one's size
        var paste = await f.Run("paste", "at=8,0,0");
        Assert.True(paste.Ok, paste.Text);
        Assert.Equal(7, props.Placements.Count);
        Assert.Contains(.83f, props.Scales);
        Assert.Contains(1.07f, props.Scales);

        var (g, moved) = await Area();
        var move = await g.Run("move", "8", "east");
        Assert.True(move.Ok, move.Text);
        Assert.Equal(7, moved.Removed.Count);
        Assert.Equal(7, moved.Placements.Count);
    }

    [Fact]
    public async Task Move_with_only_confirm_keeps_its_default_distance()
    {
        var (f, props) = await Area();
        props.ItemsIn[new(35)] = 1;
        var move = await f.Run("move", "confirm");
        Assert.True(move.Ok, move.Text);
        Assert.Contains(new EntityId(35), props.Removed);
    }

    [Fact]
    public async Task Repeat_copies_every_kind_and_leaves_the_originals()
    {
        var (f, props) = await Area();
        var stack = await f.Run("stack", "2", "east");
        Assert.True(stack.Ok, stack.Text);
        Assert.Equal(14, props.Placements.Count);
        Assert.Empty(props.Removed);
    }

    [Fact]
    public async Task A_Blueprint_carries_every_kind_and_each_size_through_save_and_load()
    {
        var (f, props) = await Area();
        var saved = await f.Run("schem", "save", "grove");
        Assert.True(saved.Ok, saved.Text);
        Assert.True((await f.Run("schem", "load", "grove")).Ok);
        var pasted = await f.Run("paste", "at=8,0,0");
        Assert.True(pasted.Ok, pasted.Text);
        Assert.Equal(Kinds.Select(k => k.Id).Order(), props.PlacedTemplates.Order());
        Assert.Contains(.83f, props.Scales);
        Assert.Contains(1.07f, props.Scales);
    }

    [Fact]
    public async Task Copy_leaves_out_what_this_server_cannot_place_and_says_so_plainly()
    {
        var (f, props) = await Area();
        props.ScaleAvailable = false;
        props.Live[new(34)] = props.Live[new(34)] with { Scale = new(2, 1, 1) };
        var copy = await f.Run("copy");
        Assert.True(copy.Ok, copy.Text);
        Assert.Contains("2 resized objects were left out: this server can't place objects at a different size.", copy.Text);
        Assert.Contains("1 object stretched unevenly was left out", copy.Text);
        Assert.Contains("4 objects", copy.Text);
        var cut = await f.Run("cut");
        Assert.True(cut.Ok, cut.Text);
        Assert.Contains("stayed where they are", cut.Text);
        Assert.Equal(4, props.Removed.Count);
        // Set air removes them anyway: removal places nothing.
        var set = await f.Run("set", "air");
        Assert.True(set.Ok, set.Text);
        Assert.Equal(7, props.Removed.Count);
    }

    [Fact]
    public async Task Copying_a_full_container_says_the_copy_is_empty()
    {
        var (f, props) = await Area();
        props.ItemsIn[new(35)] = 4;
        var copy = await f.Run("copy");
        Assert.True(copy.Ok, copy.Text);
        Assert.Contains("Containers are copied empty", copy.Text);
        Assert.Contains("7 objects", copy.Text);
    }

    [Fact]
    public async Task Without_the_props_right_set_air_changes_the_cells_and_leaves_the_objects()
    {
        var (f, props) = await Area();
        f.Permissions.Nodes[ClipboardFixture.Player.Value].Remove(ShaperNodes.Admin);
        f.Permissions.Grant(ClipboardFixture.Player, ShaperNodes.Use);
        var result = await f.Run("set", "air");
        Assert.True(result.Ok, result.Text);
        Assert.Empty(props.Removed);
        Assert.Contains("Objects stayed where they are: you can't change objects here.", result.Text);
        Assert.Equal(default(Voxel), f.World.Cells[new(0, 0, 0)]);
    }

    [Fact]
    public async Task A_zone_that_forbids_changes_refuses_set_air_before_anything_runs()
    {
        var (f, props) = await Area();
        props.DenyChanges = true;
        var result = await f.Run("set", "air");
        Assert.False(result.Ok);
        Assert.Contains("add -p to the command", result.Text);
        f.World.AssertUntouched();
        Assert.Empty(props.Removed);
    }

    [Fact]
    public async Task Set_air_takes_a_zones_objects_when_an_admin_includes_protected_objects()
    {
        var (f, props) = await Area();
        props.DenyChanges = true;
        var result = await f.RunFlags("set", RequestFlags.IncludeProtected, "air");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(Every.OrderBy(e => e.Value), props.Removed.OrderBy(e => e.Value)); // the same objects as without a zone
        Assert.Single(f.World.Entries);
        Assert.Equal(default(Voxel), f.World.Cells[new(0, 0, 0)]);
    }

    [Fact]
    public async Task A_temporary_set_air_leaves_objects_with_a_note()
    {
        var (f, props) = await Area();
        var result = await f.RunFlags("set", RequestFlags.Temporary, "air");
        Assert.True(result.Ok, result.Text);
        Assert.Empty(props.Removed);
        Assert.Contains("a temporary edit doesn't remove them", result.Text);
    }

    [Fact]
    public async Task A_failed_removal_rolls_the_whole_edit_back()
    {
        var (f, props) = await Area();
        f.Services.Registry.Register(new SetOperation(new FailingRemoval(props, new(34))));
        var result = await f.Run("set", "air");
        Assert.False(result.Ok);
        Assert.Equal(RefusalCode.WorldRefused, result.Code);
        Assert.Contains("couldn't be removed", result.Text);
        Assert.Single(f.World.UndoneEntries); // the objects already gone came back through the edit's own entry
        Assert.Empty(f.World.Written);
    }

    [Fact]
    public async Task Canceling_while_objects_are_removed_says_how_far_it_got_and_keeps_it_as_one_undo_entry()
    {
        // props-clear review: a cancel between two removals was worded as a failure ("The objects couldn't be removed.").
        var (f, props) = await Area();
        f.Services.Registry.Register(new SetOperation(new CancelingRemoval(props, () => f.Pipe.StateOf(ClipboardFixture.Player).Job?.Cancel.Cancel())));
        var result = await f.Run("set", "air");
        Assert.True(result.Ok, result.Text);
        Assert.StartsWith("Stopped partway: 0 cells changed and 1 object removed. Undo takes them back.", result.Text);
        Assert.Single(props.Removed);
        Assert.Empty(f.World.Written);
        Assert.Single(f.World.Entries);
        Assert.Equal(77, result.JournalId);
        Assert.Empty(f.World.UndoneEntries);
    }

    [Theory]
    [InlineData("set", "props=no")]
    [InlineData("excavate", "confirm")]
    [InlineData("cut", "confirm")]
    [InlineData("copy", "trees")]
    public async Task Help_for_an_area_edit_says_what_happens_to_objects(string action, string word)
    {
        var f = WithObjects(Backend());
        var help = await f.Run("help", action);
        Assert.True(help.Ok, help.Text);
        Assert.Contains(word, help.Text);
    }

    [Fact]
    public void The_area_object_set_takes_world_objects_and_placeable_things_but_not_logic()
    {
        Guid Id(int n) => new($"00000000-0000-4000-8000-{n:D12}");
        TemplateInfo T(int n, string name, TemplateKind kind = TemplateKind.Other, bool? neverSaved = false, bool expires = false) =>
            new(Id(n), name, "", kind, true, true, neverSaved, expires);
        var templates = new[]
        {
            T(1, "Scatter_Loot_Grassland_Above_Tree_02_a"), T(2, "T1_Forge_Factory"), T(3, "Props_Furniture_Comfort3_Table_Medium_Cairn"),
            T(4, "LootChest_Random_Wood_T1"), T(5, "LootPickup_Material_Wood_Bush_T1", TemplateKind.Pickup), T(6, "Loot_Node_Material_Stone_Mines_c"),
            T(7, "Prop_Chair", TemplateKind.Prop), T(8, "Buildings_Roofprop_03"), T(9, "Dummy_Prop_Furniture_ColdHeights_Shelf_Wall_Broken_01"),
            T(10, "Flower_Pot_Round_Large_Empty"), T(11, "Craftingstation_Alchemist"), T(12, "dungeons_catacombs_props_4column_a"),
            T(13, "Some_Item_Placed_Thing"),
            T(20, "Spawnpoint_Wolf"), T(21, "Zone_Fog"), T(22, "8kMapLabel_Town"), T(23, "Scatter_VFX_Birds_Crow"), T(24, "Trap_Spikes"),
            T(25, "LootPickup_Generic", TemplateKind.Pickup, neverSaved: true), T(26, "Projectile_Arrow", expires: true),
            T(27, "Enemy_Wolf", TemplateKind.Creature), T(28, "Townsfolk_Blacksmith", TemplateKind.Npc), T(29, "Base_Impact_Zone"),
        };
        var set = PropCatalogue.AreaTemplatesOf(templates, new HashSet<Guid> { Id(13) }).Select(t => t.Name).ToHashSet();
        foreach (var t in templates)
            if (int.Parse(t.Id.ToString()[^12..]) < 20) Assert.Contains(t.Name, set);
            else Assert.DoesNotContain(t.Name, set);
        var catalogue = new PropCatalogue([], () => ["LootChest_Random_Wood_T1"])
        {
            AreaTemplates = PropCatalogue.AreaTemplatesOf(templates, new HashSet<Guid>()).ToArray(),
        };
        Assert.NotNull(catalogue.ResolveObject(Id(1)));
        Assert.Null(catalogue.ResolveObject(Id(4)));
        Assert.True(catalogue.IsBlocked(Id(4)));
        Assert.Null(catalogue.ResolveObject(Id(20)));
        Assert.False(catalogue.IsBlocked(Id(20)));
    }

    [Fact]
    public async Task Items_put_in_a_chest_after_a_cut_preview_stop_the_cut()
    {
        var props = Backend();
        var f = WithObjects(props);
        await f.Select(0, 0, 0, 1, 1, 1);
        props.Live[new(35)] = Object(35, WorldChest, new(.25, .25, .25));
        var preview = await f.RunFlags("cut", RequestFlags.Preview);
        Assert.True(preview.Ok, preview.Text);
        props.ItemsIn[new(35)] = 2;
        var result = await f.Run("cut", "preview.token=" + preview.Data!.GetString("preview.token"));
        Assert.False(result.Ok, result.Text);
        Assert.Contains("The items in a container changed since the preview", result.Text);
        Assert.Empty(props.Removed);
        f.World.AssertUntouched();
    }

    [Fact]
    public async Task Items_put_in_a_chest_while_set_air_reads_the_area_keep_the_chest()
    {
        var (f, props) = await Area();
        f.Services.Registry.Register(new SetOperation(new FillsLater(props, new(35))));
        var result = await f.Run("set", "air");
        Assert.True(result.Ok, result.Text);
        Assert.DoesNotContain(new EntityId(35), props.Removed);
        Assert.Equal(6, props.Removed.Count);
        Assert.Contains("1 object changed in the meantime", result.Text);
    }

    /// <summary>A backend where one container is empty when first checked and holds items after that.</summary>
    private sealed class FillsLater(PropsBackendFake inner, EntityId fills) : IPropWorld
    {
        private int asked;
        public PropCatalogue Catalogue => inner.Catalogue;
        public bool ScaleAvailable => inner.ScaleAvailable;
        public PlacedProp? Get(EntityId entity) => inner.Get(entity);
        public IReadOnlyList<PlacedProp> Query(CellBox box) => inner.Query(box);
        public PropActionResult MayChange(EntityId player, WorldPosition position, bool removal) => inner.MayChange(player, position, removal);
        public PropIdentityState IdentityState(EntityId entity) => inner.IdentityState(entity);
        public EntityId Place(PropTemplate template, WorldPosition position, Quaternion rotation, uint usedItem, BuildOptions options, float? scale = null) =>
            inner.Place(template, position, rotation, usedItem, options, scale);
        public bool Remove(EntityId entity, BuildOptions options) => inner.Remove(entity, options);
        public int? ItemsInside(EntityId entity) => entity == fills ? (asked++ == 0 ? 0 : 3) : inner.ItemsInside(entity);
    }

    /// <summary>A backend whose removal of one object fails.</summary>
    /// <summary>Cancels the request on the first removal (the player pressed cancel while objects were going).</summary>
    private sealed class CancelingRemoval(PropsBackendFake inner, Action cancel) : IPropWorld
    {
        public PropCatalogue Catalogue => inner.Catalogue;
        public bool ScaleAvailable => inner.ScaleAvailable;
        public PlacedProp? Get(EntityId entity) => inner.Get(entity);
        public IReadOnlyList<PlacedProp> Query(CellBox box) => inner.Query(box);
        public PropActionResult MayChange(EntityId player, WorldPosition position, bool removal) => inner.MayChange(player, position, removal);
        public PropIdentityState IdentityState(EntityId entity) => inner.IdentityState(entity);
        public EntityId Place(PropTemplate template, WorldPosition position, Quaternion rotation, uint usedItem, BuildOptions options, float? scale = null) =>
            inner.Place(template, position, rotation, usedItem, options, scale);
        public bool Remove(EntityId entity, BuildOptions options) { cancel(); return inner.Remove(entity, options); }
        public int? ItemsInside(EntityId entity) => inner.ItemsInside(entity);
    }

    private sealed class FailingRemoval(PropsBackendFake inner, EntityId fails) : IPropWorld
    {
        public PropCatalogue Catalogue => inner.Catalogue;
        public bool ScaleAvailable => inner.ScaleAvailable;
        public PlacedProp? Get(EntityId entity) => inner.Get(entity);
        public IReadOnlyList<PlacedProp> Query(CellBox box) => inner.Query(box);
        public PropActionResult MayChange(EntityId player, WorldPosition position, bool removal) => inner.MayChange(player, position, removal);
        public PropIdentityState IdentityState(EntityId entity) => inner.IdentityState(entity);
        public EntityId Place(PropTemplate template, WorldPosition position, Quaternion rotation, uint usedItem, BuildOptions options, float? scale = null) =>
            inner.Place(template, position, rotation, usedItem, options, scale);
        public bool Remove(EntityId entity, BuildOptions options) => entity != fails && inner.Remove(entity, options);
        public int? ItemsInside(EntityId entity) => inner.ItemsInside(entity);
    }

    // ---- The Props tab's move, turn, copy and remove tools take the same objects ----

    private static readonly CuboidSelection TabSelection = new(new(0, 0, 0, 8, 8, 8));

    /// <summary>A chair, a tree (at its own size), a forge and a rock, plus logic and an altar the tools never take.</summary>
    private static PropsFixture TabArea()
    {
        var f = new PropsFixture();
        f.Props.Catalogue = Backend().Catalogue;
        f.Props.Live[new(31)] = PropsFixture.Chair(new(31), new(1, 2, 3));
        f.Props.Live[new(32)] = Object(32, Tree, new(1.5, 2, 3), size: .83f);
        f.Props.Live[new(33)] = Object(33, Station, new(2, 2, 3), flags: PropFlags.Placed);
        f.Props.Live[new(34)] = Object(34, Rock, new(2.5, 2, 3));
        f.Props.Live[new(40)] = new(new(40), SpawnPoint, "Spawnpoint_Wolf", new(1, 2.5, 3), Quaternion.Identity, Vector3.One, 0, TemplateKind.Other, PropFlags.None);
        f.Props.Live[new(41)] = PropsFixture.Chair(new(41), new(1.5, 2.5, 3)) with { Flags = PropFlags.Altar };
        return f;
    }

    private static readonly EntityId[] TabTaken = [new(31), new(32), new(33), new(34)];

    private static PropEditOperation Tool(string id, IPropWorld props) => id switch
    {
        "prop-move" => new MovePropsOperation(props),
        "prop-rotate" => new RotatePropsOperation(props),
        "prop-duplicate" => new DuplicatePropsOperation(props),
        _ => new DeletePropsOperation(props),
    };

    private static async Task<OperationOutcome> RunTool(PropsFixture f, string id, ShaperArgs args, ISelection? selection = null)
    {
        var op = Tool(id, f.Props);
        var ctx = f.Context(id, args, RequestFlags.None, selection);
        op.Footprint(ctx, out var refusal);
        return refusal ?? await op.RunAsync(ctx);
    }

    [Theory]
    [InlineData("prop-move")]
    [InlineData("prop-rotate")]
    [InlineData("prop-duplicate")]
    [InlineData("prop-delete")]
    public async Task Props_tab_tools_take_trees_stations_and_rocks_and_leave_altars_and_logic(string id)
    {
        var f = TabArea();
        var result = await RunTool(f, id, new ShaperArgs().Set("dx", 1).Set("yaw", 90), TabSelection);
        Assert.True(result.Ok, result.Text);
        Assert.Contains(id == "prop-delete" ? "Remove objects: removed 4 objects." : ": 4 props.", result.Text);
        Assert.Contains(id == "prop-duplicate" ? "1 Flame Altar or protected object was left out." : "1 Flame Altar or protected object was left in place.", result.Text);
        if (id == "prop-duplicate") Assert.Empty(f.Props.Removed);
        else
        {
            Assert.Equal(TabTaken, f.Props.Removed.OrderBy(e => e.Value));
            // s8-1218: Kiln 32.18's undo puts the tree back at its own size, so the reply no longer warns about it.
            Assert.DoesNotContain("usual size", result.Text);
        }
        if (id == "prop-delete") Assert.Empty(f.Props.Placements);
        else
        {
            Assert.Equal(new[] { PropsCatalogueTests.ChairId, Tree.Id, Station.Id, Rock.Id }.Order(), f.Props.PlacedTemplates.Order());
            Assert.Contains(.83f, f.Props.Scales); // the tree keeps its own size
        }
        Assert.True(f.Props.Live.ContainsKey(new(40)));
        Assert.True(f.Props.Live.ContainsKey(new(41)));
    }

    [Theory]
    [InlineData("prop-move")]
    [InlineData("prop-rotate")]
    [InlineData("prop-delete")]
    public async Task Props_tab_tools_leave_objects_with_special_settings_and_say_so(string id)
    {
        var f = TabArea();
        f.Props.IdentityStates[new(33)] = (int)PropIdentityState.NetworkHold;
        var result = await RunTool(f, id, new ShaperArgs().Set("dx", 1), TabSelection);
        Assert.True(result.Ok, result.Text);
        Assert.Contains("1 object with special settings stayed where it is. Remove its settings to include it.", result.Text);
        Assert.DoesNotContain(new EntityId(33), f.Props.Removed);
        Assert.Equal(3, f.Props.Removed.Count);
        // One aimed object with special settings gets the exact reason instead of a count.
        var single = await RunTool(f, id, new ShaperArgs().Set("entity", 33).Set("dx", 1));
        Assert.False(single.Ok);
        Assert.Contains("This prop is hidden from some players", single.Text);
    }

    [Fact]
    public async Task Removing_a_set_up_loot_chest_in_the_props_tab_says_to_clear_it_first()
    {
        var f = TabArea();
        f.Props.IdentityStates[new(31)] = (int)PropIdentityState.LootChest;
        var single = await RunTool(f, "prop-delete", new ShaperArgs().Set("entity", 31));
        Assert.False(single.Ok);
        Assert.Equal("This is a set-up loot chest. Remove its loot settings first (World tools > Loot chests > Saved chests), then the chest.", single.Text);
        Assert.Empty(f.Props.Removed);
    }

    [Theory]
    [InlineData("prop-delete")]
    [InlineData("prop-move")]
    public async Task A_container_with_items_needs_confirm_in_the_props_tab(string id)
    {
        var f = TabArea();
        f.Props.Live[new(35)] = Object(35, WorldChest, new(3, 2, 3));
        f.Props.ItemsIn[new(35)] = 4;
        var refused = await RunTool(f, id, new ShaperArgs().Set("entity", 35).Set("dx", 1));
        Assert.False(refused.Ok);
        Assert.Contains("1 container with items stayed where it is: removing it destroys its items.", refused.Text);
        Assert.Contains($"To remove it anyway: /sh {id} entity=35 dx=1 confirm", refused.Text);
        Assert.Empty(f.Props.Removed);

        var done = await RunTool(f, id, new ShaperArgs().Set("entity", 35).Set("dx", 1).Set("confirm", true));
        Assert.True(done.Ok, done.Text);
        Assert.Equal(new EntityId(35), Assert.Single(f.Props.Removed));
        Assert.Contains("Removing 1 container takes the items in it too; Undo brings the items back.", done.Text);
    }

    [Fact]
    public async Task Items_put_in_a_container_after_the_preview_stop_its_removal()
    {
        var f = TabArea();
        f.Props.Live[new(35)] = Object(35, WorldChest, new(3, 2, 3));
        var op = new DeletePropsOperation(f.Props);
        var preview = f.Context("prop-delete", new ShaperArgs().Set("entity", 35), RequestFlags.Preview);
        op.Footprint(preview, out var refusal);
        Assert.Null(refusal);
        var ready = await op.RunAsync(preview);
        Assert.True(ready.Ok, ready.Text);
        f.Props.ItemsIn[new(35)] = 2;
        preview.Args.Set("preview.token", ready.Data!.GetString("preview.token"));
        var apply = new OperationContext(preview.Caller, preview.Request with { Flags = 0 }, preview.State, f.World, preview.Grant, null, null, null, default)
        { Edit = preview.Edit };
        op.Footprint(apply, out refusal);
        Assert.Null(refusal);
        var result = await op.RunAsync(apply);
        Assert.False(result.Ok);
        Assert.Contains("A container changed since the preview", result.Text);
        Assert.Empty(f.Props.Removed);
    }

    [Fact]
    public async Task Copying_a_container_in_the_props_tab_copies_it_empty_and_says_so()
    {
        var f = TabArea();
        f.Props.Live[new(35)] = Object(35, WorldChest, new(3, 2, 3));
        f.Props.ItemsIn[new(35)] = 4;
        var result = await RunTool(f, "prop-duplicate", new ShaperArgs().Set("entity", 35).Set("dx", 1));
        Assert.True(result.Ok, result.Text);
        Assert.Contains("Containers are copied empty; their items stay in the originals.", result.Text);
        Assert.Equal(WorldChest.Id, Assert.Single(f.Props.PlacedTemplates));
        Assert.Equal(new EntityId(100), Assert.Single(f.Props.GuardedChests));
        Assert.Empty(f.Props.Removed);
    }

    [Fact]
    public async Task Selecting_props_takes_trees_and_stations_and_the_tools_use_that_selection()
    {
        var f = TabArea();
        var ctx = f.Context("props-select", new ShaperArgs(), selection: TabSelection);
        Assert.Contains("Selected 4 props.", (await new SelectPropsOperation(f.Props).RunAsync(ctx)).Text);
        var op = new DeletePropsOperation(f.Props);
        var delete = new OperationContext(ctx.Caller, new(2, "prop-delete", null, new ShaperArgs().Set("picked", true), 0), ctx.State, f.World, ctx.Grant,
            null, null, null, default) { Edit = ctx.Edit };
        op.Footprint(delete, out var refusal);
        Assert.Null(refusal);
        Assert.True((await op.RunAsync(delete)).Ok);
        Assert.Equal(TabTaken, f.Props.Removed.OrderBy(e => e.Value));
    }

    [Fact]
    public void Props_tab_usage_offers_confirm_where_the_tool_removes_objects()
    {
        var props = Backend();
        Assert.EndsWith("[confirm]", new DeletePropsOperation(props).Usage);
        Assert.EndsWith("[confirm]", new MovePropsOperation(props).Usage);
        Assert.EndsWith("[confirm]", new RotatePropsOperation(props).Usage);
        Assert.DoesNotContain("confirm", new DuplicatePropsOperation(props).Usage);
    }
}
