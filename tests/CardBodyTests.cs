using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>The tool cards' rows at the narrow card's width: one row each at 100 %, nothing cut and nothing over the edge at 140 %.</summary>
public sealed class CardBodyTests
{
    /// <summary>What a row has in the narrow card: its content less the body's padding.</summary>
    internal const float Room = CardFooterTests.NarrowCardUnits - 2 * CardFooterLayout.PadUnits;

    private static float Wide(string text, float size) => RingTextFont.Width(text, size);

    [Theory]
    [InlineData("Height", 1f), InlineData("Strength", 1f), InlineData("높이", 1f), InlineData("세기", 1f), InlineData("Thickness", 1f)]
    public void A_number_stands_in_one_row_with_its_label_and_its_metres(string label, float text)
    {
        var row = NumberRowLayout.Build(Room, Wide(label, CardBody.Text * text), NumberRowLayout.Metres, text);
        Assert.False(row.LabelAbove);
        Assert.True(row.SliderWidth >= NumberRowLayout.LeastSlider);
        Assert.Equal(row.Less + NumberRowLayout.Stepper + CardBody.Gap, row.Slider);
        Assert.Equal(row.Slider + row.SliderWidth + CardBody.Gap, row.More);
        Assert.True(row.More + NumberRowLayout.Stepper + CardBody.Gap + NumberRowLayout.Metres <= Room + .01f);
    }

    [Fact]
    public void The_sliders_under_each_other_start_and_end_together()
    {
        var a = NumberRowLayout.Build(Room, Wide("Size", CardBody.Text), NumberRowLayout.Metres, 1);
        var b = NumberRowLayout.Build(Room, Wide("Strength", CardBody.Text), NumberRowLayout.Metres, 1);
        Assert.Equal((a.Slider, a.SliderWidth), (b.Slider, b.SliderWidth));
    }

    [Theory, InlineData("Strength"), InlineData("A label that takes nearly the whole row"), InlineData("두께")]
    public void At_a_bigger_text_size_the_slider_keeps_its_room(string label)
    {
        var row = NumberRowLayout.Build(Room, Wide(label, CardBody.Text * 1.4f), Wide("128.5 m", CardBody.SmallText * 1.4f), 1.4f);
        Assert.True(row.SliderWidth >= NumberRowLayout.LeastSlider, $"{label}: {row.SliderWidth}");
        Assert.True(row.LabelAbove || row.Less >= Wide(label, CardBody.Text * 1.4f));
        Assert.True(row.More + NumberRowLayout.Stepper <= Room);
    }

    private static ButtonRowLayout Buttons(string? label, float text, params string[] words) =>
        ButtonRowLayout.Build([.. words.Select(w => Wide(w, CardBody.ButtonText * text))], Room, label is null ? 0 : Wide(label, CardBody.Text * text), text);

    [Theory]
    [InlineData(1f, null, "Turn left", "Turn right", "Mirror", "Upside down")]
    [InlineData(1f, "Edge", "Firm", "Fading", "Soft")]
    [InlineData(1f, "It replaces", "What it touches", "Its whole box", "Nothing")]
    [InlineData(1.4f, "Edge", "Firm", "Fading", "Soft")]
    [InlineData(1f, null, "왼쪽으로", "오른쪽으로", "좌우 뒤집기", "위아래 뒤집기")]
    public void Small_buttons_stand_in_one_row(float text, string? label, params string[] words)
    {
        var row = Buttons(label, text, words);
        Assert.Equal(1, row.Lines);
        Assert.True(row.Words >= ButtonRowLayout.LeastWords);
        Assert.True(row.X[^1] + row.Width[^1] <= Room + .01f);
        for (int i = 1; i < words.Length; i++) Assert.True(row.X[i] >= row.X[i - 1] + row.Width[i - 1]);
    }

    [Theory]
    [InlineData("en", 1f)]
    [InlineData("en", 1.2f)]
    [InlineData("en", 1.4f)]
    [InlineData("ko", 1f)]
    [InlineData("ko", 1.2f)]
    [InlineData("ko", 1.4f)]
    public void The_brush_s_button_leaves_room_for_More_options_and_how_many_are_on(string language, float text)
    {
        string more = ShaperLocale.In(language, "panel.options.more");
        for (int n = 0; n <= KilnShaper.Tools.ShaperBrushItem.Count; n++) // 0: no brush in the hand, the button gets one
            foreach (int on in new[] { 0, 6 })
            {
                string set = n == 0 ? ShaperLocale.In(language, "panel.ground.brush_item")
                    : ShaperLocale.In(language, "panel.ground.brush_set_up", KilnShaper.Tools.ShaperBrushItem.NameIn(language, n));
                float count = on == 0 ? 0 : Wide(ShaperLocale.In(language, "panel.options.on_count", on), CardBody.Text * text);
                bool brief = ShaperPanel.BrushButtonIsBrief(Wide(set, CardBody.ButtonText * text), Wide(more, CardBody.ButtonText * text), count, Room);
                if (text == 1) Assert.False(brief, set); // the whole label shows at the usual text size
                if (brief) set = ShaperLocale.In(language, n == 0 ? "panel.ground.brush_item_short" : "panel.ground.brush_set_up_short");
                var row = Buttons(null, text, set, more);
                Assert.Equal((1, 1f), (row.Lines, row.Words)); // one row, the words at their full size
                float end = row.X[^1] + row.Width[^1] + (on == 0 ? 0 : 2 * CardBody.Gap + count);
                Assert.True(end <= Room + .01f, $"{language} {text} {set}, {on} on: ends at {end} of {Room}");
            }
    }

