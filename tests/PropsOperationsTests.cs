using System.Numerics;
using Kiln;
using KilnShaper.Core.Texts;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using Xunit;

namespace KilnShaper.Tests;

public sealed class PropsOperationsTests
{
    [Fact]
    public async Task Exact_mid_air_placement_has_no_refund_and_one_group()
    {
        var f = new PropsFixture();
        var ctx = f.Context("prop-place", PropsFixture.Position(3.25, 61.75, 8.125).Set("template", "Prop_Chair"));
        var op = new PlacePropOperation(f.Props);
        var area = op.Footprint(ctx, out var refusal);
        Assert.Null(refusal);
        Assert.Equal(1, area.Cells);
        var result = await op.RunAsync(ctx);
        Assert.True(result.Ok, result.Text);
        Assert.Equal(new WorldPosition(3.25, 61.75, 8.125), f.Props.Placements.Single().Position);
        Assert.Equal(uint.MaxValue, f.Props.Placements.Single().Item);
        Assert.Equal(1, f.World.Groups);
        Assert.Equal(42, result.JournalId);
        Assert.Equal(new EntityId(7), f.Props.LastOptions!.Actor);
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("bad")]
    [InlineData("2147483648")]
    public void Bad_position_is_refused_before_a_transaction(string x)
    {
        var f = new PropsFixture();
        var ctx = f.Context("prop-place", PropsFixture.Position(1, 2, 3).Set("x", x).Set("template", "Prop_Chair"));
        new PlacePropOperation(f.Props).Footprint(ctx, out var refusal);
        Assert.NotNull(refusal);
        Assert.Equal(RefusalCode.BadArguments, refusal.Code);
        Assert.Equal(0, f.World.Groups);
    }

    [Fact]
    public void Missing_position_unknown_or_unsafe_template_and_malformed_rotation_are_refused()
    {
        var f = new PropsFixture();
        foreach (var args in new[] { new ShaperArgs().Set("template", "Prop_Chair"),
            PropsFixture.Position(1, 2, 3).Set("template", "unknown"),
            PropsFixture.Position(1, 2, 3).Set("template", "Prop_FlameAltar"),
            PropsFixture.Position(1, 2, 3).Set("template", "Prop_Chair").Set("yaw", "no") })
        {
            new PlacePropOperation(f.Props).Footprint(f.Context("prop-place", args), out var refusal);
            Assert.NotNull(refusal);
        }
    }

    [Fact]
    public async Task Refund_is_per_placement_never_an_arbitrary_item_from_the_request()
    {
        var f = new PropsFixture();
        var op = new PlacePropOperation(f.Props);
        var ctx = f.Context("prop-place", PropsFixture.Position(1, 2, 3).Set("template", "Prop_Chair").Set("item", 999), RequestFlags.Refund);
        op.Footprint(ctx, out var refusal);
        Assert.Null(refusal);
        var one = await op.RunAsync(ctx);
        Assert.True(one.Ok, one.Text);
        Assert.StartsWith("Place prop: 1 prop.", one.Text);
        Assert.Equal(123u, f.Props.Placements.Single().Item);
        var next = f.Context("prop-place", PropsFixture.Position(1, 2, 3).Set("template", "Prop_Chair"));
        op.Footprint(next, out _);
        await op.RunAsync(next);
        Assert.Equal(uint.MaxValue, f.Props.Placements.Last().Item);
    }

    [Fact]
    public async Task Preview_never_opens_a_transaction_or_writes_props()
    {
        var f = new PropsFixture();
        var op = new PlacePropOperation(f.Props);
        var ctx = f.Context("prop-place", PropsFixture.Position(1, 2, 3).Set("template", "Prop_Chair"), RequestFlags.Preview);
        op.Footprint(ctx, out var refusal);
        Assert.Null(refusal);
        Assert.True((await op.RunAsync(ctx)).Ok);
        Assert.Equal(0, f.World.Groups);
        Assert.Empty(f.Props.Placements);
    }

