using System.Reflection;
using Kiln;
using Kiln.TestKit;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using Xunit;
using Rig = KilnShaper.Tests.ModeToolPickingTests.Rig;

namespace KilnShaper.Tests;

/// <summary>ux-voice: what the screen says. The hint row says what a press does now, the strip what is in the hand and its state,
/// the toast what just happened or why not, the badge the mode and the tool; each thing is said once.</summary>
public sealed class VoiceTests : IDisposable
{
    public VoiceTests() { ShaperTextScale.Use(null); Quiet(); }
    public void Dispose() => Quiet();

    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly SelectionWire Marked = new(SelectionShape.Cuboid, new(4, 4, 0, 8, 4, 8), 1, []);

    // The one toast slot is the whole client's.
    private static void Quiet()
    {
        foreach (var f in typeof(ShaperToastSlot).GetFields(Any).Where(f => !f.IsInitOnly)) f.SetValue(ShaperToasts.Slot, f.FieldType.IsValueType ? Activator.CreateInstance(f.FieldType) : null);
    }

    private static void Run(Action<Rig> test) => ModeToolPickingTests.Run(test);
    private static void Mark(Rig r, SelectionWire? wire = null)
    {
        r.Client.OnSelection(new(r.Client.Selection.Revision + 1, wire ?? Marked, new(4, 4, 0), new(11, 7, 7), 256));
        r.Panel.Tick();
    }
    private static StripWords Strip(Rig r) { r.Tick(); return r.Panel.StripNow(); }
    private static IReadOnlyList<ShaperHint> Row(Rig r) { r.Tick(); return r.Hints.Top!.Hints; }
    private static string[] Labels(Rig r) => Row(r).Select(h => h.Label).ToArray();
    private static void AimAt(Rig r, CellPos? cell, bool air = false) =>
        r.Client.SetTarget(cell is { } c ? new(c, air, null, air ? ShaperTargetKind.Air : ShaperTargetKind.Terrain) : null);
    // Where the client's messages go: plain ones, and the red ones.
    private static (List<string> Told, List<string> Refused) Listen(Rig r)
    {
        var (told, refused) = (new List<string>(), new List<string>());
        typeof(ShaperClient).GetProperty("Say", Any)!.SetValue(r.Client, (Action<string?>)(t => { if (t is { Length: > 0 }) told.Add(t); }));
        typeof(ShaperClient).GetProperty("Alert", Any)!.SetValue(r.Client, (Action<string>)refused.Add);
        return (told, refused);
    }
    private static void Bind(string action, string chord) => Assert.True(KeyBindings.Rebind("kiln-shaper.tool." + action, chord));
    private static IDisposable Language(string id) => ShaperLocale.Scope(JsonLocale.FromFolder(Path.Combine(TuningTests.FindRoot(), "locales"), id));

    // ---- the hint row ----

    [Fact]
    public void The_hint_row_follows_a_ball_from_the_first_click_to_the_last() => Run(r =>
    {
        r.Client.Shortcuts.Register();
        Assert.True(r.Panel.Choose("shapes", "shapes.sphere"));
        r.Panel.Close();
        AimAt(r, new(20, 6, 20));
        var first = Row(r)[0];
        Assert.Equal((ShaperHintInput.LeftClick, "Preview here", true), (first.Input, first.Label, first.Main));
        Assert.DoesNotContain(Row(r), h => h.Key == "Enter" || h.Or == "Enter" || h.Label == "Pick it up");

        r.Click();
        Assert.DoesNotContain(Row(r), h => h.Input == ShaperHintInput.LeftClick); // still being built: a click on it does nothing
        Assert.Contains("Pick it up", Labels(r));

        r.Ready(r.Transport.Sent[^1]);
        first = Row(r)[0]; // on the preview: the click makes it, and Enter does the same
        Assert.Equal((ShaperHintInput.LeftClick, "Place it", true, "Enter"), (first.Input, first.Label, first.Main, first.Or));

        AimAt(r, new(80, 6, 20)); // elsewhere: the click moves it, Enter still makes it
        var row = Row(r);
        Assert.Equal((ShaperHintInput.LeftClick, "Move preview here", true), (row[0].Input, row[0].Label, row[0].Main));
        Assert.Contains(row, h => h is { Key: "Enter", Label: "Place it", Main: false });

        AimAt(r, new(60, 6, 20), air: true);
        Assert.Contains("Nearer / farther", Labels(r));
        AimAt(r, new(60, 6, 20));
        Assert.DoesNotContain("Nearer / farther", Labels(r));

        Assert.True(r.Panel.Apply());
        Assert.Equal(["Tools", "Stop"], Labels(r)); // it is being made: no click does anything
    });

    [Fact]
    public void The_hint_row_says_what_to_do_with_an_area_and_which_way_the_wheel_goes() => Run(r =>
    {
        r.Client.Shortcuts.Register();
        Assert.Equal(["Corner 1", "Corner 2", "Tools"], Labels(r).Take(3));
        Assert.True(Row(r)[0].Main);
        r.Client.OnSelection(new(1, null, new(4, 4, 0), null, 0));
        Assert.Equal((false, true), (Row(r)[0].Main, Row(r)[1].Main)); // the corner still to come
        Mark(r);
        var row = Row(r);
        Assert.Equal(("Tab", "Choose a tool", true), (row[0].Key, row[0].Label, row[0].Main));
        Assert.DoesNotContain("Tools", Labels(r)); // Tab is said once
        Assert.Contains(row, h => h is { Input: ShaperHintInput.Wheel, Key: "", Label: "Longer" or "Taller" or "Deeper" });
        Assert.Contains(row, h => h is { Input: ShaperHintInput.Wheel, Key: "Shift", Label: "All sides" });
        Assert.Contains(row, h => h is { Input: ShaperHintInput.BothClicks, Label: "Corners" });
        Assert.Contains(row, h => h is { Key: "Esc", Label: "Unmark" });
    });

