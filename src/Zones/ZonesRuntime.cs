using System.Collections.Concurrent;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Protocol;
using KilnShaper.Server;
using GameClient = Kiln.Client;

namespace KilnShaper.Zones;

/// <summary>Optional channel for rule notices, including players not allowed to use the editor. It carries no requests.</summary>
public sealed record ZoneNotice(string Text) : INetMessage<ZoneNotice>
{
    public void Encode(NetWriter writer) => writer.String(Text);
    public static ZoneNotice Decode(ref NetReader reader) => new(reader.String(512));
}

/// <summary>One short notice per player per two seconds. Player leave and unload drop the state.</summary>
public sealed class ZoneNoticeThrottle
{
    private readonly Dictionary<uint, long> next = [];
    public bool Take(EntityId player, long now)
    {
        if (player.IsNone || (next.TryGetValue(player.Value, out long at) && now < at)) return false;
        next[player.Value] = now + 2000; return true;
    }
    public void Forget(EntityId player) => next.Remove(player.Value);
    public void Clear() => next.Clear();
}

/// <summary>Both hosted halves share one registration; remote clients open the same optional receive-only channel.
/// A hosting player's notice takes an in-process queue, like Shaper's main transport, not a fake network peer.</summary>
internal static class ZonesNoticeChannel
{
    private static readonly object gate = new();
    private static int users;
    private static NetChannel? channel;
    internal static event Action<ZoneNotice>? Received;
    internal static void Acquire()
    {
        lock (gate)
        {
            if (users++ == 0 && Network.Available)
                channel = Network.Channel("kiln-shaper:zones", "1", required: false, maxMessageBytes: 1024)
                    .Register<ZoneNotice>((notice, _) => Received?.Invoke(notice), NetDirection.ToClient);
        }
    }
    internal static void Release()
    {
        lock (gate)
        { if (users > 0 && --users == 0) { channel?.Dispose(); channel = null; } }
    }
    internal static void Send(EntityId player, string text)
    {
        var notice = new ZoneNotice(text);
        if (GameClient.IsHosting && GameClient.LocalPlayer == player) Received?.Invoke(notice);
        else if (channel?.SendTo(player, notice) != true && Chat.Available) Chat.Tell(player, text);
    }
}

/// <summary>Starts the persistent Kiln rule/altar services and forwards refusal events. No enforcement duplicated here.</summary>
[ServerOnly]
public sealed class ZonesServerRuntime : IShaperServerFeature
{
    private readonly List<EventSubscription> subscriptions = [];
    private readonly ZoneNoticeThrottle throttle = new();
    private bool disposed;
    public ZonesServerRuntime(ModContext context, ShaperServices services)
    {
        // Available starts the saved policy books even before a hosted world is loaded.
        _ = RuleZones.Available; _ = AltarClasses.Available;
        ZonesNoticeChannel.Acquire();
        // Each notice in the language of the player it stops (their client's; English for an older client).
        string languageOf(EntityId player) => services.LanguageOf(player);
        subscriptions.Add(Events.On<RuleZoneRefusedEvent>(e =>
        { if (e.Zone.Owner == "kiln-shaper") Say(e.Player, ZonesText.Refusal(e.Rule, e.Zone.DisplayName, e.MovedTo is not null, languageOf(e.Player))); }));
        subscriptions.Add(Events.On<PlayerRuleZoneChangedEvent>(e =>
        { if ((e.Rules & ZoneRules.NoGlider) != 0 && e.To is { Owner: "kiln-shaper" } z) Say(e.Player, ZonesText.Refusal(ZoneRules.NoGlider, z.DisplayName, false, languageOf(e.Player))); }));
        subscriptions.Add(Events.On<AltarTeleportRefusedEvent>(e =>
        { if (e.Altar.Owner == "kiln-shaper") Say(e.Player, ShaperLocale.In(languageOf(e.Player), "zones.notices.no_fast_travel")); }));
        subscriptions.Add(Events.On<PlayerLeftEvent>(e => throttle.Forget(e.Player.Entity)));
        subscriptions.Add(Events.On<ServerStoppingEvent>(_ => throttle.Clear()));
    }
    private void Say(EntityId player, string text)
    { if (!disposed && throttle.Take(player, Environment.TickCount64)) ZonesNoticeChannel.Send(player, text); }
    public void Dispose()
    {
        if (disposed) return; disposed = true;
        foreach (var s in subscriptions) s.Dispose(); subscriptions.Clear(); throttle.Clear(); ZonesNoticeChannel.Release();
    }
}

