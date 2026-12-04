using System.Numerics;
using KilnShaper.Core;
using KilnShaper.Core.Clipboard;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Selections;
using Xunit;

namespace KilnShaper.Core.Tests.Kernels;

public class ClipboardTests
{
    private static readonly Guid Template = Guid.Parse("00000000-0000-0000-0000-000000000007");
    private static void Near(double expected, double actual) => Assert.InRange(Math.Abs(expected - actual), 0, 1e-6);
    private static CellClipboard Sample() => new(2, 1, 3, Enumerable.Range(1, 6).Select(i => Cell.Of((byte)i)).ToArray(), [new(Template, new(0.25f, 0.5f, 1.5f), 0.3, 0.1, 0.2, true, SourceId: 42)]);

    [Fact]
    public void NonSquareQuarterTurnUsesCellCentersAndContinuousPropCorners()
    {
        var c = Sample().Rotate(90);
        Assert.Equal(new CellBox(0, 0, 0, 3, 1, 2), c.Bounds);
        Assert.Equal(new byte[] { 2, 4, 6, 1, 3, 5 }, c.Cells.ToArray().Select(v => v.Material));
        var p = Assert.Single(c.Props.ToArray());
        Assert.Equal(new Vector3(1.5f, 0.5f, 1.75f), p.Position);
        Near(0.3 + Math.PI / 2, p.Yaw);
        Near(0.1, p.Pitch); Near(0.2, p.Roll);
    }

    [Fact]
    public void FourQuarterTurnsAndDirectHalfTurnsRoundTrip()
    {
        var a = Sample(); var b = a.Rotate(90).Rotate(90).Rotate(90).Rotate(90);
        Assert.Equal(a.Bounds, b.Bounds); Assert.Equal(a.Cells.ToArray(), b.Cells.ToArray());
        Assert.Equal(a.Props[0].Position, b.Props[0].Position);
        Near(a.Props[0].Yaw, b.Props[0].Yaw);
        Assert.Equal(a.Rotate(180).Cells.ToArray(), a.Rotate(90).Rotate(90).Cells.ToArray());
        Assert.Equal(a.Rotate(270).Cells.ToArray(), a.Rotate(-90).Cells.ToArray());
        Assert.Throws<ArgumentOutOfRangeException>(() => a.Rotate(45));
    }

    [Theory]
    [InlineData(MirrorAxis.EastWest)]
    [InlineData(MirrorAxis.NorthSouth)]
    [InlineData(MirrorAxis.UpDown)]
    public void EveryMirrorIsAnInvolutionAndReportsAsymmetricProps(MirrorAxis axis)
    {
        var a = Sample(); var mirror = a.Mirror(axis); var b = mirror.Mirror(axis);
        Assert.True(mirror.HasMirroredAsymmetricProps);
        Assert.False(b.HasMirroredAsymmetricProps);
        Assert.Equal(a.Cells.ToArray(), b.Cells.ToArray());
        Assert.Equal(a.Props[0].Position, b.Props[0].Position);
        Near(a.Props[0].Yaw, b.Props[0].Yaw); Near(a.Props[0].Pitch, b.Props[0].Pitch); Near(a.Props[0].Roll, b.Props[0].Roll);
        if (axis == MirrorAxis.EastWest) { Near(1.75, mirror.Props[0].Position.X); Near(-0.3, mirror.Props[0].Yaw); }
        if (axis == MirrorAxis.NorthSouth) Near(Math.PI - 0.3, mirror.Props[0].Yaw);
    }

    [Fact]
    public void CopyAndCutIncludeOnlySelectedCellsAndProps()
    {
        var v = new CellVolume(new(10, 0, 20, 3, 1, 3), Enumerable.Repeat(Cell.Of(7), 9).ToArray());
        var s = Selection.Cylinder(v.Bounds);
        PropRecord[] props = [new(Template, new(11.5f, 0.2f, 21.5f), SourceId: 9), new(Template, new(10.1f, 0.2f, 20.1f))];
        var cut = ClipboardOperations.Cut(v, s, props);
        Assert.Equal(5, cut.Edit.Cells.Count);
        Assert.Equal(5, cut.Clipboard.Included.ToArray().Count(b => b));
        var p = Assert.Single(cut.Clipboard.Props.ToArray());
        Assert.Equal(new Vector3(1.5f, 0.2f, 1.5f), p.Position);
        Assert.Single(cut.Edit.PropsToRemove);
        Assert.Equal(new Vector3(11.5f, 0.2f, 21.5f), cut.Edit.PropsToRemove[0].Position);
        Assert.Equal(7, v[new(11, 0, 21)].Material);
        Assert.Equal(5, cut.Clipboard.Rotate(90).Included.ToArray().Count(b => b));
    }

