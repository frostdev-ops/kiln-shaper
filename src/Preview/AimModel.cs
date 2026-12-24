using System.Globalization;
using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Ops;
using KilnShaper.Panel;
using KilnShaper.Protocol;

namespace KilnShaper.Preview;

/// <summary>What has the clicks, as far as the world's aim drawing cares.</summary>
internal enum AimToolKind
{
    /// <summary>Nothing of Shaper's is in use (no mode, no wand, no brush in hand): no aim is drawn.</summary>
    None,
    /// <summary>Shaper mode with no tool armed, or the Shaper Wand: clicks set the area's corners.</summary>
    Corners,
    /// <summary>A brush: the Shaper Brush in hand or a brush armed from the panel (ring, card, <c>//brush</c>).</summary>
    Brush,
    /// <summary>A tool whose ghost follows the aim: shapes, clear cube, paste and blueprint placement.</summary>
    Aimed,
    /// <summary>The props placement tool (it draws its own ghost and highlights the aimed object).</summary>
    Props,
    /// <summary>The curve tool (its swept path is drawn as it goes).</summary>
    Curve,
    /// <summary>The outline tool: clicks add outline points.</summary>
    Outline,
    /// <summary>Any other armed tool.</summary>
    Other,
}

/// <summary>What the world shows at the aim this frame (<see cref="AimRules.Marker"/>).</summary>
internal enum AimMarker
{
    /// <summary>Nothing (no tool, no target, or the target source draws its own).</summary>
    None,
    /// <summary>A small aim dot on the aimed cell (corners before the first one, with a faint cell outline).</summary>
    AimDot,
    /// <summary>A live ghost of the chosen shape (box, sphere, ellipsoid, cylinder) from the corner already set to the aim,
    /// with its size or radius (<see cref="AreaGhost"/>).</summary>
    CornerGhost,
    /// <summary>The outline being drawn: its points, its sides, the side to the aim and the closing side back to the first.</summary>
    OutlineGhost,
    /// <summary>The brush's footprint ring on the surface at its size, with its strength ring.</summary>
    BrushFootprint,
    /// <summary>The aimed tool's footprint, gliding after the aim and snapped to the grid.</summary>
    AimedGhost,
    /// <summary>A small dot only: the tool draws its own ghost (props, curve).</summary>
    ToolDot,
    /// <summary>The terrain eyedropper's reticle while a sample is being taken.</summary>
    SampleReticle,
}

/// <summary>A tool that tells the aim drawing how it looks (the panel's brush and aimed tools). Read on the client tick.</summary>
internal interface IAimLookTool
{
    /// <summary>What the aim should show for this tool now (size, strength and lift included).</summary>
    AimToolState AimLook { get; }
}

/// <summary>A brush as the footprint draws it.</summary>
/// <param name="Kind">add, dig, smooth, paint, flatten or replace.</param>
/// <param name="Size">Radius in cells.</param>
/// <param name="Strength">0..1.</param>
/// <param name="Falloff">none (firm), linear (fading) or smooth (soft).</param>
/// <param name="Material">The paint or add material (0: the ground's own).</param>
/// <param name="Lift">Q+wheel cells above (below) the landing.</param>
internal readonly record struct BrushLook(string Kind, double Size, double Strength, string Falloff, byte Material, int Lift)
{
    /// <summary>A brush that adds lands in front of the face it meets; every other kind lands in the ground.</summary>
    public bool Adds => Kind == "add";

    /// <summary>The ring's colour: blue for add/raise, red for dig, neutral for smooth/flatten, the material's swatch for
    /// paint and replace (blue-tinted when no material is set).</summary>
    public Color Colour => Kind switch
    {
        "dig" => TargetLook.BrushDig,
        "smooth" or "flatten" => TargetLook.BrushNeutral,
        "paint" or "replace" => Material == 0 ? TargetLook.Mix(TargetLook.BrushAdd, TargetLook.BrushNeutral, .5f)
            : TerrainSampleHud.SwatchFor(Material).WithAlpha(TargetLook.BrushAdd.A),
        _ => TargetLook.BrushAdd,
    };

    /// <summary>The inner (full-strength) ring's share of the radius.</summary>
    public double Core => Falloff switch
    {
        "linear" => TargetLook.CoreFading,
        "smooth" => TargetLook.CoreSoft,
        _ => TargetLook.CoreFirm,
    };

    /// <summary>The held Shaper Brush's preset.</summary>
    public static BrushLook Of(BrushPreset preset, int lift) =>
        new(preset.Kind, Finite(preset.Size, 4), Math.Clamp(Finite(preset.Strength, 1), 0, 1), preset.Falloff, FirstMaterial(preset.Pattern), lift);

    /// <summary>A panel brush's settings (the request keys <see cref="BrushDabTool"/> dabs with).</summary>
    public static BrushLook Of(IReadOnlyDictionary<string, string> settings, int lift)
    {
        string kind = settings.GetValueOrDefault(ShaperToolIds.Kind) ?? "add";
        double size = Number(settings, ShaperToolIds.Radius, Number(settings, ShaperToolIds.Size, 4));
        double strength = Math.Clamp(Number(settings, ShaperToolIds.Strength, 1), 0, 1);
        string falloff = settings.GetValueOrDefault("falloff") ?? BrushPreset.EdgeToFalloff(settings.GetValueOrDefault("edge")) ?? "none";
        byte material = FirstMaterial(settings.GetValueOrDefault(ShaperToolIds.Pattern));
        if (material == 0) material = FirstMaterial(settings.GetValueOrDefault(ShaperToolIds.Material));
        return new(kind, size, strength, falloff, material, lift);
    }

    /// <summary>Swap material before the player has said which material to change: the server would refuse each dab.</summary>
    public static bool WantsChange(IReadOnlyDictionary<string, string>? settings) =>
        string.Equals(settings?.GetValueOrDefault(ShaperToolIds.Kind), "replace", StringComparison.OrdinalIgnoreCase) && !settings!.ContainsKey(ShaperToolIds.From);

    /// <summary>The first material number of a pattern ("9", "9:2,12:1"); 0 for none or "none".</summary>
    internal static byte FirstMaterial(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return 0;
        var s = pattern.AsSpan().Trim();
        int end = s.IndexOfAny(':', ',');
        if (end >= 0) s = s[..end];
        return byte.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out byte m) ? m : (byte)0;
    }

    private static double Number(IReadOnlyDictionary<string, string> p, string key, double fallback) =>
        double.TryParse(p.GetValueOrDefault(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v) ? v : fallback;

    private static double Finite(double v, double fallback) => double.IsFinite(v) ? v : fallback;
}

