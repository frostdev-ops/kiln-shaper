using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>side-panel-fit (Echo D. Void, 1.7.0: "is the sizing a lil off?"): the side panel through a model of Kiln 33.7's
/// drawing path, at Echo's own settings (2560 × 1600, Windows at 200 %, every setting at its default) and across screens,
/// display scales, Kiln sizes, Text sizes, docks and languages. Red first on 1.7.0 (out/side-panel-fit/STATUS.md, tools/run
/// job 1221-161350-2664579: "Terrain" broke into "Terra / in", the third tool ended 84 px past the child region, the window's
/// frame sat 16 px outside the panel, titles were laid out 30 px tall and drawn 20 px).</summary>
public sealed class SidePanelEchoTests : IDisposable
{
    public SidePanelEchoTests() => ShaperTextScale.Use(null);
    public void Dispose() => ShaperTextScale.Use(null);

    /// <summary>What Kiln 33.7 answers and draws for the side windows on one machine, from its sources:
    /// <list type="bullet">
    /// <item>Ui.Scale in a ClassicLook window (UiDraw.Scale = UiWindowChrome.ScaleHere: kiln.ui.chrome look_scale_here, the
    /// classic look's FontScaleDpi = style.cpp g_scale): the display's DPI rule, display_scale.h scale_of, max(DPI / 96, height /
    /// 1440) clamped to 1–3, times the player's Kiln size. The ring's tool list (Shaper's palette window, ClassicLook) is drawn
    /// at it, and Kiln places the window with it (UiEngine.DrawWindow, UiPlacer.PlanWindow).</item>
    /// <item>The game look's scale (UiGameLook.Scale, ui_scale.h compute): min(width / 1920, height / 1080) times Kiln size
    /// (the game's own UI scale at its default). Styled text (UiDraw.StyledText, MeasureStyledText: theme_unit_pixels =
    /// unit_in_window outside a framed window) and Kiln's widgets (UiDrawWidgets.NextWidth: WidgetScale) draw at it.</item>
    /// <item>Shaper's cards (framed game-look windows): window_skin.h look_scale, the game look's scale with "Match the game's
    /// UI scale" on (the default), else the DPI rule.</item>
    /// </list>
    /// Both scales come from the window's size (ImGui's DisplaySize), never the 3D render scale (Echo's 71 %).</summary>
    internal sealed record KilnModel(float Width, float Height, float DpiPercent = 100, float KilnSize = 1, bool Match = true)
    {
        public float Dpi => Math.Clamp(Math.Max(DpiPercent / 100, Height / 1440), 1, 3) * KilnSize;
        public float Game => Math.Min(Width / 1920, Height / 1080) * KilnSize;
        public float Cards => Match ? Game : Dpi;

        /// <summary>UiKit.Measure: pixels for a size in units, at the game look's scale.</summary>
        public (float Width, float Height) Measure(string text, float units) => RingTextFont.Measure(text, units * Game);

        /// <summary>The side panel's input as DrawSide makes it from what this Kiln answers.</summary>
        public SideLayoutInput Input(float textScale, SideDock dock, bool folded, SideTab tab, SideTool tool, bool clickable, int blueprints = 0) =>
            SideLayoutInput.InWindow(Width, Height, Dpi, Game, KilnSize, Cards, textScale, dock, folded, tab, tool, clickable, 8, blueprints, 1);

        public SidePanelLayout Build(in SideLayoutInput input, SideWords words, IReadOnlyList<string> names, string? other) =>
            SidePanelLayout.Build(input, words, names, other, SidePanelLayout.InUnits(Measure, input.Scale));

        public override string ToString() => $"{Width}x{Height} DPI {DpiPercent} % Kiln size {KilnSize} match {Match}";
    }

    private static readonly KilnModel Echo = new(2560, 1600, 200);

    // Echo's picture has the fold button pointing "<" and ground to the panel's right: 1.7.0 draws that for a panel docked
    // left. Both edges are checked.
    private static readonly SideDock[] Docks = [SideDock.Left, SideDock.Right];

