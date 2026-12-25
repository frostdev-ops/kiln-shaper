using System.Reflection;
using Kiln;
using Kiln.TestKit;
using KilnShaper.Client;
using KilnShaper.Ops;
using KilnShaper.Operations;
using KilnShaper.Selections;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Props;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>The real panel's choices through Shaper mode's input, not just a tool called in isolation.</summary>
public sealed class ModeToolPickingTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal sealed class Input(ToolInputOptions options, bool ok) : IModeInput
    {
        public ToolInputOptions Options => options;
        public bool Ok { get; } = ok;
        public string? Reason => Ok ? null : "client.game_input is off";
        public bool Active { get; private set; } = ok;
        private readonly HashSet<uint> down = [];
        public bool IsDown(uint code) => Active && down.Contains(code);
        public void Press(uint code, KeyMods mods = KeyMods.None)
        {
            bool owned = code is ShaperInput.Left or ShaperInput.Right ? options.Pointer
                : options.Keys.Contains(code) || options.Chords.Contains(new KeyChord(code, mods));
            if (!Active || !owned) return;
            down.Add(code);
            options.OnKey!(new KeyPress(code, 0, mods, true, false, false, false));
        }
        public void Release(uint code)
        {
            if (!Active || !down.Remove(code)) return;
            options.OnKey!(new KeyPress(code, 0, KeyMods.None, false, false, false, false));
        }
        public void Key(KeyPress key)
        {
            if (key.Down) down.Add(key.Code); else down.Remove(key.Code);
            options.OnKey!(key);
        }
        public void Dispose() { Active = false; options.OnEnd?.Invoke(ToolInputEnd.Closed); }
    }

    internal sealed class Transport : IShaperTransport
    {
        public bool CanSend => true;
        public List<ShaperRequest> Sent { get; } = [];
        public void Hello(ShaperHello hello) { }
        public List<uint> Canceled { get; } = [];
        public void Request(ShaperRequest request) => Sent.Add(request);
        public void Cancel(uint id) => Canceled.Add(id);
    }

    internal sealed class Rig : IDisposable
    {
        public Transport Transport { get; } = new();
        public List<Input> Inputs { get; } = [];
        public Input Input => Inputs[^1];
        public ShaperHintBoard Hints { get; } = new();
        public List<IShaperClientFeature> Features { get; } = [];
        public ShaperClient Client { get; }
        public ShaperPanel Panel { get; }
        public long Now = 1000;
        /// <summary>What the game window hands the client while the game hangs; null: it takes everything at once.</summary>
        public List<Action>? Hung;
        /// <summary>The client's own clock, where a test needs it.</summary>
        public long? ClientNow;
        /// <summary>Shaper's own short toasts.</summary>
        public List<string?> Said { get; } = [];
        /// <summary>Shaper's warnings; a test that expects none leaves this null.</summary>
        public List<string>? Warned;
        public bool MenuOpen;
        /// <summary>The controller's buttons go here while Shaper listens to them; true: kept from the game.</summary>
        public Func<KeyPress, bool>? Pads;
        private sealed class PadLease(Rig rig, Func<KeyPress, bool> press) : IDisposable
        {
            public void Dispose() { if (rig.Pads == press) rig.Pads = null; }
        }
        public void PanelKey(KeyPress key) => typeof(ShaperPanel).GetMethod("OnPanelKey", Private)!.Invoke(Panel, [key]);
        public string Badge => (string)typeof(ShaperClient).GetField("badgeTool", Private)!.GetValue(Client)!;

        public Rig(bool refuseEvade)
        {
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "mode-picks");
            Client = new ShaperClient(null!, Transport, config)
            {
                BeginSession = o =>
                {
                    var input = new Input(o, !refuseEvade || o.HoldActions.Count == 0);
                    Inputs.Add(input);
                    return input;
                },
                EvadeHoldAvailable = () => true,
                ListenPads = press => { Pads = press; return new PadLease(this, press); },
                Post = a => { if (Hung is { } waiting) waiting.Add(a); else a(); }, Clock = () => ClientNow ?? Environment.TickCount64, Hints = Hints, Say = t => Said.Add(t), Alert = t => { if (Warned is { } heard) heard.Add(t); else Assert.Fail(t); },
                TestFeatures = Features,
            };
            Client.OnWelcome(new(ShaperProtocol.Version,
                new(true, true, "admin", ShaperTabs.All, 4_000_000, 0, 10, false, true, true, true, true, false, 64, "Ready"), .5));
            Panel = new ShaperPanel(Client) { Clock = () => Now, MenuOpen = () => MenuOpen };
            Panel.SetMaterials([new(9, "Stone", "Blocks", new(77), new(1, 2, 3, 4))]);
            typeof(ShaperClient).GetField("panel", Private)!.SetValue(Client, Panel);
            Client.SwitchMode(true);
            Aim();
        }

        public void Aim()
        {
            var snapshot = typeof(ShaperClient).GetNestedType("AimSnapshot", BindingFlags.NonPublic)!;
            typeof(ShaperClient).GetField("aim", Private)!.SetValue(Client,
                Activator.CreateInstance(snapshot, [new CellPos(8, 6, 4), false, null]));
        }

        public void Ready(ShaperRequest request)
        {
            Client.OnResult(new(request.Id, request.Op, true, 0, 0, "Ready",
                new ShaperArgs().Set("preview", "point").Set("x", 1).Set("y", 2).Set("z", 3)));
            Panel.Tick();
            Assert.Equal(PreviewPhase.Ready, Panel.State.Phase);
        }

        /// <summary>The player looks at the preview before the next click. A little longer than they must: a click is as old as the client's
        /// own clock says, which here is the real one, and on a busy machine that is a few milliseconds.</summary>
        public void See() => Now += ShaperPanel.SeenMs + 250;

        public void Click()
        {
            Input.Press(ShaperInput.Left);
            Input.Release(ShaperInput.Left);
        }
        public void Tick() => Client.TickMode();
        public void TickPointer() => typeof(ShaperClient).GetMethod("TickPointer", Private)!.Invoke(Client, null);
        public void Dispose() => Client.Dispose();
    }

    internal static void Run(Action<Rig> test, bool refuseEvade = false)
    {
        using var kiln = new KilnHarness();
        kiln.Run(() => { using var rig = new Rig(refuseEvade); test(rig); });
    }

    private static void Bind(string id, string chord)
    {
        // Rebind through the public API in the harness's isolated profile.
        var binding = Assert.IsType<KeyBinding>(KeyBindings.Find("kiln-shaper.tool." + id));
        Assert.False(binding.Enabled);
        Assert.False(binding.Consume);
        Assert.True(KeyBindings.Rebind(binding.Id, chord));
        Assert.Equal(KeyChord.Parse(chord), binding.Key);
    }

    [Fact]
    public void Rebound_ring_and_card_follow_modifier_and_release_even_if_the_modifier_is_lifted_first() => Run(r =>
    {
        r.Client.Shortcuts.Register();
        Bind("tools", "Shift+Alt+Numpad5");
        Bind("card1", "Ctrl+Numpad5");
        r.Tick();
        Assert.DoesNotContain(ShaperInput.Tab, r.Input.Options.Keys);
        Assert.Contains(KeyChord.Parse("Shift+Alt+Numpad5"), r.Input.Options.Chords);
        r.Input.Press(0x65, KeyMods.Alt);
        Assert.False(r.Panel.IsOpen);
        r.Input.Press(0x65, KeyMods.Shift | KeyMods.Alt);
        Assert.True(r.Panel.PickerHeld);
        r.Input.Release(0x65);
        Assert.True(r.Panel.PickerOpen);
        Assert.False(r.Panel.PickerHeld);
        r.PanelKey(new(0x31, 0, KeyMods.None, true, false, false, true));
        r.PanelKey(new(0x65, 0, KeyMods.Ctrl, true, false, true, true));
        r.Panel.Tick();
        Assert.Null(r.Panel.CurrentJob);
        r.PanelKey(new(0x65, 0, KeyMods.Ctrl, true, false, false, true));
        r.Panel.Tick();
        Assert.Equal("fill", r.Panel.CurrentJob?.Id);
    });

    [Fact]
    public void A_card_key_on_a_controller_button_opens_its_card_from_an_open_one() => Run(r =>
    {
        KeyPress Pad(string chord) => new(KeyChord.Parse(chord).VirtualKey, 0, KeyChord.Parse(chord).Mods, true, false, false, true);
        r.Client.Shortcuts.Register();
        // beside the action's key, as a player does on Kiln's Keys page
        Assert.True(KeyBindings.Rebind("kiln-shaper.tool.card2", "Pad:Y"));
        Assert.True(KeyBindings.Rebind("kiln-shaper.tool.back", "Pad:X"));
        r.Tick();
        Assert.True(r.Panel.OpenJob("fill"));
        r.PanelKey(Pad("Pad:Y"));
        r.Panel.Tick();
        Assert.Equal("shapes", r.Panel.CurrentJob?.Id);
        // the other buttons are Kiln's own navigation in the card, whatever they are bound to
        r.PanelKey(Pad("Pad:X"));
        r.PanelKey(Pad("Pad:B"));
        r.Panel.Tick();
        Assert.True(r.Panel.IsOpen);
        Assert.Equal("shapes", r.Panel.CurrentJob?.Id);
    });

    [Fact]
    public void Rebound_confirm_waits_for_a_preview_and_an_active_press_survives_a_rebind() => Run(r =>
    {
        r.Client.Shortcuts.Register();
        Bind("confirm", "Shift+Numpad6");
        r.Tick();
        var confirm = KeyChord.Parse("Shift+Numpad6");
        Assert.DoesNotContain(confirm, r.Input.Options.Chords);
        Assert.True(r.Panel.Stage(new("sphere"))); r.Tick();
        Assert.Contains(confirm, r.Input.Options.Chords);
        Assert.DoesNotContain(ShaperInput.Enter, r.Input.Options.Keys);
        r.Ready(Assert.Single(r.Transport.Sent));
        r.Tick();
        Assert.Contains(r.Hints.Top!.Hints, h => h.Key == "Shift+Numpad6");
        var current = r.Input;
        current.Press(0x66, KeyMods.Shift);
        Assert.Equal(RequestFlags.None, r.Transport.Sent[^1].Flags);
        Bind("confirm", "None"); r.Tick();
        Assert.Same(current, r.Input);
        current.Release(0x66); r.Tick();
        Assert.DoesNotContain(confirm, r.Input.Options.Chords);
    });

    [Fact]
    public void Rebound_undo_redo_share_a_numpad_key_and_do_not_keep_old_chords() => Run(r =>
    {
        r.Client.Shortcuts.Register();
        Bind("undo", "Ctrl+Numpad0");
        Bind("redo", "Shift+Alt+Numpad0");
        r.Tick();
        r.Input.Press(ShaperInput.Z, KeyMods.Ctrl);
        r.Input.Press(0x60, KeyMods.Shift);
        Assert.Empty(r.Transport.Sent);
        r.Input.Press(0x60, KeyMods.Ctrl); r.Input.Release(0x60);
        r.Input.Press(0x60, KeyMods.Shift | KeyMods.Alt); r.Input.Release(0x60);
        Assert.Equal(new[] { "undo", "redo" }, r.Transport.Sent.Select(t => t.Op));
        Bind("undo", "None"); r.Tick();
        Assert.DoesNotContain(KeyChord.Parse("Ctrl+Numpad0"), r.Input.Options.Chords);
    });

    /// <summary>Alt + wheel turns the prop in the hand and sets a brush's strength; the game's Alt changes the shortcut bar, which
    /// put the wand away and ended Shaper mode with the placing.</summary>
    [Fact]
    public void Shaper_mode_keeps_Alt_from_the_game_while_a_shortcut_needs_it_and_Alt_alone_does_nothing() => Run(r =>
    {
        r.Client.Shortcuts.Register();
        r.Tick();
        Assert.Contains(ShaperInput.Alt, r.Input.Options.Keys);
        var route = r.Client.Shortcuts.Current.ForMode(false, false);
        route.Key(new(ShaperInput.Alt, 0, KeyMods.Alt, true, false, false, false), _ => Assert.Fail(), _ => Assert.Fail());
        Assert.False(route.Holding);
        route.Key(new(ShaperInput.Alt, 0, KeyMods.None, false, false, false, false), _ => Assert.Fail(), _ => Assert.Fail());
        Bind("stronger", "Numpad5");
        Bind("weaker", "Numpad6");
        r.Tick();
        Assert.DoesNotContain(r.Input.Options.Chords, k => (k.Mods & KeyMods.Alt) != 0);
        Assert.DoesNotContain(ShaperInput.Alt, r.Input.Options.Keys); // the player's own keys leave it to the game
        Bind("undo", "Alt+Numpad0");
        r.Tick();
        Assert.Contains(ShaperInput.Alt, r.Input.Options.Keys);
    });

    [Fact]
    public void A_wheel_command_can_move_to_a_key_and_a_key_to_the_wheel_without_ever_giving_ToolInput_a_wheel_code() => Run(r =>
    {
        r.Client.Shortcuts.Register();
        Bind("grow", "Ctrl+Numpad9");
        Bind("undo", "Shift+WheelUp");
        Bind("next", "Shift+Alt+Numpad2");
        Bind("primary", "Numpad7");
        r.Tick();
        Assert.DoesNotContain(r.Input.Options.Chords, k => k.VirtualKey >= 0x100);
        Assert.Contains(r.Hints.Top!.Hints, h => h.Key == "Numpad7");
        Assert.Contains("Ctrl+Numpad9", ShaperLocale.Key("size_pair"));
        r.Input.Options.OnWheel!(new ToolInputWheel(1, false, KeyMods.Shift));
        Assert.Equal("undo", Assert.Single(r.Transport.Sent).Op);
        var commands = new List<ToolInputWheel>();
        var route = r.Client.Shortcuts.Current.ForMode(false, false);
        route.Key(new(0x69, 0, KeyMods.Ctrl, true, false, false, false), _ => Assert.Fail(), commands.Add);
        route.Key(new(0x69, 0, KeyMods.None, false, false, false, false), _ => Assert.Fail(), commands.Add);
        route.Key(new(0x62, 0, KeyMods.Alt | KeyMods.Shift, true, false, false, false), _ => Assert.Fail(), commands.Add);
        Assert.Equal(new[]{ new ToolInputWheel(1, false, KeyMods.Shift), new ToolInputWheel(1, false, KeyMods.Ctrl) }, commands);
        r.Input.Press(0x67); r.Input.Release(0x67);
        Assert.Equal("pos1", r.Transport.Sent[^1].Op);
    });

    [Fact]
    public void A_shortcut_on_a_controller_button_works_in_Shaper_mode_and_the_game_keeps_the_other_buttons() => Run(r =>
    {
        static KeyPress Pad(string chord, bool down = true, bool captured = false) =>
            new(KeyChord.Parse(chord).VirtualKey, 0, KeyChord.Parse(chord).Mods, down, false, false, captured);
        r.Client.Shortcuts.Register();
        r.Tick();
        Assert.Null(r.Pads); // none bound: Shaper doesn't listen
        Bind("primary", "Pad:A");
        Assert.True(KeyBindings.Rebind("kiln-shaper.tool.undo", "Pad:LB+X"));
        r.Tick();
        var press = Assert.IsType<Func<KeyPress, bool>>(r.Pads);
        Assert.DoesNotContain(r.Input.Options.Chords, k => k.IsPad); // Kiln's tool input takes keys and the mouse only
        Assert.Contains(r.Hints.Top!.Hints, h => h.Key == "Pad:A");

        Assert.True(press(Pad("Pad:A")));
        Assert.True(press(Pad("Pad:A", down: false)));
        Assert.Equal("pos1", Assert.Single(r.Transport.Sent).Op);
        Assert.True(press(Pad("Pad:LB+X")));
        Assert.True(press(Pad("Pad:X", down: false))); // LB was let go first
        Assert.Equal("undo", r.Transport.Sent[^1].Op);
        Assert.Equal("Ctrl+Z", r.Client.Shortcuts.Current.Label("undo")); // its key works beside it

        int sent = r.Transport.Sent.Count;
        Assert.False(press(Pad("Pad:B")));
        Assert.False(press(Pad("Pad:X")));
        Assert.False(press(Pad("Pad:A", captured: true))); // Kiln's menu or a card has the controller
        Assert.False(press(new KeyPress(0x41, 0, KeyMods.None, true, false, false, false))); // a keyboard key is the session's
        Assert.Equal(sent, r.Transport.Sent.Count);
        r.Client.SwitchMode(false);
        Assert.Null(r.Pads);
    });

    [Fact]
    public void The_ring_held_with_a_controller_button_gets_its_release_although_the_ring_has_the_controller_by_then() => Run(r =>
    {
        static KeyPress Pad(string chord, bool down, bool captured) => new(KeyChord.Parse(chord).VirtualKey, 0, KeyMods.None, down, false, false, captured);
        r.Client.Shortcuts.Register();
        Assert.True(KeyBindings.Rebind("kiln-shaper.tool.tools", "Pad:Y"));
        r.Tick();
        var press = r.Pads!;
        Assert.True(press(Pad("Pad:Y", down: true, captured: false)));
        Assert.True(r.Panel.PickerHeld);
        r.Tick(); // the ring changes what Esc does: not while the button is down, or its release would reach nobody
        Assert.Same(press, r.Pads);
        Assert.False(press(Pad("Pad:Y", down: true, captured: true))); // the ring's own use of a button is not Shaper's shortcut
        r.Now += 700;
        r.Panel.PalettePointer(0, -180);
        press(Pad("Pad:Y", down: false, captured: true));
        Assert.False(r.Panel.PickerOpen);
        Assert.Equal("fill", r.Panel.CurrentJob?.Id);
    });

    [Fact]
    public void The_keys_page_has_all_mode_actions_and_disposal_releases_every_row() => Run(r =>
    {
        r.Client.Shortcuts.Register();
        const string prefix = "kiln-shaper.tool.";
        var rows = KeyBindings.All.Where(k => k.Id.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
        Assert.Equal(34, rows.Length);
        Assert.All(rows, b => { Assert.False(b.Enabled); Assert.False(b.Consume); Assert.DoesNotContain("shortcuts.", b.Description); });
        Assert.Equal(8, rows.Count(b => b.Id.StartsWith(prefix + "card", StringComparison.Ordinal)));
        r.Client.Shortcuts.Dispose();
        Assert.DoesNotContain(KeyBindings.All, b => b.Id.StartsWith(prefix, StringComparison.Ordinal));
    });

    [Fact]
    public void A_rebound_height_chord_does_not_also_cycle_tools_and_a_released_modifier_does_not_strand_it() => Run(r =>
    {
        r.Client.Shortcuts.Register();
        Bind("height", "Ctrl+Numpad5"); r.Tick();
        var commands = new List<ToolInputWheel>();
        var route = r.Client.Shortcuts.Current.ForMode(false, false);
        route.Key(new(0x65, 0, KeyMods.Ctrl, true, false, false, false), _ => { }, commands.Add);
        Assert.True(route.Down(ShaperInput.Q));
        route.Wheel(new(1, false, KeyMods.Ctrl), _ => Assert.Fail(), commands.Add);
        Assert.Equal(new ToolInputWheel(1, false, KeyMods.None), Assert.Single(commands));
        route.Key(new(0x65, 0, KeyMods.None, false, false, true, true), _ => { }, commands.Add);
        Assert.False(route.Down(ShaperInput.Q));
        route.Wheel(new(-1, false, KeyMods.Ctrl), _ => Assert.Fail(), commands.Add);
        Assert.Equal(new ToolInputWheel(-1, false, KeyMods.Ctrl), commands[^1]);
    });

    [Theory]
    [InlineData("ground", "Raise", "brush", false)]
    [InlineData("ground", "Raise", "brush", true)]
    [InlineData("shapes", "Ball", "sphere", false)]
    [InlineData("shapes", "Ball", "sphere", true)]
    public void Opening_a_tool_card_arms_its_highlighted_choice_before_returning_to_the_world(string job, string name, string op, bool refused) => Run(r =>
    {
        Assert.True(r.Panel.OpenJob(job));
        r.Panel.SetMaterial(9);
        r.Panel.Close();
        r.Tick();
        r.Click();
        var request = Assert.Single(r.Transport.Sent);
        Assert.Equal(op, request.Op);
        Assert.Equal("Shaper mode · " + name, r.Badge);
        Assert.Equal(name, r.Panel.StripNow().Name);
        Assert.DoesNotContain(r.Hints.Top!.Hints, h => h.Label == "Corner 1");
        Assert.Equal(!refused, r.Input.Options.HoldActions.Contains(GameAction.Dodge));
    }, refused);

    [Fact]
    public void Tab_opening_down_seen_again_by_the_new_window_does_not_close_the_held_ring() => Run(r =>
    {
        r.Input.Press(ShaperInput.Tab);
        Assert.True(r.Panel.PickerHeld);
        // input.cpp enqueues the owned WM_KEYDOWN for ImGui too. The first palette draw sees the same press.
        r.Panel.TabDown();
        Assert.True(r.Panel.IsOpen);
        Assert.True(r.Panel.PickerHeld);
        r.Now += 700;
        r.Panel.TabDown(); // another down without a Repeat flag must not recover a supposedly lost release
        Assert.True(r.Panel.PickerHeld);
        r.Panel.PalettePointer(0, -180);
        r.Input.Release(ShaperInput.Tab);
        Assert.False(r.Panel.PickerOpen);
        Assert.Equal("fill", r.Panel.CurrentJob?.Id);
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Tab_repeats_and_synthetic_ownership_ups_preserve_the_hold_and_defer_retake(bool repeat, bool captured) => Run(r =>
    {
        r.Input.Press(ShaperInput.Tab);
        var original = r.Input;
        if (!repeat)
        {
            // input_own.h ends the old claim with Lost before offering an unflagged down again.
            original.Key(new(ShaperInput.Tab, 0, KeyMods.None, false, false, false, captured)
                { Owned = true, Ended = KeyOwnEnd.Lost });
            Assert.True(r.Panel.PickerHeld);
            Assert.True(r.Panel.Stage(new("set"))); // Enter ownership now changes too, not only Escape
            r.Tick();
            Assert.Same(original, r.Input); // IsDown is false between Lost and the replacement press
        }
        var next = new KeyPress(ShaperInput.Tab, 0, KeyMods.None, true, repeat, false, captured) { Owned = repeat };
        if (captured && !repeat) r.PanelKey(next); // the session refuses new captured presses; the panel listener gets it
        else original.Key(next);                // owned repeats still reach the session even when captured
        r.Panel.Tick();
        r.Now += 700;
        r.Tick();
        Assert.Same(original, r.Input);
        Assert.True(r.Panel.IsOpen);
        Assert.True(r.Panel.PickerHeld);
        r.Panel.PalettePointer(0, -180);
        if (captured && !repeat)
        {
            // A text field becoming active must not hide the release from the panel listener.
            r.PanelKey(new(ShaperInput.Tab, 0, KeyMods.None, false, false, true, true));
            r.Panel.Tick();
        }
        else original.Release(ShaperInput.Tab);
        Assert.False(r.Panel.PickerOpen);
        Assert.Equal("fill", r.Panel.CurrentJob?.Id);
        r.Tick();
        Assert.NotSame(original, r.Input); // only the real release permits the Escape / Enter retake
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_quick_Tab_tap_stays_open_for_clicks_and_the_next_press_closes_it(bool captured) => Run(r =>
    {
        r.Input.Press(ShaperInput.Tab);
        r.Now += 50;
        r.Input.Release(ShaperInput.Tab);
        r.PanelKey(new(ShaperInput.Tab, 0, KeyMods.None, false, false, false, true)); // duplicate release
        r.Panel.Tick();
        Assert.True(r.Panel.IsOpen);
        Assert.Equal(PaletteMode.Browsing, r.Panel.Palette.Mode);
        r.Tick();
        if (captured)
        {
            r.PanelKey(new(ShaperInput.Tab, 0, KeyMods.None, true, true, false, true)); // flagged repeat is not a new press
            r.Panel.Tick();
            Assert.True(r.Panel.PickerOpen);
            r.PanelKey(new(ShaperInput.Tab, 0, KeyMods.None, true, false, false, true));
            r.Panel.Tick();
        }
        else r.Input.Press(ShaperInput.Tab);
        Assert.False(r.Panel.IsOpen);
        Assert.False(r.Panel.PickerOpen);
    });

    [Fact]
    public void G_and_the_tool_strip_do_not_turn_a_held_Tab_repeat_into_a_card_close() => Run(r =>
    {
        r.Input.Press(ShaperInput.Tab);
        r.Input.Press(ShaperInput.G);
        Assert.True(r.Panel.IsOpen);
        Assert.False(r.Panel.PickerOpen);
        r.Panel.TabDown(); // duplicate down after the ring became a card, while the same physical Tab is held
        Assert.True(r.Panel.IsOpen);
        r.Input.Release(ShaperInput.Tab);
        r.Panel.TabDown(); // a genuinely new press still closes the card
        Assert.False(r.Panel.IsOpen);
    });

    [Fact]
    public void Leaving_mode_resets_the_Tab_latch_even_when_the_release_is_lost() => Run(r =>
    {
        r.Input.Press(ShaperInput.Tab);
        r.Client.SwitchMode(false);
        r.Client.SwitchMode(true);
        r.Input.Press(ShaperInput.Tab);
        Assert.True(r.Panel.IsOpen);
        Assert.True(r.Panel.PickerHeld);
    });

    [Theory]
    [InlineData(KeyOwnEnd.Focus)]
    [InlineData(KeyOwnEnd.World)]
    public void An_ownership_end_that_loses_the_Tab_release_frees_the_latch_and_puts_the_held_ring_away(KeyOwnEnd end) => Run(r =>
    {
        r.Input.Press(ShaperInput.Tab);
        r.Now += 700;
        r.Panel.PalettePointer(0, -180); // over a tool: losing the release must not pick it
        var original = r.Input;
        // alt-tab: the real release goes to another window, so Kiln ends the owned press instead
        original.Key(new(ShaperInput.Tab, 0, KeyMods.None, false, false, false, false) { Owned = true, Ended = end });
        Assert.False(r.Panel.TabHeld);
        Assert.False(r.Panel.IsOpen);
        Assert.Null(r.Panel.CurrentJob);
        Assert.True(r.Panel.Stage(new("set")));
        r.Tick();
        Assert.NotSame(original, r.Input); // Escape / Enter ownership can follow again
        r.Input.Press(ShaperInput.Tab);    // back in the game: the next Tab opens the ring
        Assert.True(r.Panel.PickerHeld);
    });

    [Fact]
    public void Fragment_repair_names_the_mode_badge_and_hint_without_turning_clicks_into_a_brush() => Run(r =>
    {
        Assert.True(r.Panel.Choose("ground", "ground.area.smooth"));
        PanelFragmentRepairTests.SetRepair(r.Panel, true);
        r.Panel.Close();
        r.Tick();
        Assert.Equal("Shaper mode · Clear floating bits", r.Badge);
        Assert.Equal("Clear floating bits", r.Panel.StripNow().Name);
        Assert.Contains(r.Hints.Top!.Hints, h => h.Label == "Corner 1");
        Assert.Null(r.Panel.ArmedTool);
        Assert.True(r.Panel.Choose("ground", "ground.area.flatten"));
        r.Tick();
        Assert.DoesNotContain("Clear floating bits", r.Badge);
        Assert.DoesNotContain("Clear floating bits", r.Panel.StripNow().Name);
    });

    [Fact]
    public void Number_key_card_picks_and_switching_back_from_whole_area_arm_the_brush() => Run(r =>
    {
        Assert.True(r.Panel.JumpTo(3));
        Assert.True(r.Panel.Choose("ground", "ground.area.smooth"));
        typeof(ShaperPanel).GetMethod("SwitchGroup", Private)!.Invoke(r.Panel, [""]);
        r.Panel.Close();
        r.Click();
        Assert.Equal("brush", Assert.Single(r.Transport.Sent).Op);
    });

    [Fact]
    public void Opening_an_area_card_puts_the_previous_aimed_tool_away() => Run(r =>
    {
        Assert.True(r.Panel.Choose("shapes", "shapes.sphere"));
        Assert.True(r.Panel.OpenJob("fill"));
        r.Panel.Close();
        r.Click();
        Assert.Equal("pos1", Assert.Single(r.Transport.Sent).Op);
    });

    [Fact]
    public void Esc_puts_a_tool_away_and_the_badge_and_hint_row_return_to_select() => Run(r =>
    {
        Assert.True(r.Panel.Choose("shapes", "shapes.sphere"));
        r.Tick();
        Assert.Equal("Shaper mode · Ball", r.Badge);
        r.Input.Press(ShaperInput.Escape);
        r.Input.Release(ShaperInput.Escape);
        r.Tick();
        Assert.Equal("Shaper mode · Mark area", r.Badge);
        Assert.Contains(r.Hints.Top!.Hints, h => h.Label == "Corner 1");
        Assert.Contains("corner", r.Panel.EnterLine().Text);
        r.Click();
        Assert.Equal("pos1", Assert.Single(r.Transport.Sent).Op);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Explicit_tiles_ring_picks_and_tool_changes_route_without_rebinding_input(bool refused) => Run(r =>
    {
        r.Input.Press(ShaperInput.Tab);
        r.Panel.PalettePointer(150, -150);
        r.Input.Release(ShaperInput.Tab);
        r.Tick();
        r.Click();
        Assert.Equal("sphere", Assert.Single(r.Transport.Sent).Op);
        int sessions = r.Inputs.Count;
        Assert.True(r.Panel.Choose("ground", "ground.dig"));
        r.Tick();
        r.Click();
        Assert.Equal("brush", r.Transport.Sent[^1].Op);
        Assert.Equal("dig", r.Transport.Sent[^1].Args.Get("kind"));
        Assert.Equal("Shaper mode · Dig", r.Badge);
        Assert.Equal(sessions, r.Inputs.Count);
    }, refused);

    [Theory]
    [InlineData("copy")]
    [InlineData("area")]
    [InlineData("history")]
    public void Opening_an_action_card_does_not_run_its_highlighted_action(string job) => Run(r =>
    {
        Assert.True(r.Panel.OpenJob(job));
        r.Panel.Tick(); // UI actions are queued; checking immediately after OpenJob would miss an accidental Copy/Area.
        Assert.DoesNotContain(r.Transport.Sent, q => q.Op is "copy" or "sel" or "undo" or "redo");
        Assert.False(r.Panel.HasPreview);
    });

    [Fact]
    public void Opening_ground_with_only_area_permission_chooses_an_allowed_variant() => Run(r =>
    {
        r.Client.OnWelcome(new(ShaperProtocol.Version, r.Client.Grant with { Tabs = ShaperTabs.Shape }, .5));
        Assert.True(r.Panel.OpenJob("ground"));
        Assert.Equal("ground.area.smooth", r.Panel.CurrentVariant!.Id);
        Assert.Null(r.Panel.ArmedTool);
        r.Panel.Close();
        r.Click();
        Assert.Equal("pos1", Assert.Single(r.Transport.Sent).Op);
    });

    [Theory]
    [InlineData("shapes", "sphere")]
    [InlineData("ground", "brush")]
    public void Tool_card_opening_does_not_send_a_preview_or_edit_and_mode_reentry_keeps_the_choice(string job, string op) => Run(r =>
    {
        Assert.True(r.Panel.OpenJob(job));
        r.Panel.Tick();
        Assert.Empty(r.Transport.Sent);
        var tool = r.Panel.ArmedTool;
        r.Panel.Close();
        r.Panel.Toggle();
        Assert.Same(tool, r.Panel.ArmedTool);
        r.Client.SwitchMode(false);
        Assert.False(r.Input.Active);
        Assert.False(r.Panel.IsOpen);
        r.Client.SwitchMode(true);
        r.Aim();
        Assert.Same(tool, r.Panel.ArmedTool);
        r.Click();
        Assert.Equal(op, Assert.Single(r.Transport.Sent).Op);
    });

    [Fact]
    public void Switching_tools_cancels_a_held_curve_without_submitting_its_release() => Run(r =>
    {
        using var curve = new CurveClientFeature(r.Client, () => r.Client.ModeOn, _ => { }, Assert.Fail);
        r.Features.Add(curve);
        curve.Set(true);
        r.Input.Press(ShaperInput.Left);
        Assert.True(curve.Tool.Sweeping);
        Assert.True(r.Panel.OpenJob("ground"));
        r.Input.Release(ShaperInput.Left);
        Assert.False(curve.On);
        Assert.False(curve.Tool.Sweeping);
        Assert.Empty(r.Transport.Sent);
    });

    [Fact]
    public void The_first_material_catalogue_updates_an_already_chosen_tools_snapshot() => Run(r =>
    {
        typeof(ShaperPanel).GetField("material", Private)!.SetValue(r.Panel, (byte)0);
        Assert.True(r.Panel.OpenJob("shapes"));
        r.Panel.SetMaterials([new(9, "Stone", "Blocks", new(77), new(1, 2, 3, 4))]);
        r.Panel.Close();
        r.Click();
        Assert.Equal("9", Assert.Single(r.Transport.Sent).Args.Get("material"));
    });

    [Theory]
    [InlineData("shapes", "sphere")]
    [InlineData("ground", "brush")]
    public void A_tool_that_cannot_use_water_arms_at_once_with_the_last_material(string job, string op) => Run(r =>
    {
        r.Panel.SetMaterial(9);
        r.Panel.PickWater();
        Assert.True(r.Panel.OpenJob(job));
        Assert.NotNull(r.Panel.ArmedTool);
        Assert.False(r.Panel.WaterChosen);
        Assert.Equal((byte)9, r.Panel.CurrentMaterial);
        r.Panel.Close();
        r.Tick();
        r.Click();
        Assert.Equal(op, Assert.Single(r.Transport.Sent).Op);
    });

    [Fact]
    public void Losing_brush_permission_puts_the_tool_away_and_options_do_not_rearm_it() => Run(r =>
    {
        Assert.True(r.Panel.OpenJob("ground"));
        r.Client.OnWelcome(new(ShaperProtocol.Version, r.Client.Grant with { Tabs = ShaperTabs.Shape }, .5));
        r.Panel.Tick();
        Assert.Null(r.Panel.ArmedTool);
        r.Panel.SetMaterial(9);
        r.Panel.Close();
        r.Tick();
        r.Click();
        Assert.Equal("pos1", r.Transport.Sent[^1].Op);
        Assert.Equal("Shaper mode · Mark area", r.Badge);
    });

    [Fact]
    public void Feature_tools_also_follow_permission_changes_before_the_next_click() => Run(r =>
    {
        using var curve = new CurveClientFeature(r.Client, () => r.Client.ModeOn, _ => { }, Assert.Fail);
        r.Features.Add(curve);
        curve.Set(true);
        Assert.NotNull(curve.ArmedTool);
        r.Client.OnWelcome(new(ShaperProtocol.Version, r.Client.Grant with { Tabs = ShaperTabs.Brush }, .5));
        Assert.Null(curve.ArmedTool);
        Assert.Null(curve.WandTool);
        r.Tick();
        r.Click();
        Assert.Equal("pos1", r.Transport.Sent[^1].Op);
        Assert.Equal("Shaper mode · Mark area", r.Badge);
    });

    [Fact]
    public void Props_tool_is_put_away_completely_on_a_new_pick_and_cannot_survive_revoked_permission() => Run(r =>
    {
        using var props = new PropsClientRuntime(null!, r.Client, () => r.Client.ModeOn);
        r.Features.Add(props);
        props.Model.Tool = props.Model.Tool with { Template = PropsCatalogueTests.Chair, FreeHammer = true };
        Assert.NotNull(props.ArmedTool);
        Assert.True(r.Panel.OpenJob("ground"));
        Assert.Null(props.Model.Tool.Template);
        Assert.False(props.Model.Tool.FreeHammer);
        props.Model.Tool = props.Model.Tool with { Template = PropsCatalogueTests.Chair };
        r.Client.OnWelcome(new(ShaperProtocol.Version, r.Client.Grant with { Props = false }, .5));
        Assert.Null(props.ArmedTool);
    });

    [Fact]
    public void Command_brush_is_not_replaced_by_options_from_the_previous_shape_card() => Run(r =>
    {
        Assert.True(r.Panel.OpenJob("shapes"));
        using var feature = new BrushClientRuntime(null!, r.Client, () => true);
        r.Features.Add(feature);
        r.Client.OnResult(new(1000, "brush", true, 0, 0, "Brush ready",
            new ShaperArgs().Set(ClientCommand.Key, "brush").Set("kind", "smooth").Set("radius", 2).Set("strength", .5)));
        r.Panel.Toggle(); // reopen, as a quick Tab does
        Assert.Null(r.Panel.CurrentJob); // an external draft must not retain unrelated card options
        r.Panel.SetMaterial(9);
        r.Panel.Close();
        r.Tick();
        r.Click();
        Assert.Equal("brush", Assert.Single(r.Transport.Sent).Op);
        Assert.Equal("smooth", r.Transport.Sent[0].Args.Get("kind"));
        Assert.Equal("2", r.Transport.Sent[0].Args.Get("radius"));
    });

    private sealed class Hammer : IShaperClientFeature, IShaperTool
    {
        public bool On { get; set; } = true;
        public bool YieldsPointer => On;
        public IShaperTool? ArmedTool => On ? this : null;
        public string Name => "Props";
        public string ClickHint => "place prop";
        public void Primary(ShaperToolClick click) => Assert.Fail("The old tool must not receive a click.");
        public void Disarm() => On = false;
        public void Dispose() { }
    }

    [Theory]
    [InlineData("ground", "brush")]
    [InlineData("fill", "pos1")]
    public void Picking_a_panel_tool_releases_the_old_features_pointer_and_clicks(string job, string op) => Run(r =>
    {
        var hammer = new Hammer();
        r.Features.Add(hammer);
        r.TickPointer();
        Assert.False(r.Input.Options.Pointer);
        Assert.True(r.Panel.OpenJob(job));
        r.Panel.Close();
        r.TickPointer();
        Assert.False(hammer.On);
        Assert.True(r.Input.Options.Pointer);
        r.Click();
        Assert.Equal(op, Assert.Single(r.Transport.Sent).Op);
        r.Input.Press(ShaperInput.Escape);
        r.Input.Release(ShaperInput.Escape);
        Assert.Null(ShaperClickRouter.Armed(r.Panel, r.Features, null));
    });

    [Fact]
    public void Opening_a_feature_card_puts_the_panels_previous_tool_away() => Run(r =>
    {
        Assert.True(r.Panel.OpenJob("shapes"));
        Assert.True(r.Panel.OpenJob("props"));
        Assert.Null(r.Panel.ArmedTool);
        r.Panel.Close();
        r.Click();
        Assert.Equal("pos1", Assert.Single(r.Transport.Sent).Op);
    });

    [Fact]
    public void Opening_the_area_card_to_adjust_a_curve_keeps_curve_mode() => Run(r =>
    {
        using var curve = new CurveClientFeature(r.Client, () => r.Client.ModeOn, _ => { }, Assert.Fail);
        r.Features.Add(curve);
        r.Client.OnResult(new(1000, "sel", true, 0, 0, "Curve ready",
            new ShaperArgs().Set(ClientCommand.Key, "sel").Set("shape", "curve")));
        Assert.True(r.Panel.JumpTo(7)); // the Area card holds the curve's width, height and loop
        r.Panel.Tick();
        Assert.True(curve.On);
        r.Panel.Close();
        r.Tick();
        r.Click();
        Assert.Equal("curve", Assert.Single(r.Transport.Sent).Op);
    });

    [Fact]
    public void Opening_the_props_card_keeps_the_chosen_prop() => Run(r =>
    {
        using var props = new PropsClientRuntime(null!, r.Client, () => r.Client.ModeOn);
        r.Features.Add(props);
        props.Model.Tool = props.Model.Tool with { Template = PropsCatalogueTests.Chair };
        Assert.True(r.Panel.OpenJob("shapes"));
        Assert.Null(props.Model.Tool.Template); // a real panel tool pick still puts it away
        props.Model.Tool = props.Model.Tool with { Template = PropsCatalogueTests.Chair };
        Assert.True(r.Panel.OpenJob("props"));
        Assert.Null(r.Panel.ArmedTool);
        Assert.Equal(PropsCatalogueTests.ChairId, props.Model.Tool.Template?.Id);
        Assert.NotNull(props.ArmedTool);
    });

    /// <summary>The Props runtime with its model's sends run at once (the real one posts them to Kiln's client thread).</summary>
    internal static PropsClientRuntime PropsWithImmediateSends(Rig r)
    {
        var models = (System.Runtime.CompilerServices.ConditionalWeakTable<IShaperSession, PropsClientModel>)typeof(PropsClientModels)
            .GetField("models", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        models.AddOrUpdate(r.Client, new PropsClientModel(r.Client, action => action()));
        var props = new PropsClientRuntime(null!, r.Client, () => r.Client.ModeOn);
        r.Features.Add(props);
        return props;
    }

    /// <summary>The crosshair is on a wooden chair (the server named it in its nearby-walls answer).</summary>
    internal static void AimAtChair(Rig r, PropsClientRuntime props)
    {
        props.Model.SendWalls(new(4.8, 2.2, 3), 5);
        var walls = r.Transport.Sent[^1];
        Assert.Equal("props-walls", walls.Op);
        var chair = new PropLook(10, "Wooden chair", PropsCatalogueTests.Chair, new(5, 2, 3), System.Numerics.Quaternion.Identity, 1, 123);
        r.Client.OnResult(new(walls.Id, walls.Op, true, 0, 0, "", new ShaperArgs().Set(PropLook.Key, chair.Encode())));
        Assert.NotNull(props.Model.Snapshot.Look);
    }

    [Fact]
    public void Copying_a_prop_while_Raise_is_armed_gives_the_mouse_to_the_prop_alone() => Run(r =>
    {
        using var props = PropsWithImmediateSends(r);
        Assert.True(r.Panel.Choose("ground", "ground.add"));
        Assert.Equal("Raise", r.Panel.ArmedTool?.Name);
        AimAtChair(r, props);
        int sent = r.Transport.Sent.Count;
        Assert.Null(props.Model.PickUp(copy: true)); // C: copy the chair
        r.Tick();
        Assert.Null(r.Panel.ArmedTool);              // Raise is not left armed underneath
        Assert.Same(props.ArmedTool, ShaperClickRouter.Armed(r.Panel, r.Features, null));
        Assert.Equal("Shaper mode · Copying Wooden chair", r.Badge);
        Assert.Contains(r.Hints.Top!.Hints, h => h.Label == "Preview here");
        Assert.Equal("Copying Wooden chair", r.Panel.StripText().Title);
        r.Click();
        Assert.DoesNotContain(r.Transport.Sent.Skip(sent), q => q.Op == "brush"); // a left click raises no ground
        // And back: picking Raise puts the copy back and Raise has the clicks again.
        Assert.True(r.Panel.Choose("ground", "ground.add"));
        Assert.Null(props.Model.Held);
        Assert.Null(props.ArmedTool);
        r.Tick();
        Assert.Equal("Raise", r.Panel.StripText().Title);
        r.Click();
        Assert.Equal("brush", r.Transport.Sent[^1].Op);
    });

    [Fact]
    public void Picking_a_prop_picture_or_place_more_puts_the_panels_brush_away() => Run(r =>
    {
        using var props = PropsWithImmediateSends(r);
        Assert.True(r.Panel.OpenJob("ground"));      // the Ground card arms Raise
        Assert.NotNull(r.Panel.ArmedTool);
        props.Model.Edit(t => t with { Template = PropsCatalogueTests.Chair }); // as the Props tab's picture click commits
        Assert.Null(r.Panel.ArmedTool);
        Assert.True(r.Panel.Choose("ground", "ground.dig"));
        Assert.Null(props.ArmedTool);
        AimAtChair(r, props);
        Assert.Null(props.Model.PlaceMore());       // E: place more of the aimed chair
        Assert.Null(r.Panel.ArmedTool);
        Assert.Same(props.ArmedTool, ShaperClickRouter.Armed(r.Panel, r.Features, null));
        // Settings that don't choose a new prop leave the tools alone.
        Assert.True(r.Panel.Choose("ground", "ground.add"));
        props.Model.Tool = props.Model.Tool with { Distance = 9 };
        Assert.Equal("Raise", r.Panel.ArmedTool?.Name);
    });

    [Fact]
    public void A_curve_command_takes_over_from_the_panels_brush_and_does_not_return_after_an_area_pick() => Run(r =>
    {
        using var curve = new CurveClientFeature(r.Client, () => r.Client.ModeOn, _ => { }, Assert.Fail);
        r.Features.Add(curve);
        Assert.True(r.Panel.OpenJob("ground"));
        r.Client.OnResult(new(1000, "sel", true, 0, 0, "Curve ready",
            new ShaperArgs().Set(ClientCommand.Key, "sel").Set("shape", "curve")));
        r.Panel.Close();
        r.Tick();
        r.Click();
        Assert.Equal("curve", Assert.Single(r.Transport.Sent).Op);
        Assert.True(r.Panel.OpenJob("fill"));
        r.Panel.Close();
        r.Tick();
        r.Click();
        Assert.Equal("pos1", r.Transport.Sent[^1].Op);
    });

    [Fact]
    public void A_shape_click_never_applies_a_foreign_hotkey_preview_at_its_previous_location() => Run(r =>
    {
        Assert.True(r.Panel.Choose("shapes", "shapes.sphere"));
        r.Click();
        r.Ready(r.Transport.Sent[0]);
        Assert.True(r.Panel.Stage(new("paste"))); // typed, or a feature's; Ctrl+V takes the copy in hand instead
        r.Ready(r.Transport.Sent[1]);
        r.See();
        r.Click();
        Assert.Equal("sphere", r.Transport.Sent[^1].Op);
        Assert.True(r.Transport.Sent[^1].Flags.HasFlag(RequestFlags.Preview));
    });

    [Fact]
    public void Return_is_the_games_chat_key_unless_a_preview_is_waiting_to_be_confirmed() => Run(r =>
    {
        Assert.DoesNotContain(ShaperInput.Enter, r.Input.Options.Keys);
        Assert.DoesNotContain(r.Hints.Top!.Hints, h => h.Key == "Enter");
        Assert.True(r.Panel.Stage(new("sphere"))); r.Tick();
        Assert.Contains(ShaperInput.Enter, r.Input.Options.Keys);
        Assert.DoesNotContain(r.Hints.Top!.Hints, h => h.Key == "Enter" || h.Or == "Enter"); // nothing to make yet
        r.Ready(Assert.Single(r.Transport.Sent)); r.Tick();
        Assert.Contains(r.Hints.Top!.Hints, h => h is { Key: "Enter", Label: "Place it", Main: true });
        var confirming = r.Input;
        confirming.Press(ShaperInput.Enter); r.Tick();
        Assert.Same(confirming, r.Input); // its release must still reach the session that owned the press
        Assert.Equal(RequestFlags.None, r.Transport.Sent[^1].Flags);
        confirming.Release(ShaperInput.Enter); r.Tick();
        Assert.DoesNotContain(ShaperInput.Enter, r.Input.Options.Keys);
        Assert.DoesNotContain(r.Hints.Top!.Hints, h => h.Key == "Enter");
        Assert.DoesNotContain(0x4Au, r.Input.Options.Keys); // journal
        Assert.DoesNotContain(0x42u, r.Input.Options.Keys); // inventory on B (if bound there)
    });

    [Fact]
    public void G_opens_live_settings_without_holding_Tab_or_rearming_the_tool() => Run(r =>
    {
        r.Panel.Choose("ground", "ground.smooth");
        var tool = r.Panel.ArmedTool;
        r.Input.Press(ShaperInput.G); r.Input.Release(ShaperInput.G); r.Tick();
        Assert.True(r.Panel.IsOpen); Assert.False(r.Panel.PickerOpen);
        Assert.Same(tool, r.Panel.ArmedTool);
        r.Panel.Close(); r.Tick(); r.Click();
        Assert.Equal("smooth", Assert.Single(r.Transport.Sent).Args.Get("kind"));
    });

    [Fact]
    public void Panel_shortcuts_do_not_fire_while_Kiln_menu_is_open() => Run(r =>
    {
        r.Client.Shortcuts.Register();
        Bind("confirm", "Shift+Numpad6");
        Bind("back", "Shift+Numpad7");
        Bind("card1", "Ctrl+Numpad5");
        r.Tick();
        Assert.True(r.Panel.OpenJob("shapes"));
        Assert.True(r.Panel.Stage(new("sphere")));
        r.Tick();
        r.Ready(Assert.Single(r.Transport.Sent));

        // Pressing keys while Kiln's Keys page is open over the card must not apply or switch behind it.
        r.MenuOpen = true;
        r.PanelKey(new(0x66, 0, KeyMods.Shift, true, false, false, true));
        r.PanelKey(new(0x67, 0, KeyMods.Shift, true, false, false, true));
        r.PanelKey(new(0x65, 0, KeyMods.Ctrl, true, false, false, true));
        r.PanelKey(new(ShaperInput.G, 0, KeyMods.None, true, false, false, true));
        r.Panel.Tick();
        Assert.True(r.Panel.IsOpen);
        Assert.Equal("shapes", r.Panel.CurrentJob?.Id);
        Assert.Single(r.Transport.Sent);

        // A key queued just before the menu opens must not run once the menu is open on tick.
        r.MenuOpen = false;
        r.PanelKey(new(0x66, 0, KeyMods.Shift, true, false, false, true));
        r.MenuOpen = true;
        r.Panel.Tick();
        Assert.Single(r.Transport.Sent);

        // Once the menu closes, the rebound confirm key applies the ready preview.
        r.MenuOpen = false;
        r.PanelKey(new(0x66, 0, KeyMods.Shift, true, false, false, true));
        r.Panel.Tick();
        Assert.Equal(2, r.Transport.Sent.Count);
        Assert.Equal(RequestFlags.None, r.Transport.Sent[^1].Flags);
    });

    [Fact]
    public void Shortcut_labels_omit_unbound_keys_isolate_snapshots_and_size_ring_badge() => Run(r =>
    {
        r.Client.Shortcuts.Register();
        Bind("confirm", "Shift+Numpad6");
        Bind("grow", "Ctrl+Numpad9");
        Bind("shrink", "None");
        r.Tick();

        var fillVariant = ShaperJobs.ById("fill")!.Variants[0];
        Assert.True(r.Panel.Choose("fill", fillVariant.Id));
        r.Tick();
        string Make() => r.Panel.FooterLayout(440, 1, 1, new CardFooterTests.Font()).Buttons[0].Label;
        Assert.Contains("Shift+Numpad6", Make()); // the footer's button says the key

        var snapshot = r.Client.Shortcuts.Current;
        Assert.Equal("Ctrl+Numpad9", snapshot.Pair("grow", "shrink", "Shift + wheel"));
        Assert.Equal("Ctrl+Numpad9", snapshot.Hint(ShaperHint.Wheel("Size", "Shift"))?.Key);

        // Rebinding grow changes live display, not the earlier snapshot.
        Bind("grow", "None");
        Bind("confirm", "None");
        Bind("tools", "None");
        Bind("settings", "None");
        Bind("back", "None");
        for (int n = 1; n <= 8; n++) Bind("card" + n, "None");
        r.Tick();

        Assert.Equal("Ctrl+Numpad9", snapshot.Hint(ShaperHint.Wheel("Size", "Shift"))?.Key);
        var unbound = r.Client.Shortcuts.Current;
        Assert.Null(unbound.Hint(ShaperHint.Wheel("Size", "Shift")));
        Assert.Equal("", unbound.Card(1));
        Assert.False(unbound.HasCardKeys);
        Assert.Equal("(no key)", unbound.CardKeys); // the first-use note read "Keys  open tool cards"
        // in a sentence ("{0} makes the change") the missing key is said, not a key called None
        Assert.Equal(("(no key)", "(no key)", "(no key)"), (unbound.Label("confirm"), unbound.Label("back", "Esc"), unbound.Pair("grow", "shrink", "Shift + wheel")));
        r.Now += 2_000;                 // the labels are read once a second
        r.Tick();
        Assert.Contains("(no key)", Make());

        var modeHints = Hands.Row(r.Client.Selection, true, null, null, EscapeStep.ClearSelection, keys: unbound);
        Assert.DoesNotContain(modeHints.Hints, h => h.Key == "None" || (h.Input == ShaperHintInput.Key && string.IsNullOrEmpty(h.Key)));
        Assert.All(modeHints.Hints, h => Assert.NotEqual(ShaperHintInput.Key, h.Input));
        var ringHints = Hands.Row(r.Client.Selection, true, null, null, EscapeStep.ClearSelection, picking: true, pickerHeld: true, keys: unbound);
        Assert.DoesNotContain(ringHints.Hints, h => h.Key == "None" || (h.Input == ShaperHintInput.Key && string.IsNullOrEmpty(h.Key)));
        Assert.All(ringHints.Hints, h => Assert.NotEqual(ShaperHintInput.Key, h.Input));

        Assert.Equal(13f, ShaperPanel.RingCentreKeyHalfWidth(8f, 1f));
        Assert.Equal(56f, ShaperPanel.RingCentreKeyHalfWidth(96f, 1f));
    });

    [Fact]
    public void A_validated_brush_command_arms_the_same_modes_click_path() => Run(r =>
    {
        using var feature = new BrushClientRuntime(null!, r.Client, () => true);
        Assert.True(feature.TryCommand("brush", new ShaperArgs().Set("kind", "smooth").Set("radius", 2).Set("strength", .5)));
        r.Tick();
        r.Click();
        Assert.Equal("brush", Assert.Single(r.Transport.Sent).Op);
        Assert.Equal("smooth", r.Transport.Sent[0].Args.Get("kind"));
        Assert.Equal("Shaper mode · Smooth", r.Badge);
    });

    // ---- the mouse's Back button (Mouse4), HadToRegister's ask (1.7.0) ----

    private static void OpenRooms(Rig r)
    {
        r.Panel.TabDown(); r.Panel.TabUp();
        Assert.True(r.Panel.PickerOpen);
        var slice = PaletteGeometry.Point(180, PaletteGeometry.SectorDegrees(1));
        r.Panel.PalettePointer(slice.X, slice.Y);
        var rooms = PaletteGeometry.Point(PaletteGeometry.ToolRadius, RingBands.Arc(1, -1, 1).CentreDegrees);
        r.Panel.PalettePointer(rooms.X, rooms.Y);
        Assert.Equal(PaletteOutcome.OpenGroup, r.Panel.Palette.Click(r.Panel.Palette.Hover).Outcome);
        Assert.Equal(1, r.Panel.Palette.BandGroup(1));
    }

    private static void Mouse4(Rig r, KeyMods mods = KeyMods.None)
    {
        r.PanelKey(new(ShaperInput.MouseBack, 0, mods, true, false, false, true));
        r.PanelKey(new(ShaperInput.MouseBack, 0, mods, false, false, false, true));
        r.Panel.Tick();
    }

    [Fact]
    public void Mouse4_goes_back_one_layer_per_press_an_open_group_first() => Run(r =>
    {
        r.Client.Shortcuts.Register();
        r.Tick();
        OpenRooms(r);
        Mouse4(r);
        Assert.Equal(-1, r.Panel.Palette.BandGroup(1));   // the group first
        Assert.True(r.Panel.PickerOpen);
        Mouse4(r);
        Assert.False(r.Panel.PickerOpen);                  // then the ring (with no job picked, the panel with it, as Esc)
        // A held modifier makes it another chord: not Back.
        r.Panel.TabDown(); r.Panel.TabUp();
        Mouse4(r, KeyMods.Shift);
        Assert.True(r.Panel.PickerOpen);
    });

    [Fact]
    public void Mouse4_gives_the_world_back_from_the_side_panel_in_use_as_one_layer() => Run(r =>
    {
        // panel-review: with the side panel freed by its key (no card open) Mouse4 did nothing.
        r.Client.Shortcuts.Register();
        r.Tick();
        r.Panel.ToggleSideFocus();
        Assert.True(r.Panel.SideFocus);
        Mouse4(r);
        Assert.False(r.Panel.SideFocus);
        Assert.False(r.Panel.IsOpen);                      // one layer: nothing else closed or opened
        Mouse4(r);                                         // nothing left for it: still nothing
        Assert.False(r.Panel.SideFocus);
    });

    [Fact]
    public void Mouse4_does_nothing_when_it_is_one_of_Shapers_own_keys() => Run(r =>
    {
        r.Client.Shortcuts.Register();
        Bind("sample", "Mouse4");
        r.Tick();
        OpenRooms(r);
        Mouse4(r);
        Assert.Equal(1, r.Panel.Palette.BandGroup(1));
        Assert.True(r.Panel.PickerOpen);
    });

    [Fact]
    public void A_back_rebound_to_Mouse4_goes_back_once_per_press_and_one_rebound_elsewhere_is_the_only_Back() => Run(r =>
    {
        r.Client.Shortcuts.Register();
        Bind("back", "Mouse4");
        r.Tick();
        OpenRooms(r);
        Mouse4(r);
        Assert.Equal(-1, r.Panel.Palette.BandGroup(1));   // one layer, not two
        Assert.True(r.Panel.PickerOpen);
        r.Panel.Back();
        Assert.False(r.Panel.PickerOpen);

        // "back" on another key: that key is the player's Back, as Esc then is not; Mouse4 is not either.
        Bind("back", "Backspace");
        r.Tick();
        OpenRooms(r);
        Mouse4(r);
        Assert.Equal(1, r.Panel.Palette.BandGroup(1));
    });

    [Fact]
    public void Mouse4_in_the_world_goes_back_one_layer_as_Esc_and_stays_the_game_s_otherwise() => Run(r =>
    {
        // sample-review (HTR: Mouse4 = Back): in the world too, not only in the ring, the cards and the side panel.
        r.Client.Shortcuts.Register();
        r.Tick();
        var mouse4 = new KeyChord(ShaperInput.MouseBack, KeyMods.None);
        Assert.DoesNotContain(mouse4, r.Input.Options.Chords);   // nothing to go back from: the game's, as Esc is

        Assert.True(r.Panel.Choose("ground", "ground.add"));
        r.Tick();
        Assert.Contains(mouse4, r.Input.Options.Chords);
        r.Input.Press(ShaperInput.MouseBack);
        r.Input.Release(ShaperInput.MouseBack);
        Assert.Null(r.Panel.ArmedTool);                           // one layer: the tool put away
        r.Tick();
        Assert.DoesNotContain(mouse4, r.Input.Options.Chords);

        // Mouse4 is one of Shaper's own keys: it does that, not Back.
        Bind("sample", "Mouse4");
        Assert.True(r.Panel.Choose("ground", "ground.add"));
        r.Tick();
        r.Input.Press(ShaperInput.MouseBack);
        r.Input.Release(ShaperInput.MouseBack);
        Assert.NotNull(r.Panel.ArmedTool);

        // "back" on another key: that key is the player's one Back, so Mouse4 stays the game's.
        Bind("sample", "MouseMiddle");
        Bind("back", "Backspace");
        r.Tick();
        Assert.DoesNotContain(mouse4, r.Input.Options.Chords);
    });
}