/// <summary>How an aimed tool's footprint follows from its aim cell: the box the tool sends, so the ghost shows what a click
/// covers. Shapes are centred on the aim, columns stand on it; <see cref="Held"/>: by the middle of the side nearest the player (an
/// arch, the copy); <see cref="Line"/>: from its start to the aim; <see cref="Point"/>: a copy whose size the server never said.</summary>
internal enum AimShapeKind { Point, Shape, Column, ClearCube, Held, Line }

/// <summary>What the ghost draws inside its box.</summary>
internal enum AimFigure { Box, Ball, Cylinder, Cone, Pyramid, Wedge, Arch, Line, Walls, RoundWalls }

/// <summary>An aimed tool's footprint rule (<see cref="Box"/>).</summary>
/// <param name="WedgeLow">The Wedge's low side (null for every other tool, or a Face-me wedge with no camera).</param>
/// <param name="WedgeDegrees">The Wedge's preset angle, 0 for Free.</param>
/// <param name="Reach">How many cells the tool builds past the box it sends: a Thick line runs between its two ends and is thicker than
/// one cell all along (<see cref="Shown"/>).</param>
internal readonly record struct AimShape(AimShapeKind Kind, int Radius = 0, int Height = 0, int Size = 0, bool Centered = false, int Lift = 0,
    Selections.ShaperFace? WedgeLow = null, int WedgeDegrees = 0, int Reach = 0)
{
    private static readonly HashSet<string> Shapes = new(ShapeChoices.All.Select(s => s.Id), StringComparer.Ordinal);

    /// <summary>The tool strip says how big it is ("9 cells across · 8 high"), so its ghost doesn't. A Thick line's length is only
    /// here: the strip says how thick it is.</summary>
    public bool SizeOnStrip => Kind is not (AimShapeKind.Point or AimShapeKind.Line);
    public AimFigure Figure { get; init; }
    /// <summary>Of <see cref="AimShapeKind.Held"/>: the side toward the player. It goes away from them, starting at the aimed cell.</summary>
    public Selections.ShaperFace Front { get; init; } = Selections.ShaperFace.South;
    /// <summary>An arch's cells from front to back.</summary>
    public int Depth { get; init; } = 1;
    /// <summary>How thick an arch's band is.</summary>
    public int Band { get; init; } = 1;
    /// <summary>The copy's cells.</summary>
    public CellBox? Copy { get; init; }
    /// <summary>The piece placed last, when "Line up with the last piece" is on (<see cref="AimShapeKind.Held"/> with <see cref="Copy"/>).</summary>
    public CellBox? AlignTo { get; init; }
    /// <summary>Q+wheel cells above (below) <see cref="AlignTo"/> when lining up with it (counted from the lift used to place it,
    /// so that lift is never counted twice).</summary>
    public int AlignLift { get; init; }
    /// <summary>A line's first end, once it is set.</summary>
    public CellPos? Start { get; init; }
    /// <summary>The marked corners, for a line on a server that isn't told its two ends (<see cref="Ends"/>).</summary>
    public (CellPos? Pos1, CellPos? Pos2)? Corners { get; init; }

    /// <summary>The same shape as a server up to 1.7.2 makes it (<see cref="Protocol.ServerCan.AimedShapes"/>): an arch across X, a line
    /// cut at its box.</summary>
    public AimShape OnOldServer(CellPos? pos1, CellPos? pos2) => Figure switch
    {
        AimFigure.Arch when !AcrossX => this with { Front = Selections.ShaperFace.South },
        AimFigure.Line => this with { Reach = 0, Corners = (pos1, pos2) },
        _ => this,
    };

    /// <summary>Where a line runs for a click at <paramref name="aim"/>. An old server takes the marked corners where they lie in the
    /// line's box, and the box's lowest and highest cell where they don't.</summary>
    public (CellPos A, CellPos Z) Ends(CellPos aim)
    {
        var end = Lifted(aim);
        if (Corners is not { } marked || Box(aim) is not { } b) return (Start ?? end, end);
        return (marked.Pos1 is { } a && b.Contains(a) ? a : b.Min,
            marked.Pos2 is { } z && b.Contains(z) ? z : new(b.X + b.SizeX - 1, b.Y + b.SizeY - 1, b.Z + b.SizeZ - 1));
    }

    /// <summary>The copy, <paramref name="size"/> cells, held by the side toward the player. Null size: the server never said it.
    /// <paramref name="alignTo"/>: the piece placed last when "Line up with the last piece" is on, with <paramref name="alignLift"/>
    /// counted from the lift used to place it.</summary>
    public static AimShape OfCopy(CellBox? size, Selections.ShaperFace? front, int lift, CellBox? alignTo = null, int alignLift = 0) =>
        size is not { } copy ? new(AimShapeKind.Point, Lift: lift)
        : new(AimShapeKind.Held, Lift: lift) { Copy = copy, Front = front ?? WedgeOperation.FallbackFacing, AlignTo = alignTo, AlignLift = alignLift };

    /// <summary>The footprint rule of <paramref name="operation"/> with <paramref name="parameters"/> and a Q+wheel
    /// <paramref name="lift"/> (cells). <paramref name="look"/>: the side toward the camera, for a Face-me wedge.</summary>
    public static AimShape Of(string operation, IReadOnlyDictionary<string, string>? parameters, int lift, Selections.ShaperFace? look = null)
    {
        if (operation == "clearcube")
        {
            int size = int.TryParse(parameters?.GetValueOrDefault(ShaperToolIds.Size), NumberStyles.Integer, CultureInfo.InvariantCulture, out int s)
                ? Math.Clamp(s, ClearCubeOperation.MinSize, ClearCubeOperation.MaxSize) : ClearCubeOperation.DefaultSize;
            bool centered = parameters?.GetValueOrDefault("anchor") is "center" or "centre";
            return new(AimShapeKind.ClearCube, Size: size, Centered: centered, Lift: lift);
        }
        if (operation == "brush" || Shapes.Contains(operation))
        {
            double r = double.TryParse(parameters?.GetValueOrDefault(ShaperToolIds.Radius) ?? "4", NumberStyles.Float, CultureInfo.InvariantCulture, out double v) &&
                double.IsFinite(v) ? Math.Clamp(Math.Ceiling(v), 0, BrushPreset.MaxSize) : 4;
            int radius = Math.Clamp((int)r, 1, BrushPreset.MaxSize);
            int height = int.TryParse(parameters?.GetValueOrDefault(ShaperToolIds.Height) ?? "8", out int h) ? Math.Clamp(h, 1, KernelArgs.NoMax) : 8;
            // A floor is one row; a ball is as high as it is wide; the oval has a height and, like the ball, is centred on the aim.
            string? kind = parameters?.GetValueOrDefault(ShaperToolIds.Kind);
            if (ShapeChoices.IsFloor(operation, kind)) height = 1;
            else if (!ShapeChoices.HasHeight(operation, kind)) height = (int)Math.Min(2L * radius + 1, int.MaxValue);
            bool column = operation is "cyl" or "masonry" or "cone" or "pyramid" or "wedge";
            int thickness = int.TryParse(parameters?.GetValueOrDefault(ShaperToolIds.Thickness), NumberStyles.Integer, CultureInfo.InvariantCulture, out int thick)
                ? Math.Clamp(thick, 1, KernelArgs.NoMax) : 1;
            if (operation == "wedge")
            {
                bool facing = WedgeOptions.TryFacing(parameters?.GetValueOrDefault(ShaperToolIds.Facing), out var low);
                WedgeOptions.TryAngle(parameters?.GetValueOrDefault(ShaperToolIds.Angle), out int degrees);
                return new(AimShapeKind.Column, radius, height, Lift: lift, WedgeLow: facing ? low ?? look : look, WedgeDegrees: degrees) { Figure = AimFigure.Wedge };
            }
            if (operation == "arch")
            {
                WedgeOptions.TryFacing(parameters?.GetValueOrDefault(ShaperToolIds.Facing), out var front);
                int depth = int.TryParse(parameters?.GetValueOrDefault(ShaperToolIds.Depth), NumberStyles.Integer, CultureInfo.InvariantCulture, out int d)
                    ? Math.Clamp(d, 1, KernelArgs.NoMax) : thickness;
                return new(AimShapeKind.Held, radius, height, Lift: lift)
                { Figure = AimFigure.Arch, Front = front ?? look ?? WedgeOperation.FallbackFacing, Depth = depth, Band = thickness };
            }
            if (operation == "line") return new(AimShapeKind.Line, Lift: lift, Reach: thickness / 2) { Figure = AimFigure.Line };
            return new(column ? AimShapeKind.Column : AimShapeKind.Shape, radius, height, Lift: lift)
            {
                Figure = operation switch
                {
                    "sphere" or "hollowsphere" or "ellipsoid" => AimFigure.Ball,
                    "cyl" => AimFigure.Cylinder,
                    "cone" => AimFigure.Cone,
                    "pyramid" => AimFigure.Pyramid,
                    _ => kind switch
                    {
                        nameof(KilnShaper.Core.Ops.MasonryKind.BoxWalls) => AimFigure.Walls,
                        nameof(KilnShaper.Core.Ops.MasonryKind.RoundWalls) => AimFigure.RoundWalls,
                        nameof(KilnShaper.Core.Ops.MasonryKind.RoundSolid) or nameof(KilnShaper.Core.Ops.MasonryKind.RoundFloor) => AimFigure.Cylinder,
                        _ => AimFigure.Box,
                    },
                },
            };
        }
        return new(AimShapeKind.Point, Lift: lift);
    }

    /// <summary>The cell it starts at for a click at <paramref name="aim"/>. The aimed cell is the empty one in front of a wall; an arch
    /// starts in the wall itself, or a thin one would stand before it and open nothing.</summary>
    public CellPos Anchor(CellPos aim, AimRay? ray) =>
        Figure == AimFigure.Arch && ray is { Solid: { } solid, Outside: { } outside } && outside == aim && solid.Y == outside.Y ? solid : aim;

    /// <summary>The cells the tool would cover when clicked at <paramref name="aim"/> (lift applied), or null for a point
    /// or a box past the world's cell range.</summary>
    public CellBox? Box(CellPos aim) => Box(aim, out _);

    /// <summary>The cells the tool would cover when clicked at <paramref name="aim"/>, and which side of <see cref="AlignTo"/> it lined
    /// up with (null when free or when aligning is off).</summary>
    public CellBox? Box(CellPos aim, out Selections.ShaperFace? alignedSide)
    {
        alignedSide = null;
        try
        {
            if (Kind == AimShapeKind.Held && Copy is { } copy && AlignTo is { } last &&
                TryAlign(aim, copy, last, AlignLift, out var aligned, out alignedSide))
            {
                _ = (checked(aligned.X + aligned.SizeX), checked(aligned.Y + aligned.SizeY), checked(aligned.Z + aligned.SizeZ));
                return aligned;
            }
            var at = new CellPos(aim.X, checked(aim.Y + Lift), aim.Z);
            CellBox? box = Kind switch
            {
                AimShapeKind.Shape => new CellBox(checked(at.X - Radius), checked(at.Y - (Height - 1) / 2), checked(at.Z - Radius),
                    checked(2 * Radius + 1), Height, checked(2 * Radius + 1)),
                AimShapeKind.Column => new CellBox(checked(at.X - Radius), at.Y, checked(at.Z - Radius),
                    checked(2 * Radius + 1), Height, checked(2 * Radius + 1)),
                AimShapeKind.ClearCube => ClearCubeOperation.CubeBox(at, Size, Size, Centered),
                AimShapeKind.Held when Copy is { } heldCopy => HeldBox(at, heldCopy.SizeX, heldCopy.SizeY, heldCopy.SizeZ),
                AimShapeKind.Held => AcrossX ? HeldBox(at, checked(2 * Radius + 1), Height, Depth) : HeldBox(at, Depth, Height, checked(2 * Radius + 1)),
                AimShapeKind.Line => CellBox.FromCorners(Start ?? at, at),
                _ => null,
            };
            // Its far corner must be a cell too, or the drawing would wrap round the world.
            if (box is { } b) _ = (checked(b.X + b.SizeX), checked(b.Y + b.SizeY), checked(b.Z + b.SizeZ));
            return box;
        }
        catch (OverflowException) { alignedSide = null; return null; }
    }

    /// <summary>Lines a held copy up beside or on top of <paramref name="last"/> from the aimed cell alone: beside on one level
    /// axis within its size plus two cells (any height), or on top when within both level axes at or above <paramref name="last"/>'s
    /// bottom. False anywhere else (including diagonals).</summary>
    private static bool TryAlign(CellPos aim, CellBox copy, CellBox last, int lift, out CellBox box, out Selections.ShaperFace? side)
    {
        if (copy.SizeX <= 0 || copy.SizeY <= 0 || copy.SizeZ <= 0 || last.SizeX <= 0 || last.SizeY <= 0 || last.SizeZ <= 0)
        {
            box = default; side = null;
            return false;
        }
        long ax = aim.X, ay = aim.Y, az = aim.Z;
        long lx0 = last.X, ly0 = last.Y, lz0 = last.Z;
        long lx1 = lx0 + last.SizeX, ly1 = ly0 + last.SizeY, lz1 = lz0 + last.SizeZ;
        int sx = copy.SizeX, sy = copy.SizeY, sz = copy.SizeZ;
        bool inX = ax >= lx0 && ax < lx1, inZ = az >= lz0 && az < lz1;

        long x, y, z;
        if (inZ && ax < lx0 && lx0 - ax <= sx + 2L)
        {
            side = Selections.ShaperFace.West;
            x = lx0 - sx; y = ly0 + lift; z = SnapAlong(az, lz0, last.SizeZ, sz);
        }
        else if (inZ && ax >= lx1 && ax - lx1 < sx + 2L)
        {
            side = Selections.ShaperFace.East;
            x = lx1; y = ly0 + lift; z = SnapAlong(az, lz0, last.SizeZ, sz);
        }
        else if (inX && az < lz0 && lz0 - az <= sz + 2L)
        {
            side = Selections.ShaperFace.South;
            x = SnapAlong(ax, lx0, last.SizeX, sx); y = ly0 + lift; z = lz0 - sz;
        }
        else if (inX && az >= lz1 && az - lz1 < sz + 2L)
        {
            side = Selections.ShaperFace.North;
            x = SnapAlong(ax, lx0, last.SizeX, sx); y = ly0 + lift; z = lz1;
        }
        else if (inX && inZ && ay >= ly0)
        {
            side = Selections.ShaperFace.Up;
            x = SnapAlong(ax, lx0, last.SizeX, sx); y = ly1 + lift; z = SnapAlong(az, lz0, last.SizeZ, sz);
        }
        else
        {
            box = default; side = null;
            return false;
        }
        box = checked(new CellBox((int)x, (int)y, (int)z, sx, sy, sz));
        return true;
    }

    // Along a shared side: snap to the nearer end (low on low, high on high) if at most half of s from the centred placement, else free.
    private static long SnapAlong(long aim, long l0, long lSize, int s)
    {
        long free = aim - (s - 1) / 2;
        long lo = l0, hi = l0 + lSize - s;
        long dLo = Math.Abs(free - lo), dHi = Math.Abs(free - hi);
        return Math.Min(dLo, dHi) <= s / 2 ? (dLo <= dHi ? lo : hi) : free;
    }

    /// <summary>It stands across X: its front looks north or south.</summary>
    public bool AcrossX => Front is Selections.ShaperFace.North or Selections.ShaperFace.South;

    private CellBox HeldBox(CellPos at, int x, int y, int z) => checked(AcrossX
        ? new(at.X - (x - 1) / 2, at.Y, Front == Selections.ShaperFace.South ? at.Z : at.Z - (z - 1), x, y, z)
        : new(Front == Selections.ShaperFace.West ? at.X : at.X - (x - 1), at.Y, at.Z - (z - 1) / 2, x, y, z));

    /// <summary>The cells the tool builds when clicked at <paramref name="aim"/>: <see cref="Box"/>, and past it on every side by
    /// <see cref="Reach"/>. This is what the ghost shows.</summary>
    public CellBox? Shown(CellPos aim)
    {
        if (Box(aim) is not { } b || Reach == 0) return Box(aim);
        try
        {
            var box = checked(new CellBox(b.X - Reach, b.Y - Reach, b.Z - Reach, b.SizeX + 2 * Reach, b.SizeY + 2 * Reach, b.SizeZ + 2 * Reach));
            _ = (checked(box.X + box.SizeX), checked(box.Y + box.SizeY), checked(box.Z + box.SizeZ));
            return box;
        }
        catch (OverflowException) { return null; }
    }

    /// <summary>The aim cell with the lift, for a point tool's dot.</summary>
    public CellPos Lifted(CellPos aim) => new(aim.X, (int)Math.Clamp((long)aim.Y + Lift, int.MinValue, int.MaxValue), aim.Z);
}

