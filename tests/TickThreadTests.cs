using System.Reflection;
using Kiln;
using Kiln.TestKit;
using KilnShaper.Client;
using KilnShaper.Ops;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Tools;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>hotfix-101: 1.0.0's Shaper Wand acted like a game wand. At world load the brush sync wrote the client settings
/// (<c>ConfigFile.TrySet</c>, tick-thread only) from the client tick, which runs on the game's main thread: it threw five ticks
/// in a row and Kiln dropped the whole client tick handler (wand, brush, panel, Shaper mode). Kiln.TestKit's harness models
/// the rule: its config files throw off its tick thread, as the game's do. Here the test's own thread is the game's main
/// thread (the client tick, Client.Post work, the panel's queue), and <c>kiln.Run</c> is Kiln's tick thread
/// (<c>Scheduler.Post</c>).</summary>
[Collection(HeldBrushCollection.Name)]
public sealed class TickThreadTests
{
    private sealed class Transport : IShaperTransport
    {
        public bool CanSend => true;
        public List<ShaperRequest> Requests { get; } = [];
        public void Hello(ShaperHello hello) { }
        public void Request(ShaperRequest request) => Requests.Add(request);
        public void Cancel(uint id) { }
    }

    /// <summary>A panel whose tick can throw; counts its ticks.</summary>
    private sealed class Panel : IShaperPanel
    {
        public bool Throws { get; set; }
        public int Ticks { get; private set; }
        public bool IsOpen => false;
        public void Start() { }
        public void SetLibraryDirectory(string path) { }
        public void Tick()
        {
            Ticks++;
            if (Throws) throw new InvalidOperationException("the panel broke");
        }
        public void Toggle() { }
        public void Apply() { }
        public void Drop() { }
        public void Dispose() { }
    }

    /// <summary>A client feature; counts how often the client tick's pointer part asks it.</summary>
    private sealed class Feature : IShaperClientFeature
    {
        public int Asked { get; private set; }
        public bool YieldsPointer { get { Asked++; return false; } }
        public void Dispose() { }
    }

    private sealed class Rig : IDisposable
    {
        public readonly KilnHarness Kiln = new();
        public readonly Transport Transport = new();
        public readonly Panel Panel = new();
        public readonly Feature Feature = new();
        public readonly List<string> Warnings = [];
        public readonly BrushControllerTests.FakeInputs Inputs = new();
        public readonly ShaperHintBoard Board = new();
        public readonly ModConfig<ShaperClientSettings> Config;
        public readonly ShaperClient Client;
        public bool BrushThrows;
        public long Now = 1_000;

        public Rig(string name)
        {
            HeldBrush.Reset();
            // Built on the tick thread, as OnLoad builds them.
            Config = Kiln.Run(() => global::Kiln.Config.Register<ShaperClientSettings>(ConfigKind.Client, "tick-thread-" + name));
            Client = Kiln.Run(() => new ShaperClient(null!, Transport, Config)
            {
                TickPost = a => Kiln.Run(a),
                WarnLine = Warnings.Add,
                Hints = Board,
                Say = _ => { },
                Alert = _ => { },
                Post = a => a(),
                TestPanel = Panel,
                TestFeatures = [Feature],
            });
            // The real wiring (ShaperClient.Start): the brush saves through the client's SaveBrush.
            Client.TestBrush = new BrushController(() => BrushThrows ? throw new InvalidOperationException("the brush broke") : 1,
                () => true, Client, () => null, BrushPreset.Default, _ => { }, Client.SaveBrush, _ => { }, Inputs, Board, a => a(), () => Now);
        }

        public void Dispose()
        {
            try { Kiln.Run(Client.Dispose); }
            finally
            {
                HeldBrush.Reset();
                Kiln.Dispose();
            }
        }
    }

