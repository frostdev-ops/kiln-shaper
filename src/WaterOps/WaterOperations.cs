using System.Globalization;
using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Share;
using KilnShaper.Tools;
using Ids = KilnShaper.Panel.ShaperToolIds;
using Keys = KilnShaper.Panel.ShaperPreviewKeys;
using CoreCell = KilnShaper.Core.Cell;
using SinglePattern = KilnShaper.Core.Patterns.SinglePattern;

namespace KilnShaper.WaterOps;

/// <summary>The water operations' ids and permission nodes. <c>set water</c> and <c>fill water</c> are typed (and sent by
/// the panel) as <c>set</c> and <c>fill</c>; those hand the request over (<see cref="IShaperOperation.HandOff"/>) before any
/// check, so every check below is the water operation's own.</summary>
public static class WaterIds
{
    /// <summary><c>set water</c>.</summary>
    public const string Set = "water.set";

    /// <summary><c>fill water [radius] [depth]</c>.</summary>
    public const string Fill = "water.fill";

    /// <summary><c>drain [radius]</c>.</summary>
    public const string Drain = "drain";

    /// <summary>Whether this server can edit water (a read).</summary>
    public const string Status = "water.status";

    /// <summary>Add water: <c>//set water</c>, <c>//fill water</c>.</summary>
    public const string FillNode = "shaper.water.fill";

    /// <summary>The material actions that take the word <c>water</c> (they hand off to <see cref="Set"/> and
    /// <see cref="Fill"/>).</summary>
    public static IReadOnlyList<string> MaterialOps { get; } = ["set", "fill"];

    /// <summary>What help and the panel say to a player without the water nodes, in <paramref name="language"/>
    /// (<c>water.no_permission</c>).</summary>
    public static string NoPermissionIn(string? language) => ShaperLocale.In(language, "water.no_permission");

    /// <summary>Take water away: <c>//drain</c>.</summary>
    public const string DrainNode = "shaper.water.drain";

    /// <summary>Whether the request names water as its one material: <c>pattern=</c>, else <c>material=</c>, else the first
    /// word (as <see cref="KernelArgs.Pattern"/> reads them). A mix with water is not this; it stays a refused pattern.</summary>
    public static bool NamesWater(ShaperArgs args) =>
        (args.Get(Ids.Pattern) ?? args.Get(Ids.Material) ?? args.Positional(0)) is { } word && KernelArgs.IsWater(word);
}

/// <summary>What the water operations share: Kiln.Water through <see cref="ShaperServices.Water"/>, a box marker and a
/// token for the preview, <c>confirm</c> when this server keeps no undo history, one undo entry per edit labelled with
/// its columns, progress and cancel between Kiln calls, and Kiln's reasons in plain words.
/// <list type="bullet">
/// <item>Bases: the pipeline checks the area first, with the cell beside it (<see cref="IWorldGuard.WaterSides"/>). Kiln checks
/// every column again as it writes, the pour's one-cell fringe included, and the same fringe before an undo: a player edits only
/// bases they may build in, admins any base.</item>
/// <item>Protected areas: the exact columns are checked against building and terraforming zones before the first one
/// changes, and Kiln checks them again (<c>RespectZones</c>), before 33.26 only at their corners, so a zone lower than a slab could
/// lie between them. It counts the pour's fringe too, so water keeps a cell away from a zone that blocks may touch
/// (<see cref="IWorldGuard.WaterSides"/>). An admin's "include protected" skips both.</item>
/// <item>Water is not a voxel and not destructive: altars and chests are never touched, so the protected-object check of
/// cell edits does not apply.</item>
/// </list></summary>
public abstract class WaterOperation(ShaperServices services) : ShaperOperation
{
    /// <summary>The server's services.</summary>
    protected ShaperServices Services { get; } = services;

    /// <summary>The player state key of the last water preview.</summary>
    public const string PreviewKey = "water.preview";

    /// <summary>How long a preview's token may be applied.</summary>
    public const long PreviewLifetimeMs = 10 * 60_000;

    // The most spans an undo entry keeps for its check (24 bytes each).
    private const int MostKept = 100_000;

    /// <summary>Progress every this many Kiln calls.</summary>
    public const int ProgressEvery = 8;

    /// <summary>The fewest and most columns a tick (the group setting <c>WaterColumnsPerStep</c>, held to this range).</summary>
    public const int MinColumnsPerStep = 1, MaxColumnsPerStep = 256;

    /// <summary>The player's group's water columns per server tick, held to 1 to 256 (a hand-edited file may say more).</summary>
    protected int ColumnsPerStep(OperationContext ctx) => Math.Clamp(Limits(ctx).WaterColumnsPerStep, MinColumnsPerStep, MaxColumnsPerStep);

    private readonly ConditionalWeakTable<OperationContext, Target> targets = new();

    /// <summary>What a request aims at, decided before the checks.</summary>
    /// <param name="Box">The area for the pipeline's base checks.</param>
    /// <param name="Cells">Cells for the group's size limit (0: checked on the plan).</param>
    /// <param name="Start">The cell it starts from (fill and a drain radius), frozen by a preview.</param>
    protected sealed record Target(CellBox Box, long Cells, CellPos? Start)
    {
        /// <summary>A fill's or a round drain's radius in cells (0: the selection).</summary>
        public int Radius { get; init; }

        /// <summary>A fill's depth in levels.</summary>
        public int Depth { get; init; }
    }

    /// <summary>The spans to work on and the empty cells they hold (-1: not counted).</summary>
    protected sealed record Work(IReadOnlyList<CellBox> Spans, long Cells);

    /// <inheritdoc/>
    public override ShaperTabs Tab => ShaperTabs.Shape;

    /// <inheritdoc/>
    public override bool SupportsPreview => true;

    /// <inheritdoc/>
    public override OperationTraits Traits => OperationTraits.Edits;

    /// <summary>True when it takes water away.</summary>
    protected abstract bool Drains { get; }

    /// <summary>The history label in <paramref name="language"/> (the player's): "Water: 412 columns".</summary>
    protected abstract string Label(string? language, int columns);

    /// <summary>The area, before the checks. <paramref name="frozen"/> is the start a preview pinned.</summary>
    protected abstract Target? Aim(OperationContext ctx, CellPos? frozen, out OperationOutcome? refusal);

