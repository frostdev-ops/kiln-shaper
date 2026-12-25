using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Tools;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>s3-brush: the Shaper Brush in the hand (<see cref="BrushController"/>), driven through a fake tool input.</summary>
[Collection(HeldBrushCollection.Name)]
public sealed class BrushControllerTests : IDisposable
{
    private const uint Left = ShaperInput.Left, Q = ShaperInput.Q;

    internal sealed class FakeSession : IHeldInputSession
    {
        public bool Ok { get; init; } = true;
        public string? Reason { get; init; }
        public bool Active { get; set; } = true;
        public bool Disposed { get; private set; }
        public HashSet<uint> Down { get; } = [];
        public bool IsDown(uint key) => Down.Contains(key);
        /// <summary>The options' own OnEnd: Kiln calls it for the tool's own Dispose too (<see cref="ToolInputEnd.Closed"/>).</summary>
        public Action<ToolInputEnd>? OnEnd { get; init; }
        public void Dispose()
        {
            bool was = Active;
            Disposed = true;
            Active = false;
            if (was) OnEnd?.Invoke(ToolInputEnd.Closed);
        }
    }

    internal sealed class FakeInputs : IToolInputSource
    {
        public bool Available { get; set; } = true;
        public bool Refuse { get; set; }
        /// <summary>Like a build whose game input can't hold the game's actions: only that is refused.</summary>
        public bool RefuseHolds { get; set; }
        public bool Exclusive { get; set; }
        public List<FakeSession> Sessions { get; } = [];
        public List<ToolInputOptions> Begun { get; } = [];
        public FakeSession? Session { get; private set; }
        public Func<KeyPress, bool>? Listener { get; private set; }
        public int Listening { get; private set; }

        public IHeldInputSession Begin(ToolInputOptions options)
        {
            Begun.Add(options);
            if (Refuse) return new FakeSession { Ok = false, Reason = "a game screen is open", Active = false };
            if (RefuseHolds && options.HoldActions.Count > 0) return new FakeSession { Ok = false, Reason = "the game's actions can't be held", Active = false };
            // Like Kiln: one tool holds the input at a time.
            if (Exclusive && Sessions.Any(x => x.Active)) return new FakeSession { Ok = false, Reason = "another tool has the mouse", Active = false };
            Sessions.Add(Session = new FakeSession { OnEnd = options.OnEnd });
            return Session;
        }

        public IDisposable Listen(Func<KeyPress, bool> listener)
        {
            Listener = listener;
            Listening++;
            return new Lease(this);
        }

        private sealed class Lease(FakeInputs owner) : IDisposable
        {
            public void Dispose() { owner.Listening--; owner.Listener = null; }
        }

        public void Key(uint vk, bool down, KeyMods mods = KeyMods.None) => Begun[^1].OnKey!(new KeyPress(vk, 0, mods, down, false, false, false));
        public bool Wheel(uint notch, KeyMods mods = KeyMods.None) => Listener!(new KeyPress(notch, 0, mods, true, false, false, false));
    }

    private readonly FakeInputs inputs = new();
    private readonly PanelSessionTests.Session session = new();
    private readonly ShaperHintBoard board = new();
    private readonly List<string> said = [];
    private readonly List<BrushPreset> saved = [];
    private long now = 1_000;
    private bool held = true, allowed = true;
    private int number = 1; // which brush is in the hand while one is
    private int InHand => held ? number : 0;
    private ShaperToolClick? aim = new ShaperToolClick(new CellPos(4, 0, 6), false, KeyMods.None, false)
    { Ray = new AimRay(new WorldPosition(1, 2, 3), Vector3.UnitZ, Solid: new CellPos(4, -1, 6), Outside: new CellPos(4, 0, 6)) };
    private readonly BrushController brush;

    public BrushControllerTests()
    {
        HeldBrush.Reset();
        brush = new BrushController(() => InHand, () => allowed, session, () => aim, new BrushPreset("dig", 6, 0.5, "smooth"), said.Add,
            (_, p) => saved.Add(p), _ => { }, inputs, board, a => a(), () => now);
    }