    [Fact]
    public async Task Move_validates_source_and_destination_and_preserves_no_refund()
    {
        var f = new PropsFixture();
        f.Props.Live[new(10)] = PropsFixture.Chair(new(10), new(1, 2, 3));
        var ctx = f.Context("prop-move", new ShaperArgs().Set("dx", 10).Set("dy", 0).Set("dz", 0), selection: new CuboidSelection(new(0, 0, 0, 8, 8, 8)));
        var op = new MovePropsOperation(f.Props);
        var box = op.Footprint(ctx, out var refusal).Box!.Value;
        Assert.Null(refusal);
        Assert.True(box.Contains(new CellPos(2, 4, 6)));
        Assert.True(box.Contains(new CellPos(22, 4, 6)));
        Assert.True((await op.RunAsync(ctx)).Ok);
        Assert.Single(f.Props.Removed);
        Assert.Equal(uint.MaxValue, f.Props.Placements.Single().Item);
        Assert.Equal(1, f.World.Groups);
    }

    [Fact]
    public void Non_unit_scale_stays_instead_of_being_silently_shrunk()
    {
        var f = new PropsFixture();
        f.Props.ScaleAvailable = false; // a game build without Kiln's build.prop_scale
        f.Props.Live[new(10)] = PropsFixture.Chair(new(10), new(1, 2, 3)) with { Scale = new(2) };
        var ctx = f.Context("prop-move", new ShaperArgs().Set("dx", 1), selection: new CuboidSelection(new(0, 0, 0, 8, 8, 8)));
        new MovePropsOperation(f.Props).Footprint(ctx, out var refusal);
        Assert.NotNull(refusal);
        // props-clear: the shared object rule leaves it where it is and says why.
        Assert.Contains("1 resized object stayed where it is: this server can't place objects at a different size.", refusal.Text);
    }

    [Fact]
    public async Task A_refused_replacement_never_removes_the_original()
    {
        var f = new PropsFixture();
        f.Props.Live[new(10)] = PropsFixture.Chair(new(10), new(1, 2, 3));
        f.Props.RefusePlace = true;
        var ctx = f.Context("prop-move", new ShaperArgs().Set("dx", 1), selection: new CuboidSelection(new(0, 0, 0, 8, 8, 8)));
        var op = new MovePropsOperation(f.Props);
        op.Footprint(ctx, out _);
        Assert.False((await op.RunAsync(ctx)).Ok);
        Assert.Empty(f.Props.Removed);
    }

    [Fact]
    public async Task One_selection_delete_is_one_undo_entry_and_no_placements()
    {
        var f = new PropsFixture();
        f.Props.Live[new(10)] = PropsFixture.Chair(new(10), new(1, 2, 3));
        f.Props.Live[new(11)] = PropsFixture.Chair(new(11), new(2, 2, 3));
        var ctx = f.Context("prop-delete", new ShaperArgs(), selection: new CuboidSelection(new(0, 0, 0, 8, 8, 8)));
        var op = new DeletePropsOperation(f.Props);
        op.Footprint(ctx, out var refusal);
        Assert.Null(refusal);
        Assert.True((await op.RunAsync(ctx)).Ok);
        Assert.Equal(2, f.Props.Removed.Count);
        Assert.Empty(f.Props.Placements);
        Assert.Equal(1, f.World.Groups);
    }

    [Fact]
    public void Footprint_covers_Kilns_half_metre_base_check_not_just_the_anchor_cell()
    {
        var f = new PropsFixture();
        var op = new PlacePropOperation(f.Props);
        var ctx = f.Context("prop-place", PropsFixture.Position(1.49, 2.49, 3.49).Set("template", "Prop_Chair"));
        var area = op.Footprint(ctx, out var refusal);
        Assert.Null(refusal);
        Assert.True(area.Box!.Value.Contains(f.World.CellOf(new(1.99, 2.99, 3.99))));
        Assert.True(area.Box.Value.Contains(f.World.CellOf(new(.99, 1.99, 2.99))));
    }

