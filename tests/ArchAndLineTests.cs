using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Core.Ops;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;
using Xunit;
using SCellBox = KilnShaper.Core.CellBox;
using SCellPos = KilnShaper.Core.CellPos;

namespace KilnShaper.Tests;

/// <summary>ux-shapes: an arch that stands across the player's view, as deep as asked, and opens the way through it
/// (<c>facing=</c>, <c>depth=</c>, <c>open=</c>); a thick line from one given cell to another (<c>start=</c>, <c>end=</c>).
/// Typed without them, both do what they did.</summary>
public sealed class ArchAndLineTests
{
    private const byte Dirt = 5, Brick = 200;
    private static readonly EntityId Ada = new(31);
    private readonly ClipboardFixture f = new();

    // A world that writes as a real server does.
    public ArchAndLineTests()
    {
        f.World.DirectCells = true; // the fakes from audit-upkeep on are always so: this line goes with them
        f.World.PatchCells = f.World.ReadsInPlace = f.World.OccupancyFromVoxel = true;
    }

    private void Solid(CellBox b)
    {
        for (int x = b.X; x < b.X + b.SizeX; x++)
        for (int y = b.Y; y < b.Y + b.SizeY; y++)
        for (int z = b.Z; z < b.Z + b.SizeZ; z++)
            f.World.Cells[new(x, y, z)] = Voxel.Of(Dirt);
    }

    private HashSet<CellPos> Written(Func<Voxel, bool> which) => f.World.Written.Where(c => which(c.Value)).Select(c => c.Key).ToHashSet();
    private HashSet<CellPos> Built() => Written(v => v.Material == Brick && v.IsBuilding);

    private static HashSet<CellPos> CellsOf(Generation shape)
    {
        var b = shape.Bounds;
        var cells = new HashSet<CellPos>();
        for (int x = b.X; x < b.X + b.SizeX; x++)
        for (int y = b.Y; y < b.Y + b.SizeY; y++)
        for (int z = b.Z; z < b.Z + b.SizeZ; z++)
            if (shape.Contains(new(x, y, z))) cells.Add(new(x, y, z));
        return cells;
    }

    // An 11 x 7 x 11 area in solid ground, its middle column at 45, 45.
    private async Task<OperationOutcome> Arch(params string[] more)
    {
        f.World.Cells.Clear();
        f.World.Written.Clear();
        Solid(new(38, 18, 38, 15, 12, 15));
        await f.Select(40, 20, 40, 50, 26, 50);
        string[] words = [$"{Brick}", "radius=4", "height=5", .. more];
        var preview = await f.RunFlags("arch", RequestFlags.Preview, words);
        Assert.True(preview.Ok, preview.Text);
        Assert.Empty(f.World.Written);
        var done = await f.Run("arch", words);
        Assert.True(done.Ok, done.Text);
        Assert.Equal(f.World.Written.Count, preview.Data!.GetInt("cells"));
        return done;
    }

    private static HashSet<CellPos> Turned(IEnumerable<CellPos> cells) => cells.Select(c => new CellPos(c.Z, c.Y, c.X)).ToHashSet();

    [Fact]
    public async Task An_arch_without_the_new_words_is_the_one_it_always_was()
    {
        await Arch();
        Assert.Equal(CellsOf(new(GenerateKind.Arch, new SCellBox(41, 20, 40, 9, 5, 11), 1)), Built());
        Assert.Equal(f.World.Written.Count, Built().Count); // what is under it stays
    }

    [Theory]
    [InlineData("north", false)]
    [InlineData("s", false)]
    [InlineData("east", true)]
    [InlineData("W", true)]
    public async Task An_arch_stands_across_the_side_it_faces(string facing, bool turned)
    {
        await Arch();
        var plain = Built();
        await Arch("facing=" + facing);
        Assert.Equal(turned ? Turned(plain) : plain, Built());
    }

    [Theory]
    [InlineData(1, 45, 45)]
    [InlineData(2, 45, 46)]
    [InlineData(3, 44, 46)]
    [InlineData(40, 40, 50)] // never past the marked area
    public async Task An_arch_is_as_deep_as_asked_in_the_middle_of_its_area(int depth, int from, int to)
    {
        await Arch($"depth={depth}");
        Assert.Equal((from, to), (Built().Min(c => c.Z), Built().Max(c => c.Z)));
        Assert.Equal((41, 49), (Built().Min(c => c.X), Built().Max(c => c.X)));
        await Arch($"depth={depth}", "facing=east");
        Assert.Equal((from, to), (Built().Min(c => c.X), Built().Max(c => c.X)));
        Assert.Equal((41, 49), (Built().Min(c => c.Z), Built().Max(c => c.Z)));
    }

