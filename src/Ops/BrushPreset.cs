using System.Globalization;
using KilnShaper.Protocol;
using Ids = KilnShaper.Panel.ShaperToolIds;

namespace KilnShaper.Ops;

/// <summary>A player's Shaper Brush settings (s3-brush): what <c>//brush</c> sets and the held brush dabs with. The server
/// keeps one per player for the session (<see cref="StateKey"/>) and merges each <c>//brush</c> into it: only the values
/// typed change. The game keeps a copy in its own settings file and gives it back to the server on joining
/// (<see cref="Sync"/>), so a relog keeps it. Request keys are the brush operation's own (kind, radius/size, strength,
/// falloff, pattern, from, mask); players type <c>edge=firm|fading|soft</c> (<c>falloff=</c> stays a hidden alias).</summary>
/// <param name="Kind">add, dig, smooth, paint, flatten or replace.</param>
/// <param name="Size">The radius in cells, 0 to 64.</param>
/// <param name="Strength">0 to 1.</param>
/// <param name="Falloff">none, linear or smooth (firm, fading, soft edge).</param>
/// <param name="Pattern">The material or mix, as material numbers ("9", "9:2,12:1"); null: the ground it lands on.</param>
/// <param name="From">Replace's source material number.</param>
/// <param name="Mask">Which cells it may change ("surface", "ground,5"); null: all.</param>
/// <param name="Y">Flatten's level, a cell row (<c>y=40</c>); null: each stroke keeps the height it first lands on.</param>
public sealed record BrushPreset(string Kind, double Size, double Strength, string Falloff, string? Pattern = null, string? From = null,
    string? Mask = null, int? Y = null)
{
    /// <summary>Request key: set the brush up (not a dab). "1": the panel's Start shaping (gives the brush, says to hold it;
    /// its answer carries it too, as the panel arms its own tool); <see cref="Sync"/>: the game's own copy, kept quietly.</summary>
    public const string SetKey = "brush.set";

    /// <summary><see cref="SetKey"/>'s value for the game's quiet copy.</summary>
    public const string Sync = "sync";

    /// <summary>The largest brush size (s8-1218, owner: no size limit; was 64). A dab reads its whole box at once, so a size
    /// whose box one array can't hold is refused when it lands; a group with a selection limit has a smaller one.</summary>
    public const int MaxSize = KernelArgs.NoMax;

    /// <summary>The server's per-player copy in <c>PlayerShaperState.Extra</c>.</summary>
    public const string StateKey = "brush.preset";

    /// <summary>The brush before anything is set: add, size 4, full strength, firm edge, the ground's own material.</summary>
    public static BrushPreset Default { get; } = new("add", 4, 1, "none");

    /// <summary>The tools, for completion and positional words.</summary>
    public static IReadOnlyList<string> Kinds { get; } = ["add", "dig", "smooth", "paint", "flatten", "replace"];

    /// <summary>The edge words players type.</summary>
    public static IReadOnlyList<string> Edges { get; } = ["firm", "fading", "soft"];

    /// <summary>firm, fading, soft to the brush's falloff (none, linear, smooth); null for anything else.</summary>
    public static string? EdgeToFalloff(string? edge) => edge?.Trim().ToLowerInvariant() switch
    {
        "firm" => "none",
        "fading" => "linear",
        "soft" => "smooth",
        _ => null,
    };

    /// <summary>A falloff's edge word.</summary>
    public static string EdgeWord(string falloff) => falloff switch { "linear" => "fading", "smooth" => "soft", _ => "firm" };

    /// <summary>Writes the settings with the request keys.</summary>
    public ShaperArgs Write(ShaperArgs args)
    {
        string size = Size.ToString("R", CultureInfo.InvariantCulture);
        args.Set(Ids.Kind, Kind).Set(Ids.Radius, size).Set(Ids.Size, size)
            .Set(Ids.Strength, Strength.ToString("R", CultureInfo.InvariantCulture)).Set("falloff", Falloff);
        if (Pattern is not null) args.Set(Ids.Pattern, Pattern);
        if (From is not null) args.Set(Ids.From, From);
        if (Mask is not null) args.Set(Ids.Mask, Mask);
        if (Y is { } y) args.Set(YKey, y);
        return args;
    }

    /// <summary>Request key of flatten's level (a cell row).</summary>
    public const string YKey = "y";

    /// <summary>What a set-up understands: the brush's own keys, the words players type, and the set-up marker.</summary>
    private static readonly HashSet<string> SetUpKeys =
        [Ids.Kind, Ids.Size, Ids.Radius, Ids.Strength, Ids.Material, Ids.Pattern, Ids.From, Ids.Mask, "falloff", "edge", YKey, SetKey];

    /// <summary>Reads settings someone already checked (a forward, the settings file): missing values take the defaults; null
    /// without a tool or with numbers that aren't.</summary>
    public static BrushPreset? Read(IEnumerable<KeyValuePair<string, string>> items)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in items) d[k] = v;
        string kind = d.GetValueOrDefault(Ids.Kind, "").Trim().ToLowerInvariant();
        if (!Kinds.Contains(kind)) return null;
        static double? Num(string? s, double min, double max) =>
            s is null ? null : double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v) && v >= min && v <= max ? v : double.NaN;
        double? size = Num(d.GetValueOrDefault(Ids.Radius) ?? d.GetValueOrDefault(Ids.Size), 0, MaxSize), strength = Num(d.GetValueOrDefault(Ids.Strength), 0, 1);
        if (size is double.NaN || strength is double.NaN) return null;
        int? y = null;
        if (d.GetValueOrDefault(YKey) is { } yText)
        {
            if (!int.TryParse(yText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int row)) return null;
            y = row;
        }
        string falloff = d.GetValueOrDefault("falloff") ?? EdgeToFalloff(d.GetValueOrDefault("edge")) ?? "none";
        if (falloff is not ("none" or "linear" or "smooth")) return null;
        static string? Text(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        return new BrushPreset(kind, size ?? Default.Size, strength ?? Default.Strength, falloff, Text(d.GetValueOrDefault(Ids.Pattern)),
            Text(d.GetValueOrDefault(Ids.From)), Text(d.GetValueOrDefault(Ids.Mask)), y);
    }

    /// <summary>The panel's Start shaping as a set-up request: exactly the panel's brush. A material slot of 0 means the
    /// ground's own material, and no mask means every cell; both clear what was set before.</summary>
    public static ShaperArgs PanelSetUp(IReadOnlyDictionary<string, string>? draft)
    {
        var d = draft ?? new Dictionary<string, string>();
        var args = new ShaperArgs();
        foreach (string key in new[] { Ids.Kind, Ids.Radius, Ids.Strength, "falloff", Ids.From })
            if (d.TryGetValue(key, out string? value)) args.Set(key, value);
        string? pattern = d.GetValueOrDefault(Ids.Pattern);
        if (string.IsNullOrWhiteSpace(pattern) && d.GetValueOrDefault(Ids.Material) is { } m && m.Trim() != "0") pattern = m;
        args.Set(Ids.Pattern, string.IsNullOrWhiteSpace(pattern) ? "none" : pattern);
        args.Set(Ids.Mask, d.GetValueOrDefault(Ids.Mask) is { } mask && !string.IsNullOrWhiteSpace(mask) ? mask : "none");
        args.Set(YKey, "none"); // the panel's brush has no fixed level
        return args.Set(SetKey, "1");
    }

    /// <summary>One line for the game's settings file ("kind=smooth;radius=6;…"; no value holds ';' or '=').</summary>
    public string Text => string.Join(";", Write(new ShaperArgs()).Items.Where(p => p.Key != Ids.Size).Select(p => p.Key + "=" + p.Value));

    /// <summary>Reads <see cref="Text"/>; null when empty or broken.</summary>
    public static BrushPreset? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var items = new List<KeyValuePair<string, string>>();
        foreach (string part in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0) return null;
            items.Add(new(part[..eq], part[(eq + 1)..]));
        }
        return Read(items);
    }

    /// <summary>The values a <c>//brush</c> typed, as request keys (an empty material or mask clears it). Positional words go
    /// by what they are: a tool, an edge word, a number (size, then strength; "50%" is a strength), else a material.</summary>
    public static bool TryTyped(ShaperArgs args, out ShaperArgs typed, out string? error)
    {
        typed = new ShaperArgs();
        error = null;
        foreach (var (key, raw) in args.Items)
        {
            string value = raw.Trim();
            if (!key.StartsWith('#') && !SetUpKeys.Contains(key))
            {
                error = $"//brush doesn't know \"{key}=\". Type //brush [tool] [size] [strength] [material] [edge=…] [mask=…] [from=…] [y=…].";
                return false;
            }
            switch (key)
            {
                case Ids.Kind: typed.Set(Ids.Kind, value.ToLowerInvariant()); break;
                case Ids.Size or Ids.Radius: typed.Set(Ids.Radius, value); break;
                case Ids.Strength: typed.Set(Ids.Strength, Percent(value) ?? value); break;
                case Ids.Material or Ids.Pattern: typed.Set(Ids.Pattern, Clears(value) ? "" : value); break;
                case Ids.From: typed.Set(Ids.From, Clears(value) ? "" : value); break;
                case YKey: typed.Set(YKey, Clears(value) ? "" : value); break;
                case Ids.Mask: typed.Set(Ids.Mask, Clears(value) || value.Equals("all", StringComparison.OrdinalIgnoreCase) ? "" : value); break;
                case "falloff": typed.Set("falloff", value.ToLowerInvariant()); break;
                case "edge":
                    if (EdgeToFalloff(value) is not { } falloff) { error = "Pick a brush edge: firm, fading or soft."; return false; }
                    typed.Set("falloff", falloff);
                    break;
            }
        }
        bool size = typed.Has(Ids.Radius), strength = typed.Has(Ids.Strength);
        for (int i = 0; args.Positional(i) is { } raw; i++)
        {
            string word = raw.Trim(), lower = word.ToLowerInvariant();
            if (Kinds.Contains(lower))
            {
                if (!typed.Has(Ids.Kind)) typed.Set(Ids.Kind, lower);
                else if (typed.Get(Ids.Kind) != lower) { error = "Pick one brush tool: add, dig, smooth, paint, flatten or replace."; return false; }
            }
            else if (EdgeToFalloff(lower) is { } falloff) typed.Set("falloff", falloff);
            else if (Percent(word) is { } p)
            {
                if (strength) { error = "Type the strength once: 0.5 or 50%."; return false; }
                typed.Set(Ids.Strength, p);
                strength = true;
            }
            else if (double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            {
                if (!size) { typed.Set(Ids.Radius, word); size = true; }
                else if (!strength) { typed.Set(Ids.Strength, word); strength = true; }
                else if (typed.Has(Ids.Strength) && args.Has(Ids.Strength)) { error = "Type the strength once: 0.5 or 50%."; return false; }
                else { error = "That's one number too many. Type //brush [tool] [size] [strength] [material]."; return false; }
            }
            else if (!typed.Has(Ids.Pattern)) typed.Set(Ids.Pattern, Clears(word) ? "" : word);
            else { error = $"\"{word}\" isn't a brush tool, size, strength, edge or material. Type //brush [tool] [size] [strength] [material]."; return false; }
        }
        // Strength comes as 0 to 1 or as a percentage; "50" alone is neither.
        if (typed.Get(Ids.Strength) is { } given && double.TryParse(given, NumberStyles.Float, CultureInfo.InvariantCulture, out double st) &&
            double.IsFinite(st) && (st < 0 || st > 1))
        { error = "Type the strength as 0 to 1 or as 0% to 100% (0.5 and 50% are the same)."; return false; }
        return true;
    }

    private static bool Clears(string value) => value.Equals("none", StringComparison.OrdinalIgnoreCase) || value.Equals("auto", StringComparison.OrdinalIgnoreCase);

    private static string? Percent(string value) =>
        value.EndsWith('%') && double.TryParse(value[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out double p) && double.IsFinite(p)
            ? (p / 100).ToString("R", CultureInfo.InvariantCulture) : null;

    /// <summary>These settings with <paramref name="typed"/> on top (<see cref="TryTyped"/>), as request keys to check.</summary>
    public ShaperArgs Merge(ShaperArgs typed)
    {
        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in Write(new ShaperArgs()).Items) merged[k] = v;
        foreach (var (k, v) in typed.Items)
        {
            if (v.Length == 0) { merged.Remove(k); continue; }
            merged[k] = v;
            if (k == Ids.Radius) merged[Ids.Size] = v;
        }
        var args = new ShaperArgs();
        foreach (var (k, v) in merged) args.Set(k, v);
        return args;
    }

    /// <summary>"smooth, size 6, strength 50%, soft edge" (plus the material, replace's source and the mask when set).</summary>
    public string Describe()
    {
        var parts = new List<string>
        {
            Kind,
            "size " + Size.ToString("0.##", CultureInfo.InvariantCulture),
            "strength " + Strength.ToString("0%", CultureInfo.InvariantCulture),
            EdgeWord(Falloff) + " edge",
        };
        if (Pattern is { } pattern) parts.Add(MaterialText(pattern));
        if (Kind == "replace" && From is { } from) parts.Add("replacing " + MaterialText(from));
        if (Mask is { } mask) parts.Add("only " + mask.Replace(",", " and ", StringComparison.Ordinal));
        if (Kind == "flatten" && Y is { } y) parts.Add("levels to y=" + y.ToString(CultureInfo.InvariantCulture));
        return string.Join(", ", parts);
    }

    /// <summary>The hint chip: "Smooth · 6".</summary>
    public string Status => char.ToUpperInvariant(Kind[0]) + Kind[1..] + " · " + Size.ToString("0.##", CultureInfo.InvariantCulture);

    private static string MaterialText(string pattern)
    {
        var names = pattern.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Split(':')[0])
            .Select(p => byte.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte m) ? KernelArgs.MaterialName(m) : p)
            .Distinct().ToArray();
        return names.Length <= 1 ? names.FirstOrDefault() ?? pattern : "a mix of " + string.Join(" and ", names);
    }
}