    private static SidePanelLayout EchoPanel(SideTool tool, SideDock dock, string? other = null) =>
        Echo.Build(Echo.Input(1, dock, false, SideTab.Terrain, tool, true), SideWords.Read("F2"), [], other);

    // ---------------------------------------------------------------- Echo's case

    [Fact]
    public void Echo_s_screen_has_two_scales_and_the_panel_lays_out_in_the_one_Kiln_draws_its_words_at()
    {
        Assert.Equal(2f, Echo.Dpi);
        Assert.Equal(2560f / 1920, Echo.Game, 4);
        var l = EchoPanel(new(false, 0, false), SideDock.Left);
        Assert.Equal(Echo.Game, l.Unit, 4);
        // DrawSideText hands Kiln TitleSize / Unit units, which Kiln draws at the game look's scale: laid out as tall as drawn
        Assert.Equal(l.TitleSize, l.TitleSize / l.Unit * Echo.Game, 2);
        // and the slider's width goes to Kiln in the same units
        var n = l.Numbers[0];
        Assert.Equal(n.Slider.Width, n.Slider.Width / l.Unit * Echo.Game, 2);
    }

    [Fact]
    public void At_Echo_s_settings_no_label_breaks_in_the_middle_of_a_word()
    {
        var words = SideWords.Read("F2");
        foreach (var dock in Docks)
        {
            var l = EchoPanel(new(false, -1, true), dock, ShaperLocale.Get("side_panel.pick_ground"));
            Assert.Equal(words.Terrain, Joined(l.Tabs[0]));
            Assert.Equal(words.Blueprints, Joined(l.Tabs[1]));
            Assert.Single(l.Tabs[0].Lines);
            Assert.Single(l.Tabs[1].Lines);
            Assert.Equal(words.Brush, Joined(l.Switch[0]));
            Assert.Equal(words.Area, Joined(l.Switch[1]));
            for (int i = 0; i < l.Tools.Count; i++) Assert.Equal(words.BrushNames[i], Joined(l.Tools[i]));
            Assert.Equal(1, l.TextScale); // it fits at the player's Text size
            Assert.Equal(dock, l.Dock);   // and on the player's edge
        }
    }

    [Fact]
    public void At_Echo_s_settings_the_switch_the_tools_and_the_line_fit_inside_the_body_Kiln_shows()
    {
        foreach (var dock in Docks)
        foreach (var tool in AllTools())
        {
            var l = EchoPanel(tool, dock, tool.Other ? ShaperLocale.Get("side_panel.pick_ground") : null);
            string where = $"Echo {dock} {tool}";
            CheckInsideBody(l, where);
            Assert.True(l.ToolBadge);
            Assert.Equal(SidePanelLayout.Cards.Length, l.CardsKept);
            CheckBadge(l, where);
            Assert.False(l.Scrolls, $"{where}: the body scrolls at 2560 × 1600 ({l.BodyHeight} in {l.Body.Height})");
        }
    }

    [Fact]
    public void The_window_is_the_panel_s_surface_with_no_frame_or_padding_of_its_own()
    {
        var l = EchoPanel(new(false, 0, false), SideDock.Left);
        Assert.Equal(l.Window, SidePanelLayout.WindowRect(l));
        // whole pixels: Kiln places and ImGui clips windows on whole pixels
        foreach (float v in new[] { l.Window.X, l.Window.Y, l.Window.Width, l.Window.Height, l.Body.X, l.Body.Y, l.Body.Width, l.Body.Height, l.BodyHeight })
            Assert.Equal(MathF.Round(v), v);
        // the classic look's 1-px gold border and 14 x 12 padding are gone: the theme the side windows wear (style.cpp
        // build_theme: Colors over make_game, Vars times g_scale)
        var spec = ShaperPanel.SideThemeSpec();
        Assert.Equal(UiStyle.Game, spec.Base);
        Assert.Equal((0f, 0f), spec.Vars[UiStyleVar.WindowPadding]);
        Assert.Equal((0f, 0f), spec.Vars[UiStyleVar.WindowBorderSize]);
        Assert.Equal(0, spec.Colors[UiColorSlot.Border].A);
        Assert.Equal(0, spec.Colors[UiColorSlot.WindowBg].A);
        Assert.Equal(0f, spec.Background);
        Assert.False(spec.OfferToPlayer);
        var options = ShaperPanel.SideOptions(true, null);
        Assert.True(options.ClassicLook); // Kiln places the window with the classic look's Ui.Scale, as PlaceSide converts
        Assert.False(options.TitleBar);
        Assert.Equal(0f, options.BackgroundAlpha);
    }

