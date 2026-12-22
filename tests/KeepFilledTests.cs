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

/// <summary>s8-1218 item 3: Kiln 32.18's <c>BuildOptions.KeepFilledContainers</c> / <c>Build.TryRemoveProp</c>. When the
/// player didn't say <c>confirm</c>, every removal asks Kiln to keep an object that holds items (or whose items can't be read),
/// so the check happens right before the game removes it. Kiln's refusals (HoldsItems, ItemsUnreadable) come back as the
/// plain words Shaper already uses for those objects.</summary>
public sealed class KeepFilledTests
{
    private static readonly EntityId Chair = new(31), Chest = new(35), Rock = new(37);

    private static async Task<(ClipboardFixture F, PropsBackendFake Props)> Area(bool patches)
    {
        var props = PropsClearTests.Backend();
        var f = new ClipboardFixture();
        f.World.PatchCells = patches;
        foreach (var op in new IShaperOperation[] { new SetOperation(props), new CutOperation(props), new MoveOperation(props) })
            f.Services.Registry.Register(op);
        await f.Select(0, 0, 0, 3, 1, 1);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        props.Live[Chair] = PropsFixture.Chair(Chair, new(.25, .25, .25));
        props.Live[Chest] = PropsClearTests.Object(35, PropsClearTests.WorldChest, new(.25, .75, .25));
        props.Live[Rock] = PropsClearTests.Object(37, PropsClearTests.Rock, new(1.25, .75, .25));
        return (f, props);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Without_confirm_a_chest_that_got_items_at_the_removal_stays_and_says_why(bool patches)
    {
        var (f, props) = await Area(patches);
        props.FilledAtRemoval[Chest] = PropRemoval.HoldsItems;
        var result = await f.Run("set", "air");
        Assert.True(result.Ok, result.Text);
        Assert.All(props.TryRemovals, r => Assert.True(r.KeepFilled));
        Assert.Equal([Chair, Rock], props.Removed.OrderBy(e => e.Value));
        Assert.True(props.Live.ContainsKey(Chest));
        Assert.Contains("1 container with items stayed where it is: removing it destroys its items. To remove it anyway: /sh set air confirm", result.Text);
        Assert.DoesNotContain("changed in the meantime", result.Text);
        Assert.Equal(2, result.Data!.GetInt("props"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Without_confirm_an_object_whose_items_cant_be_read_at_the_removal_stays(bool patches)
    {
        var (f, props) = await Area(patches);
        props.FilledAtRemoval[Chest] = PropRemoval.ItemsUnreadable;
        var result = await f.Run("set", "air");
        Assert.True(result.Ok, result.Text);
        Assert.True(props.Live.ContainsKey(Chest));
        Assert.Contains("1 object stayed where it is: Shaper can't check it for items right now. To remove it anyway: /sh set air confirm", result.Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task With_confirm_the_removals_go_without_the_switch(bool patches)
    {
        var (f, props) = await Area(patches);
        props.FilledAtRemoval[Chest] = PropRemoval.HoldsItems;
        var result = await f.Run("set", "air", "confirm");
        Assert.True(result.Ok, result.Text);
        Assert.NotEmpty(props.TryRemovals);
        Assert.All(props.TryRemovals, r => Assert.False(r.KeepFilled));
        Assert.Contains(Chest, props.Removed);
        Assert.DoesNotContain("stayed where it is", result.Text);
    }

    [Theory]
    [InlineData(false, "cut")]
    [InlineData(true, "cut")]
    [InlineData(true, "move")]
    public async Task A_cut_or_move_whose_chest_got_items_goes_back_whole_and_says_how_to_go_ahead(bool patches, string op)
    {
        var (f, props) = await Area(patches);
        props.FilledAtRemoval[Chest] = PropRemoval.HoldsItems;
        string[] words = op == "move" ? ["8", "east"] : [];
        var result = await f.Run(op, words);
        Assert.False(result.Ok, result.Text);
        Assert.Equal(RefusalCode.WorldRefused, result.Code);
        Assert.StartsWith("A container got items in the meantime, and removing it would destroy them.", result.Text);
        Assert.EndsWith("To go ahead anyway: /sh " + string.Join(' ', words.Prepend(op).Append("confirm")), result.Text);
        Assert.True(props.Live.ContainsKey(Chest));
        Assert.All(props.TryRemovals, r => Assert.True(r.KeepFilled));
    }

    [Fact]
    public async Task Prop_delete_keeps_a_chest_kiln_found_items_in_and_removes_the_rest()
    {
        var f = new PropsFixture();
        f.Props.Live[new(10)] = PropsFixture.Chair(new(10), new(1, 2, 3));
        f.Props.Live[new(11)] = PropsFixture.Chair(new(11), new(1.5, 2, 3));
        f.Props.FilledAtRemoval[new(11)] = PropRemoval.HoldsItems;
        var op = new DeletePropsOperation(f.Props);
        var ctx = f.Context("prop-delete", new ShaperArgs(), selection: new CuboidSelection(new(0, 0, 0, 8, 8, 8)));
        op.Footprint(ctx, out var refusal);
        Assert.Null(refusal);
        var result = await op.RunAsync(ctx);
        Assert.True(result.Ok, result.Text);
        Assert.Equal([new EntityId(10)], f.Props.Removed);
        Assert.True(f.Props.Live.ContainsKey(new(11)));
        Assert.All(f.Props.TryRemovals, r => Assert.True(r.KeepFilled));
        Assert.Contains("1 container with items stayed where it is: removing it destroys its items.", result.Text);
        Assert.Contains("removed 1 object.", result.Text);
    }

    [Fact]
    public async Task A_hands_put_down_whose_object_got_items_leaves_exactly_the_old_one()
    {
        var f = new PropsFixture();
        var chair = PropsFixture.Chair(new(10), new(1, 2, 3));
        f.Props.Live[chair.Entity] = chair;
        f.Props.FilledAtRemoval[chair.Entity] = PropRemoval.HoldsItems;
        var op = new MovePropsOperation(f.Props);
        var ctx = f.Context("prop-move", PropsFixture.Position(5, 2, 3).Set("entity", 10).Set("held", "t1"));
        op.Footprint(ctx, out var refusal);
        var result = refusal ?? await op.RunAsync(ctx);
        Assert.False(result.Ok, result.Text);
        Assert.Equal(chair, Assert.Single(f.Props.Live.Values));
        Assert.True(Assert.Single(f.Props.TryRemovals, r => r.Entity == chair.Entity).KeepFilled);
        Assert.Contains("changed since you picked it up", result.Text);
    }

    [Fact]
    public void A_world_without_TryRemoveProp_removes_as_before_and_maps_a_failure()
    {
        IPropWorld world = new OnlyRemove();
        Assert.Equal(PropRemoval.Removed, world.TryRemove(new(1), BuildOptions.Default, keepFilled: true));
        Assert.Equal(PropRemoval.Failed, world.TryRemove(new(2), BuildOptions.Default, keepFilled: true));
    }

    private sealed class OnlyRemove : IPropWorld
    {
        public PropCatalogue Catalogue => new([], () => []);
        public PlacedProp? Get(EntityId entity) => null;
        public IReadOnlyList<PlacedProp> Query(CellBox box) => [];
        public PropActionResult MayChange(EntityId player, WorldPosition position, bool removal) => PropActionResult.Done();
        public PropIdentityState IdentityState(EntityId entity) => PropIdentityState.None;
        public EntityId Place(PropTemplate template, WorldPosition position, Quaternion rotation, uint usedItem, BuildOptions options, float? scale = null) => EntityId.None;
        public bool Remove(EntityId entity, BuildOptions options) => entity.Value == 1;
    }
}
