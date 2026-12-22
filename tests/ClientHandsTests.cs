using System.Numerics;
using Kiln;
using Kiln.TestKit;
using KilnShaper.Client;
using KilnShaper.Ops;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Tools;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>audit-client: the real client with its own wand and brush wiring (<see cref="ShaperClient.StartHands"/>). The
/// other rigs leave the two out, so what an idle wand or brush does to Shaper mode each tick was not covered.</summary>
[Collection(HeldBrushCollection.Name)]
public sealed class ClientHandsTests
{
    private static readonly ShaperGrant Admin = new(true, true, "admin", ShaperTabs.All, 4_000_000, 0, 10, false,
        true, true, true, true, false, 64, "Ready");

    private sealed class Hands : IWandHeldSource
    {
        public bool Held { get; set; }
        public int BrushNumber { get; set; }
        public bool BrushHeld { get => BrushNumber > 0; set => BrushNumber = value ? 1 : 0; }
        public bool ReadsHand => true;
        public void Dispose() { }
    }

    private sealed class Transport : IShaperTransport
    {
        public bool CanSend => true;
        public List<ShaperRequest> Sent { get; } = [];
        public List<uint> Canceled { get; } = [];
        public void Hello(ShaperHello hello) { }
        public void Request(ShaperRequest request) => Sent.Add(request);
        public void Cancel(uint id) => Canceled.Add(id);
    }

    private sealed class ModeInput(ToolInputOptions options) : IModeInput
    {
        private readonly HashSet<uint> down = [];
        public bool Ok => true;
        public string? Reason => null;
        public bool Active { get; private set; } = true;
        public bool IsDown(uint code) => Active && down.Contains(code);
        public ToolInputOptions Options => options;
        public void Press(uint code, KeyMods mods = KeyMods.None) { down.Add(code); options.OnKey!(new KeyPress(code, 0, mods, true, false, false, false)); }
        public void Release(uint code) { down.Remove(code); options.OnKey!(new KeyPress(code, 0, KeyMods.None, false, false, false, false)); }
        public void Dispose() => Active = false;
    }

    /// <summary>A feature that wants nothing: a real client always has a few.</summary>
    private sealed class Quiet : IShaperClientFeature
    {
        public void Dispose() { }
    }

    private sealed class Rig : IDisposable
    {
        public readonly KilnHarness Kiln = new();
        public readonly Transport Transport = new();
        public readonly Hands Hands = new();
        public readonly BrushControllerTests.FakeInputs HandInputs = new() { Exclusive = true };
        public readonly List<ModeInput> ModeInputs = [];
        public readonly List<string?> Toasts = [];
        public readonly ShaperClient Client;
        public readonly ShaperPanel Panel;
        public readonly ShaperClientSettings Settings;
        public long Now = 1_000;
        public bool Overlay;

