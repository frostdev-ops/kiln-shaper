using System.Numerics;
using System.Reflection;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Share;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>A paste or repeat onto what already stands there (UXB-12), and what the clipboard tools cost and keep on the
/// server (PERF-7, PERF-14).</summary>
public sealed class ClipboardReuseTests
{
    private const string PreviewKey = "m11.clipboard.preview";
    private static readonly EntityId Copied = new(31);
    private readonly PropsBackendFake props = new();
    private readonly ClipboardFixture f = new();

    public ClipboardReuseTests()
    {
        foreach (var op in new ClipboardOperation[] { new CopyOperation(props), new CutOperation(props), new PasteOperation(props), new StackOperation(props), new MoveOperation(props) })
            f.Services.Registry.Register(op);
    }

    private async Task CopyRoom()
    {
        await f.Select(0, 0, 0, 3, 3, 3);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(140);
        props.Live[Copied] = PropsFixture.Chair(Copied, new(.75, .25, 1.1)) with { Rotation = Quaternion.CreateFromYawPitchRoll(.7f, -.4f, .2f), Scale = new(2f) };
        Assert.True((await f.Run("copy")).Ok);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_paste_right_where_it_was_copied_puts_no_object_on_top_of_itself(bool patches)
    {
        f.World.PatchCells = patches;
        await CopyRoom();
        var preview = await f.RunFlags("paste", RequestFlags.Preview, "at=0,0,0");
        Assert.Equal(0, preview.Data!.GetInt("props"));
        Assert.Contains("1 object already there", preview.Text);
        var pasted = await f.Run("paste", "at=0,0,0");
        Assert.True(pasted.Ok, pasted.Text);
        Assert.Contains("1 object already there", pasted.Text);
        Assert.Empty(props.Placements);
        // Elsewhere, and there a second time.
        Assert.True((await f.Run("paste", "at=20,0,0")).Ok);
        Assert.Single(props.Placements);
        Assert.Contains("1 object already there", (await f.Run("paste", "at=20,0,0")).Text);
        Assert.Single(props.Placements);
    }

    // DATA-3: the game drops an object outside every base at the next restart, so a paste says so before and after.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_paste_outside_a_base_says_that_its_objects_go_at_the_next_restart(bool patches)
    {
        const string goes = "1 object is outside a base: the game removes it at the next restart.";
        f.World.PatchCells = patches;
        await CopyRoom();
        Assert.Contains(goes, (await f.RunFlags("paste", RequestFlags.Preview, "at=20,0,0")).Text);
        Assert.Contains(goes, (await f.Run("paste", "at=20,0,0")).Text);
        f.Guard.Bases.Add(new TouchedBase("Ada's base", new CellBox(36, -4, -4, 20, 20, 20), true, ""));
        Assert.DoesNotContain("outside a base", (await f.RunFlags("paste", RequestFlags.Preview, "at=40,0,0")).Text);
        var inside = await f.Run("paste", "at=40,0,0");
        Assert.True(inside.Ok, inside.Text);
        Assert.DoesNotContain("outside a base", inside.Text);
    }

    [Fact]
    public async Task Another_kind_turn_size_or_place_is_another_object()
    {
        await CopyRoom();
        var there = props.Live[Copied];
        int placed = 0;
        foreach (var other in (PlacedProp[])[
            there with { Rotation = Quaternion.CreateFromYawPitchRoll(.8f, -.4f, .2f) }, there with { Scale = new(2.2f) },
            there with { Position = new(.8, .25, 1.1) }, there with { Template = Guid.NewGuid() }])
        {
            props.Live.Clear();
            props.Live[Copied] = other;
            Assert.True((await f.Run("paste", "at=0,0,0")).Ok);
            Assert.Equal(++placed, props.Placements.Count);
        }
        // The same turn written the other way round, a hair off, is the same object.
        props.Live.Clear();
        props.Live[Copied] = there with { Rotation = Quaternion.Negate(there.Rotation), Position = new(.7505, .25, 1.0995) };
        Assert.True((await f.Run("paste", "at=0,0,0")).Ok);
        Assert.Equal(placed, props.Placements.Count);
    }

    [Fact]
    public async Task An_object_taken_away_after_the_preview_is_placed()
    {
        await CopyRoom();
        var preview = await f.RunFlags("paste", RequestFlags.Preview, "at=0,0,0");
        props.Live.Clear();
        var pasted = await f.Run("paste", "at=0,0,0", $"preview.token={preview.Data!.GetString("preview.token")}");
        Assert.True(pasted.Ok, pasted.Text);
        Assert.Single(props.Placements);
    }

    [Fact]
    public async Task Repeating_twice_places_the_copies_once_and_a_move_onto_a_twin_still_moves()
    {
        await CopyRoom();
        props.Live[Copied] = props.Live[Copied] with { Scale = Vector3.One };
        Assert.True((await f.Run("stack", "2", "east")).Ok);
        Assert.Equal(2, props.Placements.Count);
        Assert.Contains("2 objects already there", (await f.Run("stack", "2", "east")).Text);
        Assert.Equal(2, props.Placements.Count);
        var moved = await f.Run("move", "4", "east");
        Assert.True(moved.Ok, moved.Text);
        Assert.Equal(3, props.Placements.Count);
        Assert.Equal([Copied], props.Removed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Materials_are_counted_only_when_building_costs_them_and_off_the_tick(bool costs)
    {
        using var tick = new TickThread();
        await CopyRoom();
        if (costs) { f.Settings.RequireMaterials = true; f.Settings.AdminsBuildFree = false; f.Services.Materials = new ClipboardStopTests.Bank { Stock = 100 }; }
        var tasks = new PoolTasks();
        f.Services.Tasks = tasks;
        Assert.True((await tick.Run(() => f.RunFlags("paste", RequestFlags.Preview, "at=20,0,0"))).Ok);
        Assert.Equal(costs ? 1 : 0, tasks.Runs.Count(r => r.Name == "shaper.costs"));
        var pasted = await tick.Run(() => f.Run("paste", "at=20,0,0"));
        Assert.True(pasted.Ok, pasted.Text);
        Assert.Equal(costs ? 2 : 0, tasks.Runs.Count(r => r.Name == "shaper.costs"));
        Assert.All(tasks.Runs, r => Assert.NotEqual(tick.ThreadId, r.Thread));
    }

    [Fact]
    public async Task An_expired_paste_preview_is_let_go()
    {
        await CopyRoom();
        Assert.True((await f.RunFlags("paste", RequestFlags.Preview, "at=20,0,0")).Ok);
        var held = f.Pipe.StateOf(ClipboardFixture.Player).Extra;
        var memory = ClipboardMemory.For(f.Services);
        memory.Sweep(Environment.TickCount64 + 20_000);
        Assert.True(held.ContainsKey(PreviewKey));
        memory.Sweep(Environment.TickCount64 + 31_000);
        Assert.False(held.ContainsKey(PreviewKey));
    }

    [Fact]
    public void The_servers_tick_lets_go_of_expired_previews_only()
    {
        string root = Path.Combine(Environment.GetEnvironmentVariable("SHAPER_TEST_TEMP") ?? AppContext.BaseDirectory, "memory-" + Guid.NewGuid().ToString("N"));
        try
        {
            var context = (ModContext)Activator.CreateInstance(typeof(ModContext), BindingFlags.Instance | BindingFlags.NonPublic,
                null, [new ModInfo("kiln-shaper", "Shaper", "1", root), null, root], null)!;
            using var runtime = new ShareServerRuntime(context, f.Services);
            var state = new PlayerShaperState(ClipboardFixture.Player);
            var memory = ClipboardMemory.For(f.Services);
            memory.Keep(state, "old", new object(), Environment.TickCount64 - 1);
            memory.Keep(state, "new", new object(), Environment.TickCount64 + 30_000);
            typeof(TickEvents).GetMethod("RaisePre", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(context.Tick, [default(TickInfo)]);
            Assert.Equal(["new"], state.Extra.Keys);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void A_decoded_Blueprint_nobody_uses_is_let_go()
    {
        byte[] file = Guid.NewGuid().ToByteArray();
        DecodeCache.Put(file, new(new(() => throw new InvalidOperationException()), new(0, 0, 0, 1, 1, 1), [], default, .5));
        DecodeCache.ForgetIdle(Environment.TickCount64 - ClipboardMemory.IdleMs);
        Assert.True(DecodeCache.TryGet(file, out _));
        DecodeCache.ForgetIdle(Environment.TickCount64 + 1000);
        Assert.False(DecodeCache.TryGet(file, out _));
    }
}
