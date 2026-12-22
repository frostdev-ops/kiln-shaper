using Kiln;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>ux-cards: chests that stay for their items. One sentence says so; an admin's switch takes them along for one change, with
/// "include protected objects", which the server asks for before it looks at <c>confirm</c>. The server's half:
/// <see cref="KeptChestsTests"/>.</summary>
public sealed class ChestSwitchTests
{
    private const string Kept = " 1 container with items stayed where it is: removing it destroys its items. 1 object stayed where it is: Shaper can't check it for items right now." +
        " To remove them anyway: /sh excavate props=1 center=4,0,-4 -t confirm";

    private sealed class Rig : IDisposable
    {
        public readonly PanelSessionTests.Session Session = new();
        public readonly ShaperPanel Panel;
        private long now = 1000;

        public Rig(bool admin = true, string tool = "fill.excavate")
        {
            Session.Grant = Session.Grant with { Admin = admin };
            Panel = new ShaperPanel(Session) { Clock = () => now, Say = _ => { }, EscapeToast = _ => { }, UnixNow = () => 1_000_000 };
            Panel.SetGrid(.5, default);
            Panel.OpenJob(tool.Split('.')[0]);
            Assert.True(Panel.Choose(tool.Split('.')[0], tool));
        }

        public (uint Id, string Op, ShaperArgs Args, RequestFlags Flags, SelectionWire? Selection, long Seed) Preview()
        {
            Panel.Tick(); now += 300; Panel.Tick(); Panel.Tick();
            var sent = Session.Sent[^1];
            Assert.True(sent.Flags.HasFlag(RequestFlags.Preview));
            return sent;
        }

        public void Ready(uint id, int kept, string text = "Clear would change 20 cells.")
        {
            var data = new ShaperArgs().Set("cells", 20);
            if (kept > 0) data.Set(AreaObjects.KeptItemsKey, kept);
            Session.AnswerWith(id, "excavate", text + (kept > 0 ? Kept : ""), data); Session.Surface(id, 1); Panel.Tick();
        }

        public void Wait(long ms) => now += ms;

        public void Dispose() => Panel.Dispose();
    }

    private static bool Takes((uint Id, string Op, ShaperArgs Args, RequestFlags Flags, SelectionWire? Selection, long Seed) sent) =>
        sent.Args.GetBool("confirm") && sent.Flags.HasFlag(RequestFlags.IncludeProtected);
    private static bool Plain((uint Id, string Op, ShaperArgs Args, RequestFlags Flags, SelectionWire? Selection, long Seed) sent) =>
        !sent.Args.Has("confirm") && !sent.Flags.HasFlag(RequestFlags.IncludeProtected);

    [Fact]
    public void An_admin_s_switch_takes_them_along_once_and_is_off_again()
    {
        using var r = new Rig();
        var first = r.Preview();
        Assert.True(Plain(first));
        Assert.False(r.Panel.OffersChests);                      // nothing is known to stay
        r.Ready(first.Id, 2);
        Assert.True(r.Panel.OffersChests);
        Assert.False(r.Panel.AlsoChests);
        Assert.Equal("20 cells. Nothing is made yet. 2 chests that may hold items stay.", r.Panel.Message);

        r.Panel.AlsoChests = true;
        var with = r.Preview();
        Assert.True(Takes(with));
        r.Ready(with.Id, 0, "Clear would change 20 cells. Removing 2 containers takes the items in them too.");
        Assert.True(r.Panel.OffersChests);                       // it can be switched off again
        Assert.Equal("20 cells. Nothing is made yet. Removing 2 containers takes the items in them too.", r.Panel.Message);
        Assert.True(r.Panel.Apply());
        Assert.True(Takes(r.Session.Sent[^1]));
        Assert.False(r.Session.Sent[^1].Flags.HasFlag(RequestFlags.Preview));

        Assert.False(r.Panel.AlsoChests);
        Assert.False(r.Panel.OffersChests);
        Assert.Equal("", r.Panel.OptionsOn(r.Panel.CurrentVariant!).All);                   // "Include protected objects" was never touched
        var next = r.Panel.DraftFor(ShaperJobs.Ring.SelectMany(j => j.Variants).First(v => v.Id == "fill.excavate"));
        Assert.False(next.IncludeProtected);
        Assert.DoesNotContain("confirm", next.Parameters!.Keys);
    }

