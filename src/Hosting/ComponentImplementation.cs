// Native implementations belong to libraries, not to a particular router.
// Example: new ComponentImplementation("Caption", schema, node => new TextBlock()).
using A2UI.WinUI.Protocol;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;

namespace A2UI.WinUI.Hosting;

/// <summary>Resolved catalog and a private copy of the normalized definition.</summary>
public sealed record ComponentDefinition(string? CatalogId, JsonObject Definition);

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

/// <summary>A missing field differs from JSON null and from a retired occurrence.</summary>
public enum ComponentDataState { Missing, Null, Value, Retired }

/// <summary>A detached snapshot of one scoped model location.</summary>
public readonly record struct ComponentData(ComponentDataState State, JsonNode? Value);

/// <summary>A successful call may return JSON null. A local cancellation is not a rollback.</summary>
public enum ComponentActionStatus { Failed, Succeeded, Cancelled }

/// <summary>Detached authored action result. Reason never contains a peer-supplied message.</summary>
public readonly record struct ComponentActionResult(ComponentActionStatus Status, JsonNode? Value = null,
    DiagnosticReason? Reason = null)
{
    public bool Succeeded => Status == ComponentActionStatus.Succeeded;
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

    /// <summary>Inspect a detached committed definition, not a mounted row. Null before commit, if missing or retired.</summary>
    public ComponentDefinition? FindComponent(string id) => _context.FindComponent(id);

    public string SurfaceId => _context.SurfaceId;
    public string ComponentId => _context.ComponentId;
    public CancellationToken Lifetime => _context.Lifetime;
    public ComponentProps Props { get; }

    /// <summary>Innermost template index, like @index. Null outside a template or after retirement.</summary>
    public int? Index => Lifetime.IsCancellationRequested ? null : _context.Index;

    /// <summary>Read a detached snapshot. Use "." for this row or a leading slash for the surface.</summary>
    public ComponentData Read(string path) => _context.Read(path);

    /// <summary>Receive the initial value and subsequent changes on the UI thread until retirement.</summary>
    public void ObserveData(string path, Action<ComponentData> apply) => _context.ObserveData(path, apply);

    /// <summary>Observe only this occurrence's local binding and action diagnostics. Do not reenter the renderer.</summary>
    public void ObserveDiagnostics(Action<RendererDiagnostic> apply) => _context.ObserveDiagnostics(apply);

    /// <summary>Detached surface metadata, or null if absent or retired.</summary>
    public JsonObject? SurfaceMetadata => _context.Metadata(surface: true);
    /// <summary>Detached component metadata, or null if absent or retired.</summary>
    public JsonObject? Metadata => _context.Metadata(surface: false);

    /// <summary>Read one detached extension. True with null means an explicit JSON null.</summary>
    public bool TryGetExtension(string name, out JsonNode? value, bool surface = false) =>
        _context.TryGetExtension(name, surface, out value);

    /// <summary>Replace local metadata or clear it with null. Writes return true only for a change.</summary>
    public bool TrySetMetadata(JsonObject? metadata, bool surface = false) => _context.SetMetadata(metadata, surface);

    /// <summary>Store a detached value, including an explicit null.</summary>
    public bool TrySetExtension(string name, JsonNode? value, bool surface = false) =>
        _context.EditExtension(name, value, surface, remove: false);

    /// <summary>Remove an entry. Removing the last entry clears the envelope.</summary>
    public bool TryRemoveExtension(string name, bool surface = false) =>
        _context.EditExtension(name, null, surface, remove: true);

    /// <summary>Receive an initial copy and local changes until this occurrence retires.</summary>
    public void ObserveMetadata(Action<JsonObject?> apply, bool surface = false) =>
        _context.ObserveMetadata(apply, surface);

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

    /// <summary>Queue literal context, validated action metadata and an optional literal user message.</summary>
    public bool TryDispatchEvent(string name, JsonObject? context, JsonObject? metadata, string? userMessage = null) =>
        _context.TryDispatchEvent(name, context, metadata, userMessage);

    /// <summary>Call an authorized agent function with literal arguments. Cancellation stops waiting,
    /// not an already queued remote effect. Use the surface default or supply a catalog ID.</summary>
    public Task<ComponentActionResult> CallAgentAsync(string name, JsonObject arguments,
        CancellationToken cancellation = default, string? catalogId = null) =>
        _context.CallAgentAsync(name, arguments, cancellation, catalogId);

    /// <summary>Invoke an authored property. Function calls use occurrence lifetime; event actions remain surface-bound across replacement.</summary>
    public Task<ComponentActionResult> InvokeWithResultAsync(string name, JsonObject? metadata = null) =>
        _definition[name] is JsonObject action ? _context.InvokeWithResultAsync(action, metadata)
            : Task.FromResult(new ComponentActionResult(ComponentActionStatus.Failed));

    /// <summary>Invoke an authored action property in this occurrence's current scope. Event actions remain surface-bound across replacement.</summary>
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
        _context.ObserveValue(name, _definition[name], (value, pending) =>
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
