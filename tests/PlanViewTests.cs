using System.Numerics;
using Kiln;
using Kiln.TestKit;
using KilnShaper.Adapters;
using KilnShaper.Client;
using KilnShaper.Core.Clipboard;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Panel;
using KilnShaper.PlanView;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Site;
using KilnShaper.Tests.Fakes;
using KilnShaper.Tests.Site;
using FakeWorld = KilnShaper.Tests.Fakes.FakeWorld;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Wave 4 Row #35 Plan View unit and end-to-end integration tests: detached visual camera picking,
/// UI scale invariance, zoom and multi-segment rays, shifted/letterboxed viewports, optional edge pan with blocked
/// edges, stale-frame rejection, screen/chat/menu/focus transitions, UI click &amp; stale button guards, two camera
/// owners (fake + KilnHarness.Camera), clean teardown, distinct Surface/OutsideFace/Air/Blocked rendering,
/// #20 binding defaults &amp; rebinding, server authority (reach/protection/unloaded), and end-to-end compatibility
/// alongside Terrain Sample (#37), Blueprint (#38), Site Mode (#34), and normal crosshair mode.</summary>
public sealed partial class PlanViewTests
{
    private const byte Dirt = 3;
    private const byte Sandstone = 19;
    private const byte Wood = 143;
    private const byte Stone = 155;
    private static readonly EntityId Player = new(42);
    private static readonly ShaperGrid Grid = ShaperGrid.Default;

    private static readonly ShaperGrant AdminGrant = new(true, true, "admin", ShaperTabs.All, 4_000_000, 0, 20, false,
        true, true, true, true, false, 64, "Ready");

    private static readonly ShaperGrant BuilderGrant = new(true, false, "builder", ShaperTabs.Builder, 4_000_000, 60, 10, false,
        true, true, true, true, false, 64, "Ready");

    private static readonly ShaperGrant OwnBasesGrant = new(true, false, "limited", ShaperTabs.Builder, 4_000_000, 60, 10, true,
        true, false, false, false, false, 64, "Ready");

    // ---- test doubles ----

    private sealed class FakeCameraBackend : IPlanCameraBackend
    {
        private ulong nextLease = 1;
        public CameraCapability Capabilities { get; set; } =
            CameraCapability.LocalPose | CameraCapability.LocalFov | CameraCapability.RenderedSnapshot;
        public CameraVisualResult Visual { get; set; } =
            new(false, "no frame", CameraReason.NoCameraFrame, null);
        public Func<CameraVisualResult>? VisualProvider { get; set; }
        public CameraLease? ActiveLease { get; private set; }
        public string? ActiveOwner { get; private set; }
        public List<(string Call, ulong Lease, CameraOverride? Request)> Calls { get; } = [];
        public Func<CameraOverride, CameraResult>? OnSetLocal { get; set; }
        public event Action<CameraChange>? Changed;

        /// <summary>As Kiln does it: the answer to a request comes at a later step. Each entry here gives one.</summary>
        public bool AnswersLater { get; set; }
        public Queue<Action> Later { get; } = [];
        private Task<CameraResult> Answer(CameraResult result)
        {
            if (!AnswersLater) return Task.FromResult(result);
            var answer = new TaskCompletionSource<CameraResult>();
            Later.Enqueue(() => answer.SetResult(result));
            return answer.Task;
        }

        public CameraCapability LocalCapabilities() => Capabilities;

        public Task<CameraResult> SetLocal(CameraOverride request)
        {
            if (OnSetLocal is not null)
            {
                var custom = OnSetLocal(request);
                Calls.Add(("SetLocal", custom.Lease.Value, request));
                if (custom.Ok) { ActiveLease = custom.Lease; ActiveOwner = "plan"; }
                return Task.FromResult(custom);
            }
            if (ActiveLease is { Value: > 0 } && ActiveOwner != "plan")
            {
                Calls.Add(("SetLocal:Busy", 0, request));
                return Task.FromResult(new CameraResult(false, "busy", CameraReason.Busy, default, 0, CameraCommitScope.None));
            }
            var lease = new CameraLease(nextLease++, CameraEndpoint.Local, EntityId.None, 1);
            ActiveLease = lease;
            ActiveOwner = "plan";
            Calls.Add(("SetLocal", lease.Value, request));
            if (request.Path is { Keys.Count: > 0 } path)
                SetVisualFromPose(path.Keys[0].Pose, request.Lens?.FieldOfViewDegrees ?? 60f);
            return Answer(new CameraResult(true, null, CameraReason.None, lease, 1, CameraCommitScope.ClientFrame));
        }

        public Task<CameraResult> Update(CameraLease lease, CameraOverride replacement, CameraUpdateTiming timing)
        {
            Calls.Add(("Update", lease.Value, replacement));
            if (ActiveLease is not { } active || active.Value != lease.Value)
                return Answer(new CameraResult(false, "unknown lease", CameraReason.UnknownLease, lease, 0, CameraCommitScope.None));
            if (replacement.Path is { Keys.Count: > 0 } path)
                SetVisualFromPose(path.Keys[0].Pose, replacement.Lens?.FieldOfViewDegrees ?? 60f);
            return Answer(new CameraResult(true, null, CameraReason.None, lease, 2, CameraCommitScope.ClientFrame));
        }

        public Task<CameraResult> End(CameraLease lease)
        {
            Calls.Add(("End", lease.Value, null));
            if (ActiveLease is { } active && active.Value == lease.Value)
            {
                ActiveLease = null;
                ActiveOwner = null;
                Changed?.Invoke(new CameraChange(lease, 1, CameraChangeKind.Ended, CameraEndReason.Released, CameraReason.None, null, 0));
                return Task.FromResult(new CameraResult(true, null, CameraReason.None, lease, 1, CameraCommitScope.ClientFrame));
            }
            return Task.FromResult(new CameraResult(true, null, CameraReason.None, lease, 1, CameraCommitScope.None, AlreadyEnded: true));
        }

        public CameraVisualResult GetVisual() => VisualProvider is not null ? VisualProvider() : Visual;

        public void SetVisualFromPose(CameraPose pose, float fovDegrees = 60f, float aspect = 16f / 9f,
            float near = 0.1f, float far = 1000f, ulong frame = 10, uint sessionGen = 1)
        {
            Visual = new CameraVisualResult(true, null, CameraReason.None,
                new CameraVisualSnapshot(pose, fovDegrees, aspect, near, far, frame, frame, sessionGen, TimeSpan.FromMilliseconds(2)));
        }

        public CameraLease TakeOverByOtherOwner()
        {
            var old = ActiveLease;
            var foreign = new CameraLease(nextLease++, CameraEndpoint.Local, EntityId.None, 1);
            ActiveLease = foreign;
            ActiveOwner = "other-mod";
            if (old is { Value: > 0 } prev)
            {
                Changed?.Invoke(new CameraChange(prev, 1, CameraChangeKind.Ended, CameraEndReason.Superseded,
                    CameraReason.None, "superseded by higher priority camera", 11));
            }
            Changed?.Invoke(new CameraChange(foreign, 1, CameraChangeKind.Applied, CameraEndReason.None, CameraReason.None, null, 11));
            return foreign;
        }

        public void EmitWorldStopped()
        {
            if (ActiveLease is not { Value: > 0 } prev) return;
            ActiveLease = null;
            ActiveOwner = null;
            Changed?.Invoke(new CameraChange(prev, 1, CameraChangeKind.Ended, CameraEndReason.WorldStopped, CameraReason.StaleWorld, "world stopped", 0));
        }
    }

    private sealed class FakeEnvironment : IPlanEnvironment
    {
        public PlanEnvironmentSnapshot State = new(
            InGame: true,
            ClientWorldSession: 1,
            ServerWorldSession: 1,
            PlayerAlive: true,
            PlayerPosition: new WorldPosition(0, 0, 0),
            PlayCamera: new RenderCamera(new WorldPosition(0, 2, 0), Quaternion.Identity, MathF.PI / 3f),
            Screen: ScreenKind.InGame,
            PopupOpen: false,
            KilnMenuOpen: false,
            OpenKilnScreens: false,
            TextInputActive: false,
            ShaperPanelOpen: false);

        public PlanEnvironmentSnapshot Read() => State;
    }

    private sealed class RecordingDrawSink : IPlanDrawSink
    {
        public List<(Vector2 A, Vector2 B, Color Color)> Lines { get; } = [];
        public List<(PlanRect Rect, Color Color, bool Filled)> Rects { get; } = [];
        public List<(Vector2[] Points, Color Color)> Polygons { get; } = [];
        public List<(Vector2 Center, float Radius, Color Color, bool Filled)> Circles { get; } = [];
        public List<(Vector2 Pos, string Text, Color Color)> Texts { get; } = [];

        public void Line(Vector2 a, Vector2 b, Color color, float thickness = 1.5f) => Lines.Add((a, b, color));
        public void Rect(float x0, float y0, float x1, float y1, Color color, float thickness = 1.5f, float rounding = 0) =>
            Rects.Add((new(x0, y0, x1 - x0, y1 - y0), color, false));
        public void FillRect(float x0, float y0, float x1, float y1, Color color, float rounding = 0) =>
            Rects.Add((new(x0, y0, x1 - x0, y1 - y0), color, true));
        public void FillPolygon(ReadOnlySpan<Vector2> points, Color color) => Polygons.Add((points.ToArray(), color));
        public void Circle(float x, float y, float radius, Color color, float thickness = 1.5f, int segments = 24) =>
            Circles.Add((new(x, y), radius, color, false));
        public void FillCircle(float x, float y, float radius, Color color, int segments = 20) =>
            Circles.Add((new(x, y), radius, color, true));
        public void Text(float x, float y, string text, Color color, float size, TextAlign align = TextAlign.Left, TextStyle style = TextStyle.Shadow, bool middle = false) =>
            Texts.Add((new(x, y), text, color));
        public float MeasureTextWidth(string text, float size) => text.Length * size * 0.55f;
    }

    private sealed class LiveServerSession : IShaperSession, IShaperReplies
    {
        private readonly RequestPipeline pipe;
        private readonly EntityId player;
        private uint nextId;
        private ShaperSelectionState selection = new(0, null, null, null, 0);

        public LiveServerSession(RequestPipeline pipe, EntityId player, ShaperGrant grant)
        {
            this.pipe = pipe;
            this.player = player;
            Grant = grant;
        }

        public bool Connected { get; set; } = true;
        public ShaperGrant Grant { get; set; }
        public ShaperSelectionState Selection => selection;
        public AreaView Area { get; set; } = AreaView.Default;
        public bool Temporary { get; set; }
        public IShaperTargetSource? TargetSource { get; set; }
        public ShaperTarget? LastTarget { get; set; }
        public ShaperTarget? Target => LastTarget;
        public CellPos? Aim => LastTarget is { IsAvailable: true } t ? t.Cell : null;

        public List<ShaperRequest> Sent { get; } = [];
        public List<ShaperResult> Results { get; } = [];
        public List<ShaperRefusal> Refusals { get; } = [];
        public List<uint> Canceled { get; } = [];
        public bool DeferReplies { get; set; }
        private readonly Queue<Action> deferred = [];

        public event Action<ShaperGrant>? GrantChanged;
        public event Action<ShaperSelectionState>? SelectionChanged;
        public event Action<ShaperProgress>? Progress;
        public event Action<ShaperResult>? Result;
        public event Action<ShaperRefusal>? Refusal;
        public event Action<ShaperPreview>? Preview;

