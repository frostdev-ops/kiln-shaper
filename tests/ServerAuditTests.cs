using Kiln;
using Kiln.TestKit;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;
using FakeWorld = KilnShaper.Tests.Fakes.FakeWorld;

namespace KilnShaper.Tests;

/// <summary>What a joined client's uploads may cost the server: nothing without the right to import, and never more than
/// the bytes that really arrived.</summary>
public sealed class UploadTests
{
    private sealed class HostMod : Mod
    {
        public override void OnLoad() { }
    }

    private long now;

    private void With(string node, Action<ShaperServer, EntityId, KilnHarness> test, ShaperServerSettings? settings = null)
    {
        using var kiln = new KilnHarness();
        var host = kiln.Load<HostMod>(new ModManifest("upload-host"));
        kiln.Step();
        Assert.True(host.IsLoaded, host.Error ?? kiln.DumpLogs());
        kiln.WritePermissions("{ \"players\": { \"7656119\": { \"name\": \"Ada\", \"nodes\": [\"" + node + "\"] } } }");
        var ada = kiln.Players.Join("Ada", 7656119);
        kiln.Step();
        kiln.As(host, () =>
        {
            using var server = new ShaperServer(((Mod)host.Instance!).Context, () => settings ?? new ShaperServerSettings()) { IsChatAvailable = () => false, UploadClock = () => now };
            server.Start(null);
            test(server, ada.Entity, kiln);
        });
    }

    private static IEnumerable<string> Payloads(ShaperServer server, EntityId player) =>
        server.Pipeline.TryGetState(player, out var s) ? s.Extra.Keys.Where(k => k.StartsWith("payload.", StringComparison.Ordinal)) : [];

    [Fact]
    public void A_first_part_only_costs_the_bytes_it_carries()
    {
        var joiner = new ChunkJoiner();
        Assert.Null(joiner.Add(new ShaperChunk(1, 0, 200, ChunkJoiner.DefaultMaxBytes, [1, 2, 3]), out var error));
        Assert.Null(error);
        Assert.InRange(joiner.Buffered, 1, 4096);
    }

    [Fact]
    public void Starting_many_payloads_keeps_only_the_newest_few()
    {
        var joiner = new ChunkJoiner();
        for (uint id = 1; id <= 500; id++) joiner.Add(new ShaperChunk(id, 0, 2, 100, new byte[50]), out _);
        Assert.InRange(joiner.Pending, 1, 4);
        var whole = joiner.Add(new ShaperChunk(500, 1, 2, 100, new byte[50]), out var error);
        Assert.Null(error);
        Assert.Equal(100, whole!.Length);
        Assert.Null(joiner.Add(new ShaperChunk(1, 1, 2, 100, new byte[50]), out error));
        Assert.NotNull(error);
    }

    /// <summary>A hosted world's next one runs in the same game: what players kept in the last one isn't theirs to find there.</summary>
    [Fact]
    public void Closing_the_world_drops_every_players_blueprint_copies() => With("shaper.use", (server, ada, kiln) =>
    {
        var inbox = server.Services.Schematics;
        Assert.True(inbox.Accept(ada, "slice 1", [1, 2, 3]) && inbox.Accept(new EntityId(99), "hut", [1]));
        server.Stopping();
        Assert.Empty(inbox.Names(ada));
        Assert.Empty(inbox.Names(new EntityId(99)));
        Assert.Equal(0, ((KilnShaper.Operations.MemorySchematicInbox)inbox).BytesHeld);
    });

    [Theory]
    [InlineData("shaper.none")]
    [InlineData("shaper.use")]
    public void A_player_who_may_not_import_uploads_nothing(string node) => With(node, (server, ada, kiln) =>
    {
        server.Upload(ada, new ShaperChunk(1, 0, 2, 4000, new byte[2000]));
        Assert.Equal(0, server.UploadBytes(ada));
        server.Upload(ada, new ShaperChunk(2, 0, 1, 3, [1, 2, 3]));
        Assert.Empty(Payloads(server, ada));
    });

    [Fact]
    public void Finished_uploads_nobody_asks_for_do_not_pile_up() => With("shaper.admin", (server, ada, kiln) =>
    {
        for (uint id = 1; id <= 50; id++) server.Upload(ada, new ShaperChunk(id, 0, 1, 3, [1, 2, 3]));
        Assert.Equal([ShaperServer.PayloadKey(50)], Payloads(server, ada));
    });

