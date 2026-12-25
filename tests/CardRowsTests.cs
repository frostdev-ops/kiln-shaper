using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>The rows of the Blueprints, Props, Settings and world tools cards save height by putting a label, its
/// choices or its number on one row, and never cut a word for it.</summary>
public sealed class CardRowsTests
{
    private sealed class Font : ICardMeasure
    {
        public float Width(string words, float size, bool button) => RingTextFont.Width(words, size);
    }
    private static readonly Font Letters = new();
    /// <summary>The room in a card 488 units wide, without its scroll bar.</summary>
    private const float Narrow = 488 - 68;

    /// <summary>1.13.0: an invisible piece's two sizes are on one row, so they take the place of the note under the pictures.</summary>
    [Theory]
    [InlineData(1f)]
    [InlineData(1.4f)]
    public void Two_steppers_share_one_row_of_the_Props_card(float text)
    {
        float room = ShaperJobs.ById("props")!.Width - 68;
        foreach (var (first, second) in new[] { ("Width", "Height"), ("Width", "Length"), ("너비", "높이"), ("너비", "길이") })
        {
            CardRowRules.StepperRow a = CardRowRules.Stepper(Letters, first, "32 m", text), b = CardRowRules.Stepper(Letters, second, "32 m", text);
            Assert.True(a.Width + CardRowRules.GapUnits + b.Width <= room, $"text {text}: {first} and {second} take {a.Width + b.Width} of {room}");
            Assert.Equal(CardRowRules.RowHeight(text), a.Step);
            Assert.True(a.Value >= RingTextFont.Width("32 m", CardRowRules.LabelUnits * text));
            Assert.Equal(a.Label + 2 * a.Step + 2 * CardRowRules.GapUnits + a.Value, a.Width);
        }
    }

    [Fact]
    public void Three_choices_and_their_label_share_one_row_at_100_percent()
    {
        var row = CardRowRules.Choices(Letters, "Snap", ["Grid", "Surface", "Free"], Narrow, 1);
        Assert.False(row.LabelOver);
        Assert.DoesNotContain(true, row.Breaks.Skip(1));
        Assert.True(row.Label + row.Widths.Sum() + 2 * CardRowRules.GapUnits <= Narrow);
    }

    [Fact]
    public void What_does_not_fit_one_row_gives_the_label_its_own_line_then_wraps_and_no_button_gets_too_narrow_for_its_words()
    {
        string[] choices = ["Marked area", "Everywhere here", "Only the ones I aim at"];
        foreach (float text in new[] { 1f, 1.25f, 1.4f })
        {
            var row = CardRowRules.Choices(Letters, "What to change", choices, Narrow, text);
            Assert.True(row.LabelOver); Assert.Equal(0, row.Label);
            float x = 0;
            for (int i = 0; i < choices.Length; i++)
            {
                if (i == 0 || row.Breaks[i]) x = 0; else x += CardRowRules.GapUnits;
                x += row.Widths[i];
                Assert.True(x <= Narrow + .01f, $"text {text}: {choices[i]} ends at {x}");
                Assert.True(row.Widths[i] >= RingTextFont.Width(choices[i], CardRowRules.ButtonTextUnits * text) + CardRowRules.ButtonPadUnits, $"text {text}: {choices[i]} is cut");
            }
        }
    }

    [Fact]
    public void A_label_stays_beside_choices_that_wrap_anyway_unless_it_costs_a_line()
    {
        string[] choices = ["The item's own rarity", "Common", "Uncommon", "Rare", "Epic", "Legendary"];
        static int Lines(CardRowRules.ChoiceRow row) => 1 + row.Breaks.Count(b => b) + (row.LabelOver ? 1 : 0);
        int kept = 0, over = 0;
        foreach (float text in new[] { 1f, 1.25f, 1.4f })
            for (float room = Narrow; room <= 700; room += 5)
            {
                var plain = CardRowRules.Choices(Letters, "Rarest loot", choices, room, text);
                var row = CardRowRules.Choices(Letters, "Rarest loot", choices, room, text, labelBeside: true);
                Assert.True(Lines(row) <= Lines(plain), $"text {text}, room {room}");
                if (!plain.LabelOver) continue;
                if (row.LabelOver) { over++; continue; }
                kept++;
                Assert.Equal(Lines(plain) - 1, Lines(row));
                float x = row.Label;
                for (int i = 0; i < choices.Length; i++)
                {
                    x = i == 0 ? x + row.Widths[i] : row.Breaks[i] ? row.Widths[i] : x + CardRowRules.GapUnits + row.Widths[i];
                    Assert.True(x <= room + .01f, $"text {text}, room {room}: {choices[i]} ends at {x}");
                    Assert.Equal(CardRowRules.ButtonWidth(Letters, choices[i], text), row.Widths[i]);
                }
            }
        Assert.True(kept > 0 && over > 0);
    }

