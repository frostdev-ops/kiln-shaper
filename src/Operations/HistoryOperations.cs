using System.Globalization;
using Kiln;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper.Operations;

/// <summary>Undo or redo the player's own newest changes (K2: Kiln.Build's per-owner history). A cell someone changed
/// since stays as it is. <c>count</c> (or the first word) steps, or <c>to=&lt;journal id&gt;</c>: undo that change and
/// every newer one, or redo up to and including it (the History tab's "Jump to"). Each step first gets the checks an edit of
/// its area gets now (<see cref="HistoryAreas"/>); a refused step stays in the history and ends the request there. A preview
/// only reads the history and answers how many changes and about how many cells would go back; it changes nothing.</summary>
public abstract class HistoryStepOperation : ShaperOperation
{
    /// <summary>The most steps <c>count</c> takes. <c>to=</c> goes as far back as the server keeps the player's history.</summary>
    public const int MaxSteps = 64;

    /// <summary>How many changes a preview of <c>to=</c> showed: in its answer, and with the undo or redo made after it.</summary>
    public const string ShownSteps = "steps";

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

    private string Nothing(string language) =>
        Forward ? ShaperLocale.In(language, "ops.history_step.nothing_to_redo") : ShaperLocale.In(language, "ops.history_step.nothing_to_undo");

