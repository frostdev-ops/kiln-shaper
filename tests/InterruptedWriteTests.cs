using Kiln;
using KilnShaper.CommandLine;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>A change that is interrupted while it writes (canceled, the area unloads, the world throws): a cut or move goes
/// back whole, any other change says how much of it stands, and survival mode gives back exactly what was not placed.</summary>
public class InterruptedWriteTests
{
    private static readonly EntityId Ada = new(3);
    private const byte Stone = 128, Dirt = 5;
    private const int Paid = 100_000;

    /// <summary>A bag of stone: takes what an edit needs and takes back what it gets.</summary>
    private sealed class StoneBag : IMaterialBank
    {
        public long Stones { get; set; } = Paid;
        public bool Available => true;
        public double CostMultiplier(EntityId player) => 1;
        public IReadOnlyDictionary<byte, bool?> CheckUnlocks(EntityId player, IReadOnlyCollection<byte> materials) => materials.ToDictionary(m => m, _ => (bool?)true);
        public bool TryResolveItem(byte material, string? language, out ItemId item, out string name) { item = new(1001); name = "Stone"; return true; }
        public MaterialStockCheck CheckStock(EntityId player, CellBox box, bool admin, IReadOnlyList<MaterialRequirement> requirements) => new(true, []);
        public Task<MaterialChargeOutcome> ChargeAsync(EntityId player, CellBox box, bool admin, IReadOnlyList<MaterialRequirement> requirements, string? language)
        {
            long taken = requirements.Sum(r => r.Required);
            Stones -= taken;
            MaterialRefundOutcome Back(long n) { Stones += n; return new(true, n, 0); }
            return Task.FromResult(MaterialChargeOutcome.Charged(new MaterialPayment(requirements, () => Task.FromResult(Back(taken)),
                excess => Task.FromResult(Back(excess.Values.Sum())))));
        }
    }

    /// <summary>Runs work inline and cancels the request when the <c>n</c>th run of a name starts.</summary>
    private sealed class CancelingTasks(string name, int at, Action cancel) : IShaperTasks
    {
        private int seen;
        public bool Canceled { get; private set; }
        public bool OffTick => false;
        public int Parallelism => 1;
        public Task<T> Run<T>(string what, Func<CancellationToken, T> work, CancellationToken token)
        {
            if (what == name && ++seen == at) { Canceled = true; cancel(); }
            return InlineShaperTasks.Instance.Run(what, work, token);
        }
    }

    private protected readonly FakeWorld world = new() { OccupancyFromVoxel = true };
    private readonly ShaperServerSettings settings = new();
    private readonly StoneBag bag = new();
    private readonly List<string> log = [];
    private readonly ShaperServices services;
    private readonly RequestPipeline pipe;
    private uint nextId = 1;

