using KilnShaper.Core;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Core.Selections;
using Xunit;

namespace KilnShaper.Core.Tests.Kernels;

/// <summary>PERF-10: a canceled kernel stops within a layer, and an open <see cref="ComputeCancel"/> changes no result.</summary>
public sealed class ComputeCancelTests
{
    private static CellVolume Ground()
    {
        var box = new CellBox(0, 0, 0, 12, 12, 12);
        var cells = new Cell[box.Count];
        // A stepped floor, so smoothing has something to do.
        for (int i = 0; i < cells.Length; i++) cells[i] = i / 12 % 12 < (i % 12 < 6 ? 4 : 7) ? Cell.Of(5, 255) : Cell.Air;
        return new CellVolume(box, cells);
    }

    /// <summary>Every kernel that passes over a whole area, with a mask it asks for every cell it looks at.</summary>
    public static TheoryData<string> Kernels => new() { "set", "smooth", "raise", "hollow", "overlay" };

    private static List<CellChange> Run(string kernel, CellMask mask)
    {
        var volume = Ground();
        var area = Selection.Cuboid(new CellBox(1, 1, 1, 10, 10, 10));
        return kernel switch
        {
            "set" => EditOperations.Set(volume, area, mask, new SinglePattern(Cell.Of(9))),
            "smooth" => EditOperations.Smooth(volume, area, mask, new SinglePattern(Cell.Of(5))),
            "raise" => EditOperations.RaiseLower(volume, area, mask, new SinglePattern(Cell.Of(5)), 2),
            "hollow" => EditOperations.Hollow(volume, Selection.Ellipsoid(new CellBox(1, 1, 1, 10, 10, 10)), mask, 2),
            _ => EditOperations.Overlay(volume, area, mask, new SinglePattern(Cell.Of(9))),
        };
    }

    [Theory]
    [MemberData(nameof(Kernels))]
    public void A_canceled_kernel_stops_within_a_layer(string kernel)
    {
        int Asked(CancellationTokenSource? cancel, out int last)
        {
            int n = 0, furthest = int.MinValue;
            var mask = new CellMask((_, p, _) =>
            {
                n++;
                furthest = Math.Max(furthest, p.Z);
                if (p.Z == 4) cancel?.Cancel();
                return true;
            });
            if (cancel is null) Run(kernel, mask);
            else
            {
                using var stops = ComputeCancel.Open(cancel.Token);
                Assert.Throws<OperationCanceledException>(() => Run(kernel, mask));
            }
            last = furthest;
            return n;
        }
        int all = Asked(null, out _);
        using var cancel = new CancellationTokenSource();
        int some = Asked(cancel, out int last);
        Assert.True(some < all * 3 / 4, $"{some} of {all} cells");
        // Smoothing follows loose bits of ground through the layers ahead, so it may have asked about any of them.
        if (kernel != "smooth") Assert.Equal(4, last);
    }

    [Theory]
    [MemberData(nameof(Kernels))]
    public void A_kernel_nobody_cancels_gives_the_same_result(string kernel)
    {
        var plain = Run(kernel, CellMask.All);
        using var cancel = new CancellationTokenSource();
        List<CellChange> open;
        using (ComputeCancel.Open(cancel.Token)) open = Run(kernel, CellMask.All);
        Assert.NotEmpty(plain);
        Assert.Equal(plain, open);
        // Closed again: the token no longer stops anything on this thread.
        cancel.Cancel();
        Assert.Equal(plain, Run(kernel, CellMask.All));
    }

    [Fact]
    public void The_one_around_it_counts_again_once_the_inner_one_closes()
    {
        using var outer = new CancellationTokenSource();
        using var first = ComputeCancel.Open(outer.Token);
        using (ComputeCancel.Open(CancellationToken.None))
        {
            outer.Cancel();
            Assert.NotEmpty(Run("set", CellMask.All));
        }
        Assert.Throws<OperationCanceledException>(() => Run("set", CellMask.All));
    }
}
