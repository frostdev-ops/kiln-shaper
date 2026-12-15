using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Protocol;

namespace KilnShaper.PlanView;

/// <summary>Axis-aligned rectangle in overlay surface pixels (origin top-left, X right, Y down).</summary>
public readonly record struct PlanRect(float X, float Y, float Width, float Height)
{
    public float Right => X + Width;
    public float Bottom => Y + Height;
    public bool IsValid => float.IsFinite(X) && float.IsFinite(Y) && float.IsFinite(Width) && float.IsFinite(Height) && Width > 0 && Height > 0;

    /// <summary>Half-open containment matching <see cref="CameraVisualSnapshot.PickRay"/>: left/top included, right/bottom excluded.</summary>
    public bool Contains(Vector2 point) =>
        IsValid && float.IsFinite(point.X) && float.IsFinite(point.Y) &&
        point.X >= X && point.X < Right && point.Y >= Y && point.Y < Bottom;
}

/// <summary>Active rendered picture rectangle in surface pixels (excluding any letterbox/pillarbox bars).
/// All values are in surface pixels — never multiplied by UI scale.</summary>
public readonly record struct PlanViewport(Vector2 Origin, Vector2 Size)
{
    /// <summary>Maximum dimension accepted by <see cref="CameraVisualSnapshot.PickRay"/> and <see cref="CameraVisualSnapshot.Project"/>.</summary>
    public const float MaxDimension = 32768f;

    public bool IsValid =>
        float.IsFinite(Origin.X) && float.IsFinite(Origin.Y) &&
        float.IsFinite(Size.X) && float.IsFinite(Size.Y) &&
        Size.X > 0 && Size.X <= MaxDimension &&
        Size.Y > 0 && Size.Y <= MaxDimension;

    public PlanRect Rect => new(Origin.X, Origin.Y, Size.X, Size.Y);

    /// <summary>Full surface viewport with origin (0, 0).</summary>
    public static PlanViewport Full(float surfaceWidth, float surfaceHeight) =>
        new(Vector2.Zero, new Vector2(surfaceWidth, surfaceHeight));

    /// <summary>Computes a centered letterbox or pillarbox picture rectangle inside a surface of
    /// <paramref name="surfaceWidth"/> × <paramref name="surfaceHeight"/> for a given picture aspect ratio.</summary>
    public static PlanViewport Fitted(float surfaceWidth, float surfaceHeight, float pictureAspect)
    {
        if (!float.IsFinite(surfaceWidth) || !float.IsFinite(surfaceHeight) || surfaceWidth <= 0 || surfaceHeight <= 0)
            return default;
        if (!float.IsFinite(pictureAspect) || pictureAspect < 0.05f || pictureAspect > 20f)
            return Full(surfaceWidth, surfaceHeight);
        float surfaceAspect = surfaceWidth / surfaceHeight;
        if (MathF.Abs(surfaceAspect - pictureAspect) <= 0.002f)
            return Full(surfaceWidth, surfaceHeight);
        if (surfaceAspect > pictureAspect)
        {
            // Pillarbox (left and right bars)
            float w = surfaceHeight * pictureAspect;
            float ox = (surfaceWidth - w) * 0.5f;
            return new(new Vector2(ox, 0), new Vector2(w, surfaceHeight));
        }
        else
        {
            // Letterbox (top and bottom bars)
            float h = surfaceWidth / pictureAspect;
            float oy = (surfaceHeight - h) * 0.5f;
            return new(new Vector2(0, oy), new Vector2(surfaceWidth, h));
        }
    }

    /// <summary>Validates that <paramref name="pixel"/> and this viewport are safe to pass to
    /// <see cref="CameraVisualSnapshot.PickRay"/> without throwing <see cref="ArgumentException"/>.</summary>
    public bool CanPick(Vector2 pixel) =>
        IsValid && float.IsFinite(pixel.X) && float.IsFinite(pixel.Y);
}

/// <summary>Pure overhead camera rig math for Plan View. Keeps the focus point, yaw, pitch, zoom distance and FOV
/// safely within Kiln's camera bounds (±1,000,000 m, valid unit orientation) without touching the player's avatar,
/// position or input camera.</summary>
public sealed class PlanCameraRig
{
    /// <summary>Safe world coordinate bound (1 km inside Kiln's ±1,000,000 m camera bound).</summary>
    public const double SafeWorldBound = 999_000.0;

    /// <summary>Reference distance in metres where pan speed equals configured PanSpeed.</summary>
    public const double ReferenceDistance = 24.0;

    /// <summary>Multiplicative zoom factor per wheel notch (smaller = zoom in closer).</summary>
    public const double ZoomFactorPerNotch = 0.88;

