using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KilnShaper.Core.Schematics;
using KilnShaper.Share;
using Xunit;

namespace KilnShaper.Tests;

public sealed class ShareTests
{
    internal static byte[] FileBytes(int x = 2, byte[]? raw = null)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(new { format = "kiln.schematic", version = 1, name = "Hut", size = new[] { x, 1, 1 }, cellSize = .5,
            anchor = new[] { 0, 0, 0 }, cellOrder = "x,y,z", cellEncoding = "u16le material|fill<<8, deflate", props = Array.Empty<object>() });
        using var packed = new MemoryStream();
        using (var deflate = new DeflateStream(packed, CompressionLevel.SmallestSize, true)) deflate.Write(raw ?? new byte[x * 2]);
        using var file = new MemoryStream(); using var writer = new BinaryWriter(file);
        writer.Write("KSCHEM\r\n"u8); writer.Write(1u); writer.Write(json.Length); writer.Write(json); writer.Write((int)packed.Length); writer.Write(packed.ToArray());
        return file.ToArray();
    }

    [Fact] public void Files_require_exact_framing_and_exact_cell_payload_before_import()
    {
        var good = FileBytes(); Assert.Equal(2, ShareFiles.Validate(good).CellCount);
        Assert.Throws<InvalidDataException>(() => ShareFiles.Validate([.. good, 0]));
        Assert.Throws<InvalidDataException>(() => ShareFiles.Validate(FileBytes(raw: [0, 0])));
        Assert.Throws<InvalidDataException>(() => ShareFiles.Validate(FileBytes(raw: new byte[6])));
        Assert.Throws<InvalidDataException>(() => ShareFiles.Validate(good[..^1]));
        var trailing = good.Concat(new byte[] { 3, 0 }).ToArray();
        int prefix = ShareFiles.Prefix(good).Length;
        BinaryPrimitives.WriteInt32LittleEndian(trailing.AsSpan(prefix - 4), trailing.Length - prefix);
        Assert.Throws<InvalidDataException>(() => ShareFiles.Validate(trailing));
    }

    [Fact] public void Header_must_be_accepted_before_file_and_group_size_is_enforced()
    {
        var bytes = FileBytes(10); var header = ShareFiles.Prefix(bytes);
        using var transfer = new ShareTransfer(bytes.Length, header.Length, Convert.ToHexString(SHA256.HashData(bytes)), 9);
        Assert.Throws<InvalidDataException>(() => transfer.AddFile(0, bytes));
        Assert.Throws<InvalidDataException>(() => transfer.AddHeader(0, header));
        Assert.Equal(0, transfer.FileOffset);
    }

    [Fact] public void Transfer_is_paged_resumes_at_offsets_and_rejects_bad_hash_or_header_swap()
    {
        var bytes = FileBytes(5000, RandomNumberGenerator.GetBytes(10000)); var header = ShareFiles.Prefix(bytes);
        using var transfer = new ShareTransfer(bytes.Length, header.Length, Convert.ToHexString(SHA256.HashData(bytes)), 5000);
        foreach (var page in ShareTransferPages.Split(header)) transfer.AddHeader(page.Offset, page.Bytes);
        foreach (var page in ShareTransferPages.Split(bytes))
        {
            var args = ShareTransferPages.Encode(page);
            Assert.True(args.Count <= 64); Assert.All(args.Items, p => Assert.True(Encoding.UTF8.GetByteCount(p.Value) <= 4096));
            var decoded = ShareTransferPages.Decode(args); Assert.Equal(page.Bytes, decoded.Bytes);
            transfer.AddFile(decoded.Offset, decoded.Bytes);
        }
        Assert.Equal(bytes, transfer.Finish());
        using var bad = new ShareTransfer(bytes.Length, header.Length, new string('0', 64), 0);
        bad.AddHeader(0, header); bad.AddFile(0, bytes);
        Assert.Throws<InvalidDataException>(() => bad.Finish());
    }

    [Fact] public void Store_is_one_per_player_bounded_idle_and_disconnect_drops_it()
    {
        long now = 0; using var store = new ShareTransferStore(() => now);
        var bytes = FileBytes(); var header = ShareFiles.Prefix(bytes);
        store.Begin(1, "a", bytes.Length, header.Length, Convert.ToHexString(SHA256.HashData(bytes)), 0);
        Assert.Throws<InvalidDataException>(() => store.Begin(1, "b", bytes.Length, header.Length, new string('0', 64), 0));
        now = ShareTransferStore.IdleMilliseconds + 1;
        Assert.Throws<InvalidDataException>(() => store.Get(1, "a"));
        store.Begin(1, "b", bytes.Length, header.Length, new string('0', 64), 0);
        store.Drop(1); Assert.Throws<InvalidDataException>(() => store.Get(1, "b"));
    }

    [Theory]
    [InlineData("ks7h2k9m3p", "KS-7H2K-9M3P")]
    [InlineData("KS-0000-0000", "KS-0000-0000")]
    public void Codes_follow_the_gallery_contract(string input, string canonical) => Assert.Equal(canonical, ShareGalleryClient.Code(input));

    [Theory]
    [InlineData("../KS-7H2K-9M3P")][InlineData("Kſ7H2K9M3P")][InlineData(" KS-7H2K-9M3P")][InlineData("KS-OOOO-IIII")]
    public void Codes_reject_aliases_paths_and_spaces(string code) => Assert.Throws<InvalidDataException>(() => ShareGalleryClient.Code(code));

    internal sealed class FakeHttp(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) => Task.FromResult(respond(request));
    }
    private sealed class Session : IShareSessionProvider
    {
        public ValueTask<string?> GetSessionAsync(CancellationToken cancel) => ValueTask.FromResult<string?>(new string('a', 43));
    }

    [Fact] public async Task Public_fetch_validates_bytes_and_does_not_send_the_session()
    {
        var bytes = FileBytes(); int count = 0;
        using var http = new HttpClient(new FakeHttp(request =>
        {
            Assert.Null(request.Headers.Authorization); count++;
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        }));
        var gallery = new ShareGalleryClient(http, new Session());
        Assert.Equal(bytes, await gallery.FetchAsync("ks7h2k9m3p", default)); Assert.Equal(1, count);
    }

    [Fact] public async Task Pending_404_is_not_reported_as_a_lost_code()
    {
        using var http = new HttpClient(new FakeHttp(_ => new(HttpStatusCode.NotFound)));
        var error = await Assert.ThrowsAsync<ShareGalleryException>(() => new ShareGalleryClient(http).FetchAsync("KS-7H2K-9M3P", default));
        Assert.Contains("not found, or not approved yet", error.Message);
    }

    [Fact] public async Task Downloads_are_bounded_and_malformed_payloads_never_reach_disk()
    {
        using var http = new HttpClient(new FakeHttp(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) }));
        await Assert.ThrowsAsync<InvalidDataException>(() => new ShareGalleryClient(http).FetchAsync("KS-7H2K-9M3P", default));
    }

    [Fact] public async Task Upload_uses_only_the_relay_bearer_and_reports_pending_review()
    {
        using var http = new HttpClient(new FakeHttp(request =>
        {
            Assert.Equal(new string('a', 43), request.Headers.Authorization?.Parameter);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.EndsWith("/schematics", request.RequestUri!.AbsolutePath);
            return new(HttpStatusCode.Created) { Content = new StringContent("{\"schematic\":{\"code\":\"KS-7H2K-9M3P\",\"state\":\"pending\"}}") };
        }));
        var result = await new ShareGalleryClient(http, new Session()).ShareAsync(FileBytes(), "Hut", [], new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, default);
        Assert.Equal("KS-7H2K-9M3P", result.Code); Assert.Contains("once it is approved", result.Message);
    }

    [Fact] public void Export_writes_K13_layout_with_each_visual_trigger_choice()
    {
        string root = Path.Combine(Path.GetDirectoryName(typeof(ShareTests).Assembly.Location)!, "share-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var trigger in Enum.GetValues<StructureTrigger>())
            {
                var rule = new StructureExportRule { Trigger = trigger, At = new(1, 2, 3), Event = trigger == StructureTrigger.Event ? "world.ready" : null };
                var result = ShareExports.Export(Path.Combine(root, trigger.ToString()), FileBytes(), rule);
                Assert.True(File.Exists(result.SchematicPath)); Assert.True(File.Exists(result.ContentPath));
                Assert.Equal("structures", Path.GetFileName(Path.GetDirectoryName(result.SchematicPath)));
            }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
