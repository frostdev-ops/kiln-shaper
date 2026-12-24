using Kiln;
using GameClient = Kiln.Client;
using KilnShaper.CommandLine;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;

namespace KilnShaper.Server;

/// <summary>Kiln Shaper's server half: answers the channel's hello, requests and cancels, runs <c>/sh</c> and <c>//</c>
/// commands, sends answers back (over the channel, or straight to the hosting game's own client), keeps the kept-area
/// list per world, and builds the lanes' server features. Every world change goes through <see cref="Pipeline"/>.
/// Tick thread.</summary>
[ServerOnly]
internal sealed class ShaperServer : IShaperReplies, IDisposable
{
    /// <summary>The WorldData key of the kept-area list.</summary>
    public const string KeptKey = "kept-areas";

    /// <summary>Where a kept-area list that couldn't be read is put, so the next save doesn't overwrite it.</summary>
    public const string UnreadableKeptKey = "kept-areas-unreadable";

    private readonly ModContext context;
    private readonly Func<ShaperServerSettings> settings;
    private readonly Dictionary<uint, ChunkJoiner> uploads = [];
    private readonly HashSet<uint> uploadsReported = [];
    private readonly Dictionary<uint, long> uploadedMs = []; // when a player's last part came
    private string groupsReported = "";
    private readonly Dictionary<uint, long> owedNextMs = []; // when to look again for items owed to a player
    private long owedSeen;                                   // IMaterialBank.Debts at the last look
    private readonly HashSet<string> commandNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<CommandRegistration> commands = [];
    private Tools.ShaperCommandTree? trees;
    private bool shRegistered;
    private int doubledCount;
    private bool doublePrefixUnavailable;
    private List<IShaperServerFeature> features = [];
    private NetChannel? channel;
    private uint nextCommandId;
    private string? keptWorld;

    public ShaperServer(ModContext context, Func<ShaperServerSettings> settings)
    {
        this.context = context;
        this.settings = settings;
        Registry = new OperationRegistry();
        var world = new KilnBuildWorld();
        Services = new ShaperServices(world, new KilnWorldGuard(), new KilnPlayerLocator(), settings, Registry,
            log: line => context.Log.Info(line))
        {
            Water = new WaterOps.KilnWater(),
            Tasks = new KilnShaperTasks(context),
            Materials = new KilnMaterialBank(world, line => context.Log.Warn(line)),
        };
        Pipeline = new RequestPipeline(Services, new ShaperPolicy(new KilnPermissionSource(), settings), this,
            nextTick: async () => await context.Scheduler.NextTick());
        Services.LanguageOf = LanguageOf;
        Services.NotifyGrantsChanged = PermissionsChanged;
    }

    public OperationRegistry Registry { get; }

    public ShaperServices Services { get; }

    public RequestPipeline Pipeline { get; }

    /// <summary>Tests: overrides <see cref="Chat.Available"/> during command registration and logging.</summary>
    internal Func<bool> IsChatAvailable { get; init; } = () => Chat.Available;

    /// <summary>Tests: overrides <see cref="Commands.DoubledPrefixAvailable"/> during command registration and logging.</summary>
    internal Func<bool> IsDoubledPrefixAvailable { get; init; } = () => Commands.DoubledPrefixAvailable;

    /// <summary>Tests: where <see cref="Answer"/> puts a long answer in the player's chat (<see cref="AlsoToChat"/>).</summary>
    internal Action<EntityId, string> TellChat { get; init; } = (player, text) => { if (Chat.Available) Chat.Tell(player, text); };

    /// <summary>1.5.1: a long answer of several sentences to a panel or Shaper-mode edit, copy or Blueprint save (a copy with
    /// its notes on what was left out, a cut that names the command to go ahead) also goes to the player's chat, where it
    /// stays to read; the toast fades. Never a preview's answer or a brush stroke's (they come often), a list or help page
    /// the panel shows itself, or a short answer. A chat command's answer is already in chat.</summary>
    internal static bool AlsoToChat(ShaperRequest request, OperationTraits traits, OperationOutcome outcome) =>
        (request.Flags & RequestFlags.Preview) == 0 && (traits & OperationTraits.Brush) == 0 &&
        (request.Op == "copy" || (traits & OperationTraits.Edits) != 0 || (request.Op == "schem" && (traits & OperationTraits.NeedsSelection) != 0)) &&
        outcome.Text.Length >= ChatAnswerLength && outcome.Text.Trim().Contains(". ");

