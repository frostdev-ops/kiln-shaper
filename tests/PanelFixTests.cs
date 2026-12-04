using System.Text.RegularExpressions;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Tools;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>panel-fix: the owner's play test of the Direction A card. Every card and hosted tab ends its layout with an item
/// (ImGui's "SetCursorPos() to extend window/parent boundaries" box), text wraps as plain text, button rows fit the card,
/// the card clears Kiln's top-right HUD box, Shaper mode is obvious (badge, toasts) and Esc says what it did.</summary>
[Collection("PanelBrushFactory")]
public sealed class PanelFixTests
{
    // ---- 1: the layout helper and the sources that must use it ----

    private sealed class Recorder : IPanelLayoutTarget
    {
        public List<string> Ops { get; } = [];
        public void MoveTo(float x, float y) => Ops.Add("move");
        public void Item(float width, float height) => Ops.Add("item");
        public void Text(string text) => Ops.Add("text:" + text);
        public bool BeginChild(string id, float width, float height) { Ops.Add("begin"); return true; }
        public void EndChild() => Ops.Add("end");
    }

    /// <summary>ImGui's rule: a region may not end with the cursor moved and no item after it.</summary>
    private static void AssertNoTrailingMove(IReadOnlyList<string> ops)
    {
        for (int i = 0; i < ops.Count; i++)
        {
            if (ops[i] != "end") continue;
            int j = i - 1;
            while (j >= 0 && ops[j] == "end") j--;
            Assert.True(j < 0 || ops[j] != "move", $"a region ends right after a cursor move: {string.Join(", ", ops)}");
        }
        Assert.NotEqual("move", ops.LastOrDefault());
    }

    [Fact] public void A_hand_drawn_block_claims_its_space_with_an_item_after_the_cursor_move()
    {
        var r = new Recorder();
        PanelLayout.Block(r, 10, 20, 110, 70);
        Assert.Equal(["move", "item"], r.Ops);
    }

    [Fact] public void A_region_ends_with_an_item_even_when_its_contents_end_on_a_cursor_move()
    {
        var r = new Recorder();
        PanelLayout.Region(r, "##body", 100, 100, () => r.MoveTo(0, 500));   // what the Props tab did
        Assert.Equal(["begin", "move", "item", "end"], r.Ops);
        AssertNoTrailingMove(r.Ops);
        var thrown = new Recorder();
        Assert.Throws<InvalidOperationException>(() => PanelLayout.Region(thrown, "##body", 1, 1, () => throw new InvalidOperationException()));
        Assert.Equal("end", thrown.Ops[^1]);                                  // EndChild always
    }

    [Fact] public void Notes_are_wrapped_text_and_empty_ones_draw_nothing()
    {
        var r = new Recorder();
        PanelLayout.Note(r, "Props are kept in the world. They give nothing back when taken apart.");
        PanelLayout.Note(r, "  ");
        PanelLayout.Note(r, null);
        Assert.Equal(["text:Props are kept in the world. They give nothing back when taken apart."], r.Ops);
    }

    [Theory]
    [InlineData(new float[] { 220, 206, 70 }, 440, new[] { false, false, true })]
    [InlineData(new float[] { 120, 120, 120 }, 440, new[] { false, false, false })]
    [InlineData(new float[] { 500, 100 }, 440, new[] { false, true })]
    public void Button_rows_wrap_inside_the_card_and_never_run_past_its_edge(float[] widths, float available, bool[] expected)
    {
        var breaks = PanelLayout.Wrap(widths, available, 8, out var fitted);
        Assert.Equal(expected, breaks);
        float line = 0;
        for (int i = 0; i < widths.Length; i++)
        {
            line = i == 0 || breaks[i] ? fitted[i] : line + 8 + fitted[i];
            Assert.True(line <= available, $"button {i} runs past the card's edge");
        }
    }

    private static string Root([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, ".."));

    private static IEnumerable<string> UiSources() =>
        new[] { "src/Panel", "src/Props", "src/Zones", "src/Chests", "src/Tuning", "src/Share", "src/Tools", "src/Client" }
            .SelectMany(d => Directory.EnumerateFiles(Path.Combine(Root(), d), "*.cs"));

