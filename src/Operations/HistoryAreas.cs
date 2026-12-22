using Kiln;
using KilnShaper.Ops;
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
    internal sealed record Part(OperationFootprint Footprint, OperationTraits Traits, bool IncludedProtected)
    {
        public CellBox Box => Footprint.Box!.Value;

        /// <summary>What the edit did to the ground on top.</summary>
        public TopLayer Top { get; init; } = new(Footprint.Box!.Value);
    }

    /// <summary>The most areas one entry keeps. A held brush stroke is one entry of many dabs, each checked by its own area, so
    /// going round something never counts as going over it. Past this many, the neighbours along the stroke that lie closest
    /// become one box.</summary>
    internal const int MostParts = 1024;

    private const string StateKey = "history.areas";

    private readonly Dictionary<long, Part[]> byEntry = [];
    private readonly List<Part> open = []; // the edits since the last look at the history
    private long stroke;

    /// <summary>How many entries have an area noted.</summary>
    internal int Entries => byEntry.Count;

    /// <summary>How many areas <paramref name="journalId"/>'s entry has (0: none known).</summary>
    internal int Parts(long journalId) => byEntry.GetValueOrDefault(journalId)?.Length ?? 0;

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
        if (footprint.Box is { IsEmpty: false }) areas.Add(new Part(footprint with { Takes = null }, traits, includeProtected));
    }

    /// <summary>For an edit that only knows its area once it is planned (its footprint had no box): call it right before the
    /// edit writes.</summary>
    public static void Note(OperationContext ctx, CellBox box) =>
        Note(ctx, new OperationFootprint(box, 0), OperationTraits.Edits | OperationTraits.Destructive);

    /// <summary><see cref="Note(OperationContext, CellBox)"/> for an edit that knows its cells more closely, or of another
    /// kind.</summary>
    public static void Note(OperationContext ctx, OperationFootprint footprint, OperationTraits traits)
    {
        if (footprint.Box is { IsEmpty: false }) Of(ctx.State).Add(new Part(footprint with { Takes = null, StoodThen = ctx.StoodOnTop }, traits, ctx.Edit.IncludeProtected));
    }

    /// <summary>The edit is about to write: it tells these everything it writes. One that never asks may have changed anything on top of
    /// its area.</summary>
    public static TopLayer[] Writing(OperationContext ctx)
    {
        var areas = Of(ctx.State);
        // The other areas of a stroke are its earlier dabs'.
        var tops = (areas.stroke != 0 ? areas.open.TakeLast(1) : areas.open).Select(p => p.Top).ToArray();
        foreach (var top in tops) top.Begin();
        return tops;
    }

    /// <summary>Gives the areas noted since the last time to the entries that are new in the history, and forgets those of
    /// entries that are gone.</summary>
    public void Settle(PlayerShaperState state, IShaperWorld world)
    {
        var history = world.History(state.HistoryOwner);
        Part[]? noted = null;
        if (open.Count > 1) ForgetIdleDab(); // a lone one made no entry; if there is a new one all the same, its area is all anybody knows
        foreach (var entry in history)
            if (!byEntry.ContainsKey(entry.JournalId)) byEntry[entry.JournalId] = noted ??= [.. open];
        open.Clear();
        stroke = 0;
        if (byEntry.Count <= history.Count) return;
        var alive = history.Concat(world.RedoHistory(state.HistoryOwner)).Select(e => e.JournalId).ToHashSet();
        foreach (long gone in byEntry.Keys.Where(id => !alive.Contains(id)).ToArray()) byEntry.Remove(gone);
    }

    /// <summary>Why the player may not reverse the entry now, or null. An entry with no known area (another mod's edit in the
    /// player's name) is left to Kiln. A stroke of many dabs is asked about as a whole first, then half by half down to the
    /// dabs that are really in the way, so the usual one costs a single check. The zones are asked about each object at its own
    /// place, because Kiln's undo asks none of them. <paramref name="pacer"/> spreads a long search over ticks.</summary>
    public async ValueTask<OperationOutcome?> Refusal(OperationContext ctx, long journalId, CellIo.Pacer pacer, bool redo)
    {
        if (!byEntry.TryGetValue(journalId, out var parts) || parts.Length == 0) return null;
        if (!ctx.Grant.Props && parts.Any(p => (p.Traits & OperationTraits.Props) != 0))
            return OperationOutcome.Refused(RefusalCode.NoProps, ShaperLocale.In(ctx.Language, "errors.no_props"));
        var left = new Stack<(int From, int To)>([(0, parts.Length)]);
        while (left.TryPop(out var range) && !ctx.Cancel.IsCancellationRequested)
        {
            await pacer.Step();
            var (from, to) = range;
            bool one = to - from == 1;
            var part = one ? parts[from] : Around(parts.AsSpan(from, to - from));
            var refusal = part is null ? null : Check(ctx, part, redo);
            if (part is not null && refusal is null) continue;
            if (one) return refusal;
            int middle = from + (to - from) / 2;
            left.Push((middle, to));
            left.Push((from, middle));
        }
        if (ctx.Services?.Guard is not { } guard) return null;
        foreach (var part in parts)
        {
            if (part.Footprint.Objects is not { } objects || ctx.Grant.Admin && (Flags(ctx, part) & RequestFlags.IncludeProtected) != 0) continue;
            foreach (var place in objects)
            {
                await pacer.Step();
                if (ctx.Cancel.IsCancellationRequested) return null;
                // An undo takes away only what the edit itself placed; a redo takes what the edit took.
                if (guard.ZoneDenyingObject(ctx.Caller.Player, place.At, redo && place.Taken, ctx.Language) is { } zone)
                    return RequestPipeline.InTheWay(ctx.Grant, ctx.Caller.FromCommand, ctx.Language, zone);
            }
        }
        return null;
    }

    private static RequestFlags Flags(OperationContext ctx, Part part) =>
        ctx.Request.Flags | (part.IncludedProtected ? RequestFlags.IncludeProtected : RequestFlags.None);

    private static OperationOutcome? Check(OperationContext ctx, Part part, bool redo) =>
        ctx.AreaCheck?.Invoke(part.Footprint with { Takes = part.Top.Quiet ? OnTop.Never : under => part.Top.Loses(under, redo) }, part.Traits, Flags(ctx, part));

    // One box around several dabs, checked as strictly as the strictest of them. Null: too far apart for one box.
    private static Part? Around(ReadOnlySpan<Part> parts)
    {
        var box = parts[0].Box;
        OperationTraits any = parts[0].Traits, all = any;
        bool included = parts[0].IncludedProtected, quiet = parts[0].Top.Quiet;
        foreach (var part in parts[1..])
        {
            if (Around(box, part.Box) is not { } both) return null;
            box = both;
            any |= part.Traits;
            all &= part.Traits;
            included &= part.IncludedProtected;
            quiet &= part.Top.Quiet;
        }
        // Brush makes the check lighter, everything else stricter.
        return new Part(new OperationFootprint(box, 0), any & (all | ~OperationTraits.Brush), included) { Top = TopLayer.Around(box, quiet) };
    }

    private static CellBox? Around(CellBox a, CellBox b)
    {
        try { return BoxMath.Union(a, b); }
        catch (OverflowException) { return null; }
    }

    // A stroke's last dab that never came to write (it was refused, or had nothing to change) left nothing an undo could take back. Every
    // dab tells when it writes; other edits don't all do that.
    private void ForgetIdleDab()
    {
        if (stroke != 0 && open.Count > 0 && !open[^1].Top.Begun) open.RemoveAt(open.Count - 1);
    }

    private void Add(Part part)
    {
        ForgetIdleDab();
        if (stroke != 0 && open.Count > 0 && Holds(open[^1], part)) return;
        open.Add(part);
        if (open.Count <= MostParts) return;
        int best = -1;
        (long Extra, long Size) least = default;
        for (int i = 0; i + 2 < open.Count; i++) // not the new one: it is about to tell what it writes
        {
            CellBox a = open[i].Box, b = open[i + 1].Box;
            if (Around(a, b) is not { } both) continue;
            // What the box around both holds beyond the two of them; of equals the smallest, so no box grows without need.
            long size = SafeCells.Count(both), extra = size - SafeCells.Count(a) - SafeCells.Count(b) + Shared(a, b);
            if (best < 0 || (extra, size).CompareTo(least) < 0) (best, least) = (i, (extra, size));
        }
        if (best < 0) return;
        open[best] = Around([open[best], open[best + 1]])!;
        open.RemoveAt(best + 1);
    }

    // A brush held still adds nothing: the last dab's area holds the new one's. A dab with a shape (a ball) doesn't fill its
    // box, so it only holds the same shape in the same place.
    private static bool Holds(Part last, Part part)
    {
        if (last.Traits != part.Traits || last.IncludedProtected != part.IncludedProtected) return false;
        if (last.Footprint.Scope is not { } shape) return Around(last.Box, part.Box) == last.Box;
        return part.Footprint.Scope is { Extra: null } other && shape.Extra is null && last.Box == part.Box && shape.Border == other.Border &&
            shape.Selection.Shape is SelectionShape.Ellipsoid or SelectionShape.Cylinder && shape.Selection.Shape == other.Selection.Shape &&
            shape.Selection.Bounds == other.Selection.Bounds;
    }

    // Cells two boxes have in common.
    private static long Shared(CellBox a, CellBox b)
    {
        static long Along(int a, int sizeA, int b, int sizeB) => Math.Max(0, Math.Min((long)a + sizeA, (long)b + sizeB) - Math.Max(a, b));
        long x = Along(a.X, a.SizeX, b.X, b.SizeX), y = Along(a.Y, a.SizeY, b.Y, b.SizeY), z = Along(a.Z, a.SizeZ, b.Z, b.SizeZ);
        return SafeCells.Count(new CellBox(0, 0, 0, (int)x, (int)y, (int)z));
    }
}