    /// <summary>The spans, reading the world when it must; listed off the tick (a big round area has millions of cells to
    /// ask). Here: the selection's, or the round area's around <see cref="Target.Start"/>.</summary>
    protected virtual async Task<(Work? Work, OperationOutcome? Refusal)> Plan(OperationContext ctx, Target target)
    {
        var selection = ctx.Selection;
        // An area has at least as many columns as its cells make at its full height.
        if (target.Start is null && selection is { Bounds.SizeY: > 0 } && TooManyColumns(ctx, selection.CellCount / selection.Bounds.SizeY,
                listed: selection.Shape != Selections.SelectionShape.Cuboid) is { } tooBig) return (null, tooBig);
        IReadOnlyList<CellBox> spans = await ctx.OffTick("shaper.water.plan", cancel =>
            target is { Start: { } centre, Radius: > 0 } ? WaterSpans.Disc(centre, target.Radius)
            : selection is null ? [] : WaterSpans.OfSelection(selection, cancel));
        return (new Work(spans, -1), null);
    }

    /// <summary>far-shapes: the refusal when this many columns don't fit in memory, or null. An edit notes every column it did (20 bytes
    /// each), and a round area's are listed first (24). Where a drain's water starts is noted too, but only as its search gets there, so
    /// that isn't asked for: it runs out before anything is changed.</summary>
    private OperationOutcome? TooManyColumns(OperationContext ctx, long columns, bool listed) =>
        columns * (20 + (listed ? 24 : 0)) is var bytes && BlueprintMemory.HasRoom(bytes) ? null
            : OperationOutcome.Refused(RefusalCode.TooLarge, KernelOperation.TooBigInOnePiece(OperationText.Name(this, ctx.Language), ctx.Language))
                with { ForMemory = BlueprintMemory.CouldFit(bytes) };

