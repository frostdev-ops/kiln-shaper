using Kiln;

namespace KilnShaper.Preview;

/// <summary>Every visual parameter of the in-world targeting (aim, brush footprint, area corners, aimed ghosts, props
/// highlight, crosshair ring) in one place, so the owner's in-game feedback is a one-line change here. Times are monotonic
/// milliseconds; sizes are metres in the world and UI units (times the HUD scale) on screen.
/// <para>Colour language shared with the panel: gold = selected, focus or ready; cream = hover; green = success; warm red =
/// refusal or danger; muted = unavailable. Brushes keep the hologram's blue (adds) and red (removes).</para></summary>
internal static class TargetLook
{
    // ---- colours ----

    /// <summary>Ready, aimed at something a click acts on.</summary>
    public static readonly Color Gold = new(255, 214, 120, 230);
    /// <summary>Hover-like aim hints that aren't a commitment (the small aim dot).</summary>
    public static readonly Color Cream = new(246, 236, 210, 220);
    /// <summary>A corner just set, a selection just made.</summary>
    public static readonly Color Success = new(120, 224, 140, 240);
    /// <summary>Refused, out of reach, unavailable with a reason.</summary>
    public static readonly Color Warm = new(255, 112, 84, 230);
    /// <summary>Nothing to act on (aiming at the sky).</summary>
    public static readonly Color Muted = new(176, 172, 164, 150);
    /// <summary>Brush that adds or raises.</summary>
    public static readonly Color BrushAdd = new(96, 186, 255, 230);
    /// <summary>Brush that digs or lowers.</summary>
    public static readonly Color BrushDig = new(255, 96, 80, 230);
    /// <summary>Brush that evens the ground out (smooth, flatten).</summary>
    public static readonly Color BrushNeutral = new(236, 232, 222, 220);
    /// <summary>The live ghost box from one corner to the aim.</summary>
    public static readonly Color CornerGhost = new(246, 236, 210, 200);
    /// <summary>Crosshair ring: Shaper's ember, the resting look.</summary>
    public static readonly Color Ember = new(236, 132, 52, 150);

    // ---- brush footprint ----

    /// <summary>Outer ring thickness (pixels) at rest and while a stroke is held.</summary>
    public const float BrushRing = 2f, BrushRingStroke = 3.2f;
    /// <summary>Inner ring thickness (pixels).</summary>
    public const float BrushInner = 1.2f;
    /// <summary>The inner ring's share of the brush radius by edge: firm, fading, soft. It shows where the brush acts at
    /// full strength; its brightness shows the strength.</summary>
    public const double CoreFirm = .85, CoreFading = .55, CoreSoft = .32;
    /// <summary>The inner ring's alpha at strength 0 and at strength 1 (linear in between), as a share of the ring's.</summary>
    public const float InnerAlphaMin = .25f, InnerAlphaMax = .9f;
    /// <summary>Ring alpha share at rest, while a stroke is held, and with no surface under it (dashed).</summary>
    public const float BrushRest = .8f, BrushStroke = 1f, BrushNoSurface = .45f;
    /// <summary>How fast the ring eases to a new size (exponential time constant).</summary>
    public const double RadiusTauMs = 70;
    /// <summary>How fast the ring's centre follows the aim (exponential time constant; 0 snaps).</summary>
    public const double BrushFollowTauMs = 28;
    /// <summary>A dab's ripple: how long, and from/to what share of the radius.</summary>
    public const long DabPulseMs = 360;
    public const double DabPulseFrom = .55, DabPulseTo = 1.18;
    /// <summary>The size label after a wheel change: shown this long, fading over the last part.</summary>
    public const long SizeLabelMs = 1100, SizeLabelFadeMs = 350;
    /// <summary>A recent "nothing in reach" refusal labels the dashed ring this long.</summary>
    public const long ReasonMs = 1800;
    /// <summary>Dashes on a ring with no surface under it.</summary>
    public const int Dashes = 24;
    /// <summary>Circle segments per metre of radius, within these bounds.</summary>
    public const int SegmentsPerMetre = 16, MinSegments = 24, MaxSegments = 96;
    /// <summary>The centre dot (pixels).</summary>
    public const float BrushDot = 4f;
    /// <summary>The hologram's server landing refines the ring when it lies within this many cells of the client's guess.</summary>
    public const double HologramSnapCells = 1.5;
    /// <summary>How fast the brush's ring turns with the surface: quick enough to follow, slow enough that bumps don't shake it.</summary>
    public const double BrushTiltTauMs = 90;
    /// <summary>From this size (cells from the middle) the ring lies on the ground around it as the server measured it, not on the one
    /// spot under the crosshair, as long as the two agree to within this much (the cosine of 45°).</summary>
    public const double BrushTiltMeasuredSize = 3, BrushTiltAgrees = .707;

