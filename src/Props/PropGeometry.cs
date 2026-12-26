using System.Numerics;
using Kiln;

namespace KilnShaper.Props;

/// <summary>How the preview chooses a point; the server always validates the resulting exact coordinates. <see cref="Line"/>: a place
/// on the marked Curve or Outline (<see cref="LineAlong"/>), not a point of <see cref="PropGeometry.Snap"/>'s.</summary>
public enum PropSnap { Free, Grid, Surface, Line }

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
    /// into <paramref name="rotation"/> (a picked-up object's turn for the preview marker, and the turn Place more takes over). Straight
    /// up or down, where yaw and roll turn the same way, the roll is 0. Plain turns come out as plain numbers (90, not 89.99).</summary>
    public static (double Yaw, double Pitch, double Roll) Angles(Quaternion rotation)
    {
        if (!float.IsFinite(rotation.LengthSquared()) || rotation.LengthSquared() < 1e-12f) return (0, 0, 0);
        double x = rotation.X, y = rotation.Y, z = rotation.Z, w = rotation.W, s = 2 / (x * x + y * y + z * z + w * w);
        // The entries (row, column) of the turn's matrix, yaw after pitch after roll, that tell the three angles.
        double m00 = 1 - s * (y * y + z * z), m01 = s * (x * y - w * z), m02 = s * (x * z + w * y), m12 = s * (y * z - w * x);
        double m20 = s * (x * z - w * y), m21 = s * (y * z + w * x), m22 = 1 - s * (x * x + y * y);
        double level = Math.Sqrt(m02 * m02 + m22 * m22); // cos(pitch)
        double pitch = Math.Atan2(-m12, level), yaw, roll = 0;
        if (level < 2e-4) yaw = Math.Atan2(m12 < 0 ? m01 : -m01, m00);
        else
        {
            yaw = Math.Atan2(m02, m22);
            // Worked out from that yaw, so that near the pole, where the yaw is shaky, the roll makes up for it.
            double sin = Math.Sin(yaw), cos = Math.Cos(yaw);
            roll = Math.Atan2(sin * m21 - cos * m01, cos * m00 - sin * m20);
        }
        const double degrees = 180 / Math.PI;
        (yaw, pitch, roll) = (Plain(yaw * degrees), Plain(pitch * degrees), Plain(roll * degrees));
        // Tipped past straight up or down reads better as that pitch than as yaw and roll both turned far round.
        double otherYaw = Plain(yaw + 180), otherRoll = Plain(roll + 180);
        return Math.Abs(otherYaw) + Math.Abs(otherRoll) < Math.Abs(yaw) + Math.Abs(roll) - .01
            ? (otherYaw, Plain(180 - pitch), otherRoll) : (yaw, pitch, roll);
    }

    // Above -180, up to 180: a whole number where only a rotation's rounding keeps it from one, else two places.
    private static double Plain(double degrees)
    {
        double turn = degrees % 360;
        if (turn > 180) turn -= 360;
        if (turn < -180) turn += 360;
        double whole = Math.Round(turn), value = Math.Abs(turn - whole) <= .015 ? whole : Math.Round(turn, 2);
        return value == 0 ? 0 : value <= -180 ? 180 : value;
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
