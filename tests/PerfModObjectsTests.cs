using System.Numerics;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>perf-mod: on a world with transactions, an edit's objects go on the same paced transaction as its cells (one undo
/// entry), a few a tick, so there is no technical object cap; the reads before the checks are paced too.</summary>
public sealed class PerfModObjectsTests
{
    private static readonly EntityId Player = ClipboardFixture.Player;
    private readonly FakeWorld world = new();
    private readonly FakePermissions permissions = new();
    private readonly FakeReplies replies = new();
    private readonly ShaperServerSettings settings = new();
    private readonly ShaperServices services;
    private readonly RequestPipeline pipe;
    private readonly Recording props;
    private long tick;
    private uint id;
    /// <summary>Runs at each tick the edit waits for (review: a leave or cancel between two steps).</summary>
    private Action? onTick;

    public PerfModObjectsTests()
    {
        props = new Recording(PropsClearTests.Backend(), () => tick);
        var registry = new OperationRegistry();
        services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        foreach (var op in new IShaperOperation[] { new SetOperation(props), new CopyOperation(props), new CutOperation(props),
            new PasteOperation(props), new MoveOperation(props) })
            registry.Register(op);
        permissions.Grant(Player, ShaperNodes.Admin);
        pipe = new RequestPipeline(services, new ShaperPolicy(permissions, () => settings), replies, null, async () =>
        {
            tick++;
            world.Tick = tick;
            onTick?.Invoke();
            await Task.Yield();
        });
    }

    private Task<OperationOutcome> Run(string op, params string[] words) => Run(op, RequestFlags.None, words);

    private Task<OperationOutcome> Run(string op, RequestFlags flags, params string[] words)
    {
        var p = KilnShaper.CommandLine.ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
        return pipe.Submit(new ShaperCaller(Player, "root"), new ShaperRequest(++id, p.Op, null, p.Args, flags | p.Flags, 7));
    }

    private async Task Select(int x, int y, int z, int xx, int yy, int zz)
    {
        Assert.True((await Run("pos1", $"{x},{y},{z}")).Ok);
        Assert.True((await Run("pos2", $"{xx},{yy},{zz}")).Ok);
    }

    private void Trees(int count, uint first = 1)
    {
        for (uint i = first; i < first + count; i++)
            props.Inner.Live[new(i)] = PropsClearTests.Object(i, PropsClearTests.Tree, new(.25 + i % 4 * .5, .25, .25));
    }

    [Fact]
    public async Task Set_air_takes_more_objects_than_a_copy_holds_in_one_entry_a_few_a_tick()
    {
        settings.EditObjectsPerTick = 1024;
        await Select(0, 0, 0, 3, 0, 0);
        world.Cells[new(0, 0, 0)] = Voxel.Of(5);
        int count = 16_384 + 100; // more than a copy held in one entry before s8-1218
        Trees(count);
        var result = await Run("set", "air");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(count, props.Inner.Removed.Count);
        var group = Assert.Single(world.Groups);
        Assert.Equal(1, group.Commits);
        Assert.All(props.Removals, r => Assert.Same(group.Options, r.Options));
        // At most EditObjectsPerTick removals in any tick, and the cells after the objects, on a tick of their own.
        Assert.All(props.Removals.GroupBy(r => r.Tick), g => Assert.True(g.Count() <= 1024, $"{g.Count()} removals in tick {g.Key}"));
        var write = Assert.Single(Assert.Single(world.PatchSets).Applies);
        Assert.Same(group.Options, write.Options);
        Assert.True(write.Tick > props.Removals.Max(r => r.Tick));
        Assert.Equal(default(Voxel), world.Cells[new(0, 0, 0)]);
        Assert.Contains($"{count:N0} objects", result.Text);
        Assert.Equal(count, result.Data!.GetInt("props"));
    }

    [Fact]
    public async Task Objects_are_read_a_few_a_tick_before_the_checks()
    {
        settings.EditObjectsPerTick = 2;
        await Select(0, 0, 0, 3, 0, 0);
        Trees(40);
        long start = tick;
        var result = await Run("set", RequestFlags.Preview, "air");
        Assert.True(result.Ok, result.Text);
        Assert.Contains("remove 40 objects", result.Text);
        // Four times the objects per tick: 8 contents read in any tick, so 40 objects take at least 5 ticks.
        Assert.All(props.Reads.GroupBy(r => r.Tick), g => Assert.True(g.Count() <= 8, $"{g.Count()} reads in tick {g.Key}"));
        Assert.True(tick - start >= 4);
        Assert.Empty(props.Inner.Removed);
        Assert.Empty(world.Groups);
    }

