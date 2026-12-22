using System.Globalization;
using KilnShaper.Protocol;
using Ids = KilnShaper.Panel.ShaperToolIds;

namespace KilnShaper.Ops;

/// <summary>One Shaper Brush's settings (s3-brush): what <c>//brush</c> sets and the held brush dabs with. The server
/// keeps one per player and brush number for the session (<see cref="StateKeyOf"/>) and merges each <c>//brush</c> into it:
/// only the values typed change. The game keeps a copy in its own settings file and gives it back to the server on joining
/// (<see cref="Sync"/>), so a relog keeps it. Request keys are the brush operation's own (kind, radius/size, strength,
/// falloff, pattern, from, mask); players type <c>edge=firm|fading|soft</c> (<c>falloff=</c> stays a hidden alias).</summary>
/// <param name="Kind">add, dig, smooth, paint, flatten or replace.</param>
/// <param name="Size">The radius in cells, from 0 (one cell); no upper limit of Shaper's own (<see cref="MaxSize"/>).</param>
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

    /// <summary>The server's per-player copy in <c>PlayerShaperState.Extra</c> (number 1's).</summary>
    public const string StateKey = "brush.preset";

    /// <summary><see cref="StateKey"/> for brush <paramref name="number"/>.</summary>
    public static string StateKeyOf(int number) => number == 1 ? StateKey : StateKey + "." + number.ToString(CultureInfo.InvariantCulture);

    /// <summary>Request and answer key: which numbered brush a set-up is for, "1" to "8", or <see cref="New"/> (a request). Left
    /// out: the server picks (a typed command), or number 1. Only sent to a server with
    /// <see cref="ServerCan.NumberedBrushes"/>.</summary>
    public const string NumberKey = "brush.n";

    /// <summary><see cref="NumberKey"/>'s value, and the word players type, for a brush the bag doesn't hold yet.</summary>
    public const string New = "new";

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
        [Ids.Kind, Ids.Size, Ids.Radius, Ids.Strength, Ids.Material, Ids.Pattern, Ids.From, Ids.Mask, "falloff", "edge", YKey, SetKey, NumberKey];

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

    /// <summary>The settings file's text for numbers 2 and up: <c>2:kind=dig;radius=2|3:kind=…</c> (no setting holds <c>|</c>).
    /// A broken part is left out; the others are kept.</summary>
    public static IReadOnlyDictionary<int, BrushPreset> ParseNumbered(string? text)
    {
        var all = new Dictionary<int, BrushPreset>();
        foreach (var (number, settings) in Parts(text))
            if (Parse(settings) is { } preset) all[number] = preset;
        return all;
    }

    /// <summary><paramref name="text"/> (<see cref="ParseNumbered"/>) with <paramref name="number"/> set to
    /// <paramref name="preset"/>.</summary>
    public static string WithNumber(string? text, int number, BrushPreset preset)
    {
        var all = new SortedDictionary<int, string>(Parts(text).ToDictionary(p => p.Number, p => p.Settings)) { [number] = preset.Text };
        return string.Join("|", all.Select(p => p.Key.ToString(CultureInfo.InvariantCulture) + ":" + p.Value));
    }

    private static IEnumerable<(int Number, string Settings)> Parts(string? text)
    {
        var seen = new HashSet<int>();
        foreach (string part in (text ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int colon = part.IndexOf(':');
            if (colon > 0 && int.TryParse(part[..colon], NumberStyles.None, CultureInfo.InvariantCulture, out int number) &&
                number is > 1 and <= Tools.ShaperBrushItem.Count && seen.Add(number))
                yield return (number, part[(colon + 1)..]);
        }
    }

    /// <summary>The values a <c>//brush</c> typed, as request keys (an empty material or mask clears it). Positional words go
    /// by what they are: a tool, an edge word, a number (size, then strength; "50%" is a strength), else a material.</summary>
    public static bool TryTyped(ShaperArgs args, out ShaperArgs typed, out string? error, string? language = null)
    {
        typed = new ShaperArgs();
        error = null;
        foreach (var (key, raw) in args.Items)
        {
            string value = raw.Trim();
            if (!key.StartsWith('#') && !SetUpKeys.Contains(key))
            {
                error = ShaperLocale.In(language, "ops.brush.unknown_key", key);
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
                case NumberKey: typed.Set(NumberKey, value.ToLowerInvariant()); break;
                case "falloff": typed.Set("falloff", value.ToLowerInvariant()); break;
                case "edge":
                    if (EdgeToFalloff(value) is not { } falloff) { error = ShaperLocale.In(language, "ops.brush.bad_edge"); return false; }
                    typed.Set("falloff", falloff);
                    break;
            }
        }
        bool size = typed.Has(Ids.Radius), strength = typed.Has(Ids.Strength);
        for (int i = 0; args.Positional(i) is { } raw; i++)
        {
            string word = raw.Trim(), lower = word.ToLowerInvariant();
            if (lower == New)
            {
                if (!typed.Has(NumberKey)) typed.Set(NumberKey, New);
            }
            else if (Kinds.Contains(lower))
            {
                if (!typed.Has(Ids.Kind)) typed.Set(Ids.Kind, lower);
                else if (typed.Get(Ids.Kind) != lower) { error = ShaperLocale.In(language, "ops.brush.one_tool"); return false; }
            }
            else if (EdgeToFalloff(lower) is { } falloff) typed.Set("falloff", falloff);
            else if (Percent(word) is { } p)
            {
                if (strength) { error = ShaperLocale.In(language, "ops.brush.strength_once"); return false; }
                typed.Set(Ids.Strength, p);
                strength = true;
            }
            else if (double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            {
                if (!size) { typed.Set(Ids.Radius, word); size = true; }
                else if (!strength) { typed.Set(Ids.Strength, word); strength = true; }
                else if (typed.Has(Ids.Strength) && args.Has(Ids.Strength)) { error = ShaperLocale.In(language, "ops.brush.strength_once"); return false; }
                else { error = ShaperLocale.In(language, "ops.brush.too_many_numbers"); return false; }
            }
            else if (!typed.Has(Ids.Pattern)) typed.Set(Ids.Pattern, Clears(word) ? "" : word);
            else { error = ShaperLocale.In(language, "ops.brush.unknown_word", word); return false; }
        }
        // Strength comes as 0 to 1 or as a percentage; "50" alone is neither.
        if (typed.Get(Ids.Strength) is { } given && double.TryParse(given, NumberStyles.Float, CultureInfo.InvariantCulture, out double st) &&
            double.IsFinite(st) && (st < 0 || st > 1))
        { error = ShaperLocale.In(language, "ops.brush.strength_range"); return false; }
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
            if (k == NumberKey) continue; // which brush, not one of its settings
            if (v.Length == 0) { merged.Remove(k); continue; }
            merged[k] = v;
            if (k == Ids.Radius) merged[Ids.Size] = v;
        }
        var args = new ShaperArgs();
        foreach (var (k, v) in merged) args.Set(k, v);
        return args;
    }

    /// <summary>"smooth, size 6, strength 50%, soft edge" (plus the material, replace's source and the mask when set), in
    /// <paramref name="language"/> (the player's). <paramref name="nameOf"/> names a material
    /// (<see cref="KernelArgs.MaterialName"/> without it).</summary>
    public string Describe(string? language, Func<byte, string>? nameOf = null)
    {
        nameOf ??= KernelArgs.MaterialName;
        var parts = new List<string>
        {
            ShaperLocale.In(language, "ops.brush.kind." + Kind), // text-keys: ops.brush.kind.*
            ShaperLocale.In(language, "ops.brush.describe.size", Size),
            ShaperLocale.In(language, "ops.brush.describe.strength", Strength),
            ShaperLocale.In(language, "ops.brush.describe.edge." + EdgeWord(Falloff)), // text-keys: ops.brush.describe.edge.*
        };
        if (Pattern is { } pattern) parts.Add(MaterialText(pattern, language, nameOf));
        if (Kind == "replace" && From is { } from) parts.Add(ShaperLocale.In(language, "ops.brush.describe.replacing", MaterialText(from, language, nameOf)));
        if (Mask is { } mask) parts.Add(ShaperLocale.In(language, "ops.brush.describe.only", And(mask.Split(','), language)));
        if (Kind == "flatten" && Y is { } y) parts.Add(ShaperLocale.In(language, "ops.brush.describe.levels_to", y));
        return string.Join(", ", parts);
    }

    /// <summary>The hint chip: "Smooth · 9 across", in the game's language (the client's), with the tool's name on its card.</summary>
    public string Status => ShaperLocale.Get("ops.brush.status", Client.ShaperToolText.BrushName(Kind), Preview.BrushFootprint.Across(Size));

    private static string MaterialText(string pattern, string? language, Func<byte, string> nameOf)
    {
        var names = pattern.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Split(':')[0])
            .Select(p => byte.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte m) ? nameOf(m) : p)
            .Distinct().ToArray();
        return names.Length <= 1 ? names.FirstOrDefault() ?? pattern : ShaperLocale.In(language, "ops.brush.describe.mix", And(names, language));
    }

    // "a and b and c" (materials and mask words are what players type: not texts).
    private static string And(IEnumerable<string> words, string? language) =>
        words.Aggregate((a, b) => ShaperLocale.In(language, "ops.brush.describe.and", a, b));
}
