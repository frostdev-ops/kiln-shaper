using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using KilnShaper.Tools;
using Xunit;

namespace KilnShaper.Tests;

public sealed class ReplaceWaterTests
{
    private readonly EntityId player = new(3);
    private readonly FakeWorld world = new() { OccupancyFromVoxel = true };
    private readonly FakeWater water = new();
    private readonly FakeGuard guard = new();
    private readonly FakePermissions permissions = new();
    private readonly FakeReplies replies = new();
    private readonly ShaperServerSettings settings = new();
    private RequestPipeline? pipeline;
    private uint id;
    private Action? onTick;
    private Func<Task>? waitTick;
    private IShaperTasks tasks = InlineShaperTasks.Instance;

    private RequestPipeline Pipe()
    {
        if (pipeline is not null) return pipeline;
        permissions.Grant(player, ShaperNodes.Use);
        var registry = new OperationRegistry();
        var services = new ShaperServices(world, guard, new FakeLocator(), () => settings, registry) { Water = water, Tasks = tasks };
        registry.Discover(services);
        return pipeline = new RequestPipeline(services, new ShaperPolicy(permissions, () => settings), replies,
            nextTick: () => { world.Tick++; onTick?.Invoke(); return waitTick?.Invoke() ?? Task.CompletedTask; });
    }

    private Task<OperationOutcome> Run(string op, params string[] words)
    {
        var parsed = KilnShaper.CommandLine.ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new Exception(error);
        return Pipe().Submit(new ShaperCaller(player, "p", 0, true), new ShaperRequest(++id, parsed.Op, null, parsed.Args, parsed.Flags | (words.Contains("preview=yes") ? RequestFlags.Preview : RequestFlags.None), 1));
    }

    private async Task Select(string end = "2,23,1")
    {
        Assert.True((await Run("pos1", "0,0,0")).Ok);
        Assert.True((await Run("pos2", end)).Ok);
    }

    private void AllowWater() => permissions.Grant(player, ShaperNodes.WaterFill);
    private void Put(int x, int y, int z = 0, byte material = 5) => world.Cells[new(x, y, z)] = Voxel.Of(material, 255);
    private static IEnumerable<CellPos> Cells(CellBox b)
    {
        for (int z = b.Z; z < b.Z + b.SizeZ; z++)
        for (int y = b.Y; y < b.Y + b.SizeY; y++)
        for (int x = b.X; x < b.X + b.SizeX; x++) yield return new(x, y, z);
    }

    [Fact]
    public async Task Replace_water_needs_water_permission_and_normal_replace_access()
    {
        await Select(); Put(0, 4);
        Assert.Equal(RefusalCode.NoPermission, (await Run("replace", "5", "water")).Code);
        Assert.Empty(world.ChunkWrites); Assert.Empty(water.Begins);
        AllowWater();
        Assert.True((await Run("replace", "5", "water")).Ok);
        Assert.Single(world.Groups);
    }

    [Fact]
    public async Task Only_matched_cells_are_cut_and_poured_caves_and_other_materials_stay_out()
    {
        await Select(); AllowWater();
        Put(0, 10); Put(0, 11); Put(0, 14); Put(1, 1); Put(1, 2); Put(1, 10, material: 6);
        var matched = world.Cells.Where(p => p.Value.Material == 5).Select(p => p.Key).ToHashSet();
        water.Answer = (_, b, _) => new(true, "", b.Count, 0, b.SizeX * b.SizeZ, 0);
        var result = await Run("replace", "5", "water");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(matched.OrderBy(p => p.Y).ThenBy(p => p.X), water.Calls.SelectMany(c => Cells(c.Box)).OrderBy(p => p.Y).ThenBy(p => p.X));
        Assert.All(matched, p => Assert.True(world.Cells[p].IsAir));
        Assert.Equal((byte)6, world.Cells[new(1, 10, 0)].Material);
        Assert.Equal(5, result.CellsChanged);
        Assert.Contains("Replaced 5 cells of", result.Text);
        Assert.Contains("with water (about 5 cells of water poured)", result.Text);
        Assert.Contains("Water flows", result.Text);
        Assert.Single(world.Groups); Assert.Equal(1, world.Groups[0].Commits);
        Assert.Equal(77, result.JournalId);
        Assert.True(water.Calls.Zip(water.Calls.Skip(1)).All(p => p.First.Box.Y <= p.Second.Box.Y));
    }

