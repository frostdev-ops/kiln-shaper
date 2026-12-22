using Kiln;
using KilnShaper.Panel;
using KilnShaper.PlanView;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>ui-feel: the card's and the picker's control states, the status chip's choice, the openings and Plan View's way
/// in from the card. Pure logic only: what ImGui draws needs the game.</summary>
public sealed class PanelFeelTests
{
    [Fact] public void Hover_eases_in_and_lifts_and_a_press_insets_instead()
    {
        var feel = new PanelFeel();
        var s = feel.Track("##tile.a", 1000, hovered: false, pressed: false, selected: false, disabled: false, clicked: false);
        Assert.Equal(0, s.Lift(1000));
        feel.Track("##tile.a", 1000, true, false, false, false, false);
        float half = s.Hover.At(1000 + FeelLook.HoverMs / 2);
        Assert.InRange(half, .01f, .99f);
        Assert.Equal(1, s.Hover.At(1000 + FeelLook.HoverMs), 3);
        Assert.Equal(FeelLook.LiftUnits, s.Lift(1000 + FeelLook.HoverMs), 3);
        Assert.Equal(0, s.Inset(1000 + FeelLook.HoverMs), 3);

        long t = 2000;
        feel.Track("##tile.a", t, true, true, false, false, false);
        Assert.Equal(FeelLook.PressInset, s.Inset(t + FeelLook.PressMs), 3);
        Assert.Equal(0, s.Lift(t + FeelLook.PressMs), 3);                     // pressed: down, not up
    }

    [Fact] public void A_click_records_where_it_landed_and_its_ripple_fades_out()
    {
        var feel = new PanelFeel();
        var s = feel.Track("##slot", 500, true, true, false, false, clicked: true, clickX: .25f, clickY: 2f);
        Assert.Equal(500, s.ClickAt);
        Assert.Equal(.25f, s.ClickX);
        Assert.Equal(1f, s.ClickY);                                          // clamped into the control
        var (grow, alpha) = s.Ripple(500 + FeelLook.RippleMs / 2);
        Assert.InRange(grow, .1f, 1f);
        Assert.InRange(alpha, .01f, FeelLook.RippleAlpha);
        Assert.Equal(0, s.Ripple(500 + FeelLook.RippleMs).Alpha);
        Assert.Equal(0, s.Ripple(499).Alpha);
    }

    [Fact] public void Becoming_selected_pops_and_grows_its_gold_bar_but_one_already_selected_does_not()
    {
        var feel = new PanelFeel();
        var already = feel.Track("##tile.first", 100, false, false, selected: true, false, false);
        Assert.Equal(1, already.Bar(100));
        Assert.Equal(1, already.Pop(100));

        var s = feel.Track("##tile.b", 100, false, false, false, false, false);
        Assert.Equal(0, s.Bar(100));
        feel.Track("##tile.b", 1000, true, false, selected: true, false, clicked: true);
        Assert.Equal(1000, s.SelectedAt);
        Assert.Equal(FeelLook.PopFrom, s.Pop(1000), 3);
        float peak = 0;
        for (long t = 1000; t < 1000 + FeelLook.PopMs; t += 10) peak = Math.Max(peak, s.Pop(t));
        Assert.True(peak > 1, "the pop overshoots before it settles");
        Assert.Equal(1, s.Pop(1000 + FeelLook.PopMs));
        Assert.Equal(0, s.Bar(1000), 3);
        Assert.Equal(1, s.Bar(1000 + FeelLook.SelectMs), 3);

        feel.Track("##tile.b", 2000, false, false, false, false, false);    // deselected: the bar fades out
        Assert.Equal(0, s.Bar(2000 + FeelLook.SelectMs), 3);
        feel.Track("##tile.b", 3000, false, false, true, false, false);     // selected again: a new pop
        Assert.Equal(3000, s.SelectedAt);
    }

    [Fact] public void Disabled_eases_and_a_disabled_press_never_shows_pressed()
    {
        var feel = new PanelFeel();
        var s = feel.Track("##tile.locked", 100, false, false, false, disabled: true, false);
        Assert.Equal(1, s.Disabled.At(100));
        feel.Track("##tile.locked", 200, true, true, false, true, false);
        Assert.Equal(0, s.Press.At(200 + FeelLook.PressMs));
        feel.Track("##tile.locked", 300, false, false, false, false, false);
        Assert.Equal(0, s.Disabled.At(300 + FeelLook.HoverMs), 3);
    }

    [Fact] public void Controls_not_drawn_for_a_while_are_forgotten()
    {
        var feel = new PanelFeel();
        feel.Track("##old", 1000, false, false, false, false, false);
        feel.Track("##kept", 1000, false, false, false, false, false);
        feel.Get("##kept", 1000 + FeelLook.ForgetMs);
        feel.Sweep(1000 + FeelLook.ForgetMs + FeelLook.SweepEveryMs + 1);
        Assert.False(feel.Knows("##old"));
        Assert.True(feel.Knows("##kept"));
        Assert.Equal(1, feel.Count);
    }

