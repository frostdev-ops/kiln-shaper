using KilnShaper.Ops;
using KilnShaper.Server;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>What is made ready while the server starts, so that the first use of a tool doesn't wait for it.</summary>
public sealed class FirstUseTests
{
    [Fact]
    public void The_tools_and_what_they_call_are_compiled_and_nothing_of_a_games_screen()
    {
        var types = FirstUse.ServerTypes().ToHashSet();
        Assert.Contains(typeof(RequestPipeline), types);
        Assert.Contains(typeof(CellIo), types);
        Assert.Contains(typeof(Core.LongWork), types);
        Assert.DoesNotContain(types, t => t.Namespace is "KilnShaper.Panel" or "KilnShaper.Client" or "KilnShaper.PlanView" or "KilnShaper.Preview");
        Assert.InRange(FirstUse.Compile([typeof(CellIo), typeof(RequestPipeline), typeof(List<>), typeof(IDisposable)], CancellationToken.None), 20, 1000);
    }

    [Fact]
    public void It_ends_when_the_mod_is_unloaded()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Throws<OperationCanceledException>(() => FirstUse.Compile([typeof(CellIo)], stop.Token));
    }
}
