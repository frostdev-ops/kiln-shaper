using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Core;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;
using CellBox = Kiln.CellBox;
using CellPos = Kiln.CellPos;
using CoreCell = KilnShaper.Core.Cell;
using CorePos = KilnShaper.Core.CellPos;

namespace KilnShaper.Tests;

/// <summary>Raise, Lower and Level get a box far taller than the ground the player marked. Bases, zones and protected objects in it
/// count when the cells that change reach them: not in the cellar under a garden, but right under its ground.</summary>
public sealed class GroundProtectionTests
{
    private static readonly EntityId Ada = new(3), Root = new(5), Altar = new(99), Chest = new(77);

    /// <summary>What the panel sends for a garden of 12 x 12 cells marked at 18 to 20.</summary>
    private static readonly CellBox Tall = new(0, 2, 0, 12, 36, 12);
    private const string Garden = "18,20";

    private readonly FakeWorld world = new() { Kept = null };
    private readonly FakeGuard guard = new();
    private readonly FakePermissions perms = new();
    private readonly ShaperServerSettings settings = new();
    private readonly RequestPipeline pipe;
    private uint nextId = 1;

    public GroundProtectionTests()
    {
        CoreSelection.Register();
        pipe = Pipe(guard);
        perms.Grant(Ada, ShaperNodes.Use);
        perms.Grant(Root, ShaperNodes.Admin);
        world.CellHistory = new FakeCellHistory(world);
        // Ground up to 19, with a bump and a hollow so that Level has something to do, and a cellar in it.
        for (int x = -2; x < 14; x++)
        for (int z = -2; z < 14; z++)
        for (int y = 0; y < 20; y++)
            world.Cells[new(x, y, z)] = Voxel.Of(5, 255);
        world.Cells[new(2, 20, 2)] = world.Cells[new(2, 21, 2)] = Voxel.Of(5, 255);
        world.Cells.Remove(new(9, 19, 9));
        world.Cells.Remove(new(9, 18, 9));
        for (int x = 4; x < 8; x++)
        for (int z = 4; z < 8; z++)
        for (int y = 4; y < 8; y++)
            world.Cells.Remove(new(x, y, z));
    }

