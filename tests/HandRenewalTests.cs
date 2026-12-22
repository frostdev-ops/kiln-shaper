using Kiln;
using Kiln.TestKit;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using Xunit;
using Session = KilnShaper.Tests.PanelSessionTests.Session;

namespace KilnShaper.Tests;

/// <summary>ux-hand: a preview stays good while it is on screen. The server forgets a plan after 30 seconds, so the panel asks again in
/// time; Enter makes only the picture that is on screen.</summary>
public sealed class HandRenewalTests
{
    private sealed class Rig : IDisposable
    {
        public Session Session { get; } = new();
        public ShaperPanel Panel { get; }
        public List<string> Said { get; } = [];
        public long Now = 5_000;
        public Rig()
        {
            Panel = new ShaperPanel(Session) { Clock = () => Now, Say = Said.Add };
            Panel.SetGrid(.5, default);
            Assert.True(Panel.Choose("copy", "copy.paste"));
            Session.Aim = new(20, 6, 20);
            Assert.IsAssignableFrom<IShaperTool>(Panel.ArmedTool).Primary(new(new(20, 6, 20), false, KeyMods.None, false));
            Answer(Session.Sent[^1].Id, "first", 3);
            Assert.Equal(PreviewPhase.Ready, Panel.State.Phase);
        }
        public void Answer(uint id, string token, int faces)
        {
            Session.Surface(id, faces);
            Session.Answer(id, true, new ShaperArgs().Set("preview.token", token));
            Panel.Tick();
        }
        public void Pass(long ms) { for (long end = Now + ms; Now < end;) { Now = Math.Min(end, Now + 500); Panel.Tick(); } }
        public void Dispose() => Panel.Dispose();
    }
    private static void Run(Action<Rig> test)
    {
        using var kiln = new KilnHarness();
        kiln.Run(() => { using var rig = new Rig(); test(rig); });
    }
    private static bool Automatic((uint Id, string Op, ShaperArgs Args, RequestFlags Flags, SelectionWire? Selection, long Seed) sent) =>
        sent.Flags.HasFlag(RequestFlags.Preview) && sent.Args.GetBool(ShaperPanel.AutoPreviewKey);

    [Fact]
    public void A_preview_left_on_screen_is_asked_for_again_without_a_word_and_enter_makes_the_newest() => Run(r =>
    {
        // The server forgets a plan after 30 s: time enough to ask again, also when the first answer is late.
        Assert.True(ShaperPanel.RenewAfterMs <= 25_000 && ShaperPanel.PlanGoneMs is > 25_000 and < 30_000);
        var first = r.Session.Sent[^1];
        uint shown = r.Panel.State.PreviewId;
        string message = r.Panel.Message;
        for (int i = 1; i <= 6; i++)
        {
            r.Pass(ShaperPanel.RenewAfterMs + 500);
            var again = r.Session.Sent[^1];
            Assert.Equal(i + 1, r.Session.Sent.Count);
            Assert.True(Automatic(again), "the server keeps an automatic preview apart from what a player asks for");
            Assert.Equal((first.Op, first.Args.Get("at"), first.Seed, first.Selection), (again.Op, again.Args.Get("at"), again.Seed, again.Selection));
            Assert.Equal((PreviewPhase.Ready, shown, message), (r.Panel.State.Phase, r.Panel.State.PreviewId, r.Panel.Message));
            r.Answer(again.Id, "plan " + i, 3);
            Assert.Equal((PreviewPhase.Ready, shown, message), (r.Panel.State.Phase, r.Panel.State.PreviewId, r.Panel.Message));
        }
        Assert.True(r.Panel.Apply());
        var made = r.Session.Sent[^1];
        Assert.False(made.Flags.HasFlag(RequestFlags.Preview));
        Assert.Equal("plan 6", made.Args.Get("preview.token"));
        Assert.Empty(r.Said);
        // Nothing is asked for while it is made, nor afterwards.
        r.Pass(60_000);
        Assert.Same(made.Args, r.Session.Sent[^1].Args);
    });

    [Fact]
    public void Plan_View_takes_the_height_the_player_clicked_at_for_the_ground() => Run(r =>
    {
        Assert.Equal(6, r.Panel.GroundRow);
        Assert.IsAssignableFrom<IShaperTool>(r.Panel.ArmedTool).Primary(new(new(20, 9, 60), false, KeyMods.None, false));
        r.Panel.Tick();
        Assert.Equal(9, r.Panel.GroundRow);
        r.Panel.Drop();
        r.Panel.Tick();
        Assert.Null(r.Panel.GroundRow);
    });

    [Fact]
    public void Enter_while_it_is_asked_for_again_makes_the_same_picture_when_it_is_there() => Run(r =>
    {
        r.Pass(ShaperPanel.RenewAfterMs + 500);
        var again = r.Session.Sent[^1];
        Assert.False(r.Panel.Apply());
        Assert.Same(again.Args, r.Session.Sent[^1].Args);
        r.Answer(again.Id, "second", 3);
        Assert.Equal((false, "second"), (r.Session.Sent[^1].Flags.HasFlag(RequestFlags.Preview), r.Session.Sent[^1].Args.Get("preview.token")));
        Assert.Equal(PreviewPhase.Applying, r.Panel.State.Phase);
    });

