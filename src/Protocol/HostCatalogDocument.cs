// Load-time validation for host-supplied 1.0 catalog documents. Enforces the
// catalog_definition rules and the protocol's catalog constraints, rejecting
// dangling, disallowed or unsupported assertions instead of silently ignoring
// them. An ID, $id or $ref is never resolved by I/O. Use Read once at registration;
// the returned CatalogSchema is a validated, detached snapshot.
// Example: HostCatalogDocument.Read(catalog.Schema) deep-copies and validates in one step.
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace A2UI.WinUI.Protocol;

/// <summary>Validates one host catalog document against the 1.0 catalog contract, then reads it.</summary>
internal static class HostCatalogDocument
{
    private static readonly HashSet<string> RootKeys = new(StringComparer.Ordinal)
    {
        "$schema", "$id", "protocolVersion", "title", "description", "catalogId", "instructions",
        "metadata", "components", "functions", "$defs",
    };
    // The matcher in CatalogSchema.Matches enforces exactly this vocabulary. Anything else
    // would be silently ignored, so the document is rejected instead.
    private static readonly HashSet<string> SchemaKeywords = new(StringComparer.Ordinal)
    {
        "$ref", "type", "properties", "required", "items", "allOf", "anyOf", "oneOf", "const", "enum",
        "minItems", "maxItems", "format", "if", "then", "pattern", "minimum", "maximum", "additionalProperties", "unevaluatedProperties",
        "minLength", "maxLength", "minProperties", "maxProperties", "multipleOf", "exclusiveMinimum", "exclusiveMaximum",
        "description", "title", "deprecated", "x-deprecated-reason", "default", UrlCatalog.Keyword,
    };
    private static readonly HashSet<string> SchemaTypes = new(StringComparer.Ordinal)
    { "object", "array", "string", "boolean", "number", "integer", "null" };
    private static readonly HashSet<string> ComponentRootKeys = new(StringComparer.Ordinal)
    {
        "type", "description", "title", "deprecated", "x-deprecated-reason", "properties", "required",
        "allOf", "additionalProperties", "unevaluatedProperties", "allowedParents", "allowedChildren",
        "metadata", "default",
    };
    private static readonly HashSet<string> FunctionRootKeys = new(StringComparer.Ordinal)
    {
        "type", "description", "properties", "required", "returnType", "allowedCallers", "requiresUserActivation",
        "deprecated", "x-deprecated-reason",
    };
    private static readonly HashSet<string> CommonTargets = new(StringComparer.Ordinal)
    {
        "ComponentId", "Child", "ChildList", "DynamicString", "DynamicNumber", "DynamicBoolean",
        "DynamicStringList", "DynamicValue", "AccessibilityAttributes", "CheckRule", "Checkable",
        "Action", "DataBinding", "FunctionCall",
    };
    private const string CommonPrefix = "common_types.json#/$defs/";
    private static readonly HashSet<string> ReturnTypes = new(StringComparer.Ordinal)
    { "string", "number", "boolean", "array", "object", "validationResult", "any", "void" };

    private sealed class Document(JsonObject source)
    {
        internal JsonObject Source { get; } = source;
        internal HashSet<string> Visiting { get; } = new(StringComparer.Ordinal);
        internal HashSet<string> Checked { get; } = new(StringComparer.Ordinal);
        internal JsonObject? Defs => Source["$defs"] as JsonObject;
        internal JsonObject? Components => Source["components"] as JsonObject;
        internal JsonObject? Functions => Source["functions"] as JsonObject;
    }

    private static ArgumentException Invalid(string message) => new(message, "host");

    private static string Label(string name) =>
        name.Length <= 96 && !name.Any(char.IsControl) ? name : "[identifier]";

