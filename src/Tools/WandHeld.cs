using Kiln;
using KilnShaper.Server;
using GameClient = Kiln.Client;

namespace KilnShaper.Tools;

/// <summary>Whether the local player holds the Shaper Wand. One small interface so the source can change in one line
/// (<see cref="WandHeld.Create"/>): today the server polls the hand (<see cref="ServerPollWandSource"/>); a client-side
/// held-item read in Kiln (KILN-ASK, accepted for 0.2.0-dev.32.17) replaces it. Client main thread.</summary>
public interface IWandHeldSource : IDisposable
{
    /// <summary>The local player holds the wand now.</summary>
    bool Held { get; }
}

/// <summary>Makes the wand's held source.</summary>
public static class WandHeld
{
    /// <summary>The source the client uses. Switch here when Kiln reads the held item on the client.</summary>
    public static IWandHeldSource Create() => new ServerPollWandSource();
}

/// <summary>The server's word to one client: the player started or stopped holding the Shaper Wand.</summary>
/// <param name="Held">It is in the player's hand now.</param>
public sealed record WandHeldNotice(bool Held) : INetMessage<WandHeldNotice>
{
    /// <inheritdoc/>
    public void Encode(NetWriter writer) => writer.Bool(Held);

    /// <inheritdoc/>
    public static WandHeldNotice Decode(ref NetReader reader) => new(reader.Bool());
}

/// <summary>Who was last told what. Sends only changes, and records a change only once it reached the client, so a
/// player whose client was not reachable yet is told at the next poll. Players gone from the list are forgotten (told again
/// when they are back). Tick thread.</summary>
public sealed class WandHeldTracker
{
    private readonly Dictionary<EntityId, bool> told = [];
    private readonly HashSet<EntityId> seen = [];

    /// <summary>Compares <paramref name="now"/> with what each player was told and calls <paramref name="send"/> for each
    /// change; <paramref name="send"/> returns whether the message went out.</summary>
    public void Update(IEnumerable<(EntityId Player, bool Held)> now, Func<EntityId, bool, bool> send)
    {
        seen.Clear();
        foreach (var (player, held) in now)
        {
            seen.Add(player);
            told.TryGetValue(player, out bool was);
            if (was != held && send(player, held)) told[player] = held;
        }
        if (told.Count > seen.Count)
            foreach (var gone in told.Keys.Where(p => !seen.Contains(p)).ToArray()) told.Remove(gone);
    }

    /// <summary>Forgets a client on hello/reconnect, even when its entity id did not change.</summary>
    public void Forget(EntityId player) => told.Remove(player);

    /// <summary>Forgets everyone.</summary>
    public void Clear() => told.Clear();
}

/// <summary>A held notice, for the world it came in: a notice from an older world counts for nothing.</summary>
public sealed class WandHeldState
{
    private volatile bool held;
    private uint session;

    /// <summary>Records a notice that came in world <paramref name="worldSession"/>.</summary>
    public void Set(bool isHeld, uint worldSession)
    {
        session = worldSession;
        held = isHeld;
    }

    /// <summary>Whether the wand is held, in world <paramref name="worldSession"/>.</summary>
    public bool HeldIn(uint worldSession) => held && session == worldSession;
}

/// <summary>The optional channel <c>kiln-shaper:wand</c>, shared by both halves on a host (an in-process hand-off for the
/// hosting player, like Shaper's main transport).</summary>
internal static class WandHeldChannel
{
    private static readonly object gate = new();
    private static int users;
    private static NetChannel? channel;

    internal static event Action<WandHeldNotice>? Received;

    internal static void Acquire()
    {
        lock (gate)
        {
            if (users++ == 0 && Network.Available)
                channel = Network.Channel("kiln-shaper:wand", "1", required: false, maxMessageBytes: 64)
                    .Register<WandHeldNotice>((n, _) => Received?.Invoke(n), NetDirection.ToClient);
        }
    }

    internal static void Release()
    {
        lock (gate)
        {
            if (users > 0 && --users == 0)
            {
                channel?.Dispose();
                channel = null;
            }
        }
    }

    /// <summary>Tells <paramref name="player"/>'s game; false when it could not be reached.</summary>
    internal static bool Send(EntityId player, bool held)
    {
        var notice = new WandHeldNotice(held);
        if (GameClient.IsHosting && GameClient.LocalPlayer == player)
        {
            GameClient.Post(() => Received?.Invoke(notice));
            return true;
        }
        return channel?.SendTo(player, notice) == true;
    }
}

/// <summary>The server half of the held check: every few ticks reads each player's hand (<see cref="Items.Held"/>) and tells
/// a player's game when the Shaper Wand comes into or leaves it. Does nothing where the wand item is not defined or the
/// hand can't be read (then logged once).</summary>
[ServerOnly]
public sealed class WandHeldServer : IShaperServerFeature
{
    /// <summary>Ticks between reads.</summary>
    public const int PollTicks = 6;

    private static event Action<EntityId>? ResyncRequested;
    /// <summary>A client said hello in its new world session: send its current held state again.</summary>
    internal static void Resync(EntityId player) => ResyncRequested?.Invoke(player);
    private readonly ModContext context;
    private readonly WandHeldTracker tracker = new();
    private readonly List<(EntityId, bool)> now = [];
    private int countdown;
    private bool off;
    private readonly IDisposable left, stopping;

    /// <summary>Starts polling.</summary>
    public WandHeldServer(ModContext context)
    {
        this.context = context;
        WandHeldChannel.Acquire();
        context.Tick.Pre += OnTick;
        ResyncRequested += OnResync;
        left = Events.On<PlayerLeftEvent>(e => tracker.Forget(e.Player.Entity));
        stopping = Events.On<ServerStoppingEvent>(_ => tracker.Clear());
    }

    private void OnResync(EntityId player) { tracker.Forget(player); countdown = 0; }

    private void OnTick(in TickInfo _)
    {
        if (off || ShaperWandItem.Id is null || --countdown > 0) return;
        countdown = PollTicks;
        if (GameClient.IsRemote || !Players.Available) return;
        now.Clear();
        try
        {
            foreach (var p in Players.All)
                now.Add((p.Entity, ShaperWandItem.Is(Items.Held(p.Entity).Item)));
        }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException or ArgumentException)
        {
            off = true;
            context.Log.Info($"Kiln Shaper: the Shaper Wand can't tell when it is held here ({e.Message}); /sh wand mode and the T key still work.");
            return;
        }
        tracker.Update(now, WandHeldChannel.Send);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        context.Tick.Pre -= OnTick;
        ResyncRequested -= OnResync;
        left.Dispose(); stopping.Dispose();
        tracker.Clear();
        WandHeldChannel.Release();
    }
}

/// <summary>Today's source: the server's notices, for the current world.</summary>
internal sealed class ServerPollWandSource : IWandHeldSource
{
    private readonly WandHeldState state = new();

    public ServerPollWandSource()
    {
        WandHeldChannel.Acquire();
        WandHeldChannel.Received += OnNotice;
    }

    public bool Held => GameClient.InGame && state.HeldIn(GameClient.ClientWorldSession);

    private void OnNotice(WandHeldNotice n) => state.Set(n.Held, GameClient.ClientWorldSession);

    public void Dispose()
    {
        WandHeldChannel.Received -= OnNotice;
        WandHeldChannel.Release();
    }
}
