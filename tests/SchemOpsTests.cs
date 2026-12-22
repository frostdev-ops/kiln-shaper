using Kiln;
using KilnShaper.Core.Schematics;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using Xunit;

namespace KilnShaper.Tests;

public sealed class SchemOpsTests
{
    private readonly ClipboardFixture f = new();

    [Fact]
    public async Task Save_captures_cells_with_thumbnail_then_load_and_paste_use_inbox_first()
    {
        await f.Select(0, 0, 0, 1, 0, 0);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        f.World.Cells[new(1, 0, 0)] = Voxel.Of(9);
        var saved = await f.Run("schem", "save", "little_house");
        Assert.True(saved.Ok, saved.Text);
        Assert.Equal("little house", saved.Data?.GetString("saved.name"));
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "little house", out var bytes));
        using var input = new MemoryStream(bytes);
        var header = SchematicHeaders.Read(input);
        Assert.NotNull(header.Shaper?.ThumbnailPng);
        var library = new SchemTestLibrary();
        library.Bytes = new Schematic(1, 1, 1, [Voxel.Of(12)]).ToBytes();
        f.Services.Library = library;
        Assert.True((await f.Run("schem", "load", "little_house")).Ok);
        Assert.Equal(0, library.Loads);
        Assert.True((await f.Run("paste", "at=4,0,0")).Ok);
        Assert.Equal(Voxel.Of(5), f.World.Cells[new(4, 0, 0)]);
        Assert.Equal(Voxel.Of(9), f.World.Cells[new(5, 0, 0)]);
        Assert.Empty(f.Replies.Previews);
    }

    [Fact]
    public async Task Saving_the_clipboard_needs_no_selection_and_never_recaptures_changed_world_cells()
    {
        await f.Select(0, 0, 0, 0, 0, 0);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        Assert.True((await f.Run("copy")).Ok);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(9);
        Assert.True((await f.Run("sel", "clear")).Ok);
        var saved = await f.Run("schem", "save", "clipboard_build", "clipboard=1");
        Assert.True(saved.Ok, saved.Text);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "clipboard build", out var bytes));
        using var stream = new MemoryStream(bytes);
        Assert.NotNull(SchematicHeaders.Read(stream).Shaper?.ThumbnailPng);
        Assert.True((await f.Run("schem", "load", "clipboard_build")).Ok);
        Assert.True((await f.Run("paste", "at=10,0,0")).Ok);
        Assert.Equal(Voxel.Of(5), f.World.Cells[new(10, 0, 0)]);
    }

    [Fact]
    public async Task Saving_the_clipboard_preserves_its_original_copy_anchor_after_the_player_moves()
    {
        await f.Select(4, 2, 6, 4, 2, 6);
        f.World.Cells[new(4, 2, 6)] = Voxel.Of(5);
        Assert.True((await f.Run("copy")).Ok);
        Assert.True((await f.Run("sel", "clear")).Ok);
        f.Locator.Positions[ClipboardFixture.Player.Value] = new(100, 50, 100);
        var saved = await f.Run("schem", "save", "offset", "clipboard=1");
        Assert.True(saved.Ok, saved.Text);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "offset", out var bytes));
        using var input = new MemoryStream(bytes);
        Assert.Equal(new CellPos(-4, -2, -6), Schematic.Read(input).Anchor);
    }

    [Fact]
    public async Task Saving_an_empty_clipboard_refuses_without_creating_a_blueprint()
    {
        var saved = await f.Run("schem", "save", "empty", "clipboard=1");
        Assert.False(saved.Ok);
        Assert.Contains("Mark an area and copy it", saved.Text);
        Assert.Empty(f.Services.Schematics.Names(ClipboardFixture.Player));
    }

    [Fact]
    public async Task Load_falls_back_to_library_and_schem_paste_has_real_preview()
    {
        var library = new SchemTestLibrary { Bytes = new Schematic(1, 1, 1, [Voxel.Of(9)]).ToBytes() };
        f.Services.Library = library;
        var p = await f.RunFlags("schem", RequestFlags.Preview, "paste", "tower", "at=8,0,0");
        Assert.True(p.Ok, p.Text);
        f.World.AssertUntouched();
        Assert.NotEmpty(f.Replies.Previews);
        Assert.True((await f.Run("schem", "paste", "tower", "at=8,0,0")).Ok);
        Assert.Single(f.World.Entries);
        Assert.Equal(Voxel.Of(9), f.World.Cells[new(8, 0, 0)]);
        Assert.True(library.Loads > 0);
    }

    [Fact]
    public async Task A_share_code_is_forwarded_without_trying_library_or_changing_clipboard()
    {
        var library = new SchemTestLibrary();
        f.Services.Library = library;
        var code = SchematicShareCodes.Encode(12345678);
        var r = await f.Run("schem", "load", code);
        Assert.True(r.Ok, r.Text);
        Assert.Equal("schem", r.Data!.GetString(ClientCommand.Key));
        Assert.Equal(0, library.Loads);
        Assert.Null(f.Pipe.StateOf(ClipboardFixture.Player).Clipboard);
    }

    [Fact]
    public async Task Missing_and_corrupt_schematics_refuse_in_plain_words_without_writes()
    {
        var missing = await f.Run("schem", "load", "missing");
        Assert.False(missing.Ok);
        Assert.Contains("find", missing.Text, StringComparison.OrdinalIgnoreCase);
        f.Services.Schematics.Accept(ClipboardFixture.Player, "broken", [1, 2, 3]);
        var broken = await f.Run("schem", "load", "broken");
        Assert.False(broken.Ok);
        Assert.DoesNotContain("failed", broken.Text, StringComparison.OrdinalIgnoreCase);
        f.World.AssertUntouched();
    }

    [Fact]
    public async Task Replacing_a_save_says_so_and_completion_uses_plain_names()
    {
        await f.Select(0, 0, 0, 0, 0, 0);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        Assert.True((await f.Run("schem", "save", "small_house")).Ok);
        var replaced = await f.Run("schem", "save", "small__house");
        Assert.True(replaced.Ok, replaced.Text);
        Assert.Equal("small house", replaced.Data?.GetString("saved.name"));
        Assert.Contains("replaced your earlier one", replaced.Text);
        f.Services.Library = new SchemTestLibrary();
        Assert.Equal(new[] { "small_house", "tower" }, KilnShaper.Ops.SchemNames.For(f.Services, ClipboardFixture.Player));
    }

    [Fact]
    public async Task Lists_use_the_read_bucket_but_paste_uses_the_edit_bucket()
    {
        f.Permissions.Nodes[ClipboardFixture.Player.Value].Remove(KilnShaper.Server.ShaperNodes.Admin);
        f.Permissions.Grant(ClipboardFixture.Player, KilnShaper.Server.ShaperNodes.Use);
        for (int i = 0; i < KilnShaper.Server.RequestPipeline.ReadBurst; i++)
            Assert.True((await f.Run("schem", "list")).Ok);
        Assert.Equal(RefusalCode.RateLimited, (await f.Run("schem", "list")).Code);
        f.Services.Schematics.Accept(ClipboardFixture.Player, "hut", new Schematic(1, 1, 1, [Voxel.Of(5)]).ToBytes());
        var pasted = await f.Run("schem", "paste", "hut", "at=8,0,0", "props=no");
        Assert.True(pasted.Ok, pasted.Text);
        Assert.Single(f.World.Entries);
    }

    [Fact]
    public void Completion_reads_every_library_page_even_when_pages_are_short()
    {
        f.Services.Library = new PagedTestLibrary(30);
        var names = KilnShaper.Ops.SchemNames.For(f.Services, ClipboardFixture.Player);
        Assert.Equal(30, names.Count);
        Assert.Contains("b_29", names);
    }

    [Fact]
    public async Task Library_loads_try_the_plain_file_name_first()
    {
        var library = new PagedTestLibrary(30);
        f.Services.Library = library;
        Assert.True((await f.Run("schem", "load", "b_07")).Ok);
        Assert.Equal(new[] { "b_07" }, library.Loaded);
    }

    [Fact]
    public async Task Uploaded_names_with_literal_underscores_are_resolved_from_completion()
    {
        f.Services.Schematics.Accept(ClipboardFixture.Player, "My_House", new Schematic(1, 1, 1, [Voxel.Of(5)]).ToBytes());
        Assert.Contains("my_house", KilnShaper.Ops.SchemNames.For(f.Services, ClipboardFixture.Player));
        var loaded = await f.Run("schem", "load", "my_house");
        Assert.True(loaded.Ok, loaded.Text);
    }

    [Fact]
    public async Task Save_load_round_trips_objects_and_unpainted_blocks()
    {
        var props = new PropsBackendFake();
        f.Services.Registry.Register(new KilnShaper.Ops.SchemOperation(props));
        f.Services.Registry.Register(new KilnShaper.Ops.PasteOperation(props));
        await f.Select(0, 0, 0, 1, 1, 1);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(200, 0);
        f.World.Cells[new(1, 0, 0)] = Voxel.Of(201, 0);
        f.World.OccupancyFromVoxel = false; // a world that is asked about unpainted building material
        f.World.Blocks[new(1, 0, 0)] = false;
        var q = System.Numerics.Quaternion.CreateFromYawPitchRoll(.7f, -.4f, .2f);
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(.25, .25, .25)) with { Rotation = q };
        Assert.True((await f.Run("schem", "save", "house")).Ok);
        Assert.True((await f.Run("schem", "load", "house")).Ok);
        var pasted = await f.Run("paste", "at=8,0,0");
        Assert.True(pasted.Ok, pasted.Text);
        Assert.Equal(Voxel.Of(200, 0), f.World.Cells[new(8, 0, 0)]);
        Assert.False(f.World.Written.ContainsKey(new(9, 0, 0)));
        Assert.Single(props.Placements);
        Assert.True(Math.Abs(System.Numerics.Quaternion.Dot(q, props.Placements[0].Rotation)) > .99999);
    }

    [Fact]
    public async Task Schematic_paste_checks_destination_protection()
    {
        f.Services.Schematics.Accept(ClipboardFixture.Player, "hut", new Schematic(1, 1, 1, [Voxel.Of(5)]).ToBytes());
        f.Guard.Protected.Add((new(8, 0, 0, 1, 1, 1), new(new(77), "Flame Altar", new(4, 0, 0))));
        var r = await f.Run("schem", "paste", "hut", "at=8,0,0");
        Assert.Equal(RefusalCode.Protected, r.Code);
        f.World.AssertUntouched();
    }

    [Theory]
    [InlineData(new[] { "pull", "little_house" }, "little house", "0")]
    [InlineData(new[] { "pull", "tower", "library" }, "tower", "1")]
    [InlineData(new[] { "pull", "tower", "library=1" }, "tower", "1")]
    public async Task Schem_pull_forwards_to_the_client_in_the_shape_the_share_feature_takes(string[] words, string name, string library)
    {
        f.Services.Schematics.Accept(ClipboardFixture.Player, "little house", new Schematic(1, 1, 1, [Voxel.Of(5)]).ToBytes());
        var r = await f.Run("schem", words);
        Assert.True(r.Ok, r.Text);
        Assert.True(ClientCommand.IsForward(r.Data, out var op, out var args));
        Assert.Equal("schem", op);
        Assert.Equal("pull", args.Positional(0));
        Assert.Equal(name, args.Positional(1));
        Assert.Equal(library, args.Get("library"));
        f.World.AssertUntouched();
    }

    [Fact]
    public async Task Schem_pull_without_a_name_says_what_to_type()
    {
        var r = await f.Run("schem", "pull");
        Assert.False(r.Ok);
        Assert.False(ClientCommand.IsForward(r.Data, out _, out _));
    }
}

