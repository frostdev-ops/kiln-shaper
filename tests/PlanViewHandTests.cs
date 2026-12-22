using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Core.Clipboard;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.PlanView;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Plan View in the hand on a real connection: replies come some ticks late, the pointer keeps moving, keys are held
/// across alt-tab, the ground changes under a resting pointer.</summary>
public sealed partial class PlanViewTests
{
    private const int TickMs = 17;

    /// <summary>One frame and one client tick with the pointer at <paramref name="at"/>, as the live client runs them: the window's
    /// pointer, the target read into the session, the tick, then the replies that are <paramref name="lag"/> ticks old.</summary>
    private static ShaperTarget? LiveStep(PlanTestRig rig, Vector2 at, int lag, bool left = false, bool right = false)
    {
        rig.Now += TickMs;
        rig.Feature.ProcessPointer(at, left, right, false, KeyMods.None, 1920, 1080, 1f);
        rig.Session.LastTarget = rig.Feature.Read(new ShaperTargetFrame(Grid, rig.Env.State.PlayCamera, 8, false, true, 1920, 1080));
        rig.Feature.Tick();
        rig.Session.DeliverAfter(lag);
        return rig.Session.LastTarget;
    }

    private static PlanTestRig LaggyRig(bool admin = true)
    {
        var rig = new PlanTestRig(admin);
        rig.FillFloor(-60, 60, -60, 60);
        Assert.True(rig.Feature.Enter());
        var pose = CameraPose.LookAt(new WorldPosition(0, 22, -10), new WorldPosition(0, 0.5, 0), Vector3.UnitY);
        rig.Camera.SetVisualFromPose(pose, 60f, 16f / 9f, 0.1f, 500f, frame: 10, sessionGen: 1);
        rig.Session.DeferReplies = true;
        return rig;
    }

    private static Vector2 PixelOf(PlanTestRig rig, CellPos cell) => rig.Camera.Visual.Snapshot!.Project(
        new WorldPosition(cell.X * 0.5 + 0.25, 0.5, cell.Z * 0.5 + 0.25), Vector2.Zero, new Vector2(1920, 1080)).Pixel!.Value;

    /// <summary>Records what a press brought and what the session's target was at that moment (corners read the latter).</summary>
    private sealed class HandSink : IPlanActionSink
    {
        public required LiveServerSession Session { get; init; }
        public List<string> Said { get; } = [];
        public List<(string What, CellPos? Cell, CellPos? Seen)> Did { get; } = [];
        public bool PanelOpen => false;
        public bool HasPendingEscapeLayer => false;
        public bool DrivesOwnHeldRepeat => true;
        public IShaperTool? ArmedTool => null;
        public string ModeKeyLabel => "T";
        private void Note(string what, CellPos? cell) => Did.Add((what, cell, Session.LastTarget is { IsAvailable: true } t ? t.Cell : null));
        public void PrimaryPress(ShaperToolClick? click, KeyMods mods, bool isBrushOverheadSafe) => Note("left", click?.Cell);
        public void PrimaryRepeat(ShaperToolClick? click) { }
        public void PrimaryRelease() => Did.Add(("left up", null, null));
        public void SecondaryPress(ShaperToolClick? click, KeyMods mods) => Note("right", click?.Cell);
        public void SampleKeyDown(bool repeat) => Note("sample", null);
        public void SampleKeyUp() => Did.Add(("sample up", null, null));
        public bool HandleShortcut(string actionId, KeyMods mods) => false;
        public bool HandleToolWheel(int delta, KeyMods mods, bool heightHeld) => false;
        public void ExitShaperMode() { }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(8)]
    public void The_target_follows_a_moving_pointer_at_any_ping_with_one_pick_at_a_time(int lag)
    {
        using var rig = LaggyRig();
        var at = new Vector2(700, 500);
        for (int i = 0; i < 12; i++) LiveStep(rig, at, lag);
        rig.Session.MostWaiting = 0;
        int Picks() => rig.Session.Sent.Count(r => r.Op == PlanPickKeys.PickOp);
        int sent = Picks(), seen = 0;
        double furthest = 0;
        for (int i = 0; i < 120; i++)
        {
            at.X += 4;
            if (LiveStep(rig, at, lag, left: true) is not { IsAvailable: true } t) continue;
            seen++;
            furthest = Math.Max(furthest, Vector2.Distance(PixelOf(rig, t.Cell), at));
        }
        Assert.Equal(120, seen);
        Assert.True(rig.Session.MostWaiting <= 1, $"{rig.Session.MostWaiting} picks waited at once");
        Assert.True(Picks() - sent <= 120 / Math.Max(1, lag) + 2, $"{Picks() - sent} picks sent");
        // never further behind than the pointer moves in two round trips (the pick under way, then the newest), plus a cell
        Assert.True(furthest <= 4 * (2 * lag + 3) + 40, $"the target trailed {furthest:0} px behind the pointer");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(8)]
    public void A_click_on_the_move_lands_on_the_cell_that_was_clicked(int lag)
    {
        using var rig = LaggyRig();
        var sink = new HandSink { Session = rig.Session };
        PlanViewClientBridge.Attach(rig.Session, sink);
        try
        {
            CellPos first = new(-6, 0, 3), second = new(5, 0, -2);
            Vector2 a = PixelOf(rig, first), b = PixelOf(rig, second);
            for (int i = 0; i < 6; i++) LiveStep(rig, a - new Vector2(60 - i * 8, 0), lag);
            LiveStep(rig, a, lag, left: true);                          // click A while sweeping
            LiveStep(rig, a + new Vector2(9, 0), lag);
            LiveStep(rig, Vector2.Lerp(a, b, 0.5f), lag);
            LiveStep(rig, b, lag, right: true);                         // then at once right click B
            for (int i = 1; i < 40; i++) LiveStep(rig, b + new Vector2(i * 5, 0), lag);

            Assert.Equal(["left", "left up", "right"], sink.Did.Select(d => d.What));
            Assert.Equal((first, first), (sink.Did[0].Cell, sink.Did[0].Seen));
            Assert.Equal((second, second), (sink.Did[2].Cell, sink.Did[2].Seen));
        }
        finally { PlanViewClientBridge.Detach(rig.Session); }
    }