    public void Dispose()
    {
        brush.Dispose();
        HeldBrush.Reset();
    }

    [Fact]
    public void In_the_hand_it_takes_the_buttons_and_Q_and_a_left_click_dabs_where_the_ray_lands()
    {
        brush.Tick();
        var options = Assert.Single(inputs.Begun);
        Assert.True(options.Pointer);
        Assert.False(options.Hotbar);
        Assert.Equal([Q, ShaperInput.Alt], options.Keys); // the game's Alt changes the shortcut bar: the brush would go away
        Assert.True(brush.Active);
        Assert.True(HeldBrush.Active);
        inputs.Key(Left, down: true);
        var dab = Assert.Single(session.Sent);
        Assert.Equal("brush", dab.Op);
        Assert.Equal("dig", dab.Args.Get("kind"));
        Assert.Equal("6", dab.Args.Get("radius"));
        Assert.Equal("smooth", dab.Args.Get("falloff"));
        Assert.Equal("4,-1,6", dab.Args.Get("at")); // dig lands on the solid cell
        Assert.True(dab.Args.Has(BrushAim.RayKey));
        Assert.True(HeldBrush.Dabbing);
    }

    [Fact]
    public void Holding_repeats_one_dab_at_a_time_in_the_same_stroke_and_letting_go_stops()
    {
        brush.Tick();
        inputs.Key(Left, down: true);
        inputs.Session!.Down.Add(Left);
        now += 1_000;
        brush.Tick();
        Assert.Single(session.Sent); // the first dab has no answer yet: no second
        session.Answer(session.Sent[0].Id);
        now += 1_000;
        brush.Tick();
        Assert.Equal(2, session.Sent.Count);
        Assert.Equal(session.Sent[0].Args.Get(BrushAim.StrokeKey), session.Sent[1].Args.Get(BrushAim.StrokeKey));
        session.Answer(session.Sent[1].Id);
        inputs.Session.Down.Remove(Left);
        inputs.Key(Left, down: false);
        now += 1_000;
        brush.Tick();
        Assert.Equal(3, session.Sent.Count);
        Assert.Equal("1", session.Sent[2].Args.Get(BrushAim.EndKey));
        Assert.False(HeldBrush.Dabbing);
        inputs.Key(Left, down: true); // a new press is a new stroke
        Assert.NotEqual(session.Sent[0].Args.Get(BrushAim.StrokeKey), session.Sent[3].Args.Get(BrushAim.StrokeKey));
    }

    [Theory]
    [InlineData(ShaperInput.Z, "undo")]
    [InlineData(ShaperInput.Y, "redo")]
    public void Holding_a_brush_owns_history_chords_and_routes_them_without_another_dab(uint key, string op)
    {
        brush.Tick();
        Assert.Contains(new KeyChord(key, KeyMods.Ctrl), inputs.Begun[0].Chords);
        inputs.Key(key, down: true, KeyMods.Ctrl);
        Assert.Equal(op, Assert.Single(session.Sent).Op);
        Assert.Contains(board.Top!.Hints, h => h.Key == "Ctrl+Z" && h.Label == "Undo");
        Assert.Contains(board.Top.Hints, h => h.Key == "Ctrl+Y" && h.Label == "Redo");
    }

    [Fact]
    public void Undo_during_a_dab_waits_for_its_end_and_stops_the_held_repeat()
    {
        brush.Tick();
        inputs.Key(Left, down: true);
        inputs.Session!.Down.Add(Left);
        inputs.Key(ShaperInput.Z, down: true, KeyMods.Ctrl);
        Assert.Single(session.Sent);
        session.Answer(1);
        Assert.Equal(3, session.Sent.Count);
        Assert.Equal("1", session.Sent[1].Args.Get(BrushAim.EndKey));
        Assert.Equal("undo", session.Sent[2].Op);
        now += 1_000;
        brush.Tick();
        Assert.Equal(3, session.Sent.Count);
        session.Answer(3);
        Assert.Contains("Done", said);
    }

