using PropGeometry = KilnShaper.Props.PropGeometry;
using System.Numerics;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>prop-hands (Avagdu, Nexus 484; owner GO 12-04): picking an object up, copying it and Place more, server side.</summary>
public sealed class PropHandsTests
{
    private static ShaperArgs Held(uint entity, double x, double y, double z, string token = "t1") =>
        PropsFixture.Position(x, y, z).Set("entity", entity).Set("held", token);

    private static PropsFixture WithChair(out PlacedProp chair, WorldPosition? at = null)
    {
        var f = new PropsFixture();
        chair = PropsFixture.Chair(new(10), at ?? new(1, 2, 3)) with { Rotation = Quaternion.CreateFromYawPitchRoll(.5f, 0, 0) };
        f.Props.Live[chair.Entity] = chair;
        return f;
    }

    private static async Task<OperationOutcome> Run(IShaperOperation op, OperationContext ctx)
    {
        op.Footprint(ctx, out var refusal);
        return refusal ?? await op.RunAsync(ctx);
    }

    [Fact]
    public async Task Pick_up_and_put_down_in_place_keeps_the_entity_and_its_items_in_one_undo_step()
    {
        var f = WithChair(out var chair);
        f.Props.MoveInPlaceAvailable = true;
        f.Props.ItemsIn[chair.Entity] = 3;
        f.Props.IdentityStates[chair.Entity] = (int)PropIdentityState.LootChest; // in place, its settings stay with it
        var result = await Run(new MovePropsOperation(f.Props), f.Context("prop-move", Held(10, 4, 2, 3)));
        Assert.True(result.Ok, result.Text);
        var moved = Assert.Single(f.Props.MovedInPlace);
        Assert.Equal(chair.Entity, moved.Entity);
        Assert.Equal(new WorldPosition(4, 2, 3), moved.Position);
        Assert.Equal(chair.Rotation, moved.Rotation);
        Assert.Empty(f.Props.Placements);
        Assert.Empty(f.Props.Removed);
        Assert.Equal(3, f.Props.ItemsIn[chair.Entity]);
        Assert.Equal(new WorldPosition(4, 2, 3), f.Props.Live[chair.Entity].Position);
        Assert.Equal(1, f.World.Groups);
        Assert.Equal(42, result.JournalId);
        Assert.Equal("Moved Wooden chair.", result.Text);
        Assert.Equal("prop-held", result.Data!.GetString("kind"));
        Assert.Equal("t1", result.Data.GetString("held"));
        Assert.Equal(10, result.Data.GetLong("placed"));
    }

    [Fact]
    public async Task An_in_place_refusal_is_said_in_its_own_words_and_never_falls_back()
    {
        var f = WithChair(out _);
        f.Props.MoveInPlaceAvailable = true;
        f.Props.RefuseMoveInPlace = "This base doesn't allow moving it.";
        var result = await Run(new MovePropsOperation(f.Props), f.Context("prop-move", Held(10, 4, 2, 3)));
        Assert.False(result.Ok);
        Assert.Contains("This base doesn't allow moving it.", result.Text);
        Assert.Empty(f.Props.Placements);
        Assert.Empty(f.Props.Removed);
    }

    [Fact]
    public async Task Without_an_in_place_move_an_empty_plain_object_is_put_down_fresh_in_one_undo_step_and_says_so()
    {
        var f = WithChair(out var chair);
        var result = await Run(new MovePropsOperation(f.Props), f.Context("prop-move", Held(10, 5, 2, 3)));
        Assert.True(result.Ok, result.Text);
        Assert.Equal("Moved. It was put down fresh; it had nothing inside and no settings.", result.Text);
        var placed = Assert.Single(f.Props.Placements);
        Assert.Equal(new WorldPosition(5, 2, 3), placed.Position);
        Assert.Equal(chair.Rotation, placed.Rotation);
        Assert.Equal(new[] { chair.Entity }, f.Props.Removed);
        Assert.Equal(1, f.World.Groups);
        Assert.Equal(42, result.JournalId);
    }

