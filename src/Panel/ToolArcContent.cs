using KilnShaper.Client;

namespace KilnShaper.Panel;

/// <summary>Tool-band content in ring units, with top-origin text bounds shared by drawing and offline evidence. The words
/// follow the player's Text size: in a tile too small for them the icon gives up room first, then the name takes a second
/// line, then the kind caption goes (the centre says it on hover), then the name is cut with "…" (the centre shows it
/// whole on hover). Only a tile still unfolding is smaller: it shows the settled tile's words, scaled to the room it has.</summary>
internal sealed class ToolArcContent
{
    /// <summary>Sizes at Text size 100 %, in units: the READY mark, the name and the kind caption; the icon (largest, smallest).</summary>
    public const float ReadyText = 9, NameText = 14, CaptionText = 10, IconSize = 26, IconLeast = 18;
    private const float Gap = 3, Inset = 2;

    public ShaperRect Ready { get; private init; }
    public ShaperRect Icon { get; private init; }
    /// <summary>The name's bounds: all its lines (<see cref="NameLines"/>).</summary>
    public ShaperRect Name { get; private init; }
    /// <summary>The kind caption's bounds; empty (no width) when it gave its room to the name.</summary>
    public ShaperRect Caption { get; private init; }
    public float ReadySize { get; private init; } = ReadyText;
    public float NameSize { get; private init; } = NameText;
    public float CaptionSize { get; private init; } = CaptionText;
    /// <summary>The name's lines as drawn (one or two; the last may end in "…").</summary>
    public IReadOnlyList<RingLine> NameLines { get; private init; } = [];
    /// <summary>The kind caption as drawn; null when it gave its room to the name.</summary>
    public RingLine? CaptionLine { get; private init; }
    /// <summary>The name was cut with "…".</summary>
    public bool Shortened { get; private init; }

    /// <summary>What the tile shows, chosen for its settled wedge.</summary>
    private sealed record Choice(float Icon, string[] Name, bool Caption, bool Shortened);

    /// <summary>The content of a tool tile drawn in <paramref name="arc"/>. <paramref name="settled"/>: the tile's wedge once
    /// unfolded (TileArc), which decides the words; default <paramref name="arc"/>.</summary>
    public static ToolArcContent Layout(PaletteArc arc, string name, string caption, Func<string, float, (float Width, float Height)> measure,
        float textScale = 1, PaletteArc? settled = null)
    {
        float ts = ShaperTextScale.Of(textScale);
        var choice = Choose(settled ?? arc, name, caption, ts, measure);
        // Placed whole when it fits; a tile still unfolding (a narrower wedge) shows the same words smaller.
        if (Place(arc, choice, caption, ts, 1, measure) is { } fit) return fit;
        float lo = 0, hi = 1;
        for (int i = 0; i < 20; i++)
        {
            float mid = (lo + hi) / 2;
            if (Place(arc, choice, caption, ts, mid, measure) is not null) lo = mid; else hi = mid;
        }
        return Place(arc, choice, caption, ts, lo * .98f, measure) ?? Place(arc, choice, caption, ts, 0, measure)!;
    }

