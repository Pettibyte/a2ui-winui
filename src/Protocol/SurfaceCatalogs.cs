// Surface-scoped lookup. Capture supported IDs once; normalize a candidate before native resolution.
using System.Text.Json;
using System.Text.Json.Nodes;
using A2UI.WinUI.Expressions;

namespace A2UI.WinUI.Protocol;

/// <summary>Controls closed-document checks without changing the streaming default.</summary>
internal sealed record ValidationPolicy(bool Strict = false, bool AllowOrphans = true, bool AllowDangling = true,
    bool IgnoreLegacyTheme = false);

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
        return new JsonObject { ["version"] = "1.0", ["error"] = error };
    }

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
internal sealed class SurfaceCatalogs(string surfaceId, string? defaultId, IReadOnlyDictionary<string, CatalogSchema?> schemas)
{
    private readonly Dictionary<string, string> _versions = schemas.ToDictionary(p => p.Key, p => p.Value?.Version ?? "1.0", StringComparer.Ordinal);
    private static readonly string[] EnvelopeFields = ["catalogId", "metadata", "accessibility", "checks"];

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

    internal JsonObject Normalize(JsonObject definition, int index, bool strict)
    {
        var path = $"/components/{index}";
        var type = definition["component"]!.GetValue<string>();
        var declared = defaultId == null ? null : schemas.GetValueOrDefault(defaultId);
        var chosen = definition["@catalogId"]?.GetValue<string>();
        // The pre-prefix form is only a selector when it is not a custom field.
        if (chosen == null && definition.ContainsKey("catalogId") && declared?.Declares(type, "catalogId") != true)
            chosen = String(definition, "catalogId", path);
        var id = Resolve(chosen);
        var schema = schemas[id];
        var normalized = definition.DeepClone().AsObject();
        foreach (var key in EnvelopeFields)
        {
            if (!definition.ContainsKey(key)) continue;
            if (key == "catalogId" && definition["@catalogId"] == null && chosen != null || schema?.Declares(type, key) != true)
            {
                if (strict && normalized.ContainsKey("@" + key))
                    throw new SurfaceFault(FaultCode.ValidationFailed, "Conflicting component fields", path + "/" + key);
                normalized.Remove(key);
                if (!normalized.ContainsKey("@" + key)) normalized.Add("@" + key, definition[key]?.DeepClone());
            }
        }
        if (normalized.ContainsKey("@metadata") && !VersionedEnvelope.Metadata(normalized["@metadata"]))
            throw new SurfaceFault(FaultCode.ValidationFailed, "Invalid metadata", path + "/@metadata");
        if (normalized.ContainsKey("@accessibility") && !VersionedEnvelope.Accessibility(normalized["@accessibility"]))
            throw new SurfaceFault(FaultCode.ValidationFailed, "Invalid accessibility", path + "/@accessibility");
        if (normalized.ContainsKey("@checks") && normalized["@checks"] is not JsonArray)
            throw new SurfaceFault(FaultCode.ValidationFailed, "Invalid checks", path + "/@checks");
        if (schema == null) return normalized; // Factory-only catalogs validate their own property grammar.
        if (schema.Components[type] is not { } component)
            throw SurfaceFault.Field($"Unrecognized component '{SafeId(type)}'", "/component", "invalid_value", surfaceId, path + "/component");
        foreach (var (key, value) in normalized)
            if (key != "@metadata") Calls(value, path + "/" + SafeId(key), strict);
        var common = new BasicSchema(defaultId, (catalog, name) => _versions.ContainsKey(catalog) &&
            (!strict || schemas[catalog]?.Functions[name] != null));
        if (id == PureFunctions.Basic)
        {
            if (!common.Component(normalized))
            {
                var problem = CatalogSchema.Fields(component).FirstOrDefault(p => normalized.ContainsKey(p.Key) &&
                    !common.ValidateProperty(p.Value!, normalized[p.Key])).Key;
                var extra = normalized.FirstOrDefault(p => p.Key is not ("id" or "component") &&
                    !p.Key.StartsWith('@') && !CatalogSchema.Fields(component).Any(f => f.Key == p.Key)).Key;
                static bool Missing(JsonNode part, JsonObject instance) =>
                    part["required"] is JsonArray keys && keys.Any(k => !instance.ContainsKey((string)k!)) ||
                    part["allOf"] is JsonArray all && all.Any(p => Missing(p!, instance));
                if (strict && problem == null && (extra == null || Missing(component, normalized)))
                    throw new SurfaceFault(FaultCode.ValidationFailed, $"Invalid {SafeId(type)} component", path);
                var key = SafeId(problem ?? extra ?? "component");
                throw new SurfaceFault(FaultCode.ValidationFailed, "Invalid " + key, path + "/" + key);
            }
        }
        else
        {
            var authored = normalized.DeepClone().AsObject();
            var fields = CatalogSchema.Fields(component).Select(p => p.Key).ToHashSet();
            foreach (var key in new[] { "id", "@catalogId", "@metadata", "@accessibility", "@checks" })
                if (!fields.Contains(key)) authored.Remove(key);
            if (!fields.Contains("component") && !(component["required"] as JsonArray ?? []).Any(key => key?.ToString() == "component"))
                authored.Remove("component");
            if (!schema.Matches(component, authored, common))
            {
                if (strict)
                {
                    foreach (var (name, field) in CatalogSchema.Fields(component))
                    {
                        var key = SafeId(name);
                        if (!authored.ContainsKey(name))
                        {
                            if (component["required"] is JsonArray required && required.Any(k => (string?)k == name))
                                throw SurfaceFault.Field($"Missing {key}", "/" + key, "missing_field", surfaceId, path + "/" + key);
                        }
                        else if (!schema.Matches(field!, authored[name], common))
                            throw SurfaceFault.Field($"Invalid {key}", "/" + key, "invalid_value", surfaceId, path + "/" + key);
                    }
                }
                throw new SurfaceFault(FaultCode.ValidationFailed, $"Invalid component '{SafeId(type)}'", path);
            }
        }
        return normalized;
    }