    [Fact]
    public async Task A_failed_removal_puts_back_everything_the_edit_did()
    {
        await Select(0, 0, 0, 3, 0, 0);
        world.Cells[new(0, 0, 0)] = Voxel.Of(5);
        Trees(10);
        props.FailRemoving = new EntityId(6);
        var result = await Run("set", "air");
        Assert.False(result.Ok);
        Assert.Equal(RefusalCode.WorldRefused, result.Code);
        Assert.Equal("An object couldn't be removed. Everything was put back.", result.Text);
        Assert.Equal([77L], world.UndoneEntries);
        Assert.Empty(world.Written);
    }

    [Theory]
    [InlineData(100, "An object couldn't be removed. Some changes remain; use Undo to put them back.")]
    [InlineData(0, "An object couldn't be removed. Some changes remain, and Undo is off here.")]
    public async Task What_a_failed_removal_leaves_behind_names_undo_only_where_undo_works(int steps, string text)
    {
        settings.HistoryEntries = steps;
        world.UndoEntryCompletes = false;
        await Select(0, 0, 0, 3, 0, 0);
        Trees(10);
        props.FailRemoving = new EntityId(6);
        Assert.Equal(text, (await Run("set", "air")).Text);
    }

    [Fact]
    public async Task A_zone_that_forbids_removing_an_object_refuses_before_anything_is_written()
    {
        await Select(0, 0, 0, 3, 0, 0);
        Trees(10);
        props.Inner.DenyChanges = true;
        var result = await Run("set", "air");
        Assert.False(result.Ok);
        Assert.Empty(props.Inner.Removed);
        Assert.Empty(world.Groups);
    }

    [Fact]
    public async Task Cut_and_paste_with_objects_each_go_on_one_transaction()
    {
        await Select(0, 0, 0, 3, 0, 0);
        world.Cells[new(1, 0, 0)] = Voxel.Of(5);
        Trees(3);
        var cut = await Run("cut");
        Assert.True(cut.Ok, cut.Text);
        Assert.Equal(3, props.Inner.Removed.Count);
        var paste = await Run("paste", "at=0,4,0");
        Assert.True(paste.Ok, paste.Text);
        Assert.Equal(3, props.Inner.PlacedTemplates.Count);
        Assert.Equal(2, world.Groups.Count);
        Assert.All(world.Groups, g => Assert.Equal(1, g.Commits));
        Assert.Equal(Voxel.Of(5).Raw, world.Cells[new(1, 4, 0)].Raw);
    }

    /// <summary>Tables with a candle on each, the tables first.</summary>
    private void Tables(int count)
    {
        for (uint i = 1; i <= count; i++)
        {
            var at = new WorldPosition(.25 + i % 4 * .5, .25, .25);
            props.Inner.Live[new(i)] = PropsClearTests.Object(i, PropsClearTests.Tree, at);
            props.Inner.Live[new(1000 + i)] = PropsClearTests.Object(1000 + i, PropsClearTests.Tree, at);
            props.Inner.Attached[new(1000 + i)] = new(i);
        }
    }

    [Theory]
    [InlineData("set", "air")]
    [InlineData("cut", null)]
    [InlineData("move", "4 up")]
    public async Task What_is_attached_to_an_object_goes_before_it(string op, string? args)
    {
        settings.EditObjectsPerTick = 1;
        await Select(0, 0, 0, 3, 0, 0);
        world.Cells[new(0, 0, 0)] = Voxel.Of(5);
        Tables(20);
        int lost = 0;
        onTick = () => lost += props.Inner.DestroyLoose();
        var result = await Run(op, args?.Split(' ') ?? []);
        onTick = null;
        Assert.True(result.Ok, result.Text);
        Assert.Equal(0, lost);
        Assert.Equal(40, props.Inner.Removed.Count);
    }

    /// <summary>Objects side by side that were placed a moment ago, all hanging on the first.</summary>
    private void Fresh(uint count)
    {
        Trees((int)count);
        for (uint i = 1; i <= count; i++)
        {
            props.Inner.Fresh.Add(new(i));
            if (i > 1) props.Inner.Attached[new(i)] = new(1);
        }
    }

    [Theory]
    [InlineData("set", "air")]
    [InlineData("cut", null)]
    [InlineData("move", "4 up")]
    public async Task Objects_placed_a_moment_ago_all_go_with_the_edit(string op, string? args)
    {
        settings.EditObjectsPerTick = 5; // all twenty are asked in one tick, and go in four
        await Select(0, 0, 0, 3, 0, 0);
        world.Cells[new(0, 0, 0)] = Voxel.Of(5);
        Fresh(20);
        long start = tick;
        var preview = await Run(op, RequestFlags.Preview, args?.Split(' ') ?? []);
        Assert.True(preview.Ok, preview.Text);
        Assert.InRange(tick - start, 0, 15); // a preview has nothing to wait for
        // As if placed right when the edit asks what they hang on: the game gets to the first one, which carries the rest, 15 ticks later.
        int lost = 0, looks = 0;
        props.Inner.Fresh.Clear();
        props.OnAttached = () =>
        {
            props.OnAttached = null;
            looks = 0;
            for (uint i = 1; i <= 20; i++) props.Inner.Fresh.Add(new(i));
        };
        onTick = () => lost += props.Inner.Look(++looks);
        var result = await Run(op, args?.Split(' ') ?? []);
        onTick = null;
        Assert.True(result.Ok, result.Text);
        Assert.Equal(0, lost);
        Assert.Equal(20, props.Inner.Removed.Count);
    }