    [Fact]
    public void The_drawing_path_opens_the_body_as_the_model_has_it()
    {
        // The body is a child region without an outline (so without the look's padding), its scrollbar the layout's, and the
        // panel's items without ImGui's spacing (which 1.7.0's trailing item added to the body's height): checked in the code,
        // as Kiln's ImGui cannot run in a host test.
        string root = TuningTests.FindRoot();
        string layout = File.ReadAllText(Path.Combine(root, "src/Panel/PanelLayout.cs"));
        int at = layout.IndexOf("public static bool BeginChildAt(", StringComparison.Ordinal);
        Assert.True(at > 0);
        string begin = layout[at..layout.IndexOf("    }", at, StringComparison.Ordinal)];
        Assert.Contains("ui.BeginChild(id, area.Width, area.Height, UiChildFlags.None, UiWindowFlags.NoBackground)", begin);
        string side = File.ReadAllText(Path.Combine(root, "src/Panel/ShaperPanel.SidePanel.cs"));
        Assert.Contains("using var spacing = ui.PushVar(UiStyleVar.ItemSpacing, 0, 0);", side);
        Assert.Contains("using var bar = ui.PushVar(UiStyleVar.ScrollbarSize, SidePanelLayout.ScrollbarPixels(l.Unit));", side);
        Assert.Contains("k.Draw.PlaceNextWidget(ox + n.Slider.X, oy + n.Slider.Y, ox + n.Slider.Right, oy + n.Slider.Bottom);", side);
        Assert.Contains("var want = SidePanelLayout.WindowRect(l);", side);
        Assert.Contains("SidePanelLayout.InUnits((text, units) => kit.Measure(text, GameTextStyle.UiControl, units), input.Scale)", side);
        Assert.Contains("var area = l.BodyRegion;", side);
        Assert.Contains("float ox = c.ScreenX + bleed, oy = c.ScreenY + bleed;", side);
        Assert.Contains("PanelLayout.ClaimAt(ui, k, ox, oy, l.Body.Width - l.Scrollbar, Math.Max(1, l.BodyHeight) + bleed);", side);
        Assert.Contains("PanelPlacement.Give(window, SideGive(want), ui.Width, ui.Height, ui.Scale);", side);
        Assert.DoesNotContain("k.U(", side[side.IndexOf("// ---- drawing (render thread) ----", StringComparison.Ordinal)..]);
    }

    [Fact]
    public void The_window_lands_on_its_whole_pixels_through_Kiln_s_fractions()
    {
        // Kiln takes the place as a fraction of the screen and the size at UI scale 1; ImGui drops what is behind the point.
        foreach (var m in Machines())
        for (int i = 0; i < 400; i++)
        {
            var want = new ShaperRect(12 + i, 80 + i, 200 + i, 300 + i);
            var give = ShaperPanel.SideGive(want);
            var at = new ShaperRect(MathF.Truncate(give.X / m.Width * m.Width), MathF.Truncate(give.Y / m.Height * m.Height),
                MathF.Truncate(give.Width / m.Dpi * m.Dpi), MathF.Truncate(give.Height / m.Dpi * m.Dpi));
            Assert.Equal(want, at);
            Assert.True(ShaperPanel.SideOff(at, want) <= .6f);
        }
        Assert.Equal(3, ShaperPanel.SideOff(new(0, 0, 10, 10), new(1, 0, 10, 13)));
    }

    // ---------------------------------------------------------------- what gives way, in order

