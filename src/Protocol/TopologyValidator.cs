// Closed-document topology checks for standard 0.8 and Basic 1.0 messages.
// Feed ordered parsed messages to Accept. Live rendering instead allows late child references.
using System.Text.Json.Nodes;
using A2UI.WinUI.Expressions;

namespace A2UI.WinUI.Protocol;

/// <summary>Validate complete component batches without constructing a view or executing functions.</summary>
internal sealed class TopologyValidator
{
    private const int MaxDepth = 50;
    private sealed record Graph(string Root, bool Legacy, Dictionary<string, string[]> Edges);
    private readonly Dictionary<string, Graph> _surfaces = new(StringComparer.Ordinal);

    internal void Accept(A2UIMessage message, CatalogSchema? legacy = null)
    {
        switch (message)
        {
            case BeginRenderingMessage begin:
                Create(begin.SurfaceId, begin.Root, true);
                break;
            case SurfaceUpdateMessage update:
                Replace(update.SurfaceId, true, update.Components.Select(c => (c.Id, LegacyChildren(c, legacy).ToArray())));
                break;
            case DataModelUpdateMessage model:
                if (!JsonPointer.IsValid(model.Path ?? "/")) throw new FormatException("Invalid path syntax");
                break;
            case DeleteSurfaceMessage delete:
                Remove(delete.SurfaceId, true);
                break;
            case VersionedEnvelope envelope:
                AcceptVersioned(envelope);
                break;
            default: throw new FormatException("Not a surface message.");
        }
    }

    internal void AcceptDocument(VersionedEnvelope envelope, Func<JsonObject, int, string[]> children, Func<GraphDiagnostic, string> describe)
    {
        AcceptVersioned(envelope, children, describe);
    }

    private void AcceptVersioned(VersionedEnvelope envelope, Func<JsonObject, int, string[]>? children = null,
        Func<GraphDiagnostic, string>? describe = null)
    {
        var body = envelope.Body;
        var id = body["surfaceId"]?.GetValue<string>() ?? throw new FormatException("Missing surface ID.");
        if (envelope.Operation == EnvelopeOperation.DeleteSurface) { Remove(id, false); return; }
        if (envelope.Operation == EnvelopeOperation.CreateSurface) Create(id, "root", false);
        if (body["components"] is not JsonArray components) return;
        try
        {
            var schema = new BasicSchema(PureFunctions.Basic);
            Replace(id, false, components.Select((item, index) =>
            {
                var definition = item!.AsObject();
                if (children != null) return (definition["id"]!.GetValue<string>(), children(definition, index));
                if (!schema.Component(definition)) throw new FormatException("Invalid Basic component.");
                return (definition["id"]!.GetValue<string>(), BasicSchema.Children(definition).ToArray());
            }), describe);
        }
        catch
        {
            if (envelope.Operation == EnvelopeOperation.CreateSurface) _surfaces.Remove(id);
            throw;
        }
    }

    private void Create(string id, string root, bool legacy)
    {
        if (_surfaces.Count >= DataModel.DataModelStore.MaxSurfaces || !_surfaces.TryAdd(id, new(root, legacy, new(StringComparer.Ordinal))))
            throw new FormatException("Surface ID unavailable.");
    }

    private void Remove(string id, bool legacy)
    {
        if (_surfaces.TryGetValue(id, out var graph) && graph.Legacy != legacy) throw new FormatException("Version conflict.");
        _surfaces.Remove(id);
    }

    private void Replace(string id, bool legacy, IEnumerable<(string Id, string[] Children)> batch,
        Func<GraphDiagnostic, string>? describe = null)
    {
        if (!_surfaces.TryGetValue(id, out var graph) || graph.Legacy != legacy) throw new FormatException("Unknown surface.");
        var staged = new Dictionary<string, string[]>(graph.Edges, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var component in batch)
        {
            if (!seen.Add(component.Id)) throw new FormatException("Duplicate component ID");
            staged[component.Id] = component.Children;
            if (staged.Count > Hosting.SurfaceHost.MaxComponentsPerSurface) throw new FormatException("Component cap exceeded.");
        }
        if (ComponentGraph.Check(staged, graph.Root, MaxDepth, true,
            maxExpandedNodes: legacy ? (int?)null : ComponentGraph.MaxExpandedNodes) is { } problem)
        {
            if (problem.Issue == GraphIssue.ExpandedNodeLimit)
            {
                var fault = Hosting.VersionedSurface.GraphFallback(problem, false, false, false);
                throw fault;
            }
            if (graph.Edges.Count > 0 && problem.Issue == GraphIssue.Cycle)
                throw new FormatException("Circular reference detected in update");
            throw new FormatException(describe?.Invoke(problem) ?? problem.Message);
        }
        _surfaces[id] = graph with { Edges = staged };
    }

    private static IEnumerable<string> LegacyChildren(A2UIComponentDef definition, CatalogSchema? schema)
    {
        static string Id(JsonNode? field) => field is JsonValue value && value.TryGetValue<string>(out var id)
            ? id : throw new FormatException("Invalid child ID.");
        var props = definition.Properties;
        switch (definition.ComponentName)
        {
            case "Column": case "Row": case "List":
                if (props["children"]?["explicitList"] is JsonArray children)
                    foreach (var child in children) yield return Id(child);
                else yield return Id(props["children"]?["template"]?["componentId"]);
                break;
            case "Card": case "Button": yield return Id(props["child"]); break;
            case "Tabs":
                foreach (var tab in props["tabItems"]!.AsArray()) yield return Id(tab?["child"]);
                break;
            default:
                if (schema?.Components[definition.ComponentName]?["properties"]?["children"]?["properties"]?["explicitList"] != null &&
                    props["children"]?["explicitList"] is JsonArray ids)
                    foreach (var child in ids) yield return Id(child);
                break;
        }
    }
}
