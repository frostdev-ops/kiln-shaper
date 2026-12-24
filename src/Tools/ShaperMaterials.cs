using System.Globalization;
using System.Text;
using Kiln;
using KilnShaper.Ops;

namespace KilnShaper.Tools;

/// <summary>One of the game's voxel materials, as the names need it.</summary>
/// <param name="CellId">The cell id: 1..127 ground, 128..255 building.</param>
/// <param name="Building">A building material.</param>
/// <param name="Name">Kiln's stable name ("TerrainStone", "WoodRough", "Cell26").</param>
/// <param name="DisplayName">What players call it ("Stone", "Desert Sand").</param>
/// <param name="Derived">The display name was made from <paramref name="Name"/> (no item names it).</param>
public sealed record MaterialEntry(int CellId, bool Building, string Name, string DisplayName, bool Derived);

/// <summary>The names Kiln Shaper gives the game's materials (owner's rule, s1-tools item 4). A name is the display name in
/// lower case with <c>_</c> for spaces: <c>desert_sand</c>, <c>ancient_land_stone</c>, <c>stone</c>, <c>snow</c>. A display
/// name made from Kiln's name drops "Terrain" (<c>TerrainDirt</c> is <c>dirt</c>). Names that collide get a short
/// distinguishing word:
/// <list type="bullet">
/// <item>between ground and building, the building one adds <c>_block</c>;</item>
/// <item>else each takes the name made from Kiln's name when all of them have one (<c>clay</c>, <c>clay_red</c>);</item>
/// <item>else the first keeps it and the rest add their number (<c>rubble</c>, <c>rubble_51</c>).</item>
/// </list>
/// The same names are used for parsing, Tab completion and messages. Unnamed materials (<c>Cell26</c>) have no name and stay
/// out of completions, but their numbers still parse. Earlier forms still parse: the short name without "Terrain"
/// (<c>SandDesert</c>), the display name (<c>Desert Sand</c>) and the full name (<c>TerrainSandDesert</c>). Four unnamed
/// grounds have a word of their own (<see cref="GroundNames"/>: <c>lava</c>), never over another material's. <c>air</c> is
/// always a name, and so is <c>water</c> (<c>//set water</c>, <c>//fill water</c>: Kiln.Water, s4-water). Immutable, any thread.</summary>
public sealed class MaterialNameSet
{
    private readonly Dictionary<string, byte> lookup = new(StringComparer.OrdinalIgnoreCase);
    private readonly string?[] names = new string?[256];
    private readonly bool[] given = new bool[256];

    /// <summary>No names: numbers and <c>air</c> only.</summary>
    public static MaterialNameSet Empty { get; } = From([]);

    /// <summary>Every name a command can complete, sorted: the materials', <c>air</c> and <c>water</c>.</summary>
    public IReadOnlyList<string> Completions { get; private set; } = [];

    /// <summary>How many materials have a name.</summary>
    public int Count { get; private set; }

    /// <summary>The cell id a word names (any accepted form, any case), or null. Numbers and <c>air</c> are
    /// <see cref="KernelArgs.TryMaterial"/>'s.</summary>
    public byte? Lookup(string word) => lookup.TryGetValue(word.Trim(), out var id) ? id : null;

    /// <summary>The closest name to a word that isn't one: a name it starts (the shortest), else one it is part of, else the
    /// nearest by spelling (at most two letters off, or a third of the word). Null: nothing close.</summary>
    public string? Suggest(string word)
    {
        string w = Canonical(word);
        if (w.Length == 0) return null;
        var all = Completions;
        string? Best(Func<string, bool> fits) =>
            all.Where(fits).OrderBy(n => n.Length).ThenBy(n => n, StringComparer.Ordinal).FirstOrDefault();
        if (Best(n => n.StartsWith(w, StringComparison.Ordinal)) is { } prefix) return prefix;
        if (w.Length >= 3 && Best(n => n.Contains(w, StringComparison.Ordinal)) is { } part) return part;
        int limit = Math.Max(2, w.Length / 3);
        string? best = null;
        int bestDistance = int.MaxValue;
        foreach (var n in all.OrderBy(n => n, StringComparer.Ordinal))
        {
            if (Math.Abs(n.Length - w.Length) > limit) continue;
            int d = Distance(w, n);
            if (d <= limit && d < bestDistance) (best, bestDistance) = (n, d);
        }
        return best;
    }

