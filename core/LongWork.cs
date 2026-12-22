using System.Diagnostics;
using System.Runtime.InteropServices;

namespace KilnShaper.Core;

/// <summary>For loops that can run for more than a moment off the tick: call <see cref="Step"/> once a row, a layer or every few
/// thousand cells. It ends the work when nobody wants it any more, and it lets the runtime in.
/// <para>That second part matters under Wine and Proton: .NET can't stop a thread there that only computes, and a garbage
/// collection waits until every thread has stopped. The whole game or server then stands still until the loop lets it go ahead: at
/// its next step, or on some versions of Wine at the next one that rests, a few milliseconds later.</para></summary>
public static class LongWork
{
    /// <summary>The most cells a loop looks at between two steps, when a look costs next to nothing (a few nanoseconds).</summary>
    public const int Cells = 4096;

    /// <summary>The same when a look can take microseconds: smoothing a cell, or asking an outline of many corners or a thick curve
    /// about one.</summary>
    public const int SlowCells = 256;

    private static readonly long Between = Stopwatch.Frequency / 200; // 5 ms

    [ThreadStatic]
    private static long rested;

    [ThreadStatic]
    private static long steps;

    [ThreadStatic]
    private static long rests;

    /// <summary>How many steps this thread has made: the tests count the cells between two.</summary>
    internal static long Steps => steps;

    /// <summary>How many of them rested, for the tests.</summary>
    internal static long Rests => rests;

    /// <summary>Runs a job off the tick. Its first rest comes a few milliseconds after it began, so a small one makes none: on a
    /// busy processor every rest can cost a turn of several milliseconds.</summary>
    public static T Job<T>(Func<T> work)
    {
        long outer = rested;
        rested = Stopwatch.GetTimestamp();
        try { return work(); }
        finally { rested = outer; }
    }

    /// <summary>Goes on, or ends the work. Every few milliseconds a job (<see cref="Job"/>) or a thread of the pool also gives other
    /// threads a turn; the tick and the frame never do, they hold up their own thread anyway.</summary>
    /// <exception cref="OperationCanceledException"><paramref name="cancel"/> fired.</exception>
    public static void Step(CancellationToken cancel = default)
    {
        steps++;
        cancel.ThrowIfCancellationRequested();
        long now = Stopwatch.GetTimestamp();
        if (now - rested < Between || rested == 0 && !Thread.CurrentThread.IsThreadPoolThread) return;
        Thread.Yield(); // proven under Wine 9 and 11, Proton 10 and GE-Proton 11; looking at the token isn't enough
        rested = Stopwatch.GetTimestamp();
        rests++;
    }

    /// <summary>After <paramref name="cells"/> more cells (a row, a column): a <see cref="Step"/> once <paramref name="most"/> have
    /// gone by since the last one. Short rows cost next to nothing this way.</summary>
    /// <param name="passed">The loop's own count, from 0.</param>
    /// <param name="cells">How many cells it looked at, or is about to.</param>
    /// <param name="cancel">Ends the work.</param>
    /// <param name="most">Fewer than <see cref="Cells"/> where a cell takes longer.</param>
    public static void Row(ref int passed, int cells, CancellationToken cancel = default, int most = Cells)
    {
        if (cells < most - passed) { passed += cells; return; }
        passed = 0;
        Step(cancel);
    }

    /// <summary>A box in pieces of at most <paramref name="most"/> cells with a <see cref="Step"/> before each. The pieces' cells one
    /// after the other are the box's (x fastest, then y, then z).</summary>
    public static IEnumerable<CellBox> Parts(CellBox box, CancellationToken cancel = default, int most = Cells)
    {
        if (box.IsEmpty) yield break;
        int wide = Math.Min(box.SizeX, most);
        int high = wide < box.SizeX ? 1 : Math.Min(box.SizeY, most / wide);
        int deep = high < box.SizeY ? 1 : Math.Min(box.SizeZ, most / (wide * high));
        for (int z = 0; z < box.SizeZ; z += deep)
        for (int y = 0; y < box.SizeY; y += high)
        for (int x = 0; x < box.SizeX; x += wide)
        {
            Step(cancel);
            yield return new CellBox(box.X + x, box.Y + y, box.Z + z, Math.Min(wide, box.SizeX - x), Math.Min(high, box.SizeY - y),
                Math.Min(deep, box.SizeZ - z));
        }
    }

    /// <summary>Sorts a list in which no two items are equal: the same as its own <c>Sort</c>, which is one long call. Short runs are
    /// sorted, then merged two at a time.</summary>
    public static void Sort<T>(List<T> list, Comparison<T> compare, CancellationToken cancel = default)
    {
        var items = CollectionsMarshal.AsSpan(list);
        for (int i = 0; i < items.Length; i += Cells)
        {
            Step(cancel);
            items.Slice(i, Math.Min(Cells, items.Length - i)).Sort(compare);
        }
        if (items.Length <= Cells) return;
        Span<T> from = items, to = new T[items.Length];
        bool inList = true;
        for (long run = Cells; run < items.Length; run *= 2, inList = !inList)
        {
            for (long start = 0; start < items.Length; start += 2 * run)
            {
                int middle = (int)Math.Min(start + run, items.Length), end = (int)Math.Min(start + 2 * run, items.Length);
                for (int i = (int)start, a = i, b = middle; i < end; i++)
                {
                    if (i % Cells == 0) Step(cancel);
                    to[i] = b == end || a < middle && compare(from[a], from[b]) < 0 ? from[a++] : from[b++];
                }
            }
            var merged = to;
            to = from;
            from = merged;
        }
        if (!inList) from.CopyTo(items);
    }
}
