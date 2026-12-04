using Kiln;
using KilnShaper.Chests;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using Xunit;

namespace KilnShaper.Tests;

public sealed class ChestsOperationsTests
{
    [Fact]
    public async Task Apply_to_aimed_resolves_a_server_chest_and_never_replaces_its_look()
    {
        var backend = new ChestFake();
        var op = new ChestOperation(backend);
        var context = Context(new ChestDraft { Loot = "supplies" }.ToArgs().Set("action", "apply").Set("x", 1d).Set("y", 2d).Set("z", 3d));
        var footprint = op.Footprint(context, out var refusal);
        Assert.Null(refusal);
        // The whole chest (3 m wide, 2 m tall from its origin), not only the origin cell (2,4,6).
        Assert.Equal(new CellBox(-1, 4, 3, 7, 5, 7), footprint.Box);
        var result = await op.RunAsync(context);
        Assert.True(result.Ok, result.Text);
        Assert.Equal(new EntityId(42), backend.LastSet);
        Assert.Equal(0, backend.Placements);
        Assert.NotNull(backend.Policy);
    }

    [Fact]
    public async Task Aim_at_nothing_never_sets_a_policy_and_client_entity_ids_are_not_used()
    {
        var backend = new ChestFake { Aimed = null };
        var op = new ChestOperation(backend);
        var context = Context(new ChestDraft { Loot = "supplies" }.ToArgs().Set("action", "apply").Set("chest", 42));
        op.Footprint(context, out var refusal);
        Assert.NotNull(refusal);
        Assert.False((await op.RunAsync(context)).Ok);
        Assert.Null(backend.LastSet);
    }

    [Fact]
    public async Task Preview_never_writes_and_clear_keeps_the_chest()
    {
        var backend = new ChestFake();
        var op = new ChestOperation(backend);
        var args = new ChestDraft { Loot = "supplies" }.ToArgs().Set("action", "edit").Set("chest", 42);
        Assert.True((await op.RunAsync(Context(args, RequestFlags.Preview))).Ok);
        Assert.Null(backend.LastSet);
        var clear = await op.RunAsync(Context(new ShaperArgs().Set("action", "clear").Set("chest", 42)));
        Assert.True(clear.Ok, clear.Text);
        Assert.Equal(1, backend.Clears);
        Assert.Equal(0, backend.Removals);
    }

    [Fact]
    public async Task Placement_retries_initial_container_readiness_and_cleans_up_a_failed_setup()
    {
        var backend = new ChestFake { SetStatuses = new([LootChestStatus.NotAChest, LootChestStatus.Ok]) };
        var op = new ChestOperation(backend);
        var args = new ChestDraft { Look = "box", Loot = "supplies" }.ToArgs().Set("action", "place")
            .Set("x", 1d).Set("y", 2d).Set("z", 3d);
        var result = await op.RunAsync(Context(args));
        Assert.True(result.Ok, result.Text);
        Assert.Equal(1, backend.Placements);
        Assert.Equal(0, backend.Removals);
        backend = new ChestFake { SetStatuses = new([LootChestStatus.NotPersistent]) };
        result = await new ChestOperation(backend).RunAsync(Context(args));
        Assert.False(result.Ok);
        Assert.Equal(1, backend.Removals);
    }

    [Fact]
    public async Task Placement_waits_for_the_container_on_server_ticks_not_a_timer()
    {
        // The pipeline's NextTick is Kiln's Scheduler.NextTick on a server; a timer delay is not a tick.
        var backend = new ChestFake { SetStatuses = new([LootChestStatus.NotAChest, LootChestStatus.NotAChest, LootChestStatus.Ok]) };
        int ticks = 0;
        var args = new ChestDraft { Look = "box", Loot = "supplies" }.ToArgs().Set("action", "place")
            .Set("x", 1d).Set("y", 2d).Set("z", 3d);
        var context = new OperationContext(new(new(7), "Builder"), new(1, "chest", null, args, RequestFlags.None), new(new(7)),
            new WorldFake(), ShaperGrant.None, null, null, null, CancellationToken.None, null,
            () => { ticks++; return Task.CompletedTask; });
        var result = await new ChestOperation(backend).RunAsync(context);
        Assert.True(result.Ok, result.Text);
        Assert.Equal(2, ticks);
        Assert.Equal(0, backend.Removals);
    }

