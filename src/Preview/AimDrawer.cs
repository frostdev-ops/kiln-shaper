using Kiln;
using KilnShaper.Client;
using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.Preview;

/// <summary>One frame's inputs to the aim drawing, read from snapshots on the render thread.</summary>
/// <param name="Now">Monotonic milliseconds.</param>
/// <param name="Grid">The server's cell grid.</param>
/// <param name="Target">This frame's target (null: none).</param>
/// <param name="Tool">What has the clicks (from the client tick).</param>
/// <param name="Selection">The selection and its corners.</param>
/// <param name="Sampling">The terrain eyedropper is taking a sample.</param>
/// <param name="OwnMarker">The target source draws its own marker (plan view).</param>
/// <param name="Stroke">A brush stroke is held.</param>
/// <param name="DabAt">When the last brush dab was sent (0: never).</param>
/// <param name="RefusedAt">When the server last turned down an aimed tool's preview (0: never).</param>
/// <param name="Reason">Why the brush found no ground (the server's words), and when it said so.</param>
/// <param name="Hologram">The held brush hologram's ring (the server's own landing), if one shows.</param>
internal readonly record struct AimFrame(long Now, ShaperGrid Grid, ShaperTarget? Target, AimToolState Tool, ShaperSelectionState Selection,
    bool Sampling, bool OwnMarker, bool Stroke, long DabAt, long RefusedAt, string? Reason, long ReasonAt, HologramRing? Hologram);

/// <summary>Draws what the player is aiming with in the world (brush footprint, corner ghost, aimed ghost, aim dot,
/// eyedropper) and the crosshair ring, with time-based motion. Render thread only: all its state is its own.</summary>
internal sealed class AimDrawer
{
    private readonly EasedNumber ringRadius = new(), crossRadius = new();
    private readonly EasedBox brushCentre = new(), aimedGhost = new(), cornerGhost = new();
    private BrushLook? lastBrush;
    private long sizeChangedAt;
    private string? sizeLabel;
    private (int X, int Y, int Z) labelSize;
    private string? boxLabel;
    private Color crossColour = TargetLook.Ember;
    private long crossAt;

    /// <summary>When the corners and the selection last changed (their pulses and the sweep).</summary>
    public SelectionMoments Moments { get; } = new();

    /// <summary>What the last <see cref="DrawWorld"/> showed (tests and the owner's debugging).</summary>
    public AimMarker LastMarker { get; private set; }

    /// <summary>The aim, by the tool in use (<see cref="AimRules.Marker"/>).</summary>
    public void DrawWorld(WorldDraw w, in AimFrame f)
    {
        var marker = AimRules.Marker(f.Tool.Kind, f.Target, AimRules.OneCorner(f.Selection), f.Sampling, f.OwnMarker);
        LastMarker = marker;
        if (f.Tool.Brush is { } brush) NoteBrush(brush, f.Now);
        else lastBrush = null;
        if (marker != AimMarker.BrushFootprint) { brushCentre.Reset(); ringRadius.Reset(); }
        if (marker != AimMarker.AimedGhost) aimedGhost.Reset();
        if (marker != AimMarker.CornerGhost) cornerGhost.Reset();
        if (f.Target is not { } t) return;
        switch (marker)
        {
            case AimMarker.BrushFootprint when f.Tool.Brush is { } b: Brush(w, f, t, b); break;
            case AimMarker.AimedGhost: Aimed(w, f, t); break;
            case AimMarker.CornerGhost: Corner(w, f, t); break;
            case AimMarker.AimDot: AimDot(w, f.Grid, t.Cell, f.Now, outline: true); break;
            case AimMarker.ToolDot: w.Marker(f.Grid.CenterOf(t.Cell), TargetLook.Cream, TargetLook.AimDot - 1, MarkerShape.Circle); break;
            case AimMarker.SampleReticle:
                var at = f.Grid.CenterOf(t.Cell);
                w.Marker(at, TargetLook.Cream, TargetLook.SampleDot, MarkerShape.Cross);
                w.Marker(at, TargetLook.Gold, TargetLook.SampleDot / 3, MarkerShape.Circle);
                break;
        }
    }

    // ---- brush ----

    private void NoteBrush(BrushLook b, long now)
    {
        if (lastBrush is { } was && (was.Size != b.Size || was.Strength != b.Strength))
        {
            sizeChangedAt = Math.Max(1, now);
            sizeLabel = BrushFootprint.Label(b); // once per wheel notch, not per frame
        }
        lastBrush = b;
    }