    [Fact]
    public void When_the_room_is_too_narrow_the_Text_gives_way_to_its_default_then_the_cards_then_the_edge_then_the_Text_again()
    {
        var words = SideWords.Read("F2");
        int all = SidePanelLayout.Cards.Length;
        (SideDock Dock, float TextScale, int Cards) On(KilnModel m, float text, SideDock dock, float wider = 1)
        {
            var input = m.Input(text, dock, false, SideTab.Terrain, new(false, 0, false), false);
            return SidePanelLayout.GiveWay(input, words, SidePanelLayout.InUnits((t, units) =>
            {
                var (width, height) = m.Measure(t, units);
                return (width * wider, height);
            }, input.Scale));
        }
        // room enough: nothing gives way
        Assert.Equal((SideDock.Right, 1f, all), On(Echo, 1, SideDock.Right));
        // 1: a bigger text than Shaper's default comes down, every card kept
        Assert.Equal((SideDock.Left, 1f, all), On(Echo, 1.4f, SideDock.Left));
        // 2: the default text does not: the cards' first places do
        Assert.Equal((SideDock.Right, 1f, 0), On(new(1920, 1080, 150, Match: false), 1, SideDock.Right));
        // 3: the ring's tool list leaves the left no room, over every card or none: the right edge
        Assert.Equal((SideDock.Right, 1f, all), On(new(1920, 1080, 200), 1, SideDock.Left));
        // the cards made more room than the default text needs: the text takes it back
        Assert.Equal((SideDock.Right, 1f, 0), On(new(1920, 1080, 100, 1.5f), 1, SideDock.Right));
        // 4: only then a smaller text. No screen of the matrix gets here (the words and the room scale together); a font
        // more than four times as wide does.
        Assert.Equal((SideDock.Right, .9f, 0), On(new(1920, 1080), 1, SideDock.Right, wider: 4.2f));
    }

    // ---------------------------------------------------------------- every screen

    private static readonly (float W, float H)[] Screens = [(1280, 720), (1920, 1080), (2560, 1440), (2560, 1600), (3840, 2160)];
    private static readonly float[] DpiPercents = [100, 150, 200];
    private static readonly float[] KilnSizes = [.75f, 1, 1.5f];
    private static readonly float[] TextSizes = [.8f, 1, 1.4f];

    private static IEnumerable<KilnModel> Machines()
    {
        foreach (var (w, h) in Screens)
        foreach (float dpi in DpiPercents)
        foreach (float size in KilnSizes)
        foreach (bool match in new[] { true, false })
            yield return new(w, h, dpi, size, match);
    }

    private static IEnumerable<SideTool> AllTools()
    {
        yield return new(false, -1, true);
        for (int i = 0; i < 6; i++) yield return new(false, i, false);
        for (int i = 0; i < 4; i++) yield return new(true, i, false);
    }

    private static readonly string[] Names = ["My hill", "Gatehouse with the long stairs", "Bridge", "A", "Hut"];

    private static IEnumerable<(KilnModel Kiln, SidePanelLayout Layout)> Every(string language)
    {
        var words = SideWords.Read("F2");
        string other = ShaperLocale.Get("side_panel.other_tool", language == "ko" ? "벽 채우기" : "Fill walls");
        foreach (var m in Machines())
        foreach (float ts in TextSizes)
        foreach (var dock in new[] { SideDock.Right, SideDock.Left })
        {
            yield return (m, m.Build(m.Input(ts, dock, true, SideTab.Terrain, SideTool.None, false), words, [], null));
            foreach (var tool in AllTools())
                yield return (m, m.Build(m.Input(ts, dock, false, SideTab.Terrain, tool, true), words, [], tool.Other ? other : null));
            yield return (m, m.Build(m.Input(ts, dock, false, SideTab.Blueprints, SideTool.None, true, Names.Length), words, Names, null));
        }
    }

    [Fact]
    public void English_at_every_screen_display_scale_Kiln_size_and_Text_size_keeps_words_whole_and_nothing_cut()
    {
        int n = Check("en");
        Assert.True(n > 5000, $"{n} layouts");
    }