    [Fact]
    public async Task An_open_arch_empties_the_space_under_it_and_nothing_else()
    {
        f.World.CellHistory = new Fakes.FakeCellHistory(f.World);
        await Arch("depth=3", "open=no");
        var band = Built();
        Assert.Equal(band.Count, f.World.Written.Count);
        await Arch("depth=3", "open=1");
        Assert.Equal(band, Built());
        var emptied = Written(v => v.Raw == 0);
        Assert.Equal(f.World.Written.Count, band.Count + emptied.Count);
        // Every cell under the band is empty, right up to it: walking from the middle column to the side meets no ground.
        for (int z = 44; z <= 46; z++)
        for (int y = 20; y <= 24; y++)
        for (int side = -1; side <= 1; side += 2)
        for (int x = 45; !band.Contains(new(x, y, z)); x += side)
        {
            Assert.InRange(x, 41, 49);
            Assert.Contains(new CellPos(x, y, z), emptied);
        }
        Assert.All(emptied, c => Assert.True(band.Any(b => b.X == c.X && b.Z == c.Z && b.Y > c.Y), $"{c} isn't under the arch"));
        Assert.True((await f.Run("undo")).Ok);
        Assert.Equal(Dirt, f.World.Cells[new(45, 21, 45)].Material);
        Assert.Contains("removed", (await f.RunFlags("arch", RequestFlags.Preview, $"{Brick}", "radius=4", "height=5", "open=yes")).Text);
    }

    // The same arch, 3 deep: trees under it, in its side, behind it and over it, and a chest with items under it.
    private PropsBackendFake Objects()
    {
        var props = PropsClearTests.Backend();
        f.Services.Registry.Register(new ArchOperation(props));
        void Put(uint id, Props.PropTemplate what, int x, int y, int z) => props.Live[new(id)] = PropsClearTests.Object(id, what, new((x + .5) / 2, (y + .5) / 2, (z + .5) / 2));
        Put(1, PropsClearTests.Tree, 45, 21, 45);
        Put(2, PropsClearTests.Tree, 41, 20, 45);
        Put(3, PropsClearTests.Tree, 45, 21, 41);
        Put(4, PropsClearTests.Tree, 45, 26, 45);
        Put(5, PropsClearTests.WorldChest, 46, 20, 44);
        props.ItemsIn[new(5)] = 2;
        return props;
    }

    [Fact]
    public async Task Opening_an_arch_takes_the_objects_under_it_by_Clears_rules()
    {
        var props = Objects();
        await Arch("depth=3");
        Assert.Empty(props.Removed);
        var done = await Arch("depth=3", "open=1");
        Assert.Equal(new EntityId(1), Assert.Single(props.Removed));
        Assert.Contains("1 container with items stayed where it is", done.Text);
        Assert.Contains("open=1 confirm", done.Text);
        Assert.Same(f.World.Groups[^1].Options, props.LastOptions); // one undo entry for cells and objects
        Assert.EndsWith(", 1 object", f.Services.HistoryLabels.For(done.JournalId, "Arch"));
        await Arch("depth=3", "open=1", "confirm");
        Assert.Equal([new(1), new(5)], props.Removed);
    }

    [Fact]
    public async Task Without_the_right_to_change_objects_an_open_arch_leaves_them()
    {
        var props = Objects();
        await f.Select(40, 20, 40, 50, 26, 50);
        f.Permissions.Grant(Ada, ShaperNodes.Use);
        f.Settings.Find("builder")!.NoProps = true;
        ShaperRequest request = new(901, "arch", new(Selections.SelectionShape.Cuboid, new(40, 20, 40, 11, 7, 11), 1, []),
            new ShaperArgs().Set("#0", $"{Brick}").Set("radius", 4).Set("height", 5).Set("open", "1").Set("confirm", "1"), RequestFlags.None, 1);
        var done = await f.Pipe.Submit(new(Ada, "builder"), request);
        Assert.True(done.Ok, done.Text);
        Assert.Contains("you can't change objects here", done.Text);
        Assert.Empty(props.Removed);
    }

    [Theory]
    [InlineData("props=no")]
    [InlineData("noprops")]
    [InlineData("mask=solid")]
    public async Task An_open_arch_can_leave_the_objects(string word)
    {
        var props = Objects();
        await Arch("depth=3", "open=1", word);
        Assert.Empty(props.Removed);
    }