    [Fact]
    public void A_container_with_items_is_refused_without_a_command_to_type_and_confirm_never_overrides_it()
    {
        var f = WithChair(out var chair);
        f.Props.ItemsIn[chair.Entity] = 2;
        foreach (var args in new[] { Held(10, 3.5, 2, 1), Held(10, 3.5, 2, 1).Set("confirm", "1") })
        {
            new MovePropsOperation(f.Props).Footprint(f.Context("prop-move", args), out var refusal);
            Assert.NotNull(refusal);
            Assert.Equal(RefusalCode.BadArguments, refusal.Code);
            Assert.Contains("has items in it", refusal.Text);
            Assert.EndsWith("Empty it first.", refusal.Text);
        }
        Assert.Equal(0, f.World.Groups);
        Assert.Empty(f.Props.Placements);
    }

    [Fact]
    public void Unknown_contents_are_refused_too()
    {
        var f = WithChair(out var chair);
        f.Props.ItemsIn[chair.Entity] = null;
        new MovePropsOperation(f.Props).Footprint(f.Context("prop-move", Held(10, 1, 2, 3)), out var refusal);
        Assert.NotNull(refusal);
        Assert.Contains("can't check this object for items", refusal.Text);
        Assert.EndsWith("Try again in a moment.", refusal.Text);
    }

    [Theory]
    [InlineData(PropIdentityState.LootChest, "set-up loot chest")]
    [InlineData(PropIdentityState.AltarClass, "special settings")]
    [InlineData(PropIdentityState.NetworkHold, "hidden from some players")]
    public void Objects_with_settings_are_refused_with_their_reason(PropIdentityState identity, string words)
    {
        var f = WithChair(out var chair);
        f.Props.IdentityStates[chair.Entity] = (int)identity;
        new MovePropsOperation(f.Props).Footprint(f.Context("prop-move", Held(10, 1, 2, 4)), out var refusal);
        Assert.NotNull(refusal);
        Assert.Contains(words, refusal.Text);
        Assert.DoesNotContain("confirm", refusal.Text);
    }

    [Fact]
    public void Settings_the_server_cant_check_keep_it_where_it_is()
    {
        var f = WithChair(out _);
        f.Props.NetworkHoldsAvailable = false;
        new MovePropsOperation(f.Props).Footprint(f.Context("prop-move", Held(10, 1, 2, 4)), out var refusal);
        Assert.NotNull(refusal);
        Assert.Contains("can't check this object's settings", refusal.Text);
    }

    [Fact]
    public void Altars_protected_and_unknown_objects_cant_be_picked_up_or_copied_and_say_why()
    {
        var f = WithChair(out var chair);
        f.Props.Live[chair.Entity] = chair with { Flags = PropFlags.Altar | PropFlags.Placed };
        Assert.Equal("Flame Altars can't be picked up.", Refusal(f, "prop-move"));
        Assert.Equal("Flame Altars can't be copied.", Refusal(f, "prop-duplicate"));
        f.Props.Live[chair.Entity] = chair;
        f.Props.Catalogue = new([PropsCatalogueTests.Chair], () => ["Prop_Chair"]);
        Assert.Equal("This object is protected on this server, so it can't be picked up.", Refusal(f, "prop-move"));
        f.Props.Catalogue = new([PropsCatalogueTests.Chair], () => []);
        f.Props.Live[chair.Entity] = chair with { Template = Guid.NewGuid(), TemplateName = "Mystery_Thing" };
        Assert.Equal("Shaper doesn't know this kind of object, so it can't be picked up.", Refusal(f, "prop-move"));
        Assert.Empty(f.Props.Placements);
        Assert.Empty(f.Props.Removed);

        static string? Refusal(PropsFixture f, string op)
        {
            IShaperOperation operation = op == "prop-move" ? new MovePropsOperation(f.Props) : new DuplicatePropsOperation(f.Props);
            operation.Footprint(f.Context(op, Held(10, 1, 2, 4)), out var refusal);
            return refusal?.Text;
        }
    }