    [Fact]
    public void Korean_at_every_screen_display_scale_Kiln_size_and_Text_size_keeps_words_whole_and_nothing_cut()
    {
        using var korean = ShaperLocale.Scope(JsonLocale.FromFolder(Path.Combine(TuningTests.FindRoot(), "locales"), "ko-kr"));
        Assert.True(Check("ko") > 5000);
    }

    private static int Check(string language)
    {
        var words = SideWords.Read("F2");
        int n = 0;
        foreach (var (m, l) in Every(language))
        {
            string where = $"{language} {m} {l.Input}";
            SidePanelTests.CheckFits(l, where);
            SidePanelTests.CheckNothingCut(l, where);
            n++;
            if (l.Input.Folded)
            {
                Assert.Equal(ShaperTextScale.Of(l.Input.TextScale), l.TextScale);
                // folding never moves it across the screen: the tab is on the open panel's edge
                var open = m.Build(l.Input with { Folded = false, Tool = new(false, 0, false) }, words, [], null);
                Assert.True(open.Dock == l.Dock, $"{where}: the tab is {l.Dock}, the open panel {open.Dock}");
                continue;
            }
            CheckRegion(l, where);
            Assert.Equal(m.Game, l.Unit, 4);
            Assert.Equal(m.Game * SidePanelLayout.TitleUnits * l.TextScale, l.TitleSize, 2);
            CheckOrder(m, words, l, where);
            CheckWhole(l, words, where);
            CheckInsideBody(l, where);
            CheckBadge(l, where);
            // It grows up into the space above it before its body scrolls.
            if (l.Scrolls)
            {
                var tall = SidePanelLayout.RoomFor(l.Input.Width, l.Input.Height, l.Input.Scale, l.TextScale, l.Dock, true, l.Input.NavScale, l.Input.CardScale, l.CardsKept);
                Assert.True(l.Window.Height >= MathF.Floor(tall.Height) - 1, $"{where}: the body scrolls with room above the panel ({l.Window} in {tall})");
            }
        }
        return n;
    }

    /// <summary>What gives way when the room beside the ring and the cards is too narrow for the panel's words, in order:
    /// the Text size as far as Shaper's default text (Kiln UI size x Text size = 1, never under 80 %), then the widest cards'
    /// first places, then the player's edge, and only then smaller text. Each only as far as needed.</summary>
    private static void CheckOrder(KilnModel m, SideWords words, SidePanelLayout l, string where)
    {
        var input = l.Input;
        var mine = input.Dock;
        var other = mine == SideDock.Right ? SideDock.Left : SideDock.Right;
        int all = SidePanelLayout.Cards.Length;
        float want = ShaperTextScale.Of(input.TextScale), ts = l.TextScale;
        float least = Math.Min(want, Math.Max(ShaperTextScale.Min, 1 / m.KilnSize)); // what the first step may take it to
        var measure = SidePanelLayout.InUnits(m.Measure, input.Scale);
        bool Holds(SideDock dock, float text, int cards)
        {
            var room = SidePanelLayout.RoomFor(input.Width, input.Height, input.Scale, text, dock, false, input.NavScale, input.CardScale, cards);
            return MathF.Floor(room.Right) - MathF.Ceiling(room.X) >= MathF.Floor(SidePanelLayout.NeedOf(input, words, text, measure));
        }
        bool Anywhere(SideDock dock, float text)
        {
            for (int cards = 0; cards <= all; cards++) if (Holds(dock, text, cards)) return true;
            return false;
        }

        Assert.True(ts <= want + .001f && ts >= ShaperTextScale.Min - .001f, $"{where}: Text {ts}");
        Assert.True(Holds(l.Dock, ts, l.CardsKept), $"{where}: the room does not hold the words");
        // at default settings the Text size never steps down, on any screen
        if (m.KilnSize == 1 && m.Match && want == 1) Assert.True(ts == 1, $"{where}: Text {ts} at default settings");
        // under Shaper's default text only where neither edge holds the words, even over every card
        if (ts < least - .001f) Assert.False(Anywhere(mine, least) || Anywhere(other, least), $"{where}: Text {ts}, under {least} without needing to");
        // the other edge only where the player's holds them nowhere at this size
        if (l.Dock != mine) Assert.False(Anywhere(mine, ts), $"{where}: on the other edge without needing to");
        // a card's first place only where the player's edge does not hold them beside every card at Shaper's default text,
        // and no more of them than needed
        if (l.CardsKept < all) Assert.False(Holds(mine, least, all), $"{where}: over a card without needing to");
        for (int cards = l.CardsKept + 1; cards <= all; cards++) Assert.False(Holds(l.Dock, ts, cards), $"{where}: covers {all - l.CardsKept} cards, {all - cards} would do");
        // and each Text step only as far as needed: the size above held nothing (beside every card on the player's edge
        // while the first step runs; anywhere once it has run out)
        if (ts < want - .001f) Assert.False(Holds(l.Dock, Math.Min(want, ts + .1f), l.CardsKept), $"{where}: a Text step too far");
    }

