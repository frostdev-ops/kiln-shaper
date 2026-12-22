using KilnShaper.Core;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Core.Selections;
using Xunit;

namespace KilnShaper.Core.Tests.Kernels;

public class OperationTests
{
    private static readonly SinglePattern Stone = new(7);
    private static readonly CellBox Box = new(0, 0, 0, 3, 3, 3);
    private static readonly Selection All = Selection.Cuboid(Box);
    private static CellVolume Full() => new(Box, Enumerable.Repeat(Cell.Of(1), 27).ToArray());
    internal static void Exact(IReadOnlyList<CellChange> changes, params CellPos[] positions) => Assert.Equal(positions.OrderBy(p => p.Z).ThenBy(p => p.Y).ThenBy(p => p.X), changes.Select(c => c.Position).OrderBy(p => p.Z).ThenBy(p => p.Y).ThenBy(p => p.X));

    [Fact]
    public void SetAndReplaceRespectMaskAndDoNotMutateInput()
    {
        var v = new CellVolume(new(0, 0, 0, 3, 1, 1), [Cell.Of(1), Cell.Of(2), Cell.Of(1)]);
        var sel = Selection.Cuboid(v.Bounds);
        var changes = EditOperations.Replace(v, sel, CellMask.Materials([1]), Stone);
        Exact(changes, new(0, 0, 0), new(2, 0, 0));
        Assert.All(changes, c => { Assert.Equal(Cell.Of(1), c.Before); Assert.Equal(Cell.Of(7), c.After); });
        Assert.Equal(Cell.Of(1), v[new(0, 0, 0)]);
        Assert.DoesNotContain(EditOperations.Set(v, sel, CellMask.All, new SinglePattern(1)), c => c.Before.Material == 1);
    }

    [Fact]
    public void WallsOutlineFloorAndCeilingHaveExactGeometry()
    {
        var v = new CellVolume(Box);
        var walls = EditOperations.Walls(v, All, CellMask.All, Stone);
        Assert.Equal(24, walls.Count);
        Assert.DoesNotContain(walls, c => c.Position.X == 1 && c.Position.Z == 1);
        var outline = EditOperations.Outline(v, All, CellMask.All, Stone);
        Assert.Equal(26, outline.Count);
        Assert.DoesNotContain(outline, c => c.Position == new CellPos(1, 1, 1));
        Exact(EditOperations.Floor(v, All, CellMask.All, Stone), Enumerable.Range(0, 9).Select(i => new CellPos(i % 3, 0, i / 3)).ToArray());
        Exact(EditOperations.Ceiling(v, All, CellMask.All, Stone), Enumerable.Range(0, 9).Select(i => new CellPos(i % 3, 2, i / 3)).ToArray());
    }

