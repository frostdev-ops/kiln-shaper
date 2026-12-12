using System.Reflection;
using Kiln;
using Kiln.TestKit;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>1.5.1 (AlphaNovaLight): R, M and Q+wheel on a blueprint placed from the Blueprints panel. The placement is the
/// armed Paste tool's frozen preview; R and M turn the server clipboard, so the preview has to be built again from the
/// turned clipboard (Enter would otherwise place the old, unturned plan), and Q+wheel moves the preview at once.</summary>
public sealed class PasteTurnKeysTests
{
    private static readonly ShaperToolClick Aim = new(new(5, 1, 5), false, KeyMods.None, false);

    private static (PanelSessionTests.Session Session, ShaperPanel Panel, IShaperTool Tool) PlacedBlueprint()
    {
        var session = new PanelSessionTests.Session();
        var panel = new ShaperPanel(session);
        // The Blueprints card's "Place it" once the blueprint is in the clipboard.
        typeof(ShaperPanel).GetMethod("ArmPlace", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(panel, ["house"]);
        var tool = Assert.IsAssignableFrom<IShaperTool>(panel.ArmedTool);
        tool.Primary(Aim);
        var preview = Assert.Single(session.Sent);
        Assert.Equal("paste", preview.Op);
        Assert.True(preview.Flags.HasFlag(RequestFlags.Preview));
        Ready(session, panel, preview.Id);
        return (session, panel, tool);
    }

    private static void Ready(PanelSessionTests.Session session, ShaperPanel panel, uint id)
    {
        session.Surface(id, 1);
        session.Answer(id, data: new ShaperArgs().Set("preview.token", "plan-" + id));
        panel.Tick();
        Assert.Equal(PreviewPhase.Ready, panel.State.Phase);
    }

    [Fact]
    public void Turning_the_clipboard_previews_a_placed_blueprint_again_at_the_same_spot_and_a_click_there_applies_it()
    {
        var (session, panel, tool) = PlacedBlueprint();
        using var _ = panel;
        Assert.True(panel.ClipboardTurned());
        Assert.Equal(2, session.Sent.Count);
        var again = session.Sent[1];
        Assert.Equal("paste", again.Op);
        Assert.True(again.Flags.HasFlag(RequestFlags.Preview));
        Assert.Equal("5,1,5", again.Args.GetString("at"));
        Assert.False(again.Args.Has("preview.token"));
        Assert.Equal(again.Id, panel.State.PreviewId);
        Ready(session, panel, again.Id);
        // Still the tool's own preview: the second click on the spot places the turned blueprint with the new plan.
        tool.Primary(Aim);
        Assert.Equal(3, session.Sent.Count);
        Assert.False(session.Sent[2].Flags.HasFlag(RequestFlags.Preview));
        Assert.Equal("plan-" + again.Id, session.Sent[2].Args.GetString("preview.token"));
        Assert.Equal("5,1,5", session.Sent[2].Args.GetString("at"));
    }

    [Fact]
    public void Q_wheel_moves_a_placed_blueprint_preview_up_at_once_and_the_click_on_the_aim_applies_it()
    {
        var (session, panel, tool) = PlacedBlueprint();
        using var _ = panel;
        Assert.True(tool.TryWheel(2, KeyMods.None, vertical: true));
        Assert.Equal(2, session.Sent.Count);
        Assert.True(session.Sent[1].Flags.HasFlag(RequestFlags.Preview));
        Assert.Equal("5,3,5", session.Sent[1].Args.GetString("at"));
        Ready(session, panel, session.Sent[1].Id);
        tool.Primary(Aim); // the same aim, with the lift: the preview's spot
        Assert.Equal(3, session.Sent.Count);
        Assert.False(session.Sent[2].Flags.HasFlag(RequestFlags.Preview));
        Assert.Equal("5,3,5", session.Sent[2].Args.GetString("at"));
    }

    [Fact]
    public void With_no_paste_preview_showing_a_turn_rebuilds_nothing_and_Q_wheel_only_moves_the_next_click()
    {
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        typeof(ShaperPanel).GetMethod("ArmPlace", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(panel, ["house"]);
        var tool = panel.ArmedTool!;
        Assert.False(panel.ClipboardTurned());
        Assert.True(tool.TryWheel(1, KeyMods.None, vertical: true));
        Assert.Empty(session.Sent);
        tool.Primary(Aim);
        Assert.Equal("5,2,5", Assert.Single(session.Sent).Args.GetString("at"));
        // A preview of something else (a shape) is not rebuilt by a clipboard turn.
        Assert.True(panel.ArmTool(new("sphere", Parameters: new Dictionary<string, string> { ["radius"] = "2" }), "Ball"));
        panel.ArmedTool!.Primary(Aim);
        Assert.Equal(2, session.Sent.Count);
        Assert.False(panel.ClipboardTurned());
        Assert.Equal(2, session.Sent.Count);
    }

    [Fact]
    public void A_staged_Ctrl_V_paste_preview_in_the_panel_is_staged_again_after_a_turn()
    {
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        Assert.True(panel.Stage(new("paste", Seed: 9)));
        Ready(session, panel, 1);
        Assert.True(panel.ClipboardTurned());
        Assert.Equal(2, session.Sent.Count);
        Assert.Equal("paste", session.Sent[1].Op);
        Assert.True(session.Sent[1].Flags.HasFlag(RequestFlags.Preview));
        Assert.Equal(9, session.Sent[1].Seed);
    }

    [Fact]
    public void R_and_M_answers_rebuild_the_panel_paste_preview() => Client((client, transport, panel) =>
    {
        Press(client, ShaperInput.R);
        var turn = Assert.Single(transport.Requests);
        Assert.Equal("rotate", turn.Op);
        panel.Rebuilds = true;
        client.OnResult(new(turn.Id, "rotate", true, 0, 0, "Turn: the copied blueprint is ready.", ShaperArgs.Empty));
        Assert.Equal(1, panel.Turned);

        Press(client, ShaperInput.M);
        var mirror = transport.Requests[^1];
        Assert.Equal("flip", mirror.Op);
        panel.Rebuilds = false;   // no paste preview on screen: the server's answer shows as an info toast instead
        client.OnResult(new(mirror.Id, "flip", true, 0, 0, "Mirror: the copied blueprint is ready.", ShaperArgs.Empty));
        Assert.Equal(2, panel.Turned);

        // A refused turn, or an answer to something else, rebuilds nothing.
        Press(client, ShaperInput.R);
        client.OnRefusal(new(transport.Requests[^1].Id, "rotate", RefusalCode.Busy, "Busy."));
        client.OnResult(new(transport.Requests[^1].Id, "rotate", true, 0, 0, "late", ShaperArgs.Empty));
        Assert.Equal(2, panel.Turned);
    });

    [Fact]
    public void Without_a_panel_a_staged_Ctrl_V_preview_is_previewed_again_after_R_and_Enter_uses_the_new_plan() => Client((client, transport, _) =>
    {
        Hotkey(client, ShaperHotkeys.Map(ShaperInput.V, KeyMods.Ctrl));
        var first = Assert.Single(transport.Requests);
        client.OnResult(new(first.Id, "paste", true, 0, 0, "Ready.", new ShaperArgs().Set("preview.token", "old-plan")));
        Press(client, ShaperInput.R);
        var turn = transport.Requests[^1];
        client.OnResult(new(turn.Id, "rotate", true, 0, 0, "Turned.", ShaperArgs.Empty));
        var again = transport.Requests[^1];
        Assert.Equal(3, transport.Requests.Count);
        Assert.Equal("paste", again.Op);
        Assert.True((again.Flags & RequestFlags.Preview) != 0);
        Assert.False(again.Args.Has("preview.token"));
        Assert.Equal(first.Seed, again.Seed);
        client.OnResult(new(again.Id, "paste", true, 0, 0, "Ready.", new ShaperArgs().Set("preview.token", "turned-plan")));
        typeof(ShaperClient).GetMethod("ApplyStaged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(client, null);
        Assert.Equal("turned-plan", transport.Requests[^1].Args.GetString("preview.token"));
    }, withPanel: false);

    [Fact]
    public void The_stager_only_restages_a_paste()
    {
        var sent = new List<string>();
        var stager = new HotkeyStager((op, args, flags, selection, seed) => { sent.Add(op); return (uint)sent.Count; });
        Assert.False(stager.Restage());
        stager.Stage("cut", new(), null, 1);
        Assert.False(stager.Restage());
        Assert.Single(sent);
    }

    private static void Press(ShaperClient client, uint code) => Hotkey(client, ShaperHotkeys.Map(code, KeyMods.None));

    private static void Hotkey(ShaperClient client, Hotkey key) =>
        typeof(ShaperClient).GetMethod("Hotkey", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(client, [key]);

    private static void Client(Action<ShaperClient, Transport, TurnPanel> test, bool withPanel = true)
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var transport = new Transport();
            var panel = new TurnPanel();
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "paste-turn-keys-" + (withPanel ? "panel" : "none"));
            using var client = withPanel
                ? new ShaperClient(null!, transport, config) { TestPanel = panel, Say = _ => { }, Post = a => a() }
                : new ShaperClient(null!, transport, config) { Say = _ => { }, Post = a => a() };
            test(client, transport, panel);
        });
    }

    private sealed class TurnPanel : IShaperPanel
    {
        public bool Rebuilds;
        public int Turned;
        public bool IsOpen => false;
        public bool ClipboardTurned() { Turned++; return Rebuilds; }
        public void Start() { }
        public void SetLibraryDirectory(string path) { }
        public void Tick() { }
        public void Toggle() { }
        public void Apply() { }
        public void Drop() { }
        public void Dispose() { }
    }

    private sealed class Transport : IShaperTransport
    {
        public bool CanSend => true;
        public List<ShaperRequest> Requests { get; } = [];
        public void Hello(ShaperHello hello) { }
        public void Request(ShaperRequest request) => Requests.Add(request);
        public void Cancel(uint id) { }
    }
}
