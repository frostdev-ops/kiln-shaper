using KilnShaper.Protocol;

namespace KilnShaper.Panel;

/// <summary>How a variant works once it is picked.</summary>
public enum JobKind
{
    /// <summary>Uses the marked area: the card stays and the preview builds by itself.</summary>
    Area,
    /// <summary>A ghost follows the aim: picking it arms it and closes the panel.</summary>
    Aimed,
    /// <summary>Hold left click to shape; each stroke is one undo step (no Enter).</summary>
    Brush,
    /// <summary>Happens at once (copy, change the area's shape) or stages its own preview (undo).</summary>
    Action,
    /// <summary>A card of its own (props, blueprints, settings, admin areas).</summary>
    View,
}

/// <summary>One choice inside a job: <paramref name="Op"/> is the operation id (or "brush"/"sel"), <paramref name="Value"/>
/// the brush kind, the area's shape or the masonry kind, <paramref name="Group"/> splits a job into switchable lists
/// (Ground: brush or whole area). <paramref name="Tab"/> overrides the job's tab for the grant check.</summary>
public sealed record JobVariant(string Id, string LabelKey, string Op, JobKind Kind, string Icon, string? Value = null,
    string Group = "", ShaperTabs Tab = ShaperTabs.None)
{
    /// <summary>The tile's name in the game's language (<see cref="LabelKey"/>), or <see cref="Text"/> when it has one.</summary>
    public string Label => Text ?? ShaperLocale.Get(LabelKey); // text-keys: tools.*.variants.*

    /// <summary>A name of its own instead of <see cref="LabelKey"/> (a bare operation's draft).</summary>
    public string? Text { get; init; }

    /// <summary>The tile's name inside a ring group that already names its kind (Ground → Area: "Raise", not "Raise area");
    /// null: <see cref="Label"/>. Only the ring's group tiles and the centre under them use it (1.7.0, HadToRegister's
    /// design): the badge, toast, strip, undo labels and card titles keep <see cref="Label"/>.</summary>
    public string? InGroupKey { get; init; }

    /// <summary>The name inside its ring group (<see cref="InGroupKey"/>), else <see cref="Label"/>.</summary>
    public string InGroupLabel => InGroupKey is null ? Label : ShaperLocale.Get(InGroupKey); // text-keys: tools.ground.in_group.*

    public bool NeedsMaterial => Op is "set" or "replace" or "walls" or "outline" or "floor" or "ceiling" or "overlay" or "path" or "tapestry" or "raise"
        or "sphere" or "hollowsphere" or "ellipsoid" or "cyl" or "cone" or "pyramid" or "wedge" or "arch" or "line" or "masonry"
        || Op == "brush" && Value is "add" or "paint" or "replace";
}

/// <summary>One group of a busy ring section (1.7.0, HadToRegister's design): its name and its tools, by variant id
/// (<c>fill.walls</c>), in the order the band shows them. <paramref name="NamesKind"/>: the group's name says what kind its
/// tools are (Ground's Brushes and Area), so its tiles drop the kind (<see cref="JobVariant.InGroupLabel"/>, no kind line)
/// and the centre's caption names it ("GROUND · AREA"). <paramref name="SummaryKey"/>: what the group holds, said in the
/// centre over the group and its tools, more exactly than the section's summary (Fill &amp; replace's groups: separate tools,
/// for the whole area or only part of it); null: the section's.</summary>
public sealed record RingGroup(string Id, string NameKey, IReadOnlyList<string> Tools, bool NamesKind = false, string? SummaryKey = null)
{
    /// <summary>The group's name in the game's language ("Solids").</summary>
    public string Name => ShaperLocale.Get(NameKey); // text-keys: tools.*.groups.*
    /// <summary>The group's own summary, or null.</summary>
    public string? Summary => SummaryKey is null ? null : ShaperLocale.Get(SummaryKey); // text-keys: tools.*.group_summaries.*
}

