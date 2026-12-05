using Kiln;
using KilnShaper.WaterOps;
using Xunit;

namespace KilnShaper.Tests;

public sealed class FillSlabTests
{
    [Fact]
    public void Bottom_up_slabs_cover_each_span_cell_once_without_filling_gaps()
    {
        CellBox[] spans = [new(-2, -6, 0, 2, 13, 1), new(1, -2, 0, 1, 3, 1), new(1, 5, 0, 1, 7, 1), new(3, 12, 1, 4, 1, 1)];
        var plan = DrainPlan.Of(spans, .5, true, 2, bottomUp: true);
        Assert.Equal(plan.Slabs.OrderBy(s => s.Lo), plan.Slabs);
        var steps = plan.Steps().ToArray();
        Assert.Equal(plan.Work(), steps.Sum(s => (long)s.Box.SizeX * s.Box.SizeZ));
        var expected = spans.SelectMany(Cells).OrderBy(p => (p.Z, p.Y, p.X));
        Assert.Equal(expected, steps.SelectMany(s => Cells(s.Box)).OrderBy(p => (p.Z, p.Y, p.X)));
        Assert.All(steps, s => Assert.True(s.Box.SizeX <= plan.Pace));
        int used = 0;
        foreach (var (box, tickAfter) in steps)
        {
            used += box.SizeX;
            Assert.True(used <= plan.Pace);
            if (tickAfter) { Assert.Equal(plan.Pace, used); used = 0; }
        }
    }

    [Fact]
    public void A_large_pour_lists_only_the_current_slabs_calls()
    {
        var spans = Enumerable.Range(0, 20_000).Select(i => new CellBox(i % 200, 0, i / 200, 1, 10_000, 1)).ToArray();
        var plan = DrainPlan.Of(spans, 4, true, 16, bottomUp: true);
        Assert.Equal(200_000_000L, plan.Work());
        Assert.Equal([new CellBox(0, 0, 0, 1, 1, 1), new CellBox(1, 0, 0, 1, 1, 1)], plan.Steps().Take(2).Select(s => s.Box));
    }

    private static IEnumerable<CellPos> Cells(CellBox b)
    {
        for (int z = b.Z; z < b.Z + b.SizeZ; z++)
        for (int y = b.Y; y < b.Y + b.SizeY; y++)
        for (int x = b.X; x < b.X + b.SizeX; x++) yield return new(x, y, z);
    }
}
