using System.Globalization;
using Kiln;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;
using Ids = KilnShaper.Panel.ShaperToolIds;

namespace KilnShaper.WaterOps;

/// <summary>Replace-to-water is a destructive terrain cut followed by a pour into only the cells actually cut. Both
/// join the terrain transaction. On cancel/refusal the cut is restored by compare-and-write on that same transaction;
/// water already poured stays, like other water operations, and the single undo entry can take it back.</summary>
public sealed class WaterReplaceOperation(ShaperServices services) : KernelOperation
{
    public override string Id => "water.replace";
    public override string DisplayName => "Replace with water";
    public override string Usage => "replace <from material> water";
    public override string? PermissionNode => WaterIds.FillNode;
    public override OperationTraits Traits => base.Traits | OperationTraits.Water;

    public static bool NamesWater(ShaperArgs args) =>
        (args.Get(Ids.Pattern) ?? args.Get(Ids.Material) ?? args.Positional(args.Has(Ids.From) ? 0 : 1)) is { } word && KernelArgs.IsWater(word);

    protected override KernelCall? Prepare(OperationContext ctx, out OperationOutcome? refusal)
    {
        refusal = null;
        var from = KernelArgs.Materials(ctx.Args.Get(Ids.From) ?? ctx.Args.Positional(0), out var error, ctx.Language);
        var mask = error is null ? KernelArgs.Mask(ctx, out error) : null;
        if (from is null || mask is null)
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, error ?? OperationText.Usage(this, ctx.Language));
            return null;
        }
        var targets = ReferenceEquals(mask, CellMask.All) ? from : from.And(mask);
        return new KernelCall((v, s) => EditOperations.Replace(v, s, targets, new SinglePattern(default))) { Slices = true, Streams = true };
    }

    private ShaperGroupLimits Limits(OperationContext ctx) => services.Settings.Find(ctx.Grant.Group) ?? new();

    public override OperationFootprint Footprint(OperationContext ctx, out OperationOutcome? refusal)
    {
        refusal = !services.Water.Available ? OperationOutcome.Refused(RefusalCode.Unavailable, ShaperKilnVersion.WaterNeedsIn(ctx.Language))
            : ctx.Selection is { } s && Limits(ctx).WaterMaxHeight is > 0 and var height && s.Bounds.SizeY > height
                ? OperationOutcome.Refused(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "water.too_tall", s.Bounds.SizeY, height))
                : null;
        return refusal is not null ? OperationFootprint.None : base.Footprint(ctx, out refusal);
    }

    public override async Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        var selection = ctx.Selection!;
        var call = Prepare(ctx, out var refusal);
        if (call is null) return refusal!;
        bool streamed = KernelStream.Wanted(ctx, call, selection.Bounds);
        if (streamed && Rough(ctx, selection)) return await base.RunAsync(ctx);
        KernelStream Stream() => new(ctx, call, CoreOf(selection), selection.Bounds, Border);
        var scan = streamed ? Stream() : null;
        KernelPlan? whole = null;
        var columns = new HashSet<(int X, int Z)>();
        long matched = 0;
        int budget = Math.Clamp(services.Settings.PreviewFaces, 100, 50_000), faces = 0;
        var pages = new List<ShaperPreviewPage>();
        async Task Count(KernelPlan plan)
        {
            ctx.OnTop?.Note(plan);
            await ctx.OffTick("shaper.water.matches", cancel =>
            {
                foreach (var (p, _) in plan.Changes()) { cancel.ThrowIfCancellationRequested(); columns.Add((p.X, p.Z)); }
                return true;
            });
            matched += plan.Count;
            if (!ctx.PreviewOnly || faces >= budget || plan.Count == 0) return;
            double cellSize = ctx.World.CellSize;
            var origin = ctx.World.Origin;
            var batch = await ctx.OffTick("shaper.water.preview", cancel =>
                ProposedSurface.Build(ProposedSurface.Thinned(plan, budget - faces, cancel), ctx.Request.Id, cellSize, origin));
            pages.AddRange(batch.Pages.Select(p => p with { Kind = PreviewKind.Repainted }));
            faces += batch.Faces;
        }
        try
        {
            // Preflight every part before cutting: group limits and unreadable later tiles must not leave a hole.
            if (scan is not null)
            {
                for (var part = await scan.Next(); part is not null; part = await scan.Next())
                    using (part) await Count(part);
                if (scan.Stopped is not null) return OperationOutcome.Refused(RefusalCode.Unavailable, ShaperLocale.In(ctx.Language, "water.replace.unreadable"));
            }
            else
            {
                (whole, refusal) = await Plan(ctx);
                if (whole is null) return refusal!;
                await Count(whole);
            }
            ctx.Cancel.ThrowIfCancellationRequested();
            if (matched == 0)
            {
                var nothing = OperationOutcome.Refused(RefusalCode.Nothing, ShaperLocale.In(ctx.Language, "water.replace.nothing"));
                var from = KernelArgs.Materials(ctx.Args.Get(Ids.From) ?? ctx.Args.Positional(0), out _, ctx.Language);
                var mask = KernelArgs.Mask(ctx, out _);
                return from is null || mask is null ? nothing : await UnderArea.Explain(ctx, nothing, CoreOf(selection), from.And(mask));
            }
            if (ColumnLimit(ctx, columns.Count) is { } limit) return limit;
            if (ctx.OnTop?.Refusal() is { } inTheWay) return inTheWay;
            string material = Named(ctx, ctx.Args.Get(Ids.From) ?? ctx.Args.Positional(0)) ?? ShaperLocale.In(ctx.Language, "water.replace.that_material");
            string label = ShaperLocale.In(ctx.Language, "water.label.replace", matched);
            bool undoOff = ctx.Grant.HistoryEntries <= 0;
            if (ctx.PreviewOnly)
            {
                for (int i = 0; i < pages.Count; i++) ctx.Preview(pages[i] with { Page = i, Pages = pages.Count });
                return OperationOutcome.Done(ShaperLocale.In(ctx.Language, "water.replace.would", matched, material) + " "
                    + ShaperLocale.In(ctx.Language, "water.preview_nothing_yet"),
                    data: new ShaperArgs().Set("cells", matched).Set("faces", faces));
            }
            if (undoOff && ctx.Caller.FromCommand && !ctx.Args.GetBool("confirm") && !ctx.Args.Items.Any(p => p.Key.StartsWith('#') && p.Value.Equals("confirm", StringComparison.OrdinalIgnoreCase)))
            {
                string words = string.Join(' ', ctx.Args.Items.Select(p => p.Key.StartsWith('#') ? p.Value : p.Key + "=" + p.Value));
                string flags = ctx.Edit.Temporary ? "-t" : "-k";
                if (ctx.Edit.IncludeProtected) flags += " -p";
                return OperationOutcome.Done(ShaperLocale.In(ctx.Language, "water.replace.would", matched, material) + " "
                    + ShaperLocale.In(ctx.Language, "water.replace.confirm_undo_off", $"/sh replace {words} {flags} confirm"));
            }
            return await ApplyWater(ctx, whole, streamed ? Stream() : null, label, material, undoOff);
        }
        finally { whole?.Dispose(); }
    }

    // The panel sends material numbers, several with commas; the reply names each one.
    private static string? Named(OperationContext ctx, string? from) => from is null ? null : string.Join(", ",
        from.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(w => KernelArgs.TryMaterial(w, out byte m) ? ctx.MaterialName(m) : w));

    private OperationOutcome? ColumnLimit(OperationContext ctx, int columns) =>
        Limits(ctx).WaterColumnsPerEdit is > 0 and var limit && columns > limit
            ? OperationOutcome.Refused(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "water.too_many_columns", columns, limit)) : null;

    private async Task<OperationOutcome> ApplyWater(OperationContext ctx, KernelPlan? whole, KernelStream? stream, string label, string material, bool undoOff)
    {
        using var group = ctx.World.BeginGroup(ctx.Edit with { Label = label });
        var cut = new CutRuns();
        // Cancels arrive on the tick. Put the observed terrain back in that call: a stopping server may never run
        // another tick. Leave the transaction open until any in-flight Water.Run has released its HoldWater lease.
        using var restoreOnCancel = ctx.Cancel.Register(() => cut.RestoreNow(ctx, group.Options));
        WaterOperation.Pass pass = default;
        string failure = "";
        bool canceled = false, restored = true, cutting = false, cutFault = false, refusedSome = false;
        long journal;
        try
        {
            using var first = whole is null ? await stream!.Next() ?? KernelPlan.Empty : null;
            cutting = true;
            var done = await CellIo.WriteAsync(ctx, whole ?? first!, label, more: stream is null ? null : stream.Next,
                transaction: group, onWritten: cut.Add);
            cutting = false;
            canceled = ctx.Cancel.IsCancellationRequested;
            // Ground the world keeps (a protected area) stays dry; the rest is cut and poured.
            refusedSome = done.RefusedSome;
            if (done.NoMemory) failure = ShaperLocale.In(ctx.Language, "ops.cells.no_memory");
            else if (!done.Succeeded && !refusedSome || stream?.Stopped is not null) failure = ShaperLocale.In(ctx.Language, "water.replace.ground_refused");
            if (!canceled && failure.Length == 0 && ColumnLimit(ctx, cut.Columns) is { } limit) failure = limit.Text;
            if (failure.Length == 0 && cut.Count > 0)
                for (int i = 0; i < WaterOperation.LookTicks && !ctx.Cancel.IsCancellationRequested; i++) await ctx.NextTick();
            canceled = ctx.Cancel.IsCancellationRequested;
            if (!canceled && failure.Length == 0 && cut.Count > 0)
            {
                bool zones = !(ctx.Grant.Admin && ctx.Edit.IncludeProtected);
                int perStep = Math.Clamp(Limits(ctx).WaterColumnsPerStep, WaterOperation.MinColumnsPerStep, WaterOperation.MaxColumnsPerStep);
                var spans = cut.Runs.Select(r => r.Box).ToArray();
                var pour = DrainPlan.Of(spans, ctx.World.CellSize, zones, perStep, bottomUp: true);
                var settings = new WaterEditSettings(ctx.Edit.Actor, label, ctx.Edit.Temporary, ctx.Grant.Admin || ctx.Grant.Bases, zones,
                    ctx.Grant.Admin ? null : area => TouchedBase.MayBuildIn(services.Guard, ctx.Caller.Player, area))
                {
                    SharedOptions = group.Options,
                    ColumnsPerStep = pour.Pace,
                };
                using var water = services.Water.Begin(settings);
                pass = await WaterOperation.Pour(ctx, water, pour, cut.Columns, label, justCut: services.Water);
                canceled = pass.Canceled || ctx.Cancel.IsCancellationRequested;
                if (pass.Why is { Length: > 0 }) failure = WaterWords.Plain(ctx.Language, pass.Why);
                // No water went in and none flowed in from beside: an empty hole isn't what was asked for.
                else if (!canceled && pass.Added <= 0 && !pass.Wet)
                    failure = ShaperLocale.In(ctx.Language, "water.replace.took_none");
            }
        }
        catch (OperationCanceledException) { canceled = true; }
        catch (Exception e) // out of memory too: the ground it took has to go back
        {
            services.Log($"Kiln Shaper water.replace: {e.Message}");
            failure = e is OutOfMemoryException ? ShaperLocale.In(ctx.Language, "ops.cells.no_memory") : ShaperLocale.In(ctx.Language, "water.replace.couldnt_finish");
            // Only a cell writer's fault can leave partial native writes nobody saw. A failed water Begin (or planning
            // the pour) has a fully observed cut, which can be restored even when undo history is disabled.
            cutFault = cutting;
        }
        finally
        {
            // Kiln can throw after a native writer committed only some blocks. Its transaction's journal knows every one of
            // those cells, the observer only the ones that could be read again. Before water starts, reverse that whole
            // entry (with undo off Kiln would drop it at the commit: it stays until it is put back, as in CellIo.WriteAsync).
            if (cutFault)
            {
                var kept = services.Settings;
                if (undoOff) ctx.World.ConfigureHistory(ctx.Edit.Owner, 1, kept.HistoryCells);
                journal = group.Commit();
                try { restored = journal == 0 || await ctx.World.UndoEntry(journal) is { Complete: true }; }
                catch { restored = false; }
                if (undoOff) ctx.World.ConfigureHistory(ctx.Edit.Owner, kept.HistoryEntries, kept.HistoryCells);
            }
            else
            {
                if (canceled || failure.Length > 0) restored = await cut.Restore(ctx, group.Options);
                journal = group.Commit();
            }
        }
        ctx.Progress(ShaperJobState.Done, cut.Count, cut.Count, label);
        string lang = ctx.Language;
        string back = !UndoWorks(ctx) ? ShaperLocale.In(lang, "water.back.undo_off") : ShaperLocale.In(lang, "water.back.pour");
        if (canceled || failure.Length > 0)
        {
            string ground = restored ? ShaperLocale.In(lang, "water.replace.terrain_back") : ShaperLocale.In(lang, "water.replace.terrain_not_back");
            string water = pass.Added > 0 ? " " + ShaperLocale.In(lang, "water.replace.poured_stays", WaterWords.Volume(lang, pass.Added), back)
                : restored ? " " + ShaperLocale.In(lang, "water.replace.none_poured") : " " + back;
            return new(false, canceled ? RefusalCode.Failed : RefusalCode.WorldRefused,
                (canceled ? ShaperLocale.In(lang, "water.replace.canceled") : failure) + " " + ground + water, 0, journal);
        }
        if (cut.Count == 0) return OperationOutcome.Refused(RefusalCode.Nothing, ShaperLocale.In(lang, "water.replace.changed_meantime"));
        return OperationOutcome.Done(ShaperLocale.In(lang, "water.replace.done", cut.Count, material, WaterWords.Volume(lang, pass.Added), back)
            + (ctx.Edit.Temporary ? " " + ShaperLocale.In(lang, "water.temporary") : "")
            + (refusedSome ? " " + ShaperLocale.In(lang, "ops.cells.refused_part") : ""),
            cut.Count, journal, new ShaperArgs().Set("cells", cut.Count).Set("water", Math.Round(pass.Added, 2)).Set("columns", cut.Columns));
    }

    // Compact y-runs of the exact successful compare masks, including the original raw value for cancellation. Unlike
    // retaining dense plans, this keeps streamed edits bounded by their actual changed runs (the journal also holds cells).
    private sealed class CutRuns
    {
        public readonly List<(CellBox Box, Voxel Before)> Runs = [];
        private readonly HashSet<(int, int)> columns = [];
        public int Columns => columns.Count;
        public long Count { get; private set; }
        public void Add(CellIo.ChunkWrite write)
        {
            var b = write.Box;
            for (int z = 0; z < b.SizeZ; z++)
            for (int x = 0; x < b.SizeX; x++)
            for (int y = 0; y < b.SizeY;)
            {
                int i = x + b.SizeX * (y + b.SizeY * z);
                if (!write.Mask[i]) { y++; continue; }
                int start = y;
                var before = write.Expected[i];
                while (++y < b.SizeY && write.Mask[i = x + b.SizeX * (y + b.SizeY * z)] && write.Expected[i] == before) { }
                Runs.Add((new(b.X + x, b.Y + start, b.Z + z, 1, y - start, 1), before));
                Count += y - start; columns.Add((b.X + x, b.Z + z));
            }
        }

        private int restoredRuns;
        private bool complete = true;

        public bool RestoreNow(OperationContext ctx, BuildOptions options)
        {
            while (restoredRuns < Runs.Count) RestoreOne(ctx, options);
            return complete;
        }

        public async Task<bool> Restore(OperationContext ctx, BuildOptions options)
        {
            var pace = new CellIo.Pacer(ctx, CellIo.ObjectsPerTick(ctx), throwOnCancel: false);
            while (restoredRuns < Runs.Count)
            {
                await pace.Step();
                // A cancel can restore the remaining runs during the wait. Never restore a run twice, nor mistake
                // one already put back by that callback for a compare conflict.
                RestoreOne(ctx, options);
            }
            return complete;
        }

        private void RestoreOne(OperationContext ctx, BuildOptions options)
        {
            if (restoredRuns >= Runs.Count) return;
            var (box, before) = Runs[restoredRuns++];
            try
            {
                int n = (int)box.Count;
                var r = CellIo.Write(ctx.World, new(box, Enumerable.Repeat(before, n).ToArray(), new Voxel[n], Enumerable.Repeat(true, n).ToArray(), n), options);
                if (r.Refusal != CellWriteRefusal.None || r.CellsChanged != n) complete = false;
            }
            catch { complete = false; }
        }
    }
}
