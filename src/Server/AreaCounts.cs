using KilnShaper.Selections;

namespace KilnShaper.Server;

/// <summary>far-shapes: counts the cells of a player's areas off the tick, one at a time. Requests for the same area share its count.
/// A count goes on only while somebody waits for it: it stops when the area was replaced, on Stop, when the player leaves and when the
/// server stops, and its area stays uncounted. Tick thread; the counting itself is not.</summary>
internal sealed class AreaCounts
{
    private sealed class Wait(ISelection area, bool whileMarked)
    {
        public readonly ISelection Area = area;
        public readonly bool WhileMarked = whileMarked;
        public bool Over; // no longer wanted: it ends as soon as the count that runs does
    }

    private readonly List<Wait> waiting = [];
    private ISelection? counting;
    private CancellationTokenSource? stop;
    private Task ended = Task.CompletedTask;

    /// <summary>Whether somebody waits for the count of <paramref name="area"/>.</summary>
    public bool Wants(ISelection? area) => waiting.Exists(w => !w.Over && ReferenceEquals(w.Area, area));

    /// <summary>Counts <paramref name="area"/>; its <see cref="ISelection.CellCount"/> answers at once afterwards.</summary>
    /// <param name="area">The area.</param>
    /// <param name="tasks">Where the counting runs.</param>
    /// <param name="whileMarked">Only wanted while the player has it marked (<see cref="Replaced"/>).</param>
    /// <param name="cancel">The request that wants it.</param>
    /// <exception cref="OperationCanceledException">It is no longer wanted.</exception>
    public async Task Count(ISelection area, IShaperTasks tasks, bool whileMarked, CancellationToken cancel)
    {
        var me = new Wait(area, whileMarked);
        waiting.Add(me);
        try
        {
            while (!area.CellCountKnown)
            {
                cancel.ThrowIfCancellationRequested();
                if (me.Over) throw new OperationCanceledException();
                bool mine = counting is null || ReferenceEquals(counting, area);
                if (counting is null) Start(area, tasks);
                try { await ended.WaitAsync(cancel); }
                catch (Exception) when (!mine && !cancel.IsCancellationRequested) { } // whoever wants that area hears of it
            }
        }
        finally
        {
            waiting.Remove(me);
            StopUnwanted();
        }
    }

    /// <summary>The player marked another area, or none.</summary>
    public void Replaced()
    {
        foreach (var w in waiting)
            if (w.WhileMarked) w.Over = true;
        StopUnwanted();
    }

    /// <summary>Stops the count that runs and every one waiting for its turn. False: there was none.</summary>
    public bool Stop()
    {
        if (waiting.Count == 0) return false;
        foreach (var w in waiting) w.Over = true;
        StopUnwanted();
        return true;
    }

    private void Start(ISelection area, IShaperTasks tasks)
    {
        var told = stop = new CancellationTokenSource();
        counting = area;
        ended = Run();

        async Task Run()
        {
            try { await tasks.Run("shaper.count", cancel => Core.LongWork.Job(() => area.CountCells(cancel)), told.Token); }
            catch (OperationCanceledException) when (told.IsCancellationRequested) { }
            finally
            {
                counting = null;
                told.Dispose();
            }
        }
    }

    private void StopUnwanted()
    {
        if (counting is { } area && !Wants(area)) stop!.Cancel();
    }
}
