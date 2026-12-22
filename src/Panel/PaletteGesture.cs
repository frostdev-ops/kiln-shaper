namespace KilnShaper.Panel;

/// <summary>Where the pointer is over the tool ring: a sector (0..7, clockwise from the top; -1 none) and a tile of that
/// sector's full tool band (-1 none).</summary>
public readonly record struct PaletteHover(int Sector, int Tile)
{
    public static PaletteHover None { get; } = new(-1, -1);
    /// <summary>The parent stays open across a tool-band gap, but the gap itself never activates its first tool.</summary>
    public bool ToolGap { get; init; }
}

/// <summary>The ring's maths in UI units (one unit = one pixel at 1920 × 1080), relative to the ring's centre (the
/// crosshair), y down as on screen. Pure: the panel scales the pointer and draws with it, tests check it.</summary>
public static class PaletteGeometry
{
    public const int Sectors = 8;
    /// <summary>The ring band and the centre's dead zone.</summary>
    public const float InnerRadius = 104, OuterRadius = 252, DeadZone = 30;
    /// <summary>A concentric outer band. All variants keep the same wedge size, with two-degree gaps (over 9 units at the inner edge).
    /// Unlike square tiles on an arc, these curved sectors cannot overlap each other or the inner ring.</summary>
    public const float ToolInnerRadius = 276, ToolOuterRadius = 378, ToolDegrees = 26, ToolGapDegrees = 2;
    public const float ToolRadius = (ToolInnerRadius + ToolOuterRadius) / 2;

    public static PaletteArc TileArc(int sector, int tile, float count) =>
        AnimatedTileArc(SectorDegrees(sector), tile, count, 1, GroupOffset(sector, tile, count));

    /// <summary>Four extra degrees between a job's groups; keep the complete band centred on its slice.</summary>
    public static float GroupOffset(int sector, int tile, float count)
    {
        // Read every frame for every tool while the band animates: the splits are worked out once (the jobs never change).
        var splits = groupSplits ??= ShaperJobs.Ring.Select(j =>
            j.Variants.TakeWhile(v => v.Group == j.Variants.FirstOrDefault()?.Group).Count()).ToArray();
        int split = splits[sector], variants = ShaperJobs.Ring[sector].Variants.Count;
        return split > 0 && split < count && split < variants ? (tile < split ? -2 : 2) : 0;
    }
    private static int[]? groupSplits;

    /// <summary>Visual unfolding only. Hit-testing always uses TileArc with reveal=1.</summary>
    public static PaletteArc AnimatedTileArc(float centreDegrees, int tile, float count, float reveal, float groupOffset = 0) =>
        BandArc(centreDegrees, tile, count, ToolDegrees, reveal, groupOffset);

    /// <summary>Tile <paramref name="tile"/> of a band of <paramref name="count"/> tiles <paramref name="degrees"/> wide each
    /// (two-degree gaps), centred on <paramref name="centreDegrees"/>, at <paramref name="reveal"/> of its unfolding. Every
    /// band (tools, groups, a group's tools: <see cref="RingBands"/>) sits on the same radii.</summary>
    public static PaletteArc BandArc(float centreDegrees, int tile, float count, float degrees, float reveal, float offset = 0) =>
        new(centreDegrees + ((tile - (count - 1) / 2) * (degrees + ToolGapDegrees) + offset) * reveal,
            degrees * reveal, ToolInnerRadius, ToolOuterRadius);

    public static (float X, float Y) Point(float radius, float degrees) =>
        (radius * MathF.Cos(degrees * MathF.PI / 180), radius * MathF.Sin(degrees * MathF.PI / 180));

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

    /// <summary>Tool centres on the outer band, centred around their job's slice.</summary>
    public static (float X, float Y) TileCentre(int sector, int tile, int count) => Point(ToolRadius, TileArc(sector, tile, count).CentreDegrees);

    /// <summary>The fan tile of <paramref name="sector"/> under the pointer, or -1.</summary>
    public static int TileAt(float dx, float dy, int sector, int count)
    {
        if (sector is < 0 or >= Sectors) return -1;
        for (int i = 0; i < count; i++)
            if (TileArc(sector, i, count).Contains(dx, dy)) return i;
        return -1;
    }

    /// <summary>The hover for a pointer offset. Only a pointer really over a wedge chooses: the ring's band, or a tool
    /// of the band outside it. The centre disc is a dead zone, as in Kiln's own wheel, so a hold released there cancels;
    /// a pointer far past the tools (the screen's edge, another monitor) chooses nothing either. The open job stays
    /// selected outside the ring, including the gutter and the outer band's gaps.</summary>
    public static PaletteHover Resolve(float dx, float dy, int openSector, Func<int, int> fanCount) =>
        Resolve(dx, dy, openSector, (sector, x, y) => TileAt(x, y, sector, fanCount(sector)));

