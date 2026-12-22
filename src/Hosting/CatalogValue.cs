// Typed inputs for generated catalogs. Example: CatalogValue<string>.Path("/title").
using System.Text.Json.Nodes;
using A2UI.WinUI.Protocol;

namespace A2UI.WinUI.Hosting;

/// <summary>Typed wire field generated from a component or argument schema.</summary>
public sealed class CatalogField<T>(string name, bool required, Func<T, JsonNode?> encode)
{
    public string Name { get; } = name;
    public bool Required { get; } = required;

    /// <summary>Write one typed value into an existing authoring object.</summary>
    public void Set(JsonObject target, T value) => target[Name] = encode(value);

    /// <summary>Copy the original property schema, including constraints and references.</summary>
    public Property From(JsonObject schema)
    {
        var field = CatalogSchema.Fields(schema).First(pair => pair.Key == Name);
        return new(Name, field.Value!.DeepClone().AsObject());
    }
}

/// <summary>A literal, data binding or function call. Rendering still validates the wire value.</summary>
public sealed class CatalogValue<T>
{
    private readonly T? _literal;
    private readonly JsonObject? _expression;

    private CatalogValue(T literal) => _literal = literal;
    private CatalogValue(JsonObject expression) => _expression = expression;

    /// <summary>Supply a literal of the generated property's type.</summary>
    public static implicit operator CatalogValue<T>(T value) => new(value);

    /// <summary>Bind the property to a model path, relative or absolute.</summary>
    public static CatalogValue<T> Path(string path) => new(new JsonObject { [EnvelopeKeys.Path] = path });

    /// <summary>Use a generated or imported function call. The host controls execution.</summary>
    public static CatalogValue<T> Call(JsonObject call) =>
        call[EnvelopeKeys.Call] is JsonValue name && name.TryGetValue<string>(out _)
            ? new(call.DeepClone().AsObject()) : throw new ArgumentException("Expected a function call.", nameof(call));

    /// <summary>Encode a detached expression or use the generated literal encoder.</summary>
    public JsonNode? ToJson(Func<T, JsonNode?> literal) =>
        _expression?.DeepClone() ?? literal(_literal!);
}

/// <summary>Static child IDs or a repeated child template for a generated layout.</summary>
public sealed class CatalogChildren
{
    private readonly JsonNode _source;
    private CatalogChildren(JsonNode source) => _source = source;

    /// <summary>List child components in presentation order.</summary>
    public static CatalogChildren Items(params string[] ids) =>
        new(new JsonArray(ids.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()));

    /// <summary>Repeat one child over an array in the data model.</summary>
    public static CatalogChildren Template(string componentId, string path) =>
        new(new JsonObject { ["componentId"] = componentId, ["path"] = path });

    /// <summary>Return a detached child declaration.</summary>
    public JsonNode ToJson() => _source.DeepClone();
}