    [Fact]
    public void Rows_under_each_other_line_up_but_not_where_that_would_cost_a_row()
    {
        Assert.Equal(120, CardRowRules.Choices(Letters, "Snap", ["Grid", "Free"], Narrow, 1, column: 120).Label);
        // 120 units of label would push the last choice down; its own width doesn't
        string[] wide = ["Marked area", "Your copy", "Everywhere"];
        float own = MathF.Ceiling(RingTextFont.Width("Take", CardRowRules.LabelUnits)) + CardRowRules.LabelGapUnits;
        float all = wide.Sum(w => CardRowRules.ButtonWidth(Letters, w, 1)) + 2 * CardRowRules.GapUnits;
        var row = CardRowRules.Choices(Letters, "Take", wide, own + all, 1, column: 120);
        Assert.False(row.LabelOver); Assert.Equal(own, row.Label);
    }

    [Fact]
    public void A_number_has_its_label_its_signs_and_its_slider_on_one_row_and_the_slider_never_leaves_the_card()
    {
        foreach (float text in new[] { 1f, 1.4f })
            foreach (string label in new[] { "Reach", "How strong the rake is", "The distance between two of them along the line" })
            {
                var row = CardRowRules.Number(Letters, label, Narrow, text);
                float end = row.More + row.Step;
                Assert.True(end <= Narrow + .01f, $"{label} at {text}: + ends at {end}");
                Assert.True(row.SliderWidth >= CardRowRules.SliderLeast * text - .01f, $"{label} at {text}: the slider is {row.SliderWidth} wide");
                Assert.True(row.Less >= (row.LabelOver ? 0 : RingTextFont.Width(label, CardRowRules.LabelUnits * text)));
            }
        Assert.False(CardRowRules.Number(Letters, "Reach", Narrow, 1).LabelOver);
        Assert.True(CardRowRules.Number(Letters, "The distance between two of them along the line", Narrow, 1.4f).LabelOver);
    }

    [Fact]
    public void A_label_shows_no_id()
    {
        Assert.Equal("Save", CardRows.Shown("Save##blueprint.save"));
        Assert.Equal("Save", CardRows.Shown("Save"));
        Assert.Equal(CardRowRules.ButtonWidth(Letters, "Save", 1), CardRowRules.ButtonWidth(Letters, "Save##blueprint.save", 1));
    }

    /// <summary>Kiln's own tabs run past the end of a narrow window at 140 percent: the picker's last tab, Water, was out of sight.</summary>
    [Fact]
    public void The_picker_s_tabs_go_on_a_second_line_rather_than_out_of_the_picker()
    {
        var root = Path.Combine(TuningTests.FindRoot(), "src");
        Assert.DoesNotContain(Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories), f => File.ReadAllText(f).Contains(".TabStrip("));
        const float picker = 426; // 476 without its edges
        foreach (string language in new[] { "en", "ko" })
            foreach (float text in new[] { 1f, 1.4f })
            {
                string[] tabs = [.. new[] { "tabs.recent", "tabs.all", "tabs.blocks", "tabs.ground", "water" }.Select(t => ShaperLocale.In(language, "panel.picker." + t))];
                var row = CardRowRules.Choices(Letters, "", tabs, picker, text);
                float x = 0;
                for (int i = 0; i < tabs.Length; i++)
                {
                    x = i == 0 || row.Breaks[i] ? 0 : x + CardRowRules.GapUnits;
                    x += row.Widths[i];
                    Assert.True(x <= picker, $"{language} {text}: {tabs[i]} ends at {x}");
                }
            }
    }

    [Fact]
    public void No_line_can_end_with_the_mark_that_opens_a_name()
    {
        Assert.Equal("Tick “Include protected objects” in “More options” (it stays on).", DrawnWords.Of("Tick \"Include protected objects\" in \"More options\" (it stays on)."));
        Assert.Equal("“도구 조절”을 열고 (“예”)", DrawnWords.Of("\"도구 조절\"을 열고 (\"예\")"));
        const string quoted = "A \"name\".", plain = "No marks here.";
        Assert.Same(DrawnWords.Of(quoted), DrawnWords.Of(quoted)); // drawn every frame: made once
        Assert.Same(plain, DrawnWords.Of(plain));
    }
}
