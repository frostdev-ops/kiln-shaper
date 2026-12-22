using System.Reflection;
using Kiln;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Site;
using KilnShaper.Selections;
using KilnShaper.Tools;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>What the tool cards send and say: the marked area's height, the ground tools' reach, the sides, each tool's own numbers,
/// the footer's button and line, and undo at once.</summary>
public sealed class ToolCardTests
{
    internal sealed class Rig : IDisposable
    {
        public readonly PanelSessionTests.Session Session = new();
        public readonly List<string> Said = [];
        public readonly ShaperPanel Panel;
        public long Now = 1000;

        public Rig(SelectionWire? area = null, CellPos? corner = null, Func<ShaperFace?>? look = null)
        {
            Panel = new ShaperPanel(Session) { Clock = () => Now, Say = Said.Add, EscapeToast = _ => { }, UnixNow = () => 1_000_000, WedgeLook = look ?? (() => null) };
            Panel.SetMaterials([new(9, "Stone", "Blocks", new(77), default), new(12, "Sand", "Ground", new(78), default)]);
            Panel.SetGrid(.5, default);
            Panel.SetMaterial(9);
            Mark(area ?? Box(0, 10, 0, 6, 1, 4), corner);
        }

        public void Mark(SelectionWire? area, CellPos? corner = null)
        {
            Session.Selection = new(Session.Selection.Revision + 1, area, corner ?? (area is null ? null : new(area.Bounds.X, area.Bounds.Y, area.Bounds.Z)), null, 1);
            Session.Changed();
            Panel.Tick();
        }

        /// <summary>Waits out the preview's pause and gives the last request.</summary>
        public (uint Id, string Op, ShaperArgs Args, RequestFlags Flags, SelectionWire? Selection, long Seed) Rest()
        {
            Panel.Tick(); Now += 300; Panel.Tick(); Panel.Tick(); // a card's own request goes out with the next tick
            return Session.Sent[^1];
        }

        public IReadOnlyDictionary<string, string> Draft(string id) => Panel.DraftFor(Variant(id)).Parameters!;
        public string Button(int i = 0) => Panel.FooterLayout(440, 1, 1, new CardFooterTests.Font()).Buttons[i].Label;
        public FooterPart[] Parts => Panel.FooterLayout(440, 1, 1, new CardFooterTests.Font()).Parts;
        public void Click(FooterPart part)
        {
            var foot = Panel.FooterLayout(440, 1, 1, new CardFooterTests.Font());
            Panel.FooterClicked(foot, Array.IndexOf(foot.Parts, part));
        }
        public void Dispose() => Panel.Dispose();
    }

    internal static SelectionWire Box(int x, int y, int z, int sx, int sy, int sz) => new(SelectionShape.Cuboid, new(x, y, z, sx, sy, sz), 1, []);
    internal static JobVariant Variant(string id) => ShaperJobs.Ring.SelectMany(j => j.Variants).First(v => v.Id == id);

    // ---------------------------------------------------------------- Raise, Lower and Level reach past a flat area

    [Theory]
    [InlineData("raise", 3, 0, 2, 20)]    // 8 under it and 8 over the 3 it rises
    [InlineData("lower", 3, 0, -1, 20)]
    [InlineData("flatten", 0, 14, 2, 21)] // up to the level and as far again
    [InlineData("flatten", 0, 10, 2, 17)]
    public void The_ground_tools_reach_over_and_under_a_flat_area(string op, int cells, int level, int y, int high)
    {
        var sent = AreaReach.Of(op, Box(0, 10, 0, 6, 1, 4), cells, level, 0);
        Assert.Equal(new CellBox(0, y, 0, 6, high, 4), sent.Bounds);
        Assert.Equal(SelectionShape.Cuboid, sent.Shape);
    }

    [Fact]
    public void The_reach_grows_with_the_area_and_stays_inside_what_the_group_may_change()
    {
        var wide = Box(0, 10, 0, 60, 1, 20);
        Assert.Equal(1 + 3 + 2 * 30, AreaReach.Of("raise", wide, 3, 0, 0).Bounds.SizeY);
        Assert.Equal(1 + 3 + 2 * AreaReach.Most, AreaReach.Of("raise", Box(0, 10, 0, 900, 1, 20), 3, 0, 0).Bounds.SizeY);
        // 1,200 cells in a layer, 12,000 at most: 10 layers in all
        Assert.Equal(10, AreaReach.Of("raise", wide, 3, 0, 12_000).Bounds.SizeY);
        // no room for the change itself: the marked area as it is, and the server says why
        Assert.Equal(wide.Bounds, AreaReach.Of("raise", wide, 30, 0, 12_000).Bounds);
    }

