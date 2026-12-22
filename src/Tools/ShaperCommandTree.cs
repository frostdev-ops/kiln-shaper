using Kiln;
using KilnShaper.Operations;
using KilnShaper.Server;

namespace KilnShaper.Tools;

/// <summary>Typed <c>//</c> commands with Tab completion (s1-tools item 4; s6-adopt: Kiln 32.17's <c>Arg.Suggest</c>).
/// <list type="bullet">
/// <item>Material names complete in every action whose usage starts with materials: <c>//set gr&lt;Tab&gt;</c>, both words of
/// <c>//replace &lt;from&gt; &lt;to&gt;</c>, <c>//fill &lt;material&gt;</c>, the shapes, and the last name of a mix.</item>
/// <item>Blueprint names complete in <c>//schem load|paste|pull &lt;name&gt;</c>, from <see cref="SchematicNames"/>, for the
/// player who is typing.</item>
/// <item><c>//brush</c> completes its tools, then (after the size and strength) materials and the edge words (s3-brush).</item>
/// <item><c>water</c> completes first after <c>//set</c> and <c>//fill</c> only, for players with <c>shaper.water.fill</c>
/// (s4-water).</item>
/// </list>
/// Kiln asks <see cref="CommandSuggestions"/> at each keystroke, so a material read late (a data pack's), a Blueprint saved a
/// moment ago or a permission just given shows at once: each command is registered once. Every word still parses as typed and
/// every tree ends in a catch-all argument, so whatever was typed before still works: numbers, mixes like
/// <c>stone:3,dirt:1</c>, <c>key=value</c> words. Each line reaches the same command runner as before, with the same words.
/// Tick thread.</summary>
public sealed class ShaperCommandTree : IDisposable
{
    /// <summary>The schematics action.</summary>
    public const string SchematicOp = "schem";

    private static bool IsSchematicName(string id) => id is "schem" or "blueprint" or "bp";

    /// <summary>The brush action.</summary>
    public const string BrushOp = "brush";

    /// <summary>The edge words <c>//brush</c> completes (<c>falloff=</c> stays a hidden alias).</summary>
    public static IReadOnlyList<string> BrushEdges { get; } = [.. Ops.BrushPreset.Edges.Select(e => "edge=" + e)];

    private static readonly string[] SchematicVerbs = ["load", "paste", "pull"];
    private static readonly string[] SchematicSaveOptions = ["terrain=no", "terrain=yes", "props=no", "noprops", "noterrain"];

    /// <summary>s7-curve: <c>//sel</c> and <c>//curve</c> get Tab completion for their words.</summary>
    public const string SelOp = "sel", CurveOp = "curve", PolygonOp = "polygon";

    /// <summary>Blueprint names to complete for a player (<see cref="EntityId.None"/>: the console, the server's library
    /// only). Null: none. The server sets M11's <c>SchemNames.For</c> here when it registers the commands (unless something
    /// set it first).</summary>
    public static Func<ShaperServices, EntityId, IEnumerable<string>>? SchematicNames { get; set; }

    private readonly ShaperServices services;
    private readonly CommandSuggestions suggestions;
    private readonly Action<CommandContext, string> run;
    private readonly Action<string> warn;
    private readonly Dictionary<string, CommandRegistration> registered = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="services">The server's services (operations, Blueprint library).</param>
    /// <param name="canWater">Whether a player may pour water (<c>water</c> is offered only to them).</param>
    /// <param name="run">Runs a typed line: the command and the action's id.</param>
    /// <param name="warn">A warning line.</param>
    public ShaperCommandTree(ShaperServices services, Func<EntityId, bool> canWater, Action<CommandContext, string> run, Action<string> warn)
    {
        this.services = services;
        suggestions = new CommandSuggestions(services, canWater);
        this.run = run;
        this.warn = warn;
    }

