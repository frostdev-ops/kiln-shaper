using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using Xunit;
using Rig = KilnShaper.Tests.ModeToolPickingTests.Rig;

namespace KilnShaper.Tests;

/// <summary>ux-hand: one gesture for everything that is put down. The first click sets it down as a preview, a click on the preview makes
/// it, a click elsewhere moves it there, a right click picks it up again.</summary>
public sealed class HandGestureTests
{
    private static void Run(Action<Rig> test) => ModeToolPickingTests.Run(test);

    private static HandState Now(Rig r)
    {
        r.Tick();
        return r.Client.Hand!;
    }

    private static void AimAt(Rig r, CellPos cell, AimRay? ray = null, bool air = false) =>
        r.Client.SetTarget(new(cell, air, ray, air ? ShaperTargetKind.Air : ShaperTargetKind.Terrain));

    private static void RightClick(Rig r)
    {
        r.Input.Press(ShaperInput.Right);
        r.Input.Release(ShaperInput.Right);
    }

    private static bool IsPreview(ShaperRequest request) => request.Flags.HasFlag(RequestFlags.Preview);

    private sealed class Feature(IShaperTool tool) : IShaperClientFeature
    {
        public IShaperTool? ArmedTool => tool;
        public void Dispose() { }
    }

    /// <summary>Puts it in the hand. The real panel is the preview's host for the prop, as in the game.</summary>
    private static IShaperTool Take(Rig r, string kind)
    {
        switch (kind)
        {
            case "ball": Assert.True(r.Panel.Choose("shapes", "shapes.sphere")); break;
            case "wedge": Assert.True(r.Panel.Choose("shapes", "shapes.wedge")); break;
            case "clearcube": Assert.True(r.Panel.Choose("fill", "fill.clearcube")); break;
            case "paste": Assert.True(r.Panel.Choose("copy", "copy.paste")); break;
            case "prop" or "held" or "wall" or "wheel":
                var model = new PropsClientModel(r.Client, action => action());
                if (kind != "held") model.Tool = new(kind == "wall" ? PropsCatalogueTests.Chair with { Name = "Collider_OpenWorld_Blocking_Wide" } : PropsCatalogueTests.Chair);
                else
                {
                    model.SendWalls(new(4.8, 2.2, 3), 5);
                    r.Client.OnResult(new(r.Transport.Sent[^1].Id, "props-walls", true, 0, 0, "", new ShaperArgs().Set(PropLook.Key,
                        new PropLook(10, "Wooden chair", PropsCatalogueTests.Chair, new(5, 2, 3), Quaternion.Identity, 1, 123).Encode())));
                    Assert.Null(model.PickUp(copy: false));
                }
                var tool = new PropsPlacementTool(model, r.Client, r.Panel.Stage) 
                {
                    Host = () => r.Panel, Clock = () => r.Now,
                    Bounds = _ => kind is "wall" or "wheel" ? new(new(-16, -3, -.5f), new(16, 9, .5f), 1) : null,
                };
                r.Features.Add(new Feature(tool));
                props = (model, tool);
                break;
        }
        r.Transport.Sent.Clear();
        return props?.Tool ?? r.Panel.ArmedTool!;
    }
    [ThreadStatic] private static (PropsClientModel Model, PropsPlacementTool Tool)? props;

    [Fact]
    public void Ctrl_V_takes_the_copy_in_hand_where_you_look() => Run(r =>
    {
        // A ball set down before is put away with its preview, as when Paste is picked.
        Take(r, "ball");
        ClickAt(r, new(8, 6, 4));
        r.Ready(r.Transport.Sent[^1]);
        r.Transport.Sent.Clear();
        r.Input.Press(ShaperInput.V, KeyMods.Ctrl);
        r.Input.Release(ShaperInput.V);
        Assert.Empty(r.Transport.Sent); // nothing is previewed where it was copied
        var hand = Now(r);
        Assert.Equal(HandKind.Paste, hand.Tool.Kind);
        Assert.False(r.Panel.HasPreview);
        ClickAt(r, new(20, 6, 9));
        var shown = Assert.Single(r.Transport.Sent);
        Assert.Equal(("paste", "20,6,9", true), (shown.Op, shown.Args.Get("at"), IsPreview(shown)));
        r.Ready(shown);
        // Once more: a fresh one at the crosshair.
        r.Input.Press(ShaperInput.V, KeyMods.Ctrl);
        r.Input.Release(ShaperInput.V);
        Assert.False(r.Panel.HasPreview);
        Assert.Equal(HandKind.Paste, Now(r).Tool.Kind);
        Assert.Single(r.Transport.Sent);
    });

