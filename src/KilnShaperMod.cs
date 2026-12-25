using Kiln;
using GameClient = Kiln.Client;
using KilnShaper.Client;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper;

/// <summary>Kiln Shaper's entry: the client half (Shaper mode, selection, preview, panel) and the server half (the request
/// pipeline and every world change), wired in <see cref="OnLoad"/>. The server half answers on a dedicated server and on
/// a hosting game; a joined client only asks. One channel carries both directions.</summary>
public sealed class KilnShaperMod : Mod, IShaperTransport
{
    private ShaperServer? server;

    /// <summary>The server half (tests).</summary>
    internal ShaperServer? Server => server;

    private ShaperClient? client;
    private NetChannel? channel;
    private IDisposable? texts;

    /// <inheritdoc />
    public override void OnLoad()
    {
        // Every text a player reads: Kiln's mod texts (locales/<language>.json), through ShaperLocale (src/Texts/ShaperLocale.cs).
        texts = ShaperLocale.Install(new KilnTextSource(Text, TextIn));
        // Sphere, cylinder and outline selections come from core (M2).
        Adapters.CoreSelection.Register();
        // s1-tools: the Shaper Wand item, on both halves (its look on the client, its id for the held check on the server).
        Tools.ShaperWandItem.Define(Log);
        // s3-brush: the Shaper Brush item, the same way.
        Tools.ShaperBrushItem.Define(Log);
        // Shaper's own invisible walls and floors, on both halves and before a save is read: it names its objects' templates.
        Props.InvisiblePieces.Define(Log.Warn);
        var serverSettings = Config.Register<ShaperServerSettings>(ConfigKind.Server);
        server = new ShaperServer(Context, () => serverSettings.Value);
        serverSettings.Changed += _ => server?.SettingsChanged();
        if (GameClient.IsClient)
            client = new ShaperClient(Context, this, Config.Register<ShaperClientSettings>(ConfigKind.Client));

        if (Network.Available)
        {
            var c = client;
            var s = server;
            channel = ShaperProtocol.Open(new ShaperHandlers
            {
                Hello = s.OnHello,
                Request = s.OnRequest,
                Cancel = s.OnCancel,
                Chunk = (m, ctx) => { if (ctx.Direction == NetDirection.ToServer) s.OnChunk(m, ctx); },
                Language = s.OnLanguage,
                Welcome = c is null ? null : (m, _) => c.OnWelcome(m),
                Selection = c is null ? null : (m, _) => c.OnSelection(m),
                Progress = c is null ? null : (m, _) => c.OnProgress(m),
                Result = c is null ? null : (m, _) => c.OnResult(m),
                Refusal = c is null ? null : (m, _) => c.OnRefusal(m),
                Preview = c is null ? null : (m, _) => c.OnPreview(m),
            });
            if (c is not null) channel.Ready += _ => { if (GameClient.IsRemote) c.OnReady(); };
        }
        else Log.Warn("Kiln Shaper: Kiln's networking is off here; Shaper works only through /sh commands.");

        if (client is { } local) server.LocalClient = local.Receive;
        server.Start(channel);
        client?.Start();
        Log.Info("Kiln Shaper loaded.");
    }

    // ---- IShaperTransport: the client half reaching the server half ----

    bool IShaperTransport.CanSend => GameClient.IsRemote ? channel?.ReachesServer == true : GameClient.IsHosting && !GameClient.LocalPlayer.IsNone;

    void IShaperTransport.Hello(ShaperHello hello)
    {
        if (GameClient.IsRemote) channel?.SendToServer(hello);
        else if (GameClient.IsHosting) Local((s, p) => s.LocalHello(p, hello));
    }

    void IShaperTransport.Language(string language)
    {
        if (GameClient.IsRemote) channel?.SendToServer(new ShaperLanguage(language));
        else if (GameClient.IsHosting) Local((s, p) => s.LocalLanguage(p, language));
    }

    void IShaperTransport.Request(ShaperRequest request)
    {
        if (GameClient.IsRemote) channel?.SendToServer(request);
        else if (GameClient.IsHosting) Local((s, p) => s.LocalRequest(p, request));
    }

    void IShaperTransport.Cancel(uint id)
    {
        if (GameClient.IsRemote) channel?.SendToServer(new ShaperCancel(id));
        else if (GameClient.IsHosting) Local((s, p) => s.LocalCancel(p, id));
    }

    private void Local(Action<ShaperServer, EntityId> run)
    {
        var player = GameClient.LocalPlayer;
        uint session = GameClient.ServerWorldSession;
        Context.Scheduler.Post(() =>
        {
            if (server is { } s && GameClient.IsHosting && session == GameClient.ServerWorldSession && !player.IsNone) run(s, player);
        });
    }

    // ---- events ----

    [Subscribe]
    private void OnPlayerLeft(PlayerLeftEvent e) => server?.PlayerLeft(e.Player.Entity);

    [Subscribe]
    private void OnServerStopping(ServerStoppingEvent e) => server?.Stopping();

    [Subscribe]
    private void OnWorldSaving(WorldSavingEvent e) => server?.WorldSaving();

    [Subscribe]
    private void OnBuilt(BuildEditEvent e)
    {
        if (e.Origin == Context.Info.Id && e.Result is { Changed: true, Kept: true } && !e.Actor.IsNone) server?.Pipeline.Wrote(e.Actor, e.Box);
    }

    [Subscribe]
    private void OnPermissionsChanged(PermissionsChangedEvent e) => server?.PermissionsChanged();

    [Subscribe]
    private void OnFrame(RenderFrameEvent e) => client?.OnFrame(e);

    /// <inheritdoc />
    public override void OnUnload()
    {
        client?.Dispose();
        client = null;
        server?.Dispose();
        server = null;
        channel?.Dispose();
        channel = null;
        texts?.Dispose();
        texts = null;
    }
}
