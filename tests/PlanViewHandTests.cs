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
        public bool Fails { get; init; }
        public List<(string What, CellPos? Cell, CellPos? Seen)> Did { get; } = [];
        /// <summary>How long ago each left press was when it came.</summary>
        public List<long> Ago { get; } = [];
        public bool PanelOpen => false;
        public bool HasPendingEscapeLayer => false;
        public bool DrivesOwnHeldRepeat => true;
        public IShaperTool? ArmedTool { get; set; }
        public bool OnPreview { get; set; }
        public Selections.ShaperFace? WheelSide { get; set; }
        public string ModeKeyLabel => "T";
        private void Note(string what, CellPos? cell) => Did.Add((what, cell, Session.LastTarget is { IsAvailable: true } t ? t.Cell : null));
        public void PrimaryPress(ShaperToolClick? click, KeyMods mods, bool isBrushOverheadSafe)
        {
            if (Fails) throw new InvalidOperationException("the tool failed");
            Note("left", click?.Cell);
            if (click is { } c) Ago.Add(c.AgoMs);
        }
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
            Assert.InRange(sink.Ago[0], lag * TickMs, (lag + 3) * TickMs); // the wait for its answer counts from the press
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

    /// <summary>A key as Kiln hands it out: the owning listener first; whoever keeps the press there gets its end too, nobody
    /// else hears of it.</summary>
    private static Action<KeyOwnEnd> PressKey(PlanTestRig rig, uint key)
    {
        var press = new KeyPress(key, 0, KeyMods.None, true, false, false, true);
        bool owned = rig.Feature.OnHeldKey(press);
        if (!owned) rig.Feature.OnKeyInput(press);
        return end =>
        {
            var up = press with { Down = false };
            if (owned) rig.Feature.OnHeldKey(up with { Owned = true, Ended = end });
            else if (end == KeyOwnEnd.None) rig.Feature.OnKeyInput(up); // the end without a release only comes to an owner
        };
    }

    [Theory]
    [InlineData(KeyOwnEnd.None)]
    [InlineData(KeyOwnEnd.Focus)]
    public void A_held_key_stops_with_its_release_and_with_alt_tab(KeyOwnEnd how)
    {
        using var rig = new PlanTestRig();
        rig.FillFloor(-20, 20, -20, 20);
        Assert.True(rig.Feature.Enter());
        var start = rig.Rig.Focus;
        var w = PressKey(rig, 0x57);
        rig.Advance(50);
        Assert.NotEqual(start, rig.Rig.Focus);
        w(how);
        rig.Advance(50);
        var focus = rig.Rig.Focus;
        rig.Advance(200);
        Assert.Equal(focus, rig.Rig.Focus);
        Assert.True(rig.Feature.Enabled);
        Assert.False(rig.Feature.Suspended);
        Assert.True(rig.Feature.HasCameraLease);
        Assert.True(rig.StepPick(new Vector2(960, 540))!.IsAvailable);

        PressKey(rig, 'Q')(how); // the height key: the wheel zooms again
        double distance = rig.Rig.Distance;
        Assert.True(rig.Feature.OnKeyInput(new KeyPress(0x100, 0, KeyMods.None, true, false, false, true)));
        Assert.NotEqual(distance, rig.Rig.Distance);
    }

    [Fact]
    public void Plan_View_owns_only_the_keys_it_holds_and_only_while_it_is_in_use()
    {
        using var rig = new PlanTestRig();
        static KeyPress Down(uint key) => new(key, 0, KeyMods.None, true, false, false, true);
        Assert.False(rig.Feature.OnHeldKey(Down(0x57)));                       // off: W walks
        Assert.True(rig.Feature.Enter());
        Assert.True(rig.Feature.OnHeldKey(Down(0x57)));
        Assert.False(rig.Feature.OnHeldKey(Down(0x57) with { Repeat = true })); // held since before Plan View: not ours
        Assert.False(rig.Feature.OnHeldKey(Down(0x57) with { TextInput = true }));
        foreach (uint other in new uint[] { 0x75 /* F6 */, 0x24 /* Home */, 0x1B /* Esc */, 'T', 'F' })
            Assert.False(rig.Feature.OnHeldKey(Down(other)));
        Assert.True(rig.Feature.Enabled);
        rig.PanelOpen = true;
        rig.Env.State = rig.Env.State with { ShaperPanelOpen = true };
        rig.Advance(20);
        Assert.False(rig.Feature.OnHeldKey(Down(0x57)));
    }

    [Theory]
    [InlineData(false, false)] // closed before Kiln confirmed the camera
    [InlineData(false, true)]
    [InlineData(true, false)]  // closed while the view moved: an update is always on its way then
    [InlineData(true, true)]
    public void Closing_Plan_View_while_Kiln_still_answers_never_costs_it_the_camera(bool moving, bool answersFirst)
    {
        using var rig = new PlanTestRig();
        var camera = rig.Camera;
        camera.AnswersLater = true;
        void Answers() { while (camera.Later.TryDequeue(out var next)) next(); }
        Assert.True(rig.Feature.Enter());
        if (moving)
        {
            Answers();
            rig.Feature.OnHeldKey(new KeyPress(0x57, 0, KeyMods.None, true, false, false, true));
            rig.Advance(50);
        }
        Assert.Single(camera.Later);
        rig.Feature.Exit();
        if (answersFirst) Answers();
        Assert.False(rig.Feature.HasCameraLease);

        Assert.True(rig.Feature.Enter());
        for (int i = 0; i < 3; i++) { Answers(); rig.Advance(50); }
        Assert.True(rig.Feature.Enabled);
        Assert.True(rig.Feature.HasCameraLease);
        Assert.Equal(camera.ActiveLease, rig.Feature.CameraLease);

        rig.Feature.Exit();
        Answers();
        Assert.Null(camera.ActiveLease); // and the game has its own back
    }

    [Fact]
    public void Edge_pan_waits_for_the_pointer_to_move_after_the_window_lost_the_focus()
    {
        using var rig = new PlanTestRig();
        Assert.True(rig.Feature.Enter());
        rig.Feature.ToggleEdgePan();
        void At(Vector2? pointer)
        {
            rig.Feature.ProcessPointer(pointer, false, false, false, KeyMods.None, 1920, 1080, 1f);
            rig.Advance(50);
        }
        var start = rig.Rig.Focus;
        At(new Vector2(4, 540));
        Assert.NotEqual(start, rig.Rig.Focus);
        At(null);                    // the frame of the focus loss, then the old place again
        At(new Vector2(4, 540));
        var left = rig.Rig.Focus;
        for (int i = 0; i < 20; i++) At(new Vector2(4, 540));
        Assert.Equal(left, rig.Rig.Focus);
        At(new Vector2(5, 541));     // the hand is back
        Assert.NotEqual(left, rig.Rig.Focus);
    }

    [Fact]
    public void A_server_with_no_time_to_look_again_leaves_the_target_as_it_was()
    {
        using var rig = LaggyRig();
        var at = PixelOf(rig, new CellPos(2, 0, 2));
        for (int i = 0; i < 10; i++) LiveStep(rig, at, 2);
        var target = rig.Feature.CurrentPlanTarget;
        Assert.Equal(new CellPos(2, 0, 2), target.Cell);
        rig.World.RaysKnown = false;
        rig.World.RaysUnknownBecause = "the read budget is used up";
        int sent = rig.Session.Sent.Count;
        for (int i = 0; i < 200; i++)
        {
            LiveStep(rig, at, 2);
            Assert.Same(target, rig.Feature.CurrentPlanTarget);
        }
        Assert.InRange(rig.Session.Sent.Count - sent, 2, 6);
        for (int i = 0; i < 10; i++) LiveStep(rig, at + new Vector2(200, 0), 2); // elsewhere it has nothing to stand on
        Assert.Equal(PlanBlockReason.QueryBusy, rig.Feature.CurrentPlanTarget.Block);
    }

    [Fact]
    public void A_target_the_pointer_left_is_dropped_when_the_server_stops_answering()
    {
        using var rig = LaggyRig();
        var at = PixelOf(rig, new CellPos(2, 0, 2));
        for (int i = 0; i < 10; i++) LiveStep(rig, at, 2);
        at += new Vector2(150, 0);
        for (int i = 0; i < 100; i++) LiveStep(rig, at, 100_000);
        Assert.True(rig.Feature.CurrentPlanTarget.HasWorldTarget); // a slow answer may still come
        for (int i = 0; i < 150; i++) LiveStep(rig, at, 100_000);
        Assert.False(rig.Feature.CurrentPlanTarget.HasWorldTarget);
        Assert.False(rig.Session.LastTarget!.IsAvailable);         // a held brush stops here
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_click_is_not_lost_when_the_picture_changes_under_the_read(bool busy)
    {
        using var rig = LaggyRig();
        var sink = new HandSink { Session = rig.Session };
        PlanViewClientBridge.Attach(rig.Session, sink);
        try
        {
            var at = PixelOf(rig, new CellPos(2, 0, 2));
            for (int i = 0; i < 10; i++) LiveStep(rig, at, 2);
            var shown = rig.Camera.Visual;
            int reads = 0;
            rig.Camera.VisualProvider = () => ++reads > 2 ? shown
                : busy ? new CameraVisualResult(false, "being written", CameraReason.SnapshotBusy, null)
                : shown with { Snapshot = shown.Snapshot! with { Frame = shown.Snapshot.Frame + (ulong)reads } };
            LiveStep(rig, at, 2, left: true);
            LiveStep(rig, at, 2);
            Assert.Equal(("left", new CellPos(2, 0, 2)), (sink.Did[0].What, sink.Did[0].Cell));
        }
        finally { PlanViewClientBridge.Detach(rig.Session); }
    }

    [Fact]
    public void A_click_waits_until_the_client_aims_at_its_cell_too()
    {
        using var rig = LaggyRig();
        var sink = new HandSink { Session = rig.Session };
        PlanViewClientBridge.Attach(rig.Session, sink);
        try
        {
            var cell = new CellPos(2, 0, 2);
            var at = PixelOf(rig, cell);
            for (int i = 0; i < 10; i++) LiveStep(rig, at, 2);
            rig.Session.LastTarget = null; // corners take this one: it still has to be the clicked cell
            rig.Feature.ProcessPointer(at, true, false, false, KeyMods.None, 1920, 1080, 1f);
            Assert.Empty(sink.Did);
            for (int i = 0; i < 4; i++) LiveStep(rig, at, 2, left: true);
            Assert.Equal(("left", cell, cell), Assert.Single(sink.Did));
        }
        finally { PlanViewClientBridge.Detach(rig.Session); }
    }

    [Fact]
    public void A_click_that_fails_does_not_hold_the_pointer()
    {
        using var rig = LaggyRig();
        var sink = new HandSink { Session = rig.Session, Fails = true };
        PlanViewClientBridge.Attach(rig.Session, sink);
        try
        {
            for (int i = 0; i < 6; i++) LiveStep(rig, new Vector2(700 + 9 * i, 500), 2);
            LiveStep(rig, PixelOf(rig, new CellPos(2, 0, 2)), 2, left: true);
            Assert.Throws<InvalidOperationException>(() => { for (int i = 0; i < 20; i++) LiveStep(rig, new Vector2(900, 500), 2); });
            var next = new CellPos(-6, 0, 3);
            for (int i = 0; i < 10; i++) LiveStep(rig, PixelOf(rig, next), 2);
            Assert.Equal(next, rig.Session.LastTarget!.Cell);
        }
        finally { PlanViewClientBridge.Detach(rig.Session); }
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