    private RequestPipeline Pipe(IWorldGuard by, IShaperTasks? tasks = null, IShaperWorld? on = null)
    {
        var registry = new OperationRegistry();
        var services = new ShaperServices(on ?? world, by, new FakeLocator(), () => settings, registry);
        if (tasks is not null) services.Tasks = tasks;
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        return new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());
    }

    private ShaperRequest Request(string op, RequestFlags flags = RequestFlags.None, string? marked = Garden)
    {
        var args = new ShaperArgs();
        if (op == "flatten") args.Set("y", 19);
        if (op is "raise" or "lower") args.Set(ShaperToolIds.Cells, 1);
        if (marked is not null && op is not ("undo" or "redo")) args.Set(ShaperToolIds.Marked, marked);
        return new ShaperRequest(nextId++, op, op is "undo" or "redo" ? null : new CuboidSelection(Tall).ToWire(), args, flags);
    }

    private OperationOutcome Run(string op, RequestFlags flags = RequestFlags.None, EntityId? who = null, string? marked = Garden) =>
        pipe.Submit(new ShaperCaller(who ?? Ada, "p", (who ?? Ada).Value), Request(op, flags, marked)).GetAwaiter().GetResult();

    private const RequestFlags Preview = RequestFlags.Preview;

    private void Put(EntityId id, int x, int y, int z)
    {
        var at = new WorldPosition(x * .5, y * .5, z * .5);
        guard.Protected.Add((new CellBox(x, y, z, 1, 1, 1), new GuardedObject(id, id == Altar ? "Flame Altar" : "Chest with items in it", at)
        {
            Extent = new WorldAabb(new(at.X - .5, at.Y - .5, at.Z - .5), new(at.X + .5, at.Y + .5, at.Z + .5)),
        }));
    }

    private void Base(int y, int height, bool own = false, int width = 12) =>
        guard.Found("Bob's base", new CellBox(0, y, 0, width, height, 12), own);

    private void Refused(RefusalCode code, OperationOutcome r)
    {
        Assert.True(!r.Ok && r.Code == code, $"{r.Code}: {r.Text}");
        world.AssertUntouched();
    }

    private static void Went(OperationOutcome r) => Assert.True(r.Ok, r.Text);

    // ---- far below and above ----

    [Theory]
    [InlineData("raise")]
    [InlineData("lower")]
    [InlineData("flatten")]
    public void What_is_far_below_or_above_the_ground_that_changes_does_not_stop_it(string op)
    {
        Put(Chest, 5, 4, 5); // in the cellar
        Put(Altar, 5, 34, 5); // in a tower
        guard.Zones.Add(("The zone \"Crypt\"", new CellBox(0, 2, 0, 12, 8, 12)));
        guard.Zones.Add(("The zone \"Nest\"", new CellBox(0, 30, 0, 12, 8, 12)));
        Base(2, 8);
        Base(30, 8);

        Went(Run(op, Preview));
        Went(Run(op));

        Assert.NotEmpty(world.Written);
        Assert.All(world.Written.Keys, c => Assert.InRange(c.Y, 17, 23));
        // Kiln itself goes on refusing any write in a base: none of these cells is near one.
        Assert.False(world.Groups[^1].Options.Flags.HasFlag(BuildFlags.InBases));

        // A command that doesn't say which ground it means still answers for its whole area.
        world.Written.Clear();
        world.Groups.Clear();
        guard.Bases.Clear();
        Refused(RefusalCode.Protected, Run(op, marked: null));
        guard.Protected.Clear();
        Refused(RefusalCode.Protected, Run(op, marked: null));
        guard.Zones.Clear();
        Base(2, 8);
        Refused(RefusalCode.Base, Run(op, marked: null));
    }

    // ---- where cells do change ----

    [Theory]
    [InlineData("raise", 2, 17, 2)] // right under the ground: the cells that change don't touch it, its body is too near
    [InlineData("lower", 2, 17, 2)]
    [InlineData("flatten", 2, 17, 2)]
    [InlineData("raise", 2, 22, 2)] // standing on it
    [InlineData("lower", 2, 22, 2)]
    [InlineData("flatten", 2, 22, 2)]
    public void An_altar_or_a_chest_at_the_ground_that_changes_stops_it(string op, int x, int y, int z)
    {
        foreach (var what in new[] { Altar, Chest })
        {
            guard.Protected.Clear();
            Put(what, x, y, z);
            foreach (var flags in new[] { Preview, RequestFlags.None })
            {
                Refused(RefusalCode.Protected, Run(op, flags));
                var admin = Run(op, flags, Root);
                Refused(RefusalCode.Protected, admin);
                Assert.Contains("Include protected", admin.Text);
            }
        }
    }

    [Theory]
    [InlineData("raise", 22)]
    [InlineData("lower", 16)]
    [InlineData("flatten", 21)]
    public void A_zone_or_a_strangers_base_at_the_ground_that_changes_stops_it(string op, int y)
    {
        foreach (var flags in new[] { Preview, RequestFlags.None })
        {
            guard.Zones.Add(("The zone \"Lawn\"", new CellBox(0, y, 0, 12, 2, 12)));
            Refused(RefusalCode.Protected, Run(op, flags));
            guard.Zones.Clear();
            Base(y, 2);
            Refused(RefusalCode.Base, Run(op, flags));
            guard.Bases.Clear();
        }
        Went(Run(op));
    }

    [Fact]
    public void Kiln_hears_of_a_base_only_when_the_change_is_at_one()
    {
        perms.Grant(Ada, ShaperNodes.Bases);
        Base(2, 8, own: true);
        Went(Run("raise"));
        Assert.False(world.Groups[^1].Options.Flags.HasFlag(BuildFlags.InBases));
        // It begins right over the highest cell that changes, 22: Kiln counts a side that touches.
        guard.Bases.Clear();
        Went(Run("undo"));
        Base(23, 8, own: true);
        Went(Run("raise"));
        Assert.True(world.Groups[^1].Options.Flags.HasFlag(BuildFlags.InBases));
    }

    [Fact]
    public void Own_bases_only_asks_for_the_cells_that_change()
    {
        perms.Grant(Ada, ShaperNodes.Bases);
        settings.Builder.OwnBasesOnly = true;
        Base(14, 12, own: true, width: 6);
        Refused(RefusalCode.OutsideOwnBases, Run("raise", Preview));
        Refused(RefusalCode.OutsideOwnBases, Run("raise"));
        guard.Bases.Clear();
        Base(14, 12, own: true); // not as tall as the box
        Went(Run("raise", Preview));
        Went(Run("raise"));
    }

    // ---- the heights come from the player's game ----

    [Theory]
    [InlineData("raise", "4,7", false)] // the cellar's own floor
    [InlineData("lower", "4,7", false)]
    [InlineData("flatten", "4,7", false)]
    [InlineData("flatten", "-2000000000,2000000000", false)] // all of it
    [InlineData("raise", "-2000000000,2000000000", true)] // the first ground from the top
    [InlineData("raise", "30,31", true)]
    [InlineData("lower", "-9,-9", null)]
    [InlineData("raise", "0,0", null)]
    public void Made_up_heights_move_the_change_and_the_check_with_it(string op, string marked, bool? allowed)
    {
        Put(Chest, 5, 4, 5);
        var preview = Run(op, Preview, marked: marked);
        var r = Run(op, marked: marked);
        Assert.Equal((preview.Ok, preview.Code), (r.Ok, r.Code));
        if (allowed is { } expected) Assert.Equal(expected, r.Ok);
        if (!r.Ok) world.AssertUntouched();
        Assert.DoesNotContain(world.Written.Keys, c => Math.Abs(c.X - 5) <= 3 && Math.Abs(c.Y - 4) <= 3 && Math.Abs(c.Z - 5) <= 3);
    }

    [Theory]
    [InlineData("")]
    [InlineData("18")]
    [InlineData("20,18")]
    [InlineData("18,20,22")]
    [InlineData("low,high")]
    [InlineData("99999999999,99999999999")]
    public void Heights_that_are_none_change_nothing(string marked)
    {
        foreach (string op in new[] { "raise", "lower", "flatten" }) Refused(RefusalCode.BadArguments, Run(op, marked: marked));
    }

    [Fact]
    public void Whatever_is_asked_nothing_changes_at_a_base_a_zone_or_an_altar()
    {
        var random = new Random(11);
        int went = 0, stopped = 0;
        for (int round = 0; round < 150; round++)
        {
            var f = new GroundProtectionTests();
            for (int i = 0; i < 8; i++) // hollows, bumps and roofs
            {
                CellPos from = new(random.Next(0, 10), random.Next(2, 34), random.Next(0, 10)), size = new(random.Next(1, 6), random.Next(1, 6), random.Next(1, 6));
                for (int x = 0; x < size.X; x++)
                for (int z = 0; z < size.Z; z++)
                for (int y = 0; y < size.Y; y++)
                    if (i % 2 == 0) f.world.Cells.Remove(new(from.X + x, from.Y + y, from.Z + z));
                    else f.world.Cells[new(from.X + x, from.Y + y, from.Z + z)] = Voxel.Of(5, (byte)random.Next(1, 256));
            }
            var area = new CellBox(random.Next(0, 10), random.Next(2, 34), random.Next(0, 10), 2, 3, 2);
            int around = 1;
            if (round % 3 == 0) f.guard.Found("Bob's base", area, mine: false);
            else if (round % 3 == 1) f.guard.Zones.Add(("The zone \"Lawn\"", area));
            else
            {
                area = new CellBox(area.X, area.Y, area.Z, 1, 1, 1);
                f.Put(Altar, area.X, area.Y, area.Z);
                around = 3; // its body and the metre around it
            }
            string op = new[] { "raise", "lower", "flatten" }[random.Next(3)];
            int low = random.Next(0, 38);
            string marked = $"{low},{low + random.Next(0, 6)}";
            var preview = f.Run(op, Preview, marked: marked);
            var r = f.Run(op, marked: marked);
            Assert.Equal((preview.Ok, preview.Code), (r.Ok, r.Code));
            if (r.Ok) went++;
            else if (r.Code is RefusalCode.Base or RefusalCode.Protected) stopped++;
            if (!r.Ok) f.world.AssertUntouched();
            Assert.DoesNotContain(f.world.Written.Keys, c => c.X >= area.X - around && c.X < area.X + area.SizeX + around &&
                c.Y >= area.Y - around && c.Y < area.Y + area.SizeY + around && c.Z >= area.Z - around && c.Z < area.Z + area.SizeZ + around);
        }
        Assert.True(went > 20 && stopped > 20, $"{went} went, {stopped} stopped");
    }

    // ---- things that come later ----

    [Fact]
    public async Task What_arrives_after_the_preview_or_while_it_is_worked_out_still_stops_it()
    {
        Went(Run("raise", Preview));
        Put(Altar, 2, 22, 2);
        Refused(RefusalCode.Protected, Run("raise"));
        guard.Protected.Clear();

        Went(Run("raise", Preview));
        guard.Zones.Add(("The zone \"Lawn\"", new CellBox(0, 20, 0, 2, 2, 2)));
        Refused(RefusalCode.Protected, Run("raise"));
        guard.Zones.Clear();
        Base(20, 4);
        Refused(RefusalCode.Base, Run("raise"));
        guard.Bases.Clear();

        var loads = new TaskCompletionSource();
        world.LoadTurn = loads.Task;
        var running = pipe.Submit(new ShaperCaller(Ada, "p"), Request("raise"));
        Assert.False(running.IsCompleted);
        Put(Altar, 2, 22, 2);
        loads.SetResult();
        Refused(RefusalCode.Protected, await running);
    }

    // ---- what a refusal costs ----

    [Fact]
    public void A_refused_change_gives_the_turn_back()
    {
        settings.Builder.OperationsPerMinute = 1;
        Put(Altar, 2, 22, 2);
        for (int i = 0; i < 3; i++) Refused(RefusalCode.Protected, Run("raise"));
        guard.Protected.Clear();
        Went(Run("raise"));
        Assert.Equal(RefusalCode.RateLimited, Run("raise").Code);
    }

    // ---- nobody to ask about the plan ----

    [Theory]
    [InlineData("raise")]
    [InlineData("lower")]
    [InlineData("flatten")]
    public void Without_a_check_of_the_plan_the_whole_area_is_checked(string op)
    {
        Assert.True(pipe.Services.Registry.TryGet(op, out var operation));
        var request = Request(op);
        var ctx = new OperationContext(new ShaperCaller(Ada, "p"), request, pipe.StateOf(Ada), world, pipe.Grant(Ada), new CuboidSelection(Tall),
            null, null, default, pipe.Services);
        Assert.Equal(Tall, operation.Footprint(ctx, out var refusal).Box);
        Assert.Null(refusal);
        ctx.PlanCheck = (_, _) => null;
        Assert.Null(operation.Footprint(ctx, out refusal).Box);
        Assert.Null(refusal);
    }

    // ---- undo and redo ----

    [Theory]
    [InlineData("raise")]
    [InlineData("lower")]
    [InlineData("flatten")]
    public void Undo_and_redo_go_by_the_same_cells(string op)
    {
        Put(Chest, 5, 4, 5);
        var before = world.Cells.Where(c => c.Value.Raw != 0).ToDictionary();
        Went(Run(op));
        var after = world.Cells.Where(c => c.Value.Raw != 0).ToDictionary();
        // Since then: an altar in the tower and somebody's base over the garden.
        Put(Altar, 5, 34, 5);
        Base(30, 8);
        Went(Run("undo", Preview));
        Went(Run("undo"));
        Assert.Equal(before, world.Cells.Where(c => c.Value.Raw != 0).ToDictionary());
        Went(Run("redo"));
        Assert.Equal(after, world.Cells.Where(c => c.Value.Raw != 0).ToDictionary());

        void Stays(RefusalCode code)
        {
            foreach (var flags in new[] { Preview, RequestFlags.None })
            {
                var r = Run("undo", flags);
                Assert.Equal(code, r.Code);
                Assert.Contains("stays in your history", r.Text);
            }
            Assert.Equal(after, world.Cells.Where(c => c.Value.Raw != 0).ToDictionary());
        }
        Put(Chest, 2, 22, 2); // on the ground that changed
        Stays(RefusalCode.Protected);
        guard.Protected.Clear();
        guard.Zones.Add(("The zone \"Lawn\"", new CellBox(0, 16, 0, 12, 8, 12)));
        Stays(RefusalCode.Protected);
        guard.Zones.Clear();
        Base(16, 8);
        Stays(RefusalCode.Base);
        guard.Bases.Clear();
        Went(Run("undo"));
    }

    [Fact]
    public void An_admin_who_includes_protected_things_may_and_undoes_it_without_saying_so_again()
    {
        Put(Altar, 2, 22, 2);
        guard.Zones.Add(("The zone \"Lawn\"", new CellBox(0, 18, 0, 12, 4, 12)));
        Refused(RefusalCode.Protected, Run("raise", who: Root));
        Refused(RefusalCode.NoPermission, Run("raise", RequestFlags.IncludeProtected));
        Went(Run("raise", Preview | RequestFlags.IncludeProtected, Root));
        Went(Run("raise", RequestFlags.IncludeProtected, Root));
        Went(Run("undo", who: Root));
    }

    // ---- what the save keeps ----

    [Fact]
    public void Only_the_chunks_that_change_count_as_the_players()
    {
        Went(Run("raise"));
        // The box reaches into the chunk above; nothing changes there.
        Assert.Equal(1, pipe.Services.Kept.Chunks);
    }

    // ---- where the check runs ----

    /// <summary>Notes the thread of each question.</summary>
    private sealed class Asked(FakeGuard guard, List<int> threads) : IWorldGuard
    {
        public IReadOnlyList<TouchedBase> BasesTouching(EntityId player, CellBox box)
        {
            threads.Add(Environment.CurrentManagedThreadId);
            return guard.BasesTouching(player, box);
        }

        public IReadOnlyList<GuardedObject> ProtectedIn(CellBox box)
        {
            threads.Add(Environment.CurrentManagedThreadId);
            return guard.ProtectedIn(box);
        }
    }

    [Fact]
    public async Task The_check_is_on_the_tick_after_the_plan_and_before_the_first_write()
    {
        using var tick = new TickThread();
        var tasks = new PoolTasks();
        var threads = new List<int>();
        var paced = Pipe(new Asked(guard, threads), tasks);
        int askedBeforeWriting = 0;
        world.PatchCells = false;
        world.BeforeWrite = _ => { if (askedBeforeWriting == 0) askedBeforeWriting = threads.Count; };
        Went(await tick.Run(() => paced.Submit(new ShaperCaller(Ada, "p"), Request("raise"))));
        Assert.Equal(2, askedBeforeWriting); // bases and objects, once each
        Assert.All(threads, t => Assert.Equal(tick.ThreadId, t));
        Assert.Contains("shaper.reach", tasks.Runs.Select(r => r.Name)); // looking at every cell isn't the tick's work
        Assert.All(tasks.Runs, r => Assert.NotEqual(tick.ThreadId, r.Thread));
    }

    // ---- the cells themselves ----

    [Fact]
    public void A_plans_cells_answer_as_one_cell_at_a_time_would()
    {
        var random = new Random(7);
        var bounds = new CellBox(-10, -10, -10, 24, 40, 24);
        for (int round = 0; round < 30; round++)
        {
            var changes = Enumerable.Range(0, 60).Select(_ => new CellChange(
                new CorePos(random.Next(-8, 10), random.Next(-6, 24), random.Next(-8, 10)), CoreCell.Air, CoreCell.Of(5))).ToList();
            using var plan = KernelPlan.From(changes, bounds);
            var cells = ChangedCells.Of(plan, bounds, TestContext.Current.CancellationToken);
            Assert.Equal(plan.Count, cells.CellCount);
            Assert.All(plan.Changes(), c => Assert.True(cells.Contains(c.Position)));
            var held = new List<CellPos>();
            for (int z = -10; z < 14; z++)
            for (int y = -10; y < 30; y++)
            for (int x = -10; x < 14; x++)
                if (cells.Contains(new(x, y, z)))
                {
                    held.Add(new(x, y, z));
                    // Changed itself, or between two of its column that are.
                    var column = changes.Where(c => c.Position.X == x && c.Position.Z == z).Select(c => c.Position.Y).ToArray();
                    Assert.InRange(y, column.Min(), column.Max());
                }
            var footprint = new OperationFootprint(bounds, cells.CellCount) { Scope = new FootprintScope(cells, 1) };
            for (int i = 0; i < 200; i++)
            {
                var area = new CellBox(random.Next(-14, 14), random.Next(-14, 32), random.Next(-14, 14), random.Next(1, 9), random.Next(1, 9), random.Next(1, 9));
                bool near = held.Any(c => c.X >= area.X - 1 && c.X <= area.End.X && c.Y >= area.Y - 1 && c.Y <= area.End.Y && c.Z >= area.Z - 1 && c.Z <= area.End.Z) &&
                    BoxMath.Overlaps(area, bounds);
                Assert.Equal(near, FootprintReach.For(footprint)!.Reaches(area));
                Assert.Equal(near, FootprintReach.For(footprint)!.Within(area) is not null);
            }
        }
    }

    [Fact]
    public void A_question_about_a_whole_base_costs_a_look_a_column_and_one_too_big_counts_as_reached()
    {
        var bounds = new CellBox(0, 0, 0, 300, 300, 300);
        using var plan = KernelPlan.From(Enumerable.Range(0, 300 * 300).Select(i => new CellChange(new CorePos(i % 300, 200, i / 300), CoreCell.Air, CoreCell.Of(5))).ToList(), bounds);
        var footprint = new OperationFootprint(bounds, plan.Count) { Scope = new FootprintScope(ChangedCells.Of(plan, bounds, TestContext.Current.CancellationToken), 1) };
        var reach = FootprintReach.For(footprint)!;
        Assert.False(reach.Reaches(new CellBox(0, 0, 0, 300, 199, 300)));
        Assert.True(reach.Reaches(new CellBox(0, 0, 0, 300, 200, 300))); // the border
        Assert.InRange(reach.Tested, 0, 300 * 300);
        Assert.False(reach.OutOfBudget);

        var spent = FootprintReach.For(footprint, budget: 100)!;
        Assert.True(spent.Reaches(new CellBox(0, 199, 0, 300, 1, 300)));
        Assert.True(spent.OutOfBudget);
    }

    // ---- a move's two places ----

    private static readonly CellBox Floor = new(0, 18, 0, 6, 2, 6); // moved 40 up: 58 and 59

    private OperationOutcome MoveUp(RequestFlags flags = RequestFlags.None, EntityId? who = null)
    {
        var parsed = CommandLine.ShaperCommandLine.Parse(["40", "up", "props=no"], "move", false, out _)!;
        return pipe.Submit(new ShaperCaller(who ?? Ada, "p", (who ?? Ada).Value),
            new ShaperRequest(nextId++, "move", new CuboidSelection(Floor).ToWire(), parsed.Args, flags)).GetAwaiter().GetResult();
    }

    [Fact]
    public void What_lies_between_the_two_places_of_a_move_does_not_stop_it_or_its_undo()
    {
        Put(Altar, 3, 35, 3);
        Put(Chest, 3, 52, 3); // a metre and more of room is left under the new place
        guard.Zones.Add(("The zone \"Nest\"", new CellBox(0, 30, 0, 12, 8, 12)));
        Base(24, 28);

        Went(MoveUp(Preview));
        Went(MoveUp());
        Assert.Equal(Voxel.Of(5, 255), world.Cells[new(3, 58, 3)]);
        Assert.Equal(default, world.Cells.GetValueOrDefault(new(3, 18, 3)));

        Went(Run("undo"));
        Assert.Equal(Voxel.Of(5, 255), world.Cells[new(3, 18, 3)]);
    }

    [Theory]
    [InlineData(18)]
    [InlineData(20)] // it stands on what goes
    [InlineData(57)]
    [InlineData(59)]
    public void What_lies_at_either_place_of_a_move_still_stops_it(int y)
    {
        Put(Altar, 3, y, 3);
        Refused(RefusalCode.Protected, MoveUp());
        guard.Protected.Clear();

        if (y == 20) return; // a base and a zone only count where the move works
        Base(y == 57 ? 50 : y - 3, y == 57 ? 9 : 5);
        Refused(RefusalCode.Base, MoveUp());
        guard.Bases.Clear();

        guard.Zones.Add(("The zone \"Nest\"", new CellBox(0, y, 0, 12, 2, 12)));
        Refused(RefusalCode.Protected, MoveUp());
    }

    [Fact]
    public void A_moves_two_places_are_reached_cell_for_cell()
    {
        var random = new Random(11);
        CellBox Some() => new(random.Next(-12, 12), random.Next(-12, 12), random.Next(-12, 12), random.Next(1, 7), random.Next(1, 7), random.Next(1, 7));
        int apart = 0;
        for (int round = 0; round < 40; round++)
        {
            CellBox old = Some(), moved = new(old.X + random.Next(-12, 12), old.Y + random.Next(-12, 12), old.Z + random.Next(-12, 12), old.SizeX, old.SizeY, old.SizeZ);
            if (TwoPlaces.Of(old, moved) is not { } places) continue;
            apart++;
            Assert.Equal(BoxMath.Union(old, moved), places.Bounds);
            var footprint = new OperationFootprint(places.Bounds, places.CellCount) { Scope = new FootprintScope(places, 1) };
            var slow = new OperationFootprint(places.Bounds, places.CellCount) { Scope = new FootprintScope(new Looked(places), 1) };
            for (int i = 0; i < 100; i++)
            {
                var area = Some();
                foreach (int sides in new[] { 0, 1 })
                {
                    Assert.Equal(FootprintReach.For(slow, sides: sides)!.Reaches(area), FootprintReach.For(footprint, sides: sides)!.Reaches(area));
                    Assert.Equal(FootprintReach.For(slow, sides: sides)!.Reaches(area, written: true), FootprintReach.For(footprint, sides: sides)!.Reaches(area, written: true));
                    Assert.Equal(FootprintReach.For(slow, sides: sides)!.Within(area), FootprintReach.For(footprint, sides: sides)!.Within(area));
                }
            }
        }
        Assert.InRange(apart, 20, 40);
        Assert.Null(TwoPlaces.Of(new(0, 0, 0, 4, 4, 4), new(4, 0, 0, 4, 4, 4))); // side by side
        Assert.Null(TwoPlaces.Of(new(0, 0, 0, 4, 4, 4), new(0, 0, 2, 4, 4, 4)));
    }

    /// <summary>The same cells, looked at one by one.</summary>
    private sealed class Looked(ISelection s) : ISelection
    {
        public SelectionShape Shape => s.Shape;
        public CellBox Bounds => s.Bounds;
        public long CellCount => s.CellCount;
        public bool Contains(CellPos cell) => s.Contains(cell);
        public ISelection Expand(ShaperFace face, int cells) => throw new NotSupportedException();
        public ISelection Contract(ShaperFace face, int cells) => throw new NotSupportedException();
        public ISelection Shift(CellPos delta) => throw new NotSupportedException();
        public SelectionWire ToWire() => throw new NotSupportedException();
    }
}