    private static int Distance(string a, string b)
    {
        var row = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) row[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            int diag = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int up = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), diag + (a[i - 1] == b[j - 1] ? 0 : 1));
                diag = up;
            }
        }
        return row[b.Length];
    }

    /// <summary>Whether the cell id's name is one Shaper gave it (<see cref="GroundNames"/>).</summary>
    public bool Given(byte id) => given[id];

    /// <summary>The name a message shows for a cell id: its name, <c>air</c> for 0, else its number.</summary>
    public string NameOf(byte id) => id == 0 ? "air" : names[id] ?? id.ToString(CultureInfo.InvariantCulture);

    /// <summary>The names of <paramref name="materials"/>.</summary>
    public static MaterialNameSet From(IEnumerable<MaterialEntry> materials)
    {
        var set = new MaterialNameSet();
        var list = materials.Where(m => m.CellId is >= 1 and <= 255).GroupBy(m => m.CellId).Select(g => g.First())
            .OrderBy(m => m.CellId).ToList();
        var wanted = new Dictionary<int, string>();
        foreach (var m in list)
        {
            if (Unnamed(m)) continue;
            string n = m.Derived ? FromKilnName(m.Name) : Canonical(m.DisplayName);
            if (Reserved(n)) n = FromKilnName(m.Name);
            if (!Reserved(n)) wanted[m.CellId] = n;
        }
        var byId = list.ToDictionary(m => m.CellId);
        var final = new Dictionary<int, string>();
        foreach (var group in wanted.GroupBy(kv => kv.Value, StringComparer.Ordinal))
        {
            var ids = group.Select(kv => kv.Key).OrderBy(i => i).ToList();
            if (ids.Count == 1)
            {
                final[ids[0]] = group.Key;
                continue;
            }
            // ground and building: the building ones say so
            bool mixed = ids.Any(i => byId[i].Building) && ids.Any(i => !byId[i].Building);
            foreach (var sub in ids.GroupBy(i => mixed && byId[i].Building ? group.Key + "_block" : group.Key))
                Distinguish(sub.Key, sub.ToList(), byId, wanted, final);
        }
        // anything still taken twice (a made name that met another material's): the later one adds its number
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "air", KernelArgs.WaterWord };
        foreach (var id in final.Keys.OrderBy(i => i).ToList())
        {
            string n = final[id];
            while (!taken.Add(n)) n += "_" + id.ToString(CultureInfo.InvariantCulture); // until free: never two the same
            final[id] = n;
        }

        foreach (var (id, n) in final)
        {
            set.names[id] = n;
            set.lookup[n] = (byte)id;
        }
        // earlier forms, never over a name: the full name, the short name, the display name
        foreach (var m in list.Where(m => !Unnamed(m)))
            set.lookup.TryAdd(m.Name, (byte)m.CellId);
        foreach (var m in list.Where(m => !Unnamed(m)))
            set.lookup.TryAdd(ShortName(m.Name), (byte)m.CellId);
        foreach (var m in list.Where(m => !Unnamed(m)))
            set.lookup.TryAdd(m.DisplayName.Trim(), (byte)m.CellId);
        foreach (var m in list.Where(m => !Unnamed(m) && !Reserved(Canonical(m.DisplayName))))
            set.lookup.TryAdd(Canonical(m.DisplayName), (byte)m.CellId);
        foreach (var word in new[] { "air", KernelArgs.WaterWord }) set.lookup.Remove(word);
        // the grounds no item names: their own word, after every other material's forms
        foreach (var m in list.Where(Unnamed))
        {
            if (GroundNames.Typed(m.CellId) is not { } word) continue;
            while (set.lookup.ContainsKey(word) || !taken.Add(word)) word += "_" + m.CellId.ToString(CultureInfo.InvariantCulture);
            set.names[m.CellId] = final[m.CellId] = word;
            set.lookup[word] = (byte)m.CellId;
            set.given[m.CellId] = true;
        }

        // "water" stays reserved but is no material: //set and //fill offer it themselves, to players with the water node.
        var completions = final.Values.Append("air");
        set.Completions = completions.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(c => c, StringComparer.Ordinal).ToArray();
        set.Count = final.Count;
        return set;
    }

    private static void Distinguish(string name, List<int> ids, Dictionary<int, MaterialEntry> byId, Dictionary<int, string> wanted,
        Dictionary<int, string> final)
    {
        if (ids.Count == 1)
        {
            final[ids[0]] = name;
            return;
        }
        // each by the name made from Kiln's name, when all have one and they differ from each other and from the rest
        var own = ids.Select(i => IsCellName(byId[i].Name) ? null : FromKilnName(byId[i].Name)).ToList();
        var others = wanted.Where(kv => !ids.Contains(kv.Key)).Select(kv => kv.Value).ToHashSet(StringComparer.Ordinal);
        if (own.All(n => !string.IsNullOrEmpty(n) && !Reserved(n!) && !others.Contains(n!)) && own.Distinct(StringComparer.Ordinal).Count() == own.Count)
        {
            for (int k = 0; k < ids.Count; k++) final[ids[k]] = own[k]!;
            return;
        }
        final[ids[0]] = name;
        for (int k = 1; k < ids.Count; k++) final[ids[k]] = name + "_" + ids[k].ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>No name of its own: Kiln's name is <c>Cell&lt;id&gt;</c> and no item names it.</summary>
    public static bool Unnamed(MaterialEntry m) => m.Derived && IsCellName(m.Name);

    private static bool IsCellName(string name) =>
        name.StartsWith("Cell", StringComparison.OrdinalIgnoreCase) && name.Length > 4 && name[4..].All(char.IsAsciiDigit);

    private static bool Reserved(string n) => n.Length == 0 || n == "air" || n == KernelArgs.WaterWord || n.All(char.IsAsciiDigit);

    /// <summary>Kiln's name without a leading "Terrain" ("TerrainSandDesert" is "SandDesert").</summary>
    public static string ShortName(string name) =>
        name.StartsWith("Terrain", StringComparison.Ordinal) && name.Length > 7 ? name[7..] : name;

    /// <summary>A name made from Kiln's name: "TerrainSandDesert" is <c>sand_desert</c>, "WoodRough" <c>wood_rough</c>.</summary>
    public static string FromKilnName(string name)
    {
        var s = ShortName(name);
        var b = new StringBuilder(s.Length + 4);
        for (int i = 0; i < s.Length; i++)
        {
            if (i > 0 && char.IsUpper(s[i]) && (char.IsLower(s[i - 1]) || char.IsDigit(s[i - 1]))) b.Append('_');
            b.Append(s[i]);
        }
        return Canonical(b.ToString());
    }

    /// <summary>Lower case, <c>_</c> for spaces and dashes, nothing but letters, digits and single <c>_</c>.</summary>
    public static string Canonical(string text)
    {
        var b = new StringBuilder(text.Length);
        foreach (char c in text.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c)) b.Append(c);
            else if (c is ' ' or '-' or '_' or '/' or '.' && b.Length > 0 && b[^1] != '_') b.Append('_');
        }
        while (b.Length > 0 && b[^1] == '_') b.Length--;
        return b.ToString();
    }
}

