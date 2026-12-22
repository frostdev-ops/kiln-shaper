using Kiln;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Props;
using KilnShaper.Protocol;
using Xunit;
using static KilnShaper.Tests.PropsClearTests;

namespace KilnShaper.Tests;

/// <summary>ux-shapes: a preview says how many containers stay for their items, and the card's one-time switch takes them too
/// (<c>confirm=1</c> with the request). Typed commands had only the word <c>confirm</c>.</summary>
public sealed class KeptChestsTests
{
    private readonly PropsBackendFake props = Backend();
    private readonly ClipboardFixture f = new();
    private uint id = 5000;

    public KeptChestsTests()
    {
        foreach (var op in new IShaperOperation[] { new SetOperation(props), new ExcavateOperation(props), new ClearCubeOperation(props), new ArchOperation(props),
            new CutOperation(props), new MoveOperation(props), new CopyOperation(props), new DeletePropsOperation(props) })
            f.Services.Registry.Register(op);
    }

    // As the panel sends it: named values, no typed words.
    private Task<OperationOutcome> Send(string op, string settings, bool preview, bool alsoFull)
    {
        var args = new ShaperArgs();
        foreach (string pair in settings.Split(' ', StringSplitOptions.RemoveEmptyEntries)) args.Set(pair.Split('=')[0], pair.Split('=')[1]);
        if (alsoFull) args.Set("confirm", "1");
        return f.Pipe.Submit(new(ClipboardFixture.Player, "builder"), new(++id, op, null, args, preview ? RequestFlags.Preview : RequestFlags.None, 1));
    }

    private async Task Area(int x = 7, int y = 7, int z = 7)
    {
        f.World.DirectCells = true; // the fakes from audit-upkeep on are always so: this line goes with them
        f.World.PatchCells = f.World.ReadsInPlace = f.World.OccupancyFromVoxel = true;
        await f.Select(0, 0, 0, x, y, z);
        f.World.Cells[new(3, 0, 3)] = Voxel.Of(5);
        props.Live[new(32)] = Object(32, Tree, new(1.75, .75, 1.75));
        props.Live[new(33)] = Object(33, Station, new(1.75, .25, 1.75));      // can't be checked for items
        props.Live[new(35)] = Object(35, WorldChest, new(1.75, .25, 2.25));   // full
        props.Live[new(36)] = Object(36, WorldChest, new(1.75, .75, 2.25));   // empty
        props.ItemsIn[new(33)] = null;
        props.ItemsIn[new(35)] = 4;
    }

    [Theory]
    [InlineData("set", "material=0")]
    [InlineData("excavate", "")]
    [InlineData("clearcube", "size=8 anchor=bottom at=4,0,4")]
    [InlineData("arch", "material=200 open=1")]
    [InlineData("cut", "")]
    [InlineData("move", "cells=1 direction=up")]
    [InlineData("prop-delete", "")]
    public async Task The_preview_counts_what_stays_for_its_items_and_the_switch_takes_it(string op, string settings)
    {
        await Area();
        var plain = await Send(op, settings, preview: true, alsoFull: false);
        Assert.True(plain.Ok, plain.Text);
        Assert.Equal(2, plain.Data!.GetInt(AreaObjects.KeptItemsKey));
        var switched = await Send(op, settings, preview: true, alsoFull: true);
        Assert.True(switched.Ok, switched.Text);
        Assert.False(switched.Data!.Has(AreaObjects.KeptItemsKey));
        Assert.Empty(props.Removed);

        var done = await Send(op, settings, preview: false, alsoFull: true);
        Assert.True(done.Ok, done.Text);
        Assert.Contains(new EntityId(35), props.Removed);
        Assert.Contains(new EntityId(33), props.Removed);
    }

    [Theory]
    [InlineData("excavate", "")]
    [InlineData("prop-delete", "")]
    public async Task Without_the_switch_they_stay(string op, string settings)
    {
        await Area();
        var done = await Send(op, settings, preview: false, alsoFull: false);
        Assert.True(done.Ok, done.Text);
        Assert.Equal([new(32), new(36)], props.Removed.OrderBy(e => e.Value));
        Assert.False(done.Data!.Has(AreaObjects.KeptItemsKey)); // only the preview offers it
    }

    [Fact]
    public async Task Nothing_is_offered_where_nothing_stays_for_its_items()
    {
        await Area();
        props.ItemsIn.Clear();
        Assert.False((await Send("excavate", "", preview: true, alsoFull: false)).Data!.Has(AreaObjects.KeptItemsKey));
        props.ItemsIn[new(35)] = 4;
        Assert.False((await Send("excavate", "props=0", preview: true, alsoFull: false)).Data!.Has(AreaObjects.KeptItemsKey));
        Assert.False((await Send("copy", "", preview: true, alsoFull: false)).Data!.Has(AreaObjects.KeptItemsKey)); // a copy takes nothing away
    }

    [Fact]
    public async Task A_big_area_made_in_parts_counts_them_too()
    {
        f.Settings.EditPartCells = 32_768;
        await Area(39, 19, 44);
        for (int x = 0; x < 40; x++) for (int z = 0; z < 45; z++) f.World.Cells[new(x, 0, z)] = Voxel.Of(5);
        var preview = await Send("excavate", "", preview: true, alsoFull: false);
        Assert.True(preview.Ok, preview.Text);
        Assert.Equal(2, preview.Data!.GetInt(AreaObjects.KeptItemsKey));
    }
}