/// <summary>One sector of the ring (or a World tools entry). The outer band shows every variant, or, for a section with
/// <paramref name="Groups"/>, its groups first and then one group's tools (<see cref="RingBands"/>);
/// <paramref name="Main"/> only limits the card's first row of tiles.
/// The words come from <c>tools.&lt;Id&gt;.name</c> and <c>.summary</c>; the caption from <paramref name="CaptionKey"/>, else the
/// title. <paramref name="RingNameKey"/>: the ring slice's own name, when it differs from the card's (Area's "Mark area").</summary>
public sealed record ShaperJob(string Id, int Number, string? CaptionKey, ShaperTabs Tab,
    string Icon, IReadOnlyList<JobVariant> Variants, int Main = ShaperJobs.MainVariants, float Width = 488,
    IReadOnlyList<RingGroup>? Groups = null, string? RingNameKey = null)
{
    /// <summary>The job's name ("Fill &amp; replace").</summary>
    public string Title => ShaperLocale.Get(titleKey); // text-keys: tools.*.name
    // made once: the ring reads both every frame
    private readonly string titleKey = "tools." + Id + ".name", descriptionKey = "tools." + Id + ".summary";
    /// <summary>The name on the ring's slice and in the centre over it: <see cref="RingNameKey"/>, else <see cref="Title"/>.</summary>
    public string RingTitle => RingNameKey is null ? Title : ShaperLocale.Get(RingNameKey); // text-keys: tools.area.ring_name
    /// <summary>The slice's own name (MARK AREA) goes on two lines, set like COPY &amp; PASTE.</summary>
    public bool RingTwoLines => RingNameKey is not null;
    /// <summary>The section's groups on the ring; empty: the band shows every tool at once.</summary>
    public IReadOnlyList<RingGroup> RingGroups => Groups ?? [];
    /// <summary>The ring's centre caption when the job has no kind line.</summary>
    public string Caption => CaptionKey is null ? Title : ShaperLocale.Get(CaptionKey); // text-keys: tools.*.caption, tools.world_admin
    /// <summary>What the job does, in one sentence.</summary>
    public string Description => ShaperLocale.Get(descriptionKey); // text-keys: tools.*.summary
    public IReadOnlyList<JobVariant> Group(string group) => Variants.Where(v => v.Group == group).ToArray();
    public IReadOnlyList<JobVariant> Fan => Variants;
    public int FanCount => Variants.Count;
    /// <summary>"Uses the marked area" / "Works where you aim" (the ring's centre caption).</summary>
    public string KindLine => Variants.FirstOrDefault()?.Kind switch
    {
        JobKind.Area => ShaperLocale.Get("panel.ring.uses_area"),
        JobKind.Aimed or JobKind.Brush => ShaperLocale.Get("panel.ring.where_you_aim"),
        _ => Caption,
    };
}

/// <summary>Direction A's jobs: eight ring sectors clockwise from the top (number keys 1–8) and four pills under the ring.
/// Every function of the old tabs has a place here (PanelReachabilityTests).</summary>
public static class ShaperJobs
{
    public const int MainVariants = 5;

    /// <summary>The operation of Fill &amp; clear's Remove objects.</summary>
    public const string RemoveObjects = "prop-delete";

    // The label's key is tools.<job>.variants.<id> (a dot in the id is an underscore there), unless labelKey says another.
    private static JobVariant V(string job, string id, string op, JobKind kind, string icon, string? value = null, string group = "", ShaperTabs tab = ShaperTabs.None,
        string? labelKey = null) =>
        new($"{job}.{id}", labelKey ?? $"tools.{job}.variants.{id.Replace('.', '_')}", op, kind, icon, value, group, tab);

