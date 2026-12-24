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

    private static uint? At(PropsFixture f, WorldPosition hit, bool onObject = true) => PropAim.At(f.World, f.Props, hit, onObject, _ => true)?.Entity.Value;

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
        var settings = new ShaperServerSettings();
        var services = new ShaperServices(f.World, new FakeGuard(), player, () => settings, new());
        var ctx = f.Context("props-select", PropAim.Ask(new(100.5, 10, 97), onObject: true));
        ctx = new(ctx.Caller, ctx.Request, ctx.State, f.World, ctx.Grant, null, null, null, default, services) { Edit = ctx.Edit };
        Assert.Equal(1, (await new SelectPropsOperation(f.Props).RunAsync(ctx)).Data!.GetInt("count"));
        Assert.Equal(Wheel, Assert.Single(PropSelection.Get(ctx.State)!).Entity);

        var asked = new ShaperArgs().Set(PropLook.X, 100.5).Set(PropLook.Y, 10.0).Set(PropLook.Z, 97.0).Set(PropLook.OnObject, true);
        var answer = await new NearbyWallsOperation(f.Props, player).RunAsync(f.Context("props-walls", asked));
        var look = PropLook.Decode(answer.Data!.Get(PropLook.Key))!;
        Assert.Equal(Wheel.Value, look.Entity);
        Assert.Equal(WheelId, look.Template!.Id);
        Assert.InRange(look.Body!.Value.High.Y, 15, 15.3f);
        Assert.InRange(look.Body.Value.Low.Z, -5.4f, -5.3f);
        Assert.Null(PropHands.Look(f.Context("props-walls", asked), f.Props, new(101, 6.5, 95.7), onObject: true)!.Body); // the chair: a ring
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
