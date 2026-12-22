using System.Globalization;
using KilnShaper.Core.Clipboard;
using KilnShaper.Core.Texts;
using KilnShaper.Ops;
using KilnShaper.Protocol;

namespace KilnShaper.Site;

/// <summary>Shared argument and result keys for site-fit paste, <c>//site</c> authoring/transfer, panel summary
/// and 3D preview overlays. Keeps wire payloads within <see cref="ShaperProtocol.Version"/> = 2 limits.</summary>
public static class SiteArgs
{
    // Request arguments
    public const string Site = "site";
    public const string Clear = "site.clear";
    public const string Support = "site.support";
    public const string Drop = "site.drop";
    public const string Material = "site.material";
    public const string ReplaceBuildings = "site.replace_buildings";
    public const string Rotation = "rotation";
    public const string MetaPayload = "site.meta";

    // Result keys (bounded; well under ShaperProtocol.MaxArgs = 64)
    public const string ResultMode = "site.mode";
    public const string ResultOk = "site.ok";
    public const string ResultBlocked = "site.blocked";
    public const string ResultPlanId = "site.plan_id";
    public const string ResultFootprint = "site.footprint";
    public const string ResultOrigin = "site.origin";
    public const string ResultAddWrites = "site.add";
    public const string ResultClearWrites = "site.clear";
    public const string ResultSupportWrites = "site.support";
    public const string ResultUntouchedAir = "site.untouched_air";
    public const string ResultProps = "site.props";
    public const string ResultDeepest = "site.deepest";
    public const string ResultUnsupported = "site.unsupported";
    public const string ResultUnsupportedNote = "site.unsupported_note";
    public const string ResultBill = "site.bill";
    public const string ResultPropsRisk = "site.props_risk";
    public const string ResultPropsRiskNote = "site.props_risk_note";
    public const string ResultRefusalCode = "site.refusal_code";
    public const string ResultRefusal = "site.refusal";
    public const string ResultMarkers = "site.markers";

    /// <summary>Default maximum support column drop in cells when site mode is activated without an explicit drop.</summary>
    public const int DefaultDrop = 8;

    /// <summary>Fallback building material id (Rough Stone Block) if a clipboard has no bottom-layer material yet.</summary>
    public const byte DefaultSupportMaterial = 128;

    /// <summary>True when this paste request should run through the site-fit planner instead of legacy paste.
    /// Ordinary clips without site metadata stay on legacy paste unless <c>site=yes</c> or a <c>site.*</c> option is passed.</summary>
    public static bool IsSiteMode(ShaperArgs args, CellClipboard? clipboard)
    {
        if (args.Has(Site)) return ClipboardArgs.Bool(args, Site, false);
        if (args.Has(Clear) || args.Has(Support) || args.Has(Drop) || args.Has(Material) || args.Has(ReplaceBuildings))
            return true;
        return clipboard?.Site is not null;
    }

    public static SiteClearancePreset ParseClearPreset(string? word, SiteClearancePreset fallback)
    {
        if (string.IsNullOrWhiteSpace(word)) return fallback;
        return word.Trim().ToLowerInvariant() switch
        {
            "none" or "off" or "0" => SiteClearancePreset.None,
            "enclosed" or "interior" or "rooms" => SiteClearancePreset.Enclosed,
            "auto" or "doors" or "interior_and_doors" or "rooms_and_doors" => SiteClearancePreset.InteriorAndDoors,
            _ => throw new TextArgumentException(TextRef.Of("site.errors.bad_clear_preset")),
        };
    }

    public static string FormatClearPreset(SiteClearancePreset preset) => preset switch
    {
        SiteClearancePreset.None => "none",
        SiteClearancePreset.Enclosed => "enclosed",
        _ => "auto",
    };

    public static SiteSupportPreset ParseSupportPreset(string? word, SiteSupportPreset fallback)
    {
        if (string.IsNullOrWhiteSpace(word)) return fallback;
        return word.Trim().ToLowerInvariant() switch
        {
            "none" or "off" or "0" => SiteSupportPreset.None,
            "perimeter" or "edges" or "auto" => SiteSupportPreset.FloorPerimeter,
            "all" or "full" or "floor" => SiteSupportPreset.FloorAll,
            "corners" or "posts" => SiteSupportPreset.FloorCorners,
            _ => throw new TextArgumentException(TextRef.Of("site.errors.bad_support_preset")),
        };
    }

    public static string FormatSupportPreset(SiteSupportPreset preset) => preset switch
    {
        SiteSupportPreset.None => "none",
        SiteSupportPreset.FloorAll => "all",
        SiteSupportPreset.FloorCorners => "corners",
        _ => "perimeter",
    };

    public static int ParseDrop(string? word, int fallback)
    {
        if (string.IsNullOrWhiteSpace(word)) return fallback;
        if (!int.TryParse(word.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ||
            v < 0 || v > ClipboardSite.MaxAllowedDrop)
            throw new TextArgumentException(TextRef.Of("site.errors.bad_drop", 0, ClipboardSite.MaxAllowedDrop));
        return v;
    }

    public static byte ParseSupportMaterial(string? word, byte fallback)
    {
        if (string.IsNullOrWhiteSpace(word)) return fallback;
        string trimmed = word.Trim();
        if (byte.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte id))
        {
            if (id == 0) throw new TextArgumentException(TextRef.Of("site.errors.support_needs_material"));
            return id;
        }
        if (KernelArgs.MaterialNames?.Invoke(trimmed) is { } named && named != 0)
            return named;
        throw new TextArgumentException(TextRef.Of("site.errors.bad_material", trimmed));
    }

    public static int ParseRotationTurns(ShaperArgs args)
    {
        string? raw = args.Get(Rotation);
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        if (!int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int deg))
            throw new TextArgumentException(TextRef.Of("ops.rotate.bad_turn"));
        if (deg is >= 0 and <= 3) return deg;
        if (deg % 90 != 0) throw new TextArgumentException(TextRef.Of("ops.rotate.bad_turn"));
        return (deg % 360 + 360) % 360 / 90;
    }

    /// <summary>Picks a sensible default nonzero material from the clipboard's solid bottom floor, preferring building
    /// blocks over terrain, or <see cref="DefaultSupportMaterial"/>.</summary>
    public static byte InferSupportMaterial(CellClipboard clipboard, CancellationToken cancel = default)
    {
        var cells = clipboard.Cells;
        var inc = clipboard.Included;
        int sx = clipboard.Bounds.SizeX, sz = clipboard.Bounds.SizeZ;
        byte terrainFallback = 0;
        int passed = 0;
        for (int z = 0; z < sz; z++)
        for (int x = 0; x < sx; x++)
        {
            Core.LongWork.Row(ref passed, 1, cancel);
            int idx = clipboard.Bounds.Index(x, 0, z);
            if (!inc[idx] || !ClipboardSite.IsBearing(cells[idx]) || cells[idx].Material == 0) continue;
            if (cells[idx].Class == KilnShaper.Core.MaterialClass.Block)
                return cells[idx].Material;
            if (terrainFallback == 0)
                terrainFallback = cells[idx].Material;
        }
        return terrainFallback != 0 ? terrainFallback : DefaultSupportMaterial;
    }
}
