using System.Text.Json;
using System.Text.RegularExpressions;
using KilnShaper.Protocol;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>The locale guards (locales/README.md): every key the code names is in en.json, en.json has no key nobody names,
/// a translation's placeholders are en's, and every locales/*.json parses. They read the sources: a key is named by
/// <c>ShaperLocale.Get("key"</c>, <c>ShaperLocale.In(language, "key"</c> or <c>TextRef.Of("key"</c>, with the key as a literal;
/// a call whose key is made at run time carries <c>// text-keys: glob, glob</c> on its line (<c>*</c> is one key part).</summary>
public sealed class LocaleGuardTests
{
    private static readonly Regex Call = new(@"\b(?:ShaperLocale\.(?:Get|In)|TextRef\.Of)\(", RegexOptions.CultureInvariant);
    private static readonly Regex Literal = new(
        @"\G(?:(?:ShaperLocale\.Get|TextRef\.Of)\(\s*|ShaperLocale\.In\([^;""]*?,\s*)""(?<key>[^""\\]+)""(?=\s*[,)])",
        RegexOptions.CultureInvariant);
    private static readonly Regex Marker = new(@"//\s*text-keys:\s*(?<globs>.+)$", RegexOptions.CultureInvariant);

    /// <summary>The keys the sources name, the globs of computed keys, and the calls whose key is neither.</summary>
    internal sealed record Uses(HashSet<string> Keys, List<string> Globs, List<string> Unmarked);

