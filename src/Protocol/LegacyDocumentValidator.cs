// Use one LegacyDocumentValidator(schema) per document. AcceptBatch retains state between ordered batches.
// The tolerant streaming 0.8 parser remains unchanged. Details can contain local values and must not be sent.
using System.Text.Json;
using System.Text.Json.Nodes;

namespace A2UI.WinUI.Protocol;

/// <summary>Validate ordered legacy messages against a host-provided local catalog and closed graph.</summary>
internal sealed class LegacyDocumentValidator(CatalogSchema catalog, Hosting.RendererLimits? limits = null)
{
    private readonly TopologyValidator _graph = new(limits);
    private readonly BasicSchema _common = new(null);

    internal SurfaceFault? AcceptBatch(JsonArray messages)
    {
        try
        {
            foreach (var message in messages)
            {
                VersionedEnvelope.CheckDepth(message, 0);
                if (message is not JsonObject { Count: 1 } root) throw new FormatException("Expected one operation.");
                if (root["beginRendering"] is JsonObject begin)
                {
                    Require(begin, "surfaceId", "string");
                    Require(begin, "root", "string");
                    if (begin.ContainsKey("styles")) Require(begin, "styles", "object");
                }
                if (root["surfaceUpdate"] is JsonObject update)
                {
                    if (update["components"] is not JsonArray items) throw new FormatException("Expected components.");
                    foreach (var item in items)
                    {
                        if (item is not JsonObject obj || obj["component"] is not JsonObject { Count: 1 } component)
                            throw new FormatException("Expected a single component type.");
                        var (name, value) = component.First();
                        if (catalog.Components[name] is not { } spec) throw new FormatException($"'{name}' was unexpected");
                        if (!catalog.Matches(spec, value, _common)) throw new FormatException(Explain(spec, value));
                    }
                }
                var parsed = A2UIMessageParser.ParseLine(root.ToJsonString());
                if (parsed is not (BeginRenderingMessage or SurfaceUpdateMessage or DataModelUpdateMessage or DeleteSurfaceMessage))
                    throw new FormatException("Invalid legacy message.");
                _graph.Accept(parsed, catalog);
            }
            return null;
        }
        catch (FormatException error) { return new(FaultCode.ValidationFailed, error.Message); }
    }

    private static string Display(JsonNode? value) => value?.GetValueKind() == JsonValueKind.String
        ? $"'{value}'" : value?.ToJsonString() ?? "null";

    private static void Require(JsonObject obj, string name, string type)
    {
        if (!obj.ContainsKey(name)) throw new FormatException($"'{name}' is a required property");
        if (type == "string" ? obj[name]?.GetValueKind() != JsonValueKind.String : obj[name] is not JsonObject)
            throw new FormatException($"{Display(obj[name])} is not of type '{type}'");
    }

    private string Explain(JsonNode spec, JsonNode? data)
    {
        if (spec["enum"] is JsonArray choices) return $"{Display(data)} is not one of [{string.Join(", ", choices.Select(Display))}]";
        if (data is JsonObject obj)
        {
            if (spec["required"] is JsonArray required)
                foreach (var name in required)
                    if (!obj.ContainsKey((string)name!)) return $"'{name}' is a required property";
            foreach (var (name, value) in obj)
            {
                if (spec["properties"]?[name] is { } field)
                {
                    if (!catalog.Matches(field, value, _common)) return Explain(field, value);
                }
                else if ((bool?)spec["additionalProperties"] == false) return "Additional properties are not allowed";
            }
        }
        return $"{Display(data)} is not of type '{spec["type"]}'";
    }
}
