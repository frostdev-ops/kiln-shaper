using System.Reflection;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>The way past something protected in the panel: a switch on the object tools' cards for the change that was refused, and a
/// button on the History card for the one undo or redo that was. The server's half: <see cref="SelectAuditTests"/> and
/// <see cref="PropsOperationsTests"/>.</summary>
public sealed class AnywayTests
{
    private const string Zone = "A zone here doesn't allow changing objects.";
    private static ShaperArgs Mark => new ShaperArgs().Set(ShaperProtocol.AnywayKey, 1);
    private static ShaperArgs Stopped(long id, string op = "undo") => new ShaperArgs().Set(ShaperProtocol.AnywayKey, id)
        .Set(ShaperProtocol.AnywayWhyKey, "The Flame Altar is protected.").Set(ShaperProtocol.AnywayTypedKey, $"To do it anyway, type /sh {op} -p.");

    private sealed class Rig : IDisposable
    {
        public readonly PanelSessionTests.Session Session = new();
        public readonly ShaperPanel Panel;
        public readonly List<string> Said = [];
        private long now = 10_000;

        public Rig(bool admin = true, string card = "props")
        {
            Session.Grant = Session.Grant with { Admin = admin };
            Panel = new ShaperPanel(Session) { Clock = () => now, Say = Said.Add, EscapeToast = _ => { }, UnixNow = () => 1_000_000 };
            Panel.SetGrid(.5, default);
            Panel.OpenJob(card);
        }

        public IAnywaySwitch Switch => Panel;
        public void Wait(long ms) => now += ms;
        public (uint Id, string Op, ShaperArgs Args, RequestFlags Flags, SelectionWire? Selection, long Seed) Last => Session.Sent[^1];
        public bool Preview => Last.Flags.HasFlag(RequestFlags.Preview);
        public bool WithProtected => Last.Flags.HasFlag(RequestFlags.IncludeProtected);

        public void Refuse(uint id, string op, RefusalCode code, string text, ShaperArgs? data)
        {
            Session.RefuseAs(id, op, code, text, data);
            Panel.Tick();
        }

        public static PanelDraft Place(double x = 1) => new("prop-place", Refund: true, Parameters: new Dictionary<string, string> { ["template"] = "chair", ["x"] = x.ToString("R") });

        /// <summary>A prop is previewed and a zone says no.</summary>
        public void Refused(ShaperArgs? data, RefusalCode code = RefusalCode.WorldRefused, PanelDraft? draft = null)
        {
            Assert.True(Panel.Stage(draft ?? Place()));
            Refuse(Last.Id, Last.Op, code, Zone, data);
        }

        public void Ready()
        {
            Session.AnswerWith(Last.Id, Last.Op, "Ready", new ShaperArgs().Set("preview", "point").Set("x", 1).Set("y", 2).Set("z", 3));
            Panel.Tick();
            Assert.Equal(PreviewPhase.Ready, Panel.State.Phase);
        }

        public void Dispose() => Panel.Dispose();
    }

    // ---- the object tools' switch ----

    [Fact]
    public void An_admin_s_refused_change_gets_the_switch_for_itself_and_for_once()
    {
        using var r = new Rig();
        Assert.True(r.Panel.Stage(Rig.Place()));
        Assert.False(r.Switch.Offered);                      // nothing was refused
        r.Refuse(r.Last.Id, "prop-place", RefusalCode.WorldRefused, Zone, Mark);
        Assert.True(r.Switch.Offered);
        Assert.False(r.Switch.On);
        var first = r.Last;

        r.Switch.On = true;
        r.Panel.Tick();
        Assert.Equal(2, r.Session.Sent.Count);
        Assert.True(r.Preview && r.WithProtected && r.Last.Flags.HasFlag(RequestFlags.Refund));
        Assert.Equal((first.Op, first.Args.Get("x"), first.Args.Get("template"), first.Selection), (r.Last.Op, r.Last.Args.Get("x"), r.Last.Args.Get("template"), r.Last.Selection));
        Assert.True(r.Switch is { Offered: true, On: true, Waits: true });
        r.Ready();
        Assert.True(r.Switch is { Offered: true, On: true, Waits: false });

        Assert.True(r.Panel.Apply());
        Assert.True(!r.Preview && r.WithProtected);
        Assert.True(r.Switch is { Offered: false, On: false });
        r.Session.AnswerAs(r.Last.Id, "prop-place", 5, "Placed.");
        r.Panel.Tick();
        Assert.True(r.Panel.Stage(Rig.Place()));             // the same place once more
        Assert.False(r.WithProtected);
        Assert.False(r.Switch.Offered);
    }

