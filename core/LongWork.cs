using System.Diagnostics;

namespace KilnShaper.Core;

/// <summary>For loops that can run for more than a moment off the tick: call <see cref="Step"/> once a row, a layer or every few
/// thousand cells. It ends the work when nobody wants it any more, and every few milliseconds it lets the runtime in.
/// <para>That second part matters under Wine and Proton: .NET can't stop a thread there that only computes, and a garbage
/// collection waits until every thread has stopped. The whole game or server then stands still for as long as the loop
/// takes.</para></summary>
public static class LongWork
{
    private static readonly long Between = Stopwatch.Frequency / 200; // 5 ms

    [ThreadStatic]
    private static long rested;

    /// <summary>Goes on, or ends the work.</summary>
    /// <exception cref="OperationCanceledException"><paramref name="cancel"/> fired.</exception>
    public static void Step(CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        long now = Stopwatch.GetTimestamp();
        if (now - rested < Between) return;
        Thread.Sleep(0);
        rested = Stopwatch.GetTimestamp();
    }
}