    public static IReadOnlyList<ShaperJob> Ring { get; } = Tabbed(
    [
        new("fill", 1, null, ShaperTabs.Shape, "fill",
        [
            V("fill", "set", "set", JobKind.Area, "op.set"), V("fill", "replace", "replace", JobKind.Area, "op.replace"),
            V("fill", "walls", "walls", JobKind.Area, "op.walls"), V("fill", "floor", "floor", JobKind.Area, "op.floor"),
            V("fill", "excavate", "excavate", JobKind.Area, "op.excavate"), V("fill", "clearcube", "clearcube", JobKind.Aimed, "op.clearcube"),
            V("fill", "drain", "drain", JobKind.Area, "op.drain"),
            V("fill", "ceiling", "ceiling", JobKind.Area, "op.ceiling"),
            V("fill", "outline", "outline", JobKind.Area, "op.outline"), V("fill", "hollow", "hollow", JobKind.Area, "op.hollow"),
            V("fill", "overlay", "overlay", JobKind.Area, "op.overlay"), V("fill", "path", "path", JobKind.Area, "op.path"),
            // The Props tab's area removal, for players who may remove props.
            V("fill", "objects", RemoveObjects, JobKind.Area, "op.objects", tab: ShaperTabs.Props),
            V("fill", "tapestry", "tapestry", JobKind.Area, "op.tapestry"),
        ], Groups:
        [
            // HadToRegister read the names as combined actions at first: the summaries say they are separate tools.
            new("clear", "tools.fill.groups.clear", ["fill.set", "fill.replace", "fill.excavate", "fill.clearcube", "fill.objects", "fill.drain", "fill.overlay", "fill.tapestry"],
                SummaryKey: "tools.fill.group_summaries.clear"),
            new("walls", "tools.fill.groups.walls", ["fill.walls", "fill.floor", "fill.ceiling", "fill.outline", "fill.hollow", "fill.path"],
                SummaryKey: "tools.fill.group_summaries.walls"),
        ]),
        new("shapes", 2, null, ShaperTabs.Shape, "shapes",
            ShapeChoices.All.Select(s => V("shapes", s.Masonry is { } m ? "masonry." + m : s.Id, s.Id, JobKind.Aimed, "shape." + (s.Masonry?.ToString() ?? s.Id), s.Masonry?.ToString(), labelKey: s.NameKey)).ToArray(),
            Groups:
            [
                // The solid shapes, then the rooms and boxes (masonry): ShapeChoices' own order.
                new("solids", "tools.shapes.groups.solids", ShapeChoices.All.Where(s => s.Masonry is null).Select(s => "shapes." + s.Id).ToArray(),
                    SummaryKey: "tools.shapes.group_summaries.solids"),
                new("rooms", "tools.shapes.groups.rooms", ShapeChoices.All.Where(s => s.Masonry is not null).Select(s => "shapes.masonry." + s.Masonry).ToArray(),
                    SummaryKey: "tools.shapes.group_summaries.rooms"),
            ]),
        new("ground", 3, null, ShaperTabs.Brush, "ground",
        [
            V("ground", "add", "brush", JobKind.Brush, "brush.add", "add"), V("ground", "dig", "brush", JobKind.Brush, "brush.dig", "dig"),
            V("ground", "smooth", "brush", JobKind.Brush, "brush.smooth", "smooth"), V("ground", "flatten", "brush", JobKind.Brush, "brush.flatten", "flatten"),
            V("ground", "paint", "brush", JobKind.Brush, "brush.paint", "paint"), V("ground", "replace", "brush", JobKind.Brush, "brush.replace", "replace"),
            V("ground", "area.smooth", "smooth", JobKind.Area, "brush.smooth", group: "area", tab: ShaperTabs.Shape) with { InGroupKey = "tools.ground.in_group.area_smooth" },
            V("ground", "area.flatten", "flatten", JobKind.Area, "brush.flatten", group: "area", tab: ShaperTabs.Shape) with { InGroupKey = "tools.ground.in_group.area_flatten" },
            V("ground", "area.raise", "raise", JobKind.Area, "brush.add", group: "area", tab: ShaperTabs.Shape) with { InGroupKey = "tools.ground.in_group.area_raise" },
            V("ground", "area.lower", "lower", JobKind.Area, "brush.dig", group: "area", tab: ShaperTabs.Shape) with { InGroupKey = "tools.ground.in_group.area_lower" },
        ], Groups:
        [
            new("brushes", "tools.ground.groups.brushes", ["ground.add", "ground.dig", "ground.smooth", "ground.flatten", "ground.paint", "ground.replace"], NamesKind: true,
                SummaryKey: "tools.ground.group_summaries.brushes"),
            new("area", "tools.ground.groups.area", ["ground.area.smooth", "ground.area.flatten", "ground.area.raise", "ground.area.lower"], NamesKind: true,
                SummaryKey: "tools.ground.group_summaries.area"),
        ]),
        new("props", 4, null, ShaperTabs.Props, "props", [], Width: 720),
        new("blueprints", 5, "tools.blueprints.caption", ShaperTabs.Schematics, "blueprints", [], Width: 900),
        new("copy", 6, null, ShaperTabs.Clipboard, "copy",
        [
            V("copy", "copy", "copy", JobKind.Action, "op.copy"), V("copy", "cut", "cut", JobKind.Area, "op.cut"),
            V("copy", "paste", "paste", JobKind.Aimed, "op.paste"), V("copy", "stack", "stack", JobKind.Area, "op.stack"),
            V("copy", "move", "move", JobKind.Area, "op.move"),
        ], Main: 3),
        new("area", 7, null, ShaperTabs.Select, "area",
        [
            V("area", "cuboid", "sel", JobKind.Action, "sel.cuboid", "cuboid"), V("area", "sphere", "sel", JobKind.Action, "sel.sphere", "sphere"),
            V("area", "ellipsoid", "sel", JobKind.Action, "sel.ellipsoid", "ellipsoid"), V("area", "cylinder", "sel", JobKind.Action, "sel.cylinder", "cylinder"),
            V("area", "polygon", "sel", JobKind.Action, "sel.polygon", "polygon"),
            V("area", "curve", "sel", JobKind.Action, "sel.curve", "curve"),
        ], RingNameKey: "tools.area.ring_name"),
        new("history", 8, null, ShaperTabs.History, "history",
        [
            V("history", "undo", "undo", JobKind.Action, "op.undo"), V("history", "redo", "redo", JobKind.Action, "op.redo"),
        ], Main: 2),
    ]);

