using Kiln;
using KilnShaper.CommandLine;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

public sealed class BrushOperationTests
{
    private static readonly EntityId Root = new(5), Builder = new(3);
    private readonly FakeWorld world = new();
    private readonly FakePermissions permissions = new();
    private readonly FakeReplies replies = new();
    private readonly FakeGuard guard = new();
    private readonly ShaperServerSettings settings = new();
    private readonly RequestPipeline pipeline;
    private uint nextId;
    private long now;

    public BrushOperationTests()
    {
        var registry = new OperationRegistry();
        var services = new ShaperServices(world, guard, new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        pipeline = new(services, new ShaperPolicy(permissions, () => settings), replies, () => now);
        permissions.Grant(Root, ShaperNodes.Admin);
        permissions.Grant(Builder, ShaperNodes.Use);
    }

    private Task<OperationOutcome> Run(EntityId player, RequestFlags flags, params string[] words)
    {
        var parsed = ShaperCommandLine.Parse(words, "brush", false, out var error);
        Assert.NotNull(parsed);
        Assert.True(string.IsNullOrEmpty(error), error);
        return pipeline.Submit(new ShaperCaller(player, "tester"),
            new ShaperRequest(++nextId, parsed.Op, null, parsed.Args, flags, 72));
    }

    [Theory]
    [InlineData("add")]
    [InlineData("dig")]
    [InlineData("smooth")]
    [InlineData("paint")]
    [InlineData("flatten")]
    [InlineData("replace")]
    public async Task Every_tool_previews_the_same_seeded_plan_it_applies_as_one_undo_entry(string tool)
    {
        for (int x = -4; x <= 4; x++)
        for (int y = -4; y <= 4; y++)
        for (int z = -4; z <= 4; z++)
            if ((x + y + z) % 3 != 0) world.Cells[new(x, y, z)] = Voxel.Of(5, 150);
        string[] args = [$"kind={tool}", "center=0,0,0", "size=3", "strength=0.7", "falloff=smooth", "pattern=9:2,10:1", "from=5"];
        var before = new Dictionary<CellPos, Voxel>(world.Cells);
        var preview = await Run(Root, RequestFlags.Preview, args);
        Assert.True(preview.Ok, preview.Text);
        world.AssertUntouched();
        Assert.Equal(before, world.Cells);
        var faces = replies.Previews.SelectMany(p => BuildSurfacePage.Decode(p.Page.Data).Faces).ToArray();
        Assert.NotEmpty(faces);
        var bytes = replies.Previews.Select(p => p.Page.Data.ToArray()).ToArray();
        replies.Previews.Clear();
        Assert.True((await Run(Root, RequestFlags.Preview, args)).Ok);
        Assert.Equal(bytes, replies.Previews.Select(p => p.Page.Data.ToArray()).ToArray());
        var apply = await Run(Root, RequestFlags.None, args);
        Assert.True(apply.Ok, apply.Text);
        Assert.Single(world.Entries);
        Assert.True(apply.JournalId > 0);
        Assert.Equal(KilnShaper.Client.ShaperToolText.BrushName(tool), world.Entries[0].Options.Label);
        var visible = world.Written.Where(c => before.GetValueOrDefault(c.Key).Fill != 0 || c.Value.Fill != 0).Select(c => c.Key).ToHashSet();
        Assert.Equal(preview.Data!.GetInt("cells"), visible.Count);
        Assert.Equal(apply.Data!.GetInt("cells"), visible.Count);
        Assert.All(faces, f =>
        {
            Assert.Contains(f.Cell, visible);
            var after = world.Written[f.Cell];
            // A removed cell shows what was there; any other visible change shows what will be.
            var old = before.GetValueOrDefault(f.Cell);
            Assert.Equal(after.Fill == 0 && old.Fill != 0 ? old.Material : after.Material, f.Material);
        });
        Assert.All(world.Written.Keys, p => Assert.True(p.X * p.X + p.Y * p.Y + p.Z * p.Z <= 9));
        // Every visible change exposed to its colour's outside appears in the surface.
        CellPos[] sides = [new(-1, 0, 0), new(1, 0, 0), new(0, -1, 0), new(0, 1, 0), new(0, 0, -1), new(0, 0, 1)];
        foreach (var p in visible)
            if (sides.Any(d => !visible.Contains(new(p.X + d.X, p.Y + d.Y, p.Z + d.Z))))
                Assert.Contains(faces, f => f.Cell == p);
    }

    [Theory]
    [InlineData("add")]
    [InlineData("dig")]
    [InlineData("smooth")]
    [InlineData("paint")]
    [InlineData("flatten")]
    [InlineData("replace")]
    public async Task Firm_edge_samples_equal_the_core_kernel_exactly(string kind)
    {
        var box = new CellBox(-3, -3, -3, 7, 7, 7);
        var cells = new List<Voxel>();
        for (int z = -3; z <= 3; z++)
        for (int y = -3; y <= 3; y++)
        for (int x = -3; x <= 3; x++)
        {
            var cell = (x + y + z) % 3 == 0 ? default : Voxel.Of(5, 145);
            cells.Add(cell);
            world.Cells[new(x, y, z)] = cell;
        }
        var volume = KernelOperation.Volume(box, cells.ToArray());
        var stroke = new KilnShaper.Core.Ops.BrushStroke(Enum.Parse<KilnShaper.Core.Ops.BrushKind>(kind, true), default, 2, .4,
            ReplaceMaterial: 5, FlattenY: 0, Seed: 72);
        var expected = KilnShaper.Core.Ops.BrushOperations.Stroke(volume, KilnShaper.Core.Masks.CellMask.All,
            new KilnShaper.Core.Patterns.SinglePattern((byte)9), stroke);
        var result = await Run(Root, RequestFlags.None, $"kind={kind}", "at=0,0,0", "size=2", "strength=0.4", "material=9", "from=5");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(expected.Count, world.Written.Count);
        foreach (var change in expected)
            Assert.Equal(change.After.Raw, world.Written[new(change.Position.X, change.Position.Y, change.Position.Z)].Raw);
    }

    [Fact]
    public async Task Dig_honors_the_material_mask_and_does_not_need_a_pattern()
    {
        world.Cells[new(0, 0, 0)] = Voxel.Of(5, 130);
        world.Cells[new(1, 0, 0)] = Voxel.Of(9, 200);
        world.Cells[new(0, 1, 0)] = Voxel.Of(200, 0);
        world.Blocks[new(0, 1, 0)] = true;
        var result = await Run(Root, RequestFlags.None, "dig", "1", "mask=ground,5", "at=0,0,0");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(2, world.Written.Count); // the two ground material alternatives combine with OR
        Assert.DoesNotContain(new CellPos(0, 1, 0), world.Written.Keys);
    }

    [Fact]
    public async Task Command_configures_and_forwards_without_changing_the_selected_world()
    {
        pipeline.StateOf(Root).SetSelection(CuboidSelection.Between(new CellPos(100, 100, 100), new CellPos(101, 101, 101)));
        var old = KernelArgs.MaterialNames;
        try
        {
            KernelArgs.MaterialNames = name => name == "rough_stone" ? (byte)9 : null;
            var result = await Run(Root, RequestFlags.None, "add", "4", "0.25", "rough_stone");
            Assert.True(result.Ok, result.Text);
            Assert.True(ClientCommand.IsForward(result.Data, out string op, out var args));
            Assert.Equal("brush", op);
            Assert.Equal("add", args.Get("kind"));
            Assert.Equal(4, args.GetInt("radius"));
            Assert.Equal("9", args.Get("pattern"));
            Assert.StartsWith("Shaper Brush set: raise, size 4, strength 25%", result.Text); // s3-brush: the reply says what the brush now does
            world.AssertUntouched();
            Assert.Empty(world.Reads);
        }
        finally { KernelArgs.MaterialNames = old; }
    }

    [Fact]
    public async Task Forwarded_brush_settings_fit_the_reply_limit_and_extra_arguments_are_refused_plainly()
    {
        // s3-brush review: a set-up never drops a word silently.
        var args = new ShaperArgs().Set("kind", "add").Set("#0", "add");
        for (int i = 0; args.Count < ShaperProtocol.MaxArgs; i++) args.Set("extra" + i, "1");
        var refused = await pipeline.Submit(new ShaperCaller(Root, "tester"),
            new ShaperRequest(++nextId, "brush", null, args, RequestFlags.None, 72));
        Assert.False(refused.Ok);
        Assert.Contains("\"extra0=\"", refused.Text);
        // Every setting at once still fits a reply.
        var full = new ShaperArgs().Set("kind", "replace").Set("#0", "replace").Set("size", 6).Set("strength", "50%").Set("edge", "soft")
            .Set("material", "9:2,12:1").Set("from", "9").Set("mask", "surface").Set("y", 40);
        var result = await pipeline.Submit(new ShaperCaller(Root, "tester"), new ShaperRequest(++nextId, "brush", null, full, RequestFlags.None, 72));
        Assert.True(result.Ok, result.Text);
        Assert.InRange(result.Data!.Count, 1, ShaperProtocol.MaxArgs);
        Assert.True(ClientCommand.IsForward(result.Data, out string op, out var forwarded));
        Assert.Equal("brush", op);
        Assert.Equal("replace", forwarded.Get("kind"));
        Assert.Equal(6, forwarded.GetInt("radius"));
        Assert.Equal("smooth", forwarded.Get("falloff"));
        Assert.Equal(40, forwarded.GetInt("y"));
    }

    [Fact]
    public async Task Point_targeted_commands_apply_immediately_and_ignore_the_held_selection()
    {
        pipeline.StateOf(Root).SetSelection(CuboidSelection.Between(new CellPos(100, 100, 100), new CellPos(101, 101, 101)));
        var result = await Run(Root, RequestFlags.Temporary, "add", "1", "1", "9", "at=0,0,0");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(7, world.Written.Count);
        Assert.Single(world.Entries);
        Assert.True(world.Entries[0].Options.Flags.HasFlag(BuildFlags.Transient));
        Assert.Equal(new CellBox(-2, -2, -2, 5, 5, 5), Assert.Single(world.Reads));
    }

    [Theory]
    [InlineData("strength=-0.1")]
    [InlineData("strength=1.1")]
    [InlineData("strength=NaN")]
    [InlineData("strength=Infinity")]
    [InlineData("size=-1")]
    [InlineData("size=1e12")] // s8-1218: no size cap of Shaper's own (was 64)
    [InlineData("falloff=unknown")]
    [InlineData("at=bad")]
    [InlineData("center=2147483647,0,0")]
    public async Task Bad_strokes_refuse_before_reading_or_writing(string invalid)
    {
        var result = await Run(Root, RequestFlags.None, "kind=add", "at=0,0,0", "material=9", invalid);
        Assert.False(result.Ok);
        Assert.Equal(RefusalCode.BadArguments, result.Code);
        Assert.Empty(world.Reads);
        world.AssertUntouched();
    }

    [Fact]
    public async Task Strength_zero_is_a_no_op_and_full_strength_fills_one_cell()
    {
        var zero = await Run(Root, RequestFlags.None, "kind=add", "at=0,0,0", "size=0", "strength=0", "material=9");
        Assert.Equal(RefusalCode.BadArguments, zero.Code);
        world.AssertUntouched();
        var full = await Run(Root, RequestFlags.None, "kind=add", "at=0,0,0", "size=0", "strength=1", "material=9");
        Assert.True(full.Ok, full.Text);
        Assert.Equal(Voxel.Of(9, 255), world.Cells[new(0, 0, 0)]);
    }

    [Theory]
    [InlineData("none", 128)]
    [InlineData("linear", 64)]
    [InlineData("smooth", 64)]
    public async Task Falloff_scales_strength_from_the_center_to_the_edge(string falloff, byte half)
    {
        var result = await Run(Root, RequestFlags.None, "kind=add", "at=0,0,0", "size=2", "strength=0.5", "material=9", $"falloff={falloff}");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(128, world.Cells[new(0, 0, 0)].Fill);
        Assert.Equal(half, world.Cells[new(1, 0, 0)].Fill);
        Assert.Equal(falloff == "none" ? 128 : 0, world.Cells.GetValueOrDefault(new(2, 0, 0)).Fill);
    }

    [Fact]
    public async Task Compare_and_write_preserves_a_later_edit_and_replace_preserves_other_materials()
    {
        world.Cells[new(0, 0, 0)] = Voxel.Of(5, 123);
        world.Cells[new(1, 0, 0)] = Voxel.Of(10, 99);
        world.BeforeWrite = _ => world.Cells[new(0, 0, 0)] = Voxel.Of(11, 200);
        var result = await Run(Root, RequestFlags.None, "kind=replace", "at=0,0,0", "size=1", "material=9", "from=5");
        Assert.True(result.Ok, result.Text);
        Assert.Empty(world.Written);
        Assert.Equal(Voxel.Of(11, 200), world.Cells[new(0, 0, 0)]);
        Assert.Equal(Voxel.Of(10, 99), world.Cells[new(1, 0, 0)]);
    }

    [Fact]
    public async Task Group_size_and_stroke_rate_limits_apply_to_the_aim_footprint()
    {
        settings.Builder.MaxSelectionCells = 100;
        settings.Builder.BrushStrokesPerSecond = 2;
        var big = await Run(Builder, RequestFlags.None, "kind=add", "at=0,0,0", "size=4", "material=9");
        Assert.Equal(RefusalCode.TooLarge, big.Code);
        now = 500; // a refused dab took its turn too
        for (int i = 0; i < 2; i++)
            Assert.True((await Run(Builder, RequestFlags.None, "kind=add", $"at={i},0,0", "size=0", "material=9")).Ok);
        var fast = await Run(Builder, RequestFlags.None, "kind=add", "at=3,0,0", "size=0", "material=9");
        Assert.Equal(RefusalCode.RateLimited, fast.Code);
        now = 1000;
        Assert.True((await Run(Builder, RequestFlags.None, "kind=add", "at=3,0,0", "size=0", "material=9")).Ok);
        Assert.Equal(3, world.Entries.Count);
    }

    [Fact]
    public async Task Bases_and_protected_objects_are_checked_at_the_point_not_the_selection()
    {
        guard.Bases.Add(new TouchedBase("Other base", new CellBox(-2, -2, -2, 5, 5, 5), false, "Not your base"));
        var result = await Run(Builder, RequestFlags.None, "kind=dig", "at=0,0,0", "size=1");
        Assert.Equal(RefusalCode.Base, result.Code);
        guard.Bases.Clear();
        guard.Protected.Add((new CellBox(0, 0, 0, 1, 1, 1), new GuardedObject(new EntityId(20), "Flame Altar", default)));
        result = await Run(Root, RequestFlags.None, "kind=dig", "at=0,0,0", "size=1");
        Assert.Equal(RefusalCode.Protected, result.Code);
        Assert.Empty(world.Reads);
    }

    // review (s8-1218, no brush size cap): a dab's box is (2 × size + 1)³ cells; past about 1,000,000 that count wraps a long,
    // so a group's cell limit was waved through and the read went wild. A dab whose box one array can't hold never works:
    // it is refused in plain words before any box math, for every group.
    [Fact]
    public async Task A_brush_too_big_to_work_in_one_piece_is_refused_plainly_before_its_box_overflows()
    {
        settings.Builder.MaxSelectionCells = 1_000_000;
        foreach (var player in new[] { Builder, Root })
        {
            var r = await Run(player, RequestFlags.None, "kind=add", "at=0,0,0", "size=3000000", "material=9");
            Assert.Equal(RefusalCode.TooLarge, r.Code);
            Assert.DoesNotContain("failed", r.Text);
        }
        Assert.Empty(world.Reads);
        world.AssertUntouched();
    }
}