    [Fact]
    public void A_lost_dab_reply_does_not_hold_a_history_chord_forever()
    {
        brush.Tick();
        inputs.Key(Left, down: true);
        inputs.Key(ShaperInput.Z, down: true, KeyMods.Ctrl);
        now += KilnShaper.Panel.BrushDabGate.LostAfterMs + 1;
        brush.Tick();
        Assert.Equal(3, session.Sent.Count);
        Assert.Equal("1", session.Sent[1].Args.Get(BrushAim.EndKey));
        Assert.Equal("undo", session.Sent[2].Op);
    }

    [Fact]
    public void Disposing_with_a_dab_in_flight_cancels_it_and_releases_all_session_listeners()
    {
        brush.Tick();
        inputs.Key(Left, down: true);
        brush.Dispose();
        Assert.Equal(new uint[] { 1 }, session.Cancelled);
        Assert.Equal(2, session.Sent.Count);
        Assert.Equal("1", session.Sent[1].Args.Get(BrushAim.EndKey));
        Assert.Equal(0, session.ResultListeners);
        Assert.Equal(0, session.RefusalListeners);
    }

    [Fact]
    public void Putting_it_away_hands_everything_straight_back_to_the_game()
    {
        brush.Tick();
        Assert.NotNull(board.Top);
        Assert.Equal(1, inputs.Listening);
        int version = HeldBrush.Version;
        held = false;
        brush.Tick();
        Assert.True(inputs.Session!.Disposed);
        Assert.Equal(0, inputs.Listening);
        Assert.Null(board.Top);
        Assert.False(brush.Held);
        Assert.False(HeldBrush.Active);
        Assert.Null(HeldBrush.Aim);
        Assert.NotEqual(version, HeldBrush.Version);
        brush.Tick(); // still away: nothing taken again
        Assert.Single(inputs.Begun);
    }

    [Fact]
    public void Shaper_mode_takes_over_from_the_brush()
    {
        brush.Tick();
        allowed = false; // mode on (or the server said no)
        brush.Tick();
        Assert.True(inputs.Session!.Disposed);
        Assert.False(HeldBrush.Active);
        inputs.Key(Left, down: true);
        Assert.Empty(session.Sent);
    }

    [Fact]
    public void Esc_or_a_game_screen_ends_the_input_and_it_is_taken_again_after()
    {
        brush.Tick();
        inputs.Session!.Active = false;
        inputs.Begun[0].OnEnd!(ToolInputEnd.GameMenu);
        Assert.False(brush.Active);
        inputs.Refuse = true;
        brush.Tick();
        Assert.Equal(3, inputs.Begun.Count); // asked with the game's actions, then the buttons alone
        Assert.False(brush.Active);
        inputs.Refuse = false;
        now += HeldInput.RetryMs - 1;
        brush.Tick();
        Assert.Equal(3, inputs.Begun.Count);
        now += 1;
        brush.Tick();
        Assert.True(brush.Active);
    }

    [Fact]
    public void A_menu_that_refuses_the_input_once_does_not_cost_the_brush_its_hold_on_the_attack_and_dodge()
    {
        brush.Tick();
        Assert.Contains(GameAction.Dodge, inputs.Begun[^1].HoldActions);
        inputs.Session!.Active = false;
        inputs.Begun[^1].OnEnd!(ToolInputEnd.GameMenu);
        inputs.Refuse = true; // the menu is still up
        brush.Tick();
        inputs.Refuse = false;
        now += HeldInput.RetryMs;
        brush.Tick();
        Assert.True(brush.Active);
        Assert.Contains(GameAction.Dodge, inputs.Begun[^1].HoldActions);
        Assert.Contains(GameAction.PrimaryAttack, inputs.Begun[^1].HoldActions);
    }