    [Fact] public void A_choice_groups_underline_slides_to_the_new_choice_and_snaps_when_the_group_was_away()
    {
        var feel = new PanelFeel();
        Assert.Equal((0f, 50f, 10f), feel.Underline("direction", "Down##direction.down", false, 0, 50, 10, 1000)); // new: snaps
        Assert.Equal(0, feel.Underline("direction", "Up##direction.up", true, 100, 150, 10, 1010).X0, 2);           // starts where it was
        var mid = feel.Underline("direction", "Up##direction.up", false, 100, 150, 10, 1010 + FeelLook.UnderlineMs / 2);
        Assert.True(mid.X0 < 100 && mid.X0 > 0, "slides from the last choice");
        var end = feel.Underline("direction", "Up##direction.up", false, 100, 150, 10, 1010 + FeelLook.UnderlineMs);
        Assert.Equal(100, end.X0, 2);
        var back = feel.Underline("direction", "Down##direction.down", false, 0, 50, 10, 1010 + FeelLook.UnderlineMs + FeelLook.UnderlineForgetMs + 1);
        Assert.Equal((0f, 50f, 10f), back);                                                // the group was away: snaps
    }

    [Fact] public void Two_buttons_of_one_group_selected_together_each_keep_a_still_underline()
    {
        // A curve's Round (a choice) and Loop (a toggle beside it) are both "curve": the line must not jump between them.
        var feel = new PanelFeel();
        const string round = "Round##curve.round", loop = "Loop##curve.loop", flat = "Flat##curve.flat";
        for (long t = 1000; t <= 1100; t += 16)
        {
            Assert.Equal((0f, 50f, 10f), feel.Underline("curve", round, false, 0, 50, 10, t));
            Assert.Equal((200f, 250f, 10f), feel.Underline("curve", loop, false, 200, 250, 10, t));
        }
        // Flat is chosen: the group's line slides from Round to Flat; Loop's stays put.
        var start = feel.Underline("curve", flat, true, 100, 150, 10, 1120);
        Assert.Equal(0, start.X0, 2);
        Assert.Equal((200f, 250f, 10f), feel.Underline("curve", loop, false, 200, 250, 10, 1120));
        Assert.Equal(100, feel.Underline("curve", flat, false, 100, 150, 10, 1120 + FeelLook.UnderlineMs).X0, 2);
    }

    [Fact] public void A_buttons_group_is_worked_out_once()
    {
        var feel = new PanelFeel();
        string label = string.Concat("Walls", "##direction.up");
        Assert.Same(feel.GroupFor(label), feel.GroupFor(string.Concat("Walls", "##direction.up")));
        Assert.Equal("direction", feel.GroupFor(label));
    }

    [Theory]
    [InlineData("Walls##direction.up", "direction")]
    [InlineData("Kept##kept", "kept")]
    [InlineData("##settings.pages.2", "settings.pages")]
    [InlineData("Plain", "Plain")]
    public void A_buttons_group_is_its_id_without_the_last_part(string label, string group) => Assert.Equal(group, PanelFeel.GroupOf(label));

    [Fact] public void The_status_chip_says_the_most_important_thing()
    {
        Assert.Equal(PanelStatusKind.Applying, PanelStatus.Choose(true, true, true, false, true, 0, 0, 0, 0));
        Assert.Equal(PanelStatusKind.Building, PanelStatus.Choose(false, true, false, false, true, 0, 0, 0, 0));
        Assert.Equal(PanelStatusKind.Ready, PanelStatus.Choose(false, false, true, false, true, 0, 0, 0, 0));
        Assert.Equal(PanelStatusKind.Needs, PanelStatus.Choose(false, false, true, blocked: true, true, 0, 0, 0, 0));
        Assert.Equal(PanelStatusKind.Needs, PanelStatus.Choose(false, false, false, false, lineReady: false, 0, 0, 0, 0));
        Assert.Equal(PanelStatusKind.None, PanelStatus.Choose(false, false, false, false, true, 0, 0, 0, 0));
        // done and turned down stay a moment, the newest wins, a newer preview ends them
        Assert.Equal(PanelStatusKind.Done, PanelStatus.Choose(false, false, false, false, false, 1500, appliedAt: 1000, refusedAt: 0, buildingAt: 900));
        Assert.Equal(PanelStatusKind.Refused, PanelStatus.Choose(false, false, false, false, true, 1500, 900, 1000, 800));
        Assert.Equal(PanelStatusKind.Needs, PanelStatus.Choose(false, false, false, false, false, 1000 + FeelLook.StatusFlashMs, 1000, 0, 0));
        Assert.Equal(PanelStatusKind.None, PanelStatus.Choose(false, false, false, false, true, 1500, 1000, 0, buildingAt: 1200));
    }

