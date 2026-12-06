using KilnShaper.Core;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Core.Selections;
using Xunit;

namespace KilnShaper.Core.Tests.Kernels;

public class TerrainFragmentTests
{
    private static readonly CellBox Box = new(-3, -3, -3, 7, 7, 7);
    private static readonly SinglePattern Ground = new(12);
    private static readonly Selection Center = Selection.Cuboid(new(0, 0, 0, 1, 1, 1));

    private static CellVolume Volume(params (CellPos Position, Cell Cell)[] placed)
    {
        var cells = new Cell[Box.Count];
        foreach (var (p, c) in placed) cells[Box.Index(p)] = c;
        return new(Box, cells);
    }

    [Fact]
    public void WeakSmoothMakesProgressTowardItsMeanOnConnectedTerrain()
    {
        var v = Volume((default, Cell.Of(12, 80)), (new(0, -1, 0), Cell.Of(12)));
        var c = Assert.Single(EditOperations.Smooth(v, Center, CellMask.All, Ground, .01));
        Assert.Equal(Cell.Of(12, 79), c.After);
    }

    [Theory]
    [InlineData(1, .01)]
    [InlineData(1, .1)]
    [InlineData(40, .1)]
    [InlineData(40, 1)]
    public void SmoothDoesNotLeaveDetachedLowFillComponents(byte fill, double strength)
    {
        var cells = new List<(CellPos, Cell)>();
        for (int z = 0; z < 2; z++)
        for (int y = 0; y < 2; y++)
        for (int x = 0; x < 2; x++) cells.Add((new(x, y, z), Cell.Of(12, fill)));
        var original = Volume(cells.ToArray());
        var selection = Selection.Cuboid(new(-2, -2, -2, 5, 5, 5));
        var after = original.Apply(EditOperations.Smooth(original, selection, CellMask.All, Ground, strength));
        Assert.All(after.Cells.ToArray(), c => Assert.True(c.IsAir));
    }

