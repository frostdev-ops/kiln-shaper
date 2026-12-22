using System.Reflection;
using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Core;
using KilnShaper.Props;

namespace KilnShaper.Server;

/// <summary>What the first use of a tool after a server start would otherwise wait for, on the tick (0.1 to 0.4 s, lab 12-22): the list
/// of the game's objects, and .NET, which compiles a method when it is first called. Both are done once the world is there, before
/// the first player is.</summary>
public sealed class FirstUse : IShaperServerFeature
{
    private const int EveryTicks = 100;
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
    // These run on the frame of a game, never on the tick.
    private static readonly string[] Clients = ["KilnShaper.Client", "KilnShaper.Panel", "KilnShaper.PlanView", "KilnShaper.Preview"];

    private readonly ModContext context;
    private readonly ShaperServices services;
    private uint tick;
    private bool compiling;

    /// <summary>One for the server half.</summary>
    public FirstUse(ModContext context, ShaperServices services)
    {
        this.context = context;
        this.services = services;
        context.Tick.Pre += OnTick;
    }

    private void OnTick(in TickInfo _)
    {
        if (++tick % EveryTicks != 0 || !services.World.Available) return;
        KilnPropWorld.For(services).Prepare();
        if (compiling) return;
        compiling = true;
        if (!Capabilities.Is("tasks.pool")) return;
        try { context.Tasks.Run("shaper.first-use", k => LongWork.Job(() => Compile(ServerTypes(), k.Cancellation)), new KilnTaskOptions(LongRunning: true, Priority: KilnTaskPriority.Low)); }
        catch (Exception e) when (e is KilnUnavailableException or KilnTaskQueueFullException) { /* each at its first call, then */ }
    }

    /// <summary>Shaper's own types, without those only a game with a screen uses.</summary>
    internal static IEnumerable<Type> ServerTypes() =>
        new[] { typeof(FirstUse).Assembly, typeof(LongWork).Assembly }.SelectMany(TypesOf).Where(t => !Clients.Contains(t.Namespace));

    /// <summary>Compiles the methods of these types. One that can't be (it uses something this Kiln doesn't have) is left to its first
    /// call. Any thread.</summary>
    /// <returns>How many were compiled.</returns>
    internal static int Compile(IEnumerable<Type> types, CancellationToken cancel)
    {
        int compiled = 0;
        foreach (var type in types)
        {
            LongWork.Step(cancel);
            if (type.ContainsGenericParameters) continue;
            MethodBase[] methods;
            try { methods = [.. type.GetMethods(All), .. type.GetConstructors(All)]; }
            catch (Exception e) when (e is not OutOfMemoryException) { continue; }
            foreach (var method in methods)
            {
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
