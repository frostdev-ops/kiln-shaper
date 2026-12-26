using Kiln;
using KilnShaper.Ops;
using KilnShaper.Panel;
using KilnShaper.Preview;
using KilnShaper.Props;
using KilnShaper.Selections;

namespace KilnShaper.Client;

// What the player holds in Shaper mode, worked out once for everything that shows it.
//
// Who reads it: the badge, the strip and the hint row. Whatever else names the tool, its state, its keys or "Place it" reads
//   it too and works nothing out again. ShaperClient.Hand has it; the panel is given it (IShaperPanel.InHand). Any thread.
// Who makes it: HandReader, on the client's tick. While nothing in it changed, it is the same object.
// Who fills it: a tool says what it is with IShaperTool.InHand; one that doesn't is read by its type (HandReader.Described).
//   The panel adds its area tool (AreaInHand) and its preview (PreviewInHand). The aim and the keys of the moment are added here.
// A new tool: return a HandTool from InHand (keep it until a value changes: it is read every tick) and give it a word in HandWords.

/// <summary>What kind of thing is in the hand.</summary>
public enum HandKind
{
    /// <summary>Nothing (Select): the clicks mark an area.</summary>
    Nothing,
    /// <summary>A tool for the marked area (Walls, Clear, Smooth area). The clicks still mark the area.</summary>
    AreaTool,
    /// <summary>A shape that follows the crosshair.</summary>
    Shape,
    ClearCube,
    /// <summary>The copy.</summary>
    Paste,
    /// <summary>A Blueprint being placed.</summary>
    Blueprint,
    /// <summary>The props tool.</summary>
    Prop,
    /// <summary>An object picked up or copied from the world.</summary>
    HeldObject,
    Brush,
    /// <summary>An Outline is being drawn.</summary>
    Outline,
    /// <summary>A Curve is being drawn.</summary>
    Curve,
}

/// <summary>How far the change is.</summary>
public enum HandPhase
{
    /// <summary>No preview: what is in the hand follows the crosshair.</summary>
    Following,
    /// <summary>The preview is being built, or built again after a turn or a lift. Enter waits for it.</summary>
    Building,
    /// <summary>Enter makes it now.</summary>
    Ready,
    /// <summary>It is being made (<see cref="HandPreview.Percent"/>).</summary>
    Running,
    /// <summary>The server just turned it down (as long as the strip shows that), or the preview can't be placed where it is.</summary>
    Refused,
}

/// <summary>Where the crosshair is.</summary>
public enum HandAim { None, InAir, OnPreview, Elsewhere }

/// <summary>What the keys do for what is in the hand (<see cref="HandState.KeyFor"/> names the player's key).</summary>
[Flags]
public enum HandKeys
{
    None = 0,
    Turn = 1,
    Mirror = 2,
    /// <summary>With no tool armed: the marked area grows or shrinks on every side.</summary>
    Size = 4,
    /// <summary>Held with the wheel: up and down. With no tool armed: the marked area.</summary>
    Lift = 8,
    /// <summary>The wheel moves it nearer or farther.</summary>
    Distance = 16,
    Strength = 32,
    TakeMaterial = 64,
    /// <summary>Its preview follows the crosshair again.</summary>
    PickUpAgain = 128,
    /// <summary>A prop: turned in fine steps, on the strength keys.</summary>
    FineTurn = 256,
}

public enum HandMaterialKind
{
    /// <summary>It needs none, or none is picked yet.</summary>
    None,
    /// <summary>The ground's own.</summary>
    Own,
    One,
    Mix,
    Water,
    Air,
}

