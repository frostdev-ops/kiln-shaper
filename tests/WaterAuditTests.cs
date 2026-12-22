using System.Diagnostics;
using Kiln;
using KilnShaper.CommandLine;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using KilnShaper.WaterOps;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Water areas are listed off the tick and right below y=0, can't be asked for past the world's edge, read no more
/// than a group's size limit allows, and a wrong material is said in the player's language.</summary>
public sealed class WaterAuditTests
{
    private static readonly EntityId Root = new(5);
    private readonly FakeWorld world = new() { ApplyEdits = true, DirectCells = true, OccupancyFromVoxel = true };
    private readonly FakeLocator locator = new();
    private readonly FakeWater water = new() { Wet = _ => true };
    private readonly ShaperServerSettings settings = new();
    private readonly ShaperServices services;
    private readonly RequestPipeline pipe;
    private uint nextId = 1;

    public WaterAuditTests()
    {
        var registry = new OperationRegistry();
        services = new ShaperServices(world, new FakeGuard(), locator, () => settings, registry) { Water = water };
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        KilnShaper.Adapters.CoreSelection.Register();
        var perms = new FakePermissions().Grant(Root, ShaperNodes.Admin);
        pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies(), null, async () => { world.Tick++; await Task.Yield(); });
        locator.Positions[Root.Value] = new WorldPosition(0.25, 0, 0.25);
    }

    private Task<OperationOutcome> Run(string op, params string[] words)
    {
        var p = ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
        return pipe.Submit(new ShaperCaller(Root, "root", 0, true), new ShaperRequest(nextId++, p.Op, null, p.Args, p.Flags, 7));
    }

    private static ISelection Ball(int x, int y, int z, int size) =>
        SelectionFactory.TryCreate(new SelectionWire(SelectionShape.Ellipsoid, new CellBox(x, y, z, size, size, size), 1, []), out _)!;

    [Fact]
    public void A_round_area_across_height_zero_is_one_run_of_cells_a_column()
    {
        var ball = Ball(0, -10, 0, 21);
        var spans = WaterSpans.OfSelection(ball);
        Assert.Equal(ball.CellCount, spans.Sum(s => s.Count));
        Assert.Equal(spans.Count, spans.Select(s => (s.X, s.Z)).Distinct().Count());
        Assert.Equal(new CellBox(10, -10, 10, 1, 21, 1), spans.Single(s => s is { X: 10, Z: 10 }));
        Assert.Equal(spans.Count, WaterSpans.Columns(spans));
    }

    [Theory]
    [InlineData("water.set")]
    [InlineData("drain")]
    [InlineData("water.fill")]
    public async Task A_water_area_is_worked_out_off_the_tick(string op)
    {
        // PERF-13: a pit two deep, and a round area for the other two.
        for (int x = -10; x <= 10; x++)
        for (int z = -10; z <= 10; z++)
        for (int y = -9; y < 0; y++)
            if (!(x is >= 2 and <= 3 && z is >= 0 and <= 1 && y >= -2)) world.Cells[new CellPos(x, y, z)] = Voxel.Of(5, 255);
        using var tick = new TickThread();
        var tasks = new PoolTasks();
        services.Tasks = tasks;
        pipe.StateOf(Root).SetSelection(Ball(0, -10, 0, 21));
        var r = await tick.Run(() => op == "water.fill" ? Run(op, "radius=6", "depth=3", "pos=2,-1,0") : Run(op));
        Assert.True(r.Ok, r.Text);
        Assert.Contains(tasks.Runs, x => x.Name == "shaper.water.plan");
        Assert.All(tasks.Runs, x => Assert.NotEqual(tick.ThreadId, x.Thread));
        Assert.NotEmpty(water.Calls);
    }

    [Theory]
    [InlineData("30000")]
    [InlineData("500000000")]
    public async Task A_drain_wider_than_the_world_is_refused_at_once(string radius)
    {
        var watch = Stopwatch.StartNew();
        var r = await Run("drain", radius);
        Assert.Equal((RefusalCode.BadArguments, "That's past the edge of the world."), (r.Code, r.Text));
        Assert.True(watch.ElapsedMilliseconds < 5000, $"{watch.ElapsedMilliseconds} ms");
        Assert.Empty(water.Calls);
    }

    [Fact]
    public void A_round_area_has_the_same_rows_as_walking_in_from_its_edge()
    {
        for (int radius = 1; radius <= 200; radius++)
        {
            var rows = WaterSpans.Disc(new CellPos(7, 5000, -3), radius);
            Assert.Equal(2 * radius + 1, rows.Count);
            for (int i = 0; i < rows.Count; i++)
            {
                int dz = i - radius, dx = radius;
                while (!Tools.FloodFill.InRadius(dx, dz, radius)) dx--;
                Assert.Equal(new CellBox(7 - dx, 5000 - radius, -3 + dz, 2 * dx + 1, 2 * radius + 1, 1), rows[i]);
            }
            Assert.Equal(rows, Enumerable.Range(0, rows.Count).Select(i => rows[i]));
        }
    }

    [Fact]
    public void A_box_s_rows_are_the_box_cut_into_pieces_Kiln_takes()
    {
        var box = new CellBox(-5, 3, 9, 9000, 2, 4);
        var rows = WaterSpans.OfSelection(new CuboidSelection(box));
        Assert.Equal(12, rows.Count); // 4 rows of 4096 + 4096 + 808
        Assert.Equal([new(-5, 3, 9, 4096, 2, 1), new(4091, 3, 9, 4096, 2, 1), new(8187, 3, 9, 808, 2, 1), new(-5, 3, 10, 4096, 2, 1)], rows.Take(4));
        Assert.Equal(box.Count, rows.Sum(r => r.Count));
        Assert.Equal(36_000, WaterSpans.Columns(rows));
        Assert.Equal(box, WaterSpans.Bounds(rows));
    }

    [Fact]
    public async Task A_deep_drain_ends_at_the_bottom_of_the_world()
    {
        // Cells begin at 0; Kiln refuses a column that reaches lower.
        locator.Positions[Root.Value] = new WorldPosition(0.25, 1.5, 0.25);
        var r = await Run("drain", "20");
        Assert.True(r.Ok, r.Text);
        Assert.Equal(0, water.Calls.Min(c => c.Box.Y));
        Assert.Equal(24, water.Calls.Max(c => c.Box.Y + c.Box.SizeY)); // 3 + 20, that cell included
    }

    [Theory]
    [InlineData("water.set", 0)]
    [InlineData("water.set", 1000)]
    [InlineData("drain", 0)]
    [InlineData("drain", 1000)]
    public async Task An_area_whose_cell_count_wraps_round_is_refused(string op, long limit)
    {
        settings.Admin.MaxSelectionCells = limit;
        var box = new CellBox(0, 0, 0, 1 << 22, 1 << 21, 1 << 21);
        Assert.Equal(0, box.Count); // Kiln's own count
        pipe.StateOf(Root).SetSelection(new CuboidSelection(box));
        var r = await Run(op);
        Assert.False(r.Ok);
        Assert.Contains(r.Text, new[] { "That's past the edge of the world.", "That's 9,223,372,036,854,775,807 cells. You can change up to 1,000 at once." });
        Assert.Empty(water.Calls);
        Assert.Empty(world.DirectReads);
    }

    // ---- a group's size limit also limits what //fill water reads ----

    private void Pit(int width, int depth)
    {
        for (int x = -12; x <= 12; x++)
        for (int z = -12; z <= 12; z++)
        for (int y = -depth - 2; y < 0; y++)
            if (!(x >= 0 && x < width && z >= 0 && z < width && y >= -depth)) world.Cells[new CellPos(x, y, z)] = Voxel.Of(5, 255);
    }

    // The fake world lists every read here, those of ReadInto too.
    private long CellsRead => world.DirectReads.Sum(b => b.Count);

    [Theory]
    [InlineData(60, 40)]
    [InlineData(400, 1)]
    public async Task Fill_water_far_past_the_size_limit_is_refused_before_anything_is_read(int radius, int depth)
    {
        settings.Admin.MaxSelectionCells = 1000;
        var r = await Run("water.fill", $"radius={radius}", $"depth={depth}", "pos=0,0,0");
        Assert.Equal((RefusalCode.TooLarge, "That reaches too far to look at in one piece. Use a smaller radius or depth."), (r.Code, r.Text));
        Assert.Equal(0, CellsRead);
    }

    [Theory]
    [InlineData(6, 12, 3, 12, 1300)] // the whole box is within four times the limit: one look
    [InlineData(2, 40, 2, 12, 250)] // looked at down to 4, 8 and then 16 levels
    [InlineData(6, 12, 3, 5, 540)] // down to 4 and then 6 levels, all the limit still allows
    public async Task Fill_water_under_a_size_limit_fills_the_same_hole_and_reads_little(int radius, int depth, int width, int deep, int limit)
    {
        string[] fill = [$"radius={radius}", $"depth={depth}", "pos=0,0,0"];
        Pit(width, deep);
        Assert.True((await Run("water.fill", fill)).Ok);
        var whole = water.Calls.Select(c => c.Box).ToArray();
        water.Calls.Clear();
        world.DirectReads.Clear();
        settings.Admin.MaxSelectionCells = limit;
        var r = await Run("water.fill", fill);
        Assert.True(r.Ok, r.Text);
        Assert.Equal(whole, water.Calls.Select(c => c.Box));
        Assert.Equal(width * width * deep, whole.Sum(b => b.Count));
        Assert.InRange(CellsRead, 1, 4 * limit);
        settings.Admin.MaxSelectionCells = width * width * deep - 1;
        Assert.Equal(RefusalCode.TooLarge, (await Run("water.fill", fill)).Code);
    }

    [Theory]
    [InlineData("replace", "from=lava", "pattern=9")]
    [InlineData("tapestry", "pattern=9", "from=lava")]
    [InlineData("water.replace", "from=lava")]
    [InlineData("excavate", "all", "mask=lava")]
    public async Task A_wrong_material_is_named_in_the_players_language(string op, params string[] words)
    {
        await Run("pos1", "0,0,0");
        await Run("pos2", "3,3,3");
        var english = await Run(op, words);
        Assert.Equal(RefusalCode.BadArguments, english.Code);
        Assert.Contains("lava", english.Text);
        Assert.True(pipe.SetLanguage(Root, "ko"));
        var korean = await Run(op, words);
        Assert.Contains("lava", korean.Text);
        Assert.Contains(korean.Text, c => c is >= '\uAC00' and <= '\uD7A3');
        Assert.NotEqual(english.Text, korean.Text);
    }
}