    [Fact]
    public void Broken_uploads_fill_the_log_with_one_line_per_player() => With("shaper.admin", (server, ada, kiln) =>
    {
        for (uint id = 1; id <= 50; id++) server.Upload(ada, new ShaperChunk(id, 5, 2, 3, [1]));
        Assert.Single(kiln.DumpLogs().Split('\n'), l => l.Contains("upload from player", StringComparison.Ordinal));
    });

    [Fact]
    public void An_answer_after_the_player_left_does_not_bring_their_state_back() => With("shaper.admin", (server, ada, kiln) =>
    {
        var gate = new TaskCompletionSource<OperationOutcome>();
        server.Registry.Register(new TestOp("audit-wait", OperationTraits.Free) { Body = c => gate.Task });
        server.LocalRequest(ada, new ShaperRequest(1, "audit-wait", null, new ShaperArgs(), RequestFlags.None, 0, 7));
        server.PlayerLeft(ada);
        gate.SetResult(OperationOutcome.Done("late"));
        Assert.False(server.Pipeline.TryGetState(ada, out _));
    });

    private sealed class OwingBank : IMaterialBank
    {
        public int Looks { get; private set; }
        public long Debts { get; set; }
        public bool Available => true;
        public double CostMultiplier(EntityId player) => 1;
        public IReadOnlyDictionary<byte, bool?> CheckUnlocks(EntityId player, IReadOnlyCollection<byte> materials) => new Dictionary<byte, bool?>();
        public bool TryResolveItem(byte material, string? language, out ItemId item, out string name) { item = default; name = ""; return false; }
        public MaterialStockCheck CheckStock(EntityId player, CellBox box, bool admin, IReadOnlyList<MaterialRequirement> requirements) => new(true, []);
        public Task<MaterialChargeOutcome> ChargeAsync(EntityId player, CellBox box, bool admin, IReadOnlyList<MaterialRequirement> requirements, string? language) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<ReturnedMaterial>> ReturnOwedAsync(EntityId player) { Looks++; return Task.FromResult<IReadOnlyList<ReturnedMaterial>>([]); }
    }

    [Fact]
    public void A_player_who_left_during_a_build_gets_the_rest_back_with_their_next_request() => With("shaper.admin", (server, ada, kiln) =>
    {
        // Lab, 12-22: the build's end looked for a player who was gone, and the next look had to wait a minute.
        var bank = new OwingBank();
        server.Services.Materials = bank;
        var gate = new TaskCompletionSource<OperationOutcome>();
        server.Registry.Register(new TestOp("audit-wait", OperationTraits.Free) { Body = c => gate.Task });
        server.Registry.Register(new TestOp("audit-now", OperationTraits.Free) { Body = c => Task.FromResult(OperationOutcome.Done("now")) });
        void Ask(uint id, string op) => server.LocalRequest(ada, new ShaperRequest(id, op, null, new ShaperArgs(), RequestFlags.None, 0, 7));
        Ask(1, "audit-wait");
        server.PlayerLeft(ada);
        gate.SetResult(OperationOutcome.Done("late"));
        Assert.Equal(0, bank.Looks);
        Ask(2, "audit-now");
        Assert.Equal(1, bank.Looks);
        Ask(3, "audit-now"); // at most once a minute
        Assert.Equal(1, bank.Looks);
        // They were back before the build had ended: only now is something left for them.
        bank.Debts++;
        Ask(4, "audit-now");
        Assert.Equal(2, bank.Looks);
        Ask(5, "audit-now");
        Assert.Equal(2, bank.Looks);
    });

