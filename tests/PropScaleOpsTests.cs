using System.Numerics;
using Kiln;
using KilnShaper.Core.Schematics;
using KilnShaper.Ops;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>s6-adopt item 4: Kiln 32.17 places a prop at a size (<c>BuildOptions.Scale</c>, needs <c>Build.PropScaleAvailable</c>),
/// so a scaled prop keeps its size when Shaper moves, turns, copies, pastes, stacks, saves or loads it. A size of 1 is sent as
/// none (the template's own), so unscaled props place exactly as before.</summary>
public sealed class PropScaleOpsTests
{
    private static readonly CuboidSelection Area = new(new(0, 0, 0, 8, 8, 8));

    [Theory]
    [InlineData("prop-move")]
    [InlineData("prop-rotate")]
    [InlineData("prop-duplicate")]
    public async Task Moving_turning_and_copying_keep_a_scaled_prop_s_size(string id)
    {
        var f = new PropsFixture();
        f.Props.Live[new(10)] = PropsFixture.Chair(new(10), new(1, 2, 3)) with { Scale = new(2.5f) };
        f.Props.Live[new(11)] = PropsFixture.Chair(new(11), new(2, 2, 3));
        PropEditOperation op = id switch
        {
            "prop-move" => new MovePropsOperation(f.Props), "prop-rotate" => new RotatePropsOperation(f.Props),
            _ => new DuplicatePropsOperation(f.Props),
        };
        var ctx = f.Context(id, new ShaperArgs().Set("dx", 1).Set("yaw", 90), selection: Area);
        op.Footprint(ctx, out var refusal);
        Assert.Null(refusal);
        var result = await op.RunAsync(ctx);
        Assert.True(result.Ok, result.Text);
        Assert.Equal(2, f.Props.Scales.Count);
        Assert.Contains(2.5f, f.Props.Scales);
        Assert.Contains(null, f.Props.Scales); // the unscaled chair: the template's own size, as before
    }

    [Fact]
    public void A_prop_stretched_unevenly_is_refused_because_Kiln_places_one_size()
    {
        var f = new PropsFixture();
        f.Props.Live[new(10)] = PropsFixture.Chair(new(10), new(1, 2, 3)) with { Scale = new(2, 1, 1) };
        var ctx = f.Context("prop-move", new ShaperArgs().Set("dx", 1), selection: Area);
        new MovePropsOperation(f.Props).Footprint(ctx, out var refusal);
        Assert.NotNull(refusal);
        Assert.Contains("stretched", refusal.Text);
        Assert.Empty(f.Props.Placements);
    }

    [Fact]
    public async Task Removing_a_resized_prop_keeps_its_size_on_undo_but_an_uneven_stretch_is_named()
    {
        var f = new PropsFixture();
        f.Props.Live[new(10)] = PropsFixture.Chair(new(10), new(1, 2, 3)) with { Scale = new(2) };
        var op = new DeletePropsOperation(f.Props);
        var ctx = f.Context("prop-delete", new ShaperArgs(), RequestFlags.Preview, Area);
        op.Footprint(ctx, out var refusal);
        Assert.Null(refusal);
        var result = await op.RunAsync(ctx);
        Assert.True(result.Ok, result.Text);
        // s8-1218: Kiln 32.18's undo puts a removed object back at the size it had, so the reply no longer warns about it.
        Assert.DoesNotContain("usual size", result.Text);
        // an uneven stretch too
        f.Props.Live[new(10)] = PropsFixture.Chair(new(10), new(1, 2, 3)) with { Scale = new(2, 1, 1) };
        ctx = f.Context("prop-delete", new ShaperArgs(), RequestFlags.Preview, Area);
        op.Footprint(ctx, out refusal);
        var uneven = (await op.RunAsync(ctx)).Text;
        Assert.Contains("1 object stretched unevenly comes back unstretched if you undo.", uneven); // Kiln places one even size
        Assert.DoesNotContain("normal size", uneven);
    }

    private static ClipboardFixture WithProps(PropsBackendFake props)
    {
        var f = new ClipboardFixture();
        foreach (var op in new ClipboardOperation[] { new CopyOperation(props), new CutOperation(props), new PasteOperation(props),
            new StackOperation(props), new MoveOperation(props), new SchemOperation(props) })
            f.Services.Registry.Register(op);
        return f;
    }