    /// <inheritdoc/>
    public sealed override OperationFootprint Footprint(OperationContext ctx, out OperationOutcome? refusal)
    {
        targets.Remove(ctx);
        if (!Services.Water.Available)
        {
            refusal = OperationOutcome.Refused(RefusalCode.Unavailable, ShaperKilnVersion.WaterNeedsIn(ctx.Language));
            return OperationFootprint.None;
        }
        CellPos? frozen = null;
        if (!ctx.PreviewOnly && ctx.Args.Get(Keys.Token) is { } token)
        {
            if (ctx.State.Extra.GetValueOrDefault(PreviewKey) is not WaterPreview saved || saved.Token != token || saved.Operation != Id ||
                saved.Fingerprint != Fingerprint(ctx) || saved.Expires < Environment.TickCount64)
            {
                refusal = OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "water.preview_out_of_date"));
                return OperationFootprint.None;
            }
            frozen = saved.Start;
        }
        if (Aim(ctx, frozen, out refusal) is not { } target) return OperationFootprint.None;
        if (WaterSpans.WiderThanTheWorld(target.Box))
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "water.past_edge"));
            return OperationFootprint.None;
        }
        targets.AddOrUpdate(ctx, target);
        return new OperationFootprint(target.Box, target.Cells);
    }

    /// <inheritdoc/>
    public sealed override async Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        if (!targets.TryGetValue(ctx, out var target)) return OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "water.choose_area"));
        targets.Remove(ctx);
        var (work, refusal) = await Plan(ctx, target);
        if (work is null) return refusal!;
        var spans = work.Spans;
        var (columns, bounds, scope) = await WaterSpans.Over(ctx, spans, () => (WaterSpans.Columns(spans), WaterSpans.Bounds(spans), WaterSpans.ScopeOf(spans)));
        if (columns == 0)
            return OperationOutcome.Refused(RefusalCode.Nothing, Drains ? ShaperLocale.In(ctx.Language, "water.nothing_to_drain") : ShaperLocale.In(ctx.Language, "water.no_open_space"));
        if (TooManyColumns(ctx, columns, listed: false) is { } tooBig) return tooBig;
        var area = new OperationFootprint(bounds, columns) { Scope = scope };
        if (ctx.AreaCheck?.Invoke(area, OperationTraits.Edits | OperationTraits.Water, ctx.Request.Flags) is { } inTheWay) return inTheWay;
        // Kiln.Water has no caps of its own: the player's tier limits how much one water edit may change (0: no limit).
        int limit = Limits(ctx).WaterColumnsPerEdit;
        if (limit > 0 && columns > limit)
            return OperationOutcome.Refused(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "water.too_many_columns", columns, limit));
        bool undoOff = ctx.Grant.HistoryEntries <= 0, noUndo = !KernelOperation.UndoWorks(ctx);
        string would = Would(ctx.Language, columns, work.Cells);
        if (ctx.PreviewOnly)
        {
            string token = Guid.NewGuid().ToString("N");
            ctx.State.Extra[PreviewKey] = new WaterPreview(token, Id, Fingerprint(ctx), target.Start, Environment.TickCount64 + PreviewLifetimeMs);
            var data = PreviewMarkers.Box(bounds, ctx.World, OperationText.Name(this, ctx.Language)).Set(Keys.Token, token).Set("columns", columns);
            if (work.Cells >= 0) data.Set("cells", work.Cells);
            return OperationOutcome.Done(would + " " + (noUndo ? ShaperLocale.In(ctx.Language, "water.preview_cant_undo")
                : ShaperLocale.In(ctx.Language, "water.preview_nothing_yet")), data: data);
        }
        if (undoOff && ctx.Caller.FromCommand && !Confirmed(ctx))
            return OperationOutcome.Done(ShaperLocale.In(ctx.Language, "water.confirm_undo_off", would, ConfirmationLine(ctx)));
        if (ctx.Args.Has(Keys.Token)) ctx.State.Extra.Remove(PreviewKey);
        // The undo's check keeps the columns as long as the entry lives: of a huge area only its box, which is the stricter check.
        HistoryAreas.Note(ctx, spans.Count > MostKept ? area with { Scope = null } : area, OperationTraits.Edits | OperationTraits.Water);
        return await Apply(ctx, spans, columns, noUndo);
    }

    private async Task<OperationOutcome> Apply(OperationContext ctx, IReadOnlyList<CellBox> spans, int columns, bool noUndo)
    {
        string label = Label(ctx.Language, columns);
        bool admin = ctx.Grant.Admin;
        var player = ctx.Caller.Player;
        var guard = Services.Guard;
        Func<CellBox, bool>? mayEdit = admin ? null : area => TouchedBase.MayBuildIn(guard, player, area);
        int perStep = ColumnsPerStep(ctx);
        bool zones = !(admin && ctx.Edit.IncludeProtected);
        // drain-order: a drain empties the area slab by slab from the top down (DrainPlan says why and at what pace); it
        // first finds where the water starts in each column so the slabs of air above it are skipped.
        DrainPlan? drain = null;
        (IReadOnlyList<CellBox> Columns, long All) sample = default; // where it looks for water that flowed back
        if (Drains)
        {
            drain = await WaterSpans.Over(ctx, spans, () => DrainPlan.Of(spans, ctx.World.CellSize, zones, perStep));
            if (drain.Slabs.Count > 1) ctx.Progress(ShaperJobState.Running, 0, columns, label);
            if (!await drain.Scan(Services.Water.HasWater, ctx.NextTick, ctx.Cancel))
            {
                ctx.Progress(ShaperJobState.Done, 0, columns, label);
                return OperationOutcome.Refused(RefusalCode.Failed, ShaperLocale.In(ctx.Language, "errors.canceled_nothing_changed"));
            }
            if (!drain.AnyWater) return OperationOutcome.Refused(RefusalCode.Nothing, ShaperLocale.In(ctx.Language, "water.no_water_drained"));
            sample = await WaterSpans.Over(ctx, spans, drain.Spread);
        }
        var pour = Drains ? null : await WaterSpans.Over(ctx, spans, () => DrainPlan.Of(spans, ctx.World.CellSize, zones, perStep, bottomUp: true));
        var settings = new WaterEditSettings(ctx.Edit.Actor, label, ctx.Edit.Temporary, admin || ctx.Grant.Bases,
            zones, mayEdit) { ColumnsPerStep = (drain ?? pour!).Pace };
        IShaperWaterEdit edit;
        try { edit = Services.Water.Begin(settings); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Services.Log($"Kiln Shaper {Id}: the water edit couldn't start: {e.Message}");
            return OperationOutcome.Refused(RefusalCode.Unavailable, Services.Water.Available
                ? ShaperLocale.In(ctx.Language, "water.unavailable_now") : ShaperKilnVersion.WaterNeedsIn(ctx.Language));
        }
        Pass pass;
        double? left = null;
        long journal;
        using (edit)
        {
            if (drain is null) pass = await Pour(ctx, edit, pour!, columns, label);
            else (pass, left) = await DrainAll(ctx, edit, drain, sample, columns, label);
            journal = edit.Commit();
        }
        var (added, removed, done, why, canceled) = pass;
        // Kiln named the entry for the planned columns when it began; name it for the columns done.
        if (done != columns) Services.HistoryLabels.Rename(journal, Label(ctx.Language, done));
        ctx.Progress(ShaperJobState.Done, done, columns, label);
        double volume = Drains ? removed : added;
        long cells = (long)Math.Ceiling(volume);
        string lang = ctx.Language;
        string back = noUndo ? ShaperLocale.In(lang, "water.back.undo_off") : Drains ? ShaperLocale.In(lang, "water.back.drain")
            : ShaperLocale.In(lang, "water.back.pour");
        string what = Drains ? ShaperLocale.In(lang, "water.what.drained", WaterWords.Volume(lang, volume), WaterWords.Columns(lang, done))
            : ShaperLocale.In(lang, "water.what.poured", WaterWords.Volume(lang, volume), WaterWords.Columns(lang, done));
        if (canceled)
            return OperationOutcome.Refused(RefusalCode.Failed, volume > 0 ? ShaperLocale.In(lang, "water.canceled_after", done, columns, what, back)
                : ShaperLocale.In(lang, "errors.canceled_nothing_changed"));
        if (why.Length > 0)
        {
            Services.Log($"Kiln Shaper {Id} for {ctx.Caller.Name}: Kiln.Water stopped: {why}");
            string plain = WaterWords.Plain(lang, why);
            return OperationOutcome.Refused(RefusalCode.WorldRefused, volume > 0 ? ShaperLocale.In(lang, "water.refused_before", plain, what, back)
                : ShaperLocale.In(lang, "water.refused_nothing", plain));
        }
        if (volume <= 0)
            return OperationOutcome.Refused(RefusalCode.Nothing, Drains ? ShaperLocale.In(lang, "water.no_water_drained")
                : ShaperLocale.In(lang, "water.no_room"));
        var data = new ShaperArgs().Set("columns", done).Set("water", Math.Round(volume, 2));
        string text = Drains
            ? ShaperLocale.In(lang, "water.drained", WaterWords.Volume(lang, volume), WaterWords.Columns(lang, done), back)
            : ShaperLocale.In(lang, "water.poured", WaterWords.Volume(lang, volume), WaterWords.Columns(lang, done), back);
        // A wide lake flows back behind the drain: about two fifths of one 200 m wide were still there (lab, 12-22).
        if (left is { } still && still >= Math.Max(8, volume / 10))
            text += " " + ShaperLocale.In(lang, "water.still_there", WaterWords.Volume(lang, still));
        if (ctx.Edit.Temporary)
            text += " " + ShaperLocale.In(lang, "water.temporary");
        return OperationOutcome.Done(text, cells, journal, data);
    }

    /// <summary>What a run of water calls did.</summary>
    internal readonly record struct Pass(double Added, double Removed, int Done, string Why, bool Canceled)
    {
        /// <summary>A pour into cells just cut: some of them hold water, poured or flowed in from beside.</summary>
        public bool Wet { get; init; }
    }

    /// <summary>Pours across each horizontal slab, lowest first, using the drain's cost-matched tick budget. Spans may
    /// have gaps (replace water); cutting them never includes those gaps. Counts are distinct columns, not slab visits.
    /// <para><paramref name="justCut"/> (the water to read back): every cell of the plan was solid a moment ago. The game's
    /// water goes on taking such a cell for solid for a few ticks (lab, 12-22: 4 to 6) and answers a pour with nothing, or
    /// takes a part. A column that isn't full right after its pour is poured again in the ticks that follow; one that was
    /// full isn't, wherever its water runs then. Once as much is in as was cut, nothing more is poured.</para></summary>
    internal static async Task<Pass> Pour(OperationContext ctx, IShaperWaterEdit edit, DrainPlan plan, int columns, string label, IShaperWater? justCut = null)
    {
        double added = 0, removed = 0;
        int calls = 0, patience = SettleTicks;
        long work = await WaterSpans.Over(ctx, plan.Spans, () => plan.Work()), worked = 0;
        var touched = new HashSet<(int X, int Z)>(columns); // its memory now: if it runs out, nothing is changed yet
        var dry = new List<(CellBox Box, double Missing)>(); // just cut, and the game didn't take all of its water: this slab's
        long cut = 0; // the cells of the columns poured so far
        bool wet = false;
        int slab = 0;
        foreach (var (box, tickAfter) in plan.Steps())
        {
            bool above = false;
            while (slab < plan.Slabs.Count - 1 && box.Y >= plan.Slabs[slab].Hi) { slab++; above = true; }
            if (above && dry.Count > 0)
            {
                // Before the slab above: its water would run down into them.
                if (await Again() is { } refused) return refused;
                dry.Clear();
                await ctx.NextTick(); // this tick's work may be done
            }
            if (ctx.Cancel.IsCancellationRequested) return new(added, removed, touched.Count, "", true);
            if (calls++ % ProgressEvery == 0)
                ctx.Progress(ShaperJobState.Running, work == 0 ? 0 : (long)(columns * (double)worked / work), columns, label);
            int n = box.SizeX * box.SizeZ;
            // A short, loaded slab is cheap to read. Unknown/unloaded: let Kiln load and check it as usual.
            bool solid = Solid(ctx, box);
            var r = solid ? new WaterCall(true, "", 0, 0, n, 0) : await edit.Fill(box);
            added += r.Added;
            removed += r.Removed;
            Touch(touched, box, r.Ok ? n : Math.Clamp(r.Columns, 0, n));
            if (!r.Ok) return new(added, removed, touched.Count, string.IsNullOrWhiteSpace(r.Reason) ? "the game refused" : r.Reason, false);
            if (justCut is not null && !solid)
            {
                cut += box.Count;
                double missing = NotTaken(box, box.Count - r.Added);
                if (missing >= Short && patience > 0) dry.Add((box, missing));
            }
            worked += n;
            if (tickAfter) await ctx.NextTick();
        }
        if (await Again() is { } last) return last;
        return new(added, removed, columns, "", ctx.Cancel.IsCancellationRequested) { Wet = wet };

        // Pours the dry columns again, all of them in turn at the plan's pace, until each has its water, or until no column
        // got anywhere for SettleTicks ticks. Not null: the game refused.
        async Task<Pass?> Again()
        {
            double got = 0;
            while (dry.Count > 0)
            {
                int kept = 0, used = plan.Pace; // a round starts on a tick of its own
                for (int i = 0; i < dry.Count; i++)
                {
                    if (used++ >= plan.Pace)
                    {
                        if (patience-- <= 0) return null;
                        used = 1;
                        await ctx.NextTick();
                    }
                    if (ctx.Cancel.IsCancellationRequested || added >= cut) return null;
                    var (box, missing) = dry[i];
                    if (!Solid(ctx, box)) // else somebody built there
                    {
                        var r = await edit.Fill(box); // only what it lacks by now: water from beside may have flowed in
                        added += r.Added;
                        removed += r.Removed;
                        if (!r.Ok) return new(added, removed, touched.Count, string.IsNullOrWhiteSpace(r.Reason) ? "the game refused" : r.Reason, false);
                        got += r.Added;
                        missing = NotTaken(box, missing - r.Added);
                        if (missing >= Short)
                        {
                            dry[kept++] = (box, missing);
                            if (got < Short) continue;
                        }
                    }
                    (patience, got) = (SettleTicks, 0);
                }
                dry.RemoveRange(kept, dry.Count - kept);
            }
            return null;
        }

        // How much of its water the game didn't take for a column it just poured; less when the column stands fuller.
        double NotTaken(CellBox box, double missing)
        {
            if (missing < Short) return 0;
            double there = justCut!.WaterIn(box) ?? 0;
            wet |= there > 0;
            return Math.Min(missing, box.Count - there);
        }
    }

    /// <summary>How long a pour waits after its own cut: the game's water takes the cells for solid for 4 to 6 ticks more, and
    /// puts water meant for a solid cell on top of it when there is air, where it runs off.</summary>
    internal const int LookTicks = 8;

    /// <summary>How many ticks in a row a pour into cells just cut goes on trying without getting any water in.</summary>
    internal const int SettleTicks = 32;

    /// <summary>Cells of water a column may be short of before it is poured again (the game counts in 1/256 of a cell).</summary>
    private const double Short = 0.5;

    private static bool Solid(OperationContext ctx, CellBox box)
    {
        try { return ctx.World.Read(box).All(v => !v.IsAir || v.IsBuilding); }
        catch (Exception e) when (e is BuildException or KilnUnavailableException or ArgumentException or NotSupportedException) { return false; }
    }

    /// <summary>Drains, and goes over the area again while water that flowed back behind the drain is there and gets less
    /// (<see cref="DrainPlan.MostAgain"/>). Where as much comes in as goes, as in the sea, once is enough. With about how much is left,
    /// in cells (null: not known).</summary>
    private async Task<(Pass Pass, double? Left)> DrainAll(OperationContext ctx, IShaperWaterEdit edit, DrainPlan plan,
        (IReadOnlyList<CellBox> Columns, long All) sample, int columns, string label)
    {
        var pass = await Drain(ctx, edit, plan, columns, label);
        double before = pass.Removed, work = DrainPlan.ColumnsAgain;
        for (int more = DrainPlan.MostAgain; ; more--)
        {
            if (pass.Canceled || pass.Why.Length > 0) return (pass, null);
            int wet = 0;
            var left = await plan.Left(sample, c =>
            {
                var water = Services.Water.WaterIn(c);
                if (water > 0) wet++;
                return water;
            }, ctx.NextTick, ctx.Cancel);
            if (left is not { } still || still < Math.Max(1, pass.Removed / 200) || still > before * .75) return (pass, left);
            // A pool in a wide area is worth it as well: the dry columns round it are only looked at.
            work -= columns * (DrainPlan.LookCost + (double)wet / sample.Columns.Count);
            if (more <= 0 || work < 0) return (pass, left);
            before = still;
            if (!await plan.Scan(Services.Water.HasWater, ctx.NextTick, ctx.Cancel, again: true)) return (pass with { Canceled = true }, null);
            if (!plan.AnyWater) continue; // it ran off meanwhile, or can't be read: the next measuring tells
            var next = await Drain(ctx, edit, plan, columns, label, again: true);
            pass = next with { Removed = pass.Removed + next.Removed, Done = pass.Done };
        }
    }

    /// <summary>drain-order: drains slab by slab, highest first: every column of a slab, then the next slab down. Done is
    /// distinct columns: all of them when it finishes, else those it cleared water from (at least one slab).</summary>
    private static async Task<Pass> Drain(OperationContext ctx, IShaperWaterEdit edit, DrainPlan plan, int columns, string label, bool again = false)
    {
        double removed = 0;
        int calls = 0;
        // Review fix: the slabs are cut as the drain reaches them (a huge area never holds columns × slabs boxes at once),
        // and the work for the progress is counted without cutting them.
        long work = await ctx.OffTick("shaper.water.work", cancel => plan.Work(cancel)), worked = 0;
        var touched = new HashSet<(int X, int Z)>(plan.WetColumns); // its memory now: if it runs out, nothing is changed yet
        int Shown() => again ? columns : work == 0 ? 0 : (int)Math.Min(columns, columns * worked / work);
        foreach (var (box, tickAfter) in plan.Steps())
        {
            if (ctx.Cancel.IsCancellationRequested) return new(0, removed, touched.Count, "", true);
            if (calls++ % ProgressEvery == 0) ctx.Progress(ShaperJobState.Running, Shown(), columns, label);
            int boxColumns = box.SizeX * box.SizeZ;
            var r = await edit.Clear(box);
            removed += r.Removed;
            if (!r.Ok)
            {
                Touch(touched, box, Math.Clamp(r.Columns - r.Refused, 0, boxColumns));
                return new(0, removed, touched.Count, string.IsNullOrWhiteSpace(r.Reason) ? "the game refused" : r.Reason, false);
            }
            Touch(touched, box, boxColumns);
            worked += boxColumns;
            // Review fix: no call is wider than what is left of the tick's pace, so Kiln never waits inside one (it counts
            // afresh in every call); the drain waits here once the pace is used.
            if (tickAfter) await ctx.NextTick();
        }
        return new(0, removed, columns, "", false);
    }

    /// <summary>The first <paramref name="n"/> columns of <paramref name="box"/> in Kiln's order (x, then z).</summary>
    private static void Touch(HashSet<(int X, int Z)> touched, CellBox box, int n)
    {
        for (int i = 0; i < n; i++) touched.Add((box.X + i % box.SizeX, box.Z + i / box.SizeX));
    }

    /// <summary>The player's tier limits (the builder defaults for an unknown tier).</summary>
    protected ShaperGroupLimits Limits(OperationContext ctx) => Services.Settings.Find(ctx.Grant.Group) ?? new ShaperGroupLimits();

    /// <summary>box-cap: a selection over the player's size limit, refused before its columns are listed (a long box lists one
    /// span per row) with the request pipeline's own words; null when it fits.</summary>
    protected static OperationOutcome? OverLimit(OperationContext ctx, Selections.ISelection s) =>
        ctx.Grant.MaxCells > 0 && CellsOf(s) is var cells && cells > ctx.Grant.MaxCells
            ? OperationOutcome.Refused(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "water.over_limit", cells, ctx.Grant.MaxCells))
            : null;

    /// <summary>The selection's cells, for the size limit. A whole box is counted here (<see cref="SafeCells"/>): its own count
    /// wraps round when it is absurdly big.</summary>
    protected static long CellsOf(Selections.ISelection s) => s.CellCount == s.Bounds.Count ? SafeCells.Count(s.Bounds) : s.CellCount;

    /// <summary>The refusal for an area taller than the tier's <c>WaterMaxHeight</c> (0: no limit), or null.</summary>
    protected OperationOutcome? TooTall(OperationContext ctx, int cells)
    {
        int limit = Limits(ctx).WaterMaxHeight;
        return limit > 0 && cells > limit
            ? OperationOutcome.Refused(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "water.too_tall", cells, limit))
            : null;
    }

    /// <summary>What it would do, for previews and the confirmation, in <paramref name="language"/>.</summary>
    protected virtual string Would(string? language, int columns, long cells) => Drains
        ? ShaperLocale.In(language, "water.would.drain", WaterWords.Columns(language, columns))
        : cells >= 0
            ? cells == 1 ? ShaperLocale.In(language, "water.would.fill_cells_one", cells, WaterWords.Columns(language, columns))
                : ShaperLocale.In(language, "water.would.fill_cells_other", cells, WaterWords.Columns(language, columns))
            : ShaperLocale.In(language, "water.would.fill", WaterWords.Columns(language, columns));

    /// <summary>The request without its token and confirmation, and the selection it uses: what a preview binds.</summary>
    private string Fingerprint(OperationContext ctx)
    {
        var words = ctx.Args.Items.Where(p => p.Key is not (Keys.Token or "preview.auto" or "confirm") && !IsConfirmWord(p))
            .OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value);
        var s = ctx.Selection;
        string selection = s is null ? "-" : string.Create(CultureInfo.InvariantCulture,
            $"{s.Shape}:{s.Bounds.X},{s.Bounds.Y},{s.Bounds.Z},{s.Bounds.SizeX},{s.Bounds.SizeY},{s.Bounds.SizeZ}:{s.CellCount}");
        var flags = ctx.Request.Flags & ~RequestFlags.Preview;
        return $"{Id}|{flags}|{selection}|{string.Join('&', words)}";
    }

    private static bool IsConfirmWord(KeyValuePair<string, string> p) =>
        p.Key.StartsWith('#') && p.Value.Equals("confirm", StringComparison.OrdinalIgnoreCase);

    /// <summary>A typed <c>confirm</c> word (or <c>confirm=1</c>).</summary>
    protected static bool Confirmed(OperationContext ctx) => ctx.Args.GetBool("confirm") || ctx.Args.Items.Any(IsConfirmWord);

    /// <summary>The command to type to go ahead: the same words and <c>confirm</c>.</summary>
    private static string ConfirmationLine(OperationContext ctx)
    {
        var words = ctx.Args.Items.Where(p => p.Key is not (Keys.Token or "preview.auto" or "confirm") && !IsConfirmWord(p))
            .Select(p => p.Key.StartsWith('#') ? p.Value : p.Key + "=" + p.Value).ToList();
        // The command line turns -t, -k and -p into request flags, so they are not in the arguments: put them back, with -k
        // spelled out so a server that makes edits temporary by default still does the kept edit the player was asked about.
        var flags = ctx.Request.Flags;
        words.Add((flags & RequestFlags.Temporary) != 0 ? "-t" : "-k");
        if ((flags & RequestFlags.IncludeProtected) != 0) words.Add("-p");
        return "/sh " + ctx.Request.Op + " " + string.Join(' ', words) + " confirm";
    }

    /// <summary>The typed words that are not water, a switch or <c>confirm</c>: the numbers, in order.</summary>
    protected static List<string> Numbers(OperationContext ctx)
    {
        var list = new List<string>();
        for (int i = 0; ctx.Args.Positional(i) is { } w; i++)
            if (!KernelArgs.IsWater(w) && !w.Equals("confirm", StringComparison.OrdinalIgnoreCase)) list.Add(w);
        return list;
    }

    /// <summary>A whole number from <paramref name="key"/>, else the <paramref name="index"/>th typed number.</summary>
    protected static bool Number(OperationContext ctx, string key, int index, int fallback, int min, int max, out int value, out bool given)
    {
        value = fallback;
        var numbers = Numbers(ctx);
        string? s = ctx.Args.Get(key) ?? (index < numbers.Count ? numbers[index] : null);
        given = s is not null;
        if (s is null) return true;
        return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= min && value <= max;
    }

    /// <summary>Where the request starts: the preview's cell, <c>pos=x,y,z</c>, or the player's feet.</summary>
    protected static CellPos? StartOf(OperationContext ctx, CellPos? frozen, out OperationOutcome? refusal)
    {
        refusal = null;
        if (frozen is { } f) return f;
        if (ctx.Args.Get("pos") is { } pinned)
        {
            if (ShaperArgs.TryParseCell(pinned, out var cell)) return cell;
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "water.pos_not_a_cell"));
            return null;
        }
        if (ctx.Services?.Players is { } players && players.TryGetPosition(ctx.Caller.Player, out var feet))
            // a quarter cell up: standing exactly on the ground is the air cell above it
            return ctx.World.CellOf(new WorldPosition(feet.X, feet.Y + ctx.World.CellSize / 4, feet.Z));
        refusal = OperationOutcome.Refused(RefusalCode.Unavailable, ShaperLocale.In(ctx.Language, "water.where_are_you"));
        return null;
    }
}

