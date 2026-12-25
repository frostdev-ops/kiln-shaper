using System.Numerics;
using System.Text.Json.Nodes;
using Kiln;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Player report 12-24: the huge waterwheel can't be aimed at from anywhere, and an area doesn't take it. Its point is in the
/// axle, 15 m from the rim and 3 m behind the face, and Shaper's list of the world's objects didn't have it.</summary>
public sealed class PropAimTests
{
    private const string WheelName = "Animated_Watermill_03_AbsolutelyHuge";
    private static readonly Guid WheelId = new("02151735-9323-4535-8b4d-9307bd791bc1");
    private static readonly EntityId Wheel = new(50), Chair = new(10);

    // As Kiln gives the game's data: eight beams through the axle and the axle itself.
    private static JsonNode WheelShapes() => Shapes([.. new[] { 0, 22.3, 45, -22.5, -45, -67.3, -90, -112.3 }
        .Select(turn => Box(new(3, 15.04f, 3), turn)), Box(new(1.028f, .98f, 5.373f), 0)]);

    private static JsonNode Shapes(params JsonNode[] all) => new JsonObject
    {
        ["path"] = "ColliderResourceComponent", ["type"] = "keen::ecs::ColliderResourceComponent",
        ["value"] = new JsonObject { ["colliders"] = new JsonArray(new JsonObject { ["attachmentSlot"] = "Root", ["dataArray"] = new JsonArray(all) }) },
    };

    private static JsonObject Box(Vector3 half, double turn) => Shape("BoxColliderData", new JsonObject { ["halfSize"] = Xyz(half) }, turn: turn);

    private static JsonObject Shape(string type, JsonNode shape, Vector3 at = default, double turn = 0, string kind = "Solid") => new()
    {
        ["$type"] = type, ["flags"] = new JsonObject { ["isA"] = new JsonArray("Combat", kind), ["checkAgainst"] = new JsonArray() }, ["offset"] = Xyz(at),
        ["orientation"] = new JsonObject { ["x"] = 0, ["y"] = 0, ["z"] = Math.Sin(turn * Math.PI / 360), ["w"] = Math.Cos(turn * Math.PI / 360) },
        ["enabled"] = true, ["shape"] = shape,
    };

    private static JsonObject Xyz(Vector3 v) => new() { ["x"] = v.X, ["y"] = v.Y, ["z"] = v.Z };

    private static PlacedProp Placed(WorldPosition at, Quaternion? turn = null, float size = 1) =>
        new(Wheel, WheelId, WheelName, at, turn ?? Quaternion.Identity, new(size), 0, TemplateKind.Other, PropFlags.Saved);

    /// <summary>The wheel at (100, 20, 100) with its face towards -Z, and a chair at its foot.</summary>
    private static PropsFixture World(out FakeLocator player)
    {
        var f = new PropsFixture();
        f.Props.Catalogue = new([PropsCatalogueTests.Chair], () => [])
        {
            AreaTemplates = PropCatalogue.AreaTemplatesOf([new TemplateInfo(WheelId, WheelName, "", TemplateKind.Other, false, true, false)],
                new HashSet<Guid>(), _ => "Prop").ToArray(),
        };
        f.Props.Within = f.World;
        f.Props.Live[Wheel] = Placed(new(100, 20, 100));
        f.Props.Live[Chair] = PropsFixture.Chair(Chair, new(101, 6, 96));
        f.Props.Bodies[WheelId] = PropBody.Read(WheelShapes())!;
        f.Props.Bodies[PropsCatalogueTests.ChairId] = PropBody.Read(Shapes(Shape("BoxColliderData", new JsonObject { ["halfSize"] = Xyz(new(.3f, .5f, .3f)) }, new(0, .5f, 0))))!;
        player = new FakeLocator();
        player.Positions[7] = new(100, 10, 85);
        player.Aims[7] = Vector3.UnitZ;
        return f;
    }

    private static uint? At(PropsFixture f, WorldPosition hit, bool onObject = true) => PropAim.At(f.World, f.Props, hit, onObject)?.Entity.Value;

    [Fact]
    public void The_wheel_is_found_wherever_the_crosshair_is_on_it()
    {
        var f = World(out _);
        Assert.Equal(50u, At(f, new(100, 20, 94.63)));    // the end of the axle
        Assert.Equal(50u, At(f, new(103, 25, 97)));       // its face
        Assert.Equal(50u, At(f, new(100.5, 34.5, 97)));   // high on the rim
        Assert.Equal(50u, At(f, new(100, 4.95, 101)));    // under it
        Assert.Equal(50u, At(f, new(114.9, 20.2, 97.01)));
        Assert.Null(At(f, new(100, 4.95, 130)));          // on some other object, one nothing is known of
    }

