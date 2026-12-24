using System.Numerics;
using System.Reflection;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using Xunit;
using PropGeometry = KilnShaper.Props.PropGeometry;
using Rig = KilnShaper.Tests.ModeToolPickingTests.Rig;

namespace KilnShaper.Tests;

/// <summary>Turning props: Place more takes the object's turn with its kind and size, and Alt + wheel turns the prop in the
/// hand in fine steps.</summary>
public sealed class PropTurningTests
{
    private const double Radians = Math.PI / 180;
    private static readonly PropTemplate Lamp = new(Guid.Parse("7a0e5b3c-1d2f-4a6b-8c9d-0e1f2a3b4c5d"), "Prop_Lamp", "Lamp", "Light", 12);

    private static Quaternion Turned(double yaw, double pitch, double roll) =>
        Quaternion.CreateFromYawPitchRoll((float)(yaw * Radians), (float)(pitch * Radians), (float)(roll * Radians));

    /// <summary>How far apart two rotations are, in degrees.</summary>
    private static double Apart(Quaternion a, Quaternion b)
    {
        var d = Quaternion.Normalize(a) * Quaternion.Conjugate(Quaternion.Normalize(b));
        return 2 * Math.Atan2(new Vector3(d.X, d.Y, d.Z).Length(), Math.Abs(d.W)) / Radians;
    }

    // ---- angles from a rotation ----

    private static void ComesBack(Quaternion q)
    {
        var (yaw, pitch, roll) = PropGeometry.Angles(q);
        double off = Apart(q, PropGeometry.Rotation(yaw, pitch, roll, true));
        Assert.True(off <= .05, $"{q}: {yaw}, {pitch}, {roll} is {off} degrees off");
        Assert.All(new[] { yaw, pitch, roll }, a => Assert.InRange(a, -180, 180));
    }

    [Fact]
    public void Any_rotation_comes_back_from_its_angles_also_straight_up_and_down()
    {
        var random = new Random(11);
        float Next() => (float)(random.NextDouble() * 2 - 1);
        for (int i = 0; i < 600; i++) ComesBack(Quaternion.Normalize(new(Next(), Next(), Next(), Next())));
        foreach (double pitch in new[] { 90, -90, 89.999, -89.999, 89.98, -89.98, 89.9, -89.9, 90.01 })
            foreach (double yaw in new[] { 0, 30, 45, 137.3, 180, -90, -179.9 })
                foreach (double roll in new double[] { 0, 15, 90, -120, 180 })
                    ComesBack(Turned(yaw, pitch, roll));
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(90, 0, 0)]
    [InlineData(45, 0, 0)]
    [InlineData(15, 0, 0)]
    [InlineData(-90, 0, 0)]
    [InlineData(180, 0, 0)]
    [InlineData(179, 0, 0)]
    [InlineData(47.25, 0, 0)]
    [InlineData(0, 90, 0)]
    [InlineData(30, 90, 0)]
    [InlineData(30, -90, 0)]
    [InlineData(0, 0, 90)]
    [InlineData(90, 0, 90)]
    [InlineData(45, 15, -30)]
    [InlineData(0, 150, 0)]
    [InlineData(0, 0, 180)]
    public void Plain_turns_come_back_as_the_same_plain_numbers(double yaw, double pitch, double roll) =>
        Assert.Equal((yaw, pitch, roll), PropGeometry.Angles(Turned(yaw, pitch, roll)));

    [Fact]
    public void Straight_up_or_down_the_whole_turn_is_the_yaw_and_standing_upright_has_no_tilt()
    {
        Assert.Equal((10d, 90d, 0d), PropGeometry.Angles(Turned(30, 90, 20)));
        Assert.Equal((50d, -90d, 0d), PropGeometry.Angles(Turned(30, -90, 20)));
        for (double yaw = -180; yaw <= 180; yaw += 7.3)
        {
            var (_, pitch, roll) = PropGeometry.Angles(Turned(yaw, 0, 0));
            Assert.Equal((0d, 0d), (pitch, roll));
        }
    }

    // ---- Place more ----

    private static (PropsClientTests.Session Session, PropsClientModel Model) Aimed(PropLook look)
    {
        var session = new PropsClientTests.Session();
        var model = new PropsClientModel(session, action => action());
        model.SendWalls(new(4.8, 2.2, 3), 5);
        session.Answer(1, "props-walls", new ShaperArgs().Set(PropLook.Key, look.Encode()));
        Assert.NotNull(model.Snapshot.Look);
        return (session, model);
    }

