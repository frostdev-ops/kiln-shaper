using Kiln;
using KilnShaper.Server;

namespace KilnShaper.Tuning;

/// <summary>Keeps exactly one rule set per online player, updating rather than multiplying the old factor.</summary>
public sealed class TuningRuleSets(Func<EntityId, PlayerRules, ITuningRuleSet> apply) : IDisposable
{
    private readonly Dictionary<EntityId, (PlayerRules Rules, ITuningRuleSet Lease)> active = [];
    private bool disposed;
    public void Refresh(IEnumerable<EntityId> players, Func<EntityId, PlayerRules> resolve)
    {
        if (disposed) return;
        var online = players.ToHashSet();
        foreach (var player in active.Keys.Where(p => !online.Contains(p)).ToArray()) Leave(player);
        foreach (var player in online)
        {
            var rules = resolve(player);
            if (!active.TryGetValue(player, out var entry)) active[player] = (rules, apply(player, rules));
            else if (entry.Rules != rules)
            {
                entry.Lease.Update(rules);
                active[player] = (rules, entry.Lease);
            }
        }
    }
    public void Leave(EntityId player) { if (active.Remove(player, out var entry)) entry.Lease.Dispose(); }
    public void Reset() { foreach (var e in active.Values) e.Lease.Dispose(); active.Clear(); }
    public void Dispose() { disposed = true; Reset(); }
}
public interface ITuningRuleSet : IDisposable { void Update(PlayerRules rules); }

[ServerOnly]
public sealed class TuningServerRuntime : IShaperServerFeature
{
    private readonly ModContext context;
    private readonly ShaperServices services;
    private readonly ShaperPolicy policy;
    private readonly TuningRuleSets sets;
    private readonly IDisposable left, stopping, started;
    private long nextRefresh;
    private bool disposed, stopped;
    private sealed class Lease(RuleSet rules) : ITuningRuleSet
    {
        public void Update(PlayerRules value) => rules.Update(value);
        public void Dispose() => rules.Dispose();
    }
    public TuningServerRuntime(ModContext context, ShaperServices services)
    {
        this.context = context; this.services = services;
        policy = new(new KilnPermissionSource(), () => services.Settings);
        sets = new((player, rules) => new Lease(Rules.Apply(player, rules, label: "Kiln Shaper tuning")));
        context.Tick.Pre += Tick;
        left = Events.On<PlayerLeftEvent>(e => sets.Leave(e.Player.Entity));
        stopping = Events.On<ServerStoppingEvent>(_ => { stopped = true; sets.Reset(); });
        started = Events.On<ServerStartedEvent>(_ => { stopped = false; nextRefresh = 0; });
    }
    private void Tick(in TickInfo _)
    {
        // Re-resolve live permissions, groups, Shaper settings and rules.json, including already-connected players.
        if (disposed || stopped || !Rules.Available || !Players.Available || Environment.TickCount64 < nextRefresh) return;
        nextRefresh = Environment.TickCount64 + 1000;
        sets.Refresh(Players.All.Where(p => p.InGame).Select(p => p.Entity), p =>
            TuningPolicy.RulesFor(TuningPolicy.Resolve(services.Settings.Tuning, policy.GroupFor(p).Name, Rules.Policy.MaxToolRadius)));
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        context.Tick.Pre -= Tick;
        left.Dispose(); stopping.Dispose(); started.Dispose(); sets.Dispose();
    }
}