    [Fact]
    public async Task One_undo_restores_the_cut_and_removes_water_and_redo_repeats_both()
    {
        world.CellHistory = water.CellHistory = new FakeCellHistory(world);
        water.Answer = (_, b, _) => new(true, "", b.Count, 0, b.SizeX, 0);
        await Select(); AllowWater(); Put(0, 10); Put(1, 2);
        var result = await Run("replace", "5", "water");
        Assert.True(result.Ok, result.Text);
        Assert.Same(world.Groups[0].Options, Assert.Single(water.Begins).SharedOptions);
        Assert.Equal(0, water.Commits); // the outer terrain group alone commits
        Assert.Equal(1, (await Run("history")).Data!.GetInt("undo.total"));
        Assert.Equal(2, world.CellHistory.Water.Values.Sum());
        Assert.True((await Run("undo")).Ok);
        Assert.Equal(Voxel.Of(5, 255), world.Cells[new(0, 10, 0)]);
        Assert.Equal(Voxel.Of(5, 255), world.Cells[new(1, 2, 0)]);
        Assert.Equal(0, world.CellHistory.Water.Values.Sum());
        Assert.True((await Run("redo")).Ok);
        Assert.True(world.Cells[new(0, 10, 0)].IsAir);
        Assert.Equal(2, world.CellHistory.Water.Values.Sum());
    }

    [Fact]
    public async Task Undo_and_redo_of_water_ask_about_the_row_beside_it_too()
    {
        world.CellHistory = water.CellHistory = new FakeCellHistory(world);
        water.Answer = (_, b, _) => new(true, "", b.Count, 0, b.SizeX, 0);
        permissions.Grant(player, ShaperNodes.Bases);
        guard.WaterSides = 1;
        await Select("0,0,0"); AllowWater(); Put(0, 0);
        CellBox near = new(2, 0, 0, 8, 8, 8), farther = new(3, 0, 0, 8, 8, 8);
        guard.Found("Bob's base", near, mine: false);
        Assert.Equal(RefusalCode.Base, (await Run("replace", "5", "water")).Code);
        Assert.Empty(world.ChunkWrites);
        guard.Bases.Clear();
        guard.Found("Bob's base", farther, mine: false);
        Assert.True((await Run("replace", "5", "water")).Ok);
        foreach (string step in new[] { "undo", "redo" })
        {
            guard.Bases.Clear();
            guard.Found("Bob's base", near, mine: false); // founded since
            var r = await Run(step);
            Assert.Equal(RefusalCode.Base, r.Code);
            Assert.Contains("Bob's base", r.Text);
            guard.Bases.Clear();
            guard.Found("Bob's base", farther, mine: false);
            r = await Run(step);
            Assert.True(r.Ok, r.Text);
        }
    }