/// <summary>The material as a value.</summary>
/// <param name="Id">The material number of <see cref="HandMaterialKind.One"/>.</param>
/// <param name="Mix">The mix as requests send it: "9:2,12:1".</param>
public readonly record struct HandMaterial(HandMaterialKind Kind, byte Id = 0, string? Mix = null)
{
    /// <summary>The material in a request's settings.</summary>
    internal static HandMaterial Of(IReadOnlyDictionary<string, string>? settings)
    {
        string? pattern = settings?.GetValueOrDefault(ShaperToolIds.Pattern), one = settings?.GetValueOrDefault(ShaperToolIds.Material);
        if (pattern?.Contains(',') == true) return new(HandMaterialKind.Mix, Mix: pattern);
        if (one == "water") return new(HandMaterialKind.Water);
        if (one == "air") return new(HandMaterialKind.Air);
        byte id = BrushLook.FirstMaterial(pattern);
        if (id == 0) id = BrushLook.FirstMaterial(one);
        return id == 0 ? new(HandMaterialKind.Own) : new(HandMaterialKind.One, id);
    }
}

/// <summary>What a tool says of itself. Sizes are cells, as the tool's own words count them.</summary>
/// <param name="Id">What it asks the server for ("walls", "sphere", "paste"; a brush: "brush.add"): <see cref="HandWords.Make"/>.</param>
/// <param name="Name">Its plain name ("Walls").</param>
public readonly record struct HandTool(HandKind Kind, string Id, string Name)
{
    /// <summary>The name with its values, in one line ("Ball · size 4"); the name alone when it has none.</summary>
    public string Summary { get; init; } = Name;
    /// <summary>What a left click does. Shown for a tool that has no values.</summary>
    public string? Click { get; init; }
    /// <summary>What it does where it is, in place of "Follows your crosshair", for a tool that doesn't.</summary>
    public string? State { get; init; }
    /// <summary>The keys that always work for it; the reader adds those of the moment.</summary>
    public HandKeys Keys { get; init; }
    public double? Size { get; init; }
    /// <summary>How big the copy or the Blueprint is as it is turned now: width, height and depth, as a box at 0,0,0. Null: a tool without
    /// one, or not known (nothing copied, a server that doesn't say).</summary>
    public CellBox? Extent { get; init; }
    public int? Height { get; init; }
    /// <summary>0 to 1.</summary>
    public double? Strength { get; init; }
    /// <summary>Cells above (below) the aim.</summary>
    public int Lift { get; init; }
    /// <summary>A prop's turn about the upright axis in degrees, as the Props card shows it.</summary>
    public double Yaw { get; init; }
    public HandMaterial Material { get; init; }
    /// <summary>A brush that swaps one material for another, before the player has said which one: a hold only asks for it.</summary>
    public bool WantsChange { get; init; }
    /// <summary>Metres to what follows the crosshair, for a tool that keeps its own distance (props); null: the aim point's.</summary>
    public double? Distance { get; init; }
}