    [Fact]
    public async Task An_explicit_picked_set_wins_over_the_area_selection()
    {
        var f = new PropsFixture();
        var a = PropsFixture.Chair(new(10), new(1, 2, 3));
        var b = PropsFixture.Chair(new(11), new(2, 2, 3));
        f.Props.Live[a.Entity] = a; f.Props.Live[b.Entity] = b;
        var ctx = f.Context("prop-delete", new ShaperArgs().Set("picked", true), selection: new CuboidSelection(new(0, 0, 0, 8, 8, 8)));
        ctx.State.Extra["props.selection"] = new[] { a };
        var op = new DeletePropsOperation(f.Props);
        op.Footprint(ctx, out var refusal);
        Assert.Null(refusal);
        Assert.True((await op.RunAsync(ctx)).Ok);
        Assert.Equal(new[] { a.Entity }, f.Props.Removed);
    }

    [Fact]
    public async Task Preview_has_a_visible_marker_and_apply_cannot_retarget_the_picked_set()
    {
        var f = new PropsFixture();
        var a = PropsFixture.Chair(new(10), new(1, 2, 3));
        var b = PropsFixture.Chair(new(11), new(2, 2, 3));
        f.Props.Live[a.Entity] = a; f.Props.Live[b.Entity] = b;
        var ctx = f.Context("prop-delete", new ShaperArgs().Set("picked", true), RequestFlags.Preview);
        ctx.State.Extra["props.selection"] = new[] { a };
        var op = new DeletePropsOperation(f.Props);
        op.Footprint(ctx, out var refusal);
        Assert.Null(refusal);
        var preview = await op.RunAsync(ctx);
        Assert.Equal("box", preview.Data!.GetString("preview"));
        string token = preview.Data.GetString("preview.token");
        Assert.NotEmpty(token);
        ctx.State.Extra["props.selection"] = new[] { b };
        var apply = new OperationContext(ctx.Caller, ctx.Request with { Flags = RequestFlags.None,
            Args = new ShaperArgs().Set("picked", true).Set("preview.token", token) }, ctx.State, f.World, ctx.Grant, null, null, null, default) { Edit = ctx.Edit };
        op.Footprint(apply, out refusal);
        Assert.Null(refusal);
        Assert.True((await op.RunAsync(apply)).Ok);
        Assert.Equal(new[] { a.Entity }, f.Props.Removed);
    }

    [Fact]
    public async Task Preview_token_refuses_changed_arguments_instead_of_reusing_an_authorization()
    {
        var f = new PropsFixture();
        var op = new PlacePropOperation(f.Props);
        var ctx = f.Context("prop-place", PropsFixture.Position(1, 2, 3).Set("template", "Prop_Chair"), RequestFlags.Preview);
        op.Footprint(ctx, out _);
        var preview = await op.RunAsync(ctx);
        var args = PropsFixture.Position(999, 2, 3).Set("template", "Prop_Chair").Set("preview.token", preview.Data!.GetString("preview.token"));
        var apply = new OperationContext(ctx.Caller, ctx.Request with { Flags = RequestFlags.None, Args = args }, ctx.State, f.World, ctx.Grant, null, null, null, default);
        op.Footprint(apply, out var refusal);
        Assert.NotNull(refusal);
        Assert.Equal(0, f.World.Groups);
    }

    [Fact]
    public void A_zone_denial_on_the_source_refuses_the_edit_before_it_opens_a_group()
    {
        var f = new PropsFixture();
        f.Props.Live[new(10)] = PropsFixture.Chair(new(10), new(1, 2, 3));
        f.Props.DenyChanges = true;
        var op = new DeletePropsOperation(f.Props);
        var ctx = f.Context("prop-delete", new ShaperArgs(), selection: new CuboidSelection(new(0, 0, 0, 8, 8, 8)));
        op.Footprint(ctx, out var refusal);
        Assert.NotNull(refusal);
        Assert.Equal(0, f.World.Groups);
    }