    [Fact]
    public async Task Invalid_choices_and_missing_chests_do_not_write()
    {
        var backend = new ChestFake();
        var op = new ChestOperation(backend);
        Assert.False((await op.RunAsync(Context(new ChestDraft { Look = "unsafe", Loot = "supplies" }.ToArgs()
            .Set("action", "place").Set("x", 1d).Set("y", 2d).Set("z", 3d)))).Ok);
        Assert.False((await op.RunAsync(Context(new ShaperArgs().Set("action", "clear").Set("chest", 999)))).Ok);
        Assert.Equal(0, backend.Placements);
        Assert.Equal(0, backend.Clears);
    }

    [Fact]
    public void Chest_permissions_tabs_and_prop_limits_are_declared_for_the_shared_pipeline()
    {
        var op = new ChestOperation(new ChestFake());
        Assert.Equal(ShaperNodes.Chests, op.PermissionNode);
        Assert.Equal(ShaperTabs.Chests, op.Tab);
        Assert.True(op.Traits.HasFlag(OperationTraits.Edits));
        Assert.True(op.Traits.HasFlag(OperationTraits.Props));
        var policy = new ShaperPolicy(new PermissionFake(), () => new ShaperServerSettings());
        Assert.False(policy.GrantFor(new(7)).Tabs.HasFlag(ShaperTabs.Chests));
    }

    [Fact]
    public async Task Read_requests_return_server_state_and_jump_uses_the_server_position()
    {
        var backend = new ChestFake();
        var list = await new ChestListOperation(backend).RunAsync(Context(ShaperArgs.Empty));
        Assert.True(list.Ok);
        Assert.NotNull(list.Data);
        var get = await new ChestGetOperation(backend).RunAsync(Context(new ShaperArgs().Set("chest", 42)));
        Assert.True(get.Ok);
        Assert.Equal("existing", get.Data!.GetString("loot"));
        var jump = await new ChestJumpOperation(backend).RunAsync(Context(new ShaperArgs().Set("chest", 42).Set("x", 999d)));
        Assert.True(jump.Ok);
        Assert.Equal(new WorldPosition(1, 2, 3), backend.Jumped);
    }

    [Fact]
    public async Task A_preview_cannot_apply_to_a_different_chest_that_moved_into_the_same_aim()
    {
        var backend = new ChestFake();
        var op = new ChestOperation(backend);
        var args = new ChestDraft { Loot = "supplies" }.ToArgs().Set("action", "apply").Set("x", 1d).Set("y", 2d).Set("z", 3d);
        var state = new PlayerShaperState(new(7));
        OperationContext At(RequestFlags flags) => new(new(new(7), "Builder"), new(1, "chest", null, args, flags, 99),
            state, new WorldFake(), ShaperGrant.None, null, null, null, CancellationToken.None);
        Assert.True((await op.RunAsync(At(RequestFlags.Preview))).Ok);
        backend.Aimed = new(new(43), "Other chest", new(1, 2, 3));
        Assert.False((await op.RunAsync(At(RequestFlags.None))).Ok);
        Assert.Null(backend.LastSet);
    }

    [Fact]
    public void Unrepresentable_aim_points_are_refused_before_querying_the_world()
    {
        var backend = new ChestFake();
        var op = new ChestOperation(backend);
        op.Footprint(Context(new ChestDraft { Loot = "supplies" }.ToArgs().Set("action", "apply")
            .Set("x", 1e100).Set("y", 2d).Set("z", 3d)), out var refusal);
        Assert.NotNull(refusal);
        Assert.Equal(0, backend.AimQueries);
    }

    // Admin: these tests are about the operations themselves; base filtering is tested through the pipeline.
    internal static OperationContext Context(ShaperArgs args, RequestFlags flags = RequestFlags.None) => new(
        new(new(7), "Builder"), new(1, "chest", null, args, flags), new(new(7)), new WorldFake(),
        ShaperGrant.None with { CanUse = true, Admin = true }, null, null, null, CancellationToken.None);

