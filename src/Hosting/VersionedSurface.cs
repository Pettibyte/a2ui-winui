// An opt-in 1.0 surface. The router creates one instance per live surface generation.
using System.Text.Json.Nodes;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Rendering;
using A2UI.WinUI.Protocol;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace A2UI.WinUI.Hosting;

/// <summary>Owns the implicit Surface, definitions and subscriptions on the UI thread.</summary>
internal sealed class VersionedSurface : IDisposable
{
    private NativeCatalog _catalog;
    private readonly string? _defaultCatalog;
    private readonly Border _root = new();
    private Dictionary<string, JsonObject> _definitions = new(StringComparer.Ordinal);
    private MountedComponent? _tree;
    private sealed record PendingSlot(MountedComponent Parent, int Position);
    private readonly Dictionary<string, List<PendingSlot>> _holes = new(StringComparer.Ordinal);
    private SurfaceCatalogs _catalogs;
    internal MountedComponent? Tree => _tree;
    internal IReadOnlyDictionary<string, JsonObject> Definitions => _definitions;
    private bool _disposed;
    private readonly Dictionary<(ErrorInfo Info, JsonPointer Scope), int> _reported = [];

    private void Present(MountedComponent instance, string? parentType, JsonObject? definition, OccurrenceState state, JsonPointer position)
    {
        var callbacks = Session?.Host.Fallbacks;
        ErrorInfo? info = null;
        if (state == OccurrenceState.Pending) instance.MarkPending();
        else
        {
            var reason = state switch
            {
                OccurrenceState.UnknownType => FallbackReason.UnknownType,
                OccurrenceState.MissingImplementation => FallbackReason.MissingImplementation,
                OccurrenceState.Cyclic => FallbackReason.Cyclic,
                _ => throw new InvalidOperationException(),
            };
            info = new(Id, instance.DefinitionId, parentType, reason, (string)definition!["component"]!,
                (string?)definition[EnvelopeKeys.CatalogId] ?? _defaultCatalog);
            var key = (info, position);
            // A staged replacement overlaps the old tree. Transfer the diagnostic until retirement.
            var prior = _reported.GetValueOrDefault(key);
            _reported[key] = prior + 1;
            if (prior == 0) instance.OnPresentation = () => Session?.LocalError(reason switch
            {
                FallbackReason.UnknownType => FaultCode.UnknownType,
                FallbackReason.MissingImplementation => FaultCode.MissingImplementation,
                FallbackReason.Cyclic => FaultCode.Cyclic,
                _ => throw new InvalidOperationException(),
            }, "Component unavailable.");
            instance.OnRetire = () => { if (--_reported[key] == 0) _reported.Remove(key); };
        }
        try
        {
            var view = info == null ? callbacks?.Pending?.Invoke(new(Id, instance.DefinitionId, parentType))
                : callbacks?.Error?.Invoke(info);
            if (view != null)
            {
                if (!_catalog.ClaimFallback(view)) throw new InvalidOperationException();
                instance.View = view;
                return;
            }
        }
        catch (Exception) { Session?.LocalError(FaultCode.FallbackFailed, "Fallback requires a fresh view."); }
        instance.Omitted = true;
        instance.View.Visibility = Visibility.Collapsed;
    }

    internal VersionedSurface(NativeCatalog catalog, JsonObject create, VersionOneSession? session)
    {
        _catalog = catalog;
        _defaultCatalog = create["catalogId"]?.GetValue<string>();
        Id = create["surfaceId"]!.GetValue<string>();
        _catalogs = catalog.Capture(Id, _defaultCatalog, v1Only: true);
        Context = new(Id, _defaultCatalog, new SurfaceData(create["dataModel"] as JsonObject), create["sendDataModel"]?.GetValue<bool>() == true)
        {
            FindComponent = id => !_disposed && _definitions.TryGetValue(id, out var definition)
                ? new((string?)definition[EnvelopeKeys.CatalogId] ?? _defaultCatalog, definition.DeepClone().AsObject())
                : null,
            Metadata = create["metadata"]?.DeepClone().AsObject()
        };
        Session = session;
    }

    internal JsonObject? Metadata => Context.Metadata;
    internal string Id { get; }
    internal FrameworkElement Root => _root;
    internal SurfaceContext Context { get; }
    internal NativeCatalog Catalog => _catalog;