/// <summary>A water preview the player may apply: its token, what it was for and the start cell it pinned.</summary>
public sealed record WaterPreview(string Token, string Operation, string Fingerprint, CellPos? Start, long Expires);

/// <summary><c>set water</c> (and the panel's Fill with Water): fills the selection's open cells with water through Kiln's
/// <c>Water.Fill</c>, which pours each column's empty volume, less the water already there, at its lowest open cell. Solid
/// cells and blocks stay. One undo entry, "Water: N columns".</summary>
public sealed class WaterSetOperation(ShaperServices services) : WaterOperation(services)
{
    /// <inheritdoc/>
    public override string Id => WaterIds.Set;

    /// <inheritdoc/>
    public override string DisplayName => "Water";

    /// <inheritdoc/>
    public override string Usage => "set water";

    /// <inheritdoc/>
    public override string? PermissionNode => WaterIds.FillNode;

    /// <inheritdoc/>
    public override OperationTraits Traits => OperationTraits.Edits | OperationTraits.NeedsSelection;

    /// <inheritdoc/>
    protected override bool Drains => false;

    /// <inheritdoc/>
    protected override string Label(string? language, int columns) => ShaperLocale.In(language, "water.label.water", WaterWords.Columns(language, columns));

    /// <inheritdoc/>
    protected override Target? Aim(OperationContext ctx, CellPos? frozen, out OperationOutcome? refusal)
    {
        refusal = null;
        if (ctx.Selection is not { } s) return null;
        if (ctx.Args.Has(Ids.Mask))
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "water.set.no_mask"));
            return null;
        }
        if (TooTall(ctx, s.Bounds.SizeY) is { } tall) { refusal = tall; return null; }
        if (OverLimit(ctx, s) is { } over) { refusal = over; return null; }
        return new Target(s.Bounds, CellsOf(s), null);
    }

    /// <inheritdoc/>
    /// <remarks>A preview reads the cells to count the open ones (Kiln pours into cells that are neither ground nor a block);
    /// an apply leaves the counting to Kiln.</remarks>
    protected override async Task<(Work? Work, OperationOutcome? Refusal)> Plan(OperationContext ctx, Target target)
    {
        var (planned, refused) = await base.Plan(ctx, target);
        if (planned is null || !ctx.PreviewOnly || ctx.Selection is not { } s) return (planned, refused);
        var box = s.Bounds;
        // s8-1218: the preview counts the cells it would fill when one array holds the area (Kiln-sized reads, CellIo) and memory does.
        if (SafeCells.Count(box) is var cells && (cells > Array.MaxLength || !BlueprintMemory.HasRoom(cells * 2))) return (planned, null);
        Voxel[] voxels;
        try { voxels = await CellIo.ReadAsync(ctx, box); }
        catch (Exception e) when (e is KilnUnavailableException or NotSupportedException or TimeoutException or BuildException or ArgumentException)
        {
            return (planned, null);
        }
        if (voxels.Length != box.Count) return (planned, null);
        long open = await ctx.OffTick("shaper.water.count", cancel => OpenCells(voxels, box, s, cancel));
        if (open == 0) return (null, OperationOutcome.Refused(RefusalCode.Nothing, ShaperLocale.In(ctx.Language, "water.set.no_open_space")));
        return (planned with { Cells = open }, null);
    }

    private static long OpenCells(Voxel[] voxels, CellBox box, Selections.ISelection s, CancellationToken cancel)
    {
        long open = 0;
        bool cuboid = s.CellCount == SafeCells.Count(box);
        int i = 0, passed = 0;
        for (int z = box.Z; z < box.Z + box.SizeZ; z++)
        for (int y = box.Y; y < box.Y + box.SizeY; y++)
        {
            Core.LongWork.Row(ref passed, box.SizeX, cancel, cuboid ? Core.LongWork.Cells : Core.LongWork.SlowCells);
            for (int x = box.X; x < box.X + box.SizeX; x++, i++)
                if (voxels[i].IsAir && !voxels[i].IsBuilding && (cuboid || s.Contains(new CellPos(x, y, z)))) open++;
        }
        return open;
    }
}