internal sealed class PagedTestLibrary(int count) : IServerSchematicLibrary
{
    public IReadOnlyList<string> CompletionNames => Enumerable.Range(0, count).Select(i => $"b_{i:D2}").ToArray();
    public List<string> Loaded { get; } = [];
    public bool Available => true;
    public string WhyUnavailable => "";
    // Like ShareServerLibrary: pages hold at most 12 rows whatever the caller asks for.
    public SchematicPage List(int offset, int limit) =>
        new(Enumerable.Range(0, count).Skip(offset).Take(Math.Clamp(limit, 1, 12)).Select(i => new SchematicListing($"b_{i:D2}", "", 1, DateTimeOffset.UnixEpoch)).ToArray(), count);
    public bool TryLoad(string name, out byte[] bytes)
    {
        Loaded.Add(name);
        bytes = new Schematic(1, 1, 1, [Voxel.Of(5)]).ToBytes();
        return KilnShaper.Share.ShareServerLibrary.SafeName(name) && int.TryParse(name.AsSpan(2), out int i) && i < count;
    }
    public LibraryResult Save(string name, byte[] bytes, string authorName) => new(false, "Not used.");
    public LibraryResult Delete(string name) => new(false, "Not used.");
}

internal sealed class SchemTestLibrary : IServerSchematicLibrary
{
    public IReadOnlyList<string> CompletionNames => ["tower"];
    public byte[]? Bytes { get; set; }
    public int Loads { get; private set; }
    public bool Available => true;
    public string WhyUnavailable => "";
    public SchematicPage List(int offset, int limit) => new([new("Tower", "", 1, DateTimeOffset.UnixEpoch)], 1);
    public bool TryLoad(string name, out byte[] bytes) { Loads++; bytes = Bytes ?? []; return Bytes is not null; }
    public LibraryResult Save(string name, byte[] bytes, string authorName) => new(false, "Not used.");
    public LibraryResult Delete(string name) => new(false, "Not used.");
}
