namespace KilnShaper.Panel;

/// <summary>The sizes of a tool card's body, in UI units at Text size 100 %. Its rows are smaller than Kiln's own controls and than the
/// footer's buttons, so that a tool's settings fit on the card without scrolling.</summary>
internal static class CardBody
{
    /// <summary>Labels, sentences, a slider's value, a switch's words.</summary>
    public const float Text = 15;
    /// <summary>What stands beside a value and only repeats it (metres).</summary>
    public const float SmallText = 14;
    /// <summary>A section's name.</summary>
    public const float Caption = 12;
    /// <summary>A body button's words, its height, the stone above and under them, and what it needs beside them.</summary>
    public const float ButtonText = 14, ButtonHeight = 27, ButtonEdge = 12, ButtonPad = 24;
    /// <summary>Between two rows, and between two things in a row.</summary>
    public const float RowGap = 6, Gap = 6;
    /// <summary>How much closer the rows are in a body that would scroll.</summary>
    public const float TightRows = 3;
    /// <summary>A number's row. Kiln's slider is a little taller (43): its empty edge reaches into the space between the rows.</summary>
    public const float NumberHeight = 36, SliderHeight = 43;
    /// <summary>The column the rows' labels share, so that the sliders under each other start and end together: the widest ("Cells across")
    /// and a gap.</summary>
    public const float LabelColumn = 88;

    /// <summary>A body button's height at a text size (1: 100 %).</summary>
    public static float ButtonAt(float text) => Math.Max(ButtonHeight, ButtonText * text + ButtonEdge);
}

/// <summary>Whether a body has its scroll bar. The bar takes room beside the rows, and narrower rows can need one line more: so it comes only
/// for a body that is too tall without it, and one that changed is measured without it again.</summary>
internal struct BodyScroll
{
    private float with;
    public bool Bar { get; private set; }

    /// <summary>A frame was drawn: its content was this tall (with the bar or without, as <see cref="Bar"/> said), of at most this.</summary>
    public void Drawn(float content, float room)
    {
        bool changed = Bar && with > 0 && Math.Abs(content - with) > .5f;
        with = Bar && !changed ? content : 0;
        Bar = !changed && content > room + .5f;
    }
}

/// <summary>Where the parts of a number's row go, in UI units from its left edge: "Height  −  ▬▬▬  7  +  3.5 m". The value is the
/// slider's own (it stands at the slider's right end, and a click on it takes a typed number). Only when the words leave the slider
/// too little does the label take a line of its own above the row.</summary>
internal readonly record struct NumberRowLayout(bool LabelAbove, float Less, float Slider, float SliderWidth, float More, float End)
{
    public const float Stepper = 32;
    /// <summary>The least a slider works with: its value, Kiln's padding round it and a track two knobs long.</summary>
    public const float LeastSlider = 132;
    /// <summary>The room for the metres at the right end at 100 %: a row without any keeps it empty, in line with the others.</summary>
    public const float Metres = 52;

    /// <param name="width">The row's width.</param>
    /// <param name="label">The label's words.</param>
    /// <param name="metres">What stands at the right end at its widest, or the empty column.</param>
    public static NumberRowLayout Build(float width, float label, float metres, float text)
    {
        width = Math.Max(1, width);
        float steppers = 2 * (Stepper + CardBody.Gap), right = metres > 0 ? metres + CardBody.Gap : 0;
        float column = Math.Max(CardBody.LabelColumn * Math.Max(1, text), label + CardBody.Gap);
        float slider = width - column - steppers - right;
        bool above = slider < LeastSlider;
        if (above) { column = 0; slider = width - steppers - right; }
        slider = Math.Max(1, slider);
        float at = column + Stepper + CardBody.Gap;
        return new(above, column, at, slider, at + slider + CardBody.Gap, width);
    }
}

/// <summary>A row of small buttons in UI units: choices, or things to do. They stand in one row, after their label where there is room;
/// else the label goes above, then the words get a little smaller, and only then a button goes to the next line.</summary>
internal sealed class ButtonRowLayout
{
    /// <summary>The smallest the words get before the row breaks, as a share of their size.</summary>
    public const float LeastWords = .8f;

    public bool LabelAbove { get; private init; }
    /// <summary>The words' share of their size (1: as they are).</summary>
    public float Words { get; private init; } = 1;
    public float[] X { get; private init; } = [];
    public float[] Width { get; private init; } = [];
    public int[] Line { get; private init; } = [];
    public int Lines { get; private init; } = 1;