    [Fact]
    public void Ctrl_V_a_group_may_not_use_still_asks_the_server_which_says_why()
    {
        Run(r =>
        {
            r.Client.OnWelcome(new(ShaperProtocol.Version,
                new(true, true, "builder", ShaperTabs.All & ~ShaperTabs.Clipboard, 4_000_000, 0, 10, false, true, true, true, true, false, 64, "Ready"), .5));
            r.Transport.Sent.Clear();
            r.Input.Press(ShaperInput.V, KeyMods.Ctrl);
            Assert.Equal("paste", Assert.Single(r.Transport.Sent).Op);
            Assert.Null(r.Panel.ArmedTool);
        });
    }

    /// <summary>One left click with the crosshair on <paramref name="cell"/>; a prop goes where its own aim is, the cell's middle.</summary>
    private static void ClickAt(Rig r, CellPos cell)
    {
        AimAt(r, cell);
        props?.Model.Target(r.Client.Grid.CenterOf(cell), Vector3.UnitY);
        r.Click();
    }

    [Theory]
    [InlineData("ball", "sphere")]
    [InlineData("wedge", "wedge")]
    [InlineData("clearcube", "clearcube")]
    [InlineData("paste", "paste")]
    [InlineData("prop", "prop-place")]
    [InlineData("held", "prop-move")]
    public void A_click_sets_it_down_on_its_preview_makes_it_and_elsewhere_moves_it(string kind, string op) => Run(r =>
    {
        props = null;
        var said = new List<string>();
        r.Panel.Say = said.Add;
        Take(r, kind);
        AimAt(r, new(20, 6, 20));
        Assert.Equal((HandPhase.Following, HandAim.Elsewhere), (Now(r).Phase, r.Client.Hand!.Aim));
        ClickAt(r, new(20, 6, 20));
        var first = Assert.Single(r.Transport.Sent);
        Assert.Equal((op, true), (first.Op, IsPreview(first)));
        Assert.Equal((HandPhase.Building, HandAim.OnPreview, true), (Now(r).Phase, r.Client.Hand!.Aim, r.Client.Hand.Can(HandKeys.PickUpAgain)));

        // Elsewhere: it moves there.
        AimAt(r, new(60, 6, 20));
        Assert.Equal(HandAim.Elsewhere, Now(r).Aim);
        ClickAt(r, new(60, 6, 20));
        var moved = r.Transport.Sent[^1];
        Assert.Equal((2, op, true), (r.Transport.Sent.Count, moved.Op, IsPreview(moved)));
        Assert.NotEqual(first.Args.Get(props is null ? "at" : "x"), moved.Args.Get(props is null ? "at" : "x"));

        // On it, before anyone could see it: nothing is made, and the player hears why. This is the second half of a double click.
        ClickAt(r, new(60, 6, 20));
        Assert.Equal(2, r.Transport.Sent.Count);
        Assert.Equal("The preview isn't ready yet.", Assert.Single(said));

        r.Ready(moved);
        Assert.Equal((HandPhase.Ready, HandAim.OnPreview), (Now(r).Phase, r.Client.Hand!.Aim));
        // Nor when the preview came between the two clicks of a double click, or a moment ago.
        ClickAt(r, new(60, 6, 20));
        r.Now += ShaperPanel.SeenMs - 1;
        ClickAt(r, new(60, 6, 20));
        Assert.Equal((2, 1), (r.Transport.Sent.Count, said.Count));
        r.Now++;
        ClickAt(r, new(60, 6, 20));
        var made = r.Transport.Sent[^1];
        Assert.Equal((3, op, false), (r.Transport.Sent.Count, made.Op, IsPreview(made)));
        Assert.Equal(moved.Args.Get("x"), made.Args.Get("x"));

        // While it is being made a click makes nothing more and says so.
        said.Clear();
        ClickAt(r, new(90, 6, 20));
        Assert.Equal(3, r.Transport.Sent.Count);
        Assert.Equal("Still making the last change. Esc stops it.", Assert.Single(said));
    });

