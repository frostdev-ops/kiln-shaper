using System.Collections.Concurrent;
using System.Globalization;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Core.Selections;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Panel;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Share;
using KilnShaper.Tests.Fakes;
using KilnShaper.WaterOps;
using Xunit;
using CellBox = Kiln.CellBox;
using CellPos = Kiln.CellPos;
using CorePos = KilnShaper.Core.CellPos;
using CoreShape = KilnShaper.Core.Selections.Selection;
using Curve = KilnShaper.Core.Selections.Curve;

namespace KilnShaper.Tests;

/// <summary>far-shapes: what a huge area goes through once it is marked. What doesn't fit in memory is said before anything is loaded or
/// read, what waits can be stopped, and what is long goes off the tick.</summary>
public sealed class FarShapesWorkTests
{
    private static readonly EntityId Root = new(5);
    private readonly FakeWorld world = new();
    private readonly FakeLocator locator = new();
    private readonly FakeWater water = new() { Wet = _ => true };
    private readonly PropsBackendFake props = PropsClearTests.Backend();
    private readonly ShaperServerSettings settings = new();
    private readonly ShaperServices services;
    private readonly RequestPipeline pipe;
    private uint nextId = 1;

    public FarShapesWorkTests()
    {
        var registry = new OperationRegistry();
        services = new ShaperServices(world, new FakeGuard(), locator, () => settings, registry) { Water = water };
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        foreach (var op in new IShaperOperation[] { new CopyOperation(props), new CutOperation(props), new StackOperation(props), new MoveOperation(props), new SchemOperation(props) })
            registry.Register(op);
        CoreSelection.Register();
        var perms = new FakePermissions().Grant(Root, ShaperNodes.Admin);
        pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies(), null, async () => { world.Tick++; await Task.Yield(); });
        locator.Positions[Root.Value] = new WorldPosition(0.25, 0, 0.25);
    }

    private Task<OperationOutcome> Run(string op, RequestFlags flags, params string[] words)
    {
        var p = KilnShaper.CommandLine.ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
        return pipe.Submit(new ShaperCaller(Root, "root"), new ShaperRequest(nextId++, p.Op, null, p.Args, flags | p.Flags, 7));
    }

    private void Mark(SelectionShape shape, int x, int y, int z) =>
        pipe.StateOf(Root).SetSelection(SelectionFactory.TryCreate(new SelectionWire(shape, new CellBox(0, 0, 0, x, y, z), 1, []), out _));

    // The memory a request may use beside what it always may (64 MB).
    private static void Memory(int megabytes) => BlueprintMemory.Allowed.Value = (long)megabytes << 20;

    private static string Number(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    // ---- what doesn't fit is said first ----

    [Theory]
    [InlineData("Smooth area", "smooth", "strength=1")]
    [InlineData("Level area", "flatten", "height=6")]
    [InlineData("Raise area", "raise", "2")]
    public async Task What_reads_an_area_in_one_piece_says_that_it_s_too_big_before_it_loads_it(string name, string op, string words)
    {
        Memory(90);
        Mark(SelectionShape.Ellipsoid, 257, 257, 257); // 17 million cells, 6 bytes each
        foreach (var flags in new[] { RequestFlags.Preview, RequestFlags.None })
        {
            var r = await Run(op, flags, words);
            Assert.Equal((RefusalCode.TooLarge, $"{name} can't work on an area this big in one piece. Mark a smaller one, or do it in parts."), (r.Code, r.Text));
        }
        Assert.Empty(world.Loads);
        world.AssertUntouched();

        Mark(SelectionShape.Ellipsoid, 9, 9, 9);
        world.Cells[new CellPos(4, 4, 4)] = Voxel.Of(5, 255);
        await Run(op, RequestFlags.None, words);
        Assert.NotEmpty(world.Loads);
    }

    [Theory]
    [InlineData("copy", "")]
    [InlineData("cut", "")]
    [InlineData("stack", "2 up")]
    [InlineData("move", "3 up")]
    [InlineData("schem", "save hut")]
    public async Task What_copies_an_area_says_that_it_s_too_big_before_it_loads_it_or_looks_for_objects(string op, string words)
    {
        Memory(90);
        Mark(SelectionShape.Ellipsoid, 257, 257, 257);
        var r = await Run(op, RequestFlags.None, words.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal((false, "That's too big for one copy. Mark a smaller area."), (r.Ok, r.Text));
        Assert.Empty(world.Loads);
        Assert.Empty(props.Queries);
        world.AssertUntouched();
    }

    [Theory]
    [InlineData("water.set", "Water")]
    [InlineData("drain", "Drain")]
    public async Task Water_that_can_t_be_listed_says_so_before_it_lists_it(string op, string name)
    {
        Memory(64);
        var tasks = new PoolTasks();
        services.Tasks = tasks;
        foreach (var shape in new[] { SelectionShape.Cuboid, SelectionShape.Cylinder })
        {
            Mark(shape, 2400, 3, 2400); // 1.2 km
            var r = await Run(op, RequestFlags.None);
            Assert.Equal((RefusalCode.TooLarge, $"{name} can't work on an area this big in one piece. Mark a smaller one, or do it in parts."), (r.Code, r.Text));
        }
        Assert.DoesNotContain(tasks.Runs, r => r.Name == "shaper.water.plan");
        Assert.Empty(water.Calls);
        Assert.Empty(world.Loads);
    }

    [Theory]
    [InlineData("smooth", "strength=1", 110)]
    [InlineData("stack", "2 up", 293)] // read with the room for its copies
    [InlineData("move", "3 up", 110)]
    [InlineData("copy", "", 179)]
    [InlineData("cut", "", 179)]
    public async Task What_fits_when_nothing_else_is_counted_in_is_not_turned_down(string op, string words, int megabytes)
    {
        Memory(megabytes);
        Mark(SelectionShape.Ellipsoid, 257, 257, 257);
        world.OnLoad = _ => pipe.Cancel(Root, 0); // it began: that is all this asks
        var r = await Run(op, RequestFlags.None, words.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal((false, "Stopped."), (r.Ok, r.Text));
        Assert.NotEmpty(world.Loads);
    }

    [Theory]
    [InlineData("water.set", SelectionShape.Cuboid, 110)]
    [InlineData("drain", SelectionShape.Cuboid, 110)]
    [InlineData("drain", SelectionShape.Cylinder, 190)]
    public async Task Water_that_can_be_listed_is_not_turned_down(string op, SelectionShape shape, int megabytes)
    {
        Memory(megabytes);
        Mark(shape, 2400, 3, 2400);
        bool listed = false;
        services.Tasks = new PoolTasks
        {
            Gate = (name, _) =>
            {
                listed |= name == "shaper.water.plan";
                return listed ? Task.FromException(new OperationCanceledException()) : Task.CompletedTask;
            },
        };
        var r = await Run(op, RequestFlags.None);
        Assert.Equal((true, "Stopped."), (listed, r.Text));
    }

    [Theory]
    [InlineData("Fill", "set", "9")]
    [InlineData("Smooth area", "smooth", "strength=1")]
    public async Task An_edit_that_runs_out_of_memory_says_so_and_changes_nothing(string name, string op, string words)
    {
        var tasks = new PoolTasks { Gate = (what, _) => what == "shaper.plan" ? Task.FromException(new OutOfMemoryException()) : Task.CompletedTask };
        services.Tasks = tasks;
        Mark(SelectionShape.Ellipsoid, 9, 9, 9);
        world.Cells[new CellPos(4, 4, 4)] = Voxel.Of(5, 255);
        foreach (var flags in new[] { RequestFlags.Preview, RequestFlags.None })
        {
            var r = await Run(op, flags, words);
            Assert.Equal((RefusalCode.TooLarge, $"{name} needs more memory than is free now. Mark a smaller area, or do it in parts."), (r.Code, r.Text));
        }
        world.AssertUntouched();
        tasks.Gate = null;
        var next = await Run(op, RequestFlags.None, words);
        Assert.True(next.Ok, next.Text);
    }

    [Theory]
    [InlineData(600_000, 400_000, true)]
    [InlineData(1_000_000, 0, true)]
    [InlineData(999_999, 0, false)]
    public async Task An_edit_that_runs_out_of_memory_names_the_player_s_own_big_undo_steps(long undo, long redo, bool named)
    {
        services.Tasks = new PoolTasks { Gate = (what, _) => what == "shaper.plan" ? Task.FromException(new OutOfMemoryException()) : Task.CompletedTask };
        world.HistoryList.Add(new HistoryEntry(77, "Drain", undo, DateTimeOffset.UnixEpoch));
        world.RedoList.Add(new HistoryEntry(78, "Fill", redo, DateTimeOffset.UnixEpoch));
        Mark(SelectionShape.Ellipsoid, 9, 9, 9);
        world.Cells[new CellPos(4, 4, 4)] = Voxel.Of(5, 255);
        foreach (var flags in new[] { RequestFlags.Preview, RequestFlags.None })
        {
            var r = await Run("set", flags, "9");
            Assert.Equal((RefusalCode.TooLarge, "Fill needs more memory than is free now. Mark a smaller area, or do it in parts." +
                (named ? " Your undo steps take up memory too. Leave and join again to free it; you can't undo those changes after that." : "")), (r.Code, r.Text));
        }
        world.AssertUntouched();
    }

    [Fact]
    public async Task An_edit_that_runs_out_of_memory_says_so_when_its_history_can_t_be_read_either()
    {
        services.Tasks = new PoolTasks { Gate = (what, _) => what == "shaper.plan" ? Task.FromException(new OutOfMemoryException()) : Task.CompletedTask };
        world.HistoryUnreadable = new OutOfMemoryException();
        Mark(SelectionShape.Ellipsoid, 9, 9, 9);
        world.Cells[new CellPos(4, 4, 4)] = Voxel.Of(5, 255);
        var r = await Run("set", RequestFlags.Preview, "9");
        Assert.Equal((RefusalCode.TooLarge, "Fill needs more memory than is free now. Mark a smaller area, or do it in parts."), (r.Code, r.Text));
    }

    [Theory]
    [InlineData("smooth", "strength=1", 257, true)]
    [InlineData("copy", "", 257, true)]
    [InlineData("move", "3 up", 257, true)]
    [InlineData("drain", "", 2400, true)]
    [InlineData("smooth", "strength=1", 1300, false)] // more cells than one array holds
    public async Task An_area_with_no_room_names_big_undo_steps_only_when_it_could_fit_without_them(string op, string words, int side, bool named)
    {
        Mark(SelectionShape.Cuboid, 3, 3, 3);
        await Run("set", RequestFlags.Preview, "9"); // the player has a history from here on
        world.HistoryList.Add(new HistoryEntry(77, "Drain", 1_000_000, DateTimeOffset.UnixEpoch));
        Memory(64);
        Mark(SelectionShape.Cuboid, side, op == "drain" ? 3 : side, side);
        var r = await Run(op, RequestFlags.None, words.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal(RefusalCode.TooLarge, r.Code);
        Assert.Equal(named, r.Text.EndsWith(". Your undo steps take up memory too. Leave and join again to free it; you can't undo those changes after that.", StringComparison.Ordinal));
        world.AssertUntouched();
    }

    /// <summary>The first try of every job (the area read, the plan, the file) finds no room, the next one does.</summary>
    [Theory]
    [InlineData("set", "9", 2)]
    [InlineData("smooth", "strength=1", 2)]
    [InlineData("copy", "", 2)]
    [InlineData("move", "3 up", 2)]
    [InlineData("schem", "save twice", 3)]
    public async Task Work_on_an_area_that_runs_out_of_memory_is_tried_once_more(string op, string words, int jobs)
    {
        services.Tasks = new PoolTasks();
        Mark(SelectionShape.Cuboid, 9, 9, 9);
        world.Cells[new CellPos(4, 4, 4)] = Voxel.Of(5, 255);
        int failed = await FirstTriesFail(op, words);
        Assert.Equal(jobs, failed);
        if (op == "copy") Assert.Equal(1, await FirstTriesFail("rotate", "90"));
        if (op == "schem") Assert.InRange(await FirstTriesFail("schem", "load twice"), 1, 2); // read, then made into a copy
    }

    private async Task<int> FirstTriesFail(string op, string words)
    {
        int tries = 0, failed = 0;
        BlueprintMemory.Trying.Value = () => { if (tries++ % 2 == 0) { failed++; throw new OutOfMemoryException(); } };
        try
        {
            var r = await Run(op, RequestFlags.None, words.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            Assert.True(r.Ok, r.Text);
        }
        finally { BlueprintMemory.Trying.Value = null; }
        Assert.Equal(2 * failed, tries);
        return failed;
    }

    [Fact]
    public async Task Work_that_was_canceled_is_not_tried_again()
    {
        using var stop = new CancellationTokenSource();
        int tries = 0;
        int Runs() { tries++; stop.Cancel(); throw new OutOfMemoryException(); }
        Assert.Throws<OperationCanceledException>(() => BlueprintMemory.Twice(Runs, stop.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => BlueprintMemory.TwiceAsync(() => Task.Run(Runs), stop.Token));
        Assert.Equal(2, tries);
    }

    [Fact]
    public void What_no_memory_could_hold_never_fits()
    {
        Assert.True(BlueprintMemory.CouldFit(1));
        Assert.False(BlueprintMemory.CouldFit(1L << 50));
        Assert.True(BlueprintMemory.CouldOpen(1));
        Assert.False(BlueprintMemory.CouldOpen(1L << 40));
    }

    [Fact]
    public async Task A_water_preview_that_can_t_count_the_cells_still_says_what_it_would_fill()
    {
        Memory(64);
        Mark(SelectionShape.Cuboid, 330, 330, 330);
        var r = await Run("water.set", RequestFlags.Preview);
        Assert.True(r.Ok, r.Text);
        Assert.StartsWith("Water would fill 108,900 columns.", r.Text);
        Assert.Empty(world.Loads);
    }

    // ---- previews ----

    [Theory]
    [InlineData("Fill", "set", "9")]
    [InlineData("Clear", "excavate", "all")]
    [InlineData("Replace with water", "water.replace", "from=5")]
    public async Task The_preview_of_a_huge_area_says_how_many_cells_it_changes_at_the_most(string name, string op, string words)
    {
        const int size = 700; // 350 m
        Mark(SelectionShape.Ellipsoid, size, size, size);
        // Something to clear in the middle, and only there.
        for (int x = 340; x < 360; x++) world.Cells[new CellPos(x, 350, 350)] = Voxel.Of(5, 255);
        var r = await Run(op, RequestFlags.Preview, words);
        Assert.True(r.Ok, r.Text);
        long cells = pipe.StateOf(Root).Selection!.CellCount;
        var (_, parts) = KernelStream.Tiles(new CellBox(0, 0, 0, size, size, size), 0, ShaperServerSettings.DefaultEditPartCells);
        Assert.Equal($"{name} would change up to {Number(cells)} cells. That's too big to show cell by cell; it goes in {Number(parts)} parts.", r.Text);
        Assert.Equal((false, parts), (r.Data!.Has("cells"), r.Data.GetInt("parts"))); // the panel would take it for the exact number
        Assert.All(world.Reads, b => Assert.True(b.X >= 200 && b.X + b.SizeX <= 500 && b.Z >= 200 && b.Z + b.SizeZ <= 500, $"{b}"));
        Assert.InRange(world.Reads.Sum(b => b.Count), 1, ShaperServerSettings.DefaultEditPartCells);
        world.AssertUntouched();
    }

    [Fact]
    public void A_preview_in_parts_is_ready_without_a_picture()
    {
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        panel.SetGrid(.5, default);
        Assert.True(panel.Stage(new("excavate")));
        session.Answer(1, data: new ShaperArgs().Set("cells", 5_000_000).Set("parts", 4));
        panel.Tick();
        Assert.True(panel.Apply());
        // The next one, in one piece, waits for its picture again.
        session.Answer(2);
        panel.Tick();
        Assert.True(panel.Stage(new("excavate")));
        session.Answer(3);
        panel.Tick();
        Assert.False(panel.Apply());
        session.Surface(3);
        panel.Tick();
        Assert.True(panel.Apply());
    }

    // ---- the corners a round area leaves empty ----

    [Fact]
    public void A_part_holds_cells_exactly_when_one_of_its_cells_belongs_to_the_area()
    {
        var random = new Random(21);
        int empty = 0;
        for (int i = 0; i < 1500; i++)
        {
            int Side() => random.Next(1, 24);
            int At() => random.Next(-3000, 3000);
            var box = new KilnShaper.Core.CellBox(At(), At(), At(), Side(), Side(), Side());
            var core = (i % 3) switch
            {
                0 => CoreShape.Ellipsoid(box),
                1 => CoreShape.Cylinder(box),
                _ => CoreShape.Sphere(new(box.X, box.Y, box.Z), random.Next(0, 90) / 8.0).Expand((KilnShaper.Core.Face)(i % 6), random.Next(0, 4)),
            };
            var b = core.Bounds;
            int x = random.Next(b.SizeX), z = random.Next(b.SizeZ);
            var tile = new CellBox(b.X + x, b.Y, b.Z + z, random.Next(1, b.SizeX - x + 1), b.SizeY, random.Next(1, b.SizeZ - z + 1));
            bool any = core.Cells(new(tile.X, tile.Y, tile.Z, tile.SizeX, tile.SizeY, tile.SizeZ)).Any();
            Assert.True(any == KernelStream.Holds(core, tile), $"{core.Kind} {b}, {tile}");
            if (!any) empty++;
        }
        Assert.InRange(empty, 50, 1000);
    }

    [Fact]
    public async Task An_edit_in_parts_never_loads_the_empty_corners_of_a_ball()
    {
        const int size = 181;
        settings.EditPartCells = 32_768;
        Mark(SelectionShape.Ellipsoid, size, size, size);
        var area = pipe.StateOf(Root).Selection!;
        CellPos[] inside = [new(0, 90, 90), new(180, 90, 90), new(90, 90, 0), new(90, 0, 90), new(30, 90, 30), new(150, 100, 150)];
        CellPos[] outside = [new(0, 90, 0), new(180, 90, 180), new(5, 0, 170)];
        foreach (var c in inside.Concat(outside)) world.Cells[c] = Voxel.Of(5, 255);
        var r = await Run("excavate", RequestFlags.None, "all");
        Assert.True(r.Ok, r.Text);
        Assert.All(inside, c => Assert.True(world.Cells[c].IsAir, $"{c}"));
        Assert.All(outside, c => Assert.Equal(Voxel.Of(5, 255), world.Cells[c]));

        int parts = r.Data!.GetInt("parts"); // all its box makes
        bool Any(CellBox b)
        {
            for (int z = b.Z; z < b.Z + b.SizeZ; z++)
            for (int x = b.X; x < b.X + b.SizeX; x++)
                if (area.Contains(new CellPos(x, 90, z))) return true;
            return false;
        }
        Assert.InRange(world.Loads.Count, parts / 2, parts * 9 / 10);
        Assert.All(world.Loads.Concat(world.Reads), b => Assert.True(Any(b), $"{b}"));
    }

    // ---- stopping ----

    [Theory]
    [InlineData("smooth", "strength=1")]
    [InlineData("set", "9")]
    [InlineData("copy", "")]
    public async Task Stop_ends_an_edit_that_waits_for_its_area_to_load(string op, string words)
    {
        using var tick = new TickThread();
        using var began = new SemaphoreSlim(0);
        var turn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        world.LoadTurn = turn.Task;
        world.OnLoad = _ => began.Release();
        Mark(SelectionShape.Cuboid, 300, 60, 300); // more than Kiln loads at once
        var edit = tick.Run(() => Run(op, RequestFlags.None, words.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
        Assert.True(await began.WaitAsync(Patience), "nothing was loaded");
        Assert.True(await tick.Run(() => Task.FromResult(pipe.Cancel(Root, 0))));
        var r = await edit.WaitAsync(Patience);
        Assert.Equal((false, "Stopped."), (r.Ok, r.Text));
        turn.SetResult();
        await tick.Run(() => Task.FromResult(0));
        Assert.Single(world.Loads);
        world.AssertUntouched();
    }

    // Long enough for a busy runner; only a request that hangs waits for it.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    // ---- water ----

    // The same area without the shortcut: every cell of its box is asked.
    private sealed class Asked(ISelection inner) : ISelection
    {
        public SelectionShape Shape => inner.Shape;
        public CellBox Bounds => inner.Bounds;
        public long CellCount => inner.CellCount;
        public bool Contains(CellPos cell) => inner.Contains(cell);
        public ISelection Expand(ShaperFace face, int cells) => throw new NotSupportedException();
        public ISelection Contract(ShaperFace face, int cells) => throw new NotSupportedException();
        public ISelection Shift(CellPos delta) => throw new NotSupportedException();
        public SelectionWire ToWire() => throw new NotSupportedException();
    }

    [Fact]
    public void The_columns_of_an_area_are_the_ones_its_cells_make()
    {
        var random = new Random(12);
        for (int i = 0; i < 160; i++)
        {
            int Side() => random.Next(1, 26);
            var box = new KilnShaper.Core.CellBox(random.Next(-40, 40), random.Next(-40, 40), random.Next(-40, 40), Side(), Side(), Side());
            CurvePoint Point() => new(new CorePos(random.Next(-20, 20), random.Next(-20, 20), random.Next(-20, 20)));
            var core = (i % 5) switch
            {
                0 => CoreShape.Ellipsoid(box),
                1 => CoreShape.Cylinder(box),
                2 => CoreShape.PolygonPrism([new(0, 0, 0), new(random.Next(3, 20), 0, 3), new(random.Next(-9, 3), 0, random.Next(4, 20)), new(-12, 0, 1)], box.Y, box.SizeY),
                // Up and down again: more than one stretch in a column.
                3 => CoreShape.Curve(Curve.Create([new(new CorePos(0, 0, 0)), new(new CorePos(9, 25, 2)), new(new CorePos(20, 0, 0)), new(new CorePos(20, 30, 0)), new(new CorePos(1, 14, 1))],
                    CurveSection.Round, radius: random.Next(1, 7) / 2.0)),
                _ => CoreShape.Curve(Curve.Create(Enumerable.Range(0, random.Next(1, 7)).Select(_ => Point()), i % 2 == 0 ? CurveSection.Round : CurveSection.Flat,
                    radius: random.Next(1, 9) / 2.0, width: random.Next(1, 9), height: random.Next(1, 4), closed: i % 3 == 0)),
            };
            var area = CoreSelection.From(core);
            Assert.Equal(WaterSpans.OfSelection(new Asked(area)), WaterSpans.OfSelection(area));
        }
    }

    [Fact]
    public void Listing_columns_stops_when_told_to()
    {
        foreach (var core in new[]
        {
            CoreShape.Ellipsoid(new(0, 0, 0, 3000, 3000, 3000)),
            CoreShape.Curve(Curve.Create([new(new CorePos(0, 0, 0)), new(new CorePos(3000, 30, 500))], CurveSection.Round, radius: 20)),
        })
            Assert.Throws<OperationCanceledException>(() => WaterSpans.OfSelection(CoreSelection.From(core), new CancellationToken(true)));
    }

    [Theory]
    [InlineData("water.set", 200, 3)]
    [InlineData("drain", 200, 3)]
    [InlineData("water.set", 60, 0)]
    [InlineData("drain", 60, 0)]
    public async Task Water_goes_over_a_long_list_of_columns_off_the_tick(string op, int size, int times)
    {
        using var tick = new TickThread();
        var tasks = new PoolTasks();
        services.Tasks = tasks;
        Mark(SelectionShape.Cylinder, size, 2, size);
        var r = await tick.Run(() => Run(op, RequestFlags.None));
        Assert.True(r.Ok, r.Text);
        Assert.NotEmpty(water.Calls);
        // Its size, the plan, and how much work that is for water poured, or where a drain looks for water that flowed back.
        Assert.Equal(times, tasks.Runs.Count(x => x.Name == "shaper.water.columns"));
        Assert.All(tasks.Runs, x => Assert.NotEqual(tick.ThreadId, x.Thread));
    }
}
