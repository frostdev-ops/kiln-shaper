using System.Text.Json;
using System.Text.RegularExpressions;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>card-footer (owner 12-21: "I hate that the bottom part of pages like [this] have a scroll. Trim the text and make
/// them fit."): the card's footer is one line of words over one row of buttons, as tall as its content, measured before it is
/// drawn; its words fit in two lines at 140 % in the narrowest card; Esc never names a fold the card doesn't draw; a message for another tool goes when the card
/// switches; a steady footer allocates nothing.</summary>
public sealed class CardFooterTests : IDisposable
{
    public CardFooterTests() => ShaperTextScale.Use(null);
    public void Dispose() => ShaperTextScale.Use(null);

    // ---------------------------------------------------------------- a stand-in for the game's font

    /// <summary>The narrowest card: 488 units, less the card window's padding (24 a side, as the real pictures have it).</summary>
    internal const float NarrowCardUnits = 488 - 48;

    private static (float, float) M(string text, float size) => RingTextFont.Measure(text, size);

    /// <summary>Measures as the game would, at <see cref="RingTextFont"/>'s widths: whole words, ImGui's line height (the font's
    /// size).</summary>
    internal sealed class Font : IFooterMeasure
    {
        public int Texts;
        public float ButtonText(string label, float size)
        {
            Texts++;
            int id = label.IndexOf("##", StringComparison.Ordinal);
            return RingTextFont.Width(id >= 0 ? label[..id] : label, size);
        }
        public float TextHeight(string text, float size, float wrap)
        {
            Texts++;
            return Math.Max(1, Lines(text, size, wrap)) * size;
        }
        public static int Lines(string text, float size, float wrap) => SidePanelLayout.Wrap(text, size, wrap, M).Count;
    }

    internal static FooterInput Input(float widthUnits, float scale, float textScale, string? message, string apply = "Build the outline · Enter##footer.apply",
        string esc = "Fewer options · Esc##footer.esc", bool active = false, float room = 0) =>
        new(widthUnits * scale, scale, active, apply, "Build the outline##footer.apply", active ? null : esc, active ? null : "Fewer · Esc##footer.esc",
            active ? null : "Undo##footer.undo", message, 1, textScale, room);

    /// <summary>What the footer region's content takes: the rule, the line's block, the row of buttons and the room for their glow.
    /// Dear ImGui puts no spacing after the last item, so the region shows it all without a scrollbar at this height.</summary>
    private static float ImGuiNeeds(CardFooterLayout l, IFooterMeasure font)
    {
        if (l.Input.Message is null) return (CardFooterLayout.RuleUnits + l.ButtonHeight + CardFooterLayout.PadUnits) * l.Input.Scale; // a page with nothing to say
        float line = font.TextHeight("Ag", l.TextSize, l.Wrap);
        if (!string.IsNullOrWhiteSpace(l.Input.Message)) line = Math.Max(line, font.TextHeight(l.Input.Message, l.TextSize, l.Wrap));
        return line + (CardFooterLayout.RuleUnits + CardFooterLayout.GapUnits + l.ButtonHeight + CardFooterLayout.PadUnits) * l.Input.Scale;
    }

    /// <summary>The row's buttons stand beside each other inside the region.</summary>
    private static void OneRow(CardFooterLayout l, string what)
    {
        float room = l.Input.Width / l.Input.Scale - 2 * CardFooterLayout.PadUnits;
        Assert.All(l.Breaks, b => Assert.False(b, what));
        Assert.All(l.Buttons, b => Assert.False(b.Compact, what));        // every button in the same style, so the same height (UXB-29)
        Assert.False(l.LabelCut, $"{what}: words cut");
        Assert.True(l.Fitted.Sum() + CardFooterLayout.ButtonGapUnits * (l.Fitted.Length - 1) <= room + .01f, $"{what}: the row is wider than the card");
    }

    public static IEnumerable<object[]> Sizes()
    {
        foreach (float ts in new[] { .8f, 1f, 1.4f })
            foreach (string lang in new[] { "en", "ko" })
                yield return [ts, lang];
    }

    // ---------------------------------------------------------------- 1. the footer is as tall as its content

    [Theory, MemberData(nameof(Sizes))]
    public void The_footer_is_exactly_as_tall_as_its_wrapped_message_its_buttons_and_its_padding(float textScale, string lang)
    {
        string shortMessage = ShaperLocale.In(lang, "panel.messages.waiting");
        string longMessage = ShaperLocale.In(lang, "ops.kernel.nothing_to_change", lang == "ko" ? "경로 만들기" : "Make path") + " " + ShaperLocale.In(lang, "panel.messages.preview_too_big");
        var font = new Font();
        foreach (float scale in new[] { .667f, 1f, 2f })
            foreach (float width in new[] { NarrowCardUnits, 900 - 48 })
                foreach (string? message in new[] { null, "", shortMessage, longMessage })
                {
                    var l = CardFooterLayout.Build(Input(width, scale, textScale, message), font);
                    float needs = ImGuiNeeds(l, font);
                    string what = $"{lang} {textScale} {scale} {width} '{message}'";
                    // never short (no scrollbar, nothing cut), and no taller than the sum plus the rounding slack
                    Assert.True(l.Height >= needs, $"{what}: {l.Height} < {needs}");
                    Assert.True(l.Height <= needs + CardFooterLayout.Slack + 2, $"{what}: {l.Height} vs {needs}: the footer wastes room");
                    Assert.InRange(l.ContentHeight - needs, -.01f, 1.01f);
                    // the wrap the line is measured at is the width it is drawn at: the region's width less its padding
                    Assert.Equal(width * scale - 2 * CardFooterLayout.PadUnits * scale - 2 * scale, l.Wrap, 2);
                    // the line starts under the rule and the buttons under the line
                    Assert.True(l.LineTop > 0 && l.ButtonsTop >= l.LineTop + l.LineHeight && l.LineHeight > 0 == message is not null, what);
                    OneRow(l, what);
                }
    }

    [Fact]
    public void A_longer_message_makes_the_footer_taller_at_once_not_a_frame_later()
    {
        var font = new Font();
        var one = CardFooterLayout.Build(Input(NarrowCardUnits, 1, 1.4f, "Waiting for the server"), font);
        var two = CardFooterLayout.Build(Input(NarrowCardUnits, 1, 1.4f, "Make path would change nothing here. Too big to preview."), font);
        Assert.Equal(1, one.Lines);
        Assert.True(two.Lines >= 2);
        Assert.InRange(two.Height - one.Height - (two.Lines - 1) * one.TextSize, -1, 1);
        // no message at the moment keeps one line's room, so the buttons stay where they are when one comes
        Assert.Equal(one.ButtonsTop, CardFooterLayout.Build(Input(NarrowCardUnits, 1, 1.4f, ""), font).ButtonsTop);
    }

    [Fact]
    public void A_running_job_shows_Cancel_and_its_meter_in_the_buttons_row()
    {
        var font = new Font();
        foreach (float ts in new[] { 1f, 1.4f })
        {
            var idle = CardFooterLayout.Build(Input(NarrowCardUnits, 1.5f, ts, "Waiting for the server"), font);
            var l = CardFooterLayout.Build(Input(NarrowCardUnits, 1.5f, ts, "Waiting for the server", apply: "Stop##shaper.cancel", active: true), font);
            Assert.Single(l.Buttons);
            OneRow(l, $"{ts}");
            Assert.True(l.Meter.X >= l.Fitted[0] + CardFooterLayout.ButtonGapUnits);
            Assert.True(l.Meter.Width > 200);
            Assert.True(l.Meter.X + l.Meter.Width <= NarrowCardUnits - 2 * CardFooterLayout.PadUnits);
            Assert.InRange(l.Height, idle.Height, idle.Height + (ts > 1 ? 1.5f * CardFooterLayout.ButtonTextUnits : .01f)); // the card doesn't jump when a change starts
        }
    }

    [Fact]
    public void The_body_keeps_a_sensible_least_height_whatever_the_footer_asks()
    {
        foreach (float scale in new[] { .667f, 1f, 2f })
        {
            var rooms = PanelLayout.BodyAndFooter(560 * scale, 400 * scale, 8 * scale, scale);
            Assert.True(rooms.Body >= PanelLayout.BodyFloorUnits * scale - .01f);
            // a two-line message at 140 % on a 560-unit card (less its header) still gets the whole footer it asks for, and the
            // body keeps its floor
            foreach (float ts in new[] { 1f, 1.4f })
            {
                var l = CardFooterLayout.Build(Input(NarrowCardUnits, scale, ts, "Make path would change nothing here."), new Font());
                var fit = PanelLayout.BodyAndFooter((560 - 40 - 120) * scale, l.Height, 8 * scale, scale);
                Assert.Equal(l.Height, fit.Footer, 2);
                Assert.True(fit.Body >= PanelLayout.BodyFloorUnits * scale, $"{scale} {ts}: body {fit.Body / scale} units");
            }
        }
    }

    [Fact]
    public void A_row_that_is_too_wide_takes_Esc_s_short_form_then_the_first_button_s_then_smaller_text()
    {
        var font = new Font();
        const string esc = "Fewer options · Esc##footer.esc", escShort = "Fewer · Esc##footer.esc";
        var wide = CardFooterLayout.Build(Input(900 - 48, 1, 1, null), font);
        Assert.Equal("Build the outline · Enter##footer.apply", wide.Buttons[0].Label);
        Assert.Equal(esc, wide.Buttons[1].Label);
        Assert.Equal(CardFooterLayout.ButtonTextUnits, wide.ButtonText);
        int last = 0;
        foreach (float width in Enumerable.Range(260, 500).Reverse().Select(w => (float)w))
        {
            var l = CardFooterLayout.Build(Input(width, 1, 1.4f, null), font);
            Assert.All(l.Breaks, b => Assert.False(b));                       // never a second row
            Assert.True(l.Buttons[1].Label is esc or escShort);               // Esc always says what it does
            bool shortEsc = l.Buttons[1].Label == escShort, shortApply = !l.Buttons[0].Label.Contains("Enter", StringComparison.Ordinal), small = l.ButtonText < CardFooterLayout.ButtonTextUnits * 1.4f;
            Assert.True(!shortApply || shortEsc, $"{width}");
            Assert.True(!small || shortApply, $"{width}");
            int step = small ? 3 : shortApply ? 2 : shortEsc ? 1 : 0;
            Assert.True(step >= last, $"{width}: narrower, yet wider words");
            last = step;
        }
        Assert.Equal(3, last);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ko")]
    public void Every_footer_row_stands_on_one_line_with_buttons_of_one_height_in_the_narrowest_card(string lang)
    {
        // UXB-29: Undo was a small button beside two large ones and sat higher. UXB-28: at 140 % the row wrapped.
        var font = new Font();
        string S(string key) => ShaperLocale.In(lang, key, ArgsFor(key, lang));
        var steps = Enum.GetValues<PanelBack>().Select(b => (Long: PanelEscape.Label(b), Short: PanelEscape.ShortLabel(b))).ToList();
        foreach (float ts in new[] { .8f, 1f, 1.2f, 1.4f })
            foreach (string first in Keys(@"^hand\.make\.").Append("world"))
                foreach (string step in Keys(@"^panel\.footer\.esc\."))
                {
                    string shortKey = "panel.footer.esc_short." + step["panel.footer.esc.".Length..] switch
                    {
                        "back_groups" or "groups" => "groups", "fewer_options" or "fewer" => "fewer", "put_tool_away" => "put_away", "drop_preview" => "drop", _ => "close",
                    };
                    var l = CardFooterLayout.Build(new(NarrowCardUnits, 1, false, (first == "world" ? S("panel.footer.world") : ShaperLocale.In(lang, "panel.footer.make", S(first), "Enter")) + "##a", S(first == "world" ? "panel.footer.world_short" : first) + "##a",
                        S(step) + "##b", S(shortKey) + "##b", S("panel.footer.undo") + "##c", "Ready", 1, ts), font);
                    OneRow(l, $"{lang} {ts} {first} {step}");
                    Assert.True(l.ButtonText >= Math.Min(13, CardFooterLayout.ButtonTextUnits * ts) - .001f, $"{lang} {ts} {first} {step}: {l.ButtonText}-unit words");
                    if (ts <= 1) Assert.Equal(CardFooterLayout.ButtonTextUnits * ts, l.ButtonText, 3);
                }
        // the History card's four words, and while the ring is over it
        foreach (float ts in new[] { .8f, 1f, 1.2f, 1.4f })
            foreach (bool ring in new[] { false, true })
            {
                var l = CardFooterLayout.Build(new(NarrowCardUnits, 1, false, S("panel.footer.world") + "##a", S("panel.footer.world_short") + "##a",
                    ring ? S("panel.footer.esc.close_tools") + "##b" : null, ring ? S("panel.footer.esc_short.close") + "##b" : null, S("panel.footer.undo") + "##c", "Ready", 1, ts,
                    Redo: S("panel.history.redo") + "##d"), font);
                OneRow(l, $"{lang} {ts} history");
                Assert.Equal(ring ? 4 : 3, l.Buttons.Length);
                Assert.True(l.ButtonText >= (ring ? 10 : 13) * Math.Min(1, ts) - .001f, $"{lang} {ts} history: {l.ButtonText}-unit words");
            }
        // every step has its short words, and they name it
        Assert.All(steps, s => { Assert.DoesNotContain("panel.", s.Short); Assert.Contains("Esc", s.Short); });
        Assert.True(steps.Select(s => s.Short).Distinct().Count() >= 5);
    }

    // ---------------------------------------------------------------- 2. the words fit

    /// <summary>The texts the footer and the line under the title show (messages, hover hints, what a tool does, the Enter line's
    /// reasons), with plausible values for
    /// their placeholders. Groups, so a new key in them is checked too.</summary>
    private static readonly string[] FooterTexts =
    [
        @"^panel\.messages\.", @"^panel\.enter\.", @"^panel\.feel\.hint\.", @"^panel\.feel\.why\.", @"^panel\.card\.about\.", @"^tools\.area\.how\.",
        @"^toasts\.(preview_not_ready|preview_ready_keys|plan_aim_card)$", @"^ops\.kernel\.nothing_to_change$", @"^water\.replace\.(nothing|changed_meantime)$",
        @"^props\.refusals\.nothing_to_change$", @"^site\.panel\.confirm_blocked$", @"^panel\.copy\.copying$", @"^panel\.blueprints\.place_how$",
        @"^panel\.save\.(unavailable|bad_name|no_area)$", @"^panel\.settings\.saved$", @"^panel\.water\.not_checked(_refused)?$",
        @"^errors\.canceled_nothing_changed$", @"^panel\.picker\.(pick|pick_change|air_note|water_note)$",
    ];

    /// <summary>The footer's button labels: Back to world, every Esc step, Undo, Cancel, a site's Place.</summary>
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
            "panel.feel.hint.recent" => [stone],
            "panel.picker.air_note" => [ko ? "공기 (비어 있음)" : "Air (empty)"],
            "panel.copy.copying" => ["Ctrl+V"],
            "panel.blueprints.place_how" => [ko ? "탑" : "Tower", "Enter"],
            "panel.water.not_checked" or "panel.water.not_checked_refused" => [ko ? "바쁨." : "Busy."],
            "ops.kernel.nothing_to_change" => [tool],
            "panel.messages.preview_ready" or "toasts.preview_ready_keys" => ["Enter", "Esc"],
            "panel.footer.make" => [ko ? "길 만들기" : "Make the path", "Enter"],
            _ when key.StartsWith("panel.footer.esc", StringComparison.Ordinal) => ["Esc"],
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

    [Fact]
    public void The_first_button_says_what_it_makes_in_the_shared_record_s_word()
    {
        var session = new PanelSessionTests.Session();
        using var p = Panel(session, []);
        string First() => p.FooterLayout(852, 1, 1, new Font()).Buttons[0].Label.Split("##")[0];
        Assert.True(p.OpenJob("fill"));
        Assert.True(p.Choose("fill", "fill.walls"));
        Assert.Equal("Make it · Enter", First());                            // nothing read yet: never "Make change"
        void Hold(string id, string make) => p.InHand(new HandState(null, new(HandKind.AreaTool, id, id), default, HandAim.None, null, null, 0, make, ShaperShortcuts.Display));
        Hold("walls", HandWords.Make("walls")!);
        Assert.Equal(ShaperLocale.Get("hand.make.walls") + " · Enter", First());
        Hold("drain", HandWords.Make("drain")!);                             // another tool: the button follows at once
        Assert.Equal(ShaperLocale.Get("hand.make.drain") + " · Enter", First());
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ko")]
    public void Every_footer_message_and_every_line_under_the_title_takes_at_most_two_lines_at_140_percent_in_the_narrowest_card(string lang)
    {
        var keys = Keys(FooterTexts).ToList();
        Assert.True(keys.Count > 90, $"only {keys.Count} footer texts found");
        var l = CardFooterLayout.Build(Input(NarrowCardUnits, 1, 1.4f, null), new Font());
        var over = new List<string>();
        foreach (string key in keys)
        {
            string text = ShaperLocale.In(lang, key, ArgsFor(key, lang));
            Assert.DoesNotContain("{", text);
            int lines = Font.Lines(text, l.TextSize, l.Wrap);
            if (lines > 2) over.Add($"{key} ({lines} lines): {text}");
        }
        Assert.True(over.Count == 0, $"{lang}: shorten these (the footer fits them, but more than two lines crowd the card):\n" + string.Join("\n", over));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ko")]
    public void No_footer_button_label_is_cut_at_140_percent_in_the_narrowest_card(string lang)
    {
        // a site's Place with its costs gives way to its short form rather than being cut
        string costly = ShaperLocale.In(lang, "site.panel.apply_with_cost", "Enter", lang == "ko" ? "돌 120 · 나무 64 · 쇠 12" : "120 Stone · 64 Wood · 12 Iron");
        string plain = ShaperLocale.In(lang, "site.panel.apply_site", "Enter");
        var l = CardFooterLayout.Build(Input(NarrowCardUnits, 1, 1.4f, null, apply: costly + "##footer.apply") with { ApplyShort = plain + "##footer.apply" }, new Font());
        OneRow(l, plain);
        Assert.Equal(plain + "##footer.apply", l.Buttons[0].Label);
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
        Assert.Equal("Fewer options · Esc", p.EscapeLabel());
        Assert.True(p.Choose("area", "area.curve"));
        Assert.NotEqual("Fewer options · Esc", p.EscapeLabel());

        foreach (var j in ShaperJobs.Ring.Concat(ShaperJobs.Pills))
        {
            said.Clear();
            Assert.True(p.OpenJob(j.Id), j.Id);
            p.ToggleMoreOptions();                                           // an open fold, whatever the card
            string label = p.EscapeLabel();
            if (ShaperPanel.DrawsMoreOptions(j))
            {
                Assert.Equal("Fewer options · Esc", label);
                p.Back();
                Assert.Equal("More options closed", said[^1]);
                continue;
            }
            Assert.NotEqual("Fewer options · Esc", label);
            p.Back();
            Assert.NotEqual("More options closed", said[^1]);               // the label said what Esc did
            Assert.Equal(label.Replace(" · Esc", ""), StepNamed(said[^1]));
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
        "Card closed" => "Close",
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
        Assert.Equal("Put tool away · Esc", p.EscapeLabel());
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
        var font = new Font();
        var first = p.FooterLayout(440, 1, 1, font);
        Assert.True(font.Texts > 0);
        int measured = font.Texts;
        for (int i = 0; i < 200; i++) Assert.Same(first, p.FooterLayout(440, 1, 1, font)); // warm
        Assert.Equal(measured, font.Texts);
        long[] windows = new long[3];
        for (int w = 0; w < windows.Length; w++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 500; i++) p.FooterLayout(440, 1, 1, font);
            windows[w] = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Assert.True(windows.Min() == 0, $"a steady footer allocated {string.Join(", ", windows)} bytes per 500 frames");
        Assert.Equal(measured, font.Texts);
        // a change lays it out again: another width, another text size, another message
        Assert.NotSame(first, p.FooterLayout(600, 1, 1, font));
        Assert.NotSame(p.FooterLayout(600, 1, 1, font), p.FooterLayout(600, 1, 1.4f, font));

        // a footer that got all it asks has no scrollbar and doesn't scroll with the wheel
        Assert.Equal(UiWindowFlags.NoScrollbar | UiWindowFlags.NoScrollWithMouse, PanelLayout.FixedWindow(scroll: false));
    }

    // ---------------------------------------------------------------- 6. footer-review

    /// <summary>What the shortest card (Area, History) leaves its body and footer, in units. Measured on pictures of the real panel:
    /// an admin's card has a second row of buttons above the body, and the rows above grow with the Text size.</summary>
    internal static float CardAreaUnits(bool admin, float textScale) => (admin ? 356 : 404) - 27.5f * (textScale - 1);
    private const float FillCardAreaUnits = 404; // an ordinary player's at 100 %

    /// <summary>A protection refusal as the server composes it (RequestPipeline: the nearest object with how far and which way,
    /// "and N more", then the player's or the admin's words).</summary>
    private static string Protected(string lang, bool admin, bool several, bool byKey = false)
    {
        string name = ShaperLocale.In(lang, several ? "errors.protected.chest_with_items" : "errors.protected.flame_altar", lang == "ko" ? "상자" : "Chest");
        string where = ShaperLocale.In(lang, "errors.protected.where", name, several ? 120 : 14,
            ShaperLocale.In(lang, several ? "errors.protected.dir.south_west" : "errors.protected.dir.north_east"));
        string what = several ? ShaperLocale.In(lang, "errors.protected.and_more", where, 12) : where;
        // the Delete key's, which names the tool whose card has the switch
        if (byKey) return ShaperLocale.In(lang, "errors.protected.in_the_way_admin_tool", what, $"{ShaperLocale.In(lang, "tools.fill.name")} > {ShaperLocale.In(lang, "tools.fill.variants.excavate")}");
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
            var font = new Font();
            var l = CardFooterLayout.Build(Input(NarrowCardUnits, 1, 1, text, esc: "Close · Esc##footer.esc"), font);
            var rooms = PanelLayout.CardRooms(CardAreaUnits(false, 1), l, 8, 1, false);
            Assert.True(l.FitsIn(rooms.Footer), $"{lang} several={several}: {l.Lines} lines, the footer gets {rooms.Footer} of {l.Height}: {text}");
        }
        // at 140 % the usual refusal (one object) still fits
        var one = CardFooterLayout.Build(Input(NarrowCardUnits, 1, 1.4f, Protected(lang, false, false), esc: "Close · Esc##footer.esc"), new Font());
        Assert.True(one.FitsIn(PanelLayout.CardRooms(CardAreaUnits(false, 1.4f), one, 8, 1, false).Footer), $"{lang}: {one.Lines} lines at 140 %");
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ko")]
    public void A_protection_refusal_shows_whole_without_scrolling_at_every_text_size(string lang)
    {
        // audit-ring: an admin's refusal at 140 % was longer than the footer's room, so the footer scrolled. A line too long for
        // its room is drawn smaller instead.
        foreach (float ts in new[] { 1f, 1.2f, 1.4f })
            foreach (bool compact in new[] { false, true })
                foreach (bool admin in new[] { false, true })
                    foreach (var (several, byKey) in new[] { (false, false), (true, false), (false, admin), (true, admin) })
                    {
                        string text = Protected(lang, admin, several, byKey);
                        // the shortest card; a compact card on a 720p screen at Kiln's largest Size (UiMergeTests' numbers)
                        float scale = compact ? 1.5f : 1;
                        float area = compact ? 600 - (40 + 36 + 34 + 8) * scale : CardAreaUnits(admin, ts);
                        float room = PanelLayout.FooterRoom(area, 8 * scale, scale);
                        var font = new Font();
                        CardFooterLayout Foot(string message) => CardFooterLayout.Build(Input(NarrowCardUnits, scale, ts, message, esc: "Close · Esc##footer.esc", room: room), font);
                        var l = Foot(text);
                        var rooms = PanelLayout.CardRooms(area, l, 8 * scale, scale, compact);
                        string what = $"{lang} {ts} compact={compact} admin={admin} several={several} byKey={byKey}: {l.Lines} lines at {l.TextSize}";
                        Assert.True(l.FitsIn(rooms.Footer), $"{what}, the footer gets {rooms.Footer} of {l.Height}");
                        Assert.True(rooms.Body >= PanelLayout.MessageBodyFloorUnits * scale - .01f, what);
                        // measured at the size it is drawn at, and never much smaller than the text at 100 %
                        Assert.Equal(font.TextHeight(text, l.TextSize, l.Wrap), l.LineHeight, 2);
                        Assert.True(l.TextSize >= CardFooterLayout.TextUnits * .87f * scale - .01f, what);
                        // a usual message keeps the player's text size, also under the longest Esc label
                        void Usual(CardFooterLayout usual)
                        {
                            Assert.Equal(CardFooterLayout.TextUnits * ts * scale, usual.TextSize, 3);
                            Assert.True(usual.FitsIn(PanelLayout.CardRooms(area, usual, 8 * scale, scale, compact).Footer), $"{what}: {usual.Input.Message}");
                        }
                        Usual(Foot("Make path would change nothing here."));
                        Usual(CardFooterLayout.Build(l.Input with { Message = "Ready", Esc = "Fewer options · Esc##footer.esc" }, font));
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
        Assert.EndsWith(lang == "ko" ? "키로 드세요." : "Ctrl+V takes it in hand.", text);
        foreach (float ts in new[] { 1f, 1.2f, 1.4f })
        {
            float area = CardAreaUnits(true, ts), room = PanelLayout.FooterRoom(area, 8, 1);
            var l = CardFooterLayout.Build(Input(NarrowCardUnits, 1, ts, text, esc: "Close · Esc##footer.esc", room: room), new Font());
            var rooms = PanelLayout.CardRooms(area, l, 8, 1, false);
            Assert.True(l.FitsIn(rooms.Footer), $"{lang} {ts}: {l.Lines} lines, the footer gets {rooms.Footer} of {l.Height}: {text}");
        }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ko")]
    public void Every_answer_of_the_brush_s_button_and_its_hints_show_whole(string lang)
    {
        string name = Tools.ShaperBrushItem.NameIn(lang, 8);
        // the longest a card can set: Swap material, a mix, what it changes, and every mask
        var longest = new Ops.BrushPreset("replace", 12, .45, "linear", Pattern: "9:2,12:1", From: "5", Mask: "surface,solid,air,ground");
        string set = ShaperLocale.In(lang, "ops.brush.set", name, longest.Describe(lang, m => lang == "ko" ? "거친 돌" + m : "Rough Stone " + m));
        string[] answers =
        [
            set + " " + ShaperLocale.In(lang, "ops.brush.item_given_hold", name),
            set + " " + ShaperLocale.In(lang, "ops.brush.hold_to_shape", name),
            set + " " + ShaperLocale.In(lang, "ops.brush.bag_full", name),
            ShaperLocale.In(lang, "ops.brush.all_in_bag"), ShaperLocale.In(lang, "ops.brush.already_set_up", name),
            ShaperLocale.In(lang, "ops.brush.still_on_its_way"),
            ShaperLocale.In(lang, "panel.ground.brush_item_hint"), ShaperLocale.In(lang, "panel.ground.brush_set_up_hint"),
            ShaperLocale.In(lang, "panel.ground.brush_set_up_short_hint", name),
        ];
        var over = new List<string>();
        foreach (float ts in new[] { 1f, 1.2f, 1.4f })
            foreach (string text in answers)
            {
                Assert.DoesNotContain("{", text);
                float area = CardAreaUnits(true, ts), room = PanelLayout.FooterRoom(area, 8, 1);
                var l = CardFooterLayout.Build(Input(NarrowCardUnits, 1, ts, text, esc: "Close · Esc##footer.esc", room: room), new Font());
                var rooms = PanelLayout.CardRooms(area, l, 8, 1, false);
                if (!l.FitsIn(rooms.Footer)) over.Add($"{ts}: {l.Lines} lines, {rooms.Footer} of {l.Height}: {text}");
            }
        Assert.True(over.Count == 0, lang + ":\n" + string.Join("\n", over));
    }

    [Fact]
    public void A_footer_that_cannot_get_all_it_asks_scrolls_rather_than_cutting_its_words()
    {
        // a card the player shrank (here: no smaller text either): more than the body's floor leaves the footer
        var font = new Font();
        var l = CardFooterLayout.Build(Input(NarrowCardUnits, 1, 1.4f, Protected("en", true, true)), font);
        const float shrunk = 260;
        var rooms = PanelLayout.BodyAndFooter(shrunk, l.Height, 8, 1);
        Assert.True(rooms.Body >= PanelLayout.BodyFloorUnits - .01f);
        Assert.False(l.FitsIn(rooms.Footer));
        // a usual footer gets all it asks
        var usual = CardFooterLayout.Build(Input(NarrowCardUnits, 1, 1.4f, "Make path would change nothing here."), font);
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
                    var l = CardFooterLayout.Build(Input(NarrowCardUnits, scale, 1.4f, message, room: PanelLayout.FooterRoom(area, gap, scale)), new Font());
                    foreach (float content in new[] { float.PositiveInfinity, 700 * scale, 90 * scale })
                    {
                        var rooms = PanelLayout.CardRooms(area, l, gap, scale, compact, content);
                        Assert.Equal(area, rooms.Body + gap + rooms.Footer, 2);
                        Assert.True(l.FitsIn(rooms.Footer));
                    }
                }
    }

    [Fact]
    public void The_card_gives_a_long_message_room_from_the_body_and_a_usual_one_takes_none()
    {
        foreach (bool compact in new[] { false, true })
        {
            var font = new Font();
            float floor = compact ? PanelLayout.CompactBodyFloorUnits : PanelLayout.BodyFloorUnits;
            var usual = CardFooterLayout.Build(Input(NarrowCardUnits, 1, 1.4f, "Ready"), font);
            var rooms = PanelLayout.CardRooms(FillCardAreaUnits, usual, 8, 1, compact);
            Assert.Equal(usual.Height, rooms.Footer);
            Assert.Equal(FillCardAreaUnits - 8 - usual.Height, rooms.Body);
            Assert.True(rooms.Body >= floor);
            // more than the usual floor leaves: the body gives way, but a control still shows
            var tall = CardFooterLayout.Build(Input(NarrowCardUnits, 1, 1.4f, string.Concat(Enumerable.Repeat(Protected("en", true, true) + " ", 8))), font);
            rooms = PanelLayout.CardRooms(FillCardAreaUnits, tall, 8, 1, compact);
            Assert.Equal(PanelLayout.MessageBodyFloorUnits, rooms.Body);
            Assert.Equal(FillCardAreaUnits - 8, rooms.Body + rooms.Footer);
            Assert.Equal(PanelLayout.FooterRoom(FillCardAreaUnits, 8, 1), rooms.Footer);   // the most a footer can get
        }
        // a card as tall as its content: a short body leaves a long message more
        var longer = CardFooterLayout.Build(Input(NarrowCardUnits, 1, 1.4f, string.Concat(Enumerable.Repeat(Protected("en", true, true) + " ", 8))), new Font());
        Assert.Equal(60, PanelLayout.CardRooms(FillCardAreaUnits, longer, 8, 1, false, content: 60).Body);
        // Settings has no footer
        Assert.Equal(FillCardAreaUnits - 16, PanelLayout.CardRooms(FillCardAreaUnits, null, 8, 1, false).Body);
    }

    [Fact]
    public void More_options_stand_in_the_place_of_a_tool_s_rows_until_a_tool_is_picked()
    {
        var session = new PanelSessionTests.Session();
        using var p = Panel(session, []);
        Assert.True(p.OpenJob("fill"));
        foreach (string next in new[] { "fill.walls", "fill.walls", "fill.path" })   // another tool, and the same one again
        {
            p.ToggleMoreOptions();
            Assert.True(p.MoreOptionsOpen);
            p.PickTile(ShaperJobs.ById("fill")!.Variants.First(v => v.Id == next));
            Assert.False(p.MoreOptionsOpen);
        }
        p.ToggleMoreOptions();
        Assert.True(p.OpenJob("shapes"));
        Assert.False(p.MoreOptionsOpen);
    }

    [Fact]
    public void An_option_that_goes_with_the_next_change_is_named_on_every_card_it_applies_to()
    {
        var session = new PanelSessionTests.Session();
        using var p = Panel(session, []);
        JobVariant Tool(string id) => ShaperJobs.Ring.SelectMany(j => j.Variants).First(v => v.Id == id);
        Assert.Equal(0, p.OptionsOn(Tool("fill.set")).Count);
        p.SetTemporaryOnce(true);
        p.SetIncludeProtected(true);
        typeof(ShaperPanel).GetField("maskCategory", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(p, "Ground");
        foreach (string id in new[] { "fill.set", "shapes.sphere", "ground.add", "copy.move" })
            Assert.Equal("Protected too · Temporary · Ground only", p.OptionsOn(Tool(id)).All);
        Assert.Equal(["Protected too · Temporary +1", "Protected too +2"], p.OptionsOn(Tool("fill.set")).Shorter);  // where there is less room
        Assert.Equal("Protected too · Temporary", p.OptionsOn(Tool("fill.clearcube")).All);                         // it knows no masks
        session.Grant = session.Grant with { Admin = false };
        Assert.Equal("Temporary · Ground only", p.OptionsOn(Tool("fill.set")).All);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ko")]
    public void Every_switch_of_More_options_has_its_words_on_one_line(string lang)
    {
        // Kiln's switch takes no second line and cuts what is over the edge: the text beside its knob, at the largest Text size
        foreach (string key in new[] { "mask_surface", "mask_solid", "mask_air", "temporary_once", "include_protected" })
        {
            string words = ShaperLocale.In(lang, "panel.options." + key);
            float wide = new Font().ButtonText(words, CardBody.Text * 1.4f);
            Assert.True(wide <= NarrowCardUnits - 2 * CardFooterLayout.PadUnits - 52, $"{lang} {words}: {wide}");
        }
    }

    [Fact]
    public void A_body_has_a_scroll_bar_only_when_it_is_too_tall_without_one()
    {
        var body = new BodyScroll();
        body.Drawn(330, 336);
        Assert.False(body.Bar);            // with the bar beside it one more line would make it 354, and it would stay
        body.Drawn(340, 336);
        Assert.True(body.Bar);
        for (int i = 0; i < 3; i++) { body.Drawn(364, 336); Assert.True(body.Bar); }
        body.Drawn(350, 336);              // a row went: measured again without the bar
        Assert.False(body.Bar);
        body.Drawn(332, 336);
        Assert.False(body.Bar);
    }

    [Fact]
    public void The_footer_is_laid_out_again_when_the_Text_size_or_Kiln_s_look_changes()
    {
        var session = new PanelSessionTests.Session();
        var said = new List<string>();
        using var p = Panel(session, said);
        Assert.True(p.OpenJob("fill"));
        var font = new Font();
        var first = p.FooterLayout(440, 1, 1, font, tokens: 1);
        Assert.Same(first, p.FooterLayout(440, 1, 1, font, tokens: 1));
        var bigger = p.FooterLayout(440, 1, 1.4f, font, tokens: 1);
        Assert.NotSame(first, bigger);
        Assert.True(bigger.Height > first.Height);
        // another look or theme: its words may be wider
        Assert.NotSame(bigger, p.FooterLayout(440, 1, 1.4f, font, tokens: 2));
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

    /// <summary>An area tool that misses a material says so in its footer, not only in the grey button's tip: a controller points at
    /// nothing. Without an area the card's Area row says what to do.</summary>
    [Fact]
    public void The_footer_names_the_material_an_area_tool_still_needs() => ModeToolPickingTests.Run(r =>
    {
        var font = new Font();
        string? Line() => r.Panel.FooterLayout(440, 1, 1, font).Input.Message;
        Assert.True(r.Panel.Choose("fill", "fill.replace"));
        Assert.Equal("", Line());
        r.Client.OnSelection(new(1, new(Selections.SelectionShape.Cuboid, new(4, 4, 0, 8, 4, 8), 1, []), new(4, 4, 0), new(11, 7, 7), 256));
        r.Panel.Tick();
        Assert.Equal(ShaperLocale.Get("panel.enter.pick_from"), Line());
        r.Panel.SetFromMaterial(12);
        r.Panel.Tick();
        Assert.Equal("", Line());
    });
}
