// Wire-level checks before surface and catalog resolution. Called by A2UIMessageParser.ParseLine.
using System.Text.Json;
using System.Text.Json.Nodes;

namespace A2UI.WinUI.Protocol;

/// <summary>One v1 operation. Catalog-dependent validation must precede mutation.</summary>
internal sealed record VersionedEnvelope(EnvelopeOperation Operation, JsonObject Body) : A2UIMessage
{
    private static EnvelopeOperation? ParseOperation(string name) => name switch
    {
        "createSurface" => EnvelopeOperation.CreateSurface,
        "updateComponents" => EnvelopeOperation.UpdateComponents,
        "updateDataModel" => EnvelopeOperation.UpdateDataModel,
        "deleteSurface" => EnvelopeOperation.DeleteSurface,
        "callRendererFunction" => EnvelopeOperation.CallRendererFunction,
        "agentFunctionResponse" => EnvelopeOperation.AgentFunctionResponse,
        _ => null,
    };

    // deleteSurface is also a valid legacy operation.
    internal static bool RequiresVersion(string key) => ParseOperation(key) is not (null or EnvelopeOperation.DeleteSurface);

    internal static VersionedEnvelope Read(JsonObject root, bool ignoreLegacyTheme = false)
    {
        if (root.Count != 2 || root["version"] is not JsonValue version
            || !version.TryGetValue<string>(out var text) || text != ProtocolVersions.V1)
        {
            if (root.Count > 2) throw new FormatException("Message contains multiple conflicting update actions");
            if (root["version"] is JsonValue atom && atom.TryGetValue<string>(out var unsupported)
                && unsupported.Length < 20 && unsupported.All(c => char.IsAsciiDigit(c) || c is 'v' or '.'))
            {
                if (unsupported == ProtocolVersions.V08 && root.ContainsKey("createSurface"))
                    throw new FormatException("action 'createSurface' is not supported in protocol version v0.8");
                throw new FormatException($"Unsupported protocol version '{unsupported}'");
            }
            throw new FormatException("Invalid A2UI version or operation count.");
        }

        CheckDepth(root, 0);
        var (name, value) = root.First(field => field.Key != "version");
        if (name == "beginRendering") throw new FormatException("action 'beginRendering' is not supported in protocol version 1.0");
        if (value is JsonObject fields && fields.ContainsKey("surfaceId") && !String(fields, "surfaceId"))
            throw new FormatException("surfaceId must be a string");
        if (ParseOperation(name) is not { } operation) throw new FormatException("Invalid A2UI 1.0 envelope.");
        if (operation == EnvelopeOperation.UpdateDataModel && value is JsonObject update && update["path"] is JsonValue pointer &&
            pointer.TryGetValue<string>(out var path) && !JsonPointer.IsValid(path)) throw new FormatException("Invalid path syntax");
        // Only the explicitly permissive router owns this parsed object. Keep strict readers and schemas unchanged.
        if (ignoreLegacyTheme && operation == EnvelopeOperation.CreateSurface && value is JsonObject creation)
            creation.Remove("theme");
        if (value is not JsonObject body || !Valid(operation, body))
            throw new FormatException("Invalid A2UI 1.0 envelope.");
        return new(operation, body);
    }

    // Never echo arbitrary input, model values or exception text. Ambiguous and
    // foreign-version envelopes have no trusted correlation and get no reply.
    internal static JsonObject? Rejection(JsonObject root)
    {
        if (root.Count != 2 || !String(root, "version") || root["version"]!.GetValue<string>() != ProtocolVersions.V1) return null;
        var (name, payload) = root.First(field => field.Key != "version");
        if (ParseOperation(name) is not { } operation || payload is not JsonObject body) return null;
        if (operation == EnvelopeOperation.CallRendererFunction && String(body, "functionCallId"))
        {
            var call = body["callFunction"] as JsonObject;
            var field = call == null ? "callFunction" : !String(call, "catalogId") ? "catalogId" :
                !String(call, EnvelopeKeys.Call) ? EnvelopeKeys.Call : "args";
            return new() { ["code"] = FaultCode.InvalidFunctionCall.Wire(), ["functionCallId"] = body["functionCallId"]!.DeepClone(),
                ["message"] = $"Invalid {field}." };
        }
        if (operation is not (EnvelopeOperation.CreateSurface or EnvelopeOperation.DeleteSurface or EnvelopeOperation.UpdateComponents or EnvelopeOperation.UpdateDataModel)) return null;
        var id = String(body, "surfaceId") ? body["surfaceId"]!.GetValue<string>() : null;
        if (id != null && operation is EnvelopeOperation.CreateSurface or EnvelopeOperation.UpdateComponents && body["components"] is JsonArray items)
            for (int i = 0; i < items.Count; i++)
                if (items[i] is JsonObject entry && entry["id"] is JsonValue atom && atom.TryGetValue<string>(out var componentId)
                    && !Identifier.Valid(componentId))
                    return new() { ["code"] = FaultCode.ValidationFailed.Wire(), ["surfaceId"] = id, ["path"] = JsonPointer.Components.Append(i).Append("id").Value,
                        ["message"] = $"Invalid component ID: {Identifier.Diagnostic(componentId)}" };
        var key = id == null ? "surfaceId" : operation == EnvelopeOperation.UpdateDataModel ? "path" :
            body.ContainsKey("metadata") ? "metadata" : "components";
        return new() { ["code"] = FaultCode.ValidationFailed.Wire(), ["surfaceId"] = id ?? "", ["path"] = JsonPointer.Root.Append(key).Value,
            ["message"] = $"Invalid {key}." };
    }