    private static OperationTraits TraitsOf(IShaperOperation op, ShaperRequest request)
    {
        try { return op.TraitsFor(request); }
        catch (ArgumentException) { return op.Traits; }
    }

    /// <summary>The shortest answer <see cref="AlsoToChat"/> puts in chat.</summary>
    internal const int ChatAnswerLength = 100;

    /// <summary>The most answers one player gets in chat in a burst, and the seconds each next one takes (the toast still shows
    /// the rest): a repeating tool, or an admin whose requests have no rate limit, can't fill the chat.</summary>
    internal const int ChatEchoBurst = 3;
    internal const double ChatEchoSeconds = 4;

    /// <summary>Whether <paramref name="state"/>'s player may get one more answer in chat at <paramref name="nowMs"/>.</summary>
    internal static bool TakeChatEcho(PlayerShaperState state, long nowMs)
    {
        lock (state.ChatEcho)
        {
            state.ChatEcho.Configure(ChatEchoBurst, 1 / ChatEchoSeconds);
            return state.ChatEcho.TryTake(nowMs);
        }
    }

    /// <summary>Delivers a message to the hosting game's own client half (on the client main thread), or null.</summary>
    public Action<object>? LocalClient { get; set; }

    /// <summary>Registers nodes, operations, commands and features.</summary>
    public void Start(NetChannel? net)
    {
        channel = net;
        foreach (var (node, description) in ShaperNodes.All)
            Permissions.Register(node, PermissionLevel.Admin, description);
        int found = Registry.Discover(Services, failed: (t, e) => context.Log.Warn($"Kiln Shaper: operation {t.Name} failed to load: {e.Message}"));
        int stubs = ShaperStubs.RegisterMissing(Registry);
        RegisterCommands();
        Registry.Added += op => RegisterDoubled(op.Id);
        features = ShaperFeatures.StartServer(context, Services, (t, e) => context.Log.Warn($"Kiln Shaper: {t.Name} failed to start: {e.Message}"));
        context.Log.Info($"Kiln Shaper server: {found} actions, " + (stubs > 0 ? $"{stubs} still to come, " : "") + $"{features.Count} features.");
        bool chatAvailable = IsChatAvailable();
        ReportGroups();
        int commandCount = (shRegistered ? 1 : 0) + doubledCount;
        bool doubledAvailable = chatAvailable && IsDoubledPrefixAvailable() && !doublePrefixUnavailable;
        context.Log.Info(FormatCommandLog(commandCount, doubledCount, chatAvailable, doubledAvailable, shRegistered));
    }

    // ---- channel ----

    public void OnHello(ShaperHello hello, NetContext net)
    {
        var state = Pipeline.StateOf(net.Player);
        state.Protocol = hello.Protocol;
        state.Brushes = Math.Clamp(hello.Brushes, 1, Tools.ShaperBrushItem.Count);
        state.CopySizeSaid = null;
        Tools.WandHeldServer.Resync(net.Player, hello.ReadsHand, state.Brushes);
        net.Reply(Welcome(net.Player, hello.Protocol));
    }

    public void OnRequest(ShaperRequest request, NetContext net) => _ = Answer(Caller(net.Player, false), request);

    /// <summary>A client said its player's game language: what the server sends them is in it from now on. A player who
    /// already said hello hears their grant again (its sentence is in their language).</summary>
    public void OnLanguage(ShaperLanguage language, NetContext net) => Language(net.Player, language.Language);

    public void OnCancel(ShaperCancel cancel, NetContext net) => Pipeline.Cancel(net.Player, cancel.Id);

    public void OnChunk(ShaperChunk chunk, NetContext net) => Upload(net.Player, chunk);

    /// <summary>The largest upload: what its one reader, the site import, takes.</summary>
    internal const int MaxUploadBytes = Core.Schematics.SchematicSiteMetadata.MaxMetadataBytes;

