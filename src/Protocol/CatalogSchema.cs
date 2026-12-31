// Local catalog declarations. Load once with CatalogSchema.Read; take a snapshot before mounting.
// Catalog IDs are opaque. References never trigger filesystem or network requests.
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace A2UI.WinUI.Protocol;

/// <summary>Validated authored catalog, separate from executable factories and host permissions.</summary>
internal sealed class CatalogSchema
{
    private readonly JsonObject _source;
    private readonly CatalogAssertions _assertions = new();
    internal bool HostOwned { get; private init; }
    internal string Id { get; }
    internal string Version { get; }
    internal JsonObject Components { get; }
    internal JsonObject Functions { get; }
    internal JsonObject Export() => _source.DeepClone().AsObject();
    internal JsonObject Source => _source;
    internal JsonObject? Component(string type) => Components[type] as JsonObject;

    private CatalogSchema(JsonObject source, string id, string version)
    {
        _source = source;
        Id = id;
        Version = version;
        Components = Entries("components", "anyComponent");
        Functions = Entries("functions", "anyFunction");
    }

    internal static CatalogSchema Read(JsonObject input, string? id = null, string defaultVersion = ProtocolVersions.V1, bool hostOwned = false)
    {
        var source = input.DeepClone().AsObject();
        id ??= source["catalogId"]?.GetValue<string>();
        if (string.IsNullOrEmpty(id)) throw new FormatException("catalog_id must be provided or exist in catalog schema");
        var version = source["protocolVersion"]?.GetValue<string>() ?? defaultVersion;
        if (version != ProtocolVersions.V08 || source.ContainsKey("catalogId")) source["catalogId"] = id;
        if (version != ProtocolVersions.V08 || source.ContainsKey("protocolVersion")) source["protocolVersion"] = version;
        if (version == ProtocolVersions.V1)
        {
            UrlCatalog.Validate(source, version);
            ValidateMetadata(source);
            // HostCatalogDocument already validated references in schema positions.
            // A "$ref" inside a default or constant is literal application data.
            if (!hostOwned) CheckReferences(source);
        }
        return new(source, id, version) { HostOwned = hostOwned };
    }

    private static void ValidateMetadata(JsonObject source)
    {
        if (source.ContainsKey("metadata") && !VersionedEnvelope.Metadata(source["metadata"]))
            throw new FormatException("Invalid metadata extensions.");
    }

    private static void CheckReferences(JsonNode? node)
    {
        if (node is JsonArray array) foreach (var item in array) CheckReferences(item);
        if (node is not JsonObject obj) return;
        if (obj["$ref"] is JsonValue reference && (!reference.TryGetValue<string>(out var path) ||
            !(path.StartsWith("#/", StringComparison.Ordinal) || path.StartsWith("common_types.json#/$defs/", StringComparison.Ordinal))))
            throw new FormatException("Unsupported external $ref");
        foreach (var field in obj) CheckReferences(field.Value);
    }

    private JsonObject Entries(string key, string union)
    {
        var entries = _source[key]?.AsObject() ?? new();
        if (Version != ProtocolVersions.V1) return entries;
        foreach (var (name, value) in entries)
        {
            if (!Identifier.Valid(name)) throw new FormatException($"Invalid UAX #31 {key[..^1]} identifier");
            var definition = value?.AsObject() ?? throw new FormatException("Invalid declaration");
            ValidateMetadata(definition);
            if (key == "functions")
            {
                var callers = CallerPolicy.Parse((string?)definition["allowedCallers"]);
                if (definition["requiresUserActivation"]?.GetValue<bool>() == true && callers != Expressions.Callers.RendererOnly)
                    throw new FormatException("requiresUserActivation requires rendererOnly");
            }
            ValidateNames(definition, key);
        }
        if (_source["$defs"]?[union] is not JsonObject selector) return entries;
        if (selector["not"] is JsonObject { Count: 0 }) return new();
        if (selector["oneOf"] is not JsonArray choices) return entries;
        var selected = new JsonObject();
        var prefix = "#/" + key + "/";
        foreach (var item in choices)
        {
            var path = item?["$ref"]?.GetValue<string>();
            if (path == null || !path.StartsWith(prefix, StringComparison.Ordinal) || entries[path[prefix.Length..]] is not { } entry)
                throw new FormatException("Invalid catalog union");
            selected.Add(path[prefix.Length..], entry.DeepClone());
        }
        return selected;
    }

