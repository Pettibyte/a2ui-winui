// Case-sensitive, local-only catalog entries. Register factories before mounting a session.
using System.Text.Json;
using System.Text.Json.Nodes;
using A2UI.WinUI.Expressions;
using A2UI.WinUI.Hosting;
using System.Runtime.CompilerServices;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Protocol;
using Microsoft.UI.Xaml;

namespace A2UI.WinUI.Rendering;

/// <summary>Describes a native factory, its schema checks and ordered child slots.
/// <see cref="Plan"/> is the host catalog seam: one consistent ordered plan, including
/// template slots that expand from the data model. Static containers use <see cref="Children"/>
/// or <see cref="Template"/> instead; a factory never mixes the two child paths.</summary>
internal sealed record ComponentFactory(
    Func<JsonObject, bool> Validate,
    Func<JsonObject, IEnumerable<string>> Children,
    Func<JsonObject, MountedComponent, FrameworkElement> Create,
    Func<JsonObject, ChildTemplate?>? Template = null,
    IReadOnlySet<string>? AllowedParents = null,
    IReadOnlySet<string>? AllowedChildren = null,
    Func<JsonObject, IReadOnlyList<ChildPlanEntry>>? Plan = null)
{
    // A template edge exists even for zero rows, so graph checks see it.
    internal IEnumerable<string> References(JsonObject def) => Template?.Invoke(def) is { } template
        ? [template.ComponentId]
        : Plan?.Invoke(def) is { } plan ? plan.Select(entry => entry.ComponentId)
        : Children(def);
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
    internal IReadOnlyList<Catalog> Inventory { get; private set; } = Array.Empty<Catalog>();
    // Borrow the same resolver as the legacy registry. A detached test catalog has no media authority.
    internal MediaResolver? Media { get; init; }
    private static readonly UrlSecurityPolicy s_permissiveUrlPolicy = new PermissiveUrlSecurityPolicy();
    private UrlSecurityPolicy? _urlPolicy;
    private IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, UrlContext?>>> _urlProperties =
        UrlPropertyMapSnapshot.Empty;
    internal UrlSecurityPolicy UrlPolicy => _urlPolicy ?? Media?.UrlPolicy ?? s_permissiveUrlPolicy;
    private readonly Dictionary<string, Dictionary<string, ComponentFactory>> _entries = new(StringComparer.Ordinal);

    private readonly Dictionary<string, CatalogSchema> _schemas = new(StringComparer.Ordinal);
    private readonly Dictionary<(CatalogSchema Schema, string CatalogId, string Component, string Property, UrlSecurityPolicy Policy), UrlResolutionPlan?> _urlPlans = [];

    private ConditionalWeakTable<FrameworkElement, object> _views = new();
    private HashSet<string> _partial = new(StringComparer.Ordinal);
    private readonly bool _allowUnknown;
    private readonly Dictionary<string, Catalog> _documents = new(StringComparer.Ordinal);

    internal bool ClaimFallback(FrameworkElement view) =>
        view.Parent == null && view.XamlRoot == null && _views.TryAdd(view, new object());

    internal OccurrenceResolution Occurrence(JsonObject? definition, string? defaultId)
    {
        if (definition == null) return new(OccurrenceState.Pending, null);
        var id = (string?)definition[EnvelopeKeys.CatalogId] ?? defaultId!;
        var name = (string)definition["component"]!;
        if (_entries.TryGetValue(id, out var factories) && factories.ContainsKey(name))
            return new(OccurrenceState.Resolved, _documents.GetValueOrDefault(id)?.Components.GetValueOrDefault(name));
        return OccurrenceResolution.Resolve(_documents.GetValueOrDefault(id)?.Components.GetValueOrDefault(name));
    }

    internal IEnumerable<string> UnboundReferences(JsonObject definition, string? defaultId)
    {
        var schema = _schemas.GetValueOrDefault((string?)definition[EnvelopeKeys.CatalogId] ?? defaultId!);
        if (schema?.Components[(string)definition["component"]!] == null) return [];
        return ChildPlanResolver.FromSchema(definition, schema.OrderedChildren(definition)).Select(p => p.ComponentId);
    }

    internal IReadOnlySet<string>? Constraint(JsonObject definition, string? defaultId, string key) =>
        _schemas.GetValueOrDefault((string?)definition[EnvelopeKeys.CatalogId] ?? defaultId!)?.Components[(string)definition["component"]!] is { } spec
            ? HostCatalogRegistration.Names(spec, key) : null;
    private readonly Dictionary<(string, string), RendererFunction> _handlers = [];

    internal RendererFunction? Handler(string id, string name) => _handlers.GetValueOrDefault((id, name));

    // Build off to the side. Published surfaces retain the old catalog, including its evaluators.
    internal static NativeCatalog Create(VersionOneHost host, IReadOnlyList<Catalog> additions,
        MediaResolver? media, NativeCatalog? previous = null)
    {
        ArgumentNullException.ThrowIfNull(additions);
        var result = new NativeCatalog(host) { Media = media };
        result._urlPolicy = result.UrlPolicy;
        result._urlProperties = UrlPropertyMapSnapshot.Capture(result._urlPolicy.UrlProperties);
        if (previous is not null && !ReferenceEquals(previous.UrlPolicy, result.UrlPolicy))
            throw new ArgumentException("A catalog snapshot cannot change its URL policy.");
        if (previous != null) result.Import(previous);
        var snapshot = additions.ToArray();
        for (int i = 0; i < snapshot.Length; i++)
        {
            var entry = snapshot[i] ?? throw new ArgumentException($"Catalogs[{i}] must not be null.");
            if (result.Contains(entry.Id) || entry.Id == Basic && !ReferenceEquals(entry, BasicCatalog.V1))
                throw new ArgumentException($"Catalogs[{i}] duplicates the catalogId.");
            result.Install(i, entry);
        }
        result.Inventory = Array.AsReadOnly((previous?.Inventory ?? []).Concat(snapshot).ToArray());
        return result;
    }

    private void Import(NativeCatalog previous)
    {
        _views = previous._views;
        _partial = previous._partial;
        foreach (var pair in previous._documents) _documents.Add(pair.Key, pair.Value);
        foreach (var (id, entries) in previous._entries)
            _entries.Add(id, entries);
        foreach (var (id, schema) in previous._schemas)
            _schemas.Add(id, schema);
        foreach (var pair in previous._handlers) _handlers.Add(pair.Key, pair.Value);
        foreach (var pair in previous._remote) _remote.Add(pair.Key, pair.Value);
        foreach (var pair in previous._agentSchemas) _agentSchemas.Add(pair.Key, pair.Value);
        foreach (var pair in previous._actions) _actions.Add(pair.Key, pair.Value);
        foreach (var pair in previous._fallback) _fallback.Add(pair.Key, pair.Value);
        Functions.ImportExtensions(previous.Functions);
    }

    private void Install(int index, Catalog entry)
    {
        var schema = entry.Validate();
        schema.FixedProperties = entry.Factories.ContainsKey;
        if (_urlProperties.TryGetValue(entry.Id, out var componentOverrides))
        {
            foreach (var (name, properties) in componentOverrides)
            {
                var declaration = schema.Component(name);
                if (declaration is null)
                    throw new ArgumentException("URL property override target has no component declaration.");
                UrlResolutionPlan.ValidateOverrides(declaration, schema.Source, properties);
            }
        }
        var factories = HostCatalogRegistration.BuildComponents(index, schema,
            new(entry.ToJson(), entry.Builders), _views, entry.Factories, _partial.Contains(entry.Id) && entry.Id != Basic, _urlProperties);
        _documents.Add(entry.Id, entry);
        _entries.Add(entry.Id, factories);
        _schemas.Add(entry.Id, schema);
        foreach (var (name, bind) in entry.Strategies)
        {
            bind(Functions, entry.Id);
            if (!Functions.Contains(entry.Id, name)) throw new ArgumentException($"Missing function binding: {name}.");
        }
        foreach (var (name, implementation) in entry.Handlers)
        {
            var declaration = schema.Functions[name]!.AsObject();
            var callers = CallerPolicy.Parse((string?)declaration["allowedCallers"]);
            if (implementation.AgentRoute is { } route)
            {
                if (callers != Callers.RendererOnly)
                    throw new ArgumentException($"Agent route cannot implement inbound functions/{name}.");
                DeclareAgentFunction(entry.Id, name, route);
                continue;
            }
            JsonNode? Execute(JsonObject args)
            {
                try { return implementation.Execute!(args.DeepClone().AsObject())?.DeepClone(); }
                catch (Exception) { throw new FormatException("Local function failed."); }
            }
            Functions.Register(entry.Id, name, (_, args) => Execute(args), callers,
                (bool?)declaration["requiresUserActivation"] == true);
            if (callers != Callers.RendererOnly)
                _handlers.Add((entry.Id, name), new(_ => true, (args, _) => ValueTask.FromResult(Execute(args)), AgentAllowed: true));
        }
    }

    internal JsonObject Capabilities(VersionOneSession session, bool inline)
    {
        bool Supported(CatalogSchema schema)
        {
            if (schema.Components.Any(p => !_entries.TryGetValue(schema.Id, out var factories) || !factories.ContainsKey(p.Key)))
                return false;
            foreach (var (name, declaration) in schema.Functions)
            {
                var callers = CallerPolicy.Parse((string?)declaration!["allowedCallers"]);
                if (callers != Callers.AgentOnly)
                {
                    var route = Route(schema.Id, name);
                    if (route == FunctionRoute.Unavailable || route != FunctionRoute.Local && !_connected) return false;
                }
                if (callers != Callers.RendererOnly &&
                    Handler(schema.Id, name) == null && !session.HasHandler(schema.Id, name)) return false;
            }
            return true;
        }
        return CatalogSchema.Capabilities(_schemas.Values.Where(Supported), ProtocolVersions.V1, inline);
    }

    internal string? ProtocolOf(string id) => _schemas.GetValueOrDefault(id)?.Version;

    internal UrlResolutionPlan? UrlPlan(string? catalogId, string? component, string property)
    {
        if (catalogId == null || component == null) return null;
        var schema = _schemas.GetValueOrDefault(catalogId);
        var declaration = schema?.Component(component);
        if (schema == null || declaration == null) return null;
        var policy = UrlPolicy;
        var key = (schema, catalogId, component, property, policy);
        if (_urlPlans.TryGetValue(key, out var plan)) return plan;
        var overrides = UrlPropertyMapSnapshot.ForComponent(_urlProperties, catalogId, component);
        plan = UrlResolutionPlan.Create(declaration, schema.Source, property, overrides);
        _urlPlans[key] = plan;
        return plan;
    }

    internal void AddSchema(CatalogSchema schema)
    {
        if (_entries.ContainsKey(schema.Id) || !_schemas.TryAdd(schema.Id, schema))
            throw new SurfaceFault(FaultCode.CatalogNotFound, "Catalog already registered.");
    }

    internal SurfaceCatalogs Capture(string surfaceId, string? defaultId, bool v1Only = false)
    {
        var ids = _schemas.Where(pair => !v1Only || pair.Value.Version == ProtocolVersions.V1)
            .ToDictionary(p => p.Key, p => (CatalogSchema?)p.Value, StringComparer.Ordinal);
        foreach (var key in _entries.Keys)
        {
            if (v1Only && _schemas.TryGetValue(key, out var schema) && schema.Version != ProtocolVersions.V1) continue;
            ids.TryAdd(key, null);
        }
        return new SurfaceCatalogs(surfaceId, defaultId, ids, HasRoute, _allowUnknown);
    }

    private bool HasRoute(string id, string name) => Route(id, name) != FunctionRoute.Unavailable;

    private FunctionRoute Route(string id, string name)
    {
        if (!Contains(id) || EnvelopeKeys.Reserved(name) || !Identifier.Valid(name)) return FunctionRoute.Unavailable;
        if (Functions.Contains(id, name) || _actions.ContainsKey((id, name))) return FunctionRoute.Local;
        if (_remote.ContainsKey((id, name)) || _agentSchemas.ContainsKey((id, name))) return FunctionRoute.ExplicitAgent;
        return _fallback.GetValueOrDefault(id, _protocolFallback) ? FunctionRoute.ProtocolAgent : FunctionRoute.Unavailable;
    }

    // Explicit inbound handlers cannot widen a host catalog's caller policy.
    internal bool AllowsAgent(string id, string name, JsonObject call, string? surfaceCatalog)
    {
        if (_schemas.GetValueOrDefault(id) is not { HostOwned: true } host) return true;
        if (host.Functions[name] is not JsonObject declaration ||
            CallerPolicy.Parse((string?)declaration["allowedCallers"]) == Callers.RendererOnly ||
            (bool?)declaration["requiresUserActivation"] == true) return false;

        var common = new BasicSchema(surfaceCatalog, (catalog, function) =>
            _schemas.GetValueOrDefault(catalog)?.Functions[function] != null || Functions.Contains(catalog, function));
        try { return host.MatchHostCall(declaration, call, common); }
        catch (Exception ex) when (ex is FormatException or System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private NativeCatalog(VersionOneHost host)
    {
        Functions = new(new(host.Locale, host.TimeZone, host.Clock), standaloneBuiltins: false);
        _connected = host.Peer != null && host.AllowDisclosure != null;
        _protocolFallback = _connected && host.AgentRouting == AgentRoutingMode.ProtocolFallback;
        _partial = new(host.PartialCatalogIds, StringComparer.Ordinal);
        _allowUnknown = host.AllowUnknownComponents;
    }

    internal void Register(string catalog, string name, ComponentFactory factory)
    {
        if (catalog == Basic || _documents.ContainsKey(catalog))
            throw new InvalidOperationException("Cannot register a factory outside its catalog.");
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

    private readonly Dictionary<string, bool> _fallback = new(StringComparer.Ordinal);
    private readonly bool _connected;
    private readonly bool _protocolFallback;

    // Opt in by trusted host configuration only. Never enable fallback from wire data.
    internal void ConfigureRouting(string id, JsonObject? declarations, bool allowUndeclared)
    {
        if (_fallback.TryGetValue(id, out var current) && current != allowUndeclared)
            throw new ArgumentException("Conflicting catalog routing policies.", nameof(allowUndeclared));
        if (declarations != null)
        {
            var schema = CatalogSchema.Read(new JsonObject { ["functions"] = declarations.DeepClone() }, id);
            foreach (var entry in schema.Functions)
                if (_remote.ContainsKey((id, entry.Key)) || _agentSchemas.ContainsKey((id, entry.Key)) ||
                    _actions.ContainsKey((id, entry.Key)) || Functions.Contains(id, entry.Key))
                    throw new ArgumentException("Conflicting function route.", nameof(declarations));
            foreach (var entry in schema.Functions)
                _agentSchemas.Add((id, entry.Key), entry.Value!.AsObject());
        }
        _entries.TryAdd(id, new(StringComparer.Ordinal));
        _fallback[id] = allowUndeclared;
    }

    // Explicit validation takes priority over implicit routing.
    internal void DeclareAgentFunction(string catalog, string name, Func<JsonObject, bool> valid)
    {
        if (!ExpressionTemplate.Identifier(name) || Functions.Contains(catalog, name) ||
            _agentSchemas.ContainsKey((catalog, name)) || _actions.ContainsKey((catalog, name)))
            throw new ArgumentException("Invalid or reserved function.", nameof(name));
        _entries.TryAdd(catalog, new(StringComparer.Ordinal));
        _remote.Add((catalog, name), valid);
    }

    internal JsonObject RemoteCall(string id, string name, JsonObject arguments, Func<bool>? activated = null)
    {
        if (!Contains(id)) throw new SurfaceFault(FaultCode.CatalogError, "Catalog not found.");
        if (Route(id, name) is not (FunctionRoute.ExplicitAgent or FunctionRoute.ProtocolAgent))
            throw new SurfaceFault(FaultCode.ExpressionError, "Unavailable agent function.");
        try
        {
            // An explicit route grants execution, but cannot relax the catalog's
            // caller or activation requirements. Read the activation state once.
            bool? active = null;
            bool Activated() => active ??= activated?.Invoke() == true;
            var host = _schemas.GetValueOrDefault(id);
            var contract = host?.HostOwned == true ? host.Functions[name] as JsonObject : null;
            if (CallerPolicy.Parse((string?)contract?["allowedCallers"]) == Callers.AgentOnly ||
                (bool?)contract?["requiresUserActivation"] == true && !Activated())
                throw new SurfaceFault(FaultCode.ExpressionError, "Host function is unavailable to this caller.");
            var spec = contract?["properties"]?["args"] as JsonObject;
            if (spec != null) ApplyDefaults(arguments, spec, host!);
            if (_agentSchemas.TryGetValue((id, name), out var declaration))
            {
                if (CallerPolicy.Parse((string?)declaration["allowedCallers"]) == Callers.AgentOnly)
                    throw new SurfaceFault(FaultCode.ExpressionError, $"Function '{name}' is agent-only.");
                if (declaration["requiresUserActivation"]?.GetValue<bool>() == true && !Activated())
                    throw new SurfaceFault(FaultCode.ExpressionError, $"Function '{name}' requires user activation.");
                if (declaration["args"] is JsonObject schema)
                {
                    var catalog = CatalogSchema.Read(new JsonObject(), id);
                    ApplyDefaults(arguments, schema, catalog);
                    if (!catalog.Matches(schema, arguments, new BasicSchema(id))) throw new FormatException();
                }
            }
            // A route can add defaults, but cannot widen the authored argument schema.
            if (contract != null && (spec == null ? arguments.Count != 0 :
                !host!.Matches(spec, arguments, new BasicSchema(id)))) throw new FormatException();
            if (_remote.TryGetValue((id, name), out var validate))
            {
                if (!validate(arguments.DeepClone().AsObject())) throw new FormatException();
            }
            // Non-finite doubles can exist in memory but have no faithful JSON form.
            // Reject them before reactive keying or transport can serialize the call.
            if (HasNonFiniteNumber(arguments)) throw new FormatException();
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or System.Text.Json.JsonException)
        {
            throw new SurfaceFault(FaultCode.ExpressionError, $"Validation failed for function '{name}'");
        }
        return new() { [EnvelopeKeys.Call] = name, ["catalogId"] = id, ["args"] = arguments };
    }

    private static bool HasNonFiniteNumber(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var pair in obj)
                    if (HasNonFiniteNumber(pair.Value)) return true;
                return false;
            case JsonArray array:
                foreach (var item in array)
                    if (HasNonFiniteNumber(item)) return true;
                return false;
            case JsonValue value when value.GetValueKind() == JsonValueKind.Number:
                if (value.TryGetValue<double>(out var number)) return !double.IsFinite(number);
                if (value.TryGetValue<long>(out _) || value.TryGetValue<int>(out _)) return false;
                return !double.IsFinite(value.Deserialize<double>());
            default:
                return false;
        }
    }

    private static void ApplyDefaults(JsonObject arguments, JsonObject schema, CatalogSchema catalog)
    {
        // Select branches on the original data. Never default a missing required argument
        // into validity. Recheck the completed request against both route contracts.
        var plans = new List<(JsonObject Target, JsonObject Fields)>();
        var common = new BasicSchema(catalog.Id);
        if (!catalog.Matches(schema, arguments, common, defaults: plans)) throw new FormatException();
        // A default can itself introduce objects with optional properties. Append
        // their plans without revisiting unrelated arguments or touching the schema.
        for (int i = 0; i < plans.Count; i++)
        {
            var (target, fields) = plans[i];
            foreach (var (key, spec) in fields)
            {
                if (target.ContainsKey(key) || spec is not JsonObject field ||
                    !field.TryGetPropertyValue("default", out var value)) continue;
                var copy = value?.DeepClone();
                target.Add(key, copy);
                if (copy is JsonObject or JsonArray && !catalog.Matches(field, copy, common, defaults: plans))
                    throw new FormatException();
            }
        }
    }

    internal IEnumerable<string> ComponentNames(string id) => _entries[id].Keys;

    internal bool Contains(string catalog) => _entries.ContainsKey(catalog);

    internal ComponentFactory? Resolve(JsonObject definition, string? surfaceCatalog)
    {
        var id = definition[EnvelopeKeys.CatalogId]?.GetValue<string>() ?? surfaceCatalog;
        return id != null && _entries.TryGetValue(id, out var entries)
            ? entries.GetValueOrDefault(definition["component"]!.GetValue<string>()) : null;
    }
}
