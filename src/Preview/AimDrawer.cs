using System.Numerics;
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
    bool Sampling, bool OwnMarker, bool Stroke, long DabAt, long RefusedAt, string? Reason, long ReasonAt, HologramRing? Hologram,
    bool ShowArea = true, bool ShowBlockGrid = false, bool SnapToFace = false, WorldPosition Eye = default);

/// <summary>Draws what the player is aiming with in the world (brush footprint, corner ghost, aimed ghost, aim dot,
/// eyedropper) and the crosshair ring, with time-based motion. Render thread only: all its state is its own.</summary>
/// <param name="ground">Lays the brush's rings on the ground itself, where the game can; its owner ends its frames. Null: circles.</param>
internal sealed class AimDrawer(GroundRings? ground = null)
{
    private readonly EasedNumber ringRadius = new(), crossRadius = new(), sphereRadius = new();
    private readonly EasedBox brushCentre = new(), aimedGhost = new(), cornerGhost = new();
    private readonly BrushTilt brushTilt = new();
    private BlockGrid.Memory cornerGrid;
    private BrushLook? lastBrush;
    private long sizeChangedAt;
    private string? sizeLabel;
    private (int X, int Y, int Z) labelSize;
    private string? boxLabel;
    private double radiusShown = double.NaN;
    private string? radiusLabel;
    private readonly EasedColour crossColour = new(TargetLook.Ember);

    /// <summary>When the corners and the selection last changed (their pulses and the sweep).</summary>
    public SelectionMoments Moments { get; } = new();

