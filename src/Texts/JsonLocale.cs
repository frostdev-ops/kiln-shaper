using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Kiln;

namespace KilnShaper;

/// <summary>Locale files read the way Kiln reads a mod's <c>locales/</c> (one JSON object per language, nested objects are
/// dotted keys, comments and trailing commas allowed; the lookup order of <see cref="ModLocale.LookupOrder"/>; placeholders
/// <c>{0}</c>, <c>{name}</c>, <c>{count:N0}</c> in the invariant culture, <c>{{</c> <c>}}</c> for braces). What
/// <see cref="ShaperLocale"/> answers from before the mod loads and in the host tests, where there is no mod instance; a test
/// builds one from in-memory JSON (<see cref="FromJson"/>). Any thread (read-only once built).</summary>
internal sealed class JsonLocale : ITextSource
{
    private static readonly JsonDocumentOptions ReadOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private readonly Dictionary<string, Dictionary<string, string>> tables;

    private JsonLocale(Dictionary<string, Dictionary<string, string>> tables, string language)
    {
        this.tables = tables;
        Language = ModLocale.Normalize(language);
    }

    /// <summary>The "game's" language <see cref="Text"/> answers in (a test sets it; default <c>en-us</c>).</summary>
    public string Language { get; init; }

    /// <summary>The languages that have a table, as normalized tags.</summary>
    public IReadOnlyCollection<string> Languages => tables.Keys;

    /// <summary>One language's table (dotted keys), or null.</summary>
    public IReadOnlyDictionary<string, string>? TableOf(string language) =>
        tables.TryGetValue(ModLocale.Normalize(language), out var t) ? t : null;

    /// <summary>A locale from texts: pairs of a language tag and that file's JSON.</summary>
    public static JsonLocale FromJson(params (string Language, string Json)[] files) => FromJson("en-us", files);

