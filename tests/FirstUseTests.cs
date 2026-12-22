using System.Reflection;
using Kiln;
using KilnShaper.Ops;
using KilnShaper.Panel;
using KilnShaper.PlanView;
using KilnShaper.Server;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>What is made ready while the server starts, so that the first use of a tool doesn't wait for it.</summary>
public sealed class FirstUseTests
{
    private readonly ModContext context = (ModContext)Activator.CreateInstance(typeof(ModContext), BindingFlags.Instance | BindingFlags.NonPublic,
        null, [new ModInfo("kiln-shaper", "Shaper", "1", AppContext.BaseDirectory), null, AppContext.BaseDirectory], null)!;
    private readonly MethodInfo tick = typeof(TickEvents).GetMethod("RaisePre", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private void Ticks(int count)
    {
        for (int i = 0; i < count; i++) tick.Invoke(context.Tick, [default(TickInfo)]);
    }

    [Fact]
    public void The_tools_and_what_they_call_are_compiled_and_nothing_of_a_games_screen()
    {
        var types = FirstUse.ServerTypes().ToHashSet();
        Assert.Contains(typeof(RequestPipeline), types);
        Assert.Contains(typeof(CellIo), types);
        Assert.Contains(typeof(Core.LongWork), types);
        Assert.DoesNotContain(types, t => t.Namespace is "KilnShaper.Client" or "KilnShaper.Preview" || t == typeof(ShaperPanel) || t == typeof(Zones.ZonesClientRuntime));
        Assert.InRange(FirstUse.Compile([typeof(CellIo), typeof(RequestPipeline), typeof(List<>), typeof(IDisposable)], CancellationToken.None), 20, 1000);
    }

    [Fact]
    public void An_action_of_the_server_is_compiled_wherever_it_stands()
    {
        var types = FirstUse.ServerTypes().ToHashSet();
        foreach (var action in new[] { typeof(PlanPickOperation), typeof(PanelCatalogueOperation) })
        {
            Assert.Contains(action, types);
            Assert.All(action.GetNestedTypes(BindingFlags.NonPublic), t => Assert.Contains(t, types)); // where its work is after an await
        }
    }

    [Fact]
    public void Compiling_runs_nothing()
    {
        Assert.InRange(FirstUse.Compile([typeof(Touchy), typeof(Precise)], CancellationToken.None), 4, 20);
        Assert.Equal(0, touched);
        Assert.Equal(3, Touchy.Get() + Precise.Get());
        Assert.Equal(2, touched);
    }

    private static int touched;
    private static int Touch() => ++touched;
    private static class Touchy { private static readonly int first = Touch(); public static int Get() => first; }
    private static class Precise { private static readonly int second; static Precise() => second = Touch(); public static int Get() => second; }

    [Fact]
    public void It_ends_when_the_mod_is_unloaded()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Throws<OperationCanceledException>(() => FirstUse.Compile([typeof(CellIo)], stop.Token));
    }

    [Fact]
    public void Both_begin_once_the_world_is_there_and_the_compiling_is_tried_until_it_can_start()
    {
        bool ready = false, room = false;
        int lists = 0, compiles = 0;
        using (new FirstUse(context, () => ready, () => ++lists == 1, () => { compiles++; return room; }))
        {
            Ticks(500);
            Assert.Equal((0, 0), (lists, compiles));
            ready = true;
            Ticks(100);
            Assert.Equal((1, 1), (lists, compiles));
            Ticks(200);
            Assert.Equal((2, 2), (lists, compiles)); // Kiln had no room for the task
            room = true;
            Ticks(2_000);
            Assert.Equal((12, 3), (lists, compiles));
        }
        Ticks(1_000);
        Assert.Equal((12, 3), (lists, compiles)); // the mod is unloaded
    }

    [Fact]
    public void A_list_that_is_never_done_holds_up_the_tick_ever_less_often()
    {
        // A quarter of a second each time, on a game version whose objects Kiln can't read, or where a mod keeps changing the items.
        int lists = 0;
        using var first = new FirstUse(context, () => true, () => { lists++; return true; }, () => true);
        Ticks(20 * 60 * 24); // twenty minutes
        Assert.InRange(lists, 3, 9);
    }
}