    private PlanViewSettings settings;

    public PlanCameraRig(PlanViewSettings? settings = null)
    {
        this.settings = (settings ?? new PlanViewSettings()).Normalized();
        Distance = this.settings.DefaultDistance;
        PitchDegrees = this.settings.PitchDegrees;
        FovDegrees = this.settings.FieldOfViewDegrees;
    }

    /// <summary>World-space focal point the overhead camera looks at.</summary>
    public WorldPosition Focus { get; private set; }

    /// <summary>Compass heading of the camera's forward/up-on-screen horizontal axis, in [0, 360) degrees
    /// (0 = +Z north, 90 = +X east).</summary>
    public double YawDegrees { get; private set; }

    /// <summary>Downward pitch angle below horizontal, in [35, 85] degrees.</summary>
    public double PitchDegrees { get; private set; }

    /// <summary>Camera distance from <see cref="Focus"/> in metres.</summary>
    public double Distance { get; private set; }

    /// <summary>Vertical field of view in degrees.</summary>
    public float FovDegrees { get; private set; }

    /// <summary>Monotonic revision incremented whenever any rig parameter changes.</summary>
    public ulong Revision { get; private set; }

    /// <summary>Updates active settings bounds without jumping the camera unnecessarily.</summary>
    public void ApplySettings(PlanViewSettings next)
    {
        settings = next.Normalized();
        Distance = Math.Clamp(Distance, settings.MinDistance, settings.MaxDistance);
        PitchDegrees = Math.Clamp(settings.PitchDegrees, 35, 85);
        FovDegrees = Math.Clamp(settings.FieldOfViewDegrees, 30f, 90f);
        Focus = ClampWorld(Focus);
    }

    /// <summary>Initializes or recenters the overhead camera onto the current selection (if any), else an existing
    /// corner, else the player's position / play camera pivot. Optionally adopts the play camera's yaw heading.</summary>
    public void FocusOnSelectionOrPlayer(ShaperSelectionState selection, ShaperGrid grid, WorldPosition? playerPosition,
        RenderCamera? playCamera, bool adoptHeading)
    {
        WorldPosition target;
        double desiredDistance = settings.DefaultDistance;

        if (selection.Selection is { } sel)
        {
            var (min, max) = grid.Corners(sel.Bounds);
            target = new WorldPosition((min.X + max.X) * 0.5, (min.Y + max.Y) * 0.5, (min.Z + max.Z) * 0.5);
            double spanX = max.X - min.X, spanY = max.Y - min.Y, spanZ = max.Z - min.Z;
            double radius = Math.Sqrt(spanX * spanX + spanY * spanY + spanZ * spanZ) * 0.5;
            double halfFovRad = FovDegrees * Math.PI / 360.0;
            double fit = radius > 0.5 ? (radius / Math.Max(0.15, Math.Tan(halfFovRad))) * 1.45 : settings.DefaultDistance;
            desiredDistance = Math.Clamp(Math.Max(settings.DefaultDistance * 0.6, fit), settings.MinDistance, settings.MaxDistance);
        }
        else if (selection.Pos1 is { } p1)
        {
            target = grid.CenterOf(p1);
        }
        else if (selection.Pos2 is { } p2)
        {
            target = grid.CenterOf(p2);
        }
        else if (playerPosition is { } pos && IsFinite(pos))
        {
            target = pos;
        }
        else if (playCamera is { Valid: true } cam)
        {
            target = cam.Pivot;
        }
        else
        {
            target = Focus;
        }

        Focus = ClampWorld(target);
        Distance = Math.Clamp(desiredDistance, settings.MinDistance, settings.MaxDistance);
        if (adoptHeading && playCamera is { Valid: true } headingCam && double.IsFinite(headingCam.Heading))
            YawDegrees = NormalizeAngle(headingCam.Heading);
        Revision++;
    }

    /// <summary>Sets the rig explicitly (for deterministic tests).</summary>
    public void SetPose(WorldPosition focus, double yawDegrees, double pitchDegrees, double distance, float? fovDegrees = null)
    {
        Focus = ClampWorld(focus);
        YawDegrees = NormalizeAngle(double.IsFinite(yawDegrees) ? yawDegrees : 0);
        PitchDegrees = Math.Clamp(double.IsFinite(pitchDegrees) ? pitchDegrees : 68, 35, 85);
        Distance = Math.Clamp(double.IsFinite(distance) ? distance : settings.DefaultDistance, settings.MinDistance, settings.MaxDistance);
        if (fovDegrees is { } fov && float.IsFinite(fov)) FovDegrees = Math.Clamp(fov, 30f, 90f);
        Revision++;
    }

