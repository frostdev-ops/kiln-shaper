using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;

namespace KilnShaper.Core.Tests.Schematics;

// Small test-only interpreter of the JSON Schema keywords used by K13. The checked-in file is the UNMODIFIED
// upstream content-pack schema, not an exporter-specific redefinition. Unknown keywords fail closed unless annotations.
internal static class K13Schema
{
    private static readonly JsonObject schema = JsonNode.Parse(File.ReadAllText(Path.Combine(SchematicTests.Fixtures, "content-pack.schema.json")))!.AsObject();
    private static readonly HashSet<string> annotations = ["$schema", "$id", "title", "description", "default", "$defs"];
    internal static JsonObject Root => schema;
    internal static void AssertValid(JsonNode value) => Assert.True(Matches(schema, value), "Export does not match Kiln's content-pack schema.");
    internal static bool Matches(JsonObject rule, JsonNode? value)
    {
        foreach (var property in rule)
        {
            var key = property.Key; var test = property.Value!;
            if (annotations.Contains(key) || key.StartsWith("x-kiln-", StringComparison.Ordinal)) continue;
            switch (key)
            {
                case "$ref":
                    var target = test.GetValue<string>();
                    Assert.StartsWith("#/$defs/", target);
                    if (!Matches(schema["$defs"]![target[8..]]!.AsObject(), value)) return false;
                    break;
                case "type":
                    bool correct = test.GetValue<string>() switch
                    {
                        "object" => value is JsonObject, "array" => value is JsonArray,
                        "string" => value is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.String,
                        "number" => value is JsonValue n && n.GetValueKind() == System.Text.Json.JsonValueKind.Number,
                        "integer" => value is JsonValue i && i.GetValueKind() == System.Text.Json.JsonValueKind.Number && double.IsInteger((double)i),
                        "boolean" => value is JsonValue b && b.GetValueKind() is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False,
                        _ => throw new InvalidOperationException("Unsupported schema type: " + test)
                    };
                    if (!correct) return false;
                    break;
                case "properties":
                    if (value is JsonObject obj)
                        foreach (var p in test.AsObject())
                            if (obj.TryGetPropertyValue(p.Key, out var child) && !Matches(p.Value!.AsObject(), child)) return false;
                    break;
                case "required":
                    if (value is JsonObject required && test.AsArray().Any(k => !required.ContainsKey(k!.GetValue<string>()))) return false;
                    break;
                case "propertyNames":
                    if (value is JsonObject named && named.Any(p => !Matches(test.AsObject(), JsonValue.Create(p.Key)))) return false;
                    break;
                case "patternProperties":
                    if (value is JsonObject patterned)
                        foreach (var pattern in test.AsObject())
                            foreach (var item in patterned.Where(p => Regex.IsMatch(p.Key, pattern.Key)))
                                if (!Matches(pattern.Value!.AsObject(), item.Value)) return false;
                    break;
                case "additionalProperties":
                    if (value is JsonObject extra)
                        foreach (var p in extra)
                        {
                            if (rule["properties"]?.AsObject().ContainsKey(p.Key) == true || rule["patternProperties"]?.AsObject().Any(k => Regex.IsMatch(p.Key, k.Key)) == true) continue;
                            if (test is JsonValue allow) { if (!(bool)allow) return false; }
                            else if (!Matches(test.AsObject(), p.Value)) return false;
                        }
                    break;
                case "allOf": if (test.AsArray().Any(child => !Matches(child!.AsObject(), value))) return false; break;
                case "if":
                    if (Matches(test.AsObject(), value) && rule["then"] is JsonObject then && !Matches(then, value)) return false;
                    break;
                case "then": break; // handled with if
                case "const": if (!JsonNode.DeepEquals(test, value)) return false; break;
                case "enum": if (!test.AsArray().Any(v => JsonNode.DeepEquals(v, value))) return false; break;
                case "pattern": if (value is JsonValue str && str.GetValueKind() == System.Text.Json.JsonValueKind.String && !Regex.IsMatch(str.GetValue<string>(), test.GetValue<string>())) return false; break;
                case "minLength": if (value is JsonValue min && min.GetValue<string>().Length < (int)test) return false; break;
                case "maxLength": if (value is JsonValue max && max.GetValue<string>().Length > (int)test) return false; break;
                case "minItems": if (value is JsonArray minA && minA.Count < (int)test) return false; break;
                case "maxItems": if (value is JsonArray maxA && maxA.Count > (int)test) return false; break;
                case "uniqueItems":
                    if ((bool)test && value is JsonArray unique)
                        for (int i = 0; i < unique.Count; i++) for (int j = i + 1; j < unique.Count; j++) if (JsonNode.DeepEquals(unique[i], unique[j])) return false;
                    break;
                case "items": if (value is JsonArray items && items.Any(v => !Matches(test.AsObject(), v))) return false; break;
                default: throw new InvalidOperationException("Unsupported schema keyword: " + key);
            }
        }
        return true;
    }
}
