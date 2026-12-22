using KilnShaper.Client;

namespace KilnShaper.Panel;

/// <summary>What a tool tile shows, chosen once for its settled wedge (<see cref="ToolArcContent.Words"/>): the icon's size,
/// the name's lines, whether the line under it (a group's tool count) keeps its room, and every row measured at full size. Placing it in a wedge
/// (<see cref="ToolArcContent.Layout(PaletteArc, ToolArcWords)"/>) measures nothing, so the ring can place its tiles every
/// frame; a tile still unfolding shows these words scaled down to its room.</summary>
internal sealed class ToolArcWords
{
    internal ToolArcWords(float icon, string[] name, string caption, bool showsCaption, bool shortened, float textScale, string ready,
        bool showsReady, Func<string, float, (float Width, float Height)> measure)
    {
        (Icon, Name, Caption, ShowsCaption, Shortened, TextScale, Ready, ShowsReady) = (icon, name, caption, showsCaption, shortened, textScale, ready, showsReady);
        float rs = ToolArcContent.ReadySizeAt(textScale), ns = ToolArcContent.NameSizeAt(textScale), cs = ToolArcContent.CaptionText * textScale;
        (ReadyWidth, ReadyHeight) = (measure(ready, rs).Width, RingTextLayout.LineHeight(ready, rs, measure));
        NameWidths = new float[name.Length];
        NameHeights = new float[name.Length];
        for (int i = 0; i < name.Length; i++)
            (NameWidths[i], NameHeights[i]) = (measure(name[i], ns).Width, RingTextLayout.LineHeight(name[i], ns, measure));
        (CaptionWidth, CaptionHeight) = showsCaption ? (measure(caption, cs).Width, RingTextLayout.LineHeight(caption, cs, measure)) : (0, 0);
    }

    public float Icon { get; }
    /// <summary>The name's lines (one or two; the last may end in "…").</summary>
    public string[] Name { get; }
    public string Caption { get; }
    /// <summary>The line under the name keeps its room (false: it gave it to the name, or there is none).</summary>
    public bool ShowsCaption { get; }
    /// <summary>The name was cut with "…".</summary>
    public bool Shortened { get; }
    public float TextScale { get; }
    /// <summary>The READY mark's word.</summary>
    public string Ready { get; }
    /// <summary>The READY mark has a row of its own over the icon (false: only its tick shows, beside the icon).</summary>
    public bool ShowsReady { get; }
    internal float ReadyWidth { get; }
    internal float ReadyHeight { get; }
    internal float CaptionWidth { get; }
    internal float CaptionHeight { get; }
    internal float[] NameWidths { get; }
    internal float[] NameHeights { get; }
}

/// <summary>Tool-band content in ring units, with top-origin text bounds shared by drawing and offline evidence. The words
/// follow the player's Text size: in a tile too small for them the icon gives up room first, then the name takes a second
/// line, then the line under it goes, then the name is cut with "…" (the centre shows it whole on hover). Only a tile still unfolding is smaller: it shows the settled tile's words, scaled to the room it has.</summary>
internal sealed class ToolArcContent
{
    /// <summary>Sizes at Text size 100 %, in units: the READY mark, the name and the line under a group's name; the icon
    /// (largest, smallest).</summary>
    public const float ReadyText = 11, NameText = 20, CaptionText = 13, IconSize = 26, IconLeast = 18;

    /// <summary>The name's size in units at a Text size: as large as every tool's name fits its tile whole, in English and
    /// Korean. The tile's size is the screen's, so past 100 % the name grows by a quarter of the step only.</summary>
    public static float NameSizeAt(float textScale) => NameText * RingTextLayout.Grown(textScale, .25f);
    /// <summary>The READY mark's size in units at a Text size: it leaves the name its room.</summary>
    public static float ReadySizeAt(float textScale) => ReadyText * RingTextLayout.Grown(textScale, .35f);
    private const float Gap = 3, Inset = 2;

    /// <summary>The READY mark's word, or only its tick (<see cref="ReadyWord"/> false).</summary>
    public ShaperRect Ready { get; private init; }
    /// <summary>The READY mark's word has a row; false: a tick beside the icon says it.</summary>
    public bool ReadyWord { get; private init; }
    public ShaperRect Icon { get; private init; }
    /// <summary>The name's bounds: all its lines (<see cref="NameLines"/>).</summary>
    public ShaperRect Name { get; private init; }
    /// <summary>The bounds of the line under the name; empty (no width) when it gave its room to the name.</summary>
    public ShaperRect Caption { get; private init; }
    public float ReadySize { get; private init; } = ReadyText;
    public float NameSize { get; private init; } = NameText;
    public float CaptionSize { get; private init; } = CaptionText;
    /// <summary>The name's lines as drawn (one or two; the last may end in "…").</summary>
    public IReadOnlyList<RingLine> NameLines { get; private init; } = [];
    /// <summary>The line under the name as drawn; null when it gave its room to the name.</summary>
    public RingLine? CaptionLine { get; private init; }
    /// <summary>The name was cut with "…".</summary>
    public bool Shortened { get; private init; }