    /// <inheritdoc/>
    public override async Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        string language = ctx.Language;
        if (!ctx.World.Available) return OperationOutcome.Refused(RefusalCode.Unavailable, ctx.World.WhyUnavailableIn(language));
        if (MaterialCostGate.IsActive(ctx))
            return OperationOutcome.Refused(RefusalCode.InsufficientMaterials, ShaperLocale.In(language, "ops.history_step.survival_disabled"));
        string owner = ctx.State.HistoryOwner;
        var list = Forward ? ctx.World.RedoHistory(owner) : ctx.World.History(owner);
        int count;
        if (ctx.Args.Get("to") is { } to)
        {
            if (!long.TryParse(to, System.Globalization.NumberStyles.Integer, CultureInfo.InvariantCulture, out long target))
                return OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(language, "ops.history_step.pick"));
            int index = -1;
            for (int i = 0; i < list.Count; i++)
                if (list[i].JournalId == target) { index = i; break; }
            if (index < 0)
                return OperationOutcome.Refused(RefusalCode.BadArguments,
                    Forward ? ShaperLocale.In(language, "ops.history_step.redo_gone") : ShaperLocale.In(language, "ops.history_step.undo_gone"));
            count = index + 1;
            // the panel says how many changes its preview showed: one made since would go too, unseen
            if (!ctx.PreviewOnly && ctx.Args.Has(ShownSteps) && ctx.Args.GetInt(ShownSteps) != count)
                return OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(language, "ops.history_step.list_changed"));
        }
        else if (!OperationArgs.Count(ctx.Args, "count", 0, 1, 1, MaxSteps, out count))
            return OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(language, "ops.history_step.bad_steps", MaxSteps));
        if (list.Count == 0)
            return OperationOutcome.Refused(RefusalCode.Nothing, Nothing(language));

        var areas = HistoryAreas.Of(ctx.State);
        areas.Settle(ctx.State, ctx.World);
        if (ctx.PreviewOnly)
        {
            var steps = new List<HistoryEntry>();
            string? stopsAt = null;
            var pacer = new CellIo.Pacer(ctx, int.MaxValue);
            foreach (var entry in list.Take(count))
            {
                await pacer.Step();
                if (await MayNot(ctx, areas, entry, pacer) is { } no)
                {
                    if (steps.Count == 0) return no;
                    // the changes before it can be undone, and only then is it the next one: what to do about it is said then
                    stopsAt = no.Data?.Get(ShaperProtocol.AnywayWhyKey) is { } only ? only + " " + ShaperLocale.In(language, "ops.history_step.stays") : no.Text;
                    break;
                }
                steps.Add(entry);
            }
            long cells = steps.Sum(e => e.Cells);
            string what = steps.Count == 1 ? HistoryName(ctx, steps[0].JournalId, steps[0].Label) : ShaperLocale.In(language, "ops.history_step.changes", steps.Count);
            var preview = new ShaperArgs().Set(ShownSteps, steps.Count).Set("cells", cells).Set("to", steps[^1].JournalId);
            string would = Forward
                ? cells == 1 ? ShaperLocale.In(language, "ops.history_step.redo_preview_one", what, cells) : ShaperLocale.In(language, "ops.history_step.redo_preview_other", what, cells)
                : cells == 1 ? ShaperLocale.In(language, "ops.history_step.undo_preview_one", what, cells) : ShaperLocale.In(language, "ops.history_step.undo_preview_other", what, cells);
            return OperationOutcome.Done(stopsAt is null ? would : would + " " + stopsAt, 0, 0, preview);
        }

        // The pipeline holds this player's edit slot for the entire queued/paced reversal. Kiln does a small step right inside
        // the call, so many of them are spread over ticks here.
        var note = Props.PropHistory.Listen();
        var done = new List<HistoryStep>();
        OperationOutcome? stopped = null;
        var turns = new CellIo.Pacer(ctx, int.MaxValue, throwOnCancel: false);
        for (int i = 0; i < count && (i == 0 || !ctx.Cancel.IsCancellationRequested); i++)
        {
            await turns.Step();
            var next = (Forward ? ctx.World.RedoHistory(owner) : ctx.World.History(owner)).FirstOrDefault();
            if (next is null) break;
            var no = await MayNot(ctx, areas, next, turns);
            if (ctx.Cancel.IsCancellationRequested) // while it waited: nothing of this step is done
            {
                if (done.Count == 0) stopped = OperationOutcome.Refused(RefusalCode.Failed, ShaperLocale.In(language, "errors.canceled_nothing_changed"));
                break;
            }
            if (no is not null) { stopped = no; break; }
            HistoryStep? step;
            try { step = Forward ? await ctx.World.Redo(owner) : await ctx.World.Undo(owner); }
            catch (Exception e) when (e is BuildException or KilnUnavailableException or TimeoutException or OutOfMemoryException || done.Count > 0)
            {
                // Kiln stops when part of the area isn't loaded, or when memory runs out. What it put back so far stays, and the change
                // stays in the history: the next undo does the rest, and takes no memory for what is back already.
                ctx.Services?.Log($"Kiln Shaper: {Id} of change {next.JournalId} ({next.Label}) for {ctx.Caller.Name} stopped: {e.Message}");
                stopped = OperationOutcome.Refused(RefusalCode.WorldRefused, Unfinished(language, e));
                break;
            }
            if (step is null) break;
            done.Add(step);
            if (!step.Complete && step.CellsRestored == 0) break;
        }
        if (done.Count == 0)
            return stopped ?? OperationOutcome.Refused(RefusalCode.Nothing, Nothing(language));
        long restored = done.Sum(s => s.CellsRestored), kept = done.Sum(s => s.CellsKept);
        string said = done.Count == 1 ? HistoryName(ctx, done[0].JournalId, done[0].Label) : ShaperLocale.In(language, "ops.history_step.changes", done.Count);
        var water = done.Where(s => s.HasWater).ToList();
        var parts = new List<string>();
        if (restored > 0 || water.Count == 0)
            parts.Add(Forward
                ? restored == 1 ? ShaperLocale.In(language, "ops.history_step.cells_again_one", restored) : ShaperLocale.In(language, "ops.history_step.cells_again_other", restored)
                : restored == 1 ? ShaperLocale.In(language, "ops.history_step.cells_back_one", restored) : ShaperLocale.In(language, "ops.history_step.cells_back_other", restored));
        // s4-water: Kiln.Water's K2 undo is best effort; it says how much water went back and, when some had moved on, why.
        if (water.Count > 0)
        {
            string volume = WaterOps.WaterWords.Volume(language, water.Sum(s => s.WaterRestored));
            parts.Add(Forward ? ShaperLocale.In(language, "ops.history_step.water_again", volume) : ShaperLocale.In(language, "ops.history_step.water_back", volume));
        }
        // s6-adopt: steps that hold no cells (a loot chest's settings, props) say what they undid, not "0 cells".
        bool cellFree = restored == 0 && kept == 0 && water.Count == 0 && list.Take(done.Count).All(e => e.Cells == 0);
        string joined = parts.Count == 1 ? parts[0] : ShaperLocale.In(language, "ops.history_step.and", parts[0], parts[1]);
        string text = cellFree
            ? Forward ? ShaperLocale.In(language, "ops.history_step.redid", said) : ShaperLocale.In(language, "ops.history_step.undid", said)
            : Forward ? ShaperLocale.In(language, "ops.history_step.redid_parts", said, joined) : ShaperLocale.In(language, "ops.history_step.undid_parts", said, joined);
        int whole = text.Length;
        if (kept > 0)
            text += " " + (kept == 1 ? ShaperLocale.In(language, "ops.history_step.kept_one", kept) : ShaperLocale.In(language, "ops.history_step.kept_other", kept));
        foreach (var reason in water.Where(s => !s.Complete && !string.IsNullOrWhiteSpace(s.Reason))
                     .Select(s => WaterOps.WaterWords.Sentence(language, s.Reason)).Distinct())
            text += " " + reason;
        foreach (var reason in done.Where(s => !s.Complete && !s.HasWater && !string.IsNullOrWhiteSpace(s.Reason))
                     .SelectMany(s => s.Reason.Split("; ")).Select(r => Chests.ChestWords.SentenceIn(language, r) ?? UndoObjectWords.SentenceIn(language, r)).OfType<string>().Distinct())
            text += " " + reason;
        // Never looks whole when it wasn't: Kiln gives no reason for cells whose write back was refused or did not read back.
        if (text.Length == whole && done.Any(s => !s.Complete))
            text += " " + (Forward ? ShaperLocale.In(language, "ops.history_step.part_not_redone") : ShaperLocale.In(language, "ops.history_step.part_not_undone"));
        text += note.Text(language); // an object that came back without its item
        if (stopped is not null) text += " " + stopped.Text;
        if (done.Count < count) text += " " + ShaperLocale.In(language, "ops.history_step.stopped_after", done.Count, count);
        var data = new ShaperArgs().Set("steps", done.Count).Set("cells", restored).Set("kept", kept);
        foreach (var (key, value) in stopped?.Data?.Items ?? []) data.Set(key, value); // the next step is the one that was stopped
        return OperationOutcome.Done(text, restored, done[^1].JournalId, data);
    }

    /// <summary>Why the player may not reverse <paramref name="entry"/> now, or null. Every check a step gets belongs here: the
    /// preview asks it for each entry it counts, and the undo or redo right before it reverses one. A refused entry stays in
    /// the history, and the request ends there.</summary>
    private async ValueTask<OperationOutcome?> MayNot(OperationContext ctx, HistoryAreas areas, HistoryEntry entry, CellIo.Pacer pacer)
    {
        // A paste or cut can hold objects too; the object tools' own steps are checked with their traits.
        if (entry.Objects > 0 && !ctx.Grant.Props)
            return Stays(ctx, OperationOutcome.Refused(RefusalCode.NoProps, ShaperLocale.In(ctx.Language, "errors.no_props")));
        return await areas.Refusal(ctx, entry.JournalId, pacer, Forward) is { } no ? Stays(ctx, no, entry.JournalId) : null;
    }

    // A step the checks refused, in their words. They tell an admin about the switch on a tool's card, which an undo has not: the
    // answer to the panel names what is protected, and says which change it was, for the button on the History card. What to type
    // stands in the text for a client from before that button.
    private OperationOutcome Stays(OperationContext ctx, OperationOutcome refusal, long journal = 0)
    {
        string stays = ShaperLocale.In(ctx.Language, "ops.history_step.stays");
        if (refusal.Code != RefusalCode.Protected || !ctx.Grant.Admin || ctx.Caller.FromCommand || journal == 0)
            return refusal with { Text = refusal.Text + " " + stays };
        string why = AnywayWords.Named(refusal.Text, ctx.Language) is { } what ? ShaperLocale.In(ctx.Language, "ops.history_step.protected", what) : refusal.Text;
        string typed = ShaperLocale.In(ctx.Language, "ops.history_step.protected_typed", Id);
        return refusal with
        {
            Text = why + " " + typed + " " + stays,
            Data = new ShaperArgs().Set(ShaperProtocol.AnywayKey, journal).Set(ShaperProtocol.AnywayWhyKey, why).Set(ShaperProtocol.AnywayTypedKey, typed),
        };
    }

    // Kiln.Build names tiles and water that "did not load", "unloaded" or aren't "loaded"; its load waits also time out.
    private string Unfinished(string language, Exception e) =>
        e is OutOfMemoryException ? Forward ? ShaperLocale.In(language, "ops.history_step.redo_no_memory") : ShaperLocale.In(language, "ops.history_step.undo_no_memory")
        : e is TimeoutException || e is BuildException && e.Message.Contains("load", StringComparison.Ordinal)
            ? Forward ? ShaperLocale.In(language, "ops.history_step.redo_unloaded") : ShaperLocale.In(language, "ops.history_step.undo_unloaded")
            : Forward ? ShaperLocale.In(language, "ops.history_step.redo_unfinished") : ShaperLocale.In(language, "ops.history_step.undo_unfinished");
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
        if (!ctx.World.Available) return No(RefusalCode.Unavailable, ctx.World.WhyUnavailableIn(ctx.Language));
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
        string text = undo.Count == 0 ? ShaperLocale.In(ctx.Language, "ops.history.none")
            : undo.Count == 1 ? ShaperLocale.In(ctx.Language, "ops.history.can_undo_one", undo.Count) : ShaperLocale.In(ctx.Language, "ops.history.can_undo_other", undo.Count);
        if (redo.Count > 0) text += " " + ShaperLocale.In(ctx.Language, "ops.history.can_redo", redo.Count);
        return Done(text + " " + ShaperLocale.In(ctx.Language, "ops.history.gone_after_restart"), data);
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
