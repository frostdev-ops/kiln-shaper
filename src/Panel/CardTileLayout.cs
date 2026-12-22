namespace KilnShaper.Panel;

/// <summary>The card's tool tiles in rows across its whole width, laid out once per change (the panel keeps it): five in a row;
/// up to six tools all show (six share one row); of more, the first four and the More tile, which opens the rest. The tool in
/// use always shows: outside the first four it takes the fourth place. A name goes on two lines at a space, then takes
/// smaller text (never under the 100 % size), and only then do the tiles grow wider, fewer in a row. Pure, for the host
/// tests: positions are pixels from the row's top left.</summary>
internal sealed class CardTileLayout
{
    /// <summary>Tiles in a row, and the most tools that show without a More tile.</summary>
    public const int Columns = 5, Whole = 6;

    /// <summary>In UI units: a tile's height, the gap between tiles, from a tile to its name, and a name's size at 100 %.</summary>
    public const float TileHeight = 74, Gap = 8, NameGap = 3, NameUnits = 14;

    /// <summary>One tile: its tool (null: More or Fewer), its name's lines and its place.</summary>
    internal readonly record struct Tile(JobVariant? Tool, string Id, string First, string? Second, float X, float Y);

    public Tile[] Tiles { get; private init; } = [];
    public float TileWidth { get; private init; }
    /// <summary>The names' size in UI units and the height of one of their lines in pixels.</summary>
    public float NameSize { get; private init; }
    public float NameLine { get; private init; }
    public int InRow { get; private init; }
    public float Height { get; private init; }

    /// <param name="group">The tools of the card's group.</param>
    /// <param name="expanded">More was opened: every tool shows, then Fewer.</param>
    /// <param name="width">The row's width in pixels; <paramref name="u"/>: pixels per UI unit.</param>
    /// <param name="measure">A text's width and line height in pixels at a size in UI units.</param>
    public static CardTileLayout Build(string jobId, IReadOnlyList<JobVariant> group, JobVariant? current, bool expanded, float width, float u,
        float textScale, string more, string fewer, SidePanelLayout.Measure measure)
    {
        bool folds = group.Count > Whole;
        var tools = new List<JobVariant?>(group.Count + 1);
        if (!folds || expanded) tools.AddRange(group);
        else
        {
            tools.AddRange(group.Take(Columns - 1));
            if (current is not null && !tools.Contains(current) && group.Contains(current)) tools[^1] = current;
        }
        if (folds) tools.Add(null);
        string[] names = tools.Select(t => t?.Label ?? (expanded ? fewer : more)).ToArray();

        float gap = Gap * u, want = NameUnits * Client.ShaperTextScale.Of(textScale), least = Math.Min(want, NameUnits);
        int columns = !folds && group.Count == Whole ? Whole : Columns;
        while (true)
        {
            float side = Math.Max(1, (width - gap * (columns - 1)) / columns), room = side + gap - 4 * u;
            for (float size = want; ; size = Math.Max(least, size - .5f))
            {
                var lines = names.Select(n => TwoLines(n, room, t => measure(t, size).Width)).ToArray();
                bool fits = lines.All(l => l.Fits);
                if (!fits && size > least) continue;
                if (!fits && columns > 1) break;
                float line = measure("Ag", size).Height;
                float row = (TileHeight + NameGap) * u + line * (lines.Any(l => l.Second is not null) ? 2 : 1);
                return new()
                {
                    TileWidth = side, NameSize = size, NameLine = line, InRow = columns,
                    Height = (tools.Count + columns - 1) / columns * (row + gap) - gap,
                    Tiles = tools.Select((t, i) => new Tile(t, "##tile." + (t?.Id ?? jobId + ".more"), lines[i].First, lines[i].Second,
                        i % columns * (side + gap), i / columns * (row + gap))).ToArray(),
                };
            }
            columns--;
        }
    }

    /// <summary>A name on one line, or on two broken at the space that leaves the shorter widest line.</summary>
    internal static (string First, string? Second, bool Fits) TwoLines(string name, float room, Func<string, float> width)
    {
        float whole = width(name);
        if (whole <= room) return (name, null, true);
        (string First, string? Second, float Widest) best = (name, null, whole);
        for (int at = name.IndexOf(' '); at > 0; at = name.IndexOf(' ', at + 1))
        {
            string first = name[..at], second = name[(at + 1)..];
            float widest = Math.Max(width(first), width(second));
            if (widest < best.Widest) best = (first, second, widest);
        }
        return (best.First, best.Second, best.Widest <= room);
    }
}
