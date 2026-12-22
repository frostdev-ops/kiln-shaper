using KilnShaper.Core;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Core.Selections;
using Xunit;

namespace KilnShaper.Core.Tests.Kernels;

/// <summary>perf-mod: a kernel split into z slabs (one per thread) gives, slab outputs joined in z order, exactly the
/// serial output; each slab sees one per-cell pass.</summary>
public class ComputeSlabTests
{
    private static readonly CellBox Box = new(-10, -8, -10, 21, 17, 21);

    private static CellVolume Ground(int seed)
    {
        var rng = new Random(seed);
        var cells = new Cell[Box.Count];
        int i = 0;
        for (int z = Box.Z; z < Box.Z + Box.SizeZ; z++)
        for (int y = Box.Y; y < Box.Y + Box.SizeY; y++)
        for (int x = Box.X; x < Box.X + Box.SizeX; x++, i++)
        {
            int surface = (int)Math.Round(2 * Math.Sin(x * 0.7) + 2 * Math.Cos(z * 0.5));
            int roll = rng.Next(100);
            cells[i] = y < surface - 1 ? Cell.Of((byte)(1 + roll % 3), 255)
                : y <= surface ? (roll < 70 ? Cell.Of((byte)(1 + roll % 3), (byte)rng.Next(1, 256)) : Cell.Air)
                : roll < 6 ? new Cell((ushort)(200 + roll % 2), true)
                : roll < 10 ? Cell.Of((byte)(130 + roll % 3), (byte)rng.Next(1, 256))
                : Cell.Air;
        }
        return new CellVolume(Box, cells);
    }

    private static readonly ICellPattern Mixed = new WeightedPattern([new WeightedCell(Cell.Of(2), 1), new WeightedCell(Cell.Of(131), 1)], 3);

    public static TheoryData<string> Kernels() => ["set", "walls", "hollow", "excavate", "smooth", "flatten", "raise", "dig", "add soft", "smooth soft", "paint sphere"];

    private static List<CellChange> Run(string kernel, CellVolume v)
    {
        var cuboid = Selection.Cuboid(new CellBox(-7, -5, -7, 15, 11, 15));
        var mask = CellMask.All;
        var stroke = new BrushStroke(BrushKind.Dig, new CellPos(0, 1, 0), 6.5, 0.6, Seed: 42);
        Func<CellPos, double> soft = p => Math.Clamp(1 - Math.Sqrt((double)p.X * p.X + (p.Y - 1.0) * (p.Y - 1.0) + (double)p.Z * p.Z) / 6.5, 0, 1) * 0.6;
        return kernel switch
        {
            "set" => EditOperations.Set(v, cuboid, mask, Mixed),
            "walls" => EditOperations.Walls(v, cuboid, mask, Mixed),
            "hollow" => EditOperations.Hollow(v, cuboid, mask, 2),
            "excavate" => EditOperations.Excavate(v, cuboid, mask),
            "smooth" => EditOperations.Smooth(v, cuboid, mask, new SinglePattern(Cell.Of(3, 200)), 0.7),
            "flatten" => EditOperations.Flatten(v, cuboid, mask, new SinglePattern(Cell.Of(3, 200)), 0, 0.8),
            "raise" => EditOperations.RaiseLower(v, cuboid, mask, new SinglePattern(Cell.Of(3, 255)), 2),
            "dig" => BrushOperations.Stroke(v, mask, new SinglePattern(Cell.Air), stroke),
            "add soft" => BrushOperations.Stroke(v, mask, new SinglePattern(Cell.Of(3, 200)), stroke with { Kind = BrushKind.Add }, soft),
            "smooth soft" => BrushOperations.Stroke(v, mask, new SinglePattern(Cell.Of(3, 200)), stroke with { Kind = BrushKind.Smooth }, soft),
            "paint sphere" => EditOperations.Set(v, Selection.Sphere(new CellPos(1, 0, -1), 7.5), CellMask.Materials([1, 2]), Mixed),
            _ => throw new ArgumentOutOfRangeException(nameof(kernel)),
        };
    }

