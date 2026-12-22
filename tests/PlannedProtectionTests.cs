using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Path looks for the ground far above and below its curve, and Fill hole looks through a box as wide and deep as its
/// radius. Bases, zones and protected objects there count when the cells that change reach them, not before.</summary>
public sealed class PlannedProtectionTests
{
    private static readonly EntityId Ada = new(3), Root = new(5), Altar = new(99), Chest = new(77);
    private const RequestFlags Preview = RequestFlags.Preview;
    private const long Paid = 1_000_000;
    private const string Path = "path 7 depth=2", Hole = "fill 7 7 5 pos=8,20,8";

    private readonly FakeWorld world = new() { Kept = null };
    private readonly FakeGuard guard = new();
    private readonly FakePermissions perms = new();
    private readonly ShaperServerSettings settings = new() { RequireMaterials = true };
    private readonly ClipboardStopTests.Bank bank = new() { Stock = Paid };
    private readonly RequestPipeline pipe;
    private uint id;

    public PlannedProtectionTests()
    {
        CoreSelection.Register();
        var registry = new OperationRegistry();
        var services = new ShaperServices(world, guard, new FakeLocator(), () => settings, registry) { Materials = bank };
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());
        perms.Grant(Ada, ShaperNodes.Use);
        perms.Grant(Root, ShaperNodes.Admin);
        world.CellHistory = new FakeCellHistory(world);
        // Ground up to 19 with a cellar deep in it, a pit two by two and three deep, and room to walk a path along z = 0.
        for (int x = -6; x < 24; x++)
        for (int z = -6; z < 16; z++)
        for (int y = 0; y < 20; y++)
            world.Cells[new(x, y, z)] = Voxel.Of(5, 255);
        for (int x = 6; x < 12; x++)
        for (int z = -2; z < 12; z++)
        for (int y = 6; y < 10; y++)
            world.Cells.Remove(new(x, y, z));
        foreach (var c in Pit) world.Cells.Remove(c);
        Went(Run("sel curve flat"));
        Went(Run("sel curve flat", who: Root));
        Curve("curve width=3", "curve add 0 20 0", "curve add 16 20 0");
    }

    private static readonly CellPos[] Pit = [.. from x in new[] { 8, 9 } from z in new[] { 8, 9 } from y in new[] { 17, 18, 19 } select new CellPos(x, y, z)];

    private void Curve(params string[] lines)
    {
        foreach (var who in new[] { Ada, Root })
        foreach (string line in lines) Went(Run(line, who: who));
    }

    private OperationOutcome Run(string line, RequestFlags flags = RequestFlags.None, EntityId? who = null)
    {
        var words = line.Split(' ');
        var p = CommandLine.ShaperCommandLine.Parse(words[1..], words[0], false, out var error) ?? throw new InvalidOperationException(error);
        var by = who ?? Ada;
        return pipe.Submit(new ShaperCaller(by, "p", by.Value, FromCommand: true), new ShaperRequest(++id, p.Op, null, p.Args, p.Flags | flags, 77)).GetAwaiter().GetResult();
    }

    private void Put(EntityId what, int x, int y, int z, bool measured = true)
    {
        var at = new WorldPosition(x * .5 + .25, y * .5, z * .5 + .25);
        guard.Protected.Add((new CellBox(x, y, z, 1, 1, 1), new GuardedObject(what, what == Altar ? "Flame Altar" : "Chest with items in it", at)
        {
            Extent = measured ? new WorldAabb(new(at.X - .5, at.Y, at.Z - .5), new(at.X + .5, at.Y + 1, at.Z + .5)) : null,
        }));
    }

    private void Base(CellBox area) => guard.Found("Bob's base", area, mine: false);

    private void Refused(RefusalCode code, OperationOutcome r)
    {
        Assert.True(!r.Ok && r.Code == code, $"{r.Code}: {r.Text}");
        world.AssertUntouched();
        Assert.Equal(Paid, bank.Stock);
    }

    private static void Went(OperationOutcome r) => Assert.True(r.Ok, $"{r.Code}: {r.Text}");

    // ---- far from what changes ----

    [Theory]
    [InlineData(Path)]
    [InlineData(Hole)]
    public void What_is_in_the_searched_range_and_out_of_reach_does_not_stop_it(string line)
    {
        // In the cellar under it, in a tower over the path, and (for the pit) in the corner of the box.
        Put(Chest, 9, 6, 1);
        Put(Altar, 9, 34, 1);
        Put(Altar, 9, 6, 9);
        guard.Zones.Add(("The zone \"Crypt\"", new CellBox(4, 4, -4, 10, 8, 18)));
        guard.Zones.Add(("The zone \"Nest\"", new CellBox(0, 30, -4, 20, 8, 18)));
        Base(new(4, 4, -4, 10, 8, 18));
        Base(new(0, 30, -4, 20, 8, 18));
        if (line == Hole)
        {
            Put(Chest, 14, 16, 14);
            Base(new(3, 15, 3, 2, 5, 2));
        }
        Went(Run(line, Preview));
        Went(Run(line));
        Assert.NotEmpty(world.Written);
        Assert.All(world.Written.Keys, c => Assert.InRange(c.Y, 17, 19));
        Assert.True(bank.Stock < Paid);
        // Kiln itself goes on refusing any write in a base: none of these cells is near one.
        Assert.False(world.Groups[^1].Options.Flags.HasFlag(BuildFlags.InBases));
        settings.RequireMaterials = false; // there is no undo while materials are paid for
        Went(Run("undo", Preview));
        Went(Run("undo"));
        Went(Run("redo"));
    }

    // ---- where cells do change ----

    public static TheoryData<string, int, int, int> Reached => new()
    {
        { Path, 9, 20, 0 }, // standing on it
        { Path, 9, 20, 1 }, // on its side
        { Path, 9, 16, 0 }, // right under it
        { Hole, 8, 17, 8 }, // on the pit's floor
        { Hole, 11, 20, 8 }, // on its brim
        { Hole, 8, 15, 8 }, // under its floor
    };

    [Theory]
    [MemberData(nameof(Reached))]
    public void A_chest_or_an_altar_the_change_reaches_stops_it_and_costs_nothing(string line, int x, int y, int z)
    {
        settings.Builder.OperationsPerMinute = settings.Admin.OperationsPerMinute = 1;
        foreach (var what in new[] { Chest, Altar })
        foreach (bool measured in new[] { true, false })
        {
            guard.Protected.Clear();
            Put(what, x, y, z, measured);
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
        Went(Run(line, RequestFlags.IncludeProtected, Root)); // the turn came back each time
    }

    [Theory]
    [InlineData(Path)]
    [InlineData(Hole)]
    public void A_base_or_a_zone_the_change_reaches_stops_it(string line)
    {
        foreach (var flags in new[] { Preview, RequestFlags.None })
        {
            guard.Zones.Add(("The zone \"Lawn\"", new CellBox(0, 20, -6, 20, 4, 20))); // right over the highest cell that changes
            Refused(RefusalCode.Protected, Run(line, flags));
            guard.Zones.Clear();
            Base(new(0, 20, -6, 20, 4, 20));
            Refused(RefusalCode.Base, Run(line, flags));
            guard.Bases.Clear();
        }
        Went(Run(line));
    }

    [Theory]
    [InlineData(Path)]
    [InlineData(Hole)]
    public void Own_bases_only_asks_for_the_cells_that_change(string line)
    {
        perms.Grant(Ada, ShaperNodes.Bases);
        settings.Builder.OwnBasesOnly = true;
        guard.Bases.Add(new TouchedBase("Ada's base", new CellBox(-6, 15, -6, 12, 8, 24), true, ""));
        Refused(RefusalCode.OutsideOwnBases, Run(line, Preview));
        Refused(RefusalCode.OutsideOwnBases, Run(line));
        guard.Bases.Clear();
        guard.Bases.Add(new TouchedBase("Ada's base", new CellBox(-6, 15, -6, 40, 8, 24), true, "")); // not as tall as the search
        Went(Run(line, Preview));
        Went(Run(line));
        Assert.True(world.Groups[^1].Options.Flags.HasFlag(BuildFlags.InBases));
    }

    [Fact]
    public void What_a_path_clears_above_it_counts()
    {
        for (int x = 8; x < 11; x++) for (int z = -1; z < 2; z++) world.Cells[new(x, 24, z)] = Voxel.Of(200); // a canopy
        Put(Chest, 9, 25, 0);
        Went(Run(Path, Preview));
        Refused(RefusalCode.Protected, Run(Path + " clear=6", Preview));
        Refused(RefusalCode.Protected, Run(Path + " clear=6"));
        guard.Protected.Clear();
        Went(Run(Path + " clear=6"));
        Assert.True(world.Cells[new(9, 24, 0)].IsAir);
    }

    // ---- the edge of the world ----

    [Fact]
    public void The_range_a_path_searches_may_reach_past_the_top_and_the_bottom_of_the_world()
    {
        world.Extent = new CellBox(-6, 0, -6, 30, 40, 22); // the search alone is taller
        Went(Run(Path, Preview));
        Went(Run(Path));
        Assert.All(world.Written.Keys, c => Assert.InRange(c.Y, 18, 19));
        world.Written.Clear();
        world.Groups.Clear();
        bank.Stock = Paid;
        world.Extent = new CellBox(1, 0, -6, 23, 40, 22); // its own side is past the edge
        Refused(RefusalCode.BadArguments, Run(Path, Preview));
        Refused(RefusalCode.BadArguments, Run(Path));
    }

    [Fact]
    public void A_hole_past_the_side_of_the_world_stays_refused()
    {
        world.Extent = new CellBox(5, 0, -6, 30, 40, 22);
        Refused(RefusalCode.BadArguments, Run(Hole, Preview));
        Refused(RefusalCode.BadArguments, Run(Hole));
    }

    [Fact]
    public void A_path_too_long_to_plan_at_once_says_so_and_changes_nothing()
    {
        Curve("curve add 16 20 9000", "curve add 9000 20 9000");
        world.Reads.Clear();
        foreach (var flags in new[] { Preview, RequestFlags.None })
        {
            var r = Run(Path, flags);
            Refused(RefusalCode.TooLarge, r);
            Assert.Contains("one piece", r.Text);
        }
        Assert.Empty(world.Reads);
    }

    // ---- things that come later ----

    [Theory]
    [InlineData(Path)]
    [InlineData(Hole)]
    public void What_arrives_after_the_preview_stops_it_and_what_arrives_after_the_change_its_undo(string line)
    {
        Went(Run(line, Preview));
        Put(Altar, 8, 20, line == Path ? 0 : 8);
        Refused(RefusalCode.Protected, Run(line));
        guard.Protected.Clear();
        Went(Run(line));
        settings.RequireMaterials = false; // there is no undo while materials are paid for
        Put(Altar, 8, 20, line == Path ? 0 : 8);
        Assert.Equal(RefusalCode.Protected, Run("undo").Code);
        guard.Protected.Clear();
        Went(Run("undo"));
    }

    // ---- where the check runs ----

    [Theory]
    [InlineData(Path)]
    [InlineData(Hole)]
    public async Task The_cells_are_gathered_off_the_tick_and_asked_about_on_it(string line)
    {
        using var tick = new TickThread();
        var tasks = new PoolTasks();
        pipe.Services.Tasks = tasks;
        int before = guard.ProtectedCalls;
        var words = line.Split(' ');
        var p = CommandLine.ShaperCommandLine.Parse(words[1..], words[0], false, out _)!;
        Went(await tick.Run(() => pipe.Submit(new ShaperCaller(Ada, "p", 3, true), new ShaperRequest(500, p.Op, null, p.Args, p.Flags, 77))));
        Assert.Equal(before + 1, guard.ProtectedCalls);
        Assert.Contains("shaper.reach", tasks.Runs.Select(r => r.Name));
        Assert.All(tasks.Runs, r => Assert.NotEqual(tick.ThreadId, r.Thread));
    }

    // ---- whatever is asked ----

    [Fact]
    public void Whatever_is_asked_nothing_changes_at_a_base_a_zone_or_an_altar()
    {
        var random = new Random(23);
        int went = 0, stopped = 0;
        for (int round = 0; round < 240; round++)
        {
            var f = new PlannedProtectionTests();
            for (int i = 0; i < 8; i++) // hollows, bumps and roofs
            {
                CellPos from = new(random.Next(-4, 18), random.Next(4, 36), random.Next(-4, 12)), size = new(random.Next(1, 6), random.Next(1, 6), random.Next(1, 6));
                for (int x = 0; x < size.X; x++)
                for (int z = 0; z < size.Z; z++)
                for (int y = 0; y < size.Y; y++)
                    if (i % 2 == 0) f.world.Cells.Remove(new(from.X + x, from.Y + y, from.Z + z));
                    else f.world.Cells[new(from.X + x, from.Y + y, from.Z + z)] = Voxel.Of(5, (byte)random.Next(1, 256));
            }
            bool path = round % 2 == 0;
            var area = path ? new CellBox(random.Next(-2, 16), random.Next(8, 34), random.Next(-5, 5), 2, 3, 2)
                : new CellBox(random.Next(3, 14), random.Next(12, 22), random.Next(3, 14), 2, 3, 2);
            int kind = random.Next(3);
            if (kind == 0)
            {
                f.Base(area);
                area = FakeGuard.Around(area); // Kiln takes the row that touches it for the base too
            }
            else if (kind == 1) f.guard.Zones.Add(("The zone \"Lawn\"", area));
            else
            {
                f.Put(Altar, area.X, area.Y, area.Z);
                area = new CellBox(area.X, area.Y, area.Z, 1, 2, 1); // its body
            }
            string line = path ? $"path 7 depth={random.Next(1, 4)} clear={random.Next(0, 9)} search={random.Next(1, 25)}"
                : $"fill 7 {random.Next(1, 7)} {random.Next(1, 7)} pos={random.Next(6, 11)},{random.Next(17, 21)},{random.Next(6, 11)}";
            var preview = f.Run(line, Preview);
            var r = f.Run(line);
            Assert.Equal((preview.Ok, preview.Code), (r.Ok, r.Code));
            if (r.Ok) went++;
            else
            {
                f.world.AssertUntouched();
                Assert.Equal(Paid, f.bank.Stock);
                if (r.Code is RefusalCode.Base or RefusalCode.Protected) stopped++;
            }
            Assert.DoesNotContain(f.world.Written.Keys, area.Contains);
        }
        Assert.True(went > 30 && stopped > 12, $"{went} went, {stopped} stopped");
    }
}
