using KilnShaper.Core;
using KilnShaper.Ops;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>The material new ground gets when none is chosen: the one on the surface around it.</summary>
public sealed class GroundPatternTests
{
    private const byte Grass = 1, Soil = 3, Rock = 9;

    private static CellVolume Volume(int size, Func<int, int, int, Cell> at)
    {
        var box = new CellBox(-4, 20, 7, size, size, size);
        var cells = new Cell[box.Count];
        int i = 0;
        for (int z = 0; z < size; z++)
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++) cells[i++] = at(x, y, z);
        return new CellVolume(box, cells);
    }

    private static byte? Material(CellVolume v) => GroundPattern.Dominant(v)?.Sample(default).Material;

    [Fact]
    public void Thin_grass_over_deep_soil_gives_grass() =>
        Assert.Equal(Grass, Material(Volume(8, (_, y, _) => y < 5 ? Cell.Of(Soil) : y == 5 ? Cell.Of(Grass, 90) : Cell.Air)));

    [Fact]
    public void The_most_common_surface_wins_on_mixed_ground() =>
        Assert.Equal(Rock, Material(Volume(8, (x, y, _) => y < 3 ? Cell.Of(Soil) : y == 3 ? Cell.Of(x < 3 ? Grass : Rock) : Cell.Air)));

    [Fact]
    public void Ground_that_reaches_the_top_of_what_was_read_has_no_surface_there() =>
        Assert.Equal(Grass, Material(Volume(8, (x, y, _) => x < 6 ? Cell.Of(Soil) : y < 2 ? Cell.Of(Grass) : Cell.Air)));

    [Fact]
    public void Deep_in_the_ground_it_is_what_most_of_it_is() =>
        Assert.Equal(Soil, Material(Volume(8, (_, y, _) => Cell.Of(y < 6 ? Soil : Rock))));

    [Fact]
    public void Blocks_and_air_give_no_ground() =>
        Assert.Null(Material(Volume(8, (_, y, _) => y < 4 ? Cell.Of(130) : Cell.Air)));
}
