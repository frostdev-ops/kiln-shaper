using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>The world can throw in the middle of a paste, cut or move (its temporary journal is full, tiles went away). What
/// was written by then stays, as one undo entry: the player is told so, and gets back only the materials not used. A player who
/// hears "Nothing was changed" pastes again, and one undo then leaves the first paste's part standing.</summary>
public sealed class ClipboardStopTests
{
    private static readonly EntityId Root = new(5);
    private const byte Stone = 128;
    private readonly FakeWorld world = new() { ApplyEdits = true, DirectCells = true, PatchCells = true, OccupancyFromVoxel = true };
    private readonly ShaperServerSettings settings = new();
    private readonly ShaperServices services;
    private readonly RequestPipeline pipe;
    private readonly Bank bank = new();
    private uint nextId = 1;
    private int writes;

    public ClipboardStopTests()
    {
        world.CellHistory = new FakeCellHistory(world);
        var registry = new OperationRegistry(); var perms = new FakePermissions();
        services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => settings, registry) { Materials = bank };
        registry.Discover(services); ShaperStubs.RegisterMissing(registry); CoreSelection.Register();
        perms.Grant(Root, ShaperNodes.Admin);
        pipe = new(services, new ShaperPolicy(perms, () => settings), new FakeReplies(), null, async () => { world.Tick++; await Task.Yield(); });
    }

    private Task<OperationOutcome> Run(string op, params string[] words)
    {
        var parsed = KilnShaper.CommandLine.ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
        return pipe.Submit(new ShaperCaller(Root, "root"), new ShaperRequest(nextId++, parsed.Op, null, parsed.Args, parsed.Flags, 3));
    }

    /// <summary>A 16x16x16 block of stone at 0,0,0, selected.</summary>
    private async Task Build()
    {
        for (int x = 0; x < 16; x++) for (int y = 0; y < 16; y++) for (int z = 0; z < 16; z++) world.Cells[new CellPos(x, y, z)] = Voxel.Of(Stone, 255);
        Assert.True((await Run("pos1", "0,0,0")).Ok); Assert.True((await Run("pos2", "15,15,15")).Ok);
    }

    private void ThrowAtWrite(int n) => world.BeforeWrite = _ => { if (++writes == n) throw new BuildException("the transient journal is full"); };
    private int StoneFrom(int x) => world.Cells.Count(c => c.Key.X >= x && c.Value.Material == Stone);

    [Fact]
    public async Task A_paste_the_world_stops_partway_says_what_stands_and_one_undo_takes_it_back()
    {
        await Build(); Assert.True((await Run("copy")).Ok);
        ThrowAtWrite(4);
        var r = await Run("paste", "at=64,0,0");
        int placed = StoneFrom(64); Assert.InRange(placed, 1, 16 * 16 * 16 - 1);
        Assert.DoesNotContain("Nothing was changed", r.Text);
        Assert.StartsWith("Stopped partway", r.Text); Assert.Contains(placed.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), r.Text);
        Assert.Equal(placed, r.CellsChanged); Assert.NotEqual(0, r.JournalId);
        Assert.True((await Run("undo")).Ok);
        Assert.Equal(0, StoneFrom(64));
    }

    [Fact]
    public async Task A_paid_paste_the_world_stops_partway_refunds_only_the_blocks_it_did_not_place()
    {
        settings.RequireMaterials = true; settings.AdminsBuildFree = false; bank.Stock = 10_000;
        await Build(); Assert.True((await Run("copy")).Ok);
        world.BeforeWrite = b => { if (b.X >= 64 && ++writes == 2) throw new BuildException("tiles went away"); };
        var r = await Run("paste", "at=90,0,0"); // crosses a 32-cell chunk edge: two writes on the paid path
        int placed = StoneFrom(64); Assert.InRange(placed, 1, 16 * 16 * 16 - 1);
        Assert.Equal(10_000, bank.Stock + placed);
        Assert.DoesNotContain("Nothing was changed", r.Text);
    }

    [Fact]
    public async Task A_paste_that_throws_before_its_first_block_never_claims_more_than_it_knows()
    {
        settings.RequireMaterials = true; settings.AdminsBuildFree = false; bank.Stock = 10_000;
        await Build(); Assert.True((await Run("copy")).Ok);
        ThrowAtWrite(1);
        var r = await Run("paste", "at=64,0,0");
        Assert.False(r.Ok); Assert.Equal(0, StoneFrom(64)); Assert.Equal(10_000, bank.Stock);
        Assert.DoesNotContain("Stopped partway", r.Text);
    }

    [Theory]
    [InlineData(64)]
    [InlineData(0)]
    public async Task A_free_paste_that_throws_before_its_first_block_says_nothing_was_changed(int undoSteps)
    {
        settings.HistoryEntries = undoSteps;
        await Build(); Assert.True((await Run("copy")).Ok);
        ThrowAtWrite(1);
        var r = await Run("paste", "at=64,0,0");
        Assert.False(r.Ok); Assert.Equal(0, StoneFrom(64));
        Assert.EndsWith("Nothing was changed.", r.Text);
    }

    internal sealed class Bank : IMaterialBank
    {
        public long Stock { get; set; }
        public bool Available => true;
        public double CostMultiplier(EntityId player) => 1;
        public IReadOnlyDictionary<byte, bool?> CheckUnlocks(EntityId player, IReadOnlyCollection<byte> materials) => materials.ToDictionary(m => m, _ => (bool?)true);
        public bool TryResolveItem(byte material, string? language, out ItemId item, out string name) { item = new(1000u + material); name = "Stone Block"; return true; }
        public MaterialStockCheck CheckStock(EntityId player, CellBox box, bool admin, IReadOnlyList<MaterialRequirement> requirements) => new(requirements.Sum(r => r.Required) <= Stock, []);
        public Task<MaterialChargeOutcome> ChargeAsync(EntityId player, CellBox box, bool admin, IReadOnlyList<MaterialRequirement> requirements, string? language)
        {
            long taken = requirements.Sum(r => r.Required); Stock -= taken;
            return Task.FromResult(MaterialChargeOutcome.Charged(new MaterialPayment(requirements,
                () => { Stock += taken; return Task.FromResult(new MaterialRefundOutcome(true, taken, 0)); },
                back => { long n = back.Values.Sum(); Stock += n; return Task.FromResult(new MaterialRefundOutcome(true, n, 0)); })));
        }
    }
}
