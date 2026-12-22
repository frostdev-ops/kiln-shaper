using Kiln;
using Kiln.TestKit;
using KilnShaper.Client;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>panel-fix review: Shaper mode's client wiring, driven through ShaperClient's test hooks (a fake tool-input
/// session, inline posts, the hint board, the toast and alert hooks, a clock).</summary>
public sealed class ShaperModeWiringTests
{
    private const uint Tab = ShaperInput.Tab, Esc = ShaperInput.Escape;

    private sealed class FakeInput(ToolInputOptions options, bool ok, string? reason) : IModeInput
    {
        public ToolInputOptions Options { get; } = options;
        public bool Ok { get; } = ok;
        public string? Reason { get; } = reason;
        public bool Active { get; private set; } = ok;
        public HashSet<uint> Down { get; } = [];
        public bool IsDown(uint code) => Active && Down.Contains(code);
        public bool Owns(uint key) => Options.Keys.Contains(key);

        /// <summary>Kiln ends it (a game menu, death, a world change): the hold goes, then OnEnd.</summary>
        public void EndBy(ToolInputEnd why)
        {
            if (!Active) return;
            Active = false;
            Down.Clear();
            Options.OnEnd?.Invoke(why);
        }

        public void Dispose() => EndBy(ToolInputEnd.Closed);

        public void Press(uint key) { Down.Add(key); Options.OnKey!(new KeyPress(key, 0, KeyMods.None, true, false, false, false)); }

        public void Release(uint key) { Down.Remove(key); Options.OnKey!(new KeyPress(key, 0, KeyMods.None, false, false, false, false)); }
    }

    private sealed class FakePanel : IShaperPanel
    {
        public bool IsOpen { get; set; }
        public int TabUps { get; private set; }
        public List<bool> Modes { get; } = [];
        public List<EscapeStep> Ahead { get; } = [];
        public void Start() { }
        public void SetLibraryDirectory(string path) { }
        public void Tick() { }
        public void Toggle() => IsOpen = !IsOpen;
        public void Apply() { }
        public void Drop() { }
        public void TabDown() => IsOpen = true;          // the ring opens held, and the card with it
        public void TabUp() => TabUps++;
        public void ModeChanged(bool on) { Modes.Add(on); if (!on) IsOpen = false; }
        public void EscapeAhead(EscapeStep step) => Ahead.Add(step);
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

    /// <summary>A client with every seam faked; <see cref="Refuse"/> makes the next Begin fail with that reason.</summary>
    private sealed class Rig
    {
        public readonly List<FakeInput> Sessions = [];
        public readonly List<string> Said = [], Alerts = [];
        public readonly ShaperHintBoard Board = new();
        public readonly FakePanel Panel = new();
        public readonly Transport Transport = new();
        public long Now = 10_000;
        public bool HudVisible = true;
        public string? Refuse;
        public bool EvadeHold, RefuseHold;   // 1.1.1: Kiln can hold the game's evade / refuses sessions that ask to
        public ShaperClient Client = null!;

        public FakeInput Input => Sessions[^1];

        public ShaperClient Make(string name)
        {
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "mode-wiring-" + name.ToLowerInvariant());
            Client = new ShaperClient(null!, Transport, config)
            {
                EvadeHoldAvailable = () => EvadeHold,
                BeginSession = o =>
                {
                    bool refusedHold = RefuseHold && o.HoldActions.Count > 0;
                    var s = new FakeInput(o, Refuse is null && !refusedHold, Refuse ?? (refusedHold ? "client.game_input is off" : null));
                    Sessions.Add(s);
                    return s;
                },
                Post = a => a(),
                Hints = Board,
                Say = t => { if (t is not null) Said.Add(t); },
                Alert = Alerts.Add,
                Clock = () => Now,
                HudVisible = () => HudVisible,
                TestPanel = Panel,
            };
            var grant = new ShaperGrant(true, true, "admin", ShaperTabs.All, 4_000_000, 0, 0, false, true, true, true, true, false, 64, "Ready");
            Client.OnWelcome(new ShaperWelcome(ShaperProtocol.Version, grant, 0.5));
            return Client;
        }

        public void Select() => Client.OnSelection(new ShaperSelectionState(Client.Selection.Revision + 1, null, new CellPos(1, 2, 3), null, 0));

        public void Unselect() => Client.OnSelection(new ShaperSelectionState(Client.Selection.Revision + 1, null, null, null, 0));
    }

    private static void Run(string name, Action<Rig> test)
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var rig = new Rig();
            using var client = rig.Make(name);
            test(rig);
        });
    }

    // ---- 1: the Esc ownership flip waits while one of the session's keys is held ----

    [Fact] public void Holding_Tab_on_a_fresh_mode_keeps_the_session_until_Tab_comes_up_so_the_ring_picks() => Run("tab-hold", r =>
    {
        r.Client.SwitchMode(true);
        Assert.Single(r.Sessions);
        Assert.False(r.Input.Owns(Esc));                                    // nothing to peel: Esc is the game's
        r.Input.Press(Tab);                                                  // hold Tab: the ring and the card open
        Assert.True(r.Panel.IsOpen);
        r.Client.TickMode();                                                 // Esc would now close the panel...
        Assert.Single(r.Sessions);                                           // ...but Tab is down: no new session yet
        Assert.Equal(EscapeStep.ClosePanel, r.Panel.Ahead[^1]);
        r.Input.Release(Tab);
        Assert.Equal(1, r.Panel.TabUps);                                     // the release reached the ring
        r.Client.TickMode();
        Assert.Equal(2, r.Sessions.Count);                                   // now Esc is taken
        Assert.True(r.Input.Owns(Esc));
        Assert.False(r.Sessions[0].Active);
    });

    [Theory]
    [InlineData(ShaperInput.Left)]
    [InlineData(ShaperInput.Right)]
    [InlineData(ShaperInput.Enter)]
    [InlineData(ShaperInput.Escape)]
    public void A_held_key_of_the_session_defers_the_flip(uint key) => Run("held-" + key, r =>
    {
        r.Select();
        r.Client.SwitchMode(true);
        Assert.True(r.Input.Owns(Esc));
        r.Input.Down.Add(key);
        r.Unselect();                                                        // nothing left: Esc should go back to the game
        r.Client.TickMode();
        Assert.Single(r.Sessions);
        r.Input.Down.Remove(key);
        r.Client.TickMode();
        Assert.Equal(2, r.Sessions.Count);
        Assert.False(r.Input.Owns(Esc));
    });

    // ---- 2: a failed re-take, and a failed first take ----

    [Fact] public void A_re_take_that_fails_pauses_the_mode_quietly_and_takes_the_input_again_later() => Run("retake-fails", r =>
    {
        r.Client.SwitchMode(true);
        Assert.NotNull(r.Board.Top);
        r.Select();
        r.Refuse = "A game screen is open.";
        r.Client.TickMode();                                                 // the flip's Begin fails
        Assert.True(r.Client.ModeOn);
        Assert.Null(r.Board.Top);                                            // no hint row for a mode without input
        Assert.Empty(r.Alerts);                                              // no "couldn't take the mouse"
        Assert.Equal([true, false], r.Panel.Modes);                          // the ring and card go away once
        r.Client.TickMode();                                                 // too soon: no new try
        Assert.Equal(2, r.Sessions.Count);
        r.Refuse = null;
        r.Now += 1000;
        r.Client.TickMode();
        Assert.True(r.Input.Active);
        Assert.True(r.Input.Owns(Esc));
        Assert.Equal([true, false, true], r.Panel.Modes);
        Assert.NotNull(r.Board.Top);
    });

    [Fact] public void A_first_take_that_fails_turns_the_mode_off_once_with_the_reason() => Run("take-fails", r =>
    {
        r.Refuse = "Another tool has the mouse.";
        r.Client.SwitchMode(true);
        Assert.False(r.Client.ModeOn);
        Assert.Equal(["Shaper mode couldn't take the mouse: Another tool has the mouse."], r.Alerts);
        Assert.Equal([false], r.Panel.Modes);                                // once, not twice
        Assert.Null(r.Board.Top);
        Assert.Empty(r.Said);                                                // it never turned on
    });

    [Fact] public void The_flip_never_re_takes_a_session_Kiln_has_ended() => Run("flip-dead", r =>
    {
        r.Client.SwitchMode(true);
        r.Input.EndBy(ToolInputEnd.GameMenu);
        r.Select();                                                          // Esc would now be Shaper's
        r.Client.TickMode();                                                 // but the session is gone: no flip, no try yet
        Assert.Single(r.Sessions);
        Assert.True(r.Client.ModeOn);
        Assert.Empty(r.Alerts);
    });

    // ---- 3: the mode survives a game menu; death and a new world end it ----

    [Fact] public void A_game_menu_pauses_the_mode_and_it_comes_back_when_the_screen_closes() => Run("menu", r =>
    {
        r.Client.SwitchMode(true);
        r.Said.Clear();
        r.HudVisible = false;
        r.Input.EndBy(ToolInputEnd.GameMenu);
        Assert.True(r.Client.ModeOn);
        Assert.Null(r.Board.Top);
        Assert.Equal([true, false], r.Panel.Modes);
        r.Refuse = "A game screen is open.";
        r.Now += 1000;
        r.Client.TickMode();                                                 // the menu is still open: refused, quietly
        Assert.Equal(2, r.Sessions.Count);
        Assert.True(r.Client.ModeOn);
        Assert.Empty(r.Alerts);
        Assert.Null(r.Board.Top);
        r.Refuse = null;
        r.HudVisible = true;
        r.Now += 1000;
        r.Client.TickMode();
        Assert.Equal(3, r.Sessions.Count);
        Assert.True(r.Input.Active);
        Assert.Equal([true, false, true], r.Panel.Modes);
        Assert.NotNull(r.Board.Top);
        Assert.Empty(r.Said);                                                // it never went off
        r.Client.SwitchMode(false);                                          // only T leaves
        Assert.Equal([ShaperModeText.Off], r.Said);
    });

    [Theory]
    [InlineData(ToolInputEnd.Death)]
    [InlineData(ToolInputEnd.World)]
    public void Death_or_a_new_world_ends_the_mode_and_says_so_when_the_player_can_see(ToolInputEnd why) => Run("end-" + why, r =>
    {
        r.Client.SwitchMode(true);
        r.Said.Clear();
        r.HudVisible = false;
        r.Input.EndBy(why);
        Assert.False(r.Client.ModeOn);
        Assert.Null(r.Board.Top);
        r.Client.TickMode();
        Assert.Empty(r.Said);                                                // the death screen: not yet
        r.HudVisible = true;
        r.Client.TickMode();
        Assert.Equal([ShaperModeText.Off], r.Said);
        r.Client.TickMode();
        Assert.Single(r.Said);                                               // once
    });

    [Fact] public void A_session_the_client_replaced_ending_late_changes_nothing() => Run("stale-end", r =>
    {
        r.Client.SwitchMode(true);
        var first = r.Input;
        r.Select();
        r.Client.TickMode();                                                 // the flip: a new session
        Assert.Equal(2, r.Sessions.Count);
        first.Options.OnEnd!(ToolInputEnd.World);                            // the old one's end arrives late
        Assert.True(r.Client.ModeOn);
        Assert.True(r.Input.Active);
    });

    // ---- 4: ModeTick and the T toasts ----

    [Fact] public void T_says_on_and_off_once_each() => Run("toggle", r =>
    {
        r.Client.SwitchMode(true);
        r.Client.SwitchMode(true);
        r.Client.SwitchMode(false);
        r.Client.SwitchMode(false);
        Assert.Equal([ShaperModeText.On, ShaperModeText.Off], r.Said);
        Assert.Equal([true, false], r.Panel.Modes);
    });

    [Fact] public void Each_mode_tick_tells_the_panel_the_next_Esc_and_shows_the_hint_row() => Run("tick", r =>
    {
        r.Client.SwitchMode(true);
        var row = r.Board.Top!;
        Assert.True(row.Hints.First(h => h.Label == "Corner 1").Main); // nothing marked: the first corner is next
        Assert.DoesNotContain(row.Hints, h => h.Key == "Esc");
        r.Select();
        r.Client.TickMode();
        Assert.Equal(EscapeStep.ClearSelection, r.Panel.Ahead[^1]);
        row = r.Board.Top!;
        Assert.True(row.Hints.First(h => h.Label == "Corner 2").Main); // one corner set: the other one is
        Assert.Contains(ShaperHint.Press("Esc", "Unmark"), row.Hints);
        r.Client.SwitchMode(false);
        Assert.Null(r.Board.Top);
    });

    // ---- 5: Esc ----

    [Fact] public void Esc_clears_the_selection_and_says_so() => Run("esc-clear", r =>
    {
        r.Select();
        r.Client.SwitchMode(true);
        r.Said.Clear();
        r.Input.Press(Esc);
        Assert.Equal(["Selection cleared"], r.Said);
        Assert.Contains(r.Transport.Requests, q => q.Op == "sel");
    });

    [Fact] public void Esc_pressed_before_the_tick_lets_it_go_is_not_swallowed_silently() => Run("esc-none", r =>
    {
        r.Select();
        r.Client.SwitchMode(true);
        r.Unselect();                                                        // nothing left, the flip is a tick away
        r.Said.Clear();
        r.Input.Press(Esc);
        Assert.Equal([ShaperEscape.Nothing], r.Said);
        Assert.True(r.Client.ModeOn);
    });

    // ---- 1.1.1 (HTR): Kiln holds a chord's key, not its Ctrl, so Ctrl+Z's Ctrl reached the game's evade (or Blink) ----
    [Fact] public void Shaper_mode_holds_the_games_evade_where_Kiln_can_so_Ctrl_shortcuts_never_dodge() => Run("evade-hold", r =>
    {
        r.EvadeHold = true;
        r.Client.SwitchMode(true);
        Assert.Single(r.Sessions);
        Assert.True(r.Input.Ok);
        Assert.Equal([GameAction.Dodge], r.Input.Options.HoldActions);
        Assert.Contains(new KeyChord(ShaperInput.Z, KeyMods.Ctrl), r.Input.Options.Chords);
    });

    [Fact] public void Where_the_evade_hold_is_refused_Shaper_mode_takes_its_keys_without_it_and_asks_again_next_time() => Run("evade-refused", r =>
    {
        r.EvadeHold = true;
        r.RefuseHold = true;
        r.Client.SwitchMode(true);
        Assert.Equal(2, r.Sessions.Count);                  // asked with the hold, then without it
        Assert.False(r.Sessions[0].Ok);
        Assert.True(r.Input.Ok);
        Assert.Empty(r.Input.Options.HoldActions);
        Assert.DoesNotContain(r.Said, t => t.Contains("couldn't take", StringComparison.Ordinal));
        r.Client.SwitchMode(false);
        r.RefuseHold = false;                               // it was a passing refusal (a menu closed between the two tries)
        r.Client.SwitchMode(true);
        Assert.Equal([GameAction.Dodge], r.Input.Options.HoldActions);
    });

    [Fact] public void A_refusal_that_is_not_about_the_hold_keeps_asking_for_it_next_time() => Run("evade-other", r =>
    {
        r.EvadeHold = true;
        r.Refuse = "another tool has the input";
        r.Client.SwitchMode(true);
        Assert.Equal(2, r.Sessions.Count);                  // with and without the hold: both refused
        r.Refuse = null;
        r.Client.SwitchMode(true);
        Assert.Equal([GameAction.Dodge], r.Input.Options.HoldActions);
    });
}
