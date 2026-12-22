using Kiln;
using KilnShaper.Server;
using GameClient = Kiln.Client;

namespace KilnShaper.Tools;

/// <summary>Which of Shaper's items a player holds.</summary>
public enum ShaperHeld : byte
{
    /// <summary>Neither.</summary>
    None,
    /// <summary>The Shaper Wand.</summary>
    Wand,
    /// <summary>The Shaper Brush (s3-brush).</summary>
    Brush,
}

/// <summary>Whether the local player holds the Shaper Wand (or, s3-brush, the Shaper Brush). s6-adopt: the client reads its
/// own hand (Kiln 32.17's <c>GameInput.HeldItem</c>, <see cref="HandReadWandSource"/>), so switching items hands control back
/// on the very next frame; where the game input can't read it, the server's poll (<see cref="ServerPollWandSource"/>) is the
/// fallback. Client main thread.</summary>
public interface IWandHeldSource : IDisposable
{
    /// <summary>The local player holds the wand now.</summary>
    bool Held { get; }

    /// <summary>The number of the Shaper Brush the local player holds now, 1 to <see cref="ShaperBrushItem.Count"/>; 0: none
    /// (s3-brush; additive).</summary>
    int BrushNumber => 0;

    /// <summary>The local player holds a Shaper Brush now.</summary>
    bool BrushHeld => BrushNumber > 0;

    /// <summary>The client reads its own hand, so the server need not tell it (s6-adopt; additive).</summary>
    bool ReadsHand => false;
}

/// <summary>Makes the wand's held source.</summary>
public static class WandHeld
{
    /// <summary>The source the client uses: its own hand through Kiln's game input, the server's poll where that can't read
    /// it.</summary>
    public static IWandHeldSource Create() => Create(GameInputHand.Available, GameInputHand.Read, () => GameClient.InGame);

    /// <summary>The source for a client whose game input can read the hand (<paramref name="gameInput"/>, asked each time,
    /// since Kiln's game input is ready only once there is a local player) and, while it can't, the server's poll.</summary>
    public static IWandHeldSource Create(Func<bool> gameInput, Func<ItemId?> read, Func<bool> inGame) =>
        new HandOrServerWandSource(gameInput, new HandReadWandSource(read, inGame), new ServerPollWandSource());
}

/// <summary>The thin adapter over Kiln 32.17's <c>GameInput</c> (capability <c>client.game_input</c>): whether it reads the
/// local player's hand here, and what is in it. Both never throw; the first read installs Kiln's game-input hooks.</summary>
[ClientOnly]
internal static class GameInputHand
{
    public static bool Available() => GameInput.Available;
    public static ItemId? Read() => GameInput.HeldItem;
}

/// <summary>The local player's own hand, read when asked: the item the game sampled last (fresh within a quarter second), so
/// taking the wand out or putting it away counts on the next frame. Nothing in the hand, no fresh sample (a menu, a loading
/// screen) or out of a world: neither item.</summary>
/// <param name="read">The held item now (<c>GameInput.HeldItem</c>); null: none.</param>
/// <param name="inGame">Whether a world is in play.</param>
public sealed class HandReadWandSource(Func<ItemId?> read, Func<bool> inGame) : IWandHeldSource
{
    private ItemId? Now => inGame() ? read() : null;

    /// <inheritdoc/>
    public bool Held => Now is { } item && ShaperWandItem.Is(item);

    /// <inheritdoc/>
    public int BrushNumber => Now is { } item && !ShaperWandItem.Is(item) ? ShaperBrushItem.NumberOf(item) : 0;

    /// <inheritdoc/>
    public bool BrushHeld => BrushNumber > 0;

    /// <inheritdoc/>
    public bool ReadsHand => true;

    /// <inheritdoc/>
    public void Dispose() { }
}

