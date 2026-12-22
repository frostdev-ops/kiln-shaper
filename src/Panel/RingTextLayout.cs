using KilnShaper.Client;

namespace KilnShaper.Panel;

/// <summary>One line of the ring's text: its words, its bounds in ring units (top left, y down, from the ring's centre) and
/// its size in units. Drawing puts the words at the bounds' top left (or its middle for centred text).</summary>
internal readonly record struct RingLine(string Text, ShaperRect Bounds, float Size);

/// <summary>Whether a rectangle in ring units lies inside a wedge of the ring, clear of its edges.</summary>
internal static class ArcRoom
{
    /// <summary>True when <paramref name="r"/> is inside <paramref name="arc"/> (a wedge under 180°) and at least
    /// <paramref name="inset"/> units from its inner and outer circles and its two straight edges. The wedge and the outer
    /// disc are convex, so the corners decide them; the inner circle needs the rectangle's nearest point to the centre.</summary>
    public static bool Holds(PaletteArc arc, ShaperRect r, float inset)
    {
        if (!(r.Width >= 0 && r.Height >= 0) || !float.IsFinite(r.X) || !float.IsFinite(r.Y)) return false;
        float inner = arc.Inner + inset, outer = arc.Outer - inset;
        if (outer <= inner) return false;
        float nx = Math.Clamp(0, r.X, r.Right), ny = Math.Clamp(0, r.Y, r.Bottom);
        if (nx * nx + ny * ny < inner * inner) return false;
        float a0 = arc.Start * MathF.PI / 180, a1 = arc.End * MathF.PI / 180;
        float c0 = MathF.Cos(a0), s0 = MathF.Sin(a0), c1 = MathF.Cos(a1), s1 = MathF.Sin(a1);
        return Corner(r.X, r.Y) && Corner(r.Right, r.Y) && Corner(r.X, r.Bottom) && Corner(r.Right, r.Bottom);

        bool Corner(float x, float y) => x * x + y * y <= outer * outer
            // distance past the start edge and before the end edge (screen angles grow clockwise)
            && c0 * y - s0 * x >= inset && x * s1 - y * c1 >= inset;
    }
}

/// <summary>Fitting words into the ring's room by measured width: wrapping, and cutting with "…". A line may break at a
/// space (dropped) or after a middle dot "·" (kept on the first line): Korean joins a name's words with one, "채우기·바꾸기".</summary>
internal static class RingWords
{
    public const string Ellipsis = "…";
    /// <summary>How much wider than its room a text may measure and still count as fitting: a box made as wide as its own words
    /// comes out a hair narrower after a division and a multiplication (UXB-28: words cut though there was room).</summary>
    public const float Slack = .5f;
    private const char Joiner = '·';

    /// <summary><paramref name="text"/>, or its start and "…" when wider than <paramref name="width"/> units at
    /// <paramref name="size"/>; "…" alone when not even one letter fits.</summary>
    public static string Shorten(string text, float size, float width, Func<string, float, (float Width, float Height)> measure) =>
        Shorten(text, size, width, measure, static (m, t, s) => m(t, s).Width);