/// <summary>Everything the aim drawing needs to know about the tool in use, from one client tick.</summary>
/// <param name="Kind">What has the clicks.</param>
/// <param name="Brush">A brush's look.</param>
/// <param name="Shape">An aimed tool's footprint rule.</param>
/// <param name="Area">The shape the corners make (corners only).</param>
/// <param name="Points">The outline being drawn (outline tool only; the client's snapshot, never changed in place).</param>
internal readonly record struct AimToolState(AimToolKind Kind, BrushLook? Brush = null, AimShape? Shape = null,
    Selections.AreaForm Area = Selections.AreaForm.Box, CellPos[]? Points = null)
{
    /// <summary>An aimed tool that is set down: its shape there, and the cell it starts at.</summary>
    public (AimShape Shape, CellPos At)? Down { get; init; }
    /// <summary>Set down, but its preview isn't there yet: the ghost stands in for it.</summary>
    public bool Building { get; init; }
    /// <summary>The crosshair is on the preview, so a click makes it: nothing follows the crosshair.</summary>
    public bool OnPreview { get; init; }

    public static AimToolState ForBrush(BrushLook brush) => new(AimToolKind.Brush, Brush: brush);

    public static AimToolState ForShape(AimShape shape) => new(AimToolKind.Aimed, Shape: shape);
}