/// <summary>The hand while Kiln's game input reads it, the server's word while it can't.</summary>
internal sealed class HandOrServerWandSource(Func<bool> gameInput, HandReadWandSource hand, ServerPollWandSource server) : IWandHeldSource
{
    public bool ReadsHand => gameInput();
    public bool Held => ReadsHand ? hand.Held : server.Held;
    public int BrushNumber => ReadsHand ? hand.BrushNumber : server.BrushNumber;
    public bool BrushHeld => BrushNumber > 0;

    public void Dispose()
    {
        hand.Dispose();
        server.Dispose();
    }
}

/// <summary>The client's side of <see cref="HandReaders"/>: what its last hello in this world said about reading its own hand,
/// so a change (Kiln's game input ready later, or no longer reading) is said again and the server polls exactly the hands
/// the clients don't read. Client tick.</summary>
public sealed class HandSaid
{
    private bool? said;

    /// <summary>A hello says <paramref name="readsHand"/>; returns it, for the hello.</summary>
    public bool Say(bool readsHand)
    {
        said = readsHand;
        return readsHand;
    }

    /// <summary>Whether the hand reading is not what the last hello said (false before the first hello).</summary>
    public bool Changed(bool readsHand) => said is { } s && s != readsHand;

    /// <summary>A new world: the next hello is the first.</summary>
    public void Reset() => said = null;
}

/// <summary>Which players' clients read their own hand (they said so in their hello): the server polls only the others.
/// A new hello says again (a reconnect may be another client); a player who leaves is forgotten. Tick thread.</summary>
public sealed class HandReaders
{
    private readonly HashSet<EntityId> reading = [];

    /// <summary>A hello from <paramref name="player"/>'s client.</summary>
    public void Said(EntityId player, bool readsHand)
    {
        if (readsHand) reading.Add(player); else reading.Remove(player);
    }

    /// <summary>The player left.</summary>
    public void Forget(EntityId player) => reading.Remove(player);

    /// <summary>The server stops.</summary>
    public void Clear() => reading.Clear();

    /// <summary>Whether the server reads this player's hand for them.</summary>
    public bool Polled(EntityId player) => !reading.Contains(player);
}

/// <summary>The server's word to one client: what the player holds now (the Shaper Wand, the Shaper Brush, or neither).</summary>
/// <param name="Held">The wand is in the player's hand now.</param>
/// <param name="Brush">The brush is (s3-brush). It is a second byte, after the wand's: an older client reads only the first
/// (Kiln's decoder leaves trailing bytes), and a notice from an older server has none (no brush).</param>
/// <param name="Number">Which brush, when <paramref name="Brush"/>. A third byte: an older client leaves it unread, and a
/// notice from an older server has none (number 1).</param>
public sealed record WandHeldNotice(bool Held, bool Brush = false, int Number = 0) : INetMessage<WandHeldNotice>
{
    /// <summary>The notice for <paramref name="held"/>; <paramref name="number"/> is the brush's.</summary>
    public static WandHeldNotice For(ShaperHeld held, int number = 0) => new(held == ShaperHeld.Wand, held == ShaperHeld.Brush,
        held == ShaperHeld.Brush ? Math.Max(1, number) : 0);

    /// <summary>What it says is held.</summary>
    public ShaperHeld Item => Held ? ShaperHeld.Wand : Brush && Number <= ShaperBrushItem.Count ? ShaperHeld.Brush : ShaperHeld.None;

    /// <summary>The number of the brush it says is held; 0: no brush, or one this version doesn't know.</summary>
    public int BrushNumber => Item == ShaperHeld.Brush ? Math.Max(1, Number) : 0;

    /// <inheritdoc/>
    public void Encode(NetWriter writer)
    {
        writer.Bool(Held);
        writer.Bool(Brush);
        writer.Byte((byte)Number);
    }

    /// <inheritdoc/>
    public static WandHeldNotice Decode(ref NetReader reader)
    {
        bool wand = reader.Bool();
        bool brush = reader.Remaining > 0 && reader.Bool();
        int number = reader.Remaining > 0 ? reader.Byte() : brush ? 1 : 0;
        return new(wand, brush, number);
    }
}