    [Theory]
    [InlineData(false, true, RefusalCode.WorldRefused, false)]  // only an admin, whatever the answer says
    [InlineData(false, false, RefusalCode.Protected, false)]
    [InlineData(true, false, RefusalCode.WorldRefused, false)]  // 1.7.2: a zone's no doesn't heed the switch, and has no mark
    [InlineData(true, false, RefusalCode.Protected, true)]      // 1.7.2: a protected object does
    [InlineData(true, false, RefusalCode.BadArguments, false)]
    public void It_is_offered_only_where_the_server_lets_it_through(bool admin, bool mark, RefusalCode code, bool offered)
    {
        using var r = new Rig(admin);
        r.Refused(mark ? Mark : null, code);
        Assert.Equal(offered, r.Switch.Offered);
        r.Switch.On = true;
        r.Panel.Tick();
        Assert.Equal(offered, r.Switch.On);
        Assert.Equal(offered ? 2 : 1, r.Session.Sent.Count);
    }

    [Fact]
    public void Another_place_another_area_and_a_preview_put_away_are_without_it()
    {
        using var r = new Rig();
        r.Refused(Mark);
        Assert.True(r.Panel.Stage(Rig.Place(4)));
        Assert.False(r.Switch.Offered);
        Assert.False(r.WithProtected);

        r.Refuse(r.Last.Id, "prop-place", RefusalCode.WorldRefused, Zone, Mark);
        r.Switch.On = true; r.Panel.Tick(); r.Ready();
        Assert.True(r.Panel.Stage(Rig.Place(5)));            // moved while it was on
        Assert.False(r.WithProtected);
        Assert.True(r.Switch is { Offered: false, On: false });

        r.Refuse(r.Last.Id, "prop-place", RefusalCode.WorldRefused, Zone, Mark);
        r.Panel.Drop();
        Assert.False(r.Switch.Offered);

        r.Refused(Mark);
        r.Session.Changed(); r.Panel.Tick();
        Assert.False(r.Switch.Offered);
    }

    [Fact]
    public void Switched_off_its_preview_goes_and_enter_makes_nothing()
    {
        using var r = new Rig();
        r.Refused(Mark);
        r.Switch.On = true; r.Panel.Tick(); r.Ready();
        r.Switch.On = false; r.Panel.Tick();
        Assert.False(r.Panel.HasPreview);
        Assert.False(r.Panel.Apply());
        Assert.Equal(2, r.Session.Sent.Count);
        Assert.True(r.Switch is { Offered: true, On: false });
        r.Switch.On = true; r.Panel.Tick();
        Assert.True(r.WithProtected);
    }

    [Fact]
    public void Refused_with_it_too_it_goes_and_a_change_refused_only_when_it_is_made_gets_it()
    {
        using var r = new Rig();
        r.Refused(Mark);
        r.Switch.On = true; r.Panel.Tick();
        r.Refuse(r.Last.Id, "prop-place", RefusalCode.Protected, "Something else.", null);
        Assert.False(r.Switch.Offered);

        Assert.True(r.Panel.Stage(Rig.Place()));
        r.Ready();
        Assert.True(r.Panel.Apply());
        r.Refuse(r.Last.Id, "prop-place", RefusalCode.WorldRefused, Zone, Mark); // a zone was made there since
        Assert.True(r.Switch.Offered);
        r.Switch.On = true; r.Panel.Tick();
        Assert.True(r.Preview && r.WithProtected);           // shown first, as any change
    }

    [Fact]
    public void An_admin_who_is_none_any_more_has_neither()
    {
        using var r = new Rig();
        r.Refused(Mark);
        r.Refuse(900, "undo", RefusalCode.Protected, "No.", Stopped(41));
        Assert.True(r.Switch.Offered && r.Panel.OffersStep is not null);
        r.Session.Grant = r.Session.Grant with { Admin = false };
        r.Session.GrantChange(); r.Panel.Tick();
        Assert.False(r.Switch.Offered);
        Assert.Null(r.Panel.OffersStep);
        Assert.False(r.Panel.StepAnyway());
        r.Session.Grant = r.Session.Grant with { Admin = true };
        r.Session.GrantChange(); r.Panel.Tick();
        Assert.False(r.Switch.Offered);
        Assert.Null(r.Panel.OffersStep);
    }

    /// <summary>The switch asks for the refused change again, so Props' card shows the page of that one, as it does with a preview.</summary>
    [Fact]
    public void The_props_card_is_about_the_previewed_change_or_the_one_its_switch_is_for()
    {
        using var r = new Rig();
        Assert.Null(r.Panel.ShownChange);
        Assert.True(r.Panel.Stage(Rig.Place()));
        Assert.Equal("prop-place", r.Panel.ShownChange?.Operation); // on its way
        r.Refuse(r.Last.Id, "prop-place", RefusalCode.WorldRefused, Zone, Mark);
        Assert.False(r.Panel.HasPreview);
        Assert.Equal("prop-place", r.Panel.ShownChange?.Operation);
        r.Switch.On = true; r.Panel.Tick(); r.Ready();
        Assert.Equal("prop-place", r.Panel.ShownChange?.Operation);
        r.Panel.Drop();                                      // another page was picked: the card is free
        Assert.Null(r.Panel.ShownChange);
        r.Refused(null, RefusalCode.BadArguments);           // nothing to switch on
        Assert.Null(r.Panel.ShownChange);
    }

