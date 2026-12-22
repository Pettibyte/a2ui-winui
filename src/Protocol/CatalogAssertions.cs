// Compile the independent assertions at a single schema location, not a second schema tree.
// Usage: assertions.Accepts(part, value) inside the bounded CatalogSchema traversal.
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;

namespace A2UI.WinUI.Protocol;

/// <summary>JsonSchema.Net owns local value constraints. Never interpret its diagnostic paths as mount slots.</summary>
internal sealed class CatalogAssertions
{
    private static readonly EvaluationOptions Flag = new() { OutputFormat = OutputFormat.Flag };
    private readonly ConditionalWeakTable<JsonNode, Prepared> _cache = new();

    private sealed record Prepared(JsonSchema? Schema, bool Integral = false);

    private static Prepared Prepare(JsonNode part)
    {
        // Only assertion values cross this boundary. A $ref inside const or enum is data.
        // Keep A2UI formats, non-backtracking patterns, common types and applicators outside.
        JsonObject? rules = null;
        foreach (var (key, value) in part.AsObject())
        {
            if (key is "type" or "enum" or "const" or "required" or "minItems" or "maxItems" or
                "minimum" or "maximum" or "exclusiveMinimum" or "exclusiveMaximum" or "multipleOf" or
                "minLength" or "maxLength" or "minProperties" or "maxProperties")
                (rules ??= new()).Add(key, value?.DeepClone());
        }
        if (rules == null) return new(null);
        // 9.7.3 rejects the integer 40e-1. Delegate JSON kind checks to the library,
        // but use the same exact decimal test as Basic and Slider for integrality.
        bool integral = false;
        if (rules["type"] is JsonArray types)
        {
            if (!types.Any(t => (string?)t == "number"))
            {
                for (int i = 0; i < types.Count; i++)
                    if ((string?)types[i] == "integer") { types[i] = "number"; integral = true; }
            }
        }
        else if ((string?)rules["type"] == "integer")
        {
            rules["type"] = "number";
            integral = true;
        }
        var options = new BuildOptions
        {
            SchemaRegistry = new SchemaRegistry { Fetch = (_, _) => throw new FormatException("External schemas are disabled.") }
        };
        return new(JsonSchema.FromText(rules.ToJsonString(), options), integral);
    }

    internal bool Accepts(JsonNode part, JsonNode? value)
    {
        var prepared = _cache.GetValue(part, Prepare);
        if (prepared.Schema == null) return true;
        if (value?.GetValueKind() == JsonValueKind.Number && part["type"] != null &&
            (prepared.Integral ? !CatalogSchema.IsInteger(value) : !double.IsFinite(value.Deserialize<double>()))) return false;
        var instance = value is JsonValue scalar && scalar.TryGetValue<JsonElement>(out var element)
            ? element : JsonSerializer.SerializeToElement(value);
        return prepared.Schema.Evaluate(instance, Flag).IsValid;
    }
}