    private void Brush(WorldDraw w, in AimFrame f, ShaperTarget t, BrushLook b)
    {
        var g = f.Grid;
        var place = BrushFootprint.Place(t, g, b, out bool onSurface, out var surface);
        if (f.Hologram is { } h)
        {
            // The server's own landing: past the crosshair's reach it is the only one; near the guess it refines it.
            if (!onSurface) { place = h.Centre; surface = h.Centre; onSurface = true; }
            else if (Math.Abs(h.Centre.X - place.X) <= TargetLook.HologramSnapCells * g.CellSize &&
                     Math.Abs(h.Centre.Z - place.Z) <= TargetLook.HologramSnapCells * g.CellSize)
                place = new WorldPosition(h.Centre.X, place.Y, h.Centre.Z);
        }
        long now = f.Now;
        var (c, _) = brushCentre.Update(place, place, now, TargetLook.BrushFollowTauMs);
        double r = ringRadius.Update(BrushFootprint.Radius(b.Size, g), now, TargetLook.RadiusTauMs);
        float dab = ShaperUiMotion.Pulse(now, f.DabAt, TargetLook.DabPulseMs);
        float share = !onSurface ? TargetLook.BrushNoSurface : f.Stroke ? TargetLook.BrushStroke : TargetLook.BrushRest;
        share = Math.Min(1, share + .25f * dab);
        var colour = TargetLook.Fade(b.Colour, share);
        float thick = (f.Stroke ? TargetLook.BrushRingStroke : TargetLook.BrushRing) + 1.2f * dab;
        int segments = BrushFootprint.Segments(r);
        if (onSurface) w.Circle(c, r, colour, thick, segments);
        else Dashed(w, c, r, colour, thick);
        double core = r * b.Core;
        if (core >= g.CellSize / 4)
        {
            float inner = TargetLook.InnerAlphaMin + (TargetLook.InnerAlphaMax - TargetLook.InnerAlphaMin) * (float)b.Strength;
            w.Circle(c, core, TargetLook.Fade(colour, inner), TargetLook.BrushInner, segments);
        }
        float ripple = ShaperUiMotion.Since(now, f.DabAt, TargetLook.DabPulseMs);
        if (f.DabAt > 0 && ripple < 1)
            w.Circle(c, r * (TargetLook.DabPulseFrom + (TargetLook.DabPulseTo - TargetLook.DabPulseFrom) * ripple),
                TargetLook.Fade(colour, 1 - ripple), 1.5f, segments);
        w.Marker(c, colour, TargetLook.BrushDot + 2 * dab, MarkerShape.Diamond);
        if (b.Lift != 0 && onSurface)
        {
            // Q+wheel: the ring floats over (or under) the ground; a stem shows where it stands.
            var foot = new WorldPosition(c.X, surface.Y, c.Z);
            w.Line(foot, c, TargetLook.Fade(colour, .6f), 1.2f);
            w.Circle(foot, g.CellSize * .4, TargetLook.Fade(colour, .5f), 1f, 16);
        }
        long age = now - sizeChangedAt;
        if (sizeChangedAt > 0 && age >= 0 && age < TargetLook.SizeLabelMs && sizeLabel is { } label)
        {
            float alpha = Math.Clamp((float)(TargetLook.SizeLabelMs - age) / TargetLook.SizeLabelFadeMs, 0, 1);
            w.Label(c, label, TargetLook.Fade(Color.White, alpha), offsetY: 22);
        }
        else if (!onSurface && f.Reason is { Length: > 0 } why && now - f.ReasonAt < TargetLook.ReasonMs)
            w.Label(c, why, TargetLook.Warm, offsetY: 22);
    }

    /// <summary>A level ring drawn as dashes: no surface in reach under it.</summary>
    private static void Dashed(WorldDraw w, WorldPosition c, double r, Color colour, float thick)
    {
        int n = TargetLook.Dashes * 2;
        for (int i = 0; i < n; i += 2)
        {
            double a0 = i * Math.Tau / n, a1 = (i + 1) * Math.Tau / n;
            w.Line(new WorldPosition(c.X + Math.Cos(a0) * r, c.Y, c.Z + Math.Sin(a0) * r),
                new WorldPosition(c.X + Math.Cos(a1) * r, c.Y, c.Z + Math.Sin(a1) * r), colour, thick);
        }
    }

    // ---- aimed tools ----

