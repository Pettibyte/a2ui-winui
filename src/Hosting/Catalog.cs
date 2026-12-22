// A2UI 1.0 catalog authoring and local document import.
// Example: new Catalog("example", [caption, frame]).Derive("small", [Catalog.Keep("Caption")]).
using System.Text.Json.Nodes;
using A2UI.WinUI.Protocol;
using Microsoft.UI.Xaml;

namespace A2UI.WinUI.Hosting;

/// <summary>Supply either a bounded pure local function or an explicit agent route, never both.
/// The declaration alone grants no execution rights. Resolved arguments and results are detached.</summary>
public sealed record FunctionImplementation(string Name, JsonObject Schema,
    Func<JsonObject, JsonNode?>? Execute = null, Func<JsonObject, bool>? AgentRoute = null);

/// <summary>One retained or added entry in a derived catalog.</summary>
public sealed class CatalogEntry
{
    internal CatalogEntry(string name, object? implementation) => (Name, Implementation) = (name, implementation);
    internal string Name { get; }
    internal object? Implementation { get; }
}

/// <summary>A local 1.0 catalog. Construct from reusable implementations or import a shared document.</summary>
public sealed partial class Catalog
{
    private readonly JsonObject _document;
    internal readonly Dictionary<string, VersionOneComponent> Builders = new(StringComparer.Ordinal);
    internal readonly Dictionary<string, FunctionImplementation> Handlers = new(StringComparer.Ordinal);
    internal readonly Dictionary<string, Rendering.ComponentFactory> Factories = new(StringComparer.Ordinal);
    internal readonly Dictionary<string, Action<Expressions.PureFunctions, string>> Strategies = new(StringComparer.Ordinal);
    public string Id => _document["catalogId"]!.GetValue<string>();

    private Catalog(JsonObject document) => _document = document;

    public Catalog(string id, IEnumerable<ComponentImplementation>? components = null,
        IEnumerable<FunctionImplementation>? functions = null, string? instructions = null)
        : this(new JsonObject
        {
            ["catalogId"] = id, ["protocolVersion"] = ProtocolVersions.V1,
            ["components"] = new JsonObject(), ["functions"] = new JsonObject(),
        })
    {
        if (instructions != null) _document["instructions"] = instructions;
        foreach (var component in components ?? []) AddComponent(component);
        foreach (var function in functions ?? []) AddFunction(function);
        Selectors();
        Validate();
    }

    /// <summary>Import a local document without resolving any URI. Attach native builders by declared name.</summary>
    public static Catalog FromJson(JsonObject document,
        IReadOnlyDictionary<string, Func<ComponentNode, FrameworkElement>>? builders = null,
        IEnumerable<FunctionImplementation>? functions = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        var catalog = new Catalog(JsonNode.Parse(document.ToJsonString())!.AsObject());
        catalog.Validate();
        foreach (var (name, builder) in builders ?? new Dictionary<string, Func<ComponentNode, FrameworkElement>>())
            catalog.Attach(name, builder, null);
        foreach (var function in functions ?? [])
        {
            if (!JsonNode.DeepEquals(catalog._document["functions"]?[function.Name], function.Schema))
                throw new ArgumentException($"Conflicting function definition: {function.Name}.");
            catalog.AttachFunction(function);
        }
        return catalog;
    }

    /// <summary>Attach a builder to an imported definition without restating its schema.</summary>
    public Catalog WithComponent(string name, Func<ComponentNode, FrameworkElement> builder,
        Func<JsonObject, bool>? validate = null)
    {
        var copy = Copy();
        copy.Attach(name, builder, validate);
        return copy;
    }

    /// <summary>Implement an imported function without repeating the wire contract.</summary>
    public Catalog WithFunction(string name, Func<JsonObject, JsonNode?>? execute = null,
        Func<JsonObject, bool>? agentRoute = null)
    {
        var copy = Copy();
        var schema = copy._document["functions"]?[name] as JsonObject ??
            throw new ArgumentException($"Missing function: {name}.");
        copy.AttachFunction(new(name, schema, execute, agentRoute));
        return copy;
    }

    private Catalog Copy()
    {
        var copy = new Catalog(ToJson());
        foreach (var pair in Factories) copy.Factories.Add(pair.Key, pair.Value);
        foreach (var pair in Strategies) copy.Strategies.Add(pair.Key, pair.Value);
        foreach (var pair in Builders) copy.Builders.Add(pair.Key, pair.Value);
        foreach (var pair in Handlers) copy.Handlers.Add(pair.Key, pair.Value);
        return copy;
    }