/// <summary>Holds one <see cref="AimToolState"/> so it crosses from the client tick to the render thread whole.</summary>
internal sealed class AimToolBox(AimToolState state)
{
    public AimToolState State { get; } = state;
}

/// <summary>The targeting rules, pure: which tool kind has the clicks and what the world shows at the aim.</summary>
internal static class AimRules
{
    /// <summary>What has the clicks: outside Shaper mode the Shaper Brush in hand (a brush), else the wand (corners, or
    /// its curve tool); in Shaper mode the armed tool, or corners with none.</summary>
    public static AimToolKind Classify(bool modeOn, bool heldBrush, bool wandHeld, IShaperTool? armed, IShaperTool? wandTool)
    {
        if (!modeOn)
        {
            if (heldBrush) return AimToolKind.Brush;
            if (wandHeld) return wandTool is null ? AimToolKind.Corners : KindOf(wandTool);
            return AimToolKind.None;
        }
        return armed is null ? AimToolKind.Corners : KindOf(armed);
    }

    /// <summary>The kind of an armed tool.</summary>
    public static AimToolKind KindOf(IShaperTool tool) => tool switch
    {
        IAimLookTool look => look.AimLook.Kind,
        Selections.CurveTool => AimToolKind.Curve,
        Selections.OutlineTool => AimToolKind.Outline,
        Props.PropsPlacementTool => AimToolKind.Props,
        _ => AimToolKind.Other,
    };