    [Theory]
    [InlineData(BrushKind.Smooth)]
    [InlineData(BrushKind.Flatten)]
    [InlineData(BrushKind.Dig)]
    public void DensityToolsDoNotCreateDetachedNearEmptyCells(BrushKind kind)
    {
        var original = Volume((default, Cell.Of(12)));
        var stroke = new BrushStroke(kind, default, 0, kind == BrushKind.Smooth ? 1 : .99, FlattenY: -1);
        var after = original.Apply(BrushOperations.Stroke(original, CellMask.All, Ground, stroke));
        Assert.True(after[default].IsAir);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WeakRaiseBrushBuildsDetachedTerrainGradually(bool soft)
    {
        foreach (double strength in new[] { .01, .1, .15 })
        {
            var volume = Volume();
            var stroke = new BrushStroke(BrushKind.Add, default, 0, strength);
            List<CellChange> Dab() => soft ? BrushOperations.Stroke(volume, CellMask.All, Ground, stroke, _ => strength)
                : BrushOperations.Stroke(volume, CellMask.All, Ground, stroke);
            var first = Assert.Single(Dab());
            Assert.Equal(Cell.Of(12, (byte)Math.Round(255 * strength, MidpointRounding.AwayFromZero)), first.After);
            volume = volume.Apply([first]);
            for (int i = 0; i < 512 && volume[default].Fill < 255; i++)
            {
                var change = Assert.Single(Dab());
                Assert.True(change.After.Fill > change.Before.Fill);
                Assert.Equal((byte)12, change.After.Material);
                volume = volume.Apply([change]);
            }
            Assert.Equal(Cell.Of(12), volume[default]);
        }
    }

    [Theory]
    [InlineData(BrushKind.Dig)]
    [InlineData(BrushKind.Flatten)]
    public void CleanupChecksTheResultOfTheWholeDabNotOldNeighbours(BrushKind kind)
    {
        var original = Volume((default, Cell.Of(12)), (new(1, 0, 0), Cell.Of(12)));
        var stroke = new BrushStroke(kind, default, 1, .9, FlattenY: -4);
        var after = original.Apply(BrushOperations.Stroke(original, CellMask.All, Ground, stroke));
        Assert.True(after[default].IsAir);
        Assert.True(after[new(1, 0, 0)].IsAir);
    }

    [Theory]
    [InlineData(BrushKind.Smooth)]
    [InlineData(BrushKind.Flatten)]
    [InlineData(BrushKind.Dig)]
    public void RepeatedWeakDabsFinishWithoutLeavingFragments(BrushKind kind)
    {
        var volume = Volume((default, Cell.Of(12)), (new(1, 0, 0), Cell.Of(12)));
        var stroke = new BrushStroke(kind, default, 2, .01, FlattenY: -4);
        for (int i = 0; i < 512; i++)
        {
            var changes = BrushOperations.Stroke(volume, CellMask.All, Ground, stroke);
            if (changes.Count == 0) break;
            volume = volume.Apply(changes);
        }
        Assert.All(volume.Cells.ToArray(), c => Assert.True(c.IsAir));
    }

    [Fact]
    public void RepairKeepsConnectedThinChainsCornerConnectionsAndBuildingsExactly()
    {
        var debris = new CellPos(-2, 2, -2);
        var original = Volume((debris, Cell.Of(12, 40)), (default, Cell.Of(12, 1)),
            (new(1, 0, 0), Cell.Of(12, 1)), (new(2, 0, 0), Cell.Of(12)),
            (new(1, 1, 1), Cell.Of(143, 0)), (new(2, 2, 2), Cell.Of(12, 1)));
        var changes = EditOperations.ClearFragments(original, Selection.Cuboid(Box), CellMask.All);
        var only = Assert.Single(changes);
        Assert.Equal(debris, only.Position);
        Assert.Equal(Cell.Air, only.After);
    }

    [Fact]
    public void RepairKeepsUnknownBoundarySupportAndMaterialOnlyAir()
    {
        var boundary = new CellPos(Box.X, 0, 0);
        var hint = new CellPos(0, 0, 0);
        var original = Volume((boundary, Cell.Of(12, 1)), (boundary + new CellPos(1, 0, 0), Cell.Of(12, 1)),
            (hint, new Cell(12)));
        Assert.Empty(EditOperations.ClearFragments(original, Selection.Cuboid(Box), CellMask.All));
    }

    [Fact]
    public void RepairHonorsMasksAndSelectionWithoutUsingMaterialOnlyAirAsSupport()
    {
        var original = Volume((default, Cell.Of(12, 1)), (new(1, 0, 0), new Cell(12)),
            (new(2, 0, 0), Cell.Of(13, 1)), (new(-2, 0, 0), Cell.Of(12, 1)));
        var changes = EditOperations.ClearFragments(original, Selection.Cuboid(new(0, -1, -1, 3, 3, 3)), CellMask.Materials([12]));
        Assert.Equal(default, Assert.Single(changes).Position);
        Assert.Equal(Cell.Air, changes[0].After);
    }

    [Fact]
    public void RepairTraversesLongComponentsWithoutAComponentSizeLimit()
    {
        var box = new CellBox(-1, -1, -1, 2052, 3, 3);
        var cells = new Cell[box.Count];
        for (int x = 0; x < 2050; x++) cells[box.Index(new(x, 0, 0))] = Cell.Of(12, 1);
        var original = new CellVolume(box, cells);
        var changes = EditOperations.ClearFragments(original, Selection.Cuboid(box), CellMask.All);
        Assert.Equal(2050, changes.Count);
        Assert.All(changes, c => Assert.Equal(Cell.Air, c.After));
    }

    [Fact]
    public void FragmentComponentsCrossingSlabsGiveTheSamePlanAsTheWholeSelection()
    {
        var original = Volume((new(0, 0, -1), Cell.Of(12, 1)), (default, Cell.Of(12, 1)),
            (new(0, 0, 1), Cell.Of(12, 1)));
        foreach (var run in new Func<List<CellChange>>[]
        {
            () => EditOperations.ClearFragments(original, Selection.Cuboid(Box), CellMask.All),
            () => EditOperations.Smooth(original, Selection.Cuboid(Box), CellMask.All, Ground, .01),
        })
        {
            var serial = run();
            Assert.Equal(3, serial.Count);
            var parts = new List<CellChange>[2];
            Parallel.For(0, 2, i =>
            {
                using var slab = ComputeSlab.Open(i == 0 ? new(-3, -3, -3, 7, 7, 3) : new(-3, -3, 0, 7, 7, 4));
                parts[i] = run();
            });
            Assert.Equal(serial, parts.SelectMany(p => p));
        }
    }

    [Fact]
    public void ZeroStrengthNeverCleansOrChangesAFragment()
    {
        var original = Volume((default, Cell.Of(12, 1)));
        Assert.Empty(EditOperations.Smooth(original, Center, CellMask.All, Ground, 0));
        Assert.Empty(EditOperations.Flatten(original, Center, CellMask.All, Ground, -1, 0));
        foreach (var kind in new[] { BrushKind.Add, BrushKind.Dig, BrushKind.Smooth, BrushKind.Flatten })
        {
            var stroke = new BrushStroke(kind, default, 1, 1);
            Assert.Empty(BrushOperations.Stroke(original, CellMask.All, Ground, stroke, _ => 0));
        }
    }
}
