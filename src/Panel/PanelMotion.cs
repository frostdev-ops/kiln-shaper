using Kiln;
using KilnShaper.Client;

namespace KilnShaper.Panel;

/// <summary>Every look-and-feel number of the tool ring, the tool strip and the mode badge, in one place, so in-game feedback
/// is a quick change. Lengths are UI units (one pixel at 1920 × 1080), times monotonic milliseconds.</summary>
internal static class RingLook
{
    // Opening: the ring grows from OpenFromScale with a small overshoot, its sectors appear one after another clockwise from
    // the top, and the centre's words come last.
    public const float OpenFromScale = .9f, OpenOvershoot = 1.3f;
    public const long OpenScaleMs = 280, SectorStaggerMs = 18, SectorRevealMs = 150, CentreDelayMs = 140;
    /// <summary>A sector's band grows outward from this share of its depth as it appears.</summary>
    public const float SectorRevealFrom = .55f;

    // Closing: quick and without a pop. A pick contracts the ring toward the chosen sector while that sector flashes.
    public const long CloseMs = 120, PickCloseMs = 240, PickFlashMs = 300;
    public const float CloseToScale = .95f, PickCloseScale = .9f, PickShiftUnits = 28;
    /// <summary>The chosen sector stays fully visible for this share of the pick's close before it fades.</summary>
    public const float PickHold = .4f;

    // Hover: the sector under the pointer pops outward and its icon grows; a gold arc sweeps along its edge; the others dim.
    public const long PopMs = 220;
    public const float PopUnits = 12, PopOvershoot = 2f, HoverIconScale = 1.1f, HoverDim = .3f;
    // The needle from the centre toward the pointer.
    public const long NeedleMs = 60;
    public const float NeedleUnits = 13, NeedleTip = PaletteGeometry.InnerRadius - 1, NeedleHalfDegrees = 9, NeedleLeast = .3f;

    /// <summary>How far a pressed (picked) sector sinks in.</summary>
    public const float PressUnits = 8;

    // The outer tool band.
    public const long TileStaggerMs = 24, TileRevealMs = 160;
    public const float TileRiseUnits = 18, TileLiftUnits = 8, TilePressUnits = 8;

    /// <summary>A click on the band this soon after a group opened or closed, with the pointer still within
    /// <see cref="GroupClickSlopPixels"/> of where it was, is ignored: the second click of a double click on a group would
    /// otherwise pick the tool that has just appeared under the pointer. A pointer that moved on is a real, fast pick.</summary>
    public const long GroupClickGuardMs = 350;
    public const float GroupClickSlopPixels = 8;

    /// <summary>The centre's words slide this far up as they change.</summary>
    public const float CentreSlideUnits = 8;

    // The tool strip.
    public const long StripEnterMs = 200, StripExitMs = 160, StripSweepMs = 560, ResultFlashMs = 900;
    /// <summary>The strip's spinner and refusal shake: the same beats as the card's status chip.</summary>
    public const long SpinMs = ShaperUiMotion.SpinMs, ShakeMs = ShaperUiMotion.ShakeMs;
    public const float StripSlideUnits = 26, StripShakeUnits = 4, StripTitleSlideUnits = 12;

    // The mode badge.
    public const long BadgeEnterMs = 320, BadgeExitMs = 200, BadgeGapMs = 250;
    public const float BadgeSlideUnits = 16, BadgeTextSlideUnits = 8;

    /// <summary>0 → 1 over <paramref name="duration"/> from <paramref name="start"/>, unshaped (clamped).</summary>
    public static float Linear(long now, long start, long duration) =>
        Math.Clamp((float)((double)(now - start) / Math.Max(1, duration)), 0, 1);
}

/// <summary>Like <see cref="UiTween"/>, but a rising target overshoots and settles (a pop); a falling one settles plainly.</summary>
internal sealed class PopTween
{
    private float from;
    private long start, duration = 1;
    public float Target { get; private set; }
    public float At(long now)
    {
        float t = RingLook.Linear(now, start, duration);
        return from + (Target - from) * (Target > from ? ShaperUiMotion.EaseOutBack(t, RingLook.PopOvershoot) : ShaperUiMotion.Ease(t));
    }
    public void To(float target, long now, long milliseconds)
    {
        if (target == Target) return;
        from = At(now); Target = target; start = now; duration = milliseconds;
    }
}

/// <summary>The ring's whole-picture motion at one moment: <see cref="Alpha"/> for everything, <see cref="Scale"/> and the shift
/// (UI units) of the drawn ring, <see cref="CentreAlpha"/> for the centre's words, and the chosen sector or tile of a pick
/// (<see cref="Chosen"/> alpha, <see cref="Press"/> 0..1 and <see cref="Flash"/> 0..1..0). Drawing only.</summary>
internal readonly record struct RingFrame(float Alpha, float Scale, float ShiftX, float ShiftY, float CentreAlpha,
    float Chosen, float Press, float Flash, int ChosenSector, int ChosenTile, bool Closing);

