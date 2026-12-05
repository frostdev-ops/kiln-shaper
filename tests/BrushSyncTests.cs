using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.CommandLine;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using KilnShaper.Tools;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>s3-brush review: the game's copy of the brush reaches the server even when a quiet sync is turned down, so a
/// later <c>//brush</c> merges onto what the player last chose (wheel changes included).</summary>
[Collection(HeldBrushCollection.Name)]
public sealed class BrushSyncTests : IDisposable
{
    private static readonly EntityId Ada = new(3);

    /// <summary>The game's session, sending through the real server pipeline. Answers arrive when <see cref="Pump"/> runs,
    /// like messages on a later tick. <see cref="RefuseSyncs"/> turns down that many quiet syncs first (a busy server).</summary>
    private sealed class PipelineSession(RequestPipeline pipe) : IShaperSession
    {
        private readonly Queue<Action> answers = new();
        private readonly List<(uint Id, Task<OperationOutcome> Task, string Op)> waiting = [];
        private uint next;
        public int RefuseSyncs { get; set; }
        public List<(string Op, ShaperArgs Args)> Sent { get; } = [];
        public bool Connected => true;
        public ShaperGrant Grant { get; } = new(true, false, "builder", ShaperTabs.All, 256 * 1024, 60, 10, false, true, true, true, true, false, 64, "Ready");
        public ShaperSelectionState Selection { get; } = new(0, null, null, null, 0);
        public bool Temporary { get; set; }

        public uint Send(string op, ShaperArgs? args = null, RequestFlags flags = RequestFlags.None, SelectionWire? selection = null, long seed = 0)
        {
            uint id = ++next;
            args ??= new ShaperArgs();
            Sent.Add((op, args));
            if (op == "brush" && args.Get(BrushPreset.SetKey) == BrushPreset.Sync && RefuseSyncs > 0)
            {
                RefuseSyncs--;
                answers.Enqueue(() => Refusal?.Invoke(new ShaperRefusal(id, op, RefusalCode.Busy, "Your last change is still running.")));
                return id;
            }
            waiting.Add((id, pipe.Submit(new ShaperCaller(Ada, "Ada"), new ShaperRequest(id, op, selection, args, flags, seed)), op));
            return id;
        }

        public void Pump()
        {
            foreach (var w in waiting.Where(w => w.Task.IsCompleted).ToArray())
            {
                waiting.Remove(w);
                var o = w.Task.Result;
                answers.Enqueue(o.Ok
                    ? () => Result?.Invoke(new ShaperResult(w.Id, w.Op, true, o.CellsChanged, o.JournalId, o.Text, o.Data ?? new ShaperArgs()))
                    : () => Refusal?.Invoke(new ShaperRefusal(w.Id, w.Op, o.Code, o.Text)));
            }
            while (answers.TryDequeue(out var a)) a();
        }

        public void Cancel(uint id) { }
        public event Action<ShaperGrant>? GrantChanged { add { } remove { } }
        public event Action<ShaperSelectionState>? SelectionChanged { add { } remove { } }
        public event Action<ShaperProgress>? Progress { add { } remove { } }
        public event Action<ShaperResult>? Result;
        public event Action<ShaperRefusal>? Refusal;
        public event Action<ShaperPreview>? Preview { add { } remove { } }
    }

    private readonly FakeWorld world = new() { Solid = c => c.Y < 0 };
    private readonly RequestPipeline pipe;
    private readonly PipelineSession session;
    private readonly BrushControllerTests.FakeInputs inputs = new();
    private readonly List<BrushPreset> saved = [];
    private readonly BrushController brush;
    private long now = 10_000;

