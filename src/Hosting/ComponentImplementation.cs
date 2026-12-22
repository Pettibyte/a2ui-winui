// Native implementations belong to libraries, not to a particular router.
// Example: new ComponentImplementation("Caption", schema, node => new TextBlock()).
using A2UI.WinUI.Protocol;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;

namespace A2UI.WinUI.Hosting;

/// <summary>A named component with its own schema and UI-thread builder.</summary>
public sealed class ComponentImplementation(string name, JsonObject schema, Func<ComponentNode, FrameworkElement> builder,
    Func<JsonObject, bool>? validate = null)
{
    public string Name { get; } = name;
    public JsonObject Schema { get; } = schema;
    public Func<ComponentNode, FrameworkElement> Builder { get; } = builder;
    /// <summary>Optional pure predicate. It can narrow, but never relax, schema validation.</summary>
    public Func<JsonObject, bool>? Validate { get; } = validate;
}

/// <summary>A named property. Use the constructor for an arbitrary supported leaf schema.</summary>
public sealed record Property(string Name, JsonObject Schema)
{
    private static Property Common(string name, string type) =>
        new(name, new() { ["$ref"] = "common_types.json#/$defs/" + type });

    public static Property DynamicString(string name) => Common(name, "DynamicString");
    public static Property Child(string name) => Common(name, "Child");
    public static Property ChildList(string name) => Common(name, "ChildList");
}

/// <summary>Builds the property schema. Catalog supplies the matching component discriminator.</summary>
public static class ComponentSchema
{
    public static JsonObject Object(IEnumerable<Property>? required = null, IEnumerable<Property>? optional = null)
    {
        var properties = new JsonObject();
        var keys = new JsonArray();
        foreach (var item in required ?? [])
        {
            properties.Add(item.Name, item.Schema.DeepClone());
            keys.Add(item.Name);
        }
        foreach (var item in optional ?? []) properties.Add(item.Name, item.Schema.DeepClone());
        return new() { ["type"] = "object", ["properties"] = properties, ["required"] = keys };
    }
}

/// <summary>One mounted occurrence. Create a fresh view and register native event cleanup with OnDispose.</summary>
public sealed class ComponentNode
{
    private readonly IComponentContext _context;
    private readonly JsonObject _definition;

    internal ComponentNode(JsonObject definition, IComponentContext context)
    {
        _definition = definition;
        _context = context;
        Props = new(definition, context);
    }

    public string SurfaceId => _context.SurfaceId;
    public string ComponentId => _context.ComponentId;
    public CancellationToken Lifetime => _context.Lifetime;
    public ComponentProps Props { get; }

    /// <summary>Arrange borrowed views on initial delivery, late fills and row changes.</summary>
    public void ObserveChildren(Action<ComponentChildren> apply) =>
        _context.ObserveChildren(children => apply(new(children)));

    public void ObserveChecks(Action<bool, bool> apply) => _context.ObserveChecks(apply);
    public void OnDispose(Action cleanup) => _context.OnDispose(cleanup);

    /// <summary>Queue a named event from this occurrence on the UI thread. Context is literal JSON,
    /// not expressions or metadata. Omitted context sends {}. True means the peer accepted the event,
    /// not that it was delivered. Inactive occurrences, failed checks and denied disclosure return false.</summary>
    public bool TryDispatchEvent(string name, JsonObject? context = null) =>
        _context.TryDispatchEvent(name, context);

    /// <summary>Invoke an authored action property in this occurrence's current scope.</summary>
    public Task<bool> InvokeAsync(string name, JsonObject? metadata = null) =>
        _definition[name] is JsonObject action ? _context.InvokeAsync(action, metadata) : Task.FromResult(false);
}

/// <summary>Detached property values in the current row. Pending values are not resolved nulls.</summary>
public sealed class ComponentProps
{
    private readonly JsonObject _definition;
    private readonly IComponentContext _context;
    private readonly Dictionary<string, Value> _values = new(StringComparer.Ordinal);

    private sealed class Value
    {
        internal bool Ready;
        internal JsonNode? Current;
        internal readonly List<Action<JsonNode?>> Observers = [];
    }

    internal ComponentProps(JsonObject definition, IComponentContext context)
    {
        _definition = definition;
        _context = context;
        foreach (var (name, boolean) in context.DynamicProperties) Resolve(name, boolean);
    }

    private Value Resolve(string name, bool boolean)
    {
        if (_values.TryGetValue(name, out var existing)) return existing;
        var state = new Value();
        _values.Add(name, state);
        _context.ObserveValue(_definition[name], (value, pending) =>
        {
            state.Ready = !pending;
            state.Current = pending ? null : boolean ? JsonValue.Create(Expressions.ValidationResult.Boolean(value)) : value;
            if (pending) return;
            foreach (var observer in state.Observers.ToArray()) observer(state.Current?.DeepClone());
        });
        return state;
    }

    /// <summary>Observe one property. All readers share its subscription for this occurrence.</summary>
    public void Observe(string name, Action<JsonNode?> apply)
    {
        var state = Resolve(name, false);
        var observer = _context.Protect(apply);
        state.Observers.Add(observer);
        if (state.Ready) observer(state.Current?.DeepClone());
    }

    /// <summary>Returns false for absent or pending properties, including during a refresh.</summary>
    public bool TryGetValue(string name, out JsonNode? value)
    {
        value = null;
        if (!_definition.ContainsKey(name) || _context.Lifetime.IsCancellationRequested) return false;
        var state = Resolve(name, false);
        if (!state.Ready) return false;
        value = state.Current?.DeepClone();
        return true;
    }

    /// <summary>Write only through the original direct binding while the occurrence is active.</summary>
    public bool TryWrite(string name, JsonNode? value) =>
        _definition[name] is JsonObject binding && _context.TryWrite(binding, value);
}

/// <summary>Children by property name or nested JSON Pointer, in schema and array order.</summary>
public sealed class ComponentChildren
{
    private readonly IReadOnlyList<ChildView> _slots;
    internal ComponentChildren(IReadOnlyList<ChildView> children)
    {
        _slots = children;
        All = children.Where(child => !child.Omitted || child.Pending).ToArray();
    }
    public IReadOnlyList<ChildView> All { get; }
    /// <summary>Preserve the logical slot even when its borrowed view is collapsed.</summary>
    public ChildView Single(string name) => _slots.Single(child => child.Slot == Pointer(name));
    private static string Pointer(string name) =>
        name.StartsWith('/') ? name : JsonPointer.Root.Append(name).Value;
    public IEnumerable<ChildView> List(string name)
    {
        var path = Pointer(name);
        return All.Where(child => child.Slot == path);
    }
}
