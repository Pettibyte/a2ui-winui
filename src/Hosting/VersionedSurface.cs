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
    private readonly NativeCatalog _catalog;
    private readonly string? _defaultCatalog;
    private readonly Border _root = new();
    private Dictionary<string, JsonObject> _definitions = new(StringComparer.Ordinal);
    private MountedComponent? _tree;
    private sealed record PendingSlot(MountedComponent Parent, int Position);
    private readonly Dictionary<string, List<PendingSlot>> _holes = new(StringComparer.Ordinal);
    private readonly SurfaceCatalogs _catalogs;
    internal MountedComponent? Tree => _tree;
    internal IReadOnlyDictionary<string, JsonObject> Definitions => _definitions;
    private bool _disposed;

    internal VersionedSurface(NativeCatalog catalog, JsonObject create, VersionOneSession? session)
    {
        _catalog = catalog;
        _defaultCatalog = create["catalogId"]?.GetValue<string>();
        Id = create["surfaceId"]!.GetValue<string>();
        _catalogs = catalog.Capture(Id, _defaultCatalog);
        Context = new(Id, _defaultCatalog, new SurfaceData(create["dataModel"] as JsonObject), create["sendDataModel"]?.GetValue<bool>() == true);
        Session = session;
        Metadata = create["metadata"]?.DeepClone().AsObject();
    }

    internal JsonObject? Metadata { get; private init; }
    internal string Id { get; }
    internal FrameworkElement Root => _root;
    internal SurfaceContext Context { get; }
    internal VersionOneSession? Session { get; }
    internal SurfaceData Data => Context.Data;

    private bool _active;
    internal void Activate()
    {
        _active = true;
        _tree?.Activate();
    }

    internal FaultCode? Update(JsonArray? components, ValidationPolicy policy)
    {
        if (_disposed) return FaultCode.IntegrityError;
        _catalogs.ValidateDefault();
        if (components is null) return null;
        if (components.Count == 1 && _holes.Count > 0 && !policy.Strict && policy.AllowDangling && policy.AllowOrphans &&
            components[0] is JsonObject input && _holes.TryGetValue((string)input["id"]!, out var slots) &&
            TryFillLeaf(input, slots, out var failure)) return failure;
        var staged = new Dictionary<string, JsonObject>(_definitions, StringComparer.Ordinal);
        var changed = new HashSet<string>(StringComparer.Ordinal);
        var batch = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < components.Count; i++)
        {
            var definition = _catalogs.Normalize(components[i]!.AsObject(), i, policy.Strict);
            var id = definition["id"]!.GetValue<string>();
            if (!batch.TryAdd(id, i))
                throw new SurfaceFault(FaultCode.IntegrityError, $"Duplicate component '{SurfaceCatalogs.SafeId(id)}'");
            if (staged.TryGetValue(id, out var previous) && JsonNode.DeepEquals(previous, definition)) continue;
            if (_catalog.Resolve(definition, _defaultCatalog) is not { } factory) return FaultCode.CatalogNotFound;
            if (!factory.Validate(definition)) return FaultCode.ValidationFailed;
            staged[id] = definition;
            changed.Add(id);
        }
        if (staged.Count > SurfaceHost.MaxComponentsPerSurface) return FaultCode.IntegrityError;
        ComponentFactory Factory(JsonObject definition) => _catalog.Resolve(definition, _defaultCatalog)!;
        foreach (var (id, def) in staged)
        {
            var parent = Factory(def);
            static string Allowed(IEnumerable<string> names) => "[" + string.Join(", ", names.Select(name => $"'{SurfaceCatalogs.SafeId(name)}'")) + "]";
            string Location(string key) => batch.TryGetValue(key, out var index) ? $"/components/{index}" : "/components";
            void CheckParent(string childId, JsonObject child, string parentId, string type)
            {
                if (Factory(child).AllowedParents is not { } allowed || allowed.Contains(type)) return;
                throw new SurfaceFault(FaultCode.UnallowedParent,
                    $"Component '{childId}' ({child["component"]}) cannot be placed under parent '{parentId}' ({type}). Allowed parents: {Allowed(allowed)}.",
                    Location(childId));
            }
            if (id == "root") CheckParent(id, def, "Surface", "Surface");
            int position = -1;
            foreach (var reference in parent.References(def))
            {
                position++;
                if (!staged.TryGetValue(reference, out var child)) continue;
                if (parent.AllowedChildren is { } allowed && !allowed.Contains(child["component"]!.GetValue<string>()))
                    throw new SurfaceFault(FaultCode.UnallowedChild,
                        $"Container '{id}' ({def["component"]}) cannot contain child '{reference}' ({child["component"]}). Allowed children: {Allowed(allowed)}.",
                        Location(id) + $"/children/{position}");
                CheckParent(reference, child, id, def["component"]!.GetValue<string>());
            }
        }

        var edges = staged.ToDictionary(pair => pair.Key, pair => Factory(pair.Value).References(pair.Value).ToArray(),
            StringComparer.Ordinal);
        if (ComponentGraph.Check(edges, "root", SurfaceHost.MaxRenderDepth - 1,
            complete: !policy.AllowDangling, allowOrphans: policy.AllowOrphans) is { } problem)
        {
            if (policy.Strict && (problem.StartsWith("Circular", StringComparison.Ordinal) || problem.StartsWith("Self-", StringComparison.Ordinal)))
                throw new SurfaceFault(FaultCode.RecursionLimitExceeded, "Circular reference detected at root")
                {
                    RejectedReplacement = _tree != null,
                };
            throw new SurfaceFault(FaultCode.IntegrityError, problem);
        }
        if (changed.Count == 0) return null;
        if (!Fits(staged, Data.Read("/")!)) return FaultCode.IntegrityError;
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

        bool committed = false;
        MountedComponent Mount(string id, BindingScope scope, Func<bool>? retained = null)
        {
            // Once committed, an initially empty template must see later streamed definitions.
            var instance = new MountedComponent(id, Context, scope, _catalog, Session);
            try
            {
                if ((committed ? _definitions : staged).TryGetValue(id, out var def))
                {
                    var factory = _catalog.Resolve(def, _defaultCatalog)!;
                    if (factory.Template?.Invoke(def) is { } template) instance.Repeat(template, Mount, retained);
                    else foreach (var child in factory.Children(def)) instance.Add(Mount(child, scope, retained));
                    Configure(instance, def, factory);
                }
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
        _root.Child = next.View;
        _tree?.Dispose();
        _tree = next;
        _definitions = staged;
        IndexPendingSlots(next);
        committed = true;
        Data.Admit = model => Fits(_definitions, model);
        if (_active) next.Activate();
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
            if (_catalog.Resolve(definition, _defaultCatalog)!.Template?.Invoke(definition) != null) return false;
            for (int i = 0; i < parent.Children.Count; i++)
            {
                var child = parent.Children[i];
                if (_definitions.ContainsKey(child.DefinitionId))
                {
                    if (!Visit(child)) return false;
                    continue;
                }
                if (!_holes.TryGetValue(child.DefinitionId, out var group)) _holes.Add(child.DefinitionId, group = []);
                group.Add(new(parent, i));
            }
            return true;
        }
        if (!Visit(root) || live.Count != _definitions.Count) _holes.Clear();
    }

    private bool TryFillLeaf(JsonObject input, List<PendingSlot> slots, out FaultCode? failure)
    {
        failure = null;
        var definition = _catalogs.Normalize(input, 0, false);
        var id = (string)definition["id"]!;
        var factory = _catalog.Resolve(definition, _defaultCatalog);
        if (factory == null || !factory.Validate(definition) || factory.References(definition).Any() ||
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
                var instance = new MountedComponent(id, Context, slot.Parent.Scope, _catalog, Session);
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
        instance.SetWeight(def["weight"]);
        instance.SetMetadata(def["@metadata"] as JsonObject);
        instance.View = factory.Create(def, instance);
        instance.ApplyAccessibility(def["@accessibility"] as JsonObject);
        instance.ApplyChecks(def["@checks"] as JsonArray);
    }

    private bool TryPatch(Dictionary<string, JsonObject> staged, HashSet<string> changed)
    {
        var edits = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var id in changed)
        {
            if (!_definitions.TryGetValue(id, out var old)) return false;
            var next = staged[id];
            var keys = old.Select(p => p.Key).Union(next.Select(p => p.Key))
                .Where(key => key != "@metadata" && (!old.ContainsKey(key) || !next.ContainsKey(key) ||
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
                undo.Push(() => mount.SetMetadata(old["@metadata"] as JsonObject));
                mount.SetMetadata(definition["@metadata"] as JsonObject);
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

    private bool Fits(Dictionary<string, JsonObject> definitions, JsonNode model)
    {
        var remaining = SurfaceHost.MaxComponentsPerSurface;
        bool Visit(string id, BindingScope scope)
        {
            if (--remaining < 0) return false;
            if (!definitions.TryGetValue(id, out var def)) return true;
            var factory = _catalog.Resolve(def, _defaultCatalog)!;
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