        public uint Send(string op, ShaperArgs? args = null, RequestFlags flags = RequestFlags.None, SelectionWire? sel = null, long seed = 0)
        {
            if (!Connected) return 0;
            uint id = ++nextId;
            if (Temporary) flags |= RequestFlags.Temporary;
            var req = new ShaperRequest(id, op, sel, args ?? new ShaperArgs(), flags, seed);
            Sent.Add(req);
            var outcome = pipe.Submit(new ShaperCaller(player, "builder"), req).GetAwaiter().GetResult();

            void Deliver()
            {
                if (outcome.Ok)
                {
                    var res = new ShaperResult(id, op, true, outcome.CellsChanged, outcome.JournalId, outcome.Text, outcome.Data ?? ShaperArgs.Empty);
                    Results.Add(res);
                    Result?.Invoke(res);
                }
                else
                {
                    var refu = new ShaperRefusal(id, op, outcome.Code, outcome.Text);
                    Refusals.Add(refu);
                    Refusal?.Invoke(refu);
                }
            }

            if (DeferReplies)
            {
                bool pick = op == PlanPickKeys.PickOp;
                if (pick) MostWaiting = Math.Max(MostWaiting, ++waitingPicks);
                deferred.Enqueue(() =>
                {
                    if (pick) waitingPicks--;
                    Deliver();
                });
                sentAt.Enqueue(tickNo);
            }
            else Deliver();
            return id;
        }

        // a round trip: replies come this many ticks after their request
        private readonly Queue<int> sentAt = [];
        private int tickNo, waitingPicks;
        /// <summary>The most picks that ever waited for their reply at once.</summary>
        public int MostWaiting { get; set; }

        /// <summary>One tick later: delivers every reply whose request went out <paramref name="lagTicks"/> ticks ago.</summary>
        public void DeliverAfter(int lagTicks)
        {
            tickNo++;
            while (sentAt.TryPeek(out int at) && tickNo - at >= lagTicks)
            {
                sentAt.Dequeue();
                deferred.Dequeue()();
            }
        }

        public int FlushDeferred()
        {
            int n = 0;
            sentAt.Clear();
            while (deferred.TryDequeue(out var act)) { act(); n++; }
            return n;
        }

        public void Cancel(uint id) => Canceled.Add(id);

        public void SetGrant(ShaperGrant next)
        {
            Grant = next;
            GrantChanged?.Invoke(next);
        }

        public void ProgressCallback(EntityId p, ShaperProgress pr) => Progress?.Invoke(pr);
        void IShaperReplies.Progress(EntityId p, ShaperProgress pr) => Progress?.Invoke(pr);
        void IShaperReplies.Preview(EntityId p, ShaperPreviewPage page)
        {
            var asm = new PreviewAssembler();
            if (asm.Add(page, out _) is { } done) Preview?.Invoke(done);
        }
        void IShaperReplies.Selection(EntityId p, ShaperSelectionState s)
        {
            selection = s;
            SelectionChanged?.Invoke(s);
        }
    }

    private sealed class PlanTestRig : IDisposable
    {
        public FakeWorld World { get; } = new() { ApplyEdits = true, DirectCells = true, PatchCells = true, OccupancyFromVoxel = true };
        public FakeGuard Guard { get; } = new();
        public FakeLocator Locator { get; } = new();
        public FakePermissions Permissions { get; } = new();
        public ShaperServerSettings ServerSettings { get; } = new();
        public PlanViewSettings PlanSettings { get; } = new();
        public FakeCameraBackend Camera { get; } = new();
        public FakeEnvironment Env { get; } = new();
        public PlanViewBindings Bindings { get; } = new();
        public ShaperHintBoard Hints { get; } = new();
        public List<string> Toasts { get; } = [];
        public List<string> Warnings { get; } = [];
        public RequestPipeline Pipe { get; }
        public LiveServerSession Session { get; }
        public PlanViewClientFeature Feature { get; }
        public long Now = 10_000;
        public bool ModeOn = true;
        public IShaperTool? ArmedTool;
        public bool PanelOpen { get; set; }
        public PlanCameraRig Rig => Feature.Rig;
        public List<(string Id, KeyMods Mods)> ShortcutsHandled { get; } = [];
        public List<(int Delta, KeyMods Mods, bool Vertical)> ToolWheelsHandled { get; } = [];

        public PlanTestRig(bool admin = true, bool ownBasesOnly = false, Func<float, float, PlanViewport>? viewportOverride = null)
        {
            CoreSelection.Register();
            World.CellHistory = new FakeCellHistory(World);
            var registry = new OperationRegistry();
            var services = new ShaperServices(World, Guard, Locator, () => ServerSettings, registry);
            registry.Discover(services);
            ShaperStubs.RegisterMissing(registry);

            if (admin) Permissions.Grant(Player, ShaperNodes.Admin);
            else Permissions.Grant(Player, ShaperNodes.Use, ShaperNodes.Bases, ShaperNodes.Props);
            if (ownBasesOnly)
            {
                ServerSettings.Groups.Add("limited_group=limited");
                Permissions.Groups[Player.Value] = ["limited_group"];
            }
            Locator.Positions[Player.Value] = new WorldPosition(0, 0, 0);

            var grant = admin ? AdminGrant : ownBasesOnly ? OwnBasesGrant : BuilderGrant;
            var repliesProxy = new ProxyReplies();
            Pipe = new RequestPipeline(services, new ShaperPolicy(Permissions, () => ServerSettings), repliesProxy, () => Now);
            Session = new LiveServerSession(Pipe, Player, grant);
            repliesProxy.Target = Session;

            var sink = new SessionFallbackPlanActionSink(
                Session,
                readArmedTool: () => ArmedTool,
                readPanelOpen: () => PanelOpen,
                toast: Warnings.Add,
                onExitMode: () => ModeOn = false,
                onExtraShortcut: (id, mods) => { ShortcutsHandled.Add((id, mods)); return true; },
                onExtraWheel: (d, m, v) =>
                {
                    if (ArmedTool is { } tool && tool.TryWheel(d, m, v)) return true;
                    ToolWheelsHandled.Add((d, m, v));
                    return true;
                });

            Feature = new PlanViewClientFeature(
                Session,
                () => ModeOn,
                Camera,
                Env,
                () => PlanSettings,
                Bindings,
                actionSink: sink,
                hints: Hints,
                toast: Toasts.Add,
                warn: Warnings.Add,
                clock: () => Now,
                postToClient: a => a(),
                saveEdgePan: on => PlanSettings.EdgePanEnabled = on,
                viewportOverride: viewportOverride);
        }

        public void FillFloor(int minX, int maxX, int minZ, int maxZ, int y = 0, byte mat = Dirt)
        {
            for (int x = minX; x <= maxX; x++)
            for (int z = minZ; z <= maxZ; z++)
                World.Cells[new CellPos(x, y, z)] = Voxel.Of(mat, 255);
        }

        public ShaperTarget? StepPick(Vector2 pixel, float width = 1920, float height = 1080, float uiScale = 1f, bool snapToFace = false, double airDistance = 8)
        {
            Feature.ProcessPointer(pixel, false, false, false, KeyMods.None, width, height, uiScale);
            var frame = new ShaperTargetFrame(Grid, Env.State.PlayCamera, airDistance, snapToFace, true, width, height);
            _ = Feature.Read(frame);
            Feature.Tick();
            var resolved = Feature.Read(frame);
            Session.LastTarget = resolved;
            return resolved;
        }

        public void Advance(long ms)
        {
            Now += ms;
            Feature.Tick();
        }

        public void Dispose() => Feature.Dispose();

        private sealed class ProxyReplies : IShaperReplies
        {
            public IShaperReplies? Target;
            public void Progress(EntityId p, ShaperProgress pr) => Target?.Progress(p, pr);
            public void Preview(EntityId p, ShaperPreviewPage page) => Target?.Preview(p, page);
            public void Selection(EntityId p, ShaperSelectionState s) => Target?.Selection(p, s);
        }
    }

    private sealed class FakePreviewBackend : IPreviewFaceBackend
    {
        public bool Available => false;
        public IPreviewFaceBatch Create(IReadOnlyList<WorldFace> faces, WorldFaceOptions options) => throw new NotSupportedException();
    }

    // ---- 1. Core non-centre overhead pick, preview and place with visual camera facing away from player aim ----

    [Fact]
    public void Fake_visual_camera_facing_away_from_player_aim_picks_previews_and_places_non_centre_cell()
    {
        using var rig = new PlanTestRig(admin: true);
        // Original floor at y = 0 (world y = 0..0.5 m) covering cells x = -20..30, z = -20..30.
        rig.FillFloor(-20, 30, -20, 30, y: 0, mat: Dirt);

        // Player stands at origin facing NORTH (+Z); play crosshair aims straight at (0, 0, +10).
        var playerPos = new WorldPosition(0, 0, 0);
        rig.Locator.Positions[Player.Value] = playerPos;
        var playCamPos = new WorldPosition(0, 2, 0);
        var playCamRot = CameraPose.LookAt(playCamPos, new WorldPosition(0, 0, 10), Vector3.UnitY).Rotation;
        rig.Env.State = rig.Env.State with
        {
            PlayerPosition = playerPos,
            PlayCamera = new RenderCamera(playCamPos, playCamRot, MathF.PI / 3f),
        };

        Assert.True(rig.Feature.Enter());
        Assert.True(rig.Feature.Enabled);
        Assert.True(rig.Feature.HasCameraLease);

        // Point the overhead visual camera SOUTH (-Z, completely away from player aim!) overlooking x = +6 m, z = -8 m.
        var overheadFocus = new WorldPosition(6.0, 0.5, -8.0);
        var overheadEye = new WorldPosition(6.0, 24.0, -2.0);
        var overheadPose = CameraPose.LookAt(overheadEye, overheadFocus, Vector3.UnitY);
        rig.Camera.SetVisualFromPose(overheadPose, fovDegrees: 60f, aspect: 16f / 9f, near: 0.1f, far: 500f, frame: 42, sessionGen: 1);

        // Choose a known NON-CENTRE target cell (22, 0, -12) -> top surface centre at (11.25, 0.5, -5.75).
        var targetCell = new CellPos(22, 0, -12);
        var topSurfacePoint = new WorldPosition(targetCell.X * 0.5 + 0.25, 0.5, targetCell.Z * 0.5 + 0.25);
        var proj = rig.Camera.Visual.Snapshot!.Project(topSurfacePoint, Vector2.Zero, new Vector2(1920, 1080));
        Assert.True(proj.WithinDepth && proj.OnScreen && proj.Pixel is not null);
        var nonCentrePixel = proj.Pixel!.Value;
        // Confirm it is genuinely off-centre.
        Assert.True(Vector2.Distance(nonCentrePixel, new Vector2(960, 540)) > 100f);

        // Step pick (SnapToFace = true -> outside cell (22, 1, -12) right on top of the floor).
        var target = rig.StepPick(nonCentrePixel, 1920, 1080, uiScale: 1f, snapToFace: true);
        Assert.NotNull(target);
        Assert.True(target!.IsAvailable);
        Assert.True(target.DrawsOwnMarker);
        Assert.Equal(new CellPos(22, 1, -12), target.Cell);
        Assert.Equal(PlanTargetKind.OutsideFace, rig.Feature.CurrentPlanTarget.Kind);
        Assert.Equal(targetCell, rig.Feature.CurrentPlanTarget.SolidCell);
        Assert.Equal(new CellPos(22, 1, -12), rig.Feature.CurrentPlanTarget.OutsideCell);

        // Arm a real ShaperPanel shape placement tool (sphere r=1 sandstone) so click 1 previews and click 2 places!
        using var panel = new ShaperPanel(rig.Session, new FakePreviewBackend());
        var draft = new PanelDraft("sphere", false, 11, new Dictionary<string, string>
        {
            ["radius"] = "1",
            ["material"] = Sandstone.ToString(),
        });
        Assert.True(panel.ArmTool(draft, "Sphere"));
        rig.ArmedTool = panel.ArmedTool;

        // First left-click at non-centre pixel -> stages preview at (22, 1, -12).
        rig.Feature.ProcessPointer(nonCentrePixel, leftDown: true, rightDown: false, middleDown: false, KeyMods.None, 1920, 1080, 1f);
        rig.Feature.ProcessPointer(nonCentrePixel, leftDown: false, rightDown: false, middleDown: false, KeyMods.None, 1920, 1080, 1f);
        panel.Tick();
        Assert.True(panel.HasPreview);
        Assert.Contains(rig.Session.Sent, r => r.Op == "sphere" && r.Flags.HasFlag(RequestFlags.Preview) && r.Args.Get("at") == "22,1,-12");
        Assert.Empty(rig.World.Written); // preview did not mutate world yet

        // Second left-click at same non-centre cell -> applies the staged preview!
        rig.Feature.ProcessPointer(nonCentrePixel, leftDown: true, rightDown: false, middleDown: false, KeyMods.None, 1920, 1080, 1f);
        rig.Feature.ProcessPointer(nonCentrePixel, leftDown: false, rightDown: false, middleDown: false, KeyMods.None, 1920, 1080, 1f);
        panel.Tick();

        Assert.True(rig.World.Cells.TryGetValue(new CellPos(22, 1, -12), out var placed) && placed.Material == Sandstone);
        // Player's crosshair area (0, 1, +20) stayed completely untouched!
        Assert.False(rig.World.Written.ContainsKey(new CellPos(0, 1, 20)));
        // Player avatar position and play camera never moved!
        Assert.Equal(playerPos, rig.Locator.Positions[Player.Value]);
        Assert.Equal(playCamPos, rig.Env.State.PlayCamera.Position);
        Assert.Equal(playCamRot, rig.Env.State.PlayCamera.Rotation);
    }

