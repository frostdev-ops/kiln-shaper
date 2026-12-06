using KilnShaper.Core;
using KilnShaper.Core.Clipboard;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Core.Selections;
using Xunit;

namespace KilnShaper.Core.Tests.Kernels;

/// <summary>Regressions found by the review pass.</summary>
public class ReviewFixTests
{
    private static readonly SinglePattern Dirt = new(1);
    private static CellVolume One(Cell c) => new(new(0, 0, 0, 1, 1, 1), [c]);
    private static BrushStroke At(BrushKind kind, double strength, int? flattenY = null) => new(kind, new(0, 0, 0), 0, strength, FlattenY: flattenY);

    [Fact]
    public void WeakDigBrushAlwaysMakesProgressAndFinishesTheCell()
    {
        var v = One(Cell.Of(1, 4));
        var change = Assert.Single(BrushOperations.Stroke(v, CellMask.All, Dirt, At(BrushKind.Dig, 0.1)));
        Assert.Equal(Cell.Of(1, 3), change.After);
        // The emptied cell keeps its material at fill 0 (its neighbours lie beyond the snapshot, so it may touch ground).
        Assert.Equal(new Cell(1), Assert.Single(BrushOperations.Stroke(One(Cell.Of(1, 1)), CellMask.All, Dirt, At(BrushKind.Dig, 0.1))).After);
    }

    [Fact]
    public void WeakAddAndFlattenBrushesReachSolidFill()
    {
        Assert.Equal(Cell.Of(1, 255), Assert.Single(BrushOperations.Stroke(One(Cell.Of(1, 254)), CellMask.All, Dirt, At(BrushKind.Add, 0.1))).After);
        Assert.Equal(Cell.Of(1, 253), Assert.Single(BrushOperations.Stroke(One(Cell.Of(1, 252)), CellMask.All, Dirt, At(BrushKind.Flatten, 0.1, flattenY: 0))).After);
        var cell = Cell.Of(1, 200);
        for (int i = 0; i < 100 && cell.Fill < 255; i++) cell = BrushOperations.Stroke(One(cell), CellMask.All, Dirt, At(BrushKind.Flatten, 0.05, flattenY: 0)).Single().After;
        Assert.Equal(Cell.Of(1, 255), cell);
        Assert.Equal(new Cell(1), Assert.Single(BrushOperations.Stroke(One(Cell.Of(1, 1)), CellMask.All, Dirt, At(BrushKind.Flatten, 0.1, flattenY: -1))).After);
    }

    [Fact]
    public void PaintBrushSkipsCellsOfTheOtherClassInsteadOfFailingTheStroke()
    {
        var v = new CellVolume(new(0, 0, 0, 2, 1, 1), [Cell.Of(1), Cell.Of(143, 7)]);
        var paint = new BrushStroke(BrushKind.Paint, new(0, 0, 0), 1);
        var change = Assert.Single(BrushOperations.Stroke(v, CellMask.All, new SinglePattern(9), paint));
        Assert.Equal(new CellPos(0, 0, 0), change.Position);
        var blocks = Assert.Single(BrushOperations.Stroke(v, CellMask.All, new SinglePattern(150), paint));
        Assert.Equal(Cell.Of(150, 7), blocks.After);
    }

    [Fact]
    public void HollowAndCutLeaveAlreadyEmptyCellsAlone()
    {
        // Stale surface material on air (fill 0, material set) is how the game stores air next to terrain.
        var staleAir = new Cell(5);
        var box = new CellBox(0, 0, 0, 3, 3, 3);
        var cells = Enumerable.Repeat(Cell.Of(1), 27).ToArray();
        cells[box.Index(1, 1, 1)] = staleAir;
        var v = new CellVolume(box, cells);
        Assert.Empty(EditOperations.Hollow(v, Selection.Cuboid(box), CellMask.All, 1));

        var line = new CellVolume(new(0, 0, 0, 4, 1, 1), [Cell.Of(1), staleAir, Cell.Air, Cell.Air]);
        var cut = ClipboardOperations.Cut(line, Selection.Cuboid(new(0, 0, 0, 2, 1, 1)));
        Assert.Equal(new CellPos(0, 0, 0), Assert.Single(cut.Edit.Cells).Position);
        var move = ClipboardOperations.Move(line, Selection.Cuboid(new(0, 0, 0, 2, 1, 1)), new(2, 0, 0), includeAir: false);
        Assert.DoesNotContain(move.Cells, c => c.Position == new CellPos(1, 0, 0));
    }

