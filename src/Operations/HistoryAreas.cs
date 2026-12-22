using Kiln;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;

namespace KilnShaper.Operations;

/// <summary>Where each of a player's undo entries changed the world, so an undo or redo gets the same checks as the edit did
/// (bases, own bases only, protected objects): since then someone may have built there, or the player's rights may have
/// changed. Kiln's history entries don't say where they are. The pipeline notes every edit's area just before it runs
/// (<see cref="Open"/>); the entries that show up in the history afterwards are that edit's. Session only, as Kiln's history
/// is. Tick thread.</summary>
internal sealed class HistoryAreas
{
    /// <summary>One checked area of an entry: what the edit covered, what kind of edit it was, and whether an admin included
    /// protected objects.</summary>
    internal sealed record Part(OperationFootprint Footprint, OperationTraits Traits, bool IncludedProtected);

    /// <summary>The most areas one entry keeps. A held brush stroke is one entry of many dabs: past this, the neighbours along
    /// the stroke that lie closest become one box.</summary>
    internal const int MostParts = 24;

    private const string StateKey = "history.areas";
    private const int MostEntries = 256;

    private readonly Dictionary<long, Part[]> byEntry = [];
    private readonly List<Part> open = []; // the edits since the last look at the history
    private long stroke;

    /// <summary>The player's.</summary>
    public static HistoryAreas Of(PlayerShaperState state)
    {
        if (state.Extra.TryGetValue(StateKey, out var held) && held is HistoryAreas areas) return areas;
        areas = new HistoryAreas();
        state.Extra[StateKey] = areas;
        return areas;
    }

    /// <summary>An edit is about to run. A held brush stroke's dabs add to one another; any other edit starts anew.</summary>
    public static void Open(PlayerShaperState state, IShaperWorld world, ShaperRequest request, OperationFootprint footprint,
        OperationTraits traits, bool includeProtected)
    {
        var areas = Of(state);
        long id = BrushStrokeHistory.StrokeOf(request);
        if (id == 0 || id != areas.stroke)
        {
            areas.Settle(state, world);
            areas.stroke = id;
        }
        if (footprint.Box is { IsEmpty: false }) areas.Add(new Part(footprint, traits, includeProtected));
    }

    /// <summary>Gives the areas noted since the last time to the entries that are new in the history.</summary>
    public void Settle(PlayerShaperState state, IShaperWorld world)
    {
        var history = world.History(state.HistoryOwner);
        Part[]? noted = null;
        foreach (var entry in history)
            if (!byEntry.ContainsKey(entry.JournalId)) byEntry[entry.JournalId] = noted ??= [.. open];
        open.Clear();
        stroke = 0;
        if (byEntry.Count <= MostEntries) return;
        var alive = history.Concat(world.RedoHistory(state.HistoryOwner)).Select(e => e.JournalId).ToHashSet();
        foreach (long gone in byEntry.Keys.Where(id => !alive.Contains(id)).ToArray()) byEntry.Remove(gone);
    }

    /// <summary>Why the player may not reverse the entry now, or null. An entry with no known area (another mod's edit in the
    /// player's name) is left to Kiln.</summary>
    public OperationOutcome? Refusal(OperationContext ctx, long journalId)
    {
        if (!byEntry.TryGetValue(journalId, out var parts)) return null;
        foreach (var part in parts)
        {
            if ((part.Traits & OperationTraits.Props) != 0 && !ctx.Grant.Props)
                return OperationOutcome.Refused(RefusalCode.NoProps, ShaperLocale.In(ctx.Language, "errors.no_props"));
            var flags = ctx.Request.Flags | (part.IncludedProtected ? RequestFlags.IncludeProtected : RequestFlags.None);
            if (ctx.AreaCheck?.Invoke(part.Footprint, part.Traits, flags) is { } refusal) return refusal;
        }
        return null;
    }

    private void Add(Part part)
    {
        var box = part.Footprint.Box!.Value;
        if (stroke != 0 && open.Count > 0 && open[^1] is var last && last.Traits == part.Traits &&
            last.IncludedProtected == part.IncludedProtected && BoxMath.Union(last.Footprint.Box!.Value, box) == last.Footprint.Box) return;
        open.Add(part);
        if (open.Count <= MostParts) return;
        int best = 0;
        long least = long.MaxValue;
        for (int i = 0; i + 1 < open.Count; i++)
        {
            CellBox a = open[i].Footprint.Box!.Value, b = open[i + 1].Footprint.Box!.Value;
            long wasted = SafeCells.Count(BoxMath.Union(a, b)) - SafeCells.Count(a) - SafeCells.Count(b);
            if (wasted < least) (best, least) = (i, wasted);
        }
        var (one, two) = (open[best], open[best + 1]);
        open[best] = new Part(new OperationFootprint(BoxMath.Union(one.Footprint.Box!.Value, two.Footprint.Box!.Value), 0),
            one.Traits | two.Traits, one.IncludedProtected && two.IncludedProtected);
        open.RemoveAt(best + 1);
    }
}
