using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Share;
using KilnShaper.Tests.Fakes;
using KilnShaper.Tests.Site;
using KilnShaper.WaterOps;
using Xunit;
using CoreLongWork = KilnShaper.Core.LongWork;
using SiteFixture = KilnShaper.Tests.Site.SitePlacementTests.SiteFixture;

namespace KilnShaper.Tests;

/// <summary>Every piece of work the server does off its tick lets the runtime in every few thousand cells
/// (<see cref="CoreLongWork.Step"/>): under Wine a loop that only computes holds up every garbage collection, and with it the whole
/// server. Each job runs here on a big area and its steps are counted, never its time.</summary>
public sealed class LongWorkTests : IDisposable
{
    /// <summary>Runs work where it is asked for, and notes how many steps each piece made. The job named <see cref="Stop"/> is
    /// one nobody wants any more by the time it starts.</summary>
    private sealed class Counted : IShaperTasks
    {
        public bool OffTick => true;
        public int Parallelism => 1;
        public List<(string Name, long Steps)> Runs { get; } = [];
        public string? Stop { get; set; }
        public bool Stopped { get; private set; }

        public Task<T> Run<T>(string name, Func<CancellationToken, T> work, CancellationToken cancel)
        {
            if (name == Stop)
            {
                var canceled = new CancellationToken(canceled: true);
                try { return Task.FromResult(work(canceled)); } // too short for a step: the next one counts
                catch (OperationCanceledException) { Stopped = true; return Task.FromCanceled<T>(canceled); }
            }
            long before = CoreLongWork.Steps;
            var done = InlineShaperTasks.Instance.Run(name, work, cancel);
            Runs.Add((name, CoreLongWork.Steps - before));
            return done;
        }
    }

    private const byte Dirt = 5, Wood = 143;
    private const int X = 48, Y = 24, Z = 40, Volume = X * Y * Z;
    private static readonly EntityId Player = ClipboardFixture.Player;
    private readonly Counted tasks = new();

    public void Dispose() => DecodeCache.Clear();

    /// <summary>Every job, with what runs it, how many cells it looks at there and the fewest steps: that many for each
    /// <see cref="CoreLongWork.Cells"/> of them. One for each time it looks at all of them, 16 where a look is slow
    /// (<see cref="CoreLongWork.SlowCells"/>); a loop that loses its step makes fewer.</summary>
    private static readonly Dictionary<string, (Func<LongWorkTests, Task> Run, int Cells, int Looks)> Jobs = new()
    {
        ["shaper.plan"] = (t => t.Set(paid: false), Volume, 21),
        ["shaper.preview"] = (t => t.Set(paid: false), Volume, 2),
        ["shaper.patches"] = (t => t.Set(paid: false), Volume, 2),
        ["shaper.chunks"] = (t => t.Set(paid: true), Volume, 2),
        ["shaper.materials"] = (t => t.Set(paid: true), Volume, 1),
        ["shaper.fill"] = (t => t.Hole(), 20 * 20 * 20, 7),
        ["shaper.reach"] = (t => t.Hole(), 20 * 20 * 20, 1),
        ["shaper.shape.cut"] = (t => t.Ball(), 41 * 41 * 41, 14),
        ["shaper.line.count"] = (t => t.Line(), 300 * 20 * 20, 11),
        ["shaper.clipboard"] = (t => t.Paste(), Volume, 4),
        ["shaper.turn"] = (t => t.Paste(), Volume, 1),
        ["shaper.costs"] = (t => t.Paste(), Volume, 1),
        ["shaper.objects.standing"] = (t => t.Objects(), 3000, 15),
        ["shaper.schem.save"] = (t => t.Blueprint(), Volume, 4),
        ["shaper.decode"] = (t => t.Blueprint(), Volume, 1),
        ["shaper.blueprint.picture"] = (t => t.Blueprint(), Volume, 2),
        ["shaper.share.check"] = (t => t.Upload(), Volume, 1),
        ["shaper.site.decode"] = (t => t.Fit(), Volume, 1),
        ["shaper.site.prepare"] = (t => t.Fit(), Volume, 11),
        ["shaper.site.plan"] = (t => t.Fit(), Volume, 1),
        ["shaper.site.preview"] = (t => t.Fit(), Volume, 23),
        ["shaper.site.compare"] = (t => t.Fit(), Volume, 1),
        ["shaper.site.objects"] = (t => t.Fit(blocked: true), Volume, 1),
        ["shaper.site.top"] = (t => t.Fit(), Volume, 1),
        ["shaper.water.plan"] = (t => t.Lake(), 200 * 200, 20),
        ["shaper.water.columns"] = (t => t.Lake(), 200 * 200, 170),
        ["shaper.water.count"] = (t => t.Water(), Volume, 14),
        ["shaper.water.work"] = (t => t.Drain(), 120 * 120, 1),
        ["shaper.water.matches"] = (t => t.Water(), Volume, 1),
        ["shaper.water.preview"] = (t => t.Water(), Volume, 2),
    };