    [Theory]
    [InlineData("ball")]
    [InlineData("paste")]
    [InlineData("prop")]
    [InlineData("held")]
    public void A_right_click_picks_it_up_again(string kind) => Run(r =>
    {
        props = null;
        Take(r, kind);
        ClickAt(r, new(20, 6, 20));
        r.Ready(r.Transport.Sent[^1]);
        Assert.True(Now(r).Can(HandKeys.PickUpAgain));
        RightClick(r);
        Assert.False(r.Panel.HasPreview);
        Assert.Single(r.Transport.Sent);
        Assert.Equal((HandPhase.Following, HandAim.Elsewhere, false), (Now(r).Phase, r.Client.Hand!.Aim, r.Client.Hand.Can(HandKeys.PickUpAgain)));
        ClickAt(r, new(20, 6, 20)); // the same spot: set down again, not made
        Assert.True(IsPreview(r.Transport.Sent[^1]));
        Assert.Equal(2, r.Transport.Sent.Count);
    });

    [Fact]
    public void With_nothing_set_down_a_right_click_does_nothing_for_a_shape_and_chooses_the_prop_aimed_at_for_a_prop() => Run(r =>
    {
        props = null;
        Take(r, "ball");
        RightClick(r);
        Assert.Empty(r.Transport.Sent);
        // Another change waits: the ball's right click leaves it alone.
        Assert.True(r.Panel.Stage(new("set")));
        RightClick(r);
        Assert.True(r.Panel.HasPreview);
        r.Panel.Disarm();
        Assert.True(r.Panel.HasPreview); // it wasn't the ball's
        r.Panel.Drop();

        Take(r, "prop");
        RightClick(r);
        Assert.Equal("props-select", Assert.Single(r.Transport.Sent).Op);
    });

    [Fact]
    public void A_tool_put_away_takes_its_own_preview_with_it() => Run(r =>
    {
        props = null;
        Take(r, "ball");
        ClickAt(r, new(20, 6, 20));
        Assert.True(r.Panel.HasPreview);
        r.Panel.Disarm();
        Assert.False(r.Panel.HasPreview);
    });

    [Fact]
    public void Another_prop_or_a_prop_put_back_takes_the_preview_of_the_last_one_away() => Run(r =>
    {
        props = null;
        Take(r, "held");
        ClickAt(r, new(20, 6, 20));
        props!.Value.Tool.Tick();
        Assert.True(r.Panel.HasPreview);
        Assert.True(props.Value.Model.PutBack());
        props.Value.Tool.Tick();
        Assert.False(r.Panel.HasPreview);
    });

    [Fact]
    public void Turning_and_lifting_a_prop_that_was_set_down_builds_its_preview_again_where_it_stands_and_enter_waits_for_it() => Run(r =>
    {
        props = null;
        var tool = Take(r, "prop");
        var (model, prop) = props!.Value;
        ClickAt(r, new(20, 6, 20));
        r.Ready(r.Transport.Sent[^1]);
        AimAt(r, new(90, 6, 20)); // looking away changes nothing about where it stands
        model.Target(new(45, 3, 10), Vector3.UnitY);
        Assert.True(((IShaperTurnTool)tool).Turn(1));
        prop.Tick();
        var turned = r.Transport.Sent[^1];
        Assert.Equal((2, "90", "10.25", true), (r.Transport.Sent.Count, turned.Args.Get("yaw"), turned.Args.Get("x"), IsPreview(turned)));
        r.Ready(turned);
        Assert.True(tool.TryWheel(2, KeyMods.None, vertical: true));
        prop.Tick(); // too soon after the turn: it waits, and Enter with it
        Assert.Equal(2, r.Transport.Sent.Count);
        Assert.False(r.Panel.Apply());
        Assert.Equal(HandPhase.Building, Now(r).Phase);
        r.Now += PropsPlacementTool.RebuildGapMs;
        prop.Tick();
        var lifted = r.Transport.Sent[^1];
        Assert.Equal((3, "4.25", "90"), (r.Transport.Sent.Count, lifted.Args.Get("y"), lifted.Args.Get("yaw")));
        // Looking at it makes it, although the crosshair is a metre under it.
        r.Ready(lifted);
        r.See();
        ClickAt(r, new(20, 6, 20));
        Assert.False(IsPreview(r.Transport.Sent[^1]));
    });