    [Theory]
    [InlineData("prop-place", 1, 0)]
    [InlineData("prop-move", 1, 1)]
    [InlineData("prop-rotate", 1, 1)]
    [InlineData("prop-duplicate", 1, 0)]
    [InlineData("prop-delete", 0, 1)]
    public async Task An_admin_who_includes_protected_objects_changes_the_objects_of_a_zone_too(string id, int placed, int removed)
    {
        var f = new PropsFixture();
        if (id != "prop-place") f.Props.Live[new(10)] = PropsFixture.Chair(new(10), new(1, 2, 3));
        f.Props.DenyChanges = true;
        PropEditOperation op = id switch {
            "prop-place" => new PlacePropOperation(f.Props), "prop-move" => new MovePropsOperation(f.Props),
            "prop-rotate" => new RotatePropsOperation(f.Props), "prop-duplicate" => new DuplicatePropsOperation(f.Props),
            _ => new DeletePropsOperation(f.Props) };
        var args = PropsFixture.Position(1, 2, 3).Set("template", "Prop_Chair").Set("dx", 1).Set("yaw", 15);
        var area = id == "prop-place" ? null : new CuboidSelection(new(0, 0, 0, 8, 8, 8));

        op.Footprint(f.Context(id, args, selection: area), out var without);
        Assert.Equal("This area doesn't allow changing objects. Try a spot outside it.", without!.Text);
        Assert.Null(without.Data);
        // only the panel of an admin is told that its switch helps
        Assert.True(AsAdmin(typed: false)!.Data!.Has(ShaperProtocol.AnywayKey));
        Assert.Null(AsAdmin(typed: true)!.Data);
        OperationOutcome? AsAdmin(bool typed)
        {
            var c = f.Context(id, args, selection: area);
            op.Footprint(new(c.Caller with { FromCommand = typed }, c.Request, c.State, c.World, c.Grant with { Admin = true }, area, null, null, default) { Edit = c.Edit }, out var no);
            return no;
        }

        var ctx = f.Context(id, args, RequestFlags.IncludeProtected, area);
        op.Footprint(ctx, out var refusal);
        Assert.Null(refusal);
        var result = await op.RunAsync(ctx);
        Assert.True(result.Ok, result.Text);
        Assert.Equal((placed, removed), (f.Props.Placements.Count, f.Props.Removed.Count));
        Assert.Equal(1, f.World.Groups);
    }

    [Theory]
    [InlineData("prop-move")]
    [InlineData("prop-rotate")]
    [InlineData("prop-duplicate")]
    [InlineData("prop-delete")]
    public async Task Every_prop_edit_has_a_read_only_preview(string id)
    {
        var f = new PropsFixture();
        f.Props.Live[new(10)] = PropsFixture.Chair(new(10), new(1, 2, 3));
        PropEditOperation op = id switch {
            "prop-move" => new MovePropsOperation(f.Props), "prop-rotate" => new RotatePropsOperation(f.Props),
            "prop-duplicate" => new DuplicatePropsOperation(f.Props), _ => new DeletePropsOperation(f.Props) };
        var ctx = f.Context(id, new ShaperArgs().Set("dx", 1).Set("yaw", 15), RequestFlags.Preview, new CuboidSelection(new(0, 0, 0, 8, 8, 8)));
        op.Footprint(ctx, out var refusal);
        Assert.Null(refusal);
        Assert.True((await op.RunAsync(ctx)).Ok);
        Assert.True(op.SupportsPreview);
        Assert.Equal(0, f.World.Groups);
        Assert.Empty(f.Props.Placements);
        Assert.Empty(f.Props.Removed);
    }

    [Fact]
    public async Task Removing_scaled_props_without_prop_scale_warns_that_undo_brings_them_back_at_the_normal_size()
    {
        var f = new PropsFixture();
        f.Props.ScaleAvailable = false; // a game build without Kiln's build.prop_scale
        f.Props.Live[new(10)] = PropsFixture.Chair(new(10), new(1, 2, 3)) with { Scale = new(2) };
        var op = new DeletePropsOperation(f.Props);
        var ctx = f.Context("prop-delete", new ShaperArgs(), RequestFlags.Preview, new CuboidSelection(new(0, 0, 0, 8, 8, 8)));
        op.Footprint(ctx, out var refusal);
        Assert.Null(refusal);
        var result = await op.RunAsync(ctx);
        Assert.True(result.Ok);
        // s8-1218: Kiln 32.18's undo puts a size back only where a placement can set it (build.prop_scale on).
        Assert.Contains("1 resized object comes back at the normal size if you undo", result.Text);
        Assert.Equal(0, f.World.Groups);
        Assert.Empty(f.Props.Removed);
    }

