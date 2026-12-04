using System.Reflection;
using Kiln;
using Kiln.TestKit;
using KilnShaper.Client;
using KilnShaper.Protocol;
using Xunit;

namespace KilnShaper.Tests;

public sealed class ClipboardHotkeyTests
{
    private static void Answer(HotkeyStager stager, uint id, bool ok, ShaperArgs? data)
    {
        // Test the additive API without making the red run fail to compile on its old two-argument version.
        var overload = typeof(HotkeyStager).GetMethod(nameof(HotkeyStager.Answer), [typeof(uint), typeof(bool), typeof(ShaperArgs)]);
        Assert.NotNull(overload);
        overload.Invoke(stager, [id, ok, data]);
    }

    [Fact]
    public void Fallback_Enter_echoes_only_the_frozen_token_and_does_not_mutate_original_arguments()
    {
        var sent = new List<(ShaperArgs Args, RequestFlags Flags, long Seed)>();
        var stager = new HotkeyStager((op, args, flags, selection, seed) => { sent.Add((args, flags, seed)); return (uint)sent.Count; });
        var original = new ShaperArgs().Set("at", "8,0,0");
        Assert.True(stager.Stage("paste", original, null, 77));
        Answer(stager, 1, true, new ShaperArgs().Set("preview.token", "frozen-plan").Set("cells", 20));
        Assert.True(stager.Ready);
        Assert.Equal(2u, stager.Apply());
        Assert.Equal("frozen-plan", sent[1].Args.GetString("preview.token"));
        Assert.Equal("8,0,0", sent[1].Args.GetString("at"));
        Assert.False(sent[1].Args.Has("cells"));
        Assert.False(original.Has("preview.token"));
        Assert.Equal(RequestFlags.None, sent[1].Flags);
        Assert.Equal(77, sent[1].Seed);
        Assert.False(stager.HasPreview);
    }

    [Fact]
    public void Answers_for_other_previews_cannot_bind_a_token_or_make_the_current_one_ready()
    {
        var stager = new HotkeyStager((op, args, flags, selection, seed) => 7);
        stager.Stage("cut", new(), null, 77);
        Answer(stager, 6, true, new ShaperArgs().Set("preview.token", "wrong"));
        Assert.False(stager.Ready);
        Assert.Equal(0u, stager.Apply());
        Answer(stager, 7, false, new ShaperArgs().Set("preview.token", "refused"));
        Assert.False(stager.HasPreview);
    }

    [Fact]
    public void Tokenless_results_and_the_existing_Answer_api_still_work()
    {
        var sent = new List<ShaperArgs>();
        var stager = new HotkeyStager((op, args, flags, selection, seed) => { sent.Add(args); return (uint)sent.Count; });
        stager.Stage("cut", new(), null, 77);
        Answer(stager, 1, true, null);
        Assert.Equal(2u, stager.Apply());
        Assert.False(sent[1].Has("preview.token"));
        stager.Stage("cut", new(), null, 77);
        stager.Answer(3, true);
        Assert.Equal(4u, stager.Apply());
    }

    [Theory]
    [InlineData("paste", true)]
    [InlineData("cut", false)]
    [InlineData("set", false)]
    public void Paste_does_not_need_a_selection_but_cut_and_clear_still_do(string operation, bool allowed)
    {
        int sends = 0;
        var stager = new HotkeyStager((op, args, flags, selection, seed) => { sends++; Assert.Null(selection); return 7; });
        var key = new Hotkey(HotkeyKind.Stage, operation, new Dictionary<string, string>(), false);
        bool staged = ShaperHotkeys.Stage(key, null, false, 77, _ => false, stager, out bool viaPanel);
        Assert.Equal(allowed, staged);
        Assert.Equal(allowed ? 1 : 0, sends);
        Assert.False(viaPanel);
    }

    [Fact]
    public void Ctrl_V_through_client_Hotkey_without_selection_previews_then_applies_the_frozen_token()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var transport = new Transport();
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "clipboard-hotkey-test");
            // No lifecycle or feature startup is needed to exercise the actual input dispatch and result handlers.
            using var client = new ShaperClient(null!, transport, config);
            var hotkey = typeof(ShaperClient).GetMethod("Hotkey", BindingFlags.Instance | BindingFlags.NonPublic)!;
            hotkey.Invoke(client, [ShaperHotkeys.Map(ShaperInput.V, KeyMods.Ctrl)]);
            var preview = Assert.Single(transport.Requests);
            Assert.Equal("paste", preview.Op);
            Assert.Null(preview.Selection);
            Assert.True((preview.Flags & RequestFlags.Preview) != 0);
            client.OnResult(new(preview.Id, "paste", true, 0, 0, "Ready.", new ShaperArgs().Set("preview.token", "frozen-plan")));
            typeof(ShaperClient).GetMethod("ApplyStaged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(client, null);
            Assert.Equal(2, transport.Requests.Count);
            Assert.Equal("frozen-plan", transport.Requests[1].Args.GetString("preview.token"));
            Assert.Equal(preview.Seed, transport.Requests[1].Seed);
            Assert.False((transport.Requests[1].Flags & RequestFlags.Preview) != 0);
        });
    }

    private sealed class Transport : IShaperTransport
    {
        public bool CanSend => true;
        public List<ShaperRequest> Requests { get; } = [];
        public void Hello(ShaperHello hello) { }
        public void Request(ShaperRequest request) => Requests.Add(request);
        public void Cancel(uint id) { }
    }

    [Fact]
    public void A_token_that_would_exceed_the_protocol_argument_budget_drops_the_preview()
    {
        var stager = new HotkeyStager((op, args, flags, selection, seed) => 7);
        var full = new ShaperArgs();
        for (int i = 0; i < ShaperProtocol.MaxArgs; i++) full.Set("arg" + i, i);
        stager.Stage("paste", full, null, 77);
        Answer(stager, 7, true, new ShaperArgs().Set("preview.token", "frozen-plan"));
        Assert.False(stager.HasPreview);
        Assert.Equal(0u, stager.Apply());
    }
}