    /// <summary>The same, measuring a text's width with <paramref name="measure"/>(<paramref name="state"/>, text, size): a
    /// static function and its state, so a caller drawing every frame makes no closure. Allocates only when the text is cut.</summary>
    public static string Shorten<T>(string text, float size, float width, T state, Func<T, string, float, float> measure)
    {
        if (measure(state, text, size) <= width + Slack) return text;
        int lo = 0, hi = text.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (measure(state, text[..mid].TrimEnd() + Ellipsis, size) <= width) lo = mid; else hi = mid - 1;
        }
        if (lo > 0 && char.IsHighSurrogate(text[lo - 1])) lo--; // never half a character
        return lo == 0 ? Ellipsis : text[..lo].TrimEnd() + Ellipsis;
    }

    // The pieces a line may break between: the words (a space before each but the first) and, inside a word, the parts
    // after each middle dot (nothing before them: "채우기·" + "바꾸기").
    private static List<(string Text, bool Spaced)> Pieces(string text)
    {
        var pieces = new List<(string, bool)>();
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            int start = 0;
            bool spaced = true;
            for (int i = word.IndexOf(Joiner, 1); i > 0 && i < word.Length - 1; i = word.IndexOf(Joiner, start + 1))
            {
                pieces.Add((word[start..(i + 1)], spaced));
                (start, spaced) = (i + 1, false);
            }
            pieces.Add((word[start..], spaced));
        }
        return pieces;
    }

    private static string Join(List<(string Text, bool Spaced)> pieces, int from, int to, bool leading = false)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = from; i < to; i++)
        {
            if ((i > from || leading) && pieces[i].Spaced) sb.Append(' ');
            sb.Append(pieces[i].Text);
        }
        return sb.ToString();
    }

    /// <summary>The split of <paramref name="text"/> into two lines at a space or after a "·" that makes the wider line
    /// narrowest; null for a single word.</summary>
    public static string[]? TwoLines(string text, float size, Func<string, float, (float Width, float Height)> measure)
    {
        var pieces = Pieces(text);
        string[]? best = null;
        float bestWidth = float.MaxValue;
        for (int k = 1; k < pieces.Count; k++)
        {
            string a = Join(pieces, 0, k), b = Join(pieces, k, pieces.Count);
            float w = Math.Max(measure(a, size).Width, measure(b, size).Width);
            if (w < bestWidth) (best, bestWidth) = ([a, b], w);
        }
        return best;
    }

    /// <summary>Words wrapped into lines no wider than <paramref name="widths"/>[line] (one width per line); the words that
    /// do not fit go on the last line, cut with "…". <paramref name="complete"/>: every word fits whole.</summary>
    public static List<string> Wrap(string text, float size, IReadOnlyList<float> widths,
        Func<string, float, (float Width, float Height)> measure, out bool complete)
    {
        var lines = new List<string>();
        var pieces = Pieces(text);
        complete = true;
        int w = 0;
        for (int line = 0; line < widths.Count && w < pieces.Count; line++)
        {
            float room = widths[line];
            string current = pieces[w++].Text;
            while (w < pieces.Count)
            {
                string longer = current + Join(pieces, w, w + 1, leading: true);
                if (measure(longer, size).Width > room) break;
                (current, w) = (longer, w + 1);
            }
            if (line == widths.Count - 1 && w < pieces.Count)
            {
                current += Join(pieces, w, pieces.Count, leading: true);
                w = pieces.Count;
            }
            if (measure(current, size).Width > room + Slack) { complete = false; current = Shorten(current, size, room, measure); }
            lines.Add(current);
        }
        if (w < pieces.Count) complete = false;
        return lines;
    }
}

/// <summary>A ring slice's label: its icon's square and its name's lines and number key, in ring units for the slice at
/// rest (the panel moves it out with the slice's pop). <see cref="Shortened"/>: the name was cut (the centre shows it whole
/// when the slice is pointed at).</summary>
internal sealed record SectorLabel(ShaperRect Icon, IReadOnlyList<RingLine> Title, RingLine? Key, bool Shortened);

/// <summary>The centre card's lines in ring units from the ring's centre: the kind caption, the tool's name (one or two
/// lines), its description (up to four lines), and the number key's cap or the padlock.</summary>
internal sealed record CentreLayout(RingLine? Caption, IReadOnlyList<RingLine> Title, IReadOnlyList<RingLine> Description,
    ShaperRect? KeyCap, RingLine? Key, ShaperRect? Lock, bool Shortened);