    [Fact]
    public void SparseOperationsOnABigBoxDoNotReserveAChangePerCell()
    {
        var box = new CellBox(0, 0, 0, 128, 128, 128);
        var v = new CellVolume(box);
        var mask = CellMask.Materials([42]);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var changes = EditOperations.Replace(v, Selection.Cuboid(box), mask, Dirt);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Empty(changes);
        Assert.True(allocated < 1_000_000, $"Replace with no matches allocated {allocated:N0} bytes");
    }

    [Theory]
    [InlineData(SelectionKind.Ellipsoid, 2)]
    [InlineData(SelectionKind.Ellipsoid, 3)]
    [InlineData(SelectionKind.Cylinder, 2)]
    [InlineData(SelectionKind.Cylinder, 3)]
    public void HollowShellMatchesTheManhattanErosionDefinition(SelectionKind kind, int thickness)
    {
        for (int sx = 5; sx <= 15; sx += 2)
        for (int sz = 6; sz <= 16; sz += 5)
        {
            var box = new CellBox(-3, -4, -5, sx, 9, sz);
            var sel = kind == SelectionKind.Ellipsoid ? Selection.Ellipsoid(box) : Selection.Cylinder(box);
            var v = new CellVolume(box, Enumerable.Repeat(Cell.Of(1), (int)box.Count).ToArray());
            var cleared = EditOperations.Hollow(v, sel, CellMask.All, thickness).Select(c => c.Position).ToHashSet();
            foreach (var p in sel.Cells())
            {
                bool shell = false;
                for (int dz = -thickness; dz <= thickness && !shell; dz++)
                for (int dy = -thickness; dy <= thickness && !shell; dy++)
                for (int dx = -thickness; dx <= thickness && !shell; dx++)
                    if (Math.Abs(dx) + Math.Abs(dy) + Math.Abs(dz) <= thickness && !sel.Contains(new(p.X + dx, p.Y + dy, p.Z + dz))) shell = true;
                Assert.True(shell != cleared.Contains(p), $"{kind} {sx}x9x{sz} t={thickness} at {p}: shell={shell}");
            }
        }
    }

    [Fact]
    public void QuarterTurnMatchesKilnSchematicRotation()
    {
        // Kiln Schematic.Rotated(1): cell (x, y, z) -> (z, y, sx - 1 - x); prop (px, py, pz) -> (pz, py, sx - px); yaw +90.
        var cells = new Cell[2 * 1 * 3];
        var src = new CellBox(0, 0, 0, 2, 1, 3);
        cells[src.Index(1, 0, 2)] = Cell.Of(9);
        var prop = new PropRecord(Guid.Empty, new(0.25f, 0, 2.5f), Yaw: 0.1);
        var turned = new CellClipboard(2, 1, 3, cells, [prop]).Rotate(90);
        Assert.Equal(new CellBox(0, 0, 0, 3, 1, 2), turned.Bounds);
        Assert.Equal(Cell.Of(9), turned.Cells[turned.Bounds.Index(2, 0, 0)]);
        Assert.Equal(new System.Numerics.Vector3(2.5f, 0, 1.75f), turned.Props[0].Position);
        Assert.Equal(0.1 + Math.PI / 2, turned.Props[0].Yaw, 12);
    }
}
