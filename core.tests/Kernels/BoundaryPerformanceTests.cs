using System.Diagnostics;
using System.Runtime.CompilerServices;
using KilnShaper.Core;
using KilnShaper.Core.Clipboard;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Core.Selections;
using Xunit;

namespace KilnShaper.Core.Tests.Kernels;

public class BoundaryPerformanceTests(ITestOutputHelper output)
{
    [Fact]
    public void FarDisjointBoxesHaveAnEmptyIntersectionWithoutOverflow()
    {
        var a = new CellBox(int.MinValue, 0, 0, 1, 1, 1);
        var b = new CellBox(int.MaxValue - 1, 0, 0, 1, 1, 1);
        Assert.True(a.Intersect(b).IsEmpty);
        Assert.Empty(Selection.Cuboid(a).Cells(b));
    }

    [Fact]
    public void SurfaceAndShellNeighborsBeyondCoordinateRangeAreOutside()
    {
        var box = new CellBox(int.MinValue, 0, 0, 1, 1, 1);
        var v = new CellVolume(box, [Cell.Of(1)]);
        Assert.True(CellMask.Surface.Matches(v, box.Min, v[box.Min]));
        var c = Assert.Single(EditOperations.Outline(v, Selection.Cuboid(box), CellMask.All, new SinglePattern(2)));
        Assert.Equal(Cell.Of(2), c.After);
        Assert.Single(EditOperations.Walls(v, Selection.Cuboid(box), CellMask.All, new SinglePattern(2)));
    }

    [Fact]
    public void ASnapshotOverAnArrayMakesNoCopy()
    {
        var cells = new Cell[100 * 100 * 100];
        cells[^1] = Cell.Of(9);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var v = CellVolume.Over(new(0, 0, 0, 100, 100, 100), cells);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 10_000);
        Assert.Equal(Cell.Of(9), v[new(99, 99, 99)]);
        Assert.Throws<ArgumentException>(() => CellVolume.Over(new(0, 0, 0, 2, 1, 1), new Cell[1]));
    }

    [Fact]
    public void ExhaustedEnumeratorNeverRestarts()
    {
        var e = Selection.Cuboid(new(0, 0, int.MaxValue - 1, 1, 1, 1)).Cells().GetEnumerator();
        Assert.True(e.MoveNext());
        for (int i = 0; i < 8; i++) Assert.False(e.MoveNext());
    }

    [Fact]
    public void NarrowGenerationAllocatesForShapeRatherThanWholeSelection()
    {
        var v = new CellVolume(new(0, 0, 0, 100, 100, 100));
        var shape = Generation.Line(new(10, 10, 10), new(20, 10, 10), 1);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var changes = ShapeOperations.Generate(v, Selection.Cuboid(v.Bounds), CellMask.All, new SinglePattern(7), shape);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(11, changes.Count);
        Assert.True(allocated < 100_000, $"Narrow shape allocated {allocated:N0} bytes.");
    }

    [Fact]
    public void FourMillionCellSetFitsTimeAndSingleOutputAllocationBudget()
    {
        const int count = 4_000_000;
        var v = new CellVolume(new(0, 0, 0, 200, 200, 100));
        var s = Selection.Cuboid(v.Bounds); var pattern = new SinglePattern(7);
        // Warm JIT before measuring allocations/time of the actual large kernel.
        EditOperations.Set(new CellVolume(new(0, 0, 0, 1, 1, 1)), Selection.Cuboid(new(0, 0, 0, 1, 1, 1)), CellMask.All, pattern);
        long before = GC.GetAllocatedBytesForCurrentThread(); var timer = Stopwatch.StartNew();
        var changes = EditOperations.Set(v, s, CellMask.All, pattern);
        timer.Stop(); long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        output.WriteLine($"4 M Set: {timer.Elapsed.TotalMilliseconds:F0} ms, {allocated:N0} bytes; Cell={Unsafe.SizeOf<Cell>()}, CellChange={Unsafe.SizeOf<CellChange>()} bytes.");
        Assert.Equal(count, changes.Count);
        Assert.Equal(new CellPos(0, 0, 0), changes[0].Position);
        Assert.Equal(new CellPos(199, 199, 99), changes[^1].Position);
        Assert.Equal(Cell.Of(7), changes[^1].After);
        Assert.True(v.Cells[0].IsAir);
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(10), $"4 M Set took {timer.Elapsed.TotalSeconds:F2}s.");
        Assert.True(allocated <= (long)count * Unsafe.SizeOf<CellChange>() + 1_000_000, $"Allocated {allocated:N0} bytes.");
    }
}