    [Fact]
    public void Where_the_hold_is_refused_the_brush_works_without_it_and_a_passing_refusal_does_not_cost_it_the_hold_for_good()
    {
        inputs.RefuseHolds = true;
        brush.Tick();
        Assert.True(brush.Active);
        Assert.Equal(2, inputs.Begun.Count);
        inputs.Session!.Active = false;
        inputs.Begun[^1].OnEnd!(ToolInputEnd.GameMenu);
        now += HeldInput.RetryMs;
        brush.Tick();
        Assert.True(brush.Active);
        Assert.Empty(inputs.Begun[^1].HoldActions);
        // A menu that closed between the two tries looks just like a build without the hold: the next take asks again.
        inputs.RefuseHolds = false;
        inputs.Session!.Active = false;
        inputs.Begun[^1].OnEnd!(ToolInputEnd.GameMenu);
        now += HeldInput.RetryMs;
        brush.Tick();
        Assert.Contains(GameAction.PrimaryAttack, inputs.Begun[^1].HoldActions);
    }

    private BrushController WithSample(Action<Action> post, KeyChord back, KeyChord? sample = null, Action<bool, bool>? onSampleKey = null) =>
        new(() => InHand, () => allowed, session, () => aim, new BrushPreset("flatten", 6, 0.5, "smooth"), said.Add, (_, p) => saved.Add(p), _ => { }, inputs, board,
            post, () => now, sampleKey: () => sample ?? new KeyChord(ShaperInput.Middle, KeyMods.None), onSampleKey: onSampleKey,
            backKey: () => (back, back.ToString()), onBack: name => said.Add("Back to " + name));

    private static readonly TerrainSampleMatch Limestone = new(12, "Limestone", "Ground", default, new CellPos(4, 0, 0));
    private static readonly KeyChord Esc = new(ShaperInput.Escape, KeyMods.None);

    [Fact]
    public void Taking_Esc_after_a_sample_does_not_strand_the_eyedropper_pressed_right_away()
    {
        // The brush takes its input anew to get Esc. Its own old input's end arrives a moment later, when the next press may
        // be in already: that press must keep its release, or painting stays blocked.
        var posted = new Queue<Action>();
        void Drain() { while (posted.TryDequeue(out var a)) a(); }
        var keys = new List<bool>();
        using var b = WithSample(posted.Enqueue, Esc, onSampleKey: (down, _) => keys.Add(down));
        b.Tick();
        Assert.True(b.ApplySampledMaterial(Limestone).Applied);
        b.Tick();
        Assert.Contains(Esc, inputs.Begun[^1].Chords);
        inputs.Key(ShaperInput.Middle, down: true);
        inputs.Key(Q, down: true);
        Drain();
        Assert.True(inputs.Wheel(WandInput.WheelUp)); // Q still counts as held
        inputs.Key(ShaperInput.Middle, down: false);
        Drain();
        Assert.Equal([true, false], keys);
    }

    [Fact]
    public void A_click_that_aims_at_nothing_does_not_use_up_the_way_back()
    {
        using var b = WithSample(a => a(), Esc);
        b.Tick();
        b.ApplySampledMaterial(Limestone);
        b.Tick();
        aim = null;
        inputs.Key(Left, down: true);
        inputs.Key(Left, down: false);
        b.Tick();
        Assert.Contains(Esc, inputs.Begun[^1].Chords);
        inputs.Key(ShaperInput.Escape, down: true);
        Assert.Equal("flatten", b.Preset.Kind);
    }

    [Theory]
    [InlineData("Ctrl+Z", "MouseMiddle")] // undo's on the held brush
    [InlineData("F6", "F6")]              // the eyedropper's
    [InlineData("WheelUp", "MouseMiddle")]
    [InlineData("Pad:B", "MouseMiddle")]
    public void A_back_key_that_does_something_else_on_the_brush_is_not_promised(string back, string sample)
    {
        using var b = WithSample(a => a(), KeyChord.Parse(back), KeyChord.Parse(sample));
        b.Tick();
        var outcome = b.ApplySampledMaterial(Limestone);
        b.Tick();
        Assert.Equal("Now on Paint with Limestone.", outcome.Notice!.FeedbackText);
        Assert.DoesNotContain(board.Top!.Hints, h => h.Label == ShaperLocale.Get("hints.escape.short.back"));
    }

