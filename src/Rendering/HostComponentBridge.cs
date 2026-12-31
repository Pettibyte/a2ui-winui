// Bridges public host catalog entries into the internal factory seam. Registration copies
// and validates the entire set before anything is published; no view factory runs during
// setup. Example: NativeCatalog.Create(host, host.Catalogs, media).
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using A2UI.WinUI.Expressions;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Protocol;

namespace A2UI.WinUI.Rendering;

/// <summary>One validated host catalog: its schema and exactly one factory per declared component.</summary>
internal sealed record HostCatalog(CatalogSchema Schema, Dictionary<string, ComponentFactory> Components);

/// <summary>Builds the registration snapshot. Fails invalid input synchronously with ArgumentException
/// and a safe field location, leaving the caller unconfigured for a corrected attempt.</summary>
internal static class HostCatalogRegistration
{
    internal static IReadOnlyList<HostCatalog> Build(IReadOnlyList<VersionOneCatalog>? catalogs)
    {
        var result = new List<HostCatalog>();
        ArgumentNullException.ThrowIfNull(catalogs);
        var views = new ConditionalWeakTable<FrameworkElement, object>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < catalogs.Count; index++)
        {
            var catalog = catalogs[index] ?? throw new ArgumentException($"Catalogs[{index}] must not be null.", "host");
            if (catalog.Schema is null) throw new ArgumentException($"Catalogs[{index}].Schema must not be null.", "host");
            if (catalog.Components is null) throw new ArgumentException($"Catalogs[{index}].Components must not be null.", "host");
            CatalogSchema schema;
            try { schema = HostCatalogDocument.Read(catalog.Schema); }
            catch (ArgumentException error) { throw new ArgumentException($"Catalogs[{index}]: {error.Message}", "host"); }
            var id = schema.Id;
            if (id == PureFunctions.Basic)
                throw new ArgumentException($"Catalogs[{index}] replaces the Basic catalog, which stays installed under its own ID.", "host");
            if (!seen.Add(id))
                throw new ArgumentException($"Catalogs[{index}] duplicates the catalogId registered earlier.", "host");
            result.Add(new HostCatalog(schema, BuildComponents(index, schema, catalog, views)));
        }
        return result;
    }

    internal static Dictionary<string, ComponentFactory> BuildComponents(int index, CatalogSchema schema,
        VersionOneCatalog catalog, ConditionalWeakTable<FrameworkElement, object> views,
        IReadOnlyDictionary<string, ComponentFactory>? native = null, bool allowPartial = false,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, UrlContext?>>>? urlProperties = null)
    {
        var declared = schema.Components;
        var factories = new Dictionary<string, ComponentFactory>(StringComparer.Ordinal);
        if (native != null)
            foreach (var (name, factory) in native)
            {
                if (declared[name] == null) throw new ArgumentException($"Undeclared component: {Label(name)}.");
                factories.Add(name, factory);
            }
        foreach (var (name, component) in catalog.Components)
        {
            if (component is null) throw new ArgumentException($"Catalogs[{index}] has a null entry for '{Label(name)}'.", "host");
            if (component.Create is null) throw new ArgumentException($"Catalogs[{index}] component '{Label(name)}' has no Create factory.", "host");
            if (declared[name] is null) throw new ArgumentException($"Catalogs[{index}] has no declared component for factory '{Label(name)}'.", "host");
            if (!factories.TryAdd(name, BuildFactory(component, declared[name]!.AsObject(), schema, views, name, urlProperties)))
                throw new ArgumentException($"Catalogs[{index}] repeats factory '{Label(name)}'.", "host");
        }
        foreach (var (name, spec) in declared)
            if (!allowPartial && !factories.ContainsKey(name))
                throw new ArgumentException($"Catalogs[{index}] has no factory for component '{Label(name)}'.", "host");
        return factories;
    }

    private static string Label(string name) =>
        name.Length <= 96 && !name.Any(char.IsControl) ? name : "[identifier]";

    private static ComponentFactory BuildFactory(VersionOneComponent component, JsonObject spec, CatalogSchema schema,
        ConditionalWeakTable<FrameworkElement, object> views, string componentName,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, UrlContext?>>>? urlProperties)
    {
        var slots = component.ChildSlots;
        var validate = component.Validate;
        var create = component.Create;
        // Normalized definitions are immutable and replaced, never edited in place.
        // Weak keys let rejected candidates and retired definitions leave the cache.
        var plans = new ConditionalWeakTable<JsonObject, IReadOnlyList<ChildPlanEntry>>();
        var overrides = UrlPropertyMapSnapshot.ForComponent(urlProperties, schema.Id, componentName);
        var urlPropertyNames = UrlResolutionPlan.PropertyNames(spec, schema.Source, overrides);
        IReadOnlyList<ChildPlanEntry> Plan(JsonObject definition) => plans.GetValue(definition,
            candidate => Guard(() => component.AutomaticSlots
                ? ChildPlanResolver.FromSchema(candidate, schema.OrderedChildren(candidate))
                : ChildPlanResolver.Resolve(candidate, schema.ChildFields(candidate), slots)));
        return new ComponentFactory(
            definition => Guard(() => validate?.Invoke(definition.DeepClone().AsObject()) != false),
            // Host slot structure comes only from the ordered plan; static containers use
            // their own Children or Template seam instead.
            _ => [],
            (definition, mount) => Guard(() =>
            {
                var dynamicProperties = schema.ForMount(definition).Properties
                    .Concat(urlPropertyNames.Select(name => (Name: name, Boolean: false)))
                    .GroupBy(property => property.Name, StringComparer.Ordinal)
                    .Select(group => group.First())
                    .ToArray();
                var context = new HostComponentContext(mount,
                    mount.SurfaceContext.ComponentMetadata.GetValue(definition, static def => new(def[EnvelopeKeys.Metadata] as JsonObject)),
                    Plan(definition), dynamicProperties);
                var view = create(definition.DeepClone().AsObject(), context);
                if (view is null || view.Parent != null || view.XamlRoot != null || !views.TryAdd(view, new object()))
                    throw new SurfaceFault(FaultCode.ValidationFailed, "Expected a fresh, unparented host view.");
                return view;
            }),
            AllowedParents: Names(spec, "allowedParents"),
            AllowedChildren: Names(spec, "allowedChildren"),
            Plan: Plan);
    }

    // Host delegates are trusted in-process code, but a failure is contained as a bounded,
    // redacted rejection instead of escaping with arbitrary host exception text.
    private static T Guard<T>(Func<T> action)
    {
        try { return action(); }
        catch (Exception error) when (error is not SurfaceFault)
        {
            throw new SurfaceFault(FaultCode.ValidationFailed, "Host component factory failed.");
        }
    }

    internal static IReadOnlySet<string>? Names(JsonNode spec, string key) =>
        spec[key] is JsonArray names && names.All(entry => entry is JsonValue)
            ? names.Select(entry => entry!.GetValue<string>()).ToHashSet(StringComparer.Ordinal) : null;
}