/// <summary>The preview on screen, or the change being made.</summary>
/// <param name="Percent">How much of a running change is done.</param>
/// <param name="Id">What Enter makes, as <see cref="HandTool.Id"/>. It can be something else than the hand holds (Ctrl+X).</param>
/// <param name="Box">The cells it covers, where the client knows them.</param>
/// <param name="OfHand">It came from the tool in the hand, so a right click picks that up again.</param>
public readonly record struct HandPreview(HandPhase Phase, int Percent = 0, string? Id = null, CellBox? Box = null, bool OfHand = false)
{
    /// <summary>The cell the crosshair was on when the player set it down. Q + wheel can lift the preview away from it.</summary>
    public CellPos? SetDownAt { get; init; }

    /// <summary>For a copy that lines up with the last piece: what a click sets down now. A big one can stand far above or below the cell
    /// that was aimed at, and every cell beside the last piece means the same place.</summary>
    internal KilnShaper.Preview.AimShape? LinesUp { get; init; }

    /// <summary>Whether a click aimed there means this preview: the view ray meets its box before it meets the world, the aimed cell is
    /// in it or beside it, it is the cell it was set down at, or a click there would line it up where it stands. The hint row and the
    /// tools both ask here, so a click does what the hint says.</summary>
    /// <param name="inAir">The crosshair met nothing, so the ray goes on past the aim point. Otherwise a preview behind the hill or the
    /// wall in the crosshair isn't meant.</param>
    public bool IsAimedAt(CellPos cell, AimRay? ray, in ShaperGrid grid, bool inAir = false) =>
        SetDownAt == cell || Box is { } box && (Near(box, cell) || ray is { } r && Meets(box, r, grid, inAir ? double.PositiveInfinity : Along(r, cell, grid)) ||
            LinesUp is { } next && next.Box(cell, out var side) == box && side is not null);

    /// <summary>Cells round the preview that still count as it.</summary>
    internal const int Slack = 1;

    private static bool Near(in CellBox b, CellPos c) =>
        Within(c.X, b.X, b.SizeX) && Within(c.Y, b.Y, b.SizeY) && Within(c.Z, b.Z, b.SizeZ);
    private static bool Within(long at, long low, long size) => at >= low - Slack && at < low + size + Slack;

    // How far along the ray the aimed cell ends.
    private static double Along(in AimRay ray, CellPos cell, in ShaperGrid grid)
    {
        var at = grid.CenterOf(cell);
        return (at.X - ray.Origin.X) * ray.Direction.X + (at.Y - ray.Origin.Y) * ray.Direction.Y + (at.Z - ray.Origin.Z) * ray.Direction.Z
            + (Slack + 1) * grid.CellSize;
    }

    // The part of the ray inside the box on all three axes, no farther than "to". A ray that starts inside meets it.
    private static bool Meets(in CellBox b, in AimRay ray, in ShaperGrid grid, double to)
    {
        double from = 0, size = grid.CellSize;
        if (to < 0) return false;
        return Clip(ray.Origin.X, ray.Direction.X, grid.Origin.X + b.X * size, b.SizeX * size, ref from, ref to) &&
            Clip(ray.Origin.Y, ray.Direction.Y, grid.Origin.Y + b.Y * size, b.SizeY * size, ref from, ref to) &&
            Clip(ray.Origin.Z, ray.Direction.Z, grid.Origin.Z + b.Z * size, b.SizeZ * size, ref from, ref to);
    }
    private static bool Clip(double origin, double direction, double low, double length, ref double from, ref double to)
    {
        if (Math.Abs(direction) < 1e-9) return origin >= low && origin <= low + length;
        double a = (low - origin) / direction, b = (low + length - origin) / direction;
        from = Math.Max(from, Math.Min(a, b));
        to = Math.Min(to, Math.Max(a, b));
        return from <= to;
    }
}

/// <summary>What the player holds now. Never changes: another one replaces it.</summary>
public sealed class HandState
{
    internal HandState(IShaperTool? armed, in HandTool tool, in HandPreview preview, HandAim aim, double? airMetres, ShaperFace? wheelSide,
        HandKeys keys, string? make, ShortcutMap shortcuts)
    {
        Armed = armed;
        Tool = tool;
        Preview = preview;
        Aim = aim;
        AirMetres = airMetres;
        WheelSide = wheelSide;
        Keys = keys;
        Make = make;
        Shortcuts = shortcuts;
        Title = tool.Kind == HandKind.AreaTool ? tool.Summary : tool.Name;
        Values = armed is null ? null : tool.Summary == tool.Name ? tool.Click ?? tool.Summary : AfterName(tool);
    }

    /// <summary>Whether a record of these would say the same. A new value above joins this list.</summary>
    internal bool Says(IShaperTool? armed, in HandTool tool, in HandPreview preview, HandAim aim, double? airMetres, ShaperFace? wheelSide,
        HandKeys keys, string? make, ShortcutMap shortcuts) =>
        ReferenceEquals(Armed, armed) && Tool == tool && Preview == preview && Aim == aim && AirMetres == airMetres && WheelSide == wheelSide &&
        Keys == keys && Make == make && ReferenceEquals(Shortcuts, shortcuts);

