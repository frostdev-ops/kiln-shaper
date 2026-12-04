using KilnShaper.Operations;
using KilnShaper.Protocol;

namespace KilnShaper.Server;

/// <summary>One player's automatic previews: one running calculation and one replaceable pending request. Requests
/// superseded before starting do no work. Computation starts at most three times a second, on the server tick.</summary>
internal sealed class AutomaticPreviewQueue(Func<Task> nextTick) : IDisposable
{
    private sealed record Pending(Func<Task<OperationOutcome>> Run, TaskCompletionSource<OperationOutcome> Answer);
    private readonly object gate = new();
    private readonly CancellationTokenSource stop = new();
    private Pending? pending;
    private bool draining, disposed;
    private long nextStart;
    private static OperationOutcome Replaced() => OperationOutcome.Refused(RefusalCode.Busy, "A newer preview replaced this one.");

    public Task<OperationOutcome> Submit(Func<Task<OperationOutcome>> run)
    {
        var item = new Pending(run, new());
        bool start;
        lock (gate)
        {
            if (disposed) return Task.FromResult(Replaced());
            pending?.Answer.TrySetResult(Replaced());
            pending = item;
            start = !draining;
            draining = true;
        }
        if (start) _ = Drain();
        return item.Answer.Task;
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
                }
                nextStart = Environment.TickCount64 + 334;
                var outcome = await active.Run();
                active.Answer.TrySetResult(outcome);
                active = null;
                lock (gate)
                    if (pending is null) { draining = false; return; }
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            var outcome = OperationOutcome.Refused(RefusalCode.Failed,
                e is OperationCanceledException ? "Preview stopped." : "The preview couldn't be made. Try again.");
            lock (gate)
            {
                active?.Answer.TrySetResult(outcome);
                pending?.Answer.TrySetResult(outcome); pending = null; draining = false;
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            pending?.Answer.TrySetResult(Replaced()); pending = null;
            stop.Cancel();
        }
    }
}