    [Fact]
    public void Shift_Alt_and_Q_with_the_wheel_change_size_strength_and_height_and_the_plain_wheel_stays_the_game_s()
    {
        brush.Tick();
        Assert.False(inputs.Wheel(WandInput.WheelUp));
        Assert.False(inputs.Wheel(WandInput.WheelUp, KeyMods.Ctrl));
        Assert.True(inputs.Wheel(WandInput.WheelUp, KeyMods.Shift));
        Assert.Equal(7, brush.Preset.Size);
        Assert.True(inputs.Wheel(WandInput.WheelDown, KeyMods.Alt));
        Assert.Equal(0.45, brush.Preset.Strength, 3);
        Assert.Empty(saved); // kept after a pause, with the server's copy
        Assert.Equal("Dig · 15 across", board.Top!.Status);
        inputs.Key(Q, down: true);
        Assert.True(inputs.Wheel(WandInput.WheelUp));
        Assert.True(inputs.Wheel(WandInput.WheelUp, KeyMods.Shift)); // Q wins
        inputs.Key(Q, down: false);
        Assert.Equal(2, HeldBrush.Lift);
        Assert.Equal(7, brush.Preset.Size);
        inputs.Key(Left, down: true);
        Assert.Equal("4,1,6", session.Sent[0].Args.Get("at"));
        Assert.Equal("7", session.Sent[0].Args.Get("radius"));
        now += BrushSync.PauseMs;
        brush.Tick();
        var kept = Assert.Single(saved);
        Assert.Equal(7, kept.Size);
        Assert.Equal(0.45, kept.Strength, 3);
        var sync = Assert.Single(session.Sent, x => x.Args.Get(BrushPreset.SetKey) == BrushPreset.Sync);
        Assert.Equal("7", sync.Args.Get("radius"));
        Assert.False(sync.Args.Has(BrushAim.LiftKey)); // height isn't a setting
    }

    [Fact]
    public void New_settings_apply_to_the_brush_in_hand_and_its_hints()
    {
        brush.Tick();
        Assert.Equal("Dig · 13 across", board.Top!.Status);
        int version = HeldBrush.Version;
        brush.Use(new BrushPreset("add", 3, 1, "none", Pattern: "9"));
        Assert.Equal("Raise · 7 across", board.Top!.Status);
        Assert.NotEqual(version, HeldBrush.Version);
        Assert.Equal("add", HeldBrush.Preset.Kind);
        inputs.Key(Left, down: true);
        var dab = Assert.Single(session.Sent);
        Assert.Equal("add", dab.Args.Get("kind"));
        Assert.Equal("9", dab.Args.Get("pattern"));
        Assert.Equal("4,0,6", dab.Args.Get("at")); // add lands in front of the face
        Assert.Empty(saved); // the caller saved what it applied
    }

    [Fact]
    public void A_refused_dab_says_why_once_in_a_while_and_a_miss_is_left_to_the_aim_hint()
    {
        brush.Tick();
        inputs.Key(Left, down: true);
        session.Refuse(session.Sent[0].Id, RefusalCode.Nothing, BrushAim.NothingHit);
        inputs.Key(Left, down: false);
        inputs.Key(Left, down: true);
        session.Refuse(session.Sent[1].Id, RefusalCode.Protected, "That spot is protected.");
        inputs.Key(Left, down: false);
        inputs.Key(Left, down: true);
        session.Refuse(session.Sent[2].Id, RefusalCode.Protected, "That spot is protected.");
        Assert.Equal(["That spot is protected."], said);
    }

    [Fact]
    public void A_stroke_past_a_protected_object_says_so_once_though_its_distance_changes()
    {
        brush.Tick();
        for (int metres = 12; metres > 6; metres--)
        {
            inputs.Key(Left, down: true);
            session.Refuse(session.Sent[^1].Id, RefusalCode.Protected, $"Flame Altar (about {metres} m north) is protected.");
            inputs.Key(Left, down: false);
        }
        Assert.Equal(["Flame Altar (about 12 m north) is protected."], said);
    }

    // ---- numbered brushes ----

    private static readonly BrushPreset Paint = new("paint", 2, 1, "none", Pattern: "9");