    [Fact]
    public void Include_protected_objects_stays_as_the_admin_set_it()
    {
        using var r = new Rig();
        r.Panel.SetIncludeProtected(true);
        r.Ready(r.Preview().Id, 2);
        r.Panel.AlsoChests = true;
        var with = r.Preview();
        Assert.True(Takes(with));
        r.Ready(with.Id, 0);
        r.Panel.AlsoChests = false;
        var sent = r.Preview();
        Assert.False(sent.Args.Has("confirm"));
        Assert.True(sent.Flags.HasFlag(RequestFlags.IncludeProtected));
    }

    [Fact]
    public void Another_player_hears_what_to_do_and_gets_no_switch()
    {
        using var r = new Rig(admin: false);
        r.Ready(r.Preview().Id, 2);
        Assert.False(r.Panel.OffersChests);
        Assert.Equal("20 cells. Nothing is made yet. 2 chests that may hold items stay. Empty them first to take them along.", r.Panel.Message);
        r.Panel.AlsoChests = true;                               // however it came on, it never goes out
        Assert.True(Plain(r.Preview()));
    }

    [Fact]
    public void Where_only_they_are_left_the_refusal_offers_the_switch_too()
    {
        using var r = new Rig(tool: "fill.objects");
        var sent = r.Preview();
        r.Session.Refuse(sent.Id, RefusalCode.BadArguments, "Remove objects would change nothing here." + Kept, new ShaperArgs().Set(AreaObjects.KeptItemsKey, 2));
        r.Panel.Tick();
        Assert.Equal("Remove objects would change nothing here. 2 chests that may hold items stay.", r.Panel.Message);
        Assert.True(r.Panel.OffersChests);
        r.Panel.AlsoChests = true;
        Assert.True(Takes(r.Preview()));

        using var plain = new Rig(admin: false, tool: "fill.objects");
        plain.Session.Refuse(plain.Preview().Id, RefusalCode.BadArguments, "Remove objects would change nothing here." + Kept, new ShaperArgs().Set(AreaObjects.KeptItemsKey, 1));
        plain.Panel.Tick();
        Assert.Equal("Remove objects would change nothing here. 1 chest that may hold items stays. Empty it first to take it along.", plain.Panel.Message);
    }

    [Fact]
    public void Another_tool_and_another_area_start_without_it()
    {
        using var r = new Rig();
        r.Ready(r.Preview().Id, 2);
        r.Panel.AlsoChests = true;
        Assert.True(r.Panel.Choose("fill", "fill.objects"));
        Assert.False(r.Panel.AlsoChests);
        Assert.True(Plain(r.Preview()));

        Assert.True(r.Panel.Choose("fill", "fill.excavate"));
        r.Ready(r.Preview().Id, 2);
        r.Panel.AlsoChests = true;
        r.Session.Selection = r.Session.Selection with { Revision = 9, Selection = new(SelectionShape.Cuboid, new(50, 0, 0, 2, 2, 2), 1, []) };
        r.Session.Changed();
        r.Panel.Tick();
        Assert.False(r.Panel.AlsoChests);
        Assert.True(Plain(r.Preview()));
    }