    /// <summary>How many of an action's first words are typed materials, from its usage ("replace &lt;from material&gt;
    /// &lt;material or mix&gt;" is 2). Only required words count: an optional <c>[material]</c> is a picker's id
    /// (<c>props-hammer</c>).</summary>
    public static int MaterialWords(string usage)
    {
        int n = 0;
        int i = usage.IndexOf(' ');
        while (i >= 0 && i < usage.Length)
        {
            while (i < usage.Length && usage[i] == ' ') i++;
            if (i >= usage.Length || usage[i] != '<') break;
            int end = usage.IndexOf('>', i);
            if (end < 0) break;
            if (!usage.AsSpan(i, end - i).Contains("material", StringComparison.OrdinalIgnoreCase)) break;
            n++;
            i = end + 1;
        }
        return n;
    }

    /// <summary>Outcome of attempting to register a typed <c>//</c> command tree.</summary>
    internal enum RegistrationOutcome
    {
        /// <summary>The action uses no typed tree (or tree building failed); caller may register it plainly.</summary>
        NotApplicable,
        /// <summary>The typed tree command registered.</summary>
        Registered,
        /// <summary>Command registration itself failed (taken, invalid, or unavailable); caller must not retry plainly.</summary>
        Failed,
    }

    /// <summary>Registers <c>//id</c> as a typed tree when the action takes materials, takes objects along
    /// (<see cref="OptionWords"/>) or is <c>schem</c>. False: register it plainly (or registration failed).</summary>
    public bool TryRegister(string id) => TryRegisterDetailed(id, shAvailable: true, out _) == RegistrationOutcome.Registered;

    /// <summary>Registers <c>//id</c> as a typed tree when applicable, distinguishing plain-fallback from command failure.</summary>
    internal RegistrationOutcome TryRegisterDetailed(string id, bool shAvailable, out string? doublePrefixUnavailableReason)
    {
        doublePrefixUnavailableReason = null;
        if (!services.Registry.TryGet(IsSchematicName(id) ? SchematicOp : id, out var op)) return RegistrationOutcome.NotApplicable;
        if (!IsSchematicName(id) && op.Id is not (BrushOp or SelOp or CurveOp or PolygonOp) && MaterialWords(op.Usage) == 0 && OptionWords(op.Usage).Count == 0)
            return RegistrationOutcome.NotApplicable;
        return Register(op, id, shAvailable, out doublePrefixUnavailableReason);
    }

    /// <summary>True when at least one of <paramref name="names"/> already exists in Kiln's command registry.</summary>
    internal static bool IsCommandConflict(params string[] names)
    {
        foreach (string name in names)
            if (Commands.Find(name) is not null)
                return true;
        return false;
    }

    /// <summary>True when <paramref name="e"/> reports that Kiln's <c>//</c> prefix capability is off.</summary>
    internal static bool IsDoublePrefixUnavailable(KilnUnavailableException e) =>
        e.Capability.Equals("chat.double_prefix", StringComparison.OrdinalIgnoreCase) ||
        !Commands.DoubledPrefixAvailable;

    /// <summary>The words Tab offers after an area edit's first words, from its usage: for an action that takes objects
    /// along (its usage has <c>[props=no]</c>), each optional word that is typed as it is (<c>props=no</c>,
    /// <c>confirm</c>, <c>merge=yes</c>) or picked from a list (<c>[ground|blocks|all]</c>), plus <c>noprops</c>; never a
    /// placeholder (<c>[direction]</c>, <c>[at=x,y,z]</c>). Empty for every other action.</summary>
    public static IReadOnlyList<string> OptionWords(string usage)
    {
        if (!usage.Contains("[props=no]", StringComparison.Ordinal)) return [];
        var words = new List<string>();
        int i = 0;
        while ((i = usage.IndexOf('[', i)) >= 0)
        {
            int end = usage.IndexOf(']', i);
            if (end < 0) break;
            string inner = usage[(i + 1)..end];
            i = end + 1;
            if (inner.Contains('<') || inner.Contains("...", StringComparison.Ordinal) || inner.Contains(' ')) continue;
            bool choice = inner.Contains('|');
            foreach (var w in inner.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                // A list's words, a word typed as it is (props=no, merge=yes) and confirm; not placeholders (direction, at=x,y,z).
                bool literal = choice || w == "confirm" || (w.Contains('=') && !w.EndsWith('=') && !w.Contains(','));
                if (literal && !words.Contains(w)) words.Add(w);
            }
        }
        if (!words.Contains("noprops")) words.Add("noprops");
        return words;
    }