    internal sealed class ChestFake : IChestBackend
    {
        public bool Available => true;
        public bool LocksAvailable => true;
        public ChestCatalog Catalog => new([new("box", "Chest", new(10), "safe")],
            [new("supplies", "Supplies", new(11), Entries: [new() { Item = new(11) }])], [new(new(20), "Key")]);
        public ChestTarget? Aimed { get; set; } = new(new(42), "Chest", new(1, 2, 3));
        public EntityId? LastSet;
        public LootChestPolicy? Policy;
        public int Placements, Removals, Clears, AimQueries;
        public WorldPosition? Jumped;
        public Queue<LootChestStatus> SetStatuses = new();
        public ChestTarget? ResolveAim(WorldPosition point) { AimQueries++; return Aimed; }
        public ChestTarget? Find(EntityId chest) => chest.Value == 42 ? new(chest, "Chest", new(1, 2, 3)) : null;
        public ChestRecord? Get(EntityId chest) => Find(chest) is { } target ? new(target, Policy ?? new() { Table = "custom:loot" }, true, false, 0) : null;
        public IReadOnlyList<ChestRecord> All => [Get(new(42))!];
        public readonly List<BuildOptions?> SetHistory = [], ClearHistory = [];
        public ChestChange Set(EntityId chest, LootChestPolicy policy, BuildOptions? history = null)
        {
            LastSet = chest; Policy = policy; SetHistory.Add(history);
            return new(SetStatuses.Count == 0 ? LootChestStatus.Ok : SetStatuses.Dequeue());
        }
        public ChestChange Clear(EntityId chest, BuildOptions? history = null) { Clears++; ClearHistory.Add(history); return new(LootChestStatus.Ok); }
        public EntityId Place(ChestLook look, WorldPosition at, BuildOptions options) { Placements++; return new(42); }
        public bool Remove(EntityId chest, BuildOptions options) { Removals++; return true; }
        public Task<bool> Jump(EntityId player, WorldPosition at) { Jumped = at; return Task.FromResult(true); }
    }

    private sealed class PermissionFake : IPermissionSource
    {
        public bool Has(EntityId player, string node) => node == ShaperNodes.Use;
        public IReadOnlyList<string> GroupsOf(EntityId player) => [];
    }

    internal sealed class WorldFake : IShaperWorld
    {
        public bool Available => true;
        public string WhyUnavailable => "";
        public double CellSize => .5;
        public WorldPosition Origin => default;
        public CellPos CellOf(WorldPosition p) => new((int)Math.Floor(p.X * 2), (int)Math.Floor(p.Y * 2), (int)Math.Floor(p.Z * 2));
        public WorldPosition CornerOf(CellPos p) => new(p.X * .5, p.Y * .5, p.Z * .5);
        public IShaperJob StartJob(CellBox box, Func<CellPos, Voxel, Voxel> edit, EditSettings settings) => throw new NotSupportedException();
        public int Groups { get; private set; }
        public readonly List<string> Labels = [];
        public readonly List<GroupFake> Opened = [];
        public IShaperEditGroup BeginGroup(EditSettings settings) { Groups++; Labels.Add(settings.Label); var g = new GroupFake(); Opened.Add(g); return g; }
        public BuildOptions OptionsFor(EditSettings settings) => new();
        public Task<HistoryStep?> Undo(string owner) => Task.FromResult<HistoryStep?>(null);
        public Task<HistoryStep?> Redo(string owner) => Task.FromResult<HistoryStep?>(null);
        public IReadOnlyList<HistoryEntry> History(string owner) => [];
        public IReadOnlyList<HistoryEntry> RedoHistory(string owner) => [];
        public void ConfigureHistory(string owner, int entries, long cells) { }
        public void ForgetHistory(string owner) { }
        public long Release(CellBox box) => 0;
    }
    internal sealed class GroupFake : IShaperEditGroup
    {
        public BuildOptions Options { get; } = new() { Label = "group" };
        public PasteOptions PasteOptions(PasteOptions? from = null) => new();
        public long Commit() => 123;
        public void Dispose() { }
    }
}