    /// <inheritdoc cref="Resolve(float, float, int, Func{int, int})"/>
    /// <param name="tileAt">The tile of a section's band (as it shows now: <see cref="RingBands.TileAt"/>) under a point, or -1.</param>
    public static PaletteHover Resolve(float dx, float dy, int openSector, Func<int, float, float, int> tileAt)
    {
        float distance = dx * dx + dy * dy;
        if (!float.IsFinite(distance) || distance < InnerRadius * InnerRadius) return PaletteHover.None;
        bool outside = distance > OuterRadius * OuterRadius;
        // Keep the job while crossing the gutter or the gaps between its tools. Return to the ring to change jobs.
        if (outside && openSector >= 0) return Outside(openSector);
        int sector = SectorAt(dx, dy);
        if (sector < 0) return PaletteHover.None;
        if (!outside) return new(sector, -1);
        // A fast flick straight onto a tool still picks it (final hit regions); anywhere else outside is nobody's choice.
        int tile = tileAt(sector, dx, dy);
        return tile >= 0 ? new(sector, tile) : PaletteHover.None;

        PaletteHover Outside(int parent)
        {
            int tile = tileAt(parent, dx, dy);
            return new(parent, tile) { ToolGap = tile < 0 };
        }
    }
}

/// <summary>A tool's actual annular hit region, independent of animation.</summary>
public readonly record struct PaletteArc(float CentreDegrees, float SweepDegrees, float Inner, float Outer)
{
    public float Start => CentreDegrees - SweepDegrees / 2;
    public float End => CentreDegrees + SweepDegrees / 2;
    public bool Contains(float x, float y)
    {
        float radius = MathF.Sqrt(x * x + y * y);
        float angle = MathF.Atan2(y, x) * 180 / MathF.PI;
        float delta = ((angle - CentreDegrees) % 360 + 540) % 360 - 180;
        return float.IsFinite(radius) && radius >= Inner && radius <= Outer && MathF.Abs(delta) <= SweepDegrees / 2;
    }
}

public enum PaletteMode { Closed, Held, Browsing }
/// <summary>What a gesture did. <see cref="OpenGroup"/> (Tile: the group) and <see cref="GroupBack"/> change the band and keep the
/// ring open for clicks.</summary>
public enum PaletteOutcome { None, Opened, Pick, OpenCard, Stay, Cancel, Close, OpenGroup, GroupBack }
public readonly record struct PaletteResult(PaletteOutcome Outcome, int Sector = -1, int Tile = -1);

/// <summary>Hold Tab: the ring opens; release over a sector picks its hovered tile (or its first variant); a tap (released
/// within <see cref="TapMs"/> over nothing) keeps it open for clicks; a long hold released in the middle cancels.
/// Mirrors Kiln's own wheel (UiWheel HoldKey). Times are milliseconds from the caller's clock.
/// A busy section's band (1.7.0, <see cref="RingBands"/>) shows its groups: releasing over a group or clicking it opens it
/// (its tools take the band's place and the ring stays open for clicks); its Back tile, Esc or pad B go back to the groups.
/// A hover's <see cref="PaletteHover.Tile"/> is a tile of the band as it shows now; a pick's
/// <see cref="PaletteResult.Tile"/> is always the tool (an index into the job's Fan).</summary>
public sealed class PaletteGesture
{
    public const long TapMs = 300;
    private long openedAt;
    public PaletteMode Mode { get; private set; }
    /// <summary>Counts the ring's openings, so the pointer gate (<see cref="RingPointer"/>) knows a new one began.</summary>
    public int Opening { get; private set; }
    public PaletteHover Hover { get; private set; } = PaletteHover.None;
    public bool Open => Mode != PaletteMode.Closed;
    /// <summary>The open group of <see cref="GroupSector"/>'s band, or -1 (every band shows its first level).</summary>
    public int Group { get; private set; } = -1;
    public int GroupSector { get; private set; } = -1;
    /// <summary>The level section <paramref name="sector"/>'s band shows now: its open group, or -1.</summary>
    public int BandGroup(int sector) => sector >= 0 && sector == GroupSector ? Group : -1;

    public PaletteResult TabDown(long now)
    {
        switch (Mode)
        {
            case PaletteMode.Closed: Mode = PaletteMode.Held; openedAt = now; Hover = PaletteHover.None; CloseGroup(); Opening++; return new(PaletteOutcome.Opened);
            case PaletteMode.Browsing: Reset(); return new(PaletteOutcome.Close);
            default: return new(PaletteOutcome.None);
        }
    }

