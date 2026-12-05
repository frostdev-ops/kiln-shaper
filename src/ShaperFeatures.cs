using System.Reflection;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Server;

namespace KilnShaper;

/// <summary>A server-side part of a lane's feature with its own lifecycle (ticks, player leaves, stop clean-up): props'
/// hammer materials, chests, zones. The mod finds every class implementing this with a public constructor
/// <c>(ModContext)</c> or <c>(ModContext, ShaperServices)</c>, makes one when the server half starts, and disposes it when
/// the mod unloads. Tick thread.</summary>
public interface IShaperServerFeature : IDisposable;

/// <summary>A client-side part of a lane's feature (tick and render hooks, a tab's model). The mod finds every class
/// implementing this with a public constructor <c>(ModContext, IShaperSession, Func&lt;bool&gt; modeActive)</c>, makes one
/// when the client half starts, and disposes it when the mod unloads. <c>modeActive</c> says whether Shaper mode is on.
/// Client main thread.</summary>
public interface IShaperClientFeature : IDisposable
{
    /// <summary>While true, Shaper mode leaves the mouse buttons to the game (props' hammer: K5's free cursor, placing,
    /// attacking). Read every client tick.</summary>
    bool YieldsPointer => false;

    /// <summary>Offered the mouse wheel in Shaper mode before Shaper's own wheel handling (air distance, face push/pull):
    /// <paramref name="steps"/> notches (positive away from the player), <paramref name="vertical"/> while Q is held
    /// (props' raise/lower). Return true to consume it; the first feature that does wins. Client main thread.</summary>
    bool TryWheel(int steps, bool vertical) => false;

    /// <summary>A tool this feature has armed (when the panel has none): Shaper mode's clicks go to it. Null: none.</summary>
    IShaperTool? ArmedTool => null;

    /// <summary>s7-curve: a tool this feature hands the Shaper Wand while Shaper mode is off (curve points): the wand's
    /// clicks and Shift/Alt wheel go to it instead of the corners. Null: none (the wand sets corners).</summary>
    IShaperTool? WandTool => null;

    /// <summary>Puts this feature's armed tool away (Esc).</summary>
    void Disarm() { }

    /// <summary>Another tool was chosen: put this feature away completely, without restoring a previous tool or applying
    /// a pending stroke. Unlike Esc, this is not a one-layer step.</summary>
    void Deselect() => Disarm();

    /// <summary>A command the server handed to this client (<see cref="Operations.ClientCommand"/>, e.g.
    /// <c>schem load &lt;share code&gt;</c>): <paramref name="op"/> and its arguments. Return true when this feature runs
    /// it; the first that does wins. Client main thread.</summary>
    bool TryCommand(string op, Protocol.ShaperArgs args) => false;
}

/// <summary>Finds and builds the features.</summary>
public static class ShaperFeatures
{
    /// <summary>Offers a client-run command to the features in order; true when one ran it. A feature that throws is
    /// reported to <paramref name="failed"/> and skipped.</summary>
    public static bool OfferCommand(IEnumerable<IShaperClientFeature> features, string op, Protocol.ShaperArgs args,
        Action<Type, Exception>? failed)
    {
        foreach (var f in features)
        {
            try
            {
                if (f.TryCommand(op, args)) return true;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                failed?.Invoke(f.GetType(), e);
            }
        }
        return false;
    }

    /// <summary>Builds every <see cref="IShaperServerFeature"/> of this mod; failures go to <paramref name="failed"/>.</summary>
    public static List<IShaperServerFeature> StartServer(ModContext context, ShaperServices services, Action<Type, Exception> failed) =>
        Build<IShaperServerFeature>(failed, t =>
            t.GetConstructor([typeof(ModContext), typeof(ShaperServices)])?.Invoke([context, services]) ??
            t.GetConstructor([typeof(ModContext)])?.Invoke([context]));

    /// <summary>Builds every <see cref="IShaperClientFeature"/> of this mod; failures go to <paramref name="failed"/>.</summary>
    public static List<IShaperClientFeature> StartClient(ModContext context, IShaperSession session, Func<bool> modeActive,
        Action<Type, Exception> failed) =>
        Build<IShaperClientFeature>(failed, t =>
            t.GetConstructor([typeof(ModContext), typeof(IShaperSession), typeof(Func<bool>)])?.Invoke([context, session, modeActive]));

    /// <summary>Disposes every feature, reporting failures.</summary>
    public static void Stop<T>(List<T> features, Action<Type, Exception> failed) where T : IDisposable
    {
        foreach (var f in features)
        {
            try { f.Dispose(); }
            catch (Exception e) when (e is not OutOfMemoryException) { failed(f.GetType(), e); }
        }
        features.Clear();
    }

    private static List<T> Build<T>(Action<Type, Exception> failed, Func<Type, object?> make) where T : class
    {
        var list = new List<T>();
        foreach (var t in OperationRegistry.DiscoverTypes<T>(typeof(ShaperFeatures).Assembly))
        {
            try
            {
                if (make(t) is T f) list.Add(f);
                else failed(t, new MissingMethodException(t.FullName, "the feature constructor"));
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                failed(t, e is TargetInvocationException { InnerException: { } inner } ? inner : e);
            }
        }
        return list;
    }
}