    private static void ValidateNames(JsonObject schema, string kind)
    {
        if (schema["properties"] is JsonObject props)
            foreach (var (name, child) in props)
            {
                var mixin = kind == "components" && name is EnvelopeKeys.Metadata or EnvelopeKeys.CatalogId or EnvelopeKeys.Accessibility or EnvelopeKeys.Checks;
                if (!mixin && !(kind == "functions" && name == EnvelopeKeys.Call) && !Identifier.Valid(name))
                    throw new FormatException("Invalid UAX #31 property identifier");
                if (kind == "functions" && name == "args" && child is JsonObject args) ValidateNames(args, "arguments");
            }
        foreach (var keyword in Combiners)
            if (schema[keyword] is JsonArray parts) foreach (var part in parts.OfType<JsonObject>()) ValidateNames(part, kind);
    }

    internal static JsonObject Capabilities(IEnumerable<CatalogSchema> catalogs, string version, bool inline)
    {
        var ids = new JsonArray();
        var docs = new JsonArray();
        foreach (var catalog in catalogs.Where(c => c.Version == version))
        {
            ids.Add(catalog.Id);
            if (inline) docs.Add(catalog.Export());
        }
        var payload = new JsonObject { ["supportedCatalogIds"] = ids };
        if (inline) payload.Add("inlineCatalogs", docs);
        return new JsonObject { [version] = payload };
    }

    internal static string Select(string surface, string? defaultId, string? requested,
        IReadOnlyDictionary<string, string> supported)
    {
        var id = requested ?? defaultId ?? throw new FormatException($"Surface '{surface}' has no default catalogId.");
        if (!supported.TryGetValue(id, out var version))
            throw new FormatException($"Catalog '{id}' is not supported by surface '{surface}'.");
        if (version != ProtocolVersions.V1)
            throw new FormatException($"Protocol version mismatch: cannot mix catalog '{id}' ({version}) with surface version 1.0.");
        return id;
    }

    internal CatalogSchema Derive(JsonObject options)
    {
        var output = new JsonObject { ["catalogId"] = options["catalogId"]?.DeepClone(), ["protocolVersion"] = Version };
        foreach (var key in new[] { "components", "functions" })
        {
            var source = key == "components" ? Components : Functions;
            if (options[key] is not JsonArray selection) { output[key] = source.DeepClone(); continue; }
            var entries = new JsonObject();
            foreach (var item in selection)
            {
                if (item is JsonObject additions)
                    foreach (var pair in additions) entries[pair.Key] = pair.Value?.DeepClone();
                else
                {
                    var name = item!.GetValue<string>();
                    entries[name] = source[name]?.DeepClone() ?? throw new FormatException($"Unknown {key} entry: {name}");
                }
            }
            output[key] = entries;
        }
        if (_source["$defs"]?.DeepClone() is JsonObject defs)
        {
            defs.Remove("anyComponent"); defs.Remove("anyFunction");
            if (defs.Count != 0) output["$defs"] = defs;
        }
        if (options.ContainsKey("instructions")) output["instructions"] = options["instructions"]?.DeepClone();
        return Read(output);
    }

    private static readonly string[] Combiners = ["allOf", "anyOf", "oneOf"];
    internal static IEnumerable<KeyValuePair<string, JsonNode?>> Fields(JsonNode schema)
    {
        if (schema["properties"] is JsonObject props) foreach (var field in props) yield return field;
        foreach (var keyword in Combiners)
            if (schema[keyword] is JsonArray parts)
                foreach (var part in parts) foreach (var field in Fields(part!)) yield return field;
    }

    // A bare common name is application data when the authored component declares it.
    internal bool Declares(string type, string key)
    {
        if (Components[type] is not { } schema) return false;
        var fields = Fields(schema).ToLookup(p => p.Key, p => p.Value);
        if (!fields.Contains(key)) return false;
        if (!fields.Contains("id")) return true;
        return key switch
        {
            "catalogId" => !fields[key].Any(p => p?["type"]?.GetValue<string>() == "string"),
            "metadata" => !fields[key].Any(p => p?["properties"]?["extensions"] != null),
            _ => true,
        };
    }

    // Native adapters consume a fixed property set. Imported JSON alone stays open
    // unless its schema explicitly closes it. Processor-only schemas use closed validation.
    internal Func<string, bool>? FixedProperties { get; set; }

    // Graph and mount share successful annotations by definition identity. Failed alternatives
    // contribute neither edges nor subscriptions. Retired definitions can be collected.
    internal sealed record FieldsForMount(string[] Children, (string Name, bool Boolean)[] Properties);
    private readonly ConditionalWeakTable<JsonObject, FieldsForMount> _fields = new();

    internal IReadOnlySet<string> ChildFields(JsonObject normalized) => OrderedChildren(normalized).ToHashSet(StringComparer.Ordinal);

    internal IReadOnlyList<string> OrderedChildren(JsonObject normalized) => ForMount(normalized).Children;