    [Fact]
    public void A_switch_mid_stroke_ends_the_stroke_and_the_next_dab_carries_the_new_brush_s_setup()
    {
        brush.Use(Paint, 2);
        brush.Tick();
        inputs.Key(Left, down: true);
        inputs.Session!.Down.Add(Left);
        session.Answer(session.Sent[0].Id);
        number = 2; // one hotbar press, the button still held
        brush.Tick();
        Assert.Equal(2, brush.Number);
        Assert.Equal(Paint, brush.Preset);
        Assert.Equal(Paint, HeldBrush.Preset);
        Assert.Equal("1", session.Sent[^1].Args.Get(BrushAim.EndKey)); // the dig stroke is over
        int sent = session.Sent.Count;
        now += 1_000;
        brush.Tick();
        Assert.Equal(sent, session.Sent.Count); // no repeat: it takes a new press
        inputs.Key(Left, down: false);
        inputs.Key(Left, down: true);
        var dab = session.Sent[^1].Args;
        Assert.Equal(("paint", "2", "9"), (dab.Get("kind"), dab.Get("radius"), dab.Get("pattern")));
    }

    [Fact]
    public void A_click_right_after_a_switch_dabs_with_the_brush_now_in_the_hand()
    {
        brush.Use(Paint, 2);
        brush.Tick();
        number = 2; // no tick yet
        inputs.Key(Left, down: true);
        Assert.Equal("paint", Assert.Single(session.Sent).Args.Get("kind"));
    }

    [Fact]
    public void A_wheel_change_then_a_switch_saves_and_sends_each_brush_as_itself()
    {
        brush.Use(Paint, 2);
        brush.Tick();
        inputs.Wheel(WandInput.WheelUp, KeyMods.Shift); // number 1: size 6 to 7
        number = 2;
        brush.Tick();
        inputs.Wheel(WandInput.WheelUp, KeyMods.Shift); // number 2: size 2 to 3
        Assert.Equal(7, brush.PresetOf(1).Size);
        Assert.Equal(3, brush.PresetOf(2).Size);
        now += 2_000;
        brush.Tick();
        var first = session.Sent[^1];
        session.Answer(first.Id);
        brush.Tick();
        var second = session.Sent[^1];
        var syncs = new[] { first, second }.ToDictionary(s => s.Args.Get(BrushPreset.NumberKey) ?? "1", s => (s.Args.Get("kind"), s.Args.Get("radius")));
        Assert.Equal(("dig", "7"), syncs["1"]);
        Assert.Equal(("paint", "3"), syncs["2"]);
        Assert.Equal(2, saved.Count);
    }

    [Fact]
    public void A_brush_whose_answer_never_comes_holds_up_neither_the_others_nor_the_settings_file()
    {
        brush.Tick();
        inputs.Wheel(WandInput.WheelUp, KeyMods.Shift);
        now += 2_000;
        brush.Tick(); // number 1 is on its way
        Assert.Single(session.Sent);
        number = 2;
        brush.Tick();
        inputs.Wheel(WandInput.WheelUp, KeyMods.Shift); // number 2: size 4 to 5
        now += 2_000;
        brush.Tick();
        Assert.Equal([7, 5], saved.Select(p => p.Size)); // both are in the file, though only one was sent
        Assert.Single(session.Sent);
        now += BrushSync.LostMs;
        brush.Tick();
        Assert.Equal("2", session.Sent[^1].Args.Get(BrushPreset.NumberKey)); // the one that waited goes first
        session.Answer(session.Sent[^1].Id);
        brush.Tick();
        Assert.False(session.Sent[^1].Args.Has(BrushPreset.NumberKey)); // then number 1 again
        Assert.Equal(2, saved.Count);
    }

    [Fact]
    public void Each_brush_keeps_its_own_height()
    {
        brush.Tick();
        inputs.Key(Q, down: true);
        inputs.Wheel(WandInput.WheelUp);
        inputs.Key(Q, down: false);
        Assert.Equal(1, HeldBrush.Lift);
        number = 2;
        brush.Tick();
        Assert.Equal(0, HeldBrush.Lift);
        number = 1;
        brush.Tick();
        Assert.Equal(1, HeldBrush.Lift);
    }