/// <summary><c>fill water [radius] [depth]</c>: fills the hole around the player's feet with water, up to the level they
/// stand on, the same basin <c>//fill</c> finds (<see cref="FloodFill"/>). Radius in cells (default
/// <see cref="DefaultRadius"/>), depth in levels below the feet (default the radius, at most 128).</summary>
public sealed class WaterFillOperation(ShaperServices services) : WaterOperation(services)
{
    /// <summary>The radius when none is given.</summary>
    public const int DefaultRadius = 8;

    /// <summary>The largest radius (s8-1218: no limit of Shaper's own; the basin's box must fit one array).</summary>
    public const int MaxRadius = KernelArgs.NoMax;

    /// <inheritdoc/>
    public override string Id => WaterIds.Fill;

    /// <inheritdoc/>
    public override string DisplayName => "Water";

    /// <inheritdoc/>
    public override string Usage => "fill water [radius] [depth]";

    /// <inheritdoc/>
    public override string? PermissionNode => WaterIds.FillNode;

    /// <inheritdoc/>
    protected override bool Drains => false;

    /// <inheritdoc/>
    protected override string Label(string? language, int columns) => ShaperLocale.In(language, "water.label.water", WaterWords.Columns(language, columns));

    /// <inheritdoc/>
    protected override Target? Aim(OperationContext ctx, CellPos? frozen, out OperationOutcome? refusal)
    {
        if (!Number(ctx, Ids.Radius, 0, DefaultRadius, 1, MaxRadius, out int radius, out _))
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "water.radius_from_1"));
            return null;
        }
        // The depth is the water's height: the tier's WaterMaxHeight bounds it (0: only the read limit below does).
        int height = Limits(ctx).WaterMaxHeight, maxDepth = height > 0 ? height : int.MaxValue;
        if (!Number(ctx, FillHoleOperation.DepthKey, 1, Math.Min(radius, maxDepth), 1, maxDepth, out int depth, out _))
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, height > 0
                ? ShaperLocale.In(ctx.Language, "water.fill.depth_range", height) : ShaperLocale.In(ctx.Language, "water.fill.depth_from_1"));
            return null;
        }
        if (StartOf(ctx, frozen, out refusal) is not { } start) return null;
        CellBox box;
        try
        {
            depth = start.Y - WaterSpans.Bottom(start.Y, depth);
            box = FloodFill.Bounds(start.ToCore(), radius, depth).ToKiln();
        }
        catch (OverflowException)
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "water.past_edge"));
            return null;
        }
        var target = new Target(box, 0, start) { Radius = radius, Depth = depth };
        if (NextLook(ctx, target, 0, 0) > 0) return target;
        refusal = OperationOutcome.Refused(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "water.fill.too_far"));
        return null;
    }

    // How deep the first look goes when a size limit doesn't allow the whole box.
    private const int FirstDepth = 4;

    // The depth of the look after one down to depth (0: none yet), with read cells looked at so far; 0 when no deeper one is
    // allowed. A group's size limit also limits what is read, SizeHeadroom times that limit in all, the rule //fill, curves
    // and round shapes follow. A box within that is read at once; a bigger one from the top down, each time twice as deep,
    // until the hole ends. Without a limit it is all one look, which one array must hold.
    private static int NextLook(OperationContext ctx, Target target, int depth, long read)
    {
        long whole = SafeCells.Count(target.Box), max = ctx.Grant.MaxCells;
        if (max <= 0) return depth == 0 && whole <= Array.MaxLength ? target.Depth : 0;
        long most = Math.Min(Array.MaxLength,
            (max > long.MaxValue / Selections.SelectionLimits.SizeHeadroom ? long.MaxValue : max * Selections.SelectionLimits.SizeHeadroom) - read);
        if (depth == 0 && whole <= most) return target.Depth;
        long fits = most / ((long)target.Box.SizeX * target.Box.SizeZ) - 1; // a look down to a depth has the start's level too
        long next = Math.Min(Math.Min(target.Depth, depth == 0 ? FirstDepth : 2L * depth), fits);
        return next > depth ? (int)next : 0;
    }

    /// <inheritdoc/>
    protected override async Task<(Work? Work, OperationOutcome? Refusal)> Plan(OperationContext ctx, Target target)
    {
        long read = 0;
        for (int depth = NextLook(ctx, target, 0, 0); depth > 0; depth = NextLook(ctx, target, depth, read))
        {
            var box = FloodFill.Bounds(target.Start!.Value.ToCore(), target.Radius, depth).ToKiln();
            read += box.Count;
            var (work, refusal, deeper) = await Search(ctx, target, box, depth);
            if (!deeper) return (work, refusal);
        }
        return (null, OperationOutcome.Refused(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "water.fill.too_far")));
    }

    // One look at the hole down to a depth; Deeper when it goes on below that and was asked to.
    private static async Task<(Work? Work, OperationOutcome? Refusal, bool Deeper)> Search(OperationContext ctx, Target target, CellBox box, int depth)
    {
        var start = target.Start!.Value;
        Voxel[] voxels;
        try { voxels = await CellIo.ReadAsync(ctx, box); }
        catch (Exception e) when (e is KilnUnavailableException or NotSupportedException or TimeoutException or BuildException or ArgumentException)
        {
            return (null, OperationOutcome.Refused(RefusalCode.Unavailable, ShaperLocale.In(ctx.Language, "water.fill.unreadable_loaded")), false);
        }
        if (voxels.Length != box.Count)
            return (null, OperationOutcome.Refused(RefusalCode.Unavailable, ShaperLocale.In(ctx.Language, "water.fill.unreadable")), false);
        ctx.Cancel.ThrowIfCancellationRequested();
        // As //fill: block occupancy (Kiln.Build's BlockAt) is a tick-thread read, the flood runs off the tick.
        KilnShaper.Core.CellVolume? asked = null;
        if (KernelOperation.Asks(ctx.World) is { } asks)
        {
            await ctx.NextTick();
            ctx.Cancel.ThrowIfCancellationRequested();
            asked = KernelOperation.Volume(box, voxels, asks);
        }
        long max = ctx.Grant.MaxCells > 0 ? ctx.Grant.MaxCells : long.MaxValue;
        var (flood, spans, deeper) = await ctx.OffTick("shaper.water.plan", cancel =>
        {
            var volume = asked ?? KernelOperation.Volume(box, voxels, cancel: cancel);
            var f = FloodFill.Run(volume, start.ToCore(), target.Radius, depth, new SinglePattern(CoreCell.Of(1)), max, cancel);
            cancel.ThrowIfCancellationRequested();
            bool more = depth < target.Depth && FloodFill.Reached(f, start.Y - depth, cancel);
            return (f, f.StartBlocked || f.TooMany || more ? [] : WaterSpans.OfCells(f.Changes.Select(c => c.Position.ToKiln()), cancel), more);
        });
        if (deeper) return (null, null, true);
        if (flood.StartBlocked)
            return (null, OperationOutcome.Refused(RefusalCode.BadArguments,
                ShaperLocale.In(ctx.Language, "water.fill.inside_solid")), false);
        if (flood.TooMany)
            return (null, OperationOutcome.Refused(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "water.fill.too_many_cells", max)), false);
        if (flood.Changes.Count == 0)
            return (null, OperationOutcome.Refused(RefusalCode.Nothing,
                ShaperLocale.In(ctx.Language, "water.fill.no_hole")), false);
        return (new Work(spans, flood.Changes.Count), null, false);
    }
}

