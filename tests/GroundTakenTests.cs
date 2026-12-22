using System.Numerics;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>A full chest or an altar keeps the ground it stands on, also when it stands right on top of the area. The guard is the
/// server's own, on objects found the way Kiln finds them.</summary>
public sealed class GroundTakenTests
{
    private static readonly EntityId Ada = new(3), Root = new(5), Chest = new(77), Altar = new(99);
    private const RequestFlags Preview = RequestFlags.Preview;
    private const long Paid = 1_000_000;
    private const double Top = 10; // the ground's top in metres: cell 19 is its highest
    private const double On = Top + .02; // objects hardly ever stand exactly on it

    /// <summary>Objects as Kiln answers: by position with every side of the box counting, by body with the far sides pulled in by a
    /// hair (<see cref="KilnGuardSource"/>).</summary>
    private sealed class Objects : IGuardSource
    {
        public List<(PlacedProp Prop, WorldAabb? Body)> All { get; } = [];
        public List<(string? Name, CellBox Area, CellBox Inside, Func<BaseRight> Right)> AllBases { get; } = [];
        public List<ProtectionZone> ZoneList { get; } = [];
        public int PositionQueries { get; private set; }
        public int BodyQueries { get; private set; }

        public bool Available => true;
        public IEnumerable<(string? Name, CellBox Area, CellBox Inside, Func<BaseRight> Right)> Bases(EntityId player) => AllBases;
        public IEnumerable<EntityId> Altars => [Altar];
        public IReadOnlyList<PlacedProp> Props(CellBox box)
        {
            PositionQueries++;
            var area = new WorldAabb(CornerOf(box.Min), CornerOf(box.End));
            return All.Where(o => area.Intersects(new(o.Prop.Position, o.Prop.Position))).Select(o => o.Prop).ToArray();
        }
        public bool FindsBodies => true;
        public IReadOnlyList<PropGeometry> Overlapping(CellBox box)
        {
            BodyQueries++;
            WorldPosition far = CornerOf(box.End);
            var area = new WorldAabb(CornerOf(box.Min), new(far.X - KilnGuardSource.Hair, far.Y - KilnGuardSource.Hair, far.Z - KilnGuardSource.Hair));
            return All.Where(o => o.Body is { } b && b.Intersects(area)).Select(o => new PropGeometry(o.Prop, null, null, "") { Collider = o.Body }).ToArray();
        }
        public bool MeasuresBodies => true;
        public WorldAabb? Body(EntityId entity) { BodyQueries++; return All.FirstOrDefault(o => o.Prop.Entity == entity).Body; }
        public InventoryContents? Contents(EntityId entity) => entity != Chest ? null : new(entity, true, 0, 1, 1, [],
            [new InventorySlot(new SlotId(1), new ItemId(7), 5, new EntityId(9), 0, null, InventoryCategory.Generic, 0, false, false, false, 0)]);
        public Func<Guid, string>? FamilyOf => null;
        public WorldPosition CornerOf(CellPos c) => new(c.X * .5, c.Y * .5, c.Z * .5);
        public IReadOnlyList<ProtectionZone> Zones => ZoneList;
        public ProtectionZone? DeniedAt(EntityId player, WorldPosition at) => ZoneList.FirstOrDefault(z => z.Contains(at));
    }

    private readonly FakeWorld world = new() { Kept = null };
    private readonly Objects objects = new();
    private readonly FakePermissions perms = new();
    private readonly FakeWater water = new();
    private readonly ShaperServerSettings settings = new();
    private readonly ClipboardStopTests.Bank bank = new() { Stock = Paid };
    private readonly RequestPipeline pipe;
    private uint id;

    public GroundTakenTests()
    {
        CoreSelection.Register();
        pipe = Pipe();
        perms.Grant(Ada, ShaperNodes.Use, ShaperNodes.WaterFill);
        perms.Grant(Root, ShaperNodes.Admin);
        world.CellHistory = water.CellHistory = new FakeCellHistory(world);
        // Ground up to cell 18, and a step of two by two cells on it: its top is at 10 m, and a chest fits on it.
        for (int x = -4; x < 18; x++)
        for (int z = -4; z < 18; z++)
        for (int y = 0; y < 19; y++)
            world.Cells[new(x, y, z)] = Voxel.Of(5, 255);
        foreach (var c in Step) world.Cells[c] = Voxel.Of(5, 255);
    }

    private static readonly CellPos[] Step = [new(4, 19, 4), new(5, 19, 4), new(4, 19, 5), new(5, 19, 5)];

    /// <summary>Around the step, its top layer the step's.</summary>
    private static readonly CellBox Around = new(2, 15, 2, 6, 5, 6);

