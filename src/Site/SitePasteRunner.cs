using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Core.Clipboard;
using KilnShaper.Core.Texts;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Share;
using CoreMaterialClass = KilnShaper.Core.MaterialClass;
using SCellBox = KilnShaper.Core.CellBox;
using SCellPos = KilnShaper.Core.CellPos;

namespace KilnShaper.Site;

/// <summary>Server-side site placement planner, validator, preview builder and atomic transaction committer.
/// Reconstructs and revalidates every plan on commit, preserves single-entry undo, enforces survival unlocks/costs,
/// protected boundaries, collider checks and loot-chest guards, and never alters legacy paste paths.</summary>
internal static class SitePasteRunner
{
    private const string SavedKey = "m34.site.preview";
    private const string RefusedKey = "m34.site.refused";
    private const string PolicyId = "kiln-shaper.site/v1";
    private const int MaxWireMarkers = 48;
    private const int MaxWireMarkersChars = 3200;

    internal sealed record SavedSitePreview(
        string Token,
        string Op,
        KeyValuePair<string, string>[] Args,
        RequestFlags Flags,
        long Seed,
        string Selection,
        long Expires,
        long SourceRevision,
        string Fingerprint,
        CellBox Footprint,
        CellBox Bounds,
        int WritesCount);

    /// <summary>Computes the conservative footprint for site placement. During Preview and untokenized Apply, returns
    /// schematic cell count with <c>Box = null</c> so <see cref="RequestPipeline"/> enforces grants/limits/world
    /// availability without falsely failing on unprobed underground space below flat ground, while <see cref="AuthorizePlan"/>
    /// enforces bases, <c>OwnBasesOnly</c>, and protected objects authoritatively on the exact planned footprint (and
    /// <see cref="RecordKeptArea"/> records kept chunks). During tokenized Apply, returns the frozen planned footprint.</summary>
    public static OperationFootprint Footprint(OperationContext ctx, string opId, CellClipboard? clipboard,
        SCellBox size, SCellPos? offset, int sourceProps, long sourceRevision, out OperationOutcome? refusal)
    {
        refusal = null;
        try
        {
            if (ctx.Edit.Temporary || (ctx.Request.Flags & RequestFlags.Temporary) != 0)
            {
                refusal = OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "site.errors.temporary_unsupported"));
                return OperationFootprint.None;
            }
            if (ctx.World is not IShaperSiteWorld { SitePlacementAvailable: true })
            {
                refusal = OperationOutcome.Refused(RefusalCode.Unavailable, ShaperLocale.In(ctx.Language, "site.errors.world_unsupported"));
                return OperationFootprint.None;
            }

            // Validate arguments up front (even on preview) so bad presets/drop/material fail immediately.
            int turns = SiteArgs.ParseRotationTurns(ctx.Args);
            _ = SiteArgs.ParseDrop(ctx.Args.Get(SiteArgs.Drop), clipboard?.Site?.MaxDepth ?? SiteArgs.DefaultDrop);
            if (ctx.Args.Has(SiteArgs.Clear)) _ = SiteArgs.ParseClearPreset(ctx.Args.Get(SiteArgs.Clear), SiteClearancePreset.InteriorAndDoors);
            if (ctx.Args.Has(SiteArgs.Support)) _ = SiteArgs.ParseSupportPreset(ctx.Args.Get(SiteArgs.Support), SiteSupportPreset.FloorPerimeter);
            if (ctx.Args.Has(SiteArgs.Material)) _ = SiteArgs.ParseSupportMaterial(ctx.Args.Get(SiteArgs.Material), SiteArgs.DefaultSupportMaterial);
            if (ctx.Args.Has(SiteArgs.ReplaceBuildings)) _ = ClipboardArgs.Bool(ctx.Args, SiteArgs.ReplaceBuildings, false);
            _ = ClipboardArgs.Terrain(ctx.Args);
            bool includeProps = ClipboardArgs.Props(ctx, out _);

            if (!ctx.PreviewOnly && ctx.Args.Get("preview.token") is { } token)
            {
                var saved = ValidateSavedToken(ctx, opId, token, sourceRevision);
                if (AreaObjects.OverLimit(ctx, includeProps ? sourceProps : 0) is { } tooMany)
                {
                    refusal = tooMany;
                    return OperationFootprint.None;
                }
                return new OperationFootprint(saved.Footprint, saved.WritesCount) { Takes = OnTop.Never }; // AuthorizePlan asks that, with its plan
            }

            if (AreaObjects.OverLimit(ctx, includeProps ? sourceProps : 0) is { } overProps)
            {
                refusal = overProps;
                return OperationFootprint.None;
            }

            var effectiveOffset = turns != 0 ? ClipboardArgs.Turned(offset, size, turns * 90) : offset;
            var at = ClipboardArgs.Target(ctx, effectiveOffset);
            int sx = turns % 2 == 0 ? size.SizeX : size.SizeZ;
            int sz = turns % 2 == 0 ? size.SizeZ : size.SizeX;
            var targetBox = new CellBox(at.X, at.Y, at.Z, sx, size.SizeY, sz);
            ClipboardArgs.CheckBox(targetBox);

