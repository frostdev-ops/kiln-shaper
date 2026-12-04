using System.Globalization;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper.Operations;

/// <summary>Undo or redo the player's own newest changes (K2: Kiln.Build's per-owner history). A cell someone changed
/// since stays as it is. <c>count</c> (or the first word) steps, or <c>to=&lt;journal id&gt;</c>: undo that change and
/// every newer one, or redo up to and including it (the History tab's "Jump to"). A preview only reads the history and
/// answers how many changes and about how many cells would go back; it changes nothing.</summary>
public abstract class HistoryStepOperation : ShaperOperation
{
    /// <summary>The most steps one request takes.</summary>
    public const int MaxSteps = 64;

    /// <inheritdoc/>
    public override ShaperTabs Tab => ShaperTabs.History;

    /// <inheritdoc/>
    public override OperationTraits Traits => OperationTraits.None;

    /// <inheritdoc/>
    public override bool SupportsPreview => true;

    /// <summary>True for redo.</summary>
    protected abstract bool Forward { get; }

    /// <summary>An entry's name, with Shaper's rename when it has one (<see cref="HistoryLabels"/>).</summary>
    private static string HistoryName(OperationContext ctx, long journal, string label) =>
        ctx.Services?.HistoryLabels.For(journal, label) ?? label;

    /// <inheritdoc/>
    public override async Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        if (!ctx.World.Available) return OperationOutcome.Refused(RefusalCode.Unavailable, ctx.World.WhyUnavailable);
        string owner = ctx.State.HistoryOwner;
        var list = Forward ? ctx.World.RedoHistory(owner) : ctx.World.History(owner);
        int count;
        if (ctx.Args.Get("to") is { } to)
        {
            if (!long.TryParse(to, System.Globalization.NumberStyles.Integer, CultureInfo.InvariantCulture, out long target))
                return OperationOutcome.Refused(RefusalCode.BadArguments, "Pick a change from your history.");
            int index = -1;
            for (int i = 0; i < list.Count && i < MaxSteps; i++)
                if (list[i].JournalId == target) { index = i; break; }
            if (index < 0)
                return OperationOutcome.Refused(RefusalCode.BadArguments,
                    Forward ? "That change can't be redone any more." : "That change isn't in your history any more.");
            count = index + 1;
        }
        else if (!OperationArgs.Count(ctx.Args, "count", 0, 1, 1, MaxSteps, out count))
            return OperationOutcome.Refused(RefusalCode.BadArguments, $"Give how many steps as a whole number from 1 to {MaxSteps}.");
        if (list.Count == 0)
            return OperationOutcome.Refused(RefusalCode.Nothing, Forward ? "Nothing to redo." : "Nothing to undo.");

        if (ctx.PreviewOnly)
        {
            var steps = list.Take(count).ToList();
            long cells = steps.Sum(e => e.Cells);
            string what = steps.Count == 1 ? HistoryName(ctx, steps[0].JournalId, steps[0].Label) : $"{steps.Count} changes";
            var preview = new ShaperArgs().Set("steps", steps.Count).Set("cells", cells).Set("to", steps[^1].JournalId);
            return OperationOutcome.Done(string.Create(CultureInfo.InvariantCulture,
                $"{(Forward ? "Redoing" : "Undoing")} {what} would change about {cells:N0} cell{(cells == 1 ? "" : "s")}."), 0, 0, preview);
        }

        if (ctx.State.Job is not null)
            return OperationOutcome.Refused(RefusalCode.Busy, "Your last change is still running. Wait for it, or cancel it.");
        var done = new List<HistoryStep>();
        for (int i = 0; i < count; i++)
        {
            var step = Forward ? await ctx.World.Redo(owner) : await ctx.World.Undo(owner);
            if (step is null) break;
            done.Add(step);
            if (!step.Complete && step.CellsRestored == 0) break;
        }
        if (done.Count == 0)
            return OperationOutcome.Refused(RefusalCode.Nothing, Forward ? "Nothing to redo." : "Nothing to undo.");
        long restored = done.Sum(s => s.CellsRestored), kept = done.Sum(s => s.CellsKept);
        string said = done.Count == 1 ? HistoryName(ctx, done[0].JournalId, done[0].Label) : $"{done.Count} changes";
        string back = Forward ? "changed again" : "back as they were";
        var water = done.Where(s => s.HasWater).ToList();
        var parts = new List<string>();
        if (restored > 0 || water.Count == 0)
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{restored:N0} cell{(restored == 1 ? "" : "s")} {back}"));
        // s4-water: Kiln.Water's K2 undo is best effort; it says how much water went back and, when some had moved on, why.
        if (water.Count > 0) parts.Add($"{WaterOps.WaterWords.Volume(water.Sum(s => s.WaterRestored))} {back}");
        // s6-adopt: steps that hold no cells (a loot chest's settings, props) say what they undid, not "0 cells".
        bool cellFree = restored == 0 && kept == 0 && water.Count == 0 && list.Take(done.Count).All(e => e.Cells == 0);
        string text = cellFree ? $"{(Forward ? "Redid" : "Undid")} {said}." : $"{(Forward ? "Redid" : "Undid")} {said}: {string.Join(" and ", parts)}.";
        if (kept > 0)
            text += string.Create(CultureInfo.InvariantCulture,
                $" {kept:N0} cell{(kept == 1 ? " was" : "s were")} left alone because someone changed them since.");
        foreach (var reason in water.Where(s => !s.Complete && !string.IsNullOrWhiteSpace(s.Reason))
                     .Select(s => WaterOps.WaterWords.Sentence(s.Reason)).Distinct())
            text += " " + reason;
        foreach (var reason in done.Where(s => !s.Complete && !s.HasWater && !string.IsNullOrWhiteSpace(s.Reason))
                     .SelectMany(s => s.Reason.Split("; ")).Select(Chests.ChestWords.Sentence).OfType<string>().Distinct())
            text += " " + reason;
        if (done.Count < count) text += $" Stopped after {done.Count} of {count}.";
        var data = new ShaperArgs().Set("steps", done.Count).Set("cells", restored).Set("kept", kept);
        return OperationOutcome.Done(text, restored, done[^1].JournalId, data);
    }
}

