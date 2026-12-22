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
        IReadOnlyDictionary<string, ComponentFactory>? native = null, bool allowPartial = false)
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
            if (!factories.TryAdd(name, BuildFactory(component, declared[name]!.AsObject(), schema, views)))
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
        ConditionalWeakTable<FrameworkElement, object> views)
    {
        var slots = component.ChildSlots;
        var validate = component.Validate;
        var create = component.Create;
        // Normalized definitions are immutable and replaced, never edited in place.
        // Weak keys let rejected candidates and retired definitions leave the cache.
        var plans = new ConditionalWeakTable<JsonObject, IReadOnlyList<ChildPlanEntry>>();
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
                var context = new HostComponentContext(mount, Plan(definition), schema.ForMount(definition).Properties);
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
internal sealed class HostComponentContext(MountedComponent mount, IReadOnlyList<ChildPlanEntry> plan,
    IReadOnlyList<(string Name, bool Boolean)> dynamicProperties) : IComponentContext
{
    public string SurfaceId => mount.SurfaceContext.Id;
    public string ComponentId => mount.DefinitionId;
    public CancellationToken Lifetime => mount.Lifetime;

    // Initial delivery is part of staging and must reject the candidate on failure.
    // A later failure disables only this observer, not the rest of the surface.
    public IReadOnlyList<(string Name, bool Boolean)> DynamicProperties => dynamicProperties;
    public void ObserveValue(JsonNode? expression, Action<JsonNode?, bool> apply) => mount.Observe(expression, apply);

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
        var children = mount.Children;
        var result = new List<ChildView>();
        int index = 0;
        for (int i = 0; i < plan.Count; i++)
        {
            var entry = plan[i];
            int count = entry.IsTemplate ? mount.TemplateCount(i) : 1;
            for (int row = 0; row < count && index < children.Count; row++, index++)
            {
                var child = children[index];
                result.Add(new ChildView(entry.Pointer, child.DefinitionId,
                    child.SlotContainer ?? child.View, child.Pending, child.SlotLength) { Omitted = child.Omitted });
            }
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

    public Task<bool> InvokeAsync(JsonObject action, JsonObject? metadata = null) => mount.InvokeAsync(action.DeepClone().AsObject(), metadata?.DeepClone().AsObject());

    public bool TryDispatchEvent(string name, JsonObject? context) => mount.TryDispatchEvent(name, context);

    public void OnDispose(Action cleanup) => mount.Own(new Renderers.RendererCleanup(() =>
    {
        try { cleanup(); }
        catch (Exception) { mount.ReportCallbackFailure(); }
    }));
}