    [Fact] public void Every_card_and_hosted_tab_moves_the_cursor_only_through_the_layout_helper()
    {
        var offenders = new List<string>();
        foreach (var file in UiSources())
        {
            if (Path.GetFileName(file) == "PanelLayout.cs") continue;
            var lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
                if (Regex.IsMatch(lines[i], @"\b(k|kit|\w*Kit)\.At\(|\.SetCursor\(")) offenders.Add($"{Path.GetFileName(file)}:{i + 1}: {lines[i].Trim()}");
        }
        Assert.True(offenders.Count == 0, "move the cursor with PanelLayout (Block, Picture, Region):\n" + string.Join("\n", offenders));
    }

    [Fact] public void Descriptions_and_status_lines_are_wrapped_text_not_one_line_info_boxes()
    {
        var offenders = UiSources().SelectMany(f => File.ReadAllLines(f).Select((l, i) => (f, l, i)))
            .Where(x => x.l.Contains(".InfoLine(", StringComparison.Ordinal))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}").ToArray();
        Assert.True(offenders.Length == 0, "use PanelLayout.Note: " + string.Join(", ", offenders));
    }

    [Fact] public void Every_child_region_of_the_card_goes_through_the_layout_helper()
    {
        var offenders = UiSources().Where(f => Path.GetFileName(f) != "PanelLayout.cs")
            .SelectMany(f => File.ReadAllLines(f).Select((l, i) => (f, l, i)))
            .Where(x => x.l.Contains(".BeginChild(", StringComparison.Ordinal))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}").ToArray();
        Assert.True(offenders.Length == 0, "use PanelLayout.Region: " + string.Join(", ", offenders));
    }

    // ---- 4: Kiln's top-right HUD box (y 400 at 1920 x 1080) shows above the card, not behind it ----

    [Fact] public void Every_cards_placed_rectangle_and_the_glance_card_clear_Kilns_top_right_HUD_box()
    {
        // Kiln's top-right HUD box (native/services/ui/window_skin.h): its top at 400, one 21-unit line at 1.26 line
        // height with 9 above and below, its right edge at the canvas' inset: as wide as its words, so any card at the right
        // edge shares its columns.
        const float gap = 8;
        float hudBottom = 400 + 2 * 9 + 21 * 1.26f;
        var session = new PanelSessionTests.Session();
        using var p = new ShaperPanel(session);
        var welcome = p.CardBounds();                                       // what PlaceCard resizes and moves the card to
        Assert.True(welcome.Y0 >= hudBottom + gap, $"the welcome card reaches up to y {welcome.Y0}");
        foreach (var j in ShaperJobs.Ring.Concat(ShaperJobs.Pills))
        {
            Assert.True(p.OpenJob(j.Id), j.Id);
            var b = p.CardBounds();
            Assert.True(b.Y0 >= hudBottom + gap, $"{j.Id}'s card reaches up to y {b.Y0}, into the HUD box (bottom {hudBottom})");
            Assert.True(b.X0 >= 0 && b.X1 <= 1920 && b.Y1 <= 1080, $"{j.Id}'s card leaves the screen: {b}");
            Assert.True(b.X1 - b.X0 >= 488 && b.Y1 - b.Y0 >= 240, $"{j.Id}'s card is too small: {b}");
        }
        var glance = ShaperPanel.GlanceBounds(1920, 1080);                    // what DrawGlance draws at 1920 x 1080
        Assert.True(glance.Y0 >= hudBottom + gap, $"the glance card starts at y {glance.Y0}");
        Assert.True(glance.X1 <= 1920 && glance.X0 >= 0);
        var big = ShaperPanel.GlanceBounds(3840, 2160);                       // it scales with the screen
        Assert.Equal(glance.Y0 * 2, big.Y0, 2);
    }

    // ---- 7: Esc says what it did, the footer says what it will do ----

    private static ShaperPanel Panel(PanelSessionTests.Session session, List<string> said)
    {
        long now = 1000;
        var p = new ShaperPanel(session) { Clock = () => now, EscapeToast = said.Add };
        p.SetMaterials([new MaterialChoice(9, "Stone Block", "Blocks", new(77), new(1, 2, 3, 4))]);
        return p;
    }

    [Fact] public void Esc_in_the_card_names_each_step_and_the_footer_says_the_next_one()
    {
        var session = new PanelSessionTests.Session();
        var said = new List<string>();
        using var p = Panel(session, said);
        Assert.True(p.OpenJob("shapes"));
        Assert.Equal("Esc · Close", p.EscapeLabel());
        Assert.True(p.Choose("shapes", "shapes.sphere"));                   // an aimed tool: armed
        Assert.NotNull(p.ArmedTool);
        Assert.Equal("Esc · Put tool away", p.EscapeLabel());
        p.Back();
        Assert.Equal("Tool put away", said[^1]);
        Assert.Null(p.ArmedTool);
        Assert.True(p.OpenJob("fill"));
        Assert.True(p.Stage(new("set", false, 1)));
        Assert.Equal("Esc · Drop preview", p.EscapeLabel());
        p.Back();
        Assert.Equal("Preview dropped", said[^1]);
        p.TabDown();                                                         // the card's Tab goes back to the world
        Assert.True(p.OpenJob("fill"));
        p.Palette.Browse();
        Assert.Equal("Esc · Close tools", p.EscapeLabel());
        p.Back();
        Assert.Equal("Tool ring closed", said[^1]);
        Assert.Equal("Esc · Close", p.EscapeLabel());
        p.Back();
        Assert.Equal("Panel closed", said[^1]);
        Assert.False(p.IsOpen);
        Assert.Equal(4, said.Count);                                       // Tab closing the card is not Esc: no toast
    }

    [Fact] public void Esc_with_the_material_picker_open_closes_it_and_says_so()
    {
        var session = new PanelSessionTests.Session();
        var said = new List<string>();
        using var p = Panel(session, said);
        Assert.True(p.OpenJob("fill"));
        p.OpenMaterialPicker();
        Assert.Equal("Esc · Close picker", p.EscapeLabel());
        p.Back();
        Assert.Equal(["Material picker closed"], said);
        Assert.True(p.IsOpen);
    }

    [Theory]
    [InlineData(true, true, true, true, EscapeStep.Disarm, "Tool put away", "Put tool away")]
    [InlineData(false, true, true, true, EscapeStep.DropPreview, "Preview dropped", "Drop preview")]
    [InlineData(false, false, true, true, EscapeStep.ClosePanel, "Panel closed", "Close panel")]
    [InlineData(false, false, false, true, EscapeStep.ClearSelection, "Selection cleared", "Clear selection")]
    [InlineData(false, false, false, false, EscapeStep.None, null, null)]
    public void Esc_in_Shaper_mode_peels_one_layer_and_with_nothing_left_it_is_the_games(bool tool, bool preview, bool open,
        bool selected, EscapeStep step, string? done, string? next)
    {
        Assert.Equal(step, ShaperClickRouter.Escape(tool, preview, open, selected));
        Assert.Equal(done, ShaperEscape.Done(step));
        Assert.Equal(next, ShaperEscape.Next(step));
    }

    [Fact] public void Shaper_mode_holds_Esc_back_from_the_game_only_while_Esc_has_something_to_do()
    {
        var owned = ShaperInput.Options(false, false, _ => { }, _ => { }, _ => { }, escape: true);
        Assert.Contains(ShaperInput.Escape, owned.Keys);
        var free = ShaperInput.Options(false, false, _ => { }, _ => { }, _ => { }, escape: false);
        Assert.DoesNotContain(ShaperInput.Escape, free.Keys);
        Assert.Contains(ShaperInput.Tab, free.Keys);
    }

    [Fact] public void The_glance_card_shows_what_the_next_Esc_does()
    {
        var session = new PanelSessionTests.Session();
        using var p = Panel(session, []);
        Assert.Null(p.GlanceEscape());
        p.EscapeAhead(EscapeStep.ClearSelection);
        Assert.Equal("Clear selection", p.GlanceEscape());
        p.EscapeAhead(EscapeStep.Disarm);
        Assert.Equal("Put tool away", p.GlanceEscape());
        p.EscapeAhead(EscapeStep.None);
        Assert.Null(p.GlanceEscape());
    }

    // ---- 6: Shaper mode is obvious ----

    [Fact] public void The_mode_badge_names_the_tool_and_the_key_that_leaves()
    {
        Assert.Equal("Shaper mode · Select", ShaperModeText.Badge(null));
        Assert.Equal("Shaper mode · Fill & replace", ShaperModeText.Badge("Fill & replace"));
        Assert.Equal("T to leave", ShaperModeText.Leave("T"));
        Assert.Equal("Shaper mode on: clicks shape the world", ShaperModeText.On);
        Assert.Equal("Shaper mode off: clicks are the game's again", ShaperModeText.Off);
    }

    [Theory]
    [InlineData(1920, 1080, 1f)]
    [InlineData(2560, 1440, 1.3333f)]
    public void The_mode_badge_sits_at_the_top_centre_under_the_compass(float width, float height, float u)
    {
        var b = ShaperModeHud.LayBadge(width, u, 260 * u, 30 * u);
        Assert.Equal(width / 2, (b.Box.X0 + b.Box.X1) / 2, 1);
        Assert.True(b.Box.Y0 >= ShaperModeHud.CompassBottom * u, "the badge covers the compass");
        Assert.True(b.Box.Y1 <= height * .2f);
        Assert.True(b.Icon.X1 <= b.Text.X0 && b.Text.X1 <= b.Key.X0, "icon, words and key run left to right");
        Assert.True(b.Key.X1 <= b.Box.X1 && b.Icon.X0 >= b.Box.X0);
        var toast = ShaperModeHud.LayToast(width, u, 200 * u);
        Assert.True(toast.Y0 > b.Box.Y1, "the toast goes under the badge");
    }

    [Fact] public void Toasts_do_not_stack_a_newer_one_replaces_the_older()
    {
        var slot = new ShaperToastSlot();
        Assert.Null(slot.At(0));
        slot.Show("Preview dropped", 1000);
        Assert.Equal("Preview dropped", slot.At(1100)?.Text);
        slot.Show("Tool put away", 1200);
        Assert.Equal("Tool put away", slot.At(1300)?.Text);
        Assert.Equal(1, slot.At(1300)!.Value.Alpha);
        Assert.InRange(slot.At(1200 + ShaperToastSlot.ShowMs - 10)!.Value.Alpha, 0.01f, .99f);  // fading
        Assert.Null(slot.At(1200 + ShaperToastSlot.ShowMs + 1));
        slot.Show("  ", 5000);
        Assert.Null(slot.At(5001));
    }

    // ---- 8: small, game-like hints with the status apart ----

    private static readonly ShaperSelectionState Nothing = new(1, null, null, null, 0);
    private static readonly ShaperSelectionState Box = new(3, new SelectionWire(SelectionShape.Cuboid, new CellBox(0, 0, 0, 6, 4, 10), 1, []),
        new CellPos(0, 0, 0), new CellPos(5, 3, 9), 240);

    [Fact] public void The_wand_shows_corner_hints_and_its_status_apart()
    {
        var row = WandInput.Hints(Nothing, "T");
        Assert.Equal([ShaperHint.Left("Corner 1"), ShaperHint.Right("Corner 2"), ShaperHint.Press("T", "Shaper mode")], row.Hints);
        Assert.Equal("Nothing selected", row.Status);
        Assert.Equal(ShaperHints.WandPriority, row.Priority);
        var box = WandInput.Hints(Box, "T");
        Assert.Equal("6 × 4 × 10 cells", box.Status);
        Assert.Contains(ShaperHint.Wheel("Grow", "Shift"), box.Hints);
        Assert.All(row.Hints.Concat(box.Hints), h => Assert.True(h.Label.Length <= 14, $"'{h.Label}' is a sentence, not a hint"));
    }

    [Fact] public void Shaper_mode_shows_its_hints_with_the_next_Esc_and_the_status_apart()
    {
        var row = ShaperHud.ModeRow(Nothing, false, true, true, ShaperGrid.Default, null, null, EscapeStep.None);
        Assert.Equal(ShaperHints.ModePriority, row.Priority);
        Assert.Equal([ShaperHint.Left("Corner 1"), ShaperHint.Right("Corner 2"), ShaperHint.Press("Tab", "Tools")], row.Hints);
        Assert.Equal("Nothing selected", row.Status);
        var boxed = ShaperHud.ModeRow(Box, true, true, true, ShaperGrid.Default, 12, null, EscapeStep.ClearSelection);
        Assert.Contains(ShaperHint.Press("Esc", "Clear"), boxed.Hints);
        Assert.Equal("Box 6 × 4 × 10 cells · aim 12 m · Temporary", boxed.Status);
        Assert.Equal("Waiting for the server", ShaperHud.ModeRow(Box, false, false, true, ShaperGrid.Default, null, null, EscapeStep.None).Status);
        Assert.All(boxed.Hints, h => Assert.True(h.Label.Length <= 14));
    }
}
