using System.Numerics;
using Kiln;
using KilnShaper.Server;

namespace KilnShaper.Props;

public sealed record PropActionResult(bool Ok, string Text)
{
    public static PropActionResult Done() => new(true, "");
    public static PropActionResult Refused(string text) => new(false, text);
}

public interface IPropCursorHost { bool Available { get; } IPropCursorSession Begin(); }
public interface IPropCursorSession : IDisposable { bool Active { get; } bool SetTarget(WorldPosition target, Vector3 normal); }
public interface IPropHammerMaterialHost { bool Available { get; } PropActionResult Set(EntityId player, int material); void Clear(EntityId player); }

/// <summary>Client cursor lifetime. enabled means Shaper mode, alive, in play, and free hammer placement enabled.</summary>
public sealed class PropHammerCursor(IPropCursorHost host) : IDisposable
{
    private IPropCursorSession? session;
    private long currentWorld;
    private bool disposed;
    public bool Active => session?.Active == true;

    public void Update(bool enabled, bool hammerHeld, long world, WorldPosition target, Vector3 normal)
    {
        if (disposed) return;
        if (!enabled || !hammerHeld || !host.Available || world == 0 || world != currentWorld || session?.Active == false)
        {
            session?.Dispose();
            session = null;
        }
        currentWorld = world;
        if (!enabled || !hammerHeld || world == 0 || !host.Available) return;
        try
        {
            PropGeometry.Validate(target);
            if (!float.IsFinite(normal.LengthSquared()) || normal.LengthSquared() < 1e-12f)
                throw new ArgumentException("Aim at a valid surface.", nameof(normal));
            session ??= host.Begin();
            if (!session.Active || !session.SetTarget(target, normal)) { session.Dispose(); session = null; }
        }
        catch
        {
            session?.Dispose();
            session = null;
            throw;
        }
    }

    public void Dispose() { if (disposed) return; disposed = true; session?.Dispose(); session = null; }
}

/// <summary>Server-owned hammer overlays. A short renewable lease also clears an overlay after a lost mode-exit packet.
/// Tick-thread only, like Shaper's operation pipeline.</summary>
public sealed class PropHammerMaterials(IPropHammerMaterialHost host, Func<DateTimeOffset> clock) : IDisposable
{
    private readonly Dictionary<EntityId, DateTimeOffset> leases = [];
    private readonly Dictionary<EntityId, TokenBucket> renewals = [];
    private bool disposed;
    public PropActionResult Set(EntityId player, int material)
    {
        if (disposed || !host.Available) return PropActionResult.Refused("Hammer materials aren't available right now.");
        if (player == EntityId.None || material is < 1 or > 255) return PropActionResult.Refused("Choose a material first.");
        if (!renewals.TryGetValue(player, out var rate))
        {
            rate = new TokenBucket(); rate.Configure(4, 2); renewals[player] = rate;
        }
        if (!rate.TryTake(clock().ToUnixTimeMilliseconds())) return PropActionResult.Refused("Too fast. Wait a moment before changing the hammer material.");
        var result = host.Set(player, material);
        if (result.Ok) leases[player] = clock() + TimeSpan.FromSeconds(3);
        return result;
    }
    public void Clear(EntityId player)
    {
        if (!leases.ContainsKey(player)) return;
        // Keep the lease on a transient clear failure, so the next sweep retries.
        host.Clear(player);
        leases.Remove(player);
    }
    public void Leave(EntityId player) { Clear(player); renewals.Remove(player); }
    public void Sweep() { foreach (var p in leases.Where(p => p.Value <= clock()).Select(p => p.Key).ToArray()) Clear(p); }
    public void Reset() { foreach (var player in leases.Keys.ToArray()) Clear(player); renewals.Clear(); }
    public void Dispose() { if (disposed) return; disposed = true; Reset(); }
}

internal sealed class KilnPropCursorHost : IPropCursorHost
{
    public bool Available => BuildCursor.Available;
    public IPropCursorSession Begin() => new Session(BuildCursor.Begin(new BuildCursorOptions { DisplayName = "Free hammer placement" }));
    private sealed class Session(BuildCursorSession session) : IPropCursorSession
    {
        public bool Active => session.Active;
        public bool SetTarget(WorldPosition target, Vector3 normal) => session.SetTarget(target, normal);
        public void Dispose() => session.Dispose();
    }
}

[ServerOnly]
internal sealed class KilnPropHammerMaterialHost : IPropHammerMaterialHost
{
    public bool Available => HammerMaterials.Available;
    public PropActionResult Set(EntityId player, int material)
    {
        if (!HammerMaterials.Available) return PropActionResult.Refused("Hammer materials aren't available right now.");
        var result = HammerMaterials.Set(player, material);
        return result.Ok ? PropActionResult.Done() : PropActionResult.Refused(result.Reason ?? "The hammer material couldn't be changed.");
    }
    public void Clear(EntityId player) { if (HammerMaterials.Available) HammerMaterials.Clear(player); }
}