    [Fact] public void A_refusal_shakes_then_stops_and_an_opening_eases_to_one()
    {
        Assert.Equal(0, PanelStatus.Shake(999, 1000));
        float most = 0;
        for (long t = 1000; t < 1000 + FeelLook.ShakeMs; t += 5) most = Math.Max(most, Math.Abs(PanelStatus.Shake(t, 1000)));
        Assert.InRange(most, 1, FeelLook.ShakeUnits);
        Assert.Equal(0, PanelStatus.Shake(1000 + FeelLook.ShakeMs, 1000));
        Assert.Equal(0, PanelStatus.Entered(1000, 1000, 200));
        Assert.InRange(PanelStatus.Entered(1100, 1000, 200), .1f, .99f);
        Assert.Equal(1, PanelStatus.Entered(1200, 1000, 200));
        Assert.Equal(1, PanelStatus.Entered(5, 0, 200));
    }

    [Fact] public void A_window_opens_on_its_first_draw_after_a_gap()
    {
        var opening = new FeelOpening();
        Assert.True(opening.Drawn(1000));
        Assert.False(opening.Drawn(1016));
        Assert.False(opening.Drawn(1016 + FeelLook.ReopenGapMs));
        Assert.True(opening.Drawn(1016 + 2 * FeelLook.ReopenGapMs + 1));
        Assert.Equal(1016 + 2 * FeelLook.ReopenGapMs + 1, opening.OpenedAt);
    }

    [Fact] public void The_panels_status_follows_the_preview_and_its_answers()
    {
        var session = new PanelSessionTests.Session(); long now = 1000;
        using var p = new ShaperPanel(session) { Clock = () => now };
        p.SetGrid(.5, default);
        Assert.Equal(PanelStatusKind.Needs, p.Status());                      // no tool yet
        Assert.True(p.Stage(new("set", true, 42)));
        Assert.Equal(PanelStatusKind.Building, p.Status());
        var preview = Assert.Single(session.Sent);
        session.Answer(preview.Id); p.Tick();
        Assert.Equal(PanelStatusKind.Ready, p.Status());
        Assert.True(p.Apply());
        Assert.Equal(PanelStatusKind.Applying, p.Status());
        now += 100;
        session.Answer(session.Sent[^1].Id); p.Tick();
        Assert.Equal(PanelStatusKind.Done, p.Status());
        now += FeelLook.StatusFlashMs;
        Assert.Equal(PanelStatusKind.Needs, p.Status());

        Assert.True(p.Stage(new("set", true, 43)));
        now += 10;
        session.Refuse(session.Sent[^1].Id); p.Tick();
        Assert.Equal(PanelStatusKind.Refused, p.Status());
    }

    [Fact] public void Make_change_says_why_it_waits()
    {
        var session = new PanelSessionTests.Session();
        using var p = new ShaperPanel(session) { Clock = () => 1000 };
        p.SetGrid(.5, default);
        Assert.False(string.IsNullOrWhiteSpace(p.ApplyWhy()));
        Assert.True(p.Stage(new("set", true, 42)));
        Assert.Equal(ShaperLocale.Get("panel.feel.why.building"), p.ApplyWhy());
    }

    [Fact] public void Every_tool_says_what_it_does_in_a_sentence_in_both_languages()
    {
        foreach (var j in ShaperJobs.Ring.Concat(ShaperJobs.Pills))
        {
            Assert.False(string.IsNullOrWhiteSpace(ShaperPanel.About(j, null)), j.Id);
            if (j.Id == "history") continue; // its card is about the list, not about one of its buttons
            foreach (var v in j.Variants)
            {
                string about = ShaperPanel.About(j, v);
                Assert.DoesNotContain("panel.card", about);
                Assert.NotEqual(v.Label, about);
                if (ShaperPanel.AreaTileShape(v) is not null) continue; // its clicks (AreaGuide)
                string key = "panel.card.about." + v.Id;
                Assert.Equal(ShaperLocale.In("en", key), about);
                Assert.EndsWith(".", about);
                Assert.True(ShaperLocale.In("ko", key) is { } ko && ko.EndsWith("다.", StringComparison.Ordinal) && ko != about, key);
            }
        }
    }

    [Fact] public void The_card_finds_the_running_Plan_View_and_forgets_it_once_it_stops()
    {
        var session = new PanelSessionTests.Session();
        Assert.Null(PlanViewClientFeature.For(session));
        var feature = new PlanViewClientFeature(session, () => true, new NoCamera(), new NoEnvironment(), postToClient: a => a());
        feature.Register();
        Assert.Same(feature, PlanViewClientFeature.For(session));
        feature.Dispose();
        Assert.Null(PlanViewClientFeature.For(session));
    }

    private sealed class NoCamera : IPlanCameraBackend
    {
        public CameraCapability LocalCapabilities() => default;
        public Task<CameraResult> SetLocal(CameraOverride request) => throw new NotSupportedException();
        public Task<CameraResult> Update(CameraLease lease, CameraOverride replacement, CameraUpdateTiming timing) => throw new NotSupportedException();
        public Task<CameraResult> End(CameraLease lease) => throw new NotSupportedException();
        public CameraVisualResult GetVisual() => new(false, "no camera in tests", CameraReason.NoCameraFrame, null);
        public event Action<CameraChange>? Changed { add { } remove { } }
    }

    private sealed class NoEnvironment : IPlanEnvironment
    {
        public PlanEnvironmentSnapshot Read() => default;
    }
}