    [Fact]
    public async Task The_words_about_objects_are_no_size()
    {
        var props = Objects();
        await f.Select(40, 20, 40, 50, 26, 50);
        Assert.True((await f.Run("arch", $"{Brick}", "open=yes")).Ok);
        var plain = Built();
        f.World.Cells.Clear(); f.World.Written.Clear();
        var done = await f.Run("arch", $"{Brick}", "open=yes", "confirm");
        Assert.True(done.Ok, done.Text);
        Assert.Equal(plain, Built());
        Assert.Contains(new EntityId(5), props.Removed);
        Assert.False((await f.Run("arch", $"{Brick}", "confirm")).Ok); // an arch that opens nothing takes no objects
        // A size after such a word is still the size, with a mask too.
        await Arch("open=yes");
        var sized = Built();
        foreach (string[] words in new[] { new[] { "confirm", "4", "5" }, ["4", "noprops", "5"], ["noprops", "4", "5", "mask=solid"] })
        {
            f.World.Cells.Clear(); f.World.Written.Clear();
            Solid(new(38, 18, 38, 15, 12, 15));
            done = await f.Run("arch", [$"{Brick}", "open=yes", .. words]);
            Assert.True(done.Ok, done.Text);
            Assert.Equal(sized, Built());
        }
    }

    [Fact]
    public async Task A_protected_object_or_a_size_limit_in_the_opening_stops_it()
    {
        await f.Select(40, 20, 40, 50, 26, 50);
        string[] words = [$"{Brick}", "radius=4", "height=5", "open=1"];
        f.Guard.Protected.Add((new(45, 21, 45, 1, 1, 1), new GuardedObject(new(99), "Flame Altar", f.World.CornerOf(new CellPos(45, 21, 45)))));
        Assert.Equal(RefusalCode.Protected, (await f.Run("arch", words)).Code);
        f.Guard.Protected.Clear();
        f.Permissions.Grant(Ada, ShaperNodes.Use);
        f.Settings.Find("builder")!.MaxSelectionCells = 300; // more than the arch's own cells
        ShaperRequest request = new(900, "arch", new(Selections.SelectionShape.Cuboid, new(40, 20, 40, 11, 7, 11), 1, []),
            new ShaperArgs().Set("#0", $"{Brick}").Set("radius", 4).Set("height", 5).Set("open", "1"), RequestFlags.None, 1);
        Assert.Equal(RefusalCode.TooLarge, (await f.Pipe.Submit(new(Ada, "builder"), request)).Code);
        Assert.Empty(f.World.Written);
    }

    private const string CutNote = "The shape reaches past the marked area, so it's cut off at the area's edge.";

    [Theory]
    [InlineData(true, "sphere", "200", "radius=6")]
    [InlineData(true, "sphere", "200", "6")]
    [InlineData(false, "sphere", "200", "radius=3")]
    [InlineData(false, "sphere", "200")]               // as big as the area
    [InlineData(true, "cyl", "200", "radius=3", "height=20")]
    [InlineData(false, "cyl", "200", "radius=3")]
    [InlineData(false, "pyramid", "200", "radius=5")]
    [InlineData(false, "line", "200", "thickness=2")]
    public async Task A_shape_bigger_than_the_marked_area_says_it_was_cut(bool cut, string op, params string[] words)
    {
        await f.Select(40, 20, 40, 50, 26, 50);
        foreach (var flags in new[] { RequestFlags.Preview, RequestFlags.None })
        {
            var answer = await f.RunFlags(op, flags, words);
            Assert.True(answer.Ok, answer.Text);
            if (cut) Assert.EndsWith(" " + CutNote, answer.Text);
            else Assert.DoesNotContain("cut off", answer.Text);
        }
    }

    [Fact]
    public async Task A_round_area_cuts_what_its_box_would_hold()
    {
        CoreSelection.Register(); // the round areas, as the server start does
        await f.Select(40, 20, 40, 50, 26, 50);
        Assert.True((await f.Run("sel", "cylinder")).Ok);
        Assert.EndsWith(CutNote, (await f.RunFlags("pyramid", RequestFlags.Preview, $"{Brick}", "radius=5")).Text);
        Assert.DoesNotContain(CutNote, (await f.RunFlags("pyramid", RequestFlags.Preview, $"{Brick}", "radius=2")).Text);
        Assert.DoesNotContain(CutNote, (await f.RunFlags("pyramid", RequestFlags.Preview, $"{Brick}")).Text); // it asked for no size
    }