/// <summary>The server's current material names (from Kiln's voxel material catalogue, in English), and the hooks
/// <see cref="KernelArgs"/> asks: <see cref="KernelArgs.MaterialNames"/> to parse, <see cref="KernelArgs.MaterialNameOf"/>
/// for messages.</summary>
public static class ShaperMaterials
{
    private static volatile MaterialNameSet current = MaterialNameSet.Empty;
    private static int version;

    /// <summary>The names now.</summary>
    public static MaterialNameSet Current => current;

    /// <summary>+1 each time the names change (the command trees follow it).</summary>
    public static int Version => Volatile.Read(ref version);

    /// <summary>Points <see cref="KernelArgs"/>' hooks at the current names.</summary>
    public static void Wire()
    {
        KernelArgs.MaterialNames = w => current.Lookup(w);
        KernelArgs.MaterialNameOf = id => current.NameOf(id);
        KernelArgs.MaterialSuggest = w => current.Suggest(w);
    }

    /// <summary>Uses <paramref name="names"/> from now on.</summary>
    public static void Use(MaterialNameSet names)
    {
        Wire();
        current = names;
        Interlocked.Increment(ref version);
    }

    /// <summary>Back to no names (unload, tests).</summary>
    public static void Reset() => Use(MaterialNameSet.Empty);

    /// <summary>The names of a catalogue's materials.</summary>
    public static MaterialNameSet FromCatalog(VoxelMaterialCatalog catalog) =>
        MaterialNameSet.From(catalog.Select(m => new MaterialEntry(m.CellId, m.Kind == VoxelMaterialKind.Building, m.Name, m.DisplayName,
            m.DisplayNameSource == DisplayNameSource.Derived)));
}

/// <summary>Loads the material names on the server: when the mod starts, and again each time Kiln's content is (re)applied
/// (a data pack may add materials). Polls Kiln's catalogue until it has been read; never blocks.</summary>
[ServerOnly]
public sealed class MaterialNamesServer : IShaperServerFeature
{
    /// <summary>The language the names come from: the same names on every server.</summary>
    public const string Language = "en-us";

    private readonly ModContext context;
    private volatile bool pending = true;
    private int countdown;
    private bool told;

    /// <summary>Starts loading.</summary>
    public MaterialNamesServer(ModContext context)
    {
        this.context = context;
        ShaperMaterials.Wire();
        context.Tick.Pre += OnTick;
        try
        {
            if (Content.Available) Content.OnReady(_ => pending = true);
        }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException) { context.Log.Debug($"Kiln Shaper: content events: {e.Message}"); }
    }

    private void OnTick(in TickInfo _)
    {
        if (!pending || --countdown > 0) return;
        countdown = 15;
        VoxelMaterialCatalog? catalog;
        try { catalog = Content.TryGetVoxelMaterials(Language); }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException or ArgumentException)
        {
            pending = false;
            Tell($"Kiln Shaper: material names are off here ({e.Message}); numbers still work.");
            return;
        }
        if (catalog is null) return; // still reading
        pending = false;
        if (!catalog.Available)
        {
            Tell($"Kiln Shaper: material names are off here ({catalog.Reason}); numbers still work.");
            return;
        }
        var names = ShaperMaterials.FromCatalog(catalog);
        ShaperMaterials.Use(names);
        context.Log.Info($"Kiln Shaper: {names.Count} material names for commands.");
    }

    private void Tell(string text)
    {
        if (told) return;
        told = true;
        context.Log.Info(text);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        context.Tick.Pre -= OnTick;
        ShaperMaterials.Reset();
    }
}