    /// <summary>Validates and reads one host catalog document. The input is not mutated; the result
    /// owns a deep copy. Throws ArgumentException with a structural, redacted field location.</summary>
    internal static CatalogSchema Read(JsonObject input)
    {
        ArgumentNullException.ThrowIfNull(input);
        // DeepClone retains caller-supplied case-insensitive options, even on nested objects.
        JsonObject source;
        try { source = JsonNode.Parse(input.ToJsonString())!.AsObject(); }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            throw Invalid("Schema must be a valid JSON object.");
        }
        Validate(source);
        try { return CatalogSchema.Read(source, hostOwned: true); }
        catch (FormatException error) { throw Invalid(error.Message); }
    }

    private static void Validate(JsonObject source)
    {
        var document = new Document(source);
        foreach (var key in source.Select(pair => pair.Key))
            if (!RootKeys.Contains(key)) throw Invalid($"Unsupported root key '{Label(key)}'.");
        if (source["protocolVersion"] is not JsonValue version || !version.TryGetValue<string>(out var text) || text != ProtocolVersions.V1)
            throw Invalid("protocolVersion must be present and equal to \"1.0\".");
        if (source["catalogId"] is not JsonValue catalog || catalog.GetValueKind() != JsonValueKind.String
            || string.IsNullOrWhiteSpace(catalog.GetValue<string>()))
            throw Invalid("catalogId must be a non-blank string.");
        foreach (var key in new[] { "$schema", "$id", "title", "description", "instructions" })
            if (source.TryGetPropertyValue(key, out var value)
                && (value is not JsonValue atom || atom.GetValueKind() != JsonValueKind.String))
                throw Invalid($"{key} must be a string.");
        if (source.TryGetPropertyValue("metadata", out var metadata) && !VersionedEnvelope.Metadata(metadata))
            throw Invalid("Invalid catalog metadata.");
        if (source.ContainsKey("components"))
        {
            if (document.Components is null) throw Invalid("components must be an object.");
            foreach (var (name, value) in document.Components)
            {
                if (name == "Surface") throw Invalid("The component name \"Surface\" is reserved.");
                if (value is not JsonObject component) throw Invalid($"components/{Label(name)} must be an object.");
                ValidateComponent(document, name, component, $"components/{Label(name)}");
            }
        }
        if (source.ContainsKey("functions"))
        {
            if (document.Functions is null) throw Invalid("functions must be an object.");
            foreach (var (name, value) in document.Functions)
            {
                if (value is not JsonObject definition) throw Invalid($"functions/{Label(name)} must be an object.");
                ValidateFunction(document, name, definition, $"functions/{Label(name)}");
            }
        }
        if (source.ContainsKey("$defs"))
        {
            if (document.Defs is null) throw Invalid("$defs must be an object.");
            ValidateDefs(document);
        }
    }

    private static void ValidateDefs(Document document)
    {
        var defs = document.Defs!;
        if (defs["anyComponent"] is not JsonObject anyComponent) throw Invalid("$defs/anyComponent is required.");
        if (defs["anyFunction"] is not JsonObject anyFunction) throw Invalid("$defs/anyFunction is required.");
        ValidateSelector(document, anyComponent, "components", "$defs/anyComponent");
        ValidateSelector(document, anyFunction, "functions", "$defs/anyFunction");
        foreach (var (key, value) in defs)
        {
            if (key is "anyComponent" or "anyFunction") continue;
            ValidateLeaf(document, key);
            RejectComponentShape(value, $"$defs/{Label(key)}");
        }
    }

    private static void ValidateLeaf(Document document, string key)
    {
        if (document.Checked.Contains(key)) return;
        if (document.Visiting.Count >= 64 || !document.Visiting.Add(key))
            throw Invalid($"Cyclic or excessive reference at $defs/{Label(key)}.");
        ValidateSchema(document, document.Defs![key], $"$defs/{Label(key)}");
        document.Visiting.Remove(key);
        document.Checked.Add(key);
    }

    private static void ValidateSelector(Document document, JsonObject selector, string group, string path)
    {
        var map = group == "components" ? document.Components : document.Functions;
        if (selector is { Count: 1 } && selector["not"] is JsonObject { Count: 0 })
        {
            if (map is { Count: > 0 }) throw Invalid($"{path} must cover every {group} entry.");
            return;
        }
        if (selector.Any(field => field.Key != "oneOf" && !(group == "components" && field.Key == "discriminator")))
            throw Invalid($"{path} has an unsupported selector key.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (selector["oneOf"] is not JsonArray choices) throw Invalid($"{path} must be a oneOf union or an empty not union.");
        var prefix = $"#/{group}/";
        for (int index = 0; index < choices.Count; index++)
        {
            var choice = choices[index];
            if (choice is not JsonObject { Count: 1 } || choice["$ref"] is not JsonValue reference
                || !reference.TryGetValue<string>(out var target) || !target.StartsWith(prefix, StringComparison.Ordinal))
                throw Invalid($"{path}/oneOf/{index} must reference a top-level {group} entry.");
            var entryName = target[prefix.Length..];
            if (!seen.Add(entryName)) throw Invalid($"{path}/oneOf/{index} repeats an entry.");
            if (map is null || map[entryName] is null) throw Invalid($"{path}/oneOf/{index} references a missing {group} entry.");
        }
        if (selector["discriminator"] is { } discriminator
            && (discriminator is not JsonObject { Count: 1 } || discriminator["propertyName"] is not JsonValue property
                || !property.TryGetValue<string>(out var name) || name != "component"))
            throw Invalid($"{path} has an invalid discriminator.");
        if (group == "components" && selector["discriminator"] is null)
            throw Invalid($"{path} must declare discriminator propertyName \"component\".");
        if (seen.Count != (map?.Count ?? 0)) throw Invalid($"{path} must cover every {group} entry.");
    }

    private static void ValidateComponent(Document document, string name, JsonObject schema, string path)
    {
        foreach (var key in schema.Select(pair => pair.Key))
            if (!ComponentRootKeys.Contains(key)) throw Invalid($"{path} uses unsupported key '{Label(key)}'.");
        if (schema["type"] is not JsonValue type || !type.TryGetValue<string>(out var text) || text != "object")
            throw Invalid($"{path}/type must be \"object\".");
        foreach (var key in new[] { "additionalProperties", "unevaluatedProperties" })
        {
            if (!schema.TryGetPropertyValue(key, out var value)) continue;
            if (key == "additionalProperties" && value is JsonObject)
                ValidateSchema(document, value, $"{path}/{key}");
            else if (value?.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
                throw Invalid($"{path}/{key} must be a boolean.");
        }
        if (schema.TryGetPropertyValue("allowedParents", out var parents)) ValidateUniqueNames(parents, $"{path}/allowedParents");
        if (schema.TryGetPropertyValue("allowedChildren", out var children)) ValidateUniqueNames(children, $"{path}/allowedChildren");
        if (schema.TryGetPropertyValue("metadata", out var metadata) && !VersionedEnvelope.Metadata(metadata))
            throw Invalid($"{path}/metadata is invalid.");
        // Checkable can accompany direct fields or one inline object of fields,
        // as in the pinned Basic TextField. Reject other root combinators.
        var fields = schema;
        if (schema.TryGetPropertyValue("allOf", out var bases))
        {
            if (bases is not JsonArray { Count: > 0 } traits)
                throw Invalid($"{path}/allOf must be a nonempty array.");
            bool checkable = false;
            foreach (var item in traits)
            {
                if (item is JsonObject { Count: 1 } trait && trait["$ref"] is JsonValue reference &&
                    reference.TryGetValue<string>(out var target) && target == CommonPrefix + "Checkable")
                    checkable = true;
                else if (fields == schema && !schema.ContainsKey("properties") && !schema.ContainsKey("required") &&
                    item is JsonObject part && part.All(pair => pair.Key is "type" or "properties" or "required") &&
                    part["type"] is JsonValue kind && kind.TryGetValue<string>(out var tag) && tag == "object")
                    fields = part;
                else throw Invalid($"{path}/allOf is not an allowed common trait.");
            }
            if (!checkable) throw Invalid($"{path}/allOf is not an allowed common trait.");
        }
        if (fields["properties"] is not JsonObject props ||
            props["component"] is not JsonObject { Count: 1 } discriminator ||
            discriminator["const"] is not JsonValue constant ||
            !constant.TryGetValue<string>(out var label) || label != name)
            throw Invalid($"{path}/component must declare const matching the catalog entry name.");
        ValidateUniqueNames(fields["required"], $"{path}/required");
        if (!fields["required"]!.AsArray().Any(key => (string?)key == "component"))
            throw Invalid($"{path}/required must contain component.");
        foreach (var (property, value) in props)
        {
            if (property is "id" or EnvelopeKeys.CatalogId or EnvelopeKeys.Metadata or EnvelopeKeys.Accessibility)
                throw Invalid($"{path} must not constrain envelope property '{property}'.");
            ValidateSchema(document, value, $"{path}/properties/{Label(property)}");
        }
        foreach (var (key, value) in schema)
            if (key is "description" or "title" or "deprecated" or "x-deprecated-reason")
                ValidateAnnotation(key, value, path);
    }

    private static void ValidateAnnotation(string key, JsonNode? value, string path)
    {
        if (key == "deprecated" ? value?.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False)
            : value?.GetValueKind() != JsonValueKind.String)
            throw Invalid($"{path}/{key} has an invalid annotation.");
    }

    private static void ValidateFunction(Document document, string name, JsonObject definition, string path)
    {
        foreach (var key in definition.Select(pair => pair.Key))
            if (!FunctionRootKeys.Contains(key)) throw Invalid($"{path} uses unsupported key '{Label(key)}'.");
        if (definition["type"] is not JsonValue type || !type.TryGetValue<string>(out var text) || text != "object")
            throw Invalid($"{path}/type must be \"object\".");
        if (definition["properties"] is not JsonObject props) throw Invalid($"{path}/properties is required.");
        foreach (var (property, _) in props)
            if (property is not (EnvelopeKeys.Call or "args")) throw Invalid($"{path}/properties may only describe @call and args.");
        foreach (var (key, value) in definition)
            if (key is "description" or "deprecated" or "x-deprecated-reason")
                ValidateAnnotation(key, value, path);
        if (props[EnvelopeKeys.Call] is not JsonObject { Count: 1 } call || call["const"] is not JsonValue constant
            || !constant.TryGetValue<string>(out var label) || label != name)
            throw Invalid($"{path}/properties/@call must declare const matching the catalog entry name.");
        if (props.TryGetPropertyValue("args", out var args)) ValidateSchema(document, args, $"{path}/properties/args");
        if (definition["required"] is not JsonArray required) throw Invalid($"{path}/required is required.");
        ValidateUniqueNames(required, $"{path}/required");
        if (!required.Any(entry => entry is JsonValue requiredAtom && requiredAtom.TryGetValue<string>(out var candidate) && candidate == EnvelopeKeys.Call))
            throw Invalid($"{path}/required must contain \"@call\".");
        if (definition["returnType"] is not JsonValue returnType || !returnType.TryGetValue<string>(out var declared)
            || !ReturnTypes.Contains(declared))
            throw Invalid($"{path}/returnType is required and must be a supported return type.");
        if (definition.TryGetPropertyValue("allowedCallers", out var callers) && (callers is not JsonValue atom
            || !atom.TryGetValue<string>(out var caller) || CallerPolicy.TryParse(caller) == null))
            throw Invalid($"{path}/allowedCallers is invalid.");
        if (definition.TryGetPropertyValue("requiresUserActivation", out var activation)
            && activation?.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
            throw Invalid($"{path}/requiresUserActivation must be a boolean.");
    }

    private static void ValidateNames(JsonNode? names, string path)
    {
        if (names is not JsonArray array || array.Any(entry => entry is not JsonValue value || !value.TryGetValue<string>(out _)))
            throw Invalid($"{path} must be an array of strings.");
    }

    private static void ValidateUniqueNames(JsonNode? names, string path)
    {
        ValidateNames(names, path);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in (JsonArray)names!)
            if (!seen.Add(entry!.GetValue<string>())) throw Invalid($"{path} must not repeat a name.");
    }

    /// <summary>A reusable leaf definition must not define a component schema.</summary>
    private static void RejectComponentShape(JsonNode? node, string path)
    {
        if (node is JsonArray array) foreach (var item in array) RejectComponentShape(item, path);
        if (node is not JsonObject obj) return;
        if (obj["properties"]?["component"] is JsonObject component && component.ContainsKey("const"))
            throw Invalid($"{path} must not define a component schema.");
        if (obj["allOf"] is JsonArray bases)
            foreach (var item in bases) RejectComponentShape(item, path);
    }

    private static void ValidateSchema(Document document, JsonNode? schema, string path)
    {
        if (schema is not JsonObject obj) throw Invalid($"{path} must be a schema object.");
        if (obj.ContainsKey("$ref") && obj.Any(p => p.Key is not ("$ref" or "description" or "title" or "default" or "deprecated" or "x-deprecated-reason" or UrlCatalog.Keyword)))
            throw Invalid($"{path} uses unsupported assertions alongside $ref.");
        foreach (var (key, value) in obj)
        {
            if (!SchemaKeywords.Contains(key)) throw Invalid($"{path} uses unsupported keyword '{Label(key)}'.");
            switch (key)
            {
                case "type":
                    static bool ValidType(JsonNode? node) => node is JsonValue atom &&
                        atom.TryGetValue<string>(out var name) && SchemaTypes.Contains(name);
                    if (value is JsonArray types)
                    {
                        ValidateUniqueNames(types, $"{path}/type");
                        if (types.Count == 0 || !types.All(ValidType)) throw Invalid($"{path}/type has invalid alternatives.");
                    }
                    else if (!ValidType(value))
                        throw Invalid($"{path}/type must be a supported JSON Schema type name.");
                    break;
                case "properties":
                    if (value is not JsonObject props) throw Invalid($"{path}/properties must be an object.");
                    foreach (var (property, child) in props) ValidateSchema(document, child, $"{path}/properties/{Label(property)}");
                    break;
                case "minItems": case "maxItems": case "minLength": case "maxLength":
                case "minProperties": case "maxProperties":
                    if (!CatalogSchema.IsInteger(value) || value!.Deserialize<double>() is < 0 or > int.MaxValue)
                        throw Invalid($"{path}/{key} must be a nonnegative integer.");
                    break;
                case "format":
                    if (value is not JsonValue format || !format.TryGetValue<string>(out var tag) ||
                        tag is not ("date" or "time" or "date-time" or "uri"))
                        throw Invalid($"{path}/format is unsupported.");
                    break;
                case "if": case "then":
                    if (!obj.ContainsKey("if") || !obj.ContainsKey("then")) throw Invalid($"{path} requires both if and then.");
                    ValidateSchema(document, value, $"{path}/{key}");
                    break;
                case "items":
                    ValidateSchema(document, value, $"{path}/items");
                    break;
                case "allOf": case "anyOf": case "oneOf":
                    if (value is not JsonArray { Count: > 0 } parts) throw Invalid($"{path}/{key} must be an array.");
                    for (int i = 0; i < parts.Count; i++) ValidateSchema(document, parts[i], $"{path}/{key}/{i}");
                    break;
                case "required":
                    ValidateUniqueNames(value, $"{path}/required");
                    break;
                case "additionalProperties":
                    if (value is JsonObject) ValidateSchema(document, value, $"{path}/additionalProperties");
                    else if (value?.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
                        throw Invalid($"{path}/additionalProperties must be a boolean.");
                    break;
                case "unevaluatedProperties":
                    if (value?.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
                        throw Invalid($"{path}/unevaluatedProperties must be a boolean.");
                    break;
                case "$ref":
                    ValidateReference(document, value, $"{path}/$ref");
                    break;
                case "enum":
                    if (value is not JsonArray) throw Invalid($"{path}/enum must be an array.");
                    break;
                case "pattern":
                    if (value is not JsonValue pattern || !pattern.TryGetValue<string>(out var expression)) throw Invalid($"{path}/pattern must be a string.");
                    if (!Identifier.IsXidPattern(expression))
                    {
                        try { _ = new Regex(expression, RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(100)); }
                        catch (Exception error) when (error is ArgumentException or NotSupportedException)
                        {
                            throw Invalid($"{path}/pattern is invalid or unsupported.");
                        }
                    }
                    break;
                case "multipleOf":
                    if (value?.GetValueKind() != JsonValueKind.Number || !double.IsFinite(value.Deserialize<double>()) ||
                        value.Deserialize<double>() <= 0) throw Invalid($"{path}/{key} must be a positive number.");
                    break;
                case "minimum": case "maximum": case "exclusiveMinimum": case "exclusiveMaximum":
                    if (value?.GetValueKind() != JsonValueKind.Number || !double.IsFinite(value.Deserialize<double>())) throw Invalid($"{path}/{key} must be a number.");
                    break;
                case "description": case "title": case "x-deprecated-reason": case "deprecated":
                    ValidateAnnotation(key, value, path);
                    break;
                case UrlCatalog.Keyword:
                    // CatalogSchema.Read validates values, placement and declared types.
                    break;
                default: // const and default are data or annotations, never descended into.
                    break;
            }
        }
    }

    private static void ValidateReference(Document document, JsonNode? value, string path)
    {
        if (value is not JsonValue atom || !atom.TryGetValue<string>(out var reference)) throw Invalid($"{path} must be a string.");
        if (reference.StartsWith("#/$defs/", StringComparison.Ordinal))
        {
            var name = reference[8..];
            if (name is "anyComponent" or "anyFunction" || document.Defs?[name] is null)
                throw Invalid($"{path} must target an existing local leaf definition.");
            ValidateLeaf(document, name);
            return;
        }
        if (reference.StartsWith(CommonPrefix, StringComparison.Ordinal) && CommonTargets.Contains(reference[CommonPrefix.Length..])) return;
        throw Invalid($"{path} must target a local leaf definition or an allowed common_types.json type.");
    }
}