    private static Choice Choose(PaletteArc arc, string name, string caption, float ts, Func<string, float, (float Width, float Height)> measure)
    {
        var names = new List<string[]> { new[] { name } };
        if (RingWords.TwoLines(name, NameText * ts, measure) is { } two) names.Add(two);
        foreach (bool keepCaption in new[] { true, false })
            foreach (float icon in new[] { IconSize, 22f, IconLeast })
                foreach (var lines in names)
                {
                    var c = new Choice(icon, lines, keepCaption, false);
                    if (Place(arc, c, caption, ts, 1, measure) is not null) return c;
                }
        // Cut the name with "…": on one line, or on two with the first line whole, whichever shows the most of it. Only
        // the last line is ever cut ("Round / col…" or "Round c…", never "Ro… / col…").
        float size = NameText * ts, full = measure(name, size).Width;
        Choice? best = null;
        int bestShown = -1;
        void Consider(Func<float, float[]> widths)
        {
            float lo = 0, hi = full;
            for (int i = 0; i < 16; i++)
            {
                float mid = (lo + hi) / 2;
                var cut = RingWords.Wrap(name, size, widths(mid), measure, out _).ToArray();
                var c = new Choice(IconLeast, cut, false, true);
                if (Place(arc, c, caption, ts, 1, measure) is null) { hi = mid; continue; }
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
        return best ?? new(IconLeast, [RingWords.Shorten(name, size, size, measure)], false, true);
    }

    // The READY row, the icon, the name's lines and the caption, stacked at the wedge's middle (or a little out or in),
    // every row inside the wedge. scale shrinks the whole stack (a tile still unfolding).
    private static ToolArcContent? Place(PaletteArc arc, Choice c, string caption, float ts, float scale,
        Func<string, float, (float Width, float Height)> measure)
    {
        string ready = ShaperLocale.Get("panel.ring.ready");
        float rs = ReadyText * ts * scale, ns = NameText * ts * scale, cs = CaptionText * ts * scale, icon = c.Icon * scale, gap = Gap * scale;
        var (readyW, readyH) = (measure(ready, rs).Width, RingTextLayout.LineHeight(ready, rs, measure));
        var nameW = c.Name.Select(l => measure(l, ns).Width).ToArray();
        var nameH = c.Name.Select(l => RingTextLayout.LineHeight(l, ns, measure)).ToArray();
        float capW = c.Caption ? measure(caption, cs).Width : 0, capH = c.Caption ? RingTextLayout.LineHeight(caption, cs, measure) : 0;
        // A unit between the name's lines (and between every row), so no two rows ever touch.
        float lineGap = scale, nameHeight = nameH.Sum() + lineGap * Math.Max(0, nameH.Length - 1);
        float total = readyH + gap + icon + gap + nameHeight + (c.Caption ? gap + capH : 0);
        float mid = (arc.Inner + arc.Outer) / 2;
        foreach (float offset in scale >= 1 ? Offsets : Centred)
        {
            var (cx, cy) = PaletteGeometry.Point(mid + offset, arc.CentreDegrees);
            float y = cy - total / 2;
            ShaperRect Row(float w, float h)
            {
                var b = new ShaperRect(cx - w / 2, y, w, h);
                y += h + gap;
                return b;
            }
            var readyBox = Row(readyW, readyH);
            var iconBox = Row(icon, icon);
            var lines = new RingLine[c.Name.Length];
            for (int i = 0; i < lines.Length; i++)
            {
                lines[i] = new(c.Name[i], new(cx - nameW[i] / 2, y, nameW[i], nameH[i]), ns);
                y += nameH[i] + (i < lines.Length - 1 ? lineGap : 0);
            }
            y += gap;
            var captionBox = c.Caption ? Row(capW, capH) : new ShaperRect(cx, y - gap, 0, 0);
            if (scale > 0 && !(Inside(readyBox) && Inside(iconBox) && lines.All(l => Inside(l.Bounds)) && (!c.Caption || Inside(captionBox)))) continue;
            float nx = lines.Length > 0 ? lines.Min(l => l.Bounds.X) : cx, nr = lines.Length > 0 ? lines.Max(l => l.Bounds.Right) : cx;
            var nameBox = new ShaperRect(nx, lines.Length > 0 ? lines[0].Bounds.Y : y, nr - nx, nameHeight);
            return new()
            {
                Ready = readyBox, Icon = iconBox, Name = nameBox, Caption = captionBox,
                ReadySize = rs, NameSize = ns, CaptionSize = c.Caption ? cs : 0,
                NameLines = lines, CaptionLine = c.Caption ? new RingLine(caption, captionBox, cs) : null, Shortened = c.Shortened,
            };
        }
        return null;

        bool Inside(ShaperRect r) => ArcRoom.Holds(arc, r, Inset * scale);
    }

    private static readonly float[] Offsets = [0, 4, -4, 8, -8], Centred = [0];
}