/// <summary>Visual state only. PaletteGeometry always hit-tests the final layout, even during a fast flick's first frame:
/// nothing here moves where a sector or a tool is for the pointer, only where it is drawn.</summary>
internal sealed class PanelMotion
{
    /// <summary>The most tiles any band shows (RingBands: a section's tools, its groups, or a group's tools and Back).</summary>
    public static readonly int MaxTiles = RingBands.MaxTiles;
    public UiTween Open { get; } = new();
    public UiTween Strip { get; } = new();
    public UiTween ArcReveal { get; } = new();
    public UiTween ArcAngle { get; } = new(-90);
    public UiTween ArcCount { get; } = new(6);
    /// <summary>The band's tile width in degrees: a tool's, or a group's (wider).</summary>
    public UiTween ArcDegrees { get; } = new(PaletteGeometry.ToolDegrees);
    public UiTween[] Slice { get; } = Enumerable.Range(0, 8).Select(_ => new UiTween()).ToArray();
    public UiTween[] Contents { get; } = Enumerable.Range(0, 8).Select(_ => new UiTween()).ToArray();
    /// <summary>Each sector's hover pop (overshoots as it rises).</summary>
    public PopTween[] Pop { get; } = Enumerable.Range(0, 8).Select(_ => new PopTween()).ToArray();
    /// <summary>1 while any sector is hovered: the others dim.</summary>
    public UiTween AnyHover { get; } = new();
    public UiTween[] TileFocus { get; } = Enumerable.Range(0, MaxTiles).Select(_ => new UiTween()).ToArray();
    public UiTween[] TileReady { get; } = Enumerable.Range(0, MaxTiles).Select(_ => new UiTween()).ToArray();
    public UiTween NeedleAngle { get; } = new(-90);
    public UiTween NeedleShow { get; } = new();
    public UiTween Meter { get; } = new();
    public UiTextMotion StripTitle { get; } = new();
    public UiTextMotion StripSettings { get; } = new();
    private bool hadArc, wasOpen;
    private int arcTarget = -1;
    // The level each section's band last showed while it was the one open (its open group, or -1), so a band fading out
    // keeps its words.
    private readonly int[] levels = [-1, -1, -1, -1, -1, -1, -1, -1];
    /// <summary>The level section <paramref name="sector"/>'s band shows (or last showed): its open group, or -1.</summary>
    public int Level(int sector) => sector is >= 0 and < PaletteGeometry.Sectors ? levels[sector] : -1;
    private float closeFrom, closeScaleFrom = 1;
    private long pickSeen;
    private PaletteHover lastHover = PaletteHover.None;

    /// <summary>When the ring last opened and closed, and when the band's current job started to unfold (0: never).</summary>
    public long OpenedAt { get; private set; }
    public long ClosedAt { get; private set; }
    public long FanShownAt { get; private set; }
    /// <summary>The job whose tools the band shows (or last showed), -1 none.</summary>
    public int FanSector => arcTarget;
    /// <summary>The pick that closed the ring: when, and which sector and tool (-1 none).</summary>
    public long PickAt { get; private set; }
    public int PickSector { get; private set; } = -1;
    public int PickTile { get; private set; } = -1;
    /// <summary>Whether the ring shows anything at <paramref name="now"/>: open, or still playing its close (a pick's chosen
    /// tool stays until the very end of it, so this follows the close's own length, not <see cref="Open"/>).</summary>
    public bool Visible(long now) => wasOpen || ClosedAt > 0 && now - ClosedAt < ClosingMs;
    private long ClosingMs => PickSector >= 0 && PickAt >= OpenedAt && PickAt > 0 ? RingLook.PickCloseMs : RingLook.CloseMs;

    /// <summary>The whole opening choreography's length, after which a reopening during the close shows everything at once.</summary>
    public static long Choreography => Math.Max(RingLook.OpenScaleMs,
        Math.Max(RingLook.CentreDelayMs + ShaperUiMotion.TextMs, 7 * RingLook.SectorStaggerMs + RingLook.SectorRevealMs));