    private RequestPipeline Pipe(IShaperTasks? tasks = null)
    {
        var registry = new OperationRegistry();
        var services = new ShaperServices(world, new KilnWorldGuard(objects), new FakeLocator(), () => settings, registry) { Water = water, Materials = bank };
        if (tasks is not null) services.Tasks = tasks;
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        return new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());
    }

    private OperationOutcome Run(string line, RequestFlags flags = RequestFlags.None, EntityId? who = null)
    {
        var words = line.Split(' ');
        var p = CommandLine.ShaperCommandLine.Parse(words[1..], words[0], false, out var error) ?? throw new InvalidOperationException(error);
        var by = who ?? Ada;
        return pipe.Submit(new ShaperCaller(by, "p", by.Value, FromCommand: true), new ShaperRequest(++id, p.Op, null, p.Args, p.Flags | flags, 77)).GetAwaiter().GetResult();
    }

    private void Select(CellBox box)
    {
        foreach (var who in new[] { Ada, Root }) pipe.StateOf(who).SetSelection(new CuboidSelection(box));
    }

    /// <summary>An object with its foot in the middle of a cell corner, 0.9 m wide and a metre tall.</summary>
    private void Stand(EntityId what, double x = 2.5, double foot = On, double z = 2.5, bool known = true, double half = .45)
    {
        var at = new WorldPosition(x, foot, z);
        objects.All.Add((new PlacedProp(what, Guid.Empty, what == Altar ? "Prop_FlameAltar" : "Prop_Chest_Wood", at, Quaternion.Identity, Vector3.One, 0u,
            TemplateKind.Prop, PropFlags.Placed), known ? new WorldAabb(new(x - half, foot, z - half), new(x + half, foot + 1, z + half)) : null));
    }

    private void Refused(RefusalCode code, OperationOutcome r)
    {
        Assert.True(!r.Ok && r.Code == code, $"{r.Code}: {r.Text}");
        world.AssertUntouched();
        Assert.Equal(Paid, bank.Stock);
    }

    private static void Went(OperationOutcome r) => Assert.True(r.Ok, $"{r.Code}: {r.Text}");

    private static int Amount(Voxel v) => v.IsBuilding ? 255 : v.Fill;

    private Dictionary<CellPos, Voxel> Now() => world.Cells.Where(c => c.Value.Raw != 0).ToDictionary();

    // The step lost something.
    private bool StepGone() => Step.Any(c => Amount(world.Cells.GetValueOrDefault(c)) < 255);

    // ---- every way to take ground away ----

    /// <summary>What each of them does to an area that ends at the step's top.</summary>
    public static TheoryData<string> Taking => new()
    {
        "excavate props=no", "excavate ground", "set air props=no", "set 5:1,air:50", "replace 5 air", "replace 5 5:1,air:50", "replace 5 water",
        "outline air", "ceiling air", "cyl air", "pyramid air height=5 radius=0", "lower 1", "flatten y=17", "smooth",
        "clearcube 6 height=5 at=5,15,5 props=no", "cut props=no", "move 7 east props=no", "move 3 down props=no",
        "brush dig 2 at=4,17,4", "brush flatten 2 y=16 at=4,17,4",
    };

    [Theory]
    [MemberData(nameof(Taking))]
    public void The_ground_under_a_chest_on_top_of_the_area_stays(string line)
    {
        Select(Around);
        foreach (var what in new[] { Chest, Altar })
        foreach (var (foot, known) in new[] { (On, true), (On, false), (Top, true) })
        {
            objects.All.Clear();
            Stand(what, foot: foot, known: known);
            foreach (var flags in new[] { Preview, RequestFlags.None })
            {
                var r = Run(line, flags);
                Refused(RefusalCode.Protected, r);
                Assert.Contains(what == Altar ? "Flame Altar" : "items in it", r.Text);
                var admin = Run(line, flags, Root);
                Refused(RefusalCode.Protected, admin);
                Assert.Contains("-p", admin.Text);
            }
        }
        Went(Run(line, Preview | RequestFlags.IncludeProtected, Root));
        Went(Run(line, RequestFlags.IncludeProtected, Root));
        Assert.True(StepGone()); // it really was about to go
    }

    [Theory]
    [MemberData(nameof(Taking))]
    public void Without_anything_on_it_the_ground_goes(string line)
    {
        Select(Around);
        Stand(Chest, x: 8, z: 8); // well away
        Went(Run(line, Preview));
        world.AssertUntouched();
        Went(Run(line));
        Assert.True(StepGone());
    }

    [Theory]
    [InlineData("walls air", 4, 15, 4, 6, 5, 6)]
    [InlineData("floor air", 2, 19, 2, 6, 1, 6)]
    [InlineData("stack 1 east air=yes props=no", -3, 15, 2, 6, 5, 6)] // its copy covers the step with the air it holds there
    [InlineData("move 6 east props=no", -3, 15, 2, 6, 5, 6)]
    [InlineData("move 1 up props=no", 2, 12, 2, 6, 7, 6)] // the ground moves up into the step's layer and takes the step's place
    public void The_same_for_those_that_need_another_area(string line, int x, int y, int z, int sx, int sy, int sz)
    {
        Select(new(x, y, z, sx, sy, sz));
        if (line.StartsWith("move 1 up", StringComparison.Ordinal))
        {
            // What comes up there is thinner than what stood there.
            for (int cx = 2; cx < 8; cx++) for (int cz = 2; cz < 8; cz++) world.Cells[new(cx, 18, cz)] = Voxel.Of(5, 140);
        }
        Stand(Chest);
        Refused(RefusalCode.Protected, Run(line, Preview));
        Refused(RefusalCode.Protected, Run(line));
        objects.All.Clear();
        Went(Run(line));
        Assert.True(StepGone());
    }

    [Fact]
    public void A_paste_that_brings_air_takes_the_ground_too()
    {
        Select(new(-3, 15, 2, 6, 5, 6));
        Went(Run("copy props=no"));
        Stand(Chest);
        Refused(RefusalCode.Protected, Run("paste at=2,15,2 air=yes", Preview));
        Refused(RefusalCode.Protected, Run("paste at=2,15,2 air=yes"));
        Went(Run("paste at=2,15,2 merge=yes")); // the same without its air leaves the step
        Assert.False(StepGone());
    }

    [Fact]
    public void A_preview_that_is_kept_is_checked_again_when_it_is_built()
    {
        Select(Around);
        var preview = Run("cut props=no", Preview);
        Went(preview);
        Stand(Chest);
        Refused(RefusalCode.Protected, Run("cut props=no preview.token=" + preview.Data!.Get("preview.token")));
    }

    [Fact]
    public void A_thin_top_the_ground_ends_in_counts_as_ground()
    {
        foreach (var c in Step) world.Cells[c] = Voxel.Of(5, 100);
        Select(Around);
        Stand(Chest);
        Refused(RefusalCode.Protected, Run("overlay air", Preview));
        Refused(RefusalCode.Protected, Run("overlay air"));
        objects.All.Clear();
        Went(Run("overlay air"));
        Assert.True(StepGone());
    }

    // ---- what leaves the ground there ----

    [Theory]
    [InlineData("tapestry 7")]
    [InlineData("replace 5 7")]
    [InlineData("replace 5 200")]
    [InlineData("set 7")]
    [InlineData("set 200")]
    [InlineData("walls 200")]
    [InlineData("overlay 7")]
    [InlineData("masonry 200 floor")]
    [InlineData("cyl 200")]
    [InlineData("arch 200 open=yes")]
    [InlineData("hollow 1")] // it leaves a shell: the top layer stays
    [InlineData("excavate blocks")]
    [InlineData("replace 6 air")]
    [InlineData("brush paint 2 1 7 at=4,17,4")]
    [InlineData("brush add 2 1 7 at=4,17,4")]
    [InlineData("brush replace 2 1 7 from=5 at=4,17,4")]
    public void A_floor_under_a_full_chest_can_be_painted_swapped_and_built_up_to(string line)
    {
        world.Cells[new(7, 18, 7)] = Voxel.Of(200); // something for each of them to do
        world.Cells[new(3, 16, 3)] = Voxel.Of(6, 255);
        world.Cells.Remove(new(4, 18, 5));
        world.Cells.Remove(new(3, 15, 3));
        Select(Around);
        foreach (double foot in new[] { Top, Top + .1 })
        {
            objects.All.Clear();
            Stand(Altar, foot: foot, known: false);
            Went(Run(line, Preview));
            objects.All.Clear();
            Stand(Chest, foot: foot);
            Stand(Altar, x: 2.51, foot: foot); // elsewhere, so its body is looked for again
            var before = Now();
            Went(Run(line, Preview));
            Went(Run(line));
            Assert.False(StepGone());
            Went(Run("undo", Preview)); // and it can go back the same way
            Went(Run("undo"));
            Assert.Equal(before, Now());
            Went(Run("redo"));
            Went(Run("undo"));
        }
    }

    [Fact]
    public void Clearing_beside_the_step_goes_and_clearing_half_of_it_does_not()
    {
        Stand(Chest);
        Select(new(6, 15, 2, 4, 5, 6));
        Went(Run("excavate props=no"));
        Went(Run("undo"));
        world.Written.Clear();
        world.Groups.Clear();
        Select(new(5, 15, 2, 4, 5, 6));
        Refused(RefusalCode.Protected, Run("excavate props=no"));
    }

    [Fact]
    public void Clearing_what_is_already_gone_under_it_goes()
    {
        Stand(Chest);
        foreach (var c in Step) world.Cells.Remove(c); // it hangs in the air
        Select(Around);
        Went(Run("excavate props=no", Preview));
        Went(Run("excavate props=no"));
    }

    /// <summary>What an edit's footprint says it never does (<see cref="OnTop.Never"/>), it never does.</summary>
    [Theory]
    [InlineData("set 7")]
    [InlineData("set 7:1,200:1")]
    [InlineData("walls 7")]
    [InlineData("outline 200")]
    [InlineData("floor 7")]
    [InlineData("ceiling 7")]
    [InlineData("overlay 7")]
    [InlineData("replace 5 7")]
    [InlineData("replace 200 7")]
    [InlineData("replace air 7")]
    [InlineData("raise 2")]
    [InlineData("tapestry 7")]
    [InlineData("masonry 200 solid")]
    [InlineData("masonry 7 walls")]
    [InlineData("masonry 200 floor")]
    [InlineData("sphere 7")]
    [InlineData("cyl 7")]
    [InlineData("arch 7")]
    [InlineData("wedge 7")]
    [InlineData("brush paint 3 1 7 at=5,16,5")]
    [InlineData("brush add 3 1 7 at=5,16,5")]
    [InlineData("brush replace 3 1 7 from=5 at=5,16,5")]
    public void What_says_it_only_paints_or_adds_takes_nothing(string line)
    {
        var random = new Random(9);
        int wrote = 0;
        for (int round = 0; round < 12; round++)
        {
            var f = new GroundTakenTests();
            for (int i = 0; i < 300; i++)
                f.world.Cells[new(random.Next(0, 10), random.Next(12, 22), random.Next(0, 10))] = random.Next(4) switch
                {
                    0 => default,
                    1 => Voxel.Of(200, (byte)random.Next(256)),
                    _ => Voxel.Of(random.Next(2) == 0 ? (byte)5 : (byte)7, (byte)random.Next(256)),
                };
            f.Select(Around);
            f.Stand(Chest, foot: Top); // right on top of it: it would be asked
            var before = f.Now();
            var r = f.Run(line);
            Assert.True(r.Ok || r.Code == RefusalCode.BadArguments && r.Text.Contains("change nothing", StringComparison.Ordinal), $"{r.Code}: {r.Text}");
            foreach (var (cell, now) in f.world.Written)
            {
                wrote++;
                Assert.True(Amount(now) >= Amount(before.GetValueOrDefault(cell)), $"{cell}: {before.GetValueOrDefault(cell)} to {now}");
            }
        }
        Assert.True(wrote > 0);
    }

    // ---- how close it has to stand ----

    [Theory]
    [InlineData(Top - .05, true)] // sunk a little: its body is in the area
    [InlineData(Top, true)]
    [InlineData(Top + .05, true)]
    [InlineData(Top + .24, true)]
    [InlineData(Top + .3, false)] // more than half a cell: it rests on the next one
    [InlineData(Top + .5, false)]
    [InlineData(Top + 1, false)] // on a shelf two cells up
    public void The_gap_between_the_area_and_what_stands_on_it(double foot, bool stops)
    {
        if (foot >= Top + .5)
            foreach (var c in Step)
            {
                world.Cells[new(c.X, 20, c.Z)] = Voxel.Of(200);
                if (foot > Top + .5) world.Cells[new(c.X, 21, c.Z)] = Voxel.Of(200);
            }
        Select(Around);
        foreach (bool known in new[] { true, false })
        {
            objects.All.Clear();
            Stand(Chest, foot: foot, known: known);
            var preview = Run("excavate props=no", Preview);
            Assert.True(preview.Ok != stops, $"{preview.Code}: {preview.Text}");
            if (stops) Refused(RefusalCode.Protected, Run("excavate props=no"));
        }
        if (!stops) Went(Run("excavate props=no"));
    }

    // ---- in parts ----

    // A field too big for one part, with the step's twin far off in the last one.
    private void Field()
    {
        settings.EditPartCells = 32_768;
        for (int x = 0; x < 64; x++)
        for (int z = 0; z < 64; z++)
        for (int y = 10; y < 20; y++)
            world.Cells[new(x, y, z)] = Voxel.Of(5, 255);
        Select(new(0, 10, 0, 64, 10, 64));
    }

    [Theory]
    [InlineData("excavate props=no")]
    [InlineData("set 5:1,air:50")]
    [InlineData("replace 5 air")]
    [InlineData("replace 5 water")]
    public void A_change_in_parts_stops_before_its_first_part(string line)
    {
        Field();
        Stand(Chest, x: 30.5, z: 30.5);
        Refused(RefusalCode.Protected, Run(line, Preview));
        Refused(RefusalCode.Protected, Run(line));
        objects.All.Clear();
        Stand(Chest, x: 30.5, foot: Top + 1, z: 30.5);
        Went(Run(line));
        Assert.True(world.Reads.Count > 0);
    }

    [Theory]
    [InlineData("tapestry 7")]
    [InlineData("replace 5 200")]
    [InlineData("replace 6 air")]
    public void A_change_in_parts_that_leaves_the_ground_goes_and_goes_back(string line)
    {
        Field();
        world.Cells[new(2, 12, 2)] = Voxel.Of(6, 255);
        Stand(Chest, x: 30.5, z: 30.5);
        Went(Run(line, Preview));
        Went(Run(line));
        Went(Run("undo"));
        Went(Run("redo"));
    }

    [Fact]
    public void Ground_that_cannot_be_read_under_it_counts_as_taken()
    {
        Field();
        Stand(Chest, x: 30.5, z: 30.5);
        world.Cells[new(2, 12, 2)] = Voxel.Of(6, 255); // the first part has something to do
        world.OnLoad = box => world.LoadResult = box.End.Z < 61; // only the last part lies that far
        Refused(RefusalCode.Protected, Run("replace 6 air", Preview)); // what is under it would stay, but nobody can tell
    }

    // ---- undo and redo ----

    [Theory]
    [InlineData("set 200", 20)] // a floor, and a chest put on it afterwards
    [InlineData("raise 1", 20)]
    [InlineData("masonry 200 solid", 20)]
    [InlineData("brush add 3 1 7 at=4,18,4", 21)]
    public void An_undo_does_not_take_the_ground_from_under_what_was_put_on_it(string line, int highest)
    {
        // The area reaches just as high as what is built.
        Select(new(2, 18, 2, 6, highest - 17, 6));
        var before = Now();
        Went(Run(line));
        var after = Now();
        Assert.Equal(highest, world.Written.Keys.Max(c => c.Y));
        double foot = (highest + 1) * .5;
        Stand(Chest, x: 2.25, foot: foot, z: 2.25, half: .2);
        foreach (var flags in new[] { Preview, RequestFlags.None })
        {
            var r = Run("undo", flags);
            Assert.Equal(RefusalCode.Protected, r.Code);
            Assert.Contains("stays in your history", r.Text);
        }
        Assert.Equal(after, Now());
        objects.All.Clear();
        Stand(Chest, x: 2.25, foot: foot + .5, z: 2.25, half: .2);
        Went(Run("undo"));
        Assert.Equal(before, Now());
    }

    [Theory]
    [InlineData("set 200", 20)] // a floor right under a chest that stood on a shelf there before
    [InlineData("raise 1", 20)]
    [InlineData("masonry 200 solid", 20)]
    [InlineData("brush add 3 1 7 at=4,18,4", 21)]
    public void An_undo_gives_back_the_ground_that_was_under_what_stood_there_before(string line, int highest)
    {
        Select(new(2, 18, 2, 6, highest - 17, 6));
        double foot = (highest + 1) * .5;
        Stand(Chest, x: 2.25, foot: foot, z: 2.25, half: .2);
        var before = Now();
        Went(Run(line));
        var after = Now();
        Went(Run("undo", Preview));
        Went(Run("undo"));
        Assert.Equal(before, Now());
        Went(Run("redo"));
        Assert.Equal(after, Now());

        // Another one that came since, or the same one somewhere else, keeps it.
        Stand(Altar, x: 2.75, foot: foot, z: 2.75, half: .2);
        Assert.Equal(RefusalCode.Protected, Run("undo").Code);
        objects.All.Clear();
        Stand(Chest, x: 2.75, foot: foot, z: 2.75, half: .2);
        Assert.Equal(RefusalCode.Protected, Run("undo").Code);

        // So does one with its id that is turned, bigger or something else.
        objects.All.Clear();
        Stand(Chest, x: 2.25, foot: foot, z: 2.25, half: .2);
        var (stood, body) = objects.All[0];
        foreach (var other in new[] { stood with { Rotation = Quaternion.CreateFromYawPitchRoll(1, 0, 0) }, stood with { Scale = new(1.5f) },
            stood with { Template = Guid.Parse("5ca77e20-0000-4000-8000-0000000000aa") } })
        {
            objects.All[0] = (other, body);
            Assert.Equal(RefusalCode.Protected, Run("undo").Code);
        }
        Assert.Equal(after, Now());
        objects.All[0] = (stood, body);
        Went(Run("undo"));
        Assert.Equal(before, Now());
    }

    [Theory]
    [InlineData("excavate props=no")]
    [InlineData("lower 1")]
    [InlineData("cut props=no")]
    [InlineData("replace 5 water")]
    [InlineData("brush dig 2 at=4,17,4")]
    public void A_redo_does_not_either(string line)
    {
        Select(Around);
        Went(Run(line));
        Went(Run("undo"));
        var before = Now();
        Stand(Chest);
        foreach (var flags in new[] { Preview, RequestFlags.None }) Assert.Equal(RefusalCode.Protected, Run("redo", flags).Code);
        Assert.Equal(before, Now());
        objects.All.Clear();
        Went(Run("redo"));
        Assert.True(StepGone());
    }

    [Fact]
    public void An_undo_of_what_was_filled_beside_it_goes()
    {
        Stand(Chest);
        Select(new(2, 19, 2, 6, 1, 6));
        Went(Run("replace air 5"));
        Went(Run("undo"));
        Went(Run("redo"));
        // One that filled under it doesn't: the chest came after it.
        objects.All.Clear();
        Stand(Chest, x: 1.5, z: 1.5);
        Assert.Equal(RefusalCode.Protected, Run("undo").Code);
    }

    [Fact]
    public void An_undo_in_parts_knows_every_part()
    {
        Field();
        for (int x = 60; x < 62; x++) for (int z = 60; z < 62; z++) world.Cells.Remove(new(x, 19, z));
        Went(Run("set 200"));
        Stand(Chest, x: 10, z: 10); // that ground was there before
        Went(Run("undo"));
        Went(Run("redo"));
        Stand(Altar, x: 30.5, z: 30.5);
        Assert.Equal(RefusalCode.Protected, Run("undo").Code);
    }

    [Fact]
    public void A_held_strokes_undo_goes_by_its_dabs()
    {
        for (int i = 0; i < 5; i++) Went(Run($"brush add 2 1 7 at={2 + i},19,4 stroke=9"));
        Stand(Chest, x: 2.25, foot: 11, z: 2.25, half: .2);
        Assert.Equal(RefusalCode.Protected, Run("undo").Code);
        objects.All.Clear();
        Went(Run("undo"));
        for (int i = 0; i < 5; i++) Went(Run($"brush paint 2 1 7 at={2 + i},17,4 stroke=10"));
        Stand(Chest);
        Went(Run("undo"));
    }

    // The dab at the chest was refused, so nothing of it is there to take back.
    [Fact]
    public void A_stroke_that_was_stopped_at_a_chest_can_go_back()
    {
        Stand(Chest);
        var before = Now();
        Went(Run("brush dig 2 at=14,17,14 stroke=9"));
        Assert.Equal(RefusalCode.Protected, Run("brush dig 2 at=4,17,4 stroke=9").Code);
        Went(Run("undo", Preview));
        Went(Run("undo"));
        Assert.Equal(before, Now());
        Went(Run("redo"));
    }

    // ---- ground that sinks ----

    // Smoothing moves a little ground at a time. As long as nobody can see it under the chest it goes, but it never adds up to more.
    [Fact]
    public void Smoothing_near_a_chest_goes_until_the_ground_under_it_would_sink()
    {
        settings.Builder.OperationsPerMinute = 0; // no limit
        for (int x = -4; x < 18; x++)
        for (int z = -4; z < 18; z++)
            world.Cells[new(x, 19, z)] = Voxel.Of(5, (byte)(x < 6 ? 255 : 160)); // the chest right beside a shallow dip
        Stand(Chest);
        Select(Around);
        var before = Now();
        Went(Run("smooth", Preview));
        Went(Run("smooth"));
        Assert.True(StepGone()); // it did take a little
        Went(Run("undo"));
        Assert.Equal(before, Now());
        int passes = 0;
        OperationOutcome r;
        while ((r = Run("smooth")).Ok && passes < 100) passes++;
        Assert.True(r.Code == RefusalCode.Protected, $"after {passes}: {r.Code} {r.Text}");
        Assert.InRange(passes, 1, 99);
        Assert.All(Step, c => Assert.InRange(world.Cells[c].Fill, 230, 254));
        for (int i = 0; i < passes; i++) Went(Run("undo"));
        for (int i = 0; i < passes; i++) Went(Run("redo"));
    }

    [Theory]
    [InlineData(240, true)]
    [InlineData(230, true)]
    [InlineData(229, false)]
    [InlineData(100, false)]
    public void An_undo_lets_the_ground_under_a_chest_sink_as_little(int fill, bool goes)
    {
        foreach (var c in Step) world.Cells[c] = Voxel.Of(5, (byte)fill);
        Select(new(4, 19, 4, 2, 1, 2));
        Went(Run("set 7")); // it fills them up
        Stand(Chest);
        var r = Run("undo");
        Assert.True(r.Ok == goes, $"{r.Code}: {r.Text}");
        if (goes) Assert.Equal(fill, world.Cells[Step[0]].Fill);
    }

    // ---- releasing a kept area ----

    private const int Chunk = 32; // cells along a kept chunk's edge: 16 m

    private void Keep(params CellPos[] chunks)
    {
        foreach (var c in chunks) pipe.Services.Kept.Record(new(c.X * Chunk, c.Y * Chunk, c.Z * Chunk, 4, 4, 4), Ada.Value);
        foreach (var who in new[] { Ada, Root }) Went(Run("kept", who: who));
    }

    // That ground goes back at the next restart: the same as an edit that takes it.
    [Theory]
    [InlineData(8, 5, true)] // in it
    [InlineData(8, 16, true)] // right on top of it
    [InlineData(8, 16.2, true)]
    [InlineData(16.2, 5, true)] // half over its side
    [InlineData(16.2, 16, true)]
    [InlineData(8, 16.4, false)] // it stands on the next cell up
    [InlineData(8, 30, false)]
    [InlineData(17, 5, false)] // beside it
    [InlineData(17, 16, false)]
    public void A_release_keeps_the_ground_under_a_full_chest(double x, double foot, bool stops)
    {
        foreach (var what in new[] { Chest, Altar })
        {
            Keep(new CellPos(0, 0, 0));
            Select(new(2, 2, 2, 2, 2, 2)); // any of it: whole chunks go
            objects.All.Clear();
            Stand(what, x, foot, 8);
            foreach (var flags in new[] { Preview, RequestFlags.None })
            {
                if (!stops) continue;
                foreach (var (line, who) in new[] { ("release 1", Ada), ("release 1", Root), ("release selection", Root) })
                {
                    var r = Run(line, flags, who);
                    Assert.Equal(RefusalCode.Protected, r.Code);
                    Assert.Contains(what == Altar ? "Flame Altar" : "items in it", r.Text);
                    Assert.Equal(who == Root, r.Text.Contains("-p", StringComparison.Ordinal));
                }
            }
            Assert.Empty(world.Released);
            var (by, include) = stops ? (Root, RequestFlags.IncludeProtected) : (Ada, RequestFlags.None);
            Went(Run("release 1", Preview | include, by));
            Went(Run("release 1", include, by));
            Assert.Single(world.Released);
            world.Released.Clear();
        }
    }

    [Fact]
    public void A_release_by_selection_goes_with_the_chest_only_when_an_admin_says_so()
    {
        Keep(new CellPos(0, 0, 0));
        Select(new(2, 2, 2, 2, 2, 2));
        Stand(Chest, 8, 5, 8);
        Assert.Equal(RefusalCode.Protected, Run("release selection", who: Root).Code);
        Went(Run("release selection", RequestFlags.IncludeProtected, Root));
        Assert.Single(world.Released);
    }

    // Kiln's own boxes are only written into the save; no object stands there. An empty chest keeps nothing either.
    [Fact]
    public void A_release_goes_where_no_altar_and_no_full_chest_stands()
    {
        Keep(new CellPos(0, 0, 0));
        Stand(new EntityId(500), 8, 5, 8);
        Went(Run("release 1", Preview));
        Went(Run("release 1"));
        Assert.Single(world.Released);
    }

    [Fact]
    public void A_chest_over_two_chunks_counts_once()
    {
        Keep(new CellPos(0, 0, 0), new(1, 0, 0), new(0, 0, 1)); // an L: two boxes
        Stand(Chest, 8, 5, 16);
        int before = objects.PositionQueries, bodies = objects.BodyQueries;
        var r = Run("release 1");
        Assert.Equal((before + 1, bodies + 1), (objects.PositionQueries, objects.BodyQueries)); // one search for the whole area
        Assert.Equal(RefusalCode.Protected, r.Code);
        Assert.DoesNotContain("more", r.Text);
        Assert.Empty(world.Released);
    }

    // ---- what a refusal and a check cost ----

    [Theory]
    [InlineData("excavate props=no")]
    [InlineData("cut props=no")]
    [InlineData("replace 5 water")]
    public void A_refusal_gives_the_turn_back(string line)
    {
        settings.Builder.OperationsPerMinute = 1;
        Select(Around);
        Stand(Chest);
        for (int i = 0; i < 3; i++) Refused(RefusalCode.Protected, Run(line));
        objects.All.Clear();
        Went(Run(line));
        Assert.Equal(RefusalCode.RateLimited, Run(line).Code);
    }

    [Fact]
    public void An_edit_asks_for_the_objects_once_and_a_dab_measures_none()
    {
        Select(Around);
        Stand(Chest);
        int measured = objects.BodyQueries;
        foreach (string line in new[] { "excavate props=no", "tapestry 7", "cut props=no", "replace 5 water" })
        {
            int before = objects.PositionQueries;
            Run(line, Preview);
            Assert.Equal((before + 1, measured + 1), (objects.PositionQueries, objects.BodyQueries)); // the chest, once for all of them
        }
        foreach (string kind in new[] { "dig", "smooth", "flatten", "add" })
        {
            int before = objects.PositionQueries, bodies = objects.BodyQueries;
            Run($"brush {kind} 2 1 7 at=4,17,4 stroke=3");
            Assert.Equal((before + 1, bodies), (objects.PositionQueries, objects.BodyQueries));
        }
    }

    // ---- whatever is asked ----

    [Fact]
    public void Whatever_is_cleared_the_ground_under_a_chest_stays()
    {
        var random = new Random(5);
        int went = 0, stopped = 0;
        for (int round = 0; round < 300; round++)
        {
            var f = new GroundTakenTests();
            for (int i = 0; i < 6; i++) // hollows and bumps
            {
                CellPos from = new(random.Next(0, 10), random.Next(12, 24), random.Next(0, 10));
                for (int x = 0; x < 3; x++) for (int z = 0; z < 3; z++) for (int y = 0; y < 3; y++)
                    if (i % 2 == 0) f.world.Cells.Remove(new(from.X + x, from.Y + y, from.Z + z));
                    else f.world.Cells[new(from.X + x, from.Y + y, from.Z + z)] = Voxel.Of(5, (byte)random.Next(1, 256));
            }
            double foot = random.Next(14, 26) * .5 + (random.Next(3) == 0 ? random.NextDouble() * .5 : 0);
            double half = .1 + random.NextDouble() * .7;
            f.Stand(Chest, x: random.Next(0, 60) * .1, foot: foot, z: random.Next(0, 60) * .1, half: half);
            var chest = f.objects.All[0];
            var body = chest.Body!;
            int top = random.Next(3) == 0 ? random.Next(14, 26) : (int)Math.Floor(foot * 2);
            var box = new CellBox(random.Next(-2, 8), top - 4, random.Next(-2, 8), random.Next(1, 9), 4, random.Next(1, 9));
            f.Select(box);
            var before = f.Now();
            string line = random.Next(2) == 0 ? "excavate props=no" : "excavate ground";
            var preview = f.Run(line, Preview);
            var r = f.Run(line);
            Assert.Equal((preview.Ok, preview.Code), (r.Ok, r.Code));
            if (!r.Ok) f.world.AssertUntouched();

            // What the rule says, worked out cell by cell.
            WorldPosition low = f.objects.CornerOf(box.Min), high = f.objects.CornerOf(box.End);
            var at = chest.Prop.Position;
            const double hair = KilnGuardSource.Hair;
            bool inside = body.Intersects(new(low, new(high.X - hair, high.Y - hair, high.Z - hair))) ||
                at.X >= low.X && at.X <= high.X && at.Z >= low.Z && at.Z <= high.Z && at.Y >= low.Y && at.Y < high.Y - hair;
            bool under = false;
            if (!inside && foot >= high.Y - hair && foot < high.Y + .25)
                for (int x = box.X; x < box.End.X; x++)
                for (int z = box.Z; z < box.End.Z; z++)
                    under |= x * .5 < body.Max.X - hair && (x + 1) * .5 > body.Min.X + hair && z * .5 < body.Max.Z - hair && (z + 1) * .5 > body.Min.Z + hair &&
                        before.GetValueOrDefault(new(x, box.End.Y - 1, z)) is { IsAir: false };
            if (r.Code == RefusalCode.BadArguments && !inside && !under) continue; // nothing there to clear
            Assert.True(r.Ok == !(inside || under), $"round {round}: {r.Code} {r.Text}, inside {inside}, under {under}, foot {foot}, box {box}");
            if (r.Ok) went++;
            else stopped++;
        }
        Assert.True(went > 30 && stopped > 15, $"{went} went, {stopped} stopped");
    }
}