    private static string String(JsonObject value, string key, string path) =>
        value[key]?.GetValueKind() == JsonValueKind.String ? value[key]!.GetValue<string>() :
            throw new SurfaceFault(FaultCode.ValidationFailed, $"{key} must be a string", path + "/" + key);

    private void Calls(JsonNode? node, string path, bool strict)
    {
        if (node is JsonArray list)
            for (int i = 0; i < list.Count; i++) Calls(list[i], path + "/" + i, strict);
        if (node is not JsonObject obj) return;
        if (!obj.ContainsKey("@call"))
        {
            if (strict && obj.Count == 1 && obj["@path"] is JsonValue atom && atom.TryGetValue<string>(out var pointer)
                && !JsonPointer.IsValid(pointer.StartsWith('/') ? pointer : "/" + pointer))
                throw new SurfaceFault(FaultCode.ValidationFailed, "Invalid path syntax", path);
            foreach (var (key, value) in obj) Calls(value, path + "/" + SafeId(key), strict);
            return;
        }
        var name = String(obj, "@call", path);
        if (name.StartsWith('@') && name != "@index") throw new SurfaceFault(FaultCode.ValidationFailed, "Unknown system function @" + SafeId(name[1..]), path);
        if (name != "@index" && !Identifier.Valid(name)) throw new SurfaceFault(FaultCode.ValidationFailed, "Expected valid UAX #31 identifier", path);
        var selected = obj.ContainsKey("catalogId") ? String(obj, "catalogId", path) : null;
        var id = name == "@index" ? null : Resolve(selected);
        var definition = id == null ? null : schemas[id]?.Functions[name];
        if ((string?)definition?["allowedCallers"] == "agentOnly")
            throw new SurfaceFault(FaultCode.ValidationFailed, $"Function '{SafeId(name)}' is agentOnly", path);
        if (id != null && strict && definition == null)
            throw new SurfaceFault(FaultCode.ValidationFailed, $"Unrecognized function '{SafeId(name)}'", path);
        Calls(obj["args"], path + "/args", strict);
        if (definition?["properties"]?["args"] is { } spec)
        {
            var common = new BasicSchema(defaultId, (c, fn) => _versions.ContainsKey(c) && (!strict || schemas[c]?.Functions[fn] != null));
            var args = obj["args"] ?? new JsonObject();
            if (id == PureFunctions.Basic && strict && args is JsonObject basicArgs)
                foreach (var (key, value) in basicArgs)
                    if (spec["properties"]?[key] is { } field && !common.ValidateProperty(field, value))
                        throw new SurfaceFault(FaultCode.ValidationFailed, "Invalid " + SafeId(key), path + "/args/" + SafeId(key));
            if (id != PureFunctions.Basic && !schemas[id!]!.Matches(spec, args, common))
            {
                var key = (args as JsonObject)?.FirstOrDefault(p => spec["properties"]?[p.Key] is not { } field ||
                    !schemas[id!]!.Matches(field, p.Value, common)).Key;
                var arg = SafeId(key ?? "args");
                throw new SurfaceFault(FaultCode.ValidationFailed, "Invalid " + arg, path + "/args/" + arg);
            }
        }
    }
}