    /// <summary>The number and the switch were for the cube that stood there: neither the place it is set down next nor another size of it
    /// takes any along.</summary>
    [Fact]
    public void Clear_cube_takes_them_only_where_it_stood_when_they_were_counted()
    {
        using var r = new Rig(tool: "fill.clearcube");
        void Click(int x) => r.Panel.ArmedTool!.Primary(new(new(x, 0, 0), false, KeyMods.None, false));
        (uint Id, string Op, ShaperArgs Args, RequestFlags Flags, SelectionWire? Selection, long Seed) Switched(int x, bool on)
        {
            Click(x);
            r.Ready(r.Session.Sent[^1].Id, 2);
            r.Panel.AlsoChests = on;
            r.Panel.Tick();
            return r.Session.Sent[^1];
        }
        var with = Switched(0, true);
        Assert.True(Takes(with));
        Assert.Equal(r.Session.Sent[^2].Args.Get("at"), with.Args.Get("at"));  // the same cube, without another click
        r.Ready(with.Id, 0);

        Click(40);                                               // the switch was on: this cube has chests of its own
        Assert.True(Plain(r.Session.Sent[^1]));
        Assert.False(r.Panel.AlsoChests);

        r.Ready(Switched(80, true).Id, 0);
        r.Wait(PanelToolGap);
        Assert.True(r.Panel.ArmedTool!.TryWheel(1, KeyMods.Shift, false));
        r.Panel.Tick();
        Assert.True(Plain(r.Session.Sent[^1]));                  // bigger: nobody counted what it takes now
        Assert.False(r.Panel.AlsoChests);

        r.Ready(Switched(120, true).Id, 0);                      // made, it is an ordinary tool again
        Assert.True(r.Panel.Apply());
        Assert.True(Takes(r.Session.Sent[^1]));
        r.Session.Answer(r.Session.Sent[^1].Id); r.Panel.Tick();
        Click(160);
        Assert.True(Plain(r.Session.Sent[^1]));
    }
    private const long PanelToolGap = 1000;

    [Fact]
    public void Another_option_of_the_same_tool_leaves_them_out_again()
    {
        using var r = new Rig(tool: "copy.move");
        r.Ready(r.Preview().Id, 2);
        r.Panel.AlsoChests = true;
        var with = r.Preview();
        Assert.True(Takes(with));
        r.Ready(with.Id, 0);
        r.Panel.PickSide("up");                                  // it goes somewhere else: what is protected there was not what the switch said
        Assert.False(r.Panel.AlsoChests);
        Assert.False(r.Panel.Apply());
        Assert.True(Plain(r.Preview()));
    }

    [Fact]
    public void Enter_right_after_the_switch_never_makes_the_other_preview()
    {
        using var r = new Rig();
        r.Ready(r.Preview().Id, 2);
        r.Panel.AlsoChests = true;
        r.Ready(r.Preview().Id, 0);
        r.Panel.AlsoChests = false;                              // off again, and Enter in the same moment
        Assert.False(r.Panel.Apply());
        Assert.True(Plain(r.Preview()));
        Assert.All(r.Session.Sent, s => Assert.True(s.Flags.HasFlag(RequestFlags.Preview)));
    }

    [Fact]
    public void The_switch_waits_while_its_number_is_not_of_what_is_on_screen()
    {
        using var r = new Rig();
        r.Ready(r.Preview().Id, 2);
        int asked = r.Session.Sent.Count;
        r.Panel.SetIncludeProtected(true);                       // another preview comes in a moment
        r.Panel.AlsoChests = true;
        Assert.False(r.Panel.AlsoChests);
        var next = r.Preview();
        Assert.False(next.Args.Has("confirm"));
        r.Panel.AlsoChests = true;                               // and now it is asked for
        Assert.False(r.Panel.AlsoChests);
        Assert.Equal(asked + 1, r.Session.Sent.Count);
        r.Ready(next.Id, 2);
        r.Panel.AlsoChests = true;
        Assert.True(r.Panel.AlsoChests);
    }

