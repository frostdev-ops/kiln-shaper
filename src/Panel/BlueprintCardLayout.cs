using Kiln;

namespace KilnShaper.Panel;

/// <summary>Blueprint geometry in screen pixels, shared by the real card and its offline picture exporter: the pictures on the
/// left and the chosen blueprint on the right, straight on the card. The caller has already laid out the rows above; what
/// the card has to say goes to the footer's line, so nothing takes room from the pictures.</summary>
internal sealed class BlueprintCardLayout
{
    /// <summary>What a region needs under its last item, in units: ImGui counts the space after an item (8 units). A region even
    /// one pixel too full gets a scroll bar, and keeps the mouse wheel from the card.</summary>
    public const float RegionEnd = 9;
    private const float Gap = 18, BrowserPart = .56f;

    /// <summary>The height for the pictures and the chosen blueprint, in pixels: what is left (<paramref name="available"/>) where
    /// a full page's words and buttons fit it at their own size. Else as much as they need with pictures, and the card's body,
    /// which scrolls, scrolls to them: the rows above can fill it by themselves, and nothing is left at all.</summary>
    public static float HeightFor(float available, float width, float unit, float grow)
    {
        float inner = Math.Max(0, (width - Gap * unit) * BrowserPart), detail = Math.Max(0, (width - Gap * unit) * (1 - BrowserPart));
        grow = Math.Max(1, grow);
        int columns = BlueprintGridLayout.ColumnsIn(inner, unit), rows = (BlueprintBrowser.PageSize + columns - 1) / columns;
        float Need(float picture)
        {
            float tiles = rows * (BlueprintTileLayout.WordUnits(grow) + picture) + (rows - 1) * BlueprintGridLayout.Gap;
            float actions = BlueprintDetailLayout.WordUnits(MostActions, detail, unit, grow, fit: true) + picture;
            return Math.Max(tiles, actions) * unit;
        }
        return available >= Need(0) ? available : Need(PictureUnits);
    }
    private const float PictureUnits = 48;
    private const int MostActions = 4;

