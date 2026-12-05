using System.Text;
using KilnShaper.Protocol;

namespace KilnShaper.Operations;

/// <summary><c>wand</c>: gives the player a Shaper Wand (s1-tools: held, its clicks set the corners with no Shaper mode
/// needed). Where the item is not defined (no Kiln blocks here) it turns Shaper mode on instead, as before. <c>wand mode</c>
/// turns Shaper mode on, <c>wand off</c> off: the server answers with <c>mode=on|off</c> and the client switches.</summary>
public sealed class WandOperation : ShaperOperation
{
    /// <summary>The result's data key the client reads.</summary>
    public const string ModeKey = "client.mode";

    /// <inheritdoc/>
    public override string Id => "wand";

    /// <inheritdoc/>
    public override string DisplayName => "Shaper Wand";

    /// <inheritdoc/>
    public override ShaperTabs Tab => ShaperTabs.Select;

    /// <inheritdoc/>
    public override OperationTraits Traits => OperationTraits.Free;

    /// <inheritdoc/>
    public override string Usage => "wand [mode|off]";

    /// <inheritdoc/>
    public override async Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        string? word = ctx.Args.Positional(0);
        bool off = word is not null && (word.Equals("off", StringComparison.OrdinalIgnoreCase) || word == "0");
        bool mode = word is not null && (word.Equals("mode", StringComparison.OrdinalIgnoreCase) || word.Equals("on", StringComparison.OrdinalIgnoreCase));
        if (!off && !mode && Tools.ShaperWandItem.Id is not null)
        {
            if (Tools.ShaperWandItem.InBag(ctx.Caller.Player))
                return OperationOutcome.Done("You already have a Shaper Wand in your bag. Hold it to use Shaper.");
            var why = await Tools.ShaperWandItem.Give(ctx.Caller.Player);
            return why is null
                ? OperationOutcome.Done("A Shaper Wand is in your bag. Hold it: left click sets corner 1, right click corner 2, Shift and the mouse wheel grow or shrink the selection.")
                : OperationOutcome.Refused(RefusalCode.Failed, why);
        }
        var data = new ShaperArgs().Set(ModeKey, off ? "off" : "on");
        return OperationOutcome.Done(off ? "Shaper mode is off." : "Shaper mode is on. Left click sets corner 1, right click corner 2; press your Shaper key (T) to stop.", data: data);
    }
}

/// <summary><c>help</c>: the actions the player may use, with how to type them.</summary>
public sealed class HelpOperation(Server.ShaperServices services) : ShaperOperation
{
    /// <inheritdoc/>
    public override string Id => "help";

    /// <inheritdoc/>
    public override string DisplayName => "Help";

    /// <inheritdoc/>
    public override ShaperTabs Tab => ShaperTabs.None;

    /// <inheritdoc/>
    public override OperationTraits Traits => OperationTraits.Read | OperationTraits.Public;

    /// <inheritdoc/>
    public override string Usage => "help [group|action] [page]";

    // Kiln's plain chat clips at 1,024 UTF-8 bytes, not characters. Leave room for its prefix, the page title and navigation.
    private const int BodyBytes = 600;
    private sealed record HelpGroup(string Key, string Label, ShaperTabs Tab, string[] First);
    private static readonly HelpGroup[] Groups =
    [
        new("select", "Select", ShaperTabs.Select, ["pos1", "pos2", "sel", "curve", "wand", "expand", "contract", "shift"]),
        new("fill", "Fill and shape", ShaperTabs.Shape, ["set", "replace", "fill", "drain", "sphere", "cyl", "walls", "outline"]),
        new("brushes", "Brushes", ShaperTabs.Brush, ["brush"]),
        new("clipboard", "Clipboard", ShaperTabs.Clipboard, ["copy", "paste", "cut", "rotate", "flip", "stack", "move"]),
        new("blueprints", "Blueprints", ShaperTabs.Schematics, ["schem"]),
        new("props", "Props", ShaperTabs.Props, ["prop"]),
        new("zones", "Zones", ShaperTabs.Zones, ["zone"]),
        new("history", "History", ShaperTabs.History, ["undo", "redo", "history"]),
        new("chests", "Chests", ShaperTabs.Chests, ["chest"]),
        new("tuning", "Tuning", ShaperTabs.Tuning, ["tuning"]),
        new("settings", "Settings", ShaperTabs.Settings, ["kept", "release"]),
    ];