    [Fact]
    public void Work_in_Kilns_pool_rests_now_and_then() => With("shaper.admin", (server, ada, kiln) =>
    {
        var tasks = server.Services.Tasks;
        Assert.True(tasks.OffTick);
        var rests = tasks.Run("audit.rests", cancel =>
        {
            long before = KilnShaper.Core.LongWork.Rests;
            for (var clock = System.Diagnostics.Stopwatch.StartNew(); clock.ElapsedMilliseconds < 2_000 && KilnShaper.Core.LongWork.Rests == before;) KilnShaper.Core.LongWork.Step(cancel);
            return KilnShaper.Core.LongWork.Rests - before;
        }, default);
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); clock.ElapsedMilliseconds < 10_000 && !rests.IsCompleted;) { kiln.Step(); Thread.Sleep(1); }
        Assert.True(rests.IsCompletedSuccessfully);
        Assert.True(rests.Result > 0);
    });

    [Fact]
    public void An_upload_larger_than_its_reader_takes_is_dropped() => With("shaper.admin", (server, ada, kiln) =>
    {
        server.Upload(ada, new ShaperChunk(1, 0, 2, ShaperServer.MaxUploadBytes + 1, new byte[1000]));
        Assert.Equal(0, server.UploadBytes(ada));
        server.Upload(ada, new ShaperChunk(2, 0, 2, ShaperServer.MaxUploadBytes, new byte[1000]));
        Assert.NotEqual(0, server.UploadBytes(ada));
    });

    [Fact]
    public void Uploads_nobody_finishes_or_asks_for_go_after_a_minute() => With("shaper.admin", (server, ada, kiln) =>
    {
        server.Upload(ada, new ShaperChunk(1, 0, 1, 3, [1, 2, 3]));
        server.Upload(ada, new ShaperChunk(2, 0, 2, 4000, new byte[2000]));
        now += ShaperServer.UploadIdleMs - 1;
        server.LocalRequest(ada, new ShaperRequest(1, "help", null, new ShaperArgs(), RequestFlags.None));
        Assert.Single(Payloads(server, ada));
        now += 1;
        server.LocalRequest(ada, new ShaperRequest(2, "help", null, new ShaperArgs(), RequestFlags.None));
        Assert.Empty(Payloads(server, ada));
        Assert.Equal(0, server.UploadBytes(ada));
    });

    [Fact]
    public void The_server_asks_Kiln_which_areas_it_keeps() => With("shaper.admin", (server, _, _) =>
        Assert.True(server.Services.Kept.AsksKiln));

    [Fact]
    public void A_group_line_without_a_real_tier_is_in_the_log_once()
    {
        var settings = new ShaperServerSettings { Groups = ["vip=trusted", "guests=limted"] };
        With("shaper.admin", (server, _, kiln) =>
        {
            IEnumerable<string> Lines() => kiln.DumpLogs().Split('\n').Where(l => l.Contains("under groups in", StringComparison.Ordinal));
            server.SettingsChanged();
            string line = Assert.Single(Lines());
            Assert.Contains("guests=limted", line);
            Assert.Contains("admin, trusted, builder or limited", line);
            settings.Groups[1] = "guests";
            server.SettingsChanged();
            Assert.Equal(2, Lines().Count());
        }, settings);
    }

    private sealed class OtherShape
    {
        public string Chunks { get; set; } = "from a newer version";
    }

    [Fact]
    public void A_kept_list_that_cannot_be_read_is_put_aside_not_overwritten() => With("shaper.admin", (server, ada, kiln) =>
    {
        WorldData.Set(ShaperServer.KeptKey, new OtherShape());
        server.LocalRequest(ada, new ShaperRequest(1, "kept", null, new ShaperArgs(), RequestFlags.None));
        server.Services.Kept.Record(new CellBox(0, 0, 0, 4, 4, 4), 11);
        server.WorldSaving();
        Assert.Single(WorldData.Get<KeptAreasData>(ShaperServer.KeptKey).Chunks);
        Assert.Equal("from a newer version", WorldData.Get<OtherShape>(ShaperServer.UnreadableKeptKey).Chunks);
        Assert.Contains(ShaperServer.UnreadableKeptKey, kiln.DumpLogs());
    });

    [Fact]
    public void Edits_before_a_new_worlds_first_save_stay_in_the_kept_list() => With("shaper.admin", (server, _, _) =>
    {
        server.LoadKept(null, () => null);
        server.Services.Kept.Record(new CellBox(0, 0, 0, 4, 4, 4), 11);
        server.LoadKept("a-new-world", () => null);
        Assert.Equal(1, server.Services.Kept.Chunks);
        // Another world never inherits them.
        server.LoadKept("another-world", () => null);
        Assert.Equal(0, server.Services.Kept.Chunks);
    });
}