    /// <summary>Remove objects has no "More options": the switch is on its own card, not on Props', and goes on with the chest switch.</summary>
    [Fact]
    public void Remove_objects_gets_it_on_its_own_card_and_keeps_it_beside_the_chest_switch()
    {
        using var r = new Rig(card: "fill");
        Assert.True(r.Panel.Choose("fill", "fill.objects"));
        r.Panel.Tick(); r.Wait(300); r.Panel.Tick();
        Assert.Equal((ShaperJobs.RemoveObjects, true, false), (r.Last.Op, r.Preview, r.WithProtected));
        r.Refuse(r.Last.Id, r.Last.Op, RefusalCode.WorldRefused, Zone, Mark);
        Assert.True(r.Panel.OffersAnyway);
        Assert.False(r.Switch.Offered);
        Assert.Null(r.Panel.ShownChange);

        r.Panel.AnywayOn = true; r.Panel.Tick();
        Assert.True(r.WithProtected && !r.Last.Args.Has("confirm"));
        r.Session.AnswerWith(r.Last.Id, r.Last.Op, "Would remove 3 objects.", new ShaperArgs().Set("cells", 3).Set(AreaObjects.KeptItemsKey, 1).Set("preview", "point").Set("x", 1).Set("y", 2).Set("z", 3));
        r.Session.Surface(r.Last.Id, 1); r.Panel.Tick();
        Assert.True(r.Panel.OffersChests);
        r.Panel.AlsoChests = true; r.Panel.Tick();
        Assert.True(r.WithProtected && r.Last.Args.GetBool("confirm"));
        Assert.True(r.Panel.OffersAnyway && r.Panel.AnywayOn && r.Panel.AlsoChests);
    }

    /// <summary>The switch stands on the card: its foot has the reason, which needs one line, and the world hears how to go on.</summary>
    [Fact]
    public void The_foot_of_the_props_card_says_the_reason_under_the_switch()
    {
        using var r = new Rig();
        Assert.True(r.Panel.Stage(Rig.Place()));
        var no = AnywayWords.Local(new ShaperRefusal(r.Last.Id, "prop-place", RefusalCode.WorldRefused, Zone, Data: Mark));
        r.Refuse(no.Id, no.Op, no.Code, no.Text, no.Data);
        Assert.Equal(no.Text, r.Panel.Message);
        Assert.Equal(ShaperLocale.Get("props.refusals.area_protected"), Foot(r)); // also for a card opened after it was said in the world
        Assert.Equal(ShaperLocale.Get("props.refusals.area_protected"), Foot(r));
        r.Panel.Drop();                                      // the switch goes, and the words that name it
        Assert.DoesNotContain("tick", r.Panel.Message);

        Assert.True(r.Panel.Stage(Rig.Place()));
        no = AnywayWords.Local(new ShaperRefusal(r.Last.Id, "prop-place", RefusalCode.Protected, ShaperLocale.Get("errors.protected.in_the_way_admin", "The Flame Altar")));
        r.Refuse(no.Id, no.Op, no.Code, no.Text, null);
        Assert.Equal("The Flame Altar is protected.", Foot(r));
    }