    [Fact]
    public void A_brush_holds_and_an_open_card_has_no_row() => Run(r =>
    {
        r.Client.Shortcuts.Register();
        foreach (var (tool, says) in new[] { ("ground.add", "Hold to raise"), ("ground.dig", "Hold to dig"), ("ground.smooth", "Hold to smooth"), ("ground.flatten", "Hold to level"), ("ground.paint", "Hold to paint") })
        {
            Assert.True(r.Panel.Choose("ground", tool));
            r.Panel.Close();
            Assert.Equal((ShaperHintInput.LeftClick, says, true), (Row(r)[0].Input, Row(r)[0].Label, Row(r)[0].Main));
        }
        Assert.True(r.Panel.OpenJob("ground"));
        Assert.Empty(Row(r)); // the card names its own keys
    });

    [Fact]
    public void There_is_no_row_while_the_side_panel_or_Kiln_s_menu_has_the_pointer() => Run(r =>
    {
        r.Client.Shortcuts.Register();
        Assert.True(r.Panel.Choose("ground", "ground.add"));
        r.Panel.Close();
        Assert.Contains("Hold to raise", Labels(r));
        r.Panel.ToggleSideFocus();
        Assert.True(r.Panel.SideFocus);
        Assert.Empty(Row(r)); // a click goes to the panel, not to the ground
        r.Panel.ToggleSideFocus();
        Assert.Contains("Hold to raise", Labels(r));

        bool menu = true;
        typeof(ShaperClient).GetProperty("OverlayOpen", Any)!.SetValue(r.Client, (Func<bool>)(() => menu));
        Assert.Empty(Row(r));
        menu = false;
        Assert.Contains("Hold to raise", Labels(r));
    });

    [Fact]
    public void The_row_names_the_player_s_own_keys_and_controller_buttons() => Run(r =>
    {
        r.Client.Shortcuts.Register();
        Assert.True(r.Panel.Choose("ground", "ground.add"));
        r.Panel.Close();
        ShaperHint Hint(string label) => Assert.Single(Row(r), h => h.Label == label);
        Assert.Equal((ShaperHintInput.Wheel, "Shift", ""), (Hint("Size").Input, Hint("Size").Key, Hint("Size").Or ?? ""));

        // A controller button beside the wheel: both work.
        Bind("grow", "Pad:LB+Up"); Bind("shrink", "Pad:LB+Down");
        var size = Hint("Size");
        if (size.Input == ShaperHintInput.Wheel) Assert.Equal("Pad:LB+Up / Pad:LB+Down", size.Or);
        else Assert.Contains("Pad:LB+Up", size.Key);
        Assert.Equal(ShaperHud.SpareSize, size.Spare); // it still leaves a long row last

        // The left click on a key, with the button beside it.
        Bind("primary", "F"); Bind("primary", "Pad:RT");
        var click = Hint("Hold to raise");
        Assert.Equal(ShaperHintInput.Key, click.Input);
        Assert.StartsWith("F", click.Key);
        Assert.Contains("Pad:RT", click.Key);
        Assert.True(click.Main);

        // The wheel moved to keys.
        Bind("stronger", "PageUp"); Bind("weaker", "PageDown");
        Assert.Equal(ShaperHintInput.Key, Hint("Strength").Input);
        Assert.Contains("PageUp", Hint("Strength").Key);
    });

    [Fact]
    public void A_middle_button_beside_another_way_is_words_and_not_MOUSEMIDDLE()
    {
        Assert.Equal("MIDDLE BUTTON / PAD:X", ShaperHintBoard.CapText("MouseMiddle / Pad:X"));
        Assert.Equal("SHIFT+K", ShaperHintBoard.CapText("Shift+K"));
        Assert.Equal("//wand", ShaperHintBoard.CapText("//wand"));
        using var texts = Language("ko-kr");
        Assert.Equal("가운데 버튼", ShaperHintBoard.CapText("MouseMiddle"));
    }

    [Fact]
    public void The_free_hammer_and_a_Curve_without_a_point_promise_nothing_that_does_nothing()
    {
        var hammer = Hands.Row(new PanelSessionTests.Session().Selection, true, 12, new FreeHammer(), EscapeStep.Disarm);
        Assert.DoesNotContain(hammer.Hints, h => h.Input == ShaperHintInput.LeftClick);
        Assert.Contains(hammer.Hints, h => h.Label == "Nearer / farther");
        var curve = new CurveTool(new PanelSessionTests.Session());
        Assert.Equal("Add point", Assert.Single(curve.Hints).Label);
        Assert.Same(curve.Hints, curve.Hints);
    }
    private sealed class FreeHammer : IShaperTool
    {
        public string Name => "Build in the air";
        public string ClickHint => Name;
        public HandTool? InHand => new(HandKind.Prop, "", Name) { Keys = HandKeys.Distance | HandKeys.Lift };
        public void Primary(ShaperToolClick click) { }
    }

