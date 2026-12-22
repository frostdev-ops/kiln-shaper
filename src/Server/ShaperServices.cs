using System.Numerics;
using Kiln;
using KilnShaper.Operations;

namespace KilnShaper.Server;

/// <summary>The server's Shaper services, for operations that need more than their <see cref="OperationContext"/>:
/// settings, bases and protected objects, where players are, the kept-area list, the log. Operations built by
/// <see cref="OperationRegistry.Discover"/> may take it in their constructor. Tick thread.</summary>
public sealed class ShaperServices
{
    /// <summary>Builds the services (the server does this; tests pass fakes).</summary>
    public ShaperServices(IShaperWorld world, IWorldGuard guard, IPlayerLocator players, Func<ShaperServerSettings> settings,
        OperationRegistry registry, KeptAreas? kept = null, Action<string>? log = null)
    {
        World = world;
        Guard = guard;
        Players = players;
        this.settings = settings;
        Registry = registry;
        Kept = kept ?? new KeptAreas(world.KeptChunks);
        Log = log ?? (_ => { });
        Schematics = new MemorySchematicInbox(maxBytesTotal: () => (long)Math.Clamp(settings().SchematicMemoryMiB, 16, 4096) << 20);
    }

    private readonly Func<ShaperServerSettings> settings;

    /// <summary>The world (Kiln.Build, or a fake).</summary>
    public IShaperWorld World { get; }

    /// <summary>Bases and protected objects.</summary>
    public IWorldGuard Guard { get; }

    /// <summary>Where players are and where they look.</summary>
    public IPlayerLocator Players { get; }

    /// <summary>The server settings now.</summary>
    public ShaperServerSettings Settings => settings();

    /// <summary>The operations.</summary>
    public OperationRegistry Registry { get; }

    /// <summary>The areas outside bases the save keeps (extra Flame Altars in the world list), and whose Shaper edits they
    /// hold.</summary>
    public KeptAreas Kept { get; }

    /// <summary>Schematics players sent this session (M10 fills it; the schem operations read it). A lane may replace the
    /// default in-memory inbox from its server feature's constructor.</summary>
    public IServerSchematicInbox Schematics { get; set; }

    /// <summary>The server's schematic library (M10 provides it from its server feature; until then it refuses in plain
    /// words). <c>schem load</c> and <c>paste</c> try <see cref="Schematics"/> first, then this.</summary>
    public IServerSchematicLibrary Library { get; set; } = UnavailableSchematicLibrary.Instance;

    /// <summary>Writes a line to the mod's log (info).</summary>
    public Action<string> Log { get; }

    /// <summary>Simulated water (Kiln.Water, s4-water). The server sets Kiln's; until then, and in tests that don't set a
    /// fake, water requests answer which Kiln they need.</summary>
    public WaterOps.IShaperWater Water { get; set; } = WaterOps.UnavailableWater.Instance;

    /// <summary>Survival mode material bank (backpack and linked base Magic chests). The server sets Kiln's; tests may
    /// inject a fake.</summary>
    public IMaterialBank Materials { get; set; } = UnavailableMaterialBank.Instance;

    /// <summary>Notifies connected clients when a server setting affecting grants changes.</summary>
    public Action? NotifyGrantsChanged { get; set; }

    /// <summary>Where heavy planning runs (perf-mod): Kiln's task pool on a server, inline until the server sets it and in
    /// tests that don't.</summary>
    public IShaperTasks Tasks { get; set; } = InlineShaperTasks.Instance;

    /// <summary>Undo entries renamed after they were made (a water edit that stopped partway, s4-water).</summary>
    public HistoryLabels HistoryLabels { get; } = new();

    /// <summary>The language a player reads (what their client said; English when it never said one), for words a feature
    /// sends outside a request (a zone's notice). The server half points it at its pipeline; English until then.</summary>
    public Func<EntityId, string> LanguageOf { get; set; } = _ => ShaperLocale.English;
}

/// <summary>Where a player stands and looks, for commands typed without coordinates. The server's implementation reads
/// Kiln.Players; tests pass a fake.</summary>
public interface IPlayerLocator
{
    /// <summary>Where the player stands, in world metres.</summary>
    bool TryGetPosition(EntityId player, out WorldPosition position);

    /// <summary>Where the player's camera is and the direction it looks (a unit vector).</summary>
    bool TryGetAim(EntityId player, out WorldPosition origin, out Vector3 direction);
}

/// <summary><see cref="IPlayerLocator"/> on Kiln.Players.</summary>
[ServerOnly]
internal sealed class KilnPlayerLocator : IPlayerLocator
{
    public bool TryGetPosition(EntityId player, out WorldPosition position)
    {
        position = default;
        if (!Players.Available || Players.Find(player) is not { Position: { } p }) return false;
        position = p;
        return true;
    }

    public bool TryGetAim(EntityId player, out WorldPosition origin, out Vector3 direction)
    {
        origin = default;
        direction = default;
        if (!Players.Available || !Capabilities.Is("players.aim") || Players.Find(player) is not { Aim: { } aim }) return false;
        origin = aim.Origin;
        direction = aim.Direction;
        return true;
    }
}