    internal bool CanUseCatalog(NativeCatalog catalog, string addedId)
    {
        if (_disposed) return false;
        var version = catalog.ProtocolOf(addedId);
        return version is null or ProtocolVersions.V1;
    }

    internal SurfaceCatalogs CaptureCatalog(NativeCatalog catalog)
    {
        var captured = catalog.Capture(Id, _defaultCatalog, v1Only: true);
        captured.ValidateDefault();
        return captured;
    }

    internal void UseCatalog(NativeCatalog catalog, SurfaceCatalogs catalogs)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(VersionedSurface));
        // Existing occurrences keep their lifetime and bindings. The next component
        // update stages and mounts with this catalog, matching upstream core behavior.
        _catalog = catalog;
        _catalogs = catalogs;
    }

    internal VersionOneSession? Session { get; }
    internal SurfaceData Data => Context.Data;

    private bool _active;
    internal void Activate()
    {
        _active = true;
        if (_definitions.Count != 0) _tree?.Activate();
    }

    // Only recoverable initial cycles return a diagnostic. Throw before staging any live changes.
    internal static SurfaceFault GraphFallback(GraphDiagnostic problem, bool strict, bool allowFallback, bool replacing)
    {
        if (strict && problem.IsCycle)
            throw new SurfaceFault(FaultCode.RecursionLimitExceeded, "Circular reference detected at root")
            {
                RejectedReplacement = replacing,
            };
        if (allowFallback && problem.IsCycle)
            return new(FaultCode.CyclicReference, "Circular component reference.");
        if (problem.Issue == GraphIssue.ExpandedNodeLimit)
            throw new SurfaceFault(FaultCode.RecursionLimitExceeded, problem.Message)
            {
                GraphIssue = problem.Issue,
                RejectedReplacement = false,
            };
        throw new SurfaceFault(FaultCode.IntegrityError, problem.Message) { GraphIssue = problem.Issue };
    }

    internal FaultCode? Update(JsonArray? components, ValidationPolicy policy, List<SurfaceFault>? initialDiagnostics = null)
    {
        if (_disposed) return FaultCode.IntegrityError;
        _catalogs.ValidateDefault();
        if (components is null) return null;
        var allowFallback = initialDiagnostics != null && !_active && !policy.Strict &&
            policy.AllowOrphans && policy.AllowDangling && _defaultCatalog == NativeCatalog.Basic;
        // Relaxed streaming retains the Windows 2,000-occurrence safety boundary.
        // Strict, complete v1.0 graphs use the upstream 10,000 expanded-node limit.
        var expansionLimit = policy.AllowDangling || policy.AllowOrphans
            ? SurfaceHost.MaxComponentsPerSurface
            : ComponentGraph.MaxExpandedNodes;
        // A streamed leaf can fill an indexed hole without copying the whole growing graph.
        Dictionary<string, JsonObject>? candidate = null;
        Dictionary<string, JsonObject> Stage() => candidate ??= new(_definitions, StringComparer.Ordinal);
        var changed = new HashSet<string>(StringComparer.Ordinal);
        var batch = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < components.Count; i++)
        {
            var inputDefinition = components[i]!.AsObject();
            var id = inputDefinition["id"]!.GetValue<string>();
            if (!batch.TryAdd(id, i))
                throw new SurfaceFault(FaultCode.IntegrityError, $"Duplicate component '{SurfaceCatalogs.SafeId(id)}'");
            if (batch.Count > SurfaceHost.MaxComponentsPerSurface) return FaultCode.IntegrityError;
            JsonObject definition;
            try { definition = _catalogs.Normalize(inputDefinition, i, policy.Strict, allowFallback); }
            catch (SurfaceFault fault) when (allowFallback && fault.Kind == FaultCode.UnknownComponentType)
            {
                if (initialDiagnostics!.Count == 0) initialDiagnostics.Add(fault);
                continue;
            }
            if (_definitions.TryGetValue(id, out var previous) && JsonNode.DeepEquals(previous, definition)) continue;
            if (_catalog.Resolve(definition, _defaultCatalog) is not { } factory)
            {
                var resolution = _catalog.Occurrence(definition, _defaultCatalog);
                if (resolution.State == OccurrenceState.UnknownType && Session?.Host.AllowUnknownComponents != true)
                    return FaultCode.CatalogNotFound;
                Stage()[id] = definition;
                changed.Add(id);
                continue;
            }
            if (!factory.Validate(definition)) return FaultCode.ValidationFailed;
            if (components.Count == 1 && !policy.Strict && policy.AllowDangling && policy.AllowOrphans &&
                _holes.TryGetValue(id, out var slots) && TryFillLeaf(definition, factory, slots, out var failure))
                return failure;
            Stage()[id] = definition;
            changed.Add(id);
        }
        var staged = candidate ?? _definitions;
        if (staged.Count > SurfaceHost.MaxComponentsPerSurface) return FaultCode.IntegrityError;
        ComponentFactory? Factory(JsonObject definition) => _catalog.Resolve(definition, _defaultCatalog);
        IEnumerable<string> References(JsonObject definition) =>
            Factory(definition)?.References(definition) ?? _catalog.UnboundReferences(definition, _defaultCatalog);
        foreach (var (id, def) in staged)
        {
            var parent = Factory(def);
            static string Allowed(IEnumerable<string> names) => "[" + string.Join(", ", names.Select(name => $"'{SurfaceCatalogs.SafeId(name)}'")) + "]";
            JsonPointer Location(string key) => batch.TryGetValue(key, out var index) ? JsonPointer.Components.Append(index) : JsonPointer.Components;
            void CheckParent(string childId, JsonObject child, string parentId, string type)
            {
                if ((Factory(child)?.AllowedParents ?? _catalog.Constraint(child, _defaultCatalog, "allowedParents")) is not { } allowed || allowed.Contains(type)) return;
                throw new SurfaceFault(FaultCode.UnallowedParent,
                    $"Component '{childId}' ({child["component"]}) cannot be placed under parent '{parentId}' ({type}). Allowed parents: {Allowed(allowed)}.",
                    Location(childId).Value);
            }
            if (id == "root") CheckParent(id, def, "Surface", "Surface");
            int position = -1;
            foreach (var reference in References(def))
            {
                position++;
                if (!staged.TryGetValue(reference, out var child)) continue;
                if ((parent?.AllowedChildren ?? _catalog.Constraint(def, _defaultCatalog, "allowedChildren")) is { } allowed && !allowed.Contains(child["component"]!.GetValue<string>()))
                    throw new SurfaceFault(FaultCode.UnallowedChild,
                        $"Container '{id}' ({def["component"]}) cannot contain child '{reference}' ({child["component"]}). Allowed children: {Allowed(allowed)}.",
                        Location(id).Append("children").Append(position).Value);
                CheckParent(reference, child, id, def["component"]!.GetValue<string>());
            }
        }

        var edges = staged.ToDictionary(pair => pair.Key, pair => References(pair.Value).ToArray(),
            StringComparer.Ordinal);
        if (ComponentGraph.Check(edges, "root", SurfaceHost.MaxRenderDepth - 1,
            complete: !policy.AllowDangling, allowOrphans: policy.AllowOrphans,
            maxExpandedNodes: ComponentGraph.MaxExpandedNodes) is { } problem)
        {
            var fallback = GraphFallback(problem, policy.Strict, allowFallback, _tree != null);
            initialDiagnostics!.Add(fallback);
        }
        if (initialDiagnostics is { Count: > 0 }) return ShowInertLayout(staged);
        if (changed.Count == 0) return null;
        if (!Fits(staged, Data.Read("/")!, expansionLimit)) return FaultCode.IntegrityError;
        if (_tree != null && !_tree.DependsOn(changed))
        {
            _holes.Clear();
            _definitions = staged;
            return null;
        }

        try
        {
            if (_tree != null && TryPatch(staged, changed)) return null;
        }
        catch (FormatException) { return FaultCode.ValidationFailed; }

        var mediaBudget = new MediaLoadBudget();
        bool committed = false;
        MountedComponent Mount(string id, BindingScope scope, Func<bool>? retained = null, string? parentType = null, JsonPointer position = default)
        {
            // Once committed, an initially empty template must see later streamed definitions.
            var def = (committed ? _definitions : staged).GetValueOrDefault(id);
            var instance = new MountedComponent(id, Context, scope, _catalog, Session,
                (string?)def?[EnvelopeKeys.CatalogId] ?? _defaultCatalog) { MediaBudget = mediaBudget };
            try
            {
                if (def != null && _catalog.Resolve(def, _defaultCatalog) is { } factory)
                {
                    MountedComponent Child(string child, BindingScope childScope, Func<bool>? keep, int slot) =>
                        Mount(child, childScope, keep, (string?)def["component"], position.Append(FormattableString.Invariant($"{slot}:{childScope.Index}")));
                    if (factory.Plan is { } plan)
                    {
                        var entries = plan(def);
                        instance.SetPlan(entries, Child, retained);
                        instance.MaterializePlan();
                        instance.WatchTemplates();
                    }
                    else if (factory.Template?.Invoke(def) is { } template) instance.Repeat(template,
                        (child, row, keep) => Child(child, row, keep, 0), retained);
                    else foreach (var child in factory.Children(def)) instance.Add(Child(child, scope, retained, instance.Children.Count));
                    Configure(instance, def, factory);
                }
                else Present(instance, parentType, def, _catalog.Occurrence(def, _defaultCatalog).State, position);
                return instance;
            }
            catch { instance.Dispose(); throw; }
        }

        MountedComponent next;
        try { next = Mount("root", new BindingScope("/")); }
        catch (FormatException error) when (error.Message is "Unclosed interpolation" or "Max recursion depth exceeded."
            or "@index function can only be evaluated inside a collection template iteration scope.")
        {
            throw new SurfaceFault(FaultCode.ValidationFailed, error.Message);
        }
        catch (FormatException) { return FaultCode.ValidationFailed; }
        _root.Child = next.Omitted ? null : next.View;
        _tree?.Dispose();
        _tree = next;
        _definitions = staged;
        IndexPendingSlots(next);
        committed = true;
        Data.Admit = model => Fits(_definitions, model, expansionLimit);
        if (_active) next.Activate();
        return null;
    }

    // An invalid initial graph has no authoritative definitions. Only static layout factories
    // can run here: no actions, bindings, templates, media, custom catalogs or checks.
    private static bool IsBasicLayout(string? name) =>
        name == BasicDefinitions.Components.Card.Name || name == BasicDefinitions.Components.Row.Name ||
        name == BasicDefinitions.Components.Column.Name || name == BasicDefinitions.Components.List.Name;

    private FaultCode? ShowInertLayout(Dictionary<string, JsonObject> staged)
    {
        var remaining = SurfaceHost.MaxComponentsPerSurface;
        var ancestors = new HashSet<string>(StringComparer.Ordinal);
        MountedComponent Layout(string id, string? parentType = null, JsonPointer position = default)
        {
            if (--remaining < 0 || ancestors.Count >= SurfaceHost.MaxRenderDepth)
                throw new SurfaceFault(FaultCode.IntegrityError, "Layout budget exceeded.");
            var slot = new MountedComponent(id, Context, new("/"), _catalog, null,
                (string?)staged.GetValueOrDefault(id)?[EnvelopeKeys.CatalogId] ?? _defaultCatalog);
            if (ancestors.Contains(id))
            {
                Present(slot, parentType, staged[id], OccurrenceState.Cyclic, position);
                return slot;
            }
            if (!staged.TryGetValue(id, out var def) ||
                ((string?)def[EnvelopeKeys.CatalogId] ?? _defaultCatalog) != NativeCatalog.Basic ||
                !IsBasicLayout((string?)def["component"]) ||
                def["children"] is JsonObject || !ancestors.Add(id))
            {
                slot.View.Visibility = Visibility.Collapsed;
                return slot;
            }
            try
            {
                var factory = _catalog.Resolve(def, _defaultCatalog)!;
                foreach (var child in factory.Children(def))
                    slot.Add(Layout(child, (string?)def["component"], position.Append(slot.Children.Count)));
                slot.View = factory.Create(def, slot);
                return slot;
            }
            catch { slot.Dispose(); throw; }
            finally { ancestors.Remove(id); }
        }
        _tree = Layout("root");
        _root.Child = _tree.View;
        return null;
    }

    // Count occurrences, not definitions, before allocating views or committing a model write.
    // A leaf arriving in a known empty slot adds no edge or occurrence. Index
    // only fully reachable, static graphs: template edits can change the slot set.
    private void IndexPendingSlots(MountedComponent root)
    {
        _holes.Clear();
        var live = new HashSet<string>(StringComparer.Ordinal);
        bool Visit(MountedComponent parent)
        {
            if (!_definitions.TryGetValue(parent.DefinitionId, out var definition)) return false;
            live.Add(parent.DefinitionId);
            if (_catalog.Resolve(definition, _defaultCatalog) is not { } factory) return false;
            if (factory.Template?.Invoke(definition) != null) return false;
            // A template slot set can change with the model, so indexed pending positions
            // would go stale. Only fully static graphs admit late fills.
            if (factory.Plan is { } plan && plan(definition).Any(entry => entry.IsTemplate)) return false;
            // A layout may skip collapsed placeholders. Index attached slots once rather
            // than scanning a large Grid again for every pending child.
            HashSet<UIElement>? attached = null;
            for (int i = 0; i < parent.Children.Count; i++)
            {
                var child = parent.Children[i];
                if (_definitions.ContainsKey(child.DefinitionId))
                {
                    if (!Visit(child)) return false;
                    continue;
                }
                if (child.View is not Border { Child: null } || !child.Omitted ||
                    parent.View is Grid grid && !(attached ??= grid.Children.ToHashSet()).Contains(child.View)) return false;
                if (!_holes.TryGetValue(child.DefinitionId, out var group)) _holes.Add(child.DefinitionId, group = []);
                group.Add(new(parent, i));
            }
            return true;
        }
        if (!Visit(root) || live.Count != _definitions.Count) _holes.Clear();
    }

    private bool TryFillLeaf(JsonObject definition, ComponentFactory factory, List<PendingSlot> slots, out FaultCode? failure)
    {
        failure = null;
        var id = (string)definition["id"]!;
        if (factory.References(definition).Any() ||
            _definitions.Count >= SurfaceHost.MaxComponentsPerSurface) return false;
        foreach (var slot in slots)
        {
            var parent = _definitions[slot.Parent.DefinitionId];
            var allowed = _catalog.Resolve(parent, _defaultCatalog)!.AllowedChildren;
            if (allowed?.Contains((string)definition["component"]!) == false ||
                factory.AllowedParents?.Contains((string)parent["component"]!) == false) return false;
        }
        var replacements = new List<MountedComponent>();
        var placeholders = new List<MountedComponent>();
        var undo = new Stack<Action>();
        bool ready = false;
        try
        {
            foreach (var slot in slots)
            {
                var instance = new MountedComponent(id, Context, slot.Parent.Scope, _catalog, Session,
                    (string?)definition[EnvelopeKeys.CatalogId] ?? _defaultCatalog) { MediaBudget = slot.Parent.MediaBudget };
                replacements.Add(instance);
                Configure(instance, definition, factory);
            }
            foreach (var slot in slots)
            {
                var placeholder = slot.Parent.Children[slot.Position];
                undo.Push(() => slot.Parent.RestoreSlot(slot.Position, placeholder));
                slot.Parent.StageSlot(slot.Position, replacements[placeholders.Count]);
                placeholders.Add(placeholder);
            }
            ready = true;
        }
        catch (FormatException)
        {
            failure = FaultCode.ValidationFailed;
            return true;
        }
        finally
        {
            if (!ready)
            {
                try { RollBack(undo); }
                finally { foreach (var instance in replacements) instance.Dispose(); }
            }
        }
        _definitions.Add(id, definition);
        _holes.Remove(id);
        foreach (var placeholder in placeholders) placeholder.Dispose();
        if (_active) foreach (var replacement in replacements) replacement.Activate();
        return true;
    }

    private static void Configure(MountedComponent instance, JsonObject def, ComponentFactory factory)
    {
        instance.Definition = def;
        instance.SetWeight(def["weight"]);
        instance.SetMetadata(def[EnvelopeKeys.Metadata] as JsonObject);
        // Checks are resolved before the factory runs so ObserveChecks sees a truthful initial state.
        instance.ApplyChecks(def[EnvelopeKeys.Checks] as JsonArray);
        instance.View = factory.Create(def, instance);
        instance.ApplyAccessibility(def[EnvelopeKeys.Accessibility] as JsonObject);
    }

    private bool TryPatch(Dictionary<string, JsonObject> staged, HashSet<string> changed)
    {
        var edits = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var id in changed)
        {
            if (!_definitions.TryGetValue(id, out var old)) return false;
            var next = staged[id];
            if (_catalog.Resolve(next, _defaultCatalog) == null || _catalog.Resolve(old, _defaultCatalog) == null) return false;
            // Host factories receive metadata in the definition, not via MetadataChanged.
            // Stage a fresh occurrence instead of silently patching only the internal copy.
            if (!JsonNode.DeepEquals(old[EnvelopeKeys.Metadata], next[EnvelopeKeys.Metadata]) &&
                _catalog.Resolve(next, _defaultCatalog)!.Plan != null) return false;
            var keys = old.Select(p => p.Key).Union(next.Select(p => p.Key))
                .Where(key => key != EnvelopeKeys.Metadata && (!old.ContainsKey(key) || !next.ContainsKey(key) ||
                    !JsonNode.DeepEquals(old[key], next[key]))).ToArray();
            if (keys.Any(key => old[key] is not JsonValue || next[key] is not JsonValue)) return false;
            edits.Add(id, keys);
        }
        var targets = new List<MountedComponent>();
        bool Collect(MountedComponent component)
        {
            if (edits.TryGetValue(component.DefinitionId, out var keys))
            {
                if (!keys.All(component.CanPatch)) return false;
                targets.Add(component);
            }
            return component.Children.All(Collect);
        }
        if (!Collect(_tree!)) return false;
        var undo = new Stack<Action>();
        try
        {
            foreach (var mount in targets)
            {
                var definition = staged[mount.DefinitionId];
                var old = _definitions[mount.DefinitionId];
                undo.Push(() => mount.SetMetadata(old[EnvelopeKeys.Metadata] as JsonObject));
                mount.SetMetadata(definition[EnvelopeKeys.Metadata] as JsonObject);
                foreach (var key in edits[mount.DefinitionId])
                {
                    undo.Push(() => mount.Patch(key, old[key]!));
                    mount.Patch(key, definition[key]!);
                }
            }
        }
        catch
        {
            RollBack(undo);
            throw;
        }
        _definitions = staged;
        return true;
    }

    // A notification can throw after changing its target. Always restore earlier
    // occurrences too, even when an observer also rejects its previous value.
    private static void RollBack(Stack<Action> undo)
    {
        List<Exception>? failures = null;
        while (undo.TryPop(out var restore))
        {
            try { restore(); }
            catch (Exception error) { (failures ??= []).Add(error); }
        }
        if (failures != null) throw new AggregateException(failures);
    }

    private bool Fits(Dictionary<string, JsonObject> definitions, JsonNode model, int expansionLimit)
    {
        var remaining = expansionLimit;
        bool Visit(string id, BindingScope scope)
        {
            if (--remaining < 0) return false;
            if (!definitions.TryGetValue(id, out var def)) return true;
            if (_catalog.Resolve(def, _defaultCatalog) is not { } factory) return true;
            if (factory.Plan is { } plan)
            {
                foreach (var entry in plan(def))
                {
                    if (!entry.IsTemplate)
                    {
                        if (!Visit(entry.ComponentId, scope)) return false;
                        continue;
                    }
                    var rows = SurfaceData.ListCount(model, scope.Resolve(entry.ModelPath!));
                    if (rows > remaining) return false;
                    for (int i = 0; i < rows; i++)
                        if (!Visit(entry.ComponentId, scope.Item(entry.ModelPath!, i))) return false;
                }
                return true;
            }
            if (factory.Template?.Invoke(def) is not { } template)
                return factory.Children(def).All(child => Visit(child, scope));
            var count = SurfaceData.ListCount(model, scope.Resolve(template.Path));
            if (count > remaining) return false;
            for (int i = 0; i < count; i++)
                if (!Visit(template.ComponentId, scope.Item(template.Path, i))) return false;
            return true;
        }
        try { return Visit("root", new("/")); }
        catch (FormatException) { return false; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _tree?.Dispose();
        _tree = null;
        _root.Child = null;
        _holes.Clear();
        _definitions.Clear();
        Context.Dispose();
    }
}
