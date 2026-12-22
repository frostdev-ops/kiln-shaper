using Kiln;
using KilnShaper.Protocol;

namespace KilnShaper.Server;

/// <summary>The server's Kiln Shaper settings (<c>kiln/config/kiln-shaper-server.json</c>): four sets of limits (admin,
/// trusted, builder, limited) and which permissions.json groups get which, the persistence default, history depth and
/// the unsafe-prop list. Who may use Shaper at all is <c>permissions.json</c>'s <c>shaper.*</c> nodes; these limits only
/// narrow what a permitted player may do. (Kiln configs hold lists of plain values only, hence fixed tiers.)</summary>
public sealed class ShaperServerSettings
{
    /// <summary>Tool sizes and building waivers, with per-tier overrides.</summary>
    public KilnShaper.Tuning.TuningSettings Tuning { get; set; } = new();

    /// <summary>The limits of players with <c>shaper.admin</c>.</summary>
    [Comment("Limits of players with shaper.admin.")]
    public ShaperGroupLimits Admin { get; set; } = ShaperGroupLimits.AdminDefaults();

    /// <summary>The limits of players no <see cref="Groups"/> line names.</summary>
    [Comment("Limits of everyone else who may use Kiln Shaper (shaper.use).")]
    public ShaperGroupLimits Builder { get; set; } = ShaperGroupLimits.BuilderDefaults();

    /// <summary>A larger set of limits for trusted groups.</summary>
    [Comment("Limits for groups listed as \"<group>=trusted\" in groups.")]
    public ShaperGroupLimits Trusted { get; set; } = ShaperGroupLimits.TrustedDefaults();

    /// <summary>A smaller set of limits for limited groups.</summary>
    [Comment("Limits for groups listed as \"<group>=limited\" in groups.")]
    public ShaperGroupLimits Limited { get; set; } = ShaperGroupLimits.LimitedDefaults();

    /// <summary>Which limits each permissions.json group gets: <c>"&lt;group&gt;=&lt;admin|trusted|builder|limited&gt;"</c>,
    /// first match wins.</summary>
    [Comment("Which limits a permissions.json group gets, as \"<group>=trusted\" (admin, trusted, builder or limited). First match wins; players in no listed group get builder.")]
    public List<string> Groups { get; set; } = [];

    /// <summary>Allow the game to roll fresh loot when someone opens a pasted world loot chest.</summary>
    [Comment("Let the game roll fresh loot on first opening pasted world loot chests. Off by default. This never copies items from the original.")]
    public bool AllowPastedChestLoot { get; set; }

    /// <summary>Survival mode: require and deduct terrain and building block items from the player's bag and base Magic
    /// chests when placing or repainting voxel cells. Clearing to air costs nothing (and does not refund mined materials).
    /// Default: off (free building).</summary>
    [Comment("Survival mode checks that the player has unlocked each material before taking items from their bag and linked base Magic chests to place or repaint cells. Clearing to air costs nothing and does not refund mined blocks. Default: off.")]
    public bool RequireMaterials { get; set; }

    /// <summary>When <see cref="RequireMaterials"/> is on, players with <c>shaper.admin</c> build for free. Off by default
    /// so a singleplayer or co-op host who enables survival mode also pays materials (Creative mode and free-build rules
    /// always build for free).</summary>
    [Comment("When requireMaterials is on, players with shaper.admin build for free. Off by default so a singleplayer or co-op host also pays materials (Creative mode always builds for free).")]
    public bool AdminsBuildFree { get; set; }

    /// <summary>New edits are temporary unless the player switches them to kept.</summary>
    [Comment("Edits are temporary (gone at the next restart) unless the player switches them to kept. Default: kept.")]
    public bool TemporaryByDefault { get; set; }

    /// <summary>Undo steps kept per player.</summary>
    [Comment("Undo steps kept per player (the history is gone after a restart)."), Range(0, 1024)]
    public int HistoryEntries { get; set; } = 64;