    // ---- 2. Differing UI scales ----

    [Theory]
    [InlineData(0.75f)]
    [InlineData(1.0f)]
    [InlineData(1.5f)]
    [InlineData(2.0f)]
    public void Cursor_pick_is_invariant_across_UI_scales(float uiScale)
    {
        using var rig = new PlanTestRig(admin: true);
        rig.FillFloor(-10, 20, -10, 20, y: 0, mat: Dirt);
        Assert.True(rig.Feature.Enter());

        var pose = CameraPose.LookAt(new WorldPosition(2, 20, -6), new WorldPosition(2, 0.5, 2), Vector3.UnitY);
        rig.Camera.SetVisualFromPose(pose, 60f, 16f / 9f, 0.1f, 500f, frame: 5, sessionGen: 1);

        var expectedCell = new CellPos(10, 0, 6);
        var pt = new WorldPosition(expectedCell.X * 0.5 + 0.25, 0.5, expectedCell.Z * 0.5 + 0.25);
        var pixel = rig.Camera.Visual.Snapshot!.Project(pt, Vector2.Zero, new Vector2(1920, 1080)).Pixel!.Value;

        var target = rig.StepPick(pixel, 1920, 1080, uiScale: uiScale, snapToFace: false);
        Assert.NotNull(target);
        Assert.Equal(expectedCell, target!.Cell);
        Assert.Equal(PlanTargetKind.Surface, rig.Feature.CurrentPlanTarget.Kind);
    }

    // ---- 3. Zoom levels, wheel routing & multi-segment rays (> 250 m) ----

    [Fact]
    public void Wheel_zooms_overhead_camera_and_high_altitude_pick_steps_multi_segment_rays_below_256m()
    {
        using var rig = new PlanTestRig(admin: true);
        rig.PlanSettings.MaxDistance = 300;
        rig.FillFloor(-10, 10, -10, 10, y: 0, mat: Dirt);
        Assert.True(rig.Feature.Enter());

        double initialDist = rig.Rig.Distance;
        // Plain wheel zooms in/out.
        Assert.True(rig.Feature.OnKeyInput(new KeyPress(0x100, 0, KeyMods.None, true, false, false, true)));
        Assert.True(rig.Rig.Distance < initialDist);
        double zoomedIn = rig.Rig.Distance;
        Assert.True(rig.Feature.OnKeyInput(new KeyPress(0x101, 0, KeyMods.None, true, false, false, true)));
        Assert.True(rig.Rig.Distance > zoomedIn);

        // Shift+Wheel and Q+Wheel route to Shaper tools instead of camera zoom!
        double beforeMod = rig.Rig.Distance;
        Assert.True(rig.Feature.OnKeyInput(new KeyPress(0x100, 0, KeyMods.Shift, true, false, false, true)));
        Assert.Equal(beforeMod, rig.Rig.Distance);
        Assert.Single(rig.ToolWheelsHandled);
        Assert.Equal(KeyMods.Shift, rig.ToolWheelsHandled[0].Mods);

        // Hold Q (#20 height) + wheel -> routes vertical lift, does NOT zoom camera!
        Assert.True(rig.Feature.OnKeyInput(new KeyPress(ShaperInput.Q, 0, KeyMods.None, true, false, false, true)));
        Assert.True(rig.Feature.OnKeyInput(new KeyPress(0x100, 0, KeyMods.None, true, false, false, true)));
        Assert.Equal(beforeMod, rig.Rig.Distance);
        Assert.Equal(2, rig.ToolWheelsHandled.Count);
        Assert.True(rig.ToolWheelsHandled[1].Vertical);
        rig.Feature.OnKeyInput(new KeyPress(ShaperInput.Q, 0, KeyMods.None, false, false, false, true));

        // High-altitude zoom (280 m up): requires 2 voxel ray segments, each strictly <= 250 m!
        var highPose = CameraPose.LookAt(new WorldPosition(0, 280.0, -30.0), new WorldPosition(0, 0.5, 0), Vector3.UnitY);
        rig.Camera.SetVisualFromPose(highPose, 55f, 16f / 9f, 0.2f, 600f, frame: 20, sessionGen: 1);

        var cell = new CellPos(4, 0, -2);
        var pt = new WorldPosition(cell.X * 0.5 + 0.25, 0.5, cell.Z * 0.5 + 0.25);
        var pixel = rig.Camera.Visual.Snapshot!.Project(pt, Vector2.Zero, new Vector2(1920, 1080)).Pixel!.Value;

        rig.World.Rays.Clear();
        var target = rig.StepPick(pixel, 1920, 1080, snapToFace: false);
        Assert.NotNull(target);
        Assert.Equal(cell, target!.Cell);
        Assert.True(rig.World.Rays.Count >= 2, "Expected at least 2 segments for a 280 m overhead ray.");
        foreach (var (from, to) in rig.World.Rays)
        {
            double len = Math.Sqrt(Math.Pow(to.X - from.X, 2) + Math.Pow(to.Y - from.Y, 2) + Math.Pow(to.Z - from.Z, 2));
            Assert.True(len <= PlanPickKeys.MaxSegmentMetres + 1e-6, $"Segment length {len} exceeded 250 m safety cap.");
        }
    }

    // ---- 4. Shifted viewport & letterbox/pillarbox bars ----

    [Fact]
    public void Shifted_and_letterboxed_viewport_picks_exact_cell_and_never_clamps_bar_clicks()
    {
        var shifted = new PlanViewport(new Vector2(120, 140), new Vector2(1600, 800));
        using var rig = new PlanTestRig(admin: true, viewportOverride: (_, _) => shifted);
        rig.FillFloor(-10, 20, -10, 20, y: 0, mat: Dirt);
        Assert.True(rig.Feature.Enter());

        var pose = CameraPose.LookAt(new WorldPosition(0, 22, -10), new WorldPosition(0, 0.5, 0), Vector3.UnitY);
        rig.Camera.SetVisualFromPose(pose, 60f, aspect: 2.0f, near: 0.1f, far: 500f, frame: 7, sessionGen: 1);

        var cell = new CellPos(-6, 0, 4);
        var pt = new WorldPosition(cell.X * 0.5 + 0.25, 0.5, cell.Z * 0.5 + 0.25);
        var insidePixel = rig.Camera.Visual.Snapshot!.Project(pt, shifted.Origin, shifted.Size).Pixel!.Value;

        var hit = rig.StepPick(insidePixel, 1920, 1080, snapToFace: false);
        Assert.NotNull(hit);
        Assert.Equal(cell, hit!.Cell);

        // Letterbox bar pixel (above top edge y = 100 < 140) -> Unavailable, NEVER clamped!
        var topBar = rig.StepPick(new Vector2(500, 100), 1920, 1080, snapToFace: false);
        Assert.NotNull(topBar);
        Assert.False(topBar!.IsAvailable);
        Assert.Equal(PlanBlockReason.OutsideViewport, rig.Feature.CurrentPlanTarget.Block);

        // Right exclusive edge x = 120 + 1600 = 1720 -> Unavailable (half-open [origin, origin+size)).
        var rightEdge = rig.StepPick(new Vector2(1720, 400), 1920, 1080, snapToFace: false);
        Assert.False(rightEdge!.IsAvailable);

        // Clicking inside a bar never sends pos1.
        rig.Session.Sent.Clear();
        rig.Feature.ProcessPointer(new Vector2(50, 500), leftDown: true, rightDown: false, middleDown: false, KeyMods.None, 1920, 1080, 1f);
        rig.Feature.ProcessPointer(new Vector2(50, 500), leftDown: false, rightDown: false, middleDown: false, KeyMods.None, 1920, 1080, 1f);
        Assert.DoesNotContain(rig.Session.Sent, r => r.Op == "pos1");

        // Pillarbox fitted helper check (1920x1080 surface displaying 4:3 picture -> left/right bars of 240 px).
        var pillar = PlanViewport.Fitted(1920, 1080, 4f / 3f);
        Assert.InRange(pillar.Origin.X, 239.9f, 240.1f);
        Assert.InRange(pillar.Size.X, 1439.9f, 1440.1f);
    }

    // ---- 5. Optional edge pan & blocked edges ----