    [Theory]
    [InlineData("set", "air", 2)]
    [InlineData("set", "air", 3)]
    [InlineData("set", "air", 4)]
    [InlineData("set", "air", 5)]
    [InlineData("set", "air", 6)]
    [InlineData("set", "air", 25)]
    [InlineData("cut", null, 25)]
    [InlineData("move", "4 up", 25)]
    public async Task Canceling_the_wait_for_them_changes_nothing_and_takes_no_materials(string op, string? args, int tick)
    {
        settings.EditObjectsPerTick = 2;
        settings.RequireMaterials = true;
        settings.AdminsBuildFree = false;
        var bank = new ClipboardStopTests.Bank { Stock = 1000 };
        services.Materials = bank;
        await Select(0, 0, 0, 3, 0, 0);
        world.Cells[new(0, 0, 0)] = Voxel.Of(5);
        Fresh(20);
        int waits = 0;
        onTick = () => { if (++waits == tick) Assert.True(pipe.Cancel(Player, 0)); };
        // On one thread, as on a server: a tick can't come before the request is known as running, and its cancel misses it.
        using var server = new TickThread();
        var result = await server.Run(() => Run(op, args?.Split(' ') ?? []));
        onTick = null;
        Assert.False(result.Ok);
        Assert.Equal("Stopped. Nothing was changed.", result.Text);
        Assert.Equal(tick, waits);
        Assert.Equal(1000, bank.Stock);
        Assert.Empty(props.Inner.Removed);
        Assert.Empty(world.Groups);
        Assert.Equal(Voxel.Of(5), world.Cells[new(0, 0, 0)]);
    }

    [Fact]
    public async Task A_paste_puts_its_blocks_first_and_then_its_objects_from_the_ground_up()
    {
        settings.EditObjectsPerTick = 1;
        await Select(0, 0, 0, 3, 3, 0);
        world.Cells[new(1, 0, 0)] = Voxel.Of(5);
        props.Inner.Live[new(1)] = PropsClearTests.Object(1, PropsClearTests.Tree, new(.25, 1.25, .25));
        props.Inner.Live[new(2)] = PropsClearTests.Object(2, PropsClearTests.Tree, new(.75, .25, .25));
        Assert.True((await Run("copy")).Ok);
        int blocks = -1;
        props.Inner.Changing = () => { if (blocks < 0) blocks = world.Cells.GetValueOrDefault(new(1, 8, 0)).Raw; };
        var paste = await Run("paste", "at=0,8,0");
        Assert.True(paste.Ok, paste.Text);
        Assert.Equal(Voxel.Of(5).Raw, blocks);
        Assert.Equal(new[] { 4.25, 5.25 }, props.Inner.Placements.Select(p => p.Position.Y));
    }

    [Fact]
    public async Task Canceling_a_move_while_its_objects_go_puts_it_all_back()
    {
        settings.EditObjectsPerTick = 1;
        await Select(0, 0, 0, 3, 0, 0);
        Trees(6);
        props.OnRemove = n => { if (n == 2) Assert.True(pipe.Cancel(Player, 0)); };
        var result = await Run("move", "4", "up");
        Assert.False(result.Ok);
        Assert.Contains("back", result.Text);
        Assert.Equal([77L], world.UndoneEntries);
    }

    [Fact]
    public async Task Leaving_while_a_moves_objects_go_puts_it_all_back_before_the_players_history_is_dropped()
    {
        // review: leaving cancels the move and then forgets the player's history; the put-back must come first, or the
        // objects placed so far stay as copies next to the ones not yet removed.
        settings.EditObjectsPerTick = 1;
        await Select(0, 0, 0, 3, 0, 0);
        Trees(6);
        onTick = () => { if (props.Removals.Count == 2) { onTick = null; pipe.Forget(Player); } };
        var result = await Run("move", "4", "up");
        Assert.False(result.Ok);
        Assert.Equal("Stopped. Everything it changed is back as it was.", result.Text);
        Assert.Equal([77L], world.UndoneEntries);
        Assert.Single(world.Forgotten);
    }