    /// <summary>The aim, by the tool in use (<see cref="AimRules.Marker"/>).</summary>
    public void DrawWorld(WorldCanvas w, in AimFrame f)
    {
        var marker = AimRules.Marker(f.Tool.Kind, f.Target, AimRules.OneCorner(f.Selection, f.Target?.Cell, f.Grid.CellSize), f.Sampling, f.OwnMarker, f.ShowArea);
        if (f.Tool.Brush is { } brush) NoteBrush(brush, f.Now);
        else lastBrush = null;
        if (marker != AimMarker.BrushFootprint) { brushCentre.Reset(); brushTilt.Reset(); ringRadius.Reset(); }
        if (marker != AimMarker.AimedGhost)
        {
            aimedGhost.Reset();
            if (!f.OwnMarker && !f.Sampling && f.Tool is { Kind: AimToolKind.Aimed, Shape: { Kind: AimShapeKind.Held, Copy: not null, AlignTo: { } last } })
                DrawLastPiece(w, f.Grid, last, side: null);
        }
        if (marker != AimMarker.CornerGhost) { cornerGhost.Reset(); sphereRadius.Reset(); }
        if (f.Target is not { } t) return;
        switch (marker)
        {
            case AimMarker.BrushFootprint when f.Tool.Brush is { } b: Brush(w, f, t, b); break;
            case AimMarker.AimedGhost: Aimed(w, f, t); break;
            case AimMarker.CornerGhost: Corner(w, f, t); break;
            case AimMarker.OutlineGhost: Outline(w, f, t); break;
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

    private void Brush(WorldCanvas w, in AimFrame f, ShaperTarget t, BrushLook b)
    {
        var g = f.Grid;
        long now = f.Now;
        // A brush works in a ball around its middle: a ring lying on the surface is where that ball meets it, on a slope and a wall too.
        var facing = brushTilt.Facing(t, g, b, f.Hologram);
        var place = BrushFootprint.Place(t, g, b, facing, f.Hologram?.Centre, out bool onSurface, out _);
        // The server's own landing: past the crosshair's reach it is the only one; near the guess it refines it.
        if (!onSurface && f.Hologram is { } h) (place, onSurface) = (h.Centre, true);
        facing = brushTilt.Turn(facing, now);
        var (c, _) = brushCentre.Update(place, place, now, TargetLook.BrushFollowTauMs);
        double r = ringRadius.Update(BrushFootprint.Radius(b.Size, g), now, TargetLook.RadiusTauMs);
        float dab = ShaperUiMotion.Pulse(now, f.DabAt, TargetLook.DabPulseMs);
        float share = !onSurface ? TargetLook.BrushNoSurface : f.Stroke ? TargetLook.BrushStroke : TargetLook.BrushRest;
        share = Math.Min(1, share + .25f * dab);
        var colour = TargetLook.Fade(b.Colour, share);
        float thick = (f.Stroke ? TargetLook.BrushRingStroke : TargetLook.BrushRing) + 1.2f * dab;
        Span<GroundRing> rings = stackalloc GroundRing[3];
        int count = 0;
        rings[count++] = new(r, colour, thick);
        double core = r * b.Core;
        if (core >= g.CellSize / 4)
        {
            float inner = TargetLook.InnerAlphaMin + (TargetLook.InnerAlphaMax - TargetLook.InnerAlphaMin) * (float)b.Strength;
            rings[count++] = new(core, TargetLook.Fade(colour, inner), TargetLook.BrushInner);
        }
        float ripple = ShaperUiMotion.Since(now, f.DabAt, TargetLook.DabPulseMs);
        if (f.DabAt > 0 && ripple < 1)
            rings[count++] = new(r * (TargetLook.DabPulseFrom + (TargetLook.DabPulseTo - TargetLook.DabPulseFrom) * ripple),
                TargetLook.Fade(colour, 1 - ripple), 1.5f);
        rings = rings[..count];
        // A lifted brush floats, so its ring does too; without ground in reach there is nothing to lie on.
        bool laid = onSurface && b.Lift == 0 && ground?.Show(c, rings) == true;
        if (!laid)
        {
            int segments = BrushFootprint.Segments(r);
            if (!onSurface) Dashed(w, c, r, colour, thick);
            foreach (var ring in onSurface ? rings : rings[1..]) w.Circle(c, facing, ring.Radius, ring.Colour, ring.Width, segments);
        }
        w.Marker(c, colour, TargetLook.BrushDot + 2 * dab, MarkerShape.Diamond);
        if (b.Lift != 0 && onSurface)
        {
            // Q+wheel: the ring floats over (or under) the ground; a stem shows where it stands.
            var foot = c with { Y = c.Y - b.Lift * g.CellSize };
            w.Line(foot, c, TargetLook.Fade(colour, .6f), 1.2f);
            w.Circle(foot, facing, g.CellSize * .4, TargetLook.Fade(colour, .5f), 1f, 16);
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
    private static void Dashed(WorldCanvas w, WorldPosition c, double r, Color colour, float thick)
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

    private void Aimed(WorldCanvas w, in AimFrame f, ShaperTarget t)
    {
        var shape = f.Tool.Shape ?? new AimShape(AimShapeKind.Point);
        CellBox? lastBox = shape.Kind == AimShapeKind.Held && shape.Copy is not null ? shape.AlignTo : null;
        if (f.Tool.Down is { } down)
        {
            // Set down: until its preview is there the ghost stands where it will be (copies draw their box with the preview).
            if (f.Tool.Building && down.Shape.Copy is null) Ghost(w, f, down.Shape, down.At, TargetLook.Fade(TargetLook.Gold, TargetLook.BuildingAlpha), glide: false);
            if (f.Tool.OnPreview)
            {
                if (lastBox is { } kept) DrawLastPiece(w, f.Grid, kept, side: null);
                aimedGhost.Reset();
                return;
            }
        }
        long refusedAge = f.Now - f.RefusedAt;
        float refused = f.RefusedAt > 0 && refusedAge >= 0 && refusedAge < TargetLook.RefusedFlashMs
            ? 1 - (float)refusedAge / TargetLook.RefusedFlashMs : 0;
        var colour = TargetLook.Mix(TargetLook.Gold, TargetLook.Warm, refused);
        if (t.InAir) colour = TargetLook.Fade(colour, TargetLook.AimedAirAlpha);
        var anchor = shape.Anchor(t.Cell, t.Ray);
        if (lastBox is { } last)
        {
            shape.Box(anchor, out var alignedSide);
            DrawLastPiece(w, f.Grid, last, alignedSide);
        }
        Ghost(w, f, shape, anchor, colour, glide: true);
    }

    private void Ghost(WorldCanvas w, in AimFrame f, in AimShape shape, CellPos cell, Color colour, bool glide)
    {
        var g = f.Grid;
        if (shape.Shown(cell) is not { } box)
        {
            // A copy of unknown size (a server before 1.8): the dot and the snapped cell show where it starts.
            var at = shape.Lifted(cell);
            AimDot(w, g, at, f.Now, outline: false, colour);
            Brackets(w, g.CornerOf(at), g.CornerOf(new CellPos(at.X + 1, at.Y + 1, at.Z + 1)), colour);
            return;
        }
        var (min, max) = g.Corners(box);
        // A line's far end moves across its near one: a gliding box would turn inside out.
        var (from, to) = glide && shape.Figure != AimFigure.Line ? aimedGhost.Update(min, max, f.Now, TargetLook.AimedFollowTauMs) : (min, max);
        if (shape.Copy is not null)
        {
            // Held copy or blueprint: its box glides into corners that grow with big builds (small copies stay as before).
            w.Box(from, to, TargetLook.Fade(colour, .55f), TargetLook.AimedLine);
            CopyCorners(w, min, max, colour, CopyBracketThickness(min, max), CopyBig(min, max) ? TargetLook.CopyCornerDot : 0);
        }
        else
        {
            Figure(w, g, shape, cell, box, from, to, colour);
            // The grid cells it will really take: crisp corner brackets on the snapped box, the ghost glides into them.
            if (shape.Figure != AimFigure.Line) Brackets(w, min, max, shape.Figure is AimFigure.Box or AimFigure.Walls ? colour : TargetLook.Fade(colour, TargetLook.FigureBracket));
        }
        w.Marker(g.CenterOf(shape.Lifted(cell)), colour, TargetLook.AimDot, MarkerShape.Diamond);
        // The strip says how big it is.
        if (!shape.SizeOnStrip) w.Label(new WorldPosition((min.X + max.X) / 2, max.Y, (min.Z + max.Z) / 2), BoxLabel(box), TargetLook.Fade(Color.White, .85f));
    }

    // Each shape's own outline, filling the box from..to. Lines only, nothing kept.
    private static void Figure(WorldCanvas w, ShaperGrid g, in AimShape shape, CellPos cell, CellBox box, WorldPosition from, WorldPosition to, Color colour)
    {
        const float line = TargetLook.AimedLine;
        switch (shape.Figure)
        {
            case AimFigure.Ball: Shape(w, cylinder: false, from, to, colour, line); break;
            case AimFigure.Cylinder: Shape(w, cylinder: true, from, to, colour, line); break;
            case AimFigure.RoundWalls:
            {
                Shape(w, cylinder: true, from, to, colour, line);
                double rx = (to.X - from.X) / 2 - g.CellSize, rz = (to.Z - from.Z) / 2 - g.CellSize;
                if (rx <= 0 || rz <= 0) break;
                var top = new WorldPosition((from.X + to.X) / 2, to.Y, (from.Z + to.Z) / 2);
                Ring(w, top, rx, 0, rz, TargetLook.Fade(colour, TargetLook.ShapeSideShare), line, BrushFootprint.Segments(Math.Max(rx, rz)));
                break;
            }
            case AimFigure.Cone or AimFigure.Pyramid:
            {
                var tip = new WorldPosition((from.X + to.X) / 2, to.Y, (from.Z + to.Z) / 2);
                var low = new WorldPosition(tip.X, from.Y, tip.Z);
                double rx = (to.X - from.X) / 2, rz = (to.Z - from.Z) / 2;
                bool round = shape.Figure == AimFigure.Cone;
                if (round) Ring(w, low, rx, 0, rz, colour, line, BrushFootprint.Segments(Math.Max(rx, rz)));
                for (int i = 0; i < 4; i++)
                {
                    var a = Foot(i);
                    w.Line(a, tip, colour, line);
                    if (!round) w.Line(a, Foot(i + 1), colour, line);
                }
                break;
                // A cone's sides meet its ring on the axes, a pyramid's its corners.
                WorldPosition Foot(int i)
                {
                    int q = i & 3;
                    return round ? new(low.X + (q == 0 ? rx : q == 2 ? -rx : 0), low.Y, low.Z + (q == 1 ? rz : q == 3 ? -rz : 0))
                        : new(low.X + (q is 0 or 3 ? rx : -rx), low.Y, low.Z + (q < 2 ? rz : -rz));
                }
            }
            case AimFigure.Arch: Arch(w, g, shape, from, to, colour); break;
            case AimFigure.Line: Line(w, g, shape, cell, colour); break;
            case AimFigure.Walls:
            {
                w.Box(from, to, colour, line);
                double in1 = g.CellSize;
                if (to.X - from.X <= 2 * in1 || to.Z - from.Z <= 2 * in1) break;
                w.Box(new(from.X + in1, from.Y, from.Z + in1), new(to.X - in1, to.Y, to.Z - in1), TargetLook.Fade(colour, TargetLook.ShapeSideShare), line);
                break;
            }
            default:
                w.Box(from, to, TargetLook.Fade(colour, .55f), line);
                if (shape.WedgeLow is { } side) WedgeSlope(w, from, to, side, box, shape.WedgeDegrees, colour);
                break;
        }
    }

    // Front and back: the outer bow, and the opening under it. Between them the feet and the top.
    private static void Arch(WorldCanvas w, ShaperGrid g, in AimShape shape, WorldPosition from, WorldPosition to, Color colour)
    {
        bool acrossX = shape.AcrossX;
        double middle = acrossX ? (from.X + to.X) / 2 : (from.Z + to.Z) / 2;
        double wide = (acrossX ? to.X - from.X : to.Z - from.Z) / 2, high = to.Y - from.Y, band = shape.Band * g.CellSize;
        double near = acrossX ? from.Z : from.X, far = acrossX ? to.Z : to.X;
        var faint = TargetLook.Fade(colour, TargetLook.ShapeSideShare);
        Bow(wide, high, colour);
        if (wide > band && high > band) Bow(wide - band, high - band, faint);
        void Bow(double half, double up, Color c)
        {
            int segments = Math.Max(8, BrushFootprint.Segments(Math.Max(half, up)) / 2);
            for (int i = 0; i < segments; i++)
            {
                double a = i * Math.PI / segments, b = (i + 1) * Math.PI / segments;
                w.Line(At(near, a), At(near, b), c, TargetLook.AimedLine);
                w.Line(At(far, a), At(far, b), c, TargetLook.AimedLine);
            }
            for (int i = 0; i <= 2; i++) w.Line(At(near, i * Math.PI / 2), At(far, i * Math.PI / 2), c, TargetLook.AimedLine);
            WorldPosition At(double deep, double t)
            {
                double across = middle + Math.Cos(t) * half, y = from.Y + Math.Sin(t) * up;
                return acrossX ? new(across, y, deep) : new(deep, y, across);
            }
        }
    }

    // A block as thick as the line at each end, and its edges from one to the other.
    private static void Line(WorldCanvas w, ShaperGrid g, in AimShape shape, CellPos cell, Color colour)
    {
        var (start, end) = shape.Ends(cell);
        double half = (shape.Reach + .5) * g.CellSize;
        var b = g.CenterOf(end);
        Block(b);
        if (start == end) return;
        var a = g.CenterOf(start);
        Block(a);
        w.Line(a, b, colour, TargetLook.AimedLine);
        var faint = TargetLook.Fade(colour, TargetLook.ShapeSideShare);
        for (int i = 0; i < 8; i++)
        {
            double x = (i & 1) != 0 ? half : -half, y = (i & 2) != 0 ? half : -half, z = (i & 4) != 0 ? half : -half;
            w.Line(new(a.X + x, a.Y + y, a.Z + z), new(b.X + x, b.Y + y, b.Z + z), faint, TargetLook.ThinLine);
        }
        void Block(WorldPosition c) => w.Box(new(c.X - half, c.Y - half, c.Z - half), new(c.X + half, c.Y + half, c.Z + half), colour, TargetLook.AimedLine);
    }

    /// <summary>The Wedge's slope inside its ghost box: both side profiles (low edge on the floor, up the slope, flat to the rear)
    /// and the edges across, so the low side and the angle show before the click.</summary>
    private static void WedgeSlope(WorldCanvas w, WorldPosition min, WorldPosition max, ShaperFace low, CellBox box, int degrees, Color colour)
    {
        bool alongX = low is ShaperFace.East or ShaperFace.West;
        double a0 = low switch { ShaperFace.West => min.X, ShaperFace.East => max.X, ShaperFace.North => max.Z, _ => min.Z };
        double a1 = low switch { ShaperFace.West => max.X, ShaperFace.East => min.X, ShaperFace.North => min.Z, _ => max.Z };
        double b0 = alongX ? min.Z : min.X, b1 = alongX ? max.Z : max.X;
        var (runAt, topAt) = WedgeGhost.Profile(alongX ? box.SizeX : box.SizeZ, box.SizeY, degrees);
        double am = a0 + (a1 - a0) * runAt, top = min.Y + (max.Y - min.Y) * topAt;
        WorldPosition At(double a, double y, double b) => alongX ? new(a, y, b) : new(b, y, a);
        void Side(double b)
        {
            w.Line(At(a0, min.Y, b), At(am, top, b), colour, TargetLook.AimedLine);
            if (runAt < 1) w.Line(At(am, top, b), At(a1, top, b), colour, TargetLook.AimedLine);
        }
        Side(b0);
        Side(b1);
        w.Line(At(a0, min.Y, b0), At(a0, min.Y, b1), colour, TargetLook.BracketLine);
        w.Line(At(am, top, b0), At(am, top, b1), colour, TargetLook.AimedLine);
        if (runAt < 1) w.Line(At(a1, top, b0), At(a1, top, b1), colour, TargetLook.AimedLine);
    }

    /// <summary>Short brackets at a box's eight corners, along its edges.</summary>
    private static void Brackets(WorldCanvas w, WorldPosition min, WorldPosition max, Color colour)
    {
        double shortest = Math.Min(max.X - min.X, Math.Min(max.Y - min.Y, max.Z - min.Z));
        double l = Math.Min(shortest * TargetLook.BracketShare, TargetLook.BracketMaxMetres);
        if (!(l > 0)) return;
        DrawCornerBrackets(w, min, max, l, l, l, colour, TargetLook.BracketLine, 0);
    }

    /// <summary>A copy or blueprint's box with corners that scale up for big builds (small copies keep <see cref="TargetLook.BracketMaxMetres"/>).
    /// No allocations: called every frame on the render thread.</summary>
    internal static void CopyBox(WorldCanvas w, WorldPosition min, WorldPosition max, Color edge, Color corners, float edgeLine, float cornerLine, float cornerDot)
    {
        w.Box(min, max, edge, edgeLine);
        CopyCorners(w, min, max, corners, cornerLine, cornerDot);
    }

    internal static bool CopyBig(WorldPosition min, WorldPosition max) =>
        Math.Max(max.X - min.X, Math.Max(max.Y - min.Y, max.Z - min.Z)) >= TargetLook.CopyBigMetres;

    internal static float CopyBracketThickness(WorldPosition min, WorldPosition max) =>
        CopyBig(min, max) ? TargetLook.CopyBracketLine : TargetLook.BracketLine;

    /// <summary>Corner arm lengths of a copy or blueprint along each axis, in metres: identical to <see cref="Brackets"/> on small
    /// boxes and growing with each edge up to <see cref="TargetLook.CopyBracketMaxMetres"/> on big ones.</summary>
    internal static (double X, double Y, double Z) CopyBracketLengths(WorldPosition min, WorldPosition max)
    {
        double dx = max.X - min.X, dy = max.Y - min.Y, dz = max.Z - min.Z;
        double shortest = Math.Min(dx, Math.Min(dy, dz));
        if (!(shortest > 0)) return default;
        double small = Math.Min(shortest * TargetLook.BracketShare, TargetLook.BracketMaxMetres);
        if (!CopyBig(min, max)) return (small, small, small);
        double Arm(double side) => Math.Min(side * TargetLook.BracketShare, Math.Max(small, Math.Min(side * TargetLook.CopyBracketShare, TargetLook.CopyBracketMaxMetres)));
        return (Arm(dx), Arm(dy), Arm(dz));
    }

    private static void CopyCorners(WorldCanvas w, WorldPosition min, WorldPosition max, Color colour, float thickness, float dot)
    {
        var (lx, ly, lz) = CopyBracketLengths(min, max);
        if (!(lx > 0 && ly > 0 && lz > 0)) return;
        DrawCornerBrackets(w, min, max, lx, ly, lz, colour, thickness, dot);
    }

    private static void DrawCornerBrackets(WorldCanvas w, WorldPosition min, WorldPosition max, double lx, double ly, double lz, Color colour, float thickness, float dot)
    {
        for (int i = 0; i < 8; i++)
        {
            double x = (i & 1) != 0 ? max.X : min.X, y = (i & 2) != 0 ? max.Y : min.Y, z = (i & 4) != 0 ? max.Z : min.Z;
            double sx = (i & 1) != 0 ? -lx : lx, sy = (i & 2) != 0 ? -ly : ly, sz = (i & 4) != 0 ? -lz : lz;
            var p = new WorldPosition(x, y, z);
            w.Line(p, new WorldPosition(x + sx, y, z), colour, thickness);
            w.Line(p, new WorldPosition(x, y + sy, z), colour, thickness);
            w.Line(p, new WorldPosition(x, y, z + sz), colour, thickness);
            if (dot > 0) w.Marker(p, colour, dot, MarkerShape.Square);
        }
    }

    // The piece placed last (quiet cool outline + corners) and, when the next piece lines up with it, its shared face drawn brighter.
    private static void DrawLastPiece(WorldCanvas w, ShaperGrid g, CellBox last, ShaperFace? side)
    {
        var (min, max) = g.Corners(last);
        CopyBox(w, min, max, TargetLook.Fade(TargetLook.LastPiece, TargetLook.LastPieceEdgeShare),
            TargetLook.Fade(TargetLook.LastPiece, TargetLook.LastPieceCornerShare), TargetLook.LastPieceLine, TargetLook.LastPieceCornerLine,
            CopyBig(min, max) ? TargetLook.LastPieceCornerDot : 0);
        if (side is not { } face) return;
        var step = face.Step();
        var corner = new WorldPosition(step.X > 0 ? max.X : min.X, step.Y > 0 ? max.Y : min.Y, step.Z > 0 ? max.Z : min.Z);
        Vector3 vx = new((float)(max.X - min.X), 0, 0), vy = new(0, (float)(max.Y - min.Y), 0), vz = new(0, 0, (float)(max.Z - min.Z));
        var (u, v) = step.X != 0 ? (vy, vz) : step.Y != 0 ? (vz, vx) : (vx, vy);
        w.Fill(new WorldFace(Vector3.Zero, u, v, TargetLook.LineUpFaceFill), corner);
        WorldPosition At(Vector3 by) => new(corner.X + by.X, corner.Y + by.Y, corner.Z + by.Z);
        w.Line(corner, At(u), TargetLook.LineUpFace, TargetLook.LineUpFaceLine);
        w.Line(At(u), At(u + v), TargetLook.LineUpFace, TargetLook.LineUpFaceLine);
        w.Line(At(u + v), At(v), TargetLook.LineUpFace, TargetLook.LineUpFaceLine);
        w.Line(At(v), corner, TargetLook.LineUpFace, TargetLook.LineUpFaceLine);
    }

    // ---- corners ----

    private void Corner(WorldCanvas w, in AimFrame f, ShaperTarget t)
    {
        var g = f.Grid;
        if (AreaGhost.Of(f.Tool.Area, f.Selection.Pos1, f.Selection.Pos2, t.Cell) is not { } ghost)
        {
            AimDot(w, g, t.Cell, f.Now, outline: true);
            return;
        }
        if (ghost.Shape == GhostShape.Sphere)
        {
            SphereGhost(w, f, t, ghost);
            return;
        }
        var box = ghost.Box;
        var (min, max) = g.Corners(box);
        if (f.ShowBlockGrid) BlockGrid.Draw(w, g, box, f.Eye, walls: !w.Overhead, f.SnapToFace, ref cornerGrid); // the cells themselves: it doesn't glide
        // The far side glides after the aim; the corner already set stays put (it is a cell the player chose).
        var eased = cornerGhost.Update(min, max, f.Now, TargetLook.GhostFollowTauMs);
        if (ghost.Shape == GhostShape.Box) w.Box(eased.Min, eased.Max, TargetLook.CornerGhost, TargetLook.GhostLine);
        else
        {
            // The shape itself, inside a faint box of the cells it spans.
            w.Box(eased.Min, eased.Max, TargetLook.Fade(TargetLook.CornerGhost, TargetLook.ShapeBoxShare), TargetLook.ThinLine);
            Shape(w, ghost.Shape == GhostShape.Cylinder, eased.Min, eased.Max, TargetLook.CornerGhost, TargetLook.GhostLine);
        }
        w.Label(new WorldPosition((min.X + max.X) / 2, max.Y, (min.Z + max.Z) / 2), BoxLabel(box), TargetLook.Cream);
        AimDot(w, g, t.Cell, f.Now, outline: false);
    }

    // A sphere around its centre through the aim: three rings, the radius as a line to the aim, and its length.
    private void SphereGhost(WorldCanvas w, in AimFrame f, ShaperTarget t, AreaGhost ghost)
    {
        var g = f.Grid;
        var c = g.CenterOf(ghost.Centre);
        // A cell's centre to the edge cell's centre, plus the half cell the edge cell reaches past it.
        double r = sphereRadius.Update((ghost.Radius + .5) * g.CellSize, f.Now, TargetLook.GhostFollowTauMs);
        int segments = BrushFootprint.Segments(r);
        Ring(w, c, r, 0, r, TargetLook.CornerGhost, TargetLook.GhostLine, segments);
        Ring(w, c, r, r, 0, TargetLook.Fade(TargetLook.CornerGhost, TargetLook.ShapeSideShare), TargetLook.ThinLine, segments);
        Ring(w, c, 0, r, r, TargetLook.Fade(TargetLook.CornerGhost, TargetLook.ShapeSideShare), TargetLook.ThinLine, segments);
        // Corner 2 set first: the aim is the centre and corner 2 the edge.
        var edge = g.CenterOf(f.Selection.Pos1 is null && f.Selection.Pos2 is { } p2 ? p2 : t.Cell);
        w.Line(c, edge, TargetLook.Gold, TargetLook.ThinLine);
        w.Marker(c, TargetLook.Success, TargetLook.AimDot, MarkerShape.Diamond);
        w.Label(new WorldPosition(c.X, c.Y + r, c.Z), RadiusLabel(ghost.Radius, g.CellSize), TargetLook.Cream);
        AimDot(w, g, t.Cell, f.Now, outline: false);
    }

    /// <summary>A held ellipsoid, cylinder or outline selection's own shape (the box draws as before): rings for an ellipsoid,
    /// top and bottom rings with four sides for a cylinder, the outline at the bottom and the top with its corners joined for an
    /// outline. No allocations: the render thread draws it every frame.</summary>
    public static void DrawShape(WorldCanvas w, ShaperGrid g, SelectionWire wire, Color colour, float thickness)
    {
        var (min, max) = g.Corners(wire.Bounds);
        switch (wire.Shape)
        {
            case SelectionShape.Ellipsoid:
            {
                // A sphere's radius can be less than its box (radius 2.5 in a 7-cell cube): its rings are drawn at its radius,
                // plus the half cell its outer cells reach past their centres, as the ghost was.
                double scale = double.IsFinite(wire.RadiusScale) && wire.RadiusScale is > 0 and < 1 ? wire.RadiusScale : 1;
                if (scale < 1)
                {
                    var b = wire.Bounds;
                    double hx = ((b.SizeX - 1) / 2.0 * scale + .5) * g.CellSize, hy = ((b.SizeY - 1) / 2.0 * scale + .5) * g.CellSize,
                        hz = ((b.SizeZ - 1) / 2.0 * scale + .5) * g.CellSize;
                    double cx = (min.X + max.X) / 2, cy = (min.Y + max.Y) / 2, cz = (min.Z + max.Z) / 2;
                    min = new WorldPosition(cx - hx, cy - hy, cz - hz);
                    max = new WorldPosition(cx + hx, cy + hy, cz + hz);
                }
                Shape(w, cylinder: false, min, max, colour, thickness);
                break;
            }
            case SelectionShape.Cylinder:
                Shape(w, cylinder: true, min, max, colour, thickness);
                break;
            case SelectionShape.PolygonPrism when wire.Polygon.Count >= 2:
            {
                var poly = wire.Polygon;
                var last = poly[^1];
                for (int i = 0; i < poly.Count; i++)
                {
                    var (x, z) = poly[i];
                    var a = g.CenterOf(new CellPos(last.X, wire.Bounds.Y, last.Z));
                    var b = g.CenterOf(new CellPos(x, wire.Bounds.Y, z));
                    w.Line(new WorldPosition(a.X, min.Y, a.Z), new WorldPosition(b.X, min.Y, b.Z), colour, thickness);
                    w.Line(new WorldPosition(a.X, max.Y, a.Z), new WorldPosition(b.X, max.Y, b.Z), colour, thickness);
                    w.Line(new WorldPosition(b.X, min.Y, b.Z), new WorldPosition(b.X, max.Y, b.Z), colour, thickness * .6f);
                    last = (x, z);
                }
                break;
            }
        }
    }

    // An ellipsoid's three rings, or a cylinder's top and bottom rings with four sides, filling a box.
    private static void Shape(WorldCanvas w, bool cylinder, WorldPosition min, WorldPosition max, Color colour, float thickness)
    {
        var c = new WorldPosition((min.X + max.X) / 2, (min.Y + max.Y) / 2, (min.Z + max.Z) / 2);
        double rx = (max.X - min.X) / 2, ry = (max.Y - min.Y) / 2, rz = (max.Z - min.Z) / 2;
        int segments = BrushFootprint.Segments(Math.Max(rx, rz));
        if (cylinder)
        {
            Ring(w, new WorldPosition(c.X, min.Y, c.Z), rx, 0, rz, colour, thickness, segments);
            Ring(w, new WorldPosition(c.X, max.Y, c.Z), rx, 0, rz, colour, thickness, segments);
            var side = TargetLook.Fade(colour, TargetLook.ShapeSideShare);
            w.Line(new WorldPosition(min.X, min.Y, c.Z), new WorldPosition(min.X, max.Y, c.Z), side, thickness);
            w.Line(new WorldPosition(max.X, min.Y, c.Z), new WorldPosition(max.X, max.Y, c.Z), side, thickness);
            w.Line(new WorldPosition(c.X, min.Y, min.Z), new WorldPosition(c.X, max.Y, min.Z), side, thickness);
            w.Line(new WorldPosition(c.X, min.Y, max.Z), new WorldPosition(c.X, max.Y, max.Z), side, thickness);
            return;
        }
        Ring(w, c, rx, 0, rz, colour, thickness, segments);
        var faint = TargetLook.Fade(colour, TargetLook.ShapeSideShare);
        Ring(w, c, rx, ry, 0, faint, thickness * .7f, segments);
        Ring(w, c, 0, ry, rz, faint, thickness * .7f, segments);
    }

    /// <summary>An ellipse around <paramref name="c"/> in the plane of the two non-zero radii (x and z: level; x and y, or z and
    /// y: upright). Line by line, nothing kept.</summary>
    private static void Ring(WorldCanvas w, WorldPosition c, double rx, double ry, double rz, Color colour, float thickness, int segments)
    {
        bool level = ry == 0;
        double a = level ? rx : rx != 0 ? rx : rz, b = level ? rz : ry;
        WorldPosition At(double t)
        {
            double u = Math.Cos(t) * a, v = Math.Sin(t) * b;
            return level ? new WorldPosition(c.X + u, c.Y, c.Z + v)
                : rx != 0 ? new WorldPosition(c.X + u, c.Y + v, c.Z) : new WorldPosition(c.X, c.Y + v, c.Z + u);
        }
        var prev = At(0);
        for (int i = 1; i <= segments; i++)
        {
            var next = At(i * Math.Tau / segments);
            w.Line(prev, next, colour, thickness);
            prev = next;
        }
    }

    // ---- outlines ----

    // The outline being drawn: its points (the first green), its sides, the side to the aim and the closing side back. An aim too
    // far from all of them starts a new outline, so nothing joins it to this one.
    private void Outline(WorldCanvas w, in AimFrame f, ShaperTarget t)
    {
        var g = f.Grid;
        var points = f.Tool.Points ?? [];
        var aim = g.CenterOf(t.Cell);
        if (points.Length == 0)
        {
            AimDot(w, g, t.Cell, f.Now, outline: true);
            return;
        }
        var prev = g.CenterOf(points[0]);
        var first = prev;
        for (int i = 1; i < points.Length; i++)
        {
            var next = g.CenterOf(points[i]);
            w.Line(prev, next, TargetLook.Gold, TargetLook.GhostLine);
            prev = next;
        }
        bool joins = !Selections.AreaShapes.TooFar(t.Cell, points, g.CellSize);
        if (joins) w.Line(prev, aim, TargetLook.CornerGhost, TargetLook.GhostLine);
        if (joins && AreaGhost.OutlineCloses(points.Length))
            w.Line(aim, first, TargetLook.Fade(TargetLook.CornerGhost, TargetLook.ClosingShare), TargetLook.ThinLine);
        for (int i = 0; i < points.Length; i++)
            w.Marker(g.CenterOf(points[i]), i == 0 ? TargetLook.Success : TargetLook.Cream, TargetLook.OutlinePoint,
                i == 0 ? MarkerShape.Diamond : MarkerShape.Circle);
        if (!joins)
        {
            AimDot(w, g, t.Cell, f.Now, outline: true);
            return;
        }
        var box = AreaGhost.OutlineBounds(points, t.Cell);
        var (min, max) = g.Corners(box);
        w.Label(new WorldPosition((min.X + max.X) / 2, max.Y, (min.Z + max.Z) / 2), BoxLabel(box), TargetLook.Cream);
        AimDot(w, g, t.Cell, f.Now, outline: false);
    }

    private static void AimDot(WorldCanvas w, ShaperGrid g, CellPos cell, long now, bool outline, Color? colour = null)
    {
        var c = colour ?? TargetLook.Fade(TargetLook.Cream, 1 - TargetLook.AimDotBreath * ShaperUiMotion.Breathe(now));
        w.Marker(g.CenterOf(cell), c, TargetLook.AimDot, MarkerShape.Diamond);
        if (outline && TargetLook.AimCellAlpha > 0)
            w.Box(g.CornerOf(cell), g.CornerOf(new CellPos(cell.X + 1, cell.Y + 1, cell.Z + 1)),
                TargetLook.Cream.WithAlpha(TargetLook.AimCellAlpha), TargetLook.AimCellLine);
    }

    /// <summary>"Radius 3 m", made again only when the radius changes.</summary>
    private string RadiusLabel(double cells, double cellSize)
    {
        if (radiusLabel is null || cells != radiusShown)
        {
            radiusShown = cells;
            radiusLabel = ShaperLocale.Get("aim.sphere_radius", cells * cellSize);
        }
        return radiusLabel;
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

    // ---- the marked area ----

    private (CellBox Of, string Language, string Is)? areaLabel;
    /// <summary>The marked area's size, made again only when it or the language changes.</summary>
    public string AreaLabel(CellBox box)
    {
        string language = KilnShaper.Client.HandWords.Language;
        if (areaLabel is not { } kept || kept.Of != box || kept.Language != language)
            areaLabel = kept = (box, language, Tools.SelectionDisplay.Label(box));
        return kept.Is;
    }

    /// <summary>The side of the marked area the wheel moves: lit, with an arrow the way it goes. Returns the arrow's tip.</summary>
    public WorldPosition WheelSide(WorldCanvas w, WorldPosition min, WorldPosition max, ShaperFace side)
    {
        var step = side.Step();
        // The side's first corner and its two edges.
        var corner = new WorldPosition(step.X > 0 ? max.X : min.X, step.Y > 0 ? max.Y : min.Y, step.Z > 0 ? max.Z : min.Z);
        Vector3 x = new((float)(max.X - min.X), 0, 0), y = new(0, (float)(max.Y - min.Y), 0), z = new(0, 0, (float)(max.Z - min.Z));
        var (u, v) = step.X != 0 ? (y, z) : step.Y != 0 ? (z, x) : (x, y);
        w.Fill(new WorldFace(Vector3.Zero, u, v, TargetLook.WheelSideFill), corner);
        WorldPosition At(Vector3 by) => new(corner.X + by.X, corner.Y + by.Y, corner.Z + by.Z);
        w.Line(corner, At(u), TargetLook.Gold, TargetLook.WheelSideLine); w.Line(At(u), At(u + v), TargetLook.Gold, TargetLook.WheelSideLine);
        w.Line(At(u + v), At(v), TargetLook.Gold, TargetLook.WheelSideLine); w.Line(At(v), corner, TargetLook.Gold, TargetLook.WheelSideLine);
        float length = Math.Clamp(Math.Min(u.Length(), v.Length()) * TargetLook.WheelArrowShare, TargetLook.WheelArrowMin, TargetLook.WheelArrowMax);
        return SideArrow.Strokes(w, At((u + v) / 2), new Vector3(step.X, step.Y, step.Z) * length, Vector3.Normalize(u), length, TargetLook.Gold, TargetLook.WheelArrowLine);
    }

    // ---- the selection's moments ----

    /// <summary>A corner marker's extra size right after it was set (a pop).</summary>
    public float CornerPop(long at, long now) => TargetLook.CornerPop * ShaperUiMotion.Pulse(now, at, TargetLook.CornerPulseMs);

    /// <summary>The corners' ripples and the new selection's outline sweep.</summary>
    public void DrawMoments(WorldCanvas w, ShaperGrid g, ShaperSelectionState s, long now)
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

    private static void Ripple(WorldCanvas w, ShaperGrid g, CellPos? corner, long at, long now)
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
        var eased = crossColour.Update(goal, now, TargetLook.CrossTauMs);
        float press = CrosshairLook.Press(now, pressAt);
        long refusedAge = now - refusedAt;
        float refused = refusedAt > 0 && refusedAge >= 0 && refusedAge < TargetLook.RefusedFlashMs ? 1 - (float)refusedAge / TargetLook.RefusedFlashMs : 0;
        var colour = TargetLook.Mix(TargetLook.Mix(eased, TargetLook.Cream, .6f * press), TargetLook.Warm, refused);
        float cx = width / 2, cy = height / 2;
        r -= TargetLook.CrossPressShrink * press;
        d.Circle(cx, cy, r * u, colour, TargetLook.CrossLine * u, 32);
        float ripple = ShaperUiMotion.Since(now, pressAt, ShaperUiMotion.PulseMs);
        if (pressAt > 0 && ripple < 1)
            d.Circle(cx, cy, (r + TargetLook.CrossRippleGrow * ripple) * u, TargetLook.Fade(colour, .7f * (1 - ripple)), u, 32);
        if (state == CrossState.Valid) d.FillCircle(cx, cy, TargetLook.CrossDot * u, colour);
    }
}
