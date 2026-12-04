using Kiln;
using KilnShaper.Operations;
using KilnShaper.Server;

namespace KilnShaper.Tools;

/// <summary>Typed <c>//</c> commands with Tab completion (s1-tools item 4).
/// <list type="bullet">
/// <item>Material names complete in every action whose usage starts with materials: <c>//set gr&lt;Tab&gt;</c>, both words of
/// <c>//replace &lt;from&gt; &lt;to&gt;</c>, <c>//fill &lt;material&gt;</c>, the shapes.</item>
/// <item>Schematic names complete in <c>//schem load|paste|pull &lt;name&gt;</c>, from <see cref="SchematicNames"/>.</item>
/// <item><c>//brush</c> completes its tools, then (after the size and strength) materials and the edge words (s3-brush).</item>
/// </list>
/// Kiln's choice arguments are fixed when a command is registered, so a tree is registered again when the names change: the
/// materials after the catalogue loads, the schematics at most once every few seconds (<see cref="RefreshGate"/>). Every tree
/// ends in a catch-all argument, so whatever was typed before still works: numbers, mixes like <c>stone:3,dirt:1</c>,
/// <c>key=value</c> words. Each line reaches the same command runner as before, with the same words. Tick thread.</summary>
public sealed class ShaperCommandTree : IDisposable
{
    /// <summary>The schematics action.</summary>
    public const string SchematicOp = "schem";

    /// <summary>How often schematic names may re-register <c>//schem</c>.</summary>
    public const long SchematicRefreshMs = 3000;

    /// <summary>The most names a choice offers.</summary>
    public const int MaxChoices = 512;

    private static bool IsSchematicName(string id) => id is "schem" or "blueprint" or "bp";

    /// <summary>The brush action.</summary>
    public const string BrushOp = "brush";

    /// <summary>The edge words <c>//brush</c> completes (<c>falloff=</c> stays a hidden alias).</summary>
    public static IReadOnlyList<string> BrushEdges { get; } = [.. Ops.BrushPreset.Edges.Select(e => "edge=" + e)];

    private static readonly string[] SchematicVerbs = ["load", "paste", "pull"];

    /// <summary>Schematic names to complete, for a player (<see cref="EntityId.None"/>: the server's library). Kiln's
    /// completion can't differ per player, so the trees ask for <see cref="EntityId.None"/>. Null: none. The server sets
    /// M11's <c>SchemNames.For</c> here when it registers the commands (unless something set it first).</summary>
    public static Func<ShaperServices, EntityId, IEnumerable<string>>? SchematicNames { get; set; }

    private readonly ModContext context;
    private readonly ShaperServices services;
    private readonly Action<CommandContext, string> run;
    private readonly Action<string> warn;
    private readonly Dictionary<string, CommandRegistration> registered = new(StringComparer.OrdinalIgnoreCase);
    private readonly RefreshGate schematics = new(SchematicRefreshMs);
    private int materialsVersion;
    private string[] schematicNames = [];
    private Func<ShaperServices, EntityId, IEnumerable<string>>? provider;
    private long nextLook;