/// <summary><c>undo [count]</c>.</summary>
public sealed class UndoOperation : HistoryStepOperation
{
    /// <inheritdoc/>
    public override string Id => "undo";

    /// <inheritdoc/>
    public override string DisplayName => "Undo";

    /// <inheritdoc/>
    public override string Usage => "undo [steps|to=<change>]";

    /// <inheritdoc/>
    protected override bool Forward => false;
}

/// <summary><c>redo [count]</c>.</summary>
public sealed class RedoOperation : HistoryStepOperation
{
    /// <inheritdoc/>
    public override string Id => "redo";

    /// <inheritdoc/>
    public override string DisplayName => "Redo";

    /// <inheritdoc/>
    public override string Usage => "redo [steps|to=<change>]";

    /// <inheritdoc/>
    protected override bool Forward => true;
}

/// <summary><c>history</c>: the player's undo and redo lists, for the History tab (<c>undo.N</c>, <c>redo.N</c>,
/// <c>undo.0.label</c>...).</summary>
public sealed class HistoryOperation : ShaperOperation
{
    /// <inheritdoc/>
    public override string Id => "history";

    /// <inheritdoc/>
    public override string DisplayName => "History";

    /// <inheritdoc/>
    public override ShaperTabs Tab => ShaperTabs.History;

    /// <inheritdoc/>
    public override OperationTraits Traits => OperationTraits.Read;

    /// <inheritdoc/>
    public override string Usage => "history [offset=<n>] [limit=<n>]";

    /// <summary>Rows per page (undo rows first, then redo rows): 8 header fields + 4 per row stays inside
    /// <see cref="ShaperProtocol.MaxArgs"/>.</summary>
    public const int PageRows = 12;

    /// <inheritdoc/>
    public override Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        if (!ctx.World.Available) return No(RefusalCode.Unavailable, ctx.World.WhyUnavailable);
        var undo = ctx.World.History(ctx.State.HistoryOwner);
        var redo = ctx.World.RedoHistory(ctx.State.HistoryOwner);
        int total = undo.Count + redo.Count;
        var (offset, limit) = ResultPages.Read(ctx.Args, PageRows, total);
        int undoFrom = Math.Min(offset, undo.Count), undoShown = Math.Clamp(undo.Count - undoFrom, 0, limit);
        int redoFrom = Math.Max(0, offset - undo.Count), redoShown = Math.Clamp(redo.Count - redoFrom, 0, limit - undoShown);
        var data = new ShaperArgs().Set("undo.total", undo.Count).Set("redo.total", redo.Count);
        var labels = ctx.Services?.HistoryLabels;
        Fill(data, "undo", undo, undoFrom, undoShown, labels);
        Fill(data, "redo", redo, redoFrom, redoShown, labels);
        ResultPages.Mark(data, offset, undoShown + redoShown, total);
        string text = undo.Count == 0 ? "You have no changes to undo." : $"You can undo {undo.Count} change{(undo.Count == 1 ? "" : "s")}.";
        if (redo.Count > 0) text += $" {redo.Count} can be redone.";
        return Done(text + " The history is gone after a server restart.", data);
    }

    private static void Fill(ShaperArgs data, string list, IReadOnlyList<HistoryEntry> entries, int from, int n, HistoryLabels? labels)
    {
        data.Set(list, n);
        for (int i = 0; i < n; i++)
        {
            var e = entries[from + i];
            data.Set($"{list}.{i}.id", e.JournalId).Set($"{list}.{i}.label", labels?.For(e.JournalId, e.Label) ?? e.Label).Set($"{list}.{i}.cells", e.Cells)
                .Set($"{list}.{i}.at", e.At.ToUnixTimeSeconds());
        }
    }
}
