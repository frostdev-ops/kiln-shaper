namespace KilnShaper.Panel;

/// <summary>Screen-pixel rectangles shared by drawing, pointer hit tests and the offline picture exporter.</summary>
internal readonly record struct ShaperRect(float X, float Y, float Width, float Height)
{
    public float Right => X + Width;
    public float Bottom => Y + Height;
    public bool Contains(float x, float y) => x >= X && x <= Right && y >= Y && y <= Bottom;
    public bool Overlaps(ShaperRect b) => X < b.Right && Right > b.X && Y < b.Bottom && Bottom > b.Y;
}

/// <summary>One fitted composition, independent of aspect ratio. The middle is Shaper's; game status, quests, hotbar and
/// bottom-right area banners stay outside it. At very small viewports the composition shrinks instead of clipping.</summary>
internal sealed class ShaperUiLayout
{
    public float Unit { get; }
    public float HudUnit { get; }
    public ShaperRect Menu { get; }
    public float CentreX { get; }
    public float CentreY { get; }
    public ShaperRect Ring { get; }
    public ShaperRect Strip { get; }
    public ShaperRect Hint { get; }
    public ShaperRect BadgeZone { get; }
    private readonly float width, height;
    public ShaperUiLayout(float width, float height, float requestedScale)
    {
        this.width = width; this.height = height;
        HudUnit = Math.Max(.001f, Math.Min(float.IsFinite(requestedScale) && requestedScale > 0 ? requestedScale : 1,
            Math.Min(width / 1200, height / 1080)));
        // Fit the entire possible outer arc between the badge/toast and the admin/working controls. Hovering any of the
        // eight directions therefore never needs to flip or clamp a submenu, including at the screen edges.
        float top = 188 * HudUnit, bottom = height - 242 * HudUnit;
        Unit = Math.Min(HudUnit, Math.Max(.001f, (bottom - top) / (2 * PaletteGeometry.ToolOuterRadius)));
        CentreX = width / 2;
        CentreY = (top + bottom) / 2;
        float outer = PaletteGeometry.ToolOuterRadius * Unit;
        Menu = new(CentreX - outer, CentreY - outer, 2 * outer, 2 * outer);
        Ring = new(CentreX - 258 * Unit, CentreY - 258 * Unit, 516 * Unit, 516 * Unit);
        Strip = new(width / 2 - 380 * HudUnit, height - 230 * HudUnit, 760 * HudUnit, 50 * HudUnit);
        Hint = new(12 * HudUnit, height - 158 * HudUnit, width - 24 * HudUnit, 28 * HudUnit);
        BadgeZone = new(12 * HudUnit, 84 * HudUnit, width - 24 * HudUnit, 80 * HudUnit);
    }
    /// <summary>The union envelope of the inner ring and every possible fully open outer arc. Chrome stays outside it.</summary>
    public static Kiln.UiRect RingEnvelope(float screenW, float screenH, float uiScale)
    {
        var menu = new ShaperUiLayout(screenW, screenH, uiScale).Menu;
        return new(menu.X, menu.Y, menu.Width, menu.Height);
    }

    public static ShaperRect MaterialTile(float x, float y, float available, float u, int index)
    {
        float gap = 10 * u, side = Math.Min(96 * u, (available - 3 * gap) / 4);
        return new(x + index % 4 * (side + gap), y + index / 4 * (side + gap), side, side);
    }

    public ShaperRect Tile(int sector, int tile, int count)
    {
        var arc = PaletteGeometry.TileArc(sector, tile, count);
        var angles = new List<float> { arc.Start, arc.End };
        for (int i = (int)MathF.Ceiling(arc.Start / 90); i * 90 <= arc.End; i++) angles.Add(i * 90);
        var points = angles.SelectMany(a => new[] { PaletteGeometry.Point(arc.Inner, a), PaletteGeometry.Point(arc.Outer, a) }).ToArray();
        float x = points.Min(p => p.X), y = points.Min(p => p.Y);
        return new(CentreX + x * Unit, CentreY + y * Unit, (points.Max(p => p.X) - x) * Unit, (points.Max(p => p.Y) - y) * Unit);
    }
    public ShaperRect Pill(int index, int count) => new(width / 2 - (count * 146 + (count - 1) * 10) * HudUnit / 2 + index * 156 * HudUnit,
        height - 290 * HudUnit, 146 * HudUnit, 36 * HudUnit);
    public ShaperRect Card(float unitsWidth, float unitsHeight) => new(width / 2 - unitsWidth * HudUnit / 2,
        height / 2 - unitsHeight * HudUnit / 2, unitsWidth * HudUnit, unitsHeight * HudUnit);

    public (ShaperRect Card, ShaperRect Flyout) Options(float cardWidth, float cardHeight, bool flyout)
    {
        if (!flyout) return (Card(cardWidth, cardHeight), default);
        float u = Math.Min(HudUnit, width / (cardWidth + 476 + 72));
        float left = width / 2 - (cardWidth + 500) * u / 2;
        return (new(left + 500 * u, height / 2 - cardHeight * u / 2, cardWidth * u, cardHeight * u),
            new(left, height / 2 - 260 * u, 476 * u, 520 * u));
    }
}