    private static PropLook Chair(Quaternion turn, float size = 1, string? place = null) =>
        new(10, "Wooden chair", PropsCatalogueTests.Chair, new(5, 2, 3), turn, size, 123, Place: place);

    /// <summary>The turn the server places the next one with.</summary>
    private static Quaternion Placed(PropsClientTests.Session session, PropsClientModel model)
    {
        var drafts = new List<PanelDraft>();
        model.Target(new(7, 2, 3), Vector3.UnitY);
        new PropsPlacementTool(model, session, d => { drafts.Add(d); return true; }).Primary(new(new(2, 4, 6), true, 0, false));
        var args = new ShaperArgs();
        foreach (var (key, value) in Assert.Single(drafts).Parameters!) args.Set(key, value);
        return PropEditOperation.Rotation(args);
    }

    [Theory]
    [InlineData(0, 0, 0, 1, false)]
    [InlineData(90, 0, 0, 1, false)]
    [InlineData(45, 0, 0, 1, false)]
    [InlineData(47, 0, 0, 1, true)]
    [InlineData(40, 25, -10, 1, true)]
    [InlineData(90, 0, 90, 2.5, false)]
    [InlineData(12, 90, 0, .5, true)]
    public void Place_more_takes_the_turn_with_the_kind_and_size_and_turns_freely_only_where_it_has_to(double yaw, double pitch, double roll, float size, bool free)
    {
        var (session, model) = Aimed(Chair(Turned(yaw, pitch, roll), size));
        using var lease = model;
        model.Tool = new(Yaw: 30, Pitch: 15, Roll: 45, FreeRotation: !free, Snap: PropSnap.Grid, Height: 1);
        Assert.Null(model.PlaceMore());
        var tool = model.Tool;
        Assert.Equal((yaw, pitch, roll, free, size), (tool.Yaw, tool.Pitch, tool.Roll, tool.FreeRotation, tool.Scale));
        Assert.Equal((PropSnap.Grid, 1d), (tool.Snap, tool.Height)); // where it goes is the player's still
        Assert.True(Apart(Turned(yaw, pitch, roll), Placed(session, model)) <= .05);
    }

    [Fact]
    public void Place_more_of_an_object_that_cant_be_placed_leaves_the_turn_alone()
    {
        var (_, model) = Aimed(Chair(Turned(47, 0, 0), place: "Altars can't be placed."));
        using var lease = model;
        model.Tool = new(Yaw: 30);
        Assert.NotNull(model.PlaceMore());
        Assert.Equal(new PropsToolSettings(Yaw: 30), model.Tool);
    }

    [Fact]
    public void An_object_stretched_unevenly_is_placed_again_at_the_usual_size_turned_like_it()
    {
        var f = new PropsFixture();
        var chair = PropsFixture.Chair(new(10), new(1, 2, 3)) with { Rotation = Turned(47, 0, 0), Scale = new(1, 2, 1) };
        f.Props.Live[chair.Entity] = chair;
        var look = PropHands.Look(f.Context("props-walls", new ShaperArgs()), f.Props, new(1, 2, 3), onObject: true)!;
        var (_, model) = Aimed(look);
        using var lease = model;
        Assert.Null(model.PlaceMore());
        Assert.Equal((47d, 1f, true), (model.Tool.Yaw, model.Tool.Scale, model.Tool.FreeRotation));
    }

    [Fact]
    public void The_turn_taken_from_an_object_goes_with_its_kind_and_the_players_own_comes_back_after()
    {
        var (session, model) = Aimed(Chair(Turned(40, 90, 0)));
        using var lease = model;
        var own = new PropsToolSettings(Yaw: 30);
        model.Tool = own;
        void Back(string how) => Assert.True((model.Tool.Yaw, model.Tool.Pitch, model.Tool.Roll, model.Tool.FreeRotation) == (30, 0, 0, false),
            $"{how}: {model.Tool.Yaw}, {model.Tool.Pitch}, {model.Tool.Roll}, {model.Tool.FreeRotation}");
        void Taken(string how) => Assert.True((model.Tool.Yaw, model.Tool.Pitch, model.Tool.FreeRotation) == (40, 90, true),
            $"{how}: {model.Tool.Yaw}, {model.Tool.Pitch}, {model.Tool.FreeRotation}");

        model.PlaceMore();
        model.PlaceMore();
        // The free hammer comes and goes, and the card picks the same prop again: it stays.
        model.Edit(t => t with { FreeHammer = true });
        model.Edit(t => t with { FreeHammer = false, Template = PropsCatalogueTests.Chair, Scale = 1 });
        Taken("the same prop");
        model.Edit(t => t with { Template = Lamp, Refund = false, Scale = 1 }); // another picture on the card
        Back("another prop");

        model.PlaceMore();
        model.Tool = model.Tool with { Template = null, FreeHammer = false, Scale = 1 }; // Esc
        Back("Esc");

        model.PlaceMore();
        session.Answer(9, "brush", new ShaperArgs()); // another edit tool takes over
        Back("another tool");

        // A pick-up that is put back returns to Place more as it was.
        session.Answer(1, "props-walls", new ShaperArgs().Set(PropLook.Key, Chair(Turned(40, 90, 0)).Encode()));
        model.PlaceMore();
        Assert.Null(model.PickUp(copy: true));
        Assert.Equal(0, model.Tool.Pitch);
        model.PutBack();
        Taken("put back");
        model.Tool = model.Tool with { Template = null };
        Back("Esc after putting back");

        model.PlaceMore();
        model.ClearWorld();
        Back("another world");
    }

