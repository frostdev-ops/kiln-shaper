using Kiln;
using Kiln.TestKit;
using KilnShaper.Client;
using KilnShaper.Protocol;
using KilnShaper.Tools;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>12-06 bug fix: the T mode hotkey must be gated on holding the Shaper Wand (when Shaper mode is off) so it
/// never switches the mode or steals T from normal gameplay, and still always exits Shaper mode while mode is on.
/// 1.5.1: the gate stays, but T without the wand now says why (a toast) instead of doing nothing. The binding stays enabled
/// so the press arrives; <see cref="Kiln.KeyBinding.Consume"/> is what hands T to the game while the gate is shut.</summary>
public sealed class ModeKeyGateTests
{
    private sealed class FakeHands : IWandHeldSource
    {
        public bool Held { get; set; }
        public int BrushNumber => BrushHeld ? 1 : 0;
        public bool BrushHeld { get; set; }
        public bool ReadsHand => true;
        public void Dispose() { }
    }

    private sealed class FakeInput(ToolInputOptions options) : IModeInput
    {
        public ToolInputOptions Options { get; } = options;
        public bool Ok => true;
        public string? Reason => null;
        public bool Active { get; private set; } = true;
        public bool IsDown(uint code) => false;
        public void Dispose() => Active = false;
    }

    private sealed class Transport : IShaperTransport
    {
        public bool CanSend => true;
        public void Hello(ShaperHello hello) { }
        public void Request(ShaperRequest request) { }
        public void Cancel(uint id) { }
    }

    /// <summary>What the player reads (asked for by the owner in 1.5.1, the brush added in the UX pass); the words are the contract, not just the key.</summary>
    private const string WandHint = "Hold the Shaper Wand or the Shaper Brush to use Shaper mode. Type //wand to get a wand.";

    private static ShaperGrant FullGrant =>
        new(true, true, "admin", ShaperTabs.All, 4_000_000, 0, 0, false, true, true, true, true, false, 64, "Ready");

    private static (ShaperClient Client, List<string> Said, List<string> Alerts, List<FakeInput> Sessions) MakeClient(string name,
        Func<long>? clock = null)
    {
        var said = new List<string>();
        var alerts = new List<string>();
        var sessions = new List<FakeInput>();
        var cfg = Config.Register<ShaperClientSettings>(ConfigKind.Client, "mode-key-" + name);
        var client = new ShaperClient(null!, new Transport(), cfg)
        {
            BeginSession = o => { var s = new FakeInput(o); sessions.Add(s); return s; },
            Post = a => a(),
            Hints = new ShaperHintBoard(),
            Say = t => { if (t is not null) said.Add(t); },
            Alert = alerts.Add,
            Clock = clock ?? (() => 10_000),
            HudVisible = () => true,
        };
        return (client, said, alerts, sessions);
    }

    [Fact]
    public void Pressing_T_without_the_wand_held_does_not_enable_shaper_mode_hints_at_the_wand_and_hands_T_to_the_game()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var hands = new FakeHands { Held = false };
            var (client, said, alerts, sessions) = MakeClient("no-wand");
            using var _ = client;
            using var binding = KeyBindings.Register(ShaperClient.ModeKeyId, "T", null, "test", "Kiln Shaper");
            binding.Dispose(); // verify register works in harness