    /// <summary>The look of an armed tool (a brush's size and strength, an aimed tool's footprint).</summary>
    public static AimToolState LookOf(IShaperTool tool) => tool is IAimLookTool look ? look.AimLook : new(KindOf(tool));

    /// <summary>What the world shows at the aim. A brush always shows its footprint and never the aimed cell's box (owner
    /// 12-20: "when brushing the gold box needs to not be there"), whichever way it was armed and whatever the target source.</summary>
    /// <param name="kind">The tool in use.</param>
    /// <param name="target">This frame's target (null: none).</param>
    /// <param name="oneCorner">The next corner click makes the area (<see cref="OneCorner"/>).</param>
    /// <param name="sampling">The terrain eyedropper is taking a sample.</param>
    /// <param name="ownMarker">The target source draws its own marker (plan view).</param>
    /// <param name="showArea">The area shows (Shaper mode or the Shaper Wand in hand): false leaves out the area's markers.</param>
    public static AimMarker Marker(AimToolKind kind, ShaperTarget? target, bool oneCorner, bool sampling, bool ownMarker, bool showArea = true)
    {
        if (ownMarker || kind == AimToolKind.None) return AimMarker.None;
        if (target is not { IsAvailable: true }) return AimMarker.None;
        if (sampling) return AimMarker.SampleReticle;
        // The area's markers (the corner dot, the next corner's ghost, the outline being drawn, a curve point's dot) show only
        // where the area does (Shaper mode, or the wand in hand).
        if (!showArea && kind is AimToolKind.Corners or AimToolKind.Outline or AimToolKind.Curve) return AimMarker.None;
        return kind switch
        {
            // In the air a brush still follows its view ray to the ground (the server's reach): the footprint shows dashed.
            AimToolKind.Brush => AimMarker.BrushFootprint,
            AimToolKind.Aimed => AimMarker.AimedGhost,
            AimToolKind.Corners => oneCorner ? AimMarker.CornerGhost : AimMarker.AimDot,
            AimToolKind.Outline => AimMarker.OutlineGhost,
            _ => AimMarker.ToolDot,
        };
    }

    /// <summary>Whether <paramref name="marker"/> outlines the aimed cell (only the corner dot does, faintly).</summary>
    public static bool OutlinesAimCell(AimMarker marker) => marker == AimMarker.AimDot && TargetLook.AimCellAlpha > 0;

    /// <summary>Exactly one of the corners is set, and a click at <paramref name="aim"/> makes the area with it: one farther away starts
    /// a new area there, as the server does (<see cref="Selections.AreaShapes.TooFar(CellPos, CellPos, double)"/>).</summary>
    public static bool OneCorner(ShaperSelectionState s, CellPos? aim, double cellSize) => (s.Pos1 is null) != (s.Pos2 is null) &&
        !(aim is { } at && (s.Pos1 ?? s.Pos2) is { } corner && Selections.AreaShapes.TooFar(at, corner, cellSize));
}

/// <summary>What the corner ghost draws (<see cref="AreaGhost"/>).</summary>
internal enum GhostShape { Box, Sphere, Ellipsoid, Cylinder }