    /// <param name="context">The mod (its tick).</param>
    /// <param name="services">The server's services (operations, schematic library).</param>
    /// <param name="run">Runs a typed line: the command and the action's id.</param>
    /// <param name="warn">A warning line.</param>
    public ShaperCommandTree(ModContext context, ShaperServices services, Action<CommandContext, string> run, Action<string> warn)
    {
        this.context = context;
        this.services = services;
        this.run = run;
        this.warn = warn;
        materialsVersion = ShaperMaterials.Version;
        provider = SchematicNames;
        schematicNames = SchematicNamesNow();
        context.Tick.Pre += OnTick;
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

    /// <summary>Registers <c>//id</c> as a typed tree when the action takes materials or is <c>schem</c>. False: register it
    /// plainly.</summary>
    public bool TryRegister(string id)
    {
        if (!services.Registry.TryGet(IsSchematicName(id) ? SchematicOp : id, out var op)) return false;
        if (!IsSchematicName(id) && op.Id != BrushOp && MaterialWords(op.Usage) == 0) return false;
        return Register(op, id);
    }

    /// <summary>A schematics request ran: names may have changed.</summary>
    public void SchematicsChanged() => schematics.Ask(Environment.TickCount64);

    private bool Register(IShaperOperation op, string? command = null)
    {
        string id = command ?? op.Id;
        LiteralNode root;
        try { root = Build("/" + id, op, ShaperMaterials.Current.Completions, schematicNames, c => run(c, op.Id)); }
        catch (ArgumentException e)
        {
            warn($"Kiln Shaper: //{id} couldn't get Tab completion ({e.Message}).");
            return false;
        }
        if (registered.Remove(id, out var old)) old.Dispose();
        try
        {
            registered[id] = Commands.Register(root, CommandPermission.Everyone, $"Kiln Shaper: /sh {op.Usage}");
            return true;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or KilnUnavailableException)
        {
            warn($"Kiln Shaper: //{id} is taken or can't be typed here ({e.Message}); /sh {id} still works.");
            return false;
        }
    }

    /// <summary>The tree for <paramref name="name"/> (<c>/set</c>). Every node runs <paramref name="handler"/>.</summary>
    public static LiteralNode Build(string name, IShaperOperation op, IReadOnlyList<string> materials, IReadOnlyList<string> schematics,
        CommandHandler handler)
    {
        var root = Commands.Literal(name).Describe($"Kiln Shaper: /sh {op.Usage}").Executes(handler);
        if (op.Id.Equals(SchematicOp, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var verb in SchematicVerbs)
            {
                var v = Commands.Literal(verb).Executes(handler);
                if (Choices(schematics) is { } names)
                    v.Then(Commands.Argument("name", Arg.Choice(names)).Executes(handler).Then(Rest("more", handler)));
                root.Then(v.Then(Rest("words", handler)));
            }
        }
        else if (op.Id.Equals(BrushOp, StringComparison.OrdinalIgnoreCase))
        {
            // //brush [tool] [size] [strength] [material] [edge=…]: words go by what they are, so this only guides Tab.
            var edge = Commands.Argument("edge", Arg.Choice([.. BrushEdges])).Executes(handler).Then(Rest("more", handler));
            var strength = Commands.Argument("strength", Arg.Word()).Executes(handler);
            if (Choices(materials) is { } names)
                strength.Then(Commands.Argument("material", Arg.Choice([.. names, .. BrushEdges])).Executes(handler)
                    .Then(edge).Then(Rest("more", handler)));
            else strength.Then(edge);
            var size = Commands.Argument("size", Arg.Word()).Executes(handler).Then(strength.Then(Rest("rest", handler))).Then(Rest("rest", handler));
            root.Then(Commands.Argument("tool", Arg.Choice([.. Ops.BrushPreset.Kinds])).Executes(handler).Then(size).Then(Rest("rest", handler)));
        }
        else if (Choices(materials) is { } choices && MaterialWords(op.Usage) is var words and > 0)
        {
            var first = Commands.Argument(words > 1 ? "from" : "material", Arg.Choice(choices)).Executes(handler);
            if (words > 1) first.Then(Commands.Argument("material", Arg.Choice(choices)).Executes(handler).Then(Rest("more", handler)));
            root.Then(first.Then(Rest("rest", handler)));
        }
        return root.Then(Rest("words", handler));
    }

    private static ArgumentNode Rest(string name, CommandHandler handler) => Commands.Argument(name, Arg.Greedy()).Executes(handler);

    /// <summary>Names a choice can offer: one word each, distinct, at most <see cref="MaxChoices"/>; null when none.</summary>
    private static string[]? Choices(IEnumerable<string> names)
    {
        var list = names.Where(n => !string.IsNullOrWhiteSpace(n) && n.Length <= 64 && !n.Any(char.IsWhiteSpace) && n[0] != '"')
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxChoices).ToArray();
        return list.Length > 0 ? list : null;
    }

    private string[] SchematicNamesNow()
    {
        if (SchematicNames is not { } provider) return [];
        try
        {
            return provider(services, EntityId.None).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).Take(MaxChoices).ToArray();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            warn($"Kiln Shaper: schematic names for Tab completion failed: {e.Message}");
            return [];
        }
    }

    private void OnTick(in TickInfo _)
    {
        int v = ShaperMaterials.Version;
        if (v != materialsVersion)
        {
            materialsVersion = v;
            foreach (var id in registered.Keys.Where(k => !IsSchematicName(k)).ToArray())
                if (services.Registry.TryGet(id, out var op)) Register(op);
        }
        long now = Environment.TickCount64;
        // the library can change outside a request (a file copied in): look again now and then
        if (now >= nextLook)
        {
            nextLook = now + 30_000;
            schematics.Ask(now);
        }
        // a provider set after the trees were made (integration, another lane's load): at once
        bool newProvider = !ReferenceEquals(provider, SchematicNames);
        provider = SchematicNames;
        if (!newProvider && !schematics.Due(now)) return;
        schematics.Done(now);
        var names = SchematicNamesNow();
        if (names.SequenceEqual(schematicNames, StringComparer.Ordinal)) return;
        schematicNames = names;
        if (services.Registry.TryGet(SchematicOp, out var schem))
            foreach (var id in registered.Keys.Where(IsSchematicName).ToArray()) Register(schem, id);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        context.Tick.Pre -= OnTick;
        foreach (var r in registered.Values) r.Dispose();
        registered.Clear();
    }
}

/// <summary>At most one refresh every <c>interval</c> milliseconds; the first one at once.</summary>
public sealed class RefreshGate(long interval)
{
    private bool asked;
    private long last = long.MinValue;

    /// <summary>Something changed: refresh when allowed.</summary>
    public void Ask(long now) => asked = true;

    /// <summary>Whether to refresh now.</summary>
    public bool Due(long now) => asked && (last == long.MinValue || now - last >= interval);

    /// <summary>Refreshed now.</summary>
    public void Done(long now)
    {
        asked = false;
        last = now;
    }
}