    [Fact]
    public void On_the_ground_beside_it_only_what_is_near_counts_and_the_server_looks_once()
    {
        var f = World(out _);
        Assert.Null(At(f, new(108, 7, 97), onObject: false));
        Assert.Equal(10u, At(f, new(101.5, 6, 96.5), onObject: false));
        Assert.Equal(2, f.Props.Queries.Count);
    }

    [Fact]
    public void The_object_the_crosshair_is_on_goes_before_a_nearer_point()
    {
        var f = World(out _);
        Assert.Equal(10u, At(f, new(101, 6.5, 95.7)));    // the chair's front
        Assert.Single(f.Props.Queries);                   // found near: nothing far off is looked for
        Assert.Equal(50u, At(f, new(101.2, 7, 97)));      // the wheel right behind it, 1.4 m from the chair's point
    }

    [Fact]
    public async Task Select_aimed_prop_and_the_ring_take_the_same_object_and_the_ring_gets_its_size()
    {
        var f = World(out var player);
        Assert.Equal(Wheel, Assert.Single(await Select(f, player, new(100.5, 10, 97))));

        var asked = new ShaperArgs().Set(PropLook.X, 100.5).Set(PropLook.Y, 10.0).Set(PropLook.Z, 97.0).Set(PropLook.OnObject, true);
        var answer = await new NearbyWallsOperation(f.Props, player).RunAsync(f.Context("props-walls", asked));
        var look = PropLook.Decode(answer.Data!.Get(PropLook.Key))!;
        Assert.Equal(Wheel.Value, look.Entity);
        Assert.Equal(WheelId, look.Template!.Id);
        Assert.InRange(look.Body!.Value.High.Y, 15, 15.3f);
        Assert.InRange(look.Body.Value.Low.Z, -5.4f, -5.3f);
        Assert.Null(PropHands.Look(f.Context("props-walls", asked), f.Props, new(101, 6.5, 95.7), onObject: true)!.Body); // the chair: a ring
    }

    private static async Task<EntityId[]> Select(PropsFixture f, FakeLocator player, WorldPosition hit)
    {
        var settings = new ShaperServerSettings();
        var services = new ShaperServices(f.World, new FakeGuard(), player, () => settings, new());
        var ctx = f.Context("props-select", PropAim.Ask(hit, onObject: true));
        ctx = new(ctx.Caller, ctx.Request, ctx.State, f.World, ctx.Grant, null, null, null, default, services) { Edit = ctx.Edit };
        int count = (await new SelectPropsOperation(f.Props).RunAsync(ctx)).Data!.GetInt("count");
        var selected = PropSelection.Get(ctx.State)?.Select(p => p.Entity).ToArray() ?? [];
        Assert.Equal(selected.Length, count);
        return selected;
    }

    // The game's three walls: a box and a ball at its foot.
    private static JsonNode WallShapes(Vector3 half, float up) => Shapes(
        Shape("BoxColliderData", new JsonObject { ["halfSize"] = Xyz(half) }, new(0, up, 0)), Shape("SphereColliderData", JsonValue.Create(1.2), new(0, 1.188f, 0)));

    [Theory]
    [InlineData("Collider_OpenWorld_Blocking", 4, 6, .5f, 3)]
    [InlineData("Collider_OpenWorld_Blocking_Wide", 16, 6, .5f, 3)]
    [InlineData("Collider_OpenWorld_Blocking_mini", 1, 1, 1, 1)]
    public async Task An_invisible_wall_is_outlined_as_large_as_it_is_placed_or_in_the_hand(string name, float x, float y, float z, float up)
    {
        var half = new Vector3(x, y, z);
        var held = PropPreviewLookup.WallBox(WallShapes(half, up))!.Value;
        Assert.Equal(new Vector3(-x, up - y, -z), held.Min);
        Assert.Equal(new Vector3(x, up + y, z), held.Max);
        Assert.True(held.TryPlace(new(100, 20, 100), Quaternion.Identity, Vector3.One, out var at, out var size));
        Assert.Equal((new WorldPosition(100, 20 + up, 100), half * 2), (at, size));

        // Lying on its side and twice as large: the middle goes with the turn.
        var f = World(out var player);
        var lying = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2);
        f.Props.Live[Wheel] = Placed(new(100, 12, 90), lying, 2) with { TemplateName = name };
        f.Props.Bodies[WheelId] = PropBody.Read(WallShapes(half, up))!;
        var wall = await Outline();
        Assert.Equal(100 + 2 * up, wall.Position.X, 3);
        Assert.Equal(12, wall.Position.Y, 3);
        Assert.Equal(lying, wall.Rotation);
        Assert.Equal(half * 4, wall.Size);

