using Kiln;

namespace KilnShaper.Panel;

/// <summary>Blueprint geometry in screen pixels, shared by the real card and its offline picture exporter. The caller
/// has already laid out the Save Blueprint control, tabs, search, code field and page controls. Never invent more height
/// than is actually left: the status has its own band; neither column can push it into the outer card's footer.</summary>
internal sealed class BlueprintCardLayout
{
    public ShaperRect Browser { get; }
    public ShaperRect Detail { get; }
    public ShaperRect Status { get; }
    /// <summary><paramref name="grow"/>: how much Kiln's Text size grows rows that hold text (UiKit.TextGrow, 1 to 1.4).
    /// <paramref name="statusText"/>: the height the status needs to be read whole, in pixels; a long one gets it from the
    /// browser and the detail pane, up to two fifths of the card.</summary>
    public BlueprintCardLayout(ShaperRect area, float unit, float grow = 1, float statusText = 0)
    {
        float gap = 10 * unit, status = Math.Min(36 * Math.Max(1, grow) * unit, area.Height * .2f);
        status = Math.Max(status, Math.Min(statusText, area.Height * .4f));
        float height = Math.Max(0, area.Height - status - gap), width = Math.Max(0, (area.Width - gap) * .54f);
        Browser = new(area.X, area.Y, width, height);
        Detail = new(Browser.Right + gap, area.Y, Math.Max(0, area.Width - width - gap), height);
        Status = new(area.X, area.Y + area.Height - status, area.Width, status);
    }
    public static ShaperRect FitPicture(ShaperRect area, int width, int height, float unit)
    {
        if (width <= 0 || height <= 0) return new(area.X, area.Y, 0, 0);
        float fit = Math.Max(0, Math.Min(1, Math.Min(area.Width / width, area.Height / height)));
        return new(area.X + (area.Width - width * fit) / 2, area.Y + (area.Height - height * fit) / 2, width * fit, height * fit);
    }
}

/// <summary>Six cards fit the current browser, with one to three columns. Short cards drop picture space before text;
/// there is no invisible third-column item or unconditional two-row spacer when the page is empty.</summary>
internal sealed class BlueprintGridLayout
{
    public int Columns { get; }
    private readonly ShaperRect area;
    private readonly float width, height, gap;
    public BlueprintGridLayout(ShaperRect area, float unit, int count)
    {
        this.area = area; gap = 10 * unit;
        Columns = Math.Clamp((int)((area.Width + gap) / (128 * unit + gap)), 1, 3);
        int rows = Math.Max(1, (count + Columns - 1) / Columns);
        width = Math.Max(1, (area.Width - (Columns - 1) * gap) / Columns);
        height = Math.Max(1, Math.Min(176 * unit, (area.Height - (rows - 1) * gap) / rows));
    }
    public ShaperRect Tile(int index) => new(area.X + index % Columns * (width + gap), area.Y + index / Columns * (height + gap), width, height);
}

/// <summary>Actions are pinned immediately below the name, before metadata or artwork. Only the remaining space belongs
/// to the picture/confirmation. Short cards shrink the visual rhythm (not the hit-test positions) instead of scrolling
/// the three main actions out of view. No hand-drawn content needs ImGui to grow either child.</summary>
internal sealed class BlueprintDetailLayout
{
    public ShaperRect Area { get; }
    public float Unit { get; }
    public ShaperRect Name { get; }
    public ShaperRect Metadata { get; }
    public ShaperRect Picture { get; }
    private readonly float actionTop, row, actionWidth, gap;
    private readonly int columns;
    /// <summary>How much Kiln's Text size grows the name, action and metadata rows (UiKit.TextGrow, 1 to 1.4).</summary>
    public float Grow { get; }
    /// <summary>The lines the name and the two metadata texts get: what they ask for, as far as the picture can spare it.</summary>
    public int NameLines { get; }
    public int MetadataLines { get; }
    /// <summary>A line of the name and of the metadata, in pixels.</summary>
    public float NameStep => 26 * Grow * Unit;
    public float MetadataStep => 16 * Grow * Unit;
    public BlueprintDetailLayout(ShaperRect area, float unit, int actions, float grow = 1, int nameLines = 1, int metadataLines = 2)
    {
        Area = area;
        Grow = Math.Max(1, grow);
        columns = actions > 2 && area.Width >= 320 * unit ? 2 : 1;
        int rows = (actions + columns - 1) / columns;
        Unit = Math.Max(.001f, Math.Min(unit, area.Height / ((66 + rows * 40) * Grow)));
        gap = 8 * Unit;
        actionWidth = Math.Max(1, (area.Width - (columns - 1) * gap) / columns);
        // More lines come out of the picture's room and never change Unit, which the lines were counted at.
        float spare = Math.Max(0, area.Height - (66 + rows * 40 + 48) * Grow * Unit);
        NameLines = 1 + Math.Clamp((int)(spare / NameStep), 0, Math.Max(0, nameLines - 1));
        spare -= (NameLines - 1) * NameStep;
        MetadataLines = 2 + Math.Clamp((int)(spare / MetadataStep), 0, Math.Max(0, metadataLines - 2));
        Name = new(area.X, area.Y, area.Width, NameLines * NameStep);
        actionTop = Name.Bottom + 4 * Unit; row = 40 * Grow * Unit;
        Metadata = new(area.X, actionTop + rows * row, area.Width, MetadataLines * MetadataStep);
        Picture = new(area.X, Metadata.Bottom + 4 * Unit, area.Width, Math.Max(0, area.Bottom - Metadata.Bottom - 4 * Unit));
    }
    public ShaperRect Action(int index) => new(Area.X + index % columns * (actionWidth + gap), actionTop + index / columns * row, actionWidth, 34 * Grow * Unit);
}