/// <summary><c>drain [radius]</c>: takes the water away with Kiln's <c>Water.Clear</c> (the game's own clear), in the
/// selection, or with a radius in the round area around the player: that many cells across each way, from that many
/// below the feet to as many above. drain-order: it empties the area from the top down, a slab across the whole area at
/// a time (<see cref="DrainPlan"/>).</summary>
public sealed class DrainOperation(ShaperServices services) : WaterOperation(services), IShaperWarmUp
{
    /// <inheritdoc/>
    public override string Id => WaterIds.Drain;

    /// <inheritdoc/>
    public override string DisplayName => "Drain";

    /// <inheritdoc/>
    public override string Usage => "drain [radius]";

    /// <inheritdoc/>
    public override string? PermissionNode => WaterIds.DrainNode;

    /// <inheritdoc/>
    protected override bool Drains => true;

    /// <inheritdoc/>
    protected override string Label(string? language, int columns) => ShaperLocale.In(language, "water.label.drain", WaterWords.Columns(language, columns));

    /// <inheritdoc/>
    /// <remarks>It works around the player without a marked area, so the pipeline doesn't count one for it.</remarks>
    public Task? WarmUp(OperationContext ctx) =>
        ctx.Selection is { } s && !(Number(ctx, Ids.Radius, 0, 0, 1, int.MaxValue / 4, out _, out bool given) && given) ? ctx.Counted(s, ctx.PreviewOnly) : null;

