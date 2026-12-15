using System.Globalization;
using System.Text;
using KilnShaper.Core;
using KilnShaper.Core.Clipboard;
using KilnShaper.Core.Schematics;
using KilnShaper.Core.Texts;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper.Site;

/// <summary>Server command <c>//site</c> (<c>/sh site</c>) for authoring, inspecting, resetting and transferring
/// version-pinned site placement metadata on the player's clipboard. Mutates only clipboard metadata and emits
/// <see cref="ClipboardOperation.TurnedKey"/> so active paste previews rebuild immediately.</summary>
public sealed class SiteOperation : ShaperOperation
{
    public override string Id => "site";
    public override string DisplayName => "Site";
    public override ShaperTabs Tab => ShaperTabs.Clipboard;
    public override bool SupportsPreview => false;
    public override string Usage => "site status|auto|clear <auto|enclosed|none|add|remove>|support <perimeter|all|corners|none|add|remove>|drop <0-256>|material <mat>|replacebuildings <yes|no>|reset|export|import";
    public override OperationTraits Traits => OperationTraits.Read;

    public override OperationTraits TraitsFor(ShaperRequest request) =>
        ActionOf(request.Args) == "import" ? OperationTraits.Read | OperationTraits.Import : OperationTraits.Read;

    private static string ActionOf(ShaperArgs args) =>
        (args.Get("action") ?? args.Positional(0) ?? "status").Trim().ToLowerInvariant();

    public override OperationFootprint Footprint(OperationContext ctx, out OperationOutcome? refusal)
    {
        refusal = null;
        try
        {
            _ = ClipboardStore.Get(ctx);
            string action = ActionOf(ctx.Args);
            if (action is not ("status" or "auto" or "clear" or "support" or "drop" or "material" or "replacebuildings" or "reset" or "export" or "import"))
                throw new TextArgumentException(TextRef.Of("site.errors.bad_action"));
            return OperationFootprint.None;
        }
        catch (Exception e) when (e is ArgumentException or InvalidDataException)
        {
            refusal = OperationOutcome.Refused(RefusalCode.BadArguments, TextArgumentException.Words(e, ctx.Language));
            return OperationFootprint.None;
        }
    }