    /// <summary>Export only the detached catalog document, never callbacks or renderer state.</summary>
    public JsonObject ToJson() => _document.DeepClone().AsObject();

    public static CatalogEntry Keep(string name) => new(name, null);
    public static CatalogEntry Add(ComponentImplementation component) => new(component.Name, component);
    public static CatalogEntry Add(FunctionImplementation function) => new(function.Name, function);

    /// <summary>Omit a list to keep all entries of that kind. An empty list keeps none.</summary>
    public Catalog Derive(string id, IEnumerable<CatalogEntry>? components = null,
        IEnumerable<CatalogEntry>? functions = null, string? instructions = null)
    {
        return Select(id,
            components?.Select(item => item.Implementation switch
            {
                null => ComponentSelection.Keep(item.Name),
                ComponentImplementation impl => ComponentSelection.Add(ComponentEntry.From(impl)),
                _ => throw new ArgumentException($"Mismatched components/{item.Name}."),
            }),
            functions?.Select(item => item.Implementation switch
            {
                null => FunctionSelection.Keep(item.Name),
                FunctionImplementation impl => FunctionSelection.Add(FunctionEntry.From(impl)),
                _ => throw new ArgumentException($"Mismatched functions/{item.Name}."),
            }), instructions);
    }

    private void AddComponent(ComponentImplementation component)
    {
        ArgumentNullException.ThrowIfNull(component);
        Declare("components", component.Name, component.Schema, "component");
        Attach(component.Name, component.Builder, component.Validate);
    }

    private void Attach(string name, Func<ComponentNode, FrameworkElement> builder, Func<JsonObject, bool>? validate)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (_document["components"]?[name] == null || Factories.ContainsKey(name) ||
            !Builders.TryAdd(name, new((definition, context) => builder(new(definition, context)),
                Validate: validate, AutomaticSlots: true)))
            throw new ArgumentException($"Unknown or duplicate builder: components/{name}.");
    }

    private void AddFunction(FunctionImplementation function)
    {
        ArgumentNullException.ThrowIfNull(function);
        Declare("functions", function.Name, function.Schema, EnvelopeKeys.Call);
        AttachFunction(function);
    }

    private void AttachFunction(FunctionImplementation function)
    {
        if (function.Execute != null && function.AgentRoute != null || Strategies.ContainsKey(function.Name))
            throw new ArgumentException($"Conflicting implementations: functions/{function.Name}.");
        if (function.Execute != null || function.AgentRoute != null)
            Handlers.Add(function.Name, function with { Schema = _document["functions"]![function.Name]!.AsObject() });
    }

    private void Declare(string group, string name, JsonObject schema, string discriminator)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var entry = JsonNode.Parse(schema.ToJsonString())!.AsObject();
        if (!entry.ContainsKey("type")) entry.Add("type", "object");
        var fields = entry;
        if (!entry.ContainsKey("properties") && entry["allOf"] is JsonArray parts)
            fields = parts.OfType<JsonObject>().FirstOrDefault(part => part.ContainsKey("properties")) ?? entry;
        if (!fields.ContainsKey("properties")) fields.Add("properties", new JsonObject());
        if (!fields.ContainsKey("required")) fields.Add("required", new JsonArray());
        if (fields["properties"] is not JsonObject properties || fields["required"] is not JsonArray required)
            throw new ArgumentException($"Invalid {group}/{name} schema.");
        if (!properties.ContainsKey(discriminator))
            properties.Insert(0, discriminator, new JsonObject { ["const"] = name });
        if (!required.Any(n => n?.ToString() == discriminator)) required.Insert(0, discriminator);
        _document[group]!.AsObject().Add(name, entry);
    }

    private void Selectors()
    {
        _document["$defs"] ??= new JsonObject();
        var defs = _document["$defs"]!.AsObject();
        defs["anyComponent"] = CatalogDocuments.Union(_document["components"]!.AsObject(), "components");
        defs["anyFunction"] = CatalogDocuments.Union(_document["functions"]!.AsObject(), "functions");
    }

    internal CatalogSchema Validate() => HostCatalogDocument.Read(_document);
}