    internal FieldsForMount ForMount(JsonObject normalized) =>
        _fields.TryGetValue(normalized, out var fields) ? fields :
            throw new SurfaceFault(FaultCode.ValidationFailed, "Expected a validated host definition.");

    internal bool MatchHostCall(JsonNode declaration, JsonObject call, BasicSchema common, bool strict = true) =>
        common.Function(call) && (!call.ContainsKey("args") || declaration["properties"]?["args"] != null) &&
        // Only the destination itself can defer URI checking to the navigation policy.
        Matches(declaration, call, common, deferredUri: !strict && (string?)call[EnvelopeKeys.Call] == "openUrl"
            && call["args"] is JsonObject args ? args["url"] : null);

    internal bool MatchComponent(JsonNode schema, JsonObject authored, BasicSchema common, JsonObject normalized)
    {
        // Both mounted catalogs and closed-document validation use the same successful
        // schema annotations. The root `/id` is envelope identity, not a child slot.
        var slots = new List<string>();
        var properties = new List<(string Name, bool Boolean)>();
        if (!Matches(schema, authored, common, slots, properties)) return false;
        _fields.Add(normalized, new(slots.Distinct(StringComparer.Ordinal).ToArray(), properties.Distinct().ToArray()));
        return true;
    }

    internal const int MatchLimit = 8192;