    /// <summary>The content of a tool tile drawn in <paramref name="arc"/>. <paramref name="settled"/>: the tile's wedge once
    /// unfolded (TileArc), which decides the words; default <paramref name="arc"/>.</summary>
    public static ToolArcContent Layout(PaletteArc arc, string name, string caption, Func<string, float, (float Width, float Height)> measure,
        float textScale = 1, PaletteArc? settled = null, bool picks = true) =>
        Layout(arc, Words(settled ?? arc, name, caption, measure, textScale, picks));

    /// <summary><paramref name="words"/> placed in <paramref name="arc"/>: whole when they fit (a settled tile); a tile still
    /// unfolding (a narrower wedge) shows the same words smaller. Measures nothing; allocates only the answer.</summary>
    public static ToolArcContent Layout(PaletteArc arc, ToolArcWords words)
    {
        if (Place(arc, words, 1, build: true) is { } fit) return fit;
        float lo = 0, hi = 1;
        for (int i = 0; i < 20; i++)
        {
            float mid = (lo + hi) / 2;
            if (Fits(arc, words, mid)) lo = mid; else hi = mid;
        }
        return Place(arc, words, lo * .98f, build: true) ?? Place(arc, words, 0, build: true)!;
    }

    /// <summary>The words a tile in <paramref name="settled"/> (its wedge once unfolded) shows for <paramref name="name"/> and
    /// <paramref name="caption"/> at Text size <paramref name="textScale"/>, measured. The costly part: the ring keeps the
    /// answer for each tile. <paramref name="picks"/>: the tile is a tool, which can be the one in the hand (READY).</summary>
    public static ToolArcWords Words(PaletteArc settled, string name, string caption, Func<string, float, (float Width, float Height)> measure,
        float textScale = 1, bool picks = true)
    {
        float ts = ShaperTextScale.Of(textScale);
        string ready = ShaperLocale.Get("panel.ring.ready");
        var names = new List<string[]> { new[] { name } };
        if (RingWords.TwoLines(name, NameSizeAt(ts), measure) is { } two) names.Add(two);
        // No caption (every tile but a group's): only the layouts without one.
        // READY keeps its row while the name fits whole under it; for a longer name its tick is enough.
        foreach (bool keepCaption in caption.Length > 0 ? new[] { true, false } : new[] { false })
            foreach (bool readyRow in picks ? new[] { true, false } : new[] { false })
                foreach (float icon in new[] { IconSize, 22f, IconLeast })
                    foreach (var lines in names)
                    {
                        var c = new ToolArcWords(icon, lines, caption, keepCaption, false, ts, ready, readyRow, measure);
                        if (Fits(settled, c, 1)) return c;
                    }
        // Cut the name with "…": on one line, or on two with the first line whole, whichever shows the most of it. Only
        // the last line is ever cut ("Round / col…" or "Round c…", never "Ro… / col…").
        float size = NameSizeAt(ts), full = measure(name, size).Width;
        ToolArcWords? best = null;
        int bestShown = -1;
        void Consider(Func<float, float[]> widths)
        {
            float lo = 0, hi = full;
            for (int i = 0; i < 16; i++)
            {
                float mid = (lo + hi) / 2;
                var cut = RingWords.Wrap(name, size, widths(mid), measure, out _).ToArray();
                var c = new ToolArcWords(IconLeast, cut, caption, false, true, ts, ready, false, measure);
                if (!Fits(settled, c, 1)) { hi = mid; continue; }
                lo = mid;
                int shown = cut.Sum(l => l.Replace(RingWords.Ellipsis, "", StringComparison.Ordinal).Length);
                if (shown > bestShown || shown == bestShown && cut.Length < best!.Name.Length) (best, bestShown) = (c, shown);
            }
        }
        Consider(w => [w]);
        if (names.Count > 1)
        {
            float first = measure(names[1][0], size).Width;
            Consider(w => [first, w]);
        }
        return best ?? new(IconLeast, [RingWords.Shorten(name, size, size, measure)], caption, false, true, ts, ready, false, measure);
    }