    /// <summary>Jobs that end what they began: the list of what an edit changes, a Blueprint Kiln reads in one go, and its cells,
    /// which everyone shares.</summary>
    private static readonly string[] Finishes = ["shaper.site.top", "shaper.site.decode", "shaper.decode"];

    /// <summary>Jobs that aren't counted in cells.</summary>
    private static readonly Dictionary<string, string> Elsewhere = new()
    {
        ["shaper.library"] = "one file after the other: the disk is in between, and a file is checked as an upload is",
        ["shaper.count"] = "counts an area row by row: SelectionCountTests",
    };

    public static TheoryData<string> Names => [.. Jobs.Keys];
    public static TheoryData<string> Stoppable => [.. Jobs.Keys.Except(Finishes)];

    [Theory]
    [MemberData(nameof(Names))]
    public async Task A_job_off_the_tick_lets_the_runtime_in_every_few_thousand_cells(string job)
    {
        var (run, cells, looks) = Jobs[job];
        await Start(run);
        var made = tasks.Runs.Where(r => r.Name == job).Select(r => r.Steps).ToArray();
        Assert.NotEmpty(made);
        long least = (long)looks * cells / CoreLongWork.Cells;
        Assert.True(made.Max() >= least, $"{job}: {string.Join(", ", made)} steps for {cells} cells, at least {least}");
    }

    [Theory]
    [MemberData(nameof(Stoppable))]
    public async Task A_job_nobody_wants_any_more_ends_early(string job)
    {
        tasks.Stop = job;
        try { await Start(Jobs[job].Run); }
        catch (Xunit.Sdk.XunitException) { } // the request it belonged to was canceled, of course
        Assert.True(tasks.Stopped);
        // The next request starts afresh: nothing half made was kept.
        tasks.Stop = null;
        await Jobs[job].Run(this);
    }

    [Fact]
    public void Work_that_has_to_run_on_the_tick_never_rests()
    {
        // A Kiln without a task pool, or a full one: the tick does the work itself, and pauses would only make it longer.
        long rests = -1;
        var tick = new Thread(() =>
        {
            var ctx = new OperationContext(new ShaperCaller(Player, "p"), new ShaperRequest(1, "x", null, new ShaperArgs(), RequestFlags.None),
                new PlayerShaperState(Player), new FakeWorld(), ShaperGrant.None, null, null, null, CancellationToken.None);
            long before = CoreLongWork.Rests;
            ctx.OffTick("x", cancel =>
            {
                for (var clock = System.Diagnostics.Stopwatch.StartNew(); clock.ElapsedMilliseconds < 40;) CoreLongWork.Step(cancel);
                return 0;
            }).GetAwaiter().GetResult();
            rests = CoreLongWork.Rests - before;
        });
        tick.Start();
        tick.Join();
        Assert.Equal(0, rests);
    }

    private Task Start(Func<LongWorkTests, Task> run)
    {
        CoreSelection.Register();
        DecodeCache.Clear();
        return run(this);
    }