/// <summary>The tool ring's text, laid out in ring units for the player's Text size (<see cref="ShaperTextScale"/>). The
/// ring's own size comes from the screen (<see cref="ShaperUiLayout"/>), so the words grow inside fixed slices: an icon
/// gives up room first, a name takes a second line, a group tile's tool count goes, and only then is a name cut with "…"
/// (the centre shows it whole on hover). Pure: drawing, the host tests and the picture
/// exporter use the same answers. <paramref name="measure"/> everywhere: a text's width and height in units at a size in units.</summary>
internal static class RingTextLayout
{
    /// <summary>Sizes at Text size 100 %, in units: the slice's name and number, the centre's caption, name, description and
    /// key, and the slice's icon (largest and smallest).</summary>
    public const float SectorTitle = 20, SectorKey = 13, CentreCaption = 12, CentreTitle = 22, CentreText = 15, CentreKey = 15,
        SectorIcon = 40, SectorIconLeast = 26;
    /// <summary>The slice's clearance from its edges, dividers and rims; the centre disc's (from the inner rim).</summary>
    public const float SectorInset = 6, CentreInset = 8;
    /// <summary>The centre disc's radius: the slices' inner rim (drawn at InnerRadius − 6).</summary>
    public const float CentreRadius = PaletteGeometry.InnerRadius - 6;

    /// <summary>The size in units of a slice's name at a Text size: the longest ("FILL &amp; REPLACE") all but fills its slice at
    /// 100 %, so past that the names grow by two fifths of the step.</summary>
    public static float SectorTitleAt(float textScale) => SectorTitle * Grown(textScale, .4f);

    /// <summary>The size in units of the name in the centre at a Text size. The disc is the screen's, so past 100 % the name grows
    /// by a quarter of the step: a name of two words stays on one line, and the words around it keep their room ("Remove
    /// objects" at 140 % took two lines, and its group's name was gone).</summary>
    public static float CentreTitleAt(float textScale) => CentreTitle * Grown(textScale, .25f);

    /// <summary>A Text size as a factor of which only <paramref name="share"/> counts past 100 %.</summary>
    internal static float Grown(float textScale, float share) => textScale <= 1 ? textScale : 1 + (textScale - 1) * share;

    /// <summary>A text line's height: the face's line (1.2 em), or more when the font measures taller.</summary>
    internal static float LineHeight(string text, float size, Func<string, float, (float Width, float Height)> measure) =>
        Math.Max(size * 1.2f, measure(text, size).Height);

    /// <summary>Slice <paramref name="sector"/>'s label: <paramref name="title"/> (drawn in capitals: pass it so) and
    /// <paramref name="key"/> (its number key, empty for none). <paramref name="twoLines"/>: a name of two or more words goes
    /// on two lines even where one would fit (MARK AREA, set like COPY &amp; PASTE).</summary>
    public static SectorLabel Sector(int sector, string title, string key, float textScale,
        Func<string, float, (float Width, float Height)> measure, bool twoLines = false)
    {
        float ts = ShaperTextScale.Of(textScale), titleSize = SectorTitleAt(ts), keySize = SectorKey * ts;
        float axis = PaletteGeometry.SectorDegrees(sector);
        var arc = new PaletteArc(axis, 360f / PaletteGeometry.Sectors, PaletteGeometry.InnerRadius, PaletteGeometry.OuterRadius);
        var options = new List<string[]> { new[] { title } };
        if (RingWords.TwoLines(title, titleSize, measure) is { } two)
        {
            if (twoLines) options.Insert(0, two);
            else options.Add(two);
        }
        foreach (float icon in new[] { SectorIcon, 34f, 28f, SectorIconLeast })
            foreach (var lines in options)
                if (TryLabel(arc, axis, icon, lines, titleSize, key, keySize, 1, measure, false) is { } fit) return fit;
        // Cut the name: the widest lines that still fit, on two lines when it has words to split.
        var last = options[^1];
        float lo = 0, hi = last.Max(l => measure(l, titleSize).Width);
        SectorLabel? best = null;
        for (int i = 0; i < 16; i++)
        {
            float mid = (lo + hi) / 2;
            var cut = Cut(title, last.Length, titleSize, mid, measure);
            if (TryLabel(arc, axis, SectorIconLeast, cut, titleSize, key, keySize, 1, measure, true) is { } fit) { best = fit; lo = mid; }
            else hi = mid;
        }
        if (best is not null) return best;
        // Never reached at Kiln's Text sizes: shrink everything until it fits rather than leave the slice.
        var shortest = Cut(title, last.Length, titleSize, titleSize, measure);
        for (float scale = .95f; scale > .05f; scale -= .05f)
            if (TryLabel(arc, axis, SectorIconLeast, shortest, titleSize, key, keySize, scale, measure, true) is { } fit) return fit;
        return new(new(0, 0, 0, 0), [], null, true);
    }

