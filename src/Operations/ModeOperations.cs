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
                return OperationOutcome.Done(ShaperLocale.In(ctx.Language, "ops.wand.already_have"));
            var why = await Tools.ShaperWandItem.Give(ctx.Caller.Player, ctx.Language);
            return why is null
                ? OperationOutcome.Done(ShaperLocale.In(ctx.Language, "ops.wand.given"))
                : OperationOutcome.Refused(RefusalCode.Failed, why);
        }
        var data = new ShaperArgs().Set(ModeKey, off ? "off" : "on");
        return OperationOutcome.Done(off ? ShaperLocale.In(ctx.Language, "ops.wand.mode_off") : ShaperLocale.In(ctx.Language, "ops.wand.mode_on"), data: data);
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
    // A group's key is the word players type after /sh help; its name is chat.help.groups.<key>.
    private sealed record HelpGroup(string Key, ShaperTabs Tab, string[] First)
    {
        public string Label(string language) => ShaperLocale.In(language, "chat.help.groups." + Key); // text-keys: chat.help.groups.*
    }

    private static readonly HelpGroup[] Groups =
    [
        new("select", ShaperTabs.Select, ["pos1", "pos2", "sel", "polygon", "curve", "wand", "expand", "contract", "shift"]),
        new("fill", ShaperTabs.Shape, ["set", "replace", "fill", "clearcube", "path", "drain", "sphere", "cyl", "walls", "outline"]),
        new("brushes", ShaperTabs.Brush, ["brush"]),
        new("clipboard", ShaperTabs.Clipboard, ["copy", "paste", "cut", "rotate", "flip", "stack", "move"]),
        new("blueprints", ShaperTabs.Schematics, ["schem"]),
        new("props", ShaperTabs.Props, ["prop"]),
        new("zones", ShaperTabs.Zones, ["zone"]),
        new("history", ShaperTabs.History, ["undo", "redo", "history"]),
        new("chests", ShaperTabs.Chests, ["chest"]),
        new("tuning", ShaperTabs.Tuning, ["tuning"]),
        new("settings", ShaperTabs.Settings, ["kept", "release", "survival"]),
    ];

    /// <inheritdoc/>
    public override Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        if (!ctx.Grant.CanUse) return Done(ctx.Grant.Text);
        string language = ctx.Language;
        if (!OperationArgs.Count(ctx.Args, "page", 1, 1, 1, int.MaxValue, out int page))
            return No(RefusalCode.BadArguments, ShaperLocale.In(language, "chat.help.bad_page"));
        string topic = (ctx.Args.NamedOr("topic", 0) ?? "").Trim().ToLowerInvariant();
        topic = topic switch { "shape" or "shapes" => "fill", "selection" => "select", "schematic" or "schematics" or "blueprint" or "bp" => "blueprints", _ => topic };
        var operations = services.Registry.All.Where(o => !services.Registry.IsStub(o.Id) && !o.Id.Contains('.')).ToArray();
        bool Visible(IShaperOperation op) => op.Tab == ShaperTabs.None || (ctx.Grant.Tabs & op.Tab) != 0;
        // s4-water: water shows only to players with its nodes (shaper.water.fill / .drain).
        bool fillWater = ctx.Has(WaterOps.WaterIds.FillNode), drainWater = ctx.Has(WaterOps.WaterIds.DrainNode);
        // Any other action with a permission of its own (objects) shows only to players who have it too.
        bool Allowed(IShaperOperation op) => op.PermissionNode is not { } node || ctx.Has(node);
        string title;
        var entries = new List<string>();
        if (topic.Length == 0)
        {
            title = ShaperLocale.In(language, "chat.help.groups_title");
            foreach (var group in Groups.Where(g => operations.Any(o => o.Tab == g.Tab && Visible(o) && Allowed(o))))
            {
                string quick = group.Key switch { "select" => "/sh pos1, /sh pos2. ", "fill" => "/sh set, /sh sphere. ", _ => "" };
                entries.Add(ShaperLocale.In(language, "chat.help.group_entry", group.Label(language), quick, group.Key));
            }
            entries.Add(ShaperLocale.In(language, "chat.help.how"));
        }
        else if (Groups.FirstOrDefault(g => g.Key == topic) is { } group)
        {
            if ((ctx.Grant.Tabs & group.Tab) == 0) return No(RefusalCode.TabNotAllowed, ShaperLocale.In(language, "chat.help.group_not_allowed"));
            title = group.Label(language);
            var matching = operations.Where(o => o.Tab == group.Tab && Visible(o) && Allowed(o))
                .OrderBy(o => Array.IndexOf(group.First, o.Id) is var i && i >= 0 ? i : int.MaxValue)
                .ThenBy(o => o.Id, StringComparer.Ordinal);
            entries.AddRange(matching.Select(o => "/sh " + OperationText.Usage(o, language)));
            // s4-water: water rides on set and fill (Kiln.Water), so it has no actions of its own to list.
            if (group.Key == "fill" && entries.Count > 0 && fillWater) entries.Insert(Math.Min(3, entries.Count), ShaperLocale.In(language, "chat.help.water_usage"));
            if (group.Key == "blueprints" && entries.Count > 0) entries.Add(ShaperLocale.In(language, "chat.help.blueprints"));
            if (entries.Count == 0) entries.Add(ShaperLocale.In(language, "chat.help.group_empty"));
        }
        else if (operations.FirstOrDefault(o => o.Id == topic) is { } action)
        {
            if (!Visible(action)) return No(RefusalCode.TabNotAllowed, ShaperLocale.In(language, "chat.help.action_not_allowed"));
            if (!Allowed(action))
                return No(RefusalCode.NoPermission, action.PermissionNode is WaterOps.WaterIds.FillNode or WaterOps.WaterIds.DrainNode
                    ? WaterOps.WaterIds.NoPermissionIn(language) : ShaperLocale.In(language, "errors.no_permission", OperationText.Name(action, language)));
            title = action.Id;
            entries.Add("/sh " + OperationText.Usage(action, language));
            if (WaterHelp(action.Id, fillWater, drainWater, language) is { } water) entries.Add(water);
            if (ObjectHelp(action.Id, language) is { } objects) entries.Add(objects);
            // s7-curve: how a curve is drawn, in plain words.
            // How each area shape is made (corners, the sphere's centre and edge, outline points).
            if (action.Id is "sel" or "polygon" or "pos1" or "pos2") entries.Add(ShaperLocale.In(language, "chat.help.area"));
            if (action.Id is "curve" or "sel") entries.Add(ShaperLocale.In(language, "chat.help.curve"));
            if (action.Id == "brush")
                entries.Add(ShaperLocale.In(language, "chat.help.brush"));
            if (action.Id == "wand")
                entries.Add(ShaperLocale.In(language, "chat.help.wand"));
            if (action.Id == "schem")
                entries.Add(ShaperLocale.In(language, "chat.help.blueprints"));
        }
        else return No(RefusalCode.BadArguments, ShaperLocale.In(language, "chat.help.unknown_topic"));
        var pages = Pack(entries, language);
        if (page > pages.Count)
            return No(RefusalCode.BadArguments, pages.Count == 1 ? ShaperLocale.In(language, "chat.help.page_count_one", pages.Count)
                : ShaperLocale.In(language, "chat.help.page_count_other", pages.Count));
        string next = page < pages.Count
            ? " " + (topic.Length > 0 ? ShaperLocale.In(language, "chat.help.next_topic", topic, page + 1) : ShaperLocale.In(language, "chat.help.next_page", page + 1))
            : "";
        string text = ShaperLocale.In(language, "chat.help.page", title, page, pages.Count, pages[page - 1], next);
        return Done(text, new ShaperArgs().Set("page", page).Set("pages", pages.Count).Set("next", page < pages.Count ? page + 1 : -1));
    }

    /// <summary>The water lines of an action's help (s4-water) for a player with the fill and drain nodes as given, or
    /// null, in <paramref name="language"/> (null: English).</summary>
    internal static string? WaterHelp(string id, bool fill, bool drain, string? language = null)
    {
        string text = id switch
        {
            "set" => (fill ? ShaperLocale.In(language, "chat.help.water.set") + " " : "") +
                     (drain ? ShaperLocale.In(language, "chat.help.water.set_air") : ""),
            "fill" when fill => ShaperLocale.In(language, "chat.help.water.fill"),
            "drain" when drain => ShaperLocale.In(language, "chat.help.water.drain"),
            _ => "",
        };
        return text.Length > 0 ? text.TrimEnd() : null;
    }

    /// <summary>What an area edit does with the objects in the area (props-clear), or null for other actions; in
    /// <paramref name="language"/> (null: English).</summary>
    internal static string? ObjectHelp(string id, string? language = null) => id switch
    {
        "set" => ShaperLocale.In(language, "chat.help.objects.set"),
        "clearcube" => ShaperLocale.In(language, "chat.help.objects.clearcube"),
        "excavate" => ShaperLocale.In(language, "chat.help.objects.excavate"),
        "cut" or "move" => ShaperLocale.In(language, "chat.help.objects.cut"),
        "copy" or "paste" or "stack" => ShaperLocale.In(language, "chat.help.objects.copy"),
        "prop-move" or "prop-rotate" or "prop-delete" => ShaperLocale.In(language, "chat.help.objects.prop_move") +
            (id == "prop-move" ? " " + ShaperLocale.In(language, "chat.help.objects.hands") : ""),
        "prop-duplicate" => ShaperLocale.In(language, "chat.help.objects.prop_duplicate") + " " + ShaperLocale.In(language, "chat.help.objects.hands"),
        "prop-place" => ShaperLocale.In(language, "chat.help.objects.prop_place"),
        _ => null,
    };

    private static List<string> Pack(IEnumerable<string> entries, string language)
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
        if (pages.Count == 0) pages.Add(ShaperLocale.In(language, "chat.help.no_actions"));
        return pages;
    }
}
