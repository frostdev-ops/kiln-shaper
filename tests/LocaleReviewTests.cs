using Kiln;
using Kiln.TestKit;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Server;
using FakeWorld = KilnShaper.Tests.Fakes.FakeWorld;
using KilnShaper.Tuning;
using KilnShaper.WaterOps;
using Xunit;

namespace KilnShaper.Tests;

public sealed class LocaleReviewTests
{
    private sealed class Transport : IShaperTransport
    {
        public bool CanSend => true;
        public List<ShaperRequest> Sent { get; } = [];
        public void Hello(ShaperHello hello) { }
        public void Request(ShaperRequest request) => Sent.Add(request);
        public void Cancel(uint id) { }
    }

    [Fact]
    public void A_translated_welcome_keeps_the_selection_and_ready_preview_but_a_rights_change_still_drops_it()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var transport = new Transport();
            using var client = new ShaperClient(null!, transport, Config.Register<ShaperClientSettings>(ConfigKind.Client, "locale-welcome"));
            var grant = new PanelSessionTests.Session().Grant;
            client.OnWelcome(new(ShaperProtocol.Version, grant, .5));
            var selection = new PanelSessionTests.Session().Selection;
            client.OnSelection(selection);
            using var panel = new ShaperPanel(client);
            panel.SetGrid(.5, default);
            Assert.True(panel.Stage(new("undo")));
            var preview = Assert.Single(transport.Sent);
            client.OnResult(new(preview.Id, "undo", true, 0, 0, "Ready", new ShaperArgs().Set("steps", 1).Set("cells", 8)));
            panel.Tick();
            Assert.True(panel.HasPreview);
            int changes = 0;
            client.GrantChanged += _ => changes++;

            client.OnWelcome(new(ShaperProtocol.Version, grant with { Text = "준비됨" }, .5));
            panel.Tick();
            Assert.Equal("준비됨", client.Grant.Text);
            Assert.Equal(selection, client.Selection);
            Assert.True(panel.HasPreview);
            Assert.Equal(1, changes); // Permission-node refreshes still reach subscribers.
            Assert.Equal(new[] { "undo", "water.status" }, transport.Sent.Select(r => r.Op));

            client.OnWelcome(new(ShaperProtocol.Version, grant with { CanUse = false }, .5));
            panel.Tick();
            Assert.False(panel.HasPreview);
            Assert.Equal(2, changes);
        });
    }

    [Fact]
    public void A_tuning_save_refreshes_even_when_the_reply_is_in_the_previous_language()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var transport = new Transport();
            using var client = new ShaperClient(null!, transport, Config.Register<ShaperClientSettings>(ConfigKind.Client, "locale-tuning"));
            client.OnWelcome(new(ShaperProtocol.Version, new PanelSessionTests.Session().Grant));
            using var model = new TuningPanelModel(client, action => action());
            model.Refresh("server");
            client.OnResult(new(transport.Sent[0].Id, "tuning.get", true, 0, 0, "Ready", new ShaperArgs().Set("tier", "server")));
            Assert.NotNull(model.Values);
            var args = new ShaperArgs().Set("tier", "server").Set("field", "digRadius").Set("value", 2).Set("confirm", true);
            var state = new PlayerShaperState(new EntityId(3)) { Language = "ko" };
            var context = new OperationContext(new(state.Player, "p"), new(100, "tuning", null, args, RequestFlags.None),
                state, new FakeWorld(), client.Grant, null, null, null, CancellationToken.None);
            var saved = new TuningSetOperation((_, _) => null).RunAsync(context).GetAwaiter().GetResult();
            Assert.True(saved.Ok);
            // The reply was made in Korean; the client now reads English (the default test locale).
            client.OnResult(new(100, "tuning", true, 0, 0, saved.Text, saved.Data ?? ShaperArgs.Empty));
            Assert.Equal(2, transport.Sent.Count);
            Assert.Equal("tuning.get", transport.Sent[1].Op);
            Assert.True(saved.Data?.GetBool("tuning.saved"));
            // A preview or confirmation prompt must not cause a refresh.
            client.OnResult(new(101, "tuning", true, 0, 0, "Ready", ShaperArgs.Empty));
            Assert.Equal(2, transport.Sent.Count);
            // Older English servers lack the marker and still refresh.
            client.OnResult(new(102, "tuning", true, 0, 0, ShaperLocale.In("en", "tuning.ops.saved"), ShaperArgs.Empty));
            Assert.Equal(3, transport.Sent.Count);
        });
    }

    [Theory]
    [InlineData("en", "Some water had flowed or drained away since, or could not be restored.")]
    [InlineData("ko", "일부 물이 그동안 흘러가거나 빠져나갔거나 복원되지 못했습니다.")]
    public void Water_undo_shortfalls_are_translated_without_changing_the_english(string language, string expected) =>
        Assert.Equal(expected, WaterWords.Sentence(language,
            "4 cells changed since and were left alone; some water had flowed or drained away since, or could not be restored"));
}
