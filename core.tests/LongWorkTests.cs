using KilnShaper.Core;
using KilnShaper.Core.Clipboard;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Core.Schematics;
using KilnShaper.Core.Selections;
using Xunit;

namespace KilnShaper.Core.Tests;

/// <summary>Work off the tick lets the runtime in every few thousand cells (<see cref="LongWork.Step"/>): under Wine a loop that
/// only computes holds up every garbage collection, and with it the whole game. Counted in cells, never by the clock.</summary>
public sealed class LongWorkTests
{
    /// <summary>The most cells looked at between two steps, counted by whoever is asked about each cell.</summary>
    private sealed class Gap
    {
        private long at = LongWork.Steps;
        private int cells;

        public int Longest { get; private set; }

        public void Cell()
        {
            if (LongWork.Steps != at) (at, cells) = (LongWork.Steps, 0);
            Longest = Math.Max(Longest, ++cells);
        }
    }

    private static long StepsOf(Action work)
    {
        long before = LongWork.Steps;
        work();
        return LongWork.Steps - before;
    }

    /// <summary>On a busy processor a rest gives away several milliseconds. The tick and the frame would hold everybody up with it.</summary>
    [Fact]
    public void A_job_rests_and_the_tick_does_not()
    {
        long before = 0, onTick = 0, inJob = 0, after = 0;
        var tick = new Thread(() =>
        {
            before = Work(20, () => false);
            onTick = LongWork.Rests;
            LongWork.Job(() => inJob = Work(10_000, () => LongWork.Rests > 2));
            after = LongWork.Rests;
            Work(20, () => false);
            after = LongWork.Rests - after;
        });
        tick.Start();
        tick.Join();
        Assert.True(before > 0 && inJob > 0);
        Assert.Equal(0, onTick);
        Assert.Equal(0, after); // a job that ran inline leaves nothing behind

        // Steps until it is enough, or for so many milliseconds; how many it made.
        static long Work(int ms, Func<bool> enough)
        {
            long n = 0;
            for (var clock = System.Diagnostics.Stopwatch.StartNew(); clock.ElapsedMilliseconds < ms && !enough(); n++) LongWork.Step();
            Assert.True(n > 0 && (ms < 1000 || enough()));
            return n;
        }
    }

    private static readonly CellBox Box = new(0, 0, 0, 40, 32, 40);

    /// <summary>Ground in hills with a few blocks and holes in it.</summary>
    private static CellVolume Hills(CellBox box)
    {
        var cells = new Cell[box.Count];
        for (int z = 0, i = 0; z < box.SizeZ; z++)
        for (int y = 0; y < box.SizeY; y++)
        for (int x = 0; x < box.SizeX; x++, i++)
            cells[i] = (x * 7 + y * 5 + z * 3) % 41 == 0 ? Cell.Of(200, 255)
                : y < box.SizeY / 2 + (x / 5 + z / 7) % 4 ? Cell.Of((byte)(1 + (x + z) % 5), 255) : Cell.Air;
        return new CellVolume(box, cells);
    }

    private static CellClipboard Clip() => ClipboardOperations.Copy(Hills(Box), Selection.Cuboid(Box));

    public static TheoryData<int, int, int, int> Boxes => new()
    {
        { 1, 1, 1, 256 }, { 9, 9, 9, 256 }, { 40, 7, 13, 256 }, { 300, 3, 4, 256 }, { 9000, 2, 2, 4096 }, { 64, 64, 9, 4096 }, { 16, 16, 40, 256 },
    };