    /// <param name="words">Each button's words in UI units at their full size.</param>
    /// <param name="label">The label's width; 0: none.</param>
    /// <param name="text">The text size (1: 100 %).</param>
    public static ButtonRowLayout Build(ReadOnlySpan<float> words, float width, float label, float text)
    {
        float sum = 0, frame = words.Length * CardBody.ButtonPad + Math.Max(0, words.Length - 1) * CardBody.Gap;
        foreach (float w in words) sum += w;
        float column = label > 0 ? Math.Max(CardBody.LabelColumn * Math.Max(1, text), label + CardBody.Gap) : 0;
        // a label only a little wider than its column: the buttons follow it at once
        if (label > 0 && sum + frame > width - column) column = label + CardBody.Gap;
        bool above = label > 0 && sum + frame > width - column;
        float start = above ? 0 : column, room = Math.Max(1, width - start), share = 1;
        if (sum + frame > room && sum > 0) share = Math.Min(1, (room - frame) / sum);
        bool breaks = share < LeastWords;
        if (breaks) share = 1;
        var x = new float[words.Length];
        var wide = new float[words.Length];
        var line = new int[words.Length];
        float at = start;
        int row = 0;
        for (int i = 0; i < words.Length; i++)
        {
            wide[i] = Math.Min(words[i] * share + CardBody.ButtonPad, room);
            if (breaks && at > start && at + wide[i] > width) { row++; at = start; }
            x[i] = at;
            line[i] = row;
            at += wide[i] + CardBody.Gap;
        }
        return new() { LabelAbove = above, Words = share, X = x, Width = wide, Line = line, Lines = row + 1 };
    }
}

/// <summary>The material's row in UI units: its picture, its name beside it, the materials used last, and the button that opens them
/// all at the right end. The name comes first: with a long name fewer of the last ones show.</summary>
internal readonly record struct MaterialRowLayout(float Name, float NameWidth, float Recent, int Recents, float All)
{
    public const float Slot = 60, SwapSlot = 44, SmallSlot = 38, SmallGap = 8, Gap = 10;
    public const int MostRecent = 3;

    /// <param name="name">The name's words in one line.</param>
    /// <param name="word">Its longest word: the name wraps between words, never inside one.</param>
    /// <param name="recents">How many used last there are to show.</param>
    /// <param name="all">The button's width.</param>
    /// <param name="lines">How many lines of the name fit beside the picture.</param>
    public static MaterialRowLayout Build(float width, float slot, float name, float word, int recents, float all, int lines = 2)
    {
        float at = slot + Gap, end = Math.Max(at + 1, width - all - Gap);
        int shown = Math.Clamp(recents, 0, MostRecent);
        // wrapped words leave some room empty: a tenth more than their share
        float needs = Math.Max(word, name <= 0 ? 0 : lines <= 1 ? name : Math.Min(name, name / lines * 1.25f));
        while (shown > 0 && end - at - Small(shown) < needs) shown--;
        float room = Math.Max(1, end - at - Small(shown));
        float used = Math.Min(room, name + 2);
        return new(at, room, at + (name <= room ? used : room) + Gap, shown, width - all);
    }

    /// <summary>The row with the button that says the most: "All" says what it is only beside the ones used last, so without them it
    /// reads "More materials" where that fits. The key in a caption ("Change (Middle button)") gives way to it, because the hint row
    /// names that key too and so the two rows of a swap have the same button.</summary>
    /// <param name="caption">The width of the caption over the name; 0 for none.</param>
    /// <param name="plain">The same without its key.</param>
    /// <returns>The row, whether its button has the longer words, and whether the caption goes without its key.</returns>
    public static (MaterialRowLayout Row, bool Longer, bool Keyless) Fit(float width, float slot, float name, float word, float caption, float plain,
        int recents, float all, float more, int lines)
    {
        float wide = Math.Max(caption, name);
        var row = Build(width, slot, wide, Math.Max(caption, word), recents, all, lines);
        if (row.Recents > 0) return (row, false, false);
        var longer = Build(width, slot, wide, Math.Max(caption, word), 0, more, lines);
        if (longer.NameWidth >= Math.Min(wide, row.NameWidth)) return (longer, true, false);
        wide = Math.Max(plain, name);
        longer = Build(width, slot, wide, Math.Max(plain, word), 0, more, lines);
        return plain < caption && longer.NameWidth >= Math.Min(wide, row.NameWidth) ? (longer, true, true) : (row, false, false);
    }

    private static float Small(int count) => count == 0 ? 0 : Gap + count * SmallSlot + (count - 1) * SmallGap;
}