    /// <summary>Pans the focus horizontally in the camera's ground-projected axes. Returns true when Focus changed.</summary>
    public bool Pan(double forwardAxis, double rightAxis, double deltaSeconds, bool edgePan = false)
    {
        if (!double.IsFinite(forwardAxis) || !double.IsFinite(rightAxis) || !double.IsFinite(deltaSeconds) || deltaSeconds <= 0)
            return false;
        double len = Math.Sqrt(forwardAxis * forwardAxis + rightAxis * rightAxis);
        if (len < 1e-6) return false;
        if (len > 1.0) { forwardAxis /= len; rightAxis /= len; }

        double dt = Math.Min(deltaSeconds, 0.25);
        double baseSpeed = edgePan ? settings.EdgePanSpeed : settings.PanSpeed;
        double scale = Math.Clamp(Distance / ReferenceDistance, 0.35, 6.0);
        double step = baseSpeed * scale * dt;

        double yawRad = YawDegrees * Math.PI / 180.0;
        // Compass heading: 0 = +Z north, 90 = +X east.
        double fx = Math.Sin(yawRad), fz = Math.Cos(yawRad);
        double rx = Math.Cos(yawRad), rz = -Math.Sin(yawRad);

        var next = ClampWorld(new WorldPosition(
            Focus.X + (fx * forwardAxis + rx * rightAxis) * step,
            Focus.Y,
            Focus.Z + (fz * forwardAxis + rz * rightAxis) * step));
        if (next == Focus) return false;
        Focus = next;
        Revision++;
        return true;
    }

    /// <summary>Rotates camera yaw left (-1) or right (+1). Returns true when YawDegrees changed.</summary>
    public bool Turn(double turnAxis, double deltaSeconds)
    {
        if (!double.IsFinite(turnAxis) || !double.IsFinite(deltaSeconds) || Math.Abs(turnAxis) < 1e-6 || deltaSeconds <= 0)
            return false;
        double dt = Math.Min(deltaSeconds, 0.25);
        double next = NormalizeAngle(YawDegrees + turnAxis * settings.TurnSpeedDegrees * dt);
        if (Math.Abs(next - YawDegrees) < 1e-9) return false;
        YawDegrees = next;
        Revision++;
        return true;
    }

    /// <summary>Zooms in (positive notches) or out (negative notches). Returns true when Distance changed.</summary>
    public bool Zoom(int notches)
    {
        if (notches == 0) return false;
        int clamped = Math.Clamp(notches, -24, 24);
        double next = Math.Clamp(Distance * Math.Pow(ZoomFactorPerNotch, clamped), settings.MinDistance, settings.MaxDistance);
        if (Math.Abs(next - Distance) < 1e-6) return false;
        Distance = next;
        Revision++;
        return true;
    }

    /// <summary>Builds the world-space <see cref="CameraPose"/> looking from the overhead eye toward <see cref="Focus"/>.</summary>
    public CameraPose BuildPose()
    {
        double yawRad = YawDegrees * Math.PI / 180.0;
        double pitchRad = Math.Clamp(PitchDegrees, 35, 85) * Math.PI / 180.0;

        // Horizontal forward direction from camera toward focus: (+sin(yaw), 0, +cos(yaw))
        double fx = Math.Sin(yawRad), fz = Math.Cos(yawRad);
        double horiz = Math.Cos(pitchRad) * Distance;
        double vert = Math.Sin(pitchRad) * Distance;

        var eye = ClampWorld(new WorldPosition(
            Focus.X - fx * horiz,
            Focus.Y + vert,
            Focus.Z - fz * horiz));
        return CameraPose.LookAt(eye, Focus, Vector3.UnitY);
    }

    /// <summary>Builds a visual-only <see cref="CameraOverride"/> for <see cref="Camera.SetLocal"/> or
    /// <see cref="Camera.Update"/>. Never alters input policy (always <see cref="CameraInputPolicy.VisualOnly"/>).</summary>
    public CameraOverride BuildOverride(bool includeLens, TimeSpan duration, TimeSpan blendIn, TimeSpan blendOut, int priority = 0)
    {
        var pose = BuildPose();
        var path = new CameraPath([new CameraKey(TimeSpan.Zero, pose)]);
        var lens = includeLens ? new CameraLens(FovDegrees) : null;
        var blend = blendIn > TimeSpan.Zero || blendOut > TimeSpan.Zero ? new CameraBlend(blendIn, blendOut) : null;
        return new CameraOverride(
            Path: path,
            Lens: lens,
            Duration: duration,
            Priority: priority,
            Blend: blend,
            InputPolicy: CameraInputPolicy.VisualOnly);
    }

