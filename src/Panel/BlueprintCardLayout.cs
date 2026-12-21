namespace KilnShaper.Panel;

/// <summary>Blueprint geometry in screen pixels, shared by the real card and its offline picture exporter. The caller
/// has already laid out the Save Blueprint control, tabs, search, code field and page controls. Never invent more height
/// than is actually left: the status has its own band; neither column can push it into the outer card's footer.</summary>
internal sealed class BlueprintCardLayout
{
    public ShaperRect Browser { get; }
    public ShaperRect Detail { get; }
    public ShaperRect Status { get; }
    /// <summary><paramref name="grow"/>: how much Kiln's Text size grows rows that hold text (UiKit.TextGrow, 1 to 1.4).</summary>
    public BlueprintCardLayout(ShaperRect area, float unit, float grow = 1)
    {
        float gap = 10 * unit, status = Math.Min(36 * Math.Max(1, grow) * unit, area.Height * .2f);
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
    public BlueprintDetailLayout(ShaperRect area, float unit, int actions, float grow = 1)
    {
        Area = area;
        Grow = Math.Max(1, grow);
        columns = actions > 2 && area.Width >= 320 * unit ? 2 : 1;
        int rows = (actions + columns - 1) / columns;
        Unit = Math.Max(.001f, Math.Min(unit, area.Height / ((66 + rows * 40) * Grow)));
        gap = 8 * Unit;
        actionWidth = Math.Max(1, (area.Width - (columns - 1) * gap) / columns);
        Name = new(area.X, area.Y, area.Width, 26 * Grow * Unit);
        actionTop = Name.Bottom + 4 * Unit; row = 40 * Grow * Unit;
        Metadata = new(area.X, actionTop + rows * row, area.Width, 32 * Grow * Unit);
        Picture = new(area.X, Metadata.Bottom + 4 * Unit, area.Width, Math.Max(0, area.Bottom - Metadata.Bottom - 4 * Unit));
    }
    public ShaperRect Action(int index) => new(Area.X + index % columns * (actionWidth + gap), actionTop + index / columns * row, actionWidth, 34 * Grow * Unit);
}
