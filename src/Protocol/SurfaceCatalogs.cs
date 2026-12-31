// Surface-scoped lookup. Capture supported IDs once; normalize a candidate before native resolution.
using System.Text.Json;
using System.Text.Json.Nodes;
using A2UI.WinUI.Expressions;

namespace A2UI.WinUI.Protocol;

/// <summary>Controls closed-document checks without changing the streaming default.</summary>
internal sealed record ValidationPolicy(bool Strict = false, bool AllowOrphans = true, bool AllowDangling = true,
    bool IgnoreLegacyTheme = false, bool CheckGraph = true);

/// <summary>A local validation result. Only bounded structural details may reach the disclosure policy.</summary>
internal sealed class SurfaceFault(FaultCode code, string message, string? path = null) : Exception(message)
{
    internal FaultCode Kind { get; } = code;
    internal string Code => Kind.Wire();
    internal JsonArray? Details { get; init; }
    internal static SurfaceFault Field(string message, string field, string code, string? surface = null, string? path = null)
    {
        var detail = new JsonObject { ["path"] = field, ["code"] = code };
        if (surface != null) detail.Add("surfaceId", surface);
        return new(FaultCode.ValidationFailed, message, path) { Details = new JsonArray(detail) };
    }
    internal string? Path { get; } = path;
    internal JsonObject RendererError(string id)
    {
        var error = new JsonObject { ["code"] = Code, ["surfaceId"] = id, ["message"] = Message };
        if (Path != null) error["path"] = Path;
        return new JsonObject { ["version"] = ProtocolVersions.V1, ["error"] = error };
    }

    internal GraphIssue? GraphIssue { get; init; }
    internal bool RejectedReplacement { get; init; }
    internal string Category => Kind switch
    {
        FaultCode.CatalogNotFound or FaultCode.CatalogError => "CatalogError",
        FaultCode.ExpressionError => "ExpressionError",
        FaultCode.RecursionLimitExceeded when !RejectedReplacement => "RecursionError",
        FaultCode.IntegrityError or FaultCode.RecursionLimitExceeded => "IntegrityError",
        FaultCode.DataError => "DataError",
        _ => FaultCode.ValidationError.Wire(),
    };
}

