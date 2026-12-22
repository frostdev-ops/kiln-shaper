using Kiln;

namespace KilnShaper.Props;

/// <summary>What the client asks the server about the objects around the player.</summary>
public enum WallAskKind
{
    /// <summary>Nothing now.</summary>
    None,

    /// <summary>Only the object under the crosshair (the server looks at a few metres).</summary>
    Look,

    /// <summary>The invisible walls within 32 m too (the server looks at every object there).</summary>
    Walls,
}

/// <summary>When the client asks for the walls nearby and the object under the crosshair (PERF-5): only while they are
/// wanted, at most once a second, at once when they become wanted, then only for what can have changed. The walls are asked
/// for again after a few steps, after an edit, or after a while; the aimed object whenever the crosshair moved.</summary>
internal sealed class WallAsk
{
    /// <summary>The shortest time between two requests.</summary>
    public const long EveryMs = 1000;

    /// <summary>How long an answer is good for when nothing seems to have changed (someone else may have built).</summary>
    public const long StaleMs = 5000;

    /// <summary>How far the player walks before the walls are asked for again, in metres (they show within 32 m).</summary>
    public const double WalkedMetres = 4;

    /// <summary>How far the crosshair's hit moves on one object before that object is asked about again, in metres.</summary>
    public const double AimedMetres = .5;

    private bool wanted;
    private long askedAt = -EveryMs, wallsAt; // the client's clock starts at 0 or later
    private WorldPosition stood;
    private (WorldPosition Point, uint Entity)? asked;

    /// <summary>What to ask for now. <paramref name="changed"/>: the player changed the world since the last call that said
    /// so (kept until the walls are asked for). Call each client tick.</summary>
    public WallAskKind Due(long now, bool want, WorldPosition at, (WorldPosition Point, uint Entity)? aimed, bool changed)
    {
        if (!want) { Reset(); return WallAskKind.None; }
        edited |= changed;
        bool first = !wanted;
        if (now - askedAt < EveryMs) return WallAskKind.None; // also when a tool is put away and taken out again quickly
        bool walls = first || edited || now - wallsAt >= StaleMs || Far(at, stood, WalkedMetres);
        if (!walls && (aimed is not { } on || asked is { } was && was.Entity == on.Entity && !Far(on.Point, was.Point, AimedMetres)))
            return WallAskKind.None;
        wanted = true;
        askedAt = now;
        asked = aimed;
        if (!walls) return WallAskKind.Look;
        wallsAt = now;
        stood = at;
        edited = false;
        return WallAskKind.Walls;
    }

    private bool edited;

    /// <summary>The client dropped what it knew about the aimed object: the next aim asks again, on the same object too.</summary>
    public void Forget() => asked = null;

    /// <summary>Nothing was asked yet (another world, or no longer wanted).</summary>
    public void Reset() => (wanted, edited, asked) = (false, false, null);

    private static bool Far(WorldPosition a, WorldPosition b, double metres) => SelectPropsOperation.DistanceSquared(a, b) > metres * metres;
}