    [Fact]
    public async Task Copy_and_paste_keep_a_scaled_object_s_size()
    {
        var props = new PropsBackendFake();
        var f = WithProps(props);
        await f.Select(0, 0, 0, 1, 1, 1);
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(.25, .25, .25)) with { Scale = new(3) };
        props.Live[new(32)] = PropsFixture.Chair(new(32), new(.75, .25, .25));
        var copy = await f.Run("copy");
        Assert.True(copy.Ok, copy.Text);
        var result = await f.Run("paste", "at=8,0,0");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(2, props.Scales.Count);
        Assert.Contains(3f, props.Scales);
        Assert.Contains(null, props.Scales);
    }

    [Fact]
    public async Task Stack_and_move_keep_a_scaled_object_s_size()
    {
        var props = new PropsBackendFake();
        var f = WithProps(props);
        await f.Select(0, 0, 0, 0, 0, 0);
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(.25, .25, .25)) with { Scale = new(.5f) };
        var stack = await f.Run("stack", "3", "east");
        Assert.True(stack.Ok, stack.Text);
        Assert.Equal([.5f, .5f, .5f], props.Scales);
        props.Scales.Clear();
        var move = await f.Run("move", "2", "east");
        Assert.True(move.Ok, move.Text);
        Assert.Equal(.5f, Assert.Single(props.Scales));
    }

    [Fact]
    public async Task Without_prop_sizes_on_the_server_a_scaled_object_is_left_out_not_shrunk()
    {
        var props = new PropsBackendFake { ScaleAvailable = false };
        var f = WithProps(props);
        await f.Select(0, 0, 0, 1, 1, 1);
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(.25, .25, .25)) with { Scale = new(3) };
        props.Live[new(32)] = PropsFixture.Chair(new(32), new(.75, .25, .25));
        // props-clear: the copy goes ahead without the object it can't place at its size, and says so.
        var copy = await f.Run("copy");
        Assert.True(copy.Ok, copy.Text);
        Assert.Contains("1 resized object was left out: this server can't place objects at a different size.", copy.Text);
        Assert.True((await f.Run("paste", "at=8,0,0")).Ok);
        Assert.Null(Assert.Single(props.Scales));
    }

    [Fact]
    public async Task A_Blueprint_keeps_a_scaled_object_s_size_through_save_and_load()
    {
        var f = new ClipboardFixture();
        var props = new PropsBackendFake();
        f.Services.Registry.Register(new SchemOperation(props));
        f.Services.Registry.Register(new PasteOperation(props));
        await f.Select(0, 0, 0, 1, 1, 1);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(.25, .25, .25));
        props.Live[new(32)] = PropsFixture.Chair(new(32), new(.75, .25, .25)) with { Scale = new(1.75f) };
        var saved = await f.Run("schem", "save", "statues");
        Assert.True(saved.Ok, saved.Text);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "statues", out var bytes));
        var header = SchematicHeaders.Read(new MemoryStream(bytes)).Shaper!;
        Assert.Equal(1.75f, Assert.Single(header.PropScales!).Value);
        Assert.True((await f.Run("schem", "load", "statues")).Ok);
        var pasted = await f.Run("paste", "at=8,0,0");
        Assert.True(pasted.Ok, pasted.Text);
        Assert.Equal(2, props.Scales.Count);
        Assert.Contains(1.75f, props.Scales);
        Assert.Contains(null, props.Scales);
    }

    [Fact]
    public void Kiln_keeps_the_sizes_Shaper_sets_after_a_restart_because_the_manifest_lists_the_transform_write()
    {
        // Kiln keeps a BuildOptions.Scale beside the save only for a mod that lists CurrentTransform under "writes";
        // Kiln.Sdk adds it only for World.SetTransformScale, so Shaper's project adds it itself.
        string root = TuningTests.FindRoot();
        Assert.Contains("CurrentTransform", File.ReadAllText(Path.Combine(root, "KilnShaper.csproj")));
        var built = Directory.EnumerateFiles(Path.Combine(root, "bin"), "kiln.mod.json", SearchOption.AllDirectories).ToArray();
        Assert.NotEmpty(built);
        foreach (var manifest in built)
        {
            var writes = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(manifest))!["writes"]!.AsArray();
            Assert.Contains("CurrentTransform", writes.Select(w => (string?)w));
        }
    }
}