    /// <summary>How long an upload nobody finishes or asks for is kept.</summary>
    internal const long UploadIdleMs = 60_000;

    /// <summary>Tests: the clock uploads go stale by.</summary>
    internal Func<long> UploadClock { get; init; } = () => Environment.TickCount64;

    /// <summary>One part of a payload a request will name. No request answers for it, so it is checked here: only a player who
    /// may import may upload (anyone else's parts are dropped; their request hears why), one finished payload waits per
    /// player (a newer one replaces it) for about a minute, and a broken upload is logged once per player.</summary>
    internal void Upload(EntityId player, ShaperChunk chunk)
    {
        DropIdleUploads();
        if (player.IsNone || Pipeline.Grant(player) is not { CanUse: true, Import: true })
        {
            uploads.Remove(player.Value);
            return;
        }
        uploadedMs[player.Value] = UploadClock();
        if (!uploads.TryGetValue(player.Value, out var joiner)) uploads[player.Value] = joiner = new ChunkJoiner(MaxUploadBytes);
        var payload = joiner.Add(chunk, out var error);
        if (error is not null && uploadsReported.Add(player.Value))
            context.Log.Warn($"Kiln Shaper: upload from player {player.Value} dropped: {error}");
        if (payload is null) return;
        var state = Pipeline.StateOf(player);
        DropPayloads(state);
        state.Extra[PayloadKey(chunk.Id)] = payload;
    }

    private static void DropPayloads(PlayerShaperState state)
    {
        foreach (string old in state.Extra.Keys.Where(k => k.StartsWith(PayloadPrefix, StringComparison.Ordinal)).ToArray()) state.Extra.Remove(old);
    }

    private void DropIdleUploads()
    {
        if (uploadedMs.Count == 0) return;
        long now = UploadClock();
        foreach (uint player in uploadedMs.Where(u => now - u.Value >= UploadIdleMs).Select(u => u.Key).ToArray())
        {
            uploadedMs.Remove(player);
            uploads.Remove(player);
            if (Pipeline.TryGetState(new EntityId(player), out var state)) DropPayloads(state);
        }
    }

    /// <summary>The memory a player's uploads hold, in bytes (tests).</summary>
    internal long UploadBytes(EntityId player) => uploads.TryGetValue(player.Value, out var joiner) ? joiner.Buffered : 0;

    /// <summary>The <see cref="PlayerShaperState.Extra"/> key of a finished upload (a request's <c>Payload</c>).</summary>
    public static string PayloadKey(uint id) => PayloadPrefix + id;

    private const string PayloadPrefix = "payload.";

    /// <summary>The hosting game's own client: hello.</summary>
    public void LocalHello(EntityId player, ShaperHello hello)
    {
        var state = Pipeline.StateOf(player);
        state.Protocol = hello.Protocol;
        state.Brushes = Math.Clamp(hello.Brushes, 1, Tools.ShaperBrushItem.Count);
        state.CopySizeSaid = null;
        Tools.WandHeldServer.Resync(player, hello.ReadsHand, state.Brushes);
        SendTo(player, Welcome(player, hello.Protocol));
    }

    /// <summary>The hosting game's own client: its game language.</summary>
    public void LocalLanguage(EntityId player, string language) => Language(player, language);

    private void Language(EntityId player, string language)
    {
        if (!Pipeline.SetLanguage(player, language)) return;
        var state = Pipeline.StateOf(player);
        if (state.Protocol != 0) SendTo(player, Welcome(player, state.Protocol));
    }

    /// <summary>The hosting game's own client: a request.</summary>
    public void LocalRequest(EntityId player, ShaperRequest request) => _ = Answer(Caller(player, false), request);

    /// <summary>The hosting game's own client: a cancel.</summary>
    public void LocalCancel(EntityId player, uint id) => Pipeline.Cancel(player, id);

    private ShaperWelcome Welcome(EntityId player, int protocol)
    {
        var welcome = WelcomeNow(player, protocol);
        if (Pipeline.TryGetState(player, out var state)) state.Welcomed = welcome;
        return welcome;
    }