    [Fact]
    public async Task Placement_preview_uses_the_same_snapped_angles_as_placement()
    {
        var f = new PropsFixture();
        var op = new PlacePropOperation(f.Props);
        var ctx = f.Context("prop-place", PropsFixture.Position(1, 2, 3).Set("template", "Prop_Chair").Set("yaw", 16), RequestFlags.Preview);
        op.Footprint(ctx, out var refusal);
        Assert.Null(refusal);
        var result = await op.RunAsync(ctx);
        Assert.Equal(15, result.Data!.GetDouble("yaw"));
        Assert.Equal("Prop_Chair", result.Data.GetString("prop.template"));
    }

    [Theory]
    [InlineData("prop-move", 1, "This is a set-up loot chest. Remove its loot settings first (World tools > Loot chests > Saved chests), move it, then set it up again.")]
    [InlineData("prop-rotate", 1, "This is a set-up loot chest. Remove its loot settings first (World tools > Loot chests > Saved chests), move it, then set it up again.")]
    [InlineData("prop-move", 2, "This altar has special settings")]
    [InlineData("prop-rotate", 2, "This altar has special settings")]
    [InlineData("prop-move", 4, "This prop is hidden from some players")]
    [InlineData("prop-rotate", 4, "This prop is hidden from some players")]
    public void Move_and_turn_refuse_identity_bound_state(string id, int state, string text)
    {
        var f = new PropsFixture();
        f.Props.Live[new(10)] = PropsFixture.Chair(new(10), new(1, 2, 3));
        f.Props.IdentityStates[new(10)] = state;
        PropEditOperation op = id == "prop-move" ? new MovePropsOperation(f.Props) : new RotatePropsOperation(f.Props);
        var ctx = f.Context(id, new ShaperArgs().Set("dx", 1).Set("yaw", 15), selection: new CuboidSelection(new(0, 0, 0, 8, 8, 8)));
        op.Footprint(ctx, out var refusal);
        Assert.NotNull(refusal);
        Assert.Contains(text, refusal.Text);
        Assert.Equal(0, f.World.Groups);
    }

    [Fact]
    public void Flame_altars_are_never_moved_as_props()
    {
        var f = new PropsFixture();
        f.Props.Live[new(10)] = PropsFixture.Chair(new(10), new(1, 2, 3)) with { Flags = PropFlags.Altar };
        var ctx = f.Context("prop-move", new ShaperArgs().Set("dx", 1), selection: new CuboidSelection(new(0, 0, 0, 8, 8, 8)));
        new MovePropsOperation(f.Props).Footprint(ctx, out var refusal);
        Assert.NotNull(refusal);
        Assert.Contains("Flame Altars", refusal.Text);
    }

    [Fact]
    public async Task Copying_a_configured_chest_is_allowed_but_preview_says_copies_are_plain_chests()
    {
        var f = new PropsFixture();
        f.Props.Live[new(10)] = PropsFixture.Chair(new(10), new(1, 2, 3));
        f.Props.IdentityStates[new(10)] = 1;
        var op = new DuplicatePropsOperation(f.Props);
        var ctx = f.Context("prop-duplicate", new ShaperArgs().Set("dx", 1), RequestFlags.Preview, new CuboidSelection(new(0, 0, 0, 8, 8, 8)));
        op.Footprint(ctx, out var refusal);
        Assert.Null(refusal);
        var result = await op.RunAsync(ctx);
        Assert.True(result.Ok);
        Assert.Contains("Copies are plain chests", result.Text);
        Assert.Contains("Copies are plain chests", result.Data!.GetString("name"));
        Assert.Equal(0, f.World.Groups);
    }

    [Fact]
    public void Every_write_declares_props_permission_and_policy_traits()
    {
        var f = new PropsFixture();
        foreach (IShaperOperation op in new IShaperOperation[] { new PlacePropOperation(f.Props), new MovePropsOperation(f.Props),
            new RotatePropsOperation(f.Props), new DuplicatePropsOperation(f.Props), new DeletePropsOperation(f.Props) })
        {
            Assert.Equal(ShaperNodes.Props, op.PermissionNode);
            Assert.Equal(ShaperTabs.Props, op.Tab);
            Assert.True(op.Traits.HasFlag(OperationTraits.Edits | OperationTraits.Props));
        }
    }
}

