using System.Numerics;
using System.Reflection;
using Kiln;
using Kiln.TestKit;
using KilnShaper.Client;
using KilnShaper.Core.Clipboard;
using KilnShaper.Ops;
using KilnShaper.Panel;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>ux-hand: the ghost of what is in the hand is what a click there sends: the copy's whole box, an arch that faces the player,
/// a line from click to click.</summary>
public sealed class HandGhostTests
{
    private static readonly CellPos At = new(40, 30, 50);

    private static ShaperPanel Panel(PanelSessionTests.Session session, Func<ShaperFace?> look) =>
        new(session) { Clock = () => 1000, EscapeToast = _ => { }, WedgeLook = look };

    private static AimToolState Look(ShaperPanel panel) => ((IAimLookTool)panel.ArmedTool!).AimLook;

    private static void Click(ShaperPanel panel, CellPos at, AimRay? ray = null) =>
        panel.ArmedTool!.Primary(new(at, false, KeyMods.None, false) { Ray = ray });

    [Theory]
    [InlineData(ShaperFace.South, 38, 50)] // looking north: it goes north from the aimed cell, its middle on it
    [InlineData(ShaperFace.North, 38, 48)]
    [InlineData(ShaperFace.West, 40, 49)]  // looking east
    [InlineData(ShaperFace.East, 36, 49)]
    public void The_copy_hangs_by_the_middle_of_the_side_nearest_the_player_and_its_low_corner_is_sent(ShaperFace toward, int x, int z)
    {
        var session = new PanelSessionTests.Session { Copy = new(0, 0, 0, 5, 4, 3) };
        using var panel = Panel(session, () => toward);
        Assert.True(panel.Choose("copy", "copy.paste"));
        var box = new CellBox(x, At.Y, z, 5, 4, 3);
        Assert.Equal(box, Look(panel).Shape!.Value.Shown(At));
        Click(panel, At);
        Assert.Equal(ShaperArgs.FormatCell(box.Min), session.Sent[^1].Args.Get("at"));
        var hand = panel.PreviewInHand;
        Assert.Equal(box, hand.Box);
        Assert.Equal(At, hand.SetDownAt);
    }

    [Fact]
    public void A_turned_copy_keeps_its_place_and_its_side_with_its_new_size()
    {
        var session = new PanelSessionTests.Session { Copy = new(0, 0, 0, 5, 4, 3) };
        var toward = ShaperFace.South;
        using var panel = Panel(session, () => toward);
        Assert.True(panel.Choose("copy", "copy.paste"));
        Click(panel, At);
        toward = ShaperFace.East;                 // the player walked round it since
        session.Copy = new(0, 0, 0, 3, 4, 5);     // R
        Assert.True(panel.ClipboardTurned());
        Assert.Equal("39,30,50", session.Sent[^1].Args.Get("at"));
        Assert.Equal(new CellBox(39, 30, 50, 3, 4, 5), panel.PreviewInHand.Box);
    }

    [Fact]
    public void A_server_that_never_says_the_copys_size_gets_the_aimed_cell_as_before()
    {
        var session = new PanelSessionTests.Session();
        using var panel = Panel(session, () => ShaperFace.South);
        Assert.True(panel.Choose("copy", "copy.paste"));
        Assert.Null(Look(panel).Shape!.Value.Shown(At));
        Click(panel, At);
        Assert.Equal("40,30,50", session.Sent[^1].Args.Get("at"));
    }

    [Fact]
    public void An_arch_stands_in_the_wall_aimed_at_across_the_players_view_and_opens_it()
    {
        var session = new PanelSessionTests.Session();
        using var panel = Panel(session, () => ShaperFace.West);   // looking east at a wall
        panel.SideNumber("size", 2);
        panel.SideNumber("level", 6);
        Assert.True(panel.Choose("shapes", "shapes.arch"));
        var ray = new AimRay(default, Vector3.UnitX, Solid: new(41, 30, 50), Outside: At);
        Click(panel, At, ray);
        var sent = session.Sent[^1];
        Assert.Equal(("west", "1", "1"), (sent.Args.Get("facing"), sent.Args.Get("depth"), sent.Args.Get("open")));
        Assert.Equal(new CellBox(41, 30, 48, 1, 6, 5), sent.Selection!.Bounds); // the wall's first cell, not the air before it
        var look = Look(panel);
        Assert.Equal(sent.Selection.Bounds, look.Down!.Value.Shape.Shown(look.Down.Value.At));
        // On the ground it starts where it is aimed at.
        Assert.Equal(At, look.Shape!.Value.Anchor(At, ray with { Solid = new(40, 29, 50) }));

        Assert.True(((IShaperTurnTool)panel.ArmedTool!).Turn(1));
        Assert.NotEqual("west", session.Sent[^1].Args.Get("facing"));
        var turned = session.Sent[^1].Selection!.Bounds;
        Assert.Equal((5, 6, 1), (turned.SizeX, turned.SizeY, turned.SizeZ));
    }