/// <summary>One mounted occurrence's limited context. Subscriptions, model mutation and teardown
/// stay in the renderer; the factory only arranges views and supplies values. The plan maps
/// each arranged child to its source slot pointer; template rows repeat their pointer.</summary>
internal sealed class HostComponentContext(MountedComponent mount, LocalMetadata componentMetadata, IReadOnlyList<ChildPlanEntry> plan,
    IReadOnlyList<(string Name, bool Boolean)> dynamicProperties) : IComponentContext
{
    public string SurfaceId => mount.SurfaceContext.Id;
    public string ComponentId => mount.DefinitionId;
    public CancellationToken Lifetime => mount.Lifetime;
    public int? Index => mount.Scope.Index;
    public ComponentDefinition? FindComponent(string id) =>
        Lifetime.IsCancellationRequested ? null : mount.SurfaceContext.FindComponent?.Invoke(id);

    public ComponentData Read(string path)
    {
        if (Lifetime.IsCancellationRequested) return new(ComponentDataState.Retired, null);
        var value = mount.SurfaceContext.Data.Read(mount.Scope.Resolve(path), out var found);
        return new(!found ? ComponentDataState.Missing :
            value == null ? ComponentDataState.Null : ComponentDataState.Value, value);
    }

    public void ObserveData(string path, Action<ComponentData> apply)
    {
        if (Lifetime.IsCancellationRequested) return;
        var notify = Protect(apply);
        void Emit() => notify(Read(path));
        mount.Own(mount.SurfaceContext.Data.Watch(mount.Scope.Resolve(path), Emit));
        Emit();
    }

    public void ObserveDiagnostics(Action<RendererDiagnostic> apply)
    {
        if (!Lifetime.IsCancellationRequested) mount.Diagnostic += Protect(apply);
    }

    private LocalMetadata State(bool surface) => surface ? mount.SurfaceContext.SurfaceMetadata : componentMetadata;
    private JsonObject? Source(bool surface) => Lifetime.IsCancellationRequested ? null : State(surface).Value;

    public bool SetMetadata(JsonObject? metadata, bool surface) => mount.Active && State(surface).Replace(metadata);

    public bool EditExtension(string name, JsonNode? value, bool surface, bool remove)
    {
        if (!mount.Active || !Identifier.Valid(name)) return false;
        var fields = Source(surface)?["extensions"]?.DeepClone().AsObject() ?? new JsonObject();
        if (remove)
        {
            if (!fields.Remove(name)) return false;
        }
        else fields[name] = value?.DeepClone();
        return SetMetadata(fields.Count == 0 ? null : new JsonObject { ["extensions"] = fields }, surface);
    }

    public void ObserveMetadata(Action<JsonObject?> apply, bool surface)
    {
        if (Lifetime.IsCancellationRequested) return;
        var state = State(surface);
        var notify = Protect(apply);
        void Emit() => notify(Metadata(surface));
        state.Changed += Emit;
        OnDispose(() => state.Changed -= Emit);
        Emit();
    }

    public JsonObject? Metadata(bool surface) => Source(surface)?.DeepClone().AsObject();

    public bool TryGetExtension(string name, bool surface, out JsonNode? value)
    {
        value = null;
        if (Source(surface)?["extensions"] is not JsonObject fields ||
            !fields.TryGetPropertyValue(name, out var item)) return false;
        value = item?.DeepClone();
        return true;
    }

    // Initial delivery is part of staging and must reject the candidate on failure.
    // A later failure disables only this observer, not the rest of the surface.
    public IReadOnlyList<(string Name, bool Boolean)> DynamicProperties => dynamicProperties;
    public void ObserveValue(string name, JsonNode? expression, Action<JsonNode?, bool> apply) =>
        mount.ObserveProperty(name, expression, apply);

    public Action<T> Protect<T>(Action<T> apply)
    {
        bool stopped = false;
        return value =>
        {
            if (stopped || Lifetime.IsCancellationRequested) return;
            try { apply(value); }
            catch (Exception) when (mount.Active)
            {
                stopped = true;
                mount.ReportCallbackFailure();
            }
        };
    }

    public void ObserveChildren(Action<IReadOnlyList<ChildView>> apply)
    {
        var notify = Protect(apply);
        void Emit() => notify(Snapshot());
        mount.ChildrenChanged += Emit;
        mount.SlotFilled += _ => Emit();
        Emit();
    }

    private IReadOnlyList<ChildView> Snapshot()
    {
        var result = new List<ChildView>(mount.Children.Count);
        foreach (var child in mount.Children)
        {
            var entry = plan[child.SlotIndex];
            result.Add(new ChildView(entry.Pointer, child.DefinitionId,
                child.SlotContainer ?? child.View, child.Pending, child.SlotLength) { Omitted = child.Omitted });
        }
        return result;
    }

    public void Bind(JsonNode? expression, Action<JsonNode?> apply, bool boolean = false) =>
        mount.Bind(expression?.DeepClone(), Protect<JsonNode?>(value =>
            apply(boolean ? JsonValue.Create(ValidationResult.Boolean(value)) : value?.DeepClone())));

    public bool TryWrite(JsonObject binding, JsonNode? value)
    {
        if (!mount.Active || binding is not { Count: 1 } || binding[EnvelopeKeys.Path] is not JsonValue path || !path.TryGetValue<string>(out var pointer))
            return false;
        try { return mount.Write(pointer, value); }
        catch (SurfaceFault) { mount.ReportCallbackFailure(); return false; }
    }

    public void ObserveChecks(Action<bool, bool> apply)
    {
        var notify = Protect<CheckState>(state => apply(state.Pending, state.IsValid));
        void Emit() => notify(mount.Checks);
        mount.ChecksChanged += _ => Emit();
        Emit();
    }

    public Task<ComponentActionResult> CallAgentAsync(string name, JsonObject arguments, CancellationToken cancellation, string? catalogId) =>
        mount.CallAgentAsync(name, arguments, cancellation, catalogId);

    public Task<bool> InvokeAsync(JsonObject action, JsonObject? metadata = null) => mount.InvokeAsync(action.DeepClone().AsObject(), metadata?.DeepClone().AsObject());

    public Task<ComponentActionResult> InvokeWithResultAsync(JsonObject action, JsonObject? metadata) =>
        mount.InvokeWithResultAsync(action.DeepClone().AsObject(), metadata?.DeepClone().AsObject());

    public bool TryDispatchEvent(string name, JsonObject? context, JsonObject? metadata = null, string? userMessage = null) =>
        mount.TryDispatchEvent(name, context, metadata, userMessage);

    public void OnDispose(Action cleanup) => mount.Own(new Renderers.RendererCleanup(() =>
    {
        try { cleanup(); }
        catch (Exception) { mount.ReportCallbackFailure(); }
    }));
}