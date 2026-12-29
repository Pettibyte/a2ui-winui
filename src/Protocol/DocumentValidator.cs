// Use one DocumentValidator(localCatalogs) per document. AcceptBatch retains state between ordered batches.
// Unlike the live renderer, this path requires every child and never invokes a factory.
using System.Text.Json.Nodes;
using A2UI.WinUI.Expressions;

namespace A2UI.WinUI.Protocol;

/// <summary>Local schema and graph diagnostics for ordered 1.0 messages. No network lookups.</summary>
internal sealed class DocumentValidator(IEnumerable<CatalogSchema> catalogs, Hosting.RendererLimits? limits = null)
{
    private readonly Dictionary<string, CatalogSchema?> _schemas = catalogs.ToDictionary(c => c.Id, c => (CatalogSchema?)c, StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _defaults = new(StringComparer.Ordinal);
    private readonly TopologyValidator _graph = new(limits);
    internal string? SurfaceId { get; private set; }

    internal SurfaceFault? AcceptBatch(JsonArray messages, bool strict)
    {
        SurfaceId = null;
        try
        {
            for (int ordinal = 0; ordinal < messages.Count; ordinal++)
            {
                if (messages[ordinal] is not JsonObject root) throw new FormatException("Expected message.");
                if (!root.ContainsKey("version"))
                    throw SurfaceFault.Field("Missing version", $"messages.{ordinal}.version", "missing_field");
                var field = root.FirstOrDefault(p => p.Key != "version");
                var operation = field.Value as JsonObject;
                SurfaceId = operation?["surfaceId"] is JsonValue atom && atom.TryGetValue<string>(out var id) ? id : null;
                if (operation?.ContainsKey("surfaceId") == true && SurfaceId == null)
                    throw SurfaceFault.Field("Invalid surfaceId", $"messages.{ordinal}.{field.Key}.surfaceId", "type_mismatch");
                if (operation?["components"] is JsonArray items)
                {
                    for (int i = 0; i < items.Count; i++)
                    {
                        if (items[i] is not JsonObject item) continue;
                        foreach (var key in new[] { "id", "component" })
                            if (item[key] is JsonValue identifier && identifier.TryGetValue<string>(out var name) && !Identifier.Valid(name))
                            {
                                var label = name.Length <= 96 && !name.Any(char.IsControl) ? name : "[identifier]";
                                throw new SurfaceFault(FaultCode.ValidationFailed, $"Component {key} '{label}' must be a valid identifier", JsonPointer.Components.Append(i).Append(key).Value);
                            }
                    }
                }
                var envelope = VersionedEnvelope.Read(root);
                if (SurfaceId == null) throw new FormatException("Expected a surface message.");
                var catalog = envelope.Operation == EnvelopeOperation.CreateSurface ? (string?)envelope.Body["catalogId"] : _defaults.GetValueOrDefault(SurfaceId);
                // The older Basic URI is a local schema alias, never a request to fetch a catalog.
                if (catalog == "https://a2ui.org/catalogs/basic/v1/catalog.json" && !_schemas.ContainsKey(catalog)) catalog = PureFunctions.Basic;
                var lookup = new SurfaceCatalogs(SurfaceId, catalog, _schemas);
                lookup.ValidateDefault();
                var fields = new Dictionary<string, string>(StringComparer.Ordinal);
                string[] Children(JsonObject definition, int index)
                {
                    var normalized = lookup.Normalize(definition, index, true);
                    var selected = (string?)normalized[EnvelopeKeys.CatalogId] ?? catalog;
                    if (selected == PureFunctions.Basic) return BasicSchema.Children(normalized).ToArray();
                    var schema = _schemas[selected!]!.Components[(string)normalized["component"]!]!;
                    var edges = new List<string>();
                    foreach (var (name, spec) in CatalogSchema.Fields(schema))
                    {
                        if (normalized[name] is JsonArray array && ((string?)spec?["items"]?["$ref"])?.EndsWith("/ComponentId", StringComparison.Ordinal) == true)
                            for (int i = 0; i < array.Count; i++)
                            {
                                var child = (string)array[i]!;
                                fields.TryAdd(child, $"{name}[{i}]");
                                edges.Add(child);
                            }
                        else if (normalized[name] is JsonValue child && ((string?)spec?["$ref"])?.Split('/')[^1] is "Child" or "ComponentId")
                            edges.Add(child.GetValue<string>());
                    }
                    return edges.ToArray();
                }
                string Describe(GraphDiagnostic problem) => problem.Issue switch
                {
                    // Historical field annotations use only the ID before the first apostrophe.
                    GraphIssue.Dangling when strict && fields.TryGetValue(problem.ComponentId.Split('\'', 2)[0], out var location)
                        => $"{problem.Message} in field '{location}'",
                    GraphIssue.Cycle => "Circular reference detected",
                    _ => problem.Message,
                };
                _graph.AcceptDocument(envelope, Children, Describe);
                if (envelope.Operation == EnvelopeOperation.CreateSurface) _defaults.Add(SurfaceId, catalog);
                if (envelope.Operation == EnvelopeOperation.DeleteSurface) _defaults.Remove(SurfaceId);
            }
            return null;
        }
        catch (SurfaceFault fault) { return fault; }
        catch (FormatException ex) { return new(FaultCode.ValidationFailed, ex.Message); }
    }
}