    private ShaperWelcome WelcomeNow(EntityId player, int protocol)
    {
        if (protocol != ShaperProtocol.Version)
            return new ShaperWelcome(ShaperProtocol.Version, ShaperGrant.None with { Text = ShaperProtocol.MismatchIn(LanguageOf(player)) });
        var world = Services.World;
        return world.Available
            ? new ShaperWelcome(ShaperProtocol.Version, Pipeline.Grant(player), world.CellSize, world.Origin)
            : new ShaperWelcome(ShaperProtocol.Version, Pipeline.Grant(player));
    }

    private async Task Answer(ShaperCaller caller, ShaperRequest request)
    {
        OperationOutcome outcome;
        try { outcome = await Submit(caller, request); }
        catch (Exception e)
        {
            context.Log.Warn($"Kiln Shaper: request {request.Op} failed: {e.Message}");
            outcome = OperationOutcome.Refused(RefusalCode.Failed, ShaperLocale.In(LanguageOf(caller.Player), "errors.something_went_wrong"));
        }
        if (outcome.Ok)
            SendTo(caller.Player, new ShaperResult(request.Id, request.Op, true, outcome.CellsChanged, outcome.JournalId, outcome.Text,
                WithCopySize(caller.Player, outcome.Data) ?? outcome.Data ?? ShaperArgs.Empty, outcome.Names));
        else SendTo(caller.Player, new ShaperRefusal(request.Id, request.Op, outcome.Code, outcome.Text, outcome.Names, outcome.Data));
        if (Registry.TryGet(request.Op, out var op) && AlsoToChat(request, TraitsOf(op, request), outcome) &&
            Pipeline.TryGetState(caller.Player, out var state) && TakeChatEcho(state, Environment.TickCount64))
            TellChat(caller.Player, outcome.Text);
    }

    /// <summary>Gives a player the materials of an edit that ended after they left. Looked up with a request of theirs, at
    /// most once a minute (their bag may have been too full for all of it).</summary>
    private async Task ReturnOwed(EntityId player)
    {
        long now = Environment.TickCount64;
        // A build that ended just now left something for a player who may be back already, and have asked before it ended.
        if (Services.Materials.Debts is var debts && debts != owedSeen) { owedSeen = debts; owedNextMs.Clear(); }
        if (player.IsNone || owedNextMs.TryGetValue(player.Value, out long next) && now < next) return;
        owedNextMs[player.Value] = now + 60_000;
        try
        {
            var back = await Services.Materials.ReturnOwedAsync(player);
            if (back.Count == 0) return;
            string language = Pipeline.TryGetState(player, out var state) ? state.Language ?? ShaperLocale.English : ShaperLocale.English;
            string list = string.Join(", ", back.Select(g => ShaperLocale.In(language, "ops.cost.item_count", g.Name, g.Count)));
            TellChat(player, ShaperLocale.In(language, "ops.cost.owed_returned", list));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            context.Log.Warn($"Kiln Shaper: materials owed to player {player.Value} could not be returned: {e.Message}");
        }
    }

    /// <summary>Runs a request through the pipeline, with the kept-area list of the world that is open.</summary>
    private async Task<OperationOutcome> Submit(ShaperCaller caller, ShaperRequest request)
    {
        LoadKept();
        DropIdleUploads();
        var outcome = await Pipeline.Submit(caller, request);
        // The player may have left meanwhile: their state must not come back, nor the minute between two looks at what they are owed.
        if (!Pipeline.TryGetState(caller.Player, out var state)) return outcome;
        _ = ReturnOwed(caller.Player);
        if (request.Payload != 0) state.Extra.Remove(PayloadKey(request.Payload));
        return outcome;
    }

    /// <summary>The language <paramref name="player"/> reads: what their client said, else English.</summary>
    private string LanguageOf(EntityId player) =>
        Pipeline.TryGetState(player, out var state) ? state.Language ?? ShaperLocale.English : ShaperLocale.English;

    // ---- commands ----