    [Fact]
    public void Round_areas_keep_their_ground_and_a_curve_stays_as_it_is()
    {
        var ball = new SelectionWire(SelectionShape.Ellipsoid, new(0, 0, 0, 9, 9, 9), 1, []);
        Assert.Equal((SelectionShape.Cylinder, 9, 9), (AreaReach.Of("raise", ball, 2, 0, 0).Shape, AreaReach.Of("raise", ball, 2, 0, 0).Bounds.SizeX, AreaReach.Of("raise", ball, 2, 0, 0).Bounds.SizeZ));
        foreach (var shape in new[] { SelectionShape.Cylinder, SelectionShape.PolygonPrism })
            Assert.Equal(shape, AreaReach.Of("lower", ball with { Shape = shape }, 2, 0, 0).Shape);
        var curve = ball with { Shape = SelectionShape.Curve };
        Assert.Same(curve, AreaReach.Of("raise", curve, 2, 0, 0));
        Assert.Same(ball, AreaReach.Of("smooth", ball, 2, 0, 0)); // Smooth area works in what is marked
    }

    [Fact]
    public void Level_goes_to_the_first_corner_and_a_resize_does_not_move_it()
    {
        var was = new CellBox(0, 10, 0, 6, 5, 4);
        Assert.Equal(14, AreaReach.FirstCorner(null, null, Box(0, 10, 0, 6, 5, 4), 14, false)); // the first click was the higher corner
        Assert.Equal(14, AreaReach.FirstCorner(14, was, Box(0, 10, 0, 6, 9, 4), 10, true));      // made taller
        Assert.Equal(17, AreaReach.FirstCorner(14, was, Box(0, 13, 0, 6, 5, 4), 13, true));      // moved up by 3
        Assert.Equal(20, AreaReach.FirstCorner(14, was, Box(0, 20, 0, 6, 5, 4), 20, false));     // another area
        Assert.Null(AreaReach.FirstCorner(14, was, null, null, false));

        using var r = new Rig(Box(0, 10, 0, 6, 5, 4), new(0, 14, 0));
        var level = r.Draft("ground.area.flatten");
        Assert.Equal("14", level["y"]);
        Assert.False(level.ContainsKey(ShaperToolIds.Height)); // the row "Level" of the area isn't used any more
    }

    [Fact]
    public void Raise_area_previews_with_the_taller_area_and_makes_the_same()
    {
        using var r = new Rig();
        Assert.True(r.Panel.Choose("ground", "ground.area.raise"));
        var preview = r.Rest();
        Assert.Equal("raise", preview.Op);
        Assert.Equal(AreaReach.Of("raise", r.Session.Selection.Selection!, 1, 0, 4_000_000).Bounds, preview.Selection!.Bounds);
        r.Session.Answer(preview.Id, data: new ShaperArgs().Set("cells", 24)); r.Session.Surface(preview.Id, 1); r.Panel.Tick();
        Assert.True(r.Panel.Apply());
        Assert.Equal(preview.Selection, r.Session.Sent[^1].Selection);
    }

    // ---------------------------------------------------------------- the Height row

    [Theory]
    [InlineData("fill.set", "expand", "up")]
    [InlineData("fill.excavate", "expand", "down")] // Clear's row is Depth
    public void The_height_row_resizes_the_area_once_the_number_rests(string tool, string op, string face)
    {
        using var r = new Rig();
        Assert.True(r.Panel.Choose("fill", tool));
        r.Rest();
        int before = r.Session.Sent.Count;
        r.Panel.SetAreaHeight(3);
        r.Panel.SetAreaHeight(5);
        Assert.Equal(before, r.Session.Sent.Count); // not a request for every step of the slider
        var sent = r.Rest();
        Assert.Equal(before + 1, r.Session.Sent.Count);
        Assert.Equal((op, "4", face), (sent.Op, sent.Args.GetString("cells"), sent.Args.GetString("face")));
        r.Mark(Box(0, 10, 0, 6, 5, 4));
        Assert.Equal(tool == "fill.set" ? "set" : "excavate", r.Rest().Op); // and the preview is of the new area
    }

    [Fact]
    public void The_height_row_works_for_Copy_which_has_no_preview()
    {
        using var r = new Rig();
        Assert.True(r.Panel.OpenJob("copy"));
        r.Session.Sent.Clear();
        r.Panel.SetAreaHeight(4);
        Assert.Equal("expand", r.Rest().Op);
    }