    [Fact]
    public void Esc_drops_the_switch_with_its_preview()
    {
        using var r = new Rig();
        r.Ready(r.Preview().Id, 2);
        r.Panel.AlsoChests = true;
        r.Ready(r.Preview().Id, 0);
        r.Panel.Drop();
        Assert.False(r.Panel.AlsoChests);
    }

    /// <summary>What was switched on for one change is off for the next, also in the tool that stays in hand.</summary>
    [Fact]
    public void A_temporary_change_from_the_tool_in_hand_is_one_change()
    {
        using var r = new Rig(tool: "fill.clearcube");
        void Click(int x) => r.Panel.ArmedTool!.Primary(new(new(x, 0, 0), false, KeyMods.None, false));
        r.Panel.SetTemporaryOnce(true);
        r.Panel.SetIncludeProtected(true);                       // the tool takes the card's options
        Click(0);
        var sent = r.Session.Sent[^1];
        Assert.True(sent.Flags.HasFlag(RequestFlags.Temporary) && sent.Flags.HasFlag(RequestFlags.IncludeProtected));
        r.Ready(sent.Id, 0);
        Assert.True(r.Panel.Apply());
        r.Session.Answer(r.Session.Sent[^1].Id); r.Panel.Tick();
        Click(40);
        Assert.False(r.Session.Sent[^1].Flags.HasFlag(RequestFlags.Temporary) || r.Session.Sent[^1].Flags.HasFlag(RequestFlags.IncludeProtected));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ko")]
    public void The_server_s_sentences_and_command_go_and_the_others_stay(string lang)
    {
        using var words = ShaperLocale.Scope(JsonLocale.FromFolder(Path.Combine(TuningTests.FindRoot(), "locales"), lang == "ko" ? "ko-kr" : "en-us"));
        string Say(string key, params object[] args) => ShaperLocale.In(lang, key, args);
        string before = Say("ops.kernel.nothing_to_change", "X 3.") + " " + Say("ops.objects.copied_empty"), after = " " + Say("ops.objects.undo_normal_size_other", 1234);
        foreach (var (full, unknown) in new[] { (1, 0), (0, 1), (1, 1), (1234, 0), (2, 1_234_567) })
        {
            string kept = "";
            if (full > 0) kept += " " + Say(full == 1 ? "ops.objects.full_kept_one" : "ops.objects.full_kept_other", full);
            if (unknown > 0) kept += " " + Say(unknown == 1 ? "ops.objects.unchecked_kept_one" : "ops.objects.unchecked_kept_other", unknown);
            kept += " " + Say(full + unknown == 1 ? "ops.objects.remove_anyway_one" : "ops.objects.remove_anyway_other", "/sh set material=0 center=4,0,-4 -t -p confirm");
            Assert.Equal(before + after, ShaperPanel.WithoutKept(before + kept + after));
            Assert.Equal(before, ShaperPanel.WithoutKept(before + kept));
        }
        Assert.Equal(before + after, ShaperPanel.WithoutKept(before + after));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ko")]
    public void The_line_fits_the_footer(string lang)
    {
        string In(string key, params object[] args) => ShaperLocale.In(lang, key, args);
        string line = In("panel.footer.ready", In("panel.footer.ready_both", In("ops.kernel.counts.cells_other", 1_234_567), In("ops.objects.count_other", 123))) +
            " " + In("panel.footer.chests_empty_other", 1234);
        foreach (float ts in new[] { 1f, 1.2f, 1.4f })
        {
            float area = CardFooterTests.CardAreaUnits(true, ts), room = PanelLayout.FooterRoom(area, 8, 1);
            var l = CardFooterLayout.Build(CardFooterTests.Input(CardFooterTests.NarrowCardUnits, 1, ts, line, room: room), new CardFooterTests.Font());
            Assert.True(l.FitsIn(PanelLayout.CardRooms(area, l, 8, 1, false).Footer), $"{lang} {ts}: {l.Lines} lines: {line}");
        }
    }
}
