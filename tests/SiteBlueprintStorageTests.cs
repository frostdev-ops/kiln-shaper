using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Kiln;
using KilnShaper.Core;
using KilnShaper.Core.Clipboard;
using KilnShaper.Core.Schematics;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Share;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>A blueprint saved with site settings is a KLSITE package around an ordinary blueprint. It goes everywhere an
/// ordinary one goes: the PC, the server library and back. Crucible and data packs get the ordinary blueprint inside.</summary>
public sealed class SiteBlueprintStorageTests
{
    private sealed class Desktop : IShareDesktop
    {
        public Task OpenUrlAsync(string url) => Task.CompletedTask;
        public void Copy(string text) { }
    }

    /// <summary>Two cells: a painted dirt cell, then a block. Only the block belongs to the build unless told otherwise.</summary>
    private static byte[] Plain() => ShareTests.FileBytes(2, [1, 255, 140, 200]);
    private static byte[] Package(byte[]? plain = null, bool[]? included = null)
    {
        var clipboard = new CellClipboard(2, 1, 1, [new Cell(0, false), new Cell(Voxel.Of(140, 200).Raw, true)], []);
        var site = ClipboardSite.Create(clipboard, [false, false], [false, true], maxDepth: 4, supportMaterial: 140, replaceBuildings: false);
        return SchematicSitePackage.Write(plain ?? Plain(), site, included ?? [false, true]);
    }

    private static async Task InFolder(Func<string, Task> test)
    {
        string root = Path.Combine(Path.GetDirectoryName(typeof(ShareTests).Assembly.Location)!, "share-site-" + Guid.NewGuid().ToString("N"));
        try { Directory.CreateDirectory(root); await test(root); }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact] public void A_site_blueprint_is_checked_like_any_other_and_a_damaged_one_is_refused()
    {
        var good = Package();
        Assert.Equal(2, ShareFiles.Validate(good, out bool terrain).CellCount);
        Assert.False(terrain); // the dirt cell isn't part of the build
        ShareFiles.Validate(Package(included: [true, true]), out terrain); Assert.True(terrain);

        Assert.Throws<InvalidDataException>(() => ShareFiles.Validate(good, 1));          // the group's cell limit still counts
        Assert.Throws<InvalidDataException>(() => ShareFiles.Validate([.. good, 0]));
        Assert.Throws<InvalidDataException>(() => ShareFiles.Validate(good[..^1]));
        var changed = good.ToArray(); changed[^1] ^= 1;
        Assert.Throws<InvalidDataException>(() => ShareFiles.Validate(changed));
        // The build inside gets the full check, not only its checksum: this one has more cells than its size says.
        Assert.Throws<InvalidDataException>(() => ShareFiles.Validate(Package(ShareTests.FileBytes(2, new byte[6]))));
        for (int length = 0; length < good.Length; length++)
            Assert.Throws<InvalidDataException>(() => ShareFiles.Validate(good[..length]));
    }

    [Fact] public void A_site_blueprint_is_sent_header_first_like_any_other()
    {
        var bytes = Package(); var prefix = ShareFiles.Prefix(bytes);
        Assert.True(prefix.Length < bytes.Length); Assert.Equal(prefix, bytes[..prefix.Length]);
        Assert.Equal(2, ShareFiles.Header(prefix, bytes.Length).CellCount);
        Assert.Throws<InvalidDataException>(() => ShareFiles.Header(prefix, bytes.Length + 1));

        using var transfer = new ShareTransfer(bytes.Length, prefix.Length, Convert.ToHexString(SHA256.HashData(bytes)), 2);
        transfer.AddHeader(0, prefix); Assert.True(transfer.HeaderReady);
        transfer.AddFile(0, bytes); Assert.Equal(bytes, transfer.Finish());
        using var tooLarge = new ShareTransfer(bytes.Length, prefix.Length, new string('0', 64), 1);
        Assert.Throws<InvalidDataException>(() => tooLarge.AddHeader(0, prefix)); // refused before any cell is sent
    }

    [Fact] public Task Both_libraries_keep_list_and_draw_a_site_blueprint() => InFolder(root =>
    {
        var bytes = Package(); string personal = Path.Combine(root, "personal");
        Assert.Equal(bytes, File.ReadAllBytes(SharePersonalFiles.Save(personal, "garden_hut", bytes, TestContext.Current.CancellationToken)));
        var library = new SchematicLibrary(personal); var scan = library.Rescan();
        Assert.Empty(scan.Errors); var entry = Assert.Single(library.Entries);
        Assert.Equal(("Hut", new SchematicSize(2, 1, 1), 2L), (entry.Name, entry.Size, entry.CellCount));
        SharePng.Validate(SharePersonalFiles.Thumbnail(bytes));

        var server = new ShareServerLibrary(Path.Combine(root, "server"));
        var saved = server.Save("garden_hut", bytes, "Mina"); Assert.True(saved.Ok, saved.Text);
        Assert.Equal("garden_hut", Assert.Single(server.List(0, 12).Items).Name);
        Assert.True(server.TryLoad("garden_hut", out var loaded)); Assert.Equal(bytes, loaded);
        return Task.CompletedTask;
    });