    // ---- Alt + wheel ----

    private static (PropsClientTests.Session Session, PropsClientModel Model, PropsPlacementTool Tool) InHand(PropsToolSettings settings)
    {
        var session = new PropsClientTests.Session();
        var model = new PropsClientModel(session, action => action());
        model.Tool = settings;
        return (session, model, new PropsPlacementTool(model, session, _ => true));
    }

    [Fact]
    public void Alt_wheel_turns_a_prop_five_degrees_a_notch_and_one_with_Shift()
    {
        var start = new PropsToolSettings(PropsCatalogueTests.Chair, Distance: 12, Snap: PropSnap.Free, Yaw: 47, FreeRotation: true);
        var (_, model, tool) = InHand(start);
        using var lease = model;
        Assert.True(tool.TryWheel(1, KeyMods.Alt, false));
        Assert.Equal(52, model.Tool.Yaw);
        // Wheel up turns the way the card's first turning button does (Counterclockwise: PropTurn.By with the step).
        Assert.Equal(PropTurn.By(start, 0, 5), model.Tool);
        Assert.True(tool.TryWheel(1, KeyMods.Alt | KeyMods.Shift, false));
        Assert.Equal(53, model.Tool.Yaw);
        Assert.True(tool.TryWheel(-2, KeyMods.Alt, false));
        Assert.Equal((43d, 12d, 0d), (model.Tool.Yaw, model.Tool.Distance, model.Tool.Height));
        // Q + wheel lifts, also with Alt down; Ctrl + wheel is not the prop's.
        Assert.True(tool.TryWheel(1, KeyMods.Alt, true));
        Assert.Equal((43d, .5), (model.Tool.Yaw, model.Tool.Height));
        Assert.False(tool.TryWheel(1, KeyMods.Alt | KeyMods.Ctrl, false));
        Assert.Equal(43, model.Tool.Yaw);
    }

    [Fact]
    public void Alt_wheel_never_shows_angles_the_snapped_turn_had_rounded_away()
    {
        var (_, model, tool) = InHand(new(PropsCatalogueTests.Chair, Yaw: 47, Pitch: 7)); // snapped: 45 and 0
        using var lease = model;
        Assert.True(tool.TryWheel(1, KeyMods.Alt, false));
        Assert.Equal((50d, 0d, true), (model.Tool.Yaw, model.Tool.Pitch, model.Tool.FreeRotation));
    }

    [Fact]
    public void Alt_wheel_with_the_free_hammer_turns_nothing_and_moves_nothing()
    {
        var hammer = new PropsToolSettings(FreeHammer: true, Yaw: 10, Distance: 12, Snap: PropSnap.Free);
        var (_, model, tool) = InHand(hammer);
        using var lease = model;
        Assert.True(tool.TryWheel(1, KeyMods.Alt, false));
        Assert.Equal(hammer, model.Tool);
    }

    [Theory]
    [InlineData("new")]
    [InlineData("held")]
    [InlineData("copy")]
    public void A_prop_on_its_side_turns_about_the_world_s_upright_axis(string kind)
    {
        var (_, model) = Aimed(Chair(Turned(30, 0, 90)));
        using var lease = model;
        if (kind == "new") model.Tool = new(PropsCatalogueTests.Chair, Pitch: 90, Roll: 30);
        else Assert.Null(model.PickUp(copy: kind == "copy"));
        Quaternion Stands() => model.Held is { } held ? held.Turned(model.Tool)
            : PropGeometry.Rotation(model.Tool.Yaw, model.Tool.Pitch, model.Tool.Roll, model.Tool.FreeRotation);
        var before = Stands();
        Assert.True(new PropsPlacementTool(model, new PropsClientTests.Session(), _ => true).TryWheel(1, KeyMods.Alt, false));
        var by = Stands() * Quaternion.Conjugate(before); // what came on top, in the world's axes
        Assert.True(Apart(by, Turned(5, 0, 0)) < .01);
    }