    [Theory, InlineData("en-us"), InlineData("ko-kr")]
    public void Every_row_fits_whole_with_seven_hints_at_most_at_140_percent_on_a_small_screen(string language)
    {
        var seen = new List<(string What, ShaperHintRow Row)>();
        using (Language(language))
        {
            Run(r =>
            {
                r.Client.Shortcuts.Register();
                using var again = Language(language);
                void See(string what) { r.Tick(); seen.Add((what, r.Hints.Top!)); }
                See("nothing");
                Mark(r); See("marked");
                AimAt(r, new(60, 6, 20), air: true); See("marked, air");
                foreach (var (job, tool) in new[] { ("fill", "fill.walls"), ("shapes", "shapes.wedge"), ("shapes", "shapes.sphere"), ("fill", "fill.clearcube"), ("copy", "copy.paste"), ("ground", "ground.add"), ("ground", "ground.paint") })
                {
                    Assert.True(r.Panel.Choose(job, tool));
                    r.Panel.Close();
                    See(tool);
                    if (r.Client.Hand!.Kind is not (HandKind.Shape or HandKind.Paste or HandKind.ClearCube)) continue;
                    AimAt(r, new(20, 6, 20)); r.Tick(); r.Click(); r.Ready(r.Transport.Sent[^1]);
                    See(tool + ", ready");
                    AimAt(r, new(60, 6, 20), air: true); See(tool + ", ready, air");
                }
            });
            Assert.Contains(seen, s => s.Row.Hints.Count > ShaperHintBoard.MostHints); // there is something to leave out
            foreach (var (w, h, ts) in new[] { (1280f, 720f, 1.4f), (1280f, 720f, 1f), (1920f, 1080f, 1.4f) })
            {
                float u = new ShaperUiLayout(w, h, h / 1080f, ts).HudUnit;
                foreach (var (what, row) in seen)
                {
                    string at = $"{language} {what} at {w}x{h}, {ts:P0}";
                    var parts = ShaperHintBoard.Lay(row, w, h, u, RingTextFont.Width, ts);
                    var words = parts.Where(p => p.Piece == HintPiece.Label).ToArray();
                    Assert.InRange(words.Length, 1, ShaperHintBoard.MostHints);
                    Assert.All(parts, p => Assert.True(p.X0 >= 0 && p.X1 <= w, $"{at}: {p.Text}"));
                    Assert.All(words, p => Assert.Equal(ShaperHintBoard.LabelSize * ts * u, p.Size, 2)); // left out, never shrunk
                    // What stays: every click, the way to make it and Esc.
                    foreach (var hint in row.Hints.Where(x => x.Spare == 0)) Assert.True(words.Any(p => p.Text == hint.Label), $"{at}: '{hint.Label}' is gone");
                }
            }
        }
    }

    [Fact]
    public void The_tools_go_first_and_the_size_last_when_a_row_is_too_long()
    {
        int[] order = [ShaperHud.SpareTools, ShaperHud.SpareMaterial, ShaperHud.SpareDistance, ShaperHud.SpareMirror, ShaperHud.SpareCorners,
            ShaperHud.SpareStrength, ShaperHud.SpareTurn, ShaperHud.SpareLift, ShaperHud.SpareSize];
        Assert.Equal(order.OrderDescending(), order);
        var hints = order.Select(n => ShaperHint.Press("K", "word" + n) with { Spare = n }).Prepend(ShaperHint.Left("click")).ToList();
        string[] Left(float width) => ShaperHintBoard.Lay(new(hints), width, 1080, 1, RingTextFont.Width).Where(p => p.Piece == HintPiece.Label).Select(p => p.Text).ToArray();
        Assert.Equal(["click", "word6", "word5", "word4", "word3", "word2", "word1"], Left(4000)); // seven at most
        Assert.Equal(["click", "word1"], Left(200));
        Assert.Equal(["click"], Left(60));
    }

    [Fact]
    public void A_mouse_button_among_the_keys_is_a_picture_and_two_ways_are_joined_by_or()
    {
        var parts = ShaperHintBoard.Lay(new([ShaperHint.Press("MouseMiddle", "Take material"), ShaperHint.Press("Shift+MouseMiddle", "Other"),
            ShaperHint.Left("Place it") with { Or = "Enter" }]), 1920, 1080, 1, RingTextFont.Width);
        Assert.DoesNotContain(parts, p => p.Text.Contains("MOUSE", StringComparison.OrdinalIgnoreCase));
        Assert.Equal([ShaperHintInput.MiddleClick, ShaperHintInput.MiddleClick, ShaperHintInput.LeftClick], parts.Where(p => p.Piece == HintPiece.Mouse).Select(p => p.Input));
        Assert.Equal(["SHIFT", "ENTER"], parts.Where(p => p.Piece == HintPiece.Key).Select(p => p.Text));
        Assert.Contains(parts, p => p is { Piece: HintPiece.Join, Text: "or" });
    }

    [Fact]
    public void An_Outline_offers_only_what_its_points_allow()
    {
        string[] At(int points) => new OutlineTool(new PanelSessionTests.Session(), () => new(AreaForm.Outline, new CellPos[points], points > 0)).Hints.Select(h => h.Label).ToArray();
        Assert.Single(At(0));
        Assert.Equal(2, At(1).Length);
        Assert.Equal(At(1), At(2));
        Assert.Equal(4, At(3).Length);
    }

    // ---- the strip ----

