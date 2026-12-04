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
public sealed record JobVariant(string Id, string Label, string Op, JobKind Kind, string Icon, string? Value = null,
    string Group = "", ShaperTabs Tab = ShaperTabs.None)
{
    public bool NeedsMaterial => Op is "set" or "replace" or "walls" or "outline" or "floor" or "ceiling" or "overlay" or "tapestry" or "raise"
        or "sphere" or "hollowsphere" or "ellipsoid" or "cyl" or "cone" or "pyramid" or "arch" or "line" or "masonry"
        || Op == "brush" && Value is "add" or "paint" or "replace";
}

/// <summary>One sector of the ring (or a pill under it). <paramref name="Main"/> variants show on the fan and as the card's
/// first row of tiles; the rest sit behind "More".</summary>
public sealed record ShaperJob(string Id, int Number, string Title, string Caption, string Description, ShaperTabs Tab,
    string Icon, IReadOnlyList<JobVariant> Variants, int Main = ShaperJobs.MainVariants, float Width = 488)
{
    public IReadOnlyList<JobVariant> Group(string group) => Variants.Where(v => v.Group == group).ToArray();
    public IReadOnlyList<JobVariant> Fan => Variants.Count == 0 ? [] : Group(Variants[0].Group).Take(Main).ToArray();
    public bool HasMore => Variants.Count > Fan.Count;
    public int FanCount => Fan.Count == 0 ? 0 : Fan.Count + (HasMore ? 1 : 0);
    /// <summary>"Uses the marked area" / "Works where you aim" (the ring's centre caption).</summary>
    public string KindLine => Variants.FirstOrDefault()?.Kind switch
    {
        JobKind.Area => "Uses the marked area",
        JobKind.Aimed or JobKind.Brush => "Works where you aim",
        _ => Caption,
    };
}

/// <summary>Direction A's jobs: eight ring sectors clockwise from the top (number keys 1–8) and four pills under the ring.
/// Every function of the old tabs has a place here (PanelReachabilityTests).</summary>
public static class ShaperJobs
{
    public const int MainVariants = 5;

    private static JobVariant V(string job, string id, string label, string op, JobKind kind, string icon, string? value = null, string group = "", ShaperTabs tab = ShaperTabs.None) =>
        new($"{job}.{id}", label, op, kind, icon, value, group, tab);

