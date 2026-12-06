using System.Numerics;
using Kiln;

namespace KilnShaper.Props;

/// <summary>How the preview chooses a point; the server always validates the resulting exact coordinates.</summary>
public enum PropSnap { Free, Grid, Surface }

/// <summary>Game-free placement math. Angles are degrees in the UI and quaternion yaw/pitch/roll in Kiln.</summary>
public static class PropGeometry
{
    public static double SnapDegrees(double value)
    {
        if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        return Math.Round((value % 360) / 15, MidpointRounding.AwayFromZero) * 15 % 360;
    }

    public static Quaternion Rotation(double yaw, double pitch, double roll, bool free)
    {
        if (!double.IsFinite(yaw) || !double.IsFinite(pitch) || !double.IsFinite(roll))
            throw new ArgumentOutOfRangeException(nameof(yaw));
        const double radians = Math.PI / 180;
        return Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(
            (float)((free ? yaw % 360 : SnapDegrees(yaw)) * radians),
            (float)((free ? pitch % 360 : SnapDegrees(pitch)) * radians),
            (float)((free ? roll % 360 : SnapDegrees(roll)) * radians)));
    }

    /// <summary>prop-hands: the yaw, pitch and roll in degrees that <see cref="Quaternion.CreateFromYawPitchRoll"/> turns back
    /// into <paramref name="rotation"/> (a picked-up object's turn, for the preview marker and the ghost).</summary>
    public static (double Yaw, double Pitch, double Roll) Angles(Quaternion rotation)
    {
        if (!float.IsFinite(rotation.LengthSquared()) || rotation.LengthSquared() < 1e-12f) return (0, 0, 0);
        var q = Quaternion.Normalize(rotation);
        double x = q.X, y = q.Y, z = q.Z, w = q.W;
        const double degrees = 180 / Math.PI;
        double pitch = Math.Asin(Math.Clamp(2 * (w * x - y * z), -1, 1));
        double yaw = Math.Atan2(2 * (x * z + w * y), 1 - 2 * (x * x + y * y));
        double roll = Math.Atan2(2 * (x * y + w * z), 1 - 2 * (x * x + z * z));
        return (yaw * degrees, pitch * degrees, roll * degrees);
    }

    public static WorldPosition Snap(WorldPosition point, PropSnap snap, WorldPosition origin, double cellSize, WorldPosition? surface)
    {
        Validate(point);
        if (snap == PropSnap.Free) return point;
        if (snap == PropSnap.Surface)
        {
            if (surface is not { } hit) throw new ArgumentException("Aim at a surface first.", nameof(surface));
            Validate(hit);
            return hit;
        }
        if (snap != PropSnap.Grid) throw new ArgumentOutOfRangeException(nameof(snap));
        Validate(origin);
        if (!double.IsFinite(cellSize) || cellSize <= 0) throw new ArgumentOutOfRangeException(nameof(cellSize));
        double Axis(double p, double o) => o + Math.Round((p - o) / cellSize, MidpointRounding.AwayFromZero) * cellSize;
        var result = new WorldPosition(Axis(point.X, origin.X), Axis(point.Y, origin.Y), Axis(point.Z, origin.Z));
        Validate(result);
        return result;
    }

    public static void Validate(WorldPosition point)
    {
        static bool Valid(double n) => double.IsFinite(n) && n > -2147483648d && n < 2147483648d;
        if (!Valid(point.X) || !Valid(point.Y) || !Valid(point.Z))
        {
            // Its words for a player in their language (OperationText.Error): the message keeps .NET's "(Parameter 'point')".
            var e = new ArgumentOutOfRangeException(nameof(point), "Choose a point inside the world.");
            e.Data[Core.Texts.TextErrors.DataKey] = Core.Texts.TextRef.Of("props.refusals.outside_world");
            throw e;
        }
    }

    public static WorldPosition AirTarget(WorldPosition camera, Vector3 forward, double distance)
    {
        Validate(camera);
        if (!float.IsFinite(forward.X) || !float.IsFinite(forward.Y) || !float.IsFinite(forward.Z) || forward.LengthSquared() < 1e-12f || !float.IsFinite(forward.LengthSquared()))
            throw new ArgumentException("The camera direction is unavailable.", nameof(forward));
        if (!double.IsFinite(distance)) throw new ArgumentOutOfRangeException(nameof(distance));
        forward = Vector3.Normalize(forward);
        distance = Math.Clamp(distance, 2, 64);
        var result = new WorldPosition(camera.X + forward.X * distance, camera.Y + forward.Y * distance, camera.Z + forward.Z * distance);
        Validate(result);
        return result;
    }
}