    /// <summary>Cells of history kept per player (before and after values).</summary>
    [Comment("Cells of undo history kept per player."), Range(0, 1L << 30)]
    public long HistoryCells { get; set; } = 24L << 20;

    /// <summary>The most faces one preview sends (thinned beyond).</summary>
    [Comment("The most faces one preview sends (at most 50000); larger previews are thinned."), Range(1000, Preview.SurfacePreview.FaceLimit)]
    public int PreviewFaces { get; set; } = 50_000;

    /// <summary>perf-mod: milliseconds of each server tick one edit may spend reading and writing cells (Kiln Shaper picks
    /// its own pace: at least one chunk per tick, then more while time is left).</summary>
    [Comment("Milliseconds of each server tick one big edit may spend reading and writing cells. Lower is smoother, higher finishes sooner. All big edits running at once share at most four times this."), Range(0.25, 50.0)]
    public double EditMsPerTick { get; set; } = 2.0;

    /// <summary>perf-mod: the most 32-cell game chunks one edit writes per tick (0: as many as <see cref="EditMsPerTick"/>
    /// allows).</summary>
    [Comment("The most 32-cell chunks one edit writes per server tick (0: as many as the time above allows)."), Range(0, 4096)]
    public int EditChunksPerTick { get; set; }

    /// <summary>perf-mod: the most objects one edit removes or places per tick, on the same transaction as its cells (it
    /// reads up to four times as many: each object's contents and settings), within <see cref="EditMsPerTick"/>.</summary>
    [Comment("The most objects one edit removes or places per server tick (it checks up to four times as many), within the time above."), Range(1, 4096)]
    public int EditObjectsPerTick { get; set; } = 64;

    /// <summary>s8-1218: the most cells a very big edit reads, plans and writes at a time. An edit over this many cells whose
    /// shaping looks at each cell on its own (set, replace, walls, fill and the like) goes in parts of about this size, one
    /// after the other in the same undo step, so the server's memory holds one part, not the whole area.</summary>
    [Comment("Cells a very big edit works on at a time: bigger edits go part by part (same undo step), so memory holds one part. Lower uses less memory, higher is a little faster."), Range(32768, 1 << 26)]
    public int EditPartCells { get; set; } = DefaultEditPartCells;

    /// <summary>The default <see cref="EditPartCells"/>: 4,194,304, the most one Kiln.Build call takes.</summary>
    public const int DefaultEditPartCells = 1 << 22;

    /// <summary>Server memory for schematics players send in a session, all players together, in MiB.</summary>
    [Comment("Memory for schematics players send this session, all players together, in MiB; the oldest go first when it is full."), Range(16, 4096)]
    public int SchematicMemoryMiB { get; set; } = 256;

    /// <summary>Prop templates the prop picker leaves out, besides Kiln Shaper's own list.</summary>
    [Comment("Prop templates the prop picker leaves out, besides Kiln Shaper's own list.")]
    public List<string> UnsafeProps { get; set; } = [];

    /// <summary>The limits a tier name gives (admin, trusted, builder, limited), or null.</summary>
    public ShaperGroupLimits? Find(string name)
    {
        var g = name.Trim().ToLowerInvariant() switch
        {
            "admin" => Admin,
            "trusted" => Trusted,
            "builder" => Builder,
            "limited" => Limited,
            _ => null,
        };
        if (g is not null) g.Name = name.Trim().ToLowerInvariant();
        return g;
    }

    /// <summary>The tier <see cref="Groups"/> gives a permissions.json group, or null when no line names it. A line whose tier
    /// can't be read gives "limited": a spelling mistake must not hand out more than its writer meant.</summary>
    public string? TierOf(string permissionGroup)
    {
        foreach (var line in Groups)
            if (IsFor(line, permissionGroup)) return TierIn(line) ?? "limited";
        return null;
    }