    // ---- with the real client and panel ----

    private static void Run(Action<Rig> test) => ModeToolPickingTests.Run(test);

    private static void AimAt(Rig r, CellPos cell, bool air = false) =>
        r.Client.SetTarget(new(cell, air, null, air ? ShaperTargetKind.Air : ShaperTargetKind.Terrain));

    private static HandState Now(Rig r)
    {
        r.Tick();
        return r.Client.Hand!;
    }

    private static void Wheel(Rig r, int steps, KeyMods mods = KeyMods.None)
    {
        r.Tick();
        r.Input.Options.OnWheel!(new ToolInputWheel(steps, false, mods));
    }

    private sealed class Feature(IShaperTool tool) : IShaperClientFeature
    {
        public IShaperTool? ArmedTool => tool;
        public void Dispose() { }
    }

    [Theory]
    [InlineData("new")]
    [InlineData("held")]
    [InlineData("copy")]
    public void Alt_wheel_turns_a_prop_that_was_set_down_and_its_preview_follows(string kind) => Run(r =>
    {
        using var model = new PropsClientModel(r.Client, action => action());
        if (kind == "new") model.Tool = new(PropsCatalogueTests.Chair);
        else
        {
            model.SendWalls(new(4.8, 2.2, 3), 5);
            r.Client.OnResult(new(r.Transport.Sent[^1].Id, "props-walls", true, 0, 0, "",
                new ShaperArgs().Set(PropLook.Key, Chair(Quaternion.Identity).Encode())));
            Assert.Null(model.PickUp(copy: kind == "copy"));
        }
        var prop = new PropsPlacementTool(model, r.Client, r.Panel.Stage) { Host = () => r.Panel, Clock = () => r.Now };
        r.Features.Add(new Feature(prop));
        model.Target(new(10.25, 3.25, 10.25), Vector3.UnitY);
        AimAt(r, new(20, 6, 20));
        r.Tick();
        r.Click();
        r.Ready(r.Transport.Sent[^1]);
        AimAt(r, new(90, 6, 20)); // looking elsewhere: it stays where it is, and turns
        int sent = r.Transport.Sent.Count;

        Wheel(r, 1, KeyMods.Alt);
        Assert.Equal(5, model.Tool.Yaw);
        Assert.Equal(5, prop.Drawn.Tool.Yaw); // the ghost turns with the wheel, before the server is asked
        prop.Tick();
        Assert.Equal(sent + 1, r.Transport.Sent.Count);
        var turned = r.Transport.Sent[^1];
        Assert.Equal(("5", "1", "10.25"), (turned.Args.Get("yaw"), turned.Args.Get("free"), turned.Args.Get("x")));
        Assert.False(prop.Drawn.Ready);

        Wheel(r, 1, KeyMods.Alt);
        Assert.Equal(10, prop.Drawn.Tool.Yaw);
        prop.Tick(); // at the pace of the other changes
        Assert.Equal(sent + 1, r.Transport.Sent.Count);
        r.Now += PropsPlacementTool.RebuildGapMs;
        prop.Tick();
        Assert.Equal("10", r.Transport.Sent[^1].Args.Get("yaw"));
    });

    [Fact]
    public void Alt_wheel_reaches_the_prop_through_the_client_and_leaves_the_aim_point() => Run(r =>
    {
        using var props = ModeToolPickingTests.PropsWithImmediateSends(r);
        props.Model.Tool = new(PropsCatalogueTests.Chair, Distance: 9, Snap: PropSnap.Free);
        AimAt(r, new(20, 6, 20), air: true);
        var was = Now(r);
        Wheel(r, 1, KeyMods.Alt);
        Wheel(r, 1, KeyMods.Alt | KeyMods.Shift);
        Assert.Equal((6d, 9d), (props.Model.Tool.Yaw, props.Model.Tool.Distance));
        Assert.Equal(was.AirMetres, Now(r).AirMetres);
    });

