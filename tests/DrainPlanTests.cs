using Kiln;
using KilnShaper.WaterOps;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>drain-order: the slabs a drain works through, top down, and the pace that keeps a tick's cost as it was.</summary>
public sealed class DrainPlanTests
{
    [Theory]
    [InlineData(0.5, 8)]
    [InlineData(1.0, 4)]
    [InlineData(4.0, 1)]
    [InlineData(10.0, 1)]
    [InlineData(0.0, 8)] // an unknown grid: the game's 0.5 m cells
    public void A_slab_is_four_metres_of_cells(double cellSize, int cells) => Assert.Equal(cells, DrainPlan.SlabCells(cellSize));

    [Fact]
    public void Slabs_run_from_the_top_down_and_the_last_one_takes_the_rest()
    {
        Assert.Equal([(16, 24), (8, 16), (0, 8)], DrainPlan.SlabsOf(0, 24, 8));
        Assert.Equal([(-1, 7), (-6, -1)], DrainPlan.SlabsOf(-6, 7, 8));
        Assert.Equal([(0, 5)], DrainPlan.SlabsOf(0, 5, 8));
        Assert.Empty(DrainPlan.SlabsOf(3, 3, 8));
    }

    [Fact]
    public void A_cut_keeps_each_span_s_cells_inside_the_slab_and_only_the_columns_that_take_part()
    {
        CellBox[] spans = [new(0, 0, 0, 6, 20, 1), new(9, 12, 0, 1, 3, 1), new(9, 2, 0, 1, 4, 1)];
        var cut = DrainPlan.Cut(spans, 8, 16, (x, _) => x is not (2 or 3));
        Assert.Equal([new CellBox(0, 8, 0, 2, 8, 1), new CellBox(4, 8, 0, 2, 8, 1), new CellBox(9, 12, 0, 1, 3, 1)], cut);
    }

    [Fact]
    public void A_cut_handles_cells_below_zero() =>
        Assert.Equal([new CellBox(-5, -1, -3, 2, 8, 1), new CellBox(-2, -1, -3, 3, 8, 1)],
            DrainPlan.Cut([new(-5, -6, -3, 6, 13, 1)], -1, 7, (x, _) => x != -3));

    [Fact]
    public void Below_four_metres_a_thinner_column_saves_only_its_cells()
    {
        // Kiln checks protected zones every 4 m of height, so 1 to 8 cells (0.5 m) cost the same zone points
        Assert.Equal(7 * DrainPlan.CellCost, DrainPlan.CallCost(8, 0.5, true) - DrainPlan.CallCost(1, 0.5, true), 6);
        Assert.True(DrainPlan.CallCost(9, 0.5, true) - DrainPlan.CallCost(8, 0.5, true) > DrainPlan.CellCost);
        Assert.Equal(DrainPlan.FixedCost + 8 * DrainPlan.CellCost, DrainPlan.CallCost(8, 0.5, false), 6);
    }

    [Fact]
    public void The_pace_keeps_a_tick_s_work_and_a_one_slab_area_keeps_the_tier_s_pace()
    {
        CellBox[] tall = [new(0, 0, 0, 4, 64, 1)];
        var plan = DrainPlan.Of(tall, 0.5, true, 16);
        Assert.Equal(8, plan.Slabs.Count);
        Assert.Equal((int)(16 * DrainPlan.CallCost(64, 0.5, true) / DrainPlan.CallCost(8, 0.5, true)), plan.Pace);
        Assert.Equal(16 * DrainPlan.CallCost(64, 0.5, true), plan.TickBudget, 6);
        Assert.Equal(4, plan.Columns);
        var low = DrainPlan.Of([new(0, 0, 0, 4, 8, 1)], 0.5, true, 16);
        Assert.Single(low.Slabs);
        Assert.Equal(16, low.Pace);
    }

    [Fact]
    public async Task The_search_stops_at_the_first_wet_slab_and_waits_a_tick_when_a_tick_s_reading_is_spent()
    {
        CellBox[] spans = [new(0, 0, 0, 12, 24, 1)];
        var plan = DrainPlan.Of(spans, 0.5, true, 1);
        int ticks = 0;
        var reads = new List<CellBox>();
        bool done = await plan.Scan(b => { reads.Add(b); return b.X == 11 ? false : b.Y < 8; }, () => { ticks++; return Task.CompletedTask; },
            CancellationToken.None);
        Assert.True(done);
        Assert.True(plan.AnyWater);
        Assert.Equal(36, reads.Count); // columns 0 to 10: three slabs down to the wet one; column 11 dry all the way
        Assert.True(ticks >= 2);       // the tier's pace of 1 reads about one full column's worth a tick
        Assert.Equal([new CellBox(0, 0, 0, 11, 8, 1)], plan.Calls(2));
        Assert.Empty(plan.Calls(0));
        Assert.Empty(plan.Calls(1));
    }