    /// <summary>The tool the clicks go to: the panel's or a feature's. Null: they mark the area.</summary>
    public IShaperTool? Armed { get; }
    public HandTool Tool { get; }
    public HandKind Kind => Tool.Kind;
    public string Name => Tool.Name;
    public HandPreview Preview { get; }
    public HandPhase Phase => Preview.Phase;
    public HandAim Aim { get; }
    /// <summary>How far away the aim point in the air is; null when the crosshair meets something.</summary>
    public double? AirMetres { get; }
    /// <summary>With no tool armed and an area marked: the side the wheel moves.</summary>
    public ShaperFace? WheelSide { get; }
    /// <summary>What the keys do for it now.</summary>
    public HandKeys Keys { get; }
    public bool Can(HandKeys key) => (Keys & key) != 0;
    /// <summary>The word for making it: "Place it", "Fill it". Null when there is nothing to make (Select, a brush).</summary>
    public string? Make { get; }

    /// <summary>The strip's first line: the name; an area tool with "marked area".</summary>
    public string Title { get; }
    /// <summary>The strip's second line for an armed tool: its values, or what a click does when it has none.</summary>
    public string? Values { get; }

    /// <summary>The player's keys when it was made.</summary>
    internal ShortcutMap Shortcuts { get; }

    /// <summary>The player's own key for one of <see cref="Keys"/> ("R", "Shift + wheel"), with their controller button. Null: it
    /// has none. Picking up again is the right button, unless the player gave that a key.</summary>
    internal string? KeyFor(HandKeys key) => key switch
    {
        HandKeys.Turn => Shortcuts.Named("rotate"),
        HandKeys.Mirror => Shortcuts.Named("mirror"),
        HandKeys.Size => Shortcuts.NamedPair("grow", "shrink", ShaperLocale.Get("wheel_keys.size")),
        HandKeys.Lift => Shortcuts.Named("height"),
        HandKeys.Distance => Shortcuts.NamedPair("up", "down", ShaperLocale.Get("wheel_keys.direction")),
        HandKeys.Strength or HandKeys.FineTurn => Shortcuts.NamedPair("stronger", "weaker", ShaperLocale.Get("wheel_keys.strength")),
        HandKeys.TakeMaterial => Shortcuts.Named("sample"),
        HandKeys.PickUpAgain => Shortcuts.Named("secondary"),
        _ => null,
    };

    // "Ball · size 4" after "Ball": the strip has the name in its first line.
    private static string AfterName(in HandTool tool)
    {
        const string between = " · ";
        int at = tool.Name.Length;
        return tool.Summary.StartsWith(tool.Name, StringComparison.Ordinal) && string.CompareOrdinal(tool.Summary, at, between, 0, between.Length) == 0
            ? tool.Summary[(at + between.Length)..] : tool.Summary;
    }
}

/// <summary>The words for making it, one text per tool, so that the hint row, the strip and the card's button say the same.</summary>
public static class HandWords
{
    /// <summary>Clear floating bits: the server knows it as Smooth with a setting, the player as a tool of its own.</summary>
    internal const string Fragments = "fragments";
    /// <summary>Anything else that is put where the player aims.</summary>
    internal const string Place = "place";
    /// <summary>The settings of a page: a zone's, an altar's, a chest's, a game tool's.</summary>
    internal const string Save = "save";

    private static readonly HashSet<string> Shapes = new(ShapeChoices.All.Select(s => s.Id), StringComparer.Ordinal);

    /// <summary>The <see cref="HandTool.Id"/> of a request. <paramref name="action"/>: what a page of the world tools asks for.</summary>
    internal static string IdOf(string operation, string? material, string? fragments, string? action = null) =>
        operation == "smooth" && fragments == "yes" ? Fragments
        : operation == "set" && material == "0" ? "excavate" // the Delete key
        : operation == "chest" && action == "place" ? Place
        : (operation, action) is ("chest", "clear") or ("zone", "remove") ? ShaperJobs.RemoveObjects
        : operation is "chest" or "zone" or "altar" or "tuning" ? Save
        : operation;

    /// <summary>Whether the operation puts something into the world ("Made."), rather than changing or taking away what is there ("Done.").</summary>
    internal static bool Builds(string? operation) =>
        operation is "set" or "fill" or "walls" or "floor" or "ceiling" or "outline" or "overlay" or "path" or "raise" or "stack" or "paste"
            or "prop-place" or "prop-duplicate" or WaterOps.WaterIds.Set or WaterOps.WaterIds.Fill
        || operation is not null && Shapes.Contains(operation);