    [Fact]
    public void Optional_edge_pan_defaults_off_and_respects_blocked_edges_UI_rects_and_bars()
    {
        var vp = new PlanViewport(new Vector2(0, 140), new Vector2(1920, 800));
        var uiPanelOnRight = new PlanRect(1620, 200, 300, 600);
        var topExitBar = new PlanRect(660, 140, 600, 40);

        // Disabled by default -> (0, 0).
        Assert.Equal((0, 0), PlanEdgePan.Sample(false, new Vector2(5, 500), vp, 1f, 28));

        // Enabled on unobstructed left edge -> pans left (rightAxis < 0).
        var (fLeft, rLeft) = PlanEdgePan.Sample(true, new Vector2(5, 500), vp, 1f, 28, [uiPanelOnRight, topExitBar]);
        Assert.Equal(0, fLeft);
        Assert.True(rLeft < -0.5);

        // Right edge blocked by docked UI panel -> (0, 0)!
        Assert.Equal((0, 0), PlanEdgePan.Sample(true, new Vector2(1915, 500), vp, 1f, 28, [uiPanelOnRight, topExitBar]));

        // Top edge blocked under top Exit bar -> (0, 0)!
        Assert.Equal((0, 0), PlanEdgePan.Sample(true, new Vector2(960, 145), vp, 1f, 28, [uiPanelOnRight, topExitBar]));

        // Cursor in letterbox bar (y = 20 < 140) -> (0, 0)!
        Assert.Equal((0, 0), PlanEdgePan.Sample(true, new Vector2(960, 20), vp, 1f, 28, [uiPanelOnRight, topExitBar]));

        // Live feature test: edge pan starts off, moves focus only when toggled on and unobstructed.
        using var rig = new PlanTestRig(admin: true);
        Assert.False(rig.PlanSettings.EdgePanEnabled);
        Assert.True(rig.Feature.Enter());
        var startFocus = rig.Rig.Focus;
        rig.Feature.ProcessPointer(new Vector2(4, 540), false, false, false, KeyMods.None, 1920, 1080, 1f);
        rig.Advance(100);
        Assert.Equal(startFocus, rig.Rig.Focus); // still off

        rig.Feature.ToggleEdgePan();
        Assert.True(rig.Feature.EdgePanEnabled);
        rig.Advance(100);
        Assert.NotEqual(startFocus, rig.Rig.Focus); // panned cleanly
    }

    // ---- 6. Stale-frame rejection ----

    [Fact]
    public void A_stale_frame_is_skipped_and_a_reply_from_before_a_camera_move_never_takes_a_click()
    {
        using var rig = new PlanTestRig(admin: true);
        rig.FillFloor(-20, 20, -20, 20, y: 0, mat: Dirt);
        Assert.True(rig.Feature.Enter());

        var poseA = CameraPose.LookAt(new WorldPosition(0, 20, -8), new WorldPosition(0, 0.5, 0), Vector3.UnitY);
        var snapA1 = new CameraVisualSnapshot(poseA, 60f, 16f / 9f, 0.1f, 500f, Frame: 100, TargetSampleStep: 100, SessionGeneration: 1, TimeSpan.Zero);
        var snapA2 = snapA1 with { Frame = 101 };

        // Case A: frame advances BETWEEN the before-sample and after-sample GetVisual() reads -> discarded immediately!
        int readCount = 0;
        rig.Camera.VisualProvider = () =>
        {
            var s = (++readCount == 1) ? snapA1 : snapA2;
            return new CameraVisualResult(true, null, CameraReason.None, s);
        };
        rig.Session.Sent.Clear();
        rig.Feature.ProcessPointer(new Vector2(960, 540), false, false, false, KeyMods.None, 1920, 1080, 1f);
        var midChange = rig.Feature.Read(new ShaperTargetFrame(Grid, rig.Env.State.PlayCamera, 8, false, true, 1920, 1080));
        rig.Feature.Tick();
        Assert.False(midChange!.IsAvailable);
        Assert.Equal(PlanBlockReason.StaleFrame, rig.Feature.CurrentPlanTarget.Block);
        Assert.Empty(rig.Session.Sent);
        Assert.True(rig.Feature.StaleFrameDiscards >= 1);

        // Case B: a delayed reply from poseA arrives AFTER the camera moved to poseB: the marker trails there, a click doesn't.
        rig.Camera.VisualProvider = null;
        rig.Camera.Visual = new CameraVisualResult(true, null, CameraReason.None, snapA1);
        rig.Session.DeferReplies = true;
        var pixel = new Vector2(960, 540);
        rig.Feature.ProcessPointer(pixel, false, false, false, KeyMods.None, 1920, 1080, 1f);
        var frame = new ShaperTargetFrame(Grid, rig.Env.State.PlayCamera, 8, false, true, 1920, 1080);
        _ = rig.Feature.Read(frame);
        rig.Feature.Tick(); // dispatches plan.pick #1 (deferred)

        // Move camera to poseB before reply #1 returns!
        var poseB = CameraPose.LookAt(new WorldPosition(12, 20, -8), new WorldPosition(12, 0.5, 0), Vector3.UnitY);
        rig.Camera.SetVisualFromPose(poseB, 60f, 16f / 9f, 0.1f, 500f, frame: 105, sessionGen: 1);
        rig.Session.FlushDeferred(); // reply #1 arrives for poseA while visual is now poseB!
        var trailing = rig.Feature.CurrentPlanTarget;
        Assert.True(trailing.HasWorldTarget);
        rig.Session.LastTarget = rig.Feature.Read(frame);
        rig.Session.Sent.Clear();
        rig.Feature.ProcessPointer(pixel, leftDown: true, false, false, KeyMods.None, 1920, 1080, 1f);
        rig.Feature.ProcessPointer(pixel, leftDown: false, false, false, KeyMods.None, 1920, 1080, 1f);
        Assert.DoesNotContain(rig.Session.Sent, r => r.Op == "pos1");

        // Now resolve poseB cleanly: the click lands there. An out-of-order stale reply must NOT overwrite or clear poseB!
        rig.Session.DeferReplies = false;
        rig.StepPick(pixel, 1920, 1080);
        rig.StepPick(pixel, 1920, 1080);
        var resolvedB = rig.StepPick(pixel, 1920, 1080);
        var corner = Assert.Single(rig.Session.Sent, r => r.Op == "pos1");
        Assert.Equal(resolvedB!.Cell, corner.Args.GetCell("pos"));
        Assert.NotEqual(trailing.Cell, resolvedB.Cell);
        Assert.True(resolvedB!.IsAvailable);
        var cellB = resolvedB.Cell;
        // Inject a stale/unmatched older result id directly via session event
        rig.Session.Send("plan.pick", new ShaperArgs().Set("ray", "0,20,-8,0,-1,0")); // different request id
        Assert.Equal(cellB, rig.Feature.CurrentPlanTarget.Cell);
    }

    // ---- 7. Screen changes, chat, menus & focus transitions + UI/button leak prevention ----

    [Fact]
    public void Menus_chat_and_panel_transitions_suspend_and_block_stale_held_buttons()
    {
        using var rig = new PlanTestRig(admin: true);
        rig.FillFloor(-10, 10, -10, 10, y: 0, mat: Dirt);
        Assert.True(rig.Feature.Enter());

        var pose = CameraPose.LookAt(new WorldPosition(0, 20, -8), new WorldPosition(0, 0.5, 0), Vector3.UnitY);
        rig.Camera.SetVisualFromPose(pose, 60f, 16f / 9f, 0.1f, 500f, frame: 10, sessionGen: 1);
        Assert.True(rig.StepPick(new Vector2(960, 540))!.IsAvailable);

        // Hold W to pan, then open Chat -> must suspend, release camera, clear held W!
        Assert.True(rig.Feature.OnKeyInput(new KeyPress(0x57, 0, KeyMods.None, true, false, false, true)));
        rig.Env.State = rig.Env.State with { Screen = ScreenKind.Chat };
        rig.Advance(50);
        Assert.True(rig.Feature.Suspended);
        Assert.False(rig.Feature.HasCameraLease);
        Assert.Null(rig.Hints.Top);

        // Return from Chat while Left Mouse Button is STILL HELD -> must re-acquire camera, NOT pan from old W, and NOT click!
        var focusAfterSuspend = rig.Rig.Focus;
        rig.Session.Sent.Clear();
        rig.Env.State = rig.Env.State with { Screen = ScreenKind.InGame };
        rig.Advance(50);
        Assert.False(rig.Feature.Suspended);
        Assert.True(rig.Feature.HasCameraLease);
        Assert.Equal(focusAfterSuspend, rig.Rig.Focus); // stale held W was cleared!

        rig.Camera.SetVisualFromPose(pose, 60f, 16f / 9f, 0.1f, 500f, frame: 12, sessionGen: 1);
        // Keep LMB continuously held (leftDown: true) across resume while sampling cursor target -> NEVER fires pos1!
        rig.Feature.ProcessPointer(new Vector2(960, 540), leftDown: true, rightDown: false, middleDown: false, KeyMods.None, 1920, 1080, 1f);
        var resumeFrame = new ShaperTargetFrame(Grid, rig.Env.State.PlayCamera, 8, false, true, 1920, 1080);
        _ = rig.Feature.Read(resumeFrame);
        rig.Feature.Tick();
        Assert.True(rig.Feature.Read(resumeFrame)!.IsAvailable);
        rig.Session.Sent.Clear();

        // Still holding stale LMB across resume -> blocked until release!
        rig.Feature.ProcessPointer(new Vector2(960, 540), leftDown: true, rightDown: false, middleDown: false, KeyMods.None, 1920, 1080, 1f);
        Assert.DoesNotContain(rig.Session.Sent, r => r.Op == "pos1");

        // Release LMB, then fresh press -> NOW sets pos1!
        rig.Feature.ProcessPointer(new Vector2(960, 540), leftDown: false, rightDown: false, middleDown: false, KeyMods.None, 1920, 1080, 1f);
        rig.Feature.ProcessPointer(new Vector2(960, 540), leftDown: true, rightDown: false, middleDown: false, KeyMods.None, 1920, 1080, 1f);
        rig.Feature.ProcessPointer(new Vector2(960, 540), leftDown: false, rightDown: false, middleDown: false, KeyMods.None, 1920, 1080, 1f);
        Assert.Contains(rig.Session.Sent, r => r.Op == "pos1");

        // Open PauseMenu, Kiln Menu, Popup, TextInput -> all suspend cleanly.
        foreach (var blocker in new[]
        {
            rig.Env.State with { Screen = ScreenKind.PauseMenu },
            rig.Env.State with { KilnMenuOpen = true },
            rig.Env.State with { PopupOpen = true },
            rig.Env.State with { TextInputActive = true },
        })
        {
            rig.Env.State = blocker;
            rig.Advance(50);
            Assert.True(rig.Feature.Suspended);
            Assert.False(rig.Feature.HasCameraLease);
            rig.Env.State = rig.Env.State with { Screen = ScreenKind.InGame, KilnMenuOpen = false, PopupOpen = false, TextInputActive = false };
            rig.Advance(50);
            Assert.False(rig.Feature.Suspended);
        }

        // Top-bar Exit click never leaks a pos1 edit into the world!
        var draw = new RecordingDrawSink();
        rig.Feature.RenderFrame(draw, 1920, 1080, 1f, playHudShown: true);
        Assert.True(rig.Feature.LastTopBar.ExitButton.IsValid);
        var exitCenter = new Vector2(
            rig.Feature.LastTopBar.ExitButton.X + rig.Feature.LastTopBar.ExitButton.Width * 0.5f,
            rig.Feature.LastTopBar.ExitButton.Y + rig.Feature.LastTopBar.ExitButton.Height * 0.5f);
        rig.Session.Sent.Clear();
        rig.Feature.ProcessPointer(exitCenter, leftDown: false, rightDown: false, middleDown: false, KeyMods.None, 1920, 1080, 1f);
        rig.Feature.ProcessPointer(exitCenter, leftDown: true, rightDown: false, middleDown: false, KeyMods.None, 1920, 1080, 1f);
        Assert.False(rig.Feature.Enabled);
        Assert.False(rig.Feature.HasCameraLease);
        Assert.DoesNotContain(rig.Session.Sent, r => r.Op == "pos1");
    }

    // ---- 8. Two camera owners (never reset a newer owner's camera) ----

