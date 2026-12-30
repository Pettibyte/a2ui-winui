// Local, pinned Basic catalog shape checks. BasicSchema.Component checks a wire definition
// independently of whether a native implementation has been registered. Never fetch $refs.
using System.Text.Json;
using System.Text.Json.Nodes;
using A2UI.WinUI.Expressions;

namespace A2UI.WinUI.Protocol;

/// <summary>Checks the vocabulary used by the embedded Basic projection, not arbitrary JSON Schema.</summary>
internal sealed class BasicSchema(string? surfaceCatalog, Func<string, string, bool>? external = null,
    bool validateChildIds = false, JsonObject? localFunctions = null)
{
    private static readonly JsonNode Catalog = Load();
    private static JsonNode Load()
    {
        using var stream = typeof(BasicSchema).Assembly.GetManifestResourceStream("A2UI.Basic.schema.json")!;
        var catalog = JsonNode.Parse(stream)!;
        if (catalog["catalogId"]!.GetValue<string>() != PureFunctions.Basic || catalog["protocolVersion"]!.GetValue<string>() != ProtocolVersions.V1)
            throw new InvalidDataException("Invalid Basic catalog.");
        return catalog;
    }

    internal static bool ValidFormat(string format, string text) => format switch
    {
        "date" => DateOnly.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out _),
        "time" => !text.Contains('T') && text.Contains(':') && TimeOnly.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out _),
        "date-time" => text.Contains('T') && DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out _),
        "uri" => Uri.IsWellFormedUriString(text, UriKind.Absolute),
        _ => false,
    };

    internal static bool HasComponent(string name) => Catalog["components"]![name] != null;
    internal static bool HasFunction(string name) => Catalog["functions"]![name] != null;
    internal static JsonObject Builtin => Catalog.DeepClone().AsObject();

    internal bool Common(string name, JsonNode? value) => name switch
    {
        "Extensions" => value is JsonObject ext && ext.All(pair => Identifier.Valid(pair.Key)),
        "Surface" => value is JsonObject surface && surface.All(p => p.Key switch
        {
            "component" => p.Value?.GetValueKind() == JsonValueKind.String && p.Value.GetValue<string>() == "Surface",
            "child" => p.Value?.GetValueKind() == JsonValueKind.String && p.Value.GetValue<string>() == "root",
            _ => false,
        }),
        "FunctionResponse" => value is JsonObject response && VersionedEnvelope.Response(response),
        "DataBinding" => value is JsonObject { Count: 1 } binding &&
            binding[EnvelopeKeys.Path] is JsonValue path && path.TryGetValue<string>(out var key) &&
            JsonPointer.IsValid(key.StartsWith('/') ? key : "/" + key),
        "FunctionCall" => Function(value),
        "ComponentId" when validateChildIds => ValidComponentId(value),
        _ => Catalog["types"]![name] is { } type && Matches(type, value),
    };

    private static bool ValidComponentId(JsonNode? value) =>
        value is JsonValue atom && atom.TryGetValue<string>(out var id) && Identifier.Valid(id);

    private static bool Callable(JsonNode? value) => value is JsonObject obj &&
        obj[EnvelopeKeys.Call] is JsonValue fn && fn.TryGetValue<string>(out var name) &&
        (name == EnvelopeKeys.Index || Identifier.Valid(name)) &&
        obj.All(p => p.Key switch
        {
            EnvelopeKeys.Call => true,
            "catalogId" => p.Value?.GetValueKind() == JsonValueKind.String,
            "args" => p.Value is JsonObject args && args.All(arg => Identifier.Valid(arg.Key)),
            _ => false,
        });

    private static JsonNode Type(string name) => Catalog["types"]![name]!;

    // Follow only schema-typed references. A text value equal to a component ID is not a child.
    internal static IEnumerable<string> Children(JsonObject definition)
    {
        var schema = Catalog["components"]![definition["component"]!.GetValue<string>()]!;
        return Read(schema, definition, true);

        static IEnumerable<string> Read(JsonNode schema, JsonNode? value, bool isRoot)
        {
            if (value == null) yield break;
            if (schema["$ref"] != null)
            {
                switch (Reference(schema))
                {
                    case "Child": case "ComponentId":
                        yield return value.GetValue<string>();
                        break;
                    case "ChildList":
                        if (value is JsonArray ids) foreach (var child in ids) yield return child!.GetValue<string>();
                        else yield return value["componentId"]!.GetValue<string>();
                        break;
                }
                yield break;
            }
            if (schema["allOf"] is JsonArray all)
                foreach (var part in all) foreach (var child in Read(part!, value, isRoot)) yield return child;
            if (schema["properties"] is JsonObject fields && value is JsonObject obj)
                foreach (var field in fields)
                {
                    // The envelope ID identifies this occurrence; it is not a child edge.
                    if (isRoot && field.Key == "id") continue;
                    foreach (var child in Read(field.Value!, obj[field.Key], false)) yield return child;
                }
            if (schema["items"] is { } item && value is JsonArray items)
                foreach (var field in items) foreach (var child in Read(item, field, false)) yield return child;
        }
    }

    internal bool Component(JsonObject definition)
    {
        if (definition["component"] is not JsonValue atom || !atom.TryGetValue<string>(out var name) ||
            Catalog["components"]![name] is not { } schema || !Matches(Type("ComponentCommon"), definition)) return false;
        var allowed = Type("ComponentCommon")["properties"]!.AsObject().Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        void Fields(JsonNode part)
        {
            if (part["$ref"] != null) part = Type(Reference(part));
            if (part["properties"] is JsonObject props) allowed.UnionWith(props.Select(p => p.Key));
            if (part["allOf"] is JsonArray bases) foreach (var item in bases) Fields(item!);
        }
        Fields(schema);
        return definition.All(p => allowed.Contains(p.Key)) && Matches(schema, definition);
    }

    private static string Reference(JsonNode schema) => schema["$ref"]!.GetValue<string>().Split('/')[^1];

    internal bool Function(JsonNode? value)
    {
        if (!Callable(value)) return false;
        var call = value!.AsObject();
        var name = call[EnvelopeKeys.Call]!.GetValue<string>();
        if (name == EnvelopeKeys.Index) return !call.ContainsKey("catalogId") && Matches(Type("IndexSystemFunction"), call);
        if (!ExpressionTemplate.Identifier(name)) return false;
        var catalog = call["catalogId"]?.GetValue<string>() ?? surfaceCatalog;
        if (localFunctions != null && catalog == surfaceCatalog)
            return localFunctions[name] is { } declaration && Matches(declaration, call);
        if (external == null && catalog == PureFunctions.Basic && Catalog["functions"]![name] is { } schema) return Matches(schema, call);
        return catalog != null && external?.Invoke(catalog, name) == true && NestedCalls(call["args"]);
    }

    private bool NestedCalls(JsonNode? node) => node switch
    {
        JsonObject obj when obj.ContainsKey(EnvelopeKeys.Call) => Function(obj),
        JsonObject obj => obj.All(pair => NestedCalls(pair.Value)),
        JsonArray array => array.All(NestedCalls),
        _ => true,
    };

    internal bool ValidateProperty(JsonNode schema, JsonNode? value)
    {
        return Matches(schema, value);
    }

    private bool Matches(JsonNode schema, JsonNode? value)
    {
        if (schema["$ref"] != null)
        {
            var name = Reference(schema);
            if (name == "Extensions") return value is JsonObject ext && ext.All(p => ExpressionTemplate.Identifier(p.Key));
            if (name == "FunctionCall") return Function(value);
            if (validateChildIds && name == "ComponentId") return ValidComponentId(value);
            if (name == "DataBinding") return Common(name, value);
            return Matches(Type(name), value);
        }
        if (schema["const"] is { } constant && !JsonNode.DeepEquals(constant, value)) return false;
        if (schema["enum"] is JsonArray choices && !choices.Any(item => JsonNode.DeepEquals(value, item))) return false;
        if (schema["allOf"] is JsonArray all && !all.All(option => Matches(option!, value))) return false;
        if (schema["oneOf"] is JsonArray variants && variants.Count(option => Matches(option!, value)) != 1) return false;
        if (schema["if"] is { } condition && Matches(condition, value) && !Matches(schema["then"]!, value)) return false;
        if (schema["format"] is JsonValue format && value?.GetValueKind() == JsonValueKind.String &&
            !ValidFormat(format.GetValue<string>(), value.GetValue<string>())) return false;
        if (schema["pattern"] is JsonValue pattern && value?.GetValueKind() == JsonValueKind.String &&
            Identifier.IsXidPattern(pattern.GetValue<string>()) && !ValidComponentId(value)) return false;
        switch (schema["type"]?.GetValue<string>())
        {
            case null: return true;
            case "string": return value?.GetValueKind() == JsonValueKind.String;
            case "boolean": return value?.GetValueKind() is JsonValueKind.True or JsonValueKind.False;
            case "integer": case "number":
                if (value?.GetValueKind() != JsonValueKind.Number) return false;
                var n = value.Deserialize<double>();
                return double.IsFinite(n) && (schema["type"]!.GetValue<string>() != "integer" || CatalogSchema.IsInteger(value))
                    && (schema["minimum"] == null || n >= schema["minimum"]!.GetValue<double>());
            case "array": return value is JsonArray array && array.Count >= (schema["minItems"]?.GetValue<int>() ?? 0) &&
                (schema["items"] is not { } items || array.All(item => Matches(items, item)));
            case "object": return value is JsonObject obj && FieldsMatch(schema, obj);
            default: return false;
        }
    }

    private bool FieldsMatch(JsonNode schema, JsonObject obj)
    {
        if (schema["propertyNames"] != null && obj.Any(p => EnvelopeKeys.Reserved(p.Key) && !EnvelopeKeys.Escaped(p.Key))) return false;
        if (schema["required"] is JsonArray keys && keys.Any(k => !obj.ContainsKey(k!.GetValue<string>()))) return false;
        var additional = schema["additionalProperties"] ?? schema["unevaluatedProperties"];
        foreach (var (key, value) in obj)
        {
            if (schema["properties"]?[key] is { } prop)
            {
                if (!Matches(prop, value)) return false;
            }
            else if (additional is JsonObject spec ? !Matches(spec, value) : additional?.GetValueKind() == JsonValueKind.False) return false;
        }
        return true;
    }
}