    [Fact]
    public async Task A_read_refused_for_the_tick_s_read_budget_is_asked_again_next_tick_so_the_air_is_still_skipped()
    {
        // drain-order review: Kiln's Water.Column answers nothing once the step's strict read budget is spent; counting that as
        // water made every later column of the tick clear its slabs of air.
        var plan = DrainPlan.Of([new(0, 0, 0, 6, 24, 1)], 0.5, true, 64);
        int left = 4, ticks = 0;
        bool done = await plan.Scan(b => left-- > 0 ? b.Y < 8 : null, () => { ticks++; left = 4; return Task.CompletedTask; },
            CancellationToken.None);
        Assert.True(done);
        Assert.Empty(plan.Calls(0));
        Assert.Empty(plan.Calls(1));
        Assert.Equal([new CellBox(0, 0, 0, 6, 8, 1)], plan.Calls(2));
        Assert.True(ticks >= 4, $"{ticks} ticks");
    }

    [Fact]
    public async Task A_read_that_still_fails_a_tick_later_counts_as_water_and_so_do_the_rest_without_more_waits()
    {
        var plan = DrainPlan.Of([new(0, 0, 0, 12, 24, 1)], 0.5, true, 64);
        int reads = 0, ticks = 0;
        Assert.True(await plan.Scan(_ => { reads++; return null; }, () => { ticks++; return Task.CompletedTask; }, CancellationToken.None));
        Assert.Equal(13, reads); // the first column twice, then one read each
        Assert.Equal(1, ticks);
        Assert.Equal([new CellBox(0, 16, 0, 12, 8, 1)], plan.Calls(0));
    }

    [Fact]
    public void The_steps_fill_each_tick_to_the_pace_and_cut_a_row_where_the_tick_ends()
    {
        // review fix: Kiln counts its columns per step afresh in every call, so the drain cuts the calls to the tick itself
        var plan = DrainPlan.Of([new(0, 0, 0, 10, 16, 1), new(0, 0, 1, 10, 16, 1)], 0.5, false, 4);
        Assert.Equal(7, plan.Pace); // 4 × (6 + 64) / (6 + 32)
        Assert.Equal(
        [
            (new CellBox(0, 8, 0, 7, 8, 1), true), (new CellBox(7, 8, 0, 3, 8, 1), false),
            (new CellBox(0, 8, 1, 4, 8, 1), true), (new CellBox(4, 8, 1, 6, 8, 1), false),
            (new CellBox(0, 0, 0, 1, 8, 1), true), (new CellBox(1, 0, 0, 7, 8, 1), true), (new CellBox(8, 0, 0, 2, 8, 1), false),
            (new CellBox(0, 0, 1, 5, 8, 1), true), (new CellBox(5, 0, 1, 5, 8, 1), false),
        ], plan.Steps());
        Assert.Equal(40, plan.Work());
    }

    [Fact]
    public async Task The_work_is_every_slab_column_the_steps_clear_with_uneven_spans_gaps_and_skipped_air()
    {
        CellBox[] spans =
        [
            new(0, 0, 0, 1, 30, 1), new(1, 3, 0, 1, 9, 1), new(1, 17, 0, 1, 13, 1), // a column with a gap
            new(2, 25, 0, 1, 5, 1), new(3, 0, 0, 1, 1, 1), new(0, 5, 1, 4, 20, 1), new(-3, -4, 1, 2, 7, 1),
        ];
        var plan = DrainPlan.Of(spans, 0.5, true, 2);
        Assert.True(await plan.Scan(b => b.X == 3 ? false : b.Y < 12 + b.X, () => Task.CompletedTask, CancellationToken.None));
        long cut = Enumerable.Range(0, plan.Slabs.Count).Sum(i => plan.Calls(i).Sum(b => (long)b.SizeX * b.SizeZ));
        Assert.Equal(cut, plan.Work());
        Assert.Equal(cut, plan.Steps().Sum(s => (long)s.Box.SizeX * s.Box.SizeZ));
        Assert.All(plan.Steps(), s => Assert.True(s.Box.SizeX <= plan.Pace));
    }

    [Fact]
    public void A_huge_area_is_cut_one_slab_at_a_time()
    {
        // 20,000 one-column spans 10,000 cells tall at 4 m cells: 200 million slab columns, never all cut at once
        var spans = Enumerable.Range(0, 20_000).Select(i => new CellBox(i % 200, 0, i / 200, 1, 10_000, 1)).ToArray();
        var plan = DrainPlan.Of(spans, 4.0, true, 16);
        Assert.Equal(10_000, plan.Slabs.Count);
        Assert.Equal(200_000_000L, plan.Work());
        Assert.Equal([new CellBox(0, 9_999, 0, 1, 1, 1), new CellBox(1, 9_999, 0, 1, 1, 1)], plan.Steps().Take(2).Select(s => s.Box));
    }

    [Fact]
    public async Task A_cancel_during_the_search_stops_it()
    {
        var plan = DrainPlan.Of([new(0, 0, 0, 3, 24, 1)], 0.5, true, 16);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.False(await plan.Scan(_ => true, () => Task.CompletedTask, cancel.Token));
    }
}