    [Fact]
    public void The_strip_says_the_tool_its_values_and_what_is_going_on() => Run(r =>
    {
        r.Panel.SetGrid(.5, default);
        Assert.Equal(("Mark area", "", "No area marked yet."), Said(Strip(r)));
        r.Client.OnSelection(new(1, null, new(4, 4, 0), null, 0));
        Assert.Equal("One corner set. The other one is next.", Strip(r).State);
        Mark(r);
        Assert.Equal(("Area", "8 × 4 × 8 cells · 4 × 2 × 4 m", "Marked. Choose what to do with it."), Said(Strip(r)));

        Assert.True(r.Panel.Choose("shapes", "shapes.sphere"));
        r.Panel.Close();
        AimAt(r, new(20, 6, 20));
        var ball = Strip(r);
        Assert.Equal(("Ball", "9 cells across · Stone", "Follows your crosshair"), Said(ball));
        Assert.Equal(new ItemId(77), Assert.Single(ball.Pictures).Icon);
        AimAt(r, new(60, 6, 20), air: true);
        Assert.StartsWith("In the air, ", Strip(r).State);
        AimAt(r, new(20, 6, 20));
        r.Tick(); r.Click();
        Assert.Equal("Building the preview…", Strip(r).State);
        r.Ready(r.Transport.Sent[^1]);
        Assert.Equal(("Preview. Nothing is made yet.", true), (Strip(r).State, Strip(r).Waits));
        Assert.True(r.Panel.Apply());
        uint job = r.Transport.Sent[^1].Id;
        Assert.Equal("Making it…", Strip(r).State);
        r.Client.OnProgress(new(job, ShaperJobState.Running, 5, 10, "Working")); r.Panel.Tick();
        Assert.Equal("Making it · 50%", Strip(r).State);
        r.Client.OnResult(new(job, "sphere", true, 7, 100, "Placed 100 cells.", new())); r.Panel.Tick();
        Assert.Equal("Made.", Strip(r).State);
        r.Now += ShaperPanel.StripDoneMs;
        Assert.Equal("Follows your crosshair", Strip(r).State);

        static (string, string, string) Said(StripWords w) => (w.Name, w.Line, w.State);
    });

    [Fact]
    public void The_strip_shows_a_mix_as_a_mix_and_names_an_area_s_shape_and_a_brush_s_ground() => Run(r =>
    {
        r.Panel.SetMaterials([new(9, "Stone", "Blocks", new(77), new(1, 2, 3, 4)), new(12, "Clay", "Ground", new(78), new(5, 6, 7, 8))]);
        Mark(r);
        Assert.True(r.Panel.Choose("fill", "fill.set"));
        var mix = (Dictionary<byte, int>)typeof(ShaperPanel).GetField("mix", Any)!.GetValue(r.Panel)!;
        (mix[9], mix[12]) = (2, 1);
        r.Panel.Close();
        var strip = Strip(r);
        Assert.Equal(2, strip.Pictures.Count);
        Assert.EndsWith("Stone ×2 + Clay ×1", strip.Line);
        Assert.Equal("Works on the marked area.", strip.State);
        mix.Clear();
        Mark(r, AreaShapes.SphereWire(new CellPos(0, 0, 0), 2));
        Assert.StartsWith("Ball · 5 × 5 × 5 cells", Strip(r).Line);

        Assert.True(r.Panel.Choose("ground", "ground.flatten"));
        r.Panel.Close();
        AimAt(r, new(20, 6, 20));
        Assert.Equal("Levels to the height where you press.", Strip(r).State);
        AimAt(r, new(60, 6, 20), air: true);
        Assert.Equal("No ground there. Point at the ground.", Strip(r).State);
    });

    [Fact]
    public void The_strip_drops_the_material_s_name_first_and_the_size_last()
    {
        var words = new StripWords("Ball", [new("9 cells across"), new("8 high", 1), new("strength 50%", 4), new("Stone", 6)], "", []);
        static float Letters(string s) => s.Length;
        Assert.Equal("9 cells across · 8 high · strength 50% · Stone", words.Fitting(99, Letters));
        Assert.Equal("9 cells across · 8 high · strength 50%", words.Fitting(44, Letters));
        Assert.Equal("9 cells across · 8 high", words.Fitting(30, Letters));
        Assert.Equal("9 cells across", words.Fitting(5, Letters));
    }

    // ---- the toast ----

    [Fact]
    public void A_refusal_stays_until_it_could_be_read_and_the_plain_message_comes_after_it()
    {
        var slot = new ShaperToastSlot();
        slot.Show("Marked.", 1000);
        slot.Show("You cannot build here.", 1100, refused: true);
        Assert.Equal(("You cannot build here.", true), (slot.At(1100)!.Value.Text, slot.At(1100)!.Value.Refusal)); // it wins at once
        slot.Show("Ball ready", 1200);
        Assert.Equal("You cannot build here.", slot.At(1200)!.Value.Text);
        Assert.Equal("You cannot build here.", slot.At(1100 + ShaperToastSlot.RefusalMs - 1)!.Value.Text);
        Assert.Equal(("Ball ready", false), (slot.At(1100 + ShaperToastSlot.RefusalMs)!.Value.Text, slot.At(1100 + ShaperToastSlot.RefusalMs)!.Value.Refusal));
        slot.Show("Nothing to undo.", 5000, refused: true);
        slot.Show("Another reason.", 5100, refused: true); // the newest reason
        Assert.Equal("Another reason.", slot.At(5100)!.Value.Text);
        // The same words twice are one toast that stays longer, not one that starts again.
        slot.Show("Another reason.", 6000, refused: true);
        Assert.Equal(1f, slot.At(6000)!.Value.Alpha);
        Assert.NotNull(slot.At(6000 + ShaperToastSlot.RefusalMs - 200));
    }

