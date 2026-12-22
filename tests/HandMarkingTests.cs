using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using Xunit;
using Rig = KilnShaper.Tests.ModeToolPickingTests.Rig;

namespace KilnShaper.Tests;

/// <summary>ux-hand: marking an area gives the height you want. The wheel works on the area once it is marked, a flat one goes up first,
/// and a drawn outline isn't gone with one stray click.</summary>
public sealed class HandMarkingTests
{
    private static readonly Vector3 AtTheGround = Vector3.Normalize(new(.3f, -.9f, .3f)), North = Vector3.Normalize(new(.1f, -.3f, .9f)), East = Vector3.Normalize(new(.9f, -.2f, .1f));
    private sealed class Eyes { public Vector3 Look = AtTheGround; }

    private static void Run(Action<Rig, Eyes> test) => ModeToolPickingTests.Run(r =>
    {
        var eyes = new Eyes();
        r.Client.PlayLook = () => eyes.Look;
        test(r, eyes);
    });
    private static ShaperFace? Side(Rig r) { r.Tick(); return r.Client.Hand!.WheelSide; }
    private static ShaperRequest Wheel(Rig r, int notches = 1, KeyMods mods = KeyMods.None)
    {
        r.Input.Options.OnWheel!(new(notches, false, mods));
        return r.Transport.Sent[^1];
    }
    private static void Area(Rig r, uint revision, CellBox box) =>
        r.Client.OnSelection(new(revision, new(SelectionShape.Cuboid, box, 1, []), new(box.X, box.Y, box.Z), new(box.X + box.SizeX - 1, box.Y, box.Z), box.Count));

    [Fact]
    public void A_flat_area_goes_up_first_and_keeps_that_until_the_player_looks_another_way() => Run((r, eyes) =>
    {
        r.Click();
        Assert.Equal("pos1", r.Transport.Sent[^1].Op);
        r.Client.OnSelection(new(1, null, new(8, 6, 4), null, 0));
        Assert.Null(Side(r));
        Area(r, 2, new(8, 6, 4, 6, 1, 6));
        Assert.Equal(ShaperFace.Up, Side(r));
        Assert.Equal(("expand", "up"), (Wheel(r).Op, r.Transport.Sent[^1].Args.Get("face")));
        Area(r, 3, new(8, 6, 4, 6, 2, 6)); // taller by one: still up
        Assert.Equal(ShaperFace.Up, Side(r));
        eyes.Look = East;
        Assert.Equal(ShaperFace.East, Side(r));
        Assert.Equal("east", Wheel(r).Args.Get("face"));
        eyes.Look = AtTheGround; // today's rule from now on
        Assert.Equal(ShaperFace.Down, Side(r));
    });

    [Fact]
    public void Making_a_flat_area_longer_with_the_wheel_does_not_turn_it_back_to_up() => Run((r, eyes) =>
    {
        Area(r, 1, new(8, 6, 4, 6, 1, 6));
        eyes.Look = North;
        Assert.Equal(ShaperFace.North, Side(r));
        Wheel(r);
        Area(r, 2, new(8, 6, 4, 6, 1, 7));
        Assert.Equal(ShaperFace.North, Side(r));
        // A new corner is a new area.
        r.Click();
        Area(r, 3, new(8, 6, 4, 9, 1, 9));
        Assert.Equal(ShaperFace.Up, Side(r));
        // One that is high already follows the look at once.
        r.Click();
        Area(r, 4, new(8, 6, 4, 9, 4, 9));
        Assert.Equal(ShaperFace.North, Side(r));
    });

    [Fact]
    public void The_wheel_is_for_the_area_also_when_the_crosshair_is_in_the_air_and_for_the_distance_while_a_corner_is_to_come() => Run((r, _) =>
    {
        r.Client.SetTarget(new(new(60, 40, 20), true, null, ShaperTargetKind.Air));
        r.Tick();
        double was = r.Client.Hand!.AirMetres!.Value;
        Assert.True(r.Client.Hand.Can(HandKeys.Distance));
        int sent = r.Transport.Sent.Count;
        r.Input.Options.OnWheel!(new(1, false, KeyMods.None));
        r.Tick();
        Assert.Equal((sent, true), (r.Transport.Sent.Count, r.Client.Hand!.AirMetres > was));
        was = r.Client.Hand.AirMetres!.Value;
        Area(r, 1, new(8, 6, 4, 6, 1, 6));
        Assert.Equal((ShaperFace.Up, false), (Side(r), r.Client.Hand!.Can(HandKeys.Distance)));
        Assert.Equal("expand", Wheel(r).Op);
        r.Tick();
        Assert.Equal(was, r.Client.Hand.AirMetres);
    });