    [Fact]
    public void A_setup_for_a_brush_that_is_not_in_the_hand_leaves_the_hand_alone()
    {
        brush.Tick();
        brush.Use(Paint, 3);
        Assert.Equal("dig", brush.Preset.Kind);
        Assert.Equal("dig", HeldBrush.Preset.Kind);
        number = 3;
        brush.Tick();
        Assert.Equal("paint", brush.Preset.Kind);
        number = 4; // never set up
        brush.Tick();
        Assert.Equal(BrushPreset.Default, brush.Preset);
    }

    [Theory]
    [InlineData(ServerCan.All, 3)]
    [InlineData(ServerCan.None, 1)]
    public void Joining_sends_every_stored_brush_a_server_can_keep(ServerCan can, int sends)
    {
        session.ServerCan = can;
        using var joined = new BrushController(() => 0, () => true, session, () => aim, BrushPreset.Default, said.Add, (_, p) => saved.Add(p), _ => { },
            new FakeInputs(), new ShaperHintBoard(), a => a(), () => now,
            stored: new Dictionary<int, BrushPreset> { [2] = Paint, [5] = Paint with { Size = 4 } });
        joined.SyncNow();
        for (int i = 0; i < 6; i++)
        {
            joined.Tick();
            if (session.Sent.Count > 0) session.Answer(session.Sent[^1].Id);
        }
        Assert.Equal(sends, session.Sent.Count);
        Assert.False(session.Sent[0].Args.Has(BrushPreset.NumberKey)); // number 1 goes as before
        if (sends == 3) Assert.Equal(["2", "5"], session.Sent.Skip(1).Select(s => s.Args.Get(BrushPreset.NumberKey)));
        Assert.Equal(Paint, joined.PresetOf(2));
    }

    private sealed class WandSource(Func<bool> held) : IWandHeldSource
    {
        public bool Held => held();
        public void Dispose() { }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Switching_hands_lets_go_of_the_old_item_before_the_new_one_takes_the_mouse(bool fromBrush)
    {
        var shared = new FakeInputs { Exclusive = true };
        bool brushHeld = fromBrush;
        using var wand = new WandController(new WandSource(() => !brushHeld), () => true, _ => { }, _ => { }, () => WandInput.Hints(new KilnShaper.Protocol.ShaperSelectionState(0, null, null, null, 0), "T"), () => false, _ => { }, board, shared);
        using var other = new BrushController(() => brushHeld ? 1 : 0, () => true, session, () => aim, BrushPreset.Default, said.Add, (_, p) => saved.Add(p), _ => { },
            shared, board, a => a(), () => now);
        ShaperHands.Tick(brushHeld, wand.Tick, other.Tick);
        Assert.Equal(fromBrush, other.Active);
        brushHeld = !fromBrush; // one hotbar press: the other item in hand
        ShaperHands.Tick(brushHeld, wand.Tick, other.Tick);
        Assert.Equal(!fromBrush, other.Active);
        Assert.Single(shared.Sessions, x => x.Active); // the new one took the mouse on the same tick
        Assert.Equal(2, shared.Sessions.Count);
    }

    [Theory]
    [InlineData(WandInput.WheelUp, KeyMods.Shift, false, 1)]
    [InlineData(WandInput.WheelDown, KeyMods.Alt, false, -1)]
    [InlineData(WandInput.WheelUp, KeyMods.None, true, 1)]
    [InlineData(WandInput.WheelUp, KeyMods.None, false, 0)]
    [InlineData(WandInput.WheelUp, KeyMods.Shift | KeyMods.Alt, false, 0)]
    [InlineData(WandInput.WheelUp, KeyMods.Ctrl, false, 0)]
    [InlineData(0x41u, KeyMods.Shift, false, 0)]
    public void The_wheel_rules(uint key, KeyMods mods, bool q, int steps) => Assert.Equal(steps, BrushInput.WheelSteps(key, mods, q, false));
}

/// <summary>Tests that use the one <see cref="HeldBrush"/> run one at a time.</summary>
[CollectionDefinition(Name)]
public sealed class HeldBrushCollection
{
    /// <summary>The collection's name.</summary>
    public const string Name = "HeldBrush";
}