    /// <summary>The lines of <see cref="Groups"/> that don't say "group=tier" with one of the four tiers.</summary>
    public IReadOnlyList<string> UnreadableGroups() => Groups.Where(line => !string.IsNullOrWhiteSpace(line) && TierIn(line) is null).ToArray();

    private static string? TierIn(string line)
    {
        int eq = line.IndexOf('=');
        if (eq < 0 || string.IsNullOrWhiteSpace(line[..eq])) return null;
        string tier = line[(eq + 1)..].Trim().ToLowerInvariant();
        return tier is "admin" or "trusted" or "builder" or "limited" ? tier : null;
    }

    // Without its "=" a line is for the group it starts with ("guests limited", "guests: limited").
    private static bool IsFor(string line, string group)
    {
        int eq = line.IndexOf('=');
        string named = (eq < 0 ? line : line[..eq]).Trim();
        if (string.Equals(named, group, StringComparison.OrdinalIgnoreCase)) return true;
        return eq < 0 && group.Length > 0 && named.StartsWith(group, StringComparison.OrdinalIgnoreCase) && named[group.Length] is ' ' or '\t' or ':';
    }
}

/// <summary>One limit group.</summary>
public sealed class ShaperGroupLimits
{
    /// <summary>The tier's name (set by <see cref="ShaperServerSettings.Find"/>; not saved).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Name { get; set; } = "";

    /// <summary>The largest selection in cells (0: no limit, the default for every group since 1.2.0).</summary>
    [Comment("The largest selection one edit may change, in cells (0.5 m cubes; 0: no limit). Default: no limit."), Range(0, long.MaxValue)]
    public long MaxSelectionCells { get; set; }

    /// <summary>Operations per minute (0: no limit).</summary>
    [Comment("Operations per minute (0: no limit)."), Range(0, 10000)]
    public int OperationsPerMinute { get; set; } = 60;

    /// <summary>Brush strokes per second (0: no limit).</summary>
    [Comment("Brush strokes per second (0: no limit)."), Range(0, 1000)]
    public int BrushStrokesPerSecond { get; set; } = 10;

    /// <summary>How far from the player a brush may reach, in metres (0: no limit).</summary>
    [Comment("How far from where the player stands a brush may shape, in metres, plus the brush's own size (0: no limit)."), Range(0, 100000)]
    public double BrushReachMetres { get; set; } = 128;

    /// <summary>Edits must stay inside bases the player may build in.</summary>
    [Comment("Edits must stay inside bases the player may build in (owner or member).")]
    public bool OwnBasesOnly { get; set; }

    /// <summary>No placing or changing props.</summary>
    [Comment("No placing, moving or removing props.")]
    public bool NoProps { get; set; }

    /// <summary>The most objects (props, furniture, trees, chests) one edit may place, move or remove: prop edits, copy and
    /// paste, cut, move, repeat, Blueprint loads, <c>//set air</c> and Clear. 0: no limit.</summary>
    [Comment("The most objects (props, furniture, trees, chests) one edit may place, move or remove, including //set air, cut and paste (0: no limit). Default: no limit.")]
    public int MaxPropsPerEdit { get; set; }

    /// <summary>The most water columns one water edit may fill or drain (0: no limit). Kiln has no water caps of its own,
    /// so this is where a server limits water.</summary>
    [Comment("The most water columns (0.5 m squares) one water edit may fill or drain (0: no limit). Default: no limit."), Range(0, int.MaxValue)]
    public int WaterColumnsPerEdit { get; set; }

    /// <summary>The tallest area one water edit may fill or drain, in cells (0: no Shaper limit). It also bounds
    /// <c>//drain</c>'s radius (2 × radius + 1 cells tall) and <c>//fill water</c>'s depth. Kiln has no height limit of its
    /// own (a Kiln that still has one says so).</summary>
    [Comment("The tallest area one water edit may fill or drain, in cells (0: no limit); it also caps //drain's radius and //fill water's depth. Default: no limit."), Range(0, int.MaxValue)]
    public int WaterMaxHeight { get; set; }