    [Fact]
    public void The_harness_settings_refuse_a_write_off_the_tick_thread_like_the_game()
    {
        using var kiln = new KilnHarness();
        var config = kiln.Run(() => Config.Register<ShaperClientSettings>(ConfigKind.Client, "tick-thread-rule"));
        var e = Assert.Throws<InvalidOperationException>(() => config.TrySet(ShaperClient.BrushSettingKey, "kind=dig", out _));
        Assert.Contains("tick thread", e.Message);
        kiln.Run(() => Assert.True(config.TrySet(ShaperClient.BrushSettingKey, BrushPreset.Default.Text, out var error), error));
    }

    [Fact]
    public void The_brush_sync_at_world_load_saves_the_brush_on_the_tick_thread_and_reaches_the_server()
    {
        using var rig = new Rig("sync");
        var preset = new BrushPreset("dig", 6, 0.5, "smooth");
        rig.Client.TestBrush!.Use(preset);
        rig.Client.TestBrush.SyncNow(); // what OnWelcome posts
        for (int i = 0; i < 6; i++) rig.Client.TickParts(); // the client tick, on the game's main thread
        Assert.Empty(rig.Warnings);
        Assert.Equal(preset.Text, rig.Config.Value.Brush);
        Assert.Contains(rig.Transport.Requests, r => r.Op == "brush");
        Assert.True(rig.Client.TestBrush.Held);
    }

    [Fact]
    public void A_forwarded_brush_saves_on_the_tick_thread()
    {
        using var rig = new Rig("save");
        var preset = new BrushPreset("paint", 4, 0.25, "linear");
        var second = new BrushPreset("dig", 2, 1, "none", Mask: "ground,5");
        var eighth = new BrushPreset("smooth", 9, 0.5, "smooth");
        rig.Client.SaveBrush(2, second);
        rig.Client.SaveBrush(8, eighth);
        var kept = BrushPreset.ParseNumbered(rig.Config.Value.Brushes); // a relog reads these
        Assert.Equal(second, kept[2]);
        Assert.Equal(eighth, kept[8]);
        rig.Client.SaveBrush(1, preset); // Client.Post work (UseBrush) runs on the game's main thread
        Assert.Equal(preset.Text, rig.Config.Value.Brush);
    }

    [Fact]
    public void One_part_of_the_client_tick_throwing_never_stops_the_others_and_is_logged_once_with_its_stack()
    {
        using var rig = new Rig("guard");
        rig.Client.TestTickGuard.Clock = () => rig.Now;
        rig.Panel.Throws = true;
        rig.Client.TestBrush!.SyncNow();
        for (int i = 0; i < 10; i++) rig.Client.TickParts(); // never throws: Kiln never counts a fault
        Assert.Equal(10, rig.Panel.Ticks);
        Assert.True(rig.Client.TestBrush.Held);                // the brush ran after the panel threw
        Assert.Contains(rig.Transport.Requests, r => r.Op == "brush");
        Assert.Equal(10, rig.Feature.Asked);                   // and so did the parts after it
        var line = Assert.Single(rig.Warnings);
        Assert.Contains("panel", line);
        Assert.Contains("the panel broke", line);
        Assert.Contains("   at ", line);                        // with its stack

        // The brush breaks too: the panel and the parts after the brush still run.
        rig.Panel.Throws = false;
        rig.BrushThrows = true;
        for (int i = 0; i < 5; i++) rig.Client.TickParts();
        Assert.Equal(15, rig.Panel.Ticks);
        Assert.Equal(15, rig.Feature.Asked);
        Assert.Equal(2, rig.Warnings.Count);
        Assert.Contains("brush", rig.Warnings[1]);
        Assert.Contains("the brush broke", rig.Warnings[1]);

        // A part that works again and breaks again is logged again (once a minute at most: review-101).
        rig.Now += 60_000;
        rig.Panel.Throws = true;
        rig.Client.TickParts();
        Assert.Equal(3, rig.Warnings.Count);
    }

