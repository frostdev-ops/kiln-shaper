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
    public async Task A_paste_right_where_it_was_copied_puts_no_object_on_top_of_itself(bool paced)
    {
        f.World.DirectCells = paced;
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
}
