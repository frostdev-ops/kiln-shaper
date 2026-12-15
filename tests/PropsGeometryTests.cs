using PropGeometry = KilnShaper.Props.PropGeometry;
using System.Numerics;
using Kiln;
using KilnShaper.Props;
using Xunit;

namespace KilnShaper.Tests;

public sealed class PropsGeometryTests
{
    [Theory]
    [InlineData("15", 15)]
    [InlineData(" 0.25 ", .25)]
    [InlineData("180", 180)]
    [InlineData("0.001", 0)]
    [InlineData("0", 0)]
    [InlineData("-1", 0)]
    [InlineData("181", 0)]
    [InlineData("NaN", 0)]
    [InlineData("Infinity", 0)]
    [InlineData("1e2", 0)]
    [InlineData("", 0)]
    public void Turn_step_is_a_positive_bounded_angle(string text, double degrees)
    {
        Assert.Equal(degrees > 0, PropTurn.TryStep(text, out double step));
        Assert.Equal(degrees, step);
    }

    [Fact]
    public void Turn_buttons_wrap_each_axis_and_keep_snapped_turns_snapped()
    {
        var start = new PropsToolSettings(Yaw: 180, Pitch: -180, Roll: -15);
        Assert.Equal(start with { Yaw = -165 }, PropTurn.By(start, 0, 15));
        Assert.Equal(start with { Pitch = 165 }, PropTurn.By(start, 1, -15));
        Assert.Equal(start with { Roll = 75 }, PropTurn.By(start, 2, 90));
        var exact = PropTurn.By(start, 2, -7.25);
        Assert.Equal(start with { Roll = -22.25, FreeRotation = true }, exact);
        Assert.Equal(start, PropTurn.Snap(exact));
    }

    [Fact]
    public void Turn_step_handles_null_and_wrap_rounds_cleanly_without_negative_zero()
    {
        Assert.False(PropTurn.TryStep(null, out double step));
        Assert.Equal(0, step);
        Assert.True(PropTurn.TryStep("0.01", out step));
        Assert.Equal(0.01, step);
        Assert.False(PropTurn.TryStep("0.005", out _));

        var wrappedPos = PropTurn.By(new PropsToolSettings(Yaw: 179.99, FreeRotation: true), 0, 0.02);
        Assert.Equal(-179.99, wrappedPos.Yaw);
        var wrappedNeg = PropTurn.By(new PropsToolSettings(Yaw: -179.99, FreeRotation: true), 0, -0.02);
        Assert.Equal(179.99, wrappedNeg.Yaw);

        var zero = PropTurn.By(new PropsToolSettings(Yaw: -0.01, FreeRotation: true), 0, 0.01);
        Assert.False(double.IsNegative(zero.Yaw));
        Assert.Equal(1.1, PropTurn.Round(1.1f));
        Assert.False(double.IsNegative(PropTurn.Round(-0.001)));

        Assert.Throws<ArgumentOutOfRangeException>(() => PropTurn.By(new PropsToolSettings(), 0, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => PropTurn.By(new PropsToolSettings(), 0, double.PositiveInfinity));
    }

    [Fact]
    public void Fine_step_uses_the_rendered_orientation_and_the_held_prop_turns_clockwise()
    {
        var tool = PropTurn.By(new(Yaw: 2, Pitch: 4, Roll: -6), 0, -22.5);
        Assert.Equal(new PropsToolSettings(Yaw: -22.5, FreeRotation: true), tool);
        var held = new PropHeld(1, "Oak", new(Guid.NewGuid(), "Oak", "Oak", "Nature"),
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 8), 1, true, "token");
        Assert.InRange(Vector3.Distance(Vector3.UnitX, Vector3.Transform(Vector3.UnitX, held.Turned(tool))), 0, .00001f);
        Assert.Equal(90, PropTurn.ClipboardDegrees(90, clockwise: false));
        Assert.Equal(270, PropTurn.ClipboardDegrees(90, clockwise: true));
        Assert.Equal(90, PropTurn.ClipboardDegrees(270, clockwise: true));
    }

    [Theory]
    [InlineData(7.4, 0)]
    [InlineData(7.5, 15)]
    [InlineData(-7.5, -15)]
    [InlineData(367, 0)]
    [InlineData(-376, -15)]
    public void Rotation_snaps_each_axis(double input, double expected) =>
        Assert.Equal(expected, PropGeometry.SnapDegrees(input));

    [Fact]
    public void Rotation_free_mode_keeps_all_three_axes()
    {
        var q = PropGeometry.Rotation(12.25, -37.5, 82.75, true);
        var expected = Quaternion.CreateFromYawPitchRoll(12.25f * MathF.PI / 180, -37.5f * MathF.PI / 180, 82.75f * MathF.PI / 180);
        Assert.True(Math.Abs(Quaternion.Dot(q, expected)) > .99999f);
    }

    [Fact]
    public void Grid_snap_uses_the_given_origin_and_size()
    {
        var p = PropGeometry.Snap(new WorldPosition(10.26, 20.74, 30.24), PropSnap.Grid,
            new WorldPosition(10, 20, 30), .5, null);
        Assert.Equal(new WorldPosition(10.5, 20.5, 30), p);
    }

    [Fact]
    public void Surface_snap_uses_the_hit_and_free_mode_keeps_mid_air_position()
    {
        var air = new WorldPosition(3.25, 51.125, 8.75);
        var hit = new WorldPosition(9, 10, 11);
        Assert.Equal(air, PropGeometry.Snap(air, PropSnap.Free, default, .5, hit));
        Assert.Equal(hit, PropGeometry.Snap(air, PropSnap.Surface, default, .5, hit));
        Assert.Throws<ArgumentException>(() => PropGeometry.Snap(air, PropSnap.Surface, default, .5, null));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(2147483648d)]
    public void Invalid_coordinates_are_refused(double x) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => PropGeometry.Validate(new WorldPosition(x, 0, 0)));

    [Fact]
    public void Wheel_distance_is_clamped_and_ray_is_normalized()
    {
        Assert.Equal(new WorldPosition(0, 0, 64), PropGeometry.AirTarget(default, new Vector3(0, 0, 2), 999));
        Assert.Equal(new WorldPosition(0, 0, 2), PropGeometry.AirTarget(default, Vector3.UnitZ, -10));
        Assert.Throws<ArgumentException>(() => PropGeometry.AirTarget(default, Vector3.Zero, 10));
    }
}