    public BrushSyncTests()
    {
        HeldBrush.Reset();
        for (int x = -6; x <= 6; x++) for (int y = -3; y <= -1; y++) for (int z = -6; z <= 6; z++) world.Cells[new(x, y, z)] = Voxel.Of(5, 255);
        var settings = new ShaperServerSettings();
        var registry = new OperationRegistry();
        var services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        var perms = new FakePermissions();
        perms.Grant(Ada, ShaperNodes.Use);
        pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies(), () => now);
        session = new PipelineSession(pipe);
        var aim = new ShaperToolClick(new CellPos(0, -1, 0), false, KeyMods.None, false)
        { Ray = new AimRay(new WorldPosition(0.25, 3, 0.25), -Vector3.UnitY, Solid: new CellPos(0, -1, 0), Outside: new CellPos(0, 0, 0)) };
        brush = new BrushController(() => true, () => true, session, () => aim, BrushPreset.Default, _ => { }, saved.Add, _ => { }, inputs,
            new ShaperHintBoard(), a => a(), () => now);
    }

    public void Dispose()
    {
        brush.Dispose();
        HeldBrush.Reset();
    }

    private OperationOutcome Typed(params string[] words)
    {
        var p = ShaperCommandLine.Parse(words, "brush", false, out var error) ?? throw new InvalidOperationException(error);
        var task = pipe.Submit(new ShaperCaller(Ada, "Ada", 0, FromCommand: true), new ShaperRequest(0x8000_0001, p.Op, null, p.Args, p.Flags));
        Assert.True(task.IsCompleted);
        var r = task.Result;
        Assert.True(r.Ok, r.Text);
        Assert.True(ClientCommand.IsForward(r.Data, out _, out var forwarded));
        brush.Use(BrushPreset.Read(forwarded.Items)!); // what the game does with the forward
        return r;
    }

    [Fact]
    public void A_wheel_change_during_a_held_stroke_reaches_the_server_after_a_refused_sync_and_a_later_brush_keeps_it()
    {
        Typed("dig", "6", "0.5");
        world.Hold = new TaskCompletionSource<JobOutcome>(); // the stroke's dab keeps running
        brush.Tick();
        inputs.Key(ShaperInput.Left, down: true);
        Assert.Single(session.Sent, x => x.Args.Has(BrushAim.RayKey));
        Assert.True(inputs.Wheel(WandInput.WheelUp, KeyMods.Alt)); // strength 50% → 55%
        Assert.Equal(0.55, brush.Preset.Strength, 3);

        session.RefuseSyncs = 1;
        now += 1_000;
        brush.Tick();
        session.Pump(); // turned down
        int sentBefore = session.Sent.Count;
        brush.Tick();
        Assert.Equal(sentBefore, session.Sent.Count); // not at once: after a pause
        now += 5_000;
        brush.Tick();
        session.Pump(); // sent again, and the server takes it while the stroke still runs
        Assert.Equal(sentBefore + 2, session.Sent.Count); // retry plus the queued stroke end after the dab reply times out
        Assert.Single(session.Sent, x => x.Args.Has(BrushAim.EndKey));
        Assert.Equal(0.55, BrushPreset.Read(session.Sent[^1].Args.Items)!.Strength, 3);
        now += 60_000;
        brush.Tick();
        Assert.Equal(sentBefore + 2, session.Sent.Count); // done: nothing more to send
        Assert.Equal(0.55, Assert.Single(saved.Distinct()).Strength, 3);

        var r = Typed("size=8");
        Assert.StartsWith("Brush set: dig, size 8, strength 55%", r.Text);
        Assert.Equal(0.55, brush.Preset.Strength, 3);
        world.Hold.SetResult(new JobOutcome(true, false, false, 1, 1, ""));
    }

    [Fact]
    public async Task Joining_sends_the_game_s_copy_once_and_a_server_answer_settles_it()
    {
        brush.Use(new BrushPreset("dig", 3, 1, "none"));
        brush.SyncNow();
        brush.Tick();
        session.Pump();
        var sync = Assert.Single(session.Sent);
        Assert.Equal(BrushPreset.Sync, sync.Args.Get(BrushPreset.SetKey));
        now += 60_000;
        brush.Tick();
        Assert.Single(session.Sent);
        Assert.StartsWith("Your brush: dig, size 3,", (await pipe.Submit(new ShaperCaller(Ada, "Ada", 0, FromCommand: true),
            new ShaperRequest(9, "brush", null, new ShaperArgs(), RequestFlags.None))).Text);
    }
}