    [Fact]
    public void The_height_an_area_was_marked_at_stays_when_it_gets_deeper_and_goes_along_when_it_moves() => Run((r, _) =>
    {
        Assert.Null(r.Client.MarkedRow);
        r.Click();
        Area(r, 1, new(8, 6, 4, 6, 1, 6));
        Assert.Equal(6, r.Client.MarkedRow);
        Wheel(r);
        Area(r, 2, new(8, 3, 4, 6, 4, 6));   // three deeper
        Assert.Equal(6, r.Client.MarkedRow);
        Area(r, 3, new(8, 3, 4, 6, 9, 6));   // five higher
        Assert.Equal(6, r.Client.MarkedRow);
        Area(r, 4, new(8, 10, 4, 6, 9, 6));  // moved up by seven
        Assert.Equal(13, r.Client.MarkedRow);
        Area(r, 5, new(8, 10, 4, 6, 2, 6));  // cut off above it: never outside the area
        Assert.Equal(11, r.Client.MarkedRow);
        r.Click();
        Area(r, 6, new(8, 2, 4, 6, 5, 6));   // a new corner is a new area
        Assert.Equal(2, r.Client.MarkedRow);
        r.Client.OnSelection(new(7, null, null, null, 0));
        Assert.Null(r.Client.MarkedRow);
    });

    private static readonly (int X, int Z)[] Corners = [(0, 0), (9, 0), (9, 9), (0, 9)];

    [Fact]
    public void One_stray_click_does_not_wipe_a_drawn_area() => Run((r, _) =>
    {
        var said = r.Warned = [];
        r.Client.OnSelection(new(5, new(SelectionShape.PolygonPrism, new(0, 6, 0, 10, 3, 10), 1, Corners), null, null, 300));
        int sent = r.Transport.Sent.Count;
        r.Click();
        Assert.Equal(sent, r.Transport.Sent.Count);
        Assert.Equal("This area has 4 points. Click again to replace it with a new one.", Assert.Single(said));
        r.Click();
        Assert.Equal("pos1", r.Transport.Sent[^1].Op);

        // A curve too, and with the other button. The question is asked anew for another area.
        var curve = new CurveWire(0, false, 1, 0, 0, [(new(0, 6, 0), 0), (new(5, 6, 0), 0), (new(9, 6, 5), 0)]);
        r.Client.OnSelection(new(6, new(SelectionShape.Curve, new(0, 6, 0, 10, 3, 10), 1, [], curve), null, null, 40));
        sent = r.Transport.Sent.Count;
        r.Input.Press(ShaperInput.Right); r.Input.Release(ShaperInput.Right);
        Assert.Equal(sent, r.Transport.Sent.Count);
        r.Input.Press(ShaperInput.Right); r.Input.Release(ShaperInput.Right);
        Assert.Equal("pos2", r.Transport.Sent[^1].Op);

        // A box, and two points, are quickly marked again.
        Area(r, 7, new(8, 6, 4, 6, 1, 6));
        sent = r.Transport.Sent.Count;
        r.Click();
        Assert.Equal(sent + 1, r.Transport.Sent.Count);
    });

    [Fact]
    public void The_question_does_not_stand_for_ever()
    {
        long now = 0;
        var marked = new ShaperSelectionState(5, new(SelectionShape.PolygonPrism, new(0, 6, 0, 10, 3, 10), 1, Corners), null, null, 300);
        var replace = new ReplaceDrawnArea(() => now, _ => { });
        Assert.False(replace.Allows(marked));
        now += ReplaceDrawnArea.AskMs + 1;
        Assert.False(replace.Allows(marked)); // another stray click, minutes later
        now += 500;
        Assert.True(replace.Allows(marked));
    }

    [Fact]
    public void A_finished_outline_asks_before_its_next_point_starts_another()
    {
        var session = new PanelSessionTests.Session { Selection = new(5, new(SelectionShape.PolygonPrism, new(0, 6, 0, 10, 3, 10), 1, Corners), null, null, 300) };
        var said = new List<string>();
        var view = new AreaView(AreaForm.Outline, [new(0, 6, 0), new(9, 6, 0), new(9, 6, 9)], Drawing: true);
        var tool = new OutlineTool(session, () => view, say: said.Add);
        var click = new ShaperToolClick(new(30, 6, 30), false, KeyMods.None, false);
        tool.Primary(click); // still drawing: a point more
        Assert.Single(session.Sent);
        view = view with { Points = [], Drawing = false };
        tool.Primary(click);
        Assert.Single(session.Sent);
        Assert.Single(said);
        tool.Primary(click);
        Assert.Equal(2, session.Sent.Count);
    }

    [Fact]
    public void A_click_far_from_an_outline_being_drawn_asks_before_it_starts_another()
    {
        var session = new PanelSessionTests.Session();
        var said = new List<string>();
        var view = new AreaView(AreaForm.Outline, [new(0, 6, 0), new(9, 6, 0)], Drawing: true, Revision: 4);
        var tool = new OutlineTool(session, () => view, say: said.Add);
        static ShaperToolClick At(int x) => new(new(x, 6, 0), false, KeyMods.None, false);
        tool.Primary(At(2000)); // two points are quickly set again
        Assert.Single(session.Sent);
        view = view with { Points = [new(0, 6, 0), new(9, 6, 0), new(9, 6, 9)], Revision = 5 };
        tool.Primary(At(9 + 1024)); // as far as a point may be
        Assert.Equal((2, 0), (session.Sent.Count, said.Count));
        tool.Primary(At(2000));
        Assert.Equal(2, session.Sent.Count);
        Assert.Equal("This area has 3 points. Click again to replace it with a new one.", Assert.Single(said));
        tool.Primary(At(2000));
        Assert.Equal((3, 1), (session.Sent.Count, said.Count));
    }
}