    // ---- area corners ----

    /// <summary>The aim dot before any corner (pixels) and its gentle breath (share of alpha).</summary>
    public const float AimDot = 5f, AimDotBreath = .25f;
    /// <summary>The outline of the aimed cell in corner mode (alpha 0 hides it) and its thickness.</summary>
    public const byte AimCellAlpha = 170;
    public const float AimCellLine = 1.6f;
    /// <summary>The ghost box from a corner to the aim: thickness, and how fast its far side follows the aim.</summary>
    public const float GhostLine = 1.6f;
    public const double GhostFollowTauMs = 45;
    /// <summary>The lines that only help to read a ghost: a shape's faint box and sides, its radius, the outline's closing side.</summary>
    public const float ThinLine = 1f;
    /// <summary>A shape's ghost (sphere, ellipsoid, cylinder): its faint box and its upright rings or sides, as shares of the
    /// ghost's alpha.</summary>
    public const float ShapeBoxShare = .35f, ShapeSideShare = .6f;
    /// <summary>The outline ghost: its points (pixels) and the closing side back to the first point (share of alpha).</summary>
    public const float OutlinePoint = 6f, ClosingShare = .5f;
    /// <summary>A corner just set: its ripple's time, how far it grows (cells), and the marker's pop.</summary>
    public const long CornerPulseMs = 480;
    public const double CornerPulseCells = 2.5;
    public const float CornerPop = 5f;
    /// <summary>A selection just made: the outline sweep's time and line thickness.</summary>
    public const long SweepMs = 560;
    public const float SweepLine = 2.6f;
    /// <summary>The side of the marked area the wheel moves: its light, its edges, and its arrow (thickness; its length as a share of the
    /// side's shorter edge, within these metres).</summary>
    public static readonly Color WheelSideFill = new(255, 214, 120, 62);
    public const float WheelSideLine = 2.2f, WheelArrowLine = 3f, WheelArrowShare = .5f, WheelArrowMin = .6f, WheelArrowMax = 1.6f;

    // ---- the ground line ----

    /// <summary>Where the ground or a building crosses the sides of the marked area: a colour of its own, apart from the area's
    /// blue, the grid and the gold middle, and thicker than the box's edges, so it reads where it lies on one of them.</summary>
    public static readonly Color GroundMeet = new(255, 105, 214, 245);
    public const float GroundMeetLine = 3f;

    // ---- block grid ----

    /// <summary>The marked area's blue. The middle is <see cref="Gold"/>.</summary>
    public static readonly Color GridBlue = new(120, 200, 255, 255);
    /// <summary>Alpha on the level grid: the lines round single cells, every 8th one, the border, the middle, the post.</summary>
    public const float GridAlpha = .35f, GridEighthAlpha = .6f, GridBorderAlpha = .55f, GridMiddleAlpha = .95f, GridPostAlpha = .85f;
    /// <summary>Alpha on the far walls: the lines round single cells, every 8th one, the upright middle.</summary>
    public const float GridWallAlpha = .18f, GridWallEighthAlpha = .28f, GridWallMiddleAlpha = .38f;
    /// <summary>Thickness (pixels): plain lines, every 8th one and the border, the middle, the post, the walls' middle.</summary>
    public const float GridLine = 1f, GridEighthLine = 1.3f, GridMiddleLine = 1.5f, GridPostLine = 1.6f, GridWallMiddleLine = 1.2f;
    /// <summary>The diamond on the post (pixels).</summary>
    public const float GridDiamond = 5f;
    /// <summary>Every this many cells from the middle a line is stronger and goes on farther out (8 cells are 4 m).</summary>
    public const int GridEvery = 8;
    /// <summary>A metre's pixels from a metre away, at 1080p.</summary>
    public const double GridPixels = 935;
    /// <summary>Squares are drawn as far as they are this many pixels high.</summary>
    public const double GridFlattest = 4;
    /// <summary>Lines fade out while their nearest square goes from this many pixels wide (one cell from 58 m away) to this many (93 m).</summary>
    public const double GridFull = 8, GridGone = 5;
    /// <summary>The most squares side by side on the level grid: of one cell, of 8 and of 64 cells. With <see cref="GridWallLines"/> for all
    /// the walls together it is never more than 400 lines.</summary>
    public const int GridMostCells = 80, GridMostEights = 32, GridMostFar = 16, GridWallLines = 130;
    /// <summary>How much of a square of the next size the eye moves before a layer's edge follows it.</summary>
    public const double GridStays = .75;
    /// <summary>How near (metres) the area has to be for its grid to stay outside Shaper mode.</summary>
    public const double GridHandRange = 64;