    /// <inheritdoc/>
    protected override Target? Aim(OperationContext ctx, CellPos? frozen, out OperationOutcome? refusal)
    {
        refusal = null;
        // The round area is 2 × radius + 1 cells tall, so the tier's WaterMaxHeight sets the largest radius (0: no limit).
        int height = Limits(ctx).WaterMaxHeight, maxRadius = height > 0 ? (height - 1) / 2 : int.MaxValue / 4;
        if (!Number(ctx, Ids.Radius, 0, 0, 1, maxRadius, out int radius, out bool given))
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments,
                height <= 0 ? ShaperLocale.In(ctx.Language, "water.radius_from_1")
                : maxRadius >= 1 ? ShaperLocale.In(ctx.Language, "water.drain.radius_range", maxRadius)
                : ShaperLocale.In(ctx.Language, "water.drain.too_short", height));
            return null;
        }
        if (!given)
        {
            if (ctx.Selection is not { } s)
            {
                refusal = OperationOutcome.Refused(RefusalCode.NoSelection, ctx.Caller.FromCommand
                    ? ShaperLocale.In(ctx.Language, "water.drain.no_selection_typed") : ShaperLocale.In(ctx.Language, "water.drain.no_selection"));
                return null;
            }
            if (ctx.NotCounted(s) is { } uncounted) { refusal = uncounted; return null; }
            if (TooTall(ctx, s.Bounds.SizeY) is { } tall) { refusal = tall; return null; }
            if (OverLimit(ctx, s) is { } over) { refusal = over; return null; }
            return new Target(s.Bounds, CellsOf(s), null);
        }
        // Without a height limit only the world and the size limit bound the radius: refuse what surely exceeds them before
        // building the area (the square inside the circle is in it, the area's whole height).
        long max = ctx.Grant.MaxCells;
        double inside = 2.0 * Math.Floor(radius / Math.Sqrt(2)) + 1;
        if (StartOf(ctx, frozen, out refusal) is not { } start) return null;
        CellBox box;
        try { box = WaterSpans.DiscBounds(start, radius); }
        catch (OverflowException) { box = default; }
        if (box.IsEmpty || radius > WaterSpans.MaxDiscRadius)
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "water.past_edge"));
            return null;
        }
        if (max > 0 && inside * inside * box.SizeY > max)
        {
            refusal = OperationOutcome.Refused(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "water.drain.too_many_cells", max));
            return null;
        }
        // The size limit needs the exact count; the check above keeps that area small.
        long cells = max > 0 ? WaterSpans.Disc(start, radius).Sum(d => d.Count) : 0;
        return new Target(box, cells, start) { Radius = radius };
    }
}

/// <summary><c>water.status</c>: whether this server can edit water, for the panel's Water tile (a read: its own budget).
/// Answers <c>available</c> (0|1) and <c>text</c>.</summary>
public sealed class WaterStatusOperation(ShaperServices services) : ShaperOperation
{
    /// <inheritdoc/>
    public override string Id => WaterIds.Status;

    /// <inheritdoc/>
    public override string DisplayName => "Water";

    /// <inheritdoc/>
    public override ShaperTabs Tab => ShaperTabs.Shape;

    /// <inheritdoc/>
    public override OperationTraits Traits => OperationTraits.Read;

    /// <inheritdoc/>
    public override string Usage => "water.status";

    /// <inheritdoc/>
    public override Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        bool on = services.Water.Available;
        string text = on ? ShaperLocale.In(ctx.Language, "water.status.works") : ShaperKilnVersion.WaterNeedsIn(ctx.Language);
        // The panel greys the Water tile and Drain for a player without the node (the server still checks every edit).
        return Done(text, new ShaperArgs().Set("available", on).Set("text", text)
            .Set("fill", ctx.Has(WaterIds.FillNode)).Set("drain", ctx.Has(WaterIds.DrainNode)));
    }
}