    [Fact]
    public void Two_camera_owners_superseding_never_resets_newer_owners_camera_and_busy_fails_cleanly()
    {
        using var rig = new PlanTestRig(admin: true);
        Assert.True(rig.Feature.Enter());
        ulong planLease = rig.Camera.ActiveLease!.Value.Value;

        // Higher-priority Owner B supersedes Plan View!
        rig.Camera.Calls.Clear();
        var foreignLease = rig.Camera.TakeOverByOtherOwner();

        Assert.False(rig.Feature.Enabled);
        Assert.False(rig.Feature.HasCameraLease);
        Assert.Equal(foreignLease, rig.Camera.ActiveLease);
        // CRITICAL: Plan View made ZERO calls to End or SetLocal after being superseded!
        Assert.Empty(rig.Camera.Calls);
        Assert.Contains(rig.Toasts, t => t.Contains("another camera", StringComparison.OrdinalIgnoreCase));

        // Attempting to re-enter while Owner B still holds the camera -> Busy refusal, Owner B untouched!
        Assert.True(rig.Feature.Enter()); // SetLocal returns Busy synchronously -> callback exits immediately
        Assert.False(rig.Feature.Enabled);
        Assert.Equal(foreignLease, rig.Camera.ActiveLease);
        Assert.DoesNotContain(rig.Camera.Calls, c => c.Call == "End");

        // Teardown / Dispose after ownership loss STILL makes ZERO End calls on Owner B's lease!
        rig.Camera.Calls.Clear();
        rig.Feature.Dispose();
        Assert.Empty(rig.Camera.Calls);
        Assert.Equal(foreignLease, rig.Camera.ActiveLease);
    }

    [Fact]
    public void MayHaveApplied_and_WorldStopped_and_mode_exit_and_disconnect_and_unload_release_cleanly()
    {
        // A: MayHaveApplied refusal still ends our own ambiguous lease!
        using (var rig = new PlanTestRig(admin: true))
        {
            var ambiguous = new CameraLease(77, CameraEndpoint.Local, EntityId.None, 1);
            rig.Camera.OnSetLocal = _ => new CameraResult(false, "no confirming frame", CameraReason.NoCameraFrame,
                ambiguous, 1, CameraCommitScope.None, MayHaveApplied: true);
            rig.Feature.Enter();
            Assert.False(rig.Feature.Enabled);
            Assert.Contains(rig.Camera.Calls, c => c.Call == "End" && c.Lease == 77);
        }

        // B: WorldStopped clears state WITHOUT calling Camera.End (safe on destroying thread).
        using (var rig = new PlanTestRig(admin: true))
        {
            Assert.True(rig.Feature.Enter());
            rig.Camera.Calls.Clear();
            rig.Camera.EmitWorldStopped();
            Assert.False(rig.Feature.Enabled);
            Assert.False(rig.Feature.HasCameraLease);
            Assert.Empty(rig.Camera.Calls);
        }

        // C: Mode exit (T), disconnect, and Dispose each release our own lease cleanly.
        using (var rig = new PlanTestRig(admin: true))
        {
            Assert.True(rig.Feature.Enter());
            ulong lease1 = rig.Camera.ActiveLease!.Value.Value;
            rig.ModeOn = false;
            rig.Advance(20);
            Assert.False(rig.Feature.Enabled);
            Assert.Contains(rig.Camera.Calls, c => c.Call == "End" && c.Lease == lease1);

            rig.ModeOn = true;
            Assert.True(rig.Feature.Enter());
            ulong lease2 = rig.Camera.ActiveLease!.Value.Value;
            rig.Session.Connected = false;
            rig.Advance(20);
            Assert.False(rig.Feature.Enabled);
            Assert.Contains(rig.Camera.Calls, c => c.Call == "End" && c.Lease == lease2);

            rig.Session.Connected = true;
            Assert.True(rig.Feature.Enter());
            ulong lease3 = rig.Camera.ActiveLease!.Value.Value;
            rig.Feature.Dispose();
            Assert.Contains(rig.Camera.Calls, c => c.Call == "End" && c.Lease == lease3);
        }
    }

    // ---- 9. Distinct rendering for Surface, OutsideFace, Air, OutOfReach, Protected and Unavailable ----

    [Fact]
    public void Renderer_draws_distinct_markers_for_surface_outside_face_air_and_blocked_reasons()
    {
        using var rig = new PlanTestRig(admin: false);
        rig.ServerSettings.Builder.BrushReachMetres = 20;
        rig.FillFloor(-60, 60, -60, 60, y: 0, mat: Dirt);
        rig.Guard.Protected.Add((new CellBox(8, 0, 0, 1, 1, 1), new GuardedObject(new EntityId(99), "Flame Altar", new WorldPosition(4.25, 0.25, 0.25))));
        Assert.True(rig.Feature.Enter());

        var pose = CameraPose.LookAt(new WorldPosition(0, 22, -10), new WorldPosition(0, 0.5, 0), Vector3.UnitY);
        rig.Camera.SetVisualFromPose(pose, 60f, 16f / 9f, 0.1f, 500f, frame: 30, sessionGen: 1);

        Vector2 ProjectCellTop(CellPos c) =>
            rig.Camera.Visual.Snapshot!.Project(new WorldPosition(c.X * 0.5 + 0.25, 0.5, c.Z * 0.5 + 0.25), Vector2.Zero, new Vector2(1920, 1080)).Pixel!.Value;

        // 1) Surface target (SnapToFace = false) -> amber SurfaceColor + fill + "Surface" label.
        var pxSurface = ProjectCellTop(new CellPos(2, 0, 2));
        Assert.True(rig.StepPick(pxSurface, snapToFace: false)!.IsAvailable);
        Assert.Equal(PlanTargetKind.Surface, rig.Feature.CurrentPlanTarget.Kind);
        var drawSurface = new RecordingDrawSink();
        rig.Feature.RenderFrame(drawSurface, 1920, 1080, 1f, true);
        Assert.Contains(drawSurface.Lines, l => l.Color == PlanViewRenderer.SurfaceColor);
        Assert.Contains(drawSurface.Polygons, p => p.Color == PlanViewRenderer.SurfaceFill);
        Assert.Contains(drawSurface.Texts, t => t.Text == PlanViewText.CursorSurface());

        // 2) OutsideFace target (SnapToFace = true) -> cyan OutsideFaceColor + anchor face + "Face" label.
        Assert.True(rig.StepPick(pxSurface, snapToFace: true)!.IsAvailable);
        Assert.Equal(PlanTargetKind.OutsideFace, rig.Feature.CurrentPlanTarget.Kind);
        var drawFace = new RecordingDrawSink();
        rig.Feature.RenderFrame(drawFace, 1920, 1080, 1f, true);
        Assert.Contains(drawFace.Lines, l => l.Color == PlanViewRenderer.OutsideFaceColor);
        Assert.Contains(drawFace.Polygons, p => p.Color == PlanViewRenderer.OutsideAnchorColor);
        Assert.Contains(drawFace.Texts, t => t.Text == PlanViewText.CursorOutsideFace());

        // 3) Protected target (Flame Altar at (8,0,0)) -> BlockedColor + exact reason!
        var pxProtected = ProjectCellTop(new CellPos(8, 0, 0));
        rig.StepPick(pxProtected, snapToFace: false);
        Assert.Equal(PlanBlockReason.Protected, rig.Feature.CurrentPlanTarget.Block);
        Assert.Contains("Flame Altar", rig.Feature.CurrentPlanTarget.Reason ?? "");
        // brush-stutter: a pick is asked every time the pointer or camera moves, so it never measures bodies.
        Assert.True(rig.Guard.LightCalls > 0);
        Assert.Equal(rig.Guard.ProtectedCalls, rig.Guard.LightCalls);
        var drawProtected = new RecordingDrawSink();
        rig.Feature.RenderFrame(drawProtected, 1920, 1080, 1f, true);
        Assert.Contains(drawProtected.Lines, l => l.Color == PlanViewRenderer.BlockedColor);
        Assert.Contains(drawProtected.Texts, t => t.Text.Contains("Flame Altar"));

        // 4) Out of permitted reach (camera pans 40 m away, builder reach is 20 m -> OutOfReach!).
        var farPose = CameraPose.LookAt(new WorldPosition(40, 22, -10), new WorldPosition(40, 0.5, 0), Vector3.UnitY);
        rig.Camera.SetVisualFromPose(farPose, 60f, 16f / 9f, 0.1f, 500f, frame: 31, sessionGen: 1);
        var pxFar = rig.Camera.Visual.Snapshot!.Project(new WorldPosition(40.25, 0.5, 0.25), Vector2.Zero, new Vector2(1920, 1080)).Pixel!.Value;
        rig.StepPick(pxFar, snapToFace: false);
        Assert.Equal(PlanBlockReason.OutOfReach, rig.Feature.CurrentPlanTarget.Block);
        Assert.Contains("20", rig.Feature.CurrentPlanTarget.Reason ?? "");

        // 5) Air target within reach (clear sky above empty world near player).
        rig.World.Cells.Clear();
        rig.Camera.SetVisualFromPose(pose, 60f, 16f / 9f, 0.1f, 500f, frame: 31, sessionGen: 1);
        rig.StepPick(new Vector2(960, 540), snapToFace: false);
        Assert.Equal(PlanTargetKind.Air, rig.Feature.CurrentPlanTarget.Kind);
        Assert.Equal(PlanBlockReason.None, rig.Feature.CurrentPlanTarget.Block);
        var drawAir = new RecordingDrawSink();
        rig.Feature.RenderFrame(drawAir, 1920, 1080, 1f, true);
        Assert.Contains(drawAir.Lines, l => l.Color == PlanViewRenderer.AirColor);
        Assert.Contains(drawAir.Texts, t => t.Text.Contains("Air"));

        // 6) Unloaded terrain -> NEVER loads chunks and NEVER reports Air!
        rig.World.RaysKnown = false;
        rig.World.Loads.Clear();
        rig.Camera.SetVisualFromPose(farPose, 60f, 16f / 9f, 0.1f, 500f, frame: 32, sessionGen: 1);
        rig.StepPick(new Vector2(960, 540), snapToFace: false);
        Assert.Equal(PlanTargetKind.Unavailable, rig.Feature.CurrentPlanTarget.Kind);
        Assert.Equal(PlanBlockReason.TerrainUnloaded, rig.Feature.CurrentPlanTarget.Block);
        Assert.Empty(rig.World.Loads);
    }

    // The pointer names what an edit there would be refused for: zones too, and nothing farther away than the refusal names.
    [Fact]
    public void The_pointer_knows_zones_and_names_nothing_far_away()
    {
        using var rig = new PlanTestRig(admin: false);
        rig.ServerSettings.Builder.BrushReachMetres = rig.ServerSettings.Limited.BrushReachMetres = 0;
        rig.FillFloor(-20, 420, -20, 20, y: 0, mat: Dirt);
        rig.Guard.Zones.Add(("The zone \"Spawn\"", new CellBox(8, 0, 0, 1, 1, 1)));
        rig.Guard.Zones.Add(("The zone \"Vault\"", new CellBox(400, 0, 0, 1, 1, 1)));
        Assert.True(rig.Feature.Enter());

        string? At(int x, ulong frame)
        {
            var top = new WorldPosition(x * 0.5 + 0.25, 0.5, 0.25);
            rig.Camera.SetVisualFromPose(CameraPose.LookAt(new WorldPosition(top.X, 22, -10), top, Vector3.UnitY), 60f, 16f / 9f, 0.1f, 500f, frame: frame, sessionGen: 1);
            rig.StepPick(rig.Camera.Visual.Snapshot!.Project(top, Vector2.Zero, new Vector2(1920, 1080)).Pixel!.Value, snapToFace: false);
            Assert.Equal(PlanBlockReason.Protected, rig.Feature.CurrentPlanTarget.Block);
            return rig.Feature.CurrentPlanTarget.Reason;
        }

        Assert.Contains("Spawn", At(8, 60));
        Assert.Equal("Something protected is in that area.", At(400, 61));
    }