    [Fact]
    public void A_long_refusal_keeps_its_whole_reading_time_and_old_news_does_not_follow_it()
    {
        string why = new('a', 100); // about 7 s to read
        long read = ShaperToastSlot.ShowMsFor(why);
        Assert.True(read > ShaperToastSlot.RefusalMs + 2000);
        var slot = new ShaperToastSlot();
        slot.Show(why, 1000, refused: true);
        slot.Show("Marked.", 1000 + read - 1000);
        Assert.Equal(why, slot.At(1000 + read - 1)!.Value.Text);
        Assert.Equal("Marked.", slot.At(1000 + read)!.Value.Text);
        Assert.Equal(1f, slot.At(1000 + read + ShaperToastSlot.ShowMs / 2)!.Value.Alpha);
        // Said right at the start of a very long one: by its end nobody knows what "Marked." is about.
        slot = new();
        string longest = new('a', 1000);
        slot.Show(longest, 1000, refused: true);
        slot.Show("Marked.", 1100);
        Assert.Equal(longest, slot.At(1000 + ShaperToastSlot.MostMs - 1)!.Value.Text);
        Assert.Null(slot.At(1001 + ShaperToastSlot.MostMs));
    }

    [Fact]
    public void A_refusal_under_the_open_ring_can_still_be_read_when_the_ring_has_closed()
    {
        var slot = new ShaperToastSlot();
        slot.Show("You cannot build here.", 1000, refused: true);
        long closed = 1000 + 3 * ShaperToastSlot.RefusalMs;
        for (long now = 1000; now <= closed; now += 100) Assert.NotNull(slot.At(now, covered: true));
        Assert.Equal(1f, slot.At(closed + ShaperToastSlot.RefusalMs - ShaperToastSlot.FadeMs - ShaperUiMotion.TextMs)!.Value.Alpha);
        Assert.Null(slot.At(closed + ShaperToastSlot.RefusalMs + 1));
        // A plain message is no reason to wait: it goes when its time is over.
        slot.Show("Marked.", 20_000);
        Assert.NotNull(slot.At(20_000 + ShaperToastSlot.ShowMs - 1, covered: true));
        Assert.Null(slot.At(20_001 + ShaperToastSlot.ShowMs, covered: true));
    }

    [Fact]
    public void Korean_gets_the_time_its_syllables_take()
    {
        string korean = new('가', 50), english = new('a', 100);
        Assert.Equal(ShaperToastSlot.ShowMsFor(english), ShaperToastSlot.ShowMsFor(korean));
        // The longest refusals of both languages read whole before they fade.
        foreach (string language in new[] { "en-us", "ko-kr" })
        {
            using var texts = Language(language);
            string text = ShaperToasts.Words(new(1, "undo", RefusalCode.Protected, ShaperLocale.Get("errors.bases.keep_inside")));
            Assert.InRange(ShaperToastSlot.ShowMsFor(text), ShaperToastSlot.RefusalMs, ShaperToastSlot.MostMs - 1);
        }
    }

    [Fact]
    public void Good_news_is_not_red_and_a_refusal_is() => Run(r =>
    {
        r.Client.Shortcuts.Register();
        var (told, refused) = Listen(r);
        // No ground under a brush: why the press did nothing.
        r.Client.OnRefusal(new(900, "brush", RefusalCode.Nothing, "No ground there."));
        Assert.Equal((0, "No ground there."), (told.Count, Assert.Single(refused)));
        refused.Clear();

        // The panel's own: a brush the server set up, and one it turned down.
        var plain = new List<string>(); var red = new List<string>();
        typeof(ShaperPanel).GetProperty("EscapeToast", Any | BindingFlags.Public)!.SetValue(r.Panel, (Action<string>)plain.Add);
        r.Panel.Say = red.Add;
        void Answer(bool ok, string text)
        {
            typeof(ShaperPanel).GetField("brushSetUpId", Any)!.SetValue(r.Panel, 777u);
            if (ok) r.Client.OnResult(new(777, "brush", true, 0, 0, text, new())); else r.Client.OnRefusal(new(777, "brush", RefusalCode.Base, text));
            r.Panel.Tick();
        }
        r.Panel.Close();
        Answer(true, "Brush ready.");
        Assert.Equal((0, "Brush ready."), (red.Count, Assert.Single(plain)));
        Answer(false, "Not allowed.");
        Assert.Equal("Not allowed.", Assert.Single(red));
        Assert.Single(plain);
    });

    [Fact]
    public void A_held_brush_tells_an_undo_plainly_and_a_refused_one_in_red()
    {
        var session = new PanelSessionTests.Session();
        List<string> red = [], told = [];
        Tools.HeldBrush.Reset();
        using var brush = new Tools.BrushController(() => 1, () => true, session, () => null, new("dig", 6, .5, "smooth"), red.Add, (_, _) => { }, _ => { },
            hints: new ShaperHintBoard(), post: a => a(), clock: () => 1000, tell: told.Add);
        var asked = (HashSet<uint>)typeof(Tools.BrushController).GetField("historyRequests", Any)!.GetValue(brush)!;
        uint undo = session.Send("undo"); asked.Add(undo);
        session.Answer(undo);
        Assert.Single(told);
        Assert.Empty(red);
        uint again = session.Send("undo"); asked.Add(again);
        typeof(Tools.BrushController).GetMethod("SyncRefused", Any)!.Invoke(brush, [new ShaperRefusal(again, "undo", RefusalCode.Base, "Someone else's base.")]);
        Assert.Equal("Someone else's base. The change stays in your history.", Assert.Single(red));
        Assert.Single(told);
        Tools.HeldBrush.Reset();
    }