    /// <summary>A large object is placed by a click anywhere on it. Of an invisible wall only the spot it was put on counts, so a click a few
    /// metres along it still moves it.</summary>
    [Theory]
    [InlineData("wall", true)]
    [InlineData("wheel", false)]
    public void A_click_along_an_invisible_wall_moves_it(string kind, bool moves) => Run(r =>
    {
        props = null;
        Take(r, kind);
        ClickAt(r, new(20, 6, 20));
        r.Ready(r.Transport.Sent[^1]);
        r.See();
        ClickAt(r, new(26, 6, 20));
        var sent = r.Transport.Sent[^1];
        Assert.Equal((2, moves), (r.Transport.Sent.Count, IsPreview(sent)));
        if (!moves) return;
        Assert.Equal("13.25", sent.Args.Get("x"));
        r.Ready(sent);
        r.See();
        ClickAt(r, new(26, 6, 20));
        Assert.False(IsPreview(r.Transport.Sent[^1]));
    });

    /// <summary>Of Shaper's own piece the spot counts too, not its middle, which is metres above it: a click there makes it, and one along it
    /// moves it. Another size stands on the same spot, as its ghost does until the server has answered.</summary>
    [Fact]
    public void A_piece_is_made_by_a_click_on_the_spot_it_was_put_at() => Run(r =>
    {
        props = null;
        Take(r, "wall");
        var (model, tool) = props!.Value;
        model.ChoosePiece(InvisiblePieces.WallTile);
        model.Edit(t => t.Sized(new(16, 12)));
        void Click(CellPos cell)
        {
            AimAt(r, cell);
            var spot = r.Client.Grid.CenterOf(cell);
            model.Target(spot, Vector3.UnitY, new PieceAim(spot, Vector3.UnitY));
            r.Click();
        }
        Click(new(20, 6, 20));
        var first = Assert.Single(r.Transport.Sent);
        Assert.Equal((InvisiblePieces.Of(16, 12)!.Id.ToString("D"), "9.25"), (first.Args.Get("template"), first.Args.Get("y")));
        r.Ready(first);
        r.See();
        Click(new(26, 6, 20));
        var moved = r.Transport.Sent[^1];
        Assert.Equal((2, true), (r.Transport.Sent.Count, IsPreview(moved)));

        // sized before the server has answered: the ghost is where it is asked for next
        model.Edit(t => t.Sized(new(16, 4)));
        Assert.Equal(5.25, tool.Drawn.At.Y, 3);
        r.Now += 1000;
        tool.Tick();
        r.Ready(r.Transport.Sent[^1]);
        r.Now += 1000;
        tool.Tick();
        var sized = r.Transport.Sent[^1];
        Assert.Equal((InvisiblePieces.Of(16, 4)!.Id.ToString("D"), "5.25"), (sized.Args.Get("template"), sized.Args.Get("y")));
        r.Ready(sized);
        r.See();
        int sent = r.Transport.Sent.Count;
        Click(new(26, 6, 20));
        Assert.Equal((sent + 1, false), (r.Transport.Sent.Count, IsPreview(r.Transport.Sent[^1])));
    });