    [Fact]
    public async Task A_canceled_request_doesnt_spoil_a_Blueprint_others_use_too()
    {
        DecodeCache.Clear();
        var f = Edits();
        byte[] file = ShareTests.FileBytes(Volume);
        Assert.True(f.Services.Schematics.Accept(Player, "hall", file));
        await Ok(f.RunFlags("schem", RequestFlags.Preview, "load", "hall"));
        Assert.True(DecodeCache.TryGet(file, out var entry));
        Assert.False(entry!.Clipboard.IsValueCreated);
        // The first to need its cells is canceled while they are made.
        using (Core.Ops.ComputeCancel.Open(new CancellationToken(canceled: true)))
            Assert.Equal(Volume, entry.Clipboard.Value.Cells.Length);
    }

    [Fact]
    public void Running_out_of_memory_once_doesnt_spoil_a_Blueprint_either()
    {
        int tries = 0;
        var cells = new MadeOnce<string>(() => ++tries == 1 ? throw new OutOfMemoryException() : "hall");
        Assert.Throws<OutOfMemoryException>(() => cells.Value);
        Assert.False(cells.IsValueCreated);
        Assert.Equal("hall", cells.Value);
        Assert.Same(cells.Value, cells.Value);
        Assert.Equal(2, tries); // made once for everyone after that
    }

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
            [.. Enumerable.Range(from, half).Select(x => new Core.CellChange(new(x, 0, 0), Core.Cell.Air, Core.Cell.Of(Dirt)))];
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
    public void What_was_read_isnt_turned_into_cells_for_nobody() =>
        Assert.Throws<OperationCanceledException>(() => KernelOperation.Volume(new(0, 0, 0, X, Y, Z), new Voxel[Volume], cancel: new(canceled: true)));

    /// <summary>A selection that counts the cells asked about since the last step.</summary>
    private sealed class Asked(CellBox bounds) : ISelection
    {
        private long at = CoreLongWork.Steps;
        private int cells;
        public int Longest { get; private set; }
        public SelectionShape Shape => SelectionShape.PolygonPrism;
        public CellBox Bounds => bounds;
        public long CellCount => bounds.Count - 1;

        public bool Contains(CellPos cell)
        {
            if (CoreLongWork.Steps != at) (at, cells) = (CoreLongWork.Steps, 0);
            Longest = Math.Max(Longest, ++cells);
            return (cell.X + cell.Y / 3 + cell.Z) % 4 != 0;
        }

        public ISelection Expand(ShaperFace face, int cells) => throw new NotSupportedException();
        public ISelection Contract(ShaperFace face, int cells) => throw new NotSupportedException();
        public ISelection Shift(CellPos delta) => throw new NotSupportedException();
        public SelectionWire ToWire() => throw new NotSupportedException();
    }

    [Fact]
    public void Columns_of_a_round_area_are_never_asked_about_for_long_without_a_step()
    {
        var area = new Asked(new(0, 0, 0, X, Y, Z));
        Assert.NotEmpty(WaterSpans.OfSelection(area));
        Assert.InRange(area.Longest, 1, CoreLongWork.SlowCells + Y);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(300)]
    [InlineData(30_000)]
    public void Water_goes_into_the_same_runs_of_cells_in_the_same_order(int count)
    {
        var random = new Random(count);
        // Some come twice, and some columns have gaps.
        var cells = Enumerable.Range(0, count).Select(_ => new CellPos(random.Next(-9, 30), random.Next(-5, 25), random.Next(-7, 30))).ToArray();
        var expected = new List<CellBox>();
        foreach (var column in cells.GroupBy(c => (c.X, c.Z)).OrderBy(g => g.Key.Z).ThenBy(g => g.Key.X))
        foreach (int y in column.Select(c => c.Y).Distinct().Order())
        {
            if (expected.Count > 0 && expected[^1] is var last && last.X == column.Key.X && last.Z == column.Key.Z && last.Y + last.SizeY == y)
                expected[^1] = last with { SizeY = last.SizeY + 1 };
            else expected.Add(new(column.Key.X, y, column.Key.Z, 1, 1, 1));
        }
        Assert.Equal(expected, WaterSpans.OfCells(cells));
    }