/// <summary>The corner ghost of a chosen shape, pure: what the next corner click at the aim would make.</summary>
/// <param name="Shape">How it draws.</param>
/// <param name="Box">The cells it spans (a sphere: its cube).</param>
/// <param name="Centre">A sphere's centre cell.</param>
/// <param name="Radius">A sphere's radius in cells (<see cref="Selections.AreaShapes.Radius"/>).</param>
internal readonly record struct AreaGhost(GhostShape Shape, CellBox Box, CellPos Centre = default, double Radius = 0)
{
    /// <summary>The ghost with one corner set and the aim at <paramref name="aim"/>: a sphere around corner 1 (its centre)
    /// through the aim, or around the aim through corner 2 when only that one is set; the box, ellipsoid or cylinder between the
    /// corner and the aim. Null with no corner, or past the world's cell range.</summary>
    public static AreaGhost? Of(Selections.AreaForm area, CellPos? pos1, CellPos? pos2, CellPos aim)
    {
        try
        {
            if (area == Selections.AreaForm.Sphere)
            {
                if (pos1 is null && pos2 is null) return null;
                var centre = pos1 ?? aim;
                var edge = pos1 is null ? pos2!.Value : aim;
                double r = Selections.AreaShapes.Radius(centre, edge);
                return new AreaGhost(GhostShape.Sphere, Selections.AreaShapes.SphereWire(centre, r).Bounds, centre, r);
            }
            if ((pos1 ?? pos2) is not { } corner) return null;
            var box = CellBox.FromCorners(corner, aim);
            _ = (checked(box.X + box.SizeX), checked(box.Y + box.SizeY), checked(box.Z + box.SizeZ));
            var shape = area switch
            {
                Selections.AreaForm.Ellipsoid => GhostShape.Ellipsoid,
                Selections.AreaForm.Cylinder => GhostShape.Cylinder,
                _ => GhostShape.Box,
            };
            return new AreaGhost(shape, box);
        }
        catch (OverflowException) { return null; }
    }

    /// <summary>The cells an outline would span with the next point at <paramref name="aim"/> (its size label).</summary>
    public static CellBox OutlineBounds(CellPos[] points, CellPos aim)
    {
        int minX = aim.X, minY = aim.Y, minZ = aim.Z, maxX = aim.X, maxY = aim.Y, maxZ = aim.Z;
        foreach (var p in points)
        {
            minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X);
            minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y);
            minZ = Math.Min(minZ, p.Z); maxZ = Math.Max(maxZ, p.Z);
        }
        return new CellBox(minX, minY, minZ, (int)Math.Min(int.MaxValue, (long)maxX - minX + 1), (int)Math.Min(int.MaxValue, (long)maxY - minY + 1),
            (int)Math.Min(int.MaxValue, (long)maxZ - minZ + 1));
    }

    /// <summary>Whether the outline ghost closes back to the first point (two points or more, so the aim makes a third).</summary>
    public static bool OutlineCloses(int points) => points >= 2;
}

/// <summary>Where a brush footprint sits for a target, pure.</summary>
internal static class BrushFootprint
{
    /// <summary>Where the ring's middle goes: on the surface the crosshair meets, over the cell the brush lands in, raised by its
    /// lift. <paramref name="onSurface"/> is false when the aim met no surface in reach: the ring then sits at the air point (the
    /// server may still find ground further along the ray).</summary>
    /// <param name="target">The aim.</param>
    /// <param name="grid">The server's cells.</param>
    /// <param name="brush">The brush.</param>
    /// <param name="facing">Which way the surface faces (length 1).</param>
    /// <param name="landed">The server's own landing, lift included: it moves the middle along the surface when it is right beside it.</param>
    /// <param name="onSurface">The aim met a surface in reach.</param>
    /// <param name="surface">The middle without the lift.</param>
    public static WorldPosition Place(ShaperTarget target, ShaperGrid grid, BrushLook brush, Vector3 facing, WorldPosition? landed,
        out bool onSurface, out WorldPosition surface)
    {
        double lift = brush.Lift * grid.CellSize;
        onSurface = Landing(target, grid, brush, out var landing, out var point);
        if (!onSurface)
        {
            surface = landing;
            return landing with { Y = landing.Y + lift };
        }
        if (landed is { } own)
        {
            double dx = own.X - landing.X, dy = own.Y - lift - landing.Y, dz = own.Z - landing.Z;
            double off = dx * facing.X + dy * facing.Y + dz * facing.Z, near = TargetLook.HologramSnapCells * grid.CellSize;
            (dx, dy, dz) = (dx - off * facing.X, dy - off * facing.Y, dz - off * facing.Z);
            if (Math.Abs(dx) <= near && Math.Abs(dy) <= near && Math.Abs(dz) <= near) landing = new(landing.X + dx, landing.Y + dy, landing.Z + dz);
        }
        double above = (landing.X - point.X) * facing.X + (landing.Y - point.Y) * facing.Y + (landing.Z - point.Z) * facing.Z;
        surface = new WorldPosition(landing.X - above * facing.X, landing.Y - above * facing.Y, landing.Z - above * facing.Z);
        return surface with { Y = surface.Y + lift };
    }

    /// <summary>The middle of the cell the brush lands in, without its lift, and a point of the surface it meets (the hit itself, else
    /// the face between the solid cell and the one in front of it); false when the aim met no surface in reach.</summary>
    public static bool Landing(ShaperTarget target, ShaperGrid grid, BrushLook brush, out WorldPosition landing, out WorldPosition point)
    {
        if (target.Ray is { Solid: { } solid, Outside: { } outside })
        {
            landing = grid.CenterOf(brush.Adds ? outside : solid);
            point = target.SurfacePoint ?? Mid(grid.CenterOf(solid), grid.CenterOf(outside));
            return true;
        }
        landing = grid.CenterOf(target.Cell);
        bool met = !target.InAir && target.Kind != ShaperTargetKind.Air;
        point = !met ? landing : target.SurfacePoint ?? (target.SolidCell is { } s && s != target.Cell ? Mid(grid.CenterOf(s), landing) : landing);
        return met;
    }