/// <summary>Settings and the kept-area list, through Kiln's real loader, config and world data. Kiln loads the mod into its own
/// load context, so its types aren't this assembly's: the tests reach it through <see cref="Get"/>.</summary>
public sealed class ServerStateTests
{
    private const string Admin = """{ "players": { "7656119": { "name": "Ada", "nodes": ["shaper.admin"] } } }""";
    private const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public |
        System.Reflection.BindingFlags.NonPublic;

    private static object Get(object of, string path)
    {
        foreach (string name in path.Split('.')) of = of.GetType().GetProperty(name, Any)!.GetValue(of)!;
        return of;
    }

    private static ModHandle Load(KilnHarness kiln)
    {
        var mod = kiln.Load<KilnShaperMod>();
        kiln.Step();
        Assert.True(mod.IsLoaded, mod.Error ?? kiln.DumpLogs());
        return mod;
    }

    private static object Kept(ModHandle mod) => Get(mod.Instance!, "Server.Services.Kept");

    /// <summary>A kept edit of the world's first chunk.</summary>
    private static void Edit(ModHandle mod, ulong owner)
    {
        var record = Kept(mod).GetType().GetMethod(nameof(KeptAreas.Record))!;
        record.Invoke(Kept(mod), [Activator.CreateInstance(record.GetParameters()[0].ParameterType, 0, 0, 0, 4, 4, 4), owner, null, null]);
    }

    private static FakePlayer Join(KilnHarness kiln, string permissions = Admin)
    {
        kiln.WritePermissions(permissions);
        var ada = kiln.Players.Join("Ada", 7656119);
        kiln.Step();
        return ada;
    }

    [Fact]
    public void Typed_brush_new_completes_and_reaches_the_brush()
    {
        using var kiln = new KilnHarness();
        Load(kiln);
        var ada = Join(kiln, """{ "players": { "7656119": { "name": "Ada", "nodes": ["shaper.use"] } } }""");
        IReadOnlyList<string> Complete(string line) =>
            kiln.Run(() => Commands.Complete(CommandSource.ForPlayer(ada.Entity, ada.Name), line, 50).Suggestions);
        Assert.Contains("new", Complete("//brush n"));
        Assert.Contains("dig", Complete("//brush d"));
        Assert.Contains("dig", Complete("//brush new d"));
        // The word is one the brush reads: a new one starts from the default, not from the brush already set.
        var first = kiln.RunCommand(ada, "//brush dig 2");
        Assert.True(first.Ok, first.Text);
        var second = kiln.RunCommand(ada, "//brush new 6");
        Assert.True(second.Ok, second.Text);
        Assert.Contains("raise, size 6", second.Text);
    }

    [Fact]
    public void Typed_brush_new_puts_the_next_number_in_the_bag()
    {
        using var kiln = new KilnHarness();
        var mod = Load(kiln);
        var ada = Join(kiln, """{ "players": { "7656119": { "name": "Ada", "nodes": ["shaper.use"] } } }""");
        var server = Get(mod.Instance!, "Server");
        var hello = server.GetType().GetMethod(nameof(ShaperServer.LocalHello), Any)!;
        kiln.Run(() => hello.Invoke(server, [ada.Entity, Activator.CreateInstance(hello.GetParameters()[1].ParameterType, ShaperProtocol.Version, "test", false, 8)]));
        // The harness makes no block's item, so these stand for the eight brushes; the inventory and the giving are Kiln.Items'.
        var brushes = mod.Instance!.GetType().Assembly.GetType(typeof(Tools.ShaperBrushItem).FullName!)!;
        var items = ((System.Collections.IEnumerable)brushes.GetProperty(nameof(Tools.ShaperBrushItem.Items))!.GetValue(null)!).Cast<object>().ToArray();
        var ids = items.Select((item, i) =>
        {
            var id = kiln.Items.AddItem($"test-brush-{i + 1}", 1);
            item.GetType().GetMethod("Use", Any)!.Invoke(item, [id]);
            return id;
        }).ToArray();
        int[] Bag() => [.. ids.Select(id => ada.Inventory.Count(id))];
        void Type(string line)
        {
            var r = kiln.RunCommand(ada, line);
            Assert.True(r.Ok, r.Text);
            for (int i = 0; i < 5; i++) kiln.Step(); // Kiln gives at the start of a step
        }
        ada.Inventory.Put(ids[0]);
        Type("//brush new dig 2");
        Assert.Equal([1, 1, 0, 0, 0, 0, 0, 0], Bag());
        Type("//brush new smooth");
        Assert.Equal([1, 1, 1, 0, 0, 0, 0, 0], Bag());
        Type("//brush 5"); // no new: one in the bag changes, none is given
        Assert.Equal([1, 1, 1, 0, 0, 0, 0, 0], Bag());
    }