    public static IReadOnlyList<ShaperJob> Ring { get; } = Tabbed(
    [
        new("fill", 1, "Fill & replace", "Fill & replace", "Fill, swap or empty the marked area.", ShaperTabs.Shape, "fill",
        [
            V("fill", "set", "Fill", "set", JobKind.Area, "op.set"), V("fill", "replace", "Replace", "replace", JobKind.Area, "op.replace"),
            V("fill", "walls", "Walls", "walls", JobKind.Area, "op.walls"), V("fill", "floor", "Floor", "floor", JobKind.Area, "op.floor"),
            V("fill", "excavate", "Clear", "excavate", JobKind.Area, "op.excavate"), V("fill", "drain", "Drain", "drain", JobKind.Area, "op.drain"),
            V("fill", "ceiling", "Ceiling", "ceiling", JobKind.Area, "op.ceiling"),
            V("fill", "outline", "Outline", "outline", JobKind.Area, "op.outline"), V("fill", "hollow", "Hollow out", "hollow", JobKind.Area, "op.hollow"),
            V("fill", "overlay", "Top layer", "overlay", JobKind.Area, "op.overlay"), V("fill", "tapestry", "Recolour", "tapestry", JobKind.Area, "op.tapestry"),
        ]),
        new("shapes", 2, "Shapes", "Shapes", "Place a ball, column, arch or room where you aim.", ShaperTabs.Shape, "shapes",
            ShapeChoices.All.Select(s => V("shapes", s.Masonry is { } m ? "masonry." + m : s.Id, s.Name, s.Id, JobKind.Aimed, "shape." + (s.Masonry?.ToString() ?? s.Id), s.Masonry?.ToString())).ToArray()),
        new("ground", 3, "Ground", "Ground", "Raise, dig, smooth or paint the ground.", ShaperTabs.Brush, "ground",
        [
            V("ground", "add", "Raise", "brush", JobKind.Brush, "brush.add", "add"), V("ground", "dig", "Dig", "brush", JobKind.Brush, "brush.dig", "dig"),
            V("ground", "smooth", "Smooth", "brush", JobKind.Brush, "brush.smooth", "smooth"), V("ground", "flatten", "Level", "brush", JobKind.Brush, "brush.flatten", "flatten"),
            V("ground", "paint", "Paint", "brush", JobKind.Brush, "brush.paint", "paint"), V("ground", "replace", "Swap material", "brush", JobKind.Brush, "brush.replace", "replace"),
            V("ground", "area.smooth", "Smooth", "smooth", JobKind.Area, "brush.smooth", group: "area", tab: ShaperTabs.Shape),
            V("ground", "area.flatten", "Level", "flatten", JobKind.Area, "brush.flatten", group: "area", tab: ShaperTabs.Shape),
            V("ground", "area.raise", "Raise", "raise", JobKind.Area, "brush.add", group: "area", tab: ShaperTabs.Shape),
            V("ground", "area.lower", "Lower", "lower", JobKind.Area, "brush.dig", group: "area", tab: ShaperTabs.Shape),
        ]),
        new("props", 4, "Props", "Props", "Place furniture, lights and decorations.", ShaperTabs.Props, "props", []),
        new("blueprints", 5, "Blueprints", "Yours · This server · Crucible", "Place a saved build: yours, this server's or Crucible's.", ShaperTabs.Schematics, "blueprints", [], Width: 900),
        new("copy", 6, "Copy & paste", "Copy & paste", "Copy the marked area and place copies.", ShaperTabs.Clipboard, "copy",
        [
            V("copy", "copy", "Copy", "copy", JobKind.Action, "op.copy"), V("copy", "cut", "Cut", "cut", JobKind.Area, "op.cut"),
            V("copy", "paste", "Paste", "paste", JobKind.Aimed, "op.paste"), V("copy", "stack", "Repeat", "stack", JobKind.Area, "op.stack"),
            V("copy", "move", "Move", "move", JobKind.Area, "op.move"),
        ], Main: 3),
        new("area", 7, "Area", "Area", "Change the marked area's shape or size.", ShaperTabs.Select, "area",
        [
            V("area", "cuboid", "Box", "sel", JobKind.Action, "sel.cuboid", "cuboid"), V("area", "sphere", "Ball", "sel", JobKind.Action, "sel.sphere", "sphere"),
            V("area", "ellipsoid", "Oval", "sel", JobKind.Action, "sel.ellipsoid", "ellipsoid"), V("area", "cylinder", "Round column", "sel", JobKind.Action, "sel.cylinder", "cylinder"),
            V("area", "polygon", "Outline", "sel", JobKind.Action, "sel.polygon", "polygon"),
            V("area", "curve", "Curve", "sel", JobKind.Action, "sel.curve", "curve"),
        ]),
        new("history", 8, "History", "History", "Undo, redo or go back to an earlier change.", ShaperTabs.History, "history",
        [
            V("history", "undo", "Undo", "undo", JobKind.Action, "op.undo"), V("history", "redo", "Redo", "redo", JobKind.Action, "op.redo"),
        ], Main: 2),
    ]);

    public static IReadOnlyList<ShaperJob> Pills { get; } = Tabbed(
    [
        new("chests", 0, "Loot chests", "World admin", "Set up loot chests.", ShaperTabs.Chests, "chests", [], Width: 640),
        new("zones", 0, "Zones", "World admin", "Mark zones with their own building rules.", ShaperTabs.Zones, "zones", [], Width: 640),
        new("tuning", 0, "Tool tuning", "World admin", "Tune tools and blocks for this server.", ShaperTabs.Tuning, "tuning", [], Width: 640),
        new("settings", 0, "Settings", "Kiln Shaper", "Preview detail, saving and kept areas.", ShaperTabs.Settings, "settings", [], Width: 940),
    ]);

    public static ShaperJob? ByNumber(int number) => number is >= 1 and <= 8 ? Ring[number - 1] : null;
    public static ShaperJob? ById(string id) => Ring.Concat(Pills).FirstOrDefault(j => j.Id == id);
    public static bool Allowed(JobVariant variant, ShaperGrant grant) => grant.CanUse && (grant.Tabs & variant.Tab) != 0;
    public static bool Allowed(ShaperJob job, ShaperGrant grant) =>
        grant.CanUse && ((grant.Tabs & job.Tab) != 0 || job.Variants.Any(v => v.Tab != ShaperTabs.None && Allowed(v, grant)));
    public static IEnumerable<ShaperJob> VisiblePills(ShaperGrant grant) => Pills.Where(p => Allowed(p, grant));
    /// <summary>The plain reason a job is greyed out.</summary>
    public static string Why(ShaperJob job, ShaperGrant grant) =>
        !grant.CanUse ? (string.IsNullOrWhiteSpace(grant.Text) ? "Kiln Shaper isn't available to you here." : grant.Text)
        : Allowed(job, grant) ? "" : "Your group can't use " + job.Title.ToLowerInvariant() + " on this server.";

    /// <summary>A variant without its own tab uses its job's.</summary>
    private static ShaperJob[] Tabbed(ShaperJob[] jobs) =>
        jobs.Select(j => j with { Variants = j.Variants.Select(v => v.Tab == ShaperTabs.None ? v with { Tab = j.Tab } : v).ToArray() }).ToArray();
}