    private void RegisterCommands()
    {
        shRegistered = false;
        doubledCount = 0;
        doublePrefixUnavailable = false;
        bool chatAvailable = IsChatAvailable();
        bool doubledPrefixAvailable = IsDoubledPrefixAvailable();
        if (!chatAvailable) return;
        // s1-tools: // commands that take materials or schematic names get typed trees with Tab completion.
        if (doubledPrefixAvailable)
        {
            // Blueprint names to complete: the typing player's server copies and the server library (M11), cached by the library.
            Tools.ShaperCommandTree.SchematicNames ??= Ops.SchemNames.For;
            trees = new Tools.ShaperCommandTree(Services, CanPourWater, RunCommand, m => context.Log.Warn(m));
        }
        shRegistered = RegisterShCommand();
        if (!doubledPrefixAvailable) return;
        foreach (var op in Registry.All)
        {
            if (doublePrefixUnavailable) break;
            RegisterDoubled(op.Id);
        }
        if (!doublePrefixUnavailable) RegisterDoubled("blueprint");
        if (!doublePrefixUnavailable) RegisterDoubled("bp");
    }

    private bool RegisterShCommand()
    {
        // Kiln's command list has one description per command, not one per player: the server's own language (en-us on a
        // dedicated server; the host's on a hosted game).
        string usage = ShaperLocale.Get("commands.sh_usage");
        string description = ShaperLocale.Get("commands.sh_description");
        try
        {
            commands.Add(Commands.Register("sh", c => RunCommand(c, null), CommandPermission.Everyone, usage, description, "shaper"));
            return true;
        }
        catch (InvalidOperationException e) when (Tools.ShaperCommandTree.IsCommandConflict("sh", "shaper"))
        {
            if (Commands.Find("sh") is null)
            {
                context.Log.Warn($"Kiln Shaper: /shaper is taken ({e.Message}); /sh still works.");
                try
                {
                    commands.Add(Commands.Register("sh", c => RunCommand(c, null), CommandPermission.Everyone, usage, description));
                    return true;
                }
                catch (InvalidOperationException retryEx) when (Tools.ShaperCommandTree.IsCommandConflict("sh"))
                {
                    context.Log.Warn($"Kiln Shaper: /sh is taken ({retryEx.Message}).");
                    return false;
                }
                catch (Exception retryEx) when (retryEx is KilnUnavailableException or ArgumentException)
                {
                    context.Log.Warn($"Kiln Shaper: /sh is unavailable ({retryEx.Message}).");
                    return false;
                }
            }
            context.Log.Warn($"Kiln Shaper: /sh is taken ({e.Message}).");
            return false;
        }
        catch (Exception e) when (e is KilnUnavailableException or ArgumentException)
        {
            context.Log.Warn($"Kiln Shaper: /sh is unavailable ({e.Message}).");
            return false;
        }
    }

    /// <summary>Formats the startup command-registration INFO log line.</summary>
    internal static string FormatCommandLog(int total, int doubled, bool chatAvailable, bool doubledAvailable) =>
        FormatCommandLog(total, doubled, chatAvailable, doubledAvailable, shAvailable: chatAvailable && total > doubled);

    /// <summary>Formats the startup command-registration INFO log line.</summary>
    internal static string FormatCommandLog(int total, int doubled, bool chatAvailable, bool doubledAvailable, bool shAvailable)
    {
        if (!chatAvailable)
            return "Kiln Shaper commands: 0 registered (0 // commands; chat unavailable, /sh fallback unavailable).";
        string shStatus = shAvailable ? "/sh fallback available" : "/sh fallback unavailable";
        if (!doubledAvailable)
            return $"Kiln Shaper commands: {total} registered ({doubled} // commands, double-prefix unavailable; {shStatus}).";
        return $"Kiln Shaper commands: {total} registered ({doubled} // commands; {shStatus}).";
    }

    /// <summary>Whether Tab offers <c>water</c> to a player: an admin, or <c>shaper.water.fill</c> (read at each keystroke, so a
    /// node given or taken shows at once). Not the console: water is poured where a player stands.</summary>
    private bool CanPourWater(EntityId player) => !player.IsNone &&
        (Pipeline.Policy.Permissions.Has(player, ShaperNodes.Admin) || Pipeline.Policy.Permissions.Has(player, ShaperNodes.WaterFill));