            // Omit Box on preview and untokenized apply so AuthorizePlan checks the exact probed plan.Footprint
            // without falsely blocking flat sites over deep underground bases/chests.
            return new OperationFootprint(null, size.Count);
        }
        catch (Exception e) when (e is ArgumentException or OverflowException or InvalidDataException or KilnUnavailableException or InvalidOperationException)
        {
            refusal = e switch
            {
                ClipboardLimitException => OperationOutcome.Refused(RefusalCode.TooLarge, TextArgumentException.Words(e, ctx.Language)),
                ArgumentException => OperationOutcome.Refused(RefusalCode.BadArguments, TextArgumentException.Words(e, ctx.Language)),
                OverflowException => OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.clipboard.too_far")),
                _ => OperationOutcome.Refused(RefusalCode.Unavailable, ShaperLocale.In(ctx.Language, "site.errors.world_unsupported")),
            };
            return OperationFootprint.None;
        }
    }

    public static async Task<OperationOutcome> RunAsync(OperationContext ctx, string opId, CellClipboard clipboard,
        SCellPos? offset, IPropWorld props, long sourceRevision)
    {
        if (ctx.Edit.Temporary || (ctx.Request.Flags & RequestFlags.Temporary) != 0)
            return OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "site.errors.temporary_unsupported"));
        if (ctx.World is not IShaperSiteWorld { SitePlacementAvailable: true } siteWorld)
            return OperationOutcome.Refused(RefusalCode.Unavailable, ShaperLocale.In(ctx.Language, "site.errors.world_unsupported"));

        SavedSitePreview? confirmed = null;
        if (!ctx.PreviewOnly && ctx.Args.Get("preview.token") is { } token)
        {
            confirmed = ValidateSavedToken(ctx, opId, token, sourceRevision);
            ctx.State.Extra.Remove(SavedKey);
        }

        bool includeProps = ClipboardArgs.Props(ctx, out string propNote);
        bool includeTerrain = ClipboardArgs.Terrain(ctx.Args);
        int turns = SiteArgs.ParseRotationTurns(ctx.Args);
        var effectiveOffset = turns != 0 ? ClipboardArgs.Turned(offset, clipboard.Bounds, turns * 90) : offset;
        var at = ClipboardArgs.Target(ctx, effectiveOffset);

        if (includeProps && clipboard.Props.Length > 0)
        {
            foreach (var p in clipboard.Props)
            {
                if (!PropScales.IsNormal(p.Scale))
                    return OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "site.errors.scaled_props_unsupported") + AreaObjects.LeaveOutLine(ctx));
                if (props.Catalogue.ResolveObject(p.Template) is null)
                    return OperationOutcome.Refused(RefusalCode.WorldRefused, ShaperLocale.In(ctx.Language, "ops.clipboard.unplaceable") + AreaObjects.LeaveOutLine(ctx));
            }
        }

        var prepared = await PrepareAsync(ctx, clipboard, includeTerrain, includeProps, props);
        var (effectiveSite, schematic) = (prepared.Site, prepared.Schematic);

        // Compute anchor offset so Box.Min always lands at 'at' for all quarter turns 0..3.
        var turnOffset = turns switch
        {
            1 => new CellPos(0, 0, schematic.SizeX - 1),
            2 => new CellPos(schematic.SizeX - 1, 0, schematic.SizeZ - 1),
            3 => new CellPos(schematic.SizeZ - 1, 0, 0),
            _ => default,
        };

        var authDiagnostics = new AuthDiagnostics();
        // A preview measures the objects round the site once, for everything it checks. Applying looks again each time.
        var measured = props is ISitePropBoundsProvider measures ? new SiteBodies(ctx.World, measures) : null;
        var bodies = ctx.PreviewOnly ? measured : null;
        bool paymentCharged = false;
        var options = new SchematicSiteOptions
        {
            Included = prepared.Included,
            Clearance = prepared.Clearance,
            Supports = prepared.Supports,
            MaxDepth = effectiveSite.MaxDepth,
            SupportMaterial = effectiveSite.SupportMaterial,
            Rotation = turns,
            Offset = turnOffset,
            Props = includeProps && schematic.Props.Count > 0,
            PropBounds = prepared.PropBounds,
            MaxWrites = ctx.Grant.MaxCells > 0 ? (int)Math.Min(int.MaxValue, ctx.Grant.MaxCells) : int.MaxValue,
            MaxProps = PropLimits.MaxPerEdit(ctx) is > 0 and var maxProps ? maxProps : int.MaxValue,
            ReplaceBuildings = effectiveSite.ReplaceBuildings,
            InBases = ctx.Services is not null && (ctx.Grant.Admin || ctx.Grant.Bases),
            Actor = ctx.Caller.Player,
            PolicyId = PolicyId,
            Authorize = plan => AuthorizePlan(ctx, plan, props, bodies, authDiagnostics, checkStock: !paymentCharged),
        };

        // A preview is planned off the tick, up to three times a second while the player aims. Applying, and a preview that
        // plan can't answer for sure, asks Kiln.Build.
        ShaperSitePlan? evaluated = null;
        InTheWay? inTheWay = null;
        if (ctx.PreviewOnly) (evaluated, inTheWay) = await PlanPreviewAsync(ctx, siteWorld, schematic, at, options, props, bodies);
        ctx.Cancel.ThrowIfCancellationRequested();
        evaluated ??= await BlueprintMemory.TwiceAsync(() => siteWorld.PlanSiteAsync(schematic, at, options, ctx.Cancel), ctx.Cancel);
        ctx.Cancel.ThrowIfCancellationRequested();
        evaluated = InPlayersWords(ctx, evaluated, props, effectiveSite.MaxDepth, prepared.Unmeasured, measured);

        var materialCounts = MaterialCountsOf(evaluated.Plan);
        var costEval = MaterialCostGate.Evaluate(ctx, materialCounts, evaluated.Plan.Footprint);

        propNote += OutsideBases.Note(ctx, evaluated.Plan.Props.Select(p => p.Position).ToArray());

        if (ctx.PreviewOnly)
        {
            inTheWay ??= await FindInTheWayAsync(ctx, evaluated.Plan, props, bodies);
            return await BuildPreviewOutcomeAsync(ctx, opId, evaluated, effectiveSite.MaxDepth, materialCounts, costEval, props, inTheWay, authDiagnostics, sourceRevision, propNote);
        }

        // Apply path: fail closed on any conflict, stale preview Plan.Id mismatch, or survival cost failure.
        if (!evaluated.Ok)
            return RefusalFromConflict(ctx, evaluated.AllConflicts[0], authDiagnostics);

        if (confirmed is not null && await ctx.OffTick("shaper.site.compare", cancel => Fingerprint(evaluated.Plan, cancel)) != confirmed.Fingerprint)
            return OperationOutcome.Refused(RefusalCode.WorldRefused, ShaperLocale.In(ctx.Language, "site.errors.preview_stale"));

        if (evaluated.Plan.Writes.Count == 0 && evaluated.Plan.Props.Count == 0)
            return OperationOutcome.Done(ShaperLocale.In(ctx.Language, "ops.clipboard.nothing_needed") + propNote);

        var (payment, costRefusal) = await MaterialCostGate.ChargeAsync(ctx, materialCounts, evaluated.Plan.Footprint);
        if (costRefusal is not null)
            return costRefusal;
        paymentCharged = true;

        HistoryAreas.Note(ctx, evaluated.Plan.Footprint);
        var tops = HistoryAreas.Writing(ctx);
        SchematicSiteResult applied;
        var before = StoppedWrite.Entries(ctx);
        try
        {
            await ctx.OffTick("shaper.site.top", _ =>
            {
                int passed = 0;
                foreach (var write in evaluated.Plan.Writes)
                {
                    Core.LongWork.Row(ref passed, 1); // no token: the history gets all of it
                    foreach (var top in tops) top.Add(write.Cell, Amounts(write));
                }
                return true;
            });
            applied = await siteWorld.ApplySiteAsync(evaluated, ctx.Cancel);
        }
        catch (Exception e) when (StoppedWrite.Is(e))
        {
            RecordKeptArea(ctx, evaluated.Plan);
            return await StoppedWrite.OutcomeAsync(ctx, e, before, payment!, tracker: null, objects: 0);
        }
        catch
        {
            await payment!.RefundAsync();
            throw;
        }

        // Suppress random loot on any pasted world loot chests — including partially placed props on a failed apply!
        bool allowLoot = ctx.Services?.Settings.AllowPastedChestLoot == true;
        if (applied.Props.Count > 0 && !allowLoot)
        {
            bool lootFailed = false;
            for (int i = 0; i < applied.Props.Count && i < evaluated.Plan.Props.Count; i++)
            {
                var template = props.Catalogue.ResolveObject(evaluated.Plan.Props[i].Template);
                if (template is null || !PastedChestLoot.Applies(template.Name, allowLoot)) continue;
                bool suppressed;
                try { suppressed = await props.SuppressRandomLoot(applied.Props[i]); }
                catch (Exception e) when (e is not OutOfMemoryException) { suppressed = false; }
                if (!suppressed) { lootFailed = true; break; }
            }
            if (lootFailed)
            {
                bool putBack = false;
                if (applied.JournalId != 0)
                {
                    try
                    {
                        var undo = await ctx.World.UndoEntry(applied.JournalId);
                        putBack = undo is { Complete: true };
                    }
                    catch (Exception e) when (e is not OutOfMemoryException)
                    {
                        ctx.Services?.Log($"Kiln Shaper: site loot-guard rollback failed ({e.Message}).");
                    }
                }
                string refundNote = putBack
                    ? await MaterialCostGate.RefundUnusedAsync(ctx, payment!, rolledBack: true, cellsChanged: 0)
                    : await RefundForFailedApplyAsync(ctx, payment!, applied);
                if (!putBack && (applied.Applied.Count > 0 || applied.Unverified.Count > 0))
                    RecordKeptArea(ctx, evaluated.Plan);
                string backNote = KernelOperation.PutBackWords(ctx, putBack);
                string text = ShaperLocale.In(ctx.Language, "props.failed.empty_copy") + " " + backNote + refundNote;
                return putBack
                    ? OperationOutcome.Refused(RefusalCode.WorldRefused, text)
                    : new OperationOutcome(false, RefusalCode.WorldRefused, text, applied.Applied.Count, applied.JournalId);
            }
        }

        if (!applied.Ok)
        {
            string refundNote = await RefundForFailedApplyAsync(ctx, payment!, applied);
            if (applied.Applied.Count > 0 || applied.Unverified.Count > 0)
                RecordKeptArea(ctx, evaluated.Plan);
            var code = RefusalCodeFor(applied.Conflict?.Code, authDiagnostics);
            string reason = FormatApplyFailure(ctx, applied, applied.Conflict is { } why ? Words(ctx, evaluated.Plan, why, props, effectiveSite.MaxDepth, prepared.Unmeasured, measured) : null) + refundNote;
            ShaperArgs? partialData = applied.JournalId != 0 || applied.Applied.Count > 0 || applied.Props.Count > 0 || applied.Unverified.Count > 0
                ? new ShaperArgs()
                    .Set(SiteArgs.ResultMode, 1)
                    .Set(SiteArgs.ResultOk, 0)
                    .Set(SiteArgs.ResultPlanId, evaluated.Plan.Id)
                    .Set(SiteArgs.ResultProps, applied.Props.Count)
                    .Set(SiteArgs.ResultRefusalCode, applied.Conflict?.Code ?? "Write")
                : null;
            return new OperationOutcome(false, code, reason, applied.Applied.Count, applied.JournalId, partialData);
        }

        if (applied.Applied.Count > 0)
            RecordKeptArea(ctx, evaluated.Plan);

        var resultData = new ShaperArgs()
            .Set(SiteArgs.ResultMode, 1)
            .Set(SiteArgs.ResultOk, 1)
            .Set(SiteArgs.ResultPlanId, evaluated.Plan.Id)
            .Set(SiteArgs.ResultAddWrites, evaluated.Plan.StructuralWrites)
            .Set(SiteArgs.ResultClearWrites, evaluated.Plan.ClearanceWrites)
            .Set(SiteArgs.ResultSupportWrites, evaluated.Plan.SupportWrites)
            .Set(SiteArgs.ResultProps, applied.Props.Count);

        string summary = ShaperLocale.In(ctx.Language, "site.ops.applied",
            applied.Applied.Count, applied.Props.Count, evaluated.Plan.SupportWrites, evaluated.Plan.ClearanceWrites) + propNote;
        return OperationOutcome.Done(summary, applied.Applied.Count, applied.JournalId, resultData);
    }

    private static void RecordKeptArea(OperationContext ctx, SchematicSitePlan plan)
    {
        if (ctx.Edit.Temporary || ctx.Services is not { } services) return;
        var box = !plan.Bounds.IsEmpty ? plan.Bounds : plan.Footprint;
        if (box.IsEmpty) return;
        var baseAreas = services.Guard.BasesTouching(ctx.Caller.Player, box, ctx.Language).Select(t => t.Inside).ToList();
        services.Kept.Record(box, ctx.Caller.SteamId, baseAreas);
    }

    /// <summary>What a clipboard and the site options make, the same wherever it is aimed: the site, its masks and Kiln's
    /// schematic.</summary>
    private sealed record Prepared(string Options, ClipboardSite Site, bool[] Included, bool[] Clearance, bool[] Supports,
        Schematic Schematic, WorldAabb[]? PropBounds)
    {
        /// <summary>The name of an object whose room isn't known (then <see cref="PropBounds"/> is null).</summary>
        public string? Unmeasured { get; init; }
        public long Used { get; set; } = Environment.TickCount64;
    }

    // The last one per clipboard (clipboards never change), gone with it.
    private static readonly ConditionalWeakTable<CellClipboard, Prepared> PreparedSites = new();
    private static readonly string[] SiteOptionKeys = [SiteArgs.Clear, SiteArgs.Support, SiteArgs.Drop, SiteArgs.Material, SiteArgs.ReplaceBuildings];

    /// <summary>Lets go of what no site used since <paramref name="since"/> (a clipboard can stay for hours).</summary>
    internal static void ForgetIdle(long since)
    {
        foreach (var (clipboard, prepared) in PreparedSites)
            if (prepared.Used < since) PreparedSites.Remove(clipboard);
    }

    private static async Task<Prepared> PrepareAsync(OperationContext ctx, CellClipboard clipboard, bool includeTerrain, bool includeProps,
        IPropWorld props)
    {
        double cellSize = ctx.World.CellSize;
        var args = ctx.Args;
        string key = string.Join('\n', SiteOptionKeys.Select(k => args.Get(k) ?? "\0")
            .Append($"{includeTerrain} {includeProps} {cellSize.ToString("R", CultureInfo.InvariantCulture)}"));
        if (PreparedSites.TryGetValue(clipboard, out var known) && known.Options == key)
        {
            known.Used = Environment.TickCount64;
            return known;
        }
        // A copy brings the bodies measured in the world. A blueprint from a file, or a mirrored copy, has none: the server's own
        // game data says how much room each kind of object takes.
        var rooms = new Dictionary<Guid, (Vector3 Min, Vector3 Max)>();
        string? unmeasured = null;
        if (includeProps && clipboard.Props.Length > 0 && clipboard.PropBounds?.Count != clipboard.Props.Length)
        {
            var provider = props as ISitePropBoundsProvider;
            var pace = new CellIo.Pacer(ctx, CellIo.ObjectsPerTick(ctx));
            foreach (var id in clipboard.Props.ToArray().Select(p => p.Template).Distinct())
            {
                await pace.Step();
                var template = props.Catalogue.ResolveObject(id);
                if (template is not null && provider?.MeasureTemplate(template) is { } room) { rooms[id] = room; continue; }
                unmeasured = template is null ? "" : PropNames.Shown(template.Name, template.DisplayName, null, ctx.Language);
                break;
            }
        }
        var made = await ctx.OffTickTwice("shaper.site.prepare", cancel =>
        {
            using var stops = Core.Ops.ComputeCancel.Open(cancel);
            var (site, included) = ResolveEffectiveSite(args, clipboard, includeTerrain, cancel);
            return new Prepared(key, site, included, site.Clearance.ToArray(), site.Supports.ToArray(),
                BuildKilnSchematic(clipboard, cellSize, includeProps, cancel), BuildPropBounds(clipboard, cellSize, includeProps, rooms, cancel)) { Unmeasured = unmeasured };
        });
        // Without every object's room (the game's data may still be loading) it is asked again next time.
        if (unmeasured is null) PreparedSites.AddOrUpdate(clipboard, made);
        return made;
    }

    /// <summary>Objects standing where the site goes. <paramref name="Certain"/> false: an object's body isn't known, so only
    /// Kiln.Build's own check may call the site clear. <paramref name="Unchecked"/>: Kiln's search couldn't look at everything, for
    /// this reason, and its own check would refuse the site for the same.</summary>
    private sealed record InTheWay(IReadOnlyList<(PlacedProp Prop, CellPos Cell)> Objects, bool Certain, string? Unchecked = null);

    /// <summary>A preview's plan, made off the tick from a copy of the cells, with the checks a server plan adds; null when
    /// only <see cref="IShaperSiteWorld.PlanSiteAsync"/> can answer (part of the area isn't loaded, a zone or a protected place
    /// may be in reach, an object's body isn't known). Applying always asks Kiln.Build again.</summary>
    private static async Task<(ShaperSitePlan? Plan, InTheWay? InTheWay)> PlanPreviewAsync(OperationContext ctx, IShaperSiteWorld siteWorld,
        Schematic schematic, CellPos at, SchematicSiteOptions options, IPropWorld props, SiteBodies? bodies)
    {
        if (bodies is null || siteWorld.SiteGrid is not { } grid ||
            siteWorld.SiteReach(schematic, at, options) is not { IsEmpty: false } reach) return default;
        Voxel[] cells;
        try { cells = await CellIo.ReadAsync(ctx, reach); }
        catch (Exception e) when (e is TimeoutException or BuildException or ArgumentException) { return default; }
        if (cells.LongLength != reach.Count) return default;
        // The world's height isn't in the grid; cells above it can't be read, which ended this above.
        var plan = await ctx.OffTickTwice("shaper.site.plan", cancel =>
        {
            int passed = 0;
            return SchematicSitePlan.Create(schematic, at, options, grid, int.MaxValue, p =>
            {
                Core.LongWork.Row(ref passed, 1, cancel);
                return reach.Contains(p) ? cells[reach.Index(p.X - reach.X, p.Y - reach.Y, p.Z - reach.Z)] : null;
            });
        });
        ctx.Cancel.ThrowIfCancellationRequested();
        if (!plan.Ok) return plan.Conflicts.Any(c => c.Code is "Unloaded" or "Grid") ? default : (new(plan, [], ServerBound: false), null);
        if (options.Authorize?.Invoke(plan) is { } denied) return (new(plan, [new("Denied", denied)], ServerBound: false), null);
        if (!siteWorld.SiteLooksClear(plan) || ctx.Services is { Settings.HistoryCells: var kept } && kept < plan.Bounds.Count) return default;
        var inTheWay = await FindInTheWayAsync(ctx, plan, props, bodies);
        if (inTheWay is { Objects.Count: 0, Unchecked: { } why }) return (new(plan, [new("Coverage", why)], ServerBound: false), inTheWay);
        if (!inTheWay.Certain && inTheWay.Unchecked is null) return (null, inTheWay);
        return inTheWay.Objects.Count == 0
            ? (new(plan, [], ServerBound: true), inTheWay)
            : (new(plan, [.. inTheWay.Objects.Take(1).Select(o => new SiteConflict("Occupied", ObjectAt(ctx, props, o.Prop, o.Cell), o.Cell, o.Prop.Entity))], ServerBound: false), inTheWay);
    }

    /// <summary>The plan with every conflict said to the player: Kiln.Build's reasons are English notes for developers.</summary>
    private static ShaperSitePlan InPlayersWords(OperationContext ctx, ShaperSitePlan evaluated, IPropWorld props, int maxDepth, string? unmeasured,
        SiteBodies? measured) =>
        evaluated.AllConflicts.Count == 0 ? evaluated
            : evaluated with { Said = evaluated.AllConflicts.Select(c => c with { Reason = Words(ctx, evaluated.Plan, c, props, maxDepth, unmeasured, measured) }).ToArray() };

    private static string Words(OperationContext ctx, SchematicSitePlan plan, SiteConflict conflict, IPropWorld props, int maxDepth, string? unmeasured,
        SiteBodies? measured)
    {
        static bool Unloaded(string? reason) => reason?.Contains("not loaded", StringComparison.Ordinal) == true;
        string Say(string key, params object?[] values) => ShaperLocale.In(ctx.Language, "site.conflict." + key, values); // text-keys: site.conflict.*
        var at = conflict.Cell ?? plan.Box.Min;
        switch (conflict.Code)
        {
            case "Denied": return conflict.Reason; // the server's own checks, in the player's language already
            case "Occupied" when !conflict.Prop.IsNone:
                return props.Get(conflict.Prop) is { } prop ? ObjectAt(ctx, props, prop, at) : Say("object", at.X, at.Y, at.Z);
            case "Occupied":
                return plan.Cells.Any(c => c.Cell == at && c.Before is { IsBuilding: true })
                    ? Say("building", at.X, at.Y, at.Z) : Say("object_room", at.X, at.Y, at.Z);
            case "Depth": return Say("depth", maxDepth, at.X, at.Y, at.Z);
            case "Uncertain": return Say("uncertain", at.X, at.Y, at.Z);
            case "Cost" when ctx.Grant.MaxCells > 0 && plan.Writes.Count > ctx.Grant.MaxCells:
                return ShaperLocale.In(ctx.Language, "errors.too_many_cells", plan.Writes.Count, ctx.Grant.MaxCells);
            case "PropBounds" when !string.IsNullOrEmpty(unmeasured): return Say("object_size", unmeasured) + AreaObjects.LeaveOutLine(ctx);
            case "PropBounds": return Say("coverage") + AreaObjects.LeaveOutLine(ctx);
            // Kiln names "a streaming cell of the box" that "is not loaded"; else an object standing there has no size it can read. Only
            // the preview's search knows that it may just be loading, so what Kiln.Build refuses is looked up there too.
            case "Coverage":
                return Say(Unloaded(conflict.Reason) || !plan.Footprint.IsEmpty && Unloaded(measured?.Round(plan).Reason) ? "unloaded" : "unchecked");
            case "Outside": return Say("outside");
            case "Unloaded": return Say("unloaded");
            case "Protected": return Say("protected");
            case "Changed" or "Session" or "Actor": return Say("changed");
            case "History": return Say("history");
            case "Size": return Say("too_big", CellIo.KilnBoxCells, CellIo.KilnAxisCells);
        }
        // Previews ask again and again while the player aims: the same reason is logged once.
        string note = $"{conflict.Code}: {conflict.DisplayName}";
        if (ctx.State.Extra.GetValueOrDefault(RefusedKey) as string != note)
        {
            ctx.State.Extra[RefusedKey] = note;
            ctx.Services?.Log($"Kiln Shaper: a site for {ctx.Caller.Name} was refused ({note})");
        }
        return Say("refused");
    }

    private static string ObjectAt(OperationContext ctx, IPropWorld props, PlacedProp prop, CellPos cell) =>
        ShaperLocale.In(ctx.Language, "site.preview.prop_at_cell", PropNames.Shown(prop.TemplateName, props.NameOf(prop), prop.Rotation, ctx.Language), cell.X, cell.Y, cell.Z);

    /// <summary>The objects whose body reaches a site or the room its objects take, asked once for one preview: Kiln reads the
    /// shapes of every loaded object for each question. Tick thread.</summary>
    private sealed class SiteBodies(IShaperWorld world, ISitePropBoundsProvider provider)
    {
        private (WorldPosition Min, WorldPosition Max, PropOverlap Found)? asked;

        public PropOverlap Round(SchematicSitePlan plan)
        {
            var area = OnTop.WithTop(plan.Footprint); // what stands on it counts too, when the site takes its ground
            var min = world.CornerOf(area.Min);
            var max = world.CornerOf(area.End);
            foreach (var p in plan.Props)
            {
                min = new(Math.Min(min.X, p.Bounds.Min.X), Math.Min(min.Y, p.Bounds.Min.Y), Math.Min(min.Z, p.Bounds.Min.Z));
                max = new(Math.Max(max.X, p.Bounds.Max.X), Math.Max(max.Y, p.Bounds.Max.Y), Math.Max(max.Z, p.Bounds.Max.Z));
            }
            if (asked is not { } known || known.Min != min || known.Max != max) asked = known = (min, max, provider.OverlapsCollider(min, max));
            return known.Found;
        }

        /// <summary>The same for the check for protected objects, or null when Kiln couldn't look (it then measures on its own).</summary>
        public IReadOnlyList<Kiln.PropGeometry>? Known(SchematicSitePlan plan) =>
            Round(plan) is { } found && (found.Complete || found.Scanned > 0) ? found.Matches : null;
    }

    /// <summary>The objects whose bodies reach the cells or objects of <paramref name="plan"/>: one question to the world, the
    /// comparing off the tick.</summary>
    private static async Task<InTheWay> FindInTheWayAsync(OperationContext ctx, SchematicSitePlan plan, IPropWorld props, SiteBodies? measured)
    {
        if (measured is null || plan.Footprint.IsEmpty) return new([], Certain: false);
        var overlap = measured.Round(plan);
        bool certain = overlap.Complete;
        string? why = !certain && overlap.Scanned > 0 ? overlap.Reason : null;
        var seen = new HashSet<uint>();
        var bodies = new List<(PlacedProp Prop, WorldAabb Body)>();
        foreach (var hit in overlap.Matches)
        {
            if (hit.Collider is not { } body) { certain = false; continue; }
            if (seen.Add(hit.Prop.Entity.Value)) bodies.Add((hit.Prop, body));
        }
        // An object known to have no body still stands at its own spot.
        foreach (var prop in props.Query(plan.Footprint))
            if (seen.Add(prop.Entity.Value)) bodies.Add((prop, new(prop.Position, prop.Position)));
        if (bodies.Count == 0) return new([], certain, why);
        double size = ctx.World.CellSize;
        var origin = ctx.World.Origin;
        var reached = await ctx.OffTickTwice("shaper.site.objects", cancel =>
        {
            var planned = new HashSet<CellPos>(plan.Cells.Count);
            int passed = 0;
            foreach (var c in plan.Cells)
            {
                Core.LongWork.Row(ref passed, 1, cancel);
                if (c.Before.HasValue) planned.Add(c.Cell);
            }
            var found = new List<int>();
            for (int i = 0; i < bodies.Count; i++)
            {
                Core.LongWork.Step(cancel);
                if (Reaches(plan, planned, bodies[i].Body, origin, size, cancel)) found.Add(i);
            }
            return found;
        });
        return new(reached.Select(i => (bodies[i].Prop, ctx.World.CellOf(bodies[i].Prop.Position))).ToArray(), certain, why);
    }

    // Whether a body touches a planned cell or a planned object (touching faces count, as in Kiln.Build's own check).
    private static bool Reaches(SchematicSitePlan plan, HashSet<CellPos> planned, WorldAabb body, WorldPosition origin, double size,
        CancellationToken cancel)
    {
        static (double Lo, double Hi) Span(double min, double max, double origin, double size, int low, int count) =>
            (Math.Max(low, Math.Floor((min - origin) / size) - 1), Math.Min((double)low + count - 1, Math.Floor((max - origin) / size) + 1));
        bool Touches(CellPos c) => body.Intersects(new(
            new(origin.X + c.X * size, origin.Y + c.Y * size, origin.Z + c.Z * size),
            new(origin.X + (c.X + 1) * size, origin.Y + (c.Y + 1) * size, origin.Z + (c.Z + 1) * size)));
        var area = plan.Footprint;
        var x = Span(body.Min.X, body.Max.X, origin.X, size, area.X, area.SizeX);
        var y = Span(body.Min.Y, body.Max.Y, origin.Y, size, area.Y, area.SizeY);
        var z = Span(body.Min.Z, body.Max.Z, origin.Z, size, area.Z, area.SizeZ);
        if (x.Lo <= x.Hi && y.Lo <= y.Hi && z.Lo <= z.Hi)
        {
            int passed = 0;
            if ((x.Hi - x.Lo + 1) * (y.Hi - y.Lo + 1) * (z.Hi - z.Lo + 1) > planned.Count)
            {
                foreach (var c in planned)
                {
                    Core.LongWork.Row(ref passed, 1, cancel);
                    if (Touches(c)) return true;
                }
            }
            else
            {
                for (int cz = (int)z.Lo; cz <= (int)z.Hi; cz++)
                for (int cy = (int)y.Lo; cy <= (int)y.Hi; cy++)
                {
                    Core.LongWork.Row(ref passed, (int)(x.Hi - x.Lo) + 1, cancel);
                    for (int cx = (int)x.Lo; cx <= (int)x.Hi; cx++)
                        if (planned.Contains(new(cx, cy, cz)) && Touches(new(cx, cy, cz))) return true;
                }
            }
        }
        foreach (var p in plan.Props) if (body.Intersects(p.Bounds)) return true;
        return false;
    }

    /// <summary>What a plan found and would do, in one word: the plan made when applying must match its preview. (Kiln's own
    /// <see cref="SchematicSitePlan.Id"/> also covers the world's height, which only Kiln.Build knows.) Any thread.</summary>
    internal static string Fingerprint(SchematicSitePlan plan, CancellationToken cancel = default)
    {
        int passed = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var bytes = new MemoryStream();
        using var w = new BinaryWriter(bytes);
        void Cell(CellPos p) { w.Write(p.X); w.Write(p.Y); w.Write(p.Z); }
        void Point(WorldPosition p) { w.Write(p.X); w.Write(p.Y); w.Write(p.Z); }
        void Flush(bool always = false)
        {
            Core.LongWork.Row(ref passed, 1, cancel);
            if (!always && bytes.Length < 1 << 16) return;
            hash.AppendData(bytes.GetBuffer(), 0, (int)bytes.Length);
            bytes.SetLength(0);
        }
        Cell(plan.Box.Min); w.Write(plan.Actor.Value); w.Write(plan.Cells.Count);
        foreach (var c in plan.Cells)
        {
            if (c.Before is not { } before)
            {
                Core.LongWork.Row(ref passed, 1, cancel);
                continue;
            }
            Cell(c.Cell); w.Write((byte)c.Kind); w.Write(before.Raw); w.Write(c.After?.Raw ?? 0);
            Flush();
        }
        w.Write(plan.Columns.Count);
        foreach (var c in plan.Columns) { Cell(c.Floor); Cell(c.End); w.Write(c.Ground?.Raw ?? 0); Flush(); }
        w.Write(plan.Props.Count);
        foreach (var p in plan.Props)
        {
            w.Write(p.Template.ToByteArray()); w.Write(p.ItemId); Point(p.Position); Point(p.Bounds.Min); Point(p.Bounds.Max);
            w.Write(p.Rotation.X); w.Write(p.Rotation.Y); w.Write(p.Rotation.Z); w.Write(p.Rotation.W);
            Flush();
        }
        Flush(always: true);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    internal static (ClipboardSite Site, bool[] Included) ResolveEffectiveSite(ShaperArgs args, CellClipboard clipboard, bool includeTerrain,
        CancellationToken cancel = default)
    {
        var cells = clipboard.Cells;
        var baseInc = clipboard.Included;
        var inc = new bool[baseInc.Length];
        for (int i = 0; i < inc.Length; i++)
        {
            if (i % Core.LongWork.Cells == 0) Core.LongWork.Step(cancel);
            inc[i] = baseInc[i] && (includeTerrain || cells[i].Class != CoreMaterialClass.Terrain);
        }

        CellClipboard evalClip = clipboard;
        if (!includeTerrain)
        {
            var filteredCells = new KilnShaper.Core.Cell[cells.Length];
            for (int i = 0; i < cells.Length; i++)
            {
                if (i % Core.LongWork.Cells == 0) Core.LongWork.Step(cancel);
                filteredCells[i] = inc[i] ? cells[i] : KilnShaper.Core.Cell.Air;
            }
            evalClip = new CellClipboard(clipboard.Bounds.SizeX, clipboard.Bounds.SizeY, clipboard.Bounds.SizeZ, filteredCells, included: inc);
        }

        var site = clipboard.Site;
        bool hasExplicitClear = args.Has(SiteArgs.Clear);
        bool hasExplicitSupport = args.Has(SiteArgs.Support);
        bool hasExplicitDrop = args.Has(SiteArgs.Drop);
        bool hasExplicitMat = args.Has(SiteArgs.Material);
        bool hasExplicitReplace = args.Has(SiteArgs.ReplaceBuildings);

        if (site is null)
        {
            var clearPreset = SiteArgs.ParseClearPreset(args.Get(SiteArgs.Clear), SiteClearancePreset.InteriorAndDoors);
            var supportPreset = SiteArgs.ParseSupportPreset(args.Get(SiteArgs.Support), SiteSupportPreset.FloorPerimeter);
            bool hasSupports = supportPreset != SiteSupportPreset.None;
            int drop = SiteArgs.ParseDrop(args.Get(SiteArgs.Drop), hasSupports ? SiteArgs.DefaultDrop : 0);
            byte fallbackMat = hasSupports ? SiteArgs.InferSupportMaterial(evalClip, cancel) : (byte)0;
            byte mat = SiteArgs.ParseSupportMaterial(args.Get(SiteArgs.Material), fallbackMat);
            bool replaceBuildings = ClipboardArgs.Bool(args, SiteArgs.ReplaceBuildings, false);

            site = ClipboardSite.Empty(evalClip.Bounds)
                .WithClearancePreset(evalClip, clearPreset)
                .WithOptions(evalClip, drop, mat, replaceBuildings)
                .WithSupportPreset(evalClip, supportPreset);
        }
        else
        {
            if (!includeTerrain)
            {
                var clear = site.Clearance.ToArray();
                var supp = site.Supports.ToArray();
                bool trimmed = false;
                for (int i = 0; i < inc.Length; i++)
                {
                    if (i % Core.LongWork.Cells == 0) Core.LongWork.Step(cancel);
                    if (!inc[i] && (clear[i] || supp[i]))
                    {
                        clear[i] = false;
                        supp[i] = false;
                        trimmed = true;
                    }
                }
                if (trimmed)
                    site = ClipboardSite.Create(evalClip, clear, supp, site.MaxDepth, site.SupportMaterial, site.ReplaceBuildings);
            }

            if (hasExplicitClear || hasExplicitSupport || hasExplicitDrop || hasExplicitMat || hasExplicitReplace)
            {
                var supportPreset = hasExplicitSupport
                    ? SiteArgs.ParseSupportPreset(args.Get(SiteArgs.Support), SiteSupportPreset.FloorPerimeter)
                    : (SiteSupportPreset?)null;
                bool turningSupportsOff = supportPreset == SiteSupportPreset.None;
                byte mat = hasExplicitMat
                    ? SiteArgs.ParseSupportMaterial(args.Get(SiteArgs.Material), site.SupportMaterial)
                    : turningSupportsOff ? site.SupportMaterial
                    : site.SupportMaterial != 0 ? site.SupportMaterial : SiteArgs.InferSupportMaterial(evalClip, cancel);
                int drop = hasExplicitDrop
                    ? SiteArgs.ParseDrop(args.Get(SiteArgs.Drop), site.MaxDepth)
                    : turningSupportsOff ? site.MaxDepth
                    : hasExplicitSupport && site.MaxDepth == 0 ? SiteArgs.DefaultDrop : site.MaxDepth;
                bool replace = hasExplicitReplace ? ClipboardArgs.Bool(args, SiteArgs.ReplaceBuildings, site.ReplaceBuildings) : site.ReplaceBuildings;

                if (hasExplicitClear)
                    site = site.WithClearancePreset(evalClip, SiteArgs.ParseClearPreset(args.Get(SiteArgs.Clear), SiteClearancePreset.InteriorAndDoors));
                if (turningSupportsOff)
                {
                    site = site.WithSupportPreset(evalClip, SiteSupportPreset.None)
                        .WithOptions(evalClip, drop, mat, replace);
                }
                else
                {
                    site = site.WithOptions(evalClip, drop, mat, replace);
                    if (supportPreset is { } sp)
                        site = site.WithSupportPreset(evalClip, sp);
                }
            }
        }

        return (site, inc);
    }

    private static Schematic BuildKilnSchematic(CellClipboard clipboard, double cellSize, bool includeProps, CancellationToken cancel)
    {
        var bounds = clipboard.Bounds;
        var srcCells = clipboard.Cells;
        var voxels = new Voxel[srcCells.Length];
        for (int i = 0; i < voxels.Length; i++)
        {
            if (i % Core.LongWork.Cells == 0) Core.LongWork.Step(cancel);
            voxels[i] = srcCells[i].IsAir ? Voxel.Air : new Voxel(srcCells[i].Raw);
        }

        SchematicProp[] props = [];
        if (includeProps && clipboard.Props.Length > 0)
        {
            var srcProps = clipboard.Props;
            props = new SchematicProp[srcProps.Length];
            for (int i = 0; i < srcProps.Length; i++)
            {
                if (i % Core.LongWork.SlowCells == 0) Core.LongWork.Step(cancel);
                var p = srcProps[i];
                // Always uint.MaxValue so copied props never refund items on dismantle.
                props[i] = new SchematicProp(p.Template, "", p.Position * (float)cellSize, ClipboardProps.Rotation(p), uint.MaxValue);
            }
        }
        return new Schematic(bounds.SizeX, bounds.SizeY, bounds.SizeZ, voxels, props, anchor: new CellPos(0, 0, 0), cellSize: cellSize);
    }

    /// <summary>Each object's room in metres from the clipboard's low corner: its measured body, else its template's room
    /// (<paramref name="rooms"/>) turned with it; null when one isn't known.</summary>
    private static WorldAabb[]? BuildPropBounds(CellClipboard clipboard, double cellSize, bool includeProps,
        IReadOnlyDictionary<Guid, (Vector3 Min, Vector3 Max)> rooms, CancellationToken cancel)
    {
        if (!includeProps || clipboard.Props.Length == 0) return null;
        var stored = clipboard.PropBounds is { } bodies && bodies.Count == clipboard.Props.Length ? bodies : null;

        var result = new WorldAabb[clipboard.Props.Length];
        for (int i = 0; i < result.Length; i++)
        {
            if (i % Core.LongWork.SlowCells == 0) Core.LongWork.Step(cancel);
            var p = clipboard.Props[i];
            var origin = p.Position * (float)cellSize;
            SitePropBounds b;
            if (stored is not null) b = stored[i];
            else if (rooms.TryGetValue(p.Template, out var room)) b = Turned(room, origin, ClipboardProps.Rotation(p));
            else return null;
            b = b.ExpandedToInclude(origin.X, origin.Y, origin.Z);
            // Ensure strictly positive volume even for degenerate point boxes.
            const double eps = 1e-4;
            double maxX = b.MaxX > b.MinX ? b.MaxX : b.MinX + eps;
            double maxY = b.MaxY > b.MinY ? b.MaxY : b.MinY + eps;
            double maxZ = b.MaxZ > b.MinZ ? b.MaxZ : b.MinZ + eps;
            result[i] = new WorldAabb(new(b.MinX, b.MinY, b.MinZ), new(maxX, maxY, maxZ));
        }
        return result;
    }

    private static SitePropBounds Turned((Vector3 Min, Vector3 Max) room, Vector3 origin, Quaternion rotation)
    {
        var (lo, hi) = (new Vector3(float.PositiveInfinity), new Vector3(float.NegativeInfinity));
        for (int i = 0; i < 8; i++)
        {
            var corner = Vector3.Transform(new((i & 1) == 0 ? room.Min.X : room.Max.X, (i & 2) == 0 ? room.Min.Y : room.Max.Y, (i & 4) == 0 ? room.Min.Z : room.Max.Z), rotation);
            (lo, hi) = (Vector3.Min(lo, corner), Vector3.Max(hi, corner));
        }
        return new(origin.X + lo.X, origin.Y + lo.Y, origin.Z + lo.Z, origin.X + hi.X, origin.Y + hi.Y, origin.Z + hi.Z);
    }

    // How much a cell holds: a block fills it, ground as much as its fill says (Kiln's own site check reads them the same way).
    private static int Amount(Voxel? cell) => cell is not { } v ? 0 : v.IsBuilding ? byte.MaxValue : v.Fill;

    // How much a site's write finds in its cell and leaves there, or null when nobody knows what was there. A block's material without a
    // fill may be an unpainted block, or air beside one.
    private static (int Before, int After)? Amounts(SiteCell write) =>
        write.Before is not { } before || before is { IsBuilding: true, IsAir: true } ? null : (Amount(before), Amount(write.After));

    private static string? AuthorizePlan(OperationContext ctx, SchematicSitePlan plan, IPropWorld props, SiteBodies? bodies, AuthDiagnostics diag, bool checkStock)
    {
        HashSet<(int X, int Z)>? sinking = null;
        if (ctx.Grant.MaxCells > 0 && plan.Writes.Count > ctx.Grant.MaxCells)
        {
            diag.Code = RefusalCode.TooLarge;
            return ShaperLocale.In(ctx.Language, "errors.too_many_cells", plan.Writes.Count, ctx.Grant.MaxCells);
        }
        if (AreaObjects.OverLimit(ctx, plan.Props.Count) is { } tooManyProps)
        {
            diag.Code = tooManyProps.Code;
            return tooManyProps.Text;
        }
        if (ctx.Services is { } services && !plan.Footprint.IsEmpty)
        {
            // The pipeline's own checks and words for the area with its supports. They look for protected objects only when there
            // is one to name, so a preview measures the objects no more than it must.
            var denied = Denied(OperationTraits.Edits);
            if (denied is null && services.Guard.ZoneDenying(ctx.Caller.Player, plan.Footprint, null, ctx.Language) is { } zone)
                // Kiln's site placement respects every zone, whoever asks: an admin isn't told to include it.
                denied = ctx.Grant.Admin ? Elsewhere(zone)
                    : Denied(OperationTraits.Edits | OperationTraits.Destructive);
            if (denied is null && !ctx.Edit.IncludeProtected)
            {
                var measured = bodies?.Known(plan);
                var guarded = services.Guard.ProtectedIn(OnTop.WithTop(plan.Footprint), ctx.Language, measured)
                    .Where(o => o.Entity.IsNone || OnTop.Below(o, plan.Footprint, ctx.World) is not { } under || Takes(under)).ToArray();
                diag.GuardedObjects.AddRange(guarded);
                if (guarded.Length > 0)
                    denied = ctx.Grant.Admin && !ctx.Caller.FromCommand // the card has no switch for it while the copy is fitted
                        ? Elsewhere(guarded.Length == 1 ? guarded[0].Name : ShaperLocale.In(ctx.Language, "errors.protected.and_more", guarded[0].Name, guarded.Length - 1))
                        : Denied(OperationTraits.Edits | OperationTraits.Destructive, measured);
            }
            if (denied is not null)
            {
                diag.Code = denied.Code;
                return denied.Text;
            }
        }

        // What an admin can do about it: another place, or a paste that isn't fitted to the ground.
        OperationOutcome Elsewhere(string what) => OperationOutcome.Refused(RefusalCode.Protected, ctx.Caller.FromCommand
            ? ShaperLocale.In(ctx.Language, "site.errors.protected_admin_typed", what) : ShaperLocale.In(ctx.Language, "site.errors.protected_admin", what));

        OperationOutcome? Denied(OperationTraits kind, IReadOnlyList<Kiln.PropGeometry>? measured = null) =>
            ctx.AreaCheck?.Invoke(new OperationFootprint(plan.Footprint, plan.Writes.Count) { Bodies = measured, Takes = Takes }, kind, ctx.Request.Flags);

        // Whether the site takes something out of these cells of its top layer. Only asked when something protected stands on them; the
        // writes are looked through once, however many objects ask.
        bool Takes(CellBox under)
        {
            sinking ??= [.. plan.Writes.Where(w => w.Cell.Y == plan.Footprint.End.Y - 1 && (w.Before is null || OnTop.Sinks(Amount(w.Before), Amount(w.After))))
                .Select(w => (w.Cell.X, w.Cell.Z))];
            for (int z = under.Z; z < under.End.Z; z++)
            for (int x = under.X; x < under.End.X; x++)
                if (sinking.Contains((x, z))) return true;
            return false;
        }

        bool allowLoot = ctx.Services?.Settings.AllowPastedChestLoot == true;
        foreach (var sp in plan.Props)
        {
            var template = props.Catalogue.ResolveObject(sp.Template);
            if (template is null)
            {
                diag.Code = RefusalCode.WorldRefused;
                return ShaperLocale.In(ctx.Language, "ops.clipboard.unplaceable") + AreaObjects.LeaveOutLine(ctx);
            }
            if (PastedChestLoot.Applies(template.Name, allowLoot) && !props.LootChestsAvailable)
            {
                diag.Code = RefusalCode.Unavailable;
                return ShaperLocale.In(ctx.Language, "props.failed.empty_copy");
            }
            if (props.MayChange(ctx.Caller.Player, sp.Position, removal: false) is { Ok: false } no)
            {
                diag.Code = RefusalCode.WorldRefused;
                return no.TextIn(ctx.Language);
            }
        }

        if (checkStock && MaterialCostGate.IsActive(ctx))
        {
            var eval = MaterialCostGate.Evaluate(ctx, MaterialCountsOf(plan), plan.Footprint);
            if (eval.Error is not null)
            {
                diag.Code = RefusalCode.InsufficientMaterials;
                return eval.Error;
            }
            if (!eval.Ok)
            {
                diag.Code = RefusalCode.InsufficientMaterials;
                var dummy = new ShaperArgs();
                return MaterialCostGate.PreviewNote(ctx, eval, dummy).Trim();
            }
        }

        return null;
    }

    private static async Task<OperationOutcome> BuildPreviewOutcomeAsync(
        OperationContext ctx,
        string opId,
        ShaperSitePlan evaluated,
        int configuredMaxDepth,
        Dictionary<byte, long> materialCounts,
        MaterialEvaluation costEval,
        IPropWorld props,
        InTheWay inTheWay,
        AuthDiagnostics diag,
        long sourceRevision,
        string propNote)
    {
        var plan = evaluated.Plan;
        var conflicts = evaluated.AllConflicts;
        bool blocked = !evaluated.Ok || (!costEval.Free && (!costEval.Ok || costEval.Error is not null));

        // Gather props-at-risk diagnostics from conflicts, guarded objects and collider overlap.
        var riskNames = new List<string>();
        var riskCells = new List<CellPos>();
        var seenEntities = new HashSet<uint>();
        // Where the area itself is refused, what stands there is told only as far as the refusal's words tell it.
        bool told = diag.Code is not (RefusalCode.Base or RefusalCode.OutsideOwnBases or RefusalCode.Protected);
        bool Tell(WorldPosition where) => told || RequestPipeline.MayName(ctx, where);
        foreach (var c in conflicts)
        {
            if (!c.Prop.IsNone && (c.Cell is not { } at || Tell(ctx.World.CornerOf(at))) && seenEntities.Add(c.Prop.Value))
            {
                riskNames.Add(c.DisplayName);
                if (c.Cell is { } cc) riskCells.Add(cc);
            }
        }
        foreach (var g in diag.GuardedObjects)
        {
            if (g.Entity.IsNone || Tell(g.Position) && seenEntities.Add(g.Entity.Value))
            {
                riskNames.Add(g.Name);
                riskCells.Add(ctx.World.CellOf(g.Position));
            }
        }
        foreach (var (prop, cell) in inTheWay.Objects)
        {
            if (!Tell(prop.Position) || !seenEntities.Add(prop.Entity.Value)) continue;
            riskNames.Add(ObjectAt(ctx, props, prop, cell));
            riskCells.Add(cell);
        }

        // Gather unsupported column diagnostics.
        var unsupportedCols = plan.Columns.Where(c => !c.Supported).ToArray();
        int deepest = plan.Columns.Count > 0 ? plan.Columns.Max(c => c.Depth) : 0;
        string unsupportedNote = unsupportedCols.Length == 0
            ? ""
            : ShaperLocale.In(ctx.Language, "site.preview.unsupported_span", unsupportedCols.Length, configuredMaxDepth);

        // Send 4-layer colored K3 surface preview (Added=green, Removed=red, Repainted=blue supports, Touched=yellow blocked).
        var (faces, markers) = await SendSitePreviewFacesAsync(ctx, plan, conflicts, unsupportedCols, riskCells);

        // Assemble bounded result metadata.
        var data = new ShaperArgs()
            .Set(SiteArgs.ResultMode, 1)
            .Set(SiteArgs.ResultOk, blocked ? 0 : 1)
            .Set(SiteArgs.ResultBlocked, blocked ? 1 : 0)
            .Set(SiteArgs.ResultPlanId, plan.Id)
            .Set(SiteArgs.ResultFootprint, $"{plan.Footprint.SizeX},{plan.Footprint.SizeY},{plan.Footprint.SizeZ}")
            .Set(SiteArgs.ResultOrigin, ShaperArgs.FormatCell(plan.Footprint.Min))
            .Set(SiteArgs.ResultAddWrites, plan.StructuralWrites)
            .Set(SiteArgs.ResultClearWrites, plan.ClearanceWrites)
            .Set(SiteArgs.ResultSupportWrites, plan.SupportWrites)
            .Set(SiteArgs.ResultUntouchedAir, plan.UntouchedAir)
            .Set(SiteArgs.ResultProps, plan.Props.Count)
            .Set(SiteArgs.ResultDeepest, deepest)
            .Set(SiteArgs.ResultUnsupported, unsupportedCols.Length)
            .Set(SiteArgs.ResultPropsRisk, riskNames.Count)
            .Set("faces", faces);

        string bill = FormatMaterialBill(ctx, materialCounts);
        if (bill.Length > 0) data.Set(SiteArgs.ResultBill, ClipText(bill, 1024));
        if (unsupportedNote.Length > 0) data.Set(SiteArgs.ResultUnsupportedNote, ClipText(unsupportedNote, 1024));
        if (riskNames.Count > 0)
            data.Set(SiteArgs.ResultPropsRiskNote, ClipText(string.Join("; ", riskNames.Take(3)), 1024));

        string costNote = MaterialCostGate.IsActive(ctx) ? MaterialCostGate.PreviewNote(ctx, costEval, data) : "";

        if (markers.Length > 0) data.Set(SiteArgs.ResultMarkers, markers);

        if (!plan.Footprint.IsEmpty)
            PreviewMarkers.Box(plan.Footprint, ctx.World, ShaperLocale.In(ctx.Language, "site.preview.box_label"), data);

        if (blocked)
        {
            string refusalCode = conflicts.Count > 0 ? conflicts[0].Code : "Cost";
            string refusalReason = ClipText(conflicts.Count > 0
                ? conflicts[0].DisplayName
                : (costEval.Error ?? costNote.Trim()), 1024);
            data.Set(SiteArgs.ResultRefusalCode, refusalCode);
            data.Set(SiteArgs.ResultRefusal, refusalReason);
            // Explicitly NO preview.token when blocked!
            return OperationOutcome.Done(
                ShaperLocale.In(ctx.Language, "site.preview.blocked_summary", refusalReason),
                data: data);
        }

        string token = Guid.NewGuid().ToString("N"), fingerprint = await ctx.OffTick("shaper.site.compare", cancel => Fingerprint(plan, cancel));
        ctx.Cancel.ThrowIfCancellationRequested(); // replaced meanwhile: the plan kept is the newer preview's
        ctx.State.Extra[SavedKey] = new SavedSitePreview(
            token,
            opId,
            Arguments(ctx.Args),
            ctx.Request.Flags & ~RequestFlags.Preview,
            ctx.Request.Seed,
            SelectionKey(ctx),
            Environment.TickCount64 + 30_000,
            sourceRevision,
            fingerprint,
            plan.Footprint,
            plan.Bounds,
            plan.Writes.Count);
        data.Set("preview.token", token);

        string ready = ShaperLocale.In(ctx.Language, "site.preview.ready_summary",
            plan.StructuralWrites, plan.ClearanceWrites, plan.SupportWrites, plan.Props.Count) + propNote + costNote;
        return OperationOutcome.Done(ready, data: data);
    }

    private static string ClipText(string text, int maxChars) =>
        text.Length <= maxChars ? text : text[..(maxChars - 1)] + "…";

    private static async Task<(int Faces, string Markers)> SendSitePreviewFacesAsync(
        OperationContext ctx,
        SchematicSitePlan plan,
        IReadOnlyList<SiteConflict> conflicts,
        IReadOnlyList<SiteColumn> unsupportedCols,
        IReadOnlyList<CellPos> riskCells)
    {
        int budget = Math.Clamp(ctx.Services?.Settings.PreviewFaces ?? Preview.SurfacePreview.FaceLimit, 100, Preview.SurfacePreview.FaceLimit);
        double cellSize = ctx.World.CellSize;
        var origin = ctx.World.Origin;
        uint reqId = ctx.Request.Id;

        var (batch, markers) = await ctx.OffTickTwice("shaper.site.preview", cancel =>
        {
            var byKind = new Dictionary<PreviewKind, Dictionary<CellPos, (byte Material, BuildBlockKind Kind)>>();
            void Put(PreviewKind k, CellPos c, Voxel v)
            {
                // Its full size at once: a map that grows moves everything it holds in one go.
                if (!byKind.TryGetValue(k, out var map))
                    byKind[k] = map = new(k switch
                    {
                        PreviewKind.Added => plan.StructuralWrites,
                        PreviewKind.Removed => plan.ClearanceWrites,
                        PreviewKind.Repainted => plan.SupportWrites,
                        _ => 0,
                    });
                byte mat = v.Material == 0 ? (byte)128 : v.Material;
                map[c] = (mat, mat >= 128 ? BuildBlockKind.Building : BuildBlockKind.Terrain);
            }

            int passed = 0;
            foreach (var w in plan.Writes)
            {
                Core.LongWork.Row(ref passed, 1, cancel);
                switch (w.Kind)
                {
                    case SiteCellKind.Structure: Put(PreviewKind.Added, w.Cell, w.After!.Value); break;
                    case SiteCellKind.Clearance: Put(PreviewKind.Removed, w.Cell, w.Before ?? Voxel.Of(128)); break;
                    case SiteCellKind.Support: Put(PreviewKind.Repainted, w.Cell, w.After!.Value); break;
                }
            }
            foreach (var c in conflicts)
            {
                Core.LongWork.Row(ref passed, 1, cancel);
                if (c.Cell is { } cc) Put(PreviewKind.Touched, cc, Voxel.Of(128));
            }
            foreach (var u in unsupportedCols)
            {
                Core.LongWork.Row(ref passed, 1, cancel);
                Put(PreviewKind.Touched, u.Floor, Voxel.Of(128));
                Put(PreviewKind.Touched, u.End, Voxel.Of(128));
            }
            foreach (var rc in riskCells)
                Put(PreviewKind.Touched, rc, Voxel.Of(128));

            var rawFaces = new Dictionary<PreviewKind, List<BuildSurfaceFace>>();
            CellPos[] dirs = [new(-1, 0, 0), new(1, 0, 0), new(0, -1, 0), new(0, 1, 0), new(0, 0, -1), new(0, 0, 1)];
            foreach (var (kind, map) in byKind)
            {
                var list = new List<BuildSurfaceFace>();
                var cells = new List<(CellPos Cell, byte Material, BuildBlockKind Kind)>(map.Count);
                foreach (var (cell, (mat, bkind)) in map)
                {
                    Core.LongWork.Row(ref passed, 1, cancel);
                    cells.Add((cell, mat, bkind));
                }
                Core.LongWork.Sort(cells, (a, b) => (a.Cell.Z, a.Cell.Y, a.Cell.X).CompareTo((b.Cell.Z, b.Cell.Y, b.Cell.X)), cancel);
                foreach (var (cell, mat, bkind) in cells)
                {
                    Core.LongWork.Row(ref passed, 1, cancel, Core.LongWork.SlowCells);
                    for (int d = 0; d < 6; d++)
                    {
                        var nb = new CellPos(cell.X + dirs[d].X, cell.Y + dirs[d].Y, cell.Z + dirs[d].Z);
                        if (map.ContainsKey(nb)) continue;
                        list.Add(new BuildSurfaceFace(cell, (BuildFaceDirection)d, mat, bkind));
                    }
                }
                if (list.Count > 0) rawFaces[kind] = list;
            }

            var thinned = ProposedSurface.Thin(rawFaces, budget);
            return (ProposedSurface.Build(thinned, reqId, cellSize, origin, touched: false),
                EncodeOverlayMarkers(plan, conflicts, unsupportedCols, riskCells, cancel));
        });

        return (ProposedSurface.Send(ctx, batch), markers);
    }

    private static string EncodeOverlayMarkers(
        SchematicSitePlan plan,
        IReadOnlyList<SiteConflict> conflicts,
        IReadOnlyList<SiteColumn> unsupportedCols,
        IReadOnlyList<CellPos> riskCells,
        CancellationToken cancel)
    {
        var sb = new StringBuilder();
        int count = 0;
        bool TryAppend(string item, int reserve = 0)
        {
            if (count + reserve >= MaxWireMarkers) return false;
            int need = item.Length + (sb.Length > 0 ? 1 : 0);
            if (sb.Length + need > MaxWireMarkersChars) return false;
            if (sb.Length > 0) sb.Append(';');
            sb.Append(item);
            count++;
            return true;
        }

        // The first of a kind; an empty one when there is none.
        SiteCell First(IReadOnlyList<SiteCell> cells, SiteCellKind kind)
        {
            for (int i = 0; i < cells.Count; i++)
            {
                if (i % Core.LongWork.Cells == 0) Core.LongWork.Step(cancel);
                if (cells[i].Kind == kind) return cells[i];
            }
            return default;
        }

        // Precompute representative clearance & addition anchors so they are never starved by blocked/support lists.
        string? clearMarker = null;
        var clearWrite = First(plan.Writes, SiteCellKind.Clearance);
        if (clearWrite.Changes)
            clearMarker = $"C:{clearWrite.Cell.X},{clearWrite.Cell.Y},{clearWrite.Cell.Z}";
        else
        {
            var clearCell = First(plan.Cells, SiteCellKind.Clearance);
            if (clearCell.Kind == SiteCellKind.Clearance)
                clearMarker = $"C:{clearCell.Cell.X},{clearCell.Cell.Y},{clearCell.Cell.Z}";
        }
        string? addMarker = null;
        var addWrite = First(plan.Writes, SiteCellKind.Structure);
        if (addWrite.Changes)
            addMarker = $"A:{addWrite.Cell.X},{addWrite.Cell.Y},{addWrite.Cell.Z}";
        int anchorSlots = (clearMarker is not null ? 1 : 0) + (addMarker is not null ? 1 : 0);

        // Priority 1: blocked conflict cells & props at risk (most urgent for builder visibility)
        var seenBlocked = new HashSet<CellPos>();
        foreach (var rc in riskCells)
            if (seenBlocked.Add(rc) && !TryAppend($"P:{rc.X},{rc.Y},{rc.Z}", anchorSlots)) break;
        foreach (var c in conflicts)
            if (c.Cell is { } cc && seenBlocked.Add(cc) && !TryAppend($"B:{cc.X},{cc.Y},{cc.Z}", anchorSlots)) break;
        foreach (var u in unsupportedCols)
            if (seenBlocked.Add(u.End) && !TryAppend($"B:{u.End.X},{u.End.Y},{u.End.Z}", anchorSlots)) break;

        // Priority 2: representative clearance & addition anchors (always preserved for non-color distinction)
        if (clearMarker is not null) TryAppend(clearMarker);
        if (addMarker is not null) TryAppend(addMarker);

        // Priority 3: supported columns only (never unsupported cliff columns), deepest first
        var supported = new List<(int Index, int Depth)>();
        for (int i = 0; i < plan.Columns.Count; i++)
        {
            if (i % Core.LongWork.Cells == 0) Core.LongWork.Step(cancel);
            if (plan.Columns[i] is { Supported: true, Depth: > 0 and var depth }) supported.Add((i, depth));
        }
        Core.LongWork.Sort(supported, (a, b) => a.Depth != b.Depth ? b.Depth.CompareTo(a.Depth) : a.Index.CompareTo(b.Index), cancel);
        foreach (var (index, _) in supported)
        {
            var col = plan.Columns[index];
            if (!TryAppend($"S:{col.Floor.X},{col.Floor.Y},{col.Floor.Z},{col.End.Y},{col.Depth}"))
                break;
        }

        return sb.ToString();
    }

    private static Dictionary<byte, long> MaterialCountsOf(SchematicSitePlan plan)
    {
        var counts = new Dictionary<byte, long>(plan.Materials.Count);
        foreach (var (mat, n) in plan.Materials)
            if (mat != 0 && n > 0) counts[mat] = n;
        return counts;
    }

    /// <summary>What a material is called where items are listed: its block's name, else the material's own.</summary>
    internal static string PlacedName(OperationContext ctx, byte material) =>
        ctx.Services?.Materials.TryResolveItem(material, ctx.Language, out var item, out var name) == true && !string.IsNullOrWhiteSpace(name)
            ? ctx.Named(name, item) : ctx.MaterialName(material);

    private static string FormatMaterialBill(OperationContext ctx, IReadOnlyDictionary<byte, long> counts)
    {
        if (counts.Count == 0) return "";
        var items = new List<string>();
        foreach (var (mat, count) in counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).Take(5))
        {
            items.Add(ShaperLocale.In(ctx.Language, "ops.cost.item_count", PlacedName(ctx, mat), count));
        }
        string list = string.Join(", ", items);
        if (counts.Count > 5)
            list += " " + ShaperLocale.In(ctx.Language, "ops.cost.more", counts.Count - 5);
        return list;
    }

    private static async Task<string> RefundForFailedApplyAsync(OperationContext ctx, MaterialPayment payment, SchematicSiteResult applied)
    {
        if (!payment.Paid) return "";
        if (applied.Applied.Count == 0 && applied.Props.Count == 0 && applied.Unverified.Count == 0)
            return await MaterialCostGate.RefundUnusedAsync(ctx, payment, rolledBack: true, cellsChanged: 0);
        if (applied.Unverified.Count > 0)
            return ""; // Uncertain readback: do not risk duplicating items.
        var written = new Dictionary<byte, long>();
        foreach (var c in applied.Applied)
        {
            // Unpainted building blocks have Fill == 0 (so Voxel.IsAir is true even though IsBuilding is true).
            if (c.Kind == SiteCellKind.Clearance || c.After is not { } after || (!after.IsBuilding && after.IsAir) || after.Material == 0) continue;
            written[after.Material] = written.GetValueOrDefault(after.Material) + 1;
        }
        return await MaterialCostGate.RefundUnusedAsync(ctx, payment, rolledBack: false, cellsChanged: applied.Applied.Count, writtenCells: written);
    }

    private static string FormatApplyFailure(OperationContext ctx, SchematicSiteResult applied, string? why)
    {
        string reason = why ?? ShaperLocale.In(ctx.Language, "site.errors.apply_failed");
        if (applied.Applied.Count == 0 && applied.Props.Count == 0 && applied.Unverified.Count == 0)
            return reason;
        bool undo = KernelOperation.UndoWorks(ctx);
        if (applied.Unverified.Count > 0)
            return undo ? ShaperLocale.In(ctx.Language, "site.errors.apply_unverified", reason, applied.Unverified.Count)
                : ShaperLocale.In(ctx.Language, "site.errors.apply_unverified_no_undo", reason, applied.Unverified.Count);
        return undo ? ShaperLocale.In(ctx.Language, "site.errors.apply_partial", reason, applied.Applied.Count, applied.Props.Count)
            : ShaperLocale.In(ctx.Language, "site.errors.apply_partial_no_undo", reason, applied.Applied.Count, applied.Props.Count);
    }

    private static OperationOutcome RefusalFromConflict(OperationContext ctx, SiteConflict conflict, AuthDiagnostics diag) =>
        OperationOutcome.Refused(RefusalCodeFor(conflict.Code, diag), conflict.DisplayName);

    private static RefusalCode RefusalCodeFor(string? conflictCode, AuthDiagnostics diag) => conflictCode switch
    {
        "Denied" when diag.Code is { } c => c,
        "Protected" => RefusalCode.Protected,
        "Cost" or "Size" => RefusalCode.TooLarge,
        "Mask" or "Options" or "Grid" or "Anchor" or "Material" or "PropBounds" => RefusalCode.BadArguments,
        "Unloaded" or "Session" or "Unavailable" => RefusalCode.Unavailable,
        "Busy" => RefusalCode.Busy,
        _ => RefusalCode.WorldRefused,
    };

    private static SavedSitePreview ValidateSavedToken(OperationContext ctx, string opId, string token, long sourceRevision)
    {
        if (ctx.State.Extra.GetValueOrDefault(SavedKey) is not SavedSitePreview saved ||
            saved.Token != token || saved.Op != opId ||
            saved.Expires < Environment.TickCount64 ||
            saved.Seed != ctx.Request.Seed ||
            saved.Flags != (ctx.Request.Flags & ~RequestFlags.Preview) ||
            saved.Selection != SelectionKey(ctx) ||
            !saved.Args.SequenceEqual(Arguments(ctx.Args)))
            throw new TextArgumentException(TextRef.Of("ops.clipboard.preview_expired"));
        if (saved.SourceRevision != sourceRevision)
            throw new TextArgumentException(TextRef.Of("ops.clipboard.preview_clipboard_changed"));
        return saved;
    }

    private static KeyValuePair<string, string>[] Arguments(ShaperArgs args) =>
        args.Items.Where(p => p.Key != "preview.token").OrderBy(p => p.Key, StringComparer.Ordinal).ToArray();

    private static string SelectionKey(OperationContext ctx) =>
        ctx.Request.Selection?.ToString() ?? $"held:{ctx.State.Revision}";

    private sealed class AuthDiagnostics
    {
        public RefusalCode? Code { get; set; }
        public List<GuardedObject> GuardedObjects { get; } = [];
    }
}