    [Fact]
    public void Ground_tools_that_reach_and_the_path_have_no_height_row()
    {
        foreach (string id in new[] { "ground.area.raise", "ground.area.lower", "ground.area.flatten", "fill.path" })
            Assert.False(ShaperPanel.ShowsAreaHeight(Variant(id)), id);
        Assert.True(ShaperPanel.ShowsAreaHeight(Variant("fill.set")));
        Assert.True(ShaperPanel.GoesDown(Variant("fill.drain")));
    }

    // ---------------------------------------------------------------- sides

    [Fact]
    public void A_side_is_the_player_s_when_picked_and_the_world_s_from_then_on()
    {
        // the player looks north: their own side is south
        Assert.Equal(ShaperFace.North, SideChoice.Side("away", ShaperFace.South));
        Assert.Equal(ShaperFace.East, SideChoice.Side("right", ShaperFace.South));
        Assert.Equal(ShaperFace.West, SideChoice.Side("left", ShaperFace.South));
        // the player looks east
        Assert.Equal(ShaperFace.South, SideChoice.Side("right", ShaperFace.West));
        Assert.Equal(ShaperFace.West, SideChoice.Side("towards", ShaperFace.West));
        foreach (var toViewer in new[] { ShaperFace.North, ShaperFace.East, ShaperFace.South, ShaperFace.West })
        {
            Assert.Equal(6, SideChoice.Ids.Select(id => SideChoice.Side(id, toViewer)).Distinct().Count());
            foreach (string id in SideChoice.Ids) Assert.Equal(id, SideChoice.Id(SideChoice.Side(id, toViewer), toViewer));
        }
        // picked "right" looking north: east, which is "away" once they look east
        Assert.Equal("away", SideChoice.Id(ShaperFace.East, ShaperFace.West));
    }

    [Fact]
    public void Move_and_Repeat_send_the_picked_side_and_the_world_can_show_it()
    {
        using var r = new Rig();
        Assert.True(r.Panel.Choose("copy", "copy.stack"));
        r.Panel.PickSide("up");
        Assert.Equal(ShaperFace.Up, r.Panel.PickedSide);
        Assert.Equal("up", r.Draft("copy.stack")[ShaperToolIds.Direction]);
        Assert.Equal("up", r.Draft("copy.move")[ShaperToolIds.Direction]);
        Assert.False(r.Draft("fill.set").ContainsKey(ShaperToolIds.Direction));
        Assert.True(r.Panel.Choose("fill", "fill.set"));
        Assert.Null(r.Panel.PickedSide); // no arrow for a tool that goes nowhere
        // every side is for growing only
        Assert.True(r.Panel.OpenJob("area"));
        r.Panel.PickSide(SideChoice.All);
        Assert.Null(r.Panel.PickedSide);
        r.Panel.ResizeByCard("expand"); r.Panel.Tick();
        Assert.Equal(("expand", "all"), (r.Session.Sent[^1].Op, r.Session.Sent[^1].Args.GetString("face")));
        r.Panel.ResizeByCard("shift"); r.Panel.Tick();
        Assert.NotEqual("all", r.Session.Sent[^1].Args.GetString("face"));
        Assert.True(r.Panel.Choose("copy", "copy.move")); // Move has one side, whatever the Area card grows
        Assert.Equal(ShaperFace.Up, r.Panel.PickedSide);
    }

    // ---------------------------------------------------------------- drafts

    [Fact]
    public void The_arch_sends_its_depth_where_it_is_aimed_and_its_opening_everywhere()
    {
        using var r = new Rig();
        Assert.Equal("1", r.Draft("shapes.arch")[ShaperToolIds.Depth]); // as thick as it is
        Assert.Equal("1", r.Draft("shapes.arch")[ShaperToolIds.Open]); // it opens the wall it stands in
        r.Panel.SetArch(5, false);
        Assert.Equal(("5", "0"), (r.Draft("shapes.arch")[ShaperToolIds.Depth], r.Draft("shapes.arch")[ShaperToolIds.Open]));
        var fitted = r.Panel.DraftFor(Variant("shapes.arch") with { Kind = JobKind.Area }).Parameters!;
        Assert.Equal((false, "0"), (fitted.ContainsKey(ShaperToolIds.Depth), fitted[ShaperToolIds.Open]));
        Assert.False(r.Draft("shapes.sphere").ContainsKey(ShaperToolIds.Open));
    }