    /// <summary>Opens the ring for clicks (the card's tool button).</summary>
    public void Browse() { if (Mode == PaletteMode.Closed) { Opening++; CloseGroup(); } Mode = PaletteMode.Browsing; Hover = PaletteHover.None; }

    /// <summary>The pointer moved. Pointing at another section closes the open group (that band shows its first level again);
    /// pointing back at the group's own section keeps it, so a stick that always points at the section keeps it too.</summary>
    public void Move(PaletteHover hover)
    {
        if (Mode == PaletteMode.Closed) return;
        if (hover.Sector >= 0 && hover.Sector != GroupSector) CloseGroup();
        Hover = hover;
    }

    /// <summary>The wheel or a shoulder button: the highlight moves <paramref name="steps"/> tiles along the pointed section's
    /// band (around its end). False when no section is pointed at.</summary>
    public bool Step(int steps)
    {
        if (Mode == PaletteMode.Closed || Hover.Sector < 0 || steps == 0) return false;
        int sector = Hover.Sector, group = BandGroup(sector);
        if (RingBands.Count(sector, group) == 0) return false;
        Hover = new(sector, RingBands.Step(sector, group, Hover.ToolGap ? -1 : Hover.Tile, steps));
        return true;
    }

    /// <summary>Esc or pad B with a group open: back to the section's groups (the ring stays open). False when no group is open.</summary>
    public bool Back()
    {
        if (Mode == PaletteMode.Closed || Group < 0) return false;
        int sector = GroupSector;
        CloseGroup();
        if (Hover.Sector == sector) Hover = new(sector, -1);
        return true;
    }

    public PaletteResult TabUp(long now)
    {
        if (Mode != PaletteMode.Held) return new(PaletteOutcome.None);
        if (Hover.ToolGap) { Reset(); return new(PaletteOutcome.Cancel); }
        if (Hover.Sector >= 0 && Hover.Tile >= 0) return Activate(Hover);
        if (Hover.Sector >= 0)
        {
            var pick = new PaletteResult(PaletteOutcome.Pick, Hover.Sector, 0);
            Reset(); return pick;
        }
        if (now - openedAt < TapMs) { Mode = PaletteMode.Browsing; return new(PaletteOutcome.Stay); }
        Reset(); return new(PaletteOutcome.Cancel);
    }

    /// <summary>A click while the ring is open: a tile picks it, a sector opens its card, the middle does nothing.</summary>
    public PaletteResult Click(PaletteHover at)
    {
        if (Mode == PaletteMode.Closed || at.Sector < 0 || at.ToolGap) return new(PaletteOutcome.None);
        if (at.Tile >= 0) return Activate(at);
        Reset();
        return new(PaletteOutcome.OpenCard, at.Sector);
    }

    // A band tile chosen (released over, clicked, or A on it): a tool picks and closes; a group opens and the Back tile goes
    // back, and both keep the ring open for clicks.
    private PaletteResult Activate(PaletteHover at)
    {
        var tile = RingBands.Tile(at.Sector, BandGroup(at.Sector), at.Tile);
        switch (tile.Kind)
        {
            case BandTileKind.Group:
                Mode = PaletteMode.Browsing; GroupSector = at.Sector; Group = tile.Index; Hover = new(at.Sector, -1);
                return new(PaletteOutcome.OpenGroup, at.Sector, tile.Index);
            case BandTileKind.Back:
                Mode = PaletteMode.Browsing; CloseGroup(); Hover = new(at.Sector, -1);
                return new(PaletteOutcome.GroupBack, at.Sector);
            case BandTileKind.Tool:
                Reset();
                return new(PaletteOutcome.Pick, at.Sector, tile.Index);
            default:
                // A tile index past the band (an older hover): the section's first tool, as a release over the section.
                Reset();
                return new(PaletteOutcome.Pick, at.Sector, 0);
        }
    }

    public PaletteResult Escape()
    {
        if (Mode == PaletteMode.Closed) return new(PaletteOutcome.None);
        Reset(); return new(PaletteOutcome.Cancel);
    }

    private void Reset() { Mode = PaletteMode.Closed; Hover = PaletteHover.None; CloseGroup(); }
    private void CloseGroup() { Group = -1; GroupSector = -1; }
}

/// <summary>The mouse pointer as the ring may use it. Where the pointer happens to be as the ring opens is nobody's choice:
/// the game keeps the cursor wherever it last put it for mouse look (with two monitors that can be the game window's edge),
/// and neither Shaper nor Kiln moves the system cursor (Kiln's wheel doesn't either). So the ring ignores that first spot
/// until the pointer moves away from it or clicks; only then does it steer the highlight. Pixels of the overlay.</summary>
public sealed class RingPointer
{
    /// <summary>How far (pixels) the pointer must move from where it was when the ring opened.</summary>
    public const float MovePixels = 3;
    private int opening = -1;
    private System.Numerics.Vector2? start;
    private bool moved;