    public override Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        try
        {
            var clipboard = ClipboardStore.Get(ctx);
            string action = ActionOf(ctx.Args);
            return Task.FromResult(action switch
            {
                "status" => Status(ctx, clipboard),
                "auto" => Auto(ctx, clipboard),
                "clear" => EditClearance(ctx, clipboard),
                "support" => EditSupport(ctx, clipboard),
                "drop" => EditDrop(ctx, clipboard),
                "material" => EditMaterial(ctx, clipboard),
                "replacebuildings" => EditReplaceBuildings(ctx, clipboard),
                "reset" => Reset(ctx, clipboard),
                "export" => Export(ctx, clipboard),
                "import" => Import(ctx, clipboard),
                _ => OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "site.errors.bad_action")),
            });
        }
        catch (Exception e) when (e is ArgumentException or InvalidDataException or FormatException)
        {
            return Task.FromResult(OperationOutcome.Refused(RefusalCode.BadArguments, TextArgumentException.Words(e, ctx.Language)));
        }
    }

    private static OperationOutcome Status(OperationContext ctx, CellClipboard clipboard)
    {
        if (clipboard.Site is not { } site)
            return OperationOutcome.Done(ShaperLocale.In(ctx.Language, "site.ops.status_off"));
        string matName = site.SupportMaterial == 0
            ? ShaperLocale.In(ctx.Language, "site.ops.none")
            : (ctx.Services?.Materials.TryResolveItem(site.SupportMaterial, ctx.Language, out _, out var resolved) == true &&
               !string.IsNullOrWhiteSpace(resolved)
                ? resolved
                : KernelArgs.MaterialName(site.SupportMaterial));
        string replace = site.ReplaceBuildings
            ? ShaperLocale.In(ctx.Language, "site.ops.yes")
            : ShaperLocale.In(ctx.Language, "site.ops.no");
        return OperationOutcome.Done(ShaperLocale.In(ctx.Language, "site.ops.status",
            site.ClearanceCount, site.SupportCount, site.MaxDepth, matName, replace));
    }

    private static OperationOutcome Auto(OperationContext ctx, CellClipboard clipboard)
    {
        var clearPreset = SiteArgs.ParseClearPreset(ctx.Args.Get("clear") ?? ctx.Args.Get(SiteArgs.Clear), SiteClearancePreset.InteriorAndDoors);
        var supportPreset = SiteArgs.ParseSupportPreset(ctx.Args.Get("support") ?? ctx.Args.Get(SiteArgs.Support), SiteSupportPreset.FloorPerimeter);
        int defaultDrop = supportPreset == SiteSupportPreset.None
            ? (clipboard.Site?.MaxDepth ?? 0)
            : (clipboard.Site is { MaxDepth: > 0 } curDrop ? curDrop.MaxDepth : SiteArgs.DefaultDrop);
        int drop = SiteArgs.ParseDrop(ctx.Args.Get("drop") ?? ctx.Args.Get(SiteArgs.Drop), defaultDrop);
        byte fallbackMat = supportPreset == SiteSupportPreset.None
            ? (clipboard.Site?.SupportMaterial ?? 0)
            : (clipboard.Site is { SupportMaterial: > 0 } cur ? cur.SupportMaterial : SiteArgs.InferSupportMaterial(clipboard));
        byte mat = SiteArgs.ParseSupportMaterial(ctx.Args.Get("material") ?? ctx.Args.Get(SiteArgs.Material), fallbackMat);
        bool replace = ClipboardArgs.Bool(ctx.Args, "replacebuildings",
            ClipboardArgs.Bool(ctx.Args, SiteArgs.ReplaceBuildings, clipboard.Site?.ReplaceBuildings ?? false));

        var site = ClipboardSite.Empty(clipboard.Bounds)
            .WithClearancePreset(clipboard, clearPreset)
            .WithOptions(clipboard, drop, mat, replace)
            .WithSupportPreset(clipboard, supportPreset);

        SaveSite(ctx, clipboard, site);
        return Updated(ctx, site);
    }

    private static OperationOutcome EditClearance(OperationContext ctx, CellClipboard clipboard)
    {
        string mode = (ctx.Args.Positional(1) ?? ctx.Args.Get("mode") ?? "auto").Trim().ToLowerInvariant();
        var current = clipboard.Site ?? ClipboardSite.Empty(clipboard.Bounds);
        ClipboardSite next;
        if (mode is "add" or "remove")
        {
            bool mark = mode == "add";
            var p1 = ParseLocalCell(ctx.Args.Positional(2) ?? ctx.Args.Get("at"), clipboard.Bounds);
            string? p2Raw = ctx.Args.Positional(3) ?? ctx.Args.Get("to");
            if (p2Raw is not null)
            {
                var p2 = ParseLocalCell(p2Raw, clipboard.Bounds);
                var box = CellBox.FromCorners(p1, p2);
                next = current.WithClearanceBox(clipboard, box, mark);
            }
            else
            {
                next = current.WithClearanceCell(clipboard, p1, mark);
            }
        }
        else
        {
            var preset = SiteArgs.ParseClearPreset(mode, SiteClearancePreset.InteriorAndDoors);
            next = current.WithClearancePreset(clipboard, preset);
        }
        SaveSite(ctx, clipboard, next);
        return Updated(ctx, next);
    }

    private static OperationOutcome EditSupport(OperationContext ctx, CellClipboard clipboard)
    {
        string mode = (ctx.Args.Positional(1) ?? ctx.Args.Get("mode") ?? "perimeter").Trim().ToLowerInvariant();
        var current = clipboard.Site ?? ClipboardSite.Empty(clipboard.Bounds);
        bool turningOff = mode is "none" or "off" or "0";
        string? explicitDrop = ctx.Args.Get("drop") ?? ctx.Args.Get(SiteArgs.Drop);
        string? explicitMat = ctx.Args.Get("material") ?? ctx.Args.Get(SiteArgs.Material);
        int drop = explicitDrop is not null
            ? SiteArgs.ParseDrop(explicitDrop, current.MaxDepth)
            : turningOff ? current.MaxDepth : (current.MaxDepth > 0 ? current.MaxDepth : SiteArgs.DefaultDrop);
        byte fallbackMat = current.SupportMaterial != 0 ? current.SupportMaterial : SiteArgs.InferSupportMaterial(clipboard);
        byte mat = explicitMat is not null
            ? SiteArgs.ParseSupportMaterial(explicitMat, fallbackMat)
            : turningOff ? current.SupportMaterial : fallbackMat;

        ClipboardSite next;
        if (turningOff)
        {
            next = current.WithSupportPreset(clipboard, SiteSupportPreset.None)
                .WithOptions(clipboard, drop, mat, current.ReplaceBuildings);
        }
        else
        {
            current = current.WithOptions(clipboard, drop, mat, current.ReplaceBuildings);
            if (mode is "add" or "remove")
            {
                bool mark = mode == "add";
                var p1 = ParseFloorCell(ctx.Args.Positional(2) ?? ctx.Args.Get("at"), clipboard.Bounds);
                string? p2Raw = ctx.Args.Positional(3) ?? ctx.Args.Get("to");
                if (p2Raw is not null)
                {
                    var p2 = ParseFloorCell(p2Raw, clipboard.Bounds);
                    var box = CellBox.FromCorners(p1, p2);
                    next = current.WithSupportBox(clipboard, box, mark);
                }
                else
                {
                    next = current.WithSupportCell(clipboard, p1, mark);
                }
            }
            else
            {
                var preset = SiteArgs.ParseSupportPreset(mode, SiteSupportPreset.FloorPerimeter);
                next = current.WithSupportPreset(clipboard, preset);
            }
        }
        SaveSite(ctx, clipboard, next);
        return Updated(ctx, next);
    }

    private static OperationOutcome EditDrop(OperationContext ctx, CellClipboard clipboard)
    {
        string? raw = ctx.Args.Positional(1) ?? ctx.Args.Get("drop") ?? ctx.Args.Get(SiteArgs.Drop);
        if (string.IsNullOrWhiteSpace(raw))
            throw new TextArgumentException(TextRef.Of("site.errors.bad_drop", 0, ClipboardSite.MaxAllowedDrop));
        int drop = SiteArgs.ParseDrop(raw, -1);
        var current = clipboard.Site ?? ClipboardSite.Empty(clipboard.Bounds);
        var next = current.WithOptions(clipboard, drop, current.SupportMaterial, current.ReplaceBuildings);
        SaveSite(ctx, clipboard, next);
        return Updated(ctx, next);
    }

    private static OperationOutcome EditMaterial(OperationContext ctx, CellClipboard clipboard)
    {
        string? raw = ctx.Args.Positional(1) ?? ctx.Args.Get("material") ?? ctx.Args.Get(SiteArgs.Material);
        if (string.IsNullOrWhiteSpace(raw))
            throw new TextArgumentException(TextRef.Of("site.errors.support_needs_material"));
        byte mat = SiteArgs.ParseSupportMaterial(raw, 0);
        var current = clipboard.Site ?? ClipboardSite.Empty(clipboard.Bounds);
        var next = current.WithOptions(clipboard, current.MaxDepth, mat, current.ReplaceBuildings);
        SaveSite(ctx, clipboard, next);
        return Updated(ctx, next);
    }

    private static OperationOutcome EditReplaceBuildings(OperationContext ctx, CellClipboard clipboard)
    {
        string? raw = ctx.Args.Positional(1) ?? ctx.Args.Get("value") ?? ctx.Args.Get("replacebuildings") ?? ctx.Args.Get(SiteArgs.ReplaceBuildings);
        if (string.IsNullOrWhiteSpace(raw))
            throw new TextArgumentException(TextRef.Of("ops.clipboard.yes_or_no", "replacebuildings"));
        bool replace = ClipboardArgs.Bool(new ShaperArgs().Set("replacebuildings", raw), "replacebuildings", false);
        var current = clipboard.Site ?? ClipboardSite.Empty(clipboard.Bounds);
        var next = current.WithOptions(clipboard, current.MaxDepth, current.SupportMaterial, replace);
        SaveSite(ctx, clipboard, next);
        return Updated(ctx, next);
    }

    private static OperationOutcome Reset(OperationContext ctx, CellClipboard clipboard)
    {
        ClipboardStore.Put(ctx, clipboard.WithSite(null), ClipboardStore.OffsetOf(ctx));
        return OperationOutcome.Done(
            ShaperLocale.In(ctx.Language, "site.ops.reset"),
            data: new ShaperArgs().Set(ClipboardOperation.TurnedKey, 1));
    }

    private static OperationOutcome Export(OperationContext ctx, CellClipboard clipboard)
    {
        var site = clipboard.Site ?? ClipboardSite.Empty(clipboard.Bounds);
        var meta = new SchematicSiteMetadata
        {
            Size = new SchematicSize(clipboard.Bounds.SizeX, clipboard.Bounds.SizeY, clipboard.Bounds.SizeZ),
            Clearance = site.Clearance.ToArray(),
            Supports = site.Supports.ToArray(),
            MaxDepth = site.MaxDepth,
            SupportMaterial = site.SupportMaterial,
            ReplaceBuildings = site.ReplaceBuildings,
        };
        byte[] json = SchematicSiteMetadataCodec.Serialize(meta);
        string b64 = Convert.ToBase64String(json);
        if (b64.Length > ShaperProtocol.MaxText - 64)
            return OperationOutcome.Refused(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "site.errors.export_too_large"));
        var data = new ShaperArgs().Set(SiteArgs.MetaPayload, b64);
        return OperationOutcome.Done(ShaperLocale.In(ctx.Language, "site.ops.exported", json.Length), data: data);
    }

    private static OperationOutcome Import(OperationContext ctx, CellClipboard clipboard)
    {
        byte[]? raw = null;
        if (ctx.Request.Payload != 0 &&
            ctx.State.Extra.TryGetValue(ShaperServer.PayloadKey(ctx.Request.Payload), out var uploaded) &&
            uploaded is byte[] payloadBytes)
        {
            raw = payloadBytes;
        }
        else if ((ctx.Args.Get(SiteArgs.MetaPayload) ?? ctx.Args.Get("meta") ?? ctx.Args.Positional(1)) is { Length: > 0 } b64)
        {
            try { raw = Convert.FromBase64String(b64.Trim()); }
            catch (FormatException)
            {
                throw new TextArgumentException(TextRef.Of("site.errors.metadata_invalid"));
            }
        }
        if (raw is null || raw.Length == 0)
            throw new TextArgumentException(TextRef.Of("site.errors.import_empty"));

        var expectedSize = new SchematicSize(clipboard.Bounds.SizeX, clipboard.Bounds.SizeY, clipboard.Bounds.SizeZ);
        var meta = SchematicSiteMetadataCodec.Parse(raw, expectedSize);
        // Never trust client-supplied PropBounds from an import transfer; only apply validated masks & options.
        var site = meta.ToClipboardSite(clipboard);
        SaveSite(ctx, clipboard, site);
        return OperationOutcome.Done(
            ShaperLocale.In(ctx.Language, "site.ops.imported", site.ClearanceCount, site.SupportCount, site.MaxDepth),
            data: new ShaperArgs().Set(ClipboardOperation.TurnedKey, 1));
    }

    private static void SaveSite(OperationContext ctx, CellClipboard clipboard, ClipboardSite site) =>
        ClipboardStore.Put(ctx, clipboard.WithSite(site), ClipboardStore.OffsetOf(ctx));

    private static OperationOutcome Updated(OperationContext ctx, ClipboardSite site) =>
        OperationOutcome.Done(
            ShaperLocale.In(ctx.Language, "site.ops.updated", site.ClearanceCount, site.SupportCount, site.MaxDepth),
            data: new ShaperArgs().Set(ClipboardOperation.TurnedKey, 1));

    private static CellPos ParseLocalCell(string? word, CellBox bounds)
    {
        if (string.IsNullOrWhiteSpace(word) || !ShaperArgs.TryParseCell(word.Trim(), out var kilnCell))
            throw new TextArgumentException(TextRef.Of("site.errors.bad_local_cell"));
        var p = new CellPos(kilnCell.X, kilnCell.Y, kilnCell.Z);
        if (!bounds.Contains(p))
            throw new TextArgumentException(TextRef.Of("site.errors.cell_outside_clipboard"));
        return p;
    }

    private static CellPos ParseFloorCell(string? word, CellBox bounds)
    {
        if (string.IsNullOrWhiteSpace(word))
            throw new TextArgumentException(TextRef.Of("site.errors.bad_local_cell"));
        string trimmed = word.Trim();
        if (ShaperArgs.TryParseCell(trimmed, out var kilnCell))
        {
            var p = new CellPos(kilnCell.X, kilnCell.Y, kilnCell.Z);
            if (!bounds.Contains(p) || p.Y != 0)
                throw new TextArgumentException(TextRef.Of("site.errors.support_needs_floor_solid", p.X, p.Y, p.Z));
            return p;
        }
        string[] parts = trimmed.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length == 2 &&
            int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) &&
            int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int z))
        {
            var p = new CellPos(x, 0, z);
            if (!bounds.Contains(p))
                throw new TextArgumentException(TextRef.Of("site.errors.cell_outside_clipboard"));
            return p;
        }
        throw new TextArgumentException(TextRef.Of("site.errors.bad_local_cell"));
    }
}
