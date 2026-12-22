using System.Text.Json;
using System.Text.RegularExpressions;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>card-footer (owner 12-21: "I hate that the bottom part of pages like [this] have a scroll. Trim the text and make
/// them fit."): the card's footer is as tall as its content, measured before it is drawn; its words fit in two lines at
/// 140 % in the narrowest card; Esc never names a fold the card doesn't draw; a message for another tool goes when the card
/// switches; a steady footer allocates nothing.</summary>
public sealed class CardFooterTests : IDisposable
{
    public CardFooterTests() => ShaperTextScale.Use(null);
    public void Dispose() => ShaperTextScale.Use(null);

    // ---------------------------------------------------------------- a stand-in for the game's font

    /// <summary>Kiln's ImGui body text (UiBody: 24 units) and button text (UiControl: 21 units), both times the Text size.</summary>
    private const float BodyUnits = 24, ControlUnits = 21;

    /// <summary>The narrowest card: 488 units, less the card window's padding (24 a side, more than Kiln's real one).</summary>
    internal const float NarrowCardUnits = 488 - 48;

    private static (float, float) M(string text, float size) => RingTextFont.Measure(text, size);

    /// <summary>Measures as the game would, at <see cref="RingTextFont"/>'s widths: whole words, ImGui's line height (the font's
    /// size), a button's words plus Kiln's stone padding, Kiln's button heights (49 units, 40 compact).</summary>
    internal sealed class Font(float scale, float textScale) : IFooterMeasure
    {
        public int Texts;
        public float FontPixels => BodyUnits * textScale * scale;
        public float ButtonUnits(string label, bool compact)
        {
            int id = label.IndexOf("##", StringComparison.Ordinal);
            string shown = id >= 0 ? label[..id] : label;
            return MathF.Ceiling(RingTextFont.Width(shown, ControlUnits * textScale) + (compact ? 44 : 50));
        }
        public float ButtonHeight(bool compact) => (compact ? 40 : 49) * scale;
        public float TextHeight(string text, float size, float wrap)
        {
            Texts++;
            float px = size > 0 ? size : FontPixels;
            return Math.Max(1, SidePanelLayout.Wrap(text, px, wrap, M).Count) * px;
        }
        public int Lines(string text, float size, float wrap) => SidePanelLayout.Wrap(text, size > 0 ? size : FontPixels, wrap, M).Count;
    }

    internal static FooterInput Input(float widthUnits, float scale, float textScale, bool compact, string? message, string? hint = null,
        string apply = "Make change · Enter##footer.apply", string esc = "Esc · Fewer options##footer.esc", bool active = false, float room = 0) =>
        new(widthUnits * scale, scale, compact, active, apply, "Apply · Enter##footer.apply", active ? null : esc, active ? null : "Back · Esc##footer.esc",
            active ? null : "Undo##footer.undo", message, hint, CardFooterLayout.TextSizeFor(compact, scale, textScale), BodyUnits * textScale * scale,
            active ? 36 * scale : 0, 1, Room: room, TextScale: textScale);

    /// <summary>Dear ImGui's own sums for the footer region (ItemSize): the padding, each button row as tall as its tallest
    /// button with the item spacing under it, the line's block and its spacing, then the region's closing item. The region
    /// needs this much to show everything without a scrollbar.</summary>
    private static float ImGuiNeeds(CardFooterLayout l, IFooterMeasure font)
    {
        float s = l.Input.Scale, spacing = CardFooterLayout.SpacingYUnits * s, pad = CardFooterLayout.PadYUnits * s;
        float y = 0, row = 0;
        for (int i = 0; i < l.Buttons.Length; i++)
        {
            if (i > 0 && l.Breaks[i]) { y += row + spacing; row = 0; }
            row = Math.Max(row, font.ButtonHeight(l.Buttons[i].Compact));
        }
        y += row + spacing;                                                   // the cursor after the last row
        if (l.Input.Active) y += l.Input.MeterHeight + spacing;              // the meter
        float line = font.TextHeight("Ag", l.Input.TextSize, l.Wrap);
        if (!string.IsNullOrWhiteSpace(l.Input.Message)) line = Math.Max(line, font.TextHeight(l.Input.Message, l.Input.TextSize, l.Wrap));
        if (!l.Input.Active && !string.IsNullOrWhiteSpace(l.Input.Hint)) line = Math.Max(line, font.TextHeight(l.Input.Hint, l.Input.TextSize, l.Wrap));
        y += line + spacing;                                                  // the line's block, then the closing item at the cursor
        return pad + y + pad;
    }

    public static IEnumerable<object[]> Sizes()
    {
        foreach (float ts in new[] { .8f, 1f, 1.4f })
            foreach (bool compact in new[] { false, true })
                foreach (string lang in new[] { "en", "ko" })
                    yield return [ts, compact, lang];
    }

    // ---------------------------------------------------------------- 1. the footer is as tall as its content

    [Theory, MemberData(nameof(Sizes))]
    public void The_footer_is_exactly_as_tall_as_its_buttons_its_wrapped_message_and_its_padding(float textScale, bool compact, string lang)
    {
        string shortMessage = ShaperLocale.In(lang, "panel.messages.waiting");
        string longMessage = ShaperLocale.In(lang, "ops.kernel.nothing_to_change", lang == "ko" ? "경로 만들기" : "Make path") + " " + ShaperLocale.In(lang, "panel.messages.preview_too_big");
        foreach (float scale in new[] { .667f, 1f, 2f })
            foreach (float width in new[] { NarrowCardUnits, 900 - 48 })
                foreach (string? message in new[] { null, shortMessage, longMessage })
                {
                    var font = new Font(scale, textScale);
                    var l = CardFooterLayout.Build(Input(width, scale, textScale, compact, message), font);
                    float needs = ImGuiNeeds(l, font);
                    // never short (no scrollbar, nothing cut), and no taller than ImGui's sum plus the rounding slack
                    Assert.True(l.Height >= needs, $"{lang} {textScale} {compact} {scale} {width}: {l.Height} < {needs} for '{message}'");
                    Assert.True(l.Height <= needs + CardFooterLayout.Slack + 1, $"{l.Height} vs {needs}: the footer wastes room");
                    Assert.Equal(needs - 2 * CardFooterLayout.PadYUnits * scale, l.ContentHeight, 2);
                    // the wrap the line is measured at is the width it is drawn at: the region's width less its padding
                    Assert.Equal(width * scale - 2 * CardFooterLayout.PadXUnits * scale - 2 * scale, l.Wrap, 2);
                }
    }

    [Fact]
    public void A_longer_message_makes_the_footer_taller_at_once_not_a_frame_later()
    {
        var font = new Font(1, 1.4f);
        var one = CardFooterLayout.Build(Input(NarrowCardUnits, 1, 1.4f, false, "Waiting for the server"), font);
        var two = CardFooterLayout.Build(Input(NarrowCardUnits, 1, 1.4f, false, "Make path would change nothing here. Too big to preview."), font);
        Assert.Equal(1, one.Lines);
        Assert.True(two.Lines >= 2);
        Assert.InRange(two.Height - one.Height - (two.Lines - 1) * font.FontPixels, -1, 1);
        // the old footer took last frame's measured height plus 4 units, missing the region's padding and closing item:
        // the first frame after a change was short (a scrollbar, a half-cut line)
        float oldGuess = one.ButtonsHeight + CardFooterLayout.SpacingYUnits + one.LineHeight + 4;
        Assert.True(oldGuess < ImGuiNeeds(one, font));
    }

    [Fact]
    public void The_last_hover_hint_keeps_its_room_so_the_footer_does_not_jump_while_it_fades()
    {
        var font = new Font(1, 1.4f);
        string hint = ShaperLocale.In("en", "panel.feel.hint.pick_from");
        var message = CardFooterLayout.Build(Input(NarrowCardUnits, 1, 1.4f, false, "Ready"), font);
        var hinted = CardFooterLayout.Build(Input(NarrowCardUnits, 1, 1.4f, false, "Ready", hint), font);
        Assert.True(hinted.Height >= message.Height);
        Assert.Equal(Math.Max(1, font.Lines(hint, 0, hinted.Wrap)), hinted.Lines);
    }

    [Fact]
    public void A_running_job_reserves_Cancel_the_meter_and_the_message()
    {
        var font = new Font(1.5f, 1.4f);
        var l = CardFooterLayout.Build(Input(NarrowCardUnits, 1.5f, 1.4f, false, "Waiting for the server", apply: "Cancel##shaper.cancel", active: true), font);
        Assert.Single(l.Buttons);
        Assert.True(l.Height >= ImGuiNeeds(l, font));
        Assert.True(l.Height <= ImGuiNeeds(l, font) + CardFooterLayout.Slack + 1);
    }

    [Fact]
    public void The_body_keeps_a_sensible_least_height_whatever_the_footer_asks()
    {
        foreach (float scale in new[] { .667f, 1f, 2f })
        {
            var rooms = PanelLayout.BodyAndFooter(560 * scale, 400 * scale, 8 * scale, scale);
            Assert.True(rooms.Body >= PanelLayout.BodyFloorUnits * scale - .01f);
            // a two-line message at 140 % on the shortest card (Area, History: 560 units, less its header and navigation)
            // still gets the whole footer it asks for, and the body keeps its floor
            foreach (float ts in new[] { 1f, 1.4f })
            {
                var font = new Font(scale, ts);
                var l = CardFooterLayout.Build(Input(NarrowCardUnits, scale, ts, false, "Make path would change nothing here."), font);
                var fit = PanelLayout.BodyAndFooter((560 - 40 - 120) * scale, l.Height, 8 * scale, scale);
                Assert.Equal(l.Height, fit.Footer, 2);
                Assert.True(fit.Body >= PanelLayout.BodyFloorUnits * scale, $"{scale} {ts}: body {fit.Body / scale} units");
                Assert.True(l.Rows <= (ts > 1 ? 3 : 2), $"{scale} {ts}: {l.Rows} rows of buttons");
            }
        }
    }

    [Fact]
    public void Make_change_takes_its_short_form_when_that_saves_a_row_and_Esc_keeps_its_words()
    {
        // a font whose Make change is just too wide to share a row with Esc and Undo, while Apply · Enter fits
        var font = new Font(1, 1);
        var wide = CardFooterLayout.Build(Input(900 - 48, 1, 1, false, null), font);
        Assert.Equal(1, wide.Rows);
        Assert.StartsWith("Make change", wide.Buttons[0].Label);
        const string esc = "Esc · Fewer options##footer.esc";
        foreach (float width in Enumerable.Range(300, 500).Select(w => (float)w))
        {
            var big = new Font(1, 1.4f);
            var l = CardFooterLayout.Build(Input(width, 1, 1.4f, false, null), big);
            float line = width - 2 * CardFooterLayout.PadXUnits - 2;
            // Esc says what it does next unless its words are wider than the whole line
            Assert.True(l.Buttons[1].Label == esc || big.ButtonUnits(esc, false) > line, $"{width}: {l.Buttons[1].Label}");
            if (l.Buttons[0].Label.StartsWith("Apply", StringComparison.Ordinal))
            {
                var full = CardFooterLayout.Build(Input(width, 1, 1.4f, false, null) with { ApplyShort = null }, big);
                Assert.True(l.Rows < full.Rows || full.LabelCut, $"{width}: the short form saved nothing");
            }
        }
    }

    // ---------------------------------------------------------------- 2. the words fit

    /// <summary>The texts the footer shows (its message, hover hints and the Enter line's reasons), with plausible values for
    /// their placeholders. Groups, so a new key in them is checked too.</summary>
    private static readonly string[] FooterTexts =
    [
        @"^panel\.messages\.", @"^panel\.enter\.", @"^panel\.feel\.hint\.", @"^panel\.feel\.why\.", @"^panel\.feel\.about\.", @"^tools\.area\.how\.",
        @"^toasts\.(preview_not_ready|preview_ready_keys|plan_aim_card)$", @"^ops\.kernel\.nothing_to_change$", @"^water\.replace\.(nothing|changed_meantime)$",
        @"^props\.refusals\.nothing_to_change$", @"^site\.panel\.confirm_blocked$", @"^panel\.copy\.copying$", @"^panel\.blueprints\.place_how$",
        @"^panel\.save\.(unavailable|bad_name|no_area)$", @"^panel\.settings\.saved$", @"^panel\.water\.not_checked(_refused)?$",
        @"^errors\.canceled_nothing_changed$", @"^panel\.picker\.(pick|pick_change|air_note|water_note)$",
    ];

    /// <summary>The footer's button labels: Make change / Back to world, every Esc step, Undo, Cancel, a site's Place.</summary>
    private static readonly string[] FooterLabels = [@"^panel\.footer\.(?!progress)", @"^site\.panel\.apply_site$"];

    private static object[] ArgsFor(string key, string lang)
    {
        bool ko = lang == "ko";
        string tool = ko ? "경로 만들기" : "Make path", stone = ko ? "돌" : "Stone";
        return key switch
        {
            "panel.footer.world" or "panel.footer.world_short" => ["G"],
            "panel.enter.sphere" or "panel.enter.outline" => [ko ? "왼쪽 클릭" : "Left click", ko ? "오른쪽 클릭" : "Right click"],
            "panel.enter.cells" => [ko ? "바꾸기" : "Replace", 12345],
            "panel.enter.replace" => [ko ? "바꾸기 12,345칸" : "Replace 12,345 cells", stone, ko ? "흙" : "Dirt"],
            "panel.enter.with" => [ko ? "채우기 12,345칸" : "Fill 12,345 cells", stone],
            "panel.enter.drain" => [12345],
            "panel.feel.hint.variant" => [tool, ko ? "곡선을 따라 길을 팝니다" : "digs a path along the curve"],
            "panel.feel.hint.use" or "panel.feel.hint.recent" => [stone],
            "panel.picker.air_note" => [ko ? "공기 (비어 있음)" : "Air (empty)"],
            "panel.copy.copying" => ["Ctrl+V"],
            "panel.blueprints.place_how" => [ko ? "탑" : "Tower", "Enter"],
            "panel.water.not_checked" or "panel.water.not_checked_refused" => [ko ? "바쁨." : "Busy."],
            "ops.kernel.nothing_to_change" => [tool],
            "panel.messages.preview_ready" or "toasts.preview_ready_keys" => ["Enter", "Esc"],
            _ when key.StartsWith("panel.footer.esc.", StringComparison.Ordinal) || key == "panel.footer.back_short" => ["Esc"],
            _ when key.StartsWith("tools.area.how.", StringComparison.Ordinal) => [ko ? "왼쪽 클릭" : "Left click", ko ? "오른쪽 클릭" : "Right click"],
            _ => ["Enter", "Esc", stone],
        };
    }

    private static Dictionary<string, string> Raw(string lang)
    {
        var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(TuningTests.FindRoot(), "locales", lang + ".json")), options);
        var texts = new Dictionary<string, string>();
        void Walk(JsonElement e, string at)
        {
            if (e.ValueKind == JsonValueKind.Object) foreach (var p in e.EnumerateObject()) Walk(p.Value, at.Length == 0 ? p.Name : at + "." + p.Name);
            else if (e.ValueKind == JsonValueKind.String) texts[at] = e.GetString()!;
        }
        Walk(doc.RootElement, "");
        return texts;
    }

    private static IEnumerable<string> Keys(params string[] patterns) =>
        Raw("en").Keys.Where(k => patterns.Any(p => Regex.IsMatch(k, p))).ToList();

    [Theory]
    [InlineData("en", false)]
    [InlineData("ko", false)]
    [InlineData("en", true)]
    [InlineData("ko", true)]
    public void Every_footer_message_and_hint_takes_at_most_two_lines_at_140_percent_in_the_narrowest_card(string lang, bool compact)
    {
        var keys = Keys(FooterTexts).ToList();
        Assert.True(keys.Count > 60, $"only {keys.Count} footer texts found");
        var font = new Font(1, 1.4f);
        var wrap = CardFooterLayout.Build(Input(NarrowCardUnits, 1, 1.4f, compact, null), font).Wrap;
        float size = CardFooterLayout.TextSizeFor(compact, 1, 1.4f);
        var over = new List<string>();
        foreach (string key in keys)
        {
            string text = ShaperLocale.In(lang, key, ArgsFor(key, lang));
            Assert.DoesNotContain("{", text);
            int lines = font.Lines(text, size, wrap);
            if (lines > 2) over.Add($"{key} ({lines} lines): {text}");
        }
        // a Fill tile's hover hint: its name, then what it does
        var raw = Raw(lang);
        foreach (string key in keys.Where(k => k.StartsWith("panel.feel.about.", StringComparison.Ordinal)))
        {
            string op = key["panel.feel.about.".Length..];
            string text = ShaperLocale.In(lang, "panel.feel.hint.variant", raw[ShaperJobs.ById("fill")!.Variants.First(v => Operations.OperationText.KeyOf(v.Op) == op).LabelKey], raw[key]);
            int lines = font.Lines(text, size, wrap);
            if (lines > 2) over.Add($"{key} as a tile's hint ({lines} lines): {text}");
        }
        Assert.True(over.Count == 0, $"{lang}{(compact ? " compact" : "")}: shorten these (the footer fits them, but more than two lines crowd the card):\n" + string.Join("\n", over));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ko")]
    public void No_footer_button_label_is_cut_at_140_percent_in_the_narrowest_card(string lang)
    {
        var font = new Font(1, 1.4f);
        float line = NarrowCardUnits - 2 * CardFooterLayout.PadXUnits - 2;
        foreach (string key in Keys(FooterLabels))
        {
            string label = ShaperLocale.In(lang, key, ArgsFor(key, lang));
            Assert.True(font.ButtonUnits(label, false) <= line, $"{key}: '{label}' is {font.ButtonUnits(label, false)} units, the line {line}");
        }
        // a site's Place with its costs gives way to its short form rather than being cut
        string costly = ShaperLocale.In(lang, "site.panel.apply_with_cost", "Enter", lang == "ko" ? "돌 120 · 나무 64 · 쇠 12" : "120 Stone · 64 Wood · 12 Iron");
        string plain = ShaperLocale.In(lang, "site.panel.apply_site", "Enter");
        foreach (bool compact in new[] { false, true })
        {
            var l = CardFooterLayout.Build(Input(NarrowCardUnits, 1, 1.4f, compact, null, apply: costly + "##footer.apply") with { ApplyShort = plain + "##footer.apply" }, font);
            Assert.False(l.LabelCut);
            Assert.Equal(plain + "##footer.apply", l.Buttons[0].Label);
        }
        foreach (string step in Keys(@"^panel\.footer\.esc\."))
        {
            var l = CardFooterLayout.Build(Input(NarrowCardUnits, 1, 1.4f, false, null, esc: ShaperLocale.In(lang, step, "Esc") + "##footer.esc"), font);
            Assert.False(l.LabelCut, step);
        }
    }

    [Fact]
    public void Korean_keeps_every_trimmed_texts_placeholders()
    {
        var en = Raw("en");
        var ko = Raw("ko");
        foreach (string key in Keys(FooterTexts).Concat(Keys(FooterLabels)))
        {
            Assert.True(ko.ContainsKey(key), $"{key}: no Korean");
            string[] Of(string text) => Regex.Matches(text, @"\{\d+(:[^}]*)?\}").Select(m => m.Value).Order().ToArray();
            Assert.True(Of(en[key]).SequenceEqual(Of(ko[key])), $"{key}: en '{en[key]}' ko '{ko[key]}'");
        }
    }

    // ---------------------------------------------------------------- 3. Esc on a card without the More options fold

    private static ShaperPanel Panel(PanelSessionTests.Session session, List<string> said, Func<long>? clock = null)
    {
        var p = new ShaperPanel(session) { Clock = clock ?? (() => 1000), EscapeToast = said.Add };
        p.SetMaterials([new MaterialChoice(9, "Stone Block", "Blocks", new(77), new(1, 2, 3, 4))]);
        return p;
    }

    [Fact]
    public void Esc_skips_an_open_More_options_fold_on_a_card_that_does_not_draw_it_and_says_what_it_really_does()
    {
        var session = new PanelSessionTests.Session();
        var said = new List<string>();
        using var p = Panel(session, said);
        // the owner's screenshot: More options open on Make path, then Edit curve opens Area → Curve
        Assert.True(p.OpenJob("fill"));
        Assert.True(p.Choose("fill", "fill.path"));
        p.ToggleMoreOptions();
        Assert.Equal("Esc · Fewer options", p.EscapeLabel());
        Assert.True(p.Choose("area", "area.curve"));
        Assert.NotEqual("Esc · Fewer options", p.EscapeLabel());

        foreach (var j in ShaperJobs.Ring.Concat(ShaperJobs.Pills))
        {
            said.Clear();
            Assert.True(p.OpenJob(j.Id), j.Id);
            p.ToggleMoreOptions();                                           // an open fold, whatever the card
            string label = p.EscapeLabel();
            if (ShaperPanel.DrawsMoreOptions(j))
            {
                Assert.Equal("Esc · Fewer options", label);
                p.Back();
                Assert.Equal("More options closed", said[^1]);
                continue;
            }
            Assert.NotEqual("Esc · Fewer options", label);
            p.Back();
            Assert.NotEqual("More options closed", said[^1]);               // the label said what Esc did
            Assert.Equal(label.Replace("Esc · ", ""), StepNamed(said[^1]));
        }
        Assert.Contains(ShaperJobs.Ring.Concat(ShaperJobs.Pills), j => !ShaperPanel.DrawsMoreOptions(j) && j.Id == "area");
    }

    /// <summary>The Esc button's words for the step a toast reports.</summary>
    private static string StepNamed(string toast) => toast switch
    {
        "Tool put away" => "Put tool away",
        "Preview dropped" => "Drop preview",
        "Tool ring closed" => "Close tools",
        "Material picker closed" => "Close picker",
        "Back to the groups" => "Back to groups",
        "Panel closed" => "Close",
        _ => toast,
    };

    [Fact]
    public void An_external_tool_arms_with_no_card_so_Esc_never_names_the_fold()
    {
        var session = new PanelSessionTests.Session();
        var said = new List<string>();
        using var p = Panel(session, said);
        Assert.True(p.OpenJob("shapes"));
        p.ToggleMoreOptions();
        Assert.True(p.ArmTool(new("set", false, 1), "Brush"));            // //brush and friends: the card has no job
        Assert.Equal("Esc · Put tool away", p.EscapeLabel());
    }

    // ---------------------------------------------------------------- 4. a stale message from another tool

    [Fact]
    public void A_message_for_another_tool_goes_when_the_card_switches_and_nothing_else_changes()
    {
        var session = new PanelSessionTests.Session();
        var said = new List<string>();
        using var p = Panel(session, said);
        Assert.True(p.OpenJob("fill"));
        Assert.True(p.Choose("fill", "fill.set"));
        Assert.True(p.Stage(new("set", false, 1)));
        uint id = session.Sent[^1].Id;
        session.Refuse(id, RefusalCode.BadArguments, "Make path would change nothing here.");
        p.Tick();
        Assert.Equal("Make path would change nothing here.", p.Message);
        int sent = session.Sent.Count;
        var phase = p.State.Phase;
        bool active = p.Job.Active;

        Assert.True(p.Choose("area", "area.curve"));                        // the Curve card: marking, not filling
        Assert.DoesNotContain("change nothing", p.Message);
        Assert.Equal(sent, session.Sent.Count);                             // only the shown message changed
        Assert.Equal(phase, p.State.Phase);
        Assert.Equal(active, p.Job.Active);

        // the same tool keeps its words
        Assert.True(p.Choose("fill", "fill.set"));
        Assert.True(p.Stage(new("set", false, 1)));
        session.Refuse(session.Sent[^1].Id, RefusalCode.BadArguments, "Set would change nothing here.");
        p.Tick();
        Assert.True(p.Choose("fill", "fill.set"));
        Assert.Equal("Set would change nothing here.", p.Message);
        Assert.True(p.OpenJob("blueprints"));                               // a card with no tool of its own
        Assert.DoesNotContain("change nothing", p.Message);
    }

    [Fact]
    public void A_running_change_keeps_its_words_when_the_card_switches()
    {
        var session = new PanelSessionTests.Session();
        var said = new List<string>();
        using var p = Panel(session, said);
        p.SetGrid(.5, default);
        Assert.True(p.OpenJob("fill"));
        Assert.True(p.Choose("fill", "fill.set"));
        Assert.True(p.Stage(new("set", false, 1)));
        session.Answer(session.Sent[^1].Id);
        p.Tick();
        Assert.True(p.Apply());
        string waiting = p.Message;
        Assert.True(p.Job.Active);
        Assert.True(p.Choose("area", "area.curve"));
        Assert.Equal(waiting, p.Message);
    }

    // ---------------------------------------------------------------- 5. a steady footer

    [Fact]
    public void A_steady_footer_measures_nothing_and_allocates_nothing()
    {
        var session = new PanelSessionTests.Session();
        var said = new List<string>();
        using var p = Panel(session, said);
        Assert.True(p.OpenJob("fill"));
        var font = new Font(1, 1);
        var first = p.FooterLayout(440, 1, 24, 1, false, font);
        Assert.True(font.Texts > 0);
        int measured = font.Texts;
        for (int i = 0; i < 200; i++) Assert.Same(first, p.FooterLayout(440, 1, 24, 1, false, font)); // warm
        Assert.Equal(measured, font.Texts);
        long[] windows = new long[3];
        for (int w = 0; w < windows.Length; w++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 500; i++) p.FooterLayout(440, 1, 24, 1, false, font);
            windows[w] = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Assert.True(windows.Min() == 0, $"a steady footer allocated {string.Join(", ", windows)} bytes per 500 frames");
        Assert.Equal(measured, font.Texts);
        // a change lays it out again: another width, another text size, another message
        Assert.NotSame(first, p.FooterLayout(600, 1, 24, 1, false, font));
        Assert.NotSame(p.FooterLayout(600, 1, 24, 1, false, font), p.FooterLayout(600, 1, 33.6f, 1.4f, false, font));

        // a footer that got all it asks has no scrollbar and doesn't scroll with the wheel
        Assert.Equal(UiWindowFlags.NoScrollbar | UiWindowFlags.NoScrollWithMouse, PanelLayout.FixedWindow(scroll: false));
    }

    // ---------------------------------------------------------------- 6. footer-review

    /// <summary>What the shortest card (Area, History) leaves its body and footer, in units. Measured on pictures of the real panel:
    /// an admin's card has a second row of buttons above the body, and the rows above grow with the Text size.</summary>
    private static float CardAreaUnits(bool admin, float textScale) => (admin ? 356 : 404) - 27.5f * (textScale - 1);
    private const float FillCardAreaUnits = 404; // an ordinary player's at 100 %

    /// <summary>A protection refusal as the server composes it (RequestPipeline: the nearest object with how far and which way,
    /// "and N more", then the player's or the admin's words).</summary>
    private static string Protected(string lang, bool admin, bool several)
    {
        string name = ShaperLocale.In(lang, several ? "errors.protected.chest_with_items" : "errors.protected.flame_altar", lang == "ko" ? "상자" : "Chest");
        string where = ShaperLocale.In(lang, "errors.protected.where", name, several ? 120 : 14,
            ShaperLocale.In(lang, several ? "errors.protected.dir.south_west" : "errors.protected.dir.north_east"));
        string what = several ? ShaperLocale.In(lang, "errors.protected.and_more", where, 12) : where;
        return ShaperLocale.In(lang, admin ? "errors.protected.in_the_way_admin" : "errors.protected.in_the_way", what);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ko")]
    public void A_protection_refusal_fits_the_footer_of_the_tool_s_card_at_100_percent(string lang)
    {
        // the protection fix (merged with this lane) made these the footer's longest words: they grow it and must not cut
        // (in the player's own text size; an admin's longer one takes a smaller text: A_protection_refusal_shows_whole_...)
        foreach (bool several in new[] { false, true })
        {
            string text = Protected(lang, false, several);
            Assert.DoesNotContain("{", text);
            var font = new Font(1, 1);
            var l = CardFooterLayout.Build(Input(NarrowCardUnits, 1, 1, false, text, esc: "Esc · Close##footer.esc"), font);
            var rooms = PanelLayout.CardRooms(CardAreaUnits(false, 1), l, 8, 1, false);
            Assert.True(l.FitsIn(rooms.Footer), $"{lang} several={several}: {l.Lines} lines, the footer gets {rooms.Footer} of {l.Height}: {text}");
        }
        // at 140 % the usual refusal (one object) still fits
        var one = CardFooterLayout.Build(Input(NarrowCardUnits, 1, 1.4f, false, Protected(lang, false, false), esc: "Esc · Close##footer.esc"), new Font(1, 1.4f));
        Assert.True(one.FitsIn(PanelLayout.CardRooms(CardAreaUnits(false, 1.4f), one, 8, 1, false).Footer), $"{lang}: {one.Lines} lines at 140 %");
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ko")]
    public void A_protection_refusal_shows_whole_without_scrolling_at_every_text_size(string lang)
    {
        // audit-ring: an admin's refusal at 140 % was longer than the footer's room, so the footer scrolled. A line too long for
        // its room is drawn in the compact card's text instead.
        foreach (float ts in new[] { 1f, 1.2f, 1.4f })
            foreach (bool compact in new[] { false, true })
                foreach (bool admin in new[] { false, true })
                    foreach (bool several in new[] { false, true })
                    {
                        string text = Protected(lang, admin, several);
                        // the shortest card; a compact card on a 720p screen at Kiln's largest Size (UiMergeTests' numbers)
                        float scale = compact ? 1.5f : 1;
                        float area = compact ? 600 - (40 + 36 + 34 + 8) * scale : CardAreaUnits(admin, ts);
                        float room = PanelLayout.FooterRoom(area, 8 * scale, scale);
                        var font = new Font(scale, ts);
                        CardFooterLayout Foot(string message) => CardFooterLayout.Build(compact
                            ? Input(NarrowCardUnits, scale, ts, true, message, apply: "Apply · Enter##footer.apply", esc: "Back · Esc##footer.esc", room: room)
                            : Input(NarrowCardUnits, scale, ts, false, message, esc: "Esc · Close##footer.esc", room: room), font);
                        var l = Foot(text);
                        var rooms = PanelLayout.CardRooms(area, l, 8 * scale, scale, compact);
                        string what = $"{lang} {ts} compact={compact} admin={admin} several={several}: {l.Lines} lines at {l.TextSize}";
                        Assert.True(l.FitsIn(rooms.Footer), $"{what}, the footer gets {rooms.Footer} of {l.Height}");
                        Assert.True(rooms.Body >= PanelLayout.MessageBodyFloorUnits * scale - .01f, what);
                        // measured at the size it is drawn at, and never smaller than the compact card's text at 100 %
                        Assert.Equal(font.TextHeight(text, l.TextSize, l.Wrap), l.LineHeight, 2);
                        Assert.True(l.TextSize == 0 || l.TextSize >= CardFooterLayout.CompactTextUnits * scale - .01f, what);
                        // a usual message keeps the player's text size, also under three rows of buttons (the longest Esc label)
                        void Usual(CardFooterLayout usual)
                        {
                            Assert.Equal(usual.Input.TextSize, usual.TextSize);
                            Assert.True(usual.FitsIn(PanelLayout.CardRooms(area, usual, 8 * scale, scale, compact).Footer), $"{what}: {usual.Input.Message}");
                        }
                        Usual(Foot("Make path would change nothing here."));
                        if (!compact) Usual(CardFooterLayout.Build(l.Input with { Message = "Ready", Esc = "Esc · Fewer options##footer.esc" }, font));
                    }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ko")]
    public void A_finished_copy_s_answer_with_every_note_shows_whole(string lang)
    {
        // what the server says after a copy: the count, then what it left out or copied empty
        string text = ShaperLocale.In(lang, "ops.clipboard.copied", 1_234_567, 123) + " " + ShaperLocale.In(lang, "ops.objects.reach_left_out_other", 12) +
            " " + ShaperLocale.In(lang, "ops.objects.copied_empty");
        text = ShaperLocale.In(lang, "panel.copy.done", text, "Ctrl+V");
        Assert.EndsWith(lang == "ko" ? "붙여넣기." : "Ctrl+V pastes it.", text);
        foreach (float ts in new[] { 1f, 1.2f, 1.4f })
        {
            float area = CardAreaUnits(true, ts), room = PanelLayout.FooterRoom(area, 8, 1);
            var l = CardFooterLayout.Build(Input(NarrowCardUnits, 1, ts, false, text, esc: "Esc · Close##footer.esc", room: room), new Font(1, ts));
            var rooms = PanelLayout.CardRooms(area, l, 8, 1, false);
            Assert.True(l.FitsIn(rooms.Footer), $"{lang} {ts}: {l.Lines} lines, the footer gets {rooms.Footer} of {l.Height}: {text}");
        }
    }

    [Fact]
    public void A_footer_that_cannot_get_all_it_asks_scrolls_rather_than_cutting_its_words()
    {
        // a card the player shrank (here: no smaller text either): more than the body's floor leaves the footer
        var font = new Font(1, 1.4f);
        var l = CardFooterLayout.Build(Input(NarrowCardUnits, 1, 1.4f, false, Protected("en", true, true)), font);
        var rooms = PanelLayout.BodyAndFooter(FillCardAreaUnits, l.Height, 8, 1);
        Assert.True(rooms.Body >= PanelLayout.BodyFloorUnits - .01f);
        Assert.False(l.FitsIn(rooms.Footer));
        // a usual footer gets all it asks
        var usual = CardFooterLayout.Build(Input(NarrowCardUnits, 1, 1.4f, false, "Make path would change nothing here."), font);
        Assert.True(usual.FitsIn(PanelLayout.BodyAndFooter(FillCardAreaUnits, usual.Height, 8, 1).Footer));
        // a squeezed footer scrolls: its line wraps beside the scrollbar, and its block holds every line it then takes
        Assert.Equal(UiWindowFlags.None, PanelLayout.FixedWindow(scroll: true));
        string words = Protected("en", true, true);
        float left = l.Wrap - 14;
        var (wrap, block) = l.SqueezedLine(words, left, font);
        Assert.True(wrap <= left);
        Assert.Equal(font.TextHeight(words, l.TextSize, wrap), block);
        Assert.True(block >= l.LineHeight);
        Assert.Equal((l.Wrap, l.LineHeight), l.SqueezedLine("", 10_000, font)); // room enough: as laid out
    }

    [Fact]
    public void The_body_and_the_footer_fill_the_card_exactly()
    {
        // ImGui puts one spacing between the two regions and none after the last, so nothing may follow them in the window: every
        // card scrolled by one more spacing because an empty item did
        foreach (float scale in new[] { 2 / 3f, 1f, 1.5f })
            foreach (bool compact in new[] { false, true })
                foreach (string message in new[] { "Ready", Protected("en", true, true) })
                {
                    float area = CardAreaUnits(true, 1.4f) * scale, gap = 8 * scale;
                    var l = CardFooterLayout.Build(Input(NarrowCardUnits, scale, 1.4f, compact, message, room: PanelLayout.FooterRoom(area, gap, scale)), new Font(scale, 1.4f));
                    var rooms = PanelLayout.CardRooms(area, l, gap, scale, compact);
                    Assert.Equal(area, rooms.Body + gap + rooms.Footer, 2);
                    Assert.True(l.FitsIn(rooms.Footer));
                }
    }

    [Fact]
    public void The_card_gives_a_long_message_room_from_the_body_and_a_usual_one_takes_none()
    {
        foreach (bool compact in new[] { false, true })
        {
            var font = new Font(1, 1.4f);
            float floor = compact ? PanelLayout.CompactBodyFloorUnits : PanelLayout.BodyFloorUnits;
            var usual = CardFooterLayout.Build(Input(NarrowCardUnits, 1, 1.4f, compact, "Ready"), font);
            var rooms = PanelLayout.CardRooms(FillCardAreaUnits, usual, 8, 1, compact);
            Assert.Equal(usual.Height, rooms.Footer);
            Assert.Equal(FillCardAreaUnits - 8 - usual.Height, rooms.Body);
            Assert.True(rooms.Body >= floor);
            // more than the usual floor leaves: the body gives way, but a control still shows
            var tall = CardFooterLayout.Build(Input(NarrowCardUnits, 1, 1.4f, compact, string.Concat(Enumerable.Repeat(Protected("en", true, true) + " ", 4))), font);
            rooms = PanelLayout.CardRooms(FillCardAreaUnits, tall, 8, 1, compact);
            Assert.Equal(PanelLayout.MessageBodyFloorUnits, rooms.Body);
            Assert.Equal(FillCardAreaUnits - 8, rooms.Body + rooms.Footer);
            Assert.Equal(PanelLayout.FooterRoom(FillCardAreaUnits, 8, 1), rooms.Footer);   // the most a footer can get
        }
        // Settings has no footer
        Assert.Equal(FillCardAreaUnits - 16, PanelLayout.CardRooms(FillCardAreaUnits, null, 8, 1, false).Body);
    }

    [Fact]
    public void A_job_switch_keeps_More_options_open_while_one_of_its_choices_is_on()
    {
        var session = new PanelSessionTests.Session();
        var said = new List<string>();
        using var p = Panel(session, said);
        Assert.True(p.OpenJob("fill"));
        Assert.True(p.Choose("fill", "fill.path"));
        p.ToggleMoreOptions();
        p.SetTemporaryOnce(true);                                          // a one-off temporary change: it applies to the next change
        Assert.True(p.MoreOptionsSet);
        Assert.True(p.Choose("area", "area.curve"));                        // Edit curve
        Assert.True(p.MoreOptionsOpen);
        Assert.NotEqual("Esc · Fewer options", p.EscapeLabel());           // the Curve card doesn't draw the fold: Esc skips it
        Assert.True(p.Choose("fill", "fill.path"));                         // Make path: the switch that applies is still in view
        Assert.True(p.MoreOptionsOpen);
        Assert.Equal("Esc · Fewer options", p.EscapeLabel());
        Assert.True(p.OpenJob("shapes"));
        Assert.True(p.MoreOptionsOpen);
        // nothing chosen in it: another card folds it, as before
        p.SetTemporaryOnce(false);
        Assert.False(p.MoreOptionsSet);
        Assert.True(p.Choose("area", "area.curve"));
        Assert.False(p.MoreOptionsOpen);
        Assert.True(p.OpenJob("fill"));
        p.ToggleMoreOptions();
        Assert.True(p.OpenJob("shapes"));
        Assert.False(p.MoreOptionsOpen);
    }

    /// <summary>A measure whose button height can change (another look).</summary>
    private sealed class Tall(IFooterMeasure inner, float button) : IFooterMeasure
    {
        public float ButtonUnits(string label, bool compact) => inner.ButtonUnits(label, compact);
        public float ButtonHeight(bool compact) => button;
        public float TextHeight(string text, float size, float wrap) => inner.TextHeight(text, size, wrap);
    }

    [Fact]
    public void The_footer_is_laid_out_again_when_Kiln_s_Text_size_or_its_buttons_change()
    {
        var session = new PanelSessionTests.Session();
        var said = new List<string>();
        using var p = Panel(session, said);
        Assert.True(p.OpenJob("fill"));
        var font = new Font(1, 1);
        var first = p.FooterLayout(440, 1, 24, 1, false, font, 1);
        Assert.Same(first, p.FooterLayout(440, 1, 24, 1, false, font, 1));
        // Kiln's Text size grows the buttons' words (Kiln's kit text) even if the current font's size says nothing of it
        var bigger = p.FooterLayout(440, 1, 24, 1, false, font, 1.4f);
        Assert.NotSame(first, bigger);
        // another look: taller buttons
        var tall = p.FooterLayout(440, 1, 24, 1, false, new Tall(font, 60), 1.4f);
        Assert.NotSame(bigger, tall);
        Assert.True(tall.Height > bigger.Height);
    }

    [Fact]
    public void Until_the_meter_is_drawn_the_footer_keeps_at_least_its_line_and_padding_for_it()
    {
        var session = new PanelSessionTests.Session();
        var said = new List<string>();
        using var p = Panel(session, said);
        p.SetGrid(.5, default);
        Assert.True(p.OpenJob("fill"));
        Assert.True(p.Choose("fill", "fill.set"));
        Assert.True(p.Stage(new("set", false, 1)));
        session.Answer(session.Sent[^1].Id);
        p.Tick();
        Assert.True(p.Apply());
        Assert.True(p.Job.Active);
        // 140 % at UI scale 1.5: the meter's 50-pixel line and a frame's padding are taller than a button (49 units, 73.5 pixels)
        float scale = 1.5f, font = 24 * 1.4f * scale;
        var l = p.FooterLayout(440 * scale, scale, font, 1.4f, false, new Font(scale, 1.4f), 1.4f);
        Assert.True(l.Input.MeterHeight >= font + ShaperPanel.MeterPadUnits * scale, $"{l.Input.MeterHeight} for a {font} px line");
        Assert.True(l.Input.MeterHeight >= 49 * scale);
    }

    [Fact]
    public void Every_material_tile_in_the_picker_names_its_material_in_a_tip_without_allocating()
    {
        var session = new PanelSessionTests.Session();
        var said = new List<string>();
        using var p = Panel(session, said);
        var stone = new MaterialChoice(9, "Stone Block", "Blocks", new(77), new(1, 2, 3, 4));
        var names = p.PickerTileNames();
        Assert.Equal(ShaperLocale.Get("panel.picker.water"), names.Water);
        Assert.Equal(ShaperLocale.Get("panel.picker.air"), names.Air);
        // the material's own name: the very string the line under the grid shows for it
        Assert.Same(stone.Name, ShaperPanel.PickerTileTip(stone, false, false, names));
        Assert.Same(names.Water, ShaperPanel.PickerTileTip(null, true, false, names));
        Assert.Same(names.Air, ShaperPanel.PickerTileTip(null, false, true, names));
        for (int i = 0; i < 100; i++) { names = p.PickerTileNames(); ShaperPanel.PickerTileTip(stone, false, false, names); } // warm
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            names = p.PickerTileNames();
            ShaperPanel.PickerTileTip(stone, false, false, names);
            ShaperPanel.PickerTileTip(null, true, false, names);
            ShaperPanel.PickerTileTip(null, false, true, names);
        }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Same(names.Water, p.PickerTileNames().Water);                // read once, kept

        // the grid and Done under it are flat for a gamepad: no extra press to enter either
        Assert.Equal(UiChildFlags.NavFlattened, PanelLayout.ChildFlags(false, true));
        Assert.Equal(UiChildFlags.Border, PanelLayout.ChildFlags(true, false));
    }

    [Fact]
    public void The_picker_s_new_lines_are_in_both_languages_and_say_the_same()
    {
        foreach (string key in new[] { "panel.picker.water_note", "panel.picker.air_replace" })
            foreach (string lang in new[] { "en", "ko" })
                Assert.NotEqual(key, ShaperLocale.In(lang, key));
        // the water line says it is not a brush in both
        Assert.Contains("brush", ShaperLocale.In("en", "panel.picker.water_note"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("브러시", ShaperLocale.In("ko", "panel.picker.water_note"));
        // the Korean trims kept what they say: the tool a group can't use, and what to do with a preview too big to show
        Assert.Contains("도구", ShaperLocale.In("ko", "panel.enter.group_cant"));
        Assert.Contains("작게", ShaperLocale.In("ko", "panel.messages.preview_too_big"));
    }
}