    internal bool RegisterDoubled(string id)
    {
        if (id.Contains('.') || !IsChatAvailable() || !IsDoubledPrefixAvailable() || doublePrefixUnavailable || commandNames.Contains(id))
            return false;
        if (trees is not null)
        {
            var treeResult = trees.TryRegisterDetailed(id, shRegistered, out string? prefixReason);
            if (treeResult == Tools.ShaperCommandTree.RegistrationOutcome.Registered)
            {
                commandNames.Add(id);
                doubledCount++;
                return true;
            }
            if (treeResult == Tools.ShaperCommandTree.RegistrationOutcome.Failed)
            {
                if (prefixReason is not null) MarkDoublePrefixUnavailable(prefixReason);
                return false;
            }
        }
        string name = "/" + id;
        string? usage = id == "wand" ? "[mode|off]" : null;
        string description = id == "wand"
            ? ShaperLocale.Get("commands.wand_description")
            : ShaperLocale.Get("commands.description", id);
        string fallback = shRegistered ? $"; /sh {id} still works." : ".";
        try
        {
            commands.Add(Commands.Register(name, c => RunCommand(c, id), CommandPermission.Everyone, usage,
                description)); // one description for everyone: the server's language, as above
            commandNames.Add(id);
            doubledCount++;
            return true;
        }
        catch (KilnUnavailableException e)
        {
            if (Tools.ShaperCommandTree.IsDoublePrefixUnavailable(e))
                MarkDoublePrefixUnavailable(e.Message);
            else
                context.Log.Warn($"Kiln Shaper: //{id} is unavailable ({e.Message}){fallback}");
            return false;
        }
        catch (InvalidOperationException e) when (Tools.ShaperCommandTree.IsCommandConflict(name))
        {
            context.Log.Warn($"Kiln Shaper: //{id} is taken ({e.Message}){fallback}");
            return false;
        }
        catch (ArgumentException e)
        {
            context.Log.Warn($"Kiln Shaper: //{id} could not be registered ({e.Message}){fallback}");
            return false;
        }
    }

    private void MarkDoublePrefixUnavailable(string? reason = null)
    {
        if (doublePrefixUnavailable) return;
        doublePrefixUnavailable = true;
        string suffix = shRegistered ? "; /sh fallback still works." : ".";
        context.Log.Warn(string.IsNullOrWhiteSpace(reason)
            ? $"Kiln Shaper: // commands are unavailable{suffix}"
            : $"Kiln Shaper: // commands are unavailable ({reason}){suffix}");
    }

    private void RunCommand(CommandContext c, string? op)
    {
        var player = c.Source.Player;
        if (player.IsNone)
        {
            c.Fail(ShaperLocale.In(ShaperLocale.English, "chat.sh.players_only")); // the console: no player, no language
            return;
        }
        string language = LanguageOf(player);
        var parsed = ShaperCommandLine.Parse(c.Args, op, settings().TemporaryByDefault, out var error, language);
        if (parsed is null)
        {
            c.Fail(error);
            return;
        }
        if (parsed.Op == "cancel")
        {
            c.Reply(Pipeline.Cancel(player, 0) ? ShaperLocale.In(language, "chat.sh.canceling") : ShaperLocale.In(language, "chat.sh.nothing_running"));
            return;
        }
        var caller = Caller(player, true, c.Source.Name);
        var request = new ShaperRequest(0x8000_0000u | ++nextCommandId, parsed.Op, null, parsed.Args, parsed.Flags);
        var task = Submit(caller, request);
        if (task.IsCompleted)
        {
            Respond(c, request, task.Result);
            return;
        }
        c.Reply(ShaperLocale.In(language, "chat.sh.working"));
        _ = Later(task, request, player);
    }

    private void Respond(CommandContext c, ShaperRequest request, OperationOutcome outcome)
    {
        ForwardMode(c.Source.Player, request, outcome);
        if (outcome.Ok) c.Reply(outcome.Text);
        else c.Fail(outcome.Text);
    }

