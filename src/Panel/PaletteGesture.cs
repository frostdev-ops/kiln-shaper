namespace KilnShaper.Panel;

/// <summary>Where the pointer is over the tool ring: a sector (0..7, clockwise from the top; -1 none) and a tile of that
/// sector's fan (-1 none). The fan's last tile is "More" when the job has more variants than fit.</summary>
public readonly record struct PaletteHover(int Sector, int Tile)
{
    public static PaletteHover None { get; } = new(-1, -1);
}

/// <summary>The ring's maths in UI units (one unit = one pixel at 1920 × 1080), relative to the ring's centre (the
/// crosshair), y down as on screen. Pure: the panel scales the pointer and draws with it, tests check it.</summary>
public static class PaletteGeometry
{
    public const int Sectors = 8;
    /// <summary>The ring band (DESIGN.md §2: r 104–252), the fan arc (r 362), and the centre's dead zone.</summary>
    public const float InnerRadius = 104, OuterRadius = 252, FanRadius = 362, DeadZone = 30;
    /// <summary>A fan tile's side and the angle between neighbouring tiles (≈ 110 units of arc at the fan radius).</summary>
    public const float TileSize = 100, FanStepDegrees = 17.5f;

    /// <summary>The centre angle of <paramref name="sector"/> in screen degrees (-90 = straight up, clockwise).</summary>
    public static float SectorDegrees(int sector) => -90f + 360f / Sectors * sector;

    /// <summary>The sector the pointer's direction points at (any distance past the dead zone), or -1.</summary>
    public static int SectorAt(float dx, float dy)
    {
        if (!float.IsFinite(dx) || !float.IsFinite(dy) || dx * dx + dy * dy < DeadZone * DeadZone) return -1;
        double degrees = Math.Atan2(dy, dx) * 180 / Math.PI + 90 + 180.0 / Sectors;
        degrees = (degrees % 360 + 360) % 360;
        return Math.Min(Sectors - 1, (int)(degrees / (360.0 / Sectors)));
    }

    /// <summary>The centre of tile <paramref name="tile"/> of <paramref name="count"/> on the fan arc of <paramref name="sector"/>.</summary>
    public static (float X, float Y) TileCentre(int sector, int tile, int count)
    {
        double degrees = SectorDegrees(sector) + (tile - (count - 1) / 2.0) * FanStepDegrees;
        double rad = degrees * Math.PI / 180;
        return ((float)(FanRadius * Math.Cos(rad)), (float)(FanRadius * Math.Sin(rad)));
    }

    /// <summary>The fan tile of <paramref name="sector"/> under the pointer, or -1.</summary>
    public static int TileAt(float dx, float dy, int sector, int count)
    {
        if (sector is < 0 or >= Sectors) return -1;
        const float half = TileSize / 2;
        for (int i = 0; i < count; i++)
        {
            var (x, y) = TileCentre(sector, i, count);
            if (MathF.Abs(dx - x) <= half && MathF.Abs(dy - y) <= half) return i;
        }
        return -1;
    }

    /// <summary>The hover for a pointer offset. The open sector's fan wins past the ring (its outer tiles lie beyond the
    /// sector's own edges); otherwise the direction decides, and a tile only counts on the decided sector's fan.</summary>
    public static PaletteHover Resolve(float dx, float dy, int openSector, Func<int, int> fanCount)
    {
        bool outside = dx * dx + dy * dy > OuterRadius * OuterRadius;
        if (outside && openSector >= 0 && TileAt(dx, dy, openSector, fanCount(openSector)) is var kept and >= 0) return new(openSector, kept);
        int sector = SectorAt(dx, dy);
        if (sector < 0) return PaletteHover.None;
        return new(sector, outside ? TileAt(dx, dy, sector, fanCount(sector)) : -1);
    }
}

public enum PaletteMode { Closed, Held, Browsing }
public enum PaletteOutcome { None, Opened, Pick, OpenCard, Stay, Cancel, Close }
public readonly record struct PaletteResult(PaletteOutcome Outcome, int Sector = -1, int Tile = -1);

/// <summary>Hold Tab: the ring opens; release over a sector picks its hovered tile (or its first variant); a tap (released
/// within <see cref="TapMs"/> over nothing) keeps it open for clicks; a long hold released in the middle cancels.
/// Mirrors Kiln's own wheel (UiWheel HoldKey). Times are milliseconds from the caller's clock.</summary>
public sealed class PaletteGesture
{
    public const long TapMs = 300;
    private long openedAt;
    public PaletteMode Mode { get; private set; }
    public PaletteHover Hover { get; private set; } = PaletteHover.None;
    public bool Open => Mode != PaletteMode.Closed;

