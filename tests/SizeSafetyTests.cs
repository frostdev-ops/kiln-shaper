using System.Diagnostics;
using Kiln;
using KilnShaper.Ops;
using KilnShaper.Server;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Sizes far bigger than any world: counted without wrapping round, and cut into parts without listing them.</summary>
public sealed class SizeSafetyTests
{
    [Theory]
    [InlineData(3, 4, 5, 60)]
    [InlineData(1, 1, 1, 1)]
    [InlineData(0, 4, 5, 0)]
    [InlineData(-3, 4, 5, 0)]
    [InlineData(1 << 22, 1 << 21, 1 << 21, long.MaxValue)] // 2^64 cells: Kiln's own count says 0
    [InlineData(int.MaxValue, int.MaxValue, int.MaxValue, long.MaxValue)]
    [InlineData(int.MaxValue, int.MaxValue, 1, 4_611_686_014_132_420_609)]
    [InlineData(int.MaxValue, int.MaxValue, 2, 9_223_372_028_264_841_218)]
    [InlineData(int.MaxValue, int.MaxValue, 3, long.MaxValue)]
    public void A_box_s_cells_never_wrap_round(int sx, int sy, int sz, long cells) =>
        Assert.Equal(cells, SafeCells.Count(new CellBox(-7, 5, 9, sx, sy, sz)));

    [Theory]
    [InlineData(100, 10, 77, 1, 32_768)]
    [InlineData(4096, 3, 1, 0, 32_768)]
    [InlineData(1, 200, 5000, 2, 32_768)]
    [InlineData(333, 1, 333, 0, 100)]
    public void The_parts_cover_the_area_once_and_are_as_many_as_announced(int sx, int sy, int sz, int border, int most)
    {
        var box = new CellBox(-11, 4, -50, sx, sy, sz);
        var (parts, total) = KernelStream.Tiles(box, border, most);
        var list = parts.ToList();
        Assert.Equal(total, list.Count);
        Assert.Equal(box.Count, list.Sum(b => b.Count));
        Assert.All(list, b => Assert.True(b.Y == box.Y && b.SizeY == box.SizeY && b.X >= box.X && b.Z >= box.Z &&
            b.X + b.SizeX <= box.X + box.SizeX && b.Z + b.SizeZ <= box.Z + box.SizeZ));
        Assert.Equal(list.Count, list.Select(b => (b.X, b.Z)).Distinct().Count());
    }

    [Fact]
    public void The_first_part_of_an_absurd_area_is_there_at_once()
    {
        var watch = Stopwatch.StartNew();
        var (parts, total) = KernelStream.Tiles(new CellBox(int.MaxValue - (1 << 30) - 1, 9, -(1 << 30), 1 << 30, 1, 1 << 30), 0, 1 << 22);
        Assert.Equal(3, parts.Take(3).Count());
        Assert.InRange(total, 200_000, int.MaxValue);
        Assert.True(watch.ElapsedMilliseconds < 1000, $"{watch.ElapsedMilliseconds} ms");
    }
}