    public static IReadOnlyList<ShaperJob> Pills { get; } = Tabbed(
    [
        new("chests", 0, "tools.world_admin", ShaperTabs.Chests, "chests", [], Width: 720),
        new("zones", 0, "tools.world_admin", ShaperTabs.Zones, "zones", [], Width: 720),
        new("tuning", 0, "tools.world_admin", ShaperTabs.Tuning, "tuning", [], Width: 720),
        new("settings", 0, "tools.settings.caption", ShaperTabs.Settings, "settings", [], Width: 940),
    ]);

    public static ShaperJob? ByNumber(int number) => number is >= 1 and <= 8 ? Ring[number - 1] : null;
    public static ShaperJob? ById(string id) => Ring.Concat(Pills).FirstOrDefault(j => j.Id == id);
    public static bool Allowed(JobVariant variant, ShaperGrant grant) => grant.CanUse && (grant.Tabs & variant.Tab) != 0 &&
        (variant.Op != RemoveObjects || grant.Props);
    public static bool Allowed(ShaperJob job, ShaperGrant grant)
    {
        if (!grant.CanUse) return false;
        if ((grant.Tabs & job.Tab) != 0) return true;
        for (int i = 0; i < job.Variants.Count; i++) if (job.Variants[i].Tab != ShaperTabs.None && Allowed(job.Variants[i], grant)) return true;
        return false;
    }
    public static IEnumerable<ShaperJob> VisiblePills(ShaperGrant grant) => Pills.Where(p => Allowed(p, grant));
    /// <summary>The plain reason a job is greyed out.</summary>
    public static string Why(ShaperJob job, ShaperGrant grant) =>
        !grant.CanUse ? (string.IsNullOrWhiteSpace(grant.Text) ? ShaperLocale.Get("panel.why.not_available") : grant.Text)
        : Allowed(job, grant) ? "" : ShaperLocale.Get("panel.why.group_cant_use", job.Title.ToLowerInvariant());

    /// <summary>A variant without its own tab uses its job's.</summary>
    private static ShaperJob[] Tabbed(ShaperJob[] jobs) =>
        jobs.Select(j => j with { Variants = j.Variants.Select(v => v.Tab == ShaperTabs.None ? v with { Tab = j.Tab } : v).ToArray() }).ToArray();
}