    private const int GlobalDepth = 50;
    internal static void CheckDepth(JsonNode? node, int depth)
    {
        if (depth > GlobalDepth) throw new FormatException("Global recursion limit exceeded");
        if (node is JsonObject obj) foreach (var pair in obj) CheckDepth(pair.Value, depth + 1);
        if (node is JsonArray array) foreach (var item in array) CheckDepth(item, depth + 1);
    }

    internal static bool Response(JsonObject body) =>
        Only(body, "functionCallId", "value", "error") && String(body, "functionCallId")
                && body.ContainsKey("value") != body.ContainsKey("error")
                && (!body.ContainsKey("error") || body["error"] is JsonObject error
                    && Only(error, "code", "message") && String(error, "code") && String(error, "message"));

    private static bool Valid(EnvelopeOperation operation, JsonObject body)
    {
        if (operation == EnvelopeOperation.AgentFunctionResponse) return Response(body);
        if (operation == EnvelopeOperation.CallRendererFunction)
            return Only(body, "surfaceId", "functionCallId", "callFunction")
                && OptionalString(body, "surfaceId") && String(body, "functionCallId")
                && body["callFunction"] is JsonObject call && String(call, EnvelopeKeys.Call) && String(call, "catalogId")
                && Only(call, EnvelopeKeys.Call, "catalogId", "args") && (!call.ContainsKey("args") || call["args"] is JsonObject);

        if (!String(body, "surfaceId")) return false;
        return operation switch
        {
            EnvelopeOperation.DeleteSurface => body.Count == 1,
            EnvelopeOperation.UpdateDataModel => Only(body, "surfaceId", "path", "value") && body.ContainsKey("value")
                && (!body.ContainsKey("path") || String(body, "path") && JsonPointer.IsValid(body["path"]!.GetValue<string>())),
            EnvelopeOperation.UpdateComponents => Only(body, "surfaceId", "components") && Components(body["components"]),
            EnvelopeOperation.CreateSurface => Only(body, "surfaceId", "catalogId", "sendDataModel", "dataModel", "components", "metadata")
                && OptionalString(body, "catalogId")
                && (!body.ContainsKey("sendDataModel") || body["sendDataModel"]?.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
                && (!body.ContainsKey("dataModel") || body["dataModel"] is JsonObject)
                && (!body.ContainsKey("metadata") || Metadata(body["metadata"]))
                && (!body.ContainsKey("components") || Components(body["components"])),
            _ => false,
        };
    }

    internal static bool Metadata(JsonNode? node) => node is JsonObject obj && Only(obj, "extensions")
        && (!obj.ContainsKey("extensions") || obj["extensions"] is JsonObject extensions && extensions.All(p => Identifier.Valid(p.Key)));

    private static bool Components(JsonNode? node) => node is JsonArray { Count: > 0 and <= 2000 } array
        && array.All(item => item is JsonObject component && String(component, "id") && String(component, "component")
            && Identifier.Valid(component["id"]!.GetValue<string>()) && Identifier.Valid(component["component"]!.GetValue<string>())
            && component["component"]!.GetValue<string>() != "Surface" && OptionalString(component, EnvelopeKeys.CatalogId)
            && (!component.ContainsKey(EnvelopeKeys.Metadata) || Metadata(component[EnvelopeKeys.Metadata]))
            && (!component.ContainsKey(EnvelopeKeys.Accessibility) || Accessibility(component[EnvelopeKeys.Accessibility])));

    internal static bool Accessibility(JsonNode? node) => node is JsonObject obj
        && Only(obj, "label", "description", "hidden", "live")
        && (!obj.ContainsKey("live") || String(obj, "live") && obj["live"]!.GetValue<string>() is "off" or "polite" or "assertive")
        && obj.All(field => field.Key == "live"
            || field.Value is JsonObject binding && (binding.Count == 1 && String(binding, EnvelopeKeys.Path) || String(binding, EnvelopeKeys.Call))
            || (field.Key == "hidden" ? field.Value?.GetValueKind() is JsonValueKind.True or JsonValueKind.False
                : field.Value?.GetValueKind() == JsonValueKind.String));

    private static bool String(JsonObject obj, string key) => obj[key]?.GetValueKind() == JsonValueKind.String;
    private static bool OptionalString(JsonObject obj, string key) => !obj.ContainsKey(key) || String(obj, key);
    private static bool Only(JsonObject obj, params string[] keys) => obj.All(field => keys.Contains(field.Key));
}
