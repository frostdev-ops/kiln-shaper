using Kiln;
using Kiln.TestKit;
using KilnShaper.Client;
using KilnShaper.Protocol;
using KilnShaper.Tools;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>12-06 bug fix: the T mode hotkey must be gated on holding the Shaper Wand (when Shaper mode is off) so it
/// never fires or steals T from normal gameplay, and still always exits Shaper mode while mode is on.</summary>
public sealed class ModeKeyGateTests
{
    private sealed class FakeHands : IWandHeldSource
    {
        public bool Held { get; set; }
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

    private static ShaperGrant FullGrant =>
        new(true, true, "admin", ShaperTabs.All, 4_000_000, 0, 0, false, true, true, true, true, false, 64, "Ready");

    private static (ShaperClient Client, List<string> Said, List<string> Alerts, List<FakeInput> Sessions) MakeClient(string name)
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
            Clock = () => 10_000,
            HudVisible = () => true,
        };
        return (client, said, alerts, sessions);
    }

    [Fact]
    public void Pressing_T_without_the_wand_held_does_not_enable_shaper_mode_and_disables_the_binding()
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

                Assert.False(modeKey.Enabled);
                modeKey.OnPress!();
                Assert.False(client.ModeOn);
                Assert.Empty(sessions);
                Assert.Empty(said);
                Assert.Empty(alerts);
            }
            finally
            {
                modeKey.Dispose();
            }
        });
    }

    [Fact]
    public void Pressing_T_while_holding_the_brush_does_not_enable_shaper_mode()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var hands = new FakeHands { Held = false, BrushHeld = true };
            var (client, _, _, sessions) = MakeClient("brush-held");
            using var _ = client;
            using var modeKey = KeyBindings.Register(ShaperClient.ModeKeyId + ".test2", "T", () => client.ToggleMode(), "test", "Kiln Shaper");
            client.TestHands = hands;
            client.TestModeKey = modeKey;
            client.OnWelcome(new ShaperWelcome(ShaperProtocol.Version, FullGrant, 0.5));
            client.TickHands();
            client.TickMode();

            Assert.False(modeKey.Enabled);
            modeKey.OnPress!();
            Assert.False(client.ModeOn);
            Assert.Empty(sessions);
        });
    }

    [Fact]
    public void Holding_the_wand_enables_T_to_enter_and_leave_shaper_mode_and_putting_it_away_disables_T()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var hands = new FakeHands { Held = true };
            var (client, said, _, _) = MakeClient("wand-held");
            using var _ = client;
            using var modeKey = KeyBindings.Register(ShaperClient.ModeKeyId + ".test3", "T", () => client.ToggleMode(), "test", "Kiln Shaper");
            client.TestHands = hands;
            client.TestModeKey = modeKey;
            client.OnWelcome(new ShaperWelcome(ShaperProtocol.Version, FullGrant, 0.5));
            client.TickHands();
            client.TickMode();

            Assert.True(modeKey.Enabled);
            modeKey.OnPress!();
            Assert.True(client.ModeOn);
            Assert.Equal([ShaperModeText.On], said);

            // Even if the wand leaves the hand while Shaper mode is active, T stays enabled so it always exits.
            hands.Held = false;
            client.TickHands();
            client.TickMode();
            Assert.True(modeKey.Enabled);

            modeKey.OnPress!();
            Assert.False(client.ModeOn);
            Assert.Equal([ShaperModeText.On, ShaperModeText.Off], said);
            // Immediately after leaving mode without the wand held, T is disabled again so the game gets it.
            Assert.False(modeKey.Enabled);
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
            Assert.False(modeKey.Enabled);

            // /sh wand mode turns Shaper mode on directly without holding the wand.
            client.SwitchMode(true);
            Assert.True(client.ModeOn);
            Assert.True(modeKey.Enabled);

            // T exits Shaper mode and immediately releases T back to the game.
            modeKey.OnPress!();
            Assert.False(client.ModeOn);
            Assert.False(modeKey.Enabled);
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

            Assert.False(modeKey.Enabled);
            modeKey.OnPress!();
            Assert.False(client.ModeOn);
            Assert.Empty(alerts);
        });
    }

    [Fact]
    public void Swapping_off_the_wand_before_the_next_tick_still_prevents_ToggleMode_from_firing()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var hands = new FakeHands { Held = true };
            var (client, _, _, sessions) = MakeClient("subtick-swap");
            using var _ = client;
            using var modeKey = KeyBindings.Register(ShaperClient.ModeKeyId + ".test6", "T", () => client.ToggleMode(), "test", "Kiln Shaper");
            client.TestHands = hands;
            client.TestModeKey = modeKey;
            client.OnWelcome(new ShaperWelcome(ShaperProtocol.Version, FullGrant, 0.5));
            client.TickHands();
            client.TickMode();
            Assert.True(modeKey.Enabled);

            // Player swaps away from the wand before the next client tick runs and hits T in the same frame.
            hands.Held = false;
            modeKey.OnPress!();
            Assert.False(client.ModeOn);
            Assert.Empty(sessions);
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
            Assert.True(modeKey.Enabled);

            // In headless harness GameClient.InGame is false, so TickParts -> TickHello resets Connected.
            client.TickParts();
            Assert.False(client.Connected);
            Assert.False(modeKey.Enabled);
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
            Assert.True(modeKey.Enabled);

            // Server revokes shaper.use mid-session: exits mode and disables T even though wand is still held.
            client.OnWelcome(new ShaperWelcome(ShaperProtocol.Version, ShaperGrant.None with { Text = "Revoked" }, 0.5));
            Assert.False(client.ModeOn);
            Assert.False(modeKey.Enabled);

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
            Assert.False(modeKey.Enabled);
        });
    }
}
