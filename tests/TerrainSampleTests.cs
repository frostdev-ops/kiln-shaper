using System.Numerics;
using Kiln;
using Kiln.TestKit;
using KilnShaper.Adapters;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using KilnShaper.Tools;
using FakeWorld = KilnShaper.Tests.Fakes.FakeWorld;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Terrain eyedropper sampling, target abstraction (#35 seam), hold/cancel safety, mix protection, rebinding,
/// tool transitions, localization and grouped Paint stroke history verification.</summary>
public sealed class TerrainSampleTests
{
    private static readonly EntityId Player = new(11);

    private static readonly ShaperGrant AdminGrant = new(true, true, "admin", ShaperTabs.All, 4_000_000, 0, 10, false,
        true, true, true, true, false, 64, "Ready");

    private static readonly ShaperGrant NoBrushGrant = new(true, false, "builder", ShaperTabs.All & ~ShaperTabs.Brush, 100_000, 0, 10, false,
        false, false, false, false, false, 64, "Ready");

    private sealed class FakeBank : IMaterialBank
    {
        public bool Available { get; set; } = true;
        public double Multiplier { get; set; } = 1.0;
        public Dictionary<byte, (ItemId Item, string Name)> Items { get; } = [];
        public Dictionary<byte, bool?> Unlocks { get; } = [];
        public int StockChecks { get; private set; }
        public int Charges { get; private set; }

        public double CostMultiplier(EntityId player) => Multiplier;
        public IReadOnlyDictionary<byte, bool?> CheckUnlocks(EntityId player, IReadOnlyCollection<byte> materials)
        {
            var result = new Dictionary<byte, bool?>();
            foreach (var m in materials)
                if (Unlocks.TryGetValue(m, out var state)) result[m] = state;
            return result;
        }
        public bool TryResolveItem(byte material, string? language, out ItemId item, out string name)
        {
            if (Items.TryGetValue(material, out var found))
            {
                item = found.Item;
                name = language is not null && language.StartsWith("ko", StringComparison.OrdinalIgnoreCase)
                    ? found.Name + "(KR)" : found.Name;
                return true;
            }
            item = default;
            name = "";
            return false;
        }
        public MaterialStockCheck CheckStock(EntityId player, CellBox box, bool admin, IReadOnlyList<MaterialRequirement> requirements)
        {
            StockChecks++;
            return new(true, []);
        }
        public Task<MaterialChargeOutcome> ChargeAsync(EntityId player, CellBox box, bool admin, IReadOnlyList<MaterialRequirement> requirements, string? language)
        {
            Charges++;
            return Task.FromResult(MaterialChargeOutcome.Charged(new MaterialPayment(requirements, () => Task.FromResult(new MaterialRefundOutcome(true, 0, 0)))));
        }
    }

    private sealed class RayOverrideWorld(FakeWorld inner) : IShaperWorld
    {
        public Func<WorldPosition, WorldPosition, ShaperRayAnswer>? OnCastRay { get; set; }
        public List<CellBox> ReadIntoCalls { get; } = [];

        public bool Available => inner.Available;
        public string WhyUnavailable => inner.WhyUnavailable;
        public string WhyUnavailableIn(string? language) => ((IShaperWorld)inner).WhyUnavailableIn(language);
        public double CellSize => inner.CellSize;
        public WorldPosition Origin => inner.Origin;
        public CellPos CellOf(WorldPosition p) => inner.CellOf(p);
        public WorldPosition CornerOf(CellPos c) => inner.CornerOf(c);
        public IShaperEditGroup BeginGroup(EditSettings settings) => inner.BeginGroup(settings);
        public BuildOptions OptionsFor(EditSettings settings) => inner.OptionsFor(settings);
        public Task<HistoryStep?> Undo(string owner) => inner.Undo(owner);
        public Task<HistoryStep?> UndoEntry(long journalId) => inner.UndoEntry(journalId);
        public Task<HistoryStep?> Redo(string owner) => inner.Redo(owner);
        public IReadOnlyList<HistoryEntry> History(string owner) => inner.History(owner);
        public IReadOnlyList<HistoryEntry> RedoHistory(string owner) => inner.RedoHistory(owner);
        public void ConfigureHistory(string owner, int entries, long cells) => inner.ConfigureHistory(owner, entries, cells);
        public void ForgetHistory(string owner) => inner.ForgetHistory(owner);
        public long Release(CellBox box) => inner.Release(box);
        public bool? BlockOccupied(CellPos cell) => inner.BlockOccupied(cell);
        public bool OccupancyFromVoxel => inner.OccupancyFromVoxel;
        public Task<bool> LoadAsync(CellBox box) => inner.LoadAsync(box);
        public Voxel[] Read(CellBox box) => inner.Read(box);
        public CellWrite WriteIfUnchanged(CellBox box, ReadOnlySpan<Voxel> cells, ReadOnlySpan<Voxel> expected, BuildOptions options, ReadOnlySpan<bool> mask) =>
            inner.WriteIfUnchanged(box, cells, expected, options, mask);
        public ShaperRayAnswer CastRay(WorldPosition from, WorldPosition to) => OnCastRay is { } f ? f(from, to) : inner.CastRay(from, to);
        public bool ReadInto(CellBox box, Span<Voxel> cells)
        {
            ReadIntoCalls.Add(box);
            return inner.ReadInto(box, cells);
        }
        public bool ReadsInPlace => inner.ReadsInPlace;
        public bool PatchCells => inner.PatchCells;
        public IShaperPatchSet NewPatchSet() => inner.NewPatchSet();
    }

    private sealed class ServerRig
    {
        public FakeWorld World { get; } = new() { PatchCells = true, OccupancyFromVoxel = true };
        public RayOverrideWorld WrappedWorld { get; }
        public ShaperServerSettings Settings { get; } = new();
        public FakeGuard Guard { get; } = new();
        public FakeLocator Locator { get; } = new();
        public FakePermissions Permissions { get; } = new();
        public FakeBank Bank { get; } = new();
        public OperationRegistry Registry { get; } = new();
        public RequestPipeline Pipe { get; }
        private uint nextId;

        public ServerRig(bool admin = true, Func<byte, string?, SampleMaterialInfo?>? resolveMaterial = null)
        {
            World.CellHistory = new FakeCellHistory(World);
            WrappedWorld = new RayOverrideWorld(World);
            var services = new ShaperServices(WrappedWorld, Guard, Locator, () => Settings, Registry) { Materials = Bank };
            Registry.Discover(services);
            if (resolveMaterial is not null)
                Registry.Register(new BrushSampleOperation(resolveMaterial));
            if (admin) Permissions.Grant(Player, ShaperNodes.Admin);
            Pipe = new RequestPipeline(services, new ShaperPolicy(Permissions, () => Settings), new FakeReplies());
            CoreSelection.Register();
        }

        public Task<OperationOutcome> Submit(string op, ShaperArgs? args = null, RequestFlags flags = RequestFlags.None) =>
            Pipe.Submit(new ShaperCaller(Player, "builder"), new ShaperRequest(++nextId, op, null, args ?? new ShaperArgs(), flags, 7));

        public Task<OperationOutcome> Run(string op, RequestFlags flags = RequestFlags.None, params string[] words)
        {
            var parsed = KilnShaper.CommandLine.ShaperCommandLine.Parse(words, op, false, out var error)!;
            Assert.NotNull(parsed);
            Assert.True(string.IsNullOrEmpty(error), error);
            return Submit(parsed.Op, parsed.Args, flags | parsed.Flags);
        }
    }

    private sealed class FakeModeInput(ToolInputOptions options) : IModeInput
    {
        public ToolInputOptions Options => options;
        public bool Ok => true;
        public string? Reason => null;
        public bool Active { get; private set; } = true;
        private readonly HashSet<uint> down = [];
        public bool IsDown(uint code) => Active && down.Contains(code);
        public void Press(uint code, KeyMods mods = KeyMods.None, bool repeat = false)
        {
            bool owned = code is ShaperInput.Left or ShaperInput.Right ? options.Pointer
                : options.Keys.Contains(code) || options.Chords.Contains(new KeyChord(code, mods));
            if (!Active || !owned) return;
            down.Add(code);
            options.OnKey!(new KeyPress(code, 0, mods, true, repeat, false, false));
        }
        public void Release(uint code)
        {
            if (!Active || !down.Remove(code)) return;
            options.OnKey!(new KeyPress(code, 0, KeyMods.None, false, false, false, false));
        }
        public void Wheel(int delta, KeyMods mods = KeyMods.None)
        {
            if (!Active || !options.Wheel) return;
            options.OnWheel!(new ToolInputWheel(delta, false, mods));
        }
        public void Dispose() { Active = false; options.OnEnd?.Invoke(ToolInputEnd.Closed); }
    }

    private sealed class FakeTransport : IShaperTransport
    {
        public bool CanSend { get; set; } = true;
        public List<ShaperRequest> Sent { get; } = [];
        public List<uint> Canceled { get; } = [];
        public void Hello(ShaperHello hello) { }
        public void Request(ShaperRequest request) => Sent.Add(request);
        public void Cancel(uint id) => Canceled.Add(id);
    }

    private sealed class ClientRig : IDisposable
    {
        public FakeTransport Transport { get; } = new();
        public List<FakeModeInput> Inputs { get; } = [];
        public FakeModeInput Input => Inputs[^1];
        public ShaperHintBoard Hints { get; } = new();
        public List<string?> Toasts { get; } = [];
        public List<IShaperClientFeature> Features { get; } = [];
        public ShaperClient Client { get; }
        public ShaperPanel Panel { get; }
        public List<string> Warnings { get; } = [];
        public long Now = 1_000;

        public ClientRig(ShaperGrant? grant = null, bool startMode = true)
        {
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "sample-tests");
            Client = new ShaperClient(null!, Transport, config)
            {
                BeginSession = o =>
                {
                    var input = new FakeModeInput(o);
                    Inputs.Add(input);
                    return input;
                },
                EvadeHoldAvailable = () => true,
                Post = a => a(),
                Hints = Hints,
                Say = Toasts.Add,
                Alert = Toasts.Add,
                WarnLine = Warnings.Add,
                Clock = () => Now,
                TestFeatures = Features,
            };
            Client.OnWelcome(new(ShaperProtocol.Version, grant ?? AdminGrant, .5));
            Panel = new ShaperPanel(Client) { Clock = () => Now };
            Panel.SetMaterials([
                new(9, "Stone", "Blocks", new(77), new(120, 124, 130, 255)),
                new(12, "Limestone", "Ground", new(88), new(190, 180, 152, 255)),
                new(15, "Clay", "Ground", new(99), new(176, 118, 84, 255)),
            ]);
            typeof(ShaperClient).GetField("panel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(Client, Panel);
            if (startMode) Client.SwitchMode(true);
            SetTerrainTarget(new CellPos(4, 0, 0), new WorldPosition(0.25, 0.25, 0.25), Vector3.UnitX);
        }

        public void SetTerrainTarget(CellPos solid, WorldPosition origin, Vector3 dir)
        {
            Client.SetTarget(new ShaperTarget(solid, InAir: false,
                Ray: new AimRay(origin, Vector3.Normalize(dir), Solid: solid, Outside: new(solid.X - 1, solid.Y, solid.Z)),
                Kind: ShaperTargetKind.Terrain));
        }

        public void AnswerSample(uint id, byte material, string name, uint icon = 88, string category = "Ground", CellPos cell = default)
        {
            var data = new ShaperArgs()
                .Set(BrushSampleKeys.Material, material)
                .Set(BrushSampleKeys.Name, name)
                .Set(BrushSampleKeys.Category, category)
                .Set(BrushSampleKeys.Cell, cell);
            if (icon > 0) data.Set(BrushSampleKeys.Icon, icon);
            Client.OnResult(new ShaperResult(id, BrushSampleKeys.OperationId, true, 0, 0, $"Sampled {name} for Paint.", data));
        }

        public void RefuseSample(uint id, RefusalCode code, string text) =>
            Client.OnRefusal(new ShaperRefusal(id, BrushSampleKeys.OperationId, code, text));

        public void Tick() => Client.TickMode();

        public void Dispose() => Client.Dispose();
    }

    private sealed class FakeFeatureTool : IShaperClientFeature, IShaperTool
    {
        public bool Active { get; set; }
        public int DeselectCalls { get; private set; }
        public IShaperTool? ArmedTool => Active ? this : null;
        public string Name => "Props Hammer";
        public string ClickHint => "place prop";
        public void Primary(ShaperToolClick click) { }
        public void Deselect() { DeselectCalls++; Active = false; }
        public void Disarm() => Active = false;
        public void Dispose() { }
    }

    private sealed class FakePlanViewSource : IShaperClientFeature, IShaperTargetSource
    {
        public bool Active { get; set; }
        public bool DrawsOwnMarker { get; set; } = true;
        public ShaperTarget? NextTarget { get; set; }
        public ShaperTargetFrame LastFrame { get; private set; }
        public int ReadCalls { get; private set; }
        public ShaperTarget? Read(in ShaperTargetFrame frame)
        {
            ReadCalls++;
            LastFrame = frame;
            return NextTarget;
        }
        public void Dispose() { }
    }

    private sealed class FaultingTargetSource : IShaperClientFeature, IShaperTargetSource
    {
        public bool ThrowOnActive { get; set; }
        public bool ThrowOnRead { get; set; }
        public bool Active => ThrowOnActive ? throw new InvalidOperationException("active fault") : true;
        public bool DrawsOwnMarker => true;
        public ShaperTarget? Read(in ShaperTargetFrame frame) => ThrowOnRead ? throw new InvalidOperationException("read fault") : null;
        public void Dispose() { }
    }

    // ---- 1. Solid-side slope, stale-air rejection, building blocks & material boundaries ----

    [Fact]
    public async Task Server_samples_solid_side_of_a_terrain_slope_without_writing_or_creating_history()
    {
        var rig = new ServerRig();
        // Solid slope cell at (4, 0, 0) with material 12; adjacent air cell (3, 0, 0) holds stale material byte 99 with Fill=0.
        rig.World.Cells[new(3, 0, 0)] = Voxel.Of(99, 0);
        rig.World.Cells[new(4, 0, 0)] = Voxel.Of(12, 180);

        var args = new ShaperArgs().Set(BrushAim.RayKey, BrushAim.FormatRay(new WorldPosition(0.25, 0.25, 0.25), Vector3.UnitX));
        var outcome = await rig.Submit(BrushSampleKeys.OperationId, args);

        Assert.True(outcome.Ok, outcome.Text);
        Assert.Equal(12, outcome.Data!.GetInt(BrushSampleKeys.Material));
        Assert.Equal("Ground", outcome.Data.Get(BrushSampleKeys.Category));
        Assert.Equal("4,0,0", outcome.Data.Get(BrushSampleKeys.Cell));
        Assert.Empty(rig.World.Written);
        Assert.Empty(rig.World.History(ShaperCaller.OwnerOf(Player)));
        Assert.Empty(rig.World.Loads);
    }

    [Fact]
    public async Task Server_steps_past_isosurface_empty_entry_cell_on_slope_without_sampling_stale_air()
    {
        var rig = new ServerRig();
        // Simulate a sloped isosurface hit whose ray reports hit at x=1.50 (entry cell 3,0,0) while cell (3,0,0) is
        // still air with stale material byte 99 (Fill=0) and the real solid voxel sits immediately inward at (4,0,0).
        rig.World.Cells[new(3, 0, 0)] = Voxel.Of(99, 0);
        rig.World.Cells[new(4, 0, 0)] = Voxel.Of(14, 160);
        rig.World.Solid = c => c == new CellPos(3, 0, 0) || c == new CellPos(4, 0, 0);

        var args = new ShaperArgs().Set(BrushAim.RayKey, BrushAim.FormatRay(new WorldPosition(0.25, 0.25, 0.25), Vector3.UnitX));
        var outcome = await rig.Submit(BrushSampleKeys.OperationId, args);

        Assert.True(outcome.Ok, outcome.Text);
        Assert.Equal(14, outcome.Data!.GetInt(BrushSampleKeys.Material));
        Assert.Equal("4,0,0", outcome.Data.Get(BrushSampleKeys.Cell));

        // If no solid voxel exists behind the stale-air cell, sampling refuses cleanly instead of returning stale material 99.
        rig.World.Cells.Remove(new(4, 0, 0));
        var emptyOutcome = await rig.Submit(BrushSampleKeys.OperationId, args);
        Assert.False(emptyOutcome.Ok);
        Assert.Equal(RefusalCode.Nothing, emptyOutcome.Code);
    }

    [Fact]
    public async Task Server_samples_front_material_at_boundary_between_two_materials_without_piercing()
    {
        var rig = new ServerRig();
        rig.World.Cells[new(4, 0, 0)] = Voxel.Of(12, 255);
        rig.World.Cells[new(5, 0, 0)] = Voxel.Of(22, 255);

        // From the west (-X -> +X): hits material 12 and stops without piercing into 22.
        var westArgs = new ShaperArgs().Set(BrushAim.RayKey, BrushAim.FormatRay(new WorldPosition(0.25, 0.25, 0.25), Vector3.UnitX));
        var west = await rig.Submit(BrushSampleKeys.OperationId, westArgs);
        Assert.True(west.Ok, west.Text);
        Assert.Equal(12, west.Data!.GetInt(BrushSampleKeys.Material));
        Assert.Equal("4,0,0", west.Data.Get(BrushSampleKeys.Cell));

        // From the east (+X -> -X): hits material 22 and stops without piercing into 12.
        var eastArgs = new ShaperArgs().Set(BrushAim.RayKey, BrushAim.FormatRay(new WorldPosition(5.25, 0.25, 0.25), -Vector3.UnitX));
        var east = await rig.Submit(BrushSampleKeys.OperationId, eastArgs);
        Assert.True(east.Ok, east.Text);
        Assert.Equal(22, east.Data!.GetInt(BrushSampleKeys.Material));
        Assert.Equal("5,0,0", east.Data.Get(BrushSampleKeys.Cell));
    }

    [Fact]
    public async Task Server_samples_occupied_unpainted_building_block_and_rejects_unoccupied_stale_block()
    {
        var rig = new ServerRig();
        rig.World.OccupancyFromVoxel = false;
        rig.World.Cells[new(4, 0, 0)] = Voxel.Of(140, 0);
        rig.World.Blocks[new(4, 0, 0)] = true;
        rig.World.Solid = c => c == new CellPos(4, 0, 0);

        var args = new ShaperArgs().Set(BrushAim.RayKey, BrushAim.FormatRay(new WorldPosition(0.25, 0.25, 0.25), Vector3.UnitX));
        var occupied = await rig.Submit(BrushSampleKeys.OperationId, args);
        Assert.True(occupied.Ok, occupied.Text);
        Assert.Equal(140, occupied.Data!.GetInt(BrushSampleKeys.Material));
        Assert.Equal("Blocks", occupied.Data.Get(BrushSampleKeys.Category));

        // Stale building byte on empty air (BlockOccupied == false) must be refused.
        rig.World.Blocks[new(4, 0, 0)] = false;
        var empty = await rig.Submit(BrushSampleKeys.OperationId, args);
        Assert.False(empty.Ok);
        Assert.Equal(RefusalCode.Nothing, empty.Code);
    }

    // ---- 2. Non-terrain prop / entity, unloaded terrain, invalid material & reach ----

    [Fact]
    public async Task Non_terrain_prop_hit_preserves_previous_selection_on_client_and_server()
    {
        var server = new ServerRig();
        server.World.Cells[new(4, 0, 0)] = Voxel.Of(12, 255);
        var serverRes = await server.Submit(BrushSampleKeys.OperationId,
            new ShaperArgs().Set(BrushSampleKeys.HitEntity, "1").Set("at", new CellPos(4, 0, 0)));
        Assert.False(serverRes.Ok);
        Assert.Equal(RefusalCode.Nothing, serverRes.Code);

        // Crosshair hitting a prop/entity marks the target as Entity and never sends a sample request.
        var crosshair = new CrosshairTargetSource(() => new(true, HasEntity: true, new WorldPosition(2.25, 0.25, 0.25), -Vector3.UnitX));
        var frame = new ShaperTargetFrame(ShaperGrid.Default, new RenderCamera(new(0.25, 0.25, 0.25), Quaternion.Identity, MathF.PI / 3), 8, false, true, 1920, 1080);
        var target = crosshair.Read(frame);
        Assert.NotNull(target);
        Assert.Equal(ShaperTargetKind.Entity, target!.Kind);
        Assert.True(target.HitEntity);

        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            using var rig = new ClientRig();
            rig.Panel.SetMaterial(9);
            rig.Panel.Choose("ground", "ground.add");
            rig.Client.SetTarget(target);
            rig.Input.Press(ShaperInput.Middle);
            rig.Input.Release(ShaperInput.Middle);

            Assert.Empty(rig.Transport.Sent);
            Assert.Equal((byte)9, rig.Panel.CurrentMaterial);
            Assert.Equal("ground.add", rig.Panel.CurrentVariant?.Id);
            Assert.Contains(rig.Toasts, t => t is not null && t.Contains("not terrain", StringComparison.OrdinalIgnoreCase));
        });
    }

    [Fact]
    public async Task Unloaded_terrain_invalid_material_and_out_of_reach_refuse_cleanly_without_loading()
    {
        var rig = new ServerRig(admin: false, resolveMaterial: (m, _) => m == 200
            ? new SampleMaterialInfo(false, null, default)
            : new SampleMaterialInfo(true, $"Mat{m}", new ItemId((uint)(100 + m))));
        rig.Permissions.Grant(Player, ShaperNodes.Use);
        rig.Settings.Builder.BrushReachMetres = 10;
        rig.Locator.Positions[Player.Value] = new WorldPosition(0, 0, 0);
        rig.World.Cells[new(4, 0, 0)] = Voxel.Of(12, 255);
        rig.World.Cells[new(40, 0, 0)] = Voxel.Of(15, 255);
        rig.World.Cells[new(6, 0, 0)] = Voxel.Of(200, 255);

        // 1. Ray reports unloaded -> must NOT fall back to at= and must NOT call LoadAsync.
        rig.World.RaysKnown = false;
        var unloadedRay = await rig.Submit(BrushSampleKeys.OperationId,
            new ShaperArgs().Set(BrushAim.RayKey, BrushAim.FormatRay(new(0.25, 0.25, 0.25), Vector3.UnitX)).Set("at", new CellPos(4, 0, 0)));
        Assert.False(unloadedRay.Ok);
        Assert.Equal(RefusalCode.Unavailable, unloadedRay.Code);
        Assert.Empty(rig.World.Loads);

        // 2. Ray hits, but ReadInto reports tile not loaded -> Unavailable, no LoadAsync.
        rig.World.RaysKnown = true;
        rig.World.ReadIntoMisses = new CellBox(4, 0, 0, 1, 1, 1);
        var unloadedCell = await rig.Submit(BrushSampleKeys.OperationId,
            new ShaperArgs().Set(BrushAim.RayKey, BrushAim.FormatRay(new(0.25, 0.25, 0.25), Vector3.UnitX)));
        Assert.False(unloadedCell.Ok);
        Assert.Equal(RefusalCode.Unavailable, unloadedCell.Code);
        Assert.Empty(rig.World.Loads);
        rig.World.ReadIntoMisses = null;

        // 3. Invalid material rejected by voxel catalog -> BadArguments.
        var invalid = await rig.Submit(BrushSampleKeys.OperationId,
            new ShaperArgs().Set("at", new CellPos(6, 0, 0)));
        Assert.False(invalid.Ok);
        Assert.Equal(RefusalCode.BadArguments, invalid.Code);

        // 4. Overhead plan-view camera 40 m above player sampling cell within 10 m reach -> allowed!
        var planViewNear = await rig.Submit(BrushSampleKeys.OperationId,
            new ShaperArgs().Set(BrushAim.RayKey, BrushAim.FormatRay(new(2.25, 40.0, 0.25), -Vector3.UnitY)));
        Assert.True(planViewNear.Ok, planViewNear.Text);
        Assert.Equal(12, planViewNear.Data!.GetInt(BrushSampleKeys.Material));

        // 5. Overhead plan-view camera positioned directly over a distant cell at 20 m (> 10 m reach) -> refused!
        var planViewFar = await rig.Submit(BrushSampleKeys.OperationId,
            new ShaperArgs().Set(BrushAim.RayKey, BrushAim.FormatRay(new(20.25, 40.0, 0.25), -Vector3.UnitY)));
        Assert.False(planViewFar.Ok);
        Assert.Equal(RefusalCode.BadArguments, planViewFar.Code);
    }

    // ---- 3. Survival unlocks & authorization ----

    [Fact]
    public async Task Survival_mode_allows_unlocked_without_stock_and_rejects_locked_unknown_or_unplaceable()
    {
        var rig = new ServerRig(admin: false);
        rig.Permissions.Grant(Player, ShaperNodes.Use);
        rig.Settings.RequireMaterials = true;
        rig.Settings.AdminsBuildFree = true;
        rig.Bank.Items[12] = (new ItemId(501), "Limestone");
        rig.Bank.Items[15] = (new ItemId(502), "Obsidian");
        rig.Bank.Items[18] = (new ItemId(503), "Mystery Rock");
        rig.Bank.Unlocks[12] = true;
        rig.Bank.Unlocks[15] = false;
        rig.Bank.Unlocks[18] = null;

        rig.World.Cells[new(2, 0, 0)] = Voxel.Of(12, 255); // unlocked
        rig.World.Cells[new(3, 0, 0)] = Voxel.Of(15, 255); // locked
        rig.World.Cells[new(4, 0, 0)] = Voxel.Of(18, 255); // unknown unlock
        rig.World.Cells[new(5, 0, 0)] = Voxel.Of(21, 255); // unplaceable (no placing item)

        // Unlocked survival material succeeds even without stock checks or deductions.
        var ok = await rig.Submit(BrushSampleKeys.OperationId, new ShaperArgs().Set("at", new CellPos(2, 0, 0)));
        Assert.True(ok.Ok, ok.Text);
        Assert.Equal(12, ok.Data!.GetInt(BrushSampleKeys.Material));
        Assert.Equal("Limestone", ok.Data.Get(BrushSampleKeys.Name));
        Assert.Equal(501, ok.Data.GetInt(BrushSampleKeys.Icon));
        Assert.Equal(0, rig.Bank.StockChecks);
        Assert.Equal(0, rig.Bank.Charges);

        // Locked survival material is refused cleanly.
        var locked = await rig.Submit(BrushSampleKeys.OperationId, new ShaperArgs().Set("at", new CellPos(3, 0, 0)));
        Assert.False(locked.Ok);
        Assert.Equal(RefusalCode.InsufficientMaterials, locked.Code);
        Assert.Contains("unlocked", locked.Text, StringComparison.OrdinalIgnoreCase);

        // Unknown unlock fails closed.
        var unknown = await rig.Submit(BrushSampleKeys.OperationId, new ShaperArgs().Set("at", new CellPos(4, 0, 0)));
        Assert.False(unknown.Ok);
        Assert.Equal(RefusalCode.InsufficientMaterials, unknown.Code);

        // Unplaceable survival material is refused.
        var unplaceable = await rig.Submit(BrushSampleKeys.OperationId, new ShaperArgs().Set("at", new CellPos(5, 0, 0)));
        Assert.False(unplaceable.Ok);
        Assert.Equal(RefusalCode.InsufficientMaterials, unplaceable.Code);

        // Admin with AdminsBuildFree bypasses survival lock checks.
        rig.Permissions.Grant(Player, ShaperNodes.Admin);
        var adminFree = await rig.Submit(BrushSampleKeys.OperationId, new ShaperArgs().Set("at", new CellPos(3, 0, 0)));
        Assert.True(adminFree.Ok, adminFree.Text);
    }

    [Fact]
    public async Task Missing_authorization_rejects_sample_and_preserves_selection_on_server_and_client()
    {
        var server = new ServerRig(admin: false);
        server.World.Cells[new(2, 0, 0)] = Voxel.Of(12, 255);

        // No shaper.use -> NoPermission.
        var noUse = await server.Submit(BrushSampleKeys.OperationId, new ShaperArgs().Set("at", new CellPos(2, 0, 0)));
        Assert.False(noUse.Ok);
        Assert.Equal(RefusalCode.NoPermission, noUse.Code);

        // Has shaper.use but Brush tab disabled -> TabNotAllowed.
        server.Permissions.Grant(Player, ShaperNodes.Use);
        server.Settings.Builder.Tabs = ["select", "shape"];
        var noBrush = await server.Submit(BrushSampleKeys.OperationId, new ShaperArgs().Set("at", new CellPos(2, 0, 0)));
        Assert.False(noBrush.Ok);
        Assert.Equal(RefusalCode.TabNotAllowed, noBrush.Code);

        // Client with Brush tab missing sends nothing and keeps prior selection intact.
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            using var rig = new ClientRig(grant: NoBrushGrant);
            rig.Panel.SetMaterial(9);
            rig.Input.Press(ShaperInput.Middle);
            rig.Input.Release(ShaperInput.Middle);
            Assert.Empty(rig.Transport.Sent);
            Assert.Equal((byte)9, rig.Panel.CurrentMaterial);
            Assert.Null(rig.Panel.ArmedTool);
        });
    }

    // ---- 4. Cancellation & stale delayed responses ----

    [Fact]
    public void Escape_cancels_pending_sample_without_disarming_and_drops_stale_delayed_reply()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            using var rig = new ClientRig();
            rig.Panel.SetMaterial(9);
            rig.Panel.Choose("ground", "ground.add");
            rig.Tick();

            rig.Input.Press(ShaperInput.Middle);
            rig.Input.Release(ShaperInput.Middle);
            var sent = Assert.Single(rig.Transport.Sent);
            Assert.Equal(BrushSampleKeys.OperationId, sent.Op);
            Assert.True(rig.Client.TerrainSample.Pending);

            rig.Tick();
            Assert.Equal("Cancel sample", rig.Panel.GlanceEscape());

            // Pressing Esc cancels the in-flight sample WITHOUT disarming Raise.
            rig.Input.Press(ShaperInput.Escape);
            rig.Input.Release(ShaperInput.Escape);
            Assert.False(rig.Client.TerrainSample.Pending);
            Assert.Contains(sent.Id, rig.Transport.Canceled);
            Assert.Equal("ground.add", rig.Panel.CurrentVariant?.Id);
            Assert.NotNull(rig.Panel.ArmedTool);

            // Delayed response for the canceled request must be dropped completely.
            rig.AnswerSample(sent.Id, 15, "Clay", 99);
            Assert.Equal((byte)9, rig.Panel.CurrentMaterial);
            Assert.Equal("ground.add", rig.Panel.CurrentVariant?.Id);
            Assert.Null(rig.Client.TerrainSample.Slot.At(rig.Now));
        });
    }

    [Fact]
    public void Superseded_sample_manual_selection_change_tool_switch_and_mode_exit_drop_stale_replies()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            using var rig = new ClientRig();
            rig.Panel.SetMaterial(9);

            // 1. Supersede: sample #1 then sample #2; delayed reply for #1 is ignored, #2 applies.
            rig.Input.Press(ShaperInput.Middle);
            rig.Input.Release(ShaperInput.Middle);
            uint firstId = rig.Transport.Sent[^1].Id;
            rig.Input.Press(ShaperInput.Middle);
            rig.Input.Release(ShaperInput.Middle);
            uint secondId = rig.Transport.Sent[^1].Id;
            Assert.Contains(firstId, rig.Transport.Canceled);

            rig.AnswerSample(firstId, 15, "Clay", 99);
            Assert.Equal((byte)9, rig.Panel.CurrentMaterial); // #1 dropped!
            rig.AnswerSample(secondId, 12, "Limestone", 88);
            Assert.Equal((byte)12, rig.Panel.CurrentMaterial); // #2 applied!
            Assert.Equal("ground.paint", rig.Panel.CurrentVariant?.Id);

            // 2. Manual material change while sample is in flight invalidates the delayed reply.
            rig.Input.Press(ShaperInput.Middle);
            rig.Input.Release(ShaperInput.Middle);
            uint manualId = rig.Transport.Sent[^1].Id;
            rig.Panel.SetMaterial(9);
            rig.AnswerSample(manualId, 15, "Clay", 99);
            Assert.Equal((byte)9, rig.Panel.CurrentMaterial);

            // 3. Tool switch while sample is in flight invalidates the delayed reply.
            rig.Input.Press(ShaperInput.Middle);
            rig.Input.Release(ShaperInput.Middle);
            uint switchId = rig.Transport.Sent[^1].Id;
            rig.Panel.Choose("shapes", "shapes.sphere");
            rig.AnswerSample(switchId, 15, "Clay", 99);
            Assert.Equal("shapes.sphere", rig.Panel.CurrentVariant?.Id);
            Assert.Equal((byte)9, rig.Panel.CurrentMaterial);

            // 4. Leaving Shaper mode while sample is in flight cancels and drops the delayed reply.
            rig.Input.Press(ShaperInput.Middle);
            rig.Input.Release(ShaperInput.Middle);
            uint modeOffId = rig.Transport.Sent[^1].Id;
            rig.Client.SwitchMode(false);
            Assert.Contains(modeOffId, rig.Transport.Canceled);
            rig.AnswerSample(modeOffId, 15, "Clay", 99);
            Assert.Equal((byte)9, rig.Panel.CurrentMaterial);
        });
    }

    // ---- 5. Active material mix protection ----

    [Fact]
    public void Sampling_does_not_silently_replace_active_panel_or_external_brush_mix()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            using var rig = new ClientRig();
            rig.Panel.SetMaterial(9);
            // Create an active mix through ShaperPanel's existing Shift+pick palette path.
            var pickMethod = typeof(ShaperPanel).GetMethod("PickMaterial",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            pickMethod.Invoke(rig.Panel, [(byte)12, true]);
            Assert.True(rig.Panel.HasActiveMix);
            Assert.Equal(2, rig.Panel.CurrentMix.Count);

            rig.Input.Press(ShaperInput.Middle);
            rig.Input.Release(ShaperInput.Middle);
            uint id = Assert.Single(rig.Transport.Sent).Id;
            rig.AnswerSample(id, 15, "Clay", 99);

            // Active mix and material are preserved untouched; notice shows swatch + localized name + mix kept.
            Assert.True(rig.Panel.HasActiveMix);
            Assert.Equal(2, rig.Panel.CurrentMix.Count);
            Assert.Equal((byte)9, rig.Panel.CurrentMaterial);
            Assert.NotNull(rig.Panel.PendingMixSample);
            Assert.Equal((byte)15, rig.Panel.PendingMixSample!.Material);
            Assert.True(rig.Panel.LastTerrainSample!.MixPreserved);
            var banner = rig.Client.TerrainSample.Slot.At(rig.Now);
            Assert.NotNull(banner);
            Assert.True(banner!.Value.Notice.MixPreserved);
            Assert.Contains("Clay", banner.Value.Notice.BannerText);

            // Explicit opt-in replacement clears the mix and arms Paint with Clay.
            var replaced = rig.Panel.ApplyPendingSampleReplacingMix();
            Assert.True(replaced.Applied);
            Assert.False(rig.Panel.HasActiveMix);
            Assert.Equal((byte)15, rig.Panel.CurrentMaterial);
            Assert.Equal("ground.paint", rig.Panel.CurrentVariant?.Id);

            // External //brush with a weighted mix pattern also preserves its mix.
            Assert.True(rig.Panel.ArmTool(new PanelDraft("brush", Parameters: new Dictionary<string, string>
            {
                ["kind"] = "paint",
                ["pattern"] = "9:3,12:1",
                ["radius"] = "4",
                ["strength"] = "1",
            })));
            Assert.True(rig.Panel.HasActiveMix);
            var extOutcome = rig.Panel.ApplyTerrainSample(new TerrainSampleMatch(15, "Clay", "Ground", new(99), default));
            Assert.False(extOutcome.Applied);
            Assert.True(extOutcome.MixPreserved);
            var extTool = Assert.IsType<BrushDabTool>(rig.Panel.ArmedTool);
            Assert.Equal("9:3,12:1", extTool.Settings["pattern"]);
        });
    }

    // ---- 6. Read-only hold safety & release-before-next-paint ----

    [Fact]
    public void Holding_sample_never_dabs_stops_active_paint_and_requires_release_before_next_paint()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            using var rig = new ClientRig();
            rig.Panel.SetMaterial(9);
            rig.Panel.Choose("ground", "ground.paint");
            rig.Tick();

            // Start a held Paint stroke first.
            rig.Input.Press(ShaperInput.Left);
            Assert.Equal("brush", Assert.Single(rig.Transport.Sent).Op);
            rig.Client.OnResult(new ShaperResult(rig.Transport.Sent[0].Id, "brush", true, 1, 1, "Painted", new ShaperArgs()));

            // Pressing and holding Sample stops the active paint stroke (sends stroke.end=1) and sends one sample request.
            rig.Input.Press(ShaperInput.Middle);
            Assert.Contains(rig.Transport.Sent, r => r.Op == "brush" && r.Args.Get(BrushAim.EndKey) == "1");
            var sampleReq = Assert.Single(rig.Transport.Sent, r => r.Op == BrushSampleKeys.OperationId);

            // Repeated key-downs while held do nothing.
            rig.Input.Press(ShaperInput.Middle, repeat: true);
            rig.Input.Press(ShaperInput.Middle, repeat: true);
            Assert.Single(rig.Transport.Sent, r => r.Op == BrushSampleKeys.OperationId);

            // Even after the server answers while sample is STILL held, Paint is armed with the new material but left click
            // MUST remain blocked until the sample key is released.
            rig.AnswerSample(sampleReq.Id, 12, "Limestone", 88);
            Assert.Equal((byte)12, rig.Panel.CurrentMaterial);
            Assert.True(rig.Client.TerrainSample.Holding);
            int beforeBlockedClick = rig.Transport.Sent.Count;
            rig.Input.Press(ShaperInput.Left);
            rig.Input.Release(ShaperInput.Left);
            Assert.Equal(beforeBlockedClick, rig.Transport.Sent.Count);

            // Releasing the sample key unlocks the next Paint gesture.
            rig.Input.Release(ShaperInput.Middle);
            Assert.False(rig.Client.TerrainSample.Holding);
            rig.Input.Press(ShaperInput.Left);
            rig.Input.Release(ShaperInput.Left);
            var nextDab = rig.Transport.Sent[^1];
            Assert.Equal("brush", nextDab.Op);
            Assert.Equal("paint", nextDab.Args.Get("kind"));
            Assert.Equal("12", nextDab.Args.Get("material"));
        });
    }

    [Fact]
    public void Held_shaper_brush_item_samples_into_paint_protects_mix_and_blocks_paint_while_held()
    {
        var inputs = new BrushControllerTests.FakeInputs();
        var session = new PanelSessionTests.Session();
        var board = new ShaperHintBoard();
        var saved = new List<BrushPreset>();
        var toasts = new List<string?>();
        long now = 1_000;
        var sampleBinding = KeyChord.Parse("MouseMiddle");
        var target = new ShaperTarget(new CellPos(4, 0, 0), false,
            new AimRay(new(0.25, 0.25, 0.25), Vector3.UnitX, Solid: new(4, 0, 0), Outside: new(3, 0, 0)),
            ShaperTargetKind.Terrain);

        BrushController? controller = null;
        var sample = new TerrainSampleController(
            session,
            () => target,
            () => false,
            () => controller?.Active == true,
            () => controller?.SampleContextToken,
            (match, _) => controller!.ApplySampledMaterial(match),
            () => controller?.StopHold(),
            toasts.Add,
            clock: () => now);

        controller = new BrushController(
            () => true,
            () => true,
            session,
            () => target.ToToolClick(),
            new BrushPreset("dig", 6, 0.5, "smooth"),
            t => toasts.Add(t),
            saved.Add,
            _ => { },
            inputs,
            board,
            a => a(),
            () => now,
            sampleKey: () => sampleBinding,
            onSampleKey: (down, repeat) => { if (down) sample.KeyDown(forHeldBrush: true, repeat); else sample.KeyUp(); },
            sampleBlocksPaint: () => sample.BlocksPaint,
            onPaintStart: () => { if (sample.Pending) sample.Cancel(showToast: false); });

        using (controller)
        {
            controller.Tick();
            Assert.Contains(KeyChord.Parse("MouseMiddle"), inputs.Begun[^1].Chords);
            Assert.Contains(board.Top!.Hints, h => h.Key == "MouseMiddle");

            // Hold sample key: sends brush.sample, blocks paint until released.
            inputs.Key(ShaperInput.Middle, down: true);
            var req = Assert.Single(session.Sent);
            Assert.Equal(BrushSampleKeys.OperationId, req.Op);
            inputs.Key(ShaperInput.Left, down: true);
            Assert.Single(session.Sent); // left-click blocked while sample held

            // Reply updates held brush to Paint with sampled material 12 while keeping size 6 / strength 0.5 / edge smooth.
            sample.HandleResult(new ShaperResult(req.Id, BrushSampleKeys.OperationId, true, 0, 0, "Sampled Limestone.",
                new ShaperArgs().Set(BrushSampleKeys.Material, 12).Set(BrushSampleKeys.Name, "Limestone").Set(BrushSampleKeys.Icon, 88)));
            Assert.Equal("paint", controller.Preset.Kind);
            Assert.Equal("12", controller.Preset.Pattern);
            Assert.Equal(6, controller.Preset.Size);
            Assert.Equal(0.5, controller.Preset.Strength);
            Assert.Equal("smooth", controller.Preset.Falloff);

            // Release sample -> next left click paints with material 12.
            inputs.Key(ShaperInput.Middle, down: false);
            inputs.Key(ShaperInput.Left, down: true);
            inputs.Key(ShaperInput.Left, down: false);
            Assert.Equal(2, session.Sent.Count);
            Assert.Equal("brush", session.Sent[1].Op);
            Assert.Equal("paint", session.Sent[1].Args.Get("kind"));
            Assert.Equal("12", session.Sent[1].Args.Get("pattern"));

            // Active mix on held brush is preserved rather than overwritten silently.
            controller.Use(new BrushPreset("paint", 6, 0.5, "smooth", Pattern: "9:2,12:1"));
            var mixOutcome = controller.ApplySampledMaterial(new TerrainSampleMatch(15, "Clay", "Ground", new(99), default));
            Assert.False(mixOutcome.Applied);
            Assert.True(mixOutcome.MixPreserved);
            Assert.Equal("9:2,12:1", controller.Preset.Pattern);
        }
    }

    [Theory]
    [InlineData("Kalkstein", "Kalkstein")]
    [InlineData(null, "Limestone")] // the game's texts aren't there yet: the server's name
    [InlineData(" ", "Limestone")]
    public void A_sampled_material_has_the_name_this_player_knows_it_by(string? own, string shown)
    {
        var session = new PanelSessionTests.Session();
        var target = new ShaperTarget(new CellPos(4, 0, 0), false,
            new AimRay(new(0.25, 0.25, 0.25), Vector3.UnitX, Solid: new(4, 0, 0), Outside: new(3, 0, 0)),
            ShaperTargetKind.Terrain);
        var got = new List<TerrainSampleMatch>();
        var sample = new TerrainSampleController(
            session, () => target, () => true, () => false, () => null,
            (match, _) => { got.Add(match); return new TerrainSampleOutcome(true, false, null); },
            () => { }, _ => { }, clock: () => 1_000,
            itemName: id => { Assert.Equal(new ItemId(88), id); return own; });

        sample.KeyDown(forHeldBrush: false, repeat: false);
        sample.HandleResult(new ShaperResult(Assert.Single(session.Sent).Id, BrushSampleKeys.OperationId, true, 0, 0, "Sampled Limestone.",
            new ShaperArgs().Set(BrushSampleKeys.Material, 12).Set(BrushSampleKeys.Name, "Limestone").Set(BrushSampleKeys.Icon, 88)));

        Assert.Equal(shown, Assert.Single(got).Name);
    }

    // ---- 7. Rebinding ----

    [Fact]
    public void Rebinding_terrain_sample_supports_chords_mouse_buttons_wheel_and_none()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            using var rig = new ClientRig();
            rig.Client.Shortcuts.Register();
            var binding = Assert.IsType<KeyBinding>(KeyBindings.Find("kiln-shaper.tool.sample"));
            Assert.Equal(KeyChord.Parse("MouseMiddle"), binding.Key);
            Assert.DoesNotContain("shortcuts.", binding.Description);

            rig.Panel.Choose("ground", "ground.paint");
            rig.Tick();
            Assert.Contains(rig.Hints.Top!.Hints, h => h.Key == "MouseMiddle");

            // 1. Rebind to Shift+F: modifier released before key still clears the hold latch cleanly.
            Assert.True(KeyBindings.Rebind(binding.Id, "Shift+F"));
            rig.Tick();
            Assert.Contains(KeyChord.Parse("Shift+F"), rig.Input.Options.Chords);
            Assert.DoesNotContain(ShaperInput.Middle, rig.Input.Options.Keys);
            Assert.Contains(rig.Hints.Top!.Hints, h => h.Key == "Shift+F");

            rig.Input.Press(0x46, KeyMods.Shift);
            Assert.True(rig.Client.TerrainSample.Holding);
            Assert.Single(rig.Transport.Sent, r => r.Op == BrushSampleKeys.OperationId);
            rig.Input.Release(0x46); // released with Mods.None after Shift came up first
            Assert.False(rig.Client.TerrainSample.Holding);

            // 2. Rebind to Mouse4 (0x05).
            Assert.True(KeyBindings.Rebind(binding.Id, "Mouse4"));
            rig.Tick();
            Assert.Contains(KeyChord.Parse("Mouse4"), rig.Input.Options.Chords);
            rig.Input.Press(0x05);
            Assert.True(rig.Client.TerrainSample.Holding);
            rig.Input.Release(0x05);
            Assert.False(rig.Client.TerrainSample.Holding);
            Assert.Equal(2, rig.Transport.Sent.Count(r => r.Op == BrushSampleKeys.OperationId));

            // 3. Rebind to Shift+Alt+WheelUp (non-colliding wheel chord): wheel notch samples and releases in one tap.
            Assert.True(KeyBindings.Rebind(binding.Id, "Shift+Alt+WheelUp"));
            rig.Tick();
            rig.Input.Wheel(1, KeyMods.Shift | KeyMods.Alt);
            Assert.False(rig.Client.TerrainSample.Holding);
            Assert.Equal(3, rig.Transport.Sent.Count(r => r.Op == BrushSampleKeys.OperationId));

            // 4. Rebind to None: hidden from brush hints and no key taken.
            Assert.True(KeyBindings.Rebind(binding.Id, "None"));
            rig.Tick();
            Assert.DoesNotContain(rig.Hints.Top!.Hints, h => h.Label == TerrainSampleText.HintLabel());
        });
    }

    // ---- 8. Transitions across tools ----

    [Fact]
    public void Sampling_transitions_cleanly_across_select_brushes_shapes_fill_water_air_and_feature_tools()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            using var rig = new ClientRig();
            var feature = new FakeFeatureTool();
            rig.Features.Add(feature);

            void SampleMaterial(byte mat, string name, uint icon)
            {
                rig.Input.Press(ShaperInput.Middle);
                rig.Input.Release(ShaperInput.Middle);
                var req = rig.Transport.Sent[^1];
                Assert.Equal(BrushSampleKeys.OperationId, req.Op);
                rig.AnswerSample(req.Id, mat, name, icon);
            }

            // From Select -> Paint with Limestone.
            Assert.Null(rig.Panel.ArmedTool);
            SampleMaterial(12, "Limestone", 88);
            Assert.Equal("ground.paint", rig.Panel.CurrentVariant?.Id);
            Assert.Equal((byte)12, rig.Panel.CurrentMaterial);
            Assert.IsType<BrushDabTool>(rig.Panel.ArmedTool);

            // Raise keeps the mouse and what the wheel set, and takes the material.
            rig.Panel.Choose("ground", "ground.add");
            var raiseTool = Assert.IsType<BrushDabTool>(rig.Panel.ArmedTool);
            Assert.True(raiseTool.TryWheel(3, KeyMods.Shift, vertical: false)); // radius 4 -> 7
            Assert.True(raiseTool.TryWheel(-8, KeyMods.Alt, vertical: false));  // strength 100% -> 60%
            SampleMaterial(15, "Clay", 99);
            var raise = Assert.IsType<BrushDabTool>(rig.Panel.ArmedTool);
            Assert.Equal("ground.add", rig.Panel.CurrentVariant?.Id);
            Assert.Equal("add", raise.Settings["kind"]);
            Assert.Equal("15", raise.Settings["material"]);
            Assert.Equal("7", raise.Settings["radius"]);
            Assert.Equal("0.6", raise.Settings["strength"]);

            // Fill stays the tool, and Air or Water makes room for the material.
            rig.Panel.Choose("fill", "fill.set");
            rig.Panel.PickAir();
            Assert.True(rig.Panel.AirChosen);
            SampleMaterial(9, "Stone", 77);
            Assert.False(rig.Panel.AirChosen);
            Assert.Equal("fill.set", rig.Panel.CurrentVariant?.Id);
            Assert.Equal((byte)9, rig.Panel.CurrentMaterial);

            rig.Panel.Choose("fill", "fill.set");
            rig.Panel.PickWater();
            Assert.True(rig.Panel.WaterChosen);
            SampleMaterial(12, "Limestone", 88);
            Assert.False(rig.Panel.WaterChosen);
            Assert.Equal("fill.set", rig.Panel.CurrentVariant?.Id);
            Assert.Equal((byte)12, rig.Panel.CurrentMaterial);

            // A Ball whose preview stands: the preview goes, the Ball stays in hand with the new material.
            rig.Panel.Choose("shapes", "shapes.sphere");
            Assert.True(rig.Panel.Stage(new PanelDraft("sphere")));
            Assert.True(rig.Panel.HasPreview);
            SampleMaterial(15, "Clay", 99);
            Assert.False(rig.Panel.HasPreview);
            Assert.Equal("shapes.sphere", rig.Panel.CurrentVariant?.Id);
            Assert.NotNull(rig.Panel.ArmedTool);
            Assert.Equal((byte)15, rig.Panel.CurrentMaterial);

            // From external //brush add -> updates external brush into Paint with sampled material.
            Assert.True(rig.Panel.ArmTool(new PanelDraft("brush", Parameters: new Dictionary<string, string>
            {
                ["kind"] = "add",
                ["radius"] = "5",
                ["strength"] = "0.8",
            })));
            SampleMaterial(15, "Clay", 99);
            var extPaint = Assert.IsType<BrushDabTool>(rig.Panel.ArmedTool);
            Assert.Equal("Paint", extPaint.Name);
            Assert.Equal("paint", extPaint.Settings["kind"]);
            Assert.Equal("15", extPaint.Settings["material"]);
            Assert.Equal("5", extPaint.Settings["radius"]);

            // From a client feature tool (e.g. Props/Curve) -> deselects feature and arms Paint.
            rig.Panel.Disarm();
            int beforeDeselect = feature.DeselectCalls;
            feature.Active = true;
            SampleMaterial(12, "Limestone", 88);
            Assert.Equal(beforeDeselect + 1, feature.DeselectCalls);
            Assert.False(feature.Active);
            Assert.Equal("ground.paint", rig.Panel.CurrentVariant?.Id);
        });
    }

    [Fact]
    public void Middle_click_with_Replace_or_Swap_in_hand_fills_Change_first_and_Into_after()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            using var rig = new ClientRig();
            string? Change() => rig.Panel.DraftFor(rig.Panel.CurrentVariant!).Parameters!.GetValueOrDefault(ShaperToolIds.From);
            foreach (var (job, id) in new[] { ("fill", "fill.replace"), ("ground", "ground.replace") })
            {
                Assert.True(rig.Panel.Choose(job, id));
                Sample(rig, 15, "Clay", 99);
                Assert.Equal(id, rig.Panel.CurrentVariant?.Id);
                Assert.Equal("15", Change());
                Assert.NotEqual((byte)15, rig.Panel.CurrentMaterial);
                Assert.EndsWith(ShaperLocale.Get("panel.material.change") + ": Clay", rig.Toasts[^1]);
                Sample(rig, 12, "Limestone", 88);
                Assert.Equal(("15", (byte)12), (Change(), rig.Panel.CurrentMaterial));
                Assert.EndsWith(ShaperLocale.Get("panel.material.into") + ": Limestone", rig.Toasts[^1]);
                // the third begins again
                Sample(rig, 9, "Stone", 77);
                Assert.Equal(("9", (byte)12), (Change(), rig.Panel.CurrentMaterial));
            }
        });
    }

    [Fact]
    public void Replacing_the_mix_keeps_the_tool_in_hand_when_it_uses_a_material()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            using var rig = new ClientRig();
            rig.Panel.SetMaterial(9);
            Assert.True(rig.Panel.Choose("ground", "ground.add"));
            typeof(ShaperPanel).GetMethod("PickMaterial", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(rig.Panel, [(byte)12, true]);
            Sample(rig, 15, "Clay", 99);
            Assert.True(rig.Panel.HasActiveMix); // a mix never goes without asking
            Assert.True(rig.Panel.ApplyPendingSampleReplacingMix().Applied);
            Assert.False(rig.Panel.HasActiveMix);
            Assert.Equal("ground.add", rig.Panel.CurrentVariant?.Id);
            Assert.Equal("15", Assert.IsType<BrushDabTool>(rig.Panel.ArmedTool).Settings["material"]);
        });
    }

    // ---- 9. Clean #35 Plan View target seam (IShaperTargetSource) ----

    [Fact]
    public void Plan_view_target_source_drives_sampling_and_paint_rays_without_crosshair_fallback()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            using var rig = new ClientRig();
            var planView = new FakePlanViewSource { Active = true, DrawsOwnMarker = true };
            rig.Features.Add(planView);

            var overheadOrigin = new WorldPosition(12.25, 36.0, -4.75);
            var pickDir = Vector3.Normalize(new Vector3(0.1f, -1.0f, 0.05f));
            planView.NextTarget = new ShaperTarget(new CellPos(24, 0, -9), InAir: false,
                Ray: new AimRay(overheadOrigin, pickDir, Solid: new CellPos(24, 0, -9), Outside: new CellPos(24, 1, -9)),
                Kind: ShaperTargetKind.Terrain,
                DrawsOwnMarker: true);

            var cam = new RenderCamera(new(0, 2, 0), Quaternion.Identity, MathF.PI / 3, 0.1f, 4);
            var read = rig.Client.ReadTarget(ShaperGrid.Default, cam, playHudShown: true, width: 1920, height: 1080);
            Assert.NotNull(read);
            Assert.True(read!.DrawsOwnMarker);
            Assert.Equal(new CellPos(24, 0, -9), read.Cell);
            Assert.Equal(1, planView.ReadCalls);

            rig.Client.SetTarget(read);
            Assert.Same(read, rig.Client.Target);
            Assert.Equal(new CellPos(24, 0, -9), rig.Client.Aim);

            // Sample through plan view target -> sends overhead pick ray!
            rig.Input.Press(ShaperInput.Middle);
            rig.Input.Release(ShaperInput.Middle);
            var sampleReq = Assert.Single(rig.Transport.Sent);
            Assert.Equal(BrushSampleKeys.OperationId, sampleReq.Op);
            Assert.True(BrushAim.TryParseRay(sampleReq.Args.Get(BrushAim.RayKey), out var sentOrigin, out var sentDir));
            Assert.Equal(overheadOrigin.Y, sentOrigin.Y, precision: 2);
            Assert.True(Vector3.Dot(sentDir, pickDir) > 0.999f);

            // Apply sample -> next Paint click uses the exact same plan view pick ray.
            rig.AnswerSample(sampleReq.Id, 12, "Limestone", 88);
            rig.Input.Press(ShaperInput.Left);
            rig.Input.Release(ShaperInput.Left);
            var paintReq = rig.Transport.Sent[^1];
            Assert.Equal("brush", paintReq.Op);
            Assert.Equal("paint", paintReq.Args.Get("kind"));
            Assert.Equal("12", paintReq.Args.Get("material"));
            Assert.True(BrushAim.TryParseRay(paintReq.Args.Get(BrushAim.RayKey), out var paintOrigin, out _));
            Assert.Equal(overheadOrigin.Y, paintOrigin.Y, precision: 2);

            // When plan view reports Unavailable (e.g. cursor outside viewport), it does NOT fall back to crosshair.
            planView.NextTarget = ShaperTarget.Unavailable("Move the cursor over the world.", drawsOwnMarker: true);
            var unavailable = rig.Client.ReadTarget(ShaperGrid.Default, cam);
            rig.Client.SetTarget(unavailable);
            Assert.Null(rig.Client.Aim);
            int before = rig.Transport.Sent.Count;
            rig.Input.Press(ShaperInput.Middle);
            rig.Input.Release(ShaperInput.Middle);
            Assert.Equal(before, rig.Transport.Sent.Count);
            Assert.Contains("Move the cursor over the world.", rig.Toasts);
        });
    }

    // ---- 10. Grouped held Paint stroke history verification (+ real documented exceptions) ----

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Sample_then_held_paint_stroke_undoes_and_redoes_as_one_group(bool patchCells, bool survival)
    {
        var rig = new ServerRig(admin: !survival);
        rig.World.PatchCells = patchCells;
        if (survival)
        {
            rig.Permissions.Grant(Player, ShaperNodes.Use);
            rig.Settings.RequireMaterials = true;
            rig.Bank.Items[12] = (new ItemId(501), "Limestone");
            rig.Bank.Unlocks[12] = true;
        }
        // Build a 2D patch of material 5 plus one source voxel of material 12 to sample.
        for (int x = 0; x <= 10; x++)
        for (int z = -2; z <= 2; z++)
            rig.World.Cells[new(x, 0, z)] = Voxel.Of(5, 255);
        rig.World.Cells[new(-4, 0, 0)] = Voxel.Of(12, 255);

        string owner = ShaperCaller.OwnerOf(Player);
        Dictionary<CellPos, Voxel> Snapshot() => rig.World.Cells.Where(c => c.Value.Raw != 0).ToDictionary();
        var before = Snapshot();

        // Step 1: Sample material 12 (read-only, 0 history entries, 0 charges).
        var sampled = await rig.Submit(BrushSampleKeys.OperationId, new ShaperArgs().Set("at", new CellPos(-4, 0, 0)));
        Assert.True(sampled.Ok, sampled.Text);
        int mat = sampled.Data!.GetInt(BrushSampleKeys.Material);
        Assert.Equal(12, mat);
        Assert.Empty(rig.World.History(owner));
        Assert.Equal(0, rig.Bank.Charges);

        // Step 2: One held Paint stroke (4 dabs sharing stroke=42) followed by release (stroke.end=1).
        foreach (int x in new[] { 1, 3, 5, 7 })
        {
            var dab = await rig.Run("brush", RequestFlags.None, "kind=paint", $"at={x},0,0", "size=1", "strength=1", $"material={mat}", "stroke=42");
            Assert.True(dab.Ok, dab.Text);
        }
        Assert.Single(rig.World.Groups);
        Assert.True((await rig.Run("brush", RequestFlags.None, "stroke.end=1", "stroke=42")).Ok);

        var after = Snapshot();
        Assert.NotEqual(before, after);
        Assert.Equal(12, after[new(1, 0, 0)].Material);
        Assert.Equal(12, after[new(7, 0, 0)].Material);
        var entry = Assert.Single(rig.World.History(owner));
        Assert.Equal("Paint", entry.Label);

        // Step 3: Where undo is enabled, one undo restores all 4 dabs at once and one redo reapplies them.
        // Survival material costs intentionally disable undo/redo while still grouping the stroke into one transaction.
        var undone = await rig.Run("undo");
        if (survival)
        {
            Assert.False(undone.Ok);
            Assert.Contains("survival", undone.Text, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            Assert.True(undone.Ok, undone.Text);
            Assert.Equal(before, Snapshot());
            Assert.Empty(rig.World.History(owner));

            var redone = await rig.Run("redo");
            Assert.True(redone.Ok, redone.Text);
            Assert.Equal(after, Snapshot());
        }
    }

    [Fact]
    public async Task Grouped_brush_history_real_exceptions_match_documentation()
    {
        var rig = new ServerRig();
        for (int x = 0; x <= 8; x++)
            rig.World.Cells[new(x, 0, 0)] = Voxel.Of(5, 255);
        string owner = ShaperCaller.OwnerOf(Player);

        // Exception 1: typed //brush ... at=x,y,z without a stroke id creates one undo entry per dab.
        Assert.True((await rig.Run("brush", RequestFlags.None, "kind=paint", "at=1,0,0", "size=0", "material=12")).Ok);
        Assert.True((await rig.Run("brush", RequestFlags.None, "kind=paint", "at=3,0,0", "size=0", "material=12")).Ok);
        Assert.Equal(2, rig.World.History(owner).Count);

        // Exception 2: changing Kept/Temporary mid-stroke splits into a new undo entry.
        Assert.True((await rig.Run("brush", RequestFlags.None, "kind=paint", "at=5,0,0", "size=0", "material=12", "stroke=77")).Ok);
        Assert.True((await rig.Run("brush", RequestFlags.Temporary, "kind=paint", "at=7,0,0", "size=0", "material=12", "stroke=77")).Ok);
        Assert.True((await rig.Run("brush", RequestFlags.None, "stroke.end=1", "stroke=77")).Ok);
        Assert.Equal(4, rig.World.History(owner).Count);
    }

    // ---- 11. Localized UI, swatch colors, banner layout & Korean placeholder parity ----

    [Fact]
    public void Swatch_layout_and_localized_english_and_korean_sample_texts_are_consistent()
    {
        // Swatch preserves custom catalog color, replaces generic placeholder with deterministic non-generic swatch.
        var custom = new Color(180, 90, 40, 255);
        Assert.Equal(custom, TerrainSampleHud.SwatchFor(12, custom));
        var generic = new Color(155, 170, 160, 180);
        var terrainSwatch = TerrainSampleHud.SwatchFor(12, generic);
        var blockSwatch = TerrainSampleHud.SwatchFor(140, generic);
        Assert.NotEqual(generic, terrainSwatch);
        Assert.NotEqual(generic, blockSwatch);
        Assert.Equal((byte)255, terrainSwatch.A);

        // Banner layout stays inside viewport and clears the toast row when a toast is showing.
        var withoutToast = TerrainSampleHud.LayBanner(1920, 1, 180, toastShowing: false);
        var withToast = TerrainSampleHud.LayBanner(1920, 1, 180, toastShowing: true);
        Assert.True(withToast.Box.Y0 > withoutToast.Box.Y0);
        Assert.True(withoutToast.Swatch.X1 < withoutToast.Text.X0);
        var narrow = TerrainSampleHud.LayBanner(240, 1, 500, toastShowing: false);
        Assert.True(narrow.Box.X0 >= 0 && narrow.Box.X1 <= 240);

        // Verify full English & Korean locale tables and exact placeholder parity.
        const string enJson = """
        {
          "hints": {
            "sample": "Sample",
            "escape": {
              "cancel_sample": "Cancel sample",
              "short": { "cancel_sample": "Cancel" }
            }
          },
          "shortcuts": { "sample": "Sample terrain material into Paint" },
          "toasts": { "escape": { "sample_canceled": "Sample canceled" } },
          "ops": {
            "brush_sample": {
              "name": "Sample terrain",
              "usage": "brush.sample [ray=x,y,z,dx,dy,dz | at=x,y,z]"
            }
          },
          "sample": {
            "no_hit": "Aim at terrain or a building block to sample its material.",
            "not_terrain": "That's an object, not terrain. Previous selection kept.",
            "unloaded": "That area isn't loaded yet. Move closer and try again.",
            "invalid_material": "That terrain material (#{0}) can't be painted. Previous selection kept.",
            "no_permission": "Your group can't use brushes to sample terrain here.",
            "sampled": "Sampled {0} for Paint.",
            "banner": "Paint · {0}",
            "mix_kept": "Sampled {0} — active mix kept. Clear the mix to paint with it.",
            "mix_kept_banner": "{0} · mix kept",
            "replace_mix": "Replace mix with {0}",
            "panel_hint": "{0}: sample terrain material into Paint."
          }
        }
        """;

        const string koJson = """
        {
          "hints": {
            "sample": "추출",
            "escape": {
              "cancel_sample": "재질 추출 취소",
              "short": { "cancel_sample": "취소" }
            }
          },
          "shortcuts": { "sample": "지형 재질을 페인트로 추출" },
          "toasts": { "escape": { "sample_canceled": "재질 추출 취소됨" } },
          "ops": {
            "brush_sample": {
              "name": "지형 재질 추출",
              "usage": "brush.sample [ray=x,y,z,dx,dy,dz | at=x,y,z]"
            }
          },
          "sample": {
            "no_hit": "재질을 추출하려면 지형이나 건축 블록을 조준하세요.",
            "not_terrain": "지형이 아닌 물체입니다. 이전 선택을 유지합니다.",
            "unloaded": "해당 구역이 아직 불러와지지 않았습니다. 가까이 가서 다시 시도하세요.",
            "invalid_material": "해당 지형 재질(#{0})은 페인트로 칠할 수 없습니다. 이전 선택을 유지합니다.",
            "no_permission": "현재 권한 그룹에서는 브러시 지형 추출을 사용할 수 없습니다.",
            "sampled": "페인트 재질로 {0} 추출됨.",
            "banner": "페인트 · {0}",
            "mix_kept": "{0} 추출됨 — 현재 재질 혼합을 유지했습니다. 이 재질로 칠하려면 혼합을 비우세요.",
            "mix_kept_banner": "{0} · 혼합 유지됨",
            "replace_mix": "혼합을 {0}(으)로 바꾸기",
            "panel_hint": "{0}: 지형 재질을 페인트로 추출합니다."
          }
        }
        """;

        var enTable = JsonLocale.Parse(enJson);
        var koTable = JsonLocale.Parse(koJson);
        Assert.Empty(LocaleGuardTests.PlaceholderFaults("ko", enTable, koTable));
        Assert.Empty(LocaleGuardTests.Repeated(enJson));
        Assert.Empty(LocaleGuardTests.Repeated(koJson));

        var locale = JsonLocale.FromJson("ko-kr", ("en", enJson), ("ko", koJson));
        using (ShaperLocale.Scope(locale))
        {
            var op = new BrushSampleOperation();
            Assert.Equal("지형 재질 추출", OperationText.Name(op, "ko-kr"));
            Assert.Equal(op.DisplayName, OperationText.Name(op, "en"));
            Assert.Equal("추출", TerrainSampleText.HintLabel());
            Assert.Equal("재질 추출 취소됨", ShaperEscape.Done(EscapeStep.CancelSample));
            var notice = new SampledMaterialNotice(12, "석회암", terrainSwatch, new(88), MixPreserved: false);
            Assert.Equal("페인트 · 석회암", notice.BannerText);
            Assert.Equal("페인트 재질로 석회암 추출됨.", notice.FeedbackText);
            var mixNotice = notice with { MixPreserved = true };
            Assert.Equal("석회암 · 혼합 유지됨", mixNotice.BannerText);
            Assert.Contains("혼합", mixNotice.FeedbackText);
        }
    }

    // ---- 12. Review regression cases ----

    [Theory]
    [InlineData("NotLoaded", true)]
    [InlineData("OutOfGrid", true)]
    [InlineData("WorldNotReady", true)]
    [InlineData("BudgetExceeded", false)]
    [InlineData("FrameBudget", false)]
    [InlineData("InvalidHit", false)]
    public async Task Server_handles_real_Kiln_VoxelRayResult_PascalCase_reasons_without_at_fallback(string reason, bool expectUnloadedText)
    {
        var rig = new ServerRig();
        rig.World.Cells[new(4, 0, 0)] = Voxel.Of(12, 255);
        rig.WrappedWorld.OnCastRay = (_, _) => ShaperRayAnswer.Unknown(reason);

        var outcome = await rig.Submit(BrushSampleKeys.OperationId,
            new ShaperArgs()
                .Set(BrushAim.RayKey, BrushAim.FormatRay(new(0.25, 0.25, 0.25), Vector3.UnitX))
                .Set("at", new CellPos(4, 0, 0)));

        Assert.False(outcome.Ok);
        Assert.Equal(RefusalCode.Unavailable, outcome.Code);
        Assert.Empty(rig.WrappedWorld.ReadIntoCalls);
        Assert.Empty(rig.World.Loads);
        if (expectUnloadedText)
            Assert.Contains("loaded", outcome.Text, StringComparison.OrdinalIgnoreCase);

        // When the server genuinely lacks voxel ray casting, at= fallback still works and validates the cell.
        rig.WrappedWorld.OnCastRay = (_, _) => ShaperRayAnswer.Unknown("the server's voxel ray is off");
        var fallback = await rig.Submit(BrushSampleKeys.OperationId,
            new ShaperArgs()
                .Set(BrushAim.RayKey, BrushAim.FormatRay(new(0.25, 0.25, 0.25), Vector3.UnitX))
                .Set("at", new CellPos(4, 0, 0)));
        Assert.True(fallback.Ok, fallback.Text);
        Assert.Equal(12, fallback.Data!.GetInt(BrushSampleKeys.Material));
    }

    [Fact]
    public async Task Server_dda_samples_3d_diagonal_isosurface_slope_grazed_corner_and_never_jumps_air_gap()
    {
        var rig = new ServerRig();
        // 3D diagonal slope: empty entry cell (3,1,3) has stale air (Fill=0); hit sits near its entry corner
        // (1.525, 0.975, 1.525), so stepping 1.0*cellSize along (1,-1,1)/sqrt(3) never exits (3,1,3).
        // Exact 3D DDA exits (3,1,3) into solid neighbor (4,0,4) within Chebyshev distance 1.
        rig.World.Cells[new(3, 1, 3)] = Voxel.Of(99, 0);
        rig.World.Cells[new(4, 0, 4)] = Voxel.Of(19, 175);
        var diagDir = Vector3.Normalize(new Vector3(1, -1, 1));
        rig.WrappedWorld.OnCastRay = (_, _) => ShaperRayAnswer.At(new WorldPosition(1.525, 0.975, 1.525));

        var diag = await rig.Submit(BrushSampleKeys.OperationId,
            new ShaperArgs().Set(BrushAim.RayKey, BrushAim.FormatRay(new WorldPosition(1.0, 1.5, 1.0), diagDir)));
        Assert.True(diag.Ok, diag.Text);
        Assert.Equal(19, diag.Data!.GetInt(BrushSampleKeys.Material));
        Assert.Equal("4,0,4", diag.Data.Get(BrushSampleKeys.Cell));

        // Never jumps across a 1-cell air gap (cell (5,0,0) is 2 cells beyond empty entry (3,0,0)).
        rig.World.Cells.Clear();
        rig.World.Cells[new(3, 0, 0)] = Voxel.Of(99, 0);
        rig.World.Cells[new(5, 0, 0)] = Voxel.Of(22, 255);
        rig.WrappedWorld.OnCastRay = (_, _) => ShaperRayAnswer.At(new WorldPosition(1.5, 0.25, 0.25));
        var airGap = await rig.Submit(BrushSampleKeys.OperationId,
            new ShaperArgs().Set(BrushAim.RayKey, BrushAim.FormatRay(new WorldPosition(0.25, 0.25, 0.25), Vector3.UnitX)));
        Assert.False(airGap.Ok);
        Assert.Equal(RefusalCode.Nothing, airGap.Code);

        // Grazed thin corner: hit is inside solid cell (4,0,0) at y=0.499, so hit + 0.01*cellSize exits into empty (4,1,0).
        rig.World.Cells.Clear();
        rig.World.Cells[new(4, 0, 0)] = Voxel.Of(27, 255);
        var grazeDir = Vector3.Normalize(new Vector3(1, 1, 0));
        rig.WrappedWorld.OnCastRay = (_, _) => ShaperRayAnswer.At(new WorldPosition(2.0, 0.499, 0.25));
        var grazed = await rig.Submit(BrushSampleKeys.OperationId,
            new ShaperArgs().Set(BrushAim.RayKey, BrushAim.FormatRay(new WorldPosition(1.5, 0.0, 0.25), grazeDir)));
        Assert.True(grazed.Ok, grazed.Text);
        Assert.Equal(27, grazed.Data!.GetInt(BrushSampleKeys.Material));
        Assert.Equal("4,0,0", grazed.Data.Get(BrushSampleKeys.Cell));

        // Negative-coordinate 2D 45-degree slope: empty entry cell (-4,-2,-3) -> solid (-5,-3,-3) along (-1,-1,0)/sqrt(2).
        rig.World.Cells.Clear();
        rig.World.Cells[new(-4, -2, -3)] = Voxel.Of(99, 0);
        rig.World.Cells[new(-5, -3, -3)] = Voxel.Of(31, 200);
        var negDiag = Vector3.Normalize(new Vector3(-1, -1, 0));
        rig.WrappedWorld.OnCastRay = (_, _) => ShaperRayAnswer.At(new WorldPosition(-1.525, -0.525, -1.25));
        var negSlope = await rig.Submit(BrushSampleKeys.OperationId,
            new ShaperArgs().Set(BrushAim.RayKey, BrushAim.FormatRay(new WorldPosition(-1.0, 0.0, -1.25), negDiag)));
        Assert.True(negSlope.Ok, negSlope.Text);
        Assert.Equal(31, negSlope.Data!.GetInt(BrushSampleKeys.Material));
        Assert.Equal("-5,-3,-3", negSlope.Data.Get(BrushSampleKeys.Cell));
    }

    [Fact]
    public async Task Server_enforces_reach_before_reading_unloaded_tiles_and_allows_triangle_inequality_plan_view_origin()
    {
        var rig = new ServerRig(admin: false);
        rig.Permissions.Grant(Player, ShaperNodes.Use);
        rig.Settings.Builder.BrushReachMetres = 10;
        rig.Locator.Positions[Player.Value] = new WorldPosition(0, 0, 0);

        // Unloaded cell at 20 m (x=40 -> 20.25 m) must be refused as too far BEFORE calling ReadInto.
        rig.World.ReadIntoMisses = new CellBox(40, 0, 0, 1, 1, 1);
        rig.WrappedWorld.OnCastRay = (_, _) => ShaperRayAnswer.At(new WorldPosition(20.0, 0.25, 0.25));
        var outOfReach = await rig.Submit(BrushSampleKeys.OperationId,
            new ShaperArgs().Set(BrushAim.RayKey, BrushAim.FormatRay(new WorldPosition(0.25, 0.25, 0.25), Vector3.UnitX)));
        Assert.False(outOfReach.Ok);
        Assert.Equal(RefusalCode.BadArguments, outOfReach.Code);
        Assert.Empty(rig.WrappedWorld.ReadIntoCalls);

        // High overhead plan-view camera 60 m above an in-reach cell at 120 m (reach=120 -> origin dist ~134 m <= 120+128).
        rig.Settings.Builder.BrushReachMetres = 120;
        rig.World.ReadIntoMisses = null;
        rig.World.Cells[new(236, 0, 0)] = Voxel.Of(14, 255); // x = 118.25 m <= 120 m
        rig.WrappedWorld.OnCastRay = (_, _) => ShaperRayAnswer.At(new WorldPosition(118.25, 0.5, 0.25));
        var highOverhead = await rig.Submit(BrushSampleKeys.OperationId,
            new ShaperArgs().Set(BrushAim.RayKey, BrushAim.FormatRay(new WorldPosition(118.25, 60.0, 0.25), -Vector3.UnitY)));
        Assert.True(highOverhead.Ok, highOverhead.Text);
        Assert.Equal(14, highOverhead.Data!.GetInt(BrushSampleKeys.Material));
    }

    [Fact]
    public void Crosshair_snap_to_face_without_valid_camera_still_samples_solid_cell_not_air_face()
    {
        var crosshair = new CrosshairTargetSource(() => new(true, HasEntity: false, new WorldPosition(2.0, 0.25, 0.25), -Vector3.UnitX));
        var invalidCam = default(RenderCamera); // Valid == false -> Ray == null
        var frame = new ShaperTargetFrame(ShaperGrid.Default, invalidCam, 8, SnapToFace: true, PlayHudShown: true, 1920, 1080);
        var target = crosshair.Read(frame);
        Assert.NotNull(target);
        Assert.Null(target!.Ray);
        Assert.Equal(new CellPos(3, 0, 0), target.Cell);       // outside face cell (air side)
        Assert.Equal(new CellPos(4, 0, 0), target.SolidCell);  // actual solid side!

        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            using var rig = new ClientRig();
            rig.Client.SetTarget(target);
            rig.Input.Press(ShaperInput.Middle);
            rig.Input.Release(ShaperInput.Middle);
            var sent = Assert.Single(rig.Transport.Sent);
            Assert.Equal("4,0,0", sent.Args.Get("at"));
        });
    }

    [Fact]
    public void Held_paint_and_held_sample_transitions_never_leak_dabs_on_tick_or_suspend_or_mode_switch()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            using var rig = new ClientRig();
            rig.Panel.SetMaterial(9);
            rig.Panel.Choose("ground", "ground.paint");
            rig.Tick();

            // 1. Hold Left (paint), then press Middle (sample), advance clock and TickHeldClick while Left stays down:
            // releasing Middle while Left stays down MUST NOT resume painting until a fresh Left press.
            rig.Input.Press(ShaperInput.Left);
            Assert.Single(rig.Transport.Sent, r => r.Op == "brush" && !r.Args.Has(BrushAim.EndKey));
            rig.Client.OnResult(new ShaperResult(rig.Transport.Sent[0].Id, "brush", true, 1, 1, "Painted", new ShaperArgs()));

            rig.Input.Press(ShaperInput.Middle);
            int dabsBeforeRelease = rig.Transport.Sent.Count(r => r.Op == "brush" && !r.Args.Has(BrushAim.EndKey));
            rig.Now += 1_000;
            rig.Client.TickHeldClick();
            rig.Input.Release(ShaperInput.Middle); // Left is STILL held down!
            rig.Now += 1_000;
            rig.Client.TickHeldClick();
            Assert.Equal(dabsBeforeRelease, rig.Transport.Sent.Count(r => r.Op == "brush" && !r.Args.Has(BrushAim.EndKey)));
            rig.Input.Release(ShaperInput.Left);

            // 2. Hold Middle -> press and hold Left -> release Middle while Left stays held -> advance clock + TickHeldClick:
            // zero dabs until a fresh Left press.
            rig.Input.Press(ShaperInput.Middle);
            rig.Input.Press(ShaperInput.Left);
            rig.Now += 1_000;
            rig.Client.TickHeldClick();
            rig.Input.Release(ShaperInput.Middle);
            rig.Now += 1_000;
            rig.Client.TickHeldClick();
            Assert.Equal(dabsBeforeRelease, rig.Transport.Sent.Count(r => r.Op == "brush" && !r.Args.Has(BrushAim.EndKey)));
            rig.Input.Release(ShaperInput.Left);

            // 3. Pending sample is canceled and context-checked immediately on manual change (preventing ABA stale reply).
            rig.Transport.Sent.Clear();
            rig.Transport.Canceled.Clear();
            rig.Input.Press(ShaperInput.Middle);
            rig.Input.Release(ShaperInput.Middle);
            uint pendingId = Assert.Single(rig.Transport.Sent).Id;
            Assert.True(rig.Client.TerrainSample.Pending);

            rig.Panel.SetMaterial(15); // A -> B
            rig.Tick();                // CheckContext cancels immediately!
            Assert.False(rig.Client.TerrainSample.Pending);
            Assert.Contains(pendingId, rig.Transport.Canceled);
            Assert.NotEqual("Cancel sample", rig.Panel.GlanceEscape());

            rig.Panel.SetMaterial(9);  // B -> A (ABA back to original material!)
            rig.AnswerSample(pendingId, 12, "Limestone", 88);
            Assert.Equal((byte)9, rig.Panel.CurrentMaterial); // still dropped!

            // 4. KeyDown while mode is suspended (game menu open) neither latches hold nor sends a request.
            rig.Transport.Sent.Clear();
            var suspend = typeof(ShaperClient).GetMethod("Suspend", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            suspend.Invoke(rig.Client, null);
            rig.Client.TerrainSample.KeyDown(forHeldBrush: false);
            Assert.False(rig.Client.TerrainSample.Holding);
            Assert.False(rig.Client.TerrainSample.Pending);
            Assert.Empty(rig.Transport.Sent);

            // 5. Entering Shaper mode cancels any pending held-brush sample immediately so Esc does not show Cancel sample.
            rig.Client.SwitchMode(false);
            rig.Client.SetTarget(new ShaperTarget(new CellPos(4, 0, 0), false,
                new AimRay(new(0.25, 0.25, 0.25), Vector3.UnitX, Solid: new(4, 0, 0), Outside: new(3, 0, 0)),
                ShaperTargetKind.Terrain));
            var inputs = new BrushControllerTests.FakeInputs();
            using var heldBrush = new BrushController(
                () => true,
                () => true,
                rig.Client,
                () => rig.Client.Target?.ToToolClick(),
                BrushPreset.Default,
                _ => { },
                _ => { },
                _ => { },
                inputs,
                new ShaperHintBoard(),
                a => a(),
                () => rig.Now,
                sampleKey: () => KeyChord.Parse("MouseMiddle"),
                onSampleKey: (down, repeat) => { if (down) rig.Client.TerrainSample.KeyDown(forHeldBrush: true, repeat); else rig.Client.TerrainSample.KeyUp(); },
                sampleBlocksPaint: () => rig.Client.TerrainSample.BlocksPaint,
                onPaintStart: () => { if (rig.Client.TerrainSample.Pending) rig.Client.TerrainSample.Cancel(showToast: false); },
                onInputEnded: () => rig.Client.TerrainSample.Invalidate(clearHold: true));
            rig.Client.TestBrush = heldBrush;
            heldBrush.Tick();
            inputs.Key(ShaperInput.Middle, down: true);
            inputs.Key(ShaperInput.Middle, down: false);
            uint heldReqId = Assert.Single(rig.Transport.Sent).Id;
            Assert.True(rig.Client.TerrainSample.Pending);

            rig.Client.SwitchMode(true);
            Assert.False(rig.Client.TerrainSample.Pending);
            Assert.Contains(heldReqId, rig.Transport.Canceled);
            Assert.NotEqual("Cancel sample", rig.Panel.GlanceEscape());
        });
    }

    [Fact]
    public void Panel_sample_rejections_and_world_or_survival_changes_preserve_state_and_clear_stale_pending_mix()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            using var rig = new ClientRig();
            rig.Panel.SetMaterial(9);
            var pickMethod = typeof(ShaperPanel).GetMethod("PickMaterial",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            pickMethod.Invoke(rig.Panel, [(byte)12, true]);
            Assert.True(rig.Panel.HasActiveMix);

            // Sample Clay while mix is active -> mix preserved, pendingMixSample stored.
            var preserved = rig.Panel.ApplyTerrainSample(new TerrainSampleMatch(15, "Clay", "Ground", new(99), default));
            Assert.True(preserved.MixPreserved);
            Assert.NotNull(rig.Panel.PendingMixSample);

            // Revoke Brush tab via OnWelcome -> pendingMixSample and LastTerrainSample are cleared, and mix stays intact.
            rig.Client.OnWelcome(new(ShaperProtocol.Version, NoBrushGrant, .5));
            Assert.Null(rig.Panel.PendingMixSample);
            Assert.Null(rig.Panel.LastTerrainSample);
            Assert.True(rig.Panel.HasActiveMix);
            Assert.Equal(2, rig.Panel.CurrentMix.Count);

            // Restore Brush tab in creative, store a pending mix sample, then toggle server into survival mode:
            // survival transition MUST clear PendingMixSample so a creative-mode sample cannot bypass survival unlocks.
            rig.Client.OnWelcome(new(ShaperProtocol.Version, AdminGrant, .5));
            rig.Panel.ApplyTerrainSample(new TerrainSampleMatch(15, "Clay", "Ground", new(99), default));
            Assert.NotNull(rig.Panel.PendingMixSample);
            var survivalGrant = AdminGrant with { Admin = false, RequireMaterials = true };
            rig.Client.OnWelcome(new(ShaperProtocol.Version, survivalGrant, .5));
            Assert.Null(rig.Panel.PendingMixSample);
            Assert.Null(rig.Panel.LastTerrainSample);

            // Rejected ApplyPendingSampleReplacingMix when disconnected preserves external //brush mix pattern atomically.
            rig.Client.OnWelcome(new(ShaperProtocol.Version, AdminGrant, .5));
            var mixField = typeof(ShaperPanel).GetField("mix", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            ((Dictionary<byte, int>)mixField.GetValue(rig.Panel)!).Clear();
            Assert.True(rig.Panel.ArmTool(new PanelDraft("brush", Parameters: new Dictionary<string, string>
            {
                ["kind"] = "flatten",
                ["pattern"] = "9:3,12:1",
                ["y"] = "40",
                ["radius"] = "5",
            })));
            rig.Panel.ApplyTerrainSample(new TerrainSampleMatch(15, "Clay", "Ground", new(99), default));
            Assert.NotNull(rig.Panel.PendingMixSample);

            // Simulate transport disconnect (Reset) or Brush revocation: rejection must not strip external pattern.
            var extToolBefore = Assert.IsType<BrushDabTool>(rig.Panel.ArmedTool);
            rig.Client.OnWelcome(new(ShaperProtocol.Version, NoBrushGrant, .5));
            Assert.False(rig.Panel.ApplyPendingSampleReplacingMix().Applied);
            Assert.Equal("9:3,12:1", extToolBefore.Settings["pattern"]);

            // Re-arm and verify switching external flatten brush (with y=40) to Paint clears stale y=40 and replaces mix cleanly.
            rig.Client.OnWelcome(new(ShaperProtocol.Version, AdminGrant, .5));
            Assert.True(rig.Panel.ArmTool(new PanelDraft("brush", Parameters: new Dictionary<string, string>
            {
                ["kind"] = "flatten",
                ["pattern"] = "9:3,12:1",
                ["y"] = "40",
                ["radius"] = "5",
            })));
            rig.Panel.ApplyTerrainSample(new TerrainSampleMatch(15, "Clay", "Ground", new(99), default));
            var replaced = rig.Panel.ApplyPendingSampleReplacingMix();
            Assert.True(replaced.Applied);
            var extPaint = Assert.IsType<BrushDabTool>(rig.Panel.ArmedTool);
            Assert.Equal("paint", extPaint.Settings["kind"]);
            Assert.Equal("15", extPaint.Settings["material"]);
            Assert.False(extPaint.Settings.ContainsKey("y"));
            Assert.False(extPaint.Settings.ContainsKey("pattern"));

            // Rejected ApplyTerrainSample on Water tool when Brush tab revoked preserves water/material untouched.
            rig.Panel.Choose("fill", "fill.set");
            rig.Panel.PickWater();
            Assert.True(rig.Panel.WaterChosen);
            rig.Client.OnWelcome(new(ShaperProtocol.Version, NoBrushGrant, .5));
            var denied = rig.Panel.ApplyTerrainSample(new TerrainSampleMatch(12, "Limestone", "Ground", new(88), default));
            Assert.False(denied.Applied);
            Assert.True(rig.Panel.WaterChosen);
            Assert.Equal((byte)15, rig.Panel.CurrentMaterial);
        });
    }

    [Fact]
    public void Held_brush_supports_Q_rebind_cancels_on_menu_end_and_invalidates_on_external_use()
    {
        var inputs = new BrushControllerTests.FakeInputs();
        var session = new PanelSessionTests.Session();
        var board = new ShaperHintBoard();
        var toasts = new List<string?>();
        long now = 1_000;
        var sampleBinding = KeyChord.Parse("Shift+Q");
        var target = new ShaperTarget(new CellPos(4, 0, 0), false,
            new AimRay(new(0.25, 0.25, 0.25), Vector3.UnitX, Solid: new(4, 0, 0), Outside: new(3, 0, 0)),
            ShaperTargetKind.Terrain);

        BrushController? controller = null;
        var sample = new TerrainSampleController(
            session,
            () => target,
            () => false,
            () => controller?.Active == true,
            () => controller?.SampleContextToken,
            (match, _) => controller!.ApplySampledMaterial(match),
            () => controller?.StopHold(),
            toasts.Add,
            clock: () => now);

        controller = new BrushController(
            () => true,
            () => true,
            session,
            () => target.ToToolClick(),
            new BrushPreset("flatten", 6, 0.5, "smooth", Y: 40),
            t => toasts.Add(t),
            _ => { },
            _ => { },
            inputs,
            board,
            a => a(),
            () => now,
            sampleKey: () => sampleBinding,
            onSampleKey: (down, repeat) => { if (down) sample.KeyDown(forHeldBrush: true, repeat); else sample.KeyUp(); },
            sampleBlocksPaint: () => sample.BlocksPaint,
            onPaintStart: () => { if (sample.Pending) sample.Cancel(showToast: false); },
            onInputEnded: () => sample.Invalidate(clearHold: true));

        using (controller)
        {
            controller.Tick();
            // Q is already in Keys, so Shift+Q is not duplicated into Chords, yet Shift+Q triggers sample (not qDown).
            Assert.DoesNotContain(KeyChord.Parse("Shift+Q"), inputs.Begun[^1].Chords);
            inputs.Key(ShaperInput.Q, down: true, KeyMods.Shift);
            Assert.True(sample.Holding);
            var req1 = Assert.Single(session.Sent);
            Assert.Equal(BrushSampleKeys.OperationId, req1.Op);
            inputs.Key(ShaperInput.Q, down: false, KeyMods.None);
            Assert.False(sample.Holding);

            // Pressing Esc / opening a game menu ends ToolInput -> immediately cancels in-flight sample!
            inputs.Session!.Active = false;
            inputs.Begun[^1].OnEnd!(ToolInputEnd.GameMenu);
            Assert.False(sample.Pending);
            Assert.Contains(req1.Id, session.Cancelled);

            // Even after menu closes and input resumes, delayed reply for req1 is dropped.
            controller.Tick();
            Assert.True(controller.Active);
            sample.HandleResult(new ShaperResult(req1.Id, BrushSampleKeys.OperationId, true, 0, 0, "Sampled",
                new ShaperArgs().Set(BrushSampleKeys.Material, 12).Set(BrushSampleKeys.Name, "Limestone")));
            Assert.Equal("flatten", controller.Preset.Kind);

            // External Use(...) with same kind/pattern still increments context version and drops in-flight sample.
            inputs.Key(ShaperInput.Q, down: true, KeyMods.Shift);
            inputs.Key(ShaperInput.Q, down: false);
            uint req2 = session.Sent[^1].Id;
            controller.Use(controller.Preset);
            sample.HandleResult(new ShaperResult(req2, BrushSampleKeys.OperationId, true, 0, 0, "Sampled",
                new ShaperArgs().Set(BrushSampleKeys.Material, 12).Set(BrushSampleKeys.Name, "Limestone")));
            Assert.Equal("flatten", controller.Preset.Kind);

            // Successful sample clears Flatten Y=40 on the held brush.
            inputs.Key(ShaperInput.Q, down: true, KeyMods.Shift);
            inputs.Key(ShaperInput.Q, down: false);
            uint req3 = session.Sent[^1].Id;
            sample.HandleResult(new ShaperResult(req3, BrushSampleKeys.OperationId, true, 0, 0, "Sampled",
                new ShaperArgs().Set(BrushSampleKeys.Material, 12).Set(BrushSampleKeys.Name, "Limestone")));
            Assert.Equal("paint", controller.Preset.Kind);
            Assert.Equal("12", controller.Preset.Pattern);
            Assert.Null(controller.Preset.Y);

            // Rebinding while Left is held defers input.Stop() until Left is released.
            int begunBefore = inputs.Begun.Count;
            inputs.Key(ShaperInput.Left, down: true);
            inputs.Session!.Down.Add(ShaperInput.Left);
            sampleBinding = KeyChord.Parse("Mouse4");
            controller.Tick();
            Assert.Equal(begunBefore, inputs.Begun.Count); // deferred while Left held
            inputs.Session.Down.Remove(ShaperInput.Left);
            inputs.Key(ShaperInput.Left, down: false);
            controller.Tick();
            Assert.Equal(begunBefore + 1, inputs.Begun.Count);
            Assert.Contains(KeyChord.Parse("Mouse4"), inputs.Begun[^1].Chords);
        }
    }

    [Fact]
    public void Plan_view_seam_guards_faulting_source_propagates_frame_metadata_and_surfaces_unavailable_reason_on_clicks()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            using var rig = new ClientRig();
            var cam = new RenderCamera(new(0, 2, 0), Quaternion.Identity, MathF.PI / 3, 0.1f, 4);

            // 1. Frame metadata (UiScale, Capturing, MenuOpen, Frame) flows to IShaperTargetSource.
            var plan = new FakePlanViewSource
            {
                Active = true,
                DrawsOwnMarker = true,
                NextTarget = ShaperTarget.Unavailable("Cursor is outside the world view.", drawsOwnMarker: true),
            };
            rig.Features.Add(plan);
            var target = rig.Client.ReadTarget(ShaperGrid.Default, cam, playHudShown: true, width: 2560, height: 1440,
                uiScale: 1.5f, capturing: true, menuOpen: false, frameIndex: 99);
            Assert.Equal(1.5f, plan.LastFrame.UiScale);
            Assert.True(plan.LastFrame.Capturing);
            Assert.False(plan.LastFrame.MenuOpen);
            Assert.Equal(99ul, plan.LastFrame.Frame);

            // UnavailableReason surfaces on Select corner clicks AND armed tool clicks (not only sampling).
            rig.Client.SetTarget(target);
            rig.Toasts.Clear();
            rig.Input.Press(ShaperInput.Left);
            rig.Input.Release(ShaperInput.Left);
            Assert.Contains("Cursor is outside the world view.", rig.Toasts);

            rig.Panel.Choose("ground", "ground.paint");
            rig.Toasts.Clear();
            rig.Input.Press(ShaperInput.Left);
            rig.Input.Release(ShaperInput.Left);
            Assert.Contains("Cursor is outside the world view.", rig.Toasts);

            // 2. A faulting active target source returns Unavailable (never falls back to crosshair) and logs once.
            plan.Active = false;
            var faulting = new FaultingTargetSource { ThrowOnRead = true };
            rig.Features.Add(faulting);
            var faulted1 = rig.Client.ReadTarget(ShaperGrid.Default, cam);
            var faulted2 = rig.Client.ReadTarget(ShaperGrid.Default, cam);
            Assert.NotNull(faulted1);
            Assert.Equal(ShaperTargetKind.Unavailable, faulted1!.Kind);
            Assert.True(faulted1.DrawsOwnMarker);
            Assert.Equal(ShaperTargetKind.Unavailable, faulted2!.Kind);
            Assert.Single(rig.Warnings);

            // 3. Extremely narrow viewport keeps sample banner inside [0, width], and pad-bound sample key is omitted from hints.
            var tiny = TerrainSampleHud.LayBanner(50, 1, 200, toastShowing: false);
            Assert.True(tiny.Box.X0 >= 0 && tiny.Box.X1 <= 50);
            var padChord = KeyChord.Parse("Pad:A");
            var heldHints = BrushInput.Hints(BrushPreset.Default, padChord);
            Assert.DoesNotContain(heldHints.Hints, h => h.Label == TerrainSampleText.HintLabel());
        });
    }

    // ---- level-grass (1.7.0, Echo D. Void's report) ----

    private static void Sample(ClientRig rig, byte material, string name, uint icon)
    {
        rig.Input.Press(ShaperInput.Middle);
        rig.Input.Release(ShaperInput.Middle);
        var request = rig.Transport.Sent[^1];
        Assert.Equal(BrushSampleKeys.OperationId, request.Op);
        rig.AnswerSample(request.Id, material, name, icon);
    }

    private static void Esc(ClientRig rig)
    {
        rig.Tick();
        rig.Input.Press(ShaperInput.Escape);
        rig.Input.Release(ShaperInput.Escape);
    }

    [Fact]
    public void Level_and_Smooth_from_the_panel_level_with_the_ground_s_own_material_never_the_palette_or_a_sample()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            using var rig = new ClientRig();
            var ground = ShaperJobs.ById("ground")!;
            JobVariant V(string id) => ground.Variants.First(v => v.Id == id);
            string[] own = ["ground.flatten", "ground.smooth", "ground.area.flatten", "ground.area.smooth"];
            void NoMaterial(string when)
            {
                foreach (string id in own)
                {
                    var p = rig.Panel.DraftFor(V(id)).Parameters!;
                    Assert.False(p.ContainsKey(ShaperToolIds.Material), $"{id} sends a material {when}");
                    Assert.False(p.ContainsKey(ShaperToolIds.Pattern), $"{id} sends a pattern {when}");
                }
                // Start shaping sets the held Shaper Brush up from the same draft: the ground's own there too ("none"), the
                // same as a typed //brush flatten.
                Assert.Equal("none", BrushPreset.PanelSetUp(rig.Panel.DraftFor(V("ground.flatten")).Parameters).Get(ShaperToolIds.Pattern));
            }

            // The default palette: a material is chosen before the player picks anything (the catalogue's first, or the last
            // one kept).
            Assert.NotEqual((byte)0, rig.Panel.CurrentMaterial);
            NoMaterial("with the default palette");

            // A middle-click sample (from Level) and a mix picked for Paint.
            Assert.True(rig.Panel.Choose("ground", "ground.flatten"));
            Sample(rig, 15, "Clay", 99);
            Assert.Equal((byte)15, rig.Panel.CurrentMaterial);
            typeof(ShaperPanel).GetMethod("PickMaterial", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(rig.Panel, [(byte)12, true]);
            Assert.True(rig.Panel.HasActiveMix);
            NoMaterial("after a sample and a mix");

            // The armed Level and Smooth brushes carry no material either: their dabs use the ground that is there.
            foreach (string id in new[] { "ground.flatten", "ground.smooth" })
            {
                Assert.True(rig.Panel.Choose("ground", id));
                var brush = Assert.IsType<BrushDabTool>(rig.Panel.ArmedTool);
                Assert.False(brush.Settings.ContainsKey(ShaperToolIds.Material), id);
                Assert.False(brush.Settings.ContainsKey(ShaperToolIds.Pattern), id);
            }

            // Paint uses the material in its row, and so does Raise once "The ground's own material" is off.
            Assert.True(rig.Panel.DraftFor(V("ground.paint")).Parameters!.ContainsKey(ShaperToolIds.Pattern));
            foreach (bool grounds in new[] { true, false })
            {
                rig.Panel.GroundsOwn = grounds;
                foreach (string id in new[] { "ground.add", "ground.area.raise" })
                    Assert.Equal(!grounds, rig.Panel.DraftFor(V(id)).Parameters!.ContainsKey(ShaperToolIds.Pattern));
            }
        });
    }

    [Fact]
    public void A_sample_that_switches_to_Paint_says_so_and_Esc_goes_back_to_the_tool_and_material_before_it()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            using var rig = new ClientRig();
            rig.Panel.SetMaterial(12);
            Assert.True(rig.Panel.Choose("ground", "ground.flatten")); // a tool without a material
            string level = rig.Panel.ArmedTool!.Name;
            rig.Tick();

            Sample(rig, 15, "Clay", 99);
            Assert.Equal("ground.paint", rig.Panel.CurrentVariant?.Id);
            // The cue: the toast names Paint, the material and the way back; the strip's title is Paint.
            string toast = rig.Toasts[^1]!;
            Assert.Equal($"Now on Paint with Clay. Esc: back to {level}.", toast);
            rig.Tick();
            Assert.Equal("Paint", rig.Panel.StripText().Title);
            Assert.Equal("Back to the last tool", rig.Panel.GlanceEscape());

            // Esc: back to Level, and the material before the sample is the one in the rows again.
            Esc(rig);
            Assert.Equal("ground.flatten", rig.Panel.CurrentVariant?.Id);
            Assert.Equal(level, Assert.IsType<BrushDabTool>(rig.Panel.ArmedTool).Name);
            Assert.Equal((byte)12, rig.Panel.CurrentMaterial);
            Assert.Equal($"Back to {level}", rig.Toasts[^1]);

            // One step only: the next Esc puts the tool away as before.
            Esc(rig);
            Assert.Null(rig.Panel.ArmedTool);
        });
    }

    [Fact]
    public void The_way_back_lasts_only_until_Paint_is_used_or_another_tool_is_picked_and_covers_select_and_area_tools()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            using var rig = new ClientRig();

            // From Select: back to Select (nothing in hand).
            Assert.Null(rig.Panel.ArmedTool);
            Sample(rig, 15, "Clay", 99);
            Assert.Contains("Esc: back to Select", rig.Toasts[^1]);
            Esc(rig);
            Assert.Null(rig.Panel.ArmedTool);
            Assert.Equal("Back to Select", rig.Toasts[^1]);

            // From an area tool (Level area): back to it, still waiting for the marked area.
            Assert.True(rig.Panel.Choose("ground", "ground.area.flatten"));
            Sample(rig, 12, "Limestone", 88);
            Assert.NotNull(rig.Panel.ArmedTool);
            Esc(rig);
            Assert.Equal("ground.area.flatten", rig.Panel.CurrentVariant?.Id);
            Assert.Null(rig.Panel.ArmedTool);

            // Already on Paint: a sample only changes the material, no tool changed, so no way back is offered.
            Assert.True(rig.Panel.Choose("ground", "ground.paint"));
            Sample(rig, 15, "Clay", 99);
            Assert.Equal("Sampled Clay for Paint.", rig.Toasts[^1]);
            rig.Tick();
            Assert.Equal("Put tool away", rig.Panel.GlanceEscape());

            // Using Paint after the sample: the switch was wanted, so Esc puts it away.
            Assert.True(rig.Panel.Choose("ground", "ground.flatten"));
            Sample(rig, 12, "Limestone", 88);
            rig.Tick();
            Assert.Equal("Back to the last tool", rig.Panel.GlanceEscape());
            rig.Panel.ArmedTool!.Primary(rig.Client.CurrentTarget()!.ToToolClick()!.Value);
            rig.Tick();
            Assert.Equal("Put tool away", rig.Panel.GlanceEscape());

            // Picking another tool ends it too.
            Assert.True(rig.Panel.Choose("ground", "ground.flatten"));
            Sample(rig, 15, "Clay", 99);
            Assert.True(rig.Panel.Choose("ground", "ground.dig"));
            Assert.True(rig.Panel.Choose("ground", "ground.paint"));
            rig.Tick();
            Assert.Equal("Put tool away", rig.Panel.GlanceEscape());
        });
    }

    [Fact]
    public void The_sample_way_back_and_the_held_brush_s_ring_hint_are_in_English_and_Korean()
    {
        string root = TuningTests.FindRoot();
        var en = JsonLocale.FromFolder(Path.Combine(root, "locales"));
        var ko = JsonLocale.FromFolder(Path.Combine(root, "locales"), "ko-kr");
        var holes = new System.Text.RegularExpressions.Regex(@"\{\d+[^}]*\}");
        foreach (string key in new[] { "sample.switched", "sample.switched_no_key", "hints.escape.back_to_tool", "hints.escape.short.back",
                     "toasts.escape.back_to", "toasts.escape.back_to_tool", "ops.held.brush.ring" })
        {
            string e = en.Text(key, []), k = ko.Text(key, []);
            Assert.NotEqual(key, e);
            Assert.NotEqual(key, k);
            Assert.NotEqual(e, k);
            Assert.Equal(holes.Matches(e).Select(m => m.Value).Order(), holes.Matches(k).Select(m => m.Value).Order());
        }

        // The typed //brush has no ring of its own: its hint row says the mode key turns Shaper mode on, where the ring is
        // (ModeKeyGateTests: with the brush in the hand too).
        var row = BrushInput.Hints(BrushPreset.Default, null, "T");
        Assert.Contains(row.Hints, h => h.Input == ShaperHintInput.Key && h.Key == "T" && h.Label == "Tool ring: Shaper mode");
        using (ShaperLocale.Scope(ko))
            Assert.Contains(BrushInput.Hints(BrushPreset.Default, null, "T").Hints, h => h.Input == ShaperHintInput.Key && h.Key == "T" && h.Label == ko.Text("ops.held.brush.ring", []));
    }

    // ---- sample-review (1.7.0): review+fix of level-grass ----

    [Fact]
    public void A_sample_with_a_card_open_promises_no_Esc_back_because_the_card_s_Esc_puts_the_tool_away()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            using var rig = new ClientRig();
            Assert.True(rig.Panel.Choose("ground", "ground.flatten"));
            Assert.True(rig.Panel.OpenJob("ground"));
            Assert.True(rig.Panel.IsOpen);

            // The card's Sample button (or a middle click with the card open): the card stays, on Paint.
            var outcome = rig.Panel.ApplyTerrainSample(new TerrainSampleMatch(15, "Clay", "Ground", new(99), default));
            Assert.True(outcome.Applied);
            Assert.True(rig.Panel.IsOpen);
            Assert.Equal("ground.paint", rig.Panel.CurrentVariant?.Id);
            Assert.Equal("Now on Paint with Clay.", outcome.Notice!.FeedbackText);

            // The card has Esc: it puts the tool away, as its footer says.
            rig.Panel.Back();
            Assert.Null(rig.Panel.ArmedTool);
        });
    }

    [Fact]
    public void Going_back_after_Replace_mix_gives_the_tool_its_mix_again_and_Mouse4_goes_back_as_Esc()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            using var rig = new ClientRig();
            rig.Panel.SetMaterial(9);
            Assert.True(rig.Panel.Choose("ground", "ground.add"));
            typeof(ShaperPanel).GetMethod("PickMaterial", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(rig.Panel, [(byte)12, true]);
            var mix = rig.Panel.CurrentMix.OrderBy(x => x.Key).ToArray();
            Assert.Equal(2, mix.Length);
            Assert.True(rig.Panel.Choose("ground", "ground.flatten")); // Level uses no material

            // The sample keeps the mix; "Replace mix with Clay" clears it and switches to Paint.
            Sample(rig, 15, "Clay", 99);
            Assert.True(rig.Panel.HasActiveMix);
            Assert.True(rig.Panel.ApplyPendingSampleReplacingMix().Applied);
            Assert.False(rig.Panel.HasActiveMix);
            Assert.Equal("ground.paint", rig.Panel.CurrentVariant?.Id);

            // The mouse's Back button goes back as Esc does: to Level, and Raise has its mix.
            rig.Tick();
            rig.Input.Press(ShaperInput.MouseBack);
            rig.Input.Release(ShaperInput.MouseBack);
            Assert.Equal("ground.flatten", rig.Panel.CurrentVariant?.Id);
            Assert.Equal(mix, rig.Panel.CurrentMix.OrderBy(x => x.Key).ToArray());
            Assert.Equal((byte)9, rig.Panel.CurrentMaterial);
            Assert.True(rig.Panel.Choose("ground", "ground.add"));
            Assert.True(Assert.IsType<BrushDabTool>(rig.Panel.ArmedTool).Settings.ContainsKey(ShaperToolIds.Pattern));
        });
    }

    [Fact]
    public void The_held_Shaper_Brush_says_when_a_sample_switched_it_to_Paint()
    {
        var inputs = new BrushControllerTests.FakeInputs();
        var session = new PanelSessionTests.Session();
        using var controller = new BrushController(() => true, () => true, session, () => null, new BrushPreset("flatten", 6, 1, "none"),
            _ => { }, _ => { }, _ => { }, inputs, new ShaperHintBoard(), a => a(), () => 1_000);
        var limestone = new TerrainSampleMatch(12, "Limestone", "Ground", new(88), default);

        // Level to Paint: it says so. No Esc step back: Esc is the game's while Shaper mode is off.
        var first = controller.ApplySampledMaterial(limestone);
        Assert.Equal("Now on Paint with Limestone.", first.Notice!.FeedbackText);
        Assert.Equal("paint", controller.Preset.Kind);

        // Already Paint: the same words, and they name the tool.
        Assert.Equal("Now on Paint with Limestone.", controller.ApplySampledMaterial(limestone).Notice!.FeedbackText);
    }

    [Fact]
    public void Korean_sample_texts_use_the_glossary_s_words_for_Paint_and_material()
    {
        // ko-glossary: paint = 칠하기, material = 재료 (the older sample texts said 페인트 and 재질).
        string ko = File.ReadAllText(Path.Combine(TuningTests.FindRoot(), "locales", "ko.json"));
        Assert.DoesNotContain("페인트", ko);
        Assert.DoesNotContain("재질", ko);
    }

    [Fact]
    public void The_brush_s_click_hint_is_a_verb_not_the_Shapes_tool_s_name_or_Smooth_s()
    {
        // PLAY-6: Korean said "left click: 도형", the geometric shape the Shapes tool is named after.
        string folder = Path.Combine(TuningTests.FindRoot(), "locales");
        foreach (var locale in new[] { JsonLocale.FromFolder(folder), JsonLocale.FromFolder(folder, "ko-kr") })
        {
            foreach (string key in new[] { "hints.shape", "ops.held.brush.shape" })
            {
                Assert.NotEqual(locale.Text("tools.shapes.name", []), locale.Text(key, []));
                Assert.NotEqual(locale.Text("ops.smooth.name", []), locale.Text(key, []));
            }
        }
    }
}