    [Fact]
    public void A_world_that_changed_shows_its_new_preview_and_never_makes_the_old_one() => Run(r =>
    {
        r.Pass(ShaperPanel.RenewAfterMs + 500);
        var again = r.Session.Sent[^1];
        r.Panel.Apply();
        r.Answer(again.Id, "second", 2);
        Assert.Same(again.Args, r.Session.Sent[^1].Args);
        Assert.Equal(PreviewPhase.Ready, r.Panel.State.Phase);
        Assert.StartsWith("Something changed here", Assert.Single(r.Said));
        // An Enter that was on its way to the picture before.
        r.Pass(ShaperPanel.SeenMs - 100);
        Assert.False(r.Panel.Apply());
        Assert.Equal(2, r.Session.Sent.Count);
        // Now they have seen it.
        r.Pass(100);
        Assert.True(r.Panel.Apply());
        Assert.Equal("second", r.Session.Sent[^1].Args.Get("preview.token"));
    });

    [Fact]
    public void A_late_answer_never_takes_the_place_of_what_the_player_asked_for_since() => Run(r =>
    {
        r.Pass(ShaperPanel.RenewAfterMs + 500);
        var again = r.Session.Sent[^1];
        r.Panel.Apply(); // Enter was for the one they moved away since
        r.Panel.ArmedTool!.Primary(new(new(90, 6, 20), false, KeyMods.None, false));
        var moved = r.Session.Sent[^1];
        Assert.False(Automatic(moved));
        r.Panel.Tick();
        Assert.Equal(again.Id, Assert.Single(r.Session.Cancelled)); // or its plan would take the new one's place on the server
        r.Answer(again.Id, "old spot", 3);
        Assert.Equal((PreviewPhase.Loading, moved.Id), (r.Panel.State.Phase, r.Panel.State.PreviewId));
        r.Answer(moved.Id, "new spot", 5);
        Assert.Equal(PreviewPhase.Ready, r.Panel.State.Phase);
        Assert.True(r.Panel.Apply());
        Assert.Equal("new spot", r.Session.Sent[^1].Args.Get("preview.token"));
    });

    [Fact]
    public void A_busy_server_is_asked_again_and_a_real_no_takes_the_preview_away_with_its_reason() => Run(r =>
    {
        r.Pass(ShaperPanel.RenewAfterMs + 500);
        r.Session.Refuse(r.Session.Sent[^1].Id, RefusalCode.Busy, "Busy");
        r.Panel.Tick();
        Assert.Equal((PreviewPhase.Ready, 2), (r.Panel.State.Phase, r.Session.Sent.Count));
        r.Pass(ShaperPanel.RenewRetryMs + 500);
        Assert.Equal(3, r.Session.Sent.Count);
        Assert.Empty(r.Said);
        r.Session.Refuse(r.Session.Sent[^1].Id, RefusalCode.Base, "You cannot build here.");
        r.Panel.Tick();
        Assert.False(r.Panel.HasPreview);
        Assert.Equal("You cannot build here.", Assert.Single(r.Said));
    });

    [Fact]
    public void Enter_waits_a_few_seconds_for_the_answer_and_then_says_so_and_makes_nothing() => Run(r =>
    {
        r.Pass(ShaperPanel.RenewAfterMs + 500);
        var again = r.Session.Sent[^1];
        Assert.False(r.Panel.Apply());
        r.Pass(ShaperPanel.EnterWaitsMs);
        Assert.Empty(r.Said);
        r.Pass(500);
        Assert.Equal("The preview isn't ready yet.", Assert.Single(r.Said));
        r.Answer(again.Id, "second", 3);
        Assert.Same(again.Args, r.Session.Sent[^1].Args);
        Assert.True(r.Panel.Apply());
        Assert.Equal("second", r.Session.Sent[^1].Args.Get("preview.token"));
    });

    [Fact]
    public void Enter_before_the_mode_was_left_makes_nothing_after_it() => Run(r =>
    {
        r.Pass(ShaperPanel.RenewAfterMs + 500);
        var again = r.Session.Sent[^1];
        Assert.False(r.Panel.Apply());
        r.Panel.ModeChanged(false);
        r.Answer(again.Id, "second", 3);
        Assert.Same(again.Args, r.Session.Sent[^1].Args);
    });

    [Fact]
    public void A_preview_nobody_comes_back_to_is_left_alone_after_two_minutes_and_enter_then_asks_first() => Run(r =>
    {
        for (int minute = 0; minute < 60; minute++)
            for (int i = 0; i < 4; i++)
            {
                r.Pass(15_000);
                if (Automatic(r.Session.Sent[^1])) r.Answer(r.Session.Sent[^1].Id, "plan " + r.Session.Sent.Count, 3);
            }
        Assert.Equal(1 + ShaperPanel.Renewals, r.Session.Sent.Count);
        Assert.Equal(PreviewPhase.Ready, r.Panel.State.Phase);
        Assert.Empty(r.Said);
        Assert.False(r.Panel.Apply()); // the server forgot the plan long ago
        var asked = r.Session.Sent[^1];
        Assert.True(Automatic(asked));
        r.Answer(asked.Id, "now", 3);
        Assert.Equal((false, "now"), (r.Session.Sent[^1].Flags.HasFlag(RequestFlags.Preview), r.Session.Sent[^1].Args.Get("preview.token")));
    });

    [Fact]
    public void Enter_long_after_an_answer_that_never_came_asks_first() => Run(r =>
    {
        r.Pass(ShaperPanel.RenewAfterMs + 500);
        r.Pass(ShaperPanel.PreviewPatienceMs(0) + 500); // that answer is lost, and the server's plan with it
        int asked = r.Session.Sent.Count;
        Assert.False(r.Panel.Apply());
        Assert.All(r.Session.Sent.Skip(1), s => Assert.True(Automatic(s)));
        Assert.InRange(r.Session.Sent.Count, asked, asked + 1);
        r.Answer(r.Session.Sent[^1].Id, "late", 3);
        Assert.Equal("late", r.Session.Sent[^1].Args.Get("preview.token"));
    });
}