    /// <summary>A zone stops a prop put down in the world: the switch on the card asks for it once more where it was set down, as it is in the
    /// hand now, and a click on that preview makes it. Set down elsewhere it is without the switch again.</summary>
    [Theory]
    [InlineData("prop")]
    [InlineData("held")]
    public void What_a_zone_stops_can_be_put_down_there_with_the_card_s_switch(string kind) => Run(r =>
    {
        props = null;
        var tool = Take(r, kind);
        var way = (IAnywaySwitch)r.Panel;
        void No()
        {
            var sent = r.Transport.Sent[^1];
            r.Client.OnRefusal(new(sent.Id, sent.Op, RefusalCode.WorldRefused, "A zone here.", Data: new ShaperArgs().Set(ShaperProtocol.AnywayKey, 1)));
            r.Panel.Tick();
            props!.Value.Tool.Tick();
        }
        ClickAt(r, new(20, 6, 20));
        var first = r.Transport.Sent[^1];
        No();
        Assert.True(way.Offered);
        Assert.Contains(ShaperLocale.Get("panel.options.include_protected"), r.Panel.Message);
        Assert.True(((IShaperTurnTool)tool).Turn(1));

        way.On = true;
        r.Panel.Tick();
        var asked = r.Transport.Sent[^1];
        Assert.Equal((2, first.Op, first.Args.Get("x"), first.Args.Get("z")), (r.Transport.Sent.Count, asked.Op, asked.Args.Get("x"), asked.Args.Get("z")));
        Assert.NotEqual(first.Args.Get("yaw"), asked.Args.Get("yaw"));
        Assert.True(IsPreview(asked) && asked.Flags.HasFlag(RequestFlags.IncludeProtected));
        r.Ready(asked);
        props!.Value.Tool.Tick();
        Assert.Equal((HandPhase.Ready, HandAim.OnPreview), (Now(r).Phase, r.Client.Hand!.Aim)); // the tool's own preview still

        AimAt(r, new(60, 6, 20));
        ClickAt(r, new(60, 6, 20));
        Assert.False(r.Transport.Sent[^1].Flags.HasFlag(RequestFlags.IncludeProtected));
        Assert.False(way.Offered);
        No();
        way.On = true;
        r.Panel.Tick();
        r.Ready(r.Transport.Sent[^1]);
        r.See();
        ClickAt(r, new(60, 6, 20));
        Assert.True(!IsPreview(r.Transport.Sent[^1]) && r.Transport.Sent[^1].Flags.HasFlag(RequestFlags.IncludeProtected));
        Assert.False(way.Offered);
    });

    [Fact]
    public void A_held_copy_stays_in_hand_after_a_shift_click_on_its_preview() => Run(r =>
    {
        props = null;
        Take(r, "held");
        var (model, _) = props!.Value;
        model.PutBack();
        Assert.Null(model.PickUp(copy: true));
        ClickAt(r, new(20, 6, 20));
        r.Ready(r.Transport.Sent[^1]);
        void ShiftClick() { r.Input.Press(ShaperInput.Left, KeyMods.Shift); r.Input.Release(ShaperInput.Left); }
        ShiftClick();
        Assert.False(model.Held!.KeepNext); // too soon to have meant the preview
        r.See();
        ShiftClick();
        Assert.False(IsPreview(r.Transport.Sent[^1]));
        Assert.True(model.Held!.KeepNext);
    });

    [Theory]
    [InlineData(20, 5, 0, true)]   // straight at it
    [InlineData(20, 5, 8, false)]  // past it
    [InlineData(20, 40, 0, false)] // over it
    public void Looking_at_it_means_the_view_ray_meets_its_box(int x, int y, int z, bool on)
    {
        // The box: cells 10..14 on every axis but Z (-2..2), on a half-metre grid.
        var preview = new HandPreview(HandPhase.Ready, Box: new CellBox(10, 3, -2, 5, 5, 5), OfHand: true);
        var eye = new WorldPosition(0, 2.75, .25);
        var at = ShaperGrid.Default.CenterOf(new(x, y, z));
        var ray = new AimRay(eye, Vector3.Normalize(new((float)(at.X - eye.X), (float)(at.Y - eye.Y), (float)(at.Z - eye.Z))));
        Assert.Equal(on, preview.IsAimedAt(new(x, y, z), ray, ShaperGrid.Default));
        Assert.False(preview.IsAimedAt(new(x, y, z), new AimRay(eye, -ray.Direction), ShaperGrid.Default)); // behind the player
    }

