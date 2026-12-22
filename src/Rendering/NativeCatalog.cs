// Case-sensitive, local-only catalog entries. Register factories before mounting a session.
using System.Text.Json.Nodes;
using A2UI.WinUI.Expressions;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Protocol;
using Microsoft.UI.Xaml;

namespace A2UI.WinUI.Rendering;

/// <summary>Describes a native factory, its schema checks and ordered child slots.</summary>
internal sealed record ComponentFactory(
    Func<JsonObject, bool> Validate,
    Func<JsonObject, IEnumerable<string>> Children,
    Func<JsonObject, MountedComponent, FrameworkElement> Create,
    Func<JsonObject, ChildTemplate?>? Template = null,
    IReadOnlySet<string>? AllowedParents = null,
    IReadOnlySet<string>? AllowedChildren = null)
{
    internal IEnumerable<string> References(JsonObject def) => Template?.Invoke(def) is { } template
        ? [template.ComponentId] : Children(def);
}

/// <summary>Template rows are scoped by index. A static list uses the factory's ordered Children instead.</summary>
internal sealed record ChildTemplate(string ComponentId, string Path)
{
    internal static ChildTemplate? FromChildren(JsonObject def) => def["children"] is JsonObject template
        ? new(template["componentId"]!.GetValue<string>(), template["path"]!.GetValue<string>()) : null;
}

/// <summary>Native implementations are separate from the legacy renderer registry.</summary>
internal sealed class NativeCatalog
{
    internal const string Basic = PureFunctions.Basic;
    internal PureFunctions Functions { get; }
    // Borrow the same resolver as the legacy registry. A detached test catalog has no media authority.
    internal MediaResolver? Media { get; init; }
    private readonly Dictionary<string, Dictionary<string, ComponentFactory>> _entries = new(StringComparer.Ordinal);

    private static readonly CatalogSchema BasicCatalog = CatalogSchema.Read(BasicSchema.Builtin);
    private readonly Dictionary<string, CatalogSchema> _schemas = new(StringComparer.Ordinal) { [Basic] = BasicCatalog };

    internal string? ProtocolOf(string id) => _schemas.GetValueOrDefault(id)?.Version;

    internal void AddSchema(CatalogSchema schema)
    {
        if (_entries.ContainsKey(schema.Id) || !_schemas.TryAdd(schema.Id, schema))
            throw new SurfaceFault(FaultCode.CatalogNotFound, "Catalog already registered.");
    }

    internal SurfaceCatalogs Capture(string surfaceId, string? defaultId)
    {
        var ids = _schemas.ToDictionary(p => p.Key, p => (CatalogSchema?)p.Value, StringComparer.Ordinal);
        foreach (var key in _entries.Keys) ids.TryAdd(key, null);
        return new SurfaceCatalogs(surfaceId, defaultId, ids);
    }

    internal NativeCatalog(FunctionEnvironment? environment = null, ComponentFactory? textFactory = null)
    {
        Functions = new(environment ?? new(System.Globalization.CultureInfo.CurrentCulture, TimeZoneInfo.Local, TimeProvider.System));
        Register(Basic, "Text", textFactory ?? Renderers.Text.Factory);
    }

    internal void Register(string catalog, string name, ComponentFactory factory)
    {
        if (!_entries.TryGetValue(catalog, out var entries))
            _entries.Add(catalog, entries = new(StringComparer.Ordinal));
        entries.Add(name, factory);
    }

    private readonly Dictionary<(string, string), Func<JsonObject, bool>> _remote = [];
    private readonly Dictionary<(string, string), JsonObject> _agentSchemas = [];
    // Imperative handlers are never available to passive bindings or inbound RPC.
    private readonly Dictionary<(string, string), Func<SurfaceData, JsonObject, JsonNode?>> _actions = [];

    internal void RegisterAction(string catalog, string name, Func<SurfaceData, JsonObject, JsonNode?> handler)
    {
        if (!Identifier.Valid(name) || Functions.Contains(catalog, name) ||
            catalog == Basic && BasicSchema.HasFunction(name) || _remote.ContainsKey((catalog, name)) ||
            _agentSchemas.ContainsKey((catalog, name))) throw new ArgumentException(nameof(name));
        _entries.TryAdd(catalog, new(StringComparer.Ordinal));
        _actions.Add((catalog, name), handler);
    }

    internal Func<SurfaceData, JsonObject, JsonNode?>? ActionFor(string? id, string name) =>
        id == null ? null : _actions.GetValueOrDefault((id, name));