    /// <summary>"Place it" for what is in the hand, the area tool's own verb otherwise. Null: nothing is made in one go.</summary>
    public static string? Make(string? id) => id switch
    {
        null or "" or "curve" or "polygon" => null,
        "set" => ShaperLocale.Get("hand.make.set"),
        "replace" => ShaperLocale.Get("hand.make.replace"),
        "walls" => ShaperLocale.Get("hand.make.walls"),
        "floor" => ShaperLocale.Get("hand.make.floor"),
        "ceiling" => ShaperLocale.Get("hand.make.ceiling"),
        "outline" => ShaperLocale.Get("hand.make.outline"),
        "excavate" => ShaperLocale.Get("hand.make.excavate"),
        "clearcube" => ShaperLocale.Get("hand.make.clearcube"),
        "hollow" => ShaperLocale.Get("hand.make.hollow"),
        "drain" => ShaperLocale.Get("hand.make.drain"),
        ShaperJobs.RemoveObjects => ShaperLocale.Get("hand.make.objects"),
        "overlay" => ShaperLocale.Get("hand.make.overlay"),
        "path" => ShaperLocale.Get("hand.make.path"),
        "tapestry" => ShaperLocale.Get("hand.make.tapestry"),
        "smooth" => ShaperLocale.Get("hand.make.smooth"),
        Fragments => ShaperLocale.Get("hand.make.fragments"),
        "flatten" => ShaperLocale.Get("hand.make.flatten"),
        "raise" => ShaperLocale.Get("hand.make.raise"),
        "lower" => ShaperLocale.Get("hand.make.lower"),
        "cut" => ShaperLocale.Get("hand.make.cut"),
        "stack" => ShaperLocale.Get("hand.make.stack"),
        "move" => ShaperLocale.Get("hand.make.move"),
        "undo" => ShaperLocale.Get("hand.make.undo"),
        "redo" => ShaperLocale.Get("hand.make.redo"),
        "release" => ShaperLocale.Get("hand.make.release"),
        Save => ShaperLocale.Get("hand.make.save"),
        Place or "paste" or "prop-place" or "prop-move" or "prop-rotate" or "prop-duplicate" => ShaperLocale.Get("hand.make.place"),
        _ when Shapes.Contains(id) => ShaperLocale.Get("hand.make.place"),
        _ when id.StartsWith("brush", StringComparison.Ordinal) => null,
        _ => ShaperLocale.Get("hand.make.other"),
    };

    /// <summary>A text that differs between languages and costs nothing to read: kept words are made again when it changes.</summary>
    internal static string Language => ShaperLocale.Get("badge.mark_area");
}

/// <summary>Makes the <see cref="HandState"/>. Client tick.</summary>
internal sealed class HandReader(IShaperSession session)
{
    private HandState? now;
    private (BrushDabTool Of, IReadOnlyDictionary<string, string> Settings, int Lift, string Language, HandTool Is)? brushKept;