    [Fact]
    public void HollowKeepsShellAndCanHaveMultipleLayers()
    {
        Exact(EditOperations.Hollow(Full(), All, CellMask.All, 1), new CellPos(1, 1, 1));
        Assert.Equal(Cell.Air, Assert.Single(EditOperations.Hollow(Full(), All, CellMask.All, 1)).After);
        Assert.Empty(EditOperations.Hollow(Full(), All, CellMask.All, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => EditOperations.Hollow(Full(), All, CellMask.All, 0));
    }

    [Fact]
    public void OverlayOnlyAddsDirectlyAboveOccupiedCellsWithinSelection()
    {
        var v = new CellVolume(new(0, 0, 0, 1, 4, 1), [Cell.Of(1), Cell.Of(143, 0), Cell.Air, Cell.Air]);
        var changes = EditOperations.Overlay(v, Selection.Cuboid(v.Bounds), CellMask.All, Stone);
        Exact(changes, new CellPos(0, 2, 0));
        Assert.Equal(Cell.Of(7), changes[0].After);
    }

    [Fact]
    public void ExcavationFiltersAndRefusesWholeProtectedPlan()
    {
        var v = new CellVolume(new(0, 0, 0, 4, 1, 1), [Cell.Of(1), Cell.Of(143, 0), Cell.Of(9), new Cell(7)]);
        var s = Selection.Cuboid(v.Bounds);
        Exact(EditOperations.Excavate(v, s, CellMask.All, ExcavationFilter.Blocks), new CellPos(1, 0, 0));
        Exact(EditOperations.Excavate(v, s, CellMask.All, ExcavationFilter.Terrain), new CellPos(0, 0, 0), new(2, 0, 0));
        Exact(EditOperations.Excavate(v, s, CellMask.Materials([9])), new CellPos(2, 0, 0));
        Assert.Throws<InvalidOperationException>(() => EditOperations.Excavate(v, s, CellMask.All, isProtected: p => p.X == 2));
        Assert.False(v[new(0, 0, 0)].IsAir);
    }

    [Fact]
    public void SmoothUsesTheOriginalSurfaceAndNeverChangesBuildingPaint()
    {
        // Suspended samples still decay to round(255/7). Air between them has no floor, so no
        // unsupported 73-fill bridge is created as it was by the old seven-point blur.
        var v = new CellVolume(new(0, 0, 0, 4, 1, 1), [Cell.Of(1), Cell.Air, Cell.Of(1), Cell.Of(143, 0)]);
        var changes = EditOperations.Smooth(v, Selection.Cuboid(v.Bounds), CellMask.All, Stone);
        Exact(changes, new CellPos(0, 0, 0), new(2, 0, 0));
        Assert.Equal(Cell.Of(1, 36), changes.Single(c => c.Position.X == 0).After);
        Assert.Equal(Cell.Of(1, 36), changes.Single(c => c.Position.X == 2).After);
        // With a floor, both crests see the original gap. Each gives round(255/8) to the new material.
        var supported = new CellVolume(new(0, -1, 0, 5, 2, 1),
            [Cell.Of(1), Cell.Of(1), Cell.Of(1), Cell.Of(1), Cell.Of(1),
             Cell.Of(1), Cell.Air, Cell.Of(2), Cell.Of(143, 0), Cell.Of(151, 92)]);
        var after = supported.Apply(EditOperations.Smooth(supported, Selection.Cuboid(new(0, 0, 0, 5, 1, 1)), CellMask.All, Stone));
        Assert.Equal(Cell.Of(1, 223), after[new(0, 0, 0)]);
        Assert.Equal(Cell.Of(7, 64), after[new(1, 0, 0)]);
        Assert.Equal(Cell.Of(2, 223), after[new(2, 0, 0)]);
        Assert.Equal(Cell.Of(143, 0), after[new(3, 0, 0)]);
        Assert.Equal(Cell.Of(151, 92), after[new(4, 0, 0)]);
        Assert.Equal(Cell.Air, supported[new(1, 0, 0)]);
    }

    [Fact]
    public void FlattenAndRaiseLowerWorkOnTerrainNotBuildings()
    {
        var v = new CellVolume(new(0, 0, 0, 1, 5, 1), [Cell.Of(1), Cell.Of(1, 80), Cell.Air, Cell.Of(143, 0), Cell.Air]);
        var s = Selection.Cuboid(v.Bounds);
        var flatten = EditOperations.Flatten(v, s, CellMask.All, Stone, 2);
        Exact(flatten, new CellPos(0, 1, 0), new(0, 2, 0));
        Assert.All(flatten, c => Assert.Equal(255, c.After.Fill));
        var raised = EditOperations.RaiseLower(v, s, CellMask.All, Stone, 2);
        // The thin top (fill 80) fills up and moves on; its second cell up is the building's.
        Exact(raised, new CellPos(0, 1, 0), new(0, 2, 0));
        Assert.Equal(Cell.Of(1), raised[0].After);
        Assert.Equal(Cell.Of(7), raised[1].After);
        var lowered = EditOperations.RaiseLower(v, s, CellMask.All, Stone, -1);
        Exact(lowered, new CellPos(0, 0, 0), new(0, 1, 0));
        Assert.Equal(Cell.Of(1, 80), lowered[0].After);
        Assert.Equal(Cell.Air, lowered[1].After);
        Assert.Empty(EditOperations.RaiseLower(v, s, CellMask.All, Stone, 0));
    }

    [Theory]
    [InlineData(7, 9, 60)]
    [InlineData(143, 144, 0)]
    [InlineData(143, 144, 170)]
    public void TapestryKeepsFillOrPaintAndOccupancy(byte from, byte to, byte fill)
    {
        var v = new CellVolume(new(0, 0, 0, 2, 1, 1), [Cell.Of(from, fill), Cell.Air]);
        var c = Assert.Single(EditOperations.Tapestry(v, Selection.Cuboid(v.Bounds), CellMask.All, new SinglePattern(to), from >= 128 ? MaterialClass.Block : MaterialClass.Terrain));
        Assert.Equal(Cell.Of(to, fill), c.After);
        Assert.Throws<ArgumentException>(() => EditOperations.Tapestry(v, Selection.Cuboid(v.Bounds), CellMask.All, new SinglePattern(from >= 128 ? (byte)1 : (byte)143), from >= 128 ? MaterialClass.Block : MaterialClass.Terrain));
    }

    [Theory]
    [InlineData(MasonryKind.BoxSolid, 26)]
    [InlineData(MasonryKind.BoxWalls, 24)]
    [InlineData(MasonryKind.BoxFloor, 9)]
    [InlineData(MasonryKind.RoundSolid, 14)]
    [InlineData(MasonryKind.RoundWalls, 12)]
    [InlineData(MasonryKind.RoundFloor, 5)]
    public void MasonryOnlyFillsEmptyCells(MasonryKind kind, int count)
    {
        var cells = new Cell[27]; cells[Box.Index(1, 1, 1)] = Cell.Of(143, 0);
        var v = new CellVolume(Box, cells);
        var changes = EditOperations.Masonry(v, All, CellMask.All, Stone, kind);
        Assert.Equal(count, changes.Count);
        var expected = Enumerable.Range(0, 27).Select(i => new CellPos(i % 3, i / 3 % 3, i / 9)).Where(p =>
        {
            if (p == new CellPos(1, 1, 1)) return false;
            bool round = kind >= MasonryKind.RoundSolid;
            if (round && (p.X - 1) * (p.X - 1) + (p.Z - 1) * (p.Z - 1) > 1) return false;
            return kind switch
            {
                MasonryKind.BoxWalls => p.X != 1 || p.Z != 1,
                MasonryKind.RoundWalls => p.X != 1 || p.Z != 1,
                MasonryKind.BoxFloor or MasonryKind.RoundFloor => p.Y == 0,
                _ => true
            };
        }).ToArray();
        Exact(changes, expected);
        Assert.All(changes, c => { Assert.True(c.Before.IsAir); Assert.Equal(Cell.Of(7), c.After); });
    }

    [Fact]
    public void MasonryCanAnchorItsLowCornerAboveAnOccupiedSurface()
    {
        var v = new CellVolume(new(0, 0, 0, 2, 3, 1), [Cell.Of(1), Cell.Air, Cell.Air, Cell.Air, Cell.Air, Cell.Air]);
        var changes = EditOperations.Masonry(v, Selection.Cuboid(new(9, 9, 9, 2, 1, 1)), CellMask.All, Stone, MasonryKind.BoxSolid, new CellPos(0, 0, 0));
        Exact(changes, new CellPos(0, 1, 0), new(1, 1, 0));
        Assert.Throws<ArgumentException>(() => EditOperations.Masonry(v, All, CellMask.All, Stone, MasonryKind.BoxSolid, new CellPos(1, 0, 0)));
    }

    [Fact]
    public void PatternPreviewAndSetAreIdentical()
    {
        var v = new CellVolume(Box);
        var p = new WeightedPattern([new(Cell.Of(1), 3), new(Cell.Of(2), 1)], 887);
        var changes = EditOperations.Set(v, All, CellMask.All, p);
        Assert.Equal(All.Cells().Select(p.Sample), changes.Select(c => c.After));
    }
}
