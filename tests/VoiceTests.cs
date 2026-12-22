using System.Reflection;
using Kiln;
using Kiln.TestKit;
using KilnShaper.Client;
using KilnShaper.Panel;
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
        Assert.Equal(["Tools", "Put away"], Labels(r)); // it is being made: no click does anything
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
        Assert.EndsWith("Hold it and press T for all tools.", ShaperLocale.Get("ops.wand.given"));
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
}
