using System.Numerics;

namespace KilnShaper.Props;

/// <summary>A tool's turn, kept aside while it carries an object's.</summary>
internal readonly record struct PropAngles(double Yaw, double Pitch, double Roll, bool Free);

/// <summary>Positive angles are counterclockwise looking down the positive axis toward the origin.</summary>
internal static class PropTurn
{
    public static double Angle(PropsToolSettings tool, int axis) => axis switch
    {
        0 => tool.Yaw, 1 => tool.Pitch, 2 => tool.Roll, _ => throw new ArgumentOutOfRangeException(nameof(axis))
    };

    public static PropsToolSettings Set(PropsToolSettings tool, int axis, double value) => axis switch
    {
        0 => tool with { Yaw = value }, 1 => tool with { Pitch = value }, 2 => tool with { Roll = value },
        _ => throw new ArgumentOutOfRangeException(nameof(axis))
    };

    public static PropsToolSettings Snap(PropsToolSettings tool) => tool with
    {
        Yaw = PropGeometry.SnapDegrees(tool.Yaw), Pitch = PropGeometry.SnapDegrees(tool.Pitch),
        Roll = PropGeometry.SnapDegrees(tool.Roll), FreeRotation = false
    };

    /// <summary>The tool turned as an object stands. It turns freely only where an angle is between the 15° marks: snapping would
    /// round that away.</summary>
    public static PropsToolSettings Like(PropsToolSettings tool, Quaternion rotation)
    {
        var (yaw, pitch, roll) = PropGeometry.Angles(rotation);
        return tool with { Yaw = yaw, Pitch = pitch, Roll = roll, FreeRotation = yaw % 15 != 0 || pitch % 15 != 0 || roll % 15 != 0 };
    }

    /// <summary>The turn kept in <see cref="PropsToolSettings.Own"/> is the tool's again.</summary>
    public static PropsToolSettings GiveBack(PropsToolSettings tool) => tool.Own is not { } own ? tool
        : tool with { Yaw = own.Yaw, Pitch = own.Pitch, Roll = own.Roll, FreeRotation = own.Free, Own = null };

    public static double Round(double degrees)
    {
        double value = Math.Round(degrees, 2);
        return value == 0 ? 0 : value;
    }

    public static PropsToolSettings By(PropsToolSettings tool, int axis, double step)
    {
        if (!double.IsFinite(step)) throw new ArgumentOutOfRangeException(nameof(step));
        // Switching to a fine step must not reveal previously snapped-away offsets on the other axes.
        if (!tool.FreeRotation) tool = Snap(tool);
        double value = (Angle(tool, axis) + step) % 360;
        if (value > 180) value -= 360;
        if (value < -180) value += 360;
        value = Round(value);
        if (value > 180) value -= 360;
        if (value < -180) value += 360;
        return Set(tool, axis, value) with { FreeRotation = tool.FreeRotation || step % 15 != 0 };
    }

    // CellClipboard.QuarterTurn rotates +90 around Y. The server accepts positive multiples of 90.
    public static int ClipboardDegrees(int angle, bool clockwise) => clockwise ? 360 - angle : angle;
}