    /// <summary>The water columns Kiln pours or drains per server tick (Kiln 32.17's <c>WaterOptions.ColumnsPerStep</c>), which
    /// paces a big water edit over several ticks. Kiln reads each column over its height before and after the write (up to
    /// about 2 × 128 cells at the default height limit) and waits a tick by itself when the game's read budget for the tick
    /// is spent, so a few dozen columns a tick keeps the server's tick short; more only makes a big edit finish sooner.
    /// Default: admin 64, trusted 32, builder 16, limited 8 (Kiln Shaper's pace before this setting). Kiln itself has no
    /// upper limit; this one stops at 256.</summary>
    [Comment("Water columns Kiln pours or drains per server tick; higher finishes big water edits sooner but makes each tick longer. Default: admin 64, trusted 32, builder 16, limited 8."), Range(1, 256)]
    public int WaterColumnsPerStep { get; set; } = DefaultWaterColumnsPerStep;

    /// <summary>The builder group's <see cref="WaterColumnsPerStep"/>.</summary>
    public const int DefaultWaterColumnsPerStep = 16;

    /// <summary>No importing schematics from outside the server's library.</summary>
    [Comment("No importing schematics (share codes, personal files) into the server.")]
    public bool NoSchematicImport { get; set; }

    /// <summary>The panel tabs the group may use.</summary>
    [Comment("Panel tabs the group may use: Select, Shape, Brush, Clipboard, Schematics, Props, Chests, Zones, Tuning, History, Settings.")]
    public List<string> Tabs { get; set; } = TabNames(ShaperTabs.Builder);

    // s8-1218 (owner, 12-04: "we should ship with no limit"): no group has a size limit by default (cells, objects, water
    // columns, water height); a server owner sets one per group. Rate limits and paces stay.

    /// <summary>The admin group's defaults: no size limits, no rate limits, every tab.</summary>
    public static ShaperGroupLimits AdminDefaults() => new()
    {
        Name = "admin", OperationsPerMinute = 0, BrushStrokesPerSecond = 0, BrushReachMetres = 0, WaterColumnsPerStep = 64,
        Tabs = TabNames(ShaperTabs.All),
    };

    /// <summary>The builder group's defaults: no size limits, 60 operations a minute, 10 strokes a second, no chests, zones
    /// or tuning.</summary>
    public static ShaperGroupLimits BuilderDefaults() => new() { Name = "builder" };

    /// <summary>The trusted group's defaults: no size limits, 120 operations a minute, 20 strokes a second.</summary>
    public static ShaperGroupLimits TrustedDefaults() => new()
    {
        Name = "trusted", OperationsPerMinute = 120, BrushStrokesPerSecond = 20, WaterColumnsPerStep = 32,
    };

    /// <summary>The limited group's defaults: no size limits, 20 operations a minute, own bases only, no props or imports.</summary>
    public static ShaperGroupLimits LimitedDefaults() => new()
    {
        Name = "limited", OperationsPerMinute = 20, BrushStrokesPerSecond = 5, OwnBasesOnly = true,
        NoProps = true, NoSchematicImport = true, WaterColumnsPerStep = 8,
    };

    /// <summary>The tabs as flags (unknown names are ignored).</summary>
    public ShaperTabs TabFlags()
    {
        var t = ShaperTabs.None;
        foreach (var n in Tabs)
            if (Enum.TryParse<ShaperTabs>(n, ignoreCase: true, out var v)) t |= v;
        return t;
    }

    /// <summary>Flags as names.</summary>
    public static List<string> TabNames(ShaperTabs tabs) =>
        Enum.GetValues<ShaperTabs>().Where(t => t is not ShaperTabs.None and not ShaperTabs.Builder and not ShaperTabs.All &&
                                                (tabs & t) == t).Select(t => t.ToString()).ToList();
}
