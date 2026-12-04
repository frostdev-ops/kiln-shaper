using KilnShaper.Core;
using KilnShaper.Core.Selections;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Patterns;
using Xunit;

namespace KilnShaper.Core.Tests.Kernels;

public class GeometryTests
{
    [Fact]
    public void OccupancyIsSeparateFromBuildingPaintAndStaleAirMaterial()
    {
        Assert.True(new Cell(12).IsAir);
        Assert.True(new Cell(143).IsAir);
        var unpainted = Cell.Of(143, 0);
        Assert.False(unpainted.IsAir);
        Assert.Equal(MaterialClass.Block, unpainted.Class);
        Assert.Equal((ushort)143, unpainted.Raw);
        Assert.Equal(0, unpainted.Fill);
        Assert.Equal(0.5, Cell.Metres);
    }

    [Fact]
    public void DenseVolumeCopiesInputAndUsesKilnOrder()
    {
        var cells = Enumerable.Range(1, 8).Select(i => Cell.Of((byte)i)).ToArray();
        var volume = new CellVolume(new CellBox(-1, 2, 3, 2, 2, 2), cells);
        cells[0] = Cell.Air;
        Assert.Equal(1, volume[new(-1, 2, 3)].Material);
        Assert.Equal(4, volume[new(0, 3, 3)].Material);
        Assert.Equal(8, volume[new(0, 3, 4)].Material);
        Assert.Throws<ArgumentException>(() => new CellVolume(new(0, 0, 0, 2, 2, 2), new Cell[7]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CellBox(int.MaxValue, 0, 0, 1, 1, 1));
    }

    [Fact]
    public void ShapeSelectionsHaveExactCellsAndCounts()
    {
        Assert.Equal(8, Selection.Cuboid(new(0, 0, 0, 2, 2, 2)).Count);
        var sphere = Selection.Sphere(new(0, 0, 0), 1);
        Assert.Equal(7, sphere.Count);
        Assert.Equal(new[] { new CellPos(0, 0, -1), new(0, -1, 0), new(-1, 0, 0), new(0, 0, 0), new(1, 0, 0), new(0, 1, 0), new(0, 0, 1) }, sphere.Cells().ToArray());
        Assert.Equal(5, Selection.Ellipsoid(new(-2, 0, 0, 5, 1, 1)).Count);
        Assert.Equal(15, Selection.Cylinder(new(-1, 0, -1, 3, 3, 3)).Count);
        Assert.Equal(1, Selection.Sphere(new(0, 0, 0), 0.8).Count);
        var polygon = Selection.PolygonPrism([new(0, 0, 0), new(2, 0, 0), new(0, 0, 2)], -1, 2);
        Assert.Equal(12, polygon.Count);
        Assert.False(polygon.Contains(new(2, 0, 2)));
        Assert.True(polygon.Contains(new(1, 0, 1)));
    }

    [Fact]
    public void EveryFaceCanExpandContractAndShift()
    {
        foreach (var face in Enum.GetValues<Face>())
        {
            var original = Selection.Cylinder(new(2, 3, 4, 5, 5, 5));
            Assert.Equal(original.Cells().ToArray(), original.Expand(face, 2).Contract(face, 2).Cells().ToArray());
            Assert.Equal(original.Cells().ToArray(), original.Shift(face, 3).Shift(face, -3).Cells().ToArray());
            Assert.Equal(0, original.Contract(face, 10).Count);
        }
    }

    [Fact]
    public void MasksUseSuppliedCategoriesAndSixFaceSurface()
    {
        var full = new CellVolume(new(0, 0, 0, 3, 3, 3), Enumerable.Repeat(Cell.Of(7), 27).ToArray());
        var categories = new MaterialCatalog([7], [143], [7, 9]);
        Assert.True(CellMask.Category(MaterialCategory.Ores, categories).Matches(full, new(1, 1, 1), Cell.Of(7)));
        Assert.False(CellMask.Surface.Matches(full, new(1, 1, 1), Cell.Of(7)));
        Assert.True(CellMask.Surface.Matches(full, new(0, 1, 1), Cell.Of(7)));
        Assert.True(CellMask.Solid.Matches(full, default, Cell.Of(143, 0)));
        Assert.False(CellMask.Materials([7]).And(CellMask.Air).Matches(full, default, Cell.Of(7)));
    }

    [Fact]
    public void WeightedPatternsAreCoordinateStableAndValidateWeights()
    {
        var a = new WeightedPattern([new(Cell.Of(1), 1), new(Cell.Of(2), 3)], 123);
        var b = new WeightedPattern([new(Cell.Of(1), 1), new(Cell.Of(2), 3)], 123);
        var points = Selection.Cuboid(new(-5, -2, -3, 10, 4, 6)).Cells().ToArray();
        Assert.Equal(points.Select(a.Sample), points.Select(b.Sample));
        Assert.Equal(points.Select(a.Sample), points.Reverse().Select(a.Sample).Reverse());
        Assert.Equal(2, points.Select(a.Sample).Distinct().Count());
        Assert.Throws<ArgumentOutOfRangeException>(() => new WeightedPattern([new(Cell.Of(1), 0)], 0));
        Assert.Throws<ArgumentException>(() => new WeightedPattern([], 0));
    }
}
