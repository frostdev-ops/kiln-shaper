using System.Numerics;
using Kiln;
using KilnShaper.Props;
using Xunit;

namespace KilnShaper.Tests;

public sealed class PropsGeometryTests
{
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