    [Fact] public Task A_site_blueprint_goes_to_the_library_to_the_PC_and_back_to_the_server() => InFolder(async root =>
    {
        var settings = new ShaperServerSettings(); var registry = new OperationRegistry(); var permissions = new FakePermissions();
        var services = new ShaperServices(new FakeWorld(), new FakeGuard(), new FakeLocator(), () => settings, registry) { Library = new ShareServerLibrary(root) };
        registry.Register(new ShareLibraryOperation(services)); registry.Register(new ShareTransferOperation(services));
        var player = new EntityId(3); permissions.Grant(player, ShaperNodes.Use); permissions.Grant(player, ShaperNodes.SchematicsImport);
        permissions.Grant(player, ShareLibraryOperation.Permission);
        var pipe = new RequestPipeline(services, new ShaperPolicy(permissions, () => settings), new FakeReplies());
        async Task<ShaperArgs> Send(string op, ShaperArgs a)
        {
            var outcome = await pipe.Submit(new(player, "Mina"), new(1, op, null, a, RequestFlags.None));
            Assert.True(outcome.Ok, outcome.Text); return outcome.Data ?? new ShaperArgs();
        }
        async Task<byte[]> Download(string op, string name)
        {
            var info = await Send(op, new ShaperArgs().Set("action", "pull").Set("phase", "begin").Set("token", name).Set("name", name));
            var part = await Send("share.transfer", new ShaperArgs().Set("action", "pull").Set("phase", "part").Set("token", name).Set("offset", 0));
            var bytes = ShareTransferPages.Decode(part).Bytes; Assert.Equal(info.GetInt("length"), bytes.Length);
            await Send("share.transfer", new ShaperArgs().Set("action", "pull").Set("phase", "drop").Set("token", name)); return bytes;
        }
        var package = Package(); services.Schematics.Accept(player, "garden hut", package);
        Assert.Equal(package, await Download("share.transfer", "garden hut"));
        await Send("share.library", new ShaperArgs().Set("action", "save").Set("name", "garden hut"));
        Assert.Equal(package, await Download("share.library", "garden_hut"));

        var prefix = ShareFiles.Prefix(package);
        await Send("share.transfer", new ShaperArgs().Set("action", "begin").Set("token", "up").Set("length", package.Length).Set("header", prefix.Length).Set("sha256", Convert.ToHexString(SHA256.HashData(package))));
        await Send("share.transfer", ShareTransferPages.Encode(new(0, prefix)).Set("action", "header").Set("token", "up"));
        await Send("share.transfer", ShareTransferPages.Encode(new(0, package)).Set("action", "file").Set("token", "up"));
        await Send("share.transfer", new ShaperArgs().Set("action", "finish").Set("token", "up").Set("name", "back"));
        Assert.True(services.Schematics.TryGet(player, "back", out var back)); Assert.Equal(package, back);
    });

    [Fact] public Task Crucible_and_data_packs_get_the_ordinary_blueprint_inside() => InFolder(async root =>
    {
        string path = Path.Combine(root, "garden_hut.kschem"); File.WriteAllBytes(path, Package());
        byte[]? shared = null;
        using var http = new HttpClient(new ShareTests.FakeHttp(r =>
        {
            using var json = JsonDocument.Parse(r.Content!.ReadAsByteArrayAsync().Result);
            shared = Convert.FromBase64String(json.RootElement.GetProperty("file").GetString()!);
            return new(HttpStatusCode.Created) { Content = new StringContent("{\"blueprint\":{\"code\":\"KS-7H2K-9M3P\",\"visibility\":\"link\"}}") };
        }));
        using var actions = new SharePanelActions(new PanelSessionTests.Session(), new(http, null, new MemoryShareOwnerKeys()), root, Path.Combine(root, "exports"), new Desktop());
        var entry = new SchematicLibraryEntry(path, "Hut", new(2, 1, 1), 2, 0, "", [], null, null, 1, DateTime.UtcNow);
        actions.Share(entry); actions.ConfirmShare(); await actions.Completion;
        Assert.Contains("KS-7H2K-9M3P", actions.Status); Assert.Contains("leaves out its settings for Fit it to the ground", actions.Status);
        Assert.Equal(Plain(), shared);

        // Crucible's form takes ordinary blueprints too, so the file to pick is an ordinary copy next to the picture.
        actions.ListOnCrucible(); await actions.Completion;
        string copy = Path.Combine(Path.GetDirectoryName(actions.PicturePath)!, "garden_hut.kschem");
        Assert.Contains(copy, actions.Status); Assert.Equal(Plain(), File.ReadAllBytes(copy)); Assert.Equal(Package(), File.ReadAllBytes(path));

        var rule = new StructureExportRule { Trigger = StructureTrigger.Command };
        var pack = ShareExports.Export(Path.Combine(root, "pack"), Package(), rule, includeTerrain: true, includeProps: true);
        Assert.Equal(Plain(), File.ReadAllBytes(pack.SchematicPath));
        var blocks = ShareExports.Export(Path.Combine(root, "blocks"), Package(), rule, includeTerrain: false, includeProps: true);
        ShareFiles.Validate(File.ReadAllBytes(blocks.SchematicPath), out bool terrain); Assert.False(terrain);
    });

    [Fact] public async Task Crucible_never_hands_out_a_site_blueprint()
    {
        // The gallery's contract is the ordinary format; anything else from it is refused as before.
        using var http = new HttpClient(new ShareTests.FakeHttp(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Package()) }));
        await Assert.ThrowsAsync<InvalidDataException>(() => new ShareGalleryClient(http).FetchAsync("KS-7H2K-9M3P", TestContext.Current.CancellationToken));
    }
}