    [Theory]
    [InlineData("ball")]
    [InlineData("prop")]
    public void A_press_from_before_the_preview_was_there_makes_nothing_however_late_the_game_hands_it_on(string kind) => Run(r =>
    {
        props = null;
        var tool = Take(r, kind);
        ClickAt(r, new(20, 6, 20));
        r.Ready(r.Transport.Sent[^1]);
        r.Now += 2_000;                    // the game hung for two seconds
        var late = new ShaperToolClick(new(20, 6, 20), false, KeyMods.None, false) { AgoMs = 1_900 };
        tool.Primary(late);
        Assert.Single(r.Transport.Sent);
        tool.Primary(late with { AgoMs = 0 });
        Assert.False(IsPreview(r.Transport.Sent[^1]));
    });

    [Fact]
    public void The_client_counts_a_click_from_when_the_button_went_down() => Run(r =>
    {
        props = null;
        Take(r, "ball");
        ClickAt(r, new(20, 6, 20));
        // The second half of a double click; then the game hangs, and the preview is there before the click is.
        (r.Hung, r.ClientNow) = ([], 10_000);
        r.Click();
        r.Now += 1_000;
        r.Ready(r.Transport.Sent[^1]);
        r.Now += 1_000;
        r.ClientNow += 2_000;
        var late = r.Hung!;
        r.Hung = null;
        foreach (var handed in late) handed();
        Assert.Single(r.Transport.Sent);
        r.Click();
        Assert.False(IsPreview(r.Transport.Sent[^1]));
    });

    [Fact]
    public void A_preview_behind_what_the_crosshair_meets_is_not_meant()
    {
        // The preview: cells 40..44. The crosshair meets a wall at 20, or nothing.
        var preview = new HandPreview(HandPhase.Ready, Box: new CellBox(40, 3, -2, 5, 5, 5), OfHand: true);
        var ray = new AimRay(new(0, 2.75, .25), Vector3.UnitX);
        Assert.False(preview.IsAimedAt(new(20, 5, 0), ray, ShaperGrid.Default));
        Assert.True(preview.IsAimedAt(new(20, 5, 0), ray, ShaperGrid.Default, inAir: true));
        Assert.True(preview.IsAimedAt(new(60, 5, 0), ray, ShaperGrid.Default)); // it stands before the wall
        Assert.True(preview.IsAimedAt(new(38, 5, 0), ray, ShaperGrid.Default)); // it stands on what is aimed at
    }

    [Fact]
    public void The_cells_beside_it_count_and_so_does_the_cell_it_was_set_down_at()
    {
        var preview = new HandPreview(HandPhase.Ready, Box: new CellBox(0, 10, 0, 4, 4, 4), OfHand: true) { SetDownAt = new(1, 2, 1) };
        Assert.True(preview.IsAimedAt(new(-1, 9, 4), null, ShaperGrid.Default));
        Assert.False(preview.IsAimedAt(new(-2, 9, 4), null, ShaperGrid.Default));
        Assert.False(preview.IsAimedAt(new(5, 9, 3), null, ShaperGrid.Default));
        Assert.True(preview.IsAimedAt(new(1, 2, 1), null, ShaperGrid.Default)); // lifted off it with Q + wheel
        Assert.False(default(HandPreview).IsAimedAt(default, null, ShaperGrid.Default));
    }

    [Fact]
    public void The_second_half_of_a_double_click_on_the_make_button_does_not_cancel_the_change() => Run(r =>
    {
        Assert.True(r.Panel.Choose("shapes", "shapes.sphere"));
        AimAt(r, new(20, 6, 20));
        r.Click();
        r.Ready(r.Transport.Sent[^1]);
        r.See();
        Assert.True(r.Panel.Apply());
        uint made = r.Transport.Sent[^1].Id;
        r.Now += 150;
        r.Panel.CancelClicked(); // Cancel took the button's place
        Assert.DoesNotContain(made, r.Transport.Canceled);
        r.Now += ShaperPanel.SeenMs;
        r.Panel.CancelClicked();
        Assert.Contains(made, r.Transport.Canceled);
    });
}