    private static string? Foot(Rig r) => (string?)typeof(ShaperPanel).GetMethod("FootLine", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(r.Panel, null);

    // ---- one undo or redo ----

    [Theory]
    [InlineData("undo")]
    [InlineData("redo")]
    public void A_stopped_step_gets_a_button_for_itself_wherever_it_was_asked_for(string op)
    {
        using var r = new Rig(card: "history");
        r.Refuse(900, op, RefusalCode.Protected, "No.", Stopped(41, op)); // the keys, Plan View: not a request of the panel's
        Assert.Equal((op, 41, "The Flame Altar is protected."), (r.Panel.OffersStep!.Op, r.Panel.OffersStep.Journal, r.Panel.OffersStep.Why));
        int before = r.Session.Sent.Count;                   // the card asked for its list
        Assert.False(r.Panel.StepAnyway());                  // the second half of a double click on the row that stood there
        Assert.Equal(before, r.Session.Sent.Count);
        r.Wait(ShaperPanel.SeenMs);
        Assert.True(r.Panel.StepAnyway());
        Assert.Equal(before + 1, r.Session.Sent.Count);
        var sent = r.Last;
        Assert.Equal((op, "41", "1"), (sent.Op, sent.Args.Get("to"), sent.Args.Get(HistoryStepOperation.ShownSteps)));
        Assert.True(!r.Preview && r.WithProtected);
        Assert.Null(r.Panel.OffersStep);
        Assert.False(r.Panel.StepAnyway());                  // clicked twice
        Assert.Equal(before + 1, r.Session.Sent.Count);

        r.Session.AnswerAs(sent.Id, op, 41, "Done."); r.Panel.Tick();
        Assert.True(r.Panel.StepHistory(op));                // the next one is an ordinary one
        Assert.False(r.WithProtected);
        Assert.False(r.Last.Args.Has("to"));
    }

    [Fact]
    public void It_waits_for_a_running_change_and_goes_when_another_change_or_step_was_made()
    {
        using var r = new Rig(card: "history");
        void Stop() { r.Refuse(900, "undo", RefusalCode.Protected, "No.", Stopped(41)); r.Wait(ShaperPanel.SeenMs); }
        Assert.True(r.Panel.Stage(Rig.Place()));
        r.Ready(); r.Wait(1000);
        Assert.True(r.Panel.Apply());
        Stop();
        Assert.False(r.Panel.StepAnyway());
        Assert.NotNull(r.Panel.OffersStep);
        r.Session.AnswerAs(r.Last.Id, "prop-place", 42, "Placed."); r.Panel.Tick();
        Assert.Null(r.Panel.OffersStep);                     // that is the next one to undo now

        Stop();
        r.Session.AnswerWith(700, "undo", "Would undo 2 changes.", new ShaperArgs().Set("steps", 2).Set("to", 40)); // journal 1: made
        r.Panel.Tick();
        Assert.Null(r.Panel.OffersStep);
        Stop();
        r.Refuse(901, "undo", RefusalCode.Base, "Someone else's base.", null);
        Assert.Null(r.Panel.OffersStep);
        Stop();
        Assert.True(r.Panel.StepHistory("redo"));
        Assert.Null(r.Panel.OffersStep);
    }

    [Fact]
    public void A_step_stopped_after_others_were_made_gets_it_too()
    {
        using var r = new Rig(card: "history");
        r.Session.AnswerWith(900, "undo", "Undid 1 change. The Flame Altar is protected.", Stopped(41).Set("steps", 1));
        r.Panel.Tick();
        Assert.Equal((41, null), (r.Panel.OffersStep!.Journal, r.Panel.OffersStep.Said));
    }

    [Fact]
    public void Nobody_else_and_no_older_server_leads_to_the_button()
    {
        using var player = new Rig(admin: false, card: "history");
        player.Refuse(900, "undo", RefusalCode.Protected, "No.", Stopped(41));
        Assert.Null(player.Panel.OffersStep);
        using var admin = new Rig(card: "history");
        admin.Refuse(900, "undo", RefusalCode.Protected, "No.", null);
        Assert.Null(admin.Panel.OffersStep);
    }

    /// <summary>The card says it over the button: the foot doesn't say it again, but keeps the room for its line.</summary>
    [Fact]
    public void The_reason_stands_once_on_the_history_card()
    {
        using var r = new Rig(card: "history");
        Assert.True(r.Panel.StepHistory("undo"));
        r.Refuse(r.Last.Id, "undo", RefusalCode.Protected, "The Flame Altar is protected. This change stays in your history.", Stopped(41));
        Assert.NotNull(r.Panel.OffersStep);
        Assert.Equal("", Foot(r));
        r.Session.AnswerAs(901, "set", 50, "Filled."); r.Panel.Tick(); // another change: the button goes, and the foot has it again
        Assert.Equal("The Flame Altar is protected.", Foot(r)); // without the button's name
    }

    // ---- a blueprint, and a change made with a key ----

    private static string AltarNo => ShaperLocale.Get("errors.protected.in_the_way_admin", "The Flame Altar");
    private static string AltarOf(string way, params object[] more) => ShaperLocale.Get("errors.protected.in_the_way_admin" + way, ["The Flame Altar", .. more]); // text-keys: errors.protected.in_the_way_admin_*
    private static void HoldBlueprint(Rig r) => typeof(ShaperPanel).GetMethod("HoldPlace", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(r.Panel, ["Shed", false]);
    private static void Click(Rig r, int x = 4)
    {
        r.Panel.ArmedTool!.Primary(new(new(x, 4, 4), false, default, false));
        r.Panel.Tick();
        Assert.Equal("paste", r.Last.Op);
    }

    [Fact]
    public void A_stopped_blueprint_gets_the_switch_on_its_own_card_and_stays_where_it_was_set_down()
    {
        using var r = new Rig(card: "blueprints");
        HoldBlueprint(r);
        Assert.False(r.Panel.BlueprintOffersProtected);      // nothing was stopped
        Click(r);
        Assert.False(r.WithProtected);
        var first = r.Last;
        r.Refuse(r.Last.Id, "paste", RefusalCode.Protected, AltarNo, null);
        Assert.Equal(AltarOf("_blueprint"), r.Panel.Message); // not "More options": the card has none
        Assert.True(r.Panel.BlueprintOffersProtected);
        Assert.False(r.Panel.BlueprintIncludesProtected);

        r.Panel.SetBlueprintProtected(true); r.Panel.Tick();
        Assert.True(r.Preview && r.WithProtected && r.Last.Id != first.Id);
        Assert.Equal(first.Args.Get("at"), r.Last.Args.Get("at"));
        r.Panel.SetBlueprintProtected(false); r.Panel.Tick(); // the preview with it goes, and the one without it is asked for
        Assert.True(r.Preview && !r.WithProtected);
        r.Panel.SetBlueprintProtected(true); r.Panel.Tick(); r.Ready();

        Assert.True(r.Panel.Apply());
        Assert.True(!r.Preview && r.WithProtected);
        Assert.False(r.Panel.BlueprintOffersProtected || r.Panel.BlueprintIncludesProtected); // for one change
        r.Session.AnswerAs(r.Last.Id, "paste", 5, "Placed."); r.Panel.Tick();
        Click(r, 9);
        Assert.False(r.WithProtected);
    }

    /// <summary>Picking Blueprints on the ring puts away what is in the hand: the switch the refusal named must still be there.</summary>
    [Fact]
    public void The_switch_waits_on_the_blueprints_card_for_the_next_blueprint()
    {
        using var r = new Rig(card: "blueprints");
        HoldBlueprint(r); Click(r);
        r.Refuse(r.Last.Id, "paste", RefusalCode.Protected, AltarNo, null);
        r.Panel.Close();
        Assert.True(r.Panel.OpenJob("blueprints"));
        Assert.Null(r.Panel.ArmedTool);
        Assert.True(r.Panel.BlueprintOffersProtected);
        int sent = r.Session.Sent.Count;
        r.Panel.SetBlueprintProtected(true); r.Panel.Tick();
        Assert.Equal(sent, r.Session.Sent.Count);            // nothing in the hand: nothing to ask for
        Assert.True(r.Panel.BlueprintIncludesProtected);
        HoldBlueprint(r); Click(r);
        Assert.True(r.Preview && r.WithProtected);
        r.Session.Grant = r.Session.Grant with { Admin = false }; r.Session.GrantChange(); r.Panel.Tick();
        Click(r, 9);
        Assert.False(r.WithProtected);                       // an admin no more
        Assert.False(r.Panel.BlueprintOffersProtected);
        r.Session.Grant = r.Session.Grant with { Admin = true }; r.Session.GrantChange(); r.Panel.Tick();
        Assert.False(r.Panel.BlueprintOffersProtected || r.Panel.BlueprintIncludesProtected); // and it isn't still there later
    }

    [Fact]
    public void A_blueprint_has_no_switch_for_a_player_or_when_it_is_fitted_to_the_ground()
    {
        using var player = new Rig(admin: false, card: "blueprints");
        HoldBlueprint(player); Click(player);
        string no = ShaperLocale.Get("errors.protected.in_the_way", "The Flame Altar");
        player.Refuse(player.Last.Id, "paste", RefusalCode.Protected, no, null);
        Assert.Equal(no, player.Panel.Message);
        Assert.False(player.Panel.BlueprintOffersProtected);

        using var fitted = new Rig(card: "blueprints");
        fitted.Panel.SetSiteFit(true);
        HoldBlueprint(fitted); Click(fitted);
        string elsewhere = ShaperLocale.Get("site.errors.protected_admin", "The Flame Altar");
        fitted.Refuse(fitted.Last.Id, "paste", RefusalCode.Protected, elsewhere, null);
        Assert.Equal(elsewhere, fitted.Panel.Message);
        Assert.False(fitted.Panel.BlueprintOffersProtected);
    }

    /// <summary>On for a blueprint, the switch goes with no other tool (a brush would keep it for every stroke), and what More options of
    /// another tool left on doesn't go with a blueprint: neither card shows the other's.</summary>
    [Fact]
    public void The_blueprints_switch_and_more_options_are_two()
    {
        using var r = new Rig(card: "blueprints");
        HoldBlueprint(r); Click(r);
        r.Refuse(r.Last.Id, "paste", RefusalCode.Protected, AltarNo, null);
        r.Panel.SetBlueprintProtected(true); r.Panel.Tick();
        Assert.True(r.WithProtected);
        foreach (string id in new[] { "ground.dig", "fill.clearcube", "copy.paste" })
        {
            Assert.True(r.Panel.Choose(id[..id.IndexOf('.')], id));
            Assert.False(r.Panel.DraftFor(r.Panel.CurrentVariant!).IncludeProtected, id);
        }

        using var other = new Rig(card: "fill");
        other.Panel.SetIncludeProtected(true);
        HoldBlueprint(other); Click(other);
        Assert.False(other.WithProtected);
        Assert.False(other.Panel.BlueprintOffersProtected);
        other.Refuse(other.Last.Id, "paste", RefusalCode.Protected, AltarNo, null);
        Assert.True(other.Panel.BlueprintOffersProtected);
        Assert.False(other.Panel.BlueprintIncludesProtected);
    }

    /// <summary>More options' switch is meant for one change; a brush picked while it was still on took it along for every stroke.</summary>
    [Theory]
    [InlineData("fill.clearcube", "ring")]
    [InlineData("shapes.sphere", "ring")]
    [InlineData("copy.paste", "ring")]
    [InlineData("ground.area.raise", "ring")]
    [InlineData("fill.clearcube", "card")]
    [InlineData("fill.clearcube", "side panel")]
    [InlineData("fill.clearcube", "number key")]
    [InlineData("ground.area.raise", "side switch")]
    [InlineData("fill.clearcube", "sample")]
    public void A_brush_starts_without_the_switch_that_was_on_for_another_tool(string tool, string way)
    {
        using var r = new Rig(card: "ground");
        Assert.True(r.Panel.Choose("ground", "ground.dig")); // the brush the Ground card remembers
        Assert.True(r.Panel.Choose(tool[..tool.IndexOf('.')], tool));
        r.Panel.SetIncludeProtected(true);
        Assert.True(r.Panel.DraftFor(r.Panel.CurrentVariant!).IncludeProtected);
        Assert.True(way switch
        {
            "ring" => r.Panel.Choose("ground", "ground.dig"),
            "card" => r.Panel.OpenJob("ground"),
            "side panel" => r.Panel.SidePick(false, 0),
            "number key" => r.Panel.JumpTo(3),
            "side switch" => r.Panel.SideSwitch(false),
            _ => r.Panel.ApplyTerrainSample(new(15, "Clay", "Ground", new(99), default)).Applied,
        });
        var brush = Assert.IsType<BrushDabTool>(r.Panel.ArmedTool);
        Assert.False(brush.IncludesProtected);
        Assert.False(r.Panel.DraftFor(r.Panel.CurrentVariant!).IncludeProtected);
        Assert.True(r.Panel.Choose(tool[..tool.IndexOf('.')], tool)); // and it isn't on again there
        Assert.False(r.Panel.DraftFor(r.Panel.CurrentVariant!).IncludeProtected);
    }

    [Fact]
    public void The_switch_turned_on_with_a_brush_stays_for_its_strokes_and_the_next_brush()
    {
        using var r = new Rig(card: "fill");
        Assert.True(r.Panel.Choose("ground", "ground.dig"));
        r.Panel.SetIncludeProtected(true);
        Assert.True(Assert.IsType<BrushDabTool>(r.Panel.ArmedTool).IncludesProtected);
        Assert.True(r.Panel.Choose("ground", "ground.smooth"));
        Assert.True(Assert.IsType<BrushDabTool>(r.Panel.ArmedTool).IncludesProtected);
        Assert.True(r.Panel.OpenJob("history"));
        Assert.True(r.Panel.OpenJob("ground"));
        Assert.True(Assert.IsType<BrushDabTool>(r.Panel.ArmedTool).IncludesProtected);
        r.Panel.SetIncludeProtected(false);
        Assert.False(Assert.IsType<BrushDabTool>(r.Panel.ArmedTool).IncludesProtected);
    }

    /// <summary>A typed //brush is its own tool: a sampled material doesn't bring the panel's switch along.</summary>
    [Fact]
    public void A_material_sampled_with_a_typed_brush_does_not_bring_the_switch()
    {
        using var r = new Rig(card: "fill");
        r.Panel.SetIncludeProtected(true);
        Assert.True(r.Panel.ArmTool(new("brush", Parameters: new Dictionary<string, string> { ["kind"] = "smooth", ["size"] = "3" })));
        r.Panel.ApplyTerrainSample(new(15, "Clay", "Ground", new(99), default));
        var brush = Assert.IsType<BrushDabTool>(r.Panel.ArmedTool);
        Assert.Equal("paint", brush.Settings["kind"]);
        Assert.False(brush.IncludesProtected);
        Assert.NotNull(r.Panel.BackFromSample());
        var back = Assert.IsType<BrushDabTool>(r.Panel.ArmedTool);
        Assert.Equal("smooth", back.Settings["kind"]);
        Assert.False(back.IncludesProtected);
    }

    /// <summary>Leaving Blueprints for another tool, or turning Fit it to the ground on, must not leave the Blueprints switch armed unseen
    /// (e.g. for a later blueprint placed from the side panel).</summary>
    [Fact]
    public void Leaving_blueprints_or_fitting_to_the_ground_turns_off_the_blueprints_switch()
    {
        using var r = new Rig(card: "blueprints");
        HoldBlueprint(r); Click(r);
        r.Refuse(r.Last.Id, "paste", RefusalCode.Protected, AltarNo, null);
        r.Panel.SetBlueprintProtected(true); r.Panel.Tick();
        Assert.True(r.Panel.BlueprintIncludesProtected);

        Assert.True(r.Panel.Choose("ground", "ground.dig"));
        Assert.False(r.Panel.BlueprintIncludesProtected);
        Assert.True(r.Panel.BlueprintOffersProtected); // still offered unticked on Blueprints until a change is made
        HoldBlueprint(r); Click(r);
        Assert.False(r.WithProtected);

        r.Panel.SetBlueprintProtected(true); r.Panel.Tick();
        Assert.True(r.Panel.BlueprintIncludesProtected);
        Assert.True(r.Panel.OpenJob("history"));
        Assert.False(r.Panel.BlueprintIncludesProtected);

        Assert.True(r.Panel.OpenJob("blueprints"));
        r.Panel.SetBlueprintProtected(true); r.Panel.Tick();
        Assert.True(r.Panel.BlueprintIncludesProtected);
        r.Panel.SetSiteFit(true);
        Assert.False(r.Panel.BlueprintOffersProtected);
        Assert.False(r.Panel.BlueprintIncludesProtected);
        r.Panel.SetSiteFit(false);
        Assert.True(r.Panel.BlueprintOffersProtected);
        Assert.False(r.Panel.BlueprintIncludesProtected);
        HoldBlueprint(r); Click(r);
        Assert.False(r.WithProtected);
    }

    /// <summary>Right-clicking after a refused blueprint clears its spot, so ticking the switch later doesn't re-stage where it was abandoned.</summary>
    [Fact]
    public void Right_click_after_a_refused_blueprint_clears_its_spot()
    {
        using var r = new Rig(card: "blueprints");
        HoldBlueprint(r); Click(r);
        r.Refuse(r.Last.Id, "paste", RefusalCode.Protected, AltarNo, null);
        Assert.True(r.Panel.ArmedTool!.Secondary(new(new(4, 4, 4), false, default, false)));
        int sent = r.Session.Sent.Count;
        r.Panel.SetBlueprintProtected(true); r.Panel.Tick();
        Assert.Equal(sent, r.Session.Sent.Count);
        Click(r, 9);
        Assert.True(r.Preview && r.WithProtected);
    }

    [Fact]
    public void A_blueprint_fitted_to_the_ground_goes_without_a_switch_that_was_on()
    {
        using var r = new Rig(card: "blueprints");
        HoldBlueprint(r); Click(r);
        r.Refuse(r.Last.Id, "paste", RefusalCode.Protected, AltarNo, null);
        r.Panel.SetBlueprintProtected(true); r.Panel.Tick();
        r.Panel.SetBlueprintFit(true);
        Assert.False(r.Panel.BlueprintOffersProtected);
        Click(r);
        Assert.False(r.WithProtected);
        // the server's general words, for a zone that came after the preview: they name a switch no card has now
        r.Refuse(r.Last.Id, "paste", RefusalCode.Protected, AltarNo, null);
        Assert.Equal(ShaperLocale.Get("site.errors.protected_admin", "The Flame Altar"), r.Panel.Message);
    }

    /// <summary>Its change can be refused after the blueprint was put away: it was a blueprint all the same.</summary>
    [Fact]
    public void A_blueprint_s_change_that_is_refused_after_it_was_put_away_names_its_card()
    {
        using var r = new Rig(card: "blueprints");
        HoldBlueprint(r); Click(r); r.Ready();
        Assert.True(r.Panel.Apply());
        uint change = r.Last.Id;                             // the card asks for its lists after it
        Assert.True(r.Panel.OpenJob("blueprints"));
        Assert.Null(r.Panel.ArmedTool);
        r.Refuse(change, "paste", RefusalCode.Protected, AltarNo, null);
        Assert.Equal(AltarOf("_blueprint"), r.Panel.Message);
        Assert.True(r.Panel.BlueprintOffersProtected);
    }

    [Theory]
    [InlineData("set", "0", "area", "tools.fill.name", "tools.fill.variants.excavate")]   // the Delete key
    [InlineData("set", "0", "fill", "tools.fill.name", "tools.fill.variants.excavate")]   // Fill's own options would fill
    [InlineData("cut", null, "area", "tools.copy.name", "tools.copy.variants.cut")]       // Ctrl+X
    public void A_change_made_with_a_key_names_the_tool_whose_card_has_the_switch(string op, string? material, string card, string job, string tool)
    {
        using var r = new Rig(card: card);
        Assert.True(r.Panel.Stage(new PanelDraft(op, Parameters: material is null ? null : new Dictionary<string, string> { ["material"] = material })));
        r.Refuse(r.Last.Id, op, RefusalCode.Protected, AltarNo, null);
        Assert.Equal(AltarOf("_tool", $"{ShaperLocale.Get(job)} > {ShaperLocale.Get(tool)}"), r.Panel.Message); // text-keys: tools.*.name, tools.*.variants.*
        Assert.False(r.Panel.BlueprintOffersProtected);
    }

    [Fact]
    public void A_tool_s_own_card_says_more_options()
    {
        using var r = new Rig(card: "copy");
        Assert.True(r.Panel.Choose("copy", "copy.cut"));
        r.Panel.Tick(); r.Wait(300); r.Panel.Tick();
        Assert.Equal("cut", r.Last.Op);
        r.Refuse(r.Last.Id, "cut", RefusalCode.Protected, AltarNo, null);
        Assert.Equal(AltarNo, r.Panel.Message);
    }

    // ---- the words ----

    [Theory]
    [InlineData("en")]
    [InlineData("ko-kr")]
    public void The_refusals_name_the_switch_and_the_button_as_the_cards_do(string language)
    {
        string name = $"\"{ShaperLocale.In(language, "panel.options.include_protected")}\"";
        Assert.Contains(name, ShaperLocale.In(language, "props.refusals.area_protected_admin_card"));
        Assert.Contains(name, ShaperLocale.In(language, "errors.protected.in_the_way_admin_card"));
        foreach (string key in new[] { "props.refusals.area_protected_admin_card", "errors.protected.in_the_way_admin_card" })
            Assert.DoesNotContain(ShaperLocale.In(language, "panel.options.more"), ShaperLocale.In(language, key)); // those cards have none
        string blueprint = ShaperLocale.In(language, "errors.protected.in_the_way_admin_blueprint"), tool = ShaperLocale.In(language, "errors.protected.in_the_way_admin_tool");
        Assert.Contains(name, blueprint); Assert.Contains(name, tool);
        Assert.Contains(ShaperLocale.In(language, "tools.blueprints.name"), blueprint);
        Assert.DoesNotContain(ShaperLocale.In(language, "panel.options.more"), blueprint);
        Assert.Contains($"\"{ShaperLocale.In(language, "panel.options.more")}\"", tool);
    }

    [Fact]
    public void The_panel_puts_its_own_way_in_the_place_of_what_to_type()
    {
        string server = "The Flame Altar is protected. To do it anyway, type /sh undo -p. This change stays in your history.";
        var undo = AnywayWords.Local(new ShaperRefusal(1, "undo", RefusalCode.Protected, server, Data: Stopped(41)));
        Assert.Equal("The Flame Altar is protected. To do it anyway, press \"Undo it anyway\" on the History card. This change stays in your history.", undo.Text);
        Assert.Equal(undo.Text, ShaperToasts.Words(undo)); // said once
        var redo = AnywayWords.Local(new ShaperResult(1, "redo", true, 1, 1, "Redid 1. To do it anyway, type /sh redo -p.", Stopped(41, "redo")));
        Assert.Equal("Redid 1. To do it anyway, press \"Redo it anyway\" on the History card.", redo.Text);

        string card = ShaperLocale.Get("props.refusals.area_protected_admin_card");
        Assert.Equal(card, AnywayWords.Local(new ShaperRefusal(1, "prop-move", RefusalCode.WorldRefused, Zone, Data: Mark)).Text);
        string way = ShaperLocale.Get("errors.protected.in_the_way_admin", "The Flame Altar (about 3 m north)");
        Assert.Equal(ShaperLocale.Get("errors.protected.in_the_way_admin_card", "The Flame Altar (about 3 m north)"),
            AnywayWords.Local(new ShaperRefusal(1, "prop-delete", RefusalCode.Protected, way)).Text);

        // everything else stays as the server wrote it
        Assert.Equal(way, AnywayWords.Local(new ShaperRefusal(1, "set", RefusalCode.Protected, way)).Text);
        Assert.Equal(Zone, AnywayWords.Local(new ShaperRefusal(1, "prop-move", RefusalCode.WorldRefused, Zone)).Text);
        Assert.Equal(server, AnywayWords.Local(new ShaperRefusal(1, "undo", RefusalCode.Protected, server)).Text);
    }
}