/// <summary>A blueprint tile's picture and words in its box: the picture gives a long name a second and a third line, a short
/// tile shrinks its words with it. <paramref name="Unit"/>: pixels per unit in this tile.</summary>
internal readonly record struct BlueprintTileLayout(ShaperRect Picture, float X, float Unit, BlueprintText Name, float NameTop,
    BlueprintText Source, float SourceTop, BlueprintText Size, float SizeTop)
{
    /// <summary>How much smaller than at Text size 100 % the card's words may get to be read whole.</summary>
    public const float Smallest = .8f;

    public static BlueprintTileLayout Of(ShaperRect b, float scale, float textScale, string name, string source, string author, string size, BlueprintFitter fit)
    {
        // A short card shrinks its words with it; Kiln's Text size grows them and the picture gives them the room.
        float unit = Math.Min(scale, b.Height / (8 + 64 * Math.Max(1, textScale))), shrunk = unit / scale, small = shrunk * Smallest;
        float Line(float units) => units * textScale * shrunk * BlueprintText.LineEm * scale;
        float width = b.Width - 16 * unit, top = b.Y + 6 * unit;
        float sizeTop = b.Bottom - 3.6f * unit - Line(12), sourceTop = sizeTop - 4 * unit - Line(10), nameBottom = sourceTop - 2 * unit;
        var named = fit(name, GameTextStyle.UiControl, 15 * textScale * shrunk, 15 * small, width, Math.Max(Line(15), (nameBottom - top) / 2), 3);
        float nameTop = nameBottom - named.Lines.Count * named.Size * BlueprintText.LineEm * scale;
        var from = fit(author.Length > 0 ? $"{source} · {author}" : source, GameTextStyle.UiCaption, 10 * textScale * shrunk, 10 * small, width, 1, 1);
        // no room for the builder beside it: the source alone (the detail pane names the builder)
        if (from.Cut && author.Length > 0) from = fit(source, GameTextStyle.UiCaption, 10 * textScale * shrunk, 10 * small, width, 1, 1);
        return new(new(b.X + 8 * unit, top, width, Math.Max(0, nameTop - 4 * unit - top)), b.X + 8 * unit, unit, named, nameTop, from, sourceTop,
            fit(size, GameTextStyle.UiSecondary, 12 * textScale * shrunk, 12 * small, width, 1, 1), sizeTop);
    }
}

/// <summary>The detail pane's layout with its words fitted: the name, who made it and where it is from, and what is in it, each
/// on the lines it needs as far as the picture can spare them.</summary>
internal sealed class BlueprintDetailText
{
    private const float NameUnits = 20, ActionUnits = 15, MetadataUnits = 12;
    public BlueprintDetailLayout Layout { get; }
    public BlueprintText Name { get; }
    public BlueprintText? From { get; }
    public BlueprintText? Holds { get; }
    /// <summary>Where <see cref="Holds"/> starts, in pixels (<see cref="From"/> starts at the metadata's top).</summary>
    public float HoldsTop { get; }
    private readonly BlueprintFitter fit;
    private readonly float words, small;

    public BlueprintDetailText(ShaperRect area, float scale, float textScale, int actions, string name, string from, string holds, BlueprintFitter fit)
    {
        this.fit = fit;
        float grow = Math.Max(1, textScale);
        // A short card shrinks its words with its rows (Unit); Kiln's Text size grows them and the rows with them (Grow).
        float shrunk = new BlueprintDetailLayout(area, scale, actions, grow).Unit / scale;
        words = shrunk * textScale; small = shrunk * BlueprintTileLayout.Smallest;
        int first = Lines(from, GameTextStyle.UiSecondary, MetadataUnits, area.Width), second = Lines(holds, GameTextStyle.UiSecondary, MetadataUnits, area.Width);
        Layout = new(area, scale, actions, grow, Lines(name, GameTextStyle.UiSubsection, NameUnits, area.Width), first + second);
        Name = fit(name, GameTextStyle.UiSubsection, NameUnits * words, NameUnits * small, area.Width, float.MaxValue, Layout.NameLines);
        int above = Math.Clamp(Layout.MetadataLines - second, 1, Math.Max(1, Math.Min(first, Layout.MetadataLines - 1)));
        if (first > 0) From = fit(from, GameTextStyle.UiSecondary, MetadataUnits * words, MetadataUnits * small, area.Width, float.MaxValue, above);
        if (second > 0) Holds = fit(holds, GameTextStyle.UiSecondary, MetadataUnits * words, MetadataUnits * small, area.Width, float.MaxValue, Layout.MetadataLines - above);
        HoldsTop = Layout.Metadata.Y + above * Layout.MetadataStep;
    }

    /// <summary>The lines a text needs at its own size.</summary>
    private int Lines(string text, GameTextStyle style, float units, float width) =>
        text.Length == 0 ? 0 : fit(text, style, units * words, units * words, width, float.MaxValue, 4).Lines.Count;

    /// <summary>A button's label: <paramref name="full"/> ("Share · unavailable") where it fits on one line, else
    /// <paramref name="plain"/> alone, on two lines in smaller letters where it must (a greyed out button's tip says why).</summary>
    public BlueprintText Action(int index, string plain, string full)
    {
        // a greyed out button has its lock in the top right corner
        float locked = full == plain ? 0 : FeelLook.LockUnits - 4, width = Layout.Action(index).Width - (20 + locked) * Layout.Unit, size = ActionUnits * words;
        var label = fit(full, GameTextStyle.UiControl, size, size, width, 1, 1);
        return label.Cut ? fit(plain, GameTextStyle.UiControl, size, ActionUnits * small, width, Layout.Action(index).Height - 4 * Layout.Unit, 2) : label;
    }
}