    // ---- 10. Server authority & rejected edits (reach, protection, own-bases-only) ----

    [Fact]
    public void Camera_move_cannot_grant_reach_or_bypass_protection_or_base_rules()
    {
        using var rig = new PlanTestRig(admin: false, ownBasesOnly: true);
        rig.ServerSettings.Limited.BrushReachMetres = 16;
        rig.FillFloor(-100, 100, -100, 100, y: 0, mat: Dirt);
        // Player's own base covers x = -10..10, z = -10..10 only.
        rig.Guard.Bases.Add(new TouchedBase("Builder's Base", new CellBox(-10, -10, -10, 21, 30, 21), MayBuild: true, ""));
        rig.Guard.Protected.Add((new CellBox(2, 0, 2, 1, 1, 1), new GuardedObject(new EntityId(77), "Flame Altar", new WorldPosition(1.25, 0.25, 1.25))));
        Assert.True(rig.Feature.Enter());

        // Arm Paint brush (sandstone).
        var brush = new BrushDabTool(rig.Session, new PanelDraft("brush", false, 9, new Dictionary<string, string>
        {
            ["kind"] = "paint",
            ["radius"] = "1",
            ["material"] = Sandstone.ToString(),
        }));
        rig.ArmedTool = brush;

        // 1) Pan overhead camera 40 m east (past 16 m reach AND outside own base!) and click -> server MUST refuse!
        var farPose = CameraPose.LookAt(new WorldPosition(40, 22, -6), new WorldPosition(40, 0.5, 0), Vector3.UnitY);
        rig.Camera.SetVisualFromPose(farPose, 60f, 16f / 9f, 0.1f, 500f, frame: 50, sessionGen: 1);
        var pxFar = rig.Camera.Visual.Snapshot!.Project(new WorldPosition(40.25, 0.5, 0.25), Vector2.Zero, new Vector2(1920, 1080)).Pixel!.Value;
        rig.StepPick(pxFar, snapToFace: false);
        Assert.Equal(PlanBlockReason.OutOfReach, rig.Feature.CurrentPlanTarget.Block);

        rig.Session.Refusals.Clear();
        rig.Feature.ProcessPointer(pxFar, leftDown: true, rightDown: false, middleDown: false, KeyMods.None, 1920, 1080, 1f);
        rig.Feature.ProcessPointer(pxFar, leftDown: false, rightDown: false, middleDown: false, KeyMods.None, 1920, 1080, 1f);
        Assert.Contains(rig.Session.Refusals, r => r.Op == "brush");
        Assert.Empty(rig.World.Written);

        // 2) Hover inside own base over protected Flame Altar at (2, 0, 2) -> server MUST refuse!
        var basePose = CameraPose.LookAt(new WorldPosition(0, 20, -6), new WorldPosition(0, 0.5, 0), Vector3.UnitY);
        rig.Camera.SetVisualFromPose(basePose, 60f, 16f / 9f, 0.1f, 500f, frame: 51, sessionGen: 1);
        var pxAltar = rig.Camera.Visual.Snapshot!.Project(new WorldPosition(1.25, 0.5, 1.25), Vector2.Zero, new Vector2(1920, 1080)).Pixel!.Value;
        rig.StepPick(pxAltar, snapToFace: false);
        Assert.Equal(PlanBlockReason.Protected, rig.Feature.CurrentPlanTarget.Block);

        rig.Session.Refusals.Clear();
        rig.Feature.ProcessPointer(pxAltar, leftDown: true, rightDown: false, middleDown: false, KeyMods.None, 1920, 1080, 1f);
        rig.Feature.ProcessPointer(pxAltar, leftDown: false, rightDown: false, middleDown: false, KeyMods.None, 1920, 1080, 1f);
        Assert.Contains(rig.Session.Refusals, r => r.Op == "brush" && r.Code == RefusalCode.Protected);
        Assert.Empty(rig.World.Written);

        // 3) Click an allowed cell inside own base AND within 16 m reach (-4, 0, -4) -> SUCCEEDS even though overhead camera is 21 m above!
        var pxAllowed = rig.Camera.Visual.Snapshot!.Project(new WorldPosition(-1.75, 0.5, -1.75), Vector2.Zero, new Vector2(1920, 1080)).Pixel!.Value;
        rig.StepPick(pxAllowed, snapToFace: false);
        Assert.Equal(PlanBlockReason.None, rig.Feature.CurrentPlanTarget.Block);
        rig.Feature.ProcessPointer(pxAllowed, leftDown: true, rightDown: false, middleDown: false, KeyMods.None, 1920, 1080, 1f);
        rig.Feature.ProcessPointer(pxAllowed, leftDown: false, rightDown: false, middleDown: false, KeyMods.None, 1920, 1080, 1f);
        Assert.True(rig.World.Cells[new CellPos(-4, 0, -4)].Material == Sandstone);
    }

    // ---- 11. Usable binding defaults & rebinding (respecting #20) ----

    [Fact]
    public void Plan_view_binding_defaults_never_collide_with_Shaper_20_shortcuts_and_support_rebinding()
    {
        var shaper = ShortcutMap.Default;
        var plan = PlanViewBindingMap.Default;

        // Collect all non-wheel keyboard/mouse defaults from Shaper #20 (plus mode key T).
        var shaperKeyChords = new HashSet<KeyChord> { KeyChord.Parse("T") };
        foreach (var def in ShaperShortcuts.Definitions)
        {
            if (def.Original.IsNone || def.Original.VirtualKey is >= 0x100 and <= 0x103) continue;
            shaperKeyChords.Add(def.Original);
        }

        // Every non-wheel Plan View default must be usable (not None) and have ZERO collision with Shaper #20!
        foreach (var def in PlanViewBindings.Definitions)
        {
            Assert.False(def.Original.IsNone, $"Plan View action {def.Id} should have a usable default.");
            if (def.Original.VirtualKey is >= 0x100 and <= 0x103) continue;
            Assert.DoesNotContain(def.Original, shaperKeyChords);
        }

        // Rebind pan/turn/focus/toggle and verify live dispatch!
        using var rig = new PlanTestRig(admin: true);
        rig.Bindings.SetForTest(PlanViewBindingMap.Default
            .With(PlanViewAction.Toggle, "F7")
            .With(PlanViewAction.PanForward, "I")
            .With(PlanViewAction.TurnRight, "O")
            .With(PlanViewAction.Focus, "Space"));

        // Old F6 no longer toggles; new F7 enters!
        Assert.False(rig.Feature.OnKeyInput(new KeyPress(0x75, 0, KeyMods.None, true, false, false, false))); // F6
        Assert.False(rig.Feature.Enabled);
        Assert.True(rig.Feature.OnKeyInput(new KeyPress(0x76, 0, KeyMods.None, true, false, false, false))); // F7
        Assert.True(rig.Feature.Enabled);

        var startFocus = rig.Rig.Focus;
        double startYaw = rig.Rig.YawDegrees;
        // Rebound PanForward (I = 0x49) & TurnRight (O = 0x4F) move camera.
        Assert.True(rig.Feature.OnKeyInput(new KeyPress(0x49, 0, KeyMods.None, true, false, false, true)));
        Assert.True(rig.Feature.OnKeyInput(new KeyPress(0x4F, 0, KeyMods.None, true, false, false, true)));
        rig.Advance(100);
        Assert.NotEqual(startFocus, rig.Rig.Focus);
        Assert.NotEqual(startYaw, rig.Rig.YawDegrees);
        rig.Feature.OnKeyInput(new KeyPress(0x49, 0, KeyMods.None, false, false, false, true));
        rig.Feature.OnKeyInput(new KeyPress(0x4F, 0, KeyMods.None, false, false, false, true));

        // Rebound Focus (Space = 0x20) returns camera to player/selection.
        Assert.True(rig.Feature.OnKeyInput(new KeyPress(0x20, 0, KeyMods.None, true, false, false, true)));
        Assert.Equal(rig.Env.State.PlayerPosition!.Value, rig.Rig.Focus);

        // #20 shortcut (R = Rotate) still routes cleanly inside Plan View!
        Assert.True(rig.Feature.OnKeyInput(new KeyPress(ShaperInput.R, 0, KeyMods.None, true, false, false, true)));
        Assert.Contains(rig.ShortcutsHandled, s => s.Id == "rotate");

        // Esc with nothing pending exits Plan View cleanly!
        Assert.True(rig.Feature.OnKeyInput(new KeyPress(ShaperInput.Escape, 0, KeyMods.None, true, false, false, true)));
        Assert.False(rig.Feature.Enabled);
    }

    // ---- 12. Side-by-side compatibility: Terrain Sample (#37), Blueprint (#38), Site Mode (#34) ----

    [Fact]
    public void Plan_view_works_end_to_end_with_Terrain_Sample_37()
    {
        using var rig = new PlanTestRig(admin: true);
        rig.FillFloor(-10, 20, -10, 20, y: 0, mat: Dirt);
        // Place a distinct Sandstone patch at non-centre cell (12, 0, -8) while player aims at Dirt at (0, 0, +10).
        var sampleCell = new CellPos(12, 0, -8);
        rig.World.Cells[sampleCell] = Voxel.Of(Sandstone, 255);
        Assert.True(rig.Feature.Enter());

        var pose = CameraPose.LookAt(new WorldPosition(6, 20, -2), new WorldPosition(6, 0.5, -4), Vector3.UnitY);
        rig.Camera.SetVisualFromPose(pose, 60f, 16f / 9f, 0.1f, 500f, frame: 60, sessionGen: 1);
        var px = rig.Camera.Visual.Snapshot!.Project(new WorldPosition(sampleCell.X * 0.5 + 0.25, 0.5, sampleCell.Z * 0.5 + 0.25),
            Vector2.Zero, new Vector2(1920, 1080)).Pixel!.Value;

        var target = rig.StepPick(px, snapToFace: true); // even with SnapToFace=true, sample reads solid Sandstone!
        Assert.NotNull(target);
        Assert.Equal(sampleCell, target!.Ray!.Value.Solid);

        TerrainSampleMatch? sampled = null;
        var sampleCtrl = new TerrainSampleController(
            rig.Session,
            () => rig.Session.Target,
            () => rig.ModeOn,
            () => false,
            () => "mode|paint",
            (match, _) => { sampled = match; return TerrainSampleOutcome.Ok(new SampledMaterialNotice(match.Material, match.Name, Color.White, match.Icon, false)); },
            () => { },
            _ => { });
        rig.Session.Result += r => sampleCtrl.HandleResult(r);
        rig.Session.Refusal += r => sampleCtrl.HandleRefusal(r);

        rig.Session.DeferReplies = true;
        sampleCtrl.KeyDown(forHeldBrush: false);
        Assert.True(sampleCtrl.Pending);
        Assert.True(rig.Session.FlushDeferred() >= 1);
        sampleCtrl.KeyUp();

        Assert.NotNull(sampled);
        Assert.Equal(Sandstone, sampled!.Material);
        Assert.Equal(sampleCell, sampled.Cell);
        Assert.Empty(rig.World.Written); // sampling is strictly read-only
    }

