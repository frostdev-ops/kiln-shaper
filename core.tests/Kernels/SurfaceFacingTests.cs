using System.Numerics;
using KilnShaper.Core.Ops;
using Xunit;

namespace KilnShaper.Core.Tests.Kernels;

/// <summary>Which way the ground or wall in front of a brush faces: what its ring lies on.</summary>
public sealed class SurfaceFacingTests
{
    private static readonly CellBox Box = new(-14, -14, -14, 29, 29, 29);

    private static CellVolume Volume(Func<CellPos, double> share, bool blocks = false)
    {
        var cells = new Cell[Box.Count];
        for (int z = Box.Z; z < Box.End.Z; z++)
        for (int y = Box.Y; y < Box.End.Y; y++)
        for (int x = Box.X; x < Box.End.X; x++)
        {
            byte fill = (byte)Math.Round(Math.Clamp(share(new(x, y, z)), 0, 1) * 255);
            if (fill > 0) cells[Box.Index(new(x, y, z))] = blocks ? new Cell((ushort)(200 | fill << 8), true) : Cell.Of(5, fill);
        }
        return new CellVolume(Box, cells);
    }

    // Natural ground: every column is filled up to the height, its top cell in part.
    private static CellVolume Ground(Func<double, double, double> height) => Volume(p => height(p.X, p.Z) - p.Y);

    // The first empty cell above the ground in the middle.
    private static CellPos Above(CellVolume v)
    {
        int y = Box.Y;
        while (v[new(0, y, 0)].Fill > 0) y++;
        return new(0, y, 0);
    }

    private static double Degrees(Vector3 a, Vector3 b) => Math.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(b)), -1, 1)) * 180 / Math.PI;

    [Theory]
    [InlineData(0, 0)]
    [InlineData(.1, 0)]     // gentler than one step over the whole brush
    [InlineData(.5, 0)]
    [InlineData(-.5, .3)]
    [InlineData(1, 0)]
    [InlineData(0, -2)]
    public void Natural_ground_gives_its_own_slope_and_not_its_steps(double alongX, double alongZ)
    {
        var v = Ground((x, z) => .4 + alongX * x + alongZ * z);
        foreach (double size in new[] { 3, 6, 12.0 })
        {
            var facing = SurfaceFacing.Of(v, Above(v), size);
            Assert.NotNull(facing);
            Assert.Equal(1, facing.Value.Length(), 4);
            Assert.InRange(Degrees(facing.Value, new((float)-alongX, 1, (float)-alongZ)), 0, 9);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_wall_faces_sideways_and_a_ceiling_down(bool blocks)
    {
        var wall = Volume(p => p.X < 0 ? 1 : 0, blocks);
        var ceiling = Volume(p => p.Y > 0 ? 1 : 0, blocks);
        foreach (double size in new[] { 0, 1, 4, 40.0 })
        {
            Assert.InRange(Degrees(SurfaceFacing.Of(wall, new(0, 0, 0), size)!.Value, Vector3.UnitX), 0, .1);
            Assert.InRange(Degrees(SurfaceFacing.Of(ceiling, new(0, 0, 0), size)!.Value, -Vector3.UnitY), 0, .1);
        }
    }

    [Fact]
    public void A_wall_one_block_thick_is_a_wall_whatever_lies_behind_it()
    {
        // The wall, and behind it a floor at the same height as the aim and solid rock.
        var v = Volume(p => p.X == -1 || p.X < -1 && p.Y < 0 || p.X < -5 ? 1 : 0, blocks: true);
        Assert.InRange(Degrees(SurfaceFacing.Of(v, new(0, 0, 0), 8)!.Value, Vector3.UnitX), 0, .1);
        // Near its top the way over it is short, but the side in front still wins.
        var low = Volume(p => p.X == -1 && p.Y < 3 ? 1 : 0, blocks: true);
        Assert.InRange(Degrees(SurfaceFacing.Of(low, new(0, 0, 0), 8)!.Value, Vector3.UnitX), 0, 40);
    }

    [Fact]
    public void Where_a_wall_meets_the_floor_it_leans_toward_the_nearer_one()
    {
        var v = Volume(p => p.X < 0 || p.Y < -6 ? 1 : 0);
        var high = SurfaceFacing.Of(v, new(0, 0, 0), 8)!.Value;
        var corner = SurfaceFacing.Of(v, new(0, -6, 0), 8)!.Value;
        var floor = SurfaceFacing.Of(v, new(6, -6, 0), 8)!.Value;
        Assert.InRange(Degrees(high, Vector3.UnitX), 0, 25);
        Assert.InRange(Degrees(corner, Vector3.UnitX), 44, 46);
        Assert.InRange(Degrees(floor, Vector3.UnitY), 0, 25);
    }

    [Fact]
    public void Nothing_to_lie_on_gives_no_answer()
    {
        Assert.Null(SurfaceFacing.Of(Volume(_ => 0), new(0, 0, 0), 6));                                      // open air
        Assert.Null(SurfaceFacing.Of(Volume(_ => 1), new(0, 0, 0), 6));                                      // inside the rock
        Assert.Null(SurfaceFacing.Of(Volume(p => p.Y < 0 ? 1 : 0), new(100, 0, 0), 6));                      // not read
        Assert.Null(SurfaceFacing.Of(Volume(p => p.X == 0 && p.Y == 0 ? 0 : 1), new(0, 0, 0), 6));           // a tunnel one cell wide
        // The edge of what was read is no cliff.
        Assert.InRange(Degrees(SurfaceFacing.Of(Volume(p => p.Y < 0 ? 1 : 0), new(14, 0, 14), 6)!.Value, Vector3.UnitY), 0, .1);
    }
}