    private void Aimed(WorldDraw w, in AimFrame f, ShaperTarget t)
    {
        var g = f.Grid;
        var shape = f.Tool.Shape ?? new AimShape(AimShapeKind.Point);
        long refusedAge = f.Now - f.RefusedAt;
        float refused = f.RefusedAt > 0 && refusedAge >= 0 && refusedAge < TargetLook.RefusedFlashMs
            ? 1 - (float)refusedAge / TargetLook.RefusedFlashMs : 0;
        var colour = TargetLook.Mix(TargetLook.Gold, TargetLook.Warm, refused);
        if (t.InAir) colour = TargetLook.Fade(colour, TargetLook.AimedAirAlpha);
        if (shape.Box(t.Cell) is not { } box)
        {
            // Paste and blueprints: the size comes with the preview; the dot and the snapped cell show where it starts.
            var at = shape.Lifted(t.Cell);
            AimDot(w, g, at, f.Now, outline: false, colour);
            Brackets(w, g.CornerOf(at), g.CornerOf(new CellPos(at.X + 1, at.Y + 1, at.Z + 1)), colour);
            return;
        }
        var (min, max) = g.Corners(box);
        var eased = aimedGhost.Update(min, max, f.Now, TargetLook.AimedFollowTauMs);
        w.Box(eased.Min, eased.Max, TargetLook.Fade(colour, .55f), TargetLook.AimedLine);
        // The grid cells it will really take: crisp corner brackets on the snapped box, the ghost glides into them.
        Brackets(w, min, max, colour);
        w.Marker(g.CenterOf(shape.Lifted(t.Cell)), colour, TargetLook.AimDot, MarkerShape.Diamond);
        w.Label(new WorldPosition((min.X + max.X) / 2, max.Y, (min.Z + max.Z) / 2), BoxLabel(box), TargetLook.Fade(Color.White, .85f));
    }

    /// <summary>Short brackets at a box's eight corners, along its edges.</summary>
    private static void Brackets(WorldDraw w, WorldPosition min, WorldPosition max, Color colour)
    {
        double shortest = Math.Min(max.X - min.X, Math.Min(max.Y - min.Y, max.Z - min.Z));
        double l = Math.Min(shortest * TargetLook.BracketShare, TargetLook.BracketMaxMetres);
        if (!(l > 0)) return;
        for (int i = 0; i < 8; i++)
        {
            double x = (i & 1) != 0 ? max.X : min.X, y = (i & 2) != 0 ? max.Y : min.Y, z = (i & 4) != 0 ? max.Z : min.Z;
            double sx = (i & 1) != 0 ? -l : l, sy = (i & 2) != 0 ? -l : l, sz = (i & 4) != 0 ? -l : l;
            var p = new WorldPosition(x, y, z);
            w.Line(p, new WorldPosition(x + sx, y, z), colour, TargetLook.BracketLine);
            w.Line(p, new WorldPosition(x, y + sy, z), colour, TargetLook.BracketLine);
            w.Line(p, new WorldPosition(x, y, z + sz), colour, TargetLook.BracketLine);
        }
    }

    // ---- corners ----

    private void Corner(WorldDraw w, in AimFrame f, ShaperTarget t)
    {
        var g = f.Grid;
        var corner = f.Selection.Pos1 ?? f.Selection.Pos2;
        if (corner is not { } first) { AimDot(w, g, t.Cell, f.Now, outline: true); return; }
        var box = CellBox.FromCorners(first, t.Cell);
        var (min, max) = g.Corners(box);
        // The far side glides after the aim; the corner already set stays put (it is a cell the player chose).
        var eased = cornerGhost.Update(min, max, f.Now, TargetLook.GhostFollowTauMs);
        w.Box(eased.Min, eased.Max, TargetLook.CornerGhost, TargetLook.GhostLine);
        w.Label(new WorldPosition((min.X + max.X) / 2, max.Y, (min.Z + max.Z) / 2), BoxLabel(box), TargetLook.Cream);
        AimDot(w, g, t.Cell, f.Now, outline: false);
    }

    private static void AimDot(WorldDraw w, ShaperGrid g, CellPos cell, long now, bool outline, Color? colour = null)
    {
        var c = colour ?? TargetLook.Fade(TargetLook.Cream, 1 - TargetLook.AimDotBreath * ShaperUiMotion.Breathe(now));
        w.Marker(g.CenterOf(cell), c, TargetLook.AimDot, MarkerShape.Diamond);
        if (outline && TargetLook.AimCellAlpha > 0)
            w.Box(g.CornerOf(cell), g.CornerOf(new CellPos(cell.X + 1, cell.Y + 1, cell.Z + 1)),
                TargetLook.Cream.WithAlpha(TargetLook.AimCellAlpha), TargetLook.AimCellLine);
    }

