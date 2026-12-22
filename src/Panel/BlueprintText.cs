using Kiln;

namespace KilnShaper.Panel;

/// <summary>A text of the Blueprints card fitted into its box: whole, on as many lines as the box holds, in smaller letters
/// (down to the smallest size given) before a word is broken or anything is left out. Only a player's own very long name or a
/// box with no room at all still cuts it with "…" (<see cref="Cut"/>): the pointer's tip shows it whole.</summary>
/// <param name="Size">The size the lines are drawn at, in UI units.</param>
internal sealed record BlueprintText(IReadOnlyList<string> Lines, float Size, bool Cut)
{
    /// <summary>A line of Kiln's face: 1.2 em (<c>UiKit.LineHeight</c>).</summary>
    internal const float LineEm = 1.2f;

    /// <param name="size">The size wanted and, <paramref name="smallest"/>, the smallest allowed, in UI units.</param>
    /// <param name="width">The box, with <paramref name="height"/>, in pixels.</param>
    /// <param name="most">The most lines it may take, however high the box is.</param>
    /// <param name="unit">Pixels per UI unit.</param>
    /// <param name="measure">A text's size in pixels at a size in UI units.</param>
    public static BlueprintText Fit(string text, float size, float smallest, float width, float height, int most, float unit,
        SidePanelLayout.Measure measure)
    {
        width = Math.Max(1, width); smallest = Math.Min(smallest, size);
        for (float s = size; ; s = Math.Max(smallest, s * .94f))
        {
            bool last = s <= smallest;
            if (!last && !WordsFit(text, s, width, measure)) continue; // smaller letters before a broken word
            var lines = SidePanelLayout.Wrap(text, s, width, measure);
            float fits = (height + .5f) / Math.Max(.001f, s * LineEm * unit);
            int room = fits >= most ? Math.Max(1, most) : Math.Max(1, (int)fits);
            if (lines.Count <= room) return new(lines, s, false);
            if (!last) continue;
            string end = lines[room - 1];
            while (end.Length > 0 && measure(end + "…", s).Width > width)
                end = end[..^(end.Length > 1 && char.IsLowSurrogate(end[^1]) ? 2 : 1)];
            return new([.. lines.Take(room - 1), end + "…"], s, true);
        }
    }

    private static bool WordsFit(string text, float size, float width, SidePanelLayout.Measure measure)
    {
        foreach (string word in text.Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries))
            if (measure(word, size).Width > width) return false;
        return true;
    }
}

/// <summary><see cref="BlueprintText.Fit"/> in a style, with the caller's font and scale.</summary>
internal delegate BlueprintText BlueprintFitter(string text, GameTextStyle style, float size, float smallest, float width, float height, int most);

/// <summary>The card's fitted texts, kept while they are drawn: a text is measured when it, its box or the font changes, never
/// again every frame. Render thread.</summary>
internal sealed class BlueprintTexts
{
    private readonly record struct Box(string Text, GameTextStyle Style, float Size, float Smallest, float Width, float Height, int Most, float Unit);
    private readonly Dictionary<Box, BlueprintText> kept = [];
    private UiKit? kit;
    private uint revision;
    private float probe;

    public BlueprintTexts() => Fit = Kept;

    /// <summary>A text fitted with the kit of this draw (one delegate, not one a frame).</summary>
    public BlueprintFitter Fit { get; }

    /// <summary>Once per draw: forgets everything when the player's text settings or Kiln's font changed.</summary>
    public void Begin(UiKit k)
    {
        kit = k;
        float now = k.Measure("Blueprint", GameTextStyle.UiControl, 15).Width;
        if (now == probe && k.Tokens.Revision == revision && kept.Count + fields.Count < 256) return;
        kept.Clear(); fields.Clear(); probe = now; revision = k.Tokens.Revision;
    }

    // a text field's hint and a drop-down's choice are drawn by Kiln at its own Text size, whatever Shaper's says
    private readonly record struct Field(string Text, GameTextStyle Style, float Around, float Room, float Unit);
    private readonly Dictionary<Field, (float Width, string Text)> fields = [];

    /// <summary>The box for an empty text field: Kiln draws the hint past a box that is too narrow for it. <paramref name="around"/>:
    /// the pixels in the box beside the hint. Answers the box's width, at most <paramref name="room"/>, and the hint that fits it.</summary>
    public (float Width, string Text) FieldFor(string hint, float around, float room, GameTextStyle style = GameTextStyle.UiPlaceholder)
    {
        var field = new Field(hint, style, around, room, kit!.Scale);
        if (fields.TryGetValue(field, out var known)) return known;
        var k = kit;
        float words = k.Measure(hint, style).Width;
        return fields[field] = words + around <= room ? (words + around, hint) : (room, k.Fit(hint, style, 0, Math.Max(1, room - around)));
    }

    /// <summary>The box for a drop-down that shows any of <paramref name="choices"/> whole, at most <paramref name="room"/> wide.</summary>
    public float ChoiceFor(string[] choices, float room)
    {
        float width = 0, around = kit!.U(26 + 47 * Math.Max(1, Client.ShaperTextScale.KilnOf(kit))); // the padding, and the arrow's square
        foreach (string choice in choices) width = Math.Max(width, FieldFor(choice, around, room, GameTextStyle.UiBody).Width);
        return width;
    }

    private BlueprintText Kept(string text, GameTextStyle style, float size, float smallest, float width, float height, int most)
    {
        var box = new Box(text, style, size, smallest, Steady(width), Steady(height), most, kit!.Scale);
        return kept.TryGetValue(box, out var t) ? t : Make(kit, box);
    }

    /// <summary>A box's side to the nearest eighth of a pixel: worked out from where the card is scrolled to, it differs in its
    /// last digits from one position to the next, and the text would be measured again.</summary>
    internal static float Steady(float pixels) => MathF.Round(pixels * 8) / 8;

    private BlueprintText Make(UiKit k, Box b) =>
        kept[b] = BlueprintText.Fit(b.Text, b.Size, b.Smallest, b.Width, b.Height, b.Most, b.Unit, (t, size) => k.Measure(t, b.Style, size));

    /// <summary>Draws a fitted text's lines from (x, y) down, <paramref name="step"/> pixels apart (0: its own line height).</summary>
    public static void Draw(UiKit k, BlueprintText t, float x, float y, GameTextStyle style, UiToken? ink = null, float step = 0)
    {
        if (step <= 0) step = k.LineHeight(style, t.Size);
        for (int i = 0; i < t.Lines.Count; i++) k.Text(x, y + i * step, t.Lines[i], style, t.Size, ink);
    }
}