    private static string[] Cut(string text, int lines, float size, float width, Func<string, float, (float Width, float Height)> measure) =>
        RingWords.Wrap(text, size, Enumerable.Repeat(width, lines).ToArray(), measure, out _).ToArray();

    // The icon, a gap, the name's lines and the key, stacked and centred on the slice's axis at the first radius that fits
    // (the middle of the slice, then a little out or in). The icon is checked at its hover size too, so growing on hover
    // never touches the name or the slice's edge.
    private static SectorLabel? TryLabel(PaletteArc arc, float axis, float icon, IReadOnlyList<string> lines, float titleSize,
        string key, float keySize, float scale, Func<string, float, (float Width, float Height)> measure, bool shortened)
    {
        float hover = icon * (RingLook.HoverIconScale - 1) / 2;
        float gap = (6 + hover) * scale, ic = icon * scale, ts = titleSize * scale, ks = keySize * scale;
        var widths = lines.Select(l => measure(l, ts).Width).ToArray();
        var heights = lines.Select(l => LineHeight(l, ts, measure)).ToArray();
        float keyW = key.Length > 0 ? measure(key, ks).Width : 0, keyH = key.Length > 0 ? LineHeight(key, ks, measure) : 0;
        float lineGap = scale, total = ic + gap + heights.Sum() + lineGap * lines.Count + keyH;
        float mid = (arc.Inner + arc.Outer) / 2;
        foreach (float offset in Offsets)
        {
            var (cx, cy) = PaletteGeometry.Point(mid + offset, axis);
            float y = cy - total / 2;
            var iconBox = new ShaperRect(cx - ic / 2, y, ic, ic);
            var grown = new ShaperRect(cx - ic / 2 - hover * scale, y - hover * scale, ic + 2 * hover * scale, ic + 2 * hover * scale);
            if (!ArcRoom.Holds(arc, grown, SectorInset)) continue;
            y += ic + gap;
            var title = new RingLine[lines.Count];
            bool ok = true;
            for (int i = 0; i < lines.Count && ok; i++)
            {
                title[i] = new(lines[i], new(cx - widths[i] / 2, y, widths[i], heights[i]), ts);
                ok = ArcRoom.Holds(arc, title[i].Bounds, SectorInset);
                y += heights[i] + lineGap;
            }
            if (!ok) continue;
            RingLine? keyLine = null;
            if (key.Length > 0)
            {
                keyLine = new(key, new(cx - keyW / 2, y, keyW, keyH), ks);
                if (!ArcRoom.Holds(arc, keyLine.Value.Bounds, SectorInset)) continue;
            }
            return new(iconBox, title, keyLine, shortened);
        }
        return null;
    }

    private static readonly float[] Offsets = [0, 6, -6, 12, -12, 18, -18, 24, -24, 30, -30];

