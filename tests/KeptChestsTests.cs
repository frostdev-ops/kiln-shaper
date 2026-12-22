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

    // Only the two that stay for their items are left in the area.
    private async Task OnlyKept(int x = 7, int y = 7, int z = 7)
    {
        await Area(x, y, z);
        f.World.Cells.Clear();
        props.Live.Remove(new(32));
        props.Live.Remove(new(36));
    }

    [Theory]
    [InlineData("set", "material=0")]
    [InlineData("excavate", "")]
    [InlineData("clearcube", "size=8 anchor=bottom at=4,0,4")]
    [InlineData("prop-delete", "")]
    public async Task Where_only_those_are_left_the_refusal_has_the_number(string op, string settings)
    {
        await OnlyKept();
        var refused = await Send(op, settings, preview: true, alsoFull: false);
        Assert.False(refused.Ok);
        Assert.Contains("nothing", refused.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, refused.Data!.GetInt(AreaObjects.KeptItemsKey));
        Assert.True((await Send(op, settings, preview: true, alsoFull: true)).Ok); // so the switch has something to do
        Assert.Empty(props.Removed);

        Assert.Null((await Send(op, settings, preview: false, alsoFull: false)).Data); // only the preview offers it
        props.Live.Clear();
        Assert.Null((await Send(op, settings, preview: true, alsoFull: false)).Data); // nothing is there at all
    }

    [Fact]
    public async Task A_big_area_with_only_those_left_has_the_number_too()
    {
        f.Settings.EditPartCells = 32_768;
        await OnlyKept(39, 19, 44);
        var refused = await Send("excavate", "", preview: true, alsoFull: false);
        Assert.False(refused.Ok);
        Assert.Equal(2, refused.Data!.GetInt(AreaObjects.KeptItemsKey));
    }

    [Fact]
    public void The_number_goes_with_the_refusal_and_older_versions_read_it_without()
    {
        static ShaperRefusal Read(Action<NetWriter> write)
        {
            var w = new NetWriter();
            write(w);
            var r = new NetReader(w.ToArray());
            var read = ShaperRefusal.Decode(ref r);
            Assert.Equal(0, r.Remaining);
            return read;
        }
        static void Old(NetWriter w) => w.VarUInt(7).String("excavate").Byte((byte)RefusalCode.BadArguments).String("Nothing.");

        var sent = new ShaperRefusal(7, "excavate", RefusalCode.BadArguments, "Nothing.", Data: new ShaperArgs().Set(AreaObjects.KeptItemsKey, 2));
        Assert.Equal(2, Read(sent.Encode).Data!.GetInt(AreaObjects.KeptItemsKey));
        Assert.Null(Read(Old).Data); // from an older server
        Assert.Null(Read(sent.Encode).Names);
        var named = sent with { Names = [new("Iron Ore", new(7))] };
        Assert.Equal(named.Names, Read(named.Encode).Names);
        Assert.Equal(2, Read(named.Encode).Data!.GetInt(AreaObjects.KeptItemsKey));
        Assert.Null(Read((named with { Data = null }).Encode).Data);
        // Without a number the bytes are the older version's; with one they start the same.
        NetWriter plain = new(), old = new(), with = new();
        (sent with { Data = null }).Encode(plain);
        Old(old);
        sent.Encode(with);
        Assert.Equal(old.ToArray(), plain.ToArray());
        Assert.Equal(old.ToArray(), with.ToArray()[..old.ToArray().Length]);
    }

    // The server protects a chest with items from every change; confirm is only the second word it takes.
    [Fact]
    public async Task A_protected_chest_needs_include_protected_objects_before_the_switch_helps()
    {
        await Area();
        f.Guard.Protected.Add((new(3, 0, 4, 1, 1, 1), new(new(35), "Chest with items in it", new(1.75, .25, 2.25))));
        Assert.True((await f.RunFlags("prop-delete", RequestFlags.Preview)).Ok); // it stays, so it is in nobody's way
        Assert.Equal(RefusalCode.Protected, (await f.Run("prop-delete", "confirm=1")).Code);
        Assert.Empty(props.Removed);
        Assert.True((await f.RunFlags("prop-delete", RequestFlags.IncludeProtected, "confirm=1")).Ok);
        Assert.Contains(new EntityId(35), props.Removed);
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