    /// <summary>A locale from texts whose "game" speaks <paramref name="gameLanguage"/>.</summary>
    public static JsonLocale FromJson(string gameLanguage, params (string Language, string Json)[] files)
    {
        var tables = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var (language, json) in files) tables[ModLocale.Normalize(language)] = Parse(json);
        return new(tables, gameLanguage);
    }

    /// <summary>The files of a <c>locales</c> folder (none when it does not exist). A file that does not parse throws.</summary>
    public static JsonLocale FromFolder(string directory, string gameLanguage = "en-us")
    {
        var tables = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        if (Directory.Exists(directory))
            foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
                tables[ModLocale.Normalize(Path.GetFileNameWithoutExtension(file))] = Parse(File.ReadAllText(file));
        return new(tables, gameLanguage);
    }

    /// <summary>The <c>locales</c> folder beside <paramref name="assembly"/> (the mod folder, the tests' output folder); empty
    /// when it has none or cannot be read (a key then comes back as itself, as Kiln answers a missing key).</summary>
    public static JsonLocale Beside(Assembly assembly)
    {
        try
        {
            string? dir = string.IsNullOrEmpty(assembly.Location) ? null : Path.GetDirectoryName(assembly.Location);
            if (dir is not null) return FromFolder(Path.Combine(dir, "locales"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { }
        return new(new(StringComparer.Ordinal), "en-us");
    }

    /// <summary>One locale file's text as a table of dotted keys. Throws <see cref="JsonException"/> or
    /// <see cref="InvalidDataException"/> when it is not one JSON object of texts.</summary>
    public static Dictionary<string, string> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json, ReadOptions);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("a locale file holds one { ... } object");
        var table = new Dictionary<string, string>(StringComparer.Ordinal);
        Flatten(doc.RootElement, "", table);
        return table;
    }

    private static void Flatten(JsonElement obj, string prefix, Dictionary<string, string> into)
    {
        foreach (var p in obj.EnumerateObject())
        {
            var key = prefix.Length == 0 ? p.Name : prefix + "." + p.Name;
            switch (p.Value.ValueKind)
            {
                case JsonValueKind.String: into[key] = p.Value.GetString() ?? ""; break;
                case JsonValueKind.Object: Flatten(p.Value, key, into); break;
                case JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False: into[key] = p.Value.ToString(); break;
                default: throw new InvalidDataException($"'{key}' is not a text");
            }
        }
    }

    /// <inheritdoc />
    public string Text(string key, object?[] args) => TextIn(Language, key, args);

    /// <inheritdoc />
    public string TextIn(string language, string key, object?[] args)
    {
        ArgumentNullException.ThrowIfNull(key);
        foreach (var tag in ModLocale.LookupOrder(language))
            if (tables.TryGetValue(tag, out var table) && table.TryGetValue(key, out var text))
                return args.Length == 0 && text.IndexOf('{') < 0 && text.IndexOf('}') < 0 ? text : Fill(text, args);
        return key;
    }

    /// <summary>The placeholders of a text (<c>{0}</c>, <c>{name}</c>; a format after ':' is not part of the name), as Kiln's
    /// fill reads them; <c>{{</c> and <c>}}</c> are braces, not placeholders.</summary>
    public static IReadOnlyList<string> Placeholders(string template)
    {
        var names = new List<string>();
        for (var i = 0; i < template.Length; i++)
        {
            char c = template[i];
            if ((c == '{' || c == '}') && i + 1 < template.Length && template[i + 1] == c) { i++; continue; }
            if (c != '{' || template.IndexOf('}', i + 1) is not (var end and > 0)) continue;
            var token = template.AsSpan(i + 1, end - i - 1);
            int colon = token.IndexOf(':');
            var name = (colon >= 0 ? token[..colon] : token).Trim().ToString();
            if (name.Length > 0) names.Add(name);
            i = end;
        }
        return names;
    }

    /// <summary>Kiln's fill (Kiln.Api ModLocale.Fill, 0.2.0-dev.32.23), so the tests' English is the game's English.</summary>
    public static string Fill(string template, object?[] args)
    {
        var sb = new StringBuilder(template.Length + 16);
        for (var i = 0; i < template.Length; i++)
        {
            var c = template[i];
            if (c == '{' && i + 1 < template.Length && template[i + 1] == '{') { sb.Append('{'); i++; }
            else if (c == '}' && i + 1 < template.Length && template[i + 1] == '}') { sb.Append('}'); i++; }
            else if (c == '{' && template.IndexOf('}', i + 1) is var end and > 0)
            {
                var token = template.AsSpan(i + 1, end - i - 1);
                var colon = token.IndexOf(':');
                var name = (colon >= 0 ? token[..colon] : token).Trim().ToString();
                var spec = colon >= 0 ? token[(colon + 1)..].ToString() : null;
                if (name.Length > 0 && TryValue(name, args, out var value) && Format(value, spec) is { } filled) sb.Append(filled);
                else sb.Append(template, i, end - i + 1);
                i = end;
            }
            else sb.Append(c);
        }
        return sb.ToString();
    }

    private static string? Format(object? v, string? spec)
    {
        try
        {
            return v switch
            {
                null => "",
                IFormattable f => f.ToString(spec, CultureInfo.InvariantCulture),
                _ => v.ToString() ?? "",
            };
        }
        catch (FormatException) when (spec is not null) { return Format(v, null); }
        catch (Exception) { return null; }
    }

    private static bool TryValue(string name, object?[] args, out object? value)
    {
        value = null;
        if (name.All(char.IsAsciiDigit))
        {
            if (!int.TryParse(name, CultureInfo.InvariantCulture, out var n) || n >= args.Length) return false;
            value = args[n];
            return true;
        }
        if (args.Length != 1 || args[0] is null) return false;
        switch (args[0])
        {
            case IReadOnlyDictionary<string, object?> ro:
                foreach (var (k, v) in ro)
                    if (string.Equals(k, name, StringComparison.OrdinalIgnoreCase)) { value = v; return true; }
                return false;
            case IDictionary<string, object?> rw:
                foreach (var (k, v) in rw)
                    if (string.Equals(k, name, StringComparison.OrdinalIgnoreCase)) { value = v; return true; }
                return false;
            case string or IFormattable:
                return false;
            default:
            {
                var p = args[0]!.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
                if (p is null || p.GetIndexParameters().Length > 0 || p.GetMethod is null) return false;
                try { value = p.GetValue(args[0]); }
                catch (Exception) { return false; }
                return true;
            }
        }
    }
}