    [Theory]
    [MemberData(nameof(Boxes))]
    public void A_box_in_parts_is_the_same_cells_in_the_same_order_with_a_step_before_each(int x, int y, int z, int most)
    {
        var box = new CellBox(-3, 5, 11, x, y, z);
        var cells = new List<CellPos>();
        long steps = LongWork.Steps;
        foreach (var part in LongWork.Parts(box, default, most))
        {
            Assert.InRange(part.Count, 1, most);
            Assert.Equal(++steps, LongWork.Steps);
            for (int cz = part.Z; cz < part.End.Z; cz++)
            for (int cy = part.Y; cy < part.End.Y; cy++)
            for (int cx = part.X; cx < part.End.X; cx++) cells.Add(new(cx, cy, cz));
        }
        Assert.Equal(box.Count, cells.Count);
        for (int i = 0; i < cells.Count; i++) Assert.Equal(i, box.Index(cells[i]));
        Assert.Empty(LongWork.Parts(default));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(4095)]
    [InlineData(4096)]
    [InlineData(70_000)]
    public void Rows_step_before_more_than_the_most_cells_have_gone_by(int row)
    {
        int passed = 0;
        long since = 0, steps = LongWork.Steps;
        for (int i = 0; i < 10_000; i++)
        {
            LongWork.Row(ref passed, row);
            if (LongWork.Steps != steps) (steps, since) = (LongWork.Steps, 0);
            else Assert.True((since += row) < LongWork.Cells, $"{since} cells without a step");
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4096)]
    [InlineData(4097)]
    [InlineData(8192)]
    [InlineData(12_289)]
    [InlineData(50_000)]
    public void Sorting_in_steps_gives_the_same_as_a_lists_own_sort(int count)
    {
        var list = Enumerable.Range(0, count).ToList();
        var random = new Random(5);
        for (int i = count - 1; i > 0; i--) { int j = random.Next(i + 1); (list[i], list[j]) = (list[j], list[i]); }
        // A list with room to spare: only its items are sorted.
        list.Capacity = count + 100;
        long steps = StepsOf(() => LongWork.Sort(list, (a, b) => a.CompareTo(b)));
        Assert.Equal(Enumerable.Range(0, count), list);
        Assert.True(steps >= count / LongWork.Cells, $"{steps} steps for {count} items");
    }

