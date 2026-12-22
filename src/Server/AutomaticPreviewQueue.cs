using KilnShaper.Operations;
using KilnShaper.Protocol;

namespace KilnShaper.Server;

/// <summary>One player's automatic previews: one running calculation and one replaceable pending request. Requests
/// superseded before starting do no work. Computation starts at most three times a second, on the server tick. perf-mod: a
/// newer request also cancels the running one (its token), which stops at its next check and answers as replaced; so
/// does the queue closing (the player left, the server stopped). A preview changes nothing, so stopping one is always safe.</summary>
/// <param name="nextTick">Waits for the next server tick.</param>
/// <param name="language">The player's language now, for the queue's own answers (null: English).</param>
internal sealed class AutomaticPreviewQueue(Func<Task> nextTick, Func<string?>? language = null) : IDisposable
{
    private sealed record Pending(uint Id, Func<CancellationToken, Task<OperationOutcome>> Run, TaskCompletionSource<OperationOutcome> Answer)
    {
        public CancellationTokenSource Cancel { get; } = new();
    }

    private readonly object gate = new();
    private readonly CancellationTokenSource stop = new();
    private Pending? pending, running;
    private bool draining, disposed;
    private long nextStart;
    private OperationOutcome Replaced() => OperationOutcome.Refused(RefusalCode.Busy, ShaperLocale.In(language?.Invoke(), "errors.preview.replaced"));

    public Task<OperationOutcome> Submit(Func<CancellationToken, Task<OperationOutcome>> run, uint id = 0)
    {
        var item = new Pending(id, run, new());
        bool start;
        Pending? superseded;
        lock (gate)
        {
            if (disposed) return Task.FromResult(Replaced());
            pending?.Answer.TrySetResult(Replaced());
            pending = item;
            superseded = running;
            start = !draining;
            draining = true;
        }
        Stop(superseded);
        if (start) _ = Drain();
        return item.Answer.Task;
    }

    /// <summary>The player dropped the preview of request <paramref name="id"/>: while it waits here it never starts. False: it isn't
    /// waiting (the one that runs is stopped like any request).</summary>
    public bool Withdraw(uint id)
    {
        lock (gate)
        {
            if (pending is not { } waits || waits.Id != id) return false;
            pending = null;
            waits.Answer.TrySetResult(Replaced());
            return true;
        }
    }

    /// <summary>The player asked for a preview themselves. The server keeps one plan per player, so an automatic one that finished after
    /// theirs would take its place: the waiting one is dropped and the running one stops.</summary>
    public void Supersede()
    {
        Pending? active;
        lock (gate)
        {
            pending?.Answer.TrySetResult(Replaced()); pending = null;
            active = running;
        }
        Stop(active);
    }

    // Outside the lock: a cancel runs its callbacks (a Kiln task's cancel) at once.
    private static void Stop(Pending? item)
    {
        try { item?.Cancel.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private async Task Drain()
    {
        Pending? active = null;
        try
        {
            while (true)
            {
                int delay = (int)Math.Clamp(nextStart - Environment.TickCount64, 0, 334);
                if (delay > 0) await Task.Delay(delay, stop.Token);
                // A tick boundary also lets a burst of slider changes collapse to its last request.
                await nextTick().WaitAsync(stop.Token);
                lock (gate)
                {
                    if (disposed) return;
                    active = pending; pending = null;
                    if (active is null) { draining = false; return; }
                    running = active;
                }
                nextStart = Environment.TickCount64 + 334;
                OperationOutcome outcome;
                try { outcome = await active.Run(active.Cancel.Token); }
                catch (OperationCanceledException) when (active.Cancel.IsCancellationRequested) { outcome = Replaced(); }
                lock (gate) running = null;
                // A preview stopped because a newer one came (or the queue closed) answers as replaced.
                active.Answer.TrySetResult(active.Cancel.IsCancellationRequested && !outcome.Ok ? Replaced() : outcome);
                active.Cancel.Dispose();
                active = null;
                lock (gate)
                    if (pending is null) { draining = false; return; }
            }
        }
        catch (Exception e) // of any kind: a queue that isn't told it ended never runs another preview
        {
            var outcome = OperationOutcome.Refused(RefusalCode.Failed,
                e is OperationCanceledException ? ShaperLocale.In(language?.Invoke(), "errors.preview.stopped")
                    : ShaperLocale.In(language?.Invoke(), "errors.preview.failed"));
            lock (gate)
            {
                running = null;
                active?.Answer.TrySetResult(outcome);
                pending?.Answer.TrySetResult(outcome); pending = null; draining = false;
            }
        }
    }

    public void Dispose()
    {
        Pending? active;
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            pending?.Answer.TrySetResult(Replaced()); pending = null;
            active = running;
            stop.Cancel();
        }
        Stop(active);
    }
}