    /// <summary>"4 × 2 × 6 cells", made again only when the size changes.</summary>
    private string BoxLabel(CellBox box)
    {
        var size = (box.SizeX, box.SizeY, box.SizeZ);
        if (boxLabel is null || size != labelSize)
        {
            labelSize = size;
            boxLabel = Tools.SelectionDisplay.Label(box);
        }
        return boxLabel;
    }

    // ---- the selection's moments ----

    /// <summary>A corner marker's extra size right after it was set (a pop).</summary>
    public float CornerPop(long at, long now) => TargetLook.CornerPop * ShaperUiMotion.Pulse(now, at, TargetLook.CornerPulseMs);

    /// <summary>The corners' ripples and the new selection's outline sweep.</summary>
    public void DrawMoments(WorldDraw w, ShaperGrid g, ShaperSelectionState s, long now)
    {
        Ripple(w, g, s.Pos1, Moments.Pos1At, now);
        Ripple(w, g, s.Pos2, Moments.Pos2At, now);
        if (s.Selection is { Shape: not SelectionShape.Curve } sel && Moments.SweepAt > 0)
        {
            float t = ShaperUiMotion.Since(now, Moments.SweepAt, TargetLook.SweepMs);
            if (t >= 1) return;
            var (min, max) = g.Corners(sel.Bounds);
            double y = min.Y + (max.Y - min.Y) * t;
            var colour = TargetLook.Fade(TargetLook.Success, 1 - .7f * t);
            WorldPosition a = new(min.X, y, min.Z), b = new(max.X, y, min.Z), c = new(max.X, y, max.Z), d = new(min.X, y, max.Z);
            w.Line(a, b, colour, TargetLook.SweepLine); w.Line(b, c, colour, TargetLook.SweepLine);
            w.Line(c, d, colour, TargetLook.SweepLine); w.Line(d, a, colour, TargetLook.SweepLine);
        }
    }

    /// <summary>Whether the selection outline is still in its sweep (it draws brighter then).</summary>
    public float SweepGlow(long now) => ShaperUiMotion.Pulse(now, Moments.SweepAt, TargetLook.SweepMs);

    private static void Ripple(WorldDraw w, ShaperGrid g, CellPos? corner, long at, long now)
    {
        if (corner is not { } p || at <= 0) return;
        float t = ShaperUiMotion.Since(now, at, TargetLook.CornerPulseMs);
        if (t >= 1) return;
        w.Circle(g.CenterOf(p), g.CellSize * (.5 + TargetLook.CornerPulseCells * t), TargetLook.Fade(TargetLook.Success, 1 - t), 2f, 32);
    }

    // ---- crosshair ----

    /// <summary>The ember ring on the crosshair: tight and gold on a target, wide and muted on nothing, warm with no target;
    /// a press squeezes it and sends a ripple out; a refused click flashes it warm.</summary>
    public void DrawCrosshair(RenderDraw d, float width, float height, float u, ShaperTarget? target, long now, long pressAt, long refusedAt)
    {
        if (u <= 0 || !float.IsFinite(u)) return;
        var state = CrosshairLook.For(target);
        var (rest, goal) = CrosshairLook.Rest(state);
        float r = (float)crossRadius.Update(rest, now, TargetLook.CrossTauMs);
        double dt = crossAt == 0 || now < crossAt ? 1000 : now - crossAt;
        crossAt = now;
        crossColour = TargetLook.Mix(crossColour, goal, (float)(1 - Math.Exp(-dt / TargetLook.CrossTauMs)));
        float press = CrosshairLook.Press(now, pressAt);
        long refusedAge = now - refusedAt;
        float refused = refusedAt > 0 && refusedAge >= 0 && refusedAge < TargetLook.RefusedFlashMs ? 1 - (float)refusedAge / TargetLook.RefusedFlashMs : 0;
        var colour = TargetLook.Mix(TargetLook.Mix(crossColour, TargetLook.Cream, .6f * press), TargetLook.Warm, refused);
        float cx = width / 2, cy = height / 2;
        r -= TargetLook.CrossPressShrink * press;
        d.Circle(cx, cy, r * u, colour, TargetLook.CrossLine * u, 32);
        float ripple = ShaperUiMotion.Since(now, pressAt, ShaperUiMotion.PulseMs);
        if (pressAt > 0 && ripple < 1)
            d.Circle(cx, cy, (r + TargetLook.CrossRippleGrow * ripple) * u, TargetLook.Fade(colour, .7f * (1 - ripple)), u, 32);
        if (state == CrossState.Valid) d.FillCircle(cx, cy, TargetLook.CrossDot * u, colour);
    }
}