    [Fact]
    public void A_click_whose_answer_never_comes_says_so_and_the_next_one_works()
    {
        using var rig = LaggyRig();
        var sink = new HandSink { Session = rig.Session };
        PlanViewClientBridge.Attach(rig.Session, sink);
        try
        {
            var at = PixelOf(rig, new CellPos(2, 0, 2));
            LiveStep(rig, at, 100_000);                                  // a button down while Plan View opens doesn't count
            LiveStep(rig, at, 100_000, left: true);
            for (int i = 0; i < 400; i++) LiveStep(rig, at, 100_000);    // the reply is lost
            Assert.Equal(("left", null, null), sink.Did[0]);
            Assert.Equal("left up", sink.Did[1].What);

            rig.Session.FlushDeferred();
            sink.Did.Clear();
            for (int i = 0; i < 250; i++) LiveStep(rig, at, 2);
            at = PixelOf(rig, new CellPos(2, 0, 2));                     // the camera's hold was renewed: Plan View's own pose now
            LiveStep(rig, at, 2);
            LiveStep(rig, at, 2, left: true);
            LiveStep(rig, at, 2);
            LiveStep(rig, at, 2);
            Assert.Equal(("left", new CellPos(2, 0, 2)), (sink.Did[0].What, sink.Did[0].Cell));
        }
        finally { PlanViewClientBridge.Detach(rig.Session); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Leaving_Plan_View_drops_a_click_that_still_waits(bool leaves)
    {
        using var rig = LaggyRig();
        var sink = new HandSink { Session = rig.Session };
        PlanViewClientBridge.Attach(rig.Session, sink);
        try
        {
            LiveStep(rig, new Vector2(900, 500), 5);
            LiveStep(rig, PixelOf(rig, new CellPos(2, 0, 2)), 5, left: true);
            if (!leaves)
            {
                for (int i = 0; i < 30; i++) LiveStep(rig, new Vector2(900, 500), 5);
                Assert.Equal(new CellPos(2, 0, 2), Assert.Single(sink.Did, d => d.What == "left").Cell);
                return;
            }
            rig.Env.State = rig.Env.State with { Screen = ScreenKind.PauseMenu };
            for (int i = 0; i < 10; i++) LiveStep(rig, new Vector2(900, 500), 5);
            rig.Env.State = rig.Env.State with { Screen = ScreenKind.InGame };
            for (int i = 0; i < 20; i++) LiveStep(rig, new Vector2(900, 500), 5);
            Assert.DoesNotContain(sink.Did, d => d.What == "left");
        }
        finally { PlanViewClientBridge.Detach(rig.Session); }
    }

    [Fact]
    public void Alt_tab_with_a_key_held_lets_go_of_it_and_Plan_View_goes_on()
    {
        using var rig = new PlanTestRig();
        rig.FillFloor(-20, 20, -20, 20);
        Assert.True(rig.Feature.Enter());
        Assert.True(rig.Feature.OnKeyInput(new KeyPress(0x57, 0, KeyMods.None, true, false, false, true)));
        rig.Advance(50);
        // The window loses the keyboard while W is down: Kiln ends the press, and no "focus is back" ever comes.
        rig.Feature.OnKeyInput(new KeyPress(0x57, 0, KeyMods.None, false, false, false, true) { Owned = true, Ended = KeyOwnEnd.Focus });
        rig.Advance(50);
        var focus = rig.Rig.Focus;
        rig.Advance(200);
        Assert.Equal(focus, rig.Rig.Focus);
        Assert.True(rig.Feature.Enabled);
        Assert.False(rig.Feature.Suspended);
        Assert.True(rig.Feature.HasCameraLease);
        Assert.True(rig.StepPick(new Vector2(960, 540))!.IsAvailable);
    }

    [Fact]
    public void A_resting_pointer_asks_again_when_the_ground_was_not_ready()
    {
        using var rig = LaggyRig();
        var at = PixelOf(rig, new CellPos(2, 0, 2));
        rig.World.RaysKnown = false;
        for (int i = 0; i < 10; i++) LiveStep(rig, at, 2);
        Assert.Equal(PlanBlockReason.TerrainUnloaded, rig.Feature.CurrentPlanTarget.Block);
        rig.World.RaysKnown = true;
        for (int i = 0; i < 40; i++) LiveStep(rig, at, 2);
        Assert.Equal(new CellPos(2, 0, 2), rig.Feature.CurrentPlanTarget.Cell);
        Assert.True(rig.Feature.CurrentPlanTarget.HasWorldTarget);
    }

    [Fact]
    public void A_resting_pointer_follows_the_ground_when_it_changes_and_asks_rarely()
    {
        using var rig = LaggyRig();
        rig.World.Cells[new CellPos(2, 1, 2)] = Voxel.Of(Dirt, 255);
        var at = rig.Camera.Visual.Snapshot!.Project(new WorldPosition(1.25, 1.0, 1.25), Vector2.Zero, new Vector2(1920, 1080)).Pixel!.Value;
        for (int i = 0; i < 10; i++) LiveStep(rig, at, 2);
        Assert.Equal(new CellPos(2, 1, 2), rig.Feature.CurrentPlanTarget.Cell);

        rig.World.Cells.Remove(new CellPos(2, 1, 2)); // dug away, by this player or another one
        for (int i = 0; i < 80; i++) LiveStep(rig, at, 2);
        Assert.Equal(0, rig.Feature.CurrentPlanTarget.Cell.Y);

        int sent = rig.Session.Sent.Count;
        for (int i = 0; i < 600; i++) LiveStep(rig, at, 2); // ten seconds at rest
        Assert.InRange(rig.Session.Sent.Count - sent, 5, 15);
    }

    [Fact]
    public void Shift_and_Alt_wheel_reach_the_armed_tool_through_the_client()
    {
        using var rig = new PlanTestRig();
        Assert.True(rig.Feature.Enter());
        double height = rig.Rig.Distance;
        var tool = new List<(int, KeyMods)>();
        // the client's own order (ShaperClient.Wheel): its features first, then the armed tool
        var sink = new SessionFallbackPlanActionSink(rig.Session, onExtraWheel: (d, m, q) =>
        {
            if (ShaperInput.RouteWheel([rig.Feature], d, q, null) != WheelRoute.Feature) tool.Add((d, m));
            return true;
        });
        PlanViewClientBridge.Attach(rig.Session, sink);
        try
        {
            Assert.True(rig.Feature.OnKeyInput(new KeyPress(0x100, 0, KeyMods.Shift, true, false, false, true)));
            Assert.True(rig.Feature.OnKeyInput(new KeyPress(0x101, 0, KeyMods.Alt, true, false, false, true)));
            Assert.Equal([(1, KeyMods.Shift), (-1, KeyMods.Alt)], tool);
            Assert.Equal(height, rig.Rig.Distance);
            Assert.True(rig.Feature.TryWheel(1, vertical: false)); // a plain notch the client took still zooms
            Assert.NotEqual(height, rig.Rig.Distance);
        }
        finally { PlanViewClientBridge.Detach(rig.Session); }
    }

    [Fact]
    public void The_edge_pan_button_is_remembered()
    {
        using var rig = new PlanTestRig();
        Assert.True(rig.Feature.Enter());
        rig.Feature.ToggleEdgePan();
        rig.Feature.Exit();
        Assert.True(rig.Feature.Enter());
        Assert.True(rig.Feature.EdgePanEnabled);
    }

    [Theory]
    [InlineData("0.1", "0.12")]
    [InlineData("5", "5.0001")]
    [InlineData("1e300", "1.1e300")]
    public void A_pick_with_a_thin_or_absurd_depth_range_gets_an_answer(string near, string far)
    {
        using var rig = new PlanTestRig();
        rig.FillFloor(-5, 5, -5, 5);
        rig.Session.Send("plan.pick", new ShaperArgs().Set("ray", "0,20,0,0,-1,0").Set("near", near).Set("far", far));
        Assert.Empty(rig.Session.Refusals);
        Assert.Single(rig.Session.Results);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public void A_pick_looks_up_bases_only_for_players_they_can_stop(bool admin, int lookups)
    {
        using var rig = new PlanTestRig(admin);
        rig.FillFloor(-20, 20, -20, 20);
        Assert.True(rig.Feature.Enter());
        rig.Guard.BaseCalls = 0;
        Assert.True(rig.StepPick(new Vector2(960, 540))!.IsAvailable);
        Assert.Equal(lookups, rig.Guard.BaseCalls);
    }
}
