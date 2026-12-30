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
    private readonly RendererLimits _limits;
    private readonly string? _defaultCatalog;
    private readonly Border _root = new();
    private Dictionary<string, JsonObject> _definitions = new(StringComparer.Ordinal);
    private MountedComponent? _tree;
    private ResolverBudget? _budget;
    private sealed record PendingSlot(MountedComponent Parent, int Position);
    private readonly Dictionary<string, List<PendingSlot>> _holes = new(StringComparer.Ordinal);
    private SurfaceCatalogs _catalogs;
    internal MountedComponent? Tree => _tree;
    internal IReadOnlyDictionary<string, JsonObject> Definitions => _definitions;
    private bool _disposed;
    private readonly Dictionary<(ErrorInfo Info, JsonPointer Scope), int> _reported = [];
    private readonly record struct CompositionEdge(string Parent, int Position);
    private Dictionary<string, List<CompositionEdge>>? _compositionParents;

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
        _limits = session?.Limits ?? new RendererLimits();
        _defaultCatalog = create["catalogId"]?.GetValue<string>();
        Id = create["surfaceId"]!.GetValue<string>();
        _catalogs = catalog.Capture(Id, _defaultCatalog, v1Only: true);
        Context = new(Id, _defaultCatalog, new SurfaceData(create["dataModel"] as JsonObject, _limits),
            create["sendDataModel"]?.GetValue<bool>() == true, _limits)
        {
            FindComponent = id => !_disposed && _definitions.TryGetValue(id, out var definition)
                ? new((string?)definition[EnvelopeKeys.CatalogId] ?? _defaultCatalog, definition.DeepClone().AsObject())
                : null,
            Metadata = create["metadata"]?.DeepClone().AsObject()
        };
        Session = session;
        Context.Data.BeforeWrite = () => _budget?.Begin();
        Context.Data.PrepareWrite = () => _budget?.Prepare();
        Context.Data.AfterWrite = () => _budget?.Commit();
        Context.Data.RollbackWrite = () => _budget?.Rollback();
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
        _compositionParents = null;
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
        var pendingRoot = components is null && _tree == null && Session?.Host.Fallbacks?.Pending != null;
        if (components is null && !pendingRoot) return null;
        var inputComponents = components ?? new JsonArray();
        var allowFallback = initialDiagnostics != null && !_active && !policy.Strict &&
            policy.AllowOrphans && policy.AllowDangling && _defaultCatalog == NativeCatalog.Basic;
        // A streamed leaf can fill an indexed hole without copying the whole growing graph.
        Dictionary<string, JsonObject>? candidate = null;
        Dictionary<string, JsonObject>? initialUnknown = null;
        Dictionary<string, JsonObject> Stage() => candidate ??= new(_definitions, StringComparer.Ordinal);
        var changed = new HashSet<string>(StringComparer.Ordinal);
        var batch = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < inputComponents.Count; i++)
        {
            var inputDefinition = inputComponents[i]!.AsObject();
            var id = inputDefinition["id"]!.GetValue<string>();
            if (!batch.TryAdd(id, i))
                throw new SurfaceFault(FaultCode.IntegrityError, $"Duplicate component '{SurfaceCatalogs.SafeId(id)}'");
            JsonObject definition;
            try { definition = _catalogs.Normalize(inputDefinition, i, policy.Strict, allowFallback); }
            catch (SurfaceFault fault) when (allowFallback && fault.Kind == FaultCode.UnknownComponentType)
            {
                if (initialDiagnostics!.Count == 0) initialDiagnostics.Add(fault);
                (initialUnknown ??= new(StringComparer.Ordinal))[id] = inputDefinition.DeepClone().AsObject();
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
            if (inputComponents.Count == 1 && !policy.Strict && policy.AllowDangling && policy.AllowOrphans &&
                _holes.TryGetValue(id, out var slots) && TryFillLeaf(definition, factory, slots, out var failure))
                return failure;
            Stage()[id] = definition;
            changed.Add(id);
        }
        var staged = candidate ?? _definitions;
        CheckComposition(staged, batch, changed);

        var edges = staged.ToDictionary(pair => pair.Key, pair => References(pair.Value).ToArray(),
            StringComparer.Ordinal);
        if (policy.CheckGraph && ComponentGraph.Check(edges, "root", _limits.MaxDepth,
            complete: !policy.AllowDangling, allowOrphans: policy.AllowOrphans,
            maxExpandedNodes: _limits.MaxExpandedNodes) is { } problem)
        {
            var fallback = GraphFallback(problem, policy.Strict, allowFallback, _tree != null);
            initialDiagnostics!.Add(fallback);
        }
        if (initialDiagnostics is { Count: > 0 })
        {
            var layout = staged;
            if (initialUnknown != null)
            {
                layout = new(staged, StringComparer.Ordinal);
                foreach (var pair in initialUnknown) layout[pair.Key] = pair.Value;
            }
            return ShowInertLayout(layout);
        }
        if (changed.Count == 0 && !pendingRoot) return null;
        if (_tree != null && !_tree.DependsOn(changed))
        {
            _holes.Clear();
            ApplyCompositionDelta(staged, changed);
            _definitions = staged;
            return null;
        }

        try
        {
            if (_tree != null && TryPatch(staged, changed)) return null;
        }
        catch (FormatException) { return FaultCode.ValidationFailed; }

        var mediaBudget = new MediaLoadBudget();
        var budget = new ResolverBudget(_limits.EffectiveMaxNodes, ReportNodeLimit, _budget);
        bool committed = false;
        MountedComponent? Mount(string id, BindingScope scope, Func<bool>? retained = null, string? parentType = null, JsonPointer position = default)
        {
            if (!budget.TryAcquire()) return null;
            // Once committed, an initially empty template must see later streamed definitions.
            var def = (committed ? _definitions : staged).GetValueOrDefault(id);
            var instance = new MountedComponent(id, Context, scope, _catalog, Session,
                (string?)def?[EnvelopeKeys.CatalogId] ?? _defaultCatalog, budget, counted: true) { MediaBudget = mediaBudget };
            try
            {
                if (def != null && _catalog.Resolve(def, _defaultCatalog) is { } factory)
                {
                    MountedComponent? Child(string child, BindingScope childScope, Func<bool>? keep, int slot)
                    {
                        var occurrence = Mount(child, childScope, keep, (string?)def["component"], position.Append(FormattableString.Invariant($"{slot}:{childScope.Index}")));
                        if (occurrence != null) occurrence.SlotIndex = slot;
                        return occurrence;
                    }
                    var plan = factory.Plan?.Invoke(def);
                    if (plan == null && factory.Template?.Invoke(def) is { } template)
                        plan = [new("/children", template.ComponentId, template.Path)];
                    if (plan != null)
                    {
                        instance.SetPlan(plan, Child, retained);
                        instance.MaterializePlan();
                    }
                    else
                    {
                        // Ordinary static mounts need no retained plan or watcher.
                        foreach (var child in StaticChildren(factory, def))
                        {
                            var occurrence = Child(child, scope, retained, instance.Children.Count);
                            if (occurrence == null)
                            {
                                var entries = StaticChildren(factory, def)
                                    .Select((name, i) => new ChildPlanEntry($"/{i}", name)).ToArray();
                                instance.SetPlan(entries, Child, retained);
                                budget.MarkTruncated(instance, true);
                                break;
                            }
                            instance.Add(occurrence);
                        }
                    }
                    Configure(instance, def, factory);
                }
                else Present(instance, parentType, def, _catalog.Occurrence(def, _defaultCatalog).State, position);
                return instance;
            }
            catch { instance.Dispose(); throw; }
        }

        MountedComponent? next;
        try { next = Mount("root", new BindingScope("/")); }
        catch (FormatException error) when (error.Message is "Unclosed interpolation" or "Max recursion depth exceeded."
            or "@index function can only be evaluated inside a collection template iteration scope.")
        {
            throw new SurfaceFault(FaultCode.ValidationFailed, error.Message);
        }
        catch (FormatException) { return FaultCode.ValidationFailed; }
        if (next == null) { budget.Dispose(); return FaultCode.MaxNodesExceeded; }
        _root.Child = next.Omitted ? null : next.View;
        var previousBudget = _budget;
        _tree?.Dispose();
        previousBudget?.Dispose();
        _tree = next;
        _budget = budget;
        ApplyCompositionDelta(staged, changed);
        _definitions = staged;
        IndexPendingSlots(next);
        committed = true;
        if (_active) next.Activate();
        budget.Commit();
        return null;
    }

    private ComponentFactory? Factory(JsonObject definition) => _catalog.Resolve(definition, _defaultCatalog);

    private IEnumerable<string> References(JsonObject definition) =>
        Factory(definition)?.References(definition) ?? _catalog.UnboundReferences(definition, _defaultCatalog);

    // Only ChildList factories support both a static array and a template.
    // Singular slots (including Modal's trigger/content) are independent.
    private IEnumerable<string> StaticChildren(ComponentFactory factory, JsonObject definition) =>
        factory.Template == null ? factory.Children(definition) :
            factory.Children(definition).Take(_limits.MaxDynamicChildListSize);

    private void CheckComposition(Dictionary<string, JsonObject> staged, Dictionary<string, int> batch,
        HashSet<string> changed)
    {
        static string Allowed(IEnumerable<string> names) =>
            "[" + string.Join(", ", names.Select(name => $"'{SurfaceCatalogs.SafeId(name)}'")) + "]";
        JsonPointer Location(string key) => batch.TryGetValue(key, out var index)
            ? JsonPointer.Components.Append(index) : JsonPointer.Components;
        void CheckParent(string childId, JsonObject child, string parentId, string type)
        {
            if ((Factory(child)?.AllowedParents ?? _catalog.Constraint(child, _defaultCatalog, "allowedParents")) is not { } allowed ||
                allowed.Contains(type)) return;
            throw new SurfaceFault(FaultCode.UnallowedParent,
                $"Component '{childId}' ({child["component"]}) cannot be placed under parent '{parentId}' ({type}). Allowed parents: {Allowed(allowed)}.",
                Location(childId).Value);
        }
        void CheckEdge(string parentId, JsonObject parentDefinition, string childId, int position)
        {
            if (!staged.TryGetValue(childId, out var child)) return;
            if ((Factory(parentDefinition)?.AllowedChildren ??
                _catalog.Constraint(parentDefinition, _defaultCatalog, "allowedChildren")) is { } allowed &&
                !allowed.Contains(child["component"]!.GetValue<string>()))
                throw new SurfaceFault(FaultCode.UnallowedChild,
                    $"Container '{parentId}' ({parentDefinition["component"]}) cannot contain child '{childId}' ({child["component"]}). Allowed children: {Allowed(allowed)}.",
                    Location(parentId).Append("children").Append(position).Value);
            CheckParent(childId, child, parentId, parentDefinition["component"]!.GetValue<string>());
        }

        if (_compositionParents == null)
        {
            foreach (var (id, definition) in staged)
            {
                if (id == "root") CheckParent(id, definition, "Surface", "Surface");
                var position = -1;
                foreach (var reference in References(definition))
                {
                    position++;
                    CheckEdge(id, definition, reference, position);
                }
            }
            return;
        }

        if (changed.Contains("root") && staged.TryGetValue("root", out var root))
            CheckParent("root", root, "Surface", "Surface");
        foreach (var id in changed)
        {
            if (!staged.TryGetValue(id, out var definition)) continue;
            var position = -1;
            foreach (var reference in References(definition))
            {
                position++;
                CheckEdge(id, definition, reference, position);
            }
            if (!_compositionParents.TryGetValue(id, out var parents)) continue;
            foreach (var edge in parents)
            {
                // A changed parent's outgoing pass already checked this edge.
                if (changed.Contains(edge.Parent) || !staged.TryGetValue(edge.Parent, out var parent)) continue;
                CheckEdge(edge.Parent, parent, id, edge.Position);
            }
        }
    }

    private void RebuildCompositionIndex(Dictionary<string, JsonObject> definitions)
    {
        var index = new Dictionary<string, List<CompositionEdge>>(StringComparer.Ordinal);
        foreach (var (id, definition) in definitions) AddCompositionEdges(index, id, definition);
        _compositionParents = index;
    }

    private void AddCompositionEdges(Dictionary<string, List<CompositionEdge>> index, string id, JsonObject definition,
        IReadOnlyList<string>? references = null)
    {
        var position = -1;
        foreach (var reference in references ?? References(definition))
        {
            position++;
            if (!index.TryGetValue(reference, out var parents)) index.Add(reference, parents = []);
            parents.Add(new(id, position));
        }
    }

    private void AddCompositionDefinition(string id, JsonObject definition, IReadOnlyList<string>? references = null)
    {
        if (_compositionParents == null)
        {
            RebuildCompositionIndex(_definitions);
            return;
        }
        AddCompositionEdges(_compositionParents, id, definition, references);
    }

    private void ApplyCompositionDelta(Dictionary<string, JsonObject> staged, HashSet<string> changed)
    {
        if (_compositionParents == null)
        {
            RebuildCompositionIndex(staged);
            return;
        }
        foreach (var id in changed)
        {
            if (_definitions.TryGetValue(id, out var old)) RemoveCompositionEdges(_compositionParents, id, old);
            if (staged.TryGetValue(id, out var next)) AddCompositionEdges(_compositionParents, id, next);
        }
    }

    private void RemoveCompositionEdges(Dictionary<string, List<CompositionEdge>> index, string id, JsonObject definition)
    {
        var position = -1;
        foreach (var reference in References(definition))
        {
            position++;
            if (index.TryGetValue(reference, out var parents))
                parents.RemoveAll(edge => edge.Parent == id && edge.Position == position);
        }
    }

    // An invalid initial graph has no authoritative definitions. Only static layout factories
    // can run here: no actions, bindings, templates, media, custom catalogs or checks.
    private static bool IsBasicLayout(string? name) =>
        name == BasicDefinitions.Components.Card.Name || name == BasicDefinitions.Components.Row.Name ||
        name == BasicDefinitions.Components.Column.Name || name == BasicDefinitions.Components.List.Name;

    private FaultCode? ShowInertLayout(Dictionary<string, JsonObject> staged)
    {
        var remaining = _limits.EffectiveMaxNodes;
        var ancestors = new HashSet<string>(StringComparer.Ordinal);
        MountedComponent Layout(string id, string? parentType = null, JsonPointer position = default)
        {
            if (--remaining < 0 || ancestors.Count > _limits.MaxDepth)
                throw new SurfaceFault(FaultCode.IntegrityError, "Layout budget exceeded.");
            var slot = new MountedComponent(id, Context, new("/"), _catalog, null,
                (string?)staged.GetValueOrDefault(id)?[EnvelopeKeys.CatalogId] ?? _defaultCatalog);
            if (ancestors.Contains(id))
            {
                Present(slot, parentType, staged[id], OccurrenceState.Cyclic, position);
                return slot;
            }
            if (!staged.TryGetValue(id, out var def))
            {
                if (Session?.Host.Fallbacks?.Pending != null)
                    Present(slot, parentType, null, OccurrenceState.Pending, position);
                else slot.View.Visibility = Visibility.Collapsed;
                return slot;
            }
            var occurrence = _catalog.Occurrence(def, _defaultCatalog).State;
            if (occurrence != OccurrenceState.Resolved ||
                ((string?)def[EnvelopeKeys.CatalogId] ?? _defaultCatalog) != NativeCatalog.Basic ||
                !IsBasicLayout((string?)def["component"]) || def["children"] is JsonObject)
            {
                if (occurrence != OccurrenceState.Resolved) Present(slot, parentType, def, occurrence, position);
                else slot.View.Visibility = Visibility.Collapsed;
                return slot;
            }
            if (!ancestors.Add(id))
            {
                slot.View.Visibility = Visibility.Collapsed;
                return slot;
            }
            try
            {
                var factory = _catalog.Resolve(def, _defaultCatalog)!;
                foreach (var child in StaticChildren(factory, def))
                    slot.Add(Layout(child, (string?)def["component"], position.Append(slot.Children.Count)));
                slot.View = factory.Create(def, slot);
                slot.IndexSlotParents();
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
            for (int i = 0; i < parent.Children.Count; i++)
            {
                var child = parent.Children[i];
                if (_definitions.TryGetValue(child.DefinitionId, out var childDefinition) &&
                    _catalog.Resolve(childDefinition, _defaultCatalog) is { })
                {
                    if (!Visit(child)) return false;
                    continue;
                }
                // Missing, unknown, and cyclic occurrences can all be filled by a
                // later leaf. Only attached slots are eligible for direct replacement.
                if (!parent.CanStageSlot(i)) return false;
                if (!_holes.TryGetValue(child.DefinitionId, out var group)) _holes.Add(child.DefinitionId, group = []);
                group.Add(new(parent, i));
                if (_definitions.ContainsKey(child.DefinitionId)) live.Add(child.DefinitionId);
            }
            return true;
        }
        if (!Visit(root) || live.Count != _definitions.Count) _holes.Clear();
    }

    private bool TryFillLeaf(JsonObject definition, ComponentFactory factory, List<PendingSlot> slots, out FaultCode? failure)
    {
        failure = null;
        var id = (string)definition["id"]!;
        var references = factory.References(definition).ToArray();
        if (references.Length != 0) return false;
        foreach (var slot in slots)
        {
            var parent = _definitions[slot.Parent.DefinitionId];
            var parentFactory = _catalog.Resolve(parent, _defaultCatalog)!;
            var allowed = parentFactory.AllowedChildren ??
                _catalog.Constraint(parent, _defaultCatalog, "allowedChildren");
            var allowedParents = factory.AllowedParents ??
                _catalog.Constraint(definition, _defaultCatalog, "allowedParents");
            if (allowed is not null && !allowed.Contains((string)definition["component"]!) ||
                allowedParents is not null && !allowedParents.Contains((string)parent["component"]!)) return false;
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
                    (string?)definition[EnvelopeKeys.CatalogId] ?? _defaultCatalog, _budget) { MediaBudget = slot.Parent.MediaBudget };
                replacements.Add(instance);
                Configure(instance, definition, factory);
            }
            foreach (var slot in slots)
            {
                var placeholder = slot.Parent.Children[slot.Position];
                undo.Push(() => slot.Parent.RestoreSlot(slot.Position, placeholder));
                if (!slot.Parent.StageSlot(slot.Position, replacements[placeholders.Count]))
                {
                    undo.Pop();
                    return false;
                }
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
        if (_definitions.TryGetValue(id, out var previous))
        {
            if (_compositionParents != null) RemoveCompositionEdges(_compositionParents, id, previous);
            _definitions[id] = definition;
        }
        else _definitions.Add(id, definition);
        AddCompositionDefinition(id, definition, references);
        _holes.Remove(id);
        for (var i = 0; i < placeholders.Count; i++) placeholders[i].TransferBudgetTo(replacements[i]);
        foreach (var placeholder in placeholders) placeholder.Dispose();
        _budget?.Commit();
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
        instance.IndexSlotParents();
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
        ApplyCompositionDelta(staged, changed);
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

    private void ReportNodeLimit()
    {
        var message = $"NodeResolver exceeded maximum active node count of {_limits.EffectiveMaxNodes}.";
        Session?.LocalError(FaultCode.MaxNodesExceeded, message);
        Session?.Report(Id, FaultCode.MaxNodesExceeded, message);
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