    // Cancels the player's request when a piece of its work starts.
    private sealed class CancelAt(string work, Action cancel) : IShaperTasks
    {
        public bool Reached { get; private set; }
        public bool OffTick => false;
        public int Parallelism => 1;
        public Task<T> Run<T>(string name, Func<CancellationToken, T> run, CancellationToken token)
        {
            if (name == work) { Reached = true; cancel(); }
            return InlineShaperTasks.Instance.Run(name, run, token);
        }
    }

    [Fact]
    public async Task A_cancel_while_the_cut_is_looked_up_changes_nothing()
    {
        CoreSelection.Register();
        await f.Select(40, 20, 40, 50, 26, 50);
        Assert.True((await f.Run("sel", "cylinder")).Ok);
        var cancel = new CancelAt("shaper.shape.cut", () =>
        {
            for (uint id = 0; id < 20; id++) f.Pipe.Cancel(ClipboardFixture.Player, id);
        });
        f.Services.Tasks = cancel;
        var answer = await f.Run("pyramid", $"{Brick}", "radius=5");
        Assert.True(cancel.Reached);
        Assert.False(answer.Ok);
        Assert.Empty(f.World.Written);
    }

    [Theory]
    [InlineData(0, 1, false)]
    [InlineData(0, -1, false)]
    [InlineData(1, 0, true)]
    [InlineData(-1, 0, true)]
    public async Task Facing_me_stands_across_the_view(float x, float z, bool turned)
    {
        await Arch("depth=2");
        var plain = Built();
        f.Locator.Aims[ClipboardFixture.Player.Value] = new(x, 0, z);
        await Arch("depth=2", "facing=me");
        Assert.Equal(turned ? Turned(plain) : plain, Built());
    }

    [Theory]
    [InlineData("facing=up")]
    [InlineData("facing=sideways")]
    [InlineData("depth=0")]
    [InlineData("depth=deep")]
    [InlineData("open=maybe")]
    public async Task An_arch_refuses_what_it_can_t_read(string word)
    {
        await f.Select(40, 20, 40, 50, 26, 50);
        var refused = await f.Run("arch", $"{Brick}", "radius=4", "height=5", word);
        Assert.Equal(RefusalCode.BadArguments, refused.Code);
        Assert.Empty(f.World.Written);
    }

    [Theory]
    [InlineData("10,20,10", "30,20,10", 1)]
    [InlineData("10,20,10", "30,20,10", 5)]
    [InlineData("30,20,10", "10,20,10", 5)]
    [InlineData("10,20,10", "10,20,30", 3)]
    [InlineData("10,20,10", "10,40,10", 4)]
    [InlineData("10,40,30", "28,20,-6", 3)]
    [InlineData("-5,20,10", "7,26,-9", 2)]
    [InlineData("4,20,4", "4,20,4", 3)]
    public async Task A_line_runs_from_its_start_to_its_end_as_thick_as_asked_all_the_way(string start, string end, int thickness)
    {
        string[] words = [$"{Brick}", $"thickness={thickness}", "start=" + start, "end=" + end];
        var preview = await f.RunFlags("line", RequestFlags.Preview, words); // nothing is marked
        Assert.True(preview.Ok, preview.Text);
        var done = await f.Run("line", words);
        Assert.True(done.Ok, done.Text);
        Assert.Equal(f.World.Written.Count, preview.Data!.GetInt("cells"));
        ShaperArgs.TryParseCell(start, out var a);
        ShaperArgs.TryParseCell(end, out var z);
        // Both ends, and every cell within half the thickness of the way between them.
        double r = thickness / 2.0;
        int steps = 4 * Math.Max(1, Math.Max(Math.Abs(z.X - a.X), Math.Max(Math.Abs(z.Y - a.Y), Math.Abs(z.Z - a.Z))));
        var wanted = new HashSet<CellPos> { a, z };
        for (int i = 0; i <= steps && thickness > 1; i++)
        {
            double t = i / (double)steps, x = a.X + (z.X - a.X) * t, y = a.Y + (z.Y - a.Y) * t, w = a.Z + (z.Z - a.Z) * t;
            for (int dx = -3; dx <= 3; dx++)
            for (int dy = -3; dy <= 3; dy++)
            for (int dz = -3; dz <= 3; dz++)
            {
                var c = new CellPos((int)Math.Round(x) + dx, (int)Math.Round(y) + dy, (int)Math.Round(w) + dz);
                if (Math.Sqrt((c.X - x) * (c.X - x) + (c.Y - y) * (c.Y - y) + (c.Z - w) * (c.Z - w)) <= r - 1e-6) wanted.Add(c);
            }
        }
        Assert.Subset(Built(), wanted);
        Assert.Equal(CellsOf(Generation.Line(new SCellPos(a.X, a.Y, a.Z), new SCellPos(z.X, z.Y, z.Z), thickness)), Built());
    }