    /// <summary>Puts <paramref name="kind"/> in the hand.</summary>
    private static void Take(Rig r, string kind)
    {
        switch (kind)
        {
            case "blueprint": typeof(ShaperPanel).GetMethod("ArmPlace", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(r.Panel, ["Cottage"]); break;
            case "outline": r.Features.Add(new Feature(new OutlineTool(r.Client, () => AreaView.Default))); break;
            case "curve": r.Features.Add(new Feature(new CurveTool(r.Client))); break;
            default: Assert.True(r.Panel.Choose(kind.Split('.')[0], kind)); break;
        }
        r.Panel.Close();
    }

    [Theory]
    [InlineData("shapes.sphere")]
    [InlineData("shapes.wedge")]
    [InlineData("shapes.arch")]
    [InlineData("fill.clearcube")]
    [InlineData("copy.paste")]
    [InlineData("blueprint")]
    [InlineData("outline")]
    [InlineData("curve")]
    public void Alt_wheel_does_nothing_with_what_cant_use_it_not_even_move_the_aim_point(string kind) => Run(r =>
    {
        Take(r, kind);
        AimAt(r, new(20, 6, 20), air: true);
        var was = Now(r);
        r.Transport.Sent.Clear();
        foreach (var mods in new[] { KeyMods.Alt, KeyMods.Alt | KeyMods.Shift })
        {
            Wheel(r, 1, mods);
            Wheel(r, -3, mods);
            Wheel(r, 1, mods);
        }
        var now = Now(r);
        Assert.Equal((was.Tool, was.AirMetres), (now.Tool, now.AirMetres));
        Assert.DoesNotContain(r.Transport.Sent, s => s.Op is "expand" or "contract" or "shift" or "curve" or "polygon");
    });

    [Fact]
    public void A_brush_s_strength_is_still_on_Alt_wheel() => Run(r =>
    {
        Take(r, "ground.add");
        double was = Now(r).Tool.Strength!.Value;
        Wheel(r, -1, KeyMods.Alt);
        Assert.Equal(was - .05, Now(r).Tool.Strength!.Value, 6);
    });

    [Fact]
    public void The_hint_row_names_the_fine_turn_beside_R_and_the_strip_says_the_angle() => Run(r =>
    {
        r.Client.Shortcuts.Register();
        using var props = ModeToolPickingTests.PropsWithImmediateSends(r);
        props.Model.Tool = new(PropsCatalogueTests.Chair);
        AimAt(r, new(20, 6, 20));
        r.Tick();
        var hints = r.Hints.Top!.Hints.ToList();
        int turn = hints.FindIndex(h => h.Label == "Turn"), fine = hints.FindIndex(h => h.Label == "Fine turn");
        Assert.True(turn >= 0 && fine == turn + 1, string.Join(", ", hints.Select(h => h.Label)));
        Assert.Equal((ShaperHintInput.Wheel, "Alt"), (hints[fine].Input, hints[fine].Key));
        Assert.Equal("", r.Panel.StripText().Settings);

        Wheel(r, 1, KeyMods.Alt);
        r.Tick();
        Assert.Equal("turned 5°", r.Panel.StripText().Settings);
        Assert.True(((IShaperTurnTool)props.ArmedTool!).Turn(1));
        r.Tick();
        Assert.Equal("turned 95°", r.Panel.StripText().Settings);
        props.Model.Tool = props.Model.Tool with { Height = .5, Yaw = 0 };
        r.Tick();
        Assert.Equal("1 cell up", r.Panel.StripText().Settings);
        props.Model.Tool = props.Model.Tool with { Yaw = -47, FreeRotation = false }; // snapped: what it shows is what it places
        r.Tick();
        Assert.Equal("1 cell up · turned -45°", r.Panel.StripText().Settings);

        // The strength keys moved: the fine turn is on them.
        var stronger = KeyBindings.Find("kiln-shaper.tool.stronger")!;
        var weaker = KeyBindings.Find("kiln-shaper.tool.weaker")!;
        Assert.True(KeyBindings.Rebind(stronger.Id, "PageUp") && KeyBindings.Rebind(weaker.Id, "PageDown"));
        r.Client.Shortcuts.Refresh();
        for (int i = 0; i < 3; i++) r.Tick();
        var moved = r.Hints.Top!.Hints.Single(h => h.Label == "Fine turn");
        Assert.Equal((ShaperHintInput.Key, "PageUp / PageDown"), (moved.Input, moved.Key));
    });

    [Theory]
    [InlineData("hammer")]
    [InlineData("shapes.sphere")]
    [InlineData("copy.paste")]
    public void Only_a_prop_in_the_hand_offers_the_fine_turn(string kind) => Run(r =>
    {
        using var props = ModeToolPickingTests.PropsWithImmediateSends(r);
        if (kind == "hammer") props.Model.Tool = new(FreeHammer: true);
        else Take(r, kind);
        AimAt(r, new(20, 6, 20));
        r.Tick();
        Assert.DoesNotContain(r.Hints.Top!.Hints, h => h.Label == "Fine turn");
    });
}
