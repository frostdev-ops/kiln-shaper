using System.Numerics;
using Kiln;

namespace KilnShaper.Client;

/// <summary>What kind of surface the active Shaper target hit.</summary>
public enum ShaperTargetKind
{
    /// <summary>A terrain or building voxel surface.</summary>
    Terrain,
    /// <summary>A non-terrain prop, creature, or other game entity.</summary>
    Entity,
    /// <summary>No surface was hit within crosshair reach; <see cref="ShaperTarget.Cell"/> is the air point, while
    /// <see cref="ShaperTarget.Ray"/> still carries the camera ray for long-reach brushes and terrain sampling.</summary>
    Air,
    /// <summary>The active target source cannot provide a world target right now (for example, the cursor is outside the
    /// viewport or over a UI window, or the camera is invalid).</summary>
    Unavailable,
}

/// <summary>Per-frame inputs passed to an <see cref="IShaperTargetSource"/> on the render thread.</summary>
public readonly record struct ShaperTargetFrame(
    ShaperGrid Grid,
    RenderCamera Camera,
    double AirDistance,
    bool SnapToFace,
    bool PlayHudShown,
    float ViewportWidth,
    float ViewportHeight)
{
    /// <summary>Overlay UI scale (DPI) for this frame (<see cref="RenderFrameEvent.Scale"/>).</summary>
    public float UiScale { get; init; } = 1;

    /// <summary>True while a Kiln window or screen captures mouse/keyboard input (<see cref="RenderFrameEvent.Capturing"/>).</summary>
    public bool Capturing { get; init; }

    /// <summary>True while Kiln's menu is open (<see cref="RenderFrameEvent.MenuOpen"/>).</summary>
    public bool MenuOpen { get; init; }

    /// <summary>Monotonic overlay frame counter (<see cref="RenderFrameEvent.Frame"/>) for same-frame cursor/camera pairing.</summary>
    public ulong Frame { get; init; }
}

/// <summary>Immutable snapshot of where Shaper currently aims, decoupled from the crosshair so detached-camera modes
/// (such as plan view) can feed cursor pick rays through the same click, brush and eyedropper paths.</summary>
public sealed record ShaperTarget(
    CellPos Cell,
    bool InAir,
    AimRay? Ray,
    ShaperTargetKind Kind = ShaperTargetKind.Terrain,
    bool DrawsOwnMarker = false,
    string? UnavailableReason = null)
{
    /// <summary>The solid-side cell of a terrain/building hit even when <see cref="Cell"/> is snapped to the outside face
    /// or <see cref="Ray"/> is unavailable.</summary>
    public CellPos? SolidCell { get; init; }

    /// <summary>Where the aim met the ground or a building, in metres; null when only the cell is known.</summary>
    public WorldPosition? SurfacePoint { get; init; }

    /// <summary>Which way the surface faces at <see cref="SurfacePoint"/> (length 1): up on level ground, sideways on a wall. Null
    /// when unknown, and for an object, whose own faces say nothing about the ground a brush works on.</summary>
    public Vector3? SurfaceNormal { get; init; }

    /// <summary>Whether this snapshot holds a usable world target.</summary>
    public bool IsAvailable => Kind != ShaperTargetKind.Unavailable;

    /// <summary>Whether the target hit a non-terrain prop or entity rather than terrain/building voxels.</summary>
    public bool HitEntity => Kind == ShaperTargetKind.Entity;

    /// <summary>Builds a tool click from this target; null when <see cref="IsAvailable"/> is false.</summary>
    public ShaperToolClick? ToToolClick(KeyMods mods = KeyMods.None, bool repeat = false) =>
        IsAvailable ? new ShaperToolClick(Cell, InAir, mods, repeat) { Ray = Ray } : null;

    /// <summary>Represents an unavailable target with an optional player-facing reason.</summary>
    public static ShaperTarget Unavailable(string? reason = null, bool drawsOwnMarker = false) =>
        new(default, true, null, ShaperTargetKind.Unavailable, drawsOwnMarker, reason);
}

/// <summary>Supplies the active world target for Shaper mode clicks, corners, brushes and terrain sampling.
/// Detached-camera features (such as plan view) implement this interface directly or on their
/// <see cref="IShaperClientFeature"/>; when <see cref="Active"/> is true, it owns targeting for that frame.</summary>
public interface IShaperTargetSource
{
    /// <summary>Whether this source currently owns targeting (false lets the default crosshair source run).</summary>
    bool Active { get; }

    /// <summary>True when this source draws its own ground reticle/cursor marker, suppressing Shaper's default aim cell box
    /// and centre crosshair ring.</summary>
    bool DrawsOwnMarker => false;

    /// <summary>Reads this frame's target snapshot on the render thread. Returning null or
    /// <see cref="ShaperTargetKind.Unavailable"/> means no target is available right now.</summary>
    ShaperTarget? Read(in ShaperTargetFrame frame);
}

/// <summary>Default <see cref="IShaperTargetSource"/> backed by Kiln's crosshair and play camera.</summary>
internal sealed class CrosshairTargetSource : IShaperTargetSource
{
    internal readonly record struct CrosshairSample(bool Hit, bool HasEntity, WorldPosition? Position, Vector3? Normal);

    private readonly Func<CrosshairSample?> readCrosshair;

    public CrosshairTargetSource(Func<CrosshairSample?>? readCrosshair = null)
    {
        this.readCrosshair = readCrosshair ?? ReadKilnCrosshair;
    }

    public bool Active => true;

    public ShaperTarget? Read(in ShaperTargetFrame frame)
    {
        var camera = frame.Camera;
        AimRay? ray = camera.Valid
            ? new AimRay(ShaperAim.BrushRayOrigin(camera.Position, camera.Forward, camera.Distance), camera.Forward)
            : null;
        if (readCrosshair() is { Hit: true, Position: { } p } hit)
        {
            if (hit.HasEntity)
            {
                return new ShaperTarget(
                    ShaperAim.HitCell(frame.Grid, p, hit.Normal, frame.SnapToFace),
                    InAir: false,
                    Ray: ray,
                    Kind: ShaperTargetKind.Entity);
            }
            CellPos solid;
            if (ray is { } r)
            {
                var (s, outside) = ShaperAim.GroundCells(frame.Grid, p, hit.Normal ?? -r.Direction);
                solid = s;
                ray = r with { Solid = s, Outside = outside };
            }
            else if (hit.Normal is { } normal)
            {
                (solid, _) = ShaperAim.GroundCells(frame.Grid, p, normal);
            }
            else
            {
                solid = frame.Grid.CellOf(p);
            }
            return new ShaperTarget(
                ShaperAim.HitCell(frame.Grid, p, hit.Normal, frame.SnapToFace),
                InAir: false,
                Ray: ray,
                Kind: ShaperTargetKind.Terrain)
            {
                SolidCell = solid,
                SurfacePoint = p,
                SurfaceNormal = hit.Normal is { } n && n.LengthSquared() is > 1e-6f and < float.PositiveInfinity ? Vector3.Normalize(n) : null,
            };
        }
        if (!camera.Valid) return null;
        return new ShaperTarget(
            frame.Grid.CellOf(ShaperAim.AirPoint(camera.Position, camera.Forward, frame.AirDistance)),
            InAir: true,
            Ray: ray,
            Kind: ShaperTargetKind.Air);
    }

    private static CrosshairSample? ReadKilnCrosshair()
    {
        if (!Crosshair.Available || !Crosshair.TryGet(out var hit) || !hit.IsHit || hit.Position is not { } p) return null;
        return new CrosshairSample(true, hit.HasEntity, p, hit.Normal);
    }
}