    private static string Joined(SideBox b) => string.Join(" ", b.Lines.Select(x => x.Text));

    private static string Normal(string text) => string.Join(" ", text.Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Every label of the panel's own comes out as its words, each word on one line.</summary>
    private static void CheckWhole(SidePanelLayout l, SideWords words, string where)
    {
        void Whole(string label, IReadOnlyList<SideLine> lines) =>
            Assert.True(string.Join(" ", lines.Select(x => x.Text)) == Normal(label),
                $"{where}: \"{label}\" broke: {string.Join(" / ", lines.Select(x => x.Text))} (panel {l.Window.Width})");
        Whole(words.Terrain, l.Tabs[0].Lines);
        Whole(words.Blueprints, l.Tabs[1].Lines);
        if (l.Input.Tab == SideTab.Terrain)
        {
            Whole(words.Brush, l.Switch[0].Lines);
            Whole(words.Area, l.Switch[1].Lines);
            var names = l.Input.Tool.Area ? words.AreaNames : words.BrushNames;
            for (int i = 0; i < l.Tools.Count; i++) Whole(names[i], l.Tools[i].Lines);
        }
        foreach (var n in l.Numbers)
            Whole(n.Key switch { "size" => words.Size, "strength" => words.Strength, "level" => words.Level, _ => words.Cells }, n.Label);
        Whole(words.Undo, l.Undo!.Lines);
        Whole(words.Redo, l.Redo!.Lines);
        if (l.MoreMaterials is { } more) Whole(words.MoreMaterials, more.Lines);
        if (l.Eyedropper is { } eye) Whole(words.Eyedropper, eye.Lines);
    }

    /// <summary>The body's parts are inside what its child region shows: from its left edge to its scrollbar (when it
    /// scrolls), and every line inside its box.</summary>
    private static void CheckInsideBody(SidePanelLayout l, string where)
    {
        float shown = l.Body.Width - (l.Scrolls ? l.Scrollbar : 0);
        if (l.Scrolls) Assert.Equal(SidePanelLayout.ScrollbarPixels(l.Unit), l.Scrollbar);
        var boxes = l.Switch.Concat(l.Tools).Concat(l.BlueprintTiles).Select(b => b.Box).Concat(l.MaterialTiles)
            .Concat(l.Numbers.SelectMany(n => new[] { n.Less, n.Slider, n.More }))
            .Concat(new[] { l.MoreMaterials, l.Eyedropper, l.BlueprintsButton }.Where(b => b is not null).Select(b => b!.Box));
        foreach (var r in boxes)
            Assert.True(r.X >= -.5f && r.Right <= shown + .5f, $"{where}: {r} ends at {r.Right}, the body shows {shown}");
        foreach (var line in l.OtherNote.Concat(l.AreaNote).Concat(l.MaterialHeading).Concat(l.BlueprintsEmpty).Concat(l.BodyHints))
            Assert.True(line.X >= -.5f && line.X + line.Width <= shown + .5f, $"{where}: \"{line.Text}\" ends at {line.X + line.Width} of {shown}");
        foreach (var b in l.Switch.Concat(l.Tools).Concat(l.Tabs))
            foreach (var line in b.Lines)
                Assert.True(line.X >= b.Box.X - .5f && line.X + line.Width <= b.Box.Right + .5f, $"{where}: \"{line.Text}\" outside its box");
        // the number rows' sliders are in their rows, between − and +
        foreach (var n in l.Numbers)
            Assert.True(n.Slider.X >= n.Less.Right && n.Slider.Right <= n.More.X && n.Slider.Height > 0, $"{where}: slider {n.Slider}");
    }

    /// <summary>The body's child region clips: it leaves room for Kiln's focus ring (window_skin's: 3 units clear, 2 thick)
    /// round a control at the body's edge, stays inside the panel's outline, and is clear of the tabs and the divider.</summary>
    private static void CheckRegion(SidePanelLayout l, string where)
    {
        var r = l.BodyRegion;
        float bleed = SidePanelLayout.Bleed(l.Unit), ring = 5 * l.Unit;
        Assert.True(bleed >= ring - 1 && bleed == MathF.Round(bleed), $"{where}: {bleed} px for a ring of {ring}");
        Assert.True(r.X >= l.Window.X + 1 && r.Right <= l.Window.Right - 1, $"{where}: the body's region {r} over the outline of {l.Window}");
        Assert.True(r.Y >= l.Tabs.Max(t => t.Box.Bottom) - .5f && r.Bottom <= l.Footer.Y + .01f, $"{where}: the body's region {r} over the tabs or the divider");
        Assert.True(l.Body.Height > 0, $"{where}: no body");
        // it scrolls by the same rule as the body: what it holds is the body's parts and the same reach on both sides
        Assert.Equal(l.Scrolls, bleed + l.BodyHeight + bleed > r.Height);
    }

    /// <summary>A chosen tool's check badge (FeelDraw.Selected, overshoot included) is clear of its icon and name; the tabs
    /// and the switch draw none.</summary>
    private static void CheckBadge(SidePanelLayout l, string where)
    {
        if (!l.ToolBadge) return;
        float lh = SidePanelLayout.Line(l.SmallSize, (t, s) => RingTextFont.Measure(t, s));
        foreach (var b in l.Tools)
        {
            var (x0, y0, x1, y1) = FeelDraw.BadgeRect(b.Box.Right, b.Box.Y, l.Unit);
            float ix = b.Box.X + (b.Box.Width - l.ToolIcon) / 2, iy = b.Box.Y + SidePanelLayout.IconTopUnits * l.Unit;
            Assert.False(x0 < ix + l.ToolIcon && ix < x1 && y0 < iy + l.ToolIcon && iy < y1,
                $"{where}: the badge ({x0:0}, {y0:0})-({x1:0}, {y1:0}) on the icon at ({ix:0}, {iy:0}) size {l.ToolIcon:0}");
            foreach (var line in b.Lines)
                Assert.False(x0 < line.X + line.Width && line.X < x1 && y0 < line.Y + lh && line.Y < y1, $"{where}: the badge on \"{line.Text}\"");
        }
    }

    // ---------------------------------------------------------------- the line for another tool

    [Fact]
    public void A_card_is_not_named_as_the_tool_in_hand()
    {
        // Echo's picture: "Using Settings · pick a… ground tool here". Settings, Props and Blueprints are cards, not tools.
        foreach (string id in new[] { "settings", "props", "blueprints" })
        {
            var (tool, line) = ShaperPanel.SideToolOf(ShaperJobs.ById(id)!, null, null);
            Assert.True(tool.Other);
            Assert.Equal("Pick a ground tool here", line);
        }
        // a tool keeps its name
        var fill = ShaperJobs.ById("fill")!;
        var (_, fillLine) = ShaperPanel.SideToolOf(fill, fill.Variants[2], null);
        Assert.Equal(ShaperLocale.Get("side_panel.other_tool", fill.Variants[2].Label), fillLine);
        Assert.Equal((SideTool.None, (string?)null), ShaperPanel.SideToolOf(null, null, null));
    }
}