    [Fact]
    public void Nobody_wanting_it_ends_the_work_at_its_next_step()
    {
        using var cancel = new CancellationTokenSource();
        int passed = 0;
        LongWork.Step(cancel.Token);
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => LongWork.Step(cancel.Token));
        LongWork.Row(ref passed, 10, cancel.Token); // not yet
        Assert.Throws<OperationCanceledException>(() => LongWork.Row(ref passed, LongWork.Cells, cancel.Token));
        Assert.Throws<OperationCanceledException>(() => LongWork.Parts(Box, cancel.Token).Count());
        Assert.Throws<OperationCanceledException>(() => LongWork.Sort([2, 1], (a, b) => a.CompareTo(b), cancel.Token));
    }

    public static TheoryData<string> Kernels => new() { "set", "sphere", "smooth", "flatten", "raise", "hollow", "overlay", "excavate", "walls", "fragments", "repair" };

    [Theory]
    [MemberData(nameof(Kernels))]
    public void A_plan_never_looks_at_many_cells_without_a_step(string kernel)
    {
        var volume = Hills(Box);
        var area = Selection.Cuboid(new CellBox(1, 1, 1, 38, 30, 38));
        var gap = new Gap();
        var mask = new CellMask((_, _, _) => { gap.Cell(); return true; });
        var dirt = new SinglePattern(Cell.Of(9));
        var changes = kernel switch
        {
            "set" => EditOperations.Set(volume, area, mask, dirt),
            "sphere" => EditOperations.Set(volume, Selection.Ellipsoid(area.Bounds), mask, dirt),
            "smooth" => EditOperations.Smooth(volume, area, mask, dirt),
            "flatten" => EditOperations.Flatten(volume, area, mask, dirt, 14),
            "raise" => EditOperations.RaiseLower(volume, area, mask, dirt, 2),
            "hollow" => EditOperations.Hollow(volume, Selection.Ellipsoid(area.Bounds), mask, 2),
            "overlay" => EditOperations.Overlay(volume, area, mask, dirt),
            "excavate" => EditOperations.Excavate(volume, area, mask),
            "walls" => EditOperations.Walls(volume, area, mask, dirt),
            "fragments" => EditOperations.ClearFragments(volume, area, mask),
            _ => EditOperations.RepairGround(volume, area, mask),
        };
        Assert.NotNull(changes);
        // Smoothing and levelling ask about the cells around each one too (26 of them), raising about a column at a time.
        Assert.InRange(gap.Longest, 1, kernel is "raise" or "smooth" or "flatten" ? LongWork.Cells : LongWork.SlowCells);
    }

    [Fact]
    public void A_shell_steps_through_every_pass_over_its_distances()
    {
        var ball = Selection.Ellipsoid(Box);
        // Each cell is asked once, then swept along the three axes.
        long steps = StepsOf(() => _ = new ShellDistance(ball, Box, 3));
        Assert.True(steps >= Box.Count / LongWork.SlowCells + 3 * (Box.Count / LongWork.Cells), $"{steps} steps");
    }

    [Fact]
    public void Everything_done_to_a_copy_steps_through_each_look_at_its_cells()
    {
        var volume = Hills(new CellBox(0, 0, 0, 80, 32, 40));
        var area = Selection.Cuboid(Box);
        var clip = Clip();
        long look = Box.Count / LongWork.Cells;
        void Looks(string what, int looks, Action work)
        {
            long steps = StepsOf(work);
            Assert.True(steps >= looks * look, $"{what}: {steps} steps, at least {looks * look}");
        }
        Looks("copy", 1, () => ClipboardOperations.Copy(volume, area));
        Looks("cut", 2, () => ClipboardOperations.Cut(volume, area));
        Looks("paste", 1, () => ClipboardOperations.Paste(volume, clip, new(40, 0, 0)));
        // The copy, what it holds and laying it over; then what comes out of the table (twice the cells when it moves).
        Looks("stack", 4, () => ClipboardOperations.Stack(volume, area, new CellPos(40, 0, 0), 1, includeAir: true));
        Looks("move", 6, () => ClipboardOperations.Move(volume, area, new CellPos(40, 0, 0)));
        Looks("turn", 1, () => clip.Rotate(90));
        Looks("half turn", 2, () => clip.Rotate(180));
        Looks("flip", 1, () => clip.Mirror(MirrorAxis.EastWest));
        Looks("without ground", 2, () => Assert.True(clip.TryWithoutTerrain(out _, out _)));
    }

    [Theory]
    [InlineData(3, 0, 1, true)]
    [InlineData(-7, 2, 0, false)]
    [InlineData(40, 0, 0, true)]
    public void Moving_and_stacking_many_cells_changes_the_same_cells_in_the_same_order(int x, int y, int z, bool air)
    {
        var volume = Hills(new CellBox(-10, 0, 0, 96, 36, 44));
        var area = Selection.Cuboid(new CellBox(0, 0, 0, 40, 32, 40));
        List<CellChange> Expected(bool move, int copies)
        {
            var wanted = new Dictionary<CellPos, Cell>();
            if (move) foreach (var p in area.Cells()) if (!volume[p].IsAir) wanted[p] = Cell.Air;
            for (int n = 1; n <= copies; n++)
                foreach (var p in area.Cells())
                    if (air || !volume[p].IsAir) wanted[p + new CellPos(x * n, y * n, z * n)] = volume[p];
            var list = wanted.Where(w => volume[w.Key] != w.Value).Select(w => new CellChange(w.Key, volume[w.Key], w.Value)).ToList();
            list.Sort((a, b) => volume.Bounds.Index(a.Position).CompareTo(volume.Bounds.Index(b.Position)));
            return list;
        }
        var moved = ClipboardOperations.Move(volume, area, new CellPos(x, y, z), includeAir: air);
        Assert.True(moved.Cells.Count > LongWork.Cells, $"{moved.Cells.Count} changes");
        Assert.Equal(Expected(move: true, 1), moved.Cells);
        Assert.Equal(Expected(move: false, 1), ClipboardOperations.Stack(volume, area, new CellPos(x, y, z), 1, includeAir: air).Cells);
    }

    [Fact]
    public void Fitting_a_building_to_its_site_steps_through_each_look_at_its_cells()
    {
        // Rooms with floors, walls, doors and a roof, so every part of the search for rooms has something to do.
        var cells = new Cell[Box.Count];
        for (int z = 0, i = 0; z < Box.SizeZ; z++)
        for (int y = 0; y < Box.SizeY; y++)
        for (int x = 0; x < Box.SizeX; x++, i++)
            cells[i] = y % 8 == 0 || (x % 8 == 0 || z % 8 == 0) && !(y % 8 < 4 && (x + z) % 8 == 4) ? Cell.Of(143, 0) : Cell.Air;
        var clip = new CellClipboard(Box.SizeX, Box.SizeY, Box.SizeZ, cells);
        long look = Box.Count / LongWork.Cells;
        void Looks(string what, int looks, Action work)
        {
            long steps = StepsOf(work);
            Assert.True(steps >= looks * look, $"{what}: {steps} steps, at least {looks * look}");
        }
        var site = ClipboardSite.Empty(clip.Bounds);
        Looks("rooms", 3, () => site = site.WithClearancePreset(clip, SiteClearancePreset.InteriorAndDoors));
        Assert.True(site.ClearanceCount > 0);
        site = site.WithOptions(clip, 8, 143, false).WithSupportPreset(clip, SiteSupportPreset.FloorPerimeter);
        Looks("check", 1, () => Assert.True(site.TryValidateFor(clip, out _)));
        clip = clip.WithSite(site);
        Looks("turn", 2, () => clip.Rotate(90));
        Looks("flip", 2, () => clip.Mirror(MirrorAxis.NorthSouth));
        // The settings that go into the file: two masks packed, then unpacked and checked.
        byte[] file = [];
        var included = new bool[cells.Length];
        Array.Fill(included, true);
        included[Enumerable.Range(0, included.Length).First(i => !site.Clearance[i] && !site.Supports[i])] = false;
        Looks("masks", 3, () => file = SchematicSiteMetadataCodec.Serialize(new SchematicSiteMetadata
        {
            Size = new(Box.SizeX, Box.SizeY, Box.SizeZ), Clearance = site.Clearance.ToArray(), Supports = site.Supports.ToArray(), Included = included,
            MaxDepth = site.MaxDepth, SupportMaterial = site.SupportMaterial, ReplaceBuildings = site.ReplaceBuildings,
        }));
        Looks("masks read", 4, () => SchematicSiteMetadataCodec.Parse(file));
    }

    [Fact]
    public void A_path_steps_while_its_curve_is_sorted_and_while_it_looks_for_the_ground()
    {
        // Back and forth across the same ground, as wide as can be: each piece lies in nine parts of the map at least, and is put there
        // in two goes.
        var maze = Curve.Create(Enumerable.Range(0, 120).Select(i => new CurvePoint(new(i % 2 * 150, 10, i))), CurveSection.Flat, width: Curve.MaxWidth);
        int pieces = 2 * (maze.Path.Count - 1) - 1;
        long steps = StepsOf(() => maze.BuildHorizontalMap());
        Assert.True(steps >= 2 * pieces * 9 / LongWork.Cells, $"{steps} steps for {pieces} pieces");

        var road = Curve.Create([new(new(0, 16, 0)), new(new(200, 16, 0))], CurveSection.Flat, width: 32);
        var ground = Hills(PathOperations.SearchBounds(road, searchRange: 4));
        var changes = new List<CellChange>();
        steps = StepsOf(() => changes = PathOperations.FollowGround(ground, road, CellMask.All, new SinglePattern(Cell.Of(9)), searchRange: 4));
        Assert.NotEmpty(changes);
        long columns = (long)ground.Bounds.SizeX * ground.Bounds.SizeZ;
        Assert.True(steps >= columns * 8 / LongWork.SlowCells, $"{steps} steps for {columns} columns");
    }

    [Theory]
    [InlineData(40, 32, 40)]
    [InlineData(200, 4, 200)]
    public void A_picture_steps_through_the_cells_it_is_made_from(int x, int y, int z)
    {
        var cells = new ushort[x * y * z];
        Array.Fill(cells, (ushort)0xff8f);
        long steps = StepsOf(() => SchematicThumbnails.Render(new(x, y, z), cells, new Dictionary<byte, ThumbnailColor>(), []));
        Assert.True(steps >= cells.Length / LongWork.Cells, $"{steps} steps for {cells.Length} cells");
    }
}
