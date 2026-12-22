using System.Runtime.ExceptionServices;
using Kiln;

namespace KilnShaper.Server;

/// <summary>Where Shaper's heavy, pure work runs (perf-mod): reading voxels into core's volume, a kernel, a paste plan,
/// a preview's faces and pages. On a server it is Kiln's own task pool (<see cref="KilnShaperTasks"/>,
/// <c>Context.Tasks</c>); without one, and in tests, the work runs inline (<see cref="InlineShaperTasks"/>). The work may
/// only touch what the caller handed it: no Kiln tick-only API (Kiln.Build, the grid, players, the network), no player
/// state. Awaited from tick code, the await comes back on the tick.</summary>
public interface IShaperTasks
{
    /// <summary>Whether <see cref="Run{T}"/> leaves the tick (false: the work runs inline, on the caller's thread).</summary>
    bool OffTick { get; }

    /// <summary>How many parts one operation may split its work into that really run at the same time (Kiln runs 2 of a
    /// mod's tasks at once).</summary>
    int Parallelism { get; }

    /// <summary>Runs <paramref name="work"/> and completes with its result, or its exception. <paramref name="cancel"/> asks it
    /// to stop: the work polls the token it gets.</summary>
    Task<T> Run<T>(string name, Func<CancellationToken, T> work, CancellationToken cancel);
}

/// <summary>Runs the work inline, on the caller's thread: tests, and a Kiln without a task pool.</summary>
public sealed class InlineShaperTasks : IShaperTasks
{
    /// <summary>The one instance.</summary>
    public static InlineShaperTasks Instance { get; } = new();

    /// <inheritdoc/>
    public bool OffTick => false;

    /// <inheritdoc/>
    public int Parallelism => 1;

    /// <inheritdoc/>
    public Task<T> Run<T>(string name, Func<CancellationToken, T> work, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(work);
        try
        {
            cancel.ThrowIfCancellationRequested();
            return Task.FromResult(work(cancel));
        }
        catch (OperationCanceledException e) when (cancel.IsCancellationRequested) { return Task.FromCanceled<T>(e.CancellationToken.IsCancellationRequested ? e.CancellationToken : cancel); }
        catch (Exception e) { return Task.FromException<T>(e); }
    }
}

/// <summary><see cref="IShaperTasks"/> on Kiln's task pool (<c>Context.Tasks</c>, capability <c>tasks.pool</c>): the work
/// runs on a Kiln worker, attributed to Kiln Shaper, cancelled when the request is cancelled or the mod unloads. The
/// work's own exceptions (a kernel refusing bad settings) come back to the caller instead of faulting the Kiln task, so
/// kiln.log only shows real faults. Without the pool the work runs inline.</summary>
[ServerOnly]
internal sealed class KilnShaperTasks(ModContext context) : IShaperTasks
{
    /// <inheritdoc/>
    public bool OffTick => Capabilities.Is("tasks.pool");

    /// <inheritdoc/>
    public int Parallelism => Capabilities.Is("tasks.pool") ? 2 : 1;

    /// <inheritdoc/>
    public async Task<T> Run<T>(string name, Func<CancellationToken, T> work, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(work);
        cancel.ThrowIfCancellationRequested();
        if (!Capabilities.Is("tasks.pool")) return work(cancel);
        KilnTask<Result<T>> task;
        try
        {
            task = context.Tasks.Run(name, k =>
            {
                using var both = CancellationTokenSource.CreateLinkedTokenSource(k.Cancellation, cancel);
                // Only here: work that has to run inline is on the tick, which never rests.
                try { return Task.FromResult(new Result<T>(Core.LongWork.Job(() => work(both.Token)), null)); }
                catch (Exception e) when (e is not OutOfMemoryException) { return Task.FromResult(new Result<T>(default!, ExceptionDispatchInfo.Capture(e))); }
            });
        }
        catch (Exception e) when (e is KilnUnavailableException or KilnTaskQueueFullException)
        {
            return work(cancel);
        }
        using var stop = cancel.Register(static t => ((KilnTask)t!).Cancel(), task);
        var result = await task;
        result.Error?.Throw();
        return result.Value;
    }

    private readonly record struct Result<T>(T Value, ExceptionDispatchInfo? Error);
}
