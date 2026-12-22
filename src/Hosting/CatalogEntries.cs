// Reusable catalog declarations. Example: partner.Components["Caption"].Schema.
using System.Collections.ObjectModel;
using System.Text.Json.Nodes;

namespace A2UI.WinUI.Hosting;

public sealed partial class Catalog
{
    private IReadOnlyDictionary<string, ComponentEntry>? _components;
    private IReadOnlyDictionary<string, FunctionEntry>? _functions;

    /// <summary>Declared components, including those with no native implementation.</summary>
    public IReadOnlyDictionary<string, ComponentEntry> Components =>
        _components ??= Entries("components", name => new ComponentEntry(this, name));

    /// <summary>Declared functions. A binding does not imply host authorization.</summary>
    public IReadOnlyDictionary<string, FunctionEntry> Functions =>
        _functions ??= Entries("functions", name => new FunctionEntry(this, name));

    private IReadOnlyDictionary<string, T> Entries<T>(string group, Func<string, T> create) =>
        new ReadOnlyDictionary<string, T>((_document[group] as JsonObject ?? new())
            .ToDictionary(p => p.Key, p => create(p.Key), StringComparer.Ordinal));

    /// <summary>Combine independent entries without inheriting any source catalog's metadata.</summary>
    public static Catalog Compose(string id, IEnumerable<ComponentEntry> components,
        IEnumerable<FunctionEntry>? functions = null, string? instructions = null)
    {
        ArgumentNullException.ThrowIfNull(components);
        var result = new Catalog(id, instructions: instructions);
        var definitions = result._document["$defs"]!.AsObject();
        var copied = new HashSet<(Catalog, string)>();
        foreach (var component in components)
        {
            var source = component.Source;
            var name = component.Name;
            Copy(source, "components", name, component.Schema);
            if (source.Builders.TryGetValue(name, out var builder)) result.Builders.Add(name, builder);
            if (source.Factories.TryGetValue(name, out var factory)) result.Factories.Add(name, factory);
        }
        foreach (var function in functions ?? [])
        {
            var source = function.Source;
            var name = function.Name;
            Copy(source, "functions", name, function.Schema);
            if (source.Handlers.TryGetValue(name, out var handler)) result.Handlers.Add(name, handler);
            if (source.Strategies.TryGetValue(name, out var strategy)) result.Strategies.Add(name, strategy);
        }
        result.Selectors();
        result.Validate();
        return result;

        void Copy(Catalog source, string group, string name, JsonObject schema)
        {
            if (!result._document[group]!.AsObject().TryAdd(name, schema))
                throw new ArgumentException($"Duplicate {group}/{name}.");
            Dependencies(source, schema);
        }

        // Only walk schema positions. A default value containing "$ref" is data.
        void Dependencies(Catalog source, JsonNode? schema)
        {
            if (schema is not JsonObject obj) return;
            if ((string?)obj["$ref"] is string path && path.StartsWith("#/$defs/", StringComparison.Ordinal))
            {
                var key = path[8..];
                if (!copied.Add((source, key))) return;
                var leaf = source._document["$defs"]?[key] ??
                    throw new ArgumentException($"Missing definition {source.Id}/$defs/{key}.");
                if (definitions[key] is { } prior && !JsonNode.DeepEquals(prior, leaf))
                    throw new ArgumentException($"Conflicting definition {source.Id}/$defs/{key}.");
                definitions[key] ??= leaf.DeepClone();
                Dependencies(source, leaf);
            }
            if (obj["properties"] is JsonObject fields)
                foreach (var field in fields) Dependencies(source, field.Value);
            foreach (var (key, value) in obj)
                if (key is "items" or "additionalProperties" or "if" or "then") Dependencies(source, value);
                else if (key is "allOf" or "oneOf" or "anyOf" && value is JsonArray parts)
                    foreach (var part in parts) Dependencies(source, part);
        }
    }

    /// <summary>Omit a kind to retain it in full. Supply an empty list to remove it.</summary>
    public Catalog Select(string id, IEnumerable<ComponentSelection>? components = null,
        IEnumerable<FunctionSelection>? functions = null, string? instructions = null)
    {
        if (id == Id) throw new ArgumentException("A derived catalog needs a new ID.", nameof(id));
        var result = Compose(id,
            components?.Select(c => c.Entry ?? Components.GetValueOrDefault(c.Name) ??
                throw new ArgumentException($"Unknown components/{c.Name}.")) ?? Components.Values,
            functions?.Select(f => f.Entry ?? Functions.GetValueOrDefault(f.Name) ??
                throw new ArgumentException($"Unknown functions/{f.Name}.")) ?? Functions.Values, instructions);
        if (_document["metadata"] is JsonObject metadata) result._document["metadata"] = metadata.DeepClone();
        return result;
    }

    internal JsonObject Definition(string group, string name) => _document[group]![name]!.DeepClone().AsObject();
}

/// <summary>A component declaration and its optional binding, independent of any mounted surface.</summary>
public sealed class ComponentEntry
{
    internal ComponentEntry(Catalog source, string name) => (Source, Name) = (source, name);
    internal Catalog Source { get; }
    public string Name { get; }
    public JsonObject Schema => Source.Definition("components", Name);
    public bool IsImplemented => Source.Builders.ContainsKey(Name) || Source.Factories.ContainsKey(Name);

    /// <summary>Normalize and validate a code-first declaration.</summary>
    public static ComponentEntry From(ComponentImplementation implementation) =>
        new Catalog("entry", components: [implementation]).Components[implementation.Name];
}

/// <summary>Keep a parent component or add a reusable declaration.</summary>
public sealed class ComponentSelection
{
    private ComponentSelection(string name, ComponentEntry? entry) => (Name, Entry) = (name, entry);
    internal string Name { get; }
    internal ComponentEntry? Entry { get; }
    public static ComponentSelection Keep(string name) => new(name, null);
    public static ComponentSelection Add(ComponentEntry entry) => new(entry.Name, entry);
}

/// <summary>A function declaration and its optional binding, independent of any mounted surface.</summary>
public sealed class FunctionEntry
{
    internal FunctionEntry(Catalog source, string name) => (Source, Name) = (source, name);
    internal Catalog Source { get; }
    public string Name { get; }
    public JsonObject Schema => Source.Definition("functions", Name);
    public bool IsImplemented => Source.Handlers.ContainsKey(Name) || Source.Strategies.ContainsKey(Name);

    /// <summary>Normalize and validate a code-first declaration.</summary>
    public static FunctionEntry From(FunctionImplementation implementation) =>
        new Catalog("entry", functions: [implementation]).Functions[implementation.Name];
}

/// <summary>Keep a parent function or add a reusable declaration.</summary>
public sealed class FunctionSelection
{
    private FunctionSelection(string name, FunctionEntry? entry) => (Name, Entry) = (name, entry);
    internal string Name { get; }
    internal FunctionEntry? Entry { get; }
    public static FunctionSelection Keep(string name) => new(name, null);
    public static FunctionSelection Add(FunctionEntry entry) => new(entry.Name, entry);
}

internal enum OccurrenceState { Resolved, Pending, UnknownType, MissingImplementation, Cyclic }

internal readonly record struct OccurrenceResolution(OccurrenceState State, ComponentEntry? Declaration)
{
    internal static OccurrenceResolution Resolve(ComponentEntry? entry) =>
        new(entry switch
        {
            null => OccurrenceState.UnknownType,
            { IsImplemented: false } => OccurrenceState.MissingImplementation,
            _ => OccurrenceState.Resolved,
        }, entry);
}