    public ShaperRect Browser { get; }
    public ShaperRect Detail { get; }
    public BlueprintCardLayout(ShaperRect area, float unit)
    {
        float gap = Gap * unit, width = Math.Max(0, (area.Width - gap) * BrowserPart);
        Browser = new(area.X, area.Y, width, area.Height);
        Detail = new(Browser.Right + gap, area.Y, Math.Max(0, area.Width - width - gap), area.Height);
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
    /// <summary>Between two tiles, in units.</summary>
    public const float Gap = 10;
    public BlueprintGridLayout(ShaperRect area, float unit, int count)
    {
        this.area = area; gap = Gap * unit;
        Columns = ColumnsIn(area.Width, unit);
        int rows = Math.Max(1, (count + Columns - 1) / Columns);
        width = Math.Max(1, (area.Width - (Columns - 1) * gap) / Columns);
        height = Math.Max(1, Math.Min(176 * unit, (area.Height - (rows - 1) * gap) / rows));
    }
    public static int ColumnsIn(float width, float unit) => Math.Clamp((int)((width + 10 * unit) / (138 * unit)), 1, 3);
    public ShaperRect Tile(int index) => new(area.X + index % Columns * (width + gap), area.Y + index / Columns * (height + gap), width, height);
}

/// <summary>Actions are pinned immediately below the name, before metadata or artwork. Only the remaining space belongs
/// to the picture/confirmation. Short cards shrink the visual rhythm (not the hit-test positions) instead of scrolling
/// the main actions out of view. No hand-drawn content needs ImGui to grow either child.</summary>
internal sealed class BlueprintDetailLayout
{
    public ShaperRect Area { get; }
    public float Unit { get; }
    public ShaperRect Name { get; }
    public ShaperRect Metadata { get; }
    public ShaperRect Picture { get; }
    /// <summary>The row under the buttons with the switch "Fit it to the ground"; none (no height) for a blueprint that can't be placed.</summary>
    public ShaperRect Fit { get; }
    /// <summary>The row under <see cref="Fit"/> with the switch "Line up with the last piece"; none (no height) for a blueprint that can't be placed.</summary>
    public ShaperRect LineUp { get; }
    /// <summary>The small square button "Put it on the marked corner", at the right end of the first button's place ("Place it");
    /// none without it.</summary>
    public ShaperRect OnMark { get; }
    private readonly float actionTop, row, actionWidth, gap, split;
    private readonly int columns;
    /// <summary>How much Kiln's Text size grows the name, action and metadata rows (UiKit.TextGrow, 1 to 1.4).</summary>
    public float Grow { get; }
    /// <summary>The lines the name and the two metadata texts get: what they ask for, as far as the picture can spare it.</summary>
    public int NameLines { get; }
    public int MetadataLines { get; }
    /// <summary>A line of the name and of the metadata, in pixels.</summary>
    public float NameStep => 26 * Grow * Unit;
    public float MetadataStep => 16 * Grow * Unit;
    /// <summary>A button, and a row of them with the space under it, in units at Text size 100 %.</summary>
    private const float ButtonUnits = 34, RowUnits = 40;
    /// <summary>Kiln's compact switch in units, at every Text size. It has space round its words, so the first one starts right under the buttons.</summary>
    private const float SwitchUnits = 31;
    private static float SwitchesUnits(float grow) => 2 * SwitchUnits - (RowUnits - ButtonUnits) * grow;
    public BlueprintDetailLayout(ShaperRect area, float unit, int actions, float grow = 1, int nameLines = 1, int metadataLines = 2, bool fit = false, bool mark = false)
    {
        Area = area;
        Grow = Math.Max(1, grow);
        columns = ColumnsIn(actions, area.Width, unit);
        int rows = (actions + columns - 1) / columns;
        Unit = Math.Max(.001f, Math.Min(unit, area.Height / WordUnits(actions, area.Width, unit, Grow, fit)));
        gap = 8 * Unit;
        actionWidth = Math.Max(1, (area.Width - (columns - 1) * gap) / columns);
        // More lines come out of the picture's room and never change Unit, which the lines were counted at.
        float spare = Math.Max(0, area.Height - (WordUnits(actions, area.Width, unit, Grow, fit) + 48 * Grow) * Unit);
        NameLines = 1 + Math.Clamp((int)(spare / NameStep), 0, Math.Max(0, nameLines - 1));
        spare -= (NameLines - 1) * NameStep;
        MetadataLines = 2 + Math.Clamp((int)(spare / MetadataStep), 0, Math.Max(0, metadataLines - 2));
        Name = new(area.X, area.Y, area.Width, NameLines * NameStep);
        actionTop = Name.Bottom + 4 * Unit; row = RowUnits * Grow * Unit;
        float below = fit ? Action(actions - 1).Bottom : actionTop + rows * row, switchHeight = fit ? SwitchUnits * Unit : 0;
        Fit = new(area.X, below, area.Width, switchHeight);
        LineUp = new(area.X, Fit.Bottom, area.Width, switchHeight);
        Metadata = new(area.X, LineUp.Bottom, area.Width, MetadataLines * MetadataStep);
        Picture = new(area.X, Metadata.Bottom + 4 * Unit, area.Width, Math.Max(0, area.Bottom - Metadata.Bottom - 4 * Unit));
        if (!mark) return;
        // "Place it" gives it room from its own width, so no row is added and the picture keeps its room.
        var first = Action(0);
        OnMark = new(first.Right - first.Height, first.Y, first.Height, first.Height);
        split = first.Height + 4 * Unit;
    }
    private static int ColumnsIn(int actions, float width, float unit) => actions > 2 && width >= 320 * unit ? 2 : 1;
    /// <summary>The units the name, the buttons and the metadata need at their own size.</summary>
    public static float WordUnits(int actions, float width, float unit, float grow, bool fit = false)
    {
        int columns = ColumnsIn(actions, width, unit);
        return (66 + (actions + columns - 1) / columns * RowUnits) * grow + (fit ? SwitchesUnits(grow) : 0);
    }
    public ShaperRect Action(int index) => new(Area.X + index % columns * (actionWidth + gap), actionTop + index / columns * row,
        index == 0 ? Math.Max(1, actionWidth - split) : actionWidth, ButtonUnits * Grow * Unit);
}

/// <summary>A blueprint tile's picture and words in its box: the picture gives a long name a second and a third line, a short
/// tile shrinks its words with it. <paramref name="Unit"/>: pixels per unit in this tile.</summary>
internal readonly record struct BlueprintTileLayout(ShaperRect Picture, float X, float Unit, BlueprintText Name, float NameTop,
    BlueprintText Source, float SourceTop, BlueprintText Size, float SizeTop)
{
    /// <summary>How much smaller than at Text size 100 % the card's words may get to be read whole.</summary>
    public const float Smallest = .8f;
    /// <summary>The height a tile's words need at their own size, in units.</summary>
    public static float WordUnits(float textScale) => 8 + 64 * Math.Max(1, textScale);

    public static BlueprintTileLayout Of(ShaperRect b, float scale, float textScale, string name, string source, string author, string size, BlueprintFitter fit)
    {
        // A short card shrinks its words with it; Kiln's Text size grows them and the picture gives them the room.
        float unit = Math.Min(scale, b.Height / WordUnits(textScale)), shrunk = unit / scale, small = shrunk * Smallest;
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

    public BlueprintDetailText(ShaperRect area, float scale, float textScale, int actions, string name, string from, string holds, BlueprintFitter fit, bool ground = false,
        bool mark = false)
    {
        this.fit = fit;
        float grow = Math.Max(1, textScale);
        // A short card shrinks its words with its rows (Unit); Kiln's Text size grows them and the rows with them (Grow).
        float shrunk = new BlueprintDetailLayout(area, scale, actions, grow, fit: ground).Unit / scale;
        words = shrunk * textScale; small = shrunk * BlueprintTileLayout.Smallest;
        int first = Lines(from, GameTextStyle.UiSecondary, MetadataUnits, area.Width), second = Lines(holds, GameTextStyle.UiSecondary, MetadataUnits, area.Width);
        Layout = new(area, scale, actions, grow, Lines(name, GameTextStyle.UiSubsection, NameUnits, area.Width), first + second, ground, mark);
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
