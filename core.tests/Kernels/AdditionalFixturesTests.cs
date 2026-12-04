using System.Numerics;
using KilnShaper.Core;
using KilnShaper.Core.Clipboard;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Core.Selections;
using Xunit;

namespace KilnShaper.Core.Tests.Kernels;

public class AdditionalFixturesTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1_000_000_000)]
    [InlineData(-1_000_000_000)]
    public void PolygonCellGeometryDoesNotDependOnWorldTranslation(int offset)
    {
        var polygon = Selection.PolygonPrism([new(offset, 0, offset), new(offset + 2, 0, offset), new(offset, 0, offset + 2)], 0, 1);
        Assert.Equal(new[] { new CellPos(offset, 0, offset), new(offset + 1, 0, offset), new(offset + 2, 0, offset), new(offset, 0, offset + 1), new(offset + 1, 0, offset + 1), new(offset, 0, offset + 2) }, polygon.Cells().ToArray());
    }

    [Fact]
    public void ConcavePolygonAndItsResizingPreserveTheNotch()
    {
        var p = Selection.PolygonPrism([new(0, 0, 0), new(3, 0, 0), new(3, 0, 1), new(1, 0, 1), new(1, 0, 3), new(0, 0, 3)], 2, 1);
        Assert.Equal(new[] { new CellPos(0, 2, 0), new(1, 2, 0), new(2, 2, 0), new(3, 2, 0), new(0, 2, 1), new(1, 2, 1), new(2, 2, 1), new(3, 2, 1), new(0, 2, 2), new(1, 2, 2), new(0, 2, 3), new(1, 2, 3) }, p.Cells().ToArray());
        Assert.Equal(p.Cells().ToArray(), p.Expand(Face.East, 3).Contract(Face.East, 3).Cells().ToArray());
        Assert.False(p.Expand(Face.East, 3).Contains(new(6, 2, 3)));
    }

    [Theory]
    [InlineData(MirrorAxis.EastWest)]
    [InlineData(MirrorAxis.NorthSouth)]
    [InlineData(MirrorAxis.UpDown)]
    public void EachMirrorHasExactNontrivialCellOrdering(MirrorAxis axis)
    {
        var c = new CellClipboard(2, 2, 2, Enumerable.Range(1, 8).Select(m => Cell.Of((byte)m)).ToArray());
        byte[] expected = axis switch
        {
            MirrorAxis.EastWest => [2, 1, 4, 3, 6, 5, 8, 7],
            MirrorAxis.NorthSouth => [5, 6, 7, 8, 1, 2, 3, 4],
            _ => [3, 4, 1, 2, 7, 8, 5, 6]
        };
        Assert.Equal(expected, c.Mirror(axis).Cells.ToArray().Select(v => v.Material));
        Assert.False(c.Mirror(axis).HasMirroredAsymmetricProps);
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void MixedCellStatesAndMembershipSurviveRotationRoundTrips(int degrees)
    {
        Cell[] cells = [Cell.Air, new Cell(9), Cell.Of(7, 42), Cell.Of(143, 0), new Cell(143), Cell.Of(144, 170), Cell.Of(1), Cell.Air, Cell.Of(2), Cell.Of(3), Cell.Air, Cell.Of(4)];
        var membership = Enumerable.Range(0, cells.Length).Select(i => i % 3 != 0).ToArray();
        var c = new CellClipboard(2, 2, 3, cells, included: membership);
        var rotated = c.Rotate(degrees).Rotate(-degrees);
        Assert.Equal(cells, rotated.Cells.ToArray()); Assert.Equal(membership, rotated.Included.ToArray());
        cells[0] = Cell.Of(100); membership[0] = true;
        Assert.Equal(Cell.Air, c.Cells[0]); Assert.False(c.Included[0]);
    }

    [Fact]
    public void IrregularClipboardNeverClearsExcludedBoundingCorners()
    {
        var source = new CellVolume(new(0, 0, 0, 3, 1, 3));
        var clipboard = ClipboardOperations.Copy(source, Selection.Cylinder(source.Bounds));
        var target = new CellVolume(source.Bounds, Enumerable.Repeat(Cell.Of(1), 9).ToArray());
        var changes = ClipboardOperations.Paste(target, clipboard, default, includeAir: true).Cells;
        OperationTests.Exact(changes, new CellPos(1, 0, 0), new(0, 0, 1), new(1, 0, 1), new(2, 0, 1), new(1, 0, 2));
        Assert.All(changes, c => Assert.Equal(Cell.Air, c.After));
    }

    [Fact]
    public void OverlappingStackResolvesFinalValuesOnlyOnce()
    {
        var v = new CellVolume(new(0, 0, 0, 4, 1, 1), [Cell.Of(1), Cell.Of(2), Cell.Air, Cell.Air]);
        var edit = ClipboardOperations.Stack(v, Selection.Cuboid(new(0, 0, 0, 2, 1, 1)), new CellPos(1, 0, 0), 2);
        Assert.Equal(new[] { Cell.Of(1), Cell.Of(1), Cell.Of(1), Cell.Of(2) }, v.Apply(edit.Cells).Cells.ToArray());
        Assert.Equal(3, edit.Cells.Count);
    }

    [Fact]
    public void OnlySixFaceNeighborsCountAsSurfaceAndBooleanMasksCompose()
    {
        var b = new CellBox(0, 0, 0, 3, 3, 3); var cells = Enumerable.Repeat(Cell.Of(7), 27).ToArray();
        cells[0] = Cell.Air; var v = new CellVolume(b, cells);
        Assert.False(CellMask.Surface.Matches(v, new(1, 1, 1), Cell.Of(7)));
        var mask = CellMask.Materials([7]).Or(CellMask.Materials([9])).And(CellMask.Air.Not());
        Assert.True(mask.Matches(v, default, Cell.Of(9)));
        Assert.False(mask.Matches(v, default, new Cell(9)));
        var categories = new MaterialCatalog([7], [143], [9]);
        Assert.True(CellMask.Category(MaterialCategory.Blocks, categories).Matches(v, default, Cell.Of(143, 0)));
        Assert.False(CellMask.Category(MaterialCategory.Blocks, categories).Matches(v, default, new Cell(143)));
    }

    [Fact]
    public void WeightedPaletteUsesActualWeightsAndSeed()
    {
        WeightedCell[] palette = [new(Cell.Of(1), 1), new(Cell.Of(2), 3)];
        var a = new WeightedPattern(palette, 123); var b = new WeightedPattern(palette, 124);
        var points = Enumerable.Range(0, 10_000).Select(x => new CellPos(x, -1, 42)).ToArray();
        Assert.InRange(points.Count(p => a.Sample(p).Material == 2), 7_250, 7_750);
        Assert.Contains(points, p => a.Sample(p) != b.Sample(p));
        palette[0] = new(Cell.Of(99), 100);
        Assert.DoesNotContain(points, p => a.Sample(p).Material == 99);
    }

    [Fact]
    public void PaintZeroBuildingsCanBePaintedAddedAndDugWithoutLosingOccupancy()
    {
        var b = new CellBox(0, 0, 0, 1, 1, 1); var v = new CellVolume(b, [Cell.Of(143, 0)]);
        var paint = Assert.Single(BrushOperations.Stroke(v, CellMask.All, new SinglePattern(144), new(BrushKind.Paint, default, 0)));
        Assert.Equal(Cell.Of(144, 0), paint.After);
        Assert.Empty(BrushOperations.Stroke(v, CellMask.All, new SinglePattern(7), new(BrushKind.Add, default, 0)));
        Assert.Equal(Cell.Air, Assert.Single(BrushOperations.Stroke(v, CellMask.All, new SinglePattern(7), new(BrushKind.Dig, default, 0))).After);
        Assert.Equal(Cell.Of(143, 0), Assert.Single(BrushOperations.Stroke(new CellVolume(b), CellMask.All, new SinglePattern(Cell.Of(143, 0)), new(BrushKind.Add, default, 0))).After);
    }

    [Fact]
    public void ApplyChecksBeforeValuesAndUniqueTargetsWithoutMutatingSnapshot()
    {
        var v = new CellVolume(new(0, 0, 0, 1, 1, 1));
        Assert.Throws<InvalidOperationException>(() => v.Apply([new(default, Cell.Of(1), Cell.Of(2))]));
        Assert.Throws<InvalidOperationException>(() => v.Apply([new(default, Cell.Air, Cell.Of(2)), new(default, Cell.Air, Cell.Of(3))]));
        Assert.True(v.Cells[0].IsAir);
    }

    [Fact]
    public void InvalidPropTransformsAreRefusedAtCaptureBoundary()
    {
        Assert.Throws<ArgumentException>(() => new CellClipboard(1, 1, 1, [Cell.Air], [new(Guid.Empty, new Vector3(float.NaN, 0, 0))]));
    }
    [Fact]
    public void HollowShellChecksAllCloserNeighborsInADiscretizedConcaveNotch()
    {
        var s = Selection.PolygonPrism([new(0, 0, 0), new(8, 0, 0), new(8, 0, 8), new(0, 0, 8), new(0, 0, 1), new(5, 0, 4)], 0, 7);
        var v = new CellVolume(s.Bounds, Enumerable.Repeat(Cell.Of(7), (int)s.Bounds.Count).ToArray());
        var target = new CellPos(3, 3, 2);
        Assert.True(s.Contains(target)); Assert.False(s.Contains(new(2, 3, 2)));
        var mask = new CellMask((_, p, _) => p == target);
        Assert.Empty(EditOperations.Hollow(v, s, mask, 2));
    }

    [Theory]
    [InlineData(MasonryKind.BoxSolid, 27)]
    [InlineData(MasonryKind.BoxWalls, 24)]
    [InlineData(MasonryKind.BoxFloor, 9)]
    public void BoxMasonryUsesTheBoxShapeEvenWhenSelectionWasRounded(MasonryKind kind, int expected)
    {
        var v = new CellVolume(new(-1, -1, -1, 3, 3, 3));
        var changes = EditOperations.Masonry(v, Selection.Sphere(default, 1), CellMask.All, new SinglePattern(7), kind);
        Assert.Equal(expected, changes.Count);
        Assert.Contains(changes, c => c.Position == new CellPos(-1, -1, -1));
    }

}