    [Fact]
    public void A_changed_setting_reaches_the_players_who_are_online()
    {
        using var kiln = new KilnHarness();
        var server = Get(Load(kiln).Instance!, "Server");
        var ada = Join(kiln, """{ "players": { "7656119": { "name": "Ada", "nodes": ["shaper.use"] } } }""");
        var hello = server.GetType().GetMethod(nameof(ShaperServer.LocalHello), Any)!;
        kiln.Run(() => hello.Invoke(server, [ada.Entity, Activator.CreateInstance(hello.GetParameters()[1].ParameterType, ShaperProtocol.Version, "test", false, 1)]));
        var limits = new List<object>();
        server.GetType().GetProperty(nameof(ShaperServer.OnSend), Any)!.SetValue(server,
            (Action<EntityId, object>)((_, m) => { if (m.GetType().Name == nameof(ShaperWelcome)) limits.Add(Get(m, "Grant.MaxCells")); }));
        void Set(string path, object value)
        {
            string? error = kiln.Run(() => Config.All.First(f => f.ModId == "kiln-shaper" && f.Kind == ConfigKind.Server).TrySet(path, value, out var e) ? null : e);
            Assert.Null(error);
            kiln.Step();
        }
        Set("previewFaces", 2000); // not one of the player's limits: nothing to hear
        Assert.Empty(limits);
        Set("builder.maxSelectionCells", 1234L);
        Assert.Equal(1234L, Convert.ToInt64(Assert.Single(limits)));
    }

    [Fact]
    public void New_owners_of_a_known_kept_chunk_are_saved_with_the_world()
    {
        string folder;
        using (var kiln = new KilnHarness(new KilnHarnessOptions { KeepFolder = true }))
        {
            folder = kiln.ServerDirectory;
            var mod = Load(kiln);
            Assert.True(kiln.RunCommand(Join(kiln), "/sh kept").Ok);
            Edit(mod, 11);
            kiln.World.Save();
            Edit(mod, 22);
            kiln.World.Save();
            kiln.Kill();
        }
        try
        {
            using var again = new KilnHarness(new KilnHarnessOptions { ServerDirectory = folder });
            var mod = Load(again);
            Assert.True(again.RunCommand(Join(again), "/sh kept").Ok);
            var area = Assert.Single(((System.Collections.IEnumerable)Kept(mod).GetType().GetMethod(nameof(KeptAreas.Areas))!.Invoke(Kept(mod), null)!).Cast<object>());
            Assert.Equal([11UL, 22UL], (IEnumerable<ulong>)Get(area, "Owners"));
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }

    [Fact]
    public void A_mod_reload_keeps_the_kept_areas()
    {
        using var kiln = new KilnHarness();
        var mod = Load(kiln);
        var ada = Join(kiln);
        Assert.True(kiln.RunCommand(ada, "/sh kept").Ok);
        Edit(mod, 11);
        kiln.Reload(mod, checkCollected: false);
        kiln.Step();
        Assert.True(kiln.RunCommand(ada, "/sh kept").Ok);
        Assert.Equal(1, Get(mod.Instance!, "Server.Services.Kept.Chunks"));
    }
}

/// <summary>The pipeline's own state: what runs, what a cancel or a player leaving reaches, and history depth.</summary>
public sealed class PipelineStateTests
{
    private static readonly EntityId Ada = new(3);
    private readonly FakeWorld world = new();
    private readonly FakePermissions perms = new();
    private readonly OperationRegistry registry = new();
    private readonly ShaperServerSettings settings = new();
    private readonly RequestPipeline pipe;

