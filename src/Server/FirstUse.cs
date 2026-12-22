using System.Reflection;
using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Core;
using KilnShaper.Operations;
using KilnShaper.Props;

namespace KilnShaper.Server;

/// <summary>What the first use of a tool after a server start would otherwise wait for, on the tick (0.1 to 0.4 s, lab 12-22): the list
/// of the game's objects, and .NET, which compiles a method when it is first called. Both are done once the world is there, before
/// the first player is.</summary>
public sealed class FirstUse : IShaperServerFeature
{
    private const int EveryTicks = 100;
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
    // What draws on the frame of a game. The few actions that stand beside it run on the tick.
    private static readonly string[] Clients = ["KilnShaper.Client", "KilnShaper.Panel", "KilnShaper.PlanView", "KilnShaper.Preview"];

    private readonly ModContext context;
    private readonly Func<bool> ready, list, compile;
    private uint tick, wait = EveryTicks;
    private bool compiling;

    /// <summary>One for the server half.</summary>
    public FirstUse(ModContext context, ShaperServices services)
        : this(context, () => services.World.Available, () => KilnPropWorld.For(services).Prepare(), () => StartCompiling(context)) { }

    /// <param name="context">The mod's.</param>
    /// <param name="ready">Whether the world is there.</param>
    /// <param name="list">Makes the list of objects, and says whether that took time now.</param>
    /// <param name="compile">Starts the compiling, or says that it can't yet.</param>
    internal FirstUse(ModContext context, Func<bool> ready, Func<bool> list, Func<bool> compile)
    {
        (this.context, this.ready, this.list, this.compile) = (context, ready, list, compile);
        context.Tick.Pre += OnTick;
    }

    private void OnTick(in TickInfo _)
    {
        if (++tick < wait) return;
        tick = 0;
        if (!ready()) return;
        // The list takes its time on the tick. Where it is never done (the items keep changing, or the game's objects don't come), each
        // time waits twice as long as the last.
        if (list()) wait *= 2;
        compiling = compiling || compile();
    }

    // A long-running task has a thread of its own, so players' work keeps both of the mod's places in the pool.
    private static bool StartCompiling(ModContext context)
    {
        if (!Capabilities.Is("tasks.pool")) return false;
        try { context.Tasks.Run("shaper.first-use", k => LongWork.Job(() => Compile(ServerTypes(), k.Cancellation)), new KilnTaskOptions(LongRunning: true, Priority: KilnTaskPriority.Low)); }
        catch (Exception e) when (e is KilnUnavailableException or KilnTaskQueueFullException) { return false; }
        return true;
    }

    /// <summary>Shaper's own types, without those only a game with a screen uses.</summary>
    internal static IEnumerable<Type> ServerTypes() =>
        new[] { typeof(FirstUse).Assembly, typeof(LongWork).Assembly }.SelectMany(TypesOf).Where(OnServer);

    private static bool OnServer(Type type)
    {
        while (type.DeclaringType is { } outer) type = outer; // what the compiler makes of a method's lambdas and awaits
        return typeof(IShaperOperation).IsAssignableFrom(type) || !Clients.Contains(type.Namespace) && !type.IsDefined(typeof(ClientOnlyAttribute), false);
    }

    /// <summary>Compiles the methods of these types. One that can't be (it uses something this Kiln doesn't have) is left to its first
    /// call. It runs none of them, and no static constructor. Any thread.</summary>
    /// <returns>How many were compiled.</returns>
    internal static int Compile(IEnumerable<Type> types, CancellationToken cancel)
    {
        int compiled = 0;
        foreach (var type in types)
        {
            if (type.ContainsGenericParameters) continue;
            MethodBase[] methods;
            try { methods = [.. type.GetMethods(All), .. type.GetConstructors(All)]; }
            catch (Exception e) when (e is not OutOfMemoryException) { continue; }
            foreach (var method in methods)
            {
                LongWork.Step(cancel);
                if (method.IsAbstract || method.ContainsGenericParameters) continue;
                try
                {
                    RuntimeHelpers.PrepareMethod(method.MethodHandle);
                    compiled++;
                }
                catch (Exception e) when (e is not OutOfMemoryException) { /* at its first call */ }
            }
        }
        return compiled;
    }

    private static IEnumerable<Type> TypesOf(Assembly assembly)
    {
        try { return assembly.GetTypes(); }
        catch (ReflectionTypeLoadException e) { return e.Types.OfType<Type>(); }
    }

    /// <inheritdoc/>
    public void Dispose() => context.Tick.Pre -= OnTick;
}