    /// <param name="group">The open group of <paramref name="hover"/>'s section (PaletteGesture.BandGroup), or -1.</param>
    public void Update(long now, bool open, PaletteHover hover, bool strip, int group = -1)
    {
        if (open && !wasOpen)
        {
            // Reopened while still fading out: keep what is visible rather than restart from nothing.
            OpenedAt = Visible(now) ? now - Choreography : now;
            PickAt = 0; PickSector = PickTile = -1;
        }
        else if (!open && wasOpen)
        {
            closeFrom = Open.At(now); closeScaleFrom = OpenScale(now); ClosedAt = now;
        }
        wasOpen = open;
        if (open) lastHover = hover;
        Open.To(open ? 1 : 0, now, open ? ShaperUiMotion.OpenMs : RingLook.PickCloseMs);
        Strip.To(strip ? 1 : 0, now, strip ? RingLook.StripEnterMs : RingLook.StripExitMs);
        int sector = open ? hover.Sector : -1;
        int level = RingBands.Level(sector, group), count = sector >= 0 ? RingBands.Count(sector, level) : 0;
        bool levelChanged = sector >= 0 && levels[sector] != level;
        if (sector >= 0) levels[sector] = level;
        for (int i = 0; i < 8; i++)
        {
            Slice[i].To(sector == i ? 1 : 0, now);
            Pop[i].To(sector == i ? 1 : 0, now, RingLook.PopMs);
            Contents[i].To(sector == i && count > 0 ? 1 : 0, now, ShaperUiMotion.ArcMs);
        }
        AnyHover.To(sector >= 0 ? 1 : 0, now);
        if (count > 0)
        {
            float angle = PaletteGeometry.SectorDegrees(sector), degrees = RingBands.Degrees(sector, level);
            // Invisible state can be seeded without a visible pop; all subsequent moves retarget from the current angle.
            if (!hadArc || ArcReveal.At(now) < .001f) { ArcAngle.Snap(angle); ArcCount.Snap(count); ArcDegrees.Snap(degrees); FanShownAt = now; }
            else if (arcTarget != sector)
            {
                ArcAngle.To(ShaperUiMotion.NearestAngle(ArcAngle.At(now), angle), now, ShaperUiMotion.ArcMs); ArcCount.To(count, now, ShaperUiMotion.ArcMs);
                ArcDegrees.To(degrees, now, ShaperUiMotion.ArcMs);
                FanShownAt = now;
            }
            else if (levelChanged)
            {
                // A group opened or closed: the new level's tiles take the band's place and unfold again, staggered.
                ArcCount.Snap(count); ArcDegrees.Snap(degrees); FanShownAt = now;
            }
            hadArc = true; arcTarget = sector;
        }
        ArcReveal.To(count > 0 ? 1 : 0, now, ShaperUiMotion.ArcMs);
    }

    /// <summary>Notes the pick that closes the ring, from the panel's signals: the chosen variant's sector and tool, else the
    /// last hover. Never delays the pick itself: this only shapes the close that follows it.</summary>
    public void Chosen(UiSignals signals, long now)
    {
        long picked = signals.At(UiSignal.ToolPicked), at = Math.Max(picked, signals.At(UiSignal.ToolArmed));
        if (at <= 0 || at == pickSeen || OpenedAt == 0 || at < OpenedAt || at > now) return;
        pickSeen = at;
        int sector = -1, tile = -1;
        if (picked >= OpenedAt && signals.Text(UiSignal.ToolPicked) is { } id)
        {
            (sector, tile) = Locate(id);
            // The tile showing that tool in the band as it was: its own, or its group's while the groups showed.
            if (sector >= 0) tile = RingBands.TileOf(sector, Level(sector), tile);
        }
        if (sector < 0) (sector, tile) = (lastHover.Sector, lastHover.Tile);
        if (sector < 0) return;
        PickAt = at; PickSector = sector; PickTile = tile;
    }

    /// <summary>The ring sector and tool (an index into its Fan) of variant <paramref name="id"/>, or (-1, -1).</summary>
    public static (int Sector, int Tile) Locate(string id)
    {
        for (int s = 0; s < ShaperJobs.Ring.Count; s++)
        {
            var fan = ShaperJobs.Ring[s].Fan;
            for (int i = 0; i < fan.Count; i++) if (fan[i].Id == id) return (s, i);
        }
        return (-1, -1);
    }

    /// <summary>The opening's scale: from <see cref="RingLook.OpenFromScale"/> to 1 with a small overshoot.</summary>
    public float OpenScale(long now) => RingLook.OpenFromScale + (1 - RingLook.OpenFromScale) *
        ShaperUiMotion.EaseOutBack(RingLook.Linear(now, OpenedAt, RingLook.OpenScaleMs), RingLook.OpenOvershoot);

    /// <summary>Sector <paramref name="sector"/>'s share of its opening reveal (staggered clockwise from the top); 1 once open
    /// and while closing.</summary>
    public float SectorReveal(int sector, long now) => !wasOpen ? 1 :
        ShaperUiMotion.Ease(RingLook.Linear(now, OpenedAt + sector * RingLook.SectorStaggerMs, RingLook.SectorRevealMs));