    private async Task Later(Task<OperationOutcome> task, ShaperRequest request, EntityId player)
    {
        var outcome = await task;
        ForwardMode(player, request, outcome);
        if (Chat.Available) Chat.Tell(player, outcome.Text);
    }

    /// <summary>A command whose result the player's client acts on (wand: Shaper mode; <see cref="ClientCommand"/>: a
    /// client-run command) also goes to the client.</summary>
    private void ForwardMode(EntityId player, ShaperRequest request, OperationOutcome outcome)
    {
        if (!outcome.Ok) return;
        var copy = WithCopySize(player, outcome.Data);
        if (copy is not null || ToClient(outcome))
            SendTo(player, new ShaperResult(request.Id, request.Op, true, 0, 0, outcome.Text, copy ?? outcome.Data!));
    }

    /// <summary><paramref name="data"/> with the size of the player's copy, when their client hasn't heard this size yet; else null.
    /// Every answer is asked, so whatever changed the copy (a copy, a turn, a Blueprint, a typed command) says it.</summary>
    internal ShaperArgs? WithCopySize(EntityId player, ShaperArgs? data)
    {
        if (!Pipeline.TryGetState(player, out var state) || state.Protocol == 0) return null;
        string size = (state.Clipboard as ClipboardStore)?.Value is { Bounds: var b } ? ShaperArgs.FormatCell(new(b.SizeX, b.SizeY, b.SizeZ)) : "none";
        if (size == (state.CopySizeSaid ?? "none")) return null;
        state.CopySizeSaid = size;
        var said = new ShaperArgs();
        if (data is not null) foreach (var (key, value) in data.Items) said.Set(key, value);
        return said.Set(ShaperProtocol.CopySizeKey, size);
    }

    /// <summary>Whether a command's result has to reach the player's client half.</summary>
    internal static bool ToClient(OperationOutcome outcome) =>
        outcome.Ok && (outcome.Data?.Get(WandOperation.ModeKey) is not null || outcome.Data?.Get(ClientCommand.Key) is not null ||
            outcome.Data?.Get(ClipboardOperation.TurnedKey) is not null);

    // ---- events ----

    public void PlayerLeft(EntityId player)
    {
        Pipeline.Forget(player);
        uploads.Remove(player.Value);
        uploadsReported.Remove(player.Value);
        uploadedMs.Remove(player.Value);
        owedNextMs.Remove(player.Value);
        Services.Schematics.Forget(player);
    }

    public void PermissionsChanged()
    {
        foreach (var player in Players.Available ? Players.All.Select(p => p.Entity).ToArray() : [])
            if (Pipeline.TryGetState(player, out var s) && s.Protocol != 0)
                SendTo(player, Welcome(player, s.Protocol));
    }

    /// <summary>kiln-shaper-server.json was edited, or a setting was changed in the game: players who are online hear their
    /// new limits (their panel shows them). Those whose limits stay the same hear nothing, so what they have open stays as it
    /// is. Every check reads the settings itself.</summary>
    public void SettingsChanged()
    {
        ReportGroups();
        foreach (var player in Players.Available ? Players.All.Select(p => p.Entity).ToArray() : [])
            if (Pipeline.TryGetState(player, out var s) && s.Protocol != 0 && s.Welcomed != WelcomeNow(player, s.Protocol))
                SendTo(player, Welcome(player, s.Protocol));
    }

    /// <summary>Tells the log which lines of the settings' <c>groups</c> name no tier, once per change: the owner would not
    /// notice otherwise that a group got other limits than they wrote.</summary>
    private void ReportGroups()
    {
        var unreadable = settings().UnreadableGroups();
        string all = string.Join('\n', unreadable);
        if (all == groupsReported) return;
        groupsReported = all;
        foreach (string line in unreadable)
            context.Log.Warn($"Kiln Shaper: can't read \"{line}\" under groups in kiln-shaper-server.json. Write <group>=<tier>, " +
                "with admin, trusted, builder or limited as the tier. Until then that group gets limited.");
    }

    /// <summary>The world is about to be saved: the kept-area list goes with it. Kiln stores mod data with the world file, so
    /// once per save is enough, and a brush dab or an edit never pays for it.</summary>
    public void WorldSaving() => SaveKept();