    /// <summary>review-101: a part that fails every other tick (a brush that throws only at some aims) is not "failing
    /// every tick", so log-once-in-a-row alone wrote a stack trace on every second client tick. A part that broke again
    /// soon after working is logged again only once a minute, and that line says how many failures were not logged.</summary>
    [Fact]
    public void A_part_that_fails_on_and_off_is_not_logged_on_every_failure()
    {
        var lines = new List<string>();
        long now = 1_000;
        var guard = new TickGuard(lines.Add) { Clock = () => now };
        for (int i = 0; i < 200; i++, now += 16)
            guard.Run("brush", i % 2 == 0 ? () => throw new InvalidOperationException("flaky") : () => { });
        Assert.Single(lines);
        now += 60_000;
        guard.Run("brush", () => throw new InvalidOperationException("flaky"));
        Assert.Equal(2, lines.Count);
        Assert.Contains("99 more", lines[1]);
        // Other parts keep their own record.
        guard.Run("wand", () => throw new InvalidOperationException("boom"));
        Assert.Equal(3, lines.Count);
    }

    [Fact]
    public void A_tick_guard_logs_a_failing_part_once_until_it_works_again()
    {
        var lines = new List<string>();
        long now = 0;
        var guard = new TickGuard(lines.Add) { Clock = () => now };
        Assert.False(guard.Run("wand", () => throw new InvalidOperationException("boom")));
        Assert.False(guard.Run("wand", () => throw new InvalidOperationException("boom")));
        Assert.True(guard.Failing("wand"));
        Assert.True(guard.Run("brush", () => { }));
        Assert.Single(lines);
        Assert.True(guard.Run("wand", () => { }));
        Assert.False(guard.Failing("wand"));
        now += 60_000;
        Assert.False(guard.Run("wand", () => throw new InvalidOperationException("boom")));
        Assert.Equal(2, lines.Count);
        // A log that throws never takes the tick down.
        Assert.False(new TickGuard(_ => throw new IOException("disk full")).Run("panel", () => throw new InvalidOperationException()));
    }

