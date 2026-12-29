// Local catalog documents. Use Builtin(version).Export() for authoring, Validation(schema) for closed validation.
using System.Text.Json.Nodes;
using A2UI.WinUI.Expressions;

namespace A2UI.WinUI.Protocol;

/// <summary>Bundles only trusted common definitions. Catalog IDs never trigger URI or file access.</summary>
internal static class CatalogDocuments
{
    private static readonly JsonObject Sources = Load();
    private static readonly JsonObject Common = WireSchemas.CommonTypes()["$defs"]!.AsObject();
    private const string LegacyId = "https://a2ui.org/specification/v0_8/standard_catalog_definition.json";
    private const string CommonPrefix = "common_types.json#/$defs/";

    private static JsonObject Load()
    {
        using var stream = typeof(CatalogDocuments).Assembly.GetManifestResourceStream("A2UI.CatalogSources.json")!;
        return JsonNode.Parse(stream)!.AsObject();
    }

    internal static CatalogSchema Builtin(string version) => version switch
    {
        ProtocolVersions.V08 => CatalogSchema.Read(Sources[version]!.AsObject(), LegacyId, version),
        ProtocolVersions.V1 => CatalogSchema.Read(Sources[version]!.AsObject(), PureFunctions.Basic),
        _ => throw new NotSupportedException(),
    };

    internal static JsonObject Validation(CatalogSchema schema)
    {
        var source = schema.Export();
        var legacy = schema.Version == ProtocolVersions.V08;
        var definitions = source["$defs"]?.DeepClone().AsObject() ?? new();
        var components = new JsonObject();
        var document = new JsonObject
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema", ["catalogId"] = schema.Id,
            ["components"] = components, ["$defs"] = definitions,
        };
        if (!legacy) document.Add("protocolVersion", schema.Version);
        if (source["instructions"] != null) document.Add("instructions", source["instructions"]!.DeepClone());
        if (source["styles"] is JsonObject styles)
            definitions["theme"] = new JsonObject { ["type"] = "object", ["properties"] = styles.DeepClone() };
        foreach (var (name, spec) in schema.Components) components.Add(name, Flatten(name, spec!.AsObject(), legacy));
        definitions["anyComponent"] = Union(components, "components");
        if (!legacy)
        {
            definitions.Remove("anyFunction");
            if (schema.Functions.Count != 0)
            {
                document["functions"] = schema.Functions.DeepClone();
                definitions["anyFunction"] = Union(schema.Functions, "functions");
            }
        }
        Bundle(document, definitions);
        if (schema.Version != ProtocolVersions.V1 && definitions["ComponentId"] is JsonObject componentId)
            componentId.Remove("pattern");
        return document;
    }

    internal static JsonObject Union(JsonObject entries, string group)
    {
        if (entries.Count == 0) return new() { ["not"] = new JsonObject() };
        var choices = new JsonArray();
        foreach (var entry in entries) choices.Add(new JsonObject { ["$ref"] = $"#/{group}/{entry.Key}" });
        var result = new JsonObject { ["oneOf"] = choices };
        if (group == "components") result.Add("discriminator", new JsonObject { ["propertyName"] = "component" });
        return result;
    }

    private static JsonObject Flatten(string name, JsonObject spec, bool legacy)
    {
        var properties = new JsonObject { ["id"] = new JsonObject { ["$ref"] = CommonPrefix + "ComponentId" } };
        var required = new HashSet<string>(StringComparer.Ordinal) { "id" };
        var result = new JsonObject { ["type"] = "object", ["properties"] = properties };
        void Merge(JsonObject part, bool mixin, bool commonEnvelope = false)
        {
            // Flatten only the object mixins whose constraints survive the projection.
            // A local leaf reference inside a property is preserved by Bundle.
            if (mixin && part.Any(field => field.Key is not ("$ref" or "type" or "properties" or "required" or "allOf" or "description" or "title")) ||
                part["type"] is { } type && (string?)type != "object")
                throw new FormatException("Unsupported component mixin constraint.");
            if (part["$ref"] is JsonValue reference)
            {
                var path = reference.GetValue<string>();
                if (!path.StartsWith(CommonPrefix, StringComparison.Ordinal))
                    throw new FormatException("Unsupported component mixin reference.");
                var key = path[CommonPrefix.Length..];
                if (Common[key] is not JsonObject shared) throw new FormatException("Unknown common mixin.");
                Merge(shared, true, key == "ComponentCommon");
            }
            if (part["allOf"] is JsonArray bases) foreach (var item in bases) Merge(item!.AsObject(), true);
            foreach (var (key, value) in part["properties"]?.AsObject() ?? [])
            {
                if (commonEnvelope && key is "id" or EnvelopeKeys.CatalogId) continue;
                if (key == "component" && value is JsonObject { Count: 1 } discriminator &&
                    (string?)discriminator["const"] == name) continue;
                if (key is "id" or "component" or EnvelopeKeys.CatalogId)
                    throw new FormatException("Unsupported component envelope constraint.");
                if (properties.ContainsKey(key) && !JsonNode.DeepEquals(properties[key], value))
                    throw new FormatException("Overlapping component property constraints.");
                properties[key] = value?.DeepClone();
            }
            foreach (var field in part["required"]?.AsArray() ?? []) required.Add((string)field!);
            if (!mixin)
                foreach (var (key, value) in part)
                    if (key is not ("type" or "required" or "properties" or "allOf" or "additionalProperties"))
                        result[key] = value?.DeepClone();
        }
        Merge(spec, false);
        properties["component"] = new JsonObject { ["const"] = name };
        required.Add("component");
        result["required"] = new JsonArray(required.Select(k => JsonValue.Create(k)).ToArray());
        if (legacy || spec["additionalProperties"]?.ToString() == "false") result["unevaluatedProperties"] = false;
        return result;
    }

    private static void Bundle(JsonObject document, JsonObject definitions)
    {
        var needed = new Queue<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Rewrite(JsonNode? node, bool annotate)
        {
            if (node is JsonArray array) foreach (var item in array) Rewrite(item, annotate);
            if (node is not JsonObject obj) return;
            if (obj["$ref"] is JsonValue reference)
            {
                var path = reference.GetValue<string>();
                if (path.StartsWith("common_types.json#", StringComparison.Ordinal) || path.StartsWith("catalog.json#", StringComparison.Ordinal))
                    obj["$ref"] = path = path[path.IndexOf('#')..];
                if (!path.StartsWith("#/", StringComparison.Ordinal)) throw new FormatException("Nonlocal reference.");
                if (path.StartsWith("#/$defs/", StringComparison.Ordinal))
                {
                    var name = path[8..];
                    if (Common[name] is JsonObject type)
                    {
                        if (seen.Add(name)) needed.Enqueue(name);
                        if (annotate && !obj.ContainsKey("description") && type["description"] != null)
                            obj.Add("description", type["description"]!.DeepClone());
                    }
                }
            }
            foreach (var entry in obj) Rewrite(entry.Value, annotate);
        }
        Rewrite(document, true);
        while (needed.TryDequeue(out var name))
        {
            if (definitions.ContainsKey(name)) throw new FormatException("Common type collision.");
            var type = Common[name]!.DeepClone();
            Rewrite(type, false);
            definitions.Add(name, type);
        }
    }
}