/// <summary>Who was last told what. Sends only changes, and records a change only once it reached the client, so a
/// player whose client was not reachable yet is told at the next poll. Players gone from the list are forgotten (told again
/// when they are back). Tick thread.</summary>
public sealed class WandHeldTracker
{
    private readonly Dictionary<EntityId, (ShaperHeld Held, int Brush)> told = [];
    private readonly HashSet<EntityId> seen = [];

    /// <summary>The wand alone: <see cref="Update(IEnumerable{ValueTuple{EntityId, ShaperHeld}}, Func{EntityId, ShaperHeld, bool})"/>
    /// with held as <see cref="ShaperHeld.Wand"/>.</summary>
    public void Update(IEnumerable<(EntityId Player, bool Held)> now, Func<EntityId, bool, bool> send) =>
        Update(now.Select(p => (p.Player, p.Held ? ShaperHeld.Wand : ShaperHeld.None)), (p, h) => send(p, h == ShaperHeld.Wand));

    /// <summary><see cref="Update(IEnumerable{ValueTuple{EntityId, ShaperHeld, int}}, Func{EntityId, ShaperHeld, int, bool})"/>
    /// with a held brush as number 1.</summary>
    public void Update(IEnumerable<(EntityId Player, ShaperHeld Held)> now, Func<EntityId, ShaperHeld, bool> send) =>
        Update(now.Select(p => (p.Player, p.Held, p.Held == ShaperHeld.Brush ? 1 : 0)), (p, h, _) => send(p, h));