/// <summary>Client tick owns catalog changes and toast delivery; render only reads the locked snapshot.</summary>
[ClientOnly]
public sealed class ZonesClientRuntime : IShaperClientFeature
{
    private readonly IShaperSession session;
    private readonly Func<bool> modeActive;
    private readonly ZonesViewModel model;
    private readonly ConcurrentQueue<ZoneNotice> notices = new();
    private readonly EventSubscription render;
    private uint worldSession;
    private bool disposed;
    private readonly TickGuard tickGuard;
    public ZonesClientRuntime(ModContext context, IShaperSession session, Func<bool> modeActive)
    {
        tickGuard = TickGuard.For(context);
        this.session = session; this.modeActive = modeActive; model = ZonesViewModel.For(session);
        session.Result += OnResult; session.Refusal += OnRefusal;
        ZonesNoticeChannel.Acquire(); ZonesNoticeChannel.Received += OnNotice;
        GameClient.Tick += Tick;
        render = Events.On<RenderFrameEvent>(Frame, EventPriority.High); // before the ring and the strip are drawn, so they lie over it
    }
    private void OnResult(ShaperResult result) => model.Enqueue(result);
    private void OnRefusal(ShaperRefusal refusal) => model.Enqueue(refusal);
    private void OnNotice(ZoneNotice notice) { if (!disposed) notices.Enqueue(notice); }
    // hotfix-101: a failure is logged once and never makes Kiln drop the handler.
    private void Tick(in TickInfo tick) => tickGuard.Run("zones", TickZones);
    private void TickZones()
    {
        if (disposed) return;
        lock (model.Gate)
        {
            if (!GameClient.InGame || worldSession != GameClient.ClientWorldSession || !session.Connected)
            {
                model.Clear(); while (notices.TryDequeue(out _)) { }
                worldSession = GameClient.ClientWorldSession;
                return;
            }
            model.ReadReplies(session, Environment.TickCount64);
            if (model.Watched(session.Grant.Admin, modeActive(), Environment.TickCount64)) model.Refresh(session, Environment.TickCount64);
            if (!session.Grant.CanUse || (session.Grant.Tabs & ShaperTabs.Zones) == 0) model.Clear();
        }
        // Notices are for the affected player, not only editor users or people with Shaper mode on.
        while (notices.TryDequeue(out var notice))
            KilnShaper.Client.ShaperToasts.Refuse(notice.Text);
    }
    private void Frame(RenderFrameEvent frame)
    {
        if (disposed || !GameClient.InGame || !frame.PlayHudShown || !session.Connected) return;
        lock (model.Gate)
        {
            var plan = ZonesDrawing.Plan(model.Zones, session.Grant.Admin, modeActive(), frame.Camera.Position);
            if (plan.Count == 0) return;
            var world = KilnShaper.Preview.WorldCanvas.Of(frame);
            ZonesDrawing.Draw(world, plan);
            if (ZoneGeometry.Winner(model.Zones, frame.Camera.Position) is { } z) world.Label(ZoneGeometry.Mid(z.Min, z.Max), ShaperLocale.Get("zones.here", z.DisplayName, ZonesText.Rules(z.Zone.Rules)), ZonesText.Colour(z.Zone.Rules));
        }
    }
    public void Dispose()
    {
        if (disposed) return; disposed = true;
        GameClient.Tick -= Tick; render.Dispose(); session.Result -= OnResult; session.Refusal -= OnRefusal;
        ZonesNoticeChannel.Received -= OnNotice; ZonesNoticeChannel.Release();
        lock (model.Gate) model.Clear(); while (notices.TryDequeue(out _)) { }
    }
}

public static class ZonesDrawing
{
    public const int Maximum = 64;
    public static IReadOnlyList<ZoneEntry> Plan(IEnumerable<ZoneEntry> zones, bool admin, bool mode, WorldPosition camera) =>
        !admin || !mode ? [] : zones.Where(z => z.Active).OrderBy(z => ZoneGeometry.Mid(z.Min, z.Max).DistanceTo(camera)).Take(Maximum).ToArray();
    public static void Draw(KilnShaper.Preview.WorldCanvas draw, IReadOnlyList<ZoneEntry> zones)
    {
        foreach (var z in zones)
        {
            var colour = ZonesText.Colour(z.Zone.Rules); var center = ZoneGeometry.Mid(z.Min, z.Max);
            if (!z.Zone.Altar.IsNone || z.Zone.Shape == ZoneShape.Box) draw.Box(z.Min, z.Max, colour);
            else if (z.Zone.Shape == ZoneShape.Cylinder)
            {
                draw.Circle(new(center.X, z.Min.Y, center.Z), z.Zone.Radius, colour, segments: 32);
                draw.Circle(new(center.X, z.Max.Y, center.Z), z.Zone.Radius, colour, segments: 32);
                for (int i = 0; i < 4; i++)
                {
                    double x = center.X + Math.Cos(i * Math.PI / 2) * z.Zone.Radius, q = center.Z + Math.Sin(i * Math.PI / 2) * z.Zone.Radius;
                    draw.Line(new(x, z.Min.Y, q), new(x, z.Max.Y, q), colour);
                }
            }
            else
            {
                draw.Circle(center, z.Zone.Radius, colour, segments: 32);
                for (int axis = 0; axis < 2; axis++)
                    for (int i = 0; i < 32; i++)
                    {
                        WorldPosition P(int k) { double a = k * Math.PI / 16, s = Math.Sin(a) * z.Zone.Radius, c = Math.Cos(a) * z.Zone.Radius;
                            return axis == 0 ? new(center.X + c, center.Y + s, center.Z) : new(center.X, center.Y + s, center.Z + c); }
                        draw.Line(P(i), P(i + 1), colour);
                    }
            }
            draw.Label(center, ShaperLocale.Get("zones.label", z.DisplayName, ZonesText.Rules(z.Zone.Rules)), colour);
        }
    }
}