    /// <summary>The pointer to steer with, or null while it still rests where it was when ring opening
    /// <paramref name="ringOpening"/> began. A click (<paramref name="pressed"/>) is a real use of the pointer.</summary>
    public System.Numerics.Vector2? Follow(int ringOpening, System.Numerics.Vector2? pointer, bool pressed = false)
    {
        if (ringOpening != opening) { opening = ringOpening; start = null; moved = false; }
        if (pointer is not { } p || !float.IsFinite(p.X) || !float.IsFinite(p.Y)) return null;
        if (moved) return p;
        if (start is not { } s) { start = p; if (!pressed) return null; }
        else if (!pressed && System.Numerics.Vector2.DistanceSquared(p, s) <= MovePixels * MovePixels) return null;
        moved = true;
        return p;
    }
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

public enum PanelBack { CloseFlyout, ClosePalette, CloseMore, Disarm, DropPreview, ClosePanel, CloseGroup }

/// <summary>Esc inside the panel steps back one level: the material picker, the ring's open group, the ring, the More options
/// fold, an armed tool, the preview, then the panel itself.</summary>
public static class PanelEscape
{
    public static PanelBack Step(bool flyout, bool palette, bool more, bool armed, bool preview, bool group = false) =>
        flyout ? PanelBack.CloseFlyout : palette && group ? PanelBack.CloseGroup : palette ? PanelBack.ClosePalette : more ? PanelBack.CloseMore
        : armed ? PanelBack.Disarm : preview ? PanelBack.DropPreview : PanelBack.ClosePanel;

    /// <summary>The footer's Esc button: what the next Esc does (panel-fix).</summary>
    public static string Label(PanelBack step) => step switch
    {
        PanelBack.CloseFlyout => ShaperLocale.Get("panel.footer.esc.close_picker", ShaperLocale.Key("back")),
        PanelBack.CloseGroup => ShaperLocale.Get("panel.footer.esc.groups", ShaperLocale.Key("back")),
        PanelBack.ClosePalette => ShaperLocale.Get("panel.footer.esc.close_tools", ShaperLocale.Key("back")),
        PanelBack.CloseMore => ShaperLocale.Get("panel.footer.esc.fewer_options", ShaperLocale.Key("back")),
        PanelBack.Disarm => ShaperLocale.Get("panel.footer.esc.put_tool_away", ShaperLocale.Key("back")),
        PanelBack.DropPreview => ShaperLocale.Get("panel.footer.esc.drop_preview", ShaperLocale.Key("back")),
        _ => ShaperLocale.Get("panel.footer.esc.close", ShaperLocale.Key("back")),
    };

    /// <summary>The same in few words, for a footer row that is too wide for them all.</summary>
    public static string ShortLabel(PanelBack step) => step switch
    {
        PanelBack.CloseFlyout or PanelBack.ClosePalette or PanelBack.ClosePanel => ShaperLocale.Get("panel.footer.esc_short.close", ShaperLocale.Key("back")),
        PanelBack.CloseGroup => ShaperLocale.Get("panel.footer.esc_short.groups", ShaperLocale.Key("back")),
        PanelBack.CloseMore => ShaperLocale.Get("panel.footer.esc_short.fewer", ShaperLocale.Key("back")),
        PanelBack.Disarm => ShaperLocale.Get("panel.footer.esc_short.put_away", ShaperLocale.Key("back")),
        PanelBack.DropPreview => ShaperLocale.Get("panel.footer.esc_short.drop", ShaperLocale.Key("back")),
        _ => ShaperLocale.Get("panel.footer.esc_short.close", ShaperLocale.Key("back")),
    };

    /// <summary>The toast after Esc did <paramref name="step"/> (panel-fix); <paramref name="panelCloses"/>: closing the ring
    /// closed the panel too (no job behind it).</summary>
    public static string Done(PanelBack step, bool panelCloses = false) => step switch
    {
        PanelBack.CloseFlyout => ShaperLocale.Get("toasts.escape.picker_closed"),
        PanelBack.CloseGroup => ShaperLocale.Get("toasts.escape.groups"),
        PanelBack.ClosePalette => panelCloses ? ShaperLocale.Get("toasts.escape.panel_closed") : ShaperLocale.Get("toasts.escape.ring_closed"),
        PanelBack.CloseMore => ShaperLocale.Get("toasts.escape.options_closed"),
        PanelBack.Disarm => ShaperLocale.Get("toasts.escape.tool_put_away"),
        PanelBack.DropPreview => ShaperLocale.Get("toasts.escape.preview_dropped"),
        _ => ShaperLocale.Get("toasts.escape.panel_closed"),
    };
}