    [Fact]
    public void PasteModesHandleAirPaintZeroBuildingsMasksAndProps()
    {
        var v = new CellVolume(new(0, 0, 0, 3, 1, 1), [Cell.Of(143, 0), Cell.Of(1), Cell.Air]);
        var c = new CellClipboard(3, 1, 1, [Cell.Of(7), Cell.Air, Cell.Of(7)], [new(Template, new(2.5f, 0.5f, 0.5f), SourceId: 42)]);
        var merge = ClipboardOperations.Paste(v, c, default, PasteMode.Merge, includeAir: true);
        OperationTests.Exact(merge.Cells, new CellPos(2, 0, 0));
        Assert.Equal((ulong)0, Assert.Single(merge.PropsToPlace).SourceId);
        OperationTests.Exact(ClipboardOperations.Paste(v, c, default).Cells, new CellPos(0, 0, 0), new(2, 0, 0));
        OperationTests.Exact(ClipboardOperations.Paste(v, c, default, includeAir: true).Cells, new CellPos(0, 0, 0), new(1, 0, 0), new(2, 0, 0));
        OperationTests.Exact(ClipboardOperations.Paste(v, c, default, mask: CellMask.Air, includeProps: false).Cells, new CellPos(2, 0, 0));
        Assert.Empty(ClipboardOperations.Paste(v, c, default, includeProps: false).PropsToPlace);
        Assert.Throws<ArgumentException>(() => ClipboardOperations.Paste(v, c, new(1, 0, 0)));
    }

    [Fact]
    public void StackRepeatsWithoutDuplicatedTargetsAndMovesOverlappingRegions()
    {
        var v = new CellVolume(new(0, 0, 0, 4, 1, 1), [Cell.Of(1), Cell.Of(2), Cell.Air, Cell.Air]);
        var single = Selection.Cuboid(new(0, 0, 0, 1, 1, 1));
        var stack = ClipboardOperations.Stack(v, single, Face.East, 3);
        OperationTests.Exact(stack.Cells, new CellPos(1, 0, 0), new(2, 0, 0), new(3, 0, 0));
        Assert.All(stack.Cells, c => Assert.Equal(Cell.Of(1), c.After));
        var moved = ClipboardOperations.Move(v, Selection.Cuboid(new(0, 0, 0, 2, 1, 1)), new(1, 0, 0));
        Assert.Equal(new[] { Cell.Air, Cell.Of(1), Cell.Of(2), Cell.Air }, v.Apply(moved.Cells).Cells.ToArray());
        Assert.Equal(3, moved.Cells.Select(c => c.Position).Distinct().Count());
        Assert.Empty(ClipboardOperations.Move(v, single, default).Cells);
        Assert.Throws<ArgumentException>(() => ClipboardOperations.Move(v, single, new(-1, 0, 0)));
    }

    [Fact]
    public void StackedAndMovedPropsUseWorldPositionsAndPreserveRemovalIdentity()
    {
        var v = new CellVolume(new(0, 0, 0, 4, 1, 1), [Cell.Of(1), Cell.Air, Cell.Air, Cell.Air]);
        var s = Selection.Cuboid(new(0, 0, 0, 1, 1, 1));
        PropRecord[] props = [new(Template, new(0.5f, 0.5f, 0.5f), SourceId: 19)];
        var stack = ClipboardOperations.Stack(v, s, new CellPos(1, 0, 0), 2, props);
        Assert.Equal(new[] { new Vector3(1.5f, 0.5f, 0.5f), new(2.5f, 0.5f, 0.5f) }, stack.PropsToPlace.Select(p => p.Position));
        var move = ClipboardOperations.Move(v, s, new(1, 0, 0), props);
        Assert.Equal((ulong)19, Assert.Single(move.PropsToRemove).SourceId);
        Assert.Equal(new Vector3(1.5f, 0.5f, 0.5f), Assert.Single(move.PropsToPlace).Position);
    }
}