    [Fact]
    public void The_panel_settings_switches_save_on_the_tick_thread()
    {
        using var kiln = new KilnHarness();
        // Named like the mod's own (kiln-shaper-client.json), which the panel looks up.
        var config = kiln.Run(() => Config.Register<ShaperClientSettings>(ConfigKind.Client, "kiln-shaper"));
        var session = new PanelSessionTests.Session { Tick = a => kiln.Run(a) };
        var panel = kiln.Run(() => new ShaperPanel(session));
        try
        {
            // The panel's queue drains in its Tick, on the game's main thread.
            panel.SetBrushHologram(false);
            typeof(ShaperPanel).GetMethod("SavePreviewBudget", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(panel, [3100]);
            panel.Tick();
            Assert.False(config.Value.ShowBrushHologram);
            Assert.Equal(3100, config.Value.FallbackFaceBudget);
            Assert.DoesNotContain("could not be saved", panel.Message);
        }
        finally { kiln.Run(panel.Dispose); }
    }

    [Fact]
    public void A_settings_write_that_fails_on_the_tick_thread_says_so_in_the_panel()
    {
        using var kiln = new KilnHarness();
        var session = new PanelSessionTests.Session { Tick = a => kiln.Run(a) };
        var panel = kiln.Run(() => new ShaperPanel(session));
        try
        {
            panel.SetBrushHologram(false); // no settings file registered
            panel.Tick();
            panel.Tick();
            Assert.Contains("could not be saved", panel.Message);
        }
        finally { kiln.Run(panel.Dispose); }
    }
    /// <summary>review-101: Kiln's <c>Scheduler.Post</c> runs the work at the next step, not at once as the other tests'
    /// ticks do. Saves made before that step land in the order they were made: the last switch and the last brush win.</summary>
    [Fact]
    public void Saves_queued_for_a_later_tick_land_in_order()
    {
        using var kiln = new KilnHarness();
        var config = kiln.Run(() => Config.Register<ShaperClientSettings>(ConfigKind.Client, "kiln-shaper"));
        var queued = new Queue<Action>();
        void Step() => kiln.Run(() => { while (queued.TryDequeue(out var work)) work(); });
        var session = new PanelSessionTests.Session { Tick = queued.Enqueue };
        var panel = kiln.Run(() => new ShaperPanel(session));
        var client = kiln.Run(() => new ShaperClient(null!, new Transport(), config) { TickPost = queued.Enqueue, WarnLine = _ => { } });
        try
        {
            panel.SetBrushHologram(true);
            panel.SetBrushHologram(false);
            var a = new BrushPreset("paint", 4, 0.25, "linear");
            var b = new BrushPreset("dig", 6, 0.5, "smooth");
            client.SaveBrush(1, a);
            client.SaveBrush(1, b);
            client.SaveBrush(1, a);
            Assert.True(config.Value.ShowBrushHologram); // nothing written before Kiln's step
            Step();
            panel.Tick();
            Assert.False(config.Value.ShowBrushHologram);
            Assert.Equal(a.Text, config.Value.Brush);
            Assert.DoesNotContain("could not be saved", panel.Message);
        }
        finally { kiln.Run(panel.Dispose); kiln.Run(client.Dispose); }
    }

    /// <summary>The Area card's switch works before Kiln's step has saved it, and gives way to the settings file afterwards.</summary>
    [Fact]
    public void The_block_grid_switch_works_at_once_and_is_remembered()
    {
        using var kiln = new KilnHarness();
        var config = kiln.Run(() => Config.Register<ShaperClientSettings>(ConfigKind.Client, "kiln-shaper"));
        var queued = new Queue<Action>();
        void Step() => kiln.Run(() => { while (queued.TryDequeue(out var work)) work(); });
        var client = kiln.Run(() => new ShaperClient(null!, new Transport(), config) { TickPost = queued.Enqueue, WarnLine = _ => { } });
        var panel = kiln.Run(() => new ShaperPanel(client));
        try
        {
            Assert.False(client.ShowBlockGrid); // off until the player wants it
            panel.SetBlockGrid(true);
            Assert.True(client.ShowBlockGrid);
            Assert.False(config.Value.ShowBlockGrid);
            Step();
            Assert.True(config.Value.ShowBlockGrid);
            Assert.True(client.ShowBlockGrid);
            panel.SetBlockGrid(false); // twice before the step: the last one counts, now and later
            panel.SetBlockGrid(true);
            panel.SetBlockGrid(false);
            Assert.False(client.ShowBlockGrid);
            Step();
            Assert.False(client.ShowBlockGrid);
            Assert.False(config.Value.ShowBlockGrid);
            config.Value.ShowBlockGrid = true; // the file, changed by hand
            Assert.True(client.ShowBlockGrid);
        }
        finally { kiln.Run(panel.Dispose); kiln.Run(client.Dispose); }
    }

    [Fact]
    public void A_block_grid_switch_that_cannot_be_saved_still_works_and_says_so()
    {
        using var kiln = new KilnHarness();
        var config = kiln.Run(() => Config.Register<ShaperClientSettings>(ConfigKind.Client, "tick-thread-grid")); // not the file the card saves to
        var client = kiln.Run(() => new ShaperClient(null!, new Transport(), config) { TickPost = a => kiln.Run(a), WarnLine = _ => { } });
        var panel = kiln.Run(() => new ShaperPanel(client));
        try
        {
            panel.SetBlockGrid(true);
            panel.Tick();
            panel.Tick();
            Assert.Contains("could not be saved", panel.Message);
            Assert.True(client.ShowBlockGrid);
        }
        finally { kiln.Run(panel.Dispose); kiln.Run(client.Dispose); }
    }
}