    /// <summary>Tool <paramref name="tile"/>'s share of its band's reveal, staggered along the arc.</summary>
    public float TileReveal(int tile, long now) =>
        ShaperUiMotion.Ease(RingLook.Linear(now, FanShownAt + tile * RingLook.TileStaggerMs, RingLook.TileRevealMs));

    /// <summary>The ring's whole-picture motion at <paramref name="now"/>.</summary>
    public RingFrame Ring(long now)
    {
        if (wasOpen)
        {
            float alpha = Open.At(now);
            float centre = alpha * ShaperUiMotion.Ease(RingLook.Linear(now, OpenedAt + RingLook.CentreDelayMs, ShaperUiMotion.TextMs));
            return new(alpha, OpenScale(now), 0, 0, centre, alpha, 0, 0, -1, -1, false);
        }
        bool picked = PickSector >= 0 && PickAt >= OpenedAt && PickAt > 0;
        float t = RingLook.Linear(now, ClosedAt, ClosingMs), k = ShaperUiMotion.Ease(t);
        float fade = closeFrom * (1 - t * t); // accelerates away: never a pop at the end
        float scale = closeScaleFrom + ((picked ? RingLook.PickCloseScale : RingLook.CloseToScale) - closeScaleFrom) * k;
        if (!picked) return new(fade, scale, 0, 0, fade, fade, 0, 0, -1, -1, true);
        float degrees = PickTile >= 0 && PickTile < RingBands.Count(PickSector, Level(PickSector))
            ? RingBands.Arc(PickSector, Level(PickSector), PickTile).CentreDegrees
            : PaletteGeometry.SectorDegrees(PickSector);
        var (x, y) = PaletteGeometry.Point(RingLook.PickShiftUnits * k, degrees);
        // Held, then fading faster and faster: always at least as visible as the rest of the ring.
        float late = Math.Max(0, (t - RingLook.PickHold) / (1 - RingLook.PickHold));
        float chosen = closeFrom * (1 - late * late);
        return new(fade, scale, x, y, fade, chosen, ShaperUiMotion.Since(now, PickAt, ShaperUiMotion.PressMs),
            ShaperUiMotion.Pulse(now, PickAt, RingLook.PickFlashMs), PickSector, PickTile, true);
    }

    public static Color Fade(Color c, float alpha) => new(c.R, c.G, c.B, (byte)Math.Clamp(c.A * alpha, 0, 255));
    public static Color Mix(Color a, Color b, float t) => new((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t),
        (byte)(a.B + (b.B - a.B) * t), (byte)(a.A + (b.A - a.A) * t));
}

/// <summary>What the tool strip's small light shows: the preview being built, ready for Enter, or an edit being placed.</summary>
internal enum StripStatus { Idle, Building, Ready, Applying }

/// <summary>The tool strip's state light, from the panel's preview phase, its job and its signals. Pure. It follows the same
/// rules as the card's status chip (<see cref="PanelStatus.Choose"/>): "ready" only when Enter would really place it, and a
/// result's flash ends when a newer preview starts building.</summary>
internal static class StripLight
{
    /// <param name="phase">The panel's preview phase.</param>
    /// <param name="jobActive">An edit is being placed.</param>
    /// <param name="readyUsable">A ready preview may be placed now (not out of date, not a blocked site fit).</param>
    public static StripStatus Status(PreviewPhase phase, bool jobActive, bool readyUsable = true) =>
        jobActive || phase == PreviewPhase.Applying ? StripStatus.Applying
        : phase == PreviewPhase.Loading ? StripStatus.Building
        : phase == PreviewPhase.Ready && readyUsable ? StripStatus.Ready : StripStatus.Idle;

    /// <summary>The newest result flash showing at <paramref name="now"/> (Applied or Refused) and its 0..1..0 pulse; null when
    /// none is showing or a newer preview has started building since.</summary>
    public static (UiSignal Signal, float Pulse, long At)? Result(UiSignals signals, long now)
    {
        if (signals.Latest(UiSignal.Applied, UiSignal.Refused) is not { } latest) return null;
        long at = signals.At(latest);
        if (signals.At(UiSignal.PreviewBuilding) > at) return null;
        float pulse = ShaperUiMotion.Pulse(now, at, RingLook.ResultFlashMs);
        return pulse > 0 ? (latest, pulse, at) : null;
    }

    /// <summary>When the strip's gold sweep last started: a tool picked or armed, or the strip's title changed.</summary>
    public static long SweepAt(UiSignals signals, long titleChangedAt) =>
        Math.Max(titleChangedAt, Math.Max(signals.At(UiSignal.ToolPicked), signals.At(UiSignal.ToolArmed)));
}