    [Theory]
    [InlineData(ShaperFace.West)]
    [InlineData(ShaperFace.South)]
    [InlineData(ShaperFace.North)]
    public void On_an_older_server_the_arch_is_shown_as_that_server_makes_it_and_R_says_why_not(ShaperFace toward) => ModeToolPickingTests.Run(r =>
    {
        Welcome(r, ServerCan.None);
        typeof(ShaperPanel).GetProperty(nameof(ShaperPanel.WedgeLook), BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(r.Panel, () => (ShaperFace?)toward);
        r.Panel.SideNumber("size", 2);
        Assert.True(r.Panel.Choose("shapes", "shapes.arch"));
        r.Panel.Close();
        // That server only makes it across X, whatever it is asked for.
        var shown = Look(r.Panel).Shape!.Value.Shown(At)!.Value;
        Assert.Equal((5, 1), (shown.SizeX, shown.SizeZ));
        r.Client.SetTarget(new(At, false, null));
        r.Click();
        Assert.Equal(shown, r.Transport.Sent[^1].Selection!.Bounds);
        r.Tick();
        Assert.False(r.Client.Hand!.Can(HandKeys.Turn));
        int sent = r.Transport.Sent.Count;
        r.Warned = [];
        r.Input.Press(ShaperInput.R);
        Assert.Equal(sent, r.Transport.Sent.Count);
        Assert.Equal("Arch can't be turned here: this server has an older Kiln Shaper.", Assert.Single(r.Warned));
        // The same player on a newer server.
        Welcome(r, ServerCan.All);
        r.Tick();
        Assert.True(r.Client.Hand!.Can(HandKeys.Turn));
    });

    private static void Welcome(ModeToolPickingTests.Rig r, ServerCan can) => r.Client.OnWelcome(new(ShaperProtocol.Version, r.Client.Grant, .5) { Can = can });

    [Fact]
    public void On_an_older_server_a_line_is_shown_between_the_corners_that_server_takes()
    {
        var line = AimShape.Of("line", new Dictionary<string, string> { ["thickness"] = "3" }, 0) with { Start = new(10, 5, 9) };
        Assert.Equal((new CellPos(10, 5, 9), new CellPos(4, 5, 12)), line.Ends(new(4, 5, 12)));
        var old = line.OnOldServer(null, null);
        Assert.Equal((new CellPos(4, 5, 9), new CellPos(10, 5, 12)), old.Ends(new(4, 5, 12)));
        Assert.Equal(new CellBox(4, 5, 9, 7, 1, 4), old.Shown(new(4, 5, 12))); // no thicker than its box
        // Corners marked inside that box count there.
        Assert.Equal((new CellPos(6, 5, 10), new CellPos(10, 5, 12)), line.OnOldServer(new(6, 5, 10), new(90, 5, 10)).Ends(new(4, 5, 12)));
    }

    [Fact]
    public void The_welcome_says_what_the_server_makes_and_old_and_new_read_each_other()
    {
        var w = new NetWriter();
        new ShaperWelcome(ShaperProtocol.Version, ShaperGrant.None with { PropsRefund = true, RequireMaterials = true }, .5).Encode(w);
        byte[] now = w.ToArray();
        var r = new NetReader(now);
        Assert.Equal(ServerCan.All, ShaperWelcome.Decode(ref r).Can);
        Assert.Equal(0, r.Remaining);
        // 1.7.2 sends the same without the last field, and leaves it unread.
        var old = new NetReader(now.AsSpan(0, now.Length - 1).ToArray());
        var welcome = ShaperWelcome.Decode(ref old);
        Assert.Equal((ServerCan.None, true, .5), (welcome.Can, welcome.Grant.RequireMaterials, welcome.CellSize));
    }

    [Fact]
    public void A_thick_line_runs_from_the_first_click_to_the_second_and_a_right_click_goes_back_one_step()
    {
        var session = new PanelSessionTests.Session();
        using var panel = Panel(session, () => ShaperFace.South);
        Assert.True(panel.Choose("shapes", "shapes.line"));
        var tool = panel.ArmedTool!;
        string First() => string.Join(",", tool.Hints!.Select(h => h.Label));
        Assert.Equal("Start here,Thickness", First());
        session.Sent.Clear();
        Click(panel, At);
        Click(panel, At);                         // the second half of a double click
        Assert.Empty(session.Sent);
        Assert.Equal("End here,Start again,Thickness", First());
        Click(panel, new(50, 30, 44));
        var sent = Assert.Single(session.Sent);
        Assert.Equal(("40,30,50", "50,30,44"), (sent.Args.Get("start"), sent.Args.Get("end")));
        Assert.Equal(new CellBox(40, 30, 44, 11, 1, 7), sent.Selection!.Bounds); // for a server that doesn't know the two ends
        Assert.Null(tool.Hints);
        // Shift + wheel is its thickness.
        Assert.True(tool.TryWheel(2, KeyMods.Shift, false));
        Assert.Equal("3", session.Sent[^1].Args.Get("thickness"));
        Assert.Equal("Thick line · thickness 3", tool.Summary);

        int before = session.Sent.Count;
        var click = new ShaperToolClick(new(0, 0, 0), false, KeyMods.None, false);
        tool.Secondary(click);                    // the end is in the hand again
        Assert.False(panel.HasPreview);
        Assert.Equal("End here,Start again,Thickness", First());
        tool.Secondary(click);                    // and now the start
        Assert.Equal("Start here,Thickness", First());
        Assert.Equal(before, session.Sent.Count);
    }

    [Fact]
    public void Each_shape_has_a_figure_of_its_own()
    {
        var figures = ShaperJobs.ById("shapes")!.Variants.ToDictionary(v => v.Id, v =>
            AimShape.Of(v.Op, new Dictionary<string, string> { ["kind"] = v.Value ?? "" }, 0).Figure);
        Assert.Equal(AimFigure.Ball, figures["shapes.sphere"]);
        Assert.Equal(AimFigure.Ball, figures["shapes.ellipsoid"]);
        Assert.Equal(AimFigure.Cylinder, figures["shapes.cyl"]);
        Assert.Equal(AimFigure.Cone, figures["shapes.cone"]);
        Assert.Equal(AimFigure.Pyramid, figures["shapes.pyramid"]);
        Assert.Equal(AimFigure.Wedge, figures["shapes.wedge"]);
        Assert.Equal(AimFigure.Arch, figures["shapes.arch"]);
        Assert.Equal(AimFigure.Line, figures["shapes.line"]);
        Assert.Equal([AimFigure.Box, AimFigure.Walls, AimFigure.Box, AimFigure.Cylinder, AimFigure.RoundWalls, AimFigure.Cylinder],
            figures.Where(f => f.Key.StartsWith("shapes.masonry", StringComparison.Ordinal)).Select(f => f.Value));
    }

    // ---- the server says how big the copy is ----

    private sealed class HostMod : Mod
    {
        public override void OnLoad() { }
    }

    [Fact]
    public void The_server_says_the_copys_size_with_the_first_answer_after_it_changed_and_again_after_a_hello()
    {
        using var kiln = new KilnHarness();
        var host = kiln.Load<HostMod>(new ModManifest("copy-size-host"));
        kiln.Step();
        kiln.WritePermissions("{ \"players\": { \"7656119\": { \"name\": \"Ada\", \"nodes\": [\"shaper.admin\"] } } }");
        var ada = kiln.Players.Join("Ada", 7656119).Entity;
        kiln.Step();
        kiln.As(host, () =>
        {
            using var server = new ShaperServer(((Mod)host.Instance!).Context, () => new ShaperServerSettings()) { IsChatAvailable = () => false };
            server.Start(null);
            var state = server.Pipeline.StateOf(ada);
            Assert.Null(server.WithCopySize(ada, null));                     // a client that never said hello
            server.LocalHello(ada, new(ShaperProtocol.Version, "1.8.0", false));
            Assert.Null(server.WithCopySize(ada, null));                     // no copy yet: nothing to say
            var store = new ClipboardStore();
            Assert.True(store.TrySet(new CellClipboard(2, 1, 3, [.. Enumerable.Repeat(Core.Cell.Of(5), 6)])));
            state.Clipboard = store;
            var said = server.WithCopySize(ada, new ShaperArgs().Set("kept", 7))!;
            Assert.Equal(("2,1,3", "7"), (said.Get(ShaperProtocol.CopySizeKey), said.Get("kept")));
            Assert.Null(server.WithCopySize(ada, null));                     // once
            Assert.True(store.TrySet(new CellClipboard(3, 1, 2, [.. Enumerable.Repeat(Core.Cell.Of(5), 6)])));
            Assert.Equal("3,1,2", server.WithCopySize(ada, null)!.Get(ShaperProtocol.CopySizeKey));
            server.LocalHello(ada, new(ShaperProtocol.Version, "1.8.0", false)); // the client started again
            Assert.Equal("3,1,2", server.WithCopySize(ada, null)!.Get(ShaperProtocol.CopySizeKey));
            state.Clipboard = null;
            Assert.Equal("none", server.WithCopySize(ada, null)!.Get(ShaperProtocol.CopySizeKey));
        });
    }

    [Fact]
    public void The_client_keeps_the_size_it_heard() => ModeToolPickingTests.Run(r =>
    {
        void Hear(string size) => r.Client.OnResult(new(900, "copy", true, 0, 0, "", new ShaperArgs().Set(ShaperProtocol.CopySizeKey, size)));
        IShaperSession session = r.Client;
        Assert.Null(session.Copy);
        Hear("5,4,3");
        Assert.Equal(new CellBox(0, 0, 0, 5, 4, 3), session.Copy);
        r.Client.OnResult(new(901, "undo", true, 0, 0, "", ShaperArgs.Empty));
        Assert.NotNull(session.Copy);
        Hear("none");
        Assert.Null(session.Copy);
    });

    [Fact]
    public void With_the_crosshair_on_the_preview_no_ghost_follows_it() => ModeToolPickingTests.Run(r =>
    {
        Assert.True(r.Panel.Choose("shapes", "shapes.sphere"));
        r.Client.SetTarget(new(new(20, 6, 20), false, null));
        r.Click();
        AimToolState Now() { r.Tick(); return r.Client.ReadAimTool(); }
        Assert.Equal((true, true), (Now().Building, Now().OnPreview));
        r.Ready(r.Transport.Sent[^1]);
        Assert.Equal((false, true), (Now().Building, Now().OnPreview));
        r.Client.SetTarget(new(new(60, 6, 20), false, null));
        Assert.Equal((false, false, true), (Now().Building, Now().OnPreview, Now().Down is not null));
    });

    [Theory, InlineData(false), InlineData(true)]
    public void The_strip_says_how_big_the_copy_or_the_Blueprint_in_hand_is_as_it_is_turned_now(bool blueprint) => ModeToolPickingTests.Run(r =>
    {
        void Hear(string size) => r.Client.OnResult(new(900, "rotate", true, 0, 0, "", new ShaperArgs().Set(ShaperProtocol.CopySizeKey, size)));
        string Line() { r.Tick(); return r.Panel.StripNow().Line; }
        if (blueprint) typeof(ShaperPanel).GetMethod("ArmPlace", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(r.Panel, ["Cottage"]);
        else Assert.True(r.Panel.Choose("copy", "copy.paste"));
        r.Panel.Close();
        Assert.Equal("", Line()); // a server that doesn't say
        Hear("8,5,6");
        Assert.Equal("8 × 5 × 6 cells", Line());
        Assert.Equal(new CellBox(0, 0, 0, 8, 5, 6), r.Client.Hand!.Tool.Extent);
        Hear("6,5,8");
        Assert.Equal("6 × 5 × 8 cells", Line());
        var kept = r.Client.Hand;
        r.Tick(); r.Tick();
        Assert.Same(kept, r.Client.Hand);
        Hear("none");
        Assert.Equal("", Line());
        Assert.True(r.Panel.Choose("shapes", "shapes.sphere"));
        Hear("8,5,6");
        r.Tick();
        Assert.Null(r.Client.Hand!.Tool.Extent); // a ball has its own size
    });

    [Fact]
    public void The_strip_and_the_row_say_a_Thick_line_s_thickness_and_its_two_clicks() => ModeToolPickingTests.Run(r =>
    {
        r.Client.Shortcuts.Register();
        Assert.True(r.Panel.Choose("shapes", "shapes.line"));
        r.Panel.Close();
        r.Tick();
        Assert.StartsWith("thickness ", r.Panel.StripNow().Line);
        Assert.DoesNotContain("across", r.Panel.StripNow().Line);
        Assert.Equal(("Start here", true), (r.Hints.Top!.Hints[0].Label, r.Hints.Top.Hints[0].Main));
        r.Click();
        r.Tick();
        Assert.Equal(["End here", "Start again", "Thickness"], r.Hints.Top!.Hints.Take(3).Select(h => h.Label));
    });
}