    private RegistrationOutcome Register(IShaperOperation op, string? command, bool shAvailable, out string? doublePrefixUnavailableReason)
    {
        doublePrefixUnavailableReason = null;
        string id = command ?? op.Id;
        string name = "/" + id;
        LiteralNode root;
        try { root = Build(name, op, suggestions, c => run(c, op.Id)); }
        catch (ArgumentException e)
        {
            warn($"Kiln Shaper: //{id} couldn't get Tab completion ({e.Message}).");
            return RegistrationOutcome.NotApplicable;
        }
        string description = Description(op);
        string fallback = shAvailable ? $"; /sh {id} still works." : ".";
        try
        {
            var next = Commands.Register(root, CommandPermission.Everyone, description);
            if (registered.Remove(id, out var old)) old.Dispose();
            registered[id] = next;
            return RegistrationOutcome.Registered;
        }
        catch (KilnUnavailableException e)
        {
            if (IsDoublePrefixUnavailable(e))
                doublePrefixUnavailableReason = e.Message;
            else
                warn($"Kiln Shaper: //{id} is unavailable ({e.Message}){fallback}");
            return RegistrationOutcome.Failed;
        }
        catch (InvalidOperationException e) when (IsCommandConflict(name))
        {
            warn($"Kiln Shaper: //{id} is taken or can't be typed here ({e.Message}){fallback}");
            return RegistrationOutcome.Failed;
        }
        catch (ArgumentException e)
        {
            warn($"Kiln Shaper: //{id} could not be registered ({e.Message}){fallback}");
            return RegistrationOutcome.Failed;
        }
    }

    /// <summary>What Kiln's command list says about an operation's command: "Kiln Shaper: /sh set &lt;material or mix&gt;".
    /// Registered once for everyone, so no player's language applies: the host's game language (a dedicated server's is
    /// en-us). The usage stays as typed (op.Usage, English keywords).</summary>
    public static string Description(IShaperOperation op) => ShaperLocale.Get("commands.description", op.Usage);

    /// <summary>The tree for <paramref name="name"/> (<c>/set</c>). Every node runs <paramref name="handler"/>.</summary>
    public static LiteralNode Build(string name, IShaperOperation op, CommandSuggestions suggestions, CommandHandler handler)
    {
        var root = Commands.Literal(name).Describe(Description(op)).Executes(handler);
        if (op.Id.Equals(SchematicOp, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var verb in SchematicVerbs)
                root.Then(Commands.Literal(verb).Executes(handler)
                    .Then(Commands.Argument("name", Suggesting((typed, source) => suggestions.Blueprints(typed, source.Player)))
                        .Executes(handler).Then(Rest("more", handler)))
                    .Then(Rest("words", handler)));
            var saveName = Commands.Argument("name", Arg.Word()).Executes(handler);
            if (Options(SchematicSaveOptions, handler) is { } saveOptions) saveName.Then(saveOptions);
            root.Then(Commands.Literal("save").Executes(handler).Then(saveName.Then(Rest("more", handler))).Then(Rest("words", handler)));
            root.Then(Commands.Literal("list").Executes(handler).Then(Rest("words", handler)));
        }
        else if (op.Id.Equals(BrushOp, StringComparison.OrdinalIgnoreCase))
        {
            // //brush [new] [tool] [size] [strength] [material] [edge=…]: words go by what they are, so this only guides Tab.
            root.Then(BrushWords(suggestions, handler));
            root.Then(Commands.Literal(Ops.BrushPreset.New).Executes(handler).Then(BrushWords(suggestions, handler)).Then(Rest("rest", handler)));
        }
        else if (op.Id.Equals(SelOp, StringComparison.OrdinalIgnoreCase))
        {
            // //sel [box|sphere|ellipsoid|cylinder|outline|curve|clear] [round|flat|keep]
            root.Then(Commands.Argument("shape", Suggesting((typed, _) => CommandSuggestions.SelShapes(typed))).Executes(handler)
                .Then(Commands.Argument("section", Suggesting((typed, _) => CommandSuggestions.SelOptions(typed))).Executes(handler)
                    .Then(Rest("more", handler)))
                .Then(Rest("rest", handler)));
        }
        else if (op.Id.Equals(CurveOp, StringComparison.OrdinalIgnoreCase))
        {
            // //curve [add|undo|move|close|open|round|flat|thicker|thinner|clear|radius=|width=|height=|size=] ...
            root.Then(Commands.Argument("action", Suggesting((typed, _) => CommandSuggestions.CurveWords(typed))).Executes(handler)
                .Then(Rest("rest", handler)));
        }
        else if (op.Id.Equals(PolygonOp, StringComparison.OrdinalIgnoreCase))
        {
            // //polygon [add|undo|finish|clear] [x y z]
            root.Then(Commands.Argument("action", Suggesting((typed, _) => CommandSuggestions.PolygonWords(typed))).Executes(handler)
                .Then(Rest("rest", handler)));
        }
        else if (MaterialWords(op.Usage) is var words and > 0)
        {
            string id = op.Id;
            var first = Commands.Argument(words > 1 ? "from" : "material",
                Suggesting((typed, source) => suggestions.Materials(id, typed, source.Player, firstWord: true))).Executes(handler);
            if (words > 1)
                first.Then(Commands.Argument("material", Suggesting((typed, source) => suggestions.Materials(id, typed, source.Player, firstWord: false)))
                    .Executes(handler).Then(Rest("more", handler)));
            else if (Options(op, handler) is { } options) first.Then(options);
            root.Then(first.Then(Rest("rest", handler)));
        }
        else if (Options(op, handler) is { } options) root.Then(options);
        return root.Then(Rest("words", handler));
    }