    private readonly HashSet<string> _fallback = new(StringComparer.Ordinal);

    // Opt in by trusted host configuration only. Never enable fallback from wire data.
    internal void ConfigureRouting(string id, JsonObject? declarations, bool allowUndeclared)
    {
        if (declarations != null)
        {
            var schema = CatalogSchema.Read(new JsonObject { ["functions"] = declarations.DeepClone() }, id);
            foreach (var entry in schema.Functions)
                _agentSchemas.Add((id, entry.Key), entry.Value!.AsObject());
        }
        _entries.TryAdd(id, new(StringComparer.Ordinal));
        if (allowUndeclared) _fallback.Add(id);
    }

    // Only explicitly approved agent functions are accepted. Unknown names never become RPCs.
    internal void DeclareAgentFunction(string catalog, string name, Func<JsonObject, bool> valid)
    {
        if (!ExpressionTemplate.Identifier(name) || Functions.Contains(catalog, name) ||
            catalog == Basic && BasicSchema.HasFunction(name))
            throw new ArgumentException("Invalid or reserved function.", nameof(name));
        _entries.TryAdd(catalog, new(StringComparer.Ordinal));
        _remote.Add((catalog, name), valid);
    }

    internal JsonObject RemoteCall(string id, string name, JsonObject arguments, Func<bool>? activated = null)
    {
        if (!Contains(id)) throw new SurfaceFault(FaultCode.CatalogError, "Catalog not found.");
        if (!Identifier.Valid(name) || _actions.ContainsKey((id, name))) throw new SurfaceFault(FaultCode.ExpressionError, "Invalid function identifier.");
        try
        {
            if (_agentSchemas.TryGetValue((id, name), out var declaration))
            {
                if (declaration["allowedCallers"]?.GetValue<string>() == "agentOnly")
                    throw new SurfaceFault(FaultCode.ExpressionError, $"Function '{name}' is agent-only.");
                if (declaration["requiresUserActivation"]?.GetValue<bool>() == true && activated?.Invoke() != true)
                    throw new SurfaceFault(FaultCode.ExpressionError, $"Function '{name}' requires user activation.");
                if (declaration["args"] is JsonObject schema)
                {
                    ApplyDefaults(arguments, schema);
                    var catalog = CatalogSchema.Read(new JsonObject(), id);
                    if (!catalog.Matches(schema, arguments, new BasicSchema(id))) throw new FormatException();
                }
            }
            else if (_remote.TryGetValue((id, name), out var validate))
            {
                if (!validate(arguments.DeepClone().AsObject())) throw new FormatException();
            }
            else if (!_fallback.Contains(id) || id == Basic && BasicSchema.HasFunction(name)) throw new FormatException();
            if (arguments.ToJsonString().Length > A2UIMessageParser.MaxLineLength) throw new FormatException();
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or System.Text.Json.JsonException)
        {
            throw new SurfaceFault(FaultCode.ExpressionError, $"Validation failed for function '{name}'");
        }
        return new() { ["@call"] = name, ["catalogId"] = id, ["args"] = arguments };
    }

    private static void ApplyDefaults(JsonObject arguments, JsonObject schema)
    {
        if (schema["properties"] is not JsonObject fields) return;
        foreach (var (key, spec) in fields)
        {
            if (spec is not JsonObject field) continue;
            if (!arguments.ContainsKey(key) && field.ContainsKey("default")) arguments.Add(key, field["default"]?.DeepClone());
            if (arguments[key] is JsonObject child) ApplyDefaults(child, field);
        }
    }

    internal bool Contains(string catalog) => _entries.ContainsKey(catalog);

    internal bool Validate(JsonObject definition, string? surfaceCatalog)
    {
        var id = definition["@catalogId"]?.GetValue<string>() ?? surfaceCatalog;
        return id != Basic || new BasicSchema(surfaceCatalog, (catalog, name) =>
            Functions.Contains(catalog, name) || _remote.ContainsKey((catalog, name))).Component(definition);
    }

    internal ComponentFactory? Resolve(JsonObject definition, string? surfaceCatalog)
    {
        var id = definition["@catalogId"]?.GetValue<string>() ?? surfaceCatalog;
        return id != null && _entries.TryGetValue(id, out var entries)
            ? entries.GetValueOrDefault(definition["component"]!.GetValue<string>()) : null;
    }
}