        // Its data can't be read: a metre shows where it is.
        f.Props.Bodies.Remove(WheelId);
        f.Props.Live[Wheel] = f.Props.Live[Wheel] with { Scale = Vector3.One };
        wall = await Outline();
        Assert.Equal((new WorldPosition(100, 12, 90), Vector3.One), (wall.Position, wall.Size));

        async Task<PropWallOutline> Outline()
        {
            var answer = await new NearbyWallsOperation(f.Props, player).RunAsync(f.Context("props-walls", new ShaperArgs()));
            Assert.False(answer.Data!.Has("w1"));
            return PropWallOutline.Decode(answer.Data.Get("w0")!)!;
        }
    }

    [Fact]
    public async Task What_can_t_be_selected_isn_t_swapped_for_what_stands_beside_it()
    {
        var f = World(out var player);
        player.Positions[7] = new(100, 7, 85);
        var hit = new WorldPosition(100.4, 6.5, 95.9); // on the altar's side, 0.8 m from the chair's point
        var altar = PropsFixture.Chair(new(12), new(100.1, 6, 96)) with { Flags = PropFlags.Altar };
        f.Props.Live[altar.Entity] = altar;
        Assert.Equal(12u, PropHands.Look(f.Context("props-walls", new()), f.Props, hit, onObject: true)!.Entity);
        Assert.Empty(await Select(f, player, hit));
        Assert.Equal(Chair, Assert.Single(await Select(f, player, new(101, 6.5, 95.7))));
    }

    [Fact]
    public void A_thing_with_nothing_solid_is_meant_right_at_its_point()
    {
        var f = World(out _);
        // A cup on the chair's seat, one kind Shaper knows and whose body it doesn't.
        var cup = new PropTemplate(new("00000000-0000-4000-8000-000000000031"), "Prop_Cup", "Cup", "Decorations");
        f.Props.Catalogue = new([PropsCatalogueTests.Chair, cup], () => []);
        f.Props.Live[new(13)] = new(new(13), cup.Id, cup.Name, new(100.9, 7, 96), Quaternion.Identity, Vector3.One, 0, TemplateKind.Prop, PropFlags.Placed);
        Assert.Equal(13u, At(f, new(101, 7, 96.1)));
        Assert.Equal(10u, At(f, new(101.25, 7, 96.1)));  // the seat, farther from it
        Assert.Equal(10u, At(f, new(101, 6.5, 95.7)));   // the chair's front
        // An effect the server keeps to itself can't be seen, so it isn't meant.
        f.Props.Catalogue = new([PropsCatalogueTests.Chair, cup], () => ["Prop_Cup"]);
        Assert.Equal(10u, At(f, new(101, 7, 96.1)));
    }

    [Fact]
    public void A_wheel_the_player_s_game_has_turned_is_found_at_its_rim()
    {
        var f = World(out _);
        // The corner of a beam, the farthest out: 0.3 m outside the wheel where the server's beams meet.
        for (double turn = 0; turn < 23; turn += .5)
        {
            var (sin, cos) = Math.SinCos(turn * Math.PI / 180);
            Assert.Equal(50u, At(f, new(100 + 3 * cos - 15.04 * sin, 20 + 3 * sin + 15.04 * cos, 98)));
        }
        Assert.Null(At(f, new(100, 35.7, 98)));
    }

    [Fact]
    public void A_round_carpet_gets_the_ring_and_not_a_high_frame()
    {
        var f = World(out _);
        var carpet = PropBody.Read(Shapes(Shape("CylinderColliderData", new JsonObject { ["radius"] = 1.4, ["length"] = .035 })))!;
        Assert.Equal((-1.4f, 0f, 1.4f, .035f), (carpet.Low.X, carpet.Low.Y, carpet.High.Z, carpet.High.Y));
        f.Props.Bodies[PropsCatalogueTests.ChairId] = carpet;
        Assert.Null(PropHands.Look(f.Context("props-walls", new()), f.Props, new(102, 6.03, 96), onObject: true)!.Body);
        // On its side the round part stands up.
        var side = PropBody.Read(Shapes(Shape("CylinderColliderData", new JsonObject { ["radius"] = 1.4, ["length"] = 4 }, turn: 90)))!;
        Assert.Equal((-4d, 0d, -1.4, 1.4), (Math.Round(side.Low.X, 2), Math.Round(side.High.X, 2), Math.Round(side.Low.Y, 2), Math.Round(side.High.Y, 2)));
    }

    [Fact]
    public void A_turned_and_resized_object_is_hit_where_it_stands()
    {
        var body = PropBody.Read(WheelShapes())!;
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2); // its face towards X now
        var half = Placed(new(5000, 20, 7000), turn, .5f);
        Assert.InRange(body.Off(half, new(5001.5, 25, 7000)), 0, .001);
        Assert.InRange(body.Off(half, new(5000, 27.52, 7000)), 0, .001);
        Assert.InRange(body.Off(half, new(5002.5, 25, 7000)), .99, 1.01);
        Assert.InRange(body.Off(half, new(5000.5, 25, 7000)), .99, 1.01); // a metre inside
        Assert.Equal(double.PositiveInfinity, body.Off(half with { Scale = default }, new(5000, 20, 7000)));
        // A size below zero mirrors it, as the game does.
        var ball = PropBody.Read(Shapes(Shape("SphereColliderData", JsonValue.Create(.5), new(1, 0, 0))))!;
        Assert.Equal(0, ball.Off(Placed(default, size: -2), new(-3, 0, 0)), 3);
        Assert.Equal(4, ball.Off(Placed(default, size: -2), new(3, 0, 0)), 3);
    }

    [Fact]
    public void Every_kind_of_shape_is_read_and_only_solid_ones_count()
    {
        static double Off(JsonNode shapes, double x, double y, double z) =>
            PropBody.Read(shapes)!.Off(Placed(default), new(x, y, z));
        var ball = Shapes(Shape("SphereColliderData", JsonValue.Create(.5), new(1, 0, 0)));
        Assert.Equal(0, Off(ball, 1.5, 0, 0), 3);
        Assert.Equal(.5, Off(ball, 2, 0, 0), 3);
        // A trunk starts at its foot. Its ends are round, a cylinder's are flat; a length may point down.
        var trunk = new JsonObject { ["radius"] = .5, ["length"] = 8 };
        Assert.Equal(0, Off(Shapes(Shape("CapsuleColliderData", trunk.DeepClone())), .5, 6, 0), 3);
        Assert.Equal(0, Off(Shapes(Shape("CapsuleColliderData", trunk.DeepClone())), 0, 8.5, 0), 3);
        Assert.Equal(0, Off(Shapes(Shape("CylinderColliderData", trunk.DeepClone())), .2, 8, 0), 3);
        Assert.Equal(1, Off(Shapes(Shape("CylinderColliderData", trunk.DeepClone())), 0, 9, 0), 3);
        Assert.Equal(0, Off(Shapes(Shape("CapsuleColliderData", new JsonObject { ["radius"] = .5, ["length"] = -8 })), .5, -6, 0), 3);
        var read = PropBody.Read(Shapes(Shape("CapsuleColliderData", trunk.DeepClone()), Shape("SphereColliderData", JsonValue.Create(30.0), kind: "Interaction"), new JsonObject()))!;
        Assert.Equal(new Vector3(.5f, 8.5f, .5f), read.High);
        Assert.Null(PropBody.Read(Shapes(Shape("SphereColliderData", JsonValue.Create(2.0), kind: "Steering"))));
        var off = Shape("SphereColliderData", JsonValue.Create(2.0));
        off["enabled"] = false;
        Assert.Null(PropBody.Read(Shapes(off)));
        Assert.Null(PropBody.Read(null));
        Assert.Null(PropBody.Read(new JsonObject { ["value"] = 5 }));
    }

    [Fact]
    public void The_look_carries_the_body_and_a_malformed_one_is_left_out()
    {
        var look = new PropLook(50, "Waterwheel", null, new(1, 2, 3), Quaternion.Identity, 1, 0, Body: (new(-15, -15, -5), new(15, 15, 5)));
        Assert.Equal(look, PropLook.Decode(look.Encode()));
        Assert.Null(PropLook.Decode(look.Encode().Replace("\"B\":[-15,", "\"B\":["))!.Body);
        Assert.Null(PropLook.Decode(look.Encode().Replace("\"B\":[-15,", "\"B\":[-1e9,"))!.Body);
    }

    [Fact]
    public void The_client_says_when_the_crosshair_is_on_an_object()
    {
        var session = new PropsClientTests.Session();
        using var model = new PropsClientModel(session, action => action());
        model.SendWalls(new(1, 2, 3), clientEntity: 5);
        model.SendWalls(new(1, 2, 3));
        Assert.Equal([true, false], session.Sent.Select(s => s.Args.GetBool(PropLook.OnObject)));
        // Right click: the point under the crosshair, not the middle of its block.
        model.Aimed = (new(10.2, 4.1, 6.3), 5);
        Assert.True(new PropsPlacementTool(model, session, _ => true).Secondary(new(new(2, 4, 6), false, 0, false)));
        var sent = session.Sent[^1].Args;
        Assert.Equal((10.2, true), (sent.GetDouble("x"), sent.GetBool(PropAim.OnObject)));
    }
}