    /// <summary>The ring's radius in metres: the brush radius, at least half a cell (a size 0 brush still shows one), as the
    /// hologram's ring.</summary>
    public static double Radius(double size, ShaperGrid grid) =>
        Math.Max((double.IsFinite(size) ? Math.Max(0, size) : 0) * grid.CellSize, grid.CellSize / 2);

    /// <summary>Segments for a circle of <paramref name="metres"/>: smooth when big, cheap when small.</summary>
    public static int Segments(double metres) =>
        Math.Clamp((int)(metres * TargetLook.SegmentsPerMetre), TargetLook.MinSegments, TargetLook.MaxSegments);

    /// <summary>How many cells a brush or a shape of <paramref name="size"/> cells from its middle is across.</summary>
    public static int Across(double size) => 2 * (int)Math.Floor(Math.Max(0, size)) + 1;

    /// <summary>The label after a wheel change: "9 across · 60%", as wide as the strip says.</summary>
    public static string Label(BrushLook b) => ShaperLocale.Get("aim.brush_size", Across(b.Size), (int)Math.Round(b.Strength * 100));

    private static WorldPosition Mid(WorldPosition a, WorldPosition b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2, (a.Z + b.Z) / 2);
}

/// <summary>Exponential follow in time (not frames): a value eases toward its target with time constant tau.</summary>
internal static class Follow
{
    /// <summary><paramref name="current"/> moved toward <paramref name="target"/> over <paramref name="dtMs"/>; tau 0 or a
    /// step past <paramref name="jump"/> snaps, and it lands exactly once within <paramref name="settle"/>.</summary>
    public static double Step(double current, double target, double dtMs, double tauMs, double jump = double.PositiveInfinity, double settle = 1e-3)
    {
        if (!double.IsFinite(current) || !double.IsFinite(target)) return target;
        if (tauMs <= 0 || Math.Abs(target - current) > jump) return target;
        if (dtMs <= 0) return current;
        double next = target + (current - target) * Math.Exp(-dtMs / tauMs);
        return Math.Abs(next - target) <= settle ? target : next;
    }
}

/// <summary>Which way the brush's ring lies. The crosshair knows the one spot it meets, the server the ground over the brush's whole
/// size (<see cref="HologramRing.Facing"/>), but only once the aim rests: that answer is kept while the brush stays near where it was
/// measured, so a big ring doesn't tip over every bump, nor when a stroke hides the hologram. Render thread.</summary>
internal sealed class BrushTilt
{
    private (WorldPosition At, Vector3 Facing, double Size)? measured;
    private Vector3 shown = Vector3.UnitY;
    private long at;
    private bool has;

    /// <summary>Forget everything: the next brush starts flat on its own surface.</summary>
    public void Reset() => (measured, has) = (null, false);

    /// <summary>The surface's direction for this frame, before any easing.</summary>
    public Vector3 Facing(ShaperTarget target, ShaperGrid grid, BrushLook brush, HologramRing? hologram)
    {
        if (hologram is { } h) measured = h.Facing is { } told ? (h.Centre, told, brush.Size) : null;
        if (!BrushFootprint.Landing(target, grid, brush, out var landing, out _)) return hologram?.Facing ?? Vector3.UnitY;
        var spot = target.SurfaceNormal;
        if (measured is { } m && m.Size == brush.Size && (spot is null || brush.Size >= TargetLook.BrushTiltMeasuredSize))
        {
            double near = Math.Max(TargetLook.HologramSnapCells, brush.Size / 2) * grid.CellSize;
            double dx = m.At.X - landing.X, dy = m.At.Y - brush.Lift * grid.CellSize - landing.Y, dz = m.At.Z - landing.Z;
            if (dx * dx + dy * dy + dz * dz <= near * near && (spot is not { } s || Vector3.Dot(s, m.Facing) >= TargetLook.BrushTiltAgrees)) return m.Facing;
        }
        return spot ?? Vector3.UnitY;
    }

    /// <summary>Turns toward <paramref name="target"/>; a first frame, a pause of over half a second and a turn past 120° land at once.</summary>
    public Vector3 Turn(Vector3 target, long now)
    {
        float dot = Vector3.Dot(shown, target);
        if (!has || now < at || now - at > 500 || dot < -.5f || dot > .99999f) shown = target;
        else shown = Vector3.Normalize(Vector3.Lerp(shown, target, (float)(1 - Math.Exp(-(now - at) / TargetLook.BrushTiltTauMs))));
        (at, has) = (now, true);
        return shown;
    }
}

/// <summary>A box (two world corners) gliding after a target box, time-based. Render thread.</summary>
internal sealed class EasedBox
{
    private WorldPosition min, max;
    private long at;
    private bool has;

    /// <summary>Forget the last place: the next <see cref="Update"/> starts at its target.</summary>
    public void Reset() => has = false;

    /// <summary>Glides toward the target box at <paramref name="now"/>; a first frame, a stale one (a pause of over half a
    /// second) or a far jump lands at once.</summary>
    public (WorldPosition Min, WorldPosition Max) Update(WorldPosition targetMin, WorldPosition targetMax, long now, double tauMs)
    {
        if (!has || now - at > 500 || now < at)
        {
            min = targetMin; max = targetMax; at = now; has = true;
            return (min, max);
        }
        double dt = now - at;
        at = now;
        double j = TargetLook.JumpMetres;
        min = new(Follow.Step(min.X, targetMin.X, dt, tauMs, j), Follow.Step(min.Y, targetMin.Y, dt, tauMs, j), Follow.Step(min.Z, targetMin.Z, dt, tauMs, j));
        max = new(Follow.Step(max.X, targetMax.X, dt, tauMs, j), Follow.Step(max.Y, targetMax.Y, dt, tauMs, j), Follow.Step(max.Z, targetMax.Z, dt, tauMs, j));
        return (min, max);
    }