    [Fact]
    public async Task A_line_with_its_own_ends_ignores_the_marked_area()
    {
        await f.Select(100, 20, 100, 104, 24, 104);
        Assert.True((await f.Run("line", $"{Brick}", "start=10,20,10", "end=16,20,10")).Ok);
        Assert.Equal((10, 16, 7), (Built().Min(c => c.X), Built().Max(c => c.X), Built().Count));
        f.World.Written.Clear();
        Assert.True((await f.Run("line", $"{Brick}")).Ok); // and without them it runs between the corners, as before
        Assert.Equal((100, 104), (Built().Min(c => c.X), Built().Max(c => c.X)));
    }

    [Theory]
    [InlineData("start=10,20,10")]
    [InlineData("end=10,20,10")]
    [InlineData("start=10,20,10", "end=there")]
    [InlineData("start=-2000000000,0,0", "end=2000000000,0,0")]
    public async Task A_line_needs_two_ends_it_can_reach(params string[] words)
    {
        await f.Select(100, 20, 100, 104, 24, 104);
        var refused = await f.Run("line", [$"{Brick}", .. words]);
        Assert.Equal(RefusalCode.BadArguments, refused.Code);
        Assert.Empty(f.World.Written);
    }

    [Fact]
    public async Task A_line_past_the_edge_of_the_world_is_refused()
    {
        f.World.Extent = new(0, 0, 0, 100, 100, 100);
        Assert.Equal(RefusalCode.BadArguments, (await f.Run("line", $"{Brick}", "start=90,20,10", "end=110,20,10")).Code);
        Assert.Equal(RefusalCode.BadArguments, (await f.Run("line", $"{Brick}", "thickness=5", "start=1,20,10", "end=20,20,10")).Code);
        Assert.Empty(f.World.Written);
        Assert.True((await f.Run("line", $"{Brick}", "start=90,20,10", "end=99,20,10")).Ok);
    }

    [Fact]
    public async Task A_slanting_line_is_checked_where_it_runs()
    {
        string[] words = [$"{Brick}", "thickness=3", "start=0,20,0", "end=120,60,120"];
        // An altar in a corner of the box around the line, 60 metres from it.
        f.Guard.Protected.Add((new(118, 22, 2, 1, 1, 1), new GuardedObject(new(99), "Flame Altar", f.World.CornerOf(new CellPos(118, 22, 2)))));
        var clear = await f.RunFlags("line", RequestFlags.Preview, words);
        Assert.True(clear.Ok, clear.Text);
        f.Guard.Protected.Add((new(60, 40, 60, 1, 1, 1), new GuardedObject(new(98), "Flame Altar", f.World.CornerOf(new CellPos(60, 40, 60)))));
        Assert.Equal(RefusalCode.Protected, (await f.RunFlags("line", RequestFlags.Preview, words)).Code);
    }

    [Fact]
    public async Task A_groups_size_limit_counts_the_line_not_the_box_around_it()
    {
        f.Permissions.Grant(Ada, ShaperNodes.Use);
        f.Settings.Find("builder")!.MaxSelectionCells = 1000;
        Assert.True((await f.RunAs(Ada, "line", $"{Brick}", "start=0,20,0", "end=15,34,15")).Ok); // 16 cells in a box of 3,840
        Assert.Equal(RefusalCode.TooLarge, (await f.RunAs(Ada, "line", $"{Brick}", "thickness=9", "start=0,20,0", "end=40,20,0")).Code);
        // One as thick as it is long is far more than its length times its cross-section, and too big to plan in one piece.
        f.Settings.EditPartCells = 32_768;
        f.Settings.Find("builder")!.MaxSelectionCells = 24_000;
        string[] fat = [$"{Brick}", "thickness=25", "start=0,40,0", "end=40,40,0"];
        f.World.Written.Clear();
        Assert.Equal(RefusalCode.TooLarge, (await f.RunAs(Ada, "line", fat)).Code);
        Assert.Empty(f.World.Written);
        f.Settings.Find("builder")!.MaxSelectionCells = 30_000;
        Assert.True((await f.RunAs(Ada, "line", fat)).Ok);
        Assert.InRange(f.World.Written.Count, 24_001, 30_000);
        f.Settings.Find("builder")!.MaxSelectionCells = 1000;
        // A thin line from corner to corner of a big box: few cells, but far too many to look through for this group.
        Assert.Equal(RefusalCode.TooLarge, (await f.RunAs(Ada, "line", $"{Brick}", "start=0,20,0", "end=60,80,60")).Code);
    }
}