    [Fact]
    public async Task Panel_arguments_and_mask_are_honored()
    {
        await Select(); AllowWater(); Put(0, 0); Put(1, 0, material: 6);
        var result = await Run("replace", "from=5", "material=WaTeR", "mask=solid");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(new CellBox(0, 0, 0, 1, 1, 1), Assert.Single(water.Calls).Box);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Protected_objects_and_foreign_bases_refuse_before_cut(bool protection)
    {
        await Select(); AllowWater(); Put(0, 0);
        if (protection) guard.Protected.Add((new(0, 0, 0, 1, 1, 1), new(new(9), "Flame Altar", default)));
        else { permissions.Grant(player, ShaperNodes.Bases); guard.Bases.Add(new("Base", new(0, 0, 0, 3, 24, 2), false, "Not your base.")); }
        var result = await Run("replace", "5", "water");
        Assert.False(result.Ok); Assert.Equal(protection ? RefusalCode.Protected : RefusalCode.Base, result.Code);
        Assert.Empty(world.ChunkWrites); Assert.Empty(water.Begins);
    }

    [Fact]
    public async Task Water_group_limits_and_unavailability_refuse_before_cutting()
    {
        await Select(); AllowWater(); Put(0, 0); Put(1, 0);
        settings.Builder.WaterColumnsPerEdit = 1;
        Assert.Equal(RefusalCode.TooLarge, (await Run("replace", "5", "water")).Code);
        settings.Builder.WaterColumnsPerEdit = 0; settings.Builder.WaterMaxHeight = 8;
        Assert.Equal(RefusalCode.TooLarge, (await Run("replace", "5", "water")).Code);
        settings.Builder.WaterMaxHeight = 0; water.Available = false;
        Assert.Equal(RefusalCode.Unavailable, (await Run("replace", "5", "water")).Code);
        Assert.Empty(world.ChunkWrites); Assert.Empty(water.Begins);
    }

    [Fact]
    public async Task Undo_off_asks_for_confirmation_before_the_cut()
    {
        settings.HistoryEntries = 0;
        await Select(); AllowWater(); Put(0, 0);
        var result = await Run("replace", "5", "water", "-t");
        Assert.True(result.Ok, result.Text);
        Assert.Contains("/sh replace 5 water -t confirm", result.Text);
        Assert.Empty(world.ChunkWrites); Assert.Empty(water.Begins);
        Assert.True((await Run("replace", "5", "water", "-t", "confirm")).Ok);
        Assert.True(Assert.Single(water.Begins).Temporary);
    }

    [Fact]
    public async Task A_large_replace_reads_and_writes_in_parts_on_one_entry()
    {
        settings.EditPartCells = 32_768;
        await Select("129,7,129"); AllowWater();
        Put(0, 1); Put(129, 1, 129);
        var result = await Run("replace", "5", "water");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(2, result.CellsChanged); Assert.Single(world.Groups);
        Assert.All(world.Reads, b => Assert.True(b.Count <= 32_768));
        Assert.Equal(2, water.Calls.Sum(c => c.Box.Count));
    }

    [Fact]
    public async Task Cancel_during_the_pour_restores_terrain_but_keeps_poured_water_in_the_entry()
    {
        world.CellHistory = water.CellHistory = new FakeCellHistory(world);
        water.Answer = (_, b, _) => new(true, "", b.Count, 0, b.SizeX, 0);
        await Select(); AllowWater(); Put(0, 0); Put(1, 20);
        var gate = water.Gate = new TaskCompletionSource();
        var running = Run("replace", "5", "water");
        Assert.False(running.IsCompleted);
        Assert.True(Pipe().Cancel(player, 0));
        Assert.Equal(0, world.Groups[0].Commits); // never close while the water call holds its lease
        gate.SetResult();
        var result = await running;
        Assert.False(result.Ok); Assert.Contains("Stopped", result.Text);
        Assert.Equal("Stopped. The ground is back as it was. The water already poured stays (about 1 cell of water). Undo takes back what's still there.", result.Text);
        Assert.Equal(Voxel.Of(5, 255), world.Cells[new(0, 0, 0)]);
        Assert.Equal(Voxel.Of(5, 255), world.Cells[new(1, 20, 0)]);
        Assert.Single(water.Calls); Assert.Single(world.Groups); Assert.Equal(1, world.Groups[0].Commits);
        Assert.Equal(1, world.CellHistory.Water.Values.Sum());
        Assert.Equal(1, (await Run("history")).Data!.GetInt("undo.total"));
        Assert.True((await Run("undo")).Ok);
        Assert.Equal(0, world.CellHistory.Water.Values.Sum());
        Assert.Equal(Voxel.Of(5, 255), world.Cells[new(0, 0, 0)]);
    }

    [Fact]
    public async Task Cancel_during_the_cut_restores_terrain_without_pouring()
    {
        settings.EditChunksPerTick = 1;
        await Select("64,0,0"); AllowWater(); Put(0, 0); Put(64, 0);
        onTick = () => { if (world.ChunkWrites.Count > 0) Pipe().Cancel(player, 0); };
        var result = await Run("replace", "5", "water");
        Assert.False(result.Ok); Assert.Empty(water.Calls);
        Assert.Equal(Voxel.Of(5, 255), world.Cells[new(0, 0, 0)]);
        Assert.Equal(Voxel.Of(5, 255), world.Cells[new(64, 0, 0)]);
    }

    [Theory]
    [InlineData(64)]
    [InlineData(0)] // Kiln drops a step at once where undo is off
    public async Task A_native_writer_fault_after_a_partial_cut_uses_the_journal_to_put_it_back(int steps)
    {
        settings.HistoryEntries = steps;
        world.CellHistory = new FakeCellHistory(world);
        await Select(); AllowWater(); Put(0, 0); Put(1, 0);
        bool first = true;
        world.BeforeWrite = _ =>
        {
            if (!first) return;
            first = false;
            var p = new CellPos(0, 0, 0);
            world.CellHistory.Write(world.Groups[0].Options, p, world.Cells[p], default);
            world.Cells[p] = default;
            throw new BuildException("native writer failed after one block");
        };
        var result = await Run("replace", "5", "water", "confirm");
        Assert.False(result.Ok);
        Assert.Empty(water.Calls);
        Assert.Equal(Voxel.Of(5, 255), world.Cells[new(0, 0, 0)]);
        Assert.Equal(Voxel.Of(5, 255), world.Cells[new(1, 0, 0)]);
        Assert.Single(world.UndoneEntries);
        Assert.Contains("ground is back", result.Text);
        Assert.Equal(steps, world.Depths[^1].Entries);
    }

    [Fact]
    public async Task Memory_that_runs_out_halfway_through_the_cut_puts_the_ground_back()
    {
        settings.EditChunksPerTick = 1;
        world.CellHistory = new FakeCellHistory(world);
        await Select("64,0,0"); AllowWater(); Put(0, 0); Put(64, 0);
        world.BeforeWrite = b => { if (b.Contains(new CellPos(64, 0, 0))) { world.BeforeWrite = null; throw new OutOfMemoryException(); } };
        var result = await Run("replace", "5", "water");
        Assert.False(result.Ok);
        Assert.Empty(water.Calls);
        Assert.Contains("ground is back", result.Text);
        Assert.Equal(Voxel.Of(5, 255), world.Cells[new(0, 0, 0)]);
        Assert.Equal(Voxel.Of(5, 255), world.Cells[new(64, 0, 0)]);
        Assert.Null(world.BeforeWrite); // it did run out
    }

    [Theory]
    [InlineData(64)]
    [InlineData(0)] // it is put back all the same
    public async Task A_replace_that_gets_too_big_for_the_memory_puts_the_ground_back_and_says_why(int steps)
    {
        settings.HistoryEntries = steps;
        settings.EditPartCells = 32_768;
        await Select("129,7,129"); AllowWater();
        Put(0, 1); Put(20, 1); Put(129, 1, 129);
        Share.BlueprintMemory.Allowed.Value = 100; // Kiln keeps all 21 cells from the first to the second
        var result = await Run("replace", "5", "water", "confirm");
        Assert.False(result.Ok);
        Assert.Equal("The server ran out of memory. The ground is back as it was. No water was poured.", result.Text);
        Assert.Empty(water.Calls);
        Assert.Equal(Voxel.Of(5, 255), world.Cells[new(0, 1, 0)]);
        Assert.Equal(Voxel.Of(5, 255), world.Cells[new(20, 1, 0)]);
    }

    [Fact]
    public async Task Cells_changed_since_planning_are_never_poured()
    {
        await Select(); AllowWater(); Put(0, 0); Put(1, 0);
        bool first = true;
        world.BeforeWrite = _ => { if (first) { first = false; world.Cells[new(0, 0, 0)] = default; } };
        var result = await Run("replace", "5", "water");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(new CellBox(1, 0, 0, 1, 1, 1), Assert.Single(water.Calls).Box);
        Assert.Equal(1, result.CellsChanged);
    }

    [Fact]
    public async Task Ground_the_world_keeps_stays_dry_and_the_rest_becomes_water()
    {
        await Select("64,0,0"); AllowWater(); Put(0, 0); Put(1, 0); Put(40, 0);
        water.Answer = (_, b, _) => new(true, "", b.Count, 0, b.SizeX, 0);
        world.RefuseIn = new CellBox(40, 0, 0, 1, 1, 1);
        var result = await Run("replace", "5", "water");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(2, result.CellsChanged);
        Assert.Equal([new(0, 0, 0), new(1, 0, 0)], water.Calls.SelectMany(c => Cells(c.Box)).OrderBy(p => p.X));
        Assert.Equal(Voxel.Of(5, 255), world.Cells[new(40, 0, 0)]);
        Assert.Contains("Replaced 2 cells of", result.Text);
        Assert.EndsWith("The world refused part of the change here (a protected area).", result.Text);

        // All of it refused: nothing is cut and nothing poured.
        water.Calls.Clear();
        Put(0, 0); Put(1, 0);
        world.RefuseIn = new CellBox(0, 0, 0, 65, 1, 1);
        result = await Run("replace", "5", "water");
        Assert.Equal(RefusalCode.WorldRefused, result.Code);
        Assert.Empty(water.Calls);
    }

    [Fact]
    public async Task Water_refusal_puts_the_cut_back_and_keeps_any_water_already_poured()
    {
        await Select(); AllowWater(); Put(0, 0); Put(1, 20);
        water.Answer = (_, b, n) => n == 1 ? new(true, "", 1, 0, 1, 0) : new(false, "protected zone", 0, 0, 0, 1);
        var result = await Run("replace", "5", "water");
        Assert.Equal(RefusalCode.WorldRefused, result.Code);
        Assert.Contains("protected area", result.Text);
        Assert.Equal(Voxel.Of(5, 255), world.Cells[new(0, 0, 0)]);
        Assert.Equal(Voxel.Of(5, 255), world.Cells[new(1, 20, 0)]);
        Assert.Single(world.Groups);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_first_pour_waits_until_the_games_water_has_seen_the_cut(bool stop)
    {
        await Select(); AllowWater(); Put(0, 0);
        long cutAt = -1, pouredAt = -1;
        onTick = () =>
        {
            if (cutAt < 0 && world.Cells[new(0, 0, 0)].IsAir) cutAt = world.Tick;
            if (stop && cutAt >= 0 && world.Tick == cutAt + 3) Pipe().Cancel(player, 0);
        };
        water.Answer = (_, b, _) => { pouredAt = world.Tick; return new(true, "", b.Count, 0, 1, 0); };
        var result = await Run("replace", "5", "water");
        Assert.Equal(!stop, result.Ok);
        if (!stop) { Assert.Equal(7, pouredAt - cutAt); return; } // the first of the 8 ticks is the one that shows the cut
        Assert.Empty(water.Begins);
        Assert.Equal(cutAt + 3, world.Tick);
        Assert.Equal(Voxel.Of(5, 255), world.Cells[new(0, 0, 0)]);
        Assert.Equal("Stopped. The ground is back as it was. No water was poured.", result.Text);
    }

    // Lab, 12-22: right after the cut the game's water can still take the cells for solid and answer a pour with nothing.
    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public async Task A_pour_the_game_did_not_take_yet_is_poured_again_a_tick_later(int empty)
    {
        await Select(); AllowWater(); Put(0, 0); Put(0, 1);
        long cutAt = -1;
        water.Answer = (_, b, _) =>
        {
            if (cutAt < 0) cutAt = world.Tick;
            return new(true, "", world.Tick < cutAt + empty ? 0 : b.Count, 0, b.SizeX * b.SizeZ, 0);
        };
        var result = await Run("replace", "5", "water");
        Assert.True(result.Ok, result.Text);
        Assert.Contains("with water (about 2 cells of water poured)", result.Text);
        Assert.InRange(world.Tick - cutAt, empty, empty + 3);
    }

    [Fact]
    public async Task Only_the_columns_that_took_nothing_are_poured_again_together_before_the_layer_above()
    {
        settings.Builder.WaterColumnsPerStep = 256;
        await Select("63,23,1"); AllowWater();
        for (int x = 0; x < 64; x++) { Put(x, 0); Put(x, 20); }
        long first = -1;
        var got = new Dictionary<CellBox, double>();
        water.Answer = (_, b, _) =>
        {
            if (first < 0) first = world.Tick;
            double added = b is { Y: 0 } && b.X % 2 == 0 && world.Tick < first + 3 ? 0 : b.Count - got.GetValueOrDefault(b);
            got[b] = got.GetValueOrDefault(b) + added;
            return new(true, "", added, 0, 1, 0);
        };
        var result = await Run("replace", "5", "water");
        Assert.True(result.Ok, result.Text);
        Assert.Contains("about 128 cells of water poured", result.Text);
        Assert.All(water.Calls.Where(c => c.Box.X % 2 == 1).GroupBy(c => c.Box), g => Assert.Single(g));
        Assert.True(water.Calls.FindLastIndex(c => c.Box.Y == 0) < water.Calls.FindIndex(c => c.Box.Y == 20));
        Assert.InRange(world.Tick - first, 3, 8); // the 32 dry columns wait together
    }

    [Fact]
    public async Task No_water_at_all_puts_the_ground_back_instead_of_leaving_a_hole()
    {
        await Select("2,23,40"); AllowWater();
        for (int z = 0; z <= 40; z++) Put(0, z % 20, z);
        var before = world.Cells.ToDictionary(p => p.Key, p => p.Value);
        water.Answer = (_, b, _) => new(true, "", 0, 0, b.SizeX * b.SizeZ, 0);
        long start = world.Tick;
        var result = await Run("replace", "5", "water");
        Assert.Equal(RefusalCode.WorldRefused, result.Code);
        Assert.Equal("The game took no water here just now. Try again. The ground is back as it was. No water was poured.", result.Text);
        Assert.Equal(before.OrderBy(p => p.Key.Z), world.Cells.Where(p => !p.Value.IsAir).OrderBy(p => p.Key.Z));
        // It waits once for all of the slabs, not once for each of them.
        Assert.InRange(world.Tick - start, WaterOps.WaterOperation.SettleTicks, WaterOps.WaterOperation.SettleTicks + 60);
    }

    [Fact]
    public async Task Cells_that_water_from_beside_has_filled_need_no_pour()
    {
        await Select(); AllowWater(); Put(0, 0);
        water.Amount = c => c.Count;
        water.Answer = (_, b, _) => new(true, "", 0, 0, 1, 0);
        var result = await Run("replace", "5", "water");
        Assert.True(result.Ok, result.Text);
        Assert.Single(water.Calls);
        Assert.True(world.Cells[new(0, 0, 0)].IsAir);
    }

    [Fact]
    public async Task Cancel_while_it_waits_for_the_water_puts_the_ground_back()
    {
        await Select(); AllowWater(); Put(0, 0);
        water.Answer = (_, b, _) => new(true, "", 0, 0, 1, 0);
        onTick = () => { if (water.Calls.Count == 3) Pipe().Cancel(player, 0); };
        var result = await Run("replace", "5", "water");
        Assert.False(result.Ok);
        Assert.Equal("Stopped. The ground is back as it was. No water was poured.", result.Text);
        Assert.Equal(3, water.Calls.Count);
        Assert.Equal(Voxel.Of(5, 255), world.Cells[new(0, 0, 0)]);
    }

    [Fact]
    public async Task Water_that_flowed_in_on_the_far_side_of_a_big_hole_counts_too()
    {
        await Select("0,0,299"); AllowWater();
        for (int z = 0; z < 300; z++) Put(0, 0, z);
        water.Answer = (_, b, _) => new(true, "", 0, 0, 1, 0);
        water.Amount = c => c.Z == 299 ? c.Count : 0; // a lake runs in there
        var result = await Run("replace", "5", "water");
        Assert.True(result.Ok, result.Text);
        Assert.Contains("no water poured", result.Text);
        Assert.True(world.Cells[new(0, 0, 0)].IsAir);
    }

    [Fact]
    public async Task Water_that_runs_off_is_not_poured_again()
    {
        await Select(); AllowWater();
        for (int y = 0; y < 8; y++) { Put(0, y); Put(1, y); }
        var full = new Dictionary<int, long>();
        water.Answer = (_, b, _) =>
        {
            full[b.X] = world.Tick;
            return new(true, "", b.X == 0 ? 8 : 3, 0, 1, 0); // 5 cells of the first column's water stand in the second
        };
        water.Amount = c => full.TryGetValue(c.X, out long at) && at == world.Tick ? c.Count : 0; // open ground: gone a tick later
        var result = await Run("replace", "5", "water");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(2, water.Calls.Count);
        Assert.Contains("about 11 cells of water poured", result.Text);
    }

    [Fact]
    public async Task No_more_water_goes_in_than_was_cut_but_for_the_last_column()
    {
        await Select("0,7,19"); AllowWater();
        for (int z = 0; z < 20; z++)
        for (int y = 0; y < 8; y++) Put(0, y, z);
        // The game takes a part first, and what it took runs off at once.
        var poured = new HashSet<int>();
        double added = 0;
        water.Answer = (_, b, _) => { double a = poured.Add(b.Z) ? 7 : 8; added += a; return new(true, "", a, 0, 1, 0); };
        water.Amount = _ => 0;
        var result = await Run("replace", "5", "water");
        Assert.True(result.Ok, result.Text);
        Assert.InRange(added, 160, 167);
    }

    [Fact]
    public async Task Many_columns_that_take_nothing_are_given_up_after_as_many_ticks_as_one()
    {
        settings.Builder.WaterColumnsPerStep = 1;
        await Select("0,0,59"); AllowWater();
        for (int z = 0; z < 60; z++) Put(0, 0, z);
        long last = 0;
        water.Answer = (_, b, n) => { if (n == 60) last = world.Tick; return new(true, "", b.Z == 0 ? 1 : 0, 0, 1, 0); };
        var result = await Run("replace", "5", "water");
        Assert.True(result.Ok, result.Text);
        Assert.Contains("about 1 cell of water poured", result.Text);
        Assert.InRange(world.Tick - last, WaterOps.WaterOperation.SettleTicks, WaterOps.WaterOperation.SettleTicks + 3);
    }

    [Fact]
    public async Task Pouring_again_keeps_to_the_pace_also_in_the_tick_before_the_next_layer()
    {
        settings.Builder.WaterColumnsPerStep = 4;
        await Select("0,23,7"); AllowWater();
        for (int z = 0; z < 8; z++) { Put(0, 0, z); Put(0, 20, z); }
        long first = -1;
        var perTick = new Dictionary<long, int>();
        water.Answer = (_, b, _) =>
        {
            if (first < 0) first = world.Tick;
            perTick[world.Tick] = perTick.GetValueOrDefault(world.Tick) + 1;
            return new(true, "", b.Y == 0 && world.Tick < first + 3 ? 0 : 1, 0, 1, 0);
        };
        var result = await Run("replace", "5", "water");
        Assert.True(result.Ok, result.Text);
        Assert.Contains("about 16 cells of water poured", result.Text);
        Assert.InRange(perTick.Values.Max(), 1, Assert.Single(water.Begins).ColumnsPerStep);
    }

    [Theory]
    [InlineData("cancel", false)]
    [InlineData("cancel", true)]
    [InlineData("leave", false)]
    [InlineData("leave", true)]
    [InlineData("stop", false)]
    [InlineData("stop", true)]
    public async Task Ended_while_it_pours_again_the_ground_is_back_at_once_and_gets_no_water(string how, bool inTheCall)
    {
        await Select(); AllowWater(); Put(0, 0);
        water.Answer = (_, b, _) => new(true, "", 0, 0, 1, 0);
        var gate = new TaskCompletionSource();
        if (inTheCall) onTick = () => { if (water.Calls.Count == 2) water.Gate = gate; };
        else waitTick = () => water.Calls.Count == 2 ? gate.Task : Task.CompletedTask;
        var running = Run("replace", "5", "water");
        int calls = water.Calls.Count;
        try
        {
            Assert.False(running.IsCompleted);
            if (how == "leave") Pipe().Forget(player);
            else if (how == "stop") Pipe().Clear();
            else Assert.True(Pipe().Cancel(player, 0));
            Assert.Equal(Voxel.Of(5, 255), world.Cells[new(0, 0, 0)]);
            Assert.Equal(0, world.Groups[0].Commits); // open until the water call has ended
        }
        finally { gate.TrySetResult(); await running; }
        Assert.False((await running).Ok);
        Assert.Equal(calls, water.Calls.Count);
        Assert.Equal(1, world.Groups[0].Commits);
        Assert.Equal(Voxel.Of(5, 255), world.Cells[new(0, 0, 0)]);
    }

    [Fact]
    public async Task A_water_begin_failure_restores_known_cuts_without_needing_retained_undo_history()
    {
        settings.HistoryEntries = 0;
        world.UndoEntryCompletes = false; // No retained entry to reverse (also possible after a history clear).
        await Select(); AllowWater(); Put(0, 0); Put(1, 20);
        water.BeginFailure = new InvalidOperationException("the water edit couldn't start");
        var result = await Run("replace", "5", "water", "confirm");
        Assert.False(result.Ok);
        Assert.Equal(Voxel.Of(5, 255), world.Cells[new(0, 0, 0)]);
        Assert.Equal(Voxel.Of(5, 255), world.Cells[new(1, 20, 0)]);
        Assert.Contains("ground is back", result.Text);
        Assert.Empty(world.UndoneEntries);
        Assert.Empty(water.Calls);
    }

    [Fact]
    public async Task Preview_shows_only_matched_cells_in_blue_and_writes_nothing()
    {
        await Select(); AllowWater(); Put(0, 10); Put(1, 2, material: 6);
        var result = await Run("replace", "5", "water", "preview=yes");
        Assert.True(result.Ok, result.Text);
        Assert.Empty(world.ChunkWrites); Assert.Empty(water.Calls);
        Assert.NotEmpty(replies.Previews);
        Assert.All(replies.Previews, p => Assert.Equal(PreviewKind.Repainted, p.Page.Kind));
        Assert.All(replies.Previews.SelectMany(p => BuildSurfacePage.Decode(p.Page.Data).Faces), f => Assert.Equal(new CellPos(0, 10, 0), f.Cell));
    }

    [Fact]
    public async Task Preview_reads_the_grid_on_the_tick_before_building_faces_on_a_worker()
    {
        using var tick = new TickThread();
        var pool = new PoolTasks();
        tasks = pool;
        await tick.Run(async () =>
        {
            world.OnGridRead = () => Assert.True(tick.OnTick, "Build.Grid must only be read on the tick.");
            await Select(); AllowWater(); Put(0, 10);
            var result = await Run("replace", "5", "water", "preview=yes");
            Assert.True(result.Ok, result.Text);
            Assert.NotEmpty(replies.Previews);
            Assert.All(replies.PreviewThreads, t => Assert.Equal(tick.ThreadId, t));
            return true;
        });
        Assert.Contains(pool.Runs, r => r.Name == "shaper.water.preview" && r.Thread != tick.ThreadId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancel_restores_every_observed_cut_even_if_no_later_tick_arrives(bool stopping)
    {
        settings.EditChunksPerTick = 1;
        settings.EditObjectsPerTick = 1;
        await Select("64,0,0"); AllowWater();
        for (int x = 0; x <= 64; x++) Put(x, 0);
        var gate = new TaskCompletionSource();
        waitTick = () => world.ChunkWrites.Count > 0 ? gate.Task : Task.CompletedTask;
        var running = Run("replace", "5", "water");
        try
        {
            Assert.False(running.IsCompleted);
            Assert.Contains(world.ChunkWrites, w => w.Changed > 0);
            if (stopping) Pipe().Clear();
            else Assert.True(Pipe().Cancel(player, 0));
            Assert.Equal(65, world.Cells.Values.Count(v => v == Voxel.Of(5, 255)));
            Assert.Empty(water.Calls);
        }
        finally { gate.TrySetResult(); await running; }
    }

    [Fact]
    public async Task Leaving_during_a_pending_pour_restores_now_and_drops_the_late_history_before_actor_reuse()
    {
        world.CellHistory = water.CellHistory = new FakeCellHistory(world);
        water.Answer = (_, b, _) => new(true, "", b.Count, 0, b.SizeX, 0);
        await Select(); AllowWater(); Put(0, 0); Put(1, 20);
        var gate = water.Gate = new TaskCompletionSource();
        var running = Run("replace", "5", "water");
        try
        {
            Assert.False(running.IsCompleted);
            Pipe().Forget(player);
            Assert.Equal(Voxel.Of(5, 255), world.Cells[new(0, 0, 0)]);
            Assert.Equal(Voxel.Of(5, 255), world.Cells[new(1, 20, 0)]);
            Assert.Equal(0, world.Groups[0].Commits); // Kiln still holds the pending-water lease.
            Assert.Equal(RefusalCode.Busy, (await Run("pos1", "0,0,0")).Code);
        }
        finally { gate.TrySetResult(); await running; }
        Assert.Empty(world.CellHistory.History(ShaperCaller.OwnerOf(player)));
        Assert.Empty(world.CellHistory.History(ShaperCaller.OwnerOf(player), forward: true));
        Assert.True((await Run("pos1", "0,0,0")).Ok);
    }

    [Fact]
    public async Task Leaving_during_a_pending_pour_does_not_recreate_the_departed_players_history()
    {
        world.CellHistory = water.CellHistory = new FakeCellHistory(world);
        water.Answer = (_, b, _) => new(true, "", b.Count, 0, b.SizeX, 0);
        await Select(); AllowWater(); Put(0, 0);
        var gate = water.Gate = new TaskCompletionSource();
        var running = Run("replace", "5", "water");
        Pipe().Forget(player);
        gate.SetResult();
        Assert.False((await running).Ok);
        Assert.Empty(world.CellHistory.History(ShaperCaller.OwnerOf(player)));
        Assert.Empty(world.CellHistory.History(ShaperCaller.OwnerOf(player), forward: true));
    }

    [Fact]
    public void Completion_offers_water_only_for_the_second_replace_word_with_the_water_right()
    {
        var registry = new OperationRegistry();
        var services = new ShaperServices(world, guard, new FakeLocator(), () => settings, registry);
        var suggest = new CommandSuggestions(services, p => p == player);
        Assert.Contains("water", suggest.Materials("replace", "wa", player, firstWord: false));
        Assert.DoesNotContain("water", suggest.Materials("replace", "wa", player));
        Assert.DoesNotContain("water", suggest.Materials("replace", "wa", new(9), firstWord: false));
        Assert.DoesNotContain("water", suggest.Materials("replace", "5,wa", player, firstWord: false));
    }
}