    // ---- a preview over Plan View's picture ----

    /// <summary>How strong its faces are there, as a share of a preview's usual alpha (the ground behind them is far away and flat), and what
    /// is below the height that was aimed at or marked, as a share of that.</summary>
    public const float PlanStrength = 1.5f, PlanBelow = .4f;
    /// <summary>How light its sides are, tops being 1: east and west, north and south, undersides.</summary>
    public const float PlanSideX = .72f, PlanSideZ = .55f, PlanUnder = .4f;
    /// <summary>The faces are put in order again once the camera has moved this share of its distance to the nearest one (3 degrees).</summary>
    public const double PlanCameraShare = .05;

    // ---- aimed tools ----

    /// <summary>The ghost footprint's thickness, alpha share in the air (no surface), and how fast it follows the aim.</summary>
    public const float AimedLine = 1.8f, AimedAirAlpha = .6f;
    public const double AimedFollowTauMs = 50;
    /// <summary>The snapped corner brackets: share of the shortest edge, at most this many metres; thickness.</summary>
    public const double BracketShare = .3, BracketMaxMetres = 1.5;
    public const float BracketLine = 2.4f;
    /// <summary>The brackets of a copy or blueprint from this size on (metres, its longest edge): share of each edge, at most this many
    /// metres; thickness and corner dot (pixels).</summary>
    public const double CopyBigMetres = 12, CopyBracketShare = .18, CopyBracketMaxMetres = 12;
    public const float CopyBracketLine = 3.2f, CopyCornerDot = 4.5f;
    /// <summary>The box of a copy or blueprint that was set down, apart from the green, yellow and red of its preview: its edges as a share
    /// of its brackets' alpha, and their thickness.</summary>
    public static readonly Color SetDown = new(115, 242, 255, 245);
    public const float SetDownEdges = .58f, SetDownLine = 1.8f;
    /// <summary>The piece the next copy lines up with, quieter: the same, and its brackets' thickness as a share of a copy's own.</summary>
    public static readonly Color LastPiece = new(226, 232, 240, 170);
    public const float LastPieceEdges = .5f, LastPieceLine = 1.3f, LastPieceBrackets = .7f;
    /// <summary>The side of it the next copy stands against.</summary>
    public static readonly Color SharedSide = new(255, 232, 156, 235);
    public const float SharedSideLine = 2.6f;
    /// <summary>The ghost where something was set down and its preview is being built, and the brackets round a ghost that isn't a box:
    /// shares of alpha.</summary>
    public const float BuildingAlpha = .6f, FigureBracket = .45f;
    /// <summary>A refused preview flashes the ghost warm this long.</summary>
    public const long RefusedFlashMs = 650;
    /// <summary>Past this many metres in one step the ghost jumps instead of gliding (a new aim far away).</summary>
    public const double JumpMetres = 24;

    // ---- props ----

    /// <summary>The prop under the crosshair: outline thickness and the breath of its highlight.</summary>
    public const float PropLine = 2.2f;
    public const long PropBreathMs = 1400;

    // ---- terrain sample ----

    /// <summary>The eyedropper reticle (pixels).</summary>
    public const float SampleDot = 7f;

    // ---- crosshair ring (UI units) ----

    /// <summary>The ring's radius aimed at a target, at nothing, and with no target at all.</summary>
    public const float CrossValid = 9f, CrossNothing = 12.5f, CrossUnavailable = 11f;
    /// <summary>The ring's thickness, and the press: how much it shrinks and for how long, and its ripple's reach.</summary>
    public const float CrossLine = 1.5f, CrossPressShrink = 3f, CrossRippleGrow = 14f;
    public const double CrossTauMs = 80;
    /// <summary>The small centre dot when aimed at a target.</summary>
    public const float CrossDot = 1.6f;

    /// <summary><paramref name="c"/> with its alpha scaled by <paramref name="share"/> (0..1).</summary>
    public static Color Fade(Color c, float share) => c.WithAlpha((byte)Math.Clamp(c.A * share, 0, 255));

    /// <summary>Mixes <paramref name="a"/> toward <paramref name="b"/> by <paramref name="t"/> (0..1), alpha included.</summary>
    public static Color Mix(Color a, Color b, float t)
    {
        t = Math.Clamp(t, 0, 1);
        static byte L(byte x, byte y, float t) => (byte)Math.Clamp(x + (y - x) * t, 0, 255);
        return new Color(L(a.R, b.R, t), L(a.G, b.G, t), L(a.B, b.B, t), L(a.A, b.A, t));
    }
}