    /// <summary>Horizontal ground-forward unit vector matching the current camera heading.</summary>
    public Vector3 GroundForward
    {
        get
        {
            double yawRad = YawDegrees * Math.PI / 180.0;
            return new Vector3((float)Math.Sin(yawRad), 0f, (float)Math.Cos(yawRad));
        }
    }

    private static double NormalizeAngle(double degrees)
    {
        double a = degrees % 360.0;
        return a < 0 ? a + 360.0 : a;
    }

    private static bool IsFinite(WorldPosition p) => double.IsFinite(p.X) && double.IsFinite(p.Y) && double.IsFinite(p.Z);

    private static WorldPosition ClampWorld(WorldPosition p) => new(
        double.IsFinite(p.X) ? Math.Clamp(p.X, -SafeWorldBound, SafeWorldBound) : 0,
        double.IsFinite(p.Y) ? Math.Clamp(p.Y, -SafeWorldBound, SafeWorldBound) : 0,
        double.IsFinite(p.Z) ? Math.Clamp(p.Z, -SafeWorldBound, SafeWorldBound) : 0);
}

/// <summary>Optional edge-pan computation in surface pixels. Strictly respects blocked edges: returns (0, 0) when
/// disabled, unfocused, outside the rendered picture rectangle, or when the pointer lies inside any UI exclusion rect
/// or on an edge blocked by UI chrome.</summary>
public static class PlanEdgePan
{
    /// <summary>Computes normalized pan axes (Forward in [-1, 1], Right in [-1, 1]) from cursor position, rendered
    /// viewport rectangle, UI scale (used ONLY to scale the activation strip width, never to rescale pointer/viewport),
    /// focus state, and active UI exclusion rectangles.</summary>
    public static (double Forward, double Right) Sample(
        bool enabled,
        bool focused,
        Vector2? pointer,
        PlanViewport viewport,
        float uiScale,
        int marginPixelsAtScaleOne,
        IReadOnlyList<PlanRect>? blockedRects = null)
    {
        if (!enabled || !focused || pointer is not { } p || !viewport.IsValid)
            return (0, 0);

        var rect = viewport.Rect;
        if (!rect.Contains(p))
            return (0, 0);

        if (blockedRects is not null)
        {
            for (int i = 0; i < blockedRects.Count; i++)
                if (blockedRects[i].Contains(p)) return (0, 0);
        }

        float scale = float.IsFinite(uiScale) && uiScale > 0 ? Math.Clamp(uiScale, 0.5f, 4f) : 1f;
        float marginX = MathF.Min(Math.Clamp(marginPixelsAtScaleOne, 8, 120) * scale, rect.Width * 0.2f);
        float marginY = MathF.Min(Math.Clamp(marginPixelsAtScaleOne, 8, 120) * scale, rect.Height * 0.2f);
        if (marginX <= 0 || marginY <= 0) return (0, 0);

        double right = 0;
        double forward = 0;

        float distLeft = p.X - rect.X;
        float distRight = rect.Right - p.X;
        float distTop = p.Y - rect.Y;
        float distBottom = rect.Bottom - p.Y;

        if (distLeft < marginX && !EdgeBlocked(new PlanRect(rect.X, p.Y - 1, marginX, 2), blockedRects))
            right -= (marginX - distLeft) / marginX;
        if (distRight <= marginX && !EdgeBlocked(new PlanRect(rect.Right - marginX, p.Y - 1, marginX, 2), blockedRects))
            right += (marginX - distRight) / marginX;
        if (distTop < marginY && !EdgeBlocked(new PlanRect(p.X - 1, rect.Y, 2, marginY), blockedRects))
            forward += (marginY - distTop) / marginY;
        if (distBottom <= marginY && !EdgeBlocked(new PlanRect(p.X - 1, rect.Bottom - marginY, 2, marginY), blockedRects))
            forward -= (marginY - distBottom) / marginY;

        return (Math.Clamp(forward, -1, 1), Math.Clamp(right, -1, 1));
    }

    private static bool EdgeBlocked(PlanRect strip, IReadOnlyList<PlanRect>? blockedRects)
    {
        if (blockedRects is null || !strip.IsValid) return false;
        for (int i = 0; i < blockedRects.Count; i++)
        {
            var b = blockedRects[i];
            if (!b.IsValid) continue;
            if (strip.X < b.Right && strip.Right > b.X && strip.Y < b.Bottom && strip.Bottom > b.Y)
                return true;
        }
        return false;
    }
}
