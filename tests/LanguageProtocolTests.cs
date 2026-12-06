using System.Collections;
using System.Reflection;
using Kiln;
using Kiln.TestKit;
using KilnShaper.Client;
using KilnShaper.Protocol;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>The client's game language reaching the server (<see cref="ShaperLanguage"/>): an additive message, so protocol
/// version 2 and channel version "1" stay and older peers on either side still work.</summary>
public sealed class LanguageProtocolTests
{
    private static T RoundTrip<T>(T message) where T : INetMessage<T>
    {
        var w = new NetWriter();
        message.Encode(w);
        var r = new NetReader(w.ToArray());
        var back = T.Decode(ref r);
        Assert.Equal(0, r.Remaining);
        return back;
    }

    [Fact]
    public void The_language_message_round_trips()
    {
        foreach (var tag in new[] { "en-us", "ko-kr", "pt-br", "zh-cn", "es-419" })
            Assert.Equal(new ShaperLanguage(tag), RoundTrip(new ShaperLanguage(tag)));
    }

    [Fact]
    public void A_tag_longer_than_the_limit_does_not_decode()
    {
        var w = new NetWriter();
        new ShaperLanguage(new string('a', ShaperLanguage.MaxBytes + 1)).Encode(w);
        Assert.ThrowsAny<Exception>(() =>
        {
            var r = new NetReader(w.ToArray());
            ShaperLanguage.Decode(ref r);
        });
    }

    [Theory]
    [InlineData("ko-KR", "ko-kr")]
    [InlineData(" pt_BR ", "pt-br")]
    [InlineData("de", "de")]
    [InlineData("es-419", "es-419")]
    [InlineData("zh-Hans-CN", "zh-hans-cn")]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("k", null)]
    [InlineData("ko kr", null)]
    [InlineData("../en", null)]
    [InlineData("한국어", null)]
    [InlineData("abcdefghijklmnopqrstuvwxyzabcdefghijk", null)]
    public void A_language_is_normalized_like_kiln_and_anything_else_is_refused(string? said, string? kept) =>
        Assert.Equal(kept, ShaperLanguage.TryNormalize(said));

    [Fact]
    public void The_versions_stay_and_the_older_messages_keep_their_ids_with_the_language_last()
    {
        Assert.Equal(2, ShaperProtocol.Version);
        Assert.Equal("1", ShaperProtocol.ChannelVersion);
        // 1.4.0's table, in id order: an older peer registers exactly these, so their ids must not move. An older server has no
        // type for the new last id: Kiln hands such a message to the channel's OnRaw handler or drops it (Kiln.Network
        // Engine.cs at v0.2.0-dev.32.23: "if (mt is null) { if (ch.Raw is { } raw) ...; return; }"), and Shaper sets no
        // OnRaw, so an older server ignores the language and reads the hello after it as before. An older client never sends
        // it: that player's server texts are English (LocaleTests).
        Type[] old = [typeof(ShaperHello), typeof(ShaperWelcome), typeof(ShaperRequest), typeof(ShaperProgress), typeof(ShaperResult),
            typeof(ShaperRefusal), typeof(ShaperCancel), typeof(ShaperSelectionState), typeof(ShaperPreviewPage), typeof(ShaperChunk)];
        using var kiln = new KilnHarness();
        var table = kiln.Run(() =>
        {
            using var channel = ShaperProtocol.Open(new ShaperHandlers());
            Assert.Equal("1", channel.Version);
            return Table(channel);
        });
        Assert.Equal(old.Length + 1, table.Count);
        for (ushort id = 0; id < old.Length; id++) Assert.Equal(old[id], table[id].Type);
        Assert.Equal(typeof(ShaperLanguage), table[(ushort)old.Length].Type);
        Assert.Equal(NetDirection.ToServer, table[(ushort)old.Length].Direction);
    }

    /// <summary>The channel's id table (Kiln.Network keeps it internal: <c>NetChannel.ById</c>, id to type and direction).</summary>
    private static Dictionary<ushort, (Type Type, NetDirection Direction)> Table(NetChannel channel)
    {
        var byId = (IDictionary)typeof(NetChannel).GetField("ById", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(channel)!;
        var table = new Dictionary<ushort, (Type, NetDirection)>();
        foreach (DictionaryEntry e in byId)
        {
            var mt = e.Value!.GetType();
            table[(ushort)e.Key] = ((Type)mt.GetProperty("Type", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(e.Value)!
                    ?? (Type)mt.GetField("Type", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(e.Value)!,
                (NetDirection)(mt.GetProperty("Direction", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(e.Value)
                    ?? mt.GetField("Direction", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(e.Value)!));
        }
        return table;
    }

    // ---- the client says it ----

    [Fact]
    public void The_client_says_its_language_at_every_hello_and_then_only_when_it_changed_at_most_once_a_second()
    {
        var said = new LanguageSaid();
        string game = "ko-kr";
        Assert.Null(said.Next(0, () => game, atHello: false)); // no hello yet this session: nothing to update
        Assert.Equal("ko-kr", said.Next(0, () => game, atHello: true));
        Assert.Null(said.Next(500, () => game, atHello: false));
        Assert.Null(said.Next(1000, () => game, atHello: false)); // looked: unchanged
        game = "de-de";
        Assert.Null(said.Next(1500, () => game, atHello: false)); // within a second of the last look
        Assert.Equal("de-de", said.Next(2000, () => game, atHello: false));
        Assert.Equal("de-de", said.Next(2100, () => game, atHello: true)); // a hello says it again (the server may be new)
        Assert.Null(said.Next(9000, () => throw new InvalidOperationException("no Kiln"), atHello: false));
        said.Reset();
        Assert.Null(said.Said);
        Assert.Null(said.Next(20_000, () => game, atHello: false));
    }

    private sealed class Transport : IShaperTransport
    {
        public List<string> Said { get; } = [];
        public bool CanSend => true;
        public void Hello(ShaperHello hello) => Said.Add("hello");
        public void Language(string language) => Said.Add(language);
        public void Request(ShaperRequest request) { }
        public void Cancel(uint id) { }
    }

    private sealed class OlderTransport : IShaperTransport
    {
        public bool CanSend => true;
        public void Hello(ShaperHello hello) { }
        public void Request(ShaperRequest request) { }
        public void Cancel(uint id) { }
    }

    [Fact]
    public void The_client_sends_the_language_through_its_transport()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "language-test");
            var transport = new Transport();
            long now = 0;
            string game = "ko-kr";
            using var client = new ShaperClient(null!, transport, config) { Clock = () => now, GameLanguage = () => game };
            client.SayLanguage(atHello: true);
            client.SayLanguage(atHello: false);
            now = 5000;
            game = "ja-jp";
            client.SayLanguage(atHello: false);
            Assert.Equal(["ko-kr", "ja-jp"], transport.Said);
            // A transport that predates the message (a test fake, another build) ignores it.
            using var older = new ShaperClient(null!, new OlderTransport(), config) { GameLanguage = () => game };
            older.SayLanguage(atHello: true);
        });
    }
}