    public PaletteResult TabDown(long now)
    {
        switch (Mode)
        {
            case PaletteMode.Closed: Mode = PaletteMode.Held; openedAt = now; Hover = PaletteHover.None; return new(PaletteOutcome.Opened);
            case PaletteMode.Browsing: Reset(); return new(PaletteOutcome.Close);
            default: return new(PaletteOutcome.None);
        }
    }

    /// <summary>Opens the ring for clicks (the card's tool button).</summary>
    public void Browse() { Mode = PaletteMode.Browsing; Hover = PaletteHover.None; }

    public void Move(PaletteHover hover) { if (Mode != PaletteMode.Closed) Hover = hover; }

    public PaletteResult TabUp(long now)
    {
        if (Mode != PaletteMode.Held) return new(PaletteOutcome.None);
        if (Hover.Sector >= 0)
        {
            var pick = new PaletteResult(PaletteOutcome.Pick, Hover.Sector, Math.Max(0, Hover.Tile));
            Reset(); return pick;
        }
        if (now - openedAt < TapMs) { Mode = PaletteMode.Browsing; return new(PaletteOutcome.Stay); }
        Reset(); return new(PaletteOutcome.Cancel);
    }

    /// <summary>A click while the ring is open: a tile picks it, a sector opens its card, the middle does nothing.</summary>
    public PaletteResult Click(PaletteHover at)
    {
        if (Mode == PaletteMode.Closed || at.Sector < 0) return new(PaletteOutcome.None);
        Reset();
        return at.Tile >= 0 ? new(PaletteOutcome.Pick, at.Sector, at.Tile) : new(PaletteOutcome.OpenCard, at.Sector);
    }

    public PaletteResult Escape()
    {
        if (Mode == PaletteMode.Closed) return new(PaletteOutcome.None);
        Reset(); return new(PaletteOutcome.Cancel);
    }

    private void Reset() { Mode = PaletteMode.Closed; Hover = PaletteHover.None; }
}

/// <summary>The preview builds by itself about <see cref="DelayMs"/> after the last change; each change restarts the wait,
/// so only the newest choice is sent (the server also keeps only the newest auto preview).</summary>
public sealed class PreviewDebounce
{
    public const long DelayMs = 250;
    private long changedAt;
    public bool Pending { get; private set; }
    public void Changed(long now) { Pending = true; changedAt = now; }
    public bool Due(long now) => Pending && now - changedAt >= DelayMs;
    public void Done() => Pending = false;
    public void Cancel() => Pending = false;
}

public enum PanelBack { CloseFlyout, ClosePalette, CloseMore, Disarm, DropPreview, ClosePanel }

/// <summary>Esc inside the panel steps back one level: the material picker, the ring, the More options fold, an armed
/// tool, the preview, then the panel itself.</summary>
public static class PanelEscape
{
    public static PanelBack Step(bool flyout, bool palette, bool more, bool armed, bool preview) =>
        flyout ? PanelBack.CloseFlyout : palette ? PanelBack.ClosePalette : more ? PanelBack.CloseMore
        : armed ? PanelBack.Disarm : preview ? PanelBack.DropPreview : PanelBack.ClosePanel;

    /// <summary>The footer's Esc button: what the next Esc does (panel-fix).</summary>
    public static string Label(PanelBack step) => step switch
    {
        PanelBack.CloseFlyout => "Esc · Close picker",
        PanelBack.ClosePalette => "Esc · Close tools",
        PanelBack.CloseMore => "Esc · Fewer options",
        PanelBack.Disarm => "Esc · Put tool away",
        PanelBack.DropPreview => "Esc · Drop preview",
        _ => "Esc · Close",
    };

    /// <summary>The toast after Esc did <paramref name="step"/> (panel-fix); <paramref name="panelCloses"/>: closing the ring
    /// closed the panel too (no job behind it).</summary>
    public static string Done(PanelBack step, bool panelCloses = false) => step switch
    {
        PanelBack.CloseFlyout => "Material picker closed",
        PanelBack.ClosePalette => panelCloses ? "Panel closed" : "Tool ring closed",
        PanelBack.CloseMore => "More options closed",
        PanelBack.Disarm => "Tool put away",
        PanelBack.DropPreview => "Preview dropped",
        _ => "Panel closed",
    };
}
