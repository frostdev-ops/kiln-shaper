using System.Numerics;
using Kiln;
using KilnShaper.Core.Texts;
using KilnShaper.Operations;
using KilnShaper.Server;

namespace KilnShaper.Props;

/// <summary>What a prop action did: <paramref name="Text"/> in English, and <paramref name="Words"/> (the same text as a key) to say
/// it in a player's language (<see cref="TextIn"/>); a result without words says its <paramref name="Text"/>.</summary>
public sealed record PropActionResult(bool Ok, string Text, TextRef? Words = null)
{
    public static PropActionResult Done() => new(true, "");
    public static PropActionResult Refused(string text) => new(false, text);

    /// <summary>A refusal whose words come from the locale.</summary>
    public static PropActionResult Refused(TextRef words) => new(false, ShaperLocale.ResolveIn(ShaperLocale.English, words), words);

    /// <summary>The result's text in <paramref name="language"/> (a player's).</summary>
    public string TextIn(string? language) => Words is { } words ? ShaperLocale.ResolveIn(language, words) : Text;

    /// <summary>A zone's no, which an admin's "include protected objects" passes.</summary>
    internal bool OfZone => Words is { Key: "props.refusals.area_protected" or "props.refusals.zone_protected" };

    /// <summary>A refusal of <see cref="IPropWorld.MayChange"/> for the caller: an admin also reads what to do about the zone. A typed
    /// command takes -p; the area tools' cards have the switch under More options (<paramref name="hasSwitch"/>). The object tools'
    /// cards offer it after such a refusal, and the client says so itself (<see cref="AnywayWords"/>): the text is for one that
    /// has no switch there yet.</summary>
    public string TextFor(OperationContext ctx, bool hasSwitch = true) =>
        !ctx.Grant.Admin || !OfZone ? TextIn(ctx.Language)
        : ctx.Caller.FromCommand ? ShaperLocale.In(ctx.Language, "props.refusals.area_protected_admin_typed")
        : hasSwitch ? ShaperLocale.In(ctx.Language, "props.refusals.area_protected_admin")
        : ShaperLocale.In(ctx.Language, "props.refusals.area_protected_admin_zone");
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
        if (disposed || !host.Available) return PropActionResult.Refused(TextRef.Of("props.hammer.unavailable"));
        if (player == EntityId.None || material is < 1 or > 255) return PropActionResult.Refused(TextRef.Of("props.hammer.pick_material"));
        if (!renewals.TryGetValue(player, out var rate))
        {
            rate = new TokenBucket(); rate.Configure(4, 2); renewals[player] = rate;
        }
        if (!rate.TryTake(clock().ToUnixTimeMilliseconds())) return PropActionResult.Refused(TextRef.Of("props.hammer.too_fast"));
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
    public IPropCursorSession Begin() => new Session(BuildCursor.Begin(new BuildCursorOptions { DisplayName = ShaperLocale.Get("props.tool.free_hammer") }));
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
        if (!HammerMaterials.Available) return PropActionResult.Refused(TextRef.Of("props.hammer.unavailable"));
        var result = HammerMaterials.Set(player, material);
        return result.Ok ? PropActionResult.Done() : result.Reason is { } reason ? PropActionResult.Refused(reason) : PropActionResult.Refused(TextRef.Of("props.hammer.failed"));
    }
    public void Clear(EntityId player) { if (HammerMaterials.Available) HammerMaterials.Clear(player); }
}
