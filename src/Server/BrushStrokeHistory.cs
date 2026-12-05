using Kiln;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;

namespace KilnShaper.Server;

/// <summary>One held brush stroke, one Kiln transaction. Dabs borrow its options; release commits it. History requests,
/// the next edit and player/server teardown also close it, so a lost release never hides a change from Undo.</summary>
internal sealed class BrushStrokeHistory(PlayerShaperState state, IShaperEditGroup group, EditSettings settings, long stroke)
{
    private const string StateKey = "brush.history";
    private readonly IShaperEditGroup transaction = group;
    private bool active, ending, closed;
    private long journal;

    internal static long StrokeOf(ShaperRequest request) =>
        request.Op == "brush" && request.Args.TryGetLong(BrushAim.StrokeKey, out long id) && id > 0 ? id : 0;

    private static BrushStrokeHistory? Current(PlayerShaperState state) =>
        state.Extra.TryGetValue(StateKey, out var value) ? value as BrushStrokeHistory : null;

    internal static bool IsOpen(PlayerShaperState state) => Current(state) is { closed: false };

    /// <summary>Called only when a plan is ready to write (never for previews or no-change dabs).</summary>
    internal static IShaperEditGroup Begin(OperationContext ctx)
    {
        long id = StrokeOf(ctx.Request);
        if (id == 0) return ctx.World.BeginGroup(ctx.Edit);
        var history = Current(ctx.State);
        if (history is null || history.closed || history.strokeId != id || history.editSettings with { InBases = ctx.Edit.InBases } != ctx.Edit)
        {
            Finish(ctx.State);
            history = new BrushStrokeHistory(ctx.State, ctx.World.BeginGroup(ctx.Edit), ctx.Edit, id);
            ctx.State.Extra[StateKey] = history;
        }
        if (history.active) throw new InvalidOperationException("A brush dab is already writing.");
        history.active = true;
        return new Sample(history, history.transaction.OptionsFor(ctx.Edit), ctx.Cancel);
    }

    private readonly long strokeId = stroke;
    private readonly EditSettings editSettings = settings;

    /// <summary>Close before another edit (unless it continues this stroke) or any history read/reversal. Never close a
    /// running dab from a concurrent preview: the pipeline returns Busy for history while a change is running.</summary>
    internal static void Before(PlayerShaperState state, ShaperRequest request, string op, OperationTraits traits)
    {
        if (state.Job is not null) return;
        if (op is "undo" or "redo" or "history" ||
            (traits & OperationTraits.Edits) != 0 && (request.Flags & RequestFlags.Preview) == 0 &&
            Current(state) is { } history && history.strokeId != StrokeOf(request))
            Finish(state);
    }

    internal static long Finish(PlayerShaperState state, long stroke = 0)
    {
        var history = Current(state);
        if (stroke != 0 && state.Job is { Op: "brush" } dab && dab.BrushStroke == stroke)
        {
            // A timed-out reply can send release before this dab has even opened/borrowed its transaction.
            // Keep an earlier dab's transaction open too: this final dab must still join the same undo entry.
            dab.BrushReleased = true;
            if (history?.strokeId == stroke) history.ending = true;
            return 0;
        }
        if (history is null || stroke != 0 && history.strokeId != stroke) return 0;
        history.ending = true;
        if (history.active) return 0; // a release arriving during a dab closes at its last write
        return history.Close();
    }

    private long Close()
    {
        if (closed) return journal;
        journal = transaction.Commit(); // keep it open if Kiln throws, so a later close can retry
        closed = true;
        transaction.Dispose();
        // A release/cancel may close from Sample.Commit rather than Finish. Drop that path's reference too.
        if (ReferenceEquals(Current(state), this)) state.Extra.Remove(StateKey);
        return journal;
    }

    private sealed class Sample(BrushStrokeHistory history, BuildOptions options, CancellationToken cancel) : IShaperEditGroup
    {
        private bool completed;
        public BuildOptions Options => options;
        public PasteOptions PasteOptions(PasteOptions? from = null) => history.transaction.PasteOptions(from);
        public long Commit()
        {
            if (!completed) { completed = true; history.active = false; }
            return cancel.IsCancellationRequested || history.ending ? history.Close() : 0;
        }
        public void Dispose() { } // only the stroke owns the underlying transaction
    }

}