    [Fact]
    public void Losing_the_right_says_why_the_mode_ended() => Run(r =>
    {
        r.Client.Shortcuts.Register();
        var (told, refused) = Listen(r);
        ShaperWelcome With(string text) => new(ShaperProtocol.Version, new(false, false, "", ShaperTabs.None, 0, 0, 0, false, false, false, false, false, false, 0, text), .5);
        Assert.True(r.Client.ModeOn);
        r.Client.OnWelcome(With("An admin turned Shaper off for you."));
        Assert.False(r.Client.ModeOn);
        Assert.Equal("An admin turned Shaper off for you.", Assert.Single(refused));
        r.Client.OnWelcome(With("An admin turned Shaper off for you.")); // said once
        Assert.Single(refused);
        Assert.Empty(told);
    });

    [Theory, InlineData("en-us"), InlineData("ko-kr")]
    public void A_toast_wraps_and_is_never_cut(string language)
    {
        using var texts = Language(language);
        // The longest answers: two sentences, at 140 % on a small screen.
        string[] answers =
        [
            ShaperToasts.Words(new(1, "undo", RefusalCode.Protected, ShaperLocale.Get("errors.bases.keep_inside"))),
            ShaperLocale.Get("ops.wand.given"), ShaperLocale.Get("errors.still_copying"),
            // what a big Cut can answer: objects outside a base, and chests nobody opened
            "Moved 1,048,576 cells and 214 objects. " + ShaperLocale.Get("props.outside_base_other", "214 objects") + " " + ShaperLocale.Get("props.unopened_other", 12),
            "This spot belongs to somebody else's base. Ask an admin for the right to build there, or move the area.",
        ];
        foreach (var (w, h, ts) in new[] { (1280f, 720f, 1.4f), (1920f, 1080f, 1.4f), (1920f, 1080f, 1f) })
        {
            float u = new ShaperUiLayout(w, h, h / 1080f, ts).HudUnit;
            foreach (string text in answers)
            {
                var (lines, size) = ShaperModeHud.WrapToast(text, w, u, ts, RingTextFont.Measure);
                Assert.Equal(ShaperModeHud.ToastSize * ts * u, size, 3); // wrapped, not shrunk
                Assert.Equal(text.Replace(" ", ""), string.Concat(lines).Replace(" ", ""));
                var box = ShaperModeHud.LayToast(w, u, lines.Max(l => RingTextFont.Width(l, size)), ts, lines.Count);
                Assert.True(box.X0 >= 0 && box.X1 <= w && box.Y1 < h * .5f, $"{language} '{text}' at {w}x{h}, {ts:P0}: {box}");
                Assert.True(box.Y1 - box.Y0 >= lines.Count * size * 1.2f);
            }
        }
    }

    [Fact]
    public void A_result_and_a_refusal_are_told_when_no_card_shows_them() => Run(r =>
    {
        void Made(string text)
        {
            Assert.True(r.Panel.Stage(new("cut")));
            r.Ready(r.Transport.Sent[^1]);
            Assert.True(r.Panel.Apply());
            r.Client.OnResult(new(r.Transport.Sent[^1].Id, "cut", true, 7, 100, text, new()));
            r.Panel.Tick();
        }
        var said = new List<string>();
        typeof(ShaperPanel).GetProperty("EscapeToast", Any | BindingFlags.Public)!.SetValue(r.Panel, (Action<string>)said.Add);
        r.Panel.Close();
        Made("Cut 100 cells.");
        Assert.Equal("Cut 100 cells.", Assert.Single(said));
        Assert.True(r.Panel.OpenJob("ground"));
        Made("Cut 200 cells."); // the open card's footer says it
        Assert.Single(said);
    });

    [Fact]
    public void An_undo_that_was_turned_down_says_the_change_stays()
    {
        Assert.Equal("Someone else's base. The change stays in your history.", ShaperToasts.Words(new(1, "undo", RefusalCode.Base, "Someone else's base.")));
        Assert.EndsWith("stays in your history.", ShaperToasts.Words(new(1, "redo", RefusalCode.OutsideOwnBases, "Not here.")));
        Assert.Equal("Nothing to undo.", ShaperToasts.Words(new(1, "undo", RefusalCode.Nothing, "Nothing to undo.")));
        Assert.Equal("Someone else's base.", ShaperToasts.Words(new(1, "set", RefusalCode.Base, "Someone else's base.")));
    }

    [Fact]
    public void Turning_the_mode_on_says_so_and_nothing_the_strip_says() => Run(r =>
    {
        Assert.Equal(("Shaper mode on", "Shaper mode off"), (ShaperModeText.On, ShaperModeText.Off));
        Assert.Equal("Shaper mode · Mark area", ShaperModeText.Badge(null));
        Assert.Equal("Hold the Shaper Wand or the Shaper Brush to use Shaper mode. Type //wand to get a wand.", ShaperLocale.Get("toasts.mode_key_needs_wand"));
        Assert.EndsWith("T opens all tools.", ShaperLocale.Get("ops.wand.given"));
    });

    // ---- the reminders ----

