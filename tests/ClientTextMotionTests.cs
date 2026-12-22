using KilnShaper.Client;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>audit-client: the words of the mode badge and of the toast under it (<see cref="UiTextBox"/>).</summary>
public sealed class ClientTextMotionTests
{
    [Fact]
    public void A_toast_after_a_pause_shows_only_its_own_words_at_their_full_width_from_the_first_frame()
    {
        var box = new UiTextBox();
        Assert.Equal([new UiTextLayer("Undone", 1)], box.Sample("Undone", 60, 1_000, out float wide));
        Assert.Equal(60, wide); // the first one too: it doesn't grow from nothing
        Assert.Equal([new UiTextLayer("Undone", 1)], box.Sample("Undone", 60, 1_016, out _));

        // minutes later the next one: "Undone" is not still fading out behind it
        Assert.Equal([new UiTextLayer("Shaper mode off", 1)], box.Sample("Shaper mode off", 140, 90_000, out wide));
        Assert.Equal(140, wide);
    }

    [Fact]
    public void A_change_on_screen_still_crossfades_and_the_box_follows()
    {
        var box = new UiTextBox();
        box.Sample("Raise", 40, 1_000, out _);
        var layers = box.Sample("Fill & replace", 120, 1_016, out float wide);
        Assert.Equal("Raise", Assert.Single(layers).Text);
        Assert.Equal(40, wide);
        layers = box.Sample("Fill & replace", 120, 1_050, out wide);
        Assert.Equal(2, layers.Count);
        Assert.InRange(wide, 41, 119);
        layers = box.Sample("Fill & replace", 120, 1_016 + ShaperUiMotion.TextMs, out wide);
        Assert.Equal("Fill & replace", Assert.Single(layers).Text);
        Assert.Equal(120, wide);
    }
}
