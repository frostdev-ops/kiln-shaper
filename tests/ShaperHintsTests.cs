using KilnShaper.Client;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>panel-fix: the shared hint row (wand, Shaper mode, brushes): which row shows, and that it is small and sits
/// between the held item's name and the hotbar, with the status apart from the hint words.</summary>
public sealed class ShaperHintsTests
{
    private static float Measure(string text, float size) => text.Length * size * .5f;

    private static readonly ShaperHintRow Wand = new([ShaperHint.Left("Corner 1"), ShaperHint.Right("Corner 2"), ShaperHint.Press("Tab", "Tools")],
        "Nothing selected", ShaperHints.WandPriority);

    [Fact] public void The_highest_priority_row_shows_and_the_newest_wins_a_tie()
    {
        var board = new ShaperHintBoard();
        Assert.Null(board.Top);
        board.Show("wand", Wand);
        var brush = new ShaperHintRow([ShaperHint.Left("Shape")], Priority: ShaperHints.ItemPriority);
        board.Show("brush", brush);
        Assert.Same(brush, board.Top);
        var mode = new ShaperHintRow([ShaperHint.Left("Corner 1")], Priority: ShaperHints.ModePriority);
        board.Show("mode", mode);
        Assert.Same(mode, board.Top);
        Assert.True(board.Hide("mode"));
        Assert.False(board.Hide("mode"));
        Assert.Same(brush, board.Top);
        var other = new ShaperHintRow([ShaperHint.Left("Other")], Priority: ShaperHints.ItemPriority);
        board.Show("other", other);
        Assert.Same(other, board.Top);                          // same priority: the newest
        board.Show("brush", brush);
        Assert.Same(brush, board.Top);                          // shown again: newest again
        board.Clear();
        Assert.Null(board.Top);
    }

    [Theory]
    [InlineData(1920, 1080, 1f)]
    [InlineData(2560, 1440, 1.3333f)]
    [InlineData(3840, 1600, 1.4815f)]
    public void The_row_sits_between_the_item_name_and_the_hotbar_and_stays_small(float width, float height, float u)
    {
        var parts = ShaperHintBoard.Lay(Wand, width, height, u, Measure);
        Assert.NotEmpty(parts);
        float above = height - ShaperHintBoard.ItemNameBottom * u, below = height - ShaperHintBoard.HotbarTop * u;
        foreach (var p in parts)
        {
            Assert.True(p.Y0 >= above, $"{p.Piece} reaches up to the item name ({p.Y0} < {above})");
            Assert.True(p.Y1 <= below, $"{p.Piece} reaches down to the hotbar ({p.Y1} > {below})");
            Assert.True(p.Size <= ShaperHintBoard.LabelSize * u + .01f, $"{p.Piece} text is not small");
        }
        // far from the crosshair, and no wider than half the screen
        Assert.All(parts, p => Assert.True(p.Y0 > height * .75f));
        Assert.True(parts.Max(p => p.X1) - parts.Min(p => p.X0) < width / 2);
        // centred
        Assert.Equal(width / 2, (parts.Max(p => p.X1) + parts.Min(p => p.X0)) / 2, 1);
    }

    [Fact] public void Hints_are_short_words_beside_glyphs_and_the_status_is_its_own_chip()
    {
        var parts = ShaperHintBoard.Lay(Wand, 1920, 1080, 1, Measure);
        var labels = parts.Where(p => p.Piece == HintPiece.Label).Select(p => p.Text).ToArray();
        Assert.Equal(["Corner 1", "Corner 2", "Tools"], labels);
        Assert.Equal(2, parts.Count(p => p.Piece == HintPiece.Mouse));
        Assert.Equal(["TAB"], parts.Where(p => p.Piece == HintPiece.Key).Select(p => p.Text));
        var status = Assert.Single(parts, p => p.Piece == HintPiece.Status);
        Assert.Equal("Nothing selected", status.Text);
        Assert.DoesNotContain(labels, l => l.Contains("selected", StringComparison.Ordinal));
        // the status chip sits apart from the hints' backing
        var backing = Assert.Single(parts, p => p.Piece == HintPiece.Backing);
        var chip = Assert.Single(parts, p => p.Piece == HintPiece.StatusBacking);
        Assert.True(chip.X0 > backing.X1);
        // every glyph and word lies on the backing
        Assert.All(parts.Where(p => p.Piece is HintPiece.Label or HintPiece.Mouse or HintPiece.Key),
            p => Assert.True(p.X0 >= backing.X0 && p.X1 <= backing.X1 && p.Y0 >= backing.Y0 && p.Y1 <= backing.Y1));
    }

    [Fact] public void A_wheel_hint_with_a_modifier_shows_its_key_cap_and_the_wheel()
    {
        var parts = ShaperHintBoard.Lay(new([ShaperHint.Wheel("Size", "Shift")]), 1920, 1080, 1, Measure);
        Assert.Equal("SHIFT", Assert.Single(parts, p => p.Piece == HintPiece.Key).Text);
        Assert.Equal(ShaperHintInput.Wheel, Assert.Single(parts, p => p.Piece == HintPiece.Mouse).Input);
        Assert.DoesNotContain(parts, p => p.Piece is HintPiece.Status or HintPiece.StatusBacking);
    }

    [Fact] public void An_empty_row_or_a_bad_scale_draws_nothing()
    {
        Assert.Empty(ShaperHintBoard.Lay(new([]), 1920, 1080, 1, Measure));
        Assert.Empty(ShaperHintBoard.Lay(Wand, 1920, 1080, 0, Measure));
        Assert.Empty(ShaperHintBoard.Lay(Wand, 1920, 1080, float.NaN, Measure));
        Assert.Single(ShaperHintBoard.Lay(new([], "6 × 4 × 10"), 1920, 1080, 1, Measure), p => p.Piece == HintPiece.Status);
    }
}