    public InterruptedWriteTests()
    {
        var registry = new OperationRegistry();
        var perms = new FakePermissions();
        var locator = new FakeLocator();
        locator.Positions[Ada.Value] = new WorldPosition(0, 0, 0);
        services = new ShaperServices(world, new FakeGuard(), locator, () => settings, registry, log: log.Add) { Materials = bag };
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies(), null, async () => { world.Tick++; await Task.Yield(); });
        perms.Grant(Ada, ShaperNodes.Admin);
        world.CellHistory = new FakeCellHistory(world);
    }

    private Task<OperationOutcome> Run(string op, params string[] words) => Run(op, RequestFlags.None, words);

    private Task<OperationOutcome> Run(string op, RequestFlags flags, params string[] words)
    {
        var p = ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
        return pipe.Submit(new(Ada, "ada", 0, true), new(nextId++, p.Op, null, p.Args, p.Flags | flags));
    }

    private async Task Select(int x0, int y0, int z0, int x1, int y1, int z1)
    {
        Assert.True((await Run("pos1", $"{x0}", $"{y0}", $"{z0}")).Ok);
        Assert.True((await Run("pos2", $"{x1}", $"{y1}", $"{z1}")).Ok);
    }

    /// <summary>A 32 x 32 x 32 block of dirt from the origin, every cell its own fill so a lost or moved cell shows.</summary>
    private void House()
    {
        for (int x = 0; x < 32; x++)
        for (int y = 0; y < 32; y++)
        for (int z = 0; z < 32; z++)
            world.Cells[new CellPos(x, y, z)] = Voxel.Of(Dirt, 255);
    }

    private long Count(byte material) => world.Cells.Count(c => c.Value.Material == material);

    private bool HouseStands()
    {
        for (int x = 0; x < 32; x++)
        for (int y = 0; y < 32; y++)
        for (int z = 0; z < 32; z++)
            if (world.Cells.GetValueOrDefault(new CellPos(x, y, z)).Raw != Voxel.Of(Dirt, 255).Raw) return false;
        return Count(Dirt) == 32 * 32 * 32;
    }

    /// <summary>The world throws from the <paramref name="nth"/> write on.</summary>
    private void ThrowFrom(int nth, Exception e)
    {
        int n = 0;
        world.BeforeWrite = _ => { if (++n >= nth) throw e; };
    }

    private static BuildException Fault() => new("kiln.build apply patches failed (7); see kiln.log", 7);

    // ---- canceled while a later part is prepared (DATA-2) ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Canceling_while_a_later_part_is_prepared_says_it_stopped_partway(bool patches)
    {
        world.PatchCells = patches;
        settings.EditPartCells = 32_768; // 40 x 20 x 45 cells: 2 parts
        await Select(0, 0, 0, 39, 19, 44);
        var tasks = new CancelingTasks(patches ? "shaper.patches" : "shaper.chunks", 2, () => pipe.Cancel(Ada, 0));
        services.Tasks = tasks;
        var r = await Run("set", "pattern=128");
        Assert.True(tasks.Canceled);
        Assert.StartsWith("Stopped partway", r.Text);
        Assert.InRange(Count(Stone), 1, 35_999);
        Assert.Equal(Count(Stone), r.CellsChanged);
        Assert.NotEqual(0, r.JournalId);
    }

    [Fact]
    public async Task Canceling_a_survival_change_between_parts_gives_back_only_the_stone_that_was_not_placed()
    {
        settings.RequireMaterials = true;
        world.PatchCells = true;
        settings.EditPartCells = 32_768;
        await Select(0, 0, 0, 39, 19, 44);
        var tasks = new CancelingTasks("shaper.chunks", 2, () => pipe.Cancel(Ada, 0));
        services.Tasks = tasks;
        var r = await Run("set", "pattern=128");
        Assert.True(tasks.Canceled);
        Assert.StartsWith("Stopped partway", r.Text);
        Assert.InRange(Count(Stone), 1, 35_999);
        Assert.Equal(Paid, bag.Stones + Count(Stone));
    }

    // ---- the memory runs out ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_change_that_would_get_too_big_to_undo_stops_before_that_and_can_be_undone(bool patches)
    {
        // Lab, 12-22: a ball of 55 million cells took all the memory there was; its undo then had none, and other mods failed too.
        world.PatchCells = patches;
        settings.EditPartCells = 32_768; // a big part first, then three small ones
        await Select(0, 0, 0, 39, 19, 44);
        Share.BlueprintMemory.Allowed.Value = 100_000;
        var r = await Run("set", "pattern=128");
        Assert.InRange(Count(Stone), 20_000, 33_000);
        Assert.Equal(Count(Stone), r.CellsChanged);
        Assert.Equal($"Stopped partway (the server doesn't have the memory to undo more than this): {Count(Stone):N0} cells changed. Undo takes them back.", r.Text);
        Assert.Contains(log, l => l.Contains($"stopped at {Count(Stone):N0} cells"));
        Assert.True((await Run("undo")).Ok);
        Assert.Equal(0, Count(Stone));

        Share.BlueprintMemory.Allowed.Value = 400_000;
        Assert.True((await Run("set", "pattern=128")).Ok);
        Assert.Equal(36_000, Count(Stone));
    }

    [Fact]
    public async Task With_undo_off_only_the_next_part_has_to_fit()
    {
        settings.HistoryEntries = 0;
        world.PatchCells = true;
        settings.EditPartCells = 32_768;
        await Select(0, 0, 0, 39, 19, 44);
        Share.BlueprintMemory.Allowed.Value = 100_000;
        Assert.True((await Run("set", "confirm", "pattern=128")).Ok);
        Assert.Equal(36_000, Count(Stone));
        Share.BlueprintMemory.Allowed.Value = 1_000;
        var r = await Run("set", "confirm", "pattern=5");
        Assert.Equal(36_000 - Count(Stone), r.CellsChanged);
        Assert.StartsWith($"Stopped partway (the server ran out of memory): {r.CellsChanged:N0} cells changed. Undo is off here", r.Text);
    }

    [Fact]
    public async Task A_change_that_runs_out_of_memory_while_it_writes_says_so()
    {
        world.PatchCells = true;
        await Select(0, 0, 0, 39, 19, 44);
        ThrowFrom(3, new OutOfMemoryException());
        var r = await Run("set", "pattern=128");
        Assert.StartsWith("Stopped partway (the server ran out of memory): ", r.Text);
        Assert.InRange(Count(Stone), 1, 35_999);
    }

    [Fact]
    public async Task A_survival_change_that_stops_for_memory_gives_back_only_the_stone_that_was_not_placed()
    {
        settings.RequireMaterials = true;
        world.PatchCells = true;
        settings.EditPartCells = 32_768;
        await Select(0, 0, 0, 39, 19, 44);
        Share.BlueprintMemory.Allowed.Value = 1_000;
        var r = await Run("set", "pattern=128");
        Assert.StartsWith("Stopped partway (the server ran out of memory): ", r.Text);
        Assert.InRange(Count(Stone), 1, 35_999);
        Assert.Equal(Paid, bag.Stones + Count(Stone));
    }

    [Fact]
    public async Task A_move_that_has_no_memory_to_be_put_back_says_that_some_changes_remain()
    {
        world.PatchCells = true;
        House();
        await Select(0, 0, 0, 31, 31, 31);
        ThrowFrom(30, new OutOfMemoryException());
        world.UndoEntryThrows = new OutOfMemoryException();
        var r = await Run("move", "100", "east");
        Assert.False(r.Ok);
        Assert.Equal("The server ran out of memory. Some changes remain; use Undo to put them back.", r.Text);
        world.BeforeWrite = null;
        Assert.True((await Run("undo")).Ok);
        Assert.True(HouseStands());
    }

    [Theory]
    [InlineData("undo", "Undo stopped because the server ran out of memory. Undo again to finish it.")]
    [InlineData("redo", "Redo stopped because the server ran out of memory. Redo again to finish it.")]
    public async Task An_undo_that_runs_out_of_memory_says_that_the_next_one_goes_on(string op, string said)
    {
        await Select(0, 0, 0, 3, 3, 3);
        Assert.True((await Run("set", "pattern=128")).Ok);
        if (op == "redo") Assert.True((await Run("undo")).Ok);
        bool once = true;
        world.HistoryThrows = _ => { bool now = once; once = false; return now ? new OutOfMemoryException() : null; };
        var r = await Run(op);
        Assert.Equal((false, said), (r.Ok, r.Text));
        Assert.True((await Run(op)).Ok);
    }

    // ---- the area unloads (DATA-4) ----

    [Theory]
    [InlineData("move", true)]
    [InlineData("move", false)]
    [InlineData("cut", true)]
    public async Task A_cut_or_move_goes_back_whole_when_part_of_the_area_unloads(string op, bool patches)
    {
        world.PatchCells = patches;
        House();
        await Select(0, 0, 0, 31, 31, 31);
        int writes = 0;
        world.NotLoaded = _ => writes >= 30;
        world.BeforeWrite = _ => writes++;
        // The chunk path meets it as the world throwing: a compare that finds a changed cell and can't read the chunk again.
        if (!patches) ThrowFrom(2, new BuildException("not loaded", 3));
        var r = op == "move" ? await Run(op, "100", "east") : await Run(op);
        Assert.False(r.Ok);
        Assert.Equal(RefusalCode.WorldRefused, r.Code);
        Assert.EndsWith("Everything was put back.", r.Text);
        Assert.Single(world.UndoneEntries);
        Assert.True(HouseStands(), r.Text);
    }

    [Fact]
    public async Task A_move_that_unloads_and_cannot_be_put_back_says_that_some_changes_remain()
    {
        world.PatchCells = true;
        world.CellHistory = null;
        world.UndoEntryCompletes = false;
        House();
        await Select(0, 0, 0, 31, 31, 31);
        int writes = 0;
        world.NotLoaded = _ => writes >= 30;
        world.BeforeWrite = _ => writes++;
        var r = await Run("move", "100", "east");
        Assert.False(r.Ok);
        Assert.Contains("no longer loaded", r.Text);
        Assert.EndsWith("Some changes remain; use Undo to put them back.", r.Text);
    }

    // ---- the world throws mid-write (DATA-5) ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_fill_the_world_breaks_off_says_how_much_of_it_stands(bool patches)
    {
        world.PatchCells = patches;
        await Select(0, 0, 0, 63, 31, 31);
        ThrowFrom(patches ? 30 : 2, Fault());
        settings.EditChunksPerTick = patches ? 0 : 1;
        var r = await Run("set", "pattern=128");
        Assert.True(r.Ok, r.Text);
        Assert.StartsWith("Stopped partway", r.Text);
        Assert.InRange(Count(Stone), 1, 64 * 32 * 32 - 1);
        Assert.Equal(Count(Stone), r.CellsChanged); // also what a call wrote before it threw
        Assert.NotEqual(0, r.JournalId);
        Assert.Contains(log, l => l.Contains("kiln.log"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_cut_the_world_breaks_off_goes_back_whole(bool patches)
    {
        world.PatchCells = patches;
        House();
        for (int x = 32; x < 64; x++) world.Cells[new CellPos(x, 0, 0)] = Voxel.Of(Dirt, 255);
        long before = Count(Dirt);
        await Select(0, 0, 0, 63, 31, 31);
        ThrowFrom(patches ? 30 : 2, Fault());
        var r = await Run("cut");
        Assert.False(r.Ok);
        Assert.EndsWith("Everything was put back.", r.Text);
        Assert.Equal(before, Count(Dirt));
    }

    [Fact]
    public async Task A_paste_the_world_breaks_off_never_says_that_nothing_was_changed()
    {
        world.PatchCells = true;
        House();
        await Select(0, 0, 0, 31, 31, 31);
        Assert.True((await Run("copy")).Ok);
        ThrowFrom(30, Fault());
        var r = await Run("paste", "at=100,0,0");
        Assert.DoesNotContain("Nothing was changed", r.Text);
        Assert.StartsWith("Stopped partway", r.Text);
        Assert.True(Count(Dirt) > 32 * 32 * 32);
    }

    [Fact]
    public async Task A_survival_fill_the_world_breaks_off_gives_back_only_the_stone_that_was_not_placed()
    {
        settings.RequireMaterials = true;
        world.PatchCells = true;
        await Select(0, 0, 0, 95, 31, 31);
        ThrowFrom(3, Fault());
        var r = await Run("set", "pattern=128");
        Assert.StartsWith("Stopped partway", r.Text);
        Assert.Equal(2 * 32 * 32 * 32, Count(Stone));
        Assert.Equal(Paid, bag.Stones + Count(Stone));
    }

    [Fact]
    public async Task A_change_that_breaks_off_before_its_first_block_still_fails_as_before_with_everything_refunded()
    {
        settings.RequireMaterials = true;
        await Select(0, 0, 0, 31, 31, 31);
        ThrowFrom(1, Fault());
        var r = await Run("set", "pattern=128");
        Assert.False(r.Ok);
        Assert.Equal(0, Count(Stone));
        Assert.Equal(Paid, bag.Stones);
    }

    [Fact]
    public async Task A_full_temporary_journal_is_named_and_kept_is_offered()
    {
        world.PatchCells = true;
        await Select(0, 0, 0, 63, 31, 31);
        // Kiln's answer when its journal for temporary changes takes no more: "unavailable", nothing of that call written.
        settings.EditChunksPerTick = 1; // 64 engine blocks a call
        ThrowFrom(65, new BuildException("kiln.build apply patches: unavailable (world not running, or a tile not loaded)", 3));
        var some = await Run("set", RequestFlags.Temporary, "pattern=128");
        Assert.StartsWith("Stopped partway (this server can't hold more temporary changes until it restarts; choose Kept in Settings)", some.Text);
        // And from then on: nothing at all fits.
        ThrowFrom(1, new BuildException("kiln.build apply patches: unavailable (world not running, or a tile not loaded)", 3));
        var none = await Run("set", RequestFlags.Temporary, "pattern=129");
        Assert.False(none.Ok);
        Assert.Equal("This server can't hold more temporary changes until it restarts. Choose Kept in Settings.", none.Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_survival_change_that_breaks_off_inside_a_write_pays_for_what_that_write_left(bool half)
    {
        settings.RequireMaterials = true;
        await Select(0, 0, 0, 63, 31, 31);
        // The writer faults in its second chunk with part of it written, and doesn't say so.
        int n = 0;
        world.BeforeWrite = box =>
        {
            if (++n < 2) return;
            if (half)
                for (int x = 0; x < box.SizeX; x++)
                for (int y = 0; y < box.SizeY / 2; y++)
                for (int z = 0; z < box.SizeZ; z++)
                    world.Cells[new CellPos(box.X + x, box.Y + y, box.Z + z)] = Voxel.Of(Stone, 0);
            throw Fault();
        };
        var r = await Run("set", "pattern=128");
        Assert.StartsWith("Stopped partway", r.Text);
        Assert.Equal((half ? 48 : 32) * 32 * 32, Count(Stone));
        Assert.Equal(Count(Stone), r.CellsChanged);
        Assert.Equal(Paid, bag.Stones + Count(Stone));
    }

    // ---- put back where undo is off (DATA-15), and what is refunded when it can't be ----

    [Theory]
    [InlineData(0, 24L << 20)]
    [InlineData(64, 1000L)] // bigger than all the history a player has: Kiln still keeps the newest step
    public async Task A_refused_move_goes_back_whole_whatever_undo_keeps(int entries, long cells)
    {
        settings.HistoryEntries = entries;
        settings.HistoryCells = cells;
        settings.EditChunksPerTick = 1; // 64 engine blocks a call, so some of the move stands when the refusal comes
        world.PatchCells = true;
        House();
        await Select(0, 0, 0, 31, 31, 31);
        world.RefuseIn = new CellBox(100, 0, 24, 4, 32, 8);
        var r = await Run("move", "80", "east");
        Assert.NotEmpty(world.PatchSets.Single().Applied);
        Assert.False(r.Ok);
        Assert.Equal("The world refused part of the change here (a protected area). Everything was put back.", r.Text);
        Assert.True(HouseStands());
        Assert.Equal((entries, cells), (world.Depths[^1].Entries, world.Depths[^1].Cells)); // the server's own limits again
        Assert.Empty(world.History(world.Depths[^1].Owner));
    }

    [Fact]
    public async Task A_move_that_breaks_off_before_its_first_write_leaves_undo_off()
    {
        settings.HistoryEntries = 0;
        House();
        await Select(0, 0, 0, 31, 31, 31);
        ThrowFrom(1, Fault());
        var r = await Run("move", "80", "east");
        Assert.False(r.Ok);
        Assert.True(HouseStands());
        Assert.Equal(0, world.Depths[^1].Entries);
    }

    [Fact]
    public async Task A_move_that_cannot_be_put_back_never_offers_undo_where_undo_is_off()
    {
        settings.HistoryEntries = 0;
        world.PatchCells = true;
        world.CellHistory = null;
        world.UndoEntryCompletes = false;
        House();
        await Select(0, 0, 0, 31, 31, 31);
        int writes = 0;
        world.NotLoaded = _ => writes >= 30;
        world.BeforeWrite = _ => writes++;
        var r = await Run("move", "100", "east");
        Assert.False(r.Ok);
        Assert.EndsWith("Some changes remain, and Undo is off here.", r.Text);
    }

    // ---- a move cut off for good (DATA-10) ----

    [Theory]
    [InlineData("east", true)]
    [InlineData("west", true)]
    [InlineData("up", true)]
    [InlineData("north", true)]
    [InlineData("south", true)]
    [InlineData("east", false)]
    [InlineData("up", false)]
    public async Task A_move_places_every_block_before_it_takes_the_original_away(string direction, bool patches)
    {
        world.PatchCells = patches;
        House();
        await Select(0, 0, 0, 31, 31, 31);
        long least = long.MaxValue;
        world.BeforeWrite = _ => least = Math.Min(least, Count(Dirt));
        var r = await Run("move", "40", direction);
        Assert.True(r.Ok, r.Text);
        Assert.Equal(32 * 32 * 32, least);
        Assert.Equal(32 * 32 * 32, Count(Dirt));
    }

    [Fact]
    public async Task A_fill_that_stops_partway_never_offers_undo_where_undo_is_off()
    {
        settings.HistoryEntries = 0;
        world.PatchCells = true;
        await Select(0, 0, 0, 31, 31, 31);
        ThrowFrom(30, Fault());
        var r = await Run("set", "pattern=128");
        Assert.InRange(Count(Stone), 1, 32 * 32 * 32 - 1);
        Assert.StartsWith("Stopped partway (the world stopped taking changes", r.Text);
        Assert.EndsWith("Undo is off here, so they stay.", r.Text);
    }
}

/// <summary>The same on the chunk writes: a world without prepared block writes.</summary>
public sealed class InterruptedChunkWriteTests : InterruptedWriteTests
{
    public InterruptedChunkWriteTests() => world.PatchCells = false;
}
