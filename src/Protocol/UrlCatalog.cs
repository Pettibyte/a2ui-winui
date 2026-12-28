using System.Text.Json;
using System.Text.Json.Nodes;

namespace A2UI.WinUI.Protocol;

/// <summary>Validates the catalog-side URL annotation without resolving external schemas.</summary>
internal static class UrlCatalog
{
    internal const string Keyword = "x-a2ui-url-context";
    private static readonly HashSet<string> Contexts = new(StringComparer.Ordinal)
        { "media", "navigation", "embed", "none" };
    private static readonly HashSet<string> Unsupported = new(StringComparer.Ordinal)
        { "patternProperties", "unevaluatedProperties", "prefixItems", "if", "then", "else",
          "not", "contains", "dependentSchemas" };

    internal static void Validate(JsonObject source, string version)
    {
        if (version != ProtocolVersions.V1) return;
        if (source.ContainsKey(Keyword)) throw new FormatException("URL annotation is not valid on the catalog root.");
        if (source["components"] is JsonObject components)
            foreach (var (name, component) in components)
                if (component is JsonObject schema)
                    ValidateSchema(schema, source, true, $"components/{name}", new());
        if (source["functions"] is JsonObject functions)
            foreach (var (name, function) in functions)
                if (function is JsonObject schema)
                    ValidateSchema(schema, source, false, $"functions/{name}", new());
        if (source["$defs"] is JsonObject defs)
            foreach (var (name, definition) in defs)
                if (definition is JsonObject schema)
                    ValidateSchema(schema, source, true, $"$defs/{name}", new());
        if (source["theme"] is JsonObject theme)
            ValidateSchema(theme, source, true, "theme", new());
    }

    private static void ValidateSchema(JsonObject schema, JsonObject root, bool allow, string path,
        HashSet<string> references)
    {
        if (schema.ContainsKey(Keyword))
        {
            var mark = schema[Keyword];
            if (mark is not JsonValue value || !value.TryGetValue<string>(out var context) ||
                !Contexts.Contains(context))
                throw new FormatException($"Invalid {Keyword} at {path}.");
            if (context != "none")
            {
                if (!allow) throw new FormatException($"Unsupported {Keyword} placement at {path}.");
                ValidateType(schema, root, path, new());
            }
        }

        if (schema["$ref"] is JsonValue reference &&
            reference.TryGetValue<string>(out var target) && target.StartsWith("#/$defs/", StringComparison.Ordinal))
        {
            var name = target[8..];
            if (root["$defs"]?[name] is JsonObject definition)
            {
                var key = $"{name}|{allow}";
                if (references.Add(key))
                {
                    ValidateSchema(definition, root, allow, $"{path}/$ref/{name}", references);
                    references.Remove(key);
                }
            }
        }

        foreach (var (key, value) in schema)
        {
            if (key is Keyword or "$ref" or "const" or "default" or "enum" or "examples" or
                "description" or "title" or "required") continue;
            var childAllow = Unsupported.Contains(key) ? false : allow;
            switch (value)
            {
                case JsonObject child when key is "properties" or "items" or "additionalProperties" or "$defs":
                    if (key == "$defs")
                    {
                        foreach (var (name, definition) in child)
                            if (definition is JsonObject definitionSchema)
                                ValidateSchema(definitionSchema, root, true, $"{path}/{key}/{name}", references);
                    }
                    else if (key == "properties")
                    {
                        foreach (var (name, property) in child)
                            if (property is JsonObject propertySchema)
                                ValidateSchema(propertySchema, root, childAllow, $"{path}/{key}/{name}", references);
                    }
                    else ValidateSchema(child, root, childAllow, $"{path}/{key}", references);
                    break;
                case JsonArray array when key is "allOf" or "anyOf" or "oneOf" or "prefixItems":
                    for (var i = 0; i < array.Count; i++)
                        if (array[i] is JsonObject item)
                            ValidateSchema(item, root, childAllow, $"{path}/{key}/{i}", references);
                    break;
                case JsonObject child when Unsupported.Contains(key):
                    ValidateSchema(child, root, false, $"{path}/{key}", references);
                    break;
                case JsonObject child:
                    // Unknown applicators are not a supported URL annotation placement.
                    ValidateSchema(child, root, false, $"{path}/{key}", references);
                    break;
                case JsonArray array:
                    foreach (var item in array)
                        if (item is JsonObject child) ValidateSchema(child, root, false, $"{path}/{key}", references);
                    break;
            }
        }
    }

    private static void ValidateType(JsonObject schema, JsonObject root, string path, HashSet<string> references)
    {
        JsonNode? declared = schema["type"];
        if (declared == null && schema["$ref"] is JsonValue reference &&
            reference.TryGetValue<string>(out var target) && target.StartsWith("#/$defs/", StringComparison.Ordinal) &&
            root["$defs"]?[target[8..]] is JsonObject definition && references.Add(target))
        {
            ValidateType(definition, root, path + "/" + target, references);
            references.Remove(target);
            return;
        }
        if (declared == null) return;
        var types = declared is JsonArray array
            ? array.Select(node => node is JsonValue value && value.TryGetValue<string>(out var name) ? name : null).ToArray()
            : declared is JsonValue value && value.TryGetValue<string>(out var name) ? [name] : [];
        if (types.Length == 0 || types.Any(type => type == null)) return;
        var strings = types.Count(type => type is "string" or "array");
        if (strings == 0) throw new FormatException($"URL annotation requires a string or array schema at {path}.");
        if (!types.Contains("array")) return;
        if (schema["items"] is not JsonObject items || items["type"] == null) return;
        var itemTypes = items["type"] is JsonArray itemArray
            ? itemArray.Select(node => node is JsonValue itemValue && itemValue.TryGetValue<string>(out var name) ? name : null).ToArray()
            : items["type"] is JsonValue itemValue && itemValue.TryGetValue<string>(out var itemName) ? [itemName] : [];
        if (itemTypes.Length == 0 || itemTypes.Any(type => type == null)) return;
        if (itemTypes.Contains("array") || !itemTypes.Contains("string"))
            throw new FormatException($"URL-marked array items must be strings at {path}.");
    }
}
