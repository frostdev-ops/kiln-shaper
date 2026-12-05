using KilnShaper.Client;
using KilnShaper.Ops;

namespace KilnShaper.Panel;

/// <summary>Brushes shape while held (owner pick 12-04): every brush the panel arms, whether from the ring, a typed
/// <c>//brush</c> (ShaperPanelStaging.TryArmTool) or the wand's clicks on it, is s2-picks' <see cref="BrushDabTool"/>: each
/// dab goes straight to the server with a fresh seed, no preview and no Enter; a held stroke is one undo step. Its dabs go through a
/// <see cref="BrushDabGate"/>: one on its way at a time. Tests may swap the factory (it gets the gated session).</summary>
internal static class PanelBrushTools
{
    private static Func<IShaperSession, PanelDraft, string?, IShaperTool>? replaced;

    public static IShaperTool Create(IShaperSession session, PanelDraft draft, string? name, Func<long> clock, Action<Protocol.ShaperRefusal>? refused,
        Action<BrushDabGate>? pending = null)
    {
        var gated = new BrushDabGate(session, clock, refused, pending);
        return Volatile.Read(ref replaced) is { } factory ? factory(gated, draft, name) : new BrushDabTool(gated, draft, name);
    }

    /// <summary>Tests: use <paramref name="factory"/> until the lease is disposed.</summary>
    internal static IDisposable Override(Func<IShaperSession, PanelDraft, string?, IShaperTool> factory)
    {
        Interlocked.Exchange(ref replaced, factory);
        return new Lease(factory);
    }

    private sealed class Lease(Func<IShaperSession, PanelDraft, string?, IShaperTool> factory) : IDisposable
    {
        public void Dispose() => Interlocked.CompareExchange(ref replaced, null, factory);
    }
}