    [Fact]
    public void Raise_starts_with_the_ground_s_own_material_until_one_is_picked_for_it()
    {
        using var r = new Rig();
        foreach (string id in new[] { "ground.add", "ground.area.raise" })
        {
            Assert.False(r.Draft(id).ContainsKey(ShaperToolIds.Material), id);
            Assert.False(r.Draft(id).ContainsKey(ShaperToolIds.Pattern), id);
        }
        Assert.True(r.Panel.Choose("fill", "fill.set"));
        r.Panel.SetMaterial(12);                       // for Fill, not for Raise
        Assert.True(r.Panel.GroundsOwn);
        Assert.True(r.Panel.Choose("ground", "ground.add"));
        r.Panel.SetMaterial(12);
        Assert.False(r.Panel.GroundsOwn);
        Assert.Equal("12", r.Draft("ground.add")[ShaperToolIds.Material]);
    }

    [Fact]
    public void Remove_objects_takes_no_option_it_does_not_show()
    {
        using var r = new Rig();
        typeof(ShaperPanel).GetField("includeProtected", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(r.Panel, true);
        var remove = ShaperJobs.Ring.SelectMany(j => j.Variants).First(v => v.Op == ShaperJobs.RemoveObjects);
        Assert.False(ShaperPanel.HasMoreOptions(remove));
        var draft = r.Panel.DraftFor(remove);
        Assert.False(draft.IncludeProtected);
        Assert.Empty(draft.Parameters!);
        Assert.True(ShaperPanel.HasMoreOptions(Variant("fill.set")));
        Assert.True(r.Panel.DraftFor(Variant("fill.set")).IncludeProtected);
    }

    [Fact]
    public void The_row_the_next_middle_click_fills_names_the_button()
    {
        using var r = new Rig();
        Assert.Equal("Into", r.Panel.SwapCaption(from: false, next: false));
        Assert.Equal($"Into ({ShaperLocale.Get("hints.middle_button")})", r.Panel.SwapCaption(from: false, next: true));
        Assert.Equal($"Change ({ShaperLocale.Get("hints.middle_button")})", r.Panel.SwapCaption(from: true, next: true));
        Assert.DoesNotContain("MouseMiddle", r.Panel.SwapCaption(from: true, next: true));
    }

    [Fact]
    public void A_copy_fitted_to_the_ground_does_not_offer_protected_objects()
    {
        using var r = new Rig();
        Assert.True(r.Panel.Choose("copy", "copy.paste"));
        Assert.True(r.Panel.OffersProtected(Variant("copy.paste")));
        r.Panel.SetSiteFit(true);
        Assert.False(r.Panel.OffersProtected(Variant("copy.paste")));
        Assert.True(r.Panel.OffersProtected(Variant("fill.set")));
        // left on by another tool: its card doesn't show it, so it doesn't go with the copy either
        r.Panel.SetIncludeProtected(true);
        Assert.False(r.Panel.DraftFor(Variant("copy.paste")).IncludeProtected);
        Assert.True(r.Panel.DraftFor(Variant("fill.set")).IncludeProtected);
        r.Panel.SetSiteFit(false);
        Assert.True(r.Panel.DraftFor(Variant("copy.paste")).IncludeProtected);
    }

    [Fact]
    public void A_copy_fitted_to_the_ground_goes_without_the_options_its_card_no_longer_shows()
    {
        using var r = new Rig();
        Assert.True(r.Panel.Choose("copy", "copy.paste"));
        typeof(ShaperPanel).GetField("maskSurface", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(r.Panel, true);
        r.Panel.SetTemporaryOnce(true);
        Assert.Equal(2, r.Panel.OptionsOn(Variant("copy.paste")).Count);
        Assert.True(r.Panel.DraftFor(Variant("copy.paste")).Temporary);

        r.Panel.SetSiteFit(true); // the server refuses it as temporary, and takes no notice of what may change
        Assert.Equal(0, r.Panel.OptionsOn(Variant("copy.paste")).Count);
        Assert.False(r.Panel.DraftFor(Variant("copy.paste")).Temporary);
        Assert.Equal(2, r.Panel.OptionsOn(Variant("fill.set")).Count); // still on for the tools that have them
    }

    [Fact]
    public void Resetting_a_fitted_copy_is_offered_only_when_something_was_changed()
    {
        using var r = new Rig();
        r.Panel.SetSiteFit(true);
        Assert.True(r.Panel.SiteAtDefaults);
        r.Panel.SetSiteMaxDrop(3);
        Assert.False(r.Panel.SiteAtDefaults);
        r.Panel.ResetSiteFit();
        Assert.True(r.Panel.SiteAtDefaults);
        r.Panel.SetSiteReplaceBuildings(true);
        Assert.False(r.Panel.SiteAtDefaults);
    }

    [Fact]
    public void What_the_ground_needs_is_said_in_lines_of_their_own()
    {
        var sp = SitePreviewState.Parse(new ShaperArgs().Set(SiteArgs.ResultMode, 1).Set(SiteArgs.ResultOk, 1)
            .Set(SiteArgs.ResultFootprint, "14,7,8").Set(SiteArgs.ResultAddWrites, 784).Set(SiteArgs.ResultDeepest, 5), .5, default)!;
        Assert.Equal(["Size: 14 × 7 × 8 · 784 cells added · 0 cleared · 0 in supports", "Deepest support: 5 cells"], ShaperPanel.SiteWords(sp));
    }

    [Fact]
    public void What_a_copy_replaces_is_one_choice_of_three()
    {
        using var r = new Rig();
        Assert.True(r.Panel.Choose("copy", "copy.paste"));
        foreach (var (lands, merge, air) in new[] { (ShaperPanel.Landing.Touches, "0", "0"), (ShaperPanel.Landing.Box, "0", "1"), (ShaperPanel.Landing.Nothing, "1", "0") })
        {
            r.Panel.Lands = lands;
            Assert.Equal((merge, air), (r.Draft("copy.paste")[ShaperToolIds.Merge], r.Draft("copy.paste")[ShaperToolIds.Air]));
            Assert.Equal(lands, r.Panel.Lands);
        }
    }

    [Fact]
    public void Turning_the_copy_has_four_buttons_and_the_turns_the_server_knows()
    {
        using var r = new Rig();
        Assert.True(r.Panel.Choose("copy", "copy.paste"));
        string Turn(int how) { r.Panel.TurnCopy(how); r.Panel.Tick(); var s = r.Session.Sent[^1]; return s.Op + " " + (s.Args.Get("degrees") ?? s.Args.Get("axis")); }
        Assert.Equal(["rotate 270", "rotate 90", "flip ", "flip up-down"], Enumerable.Range(0, 4).Select(Turn));
    }

    // ---------------------------------------------------------------- each tool's own numbers

    [Fact]
    public void Each_tool_keeps_its_own_size_height_and_amount()
    {
        using var r = new Rig();
        Assert.True(r.Panel.Choose("shapes", "shapes.sphere"));
        r.Panel.SideNumber("size", 23);
        Assert.True(r.Panel.Choose("ground", "ground.add"));
        Assert.Equal("4", r.Draft("ground.add")[ShaperToolIds.Radius]); // not the Ball's 11
        r.Panel.SideNumber("size", 5);
        r.Panel.SideNumber("strength", 30);
        Assert.True(r.Panel.Choose("shapes", "shapes.sphere"));
        Assert.Equal(("11", "1"), (r.Draft("shapes.sphere")[ShaperToolIds.Radius], r.Draft("shapes.sphere")[ShaperToolIds.Strength]));
        Assert.True(r.Panel.Choose("ground", "ground.add"));
        Assert.Equal(("2", "0.3"), (r.Draft("ground.add")[ShaperToolIds.Radius], r.Draft("ground.add")[ShaperToolIds.Strength]));
    }

    [Fact]
    public void The_small_card_s_menu_marks_a_tool_the_player_cannot_use()
    {
        using var r = new Rig();
        var tools = ShaperJobs.ById("ground")!.Group("");
        Assert.Equal(tools.Select(v => v.Label), r.Panel.ToolMenuLabels(tools));
        Assert.Same(r.Panel.ToolMenuLabels(tools), r.Panel.ToolMenuLabels(ShaperJobs.ById("ground")!.Group(""))); // not made on every draw
        r.Session.Grant = r.Session.Grant with { Tabs = ShaperTabs.Shape };
        Assert.All(r.Panel.ToolMenuLabels(tools), l => Assert.EndsWith("(locked)", l));
    }

    // ---------------------------------------------------------------- the footer

    [Fact]
    public void Cards_that_make_nothing_go_back_to_the_world_and_the_others_name_what_they_do()
    {
        using var r = new Rig();
        foreach (string job in new[] { "area", "history" })
        {
            Assert.True(r.Panel.OpenJob(job));
            Assert.True(r.Panel.FooterToWorld(), job);
            Assert.StartsWith("Back to the world · ", r.Button());
        }
        Assert.True(r.Panel.Choose("ground", "ground.add")); // used out there
        Assert.True(r.Panel.FooterToWorld());
        Assert.EndsWith("away · Esc##footer.esc", r.Button(1)); // word first, then the key
        Assert.True(r.Panel.Choose("fill", "fill.set"));     // greyed until its preview is ready, never "Back to the world"
        Assert.False(r.Panel.FooterToWorld());
    }

    [Fact]
    public void The_way_back_to_the_world_stands_on_a_card_once()
    {
        using var r = new Rig();
        void Once(string card, bool footer, params FooterPart[] parts)
        {
            Assert.Equal(footer, r.Panel.HeaderToWorld(false) is null);
            Assert.Equal(footer, r.Button().Contains("World", StringComparison.OrdinalIgnoreCase)); // "World · G" where the row is short of room
            Assert.True(parts.SequenceEqual(r.Parts), $"{card}: {string.Join(", ", r.Parts)}");
        }
        Assert.True(r.Panel.OpenJob("area"));
        Once("area", true, FooterPart.First, FooterPart.Undo);
        Assert.True(r.Panel.OpenJob("history"));
        Once("history", true, FooterPart.First, FooterPart.Undo, FooterPart.Redo);
        Assert.True(r.Panel.Choose("ground", "ground.add")); // Esc puts the tool away first
        Once("a brush", true, FooterPart.First, FooterPart.Esc, FooterPart.Undo);
        Assert.True(r.Panel.Choose("fill", "fill.set"));
        Once("fill", false, FooterPart.First, FooterPart.Esc, FooterPart.Undo);
        Assert.Contains("Back to the world", r.Panel.HeaderToWorld(false));
        Assert.True(r.Panel.OpenJob("settings")); // it has no footer
        Assert.NotNull(r.Panel.HeaderToWorld(false));
    }

    [Fact]
    public void History_is_called_History_and_its_footer_undoes_and_redoes()
    {
        using var r = new Rig();
        Assert.True(r.Panel.OpenJob("history"));
        Assert.Equal(("Kiln Shaper", "History"), r.Panel.CardTitle());
        var (_, line) = ShaperPanel.SideToolOf(r.Panel.CurrentJob, r.Panel.CurrentVariant, null);
        Assert.Equal(ShaperLocale.Get("side_panel.pick_ground"), line);
        foreach (var (part, op) in new[] { (FooterPart.Undo, "undo"), (FooterPart.Redo, "redo") })
        {
            r.Click(part);
            Assert.Equal(op, r.Session.Sent[^1].Op);
            r.Session.AnswerAs(r.Session.Sent[^1].Id, op, 0, "Done."); r.Panel.Tick();
        }
        Assert.True(r.Panel.Choose("fill", "fill.walls"));
        Assert.Equal("Walls", r.Panel.CardTitle().Title);
    }

    [Fact]
    public void Undo_back_to_here_makes_what_it_showed_and_nothing_newer()
    {
        using var r = new Rig();
        Assert.True(r.Panel.OpenJob("history"));
        Assert.True(r.Panel.Stage(new("undo", false, Parameters: new Dictionary<string, string> { ["to"] = "7" })));
        r.Session.Answer(r.Panel.State.PreviewId, data: new ShaperArgs().Set("steps", 3).Set("cells", 40).Set("to", 7)); r.Panel.Tick();
        // the way back is what the first button does now, so nothing beside it undoes something else
        Assert.Equal([FooterPart.First, FooterPart.Esc], r.Parts);
        r.Click(FooterPart.First);
        var sent = r.Session.Sent[^1];
        Assert.Equal(("undo", "7", 3), (sent.Op, sent.Args.Get("to"), sent.Args.GetInt(Operations.HistoryStepOperation.ShownSteps)));
    }

    [Fact]
    public void Copy_copies_on_Enter_and_its_button_says_so()
    {
        using var r = new Rig();
        Assert.True(r.Panel.OpenJob("copy"));
        Assert.Equal("copy.copy", r.Panel.CurrentVariant?.Id);
        Assert.StartsWith("Copy it · ", r.Button());
        r.Session.Sent.Clear();
        r.Panel.Confirm();
        r.Panel.Tick();
        Assert.Equal("copy", Assert.Single(r.Session.Sent).Op);
        // without an area there is nothing to copy
        using var empty = new Rig();
        empty.Mark(null);
        Assert.True(empty.Panel.OpenJob("copy"));
        Assert.DoesNotContain("Copy it", empty.Button());
    }

    [Fact]
    public void The_line_says_the_count_once_and_what_the_player_should_know_before_Enter()
    {
        Assert.Equal("784 cells. Nothing is made yet.", ShaperPanel.ReadyLine(784, 0));
        Assert.Equal("1 cell and 2 objects. Nothing is made yet.", ShaperPanel.ReadyLine(1, 2));
        Assert.Null(ShaperPanel.ReadyLine(0, 0));
        Assert.Equal("", ShaperPanel.AfterFirstSentence("Fill would change 784 cells."));
        Assert.Equal(" 2 objects stand outside a base.", ShaperPanel.AfterFirstSentence("Fill would change 1.5 m. 2 objects stand outside a base."));

        using var r = new Rig();
        Assert.True(r.Panel.Choose("fill", "fill.walls"));
        var preview = r.Rest();
        r.Session.Answer(preview.Id, data: new ShaperArgs().Set("cells", 16)); r.Session.Surface(preview.Id, 1); r.Panel.Tick();
        Assert.Equal("16 cells. Nothing is made yet.", r.Panel.Message);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ko")]
    public void Two_notes_about_objects_in_one_answer_fit_the_footer(string lang)
    {
        string In(string key, params object[] args) => ShaperLocale.In(lang, key, args);
        string line = In("panel.footer.ready", In("panel.footer.ready_both", In("ops.kernel.counts.cells_other", 1_234_567), In("ops.objects.count_other", 123))) +
            " " + In("props.outside_base_other", In("ops.objects.count_other", 123)) + " " + In("props.unopened_other", 12);
        Assert.DoesNotContain("props.", line);
        foreach (float ts in new[] { 1f, 1.2f, 1.4f })
        {
            float area = CardFooterTests.CardAreaUnits(true, ts), room = PanelLayout.FooterRoom(area, 8, 1);
            var l = CardFooterLayout.Build(CardFooterTests.Input(CardFooterTests.NarrowCardUnits, 1, ts, line, room: room), new CardFooterTests.Font());
            Assert.True(l.FitsIn(PanelLayout.CardRooms(area, l, 8, 1, false).Footer), $"{lang} {ts}: {l.Lines} lines: {line}");
        }
    }

    // ---------------------------------------------------------------- undo

    [Fact]
    public void Undo_and_Redo_happen_at_once_and_say_so_while_a_change_runs()
    {
        using var r = new Rig();
        Assert.True(r.Panel.Choose("fill", "fill.walls"));
        Assert.True(r.Panel.StepHistory("undo"));
        var undo = r.Session.Sent[^1];
        Assert.Equal("undo", undo.Op);
        Assert.False(undo.Flags.HasFlag(RequestFlags.Preview));
        Assert.False(r.Panel.StepHistory("undo")); // the first is still at it
        Assert.Same(undo.Args, r.Session.Sent[^1].Args);
        Assert.Equal(ShaperLocale.Get("toasts.still_making", "Esc"), r.Panel.Message);
        r.Session.AnswerAs(undo.Id, "undo", 0, "Undone: Walls."); r.Panel.Tick();
        Assert.Equal("Undone: Walls.", r.Panel.Message);
        Assert.True(r.Panel.StepHistory("redo"));
        Assert.Equal("redo", r.Session.Sent[^1].Op);
    }

    [Fact]
    public void An_undo_brings_back_the_preview_it_put_aside()
    {
        using var r = new Rig();
        Assert.True(r.Panel.Choose("fill", "fill.walls"));
        var preview = r.Rest();
        r.Session.Answer(preview.Id, data: new ShaperArgs().Set("cells", 16)); r.Session.Surface(preview.Id, 1); r.Panel.Tick();
        Assert.True(r.Panel.StepHistory("undo"));
        Assert.False(r.Panel.HasPreview); // it showed the world as it was before
        r.Session.AnswerAs(r.Session.Sent[^1].Id, "undo", 0, "Undone: Fill."); r.Panel.Tick();
        var again = r.Rest();
        Assert.Equal("walls", again.Op);
        Assert.True(again.Flags.HasFlag(RequestFlags.Preview));
        // without one on screen nothing is previewed
        r.Panel.Back(); r.Panel.Tick();
        Assert.True(r.Panel.StepHistory("undo"));
        r.Session.AnswerAs(r.Session.Sent[^1].Id, "undo", 0, "Undone: Fill."); r.Panel.Tick();
        Assert.NotEqual("walls", r.Rest().Op);
    }

    [Fact]
    public void Enter_and_a_click_say_that_the_last_change_still_runs()
    {
        using var r = new Rig();
        Assert.True(r.Panel.Choose("fill", "fill.walls"));
        var preview = r.Rest();
        r.Session.Answer(preview.Id, data: new ShaperArgs().Set("cells", 16)); r.Session.Surface(preview.Id, 1); r.Panel.Tick();
        Assert.True(r.Panel.Apply());
        int sent = r.Session.Sent.Count;
        Assert.False(r.Panel.Apply());
        Assert.Equal(sent, r.Session.Sent.Count);
        Assert.Equal(ShaperLocale.Get("toasts.still_making", "Esc"), r.Panel.Message);
    }

    [Theory]
    [InlineData(-1, null)]
    [InlineData(0, "just now")]
    [InlineData(59, "59 min ago")]
    [InlineData(60, "1 h ago")]
    [InlineData(47 * 60 + 59, "47 h ago")]
    [InlineData(48 * 60, "2 days ago")]
    public void History_says_how_long_ago(long minutes, string? words) => Assert.Equal(words, ShaperPanel.Ago(minutes));

    // ---------------------------------------------------------------- the area's outline, and the path's limit

    [Fact]
    public void The_area_s_outline_stays_while_its_own_card_is_open()
    {
        using var r = new Rig();
        Assert.False(r.Panel.CoversArea);
        Assert.True(r.Panel.OpenJob("area"));
        Assert.True(r.Panel.IsOpen);
        Assert.False(r.Panel.CoversArea);
        Assert.True(r.Panel.Choose("fill", "fill.set"));
        Assert.True(r.Panel.CoversArea);
    }

    [Fact]
    public void The_area_and_its_arrow_show_behind_the_card_of_a_tool_that_goes_to_one_side()
    {
        using var r = new Rig();
        r.Panel.ModeChanged(true);
        r.Panel.SetWedge("east", 0);
        r.Panel.FitMarkedArea(true);
        foreach (var (job, tool, side) in new[] { ("copy", "copy.move", ShaperFace.Up), ("copy", "copy.stack", ShaperFace.Up), ("shapes", "shapes.wedge", ShaperFace.East) })
        {
            Assert.True(r.Panel.OpenJob(job));
            r.Panel.PickTile(Variant(tool));
            r.Panel.PickSide("up");
            r.Panel.Tick();
            Assert.True(r.Panel.IsOpen);
            Assert.False(r.Panel.CoversArea);
            Assert.Equal(side, r.Panel.PickedSide);
        }
        r.Panel.FitMarkedArea(false);              // an aimed ramp is its own ghost, wherever the area is
        Assert.Null(r.Panel.PickedSide);
        r.Panel.PickTile(Variant("shapes.sphere"));
        r.Panel.Tick();
        Assert.True(r.Panel.CoversArea);
        Assert.True(r.Panel.OpenJob("copy"));
        r.Panel.PickTile(Variant("copy.move"));
        r.Mark(null);                              // nothing marked: nothing to point from
        Assert.True(r.Panel.CoversArea);
    }

    [Fact]
    public void A_ramp_s_arrow_stays_on_the_side_its_preview_has()
    {
        var looks = ShaperFace.South;
        using var r = new Rig(look: () => looks);
        r.Panel.FitMarkedArea(true);
        Assert.True(r.Panel.OpenJob("shapes"));
        r.Panel.PickTile(Variant("shapes.wedge"));
        var shown = r.Rest();
        Assert.Equal(("wedge", "south"), (shown.Op, shown.Args.GetString(ShaperToolIds.Facing)));
        looks = ShaperFace.West;                   // the player turns to see it from the side
        Assert.Equal(ShaperFace.South, r.Panel.PickedSide);
    }

    [Fact]
    public void The_path_card_reckons_the_longest_path_as_the_server_does()
    {
        using var r = new Rig();
        Assert.Null(new Rig { Session = { Grant = r.Session.Grant with { MaxCells = 0 } } }.Panel.PathLimit(null)); // no limit
        r.Session.Grant = r.Session.Grant with { MaxCells = 10_000 };
        double most = r.Panel.PathLimit(null)!.Value;
        Assert.InRange(most, 100, 10_000);
        r.Session.Grant = r.Session.Grant with { MaxCells = 20_000 };
        Assert.True(r.Panel.PathLimit(null) > 1.9 * most);
    }

    [Fact]
    public void Another_world_forgets_where_the_copy_was_taken()
    {
        using var r = new Rig();
        Assert.True(r.Panel.OpenJob("copy"));
        r.Panel.Confirm(); r.Panel.Tick();
        r.Session.AnswerAs(r.Session.Sent[^1].Id, "copy", 0, "Copied."); r.Panel.Tick();
        Assert.Equal(new CellPos(0, 10, 0), r.Panel.CopiedAt);
        r.Session.Connected = false; r.Session.GrantChange(); r.Panel.Tick();
        Assert.Null(r.Panel.CopiedAt);
    }
}
