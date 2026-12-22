using System.Reflection;
using Kiln;
using Kiln.TestKit;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>1.5.1 (AlphaNovaLight): R, M and Q+wheel on a blueprint placed from the Blueprints panel. The placement is the
/// armed Paste tool's frozen preview; R and M turn the server clipboard, so the preview has to be built again from the
/// turned clipboard (Enter would otherwise place the old, unturned plan), and Q+wheel moves the preview at once.</summary>
public sealed class PasteTurnKeysTests
{
    private static readonly ShaperToolClick Aim = new(new(5, 1, 5), false, KeyMods.None, false);

    private static (PanelSessionTests.Session Session, ShaperPanel Panel, IShaperTool Tool) PlacedBlueprint(Func<long>? clock = null)
    {
        var session = new PanelSessionTests.Session();
        var panel = clock is null ? new ShaperPanel(session) : new ShaperPanel(session) { Clock = clock };
        // The Blueprints card's "Place it" once the blueprint is in the clipboard.
        typeof(ShaperPanel).GetMethod("ArmPlace", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(panel, ["house"]);
        var tool = Assert.IsAssignableFrom<IShaperTool>(panel.ArmedTool);
        tool.Primary(Aim);
        var preview = Assert.Single(session.Sent);
        Assert.Equal("paste", preview.Op);
        Assert.True(preview.Flags.HasFlag(RequestFlags.Preview));
        Ready(session, panel, preview.Id);
        return (session, panel, tool);
    }

    private static void Ready(PanelSessionTests.Session session, ShaperPanel panel, uint id)
    {
        session.Surface(id, 1);
        session.Answer(id, data: new ShaperArgs().Set("preview.token", "plan-" + id));
        panel.Tick();
        Assert.Equal(PreviewPhase.Ready, panel.State.Phase);
    }

    [Fact]
    public void Turning_the_clipboard_previews_a_placed_blueprint_again_at_the_same_spot_and_a_click_there_applies_it()
    {
        long now = 1_000;
        var (session, panel, tool) = PlacedBlueprint(() => now);
        using var _ = panel;
        Assert.True(panel.ClipboardTurned());
        Assert.Equal(2, session.Sent.Count);
        var again = session.Sent[1];
        Assert.Equal("paste", again.Op);
        Assert.True(again.Flags.HasFlag(RequestFlags.Preview));
        Assert.Equal("5,1,5", again.Args.GetString("at"));
        Assert.False(again.Args.Has("preview.token"));
        Assert.Equal(again.Id, panel.State.PreviewId);
        Ready(session, panel, again.Id);
        now += ShaperPanel.SeenMs;
        // Still the tool's own preview: the second click on the spot places the turned blueprint with the new plan.
        tool.Primary(Aim);
        Assert.Equal(3, session.Sent.Count);
        Assert.False(session.Sent[2].Flags.HasFlag(RequestFlags.Preview));
        Assert.Equal("plan-" + again.Id, session.Sent[2].Args.GetString("preview.token"));
        Assert.Equal("5,1,5", session.Sent[2].Args.GetString("at"));
    }

    [Fact]
    public void Q_wheel_moves_a_placed_blueprint_preview_up_at_once_and_the_click_on_the_aim_applies_it()
    {
        long now = 1_000;
        var (session, panel, tool) = PlacedBlueprint(() => now);
        using var _ = panel;
        Assert.True(tool.TryWheel(2, KeyMods.None, vertical: true));
        Assert.Equal(2, session.Sent.Count);
        Assert.True(session.Sent[1].Flags.HasFlag(RequestFlags.Preview));
        Assert.Equal("5,3,5", session.Sent[1].Args.GetString("at"));
        Ready(session, panel, session.Sent[1].Id);
        now += ShaperPanel.SeenMs;
        tool.Primary(Aim); // the same aim, with the lift: the preview's spot
        Assert.Equal(3, session.Sent.Count);
        Assert.False(session.Sent[2].Flags.HasFlag(RequestFlags.Preview));
        Assert.Equal("5,3,5", session.Sent[2].Args.GetString("at"));
    }

    [Fact]
    public void With_no_paste_preview_showing_a_turn_rebuilds_nothing_and_Q_wheel_only_moves_the_next_click()
    {
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        typeof(ShaperPanel).GetMethod("ArmPlace", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(panel, ["house"]);
        var tool = panel.ArmedTool!;
        Assert.False(panel.ClipboardTurned());
        Assert.True(tool.TryWheel(1, KeyMods.None, vertical: true));
        Assert.Empty(session.Sent);
        tool.Primary(Aim);
        Assert.Equal("5,2,5", Assert.Single(session.Sent).Args.GetString("at"));
        // A preview of something else (a shape) is not rebuilt by a clipboard turn.
        Assert.True(panel.ArmTool(new("sphere", Parameters: new Dictionary<string, string> { ["radius"] = "2" }), "Ball"));
        panel.ArmedTool!.Primary(Aim);
        Assert.Equal(2, session.Sent.Count);
        Assert.False(panel.ClipboardTurned());
        Assert.Equal(2, session.Sent.Count);
    }

    [Fact]
    public void A_staged_Ctrl_V_paste_preview_in_the_panel_is_staged_again_after_a_turn()
    {
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        Assert.True(panel.Stage(new("paste", Seed: 9)));
        Ready(session, panel, 1);
        Assert.True(panel.ClipboardTurned());
        Assert.Equal(2, session.Sent.Count);
        Assert.Equal("paste", session.Sent[1].Op);
        Assert.True(session.Sent[1].Flags.HasFlag(RequestFlags.Preview));
        Assert.Equal(9, session.Sent[1].Seed);
    }

    [Fact]
    public void R_and_M_answers_rebuild_the_panel_paste_preview()
    {
        long now = 1_000;
        Client((client, transport, panel) =>
        {
            Press(client, ShaperInput.R);
            var turn = Assert.Single(transport.Requests);
            Assert.Equal("rotate", turn.Op);
            Assert.True(client.ClipboardTurnPending);
            panel.Rebuilds = true;
            client.OnResult(new(turn.Id, "rotate", true, 0, 0, "Turn: the copied blueprint is ready.", ShaperArgs.Empty));
            Assert.Equal(1, panel.Turned);
            Assert.False(client.ClipboardTurnPending);

            now += 500;
            Press(client, ShaperInput.M);
            var mirror = transport.Requests[^1];
            Assert.Equal("flip", mirror.Op);
            panel.Rebuilds = false;   // no paste preview on screen: the server's answer shows as an info toast instead
            client.OnResult(new(mirror.Id, "flip", true, 0, 0, "Mirror: the copied blueprint is ready.", ShaperArgs.Empty));
            Assert.Equal(2, panel.Turned);

            // A refused turn, or an answer to something else, rebuilds nothing.
            now += 500;
            Press(client, ShaperInput.R);
            client.OnRefusal(new(transport.Requests[^1].Id, "rotate", RefusalCode.Busy, "Busy."));
            client.OnResult(new(transport.Requests[^1].Id, "rotate", true, 0, 0, "late", ShaperArgs.Empty));
            now += 5_000;
            client.SettleTurns();
            Assert.Equal(2, panel.Turned);
            Assert.False(client.ClipboardTurnPending);
        }, clock: () => now);
    }

    [Fact]
    public void Without_a_panel_a_staged_Ctrl_V_preview_is_previewed_again_after_R_and_Enter_uses_the_new_plan() => Client((client, transport, _) =>
    {
        Hotkey(client, ShaperHotkeys.Map(ShaperInput.V, KeyMods.Ctrl));
        var first = Assert.Single(transport.Requests);
        client.OnResult(new(first.Id, "paste", true, 0, 0, "Ready.", new ShaperArgs().Set("preview.token", "old-plan")));
        Press(client, ShaperInput.R);
        var turn = transport.Requests[^1];
        client.OnResult(new(turn.Id, "rotate", true, 0, 0, "Turned.", ShaperArgs.Empty));
        var again = transport.Requests[^1];
        Assert.Equal(3, transport.Requests.Count);
        Assert.Equal("paste", again.Op);
        Assert.True((again.Flags & RequestFlags.Preview) != 0);
        Assert.False(again.Args.Has("preview.token"));
        Assert.Equal(first.Seed, again.Seed);
        client.OnResult(new(again.Id, "paste", true, 0, 0, "Ready.", new ShaperArgs().Set("preview.token", "turned-plan")));
        typeof(ShaperClient).GetMethod("ApplyStaged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(client, null);
        Assert.Equal("turned-plan", transport.Requests[^1].Args.GetString("preview.token"));
    }, withPanel: false);

    /// <summary>1.5.1: <c>//rotate</c> or <c>//flip</c> typed in chat: the server sends the command's answer to the client too
    /// (<see cref="KilnShaper.Ops.ClipboardOperation.TurnedKey"/>), and a staged paste preview is built again as after R.</summary>
    [Fact]
    public void A_turn_typed_in_chat_previews_a_staged_paste_again() => Client((client, transport, _) =>
    {
        var first = StagedPaste(client, transport);
        int sent = transport.Requests.Count;
        client.OnResult(new(0x8000_0001u, "rotate", true, 0, 0, "Turn: the copied blueprint is ready.",
            new ShaperArgs().Set(KilnShaper.Ops.ClipboardOperation.TurnedKey, 1)));
        Assert.Equal(sent + 1, transport.Requests.Count);
        var again = transport.Requests[^1];
        Assert.Equal("paste", again.Op);
        Assert.True((again.Flags & RequestFlags.Preview) != 0);
        Assert.False(again.Args.Has("preview.token"));
        Assert.Equal(first.Seed, again.Seed);
        // The new preview, once ready, is what Enter places.
        client.OnResult(new(again.Id, "paste", true, 0, 0, "Ready.", new ShaperArgs().Set("preview.token", "turned-plan")));
        typeof(ShaperClient).GetMethod("ApplyStaged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(client, null);
        Assert.Equal("turned-plan", transport.Requests[^1].Args.GetString("preview.token"));
    }, withPanel: false);

    [Fact]
    public void A_turn_typed_in_chat_rebuilds_the_panel_paste_preview_and_an_answer_without_the_mark_does_not() => Client((client, transport, panel) =>
    {
        panel.Rebuilds = true;
        client.OnResult(new(0x8000_0002u, "set", true, 0, 0, "Done.", ShaperArgs.Empty));
        Assert.Equal(0, panel.Turned);
        client.OnResult(new(0x8000_0003u, "flip", true, 0, 0, "Mirror: the copied blueprint is ready.",
            new ShaperArgs().Set(KilnShaper.Ops.ClipboardOperation.TurnedKey, 1)));
        Assert.Equal(1, panel.Turned);
        Assert.False(client.ClipboardTurnPending);
    });

    [Fact]
    public void The_stager_only_restages_a_paste()
    {
        var sent = new List<string>();
        var stager = new HotkeyStager((op, args, flags, selection, seed) => { sent.Add(op); return (uint)sent.Count; });
        Assert.False(stager.Restage());
        stager.Stage("cut", new(), null, 1);
        Assert.False(stager.Restage());
        Assert.Single(sent);
    }

    [Fact]
    public void Enter_and_a_click_wait_while_a_turn_is_on_its_way_and_the_old_plan_is_never_placed()
    {
        var (session, panel, tool) = PlacedBlueprint();
        using var _ = panel;
        var said = new List<string>();
        panel.Say = said.Add;
        session.ClipboardTurnPending = true;     // R was pressed, the server has not answered
        Assert.False(panel.Apply());
        tool.Primary(Aim);                        // the click on the preview's own spot would place it
        Assert.Single(session.Sent);
        Assert.Equal(PreviewPhase.Ready, panel.State.Phase);
        Assert.Equal(ShaperLocale.Get("toasts.preview_not_ready"), Assert.Single(said)); // audit-ring: both at once say it once
        // The turn was refused (nothing changed): the preview was never out of date, and Enter places it.
        session.ClipboardTurnPending = false;
        Assert.True(panel.Apply());
        Assert.Equal("plan-1", session.Sent[1].Args.GetString("preview.token"));
    }

    [Fact]
    public void A_turn_on_its_way_holds_a_Ctrl_V_paste_preview_but_no_other_preview()
    {
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        panel.SetGrid(.5, default);
        Assert.True(panel.Stage(new("paste", Seed: 9)));
        Ready(session, panel, 1);
        session.ClipboardTurnPending = true;
        Assert.False(panel.Apply());
        Assert.Single(session.Sent);
        Assert.True(panel.Stage(new("set", Seed: 4)));
        Ready(session, panel, 2);
        Assert.True(panel.Apply());               // R and M change the clipboard, not a fill
        Assert.Equal("set", session.Sent[^1].Op);
    }

    [Fact]
    public void Q_wheel_asks_for_a_moved_preview_at_most_every_350_ms_and_Enter_waits_for_the_last_move()
    {
        long now = 1_000;
        var (session, panel, tool) = PlacedBlueprint(() => now);
        using var _ = panel;
        Assert.True(tool.TryWheel(1, KeyMods.None, vertical: true));
        Assert.Equal(2, session.Sent.Count);                       // the first notch is asked for at once
        Assert.Equal("5,2,5", session.Sent[1].Args.GetString("at"));
        Ready(session, panel, session.Sent[1].Id);

        now += 100;                                                // a fast wheel: three more notches
        Assert.True(tool.TryWheel(1, KeyMods.None, vertical: true));
        Assert.True(tool.TryWheel(1, KeyMods.None, vertical: true));
        Assert.True(tool.TryWheel(2, KeyMods.None, vertical: true));
        panel.Tick();
        Assert.Equal(2, session.Sent.Count);                       // nothing asked yet
        Assert.False(panel.Apply());                               // and the preview at the old height is not placed
        Assert.Equal(2, session.Sent.Count);
        now += 249;
        panel.Tick();
        Assert.Equal(2, session.Sent.Count);                       // still inside the gap since the first move
        now += 1;
        panel.Tick();
        Assert.Equal(3, session.Sent.Count);                       // one request for where the wheel stopped
        Assert.True(session.Sent[2].Flags.HasFlag(RequestFlags.Preview));
        Assert.Equal("5,6,5", session.Sent[2].Args.GetString("at"));
        Ready(session, panel, session.Sent[2].Id);
        panel.Tick();
        Assert.Equal(3, session.Sent.Count);
        Assert.True(panel.Apply());
        Assert.Equal("plan-3", session.Sent[3].Args.GetString("preview.token"));
        Assert.Equal("5,6,5", session.Sent[3].Args.GetString("at"));
    }

    [Fact]
    public void Q_wheel_back_to_the_height_of_the_preview_asks_for_nothing()
    {
        long now = 1_000;
        var (session, panel, tool) = PlacedBlueprint(() => now);
        using var _ = panel;
        tool.TryWheel(1, KeyMods.None, vertical: true);
        Ready(session, panel, session.Sent[1].Id);
        now += 100;
        tool.TryWheel(2, KeyMods.None, vertical: true);
        tool.TryWheel(-2, KeyMods.None, vertical: true);
        now += 1_000;
        panel.Tick();
        Assert.Equal(2, session.Sent.Count);
        Assert.True(panel.Apply());
        Assert.Equal("5,2,5", session.Sent[2].Args.GetString("at"));
    }

    [Fact]
    public void Q_wheel_keeps_the_lift_within_256_cells_and_a_move_the_server_refuses_puts_the_preview_away()
    {
        long now = 1_000;
        var (session, panel, tool) = PlacedBlueprint(() => now);
        using var _ = panel;
        Assert.True(tool.TryWheel(int.MaxValue, KeyMods.None, vertical: true));
        Assert.Equal("5,257,5", session.Sent[1].Args.GetString("at"));   // 1 + 256, never more
        now += 1_000;
        Assert.True(tool.TryWheel(50, KeyMods.None, vertical: true));    // already at the top: nothing to move
        panel.Tick();
        Assert.Equal(2, session.Sent.Count);
        // The server won't preview there (a zone, the world's top): the same words as a click there, and the preview is gone.
        session.Refuse(session.Sent[1].Id, RefusalCode.Base, "You cannot build here.");
        panel.Tick();
        Assert.Equal(PreviewPhase.Empty, panel.State.Phase);
        Assert.Equal("You cannot build here.", panel.Message);
    }

    [Fact]
    public void A_turn_and_a_wheel_lift_that_are_both_waiting_rebuild_the_preview_once_at_the_lifted_spot()
    {
        long now = 1_000;
        var (session, panel, tool) = PlacedBlueprint(() => now);
        using var _ = panel;
        tool.TryWheel(1, KeyMods.None, vertical: true);
        Ready(session, panel, session.Sent[1].Id);
        now += 100;
        tool.TryWheel(2, KeyMods.None, vertical: true);          // waits for the gap
        Assert.True(panel.ClipboardTurned());                   // the turn's rebuild takes the new height too
        Assert.Equal(3, session.Sent.Count);
        Assert.Equal("5,4,5", session.Sent[2].Args.GetString("at"));
        now += 1_000;
        panel.Tick();
        Assert.Equal(3, session.Sent.Count);                     // the lift is not asked for a second time
    }

    [Fact]
    public void Enter_right_after_R_waits_for_the_new_plan_and_then_places_it() => Client((client, transport, _) =>
    {
        StagedPaste(client, transport);
        Press(client, ShaperInput.R);
        var turn = transport.Requests[^1];
        Assert.True(client.ClipboardTurnPending);
        int sent = transport.Requests.Count;
        Enter(client);                                          // before the server answers
        Assert.Equal(sent, transport.Requests.Count);            // the old plan was not placed
        client.OnResult(Turned(turn));
        Assert.False(client.ClipboardTurnPending);
        var again = transport.Requests[^1];
        Assert.Equal(sent + 1, transport.Requests.Count);
        Assert.True((again.Flags & RequestFlags.Preview) != 0);
        Enter(client);                                          // the new preview is still on its way
        Assert.Equal(sent + 1, transport.Requests.Count);
        client.OnResult(new(again.Id, "paste", true, 0, 0, "Ready.", new ShaperArgs().Set("preview.token", "turned-plan")));
        Enter(client);
        Assert.Equal(sent + 2, transport.Requests.Count);
        Assert.Equal("turned-plan", transport.Requests[^1].Args.GetString("preview.token"));
        Assert.False((transport.Requests[^1].Flags & RequestFlags.Preview) != 0);
    }, withPanel: false);

    [Fact]
    public void Two_quick_turns_rebuild_once_after_the_last_answer_whatever_order_the_answers_come_in() => Client((client, transport, _) =>
    {
        StagedPaste(client, transport);
        Press(client, ShaperInput.R);
        var first = transport.Requests[^1];
        Press(client, ShaperInput.R);
        var second = transport.Requests[^1];
        client.OnResult(Turned(second));                        // the later one is answered first
        Assert.True(client.ClipboardTurnPending);
        Assert.Equal(1, Previews(transport));                   // no rebuild between the turns
        Enter(client);
        Assert.Equal(3, transport.Requests.Count);
        client.OnResult(Turned(first));
        Assert.False(client.ClipboardTurnPending);
        Assert.Equal(2, Previews(transport));                   // one rebuild for both
        Assert.Equal(4, transport.Requests.Count);
    }, withPanel: false);

    [Fact]
    public void A_refused_turn_leaves_the_preview_and_its_plan_alone_and_one_refusal_among_turns_does_not_stop_the_rebuild() => Client((client, transport, _) =>
    {
        StagedPaste(client, transport);
        Press(client, ShaperInput.R);
        var refused = transport.Requests[^1];
        client.OnRefusal(new(refused.Id, "rotate", RefusalCode.Busy, "Busy."));
        Assert.False(client.ClipboardTurnPending);
        Assert.Equal(1, Previews(transport));                   // the clipboard did not change: nothing to rebuild
        Enter(client);
        Assert.Equal("old-plan", transport.Requests[^1].Args.GetString("preview.token"));   // so the shown plan is still right

        StagedPaste(client, transport, "second-plan");
        Press(client, ShaperInput.R);
        var ok = transport.Requests[^1];
        Press(client, ShaperInput.M);
        var no = transport.Requests[^1];
        client.OnRefusal(new(no.Id, "flip", RefusalCode.Busy, "Busy."));
        Assert.True(client.ClipboardTurnPending);
        client.OnResult(Turned(ok));
        Assert.Equal(3, Previews(transport));                   // the turn that went through is rebuilt
    }, withPanel: false);

    [Fact]
    public void Turns_rebuild_at_most_every_350_ms_and_Enter_waits_meanwhile()
    {
        long now = 1_000;
        Client((client, transport, _) =>
        {
            StagedPaste(client, transport);
            Press(client, ShaperInput.R);
            client.OnResult(Turned(transport.Requests[^1]));
            Assert.Equal(2, Previews(transport));               // the first turn is rebuilt at once
            now += 100;
            Press(client, ShaperInput.R);
            client.OnResult(Turned(transport.Requests[^1]));
            Assert.Equal(2, Previews(transport));               // the next one waits for the gap
            Assert.True(client.ClipboardTurnPending);
            int sent = transport.Requests.Count;
            Enter(client);
            Assert.Equal(sent, transport.Requests.Count);
            now += 249;
            client.SettleTurns();
            Assert.Equal(2, Previews(transport));
            now += 1;
            client.SettleTurns();
            Assert.Equal(3, Previews(transport));
            Assert.False(client.ClipboardTurnPending);
        }, withPanel: false, clock: () => now);
    }

    [Fact]
    public void A_turn_whose_answer_never_comes_stops_holding_Enter_after_ten_seconds()
    {
        long now = 1_000;
        Client((client, transport, _) =>
        {
            StagedPaste(client, transport);
            Press(client, ShaperInput.R);
            now += ShaperClient.TurnWaitMs;
            client.SettleTurns();
            Assert.True(client.ClipboardTurnPending);
            now += 1;
            client.SettleTurns();
            Assert.False(client.ClipboardTurnPending);
            Enter(client);
            Assert.Equal("old-plan", transport.Requests[^1].Args.GetString("preview.token"));
        }, withPanel: false, clock: () => now);
    }

    [Fact]
    public void An_answer_after_the_preview_was_dropped_rebuilds_nothing_and_says_so_instead() => Client((client, transport, _) =>
    {
        StagedPaste(client, transport);
        Press(client, ShaperInput.R);
        var turn = transport.Requests[^1];
        client.OnSelection(new(7, null, null, null, 0));        // a new selection drops the staged preview
        client.OnResult(Turned(turn));
        Assert.Equal(1, Previews(transport));
        Assert.False(client.ClipboardTurnPending);
        Enter(client);                                           // nothing staged: no request
        Assert.Equal(2, transport.Requests.Count);
    }, withPanel: false);

    [Fact]
    public void Two_quick_turns_with_a_panel_rebuild_its_preview_once() => Client((client, transport, panel) =>
    {
        panel.Rebuilds = true;
        Press(client, ShaperInput.R);
        var first = transport.Requests[^1];
        Press(client, ShaperInput.M);
        var second = transport.Requests[^1];
        client.OnResult(Turned(first));
        Assert.Equal(0, panel.Turned);
        client.OnResult(Turned(second));
        Assert.Equal(1, panel.Turned);
    });

    private static void Press(ShaperClient client, uint code) => Hotkey(client, ShaperHotkeys.Map(code, KeyMods.None));

    private static void Hotkey(ShaperClient client, Hotkey key) =>
        typeof(ShaperClient).GetMethod("Hotkey", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(client, [key]);

    private static void Client(Action<ShaperClient, Transport, TurnPanel> test, bool withPanel = true, Func<long>? clock = null)
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var transport = new Transport();
            var panel = new TurnPanel();
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "paste-turn-keys-" + (withPanel ? "panel" : "none"));
            clock ??= () => Environment.TickCount64;
            using var client = withPanel
                ? new ShaperClient(null!, transport, config) { TestPanel = panel, Say = _ => { }, Post = a => a(), Clock = clock }
                : new ShaperClient(null!, transport, config) { Say = _ => { }, Post = a => a(), Clock = clock };
            test(client, transport, panel);
        });
    }

    /// <summary>Ctrl+V without a panel: the staged paste asks for its preview, which comes back ready with a plan.</summary>
    private static ShaperRequest StagedPaste(ShaperClient client, Transport transport, string plan = "old-plan")
    {
        Hotkey(client, ShaperHotkeys.Map(ShaperInput.V, KeyMods.Ctrl));
        var preview = transport.Requests[^1];
        Assert.Equal("paste", preview.Op);
        client.OnResult(new(preview.Id, "paste", true, 0, 0, "Ready.", new ShaperArgs().Set("preview.token", plan)));
        return preview;
    }

    private static void Enter(ShaperClient client) =>
        typeof(ShaperClient).GetMethod("ApplyStaged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(client, null);

    private static ShaperResult Turned(ShaperRequest turn) => new(turn.Id, turn.Op, true, 0, 0, "Turned.", ShaperArgs.Empty);

    private static int Previews(Transport transport) =>
        transport.Requests.Count(r => r.Op == "paste" && (r.Flags & RequestFlags.Preview) != 0);

    private sealed class TurnPanel : IShaperPanel
    {
        public bool Rebuilds;
        public int Turned;
        public bool IsOpen => false;
        public bool ClipboardTurned() { Turned++; return Rebuilds; }
        public void Start() { }
        public void SetLibraryDirectory(string path) { }
        public void Tick() { }
        public void Toggle() { }
        public void Apply() { }
        public void Drop() { }
        public void Dispose() { }
    }

    private sealed class Transport : IShaperTransport
    {
        public bool CanSend => true;
        public List<ShaperRequest> Requests { get; } = [];
        public void Hello(ShaperHello hello) { }
        public void Request(ShaperRequest request) => Requests.Add(request);
        public void Cancel(uint id) { }
    }
}
