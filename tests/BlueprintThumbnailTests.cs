using Kiln;
using KilnShaper.Core.Schematics;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Share;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

public sealed class BlueprintThumbnailTests
{
    [Fact]
    public async Task A_saved_server_copy_exposes_its_existing_iso_picture_and_size_without_a_download_or_world_change()
    {
        var f = new ClipboardFixture();
        await f.Select(0, 0, 0, 11, 7, 19);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        Assert.True((await f.Run("schem", "save", "tavern")).Ok);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "tavern", out var bytes));
        using var input = new MemoryStream(bytes);
        var saved = SchematicHeaders.Read(input);
        f.Services.Registry.Register(new ShareTransferOperation(f.Services));
        var result = await f.Run("share.transfer", "action=pull", "phase=picture", "name=tavern");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(12, result.Data!.GetInt("sizeX"));
        Assert.Equal(8, result.Data.GetInt("sizeY"));
        Assert.Equal(20, result.Data.GetInt("sizeZ"));
        Assert.Equal(saved.Shaper!.ThumbnailPng, ShareTransferPages.Decode(result.Data).Bytes);
        Assert.All(result.Data.Items, p => Assert.True(p.Value.Length <= ShaperProtocol.MaxText));
        Assert.True(result.Data.Count <= ShaperProtocol.MaxArgs);
        Assert.Empty(f.World.Jobs);
    }

    [Fact]
    public async Task A_server_copy_name_with_path_characters_is_an_in_memory_key_not_a_file_path()
    {
        var f = new ClipboardFixture();
        const string name = "../folder\\build";
        Assert.True(f.Services.Schematics.Accept(ClipboardFixture.Player, name, ShareTests.FileBytes()));
        f.Services.Registry.Register(new ShareTransferOperation(f.Services));
        var result = await f.Run("share.transfer", "action=pull", "phase=picture", "name=" + name);
        Assert.True(result.Ok, result.Text);
        Assert.True(KilnShaper.Panel.ShaperPanel.SafePicture(ShareTransferPages.Decode(result.Data!).Bytes));
        Assert.Null(f.Pipe.StateOf(ClipboardFixture.Player).Clipboard);
        Assert.Empty(f.World.Jobs);
    }

    [Fact]
    public async Task An_embedded_PNG_larger_than_one_transfer_page_returns_metadata_without_image_fields()
    {
        byte[] image = BlueprintPicturesTests.Tavern();
        using var png = new MemoryStream();
        png.Write(image.AsSpan(0, image.Length - 12));
        byte[] padding = new byte[ShareTransferPages.PageBytes];
        Span<byte> n = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(n, padding.Length);
        png.Write(n); png.Write("tEXt"u8); png.Write(padding);
        uint crc = uint.MaxValue;
        foreach (byte b in "tEXt"u8.ToArray().Concat(padding))
        {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
        }
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(n, ~crc);
        png.Write(n); png.Write(image.AsSpan(image.Length - 12));
        byte[] large = png.ToArray();
        SharePng.Validate(large);
        using var input = new MemoryStream(new Schematic(1, 1, 1, [Voxel.Of(5)]).ToBytes());
        using var file = new MemoryStream();
        SchematicHeaders.Write(input, file, new ShaperMetadata { ThumbnailPng = large });
        var f = new ClipboardFixture();
        Assert.True(f.Services.Schematics.Accept(ClipboardFixture.Player, "large", file.ToArray()));
        f.Services.Registry.Register(new ShareTransferOperation(f.Services));
        var result = await f.Run("share.transfer", "action=pull", "phase=picture", "name=large");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(1, result.Data!.GetInt("sizeX"));
        Assert.Equal(0, result.Data.GetInt("count"));
        Assert.DoesNotContain(result.Data.Items, p => p.Key.StartsWith("data.", StringComparison.Ordinal));
    }

    [Fact]
    public void The_panel_requests_the_selected_picture_first_and_applies_it_to_both_views()
    {
        long now = 0; var session = new PanelSessionTests.Session();
        using var panel = new KilnShaper.Panel.ShaperPanel(session) { Clock = () => now };
        panel.OpenJob("blueprints");
        panel.Blueprints.SetServer(false, [new("shed", "Me", 0, 0), new("tavern", "Me", 0, 0)]);
        panel.Blueprints.Select("copy:tavern");
        panel.Tick();
        var request = session.Sent.Last();
        Assert.Equal("picture", request.Args.GetString("phase"));
        Assert.Equal("tavern", request.Args.GetString("name"));
        var png = KilnShaper.Panel.ShaperPanel.ShapeThumbnail(KilnShaper.Panel.ShapeChoices.All[0]);
        session.Answer(request.Id, data: ShareTransferPages.Encode(new(0, png)).Set("sizeX", 12).Set("sizeY", 8).Set("sizeZ", 20));
        panel.Tick();
        Assert.Equal("12 × 8 × 20 cells", panel.Blueprints.Selected!.Size);
        Assert.Equal(png, panel.Blueprints.Selected.ThumbnailPng);
        Assert.Equal(request.Id, session.Sent.Last().Id); // no burst after an immediate reply
        now = 351; panel.Tick();
        Assert.Equal("shed", session.Sent.Last().Args.GetString("name"));
    }

    [Fact]
    public async Task Preview_is_caller_scoped_and_uses_the_library_permission_for_library_files()
    {
        var services = new ShaperServices(new FakeWorld(), new FakeGuard(), new FakeLocator(), () => new(), new())
        { Library = new SchemTestLibrary { Bytes = new Schematic(1, 1, 1, [Voxel.Of(5)]).ToBytes() } };
        var permissions = new FakePermissions(); var player = new EntityId(71);
        permissions.Grant(player, ShaperNodes.Use);
        services.Registry.Register(new ShareTransferOperation(services));
        services.Registry.Register(new ShareLibraryOperation(services));
        services.Schematics.Accept(new(72), "private", ShareTests.FileBytes());
        var pipe = new RequestPipeline(services, new ShaperPolicy(permissions, () => new()), new FakeReplies());
        Task<OperationOutcome> Send(string op, string name) => pipe.Submit(new(player, "Builder"), new(1, op, null,
            new ShaperArgs().Set("action", "pull").Set("phase", "picture").Set("name", name), RequestFlags.None));
        Assert.False((await Send("share.transfer", "private")).Ok);
        Assert.Equal(RefusalCode.NoPermission, (await Send("share.library", "tower")).Code);
        permissions.Grant(player, ShareLibraryOperation.Permission);
        var preview = await Send("share.library", "tower");
        Assert.True(preview.Ok, preview.Text);
        Assert.True(KilnShaper.Panel.ShaperPanel.SafePicture(ShareTransferPages.Decode(preview.Data!).Bytes));
        Assert.Equal(1, preview.Data!.GetInt("sizeX"));
    }
}
