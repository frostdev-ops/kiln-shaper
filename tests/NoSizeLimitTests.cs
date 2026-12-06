using System.Buffers.Binary;
using System.Text;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Core.Schematics;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Share;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>s8-1218 item 8 (the owner, 12-04: "we should ship with no limit"): no group has a size limit by default (a server
/// owner can still set one), Shaper has no hard-coded size cap, and a change of any size goes to Kiln in boxes Kiln takes
/// (4,194,304 cells, 4,096 a side). A kernel that makes one pass per cell runs in parts, holding one part at a time, all on
/// the edit's one transaction (one undo entry). The rate limits stay.</summary>
public sealed class NoSizeLimitTests
{
    private static readonly EntityId Root = new(5), Builder = new(81);
    private readonly FakeWorld world = new() { ApplyEdits = true, DirectCells = true, PatchCells = true, OccupancyFromVoxel = true };
    private readonly FakePermissions perms = new();
    private readonly FakeLocator locator = new();
    private readonly ShaperServerSettings settings = new();
    private readonly ShaperServices services;
    private readonly RequestPipeline pipe;
    private uint nextId = 1;

    public NoSizeLimitTests()
    {
        var registry = new OperationRegistry();
        services = new ShaperServices(world, new FakeGuard(), locator, () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        CoreSelection.Register();
        perms.Grant(Root, ShaperNodes.Admin).Grant(Builder, ShaperNodes.Use);
        pipe = new(services, new ShaperPolicy(perms, () => settings), new FakeReplies(), null, async () => { world.Tick++; await Task.Yield(); });
    }

    private Task<OperationOutcome> Run(EntityId player, string op, RequestFlags flags, params string[] words)
    {
        var parsed = KilnShaper.CommandLine.ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
        return pipe.Submit(new ShaperCaller(player, "p"), new ShaperRequest(nextId++, parsed.Op, null, parsed.Args, flags | parsed.Flags, 3));
    }

    private async Task Select(EntityId player, int x0, int y0, int z0, int x1, int y1, int z1)
    {
        Assert.True((await Run(player, "pos1", RequestFlags.None, $"{x0},{y0},{z0}")).Ok);
        Assert.True((await Run(player, "pos2", RequestFlags.None, $"{x1},{y1},{z1}")).Ok);
    }

    private static bool KilnTakes(CellBox b) => !b.IsEmpty && b.SizeX <= 4096 && b.SizeY <= 4096 && b.SizeZ <= 4096 && b.Count <= 1 << 22;

    // ---- defaults ----

    [Fact]
    public void No_group_has_a_size_limit_by_default_and_the_rate_limits_stay()
    {
        var s = new ShaperServerSettings();
        foreach (var g in new[] { s.Admin, s.Trusted, s.Builder, s.Limited })
        {
            Assert.Equal(0, g.MaxSelectionCells);
            Assert.Equal(0, g.MaxPropsPerEdit);
            Assert.Equal(0, g.WaterColumnsPerEdit);
            Assert.Equal(0, g.WaterMaxHeight);
        }
        Assert.Equal((120, 20), (s.Trusted.OperationsPerMinute, s.Trusted.BrushStrokesPerSecond));
        Assert.Equal((60, 10), (s.Builder.OperationsPerMinute, s.Builder.BrushStrokesPerSecond));
        Assert.Equal((20, 5), (s.Limited.OperationsPerMinute, s.Limited.BrushStrokesPerSecond));
        Assert.Equal(1 << 22, s.EditPartCells);
        // A server whose settings file has numbers keeps them.
        var saved = System.Text.Json.JsonSerializer.Deserialize<ShaperServerSettings>("""{"Builder":{"MaxSelectionCells":262144}}""")!;
        Assert.Equal(262_144, saved.Builder.MaxSelectionCells);
    }

    // ---- a selection over what Kiln takes in one call ----

    [Fact]
    public async Task A_builder_s_selection_over_4194304_cells_is_accepted_with_default_settings()
    {
        await Select(Builder, 0, 0, 0, 2048, 0, 2048); // 4,198,401 cells
        var r = await Run(Builder, "set", RequestFlags.Preview, "pattern=9");
        Assert.True(r.Ok, r.Text);
        Assert.Equal("Fill would change 4,198,401 cells. That's too big to show cell by cell; it goes in 4 parts.", r.Text);
        Assert.Equal(4, r.Data!.GetInt("parts"));
        Assert.Equal(0, r.Data.GetInt("faces"));
        Assert.DoesNotContain("You can change up to", r.Text);
        Assert.All(world.Loads.Concat(world.DirectReads).Concat(world.ReadIntos), b => Assert.True(KilnTakes(b), b.ToString()));
        Assert.Empty(world.PatchSets); // a preview writes nothing
    }

    [Fact]
    public async Task A_limit_the_server_owner_set_still_refuses_in_plain_words()
    {
        settings.Builder.MaxSelectionCells = 1000;
        await Select(Builder, 0, 0, 0, 19, 19, 19);
        var r = await Run(Builder, "set", RequestFlags.None, "pattern=9");
        Assert.Equal(RefusalCode.TooLarge, r.Code);
        Assert.Equal("That's 8,000 cells. You can change up to 1,000 at once.", r.Text);
        Assert.Empty(world.PatchSets);
    }

    // ---- one axis longer than one Kiln call takes ----

    [Theory]
    [InlineData(5000, 1, 1, true)]
    [InlineData(1, 5000, 1, true)]
    [InlineData(1, 1, 5000, true)]
    [InlineData(5000, 1, 1, false)]
    [InlineData(1, 5000, 1, false)]
    [InlineData(1, 1, 5000, false)]
    public async Task A_box_longer_than_4096_on_one_axis_loads_reads_and_writes_in_parts(int sx, int sy, int sz, bool patches)
    {
        world.PatchCells = patches;
        world.ReadsInPlace = patches;
        await Select(Root, -7, -3, 11, -7 + sx - 1, -3 + sy - 1, 11 + sz - 1);
        var r = await Run(Root, "set", RequestFlags.None, "pattern=9");
        Assert.True(r.Ok, r.Text);
        Assert.Equal(5000, r.CellsChanged);
        Assert.Equal(9, world.Cells[new CellPos(-7, -3, 11)].Material);
        Assert.Equal(9, world.Cells[new CellPos(-7 + sx - 1, -3 + sy - 1, 11 + sz - 1)].Material);
        Assert.True(world.Loads.Count > 1, "loaded in one call");
        var reads = world.DirectReads.Concat(world.ReadIntos).ToList();
        Assert.True(reads.Count > 1, "read in one call");
        Assert.All(world.Loads.Concat(reads), b => Assert.True(KilnTakes(b), b.ToString()));
        Assert.All(world.ChunkWrites, w => Assert.True(KilnTakes(w.Box), w.Box.ToString()));
        Assert.Equal(1, Assert.Single(world.Groups).Commits);
    }

    // ---- a kernel in parts ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_set_bigger_than_a_part_holds_one_part_at_a_time_and_is_one_undo_entry(bool patches)
    {
        world.PatchCells = patches;
        settings.EditPartCells = 32_768;
        await Select(Root, 0, 0, 0, 199, 3, 199); // 160,000 cells
        var r = await Run(Root, "set", RequestFlags.None, "pattern=9");
        Assert.True(r.Ok, r.Text);
        Assert.Equal(160_000, r.CellsChanged);
        Assert.Equal("Fill: changed 160,000 cells.", r.Text);
        int parts = r.Data!.GetInt("parts");
        Assert.True(parts >= 5, $"{parts} parts");
        // No read or load is bigger than one part: memory holds one part's cells, not the area's.
        var boxes = world.Loads.Concat(world.DirectReads).Concat(world.ReadIntos).ToList();
        Assert.NotEmpty(boxes);
        Assert.All(boxes, b => Assert.True(b.Count <= 32_768, $"{b} holds {b.Count} cells"));
        if (patches) Assert.Equal(parts, world.PatchSets.Count); // one patch set a part, each let go before the next
        else Assert.Empty(world.PatchSets);
        var group = Assert.Single(world.Groups);
        Assert.Equal(1, group.Commits);
        Assert.Equal(160_000, world.Cells.Count(c => c.Value.Material == 9));
    }

    // review: Build.Release checks its box as every Kiln.Build call does (4,194,304 cells, 4,096 a side); with no size limit
    // a selection, or a kept area recorded from a big edit, is often bigger.
    [Fact]
    public async Task Releasing_an_area_bigger_than_one_Kiln_call_goes_in_parts()
    {
        await Select(Root, 0, 0, 0, 4999, 1, 499); // 5,000,000 cells, 5,000 across
        var r = await Run(Root, "release", RequestFlags.None, "selection");
        Assert.True(r.Ok, r.Text);
        Assert.True(world.Released.Count > 1);
        Assert.All(world.Released, b => Assert.True(KilnTakes(b), $"{b} is more than one Kiln.Build call takes"));
        Assert.Equal(5_000_000L, world.Released.Sum(b => b.Count));
    }

    // review: a mask that looks at a cell's neighbours (mask=surface) would see, at a part's edge, the part written before it
    // instead of the ground as it was: peeling the surface in parts took an extra layer along every seam. Such a run works
    // on the whole box, so it changes exactly what one piece would.
    [Fact]
    public async Task A_mask_that_looks_at_neighbours_gives_the_same_result_as_one_piece()
    {
        static int Height(int x, int z) => 2 + (x * 7 + z * 13) % 5;
        async Task<HashSet<CellPos>> Peel(int partCells)
        {
            var w = new FakeWorld { ApplyEdits = true, DirectCells = true, PatchCells = true, OccupancyFromVoxel = true };
            var s = new ShaperServerSettings { EditPartCells = partCells };
            var registry = new OperationRegistry();
            var svc = new ShaperServices(w, new FakeGuard(), new FakeLocator(), () => s, registry);
            registry.Discover(svc);
            ShaperStubs.RegisterMissing(registry);
            var p = new RequestPipeline(svc, new ShaperPolicy(perms, () => s), new FakeReplies(), null, async () => { w.Tick++; await Task.Yield(); });
            for (int x = 0; x < 130; x++)
            for (int z = 0; z < 130; z++)
            for (int y = 0; y < Height(x, z); y++)
                w.Cells[new CellPos(x, y, z)] = Voxel.Of(5, 255);
            uint id = 1;
            Task<OperationOutcome> Go(string op, params string[] words)
            {
                var parsed = KilnShaper.CommandLine.ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
                return p.Submit(new ShaperCaller(Root, "p"), new ShaperRequest(id++, parsed.Op, null, parsed.Args, parsed.Flags, 3));
            }
            Assert.True((await Go("pos1", "0,0,0")).Ok);
            Assert.True((await Go("pos2", "129,7,129")).Ok); // 135,200 cells: over one part of 32,768
            var r = await Go("set", "pattern=air", "mask=surface");
            Assert.True(r.Ok, r.Text);
            return w.Cells.Where(c => !c.Value.IsAir).Select(c => c.Key).ToHashSet();
        }
        var whole = await Peel(ShaperServerSettings.DefaultEditPartCells);
        var parts = await Peel(32_768);
        Assert.NotEmpty(whole);
        Assert.True(whole.SetEquals(parts), $"{whole.Except(parts).Count()} cells differ at the parts' edges");
    }

    [Fact]
    public async Task Objects_go_first_and_the_parts_after_them_on_the_same_transaction()
    {
        var props = PropsClearTests.Backend();
        var f = new ClipboardFixture();
        f.World.DirectCells = true;
        f.World.PatchCells = true;
        f.Settings.EditPartCells = 32_768;
        f.Services.Registry.Register(new SetOperation(props));
        for (int x = 0; x < 200; x += 3) f.World.Cells[new CellPos(x, 0, 120)] = Voxel.Of(5, 255);
        props.Live[new(37)] = PropsClearTests.Object(37, PropsClearTests.Rock, new(1.25, .75, .25));
        props.Live[new(38)] = PropsClearTests.Object(38, PropsClearTests.Rock, new(90.25, .75, 80.25));
        await f.Select(0, 0, 0, 199, 3, 199);
        var r = await f.Run("set", "air");
        Assert.True(r.Ok, r.Text);
        Assert.Empty(props.Live);
        Assert.Equal(67, r.Data!.GetInt("cells"));
        Assert.True(r.Data.GetInt("parts") > 1);
        Assert.Equal(1, Assert.Single(f.World.Groups).Commits);
        Assert.DoesNotContain(f.World.Cells, c => c.Value.Material == 5);
    }

    [Fact]
    public async Task A_preview_in_parts_counts_every_part_and_changes_nothing()
    {
        settings.EditPartCells = 32_768;
        for (int x = 0; x < 200; x += 7) world.Cells[new CellPos(x, 1, 150)] = Voxel.Of(5, 255);
        await Select(Root, 0, 0, 0, 199, 3, 199);
        var r = await Run(Root, "set", RequestFlags.Preview, "air");
        Assert.True(r.Ok, r.Text);
        Assert.Equal(29, r.Data!.GetInt("cells"));
        Assert.Contains("parts", r.Text);
        Assert.Empty(world.Groups);
        Assert.Equal(29, world.Cells.Count(c => c.Value.Material == 5));
    }

    [Fact]
    public async Task A_kernel_that_looks_at_neighbours_works_on_the_whole_box_as_before()
    {
        // Smooth looks at the ground around each cell: it never goes in parts (its box must fit one array).
        settings.EditPartCells = 32_768;
        for (int x = 0; x < 200; x++) for (int z = 0; z < 200; z++) world.Cells[new CellPos(x, 0, z)] = Voxel.Of(5, 255);
        await Select(Root, 0, 0, 0, 199, 3, 199);
        var r = await Run(Root, "smooth", RequestFlags.Preview);
        Assert.True(r.Ok || r.Code == RefusalCode.BadArguments, r.Text);
        Assert.DoesNotContain("parts", r.Text);
    }

    // ---- Blueprint files: still checked to be well formed ----

    private static byte[] Blueprint(int x, int y, int z, byte[]? packed = null, int extra = 0)
    {
        var json = Encoding.UTF8.GetBytes($$"""{"format":"kiln.schematic","version":1,"size":[{{x}},{{y}},{{z}}],"cellSize":0.5}""");
        packed ??= [1, 2, 3];
        var file = new byte[16 + json.Length + 4 + packed.Length + extra];
        "KSCHEM\r\n"u8.CopyTo(file);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(12), (uint)json.Length);
        json.CopyTo(file, 16);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16 + json.Length), (uint)packed.Length);
        packed.CopyTo(file, 20 + json.Length);
        return file;
    }

    [Theory]
    [InlineData(0, 1, 1)]
    [InlineData(1, -1, 1)]
    [InlineData(1, 1, 0)]
    [InlineData(int.MaxValue, int.MaxValue, int.MaxValue)] // a cell count past what a long holds
    public void A_blueprint_whose_size_is_not_well_formed_is_refused(int x, int y, int z)
    {
        using var input = new MemoryStream(Blueprint(x, y, z));
        Assert.ThrowsAny<Exception>(() => SchematicHeaders.Read(input));
        Assert.ThrowsAny<Exception>(() => ShareFiles.Validate(Blueprint(x, y, z)));
    }

    [Fact]
    public void A_blueprint_over_the_old_cap_reads_its_header_but_missing_or_extra_bytes_are_refused()
    {
        // 4096 × 4096 × 2 cells: over the old 4,194,304 cap, a size Shaper reads now.
        using (var input = new MemoryStream(Blueprint(4096, 4096, 2)))
            Assert.Equal(4096L * 4096 * 2, SchematicHeaders.Read(input).CellCount);
        var extra = Blueprint(4096, 4096, 2, extra: 5);
        var error = Assert.Throws<InvalidDataException>(() => ShareFiles.Validate(extra));
        Assert.Equal("The blueprint file has missing or extra bytes.", error.Message);
        var cut = Blueprint(4096, 4096, 2);
        Assert.ThrowsAny<Exception>(() => ShareFiles.Validate(cut[..^2]));
        // A cell count says how many cells the data must hold: a payload that doesn't is refused whatever the size.
        Assert.ThrowsAny<Exception>(() => ShareFiles.Validate(Blueprint(2, 2, 2)));
    }

    // review: a size whose cell count fits a long but whose cell data (two bytes a cell) doesn't made the data check count
    // past long.MaxValue and wave through a file with no cells at all.
    [Fact]
    public void A_blueprint_whose_cell_data_length_doesnt_fit_is_refused_even_with_no_data()
    {
        byte[] empty;
        using (var ms = new MemoryStream())
        {
            using (new System.IO.Compression.DeflateStream(ms, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true)) { }
            empty = ms.ToArray();
        }
        var file = Blueprint(1 << 30, 1 << 30, 4, packed: empty); // 2^62 cells: 2^63 bytes of cells
        using (var input = new MemoryStream(file))
            Assert.ThrowsAny<Exception>(() => SchematicHeaders.Read(input));
        Assert.ThrowsAny<Exception>(() => ShareFiles.Validate(file));
    }

    [Fact]
    public void Only_a_blueprint_one_array_cant_hold_gets_plain_words()
    {
        // 32.23 port: Kiln's own 4,194,304-cell blueprint cap is gone; one .NET array is the only bound.
        Assert.DoesNotContain("Kiln", SchemOperation.TooBigForOneBlueprint);
        Assert.DoesNotContain("4,194,304", SchemOperation.TooBigForOneBlueprint);
        Assert.Contains(Array.MaxLength.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), SchemOperation.TooBigForOneBlueprint);
        Assert.Null(typeof(SchemOperation).GetField("KilnSchematicCells"));
    }

    [Fact]
    public async Task A_blueprint_over_4194304_cells_saves_and_loads()
    {
        // 32.23 port: a long, thin, one-cell-high wall of 2,049 x 1 x 2,048 = 4,196,352 cells, past Kiln's old blueprint cap.
        world.Cells[new(0, 0, 0)] = Voxel.Of(5);
        world.Cells[new(2048, 0, 2047)] = Voxel.Of(9);
        await Select(Root, 0, 0, 0, 2048, 0, 2047);
        var saved = await Run(Root, "schem", RequestFlags.None, "save", "long_wall");
        Assert.True(saved.Ok, saved.Text);
        Assert.Contains("4,196,352 cells", saved.Text);
        Assert.True(services.Schematics.TryGet(Root, Assert.Single(services.Schematics.Names(Root)), out var bytes));
        using (var input = new MemoryStream(bytes))
        {
            var header = SchematicHeaders.Read(input);
            Assert.Equal(4_196_352L, header.CellCount);
        }
        ShareFiles.Validate(bytes);
        using (var input = new MemoryStream(bytes))
        {
            var schematic = Schematic.Read(input);
            Assert.Equal((2049, 1, 2048), (schematic.SizeX, schematic.SizeY, schematic.SizeZ));
            Assert.Equal(Voxel.Of(5), schematic.Cells[0]);
            Assert.Equal(Voxel.Of(9), schematic.Cells[^1]);
        }
        locator.Positions[Root.Value] = default; // a load puts the blueprint in hand at the player
        var loaded = await Run(Root, "schem", RequestFlags.None, "load", "long_wall");
        Assert.True(loaded.Ok, loaded.Text);
        Assert.DoesNotContain("4,194,304", loaded.Text);
    }
}