    public PipelineStateTests()
    {
        var services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => settings, registry);
        pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());
        perms.Grant(Ada, ShaperNodes.Admin);
    }

    private const OperationTraits Fill = OperationTraits.Edits | OperationTraits.NeedsSelection | OperationTraits.Destructive;

    private (TestOp Op, TaskCompletionSource<OperationOutcome> Gate, List<CancellationToken> Seen) Waiting(string id, OperationTraits traits)
    {
        var gate = new TaskCompletionSource<OperationOutcome>();
        var seen = new List<CancellationToken>();
        var op = new TestOp(id, traits) { Body = c => { seen.Add(c.Cancel); return gate.Task; } };
        registry.Register(op);
        pipe.StateOf(Ada).SetSelection(new CuboidSelection(new CellBox(0, 0, 0, 2, 2, 2)));
        return (op, gate, seen);
    }

    private Task<OperationOutcome> Send(string op, uint id = 1) =>
        pipe.Submit(new ShaperCaller(Ada, "Ada"), new ShaperRequest(id, op, null, new ShaperArgs(), RequestFlags.None));

    [Theory]
    [InlineData(0u)]
    [InlineData(5u)]
    public void Cancel_reaches_a_running_copy(uint id)
    {
        var (_, gate, seen) = Waiting("bigcopy", OperationTraits.Read | OperationTraits.NeedsSelection);
        _ = Send("bigcopy", 5);
        Assert.False(pipe.Cancel(Ada, 6));
        Assert.True(pipe.Cancel(Ada, id));
        Assert.True(Assert.Single(seen).IsCancellationRequested);
        gate.SetCanceled();
        Assert.False(pipe.Cancel(Ada, 0));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_running_copy_stops_when_the_player_leaves_or_the_server_stops(bool stopping)
    {
        var (_, _, seen) = Waiting("bigcopy", OperationTraits.Read | OperationTraits.NeedsSelection);
        _ = Send("bigcopy");
        if (stopping) pipe.Clear(); else pipe.Forget(Ada);
        Assert.True(Assert.Single(seen).IsCancellationRequested);
    }

    [Fact]
    public async Task An_edit_that_ends_after_its_player_left_leaves_no_history_to_the_next_one()
    {
        var (_, gate, _) = Waiting("slowedit", Fill);
        var running = Send("slowedit");
        pipe.Forget(Ada);
        // The next player with this entity id waits until the old edit's last commit is dropped.
        var busy = await Send("slowedit");
        Assert.Equal(RefusalCode.Busy, busy.Code);
        Assert.DoesNotContain("water", busy.Text);
        gate.SetResult(OperationOutcome.Done("late", 1, 9));
        await running;
        Assert.Equal(["player:3"], world.Forgotten);
        Assert.NotEqual(RefusalCode.Busy, (await Send("slowedit")).Code);
    }

    [Fact]
    public async Task A_move_whose_player_left_is_put_back_before_their_history_goes()
    {
        var (op, gate, _) = Waiting("move", Fill);
        var others = new TaskCompletionSource(); // another player's undo holds Kiln's queue
        world.HistoryTurn = others.Task;
        HistoryStep? back = null;
        op.Body = async c =>
        {
            Task<HistoryStep?>? putBack = null;
            using var onCancel = c.Cancel.Register(() => putBack = world.UndoEntry(77));
            await gate.Task;
            back = await putBack!;
            return OperationOutcome.Refused(RefusalCode.Failed, "put back");
        };
        var running = Send("move");
        pipe.Forget(Ada);
        gate.SetResult(OperationOutcome.Done(""));
        Assert.Empty(world.Forgotten);
        others.SetResult();
        await running;
        Assert.NotNull(back);
        Assert.Equal(["player:3"], world.Forgotten);
    }

    [Fact]
    public async Task A_copy_that_ends_first_does_not_let_the_next_player_in_early()
    {
        var (_, copy, _) = Waiting("bigcopy", OperationTraits.Read | OperationTraits.NeedsSelection);
        var (_, edit, _) = Waiting("slowedit", Fill);
        var reading = Send("bigcopy", 1);
        var editing = Send("slowedit", 2);
        pipe.Forget(Ada);
        copy.SetCanceled();
        await reading;
        Assert.Equal(RefusalCode.Busy, (await Send("slowedit", 3)).Code);
        edit.SetResult(OperationOutcome.Done("late", 1, 9));
        await editing;
        Assert.NotEqual(RefusalCode.Busy, (await Send("slowedit", 4)).Code);
    }

    private sealed class SlowThenBroken : ShaperOperation, IShaperWarmUp
    {
        public readonly TaskCompletionSource Ready = new();
        public override string Id => "slowbroken";
        public override string DisplayName => "Slow and broken";
        public override ShaperTabs Tab => ShaperTabs.Shape;
        public override OperationTraits Traits => Fill;
        public override string Usage => Id;
        public Task? WarmUp(OperationContext context) => Ready.Task;
        public override OperationFootprint Footprint(OperationContext context, out OperationOutcome? refusal) => throw new FormatException("broken");
        public override Task<OperationOutcome> RunAsync(OperationContext context) => throw new InvalidOperationException("never runs");
    }

    [Fact]
    public async Task A_check_that_throws_after_the_warm_up_still_answers_the_player()
    {
        var op = new SlowThenBroken();
        registry.Register(op);
        pipe.StateOf(Ada).SetSelection(new CuboidSelection(new CellBox(0, 0, 0, 2, 2, 2)));
        var running = Send("slowbroken");
        op.Ready.SetResult();
        var outcome = await running;
        Assert.Equal(RefusalCode.Failed, outcome.Code);
        Assert.Contains("Something went wrong", outcome.Text);
    }

    [Fact]
    public async Task Refusals_say_what_to_do()
    {
        Waiting("slowedit", Fill);
        _ = Send("slowedit", 1);
        Assert.Contains("press Esc to stop it", (await Send("slowedit", 2)).Text);
        foreach (string language in new[] { "en", "ko" })
            Assert.DoesNotContain("{", ShaperLocale.In(language, "errors.tab_not_allowed", "Clear"));
        Assert.Equal("Your group can't use Clear on this server. Ask its owner.",
            ShaperLocale.In("en", "errors.tab_not_allowed", "Clear"));
    }

    [Fact]
    public void The_most_preview_faces_a_server_can_set_is_what_a_client_draws()
    {
        var range = typeof(ShaperServerSettings).GetProperty(nameof(ShaperServerSettings.PreviewFaces))!
            .GetCustomAttributes(typeof(RangeAttribute), false).Cast<RangeAttribute>().Single();
        Assert.Equal(KilnShaper.Preview.SurfacePreview.FaceLimit, range.Max);
    }

    [Fact]
    public async Task A_new_world_never_waits_for_an_edit_of_the_last_one()
    {
        Waiting("slowedit", Fill);
        _ = Send("slowedit");
        pipe.Forget(Ada);
        pipe.Clear();
        registry.Register(new TestOp("quick", OperationTraits.Free));
        Assert.True((await Send("quick")).Ok);
    }

    [Fact]
    public async Task A_changed_history_depth_counts_from_the_next_edit()
    {
        registry.Register(new TestOp("fill", Fill));
        pipe.StateOf(Ada).SetSelection(new CuboidSelection(new CellBox(0, 0, 0, 2, 2, 2)));
        Assert.True((await Send("fill")).Ok);
        Assert.True((await Send("fill")).Ok);
        Assert.Single(world.Depths);
        settings.HistoryEntries = 3;
        settings.HistoryCells = 1000;
        Assert.True((await Send("fill")).Ok);
        Assert.Equal(("player:3", 3, 1000L), world.Depths[^1]);
        Assert.Equal(2, world.Depths.Count);
    }

    [Fact]
    public void Many_separate_areas_are_grouped_quickly()
    {
        // PERF-8: no two chunks touch. Quadratic work took over 6 s for this many; it is well under one now.
        var kept = new KeptAreas();
        int step = kept.ChunkCells * 2;
        for (int x = 0; x < 100; x++)
        for (int y = 0; y < 10; y++)
        for (int z = 0; z < 100; z++)
            kept.Record(new CellBox(x * step, y * step, z * step, 1, 1, 1), 1);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(100_000, kept.Count);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 4);
    }

    [Fact]
    public void Areas_are_worked_out_once_until_the_list_changes()
    {
        var kept = new KeptAreas();
        kept.Record(new CellBox(0, 0, 0, 200, 4, 200), 1);
        var first = kept.Areas();
        Assert.Same(first, kept.Areas());
        kept.Record(new CellBox(0, 0, 0, 4, 4, 4), 1);
        Assert.Same(first, kept.Areas());
        kept.Record(new CellBox(0, 0, 0, 4, 4, 4), 2);
        Assert.Equal([1UL, 2UL], Assert.Single(kept.Areas()).Owners);
        kept.Forget(new CellBox(0, 0, 0, 200, 4, 200));
        Assert.Empty(kept.Areas());
    }
}