    /// <inheritdoc/>
    public override Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        if (!ctx.Grant.CanUse) return Done(ctx.Grant.Text);
        if (!OperationArgs.Count(ctx.Args, "page", 1, 1, 1, int.MaxValue, out int page))
            return No(RefusalCode.BadArguments, "The help page must be a whole number starting at 1.");
        string topic = (ctx.Args.NamedOr("topic", 0) ?? "").Trim().ToLowerInvariant();
        topic = topic switch { "shape" or "shapes" => "fill", "selection" => "select", "schematic" or "schematics" or "blueprint" or "bp" => "blueprints", _ => topic };
        var operations = services.Registry.All.Where(o => !services.Registry.IsStub(o.Id) && !o.Id.Contains('.')).ToArray();
        bool Visible(IShaperOperation op) => op.Tab == ShaperTabs.None || (ctx.Grant.Tabs & op.Tab) != 0;
        // s4-water: water shows only to players with its nodes (shaper.water.fill / .drain).
        bool fillWater = ctx.Has(WaterOps.WaterIds.FillNode), drainWater = ctx.Has(WaterOps.WaterIds.DrainNode);
        bool WaterAllowed(IShaperOperation op) => op.PermissionNode switch
        {
            WaterOps.WaterIds.FillNode => fillWater,
            WaterOps.WaterIds.DrainNode => drainWater,
            _ => true,
        };
        string title;
        var entries = new List<string>();
        if (topic.Length == 0)
        {
            title = "Groups";
            foreach (var group in Groups.Where(g => (ctx.Grant.Tabs & g.Tab) != 0))
            {
                string quick = group.Key switch { "select" => "/sh pos1, /sh pos2. ", "fill" => "/sh set, /sh sphere. ", _ => "" };
                entries.Add($"{group.Label}: {quick}/sh help {group.Key}");
            }
            entries.Add("For one action: /sh help <action>. Use /sh help <group> <page> for more.");
        }
        else if (Groups.FirstOrDefault(g => g.Key == topic) is { } group)
        {
            if ((ctx.Grant.Tabs & group.Tab) == 0) return No(RefusalCode.TabNotAllowed, "Your group can't use those actions.");
            title = group.Label;
            var matching = operations.Where(o => o.Tab == group.Tab && Visible(o) && WaterAllowed(o))
                .OrderBy(o => Array.IndexOf(group.First, o.Id) is var i && i >= 0 ? i : int.MaxValue)
                .ThenBy(o => o.Id, StringComparer.Ordinal);
            entries.AddRange(matching.Select(o => "/sh " + o.Usage));
            // s4-water: water rides on set and fill (Kiln.Water), so it has no actions of its own to list.
            if (group.Key == "fill" && entries.Count > 0 && fillWater) entries.Insert(Math.Min(3, entries.Count), "/sh set water | /sh fill water [radius] [depth]");
            if (entries.Count == 0) entries.Add("No actions in this group are ready yet.");
        }
        else if (operations.FirstOrDefault(o => o.Id == topic) is { } action)
        {
            if (!Visible(action)) return No(RefusalCode.TabNotAllowed, "Your group can't use that action.");
            if (!WaterAllowed(action)) return No(RefusalCode.NoPermission, WaterOps.WaterIds.NoPermission);
            title = action.Id;
            entries.Add("/sh " + action.Usage);
            if (WaterHelp(action.Id, fillWater, drainWater) is { } water) entries.Add(water);
            if (ObjectHelp(action.Id) is { } objects) entries.Add(objects);
            // s7-curve: how a curve is drawn, in plain words.
            if (action.Id is "curve" or "sel") entries.Add(CurveHelp);
            if (action.Id == "brush")
                entries.Add("//brush gives you a Shaper Brush (once) and sets what it does; type only what you want to change, or //brush alone to see it. Size is the radius in cells (0 up; no limit unless your server sets one). Strength is 0 to 1 or a percentage (0.5 or 50%). Edges: edge=firm, fading or soft. Flatten levels to y=row when you give one (y=none: where each stroke starts). Hold the brush and left click to shape where you aim; Shift, Alt or Q with the mouse wheel change size, strength and height. Each held stroke is one undo step (Ctrl+Z to undo, Ctrl+Y to redo). Add at=x,y,z to apply one dab there at once.");
        }
        else return No(RefusalCode.BadArguments, "That help topic isn't ready or isn't known. Try /sh help for the groups.");
        var pages = Pack(entries);
        if (page > pages.Count) return No(RefusalCode.BadArguments, $"That help topic has {pages.Count} page{(pages.Count == 1 ? "" : "s")}. Start at page 1.");
        string next = page < pages.Count ? (topic.Length > 0 ? $" Next: /sh help {topic} {page + 1}." : $" Next: /sh help page={page + 1}.") : "";
        string text = $"Kiln Shaper help - {title} ({page}/{pages.Count}): {pages[page - 1]}{next} Every /sh action also works as //action.";
        return Done(text, new ShaperArgs().Set("page", page).Set("pages", pages.Count).Set("next", page < pages.Count ? page + 1 : -1));
    }

    /// <summary>s7-curve: the Curve lines of <c>/sh help curve</c> and <c>/sh help sel</c>.</summary>
    internal const string CurveHelp = "A Curve selection bends through points you place: //sel curve (or //sel curve flat for a level road or a wall), then left click where it should go, point by point, or hold the button and sweep to draw it freehand. Right click moves the nearest point, Shift + left click removes the last one, Shift + right click (or a click on the first point) closes it into a loop. Shift + wheel makes it thicker or thinner; Alt + wheel makes it bigger or smaller around the point you aim at. Typed: //curve add [x y z], undo, move, close, open, round, flat, radius=, width=, height=, size=, clear. Fill, replace, cut, copy, walls and Blueprint save all work on it.";

    /// <summary>The water lines of an action's help (s4-water) for a player with the fill and drain nodes as given, or
    /// null.</summary>
    internal static string? WaterHelp(string id, bool fill, bool drain)
    {
        string text = id switch
        {
            "set" => (fill ? "/sh set water fills the selection with water. Water flows, so it can spread past the area. " : "") +
                     (drain ? "/sh set air leaves water alone: use /sh drain." : ""),
            "fill" when fill => "/sh fill water [radius] [depth] fills the hole around you with water, up to your feet. The radius is in cells (8 if you leave it out).",
            "drain" when drain => "Takes the water out of your selection, or with a radius, out of the round area around you (radius in cells; your group's water height sets the largest). Lakes and rivers can flow back. /sh undo puts back what hasn't been refilled since.",
            _ => "",
        };
        return text.Length > 0 ? text.TrimEnd() : null;
    }

    /// <summary>What an area edit does with the objects in the area (props-clear), or null for other actions.</summary>
    internal static string? ObjectHelp(string id) => id switch
    {
        "set" => "/sh set air also removes the objects in the area: furniture, props, crafting stations, chests, trees, bushes, rocks and pickups. Add props=no to keep them. A chest or station with items stays unless you add confirm: its items go with it, and undo brings the items back.",
        "excavate" => "Clearing all (the default) also removes the objects in the area: furniture, props, crafting stations, chests, trees, bushes, rocks and pickups. ground or blocks leave them, and so does props=no. A chest or station with items stays unless you add confirm: its items go with it, and undo brings the items back.",
        "cut" or "move" => "Objects come along: furniture, props, crafting stations, chests, trees, bushes, rocks and pickups, each at its own spot, turn and size. Add props=no to leave them. A chest or station with items stays unless you add confirm: it comes along empty, and undo brings its items back.",
        "copy" or "paste" or "stack" => "Objects come along: furniture, props, crafting stations, chests, trees, bushes, rocks and pickups, each at its own spot, turn and size. Add props=no to leave them out. Chests are copied empty.",
        "prop-move" or "prop-rotate" or "prop-delete" => "Works on every object, not only the Props list: furniture, props, crafting stations, chests, trees, bushes, rocks and pickups. Flame Altars and objects with special settings stay where they are. A chest or station with items stays unless you add confirm: its items go with it, and undo brings the items back." +
            (id == "prop-move" ? HandsHelp : ""),
        "prop-duplicate" => "Works on every object, not only the Props list: furniture, props, crafting stations, chests, trees, bushes, rocks and pickups, each at its own size. Chests are copied empty." + HandsHelp,
        "prop-place" => "Or aim at an object with the Props tool out and press E (place more): its kind and size go into the placement tool.",
        _ => null,
    };

    /// <summary>prop-hands: the hands-on way, after the typed one.</summary>
    private const string HandsHelp = " Or by hand: in Shaper mode with the Props tool out, aim at an object and press F to pick it up or C to copy it, then put it down like a new prop (left click, then Enter); Esc puts it back.";

    private static List<string> Pack(IEnumerable<string> entries)
    {
        var pages = new List<string>();
        var body = new StringBuilder();
        int bytes = 0;
        foreach (string entry in entries)
        {
            int count = Encoding.UTF8.GetByteCount(entry);
            if (bytes > 0 && bytes + 3 + count <= BodyBytes) { body.Append(" | ").Append(entry); bytes += 3 + count; continue; }
            if (bytes > 0) { pages.Add(body.ToString()); body.Clear(); bytes = 0; }
            // One unusually long usage can span pages too; enumerate runes so a multibyte character is never split.
            foreach (var rune in entry.EnumerateRunes())
            {
                if (bytes + rune.Utf8SequenceLength > BodyBytes) { pages.Add(body.ToString()); body.Clear(); bytes = 0; }
                body.Append(rune.ToString()); bytes += rune.Utf8SequenceLength;
            }
        }
        if (body.Length > 0) pages.Add(body.ToString());
        if (pages.Count == 0) pages.Add("There are no actions to show.");
        return pages;
    }
}