            // Wire the real keybinding through Start (without world/server ticks); check before and after welcome.
            var modeKey = KeyBindings.Register(ShaperClient.ModeKeyId + ".test1", "T", () => client.ToggleMode(), "test", "Kiln Shaper");
            try
            {
                client.TestHands = hands;
                client.TestModeKey = modeKey;
                client.OnWelcome(new ShaperWelcome(ShaperProtocol.Version, FullGrant, 0.5));
                client.TickHands();
                client.TickMode();

                Assert.True(modeKey.Enabled); // the press still arrives, so it can be answered
                Assert.False(modeKey.Consume); // and the game keeps the key
                modeKey.OnPress!();
                Assert.False(client.ModeOn);
                Assert.Empty(sessions);
                Assert.Empty(said);
                Assert.Equal([WandHint], alerts);
                Assert.False(modeKey.Consume); // the game still gets this T
            }
            finally
            {
                modeKey.Dispose();
            }
        });
    }

    [Fact]
    public void Pressing_T_while_holding_the_brush_enables_shaper_mode()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var hands = new FakeHands { Held = false, BrushHeld = true };
            var (client, _, alerts, sessions) = MakeClient("brush-held");
            using var _ = client;
            using var modeKey = KeyBindings.Register(ShaperClient.ModeKeyId + ".test2", "T", () => client.ToggleMode(), "test", "Kiln Shaper");
            client.TestHands = hands;
            client.TestModeKey = modeKey;
            client.OnWelcome(new ShaperWelcome(ShaperProtocol.Version, FullGrant, 0.5));
            client.TickHands();
            client.TickMode();

            Assert.True(modeKey.Consume);
            modeKey.OnPress!();
            Assert.True(client.ModeOn); // as the brush's own hint row says
            Assert.Single(sessions);
            Assert.Empty(alerts);
        });
    }

    [Fact]
    public void Holding_the_wand_enables_T_to_enter_and_leave_shaper_mode_and_putting_it_away_disables_T()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var hands = new FakeHands { Held = true };
            var (client, said, alerts, _) = MakeClient("wand-held");
            using var _ = client;
            using var modeKey = KeyBindings.Register(ShaperClient.ModeKeyId + ".test3", "T", () => client.ToggleMode(), "test", "Kiln Shaper");
            client.TestHands = hands;
            client.TestModeKey = modeKey;
            client.OnWelcome(new ShaperWelcome(ShaperProtocol.Version, FullGrant, 0.5));
            client.TickHands();
            client.TickMode();

            Assert.True(modeKey.Consume);
            modeKey.OnPress!();
            Assert.True(client.ModeOn);
            Assert.Equal([ShaperModeText.On], said);

            // Even if the wand leaves the hand while Shaper mode is active, T stays enabled so it always exits.
            hands.Held = false;
            client.TickHands();
            client.TickMode();
            Assert.True(modeKey.Consume);

            modeKey.OnPress!();
            Assert.False(client.ModeOn);
            Assert.Equal([ShaperModeText.On, ShaperModeText.Off], said);
            // The press that left the mode is Shaper's: Kiln reads Consume after the handler returns, so the game gets no T.
            Assert.True(modeKey.Consume);
            // From the next tick, without the wand held, the game gets T again.
            client.TickMode();
            Assert.False(modeKey.Consume);
            Assert.Empty(alerts); // holding the wand (or being in the mode) never shows the reminder
        });
    }

    [Fact]
    public void Entering_mode_via_command_without_wand_still_lets_T_exit_then_releases_T()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var hands = new FakeHands { Held = false };
            var (client, _, _, _) = MakeClient("cmd-mode");
            using var _ = client;
            using var modeKey = KeyBindings.Register(ShaperClient.ModeKeyId + ".test4", "T", () => client.ToggleMode(), "test", "Kiln Shaper");
            client.TestHands = hands;
            client.TestModeKey = modeKey;
            client.OnWelcome(new ShaperWelcome(ShaperProtocol.Version, FullGrant, 0.5));
            client.TickHands();
            client.TickMode();
            Assert.False(modeKey.Consume);

            // /sh wand mode turns Shaper mode on directly without holding the wand.
            client.SwitchMode(true);
            Assert.True(client.ModeOn);
            Assert.True(modeKey.Consume);

            // T exits Shaper mode (that press is Shaper's); from the next tick T is the game's again.
            modeKey.OnPress!();
            Assert.False(client.ModeOn);
            Assert.True(modeKey.Consume);
            client.TickMode();
            Assert.False(modeKey.Consume);
        });
    }

    [Fact]
    public void Without_permission_holding_the_wand_still_keeps_T_disabled()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var hands = new FakeHands { Held = true };
            var (client, _, alerts, _) = MakeClient("no-perm");
            using var _ = client;
            using var modeKey = KeyBindings.Register(ShaperClient.ModeKeyId + ".test5", "T", () => client.ToggleMode(), "test", "Kiln Shaper");
            client.TestHands = hands;
            client.TestModeKey = modeKey;
            client.OnWelcome(new ShaperWelcome(ShaperProtocol.Version, ShaperGrant.None with { Text = "No permission" }, 0.5));
            client.TickHands();
            client.TickMode();

            Assert.False(modeKey.Consume);
            modeKey.OnPress!();
            Assert.False(client.ModeOn);
            Assert.Empty(alerts);

            // The usual player without permission has no wand in hand either: the key stays silent and the game keeps it.
            hands.Held = false;
            client.TickHands();
            client.TickMode();
            Assert.True(modeKey.Enabled); // silent because there is nothing to say, not because the binding is off
            modeKey.OnPress!();
            Assert.False(client.ModeOn);
            Assert.Empty(alerts);
            Assert.False(modeKey.Consume);
        });
    }

    [Fact]
    public void Swapping_off_the_wand_before_the_next_tick_still_prevents_ToggleMode_from_firing()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var hands = new FakeHands { Held = true };
            var (client, _, alerts, sessions) = MakeClient("subtick-swap");
            using var _ = client;
            using var modeKey = KeyBindings.Register(ShaperClient.ModeKeyId + ".test6", "T", () => client.ToggleMode(), "test", "Kiln Shaper");
            client.TestHands = hands;
            client.TestModeKey = modeKey;
            client.OnWelcome(new ShaperWelcome(ShaperProtocol.Version, FullGrant, 0.5));
            client.TickHands();
            client.TickMode();
            Assert.True(modeKey.Consume);

            // Player swaps away from the wand before the next client tick runs and hits T in the same frame.
            hands.Held = false;
            modeKey.OnPress!();
            Assert.False(client.ModeOn);
            Assert.Empty(sessions);
            Assert.Equal([WandHint], alerts);
            Assert.False(modeKey.Consume); // this very press went to the game
        });
    }

    [Fact]
    public void Disconnecting_from_the_world_disables_T_even_if_the_wand_was_held()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var hands = new FakeHands { Held = true };
            var (client, _, _, _) = MakeClient("disconnect");
            using var _ = client;
            using var modeKey = KeyBindings.Register(ShaperClient.ModeKeyId + ".test7", "T", () => client.ToggleMode(), "test", "Kiln Shaper");
            client.TestHands = hands;
            client.TestModeKey = modeKey;
            client.OnWelcome(new ShaperWelcome(ShaperProtocol.Version, FullGrant, 0.5));
            client.TickHands();
            client.TickMode();
            Assert.True(modeKey.Consume);

            // In headless harness GameClient.InGame is false, so TickParts -> TickHello resets Connected.
            client.TickParts();
            Assert.False(client.Connected);
            Assert.False(modeKey.Consume);
        });
    }

    [Fact]
    public void Revoking_use_permission_mid_session_exits_mode_and_disables_T()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var hands = new FakeHands { Held = true };
            var (client, _, _, _) = MakeClient("revoke-perm");
            using var _ = client;
            using var modeKey = KeyBindings.Register(ShaperClient.ModeKeyId + ".test8", "T", () => client.ToggleMode(), "test", "Kiln Shaper");
            client.TestHands = hands;
            client.TestModeKey = modeKey;
            client.OnWelcome(new ShaperWelcome(ShaperProtocol.Version, FullGrant, 0.5));
            client.TickHands();
            client.TickMode();

            modeKey.OnPress!();
            Assert.True(client.ModeOn);
            Assert.True(modeKey.Consume);

            // Server revokes shaper.use mid-session: exits mode and disables T even though wand is still held.
            client.OnWelcome(new ShaperWelcome(ShaperProtocol.Version, ShaperGrant.None with { Text = "Revoked" }, 0.5));
            Assert.False(client.ModeOn);
            Assert.False(modeKey.Consume);

            modeKey.OnPress!();
            Assert.False(client.ModeOn);
        });
    }

    [Fact]
    public void Protocol_mismatched_welcome_exits_mode_even_if_wire_grant_allows_use()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var hands = new FakeHands { Held = true };
            var (client, _, _, _) = MakeClient("proto-mismatch");
            using var _ = client;
            using var modeKey = KeyBindings.Register(ShaperClient.ModeKeyId + ".test9", "T", () => client.ToggleMode(), "test", "Kiln Shaper");
            client.TestHands = hands;
            client.TestModeKey = modeKey;
            client.OnWelcome(new ShaperWelcome(ShaperProtocol.Version, FullGrant, 0.5));
            client.TickHands();
            client.TickMode();

            modeKey.OnPress!();
            Assert.True(client.ModeOn);

            // A newer/older server protocol version sends CanUse=true, which ShaperProtocol.ClientGrant rejects -> mode must exit.
            client.OnWelcome(new ShaperWelcome(ShaperProtocol.Version + 1, FullGrant, 0.5));
            Assert.False(client.ModeOn);
            Assert.False(modeKey.Consume);
        });
    }

    [Fact]
    public void The_wand_hint_shows_once_per_gap_however_often_T_is_pressed_and_again_after_it()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            long now = 50_000;
            var hands = new FakeHands { Held = false };
            var (client, said, alerts, sessions) = MakeClient("hint-rate", () => now);
            using var _ = client;
            using var modeKey = KeyBindings.Register(ShaperClient.ModeKeyId + ".test10", "T", () => client.ToggleMode(), "test", "Kiln Shaper");
            client.TestHands = hands;
            client.TestModeKey = modeKey;
            client.OnWelcome(new ShaperWelcome(ShaperProtocol.Version, FullGrant, 0.5));
            client.TickHands();
            client.TickMode();

            modeKey.OnPress!();
            Assert.Equal([WandHint], alerts);

            // mashing T while the toast is up adds nothing
            now += 50;
            modeKey.OnPress!();
            now += ShaperClient.ModeKeyHintGapMs - 100;
            modeKey.OnPress!();
            Assert.Equal([WandHint], alerts);

            // a press after the gap reminds again
            now += 100;
            modeKey.OnPress!();
            Assert.Equal([WandHint, WandHint], alerts);

            Assert.False(client.ModeOn);
            Assert.Empty(sessions);
            Assert.Empty(said);
        });
    }

    [Fact]
    public void Taking_the_wand_out_after_the_hint_turns_the_mode_on_with_no_further_hint()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var hands = new FakeHands { Held = false };
            var (client, said, alerts, _) = MakeClient("hint-then-wand");
            using var _ = client;
            using var modeKey = KeyBindings.Register(ShaperClient.ModeKeyId + ".test11", "T", () => client.ToggleMode(), "test", "Kiln Shaper");
            client.TestHands = hands;
            client.TestModeKey = modeKey;
            client.OnWelcome(new ShaperWelcome(ShaperProtocol.Version, FullGrant, 0.5));
            client.TickHands();
            client.TickMode();

            modeKey.OnPress!();
            Assert.Equal([WandHint], alerts);

            hands.Held = true;
            client.TickHands();
            client.TickMode();
            Assert.True(modeKey.Consume);
            modeKey.OnPress!();
            Assert.True(client.ModeOn);
            Assert.Equal([ShaperModeText.On], said);
            Assert.Equal([WandHint], alerts);
        });
    }

    [Fact]
    public void Off_a_Shaper_server_T_stays_silent_and_goes_to_the_game()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var hands = new FakeHands { Held = false };
            var (client, said, alerts, sessions) = MakeClient("hint-no-server");
            using var _ = client;
            using var modeKey = KeyBindings.Register(ShaperClient.ModeKeyId + ".test12", "T", () => client.ToggleMode(), "test", "Kiln Shaper");
            client.TestHands = hands;
            client.TestModeKey = modeKey;
            client.TickHands();
            client.TickMode();

            // no welcome: the server never said Kiln Shaper is there, so //wand would not exist either
            Assert.False(client.Connected);
            Assert.False(modeKey.Consume);
            modeKey.OnPress!();
            Assert.False(client.ModeOn);
            Assert.Empty(alerts);
            Assert.Empty(said);
            Assert.Empty(sessions);
            Assert.False(modeKey.Consume);
        });
    }

    [Fact]
    public void The_wand_hint_names_both_items_and_has_a_Korean_text()
    {
        Assert.Equal(WandHint, ShaperLocale.In(null, "toasts.mode_key_needs_wand"));
        string korean = ShaperLocale.In("ko-kr", "toasts.mode_key_needs_wand");
        Assert.NotEqual(WandHint, korean);
        Assert.Contains("셰이퍼 지팡이", korean);
        Assert.Contains("셰이퍼 브러시", korean);
    }
}