    [Fact]
    public async Task Copy_places_a_new_one_at_the_same_size_and_turn_and_the_original_stays()
    {
        var f = WithChair(out var chair);
        f.Props.Live[chair.Entity] = chair = chair with { Scale = new(2) };
        var result = await Run(new DuplicatePropsOperation(f.Props), f.Context("prop-duplicate", Held(10, 6, 2, 3)));
        Assert.True(result.Ok, result.Text);
        Assert.Equal("Copied Wooden chair.", result.Text);
        Assert.Equal(new float?[] { 2f }, f.Props.Scales);
        Assert.Equal(chair.Rotation, Assert.Single(f.Props.Placements).Rotation);
        Assert.Equal(uint.MaxValue, f.Props.Placements[0].Item);
        Assert.Empty(f.Props.Removed);
        Assert.True(f.Props.Live.ContainsKey(chair.Entity));
        Assert.Equal(1, f.World.Groups);
    }

    [Fact]
    public async Task A_turn_goes_on_top_of_the_objects_own_and_snaps_unless_free()
    {
        var f = WithChair(out var chair);
        await Run(new DuplicatePropsOperation(f.Props), f.Context("prop-duplicate", Held(10, 6, 2, 3).Set("yaw", 50)));
        var snapped = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(MathF.PI * 45 / 180, 0, 0) * chair.Rotation);
        Assert.True(Quaternion.Dot(snapped, f.Props.Placements[0].Rotation) > .99999f);
        await Run(new DuplicatePropsOperation(f.Props), f.Context("prop-duplicate", Held(10, 6, 2, 3).Set("yaw", 50).Set("free", "1")));
        var free = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(MathF.PI * 50 / 180, 0, 0) * chair.Rotation);
        Assert.True(Quaternion.Dot(free, f.Props.Placements[1].Rotation) > .99999f);
    }

    [Fact]
    public async Task Containers_copy_empty_with_the_note()
    {
        var f = WithChair(out var chair);
        f.Props.ItemsIn[chair.Entity] = 4;
        f.Props.IdentityStates[chair.Entity] = (int)PropIdentityState.LootChest;
        var result = await Run(new DuplicatePropsOperation(f.Props), f.Context("prop-duplicate", Held(10, 6, 2, 3)));
        Assert.True(result.Ok, result.Text);
        Assert.Contains("The copy is empty; the items stay in the original.", result.Text);
        Assert.Contains("The copy is a plain chest.", result.Text);
    }

    [Theory]
    [InlineData("x", "NaN")]
    [InlineData("x", "Infinity")]
    [InlineData("y", "bad")]
    [InlineData("z", "2147483648")]
    [InlineData("entity", "0")]
    [InlineData("entity", "nope")]
    [InlineData("yaw", "NaN")]
    public void The_server_rejects_a_bad_transform(string key, string value)
    {
        var f = WithChair(out _);
        foreach (var op in new IShaperOperation[] { new MovePropsOperation(f.Props), new DuplicatePropsOperation(f.Props) })
        {
            op.Footprint(f.Context(op.Id, Held(10, 1, 2, 3).Set(key, value)), out var refusal);
            Assert.NotNull(refusal);
            Assert.Equal(RefusalCode.BadArguments, refusal.Code);
        }
        Assert.Equal(0, f.World.Groups);
    }

    [Fact]
    public void An_object_or_a_spot_out_of_reach_is_refused_except_for_admins()
    {
        var f = WithChair(out _);
        var locator = new FakeLocator();
        locator.Positions[7] = new(0, 2, 3);
        var services = new ShaperServices(f.World, new FakeGuard(), locator, () => new ShaperServerSettings(), new OperationRegistry());
        OperationContext Ctx(ShaperArgs args, bool admin = false)
        {
            var c = f.Context("prop-move", args);
            return new OperationContext(c.Caller, c.Request, c.State, f.World, c.Grant with { Admin = admin }, null, null, null, default, services) { Edit = c.Edit };
        }
        var op = new MovePropsOperation(f.Props);
        op.Footprint(Ctx(Held(10, 200, 2, 3)), out var refusal);
        Assert.Equal("That spot is too far from you. Move closer first.", refusal?.Text);
        locator.Positions[7] = new(300, 2, 3);
        op.Footprint(Ctx(Held(10, 299, 2, 3)), out refusal);
        Assert.Equal("That object is too far from you. Move closer first.", refusal?.Text);
        op.Footprint(Ctx(Held(10, 299, 2, 3), admin: true), out refusal);
        Assert.Null(refusal);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("1e9")]
    [InlineData("101")]
    public void Place_more_refuses_a_size_that_isnt_one(string scale)
    {
        var f = new PropsFixture();
        new PlacePropOperation(f.Props).Footprint(f.Context("prop-place", PropsFixture.Position(1, 2, 3).Set("template", "Prop_Chair").Set("scale", scale)), out var refusal);
        Assert.NotNull(refusal);
        Assert.Equal(RefusalCode.BadArguments, refusal.Code);
    }

    [Fact]
    public async Task Place_more_places_at_the_size_it_was_given_where_the_server_can()
    {
        var f = new PropsFixture();
        var result = await Run(new PlacePropOperation(f.Props), f.Context("prop-place", PropsFixture.Position(1, 2, 3).Set("template", "Prop_Chair").Set("scale", "2")));
        Assert.True(result.Ok, result.Text);
        Assert.Equal(new float?[] { 2f }, f.Props.Scales);
        f.Props.ScaleAvailable = false;
        new PlacePropOperation(f.Props).Footprint(f.Context("prop-place", PropsFixture.Position(1, 2, 3).Set("template", "Prop_Chair").Set("scale", "2")), out var refusal);
        Assert.Equal("This server can't place objects at a different size.", refusal?.Text);
    }

    [Fact]
    public async Task Place_more_takes_any_object_kind_an_area_edit_takes_by_its_id()
    {
        var f = new PropsFixture();
        var tree = new PropTemplate(Guid.NewGuid(), "Scatter_Loot_Tree_Oak", "Oak Tree", "Nature");
        var bush = new PropTemplate(Guid.NewGuid(), "LootPickup_Material_Wood_Bush_T1", "Wood", "Nature");
        f.Props.Catalogue = new([PropsCatalogueTests.Chair], () => []) { AreaTemplates = [tree, bush] };
        foreach (var kind in new[] { tree, bush })
        {
            var result = await Run(new PlacePropOperation(f.Props), f.Context("prop-place", PropsFixture.Position(1, 2, 3).Set("template", kind.Id.ToString("D"))));
            Assert.True(result.Ok, result.Text);
        }
        Assert.Equal(new[] { tree.Id, bush.Id }, f.Props.PlacedTemplates);
        // Names still mean the Props list only.
        new PlacePropOperation(f.Props).Footprint(f.Context("prop-place", PropsFixture.Position(1, 2, 3).Set("template", bush.Name)), out var refusal);
        Assert.NotNull(refusal);
    }

    [Fact]
    public async Task A_preview_makes_no_change_and_shows_the_object_at_the_spot_turned()
    {
        var f = WithChair(out var chair);
        f.Props.Live[chair.Entity] = chair = chair with { Scale = new(1.5f) };
        var result = await Run(new MovePropsOperation(f.Props), f.Context("prop-move", Held(10, 5, 2, 3).Set("yaw", 90), RequestFlags.Preview));
        Assert.True(result.Ok, result.Text);
        Assert.Equal(0, f.World.Groups);
        Assert.Empty(f.Props.Placements);
        Assert.Empty(f.Props.Removed);
        var data = result.Data!;
        Assert.Equal("prop", data.GetString("preview"));
        Assert.Equal(5, data.GetDouble("x"));
        Assert.Equal(1.5, data.GetDouble("sizeX"), 3);
        Assert.Equal("Wooden chair", data.GetString("name"));
        Assert.Equal("t1", data.GetString("held"));
        Assert.Equal(90 + .5 * 180 / Math.PI, data.GetDouble("yaw"), 2);
        Assert.StartsWith("Ready to put Wooden chair down here.", result.Text);
        Assert.DoesNotContain("usual size", result.Text); // s8-1218: Kiln 32.18's undo puts a moved object back at its size
    }

    [Fact]
    public async Task Putting_it_back_makes_the_server_forget_the_staged_put_down()
    {
        var f = WithChair(out var chair);
        var op = new MovePropsOperation(f.Props);
        var preview = f.Context("prop-move", Held(10, 5, 2, 3), RequestFlags.Preview);
        string token = (await Run(op, preview)).Data!.GetString("preview.token");
        var back = new OperationContext(preview.Caller, new(2, "props-held", null, new ShaperArgs().Set("drop", "t1"), RequestFlags.None), preview.State,
            f.World, preview.Grant, null, null, null, default);
        Assert.Equal("Put back. It stays where it was.", (await Run(new PutBackPropOperation(), back)).Text);
        var apply = new OperationContext(preview.Caller, preview.Request with { Flags = RequestFlags.None, Args = Held(10, 5, 2, 3).Set("preview.token", token) },
            preview.State, f.World, preview.Grant, null, null, null, default) { Edit = preview.Edit };
        var result = await Run(op, apply);
        Assert.False(result.Ok);
        Assert.Contains("out of date", result.Text);
        Assert.Empty(f.Props.Placements);
        Assert.Empty(f.Props.Removed);
        Assert.Equal(chair, f.Props.Live[chair.Entity]);
    }

    [Fact]
    public async Task Putting_back_another_pick_up_leaves_this_preview_alone()
    {
        var f = WithChair(out _);
        var op = new MovePropsOperation(f.Props);
        var preview = f.Context("prop-move", Held(10, 5, 2, 3), RequestFlags.Preview);
        string token = (await Run(op, preview)).Data!.GetString("preview.token");
        Assert.False(PropEditOperation.ForgetHeld(preview.State, "other"));
        var apply = new OperationContext(preview.Caller, preview.Request with { Flags = RequestFlags.None, Args = Held(10, 5, 2, 3).Set("preview.token", token) },
            preview.State, f.World, preview.Grant, null, null, null, default) { Edit = preview.Edit };
        Assert.True((await Run(op, apply)).Ok);
    }

    [Fact]
    public async Task The_aimed_object_answer_names_it_and_says_what_it_allows()
    {
        var f = WithChair(out var chair, new(5, 2, 3));
        var locator = new FakeLocator();
        locator.Positions[7] = new(0, 2, 3);
        locator.Aims[7] = Vector3.UnitX;
        var walls = new NearbyWallsOperation(f.Props, locator);
        var look = await Look();
        Assert.NotNull(look);
        Assert.Equal(10u, look.Entity);
        Assert.Equal("Wooden chair", look.Name);
        Assert.True(look.CanMove && look.CanCopy && look.CanPlace);
        Assert.Equal(PropsCatalogueTests.ChairId, look.Template!.Id);
        Assert.Equal(1f, look.Size);

        f.Props.ItemsIn[chair.Entity] = 5;
        look = await Look();
        Assert.False(look!.CanMove);
        Assert.Equal("has items", look.MoveBrief);
        Assert.EndsWith("Empty it first.", look.Move);
        Assert.True(look.CanCopy);

        f.Props.Live[chair.Entity] = chair with { Flags = PropFlags.Altar | PropFlags.Placed };
        look = await Look();
        Assert.Equal("Flame Altars can't be picked up.", look!.Move);
        Assert.Null(look.Template);
        Assert.False(look.CanPlace);

        locator.Aims[7] = -Vector3.UnitX; // the hit isn't where the server has them looking
        Assert.Null(await Look());

        async Task<PropLook?> Look()
        {
            var ctx = f.Context("props-walls", new ShaperArgs().Set(PropLook.X, 4.8).Set(PropLook.Y, 2.2).Set(PropLook.Z, 3));
            var result = await walls.RunAsync(ctx);
            Assert.True(result.Ok, result.Text);
            Assert.True(result.Data!.Count <= ShaperProtocol.MaxArgs);
            return PropLook.Decode(result.Data.Get(PropLook.Key));
        }
    }

    [Fact]
    public void The_look_round_trips_and_a_malformed_one_is_dropped()
    {
        var look = new PropLook(10, "Oak Tree", PropsCatalogueTests.Chair, new(1, 2, 3), Quaternion.Identity, 2, 123, "No.", "has items");
        var back = PropLook.Decode(look.Encode());
        Assert.Equal(look, back);
        Assert.Null(PropLook.Decode("{"));
        Assert.Null(PropLook.Decode(look.Encode().Replace("\"S\":2", "\"S\":0")));
        Assert.Null(PropLook.Decode(new string('x', 5000)));
    }

    [Fact]
    public void Angles_turn_back_into_the_same_rotation()
    {
        var random = new Random(4);
        for (int i = 0; i < 200; i++)
        {
            var q = Quaternion.CreateFromYawPitchRoll((float)(random.NextDouble() * 6 - 3), (float)(random.NextDouble() * 3 - 1.5), (float)(random.NextDouble() * 6 - 3));
            var (yaw, pitch, roll) = PropGeometry.Angles(q);
            Assert.True(Math.Abs(Quaternion.Dot(q, PropGeometry.Rotation(yaw, pitch, roll, true))) > .99999f);
        }
    }

    [Fact]
    public async Task Through_the_pipeline_a_pick_up_needs_the_props_node_and_leaves_protected_objects()
    {
        var fixture = WithChair(out var chair);
        var permissions = new FakePermissions().Grant(new(7), ShaperNodes.Use);
        var settings = new ShaperServerSettings();
        var registry = new OperationRegistry();
        registry.Register(new MovePropsOperation(fixture.Props));
        var guard = new FakeGuard();
        var services = new ShaperServices(fixture.World, guard, new FakeLocator(), () => settings, registry);
        var pipeline = new RequestPipeline(services, new ShaperPolicy(permissions, () => settings), new FakeReplies());
        var request = new ShaperRequest(5, "prop-move", null, Held(10, 2, 2, 3), RequestFlags.None);
        Assert.Equal(RefusalCode.NoPermission, (await pipeline.Submit(new(new(7), "Builder"), request)).Code);
        permissions.Grant(new(7), ShaperNodes.Props);
        guard.Protected.Add((new(2, 4, 6, 1, 1, 1), new(chair.Entity, "Guarded chair", chair.Position)));
        Assert.Equal(RefusalCode.Protected, (await pipeline.Submit(new(new(7), "Builder"), request)).Code);
        guard.Protected.Clear();
        Assert.True((await pipeline.Submit(new(new(7), "Builder"), request)).Ok);
        Assert.Equal(new[] { chair.Entity }, fixture.Props.Removed);
    }

    // ---- review (prop-hands): resized objects, put-down atomicity and re-checks, the look's size on the wire ----

    private static PropsFixture WithTree(float size, Vector3? stretch = null)
    {
        var f = new PropsFixture();
        f.Props.Catalogue = new PropCatalogue([PropsCatalogueTests.Chair], () => []) { AreaTemplates = [PropsClearTests.Tree] };
        f.Props.Live[new(20)] = PropsClearTests.Object(20, PropsClearTests.Tree, new(1, 2, 3), size: size) with { Scale = stretch ?? new Vector3(size) };
        return f;
    }

    [Theory]
    [InlineData(.71f)]
    [InlineData(.83f)]
    [InlineData(1.07f)]
    public async Task A_tree_at_its_natural_size_is_moved_and_copied_at_that_size(float size)
    {
        var f = WithTree(size);
        var move = await Run(new MovePropsOperation(f.Props), f.Context("prop-move", Held(20, 5, 2, 3)));
        Assert.True(move.Ok, move.Text);
        Assert.Equal(new float?[] { size }, f.Props.Scales);
        Assert.Equal(new EntityId[] { new(20) }, f.Props.Removed);

        var g = WithTree(size);
        var copy = await Run(new DuplicatePropsOperation(g.Props), g.Context("prop-duplicate", Held(20, 5, 2, 3)));
        Assert.True(copy.Ok, copy.Text);
        Assert.Equal(new float?[] { size }, g.Props.Scales);
        Assert.Empty(g.Props.Removed);
    }

    [Fact]
    public void A_resized_object_is_refused_only_when_the_server_cant_place_that_size_or_it_is_stretched_unevenly()
    {
        var f = WithTree(.83f);
        f.Props.ScaleAvailable = false;
        foreach (var op in new IShaperOperation[] { new MovePropsOperation(f.Props), new DuplicatePropsOperation(f.Props) })
        {
            op.Footprint(f.Context(op.Id, Held(20, 5, 2, 3)), out var refusal);
            Assert.Contains("can't place objects at a different size", refusal!.Text);
        }
        var g = WithTree(.83f, new Vector3(.8f, .9f, .8f));
        foreach (var op in new IShaperOperation[] { new MovePropsOperation(g.Props), new DuplicatePropsOperation(g.Props) })
        {
            op.Footprint(g.Context(op.Id, Held(20, 5, 2, 3)), out var refusal);
            Assert.Contains("stretched unevenly", refusal!.Text);
        }
    }

    [Fact]
    public async Task A_fresh_put_down_whose_old_object_wont_go_leaves_exactly_the_old_one()
    {
        var f = WithChair(out var chair);
        f.Props.RefuseRemove.Add(chair.Entity);
        var result = await Run(new MovePropsOperation(f.Props), f.Context("prop-move", Held(10, 5, 2, 3)));
        Assert.False(result.Ok);
        Assert.Equal(chair, Assert.Single(f.Props.Live.Values));
        Assert.Equal(1, f.World.Groups);
    }

    [Fact]
    public async Task The_staged_put_down_checks_the_object_again_at_Enter()
    {
        foreach (var change in new Action<PropsFixture, PlacedProp>[]
        {
            (f, c) => f.Props.ItemsIn[c.Entity] = 1,
            (f, c) => f.Props.ItemsIn[c.Entity] = null,
            (f, c) => f.Props.IdentityStates[c.Entity] = (int)PropIdentityState.NetworkHold,
            (f, c) => f.Props.IdentityStates[c.Entity] = (int)PropIdentityState.LootChest,
            (f, c) => f.Props.Live.Remove(c.Entity),
            (f, c) => f.Props.Live[c.Entity] = c with { Position = new(9, 9, 9) },
        })
        {
            var f = WithChair(out var chair);
            var op = new MovePropsOperation(f.Props);
            var preview = f.Context("prop-move", Held(10, 5, 2, 3), RequestFlags.Preview);
            string token = (await Run(op, preview)).Data!.GetString("preview.token");
            change(f, chair);
            var apply = new OperationContext(preview.Caller, preview.Request with { Flags = RequestFlags.None, Args = Held(10, 5, 2, 3).Set("preview.token", token) },
                preview.State, f.World, preview.Grant, null, null, null, default) { Edit = preview.Edit };
            var result = await Run(op, apply);
            Assert.False(result.Ok, result.Text);
            Assert.Empty(f.Props.Placements);
            Assert.Empty(f.Props.Removed);
        }
    }

    [Fact]
    public async Task The_aimed_object_answer_always_fits_one_protocol_value()
    {
        var f = new PropsFixture();
        var longName = new PropTemplate(PropsCatalogueTests.ChairId, "Prop_Chair", new string('\u6728', 250), "Furniture", 123);
        f.Props.Catalogue = new PropCatalogue([longName], () => []);
        var chair = PropsFixture.Chair(new(10), new(5, 2, 3));
        f.Props.Live[chair.Entity] = chair;
        f.Props.ItemsIn[chair.Entity] = 5;
        var locator = new FakeLocator();
        locator.Positions[7] = new(0, 2, 3);
        locator.Aims[7] = Vector3.UnitX;
        var result = await new NearbyWallsOperation(f.Props, locator).RunAsync(
            f.Context("props-walls", new ShaperArgs().Set(PropLook.X, 4.8).Set(PropLook.Y, 2.2).Set(PropLook.Z, 3)));
        Assert.True(result.Ok, result.Text);
        foreach (var pair in result.Data!.Items)
            Assert.True(System.Text.Encoding.UTF8.GetByteCount(pair.Value) <= ShaperProtocol.MaxText, $"{pair.Key}: {pair.Value.Length} chars");
        var look = PropLook.Decode(result.Data.Get(PropLook.Key));
        Assert.NotNull(look);
        Assert.False(look.CanMove);
    }
}