    [Fact]
    public void Control_reminders_are_remembered()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            Assert.True(new ShaperClientSettings().ControlReminders); // an older file without it: on
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "kiln-shaper");
            using (var panel = new ShaperPanel(new PanelSessionTests.Session())) Assert.True(Shown(panel));
            Assert.True(ShaperPanel.SaveReminders(config, false, out string error), error);
            Assert.False(config.Value.ControlReminders);
            using (var next = new ShaperPanel(new PanelSessionTests.Session())) Assert.False(Shown(next)); // after a restart
            Assert.False(ShaperPanel.SaveReminders(null, true, out error));
            Assert.NotEqual("", error);
        });
        static bool Shown(ShaperPanel p) => (bool)typeof(ShaperPanel).GetProperty("showTips", Any)!.GetValue(p)!;
    }

    [Fact]
    public void The_first_tip_comes_back_and_stays_until_it_is_dismissed()
    {
        string? disk = "[11]";
        var progress = new PanelHelpProgress(() => disk, json => disk = json) { Player = 11 };
        using var panel = new ShaperPanel(new PanelSessionTests.Session()) { HelpProgress = progress };
        Assert.False(progress.Visible);
        panel.ShowFirstTip();
        Assert.True(progress.Visible);
        Assert.Contains("beside the tool ring", panel.Message);
        Assert.True(panel.Choose("ground", "ground.smooth"));
        panel.ObserveHelpUse(); // the player asked for it: using a tool does not take it away
        Assert.True(progress.Visible);
        progress.Flush();
        Assert.Equal("[]", disk);
        progress.Complete(); // "Got it"
        Assert.False(progress.Visible);
    }

    // ---- the world ----

    [Fact]
    public void The_dot_on_the_crosshair_is_gone_while_the_ring_has_words_there() => Run(r =>
    {
        r.Client.Shortcuts.Register();
        r.Tick();
        Assert.True(r.Client.AimDotShown);
        r.Panel.TabDown(); r.Panel.TabUp();
        Assert.True(r.Panel.PickerOpen);
        Assert.False(r.Client.AimDotShown);
        r.Panel.Back();
        Assert.False(r.Panel.PickerOpen);
        Assert.True(r.Client.AimDotShown);
    });

    [Fact]
    public void A_shape_s_ghost_leaves_its_size_to_the_strip_and_the_brush_says_the_same_width()
    {
        AimShape Of(string op) => AimShape.Of(op, new Dictionary<string, string> { ["radius"] = "4", ["height"] = "8" }, 0);
        foreach (string op in new[] { "sphere", "cyl", "wedge", "arch", "clearcube" }) Assert.True(Of(op).SizeOnStrip, op);
        Assert.True(AimShape.OfCopy(new CellBox(0, 0, 0, 3, 3, 3), null, 0).SizeOnStrip);
        Assert.False(Of("line").SizeOnStrip); // the strip says how thick it is, not how long
        using var texts = Language("en-us");
        Assert.StartsWith(BrushFootprint.Across(4) + " across", BrushFootprint.Label(new BrushLook("add", 4, .6, "none", 0, 0)));
        Assert.Equal(9, BrushFootprint.Across(4));
    }

    // ---- the ring ----

    [Fact]
    public void The_ring_s_needle_stays_off_the_words_in_the_middle()
    {
        // The words keep to the disc less its inset; the needle's flat end lies on that circle (it covered "FILL & CLEAR").
        float end = (RingLook.NeedleTip - RingLook.NeedleUnits) * MathF.Cos(RingLook.NeedleHalfDegrees * MathF.PI / 180);
        Assert.InRange(end, RingTextLayout.CentreRadius - RingTextLayout.CentreInset - 1.5f, RingLook.NeedleTip);
        Assert.True(RingLook.NeedleTip <= PaletteGeometry.InnerRadius);
    }

    [Fact]
    public void Words_on_the_lit_cream_have_no_shadow()
    {
        Assert.Equal(TextStyle.Plain, ShaperPanel.OnCream(1));
        Assert.Equal(TextStyle.Shadow, ShaperPanel.OnCream(0));
    }

    [Fact]
    public void Clear_s_picture_stands_out_on_the_slate_and_on_the_cream()
    {
        var (w, h, pixels) = Pixels(PanelArt.OpPicture("excavate"));
        double r = 0, g = 0, b = 0; int n = 0;
        for (int i = 0; i < w * h; i++) if (pixels[i * 4 + 3] > 200) { r += pixels[i * 4]; g += pixels[i * 4 + 1]; b += pixels[i * 4 + 2]; n++; }
        Assert.True(n > w * h / 20, $"only {n} of {w * h} pixels");
        double Light(double x) { x /= 255; return x <= .04045 ? x / 12.92 : Math.Pow((x + .055) / 1.055, 2.4); }
        double L(double x, double y, double z) => .2126 * Light(x) + .7152 * Light(y) + .0722 * Light(z);
        double Contrast(double a, double c) => (Math.Max(a, c) + .05) / (Math.Min(a, c) + .05);
        double mine = L(r / n, g / n, b / n);
        Assert.True(Contrast(mine, L(24, 26, 38)) >= 2.5 && Contrast(mine, L(236, 228, 206)) >= 2.5, $"{Contrast(mine, L(24, 26, 38)):0.0} on slate, {Contrast(mine, L(236, 228, 206)):0.0} on cream");
    }

    // An 8-bit RGBA PNG without filtering, as PanelArt writes it.
    private static (int W, int H, byte[] Rgba) Pixels(byte[] png)
    {
        int At(int i) => System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(i));
        int w = At(16), h = At(20);
        using var data = new MemoryStream();
        for (int i = 8; i < png.Length; i += At(i) + 12) if (System.Text.Encoding.ASCII.GetString(png, i + 4, 4) == "IDAT") data.Write(png, i + 8, At(i));
        data.Position = 0;
        using var z = new System.IO.Compression.ZLibStream(data, System.IO.Compression.CompressionMode.Decompress);
        using var raw = new MemoryStream(); z.CopyTo(raw);
        var bytes = raw.ToArray(); var rgba = new byte[w * h * 4];
        for (int y = 0; y < h; y++) { Assert.Equal(0, bytes[y * (w * 4 + 1)]); Array.Copy(bytes, y * (w * 4 + 1) + 1, rgba, y * w * 4, w * 4); }
        return (w, h, rgba);
    }

    /// <summary>A cut that waits needs Enter: nothing else in the row is gold then.</summary>
    [Fact]
    public void Only_Enter_is_gold_while_a_cut_waits() => Run(r =>
    {
        r.Client.Shortcuts.Register();
        Mark(r);
        AimAt(r, new(20, 6, 20));
        Assert.Equal(2, Row(r).Count(h => h.Main)); // choose a tool, or make the area taller first
        r.Input.Press(ShaperInput.X, KeyMods.Ctrl);
        r.Input.Release(ShaperInput.X);
        r.Ready(r.Transport.Sent[^1]);
        Assert.Equal("Cut it", Assert.Single(Row(r), h => h.Main).Label);
    });

    /// <summary>The middle button gives its material to the tool in the hand. A tool that has none is put away for Paint, so its row
    /// doesn't offer that.</summary>
    [Fact]
    public void Only_a_tool_with_a_material_offers_to_take_one() => Run(r =>
    {
        r.Client.Shortcuts.Register();
        AimAt(r, new(20, 6, 20));
        string take = TerrainSampleText.HintLabel();
        foreach (var (job, tool, takes) in new[] { ("ground", "ground.add", true), ("ground", "ground.paint", true), ("ground", "ground.dig", false), ("ground", "ground.smooth", false),
            ("ground", "ground.flatten", false), ("shapes", "shapes.sphere", true), ("shapes", "shapes.line", true), ("fill", "fill.clearcube", false), ("copy", "copy.paste", false) })
        {
            Assert.True(r.Panel.Choose(job, tool), tool);
            r.Panel.Close();
            Assert.True(takes == Labels(r).Contains(take), tool);
        }
        var grant = r.Client.Grant;
        r.Client.OnWelcome(new(ShaperProtocol.Version, grant with { Tabs = grant.Tabs & ~ShaperTabs.Brush }, .5)); // without the right to paint the button does nothing
        Assert.True(r.Panel.Choose("shapes", "shapes.sphere"));
        r.Panel.Close();
        Assert.DoesNotContain(take, Labels(r));
    });

    [Fact]
    public void A_swap_without_a_material_to_change_asks_for_it_everywhere() => Run(r =>
    {
        r.Client.Shortcuts.Register();
        r.Panel.SetMaterials([new(9, "Stone", "Blocks", new(77), new(1, 2, 3, 4)), new(12, "Clay", "Ground", new(78), new(5, 6, 7, 8))]);
        Assert.True(r.Panel.Choose("ground", "ground.replace"));
        AimAt(r, new(20, 6, 20));
        string pick = ShaperLocale.Get("panel.enter.pick_from"), hold = ShaperLocale.Get("hints.hold.swap"), take = TerrainSampleText.HintLabel();
        Assert.Equal((pick, pick), (Strip(r).State, r.Panel.Message));
        Assert.Equal((take, true), (Row(r)[0].Label, Row(r)[0].Main));
        Assert.False(Assert.Single(Row(r), h => h.Label == hold).Main);
        Assert.Single(Row(r), h => h.Label == take);

        r.Panel.SetFromMaterial(12);
        Assert.Equal(ShaperLocale.Get("panel.strip.state.brush"), Strip(r).State);
        Assert.Equal(ShaperLocale.Get("panel.messages.brush_armed"), r.Panel.Message);
        Assert.Equal((hold, true), (Row(r)[0].Label, Row(r)[0].Main));
        Assert.False(Assert.Single(Row(r), h => h.Label == take).Main);
    });

    [Fact]
    public void A_preview_without_a_count_says_that_nothing_is_made_yet_and_leaves_the_keys_to_the_buttons() => Run(r =>
    {
        r.Client.Shortcuts.Register();
        Assert.True(r.Panel.Stage(new("zone", Parameters: new Dictionary<string, string> { ["action"] = "remove", ["key"] = "town" })));
        var asked = r.Transport.Sent[^1];
        r.Client.OnResult(new(asked.Id, "zone", true, 0, 0, ShaperLocale.Get("zones.preview_remove"), new ShaperArgs().Set("preview", "point").Set("x", 1).Set("y", 2).Set("z", 3)));
        r.Panel.Tick();
        Assert.Equal(PreviewPhase.Ready, r.Panel.State.Phase);
        Assert.Equal("Preview. Nothing is made yet. This removes the zone.", r.Panel.Message);
        foreach (string language in new[] { "en", "ko" })
            foreach (string key in new[] { "zones.preview", "zones.preview_replace", "zones.preview_remove", "zones.altars.preview" })
                Assert.DoesNotContain("Enter", ShaperLocale.In(language, key, "Town"));
    });

    /// <summary>A thing has one name: on its switch, in the strip and in a list.</summary>
    [Theory, InlineData("en"), InlineData("ko")]
    public void A_switch_and_what_names_it_elsewhere_say_the_same(string language)
    {
        Assert.Equal(ShaperLocale.In(language, "props.panel.free_hammer"), ShaperLocale.In(language, "props.tool.free_hammer"));
        Assert.Equal(ShaperLocale.In(language, "zones.panel.rules.visitors_only"), ShaperLocale.In(language, "zones.rules.visitors_only"));
    }
}
