using System.Numerics;
using Kiln;
using KilnShaper.Core.Clipboard;
using KilnShaper.Ops;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Server;
using Xunit;
using CoreCell = KilnShaper.Core.Cell;

namespace KilnShaper.Tests;

public sealed class ClipboardPropsTests
{
    private static ClipboardFixture WithProps(PropsBackendFake props)
    {
        var f = new ClipboardFixture();
        foreach (var op in new ClipboardOperation[] { new CopyOperation(props), new CutOperation(props), new PasteOperation(props),
            new RotateClipboardOperation(props), new FlipClipboardOperation(props), new StackOperation(props), new MoveOperation(props), new SchemOperation(props) })
            f.Services.Registry.Register(op);
        return f;
    }

    [Fact]
    public async Task Cells_and_props_join_the_one_undo_entry_without_refunds()
    {
        var props = new PropsBackendFake();
        var f = WithProps(props);
        await f.Select(0, 0, 0, 1, 1, 1);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        var q = Quaternion.CreateFromYawPitchRoll(.7f, -.4f, .2f);
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(.25, .25, .25)) with { Rotation = q, ItemId = 71 };
        Assert.True((await f.Run("copy")).Ok);
        var preview = await f.RunFlags("paste", RequestFlags.Preview, "at=8,0,0");
        Assert.True(preview.Ok, preview.Text);
        Assert.Empty(props.Placements);
        Assert.Empty(props.Removed);
        f.World.AssertUntouched();
        var result = await f.Run("paste", "at=8,0,0");
        Assert.True(result.Ok, result.Text);
        Assert.Single(f.World.Entries);
        Assert.Single(props.Placements);
        Assert.Same(f.World.Entries[^1].Options, props.LastOptions);
        Assert.Equal(ClipboardFixture.Player, props.LastOptions!.Actor);
        Assert.Equal(uint.MaxValue, props.Placements[0].Item);
        Assert.Equal(new WorldPosition(4.25, .25, .25), props.Placements[0].Position);
        Assert.True(Math.Abs(Quaternion.Dot(q, props.Placements[0].Rotation)) > .99999f);
    }

    [Fact]
    public async Task Rotated_boundary_prop_is_included_in_the_checked_paste()
    {
        var props = new PropsBackendFake();
        var f = WithProps(props);
        await f.Select(0, 0, 0, 1, 0, 0);
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(0, 0, 0));
        Assert.True((await f.Run("copy")).Ok);
        Assert.True((await f.Run("rotate", "90")).Ok);
        var result = await f.Run("paste", "at=8,0,0");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(new WorldPosition(4, 0, 1), props.Placements.Single().Position);
    }

    [Fact]
    public async Task No_props_right_omits_objects_but_allows_the_cells_and_says_so()
    {
        var props = new PropsBackendFake();
        var f = WithProps(props);
        await f.Select(0, 0, 0, 1, 1, 1);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(.25, .25, .25));
        Assert.True((await f.Run("copy")).Ok);
        f.Permissions.Nodes[ClipboardFixture.Player.Value].Remove(ShaperNodes.Admin);
        f.Permissions.Grant(ClipboardFixture.Player, ShaperNodes.Use);
        var result = await f.Run("paste", "at=8,0,0");
        Assert.True(result.Ok, result.Text);
        Assert.Contains("left out", result.Text);
        Assert.Empty(props.Placements);
        Assert.Equal(Voxel.Of(5), f.World.Cells[new(8, 0, 0)]);
        result = await f.Run("copy");
        Assert.True(result.Ok, result.Text);
        Assert.Contains("left out", result.Text);
        Assert.Empty(((ClipboardStore)f.Pipe.StateOf(ClipboardFixture.Player).Clipboard!).Value!.Props.ToArray());
    }

    [Fact]
    public async Task Cut_and_move_leave_identity_bound_objects_in_place_and_refuse_temporary_props()
    {
        var props = new PropsBackendFake();
        var f = WithProps(props);
        await f.Select(0, 0, 0, 1, 1, 1);
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(.25, .25, .25));
        props.IdentityStates[new(31)] = 1;
        // props-clear: an object with special settings stays where it is (with a note); the rest of the move goes ahead.
        var result = await f.Run("move", "2", "east");
        Assert.True(result.Ok, result.Text);
        Assert.Contains("special settings", result.Text);
        Assert.Empty(props.Removed);
        Assert.Empty(props.Placements);
        f.World.Groups.Clear(); f.World.Written.Clear();
        props.IdentityStates.Clear();
        result = await f.RunFlags("cut", RequestFlags.Temporary);
        Assert.False(result.Ok);
        Assert.Contains("Choose Kept in Settings", result.Text);
        f.World.AssertUntouched();
        Assert.Empty(props.Removed);
    }

    [Fact]
    public async Task Props_no_and_altar_filtering_leave_source_entities_alone()
    {
        var props = new PropsBackendFake();
        var f = WithProps(props);
        await f.Select(0, 0, 0, 1, 1, 1);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(.25, .25, .25)) with { Flags = PropFlags.Altar };
        Assert.True((await f.Run("cut", "props=no")).Ok);
        Assert.Empty(props.Removed);
        Assert.True((await f.Run("copy")).Ok);
        Assert.Empty(((ClipboardStore)f.Pipe.StateOf(ClipboardFixture.Player).Clipboard!).Value!.Props.ToArray());
    }

    [Fact]
    public async Task Prop_envelope_gets_base_checks_not_only_the_anchor()
    {
        var props = new PropsBackendFake();
        var f = WithProps(props);
        await f.Select(0, 0, 0, 0, 0, 0);
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(0, 0, 0));
        Assert.True((await f.Run("copy")).Ok);
        f.Permissions.Nodes[ClipboardFixture.Player.Value].Remove(ShaperNodes.Admin);
        f.Permissions.Grant(ClipboardFixture.Player, ShaperNodes.Use, ShaperNodes.Props);
        f.Guard.Bases.Add(new("Neighbour", new(7, -1, -1, 1, 3, 3), false, "You can't build in Neighbour."));
        var result = await f.Run("paste", "at=8,0,0");
        Assert.Equal(RefusalCode.Base, result.Code);
        f.World.AssertUntouched();
        Assert.Empty(props.Placements);
    }

    [Fact]
    public async Task A_changed_prop_after_preview_is_refused_before_the_job()
    {
        var props = new PropsBackendFake();
        var f = WithProps(props);
        await f.Select(0, 0, 0, 1, 1, 1);
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(.25, .25, .25));
        var preview = await f.RunFlags("move", RequestFlags.Preview, "2", "east");
        Assert.True(preview.Ok, preview.Text);
        props.Live[new(31)] = props.Live[new(31)] with { Position = new(.3, .25, .25) };
        var result = await f.Run("move", "2", "east", "preview.token=" + preview.Data!.GetString("preview.token"));
        Assert.False(result.Ok);
        Assert.Contains("changed", result.Text);
        f.World.AssertUntouched();
        Assert.Empty(props.Placements);
    }

    [Fact]
    public async Task Zone_denial_prevents_the_entire_cell_and_prop_edit()
    {
        var props = new PropsBackendFake();
        var f = WithProps(props);
        await f.Select(0, 0, 0, 1, 1, 1);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(.25, .25, .25));
        await f.Run("copy");
        props.DenyChanges = true;
        var result = await f.Run("paste", "at=8,0,0");
        Assert.False(result.Ok);
        Assert.Contains("This area doesn't allow changing objects.", result.Text);
        f.World.AssertUntouched();
        Assert.Empty(props.Placements);
    }

    [Theory]
    [InlineData("paste", "at=8,0,0", 1, 0)]
    [InlineData("stack", "2 east", 2, 0)]
    [InlineData("move", "8 east", 1, 1)]
    [InlineData("cut", "", 0, 1)]
    public async Task An_admin_who_includes_protected_objects_copies_and_moves_in_a_zone_with_the_objects(string action, string args, int placed, int removed)
    {
        var props = new PropsBackendFake();
        var f = WithProps(props);
        await f.Select(0, 0, 0, 1, 1, 1);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(.25, .25, .25));
        Assert.True((await f.Run("copy")).Ok);
        props.DenyChanges = true;
        string[] words = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var without = await f.Run(action, words);
        Assert.False(without.Ok);
        Assert.Contains("add -p to the command", without.Text);
        f.World.AssertUntouched();
        var result = await f.RunFlags(action, RequestFlags.IncludeProtected, words);
        Assert.True(result.Ok, result.Text);
        Assert.Equal((placed, removed), (props.Placements.Count, props.Removed.Count));
        Assert.Single(f.World.Entries);
    }

    [Theory]
    [InlineData("east-west")]
    [InlineData("north-south")]
    [InlineData("up-down")]
    public async Task Mirror_round_trips_props_and_rotation_composes_like_the_game(string axis)
    {
        var props = new PropsBackendFake();
        var f = WithProps(props);
        await f.Select(0, 0, 0, 1, 1, 1);
        var q = Quaternion.CreateFromYawPitchRoll(.7f, -.4f, .2f);
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(.25, .25, .25)) with { Rotation = q };
        await f.Run("copy");
        for (int i = 0; i < 4; i++) Assert.True((await f.Run("rotate", "90")).Ok);
        for (int i = 0; i < 2; i++) Assert.True((await f.Run("flip", axis)).Ok);
        var result = await f.Run("paste", "at=8,0,0");
        Assert.True(result.Ok, result.Text);
        Assert.True(Math.Abs(Quaternion.Dot(q, props.Placements.Single().Rotation)) > .99999f);
        Assert.Equal(new WorldPosition(4.25, .25, .25), props.Placements.Single().Position);
    }

    [Fact]
    public async Task Stack_counts_objects_and_cut_removes_them_in_the_cells_undo_entry()
    {
        var props = new PropsBackendFake();
        var f = WithProps(props);
        await f.Select(0, 0, 0, 0, 0, 0);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(.25, .25, .25));
        var stack = await f.Run("stack", "3", "east");
        Assert.True(stack.Ok, stack.Text);
        Assert.Equal(3, props.Placements.Count);
        Assert.Single(f.World.Entries);
        var cut = await f.Run("cut");
        Assert.True(cut.Ok, cut.Text);
        Assert.Equal(new EntityId(31), Assert.Single(props.Removed));
        Assert.Same(f.World.Entries[^1].Options, props.LastOptions);
    }

    [Fact]
    public void Clipboard_cap_refuses_replacement_and_preserves_old_value()
    {
        var small = new CellClipboard(1, 1, 1, [CoreCell.Of(5)]);
        var store = new ClipboardStore(10);
        Assert.True(store.TrySet(small));
        Assert.Equal(5, store.Bytes);
        Assert.False(store.TrySet(new(3, 1, 1, [CoreCell.Of(5), CoreCell.Of(5), CoreCell.Of(5)])));
        Assert.Same(small, store.Value);
        Assert.Equal(1, store.Revision);
    }

    [Fact]
    public async Task Token_freezes_the_plan_and_keeps_intervening_edits()
    {
        var f = new ClipboardFixture();
        await f.Select(0, 0, 0, 1, 0, 0);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        f.World.Cells[new(1, 0, 0)] = Voxel.Of(9);
        await f.Run("copy");
        var preview = await f.RunFlags("paste", RequestFlags.Preview, "at=8,0,0");
        Assert.True(preview.Ok, preview.Text);
        Assert.NotNull(KilnShaper.Preview.PreviewMarker.Read(preview.Data!));
        string token = preview.Data!.GetString("preview.token");
        // 1.5.1: only the world changes after the preview; a turn or a new copy would refuse the token (the tests below).
        f.World.Cells[new(8, 0, 0)] = Voxel.Of(12);
        var result = await f.Run("paste", "at=8,0,0", "preview.token=" + token);
        Assert.True(result.Ok, result.Text);
        Assert.Equal(Voxel.Of(12), f.World.Cells[new(8, 0, 0)]);
        Assert.Equal(Voxel.Of(9), f.World.Cells[new(9, 0, 0)]);
        Assert.False((await f.Run("paste", "at=8,0,0", "preview.token=" + token)).Ok);
    }

    /// <summary>1.5.1: a turn or mirror after the paste preview (<c>//rotate</c> typed in chat, which the client's R tracking
    /// never sees) makes the frozen plan stale: Enter is refused in words and places nothing, and the new preview places
    /// the turned clipboard. The answer to the turn carries <see cref="ClipboardOperation.TurnedKey"/>, so a chat command's
    /// answer goes to the client too, which builds the preview again.</summary>
    [Theory]
    [InlineData("rotate", "90")]
    [InlineData("flip", "east-west")]
    public async Task A_turn_after_the_paste_preview_refuses_the_old_plan(string op, string arg)
    {
        var f = new ClipboardFixture();
        await f.Select(0, 0, 0, 1, 0, 0);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        f.World.Cells[new(1, 0, 0)] = Voxel.Of(9);
        await f.Run("copy");
        var preview = await f.RunFlags("paste", RequestFlags.Preview, "at=8,0,0");
        string token = preview.Data!.GetString("preview.token");
        var turned = await f.Run(op, arg);
        Assert.True(turned.Ok, turned.Text);
        Assert.NotNull(turned.Data?.Get(ClipboardOperation.TurnedKey));
        Assert.True(KilnShaper.Server.ShaperServer.ToClient(turned));
        int groups = f.World.Groups.Count;
        var stale = await f.Run("paste", "at=8,0,0", "preview.token=" + token);
        Assert.False(stale.Ok);
        Assert.Contains("turned or changed", stale.Text);
        Assert.Equal(groups, f.World.Groups.Count);
        // A preview made after the turn places it.
        var again = await f.RunFlags("paste", RequestFlags.Preview, "at=8,0,0");
        Assert.True((await f.Run("paste", "at=8,0,0", "preview.token=" + again.Data!.GetString("preview.token"))).Ok);
    }

    /// <summary>1.5.1: a new copy after the paste preview changes the clipboard too: the old plan is refused in words that
    /// also say to preview again (no new preview comes by itself), and a preview made after places the new copy.</summary>
    [Fact]
    public async Task A_new_copy_after_the_paste_preview_refuses_the_old_plan_and_a_new_preview_places_it()
    {
        var f = new ClipboardFixture();
        await f.Select(0, 0, 0, 1, 0, 0);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        f.World.Cells[new(1, 0, 0)] = Voxel.Of(9);
        await f.Run("copy");
        string token = (await f.RunFlags("paste", RequestFlags.Preview, "at=8,0,0")).Data!.GetString("preview.token");
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(6);
        await f.Run("copy");
        var stale = await f.Run("paste", "at=8,0,0", "preview.token=" + token);
        Assert.False(stale.Ok);
        Assert.Contains("turned or changed", stale.Text);
        Assert.Contains("so nothing was placed", stale.Text);
        f.World.AssertUntouched();
        var again = await f.RunFlags("paste", RequestFlags.Preview, "at=8,0,0");
        Assert.True((await f.Run("paste", "at=8,0,0", "preview.token=" + again.Data!.GetString("preview.token"))).Ok);
        Assert.Equal(Voxel.Of(6), f.World.Cells[new(8, 0, 0)]);
    }

    /// <summary>1.5.1: a turn that lands while the preview is being made (after its plan was read, before it was saved) must not
    /// stamp the old plan with the new clipboard: the preview's token is refused, not placed.</summary>
    [Fact]
    public async Task A_turn_while_the_paste_preview_is_made_still_refuses_that_preview()
    {
        var f = new ClipboardFixture();
        await f.Select(0, 0, 0, 1, 0, 0);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        f.World.Cells[new(1, 0, 0)] = Voxel.Of(9);
        await f.Run("copy");
        f.Replies.DuringPreview = () =>
        {
            var store = (ClipboardStore)f.Pipe.StateOf(ClipboardFixture.Player).Clipboard!;
            Assert.True(store.TrySet(store.Value!));   // what a //rotate does to the revision
        };
        var preview = await f.RunFlags("paste", RequestFlags.Preview, "at=8,0,0");
        f.Replies.DuringPreview = null;
        var stale = await f.Run("paste", "at=8,0,0", "preview.token=" + preview.Data!.GetString("preview.token"));
        Assert.False(stale.Ok);
        Assert.Contains("turned or changed", stale.Text);
        f.World.AssertUntouched();
    }

    [Fact]
    public async Task Turning_clipboard_metadata_does_not_need_a_world_read_or_paste_target()
    {
        var f = new ClipboardFixture();
        await f.Select(0, 0, 0, 0, 0, 0);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        await f.Run("copy");
        f.World.Reads.Clear();
        f.Locator.Positions.Clear();
        f.World.Available = false;
        var result = await f.Run("rotate", "90");
        Assert.True(result.Ok, result.Text);
        Assert.True((await f.Run("flip", "east-west")).Ok);
        Assert.Empty(f.World.Reads);
        f.World.AssertUntouched();
    }

    [Fact]
    public async Task Changed_preview_arguments_refuse_without_a_job()
    {
        var f = new ClipboardFixture();
        await f.Select(0, 0, 0, 0, 0, 0);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        await f.Run("copy");
        var preview = await f.RunFlags("paste", RequestFlags.Preview, "at=8,0,0");
        var result = await f.Run("paste", "at=9,0,0", "preview.token=" + preview.Data!.GetString("preview.token"));
        Assert.False(result.Ok);
        Assert.Contains("preview", result.Text, StringComparison.OrdinalIgnoreCase);
        f.World.AssertUntouched();
    }

    [Theory]
    [InlineData(true, "Canceled. Everything it changed is back as it was.")]
    [InlineData(false, "Canceled. Some of what it changed could not be put back.")]
    public async Task Canceling_while_objects_are_placed_says_canceled_not_failed(bool putBack, string words)
    {
        // box-cap (props-clear review): a cancel between two placements was worded as a failure ("The objects couldn't be changed.").
        var props = new PropsBackendFake();
        var f = WithProps(props);
        await f.Select(0, 0, 0, 1, 1, 1);
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(.25, .25, .25));
        props.Live[new(32)] = PropsFixture.Chair(new(32), new(.75, .25, .25));
        Assert.True((await f.Run("copy")).Ok);
        f.World.UndoEntryCompletes = putBack;
        f.Services.Registry.Register(new PasteOperation(new CancelingPlace(props, () => f.Pipe.StateOf(ClipboardFixture.Player).Job?.Cancel.Cancel())));
        var result = await f.Run("paste", "at=8,0,0");
        Assert.False(result.Ok);
        Assert.Equal(words, result.Text);
        Assert.Single(f.World.UndoneEntries); // the objects already in were taken back through the edit's own entry
        Assert.Empty(f.World.Written);
    }

    /// <summary>Cancels the request on the first placement (the player pressed cancel while objects were going in).</summary>
    private sealed class CancelingPlace(PropsBackendFake inner, Action cancel) : IPropWorld
    {
        public PropCatalogue Catalogue => inner.Catalogue;
        public PlacedProp? Get(EntityId entity) => inner.Get(entity);
        public IReadOnlyList<PlacedProp> Query(CellBox box) => inner.Query(box);
        public PropActionResult MayChange(EntityId player, WorldPosition position, bool removal) => inner.MayChange(player, position, removal);
        public PropIdentityState IdentityState(EntityId entity) => inner.IdentityState(entity);
        public EntityId Place(PropTemplate template, WorldPosition position, Quaternion rotation, uint usedItem, BuildOptions options, float? scale = null)
        {
            cancel();
            return inner.Place(template, position, rotation, usedItem, options, scale);
        }
        public bool Remove(EntityId entity, BuildOptions options) => inner.Remove(entity, options);
        public int? ItemsInside(EntityId entity) => inner.ItemsInside(entity);
    }
}