        public Rig(string name)
        {
            HeldBrush.Reset();
            var config = Kiln.Run(() => Config.Register<ShaperClientSettings>(ConfigKind.Client, "client-hands-" + name));
            Settings = config.Value;
            Client = Kiln.Run(() => new ShaperClient(null!, Transport, config)
            {
                TickPost = a => Kiln.Run(a),
                BeginSession = o => { var i = new ModeInput(o); ModeInputs.Add(i); return i; },
                EvadeHoldAvailable = () => true,
                Post = a => a(),
                Hints = new ShaperHintBoard(),
                Say = Toasts.Add,
                Alert = Toasts.Add,
                WarnLine = Toasts.Add,
                Clock = () => Now,
                OverlayOpen = () => Overlay,
                TestFeatures = [new Quiet()],
            });
            Panel = new ShaperPanel(Client) { Clock = () => Now };
            Panel.SetMaterials([new(9, "Stone", "Blocks", new(77), new(120, 124, 130, 255)), new(12, "Limestone", "Ground", new(88), new(190, 180, 152, 255))]);
            typeof(ShaperClient).GetField("panel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(Client, Panel);
            Client.StartHands(Hands, HandInputs);
            Client.OnWelcome(new(ShaperProtocol.Version, Admin, .5));
            Client.SetTarget(new ShaperTarget(new CellPos(4, 0, 0), InAir: false,
                Ray: new AimRay(new WorldPosition(0.25, 0.25, 0.25), Vector3.UnitX, Solid: new CellPos(4, 0, 0), Outside: new(3, 0, 0)), Kind: ShaperTargetKind.Terrain));
        }

        /// <summary>The client tick's parts that need no world (the harness has none), in the client's order.</summary>
        public void Tick()
        {
            Now += 17;
            Client.TickHands();
            Client.TickHeldClick();
            Client.TickMode();
        }

        /// <summary>A <c>//brush</c> set the held brush up.</summary>
        public void UseBrush(BrushPreset preset) => ((BrushController)typeof(ShaperClient).GetField("brush",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(Client)!).Use(preset);

        public void Answer(uint id) => Client.OnResult(new ShaperResult(id, BrushSampleKeys.OperationId, true, 0, 0, "Sampled", new ShaperArgs()
            .Set(BrushSampleKeys.Material, 12).Set(BrushSampleKeys.Name, "Limestone").Set(BrushSampleKeys.Category, "Ground").Set(BrushSampleKeys.Cell, new CellPos(4, 0, 0))));

        public void AnswerDab() => Client.OnResult(new ShaperResult(Transport.Sent.Last(r => r.Op == "brush").Id, "brush", true, 1, 1, "Painted", new ShaperArgs()));

        /// <summary>The server's channel is there for a new world (or the server's half started again), and it answers.</summary>
        public void NextServer()
        {
            Client.OnReady();
            Client.OnWelcome(new(ShaperProtocol.Version, Admin, .5));
        }

        /// <summary>As when the panel failed to load: previews are the client's own then.</summary>
        public void TakePanelAway()
        {
            typeof(ShaperClient).GetField("panel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(Client, null);
            Panel.Dispose();
        }

        public void Dispose()
        {
            try { Kiln.Run(Client.Dispose); }
            finally
            {
                HeldBrush.Reset();
                Kiln.Dispose();
            }
        }
    }

    private static ShaperSelectionState Box(uint revision, int size) =>
        new(revision, new SelectionWire(SelectionShape.Cuboid, new CellBox(0, 0, 0, size - 1, size - 1, size - 1), 1, []), new(0, 0, 0), new(size - 1, size - 1, size - 1), size * size * size);

    [Fact]
    public void A_sample_in_Shaper_mode_survives_the_ticks_until_the_server_answers()
    {
        using var rig = new Rig("sample");
        rig.Client.SwitchMode(true);
        rig.Panel.SetMaterial(9);
        rig.Panel.Choose("ground", "ground.paint");
        for (int i = 0; i < 3; i++) rig.Tick();

        rig.ModeInputs[^1].Press(ShaperInput.Middle);
        uint id = Assert.Single(rig.Transport.Sent, r => r.Op == BrushSampleKeys.OperationId).Id;
        for (int i = 0; i < 6; i++) rig.Tick(); // a server's answer takes a few ticks
        Assert.Empty(rig.Transport.Canceled);
        Assert.True(rig.Client.TerrainSample.Pending);
        Assert.True(rig.Client.TerrainSample.BlocksPaint); // still held: no paint until it is let go
        rig.ModeInputs[^1].Release(ShaperInput.Middle);
        rig.Tick();

        rig.Answer(id);
        Assert.Equal((byte)12, rig.Panel.CurrentMaterial);
    }

    [Fact]
    public void A_brush_that_leaves_the_hand_still_ends_its_own_sample()
    {
        using var rig = new Rig("held-sample");
        rig.Hands.BrushHeld = true;
        rig.Tick();
        rig.HandInputs.Key(ShaperInput.Middle, down: true);
        uint id = Assert.Single(rig.Transport.Sent, r => r.Op == BrushSampleKeys.OperationId).Id;
        rig.Tick();
        Assert.True(rig.Client.TerrainSample.Pending);
        rig.Hands.BrushHeld = false;
        rig.Tick();
        Assert.Equal([id], rig.Transport.Canceled);
        Assert.False(rig.Client.TerrainSample.BlocksPaint);
    }

    private static void SampleWithTheBrush(Rig rig)
    {
        rig.HandInputs.Key(ShaperInput.Middle, down: true);
        rig.Answer(rig.Transport.Sent.Last(r => r.Op == BrushSampleKeys.OperationId).Id);
        rig.HandInputs.Key(ShaperInput.Middle, down: false);
        rig.Tick();
    }

    private static bool TakesEscape(Rig rig) => rig.HandInputs.Begun[^1].Chords.Contains(new KeyChord(ShaperInput.Escape, KeyMods.None));

    [Fact]
    public void Esc_goes_back_to_the_held_brush_s_tool_after_a_sample_and_is_the_game_s_again_after_that()
    {
        using var rig = new Rig("back");
        rig.UseBrush(new BrushPreset("flatten", 6, 0.5, "smooth"));
        rig.Hands.BrushHeld = true;
        rig.Tick();
        Assert.False(TakesEscape(rig)); // nothing to go back to
        SampleWithTheBrush(rig);
        Assert.Equal("paint", HeldBrush.Snapshot().Preset.Kind);
        Assert.Contains(rig.Toasts, t => t == "Now on Paint with Limestone. Esc: back to Level.");
        Assert.True(TakesEscape(rig));
        Assert.Contains(rig.Client.Hints.Top!.Hints, h => h.Key == "Esc");

        rig.HandInputs.Session!.Down.Add(ShaperInput.Escape);
        rig.HandInputs.Key(ShaperInput.Escape, down: true);
        Assert.Equal(("flatten", null), (HeldBrush.Snapshot().Preset.Kind, HeldBrush.Snapshot().Preset.Pattern));
        Assert.Equal("Back to Level", rig.Toasts[^1]);
        rig.Tick();
        Assert.True(TakesEscape(rig)); // still down: its release must not reach the game alone
        rig.HandInputs.Session!.Down.Remove(ShaperInput.Escape);
        rig.HandInputs.Key(ShaperInput.Escape, down: false);
        rig.Tick();
        Assert.False(TakesEscape(rig));
        Assert.DoesNotContain(rig.Client.Hints.Top!.Hints, h => h.Key == "Esc");
    }

    [Fact]
    public void Painting_with_the_sample_or_putting_the_brush_away_gives_Esc_back_to_the_game()
    {
        using var rig = new Rig("back-used");
        rig.UseBrush(new BrushPreset("flatten", 6, 0.5, "smooth"));
        rig.Hands.BrushHeld = true;
        rig.Tick();
        SampleWithTheBrush(rig);
        Assert.True(TakesEscape(rig));
        rig.HandInputs.Key(ShaperInput.Left, down: true);
        rig.HandInputs.Key(ShaperInput.Left, down: false);
        rig.Tick();
        Assert.False(TakesEscape(rig));
        Assert.Equal("paint", HeldBrush.Snapshot().Preset.Kind);

        rig.UseBrush(new BrushPreset("flatten", 6, 0.5, "smooth"));
        SampleWithTheBrush(rig);
        Assert.True(TakesEscape(rig));
        rig.Hands.BrushHeld = false;
        rig.Tick();
        rig.Hands.BrushHeld = true;
        rig.Tick();
        Assert.False(TakesEscape(rig));
    }

    [Fact]
    public void The_next_server_s_selection_counts_although_the_last_one_s_revision_was_higher()
    {
        using var rig = new Rig("selection");
        rig.Client.OnSelection(Box(40, 10));
        rig.NextServer();
        Assert.Null(rig.Client.Selection.Selection); // the last world's area is not this one's
        rig.Client.OnSelection(Box(1, 3));
        Assert.Equal(27, rig.Client.Selection.Cells);
    }

    [Theory]
    [InlineData(true)] // the panel holds the preview, and drops it on its next tick
    [InlineData(false)] // the panel couldn't take it: the client's own
    public void A_preview_staged_in_the_last_world_is_not_applied_in_the_next(bool viaPanel)
    {
        using var rig = new Rig(viaPanel ? "staged-panel" : "staged");
        if (!viaPanel) rig.TakePanelAway();
        rig.Client.SwitchMode(true);
        if (viaPanel) Assert.True(rig.Panel.Stage(new("paste")));
        else rig.ModeInputs[^1].Press(ShaperInput.V, KeyMods.Ctrl);
        uint id = Assert.Single(rig.Transport.Sent, r => r.Op == "paste").Id;
        rig.Client.OnResult(new ShaperResult(id, "paste", true, 1, 0, "1 cell", new ShaperArgs()));
        Assert.True(rig.Client.ConfirmationPending);

        rig.NextServer();
        rig.Panel.Tick();
        Assert.False(rig.Client.ConfirmationPending);
        rig.Client.SwitchMode(true);
        rig.Tick();
        rig.ModeInputs[^1].Press(ShaperInput.Enter);
        Assert.Single(rig.Transport.Sent, r => r.Op == "paste");
    }

    [Theory]
    [InlineData("G")] // a key Shaper mode takes with any modifier
    [InlineData("Ctrl+Z")] // one it takes with exactly these
    public void The_mode_key_leaves_Shaper_mode_even_when_it_is_one_of_Shaper_s_own_keys(string key)
    {
        using var rig = new Rig("clash" + key.Length);
        rig.Kiln.Run(() =>
        {
            using var binding = KeyBindings.Register(ShaperClient.ModeKeyId + ".clash" + key.Length, key, () => rig.Client.ToggleMode(), "test", "Kiln Shaper");
            rig.Client.TestModeKey = binding;
            rig.Client.SwitchMode(true);
            var input = rig.ModeInputs[^1];
            // Kiln gives the press to Shaper mode's input, never to the binding.
            Assert.True(input.Options.Keys.Contains(binding.Key.VirtualKey) || input.Options.Chords.Contains(binding.Key));
            input.Press(binding.Key.VirtualKey, binding.Key.Mods);
            Assert.False(rig.Client.ModeOn);
            Assert.Empty(rig.Transport.Sent); // and nothing else happened
            rig.Client.TestModeKey = null;
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Opening_Kiln_s_menu_ends_a_held_stroke_instead_of_painting_on_behind_it(bool inShaperMode)
    {
        using var rig = new Rig(inShaperMode ? "overlay-mode" : "overlay-brush");
        rig.Panel.SetMaterial(9);
        if (inShaperMode)
        {
            rig.Client.SwitchMode(true);
            rig.Panel.Choose("ground", "ground.paint");
        }
        else rig.Hands.BrushHeld = true;
        rig.Tick();
        if (inShaperMode) rig.ModeInputs[^1].Press(ShaperInput.Left);
        else { rig.HandInputs.Session!.Down.Add(ShaperInput.Left); rig.HandInputs.Key(ShaperInput.Left, down: true); }
        rig.AnswerDab();
        rig.Now += 1_000;
        rig.Tick();
        Assert.Equal(2, rig.Transport.Sent.Count(r => r.Op == "brush" && !r.Args.Has(BrushAim.EndKey))); // it repeats while held
        rig.AnswerDab();

        rig.Overlay = true; // the button is still down
        for (int i = 0; i < 5; i++) { rig.Now += 1_000; rig.Tick(); }
        Assert.Equal("1", rig.Transport.Sent[^1].Args.Get(BrushAim.EndKey));
        Assert.Equal(2, rig.Transport.Sent.Count(r => r.Op == "brush" && !r.Args.Has(BrushAim.EndKey)));
        rig.Overlay = false; // and closing it doesn't start again by itself
        rig.Now += 1_000;
        rig.Tick();
        Assert.Equal(2, rig.Transport.Sent.Count(r => r.Op == "brush" && !r.Args.Has(BrushAim.EndKey)));
    }

    [Fact]
    public void T_goes_from_the_brush_in_the_hand_to_Shaper_mode_and_back_to_the_brush()
    {
        using var rig = new Rig("brush-mode");
        Assert.False(rig.Client.ModeKeyAllowed());
        rig.Hands.BrushHeld = true;
        rig.Tick();
        var before = rig.HandInputs.Session!;
        rig.HandInputs.Key(ShaperInput.Left, down: true); // T in the middle of a stroke
        int sent = rig.Transport.Sent.Count;
        rig.Client.ToggleMode();
        Assert.True(rig.Client.ModeOn);
        Assert.True(before.Disposed);
        Assert.False(HeldBrush.Active);
        rig.Now += 1_000;
        rig.Tick();
        Assert.Equal(sent, rig.Transport.Sent.Count(r => !r.Args.Has(BrushAim.EndKey))); // the stroke ended with the brush's turn
        Assert.True(rig.ModeInputs[^1].Active);
        rig.Client.ToggleMode();
        Assert.False(rig.Client.ModeOn);
        Assert.False(rig.ModeInputs[^1].Active);
        rig.Tick();
        Assert.True(rig.HandInputs.Session!.Active);
        Assert.True(HeldBrush.Active);
        Assert.Contains(rig.Client.Hints.Top!.Hints, h => h.Label == ShaperLocale.Get("ops.held.brush.ring"));
    }

    [Fact]
    public void While_a_game_menu_has_Shaper_mode_suspended_a_late_wheel_notch_changes_nothing()
    {
        using var rig = new Rig("late-wheel");
        rig.Client.OnSelection(Box(1, 4));
        rig.Client.SwitchMode(true);
        var input = rig.ModeInputs[^1];
        input.Options.OnWheel!(new ToolInputWheel(1, false, KeyMods.None));
        int sent = rig.Transport.Sent.Count;
        Assert.Equal("expand", rig.Transport.Sent[^1].Op);
        input.Dispose();
        input.Options.OnEnd!(ToolInputEnd.GameMenu);
        input.Options.OnWheel!(new ToolInputWheel(1, false, KeyMods.None)); // on its way as the menu opened
        Assert.True(rig.Client.ModeOn);
        Assert.Equal(sent, rig.Transport.Sent.Count);
    }

    [Fact]
    public void A_changed_air_distance_counts_at_once_and_does_not_undo_the_wheel()
    {
        using var rig = new Rig("air");
        double Distance() => (double)typeof(ShaperClient).GetField("airDistance", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(rig.Client)!;
        rig.Client.SwitchMode(true);
        double start = Distance();
        rig.ModeInputs[^1].Options.OnWheel!(new ToolInputWheel(1, false, KeyMods.None)); // nothing selected: the aim point moves
        double wheeled = Distance();
        Assert.NotEqual(start, wheeled);
        rig.Tick();
        Assert.Equal(wheeled, Distance());
        rig.Settings.AirDistance = 20;
        rig.Tick();
        Assert.Equal(20, Distance());
    }

    [Fact]
    public void With_Shaper_idle_a_client_tick_allocates_nothing()
    {
        // The tick runs 60 times a second in every world, whether or not the player ever touches Shaper.
        using var rig = new Rig("idle");
        Assert.True(rig.Client.Connected);
        // Without two parts: "hello" asks Kiln for its client, and the harness has none, which costs a lookup each time; the
        // panel's own tick is the panel's.
        var costly = rig.Client.TickSteps.Where(p => p.Name is not ("hello" or "panel"))
            .Select(p => (p.Name, Bytes: Allocated(p.Step))).Where(p => p.Bytes != 0).ToArray();
        Assert.Empty(costly);
        // The render thread asks the board for its row every frame too, with nothing on it.
        var board = new ShaperHintBoard();
        Assert.Equal(0, Allocated(() => board.Draw(null!, 1920, 1080, 1)));
    }

    /// <summary>What one call allocates on this thread once warm, in bytes.</summary>
    private static long Allocated(Action step)
    {
        for (int i = 0; i < 200; i++) step();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1_000; i++) step();
        return (GC.GetAllocatedBytesForCurrentThread() - before) / 1_000;
    }
}