    [Fact]
    public void Plan_view_works_end_to_end_with_Blueprint_38_and_Site_Mode_34()
    {
        // Build an original synthetic 3x3x3 stone pavilion clipboard with site metadata over a sloped synthetic hill.
        CoreSelection.Register();
        var props = new SitePropsBackendFake();
        var rawSiteWorld = new FakeSiteWorld(props);
        var world = new RaycastingSiteWorld(rawSiteWorld);
        var guard = new FakeGuard();
        var locator = new FakeLocator();
        var perms = new FakePermissions();
        perms.Grant(Player, ShaperNodes.Admin);
        var serverSettings = new ShaperServerSettings();
        var registry = new OperationRegistry();
        var services = new ShaperServices(world, guard, locator, () => serverSettings, registry)
        {
            Materials = UnavailableMaterialBank.Instance,
        };
        registry.Discover(services);
        registry.Register(new CopyOperation(props));
        registry.Register(new PasteOperation(props));
        registry.Register(new SchemOperation(props));
        registry.Register(new SiteOperation());
        ShaperStubs.RegisterMissing(registry);

        var proxy = new SimpleReplies();
        var pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => serverSettings), proxy);
        var session = new LiveServerSession(pipe, Player, AdminGrant);
        proxy.Forward = session;

        // Author original 3x3x3 pavilion at (0..2, 1..3, 0..2): stone floor, wood rim walls, open centre room (1,2,1).
        for (int x = 0; x <= 2; x++)
        for (int z = 0; z <= 2; z++)
        {
            world.Cells[new CellPos(x, 1, z)] = Voxel.Of(Stone, 255);
            if (x == 0 || x == 2 || z == 0 || z == 2)
                world.Cells[new CellPos(x, 2, z)] = Voxel.Of(Wood, 255);
            world.Cells[new CellPos(x, 3, z)] = Voxel.Of(Wood, 255);
        }
        // Copy it into player's clipboard & enable site auto metadata.
        Assert.True(session.Send("pos1", new ShaperArgs().Set("pos", new CellPos(0, 1, 0))) != 0);
        Assert.True(session.Send("pos2", new ShaperArgs().Set("pos", new CellPos(2, 3, 2))) != 0);
        Assert.True(session.Send("copy") != 0);
        Assert.True(session.Send("site", new ShaperArgs().Set(ShaperArgs.PositionalKey(0), "auto")) != 0);

        // Build sloped synthetic terrain inside FakeSiteWorld's positive VoxelGrid (x = 12..26, z = 12..26):
        // x=16 has terrain at y=5, x=17 at y=4, x=18 at y=3 (needs stone foundation drop!).
        for (int x = 12; x <= 26; x++)
        for (int z = 12; z <= 26; z++)
        {
            int topY = x <= 16 ? 5 : x == 17 ? 4 : 3;
            for (int y = 0; y <= topY; y++)
                world.Cells[new CellPos(x, y, z)] = Voxel.Of(Dirt, 255);
        }

        // Set up Plan View looking down at the slope while play camera faces away (-Z).
        var camera = new FakeCameraBackend();
        var env = new FakeEnvironment();
        var awayRot = CameraPose.LookAt(new WorldPosition(1, 2, 1), new WorldPosition(1, 2, -10), Vector3.UnitY).Rotation;
        env.State = env.State with
        {
            PlayerPosition = new WorldPosition(1, 0, 1),
            PlayCamera = new RenderCamera(new WorldPosition(1, 2, 1), awayRot, MathF.PI / 3f),
        };
        using var panel = new ShaperPanel(session, new FakePreviewBackend());
        panel.SetSiteFit(true);
        panel.SetSiteMaxDrop(8);
        panel.SetSiteSupportMaterial(Stone);
        panel.SetSiteClearPreset(SiteClearancePreset.InteriorAndDoors);
        panel.SetSiteSupportPreset(SiteSupportPreset.FloorPerimeter);

        var sink = new SessionFallbackPlanActionSink(session, readArmedTool: () => panel.ArmedTool, readPanelOpen: () => panel.IsOpen);
        using var feature = new PlanViewClientFeature(session, () => true, camera, env, actionSink: sink, postToClient: a => a());
        Assert.True(feature.Enter());

        var overheadPose = CameraPose.LookAt(new WorldPosition(8.5, 25, 13), new WorldPosition(8.5, 3.0, 8.5), Vector3.UnitY);
        camera.SetVisualFromPose(overheadPose, 60f, 16f / 9f, 0.1f, 500f, frame: 80, sessionGen: 1);

        // Pick non-centre slope crest cell (16, 5, 16) with SnapToFace=true -> places at (16, 6, 16).
        var px = camera.Visual.Snapshot!.Project(new WorldPosition(16 * 0.5 + 0.25, 6 * 0.5, 16 * 0.5 + 0.25),
            Vector2.Zero, new Vector2(1920, 1080)).Pixel!.Value;
        feature.ProcessPointer(px, false, false, false, KeyMods.None, 1920, 1080, 1f);
        var frame = new ShaperTargetFrame(Grid, env.State.PlayCamera, 8, SnapToFace: true, true, 1920, 1080);
        _ = feature.Read(frame);
        feature.Tick();
        var target = feature.Read(frame);
        Assert.Equal(new CellPos(16, 6, 16), target!.Cell);
        session.LastTarget = target; // as the client does each frame

        // Arm Blueprint/Site paste tool with site=1 parameters and click twice (preview -> apply).
        var pasteDraft = new PanelDraft("paste", false, 33, new Dictionary<string, string>
        {
            [SiteArgs.Site] = "1",
            [SiteArgs.Clear] = "auto",
            [SiteArgs.Support] = "perimeter",
            [SiteArgs.Drop] = "8",
            [SiteArgs.Material] = Stone.ToString(),
        });
        Assert.True(panel.ArmTool(pasteDraft, "Blueprint (Site Fit)"));

        // Click 1: stages site preview at Plan View cursor cell (16, 6, 16).
        feature.ProcessPointer(px, leftDown: true, rightDown: false, middleDown: false, KeyMods.None, 1920, 1080, 1f);
        feature.ProcessPointer(px, leftDown: false, rightDown: false, middleDown: false, KeyMods.None, 1920, 1080, 1f);
        panel.Tick();
        Assert.True(panel.HasPreview);
        Assert.NotNull(panel.SitePreview);
        Assert.False(panel.SiteApplyBlocked);
        Assert.True(panel.SitePreview!.Supports > 0, "Expected sloped site preview to compute support foundations.");

        // Click 2: commits structure + foundation supports at cursor cell!
        feature.ProcessPointer(px, leftDown: true, rightDown: false, middleDown: false, KeyMods.None, 1920, 1080, 1f);
        feature.ProcessPointer(px, leftDown: false, rightDown: false, middleDown: false, KeyMods.None, 1920, 1080, 1f);
        panel.Tick();

        // Pavilion floor placed at (16..18, 6, 16..18) AND stone foundation dropped into the slope at (18, 5, 16) and (18, 4, 16)!
        Assert.Equal(Stone, world.Cells[new CellPos(16, 6, 16)].Material);
        Assert.Equal(Stone, world.Cells[new CellPos(18, 6, 16)].Material);
        Assert.Equal(Stone, world.Cells[new CellPos(18, 5, 16)].Material);
        Assert.Equal(Stone, world.Cells[new CellPos(18, 4, 16)].Material);
    }

    // ---- 13. Normal crosshair mode completely unaffected when Plan View is off ----

    [Fact]
    public void Normal_crosshair_mode_is_completely_unaffected_when_Plan_View_is_off()
    {
        using var rig = new PlanTestRig(admin: true);
        Assert.False(rig.Feature.Enabled);
        Assert.False(rig.Feature.Active);
        Assert.False(rig.Feature.DrawsOwnMarker);
        Assert.False(rig.Feature.HasCameraLease);

        // Read returns null when inactive, and TryWheel declines so crosshair mode keeps full control.
        var frame = new ShaperTargetFrame(Grid, rig.Env.State.PlayCamera, 8, false, true, 1920, 1080);
        Assert.Null(rig.Feature.Read(frame));
        Assert.False(rig.Feature.TryWheel(1, vertical: false));

        // CrosshairTargetSource runs normally with player's play camera.
        var crosshair = new CrosshairTargetSource(() => new CrosshairTargetSource.CrosshairSample(true, false, new WorldPosition(1.25, 0.25, 3.25), Vector3.UnitY));
        var aimed = crosshair.Read(frame);
        Assert.NotNull(aimed);
        Assert.Equal(new CellPos(2, 0, 6), aimed!.Cell);
        Assert.False(aimed.DrawsOwnMarker);

        // Plan View camera keys (WASD, Left/Right, Home) are NOT consumed when Plan View is off!
        Assert.False(rig.Feature.OnKeyInput(new KeyPress(0x57, 0, KeyMods.None, true, false, false, false))); // W
        Assert.False(rig.Feature.OnKeyInput(new KeyPress(0x25, 0, KeyMods.None, true, false, false, false))); // Left
        Assert.False(rig.Feature.OnKeyInput(new KeyPress(0x24, 0, KeyMods.None, true, false, false, false))); // Home
        Assert.Empty(rig.Camera.Calls);
    }

    // ---- 14. /sh plan command forwarding ----

    [Fact]
    public void The_plan_command_opens_and_closes_Plan_View_and_waits_for_the_chat_to_close()
    {
        using var rig = new PlanTestRig(admin: true);
        Assert.True(rig.Feature.TryCommand("plan", new ShaperArgs().Set(ShaperArgs.PositionalKey(0), "on")));
        Assert.True(rig.Feature.Enabled);
        Assert.True(rig.Feature.TryCommand("plan", new ShaperArgs().Set(ShaperArgs.PositionalKey(0), "off")));
        Assert.False(rig.Feature.Enabled);

        // Typed in the chat, which is still open when the command arrives: it starts once the chat closes.
        rig.Env.State = rig.Env.State with { Screen = ScreenKind.Chat };
        Assert.True(rig.Feature.TryCommand("plan", new ShaperArgs().Set(ShaperArgs.PositionalKey(0), "on")));
        rig.Advance(20);
        Assert.False(rig.Feature.HasCameraLease);
        rig.Env.State = rig.Env.State with { Screen = ScreenKind.InGame };
        rig.Advance(20);
        Assert.True(rig.Feature.Enabled);
        Assert.False(rig.Feature.Suspended);
        Assert.True(rig.Feature.HasCameraLease);
    }

    // ---- 14. Real KilnHarness.Camera two-owner supersession & WorldStopped ----

    [Fact]
    public async Task KilnHarness_Camera_two_owners_supersede_and_WorldStopped_never_reset_newer_owner()
    {
        using var kiln = new KilnHarness();
        var modA = kiln.Load<EmptyCameraMod>(new ModManifest("plan-owner-a"));
        var modB = kiln.Load<EmptyCameraMod>(new ModManifest("plan-owner-b"));
        kiln.Step(2);

        var backendA = new HarnessLocalCameraBackend(kiln, modA);
        var losses = new List<PlanCameraLossKind>();
        var rig = new PlanCameraRig(new PlanViewSettings());
        rig.FocusOnSelectionOrPlayer(new ShaperSelectionState(0, null, null, null, 0), Grid, new WorldPosition(0, 0, 0), default, adoptHeading: true);

        static async Task WaitFor(Func<bool> cond)
        {
            for (int i = 0; i < 200 && !cond(); i++) await Task.Delay(5);
        }

        long now = 10_000;
        using var controller = new PlanCameraLeaseController(backendA, a => a(), () => now, (kind, _) => losses.Add(kind), priority: 0);

        // Owner A acquires a local camera lease through real Kiln.Camera.SetLocal.
        Assert.True(controller.Acquire(rig));
        kiln.Step();
        await WaitFor(() => controller.HasLease);
        Assert.True(controller.HasLease);
        ulong leaseA = controller.CurrentLease!.Value.Value;
        Assert.Contains(leaseA, kiln.Camera.Leases);

        // Owner B (higher priority) supersedes Owner A via real Kiln.Camera.SetLocal!
        int callsBefore = kiln.Camera.Calls.Count;
        var poseB = CameraPose.LookAt(new WorldPosition(10, 15, 10), new WorldPosition(0, 0, 0), Vector3.UnitY);
        var reqB = new CameraOverride
        {
            Duration = TimeSpan.FromSeconds(10),
            Priority = 10,
            Path = new CameraPath([new CameraKey(TimeSpan.Zero, poseB)]),
        };
        var taskB = kiln.As(modB, () => Camera.SetLocal(reqB));
        kiln.Step();
        var resB = await taskB;
        Assert.True(resB.Ok);
        ulong leaseB = resB.Lease.Value;

        // Plan View saw Superseded, dropped its own lease, and NEVER called Camera.End on Owner B's lease!
        await WaitFor(() => losses.Contains(PlanCameraLossKind.Superseded));
        Assert.Contains(PlanCameraLossKind.Superseded, losses);
        Assert.False(controller.HasLease);
        Assert.Equal([leaseB], kiln.Camera.Leases);
        Assert.DoesNotContain(kiln.Camera.Calls.Skip(callsBefore), c => c.Kind == FakeCameraCallKind.End);

        // Dispose after supersession STILL sends zero End calls against Owner B.
        int callsBeforeDispose = kiln.Camera.Calls.Count;
        controller.Dispose();
        kiln.Step();
        Assert.Equal(callsBeforeDispose, kiln.Camera.Calls.Count);
        Assert.Equal([leaseB], kiln.Camera.Leases);

        // Fresh controller acquires after Owner B ends, then KilnHarness.Camera.StopWorld() fires WorldStopped cleanly.
        var endB = kiln.As(modB, () => Camera.End(resB.Lease));
        kiln.Step();
        Assert.True((await endB).Ok);
        Assert.Empty(kiln.Camera.Leases);

        losses.Clear();
        using var controller2 = new PlanCameraLeaseController(backendA, a => a(), () => now, (kind, _) => losses.Add(kind), priority: 0);
        Assert.True(controller2.Acquire(rig));
        kiln.Step();
        await WaitFor(() => controller2.HasLease);
        Assert.True(controller2.HasLease);

        int callsBeforeStop = kiln.Camera.Calls.Count;
        Assert.Equal(1, kiln.Camera.StopWorld());
        kiln.Step();
        await WaitFor(() => losses.Contains(PlanCameraLossKind.WorldStopped));
        Assert.Contains(PlanCameraLossKind.WorldStopped, losses);
        Assert.False(controller2.HasLease);
        Assert.Equal(callsBeforeStop, kiln.Camera.Calls.Count); // zero End calls after WorldStopped
    }

    // ---- 15. ShaperClient bridge integration: panel pause, held-click block, escape preserving selection ----

    [Fact]
    public void ShaperClient_bridge_integrates_PlanView_target_panel_pause_and_escape_preserving_selection()
    {
        using var rig = new PlanTestRig(admin: true);
        rig.FillFloor(-20, 20, -20, 20, y: 0, mat: Dirt);
        Assert.True(rig.Feature.Enter());

        var pose = CameraPose.LookAt(new WorldPosition(0, 20, -8), new WorldPosition(0, 0.5, 0), Vector3.UnitY);
        rig.Camera.SetVisualFromPose(pose, 60f, 16f / 9f, 0.1f, 500f, frame: 95, sessionGen: 1);
        var px = rig.Camera.Visual.Snapshot!.Project(new WorldPosition(1.25, 0.5, 1.25), Vector2.Zero, new Vector2(1920, 1080)).Pixel!.Value;
        var target = rig.StepPick(px, snapToFace: true);
        Assert.NotNull(target);
        Assert.Equal(new CellPos(2, 0, 2), target!.SolidCell);
        Assert.Equal(new CellPos(2, 1, 2), target.Cell);

        // Set a selection in Plan View.
        rig.Session.Send("pos1", new ShaperArgs().Set("pos", new CellPos(0, 0, 0)));
        rig.Session.Send("pos2", new ShaperArgs().Set("pos", new CellPos(3, 2, 3)));
        Assert.NotNull(rig.Session.Selection.Selection);

        // Open Shaper panel -> Plan View pauses world interaction while keeping camera lease steady.
        rig.PanelOpen = true;
        rig.Env.State = rig.Env.State with { ShaperPanelOpen = true };
        rig.Advance(50);
        Assert.True(rig.Feature.PausedForPanel);
        Assert.True(rig.Feature.HasCameraLease);

        // Close Shaper panel while LMB is STILL held from closing the panel -> must NOT leak a world click!
        rig.PanelOpen = false;
        rig.Env.State = rig.Env.State with { ShaperPanelOpen = false };
        rig.Advance(50);
        Assert.False(rig.Feature.PausedForPanel);
        rig.Session.Sent.Clear();
        rig.Feature.ProcessPointer(px, leftDown: true, rightDown: false, middleDown: false, KeyMods.None, 1920, 1080, 1f);
        Assert.DoesNotContain(rig.Session.Sent, r => r.Op == "pos1");

        // Release LMB, then arm a tool: first Esc peels armed tool (stays in Plan View), second Esc exits Plan View
        // while PRESERVING the builder's selection!
        rig.Feature.ProcessPointer(px, leftDown: false, rightDown: false, middleDown: false, KeyMods.None, 1920, 1080, 1f);
        var stubTool = new BrushDabTool(rig.Session, new PanelDraft("brush", false, 1, new Dictionary<string, string> { ["kind"] = "paint", ["material"] = Sandstone.ToString() }));
        rig.ArmedTool = stubTool;
        var sinkWithEscape = new SessionFallbackPlanActionSink(
            rig.Session,
            readArmedTool: () => rig.ArmedTool,
            readPanelOpen: () => rig.PanelOpen,
            onExtraShortcut: (id, _) => { if (id == "back" && rig.ArmedTool is not null) { rig.ArmedTool = null; return true; } return false; });
        PlanViewClientBridge.Attach(rig.Session, sinkWithEscape);
        try
        {
            Assert.True(rig.Feature.OnKeyInput(new KeyPress(ShaperInput.Escape, 0, KeyMods.None, true, false, false, true)));
            Assert.Null(rig.ArmedTool);
            Assert.True(rig.Feature.Enabled); // first Esc disarmed the tool, stayed in Plan View

            Assert.True(rig.Feature.OnKeyInput(new KeyPress(ShaperInput.Escape, 0, KeyMods.None, true, false, false, true)));
            Assert.False(rig.Feature.Enabled); // second Esc exited Plan View cleanly
            Assert.False(rig.Feature.HasCameraLease);
            Assert.NotNull(rig.Session.Selection.Selection); // selection preserved!
        }
        finally
        {
            PlanViewClientBridge.Detach(rig.Session);
        }
    }

    private sealed class EmptyCameraMod : Mod { }

    private sealed class HarnessLocalCameraBackend(KilnHarness kiln, ModHandle mod) : IPlanCameraBackend
    {
        public CameraCapability LocalCapabilities() =>
            CameraCapability.LocalPose | CameraCapability.LocalFov | CameraCapability.RenderedSnapshot;
        public Task<CameraResult> SetLocal(CameraOverride request) => kiln.As(mod, () => Camera.SetLocal(request));
        public Task<CameraResult> Update(CameraLease lease, CameraOverride replacement, CameraUpdateTiming timing) =>
            kiln.As(mod, () => Camera.Update(lease, replacement, timing));
        public Task<CameraResult> End(CameraLease lease) => kiln.As(mod, () => Camera.End(lease));
        public CameraVisualResult GetVisual() => new(false, "unmodelled in harness", CameraReason.NoCameraFrame, null);
        public event Action<CameraChange>? Changed
        {
            add => kiln.Run(() => Camera.Changed += value);
            remove => kiln.Run(() => Camera.Changed -= value);
        }
    }

    private sealed class RaycastingSiteWorld(FakeSiteWorld site) : IShaperWorld, IShaperSiteWorld
    {
        public Dictionary<CellPos, Voxel> Cells => site.Cells;
        public Dictionary<CellPos, Voxel> Written => site.Written;
        public bool Available => site.Available;
        public string WhyUnavailable => site.WhyUnavailable;
        public double CellSize => site.CellSize;
        public WorldPosition Origin => site.Origin;
        public CellPos CellOf(WorldPosition p) => site.CellOf(p);
        public WorldPosition CornerOf(CellPos c) => site.CornerOf(c);
        public ShaperRayAnswer CastRay(WorldPosition from, WorldPosition to) => site.Inner.CastRay(from, to);
        public IShaperJob StartJob(CellBox box, Func<CellPos, Voxel, Voxel> edit, EditSettings settings) => site.StartJob(box, edit, settings);
        public IShaperEditGroup BeginGroup(EditSettings settings) => site.BeginGroup(settings);
        public BuildOptions OptionsFor(EditSettings settings) => site.OptionsFor(settings);
        public Task<Voxel[]> ReadAsync(CellBox box) => site.ReadAsync(box);
        public Task<bool> LoadAsync(CellBox box) => site.LoadAsync(box);
        public Voxel[] Read(CellBox box) => site.Read(box);
        public CellWrite WriteIfUnchanged(CellBox box, ReadOnlySpan<Voxel> cells, ReadOnlySpan<Voxel> expected, BuildOptions options, ReadOnlySpan<bool> mask) =>
            site.WriteIfUnchanged(box, cells, expected, options, mask);
        public long Release(CellBox box) => site.Release(box);
        public void ConfigureHistory(string owner, int entries, long cells) => site.ConfigureHistory(owner, entries, cells);
        public void ForgetHistory(string owner) => site.ForgetHistory(owner);
        public IReadOnlyList<HistoryEntry> History(string owner) => site.History(owner);
        public IReadOnlyList<HistoryEntry> RedoHistory(string owner) => site.RedoHistory(owner);
        public Task<HistoryStep?> Undo(string owner) => site.Undo(owner);
        public Task<HistoryStep?> UndoEntry(long journalId) => site.UndoEntry(journalId);
        public Task<HistoryStep?> Redo(string owner) => site.Redo(owner);
        public bool SitePlacementAvailable => site.SitePlacementAvailable;
        public Task<ShaperSitePlan> PlanSiteAsync(Schematic schematic, CellPos target, SchematicSiteOptions options, CancellationToken cancel) =>
            site.PlanSiteAsync(schematic, target, options, cancel);
        public Task<SchematicSiteResult> ApplySiteAsync(ShaperSitePlan plan, CancellationToken cancel) =>
            site.ApplySiteAsync(plan, cancel);
    }

    private sealed class SimpleReplies : IShaperReplies
    {
        public IShaperReplies? Forward;
        public void Progress(EntityId p, ShaperProgress pr) => Forward?.Progress(p, pr);
        public void Preview(EntityId p, ShaperPreviewPage page) => Forward?.Preview(p, page);
        public void Selection(EntityId p, ShaperSelectionState s) => Forward?.Selection(p, s);
    }
}