    internal bool Matches(JsonNode schema, JsonNode? value, BasicSchema common, List<string>? slots = null,
        List<(string Name, bool Boolean)>? properties = null,
        List<(JsonObject Target, JsonObject Fields)>? defaults = null,
        JsonNode? deferredUri = null)
    {
        // Selected unions own detached copies. Only retain compiled assertions for catalog snapshots.
        var root = schema.Root;
        var assertions = root == _source || root == Components || root == Functions ? _assertions : new CatalogAssertions();
        int budget = MatchLimit;
        bool Match(JsonNode part, JsonNode? data, int depth, string pointer, HashSet<string>? parentFields = null)
        {
            if (--budget < 0 || depth > 64) throw new FormatException("Global recursion limit exceeded");
            if (part["$ref"] is JsonValue reference)
            {
                var path = reference.GetValue<string>();
                if (path.StartsWith("#/$defs/", StringComparison.Ordinal) && _source["$defs"]?[path[8..]] is { } leaf)
                    return Match(leaf, data, depth + 1, pointer, parentFields);
                var name = path.Split('/')[^1];
                if (!common.Common(name, data)) return false;
                if (parentFields != null && data is JsonObject record)
                {
                    if (name == "Checkable") parentFields.Add(EnvelopeKeys.Checks);
                    else if (name == "ComponentCommon") parentFields.UnionWith(["id", EnvelopeKeys.CatalogId, EnvelopeKeys.Metadata, EnvelopeKeys.Accessibility]);
                    else parentFields.UnionWith(record.Select(pair => pair.Key));
                }
                if ((name is "Child" or "ChildList" or "ComponentId") && pointer != "/id") slots?.Add(pointer);
                if (properties != null && pointer.Length > 1 && !pointer.AsSpan(1).Contains('/') &&
                    name is "DynamicString" or "DynamicNumber" or "DynamicBoolean" or "DynamicStringList" or "DynamicValue" or "DataBinding" or "FunctionCall")
                    properties.Add((JsonPointer.Unescape(pointer[1..]), name == "DynamicBoolean"));
                return true;
            }
            // Scope property annotations to this object and publish them to the
            // enclosing combinator only after every assertion here has passed.
            bool closed = part["unevaluatedProperties"]?.GetValueKind() == JsonValueKind.False;
            var evaluated = data is JsonObject && (closed || parentFields != null)
                ? new HashSet<string>(StringComparer.Ordinal) : null;
            if (part["if"] is { } predicate && part["then"] is { } consequence)
            {
                int slotStart = slots?.Count ?? 0, propertyStart = properties?.Count ?? 0;
                int defaultStart = defaults?.Count ?? 0;
                bool applies = Match(predicate, data, depth + 1, pointer);
                defaults?.RemoveRange(defaultStart, defaults.Count - defaultStart);
                slots?.RemoveRange(slotStart, slots.Count - slotStart);
                properties?.RemoveRange(propertyStart, properties.Count - propertyStart);
                if (applies && !Match(consequence, data, depth + 1, pointer, evaluated)) return false;
            }
            if (part["allOf"] is JsonArray all && !all.All(p => Match(p!, data, depth + 1, pointer, evaluated))) return false;
            // A branch can match a child before failing a later discriminator.
            // Discard those annotations, but keep every successful anyOf branch.
            bool Variant(JsonNode? option)
            {
                int start = slots?.Count ?? 0;
                int propertyStart = properties?.Count ?? 0;
                int defaultStart = defaults?.Count ?? 0;
                if (Match(option!, data, depth + 1, pointer, evaluated)) return true;
                defaults?.RemoveRange(defaultStart, defaults.Count - defaultStart);
                slots?.RemoveRange(start, slots.Count - start);
                properties?.RemoveRange(propertyStart, properties.Count - propertyStart);
                return false;
            }
            if (part["anyOf"] is JsonArray any && (slots == null && defaults == null && evaluated == null ? !any.Any(Variant) : any.Count(Variant) == 0)) return false;
            if (part["oneOf"] is JsonArray one && one.Count(Variant) != 1) return false;
            if (!assertions.Accepts(part, data)) return false;
            if (part["pattern"] is JsonValue pattern && data?.GetValueKind() == JsonValueKind.String)
            {
                var expression = pattern.GetValue<string>();
                var text = data.GetValue<string>();
                if (Identifier.IsXidPattern(expression))
                {
                    if (!Identifier.Valid(text)) return false;
                }
                else if (!Regex.IsMatch(text, expression, RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(100))) return false;
            }
            if (part["format"] is JsonValue format && data?.GetValueKind() == JsonValueKind.String &&
                !(ReferenceEquals(data, deferredUri) && format.GetValue<string>() == "uri") &&
                !BasicSchema.ValidFormat(format.GetValue<string>(), data.GetValue<string>())) return false;
            if (data is JsonArray items && part["items"] is { } itemSchema)
                for (int i = 0; i < items.Count; i++)
                    if (!Match(itemSchema, items[i], depth + 1, slots == null ? "" : new JsonPointer(pointer).Append(i).Value))
                        return false;
            if (data is not JsonObject obj) return true;
            if (defaults != null && part["properties"] is JsonObject fields)
            {
                if (defaults.Count >= MatchLimit) throw new FormatException("Default plan limit exceeded.");
                defaults.Add((obj, fields));
            }
            // Walk present properties in schema order, never in the producer's object order.
            IEnumerable<string> keys = slots != null && part["properties"] is JsonObject declared
                ? declared.Select(field => field.Key).Where(obj.ContainsKey)
                    .Concat(obj.Select(field => field.Key).Where(key => !declared.ContainsKey(key)))
                : obj.Select(field => field.Key);
            foreach (var key in keys)
            {
                var child = obj[key];
                if (part["properties"]?[key] is { } prop)
                {
                    var field = slots == null ? "" : new JsonPointer(pointer).Append(key).Value;
                    if (!Match(prop, child, depth + 1, field)) return false;
                    evaluated?.Add(key);
                }
                else if (part["additionalProperties"] is JsonObject extra)
                {
                    var field = slots == null ? "" : new JsonPointer(pointer).Append(key).Value;
                    if (!Match(extra, child, depth + 1, field)) return false;
                    evaluated?.Add(key);
                }
                else if (part["additionalProperties"]?.GetValueKind() == JsonValueKind.False) return false;
                else if (part["additionalProperties"]?.GetValueKind() == JsonValueKind.True) evaluated?.Add(key);
                else if (closed && !evaluated!.Contains(key)) return false;
            }
            if (parentFields != null)
            {
                if (part["unevaluatedProperties"]?.GetValueKind() == JsonValueKind.True)
                    parentFields.UnionWith(obj.Select(pair => pair.Key));
                else parentFields.UnionWith(evaluated!);
            }
            return true;
        }
        int initialSlots = slots?.Count ?? 0, initialProperties = properties?.Count ?? 0;
        if (Match(schema, value, 0, "")) return true;
        slots?.RemoveRange(initialSlots, slots.Count - initialSlots);
        properties?.RemoveRange(initialProperties, properties.Count - initialProperties);
        return false;
    }

    // Check the decimal spelling before native conversion: a double can round a fraction to an integer.
    internal static bool IsInteger(JsonNode? value)
    {
        if (value?.GetValueKind() != JsonValueKind.Number || !double.IsFinite(value.Deserialize<double>())) return false;
        var text = value.ToJsonString().AsSpan();
        int e = text.IndexOfAny('e', 'E');
        var digits = e < 0 ? text : text[..e];
        if (digits.Trim("-0.").IsEmpty) return true;
        int scale = 0;
        if (e >= 0 && !int.TryParse(text[(e + 1)..], System.Globalization.NumberStyles.AllowLeadingSign,
            System.Globalization.CultureInfo.InvariantCulture, out scale)) return false;
        int point = digits.IndexOf('.');
        long places = (point < 0 ? 0 : digits.Length - point - 1) - (long)scale;
        for (int i = digits.Length - 1; places > 0 && i >= 0; i--)
        {
            if (digits[i] == '.') continue;
            if (digits[i] != '0') return false;
            places--;
        }
        return places <= 0;
    }

}