    internal static Uses ScanSources(string root)
    {
        var uses = new Uses(new(StringComparer.Ordinal), [], []);
        foreach (var dir in new[] { "src", "core" })
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root, dir), "*.cs", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (rel.Contains("/obj/") || rel.Contains("/bin/")) continue;
                Scan(File.ReadAllLines(file), rel, uses);
            }
        return uses;
    }

    internal static void Scan(string[] lines, string name, Uses uses)
    {
        // Whole-line comments (and XML docs) are not code: a key in a comment names nothing. Code lines keep their place, so
        // a call can span lines.
        var code = string.Join("\n", lines.Select(l => l.TrimStart().StartsWith("//", StringComparison.Ordinal) ? "" : l));
        foreach (Match m in Call.Matches(code))
        {
            var lit = Literal.Match(code, m.Index);
            if (lit.Success)
            {
                uses.Keys.Add(lit.Groups["key"].Value);
                continue;
            }
            int line = code.AsSpan(0, m.Index).Count('\n');
            if (Marker.Match(lines[line]) is { Success: true } marker)
                uses.Globs.AddRange(marker.Groups["globs"].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
            else uses.Unmarked.Add($"{name}:{line + 1}: {lines[line].Trim()}");
        }
    }

    internal static Regex Glob(string glob) =>
        new("^" + Regex.Escape(glob).Replace(@"\*", "[^.]+") + "$", RegexOptions.CultureInvariant);

    private static string LocalesDir => Path.Combine(TuningTests.FindRoot(), "locales");

    private static Dictionary<string, string> English => JsonLocale.Parse(File.ReadAllText(Path.Combine(LocalesDir, "en.json")));

    // ---- (a) every key used in code exists in en.json ----

    [Fact]
    public void Every_key_the_code_names_is_in_en_json()
    {
        var uses = ScanSources(TuningTests.FindRoot());
        var en = English;
        Assert.NotEmpty(uses.Keys); // the scan sees the call sites (the hint row, the badge, the refusal at least)
        Assert.Empty(uses.Keys.Where(k => !en.ContainsKey(k)).Order(StringComparer.Ordinal));
        foreach (var glob in uses.Globs)
            Assert.True(en.Keys.Any(Glob(glob).IsMatch), $"// text-keys: {glob} matches no key of en.json");
    }

    [Fact]
    public void Every_call_names_its_key_as_a_literal_or_says_which_keys_it_makes()
    {
        Assert.Empty(ScanSources(TuningTests.FindRoot()).Unmarked);
    }

    // ---- (b) en.json has no unused keys ----

    [Fact]
    public void En_json_has_no_key_the_code_never_names()
    {
        var uses = ScanSources(TuningTests.FindRoot());
        var globs = uses.Globs.Select(Glob).ToArray();
        var unused = English.Keys.Where(k => !uses.Keys.Contains(k) && !globs.Any(g => g.IsMatch(k))).Order(StringComparer.Ordinal);
        Assert.Empty(unused);
    }

    // ---- (c) a translation's placeholders are en's ----

    /// <summary>What is wrong with <paramref name="translation"/> against <paramref name="english"/>: a key en lacks, or
    /// a text whose placeholders differ from en's.</summary>
    internal static List<string> PlaceholderFaults(string language, IReadOnlyDictionary<string, string> english,
        IReadOnlyDictionary<string, string> translation)
    {
        var faults = new List<string>();
        foreach (var (key, text) in translation.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!english.TryGetValue(key, out var source))
            {
                faults.Add($"{language}: \"{key}\": en.json has no such key");
                continue;
            }
            var want = JsonLocale.Placeholders(source).Distinct().Order(StringComparer.Ordinal).ToArray();
            var have = JsonLocale.Placeholders(text).Distinct().Order(StringComparer.Ordinal).ToArray();
            if (!want.SequenceEqual(have))
                faults.Add($"{language}: \"{key}\": placeholders {{{string.Join("} {", have)}}} but en has {{{string.Join("} {", want)}}}");
        }
        return faults;
    }

    [Fact]
    public void Every_translation_has_en_s_placeholders_and_only_en_s_keys()
    {
        var en = English;
        foreach (var file in Directory.EnumerateFiles(LocalesDir, "*.json"))
        {
            string language = Path.GetFileNameWithoutExtension(file);
            if (language.Equals("en", StringComparison.OrdinalIgnoreCase)) continue;
            Assert.Empty(PlaceholderFaults(language, en, JsonLocale.Parse(File.ReadAllText(file))));
        }
    }

    [Fact]
    public void The_placeholder_guard_catches_a_lost_renamed_or_extra_placeholder_and_a_stray_key()
    {
        var en = JsonLocale.Parse("""{ "a": "Size {0} × {1}", "b": "Hello {name}", "c": "{count:N0} cells", "d": "{{literal}} braces" }""");
        Assert.Empty(PlaceholderFaults("ko", en,
            JsonLocale.Parse("""{ "a": "{1} × {0} 크기", "b": "{name}님 안녕하세요", "c": "{count:N0}칸", "d": "{{literal}} 괄호" }""")));
        var faults = PlaceholderFaults("ko", en,
            JsonLocale.Parse("""{ "a": "크기 {0}", "b": "{이름}님", "c": "{count}칸 {extra}", "e": "없는 키" }"""));
        Assert.Equal(4, faults.Count);
        Assert.Contains(faults, f => f.Contains("\"a\""));
        Assert.Contains(faults, f => f.Contains("\"b\""));
        Assert.Contains(faults, f => f.Contains("\"c\""));
        Assert.Contains(faults, f => f.Contains("\"e\"") && f.Contains("no such key"));
    }

    // ---- (d) every locales/*.json parses ----

    [Fact]
    public void Every_locale_file_parses_has_a_language_name_and_no_repeated_key()
    {
        var files = Directory.EnumerateFiles(LocalesDir, "*.json").ToArray();
        Assert.Contains(files, f => Path.GetFileName(f) == "en.json");
        foreach (var file in files)
        {
            string name = Path.GetFileNameWithoutExtension(file);
            Assert.True(ShaperLanguage.TryNormalize(name) is not null, $"{name}.json: not a language tag (en, ko, pt-BR)");
            string json = File.ReadAllText(file);
            var table = JsonLocale.Parse(json); // throws on bad JSON or a value that is not a text
            Assert.NotEmpty(table);
            Assert.Empty(Repeated(json).Select(k => $"{name}.json repeats \"{k}\""));
        }
    }

    /// <summary>Keys an object names twice (JSON allows it; the later one would win in silence).</summary>
    internal static List<string> Repeated(string json)
    {
        var repeated = new List<string>();
        var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(json),
            new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var stack = new Stack<(string Prefix, HashSet<string> Seen)>();
        string? pending = null;
        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                    stack.Push((pending ?? "", new HashSet<string>(StringComparer.Ordinal)));
                    pending = null;
                    break;
                case JsonTokenType.EndObject:
                    stack.Pop();
                    break;
                case JsonTokenType.PropertyName:
                    var (prefix, seen) = stack.Peek();
                    string name = reader.GetString()!;
                    string key = prefix.Length == 0 ? name : prefix + "." + name;
                    if (!seen.Add(name)) repeated.Add(key);
                    pending = key;
                    break;
                default:
                    pending = null;
                    break;
            }
        }
        return repeated;
    }

    [Fact]
    public void The_scan_reads_literal_keys_across_lines_skips_comments_and_flags_a_computed_key()
    {
        var uses = new Uses(new(StringComparer.Ordinal), [], []);
        Scan([
            "var a = ShaperLocale.Get(\"hints.corner1\");",
            "var b = ShaperLocale.In(ctx.Language, \"errors.no_selection\", n);",
            "var c = ShaperLocale.In(LanguageOf(player, true),",
            "    \"errors.two\");",
            "var d = TextRef.Of(\"core.three\", 1);",
            "/// <c>ShaperLocale.Get(\"doc.only\")</c>",
            "// ShaperLocale.Get(\"comment.only\")",
            "var e = ShaperLocale.Get(\"tools.\" + id + \".name\"); // text-keys: tools.*.name",
            "var f = ShaperLocale.Get(key);",
        ], "Sample.cs", uses);
        Assert.Equal(["core.three", "errors.no_selection", "errors.two", "hints.corner1"], uses.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["tools.*.name"], uses.Globs);
        Assert.Equal(["Sample.cs:9: var f = ShaperLocale.Get(key);"], uses.Unmarked);
        Assert.Matches(Glob("tools.*.name"), "tools.fill.name");
        Assert.DoesNotMatch(Glob("tools.*.name"), "tools.fill.extra.name");
        Assert.Equal(["a.b"], Repeated("""{ "a": { "b": "1", "c": "2", "b": "3" }, "d": { "b": "4" } }"""));
    }
}