    /// <summary>The centre card: <paramref name="caption"/> (drawn in capitals: pass it so), <paramref name="title"/>,
    /// <paramref name="description"/> (a locked tool's reason, when <paramref name="locked"/>), and under them the number key's
    /// cap (<paramref name="key"/>, empty for none) or the padlock.
    /// <paramref name="shortCaption"/>: a shorter caption saying the same (a group's tools: "AREA" for "GROUND · AREA"), shown
    /// only where the caption itself doesn't fit the disc.
    /// The description reads whole (HadToRegister, 1.6.1 and 1.7.0), in <see cref="CentreFewLines"/> lines where it can: the
    /// key's cap gives way for that. A longer one takes up to <see cref="CentreLines"/> lines, and the caption gives way last.
    /// Only a text too long for the disc even then is cut with "…".</summary>
    public static CentreLayout Centre(string caption, string title, string description, string key, bool locked,
        float textScale, Func<string, float, (float Width, float Height)> measure, string? shortCaption = null)
    {
        float ts = ShaperTextScale.Of(textScale);
        var titles = new List<string[]> { new[] { title } };
        if (RingWords.TwoLines(title, CentreTitleAt(ts), measure) is { } two) titles.Add(two);
        var captions = caption.Length > 0 && shortCaption is { Length: > 0 } && shortCaption != caption ? new[] { caption, shortCaption } : [caption];
        foreach (int most in new[] { CentreFewLines, CentreLines })
        {
            // Whole words first: the name on one line, then two; the description in as few lines as it needs (with the short
            // caption where the caption is what doesn't fit).
            foreach (var shownCaption in captions)
                foreach (var t in titles)
                    for (int lines = 1; lines <= most; lines++)
                        if (TryCentre(shownCaption, t, description, lines, key, locked, ts, 1, measure, cut: false) is { } fit) return fit;
            // The description still whole: the key's cap gives way, and for a long one the caption as well.
            if (description.Trim().Length > 0)
                foreach (var shownCaption in most == CentreLines && caption.Length > 0 ? captions.Append("") : captions)
                    foreach (var t in titles)
                        for (int lines = 1; lines <= most; lines++)
                            if (TryCentre(shownCaption, t, description, lines, "", locked, ts, 1, measure, cut: false) is { } fit)
                                return shownCaption.Length < caption.Length ? fit with { Shortened = true } : fit;
        }
        // Then the most description lines that fit, cut with "…", then no description, then the short caption, then no
        // caption. The name and the caption are never cut (the name is where a slice's or tile's cut name shows whole); only a
        // name too long for the disc on two lines shrinks the centre.
        for (float scale = 1; scale > .05f; scale -= .05f)
            foreach (var shownCaption in caption.Length > 0 ? captions.Append("") : [""])
                for (int lines = CentreLines; lines >= 0; lines--)
                    foreach (var t in titles)
                        if (TryCentre(shownCaption, t, description, lines, key, locked, ts, scale, measure, cut: true) is { } fit)
                            return shownCaption.Length < caption.Length ? fit with { Shortened = true } : fit;
        return new(null, [], [], null, null, null, true);
    }

    /// <summary>The most lines the centre's description takes, and the most it should: a tool's own line stays under that at
    /// every Text size.</summary>
    public const int CentreLines = 4, CentreFewLines = 2;

    /// <summary>The block centred first, then slid down or up a little: the top row (the caption) is often the widest and the
    /// bottom one (the key cap) the narrowest, so the middle is not always where the words fit.</summary>
    private static CentreLayout? TryCentre(string caption, string[] title, string description, int lines, string key, bool locked,
        float ts, float scale, Func<string, float, (float Width, float Height)> measure, bool cut)
    {
        foreach (float shift in CentreShifts)
            if (TryCentre(caption, title, description, lines, key, locked, ts, scale, measure, cut, shift * scale) is { } fit) return fit;
        return null;
    }

    private static readonly float[] CentreShifts = [0, 4, 8, 12, 16, 20, 24, -4, -8, -12];

