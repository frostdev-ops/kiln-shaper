using System.Globalization;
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
        string PlanId,
        CellBox Footprint,
        CellBox Bounds);

    /// <summary>Computes the conservative footprint for site placement. During Preview, returns cell count without
    /// a bounding box so <see cref="RequestPipeline"/> still enforces grants/limits/world availability while allowing
    /// <see cref="RunAsync"/> to produce a rich blocked preview overlay and exact refusal reason. During Apply,
    /// returns the full checked box so pipeline base/protected/kept-area guards and <see cref="SchematicSiteOptions.Authorize"/>
    /// both run authoritatively.</summary>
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
            int drop = SiteArgs.ParseDrop(ctx.Args.Get(SiteArgs.Drop), clipboard?.Site?.MaxDepth ?? SiteArgs.DefaultDrop);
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
                return new OperationFootprint(saved.Footprint, saved.Footprint.Count);
            }

            if (AreaObjects.OverLimit(ctx, includeProps ? sourceProps : 0) is { } overProps)
            {
                refusal = overProps;
                return OperationFootprint.None;
            }

            var at = ClipboardArgs.Target(ctx, offset);
            int sx = turns % 2 == 0 ? size.SizeX : size.SizeZ;
            int sz = turns % 2 == 0 ? size.SizeZ : size.SizeX;
            int minY = Math.Max(0, at.Y - drop);
            int totalY = checked(at.Y + size.SizeY - minY);
            var conservative = new CellBox(at.X, minY, at.Z, sx, totalY, sz);
            ClipboardArgs.CheckBox(conservative);

            // On preview only, omit Box so blocked sites (cellar chest, protected boundary, cliff) still return a
            // full 3D blocked overlay & panel readout instead of a bare data-less refusal. Apply always passes Box.
            return ctx.PreviewOnly
                ? new OperationFootprint(null, conservative.Count)
                : new OperationFootprint(conservative, conservative.Count);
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
        var at = ClipboardArgs.Target(ctx, offset);

        if (includeProps && clipboard.Props.Length > 0)
        {
            foreach (var p in clipboard.Props)
            {
                if (!PropScales.IsNormal(p.Scale))
                    return OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "site.errors.scaled_props_unsupported"));
                if (props.Catalogue.ResolveObject(p.Template) is null)
                    return OperationOutcome.Refused(RefusalCode.WorldRefused, ShaperLocale.In(ctx.Language, "ops.clipboard.unplaceable"));
            }
        }

        var (effectiveSite, includedMask) = ResolveEffectiveSite(ctx, clipboard, includeTerrain);
        var schematic = BuildKilnSchematic(clipboard, ctx.World.CellSize, includeProps);
        var propBounds = BuildPropBounds(clipboard, ctx.World.CellSize, includeProps);

        // Compute anchor offset so Box.Min always lands at 'at' for all quarter turns 0..3.
        var turnOffset = turns switch
        {
            1 => new CellPos(0, 0, schematic.SizeX - 1),
            2 => new CellPos(schematic.SizeX - 1, 0, schematic.SizeZ - 1),
            3 => new CellPos(schematic.SizeZ - 1, 0, 0),
            _ => default,
        };

        var authDiagnostics = new AuthDiagnostics();
        bool paymentCharged = false;
        var options = new SchematicSiteOptions
        {
            Included = includedMask,
            Clearance = effectiveSite.Clearance.ToArray(),
            Supports = effectiveSite.Supports.ToArray(),
            MaxDepth = effectiveSite.MaxDepth,
            SupportMaterial = effectiveSite.SupportMaterial,
            Rotation = turns,
            Offset = turnOffset,
            Props = includeProps && schematic.Props.Count > 0,
            PropBounds = propBounds,
            MaxWrites = ctx.Grant.MaxCells > 0 ? (int)Math.Min(int.MaxValue, ctx.Grant.MaxCells) : int.MaxValue,
            MaxProps = PropLimits.MaxPerEdit(ctx) is > 0 and var maxProps ? maxProps : int.MaxValue,
            ReplaceBuildings = effectiveSite.ReplaceBuildings,
            InBases = ctx.Grant.Admin || ctx.Grant.Bases,
            Actor = ctx.Caller.Player,
            PolicyId = PolicyId,
            Authorize = plan => AuthorizePlan(ctx, plan, props, authDiagnostics, checkStock: !paymentCharged),
        };

        var evaluated = await siteWorld.PlanSiteAsync(schematic, at, options, ctx.Cancel);
        ctx.Cancel.ThrowIfCancellationRequested();

        var materialCounts = MaterialCountsOf(evaluated.Plan);
        var costEval = MaterialCostGate.Evaluate(ctx, materialCounts, evaluated.Plan.Footprint);

        if (ctx.PreviewOnly)
            return await BuildPreviewOutcomeAsync(ctx, opId, evaluated, materialCounts, costEval, props, authDiagnostics, sourceRevision, propNote);

        // Apply path: fail closed on any conflict, stale preview Plan.Id mismatch, or survival cost failure.
        if (!evaluated.Ok)
            return RefusalFromConflict(ctx, evaluated.AllConflicts[0], authDiagnostics);

        if (confirmed is not null && !string.Equals(evaluated.Plan.Id, confirmed.PlanId, StringComparison.Ordinal))
            return OperationOutcome.Refused(RefusalCode.WorldRefused, ShaperLocale.In(ctx.Language, "site.errors.preview_stale"));

        if (evaluated.Plan.Writes.Count == 0 && evaluated.Plan.Props.Count == 0)
            return OperationOutcome.Done(ShaperLocale.In(ctx.Language, "ops.clipboard.nothing_needed") + propNote);

        var (payment, costRefusal) = await MaterialCostGate.ChargeAsync(ctx, materialCounts, evaluated.Plan.Footprint);
        if (costRefusal is not null)
            return costRefusal;
        paymentCharged = true;

        SchematicSiteResult applied;
        try
        {
            applied = await siteWorld.ApplySiteAsync(evaluated, ctx.Cancel);
        }
        catch
        {
            await payment!.RefundAsync();
            throw;
        }

        if (!applied.Ok)
        {
            string refundNote = await RefundForFailedApplyAsync(ctx, payment!, applied);
            var code = RefusalCodeFor(applied.Conflict?.Code, authDiagnostics);
            string reason = FormatApplyFailure(ctx, applied) + refundNote;
            return OperationOutcome.Refused(code, reason);
        }

        // Suppress random loot on any pasted world loot chests; roll back the single site journal entry on failure.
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
                string refundNote = await MaterialCostGate.RefundUnusedAsync(ctx, payment!, putBack, putBack ? 0 : applied.Applied.Count);
                string backNote = putBack ? ShaperLocale.In(ctx.Language, "ops.kernel.put_back") : ShaperLocale.In(ctx.Language, "ops.kernel.changes_remain");
                return OperationOutcome.Refused(RefusalCode.WorldRefused,
                    ShaperLocale.In(ctx.Language, "props.failed.empty_copy") + " " + backNote + refundNote);
            }
        }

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

    private static (ClipboardSite Site, bool[] Included) ResolveEffectiveSite(OperationContext ctx, CellClipboard clipboard, bool includeTerrain)
    {
        var cells = clipboard.Cells;
        var baseInc = clipboard.Included;
        var inc = new bool[baseInc.Length];
        for (int i = 0; i < inc.Length; i++)
            inc[i] = baseInc[i] && (includeTerrain || cells[i].Class != CoreMaterialClass.Terrain);

        var site = clipboard.Site;
        bool hasExplicitClear = ctx.Args.Has(SiteArgs.Clear);
        bool hasExplicitSupport = ctx.Args.Has(SiteArgs.Support);
        bool hasExplicitDrop = ctx.Args.Has(SiteArgs.Drop);
        bool hasExplicitMat = ctx.Args.Has(SiteArgs.Material);
        bool hasExplicitReplace = ctx.Args.Has(SiteArgs.ReplaceBuildings);

        if (site is null)
        {
            byte mat = SiteArgs.ParseSupportMaterial(ctx.Args.Get(SiteArgs.Material), SiteArgs.InferSupportMaterial(clipboard));
            int drop = SiteArgs.ParseDrop(ctx.Args.Get(SiteArgs.Drop), SiteArgs.DefaultDrop);
            bool replaceBuildings = ClipboardArgs.Bool(ctx.Args, SiteArgs.ReplaceBuildings, false);
            var clearPreset = SiteArgs.ParseClearPreset(ctx.Args.Get(SiteArgs.Clear), SiteClearancePreset.InteriorAndDoors);
            var supportPreset = SiteArgs.ParseSupportPreset(ctx.Args.Get(SiteArgs.Support), SiteSupportPreset.FloorPerimeter);

            site = ClipboardSite.Empty(clipboard.Bounds)
                .WithClearancePreset(clipboard, clearPreset)
                .WithOptions(clipboard, drop, mat, replaceBuildings)
                .WithSupportPreset(clipboard, supportPreset);
        }
        else if (hasExplicitClear || hasExplicitSupport || hasExplicitDrop || hasExplicitMat || hasExplicitReplace)
        {
            byte mat = hasExplicitMat
                ? SiteArgs.ParseSupportMaterial(ctx.Args.Get(SiteArgs.Material), site.SupportMaterial)
                : site.SupportMaterial != 0 ? site.SupportMaterial : SiteArgs.InferSupportMaterial(clipboard);
            int drop = hasExplicitDrop ? SiteArgs.ParseDrop(ctx.Args.Get(SiteArgs.Drop), site.MaxDepth) : site.MaxDepth;
            bool replace = hasExplicitReplace ? ClipboardArgs.Bool(ctx.Args, SiteArgs.ReplaceBuildings, site.ReplaceBuildings) : site.ReplaceBuildings;

            if (hasExplicitClear)
                site = site.WithClearancePreset(clipboard, SiteArgs.ParseClearPreset(ctx.Args.Get(SiteArgs.Clear), SiteClearancePreset.InteriorAndDoors));
            site = site.WithOptions(clipboard, drop, mat, replace);
            if (hasExplicitSupport)
                site = site.WithSupportPreset(clipboard, SiteArgs.ParseSupportPreset(ctx.Args.Get(SiteArgs.Support), SiteSupportPreset.FloorPerimeter));
        }

        // If terrain=no masked out any cells that were marked for clearance or support, trim those mask bits cleanly.
        if (!includeTerrain)
        {
            var clear = site.Clearance.ToArray();
            var supp = site.Supports.ToArray();
            bool trimmed = false;
            for (int i = 0; i < inc.Length; i++)
            {
                if (!inc[i] && (clear[i] || supp[i]))
                {
                    clear[i] = false;
                    supp[i] = false;
                    trimmed = true;
                }
            }
            if (trimmed)
            {
                bool anySupport = Array.IndexOf(supp, true) >= 0;
                site = ClipboardSite.Create(clipboard, clear, supp, site.MaxDepth, anySupport ? site.SupportMaterial : (byte)0, site.ReplaceBuildings);
            }
        }

        return (site, inc);
    }

    private static Schematic BuildKilnSchematic(CellClipboard clipboard, double cellSize, bool includeProps)
    {
        var bounds = clipboard.Bounds;
        var srcCells = clipboard.Cells;
        var voxels = new Voxel[srcCells.Length];
        for (int i = 0; i < voxels.Length; i++)
            voxels[i] = srcCells[i].IsAir ? Voxel.Air : new Voxel(srcCells[i].Raw);

        SchematicProp[] props = [];
        if (includeProps && clipboard.Props.Length > 0)
        {
            var srcProps = clipboard.Props;
            props = new SchematicProp[srcProps.Length];
            for (int i = 0; i < srcProps.Length; i++)
            {
                var p = srcProps[i];
                // Always uint.MaxValue so copied props never refund items on dismantle.
                props[i] = new SchematicProp(p.Template, "", p.Position * (float)cellSize, ClipboardProps.Rotation(p), uint.MaxValue);
            }
        }
        return new Schematic(bounds.SizeX, bounds.SizeY, bounds.SizeZ, voxels, props, anchor: new CellPos(0, 0, 0), cellSize: cellSize);
    }

    private static WorldAabb[]? BuildPropBounds(CellClipboard clipboard, double cellSize, bool includeProps)
    {
        if (!includeProps || clipboard.Props.Length == 0) return null;
        if (clipboard.PropBounds is not { Count: > 0 } stored || stored.Count != clipboard.Props.Length)
            return null;

        var result = new WorldAabb[stored.Count];
        for (int i = 0; i < stored.Count; i++)
        {
            var p = clipboard.Props[i];
            var origin = p.Position * (float)cellSize;
            var b = stored[i].ExpandedToInclude(origin.X, origin.Y, origin.Z);
            // Ensure strictly positive volume even for degenerate point boxes.
            const double eps = 1e-4;
            double maxX = b.MaxX > b.MinX ? b.MaxX : b.MinX + eps;
            double maxY = b.MaxY > b.MinY ? b.MaxY : b.MinY + eps;
            double maxZ = b.MaxZ > b.MinZ ? b.MaxZ : b.MinZ + eps;
            result[i] = new WorldAabb(new(b.MinX, b.MinY, b.MinZ), new(maxX, maxY, maxZ));
        }
        return result;
    }

    private static string? AuthorizePlan(OperationContext ctx, SchematicSitePlan plan, IPropWorld props, AuthDiagnostics diag, bool checkStock)
    {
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
            var touched = services.Guard.BasesTouching(ctx.Caller.Player, plan.Footprint, ctx.Language);
            if (!ctx.Grant.Admin)
            {
                foreach (var t in touched)
                {
                    if (!ctx.Grant.Bases)
                    {
                        diag.Code = RefusalCode.Base;
                        return ShaperLocale.In(ctx.Language, "errors.bases.reaches_into", t.Name);
                    }
                    if (!t.MayBuild)
                    {
                        diag.Code = RefusalCode.Base;
                        return string.IsNullOrWhiteSpace(t.Reason)
                            ? ShaperLocale.In(ctx.Language, "errors.bases.cant_build_in", t.Name)
                            : t.Reason;
                    }
                }
                if (ctx.Grant.OwnBasesOnly && !RequestPipeline.Covered(plan.Footprint, touched.Where(t => t.MayBuild).Select(t => t.Area).ToList()))
                {
                    diag.Code = RefusalCode.OutsideOwnBases;
                    return ShaperLocale.In(ctx.Language, "errors.bases.keep_inside");
                }
            }

            if (!ctx.Edit.IncludeProtected)
            {
                var guarded = services.Guard.ProtectedIn(plan.Footprint, ctx.Language);
                if (guarded.Count > 0)
                {
                    diag.GuardedObjects.AddRange(guarded);
                    diag.Code = RefusalCode.Protected;
                    string what = guarded.Count > 1
                        ? ShaperLocale.In(ctx.Language, "errors.protected.and_more", guarded[0].Name, guarded.Count - 1)
                        : guarded[0].Name;
                    return ctx.Grant.Admin
                        ? ShaperLocale.In(ctx.Language, "errors.protected.in_the_way_admin", what)
                        : ShaperLocale.In(ctx.Language, "errors.protected.in_the_way", what);
                }
            }
        }

        bool allowLoot = ctx.Services?.Settings.AllowPastedChestLoot == true;
        foreach (var sp in plan.Props)
        {
            var template = props.Catalogue.ResolveObject(sp.Template);
            if (template is null)
            {
                diag.Code = RefusalCode.WorldRefused;
                return ShaperLocale.In(ctx.Language, "ops.clipboard.unplaceable");
            }
            if (PastedChestLoot.Applies(template.Name, allowLoot) && !props.LootChestsAvailable)
            {
                diag.Code = RefusalCode.Unavailable;
                return ShaperLocale.In(ctx.Language, "props.failed.empty_copy");
            }
            if (props.MayChange(ctx.Caller.Player, sp.Position, removal: false) is { Ok: false } denied)
            {
                diag.Code = RefusalCode.WorldRefused;
                return denied.Text;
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
        Dictionary<byte, long> materialCounts,
        MaterialEvaluation costEval,
        IPropWorld props,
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
        foreach (var c in conflicts)
        {
            if (!c.Prop.IsNone && seenEntities.Add(c.Prop.Value))
            {
                riskNames.Add(c.DisplayName);
                if (c.Cell is { } cc) riskCells.Add(cc);
            }
        }
        foreach (var g in diag.GuardedObjects)
        {
            if (g.Entity.IsNone || seenEntities.Add(g.Entity.Value))
            {
                riskNames.Add(g.Name);
                riskCells.Add(ctx.World.CellOf(g.Position));
            }
        }
        if (props is ISitePropBoundsProvider boundsProvider && !plan.Footprint.IsEmpty)
        {
            var min = ctx.World.CornerOf(plan.Footprint.Min);
            var max = ctx.World.CornerOf(plan.Footprint.End);
            var overlap = boundsProvider.OverlapsCollider(min, max);
            foreach (var hit in overlap.Matches)
            {
                if (seenEntities.Contains(hit.Prop.Entity.Value)) continue;
                var hitCell = ctx.World.CellOf(hit.Prop.Position);
                if (hit.Collider is { } col && OverlapsPlannedCells(ctx.World, plan, col))
                {
                    seenEntities.Add(hit.Prop.Entity.Value);
                    riskNames.Add(ShaperLocale.In(ctx.Language, "site.preview.prop_at_cell", props.NameOf(hit.Prop), hitCell.X, hitCell.Y, hitCell.Z));
                    riskCells.Add(hitCell);
                }
            }
        }

        // Gather unsupported column diagnostics.
        var unsupportedCols = plan.Columns.Where(c => !c.Supported).ToArray();
        int deepest = plan.Columns.Count > 0 ? plan.Columns.Max(c => c.Depth) : 0;
        string unsupportedNote = unsupportedCols.Length == 0
            ? ""
            : ShaperLocale.In(ctx.Language, "site.preview.unsupported_span", unsupportedCols.Length, deepest);

        // Send 4-layer colored K3 surface preview (Added=green, Removed=red, Repainted=blue supports, Touched=yellow blocked).
        int faces = await SendSitePreviewFacesAsync(ctx, plan, conflicts, unsupportedCols, riskCells);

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
        if (bill.Length > 0) data.Set(SiteArgs.ResultBill, bill);
        if (unsupportedNote.Length > 0) data.Set(SiteArgs.ResultUnsupportedNote, unsupportedNote);
        if (riskNames.Count > 0)
            data.Set(SiteArgs.ResultPropsRiskNote, string.Join("; ", riskNames.Take(3)));

        string costNote = MaterialCostGate.IsActive(ctx) ? MaterialCostGate.PreviewNote(ctx, costEval, data) : "";

        string markers = EncodeOverlayMarkers(plan, conflicts, unsupportedCols, riskCells);
        if (markers.Length > 0) data.Set(SiteArgs.ResultMarkers, markers);

        if (!plan.Footprint.IsEmpty)
            PreviewMarkers.Box(plan.Footprint, ctx.World, ShaperLocale.In(ctx.Language, "site.preview.box_label"), data);

        if (blocked)
        {
            string refusalCode = conflicts.Count > 0 ? conflicts[0].Code : "Cost";
            string refusalReason = conflicts.Count > 0
                ? conflicts[0].DisplayName
                : (costEval.Error ?? costNote.Trim());
            data.Set(SiteArgs.ResultRefusalCode, refusalCode);
            data.Set(SiteArgs.ResultRefusal, refusalReason);
            // Explicitly NO preview.token when blocked!
            return OperationOutcome.Done(
                ShaperLocale.In(ctx.Language, "site.preview.blocked_summary", refusalReason),
                data: data);
        }

        string token = Guid.NewGuid().ToString("N");
        ctx.State.Extra[SavedKey] = new SavedSitePreview(
            token,
            opId,
            Arguments(ctx.Args),
            ctx.Request.Flags & ~RequestFlags.Preview,
            ctx.Request.Seed,
            SelectionKey(ctx),
            Environment.TickCount64 + 30_000,
            sourceRevision,
            plan.Id,
            plan.Footprint,
            plan.Bounds);
        data.Set("preview.token", token);

        string ready = ShaperLocale.In(ctx.Language, "site.preview.ready_summary",
            plan.StructuralWrites, plan.ClearanceWrites, plan.SupportWrites, plan.Props.Count) + propNote + costNote;
        return OperationOutcome.Done(ready, data: data);
    }

    private static async Task<int> SendSitePreviewFacesAsync(
        OperationContext ctx,
        SchematicSitePlan plan,
        IReadOnlyList<SiteConflict> conflicts,
        IReadOnlyList<SiteColumn> unsupportedCols,
        IReadOnlyList<CellPos> riskCells)
    {
        int budget = ctx.Services?.Settings.PreviewFaces ?? Preview.SurfacePreview.FaceLimit;
        double cellSize = ctx.World.CellSize;
        var origin = ctx.World.Origin;
        uint reqId = ctx.Request.Id;

        var batch = await ctx.OffTick("shaper.site.preview", cancel =>
        {
            var byKind = new Dictionary<PreviewKind, HashSet<(CellPos Cell, byte Material, BuildBlockKind Kind)>>();
            void Put(PreviewKind k, CellPos c, Voxel v)
            {
                if (!byKind.TryGetValue(k, out var set)) byKind[k] = set = [];
                set.Add((c, v.Material == 0 ? (byte)128 : v.Material, v.IsBuilding ? BuildBlockKind.Building : BuildBlockKind.Terrain));
            }

            foreach (var w in plan.Writes)
            {
                cancel.ThrowIfCancellationRequested();
                switch (w.Kind)
                {
                    case SiteCellKind.Structure: Put(PreviewKind.Added, w.Cell, w.After!.Value); break;
                    case SiteCellKind.Clearance: Put(PreviewKind.Removed, w.Cell, w.Before ?? Voxel.Of(128)); break;
                    case SiteCellKind.Support: Put(PreviewKind.Repainted, w.Cell, w.After!.Value); break;
                }
            }
            foreach (var c in conflicts)
                if (c.Cell is { } cc) Put(PreviewKind.Touched, cc, Voxel.Of(128));
            foreach (var u in unsupportedCols)
            {
                Put(PreviewKind.Touched, u.Floor, Voxel.Of(128));
                Put(PreviewKind.Touched, u.End, Voxel.Of(128));
            }
            foreach (var rc in riskCells)
                Put(PreviewKind.Touched, rc, Voxel.Of(128));

            var rawFaces = new Dictionary<PreviewKind, List<BuildSurfaceFace>>();
            CellPos[] dirs = [new(-1, 0, 0), new(1, 0, 0), new(0, -1, 0), new(0, 1, 0), new(0, 0, -1), new(0, 0, 1)];
            foreach (var (kind, set) in byKind)
            {
                var positions = set.Select(e => e.Cell).ToHashSet();
                var list = new List<BuildSurfaceFace>();
                foreach (var (cell, mat, bkind) in set.OrderBy(e => e.Cell.Z).ThenBy(e => e.Cell.Y).ThenBy(e => e.Cell.X))
                {
                    cancel.ThrowIfCancellationRequested();
                    for (int d = 0; d < 6; d++)
                    {
                        var nb = new CellPos(cell.X + dirs[d].X, cell.Y + dirs[d].Y, cell.Z + dirs[d].Z);
                        if (positions.Contains(nb)) continue;
                        list.Add(new BuildSurfaceFace(cell, (BuildFaceDirection)d, mat, bkind));
                    }
                }
                if (list.Count > 0) rawFaces[kind] = list;
            }

            var thinned = ProposedSurface.Thin(rawFaces, budget);
            return ProposedSurface.Build(thinned, reqId, cellSize, origin, touched: false);
        });

        return ProposedSurface.Send(ctx, batch);
    }

    private static string EncodeOverlayMarkers(
        SchematicSitePlan plan,
        IReadOnlyList<SiteConflict> conflicts,
        IReadOnlyList<SiteColumn> unsupportedCols,
        IReadOnlyList<CellPos> riskCells)
    {
        var sb = new StringBuilder();
        int count = 0;
        bool TryAppend(string item)
        {
            if (count >= MaxWireMarkers) return false;
            int need = item.Length + (sb.Length > 0 ? 1 : 0);
            if (sb.Length + need > MaxWireMarkersChars) return false;
            if (sb.Length > 0) sb.Append(';');
            sb.Append(item);
            count++;
            return true;
        }

        // Priority 1: blocked conflict cells & props at risk (most urgent for builder visibility)
        var seenBlocked = new HashSet<CellPos>();
        foreach (var rc in riskCells)
            if (seenBlocked.Add(rc) && !TryAppend($"P:{rc.X},{rc.Y},{rc.Z}")) return sb.ToString();
        foreach (var c in conflicts)
            if (c.Cell is { } cc && seenBlocked.Add(cc) && !TryAppend($"B:{cc.X},{cc.Y},{cc.Z}")) return sb.ToString();
        foreach (var u in unsupportedCols)
            if (seenBlocked.Add(u.End) && !TryAppend($"B:{u.End.X},{u.End.Y},{u.End.Z}")) return sb.ToString();

        // Priority 2: support columns with vertical drop segment (floor -> end, depth)
        foreach (var col in plan.Columns)
            if (col.Depth > 0 && !TryAppend($"S:{col.Floor.X},{col.Floor.Y},{col.Floor.Z},{col.End.Y},{col.Depth}"))
                return sb.ToString();

        // Priority 3: representative clearance & addition anchors (so every category has distinct non-color markers)
        var clearWrite = plan.Writes.FirstOrDefault(w => w.Kind == SiteCellKind.Clearance);
        if (clearWrite.Changes)
            TryAppend($"C:{clearWrite.Cell.X},{clearWrite.Cell.Y},{clearWrite.Cell.Z}");
        else
        {
            var clearCell = plan.Cells.FirstOrDefault(c => c.Kind == SiteCellKind.Clearance);
            if (clearCell.Kind == SiteCellKind.Clearance)
                TryAppend($"C:{clearCell.Cell.X},{clearCell.Cell.Y},{clearCell.Cell.Z}");
        }

        var addWrite = plan.Writes.FirstOrDefault(w => w.Kind == SiteCellKind.Structure);
        if (addWrite.Changes)
            TryAppend($"A:{addWrite.Cell.X},{addWrite.Cell.Y},{addWrite.Cell.Z}");

        return sb.ToString();
    }

    private static bool OverlapsPlannedCells(IShaperWorld world, SchematicSitePlan plan, WorldAabb box)
    {
        foreach (var c in plan.Cells)
            if (c.Before.HasValue && box.Intersects(new WorldAabb(world.CornerOf(c.Cell), world.CornerOf(c.Cell + new CellPos(1, 1, 1)))))
                return true;
        foreach (var p in plan.Props)
            if (box.Intersects(p.Bounds))
                return true;
        return false;
    }

    private static Dictionary<byte, long> MaterialCountsOf(SchematicSitePlan plan)
    {
        var counts = new Dictionary<byte, long>(plan.Materials.Count);
        foreach (var (mat, n) in plan.Materials)
            if (mat != 0 && n > 0) counts[mat] = n;
        return counts;
    }

    private static string FormatMaterialBill(OperationContext ctx, IReadOnlyDictionary<byte, long> counts)
    {
        if (counts.Count == 0) return "";
        var items = new List<string>();
        foreach (var (mat, count) in counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).Take(5))
        {
            string name = ctx.Services?.Materials.TryResolveItem(mat, ctx.Language, out _, out var resolved) == true &&
                          !string.IsNullOrWhiteSpace(resolved)
                ? resolved
                : KernelArgs.MaterialName(mat);
            items.Add(ShaperLocale.In(ctx.Language, "ops.cost.item_count", name, count));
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
            if (c.Kind == SiteCellKind.Clearance || c.After is not { } after || after.IsAir || after.Material == 0) continue;
            written[after.Material] = written.GetValueOrDefault(after.Material) + 1;
        }
        return await MaterialCostGate.RefundUnusedAsync(ctx, payment, rolledBack: false, cellsChanged: applied.Applied.Count, writtenCells: written);
    }

    private static string FormatApplyFailure(OperationContext ctx, SchematicSiteResult applied)
    {
        string reason = applied.Conflict?.DisplayName ?? ShaperLocale.In(ctx.Language, "site.errors.apply_failed");
        if (applied.Applied.Count == 0 && applied.Props.Count == 0 && applied.Unverified.Count == 0)
            return reason;
        if (applied.Unverified.Count > 0)
            return ShaperLocale.In(ctx.Language, "site.errors.apply_unverified", reason, applied.Unverified.Count);
        return ShaperLocale.In(ctx.Language, "site.errors.apply_partial", reason, applied.Applied.Count, applied.Props.Count);
    }

    private static OperationOutcome RefusalFromConflict(OperationContext ctx, SiteConflict conflict, AuthDiagnostics diag) =>
        OperationOutcome.Refused(RefusalCodeFor(conflict.Code, diag), conflict.DisplayName);

    private static RefusalCode RefusalCodeFor(string? conflictCode, AuthDiagnostics diag) => conflictCode switch
    {
        "Denied" when diag.Code is { } c => c,
        "Protected" => RefusalCode.Protected,
        "Cost" => RefusalCode.InsufficientMaterials,
        "Size" => RefusalCode.TooLarge,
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