internal sealed class PropsFixture
{
    public readonly PropsWorldFake World = new();
    public readonly PropsBackendFake Props = new();
    public OperationContext Context(string op, ShaperArgs args, RequestFlags flags = RequestFlags.None, ISelection? selection = null)
    {
        var player = new EntityId(7);
        return new OperationContext(new(player, "Builder"), new(1, op, null, args, flags), new(player), World,
            ShaperGrant.None with { CanUse = true, Props = true, MaxCells = 4L << 20, HistoryEntries = 64 }, selection, null, null, default)
        { Edit = new("player:7", player, false, true, (flags & RequestFlags.IncludeProtected) != 0, op) };
    }
    public static ShaperArgs Position(double x, double y, double z) => new ShaperArgs().Set("x", x).Set("y", y).Set("z", z);
    public static PlacedProp Chair(EntityId id, WorldPosition p) => new(id, PropsCatalogueTests.ChairId, "Prop_Chair", p, Quaternion.Identity, Vector3.One, 0, TemplateKind.Prop, PropFlags.Placed);
}

internal sealed class PropsBackendFake : IPropWorld
{
    public PropCatalogue Catalogue { get; set; } = new([PropsCatalogueTests.Chair], () => []);
    /// <summary>Filled item slots per object (missing: 0; null: can't be read).</summary>
    public readonly Dictionary<EntityId, int?> ItemsIn = [];
    public int? ItemsInside(EntityId entity) => ItemsIn.TryGetValue(entity, out var n) ? n : 0;
    /// <summary>The template each placement asked for, in placement order.</summary>
    public readonly List<Guid> PlacedTemplates = [];
    public readonly List<EntityId> GuardedChests = [];
    public bool FailGuard { get; set; }
    public Task<bool>? PendingGuard { get; set; }
    public Task<bool> SuppressRandomLoot(EntityId entity)
    {
        GuardedChests.Add(entity);
        return PendingGuard ?? Task.FromResult(!FailGuard);
    }
    /// <summary>What an object is attached to (missing: to no object).</summary>
    public readonly Dictionary<EntityId, EntityId> Attached = [];
    public EntityId? AttachedTo(EntityId entity) => Fresh.Contains(entity) ? null : Attached.GetValueOrDefault(entity);
    /// <summary>Objects placed a moment ago: the game hasn't found what they are <see cref="Attached"/> to.</summary>
    public readonly HashSet<EntityId> Fresh = [];
    public bool Settling(EntityId entity) => Fresh.Contains(entity) && Live.ContainsKey(entity);
    /// <summary>What the game does in one tick: it looks at every object each 16th tick, attaches a fresh one, and takes one away whose
    /// carrier is gone. How many went.</summary>
    public int Look(long tick)
    {
        int went = 0;
        foreach (var e in Live.Keys.Where(e => (tick + e.Value) % 16 == 0).ToArray())
        {
            bool stands = !Attached.TryGetValue(e, out var on) || Live.ContainsKey(on);
            if (stands) Fresh.Remove(e);
            else if (Live.Remove(e)) went++;
        }
        return went;
    }
    /// <summary>What the game does within 16 ticks: an object goes when the one it is attached to is gone. How many went.</summary>
    public int DestroyLoose()
    {
        int went = 0;
        for (bool more = true; more;)
        {
            var loose = Attached.Where(a => Live.ContainsKey(a.Key) && !Live.ContainsKey(a.Value)).Select(a => a.Key).ToArray();
            foreach (var e in loose) Live.Remove(e);
            went += loose.Length;
            more = loose.Length > 0;
        }
        return went;
    }
    public readonly Dictionary<EntityId, PlacedProp> Live = [];
    public readonly List<(WorldPosition Position, uint Item, Quaternion Rotation)> Placements = [];
    public readonly List<EntityId> Removed = [];
    public readonly Dictionary<EntityId, int> IdentityStates = [];
    public bool LootChestsAvailable { get; set; } = true;
    public bool NetworkHoldsAvailable { get; set; } = true;
    public bool ScaleAvailable { get; set; } = true;
    /// <summary>The size each placement asked for (null: the template's own), in placement order.</summary>
    public readonly List<float?> Scales = [];
    public PropIdentityState IdentityState(EntityId entity) => (PropIdentityState)IdentityStates.GetValueOrDefault(entity);
    public BuildOptions? LastOptions;
    public bool RefusePlace;
    /// <summary>A protected zone covers everything: like <see cref="KilnPropWorld"/>, a write that respects zones is refused.</summary>
    public bool DenyChanges;
    private bool Denies(BuildOptions o) => DenyChanges && o.Flags.HasFlag(BuildFlags.RespectZones);
    /// <summary>SEC-4: each move the edit reported (the object before, its new copy).</summary>
    public readonly List<(PlacedProp Before, PlacedProp Copy)> Moves = [];
    public void Moved(PlacedProp before, PlacedProp copy) => Moves.Add((before, copy));
    /// <summary>PERF-6: runs at each placement and removal.</summary>
    public Action? Changing;
    /// <summary>PERF-6: the world throws (Kiln's own error) instead of refusing.</summary>
    public bool ThrowPlacing;
    public EntityId ThrowRemoving = EntityId.None;
    /// <summary>World loot chests nobody opened yet.</summary>
    public readonly HashSet<EntityId> Unopened = [];
    public bool LootWaiting(PlacedProp prop) => Unopened.Contains(prop.Entity);
    /// <summary>Where a protected zone is, for one that doesn't cover everything.</summary>
    public Func<WorldPosition, bool>? ZoneAt;
    public PropActionResult MayChange(EntityId player, WorldPosition position, bool removal) => DenyChanges || ZoneAt?.Invoke(position) == true ? PropActionResult.Refused(TextRef.Of("props.refusals.area_protected")) : PropActionResult.Done();
    private uint next = 100;
    public PlacedProp? Get(EntityId e) => Live.GetValueOrDefault(e);
    /// <summary>PERF-5: the boxes the objects were asked for in.</summary>
    public readonly List<CellBox> Queries = [];
    public IReadOnlyList<PlacedProp> Query(CellBox box)
    {
        Queries.Add(box);
        return Live.Values.Where(p => Within?.CellOf(p.Position) is not { } c || box.Contains(c)).ToArray();
    }
    /// <summary>Set: only the objects whose point is in the box are found, as Kiln does it.</summary>
    public IShaperWorld? Within;
    /// <summary>The solid shapes of each kind (missing: not known).</summary>
    public readonly Dictionary<Guid, PropBody> Bodies = [];
    public PropBody? BodyOf(Guid template) => Bodies.GetValueOrDefault(template);
    public IReadOnlyList<Kiln.PropGeometry> Geometry { get; set; } = [];
    public List<WorldAabb> OverlapQueries { get; } = [];
    public IReadOnlyList<Kiln.PropGeometry> Overlaps(WorldPosition min, WorldPosition max)
    {
        OverlapQueries.Add(new(min, max));
        return Geometry;
    }
    public EntityId Place(PropTemplate t, WorldPosition p, Quaternion q, uint item, BuildOptions o, float? scale = null)
    {
        LastOptions = o;
        if (ThrowPlacing) throw new KilnUnavailableException("kiln.build", "gone");
        if (RefusePlace || Denies(o)) return EntityId.None;
        Changing?.Invoke();
        Placements.Add((p, item, q));
        Scales.Add(scale);
        PlacedTemplates.Add(t.Id);
        var id = new EntityId(next++);
        Live[id] = PropsFixture.Chair(id, p) with { Template = t.Id, TemplateName = t.Name, Rotation = q, ItemId = item == uint.MaxValue ? 0 : item, Scale = new(scale ?? 1) };
        return id;
    }
    /// <summary>prop-hands review: entities whose removal Kiln refuses.</summary>
    public readonly HashSet<EntityId> RefuseRemove = [];
    public bool Remove(EntityId e, BuildOptions o)
    {
        LastOptions = o;
        if (!ThrowRemoving.IsNone && e == ThrowRemoving) throw new KilnUnavailableException("kiln.build", "gone");
        if (RefuseRemove.Contains(e) || Denies(o)) return false;
        Changing?.Invoke();
        Removed.Add(e);
        return Live.Remove(e);
    }
    /// <summary>s8-1218: every <see cref="TryRemove"/>, with its keep-filled switch.</summary>
    public readonly List<(EntityId Entity, bool KeepFilled)> TryRemovals = [];
    /// <summary>s8-1218: what Kiln 32.18's keep-filled check finds right at the removal (Shaper's check a moment earlier
    /// found these empty): with the switch on, the object stays and this is the answer.</summary>
    public readonly Dictionary<EntityId, PropRemoval> FilledAtRemoval = [];
    public PropRemoval TryRemove(EntityId e, BuildOptions o, bool keepFilled)
    {
        TryRemovals.Add((e, keepFilled));
        if (keepFilled && FilledAtRemoval.TryGetValue(e, out var kept)) { LastOptions = o; return kept; }
        return Remove(e, o) ? PropRemoval.Removed : PropRemoval.Failed;
    }
    /// <summary>prop-hands: a Kiln with an in-place move (Build.SetPropTransform): the same entity moves.</summary>
    public bool MoveInPlaceAvailable { get; set; }
    public string? RefuseMoveInPlace;
    public readonly List<(EntityId Entity, WorldPosition Position, Quaternion Rotation, float? Scale)> MovedInPlace = [];
    public PropActionResult MoveInPlace(EntityId entity, WorldPosition position, Quaternion rotation, float? scale, BuildOptions options)
    {
        LastOptions = options;
        if (RefuseMoveInPlace is { } why) return PropActionResult.Refused(why);
        if (!Live.TryGetValue(entity, out var prop)) return PropActionResult.Refused("It's gone.");
        MovedInPlace.Add((entity, position, rotation, scale));
        Live[entity] = prop with { Position = position, Rotation = rotation };
        return PropActionResult.Done();
    }
    public string NameOf(PlacedProp prop) => Catalogue.ResolveObject(prop.Template)?.DisplayName ?? prop.TemplateName;
}