    // //brush's words from the tool on (made anew for each place in the tree).
    private static ArgumentNode BrushWords(CommandSuggestions suggestions, CommandHandler handler)
    {
        var edge = Commands.Argument("edge", Suggesting((typed, _) => CommandSuggestions.Edges(typed))).Executes(handler).Then(Rest("more", handler));
        var material = Commands.Argument("material", Suggesting((typed, source) => suggestions.BrushMaterials(typed, source.Player)))
            .Executes(handler).Then(edge).Then(Rest("more", handler));
        var strength = Commands.Argument("strength", Arg.Word()).Executes(handler).Then(material);
        var size = Commands.Argument("size", Arg.Word()).Executes(handler).Then(strength.Then(Rest("rest", handler))).Then(Rest("rest", handler));
        return Commands.Argument("tool", Suggesting((typed, _) => CommandSuggestions.BrushTools(typed))).Executes(handler)
            .Then(size).Then(Rest("rest", handler));
    }

    /// <summary>Tab's <see cref="OptionWords"/> for an action that takes objects along, for the next three words (after a
    /// count and a direction, say); null for other actions. Any word still parses.</summary>
    private static ArgumentNode? Options(IShaperOperation op, CommandHandler handler) =>
        Options(OptionWords(op.Usage), handler);

    private static ArgumentNode? Options(IReadOnlyList<string> words, CommandHandler handler)
    {
        if (words.Count == 0) return null;
        ArgumentNode? next = null;
        for (int depth = 3; depth >= 1; depth--)
        {
            var node = Commands.Argument("option" + depth, Suggesting((typed, _) => CommandSuggestions.Filter(words, typed))).Executes(handler);
            if (next is not null) node.Then(next);
            next = node.Then(Rest("more" + depth, handler));
        }
        return next;
    }

    /// <summary>One word with suggestions made as the player types (Kiln 32.17's <c>Arg.Suggest</c>); any word parses.</summary>
    private static ArgumentType Suggesting(Func<string, CommandSource, IEnumerable<string>> suggest) =>
        Arg.Suggest(suggest);

    private static ArgumentNode Rest(string name, CommandHandler handler) => Commands.Argument(name, Arg.Greedy()).Executes(handler);

    /// <inheritdoc/>
    public void Dispose()
    {
        foreach (var r in registered.Values) r.Dispose();
        registered.Clear();
    }
}