    private static bool Fits(PaletteArc arc, ToolArcWords w, float scale) => Place(arc, w, scale, build: false) is not null;

    // The READY row (or its tick beside the icon), the icon, the name's lines and the caption, stacked at the wedge's middle (or a little out or in),
    // every row inside the wedge. scale shrinks the whole stack (a tile still unfolding): the rows' measured sizes times
    // scale, so nothing is measured again. Without build it only answers whether it fits (Fit, allocating nothing).
    private static ToolArcContent? Place(PaletteArc arc, ToolArcWords w, float scale, bool build)
    {
        float rs = ReadySizeAt(w.TextScale) * scale, ns = NameSizeAt(w.TextScale) * scale, cs = CaptionText * w.TextScale * scale;
        float icon = w.Icon * scale, gap = Gap * scale, inset = Inset * scale;
        float readyW = w.ReadyWidth * scale, readyH = w.ReadyHeight * scale, capW = w.CaptionWidth * scale, capH = w.CaptionHeight * scale;
        // A unit between the name's lines (and between every row), so no two rows ever touch.
        float lineGap = scale, nameHeight = lineGap * Math.Max(0, w.Name.Length - 1);
        for (int i = 0; i < w.Name.Length; i++) nameHeight += w.NameHeights[i] * scale;
        // Without its row the READY mark is a tick as high as its word would be, beside the icon.
        float tick = readyH;
        if (!w.ShowsReady) readyH = -gap;
        float total = readyH + gap + icon + gap + nameHeight + (w.ShowsCaption ? gap + capH : 0);
        float mid = (arc.Inner + arc.Outer) / 2;
        var offsets = scale >= 1 ? Offsets : Centred;
        foreach (float offset in offsets)
        {
            var (cx, cy) = PaletteGeometry.Point(mid + offset, arc.CentreDegrees);
            float top = cy - total / 2;
            var readyBox = new ShaperRect(cx - readyW / 2, top, readyW, readyH);
            var iconBox = new ShaperRect(cx - icon / 2, top + readyH + gap, icon, icon);
            if (!w.ShowsReady)
            {
                readyBox = new(iconBox.Right + gap, iconBox.Y, tick, tick);
                if (scale > 0 && !Inside(readyBox)) readyBox = readyBox with { X = iconBox.X - gap - tick }; // the wedge's edge is closer there
            }
            float nameTop = iconBox.Bottom + gap, captionTop = nameTop + nameHeight + gap;
            var captionBox = w.ShowsCaption ? new ShaperRect(cx - capW / 2, captionTop, capW, capH) : new ShaperRect(cx, captionTop - gap, 0, 0);
            if (scale > 0 && !(Inside(readyBox) && Inside(iconBox) && NameInside(cx, nameTop) && (!w.ShowsCaption || Inside(captionBox)))) continue;
            if (!build) return Fitted;
            var lines = new RingLine[w.Name.Length];
            float y = nameTop, nx = cx, nr = cx;
            for (int i = 0; i < lines.Length; i++)
            {
                float lw = w.NameWidths[i] * scale, lh = w.NameHeights[i] * scale;
                lines[i] = new(w.Name[i], new(cx - lw / 2, y, lw, lh), ns);
                (nx, nr) = i == 0 ? (cx - lw / 2, cx + lw / 2) : (Math.Min(nx, cx - lw / 2), Math.Max(nr, cx + lw / 2));
                y += lh + lineGap;
            }
            return new()
            {
                Ready = readyBox, ReadyWord = w.ShowsReady, Icon = iconBox, Name = new(nx, nameTop, nr - nx, nameHeight), Caption = captionBox,
                ReadySize = rs, NameSize = ns, CaptionSize = w.ShowsCaption ? cs : 0,
                NameLines = lines, CaptionLine = w.ShowsCaption ? new RingLine(w.Caption, captionBox, cs) : null, Shortened = w.Shortened,
            };
        }
        return null;

        bool Inside(ShaperRect r) => ArcRoom.Holds(arc, r, inset);
        bool NameInside(float cx, float y)
        {
            for (int i = 0; i < w.Name.Length; i++)
            {
                float lw = w.NameWidths[i] * scale, lh = w.NameHeights[i] * scale;
                if (!Inside(new(cx - lw / 2, y, lw, lh))) return false;
                y += lh + lineGap;
            }
            return true;
        }
    }

    // What Place answers when asked only whether the words fit (no content is built).
    private static readonly ToolArcContent Fitted = new();
    private static readonly float[] Offsets = [0, 4, -4, 8, -8], Centred = [0];
}