/// <summary>Local schemas do not grant permission to mount a control or call a function.</summary>
internal sealed class SurfaceCatalogs(string surfaceId, string? defaultId, IReadOnlyDictionary<string, CatalogSchema?> schemas,
    Func<string, string, bool>? hasRoute = null, bool allowUnknown = false)
{
    private readonly Dictionary<string, string> _versions = schemas.ToDictionary(p => p.Key, p => p.Value?.Version ?? ProtocolVersions.V1, StringComparer.Ordinal);

    internal static string SafeId(string id) => Identifier.Diagnostic(id);
    // Project only a bounded identifier, never a full URL, query or authority.
    private static string CatalogLabel(string id)
    {
        if (!id.StartsWith("https://", StringComparison.Ordinal) || id.Length > 512 ||
            !id.EndsWith(".json", StringComparison.Ordinal) || id.IndexOfAny(['?', '#', '@']) >= 0) return SafeId(id);
        var leaf = id[(id.LastIndexOf('/') + 1)..^5];
        if (leaf == "catalog" && id.Contains("/specification/v0_9/", StringComparison.Ordinal)) return "v0_9";
        return SafeId(leaf);
    }

    private string Resolve(string? requested)
    {
        try { return CatalogSchema.Select(surfaceId, defaultId, requested, _versions); }
        catch (FormatException)
        {
            var id = requested ?? defaultId;
            throw new SurfaceFault(FaultCode.CatalogNotFound, id == null ? "Surface has no default catalogId." : "Catalog not found: " + CatalogLabel(id));
        }
    }

    internal void ValidateDefault()
    {
        if (defaultId != null) Resolve(defaultId);
    }

    internal JsonObject Normalize(JsonObject definition, int index, bool strict, bool diagnoseUnknown = false)
    {
        var path = JsonPointer.Components.Append(index);
        var type = definition["component"]!.GetValue<string>();
        var declared = defaultId == null ? null : schemas.GetValueOrDefault(defaultId);
        var chosen = definition[EnvelopeKeys.CatalogId]?.GetValue<string>();
        // The pre-prefix form is only a selector when it is not a custom field.
        if (chosen == null && definition.ContainsKey("catalogId") && declared?.Declares(type, "catalogId") != true)
            chosen = String(definition, "catalogId", path);
        var id = Resolve(chosen);
        var schema = schemas[id];
        var normalized = definition.DeepClone().AsObject();
        foreach (var (key, annotation) in EnvelopeKeys.ComponentAnnotations)
        {
            if (!definition.ContainsKey(key)) continue;
            if (key == "catalogId" && definition[EnvelopeKeys.CatalogId] == null && chosen != null || schema?.Declares(type, key) != true)
            {
                if (strict && normalized.ContainsKey(annotation))
                    throw new SurfaceFault(FaultCode.ValidationFailed, "Conflicting component fields", path.Append(key).Value);
                normalized.Remove(key);
                if (!normalized.ContainsKey(annotation)) normalized.Add(annotation, definition[key]?.DeepClone());
            }
        }
        if (normalized.ContainsKey(EnvelopeKeys.Metadata) && !VersionedEnvelope.Metadata(normalized[EnvelopeKeys.Metadata]))
            throw new SurfaceFault(FaultCode.ValidationFailed, "Invalid metadata", path.Append(EnvelopeKeys.Metadata).Value);
        if (normalized.ContainsKey(EnvelopeKeys.Accessibility) && !VersionedEnvelope.Accessibility(normalized[EnvelopeKeys.Accessibility]))
            throw new SurfaceFault(FaultCode.ValidationFailed, "Invalid accessibility", path.Append(EnvelopeKeys.Accessibility).Value);
        if (normalized.ContainsKey(EnvelopeKeys.Checks) && normalized[EnvelopeKeys.Checks] is not JsonArray)
            throw new SurfaceFault(FaultCode.ValidationFailed, "Invalid checks", path.Append(EnvelopeKeys.Checks).Value);
        if (schema == null) return normalized; // Factory-only catalogs validate their own property grammar.
        if (schema.Components[type] is not { } component)
        {
            if (allowUnknown && !strict) return normalized;
            if (diagnoseUnknown && !strict && id == PureFunctions.Basic)
                throw new SurfaceFault(FaultCode.UnknownComponentType, "Unrecognized component type.");
            throw SurfaceFault.Field($"Unrecognized component '{SafeId(type)}'", "/component", "invalid_value", surfaceId, path.Append("component").Value);
        }
        // Host plans can leave edges pending only for IDs a future definition can supply.
        var common = new BasicSchema(defaultId, (catalog, name) => Known(catalog, name, strict),
            validateChildIds: schema.HostOwned);
        foreach (var (key, value) in normalized)
            if (key != EnvelopeKeys.Metadata) Calls(value, path.Append(SafeId(key)), strict, common);
        {
            var authored = normalized.DeepClone().AsObject();
            var fields = CatalogSchema.Fields(component).Select(p => p.Key).ToHashSet();
            if (schema.Version == ProtocolVersions.V1 && normalized.ContainsKey(EnvelopeKeys.Checks) &&
                (component["allOf"] is not JsonArray traits ||
                 !traits.Any(t => (string?)t?["$ref"] == "common_types.json#/$defs/Checkable")))
                throw new SurfaceFault(FaultCode.ValidationFailed, "Component does not support checks.", path.Append(EnvelopeKeys.Checks).Value);
            foreach (var key in new[] { "id", EnvelopeKeys.CatalogId, EnvelopeKeys.Metadata, EnvelopeKeys.Accessibility, EnvelopeKeys.Checks })
                // Normalized checks are schema data, not an unknown component property.
                // Keep them in the authored copy so Checkable validates the actual rules.
                if (!fields.Contains(key) && key != EnvelopeKeys.Checks) authored.Remove(key);
            if (!fields.Contains("component") && !(component["required"] as JsonArray ?? []).Any(key => key?.ToString() == "component"))
                authored.Remove("component");
            if ((schema.FixedProperties?.Invoke(type) ?? !schema.HostOwned) && fields.Contains("component") &&
                component["additionalProperties"] == null &&
                component["unevaluatedProperties"] == null)
            {
                static bool Missing(JsonNode part, JsonObject instance) =>
                    part["required"] is JsonArray keys && keys.Any(k => !instance.ContainsKey((string)k!)) ||
                    part["allOf"] is JsonArray all && all.Any(p => Missing(p!, instance));
                foreach (var key in authored.Select(p => p.Key))
                {
                    if (fields.Contains(key) || key == EnvelopeKeys.Checks) continue;
                    if (strict && Missing(component, authored))
                        throw new SurfaceFault(FaultCode.ValidationFailed, $"Invalid {SafeId(type)} component", path.Value);
                    throw new SurfaceFault(FaultCode.ValidationFailed, "Invalid " + SafeId(type) + " property " + SafeId(key), path.Append(SafeId(key)).Value);
                }
            }
            if (!schema.MatchComponent(component, authored, common, normalized))
            {
                if (strict)
                {
                    foreach (var (name, field) in CatalogSchema.Fields(component))
                    {
                        var key = SafeId(name);
                        if (!authored.ContainsKey(name))
                        {
                            if (component["required"] is JsonArray required && required.Any(k => (string?)k == name))
                                throw SurfaceFault.Field($"Missing {key}", JsonPointer.Root.Append(key).Value, "missing_field", surfaceId, path.Append(key).Value);
                        }
                        else if (!schema.Matches(field!, authored[name], common))
                            throw SurfaceFault.Field($"Invalid {key}", JsonPointer.Root.Append(key).Value, "invalid_value", surfaceId, path.Append(key).Value);
                    }
                }
                foreach (var (name, field) in CatalogSchema.Fields(component))
                    if (authored.ContainsKey(name) && !schema.Matches(field!, authored[name], common))
                        throw new SurfaceFault(FaultCode.ValidationFailed, "Invalid " + SafeId(name), path.Append(SafeId(name)).Value);
                throw new SurfaceFault(FaultCode.ValidationFailed, $"Invalid component '{SafeId(type)}'", path.Value);
            }
        }
        return normalized;
    }

    private static string String(JsonObject value, string key, JsonPointer path) =>
        value[key]?.GetValueKind() == JsonValueKind.String ? value[key]!.GetValue<string>() :
            throw new SurfaceFault(FaultCode.ValidationFailed, $"{key} must be a string", path.Append(key).Value);

    private bool Known(string catalog, string name, bool strict) => schemas.TryGetValue(catalog, out var entry) &&
        (entry?.Functions[name] != null || !strict && hasRoute?.Invoke(catalog, name) == true);

    private void Calls(JsonNode? node, JsonPointer path, bool strict, BasicSchema common)
    {
        if (node is JsonArray list)
            for (int i = 0; i < list.Count; i++) Calls(list[i], path.Append(i), strict, common);
        if (node is not JsonObject obj) return;
        if (!obj.ContainsKey(EnvelopeKeys.Call))
        {
            if (strict && obj.Count == 1 && obj[EnvelopeKeys.Path] is JsonValue atom && atom.TryGetValue<string>(out var pointer)
                && !JsonPointer.IsValid(pointer.StartsWith('/') ? pointer : "/" + pointer))
                throw new SurfaceFault(FaultCode.ValidationFailed, "Invalid path syntax", path.Value);
            foreach (var (key, value) in obj) Calls(value, path.Append(SafeId(key)), strict, common);
            return;
        }
        var name = String(obj, EnvelopeKeys.Call, path);
        if (EnvelopeKeys.Reserved(name) && name != EnvelopeKeys.Index) throw new SurfaceFault(FaultCode.ValidationFailed, "Unknown system function @" + SafeId(name[1..]), path.Value);
        if (name != EnvelopeKeys.Index && !Identifier.Valid(name)) throw new SurfaceFault(FaultCode.ValidationFailed, "Expected valid UAX #31 identifier", path.Value);
        var selected = obj.ContainsKey("catalogId") ? String(obj, "catalogId", path) : null;
        var id = name == EnvelopeKeys.Index ? null : Resolve(selected);
        var definition = id == null ? null : schemas[id]?.Functions[name];
        if (CallerPolicy.Parse((string?)definition?["allowedCallers"]) == Callers.AgentOnly)
            throw new SurfaceFault(FaultCode.ValidationFailed, $"Function '{SafeId(name)}' is agentOnly", path.Value);
        if (id != null && !Known(id, name, strict))
            throw new SurfaceFault(FaultCode.ValidationFailed, $"Unrecognized function '{SafeId(name)}'", path.Value);
        Calls(obj["args"], path.Append("args"), strict, common);
        if (id != null && definition != null && schemas[id] is { HostOwned: true } host)
        {
            if (!host.MatchHostCall(definition!, obj, common, strict))
                throw new SurfaceFault(FaultCode.ValidationFailed, "Invalid function call.", path.Value);
            return;
        }
        if (definition?["properties"]?["args"] is { } spec)
        {
            var args = obj["args"] ?? new JsonObject();
            if (id == PureFunctions.Basic && strict && args is JsonObject basicArgs)
                foreach (var (key, value) in basicArgs)
                    if (spec["properties"]?[key] is { } field && !common.ValidateProperty(field, value))
                        throw new SurfaceFault(FaultCode.ValidationFailed, "Invalid " + SafeId(key), path.Append("args").Append(SafeId(key)).Value);
            if (id != PureFunctions.Basic && !schemas[id!]!.Matches(spec, args, common))
            {
                var key = (args as JsonObject)?.FirstOrDefault(p => spec["properties"]?[p.Key] is not { } field ||
                    !schemas[id!]!.Matches(field, p.Value, common)).Key;
                var arg = SafeId(key ?? "args");
                throw new SurfaceFault(FaultCode.ValidationFailed, "Invalid " + arg, path.Append("args").Append(arg).Value);
            }
        }
    }
}