    [Fact]
    public void A_new_job_off_the_tick_is_counted_here_too()
    {
        // A new name in the code? Give its loops a Core.LongWork.Step (or Row) and add it to Jobs with something that runs it.
        var names = Directory.EnumerateFiles(Path.Combine(TuningTests.FindRoot(), "src"), "*.cs", SearchOption.AllDirectories)
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), "(?:OffTick|\\.Run)(?:<[^(]*>)?\\(\\s*\"(shaper[^\"]+)\"").Select(m => m.Groups[1].Value)).ToHashSet();
        Assert.True(names.Count > 20, $"{names.Count} jobs found");
        Assert.Empty(names.Except(Jobs.Keys).Except(Elsewhere.Keys));
    }

    // ---- what runs them ----

    private ClipboardFixture Edits(bool paid = false)
    {
        var f = new ClipboardFixture();
        f.Services.Tasks = tasks;
        if (paid) (f.Settings.RequireMaterials, f.Settings.AdminsBuildFree, f.Services.Materials) = (true, false, new ClipboardStopTests.Bank { Stock = long.MaxValue / 2 });
        return f;
    }

    private static void Put(IDictionary<CellPos, Voxel> cells, CellBox box, Voxel v)
    {
        for (int z = box.Z; z < box.Z + box.SizeZ; z++)
        for (int y = box.Y; y < box.Y + box.SizeY; y++)
        for (int x = box.X; x < box.X + box.SizeX; x++) cells[new(x, y, z)] = v;
    }

    private static async Task Ok(Task<OperationOutcome> run)
    {
        var r = await run;
        Assert.True(r.Ok, r.Text);
    }

    private async Task Set(bool paid)
    {
        var f = Edits(paid);
        f.World.PatchCells = !paid;
        await f.Select(0, 0, 0, X - 1, Y - 1, Z - 1);
        await Ok(f.RunFlags("set", RequestFlags.Preview, "pattern=9"));
        await Ok(f.Run("set", "pattern=9"));
    }

    private async Task Hole()
    {
        var f = Edits();
        Put(f.World.Cells, new(-24, -24, -24, 48, 24, 48), Voxel.Of(Dirt));
        for (int z = -10; z < 10; z++)
        for (int y = -20; y < 0; y++)
        for (int x = -10; x < 10; x++) f.World.Cells.Remove(new(x, y, z));
        f.Permissions.Grant(new(3), ShaperNodes.Use);
        f.Locator.Positions[3] = default;
        await Ok(f.RunAs(new EntityId(3), "fill", $"{Dirt}", "16", "22", "pos=0,0,0"));
    }

    private async Task Ball()
    {
        var f = Edits();
        await f.Select(0, 0, 0, 63, 47, 63);
        await Ok(f.Run("sel", "cylinder"));
        await Ok(f.RunFlags("sphere", RequestFlags.Preview, $"{Wood}", "radius=20"));
    }

    private async Task Line()
    {
        var f = Edits();
        f.Settings.EditPartCells = 1 << 15; // a line longer than one part is counted first, for the group's limit
        f.Settings.Find("admin")!.MaxSelectionCells = 1 << 20;
        await Ok(f.RunFlags("line", RequestFlags.Preview, $"{Wood}", "thickness=9", "start=0,20,0", "end=299,29,9"));
    }

    private async Task Paste()
    {
        var f = Edits(paid: true);
        Put(f.World.Cells, new(0, 0, 0, X, Y, Z), Voxel.Of(Dirt));
        await f.Select(0, 0, 0, X - 1, Y - 1, Z - 1);
        await Ok(f.Run("copy"));
        await Ok(f.Run("rotate", "90"));
        await Ok(f.Run("paste", "at=60,0,0"));
    }

    private async Task Objects()
    {
        var f = new SiteFixture();
        f.Services.Tasks = tasks;
        await f.Select(0, 0, 0, 59, 3, 49);
        for (uint i = 0; i < 1500; i++)
        {
            var id = new EntityId(1000 + i);
            f.Props.Live[id] = SitePropsBackendFake.MakeProp(id, SitePropsBackendFake.ChairGuid, "Prop_Chair", new(.25 + i % 60 * .5, .25, .25 + i / 60 * .5));
        }
        await Ok(f.Run("copy"));
        await Ok(f.Run("paste", "at=0,0,0")); // onto itself: each object stands there already
    }

    private async Task Blueprint()
    {
        var f = Edits();
        f.Services.Registry.Register(new ShareTransferOperation(f.Services));
        Put(f.World.Cells, new(0, 0, 0, X, Y, Z), Voxel.Of(Wood));
        await f.Select(0, 0, 0, X - 1, Y - 1, Z - 1);
        await Ok(f.Run("schem", "save", "hall"));
        await Ok(f.Run("schem", "load", "hall"));
        await Ok(f.Run("share.transfer", "action=pull", "phase=picture", "name=hall"));
    }

    private async Task Upload()
    {
        var f = Edits();
        f.Services.Registry.Register(new ShareTransferOperation(f.Services));
        var file = ShareTests.FileBytes(Volume);
        uint id = 500;
        Task Send(ShaperArgs args) => Ok(f.Pipe.Submit(new(Player, "Builder"), new(++id, "share.transfer", null, args.Set("token", "t"), RequestFlags.None)));
        await Send(new ShaperArgs().Set("action", "begin").Set("length", file.Length).Set("header", ShareFiles.Prefix(file).Length)
            .Set("sha256", Convert.ToHexString(SHA256.HashData(file))));
        await Send(ShareTransferPages.Encode(new(0, ShareFiles.Prefix(file))).Set("action", "header"));
        await Send(ShareTransferPages.Encode(new(0, file)).Set("action", "file"));
        await Send(new ShaperArgs().Set("action", "finish").Set("name", "hall"));
    }

    private async Task Fit(bool blocked = false)
    {
        var f = new SiteFixture();
        f.Services.Tasks = tasks;
        // A hall with a floor, walls and a roof, and a chair in it; the ground where it goes is dug out of it.
        for (int z = 0; z < Z; z++)
        for (int y = 0; y < Y; y++)
        for (int x = 0; x < X; x++)
            if (x is 0 or X - 1 || y is 0 or Y - 1 || z is 0 or Z - 1) f.World.Cells[new(x, y, z)] = Voxel.Of(Wood);
        Put(f.World.Cells, new(100, 30, 100, X, Y, Z), Voxel.Of(Dirt));
        await f.Select(0, 0, 0, X - 1, Y - 1, Z - 1);
        await Ok(f.Run("schem", "save", "hall"));
        string[] at = ["paste", "hall", "site=yes", "site.clear=auto", "site.support=none", "at=100,30,100"];
        if (blocked)
        {
            var chair = new EntityId(77);
            f.Props.Live[chair] = SitePropsBackendFake.MakeProp(chair, SitePropsBackendFake.ChairGuid, "Prop_Chair", new(60, 20, 60));
            f.Props.Colliders[chair] = new(new(59.9, 20, 59.9), new(60.1, 20.4, 60.1));
        }
        var preview = await f.RunFlags("schem", RequestFlags.Preview, at);
        Assert.True(preview.Ok, preview.Text);
        Assert.Equal(blocked ? 0 : 1, preview.Data!.GetInt(KilnShaper.Site.SiteArgs.ResultOk));
        if (!blocked) await Ok(f.Run("schem", [.. at, "preview.token=" + preview.Data.GetString("preview.token")]));
    }

    private async Task Water()
    {
        var f = Edits();
        f.Services.Water = new FakeWater();
        await f.Select(0, 0, 0, X - 1, Y - 1, Z - 1);
        await Ok(f.Run("sel", "ellipsoid"));
        await Ok(f.RunFlags("set", RequestFlags.Preview, "water"));
        Put(f.World.Cells, new(0, 0, 0, X, Y, Z), Voxel.Of(Dirt));
        await Ok(f.Run("sel", "cuboid"));
        await Ok(f.RunFlags("replace", RequestFlags.Preview, $"{Dirt}", "water"));
    }

    private async Task Lake()
    {
        var f = Edits();
        f.Services.Water = new FakeWater();
        await f.Select(0, 0, 0, 199, 3, 199);
        await Ok(f.Run("sel", "ellipsoid"));
        await Ok(f.RunFlags("set", RequestFlags.Preview, "water"));
    }

    private async Task Drain()
    {
        var f = Edits();
        f.Services.Water = new FakeWater { Wet = _ => true };
        await f.Select(0, 0, 0, 119, 39, 119);
        await Ok(f.Run("drain"));
    }
}
