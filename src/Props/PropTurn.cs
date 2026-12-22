namespace KilnShaper.Props;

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