internal sealed class PropsWorldFake : IShaperWorld
{
    public int Groups;
    public bool Available => true;
    public string WhyUnavailable => "";
    public double CellSize => .5;
    public WorldPosition Origin => default;
    public CellPos CellOf(WorldPosition p) => new((int)Math.Floor(p.X * 2), (int)Math.Floor(p.Y * 2), (int)Math.Floor(p.Z * 2));
    public WorldPosition CornerOf(CellPos c) => new(c.X * .5, c.Y * .5, c.Z * .5);
    public IShaperEditGroup BeginGroup(EditSettings e) { Groups++; return new Group(e); }
    public BuildOptions OptionsFor(EditSettings e) => new() { Actor = e.Actor };
    public Task<HistoryStep?> Undo(string owner) => Task.FromResult<HistoryStep?>(null);
    public Task<HistoryStep?> Redo(string owner) => Task.FromResult<HistoryStep?>(null);
    public IReadOnlyList<HistoryEntry> History(string owner) => [];
    public IReadOnlyList<HistoryEntry> RedoHistory(string owner) => [];
    /// <summary>Entries put back by id (an edit that failed or was stopped partway), and whether all of one comes back.</summary>
    public readonly List<long> UndoneEntries = [];
    public bool UndoEntryCompletes = true;
    public Task<HistoryStep?> UndoEntry(long journalId)
    {
        UndoneEntries.Add(journalId);
        return Task.FromResult<HistoryStep?>(new(journalId, "", 0, 0, UndoEntryCompletes, ""));
    }
    public void ConfigureHistory(string owner, int entries, long cells) { }
    public void ForgetHistory(string owner) { }
    public long Release(CellBox box) => 0;
    private sealed class Group(EditSettings e) : IShaperEditGroup
    {
        public BuildOptions Options => new() { Actor = e.Actor, Flags = KilnBuildWorld.Flags(e) };
        public PasteOptions PasteOptions(PasteOptions? from = null) => new();
        public long Commit() => 42;
        public void Dispose() { }
    }
}