    /// <summary>Compares <paramref name="now"/> with what each player was told and calls <paramref name="send"/> for each
    /// change (another brush number is one); <paramref name="send"/> returns whether the message went out.</summary>
    public void Update(IEnumerable<(EntityId Player, ShaperHeld Held, int Brush)> now, Func<EntityId, ShaperHeld, int, bool> send)
    {
        seen.Clear();
        foreach (var (player, held, brush) in now)
        {
            seen.Add(player);
            told.TryGetValue(player, out var was);
            if (was != (held, brush) && send(player, held, brush)) told[player] = (held, brush);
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
    private volatile int held; // the item, and the brush's number above it
    private uint session;

    /// <summary>Records a notice that came in world <paramref name="worldSession"/>.</summary>
    public void Set(bool isHeld, uint worldSession) => Set(isHeld ? ShaperHeld.Wand : ShaperHeld.None, worldSession);

    /// <summary>Records a notice that came in world <paramref name="worldSession"/>; <paramref name="brush"/> is the held
    /// brush's number (1 when not said).</summary>
    public void Set(ShaperHeld item, uint worldSession, int brush = 0)
    {
        session = worldSession;
        held = (int)item | (item == ShaperHeld.Brush ? Math.Max(1, brush) << 8 : 0);
    }

    /// <summary>Whether the wand is held, in world <paramref name="worldSession"/>.</summary>
    public bool HeldIn(uint worldSession) => (held & 0xFF) == (int)ShaperHeld.Wand && session == worldSession;

    /// <summary>Whether a brush is held, in world <paramref name="worldSession"/>.</summary>
    public bool BrushIn(uint worldSession) => BrushNumberIn(worldSession) > 0;

    /// <summary>The held brush's number in world <paramref name="worldSession"/>; 0: none.</summary>
    public int BrushNumberIn(uint worldSession) => session == worldSession ? held >> 8 : 0;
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
    internal static bool Send(EntityId player, ShaperHeld held, int brush)
    {
        var notice = WandHeldNotice.For(held, brush);
        if (GameClient.IsHosting && GameClient.LocalPlayer == player)
        {
            GameClient.Post(() => Received?.Invoke(notice));
            return true;
        }
        return channel?.SendTo(player, notice) == true;
    }
}

/// <summary>The server half of the held check: every few ticks reads each player's hand (<see cref="Items.Held"/>) and tells
/// a player's game when the Shaper Wand or the Shaper Brush comes into or leaves it. Does nothing where the wand item is not defined or the
/// hand can't be read (then logged once).</summary>
[ServerOnly]
public sealed class WandHeldServer : IShaperServerFeature
{
    /// <summary>Ticks between reads.</summary>
    public const int PollTicks = 6;

    private static event Action<EntityId, bool, int>? ResyncRequested;
    /// <summary>A client said hello in its new world session: send its current held state again, or (s6-adopt) stop polling a
    /// player whose client reads its own hand (<paramref name="readsHand"/>). <paramref name="brushes"/>: how many numbered
    /// brushes it knows; a higher number in its hand is told as none.</summary>
    internal static void Resync(EntityId player, bool readsHand = false, int brushes = 1) => ResyncRequested?.Invoke(player, readsHand, brushes);
    private readonly ModContext context;
    private readonly WandHeldTracker tracker = new();
    private readonly HandReaders readers = new();
    private readonly Dictionary<EntityId, int> known = []; // how many brushes a player's game knows (its hello; else 1)
    private readonly List<(EntityId, ShaperHeld, int)> now = [];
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
        left = Events.On<PlayerLeftEvent>(e => { tracker.Forget(e.Player.Entity); readers.Forget(e.Player.Entity); known.Remove(e.Player.Entity); });
        stopping = Events.On<ServerStoppingEvent>(_ => { tracker.Clear(); readers.Clear(); known.Clear(); });
    }

    private void OnResync(EntityId player, bool readsHand, int brushes)
    {
        readers.Said(player, readsHand);
        known[player] = brushes;
        tracker.Forget(player);
        countdown = 0;
    }

    private void OnTick(in TickInfo _)
    {
        if (off || ShaperWandItem.Id is null && ShaperBrushItem.Id is null || --countdown > 0) return;
        countdown = PollTicks;
        if (GameClient.IsRemote || !Players.Available) return;
        now.Clear();
        try
        {
            foreach (var p in Players.All)
                if (readers.Polled(p.Entity)) now.Add((p.Entity, HeldOf(Items.Held(p.Entity).Item, known.GetValueOrDefault(p.Entity, 1), out int brush), brush));
        }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException or ArgumentException)
        {
            off = true;
            context.Log.Info($"Kiln Shaper: the Shaper Wand and Brush can't tell when they are held here ({e.Message}); /sh wand mode still works.");
            return;
        }
        tracker.Update(now, WandHeldChannel.Send);
    }

    /// <summary>Which of Shaper's items <paramref name="item"/> is.</summary>
    public static ShaperHeld HeldOf(ItemId item) => HeldOf(item, ShaperBrushItem.Count, out _);

    /// <summary><see cref="HeldOf(ItemId)"/> for a game that knows <paramref name="known"/> brushes, and the brush's number
    /// (0: not a brush, or one that game would take for its only one).</summary>
    public static ShaperHeld HeldOf(ItemId item, int known, out int brush)
    {
        brush = 0;
        if (ShaperWandItem.Is(item)) return ShaperHeld.Wand;
        brush = ShaperBrushItem.NumberOf(item);
        if (brush > known) brush = 0;
        return brush > 0 ? ShaperHeld.Brush : ShaperHeld.None;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        context.Tick.Pre -= OnTick;
        ResyncRequested -= OnResync;
        left.Dispose(); stopping.Dispose();
        tracker.Clear();
        readers.Clear();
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

    public int BrushNumber => GameClient.InGame ? state.BrushNumberIn(GameClient.ClientWorldSession) : 0;

    public bool BrushHeld => BrushNumber > 0;

    private void OnNotice(WandHeldNotice n) => state.Set(n.Item, GameClient.ClientWorldSession, n.BrushNumber);

    public void Dispose()
    {
        WandHeldChannel.Received -= OnNotice;
        WandHeldChannel.Release();
    }
}
