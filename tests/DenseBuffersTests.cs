using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Ops;
using KilnShaper.Share;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>The arrays kept are the whole process's: these run alone, so no test running at the same time takes one or lets go of
/// them.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class DenseBuffersCollection
{
    public const string Name = "dense buffers";
}

[Collection(DenseBuffersCollection.Name)]
public sealed class DenseBuffersTests
{
    /// <summary>A kernel's changes in two halves, looked at twice. Nobody wants them any more after the first half of the second look.</summary>
    private sealed class DroppedHalfway(List<Core.CellChange> half, List<Core.CellChange> rest, CancellationTokenSource cancel) : IReadOnlyList<List<Core.CellChange>>
    {
        private int looks;
        public int Count => 2;
        public List<Core.CellChange> this[int index] => index == 0 ? half : rest;

        public IEnumerator<List<Core.CellChange>> GetEnumerator()
        {
            yield return half;
            if (++looks == 2) cancel.Cancel();
            yield return rest;
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void A_plan_stopped_halfway_gives_its_array_back()
    {
        const int half = 6_173, cells = 2 * half;
        var box = new CellBox(0, 0, 0, cells, 1, 1);
        List<Core.CellChange> Changes(int from) =>
            [.. Enumerable.Range(from, half).Select(x => new Core.CellChange(new(x, 0, 0), Core.Cell.Air, Core.Cell.Of(5)))];
        var kept = DenseBuffers.Rent(cells);
        DenseBuffers.Return(kept);
        using var cancel = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() =>
            KernelPlan.From(new DroppedHalfway(Changes(0), Changes(half), cancel), box, pooled: true, cancel.Token));
        Assert.Contains(kept, e => e != 0); // it got as far as the first half
        var next = DenseBuffers.Rent(cells);
        Assert.Same(kept, next);
        Assert.DoesNotContain(next.Take(cells), e => e != 0);
        DenseBuffers.Return(next);
        Assert.Throws<InvalidOperationException>(() => KernelPlan.Dense(box, _ => throw new InvalidOperationException(), pooled: true));
        Assert.Same(kept, DenseBuffers.Rent(cells));
    }

    [Fact]
    public void The_arrays_kept_for_the_next_plan_are_let_go_before_the_second_try()
    {
        var kept = Kept();
        int tries = 0;
        Assert.False(BlueprintMemory.Twice(() => ++tries == 1 ? throw new OutOfMemoryException() : kept.IsAlive, default));

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference Kept()
        {
            var array = new ulong[3_000_017];
            DenseBuffers.Return(array);
            return new WeakReference(array);
        }
    }
}