    [Fact]
    public async Task A_paste_canceled_while_its_objects_go_keeps_what_stands_and_says_so()
    {
        settings.EditObjectsPerTick = 1;
        await Select(0, 0, 0, 3, 0, 0);
        world.Cells[new(1, 0, 0)] = Voxel.Of(5);
        Trees(3);
        Assert.True((await Run("copy")).Ok);
        onTick = () => { if (props.Inner.PlacedTemplates.Count == 2) { onTick = null; Assert.True(pipe.Cancel(Player, 0)); } };
        var paste = await Run("paste", "at=0,4,0");
        Assert.True(paste.Ok, paste.Text);
        Assert.StartsWith("Stopped partway", paste.Text);
        Assert.Contains("2 objects", paste.Text);
        Assert.Equal(Voxel.Of(5).Raw, world.Cells[new(1, 4, 0)].Raw);
        Assert.Empty(world.UndoneEntries);
    }

    [Fact]
    public async Task A_move_of_objects_alone_removes_and_places_no_more_in_a_tick_than_the_server_allows()
    {
        settings.EditObjectsPerTick = 4;
        await Select(0, 0, 0, 3, 0, 0);
        Trees(6);
        var result = await Run("move", "4", "up");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(6, props.Removals.Count);
        Assert.Equal(6, props.Placed.Count);
        Assert.All(props.Removals.Select(r => r.Tick).Concat(props.Placed).GroupBy(t => t), g => Assert.True(g.Count() <= 4, $"{g.Count()} changes in tick {g.Key}"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(64)]
    public async Task A_loot_chests_copy_that_could_not_be_kept_empty_never_stays_after_a_cancel(int steps)
    {
        settings.HistoryEntries = steps;
        world.CellHistory = new FakeCellHistory(world);
        await Select(0, 0, 0, 3, 0, 0);
        world.Cells[new(1, 0, 0)] = Voxel.Of(5);
        props.Inner.Live[new(1)] = PropsClearTests.Object(1, PropsClearTests.WorldChest, new(.25, .25, .25));
        Assert.True((await Run("copy")).Ok);
        var guard = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var told = new TaskCompletionSource<EntityId>(TaskCreationOptions.RunContinuationsAsynchronously);
        props.Inner.PendingGuard = guard.Task;
        props.OnGuard = told.SetResult;
        var pasting = Run("paste", "at=0,4,0");
        var copy = await told.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.True(pipe.Cancel(Player, 0));
        guard.SetResult(false);
        var result = await pasting;
        Assert.False(result.Ok);
        // With undo off nothing else can take it away; with undo the paste's own entry does (the fake only counts that).
        if (steps == 0) Assert.False(Assert.Single(props.Removals, r => r.Entity == copy).Options.Journal);
        else Assert.Single(world.UndoneEntries);
        Assert.True(props.Inner.Live.ContainsKey(new(1)));
    }

    /// <summary>The props fake, recording the tick of every placement, removal and contents read.</summary>
    private sealed class Recording(PropsBackendFake inner, Func<long> tick) : IPropWorld
    {
        public PropsBackendFake Inner { get; } = inner;
        public List<(EntityId Entity, BuildOptions Options, long Tick)> Removals { get; } = [];
        public List<(EntityId Entity, long Tick)> Reads { get; } = [];
        public EntityId? FailRemoving { get; set; }
        public Action<int>? OnRemove { get; set; }
        public List<long> Placed { get; } = [];
        public Action<EntityId>? OnGuard { get; set; }
        public PropCatalogue Catalogue => Inner.Catalogue;
        public PlacedProp? Get(EntityId entity) => Inner.Get(entity);
        public IReadOnlyList<PlacedProp> Query(CellBox box) => Inner.Query(box);
        public PropActionResult MayChange(EntityId player, WorldPosition position, bool removal) => Inner.MayChange(player, position, removal);
        public PropIdentityState IdentityState(EntityId entity) => Inner.IdentityState(entity);
        public EntityId Place(PropTemplate template, WorldPosition position, Quaternion rotation, uint usedItem, BuildOptions options, float? scale = null)
        {
            Placed.Add(tick());
            return Inner.Place(template, position, rotation, usedItem, options, scale);
        }
        public Task<bool> SuppressRandomLoot(EntityId entity)
        {
            OnGuard?.Invoke(entity);
            return Inner.SuppressRandomLoot(entity);
        }
        public bool Remove(EntityId entity, BuildOptions options)
        {
            if (entity == FailRemoving) return false;
            Removals.Add((entity, options, tick()));
            OnRemove?.Invoke(Removals.Count);
            return Inner.Remove(entity, options);
        }
        public Action? OnAttached { get; set; }
        public EntityId? AttachedTo(EntityId entity)
        {
            OnAttached?.Invoke();
            return Inner.AttachedTo(entity);
        }
        public bool Settling(EntityId entity) => Inner.Settling(entity);
        public int? ItemsInside(EntityId entity)
        {
            Reads.Add((entity, tick()));
            return Inner.ItemsInside(entity);
        }
    }
}