    /// <summary>What the player holds now: the last record again while nothing in it changed.</summary>
    /// <param name="armed">The tool the clicks go to.</param>
    /// <param name="area">The panel's area tool; counts only with no tool armed.</param>
    /// <param name="aim">Where the crosshair is.</param>
    /// <param name="airDistance">How far away the wheel has put the aim point in the air.</param>
    /// <param name="marked">An area is marked.</param>
    /// <param name="wheelSide">The side of it the wheel moves now; null when the wheel does something else.</param>
    /// <param name="marks">The shape the two clicks mark.</param>
    public HandState Read(IShaperTool? armed, HandTool? area, in HandPreview preview, ShaperTarget? aim, double airDistance, bool marked,
        ShaperFace? wheelSide, AreaForm marks, ShortcutMap shortcuts)
    {
        var tool = armed is not null ? armed.InHand ?? Described(armed) : area ?? Nothing(marks);
        double? metres = aim is not { IsAvailable: true } ? null : tool.Distance ?? (aim.InAir ? airDistance : null);
        var keys = tool.Keys;
        // A brush only lands on ground, and a marked area has the wheel for itself.
        if (metres is not null && tool.Kind != HandKind.Brush && !(armed is null && marked)) keys |= HandKeys.Distance;
        if (armed is null && marked) keys |= HandKeys.Size | HandKeys.Lift;
        if (preview.OfHand) keys |= HandKeys.PickUpAgain;
        var where = Where(aim, preview, armed is null || preview.OfHand);
        string? make = HandWords.Make(preview.Id ?? tool.Id);
        if (now is { } same && same.Says(armed, tool, preview, where, metres, wheelSide, keys, make, shortcuts)) return same;
        return now = new(armed, tool, preview, where, metres, wheelSide, keys, make, shortcuts);
    }

    /// <summary>Whether the crosshair is on the preview (<see cref="HandPreview.IsAimedAt"/>). With a tool in the hand only that
    /// tool's own preview counts: a click on another one doesn't make it.</summary>
    private HandAim Where(ShaperTarget? aim, in HandPreview preview, bool counts) =>
        aim is not { IsAvailable: true } a ? HandAim.None
        : counts && preview.IsAimedAt(a.Cell, a.Ray, session.Grid, a.InAir) ? HandAim.OnPreview
        : a.InAir ? HandAim.InAir : HandAim.Elsewhere;

    /// <summary>Mark area. The badge names the shape the clicks mark, a plain box aside.</summary>
    private static HandTool Nothing(AreaForm marks)
    {
        string select = ShaperLocale.Get("badge.mark_area");
        return new(HandKind.Nothing, "", select) { Summary = marks is AreaForm.Box or AreaForm.Curve ? select : AreaGuide.Label(marks) };
    }

    /// <summary>A tool that doesn't say what it is (<see cref="IShaperTool.InHand"/>), by its type.</summary>
    private HandTool Described(IShaperTool tool)
    {
        switch (tool)
        {
            case BrushDabTool brush: return Brush(brush);
            case CurveTool: return Words(HandKind.Curve, "curve", HandKeys.Size | HandKeys.Strength);
            case OutlineTool: return Words(HandKind.Outline, "polygon", HandKeys.Size);
            default: return tool.RepeatPerSecond > 0 ? Words(HandKind.Brush, "brush", 0) : Words(HandKind.Shape, HandWords.Place, 0);
        }
        HandTool Words(HandKind kind, string id, HandKeys keys) => new(kind, id, tool.Name) { Summary = tool.Summary, Click = tool.ClickHint, Keys = keys };
    }

    private HandTool Brush(BrushDabTool brush)
    {
        var settings = brush.Settings; // never edited in place: a change is another dictionary
        int lift = brush.Lift;
        string language = HandWords.Language;
        if (brushKept is { } kept && ReferenceEquals(kept.Of, brush) && ReferenceEquals(kept.Settings, settings) && kept.Lift == lift && kept.Language == language)
            return kept.Is;
        var look = BrushLook.Of(settings, lift);
        var made = new HandTool(HandKind.Brush, "brush." + look.Kind, brush.Name)
        {
            Summary = brush.Summary, Click = brush.ClickHint, Size = look.Size, Strength = look.Strength, Lift = lift,
            // With Dig, Smooth and Level the middle button takes up Paint instead: nothing this tool does.
            Keys = HandKeys.Size | HandKeys.Strength | HandKeys.Lift | (Panel.ShaperPanel.TakesMaterial(look.Kind) ? HandKeys.TakeMaterial : 0),
            Material = look.Kind switch
            {
                "dig" => default,
                "smooth" or "flatten" => new(HandMaterialKind.Own),
                _ => HandMaterial.Of(settings),
            },
            WantsChange = BrushLook.WantsChange(settings),
        };
        brushKept = (brush, settings, lift, language, made);
        return made;
    }
}