    [Theory]
    [MemberData(nameof(Kernels))]
    public void Slabs_joined_in_z_order_give_the_serial_changes(string kernel)
    {
        var v = Ground(7);
        var serial = Run(kernel, v);
        Assert.NotEmpty(serial);
        foreach (int slabs in new[] { 2, 3 })
        {
            var parts = new List<CellChange>[slabs];
            var calls = new int[slabs];
            Parallel.For(0, slabs, s =>
            {
                int z0 = Box.Z + Box.SizeZ * s / slabs, z1 = Box.Z + Box.SizeZ * (s + 1) / slabs;
                using var slab = ComputeSlab.Open(new CellBox(Box.X, Box.Y, z0, Box.SizeX, Box.SizeY, z1 - z0));
                parts[s] = Run(kernel, v);
                calls[s] = slab.Calls;
            });
            Assert.All(calls, c => Assert.Equal(1, c));
            Assert.Equal(serial, parts.SelectMany(p => p).ToList());
        }
    }

    [Fact]
    public void A_slab_narrows_only_its_own_thread_and_closing_it_gives_back_the_outer_one()
    {
        var v = Ground(8);
        var whole = Run("set", v);
        var outer = ComputeSlab.Open(new CellBox(Box.X, Box.Y, Box.Z, Box.SizeX, Box.SizeY, 10));
        var inner = ComputeSlab.Open(new CellBox(Box.X, Box.Y, Box.Z, Box.SizeX, Box.SizeY, 5));
        Assert.All(Run("set", v), c => Assert.True(c.Position.Z < Box.Z + 5));
        List<CellChange>? other = null;
        var thread = new Thread(() => other = Run("set", v));
        thread.Start();
        thread.Join();
        Assert.Equal(whole, other);
        inner.Dispose();
        inner.Dispose();
        Assert.Contains(Run("set", v), c => c.Position.Z >= Box.Z + 5);
        Assert.All(Run("set", v), c => Assert.True(c.Position.Z < Box.Z + 10));
        Assert.Equal((1, 2), (inner.Calls, outer.Calls));
        outer.Dispose();
        Assert.Equal(whole, Run("set", v));
    }

    [Theory]
    [MemberData(nameof(Kernels))]
    public void A_small_kernel_in_runs_gives_the_same_changes(string kernel)
    {
        var v = Ground(7);
        using var slab = ComputeSlab.Open(Box, inRuns: true);
        var returned = Run(kernel, v);
        Assert.Equal(1, slab.Calls);
        Assert.Same(returned, Assert.Single(slab.Joined(returned)!));
        slab.Dispose();
        Assert.Equal(Run(kernel, v), returned);
    }

    // 3 runs and a bit: every cell changes.
    private static readonly CellBox Big = new(-5, 0, 3, 100, 90, 92);

    private static readonly CellVolume Air = new(Big);

    private static List<CellChange> Fill(CellMask mask) => EditOperations.Set(Air, Selection.Cuboid(Big), mask, new SinglePattern(Cell.Of(131)));

    public static TheoryData<bool> Masked() => [false, true];

    [Theory]
    [MemberData(nameof(Masked))]
    public void A_big_fill_in_runs_never_needs_one_big_list(bool masked)
    {
        var mask = masked ? CellMask.Air : CellMask.All;
        var whole = Fill(mask);
        Assert.Equal(Big.Count, whole.Count);
        using var slab = ComputeSlab.Open(Big, inRuns: true);
        var runs = slab.Joined(Fill(mask));
        Assert.NotNull(runs);
        Assert.Equal(4, runs.Count);
        Assert.All(runs, r => Assert.InRange(r.Capacity, 1, ComputeSlab.RunCells));
        Assert.Equal(whole, runs.SelectMany(r => r));
    }

    [Fact]
    public void A_kernel_that_makes_something_else_of_its_runs_is_told_apart()
    {
        using (var slab = ComputeSlab.Open(Big, inRuns: true)) Assert.Null(slab.Joined([.. Fill(CellMask.All)]));
        using (var slab = ComputeSlab.Open(Big, inRuns: true))
        {
            Fill(CellMask.All);
            Assert.Null(slab.Joined(Fill(CellMask.All)));
        }
    }
}