    public void Stopping()
    {
        SaveKept();
        Pipeline.Clear();
        uploads.Clear();
        uploadsReported.Clear();
        uploadedMs.Clear();
        owedNextMs.Clear();
        (Services.Guard as KilnWorldGuard)?.Reset();
        keptWorld = null;
        Services.Kept.Clear();
        Services.Schematics.Clear(); // a hosted world's next one is the same process: its players would find the last world's copies
    }

    // ---- kept areas ----

    private void LoadKept()
    {
        string? world;
        try { world = WorldData.WorldId; }
        catch (KilnUnavailableException) { return; }
        LoadKept(world, StoredKept);
    }

    private static KeptAreasData? StoredKept()
    {
        if (!Capabilities.Is("kiln.saves")) return null;
        try { return WorldData.TryGet<KeptAreasData>(KeptKey, out var data) ? data : null; }
        catch (InvalidDataException e)
        {
            if (!WorldData.TryGet<System.Text.Json.Nodes.JsonNode>(KeptKey, out var raw)) throw;
            WorldData.Set(UnreadableKeptKey, raw);
            throw new InvalidDataException($"{e.Message} It stays in the world's data as \"{UnreadableKeptKey}\"", e);
        }
    }

    internal void LoadKept(string? world, Func<KeptAreasData?> stored)
    {
        if (world is null || world == keptWorld) return;
        // A new world has no id before its first save: what was edited until then is this world's (a stopping server clears
        // the list), so it stays when nothing is stored.
        bool first = keptWorld is null;
        keptWorld = world;
        Services.Kept.UseCellSize(Services.World.CellSize);
        try
        {
            var data = stored();
            if (data is not null || !first) Services.Kept.Load(data);
        }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException or InvalidDataException or System.Text.Json.JsonException)
        {
            context.Log.Warn($"Kiln Shaper: the kept-area list could not be read ({e.Message}); starting a new one.");
            Services.Kept.Clear();
        }
    }

    private void SaveKept()
    {
        if (!Services.Kept.Unsaved) return;
        LoadKept(); // a new world's first save: it has an id now
        if (keptWorld is null) return;
        try
        {
            WorldData.Set(KeptKey, Services.Kept.Data());
            Services.Kept.Saved();
        }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException)
        {
            context.Log.Warn($"Kiln Shaper: the kept-area list could not be saved ({e.Message}).");
        }
    }

    // ---- sending ----

    private ShaperCaller Caller(EntityId player, bool fromCommand, string? name = null)
    {
        var p = Players.Available ? Players.Find(player) : null;
        return new ShaperCaller(player, name ?? p?.Name ?? $"player {player.Value}", p?.SteamId ?? 0, fromCommand);
    }

    /// <summary>Tests: sees every message sent to a player.</summary>
    internal Action<EntityId, object>? OnSend { get; set; }

    private void SendTo<T>(EntityId player, T message) where T : INetMessage<T>
    {
        OnSend?.Invoke(player, message);
        if (LocalClient is { } local && GameClient.IsHosting && player == GameClient.LocalPlayer)
        {
            object boxed = message;
            GameClient.Post(() => local(boxed));
            return;
        }
        channel?.SendTo(player, message);
    }

    void IShaperReplies.Progress(EntityId player, ShaperProgress progress) => SendTo(player, progress);

    void IShaperReplies.Preview(EntityId player, ShaperPreviewPage page) => SendTo(player, page);

    void IShaperReplies.Selection(EntityId player, ShaperSelectionState state) => SendTo(player, state);

    public void Dispose()
    {
        ShaperFeatures.Stop(features, (t, e) => context.Log.Warn($"Kiln Shaper: {t.Name} failed to stop: {e.Message}"));
        foreach (var c in commands) c.Dispose();
        commands.Clear();
        commandNames.Clear();
        trees?.Dispose();
        trees = null;
        shRegistered = false;
        doubledCount = 0;
        doublePrefixUnavailable = false;
        Pipeline.Clear();
        SaveKept(); // a mod reload: the next instance reads it back
    }
}