    /// <summary>Whether it sits on <paramref name="targetMin"/>/<paramref name="targetMax"/> (snapped).</summary>
    public bool Settled(WorldPosition targetMin, WorldPosition targetMax) => has && min == targetMin && max == targetMax;
}

/// <summary>A number gliding after its target, time-based (the brush ring's radius). Render thread.</summary>
internal sealed class EasedNumber
{
    private double value;
    private long at;
    private bool has;

    public double Update(double target, long now, double tauMs)
    {
        if (!has || now - at > 500 || now < at)
        {
            value = target; at = now; has = true;
            return value;
        }
        value = Follow.Step(value, target, now - at, tauMs);
        at = now;
        return value;
    }

    public void Reset() => has = false;
}

/// <summary>A colour gliding toward its target, time-based (the crosshair ring's). It eases in floats and lands exactly: a
/// byte-by-byte mix would stop a few units short of its target, further at higher frame rates. Render thread.</summary>
internal sealed class EasedColour(Color start)
{
    private double r = start.R, g = start.G, b = start.B, a = start.A;
    private long at;

    /// <summary>Glides toward <paramref name="target"/> at <paramref name="now"/>; the first frame lands at once.</summary>
    public Color Update(Color target, long now, double tauMs)
    {
        double dt = at == 0 || now < at ? double.PositiveInfinity : now - at;
        at = Math.Max(1, now);
        r = Follow.Step(r, target.R, dt, tauMs, settle: .5); g = Follow.Step(g, target.G, dt, tauMs, settle: .5);
        b = Follow.Step(b, target.B, dt, tauMs, settle: .5); a = Follow.Step(a, target.A, dt, tauMs, settle: .5);
        return new Color(Byte(r), Byte(g), Byte(b), Byte(a));
    }

    private static byte Byte(double v) => (byte)Math.Clamp(Math.Round(v), 0, 255);
}

/// <summary>When the corners and the selection last changed, for their pulse and the selection's outline sweep. The first
/// state seen only sets the baseline (joining a world never pulses). Render thread.</summary>
internal sealed class SelectionMoments
{
    private bool seen;
    private CellPos? pos1, pos2;
    private CellBox? bounds;

    /// <summary>When corner 1, corner 2 and the selection were last set (0: not since the baseline).</summary>
    public long Pos1At { get; private set; }
    public long Pos2At { get; private set; }
    public long SweepAt { get; private set; }

    /// <summary>What is there at the next look is the baseline again.</summary>
    public void Forget() { seen = false; Pos1At = Pos2At = SweepAt = 0; }

    public void Observe(ShaperSelectionState s, long now)
    {
        var b = s.Selection?.Bounds;
        if (seen)
        {
            if (s.Pos1 is { } p1 && p1 != pos1) Pos1At = Math.Max(1, now);
            if (s.Pos2 is { } p2 && p2 != pos2) Pos2At = Math.Max(1, now);
            if (b is { } nb && nb != bounds) SweepAt = Math.Max(1, now);
        }
        seen = true;
        pos1 = s.Pos1; pos2 = s.Pos2; bounds = b;
    }
}

/// <summary>The crosshair ring's three looks.</summary>
internal enum CrossState
{
    /// <summary>Aimed at something the tool acts on: a tight gold ring with a dot.</summary>
    Valid,
    /// <summary>Aimed at nothing (the sky past reach): a wider muted ring.</summary>
    Nothing,
    /// <summary>No target (over a window, no camera) or the target says why not: warm.</summary>
    Unavailable,
}

/// <summary>The crosshair ring's rules, pure.</summary>
internal static class CrosshairLook
{
    /// <summary>The ring's state for <paramref name="target"/>.</summary>
    public static CrossState For(ShaperTarget? target) => target switch
    {
        null => CrossState.Unavailable,
        { IsAvailable: false } => CrossState.Unavailable,
        { InAir: true } => CrossState.Nothing,
        _ => CrossState.Valid,
    };

    /// <summary>The ring's resting radius (UI units) and colour for a state.</summary>
    public static (float Radius, Color Colour) Rest(CrossState state) => state switch
    {
        CrossState.Valid => (TargetLook.CrossValid, TargetLook.Gold),
        CrossState.Nothing => (TargetLook.CrossNothing, TargetLook.Muted),
        _ => (TargetLook.CrossUnavailable, TargetLook.Warm),
    };

    /// <summary>How far (0..1) the ring is pressed in at <paramref name="now"/> after a press at <paramref name="pressAt"/>:
    /// down fast, back out over the pulse.</summary>
    public static float Press(long now, long pressAt)
    {
        if (pressAt <= 0 || now < pressAt) return 0;
        long age = now - pressAt;
        if (age < ShaperUiMotion.PressMs) return ShaperUiMotion.Ease((float)age / ShaperUiMotion.PressMs);
        return 1 - ShaperUiMotion.Progress(now, pressAt + ShaperUiMotion.PressMs, ShaperUiMotion.PulseMs - ShaperUiMotion.PressMs);
    }
}

/// <summary>The aimed Wedge ghost's slope, pure: where along its run (0 low side, 1 rear) the slope reaches its highest point,
/// and how high that is (a share of the box's height). Free: (1, 1). A preset that reaches the top early: (where, 1), then
/// flat to the rear. One that never reaches it: (1, how far it gets).</summary>
internal static class WedgeGhost
{
    public static (double RunAt, double TopAt) Profile(int run, int height, int degrees)
    {
        if (run <= 0 || height <= 0 || degrees == Core.Ops.WedgeSlope.Free || !Core.Ops.WedgeSlope.Valid(degrees)) return (1, 1);
        double rise = Core.Ops.WedgeSlope.Rise(run, height, degrees), reach = rise * run;
        return reach >= height ? (height / reach, 1) : (1, reach / height);
    }
}