    private static CentreLayout? TryCentre(string caption, string[] title, string description, int lines, string key, bool locked,
        float ts, float scale, Func<string, float, (float Width, float Height)> measure, bool cut, float shift)
    {
        float r = CentreRadius - CentreInset;
        float cs = CentreCaption * ts * scale, tsz = CentreTitleAt(ts) * scale, ds = CentreText * ts * scale, ks = CentreKey * ts * scale;
        float grow = ShaperTextScale.Grow(ts) * scale;
        float ch = caption.Length > 0 ? LineHeight(caption, cs, measure) : 0;
        float th = LineHeight(title[0], tsz, measure), dh = ds * 1.15f;
        bool hasDescription = description.Trim().Length > 0;
        if (!hasDescription) lines = 0;
        else if (lines == 0 && !cut) return null;
        float capH = key.Length > 0 && !locked ? 26 * grow : 0, lockH = locked ? 20 * scale : 0, foot = Math.Max(capH, lockH);
        float gapCaption = ch > 0 ? 4 * scale : 0, gapTitle = lines > 0 ? 6 * scale : 0, gapFoot = foot > 0 ? 7 * scale : 0;
        float total = ch + gapCaption + th * title.Length + gapTitle + dh * lines + gapFoot + foot;
        float y = -total / 2 + shift;
        if (y < -r || y + total > r) return null;
        // The room across the disc for a row from top to bottom: the chord at its edge farther from the middle.
        float Room(float top, float bottom)
        {
            float far = Math.Max(Math.Abs(top), Math.Abs(bottom));
            return far >= r ? 0 : 2 * MathF.Sqrt(r * r - far * far);
        }
        bool shortened = hasDescription && lines == 0;
        // The caption and the name are never cut, and the key's cap or the padlock goes under the words: those rows are
        // checked first (cheap), and the description is wrapped only when they all fit.
        RingLine? Whole(string text, float size, float height)
        {
            float w = measure(text, size).Width;
            if (w > Room(y, y + height)) return null;
            var line = new RingLine(text, new(-w / 2, y, w, height), size);
            y += height;
            return line;
        }
        RingLine? captionLine = null;
        if (ch > 0)
        {
            if (Whole(caption, cs, ch) is not { } shown) return null;
            captionLine = shown;
            y += gapCaption;
        }
        var titleLines = new RingLine[title.Length];
        for (int i = 0; i < title.Length; i++)
            if (Whole(title[i], tsz, th) is { } shown) titleLines[i] = shown;
            else return null;
        y += gapTitle;
        float descriptionTop = y;
        y += dh * lines + gapFoot;
        ShaperRect? capBox = null, lockBox = null;
        RingLine? keyLine = null;
        if (capH > 0)
        {
            float kw = measure(key, ks).Width, half = ShaperPanel.RingCentreKeyHalfWidth(kw, scale);
            if (2 * half > Room(y, y + capH)) return null;
            capBox = new(-half, y, 2 * half, capH);
            float kh = LineHeight(key, ks, measure);
            keyLine = new(key, new(-kw / 2, y + (capH - kh) / 2, kw, kh), ks);
        }
        else if (lockH > 0)
        {
            float lw = 16 * scale;
            if (lw > Room(y, y + lockH)) return null;
            lockBox = new(-lw / 2, y, lw, lockH);
        }
        var widths = new float[lines];
        for (int i = 0; i < lines; i++) widths[i] = Room(descriptionTop + i * dh, descriptionTop + (i + 1) * dh);
        bool complete = true;
        var words = lines > 0 ? RingWords.Wrap(description, ds, widths, measure, out complete) : [];
        if (!complete) shortened = true;
        if (!cut && shortened) return null;
        // Lines a pitch apart; each line's box a hair shorter than the pitch, so neighbours never touch.
        var descriptionLines = new RingLine[words.Count];
        float top = descriptionTop;
        for (int i = 0; i < words.Count; i++, top += dh)
        {
            float w = measure(words[i], ds).Width;
            descriptionLines[i] = new(words[i], new(-w / 2, top, w, dh * .98f), ds);
        }
        return new(captionLine, titleLines, descriptionLines, capBox, keyLine, lockBox, shortened);
    }
}