    [Theory]
    [InlineData("en", 1f)]
    [InlineData("en", 1.4f)]
    [InlineData("ko", 1f)]
    [InlineData("ko", 1.4f)]
    public void The_button_that_gets_a_brush_stands_beside_More_options(string language, float text)
    {
        var row = Buttons(null, text, ShaperLocale.In(language, "panel.ground.brush_item"), ShaperLocale.In(language, "panel.options.more"));
        Assert.Equal(1, row.Lines);
        Assert.True(row.X[^1] + row.Width[^1] <= Room + .01f);
    }

    [Fact]
    public void Buttons_that_can_t_share_a_row_go_to_the_next_line_at_their_full_size()
    {
        var row = Buttons("It replaces", 1.4f, "What it touches", "Its whole box", "Everything in between", "Nothing");
        Assert.True(row.LabelAbove);
        Assert.True(row.Lines > 1);
        Assert.Equal(1, row.Words);
        for (int i = 0; i < row.X.Length; i++) Assert.True(row.X[i] + row.Width[i] <= Room + .01f);
    }

    [Fact]
    public void The_material_s_name_comes_before_the_ones_used_last()
    {
        float all = Wide("All", CardBody.ButtonText) + CardBody.ButtonPad;
        var brief = MaterialRowLayout.Build(Room, MaterialRowLayout.Slot, Wide("Dirt", CardBody.Text), Wide("Dirt", CardBody.Text), 5, all);
        Assert.Equal(3, brief.Recents);
        Assert.True(brief.Recent + 3 * MaterialRowLayout.SmallSlot + 2 * MaterialRowLayout.SmallGap <= brief.All);
        const string name = "Dark Decorated Fell Thunderbrute Hide Wall";
        var lengthy = MaterialRowLayout.Build(Room, MaterialRowLayout.Slot, Wide(name, CardBody.Text * 1.4f), Wide("Thunderbrute", CardBody.Text * 1.4f), 5, all * 1.4f);
        Assert.True(lengthy.Recents < 3);
        Assert.True(lengthy.NameWidth >= Wide("Thunderbrute", CardBody.Text * 1.4f));
        Assert.True(lengthy.Name + lengthy.NameWidth <= lengthy.All);
    }

    [Theory, InlineData(1f), InlineData(1.4f)]
    public void Both_rows_of_a_swap_have_the_same_button_and_a_caption_s_key_gives_way_to_it(float text)
    {
        float all = Wide("All", CardBody.ButtonText * text) + CardBody.ButtonPad, more = Wide("More materials", CardBody.ButtonText * text) + CardBody.ButtonPad;
        float change = Wide("Change", CardBody.Caption * text), keyed = Wide("Change (Middle button)", CardBody.Caption * text), into = Wide("Into", CardBody.Caption * text);
        float name = Wide("Ancient Land Stone", CardBody.Text * text), word = Wide("Ancient", CardBody.Text * text);
        var next = MaterialRowLayout.Fit(Room, MaterialRowLayout.SwapSlot, name, word, keyed, change, 0, all, more, 1);
        var other = MaterialRowLayout.Fit(Room, MaterialRowLayout.SwapSlot, name, word, into, into, 0, all, more, 1);
        Assert.True(next.Longer); Assert.True(other.Longer);
        Assert.True(next.Row.NameWidth >= (next.Keyless ? change : keyed));
        // beside the ones used last the short word says enough
        Assert.False(MaterialRowLayout.Fit(Room, MaterialRowLayout.Slot, 40, 40, 0, 0, 3, all, more, 1).Longer);
        // and where nothing fits, the short word and the key stay
        var tight = MaterialRowLayout.Fit(MaterialRowLayout.SwapSlot + 2 * MaterialRowLayout.Gap + all + keyed, MaterialRowLayout.SwapSlot, keyed, keyed, keyed, change, 0, all, more, 1);
        Assert.Equal((false, false), (tight.Longer, tight.Keyless));
    }
}
